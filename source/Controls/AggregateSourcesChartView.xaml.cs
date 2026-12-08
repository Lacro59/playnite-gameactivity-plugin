using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using CommonPluginsControls.Controls;
using CommonPluginsControls.LiveChartsCommon;
using CommonPluginsShared;
using CommonPluginsShared.Extensions;
using GameActivity.Services;
using LiveCharts.Wpf;
using Playnite.SDK;

namespace GameActivity.Controls
{
    /// <summary>
    /// Sources aggregate charts: total playtime by store, hours by day, and hours by week.
    /// Owned by <see cref="Views.GameActivityView"/>; period bounds stay in the parent ViewModel.
    /// Tooltip matrix (name/date/icon flags) lives only in the Bind*Tooltip methods below.
    /// </summary>
    public partial class AggregateSourcesChartView : UserControl
    {
        private static ILogger Logger => LogManager.GetLogger();

        /// <summary>Dependency property for <see cref="HasNoDataTotal"/>.</summary>
        public static readonly DependencyProperty HasNoDataTotalProperty = DependencyProperty.Register(
            nameof(HasNoDataTotal),
            typeof(bool),
            typeof(AggregateSourcesChartView),
            new PropertyMetadata(false));

        /// <summary>Dependency property for <see cref="HasNoDataDay"/>.</summary>
        public static readonly DependencyProperty HasNoDataDayProperty = DependencyProperty.Register(
            nameof(HasNoDataDay),
            typeof(bool),
            typeof(AggregateSourcesChartView),
            new PropertyMetadata(false));

        /// <summary>Dependency property for <see cref="HasNoDataWeek"/>.</summary>
        public static readonly DependencyProperty HasNoDataWeekProperty = DependencyProperty.Register(
            nameof(HasNoDataWeek),
            typeof(bool),
            typeof(AggregateSourcesChartView),
            new PropertyMetadata(false));

        private CustomerToolTipForTime _weekCumulToolTip;
        private CustomerToolTipForMultipleTime _dayGamesToolTip;
        private bool _totalSourceIconRowVisible;
        private bool _dayChartModeSyncing;

        /// <summary>
        /// True when the total-by-source chart has no series; drives its empty-state message.
        /// </summary>
        public bool HasNoDataTotal
        {
            get { return (bool)GetValue(HasNoDataTotalProperty); }
            set { SetValue(HasNoDataTotalProperty, value); }
        }

        /// <summary>
        /// True when the hours-by-day chart has no activity; drives its empty-state message.
        /// </summary>
        public bool HasNoDataDay
        {
            get { return (bool)GetValue(HasNoDataDayProperty); }
            set { SetValue(HasNoDataDayProperty, value); }
        }

        /// <summary>
        /// True when the hours-by-week chart has no activity; drives its empty-state message.
        /// </summary>
        public bool HasNoDataWeek
        {
            get { return (bool)GetValue(HasNoDataWeekProperty); }
            set { SetValue(HasNoDataWeekProperty, value); }
        }

        /// <summary>True after the first successful <see cref="MarkLoaded"/> (lazy entry).</summary>
        public bool HasBeenLoaded { get; private set; }

        /// <summary>True when period changed while this view was not active.</summary>
        public bool IsStale { get; private set; }

        /// <summary>Total chart tooltip.</summary>
        public CustomerToolTipForTime ChartTotalToolTip => PART_ChartTotal_ToolTip;

        /// <summary>Day chart tooltip (date + time).</summary>
        public CustomerToolTipForTime ChartByDayToolTip => PART_ChartByDay_ToolTip;

        /// <summary>Week chart multi-source tooltip (XAML default; swapped for cumul).</summary>
        public CustomerToolTipForMultipleTime ChartByWeekToolTip => PART_ChartByWeek_ToolTip;

        /// <summary>Total hours by source chart.</summary>
        public CartesianChart ChartTotal => PART_ChartTotal;

        /// <summary>Complementary pie for total hours by source.</summary>
        public PieChart ChartTotalPie => PART_ChartTotalPie;

        /// <summary>Total chart X axis.</summary>
        public Axis ChartTotalX => PART_ChartTotal_X;

        /// <summary>Total chart Y axis.</summary>
        public Axis ChartTotalY => PART_ChartTotal_Y;

        /// <summary>Total chart title label.</summary>
        public TextBlock ChartTotalLabel => PART_ChartTotal_Label;

        /// <summary>Total hours card border.</summary>
        public Border TotalHoursCard => PART_TotalHoursCard;

