// Copyright Tentacle. All Rights Reserved.
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Tcl.Json;

namespace Tcl
{
    // Unreal's UTentacle_Connections, under the same names, which follow the
    // Connections_* messages. Godot's Object owns connect() and disconnect(),
    // so Godot spells those two connect_platform() and disconnect_platform(),
    // inside Godot, rather than every plugin giving them up.
    /// <summary>
    /// Connecting the streaming platforms from the game, which signs the player
    /// in, and each platform's connection as Tentacle reports it.
    ///
    /// This is for Tentacle embedded in the game (a mode set to <c>TentacleMode.Embedded</c>),
    /// where the game signs the player in itself. The Tentacle app has its own
    /// sign-in, so with the app none of these messages are answered.
    ///
    /// <see cref="SignInAsync"/> does all of signing in at once, and
    /// <see cref="CreateSignInController"/> is the logic of a sign-in button of
    /// your own design (the <c>SignInButton</c> component runs one). For finer
    /// control, <see cref="Connect"/> starts it: <see cref="OnConnectPrompt"/>
    /// says what to show (open the page in a browser, and show the code in case
    /// it asks), and <see cref="OnConnectResult"/> how it ended. The account
    /// stays signed in across runs until <see cref="Disconnect"/>.
    ///
    /// Features:
    /// - <see cref="OnConnectionChanged"/> and <see cref="GetConnection"/> say
    ///   whether each platform is live and which account is signed in, including
    ///   one that must sign in again
    /// - <see cref="HasPermission"/> says whether the account lets Tentacle do
    ///   something, and <see cref="OnPermissionNeeded"/> is raised when Tentacle
    ///   refused a request because it doesn't
    /// - Every call is fire-and-forget; its outcome arrives as an event
    /// </summary>
    public sealed class Tentacle_Connections
    {
        private readonly TentacleClient client;
        private readonly Dictionary<StreamPlatform, PlatformConnection> connections =
            new Dictionary<StreamPlatform, PlatformConnection>();

        // Each platform's SignInAsync in progress. Tentacle drops an attempt a
        // new Connect replaces without reporting it, so a new sign-in ends the
        // one it replaces itself, or that call would never finish.
        private readonly Dictionary<StreamPlatform, PendingSignIn> signIns =
            new Dictionary<StreamPlatform, PendingSignIn>();

        /// <summary>A SignInAsync call waiting on its result.</summary>
        private sealed class PendingSignIn
        {
            public TaskCompletionSource<PlatformConnectionResult> Completion;
            public bool OpenBrowser;
            public Action<PlatformConnectionPrompt> OnPrompt;
            public CancellationTokenRegistration Cancellation;
        }

        // Every live sign-in controller, which the client's pump keeps current for
        // the countdown, and which hears each message here before the events do.
        private readonly List<SignInController> signInControllers = new List<SignInController>();

        // The platforms the game asked to sign out of before a session opened,
        // which the next session hears, so the player is not quietly left signed
        // in. Only with Tentacle embedded in the game: the app's session belongs
        // to the streamer, and a held Disconnect would sign them out of the app
        // whenever it next came up.
        private readonly HashSet<StreamPlatform> heldDisconnects = new HashSet<StreamPlatform>();

        // The platforms a message was ignored for, so each is logged once.
        private readonly HashSet<string> unknownPlatforms = new HashSet<string>(StringComparer.Ordinal);

        // Runtime/Unity sets this to Application.OpenURL; the core references
        // no UnityEngine. Tests capture it.
        /// <summary>Opens a sign-in page in the player's browser, or null to open nothing.</summary>
        internal Action<string> OpenUrl { get; set; }

        /// <summary>Whether Tentacle runs inside the game, where the game signs the player in.</summary>
        internal bool IsEmbedded
        {
            get { return client.IsEmbedded; }
        }

        /// <summary>The client's clock, in seconds.</summary>
        internal double NowSeconds
        {
            get { return client.Clock.NowSeconds; }
        }

