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
	/// Filter entry for the restore window game combo box.
	/// </summary>
	public class SessionRestoreGameFilter
	{
		/// <summary>Game identifier; <see cref="Guid.Empty"/> means every game.</summary>
		public Guid GameId { get; set; }

		/// <summary>Display name.</summary>
		public string GameName { get; set; }
	}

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

		/// <summary>True for missing or different sessions of a game that is still installed.</summary>
		public bool CanSelect =>
			Entry != null
			&& IsGameInLibrary
			&& (Entry.Status == SessionDiffStatus.Missing || Entry.Status == SessionDiffStatus.Different);

		/// <summary>Game display name.</summary>
		public string GameName => Entry?.GameName;

		/// <summary>Localized comparison status.</summary>
		public string StatusLabel { get; set; }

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
		private readonly List<SessionRestoreRow> _allRows = new List<SessionRestoreRow>();
		private ObservableCollection<SessionRestoreRow> _visibleRows;
		private ObservableCollection<SessionRestoreGameFilter> _gameFilters;
		private SessionRestoreGameFilter _selectedGameFilter;
		private bool _hideIdentical = true;
		private bool _applyToPlaynite;
		private bool _restoreConfigurations;
		private bool _hasConfigurations;

		/// <summary>Human-readable source label (archive file name or logs caption).</summary>
		public string SourceLabel { get; }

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

		/// <summary>Game filter choices, including an "all games" entry.</summary>
		public ObservableCollection<SessionRestoreGameFilter> GameFilters
		{
			get => _gameFilters;
			private set => SetValue(ref _gameFilters, value);
		}

		/// <summary>Active game filter.</summary>
		public SessionRestoreGameFilter SelectedGameFilter
		{
			get => _selectedGameFilter;
			set
			{
				SetValue(ref _selectedGameFilter, value);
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
		public GameActivitySessionRestoreViewModel(
			IDictionary<Guid, GameActivities> sourceGames,
			string sourceLabel,
			string configurationsArchivePath,
			bool hasConfigurations)
		{
			SourceLabel = sourceLabel ?? string.Empty;
			_configurationsArchivePath = configurationsArchivePath;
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

		private void LoadComparison(IDictionary<Guid, GameActivities> sourceGames)
		{
			_allRows.Clear();
			IList<GameSessionDiff> diffs = SessionDiffService.Compare(sourceGames);
			foreach (GameSessionDiff gameDiff in diffs)
			{
				if (gameDiff?.Sessions == null)
				{
					continue;
				}

				foreach (SessionDiffEntry entry in gameDiff.Sessions)
				{
					SessionRestoreRow row = new SessionRestoreRow
					{
						Entry = entry,
						StatusLabel = LocalizeStatus(entry),
						IsSelected = entry.Status == SessionDiffStatus.Missing
					};
					row.PropertyChanged += Row_PropertyChanged;
					_allRows.Add(row);
				}
			}

			List<SessionRestoreGameFilter> filters = new List<SessionRestoreGameFilter>
			{
				new SessionRestoreGameFilter
				{
					GameId = Guid.Empty,
					GameName = ResourceProvider.GetString("LOCGameActivitySessionRestoreAllGames")
				}
			};
			filters.AddRange(
				_allRows
					.GroupBy(x => x.Entry.GameId)
					.Select(g => new SessionRestoreGameFilter
					{
						GameId = g.Key,
						GameName = g.First().GameName
					})
					.OrderBy(x => x.GameName));

			GameFilters = new ObservableCollection<SessionRestoreGameFilter>(filters);
			SelectedGameFilter = GameFilters[0];
			int missingGames = _allRows.Count(x => x.Entry != null && !x.IsGameInLibrary);
			if (missingGames > 0)
			{
				Common.LogDebug($"[SessionRestore][compare] unrestorableRows={missingGames} reason=game-missing");
			}

			Logger.Info($"[SessionRestore][compare] rows={_allRows.Count} source=\"{SourceLabel}\"");
		}

		private void ApplyFilters()
		{
			IEnumerable<SessionRestoreRow> query = _allRows;
			if (SelectedGameFilter != null && SelectedGameFilter.GameId != Guid.Empty)
			{
				query = query.Where(x => x.Entry.GameId == SelectedGameFilter.GameId);
			}

			if (HideIdentical)
			{
				query = query.Where(x => x.Entry.Status != SessionDiffStatus.Identical);
			}

			VisibleRows = new ObservableCollection<SessionRestoreRow>(
				query.OrderBy(x => x.GameName).ThenBy(x => x.DateSession));
		}

		private void SelectMissing()
		{
			foreach (SessionRestoreRow row in _allRows)
			{
				bool inFilter = SelectedGameFilter == null
					|| SelectedGameFilter.GameId == Guid.Empty
					|| row.Entry.GameId == SelectedGameFilter.GameId;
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
						RestoreConfigurations);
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
					if (string.IsNullOrEmpty(_configurationsArchivePath))
					{
						LoadComparison(new Dictionary<Guid, GameActivities>());
					}
					else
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
	}
}
