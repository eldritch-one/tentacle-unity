// Copyright Tentacle. All Rights Reserved.
using System;
using System.Collections.Generic;
using Tcl.Json;

namespace Tcl
{
    /// <summary>
    /// An event that needs a Twitch permission, with what listens to it now: what
    /// connecting checks, to warn about one the account's permissions keep quiet.
    /// </summary>
    internal readonly struct PermissionedEvent
    {
        internal PermissionedEvent(string name, Delegate listeners, string[] permissions, string[] names)
        {
            Name = name;
            Listeners = listeners;
            Permissions = permissions;
            Names = names;
        }

        /// <summary>The event's name, as the surface declares it.</summary>
        internal string Name { get; }

        /// <summary>Its subscribers now, or null for none.</summary>
        internal Delegate Listeners { get; }

        /// <summary>The permissions any one of which lets it fire for Twitch, as their ids.</summary>
        internal string[] Permissions { get; }

        /// <summary>The same permissions, by the names Tentacle shows them by.</summary>
        internal string[] Names { get; }
    }

    /// <summary>
    /// A component that subscribes to events to forward them to listeners of its
    /// own. Its subscription is not a listener by itself: it says whether it has
    /// any for an event.
    /// </summary>
    internal interface IEventRelay
    {
        /// <summary>Whether anything listens to <paramref name="eventName"/> through this relay.</summary>
        bool IsListened(string eventName);
    }

    /// <summary>
    /// Warns in the log about every event a game listens to that the Twitch
    /// account's permissions keep quiet, once each until the account allows
    /// something else, as Twitch's connection is reported.
    /// </summary>
    internal sealed class QuietEventWarnings
    {
        private static readonly List<IEventRelay> relays = new List<IEventRelay>();

        private readonly HashSet<string> warned = new HashSet<string>();
        private string allowedKey;

        /// <summary>Counts <paramref name="relay"/>'s listeners as the events' own while it is enabled.</summary>
        internal static void AddRelay(IEventRelay relay)
        {
            if (!relays.Contains(relay)) relays.Add(relay);
        }

        /// <summary>Stops counting <paramref name="relay"/>'s listeners.</summary>
        internal static void RemoveRelay(IEventRelay relay)
        {
            relays.Remove(relay);
        }

        /// <summary>
        /// Warns about each of <paramref name="events"/> with a listener that
        /// <paramref name="connection"/>'s account won't let fire: one that needs a
        /// permission the account has allowed none of. <paramref name="prefix"/>
        /// says where the events are reached (<c>Tentacle.Twitch.</c>), and a
        /// cross-platform event is quiet for Twitch alone, since no other platform's
        /// side needs a permission of its own: Kick's needs none, and everything
        /// YouTube sends arrives in the chat its sign-in always allows.
        /// </summary>
        internal void Check(PlatformConnection connection, IEnumerable<PermissionedEvent> events, string prefix, bool crossPlatform)
        {
            if (connection == null || connection.Platform != StreamPlatform.Twitch) return;
            if (connection.Account == null || connection.NeedsReconnect || connection.Permissions == null) return;

            var allowed = new HashSet<string>();
            foreach (var permission in connection.Permissions.Allowed) allowed.Add(Enums.ToWire(permission));
            var sorted = new List<string>(allowed);
            sorted.Sort(StringComparer.Ordinal);
            var key = string.Join(" ", sorted);
            if (key != allowedKey)
            {
                allowedKey = key;
                warned.Clear();
            }

            foreach (var permissioned in events)
            {
                if (Array.Exists(permissioned.Permissions, allowed.Contains)) continue;
                if (!IsListened(permissioned)) continue;
                var name = prefix + permissioned.Name;
                if (!warned.Add(name)) continue;
                TentacleLog.Warn("Tentacle: " + Message(name, crossPlatform, permissioned.Names));
            }
        }

        /// <summary>
        /// Whether anything listens to <paramref name="permissioned"/>: a subscriber
        /// of its own, or a relay that has a listener for it.
        /// </summary>
        private static bool IsListened(PermissionedEvent permissioned)
        {
            if (permissioned.Listeners != null)
            {
                foreach (var listener in permissioned.Listeners.GetInvocationList())
                {
                    if (!(listener.Target is IEventRelay)) return true;
                }
            }
            foreach (var relay in relays)
            {
                if (relay.IsListened(permissioned.Name)) return true;
            }
            return false;
        }

        /// <summary>What a quiet event is logged as, its permissions named as the Tentacle app names them.</summary>
        internal static string Message(string eventName, bool crossPlatform, string[] names)
        {
            var which = names.Length > 1 ? "one of them" : "it";
            return eventName + " won't fire" + (crossPlatform ? " for Twitch" : "") + ": it needs the " + QuotedNames(names)
                + " permission on Twitch, which this account hasn't allowed. Sign in to Twitch again with " + which + " turned on.";
        }

        /// <summary>
        /// <paramref name="names"/> as one phrase, each in quotes so it reads as a name within the
        /// sentence: "Polls" alone, "Polls" or "Clips", or "Polls", "Clips", or "Videos".
        /// </summary>
        internal static string QuotedNames(IList<string> names)
        {
            var quoted = new List<string>();
            foreach (var name in names) quoted.Add("\"" + name + "\"");
            if (quoted.Count <= 2) return string.Join(" or ", quoted);
            return string.Join(", ", quoted.GetRange(0, quoted.Count - 1)) + ", or " + quoted[quoted.Count - 1];
        }
    }
}