        /// <summary>Inner grid hosting the total chart.</summary>
        public Grid TotalHoursGrid => gridMonth;

        /// <summary>Hours-by-day chart.</summary>
        public CartesianChart ChartByDay => PART_ChartByDay;

        /// <summary>Day chart X axis.</summary>
        public Axis ChartByDayX => PART_ChartByDay_X;

        /// <summary>Day chart Y axis.</summary>
        public Axis ChartByDayY => PART_ChartByDay_Y;

        /// <summary>Day chart title.</summary>
        public TextBlock DayLabel => PART_DayLabel;

        /// <summary>Raised when the user switches Total / By game on the day chart.</summary>
        public event EventHandler DayChartByGameChanged;

        /// <summary>True when the By game toggle is selected.</summary>
        public bool IsDayChartByGameSelected
        {
            get { return PART_DayChartByGame != null && PART_DayChartByGame.IsChecked == true; }
        }

        /// <summary>Day chart card.</summary>
        public Border HoursByDayCard => PART_HoursByDayCard;

        /// <summary>Day chart host grid (legacy layout tweaks).</summary>
        public Grid DayGrid => GridDay;

        /// <summary>Hours-by-week chart.</summary>
        public CartesianChart ChartByWeek => PART_ChartByWeek;

        /// <summary>Week chart X axis.</summary>
        public Axis ChartByWeekX => PART_ChartByWeek_X;

        /// <summary>Week chart Y axis.</summary>
        public Axis ChartByWeekY => PART_ChartByWeek_Y;

        /// <summary>Week chart title.</summary>
        public TextBlock WeekLabel => PART_WeekLabel;

        /// <summary>Week chart card.</summary>
        public Border HoursByWeekCard => PART_HoursByWeekCard;

        /// <summary>
        /// Initializes the Sources aggregate chart view.
        /// </summary>
        public AggregateSourcesChartView()
        {
            InitializeComponent();
            Loaded += OnChartThemeLoaded;
            Unloaded += OnChartThemeUnloaded;
            PART_ChartTotal.SizeChanged += OnChartTotalSizeChanged;
        }

        private void OnChartThemeLoaded(object sender, RoutedEventArgs e)
        {
            ChartThemeBrushes.ApplyChartBrushOverrides(
                this,
                PART_ChartTotal,
                PART_ChartByDay,
                PART_ChartByWeek);
        }

        private void OnChartThemeUnloaded(object sender, RoutedEventArgs e)
        {
            Loaded -= OnChartThemeLoaded;
            Unloaded -= OnChartThemeUnloaded;
            PART_ChartTotal.SizeChanged -= OnChartTotalSizeChanged;
        }

        private void OnChartTotalSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (_totalSourceIconRowVisible)
            {
                SyncTotalSourceIconRowMargin();
            }
        }

        /// <summary>
        /// Fills the icon row under <see cref="ChartTotal"/> (one cell per Source column).
        /// When <paramref name="visible"/> is false, the row is cleared and collapsed.
        /// </summary>
        /// <param name="points">Chart points in axis order (Icon / IconText / Name).</param>
        /// <param name="visible">True when launcher icons are enabled and the total chart is shown.</param>
        public void SetTotalSourceIconRow(IList<CustomerForTime> points, bool visible)
        {
            bool wasVisible = _totalSourceIconRowVisible;
            PART_ChartTotalSourceIcons.Children.Clear();
            _totalSourceIconRowVisible = false;

            if (!visible || points == null || points.Count == 0)
            {
                PART_ChartTotalSourceIcons.Visibility = Visibility.Collapsed;
                PART_ChartTotalSourceIcons.Columns = 1;
                if (wasVisible)
                {
                    Common.LogDebug("[SourceIcons][axisRow] cleared");
                }

                return;
            }

            PART_ChartTotalSourceIcons.Columns = points.Count;
            PART_ChartTotalSourceIcons.Rows = 1;

            int imageCount = 0;
            int glyphCount = 0;
            int nameCount = 0;

            for (int i = 0; i < points.Count; i++)
            {
                string cellKind;
                PART_ChartTotalSourceIcons.Children.Add(CreateTotalSourceAxisCell(points[i], out cellKind));
                if (cellKind == "image")
                {
                    imageCount++;
                }
                else if (cellKind == "glyph")
                {
                    glyphCount++;
                }
                else
                {
                    nameCount++;
                }
            }

            PART_ChartTotalSourceIcons.Visibility = Visibility.Visible;
            _totalSourceIconRowVisible = true;
            SyncTotalSourceIconRowMargin();
            Common.LogDebug(
                $"[SourceIcons][axisRow] bind count={points.Count} images={imageCount} glyphs={glyphCount} names={nameCount}");
        }

