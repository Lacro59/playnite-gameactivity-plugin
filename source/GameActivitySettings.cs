using CommonPluginsShared;
using CommonPluginsShared.Extensions;
using CommonPluginsShared.Interfaces;
using CommonPluginsShared.Plugins;
using GameActivity.Models;
using GameActivity.Services.HardwareMonitoring.Models;
using GameActivity.Services.HardwareMonitoring.Providers;
using MoreLinq;
using Playnite.SDK;
using Playnite.SDK.Data;
using Playnite.SDK.Models;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Media;
using System.Windows.Media;

namespace GameActivity
{
    internal static class BrushCache
    {
        private static readonly BrushConverter Converter = new BrushConverter();
        private static readonly Dictionary<string, Brush> Cache = new Dictionary<string, Brush>();

        /// <summary>Returns a frozen <see cref="SolidColorBrush"/> for <paramref name="hex"/>, creating it only once.</summary>
        internal static Brush FromHex(string hex)
        {
            if (!Cache.TryGetValue(hex, out Brush brush))
            {
                brush = (Brush)Converter.ConvertFromString(hex);
                brush.Freeze(); // Safe cross-thread use
                Cache[hex] = brush;
            }
            return brush;
        }
    }

    /// <summary>
    /// Typical relative cost of a single raw metrics read for settings UI badges (not measured at runtime).
    /// </summary>
    internal enum MonitoringProviderReadLatencyTier
    {
        Fast,
        Medium,
        Slow
    }

    /// <summary>
    /// Maps each monitoring provider to a latency tier for the settings view coloured pills.
    /// </summary>
    internal static class MonitoringProviderReadLatencyHints
    {
        public static MonitoringProviderReadLatencyTier GetTier(string providerKey, GameActivitySettings settings)
        {
            if (string.IsNullOrEmpty(providerKey))
            {
                return MonitoringProviderReadLatencyTier.Fast;
            }

            switch (providerKey)
            {
                case "WMI":
                    return MonitoringProviderReadLatencyTier.Slow;
                case "PerformanceCounter":
                    return MonitoringProviderReadLatencyTier.Medium;
                case "LibreHardware":
                    if (settings != null && settings.WithRemoteServerWeb)
                    {
                        return MonitoringProviderReadLatencyTier.Medium;
                    }

                    return MonitoringProviderReadLatencyTier.Fast;
                case "HWiNFOSharedMemory":
                case "HWiNFOGadget":
                    return MonitoringProviderReadLatencyTier.Medium;
                case "RivaTuner":
                case "MsiAfterburner":
                    return MonitoringProviderReadLatencyTier.Fast;
                default:
                    return MonitoringProviderReadLatencyTier.Fast;
            }
        }

        public static Brush GetTierBrush(MonitoringProviderReadLatencyTier tier)
        {
            switch (tier)
            {
                case MonitoringProviderReadLatencyTier.Slow:
                    return BrushCache.FromHex("#c0392b");
                case MonitoringProviderReadLatencyTier.Medium:
                    return BrushCache.FromHex("#f39c12");
                default:
                    return BrushCache.FromHex("#27ae60");
            }
        }

        public static string GetTierShortLabel(MonitoringProviderReadLatencyTier tier)
        {
            switch (tier)
            {
                case MonitoringProviderReadLatencyTier.Slow:
                    return ResourceProvider.GetString("LOCGameActivityProviderLatencySlow") ?? "Slow";
                case MonitoringProviderReadLatencyTier.Medium:
                    return ResourceProvider.GetString("LOCGameActivityProviderLatencyMedium") ?? "Medium";
                default:
                    return ResourceProvider.GetString("LOCGameActivityProviderLatencyFast") ?? "Fast";
            }
        }

        public static string GetToolTip(string providerKey, GameActivitySettings settings)
        {
            switch (providerKey)
            {
                case "WMI":
                    return ResourceProvider.GetString("LOCGameActivityProviderLatencyTipWmi")
                        ?? "WMI queries are typically the slowest (multiple WMI calls).";
                case "PerformanceCounter":
                    return ResourceProvider.GetString("LOCGameActivityProviderLatencyTipPerformanceCounter")
                        ?? "Performance counters use brief multi-sample averaging.";
                case "LibreHardware":
                    if (settings != null && settings.WithRemoteServerWeb)
                    {
                        return ResourceProvider.GetString("LOCGameActivityProviderLatencyTipLibreRemote")
                            ?? "Remote LibreHardware web server adds network latency.";
                    }

                    return ResourceProvider.GetString("LOCGameActivityProviderLatencyTipLibreLocal")
                        ?? "Local LibreHardware Monitor HTTP is usually fast.";
                case "HWiNFOSharedMemory":
                    return ResourceProvider.GetString("LOCGameActivityProviderLatencyTipHwinfoShared")
                        ?? "HWiNFO shared memory depends on the external app and sensor layout.";
                case "HWiNFOGadget":
                    return ResourceProvider.GetString("LOCGameActivityProviderLatencyTipHwinfoGadget")
                        ?? "HWiNFO gadget index reads depend on the external app.";
                case "RivaTuner":
                    return ResourceProvider.GetString("LOCGameActivityProviderLatencyTipRivaTuner")
                        ?? "RTSS shared memory is typically very fast.";
                case "MsiAfterburner":
                    return ResourceProvider.GetString("LOCGameActivityProviderLatencyTipMsiAfterburner")
                        ?? "MSI Afterburner MAHM shared memory is typically very fast.";
                default:
                    return string.Empty;
            }
        }
    }

    /// <summary>
    /// Persisted settings for the GameActivity plugin.
    /// All properties without <see cref="DontSerializeAttribute"/> are written to disk by Playnite.
    /// </summary>
    public class GameActivitySettings : PluginSettings
    {
        #region UI Integration

        /// <summary>Whether column order in the list view is persisted between sessions.</summary>
        public bool SaveColumnOrder { get; set; } = false;

        /// <summary>When true, Merge Sessions combo boxes list newest sessions first.</summary>
        public bool MergeSessionsSortDescending { get; set; } = true;

        /// <summary>Show the activity button in the top panel header.</summary>
        public bool EnableIntegrationButtonHeader { get; set; } = false;

        /// <summary>Show the activity button in the sidebar.</summary>
        public bool EnableIntegrationButtonSide { get; set; } = true;

        private bool _enableIntegrationButton = true;
        /// <summary>Show the activity button inside game details.</summary>
        public bool EnableIntegrationButton
        {
            get => _enableIntegrationButton;
            set => SetValue(ref _enableIntegrationButton, value);
        }

        private bool _enableIntegrationButtonDetails = false;
        /// <summary>Show extra detail controls alongside the activity button.</summary>
        public bool EnableIntegrationButtonDetails
        {
            get => _enableIntegrationButtonDetails;
            set => SetValue(ref _enableIntegrationButtonDetails, value);
        }

        #endregion

        #region Chart Display

        private bool _enableIntegrationChartTime = true;
        /// <summary>Display the playtime chart in the game details panel.</summary>
        public bool EnableIntegrationChartTime
        {
            get => _enableIntegrationChartTime;
            set => SetValue(ref _enableIntegrationChartTime, value);
        }

        /// <summary>Truncate long session labels on the time axis.</summary>
        public bool ChartTimeTruncate { get; set; } = true;

        public bool ChartTimeShowAllData { get; set; } = false;

        /// <summary>Show the time chart even when there is no session data.</summary>
        public bool ChartTimeVisibleEmpty { get; set; } = true;

        /// <summary>Height in pixels of the time chart.</summary>
        public double ChartTimeHeight { get; set; } = 120;

        /// <summary>Show the X axis on the time chart.</summary>
        public bool ChartTimeAxis { get; set; } = true;

        /// <summary>Show Y-axis ordinate labels on the time chart.</summary>
        public bool ChartTimeOrdinates { get; set; } = true;

        /// <summary>Number of X-axis data points visible on the time chart.</summary>
        public int ChartTimeCountAbscissa { get; set; } = 11;

        private bool _enableIntegrationChartLog = true;
        /// <summary>Display the hardware-log chart in the game details panel.</summary>
        public bool EnableIntegrationChartLog
        {
            get => _enableIntegrationChartLog;
            set => SetValue(ref _enableIntegrationChartLog, value);
        }

        /// <summary>Show the log chart even when there is no data.</summary>
        public bool ChartLogVisibleEmpty { get; set; } = true;

