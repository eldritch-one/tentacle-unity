// Copyright Tentacle. All Rights Reserved.
using System;
using System.Collections.Generic;
using System.Text;
using Tcl.Json;

namespace Tcl
{
    /// <summary>
    /// How Tentacle runs when it is embedded in the game rather than reached in
    /// the Tentacle app.
    /// </summary>
    public sealed class TentacleEmbeddedOptions
    {
        /// <summary>
        /// Where embedded Tentacle keeps what it remembers between runs, such as
        /// the signed-in accounts. Null or empty keeps nothing, so the player
        /// signs in again every run.
        /// </summary>
        public string DataDirectory;

        /// <summary>
        /// The client ID of your own Twitch application, to sign in with instead
        /// of Tentacle's. Null or empty uses Tentacle's.
        /// </summary>
        public string TwitchClientId;

        /// <summary>
        /// The client ID of your own Kick application, to sign in with instead
        /// of Tentacle's. Kick finishes a sign-in only with the application's
        /// client secret, so it needs <see cref="KickSignInServerUrl"/> too: one
        /// without the other refuses Kick sign-ins. Null or empty uses
        /// Tentacle's.
        /// </summary>
        public string KickClientId;

        /// <summary>
        /// The address of your Kick sign-in server, which holds your Kick
        /// application's client secret and finishes and renews sign-ins with it.
        /// Null or empty uses Tentacle's.
        /// </summary>
        public string KickSignInServerUrl;

        /// <summary>
        /// The client ID of your own Google application, to sign in to YouTube
        /// with. YouTube signs in only through a Google application of your own,
        /// since Tentacle has none: with neither this nor one the player set
        /// themselves, YouTube sign-ins are refused. Google asks a device for the
        /// application's client secret too, so it needs
        /// <see cref="YouTubeClientSecret"/>: one without the other refuses
        /// YouTube sign-ins.
        /// </summary>
        public string YouTubeClientId;

        /// <summary>
        /// The client secret of the Google application
        /// <see cref="YouTubeClientId"/> names. It ships with the game, as the
        /// client ID does, because Google treats a device's secret as public.
        /// </summary>
        public string YouTubeClientSecret;

        /// <summary>
        /// The config the game ships: the text of the files the Tentacle app
        /// exports (Data &gt; Export: Timers, Custom Events, Viewer
        /// Properties, and Bot), applied each time Tentacle starts. What each
        /// file defines wins by name, so a game update that ships a changed
        /// file brings its players' copies in line with it, and a change the
        /// game makes to one of those items while it runs lasts until the next
        /// start. What the files stop naming is removed, except a viewer
        /// property or collection, which is kept with every value viewers
        /// hold. What the game creates itself is never touched. A file
        /// Tentacle cannot read is skipped and reported in the log, and then
        /// nothing is removed. <see cref="Tentacle"/> fills this from the
        /// settings' config folder.
        /// </summary>
        public IList<string> ConfigFiles;

        /// <summary>
        /// What a Twitch sign-in may ask for, when the game needs less than
        /// everything Tentacle can use. Null may ask for everything, with the
        /// player choosing what to turn off.
        /// </summary>
        public PermissionPolicy TwitchPermissions;

        /// <summary>
        /// What a Kick sign-in may ask for, when the game needs less than
        /// everything Tentacle can use. Null may ask for everything, with the
        /// player choosing what to turn off.
        /// </summary>
        public PermissionPolicy KickPermissions;

        /// <summary>
        /// What a YouTube sign-in may ask for, when the game needs less than
        /// everything Tentacle can use. Null may ask for everything, with the
        /// player choosing what to turn off.
        /// </summary>
        public PermissionPolicy YouTubePermissions;

        /// <summary>
        /// In a WebGL player, the URL of the folder the core built for web pages
        /// loads from: the build's StreamingAssets/TentacleCore/, which
        /// <see cref="Tentacle"/> fills in. Not part of the core's settings.
        /// </summary>
        internal string BrowserCoreUrl;

