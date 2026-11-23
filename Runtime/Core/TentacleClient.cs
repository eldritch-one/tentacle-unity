// Copyright Tentacle. All Rights Reserved.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Tcl.Json;

namespace Tcl
{
    // Engine-neutral on purpose: nothing here references UnityEngine, so the
    // whole protocol, cache and dispatch layer is exercised by edit-mode tests
    // with no scene, no play mode, and no socket. The Unity layer is a thin shell
    // that owns an instance and calls Pump. The class is split in two: the
    // stream half (TentacleClient.Stream.cs) carries the cross-platform stream
    // events and chat send, which the Unreal plugin puts on its Tentacle actor.
    // The stream is split by platform the way the Unreal plugin splits it.
    /// <summary>
    /// The connection to Tentacle, and everything a game reaches it through.
    ///
    /// Tentacle hosts the engine socket and this dials in, so the client owns the
    /// whole lifecycle: find Tentacle, open the socket, complete the
    /// handshake, and start again with a growing delay whenever any of that
    /// fails. Tentacle is a desktop app the streamer opens and closes at will, so
    /// "not connected" is an ordinary state, never an error.
    ///
    /// The stream is split by platform: what the platforms have in common is on
    /// the client itself, in Tentacle's own
    /// words, such as <see cref="OnStreamEvent"/>, <see cref="OnFollow"/>, and
    /// <see cref="SendChatMessage"/>, and each platform's own events and calls are
    /// on <see cref="Twitch"/>, <see cref="Kick"/>, and <see cref="YouTube"/>, in
    /// that platform's words.
    ///
    /// In Unity, <c>Tentacle</c> owns one and calls <see cref="Pump"/>
    /// every frame.
    ///
    /// Features:
    /// - Everything that arrives from Tentacle reaches the game inside
    ///   <see cref="Pump"/>, on the caller's thread, so handlers may touch
    ///   engine objects freely
    /// - Stream events de-duplicated by event id, so an event that arrives
    ///   twice does not re-fire handlers the game already ran, and every event
    ///   about a viewer carries the cached viewer
    /// - Reconnect with capped, jittered backoff; both opening the socket and
    ///   the handshake are bounded, so nothing waits on a peer indefinitely
    /// - Registered custom controls are replayed on every new session, because
    ///   Tentacle drops a session's controls the moment its socket closes
    /// - No remote failure escapes: a closed Tentacle, a refused upgrade, a peer
    ///   that never answers or a rejected handshake all resolve to a state
    ///   change and a retry
    /// - Closing or disposing cancels an attempt still in flight, so no socket
    ///   and no receive thread can outlive the client that started them
    /// </summary>
    public sealed partial class TentacleClient : IDisposable
    {
        /// <summary>Message type of the opening handshake frame.</summary>
        public const string SessionHelloType = "Session_Hello";

        /// <summary>Message type Tentacle answers the handshake with.</summary>
        public const string SessionWelcomeType = TentacleWebSocketTransport.SessionWelcomeType;

        private readonly TentacleClientOptions options;
        private readonly TentacleInboundQueue inbound;
        private readonly TentacleHttpClient http;

        // A client that can switch (options.ResolveEmbedded) keeps a transport for
        // each way of reaching Tentacle, made when first needed, and connects
        // through one at a time; one that cannot has the one it was given.
        /// <summary>The transport connections go through now.</summary>
        private volatile ITentacleSocket socket;

        /// <summary>The transport to the Tentacle app, once made.</summary>
        private ITentacleSocket pairedSocket;

        /// <summary>The transport to Tentacle's core in this process, once made.</summary>
        private ITentacleSocket embeddedSocket;

        /// <summary>Whether connections go to Tentacle's core in this process, whose procedures travel over the session.</summary>
        private volatile bool onEmbeddedRoute;

        /// <summary>
        /// The procedures carried over the connection while it goes to Tentacle's
        /// core in this process, unless the options supplied an HttpClient, which
        /// then carries every call.
        /// </summary>
        private readonly TentacleConnectionProcedures procedures;
        private readonly HttpClient routedHttpClient;
        private readonly TentacleDeduplicator streamDeduplicator;
        private readonly Random jitter = new Random();
        private readonly QuietEventWarnings quietEvents = new QuietEventWarnings();

        private readonly ConcurrentQueue<Action> deferred = new ConcurrentQueue<Action>();

        /// <summary>
        /// Callers waiting for work queued through <see cref="RunOnPumpAsync"/>,
        /// so disposing can let them go: a disposed client never pumps again.
        /// Guarded by itself, as is <see cref="disposed"/> while this is touched.
        /// </summary>
        private readonly List<TaskCompletionSource<bool>> pumpWaiters = new List<TaskCompletionSource<bool>>();

        private bool wantConnection;
        private bool disposed;
        private Task<bool> connectAttempt;
        private CancellationTokenSource connectCancellation;
        private int consecutiveFailures;
        private double retryAtSeconds;
        private double connectDeadlineSeconds;
        private double handshakeDeadlineSeconds;

        /// <summary>Whether the "Tentacle wants its connection password" error has been logged since the last session.</summary>
        private bool reportedPasswordRefused;

        // The counterpart of the Unreal plugin's OnConnectionStatusChanged.
        /// <summary>
        /// Raised when <see cref="ConnectionStatus"/> changes: inside
        /// <see cref="Pump"/>, apart from the change a call to
        /// <see cref="Disconnect"/> makes, which is raised during that call.
        /// </summary>
        public event Action<ConnectionStatus> OnConnectionStatusChanged;