        public bool ChartLogShowAllData { get; set; } = true;

        /// <summary>Height in pixels of the log chart.</summary>
        public double ChartLogHeight { get; set; } = 120;

        /// <summary>Show the X axis on the log chart.</summary>
        public bool ChartLogAxis { get; set; } = true;

        /// <summary>Show Y-axis ordinate labels on the log chart.</summary>
        public bool ChartLogOrdinates { get; set; } = true;

        /// <summary>Number of X-axis data points visible on the log chart.</summary>
        public int ChartLogCountAbscissa { get; set; } = 11;

        /// <summary>Show interactive controls (zoom, filter) on the charts.</summary>
        public bool UseControls { get; set; } = true;

        /// <summary>Include CPU usage series in the log chart.</summary>
        public bool DisplayCpu { get; set; } = true;

        /// <summary>Include GPU usage series in the log chart.</summary>
        public bool DisplayGpu { get; set; } = true;

        /// <summary>Include RAM usage series in the log chart.</summary>
        public bool DisplayRam { get; set; } = true;

        /// <summary>Include FPS series in the log chart.</summary>
        public bool DisplayFps { get; set; } = true;

        /// <summary>Include CPU / GPU temp and CPU / GPU power</summary>
        public bool DisplayMoreData { get; set; } = false;

        #endregion

        #region Chart Log — View window series (IgnoreSettings)

        // Separate from Appearance theme flags (DisplayCpu…). Used by PluginChartLog when IgnoreSettings is true
        // (GameActivityView / ViewSingle / Backup). Defaults match DependencyProperty defaults on the control.

        /// <summary>View chart: CPU usage series visibility.</summary>
        public bool ViewChartLogDisplayCpu { get; set; } = true;

        /// <summary>View chart: GPU usage series visibility.</summary>
        public bool ViewChartLogDisplayGpu { get; set; } = true;

        /// <summary>View chart: RAM usage series visibility.</summary>
        public bool ViewChartLogDisplayRam { get; set; } = true;

        /// <summary>View chart: FPS series visibility.</summary>
        public bool ViewChartLogDisplayFps { get; set; } = true;

        /// <summary>View chart: CPU temperature series visibility.</summary>
        public bool ViewChartLogDisplayCpuT { get; set; } = false;

        /// <summary>View chart: GPU temperature series visibility.</summary>
        public bool ViewChartLogDisplayGpuT { get; set; } = false;

        /// <summary>View chart: CPU power series visibility.</summary>
        public bool ViewChartLogDisplayCpuP { get; set; } = false;

        /// <summary>View chart: GPU power series visibility.</summary>
        public bool ViewChartLogDisplayGpuP { get; set; } = false;

        /// <summary>View chart: FPS 1% Low series visibility.</summary>
        public bool ViewChartLogDisplayFps1PercentLow { get; set; } = false;

        /// <summary>View chart: FPS 0.1% Low series visibility.</summary>
        public bool ViewChartLogDisplayFps0Point1PercentLow { get; set; } = false;

        #endregion

        #region Visual Customization

        /// <summary>Show store/platform launcher icons in the list view.</summary>
        public bool ShowLauncherIcons { get; set; } = true;

        /// <summary>Icon display mode: 0 = none, 1 = icon, 2 = text.</summary>
        public int ModeStoreIcon { get; set; } = 1;

        /// <summary>Per-store / per-platform colour mappings used in the charts.</summary>
        public List<StoreColor> StoreColors { get; set; } = new List<StoreColor>();

        /// <summary>Default accent colour for chart series that have no store mapping.</summary>
        public SolidColorBrush ChartColors { get; set; } =
            (SolidColorBrush)BrushCache.FromHex("#2195f2");

        /// <summary>
        /// Sources day chart mode: false = single Total series; true = stacked by game (Top N + Others).
        /// Dense periods (&gt; 62 days) always render Total regardless of this value.
        /// </summary>
        public bool DayChartByGame { get; set; } = false;

        /// <summary>
        /// Day chart by-game: minimum share of period playtime (0–100 %) to keep a named series.
        /// Applied only when more than 10 games; remaining named series are still capped at Top 10.
        /// 0 disables the percent filter (Top 10 only).
        /// </summary>
        public int DayChartOthersMinPercent { get; set; } = 5;

        #endregion

        #region Session Management

        /// <summary>Add each session's playtime on top of the existing total instead of replacing it.</summary>
        public bool CumulPlaytimeSession { get; set; } = false;

        private bool _cumulPlaytimeStore = false;
        /// <summary>Cumulate playtime from store data into the session total.</summary>
        public bool CumulPlaytimeStore
        {
            get => _cumulPlaytimeStore;
            set => SetValue(ref _cumulPlaytimeStore, value);
        }

        /// <summary>Subtract PlayState paused time from the recorded session duration.</summary>
        public bool SubstPlayStateTime { get; set; } = false;

        /// <summary>
        /// When true, exclude Playnite hidden games from GameActivity stats UI (lists, charts, totals).
        /// Does not stop session tracking; use the exclude-tracking tag for that.
        /// </summary>
        public bool HideHiddenGames { get; set; } = true;

        /// <summary>Discard sessions that are shorter than <see cref="IgnoreSessionTime"/>.</summary>
        public bool IgnoreSession { get; set; } = false;

        /// <summary>Minimum session length in seconds before a session is recorded.</summary>
        public int IgnoreSessionTime { get; set; } = 120;

        /// <summary>
        /// Playnite game ids hidden from the data consistency / mismatch screen.
        /// Does not affect session tracking; use the exclude-tracking tag for that.
        /// </summary>
        public List<Guid> IgnoredMismatchGameIds { get; set; } = new List<Guid>();

        #endregion

        #region Hardware Monitoring — General

        private bool _enableLogging;

        /// <summary>Enable hardware metrics logging during gameplay.</summary>
        public bool EnableLogging
        {
            get => _enableLogging;
            set
            {
                SetValue(ref _enableLogging, value);
                OnPropertyChanged(nameof(IsHardwareProvidersUiEnabled));
            }
        }

        /// <summary>How often metrics are sampled, in minutes.</summary>
        public int TimeIntervalLogging { get; set; } = 5;

        /// <summary>
        /// Provider selection strategy.
        /// <c>0</c> = Automatic (try all in order); <c>1</c> = Manual (use only the explicitly enabled provider).
        /// </summary>
        public int MonitoringMode { get; set; } = 0;

        /// <summary>How many consecutive read failures trigger a fall-back to the next provider.</summary>
        public int MaxFailuresBeforeFallback { get; set; } = 5;

        /// <summary>How long (ms) a metrics snapshot is considered fresh before the provider is queried again.</summary>
        public int MetricsCacheDurationMs { get; set; } = 500;

        #endregion

        #region Hardware Monitoring — Providers

        // ── RivaTuner Statistics Server ───────────────────────────────────────
        /// <summary>Use RTSS as the FPS data source.</summary>
        public bool UseRivaTuner { get; set; } = false;

        // ── LibreHardware Monitor ─────────────────────────────────────────────
        /// <summary>Use LibreHardwareMonitor for comprehensive CPU/GPU/RAM data.</summary>
        public bool UseLibreHardware { get; set; } = false;

        private bool _withRemoteServerWeb = true;

        /// <summary>
        /// Connect to a remote LibreHardware web server instead of the local instance.
        /// Not persisted — reset to <c>true</c> on every load.
        /// </summary>
        [DontSerialize]
        public bool WithRemoteServerWeb
        {
            get => _withRemoteServerWeb;
            set => SetValue(ref _withRemoteServerWeb, value);
        }

        /// <summary>IP address (or hostname) of the remote LibreHardware server.</summary>
        public string IpRemoteServerWeb { get; set; } = string.Empty;

        // ── HWiNFO ────────────────────────────────────────────────────────────
        /// <summary>Use HWiNFO shared-memory as the data source.</summary>
        public bool UseHWiNFOSharedMemory { get; set; } = false;

        /// <summary>Use the HWiNFO Gadget registry method instead of shared memory.</summary>
        public bool UseHWiNFOGadget { get; set; } = false;

