using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using CommonPlayniteShared.Common;
using CommonPluginsControls.Controls;
using CommonPluginsShared;
using CommonPluginsShared.Collections;
using CommonPluginsShared.Controls;
using CommonPluginsShared.Interfaces;
using GameActivity.Models;
using GameActivity.Services;
using LiveCharts;
using LiveCharts.Wpf;
using Playnite.SDK;
using Playnite.SDK.Models;

namespace GameActivity.Controls
{
    /// <summary>
    /// User control providing charting functionality to visualize game activity logs,
    /// including CPU, GPU, RAM, FPS, FPS 1%/0.1% lows, temperatures, and power usage over time.
    /// </summary>
    public partial class PluginChartLog : PluginUserControlExtend
    {
        // ──────────────────────────────────────────────────────────────────────
        // Plugin database wiring
        // ──────────────────────────────────────────────────────────────────────

        private static readonly ILogger Logger = LogManager.GetLogger();

        private GameActivityDatabase PluginDatabase => GameActivity.PluginDatabase;
        protected override IPluginDatabase pluginDatabase => PluginDatabase;

        private PluginChartLogDataContext ControlDataContext = new PluginChartLogDataContext();
        protected override IDataContext controlDataContext
        {
            get => ControlDataContext;
            set => ControlDataContext = (PluginChartLogDataContext)value;
        }

        /// <summary>
        /// Total log entries available for the current session, updated after each render.
        /// Used by Next()/Prev() to clamp AxisVariator and by the nav bar to reflect boundary states.
        /// </summary>
        private int _totalDataPoints;

        /// <summary>
        /// Effective number of log entries rendered in the last chart build.
        /// Updated after each render to align Prev() clamping and NavBar_FirstClicked
        /// with the actual window slice size.
        /// </summary>
        private int _lastWindowSize;

        // ── LiveCharts series fields ───────────────────────────────────────────
        private LineSeries _cpuSeries;
        private LineSeries _gpuSeries;
        private LineSeries _ramSeries;
        private LineSeries _fpsSeries;
        private LineSeries _cpuTSeries;
        private LineSeries _gpuTSeries;
        private LineSeries _cpuPSeries;
        private LineSeries _gpuPSeries;
        private LineSeries _fps1PercentLowSeries;
        private LineSeries _fps0Point1PercentLowSeries;

        /// <summary>
        /// Above this many samples in the visible window, line markers are hidden for readability.
        /// </summary>
        private const int ChartLogPointMarkerMaxCount = 15;

        // ──────────────────────────────────────────────────────────────────────
        // Dependency properties
        // ──────────────────────────────────────────────────────────────────────

        #region Properties

        /// <summary>When true, disables LiveCharts entry animations.</summary>
        public bool DisableAnimations
        {
            get => (bool)GetValue(DisableAnimationsProperty);
            set => SetValue(DisableAnimationsProperty, value);
        }
        public static readonly DependencyProperty DisableAnimationsProperty =
            DependencyProperty.Register(
                nameof(DisableAnimations),
                typeof(bool),
                typeof(PluginChartLog),
                new FrameworkPropertyMetadata(true, ControlsPropertyChangedCallback)
            );

        /// <summary>When true, X-axis labels are rotated 160° to avoid overlap on dense charts.</summary>
        public bool LabelsRotation
        {
            get => (bool)GetValue(LabelsRotationProperty);
            set => SetValue(LabelsRotationProperty, value);
        }
        public static readonly DependencyProperty LabelsRotationProperty =
            DependencyProperty.Register(
                nameof(LabelsRotation),
                typeof(bool),
                typeof(PluginChartLog),
                new FrameworkPropertyMetadata(false, ControlsPropertyChangedCallback)
            );

        /// <summary>
        /// Maximum number of X-axis log entries rendered in one page.
        /// When 0, falls back to <c>PluginSettings.ChartLogCountAbscissa</c>.
        /// Registered as a real DP so that external XAML bindings and
        /// <see cref="ControlsPropertyChangedCallback"/> react to changes correctly.
        /// </summary>
        public int AxisLimit
        {
            get => (int)GetValue(AxisLimitProperty);
            set => SetValue(AxisLimitProperty, value);
        }
        public static readonly DependencyProperty AxisLimitProperty = DependencyProperty.Register(
            nameof(AxisLimit),
            typeof(int),
            typeof(PluginChartLog),
            new FrameworkPropertyMetadata(0, ControlsPropertyChangedCallback)
        );

        /// <summary>Selected session date used to filter the log data shown by the chart.</summary>
        public DateTime? DateSelected
        {
            get => (DateTime?)GetValue(DateSelectedProperty);
            set => SetValue(DateSelectedProperty, value);
        }
        public static readonly DependencyProperty DateSelectedProperty =
            DependencyProperty.Register(
                nameof(DateSelected),
                typeof(DateTime?),
                typeof(PluginChartLog),
                new FrameworkPropertyMetadata(null, ControlsPropertyChangedCallback)
            );

        /// <summary>Optional title injected into the chart header / tooltip.</summary>
        public string TitleChart
        {
            get => (string)GetValue(TitleChartProperty);
            set => SetValue(TitleChartProperty, value);
        }
        public static readonly DependencyProperty TitleChartProperty = DependencyProperty.Register(
            nameof(TitleChart),
            typeof(string),
            typeof(PluginChartLog),
            new FrameworkPropertyMetadata(string.Empty, ControlsPropertyChangedCallback)
        );

        /// <summary>
        /// Signed offset applied to the session window anchor.
        /// Negative values scroll toward older entries; 0 shows the most recent page.
        /// Modified by the nav bar buttons.
        /// </summary>
        public int AxisVariator
        {
            get => (int)GetValue(AxisVariatoryProperty);
            set => SetValue(AxisVariatoryProperty, value);
        }
        public static readonly DependencyProperty AxisVariatoryProperty =
            DependencyProperty.Register(
                nameof(AxisVariator),
                typeof(int),
                typeof(PluginChartLog),
                new FrameworkPropertyMetadata(0, ControlsPropertyChangedCallback)
            );

        // ── Sensor toggles ────────────────────────────────────────────────────

        /// <summary>Controls visibility of the CPU usage series.</summary>
        public bool DisplayCpu
        {
            get => (bool)GetValue(DisplayCpuProperty);
            set => SetValue(DisplayCpuProperty, value);
        }
        public static readonly DependencyProperty DisplayCpuProperty = DependencyProperty.Register(
            nameof(DisplayCpu),
            typeof(bool),
            typeof(PluginChartLog),
            new FrameworkPropertyMetadata(true, ControlsPropertyChangedCallback)
        );

        /// <summary>Controls visibility of the GPU usage series.</summary>
        public bool DisplayGpu
        {
            get => (bool)GetValue(DisplayGpuProperty);
            set => SetValue(DisplayGpuProperty, value);
        }
        public static readonly DependencyProperty DisplayGpuProperty = DependencyProperty.Register(
            nameof(DisplayGpu),
            typeof(bool),
            typeof(PluginChartLog),
            new FrameworkPropertyMetadata(true, ControlsPropertyChangedCallback)
        );

        /// <summary>Controls visibility of the RAM usage series.</summary>
        public bool DisplayRam
        {
            get => (bool)GetValue(DisplayRamProperty);
            set => SetValue(DisplayRamProperty, value);
        }
        public static readonly DependencyProperty DisplayRamProperty = DependencyProperty.Register(
            nameof(DisplayRam),
            typeof(bool),
            typeof(PluginChartLog),
            new FrameworkPropertyMetadata(true, ControlsPropertyChangedCallback)
        );

        /// <summary>Controls visibility of the FPS series.</summary>
        public bool DisplayFps
        {
            get => (bool)GetValue(DisplayFpsProperty);
            set => SetValue(DisplayFpsProperty, value);
        }
        public static readonly DependencyProperty DisplayFpsProperty = DependencyProperty.Register(
            nameof(DisplayFps),
            typeof(bool),
            typeof(PluginChartLog),
            new FrameworkPropertyMetadata(true, ControlsPropertyChangedCallback)
        );

        /// <summary>Controls visibility of the CPU temperature series.</summary>
        public bool DisplayCpuT
        {
            get => (bool)GetValue(DisplayCpuTProperty);
            set => SetValue(DisplayCpuTProperty, value);
        }
        public static readonly DependencyProperty DisplayCpuTProperty = DependencyProperty.Register(
            nameof(DisplayCpuT),
            typeof(bool),
            typeof(PluginChartLog),
            new FrameworkPropertyMetadata(false, ControlsPropertyChangedCallback)
        );