        /// <summary>
        /// Where the game's link to Tentacle stands, which says nothing about the
        /// platforms: with Tentacle embedded in the game it is Connected whether
        /// or not anyone is signed in. <see cref="Connections"/> says that.
        /// </summary>
        public ConnectionStatus ConnectionStatus { get; private set; }

        /// <summary>
        /// The id Tentacle assigned this session, or empty when not connected.
        /// A new one is issued on every reconnect.
        /// </summary>
        public string SessionId { get; private set; }

        /// <summary>The endpoints the last connection attempt used.</summary>
        public TentacleEndpoints Endpoints { get; private set; }

        /// <summary>
        /// True when this client talks to Tentacle running inside the game
        /// rather than to the Tentacle app: where its modes put it now, which the
        /// next connection follows. Signing in from the game only applies when
        /// this is true.
        /// </summary>
        public bool IsEmbedded
        {
            get { return options.ResolveEmbedded != null ? options.ResolveEmbedded() : onEmbeddedRoute; }
        }

        /// <summary>Whether connections go to Tentacle's core in this process now, which <see cref="IsEmbedded"/> runs ahead of until the next connection.</summary>
        internal bool OnEmbeddedRoute
        {
            get { return onEmbeddedRoute; }
        }

        // The data status members of the Unreal plugin's Tentacle actor (ELD-451).
        /// <summary>
        /// Raised when <see cref="DataStatus"/> changes, inside <see cref="Pump"/>:
        /// as a session opens and Tentacle says whether what it keeps is saved,
        /// after <see cref="OnConnectionStatusChanged"/> has said the session is
        /// open. A reconnect that reports the same status raises nothing.
        /// </summary>
        public event Action<DataStatus> OnDataStatusChanged;

        /// <summary>
        /// Whether what Tentacle keeps, such as sign-ins, viewers, and their
        /// values, is saved. Tentacle says so as each session opens, and this
        /// keeps what it said last, through a disconnect, until the next session
        /// opens. Before then, <see cref="DataState.NotReported"/>. Never null.
        /// </summary>
        public DataStatus DataStatus { get; private set; }

        /// <summary>
        /// True when Tentacle couldn't use its data folder, so it works but
        /// nothing it keeps is saved this session. <see cref="DataStatus"/> says
        /// why. Tentacle also logs a warning naming the folder.
        /// </summary>
        public bool IsDataTemporary
        {
            get { return DataStatus.IsTemporary; }
        }

        // The Unreal plugin's Tentacle actor carries its Twitch, Kick, and YouTube
        // components the same way: the cross-platform side on the actor, each
        // platform's own on its component.
        /// <summary>
        /// Twitch on its own, in Twitch's own words: every Twitch stream event,
        /// one event per kind, and the calls that address Twitch alone.
        /// </summary>
        public Tentacle_Twitch Twitch { get; private set; }

        /// <summary>
        /// Kick on its own, in Kick's own words: every Kick stream event, one
        /// event per kind, and the calls that address Kick alone.
        /// </summary>
        public Tentacle_Kick Kick { get; private set; }

        /// <summary>
        /// YouTube on its own, in YouTube's own words: every YouTube stream event,
        /// one event per kind, and the call that addresses YouTube alone.
        /// </summary>
        public Tentacle_YouTube YouTube { get; private set; }

        /// <summary>
        /// Internal only, and not working yet: the subathon counters Tentacle
        /// keeps, whose numbers are not meaningful for your stream. Do not build
        /// on them.
        /// </summary>
        public Tentacle_Subathon Subathon { get; private set; }

        /// <summary>Controls this game puts in Tentacle's custom-controls panel.</summary>
        public Tentacle_CustomControls CustomControls { get; private set; }

        /// <summary>Named events the streamer configured.</summary>
        public Tentacle_CustomEvents CustomEvents { get; private set; }

        /// <summary>OBS requests relayed through Tentacle.</summary>
        public Tentacle_Obs Obs { get; private set; }

        /// <summary>Per-viewer values the streamer defined.</summary>
        public Tentacle_ViewerProperties ViewerProperties { get; private set; }

        /// <summary>Every viewer this session has been told about.</summary>
        public Tentacle_Viewers Viewers { get; private set; }

        /// <summary>Tentacle's chat bot as the streamer configured it, with every command it answers, kept current.</summary>
        public Tentacle_Bot Bot { get; private set; }

        /// <summary>The timers the streamer defined, firing at the game, and their definitions, kept current.</summary>
        public Tentacle_Timers Timers { get; private set; }

        /// <summary>Signing in to the streaming platforms from the game, for Tentacle embedded in it.</summary>
        public Tentacle_Connections Connections { get; private set; }

        /// <summary>
        /// The generated tRPC client, for procedures this runtime does not wrap.
        /// Its base URL is kept current with the discovered endpoints.
        /// </summary>
        public TentacleHttpClient Http
        {
            get { return http; }
        }

        // The app's SESSION_PASSWORD_REFUSED (packages/common/src/json/engine-session-json.ts).
        /// <summary>
        /// The reason Tentacle closes a session with when its user set a
        /// connection password and the game sent none, or a wrong one.
        /// </summary>
        public const string PasswordRefusedReason = "connection password missing or wrong";

