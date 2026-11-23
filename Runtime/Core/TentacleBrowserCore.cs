// Copyright Tentacle. All Rights Reserved.
using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Tcl.Json;

namespace Tcl
{
    // What only a WebGL player has: the page's own calls in TentacleCore.jslib
    // beside the C ABI's, and Paired mode's refusal. Everywhere else these do
    // nothing, so the code that calls them needs no conditional compilation.
    /// <summary>The core built for web pages, in a WebGL player.</summary>
    internal static class TentacleBrowserCore
    {
        /// <summary>The folder under StreamingAssets a WebGL build carries the core in.</summary>
        internal const string FolderName = "TentacleCore";

        /// <summary>
        /// What Paired mode reports in a WebGL player, where a web page cannot
        /// reach the Tentacle app on the player's machine: it has no WebSocket
        /// client to dial it with, and cannot read the file that says where it is.
        /// </summary>
        internal const string PairedProblem =
            "Tentacle: Paired mode can't run in a WebGL build, because a web page can't reach the Tentacle app on the player's machine. "
            + "Set Build Mode to Embedded in the Tentacle settings, so Tentacle runs inside the page.";

        /// <summary>Names the URL of the folder the core loads from, before it starts.</summary>
        internal static void SetCoreUrl(string url)
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            var bytes = Encoding.UTF8.GetBytes(url ?? "");
            TentacleCoreNative.tcl_web_set_core_url(bytes, (UIntPtr)bytes.Length);
#endif
        }

        /// <summary>Why the core could not load or start in this page, or empty when nothing went wrong.</summary>
        internal static string Problem()
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            var buffer = new byte[1024];
            var length = TentacleCoreNative.tcl_web_problem(buffer, (UIntPtr)buffer.Length);
            if (length < 0)
            {
                buffer = new byte[-length];
                length = TentacleCoreNative.tcl_web_problem(buffer, (UIntPtr)buffer.Length);
            }
            return length > 0 ? Encoding.UTF8.GetString(buffer, 0, length) : "";
#else
            return "";
#endif
        }

        /// <summary>
        /// Opens <paramref name="url"/> in a new tab: at once when the browser
        /// allows it, and otherwise on the player's next click or key press on
        /// the page, since a browser opens a tab only for one.
        /// </summary>
        internal static void OpenUrl(string url)
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            var bytes = Encoding.UTF8.GetBytes(url ?? "");
            TentacleCoreNative.tcl_web_open_url(bytes, (UIntPtr)bytes.Length);
#endif
        }
    }

    // A WebGL player has one thread and no thread pool: work queued to the pool
    // never runs there. A caller that awaits a task with ConfigureAwait(false)
    // resumes on the pool unless the task completes where it can resume inline,
    // and .NET never inlines it on a thread with a SynchronizationContext, which
    // the game's thread has (Unity's). HttpClient awaits that way, and so does
    // the package, so in a WebGL player a procedure's answer would never reach
    // the code that asked. There, a task the package completes resumes its
    // callers inline instead: with no RunContinuationsAsynchronously, and with
    // the game's context set aside while it completes. A caller that captured
    // that context, as a game's own await does, still resumes through it, on a
    // later frame. Everywhere else callers resume on the pool, so one never runs
    // inside the frame's dispatch or on the reader's thread.
    /// <summary>Tasks the package completes for its callers.</summary>
    internal static class TentacleTasks
    {
        /// <summary>A completion whose task resumes its callers as this platform allows.</summary>
        internal static TaskCompletionSource<T> NewCompletion<T>()
        {
            return new TaskCompletionSource<T>(
                TentacleCoreNative.InBrowser ? TaskCreationOptions.None : TaskCreationOptions.RunContinuationsAsynchronously);
        }

        /// <summary>
        /// Runs <paramref name="complete"/>, which completes tasks from
        /// <see cref="NewCompletion{T}"/>, so that in a WebGL player their callers
        /// resume inline, as they can nowhere else there.
        /// </summary>
        internal static void Complete(Action complete)
        {
            if (!TentacleCoreNative.InBrowser)
            {
                complete();
                return;
            }
            var context = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(null);
            try
            {
                complete();
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(context);
            }
        }
    }

    // Paired mode's transport in a WebGL player. Failing every attempt, said
    // once, is what the client already does with a Tentacle that is not there:
    // it keeps retrying quietly, never throws, and never waits on anything.
    /// <summary>
    /// The session socket for a game that can't reach the Tentacle app: every
    /// connection attempt fails, and the first one says why.
    /// </summary>
    internal sealed class TentacleUnreachableAppSocket : ITentacleSocket
    {
        private readonly string problem;
        private bool reported;

#pragma warning disable 67 // Never raised: no connection ever opens.
        /// <inheritdoc />
        public event Action<string, JsonValue> MessageReceived;

        /// <inheritdoc />
        public event Action<string> Disconnected;

        /// <inheritdoc />
        public event Action<string> Faulted;
#pragma warning restore 67

        /// <summary>A socket that reports <paramref name="problem"/> on its first attempt.</summary>
        public TentacleUnreachableAppSocket(string problem)
        {
            this.problem = problem;
        }

        /// <inheritdoc />
        public Task<bool> ConnectAsync(string url, CancellationToken cancellationToken)
        {
            if (!reported)
            {
                reported = true;
                TentacleLog.Error(problem);
            }
            return Task.FromResult(false);
        }

        /// <inheritdoc />
        public Task DisconnectAsync()
        {
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task SendAsync(string messageType, JsonValue data)
        {
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public void Dispose()
        {
        }
    }
}
