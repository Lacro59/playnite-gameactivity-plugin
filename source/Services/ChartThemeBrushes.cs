using System.Windows;
using System.Windows.Media;
using CommonPluginsShared;
using LiveCharts.Wpf;
using Playnite.SDK;

namespace GameActivity.Services
{
    /// <summary>
    /// Resolves LiveCharts theme brushes for GameActivity charts.
    /// Theme authors can override <c>GameActivityChart*</c> keys on a control or ancestor
    /// (including a fullscreen <c>ContentControl</c>); resolution walks the visual tree first.
    /// </summary>
    public static class ChartThemeBrushes
    {
        /// <summary>Keyed <see cref="Style"/> for chart axes (see Resources/ChartAxisStyles.xaml).</summary>
        public const string AxisStyleKey = "GameActivityChartAxisStyle";

        /// <summary>Override for axis label and chart text foreground.</summary>
        public const string ForegroundKey = "GameActivityChartForegroundBrush";

        /// <summary>Override for axis separator / grid line strokes.</summary>
        public const string SeparatorKey = "GameActivityChartSeparatorBrush";

        /// <summary>Override for the default series fill / stroke when no store or game colour applies.</summary>
        public const string SeriesKey = "GameActivityChartSeriesBrush";

        private const string PlayniteTextBrushKey = "TextBrush";
        private const string PlayniteTextBrushDarkerKey = "TextBrushDarker";

        /// <summary>LiveCharts 0.9.7 default axis foreground when no theme brush is available.</summary>
        private const string DefaultForegroundHex = "#AAAAAA";

        /// <summary>LiveCharts 0.9.7 default separator colour when no theme brush is available.</summary>
        private const string DefaultSeparatorHex = "#F0F0F0";

        /// <summary>Plugin default series accent (matches <c>GameActivitySettings.ChartColors</c>).</summary>
        private const string DefaultSeriesHex = "#2195f2";

        /// <summary>
        /// Resolves the chart text / axis foreground brush.
        /// Order: <see cref="ForegroundKey"/> → <c>TextBrush</c> → LiveCharts grey.
        /// </summary>
        /// <param name="element">Control used for <see cref="FrameworkElement.TryFindResource"/>; may be <c>null</c>.</param>
        /// <returns>A non-null brush.</returns>
        public static Brush ResolveForeground(FrameworkElement element)
        {
            return Resolve(
                element,
                ForegroundKey,
                PlayniteTextBrushKey,
                DefaultForegroundHex);
        }

        /// <summary>
        /// Resolves the axis separator brush.
        /// Order: <see cref="SeparatorKey"/> → <c>TextBrushDarker</c> → LiveCharts light grey.
        /// </summary>
        /// <param name="element">Control used for resource lookup; may be <c>null</c>.</param>
        /// <returns>A non-null brush.</returns>
        public static Brush ResolveSeparator(FrameworkElement element)
        {
            return Resolve(
                element,
                SeparatorKey,
                PlayniteTextBrushDarkerKey,
                DefaultSeparatorHex);
        }

        /// <summary>
        /// Resolves the default series brush.
        /// Order: <see cref="SeriesKey"/> → <paramref name="settingsFallback"/> → plugin accent hex.
        /// </summary>
        /// <param name="element">Control used for resource lookup; may be <c>null</c>.</param>
        /// <param name="settingsFallback">Optional brush from plugin settings (<c>ChartColors</c>).</param>
        /// <returns>A non-null brush.</returns>
        public static Brush ResolveSeries(FrameworkElement element, Brush settingsFallback = null)
        {
            Brush themed = TryGetBrush(element, SeriesKey);
            if (themed != null)
            {
                return themed;
            }

            if (settingsFallback != null)
            {
                return settingsFallback;
            }

            return global::GameActivity.BrushCache.FromHex(DefaultSeriesHex);
        }

