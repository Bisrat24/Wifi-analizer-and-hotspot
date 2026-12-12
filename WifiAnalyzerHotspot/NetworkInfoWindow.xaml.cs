using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using WifiAnalyzerHotspot.Services;
using WifiAnalyzerHotspot.ViewModels;

namespace WifiAnalyzerHotspot
{
    /// <summary>
    /// Compact always-on-top HUD: public IP + negotiated link speed.
    /// The app owns one instance, so position survives hide/reopen.
    /// </summary>
    public partial class NetworkInfoWindow : Window
    {
        private static readonly Brush IpOkBrush = new SolidColorBrush(Color.FromRgb(0x00, 0xE5, 0xFF));
        private static readonly Brush IpFailBrush = new SolidColorBrush(Color.FromRgb(0xFF, 0xD5, 0x4F));

        private readonly NetworkMonitorService _monitor;
        private readonly DispatcherTimer _ipTimer;
        private bool _allowClose;
        private bool _fetchingIp;

        public NetworkInfoWindow(MainViewModel vm, NetworkMonitorService monitor)
        {
            InitializeComponent();
            _monitor = monitor;
            DataContext = vm;

            // Start in the top-right corner, clear of the taskbar
            var area = SystemParameters.WorkArea;
            Left = Math.Max(area.Left + 8, area.Right - Width - 16);
            Top = area.Top + 16;

            _ipTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(5) };
            _ipTimer.Tick += async (s, e) => await RefreshPublicIpAsync(force: false);

            Loaded += async (s, e) =>
            {
                _ipTimer.Start();
                await RefreshPublicIpAsync(force: false);
            };
            Closing += (s, e) =>
            {
                // Never block OS shutdown, app exit or Dispose; otherwise just hide
                if (_allowClose || App.IsSessionEnding || Dispatcher.HasShutdownStarted)
                {
                    _ipTimer.Stop();
                    return;
                }
                e.Cancel = true;
                Hide();
            };
            KeyDown += (s, e) => { if (e.Key == Key.Escape) Hide(); };
        }

        internal void AllowClose() => _allowClose = true;

        private void Card_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed) DragMove();
        }

        private void PinButton_Click(object sender, RoutedEventArgs e)
        {
            Topmost = !Topmost;
            PinButton.Foreground = Topmost
                ? IpOkBrush
                : new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8));
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e) => Hide();

        private void CopyIpButton_Click(object sender, RoutedEventArgs e)
        {
            string ip = PublicIpValue.Text;
            if (string.IsNullOrWhiteSpace(ip) || ip == "Unavailable" || ip == "Checking…") return;
            try { Clipboard.SetText(ip); } catch { }
        }

        private async void RefreshIpButton_Click(object sender, RoutedEventArgs e)
            => await RefreshPublicIpAsync(force: true);

        private async Task RefreshPublicIpAsync(bool force)
        {
            if (_fetchingIp) return;
            _fetchingIp = true;
            RefreshIpButton.IsEnabled = false;
            PublicIpMeta.Text = "fetching…";
            try
            {
                string ip = await _monitor.GetPublicIpAsync(force);
                bool ok = !string.IsNullOrWhiteSpace(ip);
                PublicIpValue.Text = ok ? ip : "Unavailable";
                PublicIpValue.Foreground = ok ? IpOkBrush : IpFailBrush;
                PublicIpMeta.Text = ok ? $"updated {DateTime.Now:HH:mm:ss}" : "offline, retry ↻";
            }
            finally
            {
                RefreshIpButton.IsEnabled = true;
                _fetchingIp = false;
            }
        }
    }
}
