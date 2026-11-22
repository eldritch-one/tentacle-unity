// Copyright Tentacle. All Rights Reserved.
using System;
using Tcl.Json;

namespace Tcl
{
    /// <summary>Whether what Tentacle keeps is saved, as <see cref="DataStatus.State"/> says.</summary>
    public enum DataState
    {
        /// <summary>
        /// Not known yet: no session has opened, or the Tentacle the game connected
        /// to doesn't say. Treat it as saved.
        /// </summary>
        NotReported,

        /// <summary>Saved in Tentacle's data folder, so it is still there the next time the game runs.</summary>
        Saved,

        /// <summary>
        /// Kept in memory only, because Tentacle couldn't use its data folder.
        /// Tentacle still works, but nothing it keeps is saved this session.
        /// <see cref="DataStatus.Reason"/> says why.
        /// </summary>
        Temporary,
    }

    /// <summary>Why what Tentacle keeps is temporary, as <see cref="DataStatus.Reason"/> says.</summary>
    public enum DataTemporaryReason
    {
        /// <summary>It isn't temporary.</summary>
        None,

        /// <summary>A newer version of Tentacle last used the data folder, so this version left it as it was.</summary>
        NewerVersion,

        /// <summary>The data folder couldn't be opened or read. <see cref="DataStatus.Detail"/> says what went wrong.</summary>
        OpenFailed,

        /// <summary>Another page is using the data. This only happens when Tentacle runs in a web browser.</summary>
        InUse,

        /// <summary>Tentacle was started without a data folder.</summary>
        NoDataFolder,
    }

    // Unreal's FTclDataStatus and Godot's TclDataStatus: the dataStatus of the
    // core's Session_Welcome (ELD-451), read by hand with the welcome because the
    // welcome is outside the generated type surface. A welcome without one, from
    // a Tentacle app or core older than ELD-451, reads as NotReported, never as
    // Temporary. The sentences in Describe are the core's own
    // (DataStatus::message in crates/tentacle-core/src/data_status.rs), which
    // every plugin logs word for word.
    /// <summary>
    /// Whether what Tentacle keeps, such as sign-ins, viewers, and their values,
    /// is saved, and why not when it isn't. Tentacle says so as each session
    /// opens, and <see cref="TentacleClient.DataStatus"/> holds the latest.
    /// </summary>
    public sealed class DataStatus : IEquatable<DataStatus>
    {
        /// <summary>The status before Tentacle has said anything, and from a Tentacle that doesn't.</summary>
        internal static readonly DataStatus NotReportedStatus =
            new DataStatus(DataState.NotReported, DataTemporaryReason.None, "", "");

        /// <summary>Whether what Tentacle keeps is saved.</summary>
        public DataState State { get; private set; }

        /// <summary>Why it is temporary, or <see cref="DataTemporaryReason.None"/> when <see cref="State"/> isn't <see cref="DataState.Temporary"/>.</summary>
        public DataTemporaryReason Reason { get; private set; }

        /// <summary>The folder Tentacle keeps its data in, or empty when Tentacle didn't name one.</summary>
        public string DataFolder { get; private set; }

        /// <summary>What went wrong when Tentacle couldn't use its data, in the words of whatever refused it, or empty.</summary>
        public string Detail { get; private set; }

        /// <summary>
        /// One sentence saying what is wrong and what to do about it, or empty
        /// unless <see cref="State"/> is <see cref="DataState.Temporary"/>. It is
        /// the warning Tentacle logs, ready for a game to show the player too.
        /// </summary>
        public string Message { get; private set; }

        /// <summary>True when nothing Tentacle keeps is saved this session: <see cref="State"/> is <see cref="DataState.Temporary"/>.</summary>
        public bool IsTemporary
        {
            get { return State == DataState.Temporary; }
        }

