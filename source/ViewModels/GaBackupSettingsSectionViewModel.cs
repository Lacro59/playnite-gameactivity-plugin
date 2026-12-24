using CommonPlayniteShared.Common;
using CommonPluginsShared;
using CommonPluginsShared.Models;
using GameActivity.Models;
using GameActivity.Services;
using Playnite.SDK;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;

namespace GameActivity.ViewModels
{
	/// <summary>
	/// Display option for the automatic backup cadence combo box.
	/// </summary>
	public class SessionBackupFrequencyOption
	{
		/// <summary>Cadence value persisted in settings.</summary>
		public SessionBackupFrequency Value { get; set; }

		/// <summary>Localized label shown in the combo box.</summary>
		public string Label { get; set; }
	}

	/// <summary>
	/// One archive row built from <see cref="SessionBackupInfo"/> for the settings list.
	/// </summary>
	public class SessionBackupListItem
	{
		/// <summary>Underlying archive descriptor.</summary>
		public SessionBackupInfo Info { get; set; }

		/// <summary>UTC creation timestamp from the manifest.</summary>
		public DateTime CreatedAtUtc { get; set; }

		/// <summary>Localized archive kind.</summary>
		public string KindLabel { get; set; }

		/// <summary>Number of games stored in the archive.</summary>
		public int GameCount { get; set; }

		/// <summary>Total sessions stored in the archive.</summary>
		public int SessionCount { get; set; }

		/// <summary>ZIP file name.</summary>
		public string FileName { get; set; }

		/// <summary>Archive size on disk, in bytes.</summary>
		public long FileSizeBytes { get; set; }

		/// <summary>Human-readable archive size.</summary>
		public string FileSizeDisplay { get; set; }
	}

	/// <summary>
	/// ViewModel for the Settings Backup tab: persisted backup options and archive list.
	/// Settings bindings follow the live editing instance; the archive list and path stay on the last saved folder until Save.
	/// </summary>
	public class GaBackupSettingsSectionViewModel : System.Collections.Generic.ObservableObject
	{
		private static readonly ILogger Logger = LogManager.GetLogger();
		private static GameActivityDatabase PluginDatabase => GameActivity.PluginDatabase;

		private readonly GameActivitySettingsViewModel _settingsViewModel;
		private ObservableCollection<SessionBackupListItem> _backups;
		private SessionBackupListItem _selectedBackup;

		/// <summary>Editing settings instance owned by the plugin settings view-model.</summary>
		public GameActivitySettings Settings => _settingsViewModel?.Settings;

		/// <summary>Localized cadence choices.</summary>
		public ObservableCollection<SessionBackupFrequencyOption> Frequencies { get; }

		/// <summary>Retention bound for <c>NumericBox.LongValue</c>.</summary>
		public long AutoBackupMaxCount
		{
			get => Settings == null ? 5 : Settings.AutoBackupMaxCount;
			set
			{
				if (Settings == null)
				{
					return;
				}

				Settings.AutoBackupMaxCount = value < 1 ? 1 : (int)value;
				OnPropertyChanged(nameof(AutoBackupMaxCount));
			}
		}

		/// <summary>Resolved backup folder shown in the settings UI, from the last saved settings until Save.</summary>
		public string ResolvedBackupDirectory
		{
			get
			{
				try
				{
					return SessionBackupService.ResolveBackupDirectory();
				}
				catch (Exception ex)
				{
					Common.LogError(ex, false, false, PluginDatabase?.PluginName);
					return string.Empty;
				}
			}
		}

		/// <summary>Last successful automatic or manual archive, or null when none exists.</summary>
		public DateTime? LastBackupLocal
		{
			get
			{
				DateTime lastUtc = Settings?.AutoBackupLastDateUtc ?? DateTime.MinValue;
				if (lastUtc == DateTime.MinValue)
				{
					return null;
				}

				return lastUtc.ToLocalTime();
			}
		}

		/// <summary>Archives listed from manifests, newest first.</summary>
		public ObservableCollection<SessionBackupListItem> Backups
		{
			get => _backups;
			private set
			{
				SetValue(ref _backups, value);
				OnPropertyChanged(nameof(HasBackups));
				OnPropertyChanged(nameof(EmptyStateVisibility));
				NotifyCommandsCanExecute();
			}
		}