        /// <summary>Controls visibility of the GPU temperature series.</summary>
        public bool DisplayGpuT
        {
            get => (bool)GetValue(DisplayGpuTProperty);
            set => SetValue(DisplayGpuTProperty, value);
        }
        public static readonly DependencyProperty DisplayGpuTProperty = DependencyProperty.Register(
            nameof(DisplayGpuT),
            typeof(bool),
            typeof(PluginChartLog),
            new FrameworkPropertyMetadata(false, ControlsPropertyChangedCallback)
        );

        /// <summary>Controls visibility of the CPU power series.</summary>
        public bool DisplayCpuP
        {
            get => (bool)GetValue(DisplayCpuPProperty);
            set => SetValue(DisplayCpuPProperty, value);
        }
        public static readonly DependencyProperty DisplayCpuPProperty = DependencyProperty.Register(
            nameof(DisplayCpuP),
            typeof(bool),
            typeof(PluginChartLog),
            new FrameworkPropertyMetadata(false, ControlsPropertyChangedCallback)
        );

        /// <summary>Controls visibility of the GPU power series.</summary>
        public bool DisplayGpuP
        {
            get => (bool)GetValue(DisplayGpuPProperty);
            set => SetValue(DisplayGpuPProperty, value);
        }
        public static readonly DependencyProperty DisplayGpuPProperty = DependencyProperty.Register(
            nameof(DisplayGpuP),
            typeof(bool),
            typeof(PluginChartLog),
            new FrameworkPropertyMetadata(false, ControlsPropertyChangedCallback)
        );

        /// <summary>Controls visibility of the FPS 1% Low series.</summary>
        public bool DisplayFps1PercentLow
        {
            get => (bool)GetValue(DisplayFps1PercentLowProperty);
            set => SetValue(DisplayFps1PercentLowProperty, value);
        }
        public static readonly DependencyProperty DisplayFps1PercentLowProperty =
            DependencyProperty.Register(
                nameof(DisplayFps1PercentLow),
                typeof(bool),
                typeof(PluginChartLog),
                new FrameworkPropertyMetadata(false, ControlsPropertyChangedCallback)
            );

        /// <summary>Controls visibility of the FPS 0.1% Low series.</summary>
        public bool DisplayFps0Point1PercentLow
        {
            get => (bool)GetValue(DisplayFps0Point1PercentLowProperty);
            set => SetValue(DisplayFps0Point1PercentLowProperty, value);
        }
        public static readonly DependencyProperty DisplayFps0Point1PercentLowProperty =
            DependencyProperty.Register(
                nameof(DisplayFps0Point1PercentLow),
                typeof(bool),
                typeof(PluginChartLog),
                new FrameworkPropertyMetadata(false, ControlsPropertyChangedCallback)
            );

        /// <summary>
        /// When true: bypasses AxisVariator/limit pagination and renders the entire
        /// session dataset. Also forces all 10 series visible regardless of individual
        /// Display* flags. Driven by the nav bar toggle or by an external XAML binding.
        /// </summary>
        public bool ShowAllData
        {
            get => (bool)GetValue(ShowAllDataProperty);
            set => SetValue(ShowAllDataProperty, value);
        }
        public static readonly DependencyProperty ShowAllDataProperty = DependencyProperty.Register(
            nameof(ShowAllData),
            typeof(bool),
            typeof(PluginChartLog),
            new FrameworkPropertyMetadata(false, ControlsPropertyChangedCallback)
        );

        /// <summary>
        /// Shows or hides the <see cref="PluginChartNavBar"/> above the filter bar.
        /// Defaults to false so existing usages without a nav bar are unaffected.
        /// </summary>
        public bool ShowNavBar
        {
            get => (bool)GetValue(ShowNavBarProperty);
            set => SetValue(ShowNavBarProperty, value);
        }
        public static readonly DependencyProperty ShowNavBarProperty = DependencyProperty.Register(
            nameof(ShowNavBar),
            typeof(bool),
            typeof(PluginChartLog),
            new FrameworkPropertyMetadata(false, ControlsPropertyChangedCallback)
        );

        /// <summary>
        /// Number of items skipped by the PrevPage / NextPage nav bar buttons.
        /// Should match the effective abscissa limit (<see cref="AxisLimit"/> when set,
        /// otherwise <c>PluginSettings.ChartLogCountAbscissa</c>).
        /// When &lt;= 0, PrevPage/NextPage buttons are hidden in the nav bar.
        /// </summary>
        public int PageSize
        {
            get => (int)GetValue(PageSizeProperty);
            set => SetValue(PageSizeProperty, value);
        }
        public static readonly DependencyProperty PageSizeProperty = DependencyProperty.Register(
            nameof(PageSize),
            typeof(int),
            typeof(PluginChartLog),
            new FrameworkPropertyMetadata(0, ControlsPropertyChangedCallback)
        );

        #endregion

        // ──────────────────────────────────────────────────────────────────────
        // Constructor
        // ──────────────────────────────────────────────────────────────────────

        /// <summary>
        /// Initializes a new instance of the <see cref="PluginChartLog"/> class.
        /// Sets up the data context and event handlers, including tracking nav bar limit changes.
        /// </summary>
        public PluginChartLog()
        {
            AlwaysShow = true;
            InitializeComponent();
            ControlDataContext.SetControl(this);
            DataContext = ControlDataContext;
            Loaded += OnLoaded;
            Loaded += OnChartThemeLoaded;
            Unloaded += OnUnloaded;

            ControlDataContext.PropertyChanged += OnDataContextPropertyChanged;

            if (PART_NavBar != null)
            {
                // Observe AxisLimit on the nav bar directly — more reliable than RoutedEvents
                // because no XAML event wiring is required in the consumer's template.
                DependencyPropertyDescriptor
                    .FromProperty(PluginChartNavBar.AxisLimitProperty, typeof(PluginChartNavBar))
                    .AddValueChanged(PART_NavBar, OnNavBarAxisLimitChanged);

                PART_NavBar.AxisLimitReset += NavBar_AxisLimitReset;
            }
        }

        /// <summary>
        /// Applies optional <c>GameActivityChart*</c> brush overrides from a fullscreen theme host.
        /// </summary>
        private void OnChartThemeLoaded(object sender, RoutedEventArgs e)
        {
            ChartThemeBrushes.ApplyChartBrushOverrides(this, PART_ChartLogActivity);
        }

        /// <summary>
        /// Called when the control is unloaded from the visual tree.
        /// Detaches dependency property value changed listeners to prevent memory leaks.
        /// </summary>
        /// <param name="sender">The source of the event.</param>
        /// <param name="e">The event data.</param>
        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            Loaded -= OnChartThemeLoaded;

            if (PART_NavBar != null)
            {
                // Unsubscribe to prevent the descriptor from keeping a reference to this
                // control alive after it has been removed from the visual tree.
                DependencyPropertyDescriptor
                    .FromProperty(PluginChartNavBar.AxisLimitProperty, typeof(PluginChartNavBar))
                    .RemoveValueChanged(PART_NavBar, OnNavBarAxisLimitChanged);
            }
        }

        /// <summary>
        /// Handles the reset event from the navigation bar's axis limit.
        /// </summary>
        /// <param name="sender">The source of the event.</param>
        /// <param name="e">The event data.</param>
        private void NavBar_AxisLimitReset(object sender, RoutedEventArgs e)
        {
            ApplyAxisLimitFromNavBar();
        }

        /// <summary>
        /// Handles changes to the navigation bar's axis limit dependency property.
        /// </summary>
        /// <param name="sender">The source of the event.</param>
        /// <param name="e">The event data.</param>
        private void OnNavBarAxisLimitChanged(object sender, EventArgs e)
        {
            ApplyAxisLimitFromNavBar();
        }

        // ──────────────────────────────────────────────────────────────────────
        // Static event registration
        // ──────────────────────────────────────────────────────────────────────

