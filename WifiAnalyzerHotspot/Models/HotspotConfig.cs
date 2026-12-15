using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Windows.Media;

namespace WifiAnalyzerHotspot.Models
{
    public class HotspotClientInfo : INotifyPropertyChanged
    {
        private string _hostName = "Client Device";
        private string _macAddress = string.Empty;
        private string _ipAddress = string.Empty;
        private string _status = "Connected";
        private string _connectionSpeed = "Detecting...";
        private string _linkSpeed = "-";
        private string _latency = "-";
        private string _trafficRate = "-";
        private bool _isGettingData = true;
        private string _dataStatusText = "Checking Data...";

        // Cumulative Data Usage per Device
        private long _totalBytesReceived = 0;
        private long _totalBytesSent = 0;
        private string _totalDataFormatted = "0.0 MB";
        private string _dataBreakdown = "↓ 0.0 MB • ↑ 0.0 MB";

        // Bandwidth Throttling / QoS
        private string _qosLimit = "Unlimited";
        private bool _isQosThrottled = false;

        public int MissedRefreshCount { get; set; } = 0;

        // One-Click Timed Pause
        private bool _isPaused = false;
        private string _pauseStatusText = string.Empty;
        private DateTime? _pauseExpiresAt;

        public bool IsPaused
        {
            get => _isPaused;
            set
            {
                if (_isPaused != value)
                {
                    _isPaused = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(PauseBadgeVisibility));
                }
            }
        }

        public string PauseStatusText
        {
            get => _pauseStatusText;
            set { _pauseStatusText = value; OnPropertyChanged(); }
        }

        public DateTime? PauseExpiresAt
        {
            get => _pauseExpiresAt;
            set { _pauseExpiresAt = value; OnPropertyChanged(); }
        }

        public bool PauseBadgeVisibility => _isPaused;

        // Client Priority: 1 (Highest) to 7 (Least), default = 5
        private int _priority = 5;
        public Action<HotspotClientInfo>? OnPriorityChanged { get; set; }