        /// <summary>
        /// Tentacle's connection password, for a Tentacle whose user set one
        /// under Settings &gt; System &gt; Connection Password. Empty sends none,
        /// which is all Tentacle asks for until a password is set. A change is
        /// sent with the next request and the next connection attempt. Not used
        /// when Tentacle runs inside the game.
        /// </summary>
        public string ConnectionPassword
        {
            get { return options.Identity.Password; }
            set
            {
                options.Identity.Password = value ?? "";
                http.ConnectionPassword = options.Identity.Password;
            }
        }

        /// <summary>Creates a client. Nothing connects until <see cref="Connect"/> is called.</summary>
        public TentacleClient(TentacleClientOptions options)
        {
            this.options = options ?? new TentacleClientOptions();
            if (this.options.Identity == null) this.options.Identity = new TentacleEngineIdentity();
            if (this.options.ReconnectPolicy == null) this.options.ReconnectPolicy = new TentacleReconnectPolicy();
            if (this.options.Clock == null) this.options.Clock = TentacleStopwatchClock.Instance;

            SessionId = "";
            ConnectionStatus = ConnectionStatus.Disconnected;
            DataStatus = DataStatus.NotReportedStatus;
            inbound = new TentacleInboundQueue(this.options.InboundQueueCapacity);

            if (this.options.ResolveEmbedded == null)
            {
                Endpoints = this.options.Endpoints ?? new TentacleEndpoints();
                onEmbeddedRoute = Endpoints.ProceduresOverConnection;
                socket = Listen(this.options.Socket ?? new TentacleWebSocketTransport());
                if (onEmbeddedRoute) embeddedSocket = socket;
                else pairedSocket = socket;
            }
            else
            {
                onEmbeddedRoute = this.options.ResolveEmbedded();
                Endpoints = RouteEndpoints();
                socket = RouteSocket();
            }

            var httpClient = this.options.HttpClient;
            if (httpClient == null)
            {
                procedures = new TentacleConnectionProcedures(
                    (type, data) => SendSocketMessage(type, data, required: false));
                routedHttpClient = new HttpClient(new ProcedureRoute(this, procedures));
                // A timeout runs on a timer thread, which a WebGL player doesn't
                // have; a call there ends when its answer comes or its session does.
                if (TentacleCoreNative.InBrowser) routedHttpClient.Timeout = Timeout.InfiniteTimeSpan;
                httpClient = routedHttpClient;
            }
            http = new TentacleHttpClient(Endpoints.HttpBaseUrl, null, httpClient);
            ConnectionPassword = this.options.Identity.Password;

            ViewerProperties = new Tentacle_ViewerProperties(this);
            Viewers = new Tentacle_Viewers(ViewerProperties);
            streamDeduplicator = new TentacleDeduplicator(this.options.StreamDeduplicationWindow);
            Twitch = new Tentacle_Twitch(this);
            Kick = new Tentacle_Kick(this);
            YouTube = new Tentacle_YouTube(this);
            Subathon = new Tentacle_Subathon(this);
            CustomControls = new Tentacle_CustomControls(this);
            CustomEvents = new Tentacle_CustomEvents(this);
            Obs = new Tentacle_Obs(this);
            Bot = new Tentacle_Bot();
            Connections = new Tentacle_Connections(this);
            Timers = new Tentacle_Timers(this);
        }

        /// <summary>
        /// Routes <paramref name="transport"/>'s events onto the inbound queue
        /// while it is the one connections go through, and returns it. All three
        /// run on the transport's thread and do nothing but hand the payload
        /// over; interpreting it waits for the next <see cref="Pump"/>. A
        /// transport the client switched away from is not heard: a session still
        /// closing on it is no news to the one opening on the other.
        ///
        /// The one exception is a procedure's answer, which completes its call
        /// right here: the caller is awaiting an HTTP response, which must not
        /// wait for a Pump, nor be dropped by a full queue.
        /// </summary>
        private ITentacleSocket Listen(ITentacleSocket transport)
        {
            transport.MessageReceived += (type, data) =>
            {
                if (transport != socket) return;
                if (procedures != null && type == TentacleConnectionProcedures.ResponseType)
                {
                    procedures.Complete(data);
                    return;
                }
                inbound.EnqueueMessage(type, data);
            };
            transport.Disconnected += reason =>
            {
                if (transport != socket) return;
                if (procedures != null) procedures.FailAll(reason);
                inbound.EnqueueNotice(TentacleInboundKind.Closed, reason);
            };
            transport.Faulted += message =>
            {
                if (transport != socket) return;
                if (procedures != null) procedures.FailAll(message);
                inbound.EnqueueNotice(TentacleInboundKind.Faulted, message);
            };
            return transport;
        }

        /// <summary>The transport for where connections go now, made the first time it is needed.</summary>
        private ITentacleSocket RouteSocket()
        {
            if (onEmbeddedRoute)
            {
                return embeddedSocket ?? (embeddedSocket = Listen(options.CreateEmbeddedSocket()));
            }
            return pairedSocket ?? (pairedSocket = Listen(options.Socket ?? new TentacleWebSocketTransport()));
        }

        /// <summary>
        /// Where Tentacle is for where connections go now: in this process, or
        /// the app's endpoints, as the options give them or as its discovery file
        /// says, read again each time.
        /// </summary>
        private TentacleEndpoints RouteEndpoints()
        {
            if (onEmbeddedRoute && options.ResolveEmbedded != null) return TentacleEndpoints.Embedded();
            return options.Endpoints ?? TentacleEndpoints.Resolve(options.DataDirectory);
        }

