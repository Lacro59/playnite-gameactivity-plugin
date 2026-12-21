using GameActivity.ViewModels;
using System.Windows.Controls;

namespace GameActivity.Views
{
	/// <summary>
	/// Settings section that configures session archives and lists available ZIP backups.
	/// </summary>
	public partial class GaBackupSettingsSection : UserControl
	{
		private readonly GaBackupSettingsSectionViewModel _viewModel;

		/// <summary>
		/// Initializes a new instance of the <see cref="GaBackupSettingsSection"/> class.
		/// </summary>
		/// <param name="settingsViewModel">Plugin settings view-model that owns the editing clone.</param>
		public GaBackupSettingsSection(GameActivitySettingsViewModel settingsViewModel)
		{
			InitializeComponent();
			_viewModel = new GaBackupSettingsSectionViewModel(settingsViewModel);
			DataContext = _viewModel;
		}

		/// <summary>Reloads the archive list when the Backup tab is shown again.</summary>
		public void RefreshBackups()
		{
			_viewModel.RefreshBackups();
		}
	}
}