        /// <summary>
        /// Attaches static plugin events for handling plugin settings and database item updates.
        /// Also loads the initial visibility state of sensor series.
        /// </summary>
        protected override void AttachStaticEvents()
        {
            base.AttachStaticEvents();

            AttachPluginEvents(
                PluginDatabase.PluginName,
                () =>
                {
                    PluginDatabase.PluginSettings.PropertyChanged += CreatePluginSettingsHandler();
                    PluginDatabase.DatabaseItemUpdated +=
                        CreateDatabaseItemUpdatedHandler<GameActivities>();
                    PluginDatabase.DatabaseItemCollectionChanged +=
                        CreateDatabaseCollectionChangedHandler<GameActivities>();

                    ApplySeriesVisibilityFromSettings();

                    // ShowAllData is not reset from plugin settings — it is owned by the
                    // nav bar toggle or by the caller's XAML binding.
                }
            );
        }

        /// <summary>
        /// Loads series visibility DPs from theme Appearance settings or from view-specific
        /// <c>ViewChartLogDisplay*</c> flags when <see cref="IgnoreSettings"/> is true.
        /// </summary>
        private void ApplySeriesVisibilityFromSettings()
        {
            var settings = PluginDatabase.PluginSettings;
            if (settings == null)
            {
                return;
            }

            if (IgnoreSettings)
            {
                DisplayCpu = settings.ViewChartLogDisplayCpu;
                DisplayGpu = settings.ViewChartLogDisplayGpu;
                DisplayRam = settings.ViewChartLogDisplayRam;
                DisplayFps = settings.ViewChartLogDisplayFps;
                DisplayCpuT = settings.ViewChartLogDisplayCpuT;
                DisplayGpuT = settings.ViewChartLogDisplayGpuT;
                DisplayCpuP = settings.ViewChartLogDisplayCpuP;
                DisplayGpuP = settings.ViewChartLogDisplayGpuP;
                DisplayFps1PercentLow = settings.ViewChartLogDisplayFps1PercentLow;
                DisplayFps0Point1PercentLow = settings.ViewChartLogDisplayFps0Point1PercentLow;
                return;
            }

            DisplayCpu = settings.DisplayCpu;
            DisplayGpu = settings.DisplayGpu;
            DisplayRam = settings.DisplayRam;
            DisplayFps = settings.DisplayFps;
            DisplayCpuT = false;
            DisplayGpuT = false;
            DisplayCpuP = false;
            DisplayGpuP = false;
            DisplayFps1PercentLow = false;
            DisplayFps0Point1PercentLow = false;
        }

        /// <summary>
        /// Persists current series visibility into view-specific settings when this control
        /// is used outside Appearance (IgnoreSettings). No-op for theme integration instances.
        /// </summary>
        private void PersistViewSeriesVisibility()
        {
            if (!IgnoreSettings)
            {
                return;
            }

            var settings = PluginDatabase.PluginSettings;
            if (settings == null)
            {
                Logger.Warn(
                    "[ChartLog][persist-series] PluginSettings is null — series visibility not saved"
                );
                return;
            }

            settings.ViewChartLogDisplayCpu = DisplayCpu;
            settings.ViewChartLogDisplayGpu = DisplayGpu;
            settings.ViewChartLogDisplayRam = DisplayRam;
            settings.ViewChartLogDisplayFps = DisplayFps;
            settings.ViewChartLogDisplayCpuT = DisplayCpuT;
            settings.ViewChartLogDisplayGpuT = DisplayGpuT;
            settings.ViewChartLogDisplayCpuP = DisplayCpuP;
            settings.ViewChartLogDisplayGpuP = DisplayGpuP;
            settings.ViewChartLogDisplayFps1PercentLow = DisplayFps1PercentLow;
            settings.ViewChartLogDisplayFps0Point1PercentLow = DisplayFps0Point1PercentLow;

            if (PluginDatabase.PersistSettingsAction == null)
            {
                Logger.Warn(
                    "[ChartLog][persist-series] PersistSettingsAction is null — preference not flushed to disk"
                );
                return;
            }

            PluginDatabase.PersistSettingsAction.Invoke();
            Common.LogDebug(
                $"[ChartLog][persist-series] cpu={DisplayCpu} gpu={DisplayGpu} ram={DisplayRam} fps={DisplayFps} "
                    + $"cpuT={DisplayCpuT} gpuT={DisplayGpuT} cpuP={DisplayCpuP} gpuP={DisplayGpuP} "
                    + $"fps1={DisplayFps1PercentLow} fps01={DisplayFps0Point1PercentLow}"
            );
        }

        // ── Filter bar slide animation triggered by UseControls changes ────────

        /// <summary>
        /// Animates the appearance or disappearance of the filter bar when the user toggles
        /// the UseControls setting.
        /// </summary>
        /// <param name="sender">The source of the event.</param>
        /// <param name="e">The property changed event data.</param>
        private void OnDataContextPropertyChanged(
            object sender,
            System.ComponentModel.PropertyChangedEventArgs e
        )
        {
            if (e.PropertyName != nameof(PluginChartLogDataContext.UseControls))
            {
                return;
            }

            string storyboardKey = ControlDataContext.UseControls
                ? "FilterBarShowAnimation"
                : "FilterBarHideAnimation";

            if (Resources[storyboardKey] is Storyboard storyboard)
            {
                storyboard.Begin(PART_FilterBar);
            }
        }

        // ──────────────────────────────────────────────────────────────────────
        // Default DataContext initialisation
        // ──────────────────────────────────────────────────────────────────────

        /// <summary>
        /// Sets the default data context for the chart, including axis visibility, controls,
        /// and series visibility flags based on plugin settings.
        /// </summary>
        public override void SetDefaultDataContext()
        {
            // Re-apply after IgnoreSettings may have been set post-ctor (object initializer / XAML).
            ApplySeriesVisibilityFromSettings();

            bool isActivated = PluginDatabase.PluginSettings.EnableIntegrationChartLog;
            double chartLogHeight = PluginDatabase.PluginSettings.ChartLogHeight;
            bool chartLogAxis = PluginDatabase.PluginSettings.ChartLogAxis;
            bool chartLogOrdinates = PluginDatabase.PluginSettings.ChartLogOrdinates;
            bool useControls = PluginDatabase.PluginSettings.UseControls;
            bool displayMoreData = PluginDatabase.PluginSettings.DisplayMoreData;
            bool chartLogShowAllData = PluginDatabase.PluginSettings.ChartLogShowAllData;

            if (IgnoreSettings)
            {
                isActivated = true;
                chartLogHeight = double.NaN;
                chartLogAxis = true;
                chartLogOrdinates = true;
                useControls = true;
                displayMoreData = true;
            }

            ControlDataContext.IsActivated = isActivated;
            // Keep DP and DataContext in sync so first render respects plugin setting.
            // Without this, SetData reads ShowAllData=false from DP and paginates,
            // while DataContext/toolbar already says "show all".
            ShowAllData = chartLogShowAllData;
            ControlDataContext.ShowAllData = chartLogShowAllData;
            ControlDataContext.ChartLogHeight = chartLogHeight;
            ControlDataContext.ChartLogAxis = chartLogAxis;
            ControlDataContext.ChartLogOrdinates = chartLogOrdinates;
            ControlDataContext.ChartLogVisibleEmpty = PluginDatabase.PluginSettings.ChartLogVisibleEmpty;
            ControlDataContext.UseControls = useControls;
            ControlDataContext.DisableAnimations = DisableAnimations;
            ControlDataContext.LabelsRotationValue = LabelsRotation ? 160d : 0d;
            ControlDataContext.DisplayMoreData = displayMoreData;

            ControlDataContext.DisplayCpu = DisplayCpu;
            ControlDataContext.DisplayGpu = DisplayGpu;
            ControlDataContext.DisplayRam = DisplayRam;
            ControlDataContext.DisplayFps = DisplayFps;
            ControlDataContext.DisplayCpuT = DisplayCpuT;
            ControlDataContext.DisplayGpuT = DisplayGpuT;
            ControlDataContext.DisplayCpuP = DisplayCpuP;
            ControlDataContext.DisplayGpuP = DisplayGpuP;
            ControlDataContext.DisplayFps1PercentLow = DisplayFps1PercentLow;
            ControlDataContext.DisplayFps0Point1PercentLow = DisplayFps0Point1PercentLow;

            // ── Nav bar defaults ───────────────────────────────────────────
            bool showNavBar = ShowNavBar;
            if (IgnoreSettings)
            {
                showNavBar = true;
            }

            ControlDataContext.ShowNavBar = showNavBar;
            ControlDataContext.NavLabel = string.Empty;

            // ── Resolve effective abscissa limit and push to nav bar ───────
            // Priority: explicit AxisLimit DP → plugin setting.
            int effectivePageSize =
                AxisLimit > 0 ? AxisLimit : PluginDatabase.PluginSettings.ChartLogCountAbscissa;

            ControlDataContext.PageSize = effectivePageSize;
            ControlDataContext.AxisLimit = AxisLimit;
            ControlDataContext.HasNoData = false;

            // Seed the nav bar AxisLimit so its AxisLimitDecrease button starts
            // with the correct floor check and tooltip text.
            if (PART_NavBar != null)
            {
                int defaultLimit =
                    AxisLimit > 0 ? AxisLimit : PluginDatabase.PluginSettings.ChartLogCountAbscissa;

                PART_NavBar.AxisLimitDefault = defaultLimit;
                PART_NavBar.AxisLimit = AxisLimit;
            }
            // ── End nav bar defaults ───────────────────────────────────────

            PART_ChartLogActivity.Series = null;
            PART_ChartLogActivityLabelsX.Labels = null;
            _totalDataPoints = 0;
            _lastWindowSize = 0;
        }