        /// <summary>
        /// Moves the client to the app or to Tentacle's core in this process, as
        /// its modes now say, and stops that core once the client has left it,
        /// so the player's platforms are not kept connected beside the app.
        /// Called as the client starts holding a connection, never while it
        /// holds one.
        /// </summary>
        private void FollowMode()
        {
            var embedded = options.ResolveEmbedded();
            if (embedded == onEmbeddedRoute) return;

            var leftEmbedded = onEmbeddedRoute;
            inbound.Clear();
            if (procedures != null) procedures.FailAll("Tentacle changed where it connects");
            onEmbeddedRoute = embedded;
            socket = RouteSocket();
            Endpoints = RouteEndpoints();
            http.BaseUrl = Endpoints.HttpBaseUrl;
            TentacleLog.Info(embedded ? "Tentacle: moving to Embedded mode" : "Tentacle: moving to Paired mode");

            if (leftEmbedded)
            {
                Connections.DropHeldDisconnects("the game moved to Paired mode before a session opened");
                if (options.StopEmbeddedCore != null) options.StopEmbeddedCore();
            }
        }

        /// <summary>
        /// Asks the client to hold a connection, retrying until
        /// <see cref="Disconnect"/> is called. Idempotent; the first attempt runs
        /// on the next <see cref="Pump"/>.
        /// </summary>
        public void Connect()
        {
            if (disposed) return;

            string problem;
            if (!options.Identity.IsValid(out problem))
            {
                // Connecting with an invalid hello would be refused by the server
                // on every attempt, which is a retry loop that can never succeed.
                TentacleLog.Error("Tentacle: cannot connect because " + problem);
                return;
            }

            if (wantConnection) return;
            // The modes are read here, as each connection starts, so a game that
            // changes one and connects again moves the session and the
            // procedures together.
            if (options.ResolveEmbedded != null) FollowMode();
            wantConnection = true;
            consecutiveFailures = 0;
            retryAtSeconds = options.Clock.NowSeconds;
        }

        /// <summary>
        /// Stops holding a connection and closes any open session. Safe to call
        /// when already disconnected.
        /// </summary>
        public void Disconnect()
        {
            wantConnection = false;
            CloseSession();
            SetConnectionStatus(ConnectionStatus.Disconnected);
        }

        /// <summary>
        /// Advances the client: delivers everything the socket received, and
        /// drives connection and reconnection timing. Call this once per frame
        /// from the engine's main thread. Every event that comes from Tentacle
        /// fires inside this call.
        /// </summary>
        public void Pump()
        {
            if (disposed) return;

            RunDeferred();
            // The embedded transport has no thread of its own in a WebGL player,
            // so it is read here, and what it read is delivered in this same call.
            var embedded = socket as TentacleEmbeddedTransport;
            if (embedded != null) embedded.Poll();
            DrainInbound();
            AdvanceConnection();
            Connections.Tick();
        }

        /// <summary>The clock the client keeps its deadlines on.</summary>
        internal ITentacleClock Clock
        {
            get { return options.Clock; }
        }

        /// <summary>
        /// Runs whatever a background completion asked to happen on this thread.
        ///
        /// A handler that throws is reported and the rest still run: one game
        /// callback must not be able to strand the others.
        /// </summary>
        private void RunDeferred()
        {
            Action work;
            while (deferred.TryDequeue(out work))
            {
                try
                {
                    work();
                }
                catch (Exception exception)
                {
                    TentacleLog.Error("Tentacle: deferred work threw: " + exception);
                }
            }
        }

        /// <summary>
        /// Queues <paramref name="work"/> to run at the start of the next
        /// <see cref="Pump"/>.
        ///
        /// Everything a game reads - the viewer cache, property values - is only
        /// ever touched on the pumping thread. Anything that finishes elsewhere
        /// and needs to change it comes back through here rather than mutating
        /// it where it completed.
        /// </summary>
        internal void Post(Action work)
        {
            if (work == null || disposed) return;
            deferred.Enqueue(work);
        }

        /// <summary>
        /// Queues <paramref name="work"/> for the next <see cref="Pump"/>, like
        /// <see cref="Post"/>, and returns a task that completes once it has run:
        /// true when it ran, false when the client was disposed first.
        ///
        /// For a request whose answer must change what a game reads, and raise
        /// what a game hears, on the pumping thread, while its caller still
        /// awaits the change. Await it; blocking the pumping thread on it would
        /// wait for a Pump that cannot come.
        /// </summary>
        internal Task<bool> RunOnPumpAsync(Action work)
        {
            // Continuations run on the pool, never inline inside the Pump that
            // completes this, so an awaiting caller cannot run inside the frame's
            // dispatch - except in a WebGL player, which has no pool to run them
            // (TentacleTasks).
            var done = TentacleTasks.NewCompletion<bool>();
            lock (pumpWaiters)
            {
                if (work == null || disposed)
                {
                    done.TrySetResult(false);
                    return done.Task;
                }
                pumpWaiters.Add(done);
            }

            deferred.Enqueue(() =>
            {
                lock (pumpWaiters) pumpWaiters.Remove(done);
                bool worked;
                try
                {
                    work();
                    worked = true;
                }
                catch (Exception exception)
                {
                    TentacleLog.Error("Tentacle: deferred work threw: " + exception);
                    worked = false;
                }
                TentacleTasks.Complete(() => done.TrySetResult(worked));
            });
            return done.Task;
        }

