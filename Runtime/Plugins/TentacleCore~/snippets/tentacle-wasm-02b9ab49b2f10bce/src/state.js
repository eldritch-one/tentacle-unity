// The browser core's saved state (ELD-280), in IndexedDB: one database per
// dataDirectory, holding each piece of state under its name in the "state"
// store. Kept in JavaScript because IndexedDB's request-and-event API is a
// few lines here and many through web-sys. Every function returns a promise.

/** The open databases, by name, opened once per page. */
const opened = new Map()

/** Resolves with the database `name`, made on first use. */
function database(name) {
  let found = opened.get(name)
  if (found === undefined) {
    found = new Promise((resolve, reject) => {
      const request = indexedDB.open(name, 1)
      request.onupgradeneeded = () => request.result.createObjectStore("state")
      request.onsuccess = () => {
        const db = request.result
        // Another page upgrading or deleting it: let go, and open it again
        // on the next use.
        db.onversionchange = () => {
          db.close()
          opened.delete(name)
        }
        resolve(db)
      }
      request.onerror = () => {
        opened.delete(name)
        reject(request.error)
      }
    })
    opened.set(name, found)
  }
  return found
}

/** Runs `act` on the state store in a transaction, resolving with its request's result once the transaction is done. */
async function run(name, mode, act) {
  const db = await database(name)
  return new Promise((resolve, reject) => {
    const transaction = db.transaction("state", mode)
    const request = act(transaction.objectStore("state"))
    // Committed at once: Chromium drops a write the page has not committed as
    // it reloads or navigates away, which would lose the save made as the
    // page goes (pagehide).
    if (mode === "readwrite") transaction.commit?.()
    transaction.oncomplete = () => resolve(request.result)
    transaction.onabort = () => reject(transaction.error ?? request.error)
  })
}

/** The state saved as `key` in the database `name`, or undefined. */
export function loadState(name, key) {
  return run(name, "readonly", (store) => store.get(key))
}

/** Saves `data`, a Uint8Array, as `key` in the database `name`, replacing what was there. */
export function saveState(name, key, data) {
  return run(name, "readwrite", (store) => store.put(data, key)).then(() => undefined)
}

/**
 * The state saved as `key` in the database `name`, or undefined, read without
 * making the database when there is none: what a page reads of saved data
 * another page keeps, or that no page has made yet.
 */
export function readSavedState(name, key) {
  if (opened.has(name)) return loadState(name, key)
  return new Promise((resolve, reject) => {
    const request = indexedDB.open(name)
    // Only a database that does not exist yet is upgraded on opening it with
    // no version. Stopping the upgrade leaves it unmade.
    let missing = false
    request.onupgradeneeded = () => {
      missing = true
      request.transaction.abort()
    }
    request.onerror = (event) => {
      if (!missing) {
        reject(request.error)
        return
      }
      event?.preventDefault?.()
      resolve(undefined)
    }
    request.onsuccess = () => {
      const db = request.result
      if (!db.objectStoreNames.contains("state")) {
        db.close()
        resolve(undefined)
        return
      }
      const transaction = db.transaction("state", "readonly")
      const read = transaction.objectStore("state").get(key)
      transaction.oncomplete = () => {
        db.close()
        resolve(read.result)
      }
      transaction.onabort = () => {
        db.close()
        reject(transaction.error ?? read.error)
      }
    }
  })
}

/** Forgets the state saved as `key` in the database `name`. */
export function deleteState(name, key) {
  return run(name, "readwrite", (store) => store.delete(key)).then(() => undefined)
}

/**
 * Holds the lock on the database `name` until the function it resolves with
 * is called, so one core at a time keeps its state there: another page's, or
 * the one this page stopped, still saving. Rejects when the lock is not free
 * within `waitMs`. A browser without Web Locks resolves at once.
 */
export function lockState(name, waitMs) {
  if (typeof navigator === "undefined" || navigator.locks === undefined) {
    return Promise.resolve(() => {})
  }
  return new Promise((resolve, reject) => {
    navigator.locks
      .request(name, { signal: AbortSignal.timeout(waitMs) }, () => new Promise((release) => resolve(release)))
      .catch(reject)
  })
}