        // ──────────────────────────────────────────────────────────────────────
        // Data loading
        // ──────────────────────────────────────────────────────────────────────

        /// <summary>
        /// Invoked when the control receives new data context. Initiates async rendering of chart graphics.
        /// </summary>
        /// <param name="newContext">The newly selected game.</param>
        /// <param name="pluginGameData">The associated game activity data.</param>
        public override void SetData(Game newContext, PluginGameEntry pluginGameData)
        {
            GameActivities gameActivities = (GameActivities)pluginGameData;

            MustDisplay =
                !IgnoreSettings && !ControlDataContext.ChartLogVisibleEmpty
                    ? gameActivities.HasDataDetails()
                    : true;

            if (!MustDisplay)
            {
                return;
            }

            int limit =
                AxisLimit != 0 ? AxisLimit : PluginDatabase.PluginSettings.ChartLogCountAbscissa;

            // Capture all UI-thread DP values before entering the background thread.
            int axisVariator = AxisVariator;
            DateTime? dateSelected = DateSelected;
            string titleChart = TitleChart;
            bool showAllData = ShowAllData;

            ControlDataContext.ChartLogAxis = !ShowAllData;

            GetActivityForGamesLogGraphics(
                gameActivities,
                axisVariator,
                limit,
                dateSelected,
                titleChart,
                showAllData
            );
        }

        // ──────────────────────────────────────────────────────────────────────
        // Public navigation helpers
        // ──────────────────────────────────────────────────────────────────────

        #region Public methods

        /// <summary>Advances the session window forward by <paramref name="value"/> steps, clamped to 0.</summary>
        public void Next(int value = 1)
        {
            AxisVariator = Math.Min(0, AxisVariator + value);
        }

        /// <summary>
        /// Moves the session window backward by <paramref name="value"/> steps,
        /// clamped so the window never starts before the first log entry.
        /// </summary>
        public void Prev(int value = 1)
        {
            // _lastWindowSize reflects the actual rendered slice size.
            // Falls back to limit before the first render.
            int limit =
                AxisLimit > 0 ? AxisLimit : PluginDatabase.PluginSettings.ChartLogCountAbscissa;
            int windowSize = _lastWindowSize > 0 ? _lastWindowSize : limit;
            int minVariator = _totalDataPoints > windowSize ? -(_totalDataPoints - windowSize) : 0;
            AxisVariator = Math.Max(minVariator, AxisVariator - value);
        }

        #endregion

        // ──────────────────────────────────────────────────────────────────────
        // Nav bar event handlers
        // ──────────────────────────────────────────────────────────────────────

        #region Nav bar event handlers

        // Each handler translates a PluginChartNavBar RoutedEvent into a chart action.
        // Next() / Prev() modify AxisVariator, which triggers ControlsPropertyChangedCallback
        // → GameContextChanged → SetData — no explicit refresh call is needed there.

        /// <summary>
        /// Jumps to the first page (oldest possible window entries) by modifying the axis variator.
        /// </summary>
        /// <param name="sender">The source of the event.</param>
        /// <param name="e">The event data.</param>
        private void NavBar_FirstClicked(object sender, RoutedEventArgs e)
        {
            // Jump directly to the leftmost valid position using the last known window size,
            // so AxisVariator is never left at an arbitrary large negative value.
            int limit =
                AxisLimit > 0 ? AxisLimit : PluginDatabase.PluginSettings.ChartLogCountAbscissa;
            int windowSize = _lastWindowSize > 0 ? _lastWindowSize : limit;
            int minVariator = _totalDataPoints > windowSize ? -(_totalDataPoints - windowSize) : 0;
            AxisVariator = minVariator;
        }

        /// <summary>
        /// Moves the session window backward by a full page.
        /// </summary>
        /// <param name="sender">The source of the event.</param>
        /// <param name="e">The event data.</param>
        private void NavBar_PagePrevClicked(object sender, RoutedEventArgs e)
        {
            // Skip back by a full page. Delta resolved here — the nav bar carries
            // PageSize only for display/tooltip purposes.
            int pageSize =
                AxisLimit > 0 ? AxisLimit : PluginDatabase.PluginSettings.ChartLogCountAbscissa;
            Prev(pageSize);
        }

        /// <summary>
        /// Moves the session window backward by a single step.
        /// </summary>
        /// <param name="sender">The source of the event.</param>
        /// <param name="e">The event data.</param>
        private void NavBar_PrevClicked(object sender, RoutedEventArgs e)
        {
            Prev();
        }

        /// <summary>
        /// Toggles between the paginated view and showing the entire session dataset.
        /// </summary>
        /// <param name="sender">The source of the event.</param>
        /// <param name="e">The event data.</param>
        private void NavBar_ShowAllToggled(object sender, RoutedEventArgs e)
        {
            // Mirror the nav bar's new ShowAllData state into both the DP and the DataContext,
            // then trigger a full reload so the chart re-renders with the complete dataset
            // (or returns to the paginated view when ShowAllData is turned off).
            ShowAllData = PART_NavBar.ShowAllData;
            ControlDataContext.ShowAllData = ShowAllData;
            GameContextChanged(null, GameContext);
        }

        /// <summary>
        /// Moves the session window forward by a single step.
        /// </summary>
        /// <param name="sender">The source of the event.</param>
        /// <param name="e">The event data.</param>
        private void NavBar_NextClicked(object sender, RoutedEventArgs e)
        {
            Next();
        }

        /// <summary>
        /// Moves the session window forward by a full page.
        /// </summary>
        /// <param name="sender">The source of the event.</param>
        /// <param name="e">The event data.</param>
        private void NavBar_PageNextClicked(object sender, RoutedEventArgs e)
        {
            // Skip forward by a full page.
            int pageSize =
                AxisLimit > 0 ? AxisLimit : PluginDatabase.PluginSettings.ChartLogCountAbscissa;
            Next(pageSize);
        }

        /// <summary>
        /// Jumps to the most recent window entries by setting the axis variator to 0.
        /// </summary>
        /// <param name="sender">The source of the event.</param>
        /// <param name="e">The event data.</param>
        private void NavBar_LastClicked(object sender, RoutedEventArgs e)
        {
            // AxisVariator = 0 always shows the most recent window.
            AxisVariator = 0;
        }

        /// <summary>
        /// Reads the updated <see cref="PluginChartNavBar.AxisLimit"/> from the nav bar,
        /// pushes it into the control's own <see cref="AxisLimit"/> DP and refreshes
        /// <see cref="ControlDataContext.PageSize"/> so the nav bar tooltip stays accurate.
        /// </summary>
        /// <remarks>
        /// We cannot rely on ControlsPropertyChangedCallback to trigger the refresh here:
        /// if the nav bar AxisLimit and the local AxisLimit DP already hold the same integer
        /// value (e.g. both 0→1→1), WPF considers the DP unchanged and skips the callback.
        /// GameContextChanged is therefore called explicitly after every limit mutation.
        /// </remarks>
        private void ApplyAxisLimitFromNavBar()
        {
            int newLimit = PART_NavBar.AxisLimit;

            // Resolve effective page size before touching the DP so we can compare.
            int effectivePageSize =
                newLimit > 0 ? newLimit : PluginDatabase.PluginSettings.ChartLogCountAbscissa;

            // Update DataContext and nav bar PageSize regardless of whether AxisLimit changed.
            ControlDataContext.PageSize = effectivePageSize;
            ControlDataContext.AxisLimit = newLimit;
            PART_NavBar.PageSize = effectivePageSize;

            // Assign the DP. If the value is genuinely new this also fires
            // ControlsPropertyChangedCallback, but we call GameContextChanged
            // unconditionally below to handle the equal-value edge case.
            AxisLimit = newLimit;

            // Force chart refresh — SetData will pick up the new AxisLimit from the DP.
            GameContextChanged(null, GameContext);
        }