        /// <summary>The options as the core reads them.</summary>
        internal byte[] ToConfigJson()
        {
            var members = new List<KeyValuePair<string, JsonValue>>();
            if (!string.IsNullOrEmpty(DataDirectory))
            {
                members.Add(JsonValue.Member("dataDirectory", JsonValue.FromString(DataDirectory)));
            }
            if (!string.IsNullOrEmpty(TwitchClientId))
            {
                members.Add(JsonValue.Member("twitchClientId", JsonValue.FromString(TwitchClientId)));
            }
            if (!string.IsNullOrEmpty(KickClientId))
            {
                members.Add(JsonValue.Member("kickClientId", JsonValue.FromString(KickClientId)));
            }
            if (!string.IsNullOrEmpty(KickSignInServerUrl))
            {
                members.Add(JsonValue.Member("kickSignInServerUrl", JsonValue.FromString(KickSignInServerUrl)));
            }
            if (!string.IsNullOrEmpty(YouTubeClientId))
            {
                members.Add(JsonValue.Member("youtubeClientId", JsonValue.FromString(YouTubeClientId)));
            }
            if (!string.IsNullOrEmpty(YouTubeClientSecret))
            {
                members.Add(JsonValue.Member("youtubeClientSecret", JsonValue.FromString(YouTubeClientSecret)));
            }
            if (ConfigFiles != null && ConfigFiles.Count > 0)
            {
                var files = new List<JsonValue>();
                foreach (var file in ConfigFiles)
                {
                    if (!string.IsNullOrEmpty(file)) files.Add(JsonValue.FromString(file));
                }
                members.Add(JsonValue.Member("configFiles", JsonValue.FromArray(files)));
            }
            var policies = new List<KeyValuePair<string, JsonValue>>();
            if (TwitchPermissions != null) policies.Add(JsonValue.Member("twitch", TwitchPermissions.ToJsonValue()));
            if (KickPermissions != null) policies.Add(JsonValue.Member("kick", KickPermissions.ToJsonValue()));
            if (YouTubePermissions != null) policies.Add(JsonValue.Member("youtube", YouTubePermissions.ToJsonValue()));
            if (policies.Count > 0) members.Add(JsonValue.Member("permissions", JsonValue.Object(policies.ToArray())));
            return Encoding.UTF8.GetBytes(JsonValue.Object(members.ToArray()).ToJson());
        }
    }

    // Unreal's FTclPermissionPolicy.
    /// <summary>
    /// One platform's permissions when Tentacle is embedded in the game: what
    /// every sign-in asks for besides chat, which is always asked for, and what
    /// a sign-in may also ask for unless the player turns it off. A sign-in never
    /// asks for a permission named in neither list.
    /// </summary>
    [Serializable]
    public sealed class PermissionPolicy
    {
        /// <summary>What every sign-in asks for besides chat, which the player cannot turn off.</summary>
        public List<PlatformPermission> Required = new List<PlatformPermission>();

        /// <summary>What a sign-in may also ask for, unless the player turns it off.</summary>
        public List<PlatformPermission> Optional = new List<PlatformPermission>();

        /// <summary>The policy as the core reads it.</summary>
        internal JsonValue ToJsonValue()
        {
            return JsonValue.Object(
                JsonValue.Member("required", Ids(Required)),
                JsonValue.Member("optional", Ids(Optional)));
        }

        /// <summary><paramref name="permissions"/> as a JSON array of their ids.</summary>
        private static JsonValue Ids(IList<PlatformPermission> permissions)
        {
            var ids = new List<JsonValue>();
            if (permissions != null)
            {
                foreach (var permission in permissions) ids.Add(JsonValue.FromString(Enums.ToWire(permission)));
            }
            return JsonValue.FromArray(ids);
        }
    }

    // One core per process, because a core is a whole Tentacle: its own Twitch
    // session, token refreshes and state on disk. Every embedded connection is a
    // session on it, as every WebSocket is on the app.
    /// <summary>
    /// The Tentacle core running inside this process, which embedded
    /// connections are sessions on. Started by the first embedded connection.
    /// </summary>
    public static class TentacleEmbeddedCore
    {
        private static readonly object Gate = new object();
        private static IntPtr core;
        private static bool unloadHooked;
        private static byte[] runningConfig;
        private static bool warnedOtherSettings;

        // Every connection open on the core, so stopping it closes each one
        // first: a transport nothing disposed (one left by a domain reload, or
        // a disconnect still closing in the background) would otherwise keep
        // its native handle, and its reader thread, for good.
        private static readonly HashSet<IOpenConnection> Open = new HashSet<IOpenConnection>();

