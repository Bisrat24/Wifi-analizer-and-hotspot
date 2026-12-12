using System;
using System.Diagnostics;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Threading;
using System.Threading.Tasks;
using WifiAnalyzerHotspot.Models;

namespace WifiAnalyzerHotspot.Services
{
    public class NetworkMonitorService
    {
        private long _lastBytesReceived = -1;
        private long _lastBytesSent = -1;
        private DateTime _lastTime = DateTime.UtcNow;

        // shortcut: one shared IPv4-only lookup cached 5 min; add api64.ipify.org if IPv6-only hosts matter
        private static readonly HttpClient _publicIpHttp = new() { Timeout = TimeSpan.FromSeconds(6) };
        private static string _cachedPublicIp = "";
        private static DateTime _publicIpFetchedAt = DateTime.MinValue;

        public LiveTrafficPoint GetCurrentTraffic()
        {
            long currentBytesRecv = 0;
            long currentBytesSent = 0;

            try
            {
                var interfaces = NetworkInterface.GetAllNetworkInterfaces();
                foreach (var ni in interfaces)
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType != NetworkInterfaceType.Wireless80211 &&
                        ni.NetworkInterfaceType != NetworkInterfaceType.Ethernet) continue;

                    // Exclude SoftAP / Virtual / Tunnel adapters so Hotspot transit is not double-counted
                    string desc = ni.Description ?? string.Empty;
                    string name = ni.Name ?? string.Empty;
                    if (desc.Contains("Virtual", StringComparison.OrdinalIgnoreCase) ||
                        desc.Contains("Direct", StringComparison.OrdinalIgnoreCase) ||
                        desc.Contains("Loopback", StringComparison.OrdinalIgnoreCase) ||
                        desc.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase) ||
                        desc.Contains("TAP-", StringComparison.OrdinalIgnoreCase) ||
                        desc.Contains("Wintun", StringComparison.OrdinalIgnoreCase) ||
                        name.Contains("Local Area Connection*", StringComparison.OrdinalIgnoreCase) ||
                        name.Contains("vEthernet", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    // GetIPStatistics includes both IPv4 and IPv6 traffic
                    var stats = ni.GetIPStatistics();
                    currentBytesRecv += stats.BytesReceived;
                    currentBytesSent += stats.BytesSent;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error reading stats: {ex.Message}");
            }

            var now = DateTime.UtcNow;
            double elapsedSec = (now - _lastTime).TotalSeconds;

            double rxBps = 0;
            double txBps = 0;

            if (_lastBytesReceived >= 0 && elapsedSec > 0.1)
            {
                rxBps = Math.Max(0, (currentBytesRecv - _lastBytesReceived) / elapsedSec);
                txBps = Math.Max(0, (currentBytesSent - _lastBytesSent) / elapsedSec);
            }

            _lastBytesReceived = currentBytesRecv;
            _lastBytesSent = currentBytesSent;
            _lastTime = now;

            return new LiveTrafficPoint
            {
                DownloadBps = rxBps,
                UploadBps = txBps,
                DownloadFormatted = FormatBytes(rxBps),
                UploadFormatted = FormatBytes(txBps),
                Timestamp = DateTime.Now
            };
        }

        /// <summary>
        /// Returns the public IPv4 address, cached for 5 minutes. Returns "" when offline.
        /// </summary>
        public async Task<string> GetPublicIpAsync(bool forceRefresh = false)
        {
            if (!forceRefresh && _cachedPublicIp.Length > 0 &&
                DateTime.UtcNow - _publicIpFetchedAt < TimeSpan.FromMinutes(5))
            {
                return _cachedPublicIp;
            }

            try
            {
                string ip = (await _publicIpHttp.GetStringAsync("https://api.ipify.org")).Trim();
                if (ip.Length is > 0 and <= 45) // longest possible IPv6 literal
                {
                    _cachedPublicIp = ip;
                    _publicIpFetchedAt = DateTime.UtcNow;
                }
                return _cachedPublicIp;
            }
            catch
            {
                return _cachedPublicIp;
            }
        }

        private static string FormatBytes(double bytesPerSec)
        {
            if (bytesPerSec >= 1024 * 1024)
            {
                return $"{(bytesPerSec / (1024 * 1024)):F2} MB/s";
            }
            if (bytesPerSec >= 1024)
            {
                return $"{(bytesPerSec / 1024):F1} KB/s";
            }
            return $"{bytesPerSec:F0} B/s";
        }
    }
}
