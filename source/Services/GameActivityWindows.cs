using CommonPluginsShared;
using CommonPluginsShared.Interfaces;
using CommonPluginsShared.Plugins;
using GameActivity;
using GameActivity.Models;
using GameActivity.ViewModels;
using GameActivity.Views;
using Playnite.SDK;
using Playnite.SDK.Models;
using Playnite.SDK.Plugins;
using System;
using System.Linq;
using System.Windows;

namespace GameActivity.Services
{
	/// <summary>
	/// Opens GameActivity windows and dialogs (game view, overview, add session, mismatch, etc.).
	/// </summary>
	public class GameActivityWindows : PluginWindows
	{
		private GameActivityDatabase Database => PluginDatabase as GameActivityDatabase;

		public GameActivityWindows(string pluginName, IPluginDatabase pluginDatabase) : base(pluginName, pluginDatabase)
		{
		}

		/// <summary>
		/// Opens the add-session dialog for <paramref name="game"/> and, on confirm, persists the new activity
		/// to the plugin database and updates Playnite playtime / play count / last activity.
		/// </summary>
		/// <param name="plugin">GameActivity plugin instance (required by the dialog).</param>
		/// <param name="game">Target Playnite game.</param>
		/// <returns>The created <see cref="Activity"/>, or <c>null</c> if cancelled, invalid, or failed.</returns>
		public Activity ShowAddGameSessionDialog(GameActivity plugin, Game game)
		{
			if (plugin == null || game == null)
			{
				Logger.Warn("[GameActivityWindows][AddSession] skipped pluginOrGame=null");
				return null;
			}

			if (Database == null)
			{
				Logger.Warn($"[GameActivityWindows][AddSession] skipped database=null game=\"{game.Name}\"");
				return null;
			}

			WindowOptions windowOptions = new WindowOptions
			{
				ShowMinimizeButton = false,
				ShowMaximizeButton = false,
				ShowCloseButton = true,
				MinHeight = 450,
				Width = 500,
				EnableWindowPersistence = false
			};

			try
			{
				GameActivityAddTime viewExtension = new GameActivityAddTime(plugin, game, null);
				Window window = PlayniteUiHelper.CreateExtensionWindow(
					ResourceProvider.GetString("LOCGaAddNewGameSession"),
					viewExtension,
					windowOptions);
				_ = window.ShowDialog();

				Activity activity = viewExtension.Activity;
				if (activity == null)
				{
					Common.LogDebug($"[GameActivityWindows][AddSession] cancelled game=\"{game.Name}\" id={game.Id}");
					return null;
				}

				GameActivities gameActivities = Database.Get(game);
				if (gameActivities == null)
				{
					Logger.Warn($"[GameActivityWindows][AddSession] no GameActivities game=\"{game.Name}\" id={game.Id}");
					return null;
				}

				gameActivities.Items.Add(activity);

				if (activity.ElapsedSeconds >= 0)
				{
					game.Playtime += activity.ElapsedSeconds;
					game.PlayCount++;
				}

				game.LastActivity = gameActivities.Items.Max(x => x.DateSession).ToLocalTime();
				API.Instance.Database.Games.Update(game);
				Database.Update(gameActivities);

				Logger.Info(
					$"[GameActivityWindows][AddSession] ok game=\"{game.Name}\" id={game.Id} elapsedSeconds={activity.ElapsedSeconds}");
				return activity;
			}
			catch (Exception ex)
			{
				Common.LogError(
					ex,
					false,
					$"[GameActivityWindows][AddSession] failed game=\"{game.Name}\" id={game.Id}",
					true,
					PluginName);
				return null;
			}
		}

		public override void ShowPluginGameDataWindow(GenericPlugin plugin, Game gameContext)
		{
#if DEBUG
			DebugTimer openTimer = new DebugTimer("GameActivityWindows.ShowPluginGameDataWindow(game)");
#endif
			WindowOptions windowOptions = new WindowOptions
			{
				ShowMinimizeButton = false,
				ShowMaximizeButton = true,
				ShowCloseButton = true,
				CanBeResizable = true,
				Height = 740,
				MinWidth = 1280,
				WidthPercent = 90,
				WindowPersistenceKey = "GameActivity.GameView"
			};

			var viewExtension = new GameActivityViewSingle((GameActivity)plugin, gameContext);
#if DEBUG
			openTimer.Step("ViewSingle constructed");
#endif
			Window windowExtension = PlayniteUiHelper.CreateExtensionWindow(
				PluginName,
				viewExtension,
				windowOptions);
#if DEBUG
			openTimer.Step("window created");
			// Stop before ShowDialog — dialog lifetime is not part of open latency.
			openTimer.Stop("before ShowDialog");
#endif
			windowExtension.ShowDialog();
		}

		public override void ShowPluginGameDataWindow(GenericPlugin plugin)
		{
			WindowOptions windowOptions = new WindowOptions
			{
				ShowMinimizeButton = false,
				ShowMaximizeButton = true,
				ShowCloseButton = true,
				CanBeResizable = true,
				Height = 740,
				MaxWidth = 1500,
				WidthPercent = 80,
				WindowPersistenceKey = "GameActivity.AllGames"
			};

			var viewExtension = new GameActivityView((GameActivity)plugin);
			Window windowExtension = PlayniteUiHelper.CreateExtensionWindow(
				ResourceProvider.GetString("LOCGamesActivitiesTitle"),
				viewExtension,
				windowOptions);
			windowExtension.ShowDialog();
		}

