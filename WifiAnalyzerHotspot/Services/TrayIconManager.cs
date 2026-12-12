using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace WifiAnalyzerHotspot.Services
{
    public class TrayIconManager : IDisposable
    {
        private const int WM_USER = 0x0400;
        public const int WM_TRAYICON = WM_USER + 101;

        private const int WM_LBUTTONDBLCLK = 0x0203;
        private const int WM_LBUTTONUP = 0x0202;
        private const int WM_RBUTTONUP = 0x0205;

        private const int NIM_ADD = 0x00000000;
        private const int NIM_MODIFY = 0x00000001;
        private const int NIM_DELETE = 0x00000002;

        private const int NIF_MESSAGE = 0x00000001;
        private const int NIF_ICON = 0x00000002;
        private const int NIF_TIP = 0x00000004;
        private const int NIF_INFO = 0x00000010;

        private const int NIIF_INFO = 0x00000001;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct NOTIFYICONDATA
        {
            public int cbSize;
            public IntPtr hWnd;
            public int uID;
            public int uFlags;
            public int uCallbackMessage;
            public IntPtr hIcon;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string szTip;
            public int dwState;
            public int dwStateMask;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
            public string szInfo;
            public int uTimeoutOrVersion;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
            public string szInfoTitle;
            public int dwInfoFlags;
            public Guid guidItem;
            public IntPtr hBalloonIcon;
        }

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Auto)]
        private static extern int RegisterWindowMessage(string lpString);

        [DllImport("shell32.dll", CharSet = CharSet.Auto)]
        private static extern bool Shell_NotifyIcon(int dwMessage, ref NOTIFYICONDATA lpData);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        [DllImport("shell32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr ExtractIcon(IntPtr hInst, string lpszExeFileName, int nIconIndex);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        private readonly Window _window;
        private IntPtr _hWnd;
        private HwndSource? _hwndSource;
        private IntPtr _hIcon = IntPtr.Zero;
        private bool _isCreated = false;
        private int _wmTaskbarCreated = 0;
        private System.Windows.Threading.DispatcherTimer? _healthCheckTimer;
        private ContextMenu? _trayMenu;
        private MenuItem? _hotspotItem;
        private string _currentTip = "Wi-Fi Analyzer & Hotspot Pro";

        public event Action? OnOpenRequested;
        public event Action? OnSecureConnectRequested;
        public event Action? OnNetworkInfoRequested;
        public event Action? OnToggleHotspotRequested;
        public event Action? OnCheckForUpdatesRequested;
        public event Action? OnExitRequested;

        public TrayIconManager(Window window)
        {
            _window = window;
        }

        public void Initialize()
        {
            var wih = new WindowInteropHelper(_window);
            _hWnd = wih.EnsureHandle();

            _hwndSource = HwndSource.FromHwnd(_hWnd);
            _hwndSource?.AddHook(WndProc);

            // Register TaskbarCreated message to handle Explorer.exe restarts
            try
            {
                _wmTaskbarCreated = RegisterWindowMessage("TaskbarCreated");
            }
            catch { }

            // Load app icon with robust fallbacks
            LoadIconHandle();

            CreateTrayIcon();
            BuildContextMenu();

            // Self-healing watchdog: runs every 45s to ensure the tray icon is still present
            _healthCheckTimer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(45)
            };
            _healthCheckTimer.Tick += (s, e) => EnsureTrayIconAlive();
            _healthCheckTimer.Start();
        }

        private void LoadIconHandle()
        {
            try
            {
                string exePath = Process.GetCurrentProcess().MainModule?.FileName ?? "";
                if (!string.IsNullOrEmpty(exePath) && File.Exists(exePath))
                {
                    _hIcon = ExtractIcon(IntPtr.Zero, exePath, 0);
                }
            }
            catch { }

            if (_hIcon == IntPtr.Zero)
            {
                try
                {
                    if (File.Exists("app.ico"))
                    {
                        _hIcon = ExtractIcon(IntPtr.Zero, Path.GetFullPath("app.ico"), 0);
                    }
                }
                catch { }
            }
        }

        private void EnsureTrayIconAlive()
        {
            if (!_isCreated || _hWnd == IntPtr.Zero) return;

            var nid = new NOTIFYICONDATA
            {
                cbSize = Marshal.SizeOf<NOTIFYICONDATA>(),
                hWnd = _hWnd,
                uID = 1,
                uFlags = NIF_TIP,
                szTip = _currentTip
            };

            // NIM_MODIFY returns false if the shell/taskbar lost the icon
            if (!Shell_NotifyIcon(NIM_MODIFY, ref nid))
            {
                CreateTrayIcon();
            }
        }

        private void CreateTrayIcon()
        {
            if (_hIcon == IntPtr.Zero)
            {
                LoadIconHandle();
            }

            var nid = new NOTIFYICONDATA
            {
                cbSize = Marshal.SizeOf<NOTIFYICONDATA>(),
                hWnd = _hWnd,
                uID = 1,
                uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
                uCallbackMessage = WM_TRAYICON,
                hIcon = _hIcon,
                szTip = _currentTip
            };

            _isCreated = Shell_NotifyIcon(NIM_ADD, ref nid);
            if (!_isCreated)
            {
                // Retry with NIM_MODIFY if it was already registered
                _isCreated = Shell_NotifyIcon(NIM_MODIFY, ref nid);
            }
        }

        public void UpdateStatus(bool hotspotRunning, int clientCount)
        {
            if (_hotspotItem != null)
            {
                _hotspotItem.Header = hotspotRunning
                    ? $"🔥 Stop Mobile Hotspot ({clientCount} online)"
                    : "📡 Start Mobile Hotspot";
            }

            string tip = hotspotRunning
                ? $"Wi-Fi Analyzer & Hotspot • Active ({clientCount} client{(clientCount == 1 ? "" : "s")})"
                : "Wi-Fi Analyzer & Hotspot • Standby";
            _currentTip = tip.Length > 127 ? tip.Substring(0, 127) : tip;

            if (_isCreated && _hWnd != IntPtr.Zero)
            {
                var nid = new NOTIFYICONDATA
                {
                    cbSize = Marshal.SizeOf<NOTIFYICONDATA>(),
                    hWnd = _hWnd,
                    uID = 1,
                    uFlags = NIF_TIP,
                    szTip = _currentTip
                };
                Shell_NotifyIcon(NIM_MODIFY, ref nid);
            }
        }

        public void ShowNotification(string title, string message)
        {
            if (!_isCreated) return;

            var nid = new NOTIFYICONDATA
            {
                cbSize = Marshal.SizeOf<NOTIFYICONDATA>(),
                hWnd = _hWnd,
                uID = 1,
                uFlags = NIF_INFO,
                szInfoTitle = title,
                szInfo = message,
                dwInfoFlags = NIIF_INFO,
                uTimeoutOrVersion = 3000
            };

            Shell_NotifyIcon(NIM_MODIFY, ref nid);
        }

        private void BuildContextMenu()
        {
            _trayMenu = new ContextMenu
            {
                Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint,
                Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x13, 0x17, 0x24)),
                BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x23, 0x2C, 0x42)),
                Foreground = System.Windows.Media.Brushes.White,
                FontSize = 13
            };

            var openItem = new MenuItem
            {
                Header = "📶 Open Wi-Fi Analyzer & Hotspot",
                FontWeight = FontWeights.Bold,
                Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x00, 0xE5, 0xFF))
            };
            openItem.Click += (s, e) => OnOpenRequested?.Invoke();
            _trayMenu.Items.Add(openItem);

            var secureItem = new MenuItem
            {
                Header = "⚡ Secure Connect (AnyConnect Mini)",
                FontWeight = FontWeights.SemiBold,
                Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x00, 0xE6, 0x76))
            };
            secureItem.Click += (s, e) => OnSecureConnectRequested?.Invoke();
            _trayMenu.Items.Add(secureItem);

            var netInfoItem = new MenuItem
            {
                Header = "🌐 Network Info (Public IP & Link Speed)",
                FontWeight = FontWeights.SemiBold,
                Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x00, 0xE5, 0xFF))
            };
            netInfoItem.Click += (s, e) => OnNetworkInfoRequested?.Invoke();
            _trayMenu.Items.Add(netInfoItem);

            _hotspotItem = new MenuItem
            {
                Header = "📡 Start Mobile Hotspot",
                FontWeight = FontWeights.SemiBold,
                Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xFF, 0xEA, 0x00))
            };
            _hotspotItem.Click += (s, e) => OnToggleHotspotRequested?.Invoke();
            _trayMenu.Items.Add(_hotspotItem);

            var checkUpdateItem = new MenuItem
            {
                Header = "⬆ Check for Updates",
                Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x7D, 0xD3, 0xFC))
            };
            checkUpdateItem.Click += (s, e) => OnCheckForUpdatesRequested?.Invoke();
            _trayMenu.Items.Add(checkUpdateItem);

            _trayMenu.Items.Add(new Separator());

            var exitItem = new MenuItem
            {
                Header = "🚪 Exit Application",
                Foreground = System.Windows.Media.Brushes.White
            };
            exitItem.Click += (s, e) => OnExitRequested?.Invoke();
            _trayMenu.Items.Add(exitItem);
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (_wmTaskbarCreated != 0 && msg == _wmTaskbarCreated)
            {
                // Taskbar was recreated (e.g. Explorer.exe restarted or resolution changed)
                CreateTrayIcon();
                handled = true;
                return IntPtr.Zero;
            }

            if (msg == WM_TRAYICON)
            {
                int mouseMsg = lParam.ToInt32();
                if (mouseMsg == WM_LBUTTONUP)
                {
                    OnOpenRequested?.Invoke();
                    handled = true;
                }
                else if (mouseMsg == WM_RBUTTONUP)
                {
                    if (_trayMenu != null)
                    {
                        SetForegroundWindow(_hWnd);
                        _trayMenu.IsOpen = true;
                    }
                    handled = true;
                }
            }

            return IntPtr.Zero;
        }

        public void Dispose()
        {
            try
            {
                _healthCheckTimer?.Stop();
                _healthCheckTimer = null;
            }
            catch { }

            try
            {
                _hwndSource?.RemoveHook(WndProc);
                _hwndSource = null;
            }
            catch { }

            if (_isCreated)
            {
                var nid = new NOTIFYICONDATA
                {
                    cbSize = Marshal.SizeOf<NOTIFYICONDATA>(),
                    hWnd = _hWnd,
                    uID = 1
                };
                Shell_NotifyIcon(NIM_DELETE, ref nid);
                _isCreated = false;
            }

            if (_hIcon != IntPtr.Zero)
            {
                DestroyIcon(_hIcon);
                _hIcon = IntPtr.Zero;
            }
        }
    }
}
