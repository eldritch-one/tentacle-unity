// Copyright Tentacle. All Rights Reserved.
using System;
using System.IO;
using System.Runtime.InteropServices;
using Tcl.Json;

namespace Tcl
{
    /// <summary>
    /// Where the running Tentacle app can be reached.
    ///
    /// Both ports have well-known defaults, but Tentacle falls back to an
    /// OS-assigned port when one is taken and publishes what it actually bound in
    /// a small discovery file. A plugin that hardcodes the defaults silently stops
    /// working after such a fallback, so discovery is the primary source and the
    /// defaults are only the last resort.
    ///
    /// Features:
    /// - Reads `sidecar.json` from Tentacle's data folder, with per-field fallback
    /// - Never throws: a missing, unreadable, or malformed file resolves to the
    ///   defaults, because Tentacle simply not running is the ordinary case
    /// </summary>
    public sealed class TentacleEndpoints
    {
        /// <summary>Default port of Tentacle's HTTP/tRPC API.</summary>
        public const int DefaultHttpPort = 47821;

        /// <summary>Default port of Tentacle's engine WebSocket listener.</summary>
        public const int DefaultEnginePort = 47822;

        /// <summary>Name of the discovery file Tentacle writes to its data folder.</summary>
        public const string DiscoveryFileName = "sidecar.json";

        /// <summary>Base URL of the tRPC API, e.g. "http://127.0.0.1:47821".</summary>
        public string HttpBaseUrl = "http://127.0.0.1:" + DefaultHttpPort;

        /// <summary>WebSocket URL of the engine listener, e.g. "ws://127.0.0.1:47822".</summary>
        public string EngineSocketUrl = "ws://127.0.0.1:" + DefaultEnginePort;

        /// <summary>
        /// True when these came out of the discovery file rather than the
        /// compiled-in defaults. Surfaced so the runtime can say which it used.
        /// </summary>
        public bool FromDiscoveryFile;

        /// <summary>
        /// True when Tentacle answers the procedures over the engine connection
        /// rather than over HTTP, as Tentacle embedded in the game does. Calls
        /// then still go through the same HTTP client, and nothing reaches the
        /// network.
        /// </summary>
        public bool ProceduresOverConnection;