        // Shared-memory sensor identifiers
        /// <summary>HWiNFO shared-memory sensor ID for FPS.</summary>
        public string HWiNFO_fps_sensorsID { get; set; } = string.Empty;
        /// <summary>HWiNFO shared-memory element ID for FPS.</summary>
        public string HWiNFO_fps_elementID { get; set; } = string.Empty;
        /// <summary>HWiNFO shared-memory sensor instance (<c>dwSensorInst</c>) for FPS; optional.</summary>
        public string HWiNFO_fps_instanceID { get; set; } = string.Empty;
        /// <summary>HWiNFO shared-memory sensor ID for Framerate 1% Low.</summary>
        public string HWiNFO_fps1PercentLow_sensorsID { get; set; } = string.Empty;
        /// <summary>HWiNFO shared-memory element ID for Framerate 1% Low.</summary>
        public string HWiNFO_fps1PercentLow_elementID { get; set; } = string.Empty;
        /// <summary>HWiNFO shared-memory sensor instance for Framerate 1% Low; optional.</summary>
        public string HWiNFO_fps1PercentLow_instanceID { get; set; } = string.Empty;
        /// <summary>HWiNFO shared-memory sensor ID for Framerate 0.1% Low.</summary>
        public string HWiNFO_fps0Point1PercentLow_sensorsID { get; set; } = string.Empty;
        /// <summary>HWiNFO shared-memory element ID for Framerate 0.1% Low.</summary>
        public string HWiNFO_fps0Point1PercentLow_elementID { get; set; } = string.Empty;
        /// <summary>HWiNFO shared-memory sensor instance for Framerate 0.1% Low; optional.</summary>
        public string HWiNFO_fps0Point1PercentLow_instanceID { get; set; } = string.Empty;

        /// <summary>HWiNFO shared-memory sensor ID for CPU usage.</summary>
        public string HWiNFO_cpu_sensorsID { get; set; } = string.Empty;
        /// <summary>HWiNFO shared-memory element ID for CPU usage.</summary>
        public string HWiNFO_cpu_elementID { get; set; } = string.Empty;
        /// <summary>HWiNFO shared-memory sensor instance for CPU usage; optional.</summary>
        public string HWiNFO_cpu_instanceID { get; set; } = string.Empty;
        /// <summary>HWiNFO shared-memory sensor ID for CPU temperature.</summary>
        public string HWiNFO_cpuT_sensorsID { get; set; } = string.Empty;
        /// <summary>HWiNFO shared-memory element ID for CPU temperature.</summary>
        public string HWiNFO_cpuT_elementID { get; set; } = string.Empty;
        /// <summary>HWiNFO shared-memory sensor instance for CPU temperature; optional.</summary>
        public string HWiNFO_cpuT_instanceID { get; set; } = string.Empty;
        /// <summary>HWiNFO shared-memory sensor ID for CPU power.</summary>
        public string HWiNFO_cpuP_sensorsID { get; set; } = string.Empty;
        /// <summary>HWiNFO shared-memory element ID for CPU power.</summary>
        public string HWiNFO_cpuP_elementID { get; set; } = string.Empty;
        /// <summary>HWiNFO shared-memory sensor instance for CPU power; optional.</summary>
        public string HWiNFO_cpuP_instanceID { get; set; } = string.Empty;

        /// <summary>HWiNFO shared-memory sensor ID for GPU load.</summary>
        public string HWiNFO_gpu_sensorsID { get; set; } = string.Empty;
        /// <summary>HWiNFO shared-memory element ID for GPU load.</summary>
        public string HWiNFO_gpu_elementID { get; set; } = string.Empty;
        /// <summary>HWiNFO shared-memory sensor instance for GPU load; optional (multi-GPU).</summary>
        public string HWiNFO_gpu_instanceID { get; set; } = string.Empty;
        /// <summary>HWiNFO shared-memory sensor ID for GPU temperature.</summary>
        public string HWiNFO_gpuT_sensorsID { get; set; } = string.Empty;
        /// <summary>HWiNFO shared-memory element ID for GPU temperature.</summary>
        public string HWiNFO_gpuT_elementID { get; set; } = string.Empty;
        /// <summary>HWiNFO shared-memory sensor instance for GPU temperature; optional (multi-GPU).</summary>
        public string HWiNFO_gpuT_instanceID { get; set; } = string.Empty;
        /// <summary>HWiNFO shared-memory sensor ID for GPU power.</summary>
        public string HWiNFO_gpuP_sensorsID { get; set; } = string.Empty;
        /// <summary>HWiNFO shared-memory element ID for GPU power.</summary>
        public string HWiNFO_gpuP_elementID { get; set; } = string.Empty;
        /// <summary>HWiNFO shared-memory sensor instance for GPU power; optional (multi-GPU).</summary>
        public string HWiNFO_gpuP_instanceID { get; set; } = string.Empty;

        /// <summary>HWiNFO shared-memory sensor ID for RAM usage.</summary>
        public string HWiNFO_ram_sensorsID { get; set; } = string.Empty;
        /// <summary>HWiNFO shared-memory element ID for RAM usage.</summary>
        public string HWiNFO_ram_elementID { get; set; } = string.Empty;
        /// <summary>HWiNFO shared-memory sensor instance for RAM usage; optional.</summary>
        public string HWiNFO_ram_instanceID { get; set; } = string.Empty;

        // Gadget (registry) sensor indices
        /// <summary>Registry index for FPS (Gadget mode).</summary>
        public long HWiNFO_fps_index { get; set; } = 0;
        /// <summary>Registry index for Framerate 1% Low (Gadget mode).</summary>
        public long HWiNFO_fps1PercentLow_index { get; set; } = 0;
        /// <summary>Registry index for Framerate 0.1% Low (Gadget mode).</summary>
        public long HWiNFO_fps0Point1PercentLow_index { get; set; } = 0;

        /// <summary>Registry index for CPU usage (Gadget mode).</summary>
        public long HWiNFO_cpu_index { get; set; } = 0;
        /// <summary>Registry index for CPU temperature (Gadget mode).</summary>
        public long HWiNFO_cpuT_index { get; set; } = 0;
        /// <summary>Registry index for CPU power (Gadget mode).</summary>
        public long HWiNFO_cpuP_index { get; set; } = 0;

        /// <summary>Registry index for GPU load (Gadget mode).</summary>
        public long HWiNFO_gpu_index { get; set; } = 0;
        /// <summary>Registry index for GPU temperature (Gadget mode).</summary>
        public long HWiNFO_gpuT_index { get; set; } = 0;
        /// <summary>Registry index for GPU power (Gadget mode).</summary>
        public long HWiNFO_gpuP_index { get; set; } = 0;

        /// <summary>Registry index for RAM usage (Gadget mode).</summary>
        public long HWiNFO_ram_index { get; set; } = 0;

        // ── MSI Afterburner ───────────────────────────────────────────────────
        /// <summary>Use MSI Afterburner as a data source (legacy — prefer RivaTuner).</summary>
        public bool UseMsiAfterburner { get; set; } = false;

        /// <summary>MAHM <c>szSrcName</c> for FPS. Empty = default <c>Framerate</c>.</summary>
        public string MsiAfterburnerSensorFramerate { get; set; } = string.Empty;

        /// <summary>MAHM source name for Framerate 1% Low. Empty = default English <c>Framerate 1% Low</c>.</summary>
        public string MsiAfterburnerSensorFramerate1PercentLow { get; set; } = string.Empty;

        /// <summary>MAHM source name for Framerate 0.1% Low. Empty = default English <c>Framerate 0.1% Low</c>.</summary>
        public string MsiAfterburnerSensorFramerate0Point1PercentLow { get; set; } = string.Empty;

        /// <summary>MAHM source name for CPU usage %. Empty = default <c>CPU usage</c>.</summary>
        public string MsiAfterburnerSensorCpuUsage { get; set; } = string.Empty;
        /// <summary>MAHM source name for CPU temperature. Empty = default <c>CPU temperature</c>.</summary>
        public string MsiAfterburnerSensorCpuTemperature { get; set; } = string.Empty;
        /// <summary>MAHM source name for CPU power. Empty = default <c>CPU power</c>.</summary>
        public string MsiAfterburnerSensorCpuPower { get; set; } = string.Empty;
        /// <summary>MAHM source name for GPU usage % (e.g. <c>GPU2 usage</c>). Empty = default <c>GPU usage</c>.</summary>
        public string MsiAfterburnerSensorGpuUsage { get; set; } = string.Empty;
        /// <summary>MAHM source name for GPU temperature. Empty = default <c>GPU temperature</c>.</summary>
        public string MsiAfterburnerSensorGpuTemperature { get; set; } = string.Empty;
        /// <summary>MAHM source name for GPU power. Empty = default <c>GPU power</c>.</summary>
        public string MsiAfterburnerSensorGpuPower { get; set; } = string.Empty;
        /// <summary>MAHM source name for RAM usage. Empty = default <c>RAM usage</c>.</summary>
        public string MsiAfterburnerSensorRamUsage { get; set; } = string.Empty;