        /// <summary>
        /// Raised when a platform's connection changes, and once for each
        /// platform as a session opens. <see cref="GetConnection"/> already
        /// returns the new connection when it is raised.
        /// </summary>
        public event Action<PlatformConnection> OnConnectionChanged;

        /// <summary>
        /// Raised when connecting needs the player: open <see cref="PlatformConnectionPrompt.Url"/>
        /// in a browser, and show <see cref="PlatformConnectionPrompt.UserCode"/>
        /// (when there is one) in case the page asks for it.
        /// </summary>
        public event Action<PlatformConnectionPrompt> OnConnectPrompt;

        /// <summary>Raised when connecting ends: connected, denied, expired, cancelled, or failed.</summary>
        public event Action<PlatformConnectionResult> OnConnectResult;

        /// <summary>
        /// Raised when Tentacle refused a request, or a chat message, because the
        /// account has not allowed a permission it needs. Offer the player to sign
        /// in again with one of <see cref="PlatformPermissionNeeded.Permissions"/>
        /// turned on. Each one is also logged as an error.
        /// </summary>
        public event Action<PlatformPermissionNeeded> OnPermissionNeeded;

        internal Tentacle_Connections(TentacleClient client)
        {
            this.client = client;
        }

        /// <summary>
        /// A platform's connection as Tentacle last reported it, or null before
        /// it has reported one.
        /// </summary>
        public PlatformConnection GetConnection(StreamPlatform platform)
        {
            PlatformConnection connection;
            return connections.TryGetValue(platform, out connection) ? connection : null;
        }

        /// <summary>
        /// Whether the account signed in to <paramref name="platform"/> lets
        /// Tentacle do what <paramref name="permission"/> covers, as Tentacle last
        /// reported. False with no account.
        /// </summary>
        public bool HasPermission(StreamPlatform platform, PlatformPermission permission)
        {
            var allowed = GetConnection(platform)?.Permissions?.Allowed;
            return allowed != null && allowed.Contains(permission);
        }

        /// <summary>
        /// Signs the player in to <paramref name="platform"/> in one call, as the
        /// Connections widget's button does: Tentacle connects it, the sign-in
        /// page opens in the player's browser unless
        /// <paramref name="openBrowser"/> is false, and the task finishes with
        /// how it ended. <paramref name="onPrompt"/> is called as the page opens,
        /// with the code to show for Twitch and YouTube. Signing in to the same
        /// platform again finishes this call as cancelled, and so does
        /// <paramref name="cancellationToken"/>. With the Tentacle app, which has
        /// its own sign-in, it finishes at once as an error.
        /// <paramref name="permissions"/> is what to ask for besides what the game
        /// requires, as <see cref="Connect"/> takes it.
        /// </summary>
        public Task<PlatformConnectionResult> SignInAsync(
            StreamPlatform platform,
            bool openBrowser = true,
            Action<PlatformConnectionPrompt> onPrompt = null,
            IList<PlatformPermission> permissions = null,
            CancellationToken cancellationToken = default)
        {
            if (!client.IsEmbedded)
            {
                return Task.FromResult(new PlatformConnectionResult
                {
                    Platform = platform,
                    Outcome = PlatformConnectionOutcome.Error,
                    Message = "Twitch, Kick, and YouTube connect through the Tentacle app",
                });
            }

            var pending = new PendingSignIn
            {
                Completion = new TaskCompletionSource<PlatformConnectionResult>(TaskCreationOptions.RunContinuationsAsynchronously),
                OpenBrowser = openBrowser,
                OnPrompt = onPrompt,
            };
            PendingSignIn replaced;
            lock (signIns)
            {
                signIns.TryGetValue(platform, out replaced);
                signIns[platform] = pending;
            }
            if (replaced != null) Finish(replaced, Cancelled(platform));

            Connect(platform, permissions);
            if (cancellationToken.CanBeCanceled)
            {
                pending.Cancellation = cancellationToken.Register(() =>
                {
                    if (Take(platform, pending))
                    {
                        CancelConnect(platform);
                        Finish(pending, Cancelled(platform));
                    }
                });
            }
            return pending.Completion.Task;
        }

