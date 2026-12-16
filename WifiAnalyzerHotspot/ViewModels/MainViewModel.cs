using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using WifiAnalyzerHotspot.Models;
using WifiAnalyzerHotspot.Services;

namespace WifiAnalyzerHotspot.ViewModels
{
    public class MainViewModel : INotifyPropertyChanged, IDisposable
    {
        private readonly WifiScannerService _scannerService = new();
        private readonly ChannelAnalysisService _analysisService = new();
        private readonly SpeedTestService _speedTestService = new();
        private readonly NetworkMonitorService _networkMonitorService = new();
        private readonly HotspotService _hotspotService = new();
        private readonly ConnectionStabilizerService _stabilizerService = new();
        private readonly NetworkSettingsService _settingsService = new();
        private readonly HotspotTimelineService _timelineService = new();
        private readonly HotspotDnsCacheService _dnsCacheService = new();

        private AppSettingsModel _settings = new();
        private bool _isSettingsOpen = false;

        private readonly DispatcherTimer _scanTimer;
        private readonly DispatcherTimer _trafficTimer;
        private readonly DispatcherTimer _settingsDebounceTimer;
        private CancellationTokenSource? _speedTestCts;
        private readonly SemaphoreSlim _tcpToggleLock = new(1, 1);
        private readonly SemaphoreSlim _priorityEngageLock = new(1, 1);
        private int _priorityEngagePending = 0;
        private volatile string? _latestRequestedEngageStatus;
        private volatile bool _isDisposed = false;
        private Task? _activeEngageTask;
        private readonly object _engageTaskLock = new();
        private int _fastWifiCheckCounter = 0;
        private int _watchdogTickBusy = 0;
        private bool _isFirstHotspotRefresh = true;
        private int _hotspotRefreshCounter = 0;
        private bool _wasExplicitlyStarted = false;
        private bool _explicitlyStoppedByUser = false;
        private int _antiIdlePulseCounter = 0;
        private bool _isResettingInProgress = false;
        private bool _isUserActionInProgress = false;
        private int _inTransitionCountSeconds = 0;
        private int _unknownStateCountSeconds = 0;
        private int _noDataCountSeconds = 0;
        private int _resetCooldownSeconds = 0;
        private DateTime _lastAutoHotspotRestart = DateTime.MinValue;
        private int _consecutiveResetCount = 0;
        private string? _lastActiveNetworkSignature;

        private string _currentTab = "Analyzer";
        private string _selectedBand = "2.4 GHz";
        private string _searchFilter = string.Empty;
        private bool _isScanning;
        private bool _autoScanEnabled = true;
        private string _scanStatus = "Ready";

        private ConnectedInterfaceInfo _connectedInterface = new();
        private SpeedTestMetrics _speedMetrics = new();
        private HotspotModel _hotspot = new();
        private LiveTrafficPoint _currentTraffic = new();
        private ConnectionStabilizerModel _stabilizer = new();
        private string _resetTriggerReason = "Watchdog Auto-Reset";
        private string? _previousConnectedBssid;
        private string? _previousConnectedSsid;

        private NetworkAddressChangedEventHandler? _networkAddressChangedHandler;
        private NetworkAvailabilityChangedEventHandler? _networkAvailabilityChangedHandler;
        private PowerModeChangedEventHandler? _powerModeChangedHandler;
        private DispatcherTimer? _updateCheckTimer;
        private CancellationTokenSource? _updateCts;
        private string _stagedUpdatePath = string.Empty;
        private string _stagedUpdateVersion = string.Empty;

        private string _hotspotSsidInput = "Wifi_Hotspot";
        private string _hotspotPasswordInput = string.Empty;
        private string _hotspotBandInput = "2.4 GHz";
        private string _hotspotChannelChoice = "Auto (Recommended)";
        private string _bestChannelAdvice = "Channel 1 is recommended for Hotspot.";

        public const string AppVersionString = "v1.14.2";
        public string AppVersion => AppVersionString;
        public string WindowTitle => $"WiFi Analyzer & Hotspot Pro ({AppVersionString})";

        // ── Git Application Update State ──
        private bool _isCheckingForUpdates;
        private bool _isUpdateAvailable;
        private bool _isUpdateBannerVisible;
        private bool _isUpdating;
        private int _updateDownloadProgress;
        private bool _isUpdateAutoCountdownActive;
        private string _latestAvailableVersion = string.Empty;
        private string _updateStatusMessage = $"Current version: {AppVersionString} • Git auto-update ready";
        private string _updateReleaseNotes = string.Empty;

        public ObservableCollection<string> UpdateInstallModeOptions { get; } = new()
        {
            "Manual (Notify & Click to Update)",
            "Automatic (Download & Install When Idle)"
        };

        public bool IsCheckingForUpdates
        {
            get => _isCheckingForUpdates;
            set { _isCheckingForUpdates = value; OnPropertyChanged(); OnPropertyChanged(nameof(CanCheckForUpdates)); }
        }

        public bool CanCheckForUpdates => !_isCheckingForUpdates && !_isUpdating;

        public event Action<string, string>? OnTrayUpdateAlert;
        public event Action? OnScrollToUpdatesRequested;

        public bool IsUpdateStagedReady =>
            _isUpdateAvailable &&
            !string.IsNullOrWhiteSpace(_stagedUpdatePath) &&
            string.Equals(_stagedUpdateVersion, _latestAvailableVersion, StringComparison.OrdinalIgnoreCase) &&
            System.IO.File.Exists(_stagedUpdatePath);

        public string UpdateInstallButtonText => IsUpdateStagedReady ? "Restart & Install" : "Update Now";
        public string SettingsUpdateInstallButtonText => IsUpdateStagedReady ? "Restart & Install Update" : "Download & Install Update";

        public void SetStagedUpdateForTesting(string path, string version)
        {
            _stagedUpdatePath = path ?? string.Empty;
            _stagedUpdateVersion = version ?? string.Empty;
            NotifyUpdateButtonsChanged();
        }

        private void NotifyUpdateButtonsChanged()
        {
            OnPropertyChanged(nameof(IsUpdateStagedReady));
            OnPropertyChanged(nameof(UpdateInstallButtonText));
            OnPropertyChanged(nameof(SettingsUpdateInstallButtonText));
        }

        public bool IsUpdateAvailable
        {
            get => _isUpdateAvailable;
            set
            {
                _isUpdateAvailable = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(CanInstallUpdate));
                NotifyUpdateButtonsChanged();
            }
        }

        public bool IsUpdateBannerVisible
        {
            get => _isUpdateBannerVisible;
            set { _isUpdateBannerVisible = value; OnPropertyChanged(); }
        }

        public bool IsUpdating
        {
            get => _isUpdating;
            set { _isUpdating = value; OnPropertyChanged(); OnPropertyChanged(nameof(CanCheckForUpdates)); OnPropertyChanged(nameof(CanInstallUpdate)); }
        }

        public bool CanInstallUpdate => _isUpdateAvailable && !_isUpdating;

        public int UpdateDownloadProgress
        {
            get => _updateDownloadProgress;
            set { _updateDownloadProgress = Math.Clamp(value, 0, 100); OnPropertyChanged(); }
        }

        public bool IsUpdateAutoCountdownActive
        {
            get => _isUpdateAutoCountdownActive;
            set { _isUpdateAutoCountdownActive = value; OnPropertyChanged(); }
        }

        public string LatestAvailableVersion
        {
            get => _latestAvailableVersion;
            set { _latestAvailableVersion = value ?? string.Empty; OnPropertyChanged(); }
        }

        public string UpdateStatusMessage
        {
            get => _updateStatusMessage;
            set { _updateStatusMessage = value ?? string.Empty; OnPropertyChanged(); }
        }

        public string UpdateReleaseNotes
        {
            get => _updateReleaseNotes;
            set { _updateReleaseNotes = value ?? string.Empty; OnPropertyChanged(); OnPropertyChanged(nameof(HasUpdateReleaseNotes)); }
        }

        public bool HasUpdateReleaseNotes => !string.IsNullOrWhiteSpace(_updateReleaseNotes);

        public string LastUpdateCheckText => _settings?.LastUpdateCheckUtc.HasValue == true
            ? $"Last checked: {_settings.LastUpdateCheckUtc.Value.ToLocalTime():yyyy-MM-dd HH:mm}"
            : "Last checked: Never";

        // ── Single-Radio Hardware Concurrency & Band Conflict Diagnostics ──
        private bool _hasHotspotBandConflict;
        public bool HasHotspotBandConflict
        {
            get => _hasHotspotBandConflict;
            set { _hasHotspotBandConflict = value; OnPropertyChanged(); }
        }

        private string _hotspotBandConflictWarning = string.Empty;
        public string HotspotBandConflictWarning
        {
            get => _hotspotBandConflictWarning;
            set { _hotspotBandConflictWarning = value; OnPropertyChanged(); }
        }

        private string _hotspotBandConflictResolutionText = string.Empty;
        public string HotspotBandConflictResolutionText
        {
            get => _hotspotBandConflictResolutionText;
            set { _hotspotBandConflictResolutionText = value; OnPropertyChanged(); }
        }

        private bool _isDfsChannelActive;
        public bool IsDfsChannelActive
        {
            get => _isDfsChannelActive;
            set { _isDfsChannelActive = value; OnPropertyChanged(); }
        }

        private string _dfsChannelWarning = string.Empty;
        public string DfsChannelWarning
        {
            get => _dfsChannelWarning;
            set { _dfsChannelWarning = value; OnPropertyChanged(); }
        }

        // ── Real-Time Jitter Diagnostics & Packet RTT Histogram ──
        private LiveJitterDiagnostics _liveJitter = new();
        public LiveJitterDiagnostics LiveJitter
        {
            get => _liveJitter;
            set { _liveJitter = value; OnPropertyChanged(); }
        }

        public ObservableCollection<RttHistogramBin> RttHistogramBins { get; } = new();

        private double _accumJitter = 0.0;
        private double _lastLiveRtt = 0.0;
        private readonly List<double> _rttSamples = new();
        private readonly Queue<int> _histogramWindow = new();
        private readonly Ping _liveJitterPing = new();
        private int _lostPingCount = 0;

        private int _spectrumRevision;
        public int SpectrumRevision
        {
            get => _spectrumRevision;
            set { _spectrumRevision = value; OnPropertyChanged(); }
        }

        public void ResetLiveJitterMetrics()
        {
            _accumJitter = 0.0;
            _lastLiveRtt = 0.0;
            _lostPingCount = 0;
            _rttSamples.Clear();
            _histogramWindow.Clear();
            foreach (var bin in RttHistogramBins)
            {
                bin.Count = 0;
                bin.Percentage = 0;
            }
            LiveJitter.CurrentRttMs = 0;
            LiveJitter.JitterMs = 0;
            LiveJitter.MinRttMs = 0;
            LiveJitter.MaxRttMs = 0;
            LiveJitter.AvgRttMs = 0;
            LiveJitter.TotalSamples = 0;
            LiveJitter.PacketLossPercent = 0;
            LiveJitter.StatusDetail = "Sampling reset — collecting fresh latency data...";
            LiveJitter.UpdateQuality();
        }

        public ObservableCollection<WifiNetwork> Networks { get; } = new();
        public ObservableCollection<WifiNetwork> FilteredNetworks { get; } = new();
        public ObservableCollection<ChannelRating> Ratings24G { get; } = new();
        public ObservableCollection<ChannelRating> Ratings5G { get; } = new();
        public ObservableCollection<ChannelRating> Ratings6G { get; } = new();
        public ObservableCollection<string> AvailableHotspotChannels { get; } = new();
        public ObservableCollection<RssiHistoryPoint> RssiHistory { get; } = new();
        public List<string> QosLimitOptions { get; } = new() { "Unlimited", "30 KB/s", "100 KB/s", "300 KB/s", "1 Mbps", "2 Mbps", "5 Mbps", "10 Mbps", "20 Mbps" };
        public List<int> MaxHotspotClientOptions { get; } = new() { 8, 16, 24, 32 };
        public List<ClientPriorityOption> ClientPriorityOptions { get; } = new()
        {
            new ClientPriorityOption { Value = 1, DisplayText = "1 (Highest)", Description = "Priority 1 - Highest priority (Real-Time Voice / Low Latency)", BadgeColor = "#00E676" },
            new ClientPriorityOption { Value = 2, DisplayText = "2 (High)", Description = "Priority 2 - High priority (Interactive Audio / Gaming)", BadgeColor = "#00E5FF" },
            new ClientPriorityOption { Value = 3, DisplayText = "3 (Elevated)", Description = "Priority 3 - Elevated priority (Streaming / Video)", BadgeColor = "#40C4FF" },
            new ClientPriorityOption { Value = 4, DisplayText = "4 (Normal)", Description = "Priority 4 - Normal priority (Accelerated)", BadgeColor = "#82B1FF" },
            new ClientPriorityOption { Value = 5, DisplayText = "5 (Default)", Description = "Priority 5 - Default priority (Best Effort general)", BadgeColor = "#94A3B8" },
            new ClientPriorityOption { Value = 6, DisplayText = "6 (Low)", Description = "Priority 6 - Low priority (Background bulk)", BadgeColor = "#FFB74D" },
            new ClientPriorityOption { Value = 7, DisplayText = "7 (Lowest)", Description = "Priority 7 - Lowest priority (Scavenger class)", BadgeColor = "#FF5252" }
        };

        private string _analyzerViewMode = "Spectrum";
        public string AnalyzerViewMode
        {
            get => _analyzerViewMode;
            set
            {
                if (_analyzerViewMode != value)
                {
                    _analyzerViewMode = value;
                    OnPropertyChanged();
                    if (_settings != null)
                    {
                        _settings.AnalyzerViewMode = value;
                        _settingsService.SaveSettings(_settings);
                    }
                }
            }
        }

        public string CurrentTab
        {
            get => _currentTab;
            set { _currentTab = value; OnPropertyChanged(); }
        }