        // ── Built-in Windows providers ────────────────────────────────────────
        /// <summary>Use Windows Management Instrumentation for hardware data.</summary>
        public bool UseWMI { get; set; } = true;

        /// <summary>Use Windows Performance Counters for hardware data.</summary>
        public bool UsePerformanceCounter { get; set; } = true;

        #endregion

        #region Performance Warnings

        /// <summary>Enable in-game pop-up warnings when thresholds are exceeded.</summary>
        public bool EnableWarning { get; set; } = false;

        /// <summary>Warn when FPS drops below this value. <c>0</c> = disabled.</summary>
        public int MinFps { get; set; } = 0;

        /// <summary>Warn when CPU temperature exceeds this value in °C. <c>0</c> = disabled.</summary>
        public int MaxCpuTemp { get; set; } = 0;

        /// <summary>Warn when GPU temperature exceeds this value in °C. <c>0</c> = disabled.</summary>
        public int MaxGpuTemp { get; set; } = 0;

        /// <summary>Warn when CPU usage exceeds this percentage. <c>0</c> = disabled.</summary>
        public int MaxCpuUsage { get; set; } = 0;

        /// <summary>Warn when GPU usage exceeds this percentage. <c>0</c> = disabled.</summary>
        public int MaxGpuUsage { get; set; } = 0;

        /// <summary>Warn when RAM usage exceeds this percentage. <c>0</c> = disabled.</summary>
        public int MaxRamUsage { get; set; } = 0;

        /// <summary>Warn when CPU power exceeds this value in watts. <c>0</c> = disabled.</summary>
        public int MaxCpuPower { get; set; } = 0;

        /// <summary>Warn when GPU power exceeds this value in watts. <c>0</c> = disabled.</summary>
        public int MaxGpuPower { get; set; } = 0;

        /// <summary>
        /// True when at least one chart warm-color threshold is configured (&gt; 0).
        /// Independent of <see cref="EnableWarning"/> (in-game pop-ups).
        /// </summary>
        public bool HasActiveChartThresholdIndicators =>
            MinFps > 0
            || MaxCpuTemp > 0
            || MaxGpuTemp > 0
            || MaxCpuUsage > 0
            || MaxGpuUsage > 0
            || MaxRamUsage > 0
            || MaxCpuPower > 0
            || MaxGpuPower > 0;

        #endregion

        #region In-game alarm (live toast / sound)

        private bool _enableAlarm;

        /// <summary>Enable live in-game alarm checks (independent of session logging).</summary>
        public bool EnableAlarm
        {
            get => _enableAlarm;
            set
            {
                SetValue(ref _enableAlarm, value);
                OnPropertyChanged(nameof(IsHardwareProvidersUiEnabled));
            }
        }

        /// <summary>
        /// Whether hardware provider settings should be editable (session logging and/or in-game alarm need the monitor).
        /// </summary>
        [DontSerialize]
        public bool IsHardwareProvidersUiEnabled => EnableLogging || EnableAlarm;

        /// <summary>How often alarm thresholds are evaluated, in minutes (minimum 1).</summary>
        public int TimeIntervalAlarm { get; set; } = 5;

        /// <summary>Show an in-game toast when alarm thresholds are breached.</summary>
        public bool EnableAlarmToast { get; set; } = true;

        /// <summary>Play a system sound when alarm thresholds are breached.</summary>
        public bool EnableAlarmSound { get; set; } = true;

        /// <summary>
        /// Toast screen corner: <c>0</c> bottom-right, <c>1</c> bottom-left,
        /// <c>2</c> top-right, <c>3</c> top-left.
        /// </summary>
        public int AlarmToastCorner { get; set; } = 0;

        /// <summary>How long the toast stays visible, in seconds.</summary>
        public int AlarmToastDurationSeconds { get; set; } = 5;

        /// <summary>Toast opacity percentage (<c>1</c>–<c>100</c>).</summary>
        public int AlarmToastOpacityPercent { get; set; } = 95;

        #endregion

        #region Session Backup

        private bool _autoBackupEnabled = true;
        /// <summary>When true, a session archive may be created on Playnite startup according to <see cref="AutoBackupFrequency"/>.</summary>
        public bool AutoBackupEnabled
        {
            get => _autoBackupEnabled;
            set => SetValue(ref _autoBackupEnabled, value);
        }

        private SessionBackupFrequency _autoBackupFrequency = SessionBackupFrequency.OnceAWeek;
        /// <summary>Cadence of automatic startup archives. Default is <see cref="SessionBackupFrequency.OnceAWeek"/>.</summary>
        public SessionBackupFrequency AutoBackupFrequency
        {
            get => _autoBackupFrequency;
            set => SetValue(ref _autoBackupFrequency, value);
        }

        private int _autoBackupMaxCount = 5;
        /// <summary>
        /// Maximum number of retained ZIP archives per retention group.
        /// Startup and manual archives share one group; pre-restore snapshots are counted separately.
        /// Values below 1 are treated as 1.
        /// </summary>
        public int AutoBackupMaxCount
        {
            get => _autoBackupMaxCount < 1 ? 1 : _autoBackupMaxCount;
            set => SetValue(ref _autoBackupMaxCount, value < 1 ? 1 : value);
        }

        private string _autoBackupDirectory = string.Empty;
        /// <summary>
        /// Optional custom folder for ZIP archives.
        /// Empty or whitespace uses the default <c>Backups</c> folder under the plugin user data path.
        /// Relative paths are resolved under the plugin user data folder.
        /// </summary>
        public string AutoBackupDirectory
        {
            get => _autoBackupDirectory ?? string.Empty;
            set => SetValue(ref _autoBackupDirectory, value ?? string.Empty);
        }

        /// <summary>UTC timestamp of the last successful automatic or manual session archive.</summary>
        public DateTime AutoBackupLastDateUtc { get; set; } = DateTime.MinValue;

        private bool _applyRestoreToPlaynite = false;
        /// <summary>
        /// When true, a selective restore also writes Playnite <c>Playtime</c>, <c>PlayCount</c> and <c>LastActivity</c>.
        /// Default is false to avoid double-counting Playnite playtime.
        /// </summary>
        public bool ApplyRestoreToPlaynite
        {
            get => _applyRestoreToPlaynite;
            set => SetValue(ref _applyRestoreToPlaynite, value);
        }

        #endregion

        #region Analysis & Statistics

        /// <summary>Number of days used as the time-grouping window for the playtime chart.</summary>
        public int VariatorTime { get; set; } = 7;

        /// <summary>Number of sessions shown per page in the log chart.</summary>
        public int VariatorLog { get; set; } = 4;

        /// <summary>Number of weeks considered "recent" in the activity summary.</summary>
        public int RecentActivityWeek { get; set; } = 2;

        #endregion

        #region Custom Game Actions

        /// <summary>
        /// Per-game custom launch actions keyed by game ID.
        /// Each game can have multiple named actions.
        /// </summary>
        public Dictionary<Guid, List<string>> CustomGameActions { get; set; } = new Dictionary<Guid, List<string>>();

        #endregion

        #region Non-Serialized UI State

        private bool _hasDataLog = false;
        /// <summary><c>true</c> when the currently selected game has at least one hardware log entry.</summary>
        [DontSerialize]
        public bool HasDataLog
        {
            get => _hasDataLog;
            set => SetValue(ref _hasDataLog, value);
        }

        private string _lastDateSession = string.Empty;
        /// <summary>Date of the last recorded session (display string).</summary>
        [DontSerialize]
        public string LastDateSession
        {
            get => _lastDateSession;
            set => SetValue(ref _lastDateSession, value);
        }

        private string _lastDateTimeSession = string.Empty;
        /// <summary>Date and time of the last recorded session (display string).</summary>
        [DontSerialize]
        public string LastDateTimeSession
        {
            get => _lastDateTimeSession;
            set => SetValue(ref _lastDateTimeSession, value);
        }

        private string _lastPlaytimeSession = string.Empty;
        /// <summary>Formatted duration of the last recorded session.</summary>
        [DontSerialize]
        public string LastPlaytimeSession
        {
            get => _lastPlaytimeSession;
            set => SetValue(ref _lastPlaytimeSession, value);
        }

