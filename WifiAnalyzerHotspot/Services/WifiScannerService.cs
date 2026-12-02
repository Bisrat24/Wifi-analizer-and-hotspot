using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Media;
using WifiAnalyzerHotspot.Models;

namespace WifiAnalyzerHotspot.Services
{
    public class WifiScannerService
    {
        // Palette of vibrant colors for the spectrum analyzer curves
        private static readonly string[] NeonColors = new[]
        {
            "#00E5FF", // Cyan
            "#FF1744", // Neon Red
            "#00E676", // Neon Green
            "#FFEA00", // Bright Yellow
            "#D500F9", // Neon Purple
            "#FF9100", // Neon Orange
            "#00B0FF", // Light Blue
            "#76FF03", // Lime
            "#F50057", // Hot Pink
            "#1DE9B6", // Teal
            "#FF3D00", // Deep Orange
            "#651FFF"  // Electric Violet
        };

        #region Native WLAN API P/Invoke for triggering active scan
        [DllImport("wlanapi.dll", SetLastError = true)]
        private static extern uint WlanOpenHandle(
            uint dwClientVersion,
            IntPtr pReserved,
            out uint pdwNegotiatedVersion,
            out IntPtr phClientHandle);

        [DllImport("wlanapi.dll", SetLastError = true)]
        private static extern uint WlanCloseHandle(
            IntPtr hClientHandle,
            IntPtr pReserved);

        [DllImport("wlanapi.dll", SetLastError = true)]
        private static extern uint WlanEnumInterfaces(
            IntPtr hClientHandle,
            IntPtr pReserved,
            out IntPtr ppInterfaceList);

        [DllImport("wlanapi.dll", SetLastError = true)]
        private static extern uint WlanScan(
            IntPtr hClientHandle,
            ref Guid pInterfaceGuid,
            IntPtr pDot11Ssid,
            IntPtr pIeData,
            IntPtr pReserved);