        /// <summary>A connection the core closes as it stops.</summary>
        internal interface IOpenConnection
        {
            /// <summary>Ends the connection's reader and closes its handle.</summary>
            void Stop();
        }

        /// <summary>Remembers <paramref name="connection"/> until it stops.</summary>
        internal static void Track(IOpenConnection connection)
        {
            lock (Gate) Open.Add(connection);
        }

        /// <summary>Forgets <paramref name="connection"/>, which has stopped.</summary>
        internal static void Untrack(IOpenConnection connection)
        {
            lock (Gate) Open.Remove(connection);
        }

        /// <summary>How many connections are open on the core.</summary>
        internal static int OpenConnectionCount
        {
            get
            {
                lock (Gate) return Open.Count;
            }
        }

        /// <summary>Whether two configs are the same bytes.</summary>
        private static bool SameConfig(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return a == b;
            for (var i = 0; i < a.Length; i++)
            {
                if (a[i] != b[i]) return false;
            }
            return true;
        }

        /// <summary>Whether the core is running.</summary>
        public static bool IsRunning
        {
            get
            {
                lock (Gate) return core != IntPtr.Zero;
            }
        }

        /// <summary>
        /// The running core, started with <paramref name="options"/> if it is not
        /// running yet (a running core keeps the options it started with). Zero
        /// when it could not start. Throws <see cref="DllNotFoundException"/>
        /// when the native library is missing from this build.
        /// </summary>
        internal static IntPtr Acquire(TentacleEmbeddedOptions options)
        {
            lock (Gate)
            {
                var config = (options ?? new TentacleEmbeddedOptions()).ToConfigJson();
                if (core != IntPtr.Zero)
                {
                    // As Unreal's and Godot's do: a second start that asks for
                    // other settings gets the running core's, which says so once.
                    if (!warnedOtherSettings && !SameConfig(config, runningConfig))
                    {
                        warnedOtherSettings = true;
                        TentacleLog.Warn("Tentacle: the embedded core is already running with other Embedded settings; it keeps those until it restarts");
                    }
                    return core;
                }

                // A WebGL player loads the core from beside its other files, so
                // it is told where before it starts.
                if (TentacleCoreNative.InBrowser && options != null) TentacleBrowserCore.SetCoreUrl(options.BrowserCoreUrl);
                core = TentacleCoreNative.tcl_core_create(config, (UIntPtr)config.Length);
                if (core == IntPtr.Zero)
                {
                    TentacleLog.Error("Tentacle: the embedded core could not start");
                    return IntPtr.Zero;
                }
                runningConfig = config;
                warnedOtherSettings = false;

                if (!unloadHooked)
                {
                    // The native library outlives a domain reload, and so would a
                    // core nothing can reach any more, still holding its Twitch
                    // session open. Stopping it with the domain prevents that.
                    unloadHooked = true;
                    AppDomain.CurrentDomain.DomainUnload += (sender, args) => Shutdown();
                    AppDomain.CurrentDomain.ProcessExit += (sender, args) => Shutdown();
                }
                TentacleLog.Info("Tentacle: started the embedded core");
                return core;
            }
        }

        /// <summary>
        /// Stops the core, closing every embedded connection. The next embedded
        /// connection starts a fresh one. Safe to call when it is not running.
        /// </summary>
        public static void Shutdown()
        {
            IntPtr stopping;
            IOpenConnection[] open;
            lock (Gate)
            {
                stopping = core;
                core = IntPtr.Zero;
                runningConfig = null;
                warnedOtherSettings = false;
                open = new IOpenConnection[Open.Count];
                Open.CopyTo(open);
            }
            // The core first, which closes every session: each reader sees its
            // session end and reports it, as losing the core should be reported.
            // Handles stay valid after the core is gone, so closing them follows,
            // outside the lock, since stopping one waits for its reader.
            if (stopping != IntPtr.Zero)
            {
                TentacleCoreNative.tcl_core_destroy(stopping);
                TentacleLog.Info("Tentacle: stopped the embedded core");
            }
            foreach (var connection in open) connection.Stop();
        }
    }
}
