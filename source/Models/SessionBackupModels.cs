using Playnite.SDK.Data;
using System;

namespace GameActivity.Models
{
	/// <summary>
	/// Startup cadence for automatic session archives.
	/// </summary>
	public enum SessionBackupFrequency
	{
		/// <summary>Never run automatically; backups are created only on demand.</summary>
		Manual = 0,

		/// <summary>Create an archive on every Playnite startup.</summary>
		EveryStartup = 1,

		/// <summary>Create an archive at most once per UTC calendar day.</summary>
		OnceADay = 2,

		/// <summary>Create an archive at most once every seven days (UTC).</summary>
		OnceAWeek = 3,

		/// <summary>Create an archive when the UTC calendar month of the last archive is older than the current month.</summary>
		OnceAMonth = 4
	}

	/// <summary>
	/// Reason a session archive was created.
	/// </summary>
	public enum SessionBackupKind
	{
		/// <summary>Created by the startup scheduler.</summary>
		Startup = 0,

		/// <summary>Created by an explicit backup request.</summary>
		Manual = 1,

		/// <summary>Created immediately before a selective restore.</summary>
		PreRestore = 2
	}

	/// <summary>
	/// Lightweight archive header stored as <c>manifest.json</c> inside each ZIP.
	/// </summary>
	public class SessionBackupManifest
	{
		/// <summary>UTC timestamp when the archive was created.</summary>
		public DateTime CreatedAtUtc { get; set; }

		/// <summary>Plugin version that wrote the archive.</summary>
		public string PluginVersion { get; set; }

		/// <summary>Why the archive was created.</summary>
		public SessionBackupKind Kind { get; set; }

		/// <summary>Number of game JSON files included in the archive.</summary>
		public int GameCount { get; set; }

		/// <summary>Total number of sessions across all included games.</summary>
		public int SessionCount { get; set; }

		/// <summary>True when <c>Configurations.json</c> was included.</summary>
		public bool HasConfigurations { get; set; }
	}

	/// <summary>
	/// Listing entry for one archive, built from the manifest without unpacking game JSON.
	/// </summary>
	public class SessionBackupInfo
	{
		/// <summary>Absolute path of the ZIP file.</summary>
		[DontSerialize]
		public string FilePath { get; set; }

		/// <summary>File name of the ZIP archive.</summary>
		[DontSerialize]
		public string FileName { get; set; }

		/// <summary>Manifest read from the archive.</summary>
		public SessionBackupManifest Manifest { get; set; }
	}
}