        #endregion

        // ──────────────────────────────────────────────────────────────────────
        // Chart data construction
        // ──────────────────────────────────────────────────────────────────────

        /// <summary>
        /// Builds and assigns the LiveCharts series collection for the current session window.
        /// Runs on a background thread; all chart assignments are marshalled via Dispatcher.
        /// </summary>
        /// <param name="gameActivities">The game activities data object containing session logs.</param>
        /// <param name="variateurLog">The signed offset applied to the session window anchor.</param>
        /// <param name="limit">The maximum number of logs to render in one page.</param>
        /// <param name="dateSelected">The selected session date to filter by, if any.</param>
        /// <param name="titleChart">An optional title for the chart.</param>
        /// <param name="showAll">
        /// When true: bypasses <see cref="AxisVariator"/> and <see cref="AxisLimit"/>
        /// and renders the complete dataset. All 10 series are forced visible.
        /// </param>
        public void GetActivityForGamesLogGraphics(
            GameActivities gameActivities,
            int variateurLog = 0,
            int limit = 10,
            DateTime? dateSelected = null,
            string titleChart = "",
            bool showAll = false
        )
        {
            System.Threading.Tasks.Task.Run(() =>
            {
#if DEBUG
                DebugTimer logTimer = new DebugTimer("PluginChartLog.GetActivityForGamesLogGraphics");
#endif
                try
                {
                    List<ActivityDetailsData> activitiesDetails =
                        gameActivities.GetSessionActivityDetails(dateSelected, titleChart);

                    if (activitiesDetails == null)
                    {
                        this.Dispatcher.BeginInvoke(
                            DispatcherPriority.Background,
                            new ThreadStart(
                                delegate
                                {
                                    ControlDataContext.HasNoData = true;
                                    PART_ChartLogActivity.Series = null;
                                    PART_ChartLogActivityLabelsX.Labels = null;
#if DEBUG
                                    logTimer.Stop("no data (null)");
#endif
                                }
                            )
                        );
                        return;
                    }

                    if (activitiesDetails.Count == 0)
                    {
                        this.Dispatcher.BeginInvoke(
                            DispatcherPriority.Background,
                            new ThreadStart(
                                delegate
                                {
                                    ControlDataContext.HasNoData = true;
                                    PART_ChartLogActivity.Series = null;
                                    PART_ChartLogActivityLabelsX.Labels = null;
#if DEBUG
                                    logTimer.Stop("no data (empty)");
#endif
                                }
                            )
                        );
                        return;
                    }

                    int totalDataPoints = activitiesDetails.Count;
                    _totalDataPoints = totalDataPoints;

                    string[] activityForGameLogLabels;
                    List<ActivityDetailsData> gameLogsDefinitive;

                    if (showAll)
                    {
                        // Pagination bypassed — render the entire dataset.
                        // AxisVariator is NOT touched so disabling ShowAllData restores
                        // the previous paginated window position.
                        gameLogsDefinitive = activitiesDetails;
                        activityForGameLogLabels = new string[activitiesDetails.Count];

                        for (int iLog = 0; iLog < activitiesDetails.Count; iLog++)
                        {
                            activityForGameLogLabels[iLog] = Convert
                                .ToDateTime(activitiesDetails[iLog].Datelog)
                                .ToLocalTime()
                                .ToString(Constants.TimeUiFormat);
                        }
                    }
                    else if (activitiesDetails.Count > limit)
                    {
                        int conteurEnd = activitiesDetails.Count + variateurLog;
                        int conteurStart = conteurEnd - limit;

                        // Clamp locally — never write back to AxisVariator from a builder.
                        // Writing to a DP from inside SetData re-fires ControlsPropertyChangedCallback
                        // → GameContextChanged → infinite render loop (visible as UI flickering).
                        if (conteurEnd > activitiesDetails.Count)
                        {
                            conteurEnd = activitiesDetails.Count;
                            conteurStart = conteurEnd - limit;
                        }

                        if (conteurStart < 0)
                        {
                            conteurStart = 0;
                            conteurEnd = limit;
                        }

                        activityForGameLogLabels = new string[limit];
                        gameLogsDefinitive = new List<ActivityDetailsData>(limit);

                        int labelIndex = 0;
                        for (int iLog = conteurStart; iLog < conteurEnd; iLog++)
                        {
                            gameLogsDefinitive.Add(activitiesDetails[iLog]);
                            activityForGameLogLabels[labelIndex++] = Convert
                                .ToDateTime(activitiesDetails[iLog].Datelog)
                                .ToLocalTime()
                                .ToString(Constants.TimeUiFormat);
                        }
                    }
                    else
                    {
                        gameLogsDefinitive = activitiesDetails;
                        activityForGameLogLabels = new string[activitiesDetails.Count];

                        for (int iLog = 0; iLog < activitiesDetails.Count; iLog++)
                        {
                            activityForGameLogLabels[iLog] = Convert
                                .ToDateTime(activitiesDetails[iLog].Datelog)
                                .ToLocalTime()
                                .ToString(Constants.TimeUiFormat);
                        }
                    }

                    ChartValues<double> cpuValues = new ChartValues<double>();
                    ChartValues<double> gpuValues = new ChartValues<double>();
                    ChartValues<double> ramValues = new ChartValues<double>();
                    ChartValues<double> fpsValues = new ChartValues<double>();
                    ChartValues<double> cpuTValues = new ChartValues<double>();
                    ChartValues<double> gpuTValues = new ChartValues<double>();
                    ChartValues<double> cpuPValues = new ChartValues<double>();
                    ChartValues<double> gpuPValues = new ChartValues<double>();
                    ChartValues<double> fps1PercentLowValues = new ChartValues<double>();
                    ChartValues<double> fps0Point1PercentLowValues = new ChartValues<double>();

                    foreach (ActivityDetailsData log in gameLogsDefinitive)
                    {
                        cpuValues.Add(log.CPU);
                        gpuValues.Add(log.GPU);
                        ramValues.Add(log.RAM);
                        fpsValues.Add(log.FPS);
                        cpuTValues.Add(log.CPUT);
                        gpuTValues.Add(log.GPUT);
                        cpuPValues.Add(log.CPUP);
                        gpuPValues.Add(log.GPUP);
                        fps1PercentLowValues.Add(log.FPS1PercentLow);
                        fps0Point1PercentLowValues.Add(log.FPS0Point1PercentLow);
                    }

                    this.Dispatcher.BeginInvoke(
                        DispatcherPriority.Background,
                        new ThreadStart(
                            delegate
                            {
#if DEBUG
                                logTimer.Step("UI bind start");
#endif
                                ControlDataContext.HasNoData = false;
                                Brush cpuBrush = ChartThemeBrushes.TryGet(
                                    this,
                                    "GameActivityCpuBrush",
                                    "#FF2979FF"
                                );
                                Brush gpuBrush = ChartThemeBrushes.TryGet(
                                    this,
                                    "GameActivityGpuBrush",
                                    "#FFFF5252"
                                );
                                Brush ramBrush = ChartThemeBrushes.TryGet(
                                    this,
                                    "GameActivityRamBrush",
                                    "#FFFFD740"
                                );
                                Brush fpsBrush = ChartThemeBrushes.TryGet(
                                    this,
                                    "GameActivityFpsBrush",
                                    "#FF69F0AE"
                                );
                                Brush cpuTBrush = ChartThemeBrushes.TryGet(
                                    this,
                                    "GameActivityCpuTBrush",
                                    "#FF82B1FF"
                                );
                                Brush gpuTBrush = ChartThemeBrushes.TryGet(
                                    this,
                                    "GameActivityGpuTBrush",
                                    "#FFFF8A80"
                                );
                                Brush cpuPBrush = ChartThemeBrushes.TryGet(
                                    this,
                                    "GameActivityCpuPBrush",
                                    "#FFBBDEFB"
                                );
                                Brush gpuPBrush = ChartThemeBrushes.TryGet(
                                    this,
                                    "GameActivityGpuPBrush",
                                    "#FFFFCDD2"
                                );
                                Brush fps1LowBrush = ChartThemeBrushes.TryGet(
                                    this,
                                    "GameActivityFps1PercentLowBrush",
                                    "#FF00BFA5"
                                );
                                Brush fps01LowBrush = ChartThemeBrushes.TryGet(
                                    this,
                                    "GameActivityFps0Point1PercentLowBrush",
                                    "#FF00E676"
                                );

                                _cpuSeries = new LineSeries
                                {
                                    Title =
                                        ResourceProvider.GetString("LOCGameActivityLabelCpu")
                                        + " (%)",
                                    Stroke = cpuBrush,
                                    Fill = Brushes.Transparent,
                                    StrokeThickness = 2,
                                    PointGeometrySize = 6,
                                    Values = cpuValues,
                                    ScalesYAt = 0,
                                };
                                _gpuSeries = new LineSeries
                                {
                                    Title =
                                        ResourceProvider.GetString("LOCGameActivityLabelGpu")
                                        + " (%)",
                                    Stroke = gpuBrush,
                                    Fill = Brushes.Transparent,
                                    StrokeThickness = 2,
                                    PointGeometrySize = 6,
                                    Values = gpuValues,
                                    ScalesYAt = 0,
                                };
                                _ramSeries = new LineSeries
                                {
                                    Title =
                                        ResourceProvider.GetString("LOCGameActivityLabelRam")
                                        + " (%)",
                                    Stroke = ramBrush,
                                    Fill = Brushes.Transparent,
                                    StrokeThickness = 2,
                                    PointGeometrySize = 6,
                                    Values = ramValues,
                                    ScalesYAt = 0,
                                };
                                _fpsSeries = new LineSeries
                                {
                                    Title = ResourceProvider.GetString("LOCGameActivityLabelFps"),
                                    Stroke = fpsBrush,
                                    Fill = Brushes.Transparent,
                                    StrokeThickness = 2,
                                    PointGeometrySize = 6,
                                    Values = fpsValues,
                                    ScalesYAt = 1,
                                };
                                _cpuTSeries = new LineSeries
                                {
                                    Title = ResourceProvider.GetString("LOCGameActivityLabelCpuT"),
                                    Stroke = cpuTBrush,
                                    Fill = Brushes.Transparent,
                                    StrokeThickness = 1.5,
                                    StrokeDashArray = new System.Windows.Media.DoubleCollection
                                    {
                                        4,
                                        2,
                                    },
                                    PointGeometrySize = 4,
                                    Values = cpuTValues,
                                    ScalesYAt = 1,
                                };
                                _gpuTSeries = new LineSeries
                                {
                                    Title = ResourceProvider.GetString("LOCGameActivityLabelGpuT"),
                                    Stroke = gpuTBrush,
                                    Fill = Brushes.Transparent,
                                    StrokeThickness = 1.5,
                                    StrokeDashArray = new System.Windows.Media.DoubleCollection
                                    {
                                        4,
                                        2,
                                    },
                                    PointGeometrySize = 4,
                                    Values = gpuTValues,
                                    ScalesYAt = 1,
                                };
                                _cpuPSeries = new LineSeries
                                {
                                    Title = ResourceProvider.GetString("LOCGameActivityLabelCpuP"),
                                    Stroke = cpuPBrush,
                                    Fill = Brushes.Transparent,
                                    StrokeThickness = 1.5,
                                    StrokeDashArray = new System.Windows.Media.DoubleCollection
                                    {
                                        2,
                                        2,
                                    },
                                    PointGeometrySize = 4,
                                    Values = cpuPValues,
                                    ScalesYAt = 1,
                                };
                                _gpuPSeries = new LineSeries
                                {
                                    Title = ResourceProvider.GetString("LOCGameActivityLabelGpuP"),
                                    Stroke = gpuPBrush,
                                    Fill = Brushes.Transparent,
                                    StrokeThickness = 1.5,
                                    StrokeDashArray = new System.Windows.Media.DoubleCollection
                                    {
                                        2,
                                        2,
                                    },
                                    PointGeometrySize = 4,
                                    Values = gpuPValues,
                                    ScalesYAt = 1,
                                };
                                _fps1PercentLowSeries = new LineSeries
                                {
                                    Title = ResourceProvider.GetString("LOCGameActivityFps1PercentLow"),
                                    Stroke = fps1LowBrush,
                                    Fill = Brushes.Transparent,
                                    StrokeThickness = 1.5,
                                    StrokeDashArray = new System.Windows.Media.DoubleCollection
                                    {
                                        6,
                                        2,
                                    },
                                    PointGeometrySize = 4,
                                    Values = fps1PercentLowValues,
                                    ScalesYAt = 1,
                                };
                                _fps0Point1PercentLowSeries = new LineSeries
                                {
                                    Title = ResourceProvider.GetString(
                                        "LOCGameActivityFps0Point1PercentLow"
                                    ),
                                    Stroke = fps01LowBrush,
                                    Fill = Brushes.Transparent,
                                    StrokeThickness = 1.5,
                                    StrokeDashArray = new System.Windows.Media.DoubleCollection
                                    {
                                        1,
                                        2,
                                    },
                                    PointGeometrySize = 4,
                                    Values = fps0Point1PercentLowValues,
                                    ScalesYAt = 1,
                                };

                                int visibleSampleCount = gameLogsDefinitive.Count;
                                if (visibleSampleCount > ChartLogPointMarkerMaxCount)
                                {
                                    ClearLineSeriesPointMarkers(
                                        _cpuSeries,
                                        _gpuSeries,
                                        _ramSeries,
                                        _fpsSeries,
                                        _cpuTSeries,
                                        _gpuTSeries,
                                        _cpuPSeries,
                                        _gpuPSeries,
                                        _fps1PercentLowSeries,
                                        _fps0Point1PercentLowSeries
                                    );
                                }

                                SeriesCollection series = new SeriesCollection
                                {
                                    _cpuSeries,
                                    _gpuSeries,
                                    _ramSeries,
                                    _fpsSeries,
                                    _cpuTSeries,
                                    _gpuTSeries,
                                    _cpuPSeries,
                                    _gpuPSeries,
                                    _fps1PercentLowSeries,
                                    _fps0Point1PercentLowSeries,
                                };

                                // Persist the effective window size for Prev() and NavBar_FirstClicked clamping.
                                _lastWindowSize = activityForGameLogLabels.Length;

                                if (PART_NavBar != null)
                                {
                                    // windowSize = effective number of log entries rendered in the current page.
                                    // CanGoPrev is true as long as there are entries to the left of the current window.
                                    int windowSize = _lastWindowSize;
                                    int minVariator =
                                        _totalDataPoints > windowSize
                                            ? -(_totalDataPoints - windowSize)
                                            : 0;

                                    PART_NavBar.AxisLimitMaximum = totalDataPoints;
                                    PART_NavBar.CanGoNext = AxisVariator < 0;
                                    PART_NavBar.CanGoPrev = AxisVariator > minVariator;
                                }

                                ControlDataContext.NavLabel = PluginChartNavBar.BuildRangeLabel(
                                    activityForGameLogLabels
                                );

                                PART_ChartLogActivity.Series = series;
                                PART_ChartLogActivityLabelsY.MinValue = 0;
                                PART_ChartLogActivityLabelsY.LabelFormatter = v =>
                                    v.ToString("N0") + "%";
                                PART_ChartLogActivityLabelsX.Labels = activityForGameLogLabels;

                                SetChartVisibility();
#if DEBUG
                                logTimer.Stop(string.Format(
                                    "bound points={0} total={1}",
                                    gameLogsDefinitive != null ? gameLogsDefinitive.Count : 0,
                                    totalDataPoints));
#endif
                            }
                        )
                    );
                }
                catch (Exception ex)
                {
                    Common.LogError(ex, false, true, PluginDatabase.PluginName);
#if DEBUG
                    logTimer.Stop("error");
#endif
                }
            });
        }

