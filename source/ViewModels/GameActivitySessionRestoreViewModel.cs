using CommonPluginsShared;
using GameActivity.Models;
using GameActivity.Services;
using Playnite.SDK;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;

namespace GameActivity.ViewModels
{
	/// <summary>
	/// Selectable comparison row shown in the restore window.
	/// </summary>
	public class SessionRestoreRow : System.Collections.Generic.ObservableObject
	{
		private bool _isSelected;

		/// <summary>Underlying comparison result.</summary>
		public SessionDiffEntry Entry { get; set; }

		/// <summary>True when the user asked to restore this row.</summary>
		public bool IsSelected
		{
			get => _isSelected;
			set
			{
				if (!CanSelect)
				{
					value = false;
				}

				SetValue(ref _isSelected, value);
			}
		}

		/// <summary>True when the Playnite library still contains this game.</summary>
		public bool IsGameInLibrary =>
			Entry != null
			&& API.Instance?.Database?.Games?.Get(Entry.GameId) != null;

		/// <summary>When true, different sessions can be selected to replace the local copy. Disabled for time-only log sources.</summary>
		public bool AllowReplaceDifferent { get; set; } = true;

		/// <summary>True for restorable sessions of a game that is still installed.</summary>
		public bool CanSelect =>
			Entry != null
			&& IsGameInLibrary
			&& (Entry.Status == SessionDiffStatus.Missing
				|| (AllowReplaceDifferent && Entry.Status == SessionDiffStatus.Different));

		/// <summary>Game display name.</summary>
		public string GameName => Entry?.GameName;

		/// <summary>Localized comparison status.</summary>
		public string StatusLabel { get; set; }

		/// <summary>Localized explanation shown as a tooltip on the status cell.</summary>
		public string StatusTooltip { get; set; }

		/// <summary>Session timestamp from the source, or from the live database for local-only rows.</summary>
		public DateTime DateSession
		{
			get
			{
				Activity session = Entry?.SourceSession ?? Entry?.LocalSession;
				return session?.DateSession ?? DateTime.MinValue;
			}
		}

		/// <summary>Source duration in seconds, or 0 when absent.</summary>
		public ulong SourceElapsedSeconds => Entry?.SourceSession?.ElapsedSeconds ?? 0;

		/// <summary>Live duration in seconds, or 0 when absent.</summary>
		public ulong LocalElapsedSeconds => Entry?.LocalSession?.ElapsedSeconds ?? 0;
	}

	/// <summary>
	/// ViewModel for comparing a restore source with the live GameActivity database
	/// and applying a selective, non-destructive merge. Shared by ZIP archives and reconstructed logs.
	/// </summary>
	public class GameActivitySessionRestoreViewModel : System.Collections.Generic.ObservableObject
	{
		private static readonly ILogger Logger = LogManager.GetLogger();
		private static GameActivityDatabase PluginDatabase => GameActivity.PluginDatabase;

		private readonly string _configurationsArchivePath;
		private readonly bool _ignoreDetails;
		private IDictionary<Guid, GameActivities> _sourceGames;
		private readonly List<SessionRestoreRow> _allRows = new List<SessionRestoreRow>();
		private ObservableCollection<SessionRestoreRow> _visibleRows;
		private string _gameSearchText = string.Empty;
		private bool _hideIdentical = true;
		private bool _hideLocalOnly = true;
		private bool _applyToPlaynite;
		private bool _restoreConfigurations;
		private bool _hasConfigurations;

		/// <summary>Human-readable source label (archive file name or logs caption).</summary>
		public string SourceLabel { get; }

		/// <summary>Localized explanation shown at the top of the restore window.</summary>
		public string RestoreHint => ResourceProvider.GetString(
			_ignoreDetails
				? "LOCGameActivitySessionRestoreLogsHint"
				: "LOCGameActivitySessionRestoreHint");

		/// <summary>Rows currently visible after game and status filters.</summary>
		public ObservableCollection<SessionRestoreRow> VisibleRows
		{
			get => _visibleRows;
			private set
			{
				SetValue(ref _visibleRows, value);
				OnPropertyChanged(nameof(HasVisibleRows));
				OnPropertyChanged(nameof(EmptyStateVisibility));
				OnPropertyChanged(nameof(SelectedCount));
				NotifyCommandsCanExecute();
			}
		}

