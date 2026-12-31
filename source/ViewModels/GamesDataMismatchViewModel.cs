using CommonPluginsShared;
using CommonPluginsShared.Commands;
using GameActivity.Models;
using GameActivity.Services;
using GameActivity.Views;
using Playnite.SDK;
using Playnite.SDK.Models;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Data;

namespace GameActivity.ViewModels
{
    /// <summary>
    /// ViewModel for the <c>GamesDataMismatch</c> view.
    /// Binds directly to <see cref="GameActivities"/> – no item-level wrapper needed.
    /// Per-row commands receive the target <see cref="Guid"/> as CommandParameter.
    /// Session name search filters the list client-side; Apply all targets visible rows only.
    /// </summary>
    public class GamesDataMismatchViewModel : ObservableObject
    {
        private static ILogger Logger => LogManager.GetLogger();
        private static GameActivityDatabase PluginDatabase => GameActivity.PluginDatabase;

        // ── Observable list + search ─────────────────────────────────────────────

        private ObservableCollection<GameActivities> _items;
        private string _searchText = string.Empty;

        /// <summary>Games whose GA data differs from Playnite (full source; filtered via view).</summary>
        public ObservableCollection<GameActivities> Items
        {
            get => _items;
            private set
            {
                SetValue(ref _items, value);
                AttachItemsViewFilter();
                NotifyFilterState();
            }
        }

        /// <summary>Session-only name filter (OrdinalIgnoreCase). Empty shows all mismatches.</summary>
        public string SearchText
        {
            get => _searchText;
            set
            {
                string next = value ?? string.Empty;
                if (string.Equals(_searchText, next, StringComparison.Ordinal))
                {
                    return;
                }

                _searchText = next;
                OnPropertyChanged();
                RefreshNameFilter();
            }
        }

        /// <summary>True when at least one mismatch exists in the unfiltered source.</summary>
        public bool HasData => _items?.Count > 0;

        /// <summary>Number of rows currently visible after the name filter.</summary>
        public int VisibleCount
        {
            get
            {
                if (_items == null || _items.Count == 0)
                {
                    return 0;
                }

                ICollectionView view = CollectionViewSource.GetDefaultView(_items);
                return view.Cast<GameActivities>().Count();
            }
        }

        /// <summary>True when at least one filtered row is visible.</summary>
        public bool HasVisibleData => VisibleCount > 0;

        /// <summary>Empty library mismatch overlay (no mismatches at all).</summary>
        public Visibility EmptyStateVisibility => HasData ? Visibility.Collapsed : Visibility.Visible;

        /// <summary>Overlay when mismatches exist but the name search matches nothing.</summary>
        public Visibility FilteredEmptyVisibility =>
            HasData && !HasVisibleData ? Visibility.Visible : Visibility.Collapsed;

        /// <summary>Apply-all button label including the visible count.</summary>
        public string ApplyAllButtonText
        {
            get
            {
                return string.Format(
                    CultureInfo.CurrentCulture,
                    ResourceProvider.GetString("LOCGaGaToPlayniteWithCount"),
                    VisibleCount);
            }
        }

        /// <summary>Apply-all tooltip including the visible count.</summary>
        public string ApplyAllTooltip
        {
            get
            {
                return string.Format(
                    CultureInfo.CurrentCulture,
                    ResourceProvider.GetString("LOCGaDataMismatchApplyAllTooltipWithCount"),
                    VisibleCount);
            }
        }

        // ── Commands ─────────────────────────────────────────────────────────────

        /// <summary>
        /// Overwrites Playnite data with GA data for a single game.
        /// CommandParameter: <see cref="Guid"/> (the game Id).
        /// </summary>
        public RelayCommand<Guid> ApplySingleCommand { get; }

        /// <summary>
        /// Hides a game from the mismatch list (settings) and persists immediately.
        /// CommandParameter: <see cref="Guid"/> (the game Id).
        /// </summary>
        public RelayCommand<Guid> IgnoreCommand { get; }

        /// <summary>
        /// Navigates to a game in the Playnite library view.
        /// Reuses the shared static command; CommandParameter: <see cref="Guid"/>.
        /// </summary>
        public RelayCommand<Guid> GoToGameCommand => CommandsNavigation.GoToGame;

        /// <summary>
        /// Overwrites Playnite data with GA data for all <em>visible</em> (filtered) games,
        /// with confirmation dialog and cancellable progress bar.
        /// Disabled when no visible rows remain.
        /// </summary>
        public RelayCommand ApplyAllCommand { get; }

        /// <summary>
        /// Opens the local mismatch playtime snapshot history (restore / export / view).
        /// </summary>
        public RelayCommand OpenSnapshotsCommand { get; }

        // ── Constructor ──────────────────────────────────────────────────────────