        /// <summary>
        /// Signs the player in to <paramref name="platform"/> as the overload
        /// taking permissions does, asking for everything the player has not
        /// turned off.
        /// </summary>
        // The signature from before a sign-in could name its permissions, kept so
        // a cancellation token passed by position, and code built against it, still
        // compile and run. No parameter is optional, so it is never ambiguous with
        // the overload above, not even for a token of default.
        public Task<PlatformConnectionResult> SignInAsync(
            StreamPlatform platform,
            bool openBrowser,
            Action<PlatformConnectionPrompt> onPrompt,
            CancellationToken cancellationToken)
        {
            return SignInAsync(platform, openBrowser, onPrompt, null, cancellationToken);
        }

        /// <summary>
        /// A sign-in controller for <paramref name="platform"/>: the logic of a
        /// sign-in button with no look of its own, for a button of your own
        /// design. It opens the sign-in page in the player's browser unless
        /// <paramref name="openBrowser"/> is false. Dispose it when the button
        /// goes away. The <c>SignInButton</c> component makes one for you.
        /// </summary>
        public SignInController CreateSignInController(StreamPlatform platform, bool openBrowser = true)
        {
            var controller = new SignInController(this, platform, openBrowser);
            signInControllers.Add(controller);
            return controller;
        }

        /// <summary>Lets a disposed controller go.</summary>
        internal void Forget(SignInController controller)
        {
            signInControllers.Remove(controller);
        }

        /// <summary>Keeps every sign-in controller current, for the countdown while signing in; the client's pump calls it.</summary>
        internal void Tick()
        {
            // Backwards, and by index: a handler may dispose its controller.
            for (var index = signInControllers.Count - 1; index >= 0; index--)
            {
                if (index < signInControllers.Count) signInControllers[index].Refresh();
            }
        }

        /// <summary>
        /// Starts connecting <paramref name="platform"/>, which signs the player
        /// in, replacing any attempt already in progress.
        /// <see cref="OnConnectPrompt"/> follows with what to show them.
        /// <paramref name="permissions"/> is what to ask for besides what the game
        /// requires, such as the features the player turned on in the game's own
        /// settings. Null or empty asks for everything the player has not turned
        /// off; to ask for only what the game requires, name
        /// <see cref="PlatformPermission.Chat"/>.
        /// </summary>
        public void Connect(StreamPlatform platform, IList<PlatformPermission> permissions)
        {
            lock (heldDisconnects) heldDisconnects.Remove(platform);
            Send("Connections_Connect", platform, permissions);
        }

        /// <summary>
        /// Starts connecting <paramref name="platform"/> as the overload taking
        /// permissions does, asking for everything the player has not turned off.
        /// </summary>
        // Its own overload rather than a default for permissions, so it works as a
        // method group, such as a UnityEvent's listener, and code built against it
        // from before permissions came in still finds it.
        public void Connect(StreamPlatform platform)
        {
            Connect(platform, null);
        }

        /// <summary>
        /// Turns <paramref name="permissions"/> off for the account signed in to
        /// <paramref name="platform"/> without signing in again, such as ones the
        /// player said no to after an update of the game asked for more. The next
        /// sign-in leaves them out.
        /// </summary>
        public void DeclinePermissions(StreamPlatform platform, IList<PlatformPermission> permissions)
        {
            if (permissions == null || permissions.Count == 0) return;
            Send("Connections_DeclinePermissions", platform, permissions);
        }

        /// <summary>Abandons the connection attempt in progress on <paramref name="platform"/>.</summary>
        public void CancelConnect(StreamPlatform platform)
        {
            Send("Connections_CancelConnect", platform);
        }

