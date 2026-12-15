using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace WifiAnalyzerHotspot.Models
{
    public class AppSettingsModel : INotifyPropertyChanged
    {
        // ==================== SECURE DNS (DoH) ====================
        private bool _isSecureDnsEnabled = false;
        private string _selectedDnsProvider = "Cloudflare (1.1.1.1)";
        private string _customDohUrl = "https://cloudflare-dns.com/dns-query";
        private string _dnsStatusMessage = "Secure DNS is disabled (using standard system DNS)";
        private bool _isDnsTesting = false;

        public bool IsSecureDnsEnabled
        {
            get => _isSecureDnsEnabled;
            set { _isSecureDnsEnabled = value; OnPropertyChanged(); }
        }

        public string SelectedDnsProvider
        {
            get => _selectedDnsProvider;
            set
            {
                _selectedDnsProvider = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsCustomDohSelected));
                UpdateDohUrlFromPreset();
            }
        }

        public string CustomDohUrl
        {
            get => _customDohUrl;
            set { _customDohUrl = value; OnPropertyChanged(); }
        }

        [JsonIgnore]
        public bool IsCustomDohSelected => _selectedDnsProvider.Contains("Custom", StringComparison.OrdinalIgnoreCase);

        [JsonIgnore]
        public string DnsStatusMessage
        {
            get => _dnsStatusMessage;
            set { _dnsStatusMessage = value; OnPropertyChanged(); }
        }

        [JsonIgnore]
        public bool IsDnsTesting
        {
            get => _isDnsTesting;
            set { _isDnsTesting = value; OnPropertyChanged(); }
        }

        private void UpdateDohUrlFromPreset()
        {
            if (_selectedDnsProvider.Contains("Cloudflare"))
                _customDohUrl = "https://cloudflare-dns.com/dns-query";
            else if (_selectedDnsProvider.Contains("Google"))
                _customDohUrl = "https://dns.google/dns-query";
            else if (_selectedDnsProvider.Contains("Quad9"))
                _customDohUrl = "https://dns.quad9.net/dns-query";
            else if (_selectedDnsProvider.Contains("AdGuard"))
                _customDohUrl = "https://dns.adguard-dns.com/dns-query";
            OnPropertyChanged(nameof(CustomDohUrl));
        }

        // ==================== CAPTIVE PORTAL & KEEP-ALIVE ====================
        private bool _useHttpHeadCaptivePortal = true;
        private string _selectedCaptivePortalPreset = "Microsoft Connect Test";
        private string _captivePortalUrl = "http://www.msftconnecttest.com/connecttest.txt";
        private bool _autoDetectCaptivePortalRedirect = true;
        private string _captivePortalStatusMessage = "Ready to test or keep alive";
        private bool _isCaptiveTesting = false;

        public bool UseHttpHeadCaptivePortal
        {
            get => _useHttpHeadCaptivePortal;
            set { _useHttpHeadCaptivePortal = value; OnPropertyChanged(); }
        }

        public string SelectedCaptivePortalPreset
        {
            get => _selectedCaptivePortalPreset;
            set
            {
                _selectedCaptivePortalPreset = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsCustomCaptiveSelected));
                UpdateCaptiveUrlFromPreset();
            }
        }

        public string CaptivePortalUrl
        {
            get => _captivePortalUrl;
            set { _captivePortalUrl = value; OnPropertyChanged(); }
        }

        [JsonIgnore]
        public bool IsCustomCaptiveSelected => _selectedCaptivePortalPreset.Contains("Custom", StringComparison.OrdinalIgnoreCase);

        public bool AutoDetectCaptivePortalRedirect
        {
            get => _autoDetectCaptivePortalRedirect;
            set { _autoDetectCaptivePortalRedirect = value; OnPropertyChanged(); }
        }

        [JsonIgnore]
        public string CaptivePortalStatusMessage
        {
            get => _captivePortalStatusMessage;
            set { _captivePortalStatusMessage = value; OnPropertyChanged(); }
        }

        [JsonIgnore]
        public bool IsCaptiveTesting
        {
            get => _isCaptiveTesting;
            set { _isCaptiveTesting = value; OnPropertyChanged(); }
        }

        private void UpdateCaptiveUrlFromPreset()
        {
            if (_selectedCaptivePortalPreset.Contains("Microsoft"))
                _captivePortalUrl = "http://www.msftconnecttest.com/connecttest.txt";
            else if (_selectedCaptivePortalPreset.Contains("Google"))
                _captivePortalUrl = "http://connectivitycheck.gstatic.com/generate_204";
            else if (_selectedCaptivePortalPreset.Contains("Mozilla") || _selectedCaptivePortalPreset.Contains("Firefox"))
                _captivePortalUrl = "http://detectportal.firefox.com/canonical.html";
            else if (_selectedCaptivePortalPreset.Contains("Cloudflare"))
                _captivePortalUrl = "http://cp.cloudflare.com/generate_204";
            OnPropertyChanged(nameof(CaptivePortalUrl));
        }

        // ==================== PROXY SETTINGS ====================
        private bool _isProxyEnabled = false;
        private string _proxyType = "System Proxy"; // "System Proxy" or "Manual Proxy"
        private string _proxyHost = "127.0.0.1";
        private int _proxyPort = 8080;
        private bool _proxyBypassLocal = true;
        private string _proxyUsername = "";
        private string _proxyPassword = "";
        private string _proxyStatusMessage = "Proxy is disabled (Direct Connection)";
        private bool _isProxyTesting = false;

        public bool IsProxyEnabled
        {
            get => _isProxyEnabled;
            set { _isProxyEnabled = value; OnPropertyChanged(); }
        }

        public string ProxyType
        {
            get => _proxyType;
            set
            {
                _proxyType = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsManualProxySelected));
            }
        }

        [JsonIgnore]
        public bool IsManualProxySelected => _proxyType.Contains("Manual", StringComparison.OrdinalIgnoreCase);

        public string ProxyHost
        {
            get => _proxyHost;
            set { _proxyHost = value; OnPropertyChanged(); }
        }

        public int ProxyPort
        {
            get => _proxyPort;
            set { _proxyPort = Math.Clamp(value, 1, 65535); OnPropertyChanged(); }
        }

        public bool ProxyBypassLocal
        {
            get => _proxyBypassLocal;
            set { _proxyBypassLocal = value; OnPropertyChanged(); }
        }

        public string ProxyUsername
        {
            get => _proxyUsername;
            set { _proxyUsername = value; OnPropertyChanged(); }
        }

        public string ProxyPassword
        {
            get => _proxyPassword;
            set { _proxyPassword = value; OnPropertyChanged(); }
        }

        [JsonIgnore]
        public string ProxyStatusMessage
        {
            get => _proxyStatusMessage;
            set { _proxyStatusMessage = value; OnPropertyChanged(); }
        }

        [JsonIgnore]
        public bool IsProxyTesting
        {
            get => _isProxyTesting;
            set { _isProxyTesting = value; OnPropertyChanged(); }
        }

        // ==================== ADVANCED NETWORK CONDITIONS ====================
        private int _probeTimeoutMs = 1500;
        private int _vpnReconnectBufferSeconds = 3;
        private bool _dnsFallbackEnabled = true;

        public int ProbeTimeoutMs
        {
            get => _probeTimeoutMs;
            set { _probeTimeoutMs = Math.Clamp(value, 300, 10000); OnPropertyChanged(); }
        }

        public int VpnReconnectBufferSeconds
        {
            get => _vpnReconnectBufferSeconds;
            set { _vpnReconnectBufferSeconds = Math.Clamp(value, 1, 30); OnPropertyChanged(); }
        }

        public bool DnsFallbackEnabled
        {
            get => _dnsFallbackEnabled;
            set { _dnsFallbackEnabled = value; OnPropertyChanged(); }
        }

        // ==================== WINDOWS STARTUP & AUTOMATION ====================
        private bool _startWithWindows = false;
        private bool _startMinimized = false;
        private bool _autoStartHotspotOnLaunch = false;
        private bool _autoStartStabilizerOnLaunch = false;
        private string _startupStatusMessage = "Startup configuration ready";
        private string _analyzerViewMode = "Spectrum"; // "Spectrum" or "Timeline"

        public bool StartWithWindows
        {
            get => _startWithWindows;
            set { _startWithWindows = value; OnPropertyChanged(); }
        }

        public bool StartMinimized
        {
            get => _startMinimized;
            set { _startMinimized = value; OnPropertyChanged(); }
        }

        public bool AutoStartHotspotOnLaunch
        {
            get => _autoStartHotspotOnLaunch;
            set { _autoStartHotspotOnLaunch = value; OnPropertyChanged(); }
        }

        public bool AutoStartStabilizerOnLaunch
        {
            get => _autoStartStabilizerOnLaunch;
            set { _autoStartStabilizerOnLaunch = value; OnPropertyChanged(); }
        }

        [JsonIgnore]
        public string StartupStatusMessage
        {
            get => _startupStatusMessage;
            set { _startupStatusMessage = value; OnPropertyChanged(); }
        }

        public string AnalyzerViewMode
        {
            get => _analyzerViewMode;
            set { _analyzerViewMode = value; OnPropertyChanged(); }
        }

        // ==================== SIDEBAR COMPACT DISPLAY ====================
        private bool _isSidebarCollapsed = false;
        public bool IsSidebarCollapsed
        {
            get => _isSidebarCollapsed;
            set { _isSidebarCollapsed = value; OnPropertyChanged(); }
        }

        // ==================== HOTSPOT WATCHDOG & BLOCKED CLIENTS ====================
        private int _hotspotWatchdogIntervalSeconds = 5;
        public int HotspotWatchdogIntervalSeconds
        {
            get => _hotspotWatchdogIntervalSeconds;
            set { _hotspotWatchdogIntervalSeconds = value; OnPropertyChanged(); }
        }

        private bool _isHealthCheckEnabled = true;
        public bool IsHealthCheckEnabled
        {
            get => _isHealthCheckEnabled;
            set { _isHealthCheckEnabled = value; OnPropertyChanged(); }
        }

        private bool _keepHotspotAlive = true;
        public bool KeepHotspotAlive
        {
            get => _keepHotspotAlive;
            set { _keepHotspotAlive = value; OnPropertyChanged(); }
        }

        private bool _neverSleep247Hotspot = true;
        /// <summary>
        /// 24/7 Always-On Hotspot Mode: prevents Windows idle timeout, disables PeerlessTimeout,
        /// engages Away Mode wake lock, and keeps SoftAP broadcasting indefinitely for the next day.
        /// </summary>
        public bool NeverSleep247Hotspot
        {
            get => _neverSleep247Hotspot;
            set { _neverSleep247Hotspot = value; OnPropertyChanged(); }
        }

        private bool _autoScanEnabled = true;
        public bool AutoScanEnabled
        {
            get => _autoScanEnabled;
            set { _autoScanEnabled = value; OnPropertyChanged(); }
        }

        private bool _autoRefreshSecureConnect = true;
        public bool AutoRefreshSecureConnect
        {
            get => _autoRefreshSecureConnect;
            set { _autoRefreshSecureConnect = value; OnPropertyChanged(); }
        }

        private int _scanCadenceSeconds = 4;
        public int ScanCadenceSeconds
        {
            get => _scanCadenceSeconds;
            set { _scanCadenceSeconds = value; OnPropertyChanged(); }
        }

        private bool _batterySaverFallbackEnabled = true;
        public bool BatterySaverFallbackEnabled
        {
            get => _batterySaverFallbackEnabled;
            set { _batterySaverFallbackEnabled = value; OnPropertyChanged(); }
        }

        private bool _enableSmartAutoRoaming = false;
        public bool EnableSmartAutoRoaming
        {
            get => _enableSmartAutoRoaming;
            set { _enableSmartAutoRoaming = value; OnPropertyChanged(); }
        }

        private int _autoRoamingSignalThreshold = 35;
        public int AutoRoamingSignalThreshold
        {
            get => _autoRoamingSignalThreshold;
            set { _autoRoamingSignalThreshold = value; OnPropertyChanged(); }
        }

        private int _autoRoamingHysteresisDelta = 20;
        public int AutoRoamingHysteresisDelta
        {
            get => _autoRoamingHysteresisDelta;
            set { _autoRoamingHysteresisDelta = value; OnPropertyChanged(); }
        }

        private bool _forceMaxWifiPower = true;
        public bool ForceMaxWifiPower
        {
            get => _forceMaxWifiPower;
            set { _forceMaxWifiPower = value; OnPropertyChanged(); }
        }

        private bool _enableLegacyAdapterBoost = false;
        public bool EnableLegacyAdapterBoost
        {
            get => _enableLegacyAdapterBoost;
            set { _enableLegacyAdapterBoost = value; OnPropertyChanged(); }
        }

        private string _hotspotSsid = "Wifi_Hotspot";
        public string HotspotSsid
        {
            get => _hotspotSsid;
            set { _hotspotSsid = value ?? "Wifi_Hotspot"; OnPropertyChanged(); }
        }

        private string _hotspotPassword = string.Empty;
        public string HotspotPassword
        {
            get => _hotspotPassword;
            set { _hotspotPassword = value ?? string.Empty; OnPropertyChanged(); }
        }

        private string _hotspotBand = "2.4 GHz";
        public string HotspotBand
        {
            get => _hotspotBand;
            set { _hotspotBand = value ?? "2.4 GHz"; OnPropertyChanged(); }
        }

        private string _hotspotChannel = "Auto (Recommended)";
        public string HotspotChannel
        {
            get => _hotspotChannel;
            set { _hotspotChannel = value ?? "Auto (Recommended)"; OnPropertyChanged(); }
        }

        // ==================== ACTIVE KEEP-ALIVE SETTINGS ====================
        private bool _isKeepAliveActive = false;
        public bool IsKeepAliveActive
        {
            get => _isKeepAliveActive;
            set { _isKeepAliveActive = value; OnPropertyChanged(); }
        }

        private int _keepAliveIntervalSeconds = 1;
        public int KeepAliveIntervalSeconds
        {
            get => _keepAliveIntervalSeconds;
            set { _keepAliveIntervalSeconds = Math.Clamp(value, 1, 60); OnPropertyChanged(); }
        }

        private string _keepAliveTarget = "1.1.1.1";
        public string KeepAliveTarget
        {
            get => _keepAliveTarget;
            set { _keepAliveTarget = value ?? "1.1.1.1"; OnPropertyChanged(); }
        }

        private string _keepAliveMethod = "ICMP Ping (Ultra-Lightweight / Fast)";
        public string KeepAliveMethod
        {
            get => _keepAliveMethod;
            set { _keepAliveMethod = value ?? "ICMP Ping (Ultra-Lightweight / Fast)"; OnPropertyChanged(); }
        }

        // ==================== ACTIVE RECONNECT SETTINGS ====================
        private bool _isReconnectActive = false;
        public bool IsReconnectActive
        {
            get => _isReconnectActive;
            set { _isReconnectActive = value; OnPropertyChanged(); }
        }

        private string _targetSsid = string.Empty;
        public string TargetSsid
        {
            get => _targetSsid;
            set { _targetSsid = value ?? string.Empty; OnPropertyChanged(); }
        }

        private int _failureThreshold = 3;
        public int FailureThreshold
        {
            get => _failureThreshold;
            set { _failureThreshold = Math.Clamp(value, 1, 10); OnPropertyChanged(); }
        }

        private string _reconnectStrategy = "Fast Wi-Fi Re-auth (Instant 802.11 Reconnect)";
        public string ReconnectStrategy
        {
            get => _reconnectStrategy;
            set { _reconnectStrategy = value ?? "Fast Wi-Fi Re-auth (Instant 802.11 Reconnect)"; OnPropertyChanged(); }
        }

        private int _reconnectBufferSeconds = 10;
        public int ReconnectBufferSeconds
        {
            get => _reconnectBufferSeconds;
            set { _reconnectBufferSeconds = Math.Clamp(value, 3, 60); OnPropertyChanged(); }
        }

        private bool _preserveGigabitLinkSpeed = false;
        public bool PreserveGigabitLinkSpeed
        {
            get => _preserveGigabitLinkSpeed;
            set { _preserveGigabitLinkSpeed = value; OnPropertyChanged(); }
        }

        // ==================== SECURE CONNECT SETTINGS ====================
        private bool _isSecureConnectEnabled = false;
        public bool IsSecureConnectEnabled
        {
            get => _isSecureConnectEnabled;
            set { _isSecureConnectEnabled = value; OnPropertyChanged(); }
        }

        private bool _isSecureConnectFullPower = true;
        public bool IsSecureConnectFullPower
        {
            get => _isSecureConnectFullPower;
            set { _isSecureConnectFullPower = value; OnPropertyChanged(); }
        }

        private string _selectedSecureConnectAdapter = "";
        public string SelectedSecureConnectAdapter
        {
            get => _selectedSecureConnectAdapter;
            set { _selectedSecureConnectAdapter = value ?? ""; OnPropertyChanged(); }
        }

        private bool _preferHighBandInSecureConnect = true;
        public bool PreferHighBandInSecureConnect
        {
            get => _preferHighBandInSecureConnect;
            set { _preferHighBandInSecureConnect = value; OnPropertyChanged(); }
        }

        private bool _hasMigratedGigabitOptIn = false;
        public bool HasMigratedGigabitOptIn
        {
            get => _hasMigratedGigabitOptIn;
            set { _hasMigratedGigabitOptIn = value; OnPropertyChanged(); }
        }

        private bool _hasModifiedDriverProperties = false;
        public bool HasModifiedDriverProperties
        {
            get => _hasModifiedDriverProperties;
            set { _hasModifiedDriverProperties = value; OnPropertyChanged(); }
        }

        private System.Collections.Generic.Dictionary<string, string> _originalDriverPropertiesBackup = new(StringComparer.OrdinalIgnoreCase);
        public System.Collections.Generic.Dictionary<string, string> OriginalDriverPropertiesBackup
        {
            get => _originalDriverPropertiesBackup;
            set { _originalDriverPropertiesBackup = value ?? new(StringComparer.OrdinalIgnoreCase); OnPropertyChanged(); }
        }

        private bool _enableTcpGamingTuning = false;
        public bool EnableTcpGamingTuning
        {
            get => _enableTcpGamingTuning;
            set { _enableTcpGamingTuning = value; OnPropertyChanged(); }
        }

        private System.Collections.Generic.Dictionary<string, string> _originalTcpSettingsBackup = new(StringComparer.OrdinalIgnoreCase);
        public System.Collections.Generic.Dictionary<string, string> OriginalTcpSettingsBackup
        {
            get => _originalTcpSettingsBackup;
            set { _originalTcpSettingsBackup = value ?? new(StringComparer.OrdinalIgnoreCase); OnPropertyChanged(); }
        }

        private bool _enableAntiBufferbloat = false;
        public bool EnableAntiBufferbloat
        {
            get => _enableAntiBufferbloat;
            set { _enableAntiBufferbloat = value; OnPropertyChanged(); }
        }

        private bool _enableHotspotQos = true;
        public bool EnableHotspotQos
        {
            get => _enableHotspotQos;
            set { _enableHotspotQos = value; OnPropertyChanged(); }
        }

        private int _maxHotspotClients = 8;
        public int MaxHotspotClients
        {
            get => _maxHotspotClients;
            set { _maxHotspotClients = value; OnPropertyChanged(); }
        }

        private string _bufferbloatTarget = "Hotspot Only";
        public string BufferbloatTarget
        {
            get => _bufferbloatTarget;
            set { _bufferbloatTarget = value; OnPropertyChanged(); }
        }

        private string _bufferbloatLineSpeed = "Auto (Sync from Speed Test)";
        public string BufferbloatLineSpeed
        {
            get => _bufferbloatLineSpeed;
            set { _bufferbloatLineSpeed = value; OnPropertyChanged(); }
        }

        private double _measuredDownloadMbps = 0;
        public double MeasuredDownloadMbps
        {
            get => _measuredDownloadMbps;
            set { _measuredDownloadMbps = value; OnPropertyChanged(); }
        }

        private double _measuredUploadMbps = 0;
        public double MeasuredUploadMbps
        {
            get => _measuredUploadMbps;
            set { _measuredUploadMbps = value; OnPropertyChanged(); }
        }

        private string? _measuredNetworkSignature;
        public string? MeasuredNetworkSignature
        {
            get => _measuredNetworkSignature;
            set { _measuredNetworkSignature = value; OnPropertyChanged(); }
        }

        private DateTime? _measuredSpeedTimestampUtc;
        public DateTime? MeasuredSpeedTimestampUtc
        {
            get => _measuredSpeedTimestampUtc;
            set { _measuredSpeedTimestampUtc = value; OnPropertyChanged(); }
        }

        private bool _enableZeroLatencyDns = true;
        public bool EnableZeroLatencyDns
        {
            get => _enableZeroLatencyDns;
            set { _enableZeroLatencyDns = value; OnPropertyChanged(); }
        }

        private bool _enableAutoSteer = true;
        public bool EnableAutoSteer
        {
            get => _enableAutoSteer;
            set { _enableAutoSteer = value; OnPropertyChanged(); }
        }

        private bool _isBandSteeringPolicyEnforced = true;
        public bool IsBandSteeringPolicyEnforced
        {
            get => _isBandSteeringPolicyEnforced;
            set { _isBandSteeringPolicyEnforced = value; OnPropertyChanged(); }
        }

        private int _bandSteeringSnrThreshold = 60;
        public int BandSteeringSnrThreshold
        {
            get => _bandSteeringSnrThreshold;
            set { _bandSteeringSnrThreshold = Math.Clamp(value, 30, 90); OnPropertyChanged(); }
        }

        private System.Collections.Generic.Dictionary<string, DateTime> _pausedClients = new(StringComparer.OrdinalIgnoreCase);
        public System.Collections.Generic.Dictionary<string, DateTime> PausedClients
        {
            get => _pausedClients;
            set { _pausedClients = value ?? new(StringComparer.OrdinalIgnoreCase); OnPropertyChanged(); }
        }

        private System.Collections.Generic.List<BlockedClientInfo> _blockedClients = new();
        public System.Collections.Generic.List<BlockedClientInfo> BlockedClients
        {
            get => _blockedClients;
            set { _blockedClients = value ?? new(); OnPropertyChanged(); }
        }

        // ==================== CLIENT PRIORITIES (1-7, 1=Highest, 7=Lowest, 5=Default) ====================
        private System.Collections.Generic.Dictionary<string, int> _clientPriorities = new(StringComparer.OrdinalIgnoreCase);
        public System.Collections.Generic.Dictionary<string, int> ClientPriorities
        {
            get => _clientPriorities;
            set
            {
                _clientPriorities = value != null
                    ? new System.Collections.Generic.Dictionary<string, int>(value, StringComparer.OrdinalIgnoreCase)
                    : new System.Collections.Generic.Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                OnPropertyChanged();
            }
        }

        // ==================== CLIENT QOS LIMITS (THROTTLING) ====================
        private System.Collections.Generic.Dictionary<string, string> _clientQosLimits = new(StringComparer.OrdinalIgnoreCase);
        public System.Collections.Generic.Dictionary<string, string> ClientQosLimits
        {
            get => _clientQosLimits;
            set
            {
                _clientQosLimits = value != null
                    ? new System.Collections.Generic.Dictionary<string, string>(value, StringComparer.OrdinalIgnoreCase)
                    : new System.Collections.Generic.Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                OnPropertyChanged();
            }
        }

        // ==================== STABILIZER LOG LIMITS ====================
        private int _keepAliveLogLimit = 100;
        public int KeepAliveLogLimit
        {
            get => _keepAliveLogLimit;
            set { _keepAliveLogLimit = value; OnPropertyChanged(); }
        }

        private int _reconnectLogLimit = 100;
        public int ReconnectLogLimit
        {
            get => _reconnectLogLimit;
            set { _reconnectLogLimit = value; OnPropertyChanged(); }
        }

        // ==================== GUEST STATION ISOLATION ====================
        private bool _isHotspotGuestIsolationEnabled = false;
        public bool IsHotspotGuestIsolationEnabled
        {
            get => _isHotspotGuestIsolationEnabled;
            set { _isHotspotGuestIsolationEnabled = value; OnPropertyChanged(); }
        }

        // ==================== MINI WINDOW & TRAY PREFERENCES ====================
        private bool _isTopmostMiniWindow = false;
        public bool IsTopmostMiniWindow
        {
            get => _isTopmostMiniWindow;
            set { _isTopmostMiniWindow = value; OnPropertyChanged(); }
        }

        private bool _minimizeToTrayOnClose = true;
        public bool MinimizeToTrayOnClose
        {
            get => _minimizeToTrayOnClose;
            set { _minimizeToTrayOnClose = value; OnPropertyChanged(); }
        }

        // ==================== GIT APPLICATION UPDATES ====================
        private bool _autoCheckForUpdates = true;
        public bool AutoCheckForUpdates
        {
            get => _autoCheckForUpdates;
            set { _autoCheckForUpdates = value; OnPropertyChanged(); }
        }

        private string _updateInstallMode = "Manual (Notify & Click to Update)";
        public string UpdateInstallMode
        {
            get => _updateInstallMode;
            set
            {
                _updateInstallMode = string.IsNullOrWhiteSpace(value)
                    ? "Manual (Notify & Click to Update)"
                    : value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsAutoInstallUpdates));
            }
        }

        [JsonIgnore]
        public bool IsAutoInstallUpdates =>
            _updateInstallMode.StartsWith("Automatic", StringComparison.OrdinalIgnoreCase);

        private DateTime? _lastUpdateCheckUtc;
        public DateTime? LastUpdateCheckUtc
        {
            get => _lastUpdateCheckUtc;
            set { _lastUpdateCheckUtc = value; OnPropertyChanged(); }
        }

        /// <summary>
        /// Creates a shallow editing copy for the Network & Connection Settings modal
        /// so Cancel can discard unsaved edits without touching active settings.
        /// </summary>
        public AppSettingsModel CloneModalSettings()
        {
            var copy = new AppSettingsModel();
            copy.CopyModalSettingsFrom(this);
            return copy;
        }

        public void CopyModalSettingsFrom(AppSettingsModel src)
        {
            if (src == null) return;
            IsSecureDnsEnabled = src.IsSecureDnsEnabled;
            SelectedDnsProvider = src.SelectedDnsProvider;
            CustomDohUrl = src.CustomDohUrl;
            DnsStatusMessage = src.DnsStatusMessage;

            UseHttpHeadCaptivePortal = src.UseHttpHeadCaptivePortal;
            SelectedCaptivePortalPreset = src.SelectedCaptivePortalPreset;
            CaptivePortalUrl = src.CaptivePortalUrl;
            AutoDetectCaptivePortalRedirect = src.AutoDetectCaptivePortalRedirect;
            CaptivePortalStatusMessage = src.CaptivePortalStatusMessage;

            IsProxyEnabled = src.IsProxyEnabled;
            ProxyType = src.ProxyType;
            ProxyHost = src.ProxyHost;
            ProxyPort = src.ProxyPort;
            ProxyBypassLocal = src.ProxyBypassLocal;
            ProxyUsername = src.ProxyUsername;
            ProxyPassword = src.ProxyPassword;
            ProxyStatusMessage = src.ProxyStatusMessage;

            ProbeTimeoutMs = src.ProbeTimeoutMs;
            VpnReconnectBufferSeconds = src.VpnReconnectBufferSeconds;
            DnsFallbackEnabled = src.DnsFallbackEnabled;

            StartWithWindows = src.StartWithWindows;
            StartMinimized = src.StartMinimized;
            AutoStartHotspotOnLaunch = src.AutoStartHotspotOnLaunch;
            AutoStartStabilizerOnLaunch = src.AutoStartStabilizerOnLaunch;
            MinimizeToTrayOnClose = src.MinimizeToTrayOnClose;
            StartupStatusMessage = src.StartupStatusMessage;

            AutoCheckForUpdates = src.AutoCheckForUpdates;
            UpdateInstallMode = src.UpdateInstallMode;
        }

        public void ResetModalSettingsToDefaults()
        {
            CopyModalSettingsFrom(new AppSettingsModel());
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        protected void OnPropertyChanged([CallerMemberName] string? prop = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));
    }
}