		/// <summary>Case-insensitive substring filter applied to game names.</summary>
		public string GameSearchText
		{
			get => _gameSearchText;
			set
			{
				SetValue(ref _gameSearchText, value ?? string.Empty);
				ApplyFilters();
			}
		}

		/// <summary>When true, identical sessions are omitted from the list.</summary>
		public bool HideIdentical
		{
			get => _hideIdentical;
			set
			{
				SetValue(ref _hideIdentical, value);
				ApplyFilters();
			}
		}

		/// <summary>When true, local-only sessions (absent from the restore source) are omitted from the list.</summary>
		public bool HideLocalOnly
		{
			get => _hideLocalOnly;
			set
			{
				SetValue(ref _hideLocalOnly, value);
				ApplyFilters();
			}
		}

		/// <summary>When true, restore also writes Playnite playtime fields. Default is false.</summary>
		public bool ApplyToPlaynite
		{
			get => _applyToPlaynite;
			set => SetValue(ref _applyToPlaynite, value);
		}

		/// <summary>When true, restore also writes <c>Configurations.json</c> from the source archive.</summary>
		public bool RestoreConfigurations
		{
			get => _restoreConfigurations;
			set
			{
				SetValue(ref _restoreConfigurations, value);
				NotifyCommandsCanExecute();
			}
		}

		/// <summary>True when the source archive contains <c>Configurations.json</c>.</summary>
		public bool HasConfigurations
		{
			get => _hasConfigurations;
			private set
			{
				SetValue(ref _hasConfigurations, value);
				OnPropertyChanged(nameof(ConfigurationsVisibility));
			}
		}

		/// <summary>Visibility of the configurations restore option.</summary>
		public Visibility ConfigurationsVisibility => HasConfigurations ? Visibility.Visible : Visibility.Collapsed;

		/// <summary>True when at least one row is visible.</summary>
		public bool HasVisibleRows => _visibleRows != null && _visibleRows.Count > 0;

		/// <summary>Empty-state overlay visibility.</summary>
		public Visibility EmptyStateVisibility => HasVisibleRows ? Visibility.Collapsed : Visibility.Visible;

		/// <summary>Number of selected restorable rows currently visible after filters.</summary>
		public int SelectedCount => _visibleRows == null
			? 0
			: _visibleRows.Count(x => x.IsSelected && x.CanSelect);

		/// <summary>Selects every missing session in the current filter.</summary>
		public RelayCommand SelectMissingCommand { get; }

		/// <summary>Clears the current selection.</summary>
		public RelayCommand ClearSelectionCommand { get; }

		/// <summary>Applies the selected rows after confirmation.</summary>
		public RelayCommand RestoreCommand { get; }

		/// <summary>
		/// Builds a restore view-model from an already loaded source (ZIP sessions or reconstructed logs).
		/// </summary>
		/// <param name="sourceGames">Source records keyed by Playnite game identifier.</param>
		/// <param name="sourceLabel">Caption shown in the window.</param>
		/// <param name="configurationsArchivePath">Optional ZIP path that may contain <c>Configurations.json</c>.</param>
		/// <param name="hasConfigurations">True when the source archive includes configurations.</param>
		/// <param name="ignoreDetails">When true, comparison ignores hardware details. Used for reconstructed log sessions.</param>
		public GameActivitySessionRestoreViewModel(
			IDictionary<Guid, GameActivities> sourceGames,
			string sourceLabel,
			string configurationsArchivePath,
			bool hasConfigurations,
			bool ignoreDetails = false)
		{
			SourceLabel = sourceLabel ?? string.Empty;
			_configurationsArchivePath = configurationsArchivePath;
			_ignoreDetails = ignoreDetails;
			HasConfigurations = hasConfigurations;
			RestoreConfigurations = hasConfigurations;
			ApplyToPlaynite = false;

			SelectMissingCommand = new RelayCommand(SelectMissing);
			ClearSelectionCommand = new RelayCommand(ClearSelection);
			RestoreCommand = new RelayCommand(ExecuteRestore, () => SelectedCount > 0 || RestoreConfigurations);

			LoadComparison(sourceGames);
		}