        /// <summary>Lets go of every caller still waiting for a Pump; nothing will pump again.</summary>
        private void ReleasePumpWaiters()
        {
            TaskCompletionSource<bool>[] waiting;
            lock (pumpWaiters)
            {
                waiting = pumpWaiters.ToArray();
                pumpWaiters.Clear();
            }
            TentacleTasks.Complete(() =>
            {
                foreach (var waiter in waiting) waiter.TrySetResult(false);
            });
        }

        /// <summary>Delivers everything the receive loop handed over.</summary>
        private void DrainInbound()
        {
            var dropped = inbound.TakeDroppedCount();
            if (dropped > 0)
            {
                TentacleLog.Warn(
                    "Tentacle: dropped " + dropped + " inbound messages; the game was not pumping fast enough");
            }

            TentacleInbound item;
            while (inbound.TryDequeue(out item))
            {
                switch (item.Kind)
                {
                    case TentacleInboundKind.Message:
                        HandleMessage(item.Type, item.Payload);
                        break;
                    case TentacleInboundKind.Closed:
                        HandleTransportEnded(item.Text ?? "the connection closed");
                        break;
                    case TentacleInboundKind.Faulted:
                        HandleTransportEnded(item.Text ?? "the connection failed");
                        break;
                }
            }
        }

        /// <summary>Dispatches one decoded message to the surface that owns it.</summary>
        private void HandleMessage(string type, JsonValue payload)
        {
            switch (type)
            {
                case SessionWelcomeType:
                    HandleWelcome(payload);
                    return;
                case "CustomControls_Initialize":
                    // The app asks for the current control set after its own UI
                    // reconnects; the session is unchanged, so this is a replay
                    // rather than a fresh registration.
                    CustomControls.ReRegisterAll();
                    return;
                case "CustomControls_ControlEvent":
                    CustomControls.HandleControlEvent(payload);
                    return;
                case "CustomEvents_Event":
                    CustomEvents.HandleEvent(payload);
                    return;
                case "CustomEvents_Definitions":
                    CustomEvents.HandleDefinitions(payload);
                    return;
                case "Bot_Commands":
                    Bot.HandleCommands(payload);
                    return;
                case "Timers_Fired":
                    Timers.HandleFired(payload);
                    return;
                case "Timers_Definitions":
                    Timers.HandleDefinitions(payload);
                    return;
                case "Stream_ChatJoin":
                    HandleChatJoin(payload);
                    return;
                case "Stream_Event":
                    HandleStreamEvent(payload);
                    return;
                case "Connections_Status":
                    // A Twitch event a game listens to that the account keeps quiet says so.
                    quietEvents.Check(Connections.HandleStatus(payload), Twitch.PermissionedEvents(), "Tentacle.Twitch.", false);
                    return;
                case "Connections_Prompt":
                    Connections.HandlePrompt(payload);
                    return;
                case "Connections_Result":
                    Connections.HandleResult(payload);
                    return;
                case "Connections_PermissionNeeded":
                    Connections.HandlePermissionNeeded(payload);
                    return;

                // ViewerAction_Action is deliberately unhandled: viewer actions
                // are still an experimental app feature, so neither plugin
                // exposes them. The Unreal plugin drops the message the same way.
            }
        }

        /// <summary>
        /// Completes the handshake: records the session id and whether what
        /// Tentacle keeps is saved, replays the control registry, and loads the
        /// viewer-property registry.
        /// </summary>
        private void HandleWelcome(JsonValue payload)
        {
            var sessionId = payload != null ? JsonRead.ReadOptionalString(payload, "sessionId") : null;
            if (string.IsNullOrEmpty(sessionId))
            {
                // A welcome without an id is not a usable session. Dropping the
                // socket puts us back on the retry path rather than leaving a
                // half-open connection nothing will ever close.
                TentacleLog.Warn("Tentacle: the handshake reply carried no session id");
                HandleTransportEnded("the handshake reply carried no session id");
                return;
            }

            SessionId = sessionId;
            consecutiveFailures = 0;
            handshakeDeadlineSeconds = 0.0;
            reportedPasswordRefused = false;

            // Recorded before the status change, so a handler that hears the
            // session open reads what this welcome said, and announced after it,
            // so a handler that hears the data status reads the session as open.
            var previousDataStatus = DataStatus;
            DataStatus = DataStatus.FromWelcome(payload);

            SetConnectionStatus(ConnectionStatus.Connected);
            TentacleLog.Info("Tentacle: connected (session " + sessionId + ")");
            AnnounceDataStatus(previousDataStatus);

            // Tentacle forgets a session's controls when its socket closes, so a
            // new session starts with none and every registration is replayed.
            CustomControls.ReRegisterAll();

            // After the status change above, whose handlers may still Connect a
            // platform and so cancel its Disconnect.
            Connections.SendHeldDisconnects();

            if (options.RefreshRegistryOnConnect)
            {
                Forget(ViewerProperties.RefreshRegistryAsync(), "viewer-property registry refresh");
            }
        }