        private int _avgFpsAllSession = 0;
        /// <summary>Average FPS across all recorded sessions for the selected game.</summary>
        [DontSerialize]
        public int AvgFpsAllSession
        {
            get => _avgFpsAllSession;
            set => SetValue(ref _avgFpsAllSession, value);
        }

        private string _recentActivity = string.Empty;
        /// <summary>Formatted recent-activity summary string shown in the UI.</summary>
        [DontSerialize]
        public string RecentActivity
        {
            get => _recentActivity;
            set => SetValue(ref _recentActivity, value);
        }

        #endregion

        #region Computed Properties

        /// <summary>
        /// <c>true</c> when logging is enabled AND at least one hardware provider is active.
        /// Used by <see cref="GameActivitySettingsViewModel.VerifySettings"/> to catch misconfiguration.
        /// </summary>
        [DontSerialize]
        public bool HasAnyMonitoringProviderEnabled =>
            EnableLogging && (
                UseMsiAfterburner ||
                UseRivaTuner ||
                UseLibreHardware ||
                UseHWiNFOSharedMemory ||
                UseHWiNFOGadget ||
                UseWMI ||
                UsePerformanceCounter
            );

        /// <summary>
        /// <c>true</c> when the active HWiNFO method has at least one sensor identifier configured.
        /// </summary>
        [DontSerialize]
        public bool IsHWiNFOConfigured
        {
            get
            {
                if (UseHWiNFOGadget)
                {
                    return HWiNFO_fps_index > 0 ||
                           HWiNFO_fps1PercentLow_index > 0 ||
                           HWiNFO_fps0Point1PercentLow_index > 0 ||
                           HWiNFO_gpu_index > 0 ||
                           HWiNFO_cpu_index > 0 ||
                           HWiNFO_ram_index > 0;
                }
                if (UseHWiNFOSharedMemory)
                {
                    return !string.IsNullOrEmpty(HWiNFO_fps_sensorsID) ||
                           !string.IsNullOrEmpty(HWiNFO_fps1PercentLow_sensorsID) ||
                           !string.IsNullOrEmpty(HWiNFO_fps0Point1PercentLow_sensorsID) ||
                           !string.IsNullOrEmpty(HWiNFO_gpu_sensorsID) ||
                           !string.IsNullOrEmpty(HWiNFO_cpu_sensorsID) ||
                           !string.IsNullOrEmpty(HWiNFO_ram_sensorsID);
                }
                return false;
            }
        }

        #endregion
    }

    /// <summary>
    /// Playnite settings ViewModel for the GameActivity plugin.
    /// Handles the edit lifecycle (BeginEdit / CancelEdit / EndEdit / VerifySettings)
    /// and orchestrates store-colour initialisation.
    /// </summary>
    public class GameActivitySettingsViewModel : PluginSettingsViewModel, IPluginSettingsViewModel
	{
        private readonly GameActivity _plugin;

        private GameActivitySettings _editingClone;

        private readonly ObservableCollection<MahmSensorListEntry> _msiAfterburnerMahmSensorEntries = new ObservableCollection<MahmSensorListEntry>();

        private GameActivitySettings _settings;

        private GameActivitySettings _latencySubscriptionTarget;

        /// <summary>The live settings object bound to the settings UI.</summary>
        public GameActivitySettings Settings
        {
            get => _settings;
            set
            {
                if (ReferenceEquals(_settings, value))
                {
                    return;
                }

                DetachSettingsLatencyHandler();
                SetValue(ref _settings, value);
                AttachSettingsLatencyHandler();
                NotifyMonitoringProviderLatencyPillProperties();
            }
        }

		IPluginSettings IPluginSettingsViewModel.Settings => Settings;

        /// <summary>MAHM monitoring rows for MSI Afterburner sensor pickers (display line includes hardware / units).</summary>
        public ObservableCollection<MahmSensorListEntry> MsiAfterburnerMahmSensorEntries
        {
            get { return _msiAfterburnerMahmSensorEntries; }
        }

        /// <summary>Reloads <see cref="MsiAfterburnerMahmSensorEntries"/> from MAHM shared memory.</summary>
        public RelayCommand RefreshMsiAfterburnerMahmSensorsCommand { get; private set; }

        /// <summary>Shows a sample in-game alarm toast (and optional sound) from the settings UI.</summary>
        public RelayCommand PreviewAlarmCommand { get; private set; }

		/// <summary>
		/// Loads persisted settings (or creates defaults) and applies backward-compatibility patches.
		/// </summary>
		/// <param name="plugin">The owning plugin instance — required for Save/Load.</param>
		public GameActivitySettingsViewModel(GameActivity plugin)
        {
            _plugin = plugin ?? throw new ArgumentNullException("plugin");
            Settings = plugin.LoadPluginSettings<GameActivitySettings>() ?? new GameActivitySettings();
            SanitizeStoreColors(Settings);
            SanitizeIgnoredMismatchGameIds(Settings);
            RefreshMsiAfterburnerMahmSensorsCommand = new RelayCommand(RefreshMsiAfterburnerMahmSensors);
            PreviewAlarmCommand = new RelayCommand(PreviewAlarm);
        }

        /// <summary>
        /// Fires a sample toast using the current (possibly unsaved) appearance settings.
        /// Plays a system sound when <see cref="GameActivitySettings.EnableAlarmSound"/> is on.
        /// </summary>
        private void PreviewAlarm()
        {
            try
            {
                GameActivitySettings settings = Settings;
                if (settings == null)
                {
                    return;
                }

                WarningData sample = CreatePreviewWarning();
                _plugin.GameActivityMonitoring?.AlarmToastService?.Show(sample, null, settings);

                if (settings.EnableAlarmSound)
                {
                    SystemSounds.Exclamation.Play();
                }

                LogManager.GetLogger().Info(
                    $"PreviewAlarm - Toast:true Sound:{settings.EnableAlarmSound} Corner:{settings.AlarmToastCorner} Duration:{settings.AlarmToastDurationSeconds}s Opacity:{settings.AlarmToastOpacityPercent}%");
            }
            catch (Exception ex)
            {
                Common.LogError(ex, false, true, GameActivity.PluginName);
            }
        }

        /// <summary>
        /// Builds a synthetic warm-sensor snapshot for the settings preview toast.
        /// </summary>
        private static WarningData CreatePreviewWarning()
        {
            return new WarningData
            {
                At = DateTime.Now.ToLocalTime().ToString("HH:mm"),
                CpuTempData = new Data
                {
                    Name = ResourceProvider.GetString("LOCGameActivityCpuTemp"),
                    Value = 95,
                    IsWarm = true
                },
                GpuTempData = new Data
                {
                    Name = ResourceProvider.GetString("LOCGameActivityGpuTemp"),
                    Value = 88,
                    IsWarm = true
                },
                CpuPowerData = new Data
                {
                    Name = ResourceProvider.GetString("LOCGameActivityCpuPower"),
                    Value = 120,
                    IsWarm = true
                },
                GpuPowerData = new Data
                {
                    Name = ResourceProvider.GetString("LOCGameActivityGpuPower"),
                    Value = 250,
                    IsWarm = true
                }
            };
        }

        private void RefreshMsiAfterburnerMahmSensors()
        {
            List<MahmSensorListEntry> list = MsiAfterburnerProvider.GetAvailableMahmSensorInfos();
            _msiAfterburnerMahmSensorEntries.Clear();
            for (int i = 0; i < list.Count; i++)
            {
                _msiAfterburnerMahmSensorEntries.Add(list[i]);
            }
        }

        /// <inheritdoc/>
        public void BeginEdit()
        {
            // Drop corrupt StoreColors before cloning so CancelEdit cannot restore NRE triggers.
            SanitizeStoreColors(Settings);
            SanitizeIgnoredMismatchGameIds(Settings);

            // Snapshot current state so CancelEdit can restore it exactly.
            _editingClone = Serialization.GetClone(Settings);

            InitializeCommands(GameActivity.PluginName, GameActivity.PluginDatabase);

            if (Settings.StoreColors.Count == 0)
            {
                Settings.StoreColors = GetDefaultStoreColors();
            }
            else
            {
                UpdateMissingStoreColors();
            }

            EnsureStoreColorKinds(Settings);

            RefreshMsiAfterburnerMahmSensors();
            NotifyMonitoringProviderLatencyPillProperties();
            GameActivitySettingsView.CancelEditingExcludeTrackingChanges();
        }