        /// <summary>
        /// Hides and clears the total Source icon row (cumul layout / non-Sources hosts).
        /// </summary>
        public void ClearTotalSourceIconRow()
        {
            SetTotalSourceIconRow(null, false);
        }

        private static FrameworkElement CreateTotalSourceAxisCell(CustomerForTime point, out string cellKind)
        {
            string name = point?.Name ?? string.Empty;
            string iconPath = point?.Icon as string;
            string iconText = point?.IconText ?? string.Empty;
            bool hasImagePath = !iconPath.IsNullOrEmpty();
            bool isCompactFallback = SourceIconResolver.IsCompactFallbackText(iconText, name);
            bool hasGlyph = !iconText.IsNullOrEmpty() && !isCompactFallback;

            if (hasImagePath)
            {
                cellKind = "image";
                return new TextBlockWithIcon
                {
                    Mode = TextBlockWithIconMode.IconFirstOnly,
                    Icon = iconPath,
                    IconText = iconText,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    ToolTip = name
                };
            }

            if (hasGlyph)
            {
                cellKind = "glyph";
                return new TextBlockWithIcon
                {
                    Mode = TextBlockWithIconMode.IconTextOnly,
                    IconText = iconText,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    FontSize = 18,
                    ToolTip = name
                };
            }

            // No image / glyph: 1–2 uppercase letters (never an empty cell, never a long axis name).
            cellKind = "name";
            string compact = iconText.IsNullOrEmpty()
                ? SourceIconResolver.GetCompactFallbackLabel(name)
                : iconText;
            TextBlock label = new TextBlock
            {
                Text = compact,
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.NoWrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                ToolTip = name
            };

            Style baseStyle = ResourceProvider.GetResource("BaseTextBlockStyle") as Style;
            if (baseStyle != null)
            {
                label.Style = baseStyle;
            }

            object smallFont = ResourceProvider.GetResource("FontSizeSmall");
            if (smallFont is double fontSize)
            {
                label.FontSize = fontSize;
            }

            return label;
        }

        private void SyncTotalSourceIconRowMargin()
        {
            if (!_totalSourceIconRowVisible || PART_ChartTotal == null)
            {
                return;
            }

            try
            {
                PART_ChartTotal.Update(true, true);
                if (PART_ChartTotal.Model == null || PART_ChartTotal.Model.DrawMargin == null)
                {
                    PART_ChartTotalSourceIcons.Margin = new Thickness(0, 2, 0, 0);
                    return;
                }

                double left = PART_ChartTotal.Model.DrawMargin.Left;
                double plotWidth = PART_ChartTotal.Model.DrawMargin.Width;
                double right = PART_ChartTotal.ActualWidth - left - plotWidth;
                if (right < 0)
                {
                    right = 0;
                }

                PART_ChartTotalSourceIcons.Margin = new Thickness(left, 2, right, 0);
            }
            catch (Exception ex)
            {
                // Recoverable: row stays visible with unpadded margin.
                Logger.Warn(ex, "[SourceIcons][axisRow] marginSyncFailed");
                PART_ChartTotalSourceIcons.Margin = new Thickness(0, 2, 0, 0);
            }
        }

        /// <summary>
        /// Applies the Sources tooltip matrix once (total / day / week multi defaults).
        /// Call at host creation; reloads re-apply via Bind*Tooltip.
        /// </summary>
        /// <param name="showIcon">Whether launcher icons are enabled in settings.</param>
        /// <param name="modeComplet">Icon+text mode from settings (total / week multi).</param>
        public void ConfigureDefaultTooltips(bool showIcon, TextBlockWithIconMode modeComplet)
        {
            BindTotalTooltip(showIcon, modeComplet);
            BindTotalPieTooltip(showIcon, modeComplet);
            BindDayTooltip();
            BindWeekSourcesTooltip(showIcon, modeComplet, null);
            Common.LogDebug($"PeriodView: AggregateSources ConfigureDefaultTooltips matrix applied showIcon={showIcon}");
        }

        /// <summary>
        /// Total chart: source icon (when enabled) + name + playtime.
        /// </summary>
        /// <param name="showIcon">Whether launcher icons are enabled.</param>
        /// <param name="modeComplet">Icon+text mode from settings.</param>
        public void BindTotalTooltip(bool showIcon, TextBlockWithIconMode modeComplet)
        {
            PART_ChartTotal_ToolTip.ShowIcon = showIcon;
            PART_ChartTotal_ToolTip.ShowLabel = true;
            PART_ChartTotal_ToolTip.Mode = showIcon ? modeComplet : TextBlockWithIconMode.TextOnly;
            PART_ChartTotal.DataTooltip = PART_ChartTotal_ToolTip;
        }