        /// <summary>
        /// Disconnects <paramref name="platform"/>, signing its account out and
        /// forgetting it. <see cref="OnConnectionChanged"/> follows, with the
        /// platform's <see cref="PlatformConnection.Status"/> Disconnected and no
        /// <see cref="PlatformConnection.Account"/>. Called before Tentacle has
        /// connected, it waits for the session to open, unless
        /// <see cref="Connect"/> asks for the platform first. Once the game is
        /// shutting down Tentacle has stopped, so call it before the game quits.
        /// </summary>
        public void Disconnect(StreamPlatform platform)
        {
            if (client.ConnectionStatus != ConnectionStatus.Connected && client.IsEmbedded)
            {
                bool first;
                lock (heldDisconnects) first = heldDisconnects.Add(platform);
                if (first) TentacleLog.Info("Tentacle: holding Connections_Disconnect for " + Enums.ToWire(platform) + " until Tentacle has connected");
                return;
            }
            Send("Connections_Disconnect", platform);
        }

        /// <summary>Sends every Disconnect the game asked for before this session opened; the client calls it as one does.</summary>
        internal void SendHeldDisconnects()
        {
            // A session with the app, finishing after the game moved to Embedded
            // mode, is not where they are going.
            if (!client.OnEmbeddedRoute) return;
            foreach (var platform in TakeHeldDisconnects()) Send("Connections_Disconnect", platform);
        }

        /// <summary>Gives up every Disconnect still held, saying why, as the game leaves Embedded mode or the client closes.</summary>
        internal void DropHeldDisconnects(string why)
        {
            foreach (var platform in TakeHeldDisconnects())
            {
                TentacleLog.Warn("Tentacle: dropping Connections_Disconnect for " + Enums.ToWire(platform) + "; " + why);
            }
        }

        /// <summary>Empties the held Disconnects and returns them.</summary>
        private StreamPlatform[] TakeHeldDisconnects()
        {
            lock (heldDisconnects)
            {
                var held = new StreamPlatform[heldDisconnects.Count];
                heldDisconnects.CopyTo(held);
                heldDisconnects.Clear();
                return held;
            }
        }

        private void Send(string messageType, StreamPlatform platform, IList<PlatformPermission> permissions = null)
        {
            var members = new List<KeyValuePair<string, JsonValue>>
            {
                JsonValue.Member("platform", JsonValue.FromString(Enums.ToWire(platform))),
            };
            if (permissions != null && permissions.Count > 0)
            {
                var ids = new List<JsonValue>(permissions.Count);
                foreach (var permission in permissions) ids.Add(JsonValue.FromString(Enums.ToWire(permission)));
                members.Add(JsonValue.Member("permissions", JsonValue.FromArray(ids)));
            }
            client.SendSocketMessage(messageType, JsonValue.Object(members.ToArray()));
        }

        /// <summary>Takes one <c>Connections_Status</c> payload, and returns the connection it reported, or null for none.</summary>
        internal PlatformConnection HandleStatus(JsonValue payload)
        {
            if (!IsForKnownPlatform(payload)) return null;
            var connection = PlatformConnection.Parse(payload);
            if (connection == null) return null;
            connections[connection.Platform] = connection;
            foreach (var controller in signInControllers.ToArray()) controller.Refresh();
            TentacleHandlers.Raise(OnConnectionChanged, connection, "connections");
            return connection;
        }

        internal void HandlePrompt(JsonValue payload)
        {
            if (!IsForKnownPlatform(payload)) return;
            var prompt = PlatformConnectionPrompt.Parse(payload);
            if (prompt == null) return;
            PendingSignIn pending;
            lock (signIns) signIns.TryGetValue(prompt.Platform, out pending);
            if (pending != null)
            {
                if (pending.OpenBrowser && OpenUrl != null) TentacleHandlers.Raise(OpenUrl, prompt.Url, "sign-in page");
                TentacleHandlers.Raise(pending.OnPrompt, prompt, "sign-in prompt");
            }
            foreach (var controller in signInControllers.ToArray()) controller.HandlePrompt(prompt);
            TentacleHandlers.Raise(OnConnectPrompt, prompt, "connections");
        }