        /// <inheritdoc/>
        public void CancelEdit()
        {
            // Restore in place so theme controls keep the same PluginSettings instance.
            CopySettingsValues(_editingClone, Settings);
            GameActivitySettings persisted = _plugin.LoadPluginSettings<GameActivitySettings>();
            if (Settings != null && persisted != null)
            {
                // Backup now persists only the last archive date; keep that stamp after Cancel.
                Settings.AutoBackupLastDateUtc = persisted.AutoBackupLastDateUtc;
            }

            GameActivity.PluginDatabase.PluginSettings = this.Settings;

            GameActivitySettingsView.CancelEditingExcludeTrackingChanges();
        }

        /// <inheritdoc/>
        public void EndEdit()
        {
            GameActivitySettingsView.ApplyEditingExcludeTrackingChanges();
            SanitizeIgnoredMismatchGameIds(Settings);

            PersistSettings(_plugin, Settings);
            GameActivity.PluginDatabase.PluginSettings = this.Settings;

            if (API.Instance.ApplicationInfo.Mode == ApplicationMode.Desktop)
            {
                _plugin.TopPanelItem.Visible = Settings.EnableIntegrationButtonHeader;
                _plugin.SidebarItem.Visible = Settings.EnableIntegrationButtonSide;
            }

            OnPropertyChanged();
        }

        /// <inheritdoc/>
        public bool VerifySettings(out List<string> errors)
        {
            errors = new List<string>();

            if (Settings.EnableLogging)
            {
                if (!Settings.HasAnyMonitoringProviderEnabled)
                {
                    errors.Add("Hardware monitoring is enabled but no provider is configured. " +
                               "Enable at least one (RivaTuner, LibreHardware, HWiNFO).");
                }
                if (Settings.TimeIntervalLogging < 1)
                {
                    errors.Add("Logging interval must be at least 1 minute.");
                }
                if (Settings.UseHWiNFOSharedMemory && !Settings.IsHWiNFOConfigured)
                {
                    errors.Add("HWiNFO Shared Memory is enabled but no sensor IDs are configured.");
                }
                if (Settings.UseLibreHardware && Settings.WithRemoteServerWeb &&
                    string.IsNullOrEmpty(Settings.IpRemoteServerWeb))
                {
                    errors.Add("LibreHardware remote server is enabled but no IP address is specified.");
                }
            }

            if (Settings.EnableWarning)
            {
                bool hasThreshold = Settings.MinFps > 0 ||
                                    Settings.MaxCpuTemp > 0 ||
                                    Settings.MaxGpuTemp > 0 ||
                                    Settings.MaxCpuUsage > 0 ||
                                    Settings.MaxGpuUsage > 0 ||
                                    Settings.MaxRamUsage > 0 ||
                                    Settings.MaxCpuPower > 0 ||
                                    Settings.MaxGpuPower > 0;
                if (!hasThreshold)
                {
                    errors.Add("Performance warnings are enabled but no threshold is configured.");
                }
            }

            if (Settings.EnableAlarm)
            {
                if (Settings.TimeIntervalAlarm < 1)
                {
                    errors.Add("Alarm interval must be at least 1 minute.");
                }

                if (!Settings.EnableAlarmToast && !Settings.EnableAlarmSound)
                {
                    errors.Add("In-game alarm is enabled but neither toast nor sound is enabled.");
                }

                bool hasAlarmThreshold = Settings.MaxCpuTemp > 0 ||
                                         Settings.MaxGpuTemp > 0 ||
                                         Settings.MaxCpuPower > 0 ||
                                         Settings.MaxGpuPower > 0 ||
                                         Settings.MinFps > 0 ||
                                         Settings.MaxCpuUsage > 0 ||
                                         Settings.MaxGpuUsage > 0 ||
                                         Settings.MaxRamUsage > 0;
                if (!hasAlarmThreshold)
                {
                    errors.Add("In-game alarm is enabled but no threshold is configured.");
                }

                if (Settings.AlarmToastDurationSeconds < 1)
                {
                    errors.Add("Alarm toast duration must be at least 1 second.");
                }

                if (Settings.AlarmToastOpacityPercent < 1 || Settings.AlarmToastOpacityPercent > 100)
                {
                    errors.Add("Alarm toast opacity must be between 1 and 100.");
                }

                if (Settings.AlarmToastCorner < 0 || Settings.AlarmToastCorner > 3)
                {
                    errors.Add("Alarm toast corner is invalid.");
                }
            }

            return errors.Count == 0;
        }

        #region Monitoring provider read-cost badges (settings UI)

        private void AttachSettingsLatencyHandler()
        {
            if (Settings == null || ReferenceEquals(_latencySubscriptionTarget, Settings))
            {
                return;
            }

            DetachSettingsLatencyHandler();
            Settings.PropertyChanged += OnSettingsPropertyChangedForProviderLatencyPills;
            _latencySubscriptionTarget = Settings;
        }

        private void DetachSettingsLatencyHandler()
        {
            if (_latencySubscriptionTarget != null)
            {
                _latencySubscriptionTarget.PropertyChanged -= OnSettingsPropertyChangedForProviderLatencyPills;
                _latencySubscriptionTarget = null;
            }
        }

        private void OnSettingsPropertyChangedForProviderLatencyPills(object sender, PropertyChangedEventArgs e)
        {
            if (e == null)
            {
                return;
            }

            if (string.IsNullOrEmpty(e.PropertyName) ||
                e.PropertyName == nameof(GameActivitySettings.WithRemoteServerWeb))
            {
                NotifyMonitoringProviderLatencyPillProperties();
            }
        }

        private static Brush GetMonitoringProviderLatencyBrush(string providerKey, GameActivitySettings settings)
        {
            MonitoringProviderReadLatencyTier tier = MonitoringProviderReadLatencyHints.GetTier(providerKey, settings);
            return MonitoringProviderReadLatencyHints.GetTierBrush(tier);
        }

        private static string GetMonitoringProviderLatencyLabel(string providerKey, GameActivitySettings settings)
        {
            MonitoringProviderReadLatencyTier tier = MonitoringProviderReadLatencyHints.GetTier(providerKey, settings);
            return MonitoringProviderReadLatencyHints.GetTierShortLabel(tier);
        }

        private void NotifyMonitoringProviderLatencyPillProperties()
        {
            OnPropertyChanged(nameof(LatencyBadgeLibreHardwareBrush));
            OnPropertyChanged(nameof(LatencyBadgeLibreHardwareText));
            OnPropertyChanged(nameof(LatencyBadgeLibreHardwareToolTip));
            OnPropertyChanged(nameof(LatencyBadgeRivaTunerBrush));
            OnPropertyChanged(nameof(LatencyBadgeRivaTunerText));
            OnPropertyChanged(nameof(LatencyBadgeRivaTunerToolTip));
            OnPropertyChanged(nameof(LatencyBadgeMsiAfterburnerBrush));
            OnPropertyChanged(nameof(LatencyBadgeMsiAfterburnerText));
            OnPropertyChanged(nameof(LatencyBadgeMsiAfterburnerToolTip));
            OnPropertyChanged(nameof(LatencyBadgeHWiNFOSharedMemoryBrush));
            OnPropertyChanged(nameof(LatencyBadgeHWiNFOSharedMemoryText));
            OnPropertyChanged(nameof(LatencyBadgeHWiNFOSharedMemoryToolTip));
            OnPropertyChanged(nameof(LatencyBadgeHWiNFOGadgetBrush));
            OnPropertyChanged(nameof(LatencyBadgeHWiNFOGadgetText));
            OnPropertyChanged(nameof(LatencyBadgeHWiNFOGadgetToolTip));
            OnPropertyChanged(nameof(LatencyBadgeWmiBrush));
            OnPropertyChanged(nameof(LatencyBadgeWmiText));
            OnPropertyChanged(nameof(LatencyBadgeWmiToolTip));
            OnPropertyChanged(nameof(LatencyBadgePerformanceCounterBrush));
            OnPropertyChanged(nameof(LatencyBadgePerformanceCounterText));
            OnPropertyChanged(nameof(LatencyBadgePerformanceCounterToolTip));
        }

        /// <summary>Background for the LibreHardware read-cost pill (green / orange / red).</summary>
        public Brush LatencyBadgeLibreHardwareBrush => GetMonitoringProviderLatencyBrush("LibreHardware", Settings);