        // ──────────────────────────────────────────────────────────────────────
        // Chart series visibility
        // ──────────────────────────────────────────────────────────────────────

        #region Chart visibility

        /// <summary>Toggles CPU series visibility and persists view settings when applicable.</summary>
        public void ToggleCpu()
        {
            DisplayCpu = !DisplayCpu;
            PersistViewSeriesVisibility();
        }

        /// <summary>Toggles GPU series visibility and persists view settings when applicable.</summary>
        public void ToggleGpu()
        {
            DisplayGpu = !DisplayGpu;
            PersistViewSeriesVisibility();
        }

        /// <summary>Toggles RAM series visibility and persists view settings when applicable.</summary>
        public void ToggleRam()
        {
            DisplayRam = !DisplayRam;
            PersistViewSeriesVisibility();
        }

        /// <summary>Toggles FPS series visibility and persists view settings when applicable.</summary>
        public void ToggleFps()
        {
            DisplayFps = !DisplayFps;
            PersistViewSeriesVisibility();
        }

        /// <summary>Toggles CPU temperature series visibility and persists view settings when applicable.</summary>
        public void ToggleCpuT()
        {
            DisplayCpuT = !DisplayCpuT;
            PersistViewSeriesVisibility();
        }

        /// <summary>Toggles GPU temperature series visibility and persists view settings when applicable.</summary>
        public void ToggleGpuT()
        {
            DisplayGpuT = !DisplayGpuT;
            PersistViewSeriesVisibility();
        }