        /// <summary>
        /// A status. <paramref name="reason"/> is kept only for a temporary
        /// status, and a temporary one always has a reason: none at all reads as
        /// <see cref="DataTemporaryReason.OpenFailed"/>.
        /// </summary>
        internal DataStatus(DataState state, DataTemporaryReason reason, string dataFolder, string detail)
        {
            State = state;
            if (state != DataState.Temporary) reason = DataTemporaryReason.None;
            else if (reason == DataTemporaryReason.None) reason = DataTemporaryReason.OpenFailed;
            Reason = reason;
            DataFolder = dataFolder ?? "";
            Detail = detail ?? "";
            Message = Describe(State, Reason, DataFolder, Detail);
        }

        /// <summary>
        /// The status a <c>Session_Welcome</c>'s data carries as <c>dataStatus</c>,
        /// or the not-reported one when it carries none, or one this version
        /// cannot read.
        /// </summary>
        internal static DataStatus FromWelcome(JsonValue welcome)
        {
            var status = welcome != null ? welcome["dataStatus"] : null;
            if (status == null || status.Kind != JsonKind.Object) return NotReportedStatus;

            DataState state;
            switch (JsonRead.ReadOptionalString(status, "state"))
            {
                case "saved":
                    state = DataState.Saved;
                    break;
                case "temporary":
                    state = DataState.Temporary;
                    break;
                default:
                    // A state a later Tentacle added: saying nothing is safer
                    // than guessing, and never reads as temporary.
                    return NotReportedStatus;
            }

            return new DataStatus(
                state,
                ReadReason(JsonRead.ReadOptionalString(status, "reason")),
                JsonRead.ReadOptionalString(status, "dataFolder"),
                JsonRead.ReadOptionalString(status, "detail"));
        }

        /// <summary>
        /// A temporary status's reason as the welcome spells it. One this version
        /// does not know is still temporary, and reads as the data folder not
        /// opening, the most general of the reasons.
        /// </summary>
        private static DataTemporaryReason ReadReason(string reason)
        {
            switch (reason)
            {
                case "newerVersion":
                    return DataTemporaryReason.NewerVersion;
                case "inUse":
                    return DataTemporaryReason.InUse;
                case "noDataFolder":
                    return DataTemporaryReason.NoDataFolder;
                default:
                    return DataTemporaryReason.OpenFailed;
            }
        }

        /// <summary>The sentence a temporary status is logged with, or empty for any other.</summary>
        private static string Describe(DataState state, DataTemporaryReason reason, string dataFolder, string detail)
        {
            if (state != DataState.Temporary) return "";
            var data = dataFolder.Length > 0 ? "Tentacle's data in " + dataFolder : "Tentacle's data";
            switch (reason)
            {
                case DataTemporaryReason.NewerVersion:
                    return data + " was last used by a newer version of Tentacle, so this version can't use it, and nothing will be saved this session. "
                        + "Update Tentacle, or move or restore the data folder.";
                case DataTemporaryReason.InUse:
                    return data + " is in use by another page, so nothing will be saved this session. Close the other page, then start again.";
                case DataTemporaryReason.NoDataFolder:
                    return "Tentacle has no data folder, so nothing will be saved this session.";
                default:
                    return data + " couldn't be opened" + (detail.Length > 0 ? " (" + detail + ")" : "")
                        + ", so nothing will be saved this session. Check the data folder, or move or restore it.";
            }
        }

        /// <inheritdoc />
        public bool Equals(DataStatus other)
        {
            if (ReferenceEquals(other, null)) return false;
            return State == other.State
                && Reason == other.Reason
                && DataFolder == other.DataFolder
                && Detail == other.Detail;
        }

        /// <inheritdoc />
        public override bool Equals(object obj)
        {
            return Equals(obj as DataStatus);
        }

        /// <inheritdoc />
        public override int GetHashCode()
        {
            unchecked
            {
                var hash = (int)State;
                hash = (hash * 397) ^ (int)Reason;
                hash = (hash * 397) ^ DataFolder.GetHashCode();
                hash = (hash * 397) ^ Detail.GetHashCode();
                return hash;
            }
        }
    }
}