        /// <summary>
        /// Handles the socket ending, from either side. Schedules a retry when a
        /// connection is still wanted.
        /// </summary>
        private void HandleTransportEnded(string reason)
        {
            if (ConnectionStatus == ConnectionStatus.Disconnected
                || ConnectionStatus == ConnectionStatus.Reconnecting)
            {
                // Already down: a close notice following a fault, or a stale
                // notice from a socket we replaced.
                return;
            }

            if (reason == PasswordRefusedReason)
            {
                // The user's to fix, on one side or the other, so it is said
                // once, plainly, and the client keeps trying: clearing or
                // matching the password in Tentacle lets the next attempt in.
                if (!reportedPasswordRefused)
                {
                    reportedPasswordRefused = true;
                    TentacleLog.Error("Tentacle: Tentacle has a connection password set, and "
                        + (string.IsNullOrEmpty(ConnectionPassword) ? "this game sent none" : "the one this game sent is wrong")
                        + ". Set Tentacle.ConnectionPassword, or Connection Password in the Tentacle settings asset, to the one "
                        + "under Settings > System > Connection Password in Tentacle. Retrying in the background.");
                }
            }
            else
            {
                TentacleLog.Info("Tentacle: disconnected (" + reason + ")");
            }
            CloseSession();

            if (!wantConnection)
            {
                SetConnectionStatus(ConnectionStatus.Disconnected);
                return;
            }
            ScheduleRetry();
        }

        /// <summary>Starts an attempt, checks one in flight, or waits out the backoff.</summary>
        private void AdvanceConnection()
        {
            if (!wantConnection) return;

            if (connectAttempt != null)
            {
                CheckConnectAttempt();

                // The attempt itself is bounded. ClientWebSocket applies no
                // timeout to the upgrade response, so a peer that accepts the
                // TCP connection and then says nothing would otherwise hold the
                // client in Connecting for the life of the process - and there
                // is a real way to reach one, because Tentacle never deletes its
                // discovery file, so a stale file can name a port something else
                // has taken. Expiry is treated as any other dropped connection.
                if (connectAttempt != null
                    && connectDeadlineSeconds > 0.0
                    && options.Clock.NowSeconds >= connectDeadlineSeconds)
                {
                    TentacleLog.Warn("Tentacle: the connection attempt was not answered in time");
                    HandleTransportEnded("the connection attempt timed out");
                }
                return;
            }

            if (ConnectionStatus == ConnectionStatus.Connecting)
            {
                // The socket is up and the hello has gone out; the only thing
                // left is Tentacle's reply, which is bounded.
                if (handshakeDeadlineSeconds > 0.0 && options.Clock.NowSeconds >= handshakeDeadlineSeconds)
                {
                    TentacleLog.Warn("Tentacle: the handshake was not answered in time");
                    HandleTransportEnded("the handshake timed out");
                }
                return;
            }

            if (ConnectionStatus == ConnectionStatus.Connected) return;
            if (options.Clock.NowSeconds < retryAtSeconds) return;

            BeginConnectAttempt();
        }

        /// <summary>Resolves the endpoints and starts opening the socket.</summary>
        private void BeginConnectAttempt()
        {
            Endpoints = RouteEndpoints();
            http.BaseUrl = Endpoints.HttpBaseUrl;

            SetConnectionStatus(ConnectionStatus.Connecting);

            // The deadline is armed here rather than once the socket is open,
            // because the opening itself is the unbounded part.
            connectCancellation = new CancellationTokenSource();
            connectDeadlineSeconds = options.Clock.NowSeconds + options.ConnectTimeoutSeconds;
            connectAttempt = socket.ConnectAsync(Endpoints.EngineSocketUrl, connectCancellation.Token);
        }

        /// <summary>Picks up a finished connect attempt and sends the hello, or retries.</summary>
        private void CheckConnectAttempt()
        {
            var attempt = connectAttempt;
            if (attempt == null || !attempt.IsCompleted) return;

            connectAttempt = null;
            connectDeadlineSeconds = 0.0;
            var cancellation = connectCancellation;
            connectCancellation = null;
            // Safe to release here and nowhere else: the attempt has finished, so
            // nothing still holds a registration on the token.
            if (cancellation != null) cancellation.Dispose();

            // ConnectAsync answers false rather than throwing when the sidecar is
            // not there, so a faulted task is something else entirely and is
            // still not allowed to escape into the game loop.
            var opened = attempt.Status == TaskStatus.RanToCompletion && attempt.Result;
            if (!opened)
            {
                if (attempt.Exception != null)
                {
                    TentacleLog.Warn(
                        "Tentacle: the connection attempt failed: " + attempt.Exception.GetBaseException().Message);
                }
                ScheduleRetry();
                return;
            }

            handshakeDeadlineSeconds = options.Clock.NowSeconds + options.HandshakeTimeoutSeconds;
            Forget(socket.SendAsync(SessionHelloType, options.Identity.ToHelloPayload()), "handshake");
        }

        /// <summary>
        /// Cancels an in-flight connect attempt and forgets it.
        ///
        /// Cancelling is the point. Dropping the reference alone leaves the
        /// attempt running, and a transport that finishes afterwards would hand
        /// a socket and a background receive thread to a client that has been
        /// closed or disposed - an orphan session the peer only reaps on its own
        /// hello timeout, which is long enough to span an editor domain reload.
        /// </summary>
        private void AbandonConnectAttempt()
        {
            var attempt = connectAttempt;
            var cancellation = connectCancellation;
            connectAttempt = null;
            connectCancellation = null;
            connectDeadlineSeconds = 0.0;
            if (cancellation == null) return;

            cancellation.Cancel();

            // Whatever it ends as is nobody's news now, but an exception still
            // has to be observed rather than left for a finalizer.
            Forget(attempt, "the abandoned connection attempt");

            if (attempt == null || attempt.IsCompleted)
            {
                cancellation.Dispose();
                return;
            }

            // The transport still holds a registration on the token, so the
            // source is released only once the attempt has actually finished.
            attempt.ContinueWith(
                completed => cancellation.Dispose(),
                CancellationToken.None,
                TaskContinuationOptions.None,
                TaskScheduler.Default);
        }