		/// <summary>Currently selected archive row.</summary>
		public SessionBackupListItem SelectedBackup
		{
			get => _selectedBackup;
			set
			{
				SetValue(ref _selectedBackup, value);
				NotifyCommandsCanExecute();
			}
		}

		/// <summary>True when at least one archive is listed.</summary>
		public bool HasBackups => _backups != null && _backups.Count > 0;

		/// <summary>Empty-state overlay visibility.</summary>
		public Visibility EmptyStateVisibility => HasBackups ? Visibility.Collapsed : Visibility.Visible;

		/// <summary>Reloads the archive list from disk.</summary>
		public RelayCommand RefreshCommand { get; }

		/// <summary>Creates a manual archive immediately.</summary>
		public RelayCommand BackupNowCommand { get; }

		/// <summary>Opens the compare/restore window for the selected archive.</summary>
		public RelayCommand CompareCommand { get; }

		/// <summary>Opens the compare/restore window from the Playnite configuration logs.</summary>
		public RelayCommand CompareLogsCommand { get; }

		/// <summary>Lets the user pick a log file and opens the compare/restore window.</summary>
		public RelayCommand CompareLogFileCommand { get; }

		/// <summary>Deletes the selected archive after confirmation.</summary>
		public RelayCommand DeleteCommand { get; }

		/// <summary>Opens the backup folder in Explorer.</summary>
		public RelayCommand OpenFolderCommand { get; }

		/// <summary>Lets the user pick a custom backup folder.</summary>
		public RelayCommand BrowseFolderCommand { get; }

		/// <summary>Clears the custom folder so the default Backups path is used.</summary>
		public RelayCommand ResetFolderCommand { get; }

		/// <summary>
		/// Initializes a new instance of the <see cref="GaBackupSettingsSectionViewModel"/> class.
		/// </summary>
		/// <param name="settingsViewModel">Plugin settings view-model that owns the editing clone.</param>
		public GaBackupSettingsSectionViewModel(GameActivitySettingsViewModel settingsViewModel)
		{
			_settingsViewModel = settingsViewModel ?? throw new ArgumentNullException(nameof(settingsViewModel));
			_settingsViewModel.PropertyChanged += SettingsViewModel_PropertyChanged;

			Frequencies = new ObservableCollection<SessionBackupFrequencyOption>
			{
				CreateFrequency(SessionBackupFrequency.Manual, "LOCGameActivityBackupFrequencyManual"),
				CreateFrequency(SessionBackupFrequency.EveryStartup, "LOCGameActivityBackupFrequencyEveryStartup"),
				CreateFrequency(SessionBackupFrequency.OnceADay, "LOCGameActivityBackupFrequencyOnceADay"),
				CreateFrequency(SessionBackupFrequency.OnceAWeek, "LOCGameActivityBackupFrequencyOnceAWeek"),
				CreateFrequency(SessionBackupFrequency.OnceAMonth, "LOCGameActivityBackupFrequencyOnceAMonth")
			};

			RefreshCommand = new RelayCommand(RefreshBackups);
			BackupNowCommand = new RelayCommand(ExecuteBackupNow);
			CompareCommand = new RelayCommand(ExecuteCompare, () => SelectedBackup != null);
			CompareLogsCommand = new RelayCommand(ExecuteCompareLogs);
			CompareLogFileCommand = new RelayCommand(ExecuteCompareLogFile);
			DeleteCommand = new RelayCommand(ExecuteDelete, () => SelectedBackup != null);
			OpenFolderCommand = new RelayCommand(ExecuteOpenFolder);
			BrowseFolderCommand = new RelayCommand(ExecuteBrowseFolder);
			ResetFolderCommand = new RelayCommand(ExecuteResetFolder);

			RefreshBackups();
		}