        /// <summary>
        /// Tentacle's data folder, where the discovery file and the SQLite
        /// database live, wherever the app keeps it: %APPDATA%\Tentacle on
        /// Windows, ~/Library/Application Support/Tentacle on macOS, and
        /// $XDG_DATA_HOME/Tentacle (~/.local/share/Tentacle by default) on Linux.
        /// </summary>
        public static string DefaultDataDirectory()
        {
            try
            {
                return DefaultDataDirectory(
                    CurrentDataFolderSystem(),
                    Environment.GetEnvironmentVariable,
                    () => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
            }
            catch (Exception exception)
            {
                // A sandboxed player can refuse to resolve a special folder.
                TentacleLog.Warn("Tentacle: could not resolve the data folder: " + exception.Message);
                return null;
            }
        }

        /// <summary>The operating systems whose data folders differ.</summary>
        internal enum DataFolderSystem
        {
            Windows,
            MacOS,
            Linux,
        }

        /// <summary>The operating system this runs on, as far as the data folder goes.</summary>
        internal static DataFolderSystem CurrentDataFolderSystem()
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return DataFolderSystem.Windows;
            if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX)) return DataFolderSystem.MacOS;
            return DataFolderSystem.Linux;
        }

        // Only Windows asks .NET for the folder: off Windows, .NET and Mono resolve
        // SpecialFolder.ApplicationData to ~/.config, which is not where the app
        // keeps its data. Elsewhere this follows the app's own lookup (Tauri's
        // data_dir), which ignores an XDG_DATA_HOME that is not an absolute path,
        // as the XDG base-directory spec says to.
        /// <summary>
        /// Tentacle's data folder on <paramref name="system"/>, from its
        /// <paramref name="environment"/> variables and, on Windows, its
        /// <paramref name="applicationData"/> folder. Null when neither names a
        /// home.
        /// </summary>
        internal static string DefaultDataDirectory(
            DataFolderSystem system,
            Func<string, string> environment,
            Func<string> applicationData)
        {
            switch (system)
            {
                case DataFolderSystem.Windows:
                    var appData = applicationData();
                    return string.IsNullOrEmpty(appData) ? null : Path.Combine(appData, DataFolderName);
                case DataFolderSystem.MacOS:
                    var macHome = environment("HOME");
                    return string.IsNullOrEmpty(macHome)
                        ? null
                        : Path.Combine(macHome, "Library", "Application Support", DataFolderName);
                default:
                    var dataHome = environment("XDG_DATA_HOME");
                    if (!string.IsNullOrEmpty(dataHome) && Path.IsPathRooted(dataHome))
                        return Path.Combine(dataHome, DataFolderName);
                    var home = environment("HOME");
                    return string.IsNullOrEmpty(home) ? null : Path.Combine(home, ".local", "share", DataFolderName);
            }
        }

        /// <summary>The name of Tentacle's data folder, the same on every platform.</summary>
        private const string DataFolderName = "Tentacle";

        /// <summary>
        /// The endpoints of Tentacle embedded in the game, which has no HTTP API:
        /// it answers the procedures over the engine connection
        /// (<see cref="ProceduresOverConnection"/>).
        /// </summary>
        public static TentacleEndpoints Embedded()
        {
            return new TentacleEndpoints
            {
                HttpBaseUrl = EmbeddedHttpBaseUrl,
                EngineSocketUrl = EmbeddedSocketUrl,
                ProceduresOverConnection = true,
            };
        }

        /// <summary>What <see cref="EngineSocketUrl"/> reads for Tentacle embedded in the game.</summary>
        public const string EmbeddedSocketUrl = "tentacle-embedded:";

        // The .invalid top-level domain is reserved (RFC 2606), so should a call
        // ever miss the connection it cannot reach a real host.
        /// <summary>
        /// What <see cref="HttpBaseUrl"/> reads for Tentacle embedded in the game:
        /// a name for the procedures' URLs, which no request is sent to.
        /// </summary>
        public const string EmbeddedHttpBaseUrl = "http://embedded.tentacle.invalid";

        /// <summary>
        /// Resolves the endpoints, preferring what Tentacle published in
        /// <paramref name="dataDirectory"/> (null means the default folder).
        /// Always returns usable endpoints.
        /// </summary>
        public static TentacleEndpoints Resolve(string dataDirectory = null)
        {
            var endpoints = new TentacleEndpoints();

            var directory = string.IsNullOrEmpty(dataDirectory) ? DefaultDataDirectory() : dataDirectory;
            if (string.IsNullOrEmpty(directory)) return endpoints;

            var text = ReadDiscoveryFile(Path.Combine(directory, DiscoveryFileName));
            if (text == null) return endpoints;

            var json = JsonValue.ParseOrNull(text);
            if (json == null || json.Kind != JsonKind.Object)
            {
                TentacleLog.Warn("Tentacle: " + DiscoveryFileName + " is not a JSON object; using the default ports");
                return endpoints;
            }

            // Each field falls back independently: the sidecar omits the engine
            // keys entirely when its listener could not start, and the HTTP half
            // is still usable in that state.
            var httpBaseUrl = JsonRead.ReadOptionalString(json, "baseUrl");
            var httpPort = JsonRead.ReadNullableInt32(json, "port");
            if (!string.IsNullOrEmpty(httpBaseUrl))
            {
                endpoints.HttpBaseUrl = httpBaseUrl;
                endpoints.FromDiscoveryFile = true;
            }
            else if (httpPort.HasValue && httpPort.Value > 0)
            {
                endpoints.HttpBaseUrl = "http://127.0.0.1:" + httpPort.Value;
                endpoints.FromDiscoveryFile = true;
            }

            var engineUrl = JsonRead.ReadOptionalString(json, "engineUrl");
            var enginePort = JsonRead.ReadNullableInt32(json, "enginePort");
            if (!string.IsNullOrEmpty(engineUrl))
            {
                endpoints.EngineSocketUrl = engineUrl;
                endpoints.FromDiscoveryFile = true;
            }
            else if (enginePort.HasValue && enginePort.Value > 0)
            {
                endpoints.EngineSocketUrl = "ws://127.0.0.1:" + enginePort.Value;
                endpoints.FromDiscoveryFile = true;
            }

            return endpoints;
        }

        /// <summary>
        /// Reads the discovery file, or null when it is absent or unreadable.
        /// Tentacle rewrites this file while it starts, so a sharing violation
        /// or a half-written file is a normal race, not an error.
        /// </summary>
        private static string ReadDiscoveryFile(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var reader = new StreamReader(stream))
                {
                    return reader.ReadToEnd();
                }
            }
            catch (Exception exception)
            {
                TentacleLog.Warn("Tentacle: could not read " + path + ": " + exception.Message);
                return null;
            }
        }
    }
}
