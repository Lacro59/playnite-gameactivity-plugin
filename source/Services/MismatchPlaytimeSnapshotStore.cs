using CommonPlayniteShared.Common;
using CommonPluginsShared;
using GameActivity.Models;
using Playnite.SDK;
using Playnite.SDK.Data;
using Playnite.SDK.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace GameActivity.Services
{
    /// <summary>
    /// Persists Playnite playtime snapshots under the plugin user data folder before mismatch apply.
    /// </summary>
    public static class MismatchPlaytimeSnapshotStore
    {
        private const string FolderName = "MismatchPlaytimeSnapshots";
        private const int MaxSnapshotsPerGame = 25;

        private static ILogger Logger => LogManager.GetLogger();
        private static GameActivityDatabase PluginDatabase => GameActivity.PluginDatabase;

        /// <summary>
        /// Absolute directory that stores mismatch playtime snapshot JSON files.
        /// </summary>
        public static string SnapshotsDirectory
        {
            get
            {
                return Path.Combine(PluginDatabase.Paths.PluginUserDataPath, FolderName);
            }
        }

        /// <summary>
        /// Captures Playnite values before overwrite and appends a timestamped JSON file.
        /// </summary>
        /// <param name="game">Playnite game about to be updated.</param>
        /// <param name="ga">GameActivity data that will be applied.</param>
        /// <returns>True when the snapshot file was written.</returns>
        public static bool TrySaveBeforeApply(Game game, GameActivities ga)
        {
            if (game == null || ga == null)
            {
                Logger.Warn("[MismatchSnapshot][save] skipped gameOrGa=null");
                return false;
            }

            try
            {
                DateTime capturedAtUtc = DateTime.UtcNow;
                DateTime? appliedLastActivity = ga.GetLastSessionActivity()?.DateSession.ToLocalTime();

                MismatchPlaytimeSnapshot snapshot = new MismatchPlaytimeSnapshot
                {
                    GameId = game.Id,
                    GameName = game.Name,
                    CapturedAtUtc = capturedAtUtc,
                    Playtime = game.Playtime,
                    PlayCount = game.PlayCount,
                    LastActivity = game.LastActivity,
                    AppliedPlaytime = ga.SessionPlaytime,
                    AppliedPlayCount = ga.Count,
                    AppliedLastActivity = appliedLastActivity
                };

                string fileName = string.Format(
                    CultureInfo.InvariantCulture,
                    "{0:N}_{1:yyyyMMddHHmmssfff}.json",
                    game.Id,
                    capturedAtUtc);
                string filePath = Path.Combine(SnapshotsDirectory, fileName);

                FileSystem.WriteStringToFileSafe(filePath, Serialization.ToJson(snapshot));
                snapshot.FilePath = filePath;

                Logger.Info(
                    $"[MismatchSnapshot][save] gameId={game.Id} playtime={snapshot.Playtime} playCount={snapshot.PlayCount} path={fileName}");

                PruneOldest(game.Id);
                return true;
            }
            catch (Exception ex)
            {
                Common.LogError(ex, false, true, PluginDatabase.PluginName);
                return false;
            }
        }

        /// <summary>
        /// Lists snapshots, newest first. Optional <paramref name="gameId"/> filters one game.
        /// </summary>
        public static IList<MismatchPlaytimeSnapshot> List(Guid? gameId = null)
        {
            List<MismatchPlaytimeSnapshot> results = new List<MismatchPlaytimeSnapshot>();

            try
            {
                if (!Directory.Exists(SnapshotsDirectory))
                {
                    return results;
                }

                string searchPattern = gameId.HasValue
                    ? string.Format(CultureInfo.InvariantCulture, "{0:N}_*.json", gameId.Value)
                    : "*.json";

                foreach (string filePath in Directory.EnumerateFiles(SnapshotsDirectory, searchPattern))
                {
                    MismatchPlaytimeSnapshot snapshot = TryLoad(filePath);
                    if (snapshot != null)
                    {
                        results.Add(snapshot);
                    }
                }

                return results
                    .OrderByDescending(x => x.CapturedAtUtc)
                    .ToList();
            }
            catch (Exception ex)
            {
                Common.LogError(ex, false, true, PluginDatabase.PluginName);
                return results;
            }
        }

        /// <summary>
        /// Loads a snapshot JSON file.
        /// </summary>
        /// <param name="filePath">Absolute path under the snapshots directory.</param>
        /// <returns>The snapshot, or null when missing or invalid.</returns>
        public static MismatchPlaytimeSnapshot TryLoad(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                return null;
            }

            try
            {
                if (!Serialization.TryFromJsonFile(filePath, out MismatchPlaytimeSnapshot snapshot) || snapshot == null)
                {
                    Logger.Warn($"[MismatchSnapshot][load] invalid path={Path.GetFileName(filePath)}");
                    return null;
                }

                snapshot.FilePath = filePath;
                return snapshot;
            }
            catch (Exception ex)
            {
                Common.LogError(ex, false, true, PluginDatabase.PluginName);
                return null;
            }
        }

        /// <summary>
        /// Restores Playnite Playtime / PlayCount / LastActivity from a snapshot file.
        /// </summary>
        /// <param name="filePath">Absolute path of the snapshot JSON.</param>
        /// <returns>True when the Playnite game was updated.</returns>
        public static bool TryRestore(string filePath)
        {
            MismatchPlaytimeSnapshot snapshot = TryLoad(filePath);
            if (snapshot == null)
            {
                Logger.Warn($"[MismatchSnapshot][restore] missingOrInvalid path={filePath}");
                return false;
            }

            return TryRestore(snapshot);
        }

        /// <summary>
        /// Restores Playnite Playtime / PlayCount / LastActivity from a loaded snapshot.
        /// </summary>
        public static bool TryRestore(MismatchPlaytimeSnapshot snapshot)
        {
            if (snapshot == null)
            {
                Logger.Warn("[MismatchSnapshot][restore] skipped snapshot=null");
                return false;
            }

            try
            {
                Game game = API.Instance.Database.Games.Get(snapshot.GameId);
                if (game == null)
                {
                    Logger.Warn($"[MismatchSnapshot][restore] gameMissing gameId={snapshot.GameId}");
                    return false;
                }

                game.Playtime = snapshot.Playtime;
                game.PlayCount = snapshot.PlayCount;
                game.LastActivity = snapshot.LastActivity;
                API.Instance.Database.Games.Update(game);

                Logger.Info(
                    $"[MismatchSnapshot][restore] gameId={snapshot.GameId} playtime={snapshot.Playtime} playCount={snapshot.PlayCount}");
                return true;
            }
            catch (Exception ex)
            {
                Common.LogError(ex, false, true, PluginDatabase.PluginName);
                return false;
            }
        }

        /// <summary>
        /// Copies a snapshot JSON to <paramref name="destinationPath"/> for user export.
        /// </summary>
        public static bool TryExport(string filePath, string destinationPath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || string.IsNullOrWhiteSpace(destinationPath))
            {
                return false;
            }

            if (!File.Exists(filePath))
            {
                Logger.Warn($"[MismatchSnapshot][export] missing path={filePath}");
                return false;
            }

            try
            {
                FileSystem.PrepareSaveFile(destinationPath);
                File.Copy(filePath, destinationPath, true);
                Logger.Info($"[MismatchSnapshot][export] from={Path.GetFileName(filePath)} to={destinationPath}");
                return true;
            }
            catch (Exception ex)
            {
                Common.LogError(ex, false, true, PluginDatabase.PluginName);
                return false;
            }
        }

        private static void PruneOldest(Guid gameId)
        {
            try
            {
                List<MismatchPlaytimeSnapshot> snapshots = List(gameId).ToList();
                if (snapshots.Count <= MaxSnapshotsPerGame)
                {
                    return;
                }

                foreach (MismatchPlaytimeSnapshot obsolete in snapshots.Skip(MaxSnapshotsPerGame))
                {
                    if (string.IsNullOrEmpty(obsolete.FilePath))
                    {
                        continue;
                    }

                    FileSystem.DeleteFileSafe(obsolete.FilePath);
                    Common.LogDebug(
                        $"[MismatchSnapshot][prune] gameId={gameId} path={Path.GetFileName(obsolete.FilePath)}");
                }
            }
            catch (Exception ex)
            {
                Common.LogError(ex, false, false, PluginDatabase.PluginName);
            }
        }
    }
}
