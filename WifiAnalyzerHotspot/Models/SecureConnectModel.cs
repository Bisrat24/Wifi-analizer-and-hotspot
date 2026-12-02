using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace WifiAnalyzerHotspot.Models
{
    public class SecureConnectModel : INotifyPropertyChanged
    {
        private bool _isMasterEnabled = false;
        private bool _isFullPowerActive = false;
        private bool _isScanning = false;
        private bool _isConnecting = false;
        private string _statusMessage = "Secure Connect is Idle (OFF)";
        private string _connectionState = "Disconnected";
        private string _connectedSsid = "Disconnected";
        private string _connectedBssid = "";
        private int _connectedSignal = 0;
        private string _connectedSecurity = "";
        private string _connectedIp = "";
        private string _connectedLinkSpeed = "";
        private string _adapterName = "";
        private bool _isPasswordPromptOpen = false;
        private string _passwordPromptSsid = "";
        private string _passwordPromptSecurity = "";
        private string _passwordPromptAuth = "WPA2-Personal";
        private string _passwordPromptEncryption = "AES";
        private string _passwordPromptInput = "";
        private string _searchFilter = "";
        private bool _isTopmost = false;
        private string _selectedAdapter = "";
        private string _radioStateLabel = "Disconnected";
        private bool _isRadioOff = false;
        private bool _isHardwareRadioOff = false;
        private string _phyLinkRateText = "";
        private bool _preferHighBand = true;
        private bool _isPasswordPromptEditingExisting = false;
        private bool _passwordPromptIsHidden = false;
        private bool _isHiddenJoinOpen = false;
        private string _hiddenSsidInput = "";
        private string _hiddenAuthSelected = "WPA2-Personal";
        private string _hiddenEncSelected = "AES";
        private string _hiddenPasswordInput = "";
        private bool _hiddenIsNonBroadcast = true;
        private bool _isCaptivePortalDetected = false;
        private string _captivePortalRedirectUrl = "";
        private string _hotspotActiveNotice = "";

        public bool IsMasterEnabled
        {
            get => _isMasterEnabled;
            set
            {
                _isMasterEnabled = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(MasterToggleText));
                OnPropertyChanged(nameof(MasterToggleStatusColor));
                OnPropertyChanged(nameof(MasterButtonBackground));
                OnPropertyChanged(nameof(MasterButtonActionText));
            }
        }

        public string MasterToggleText => _isMasterEnabled ? "SECURE CONNECT: ON" : "SECURE CONNECT: OFF";
        public string MasterToggleStatusColor => _isMasterEnabled ? "#00E676" : "#7C88A8";
        public string MasterButtonBackground => _isMasterEnabled ? "#0D2E1F" : "#1A2030";
        public string MasterButtonActionText => _isMasterEnabled ? "Turn OFF" : "Turn ON";

        public bool IsFullPowerActive
        {
            get => _isFullPowerActive;
            set { _isFullPowerActive = value; OnPropertyChanged(); }
        }

        public bool IsScanning
        {
            get => _isScanning;
            set { _isScanning = value; OnPropertyChanged(); }
        }

        public bool IsConnecting
        {
            get => _isConnecting;
            set { _isConnecting = value; OnPropertyChanged(); }
        }

        public string StatusMessage
        {
            get => _statusMessage;
            set { _statusMessage = value; OnPropertyChanged(); }
        }

        public string ConnectionState
        {
            get => _connectionState;
            set
            {
                _connectionState = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsConnected));
            }
        }

        public bool IsConnected =>
            _connectionState.Equals("connected", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(_connectedSsid) &&
            !_connectedSsid.StartsWith("Disconnected", StringComparison.OrdinalIgnoreCase);

        public string ConnectedSsid
        {
            get => _connectedSsid;
            set
            {
                _connectedSsid = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsConnected));
            }
        }

        public string ConnectedBssid
        {
            get => _connectedBssid;
            set { _connectedBssid = value; OnPropertyChanged(); }
        }

        public int ConnectedSignal
        {
            get => _connectedSignal;
            set { _connectedSignal = value; OnPropertyChanged(); }
        }

        public string ConnectedSecurity
        {
            get => _connectedSecurity;
            set { _connectedSecurity = value; OnPropertyChanged(); }
        }

        public string ConnectedIp
        {
            get => _connectedIp;
            set { _connectedIp = value; OnPropertyChanged(); }
        }

        public string ConnectedLinkSpeed
        {
            get => _connectedLinkSpeed;
            set { _connectedLinkSpeed = value; OnPropertyChanged(); }
        }

        public string AdapterName
        {
            get => _adapterName;
            set { _adapterName = value; OnPropertyChanged(); }
        }

        public bool IsPasswordPromptOpen
        {
            get => _isPasswordPromptOpen;
            set { _isPasswordPromptOpen = value; OnPropertyChanged(); }
        }

        public string PasswordPromptSsid
        {
            get => _passwordPromptSsid;
            set { _passwordPromptSsid = value; OnPropertyChanged(); }
        }

        public string PasswordPromptSecurity
        {
            get => _passwordPromptSecurity;
            set { _passwordPromptSecurity = value; OnPropertyChanged(); }
        }

        public string PasswordPromptAuth
        {
            get => _passwordPromptAuth;
            set { _passwordPromptAuth = value; OnPropertyChanged(); }
        }

        public string PasswordPromptEncryption
        {
            get => _passwordPromptEncryption;
            set { _passwordPromptEncryption = value; OnPropertyChanged(); }
        }

        public string PasswordPromptInput
        {
            get => _passwordPromptInput;
            set { _passwordPromptInput = value; OnPropertyChanged(); }
        }

        public string SearchFilter
        {
            get => _searchFilter;
            set { _searchFilter = value; OnPropertyChanged(); }
        }

        public bool IsTopmost
        {
            get => _isTopmost;
            set
            {
                _isTopmost = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(PinButtonText));
            }
        }

        public string PinButtonText => _isTopmost ? "Unpin" : "Pin";

        private bool _isAutoRefreshEnabled = true;
        public bool IsAutoRefreshEnabled
        {
            get => _isAutoRefreshEnabled;
            set
            {
                _isAutoRefreshEnabled = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(AutoRefreshToggleText));
            }
        }

        public string AutoRefreshToggleText => _isAutoRefreshEnabled ? "Auto-Refresh ON (4s)" : "Auto-Refresh OFF";

        private string _autoRefreshStatusText = "Auto-checking active (every 4s)";
        public string AutoRefreshStatusText
        {
            get => _autoRefreshStatusText;
            set { _autoRefreshStatusText = value; OnPropertyChanged(); }
        }

        private string _lastRefreshedTimeText = "";
        public string LastRefreshedTimeText
        {
            get => _lastRefreshedTimeText;
            set { _lastRefreshedTimeText = value; OnPropertyChanged(); }
        }

        private bool _isSmartAutoRoamingEnabled = false;
        public bool IsSmartAutoRoamingEnabled
        {
            get => _isSmartAutoRoamingEnabled;
            set
            {
                _isSmartAutoRoamingEnabled = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(AutoRoamingToggleText));
            }
        }

        public string AutoRoamingToggleText => _isSmartAutoRoamingEnabled ? "Smart Roaming ON" : "Smart Roaming OFF";

        private int _roamingSignalThreshold = 35;
        public int RoamingSignalThreshold
        {
            get => _roamingSignalThreshold;
            set
            {
                _roamingSignalThreshold = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(RoamingThresholdText));
            }
        }

        public string RoamingThresholdText => $"{_roamingSignalThreshold}% Signal";

        public ObservableCollection<string> RoamingSignalThresholdOptions { get; } = new()
        {
            "25% Signal (Aggressive: Low Drop Tolerance)",
            "35% Signal (Balanced • Recommended)",
            "50% Signal (Eager: Switch Early)"
        };

        private string _roamingSignalThresholdChoice = "35% Signal (Balanced • Recommended)";
        public string RoamingSignalThresholdChoice
        {
            get => _roamingSignalThresholdChoice;
            set
            {
                _roamingSignalThresholdChoice = value;
                OnPropertyChanged();
                if (value != null)
                {
                    if (value.Contains("25%")) RoamingSignalThreshold = 25;
                    else if (value.Contains("50%")) RoamingSignalThreshold = 50;
                    else RoamingSignalThreshold = 35;
                }
            }
        }

        private int _roamingHysteresisDelta = 20;
        public int RoamingHysteresisDelta
        {
            get => _roamingHysteresisDelta;
            set
            {
                _roamingHysteresisDelta = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(RoamingDeltaText));
            }
        }

        public string RoamingDeltaText => $"+{_roamingHysteresisDelta}% Boost Required";

        public ObservableCollection<string> RoamingHysteresisDeltaOptions { get; } = new()
        {
            "+15% Signal Boost Required",
            "+20% Signal Boost Required (Recommended)",
            "+30% Signal Boost Required (Anti-Flap Conservative)"
        };

        private string _roamingHysteresisDeltaChoice = "+20% Signal Boost Required (Recommended)";
        public string RoamingHysteresisDeltaChoice
        {
            get => _roamingHysteresisDeltaChoice;
            set
            {
                _roamingHysteresisDeltaChoice = value;
                OnPropertyChanged();
                if (value != null)
                {
                    if (value.Contains("15%")) RoamingHysteresisDelta = 15;
                    else if (value.Contains("30%")) RoamingHysteresisDelta = 30;
                    else RoamingHysteresisDelta = 20;
                }
            }
        }

        public void SetRoamingThreshold(int threshold)
        {
            RoamingSignalThresholdChoice = threshold switch
            {
                <= 25 => RoamingSignalThresholdOptions[0],
                >= 50 => RoamingSignalThresholdOptions[2],
                _ => RoamingSignalThresholdOptions[1]
            };
        }

        public void SetRoamingHysteresisDelta(int delta)
        {
            RoamingHysteresisDeltaChoice = delta switch
            {
                <= 15 => RoamingHysteresisDeltaOptions[0],
                >= 30 => RoamingHysteresisDeltaOptions[2],
                _ => RoamingHysteresisDeltaOptions[1]
            };
        }

        private string _roamingStatusText = "Smart Roaming: Ready";
        public string RoamingStatusText
        {
            get => _roamingStatusText;
            set { _roamingStatusText = value; OnPropertyChanged(); }
        }

        public ObservableCollection<string> WifiAdapters { get; } = new();

        public string SelectedAdapter
        {
            get => _selectedAdapter;
            set { _selectedAdapter = value ?? ""; OnPropertyChanged(); }
        }

        public string RadioStateLabel
        {
            get => _radioStateLabel;
            set { _radioStateLabel = value ?? "Disconnected"; OnPropertyChanged(); }
        }

        public bool IsRadioOff
        {
            get => _isRadioOff;
            set { _isRadioOff = value; OnPropertyChanged(); }
        }

        public bool IsHardwareRadioOff
        {
            get => _isHardwareRadioOff;
            set { _isHardwareRadioOff = value; OnPropertyChanged(); }
        }

        public string PhyLinkRateText
        {
            get => _phyLinkRateText;
            set
            {
                _phyLinkRateText = value ?? "";
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasPhyLinkRate));
            }
        }

        public bool HasPhyLinkRate => !string.IsNullOrWhiteSpace(_phyLinkRateText);

        public bool PreferHighBand
        {
            get => _preferHighBand;
            set { _preferHighBand = value; OnPropertyChanged(); }
        }

        public bool IsPasswordPromptEditingExisting
        {
            get => _isPasswordPromptEditingExisting;
            set
            {
                _isPasswordPromptEditingExisting = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(PasswordPromptActionLabel));
            }
        }

        public bool PasswordPromptIsHidden
        {
            get => _passwordPromptIsHidden;
            set { _passwordPromptIsHidden = value; OnPropertyChanged(); }
        }

        public string PasswordPromptActionLabel =>
            _isPasswordPromptEditingExisting ? "Update Key & Connect" : "Connect & Save Profile";

        public bool IsHiddenJoinOpen
        {
            get => _isHiddenJoinOpen;
            set { _isHiddenJoinOpen = value; OnPropertyChanged(); }
        }

        public string HiddenSsidInput
        {
            get => _hiddenSsidInput;
            set { _hiddenSsidInput = value ?? ""; OnPropertyChanged(); }
        }

        public ObservableCollection<string> HiddenAuthOptions { get; } = new()
        {
            "WPA2-Personal",
            "WPA3-Personal (SAE)",
            "WPA-Personal",
            "Enhanced Open (OWE)",
            "Open"
        };

        public string HiddenAuthSelected
        {
            get => _hiddenAuthSelected;
            set
            {
                _hiddenAuthSelected = value ?? "WPA2-Personal";
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsHiddenPasswordRequired));
            }
        }

        public ObservableCollection<string> HiddenEncOptions { get; } = new()
        {
            "AES",
            "TKIP",
            "None"
        };

        public string HiddenEncSelected
        {
            get => _hiddenEncSelected;
            set { _hiddenEncSelected = value ?? "AES"; OnPropertyChanged(); }
        }

        public string HiddenPasswordInput
        {
            get => _hiddenPasswordInput;
            set { _hiddenPasswordInput = value ?? ""; OnPropertyChanged(); }
        }

        public bool HiddenIsNonBroadcast
        {
            get => _hiddenIsNonBroadcast;
            set { _hiddenIsNonBroadcast = value; OnPropertyChanged(); }
        }

        public bool IsHiddenPasswordRequired =>
            !_hiddenAuthSelected.Contains("Open", StringComparison.OrdinalIgnoreCase) &&
            !_hiddenAuthSelected.Contains("OWE", StringComparison.OrdinalIgnoreCase);

        public bool IsCaptivePortalDetected
        {
            get => _isCaptivePortalDetected;
            set { _isCaptivePortalDetected = value; OnPropertyChanged(); }
        }

        public string CaptivePortalRedirectUrl
        {
            get => _captivePortalRedirectUrl;
            set { _captivePortalRedirectUrl = value ?? ""; OnPropertyChanged(); }
        }

        public string HotspotActiveNotice
        {
            get => _hotspotActiveNotice;
            set
            {
                _hotspotActiveNotice = value ?? "";
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasHotspotActiveNotice));
            }
        }

        public bool HasHotspotActiveNotice => !string.IsNullOrWhiteSpace(_hotspotActiveNotice);

        public ObservableCollection<WifiNetwork> AvailableNetworks { get; } = new();
        public ObservableCollection<SavedWifiProfile> SavedProfiles { get; } = new();

        public event PropertyChangedEventHandler? PropertyChanged;
        protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
