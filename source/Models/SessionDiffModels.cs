using System;
using System.Collections.Generic;

namespace GameActivity.Models
{
	/// <summary>
	/// Classification of one session when comparing a restore source to the live database.
	/// </summary>
	public enum SessionDiffStatus
	{
		/// <summary>Present in the source and absent from the live database.</summary>
		Missing = 0,

		/// <summary>Same time slot, but duration or hardware details differ.</summary>
		Different = 1,

		/// <summary>Already present in the live database within matching tolerances.</summary>
		Identical = 2,

		/// <summary>Present only in the live database; kept by a non-destructive merge.</summary>
		LocalOnly = 3
	}

	/// <summary>
	/// Comparison result for a single session of one game.
	/// </summary>
	public class SessionDiffEntry
	{
		/// <summary>Playnite game identifier.</summary>
		public Guid GameId { get; set; }

		/// <summary>Display name of the game when known.</summary>
		public string GameName { get; set; }

		/// <summary>Comparison status.</summary>
		public SessionDiffStatus Status { get; set; }

		/// <summary>Session from the restore source; null for <see cref="SessionDiffStatus.LocalOnly"/>.</summary>
		public Activity SourceSession { get; set; }

		/// <summary>Session from the live database; null for <see cref="SessionDiffStatus.Missing"/>.</summary>
		public Activity LocalSession { get; set; }
	}

	/// <summary>
	/// Comparison result for every session of one game.
	/// </summary>
	public class GameSessionDiff
	{
		/// <summary>Playnite game identifier.</summary>
		public Guid GameId { get; set; }

		/// <summary>Display name of the game when known.</summary>
		public string GameName { get; set; }

		/// <summary>Per-session comparison rows.</summary>
		public List<SessionDiffEntry> Sessions { get; set; } = new List<SessionDiffEntry>();
	}

	/// <summary>
	/// Outcome of a selective restore.
	/// </summary>
	public class SessionRestoreResult
	{
		/// <summary>True when the restore finished without a fatal error.</summary>
		public bool Success { get; set; }

		/// <summary>Absolute path of the pre-restore snapshot archive, if created.</summary>
		public string SnapshotPath { get; set; }

		/// <summary>Number of missing sessions added to the live database.</summary>
		public int AddedCount { get; set; }

		/// <summary>Number of differing sessions replaced from the source.</summary>
		public int ReplacedCount { get; set; }

		/// <summary>Number of selected rows skipped (identical, local-only, or invalid).</summary>
		public int SkippedCount { get; set; }

		/// <summary>Number of games that failed to persist.</summary>
		public int FailedGameCount { get; set; }

		/// <summary>Game identifiers whose GameActivity records were updated.</summary>
		public List<Guid> UpdatedGameIds { get; set; } = new List<Guid>();

		/// <summary>True when <c>Configurations.json</c> was restored from the source archive.</summary>
		public bool ConfigurationsRestored { get; set; }
	}
}