		/// <summary>
		/// Creates a restore view-model by reading one ZIP archive.
		/// </summary>
		/// <param name="archivePath">Absolute ZIP path.</param>
		/// <returns>Loaded view-model, or null when the archive cannot be read.</returns>
		public static GameActivitySessionRestoreViewModel FromZip(string archivePath)
		{
			if (string.IsNullOrWhiteSpace(archivePath) || !File.Exists(archivePath))
			{
				Logger.Warn("[SessionRestore][open] skipped reason=archive-missing");
				return null;
			}

			Dictionary<Guid, GameActivities> sourceGames = null;
			bool hasConfigurations = false;
			GlobalProgressOptions options = new GlobalProgressOptions(ResourceProvider.GetString("LOCGameActivitySessionRestoreLoading"))
			{
				Cancelable = false,
				IsIndeterminate = true
			};

			API.Instance.Dialogs.ActivateGlobalProgress((progress) =>
			{
				sourceGames = SessionBackupService.ReadGameActivities(archivePath);
				SessionBackupInfo listed = SessionBackupService.ListBackups()
					.FirstOrDefault(x => string.Equals(x.FilePath, archivePath, StringComparison.OrdinalIgnoreCase));
				hasConfigurations = listed?.Manifest?.HasConfigurations == true;
			}, options);

			if (sourceGames == null)
			{
				Logger.Warn($"[SessionRestore][open] failed file={Path.GetFileName(archivePath)}");
				return null;
			}

			Common.LogDebug($"[SessionRestore][open] file={Path.GetFileName(archivePath)} games={sourceGames.Count} configurations={hasConfigurations}");
			return new GameActivitySessionRestoreViewModel(
				sourceGames,
				Path.GetFileName(archivePath),
				archivePath,
				hasConfigurations);
		}

		/// <summary>
		/// Creates a restore view-model from Playnite logs or a user-selected log file.
		/// </summary>
		/// <param name="logPath">Optional absolute log path. When null, the Playnite configuration logs are parsed.</param>
		/// <returns>Loaded view-model, or null when no log could be read.</returns>
		public static GameActivitySessionRestoreViewModel FromLogs(string logPath = null)
		{
			if (!string.IsNullOrWhiteSpace(logPath) && !File.Exists(logPath))
			{
				Logger.Warn($"[SessionRestore][open] skipped reason=log-missing file={Path.GetFileName(logPath)}");
				return null;
			}

			SessionLogParseResult parseResult = null;
			GlobalProgressOptions options = new GlobalProgressOptions(ResourceProvider.GetString("LOCGameActivitySessionRestoreLoading"))
			{
				Cancelable = false,
				IsIndeterminate = true
			};

			API.Instance.Dialogs.ActivateGlobalProgress((progress) =>
			{
				parseResult = string.IsNullOrWhiteSpace(logPath)
					? SessionLogParserService.ParseDefaultLogs()
					: SessionLogParserService.ParseLogFile(logPath);
			}, options);

			string sourceLabel = string.IsNullOrWhiteSpace(logPath)
				? ResourceProvider.GetString("LOCGameActivitySessionRestoreLogsCaption")
				: Path.GetFileName(logPath);
			if (parseResult == null || parseResult.FilesRead <= 0)
			{
				Logger.Warn($"[SessionRestore][open] failed source=logs file={sourceLabel}");
				return null;
			}

			Dictionary<Guid, GameActivities> sourceGames = parseResult.Games ?? new Dictionary<Guid, GameActivities>();
			Common.LogDebug(
				$"[SessionRestore][open] source=logs file={sourceLabel} files={parseResult.FilesRead} games={sourceGames.Count} sessions={parseResult.SessionsReconstructed}");
			return new GameActivitySessionRestoreViewModel(
				sourceGames,
				sourceLabel,
				null,
				false,
				true);
		}

		private void LoadComparison(IDictionary<Guid, GameActivities> sourceGames)
		{
			_sourceGames = sourceGames ?? new Dictionary<Guid, GameActivities>();
			_allRows.Clear();
			IList<GameSessionDiff> diffs = SessionDiffService.Compare(_sourceGames, _ignoreDetails);
			foreach (GameSessionDiff gameDiff in diffs)
			{
				if (gameDiff?.Sessions == null)
				{
					continue;
				}

				foreach (SessionDiffEntry entry in gameDiff.Sessions)
				{
					bool allowReplaceDifferent = !_ignoreDetails;
					SessionRestoreRow row = new SessionRestoreRow
					{
						Entry = entry,
						StatusLabel = LocalizeStatus(entry),
						StatusTooltip = LocalizeStatusTooltip(entry, allowReplaceDifferent),
						AllowReplaceDifferent = allowReplaceDifferent,
						IsSelected = entry.Status == SessionDiffStatus.Missing
					};
					row.PropertyChanged += Row_PropertyChanged;
					_allRows.Add(row);
				}
			}

			ApplyFilters();
			int missingGames = _allRows.Count(x => x.Entry != null && !x.IsGameInLibrary);
			if (missingGames > 0)
			{
				Common.LogDebug($"[SessionRestore][compare] unrestorableRows={missingGames} reason=game-missing");
			}

			Logger.Info($"[SessionRestore][compare] rows={_allRows.Count} source=\"{SourceLabel}\" ignoreDetails={_ignoreDetails}");
		}

