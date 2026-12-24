using CommonPluginsShared;
using CommonPluginsShared.Extensions;
using GameActivity.Models;
using Playnite.SDK;
using Playnite.SDK.Data;
using Playnite.SDK.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace GameActivity.Services
{
	/// <summary>
	/// Compares restore-source sessions with the live GameActivity database and applies a non-destructive merge.
	/// Shared by ZIP archive restore and Playnite log reconstruction.
	/// </summary>
	public static class SessionDiffService
	{
		/// <summary>Maximum absolute date gap, in seconds, to treat two sessions as the same slot.</summary>
		public const int DateToleranceSeconds = 120;

		/// <summary>Maximum absolute duration gap, in seconds, to treat two matched sessions as identical.</summary>
		public const int DurationToleranceSeconds = 10;

		private static readonly ILogger Logger = LogManager.GetLogger();

		private static GameActivityDatabase PluginDatabase => GameActivity.PluginDatabase;

		/// <summary>
		/// Builds a per-game session comparison between <paramref name="sourceGames"/> and the live database.
		/// </summary>
		/// <param name="sourceGames">Source records keyed by Playnite game identifier.</param>
		/// <param name="ignoreDetails">When true, date and duration alone decide identity. Used for reconstructed log sessions that have no hardware details.</param>
		/// <returns>Diff rows for every game present in the source or in the live database.</returns>
		public static IList<GameSessionDiff> Compare(IDictionary<Guid, GameActivities> sourceGames, bool ignoreDetails = false)
		{
			Dictionary<Guid, IList<Activity>> sourceSessions = new Dictionary<Guid, IList<Activity>>();
			if (sourceGames != null)
			{
				foreach (KeyValuePair<Guid, GameActivities> pair in sourceGames)
				{
					sourceSessions[pair.Key] = pair.Value?.Items ?? new List<Activity>();
				}
			}

			return CompareSessions(sourceSessions, ignoreDetails);
		}

		/// <summary>
		/// Builds a per-game session comparison from raw session lists (ZIP or reconstructed logs).
		/// </summary>
		/// <param name="sourceSessions">Source sessions keyed by Playnite game identifier.</param>
		/// <param name="ignoreDetails">When true, date and duration alone decide identity.</param>
		/// <returns>Diff rows for every game present in the source or in the live database.</returns>
		public static IList<GameSessionDiff> CompareSessions(IDictionary<Guid, IList<Activity>> sourceSessions, bool ignoreDetails = false)
		{
			List<GameSessionDiff> results = new List<GameSessionDiff>();
			HashSet<Guid> gameIds = new HashSet<Guid>();
			int sourceGameCount = sourceSessions?.Count ?? 0;
			Common.LogDebug($"[SessionDiff][compare] start sourceGames={sourceGameCount} ignoreDetails={ignoreDetails}");

			if (!SessionBackupService.WaitForDatabase())
			{
				Logger.Warn("[SessionDiff][compare] skipped reason=database-not-loaded");
				return results;
			}

			if (sourceSessions != null)
			{
				foreach (Guid id in sourceSessions.Keys)
				{
					gameIds.Add(id);
				}
			}

			foreach (GameActivities local in PluginDatabase.GetAllCache())
			{
				if (local != null)
				{
					gameIds.Add(local.Id);
				}
			}

			foreach (Guid gameId in gameIds.OrderBy(x => ResolveGameName(x)))
			{
				IList<Activity> source = null;
				if (sourceSessions != null)
				{
					sourceSessions.TryGetValue(gameId, out source);
				}

				GameActivities local = PluginDatabase.GetOnlyCache(gameId);
				results.Add(CompareGame(gameId, source, local?.Items, ignoreDetails));
			}

			int missing = 0;
			int different = 0;
			int identical = 0;
			int localOnly = 0;
			foreach (GameSessionDiff gameDiff in results)
			{
				foreach (SessionDiffEntry entry in gameDiff.Sessions)
				{
					switch (entry.Status)
					{
						case SessionDiffStatus.Missing:
							missing++;
							break;
						case SessionDiffStatus.Different:
							different++;
							break;
						case SessionDiffStatus.Identical:
							identical++;
							break;
						case SessionDiffStatus.LocalOnly:
							localOnly++;
							break;
					}
				}
			}

			Logger.Info(
				$"[SessionDiff][compare] games={results.Count} missing={missing} different={different} identical={identical} localOnly={localOnly} ignoreDetails={ignoreDetails}");
			return results;
		}

		/// <summary>
		/// Applies selected missing/different sessions after writing a pre-restore snapshot.
		/// Local-only sessions are never deleted.
		/// </summary>
		/// <param name="selectedEntries">Rows chosen for restore. <see cref="SessionDiffStatus.Missing"/> rows are added; <see cref="SessionDiffStatus.Different"/> rows are replaced only when <paramref name="ignoreDetails"/> is false.</param>
		/// <param name="applyToPlaynite">When true, also updates Playnite playtime fields after a successful GameActivity merge.</param>
		/// <param name="configurationsArchivePath">Optional ZIP path used to restore <c>Configurations.json</c>.</param>
		/// <param name="restoreConfigurations">When true, extracts <c>Configurations.json</c> from <paramref name="configurationsArchivePath"/> after the session merge, and only when no game restore failed.</param>
		/// <param name="ignoreDetails">When true, a nearby local session with the same duration is treated as already present, and <see cref="SessionDiffStatus.Different"/> replacements are refused to preserve local monitoring details.</param>
		/// <returns>Restore summary, including the snapshot path.</returns>
		public static SessionRestoreResult ApplyRestore(
			IEnumerable<SessionDiffEntry> selectedEntries,
			bool applyToPlaynite,
			string configurationsArchivePath = null,
			bool restoreConfigurations = false,
			bool ignoreDetails = false)
		{
			SessionRestoreResult result = new SessionRestoreResult();
			List<SessionDiffEntry> selected = selectedEntries == null
				? new List<SessionDiffEntry>()
				: selectedEntries.Where(x => x != null).ToList();

			if (selected.Count == 0 && !restoreConfigurations)
			{
				Logger.Warn("[SessionDiff][restore] skipped reason=empty-selection");
				result.Success = true;
				return result;
			}

			if (selected.Count == 0 && restoreConfigurations)
			{
				if (!SessionBackupService.WaitForDatabase())
				{
					Logger.Warn("[SessionDiff][restore] skipped reason=database-not-loaded");
					result.Success = false;
					return result;
				}

				result.SnapshotPath = SessionBackupService.CreateBackup(SessionBackupKind.PreRestore);
				if (string.IsNullOrEmpty(result.SnapshotPath))
				{
					Logger.Error("[SessionDiff][restore] aborted reason=snapshot-failed");
					result.Success = false;
					return result;
				}

				result.ConfigurationsRestored = SessionBackupService.TryRestoreConfigurations(configurationsArchivePath);
				result.Success = result.ConfigurationsRestored;
				Logger.Info(
					$"[SessionDiff][restore] configurations-only success={result.Success} snapshot={System.IO.Path.GetFileName(result.SnapshotPath)}");
				return result;
			}

			if (!SessionBackupService.WaitForDatabase())
			{
				Logger.Warn("[SessionDiff][restore] skipped reason=database-not-loaded");
				result.Success = false;
				return result;
			}

			Common.LogDebug($"[SessionDiff][restore] start selected={selected.Count} applyToPlaynite={applyToPlaynite} configurations={restoreConfigurations} ignoreDetails={ignoreDetails}");
			string snapshotPath = SessionBackupService.CreateBackup(SessionBackupKind.PreRestore);
			result.SnapshotPath = snapshotPath;
			if (string.IsNullOrEmpty(snapshotPath))
			{
				Logger.Error("[SessionDiff][restore] aborted reason=snapshot-failed");
				result.Success = false;
				return result;
			}

			Dictionary<Guid, List<SessionDiffEntry>> byGame = selected
				.GroupBy(x => x.GameId)
				.ToDictionary(g => g.Key, g => g.ToList());

			foreach (KeyValuePair<Guid, List<SessionDiffEntry>> pair in byGame)
			{
				try
				{
					ApplyGameRestore(pair.Key, pair.Value, applyToPlaynite, ignoreDetails, result);
				}
				catch (Exception ex)
				{
					result.FailedGameCount++;
					Common.LogError(ex, false, true, PluginDatabase.PluginName);
				}
			}

			RefreshThemeIfNeeded(result.UpdatedGameIds);

			if (restoreConfigurations)
			{
				if (result.FailedGameCount > 0)
				{
					result.ConfigurationsRestored = false;
					Logger.Warn($"[SessionDiff][restore] configurations skipped reason=game-failures failedGames={result.FailedGameCount}");
				}
				else
				{
					result.ConfigurationsRestored = SessionBackupService.TryRestoreConfigurations(configurationsArchivePath);
					if (!result.ConfigurationsRestored)
					{
						Logger.Warn("[SessionDiff][restore] configurations restore failed");
					}
				}
			}

			result.Success = result.FailedGameCount == 0 && (!restoreConfigurations || result.ConfigurationsRestored);
			Logger.Info(
				$"[SessionDiff][restore] added={result.AddedCount} replaced={result.ReplacedCount} skipped={result.SkippedCount} failedGames={result.FailedGameCount} playnite={applyToPlaynite} configurations={result.ConfigurationsRestored} snapshot={System.IO.Path.GetFileName(snapshotPath)}");
			return result;
		}

		private static GameSessionDiff CompareGame(Guid gameId, IList<Activity> sourceItems, IList<Activity> localItems, bool ignoreDetails)
		{
			string gameName = ResolveGameName(gameId);
			GameSessionDiff diff = new GameSessionDiff
			{
				GameId = gameId,
				GameName = gameName
			};

			List<Activity> source = CloneSessions(sourceItems);
			List<Activity> local = CloneSessions(localItems);
			bool[] localUsed = new bool[local.Count];

			foreach (Activity sourceSession in source.OrderBy(x => x.DateSession.ToUtc()))
			{
				int matchIndex = FindBestMatch(sourceSession, local, localUsed);
				if (matchIndex < 0)
				{
					diff.Sessions.Add(new SessionDiffEntry
					{
						GameId = gameId,
						GameName = gameName,
						Status = SessionDiffStatus.Missing,
						SourceSession = sourceSession
					});
					continue;
				}

				localUsed[matchIndex] = true;
				Activity localSession = local[matchIndex];
				diff.Sessions.Add(new SessionDiffEntry
				{
					GameId = gameId,
					GameName = gameName,
					Status = AreSessionsIdentical(sourceSession, localSession, ignoreDetails)
						? SessionDiffStatus.Identical
						: SessionDiffStatus.Different,
					SourceSession = sourceSession,
					LocalSession = localSession
				});
			}

			for (int i = 0; i < local.Count; i++)
			{
				if (localUsed[i])
				{
					continue;
				}

				diff.Sessions.Add(new SessionDiffEntry
				{
					GameId = gameId,
					GameName = gameName,
					Status = SessionDiffStatus.LocalOnly,
					LocalSession = local[i]
				});
			}

			return diff;
		}

		private static void ApplyGameRestore(
			Guid gameId,
			List<SessionDiffEntry> entries,
			bool applyToPlaynite,
			bool ignoreDetails,
			SessionRestoreResult result)
		{
			Game game = API.Instance.Database.Games.Get(gameId);
			if (game == null)
			{
				result.FailedGameCount++;
				Logger.Warn($"[SessionDiff][restore] skip gameId={gameId} reason=game-missing");
				return;
			}

			GameActivities live = PluginDatabase.Get(gameId);
			if (live == null)
			{
				result.FailedGameCount++;
				Logger.Warn($"[SessionDiff][restore] skip gameId={gameId} reason=ga-missing");
				return;
			}

			if (live.Items == null)
			{
				live.Items = new List<Activity>();
			}

			List<Activity> previousItems = CloneSessions(live.Items);
			int addedCount = 0;
			int replacedCount = 0;
			int skippedCount = 0;
			bool changed = false;
			bool[] liveUsed = new bool[live.Items.Count];
			foreach (SessionDiffEntry entry in entries)
			{
				if (entry.Status == SessionDiffStatus.Missing && entry.SourceSession != null)
				{
					int matchIndex = FindBestMatch(entry.SourceSession, live.Items, liveUsed);
					if (matchIndex >= 0 && AreSessionsIdentical(entry.SourceSession, live.Items[matchIndex], ignoreDetails))
					{
						liveUsed[matchIndex] = true;
						skippedCount++;
						Common.LogDebug($"[SessionDiff][restore] skip add gameId={gameId} reason=already-present");
						continue;
					}

					if (matchIndex >= 0)
					{
						Common.LogDebug($"[SessionDiff][restore] add gameId={gameId} reason=nearby-not-identical");
					}

					live.Items.Add(CloneSession(entry.SourceSession));
					Array.Resize(ref liveUsed, live.Items.Count);
					liveUsed[live.Items.Count - 1] = true;
					addedCount++;
					changed = true;
					continue;
				}

				if (entry.Status == SessionDiffStatus.Different && entry.SourceSession != null && entry.LocalSession != null)
				{
					if (ignoreDetails)
					{
						skippedCount++;
						Logger.Warn($"[SessionDiff][restore] skip replace gameId={gameId} reason=ignore-details");
						continue;
					}

					int index = FindLocalIndex(live.Items, entry.LocalSession);
					if (index < 0)
					{
						skippedCount++;
						Logger.Warn($"[SessionDiff][restore] skip replace gameId={gameId} reason=local-session-missing");
						continue;
					}

					live.Items[index] = CloneSession(entry.SourceSession);
					replacedCount++;
					changed = true;
					continue;
				}

				skippedCount++;
			}

			if (!changed)
			{
				result.SkippedCount += skippedCount;
				return;
			}

			live.Items = live.Items.OrderBy(x => x.DateSession.ToUtc()).ToList();
			if (!TryPersistGameActivities(live))
			{
				live.Items = previousItems;
				result.FailedGameCount++;
				Logger.Error($"[SessionDiff][restore] persist-failed gameId={gameId}");
				return;
			}

			result.AddedCount += addedCount;
			result.ReplacedCount += replacedCount;
			result.SkippedCount += skippedCount;
			result.UpdatedGameIds.Add(gameId);

			if (applyToPlaynite && !TryApplyPlayniteFields(game, live))
			{
				result.FailedGameCount++;
			}
		}

		/// <summary>
		/// Persists merged sessions and confirms the JSON file matches the in-memory session slots.
		/// </summary>
		private static bool TryPersistGameActivities(GameActivities live)
		{
			PluginDatabase.Update(live);

			string jsonPath = System.IO.Path.Combine(
				PluginDatabase.Paths.PluginDatabasePath,
				live.Id.ToString() + ".json");
			if (!System.IO.File.Exists(jsonPath))
			{
				return false;
			}

			GameActivities persisted;
			if (!Serialization.TryFromJsonFile(jsonPath, out persisted) || persisted?.Items == null)
			{
				return false;
			}

			return SessionsMatch(live.Items, persisted.Items);
		}

		private static bool SessionsMatch(List<Activity> expected, List<Activity> actual)
		{
			if (expected == null || actual == null || expected.Count != actual.Count)
			{
				return false;
			}

			for (int i = 0; i < expected.Count; i++)
			{
				Activity left = expected[i];
				Activity right = actual[i];
				if (left == null || right == null)
				{
					return false;
				}

				if (left.DateSession.ToUtc() != right.DateSession.ToUtc()
					|| left.ElapsedSeconds != right.ElapsedSeconds)
				{
					return false;
				}
			}

			return true;
		}

		private static bool TryApplyPlayniteFields(Game game, GameActivities live)
		{
			if (!MismatchPlaytimeSnapshotStore.TrySaveBeforeApply(game, live))
			{
				Logger.Warn($"[SessionDiff][restore] playnite-skip gameId={game.Id} reason=snapshot-failed");
				return false;
			}

			game.PlayCount = live.Count;
			game.Playtime = live.SessionPlaytime;
			Activity lastSession = live.Items?
				.OrderByDescending(x => x.DateSession.ToUtc())
				.FirstOrDefault();
			if (lastSession != null && lastSession.DateSession != default(DateTime))
			{
				game.LastActivity = lastSession.DateSession.ToLocalTime();
			}

			Action persist = () =>
			{
				API.Instance.Database.Games.Update(game);
				game.OnPropertyChanged();
			};

			if (API.Instance.MainView?.UIDispatcher != null)
			{
				API.Instance.MainView.UIDispatcher.Invoke(persist);
			}
			else
			{
				persist();
			}

			return true;
		}

		private static void RefreshThemeIfNeeded(List<Guid> updatedGameIds)
		{
			Game context = PluginDatabase.GameContext;
			if (context == null || updatedGameIds == null || !updatedGameIds.Contains(context.Id))
			{
				return;
			}

			Action refresh = () => PluginDatabase.SetThemesResources(context);
			if (API.Instance.MainView?.UIDispatcher != null)
			{
				API.Instance.MainView.UIDispatcher.BeginInvoke(refresh);
			}
			else
			{
				refresh();
			}
		}

		private static int FindBestMatch(Activity sourceSession, List<Activity> local, bool[] localUsed)
		{
			int bestIndex = -1;
			double bestDelta = double.MaxValue;
			DateTime sourceUtc = sourceSession.DateSession.ToUtc();

			for (int i = 0; i < local.Count; i++)
			{
				if (localUsed[i] || local[i] == null)
				{
					continue;
				}

				double delta = Math.Abs((local[i].DateSession.ToUtc() - sourceUtc).TotalSeconds);
				if (delta <= DateToleranceSeconds && delta < bestDelta)
				{
					bestDelta = delta;
					bestIndex = i;
				}
			}

			return bestIndex;
		}

		private static bool AreSessionsIdentical(Activity source, Activity local, bool ignoreDetails)
		{
			ulong durationDelta = source.ElapsedSeconds > local.ElapsedSeconds
				? source.ElapsedSeconds - local.ElapsedSeconds
				: local.ElapsedSeconds - source.ElapsedSeconds;
			if (durationDelta > (ulong)DurationToleranceSeconds)
			{
				return false;
			}

			if (ignoreDetails)
			{
				return true;
			}

			return string.Equals(SerializeDetails(source), SerializeDetails(local), StringComparison.Ordinal);
		}

		private static string SerializeDetails(Activity session)
		{
			List<ActivityDetailsData> details = session?.Details ?? new List<ActivityDetailsData>();
			return Serialization.ToJson(details);
		}

		private static int FindLocalIndex(List<Activity> items, Activity localSession)
		{
			int bestIndex = -1;
			double bestDelta = double.MaxValue;
			DateTime localUtc = localSession.DateSession.ToUtc();

			for (int i = 0; i < items.Count; i++)
			{
				Activity candidate = items[i];
				if (candidate == null)
				{
					continue;
				}

				double delta = Math.Abs((candidate.DateSession.ToUtc() - localUtc).TotalSeconds);
				if (delta <= DateToleranceSeconds
					&& candidate.ElapsedSeconds == localSession.ElapsedSeconds
					&& delta < bestDelta)
				{
					bestDelta = delta;
					bestIndex = i;
				}
			}

			return bestIndex;
		}

		private static List<Activity> CloneSessions(IList<Activity> items)
		{
			List<Activity> clone = new List<Activity>();
			if (items == null)
			{
				return clone;
			}

			foreach (Activity item in items)
			{
				if (item != null)
				{
					clone.Add(CloneSession(item));
				}
			}

			return clone;
		}

		private static Activity CloneSession(Activity session)
		{
			Activity clone = Serialization.GetClone(session);
			return clone ?? session;
		}

		private static string ResolveGameName(Guid gameId)
		{
			Game game = API.Instance?.Database?.Games?.Get(gameId);
			if (game != null && !string.IsNullOrEmpty(game.Name))
			{
				return game.Name;
			}

			GameActivities local = PluginDatabase.GetOnlyCache(gameId);
			if (local != null && !string.IsNullOrEmpty(local.Name))
			{
				return local.Name;
			}

			return gameId.ToString();
		}
	}
}