        /// <summary>Short label for the LibreHardware read-cost pill.</summary>
        public string LatencyBadgeLibreHardwareText => GetMonitoringProviderLatencyLabel("LibreHardware", Settings);

        /// <summary>Explains typical read cost for LibreHardware (local vs remote).</summary>
        public string LatencyBadgeLibreHardwareToolTip => MonitoringProviderReadLatencyHints.GetToolTip("LibreHardware", Settings);

        /// <summary>Background for the RivaTuner read-cost pill.</summary>
        public Brush LatencyBadgeRivaTunerBrush => GetMonitoringProviderLatencyBrush("RivaTuner", Settings);

        /// <summary>Short label for the RivaTuner read-cost pill.</summary>
        public string LatencyBadgeRivaTunerText => GetMonitoringProviderLatencyLabel("RivaTuner", Settings);

        /// <summary>Explains typical read cost for RivaTuner.</summary>
        public string LatencyBadgeRivaTunerToolTip => MonitoringProviderReadLatencyHints.GetToolTip("RivaTuner", Settings);

        /// <summary>Background for the MSI Afterburner read-cost pill.</summary>
        public Brush LatencyBadgeMsiAfterburnerBrush => GetMonitoringProviderLatencyBrush("MsiAfterburner", Settings);

        /// <summary>Short label for the MSI Afterburner read-cost pill.</summary>
        public string LatencyBadgeMsiAfterburnerText => GetMonitoringProviderLatencyLabel("MsiAfterburner", Settings);

        /// <summary>Explains typical read cost for MSI Afterburner.</summary>
        public string LatencyBadgeMsiAfterburnerToolTip => MonitoringProviderReadLatencyHints.GetToolTip("MsiAfterburner", Settings);

        /// <summary>Background for the HWiNFO shared memory read-cost pill.</summary>
        public Brush LatencyBadgeHWiNFOSharedMemoryBrush => GetMonitoringProviderLatencyBrush("HWiNFOSharedMemory", Settings);

        /// <summary>Short label for the HWiNFO shared memory read-cost pill.</summary>
        public string LatencyBadgeHWiNFOSharedMemoryText => GetMonitoringProviderLatencyLabel("HWiNFOSharedMemory", Settings);

        /// <summary>Explains typical read cost for HWiNFO shared memory.</summary>
        public string LatencyBadgeHWiNFOSharedMemoryToolTip => MonitoringProviderReadLatencyHints.GetToolTip("HWiNFOSharedMemory", Settings);

        /// <summary>Background for the HWiNFO gadget read-cost pill.</summary>
        public Brush LatencyBadgeHWiNFOGadgetBrush => GetMonitoringProviderLatencyBrush("HWiNFOGadget", Settings);

        /// <summary>Short label for the HWiNFO gadget read-cost pill.</summary>
        public string LatencyBadgeHWiNFOGadgetText => GetMonitoringProviderLatencyLabel("HWiNFOGadget", Settings);

        /// <summary>Explains typical read cost for HWiNFO gadget.</summary>
        public string LatencyBadgeHWiNFOGadgetToolTip => MonitoringProviderReadLatencyHints.GetToolTip("HWiNFOGadget", Settings);

        /// <summary>Background for the WMI read-cost pill.</summary>
        public Brush LatencyBadgeWmiBrush => GetMonitoringProviderLatencyBrush("WMI", Settings);

        /// <summary>Short label for the WMI read-cost pill.</summary>
        public string LatencyBadgeWmiText => GetMonitoringProviderLatencyLabel("WMI", Settings);

        /// <summary>Explains typical read cost for WMI.</summary>
        public string LatencyBadgeWmiToolTip => MonitoringProviderReadLatencyHints.GetToolTip("WMI", Settings);

        /// <summary>Background for the Performance Counter read-cost pill.</summary>
        public Brush LatencyBadgePerformanceCounterBrush => GetMonitoringProviderLatencyBrush("PerformanceCounter", Settings);

        /// <summary>Short label for the Performance Counter read-cost pill.</summary>
        public string LatencyBadgePerformanceCounterText => GetMonitoringProviderLatencyLabel("PerformanceCounter", Settings);

        /// <summary>Explains typical read cost for Performance Counters.</summary>
        public string LatencyBadgePerformanceCounterToolTip => MonitoringProviderReadLatencyHints.GetToolTip("PerformanceCounter", Settings);

        #endregion

        #region Store colours

        /// <summary>
        /// Ensures <paramref name="settings"/>.<see cref="GameActivitySettings.IgnoredMismatchGameIds"/> is non-null.
        /// </summary>
        /// <param name="settings">Settings instance to sanitize.</param>
        /// <returns><c>true</c> when the list was replaced because it was null.</returns>
        internal static bool SanitizeIgnoredMismatchGameIds(GameActivitySettings settings)
        {
            if (settings == null)
            {
                return false;
            }

            if (settings.IgnoredMismatchGameIds == null)
            {
                Logger.Warn("SanitizeIgnoredMismatchGameIds: IgnoredMismatchGameIds was null; replaced with an empty list.");
                settings.IgnoredMismatchGameIds = new List<Guid>();
                return true;
            }

            return false;
        }

        /// <summary>
        /// Ensures <paramref name="settings"/>.<see cref="GameActivitySettings.StoreColors"/> is non-null
        /// and free of null entries or entries without a usable <see cref="StoreColor.Name"/>.
        /// Prevents <see cref="NullReferenceException"/> in settings and chart views.
        /// </summary>
        /// <param name="settings">Settings instance to sanitize; ignored if null.</param>
        /// <returns><c>true</c> if the list was mutated.</returns>
        internal static bool SanitizeStoreColors(GameActivitySettings settings)
        {
            if (settings == null)
            {
                return false;
            }

            if (settings.StoreColors == null)
            {
                Logger.Warn("SanitizeStoreColors: StoreColors was null; replaced with an empty list.");
                settings.StoreColors = new List<StoreColor>();
                return true;
            }

            int beforeCount = settings.StoreColors.Count;
            List<StoreColor> cleaned = settings.StoreColors
                .Where(c => c != null && !string.IsNullOrEmpty(c.Name))
                .ToList();

            bool mutated = false;
            if (cleaned.Count != beforeCount)
            {
                int removed = beforeCount - cleaned.Count;
                Logger.Warn(
                    $"SanitizeStoreColors: removed {removed} invalid StoreColor entry/entries " +
                    $"(null entry or empty Name); {cleaned.Count} remaining.");
                settings.StoreColors = cleaned;
                mutated = true;
            }

            if (EnsureStoreColorKinds(settings))
            {
                mutated = true;
            }

            return mutated;
        }

        /// <summary>
        /// Resolves <see cref="StoreColor.Kind"/> for entries still at <see cref="StoreColorKind.Unknown"/>
        /// by looking up <see cref="StoreColor.Id"/> in Playnite Sources then Platforms.
        /// </summary>
        /// <param name="settings">Settings instance; ignored if null.</param>
        /// <returns><c>true</c> when at least one Kind was assigned.</returns>
        internal static bool EnsureStoreColorKinds(GameActivitySettings settings)
        {
            if (settings?.StoreColors == null || settings.StoreColors.Count == 0)
            {
                return false;
            }

            int migrated = 0;
            for (int i = 0; i < settings.StoreColors.Count; i++)
            {
                StoreColor entry = settings.StoreColors[i];
                if (entry == null || entry.Kind != StoreColorKind.Unknown)
                {
                    continue;
                }

                StoreColorKind resolved = ResolveStoreColorKind(entry.Id);
                if (resolved == StoreColorKind.Unknown)
                {
                    continue;
                }

                entry.Kind = resolved;
                migrated++;
            }

            if (migrated > 0)
            {
                Common.LogDebug($"[StoreColors][kind] migrated count={migrated}");
            }

            return migrated > 0;
        }

        /// <summary>
        /// Maps a Playnite database id to <see cref="StoreColorKind"/>.
        /// </summary>
        internal static StoreColorKind ResolveStoreColorKind(Guid id)
        {
            if (id == Guid.Empty || API.Instance?.Database == null)
            {
                return StoreColorKind.Unknown;
            }

            if (API.Instance.Database.Sources?.Get(id) != null)
            {
                return StoreColorKind.Source;
            }

            if (API.Instance.Database.Platforms?.Get(id) != null)
            {
                return StoreColorKind.Platform;
            }

            return StoreColorKind.Unknown;
        }