		private void ApplyFilters()
		{
			IEnumerable<SessionRestoreRow> query = _allRows;
			string search = (_gameSearchText ?? string.Empty).Trim();
			if (!string.IsNullOrEmpty(search))
			{
				query = query.Where(x => !string.IsNullOrEmpty(x.GameName)
					&& x.GameName.IndexOf(search, StringComparison.CurrentCultureIgnoreCase) >= 0);
			}

			if (HideIdentical)
			{
				query = query.Where(x => x.Entry.Status != SessionDiffStatus.Identical);
			}

			if (HideLocalOnly)
			{
				query = query.Where(x => x.Entry.Status != SessionDiffStatus.LocalOnly);
			}

			VisibleRows = new ObservableCollection<SessionRestoreRow>(
				query.OrderBy(x => x.GameName).ThenBy(x => x.DateSession));
		}

		private void SelectMissing()
		{
			string search = (_gameSearchText ?? string.Empty).Trim();
			foreach (SessionRestoreRow row in _allRows)
			{
				bool inFilter = string.IsNullOrEmpty(search)
					|| (!string.IsNullOrEmpty(row.GameName)
						&& row.GameName.IndexOf(search, StringComparison.CurrentCultureIgnoreCase) >= 0);
				if (!inFilter)
				{
					continue;
				}

				row.IsSelected = row.Entry.Status == SessionDiffStatus.Missing;
			}

			OnPropertyChanged(nameof(SelectedCount));
			NotifyCommandsCanExecute();
		}

		private void ClearSelection()
		{
			foreach (SessionRestoreRow row in _allRows)
			{
				row.IsSelected = false;
			}

			OnPropertyChanged(nameof(SelectedCount));
			NotifyCommandsCanExecute();
		}

		private void ExecuteRestore()
		{
			List<SessionDiffEntry> selected = (_visibleRows ?? new ObservableCollection<SessionRestoreRow>())
				.Where(x => x.IsSelected && x.CanSelect)
				.Select(x => x.Entry)
				.ToList();

			if (selected.Count == 0 && !RestoreConfigurations)
			{
				Logger.Warn("[SessionRestore][restore] skipped reason=empty-selection");
				return;
			}

			try
			{
				string confirmMessage;
				if (selected.Count == 0 && RestoreConfigurations)
				{
					confirmMessage = string.Format(
						CultureInfo.CurrentCulture,
						ResourceProvider.GetString("LOCGameActivitySessionRestoreConfirmConfigurations"),
						SourceLabel);
				}
				else if (RestoreConfigurations)
				{
					confirmMessage = string.Format(
						CultureInfo.CurrentCulture,
						ResourceProvider.GetString("LOCGameActivitySessionRestoreConfirmCombined"),
						selected.Count,
						SourceLabel);
				}
				else
				{
					confirmMessage = string.Format(
						CultureInfo.CurrentCulture,
						ResourceProvider.GetString("LOCGameActivitySessionRestoreConfirm"),
						selected.Count,
						SourceLabel);
				}

				MessageBoxResult confirm = API.Instance.Dialogs.ShowMessage(
					confirmMessage,
					ResourceProvider.GetString("LOCGameActivitySessionRestoreConfirmTitle"),
					MessageBoxButton.YesNo,
					MessageBoxImage.Warning);

				if (confirm != MessageBoxResult.Yes)
				{
					Common.LogDebug("[SessionRestore][restore] cancelled");
					return;
				}

				SessionRestoreResult result = null;
				GlobalProgressOptions options = new GlobalProgressOptions(ResourceProvider.GetString("LOCGameActivitySessionRestoreProgress"))
				{
					Cancelable = false,
					IsIndeterminate = true
				};

				API.Instance.Dialogs.ActivateGlobalProgress((progress) =>
				{
					result = SessionDiffService.ApplyRestore(
						selected,
						ApplyToPlaynite,
						_configurationsArchivePath,
						RestoreConfigurations,
						_ignoreDetails);
				}, options);

				if (result == null)
				{
					Logger.Error("[SessionRestore][restore] aborted reason=null-result");
					API.Instance.Dialogs.ShowErrorMessage(
						ResourceProvider.GetString("LOCGameActivitySessionRestoreFailed"),
						PluginDatabase.PluginName);
					return;
				}

				string summary = string.Format(
					CultureInfo.CurrentCulture,
					ResourceProvider.GetString(
						result.Success
							? "LOCGameActivitySessionRestoreOk"
							: "LOCGameActivitySessionRestorePartial"),
					result.AddedCount,
					result.ReplacedCount,
					result.SkippedCount,
					result.FailedGameCount,
					Path.GetFileName(result.SnapshotPath ?? string.Empty));

				API.Instance.Dialogs.ShowMessage(summary, PluginDatabase.PluginName);
				Logger.Info(
					$"[SessionRestore][restore] success={result.Success} added={result.AddedCount} replaced={result.ReplacedCount} failedGames={result.FailedGameCount}");

				bool wroteChanges = result.AddedCount > 0
					|| result.ReplacedCount > 0
					|| result.ConfigurationsRestored;
				if (wroteChanges || result.Success)
				{
					if (!string.IsNullOrEmpty(_configurationsArchivePath))
					{
						Dictionary<Guid, GameActivities> refreshed = SessionBackupService.ReadGameActivities(_configurationsArchivePath);
						if (refreshed == null)
						{
							Logger.Warn($"[SessionRestore][restore] comparison-reload-failed file={Path.GetFileName(_configurationsArchivePath)}");
						}
						else
						{
							LoadComparison(refreshed);
						}
					}
					else
					{
						LoadComparison(_sourceGames);
					}
				}
			}
			catch (Exception ex)
			{
				Common.LogError(ex, false, true, PluginDatabase.PluginName);
			}
		}

