// Copyright Tentacle. All Rights Reserved.
using UnityEngine;
using UnityEngine.Events;

namespace Tcl
{
    // The YouTube counterpart of TentacleEventRelay, which says why the relays are
    // split per surface. Of Tentacle_YouTube's per-kind events it relays only the
    // chat message, as TentacleTwitchEventRelay and TentacleKickEventRelay relay
    // only theirs.
    /// <summary>
    /// YouTube's chat message as a UnityEvent you fill in from the Inspector.
    ///
    /// The UnityEvent carries the name and the arguments of the
    /// <see cref="Tentacle_YouTube"/> event it relays, <c>OnTextMessage</c>. Every
    /// other YouTube event, such as <c>OnSuperChat</c>, is for code: subscribe
    /// to it on <c>Tentacle.YouTube</c>, or match the kind in a listener on the
    /// <see cref="TentacleEventRelay"/>'s <c>OnStreamEvent</c>, which carries
    /// every one of them.
    ///
    /// Subscriptions are made in OnEnable and dropped in OnDisable, so a disabled
    /// object costs nothing and a destroyed one leaves no dangling handler.
    /// </summary>
    [AddComponentMenu("Tentacle/Tentacle - YouTube Event Relay")]
#if UNITY_2021_2_OR_NEWER
    [Icon(TentacleIcon.Path)]
#endif
    public sealed class TentacleYouTubeEventRelay : MonoBehaviour
    {
        [Tooltip("Raised for every YouTube chat message, commands included.")]
        [SerializeField]
        private UnityEvent<StreamEvent_YouTube_TextMessage, Viewer> onTextMessage =
            new UnityEvent<StreamEvent_YouTube_TextMessage, Viewer>();

        /// <summary>The YouTube surface this relay subscribed to, so it unsubscribes from the same one.</summary>
        private Tentacle_YouTube subscribed;

        /// <summary>Relays <see cref="Tentacle_YouTube.OnTextMessage"/>.</summary>
        public UnityEvent<StreamEvent_YouTube_TextMessage, Viewer> OnTextMessage
        {
            get { return onTextMessage; }
        }

        /// <summary>Starts relaying.</summary>
        private void OnEnable()
        {
            StartRelaying();
        }

        /// <summary>Stops relaying.</summary>
        private void OnDisable()
        {
            StopRelaying();
        }

        // Split out of OnEnable and OnDisable for the reason
        // CustomControlComponent.RegisterControl gives: Unity runs the enable
        // lifecycle only in play mode.
        /// <summary>Subscribes to the client's YouTube surface. What OnEnable does.</summary>
        internal void StartRelaying()
        {
            if (subscribed != null) return;
            subscribed = TentacleRelay.Client.YouTube;

            subscribed.OnTextMessage += RelayTextMessage;
        }

        /// <summary>
        /// Unsubscribes from the surface this relay actually subscribed to, never
        /// through Tentacle, for the reason <see cref="TentacleEventRelay"/> gives.
        /// What OnDisable does.
        /// </summary>
        internal void StopRelaying()
        {
            if (subscribed == null) return;

            subscribed.OnTextMessage -= RelayTextMessage;
            subscribed = null;
        }

        private void RelayTextMessage(StreamEvent_YouTube_TextMessage e, Viewer v) { TentacleRelay.Invoke(onTextMessage, e, v); }
    }
}