        /// <summary>Moves to Reconnecting and sets when the next attempt may start.</summary>
        private void ScheduleRetry()
        {
            consecutiveFailures++;
            var delay = options.ReconnectPolicy.DelayForAttempt(consecutiveFailures, jitter);
            retryAtSeconds = options.Clock.NowSeconds + delay;
            SetConnectionStatus(ConnectionStatus.Reconnecting);
        }

        /// <summary>Tears the socket down and forgets everything session-scoped.</summary>
        private void CloseSession()
        {
            SessionId = "";
            handshakeDeadlineSeconds = 0.0;
            AbandonConnectAttempt();
            inbound.Clear();
            if (procedures != null) procedures.FailAll("the session closed");
            Forget(socket.DisconnectAsync(), "disconnect");
        }

        /// <summary>Records the status and notifies, ignoring a no-op change.</summary>
        private void SetConnectionStatus(ConnectionStatus status)
        {
            if (ConnectionStatus == status) return;
            ConnectionStatus = status;
            TentacleHandlers.Raise(OnConnectionStatusChanged, status, "connection-status");
        }

        // The core logs the same sentence in its own log; this puts it where the
        // game's developer looks. Once per change, so a reconnect to a core still
        // on its temporary data says nothing new.
        /// <summary>
        /// Says that <see cref="DataStatus"/> is no longer
        /// <paramref name="previous"/>, when it isn't: a temporary status is
        /// logged, as a warning unless Tentacle was started without a data folder
        /// on purpose, and <see cref="OnDataStatusChanged"/> is raised.
        /// </summary>
        private void AnnounceDataStatus(DataStatus previous)
        {
            var current = DataStatus;
            if (current.Equals(previous)) return;

            if (current.IsTemporary)
            {
                if (current.Reason == DataTemporaryReason.NoDataFolder) TentacleLog.Info(current.Message);
                else TentacleLog.Warn(current.Message);
            }
            TentacleHandlers.Raise(OnDataStatusChanged, current, "data-status");
        }

        /// <summary>
        /// Sends a message on the session socket. Returns false when there is no
        /// session.
        ///
        /// <paramref name="required"/> says whether that is worth a warning: a
        /// chat message the game asked to send is, while a control registration
        /// is not - the registry replays it as soon as a session opens.
        /// </summary>
        internal bool SendSocketMessage(string messageType, JsonValue data, bool required = true)
        {
            if (ConnectionStatus != ConnectionStatus.Connected)
            {
                if (required)
                {
                    TentacleLog.Warn(
                        "Tentacle: dropping " + messageType + "; there is no connection to Tentacle");
                }
                return false;
            }

            Forget(socket.SendAsync(messageType, data), messageType);
            return true;
        }

        /// <summary>
        /// Runs one tRPC call and unwraps it. Null means the call failed, which
        /// includes Tentacle not running - callers degrade rather than throw.
        /// </summary>
        internal async Task<JsonValue> CallAsync(
            Func<TentacleHttpClient, CancellationToken, Task<TentacleHttpResult>> call,
            string procedure,
            CancellationToken cancellationToken)
        {
            if (disposed) return null;
            try
            {
                var result = await call(http, cancellationToken).ConfigureAwait(false);
                return TentacleTrpc.Unwrap(result, procedure);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                // The generated client maps its own failures to results, so
                // reaching here means something outside it went wrong. It still
                // must not fault a task a game is awaiting in a coroutine.
                TentacleLog.Warn("Tentacle: " + procedure + " failed: " + exception.Message);
                return null;
            }
        }