        public GamesDataMismatchViewModel()
        {
            ApplySingleCommand = new RelayCommand<Guid>(ExecuteApplySingle);
            IgnoreCommand = new RelayCommand<Guid>(ExecuteIgnore);
            ApplyAllCommand = new RelayCommand(ExecuteApplyAll, () => HasVisibleData);
            OpenSnapshotsCommand = new RelayCommand(ExecuteOpenSnapshots);
            RefreshData();
        }

        // ── Data / filter ────────────────────────────────────────────────────────

        /// <summary>
        /// Reloads the mismatch list from the plugin database.
        /// Preserves the current session search text.
        /// </summary>
        private void RefreshData()
        {
            Items = PluginDatabase.GetGamesDataMismatch().ToObservable();
            Common.LogDebug(
                $"[Mismatch][list] loaded total={_items?.Count ?? 0} search=\"{_searchText}\" visible={VisibleCount}");
        }

        /// <summary>Attaches the name filter to the default collection view for <see cref="Items"/>.</summary>
        private void AttachItemsViewFilter()
        {
            if (_items == null)
            {
                return;
            }

            ICollectionView view = CollectionViewSource.GetDefaultView(_items);
            view.Filter = MatchesNameFilter;
        }

        /// <summary>Re-applies the name filter without reloading from the database.</summary>
        private void RefreshNameFilter()
        {
            if (_items == null)
            {
                NotifyFilterState();
                return;
            }

            ICollectionView view = CollectionViewSource.GetDefaultView(_items);
            view.Filter = MatchesNameFilter;
            view.Refresh();
            Common.LogDebug(
                $"[Mismatch][filter] search=\"{_searchText}\" visible={VisibleCount} total={_items.Count}");
            NotifyFilterState();
        }

