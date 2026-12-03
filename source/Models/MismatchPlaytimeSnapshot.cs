using Playnite.SDK.Data;
using System;

namespace GameActivity.Models
{
    /// <summary>
    /// Local snapshot of Playnite playtime fields captured before a mismatch apply.
    /// </summary>
    public class MismatchPlaytimeSnapshot
    {
        /// <summary>Playnite game identifier.</summary>
        public Guid GameId { get; set; }

        /// <summary>Game display name at capture time.</summary>
        public string GameName { get; set; }

        /// <summary>UTC timestamp when the snapshot was written.</summary>
        public DateTime CapturedAtUtc { get; set; }

        /// <summary>Playnite playtime (seconds) before apply.</summary>
        public ulong Playtime { get; set; }

        /// <summary>Playnite play count before apply.</summary>
        public ulong PlayCount { get; set; }

        /// <summary>Playnite last activity before apply.</summary>
        public DateTime? LastActivity { get; set; }

        /// <summary>GA session playtime that was applied after this snapshot.</summary>
        public ulong AppliedPlaytime { get; set; }

        /// <summary>GA session count that was applied after this snapshot.</summary>
        public ulong AppliedPlayCount { get; set; }

        /// <summary>GA last session date that was applied after this snapshot.</summary>
        public DateTime? AppliedLastActivity { get; set; }

        /// <summary>Absolute path of the JSON file when loaded from disk.</summary>
        [DontSerialize]
        public string FilePath { get; set; }
    }
}
