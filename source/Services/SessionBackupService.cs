using CommonPlayniteShared.Common;
using CommonPluginsShared;
using CommonPluginsShared.Extensions;
using CommonPluginsShared.SystemInfo;
using GameActivity.Models;
using Playnite.SDK;
using Playnite.SDK.Data;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace GameActivity.Services
{
	/// <summary>
	/// Creates, lists and reads GameActivity session ZIP archives.
	/// Startup backups run asynchronously and never throw to the Playnite UI thread.
	/// </summary>
	public static class SessionBackupService
	{
		private const string ManifestEntryName = "manifest.json";
		private const string ConfigurationsFileName = "Configurations.json";
		private const string DefaultFolderName = "Backups";
		private const string ArchivePrefix = "GameActivity_";
		private const string PreRestoreArchivePrefix = "GameActivity_prerestore_";
		private const int DatabaseWaitTimeoutMilliseconds = 60000;

		private static readonly ILogger Logger = LogManager.GetLogger();
		private static readonly object BackupLock = new object();

		private static GameActivityDatabase PluginDatabase => GameActivity.PluginDatabase;

		/// <summary>
		/// Starts the startup backup on a background thread.
		/// Failures are logged and never propagated to the caller.
		/// </summary>
		public static void StartStartupBackup()
		{
			Common.LogDebug("[SessionBackup][startup] scheduled");
			Task.Run(() =>
			{
				try
				{
					TryRunStartupBackup();
				}
				catch (Exception ex)
				{
					Common.LogError(ex, false, true, PluginDatabase.PluginName);
				}
			});
		}

		/// <summary>
		/// Waits for the plugin database, then creates a startup archive when settings require it.
		/// </summary>
		/// <returns>True when an archive was written.</returns>
		public static bool TryRunStartupBackup()
		{
			if (!WaitForDatabase())
			{
				Logger.Warn("[SessionBackup][startup] skipped reason=database-not-loaded");
				return false;
			}

			GameActivitySettings settings = PluginDatabase.PluginSettings;
			if (settings == null)
			{
				Logger.Warn("[SessionBackup][startup] skipped reason=settings-null");
				return false;
			}

			if (!settings.AutoBackupEnabled)
			{
				Common.LogDebug("[SessionBackup][startup] skipped reason=disabled");
				return false;
			}

			if (!IsBackupDue(settings, DateTime.UtcNow))
			{
				Common.LogDebug(
					$"[SessionBackup][startup] skipped reason=not-due frequency={settings.AutoBackupFrequency} lastUtc={settings.AutoBackupLastDateUtc:o}");
				return false;
			}

			string archivePath = CreateBackup(SessionBackupKind.Startup);
			return !string.IsNullOrEmpty(archivePath);
		}

		/// <summary>
		/// Creates a ZIP archive of the live session database and <c>Configurations.json</c>.
		/// </summary>
		/// <param name="kind">Why the archive is created.</param>
		/// <returns>Absolute path of the archive, or null on failure.</returns>
		public static string CreateBackup(SessionBackupKind kind)
		{
			lock (BackupLock)
			{
				string backupDirectory = null;
				string tempPath = null;
				try
				{
					if (!WaitForDatabase())
					{
						Logger.Warn($"[SessionBackup][create] skipped kind={kind} reason=database-not-loaded");
						return null;
					}

					GameActivitySettings persistedSettings = LoadPersistedSettings();
					backupDirectory = ResolveBackupDirectory(persistedSettings);
					Common.LogDebug($"[SessionBackup][create] kind={kind} directory={backupDirectory} maxCount={persistedSettings?.AutoBackupMaxCount}");
					FileSystem.CreateDirectory(backupDirectory);
					CleanupIncompleteArchives(backupDirectory);

					DateTime createdAtUtc = DateTime.UtcNow;
					string fileName = string.Format(
						CultureInfo.InvariantCulture,
						"{0}{1}_{2:yyyyMMdd_HHmmss}.zip",
						ArchivePrefix,
						kind.ToString().ToLowerInvariant(),
						createdAtUtc);
					string archivePath = Path.Combine(backupDirectory, fileName);
					tempPath = archivePath + ".tmp";

					if (File.Exists(tempPath))
					{
						FileSystem.DeleteFileSafe(tempPath);
					}

					SessionBackupManifest manifest = WriteArchive(tempPath, kind, createdAtUtc);
					if (File.Exists(archivePath))
					{
						FileSystem.DeleteFileSafe(archivePath);
					}

					File.Move(tempPath, archivePath);
					tempPath = null;

					int maxCount = persistedSettings?.AutoBackupMaxCount ?? PluginDatabase.PluginSettings.AutoBackupMaxCount;
					PurgeOldArchives(backupDirectory, maxCount, kind);
					if (kind != SessionBackupKind.PreRestore)
					{
						UpdateLastBackupDate(createdAtUtc);
					}

					Logger.Info(
						$"[SessionBackup][create] kind={kind} games={manifest.GameCount} sessions={manifest.SessionCount} file={fileName}");
					return archivePath;
				}
				catch (Exception ex)
				{
					Common.LogError(ex, false, true, PluginDatabase.PluginName);
					TryDeleteFile(tempPath);
					return null;
				}
			}
		}

		/// <summary>
		/// Lists archives in the persisted backup folder, newest first, using only <c>manifest.json</c>.
		/// Unsaved settings edits are ignored until the next Save.
		/// </summary>
		/// <returns>Archive descriptors; empty when the folder is missing or unreadable.</returns>
		public static IList<SessionBackupInfo> ListBackups()
		{
			List<SessionBackupInfo> results = new List<SessionBackupInfo>();
			try
			{
				string backupDirectory = ResolveBackupDirectory();
				if (!Directory.Exists(backupDirectory))
				{
					return results;
				}

				foreach (string filePath in Directory.EnumerateFiles(backupDirectory, ArchivePrefix + "*.zip"))
				{
					SessionBackupManifest manifest = TryReadManifest(filePath);
					if (manifest == null)
					{
						Logger.Warn($"[SessionBackup][list] skipped file={Path.GetFileName(filePath)} reason=manifest-missing");
						continue;
					}

					results.Add(new SessionBackupInfo
					{
						FilePath = filePath,
						FileName = Path.GetFileName(filePath),
						Manifest = manifest
					});
				}

				List<SessionBackupInfo> ordered = results
					.OrderByDescending(x => x.Manifest.CreatedAtUtc)
					.ToList();
				Common.LogDebug($"[SessionBackup][list] directory={backupDirectory} count={ordered.Count}");
				return ordered;
			}
			catch (Exception ex)
			{
				Common.LogError(ex, false, true, PluginDatabase.PluginName);
				return results;
			}
		}

		/// <summary>
		/// Reads game session records from an archive. Optionally filters to one game.
		/// </summary>
		/// <param name="archivePath">Absolute ZIP path.</param>
		/// <param name="gameId">Optional game filter.</param>
		/// <returns>Game records keyed by Playnite identifier, or <c>null</c> when the archive cannot be opened.</returns>
		public static Dictionary<Guid, GameActivities> ReadGameActivities(string archivePath, Guid? gameId = null)
		{
			Dictionary<Guid, GameActivities> results = new Dictionary<Guid, GameActivities>();
			if (string.IsNullOrWhiteSpace(archivePath) || !File.Exists(archivePath))
			{
				Logger.Warn("[SessionBackup][read] skipped reason=archive-missing");
				return null;
			}

			try
			{
				using (ZipArchive zip = ZipFile.OpenRead(archivePath))
				{
					foreach (ZipArchiveEntry entry in zip.Entries)
					{
						Guid entryGameId;
						if (!TryGetGameIdFromEntry(entry, out entryGameId))
						{
							continue;
						}

						if (gameId.HasValue && entryGameId != gameId.Value)
						{
							continue;
						}

						GameActivities activities = TryDeserializeGameActivities(entry);
						if (activities == null)
						{
							Logger.Warn($"[SessionBackup][read] invalid entry={entry.FullName}");
							continue;
						}

						if (activities.Id == Guid.Empty)
						{
							activities.Id = entryGameId;
						}

						results[entryGameId] = activities;
					}
				}

				Common.LogDebug($"[SessionBackup][read] file={Path.GetFileName(archivePath)} games={results.Count}");
				return results;
			}
			catch (Exception ex)
			{
				Common.LogError(ex, false, true, PluginDatabase.PluginName);
				return null;
			}
		}

		/// <summary>
		/// Deletes one archive that lives in the persisted backup folder.
		/// </summary>
		/// <param name="archivePath">Absolute ZIP path.</param>
		/// <returns>True when the file was deleted.</returns>
		public static bool DeleteBackup(string archivePath)
		{
			if (string.IsNullOrWhiteSpace(archivePath) || !File.Exists(archivePath))
			{
				Logger.Warn("[SessionBackup][delete] skipped reason=archive-missing");
				return false;
			}

			try
			{
				string backupDirectory = Path.GetFullPath(ResolveBackupDirectory())
					.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
				string fullPath = Path.GetFullPath(archivePath);
				string fileName = Path.GetFileName(fullPath);
				string parentDirectory = Path.GetDirectoryName(fullPath);
				if (string.IsNullOrEmpty(parentDirectory))
				{
					Logger.Warn($"[SessionBackup][delete] skipped file={fileName} reason=outside-backup-folder");
					return false;
				}

				parentDirectory = Path.GetFullPath(parentDirectory)
					.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
				if (!string.Equals(parentDirectory, backupDirectory, StringComparison.OrdinalIgnoreCase)
					|| !fileName.StartsWith(ArchivePrefix, StringComparison.OrdinalIgnoreCase)
					|| !fileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
				{
					Logger.Warn($"[SessionBackup][delete] skipped file={fileName} reason=outside-backup-folder");
					return false;
				}

				FileSystem.DeleteFileSafe(fullPath);
				if (File.Exists(fullPath))
				{
					Logger.Warn($"[SessionBackup][delete] failed file={fileName} reason=still-present");
					return false;
				}

				Logger.Info($"[SessionBackup][delete] file={fileName}");
				return true;
			}
			catch (Exception ex)
			{
				Common.LogError(ex, false, true, PluginDatabase.PluginName);
				return false;
			}
		}

		/// <summary>
		/// Extracts <c>Configurations.json</c> from an archive into the plugin user data folder.
		/// </summary>
		/// <param name="archivePath">Absolute ZIP path.</param>
		/// <returns>True when the configurations file was written.</returns>
		public static bool TryRestoreConfigurations(string archivePath)
		{
			if (string.IsNullOrWhiteSpace(archivePath) || !File.Exists(archivePath))
			{
				Logger.Warn("[SessionBackup][configurations] skipped reason=archive-missing");
				return false;
			}

			string tempPath = null;
			try
			{
				using (ZipArchive zip = ZipFile.OpenRead(archivePath))
				{
					ZipArchiveEntry entry = zip.GetEntry(ConfigurationsFileName);
					if (entry == null)
					{
						Logger.Warn($"[SessionBackup][configurations] skipped file={Path.GetFileName(archivePath)} reason=entry-missing");
						return false;
					}

					string destination = Path.Combine(PluginDatabase.Paths.PluginUserDataPath, ConfigurationsFileName);
					tempPath = destination + ".tmp";
					using (Stream input = entry.Open())
					using (FileStream output = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
					{
						input.CopyTo(output);
					}

					if (!TryValidateConfigurationsFile(tempPath))
					{
						Logger.Warn($"[SessionBackup][configurations] skipped file={Path.GetFileName(archivePath)} reason=invalid-json");
						TryDeleteFile(tempPath);
						return false;
					}

					if (File.Exists(destination))
					{
						File.Replace(tempPath, destination, null);
					}
					else
					{
						File.Move(tempPath, destination);
					}

					tempPath = null;
					PluginDatabase.ReloadSystemConfigurations();
					Logger.Info($"[SessionBackup][configurations] restored file={Path.GetFileName(archivePath)}");
					return true;
				}
			}
			catch (Exception ex)
			{
				Common.LogError(ex, false, true, PluginDatabase.PluginName);
				TryDeleteFile(tempPath);
				return false;
			}
		}

		/// <summary>
		/// Resolves the folder that stores ZIP archives from the last saved settings.
		/// Unsaved settings edits are ignored until the next Save.
		/// Relative custom paths are rooted under the plugin user data folder.
		/// </summary>
		/// <returns>Absolute directory path.</returns>
		public static string ResolveBackupDirectory()
		{
			return ResolveBackupDirectory(LoadPersistedSettings());
		}

		/// <summary>
		/// Resolves the folder that stores ZIP archives from the supplied settings snapshot.
		/// </summary>
		/// <param name="settings">Settings used for the custom directory; live settings when null.</param>
		/// <returns>Absolute directory path.</returns>
		public static string ResolveBackupDirectory(GameActivitySettings settings)
		{
			string custom = settings?.AutoBackupDirectory;
			if (!string.IsNullOrWhiteSpace(custom))
			{
				string trimmed = custom.Trim();
				if (!Path.IsPathRooted(trimmed))
				{
					trimmed = Path.Combine(PluginDatabase.Paths.PluginUserDataPath, trimmed);
				}

				return Path.GetFullPath(trimmed);
			}

			return Path.Combine(PluginDatabase.Paths.PluginUserDataPath, DefaultFolderName);
		}

		private static bool IsBackupDue(GameActivitySettings settings, DateTime utcNow)
		{
			switch (settings.AutoBackupFrequency)
			{
				case SessionBackupFrequency.Manual:
					return false;
				case SessionBackupFrequency.EveryStartup:
					return true;
				case SessionBackupFrequency.OnceADay:
					return settings.AutoBackupLastDateUtc == DateTime.MinValue
						|| utcNow.Date > settings.AutoBackupLastDateUtc.ToUtc().Date;
				case SessionBackupFrequency.OnceAWeek:
					return settings.AutoBackupLastDateUtc == DateTime.MinValue
						|| utcNow - settings.AutoBackupLastDateUtc >= TimeSpan.FromDays(7);
				case SessionBackupFrequency.OnceAMonth:
					DateTime lastUtc = settings.AutoBackupLastDateUtc.ToUtc();
					return settings.AutoBackupLastDateUtc == DateTime.MinValue
						|| utcNow.Year > lastUtc.Year
						|| (utcNow.Year == lastUtc.Year && utcNow.Month > lastUtc.Month);
				default:
					Logger.Warn($"[SessionBackup][due] unknown frequency={settings.AutoBackupFrequency}");
					return false;
			}
		}

		private static SessionBackupManifest WriteArchive(string tempPath, SessionBackupKind kind, DateTime createdAtUtc)
		{
			string databasePath = PluginDatabase.Paths.PluginDatabasePath;
			string configurationsPath = Path.Combine(PluginDatabase.Paths.PluginUserDataPath, ConfigurationsFileName);

			int gameCount = 0;
			int sessionCount = 0;
			bool hasConfigurations = File.Exists(configurationsPath);

			using (ZipArchive zip = ZipFile.Open(tempPath, ZipArchiveMode.Create))
			{
				if (Directory.Exists(databasePath))
				{
					foreach (string jsonPath in Directory.EnumerateFiles(databasePath, "*.json"))
					{
						Guid parsedId;
						if (!Guid.TryParse(Path.GetFileNameWithoutExtension(jsonPath), out parsedId))
						{
							Common.LogDebug($"[SessionBackup][create] skip non-game json={Path.GetFileName(jsonPath)}");
							continue;
						}

						string entryName = parsedId.ToString() + ".json";
						AddFileToArchive(zip, jsonPath, entryName);
						gameCount++;
						sessionCount += CountSessionsInFile(jsonPath);
					}
				}

				if (hasConfigurations)
				{
					AddFileToArchive(zip, configurationsPath, ConfigurationsFileName);
				}

				SessionBackupManifest manifest = new SessionBackupManifest
				{
					CreatedAtUtc = createdAtUtc,
					PluginVersion = GetPluginVersion(),
					Kind = kind,
					GameCount = gameCount,
					SessionCount = sessionCount,
					HasConfigurations = hasConfigurations
				};

				ZipArchiveEntry manifestEntry = zip.CreateEntry(ManifestEntryName, CompressionLevel.Optimal);
				using (Stream stream = manifestEntry.Open())
				using (StreamWriter writer = new StreamWriter(stream, new UTF8Encoding(false)))
				{
					writer.Write(Serialization.ToJson(manifest));
				}

				return manifest;
			}
		}

		private static void AddFileToArchive(ZipArchive zip, string sourcePath, string entryName)
		{
			ZipArchiveEntry entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
			using (FileStream input = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
			using (Stream output = entry.Open())
			{
				input.CopyTo(output);
			}
		}

		private static int CountSessionsInFile(string jsonPath)
		{
			try
			{
				if (!Serialization.TryFromJsonFile(jsonPath, out GameActivities activities) || activities?.Items == null)
				{
					return 0;
				}

				return activities.Items.Count;
			}
			catch (Exception ex)
			{
				Common.LogError(ex, false, false, PluginDatabase.PluginName);
				return 0;
			}
		}

		private static SessionBackupManifest TryReadManifest(string archivePath)
		{
			try
			{
				using (ZipArchive zip = ZipFile.OpenRead(archivePath))
				{
					ZipArchiveEntry entry = zip.GetEntry(ManifestEntryName);
					if (entry == null)
					{
						return null;
					}

					using (Stream stream = entry.Open())
					using (StreamReader reader = new StreamReader(stream, Encoding.UTF8))
					{
						string json = reader.ReadToEnd();
						SessionBackupManifest manifest;
						if (!Serialization.TryFromJson(json, out manifest) || manifest == null)
						{
							return null;
						}

						return manifest;
					}
				}
			}
			catch (Exception ex)
			{
				Common.LogError(ex, false, false, PluginDatabase.PluginName);
				return null;
			}
		}

		private static GameActivities TryDeserializeGameActivities(ZipArchiveEntry entry)
		{
			try
			{
				using (Stream stream = entry.Open())
				using (StreamReader reader = new StreamReader(stream, Encoding.UTF8))
				{
					string json = reader.ReadToEnd();
					GameActivities activities;
					if (!Serialization.TryFromJson(json, out activities))
					{
						return null;
					}

					return activities;
				}
			}
			catch (Exception ex)
			{
				Common.LogError(ex, false, false, PluginDatabase.PluginName);
				return null;
			}
		}

		private static bool TryGetGameIdFromEntry(ZipArchiveEntry entry, out Guid gameId)
		{
			gameId = Guid.Empty;
			if (entry == null || string.IsNullOrEmpty(entry.Name))
			{
				return false;
			}

			if (!entry.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
			{
				return false;
			}

			if (string.Equals(entry.Name, ManifestEntryName, StringComparison.OrdinalIgnoreCase)
				|| string.Equals(entry.Name, ConfigurationsFileName, StringComparison.OrdinalIgnoreCase))
			{
				return false;
			}

			return Guid.TryParse(Path.GetFileNameWithoutExtension(entry.Name), out gameId);
		}

		private static void PurgeOldArchives(string backupDirectory, int maxCount, SessionBackupKind kind)
		{
			int keep = maxCount < 1 ? 1 : maxCount;
			string pattern = kind == SessionBackupKind.PreRestore
				? PreRestoreArchivePrefix + "*.zip"
				: ArchivePrefix + "*.zip";
			List<string> archives = Directory.GetFiles(backupDirectory, pattern)
				.Where(x => kind == SessionBackupKind.PreRestore
					|| !Path.GetFileName(x).StartsWith(PreRestoreArchivePrefix, StringComparison.OrdinalIgnoreCase))
				.OrderByDescending(x => File.GetLastWriteTimeUtc(x))
				.ToList();

			for (int i = keep; i < archives.Count; i++)
			{
				try
				{
					FileSystem.DeleteFileSafe(archives[i]);
					Common.LogDebug($"[SessionBackup][purge] deleted file={Path.GetFileName(archives[i])}");
				}
				catch (Exception ex)
				{
					Common.LogError(ex, false, false, PluginDatabase.PluginName);
				}
			}

			if (archives.Count > keep)
			{
				Logger.Info($"[SessionBackup][purge] kept={keep} deleted={archives.Count - keep}");
			}
		}

		private static void CleanupIncompleteArchives(string backupDirectory)
		{
			if (!Directory.Exists(backupDirectory))
			{
				return;
			}

			foreach (string tempPath in Directory.EnumerateFiles(backupDirectory, ArchivePrefix + "*.zip.tmp"))
			{
				TryDeleteFile(tempPath);
				Logger.Warn($"[SessionBackup][cleanup] removed incomplete file={Path.GetFileName(tempPath)}");
			}
		}

		private static void UpdateLastBackupDate(DateTime createdAtUtc)
		{
			GameActivitySettings live = PluginDatabase.PluginSettings;
			if (live != null)
			{
				live.AutoBackupLastDateUtc = createdAtUtc;
			}

			try
			{
				PersistLastBackupDateOnUiThread(createdAtUtc);
			}
			catch (Exception ex)
			{
				Common.LogError(ex, false, false, PluginDatabase.PluginName);
			}
		}

		/// <summary>
		/// Persists only <see cref="GameActivitySettings.AutoBackupLastDateUtc"/> from disk settings.
		/// Live settings may contain unsaved edits and must not be written here.
		/// </summary>
		private static void PersistLastBackupDateOnUiThread(DateTime createdAtUtc)
		{
			Action persist = () =>
			{
				GameActivity plugin = GameActivity.PluginInstance;
				GameActivitySettings persisted = LoadPersistedSettings();
				if (plugin == null || persisted == null)
				{
					Logger.Warn("[SessionBackup][persist] skipped reason=persisted-settings-unavailable");
					return;
				}

				persisted.AutoBackupLastDateUtc = createdAtUtc;
				plugin.SavePluginSettings(persisted);
				Common.LogDebug($"[SessionBackup][persist] lastBackupUtc={createdAtUtc:o}");
			};

			System.Windows.Threading.Dispatcher dispatcher = Application.Current?.Dispatcher;
			if (dispatcher != null && !dispatcher.CheckAccess())
			{
				dispatcher.Invoke(persist);
				return;
			}

			persist();
		}

		/// <summary>
		/// Loads the last saved settings snapshot from disk, or live settings when the file is unavailable.
		/// </summary>
		/// <returns>Persisted settings when readable; otherwise the live instance.</returns>
		private static GameActivitySettings LoadPersistedSettings()
		{
			try
			{
				GameActivity plugin = GameActivity.PluginInstance;
				if (plugin == null)
				{
					return PluginDatabase.PluginSettings;
				}

				GameActivitySettings persisted = plugin.LoadPluginSettings<GameActivitySettings>();
				return persisted ?? PluginDatabase.PluginSettings;
			}
			catch (Exception ex)
			{
				Common.LogError(ex, false, false, PluginDatabase.PluginName);
				return PluginDatabase.PluginSettings;
			}
		}

		private static bool TryValidateConfigurationsFile(string path)
		{
			try
			{
				if (string.IsNullOrEmpty(path) || !File.Exists(path))
				{
					return false;
				}

				return Serialization.TryFromJsonFile(path, out List<SystemConfiguration> configurations)
					&& configurations != null;
			}
			catch (Exception ex)
			{
				Common.LogError(ex, false, false, PluginDatabase.PluginName);
				return false;
			}
		}

		/// <summary>
		/// Waits until the plugin database reports that it is loaded.
		/// </summary>
		/// <returns>True when the database is ready before the timeout.</returns>
		internal static bool WaitForDatabase()
		{
			if (PluginDatabase == null)
			{
				return false;
			}

			return SpinWait.SpinUntil(() => PluginDatabase.IsLoaded, DatabaseWaitTimeoutMilliseconds);
		}

		private static string GetPluginVersion()
		{
			try
			{
				Version version = Assembly.GetExecutingAssembly().GetName().Version;
				return version != null ? version.ToString() : string.Empty;
			}
			catch (Exception ex)
			{
				Common.LogDebug($"[SessionBackup][version] unavailable reason={ex.GetType().Name}");
				return string.Empty;
			}
		}

		private static void TryDeleteFile(string path)
		{
			if (string.IsNullOrEmpty(path) || !File.Exists(path))
			{
				return;
			}

			try
			{
				FileSystem.DeleteFileSafe(path);
			}
			catch (Exception ex)
			{
				Common.LogError(ex, false, false, PluginDatabase.PluginName);
			}
		}
	}
}