		/// <summary>
		/// Opens the live per-provider hardware metrics chart window.
		/// </summary>
		public void ShowProviderPerformanceCharts(GameActivity plugin)
		{
			if (plugin == null)
			{
				return;
			}

			WindowOptions windowOptions = new WindowOptions
			{
				ShowMinimizeButton = false,
				ShowMaximizeButton = true,
				ShowCloseButton = true,
				CanBeResizable = true,
				WidthPercent = 88,
				MinWidth = 720,
				Height = 760,
				WindowPersistenceKey = "GameActivity.ProviderPerfCharts"
			};

			var viewExtension = new ProviderPerformanceChartsView(plugin.GameActivityMonitoring);
			Window windowExtension = PlayniteUiHelper.CreateExtensionWindow(
				ResourceProvider.GetString("LOCGameActivityProviderPerfChartsTitle"),
				viewExtension,
				windowOptions);
			windowExtension.Show();
		}

		/// <summary>
		/// Opens the session comparison and selective restore window for one ZIP archive.
		/// </summary>
		/// <param name="archivePath">Absolute path of the GameActivity backup archive.</param>
		public void ShowSessionRestoreView(string archivePath)
		{
			GameActivitySessionRestoreViewModel viewModel = GameActivitySessionRestoreViewModel.FromZip(archivePath);
			if (viewModel == null)
			{
				Logger.Warn($"[GameActivityWindows][SessionRestore] skipped file={archivePath}");
				API.Instance.Dialogs.ShowErrorMessage(
					ResourceProvider.GetString("LOCGameActivitySessionRestoreOpenFailed"),
					PluginName);
				return;
			}

			OpenSessionRestoreWindow(viewModel, archivePath);
		}

		/// <summary>
		/// Opens the session comparison window from Playnite logs or a selected log file.
		/// </summary>
		/// <param name="logPath">Optional absolute log path. When null, configuration logs are parsed.</param>
		public void ShowSessionRestoreFromLogs(string logPath = null)
		{
			string sourceFile = string.IsNullOrWhiteSpace(logPath) ? "playnite-logs" : System.IO.Path.GetFileName(logPath);
			GameActivitySessionRestoreViewModel viewModel = GameActivitySessionRestoreViewModel.FromLogs(logPath);
			if (viewModel == null)
			{
				Logger.Warn($"[GameActivityWindows][SessionRestore] skipped source=logs file={sourceFile}");
				API.Instance.Dialogs.ShowErrorMessage(
					ResourceProvider.GetString("LOCGameActivitySessionRestoreLogsOpenFailed"),
					PluginName);
				return;
			}

			OpenSessionRestoreWindow(viewModel, sourceFile);
		}

		/// <summary>
		/// Lets the user pick a log file, then opens the comparison window.
		/// </summary>
		public void ShowSessionRestoreFromLogFile()
		{
			string filter = $"{ResourceProvider.GetString("LOCGameActivityLogFilesFilter")}|*.log|{ResourceProvider.GetString("LOCGameActivityAllFilesFilter")}|*.*";
			string selectedPath = API.Instance.Dialogs.SelectFile(filter);
			if (string.IsNullOrEmpty(selectedPath))
			{
				Common.LogDebug("[GameActivityWindows][SessionRestore] log-picker cancelled");
				return;
			}

			ShowSessionRestoreFromLogs(selectedPath);
		}

		private void OpenSessionRestoreWindow(GameActivitySessionRestoreViewModel viewModel, string sourceLabel)
		{
			WindowOptions windowOptions = new WindowOptions
			{
				ShowMinimizeButton = false,
				ShowMaximizeButton = true,
				ShowCloseButton = true,
				CanBeResizable = true,
				WidthPercent = 70,
				MaxWidth = 1400,
				Height = 620,
				WindowPersistenceKey = "GameActivity.SessionRestore"
			};

			try
			{
				GameActivitySessionRestoreView viewExtension = new GameActivitySessionRestoreView(viewModel);
				Window windowExtension = PlayniteUiHelper.CreateExtensionWindow(
					ResourceProvider.GetString("LOCGameActivitySessionRestoreTitle"),
					viewExtension,
					windowOptions);
				Common.LogDebug($"[GameActivityWindows][SessionRestore] open source={sourceLabel}");
				_ = windowExtension.ShowDialog();
			}
			catch (Exception ex)
			{
				Common.LogError(ex, false, true, PluginName);
			}
		}

		public override void ShowPluginDataMismatch()
        {
			WindowOptions windowOptions = new WindowOptions
			{
				ShowMinimizeButton = false,
				ShowMaximizeButton = true,
				ShowCloseButton = true,
				CanBeResizable = true,
				WidthPercent = 70,
				MaxWidth = 1500,
				Height = 500,
				WindowPersistenceKey = "GameActivity.DataMismatch"
			};

			GamesDataMismatch viewExtension = new GamesDataMismatch();
			Window windowExtension = PlayniteUiHelper.CreateExtensionWindow(
				ResourceProvider.GetString("LOCGaGamesDataMismatch"),
				viewExtension,
				windowOptions);
			windowExtension.ShowDialog();
		}
	}
}
