using CommonPlayniteShared.Common;
using CommonPluginsShared;
using CommonPluginsShared.Controls;
using CommonPluginsShared.PlayniteExtended;
using GameActivity.Controls;
using GameActivity.Views;
using GameActivity.Models;
using GameActivity.Services;
using Playnite.SDK;
using Playnite.SDK.Data;
using Playnite.SDK.Events;
using Playnite.SDK.Models;
using Playnite.SDK.Plugins;
using QuickSearch.SearchItems;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace GameActivity
{
    public class GameActivity : PluginExtended<GameActivitySettingsViewModel, GameActivityDatabase>
    {
        public override Guid Id { get; } = Guid.Parse("afbb1a0d-04a1-4d0c-9afa-c6e42ca855b4");

		/// <summary>Running plugin instance, used to load persisted settings without saving an editing clone.</summary>
		internal static GameActivity PluginInstance { get; private set; }

        internal TopPanelItem TopPanelItem { get; set; }
        internal SidebarItem SidebarItem { get; set; }
        internal SidebarItemControl SidebarItemControl { get; set; }
        internal GameActivityView SidebarView { get; set; }

		// Hardware monitoring system
		internal GameActivityMonitoring GameActivityMonitoring { get; set; }

		public GameActivity(IPlayniteAPI api) : base(api, "GameActivity")
        {
			PluginInstance = this;

            // Custom theme button
            EventManager.RegisterClassHandler(typeof(Button), Button.ClickEvent, new RoutedEventHandler(OnCustomThemeButtonClick));

            // Custom elements integration
            AddCustomElementSupport(new AddCustomElementSupportArgs
            {
                ElementList = new List<string> { "PluginButton", "PluginChartTime", "PluginChartLog" },
                SourceName = "GameActivity"
            });

            // Settings integration
            AddSettingsSupport(new AddSettingsSupportArgs
            {
                SourceName = "GameActivity",
                SettingsRoot = $"{nameof(PluginSettingsViewModel)}.{nameof(PluginSettingsViewModel.Settings)}"
            });

            // Initialize top & side bar
            if (API.Instance.ApplicationInfo.Mode == ApplicationMode.Desktop)
            {
                TopPanelItem = new GameActivityTopPanelItem(this);
                SidebarItem = new GameActivityViewSidebar(this);
            }

			// Create the activity monitoring system
			GameActivityMonitoring = new GameActivityMonitoring(this);

			// Menus
			_menus = new GameActivityMenus(PluginSettingsViewModel.Settings, PluginDatabase);
            ((GameActivityMenus)_menus).AddData(this, GameActivityMonitoring);
		}


        #region Custom event

        public void OnCustomThemeButtonClick(object sender, RoutedEventArgs e)
        {
            try
            {
                string ButtonName = ((Button)sender).Name;
                if (ButtonName == "PART_CustomGameActivityButton")
                {
                    Common.LogDebug($"OnCustomThemeButtonClick()");
                    PluginDatabase.PluginWindows.ShowPluginGameDataWindow(this, PluginDatabase.GameContext);
                }
            }
            catch (Exception ex)
            {
                Common.LogError(ex, false, true, PluginDatabase.PluginName);
            }
        }

        #endregion

        #region Theme integration

        // Button on top panel
        public override IEnumerable<TopPanelItem> GetTopPanelItems()
        {
            yield return TopPanelItem;
        }

        // List custom controls
        public override Control GetGameViewControl(GetGameViewControlArgs args)
        {
            if (args.Name == "PluginButton")
            {
                return new PluginButton(this);
            }

            if (args.Name == "PluginChartTime")
            {
                return new PluginChartTime { DisableAnimations = true, LabelsRotation = true, Truncate = PluginDatabase.PluginSettings.ChartTimeTruncate };
            }

            if (args.Name == "PluginChartLog")
            {
                return new PluginChartLog { DisableAnimations = true, LabelsRotation = true };
            }

            return null;
        }

        public override IEnumerable<SidebarItem> GetSidebarItems()
        {
            List<SidebarItem> items = new List<SidebarItem> { SidebarItem };
            return items;
        }

		#endregion

		#region Menus

		/// <inheritdoc />
		public override IEnumerable<GameMenuItem> GetGameMenuItems(GetGameMenuItemsArgs args)
			=> _menus.GetGameMenuItems(args);

		/// <inheritdoc />
		public override IEnumerable<MainMenuItem> GetMainMenuItems(GetMainMenuItemsArgs args)
			=> _menus.GetMainMenuItems(args);

		#endregion


		#region Game event

		public override void OnGameSelected(OnGameSelectedEventArgs args)
        {
            try
            {
                if (args.NewValue?.Count == 1 && PluginDatabase.IsLoaded)
                {
                    PluginDatabase.GameContext = args.NewValue[0];
                    PluginDatabase.SetThemesResources(PluginDatabase.GameContext);
                }
                else
                {
                    _ = Task.Run(() =>
                    {
                        SpinWait.SpinUntil(() => PluginDatabase.IsLoaded, -1);
                        Application.Current.Dispatcher.BeginInvoke((Action)delegate
                        {
                            if (args.NewValue?.Count == 1)
                            {
                                PluginDatabase.GameContext = args.NewValue[0];
                                PluginDatabase.SetThemesResources(PluginDatabase.GameContext);
                            }
                        });
                    });
                }
            }
            catch (Exception ex)
            {
                Common.LogError(ex, false, true, PluginDatabase.PluginName);
            }
        }

        // Add code to be executed when game is finished installing.
        public override void OnGameInstalled(OnGameInstalledEventArgs args)
        {

        }

        // Add code to be executed when game is uninstalled.
        public override void OnGameUninstalled(OnGameUninstalledEventArgs args)
        {

        }

        // Add code to be executed when game is preparing to be started.
        public override void OnGameStarting(OnGameStartingEventArgs args)
        {

        }

        // Add code to be executed when game is started running.
        public override void OnGameStarted(OnGameStartedEventArgs args)
        {
			try
            {
                if (args?.Game == null)
                {
                    Logger.Warn("OnGameStarted called with null arguments or game reference.");
                    return;
                }

                if (PluginDatabase.IsGameExcludedFromTracking(args.Game))
                {
                    Logger.Info($"OnGameStarted skipped - excluded from tracking - {args.Game.Name} - {args.Game.Id}");
                    return;
                }

                string sessionCorrelationId = $"{args.Game.Id:N}-{DateTime.UtcNow.Ticks}";
                Logger.Info($"OnGameStarted - {args.Game?.Name} - {args.Game?.Id} - Session:{sessionCorrelationId}");

                int? startedProcessId = args.StartedProcessId > 0 ? args.StartedProcessId : (int?)null;
                Common.LogDebug(
                    $"OnGameStarted StartedProcessId:{(startedProcessId.HasValue ? startedProcessId.Value.ToString() : "none")} - Session:{sessionCorrelationId}");

                RunningActivity runningActivity = new RunningActivity
                {
                    Id = args.Game.Id,
                    PlaytimeOnStarted = args.Game.Playtime,
                    SessionCorrelationId = sessionCorrelationId,
                    StartedProcessId = startedProcessId
                };
                GameActivityMonitoring.AddRunningActivity(runningActivity);

                DateTime DateSession = DateTime.Now.ToUniversalTime();

                runningActivity.GameActivitiesLog = PluginDatabase.Get(args.Game);
                runningActivity.GameActivitiesLog.Items.Add(new Activity
                {
                    IdConfiguration = PluginDatabase?.SystemConfigurationManager?.GetConfigurationIndex() ?? -1,
                    GameActionName = args.SourceAction?.Name ?? ResourceProvider.GetString("LOCGameActivityDefaultAction"),
                    DateSession = DateSession,
                    SourceID = args.Game.SourceId == null ? default : args.Game.SourceId,
                    PlatformIDs = args.Game.PlatformIds ?? new List<Guid>(),
                    Details = new List<ActivityDetailsData>()
                });

                runningActivity.ActivityBackup = new ActivityBackup
                {
                    Id = runningActivity.GameActivitiesLog.Id,
                    Name = runningActivity.GameActivitiesLog.Name,
                    ElapsedSeconds = 0,
                    GameActionName = args.SourceAction?.Name ?? ResourceProvider.GetString("LOCGameActivityDefaultAction"),
                    IdConfiguration = PluginDatabase?.SystemConfigurationManager?.GetConfigurationIndex() ?? -1,
                    DateSession = DateSession,
                    SourceID = args.Game.SourceId == null ? default : args.Game.SourceId,
                    PlatformIDs = args.Game.PlatformIds ?? new List<Guid>(),
                    ItemsDetailsDatas = new List<ActivityDetailsData>()
                };

                // Start timers only after ActivityBackup and session log are ready.
                GameActivityMonitoring.DataBackup_start(args.Game.Id);

                if (PluginDatabase.PluginSettings.EnableLogging)
                {
                    GameActivityMonitoring.DataLogging_start(args.Game.Id);
                }

                if (PluginDatabase.PluginSettings.EnableAlarm)
                {
                    GameActivityMonitoring.DataAlarm_start(args.Game.Id);
                }
            }
            catch (Exception ex)
            {
                Common.LogError(ex, false, true, PluginDatabase.PluginName);

				GameActivityMonitoring.DataBackup_stop(args.Game.Id);
                if (PluginDatabase.PluginSettings.EnableLogging)
                {
					GameActivityMonitoring.DataLogging_stop(args.Game.Id);
                }

                GameActivityMonitoring.DataAlarm_stop(args.Game.Id);
            }
        }

        // Add code to be executed when game is preparing to be started.
        public override void OnGameStopped(OnGameStoppedEventArgs args)
        {
            if (args == null || args.Game == null)
            {
                Logger.Warn("OnGameStopped called with null arguments or game reference.");
                return;
            }

            Game game = args.Game;

            _ = Task.Run(() =>
            {
                try
                {
                    RunningActivity runningActivity = GameActivityMonitoring.GetRunningActivity(game.Id);
                    string sessionCorrelationId = runningActivity?.SessionCorrelationId ?? "unknown";
                    Logger.Info($"OnGameStopped received - {game.Name} - {game.Id} - Session:{sessionCorrelationId} - ElapsedSeconds:{args.ElapsedSeconds}");

                    if (runningActivity == null)
                    {
                        Logger.Warn($"OnGameStopped: no running activity found for {game.Name} - {game.Id} - Session:{sessionCorrelationId}");
                    }

                    // Stop timers on this session instance only (overlapping start must not kill the new session).
                    GameActivityMonitoring.DataBackup_stop(runningActivity);
                    GameActivityMonitoring.DataAlarm_stop(runningActivity);

                    // Stop timer if log is enable.
                    if (PluginDatabase.PluginSettings.EnableLogging)
                    {
                        GameActivityMonitoring.DataLogging_stop(game.Id);
                    }

                    if (runningActivity == null)
                    {
                        Logger.Info($"OnGameStopped: leaving SaveSession backup for CheckBackup - {game.Name} - {game.Id}");
                        return;
                    }

                    ulong elapsedSeconds = args.ElapsedSeconds;
                    if (elapsedSeconds == 0)
                    {
                        Thread.Sleep(5000);
                        // Temporary workaround for PlayState paused time until Playnite allows to share data among extensions
                        ulong fallbackElapsedSeconds = PluginDatabase.PluginSettings.SubstPlayStateTime && ExistsPlayStateInfoFile()
                            ? game.Playtime - runningActivity.PlaytimeOnStarted - GetPlayStatePausedTimeInfo(game)
                            : game.Playtime - runningActivity.PlaytimeOnStarted;

                        DateTime sessionStartUtc = runningActivity.ActivityBackup?.DateSession
                            ?? runningActivity.GameActivitiesLog.GetLastSessionActivity(false).DateSession;
                        ulong wallClockElapsedSeconds = 0;
                        if (sessionStartUtc > DateTime.MinValue)
                        {
                            long elapsedFromDateSession = (long)(DateTime.UtcNow - sessionStartUtc).TotalSeconds;
                            wallClockElapsedSeconds = elapsedFromDateSession > 0
                                ? (ulong)elapsedFromDateSession
                                : 0;
                        }

                        if (IsFallbackElapsedSuspicious(fallbackElapsedSeconds, wallClockElapsedSeconds))
                        {
                            elapsedSeconds = wallClockElapsedSeconds;
                            Logger.Warn(
                                $"Suspicious playtime fallback detected for {game.Name}. " +
                                $"Fallback={fallbackElapsedSeconds}s, WallClock={wallClockElapsedSeconds}s. " +
                                "Using wall-clock elapsed seconds.");
                        }
                        else
                        {
                            elapsedSeconds = fallbackElapsedSeconds;
                        }

                        PlayniteApi.Notifications.Add(new NotificationMessage(
                            $"{PluginDatabase.PluginName}- noElapsedSeconds",
                            PluginDatabase.PluginName + Environment.NewLine + string.Format(ResourceProvider.GetString("LOCGameActivityNoPlaytime"), game.Name, elapsedSeconds),
                            NotificationType.Info
                        ));
                    }
                    else if (PluginDatabase.PluginSettings.SubstPlayStateTime && ExistsPlayStateInfoFile()) // Temporary workaround for PlayState paused time until Playnite allows to share data among extensions
                    {
                        Thread.Sleep(10000); // Necessary since PlayState is executed after GameActivity.
                        elapsedSeconds -= GetPlayStatePausedTimeInfo(game);
                    }

                    // Infos
                    runningActivity.GameActivitiesLog.GetLastSessionActivity(false).ElapsedSeconds = elapsedSeconds;
                    Common.LogDebug(Serialization.ToJson(runningActivity.GameActivitiesLog));
                    PluginDatabase.Update(runningActivity.GameActivitiesLog);

                    if (PluginDatabase.GameContext != null && game.Id == PluginDatabase.GameContext.Id)
                    {
                        PluginDatabase.SetThemesResources(PluginDatabase.GameContext);
                    }

                    // Delete backup only after a successful persist so a crash mid-stop
                    // still leaves SaveSession_*.json for CheckBackup recovery.
                    string pathFileBackup = Path.Combine(PluginDatabase.Paths.PluginUserDataPath, $"SaveSession_{game.Id}.json");
                    if (File.Exists(pathFileBackup))
                    {
                        FileSystem.DeleteFile(pathFileBackup);
                        Logger.Info($"OnGameStopped: session backup deleted after Update - {game.Name} - {game.Id}");
                    }
                    else
                    {
                        Common.LogDebug($"OnGameStopped: no SaveSession backup to delete - {game.Name} - {game.Id}");
                    }

                    // Delete running data
                    GameActivityMonitoring.RemoveRunningActivity(runningActivity);
                    Logger.Info($"OnGameStopped completed - {game.Name} - {game.Id} - Session:{sessionCorrelationId} - ElapsedSeconds:{elapsedSeconds}");
                }
                catch (Exception ex)
                {
                    Common.LogError(ex, false, true, PluginDatabase.PluginName);
                    Logger.Warn($"OnGameStopped: session backup kept after failure - {game.Name} - {game.Id}");
                }
            });
        }

		#endregion

		#region PlayState

		private bool ExistsPlayStateInfoFile() // Temporary workaround for PlayState paused time until Playnite allows to share data among extensions
        {
            // PlayState will write the Id and pausedTime to PlayState.txt file placed inside ExtensionsData Roaming Playnite folder
            // Check first if this file exists and if not return false to avoid executing unnecessary code.
            string PlayStateFile = Path.Combine(PlayniteApi.Paths.ExtensionsDataPath, "PlayState.txt");
            return File.Exists(PlayStateFile);
        }

        private ulong GetPlayStatePausedTimeInfo(Game game) // Temporary workaround for PlayState paused time until Playnite allows to share data among extensions
        {
            // PlayState will write the Id and pausedTime to PlayState.txt file placed inside ExtensionsData Roaming Playnite folder
            // Check first if this file exists and if not return 0 as pausedTime.
            // This check is redundant with ExistsPlayStateInfoFile, but it's because the PlayState file will be modified after the first check, so added as a fallback to avoid exceptions.
            string PlayStateFile = Path.Combine(PlayniteApi.Paths.ExtensionsDataPath, "PlayState.txt");
            if (!File.Exists(PlayStateFile))
            {
                return 0;
            }

            // The file is a simple txt, first line is GameId and second line the paused time.
            string[] PlayStateInfo = File.ReadAllLines(PlayStateFile);
            string Id = PlayStateInfo[0];
            ulong PausedSeconds = ulong.TryParse(PlayStateInfo[1], out ulong number) ? number : 0;

            // After retrieving the info restart the file in order to avoid reusing the same txt if PlayState crash / gets uninstalled.
            string[] Info = { " ", " " };

            File.WriteAllLines(PlayStateFile, Info);

            // Check that the GameId is the same as the paused game. If so, return the paused time. If not, return 0.
            return game.Id.ToString() == Id ? PausedSeconds : 0;
        }

        private static bool IsFallbackElapsedSuspicious(ulong fallbackElapsedSeconds, ulong wallClockElapsedSeconds)
        {
            if (wallClockElapsedSeconds == 0)
            {
                return false;
            }

            // Keep a small tolerance for delayed events and scheduler jitter.
            ulong wallClockWithTolerance = wallClockElapsedSeconds + 300;
            bool isTooHighComparedToWallClock = fallbackElapsedSeconds > wallClockWithTolerance;
            bool isMoreThanDoubleWallClock = fallbackElapsedSeconds > (wallClockElapsedSeconds * 2);

            return isTooHighComparedToWallClock && isMoreThanDoubleWallClock;
        }

        #endregion

        #region Application event

        // Add code to be executed when Playnite is initialized.
        public override void OnApplicationStarted(OnApplicationStartedEventArgs args)
        {
			// Initialize hardware monitoring system if logging is enabled
			if (PluginDatabase.PluginSettings.EnableLogging)
			{
                GameActivityMonitoring.InitializeMonitoring();
                GameActivityMonitoring.CheckMonitoringReadiness();
			}

            #region QuickSearch support

            try
            {
                string icon = Path.Combine(PluginDatabase.Paths.PluginPath, "Resources", "chart-646.png");
                SubItemsAction gaSubItemsAction = new SubItemsAction() { Action = () => { }, Name = "", CloseAfterExecute = false, SubItemSource = new QuickSearchItemSource() };
                CommandItem gaCommand = new CommandItem(PluginDatabase.PluginName, new List<CommandAction>(), ResourceProvider.GetString("LOCGaQuickSearchDescription"), icon);
                gaCommand.Keys.Add(new CommandItemKey() { Key = "ga", Weight = 1 });
                gaCommand.Actions.Add(gaSubItemsAction);
                _ = QuickSearch.QuickSearchSDK.AddCommand(gaCommand);
            }
            catch { }

            #endregion

            // Check backup
            GameActivityMonitoring.CheckBackup();

            // Automatic session archive (non-blocking)
            SessionBackupService.StartStartupBackup();

		}

        // Add code to be executed when Playnite is shutting down.
        public override void OnApplicationStopped(OnApplicationStoppedEventArgs args)
        {

        }

        #endregion

        // Add code to be executed when library is updated.
        public override void OnLibraryUpdated(OnLibraryUpdatedEventArgs args)
        {

        }

        #region Settings

        public override ISettings GetSettings(bool firstRunSettings)
        {
            return PluginSettingsViewModel;
        }

        public override UserControl GetSettingsView(bool firstRunSettings)
        {
            return new GameActivitySettingsView(PluginSettingsViewModel);
        }

        #endregion
    }
}
