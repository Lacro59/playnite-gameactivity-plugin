using CommonPlayniteShared.Common;
using CommonPluginsShared;
using GameActivity.Models;
using GameActivity.Services;
using Microsoft.Win32;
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
    /// ViewModel for browsing, restoring and exporting mismatch playtime snapshots.
    /// </summary>
    public class MismatchPlaytimeSnapshotsViewModel : ObservableObject
    {
        private static ILogger Logger => LogManager.GetLogger();
        private static GameActivityDatabase PluginDatabase => GameActivity.PluginDatabase;

        private ObservableCollection<MismatchPlaytimeSnapshot> _items;
        private MismatchPlaytimeSnapshot _selectedItem;

        /// <summary>Snapshot history, newest first.</summary>
        public ObservableCollection<MismatchPlaytimeSnapshot> Items
        {
            get => _items;
            private set
            {
                SetValue(ref _items, value);
                OnPropertyChanged(nameof(HasData));
                OnPropertyChanged(nameof(EmptyStateVisibility));
                NotifyCommandsCanExecute();
            }
        }

        /// <summary>Currently selected snapshot row.</summary>
        public MismatchPlaytimeSnapshot SelectedItem
        {
            get => _selectedItem;
            set
            {
                SetValue(ref _selectedItem, value);
                NotifyCommandsCanExecute();
            }
        }

        /// <summary>True when at least one snapshot exists.</summary>
        public bool HasData => _items != null && _items.Count > 0;

        /// <summary>Drives the empty-state overlay.</summary>
        public Visibility EmptyStateVisibility => HasData ? Visibility.Collapsed : Visibility.Visible;

        /// <summary>Reloads snapshots from disk.</summary>
        public RelayCommand RefreshCommand { get; }

        /// <summary>Restores Playnite values from the selected snapshot.</summary>
        public RelayCommand RestoreCommand { get; }

        /// <summary>Exports the selected snapshot JSON to a user-chosen path.</summary>
        public RelayCommand ExportCommand { get; }

        /// <summary>Opens the selected snapshot JSON with the default app.</summary>
        public RelayCommand ViewCommand { get; }

        /// <summary>Opens the snapshots folder in Explorer.</summary>
        public RelayCommand OpenFolderCommand { get; }

        /// <summary>Initializes commands and loads snapshots.</summary>
        public MismatchPlaytimeSnapshotsViewModel()
        {
            RefreshCommand = new RelayCommand(RefreshData);
            RestoreCommand = new RelayCommand(ExecuteRestore, () => SelectedItem != null);
            ExportCommand = new RelayCommand(ExecuteExport, () => SelectedItem != null);
            ViewCommand = new RelayCommand(ExecuteView, () => SelectedItem != null && File.Exists(SelectedItem.FilePath));
            OpenFolderCommand = new RelayCommand(ExecuteOpenFolder);
            RefreshData();
        }

        /// <summary>Reloads the snapshot list from the local store.</summary>
        public void RefreshData()
        {
            Items = MismatchPlaytimeSnapshotStore.List().ToObservable();
            if (SelectedItem != null)
            {
                string path = SelectedItem.FilePath;
                SelectedItem = Items.FirstOrDefault(x => string.Equals(x.FilePath, path, StringComparison.OrdinalIgnoreCase));
            }
        }

        private void ExecuteRestore()
        {
            if (SelectedItem == null)
            {
                return;
            }

            try
            {
                string capturedLocal = SelectedItem.CapturedAtUtc.ToLocalTime()
                    .ToString(CultureInfo.CurrentCulture);

                MessageBoxResult confirm = API.Instance.Dialogs.ShowMessage(
                    string.Format(
                        CultureInfo.CurrentCulture,
                        ResourceProvider.GetString("LOCGaMismatchSnapshotsRestoreConfirm"),
                        SelectedItem.GameName,
                        capturedLocal),
                    ResourceProvider.GetString("LOCGaMismatchSnapshotsRestoreConfirmTitle"),
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);

                if (confirm != MessageBoxResult.Yes)
                {
                    Common.LogDebug($"[MismatchSnapshot][restore] cancelled gameId={SelectedItem.GameId}");
                    return;
                }

                bool restored = MismatchPlaytimeSnapshotStore.TryRestore(SelectedItem);
                API.Instance.Dialogs.ShowMessage(
                    ResourceProvider.GetString(
                        restored
                            ? "LOCGaMismatchSnapshotsRestoreOk"
                            : "LOCGaMismatchSnapshotsRestoreFail"),
                    PluginDatabase.PluginName);
            }
            catch (Exception ex)
            {
                Common.LogError(ex, false, true, PluginDatabase.PluginName);
            }
        }

        private void ExecuteExport()
        {
            if (SelectedItem == null || string.IsNullOrEmpty(SelectedItem.FilePath))
            {
                return;
            }

            try
            {
                string safeName = string.Join("_", (SelectedItem.GameName ?? "game").Split(Path.GetInvalidFileNameChars()));
                string defaultName = string.Format(
                    CultureInfo.InvariantCulture,
                    "MismatchSnapshot_{0}_{1:yyyyMMddHHmmss}.json",
                    safeName,
                    SelectedItem.CapturedAtUtc.ToLocalTime());

                SaveFileDialog dialog = new SaveFileDialog
                {
                    Filter = "JSON|*.json",
                    FileName = defaultName,
                    Title = ResourceProvider.GetString("LOCGaMismatchSnapshotsExport")
                };

                if (dialog.ShowDialog() != true)
                {
                    Common.LogDebug($"[MismatchSnapshot][export] cancelled gameId={SelectedItem.GameId}");
                    return;
                }

                bool exported = MismatchPlaytimeSnapshotStore.TryExport(SelectedItem.FilePath, dialog.FileName);
                if (!exported)
                {
                    API.Instance.Dialogs.ShowMessage(
                        ResourceProvider.GetString("LOCGaMismatchSnapshotsExportFail"),
                        PluginDatabase.PluginName);
                }
            }
            catch (Exception ex)
            {
                Common.LogError(ex, false, true, PluginDatabase.PluginName);
            }
        }

        private void ExecuteView()
        {
            if (SelectedItem == null || string.IsNullOrEmpty(SelectedItem.FilePath) || !File.Exists(SelectedItem.FilePath))
            {
                Logger.Warn($"[MismatchSnapshot][view] missing path={SelectedItem?.FilePath}");
                return;
            }

            try
            {
                Common.LogDebug($"[MismatchSnapshot][view] path={Path.GetFileName(SelectedItem.FilePath)}");
                ProcessStarter.StartProcess(SelectedItem.FilePath);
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
                string directory = MismatchPlaytimeSnapshotStore.SnapshotsDirectory;
                FileSystem.CreateDirectory(directory);
                Common.LogDebug($"[MismatchSnapshot][open-folder] path={directory}");
                ProcessStarter.StartProcess(directory);
            }
            catch (Exception ex)
            {
                Common.LogError(ex, false, true, PluginDatabase.PluginName);
            }
        }

        private void NotifyCommandsCanExecute()
        {
            RestoreCommand?.CanExecute();
            ExportCommand?.CanExecute();
            ViewCommand?.CanExecute();
        }
    }
}
