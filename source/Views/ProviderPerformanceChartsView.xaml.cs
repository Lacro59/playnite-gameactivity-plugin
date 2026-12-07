using GameActivity.Services;
using GameActivity.ViewModels;
using LiveCharts.Wpf;
using System.Windows;
using System.Windows.Controls;

namespace GameActivity.Views
{
    /// <summary>
    /// Live comparison of hardware metrics as reported by each monitoring provider.
    /// </summary>
    public partial class ProviderPerformanceChartsView : UserControl
    {
        public ProviderPerformanceChartsView(GameActivityMonitoring monitoring)
        {
            InitializeComponent();
            DataContext = new ProviderPerformanceChartsViewModel(monitoring);
            Loaded += ProviderPerformanceChartsView_Loaded;
            Unloaded += ProviderPerformanceChartsView_Unloaded;
        }

        private void ProviderPerformanceChartsView_Loaded(object sender, RoutedEventArgs e)
        {
            var vm = DataContext as ProviderPerformanceChartsViewModel;
            vm?.Start();
        }

        private void ProviderPerformanceChartsView_Unloaded(object sender, RoutedEventArgs e)
        {
            var vm = DataContext as ProviderPerformanceChartsViewModel;
            vm?.Dispose();
        }

        /// <summary>
        /// Applies optional <c>GameActivityChart*</c> overrides once each metric chart enters the tree.
        /// </summary>
        private void OnMetricChartLoaded(object sender, RoutedEventArgs e)
        {
            CartesianChart chart = sender as CartesianChart;
            if (chart == null)
            {
                return;
            }

            ChartThemeBrushes.ApplyChartBrushOverrides(chart, chart);
        }
    }
}
