// Copyright Tentacle. All Rights Reserved.
using System;
using Tcl.Json;

namespace Tcl
{
    // The Unreal plugin's UTentacle_YouTube, by name and by event. Split in two
    // like Tentacle_Kick: the generated half
    // (Runtime/Generated/Stream/Tentacle_YouTube.PlatformEvents.cs) declares one
    // event per YouTube event kind, named after YouTube's own reference, and
    // RaisePlatformEvent, held to Unreal's Tentacle_YouTube.h by a generator test;
    // this half keeps the call that addresses YouTube alone. Tentacle adds nothing
    // to YouTube, so it has no Extras, and the client raises its per-kind events
    // straight through RaisePlatformEvent. It has no API requests beyond its chat
    // send, so unlike Kick it has no generated requests half.
    /// <summary>
    /// YouTube on its own, in YouTube's own words: every message in a live
    /// stream's chat, one event per kind, and the call that addresses YouTube
    /// alone. Reached as <c>Tentacle.YouTube</c>.
    ///
    /// Every YouTube message type has an event of its own, named after the type
    /// YouTube's reference gives it, that hands over that kind already typed:
    /// <c>OnSuperChat</c> with a <see cref="StreamEvent_YouTube_SuperChat"/>, and
    /// <c>OnTextMessage</c> with every chat message, commands included. What
    /// YouTube shares with the other platforms also has a cross-platform event on
    /// the entry point itself, such as <see cref="TentacleClient.OnDonation"/> for
    /// a Super Chat or a cheer, raised right after the YouTube event here.
    ///
    /// For one YouTube event, the entry point's <see cref="TentacleClient.OnStreamEvent"/>
    /// fires first, then the kind's own event here, then the entry point's
    /// cross-platform event for the kind, if it has one (for a chat message, its
    /// message or command event, then its emoji and emote events).
    ///
    /// Features:
    /// - One event per YouTube event kind, typed as that kind, with the viewer the
    ///   event concerns wherever it concerns one
    /// - YouTube's own chat send, as the streamer
    /// - Handlers run on the thread that pumps the client, each on its own, so one
    ///   that throws stops no other
    /// </summary>
    public sealed partial class Tentacle_YouTube
    {
        /// <summary>
        /// Longest message <see cref="SendChatMessage"/> accepts, in characters.
        /// A longer one is refused with a warning rather than sent.
        /// </summary>
        public const int ChatMessageMaxLength = 200;

        private readonly TentacleClient client;

        /// <summary>Creates the YouTube surface for a client.</summary>
        internal Tentacle_YouTube(TentacleClient client)
        {
            this.client = client;
        }

        // YouTube has no message of its own on the wire: the entry point's message,
        // naming the platform, is what reaches YouTube alone, and what Unreal sends.
        /// <summary>
        /// Sends a message to the live stream's YouTube chat. It goes out as the
        /// streamer, since YouTube has no bot identity, and only while a stream
        /// with a chat is live. To send on every connected platform at once, use
        /// <see cref="TentacleClient.SendChatMessage"/> instead.
        ///
        /// Fire-and-forget: a message YouTube refuses surfaces in Tentacle's log
        /// rather than here. An empty message, or one over
        /// <see cref="ChatMessageMaxLength"/> characters, is refused with a
        /// warning rather than sent.
        /// </summary>
        /// <param name="message">The message.</param>
        public void SendChatMessage(string message)
        {
            if (!TentacleClient.IsSendableChatText(message, ChatMessageMaxLength))
            {
                return;
            }

            client.SendSocketMessage("Stream_SendChatMessage", JsonValue.Object(
                JsonValue.Member("message", JsonValue.FromString(message)),
                JsonValue.Member("platform", JsonValue.FromString(Enums.ToWire(StreamPlatform.YouTube))),
                JsonValue.Member("isBot", JsonValue.FromBool(false))));
        }

        /// <summary>Raises a one-argument event, each subscriber on its own.</summary>
        private static void Raise<T>(Action<T> handler, T argument)
        {
            TentacleHandlers.Raise(handler, argument, "stream");
        }

        /// <summary>Raises a two-argument event, each subscriber on its own.</summary>
        private static void Raise<T>(Action<T, Viewer> handler, T argument, Viewer viewer)
        {
            TentacleHandlers.Raise(handler, argument, viewer, "stream");
        }
    }
}