        /// <summary>
        /// Looks up <paramref name="resourceKey"/> on <paramref name="element"/> (visual tree),
        /// then at application level, then returns a frozen solid brush from <paramref name="fallbackHex"/>.
        /// Used by series that only expose a plugin-specific key (e.g. hardware log colours).
        /// </summary>
        /// <param name="element">Control used for <see cref="FrameworkElement.TryFindResource"/>; may be <c>null</c>.</param>
        /// <param name="resourceKey">Theme resource key.</param>
        /// <param name="fallbackHex">Solid colour when the key is missing or not a brush.</param>
        /// <returns>A non-null brush.</returns>
        public static Brush TryGet(FrameworkElement element, string resourceKey, string fallbackHex)
        {
            Brush brush = TryGetBrush(element, resourceKey);
            if (brush != null)
            {
                return brush;
            }

            return global::GameActivity.BrushCache.FromHex(fallbackHex);
        }

        /// <summary>
        /// Applies <see cref="ForegroundKey"/> / <see cref="SeparatorKey"/> when a theme defines them.
        /// Otherwise leaves <c>DynamicResource</c> values from the axis style and separator XAML.
        /// </summary>
        /// <param name="host">Element used for resource lookup (usually the chart or its parent control).</param>
        /// <param name="charts">Cartesian charts whose axes should receive overrides.</param>
        public static void ApplyChartBrushOverrides(FrameworkElement host, params CartesianChart[] charts)
        {
            if (host == null || charts == null || charts.Length == 0)
            {
                return;
            }

            Brush foregroundOverride = TryGetBrush(host, ForegroundKey);
            Brush separatorOverride = TryGetBrush(host, SeparatorKey);
            if (foregroundOverride == null && separatorOverride == null)
            {
                return;
            }

            int chartCount = 0;
            for (int i = 0; i < charts.Length; i++)
            {
                CartesianChart chart = charts[i];
                if (chart == null)
                {
                    continue;
                }

                chartCount++;
                ApplyAxisBrushOverrides(chart.AxisX, foregroundOverride, separatorOverride);
                ApplyAxisBrushOverrides(chart.AxisY, foregroundOverride, separatorOverride);
            }

            Common.LogDebug(
                $"[ChartTheme] applied overrides foreground={foregroundOverride != null} separator={separatorOverride != null} charts={chartCount}");
        }

        private static void ApplyAxisBrushOverrides(
            AxesCollection axes,
            Brush foregroundOverride,
            Brush separatorOverride)
        {
            if (axes == null)
            {
                return;
            }

            for (int i = 0; i < axes.Count; i++)
            {
                Axis axis = axes[i];
                if (axis == null)
                {
                    continue;
                }

                if (foregroundOverride != null)
                {
                    axis.Foreground = foregroundOverride;
                }

                if (separatorOverride != null && axis.Separator != null)
                {
                    axis.Separator.Stroke = separatorOverride;
                }
            }
        }

        private static Brush Resolve(
            FrameworkElement element,
            string chartKey,
            string playniteFallbackKey,
            string fallbackHex)
        {
            Brush brush = TryGetBrush(element, chartKey);
            if (brush != null)
            {
                return brush;
            }

            brush = TryGetBrush(element, playniteFallbackKey);
            if (brush != null)
            {
                return brush;
            }

            return global::GameActivity.BrushCache.FromHex(fallbackHex);
        }

        /// <summary>
        /// Tries the visual tree first (sees resources on a fullscreen <c>ContentControl</c>),
        /// then <see cref="ResourceProvider.GetResource"/> for application-level keys.
        /// </summary>
        private static Brush TryGetBrush(FrameworkElement element, string resourceKey)
        {
            if (string.IsNullOrEmpty(resourceKey))
            {
                return null;
            }

            if (element != null)
            {
                object local = element.TryFindResource(resourceKey);
                if (local is Brush localBrush)
                {
                    return localBrush;
                }
            }

            object appResource = ResourceProvider.GetResource(resourceKey);
            if (appResource is Brush appBrush)
            {
                return appBrush;
            }

            return null;
        }
    }
}