		/// <summary>Reloads archives and derived labels from disk and settings.</summary>
		public void RefreshBackups()
		{
			try
			{
				string selectedPath = SelectedBackup?.Info?.FilePath;
				Backups = new ObservableCollection<SessionBackupListItem>(
					SessionBackupService.ListBackups().Select(CreateListItem));
				if (!string.IsNullOrEmpty(selectedPath))
				{
					SelectedBackup = Backups.FirstOrDefault(x =>
						string.Equals(x.Info?.FilePath, selectedPath, StringComparison.OrdinalIgnoreCase));
				}

				OnPropertyChanged(nameof(ResolvedBackupDirectory));
				OnPropertyChanged(nameof(LastBackupLocal));
				OnPropertyChanged(nameof(AutoBackupMaxCount));
				OnPropertyChanged(nameof(Settings));
				Common.LogDebug($"[SessionBackup][settings] listed count={Backups.Count}");
			}
			catch (Exception ex)
			{
				Common.LogError(ex, false, true, PluginDatabase?.PluginName);
				Backups = new ObservableCollection<SessionBackupListItem>();
			}
		}

		private void SettingsViewModel_PropertyChanged(object sender, PropertyChangedEventArgs e)
		{
			if (e.PropertyName == nameof(GameActivitySettingsViewModel.Settings) || string.IsNullOrEmpty(e.PropertyName))
			{
				OnPropertyChanged(nameof(Settings));
				OnPropertyChanged(nameof(AutoBackupMaxCount));
				OnPropertyChanged(nameof(LastBackupLocal));
				OnPropertyChanged(nameof(ResolvedBackupDirectory));
			}
		}

		private void ExecuteBackupNow()
		{
			try
			{
				string archivePath = null;
				GlobalProgressOptions options = new GlobalProgressOptions(ResourceProvider.GetString("LOCGameActivityBackupNowProgress"))
				{
					Cancelable = false,
					IsIndeterminate = true
				};

				API.Instance.Dialogs.ActivateGlobalProgress((progress) =>
				{
					archivePath = SessionBackupService.CreateBackup(SessionBackupKind.Manual);
				}, options);

				if (string.IsNullOrEmpty(archivePath))
				{
					Logger.Warn("[SessionBackup][manual] failed");
					API.Instance.Dialogs.ShowErrorMessage(
						ResourceProvider.GetString("LOCGameActivityBackupCreateFailed"),
						PluginDatabase.PluginName);
					return;
				}

				Logger.Info($"[SessionBackup][manual] created file={Path.GetFileName(archivePath)}");
				RefreshBackups();
			}
			catch (Exception ex)
			{
				Common.LogError(ex, false, true, PluginDatabase.PluginName);
			}
		}

		private void ExecuteCompare()
		{
			if (SelectedBackup?.Info == null || string.IsNullOrEmpty(SelectedBackup.Info.FilePath))
			{
				return;
			}

			try
			{
				GameActivityWindows windows = PluginDatabase.PluginWindows as GameActivityWindows;
				windows?.ShowSessionRestoreView(SelectedBackup.Info.FilePath);
				RefreshBackups();
			}
			catch (Exception ex)
			{
				Common.LogError(ex, false, true, PluginDatabase.PluginName);
			}
		}

		private void ExecuteCompareLogs()
		{
			try
			{
				GameActivityWindows windows = PluginDatabase.PluginWindows as GameActivityWindows;
				windows?.ShowSessionRestoreFromLogs();
				RefreshBackups();
			}
			catch (Exception ex)
			{
				Common.LogError(ex, false, true, PluginDatabase.PluginName);
			}
		}

		private void ExecuteCompareLogFile()
		{
			try
			{
				GameActivityWindows windows = PluginDatabase.PluginWindows as GameActivityWindows;
				windows?.ShowSessionRestoreFromLogFile();
				RefreshBackups();
			}
			catch (Exception ex)
			{
				Common.LogError(ex, false, true, PluginDatabase.PluginName);
			}
		}