        /// <summary>Toggles CPU power series visibility and persists view settings when applicable.</summary>
        public void ToggleCpuP()
        {
            DisplayCpuP = !DisplayCpuP;
            PersistViewSeriesVisibility();
        }

        /// <summary>Toggles GPU power series visibility and persists view settings when applicable.</summary>
        public void ToggleGpuP()
        {
            DisplayGpuP = !DisplayGpuP;
            PersistViewSeriesVisibility();
        }

        /// <summary>Toggles FPS 1% Low series visibility and persists view settings when applicable.</summary>
        public void ToggleFps1PercentLow()
        {
            DisplayFps1PercentLow = !DisplayFps1PercentLow;
            PersistViewSeriesVisibility();
        }

        /// <summary>Toggles FPS 0.1% Low series visibility and persists view settings when applicable.</summary>
        public void ToggleFps0Point1PercentLow()
        {
            DisplayFps0Point1PercentLow = !DisplayFps0Point1PercentLow;
            PersistViewSeriesVisibility();
        }

        /// <summary>
        /// Applies visibility to all 10 series according to Display* flags.
        /// </summary>
        /// <param name="forceAllVisible">
        /// When true (ShowAllData mode), every series is forced to <see cref="Visibility.Visible"/> —
        /// the filter bar checkboxes are irrelevant because the caller wants a complete overview.
        /// </param>
        private void SetChartVisibility(bool forceAllVisible = false)
        {
            if (_cpuSeries != null)
            {
                _cpuSeries.Visibility =
                    (forceAllVisible || DisplayCpu) ? Visibility.Visible : Visibility.Collapsed;
            }
            if (_gpuSeries != null)
            {
                _gpuSeries.Visibility =
                    (forceAllVisible || DisplayGpu) ? Visibility.Visible : Visibility.Collapsed;
            }
            if (_ramSeries != null)
            {
                _ramSeries.Visibility =
                    (forceAllVisible || DisplayRam) ? Visibility.Visible : Visibility.Collapsed;
            }
            if (_fpsSeries != null)
            {
                _fpsSeries.Visibility =
                    (forceAllVisible || DisplayFps) ? Visibility.Visible : Visibility.Collapsed;
            }
            if (_cpuTSeries != null)
            {
                _cpuTSeries.Visibility =
                    (forceAllVisible || DisplayCpuT) ? Visibility.Visible : Visibility.Collapsed;
            }
            if (_gpuTSeries != null)
            {
                _gpuTSeries.Visibility =
                    (forceAllVisible || DisplayGpuT) ? Visibility.Visible : Visibility.Collapsed;
            }
            if (_cpuPSeries != null)
            {
                _cpuPSeries.Visibility =
                    (forceAllVisible || DisplayCpuP) ? Visibility.Visible : Visibility.Collapsed;
            }
            if (_gpuPSeries != null)
            {
                _gpuPSeries.Visibility =
                    (forceAllVisible || DisplayGpuP) ? Visibility.Visible : Visibility.Collapsed;
            }
            if (_fps1PercentLowSeries != null)
            {
                _fps1PercentLowSeries.Visibility =
                    (forceAllVisible || DisplayFps1PercentLow)
                        ? Visibility.Visible
                        : Visibility.Collapsed;
            }
            if (_fps0Point1PercentLowSeries != null)
            {
                _fps0Point1PercentLowSeries.Visibility =
                    (forceAllVisible || DisplayFps0Point1PercentLow)
                        ? Visibility.Visible
                        : Visibility.Collapsed;
            }
        }

        /// <summary>
        /// LiveCharts render tick — re-reads Display* flags each tick so that toggling a series
        /// on an already-rendered chart takes effect without a full data reload.
        /// </summary>
        /// <param name="sender">The source of the event.</param>
        private void PART_ChartLogActivity_UpdaterTick(object sender)
        {
            SetChartVisibility();
        }

        #endregion

        // ──────────────────────────────────────────────────────────────────────
        // Helpers
        // ──────────────────────────────────────────────────────────────────────