        /// <summary>Predicate: match game name against <see cref="SearchText"/> (OrdinalIgnoreCase).</summary>
        private bool MatchesNameFilter(object item)
        {
            GameActivities ga = item as GameActivities;
            if (ga == null)
            {
                return false;
            }

            if (string.IsNullOrWhiteSpace(_searchText))
            {
                return true;
            }

            string term = _searchText.Trim();
            return ga.Name != null
                && ga.Name.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>Raises UI properties that depend on the filtered view.</summary>
        private void NotifyFilterState()
        {
            OnPropertyChanged(nameof(HasData));
            OnPropertyChanged(nameof(VisibleCount));
            OnPropertyChanged(nameof(HasVisibleData));
            OnPropertyChanged(nameof(EmptyStateVisibility));
            OnPropertyChanged(nameof(FilteredEmptyVisibility));
            OnPropertyChanged(nameof(ApplyAllButtonText));
            OnPropertyChanged(nameof(ApplyAllTooltip));
            ApplyAllCommand?.CanExecute();
        }

        /// <summary>Ids of games currently visible in the filtered list view.</summary>
        private Guid[] GetVisibleIds()
        {
            if (_items == null || _items.Count == 0)
            {
                return Array.Empty<Guid>();
            }

            ICollectionView view = CollectionViewSource.GetDefaultView(_items);
            return view.Cast<GameActivities>().Select(x => x.Id).ToArray();
        }

        // ── Command implementations ──────────────────────────────────────────────

        /// <summary>
        /// Applies GA data to Playnite for a single game then refreshes the list.
        /// Asks for confirmation first (same warning as Apply all).
        /// </summary>
        /// <param name="id">Playnite game Id passed as CommandParameter from the row.</param>
        private void ExecuteApplySingle(Guid id)
        {
            try
            {
                MessageBoxResult confirm = API.Instance.Dialogs.ShowMessage(
                    ResourceProvider.GetString("LOCGaPlayniteToGaWarning"),
                    ResourceProvider.GetString("LOCGaDataMismatchApplySingleConfirmTitle"),
                    MessageBoxButton.OKCancel,
                    MessageBoxImage.Warning);

                if (confirm != MessageBoxResult.OK)
                {
                    Common.LogDebug($"[Mismatch][applySingle] cancelled gameId={id}");
                    return;
                }

                if (!ApplyToDatabase(id))
                {
                    Logger.Warn($"[Mismatch][applySingle] ApplyToDatabase returned false gameId={id}");
                    return;
                }

                Logger.Info($"[Mismatch][applySingle] applied gameId={id}");
                RefreshData();
            }
            catch (Exception ex)
            {
                Common.LogError(ex, false, true, PluginDatabase.PluginName);
            }
        }

        /// <summary>
        /// Opens the snapshot history dialog, then refreshes the mismatch list.
        /// </summary>
        private void ExecuteOpenSnapshots()
        {
            try
            {
                Common.LogDebug("[MismatchSnapshot][ui] open history dialog");

                WindowOptions windowOptions = new WindowOptions
                {
                    ShowMinimizeButton = false,
                    ShowMaximizeButton = true,
                    ShowCloseButton = true,
                    CanBeResizable = true,
                    Width = 980,
                    Height = 560,
                    WindowPersistenceKey = "GameActivity.MismatchPlaytimeSnapshots"
                };

                MismatchPlaytimeSnapshotsView viewExtension = new MismatchPlaytimeSnapshotsView();
                Window windowExtension = PlayniteUiHelper.CreateExtensionWindow(
                    ResourceProvider.GetString("LOCGaMismatchSnapshotsTitle"),
                    viewExtension,
                    windowOptions);
                _ = windowExtension.ShowDialog();
                RefreshData();
            }
            catch (Exception ex)
            {
                Common.LogError(ex, false, true, PluginDatabase.PluginName);
            }
        }

        /// <summary>
        /// Adds the game to the ignored-mismatch settings list, persists, then refreshes.
        /// </summary>
        /// <param name="id">Playnite game Id passed as CommandParameter from the row.</param>
        private void ExecuteIgnore(Guid id)
        {
            try
            {
                if (!PluginDatabase.IgnoreGameFromMismatch(id))
                {
                    Logger.Warn($"[Mismatch][ignore] failed gameId={id}");
                    return;
                }

                Logger.Info($"[Mismatch][ignore] added gameId={id}");
                RefreshData();
            }
            catch (Exception ex)
            {
                Common.LogError(ex, false, true, PluginDatabase.PluginName);
            }
        }

        /// <summary>
        /// Bulk-applies GA data to Playnite for currently visible (name-filtered) games.
        /// Shows a confirmation dialog (with count) and a cancellable progress indicator.
        /// </summary>
        private void ExecuteApplyAll()
        {
            Guid[] ids = GetVisibleIds();
            if (ids.Length == 0)
            {
                Common.LogDebug("[Mismatch][applyAll] skipped — no visible rows");
                return;
            }

            string confirmBody = string.Format(
                CultureInfo.CurrentCulture,
                ResourceProvider.GetString("LOCGaDataMismatchApplyAllConfirm"),
                ids.Length);

            MessageBoxResult confirm = API.Instance.Dialogs.ShowMessage(
                confirmBody,
                ResourceProvider.GetString("LOCGaDataMismatchApplyAllConfirmTitle"),
                MessageBoxButton.OKCancel,
                MessageBoxImage.Warning);

            if (confirm != MessageBoxResult.OK)
            {
                Common.LogDebug($"[Mismatch][applyAll] cancelled count={ids.Length}");
                return;
            }

            GlobalProgressOptions progressOptions = new GlobalProgressOptions(
                $"{PluginDatabase.PluginName} – {ResourceProvider.GetString("LOCCommonProcessing")}")
            {
                Cancelable = true,
                IsIndeterminate = false
            };

            API.Instance.Dialogs.ActivateGlobalProgress((progress) =>
            {
                progress.ProgressMaxValue = ids.Length;
                Stopwatch sw = Stopwatch.StartNew();

                API.Instance.Database.BeginBufferUpdate();
                try
                {
                    foreach (Guid id in ids)
                    {
                        if (progress.CancelToken.IsCancellationRequested)
                        {
                            break;
                        }

                        ApplyToDatabase(id);
                        progress.CurrentProgressValue++;
                    }
                }
                finally
                {
                    API.Instance.Database.EndBufferUpdate();
                }

                sw.Stop();
                Logger.Info(
                    $"[Mismatch][applyAll]{(progress.CancelToken.IsCancellationRequested ? " canceled" : string.Empty)} " +
                    $"elapsed={sw.Elapsed.Minutes:00}:{sw.Elapsed.Seconds:00}.{sw.Elapsed.Milliseconds / 10:00} " +
                    $"done={progress.CurrentProgressValue}/{ids.Length}");

            }, progressOptions);

            RefreshData();
        }

        // ── Shared helper ────────────────────────────────────────────────────────

        /// <summary>
        /// Writes GA session data into the Playnite game record.
        /// </summary>
        /// <param name="id">Game Id to update.</param>
        /// <returns>True if the update succeeded.</returns>
        private static bool ApplyToDatabase(Guid id)
        {
            GameActivities ga = PluginDatabase.Get(id);
            Game game = API.Instance.Database.Games.Get(id);

            if (ga == null || game == null)
            {
                Logger.Warn($"[Mismatch][apply] skip gameId={id} ga={ga != null} game={game != null}");
                return false;
            }

            if (!MismatchPlaytimeSnapshotStore.TrySaveBeforeApply(game, ga))
            {
                Logger.Warn($"[MismatchSnapshot][apply] saveFailed gameId={id} — aborting Playnite overwrite.");
                return false;
            }

            game.PlayCount = ga.Count;
            game.Playtime = ga.SessionPlaytime;
            game.LastActivity = ga.GetLastSessionActivity()?.DateSession.ToLocalTime();
            API.Instance.Database.Games.Update(game);
            return true;
        }
    }
}