		private void ExecuteDelete()
		{
			if (SelectedBackup?.Info == null)
			{
				return;
			}

			try
			{
				MessageBoxResult confirm = API.Instance.Dialogs.ShowMessage(
					string.Format(
						CultureInfo.CurrentCulture,
						ResourceProvider.GetString("LOCGameActivityBackupDeleteConfirm"),
						SelectedBackup.FileName),
					ResourceProvider.GetString("LOCGameActivityBackupDeleteConfirmTitle"),
					MessageBoxButton.YesNo,
					MessageBoxImage.Warning);

				if (confirm != MessageBoxResult.Yes)
				{
					Common.LogDebug($"[SessionBackup][delete] cancelled file={SelectedBackup.FileName}");
					return;
				}

				if (!SessionBackupService.DeleteBackup(SelectedBackup.Info.FilePath))
				{
					API.Instance.Dialogs.ShowErrorMessage(
						ResourceProvider.GetString("LOCGameActivityBackupDeleteFailed"),
						PluginDatabase.PluginName);
					return;
				}

				RefreshBackups();
			}
			catch (Exception ex)
			{
				Common.LogError(ex, false, true, PluginDatabase.PluginName);
			}
		}

		private void ExecuteOpenFolder()
		{
			try
			{
				string directory = SessionBackupService.ResolveBackupDirectory();
				FileSystem.CreateDirectory(directory);
				Common.LogDebug($"[SessionBackup][open-folder] path={directory}");
				ProcessStarter.StartProcess(directory);
			}
			catch (Exception ex)
			{
				Common.LogError(ex, false, true, PluginDatabase.PluginName);
			}
		}

		private void ExecuteBrowseFolder()
		{
			if (Settings == null)
			{
				return;
			}

			try
			{
				string selected = API.Instance.Dialogs.SelectFolder(ResolvedBackupDirectory);
				if (string.IsNullOrEmpty(selected))
				{
					return;
				}

				Settings.AutoBackupDirectory = selected;
				Common.LogDebug($"[SessionBackup][settings] directory={selected}");
				OnPropertyChanged(nameof(ResolvedBackupDirectory));
				RefreshBackups();
			}
			catch (Exception ex)
			{
				Common.LogError(ex, false, true, PluginDatabase.PluginName);
			}
		}

		private void ExecuteResetFolder()
		{
			if (Settings == null)
			{
				return;
			}

			Settings.AutoBackupDirectory = string.Empty;
			Common.LogDebug("[SessionBackup][settings] directory=default");
			OnPropertyChanged(nameof(ResolvedBackupDirectory));
			RefreshBackups();
		}

		private void NotifyCommandsCanExecute()
		{
			CompareCommand?.CanExecute();
			DeleteCommand?.CanExecute();
		}

		private static SessionBackupFrequencyOption CreateFrequency(SessionBackupFrequency value, string locKey)
		{
			return new SessionBackupFrequencyOption
			{
				Value = value,
				Label = ResourceProvider.GetString(locKey)
			};
		}

		private static SessionBackupListItem CreateListItem(SessionBackupInfo info)
		{
			SessionBackupManifest manifest = info?.Manifest;
			long sizeBytes = 0;
			try
			{
				if (!string.IsNullOrEmpty(info?.FilePath) && File.Exists(info.FilePath))
				{
					sizeBytes = new FileInfo(info.FilePath).Length;
				}
			}
			catch (Exception ex)
			{
				Common.LogDebug($"[SessionBackup][settings] size-unavailable file={info?.FileName} reason={ex.GetType().Name}");
			}

			return new SessionBackupListItem
			{
				Info = info,
				CreatedAtUtc = manifest?.CreatedAtUtc ?? DateTime.MinValue,
				KindLabel = LocalizeKind(manifest?.Kind ?? SessionBackupKind.Startup),
				GameCount = manifest?.GameCount ?? 0,
				SessionCount = manifest?.SessionCount ?? 0,
				FileName = info?.FileName,
				FileSizeBytes = sizeBytes,
				FileSizeDisplay = DatabaseBackupInfo.FormatFileSize(sizeBytes)
			};
		}

		private static string LocalizeKind(SessionBackupKind kind)
		{
			switch (kind)
			{
				case SessionBackupKind.Manual:
					return ResourceProvider.GetString("LOCGameActivityBackupKindManual");
				case SessionBackupKind.PreRestore:
					return ResourceProvider.GetString("LOCGameActivityBackupKindPreRestore");
				default:
					return ResourceProvider.GetString("LOCGameActivityBackupKindStartup");
			}
		}
	}
}