		private void Row_PropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
		{
			if (e.PropertyName == nameof(SessionRestoreRow.IsSelected))
			{
				OnPropertyChanged(nameof(SelectedCount));
				NotifyCommandsCanExecute();
			}
		}

		private void NotifyCommandsCanExecute()
		{
			RestoreCommand?.CanExecute();
		}

		private static string LocalizeStatus(SessionDiffEntry entry)
		{
			if (entry != null && API.Instance?.Database?.Games?.Get(entry.GameId) == null)
			{
				return ResourceProvider.GetString("LOCGameActivitySessionRestoreGameMissing");
			}

			SessionDiffStatus status = entry?.Status ?? SessionDiffStatus.LocalOnly;
			switch (status)
			{
				case SessionDiffStatus.Missing:
					return ResourceProvider.GetString("LOCGameActivitySessionRestoreStatusMissing");
				case SessionDiffStatus.Different:
					return ResourceProvider.GetString("LOCGameActivitySessionRestoreStatusDifferent");
				case SessionDiffStatus.Identical:
					return ResourceProvider.GetString("LOCGameActivitySessionRestoreStatusIdentical");
				default:
					return ResourceProvider.GetString("LOCGameActivitySessionRestoreStatusLocalOnly");
			}
		}

		private static string LocalizeStatusTooltip(SessionDiffEntry entry, bool allowReplaceDifferent)
		{
			if (entry != null && API.Instance?.Database?.Games?.Get(entry.GameId) == null)
			{
				return ResourceProvider.GetString("LOCGameActivitySessionRestoreGameMissingTooltip");
			}

			SessionDiffStatus status = entry?.Status ?? SessionDiffStatus.LocalOnly;
			switch (status)
			{
				case SessionDiffStatus.Missing:
					return ResourceProvider.GetString("LOCGameActivitySessionRestoreStatusMissingTooltip");
				case SessionDiffStatus.Different:
					return ResourceProvider.GetString(
						allowReplaceDifferent
							? "LOCGameActivitySessionRestoreStatusDifferentTooltip"
							: "LOCGameActivitySessionRestoreStatusDifferentLogsTooltip");
				case SessionDiffStatus.Identical:
					return ResourceProvider.GetString("LOCGameActivitySessionRestoreStatusIdenticalTooltip");
				default:
					return ResourceProvider.GetString("LOCGameActivitySessionRestoreStatusLocalOnlyTooltip");
			}
		}
	}
}
