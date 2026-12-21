using GameActivity.ViewModels;
using System.Windows.Controls;

namespace GameActivity.Views
{
	/// <summary>
	/// Code-behind for the session comparison and selective restore window.
	/// </summary>
	public partial class GameActivitySessionRestoreView : UserControl
	{
		/// <summary>
		/// Initializes the view with an already built restore view-model.
		/// </summary>
		/// <param name="viewModel">Comparison view-model shared by ZIP and log sources.</param>
		public GameActivitySessionRestoreView(GameActivitySessionRestoreViewModel viewModel)
		{
			InitializeComponent();
			DataContext = viewModel;
		}
	}
}