        public bool IsSidebarCollapsed
        {
            get => _settings?.IsSidebarCollapsed ?? false;
            set
            {
                if (_settings != null && _settings.IsSidebarCollapsed != value)
                {
                    _settings.IsSidebarCollapsed = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(IsSidebarExpanded));
                    OnPropertyChanged(nameof(SidebarWidth));
                    OnPropertyChanged(nameof(SidebarToggleTooltip));
                    OnPropertyChanged(nameof(SidebarToggleIcon));
                    _settingsService.SaveSettings(_settings);
                }
            }
        }

        public bool IsSidebarExpanded => !IsSidebarCollapsed;
        public double SidebarWidth => IsSidebarCollapsed ? 68.0 : 230.0;
        public string SidebarToggleTooltip => IsSidebarCollapsed ? "Expand sidebar panel (Show text labels)" : "Collapse sidebar panel (Icons only for small displays)";
        public string SidebarToggleIcon => IsSidebarCollapsed ? "▶" : "◀";

        public string SelectedBand
        {
            get => _selectedBand;
            set
            {
                _selectedBand = value;
                OnPropertyChanged();
                ApplyFilter();
            }
        }

        public string SearchFilter
        {
            get => _searchFilter;
            set
            {
                _searchFilter = value;
                OnPropertyChanged();
                ApplyFilter();
            }
        }

        public bool IsScanning
        {
            get => _isScanning;
            set { _isScanning = value; OnPropertyChanged(); }
        }

        public bool AutoScanEnabled
        {
            get => _autoScanEnabled;
            set
            {
                _autoScanEnabled = value;
                OnPropertyChanged();
                if (_settings != null)
                {
                    _settings.AutoScanEnabled = value;
                    _settingsService.SaveSettings(_settings);
                }
                UpdateScanTimerInterval();
            }
        }

        public ObservableCollection<string> ScanCadenceOptions { get; } = new()
        {
            "2s (Ultra-Fast)",
            "4s (Balanced • Recommended)",
            "10s (Power-Saver)",
            "Manual Only"
        };

        private string _selectedScanCadenceChoice = "4s (Balanced • Recommended)";
        public string SelectedScanCadenceChoice
        {
            get => _selectedScanCadenceChoice;
            set
            {
                if (_selectedScanCadenceChoice != value)
                {
                    _selectedScanCadenceChoice = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(ScanCadenceStatusText));
                    ApplyScanCadenceChoice(value);
                }
            }
        }

        private bool _isBatterySaverFallbackActive;
        public bool IsBatterySaverFallbackActive
        {
            get => _isBatterySaverFallbackActive;
            set
            {
                if (_isBatterySaverFallbackActive != value)
                {
                    _isBatterySaverFallbackActive = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(ScanCadenceStatusText));
                }
            }
        }

        public string ScanCadenceStatusText
        {
            get
            {
                if (IsBatterySaverFallbackActive)
                    return "⚡ Battery < 25%: Auto scan throttled to 10s to conserve power";
                return $"Cadence: {_selectedScanCadenceChoice}";
            }
        }

        public void ApplyScanCadenceChoice(string choice)
        {
            int seconds = choice switch
            {
                "2s (Ultra-Fast)" => 2,
                "10s (Power-Saver)" => 10,
                "Manual Only" => 0,
                _ => 4
            };
            if (_settings != null)
            {
                _settings.ScanCadenceSeconds = seconds;
                _settingsService.SaveSettings(_settings);
            }
            UpdateScanTimerInterval();
        }

        public void UpdateScanTimerInterval()
        {
            if (_scanTimer == null) return;

            int baseSeconds = _settings?.ScanCadenceSeconds ?? 4;
            if (baseSeconds <= 0)
            {
                _scanTimer.Stop();
                IsBatterySaverFallbackActive = false;
                return;
            }

            bool isThrottled = false;
            if (_settings?.BatterySaverFallbackEnabled ?? true)
            {
                if (NativeWlanService.CheckBatteryPowerSaver(out _))
                {
                    if (baseSeconds < 10)
                    {
                        baseSeconds = 10;
                        isThrottled = true;
                    }
                }
            }
            IsBatterySaverFallbackActive = isThrottled;

            if (_autoScanEnabled)
            {
                if (CurrentTab == "Analyzer" || CurrentTab == "SecureConnect" || _miniWindow != null)
                {
                    _scanTimer.Interval = TimeSpan.FromSeconds(baseSeconds);
                }
                else if (CurrentTab == "Info")
                {
                    _scanTimer.Interval = TimeSpan.FromSeconds(Math.Min(baseSeconds, 2));
                }
                else
                {
                    _scanTimer.Interval = TimeSpan.FromSeconds(Math.Max(25, baseSeconds * 2));
                }

                if (!_scanTimer.IsEnabled)
                {
                    _scanTimer.Start();
                }
            }
            else
            {
                _scanTimer.Stop();
            }
        }

        public string ScanStatus
        {
            get => _scanStatus;
            set { _scanStatus = value; OnPropertyChanged(); }
        }

        public ConnectedInterfaceInfo ConnectedInterface
        {
            get => _connectedInterface;
            set
            {
                if (_connectedInterface != null)
                {
                    _connectedInterface.PropertyChanged -= ConnectedInterface_PropertyChanged;
                }
                _connectedInterface = value;
                if (_connectedInterface != null)
                {
                    _connectedInterface.PropertyChanged += ConnectedInterface_PropertyChanged;
                }
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsWifiConnected));
                OnPropertyChanged(nameof(SccExplanationText));
                OnPropertyChanged(nameof(SccChannelNoticeText));
                UpdateHotspotBandConflictState();
            }
        }

        private void ConnectedInterface_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(ConnectedInterfaceInfo.Ssid) || e.PropertyName == nameof(ConnectedInterfaceInfo.Channel))
            {
                OnPropertyChanged(nameof(IsWifiConnected));
                OnPropertyChanged(nameof(SccExplanationText));
                OnPropertyChanged(nameof(SccChannelNoticeText));
                UpdateHotspotBandConflictState();
            }
        }

        public bool IsWifiConnected =>
            _connectedInterface != null &&
            !string.IsNullOrWhiteSpace(_connectedInterface.Ssid) &&
            !_connectedInterface.Ssid.StartsWith("Disconnected", StringComparison.OrdinalIgnoreCase) &&
            !_connectedInterface.Ssid.Equals("Not Connected", StringComparison.OrdinalIgnoreCase) &&
            !_connectedInterface.Ssid.Equals("No Wi-Fi Adapter", StringComparison.OrdinalIgnoreCase) &&
            _connectedInterface.Channel > 0;

        public string SccExplanationText
        {
            get
            {
                if (IsWifiConnected)
                {
                    string band = ConnectedInterface.Channel > 14 ? "5 GHz" : "2.4 GHz";
                    return $"Your Wi-Fi card is connected to '{ConnectedInterface.Ssid}' on {band} Channel {ConnectedInterface.Channel}. Under Windows Single-Channel Concurrency (SCC), the hotspot synchronizes to {band} Channel {ConnectedInterface.Channel} so client devices connect reliably with zero time-slicing packet drops.";
                }
                return "Your Wi-Fi card is not connected to an external Wi-Fi network (Cable / Standalone Mode). You can broadcast the hotspot freely across supported 2.4 GHz and 5 GHz channels without Single-Channel Concurrency (SCC) hardware locking.";
            }
        }

        public string SccChannelNoticeText
        {
            get
            {
                if (IsWifiConnected)
                {
                    string band = ConnectedInterface.Channel > 14 ? "5 GHz" : "2.4 GHz";
                    return $"• On Wi-Fi: Hardware Single-Channel Concurrency locks the SoftAP to your active Wi-Fi channel ({band} Channel {ConnectedInterface.Channel}) for 100% reliable beaconing and zero connection timeouts.";
                }
                return "• On Ethernet / Cable / Standalone: Hardware Single-Channel Concurrency is inactive. Full custom band and channel selection are available.";
            }
        }

        public SpeedTestMetrics SpeedMetrics
        {
            get => _speedMetrics;
            set
            {
                _speedMetrics = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(CanStartSpeedTest));
            }
        }

        public bool CanStartSpeedTest => !SpeedMetrics.IsTesting;

        public HotspotModel Hotspot
        {
            get => _hotspot;
            set { _hotspot = value; OnPropertyChanged(); }
        }

        public LiveTrafficPoint CurrentTraffic
        {
            get => _currentTraffic;
            set { _currentTraffic = value; OnPropertyChanged(); }
        }

        private System.Windows.Media.Imaging.BitmapSource? _hotspotQrCodeImage;
        public System.Windows.Media.Imaging.BitmapSource? HotspotQrCodeImage
        {
            get => _hotspotQrCodeImage;
            set { _hotspotQrCodeImage = value; OnPropertyChanged(); }
        }

        private bool _isQrCodeCardVisible;
        public bool IsQrCodeCardVisible
        {
            get => _isQrCodeCardVisible;
            set { _isQrCodeCardVisible = value; OnPropertyChanged(); }
        }

        public void UpdateHotspotQrCode()
        {
            try
            {
                string ssid = Hotspot.IsRunning && !string.IsNullOrWhiteSpace(Hotspot.Ssid)
                    ? Hotspot.Ssid
                    : (string.IsNullOrWhiteSpace(HotspotSsidInput) ? (string.IsNullOrWhiteSpace(Hotspot.Ssid) ? "Hotspot" : Hotspot.Ssid) : HotspotSsidInput);
                string pass = Hotspot.IsRunning && !string.IsNullOrEmpty(Hotspot.Passphrase)
                    ? Hotspot.Passphrase
                    : (HotspotPasswordInput ?? "");
                string payload = QrCodeService.FormatWifiPayload(ssid, pass, "WPA");
                var bitmap = QrCodeService.GenerateBitmap(payload, 240);
                if (bitmap == null)
                {
                    HotspotQrCodeImage = null;
                    Hotspot.StatusMessage = "QR unavailable — shorten the SSID or password and try again.";
                }
                else
                {
                    HotspotQrCodeImage = bitmap;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[QR] Generation error: {ex.Message}");
            }
        }

        public string HotspotSsidInput
        {
            get => _hotspotSsidInput;
            set
            {
                _hotspotSsidInput = value;
                OnPropertyChanged();
                if (_settings != null)
                {
                    _settings.HotspotSsid = value;
                    RequestDebouncedSettingsSave();
                }
                if (_isQrCodeCardVisible) UpdateHotspotQrCode();
            }
        }

        public string HotspotPasswordInput
        {
            get => _hotspotPasswordInput;
            set
            {
                _hotspotPasswordInput = value;
                OnPropertyChanged();
                if (_settings != null)
                {
                    _settings.HotspotPassword = value;
                    RequestDebouncedSettingsSave();
                }
                if (_isQrCodeCardVisible) UpdateHotspotQrCode();
            }
        }

        public string HotspotBandInput
        {
            get => _hotspotBandInput;
            set
            {
                _hotspotBandInput = value;
                OnPropertyChanged();
                if (_settings != null)
                {
                    _settings.HotspotBand = value;
                    _settingsService.SaveSettings(_settings);
                }
            }
        }

        public string HotspotChannelChoice
        {
            get => _hotspotChannelChoice;
            set
            {
                _hotspotChannelChoice = value;
                OnPropertyChanged();
                if (_hotspotChannelChoice.Contains("5 GHz") || _hotspotChannelChoice.Contains("5GHz"))
                {
                    HotspotBandInput = "5 GHz";
                }
                else if (_hotspotChannelChoice.Contains("Auto"))
                {
                    HotspotBandInput = "Auto / Any";
                }
                else
                {
                    HotspotBandInput = "2.4 GHz";
                }
                if (_settings != null)
                {
                    _settings.HotspotChannel = value;
                    _settingsService.SaveSettings(_settings);
                }
                UpdateHotspotBandConflictState();
            }
        }

        public string BestChannelAdvice
        {
            get => _bestChannelAdvice;
            set { _bestChannelAdvice = value; OnPropertyChanged(); }
        }

        public ConnectionStabilizerModel Stabilizer
        {
            get => _stabilizer;
            set { _stabilizer = value; OnPropertyChanged(); }
        }

        public SecureConnectModel SecureConnect { get; } = new();
        private SecureConnectWindow? _miniWindow;
        private NetworkInfoWindow? _networkInfoWindow;

        public AppSettingsModel Settings
        {
            get => _settings;
            set { _settings = value; OnPropertyChanged(); }
        }

        public bool IsSettingsOpen
        {
            get => _isSettingsOpen;
            set { _isSettingsOpen = value; OnPropertyChanged(); }
        }

        public ICommand ScanNowCommand { get; }
        public ICommand StartSpeedTestCommand { get; }
        public ICommand CancelSpeedTestCommand { get; }
        public ICommand ToggleHotspotCommand { get; }
        public ICommand SaveHotspotConfigCommand { get; }
        public ICommand AutoFixBandConflictCommand { get; }
        public ICommand RefreshHotspotCommand { get; }
        public ICommand CopyHotspotDetailsCommand { get; }
        public ICommand CancelHotspotResetCommand { get; }
        public ICommand ResetHotspotNowCommand { get; }
        public ICommand TestWatchdogCommand { get; }
        public ICommand RepairDhcpCommand { get; }
        public ICommand SetTabCommand { get; }
        public ICommand SetBandCommand { get; }
        public ICommand ToggleKeepAliveCommand { get; }
        public ICommand ToggleReconnectCommand { get; }
        public ICommand ManualReconnectCommand { get; }
        public ICommand ClearStabilizerLogsCommand { get; }
        public ICommand DisconnectClientCommand { get; }
        public ICommand BlockClientCommand { get; }
        public ICommand UnblockClientCommand { get; }
        public ICommand ToggleSettingsCommand { get; }
        public ICommand CloseSettingsCommand { get; }
        public ICommand SaveSettingsCommand { get; }
        public ICommand ResetSettingsCommand { get; }
        public ICommand CheckForUpdatesCommand { get; }
        public ICommand InstallUpdateCommand { get; }
        public ICommand CancelAutoUpdateCommand { get; }
        public ICommand DismissUpdateBannerCommand { get; }
        public ICommand OpenUpdatesSettingsCommand { get; }
        public ICommand TestDohCommand { get; }
        public ICommand ApplyDohToAdapterCommand { get; }
        public ICommand RestoreDhcpDnsCommand { get; }
        public ICommand TestCaptivePortalCommand { get; }
        public ICommand TestProxyCommand { get; }
        public ICommand OpenCaptiveBrowserCommand { get; }
        public ICommand ApplyHotspotPriorityCommand { get; }
        public ICommand SetAnalyzerViewModeCommand { get; }
        public ICommand SetClientQosLimitCommand { get; }
        public ICommand SetClientPriorityCommand { get; }
        public ICommand ToggleSidebarCommand { get; }
        public ICommand ClearResetLogsCommand { get; }
        public ICommand RefreshRulesCommand { get; }
        public ICommand RestoreDriverDefaultsCommand { get; }
        public ICommand PauseClientCommand { get; }
        public ICommand PauseClient15mCommand { get; }
        public ICommand PauseClient30mCommand { get; }
        public ICommand PauseClient1hCommand { get; }
        public ICommand PauseClient2hCommand { get; }
        public ICommand ResumeClientCommand { get; }
        public ICommand ExportTimelineCsvCommand { get; }
        public ICommand ClearTimelineCommand { get; }
        public ICommand ApplyAutoSteerCommand { get; }
        public ICommand ShowActiveClientsViewCommand { get; }
        public ICommand ShowTimelineViewCommand { get; }
        public ICommand ToggleSecureConnectCommand { get; }
        public ICommand ConnectToNetworkCommand { get; }
        public ICommand ConnectToSavedProfileCommand { get; }
        public ICommand SubmitPasswordConnectCommand { get; }
        public ICommand CancelPasswordPromptCommand { get; }
        public ICommand DisconnectNetworkCommand { get; }
        public ICommand ForgetProfileCommand { get; }
        public ICommand RefreshSecureConnectNetworksCommand { get; }
        public ICommand OpenSecureConnectMiniWindowCommand { get; }
        public ICommand OpenNetworkInfoWindowCommand { get; }
        public ICommand ToggleTopmostMiniWindowCommand { get; }
        public ICommand ExportNetworksCsvCommand { get; }
        public ICommand ToggleHotspotQrCodeCommand { get; }
        public ICommand ToggleMaxWifiPowerCommand { get; }
        public ICommand ToggleLegacyAdapterBoostCommand { get; }
        public ICommand ResetLiveJitterCommand { get; }
        public ICommand CopyQrCodeImageCommand { get; }
        public ICommand SaveQrCodeImageCommand { get; }
        public ICommand CloseHotspotQrCodeCommand { get; }
        public ICommand ToggleSavedProfilePasswordCommand { get; }
        public ICommand CopySavedProfilePasswordCommand { get; }
        public ICommand EnableWifiRadioCommand { get; }
        public ICommand OpenHiddenJoinCommand { get; }
        public ICommand CancelHiddenJoinCommand { get; }
        public ICommand SubmitHiddenJoinCommand { get; }
        public ICommand EditSavedProfilePasswordCommand { get; }
        public ICommand OpenCaptivePortalCommand { get; }

        public MainViewModel()
        {
            App.LogStartupMilestone("MainViewModel ctor enter");
            _settings = _settingsService.LoadSettings();
            _analyzerViewMode = _settings.AnalyzerViewMode ?? "Spectrum";
            ConnectionStabilizerService.CaptivePortalProbeUrl = _settings.CaptivePortalUrl;

            ToggleSidebarCommand = new RelayCommand(() => IsSidebarCollapsed = !IsSidebarCollapsed);
            ClearResetLogsCommand = new RelayCommand(() => Hotspot.ResetLogs.Clear());
            Hotspot.AddResetLog("Hotspot Auto-Reset Watchdog service active & monitoring.");
            _connectedInterface.PropertyChanged += ConnectedInterface_PropertyChanged;

            // Load Hotspot & Stabilizer persisted preferences
            Hotspot.WatchdogIntervalSeconds = _settings.HotspotWatchdogIntervalSeconds > 0 ? _settings.HotspotWatchdogIntervalSeconds : 5;
            Hotspot.IsHealthCheckEnabled = _settings.IsHealthCheckEnabled;
            Hotspot.KeepHotspotAlive = _settings.KeepHotspotAlive;
            Hotspot.NeverSleep247Hotspot = _settings.NeverSleep247Hotspot;
            SyncHotspotWakeLock();
            Hotspot.TimelineEvents = _timelineService.Events;
            _autoScanEnabled = _settings.AutoScanEnabled;
            _selectedScanCadenceChoice = _settings.ScanCadenceSeconds switch
            {
                2 => "2s (Ultra-Fast)",
                10 => "10s (Power-Saver)",
                0 => "Manual Only",
                _ => "4s (Balanced • Recommended)"
            };
            SecureConnect.IsAutoRefreshEnabled = _settings.AutoRefreshSecureConnect;
            SecureConnect.IsSmartAutoRoamingEnabled = _settings.EnableSmartAutoRoaming;
            SecureConnect.SetRoamingThreshold(_settings.AutoRoamingSignalThreshold);
            SecureConnect.SetRoamingHysteresisDelta(_settings.AutoRoamingHysteresisDelta);
            SecureConnect.IsTopmost = _settings.IsTopmostMiniWindow;
            SecureConnect.SelectedAdapter = _settings.SelectedSecureConnectAdapter;
            SecureConnect.PreferHighBand = _settings.PreferHighBandInSecureConnect;

            SecureConnect.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName == nameof(SecureConnect.IsAutoRefreshEnabled))
                {
                    _settings.AutoRefreshSecureConnect = SecureConnect.IsAutoRefreshEnabled;
                    _settingsService.SaveSettings(_settings);
                }
                else if (e.PropertyName == nameof(SecureConnect.IsSmartAutoRoamingEnabled))
                {
                    _settings.EnableSmartAutoRoaming = SecureConnect.IsSmartAutoRoamingEnabled;
                    _settingsService.SaveSettings(_settings);
                }
                else if (e.PropertyName == nameof(SecureConnect.RoamingSignalThresholdChoice))
                {
                    _settings.AutoRoamingSignalThreshold = SecureConnect.RoamingSignalThreshold;
                    _settingsService.SaveSettings(_settings);
                }
                else if (e.PropertyName == nameof(SecureConnect.RoamingHysteresisDeltaChoice))
                {
                    _settings.AutoRoamingHysteresisDelta = SecureConnect.RoamingHysteresisDelta;
                    _settingsService.SaveSettings(_settings);
                }
                else if (e.PropertyName == nameof(SecureConnect.SelectedAdapter))
                {
                    _settings.SelectedSecureConnectAdapter = SecureConnect.SelectedAdapter;
                    _settingsService.SaveSettings(_settings);
                }
                else if (e.PropertyName == nameof(SecureConnect.PreferHighBand))
                {
                    _settings.PreferHighBandInSecureConnect = SecureConnect.PreferHighBand;
                    _settingsService.SaveSettings(_settings);
                    FilterSecureConnectNetworks();
                }
            };
            Hotspot.IsGamingTuningEnabled = _settings.EnableTcpGamingTuning;
            Hotspot.IsAntiBufferbloatEnabled = _settings.EnableAntiBufferbloat;
            Hotspot.IsHotspotQosEnabled = _settings.EnableHotspotQos;
            HotspotPriorityService.EnableQos = Hotspot.IsHotspotQosEnabled;
            Hotspot.MaxHotspotClients = HotspotService.ClampMaxHotspotClients(_settings.MaxHotspotClients > 0 ? _settings.MaxHotspotClients : 8);
            HotspotService.MaxHotspotClients = Hotspot.MaxHotspotClients;
            if (!string.IsNullOrWhiteSpace(_settings.BufferbloatLineSpeed))
                Hotspot.BufferbloatLineSpeed = _settings.BufferbloatLineSpeed;
            if (!string.IsNullOrWhiteSpace(_settings.BufferbloatTarget))
            {
                if (_settings.BufferbloatTarget.Contains("Entire PC", StringComparison.OrdinalIgnoreCase))
                    Hotspot.BufferbloatTarget = "Entire PC Uplink (All Adapters)";
                else
                    Hotspot.BufferbloatTarget = _settings.BufferbloatTarget;
            }
            HotspotPriorityService.BufferbloatTarget = Hotspot.BufferbloatTarget;
            Hotspot.IsZeroLatencyDnsEnabled = _settings.EnableZeroLatencyDns;
            Hotspot.IsAutoSteerEnabled = _settings.EnableAutoSteer;
            Hotspot.IsBandSteeringPolicyEnforced = _settings.IsBandSteeringPolicyEnforced;
            Hotspot.BandSteeringSnrThreshold = _settings.BandSteeringSnrThreshold;
            Hotspot.BandSteeringThresholdChoice = Hotspot.BandSteeringSnrThreshold switch
            {
                50 => "50% SNR (Aggressive 5G/6G Steering)",
                70 => "70% SNR (Conservative 5G/6G Steering)",
                _ => "60% SNR (Balanced - Recommended)"
            };

            // Initialize Packet RTT distribution histogram bins
            RttHistogramBins.Add(new RttHistogramBin { Label = "< 5 ms", RangeText = "LAN / Ultra-Fast", ColorHex = "#00E676" });
            RttHistogramBins.Add(new RttHistogramBin { Label = "5 - 15 ms", RangeText = "Optimal Wi-Fi", ColorHex = "#00E5FF" });
            RttHistogramBins.Add(new RttHistogramBin { Label = "15 - 30 ms", RangeText = "Standard Broadband", ColorHex = "#40C4FF" });
            RttHistogramBins.Add(new RttHistogramBin { Label = "30 - 60 ms", RangeText = "Moderate Latency", ColorHex = "#FFD54F" });
            RttHistogramBins.Add(new RttHistogramBin { Label = "> 60 ms", RangeText = "Elevated / Bufferbloat", ColorHex = "#FF5252" });

            Hotspot.IsGuestIsolationEnabled = _settings.IsHotspotGuestIsolationEnabled;
            Hotspot.IsForceMaxWifiPowerEnabled = _settings.ForceMaxWifiPower;
            Hotspot.IsLegacyAdapterBoostEnabled = _settings.EnableLegacyAdapterBoost;
            if (Hotspot.IsForceMaxWifiPowerEnabled || Hotspot.IsLegacyAdapterBoostEnabled || Hotspot.IsGuestIsolationEnabled || _settings.EnableTcpGamingTuning)
            {
                _ = Task.Run(async () =>
                {
                    // Ensure startup crash recovery finishes BEFORE applying enabled user tweaks
                    try { await App.StartupRestoreTask; } catch { }
                    await Task.Delay(1500);
                    if (Hotspot.IsForceMaxWifiPowerEnabled)
                        await LegacyAdapterBoosterService.ApplyMaxWifiPowerAsync(true);
                    if (Hotspot.IsLegacyAdapterBoostEnabled)
                        await LegacyAdapterBoosterService.ApplyLegacyAdapterBoostAsync(true);
                    if (_settings.EnableTcpGamingTuning)
                        await TcpGamingOptimizer.ApplyGamingTuningAsync();
                    if (Hotspot.IsGuestIsolationEnabled)
                        await HotspotService.SetGuestIsolationAsync(true);
                });
            }

            // Load and restore paused clients
            if (_settings.PausedClients != null)
            {
                var now = DateTime.UtcNow;
                foreach (var kvp in _settings.PausedClients)
                {
                    if (kvp.Value > now)
                    {
                        HotspotService.RegisterPausedClient(kvp.Key, kvp.Value);
                    }
                }
            }

            // Restore TCP tuning backup to optimizer
            if (_settings.OriginalTcpSettingsBackup != null)
            {
                TcpGamingOptimizer.LoadOriginalTcpBackup(_settings.OriginalTcpSettingsBackup);
            }

            if (Hotspot.IsAntiBufferbloatEnabled)
            {
                HotspotPriorityService.EnableAntiBufferbloat = true;
                var (downVal, upVal, netChanged) = GetScopedMeasuredSpeeds();
                var (downBits, upBits) = Hotspot.GetBufferbloatThrottleBits(downVal, upVal, netChanged);
                HotspotPriorityService.BufferbloatDownThrottleRateBits = downBits;
                HotspotPriorityService.BufferbloatUpThrottleRateBits = upBits;
            }
            // DNS Cache is tied strictly to the Hotspot lifecycle and starts only when the Hotspot is active on 192.168.137.1
            if (!string.IsNullOrWhiteSpace(_settings.HotspotSsid)) _hotspotSsidInput = _settings.HotspotSsid;
            if (!string.IsNullOrWhiteSpace(_settings.HotspotPassword)) _hotspotPasswordInput = _settings.HotspotPassword;
            if (!string.IsNullOrWhiteSpace(_settings.HotspotBand)) _hotspotBandInput = _settings.HotspotBand;
            if (!string.IsNullOrWhiteSpace(_settings.HotspotChannel)) _hotspotChannelChoice = _settings.HotspotChannel;

            // Stabilizer preferences
            Stabilizer.KeepAliveLogLimit = _settings.KeepAliveLogLimit > 0 ? _settings.KeepAliveLogLimit : 100;
            Stabilizer.ReconnectLogLimit = _settings.ReconnectLogLimit > 0 ? _settings.ReconnectLogLimit : 100;
            Stabilizer.KeepAliveIntervalSeconds = _settings.KeepAliveIntervalSeconds > 0 ? _settings.KeepAliveIntervalSeconds : 1;
            if (!string.IsNullOrWhiteSpace(_settings.KeepAliveTarget)) Stabilizer.KeepAliveTarget = _settings.KeepAliveTarget;
            if (!string.IsNullOrWhiteSpace(_settings.KeepAliveMethod))
            {
                if (_settings.KeepAliveMethod == "ICMP Ping")
                    Stabilizer.KeepAliveMethod = "ICMP Ping (Ultra-Lightweight / Fast)";
                else
                    Stabilizer.KeepAliveMethod = _settings.KeepAliveMethod;
            }

            if (!ConnectionStabilizerService.IsPlaceholderTarget(_settings.TargetSsid))
                Stabilizer.TargetSsid = _settings.TargetSsid;
            else
            {
                _settings.TargetSsid = string.Empty;
                Stabilizer.TargetSsid = string.Empty;
            }
            Stabilizer.FailureThreshold = _settings.FailureThreshold > 0 ? _settings.FailureThreshold : 3;
            if (!string.IsNullOrWhiteSpace(_settings.ReconnectStrategy)) Stabilizer.ReconnectStrategy = _settings.ReconnectStrategy;
            Stabilizer.ReconnectBufferSeconds = _settings.ReconnectBufferSeconds > 0 ? _settings.ReconnectBufferSeconds : 10;
            Stabilizer.PreserveGigabitLinkSpeed = _settings.PreserveGigabitLinkSpeed;
            HotspotPriorityService.PreserveGigabitLinkSpeed = _settings.PreserveGigabitLinkSpeed;

            // Initial link speed detection
            _stabilizerService.UpdateActiveLinkSpeed(Stabilizer);

            if (_settings.BlockedClients != null)
            {
                foreach (var b in _settings.BlockedClients)
                {
                    Hotspot.BlockedClients.Add(b);
                    HotspotService.RegisterBlockedMac(b.MacAddress);
                }
            }

            if (_settings.ClientPriorities != null)
            {
                foreach (var kvp in _settings.ClientPriorities)
                {
                    HotspotService.RegisterSavedPriority(kvp.Key, kvp.Value);
                }
            }

            if (_settings.ClientQosLimits != null)
            {
                foreach (var kvp in _settings.ClientQosLimits)
                {
                    HotspotService.RegisterSavedQosLimit(kvp.Key, kvp.Value);
                }
            }

            Hotspot.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName == nameof(Hotspot.WatchdogIntervalSeconds))
                {
                    _settings.HotspotWatchdogIntervalSeconds = Hotspot.WatchdogIntervalSeconds;
                    _settingsService.SaveSettings(_settings);
                }
                else if (e.PropertyName == nameof(Hotspot.IsHealthCheckEnabled))
                {
                    _settings.IsHealthCheckEnabled = Hotspot.IsHealthCheckEnabled;
                    _settingsService.SaveSettings(_settings);
                }
                else if (e.PropertyName == nameof(Hotspot.KeepHotspotAlive))
                {
                    _settings.KeepHotspotAlive = Hotspot.KeepHotspotAlive;
                    _settingsService.SaveSettings(_settings);
                }
                else if (e.PropertyName == nameof(Hotspot.NeverSleep247Hotspot))
                {
                    _settings.NeverSleep247Hotspot = Hotspot.NeverSleep247Hotspot;
                    _settingsService.SaveSettings(_settings);
                    SyncHotspotWakeLock();
                    if (Hotspot.NeverSleep247Hotspot)
                    {
                        _explicitlyStoppedByUser = false;
                        Hotspot.StatusMessage = "🛡️ 24/7 Always-On Active: Windows idle timeout and PC sleep disabled while Hotspot runs.";
                        Hotspot.AddResetLog("🛡️ 24/7 Always-On Mode enabled. Hotspot will broadcast continuously for the next day.");
                    }
                    else
                    {
                        Hotspot.StatusMessage = "24/7 Always-On sleep lock released.";
                    }
                }
                else if (e.PropertyName == nameof(Hotspot.IsGamingTuningEnabled))
                {
                    _settings.EnableTcpGamingTuning = Hotspot.IsGamingTuningEnabled;
                    _settingsService.SaveSettings(_settings);
                    _ = Task.Run(async () =>
                    {
                        await _tcpToggleLock.WaitAsync();
                        try
                        {
                            if (Hotspot.IsGamingTuningEnabled)
                            {
                                var res = await TcpGamingOptimizer.ApplyGamingTuningAsync();
                                _settings.OriginalTcpSettingsBackup = new(TcpGamingOptimizer.GetOriginalTcpBackup(), StringComparer.OrdinalIgnoreCase);
                                _settingsService.SaveSettings(_settings);
                                Dispatch(() => Hotspot.StatusMessage = res.message);
                            }
                            else
                            {
                                var res = await TcpGamingOptimizer.RestoreDefaultsAsync();
                                _settings.OriginalTcpSettingsBackup = new(TcpGamingOptimizer.GetOriginalTcpBackup(), StringComparer.OrdinalIgnoreCase);
                                _settingsService.SaveSettings(_settings);
                                Dispatch(() => Hotspot.StatusMessage = res.message);
                            }
                        }
                        finally
                        {
                            _tcpToggleLock.Release();
                        }
                    });
                }
                else if (e.PropertyName == nameof(Hotspot.IsAntiBufferbloatEnabled) ||
                         e.PropertyName == nameof(Hotspot.BufferbloatLineSpeed) ||
                         e.PropertyName == nameof(Hotspot.BufferbloatTarget))
                {
                    _settings.EnableAntiBufferbloat = Hotspot.IsAntiBufferbloatEnabled;
                    _settings.BufferbloatLineSpeed = Hotspot.BufferbloatLineSpeed;
                    _settings.BufferbloatTarget = Hotspot.BufferbloatTarget;
                    RequestDebouncedSettingsSave();

                    bool enabledChanged = HotspotPriorityService.EnableAntiBufferbloat != Hotspot.IsAntiBufferbloatEnabled;
                    bool targetChanged = !string.Equals(HotspotPriorityService.BufferbloatTarget, Hotspot.BufferbloatTarget, StringComparison.OrdinalIgnoreCase);

                    HotspotPriorityService.EnableAntiBufferbloat = Hotspot.IsAntiBufferbloatEnabled;
                    HotspotPriorityService.BufferbloatTarget = Hotspot.BufferbloatTarget;
                    var (downVal, upVal, netChanged) = GetScopedMeasuredSpeeds();
                    var (downBits, upBits) = Hotspot.GetBufferbloatThrottleBits(downVal, upVal, netChanged);

                    bool throttleChanged = HotspotPriorityService.BufferbloatDownThrottleRateBits != downBits ||
                                           HotspotPriorityService.BufferbloatUpThrottleRateBits != upBits;

                    HotspotPriorityService.BufferbloatDownThrottleRateBits = downBits;
                    HotspotPriorityService.BufferbloatUpThrottleRateBits = upBits;

                    if (enabledChanged || targetChanged || throttleChanged)
                    {
                        TriggerPriorityEngage();
                    }
                }
                else if (e.PropertyName == nameof(Hotspot.IsHotspotQosEnabled))
                {
                    _settings.EnableHotspotQos = Hotspot.IsHotspotQosEnabled;
                    _settingsService.SaveSettings(_settings);
                    HotspotPriorityService.EnableQos = Hotspot.IsHotspotQosEnabled;
                    HotspotService.ClearAppliedQosCache();
                    TriggerPriorityEngage(Hotspot.IsHotspotQosEnabled
                        ? "⚡ QoS enabled: caps, priority tags & anti-bufferbloat active."
                        : "🚀 QoS disabled: no throttling and no DSCP/802.1p tagging (full-speed transit).");
                    // The OFF pass deleted saved per-client caps/priorities; restore them on re-enable.
                    if (Hotspot.IsHotspotQosEnabled && Hotspot.IsRunning)
                        RefreshRulesCommand?.Execute(null);
                }
                else if (e.PropertyName == nameof(Hotspot.MaxHotspotClients))
                {
                    _settings.MaxHotspotClients = Hotspot.MaxHotspotClients;
                    _settingsService.SaveSettings(_settings);
                    HotspotService.MaxHotspotClients = Hotspot.MaxHotspotClients;
                    HotspotService.ApplyWifiMaxPeers();
                    Hotspot.StatusMessage = Hotspot.IsRunning
                        ? $"👥 Device limit set to {Hotspot.MaxHotspotClients}. Windows applies it when the hotspot restarts."
                        : $"👥 Device limit set to {Hotspot.MaxHotspotClients} devices.";
                }
                else if (e.PropertyName == nameof(Hotspot.IsZeroLatencyDnsEnabled))
                {
                    _settings.EnableZeroLatencyDns = Hotspot.IsZeroLatencyDnsEnabled;
                    _settingsService.SaveSettings(_settings);
                    if (Hotspot.IsZeroLatencyDnsEnabled && Hotspot.IsRunning)
                    {
                        string bindIp = HotspotService.DetectOptimalIcsSubnet();
                        bool started = _dnsCacheService.Start(bindIp);
                        Hotspot.StatusMessage = started
                            ? $"⚡ Zero-Latency DNS Cache active on {bindIp}:53 (Local / Corporate DNS)"
                            : $"Notice: {_dnsCacheService.LastError ?? "Could not bind port 53"}";
                    }
                    else if (Hotspot.IsZeroLatencyDnsEnabled)
                    {
                        Hotspot.StatusMessage = "Zero-Latency DNS Cache armed (starts automatically when Hotspot runs).";
                    }
                    else
                    {
                        _dnsCacheService.Stop();
                        Hotspot.StatusMessage = "Zero-Latency DNS Cache stopped.";
                    }
                    Hotspot.DnsStatsText = _dnsCacheService.GetStatsSummary();
                }
                else if (e.PropertyName == nameof(Hotspot.IsAutoSteerEnabled))
                {
                    _settings.EnableAutoSteer = Hotspot.IsAutoSteerEnabled;
                    _settingsService.SaveSettings(_settings);
                    if (Hotspot.IsAutoSteerEnabled && Networks.Count > 0)
                    {
                        double avgSnr = Hotspot.Clients.Count > 0 ? Hotspot.Clients.Average(c => c.SnrEstimate) : 70.0;
                        var rec = _analysisService.GetSmartSteeringRecommendation(
                            Networks,
                            Hotspot.Clients.Count,
                            avgSnr,
                            Hotspot.BandSteeringSnrThreshold,
                            Hotspot.IsBandSteeringPolicyEnforced);
                        Hotspot.AutoSteerRecommendation = rec.Advice;
                        Hotspot.BandSteeringPolicyStatus = rec.Advice;
                    }
                }
                else if (e.PropertyName == nameof(Hotspot.IsBandSteeringPolicyEnforced) ||
                         e.PropertyName == nameof(Hotspot.BandSteeringSnrThreshold))
                {
                    _settings.IsBandSteeringPolicyEnforced = Hotspot.IsBandSteeringPolicyEnforced;
                    _settings.BandSteeringSnrThreshold = Hotspot.BandSteeringSnrThreshold;
                    _settingsService.SaveSettings(_settings);
                    if (Networks.Count > 0)
                    {
                        double avgSnr = Hotspot.Clients.Count > 0 ? Hotspot.Clients.Average(c => c.SnrEstimate) : 70.0;
                        var rec = _analysisService.GetSmartSteeringRecommendation(
                            Networks,
                            Hotspot.Clients.Count,
                            avgSnr,
                            Hotspot.BandSteeringSnrThreshold,
                            Hotspot.IsBandSteeringPolicyEnforced);
                        Hotspot.AutoSteerRecommendation = rec.Advice;
                        Hotspot.BandSteeringPolicyStatus = rec.Advice;
                    }
                }
                else if (e.PropertyName == nameof(Hotspot.IsForceMaxWifiPowerEnabled))
                {
                    _settings.ForceMaxWifiPower = Hotspot.IsForceMaxWifiPowerEnabled;
                    _settingsService.SaveSettings(_settings);
                    bool enable = Hotspot.IsForceMaxWifiPowerEnabled;
                    _ = Task.Run(async () =>
                    {
                        var res = await LegacyAdapterBoosterService.ApplyMaxWifiPowerAsync(enable);
                        Dispatch(() => Hotspot.StatusMessage = res.message);
                    });
                }
                else if (e.PropertyName == nameof(Hotspot.IsLegacyAdapterBoostEnabled))
                {
                    _settings.EnableLegacyAdapterBoost = Hotspot.IsLegacyAdapterBoostEnabled;
                    _settingsService.SaveSettings(_settings);
                    bool enable = Hotspot.IsLegacyAdapterBoostEnabled;
                    _ = Task.Run(async () =>
                    {
                        var res = await LegacyAdapterBoosterService.ApplyLegacyAdapterBoostAsync(enable);
                        Dispatch(() => Hotspot.StatusMessage = res.message);
                    });
                }
                else if (e.PropertyName == nameof(Hotspot.IsGuestIsolationEnabled))
                {
                    _settings.IsHotspotGuestIsolationEnabled = Hotspot.IsGuestIsolationEnabled;
                    _settingsService.SaveSettings(_settings);
                    _ = Task.Run(async () =>
                    {
                        await HotspotService.SetGuestIsolationAsync(Hotspot.IsGuestIsolationEnabled, HotspotService.ActiveHotspotGatewayIp);
                        Dispatch(() =>
                        {
                            Hotspot.StatusMessage = Hotspot.IsGuestIsolationEnabled
                                ? "🛡️ Client Station Isolation active (Peer-to-peer traffic blocked on Hotspot subnet)"
                                : "Station Isolation disabled (Standard local LAN forwarding enabled)";
                        });
                    });
                }
            };

            Stabilizer.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName == nameof(Stabilizer.KeepAliveLogLimit))
                    _settings.KeepAliveLogLimit = Stabilizer.KeepAliveLogLimit;
                else if (e.PropertyName == nameof(Stabilizer.ReconnectLogLimit))
                    _settings.ReconnectLogLimit = Stabilizer.ReconnectLogLimit;
                else if (e.PropertyName == nameof(Stabilizer.IsKeepAliveActive))
                    _settings.IsKeepAliveActive = Stabilizer.IsKeepAliveActive;
                else if (e.PropertyName == nameof(Stabilizer.KeepAliveIntervalSeconds) || e.PropertyName == nameof(Stabilizer.KeepAliveIntervalChoice))
                    _settings.KeepAliveIntervalSeconds = Stabilizer.KeepAliveIntervalSeconds;
                else if (e.PropertyName == nameof(Stabilizer.KeepAliveTarget))
                    _settings.KeepAliveTarget = Stabilizer.KeepAliveTarget;
                else if (e.PropertyName == nameof(Stabilizer.KeepAliveMethod))
                    _settings.KeepAliveMethod = Stabilizer.KeepAliveMethod;
                else if (e.PropertyName == nameof(Stabilizer.IsReconnectActive))
                    _settings.IsReconnectActive = Stabilizer.IsReconnectActive;
                else if (e.PropertyName == nameof(Stabilizer.TargetSsid))
                {
                    _settings.TargetSsid = Stabilizer.TargetSsid;
                    RequestDebouncedSettingsSave();
                    return;
                }
                else if (e.PropertyName == nameof(Stabilizer.FailureThreshold) || e.PropertyName == nameof(Stabilizer.FailureThresholdChoice))
                    _settings.FailureThreshold = Stabilizer.FailureThreshold;
                else if (e.PropertyName == nameof(Stabilizer.ReconnectStrategy))
                    _settings.ReconnectStrategy = Stabilizer.ReconnectStrategy;
                else if (e.PropertyName == nameof(Stabilizer.ReconnectBufferSeconds) || e.PropertyName == nameof(Stabilizer.ReconnectBufferChoice))
                    _settings.ReconnectBufferSeconds = Stabilizer.ReconnectBufferSeconds;
                else if (e.PropertyName == nameof(Stabilizer.PreserveGigabitLinkSpeed))
                {
                    _settings.PreserveGigabitLinkSpeed = Stabilizer.PreserveGigabitLinkSpeed;
                    _settings.HasMigratedGigabitOptIn = true;
                    HotspotPriorityService.PreserveGigabitLinkSpeed = Stabilizer.PreserveGigabitLinkSpeed;
                    if (Stabilizer.PreserveGigabitLinkSpeed)
                    {
                        EthernetSpeedOptimizer.InvalidateAuditCache();
                        _settingsService.SaveSettings(_settings);
                    }
                    else
                    {
                        _settingsService.SaveSettings(_settings);
                        _ = Task.Run(async () =>
                        {
                            await EthernetSpeedOptimizer.RestoreDefaultsAsync(msg =>
                            {
                                Dispatch(() =>
                                {
                                    Stabilizer.ReconnectLogs.Insert(0, $"[{DateTime.Now:HH:mm:ss}] {msg}");
                                    while (Stabilizer.ReconnectLogs.Count > Stabilizer.ReconnectLogLimit)
                                        Stabilizer.ReconnectLogs.RemoveAt(Stabilizer.ReconnectLogs.Count - 1);
                                });
                            });
                            _settings.OriginalDriverPropertiesBackup = new(EthernetSpeedOptimizer.GetOriginalValuesBackup(), StringComparer.OrdinalIgnoreCase);
                            _settings.HasModifiedDriverProperties = EthernetSpeedOptimizer.HasModifiedDriverProperties;
                            _settingsService.SaveSettings(_settings);
                        });
                    }
                    return;
                }
                else
                {
                    // Do NOT write settings.json on runtime telemetry (IsPulseGlowing, PacketsSent, ActiveLinkSpeedText, CurrentLatencyMs, etc.)
                    return;
                }

                _settingsService.SaveSettings(_settings);
            };

            // Secure Connect preferences & state
            SecureConnect.IsMasterEnabled = _settings.IsSecureConnectEnabled;
            SecureConnect.IsFullPowerActive = _settings.IsSecureConnectFullPower;
            SecureConnect.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName == nameof(SecureConnect.IsMasterEnabled))
                {
                    _settings.IsSecureConnectEnabled = SecureConnect.IsMasterEnabled;
                    _settingsService.SaveSettings(_settings);
                    if (SecureConnect.IsMasterEnabled)
                    {
                        if (SecureConnect.IsFullPowerActive)
                        {
                            _ = Task.Run(() => SecureConnectService.SetFullPowerMode(true));
                        }
                        SecureConnect.StatusMessage = "⚡ Secure Connect active (Full Power & Fast Connect enabled)";
                    }
                    else
                    {
                        _ = Task.Run(() => SecureConnectService.SetFullPowerMode(false));
                        SecureConnect.StatusMessage = "Secure Connect is Idle (OFF)";
                    }
                }
                else if (e.PropertyName == nameof(SecureConnect.IsFullPowerActive))
                {
                    _settings.IsSecureConnectFullPower = SecureConnect.IsFullPowerActive;
                    _settingsService.SaveSettings(_settings);
                    if (SecureConnect.IsMasterEnabled)
                    {
                        _ = Task.Run(() => SecureConnectService.SetFullPowerMode(SecureConnect.IsFullPowerActive));
                    }
                }
                else if (e.PropertyName == nameof(SecureConnect.SearchFilter))
                {
                    FilterSecureConnectNetworks();
                }
            };

            if (SecureConnect.IsMasterEnabled && SecureConnect.IsFullPowerActive)
            {
                _ = Task.Run(async () =>
                {
                    try { await App.StartupRestoreTask; } catch { }
                    SecureConnectService.SetFullPowerMode(true);
                });
            }

            Stabilizer.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName == nameof(Stabilizer.IsCaptivePortalDetected) ||
                    e.PropertyName == nameof(Stabilizer.CaptivePortalRedirectUrl))
                {
                    Dispatch(() =>
                    {
                        SecureConnect.IsCaptivePortalDetected = Stabilizer.IsCaptivePortalDetected;
                        SecureConnect.CaptivePortalRedirectUrl = !string.IsNullOrWhiteSpace(Stabilizer.CaptivePortalRedirectUrl)
                            ? Stabilizer.CaptivePortalRedirectUrl
                            : _settings.CaptivePortalUrl;
                    });
                }
            };

            Hotspot.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName == nameof(Hotspot.IsRunning) || e.PropertyName == nameof(Hotspot.State))
                {
                    Dispatch(() =>
                    {
                        SecureConnect.HotspotActiveNotice = Hotspot.IsRunning
                            ? "Hotspot is active: switching Wi-Fi networks will briefly interrupt connected hotspot clients."
                            : string.Empty;
                        if (!Hotspot.IsRunning)
                        {
                            TryApplyDeferredAutoUpdate();
                        }
                    });
                }
            };

            SpeedMetrics.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName == nameof(SpeedMetrics.IsTesting) && !SpeedMetrics.IsTesting)
                {
                    Dispatch(TryApplyDeferredAutoUpdate);
                }
            };

            ApplyHotspotPriorityCommand = new RelayCommand(() =>
            {
                Hotspot.StatusMessage = "⚡ Engaging Highest PC Priority Mode...";
                TriggerPriorityEngage("⚡ Highest PC Priority Mode active");
            });

            ScanNowCommand = new RelayCommand(async () => await PerformScanAsync());
            StartSpeedTestCommand = new RelayCommand(
                async () => await StartSpeedTestAsync(),
                () => CanStartSpeedTest);
            CancelSpeedTestCommand = new RelayCommand(CancelSpeedTest);
            ToggleHotspotCommand = new RelayCommand(async () => await ToggleHotspotAsync());
            SaveHotspotConfigCommand = new RelayCommand(async () => await SaveHotspotConfigAsync());
            AutoFixBandConflictCommand = new RelayCommand(async () => await AutoFixBandConflictAsync());
            RefreshHotspotCommand = new RelayCommand(async () => await RefreshHotspotAsync(true));
            RefreshRulesCommand = new RelayCommand(async () =>
            {
                Hotspot.StatusMessage = "🛡️ Re-enforcing all Hotspot QoS limits, device priorities, block blackholes, and upstream transit rules...";
                var res = await _hotspotService.ReenforceAllRulesAsync(
                    Hotspot.Clients,
                    Hotspot.BlockedClients,
                    _settings.ClientQosLimits,
                    _settings.ClientPriorities
                );
                Hotspot.StatusMessage = res.message;
                await RefreshHotspotAsync(true);
            });
            CopyHotspotDetailsCommand = new RelayCommand(() =>
            {
                try
                {
                    // Never put the password on the clipboard (it is synced to history/cloud).
                    string info = $"SSID: {Hotspot.Ssid}\nBand: {Hotspot.Band}";
                    Clipboard.SetText(info);
                    Hotspot.StatusMessage = "✓ Hotspot network details copied to clipboard (password excluded).";
                }
                catch (Exception ex)
                {
                    Hotspot.StatusMessage = $"Copy failed: {ex.Message}";
                }
            });

            CancelHotspotResetCommand = new RelayCommand(() =>
            {
                Hotspot.IsResetCountdownActive = false;
                _inTransitionCountSeconds = 0;
                _unknownStateCountSeconds = 0;
                _noDataCountSeconds = 0;
                _resetCooldownSeconds = 25;
                Hotspot.StatusMessage = "Auto-reset canceled by user. Monitoring paused for 25s.";
            });

            ResetHotspotNowCommand = new RelayCommand(async () =>
            {
                Hotspot.IsResetCountdownActive = false;
                _inTransitionCountSeconds = 0;
                _unknownStateCountSeconds = 0;
                _noDataCountSeconds = 0;
                await PerformHotspotResetAsync("Manual User Trigger");
            });

            TestWatchdogCommand = new RelayCommand(() =>
            {
                if (_isResettingInProgress) return;
                _resetTriggerReason = "Watchdog Simulation Test";
                _resetCooldownSeconds = 0;
                _inTransitionCountSeconds = 0;
                _unknownStateCountSeconds = 0;
                _noDataCountSeconds = 0;
                Hotspot.IsResetCountdownActive = true;
                Hotspot.ResetCountdownSeconds = 15;
                Hotspot.ResetCountdownMessage = "⚠️ Health Check Test: Devices connected are not getting data. Auto-resetting in 15s (click Cancel to dismiss)...";
            });

            ManualReconnectCommand = new RelayCommand(async () =>
            {
                await _stabilizerService.TriggerManualReconnectAsync(Stabilizer);
            });

            RepairDhcpCommand = new RelayCommand(async () =>
            {
                Hotspot.StatusMessage = "Optimizing DHCP scope (192.168.137.1) & restarting SharedAccess...";
                var res = await _hotspotService.OptimizeHotspotDhcpAsync();
                Hotspot.StatusMessage = res.message;
                await RefreshHotspotAsync();
            });

            SetTabCommand = new RelayCommand(param =>
            {
                CurrentTab = param?.ToString() ?? "Analyzer";
                UpdateScanTimerInterval();
                if (CurrentTab == "Analyzer" || CurrentTab == "Ratings" || CurrentTab == "Info")
                {
                    _ = PerformScanAsync();
                }
                else if (CurrentTab == "SecureConnect")
                {
                    _ = RefreshSecureConnectNetworksAsync(forceNative: true);
                }
            });
            SetBandCommand = new RelayCommand(param => SelectedBand = param?.ToString() ?? "2.4 GHz");

            DisconnectClientCommand = new RelayCommand<HotspotClientInfo>(async client =>
            {
                if (client == null) return;
                var res = await _hotspotService.DisconnectClientAsync(client.MacAddress, client.IpAddress);
                Hotspot.StatusMessage = res.message;
                Hotspot.Clients.Remove(client);
                Hotspot.ClientCount = Hotspot.Clients.Count;
            });

            BlockClientCommand = new RelayCommand<HotspotClientInfo>(async client =>
            {
                if (client == null) return;
                string cleanMac = HotspotModel.NormalizeMac(client.MacAddress);

                // 1. Enforce permanent multi-layer block (Layer 2 ARP poison, Netsh Firewall, Kernel NetQoS)
                var res = await _hotspotService.BlockClientAsync(client.MacAddress, client.IpAddress);
                if (!res.success)
                {
                    Hotspot.StatusMessage = $"Block failed: {res.message}";
                    return;
                }

                // 3. Immediately remove from active clients list
                var toRemove = Hotspot.Clients.Where(c => HotspotModel.NormalizeMac(c.MacAddress) == cleanMac).ToList();
                foreach (var r in toRemove)
                {
                    Hotspot.Clients.Remove(r);
                }
                Hotspot.ClientCount = Hotspot.Clients.Count;

                // 4. Add to blocked devices blacklist
                if (!Hotspot.BlockedClients.Any(b => HotspotModel.NormalizeMac(b.MacAddress) == cleanMac))
                {
                    Hotspot.BlockedClients.Add(new BlockedClientInfo
                    {
                        HostName = client.HostName,
                        MacAddress = client.MacAddress,
                        IpAddress = client.IpAddress,
                        BlockedTime = DateTime.Now.ToString("HH:mm:ss"),
                        Reason = "Blocked & Disconnected"
                    });
                }
                Hotspot.StatusMessage = $"🚫 Device {client.HostName} ({client.IpAddress}) blocked & disconnected from active connections.";
                _timelineService.RecordClientBlock(client.MacAddress, client.HostName, client.IpAddress);

                // Persist Blocked Clients to settings
                _settings.BlockedClients = Hotspot.BlockedClients.ToList();
                _settingsService.SaveSettings(_settings);
            });

            UnblockClientCommand = new RelayCommand<BlockedClientInfo>(async blocked =>
            {
                if (blocked == null) return;
                string cleanMac = HotspotModel.NormalizeMac(blocked.MacAddress);
                var res = await _hotspotService.UnblockClientAsync(blocked.MacAddress, blocked.IpAddress);
                if (!res.success)
                {
                    Hotspot.StatusMessage = $"Unblock failed: {res.message}";
                    return;
                }
                var toRemove = Hotspot.BlockedClients.Where(b => HotspotModel.NormalizeMac(b.MacAddress) == cleanMac).ToList();
                foreach (var b in toRemove)
                {
                    Hotspot.BlockedClients.Remove(b);
                }
                Hotspot.StatusMessage = res.message;
                _timelineService.RecordClientUnblock(blocked.MacAddress, blocked.HostName, blocked.IpAddress);

                // Persist Blocked Clients to settings
                _settings.BlockedClients = Hotspot.BlockedClients.ToList();
                _settingsService.SaveSettings(_settings);

                await RefreshHotspotAsync();
            });

            PauseClientCommand = new RelayCommand<HotspotClientInfo>(async c => await ExecutePauseAsync(c, 30));
            PauseClient15mCommand = new RelayCommand<HotspotClientInfo>(async c => await ExecutePauseAsync(c, 15));
            PauseClient30mCommand = new RelayCommand<HotspotClientInfo>(async c => await ExecutePauseAsync(c, 30));
            PauseClient1hCommand = new RelayCommand<HotspotClientInfo>(async c => await ExecutePauseAsync(c, 60));
            PauseClient2hCommand = new RelayCommand<HotspotClientInfo>(async c => await ExecutePauseAsync(c, 120));
            ResumeClientCommand = new RelayCommand<HotspotClientInfo>(async c => await ExecuteResumeAsync(c));

            ExportTimelineCsvCommand = new RelayCommand(() =>
            {
                try
                {
                    var sfd = new Microsoft.Win32.SaveFileDialog
                    {
                        Filter = "CSV Files (*.csv)|*.csv|All Files (*.*)|*.*",
                        FileName = $"Hotspot_Timeline_{DateTime.Now:yyyyMMdd_HHmmss}.csv",
                        Title = "Export Client Timeline Log to CSV"
                    };
                    if (sfd.ShowDialog() == true)
                    {
                        bool ok = _timelineService.ExportToCsv(sfd.FileName);
                        Hotspot.StatusMessage = ok
                            ? $"✓ Timeline exported successfully to {System.IO.Path.GetFileName(sfd.FileName)}"
                            : "Failed to export timeline.";
                    }
                }
                catch (Exception ex)
                {
                    Hotspot.StatusMessage = $"Export error: {ex.Message}";
                }
            });

            ClearTimelineCommand = new RelayCommand(() =>
            {
                _timelineService.ClearEvents();
                Hotspot.StatusMessage = "Client timeline event history cleared.";
            });

            ExportNetworksCsvCommand = new RelayCommand(() =>
            {
                try
                {
                    var targetList = FilteredNetworks.Count > 0 ? FilteredNetworks.ToList() : Networks.ToList();
                    if (targetList.Count == 0)
                    {
                        ScanStatus = "No scanned networks to export. Wait for a scan cycle.";
                        return;
                    }

                    var sfd = new Microsoft.Win32.SaveFileDialog
                    {
                        Filter = "CSV Files (*.csv)|*.csv|JSON Files (*.json)|*.json|All Files (*.*)|*.*",
                        FileName = $"WiFi_Survey_{DateTime.Now:yyyyMMdd_HHmmss}.csv",
                        Title = "Export Scanned Wi-Fi Survey"
                    };
                    if (sfd.ShowDialog() == true)
                    {
                        string ext = System.IO.Path.GetExtension(sfd.FileName).ToLowerInvariant();
                        if (ext == ".json")
                        {
                            var exportData = targetList.Select(n => new
                            {
                                n.Ssid,
                                n.Bssid,
                                n.SignalPercent,
                                n.Rssi,
                                n.Band,
                                n.Channel,
                                n.FrequencyMHz,
                                n.ChannelWidthMHz,
                                n.RadioType,
                                n.Authentication,
                                n.Encryption,
                                n.IsConnected,
                                ExportedAt = DateTime.Now.ToString("o")
                            });
                            string json = System.Text.Json.JsonSerializer.Serialize(exportData, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
                            System.IO.File.WriteAllText(sfd.FileName, json, System.Text.Encoding.UTF8);
                        }
                        else
                        {
                            var sb = new System.Text.StringBuilder();
                            sb.AppendLine("SSID,BSSID,SignalPercent,RSSI_dBm,Band,Channel,Frequency_MHz,ChannelWidth_MHz,RadioType,Authentication,Encryption,IsConnected,ExportedAt");
                            string nowStr = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                            foreach (var n in targetList)
                            {
                                sb.AppendLine(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                                    "\"{0}\",\"{1}\",{2},{3},\"{4}\",{5},{6},{7},\"{8}\",\"{9}\",\"{10}\",{11},\"{12}\"",
                                    (n.Ssid ?? "").Replace("\"", "\"\""),
                                    (n.Bssid ?? "").Replace("\"", "\"\""),
                                    n.SignalPercent,
                                    n.Rssi,
                                    (n.Band ?? "").Replace("\"", "\"\""),
                                    n.Channel,
                                    n.FrequencyMHz,
                                    n.ChannelWidthMHz,
                                    (n.RadioType ?? "").Replace("\"", "\"\""),
                                    (n.Authentication ?? "").Replace("\"", "\"\""),
                                    (n.Encryption ?? "").Replace("\"", "\"\""),
                                    n.IsConnected,
                                    nowStr));
                            }
                            System.IO.File.WriteAllText(sfd.FileName, sb.ToString(), System.Text.Encoding.UTF8);
                        }
                        ScanStatus = $"✓ Scanned survey ({targetList.Count} networks) exported to {System.IO.Path.GetFileName(sfd.FileName)}";
                    }
                }
                catch (Exception ex)
                {
                    ScanStatus = $"Export error: {ex.Message}";
                }
            });

            ToggleHotspotQrCodeCommand = new RelayCommand(() =>
            {
                IsQrCodeCardVisible = !IsQrCodeCardVisible;
                if (IsQrCodeCardVisible)
                {
                    UpdateHotspotQrCode();
                }
            });

            CopyQrCodeImageCommand = new RelayCommand(() =>
            {
                if (HotspotQrCodeImage != null)
                {
                    System.Windows.Clipboard.SetImage(HotspotQrCodeImage);
                    Hotspot.StatusMessage = "✓ Wi-Fi QR Code image copied to clipboard.";
                }
            });

            SaveQrCodeImageCommand = new RelayCommand(() =>
            {
                if (HotspotQrCodeImage == null) return;
                try
                {
                    var sfd = new Microsoft.Win32.SaveFileDialog
                    {
                        Filter = "PNG Image (*.png)|*.png|All Files (*.*)|*.*",
                        FileName = $"WiFi_QR_{(string.IsNullOrWhiteSpace(HotspotSsidInput) ? "Hotspot" : HotspotSsidInput)}_{DateTime.Now:yyyyMMdd}.png",
                        Title = "Save Wi-Fi QR Code Image"
                    };
                    if (sfd.ShowDialog() == true)
                    {
                        using var fileStream = new System.IO.FileStream(sfd.FileName, System.IO.FileMode.Create);
                        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(HotspotQrCodeImage));
                        encoder.Save(fileStream);
                        Hotspot.StatusMessage = $"✓ QR Code saved to {System.IO.Path.GetFileName(sfd.FileName)}";
                    }
                }
                catch (Exception ex)
                {
                    Hotspot.StatusMessage = $"Save error: {ex.Message}";
                }
            });

            CloseHotspotQrCodeCommand = new RelayCommand(() =>
            {
                IsQrCodeCardVisible = false;
            });

            ApplyAutoSteerCommand = new RelayCommand(() =>
            {
                try
                {
                    double avgSnr = Hotspot.Clients.Count > 0 ? Hotspot.Clients.Average(c => c.SnrEstimate) : 70.0;
                    var rec = _analysisService.GetSmartSteeringRecommendation(
                        Networks,
                        Hotspot.Clients.Count,
                        avgSnr,
                        Hotspot.BandSteeringSnrThreshold,
                        Hotspot.IsBandSteeringPolicyEnforced);
                    if (!string.IsNullOrEmpty(rec.RecommendedBand))
                    {
                        HotspotBandInput = rec.RecommendedBand;
                        string matchingChoice = AvailableHotspotChannels.FirstOrDefault(c => c.Contains(rec.RecommendedBand))
                                                ?? AvailableHotspotChannels.FirstOrDefault() ?? "Auto (Recommended)";
                        HotspotChannelChoice = matchingChoice;
                        UpdateHotspotBandConflictState();

                        string mccWarning = HasHotspotBandConflict
                            ? $" ⚠️ Warning: {HotspotBandConflictWarning}"
                            : "";
                        if (Hotspot.IsRunning)
                        {
                            Hotspot.StatusMessage = $"⚡ Auto-steered to {rec.RecommendedBand} ({HotspotChannelChoice}). Config staged (applies on next start).{mccWarning}";
                        }
                        else
                        {
                            Hotspot.StatusMessage = $"⚡ Auto-steered hotspot config to {rec.RecommendedBand} ({HotspotChannelChoice}).{mccWarning}";
                        }
                    }
                }
                catch (Exception ex)
                {
                    Hotspot.StatusMessage = $"Auto-steer error: {ex.Message}";
                }
            });

            ShowActiveClientsViewCommand = new RelayCommand(() => Hotspot.ShowTimeline = false);
            ShowTimelineViewCommand = new RelayCommand(() => Hotspot.ShowTimeline = true);
            ResetLiveJitterCommand = new RelayCommand(() => ResetLiveJitterMetrics());

            ToggleMaxWifiPowerCommand = new RelayCommand(() =>
            {
                // Hotspot.PropertyChanged persists settings and engages/disengages LegacyAdapterBoosterService
                Hotspot.IsForceMaxWifiPowerEnabled = !Hotspot.IsForceMaxWifiPowerEnabled;
            });

            ToggleLegacyAdapterBoostCommand = new RelayCommand(() =>
            {
                // Hotspot.PropertyChanged persists settings and engages/disengages LegacyAdapterBoosterService
                Hotspot.IsLegacyAdapterBoostEnabled = !Hotspot.IsLegacyAdapterBoostEnabled;
            });

            ToggleKeepAliveCommand = new RelayCommand(() =>
            {
                if (Stabilizer.IsKeepAliveActive)
                {
                    _stabilizerService.StopKeepAlive();
                    Stabilizer.IsKeepAliveActive = false;
                    Stabilizer.KeepAliveStatusText = "Keep-Alive is Stopped";
                }
                else
                {
                    _stabilizerService.StartKeepAlive(Stabilizer);
                }
            });

            ToggleReconnectCommand = new RelayCommand(() =>
            {
                if (Stabilizer.IsReconnectActive)
                {
                    _stabilizerService.StopActiveReconnect();
                    Stabilizer.IsReconnectActive = false;
                    Stabilizer.ReconnectStatusText = "Active Reconnect is Idle";
                }
                else
                {
                    if (ConnectionStabilizerService.IsPlaceholderTarget(Stabilizer.TargetSsid))
                    {
                        if (!ConnectionStabilizerService.IsPlaceholderTarget(ConnectedInterface.Ssid))
                        {
                            Stabilizer.TargetSsid = ConnectedInterface.Ssid;
                        }
                        else
                        {
                            var ifaces = NetworkInterface.GetAllNetworkInterfaces();
                            bool isEth = ifaces.Any(i => i.NetworkInterfaceType == NetworkInterfaceType.Ethernet && i.OperationalStatus == OperationalStatus.Up);
                            Stabilizer.TargetSsid = isEth ? "Ethernet (Cable Connection)" : string.Empty;
                        }
                    }
                    _stabilizerService.StartActiveReconnect(Stabilizer);
                }
            });

            ClearStabilizerLogsCommand = new RelayCommand(() =>
            {
                Stabilizer.ReconnectLogs.Clear();
            });

            RestoreDriverDefaultsCommand = new RelayCommand(async () =>
            {
                Stabilizer.ReconnectStatusText = "Restoring driver defaults...";
                var results = await EthernetSpeedOptimizer.RestoreDefaultsAsync(msg =>
                {
                    Dispatch(() =>
                    {
                        Stabilizer.ReconnectLogs.Insert(0, $"[{DateTime.Now:HH:mm:ss}] {msg}");
                        while (Stabilizer.ReconnectLogs.Count > Stabilizer.ReconnectLogLimit)
                            Stabilizer.ReconnectLogs.RemoveAt(Stabilizer.ReconnectLogs.Count - 1);
                    });
                });
                _settings.OriginalDriverPropertiesBackup = new(EthernetSpeedOptimizer.GetOriginalValuesBackup(), StringComparer.OrdinalIgnoreCase);
                _settings.HasModifiedDriverProperties = EthernetSpeedOptimizer.HasModifiedDriverProperties;
                _settingsService.SaveSettings(_settings);

                int modifiedCount = results.Count(r => r.Success && r.Property != "All" && r.Property != "None");
                int failedCount = results.Count(r => !r.Success);

                if (results.Count == 0 || (modifiedCount == 0 && failedCount == 0))
                {
                    Stabilizer.ReconnectStatusText = "Driver settings already at defaults";
                }
                else if (failedCount == 0)
                {
                    Stabilizer.ReconnectStatusText = $"Driver defaults restored ({modifiedCount} modified)";
                }
                else
                {
                    Stabilizer.ReconnectStatusText = $"Driver restore completed with warnings ({failedCount} failed)";
                }
            });

            AppSettingsModel? settingsModalBackup = null;

            ToggleSettingsCommand = new RelayCommand(() =>
            {
                if (!IsSettingsOpen)
                {
                    settingsModalBackup = Settings.CloneModalSettings();
                    IsSettingsOpen = true;
                }
                else
                {
                    if (settingsModalBackup != null)
                    {
                        Settings.CopyModalSettingsFrom(settingsModalBackup);
                        settingsModalBackup = null;
                    }
                    IsSettingsOpen = false;
                }
            });
            CloseSettingsCommand = new RelayCommand(() =>
            {
                if (settingsModalBackup != null)
                {
                    Settings.CopyModalSettingsFrom(settingsModalBackup);
                    settingsModalBackup = null;
                }
                IsSettingsOpen = false;
            });

            SaveSettingsCommand = new RelayCommand(() =>
            {
                bool wasAutoCheck = settingsModalBackup?.AutoCheckForUpdates ?? Settings.AutoCheckForUpdates;
                bool wasAutoInstall = settingsModalBackup?.IsAutoInstallUpdates ?? Settings.IsAutoInstallUpdates;

                Settings.StartupStatusMessage = "Applying network and startup settings...";
                _settingsService.SaveSettings(Settings, (ok, msg) =>
                {
                    Dispatch(() => Settings.StartupStatusMessage = msg);
                });
                ConnectionStabilizerService.CaptivePortalProbeUrl = Settings.CaptivePortalUrl;
                ConnectionStabilizerService.UseHttpHeadCaptivePortal = Settings.UseHttpHeadCaptivePortal;
                ConnectionStabilizerService.AutoDetectCaptivePortalRedirect = Settings.AutoDetectCaptivePortalRedirect;
                ConnectionStabilizerService.ProbeTimeoutMs = Settings.ProbeTimeoutMs;
                ConnectionStabilizerService.NotifyNetworkSettingsChanged();
                settingsModalBackup = Settings.CloneModalSettings();
                Settings.DnsStatusMessage = "✓ Settings successfully saved and network conditions applied!";

                if (Settings.AutoCheckForUpdates && !wasAutoCheck)
                {
                    _ = CheckForUpdatesInternalAsync(isManual: false);
                }
                else if (Settings.IsAutoInstallUpdates && !wasAutoInstall && IsUpdateAvailable)
                {
                    _ = InstallUpdateInternalAsync(isManual: false);
                }
            });

            ResetSettingsCommand = new RelayCommand(() =>
            {
                Settings.ResetModalSettingsToDefaults();
                Settings.StartupStatusMessage = "Startup reset to defaults (click Save & Apply to persist).";
                Settings.DnsStatusMessage = "✓ Modal settings reset to defaults (Hotspot & client policies preserved). Click Save & Apply to persist.";
            });

            CheckForUpdatesCommand = new RelayCommand(
                async () => await CheckForUpdatesInternalAsync(isManual: true),
                () => CanCheckForUpdates);

            InstallUpdateCommand = new RelayCommand(
                async () => await InstallUpdateInternalAsync(isManual: true),
                () => CanInstallUpdate);

            CancelAutoUpdateCommand = new RelayCommand(() =>
            {
                try { _updateCts?.Cancel(); } catch { }
                IsUpdateAutoCountdownActive = false;
                IsUpdating = false;
                UpdateStatusMessage = IsUpdateAvailable
                    ? $"Update {LatestAvailableVersion} ready — click 'Update Now' when ready."
                    : $"Current version: {AppVersionString}";
            });

            DismissUpdateBannerCommand = new RelayCommand(() =>
            {
                try { if (IsUpdateAutoCountdownActive) _updateCts?.Cancel(); } catch { }
                IsUpdateAutoCountdownActive = false;
                IsUpdateBannerVisible = false;
            });

            OpenUpdatesSettingsCommand = new RelayCommand(() =>
            {
                if (!IsSettingsOpen)
                {
                    settingsModalBackup = Settings.CloneModalSettings();
                    IsSettingsOpen = true;
                }
                OnScrollToUpdatesRequested?.Invoke();
            });

            TestDohCommand = new RelayCommand(async () =>
            {
                Settings.IsDnsTesting = true;
                Settings.DnsStatusMessage = "Querying DNS-over-HTTPS provider...";
                var res = await _settingsService.TestDohAsync(Settings.CustomDohUrl);
                Settings.DnsStatusMessage = res.message;
                Settings.IsDnsTesting = false;
            });

            ApplyDohToAdapterCommand = new RelayCommand(async () =>
            {
                string adapter = ConnectedInterface?.InterfaceName ?? string.Empty;
                Settings.DnsStatusMessage = "Configuring adapter DNS...";
                var res = await _settingsService.ApplyDnsToAdapterAsync(
                    adapter,
                    Settings.SelectedDnsProvider,
                    Settings.IsSecureDnsEnabled,
                    Settings.CustomDohUrl);
                Settings.DnsStatusMessage = res.message;
            });

            RestoreDhcpDnsCommand = new RelayCommand(async () =>
            {
                string adapter = ConnectedInterface?.InterfaceName ?? string.Empty;
                Settings.DnsStatusMessage = "Restoring DHCP DNS...";
                var res = await _settingsService.RestoreDhcpDnsAsync(adapter);
                Settings.DnsStatusMessage = res.message;
            });

            TestCaptivePortalCommand = new RelayCommand(async () =>
            {
                Settings.IsCaptiveTesting = true;
                Settings.CaptivePortalStatusMessage = "Sending HTTP HEAD captive portal probe...";
                var res = await _settingsService.ProbeCaptivePortalAsync(Settings.CaptivePortalUrl, Settings.ProbeTimeoutMs);
                Settings.CaptivePortalStatusMessage = res.message;
                Settings.IsCaptiveTesting = false;
            });

            TestProxyCommand = new RelayCommand(async () =>
            {
                Settings.IsProxyTesting = true;
                Settings.ProxyStatusMessage = "Testing proxy routing...";
                var res = await _settingsService.TestProxyAsync(Settings);
                Settings.ProxyStatusMessage = res.message;
                Settings.IsProxyTesting = false;
            });

            OpenCaptiveBrowserCommand = new RelayCommand(() =>
            {
                string url = !string.IsNullOrWhiteSpace(Stabilizer.CaptivePortalRedirectUrl)
                    ? Stabilizer.CaptivePortalRedirectUrl
                    : (!string.IsNullOrWhiteSpace(Settings.CaptivePortalUrl) ? Settings.CaptivePortalUrl : "http://www.msftconnecttest.com/connecttest.txt");
                try
                {
                    if (Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
                        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                    {
                        Process.Start(new ProcessStartInfo { FileName = uri.AbsoluteUri, UseShellExecute = true });
                    }
                    else
                    {
                        Stabilizer.CaptivePortalNotice = "Invalid captive portal URL scheme. Only HTTP and HTTPS are permitted.";
                    }
                }
                catch (Exception ex)
                {
                    Stabilizer.CaptivePortalNotice = $"Could not launch browser: {ex.Message}";
                }
            });

            SetAnalyzerViewModeCommand = new RelayCommand(param => AnalyzerViewMode = param?.ToString() ?? "Spectrum");

            SetClientQosLimitCommand = new RelayCommand<HotspotClientInfo>(async client =>
            {
                if (client == null) return;
                string cleanMac = HotspotModel.NormalizeMac(client.MacAddress);
                string previousQos = (_settings?.ClientQosLimits != null && _settings.ClientQosLimits.TryGetValue(cleanMac, out var savedQos) && !string.IsNullOrEmpty(savedQos))
                    ? savedQos : "Unlimited";

                var res = await _hotspotService.SetClientQosLimitAsync(client.MacAddress, client.IpAddress, client.QosLimit);
                Hotspot.StatusMessage = res.message;
                if (!res.success)
                {
                    if (!res.message.Contains("no resolved IP", StringComparison.OrdinalIgnoreCase))
                    {
                        var handler = client.OnQosChanged;
                        client.OnQosChanged = null;
                        client.QosLimit = previousQos;
                        client.OnQosChanged = handler;
                    }
                    return;
                }

                if (_settings != null && !string.IsNullOrEmpty(cleanMac))
                {
                    _settings.ClientQosLimits ??= new(StringComparer.OrdinalIgnoreCase);
                    _settings.ClientQosLimits[cleanMac] = client.QosLimit;
                    _settingsService.SaveSettings(_settings);
                }
            });

            SetClientPriorityCommand = new RelayCommand<HotspotClientInfo>(async client =>
            {
                if (client == null) return;
                string cleanMac = HotspotModel.NormalizeMac(client.MacAddress);
                int previousPrio = (_settings?.ClientPriorities != null && _settings.ClientPriorities.TryGetValue(cleanMac, out int savedPrio) && savedPrio >= 1 && savedPrio <= 7)
                    ? savedPrio : 5;

                var res = await _hotspotService.SetClientPriorityAsync(client.MacAddress, client.IpAddress, client.Priority);
                Hotspot.StatusMessage = res.message;
                if (!res.success)
                {
                    if (!res.message.Contains("no resolved IP", StringComparison.OrdinalIgnoreCase))
                    {
                        var handler = client.OnPriorityChanged;
                        client.OnPriorityChanged = null;
                        client.Priority = previousPrio;
                        client.OnPriorityChanged = handler;
                    }
                    return;
                }

                if (_settings != null && !string.IsNullOrEmpty(cleanMac))
                {
                    _settings.ClientPriorities ??= new(StringComparer.OrdinalIgnoreCase);
                    _settings.ClientPriorities[cleanMac] = client.Priority;
                    _settingsService.SaveSettings(_settings);
                }
            });

            // ==================== SECURE CONNECT COMMANDS ====================
            ToggleSecureConnectCommand = new RelayCommand(() =>
            {
                SecureConnect.IsMasterEnabled = !SecureConnect.IsMasterEnabled;
            });

            ConnectToNetworkCommand = new RelayCommand<WifiNetwork>(async net =>
            {
                if (net == null) return;
                await ConnectToNetworkAsync(net);
            });

            ConnectToSavedProfileCommand = new RelayCommand<SavedWifiProfile>(async prof =>
            {
                if (prof == null) return;
                await ConnectToSavedProfileAsync(prof.Name);
            });

            SubmitPasswordConnectCommand = new RelayCommand(async () =>
            {
                await SubmitPasswordConnectAsync();
            });

            CancelPasswordPromptCommand = new RelayCommand(() =>
            {
                SecureConnect.IsPasswordPromptOpen = false;
                SecureConnect.PasswordPromptInput = "";
                SecureConnect.PasswordPromptSsid = "";
            });

            DisconnectNetworkCommand = new RelayCommand(async () =>
            {
                await DisconnectNetworkAsync();
            });

            ForgetProfileCommand = new RelayCommand<SavedWifiProfile>(async prof =>
            {
                if (prof == null) return;
                await ForgetProfileAsync(prof.Name);
            });

            ToggleSavedProfilePasswordCommand = new RelayCommand<SavedWifiProfile>(async profile =>
            {
                if (profile == null) return;
                if (profile.IsPasswordRevealed)
                {
                    profile.IsPasswordRevealed = false;
                    return;
                }

                if (string.IsNullOrEmpty(profile.Password))
                {
                    SecureConnect.StatusMessage = $"Retrieving saved key for '{profile.Name}'...";
                    string? pass = await SecureConnectService.GetProfilePasswordAsync(profile.Name);
                    profile.Password = pass ?? "[Open Network / No Key]";
                }
                profile.IsPasswordRevealed = true;
                SecureConnect.StatusMessage = $"Password revealed for '{profile.Name}'.";
            });

            CopySavedProfilePasswordCommand = new RelayCommand<SavedWifiProfile>(async profile =>
            {
                if (profile == null) return;
                string? pass = profile.Password;
                if (string.IsNullOrEmpty(pass))
                {
                    pass = await SecureConnectService.GetProfilePasswordAsync(profile.Name);
                    profile.Password = pass ?? "[Open Network / No Key]";
                }

                if (!string.IsNullOrEmpty(pass) && pass != "[Open Network / No Key]")
                {
                    System.Windows.Clipboard.SetText(pass);
                    SecureConnect.StatusMessage = $"✓ Password for '{profile.Name}' copied to clipboard.";
                }
                else
                {
                    SecureConnect.StatusMessage = $"Profile '{profile.Name}' has no security key.";
                }
            });

            RefreshSecureConnectNetworksCommand = new RelayCommand(async () => await RefreshSecureConnectNetworksAsync(forceNative: true));

            OpenSecureConnectMiniWindowCommand = new RelayCommand(OpenSecureConnectMiniWindow);
            OpenNetworkInfoWindowCommand = new RelayCommand(OpenNetworkInfoWindow);

            ToggleTopmostMiniWindowCommand = new RelayCommand(() =>
            {
                if (_miniWindow != null)
                {
                    _miniWindow.Topmost = !_miniWindow.Topmost;
                    SecureConnect.IsTopmost = _miniWindow.Topmost;
                }
                else
                {
                    SecureConnect.IsTopmost = !SecureConnect.IsTopmost;
                }
            });

            EnableWifiRadioCommand = new RelayCommand(async () => await EnableWifiRadioAsync());
            OpenHiddenJoinCommand = new RelayCommand(() =>
            {
                SecureConnect.HiddenSsidInput = "";
                SecureConnect.HiddenPasswordInput = "";
                SecureConnect.HiddenIsNonBroadcast = true;
                SecureConnect.IsHiddenJoinOpen = !SecureConnect.IsHiddenJoinOpen;
            });
            CancelHiddenJoinCommand = new RelayCommand(() =>
            {
                SecureConnect.IsHiddenJoinOpen = false;
                SecureConnect.HiddenPasswordInput = "";
            });
            SubmitHiddenJoinCommand = new RelayCommand(async () => await SubmitHiddenJoinAsync());
            EditSavedProfilePasswordCommand = new RelayCommand<SavedWifiProfile>(prof =>
            {
                if (prof == null) return;
                OpenPasswordPromptForSsid(prof.Name, prof.Authentication, "AES", isEditingExisting: true);
            });
            OpenCaptivePortalCommand = new RelayCommand(() =>
            {
                string url = !string.IsNullOrWhiteSpace(SecureConnect.CaptivePortalRedirectUrl)
                    ? SecureConnect.CaptivePortalRedirectUrl
                    : (!string.IsNullOrWhiteSpace(_settings?.CaptivePortalUrl) ? _settings.CaptivePortalUrl : "http://www.msftconnecttest.com/connecttest.txt");
                try
                {
                    Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                }
                catch (Exception ex)
                {
                    SecureConnect.StatusMessage = $"Could not open portal: {ex.Message}";
                }
            });

            ConnectionStabilizerService.ApplyStartupBootGraceIfNeeded();

            // Windows Startup Automation: Auto-start Hotspot / Stabilizer if configured
            if (_settings.AutoStartHotspotOnLaunch)
            {
                _ = Task.Run(async () =>
                {
                    await Task.Delay(2500);
                    Application.Current?.Dispatcher.InvokeAsync(() =>
                    {
                        if (!Hotspot.IsRunning && Hotspot.State == HotspotState.Off)
                            _ = ToggleHotspotAsync();
                    });
                });
            }

            if (_settings.AutoStartStabilizerOnLaunch)
            {
                _ = Task.Run(async () =>
                {
                    await Task.Delay(3000);
                    if (!Stabilizer.IsKeepAliveActive)
                    {
                        Application.Current?.Dispatcher?.Invoke(() => ToggleKeepAliveCommand.Execute(null));
                    }
                });
            }

            // Instant OS network change notification (fires in <50ms when Wi-Fi or upstream adapter changes)
            _lastActiveNetworkSignature = GetActiveNetworkSignature();
            // NetworkChange callbacks run on a thread-pool thread; marshal before touching models/settings.
            _networkAddressChangedHandler = (s, e) => Application.Current?.Dispatcher.InvokeAsync(OnNetworkChanged);
            _networkAvailabilityChangedHandler = (s, e) => Application.Current?.Dispatcher.InvokeAsync(OnNetworkChanged);
            NetworkChange.NetworkAddressChanged += _networkAddressChangedHandler;
            NetworkChange.NetworkAvailabilityChanged += _networkAvailabilityChangedHandler;

            _powerModeChangedHandler = (s, e) =>
            {
                if (e.Mode == PowerModes.Suspend)
                {
                    ConnectionStabilizerService.NotifySystemSuspend();
                }
                else if (e.Mode == PowerModes.Resume)
                {
                    ConnectionStabilizerService.NotifySystemResume(25);
                    _weakRoamingSamples = 0;
                    _resetCooldownSeconds = Math.Max(_resetCooldownSeconds, 15);
                    _ = Task.Run(async () =>
                    {
                        await Task.Delay(3500).ConfigureAwait(false);
                        if (_isDisposed) return;
                        if (SecureConnect.IsMasterEnabled && SecureConnect.IsFullPowerActive)
                            SecureConnectService.ReassertPowerPolicyOnWake();
                        Application.Current?.Dispatcher.InvokeAsync(async () =>
                        {
                            if (_isDisposed) return;
                            await PerformScanAsync();
                            await RefreshSecureConnectProfilesAsync();

                            // Single-shot post-wake re-attach if Windows did not restore saved Wi-Fi association automatically.
                            if (SecureConnect.IsMasterEnabled &&
                                !ConnectionStabilizerService.UserDisconnectedWifi &&
                                !SecureConnect.IsConnecting &&
                                !SecureConnect.IsRadioOff)
                            {
                                string? adapter = ResolveSecureConnectWifiAdapter();
                                var (connNow, _) = NativeWlanService.GetCurrentConnection(adapter);
                                if (!connNow)
                                {
                                    await Task.Delay(4000);
                                    if (_isDisposed || ConnectionStabilizerService.UserDisconnectedWifi || SecureConnect.IsConnecting) return;
                                    var (connAfter, _) = NativeWlanService.GetCurrentConnection(adapter);
                                    if (!connAfter)
                                    {
                                        await PerformScanAsync();
                                        await RefreshSecureConnectProfilesAsync();
                                        var candidate = SecureConnect.SavedProfiles.FirstOrDefault(p => p.IsAvailable);
                                        if (candidate != null)
                                        {
                                            SecureConnect.StatusMessage = $"Reconnecting '{candidate.Name}' after system wake...";
                                            await ConnectToSavedProfileAsync(candidate.Name, allowKeyRecoveryPrompt: false);
                                        }
                                    }
                                }
                            }
                        });
                    });
                }
            };
            try { SystemEvents.PowerModeChanged += _powerModeChangedHandler; } catch { }

            // Periodic Git update check every 6 hours + optional launch check
            _updateCheckTimer = new DispatcherTimer { Interval = TimeSpan.FromHours(6) };
            _updateCheckTimer.Tick += async (s, e) =>
            {
                if (Settings.AutoCheckForUpdates && CanCheckForUpdates)
                {
                    await CheckForUpdatesInternalAsync(isManual: false);
                }
            };
            _updateCheckTimer.Start();

            if (_settings.AutoCheckForUpdates)
            {
                _ = Task.Run(async () =>
                {
                    await Task.Delay(6000).ConfigureAwait(false);
                    if (_isDisposed) return;
                    await Application.Current!.Dispatcher.InvokeAsync(async () =>
                    {
                        if (!_isDisposed && Settings.AutoCheckForUpdates)
                        {
                            await CheckForUpdatesInternalAsync(isManual: false);
                        }
                    });
                });
            }

            // Wi-Fi scanner timer: runs every 4 seconds on UI Dispatcher
            _scanTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
            _scanTimer.Tick += async (s, e) => await PerformScanAsync();

            // Settings auto-save debounce timer: flushes pending keystroke edits to disk after 500ms of inactivity
            _settingsDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _settingsDebounceTimer.Tick += (s, e) =>
            {
                _settingsDebounceTimer.Stop();
                if (_settings != null)
                {
                    _settingsService.SaveSettings(_settings);
                }
            };

            // Real-time adapter traffic monitor & client refresh timer: runs every 1 second
            _trafficTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _trafficTimer.Tick += async (s, e) =>
            {
                // A 1-second async tick must never overlap with a previous in-flight tick.
                if (Interlocked.Exchange(ref _watchdogTickBusy, 1) != 0) return;
                try
                {
                    CurrentTraffic = _networkMonitorService.GetCurrentTraffic();
                    CheckFastWifiState(force: false);

                    // Sample RSSI for Signal Strength vs Time Timeline (prefer true driver RSSI when available)
                    if (ConnectedInterface != null && ConnectedInterface.Signal > 0 && !string.IsNullOrWhiteSpace(ConnectedInterface.Ssid) && !ConnectedInterface.Ssid.StartsWith("Disconnected", StringComparison.OrdinalIgnoreCase))
                    {
                        int realDbm = ConnectedInterface.Rssi > -100 && ConnectedInterface.Rssi < 0
                            ? ConnectedInterface.Rssi
                            : (ConnectedInterface.Signal / 2) - 100;
                        RssiHistory.Add(new RssiHistoryPoint(realDbm, ConnectedInterface.Signal, ConnectedInterface.Ssid));
                        while (RssiHistory.Count > 120 || (RssiHistory.Count > 0 && (DateTime.Now - RssiHistory[0].Timestamp).TotalSeconds > 120))
                        {
                            RssiHistory.RemoveAt(0);
                        }
                    }

                    // Update Hotspot live session uptime counter
                    if (Hotspot.IsRunning && Hotspot.StartedAt.HasValue)
                    {
                        var span = DateTime.Now - Hotspot.StartedAt.Value;
                        Hotspot.UptimeText = span.TotalHours >= 1
                            ? $"{(int)span.TotalHours:D2}h {span.Minutes:D2}m {span.Seconds:D2}s"
                            : $"{span.Minutes:D2}m {span.Seconds:D2}s";
                    }
                    else if (Hotspot.IsRunning)
                    {
                        Hotspot.StartedAt = DateTime.Now;
                        Hotspot.UptimeText = "00m 01s";
                    }
                    else
                    {
                        Hotspot.UptimeText = "Stopped";
                    }

                    // If a reset is actively executing, completely suspend health check, watchdog, and refresh
                    if (_isResettingInProgress)
                    {
                        Hotspot.IsResetCountdownActive = false;
                        _noDataCountSeconds = 0;
                        _inTransitionCountSeconds = 0;
                        _unknownStateCountSeconds = 0;
                        return;
                    }

                    // --- Hotspot Health Check & 15s Stuck Reset Countdown ---
                    if (Hotspot.IsResetCountdownActive)
                    {
                        // If data flow is restored on any device during countdown, dismiss countdown automatically
                        if (Hotspot.Clients.Count > 0 && Hotspot.Clients.Any(c => c.IsGettingData))
                        {
                            Hotspot.IsResetCountdownActive = false;
                            _noDataCountSeconds = 0;
                            Hotspot.StatusMessage = $"✓ Data flow restored ({Hotspot.Clients.Count(c => c.IsGettingData)}/{Hotspot.Clients.Count} devices active). Auto-reset dismissed.";
                        }
                        else
                        {
                            Hotspot.ResetCountdownSeconds--;
                            if (Hotspot.ResetCountdownSeconds <= 0)
                            {
                                Hotspot.IsResetCountdownActive = false;
                                _inTransitionCountSeconds = 0;
                                _unknownStateCountSeconds = 0;
                                _noDataCountSeconds = 0;

                                // One backoff gate for every watchdog trigger (data flow,
                                // infrastructure, stuck transition, unknown tethering state).
                                if (_consecutiveResetCount >= 3)
                                {
                                    Hotspot.StatusMessage = "⚠️ Watchdog paused after 3 consecutive resets. Check upstream network.";
                                    _resetCooldownSeconds = 90;
                                    _consecutiveResetCount = 0;
                                }
                                else
                                {
                                    await PerformHotspotResetAsync(_resetTriggerReason);
                                }
                            }
                            else
                            {
                                int totalDevs = Hotspot.Clients.Count;
                                Hotspot.ResetCountdownMessage = totalDevs > 0
                                    ? $"⚠️ All {totalDevs} device(s) connected to the hotspot are not getting data. Auto-resetting in {Hotspot.ResetCountdownSeconds}s to restore data flow (Click 'Cancel Auto-Reset' to dismiss)..."
                                    : $"⚠️ Hotspot is unresponsive or stalled ({_resetTriggerReason}). Auto-resetting in {Hotspot.ResetCountdownSeconds}s to restore service (Click 'Cancel Auto-Reset' to dismiss)...";
                            }
                        }
                    }
                    else
                    {
                        if (_resetCooldownSeconds > 0)
                        {
                            _resetCooldownSeconds--;
                        }
                        else if (Hotspot.IsHealthCheckEnabled && !_isUserActionInProgress && Hotspot.IsRunning && Hotspot.State == HotspotState.On)
                        {
                            int thresholdSec = Math.Max(2, Hotspot.WatchdogIntervalSeconds);

                            // 1. Continuous Connected Client Data Flow Watchdog
                            int totalDevices = Hotspot.Clients.Count;
                            if (totalDevices > 0)
                            {
                                int workingCount = Hotspot.Clients.Count(c => c.IsGettingData);
                                Hotspot.ActiveDataClientCount = workingCount;

                                if (workingCount == 0)
                                {
                                    bool isUpstreamAvailable = await HotspotService.CheckInternetAvailableAsync();
                                    if (!isUpstreamAvailable)
                                    {
                                        Hotspot.DataHealthStatus = "⚠️ Upstream Internet Offline (Auto-reset suspended)";
                                        _noDataCountSeconds = 0;
                                    }
                                    else if (_consecutiveResetCount >= 3)
                                    {
                                        Hotspot.DataHealthStatus = "⚠️ Watchdog paused: 3 consecutive resets completed without restoring data. Check upstream network.";
                                        _resetCooldownSeconds = 90;
                                        _consecutiveResetCount = 0;
                                        _noDataCountSeconds = 0;
                                    }
                                    else
                                    {
                                        // All devices connected to the hotspot have 0 data flow!
                                        _noDataCountSeconds++;
                                        if (_noDataCountSeconds >= thresholdSec)
                                        {
                                            _resetTriggerReason = $"Watchdog: No Client Data Flow ({totalDevices} device{(totalDevices == 1 ? "" : "s")})";
                                            Hotspot.IsResetCountdownActive = true;
                                            Hotspot.ResetCountdownSeconds = 15;
                                            Hotspot.ResetCountdownMessage = $"⚠️ All {totalDevices} device(s) connected to the hotspot are not getting data ({thresholdSec}s watchdog check reached). Auto-resetting Hotspot in 15s to restore data flow (Click 'Cancel Auto-Reset' to dismiss)...";
                                            _noDataCountSeconds = 0;
                                        }
                                    }
                                }
                                else
                                {
                                    _noDataCountSeconds = 0;
                                    _consecutiveResetCount = 0;
                                }
                            }
                            else
                            {
                                _noDataCountSeconds = 0;
                            }

                            // 2. Continuous Hotspot Infrastructure & Virtual Adapter / DHCP Health Check
                            var (infraOk, infraMsg) = HotspotService.CheckHotspotInfrastructureHealth(Hotspot.IsRunning);
                            if (!infraOk)
                            {
                                _unknownStateCountSeconds++;
                                if (_unknownStateCountSeconds >= thresholdSec)
                                {
                                    _resetTriggerReason = $"Watchdog: {infraMsg}";
                                    Hotspot.IsResetCountdownActive = true;
                                    Hotspot.ResetCountdownSeconds = 15;
                                    Hotspot.ResetCountdownMessage = $"⚠️ Hotspot infrastructure stalled ({infraMsg}). Auto-resetting in 15s to repair service (Click 'Cancel Auto-Reset' to dismiss)...";
                                    _unknownStateCountSeconds = 0;
                                }
                            }
                            // 3. Hotspot OS tethering operational state health check
                            else if (Hotspot.State == HotspotState.InTransition)
                            {
                                _inTransitionCountSeconds++;
                                if (_inTransitionCountSeconds >= thresholdSec)
                                {
                                    _resetTriggerReason = "Watchdog: Hotspot Stuck in Transition";
                                    Hotspot.IsResetCountdownActive = true;
                                    Hotspot.ResetCountdownSeconds = 15;
                                    Hotspot.ResetCountdownMessage = $"⚠️ Hotspot is stuck in transition ({thresholdSec}s watchdog check reached). Auto-resetting in 15s...";
                                    _inTransitionCountSeconds = 0;
                                }
                            }
                            else if (Hotspot.State == HotspotState.Unknown && (_wasExplicitlyStarted || Hotspot.IsRunning))
                            {
                                _unknownStateCountSeconds++;
                                if (_unknownStateCountSeconds >= thresholdSec)
                                {
                                    _resetTriggerReason = "Watchdog: SoftAP Tethering Error";
                                    Hotspot.IsResetCountdownActive = true;
                                    Hotspot.ResetCountdownSeconds = 15;
                                    Hotspot.ResetCountdownMessage = $"⚠️ Hotspot service reported unrecoverable error for {thresholdSec}s. Auto-resetting in 15s...";
                                    _unknownStateCountSeconds = 0;
                                }
                            }
                            else
                            {
                                _inTransitionCountSeconds = 0;
                                _unknownStateCountSeconds = 0;
                            }
                        }
                        else if (!Hotspot.IsRunning || !Hotspot.IsHealthCheckEnabled)
                        {
                            _inTransitionCountSeconds = 0;
                            _unknownStateCountSeconds = 0;
                            _noDataCountSeconds = 0;
                        }
                    }

                    // Continuous Link Speed update for Active Reconnect & Stabilizer
                    _stabilizerService.UpdateActiveLinkSpeed(Stabilizer);

                    // Continuous Live Jitter Diagnostics & Packet RTT Sampling (RFC 3550 delay variation)
                    try
                    {
                        string? targetHost = ConnectedInterface?.Gateway;
                        if (string.IsNullOrWhiteSpace(targetHost) || targetHost == "-" || targetHost == "0.0.0.0")
                        {
                            targetHost = "1.1.1.1";
                            LiveJitter.TargetGateway = "1.1.1.1";
                        }
                        else
                        {
                            LiveJitter.TargetGateway = targetHost;
                        }

                        // Offload ICMP probe with 1000ms timeout so >150ms bufferbloat spikes classify cleanly in >60ms bin
                        double sampleRtt = await Task.Run(async () =>
                        {
                            try
                            {
                                var sw = Stopwatch.StartNew();
                                var reply = await _liveJitterPing.SendPingAsync(targetHost, 1000);
                                sw.Stop();
                                if (reply.Status == IPStatus.Success)
                                {
                                    return reply.RoundtripTime > 0
                                        ? (double)reply.RoundtripTime
                                        : Math.Max(0.1, Math.Round(sw.Elapsed.TotalMilliseconds, 2));
                                }
                            }
                            catch { }
                            return -1.0;
                        });

                        if (sampleRtt > 0)
                        {
                            LiveJitter.CurrentRttMs = sampleRtt;
                            if (_lastLiveRtt > 0)
                            {
                                // RFC 3550 delay variation: J = J + (|D(i-1, i)| - J) / 16.0
                                double diff = Math.Abs(sampleRtt - _lastLiveRtt);
                                _accumJitter += (diff - _accumJitter) / 16.0;
                            }
                            else
                            {
                                _accumJitter = 0.0;
                            }
                            _lastLiveRtt = sampleRtt;
                            LiveJitter.JitterMs = _accumJitter;

                            _rttSamples.Add(sampleRtt);
                            while (_rttSamples.Count > 120) _rttSamples.RemoveAt(0);

                            LiveJitter.MinRttMs = _rttSamples.Min();
                            LiveJitter.MaxRttMs = _rttSamples.Max();
                            LiveJitter.AvgRttMs = _rttSamples.Average();
                            LiveJitter.TotalSamples++;

                            // Map sample into rolling 300-packet RTT histogram (5 tiers)
                            int binIndex = sampleRtt switch
                            {
                                < 5.0 => 0,
                                < 15.0 => 1,
                                < 30.0 => 2,
                                < 60.0 => 3,
                                _ => 4
                            };

                            if (binIndex >= 0 && binIndex < RttHistogramBins.Count)
                            {
                                RttHistogramBins[binIndex].Count++;
                                _histogramWindow.Enqueue(binIndex);
                                while (_histogramWindow.Count > 300)
                                {
                                    int expired = _histogramWindow.Dequeue();
                                    if (expired >= 0 && expired < RttHistogramBins.Count && RttHistogramBins[expired].Count > 0)
                                        RttHistogramBins[expired].Count--;
                                }
                            }

                            int totalBinCounts = RttHistogramBins.Sum(b => b.Count);
                            if (totalBinCounts > 0)
                            {
                                foreach (var bin in RttHistogramBins)
                                {
                                    bin.Percentage = (bin.Count * 100.0) / totalBinCounts;
                                }
                            }

                            LiveJitter.PacketLossPercent = LiveJitter.TotalSamples > 0
                                ? Math.Round((_lostPingCount * 100.0) / (LiveJitter.TotalSamples + _lostPingCount), 1)
                                : 0;

                            LiveJitter.StatusDetail = $"RFC 3550 Delay Variation: {_accumJitter:F2} ms • Target: {LiveJitter.TargetGateway} • Min/Avg/Max: {LiveJitter.MinRttMs:F1}/{LiveJitter.AvgRttMs:F1}/{LiveJitter.MaxRttMs:F1} ms";
                            LiveJitter.UpdateQuality();
                        }
                        else
                        {
                            _lostPingCount++;
                            LiveJitter.PacketLossPercent = (LiveJitter.TotalSamples + _lostPingCount) > 0
                                ? Math.Round((_lostPingCount * 100.0) / (LiveJitter.TotalSamples + _lostPingCount), 1)
                                : 0;
                            LiveJitter.UpdateQuality();
                        }
                    }
                    catch { }

                    // Hotspot auto-refresh and Anti-Idle Keep-Alive watchdog (cadence: 2s to reduce CPU & disk I/O on HDDs)
                    _hotspotRefreshCounter++;
                    int refreshThreshold = 2;
                    if (_hotspotRefreshCounter >= refreshThreshold)
                    {
                        _hotspotRefreshCounter = 0;

                        // 1. Anti-Idle Heartbeat Pulse: while Hotspot is running with 0 clients, send UDP pulse every 30s
                        if (Hotspot.IsRunning && Hotspot.Clients.Count == 0 && (Hotspot.NeverSleep247Hotspot || Hotspot.KeepHotspotAlive))
                        {
                            _antiIdlePulseCounter++;
                            if (_antiIdlePulseCounter >= 15) // 15 * 2s = 30 seconds
                            {
                                _antiIdlePulseCounter = 0;
                                _ = Task.Run(async () => await HotspotService.SendAntiIdlePulseAsync(HotspotService.DetectOptimalIcsSubnet()));
                            }
                        }
                        else
                        {
                            _antiIdlePulseCounter = 0;
                        }

                        // 2. Anti-Idle Keep-Alive / 24/7 Always-On: if Windows auto-stopped the hotspot while user intended it to run
                        bool shouldBeRunning = !_explicitlyStoppedByUser && (_wasExplicitlyStarted || Hotspot.NeverSleep247Hotspot);
                        if (shouldBeRunning && (Hotspot.NeverSleep247Hotspot || Hotspot.KeepHotspotAlive) && !Hotspot.IsBusy && Hotspot.State == HotspotState.Off && _wasExplicitlyStarted &&
                            (DateTime.UtcNow - _lastAutoHotspotRestart).TotalSeconds >= 30)
                        {
                            _lastAutoHotspotRestart = DateTime.UtcNow;
                            Hotspot.StatusMessage = "⚡ 24/7 Always-On Guard: Reactivating Hotspot (Prevented Windows Idle Shutdown)...";
                            Hotspot.AddResetLog($"⚡ 24/7 Always-On: Reactivated Hotspot at {DateTime.Now:HH:mm:ss} (0 connected clients). Hotspot remains active for the next day.");
                            var autoRes = await _hotspotService.StartHotspotAsync();
                            if (autoRes.success)
                            {
                                Hotspot.StartedAt = DateTime.Now;
                                if (Hotspot.IsForceMaxWifiPowerEnabled)
                                    _ = LegacyAdapterBoosterService.ApplyMaxWifiPowerAsync(true);
                                if (Hotspot.IsLegacyAdapterBoostEnabled)
                                    _ = LegacyAdapterBoosterService.ApplyLegacyAdapterBoostAsync(true);
                            }
                            await RefreshHotspotAsync(false);
                        }
                        else if (Hotspot.IsRunning && !Hotspot.IsBusy)
                        {
                            await RefreshHotspotAsync(false);
                        }
                    }
                }
                catch { }
                finally { Interlocked.Exchange(ref _watchdogTickBusy, 0); }
            };
            _trafficTimer.Start();

            // Initialize available hotspot channels (default to Ethernet / cable mode until scan completes)
            UpdateAvailableHotspotChannels(0);

            // Queue initial scans safely on UI dispatcher after window load
            Application.Current?.Dispatcher.InvokeAsync(async () =>
            {
                App.LogStartupMilestone("First Background Dispatcher Idle Tick");
                App.FlushStartupMilestones();
                await PerformScanAsync();
                await RefreshHotspotAsync();
                await RefreshSecureConnectProfilesAsync();
                UpdateScanTimerInterval();
            }, DispatcherPriority.Background);

            App.LogStartupMilestone("MainViewModel ctor exit");
        }

        public static string GetActiveNetworkSignature()
        {
            try
            {
                var ifaces = NetworkInterface.GetAllNetworkInterfaces();
                var physical = ifaces.Where(i => i.OperationalStatus == OperationalStatus.Up &&
                    i.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                    !i.Description.Contains("Virtual", StringComparison.OrdinalIgnoreCase) &&
                    !i.Description.Contains("Direct", StringComparison.OrdinalIgnoreCase) &&
                    !i.Name.Contains("Local Area Connection*")).ToList();

                // Prioritize adapter holding active IPv4 Default Gateway carrying internet transit
                var gatewayAdapter = physical.FirstOrDefault(i =>
                {
                    try
                    {
                        var props = i.GetIPProperties();
                        return props?.GatewayAddresses != null &&
                               props.GatewayAddresses.Any(g => g.Address != null &&
                                                              g.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork &&
                                                              !g.Address.Equals(System.Net.IPAddress.Any) &&
                                                              !g.Address.Equals(System.Net.IPAddress.None));
                    }
                    catch { return false; }
                });

                var activeEth = physical.FirstOrDefault(i => i.NetworkInterfaceType == NetworkInterfaceType.Ethernet);
                var activeWifi = physical.FirstOrDefault(i => i.NetworkInterfaceType == NetworkInterfaceType.Wireless80211);
                var primary = gatewayAdapter ?? activeEth ?? activeWifi ?? physical.FirstOrDefault();

                if (primary != null)
                {
                    var props = primary.GetIPProperties();
                    var gw = props.GatewayAddresses?.FirstOrDefault(g => g.Address != null &&
                        g.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork &&
                        !g.Address.Equals(System.Net.IPAddress.Any) && !g.Address.Equals(System.Net.IPAddress.None));
                    string gwIp = gw?.Address.ToString() ?? "0.0.0.0";
                    return $"{gwIp}|{primary.Id}";
                }
            }
            catch { }
            return string.Empty;
        }

        private void OnNetworkChanged()
        {
            CheckFastWifiState(force: true);

            string currentSig = GetActiveNetworkSignature();
            if (!string.IsNullOrEmpty(currentSig) && !string.IsNullOrEmpty(_lastActiveNetworkSignature) &&
                !string.Equals(currentSig, _lastActiveNetworkSignature, StringComparison.OrdinalIgnoreCase))
            {
                // Upstream connection changed mid-session: clear active in-memory speed test so stale metrics are not used
                SpeedMetrics.DownloadMbps = 0;
                SpeedMetrics.UploadMbps = 0;
                ResetLiveJitterMetrics();

                // Re-evaluate bufferbloat throttles with the new network scope
                var (downVal, upVal, netChanged) = GetScopedMeasuredSpeeds();
                var (downBits, upBits) = Hotspot.GetBufferbloatThrottleBits(downVal, upVal, netChanged);
                HotspotPriorityService.BufferbloatDownThrottleRateBits = downBits;
                HotspotPriorityService.BufferbloatUpThrottleRateBits = upBits;

                if (Hotspot.IsRunning && HotspotPriorityService.IsPriorityEngaged)
                {
                    TriggerPriorityEngage($"🛡️ Network changed: Anti-bufferbloat updated ({Hotspot.BufferbloatHeadroomText})");
                }
            }
            _lastActiveNetworkSignature = currentSig;
        }

        private (double? down, double? up, bool networkChanged) GetScopedMeasuredSpeeds()
        {
            if (SpeedMetrics.DownloadMbps > 1.0)
            {
                return (SpeedMetrics.DownloadMbps, SpeedMetrics.UploadMbps > 0.5 ? SpeedMetrics.UploadMbps : null, false);
            }

            if (_settings.MeasuredDownloadMbps > 1.0 && _settings.MeasuredSpeedTimestampUtc.HasValue)
            {
                if (DateTime.UtcNow - _settings.MeasuredSpeedTimestampUtc.Value < TimeSpan.FromHours(24))
                {
                    string currentSig = GetActiveNetworkSignature();
                    if (!string.IsNullOrEmpty(currentSig) &&
                        string.Equals(currentSig, _settings.MeasuredNetworkSignature, StringComparison.OrdinalIgnoreCase))
                    {
                        return (_settings.MeasuredDownloadMbps, _settings.MeasuredUploadMbps > 0.5 ? _settings.MeasuredUploadMbps : null, false);
                    }
                    else if (!string.IsNullOrEmpty(currentSig) && !string.IsNullOrEmpty(_settings.MeasuredNetworkSignature))
                    {
                        // Network changed: invalidates prior measurement to prevent under-clamping
                        return (null, null, true);
                    }
                }
            }

            return (null, null, false);
        }

        public void UpdateAvailableHotspotChannels(int activeChannel)
        {
            var previousChoice = HotspotChannelChoice;
            AvailableHotspotChannels.Clear();

            if (activeChannel > 0)
            {
                bool is5G = activeChannel > 14;
                string activeBand = is5G ? "5 GHz" : "2.4 GHz";
                string activeSsid = !string.IsNullOrWhiteSpace(ConnectedInterface?.Ssid) ? ConnectedInterface.Ssid : "Wi-Fi";

                // Connected to Wi-Fi: Single-Channel Concurrency applies
                AvailableHotspotChannels.Add($"Auto / Synchronized ({activeBand} Channel {activeChannel} • Zero Packet Loss)");
                if (is5G)
                {
                    AvailableHotspotChannels.Add($"5 GHz Band (Synchronized to Channel {activeChannel} • {activeSsid})");
                    AvailableHotspotChannels.Add("2.4 GHz Band (Cross-Band Mode • ⚠️ Warning: May drop beacons/packets)");
                }
                else
                {
                    AvailableHotspotChannels.Add($"2.4 GHz Band (Synchronized to Channel {activeChannel} • {activeSsid})");
                    AvailableHotspotChannels.Add("5 GHz Band (Cross-Band Mode • ⚠️ Warning: May drop beacons/packets)");
                }
            }
            else
            {
                // On Ethernet / Cable or disconnected from Wi-Fi
                AvailableHotspotChannels.Add("Auto / Any Band (Recommended)");
                AvailableHotspotChannels.Add("2.4 GHz Band (Standard Compatibility)");
                AvailableHotspotChannels.Add("5 GHz Band (High Speed 5 GHz • Auto-channel)");
            }

            if (!string.IsNullOrEmpty(previousChoice) && AvailableHotspotChannels.Contains(previousChoice))
            {
                HotspotChannelChoice = previousChoice;
            }
            else
            {
                HotspotChannelChoice = AvailableHotspotChannels.FirstOrDefault() ?? "Auto / Any Band (Recommended)";
            }

            UpdateHotspotBandConflictState();
        }

        public void UpdateHotspotBandConflictState()
        {
            if (IsWifiConnected && ConnectedInterface != null && ConnectedInterface.Channel > 0)
            {
                int ch = ConnectedInterface.Channel;
                bool isUplink5G = ch > 14;
                string choice = HotspotChannelChoice ?? string.Empty;

                // DFS Radar Channel Check (Channels 52-144)
                if (ch >= 52 && ch <= 144)
                {
                    IsDfsChannelActive = true;
                    DfsChannelWarning = $"⚠️ Upstream Wi-Fi is connected to DFS radar Channel {ch}. Under FCC/ETSI regulations, Windows SoftAP cannot transmit beacons on DFS frequencies. Client devices may not see the hotspot SSID. Switch your router to non-DFS channels (36-48, 149-165) or use Ethernet.";
                }
                else
                {
                    IsDfsChannelActive = false;
                    DfsChannelWarning = string.Empty;
                }

                // Hardware Multi-Channel Concurrency (MCC) Conflict Check
                bool isChoice24G = choice.Contains("2.4 GHz") && !choice.Contains("5 GHz");
                bool isChoice5G = choice.Contains("5 GHz") && !choice.Contains("2.4 GHz");

                if (isUplink5G && isChoice24G)
                {
                    HasHotspotBandConflict = true;
                    HotspotBandConflictWarning = $"⚠️ Cross-Band Concurrency Conflict: Your Wi-Fi uplink is on 5 GHz (Channel {ch}), but Hotspot is set to 2.4 GHz. Single-radio adapters cannot transmit on both frequencies without severe time-slicing packet drops. Client devices will fail to see the SSID or fail to connect (handshake/DHCP timeout).";
                    HotspotBandConflictResolutionText = $"⚡ Auto-Sync to 5 GHz Channel {ch} (Zero Drops)";
                }
                else if (!isUplink5G && isChoice5G)
                {
                    HasHotspotBandConflict = true;
                    HotspotBandConflictWarning = $"⚠️ Cross-Band Concurrency Conflict: Your Wi-Fi uplink is on 2.4 GHz (Channel {ch}), but Hotspot is set to 5 GHz. Single-radio adapters time-slicing between bands will drop beacon frames and connection requests.";
                    HotspotBandConflictResolutionText = $"⚡ Auto-Sync to 2.4 GHz Channel {ch} (Zero Drops)";
                }
                else
                {
                    HasHotspotBandConflict = false;
                    HotspotBandConflictWarning = string.Empty;
                    HotspotBandConflictResolutionText = string.Empty;
                }
            }
            else
            {
                HasHotspotBandConflict = false;
                HotspotBandConflictWarning = string.Empty;
                HotspotBandConflictResolutionText = string.Empty;
                IsDfsChannelActive = false;
                DfsChannelWarning = string.Empty;
            }
        }

        public async Task AutoFixBandConflictAsync()
        {
            if (AvailableHotspotChannels.Count > 0)
            {
                HotspotChannelChoice = AvailableHotspotChannels[0];
                UpdateHotspotBandConflictState();

                if (Hotspot.IsRunning)
                {
                    Hotspot.StatusMessage = $"⚡ Hotspot synchronized to {HotspotChannelChoice}. Reconfiguring SoftAP to eliminate MCC packet loss...";
                    await SaveHotspotConfigAsync();
                }
                else
                {
                    Hotspot.StatusMessage = $"⚡ Hotspot synchronized to {HotspotChannelChoice} (Single-Channel Concurrency). Ready to start with 0% beacon drops.";
                }
            }
        }

        private DateTime _lastSecureConnectHwScanUtc = DateTime.MinValue;

        public async Task PerformScanAsync()
        {
            if (IsScanning) return;
            IsScanning = true;
            ScanStatus = "Scanning Wi-Fi channels...";

            try
            {
                var connInfo = await Task.Run(() => _scannerService.GetConnectedInterfaceInfo());
                bool isSecureConnectFocused = (CurrentTab == "SecureConnect" || _miniWindow != null) && CurrentTab != "Analyzer";
                bool isWifiUp = !string.IsNullOrWhiteSpace(connInfo.Ssid) && !connInfo.Ssid.StartsWith("Disconnected", StringComparison.OrdinalIgnoreCase);
                bool triggerHwScan = true;
                if (isSecureConnectFocused && isWifiUp)
                {
                    if ((DateTime.UtcNow - _lastSecureConnectHwScanUtc).TotalSeconds < 12)
                    {
                        triggerHwScan = false;
                    }
                }
                if (triggerHwScan) _lastSecureConnectHwScanUtc = DateTime.UtcNow;

                var scanResults = await _scannerService.ScanNetworksAsync(connInfo, _settings?.ScanCadenceSeconds ?? 4, triggerHwScan);
                var ratings24 = await Task.Run(() => _analysisService.Analyze24GChannels(scanResults));
                var ratings5 = await Task.Run(() => _analysisService.Analyze5GChannels(scanResults));
                var ratings6 = await Task.Run(() => _analysisService.Analyze6GChannels(scanResults));

                // If disconnected from Wi-Fi, check if an Ethernet cable connection is active
                if (string.IsNullOrWhiteSpace(connInfo.Ssid) || connInfo.Ssid.Equals("Disconnected", StringComparison.OrdinalIgnoreCase))
                {
                    var ifaces = NetworkInterface.GetAllNetworkInterfaces();
                    bool isEthernetUp = ifaces.Any(i => i.NetworkInterfaceType == NetworkInterfaceType.Ethernet && i.OperationalStatus == OperationalStatus.Up);
                    if (isEthernetUp)
                    {
                        connInfo.Ssid = "Disconnected (Ethernet active)";
                        connInfo.Description = "Connected via Ethernet Cable • Wi-Fi Analyzer & Hotspot Ready";
                    }
                }

                ConnectedInterface = connInfo;
                if (!string.IsNullOrWhiteSpace(connInfo.Ssid))
                {
                    // Detect seamless mesh BSSID transition / roaming handover
                    if (!connInfo.Ssid.StartsWith("Disconnected", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!string.IsNullOrEmpty(_previousConnectedBssid) &&
                            !string.IsNullOrEmpty(connInfo.Bssid) &&
                            connInfo.Bssid != "-" &&
                            !string.Equals(_previousConnectedBssid, connInfo.Bssid, StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(_previousConnectedSsid, connInfo.Ssid, StringComparison.OrdinalIgnoreCase))
                        {
                            string roamMsg = $"🔄 Mesh Roaming Transition: Handover from [{_previousConnectedBssid}] to [{connInfo.Bssid}] on Channel {connInfo.Channel} ({connInfo.Band}, {connInfo.Signal}%)";
                            _timelineService.RecordEvent("Mesh Roam", connInfo.Ssid, connInfo.Bssid, connInfo.Ipv4 ?? "-", $"Roamed to AP [{connInfo.Bssid}] on CH {connInfo.Channel} ({connInfo.Band}, {connInfo.Signal}%)");
                            Hotspot.StatusMessage = roamMsg;
                        }
                        _previousConnectedBssid = connInfo.Bssid;
                        _previousConnectedSsid = connInfo.Ssid;
                    }
                    else
                    {
                        _previousConnectedBssid = null;
                        _previousConnectedSsid = null;
                    }

                    if (connInfo.Ssid.StartsWith("Disconnected (Ethernet"))
                    {
                        if (ConnectionStabilizerService.IsPlaceholderTarget(Stabilizer.TargetSsid))
                        {
                            Stabilizer.TargetSsid = "Ethernet (Cable Connection)";
                        }
                    }
                    else if (!ConnectionStabilizerService.IsPlaceholderTarget(connInfo.Ssid))
                    {
                        ConnectionStabilizerService.UserDisconnectedWifi = false;
                        if (ConnectionStabilizerService.IsPlaceholderTarget(Stabilizer.TargetSsid) ||
                            Stabilizer.TargetSsid == "Ethernet (Cable Connection)")
                        {
                            Stabilizer.TargetSsid = connInfo.Ssid;
                        }
                    }
                }
                UpdateAvailableHotspotChannels(connInfo.Channel);

                MergeNetworks(scanResults);
                ApplyFilter();
                UpdateSecureConnectStatus(connInfo, scanResults);
                SyncSavedProfilesLiveState(connInfo, scanResults);
                if (SecureConnect.IsAutoRefreshEnabled)
                {
                    SyncSecureConnectAvailableNetworks(scanResults);
                }

                ReconcileRatings(Ratings24G, ratings24);
                ReconcileRatings(Ratings5G, ratings5);
                ReconcileRatings(Ratings6G, ratings6);

                var best24 = ratings24.FirstOrDefault(r => r.IsRecommended);
                var best5 = ratings5.FirstOrDefault(r => r.IsRecommended);
                var best6 = ratings6.FirstOrDefault(r => r.IsRecommended);

                if (best24 != null && best5 != null)
                {
                    string advice = $"Optimal 2.4 GHz Hotspot: CH {best24.Channel} ({best24.Score}/100). Cleanest 5 GHz: CH {best5.Channel} ({best5.Score}/100).";
                    if (best6 != null && scanResults.Any(n => (n.Band != null && n.Band.Contains("6")) || n.FrequencyMHz >= 5925))
                    {
                        advice += $" Cleanest 6 GHz PSC: CH {best6.Channel} ({best6.Score}/100).";
                    }
                    BestChannelAdvice = advice;
                }

                if (Networks.Count > 0)
                {
                    double avgSnr = Hotspot.Clients.Count > 0 ? Hotspot.Clients.Average(c => c.SnrEstimate) : 70.0;
                    var rec = _analysisService.GetSmartSteeringRecommendation(
                        Networks,
                        Hotspot.Clients.Count,
                        avgSnr,
                        Hotspot.BandSteeringSnrThreshold,
                        Hotspot.IsBandSteeringPolicyEnforced);
                    Hotspot.AutoSteerRecommendation = rec.Advice;
                    Hotspot.BandSteeringPolicyStatus = rec.Advice;
                }

                // Dynamic power status and timer cadence check
                UpdateScanTimerInterval();

                // Smart Auto-Roaming & Strongest-Network Handover
                if (SecureConnect.IsSmartAutoRoamingEnabled)
                {
                    await CheckSmartAutoRoamingAsync();
                }

                ScanStatus = $"Last scan: {DateTime.Now:HH:mm:ss} ({Networks.Count} networks detected)";
            }
            catch (Exception ex)
            {
                ScanStatus = $"Scan error: {ex.Message}";
            }
            finally
            {
                IsScanning = false;
            }
        }

        private static void ReconcileRatings(ObservableCollection<ChannelRating> target, List<ChannelRating> fresh)
        {
            if (target.Count == fresh.Count)
            {
                for (int i = 0; i < fresh.Count; i++)
                {
                    var dst = target[i];
                    var src = fresh[i];
                    dst.Channel = src.Channel;
                    dst.Band = src.Band;
                    dst.Score = src.Score;
                    dst.Stars = src.Stars;
                    dst.CoChannelCount = src.CoChannelCount;
                    dst.OverlapCount = src.OverlapCount;
                    dst.StatusText = src.StatusText;
                    dst.IsRecommended = src.IsRecommended;
                    dst.BadgeBrush = src.BadgeBrush;
                }
            }
            else
            {
                target.Clear();
                foreach (var r in fresh) target.Add(r);
            }
        }

        private void CheckFastWifiState(bool force = false)
        {
            if (!force)
            {
                _fastWifiCheckCounter++;
                if (_fastWifiCheckCounter < 15) return;
            }
            _fastWifiCheckCounter = 0;

            try
            {
                var ifaces = NetworkInterface.GetAllNetworkInterfaces();
                var wifiIfaces = ifaces.Where(i => i.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 && !i.Name.Contains('*')).ToList();

                bool isWifiRadioUp = wifiIfaces.Any(i => i.OperationalStatus == OperationalStatus.Up);
                bool isEthernetUp = ifaces.Any(i => i.NetworkInterfaceType == NetworkInterfaceType.Ethernet && i.OperationalStatus == OperationalStatus.Up);

                if (wifiIfaces.Count == 0)
                {
                    // No Wi-Fi adapter detected at all
                    if (ConnectedInterface.Ssid != "No Wi-Fi Adapter")
                    {
                        Application.Current?.Dispatcher.InvokeAsync(() =>
                        {
                            ConnectedInterface = new ConnectedInterfaceInfo
                            {
                                Ssid = "No Wi-Fi Adapter",
                                InterfaceName = "None",
                                Description = "No wireless 802.11 network interface found",
                                Signal = 0,
                                Rssi = -100,
                                Channel = 0,
                                Band = ""
                            };
                            Networks.Clear();
                            FilteredNetworks.Clear();
                            ScanStatus = "No Wi-Fi adapter detected.";
                            UpdateAvailableHotspotChannels(0);
                        });
                    }
                    return;
                }

                if (!isWifiRadioUp)
                {
                    // Wi-Fi adapter is present, but not associated with an AP (e.g. PC is connected to Ethernet cable)
                    string expectedSsid = isEthernetUp ? "Disconnected (Ethernet active)" : "Disconnected";
                    if (ConnectedInterface.Ssid != expectedSsid && ConnectedInterface.Ssid != "Disconnected / Wi-Fi Off")
                    {
                        Application.Current?.Dispatcher.InvokeAsync(() =>
                        {
                            ConnectedInterface = new ConnectedInterfaceInfo
                            {
                                Ssid = expectedSsid,
                                InterfaceName = wifiIfaces.FirstOrDefault()?.Name ?? "Wi-Fi",
                                Description = isEthernetUp
                                    ? "Connected via Ethernet Cable • Wi-Fi Analyzer & Hotspot Ready"
                                    : "Wi-Fi adapter ready • Disconnected from access point",
                                Signal = 0,
                                Rssi = -100,
                                Channel = 0,
                                Band = ""
                            };
                            // CRITICAL: NEVER call Networks.Clear() or FilteredNetworks.Clear() here!
                            // Wi-Fi adapter continuously scans surrounding networks even when on Ethernet.
                            ScanStatus = isEthernetUp
                                ? "Ethernet cable active • Wi-Fi Analyzer scanning channels..."
                                : "Wi-Fi disconnected • Scanning channels...";
                            UpdateAvailableHotspotChannels(0);
                        });
                    }
                }
                else
                {
                    // If Wi-Fi was previously disconnected and has now reconnected, trigger scan immediately
                    if ((ConnectedInterface.Ssid.StartsWith("Disconnected") || ConnectedInterface.Ssid == "No Wi-Fi Adapter") && !IsScanning)
                    {
                        Application.Current?.Dispatcher.InvokeAsync(async () =>
                        {
                            await PerformScanAsync();
                        });
                    }
                }
            }
            catch { }
        }

        private void MergeNetworks(List<WifiNetwork> scanResults)
        {
            static string KeyOf(WifiNetwork n) =>
                string.IsNullOrEmpty(n.Bssid) ? "ssid:" + n.Ssid : n.Bssid;

            var existing = Networks
                .GroupBy(KeyOf, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < scanResults.Count; i++)
            {
                var net = scanResults[i];
                string key = KeyOf(net);
                if (!seen.Add(key)) continue;

                if (existing.TryGetValue(key, out var current))
                {
                    current.CopyLiveValuesFrom(net);
                }
                else
                {
                    Networks.Insert(Math.Min(i, Networks.Count), net);
                }
            }

            for (int i = Networks.Count - 1; i >= 0; i--)
            {
                if (!seen.Contains(KeyOf(Networks[i])))
                    Networks.RemoveAt(i);
            }
            SpectrumRevision++;
        }

        private void ApplyFilter()
        {
            var query = Networks.AsEnumerable();

            if (SelectedBand == "2.4 GHz")
            {
                query = query.Where(n => (n.Band.Contains("2.4") || (n.Channel >= 1 && n.Channel <= 14)) &&
                                         !(n.Band.Contains("6") || n.FrequencyMHz >= 5925));
            }
            else if (SelectedBand == "5 GHz")
            {
                query = query.Where(n => (n.Band.Contains("5") || n.Channel > 14) && !(n.Band.Contains("6") || n.FrequencyMHz >= 5925));
            }
            else if (SelectedBand == "6 GHz")
            {
                query = query.Where(n => n.Band.Contains("6") || n.FrequencyMHz >= 5925);
            }

            if (!string.IsNullOrWhiteSpace(SearchFilter))
            {
                query = query.Where(n =>
                    n.DisplayName.Contains(SearchFilter, StringComparison.OrdinalIgnoreCase) ||
                    n.Bssid.Contains(SearchFilter, StringComparison.OrdinalIgnoreCase));
            }

            // Reconcile in place: MergeNetworks preserves instances, so reference equality
            // keeps the DataGrid selection and scroll position across 5-second scans.
            var desired = query.ToList();
            var desiredSet = new HashSet<WifiNetwork>(desired);

            for (int i = FilteredNetworks.Count - 1; i >= 0; i--)
            {
                if (!desiredSet.Contains(FilteredNetworks[i]))
                    FilteredNetworks.RemoveAt(i);
            }

            for (int i = 0; i < desired.Count; i++)
            {
                int currentIndex = FilteredNetworks.IndexOf(desired[i]);
                if (currentIndex < 0)
                    FilteredNetworks.Insert(Math.Min(i, FilteredNetworks.Count), desired[i]);
                else if (currentIndex != i)
                    FilteredNetworks.Move(currentIndex, i);
            }
            SpectrumRevision++;
        }

        private async Task StartSpeedTestAsync()
        {
            if (SpeedMetrics.IsTesting) return;

            _speedTestCts?.Dispose();
            _speedTestCts = new CancellationTokenSource();
            SpeedMetrics.GaugeValue = 0;
            SpeedMetrics.PingMs = 0;
            SpeedMetrics.JitterMs = 0;
            SpeedMetrics.DownloadMbps = 0;
            SpeedMetrics.UploadMbps = 0;

            OnPropertyChanged(nameof(CanStartSpeedTest));
            CommandManager.InvalidateRequerySuggested();

            try
            {
                await _speedTestService.RunFullTestAsync(
                    SpeedMetrics,
                    val => SpeedMetrics.GaugeValue = val,
                    _speedTestCts.Token);

                // Persist measured speeds for future app sessions with upstream network scope
                if (SpeedMetrics.DownloadMbps > 1.0)
                {
                    _settings.MeasuredDownloadMbps = SpeedMetrics.DownloadMbps;
                    _settings.MeasuredUploadMbps = SpeedMetrics.UploadMbps > 0.5 ? SpeedMetrics.UploadMbps : 0;
                    _settings.MeasuredNetworkSignature = GetActiveNetworkSignature();
                    _settings.MeasuredSpeedTimestampUtc = DateTime.UtcNow;
                    _settingsService.SaveSettings(_settings);
                }

                // Dynamic anti-bufferbloat queue clamping sync from speed test results
                if (SpeedMetrics.DownloadMbps > 1.0 && Hotspot.IsAntiBufferbloatEnabled && (Hotspot.BufferbloatLineSpeed?.Contains("Auto") ?? true))
                {
                    var (downBits, upBits) = Hotspot.GetBufferbloatThrottleBits(SpeedMetrics.DownloadMbps, SpeedMetrics.UploadMbps);
                    HotspotPriorityService.BufferbloatDownThrottleRateBits = downBits;
                    HotspotPriorityService.BufferbloatUpThrottleRateBits = upBits;
                    if (Hotspot.IsRunning && HotspotPriorityService.IsPriorityEngaged)
                    {
                        TriggerPriorityEngage();
                    }
                }
            }
            finally
            {
                OnPropertyChanged(nameof(CanStartSpeedTest));
                CommandManager.InvalidateRequerySuggested();
            }
        }

        private void CancelSpeedTest()
        {
            _speedTestCts?.Cancel();
            OnPropertyChanged(nameof(CanStartSpeedTest));
            CommandManager.InvalidateRequerySuggested();
        }

        private void SyncHotspotWakeLock()
        {
            if (Hotspot.IsRunning && Hotspot.NeverSleep247Hotspot)
                App.AcquireSystemWakeLock();
            else
                App.ReleaseSystemWakeLock();
        }

        private bool _isRefreshingHotspot = false;

        public async Task RefreshHotspotAsync(bool isManualUserAction = false)
        {
            if (_isRefreshingHotspot || _isResettingInProgress) return;
            if (_isUserActionInProgress && !isManualUserAction) return;

            _isRefreshingHotspot = true;
            if (isManualUserAction) Hotspot.IsBusy = true;
            try
            {
                var current = await _hotspotService.GetStatusAsync(ConnectedInterface.Channel, ConnectedInterface.Band, ConnectedInterface.InterfaceName, HotspotChannelChoice, Hotspot.BandSteeringSnrThreshold);

                Hotspot.State = current.State;
                Hotspot.Ssid = current.Ssid;
                Hotspot.Passphrase = current.Passphrase;
                Hotspot.Band = current.Band;
                Hotspot.ActiveChannel = current.ActiveChannel;
                Hotspot.ActiveBand = current.ActiveBand;
                Hotspot.ChannelDescription = current.ChannelDescription;
                Hotspot.StatusMessage = current.StatusMessage;

                if (current.State == HotspotState.On)
                {
                    Hotspot.StartedAt ??= DateTime.Now;
                    if (!_explicitlyStoppedByUser) _wasExplicitlyStarted = true;
                }
                else if (current.State == HotspotState.Off || current.State == HotspotState.Unknown)
                {
                    Hotspot.StartedAt = null;
                }
                SyncHotspotWakeLock();

                // Sync DNS Cache service lifecycle with live Hotspot state and dynamic ICS gateway IP
                if (Hotspot.State == HotspotState.On && Hotspot.IsZeroLatencyDnsEnabled && !_dnsCacheService.IsRunning)
                {
                    _dnsCacheService.Start(HotspotService.DetectOptimalIcsSubnet());
                }
                else if (Hotspot.State != HotspotState.On && _dnsCacheService.IsRunning)
                {
                    _dnsCacheService.Stop();
                }
                Hotspot.DnsStatsText = _dnsCacheService.GetStatsSummary();

                if (string.IsNullOrEmpty(HotspotSsidInput) || HotspotSsidInput == "Wifi_Hotspot")
                {
                    HotspotSsidInput = current.Ssid;
                    HotspotPasswordInput = current.Passphrase;
                    HotspotBandInput = current.Band;
                }

                var currentAllowed = current.Clients
                    .Where(c => !Hotspot.BlockedClients.Any(b => HotspotModel.NormalizeMac(b.MacAddress) == HotspotModel.NormalizeMac(c.MacAddress))
                             && !HotspotService.IsClientBlocked(c.MacAddress)
                             && !HotspotService.IsClientDisconnected(c.MacAddress))
                    .ToList();

                if (_isFirstHotspotRefresh)
                {
                    _isFirstHotspotRefresh = false;
                    _timelineService.SeedConnectedBaseline(currentAllowed.Select(c => c.MacAddress));
                }

                // In-place reconciliation to prevent UI flicker & selection loss
                foreach (var fresh in currentAllowed)
                {
                    string freshMac = HotspotModel.NormalizeMac(fresh.MacAddress);
                    int targetPriority = 5;
                    if (_settings.ClientPriorities.TryGetValue(freshMac, out int savedPrio) && savedPrio >= 1 && savedPrio <= 7)
                    {
                        targetPriority = savedPrio;
                    }

                    string targetQos = "Unlimited";
                    if (_settings.ClientQosLimits != null && _settings.ClientQosLimits.TryGetValue(freshMac, out var savedQos) && !string.IsNullOrEmpty(savedQos))
                    {
                        targetQos = savedQos;
                    }

                    var existing = Hotspot.Clients.FirstOrDefault(c => HotspotModel.NormalizeMac(c.MacAddress) == freshMac);
                    if (existing != null)
                    {
                        if (!string.IsNullOrEmpty(fresh.HostName) && fresh.HostName != "Client Device") existing.HostName = fresh.HostName;
                        bool acquiredNewIp = (string.IsNullOrEmpty(existing.IpAddress) || existing.IpAddress == "-") && (!string.IsNullOrEmpty(fresh.IpAddress) && fresh.IpAddress != "-");
                        bool ipChanged = (!string.IsNullOrEmpty(fresh.IpAddress) && fresh.IpAddress != "-" && existing.IpAddress != fresh.IpAddress);
                        if (!string.IsNullOrEmpty(fresh.IpAddress) && fresh.IpAddress != "-") existing.IpAddress = fresh.IpAddress;
                        existing.Status = fresh.Status;
                        existing.ConnectionSpeed = fresh.ConnectionSpeed;
                        existing.LinkSpeed = fresh.LinkSpeed;
                        existing.Latency = fresh.Latency;
                        existing.IsGettingData = fresh.IsGettingData;
                        existing.DataStatusText = fresh.DataStatusText;
                        existing.TotalBytesReceived = fresh.TotalBytesReceived;
                        existing.TotalBytesSent = fresh.TotalBytesSent;
                        existing.TotalDataFormatted = fresh.TotalDataFormatted;
                        existing.DataBreakdown = fresh.DataBreakdown;
                        existing.TrafficRate = fresh.TrafficRate;
                        existing.SnrEstimate = fresh.SnrEstimate;
                        existing.UpdateSteeringStatus(Hotspot.BandSteeringSnrThreshold);
                        bool wasPaused = existing.IsPaused;
                        if (wasPaused && !fresh.IsPaused)
                        {
                            // Automatically resumed by HotspotService watchdog on expiration
                            _timelineService.RecordEvent("Resumed", existing.HostName, existing.MacAddress, existing.IpAddress, "Timer expired (Auto-resumed)");
                        }
                        existing.IsPaused = fresh.IsPaused;
                        existing.PauseExpiresAt = fresh.PauseExpiresAt;
                        existing.PauseStatusText = fresh.PauseStatusText;

                        if (existing.OnQosChanged == null)
                        {
                            if (targetQos != "Unlimited") existing.QosLimit = targetQos;
                            existing.OnQosChanged = c => SetClientQosLimitCommand.Execute(c);
                        }
                        if (existing.OnPriorityChanged == null)
                        {
                            existing.Priority = targetPriority;
                            existing.OnPriorityChanged = c => SetClientPriorityCommand.Execute(c);
                        }
                        // Automatic Policy Activation upon DHCP Lease Acquisition or IP change
                        if (Hotspot.IsHotspotQosEnabled && (ipChanged || acquiredNewIp))
                        {
                            _ = Task.Run(async () =>
                            {
                                await _hotspotService.SetClientPriorityAsync(existing.MacAddress, existing.IpAddress, existing.Priority);
                                if (existing.IsQosThrottled)
                                {
                                    await _hotspotService.SetClientQosLimitAsync(existing.MacAddress, existing.IpAddress, existing.QosLimit);
                                }
                            });
                        }
                    }
                    else
                    {
                        fresh.Priority = targetPriority;
                        fresh.QosLimit = targetQos;
                        fresh.OnPriorityChanged = c => SetClientPriorityCommand.Execute(c);
                        fresh.OnQosChanged = c => SetClientQosLimitCommand.Execute(c);
                        Hotspot.Clients.Add(fresh);

                        // Record client join event in timeline
                        _timelineService.RecordClientJoin(fresh.MacAddress, fresh.HostName, fresh.IpAddress);

                        // Restore active unexpired pause if this device was previously paused
                        if (HotspotService.IsClientPaused(fresh.MacAddress))
                        {
                            var exp = HotspotService.GetPauseExpiration(fresh.MacAddress);
                            if (exp.HasValue && exp.Value > DateTime.UtcNow)
                            {
                                int remMinutes = Math.Max(1, (int)Math.Ceiling((exp.Value - DateTime.UtcNow).TotalMinutes));
                                fresh.IsPaused = true;
                                fresh.PauseExpiresAt = exp.Value;
                                fresh.PauseStatusText = $"Paused ({remMinutes}m left)";
                                _ = Task.Run(async () =>
                                {
                                    await _hotspotService.PauseClientAsync(fresh.MacAddress, fresh.IpAddress, remMinutes);
                                });
                            }
                        }
                        else if (!string.IsNullOrEmpty(fresh.IpAddress) && fresh.IpAddress != "-")
                        {
                            _ = Task.Run(async () =>
                            {
                                await _hotspotService.SetClientPriorityAsync(fresh.MacAddress, fresh.IpAddress, fresh.Priority);
                                if (fresh.IsQosThrottled)
                                {
                                    await _hotspotService.SetClientQosLimitAsync(fresh.MacAddress, fresh.IpAddress, fresh.QosLimit);
                                }
                            });
                        }
                    }
                }

                var freshMacs = new HashSet<string>(currentAllowed.Select(c => HotspotModel.NormalizeMac(c.MacAddress)));
                var toRemove = new List<HotspotClientInfo>();
                foreach (var client in Hotspot.Clients)
                {
                    string cMac = HotspotModel.NormalizeMac(client.MacAddress);
                    if (!freshMacs.Contains(cMac))
                    {
                        client.MissedRefreshCount++;
                        if (client.MissedRefreshCount >= 2) // Grace period: tolerate 1-cycle transient ARP blip
                        {
                            toRemove.Add(client);
                        }
                    }
                    else
                    {
                        client.MissedRefreshCount = 0;
                    }
                }

                foreach (var stale in toRemove)
                {
                    Hotspot.Clients.Remove(stale);
                    HotspotService.EvictStalePausePolicies(stale.MacAddress, stale.IpAddress);
                    _timelineService.RecordClientLeave(stale.MacAddress, stale.HostName, stale.IpAddress);
                }

                Hotspot.ClientCount = Hotspot.Clients.Count;
                Hotspot.ActiveDataClientCount = Hotspot.Clients.Count(c => c.IsGettingData);
                Hotspot.DnsStatsText = _dnsCacheService.GetStatsSummary();

                // Desktop chassis RF shadowing detection
                if (Hotspot.Clients.Count > 0 && Hotspot.IsRunning)
                {
                    bool isShadowed = Hotspot.Clients.Any(c => c.SnrEstimate > 0 && c.SnrEstimate < 45.0);
                    Hotspot.IsChassisShadowingDetected = isShadowed;
                }
                else
                {
                    Hotspot.IsChassisShadowingDetected = false;
                }
                if (Hotspot.ClientCount > 0)
                {
                    if (Hotspot.ActiveDataClientCount == Hotspot.ClientCount)
                        Hotspot.DataHealthStatus = $"All {Hotspot.ClientCount} device(s) online";
                    else if (Hotspot.ActiveDataClientCount == 0)
                        Hotspot.DataHealthStatus = $"⚠️ 0/{Hotspot.ClientCount} devices reachable (Stalled)";
                    else
                        Hotspot.DataHealthStatus = $"{Hotspot.ActiveDataClientCount}/{Hotspot.ClientCount} device(s) online";
                }
                else
                {
                    Hotspot.DataHealthStatus = "No devices connected";
                }
            }
            catch (Exception ex)
            {
                Hotspot.StatusMessage = $"Hotspot check: {ex.Message}";
            }
            finally
            {
                _isRefreshingHotspot = false;
                if (isManualUserAction) Hotspot.IsBusy = false;
            }
        }

        private bool ValidateHotspotCredentials()
        {
            if (string.IsNullOrWhiteSpace(HotspotSsidInput))
            {
                Hotspot.StatusMessage = "Enter a network name (SSID) first.";
                return false;
            }
            if (HotspotPasswordInput.Length < 8 || HotspotPasswordInput.Length > 63)
            {
                Hotspot.StatusMessage = "Enter a password of 8-63 characters before starting the hotspot.";
                return false;
            }
            return true;
        }

        private async Task ToggleHotspotAsync()
        {
            Hotspot.IsBusy = true;
            _isUserActionInProgress = true;
            _inTransitionCountSeconds = 0;
            try
            {
                if (Hotspot.IsRunning)
                {
                    _wasExplicitlyStarted = false;
                    _explicitlyStoppedByUser = true;
                    App.ReleaseSystemWakeLock();
                    Hotspot.StartedAt = null;
                    Hotspot.StatusMessage = "Stopping Hotspot...";
                    var res = await _hotspotService.StopHotspotAsync();
                    Hotspot.StatusMessage = res.message;
                }
                else
                {
                    _explicitlyStoppedByUser = false;
                    if (!ValidateHotspotCredentials()) return;

                    // Auto-resolve single-radio band conflict before starting so clients do not fail to connect
                    if (HasHotspotBandConflict && AvailableHotspotChannels.Count > 0)
                    {
                        HotspotChannelChoice = AvailableHotspotChannels[0];
                        UpdateHotspotBandConflictState();
                        Hotspot.StatusMessage = $"⚡ Auto-synchronized to {HotspotChannelChoice} (Single-Channel Concurrency) to ensure connecting devices succeed.";
                    }

                    Hotspot.Clients.Clear();
                    Hotspot.ClientCount = 0;

                    // Only reconfigure access point credentials if they differ from the current active hotspot configuration
                    string currentBandEnum = HotspotService.ResolveTetheringBandEnum(Hotspot.Band);
                    string desiredBandEnum = HotspotService.ResolveTetheringBandEnum(HotspotChannelChoice);
                    bool passphraseChanged = !string.IsNullOrEmpty(Hotspot.Passphrase) &&
                                             !string.Equals(Hotspot.Passphrase, HotspotPasswordInput, StringComparison.Ordinal);
                    bool needsReconfigure = string.IsNullOrWhiteSpace(Hotspot.Ssid) ||
                                            !string.Equals(Hotspot.Ssid, HotspotSsidInput, StringComparison.Ordinal) ||
                                            passphraseChanged ||
                                            !string.Equals(currentBandEnum, desiredBandEnum, StringComparison.Ordinal);

                    if (needsReconfigure)
                    {
                        Hotspot.StatusMessage = "Configuring Hotspot credentials & DHCP scope...";
                        var dhcp = await _hotspotService.OptimizeHotspotDhcpAsync();
                        if (!dhcp.success)
                        {
                            Hotspot.StatusMessage = $"⚠ {dhcp.message}";
                            return;
                        }
                        var cfg = await _hotspotService.ConfigureHotspotAsync(HotspotSsidInput, HotspotPasswordInput, HotspotChannelChoice);
                        if (!cfg.success)
                        {
                            Hotspot.StatusMessage = $"⚠ {cfg.message}";
                            return;
                        }
                    }

                    Hotspot.StatusMessage = "Starting Mobile Hotspot...";
                    var res = await _hotspotService.StartHotspotAsync();
                    Hotspot.StatusMessage = res.message;
                    if (res.success)
                    {
                        _wasExplicitlyStarted = true;
                        _explicitlyStoppedByUser = false;
                        Hotspot.StartedAt = DateTime.Now;
                        if (Hotspot.IsForceMaxWifiPowerEnabled)
                        {
                            _ = LegacyAdapterBoosterService.ApplyMaxWifiPowerAsync(true);
                        }
                        if (Hotspot.IsLegacyAdapterBoostEnabled)
                        {
                            _ = LegacyAdapterBoosterService.ApplyLegacyAdapterBoostAsync(true);
                        }
                    }
                }
                await RefreshHotspotAsync();
            }
            catch (Exception ex)
            {
                Hotspot.StatusMessage = $"Toggle error: {ex.Message}";
            }
            finally
            {
                Hotspot.IsBusy = false;
                _isUserActionInProgress = false;
                _inTransitionCountSeconds = 0;
            }
        }

        private async Task SaveHotspotConfigAsync()
        {
            Hotspot.IsBusy = true;
            _isUserActionInProgress = true;
            _inTransitionCountSeconds = 0;
            try
            {
                if (!ValidateHotspotCredentials()) return;

                Hotspot.StatusMessage = "Wiping old settings & applying fresh configuration...";
                await _hotspotService.OptimizeHotspotDhcpAsync();
                var res = await _hotspotService.ConfigureHotspotAsync(HotspotSsidInput, HotspotPasswordInput, HotspotChannelChoice);
                Hotspot.StatusMessage = res.message;
                await RefreshHotspotAsync();
            }
            catch (Exception ex)
            {
                Hotspot.StatusMessage = $"Save error: {ex.Message}";
            }
            finally
            {
                Hotspot.IsBusy = false;
                _isUserActionInProgress = false;
                _inTransitionCountSeconds = 0;
            }
        }

        public async Task PerformHotspotResetAsync(string triggerReason = "Watchdog Auto-Reset")
        {
            if (_isResettingInProgress) return; // Prevent duplicate reset loops
            _isResettingInProgress = true;
            _consecutiveResetCount++;
            Hotspot.IsResetCountdownActive = false; // Guarantee no reset suggestion banner appears during reset
            _inTransitionCountSeconds = 0;
            _unknownStateCountSeconds = 0;
            _noDataCountSeconds = 0;
            Hotspot.IsBusy = true;
            Hotspot.AddResetLog($"⚡ Hotspot reset triggered ({triggerReason})");
            try
            {
                Hotspot.StatusMessage = "🔄 Resetting Hotspot, repairing DHCP scope (192.168.137.1), and virtual adapter...";
                var res = await _hotspotService.ResetAndRecreateHotspotAsync(HotspotSsidInput, HotspotPasswordInput, HotspotChannelChoice);
                Hotspot.StatusMessage = res.message;
                _wasExplicitlyStarted = res.success;
                if (res.success)
                {
                    _explicitlyStoppedByUser = false;
                    Hotspot.StartedAt = DateTime.Now;
                    if (Hotspot.IsForceMaxWifiPowerEnabled)
                        _ = LegacyAdapterBoosterService.ApplyMaxWifiPowerAsync(true);
                    if (Hotspot.IsLegacyAdapterBoostEnabled)
                        _ = LegacyAdapterBoosterService.ApplyLegacyAdapterBoostAsync(true);
                    Hotspot.AddResetLog($"✅ Auto-Reset restored broadcast on {Hotspot.ActiveChannel} ({Hotspot.ActiveBand})");
                }
                else
                {
                    Hotspot.AddResetLog($"❌ Reset failed: {res.message}");
                }
            }
            catch (Exception ex)
            {
                Hotspot.StatusMessage = $"Reset error: {ex.Message}";
                Hotspot.AddResetLog($"❌ Reset exception: {ex.Message}");
            }
            finally
            {
                Hotspot.IsBusy = false;
                _isResettingInProgress = false;
                _resetCooldownSeconds = 25; // 25s post-reset grace period for reconnecting clients
                _inTransitionCountSeconds = 0;
                _unknownStateCountSeconds = 0;
                _noDataCountSeconds = 0;
                Hotspot.IsResetCountdownActive = false;
                await RefreshHotspotAsync();
            }
        }

        private void RequestDebouncedSettingsSave()
        {
            _settingsDebounceTimer?.Stop();
            _settingsDebounceTimer?.Start();
        }

        private static void Dispatch(Action a)
        {
            if (System.Windows.Application.Current?.Dispatcher != null)
            {
                try { System.Windows.Application.Current.Dispatcher.Invoke(a); } catch { }
            }
            else
            {
                try { a(); } catch { }
            }
        }

        private async Task ExecutePauseAsync(HotspotClientInfo? client, int minutes)
        {
            if (client == null) return;
            var res = await _hotspotService.PauseClientAsync(client.MacAddress, client.IpAddress, minutes);
            if (res.success)
            {
                client.IsPaused = true;
                client.PauseExpiresAt = DateTime.UtcNow.AddMinutes(minutes);
                client.PauseStatusText = $"⏸️ Paused ({minutes}m left)";
                client.DataStatusText = "⏸️ Internet Paused";
                client.IsGettingData = false;

                _timelineService.RecordEvent("Paused", client.HostName, client.MacAddress, client.IpAddress, $"{minutes} min timed pause active");
                Hotspot.StatusMessage = res.message;

                _settings.PausedClients = HotspotService.GetPausedClientsSnapshot();
                _settingsService.SaveSettings(_settings);
            }
            else
            {
                Hotspot.StatusMessage = res.message;
            }
        }

        private async Task ExecuteResumeAsync(HotspotClientInfo? client)
        {
            if (client == null) return;
            var res = await _hotspotService.ResumeClientAsync(client.MacAddress, client.IpAddress);
            if (!res.success)
            {
                Hotspot.StatusMessage = $"Resume failed: {res.message}";
                return;
            }
            client.IsPaused = false;
            client.PauseExpiresAt = null;
            client.PauseStatusText = string.Empty;

            _timelineService.RecordEvent("Resumed", client.HostName, client.MacAddress, client.IpAddress, "Internet resumed by user");
            Hotspot.StatusMessage = res.message;

            _settings.PausedClients = HotspotService.GetPausedClientsSnapshot();
            _settingsService.SaveSettings(_settings);
        }

        private void TriggerPriorityEngage(string? customSuccessStatus = null)
        {
            if (_isDisposed) return;
            if (customSuccessStatus != null)
            {
                _latestRequestedEngageStatus = customSuccessStatus;
            }

            lock (_engageTaskLock)
            {
                Interlocked.Exchange(ref _priorityEngagePending, 1);
                if (_activeEngageTask != null && !_activeEngageTask.IsCompleted)
                {
                    return; // Task is active; it will drain pending requests before completing
                }

                _activeEngageTask = Task.Run(async () =>
                {
                    while (!_isDisposed && Interlocked.Exchange(ref _priorityEngagePending, 0) > 0)
                    {
                        try
                        {
                            await _priorityEngageLock.WaitAsync();
                        }
                        catch (ObjectDisposedException) { return; }

                        try
                        {
                            if (_isDisposed) return;
                            var res = await _hotspotService.OptimizePriorityAsync();
                            if (_isDisposed) return;

                            string? statusOverride = Interlocked.Exchange(ref _latestRequestedEngageStatus, null);
                            Dispatch(() =>
                            {
                                if (!string.IsNullOrEmpty(statusOverride))
                                {
                                    Hotspot.StatusMessage = statusOverride;
                                    Hotspot.PriorityStatusText = res.success
                                        ? "⚡ Highest PC Priority: HIGH"
                                        : "⚠️ Priority applied with warnings";
                                }
                                else if (!HotspotPriorityService.EnableQos)
                                {
                                    Hotspot.StatusMessage = "🚀 QoS disabled (no throttling or traffic tagging)";
                                }
                                else if (!Hotspot.IsAntiBufferbloatEnabled)
                                {
                                    Hotspot.StatusMessage = "🛡️ Anti-Bufferbloat disabled (Transit unthrottled)";
                                }
                                else if (HotspotPriorityService.BufferbloatDownThrottleRateBits == 0 && HotspotPriorityService.BufferbloatUpThrottleRateBits == 0)
                                {
                                    Hotspot.StatusMessage = $"⚠️ Anti-Bufferbloat inactive ({Hotspot.BufferbloatHeadroomText})";
                                }
                                else
                                {
                                    Hotspot.StatusMessage = $"🛡️ Anti-Bufferbloat engaged for {Hotspot.BufferbloatTarget} ({Hotspot.BufferbloatHeadroomText})";
                                }
                            });
                        }
                        catch { }
                        finally
                        {
                            try { _priorityEngageLock.Release(); } catch { }
                        }
                    }
                });
            }
        }

        #region Secure Connect Methods

        private List<WifiNetwork> _rawSecureConnectNetworks = new();

        public void OpenSecureConnectMiniWindow()
        {
            Dispatch(() =>
            {
                if (_miniWindow == null || !_miniWindow.IsLoaded)
                {
                    _miniWindow = new SecureConnectWindow
                    {
                        DataContext = this
                    };
                    _miniWindow.Closed += (s, e) => _miniWindow = null;
                }

                if (_miniWindow.WindowState == WindowState.Minimized)
                    _miniWindow.WindowState = WindowState.Normal;

                _miniWindow.Show();
                _miniWindow.Activate();
            });

            UpdateScanTimerInterval();
            _ = RefreshSecureConnectNetworksAsync(forceNative: true);
        }

        public void OpenNetworkInfoWindow()
        {
            Dispatch(() =>
            {
                if (_networkInfoWindow == null || !_networkInfoWindow.IsLoaded)
                {
                    _networkInfoWindow = new NetworkInfoWindow(this, _networkMonitorService);
                    _networkInfoWindow.Closed += (s, e) => _networkInfoWindow = null;
                }

                _networkInfoWindow.Show();
                _networkInfoWindow.Activate();
            });
        }

        private string? ResolveSecureConnectWifiAdapter()
        {
            if (!string.IsNullOrWhiteSpace(SecureConnect.SelectedAdapter) &&
                SecureConnect.WifiAdapters.Any(a => a.Equals(SecureConnect.SelectedAdapter, StringComparison.OrdinalIgnoreCase)))
            {
                return SecureConnect.SelectedAdapter;
            }
            if (!string.IsNullOrWhiteSpace(SecureConnect.AdapterName) &&
                SecureConnect.WifiAdapters.Any(a => a.Equals(SecureConnect.AdapterName, StringComparison.OrdinalIgnoreCase)))
            {
                return SecureConnect.AdapterName;
            }
            return SecureConnect.WifiAdapters.FirstOrDefault();
        }

        internal static void ReconcileSavedProfilesLiveState(
            ObservableCollection<SavedWifiProfile> savedProfiles,
            ConnectedInterfaceInfo? connInfo,
            IReadOnlyList<WifiNetwork> scanResults)
        {
            if (savedProfiles == null || savedProfiles.Count == 0) return;

            string activeSsid = connInfo != null &&
                                !string.IsNullOrWhiteSpace(connInfo.Ssid) &&
                                !connInfo.Ssid.StartsWith("Disconnected", StringComparison.OrdinalIgnoreCase) &&
                                !connInfo.Ssid.Equals("No Wi-Fi Adapter", StringComparison.OrdinalIgnoreCase)
                ? connInfo.Ssid
                : string.Empty;

            var bySsid = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            if (scanResults != null)
            {
                foreach (var net in scanResults)
                {
                    if (string.IsNullOrWhiteSpace(net.Ssid)) continue;
                    string key = net.Ssid.Trim();
                    if (!bySsid.TryGetValue(key, out int prev) || net.SignalPercent > prev)
                        bySsid[key] = net.SignalPercent;
                }
            }

            foreach (var p in savedProfiles)
            {
                if (!string.IsNullOrEmpty(activeSsid) && activeSsid.Equals(p.Name, StringComparison.OrdinalIgnoreCase))
                {
                    p.IsConnected = true;
                    p.IsAvailable = true;
                    p.SignalPercent = connInfo!.Signal > 0
                        ? connInfo.Signal
                        : (bySsid.TryGetValue(p.Name, out int sig) ? sig : p.SignalPercent);
                }
                else
                {
                    p.IsConnected = false;
                    if (bySsid.TryGetValue(p.Name, out int sig))
                    {
                        p.IsAvailable = true;
                        p.SignalPercent = sig;
                    }
                    else
                    {
                        p.IsAvailable = false;
                        p.SignalPercent = 0;
                    }
                }
            }
        }

        private void SyncSavedProfilesLiveState(ConnectedInterfaceInfo? connInfo, List<WifiNetwork> scanResults)
        {
            try
            {
                Dispatch(() => ReconcileSavedProfilesLiveState(SecureConnect.SavedProfiles, connInfo, scanResults));
            }
            catch { }
        }

        public async Task RefreshSecureConnectProfilesAsync()
        {
            try
            {
                var profiles = await Task.Run(() => SecureConnectService.GetSavedProfiles());
                Dispatch(() =>
                {
                    SecureConnect.SavedProfiles.Clear();
                    foreach (var p in profiles)
                    {
                        SecureConnect.SavedProfiles.Add(p);
                    }
                    ReconcileSavedProfilesLiveState(SecureConnect.SavedProfiles, ConnectedInterface, Networks);
                });
            }
            catch { }
        }

        public void UpdateSecureConnectStatus(ConnectedInterfaceInfo connInfo, List<WifiNetwork> scanResults)
        {
            try
            {
                var wifiAdapters = SecureConnectService.GetWifiAdapters();
                Dispatch(() =>
                {
                    var names = wifiAdapters.Select(w => w.Name).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    if (!SecureConnect.WifiAdapters.SequenceEqual(names))
                    {
                        SecureConnect.WifiAdapters.Clear();
                        foreach (var n in names) SecureConnect.WifiAdapters.Add(n);
                    }

                    if (string.IsNullOrWhiteSpace(SecureConnect.SelectedAdapter) ||
                        !names.Any(n => n.Equals(SecureConnect.SelectedAdapter, StringComparison.OrdinalIgnoreCase)))
                    {
                        if (names.Count > 0) SecureConnect.SelectedAdapter = names[0];
                    }

                    var selectedInfo = wifiAdapters.FirstOrDefault(w => w.Name.Equals(SecureConnect.SelectedAdapter, StringComparison.OrdinalIgnoreCase))
                                       ?? wifiAdapters.FirstOrDefault();

                    bool isConnected = connInfo != null &&
                                       !string.IsNullOrWhiteSpace(connInfo.Ssid) &&
                                       !connInfo.Ssid.StartsWith("Disconnected", StringComparison.OrdinalIgnoreCase) &&
                                       !connInfo.Ssid.Equals("No Wi-Fi Adapter", StringComparison.OrdinalIgnoreCase);

                    SecureConnect.ConnectionState = isConnected ? "Connected" : "Disconnected";
                    SecureConnect.ConnectedSsid = isConnected ? connInfo!.Ssid : "Disconnected";
                    SecureConnect.ConnectedBssid = connInfo?.Bssid ?? "";
                    SecureConnect.ConnectedSignal = connInfo?.Signal ?? 0;
                    SecureConnect.ConnectedSecurity = connInfo?.Auth ?? "";
                    SecureConnect.ConnectedIp = isConnected ? (connInfo?.Ipv4 ?? "") : "";
                    SecureConnect.ConnectedLinkSpeed = isConnected && connInfo != null && connInfo.Channel > 0 ? $"{connInfo.Band} (Ch {connInfo.Channel})" : "";
                    SecureConnect.PhyLinkRateText = isConnected && connInfo != null && (connInfo.RxRateMbps > 0 || connInfo.TxRateMbps > 0)
                        ? $"{Math.Round(Math.Max(connInfo.RxRateMbps, connInfo.TxRateMbps))} Mbps"
                        : "";

                    SecureConnect.AdapterName = selectedInfo?.Name ?? (names.FirstOrDefault() ?? "No Wi-Fi Adapter");
                    SecureConnect.IsRadioOff = selectedInfo != null && (selectedInfo.IsSoftwareRadioOff || selectedInfo.IsHardwareRadioOff);
                    SecureConnect.IsHardwareRadioOff = selectedInfo != null && selectedInfo.IsHardwareRadioOff;
                    SecureConnect.RadioStateLabel = selectedInfo == null
                        ? "No Wi-Fi Adapter"
                        : (isConnected ? "Connected" : selectedInfo.StatusLabel);
                    SecureConnect.IsCaptivePortalDetected = Stabilizer.IsCaptivePortalDetected;
                    SecureConnect.HotspotActiveNotice = Hotspot.IsRunning
                        ? "Hotspot is active: switching Wi-Fi networks will briefly interrupt connected hotspot clients."
                        : string.Empty;
                });
            }
            catch { }
        }

        public void SyncSecureConnectAvailableNetworks(List<WifiNetwork> source)
        {
            try
            {
                if (source == null || source.Count == 0)
                {
                    Dispatch(() =>
                    {
                        _rawSecureConnectNetworks = new List<WifiNetwork>();
                        FilterSecureConnectNetworks();
                    });
                    return;
                }

                var deduped = DedupeNetworksByName(source, SecureConnect.PreferHighBand);
                var savedNames = new HashSet<string>(SecureConnect.SavedProfiles.Select(p => p.Name), StringComparer.OrdinalIgnoreCase);
                foreach (var net in deduped)
                {
                    net.IsSaved = savedNames.Contains(net.Ssid);

                    // Analyzer channel data is authoritative for band (PHY values alone are ambiguous).
                    var scanned = Networks.FirstOrDefault(s => s.Ssid.Equals(net.Ssid, StringComparison.OrdinalIgnoreCase) && s.Channel > 0 &&
                        (!SecureConnect.PreferHighBand || s.Channel > 14 || !Networks.Any(x => x.Ssid.Equals(net.Ssid, StringComparison.OrdinalIgnoreCase) && x.Channel > 14 && x.SignalPercent >= 40)));
                    if (scanned != null)
                    {
                        net.Channel = scanned.Channel;
                        net.FrequencyMHz = scanned.FrequencyMHz;
                        net.Band = !string.IsNullOrWhiteSpace(scanned.Band)
                            ? scanned.Band
                            : (net.FrequencyMHz >= 5925 ? "6 GHz" : (net.Channel > 14 ? "5 GHz" : "2.4 GHz"));
                    }

                    // Mark the connected SSID accurately
                    if (ConnectedInterface != null &&
                        !string.IsNullOrWhiteSpace(ConnectedInterface.Ssid) &&
                        !ConnectedInterface.Ssid.StartsWith("Disconnected", StringComparison.OrdinalIgnoreCase) &&
                        net.Ssid.Equals(ConnectedInterface.Ssid, StringComparison.OrdinalIgnoreCase))
                    {
                        net.IsConnected = true;
                        net.SignalPercent = ConnectedInterface.Signal > 0 ? ConnectedInterface.Signal : net.SignalPercent;
                    }
                }

                Dispatch(() =>
                {
                    _rawSecureConnectNetworks = deduped;
                    FilterSecureConnectNetworks();
                });
            }
            catch { }
        }

        public async Task RefreshSecureConnectNetworksAsync(bool forceNative = false)
        {
            try
            {
                SecureConnect.IsScanning = true;
                if (forceNative)
                {
                    _lastSecureConnectHwScanUtc = DateTime.UtcNow;
                    WifiScannerService.TriggerHardwareScan();
                }

                // Refresh saved profiles first so IsSaved badges match on the scanned network list
                await RefreshSecureConnectProfilesAsync();

                // Reuse Analyzer results if populated; otherwise query native WLAN + netsh scan
                List<WifiNetwork> source = !forceNative && Networks.Count > 0
                    ? Networks.ToList()
                    : await Task.Run(() => _scannerService.ScanNetworksAsync(ConnectedInterface, _settings?.ScanCadenceSeconds ?? 4, triggerHardwareScan: false));
                if (source.Count == 0)
                    source = await Task.Run(() => NativeWlanService.GetAvailableNetworks());

                SyncSecureConnectAvailableNetworks(source);
            }
            catch (Exception ex)
            {
                Dispatch(() => SecureConnect.StatusMessage = $"Scan error: {ex.Message}");
            }
            finally
            {
                SecureConnect.IsScanning = false;
            }
        }

        internal static List<WifiNetwork> DedupeNetworksByName(IEnumerable<WifiNetwork> networks, bool preferHighBand = false)
        {
            return networks
                .Where(n => !string.IsNullOrWhiteSpace(n.Ssid))
                .GroupBy(n => (n.Ssid == "[Hidden Network]" && !string.IsNullOrWhiteSpace(n.Bssid))
                    ? "hidden:" + n.Bssid
                    : n.Ssid.Trim(), StringComparer.OrdinalIgnoreCase)
                .Select(g =>
                {
                    if (preferHighBand)
                    {
                        var bestHigh = g.Where(n => n.Channel > 14 || n.Band.Contains("5") || n.Band.Contains("6"))
                                        .OrderByDescending(n => n.SignalPercent)
                                        .FirstOrDefault();
                        var bestOverall = g.OrderByDescending(n => n.SignalPercent).First();
                        if (bestHigh != null && (bestHigh.SignalPercent >= 45 || bestOverall.SignalPercent - bestHigh.SignalPercent <= 15))
                            return bestHigh;
                        return bestOverall;
                    }
                    return g.OrderByDescending(n => n.SignalPercent).First();
                })
                .ToList();
        }

        private void FilterSecureConnectNetworks()
        {
            var filter = SecureConnect.SearchFilter?.Trim();
            var filtered = string.IsNullOrEmpty(filter)
                ? _rawSecureConnectNetworks
                : _rawSecureConnectNetworks.Where(n => n.Ssid.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                                                       n.Bssid.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();

            var sorted = filtered.OrderByDescending(n => n.IsConnected)
                                 .ThenByDescending(n => n.IsSaved)
                                 .ThenByDescending(n => n.SignalPercent)
                                 .ToList();

            // In-place smooth reconciliation to eliminate UI selection loss and scroll jumping during auto-refresh
            var existingBySsid = SecureConnect.AvailableNetworks
                .GroupBy(n => n.Ssid.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < sorted.Count; i++)
            {
                var net = sorted[i];
                string key = net.Ssid.Trim();
                if (!seen.Add(key)) continue;

                if (existingBySsid.TryGetValue(key, out var existing))
                {
                    existing.CopyLiveValuesFrom(net);
                    existing.IsSaved = net.IsSaved;
                }
                else
                {
                    SecureConnect.AvailableNetworks.Insert(Math.Min(i, SecureConnect.AvailableNetworks.Count), net);
                }
            }

            for (int i = SecureConnect.AvailableNetworks.Count - 1; i >= 0; i--)
            {
                if (!seen.Contains(SecureConnect.AvailableNetworks[i].Ssid.Trim()))
                {
                    SecureConnect.AvailableNetworks.RemoveAt(i);
                }
            }

            // Reorder if needed to match sorted rank with minimal moves
            for (int i = 0; i < sorted.Count && i < SecureConnect.AvailableNetworks.Count; i++)
            {
                string expectedKey = sorted[i].Ssid.Trim();
                int currentIndex = -1;
                for (int j = i; j < SecureConnect.AvailableNetworks.Count; j++)
                {
                    if (string.Equals(SecureConnect.AvailableNetworks[j].Ssid.Trim(), expectedKey, StringComparison.OrdinalIgnoreCase))
                    {
                        currentIndex = j;
                        break;
                    }
                }
                if (currentIndex >= 0 && currentIndex != i)
                {
                    SecureConnect.AvailableNetworks.Move(currentIndex, i);
                }
            }

            SecureConnect.LastRefreshedTimeText = $"Updated: {DateTime.Now:HH:mm:ss}";
            SecureConnect.AutoRefreshStatusText = $"Auto-checking: {SecureConnect.AvailableNetworks.Count} available network(s) active";
        }

        private void OpenPasswordPromptForSsid(string ssid, string auth, string enc, bool isEditingExisting, string? hintStatus = null)
        {
            SecureConnect.PasswordPromptSsid = ssid;
            SecureConnect.PasswordPromptSecurity = auth;
            SecureConnect.PasswordPromptAuth = string.IsNullOrWhiteSpace(auth) ? "WPA2-Personal" : auth;
            SecureConnect.PasswordPromptEncryption = string.IsNullOrWhiteSpace(enc) ? "AES" : enc;
            SecureConnect.PasswordPromptIsHidden = false;
            SecureConnect.IsPasswordPromptEditingExisting = isEditingExisting;
            SecureConnect.PasswordPromptInput = "";
            SecureConnect.IsPasswordPromptOpen = true;
            SecureConnect.StatusMessage = hintStatus ?? (isEditingExisting
                ? $"Enter new password for '{ssid}'..."
                : $"Enter password for '{ssid}'...");
        }

        private async Task EnableWifiRadioAsync()
        {
            if (SecureConnect.IsHardwareRadioOff)
            {
                SecureConnect.StatusMessage = "⚠ Physical/hardware Wi-Fi switch is OFF on this device. Flip the hardware Wi-Fi switch/Fn key ON.";
                return;
            }
            ConnectionStabilizerService.UserDisconnectedWifi = false;
            SecureConnect.StatusMessage = "Turning Wi-Fi radio ON...";
            var res = await SecureConnectService.SetWifiRadioPowerAsync(true, ResolveSecureConnectWifiAdapter());
            SecureConnect.StatusMessage = res.message;
            await Task.Delay(800);
            await PerformScanAsync();
        }

        private async Task ConnectToNetworkAsync(WifiNetwork net)
        {
            if (net == null) return;

            if (net.IsConnected)
            {
                SecureConnect.StatusMessage = $"Already connected to '{net.Ssid}'.";
                return;
            }

            if (SecureConnect.IsRadioOff)
            {
                await EnableWifiRadioAsync();
            }

            if (net.Ssid == "[Hidden Network]")
            {
                SecureConnect.HiddenSsidInput = "";
                SecureConnect.HiddenPasswordInput = "";
                SecureConnect.HiddenIsNonBroadcast = true;
                SecureConnect.IsHiddenJoinOpen = true;
                SecureConnect.StatusMessage = "Enter the hidden network SSID and credentials.";
                return;
            }

            bool isSaved = SecureConnect.SavedProfiles.Any(p => p.Name.Equals(net.Ssid, StringComparison.OrdinalIgnoreCase));

            if (isSaved)
            {
                await ConnectToSavedProfileAsync(net.Ssid);
            }
            else if (net.Authentication.Contains("Enterprise", StringComparison.OrdinalIgnoreCase))
            {
                ConnectionStabilizerService.UserDisconnectedWifi = false;
                SecureConnect.IsConnecting = true;
                _isUserActionInProgress = true;
                ConnectionStabilizerService.BeginSecureConnectHandover();
                try
                {
                    SecureConnect.StatusMessage = $"Connecting to Enterprise network '{net.Ssid}'...";
                    var res = await SecureConnectService.ConnectWithPasswordAsync(net.Ssid, "", net.Authentication, net.Encryption, ResolveSecureConnectWifiAdapter());
                    SecureConnect.StatusMessage = res.message;
                    if (res.success) Stabilizer.TargetSsid = net.Ssid;
                }
                finally
                {
                    SecureConnect.IsConnecting = false;
                    _isUserActionInProgress = false;
                    ConnectionStabilizerService.EndSecureConnectHandover();
                }
                await Task.Delay(1000);
                await PerformScanAsync();
                await RefreshSecureConnectProfilesAsync();
            }
            else if (!net.IsSecured)
            {
                ConnectionStabilizerService.UserDisconnectedWifi = false;
                SecureConnect.IsConnecting = true;
                _isUserActionInProgress = true;
                ConnectionStabilizerService.BeginSecureConnectHandover();
                try
                {
                    string openAuth = net.IsOwe ? "OWE" : "Open";
                    SecureConnect.StatusMessage = $"Connecting to {(net.IsOwe ? "Enhanced Open (OWE)" : "open")} network '{net.Ssid}'...";
                    var res = await SecureConnectService.ConnectWithPasswordAsync(net.Ssid, "", openAuth, "None", ResolveSecureConnectWifiAdapter());
                    SecureConnect.StatusMessage = res.message;
                    if (res.success) Stabilizer.TargetSsid = net.Ssid;
                }
                finally
                {
                    SecureConnect.IsConnecting = false;
                    _isUserActionInProgress = false;
                    ConnectionStabilizerService.EndSecureConnectHandover();
                }
                await Task.Delay(1000);
                await PerformScanAsync();
                await RefreshSecureConnectProfilesAsync();
            }
            else
            {
                OpenPasswordPromptForSsid(net.Ssid, net.Authentication, net.Encryption, isEditingExisting: false);
            }
        }

        private async Task<bool> ConnectToSavedProfileAsync(string profileName, bool allowKeyRecoveryPrompt = true)
        {
            if (string.IsNullOrWhiteSpace(profileName)) return false;

            if (SecureConnect.IsRadioOff)
            {
                await EnableWifiRadioAsync();
            }

            (bool success, string message) res;
            ConnectionStabilizerService.UserDisconnectedWifi = false;
            SecureConnect.IsConnecting = true;
            _isUserActionInProgress = true;
            ConnectionStabilizerService.BeginSecureConnectHandover();
            try
            {
                SecureConnect.StatusMessage = $"⚡ Fast connecting to saved profile '{profileName}'...";
                res = await SecureConnectService.ConnectToProfileAsync(profileName, ResolveSecureConnectWifiAdapter());
                SecureConnect.StatusMessage = res.message;
                if (res.success) Stabilizer.TargetSsid = profileName;
            }
            finally
            {
                SecureConnect.IsConnecting = false;
                _isUserActionInProgress = false;
                ConnectionStabilizerService.EndSecureConnectHandover();
            }

            if (!res.success && allowKeyRecoveryPrompt &&
                (res.message.Contains("password", StringComparison.OrdinalIgnoreCase) ||
                 res.message.Contains("Authentication", StringComparison.OrdinalIgnoreCase) ||
                 res.message.Contains("did not complete", StringComparison.OrdinalIgnoreCase)))
            {
                var prof = SecureConnect.SavedProfiles.FirstOrDefault(p => p.Name.Equals(profileName, StringComparison.OrdinalIgnoreCase));
                string auth = prof?.Authentication ?? "WPA2-Personal";
                if (!auth.Contains("Open", StringComparison.OrdinalIgnoreCase) &&
                    !auth.Contains("OWE", StringComparison.OrdinalIgnoreCase) &&
                    !auth.Contains("Enterprise", StringComparison.OrdinalIgnoreCase))
                {
                    OpenPasswordPromptForSsid(profileName, auth, "AES", isEditingExisting: true,
                        hintStatus: $"Connection to '{profileName}' failed — enter updated password if key changed.");
                }
            }

            await Task.Delay(1200);
            await PerformScanAsync();
            await RefreshSecureConnectProfilesAsync();
            return res.success;
        }

        private async Task SubmitPasswordConnectAsync()
        {
            string ssid = SecureConnect.PasswordPromptSsid;
            string pass = SecureConnect.PasswordPromptInput;
            string auth = string.IsNullOrWhiteSpace(SecureConnect.PasswordPromptAuth) ? "WPA2-Personal" : SecureConnect.PasswordPromptAuth;
            string enc = string.IsNullOrWhiteSpace(SecureConnect.PasswordPromptEncryption) ? "AES" : SecureConnect.PasswordPromptEncryption;
            bool isHidden = SecureConnect.PasswordPromptIsHidden;

            if (string.IsNullOrWhiteSpace(ssid)) return;

            SecureConnect.IsPasswordPromptOpen = false;
            ConnectionStabilizerService.UserDisconnectedWifi = false;
            SecureConnect.IsConnecting = true;
            _isUserActionInProgress = true;
            ConnectionStabilizerService.BeginSecureConnectHandover();
            try
            {
                SecureConnect.StatusMessage = $"Saving profile and connecting to '{ssid}'...";
                var res = await SecureConnectService.ConnectWithPasswordAsync(
                    ssid,
                    pass,
                    auth,
                    enc,
                    ResolveSecureConnectWifiAdapter(),
                    isHidden);
                SecureConnect.StatusMessage = res.message;
                if (res.success) Stabilizer.TargetSsid = ssid;
            }
            finally
            {
                SecureConnect.IsConnecting = false;
                _isUserActionInProgress = false;
                ConnectionStabilizerService.EndSecureConnectHandover();
                SecureConnect.PasswordPromptInput = "";
                SecureConnect.IsPasswordPromptEditingExisting = false;
            }

            await Task.Delay(1200);
            await PerformScanAsync();
            await RefreshSecureConnectProfilesAsync();
        }

        private async Task SubmitHiddenJoinAsync()
        {
            string ssid = SecureConnect.HiddenSsidInput?.Trim() ?? "";
            string pass = SecureConnect.HiddenPasswordInput ?? "";
            string auth = SecureConnect.HiddenAuthSelected ?? "WPA2-Personal";
            string enc = SecureConnect.HiddenEncSelected ?? "AES";
            bool isHidden = SecureConnect.HiddenIsNonBroadcast;

            if (string.IsNullOrWhiteSpace(ssid))
            {
                SecureConnect.StatusMessage = "Enter a valid network SSID.";
                return;
            }

            if (SecureConnect.IsHiddenPasswordRequired && string.IsNullOrWhiteSpace(pass))
            {
                SecureConnect.StatusMessage = $"Security key is required for {auth}.";
                return;
            }

            if (!SecureConnect.IsHiddenPasswordRequired) enc = "None";

            SecureConnect.IsHiddenJoinOpen = false;
            ConnectionStabilizerService.UserDisconnectedWifi = false;
            SecureConnect.IsConnecting = true;
            _isUserActionInProgress = true;
            ConnectionStabilizerService.BeginSecureConnectHandover();
            try
            {
                SecureConnect.StatusMessage = $"Joining {(isHidden ? "hidden " : "")}network '{ssid}'...";
                var res = await SecureConnectService.ConnectWithPasswordAsync(
                    ssid, pass, auth, enc, ResolveSecureConnectWifiAdapter(), isHidden);
                SecureConnect.StatusMessage = res.message;
                if (res.success) Stabilizer.TargetSsid = ssid;
            }
            finally
            {
                SecureConnect.IsConnecting = false;
                _isUserActionInProgress = false;
                ConnectionStabilizerService.EndSecureConnectHandover();
                SecureConnect.HiddenPasswordInput = "";
            }

            await Task.Delay(1200);
            await PerformScanAsync();
            await RefreshSecureConnectProfilesAsync();
        }

        private async Task DisconnectNetworkAsync()
        {
            ConnectionStabilizerService.UserDisconnectedWifi = true;
            SecureConnect.IsConnecting = true;
            _isUserActionInProgress = true;
            ConnectionStabilizerService.BeginSecureConnectHandover();
            try
            {
                SecureConnect.StatusMessage = "Disconnecting Wi-Fi...";
                bool ok = await SecureConnectService.DisconnectAsync(ResolveSecureConnectWifiAdapter());
                SecureConnect.StatusMessage = ok ? "✓ Disconnected from Wi-Fi." : "Failed to disconnect.";
            }
            finally
            {
                SecureConnect.IsConnecting = false;
                _isUserActionInProgress = false;
                ConnectionStabilizerService.EndSecureConnectHandover();
            }
            await Task.Delay(800);
            await PerformScanAsync();
            await RefreshSecureConnectProfilesAsync();
        }

        private async Task ForgetProfileAsync(string profileName)
        {
            if (string.IsNullOrWhiteSpace(profileName)) return;
            SecureConnect.StatusMessage = $"Removing profile '{profileName}'...";
            bool ok = await SecureConnectService.ForgetProfileAsync(profileName, ResolveSecureConnectWifiAdapter());
            SecureConnect.StatusMessage = ok ? $"✓ Profile '{profileName}' forgotten from Secure Connect & Windows." : $"Could not remove profile '{profileName}'.";
            await RefreshSecureConnectProfilesAsync();
            await PerformScanAsync();
        }

        private DateTime _lastRoamingSwitchTime = DateTime.MinValue;
        private int _weakRoamingSamples = 0;

        public async Task CheckSmartAutoRoamingAsync()
        {
            if (!SecureConnect.IsSmartAutoRoamingEnabled) return;
            if (_isUserActionInProgress || SecureConnect.IsConnecting) return;
            if (ConnectionStabilizerService.IsWakeOrSuspendPaused)
            {
                _weakRoamingSamples = 0;
                SecureConnect.RoamingStatusText = $"Smart Roaming: Stabilizing after system wake ({ConnectionStabilizerService.WakeGraceSecondsRemaining}s)...";
                return;
            }

            string currentSsid = ConnectedInterface?.Ssid ?? "";
            if (string.IsNullOrWhiteSpace(currentSsid) || currentSsid.StartsWith("Disconnected", StringComparison.OrdinalIgnoreCase))
            {
                _weakRoamingSamples = 0;
                SecureConnect.RoamingStatusText = "Smart Roaming: Idle (Wi-Fi disconnected)";
                return;
            }

            int currentSignal = ConnectedInterface?.Signal ?? 0;
            if (currentSignal <= 0 || currentSignal > SecureConnect.RoamingSignalThreshold)
            {
                _weakRoamingSamples = 0;
                SecureConnect.RoamingStatusText = $"Smart Roaming: Link healthy ({currentSsid} • {currentSignal}%)";
                return;
            }

            if ((DateTime.UtcNow - _lastRoamingSwitchTime).TotalSeconds < 30)
            {
                int remainingCooldown = 30 - (int)(DateTime.UtcNow - _lastRoamingSwitchTime).TotalSeconds;
                SecureConnect.RoamingStatusText = $"Smart Roaming: Handover cooldown active ({remainingCooldown}s remaining)";
                return;
            }

            int minRequiredSignal = currentSignal + SecureConnect.RoamingHysteresisDelta;
            var candidates = SecureConnect.SavedProfiles
                .Where(p => p.IsAvailable &&
                            !p.Name.Equals(currentSsid, StringComparison.OrdinalIgnoreCase) &&
                            p.SignalPercent >= minRequiredSignal)
                .OrderByDescending(p => p.SignalPercent)
                .ToList();

            if (candidates.Count == 0)
            {
                SecureConnect.RoamingStatusText = $"Smart Roaming: Link weak ({currentSignal}%), searching for saved network with +{SecureConnect.RoamingHysteresisDelta}% advantage...";
                return;
            }

            // Dwell guard: require 2 consecutive weak-signal scans before switching APs
            if (++_weakRoamingSamples < 2)
            {
                SecureConnect.RoamingStatusText = $"Smart Roaming: Verifying weak link ({currentSignal}%) before roaming to '{candidates[0].Name}'...";
                return;
            }

            var target = candidates[0];
            _weakRoamingSamples = 0;
            string hotspotNote = Hotspot.IsRunning ? " (Active Hotspot may briefly pause during uplink switch)" : "";
            SecureConnect.RoamingStatusText = $"🔄 Smart Roam: Handing over from '{currentSsid}' ({currentSignal}%) to '{target.Name}' ({target.SignalPercent}%)...{hotspotNote}";

            bool ok = await ConnectToSavedProfileAsync(target.Name, allowKeyRecoveryPrompt: false);
            _lastRoamingSwitchTime = DateTime.UtcNow;
            if (ok)
            {
                Stabilizer.TargetSsid = target.Name;
                _timelineService.RecordEvent("Smart Roam", currentSsid, ConnectedInterface?.Bssid ?? "-", ConnectedInterface?.Ipv4 ?? "-",
                    $"Auto-roaming to stronger saved network '{target.Name}' ({target.SignalPercent}% vs {currentSignal}%)");
                SecureConnect.RoamingStatusText = $"✓ Smart Roam: Handed over to '{target.Name}' ({target.SignalPercent}%)";
            }
            else
            {
                SecureConnect.RoamingStatusText = $"⚠ Smart Roam attempt to '{target.Name}' did not complete (cooldown 30s).";
            }
        }

        #endregion

        #region Application Updates

        private bool IsBusyForAutoUpdateRestart() =>
            Hotspot.IsRunning || SpeedMetrics.IsTesting || SecureConnect.IsConnecting;

        private void TryApplyDeferredAutoUpdate()
        {
            if (_isDisposed || !Settings.IsAutoInstallUpdates || !IsUpdateStagedReady || IsUpdating) return;
            if (!IsBusyForAutoUpdateRestart())
            {
                _ = InstallUpdateInternalAsync(isManual: false);
            }
        }

        public async Task CheckForUpdatesInternalAsync(bool isManual)
        {
            if (IsCheckingForUpdates || IsUpdating) return;

            IsCheckingForUpdates = true;
            if (isManual) UpdateStatusMessage = "Checking GitHub origin/main for newer releases...";

            try
            {
                var res = await AppUpdateService.CheckForUpdateAsync(AppVersionString, Settings);
                _settings.LastUpdateCheckUtc = DateTime.UtcNow;
                OnPropertyChanged(nameof(LastUpdateCheckText));
                if (isManual) _settingsService.SaveSettings(_settings);

                if (!res.Success)
                {
                    if (isManual)
                    {
                        UpdateStatusMessage = $"⚠ {res.ErrorMessage}";
                    }
                    return;
                }

                if (res.IsUpdateAvailable)
                {
                    bool newlyDetected = !IsUpdateAvailable ||
                                         !string.Equals(LatestAvailableVersion, res.LatestVersion, StringComparison.OrdinalIgnoreCase);

                    LatestAvailableVersion = res.LatestVersion;
                    IsUpdateAvailable = true;
                    UpdateReleaseNotes = string.IsNullOrWhiteSpace(res.ReleaseNotes)
                        ? $"New release {res.LatestVersion} is published on GitHub (main)."
                        : res.ReleaseNotes;
                    UpdateStatusMessage = IsUpdateStagedReady
                        ? $"✓ {res.LatestVersion} downloaded & verified — click 'Restart & Install' when ready."
                        : $"⬆ Update available: {res.LatestVersion} (installed: {AppVersionString})";
                    IsUpdateBannerVisible = true;

                    if (newlyDetected && !Settings.IsAutoInstallUpdates)
                    {
                        OnTrayUpdateAlert?.Invoke(
                            $"Update Available ({res.LatestVersion})",
                            "Open Wi-Fi Analyzer & Hotspot Pro to review release notes and install.");
                    }

                    if (Settings.IsAutoInstallUpdates)
                    {
                        await InstallUpdateInternalAsync(isManual: false);
                    }
                }
                else
                {
                    IsUpdateAvailable = false;
                    LatestAvailableVersion = res.LatestVersion;
                    UpdateReleaseNotes = string.Empty;
                    IsUpdateBannerVisible = false;
                    UpdateStatusMessage = $"✓ Up to date ({AppVersionString})";
                }
            }
            catch (Exception ex)
            {
                if (isManual) UpdateStatusMessage = $"⚠ Update check failed: {ex.Message}";
            }
            finally
            {
                IsCheckingForUpdates = false;
                CommandManager.InvalidateRequerySuggested();
            }
        }

        public async Task InstallUpdateInternalAsync(bool isManual)
        {
            if (!IsUpdateAvailable || IsUpdating) return;

            string targetVersion = LatestAvailableVersion;
            if (!AppUpdateService.CanSelfUpdateRunningExecutable(out _, out string hostReason))
            {
                if (isManual) UpdateStatusMessage = $"⚠ {hostReason}";
                return;
            }

            _updateCts?.Cancel();
            _updateCts?.Dispose();
            _updateCts = new CancellationTokenSource();
            var token = _updateCts.Token;

            IsUpdating = true;
            UpdateDownloadProgress = 0;

            try
            {
                string stagedPath = _stagedUpdatePath;
                if (string.IsNullOrWhiteSpace(stagedPath) ||
                    !string.Equals(_stagedUpdateVersion, targetVersion, StringComparison.OrdinalIgnoreCase) ||
                    !System.IO.File.Exists(stagedPath))
                {
                    UpdateStatusMessage = $"Downloading & verifying {targetVersion} from GitHub...";
                    var progress = new Progress<int>(pct =>
                    {
                        UpdateDownloadProgress = pct;
                        UpdateStatusMessage = $"Downloading {targetVersion} from GitHub... {pct}%";
                    });

                    var dl = await AppUpdateService.DownloadAndVerifyAsync(targetVersion, progress, Settings, token);
                    if (!dl.Success)
                    {
                        UpdateStatusMessage = $"⚠ {dl.ErrorMessage}";
                        return;
                    }

                    stagedPath = dl.StagedFilePath;
                    _stagedUpdatePath = stagedPath;
                    _stagedUpdateVersion = targetVersion;
                    NotifyUpdateButtonsChanged();
                }

                // Defer automatic restart when Hotspot / Speed Test / Wi-Fi connect is active so clients are never dropped unexpectedly.
                if (!isManual && IsBusyForAutoUpdateRestart())
                {
                    UpdateDownloadProgress = 100;
                    UpdateStatusMessage = $"✓ {targetVersion} downloaded & verified — click 'Restart & Install' when Hotspot/test is idle.";
                    IsUpdateBannerVisible = true;
                    OnTrayUpdateAlert?.Invoke(
                        $"Update {targetVersion} Ready",
                        "Staged and verified — will install automatically once Hotspot/tests finish.");
                    return;
                }

                if (!isManual)
                {
                    IsUpdateAutoCountdownActive = true;
                    for (int sec = 5; sec > 0; sec--)
                    {
                        token.ThrowIfCancellationRequested();
                        UpdateStatusMessage = $"✓ {targetVersion} verified — restarting to update in {sec}s...";
                        await Task.Delay(1000, token);
                    }
                    IsUpdateAutoCountdownActive = false;

                    if (IsBusyForAutoUpdateRestart())
                    {
                        UpdateStatusMessage = $"✓ {targetVersion} ready — click 'Restart & Install' when Hotspot is idle.";
                        return;
                    }
                }

                bool relaunchMinimized = !isManual && (App.IsStartMinimized || (Application.Current?.MainWindow?.IsVisible == false));
                UpdateStatusMessage = $"Starting {targetVersion} installer and upgrading...";
                var (launched, err) = AppUpdateService.LaunchUpdaterAndPrepareRestart(stagedPath, relaunchMinimized);
                if (!launched)
                {
                    UpdateStatusMessage = $"⚠ {err}";
                    return;
                }

                App.ShutdownForUpdate();
            }
            catch (OperationCanceledException)
            {
                IsUpdateAutoCountdownActive = false;
                UpdateStatusMessage = $"Update {targetVersion} downloaded — click 'Update Now' when ready.";
            }
            catch (Exception ex)
            {
                IsUpdateAutoCountdownActive = false;
                UpdateStatusMessage = $"⚠ Update install error: {ex.Message}";
            }
            finally
            {
                IsUpdating = false;
                CommandManager.InvalidateRequerySuggested();
            }
        }

        #endregion

        public void Dispose()
        {
            _isDisposed = true;
            try { _miniWindow?.Close(); } catch { }
            try { _networkInfoWindow?.AllowClose(); _networkInfoWindow?.Close(); } catch { }
            try { SecureConnectService.SetFullPowerMode(false); } catch { }
            _stabilizerService?.Dispose();
            if (_networkAddressChangedHandler != null)
                NetworkChange.NetworkAddressChanged -= _networkAddressChangedHandler;
            if (_networkAvailabilityChangedHandler != null)
                NetworkChange.NetworkAvailabilityChanged -= _networkAvailabilityChangedHandler;
            if (_powerModeChangedHandler != null)
            {
                try { SystemEvents.PowerModeChanged -= _powerModeChangedHandler; } catch { }
            }

            _scanTimer?.Stop();
            _trafficTimer?.Stop();
            _settingsDebounceTimer?.Stop();
            _updateCheckTimer?.Stop();
            try { _updateCts?.Cancel(); _updateCts?.Dispose(); } catch { }
            _speedTestCts?.Cancel();
            _speedTestCts?.Dispose();

            // Await in-flight engage task up to 2.5s before tearing down NetQoS policies
            Task? engageTask;
            lock (_engageTaskLock) { engageTask = _activeEngageTask; }
            if (engageTask != null && !engageTask.IsCompleted)
            {
                try { engageTask.Wait(2500); } catch { }
            }

            _priorityEngageLock?.Dispose();
            _tcpToggleLock?.Dispose();
            _liveJitterPing?.Dispose();
            _dnsCacheService?.Dispose();
            // Policy cleanup runs once from App.OnExit; duplicating it here can delete
            // policies while a shutdown engage task is still finishing.
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