        /// <summary>
        /// Removes LiveCharts point geometries so only the stroke remains (denser charts).
        /// </summary>
        private static void ClearLineSeriesPointMarkers(params LineSeries[] series)
        {
            if (series == null)
            {
                return;
            }

            for (int i = 0; i < series.Length; i++)
            {
                LineSeries lineSeries = series[i];
                if (lineSeries != null)
                {
                    lineSeries.PointGeometry = null;
                }
            }
        }
    }

    // ──────────────────────────────────────────────────────────────────────────
    // DataContext
    // ──────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Observable ViewModel backing <see cref="PluginChartLog"/>.
    /// Commands are wired in <see cref="PluginChartLogDataContext()"/> via
    /// <see cref="SetControl"/>.
    /// </summary>
    public class PluginChartLogDataContext : ObservableObject, IDataContext
    {
        // ── Activation / layout ───────────────────────────────────────────────

        private bool _isActivated;

        /// <summary>Controls whether the chart control is visible.</summary>
        public bool IsActivated
        {
            get => _isActivated;
            set => SetValue(ref _isActivated, value);
        }

        private double _chartLogHeight;

        /// <summary>Explicit pixel height of the chart; <see cref="double.NaN"/> for auto-size.</summary>
        public double ChartLogHeight
        {
            get => _chartLogHeight;
            set => SetValue(ref _chartLogHeight, value);
        }

        private bool _chartLogAxis;

        /// <summary>When true, the X-axis labels strip is visible.</summary>
        public bool ChartLogAxis
        {
            get => _chartLogAxis;
            set => SetValue(ref _chartLogAxis, value);
        }

        private bool _chartLogOrdinates;

        /// <summary>When true, the Y-axis labels strip is visible.</summary>
        public bool ChartLogOrdinates
        {
            get => _chartLogOrdinates;
            set => SetValue(ref _chartLogOrdinates, value);
        }

        private bool _chartLogVisibleEmpty;

        /// <summary>When true, the chart placeholder is shown even when there is no data.</summary>
        public bool ChartLogVisibleEmpty
        {
            get => _chartLogVisibleEmpty;
            set => SetValue(ref _chartLogVisibleEmpty, value);
        }

        private bool _useControls;

        /// <summary>When true, the filter bar is expanded (slide animation triggered on change).</summary>
        public bool UseControls
        {
            get => _useControls;
            set => SetValue(ref _useControls, value);
        }

        // ── Chart options ─────────────────────────────────────────────────────

        private bool _disableAnimations = true;

        /// <summary>Mirrors <see cref="PluginChartLog.DisableAnimations"/>.</summary>
        public bool DisableAnimations
        {
            get => _disableAnimations;
            set => SetValue(ref _disableAnimations, value);
        }

        private double _labelsRotationValue;

        /// <summary>Rotation angle applied to X-axis labels (0 or 160 degrees).</summary>
        public double LabelsRotationValue
        {
            get => _labelsRotationValue;
            set => SetValue(ref _labelsRotationValue, value);
        }

        // ── Sensor display flags ──────────────────────────────────────────────

        private bool _displayCpu;

        /// <summary>Mirror of <see cref="PluginChartLog.DisplayCpu"/> — drives CPU series Visibility.</summary>
        public bool DisplayCpu
        {
            get => _displayCpu;
            set => SetValue(ref _displayCpu, value);
        }

        private bool _displayGpu;

        /// <summary>Mirror of <see cref="PluginChartLog.DisplayGpu"/> — drives GPU series Visibility.</summary>
        public bool DisplayGpu
        {
            get => _displayGpu;
            set => SetValue(ref _displayGpu, value);
        }

        private bool _displayRam;

        /// <summary>Mirror of <see cref="PluginChartLog.DisplayRam"/> — drives RAM series Visibility.</summary>
        public bool DisplayRam
        {
            get => _displayRam;
            set => SetValue(ref _displayRam, value);
        }

        private bool _displayFps;

        /// <summary>Mirror of <see cref="PluginChartLog.DisplayFps"/> — drives FPS series Visibility.</summary>
        public bool DisplayFps
        {
            get => _displayFps;
            set => SetValue(ref _displayFps, value);
        }

        private bool _displayMoreData;

        /// <summary>
        /// When true, the extended sensor group (CpuT, GpuT, CpuP, GpuP, FPS 1% / 0.1% Low) toggle buttons are shown.
        /// </summary>
        public bool DisplayMoreData
        {
            get => _displayMoreData;
            set => SetValue(ref _displayMoreData, value);
        }

        private bool _displayCpuT;

        /// <summary>Mirror of <see cref="PluginChartLog.DisplayCpuT"/>.</summary>
        public bool DisplayCpuT
        {
            get => _displayCpuT;
            set => SetValue(ref _displayCpuT, value);
        }

        private bool _displayGpuT;

        /// <summary>Mirror of <see cref="PluginChartLog.DisplayGpuT"/>.</summary>
        public bool DisplayGpuT
        {
            get => _displayGpuT;
            set => SetValue(ref _displayGpuT, value);
        }

        private bool _displayCpuP;

        /// <summary>Mirror of <see cref="PluginChartLog.DisplayCpuP"/>.</summary>
        public bool DisplayCpuP
        {
            get => _displayCpuP;
            set => SetValue(ref _displayCpuP, value);
        }

        private bool _displayGpuP;

        /// <summary>Mirror of <see cref="PluginChartLog.DisplayGpuP"/>.</summary>
        public bool DisplayGpuP
        {
            get => _displayGpuP;
            set => SetValue(ref _displayGpuP, value);
        }

        private bool _displayFps1PercentLow;

        /// <summary>Mirror of <see cref="PluginChartLog.DisplayFps1PercentLow"/>.</summary>
        public bool DisplayFps1PercentLow
        {
            get => _displayFps1PercentLow;
            set => SetValue(ref _displayFps1PercentLow, value);
        }

        private bool _displayFps0Point1PercentLow;

        /// <summary>Mirror of <see cref="PluginChartLog.DisplayFps0Point1PercentLow"/>.</summary>
        public bool DisplayFps0Point1PercentLow
        {
            get => _displayFps0Point1PercentLow;
            set => SetValue(ref _displayFps0Point1PercentLow, value);
        }

        // ── ShowAllData ────────────────────────────────────────────────────────

        private bool _showAllData;

        /// <summary>
        /// Mirror of <see cref="PluginChartLog.ShowAllData"/> DP.
        /// Written by <see cref="PluginChartLog.SetDefaultDataContext"/> (reset to false)
        /// and by <see cref="PluginChartLog.NavBar_ShowAllToggled"/>.
        /// Read by XAML bindings (e.g. to disable filter bar checkboxes in ShowAllData mode).
        /// </summary>
        public bool ShowAllData
        {
            get => _showAllData;
            set => SetValue(ref _showAllData, value);
        }

        // ── Nav bar state ─────────────────────────────────────────────────────

        private bool _showNavBar;

        /// <summary>Drives <see cref="PluginChartNavBar.ShowNavBar"/> binding in XAML.</summary>
        public bool ShowNavBar
        {
            get => _showNavBar;
            set => SetValue(ref _showNavBar, value);
        }

        private string _navLabel = string.Empty;

        /// <summary>
        /// Badge text shown on the right of the nav bar representing the visible X-axis time range.
        /// Format: "first – last" using the current UI culture (e.g. "14:00 – 17:30").
        /// Reset to <see cref="string.Empty"/> on every game context change.
        /// </summary>
        public string NavLabel
        {
            get => _navLabel;
            set => SetValue(ref _navLabel, value);
        }

        private int _pageSize;

        /// <summary>
        /// Mirror of the effective chart abscissa limit pushed by <see cref="PluginChartLog.SetDefaultDataContext"/>.
        /// Bound to <see cref="PluginChartNavBar.PageSize"/> so the nav bar can show/hide
        /// PrevPage/NextPage buttons and build their tooltips.
        /// </summary>
        public int PageSize
        {
            get => _pageSize;
            set => SetValue(ref _pageSize, value);
        }

        private int _axisLimit;

        /// <summary>
        /// Mirror of <see cref="PluginChartLog.AxisLimit"/>.
        /// Kept in sync by <see cref="PluginChartLog.SetDefaultDataContext"/> and
        /// <see cref="PluginChartLog.ApplyAxisLimitFromNavBar"/> so XAML bindings can
        /// display or react to the current limit.
        /// </summary>
        public int AxisLimit
        {
            get => _axisLimit;
            set => SetValue(ref _axisLimit, value);
        }

        private bool _hasNoData;

        /// <summary>
        /// Indicates whether the current selection has any log data to render.
        /// Used by XAML to display an empty-state message over the chart area.
        /// </summary>
        public bool HasNoData
        {
            get => _hasNoData;
            set => SetValue(ref _hasNoData, value);
        }

        // ── RelayCommands ─────────────────────────────────────────────────────

        /// <summary>Bound to the CPU toggle button in the filter bar.</summary>
        public RelayCommand CmdToggleCpu { get; }

        /// <summary>Bound to the GPU toggle button in the filter bar.</summary>
        public RelayCommand CmdToggleGpu { get; }

        /// <summary>Bound to the RAM toggle button in the filter bar.</summary>
        public RelayCommand CmdToggleRam { get; }

        /// <summary>Bound to the FPS toggle button in the filter bar.</summary>
        public RelayCommand CmdToggleFps { get; }

        /// <summary>Bound to the CPU temperature toggle button in the filter bar.</summary>
        public RelayCommand CmdToggleCpuT { get; }

        /// <summary>Bound to the GPU temperature toggle button in the filter bar.</summary>
        public RelayCommand CmdToggleGpuT { get; }

        /// <summary>Bound to the CPU power toggle button in the filter bar.</summary>
        public RelayCommand CmdToggleCpuP { get; }

        /// <summary>Bound to the GPU power toggle button in the filter bar.</summary>
        public RelayCommand CmdToggleGpuP { get; }

        /// <summary>Bound to the FPS 1% Low toggle in the filter bar.</summary>
        public RelayCommand CmdToggleFps1PercentLow { get; }

        /// <summary>Bound to the FPS 0.1% Low toggle in the filter bar.</summary>
        public RelayCommand CmdToggleFps0Point1PercentLow { get; }

        /// <summary>
        /// Initializes a new instance of the <see cref="PluginChartLogDataContext"/> class.
        /// Wires up commands for toggling sensor series visibility.
        /// </summary>
        public PluginChartLogDataContext()
        {
            // Commands delegate to the control instance set via SetControl.
            // Using null-conditional on _control guards against designer-time instantiation
            // where SetControl is never called.
            CmdToggleCpu = new RelayCommand(() => _control?.ToggleCpu());
            CmdToggleGpu = new RelayCommand(() => _control?.ToggleGpu());
            CmdToggleRam = new RelayCommand(() => _control?.ToggleRam());
            CmdToggleFps = new RelayCommand(() => _control?.ToggleFps());
            CmdToggleCpuT = new RelayCommand(() => _control?.ToggleCpuT());
            CmdToggleGpuT = new RelayCommand(() => _control?.ToggleGpuT());
            CmdToggleCpuP = new RelayCommand(() => _control?.ToggleCpuP());
            CmdToggleGpuP = new RelayCommand(() => _control?.ToggleGpuP());
            CmdToggleFps1PercentLow = new RelayCommand(() => _control?.ToggleFps1PercentLow());
            CmdToggleFps0Point1PercentLow = new RelayCommand(
                () => _control?.ToggleFps0Point1PercentLow()
            );
        }

        private PluginChartLog _control;

        /// <summary>
        /// Wires command delegates to the owning <see cref="PluginChartLog"/> instance.
        /// Must be called from <see cref="PluginChartLog"/>'s constructor before any command fires.
        /// </summary>
        /// <param name="control">The plugin chart log control instance.</param>
        public void SetControl(PluginChartLog control)
        {
            _control = control;
        }
    }
}