        internal void HandleResult(JsonValue payload)
        {
            if (!IsForKnownPlatform(payload)) return;
            var result = PlatformConnectionResult.Parse(payload);
            if (result == null) return;
            PendingSignIn pending;
            lock (signIns) signIns.TryGetValue(result.Platform, out pending);
            if (pending != null && Take(result.Platform, pending)) Finish(pending, result);
            foreach (var controller in signInControllers.ToArray()) controller.HandleResult(result);
            TentacleHandlers.Raise(OnConnectResult, result, "connections");
        }

        internal void HandlePermissionNeeded(JsonValue payload)
        {
            if (!IsForKnownPlatform(payload)) return;
            var needed = PlatformPermissionNeeded.Parse(payload);
            if (needed == null) return;
            // An error rather than a warning: what the game asked for did not
            // happen, and the player has to do something about it.
            TentacleLog.Error("Tentacle: " + PermissionNeededMessage(needed));
            TentacleHandlers.Raise(OnPermissionNeeded, needed, "connections");
        }

        /// <summary>
        /// Whether a <c>Connections_*</c> payload is about a platform this version
        /// knows. A newer Tentacle reports platforms this version predates, and
        /// reading one as the enum's first member would file its connection,
        /// sign-in, or refusal under Twitch, so it is ignored instead, and logged
        /// once per platform.
        /// </summary>
        private bool IsForKnownPlatform(JsonValue payload)
        {
            var platform = payload != null ? JsonRead.ReadOptionalString(payload, "platform") ?? "" : "";
            StreamPlatform known;
            if (Enums.TryToStreamPlatform(platform, out known)) return true;
            bool first;
            lock (unknownPlatforms) first = unknownPlatforms.Add(platform);
            if (first) TentacleLog.Warn("Tentacle: ignoring \"" + platform + "\", a platform this version of the plugin doesn't know.");
            return false;
        }

        /// <summary>
        /// What a refused request is logged as: what needed which permissions, by the names the
        /// Tentacle app shows, and what to do about it.
        /// </summary>
        // Tentacle's core and the other plugins word it the same way.
        private static string PermissionNeededMessage(PlatformPermissionNeeded needed)
        {
            var names = needed.PermissionNames ?? new List<string>();
            var platform = ConnectionsWidgetRow.PlatformName(needed.Platform);
            if (names.Count == 0) return needed.Request + " needs a " + platform + " permission this account hasn't allowed.";
            var which = names.Count > 1 ? "one of them" : "it";
            return needed.Request + " needs the " + QuietEventWarnings.QuotedNames(names) + " permission on " + platform
                + ", which this account hasn't allowed. Sign in to " + platform + " again with " + which + " turned on.";
        }

        /// <summary>Removes <paramref name="pending"/> as its platform's sign-in, if it still is. Returns whether it was.</summary>
        private bool Take(StreamPlatform platform, PendingSignIn pending)
        {
            lock (signIns)
            {
                PendingSignIn current;
                if (!signIns.TryGetValue(platform, out current) || current != pending) return false;
                signIns.Remove(platform);
                return true;
            }
        }

        /// <summary>Finishes a sign-in with <paramref name="result"/>.</summary>
        private static void Finish(PendingSignIn pending, PlatformConnectionResult result)
        {
            pending.Cancellation.Dispose();
            pending.Completion.TrySetResult(result);
        }

        /// <summary>A sign-in on <paramref name="platform"/> that was cancelled.</summary>
        private static PlatformConnectionResult Cancelled(StreamPlatform platform)
        {
            return new PlatformConnectionResult { Platform = platform, Outcome = PlatformConnectionOutcome.Cancelled };
        }
    }
}