        /// <summary>
        /// Total pie: source icon (when enabled) + name + playtime, same matrix as <see cref="BindTotalTooltip"/>.
        /// </summary>
        /// <param name="showIcon">Whether launcher icons are enabled.</param>
        /// <param name="modeComplet">Icon+text mode from settings.</param>
        public void BindTotalPieTooltip(bool showIcon, TextBlockWithIconMode modeComplet)
        {
            PART_ChartTotalPie_ToolTip.ShowIcon = showIcon;
            PART_ChartTotalPie_ToolTip.ShowLabel = true;
            PART_ChartTotalPie_ToolTip.ShowSeriesColor = true;
            PART_ChartTotalPie_ToolTip.Mode = showIcon ? modeComplet : TextBlockWithIconMode.TextOnly;
            PART_ChartTotalPie.DataTooltip = PART_ChartTotalPie_ToolTip;
        }

        /// <summary>
        /// Day chart (principal): date + playtime.
        /// </summary>
        public void BindDayTooltip()
        {
            PART_ChartByDay_ToolTip.ShowIcon = false;
            PART_ChartByDay_ToolTip.ShowLabel = true;
            PART_ChartByDay_ToolTip.Mode = TextBlockWithIconMode.TextOnly;
            PART_ChartByDay.DataTooltip = PART_ChartByDay_ToolTip;
        }

        /// <summary>
        /// Day chart by game: multi-series tooltip (game name + playtime; zero slices hidden).
        /// </summary>
        public void BindDayGamesTooltip()
        {
            if (_dayGamesToolTip == null)
            {
                _dayGamesToolTip = new CustomerToolTipForMultipleTime();
            }

            _dayGamesToolTip.ShowIcon = false;
            _dayGamesToolTip.ShowTitle = true;
            _dayGamesToolTip.ShowWeekPeriode = false;
            _dayGamesToolTip.Mode = TextBlockWithIconMode.TextOnly;
            _dayGamesToolTip.DatesPeriodes = new List<WeekStartEnd>();
            PART_ChartByDay.DataTooltip = _dayGamesToolTip;
        }

        /// <summary>
        /// Syncs Total / By game toggles and enablement (dense periods disable By game).
        /// </summary>
        /// <param name="byGame">True to select By game; false selects Total.</param>
        /// <param name="canUseByGame">False disables the toggle panel (dense period).</param>
        /// <param name="disabledTooltip">Tooltip when <paramref name="canUseByGame"/> is false; may be null.</param>
        public void SyncDayChartModeControls(bool byGame, bool canUseByGame, string disabledTooltip)
        {
            if (PART_DayChartModePanel == null || PART_DayChartTotal == null || PART_DayChartByGame == null)
            {
                return;
            }

            _dayChartModeSyncing = true;
            try
            {
                PART_DayChartTotal.IsChecked = !byGame;
                PART_DayChartByGame.IsChecked = byGame;
                PART_DayChartModePanel.IsEnabled = canUseByGame;
                string tip = canUseByGame ? null : disabledTooltip;
                PART_DayChartModePanel.ToolTip = tip;
                PART_DayChartTotal.ToolTip = tip;
                PART_DayChartByGame.ToolTip = tip;
            }
            finally
            {
                _dayChartModeSyncing = false;
            }
        }

        private void DayChartModeToggle_Click(object sender, RoutedEventArgs e)
        {
            if (_dayChartModeSyncing || PART_DayChartTotal == null || PART_DayChartByGame == null)
            {
                return;
            }

            ToggleButton clicked = sender as ToggleButton;
            if (clicked == null)
            {
                return;
            }

            _dayChartModeSyncing = true;
            try
            {
                if (clicked == PART_DayChartByGame)
                {
                    PART_DayChartByGame.IsChecked = true;
                    PART_DayChartTotal.IsChecked = false;
                }
                else
                {
                    PART_DayChartTotal.IsChecked = true;
                    PART_DayChartByGame.IsChecked = false;
                }
            }
            finally
            {
                _dayChartModeSyncing = false;
            }

            EventHandler handler = DayChartByGameChanged;
            if (handler != null)
            {
                handler(this, EventArgs.Empty);
            }
        }

