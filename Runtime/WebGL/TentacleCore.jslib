// Copyright Tentacle. All Rights Reserved.
//
// Tentacle's core in a WebGL player (ELD-473): the C ABI the package calls on
// every other platform (crates/tentacle-ffi, TentacleCoreNative.cs), here over
// the core built for web pages, the tentacle-core-browser build a WebGL build
// carries in StreamingAssets/TentacleCore (CoreInWebBuilds.cs puts it there).
//
// Nothing calls back into C#: the game polls each connection from its frame,
// as it polls the native library's, so there are no function pointers to keep
// alive and nothing that differs between Unity versions. The core hands each
// connection's frames to a listener, which queues them here; text crosses the
// heap as UTF-8.
//
// The core loads as an ES module with a dynamic import, which works with any
// WebGL template and from any page address. The import is built at run time,
// because older Unity versions' Emscripten cannot parse one. The module fetches
// its WebAssembly from beside itself. A load that fails closes every
// connection, and the reason is kept for tcl_web_problem; the next connection
// tries again.
//
// External objects (the module, its connections) are reached by quoted names,
// so a minifier never renames them.

var TentacleCoreLibrary = {
  $TentacleCore: {
    /** The URL of the folder holding the core, as tcl_web_set_core_url named it. */
    coreUrl: "",
    /** The settings tcl_core_create was given, as JSON text. */
    config: "",
    /** Whether the game wants the core running: from tcl_core_create to tcl_core_destroy. */
    wanted: false,
    /** The core's module, once it has loaded. */
    module: null,
    /** Whether the module was started with the settings. */
    started: false,
    /** Whether a load is under way. */
    loading: false,
    /** How many loads were tried, so a retry names the module afresh. */
    attempts: 0,
    /** Why the core could not load or start, or empty. */
    problem: "",
    /** The config files a WebGL build carries, as their texts, once loaded. */
    configFiles: null,
    /** The open connections by id. */
    connections: {},
    nextId: 1,
    /** A sign-in page the browser would not open yet, or null. */
    waitingUrl: null,

    /** The UTF-8 text at `pointer`, `length` bytes long. */
    text: function (pointer, length) {
      return new TextDecoder().decode(HEAPU8.slice(pointer, pointer + length));
    },

    /** Writes `text` as UTF-8 at `buffer`: its length, or minus the size needed when it does not fit. */
    write: function (text, buffer, capacity) {
      var bytes = new TextEncoder().encode(text);
      if (bytes.length > capacity) return -bytes.length;
      HEAPU8.set(bytes, buffer);
      return bytes.length;
    },

    /** Imports the module at `url`, through a function made at run time. */
    importModule: function (url) {
      return (new Function("url", "return import(url)"))(url);
    },

    /** The folder holding the core, as an absolute URL. */
    folder: function () {
      var named = TentacleCore.coreUrl || "StreamingAssets/TentacleCore/";
      if (named.charAt(named.length - 1) !== "/") named += "/";
      return new URL(named, document.baseURI).href;
    },

    /** Loads the module and the config files beside it, then starts the core if it is still wanted. */
    load: function () {
      if (TentacleCore.loading || TentacleCore.module !== null) return;
      TentacleCore.loading = true;
      TentacleCore.attempts += 1;
      var folder = TentacleCore.folder();
      // A page remembers an import that failed, so a retry asks for it anew.
      var moduleUrl = folder + "tentacle_wasm.js" + (TentacleCore.attempts > 1 ? "?attempt=" + TentacleCore.attempts : "");
      var loadModule = TentacleCore.importModule(moduleUrl).then(function (module) {
        return module["default"]().then(function () { return module; });
      });
      var loadConfigFiles = fetch(folder + "config-files.json").then(function (response) {
        if (!response.ok) throw new Error("HTTP " + response.status);
        return response.json();
      }).catch(function (error) {
        console.warn("Tentacle: could not read the config files a WebGL build carries (" + folder + "config-files.json), so the core starts without them: " + error);
        return [];
      });
      Promise.all([loadModule, loadConfigFiles]).then(function (loaded) {
        TentacleCore.loading = false;
        TentacleCore.module = loaded[0];
        TentacleCore.configFiles = Array.isArray(loaded[1]) ? loaded[1] : [];
        TentacleCore.problem = "";
        if (TentacleCore.wanted) TentacleCore.begin();
      }, function (error) {
        TentacleCore.loading = false;
        TentacleCore.fail("it could not be loaded from " + moduleUrl + " (" + (error && error.message ? error.message : String(error)) + ")");
      });
    },

    /** Starts the loaded core with the game's settings, and connects what waited for it. */
    begin: function () {
      if (TentacleCore.started) return;
      var config;
      try {
        config = TentacleCore.config.trim() === "" ? {} : JSON.parse(TentacleCore.config);
        if (!Array.isArray(config.configFiles) || config.configFiles.length === 0) {
          config.configFiles = TentacleCore.configFiles || [];
        }
        TentacleCore.module["start"](JSON.stringify(config));
      } catch (error) {
        TentacleCore.fail("it did not start (" + (error && error.message ? error.message : String(error)) + ")");
        return;
      }
      TentacleCore.started = true;
      for (var id in TentacleCore.connections) TentacleCore.attach(TentacleCore.connections[id]);
    },

    /** Closes every connection waiting for a core that cannot start, and keeps why. */
    fail: function (problem) {
      TentacleCore.problem = problem;
      for (var id in TentacleCore.connections) {
        var connection = TentacleCore.connections[id];
        if (connection.live === null) connection.closed = true;
      }
    },

    /** Opens `connection` on the running core, sending what the game sent meanwhile. */
    attach: function (connection) {
      if (connection.live !== null || connection.closed) return;
      var live = TentacleCore.module["connect"]();
      if (live === null || live === undefined) {
        connection.closed = true;
        return;
      }
      connection.live = live;
      live["listen"](function (frames) {
        for (var i = 0; i < frames.length; i++) connection.inbox.push(frames[i]);
      }, function () {
        connection.closed = true;
      });
      var waiting = connection.outbox;
      connection.outbox = [];
      for (var i = 0; i < waiting.length; i++) live["send"](waiting[i]);
    },

    /**
     * Opens `url` in a new tab. A browser opens one only for a click or key
     * press, and a sign-in page is asked for a moment after one, so when it
     * refuses, the next click or key press on the page opens it.
     */
    openUrl: function (url) {
      var opened = null;
      try {
        opened = window.open(url, "_blank");
      } catch (error) {
        opened = null;
      }
      if (opened) {
        try { opened.opener = null; } catch (error) { /* another origin's window */ }
        return;
      }
      var listening = TentacleCore.waitingUrl !== null;
      TentacleCore.waitingUrl = url;
      if (listening) return;
      var openWaiting = function () {
        document.removeEventListener("pointerup", openWaiting, true);
        document.removeEventListener("keyup", openWaiting, true);
        var waiting = TentacleCore.waitingUrl;
        TentacleCore.waitingUrl = null;
        if (waiting === null) return;
        var reopened = window.open(waiting, "_blank");
        if (reopened) {
          try { reopened.opener = null; } catch (error) { /* another origin's window */ }
        }
      };
      document.addEventListener("pointerup", openWaiting, true);
      document.addEventListener("keyup", openWaiting, true);
    }
  },

  tcl_version: function () {
    // Nothing in a player asks; the C# reads the core's version from its welcome.
    return 0;
  },

  tcl_web_set_core_url: function (url, length) {
    TentacleCore.coreUrl = TentacleCore.text(url, length);
  },

  tcl_core_create: function (config, length) {
    TentacleCore.config = TentacleCore.text(config, length);
    TentacleCore.wanted = true;
    TentacleCore.started = false;
    if (TentacleCore.module !== null) TentacleCore.begin();
    else TentacleCore.load();
    return 1;
  },

  tcl_core_destroy: function (core) {
    TentacleCore.wanted = false;
    if (TentacleCore.started) TentacleCore.module["stop"]();
    TentacleCore.started = false;
    for (var id in TentacleCore.connections) TentacleCore.connections[id].closed = true;
  },

  tcl_connection_open: function (core) {
    if (!TentacleCore.wanted) return 0;
    var id = TentacleCore.nextId++;
    var connection = { inbox: [], outbox: [], live: null, closed: false };
    TentacleCore.connections[id] = connection;
    if (TentacleCore.started) TentacleCore.attach(connection);
    else if (TentacleCore.module === null) TentacleCore.load();
    // A core that loaded but would not start keeps its problem: only a new
    // tcl_core_create starts it again.
    else connection.closed = TentacleCore.problem !== "";
    return id;
  },

  tcl_connection_send: function (id, frame, length) {
    var connection = TentacleCore.connections[id];
    if (!connection || connection.closed) return 1;
    var text = TentacleCore.text(frame, length);
    if (connection.live === null) {
      connection.outbox.push(text);
      return 0;
    }
    return connection.live["send"](text) ? 0 : 1;
  },

  tcl_connection_poll: function (id, buffer, capacity) {
    var connection = TentacleCore.connections[id];
    if (!connection || connection.inbox.length === 0) return 0;
    var written = TentacleCore.write(connection.inbox[0], buffer, capacity);
    if (written >= 0) connection.inbox.shift();
    return written;
  },

  tcl_connection_wait: function (id, timeoutMilliseconds) {
    // A page cannot wait: answers at once whether there is something to read.
    var connection = TentacleCore.connections[id];
    return !connection || connection.closed || connection.inbox.length > 0 ? 1 : 0;
  },

  tcl_connection_is_closed: function (id) {
    var connection = TentacleCore.connections[id];
    return !connection || (connection.closed && connection.inbox.length === 0) ? 1 : 0;
  },

  tcl_connection_close: function (id) {
    var connection = TentacleCore.connections[id];
    if (!connection) return;
    delete TentacleCore.connections[id];
    connection.closed = true;
    if (connection.live !== null) connection.live["close"]();
  },

  tcl_web_problem: function (buffer, capacity) {
    if (TentacleCore.problem === "") return 0;
    return TentacleCore.write(TentacleCore.problem, buffer, capacity);
  },

  tcl_web_open_url: function (url, length) {
    TentacleCore.openUrl(TentacleCore.text(url, length));
  }
};

autoAddDeps(TentacleCoreLibrary, "$TentacleCore");
mergeInto(LibraryManager.library, TentacleCoreLibrary);