        public int Priority
        {
            get => _priority;
            set
            {
                int clamped = Math.Clamp(value, 1, 7);
                if (_priority != clamped)
                {
                    _priority = clamped;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(PriorityLabel));
                    OnPropertyChanged(nameof(PriorityDescription));
                    OnPropertyChanged(nameof(IsHighPriority));
                    OnPriorityChanged?.Invoke(this);
                }
            }
        }

        public bool IsHighPriority => _priority <= 3;

        public string PriorityLabel => _priority switch
        {
            1 => "1 - Highest",
            2 => "2 - High",
            3 => "3 - Elevated",
            4 => "4 - Normal",
            5 => "5 - Default",
            6 => "6 - Low",
            7 => "7 - Lowest",
            _ => $"{_priority}"
        };

        public string PriorityDescription => _priority switch
        {
            1 => "Priority 1 (Highest): Max throughput, 802.1p Network Control, 0% latency queue",
            2 => "Priority 2 (High): Voice & interactive audio prioritized",
            3 => "Priority 3 (Elevated): Low-latency streaming & video prioritized",
            4 => "Priority 4 (Normal): Standard accelerated traffic",
            5 => "Priority 5 (Default): Standard Best Effort general networking",
            6 => "Priority 6 (Low): Deprioritized background traffic",
            7 => "Priority 7 (Lowest): Scavenger class, lowest network queue share",
            _ => $"Priority {_priority}"
        };

        public long TotalBytesReceived
        {
            get => _totalBytesReceived;
            set { _totalBytesReceived = value; OnPropertyChanged(); }
        }

        public long TotalBytesSent
        {
            get => _totalBytesSent;
            set { _totalBytesSent = value; OnPropertyChanged(); }
        }

        public string TotalDataFormatted
        {
            get => _totalDataFormatted;
            set { _totalDataFormatted = value; OnPropertyChanged(); }
        }

        public string DataBreakdown
        {
            get => _dataBreakdown;
            set { _dataBreakdown = value; OnPropertyChanged(); }
        }

        public Action<HotspotClientInfo>? OnQosChanged { get; set; }

        public string QosLimit
        {
            get => _qosLimit;
            set
            {
                if (_qosLimit != value)
                {
                    _qosLimit = value;
                    _isQosThrottled = !string.IsNullOrEmpty(value) && !value.Equals("Unlimited", StringComparison.OrdinalIgnoreCase);
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(IsQosThrottled));
                    OnQosChanged?.Invoke(this);
                }
            }
        }

        public bool IsQosThrottled
        {
            get => _isQosThrottled;
            set { _isQosThrottled = value; OnPropertyChanged(); }
        }

        public string HostName
        {
            get => _hostName;
            set { _hostName = value; OnPropertyChanged(); }
        }

        public string MacAddress
        {
            get => _macAddress;
            set { _macAddress = value; OnPropertyChanged(); }
        }

        public string IpAddress
        {
            get => _ipAddress;
            set { _ipAddress = value; OnPropertyChanged(); }
        }

        public string Status
        {
            get => _status;
            set { _status = value; OnPropertyChanged(); }
        }

        public bool IsGettingData
        {
            get => _isGettingData;
            set { _isGettingData = value; OnPropertyChanged(); }
        }

        public string DataStatusText
        {
            get => _dataStatusText;
            set { _dataStatusText = value; OnPropertyChanged(); }
        }

        public string ConnectionSpeed
        {
            get => _connectionSpeed;
            set { _connectionSpeed = value; OnPropertyChanged(); }
        }

        public string LinkSpeed
        {
            get => _linkSpeed;
            set { _linkSpeed = value; OnPropertyChanged(); }
        }

        public string Latency
        {
            get => _latency;
            set { _latency = value; OnPropertyChanged(); }
        }

        public string TrafficRate
        {
            get => _trafficRate;
            set { _trafficRate = value; OnPropertyChanged(); }
        }

        // ── Client SNR & Band-Steering ──
        private int _snrEstimate = 65;
        public int SnrEstimate
        {
            get => _snrEstimate;
            set
            {
                _snrEstimate = Math.Clamp(value, 0, 100);
                OnPropertyChanged();
                OnPropertyChanged(nameof(SnrDisplayText));
                UpdateSteeringStatus();
            }
        }

        public string SnrDisplayText => $"{_snrEstimate}% SNR";

        private string _steeringStatus = "Guided: 5 GHz / 6 GHz (Optimal)";
        public string SteeringStatus
        {
            get => _steeringStatus;
            set { _steeringStatus = value; OnPropertyChanged(); }
        }

        private string _steeringBadgeColor = "#00E676";
        public string SteeringBadgeColor
        {
            get => _steeringBadgeColor;
            set
            {
                _steeringBadgeColor = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(SteeringBadgeBrush));
            }
        }

        public Brush SteeringBadgeBrush
        {
            get
            {
                try
                {
                    var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(_steeringBadgeColor));
                    b.Freeze();
                    return b;
                }
                catch
                {
                    return Brushes.LimeGreen;
                }
            }
        }

        public void UpdateSteeringStatus(int threshold = 60)
        {
            if (_snrEstimate >= threshold)
            {
                SteeringStatus = "Guided: 5 GHz / 6 GHz (Optimal)";
                SteeringBadgeColor = "#00E676";
            }
            else if (_snrEstimate >= 45)
            {
                SteeringStatus = "Dual-Band Steered (Balanced)";
                SteeringBadgeColor = "#00E5FF";
            }
            else
            {
                SteeringStatus = "Fallback: 2.4 GHz (Range Safe)";
                SteeringBadgeColor = "#FFB300";
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }

    public enum HotspotState
    {
        Off,
        On,
        InTransition,
        Unknown
    }

    public class HotspotModel : INotifyPropertyChanged
    {
        private string _ssid = "MyHotspot";
        private string _passphrase = string.Empty;
        private string _band = "2.4 GHz";
        private string _preferredChannel = "Auto (Recommended)";
        private string _activeChannel = "Auto";
        private string _activeBand = "2.4 GHz";
        private string _channelDescription = "Broadcasting channel synchronizes with active Wi-Fi";
        private HotspotState _state = HotspotState.Off;
        private int _clientCount = 0;
        private string _statusMessage = "Hotspot is stopped";
        private bool _isBusy;
        private bool _keepHotspotAlive = true;
        private string _uptimeText = "Stopped";
        private bool _isResetCountdownActive;
        private int _resetCountdownSeconds = 15;
        private string _resetCountdownMessage = string.Empty;
        private bool _isHealthCheckEnabled = true;
        private string _dhcpPoolInfo = "192.168.137.1 (ICS Subnet 255.255.255.0)";
        private int _activeDataClientCount = 0;
        private string _dataHealthStatus = "Ready";
        private bool _isHighestPriorityMode = true;
        private string _priorityStatusText = "⚡ Highest PC Priority: REALTIME";
        private string _priorityDetails = "RealTime CPU Priority • Max Radio Power • No Sleep Throttling • Zero Network Throttling";
        public DateTime? StartedAt { get; set; }

        private string _watchdogIntervalChoice = "5 seconds (Recommended)";
        private int _watchdogIntervalSeconds = 5;

        public List<string> WatchdogIntervalOptions { get; } = new()
        {
            "2 seconds (Ultra-Fast)",
            "3 seconds (Aggressive)",
            "5 seconds (Recommended)",
            "10 seconds (Standard)",
            "15 seconds (Relaxed)",
            "30 seconds (High Tolerance)"
        };

        public string WatchdogIntervalChoice
        {
            get => _watchdogIntervalChoice;
            set
            {
                _watchdogIntervalChoice = value;
                OnPropertyChanged();
                var match = System.Text.RegularExpressions.Regex.Match(value ?? "", @"^(\d+)\s*sec");
                if (match.Success && int.TryParse(match.Groups[1].Value, out int sec))
                {
                    _watchdogIntervalSeconds = sec;
                }
                else
                {
                    _watchdogIntervalSeconds = 5;
                }
                OnPropertyChanged(nameof(WatchdogIntervalSeconds));
            }
        }

        public int WatchdogIntervalSeconds
        {
            get => _watchdogIntervalSeconds;
            set
            {
                _watchdogIntervalSeconds = Math.Max(1, value);
                var match = WatchdogIntervalOptions.Find(o => o.StartsWith($"{_watchdogIntervalSeconds} sec", StringComparison.OrdinalIgnoreCase));
                if (match != null) _watchdogIntervalChoice = match;
                OnPropertyChanged();
                OnPropertyChanged(nameof(WatchdogIntervalChoice));
            }
        }

        public bool IsHighestPriorityMode
        {
            get => _isHighestPriorityMode;
            set { _isHighestPriorityMode = value; OnPropertyChanged(); }
        }

        public string PriorityStatusText
        {
            get => _priorityStatusText;
            set { _priorityStatusText = value; OnPropertyChanged(); }
        }

        public string PriorityDetails
        {
            get => _priorityDetails;
            set { _priorityDetails = value; OnPropertyChanged(); }
        }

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

        private bool _isGuestIsolationEnabled = false;
        public bool IsGuestIsolationEnabled
        {
            get => _isGuestIsolationEnabled;
            set { _isGuestIsolationEnabled = value; OnPropertyChanged(); }
        }

        public string UptimeText
        {
            get => _uptimeText;
            set { _uptimeText = value; OnPropertyChanged(); }
        }

        public bool IsResetCountdownActive
        {
            get => _isResetCountdownActive;
            set { _isResetCountdownActive = value; OnPropertyChanged(); }
        }

        public int ResetCountdownSeconds
        {
            get => _resetCountdownSeconds;
            set { _resetCountdownSeconds = value; OnPropertyChanged(); }
        }

        public string ResetCountdownMessage
        {
            get => _resetCountdownMessage;
            set { _resetCountdownMessage = value; OnPropertyChanged(); }
        }

        public bool IsHealthCheckEnabled
        {
            get => _isHealthCheckEnabled;
            set { _isHealthCheckEnabled = value; OnPropertyChanged(); }
        }

        public string DhcpPoolInfo
        {
            get => _dhcpPoolInfo;
            set { _dhcpPoolInfo = value; OnPropertyChanged(); }
        }

        public int ActiveDataClientCount
        {
            get => _activeDataClientCount;
            set { _activeDataClientCount = value; OnPropertyChanged(); }
        }

        public string DataHealthStatus
        {
            get => _dataHealthStatus;
            set { _dataHealthStatus = value; OnPropertyChanged(); }
        }

        public string Ssid
        {
            get => _ssid;
            set { _ssid = value; OnPropertyChanged(); }
        }

        public string Passphrase
        {
            get => _passphrase;
            set { _passphrase = value; OnPropertyChanged(); }
        }

        public string Band
        {
            get => _band;
            set { _band = value; OnPropertyChanged(); }
        }

        public string PreferredChannel
        {
            get => _preferredChannel;
            set { _preferredChannel = value; OnPropertyChanged(); }
        }

        public string ActiveChannel
        {
            get => _activeChannel;
            set { _activeChannel = value; OnPropertyChanged(); }
        }

        public string ActiveBand
        {
            get => _activeBand;
            set { _activeBand = value; OnPropertyChanged(); }
        }

        public string ChannelDescription
        {
            get => _channelDescription;
            set { _channelDescription = value; OnPropertyChanged(); }
        }

        public HotspotState State
        {
            get => _state;
            set
            {
                _state = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsRunning));
                OnPropertyChanged(nameof(StateText));
                OnPropertyChanged(nameof(PowerButtonText));
            }
        }

        public bool IsRunning => _state == HotspotState.On;

        public string StateText => _state switch
        {
            HotspotState.On => "Active",
            HotspotState.Off => "Stopped",
            HotspotState.InTransition => "Switching...",
            _ => "Unknown"
        };

        public string PowerButtonText => _state switch
        {
            HotspotState.On => "TURN OFF",
            HotspotState.InTransition => "WAIT...",
            _ => "TURN ON"
        };

        public int ClientCount
        {
            get => _clientCount;
            set { _clientCount = value; OnPropertyChanged(); }
        }

        public string StatusMessage
        {
            get => _statusMessage;
            set { _statusMessage = value; OnPropertyChanged(); }
        }

        public bool IsBusy
        {
            get => _isBusy;
            set { _isBusy = value; OnPropertyChanged(); }
        }

        // ── Gaming Low-Latency Tuning ──
        private bool _isGamingTuningEnabled = false;
        public bool IsGamingTuningEnabled
        {
            get => _isGamingTuningEnabled;
            set { _isGamingTuningEnabled = value; OnPropertyChanged(); }
        }

        // ── Hotspot Capacity & QoS Master Switch ──
        private bool _isHotspotQosEnabled = true;
        public bool IsHotspotQosEnabled
        {
            get => _isHotspotQosEnabled;
            set { _isHotspotQosEnabled = value; OnPropertyChanged(); }
        }

        private int _maxHotspotClients = 8;
        public int MaxHotspotClients
        {
            get => _maxHotspotClients;
            set { _maxHotspotClients = value; OnPropertyChanged(); }
        }

        // ── Anti-Bufferbloat Protection ──
        private bool _isAntiBufferbloatEnabled = false;
        public bool IsAntiBufferbloatEnabled
        {
            get => _isAntiBufferbloatEnabled;
            set { _isAntiBufferbloatEnabled = value; OnPropertyChanged(); }
        }

        private string _bufferbloatTarget = "Hotspot Only";
        public string BufferbloatTarget
        {
            get => _bufferbloatTarget;
            set { _bufferbloatTarget = value; OnPropertyChanged(); }
        }

        public List<string> BufferbloatTargetOptions { get; } = new()
        {
            "Hotspot Only",
            "Entire PC Uplink (All Adapters)"
        };

        private string _bufferbloatLineSpeed = "Auto (Sync from Speed Test)";
        public string BufferbloatLineSpeed
        {
            get => _bufferbloatLineSpeed;
            set
            {
                _bufferbloatLineSpeed = value;
                OnPropertyChanged();
                try { GetBufferbloatThrottleBits(); } catch { }
            }
        }

        public List<string> BufferbloatSpeedOptions { get; } = new()
        {
            "Auto (Sync from Speed Test)",
            "25 Mbps",
            "50 Mbps",
            "100 Mbps",
            "250 Mbps",
            "500 Mbps",
            "1000 Mbps (1 Gbps)"
        };

        private string _bufferbloatHeadroomText = "10% Reserved for Ping";
        public string BufferbloatHeadroomText
        {
            get => _bufferbloatHeadroomText;
            set { _bufferbloatHeadroomText = value; OnPropertyChanged(); }
        }

        public (long downBits, long upBits) GetBufferbloatThrottleBits(double? measuredDownMbps = null, double? measuredUpMbps = null, bool networkChanged = false)
        {
            string choice = BufferbloatLineSpeed?.Trim() ?? "";

            if (choice.StartsWith("Auto", StringComparison.OrdinalIgnoreCase))
            {
                if (measuredDownMbps.HasValue && measuredDownMbps.Value > 1.0)
                {
                    long downBps = (long)(measuredDownMbps.Value * 1_000_000);
                    long downThrottle = (long)(downBps * 0.90);

                    bool isMeasuredUp = measuredUpMbps.HasValue && measuredUpMbps.Value > 0.5;
                    if (isMeasuredUp)
                    {
                        long upBps = (long)(measuredUpMbps!.Value * 1_000_000);
                        long upThrottle = (long)(upBps * 0.90);
                        BufferbloatHeadroomText = $"Auto: {measuredDownMbps.Value:F1}M↓ / {measuredUpMbps.Value:F1}M↑ (Cap 90%, measured)";
                        return (downThrottle, upThrottle);
                    }
                    else
                    {
                        // Upload unmeasured: clamp download only (leaving upload unthrottled) to avoid strangling symmetric links
                        BufferbloatHeadroomText = $"Auto: {measuredDownMbps.Value:F1}M↓ (Cap 90%) / Upload unthrottled";
                        return (downThrottle, 0);
                    }
                }
                else
                {
                    BufferbloatHeadroomText = networkChanged
                        ? "Auto: Network changed (Run Speed Test to clamp)"
                        : "Auto: Awaiting speed test (Transit unthrottled)";
                    return (0, 0); // Do not apply arbitrary throttle before measuring
                }
            }

            // Normalize thousands separators: e.g. "1,000" -> "1000", "1,000/20" -> "1000/20"
            // Only strip a comma when it is a thousands separator (exactly three digits follow).
            // "100,20" is a dual-speed entry and must keep its comma as the separator.
            string normalized = Regex.Replace(choice, @"(?<=\d),(?=\d{3}(?:\D|$))", "");

            // 1. Check for explicit down/up tagged entries:
            // e.g. "down 100 up 20", "down: 100, up: 20", "100 down, 20 up", "100 down and 20 up", "up 20 down 100"
            var downExplicit = Regex.Match(normalized, @"(?:down|d)\s*:?\s*(\d+(?:\.\d+)?)\s*(G|Gbps|Gb|M|Mbps|Mb)?|(\d+(?:\.\d+)?)\s*(G|Gbps|Gb|M|Mbps|Mb)?\s*(?:down|d)", RegexOptions.IgnoreCase);
            var upExplicit = Regex.Match(normalized, @"(?:up|u)\s*:?\s*(\d+(?:\.\d+)?)\s*(G|Gbps|Gb|M|Mbps|Mb)?|(\d+(?:\.\d+)?)\s*(G|Gbps|Gb|M|Mbps|Mb)?\s*(?:up|u)", RegexOptions.IgnoreCase);

            if (downExplicit.Success && upExplicit.Success)
            {
                string dNum = !string.IsNullOrEmpty(downExplicit.Groups[1].Value) ? downExplicit.Groups[1].Value : downExplicit.Groups[3].Value;
                string dUnit = !string.IsNullOrEmpty(downExplicit.Groups[2].Value) ? downExplicit.Groups[2].Value : downExplicit.Groups[4].Value;
                string uNum = !string.IsNullOrEmpty(upExplicit.Groups[1].Value) ? upExplicit.Groups[1].Value : upExplicit.Groups[3].Value;
                string uUnit = !string.IsNullOrEmpty(upExplicit.Groups[2].Value) ? upExplicit.Groups[2].Value : upExplicit.Groups[4].Value;

                if (double.TryParse(dNum, NumberStyles.Float, CultureInfo.InvariantCulture, out double dVal) &&
                    double.TryParse(uNum, NumberStyles.Float, CultureInfo.InvariantCulture, out double uVal) &&
                    dVal > 0 && uVal > 0)
                {
                    double dMult = dUnit.StartsWith("G", StringComparison.OrdinalIgnoreCase) ? 1_000_000_000.0 : 1_000_000.0;
                    double uMult = uUnit.StartsWith("G", StringComparison.OrdinalIgnoreCase) ? 1_000_000_000.0 : 1_000_000.0;
                    long downThrottle = (long)(dVal * dMult * 0.90);
                    long upThrottle = (long)(uVal * uMult * 0.90);
                    BufferbloatHeadroomText = $"{downThrottle / 1_000_000.0:0.##}M↓ / {upThrottle / 1_000_000.0:0.##}M↑ (10% Ping Headroom)";
                    return (downThrottle, upThrottle);
                }
            }

            // Single direction explicit download (e.g. "100 Mbps down", "down: 100M")
            if (downExplicit.Success && !upExplicit.Success && !Regex.IsMatch(normalized, @"(?:up|u)\b|[/;|]", RegexOptions.IgnoreCase))
            {
                string dNum = !string.IsNullOrEmpty(downExplicit.Groups[1].Value) ? downExplicit.Groups[1].Value : downExplicit.Groups[3].Value;
                string dUnit = !string.IsNullOrEmpty(downExplicit.Groups[2].Value) ? downExplicit.Groups[2].Value : downExplicit.Groups[4].Value;
                if (double.TryParse(dNum, NumberStyles.Float, CultureInfo.InvariantCulture, out double dVal) && dVal > 0)
                {
                    double dMult = dUnit.StartsWith("G", StringComparison.OrdinalIgnoreCase) ? 1_000_000_000.0 : 1_000_000.0;
                    long downThrottle = (long)(dVal * dMult * 0.90);
                    BufferbloatHeadroomText = $"{downThrottle / 1_000_000.0:0.##}M↓ (10% Ping Headroom) / Upload unthrottled";
                    return (downThrottle, 0);
                }
            }

            // Single direction explicit upload (e.g. "20 Mbps up", "up: 20M")
            if (upExplicit.Success && !downExplicit.Success && !Regex.IsMatch(normalized, @"(?:down|d)\b|[/;|]", RegexOptions.IgnoreCase))
            {
                string uNum = !string.IsNullOrEmpty(upExplicit.Groups[1].Value) ? upExplicit.Groups[1].Value : upExplicit.Groups[3].Value;
                string uUnit = !string.IsNullOrEmpty(upExplicit.Groups[2].Value) ? upExplicit.Groups[2].Value : upExplicit.Groups[4].Value;
                if (double.TryParse(uNum, NumberStyles.Float, CultureInfo.InvariantCulture, out double uVal) && uVal > 0)
                {
                    double uMult = uUnit.StartsWith("G", StringComparison.OrdinalIgnoreCase) ? 1_000_000_000.0 : 1_000_000.0;
                    long upThrottle = (long)(uVal * uMult * 0.90);
                    BufferbloatHeadroomText = $"{upThrottle / 1_000_000.0:0.##}M↑ (10% Ping Headroom) / Download unthrottled";
                    return (0, upThrottle);
                }
            }

            // 2. Positional dual-number format (separated by / , ; | or "and" or whitespace):
            // e.g. "100/20", "100 / 20 Mbps", "100 and 20", "100, 20"
            var dualPositional = Regex.Match(
                normalized,
                @"^\s*(\d+(?:\.\d+)?)\s*(G|Gbps|Gb|M|Mbps|Mb)?\s*(?:/|,|;|\||\band\b|\s)\s*(\d+(?:\.\d+)?)\s*(G|Gbps|Gb|M|Mbps|Mb)?(?:\s*Mbps)?\s*$",
                RegexOptions.IgnoreCase);
            if (dualPositional.Success &&
                double.TryParse(dualPositional.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double pDVal) &&
                double.TryParse(dualPositional.Groups[3].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double pUVal) &&
                pDVal > 0 && pUVal > 0)
            {
                double dMult = dualPositional.Groups[2].Value.StartsWith("G", StringComparison.OrdinalIgnoreCase) ? 1_000_000_000.0 : 1_000_000.0;
                double uMult = dualPositional.Groups[4].Value.StartsWith("G", StringComparison.OrdinalIgnoreCase) ? 1_000_000_000.0 : 1_000_000.0;
                long downThrottle = (long)(pDVal * dMult * 0.90);
                long upThrottle = (long)(pUVal * uMult * 0.90);
                BufferbloatHeadroomText = $"{downThrottle / 1_000_000.0:0.##}M↓ / {upThrottle / 1_000_000.0:0.##}M↑ (10% Ping Headroom)";
                return (downThrottle, upThrottle);
            }

            // If input contains dual indicators (/ , ; | down up and) but failed parsing above,
            // DO NOT fall through to single number match!
            if (Regex.IsMatch(normalized, @"[/,;|]|\b(?:down|up|and)\b", RegexOptions.IgnoreCase))
            {
                BufferbloatHeadroomText = "⚠️ Unrecognized format: enter dual speed (e.g. 100/20) or single speed (e.g. 100 Mbps) • Unthrottled";
                return (0, 0);
            }

            // 3. Single line speed entry (e.g. "75", "75 Mbps", "1000 Mbps (1 Gbps)", "1 Gbps", "120M")
            var singleMatch = Regex.Match(normalized, @"^\s*(\d+(?:\.\d+)?)\s*(G|Gbps|Gb|M|Mbps|Mb)?(?:\s*Mbps|\s*\(.*?\))?\s*$", RegexOptions.IgnoreCase);
            if (singleMatch.Success &&
                double.TryParse(singleMatch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsedVal) &&
                parsedVal > 0)
            {
                string unit = singleMatch.Groups[2].Value.ToUpperInvariant();
                double multiplier = unit.StartsWith("G") ? 1_000_000_000.0 : 1_000_000.0;
                long lineBps = (long)(parsedVal * multiplier);
                long fixedThrottle = (long)(lineBps * 0.90);
                BufferbloatHeadroomText = $"{fixedThrottle / 1_000_000.0:0.##} Mbps (10% Ping Headroom)";
                return (fixedThrottle, fixedThrottle);
            }

            // If completely unparseable or unrecognized text (e.g. "fiber", "unlimited", random text):
            BufferbloatHeadroomText = "⚠️ Unrecognized speed format (e.g. 50 Mbps or 100/20) • Unthrottled";
            return (0, 0);
        }

        // ── Zero-Latency DNS Caching ──
        private bool _isZeroLatencyDnsEnabled = true;
        public bool IsZeroLatencyDnsEnabled
        {
            get => _isZeroLatencyDnsEnabled;
            set { _isZeroLatencyDnsEnabled = value; OnPropertyChanged(); }
        }

        private string _dnsStatsText = "Inactive (Starts with Hotspot)";
        public string DnsStatsText
        {
            get => _dnsStatsText;
            set { _dnsStatsText = value; OnPropertyChanged(); }
        }

        // ── Smart Band Auto-Steering ──
        private bool _isAutoSteerEnabled = true;
        public bool IsAutoSteerEnabled
        {
            get => _isAutoSteerEnabled;
            set { _isAutoSteerEnabled = value; OnPropertyChanged(); }
        }

        private string _autoSteerRecommendation = "Analyzing spectrum for lowest latency...";
        public string AutoSteerRecommendation
        {
            get => _autoSteerRecommendation;
            set { _autoSteerRecommendation = value; OnPropertyChanged(); }
        }

        // ── Automated Band-Steering Policy Enforcement ──
        private bool _isBandSteeringPolicyEnforced = true;
        public bool IsBandSteeringPolicyEnforced
        {
            get => _isBandSteeringPolicyEnforced;
            set
            {
                _isBandSteeringPolicyEnforced = value;
                OnPropertyChanged();
                UpdateBandSteeringPolicyStatus();
            }
        }

        private int _bandSteeringSnrThreshold = 60;
        public int BandSteeringSnrThreshold
        {
            get => _bandSteeringSnrThreshold;
            set
            {
                _bandSteeringSnrThreshold = Math.Clamp(value, 30, 90);
                OnPropertyChanged();
                UpdateBandSteeringPolicyStatus();
            }
        }

        private string _bandSteeringPolicyStatus = "Active Policy: Actively guiding dual-band clients to 5 GHz / 6 GHz at ≥60% SNR";
        public string BandSteeringPolicyStatus
        {
            get => _bandSteeringPolicyStatus;
            set { _bandSteeringPolicyStatus = value; OnPropertyChanged(); }
        }

        public ObservableCollection<string> BandSteeringThresholdOptions { get; } = new()
        {
            "50% SNR (Aggressive 5G/6G Steering)",
            "60% SNR (Balanced - Recommended)",
            "70% SNR (Conservative 5G/6G Steering)"
        };

        private string _bandSteeringThresholdChoice = "60% SNR (Balanced - Recommended)";
        public string BandSteeringThresholdChoice
        {
            get => _bandSteeringThresholdChoice;
            set
            {
                _bandSteeringThresholdChoice = value;
                OnPropertyChanged();
                if (value.StartsWith("50")) BandSteeringSnrThreshold = 50;
                else if (value.StartsWith("70")) BandSteeringSnrThreshold = 70;
                else BandSteeringSnrThreshold = 60;
            }
        }

        public void UpdateBandSteeringPolicyStatus()
        {
            if (!_isBandSteeringPolicyEnforced)
            {
                BandSteeringPolicyStatus = "Policy Disabled • Broadcast channel remains static";
            }
            else
            {
                BandSteeringPolicyStatus = $"Active Policy: Actively guiding dual-band clients to 5 GHz / 6 GHz at ≥{_bandSteeringSnrThreshold}% SNR (fallback to 2.4 GHz when <45%)";
            }
        }

        // ── Force Maximum Wi-Fi Power in Windows (v1.7.9) ──
        private bool _isForceMaxWifiPowerEnabled = true;
        public bool IsForceMaxWifiPowerEnabled
        {
            get => _isForceMaxWifiPowerEnabled;
            set
            {
                _isForceMaxWifiPowerEnabled = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(MaxWifiPowerBadge));
                OnPropertyChanged(nameof(MaxWifiPowerStatusText));
            }
        }

        public string MaxWifiPowerBadge => _isForceMaxWifiPowerEnabled ? "⚡ MAX POWER (100% Tx)" : "STANDARD POWER";
        public string MaxWifiPowerStatusText => _isForceMaxWifiPowerEnabled
            ? "⚡ Maximum Performance: 100% Tx power, 802.11 PSP sleep disabled, USB selective suspend bypassed."
            : "Standard Windows power scheme: may throttle transmit power or enter sleep.";

        // ── Legacy Wi-Fi Hardware Accelerator & Desktop Antenna Booster (v1.7.9) ──
        private bool _isLegacyAdapterBoostEnabled = false;
        public bool IsLegacyAdapterBoostEnabled
        {
            get => _isLegacyAdapterBoostEnabled;
            set
            {
                _isLegacyAdapterBoostEnabled = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(LegacyBoostBadge));
                OnPropertyChanged(nameof(LegacyBoostStatusText));
            }
        }

        public string LegacyBoostBadge => _isLegacyAdapterBoostEnabled ? "🚀 TURBO BOOSTED" : "OFFLOAD ON-CHIP";
        public string LegacyBoostStatusText => _isLegacyAdapterBoostEnabled
            ? "🚀 Legacy Accelerator Active: LSO/RSC CPU-offloaded (no FIFO drops), MTU 1472, ShortGI 400ns enabled."
            : "Default Driver Offload: LSO/RSC handled on-chip (older USB dongles may experience FIFO drops).";

        // ── Desktop Chassis RF Shadowing Alert (v1.7.9) ──
        private bool _isChassisShadowingDetected = false;
        public bool IsChassisShadowingDetected
        {
            get => _isChassisShadowingDetected;
            set { _isChassisShadowingDetected = value; OnPropertyChanged(); }
        }

        private string _chassisShadowingAlertText = "⚠️ Desktop Antenna Shadowing: Metal PC chassis is attenuating signals. Elevate antenna or use a USB extension cable.";
        public string ChassisShadowingAlertText
        {
            get => _chassisShadowingAlertText;
            set { _chassisShadowingAlertText = value; OnPropertyChanged(); }
        }

        // ── Join / Leave Timeline ──
        private bool _showTimeline = false;
        public bool ShowTimeline
        {
            get => _showTimeline;
            set { _showTimeline = value; OnPropertyChanged(); OnPropertyChanged(nameof(ShowActiveClients)); }
        }

        public bool ShowActiveClients => !_showTimeline;

        public ObservableCollection<HotspotTimelineEvent> TimelineEvents { get; set; } = new();

        public ObservableCollection<HotspotClientInfo> Clients { get; set; } = new();
        public ObservableCollection<BlockedClientInfo> BlockedClients { get; set; } = new();
        public ObservableCollection<string> ResetLogs { get; set; } = new();

        public void AddResetLog(string message)
        {
            System.Windows.Application.Current?.Dispatcher?.InvokeAsync(() =>
            {
                ResetLogs.Insert(0, $"[{DateTime.Now:HH:mm:ss}] {message}");
                while (ResetLogs.Count > 100)
                {
                    ResetLogs.RemoveAt(ResetLogs.Count - 1);
                }
            });
        }

        public static string NormalizeMac(string? mac)
        {
            if (string.IsNullOrWhiteSpace(mac)) return string.Empty;
            return mac.Replace(":", "").Replace("-", "").Replace(".", "").Trim().ToUpperInvariant();
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }

    public class BlockedClientInfo : INotifyPropertyChanged
    {
        private string _hostName = "Blocked Device";
        private string _macAddress = string.Empty;
        private string _ipAddress = string.Empty;
        private string _blockedTime = string.Empty;
        private string _reason = "Blocked by Administrator";

        public string HostName
        {
            get => _hostName;
            set { _hostName = value; OnPropertyChanged(); }
        }

        public string MacAddress
        {
            get => _macAddress;
            set { _macAddress = value; OnPropertyChanged(); }
        }

        public string IpAddress
        {
            get => _ipAddress;
            set { _ipAddress = value; OnPropertyChanged(); }
        }

        public string BlockedTime
        {
            get => _blockedTime;
            set { _blockedTime = value; OnPropertyChanged(); }
        }

        public string Reason
        {
            get => _reason;
            set { _reason = value; OnPropertyChanged(); }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }

    public class ClientPriorityOption
    {
        public int Value { get; set; }
        public string DisplayText { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string BadgeColor { get; set; } = "#00E5FF";
        public override string ToString() => DisplayText;
    }
}
