// The page around the browser core (ELD-280), in JavaScript because whether
// there is a document at all (a worker has none) is a line here.

/**
 * Calls `callback` whenever the page is about to be left, hidden, or put
 * away: the last moments it may run, since a browser can close or freeze a
 * hidden page at any time.
 *
 * Leaving starts with `beforeunload`, as the browser starts loading the next
 * page, and the page is torn down soon after `pagehide`, as that page arrives
 * (ELD-473). A save started only at `pagehide` raced that teardown and was
 * lost now and then when the page was reloaded right after a change, so a
 * save starts at `beforeunload` too, while the next page is still on its way.
 * A page that stays after all has saved once more, which changes nothing.
 */
export function whenHidden(callback) {
  if (typeof document !== "undefined") {
    document.addEventListener("visibilitychange", () => {
      if (document.visibilityState === "hidden") callback()
    })
  }
  if (typeof addEventListener === "function") {
    addEventListener("beforeunload", () => callback())
    addEventListener("pagehide", () => callback())
  }
}