        [DllImport("wlanapi.dll", SetLastError = true)]
        private static extern void WlanFreeMemory(IntPtr pMemory);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WLAN_INTERFACE_INFO
        {
            public Guid InterfaceGuid;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
            public string strInterfaceDescription;
            public int isState;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WLAN_INTERFACE_INFO_LIST
        {
            public uint dwNumberOfItems;
            public uint dwIndex;
            public WLAN_INTERFACE_INFO InterfaceInfo;
        }
        #endregion

        private static readonly object _hardwareScanLock = new();
        private static DateTime _lastHardwareScan = DateTime.MinValue;

        /// <summary>
        /// Triggers hardware Wi-Fi active scan safely (throttled to at most once per minIntervalSeconds).
        /// </summary>
        public static void TriggerHardwareScan(int minIntervalSeconds = 2)
        {
            try
            {
                lock (_hardwareScanLock)
                {
                    if ((DateTime.UtcNow - _lastHardwareScan).TotalSeconds < Math.Max(2, minIntervalSeconds)) return;
                    _lastHardwareScan = DateTime.UtcNow;
                }

                IntPtr hClient = IntPtr.Zero;
                uint negotiatedVersion;
                if (WlanOpenHandle(2, IntPtr.Zero, out negotiatedVersion, out hClient) == 0 && hClient != IntPtr.Zero)
                {
                    IntPtr pIfList = IntPtr.Zero;
                    if (WlanEnumInterfaces(hClient, IntPtr.Zero, out pIfList) == 0 && pIfList != IntPtr.Zero)
                    {
                        uint numItems = (uint)Marshal.ReadInt32(pIfList);
                        IntPtr pInfo = new IntPtr(pIfList.ToInt64() + 8);
                        for (int i = 0; i < numItems; i++)
                        {
                            WLAN_INTERFACE_INFO info = Marshal.PtrToStructure<WLAN_INTERFACE_INFO>(pInfo);
                            Guid g = info.InterfaceGuid;
                            WlanScan(hClient, ref g, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                            pInfo = new IntPtr(pInfo.ToInt64() + Marshal.SizeOf<WLAN_INTERFACE_INFO>());
                        }
                        WlanFreeMemory(pIfList);
                    }
                    WlanCloseHandle(hClient, IntPtr.Zero);
                }
            }
            catch
            {
                // Fallback silently if wlanapi is unavailable
            }
        }

        /// <summary>
        /// Scans and returns all visible Wi-Fi networks with complete channel, band, bandwidth, and signal properties.
        /// </summary>
        public async Task<List<WifiNetwork>> ScanNetworksAsync(
            ConnectedInterfaceInfo? preFetchedInfo = null,
            int cadenceSeconds = 4,
            bool triggerHardwareScan = true)
        {
            return await Task.Run(() =>
            {
                if (triggerHardwareScan)
                {
                    TriggerHardwareScan(cadenceSeconds <= 2 ? 2 : 3);
                }
                var connectedInfo = preFetchedInfo ?? GetConnectedInterfaceInfo();
                string output = RunCommand("netsh", "wlan show networks mode=bssid");
                var networks = ParseNetworks(output, connectedInfo);
                return networks;
            });
        }

        /// <summary>
        /// Gets current connected Wi-Fi (or Ethernet fallback) adapter and active connection info.
        /// </summary>
        public ConnectedInterfaceInfo GetConnectedInterfaceInfo()
        {
            var info = new ConnectedInterfaceInfo();
            string matchedGuid = string.Empty;
            try
            {
                string output = RunCommand("netsh", "wlan show interfaces");
                var lines = output.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None);

                var parsedInterfaces = new List<(ConnectedInterfaceInfo Info, string Guid, bool IsConnected)>();
                ConnectedInterfaceInfo? cur = null;
                string curGuid = string.Empty;
                bool curConnected = false;

                foreach (var rawLine in lines)
                {
                    var line = rawLine.Trim();
                    if (string.IsNullOrEmpty(line)) continue;

                    var parts = line.Split(new[] { ':' }, 2);
                    if (parts.Length != 2) continue;

                    string key = parts[0].Trim();
                    string value = parts[1].Trim();

                    if (key.Equals("Name", StringComparison.OrdinalIgnoreCase))
                    {
                        if (cur != null) parsedInterfaces.Add((cur, curGuid, curConnected));
                        cur = new ConnectedInterfaceInfo { InterfaceName = value, Band = string.Empty };
                        curGuid = string.Empty;
                        curConnected = false;
                        continue;
                    }

                    if (cur == null) continue;

                    switch (key)
                    {
                        case "Description":
                            cur.Description = value;
                            break;
                        case "GUID":
                            curGuid = value.Trim('{', '}', ' ');
                            break;
                        case "State":
                            curConnected = value.Equals("connected", StringComparison.OrdinalIgnoreCase);
                            if (!curConnected && value.Equals("disconnected", StringComparison.OrdinalIgnoreCase))
                            {
                                cur.Ssid = "Disconnected";
                            }
                            break;
                        case "SSID":
                            cur.Ssid = value;
                            break;
                        case "AP BSSID":
                            cur.Bssid = value.ToUpperInvariant();
                            break;
                        case "Band":
                            cur.Band = value;
                            break;
                        case "Channel":
                            if (int.TryParse(value, out int ch)) cur.Channel = ch;
                            break;
                        case "Radio type":
                            cur.RadioType = FormatRadioType(value);
                            break;
                        case "Authentication":
                            cur.Auth = value;
                            break;
                        case "Signal":
                            var sigMatch = Regex.Match(value, @"\d+");
                            if (sigMatch.Success && int.TryParse(sigMatch.Value, out int sig))
                                cur.Signal = sig;
                            break;
                        case "Rssi":
                            if (int.TryParse(value, out int rssi))
                                cur.Rssi = rssi;
                            break;
                        case "Receive rate (Mbps)":
                            if (double.TryParse(value, NumberStyles.Any, CultureInfo.InvariantCulture, out double rx))
                                cur.RxRateMbps = rx;
                            break;
                        case "Transmit rate (Mbps)":
                            if (double.TryParse(value, NumberStyles.Any, CultureInfo.InvariantCulture, out double tx))
                                cur.TxRateMbps = tx;
                            break;
                        case "Physical address":
                            cur.Mac = value.ToUpperInvariant();
                            break;
                    }
                }
                if (cur != null) parsedInterfaces.Add((cur, curGuid, curConnected));

                if (parsedInterfaces.Count > 0)
                {
                    var chosen = parsedInterfaces.FirstOrDefault(x => x.IsConnected);
                    if (chosen.Info == null) chosen = parsedInterfaces[0];
                    info = chosen.Info;
                    matchedGuid = chosen.Guid;
                }

                if (info.Rssi == -100 && info.Signal > 0)
                {
                    info.Rssi = (info.Signal / 2) - 100;
                }

                if (string.IsNullOrWhiteSpace(info.Band) && info.Channel > 0)
                {
                    info.Band = info.Channel > 177 ? "6 GHz" : (info.Channel > 14 ? "5 GHz" : "2.4 GHz");
                }
                else if (string.IsNullOrWhiteSpace(info.Band))
                {
                    info.Band = "-";
                }

                // Match physical NetworkInterface accurately by GUID, MAC, or Name
                var allIfaces = NetworkInterface.GetAllNetworkInterfaces();
                string normMac = (info.Mac ?? string.Empty).Replace(":", "").Replace("-", "").ToUpperInvariant();
                var matchedWifi = allIfaces.FirstOrDefault(ni =>
                    ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 &&
                    ni.OperationalStatus == OperationalStatus.Up &&
                    ((!string.IsNullOrEmpty(matchedGuid) && ni.Id.Trim('{', '}').Equals(matchedGuid, StringComparison.OrdinalIgnoreCase)) ||
                     (!string.IsNullOrEmpty(normMac) && ni.GetPhysicalAddress().ToString().Equals(normMac, StringComparison.OrdinalIgnoreCase)) ||
                     ni.Name.Equals(info.InterfaceName, StringComparison.OrdinalIgnoreCase)));

                matchedWifi ??= allIfaces.FirstOrDefault(ni =>
                    ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 &&
                    ni.OperationalStatus == OperationalStatus.Up);

                if (matchedWifi != null)
                {
                    PopulateIpDetails(matchedWifi, info);
                }
                else
                {
                    // Check Ethernet uplink fallback so Network Info & Live Jitter show active wired gateway/IP/DNS
                    var activeEth = allIfaces.FirstOrDefault(ni =>
                        ni.NetworkInterfaceType == NetworkInterfaceType.Ethernet &&
                        ni.OperationalStatus == OperationalStatus.Up &&
                        !ni.Description.Contains("Virtual", StringComparison.OrdinalIgnoreCase) &&
                        !ni.Name.Contains("vEthernet", StringComparison.OrdinalIgnoreCase));
                    if (activeEth != null)
                    {
                        info.InterfaceName = activeEth.Name;
                        info.Description = activeEth.Description;
                        var macBytes = activeEth.GetPhysicalAddress().GetAddressBytes();
                        if (macBytes.Length == 6) info.Mac = string.Join(":", macBytes.Select(b => b.ToString("X2")));
                        info.Band = "Ethernet (Wired)";
                        info.RadioType = $"{Math.Round(activeEth.Speed / 1_000_000.0)} Mbps Full-Duplex";
                        info.RxRateMbps = Math.Round(activeEth.Speed / 1_000_000.0, 1);
                        info.TxRateMbps = info.RxRateMbps;
                        info.Ssid = "Disconnected (Ethernet active)";
                        PopulateIpDetails(activeEth, info);
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error fetching interface info: {ex.Message}");
            }

            if (string.IsNullOrWhiteSpace(info.Ssid))
            {
                info.Ssid = "Disconnected / Wi-Fi Off";
            }

            return info;
        }

        private static void PopulateIpDetails(NetworkInterface netIf, ConnectedInterfaceInfo info)
        {
            var ipProps = netIf.GetIPProperties();
            foreach (var addr in ipProps.UnicastAddresses)
            {
                if (addr.Address.AddressFamily == AddressFamily.InterNetwork)
                {
                    info.Ipv4 = addr.Address.ToString();
                    info.SubnetMask = addr.IPv4Mask?.ToString() ?? "-";
                    break;
                }
            }
            var gw = ipProps.GatewayAddresses.FirstOrDefault(g =>
                g.Address.AddressFamily == AddressFamily.InterNetwork &&
                !g.Address.Equals(System.Net.IPAddress.Any));
            if (gw != null)
            {
                info.Gateway = gw.Address.ToString();
            }
            var dns = ipProps.DnsAddresses
                .Where(d => d.AddressFamily == AddressFamily.InterNetwork)
                .Select(d => d.ToString())
                .Take(2)
                .ToList();
            if (dns.Count > 0)
            {
                info.DnsServers = string.Join(", ", dns);
            }
            try
            {
                var v4 = ipProps.GetIPv4Properties();
                if (v4 != null) info.DhcpStatus = v4.IsDhcpEnabled ? "DHCP Enabled" : "Static IP";
            }
            catch { }
        }

        private List<WifiNetwork> ParseNetworks(string output, ConnectedInterfaceInfo connectedInfo)
        {
            var list = new List<WifiNetwork>();
            var lines = output.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None);

            string currentSsid = string.Empty;
            string currentAuth = "WPA2-Personal";
            string currentEnc = "CCMP";
            WifiNetwork? currentNetwork = null;
            string pendingBand = string.Empty;
            int pendingChannel = 0;
            int colorIndex = 0;

            void FinalizePendingBss()
            {
                if (currentNetwork == null) return;

                int ch = pendingChannel > 0 ? pendingChannel : 1;
                string band = pendingBand;
                if (string.IsNullOrWhiteSpace(band))
                {
                    if (ch > 177 || currentNetwork.RadioType.Contains("Wi-Fi 7", StringComparison.OrdinalIgnoreCase))
                        band = ch > 177 ? "6 GHz" : (ch > 14 ? "5 GHz" : "2.4 GHz");
                    else
                        band = ch > 14 ? "5 GHz" : "2.4 GHz";
                }

                currentNetwork.Band = band;
                currentNetwork.Channel = ch;
                currentNetwork.FrequencyMHz = ChannelToFrequency(ch, band);
                currentNetwork.ChannelWidthMHz = EstimateChannelWidth(currentNetwork.RadioType, band, ch);

                // Ensure Band aligns with frequency if 6 GHz
                if (currentNetwork.FrequencyMHz >= 5925 && !currentNetwork.Band.Contains("6"))
                {
                    currentNetwork.Band = "6 GHz";
                }
            }

            for (int i = 0; i < lines.Length; i++)
            {
                var trimmed = lines[i].Trim();

                if (trimmed.StartsWith("SSID ", StringComparison.OrdinalIgnoreCase) && trimmed.Contains(':'))
                {
                    FinalizePendingBss();
                    var parts = trimmed.Split(new[] { ':' }, 2);
                    currentSsid = parts.Length > 1 ? parts[1].Trim() : string.Empty;
                    currentNetwork = null;
                    pendingBand = string.Empty;
                    pendingChannel = 0;
                    continue;
                }

                if (trimmed.StartsWith("Authentication", StringComparison.OrdinalIgnoreCase) && trimmed.Contains(':'))
                {
                    currentAuth = trimmed.Split(new[] { ':' }, 2)[1].Trim();
                    continue;
                }

                if (trimmed.StartsWith("Encryption", StringComparison.OrdinalIgnoreCase) && trimmed.Contains(':'))
                {
                    currentEnc = trimmed.Split(new[] { ':' }, 2)[1].Trim();
                    continue;
                }

                if (trimmed.StartsWith("BSSID ", StringComparison.OrdinalIgnoreCase) && trimmed.Contains(':'))
                {
                    FinalizePendingBss();
                    var bssidPart = trimmed.Substring(trimmed.IndexOf(':') + 1).Trim().ToUpperInvariant();

                    currentNetwork = new WifiNetwork
                    {
                        Ssid = currentSsid,
                        Bssid = bssidPart,
                        Authentication = currentAuth,
                        Encryption = currentEnc,
                        ColorIndex = colorIndex++
                    };
                    pendingBand = string.Empty;
                    pendingChannel = 0;
                    list.Add(currentNetwork);
                    continue;
                }

                if (currentNetwork != null)
                {
                    if (trimmed.StartsWith("Signal", StringComparison.OrdinalIgnoreCase) && trimmed.Contains(':'))
                    {
                        var match = Regex.Match(trimmed, @"\d+");
                        if (match.Success && int.TryParse(match.Value, out int sig))
                        {
                            currentNetwork.SignalPercent = sig;
                            currentNetwork.Rssi = (sig / 2) - 100;
                        }
                    }
                    else if (trimmed.StartsWith("Radio type", StringComparison.OrdinalIgnoreCase) && trimmed.Contains(':'))
                    {
                        var radio = trimmed.Split(new[] { ':' }, 2)[1].Trim();
                        currentNetwork.RadioType = FormatRadioType(radio);
                    }
                    else if (trimmed.StartsWith("Band", StringComparison.OrdinalIgnoreCase) && trimmed.Contains(':'))
                    {
                        pendingBand = trimmed.Split(new[] { ':' }, 2)[1].Trim();
                    }
                    else if (trimmed.StartsWith("Channel", StringComparison.OrdinalIgnoreCase) && trimmed.Contains(':'))
                    {
                        var chVal = trimmed.Split(new[] { ':' }, 2)[1].Trim();
                        if (int.TryParse(chVal, out int ch))
                        {
                            pendingChannel = ch;
                        }
                    }
                }
            }
            FinalizePendingBss();

            // Cross-reference with connected interface to mark IsConnected and exact RSSI
            foreach (var net in list)
            {
                if (!string.IsNullOrEmpty(connectedInfo.Bssid) &&
                    net.Bssid.Equals(connectedInfo.Bssid, StringComparison.OrdinalIgnoreCase))
                {
                    net.IsConnected = true;
                    if (connectedInfo.Rssi > -100)
                    {
                        net.Rssi = connectedInfo.Rssi;
                    }
                }
            }

            // Order by Signal Strength descending
            return list.OrderByDescending(n => n.SignalPercent).ToList();
        }

        private static string FormatRadioType(string rawRadio)
        {
            rawRadio = rawRadio.Trim();
            if (rawRadio.Contains("802.11be", StringComparison.OrdinalIgnoreCase)) return "802.11be (Wi-Fi 7)";
            if (rawRadio.Contains("802.11ax", StringComparison.OrdinalIgnoreCase)) return "802.11ax (Wi-Fi 6/6E)";
            if (rawRadio.Contains("802.11ac", StringComparison.OrdinalIgnoreCase)) return "802.11ac (Wi-Fi 5)";
            if (rawRadio.Contains("802.11n", StringComparison.OrdinalIgnoreCase)) return "802.11n (Wi-Fi 4)";
            if (rawRadio.Contains("802.11g", StringComparison.OrdinalIgnoreCase)) return "802.11g";
            if (rawRadio.Contains("802.11a", StringComparison.OrdinalIgnoreCase)) return "802.11a";
            if (rawRadio.Contains("802.11b", StringComparison.OrdinalIgnoreCase)) return "802.11b";
            return rawRadio;
        }

        public static int ChannelToFrequency(int channel, string band = "")
        {
            if ((band != null && band.Contains("6")) || channel > 177)
            {
                return 5950 + (channel * 5); // 6 GHz band: ch 1 = 5955 MHz, ch 5 = 5975 MHz, etc.
            }
            if (channel >= 1 && channel <= 14 && (band == null || !band.Contains("6")))
            {
                return channel == 14 ? 2484 : 2407 + (channel * 5);
            }
            if (channel >= 32 && channel <= 177)
            {
                return 5000 + (channel * 5);
            }
            return 2412;
        }

        public static int EstimateChannelWidth(string radioType, string band, int channel)
        {
            // On 6 GHz, wide channels (80/160/320 MHz) are standard
            if (band.Contains("6"))
            {
                if (radioType.Contains("Wi-Fi 7") || radioType.Contains("802.11be")) return 160;
                return 80;
            }
            // On 2.4 GHz, 20 MHz is standard (40 MHz in 2.4 GHz is rarely deployed due to severe interference)
            if (band.Contains("2.4") || (channel >= 1 && channel <= 14))
            {
                return 20;
            }
            if (radioType.Contains("Wi-Fi 6") || radioType.Contains("802.11ax") || radioType.Contains("Wi-Fi 5") || radioType.Contains("802.11ac"))
            {
                return 80;
            }
            return 20;
        }

        private static string RunCommand(string exe, string args)
        {
            try
            {
                var argList = args.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                var result = ProcessRunner.RunAsync(exe, argList, timeoutMs: 4500).GetAwaiter().GetResult();
                return result.Output ?? string.Empty;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Command error: {ex.Message}");
                return string.Empty;
            }
        }
    }
}
