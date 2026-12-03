using GameActivity.ViewModels;
using System.Windows.Controls;

namespace GameActivity.Views
{
    /// <summary>
    /// Code-behind for MismatchPlaytimeSnapshotsView.xaml.
    /// </summary>
    public partial class MismatchPlaytimeSnapshotsView : UserControl
    {
        /// <summary>
        /// Initializes the view and binds <see cref="MismatchPlaytimeSnapshotsViewModel"/>.
        /// </summary>
        public MismatchPlaytimeSnapshotsView()
        {
            InitializeComponent();
            DataContext = new MismatchPlaytimeSnapshotsViewModel();
        }
    }
}