        /// <summary>
        /// Adds <see cref="StoreColor"/> entries for any source or platform that exists in the
        /// database but is not yet present in <see cref="GameActivitySettings.StoreColors"/>.
        /// Guarantees no duplicate names and re-sorts alphabetically when done.
        /// </summary>
        private void UpdateMissingStoreColors()
        {
            if (Settings.StoreColors == null)
            {
                Settings.StoreColors = new List<StoreColor>();
            }

            var items = GameActivity.PluginDatabase.GetGamesList();
            if (items == null)
            {
                return;
            }

            // Build a lookup of already-known names (case-insensitive) for O(1) existence checks.
            // This replaces the repeated All() calls that were O(n) per iteration.
            var existingByName = new HashSet<string>(
                Settings.StoreColors
                    .Where(c => c != null && !string.IsNullOrEmpty(c.Name))
                    .Select(c => c.Name),
                StringComparer.OrdinalIgnoreCase);

            // ── Missing sources ───────────────────────────────────────────────────
            var missingSources = items
                .Where(x => x != null && !Settings.StoreColors.Any(c => c != null && c.Id == x.SourceId))
                .Select(x => x.SourceId)
                .Distinct()
                .ToList();

            foreach (Guid id in missingSources)
            {
                string name = PlayniteTools.GetSourceName(id);
                if (string.IsNullOrEmpty(name) || existingByName.Contains(name))
                {
                    continue;
                }

                Settings.StoreColors.Add(new StoreColor
                {
                    Name = name,
                    Id = id,
                    Fill = GetColor(name),
                    Kind = StoreColorKind.Source
                });
                existingByName.Add(name); // Keep the set in sync for the platforms loop below
            }

            // ── Missing platforms ─────────────────────────────────────────────────
            var missingPlatforms = items
                .Where(x => x != null && x.Platforms != null)
                .SelectMany(x => x.Platforms)
                .Where(p => p != null && !Settings.StoreColors.Any(c => c != null && c.Id == p.Id))
                .DistinctBy(p => p.Id)
                .ToList();

            foreach (Platform platform in missingPlatforms)
            {
                string name = PlayniteTools.GetSourceBySourceIdOrPlatformId(default, new List<Guid> { platform.Id });

                if (string.IsNullOrEmpty(name) || existingByName.Contains(name))
                {
                    continue;
                }

                Settings.StoreColors.Add(new StoreColor
                {
                    Name = name,
                    Id = platform.Id,
                    Fill = GetColor(name),
                    Kind = StoreColorKind.Platform
                });
                existingByName.Add(name);
            }

            // Final dedup + sort as safety net (covers pre-existing duplicates in persisted data).
            Settings.StoreColors = Settings.StoreColors
                .Where(c => c != null && !string.IsNullOrEmpty(c.Name))
                .DistinctBy(c => c.Name)
                .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>
        /// Builds the initial <see cref="StoreColor"/> list from all sources and platforms
        /// currently in the database. Guarantees no duplicate names in the result.
        /// </summary>
        public static List<StoreColor> GetDefaultStoreColors()
        {
            var items = GameActivity.PluginDatabase.GetGamesList();
            var byName = new Dictionary<string, StoreColor>(StringComparer.OrdinalIgnoreCase);

            if (items == null)
            {
                return new List<StoreColor>();
            }

            // Use a dict keyed by normalised name to prevent any duplicate, regardless
            // of whether the collision comes from two sources, two platforms, or a
            // source/platform pair that resolves to the same display name.

            // ── Sources ───────────────────────────────────────────────────────────
            var sourceIds = items
                .Where(x => x != null)
                .Select(x => x.SourceId)
                .Distinct()
                .ToList();

            foreach (Guid id in sourceIds)
            {
                string name = PlayniteTools.GetSourceBySourceIdOrPlatformId(id, null);
                if (string.IsNullOrEmpty(name) || byName.ContainsKey(name))
                {
                    continue;
                }
                byName[name] = new StoreColor
                {
                    Name = name,
                    Id = id,
                    Fill = GetColor(name),
                    Kind = StoreColorKind.Source
                };
            }

            // ── Platforms ─────────────────────────────────────────────────────────
            var platforms = items
                .Where(x => x != null && x.Platforms != null)
                .SelectMany(x => x.Platforms)
                .Where(p => p != null)
                .DistinctBy(p => p.Id)
                .ToList();

            foreach (Platform platform in platforms)
            {
                string name = PlayniteTools.GetSourceBySourceIdOrPlatformId(default, new List<Guid> { platform.Id });

                if (string.IsNullOrEmpty(name) || byName.ContainsKey(name))
                {
                    continue;
                }
                byName[name] = new StoreColor
                {
                    Name = name,
                    Id = platform.Id,
                    Fill = GetColor(name),
                    Kind = StoreColorKind.Platform
                };
            }

            return byName.Values
                .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>
        /// Returns the official brand colour for a known store or platform name.
        /// Brushes are cached via <see cref="BrushCache"/> — conversion occurs only once per hex value.
        /// Returns <c>null</c> for unrecognised names (caller renders a neutral fallback).
        /// </summary>
        private static Brush GetColor(string name)
        {
            switch (name?.ToLowerInvariant())
            {
                // ── Mobile / Nintendo ─────────────────────────────────────────────
                case "android":
                    return BrushCache.FromHex("#068962");
                case "switch":
                    return BrushCache.FromHex("#e60012");

                // ── PC / Indie ────────────────────────────────────────────────────
                case "legacy games":
                    return BrushCache.FromHex("#0f2a53");
                case "playnite":
                    return BrushCache.FromHex("#ff5832");
                case "itch.io":
                    return BrushCache.FromHex("#ff244a");
                case "indiegala":
                    return BrushCache.FromHex("#e41f27");

                // ── Valve ─────────────────────────────────────────────────────────
                case "steam":
                    return BrushCache.FromHex("#1b2838");

                // ── Sony PlayStation ──────────────────────────────────────────────
                case "ps3":
                case "ps4":
                case "ps5":
                case "ps vita":
                case "playstation":
                    return BrushCache.FromHex("#296cc8");

                // ── Microsoft / Xbox ──────────────────────────────────────────────
                case "xbox":
                case "xbox game pass":
                case "xbox one":
                case "xbox 360":
                case "xbox series":
                case "microsoft store":
                    return BrushCache.FromHex("#107c10");

                // ── EA ────────────────────────────────────────────────────────────
                // Origin (legacy orange) and EA App (new purple brand) are distinct.
                case "origin":
                    return BrushCache.FromHex("#f56c2d");
                case "ea app":
                case "ea":
                    return BrushCache.FromHex("#6e34eb"); // EA rebrand 2022

                // ── Ubisoft ───────────────────────────────────────────────────────
                case "ubisoft connect":
                case "ubisoft":
                case "uplay":
                    return BrushCache.FromHex("#0070ff");

                // ── Blizzard / Battle.net ─────────────────────────────────────────
                case "blizzard":
                case "battle.net":
                    return BrushCache.FromHex("#148eff");

                // ── Epic Games ────────────────────────────────────────────────────
                case "epic":
                case "epic games":
                    return BrushCache.FromHex("#2a2a2a");

                // ── GOG ───────────────────────────────────────────────────────────
                case "gog":
                    return BrushCache.FromHex("#5c2f74");

                // ── Twitch / Amazon ───────────────────────────────────────────────
                case "twitch":
                    return BrushCache.FromHex("#9146ff"); // Official Twitch purple
                case "amazon":
                case "amazon games":
                    return BrushCache.FromHex("#f99601");

                // ── Rockstar Games ────────────────────────────────────────────────
                case "rockstar":
                case "rockstar games":
                    return BrushCache.FromHex("#ffab00"); // Official Rockstar yellow

                // ── Bethesda ──────────────────────────────────────────────────────
                case "bethesda":
                    return BrushCache.FromHex("#202020");

                // ── Humble Bundle ─────────────────────────────────────────────────
                case "humble":
                case "humble bundle":
                    return BrushCache.FromHex("#3b3e48");

                // ── Riot Games ────────────────────────────────────────────────────
                case "riot games":
                case "riot":
                    return BrushCache.FromHex("#d13639");

                // ── Netflix Games ─────────────────────────────────────────────────
                case "netflix":
                case "netflix games":
                    return BrushCache.FromHex("#e50914"); // Official Netflix red

                // ── Inconnu : le caller applique sa couleur neutre ─────────────────
                default:
                    return null;
            }
        }

        #endregion
    }
}