        // The Unreal plugin's async action nodes split this into On Success and
        // On Failure; a PlatformResponse carries either.
        /// <summary>
        /// Runs one Twitch or Kick API request and reports what it came to, never
        /// throwing but for cancellation: the platform's response read by
        /// <paramref name="parse"/>, or the status and Tentacle's message, which
        /// is safe to show a user. A failure is logged too.
        /// </summary>
        internal async Task<PlatformResponse<T>> PlatformRequestAsync<T>(
            string procedure,
            bool isQuery,
            JsonValue input,
            Func<JsonValue, T> parse,
            CancellationToken cancellationToken)
            where T : class
        {
            if (disposed) return new PlatformResponse<T>(false, null, 0, "the Tentacle client is closed");
            TentacleHttpResult result;
            try
            {
                result = await http.CallProcedureAsync(procedure, isQuery, input?.ToJson(), cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                TentacleLog.Warn("Tentacle: " + procedure + " failed: " + exception.Message);
                return new PlatformResponse<T>(false, null, 0, exception.Message);
            }

            var body = JsonValue.ParseOrNull(result.Body);
            var envelope = body != null && body.Kind == JsonKind.Object ? body : null;
            if (!result.IsSuccess)
            {
                var error = envelope?["error"];
                var message = error != null && error.Kind == JsonKind.Object && error["message"] != null
                    ? error["message"].AsString(result.ErrorMessage)
                    : result.ErrorMessage ?? "the request failed";
                TentacleLog.Warn("Tentacle: " + procedure + " failed: " + message);
                return new PlatformResponse<T>(false, null, result.StatusCode, message);
            }

            var resultEnvelope = envelope?["result"];
            var data = resultEnvelope != null && resultEnvelope.Kind == JsonKind.Object ? resultEnvelope["data"] : null;
            var value = parse == null || data == null ? null : parse(data);
            return new PlatformResponse<T>(true, value, result.StatusCode, null);
        }

        /// <summary>
        /// Runs one tRPC call that changes the streamer's definitions and reports
        /// what it came to, never throwing but for cancellation: NotFound when
        /// Tentacle has nothing by the name or id it named, NameTaken when another
        /// already has the name it asked for, and Failed for anything else -
        /// Tentacle not running, or the change refused - with the reason logged.
        /// </summary>
        internal async Task<DefinitionResult> ChangeDefinitionAsync(
            Func<TentacleHttpClient, CancellationToken, Task<TentacleHttpResult>> call,
            string procedure,
            CancellationToken cancellationToken)
        {
            if (disposed) return DefinitionResult.Failed;
            try
            {
                var result = await call(http, cancellationToken).ConfigureAwait(false);
                if (result.IsSuccess) return DefinitionResult.Success;
                if (result.StatusCode == 404) return DefinitionResult.NotFound;
                if (result.StatusCode == 409) return DefinitionResult.NameTaken;
                TentacleLog.Warn("Tentacle: " + procedure + " failed (" + result.StatusCode + "): "
                    + (result.ErrorMessage ?? result.Body));
                return DefinitionResult.Failed;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                TentacleLog.Warn("Tentacle: " + procedure + " failed: " + exception.Message);
                return DefinitionResult.Failed;
            }
        }

        /// <summary>Runs a tRPC call and reports only whether it succeeded.</summary>
        internal async Task<bool> CallForSuccessAsync(
            Func<TentacleHttpClient, CancellationToken, Task<TentacleHttpResult>> call,
            string procedure,
            CancellationToken cancellationToken)
        {
            return await CallAsync(call, procedure, cancellationToken).ConfigureAwait(false) != null;
        }

        /// <summary>
        /// Starts a task whose outcome nobody waits for, logging a failure rather
        /// than leaving an unobserved exception to surface at a finalizer.
        /// </summary>
        internal static void Forget(Task task, string what)
        {
            if (task == null) return;
            task.ContinueWith(
                completed =>
                {
                    if (completed.Exception == null) return;
                    TentacleLog.Warn(
                        "Tentacle: " + what + " failed: " + completed.Exception.GetBaseException().Message);
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        /// <summary>Closes the connection and releases the transport.</summary>
        public void Dispose()
        {
            lock (pumpWaiters)
            {
                if (disposed) return;
                disposed = true;
            }
            wantConnection = false;
            Connections.DropHeldDisconnects("Tentacle closed before a session opened");

            // Before the transport goes: an attempt still opening would otherwise
            // finish afterwards and hand this client a socket it can no longer
            // own. Disposing the transport alone does not cover it - the socket
            // it would close has not been published yet.
            AbandonConnectAttempt();

            CustomControls.Clear();
            inbound.Clear();
            ClearDeferred();
            ReleasePumpWaiters();
            if (pairedSocket != null) pairedSocket.Dispose();
            if (embeddedSocket != null) embeddedSocket.Dispose();
            http.Dispose();
            if (routedHttpClient != null) routedHttpClient.Dispose();

            ConnectionStatus = ConnectionStatus.Disconnected;
            SessionId = "";
        }

        /// <summary>Drops anything queued for the pumping thread; nothing will pump again.</summary>
        private void ClearDeferred()
        {
            Action discarded;
            while (deferred.TryDequeue(out discarded))
            {
                // Draining is the point; the work itself is no longer wanted.
            }
        }

        // Handlers rather than HttpClients underneath: an HttpClient refuses a
        // request another one has already sent.
        /// <summary>
        /// Sends each call where the client's connections go now: over the
        /// session to Tentacle's core in this process, or over the network to
        /// the app.
        /// </summary>
        private sealed class ProcedureRoute : HttpMessageHandler
        {
            private readonly TentacleClient owner;
            private readonly HttpMessageInvoker overConnection;
            private readonly HttpMessageInvoker overNetwork;

            public ProcedureRoute(TentacleClient owner, TentacleConnectionProcedures procedures)
            {
                this.owner = owner;
                overConnection = new HttpMessageInvoker(procedures, true);
                // A WebGL player has no HTTP client of .NET's, and its page can't
                // reach the app anyway, so there the network route is never made.
                if (!TentacleCoreNative.InBrowser) overNetwork = new HttpMessageInvoker(new HttpClientHandler(), true);
            }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                if (owner.onEmbeddedRoute) return overConnection.SendAsync(request, cancellationToken);
                if (overNetwork == null) throw new HttpRequestException(TentacleBrowserCore.PairedProblem);
                return overNetwork.SendAsync(request, cancellationToken);
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    overConnection.Dispose();
                    if (overNetwork != null) overNetwork.Dispose();
                }
                base.Dispose(disposing);
            }
        }
    }
}