        /// <summary>
        /// Week chart cumul: playtime only (+ week range in title when DatesPeriodes set).
        /// </summary>
        /// <param name="datesPeriodes">Week date ranges for the title subtitle; may be null.</param>
        public void BindWeekCumulTooltip(List<WeekStartEnd> datesPeriodes)
        {
            if (_weekCumulToolTip == null)
            {
                _weekCumulToolTip = new CustomerToolTipForTime();
            }

            _weekCumulToolTip.ShowIcon = false;
            _weekCumulToolTip.ShowLabel = false;
            _weekCumulToolTip.ShowTitle = true;
            _weekCumulToolTip.Mode = TextBlockWithIconMode.TextOnly;
            _weekCumulToolTip.ShowWeekPeriode = true;
            _weekCumulToolTip.DatesPeriodes = datesPeriodes ?? new List<WeekStartEnd>();
            PART_ChartByWeek.DataTooltip = _weekCumulToolTip;
        }

        /// <summary>
        /// Week chart by source: icon + name + playtime (multi-series).
        /// </summary>
        /// <param name="showIcon">Whether launcher icons are enabled.</param>
        /// <param name="modeComplet">Icon+text mode from settings.</param>
        /// <param name="datesPeriodes">Week date ranges for the title subtitle; may be null.</param>
        public void BindWeekSourcesTooltip(bool showIcon, TextBlockWithIconMode modeComplet, List<WeekStartEnd> datesPeriodes)
        {
            PART_ChartByWeek_ToolTip.ShowIcon = showIcon;
            PART_ChartByWeek_ToolTip.ShowTitle = true;
            PART_ChartByWeek_ToolTip.Mode = modeComplet;
            PART_ChartByWeek_ToolTip.ShowWeekPeriode = true;
            PART_ChartByWeek_ToolTip.DatesPeriodes = datesPeriodes ?? new List<WeekStartEnd>();
            PART_ChartByWeek.DataTooltip = PART_ChartByWeek_ToolTip;
        }

        /// <summary>
        /// Repositions the week card when total-by-store charts are hidden (Cumul playtime by store).
        /// Day stays left full-height; week expands upward into the freed right column.
        /// </summary>
        /// <param name="cumulPlaytimeStore">When true, week spans the right column; when false, restore XAML defaults.</param>
        public void ApplyCumulPlaytimeStoreLayout(bool cumulPlaytimeStore)
        {
            // Day: always left column, full height (XAML default).
            Grid.SetRow(PART_HoursByDayCard, 0);
            Grid.SetRowSpan(PART_HoursByDayCard, 3);
            Grid.SetColumn(PART_HoursByDayCard, 0);
            Grid.SetColumnSpan(PART_HoursByDayCard, 1);

            if (cumulPlaytimeStore)
            {
                Grid.SetRow(PART_HoursByWeekCard, 0);
                Grid.SetRowSpan(PART_HoursByWeekCard, 3);
                Grid.SetColumn(PART_HoursByWeekCard, 1);
                Grid.SetColumnSpan(PART_HoursByWeekCard, 1);
                Common.LogDebug("PeriodView: AggregateSources cumul layout (week expands into right column)");
            }
            else
            {
                Grid.SetRow(PART_TotalHoursCard, 0);
                Grid.SetRowSpan(PART_TotalHoursCard, 1);
                Grid.SetColumn(PART_TotalHoursCard, 1);
                Grid.SetColumnSpan(PART_TotalHoursCard, 1);

                Grid.SetRow(PART_HoursByWeekCard, 2);
                Grid.SetRowSpan(PART_HoursByWeekCard, 1);
                Grid.SetColumn(PART_HoursByWeekCard, 1);
                Grid.SetColumnSpan(PART_HoursByWeekCard, 1);
                Common.LogDebug("PeriodView: AggregateSources default layout restored");
            }
        }

        /// <summary>
        /// Marks the view as loaded after the first data bind (lazy gate).
        /// </summary>
        public void MarkLoaded()
        {
            HasBeenLoaded = true;
            IsStale = false;
            Common.LogDebug("PeriodView: AggregateSources MarkLoaded");
        }

        /// <summary>
        /// Marks charts stale so the next Sources selection reloads them.
        /// </summary>
        public void Invalidate()
        {
            if (HasBeenLoaded)
            {
                IsStale = true;
                Common.LogDebug("PeriodView: AggregateSources Invalidate");
            }
        }

        /// <summary>
        /// Whether a reload is required before showing Sources charts.
        /// </summary>
        public bool NeedsReload
        {
            get { return !HasBeenLoaded || IsStale; }
        }
    }
}
