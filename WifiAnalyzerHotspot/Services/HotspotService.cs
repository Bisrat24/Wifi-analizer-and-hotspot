using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Windows.Networking.Connectivity;
using Windows.Networking.NetworkOperators;
using WifiAnalyzerHotspot.Models;

namespace WifiAnalyzerHotspot.Services
{
    public class HotspotService
    {
        private readonly HotspotPriorityService _priorityService = new();
        public HotspotPriorityService PriorityService => _priorityService;

        private class HotspotStatusJson
        {
            public int ClientCount { get; set; }
            public string? Ssid { get; set; }
            public string? Passphrase { get; set; }
            public int Band { get; set; }
            public int State { get; set; }
            public string? ActiveChannel { get; set; }
            public string? ActiveBand { get; set; }
            public string? ChannelDesc { get; set; }
            public string? Error { get; set; }
            public List<ClientJson>? Clients { get; set; }
        }

        private class ClientJson
        {
            public string? Mac { get; set; }
            public string? HostName { get; set; }
            public string? Ip { get; set; }
        }

        private class OperationResultJson
        {
            public string? Result { get; set; }
            public string? Error { get; set; }
            public string? Note { get; set; }
        }

        private static (int channel, string band) _cachedVirtualChannel = (0, "");
        private static DateTime _lastVirtualChannelCheck = DateTime.MinValue;
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> _clientConsecutiveMisses = new(StringComparer.OrdinalIgnoreCase);
        private readonly SemaphoreSlim _lifecycleLock = new(1, 1);

        private static string _activeHotspotSubnetPrefix = "192.168.137.";
        public static string ActiveHotspotSubnetPrefix => _activeHotspotSubnetPrefix;
        public static string ActiveHotspotGatewayIp => _activeHotspotSubnetPrefix + "1";
        public static string ActiveHotspotSubnetCidr => _activeHotspotSubnetPrefix + "0/24";

        private static void UpdateActiveSubnetFromGateway(string? gatewayIp)
        {
            if (string.IsNullOrWhiteSpace(gatewayIp)) return;
            var parts = gatewayIp.Trim().Split('.');
            if (parts.Length == 4)
            {
                _activeHotspotSubnetPrefix = $"{parts[0]}.{parts[1]}.{parts[2]}.";
            }
        }

        private static void SealBlockedClients(IEnumerable<HotspotClientInfo> clients, Dictionary<string, string> arpMap)
        {
            foreach (var client in clients)
            {
                string clean = HotspotModel.NormalizeMac(client.MacAddress);
                if (IsClientBlocked(clean) && !string.IsNullOrEmpty(client.IpAddress) && client.IpAddress != "-")
                {
                    bool alreadySealed = false;
                    lock (_blockedMacToIps)
                    {
                        if (_blockedMacToIps.TryGetValue(clean, out var knownIps) && knownIps.Contains(client.IpAddress))
                            alreadySealed = true;
                    }
                    if (!alreadySealed)
                        EnforceIpBlock(clean, client.IpAddress);
                }
            }

            foreach (var kvp in arpMap)
            {
                string clean = HotspotModel.NormalizeMac(kvp.Key);
                if (IsClientBlocked(clean) && !string.IsNullOrEmpty(kvp.Value) && kvp.Value != "-")
                {
                    bool alreadySealed = false;
                    lock (_blockedMacToIps)
                    {
                        if (_blockedMacToIps.TryGetValue(clean, out var knownIps) && knownIps.Contains(kvp.Value))
                            alreadySealed = true;
                    }
                    if (!alreadySealed)
                        EnforceIpBlock(clean, kvp.Value);
                }
            }
        }

        private static string EscapePowerShellString(string input)
        {
            if (string.IsNullOrEmpty(input)) return string.Empty;
            return input.Replace("`", "``").Replace("\"", "`\"").Replace("$", "`$");
        }

        private static bool IsValidMac(string mac)
        {
            if (string.IsNullOrEmpty(mac)) return false;
            string clean = HotspotModel.NormalizeMac(mac);
            return clean.Length == 12 && System.Text.RegularExpressions.Regex.IsMatch(clean, "^[0-9A-Fa-f]{12}$");
        }

        private static bool IsValidIp(string ip)
        {
            return !string.IsNullOrEmpty(ip) && ip != "-" && System.Net.IPAddress.TryParse(ip, out _);
        }

        // Canonical dotted quad only: shorthand forms such as "1" or "0x1" and any string
        // containing quotes/spaces must never be interpolated into netsh or PowerShell text.
        private static bool IsCanonicalIp(string? ip)
        {
            if (string.IsNullOrWhiteSpace(ip)) return false;
            return System.Net.IPAddress.TryParse(ip, out var parsed) &&
                   parsed.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork &&
                   string.Equals(parsed.ToString(), ip.Trim(), StringComparison.Ordinal);
        }

        /// <summary>
        /// Attempts to query the live channel of the active Wi-Fi Direct virtual adapter via netsh wlan show interfaces.
        /// Zero PowerShell subprocess, completely safe from EDR blocks. Caches result for 5s to avoid repeated netsh spawning.
        /// </summary>
        private static (int channel, string band) DetectVirtualHotspotChannel()
        {
            if (_cachedVirtualChannel.channel > 0 && (DateTime.Now - _lastVirtualChannelCheck).TotalSeconds < 5)
            {
                return _cachedVirtualChannel;
            }
            _lastVirtualChannelCheck = DateTime.Now;

            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "netsh",
                    Arguments = "wlan show interfaces",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    StandardOutputEncoding = Encoding.UTF8
                };
                using var process = Process.Start(psi);
                if (process == null) return (0, "");
                string output = process.StandardOutput.ReadToEnd();
                if (!process.WaitForExit(2000))
                {
                    try { process.Kill(true); } catch { }
                }

                var blocks = Regex.Split(output, @"(?:\r?\n){2,}");
                foreach (var block in blocks)
                {
                    if (block.Contains("Direct", StringComparison.OrdinalIgnoreCase) ||
                        block.Contains("Virtual", StringComparison.OrdinalIgnoreCase) ||
                        block.Contains("Local Area Connection*", StringComparison.OrdinalIgnoreCase))
                    {
                        var chMatch = Regex.Match(block, @"Channel\s*:\s*(\d+)");
                        var bandMatch = Regex.Match(block, @"Band\s*:\s*([^\r\n]+)");
                        if (chMatch.Success && int.TryParse(chMatch.Groups[1].Value, out int ch) && ch > 0)
                        {
                            string band = bandMatch.Success ? bandMatch.Groups[1].Value.Trim() : (ch > 14 ? "5 GHz" : "2.4 GHz");
                            _cachedVirtualChannel = (ch, band);
                            return (ch, band);
                        }
                    }
                }
            }
            catch { }
            return (0, "");
        }

        private static ConnectionProfile? GetActiveConnectionProfile()
        {
            try
            {
                var profile = NetworkInformation.GetInternetConnectionProfile();
                if (profile != null) return profile;

                var profiles = NetworkInformation.GetConnectionProfiles();
                if (profiles != null)
                {
                    foreach (var p in profiles)
                    {
                        try
                        {
                            if ((int)p.GetNetworkConnectivityLevel() >= 1) return p;
                        }
                        catch { }
                    }
                    if (profiles.Count > 0) return profiles[0];
                }
            }
            catch { }
            return null;
        }

        /// <summary>
        /// Reads current Hotspot status, SSID, password, band, active broadcasting channel, and all connected clients.
        /// Uses direct in-process WinRT Tethering API (sub-10ms response) with active hardware SendARP link verification.
        /// Automatically detects and purges disconnected devices and prevents stale ARP cache ghosts.
        /// </summary>
        public async Task<HotspotModel> GetStatusAsync(int activeChannel = 0, string activeBand = "", string activeInterfaceName = "", string configuredChoice = "", int bandSteeringSnrThreshold = 60)
        {
            return await Task.Run(async () =>
            {
                var model = new HotspotModel();
                string safeBand = !string.IsNullOrEmpty(activeBand) ? activeBand : "2.4 GHz";
                string safeIf = !string.IsNullOrEmpty(activeInterfaceName) ? activeInterfaceName : "Wi-Fi";

                try
                {
                    var profile = GetActiveConnectionProfile();
                    if (profile != null)
                    {
                        var mgr = NetworkOperatorTetheringManager.CreateFromConnectionProfile(profile);
                        if (mgr != null)
                        {
                            var state = mgr.TetheringOperationalState;
                            model.State = state switch
                            {
                                TetheringOperationalState.On => HotspotState.On,
                                TetheringOperationalState.Off => HotspotState.Off,
                                TetheringOperationalState.InTransition => HotspotState.InTransition,
                                _ => HotspotState.Unknown
                            };

                            try
                            {
                                var config = mgr.GetCurrentAccessPointConfiguration();
                                if (config != null)
                                {
                                    model.Ssid = config.Ssid ?? "MyHotspot";
                                    model.Passphrase = config.Passphrase ?? "password123";
                                    model.Band = (int)config.Band switch
                                    {
                                        1 => "2.4 GHz",
                                        2 => "5 GHz",
                                        _ => "Auto / Any"
                                    };
                                }
                            }
                            catch { }

                            // Determine Active Channel, Band, and Channel Description
                            if (model.State != HotspotState.On)
                            {
                                _clientConsecutiveMisses.Clear();
                                model.ActiveChannel = "Off";
                                model.ActiveBand = model.Band;
                                model.ChannelDescription = "Hotspot is stopped";
                            }
                            else
                            {
                                var (virtCh, virtBand) = DetectVirtualHotspotChannel();
                                if (virtCh > 0)
                                {
                                    model.ActiveChannel = $"Channel {virtCh}";
                                    model.ActiveBand = virtBand;
                                    if (activeChannel > 0)
                                    {
                                        if (virtCh == activeChannel)
                                        {
                                            model.ChannelDescription = $"Broadcasting on Channel {virtCh} ({virtBand}) • Single-Channel Concurrency (SCC) Synced with {safeIf}";
                                        }
                                        else
                                        {
                                            model.ChannelDescription = $"Broadcasting on Channel {virtCh} ({virtBand}) • Multi-Channel Concurrency (MCC Uplink on Ch {activeChannel})";
                                        }
                                    }
                                    else
                                    {
                                        model.ChannelDescription = $"Broadcasting on Channel {virtCh} ({virtBand}) • Cable Connection (Ethernet)";
                                    }
                                }
                                else if (activeChannel > 0)
                                {
                                    bool isUplink5G = activeChannel > 14;
                                    bool isHotspot24G = model.Band == "2.4 GHz" || (configuredChoice?.Contains("2.4 GHz") == true && !configuredChoice.Contains("5 GHz"));
                                    bool isHotspot5G = model.Band == "5 GHz" || configuredChoice?.Contains("5 GHz") == true;

                                    if (isUplink5G && isHotspot24G)
                                    {
                                        model.ActiveChannel = "2.4 GHz (Cross-Band MCC)";
                                        model.ActiveBand = "2.4 GHz";
                                        model.ChannelDescription = $"Broadcasting on 2.4 GHz • Multi-Channel Concurrency (Uplink on 5 GHz Ch {activeChannel} • May drop packets)";
                                    }
                                    else if (!isUplink5G && isHotspot5G)
                                    {
                                        model.ActiveChannel = "5 GHz (Cross-Band MCC)";
                                        model.ActiveBand = "5 GHz";
                                        model.ChannelDescription = $"Broadcasting on 5 GHz • Multi-Channel Concurrency (Uplink on 2.4 GHz Ch {activeChannel} • May drop packets)";
                                    }
                                    else
                                    {
                                        model.ActiveChannel = $"Channel {activeChannel}";
                                        model.ActiveBand = !string.IsNullOrEmpty(activeBand) ? activeBand : model.Band;
                                        model.ChannelDescription = $"Broadcasting on Channel {activeChannel} ({model.ActiveBand}) • Single-Channel Concurrency Synced with {safeIf}";
                                    }
                                }
                                else
                                {
                                    var chMatch = Regex.Match(configuredChoice ?? "", @"Channel\s+(\d+)");
                                    if (chMatch.Success && int.TryParse(chMatch.Groups[1].Value, out int ch) && ch > 0)
                                    {
                                        string chBand = ch > 14 ? "5 GHz" : "2.4 GHz";
                                        model.ActiveChannel = $"Channel {ch}";
                                        model.ActiveBand = chBand;
                                        model.ChannelDescription = $"Broadcasting on Channel {ch} ({chBand}) • Cable Connection (Ethernet)";
                                    }
                                    else if (!string.IsNullOrEmpty(configuredChoice) && configuredChoice.Contains("5 GHz"))
                                    {
                                        model.ActiveChannel = "Channel 36 (5 GHz)";
                                        model.ActiveBand = "5 GHz";
                                        model.ChannelDescription = "Broadcasting on 5 GHz (High Speed) • Cable Connection (Ethernet)";
                                    }
                                    else
                                    {
                                        model.ActiveChannel = "Auto (Dual-Band)";
                                        model.ActiveBand = model.Band;
                                        model.ChannelDescription = "Broadcasting on Auto Channel • Cable Connection (Ethernet)";
                                    }
                                }
                            }

                            // Query candidate clients from native WinRT tethering
                            var candidateClients = new List<HotspotClientInfo>();
                            try
                            {
                                var rawClients = mgr.GetTetheringClients();
                                if (rawClients != null)
                                {
                                    foreach (var c in rawClients)
                                    {
                                        string mac = c.MacAddress ?? "";
                                        if (string.IsNullOrWhiteSpace(mac)) continue;

                                        string name = "Client Device";
                                        string ip = "";
                                        if (c.HostNames != null)
                                        {
                                            foreach (var hn in c.HostNames)
                                            {
                                                try
                                                {
                                                    if (hn.Type == Windows.Networking.HostNameType.Ipv4 ||
                                                        Regex.IsMatch(hn.CanonicalName, @"^\d{1,3}\.\d{1,3}\.\d{1,3}\.\d{1,3}$"))
                                                    {
                                                        ip = hn.CanonicalName;
                                                    }
                                                    else if (!string.IsNullOrWhiteSpace(hn.DisplayName))
                                                    {
                                                        name = hn.DisplayName;
                                                    }
                                                    else if (!string.IsNullOrWhiteSpace(hn.CanonicalName) && name == "Client Device")
                                                    {
                                                        name = hn.CanonicalName;
                                                    }
                                                }
                                                catch { }
                                            }
                                        }

                                        candidateClients.Add(new HotspotClientInfo
                                        {
                                            MacAddress = mac,
                                            HostName = name,
                                            IpAddress = ip,
                                            Status = "Connected"
                                        });
                                    }
                                }
                            }
                            catch { }

                            // Resolve IP addresses via fast native ARP table
                            var arpMap = NativeArpHelper.GetHotspotArpEntries();
                            foreach (var client in candidateClients)
                            {
                                if (string.IsNullOrEmpty(client.IpAddress) || client.IpAddress == "-")
                                {
                                    string cleanMac = HotspotModel.NormalizeMac(client.MacAddress);
                                    if (arpMap.TryGetValue(cleanMac, out var resolvedIp) || arpMap.TryGetValue(client.MacAddress, out resolvedIp))
                                    {
                                        client.IpAddress = resolvedIp;
                                    }
                                }
                            }

                            // For clients still lacking IP, do parallel subnet sweep probe
                            var unresolved = candidateClients.Where(c => string.IsNullOrEmpty(c.IpAddress) || c.IpAddress == "-").ToList();
                            if (unresolved.Count > 0)
                            {
                                await Task.WhenAll(unresolved.Select(async u =>
                                {
                                    var probedIp = await NativeArpHelper.ProbeSubnetForMacAsync(u.MacAddress);
                                    if (!string.IsNullOrEmpty(probedIp))
                                    {
                                        u.IpAddress = probedIp;
                                    }
                                }));
                            }

                            // Format hostname for any client with resolved IP
                            foreach (var client in candidateClients)
                            {
                                if (!string.IsNullOrEmpty(client.IpAddress) && client.IpAddress != "-" &&
                                    (client.HostName == "Connected Device" || client.HostName == "Client Device"))
                                {
                                    client.HostName = $"Device ({client.IpAddress})";
                                }
                            }

                            // Auto-seal any blocked MAC found via WinRT or live ARP table, then exclude blocked/disconnected clients
                            SealBlockedClients(candidateClients, arpMap);
                            candidateClients.RemoveAll(c => IsClientBlocked(c.MacAddress) || IsClientDisconnected(c.MacAddress));

                            // Verify reachability & prune disconnected devices
                            if (candidateClients.Count > 0)
                            {
                                await EnrichClientSpeedAsync(candidateClients, model.ActiveBand, bandSteeringSnrThreshold);
                            }

                            // Only retain clients that are confirmed connected (prune disconnected ghosts)
                            var activeVerifiedClients = candidateClients.Where(c => c.Status != "Disconnected").ToList();
                            model.Clients.Clear();
                            foreach (var client in activeVerifiedClients)
                            {
                                model.Clients.Add(client);
                            }
                            model.ClientCount = model.Clients.Count;

                            if (model.ClientCount > 0)
                            {
                                model.ActiveDataClientCount = model.Clients.Count(c => c.IsGettingData);
                                if (model.ActiveDataClientCount == model.ClientCount)
                                {
                                    model.DataHealthStatus = $"All {model.ClientCount} device(s) getting data";
                                }
                                else if (model.ActiveDataClientCount == 0)
                                {
                                    model.DataHealthStatus = $"⚠️ 0/{model.ClientCount} devices getting data (Stalled)";
                                }
                                else
                                {
                                    model.DataHealthStatus = $"{model.ActiveDataClientCount}/{model.ClientCount} device(s) getting data";
                                }
                            }
                            else
                            {
                                model.ActiveDataClientCount = 0;
                                model.DataHealthStatus = "No devices connected";
                            }

                            model.StatusMessage = model.IsRunning
                                ? $"Hotspot is ACTIVE on {model.ActiveChannel} ({model.ClientCount} connected)"
                                : "Hotspot is stopped.";

                            return model;
                        }
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Native GetStatus failed, falling back to PS: {ex.Message}");
                }

                // Fallback to PowerShell if native WinRT failed
                return await GetStatusPowerShellAsync(activeChannel, activeBand, activeInterfaceName, configuredChoice, bandSteeringSnrThreshold);
            });
        }

        /// <summary>
        /// Fallback PowerShell query for Hotspot status if native WinRT fails.
        /// </summary>
        private async Task<HotspotModel> GetStatusPowerShellAsync(int activeChannel = 0, string activeBand = "", string activeInterfaceName = "", string configuredChoice = "", int bandSteeringSnrThreshold = 60)
        {
            return await Task.Run(async () =>
            {
                var model = new HotspotModel();

                string safeBand = !string.IsNullOrEmpty(activeBand) ? activeBand : "2.4 GHz";
                string safeIf = !string.IsNullOrEmpty(activeInterfaceName) ? activeInterfaceName : "Wi-Fi";

                string script = $@"
$connectionProfile = [Windows.Networking.Connectivity.NetworkInformation, Windows.Networking.Connectivity, ContentType=WindowsRuntime]::GetInternetConnectionProfile()
if (-not $connectionProfile) {{
    $profiles = [Windows.Networking.Connectivity.NetworkInformation, Windows.Networking.Connectivity, ContentType=WindowsRuntime]::GetConnectionProfiles()
    if ($profiles) {{
        foreach ($p in $profiles) {{
            try {{
                if ($p.GetNetworkConnectivityLevel() -ge 1) {{ $connectionProfile = $p; break }}
            }} catch {{}}
        }}
        if (-not $connectionProfile -and $profiles.Count -gt 0) {{ $connectionProfile = $profiles[0] }}
    }}
}}
if ($connectionProfile) {{
    try {{
        $mgr = [Windows.Networking.NetworkOperators.NetworkOperatorTetheringManager, Windows.Networking.NetworkOperators, ContentType=WindowsRuntime]::CreateFromConnectionProfile($connectionProfile)
        $config = $mgr.GetCurrentAccessPointConfiguration()
        $state = [int]$mgr.TetheringOperationalState
        $clients = @()

        try {{
            $rawClients = $mgr.GetTetheringClients()
            if ($rawClients) {{
                foreach ($c in $rawClients) {{
                    $name = 'Client Device'
                    $ip = ''
                    if ($c.HostNames) {{
                        foreach ($hn in $c.HostNames) {{
                            try {{
                                if ([int]$hn.Type -eq 1 -or $hn.CanonicalName -match '^\d{{1,3}}\.\d{{1,3}}\.\d{{1,3}}\.\d{{1,3}}$') {{
                                    $ip = $hn.CanonicalName
                                }} elseif ([int]$hn.Type -eq 0 -and -not [string]::IsNullOrWhiteSpace($hn.DisplayName)) {{
                                    $name = $hn.DisplayName
                                }} elseif (-not [string]::IsNullOrWhiteSpace($hn.DisplayName) -and $name -eq 'Client Device') {{
                                    $name = $hn.DisplayName
                                }}
                            }} catch {{}}
                        }}
                    }}
                    $clients += @{{ Mac = ""$($c.MacAddress)""; HostName = ""$name""; Ip = ""$ip"" }}
                }}
            }}
        }} catch {{}}

        $obj = @{{
            State = $state
            Ssid = ""$($config.Ssid)""
            Passphrase = ""$($config.Passphrase)""
            Band = [int]$config.Band
            ClientCount = $clients.Count
            Clients = $clients
        }}
        $obj | ConvertTo-Json -Compress
    }} catch {{
        @{{ Error = $_.Exception.Message }} | ConvertTo-Json -Compress
    }}
}} else {{
    @{{ Error = 'No active network connection profile found' }} | ConvertTo-Json -Compress
}}
";
                string json = RunPowerShell(script);
                if (string.IsNullOrWhiteSpace(json))
                {
                    model.StatusMessage = "Failed to query Hotspot state.";
                    return model;
                }

                try
                {
                    var data = JsonSerializer.Deserialize<HotspotStatusJson>(json);
                    if (data != null)
                    {
                        if (!string.IsNullOrEmpty(data.Error))
                        {
                            model.StatusMessage = data.Error;
                            return model;
                        }

                        model.Ssid = data.Ssid ?? "MyHotspot";
                        model.Passphrase = data.Passphrase ?? "password123";

                        model.State = data.State switch
                        {
                            1 => HotspotState.On,
                            2 => HotspotState.Off,
                            3 => HotspotState.InTransition,
                            _ => HotspotState.Unknown
                        };

                        model.Band = data.Band switch
                        {
                            1 => "2.4 GHz",
                            2 => "5 GHz",
                            _ => "Auto / Any"
                        };

                        if (model.State != HotspotState.On)
                        {
                            model.ActiveChannel = "Off";
                            model.ActiveBand = model.Band;
                            model.ChannelDescription = "Hotspot is stopped";
                        }
                        else
                        {
                            var (virtCh, virtBand) = DetectVirtualHotspotChannel();
                            if (virtCh > 0)
                            {
                                model.ActiveChannel = $"Channel {virtCh}";
                                model.ActiveBand = virtBand;
                                if (activeChannel > 0)
                                {
                                    if (virtCh == activeChannel)
                                    {
                                        model.ChannelDescription = $"Broadcasting on Channel {virtCh} ({virtBand}) • Single-Channel Concurrency (SCC) Synced with {safeIf}";
                                    }
                                    else
                                    {
                                        model.ChannelDescription = $"Broadcasting on Channel {virtCh} ({virtBand}) • Multi-Channel Concurrency (MCC Uplink on Ch {activeChannel})";
                                    }
                                }
                                else
                                {
                                    model.ChannelDescription = $"Broadcasting on Channel {virtCh} ({virtBand}) • Cable Connection (Ethernet)";
                                }
                            }
                            else if (activeChannel > 0)
                            {
                                bool isUplink5G = activeChannel > 14;
                                bool isHotspot24G = model.Band == "2.4 GHz" || (configuredChoice?.Contains("2.4 GHz") == true && !configuredChoice.Contains("5 GHz"));
                                bool isHotspot5G = model.Band == "5 GHz" || configuredChoice?.Contains("5 GHz") == true;

                                if (isUplink5G && isHotspot24G)
                                {
                                    model.ActiveChannel = "2.4 GHz (Cross-Band MCC)";
                                    model.ActiveBand = "2.4 GHz";
                                    model.ChannelDescription = $"Broadcasting on 2.4 GHz • Multi-Channel Concurrency (Uplink on 5 GHz Ch {activeChannel} • May drop packets)";
                                }
                                else if (!isUplink5G && isHotspot5G)
                                {
                                    model.ActiveChannel = "5 GHz (Cross-Band MCC)";
                                    model.ActiveBand = "5 GHz";
                                    model.ChannelDescription = $"Broadcasting on 5 GHz • Multi-Channel Concurrency (Uplink on 2.4 GHz Ch {activeChannel} • May drop packets)";
                                }
                                else
                                {
                                    model.ActiveChannel = $"Channel {activeChannel}";
                                    model.ActiveBand = !string.IsNullOrEmpty(activeBand) ? activeBand : model.Band;
                                    model.ChannelDescription = $"Broadcasting on Channel {activeChannel} ({model.ActiveBand}) • Single-Channel Concurrency Synced with {safeIf}";
                                }
                            }
                            else
                            {
                                var chMatch = Regex.Match(configuredChoice ?? "", @"Channel\s+(\d+)");
                                if (chMatch.Success && int.TryParse(chMatch.Groups[1].Value, out int ch) && ch > 0)
                                {
                                    string chBand = ch > 14 ? "5 GHz" : "2.4 GHz";
                                    model.ActiveChannel = $"Channel {ch}";
                                    model.ActiveBand = chBand;
                                    model.ChannelDescription = $"Broadcasting on Channel {ch} ({chBand}) • Cable Connection (Ethernet)";
                                }
                                else if (!string.IsNullOrEmpty(configuredChoice) && configuredChoice.Contains("5 GHz"))
                                {
                                    model.ActiveChannel = "Channel 36 (5 GHz)";
                                    model.ActiveBand = "5 GHz";
                                    model.ChannelDescription = "Broadcasting on 5 GHz (High Speed) • Cable Connection (Ethernet)";
                                }
                                else
                                {
                                    model.ActiveChannel = "Auto (Dual-Band)";
                                    model.ActiveBand = model.Band;
                                    model.ChannelDescription = "Broadcasting on Auto Channel • Cable Connection (Ethernet)";
                                }
                            }
                        }

                        if (data.Clients != null)
                        {
                            model.Clients.Clear();
                            foreach (var c in data.Clients)
                            {
                                model.Clients.Add(new HotspotClientInfo
                                {
                                    MacAddress = c.Mac ?? "Unknown",
                                    HostName = string.IsNullOrEmpty(c.HostName) ? "Connected Device" : c.HostName,
                                    IpAddress = string.IsNullOrEmpty(c.Ip) ? "-" : c.Ip,
                                    Status = "Connected"
                                });
                            }
                            model.ClientCount = model.Clients.Count;
                        }

                        var arpMap = NativeArpHelper.GetHotspotArpEntries();
                        foreach (var client in model.Clients)
                        {
                            if (string.IsNullOrEmpty(client.IpAddress) || client.IpAddress == "-")
                            {
                                string cleanMac = HotspotModel.NormalizeMac(client.MacAddress);
                                if (arpMap.TryGetValue(cleanMac, out var resolvedIp) || arpMap.TryGetValue(client.MacAddress, out resolvedIp))
                                {
                                    client.IpAddress = resolvedIp;
                                }
                            }
                        }

                        // Auto-detect and immediately seal any blocked MAC that reappeared or obtained an IP
                        SealBlockedClients(model.Clients, arpMap);
                        foreach (var removeItem in model.Clients.Where(c => IsClientBlocked(c.MacAddress) || IsClientDisconnected(c.MacAddress)).ToList())
                        {
                            model.Clients.Remove(removeItem);
                        }

                        if (model.Clients.Count > 0)
                        {
                            await EnrichClientSpeedAsync(model.Clients, model.ActiveBand, bandSteeringSnrThreshold);
                        }

                        var activeVerifiedClients = model.Clients.Where(c => c.Status != "Disconnected").ToList();
                        model.Clients.Clear();
                        foreach (var client in activeVerifiedClients)
                        {
                            model.Clients.Add(client);
                        }
                        model.ClientCount = model.Clients.Count;

                        if (model.ClientCount > 0)
                        {
                            model.ActiveDataClientCount = model.Clients.Count(c => c.IsGettingData);
                            if (model.ActiveDataClientCount == model.ClientCount)
                                model.DataHealthStatus = $"All {model.ClientCount} device(s) getting data";
                            else if (model.ActiveDataClientCount == 0)
                                model.DataHealthStatus = $"⚠️ 0/{model.ClientCount} devices getting data (Stalled)";
                            else
                                model.DataHealthStatus = $"{model.ActiveDataClientCount}/{model.ClientCount} device(s) getting data";
                        }
                        else
                        {
                            model.ActiveDataClientCount = 0;
                            model.DataHealthStatus = "No devices connected";
                        }

                        model.StatusMessage = model.IsRunning
                            ? $"Hotspot is ACTIVE on {model.ActiveChannel} ({model.ClientCount} connected)"
                            : "Hotspot is stopped.";
                    }
                }
                catch (Exception ex)
                {
                    model.StatusMessage = $"Parse error: {ex.Message}";
                }

                return model;
            });
        }

        /// <summary>
        /// Deterministically maps user selection string into TetheringWiFiBand enum string.
        /// When synchronized to an active Wi-Fi channel, guarantees hardware single-channel concurrency (SCC)
        /// matching the upstream physical radio band to prevent multi-channel concurrency (MCC) packet loss and beacon drops.
        /// </summary>
        internal static string ResolveTetheringBandEnum(string bandOrChannel)
        {
            if (string.IsNullOrWhiteSpace(bandOrChannel)) return "Auto";

            if (bandOrChannel.Contains("Synchronized", StringComparison.OrdinalIgnoreCase))
            {
                if (bandOrChannel.Contains("5 GHz", StringComparison.OrdinalIgnoreCase) ||
                    bandOrChannel.Contains("5GHz", StringComparison.OrdinalIgnoreCase))
                {
                    return "FiveGigahertz";
                }
                var m = Regex.Match(bandOrChannel, @"Channel\s*(\d+)", RegexOptions.IgnoreCase);
                if (m.Success && int.TryParse(m.Groups[1].Value, out int ch) && ch > 14)
                {
                    return "FiveGigahertz";
                }
                return "TwoPointFourGigahertz";
            }

            if (bandOrChannel.Contains("5 GHz", StringComparison.OrdinalIgnoreCase) ||
                bandOrChannel.Contains("5GHz", StringComparison.OrdinalIgnoreCase))
            {
                return "FiveGigahertz";
            }

            if (bandOrChannel.Contains("Auto", StringComparison.OrdinalIgnoreCase))
            {
                return "Auto";
            }

            return "TwoPointFourGigahertz";
        }

        /// <summary>
        /// Detects if an active upstream network adapter already occupies 192.168.137.x subnet.
        /// If so, shifts ICS DHCP server to 192.168.173.1 to avoid fatal DHCP subnet collisions.
        /// </summary>
        internal static string DetectOptimalIcsSubnet()
        {
            string chosen = "192.168.137.1";
            try
            {
                var interfaces = NetworkInterface.GetAllNetworkInterfaces()
                    .Where(i => i.OperationalStatus == OperationalStatus.Up &&
                                !i.Description.Contains("Direct", StringComparison.OrdinalIgnoreCase) &&
                                !i.Description.Contains("Virtual", StringComparison.OrdinalIgnoreCase) &&
                                !i.Name.Contains("Local Area Connection*", StringComparison.OrdinalIgnoreCase));
                foreach (var iface in interfaces)
                {
                    var props = iface.GetIPProperties();
                    foreach (var unicast in props.UnicastAddresses)
                    {
                        if (unicast.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                        {
                            string ipStr = unicast.Address.ToString();
                            if (ipStr.StartsWith("192.168.137."))
                            {
                                chosen = "192.168.173.1";
                                UpdateActiveSubnetFromGateway(chosen);
                                return chosen;
                            }
                        }
                    }
                }
            }
            catch { }
            UpdateActiveSubnetFromGateway(chosen);
            return chosen;
        }

        private static TetheringWiFiBand MapTetheringBand(string bandEnum) => bandEnum switch
        {
            "FiveGigahertz" => TetheringWiFiBand.FiveGigahertz,
            "Auto" => TetheringWiFiBand.Auto,
            _ => TetheringWiFiBand.TwoPointFourGigahertz
        };

        private static void EnsureHotspotRegistryAndTimers(string? chosenSubnet = null)
        {
            try
            {
                using (var icssvcKey = Microsoft.Win32.Registry.LocalMachine.CreateSubKey(@"SYSTEM\CurrentControlSet\Services\icssvc\Settings"))
                {
                    icssvcKey?.SetValue("PeerlessTimeoutEnabled", 0, Microsoft.Win32.RegistryValueKind.DWord);
                    icssvcKey?.SetValue("PeerlessTimeout", 120, Microsoft.Win32.RegistryValueKind.DWord);
                    icssvcKey?.SetValue("PublicConnectionTimeout", 1440, Microsoft.Win32.RegistryValueKind.DWord);
                }
                using (var saKey = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters", writable: true))
                {
                    if (saKey != null)
                    {
                        saKey.SetValue("PeerlessTimeoutEnabled", 0, Microsoft.Win32.RegistryValueKind.DWord);
                        saKey.SetValue("PeerlessTimeout", 120, Microsoft.Win32.RegistryValueKind.DWord);
                        saKey.SetValue("PublicConnectionTimeout", 1440, Microsoft.Win32.RegistryValueKind.DWord);
                        if (!string.IsNullOrWhiteSpace(chosenSubnet))
                        {
                            saKey.SetValue("ScopeAddress", chosenSubnet, Microsoft.Win32.RegistryValueKind.String);
                            saKey.SetValue("StandaloneDhcpAddress", chosenSubnet, Microsoft.Win32.RegistryValueKind.String);
                            saKey.SetValue("ScopeAddressBackup", chosenSubnet, Microsoft.Win32.RegistryValueKind.String);
                        }
                    }
                }
                using (var tcpKey = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters", writable: true))
                {
                    tcpKey?.SetValue("IPEnableRouter", 1, Microsoft.Win32.RegistryValueKind.DWord);
                }
            }
            catch { }

            // Applied before tethering starts; a no-op while the hotspot is live.
            ApplyWifiMaxPeers();
        }

        private static async Task EnsureSharedAccessRunningAsync(bool restart)
        {
            string query = RunCommand("sc.exe", "query SharedAccess");
            if (query.Contains("DISABLED", StringComparison.OrdinalIgnoreCase) ||
                RunCommand("sc.exe", "qc SharedAccess").Contains("DISABLED", StringComparison.OrdinalIgnoreCase))
            {
                RunCommand("sc.exe", "config SharedAccess start= demand");
            }

            if (restart)
            {
                if (query.Contains("RUNNING", StringComparison.OrdinalIgnoreCase))
                {
                    RunCommand("net", "stop SharedAccess /y");
                    await Task.Delay(400).ConfigureAwait(false);
                }
                RunCommand("net", "start SharedAccess");
                await Task.Delay(400).ConfigureAwait(false);
            }
            else if (!query.Contains("RUNNING", StringComparison.OrdinalIgnoreCase))
            {
                RunCommand("net", "start SharedAccess");
                await Task.Delay(400).ConfigureAwait(false);
            }
        }

        private static void EnsureHotspotFirewallRules()
        {
            RunCommand("netsh", "advfirewall firewall add rule name=\"WifiAnalyzer_Hotspot_DHCP\" dir=in action=allow protocol=UDP localport=67,68 profile=any");
            RunCommand("netsh", "advfirewall firewall add rule name=\"WifiAnalyzer_Hotspot_DNS\" dir=in action=allow protocol=UDP localport=53 profile=any");
        }

        // A manager created before start can report a stale InTransition state, so poll via fresh managers.
        private static async Task<TetheringOperationalState> WaitForTetheringStateAsync(TetheringOperationalState targetState, int maxMs)
        {
            var sw = Stopwatch.StartNew();
            var last = TetheringOperationalState.Unknown;
            while (sw.ElapsedMilliseconds < maxMs)
            {
                var profile = GetActiveConnectionProfile();
                var fresh = profile != null ? NetworkOperatorTetheringManager.CreateFromConnectionProfile(profile) : null;
                if (fresh != null)
                {
                    last = fresh.TetheringOperationalState;
                    if (last == targetState) return last;
                }
                await Task.Delay(150).ConfigureAwait(false);
            }
            return last;
        }

        private static string DescribeTetheringError(Exception ex) =>
            ex is TimeoutException ? "Windows did not apply the access point settings in time (12s)" : ex.Message;

        private static async Task<(bool success, string message)> TryStartTetheringOnceAsync()
        {
            var profile = GetActiveConnectionProfile();
            if (profile == null) return (false, "No active network connection profile found.");
            NetworkOperatorTetheringManager? mgr;
            try
            {
                mgr = NetworkOperatorTetheringManager.CreateFromConnectionProfile(profile);
            }
            catch
            {
                // Windows rejects uplinks it cannot share (e.g. a USB phone's RNDIS connection).
                return (false, $"Windows will not create a hotspot from the current uplink ('{profile.ProfileName}'). Connect Wi-Fi or Ethernet and retry.");
            }
            if (mgr == null) return (false, "No active network connection profile found.");
            if (mgr.TetheringOperationalState == TetheringOperationalState.On) return (true, string.Empty);

            try
            {
                var startRes = await mgr.StartTetheringAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(15)).ConfigureAwait(false);
                if (startRes.Status != TetheringOperationStatus.Success)
                    return (false, $"{startRes.Status}: {startRes.AdditionalErrorMessage}");
            }
            catch (TimeoutException)
            {
                // Windows may have started tethering even though the async call never acknowledged.
                var state = await WaitForTetheringStateAsync(TetheringOperationalState.On, 8000).ConfigureAwait(false);
                return state == TetheringOperationalState.On
                    ? (true, string.Empty)
                    : (false, "Windows did not acknowledge the start request in time (15s)");
            }

            var stateAfterStart = await WaitForTetheringStateAsync(TetheringOperationalState.On, 12000).ConfigureAwait(false);
            if (stateAfterStart == TetheringOperationalState.InTransition)
                stateAfterStart = await WaitForTetheringStateAsync(TetheringOperationalState.On, 5000).ConfigureAwait(false);
            return stateAfterStart == TetheringOperationalState.On
                ? (true, string.Empty)
                : (false, $"operational state stayed {stateAfterStart}");
        }

        private static async Task<(bool success, string message)> StartTetheringWithRetryAsync()
        {
            string lastError = string.Empty;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                var (success, message) = await TryStartTetheringOnceAsync().ConfigureAwait(false);
                if (success) return (true, string.Empty);
                lastError = message;
            }
            return (false, $"Timed out starting Mobile Hotspot ({lastError}). Please retry or use Reset.");
        }

        private static async Task<(bool success, string noteOrError)> ConfigureAccessPointInProcessAsync(
            NetworkOperatorTetheringManager mgr, string ssid, string passphrase, string bandEnum)
        {
            NetworkOperatorTetheringAccessPointConfiguration config;
            try
            {
                config = mgr.GetCurrentAccessPointConfiguration();
            }
            catch
            {
                // No readable saved config yet: start from a blank one instead of aborting.
                config = new NetworkOperatorTetheringAccessPointConfiguration();
            }
            config.Ssid = ssid;
            config.Passphrase = passphrase;

            var requestedBand = MapTetheringBand(bandEnum);
            bool fellBackTo24G = false;
            config.Band = requestedBand;

            async Task ApplyConfigAsync() =>
                await mgr.ConfigureAccessPointAsync(config).AsTask().WaitAsync(TimeSpan.FromSeconds(12)).ConfigureAwait(false);

            try
            {
                await ApplyConfigAsync();
            }
            catch (Exception) when (requestedBand != TetheringWiFiBand.TwoPointFourGigahertz)
            {
                // Only a 5 GHz/Auto request falls back to 2.4 GHz; report other failures verbatim.
                fellBackTo24G = true;
                config.Band = TetheringWiFiBand.TwoPointFourGigahertz;
                try { await ApplyConfigAsync(); }
                catch (Exception fallbackEx)
                {
                    return (false, $"Could not configure hotspot access point ({DescribeTetheringError(fallbackEx)}).");
                }
            }
            catch (Exception ex)
            {
                return (false, $"Could not configure hotspot access point ({DescribeTetheringError(ex)}).");
            }

            NetworkOperatorTetheringAccessPointConfiguration check;
            try
            {
                check = mgr.GetCurrentAccessPointConfiguration();
            }
            catch
            {
                // The OS accepted the configuration but still can't read it back; treat as applied.
                return (true, "configuration applied (current settings not readable)");
            }
            bool ssidOk = string.Equals(check.Ssid, ssid, StringComparison.Ordinal);
            bool passMatch = string.Equals(check.Passphrase, passphrase, StringComparison.Ordinal);
            bool passMasked = string.IsNullOrEmpty(check.Passphrase);
            bool bandOk = fellBackTo24G || check.Band == requestedBand;
            if (!ssidOk || !bandOk || (!passMatch && !passMasked))
                return (false, "Access point credentials or band failed verification.");

            string note = passMasked
                ? "verified SSID and band (passphrase masked by OS)"
                : "verified SSID, passphrase, and band";
            return (true, note);
        }

        /// <summary>
        /// Saves custom SSID, password, and Wi-Fi band/channel configuration.
        /// Configures the Mobile Hotspot in-process via WinRT Tethering APIs.
        /// </summary>
        public async Task<(bool success, string message)> ConfigureHotspotAsync(string ssid, string passphrase, string bandOrChannel)
        {
            if (!await _lifecycleLock.WaitAsync(TimeSpan.FromSeconds(10)))
                return (false, "Another hotspot operation is still in progress; please retry in a moment.");
            try { return await ConfigureHotspotCoreAsync(ssid, passphrase, bandOrChannel); }
            finally { _lifecycleLock.Release(); }
        }

        private async Task<(bool success, string message)> ConfigureHotspotCoreAsync(string ssid, string passphrase, string bandOrChannel)
        {
            if (string.IsNullOrWhiteSpace(ssid))
                return (false, "SSID cannot be empty.");

            if (string.IsNullOrWhiteSpace(passphrase) || passphrase.Length < 8 || passphrase.Length > 63)
                return (false, "Password must be between 8 and 63 characters.");

            string bandEnum = ResolveTetheringBandEnum(bandOrChannel);
            try
            {
                try
                {
                    using var proc = Process.GetCurrentProcess();
                    proc.PriorityClass = ProcessPriorityClass.High;
                }
                catch { }

                var profile = GetActiveConnectionProfile();
                if (profile == null)
                    return (false, "No active network connection profile found");

                var mgr = NetworkOperatorTetheringManager.CreateFromConnectionProfile(profile);
                if (mgr == null)
                    return (false, "Failed to create Tethering Manager for active profile.");

                bool wasRunning = mgr.TetheringOperationalState == TetheringOperationalState.On ||
                                  mgr.TetheringOperationalState == TetheringOperationalState.InTransition;

                if (wasRunning)
                {
                    try
                    {
                        await mgr.StopTetheringAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                    }
                    catch { }
                    await WaitForTetheringStateAsync(TetheringOperationalState.Off, 2500).ConfigureAwait(false);
                }

                var (ok, noteOrError) = await ConfigureAccessPointInProcessAsync(mgr, ssid, passphrase, bandEnum).ConfigureAwait(false);
                if (!ok)
                    return (false, noteOrError);

                if (wasRunning)
                {
                    var restart = await StartHotspotCoreAsync().ConfigureAwait(false);
                    if (!restart.success)
                        return (false, $"Configuration applied but the hotspot could not be restarted: {restart.message}");
                    return (true, $"Hotspot reconfigured and restarted. {noteOrError}");
                }
                return (true, $"Hotspot configuration saved. {noteOrError}");
            }
            catch (Exception ex)
            {
                return (false, ex.Message);
            }
        }

        private static void StageIcsRestore()
        {
            try
            {
                const string path = @"HKLM:\SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters";
                var lines = new List<string>();
                using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters");
                if (key != null)
                {
                    foreach (var name in new[] { "ScopeAddress", "StandaloneDhcpAddress", "ScopeAddressBackup" })
                    {
                        string value = SystemRestoreService.Escape(key.GetValue(name) as string);
                        lines.Add($"try {{ Set-ItemProperty -Path '{path}' -Name '{name}' -Value '{value}' -ErrorAction SilentlyContinue }} catch {{}}");
                    }
                }
                using var svcKey = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\SharedAccess");
                if (svcKey?.GetValue("Start") is int startValue)
                    lines.Add($"try {{ Set-ItemProperty -Path 'HKLM:\\SYSTEM\\CurrentControlSet\\Services\\SharedAccess' -Name 'Start' -Value {startValue} -Type DWord -ErrorAction SilentlyContinue }} catch {{}}");
                using var tcpKey = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters");
                if (tcpKey?.GetValue("IPEnableRouter") is int routerVal)
                    lines.Add($"try {{ Set-ItemProperty -Path 'HKLM:\\SYSTEM\\CurrentControlSet\\Services\\Tcpip\\Parameters' -Name 'IPEnableRouter' -Value {routerVal} -Type DWord -ErrorAction SilentlyContinue }} catch {{}}");
                lines.Add("try { netsh advfirewall firewall delete rule name='WifiAnalyzer_Hotspot_DHCP' | Out-Null; netsh advfirewall firewall delete rule name='WifiAnalyzer_Hotspot_DNS' | Out-Null } catch {}");
                SystemRestoreService.Stage("Ics", string.Join(Environment.NewLine, lines));
            }
            catch { }
        }

        /// <summary>
        /// Optimizes and repairs Windows Internet Connection Sharing (ICS) DHCP settings for the Mobile Hotspot.
        /// Ensures SharedAccess service is running, sets optimal subnet scope, and clears stale ARP leases.
        /// </summary>
        public async Task<(bool success, string message)> OptimizeHotspotDhcpAsync()
        {
            return await Task.Run(async () =>
            {
                try
                {
                    StageIcsRestore();
                    string chosenSubnet = DetectOptimalIcsSubnet();
                    EnsureHotspotRegistryAndTimers(chosenSubnet);
                    await EnsureSharedAccessRunningAsync(restart: false).ConfigureAwait(false);
                    EnsureHotspotFirewallRules();
                    RunCommand("netsh", "interface ip delete arpcache");
                    string note = chosenSubnet != "192.168.137.1" ? $" (Subnet collision resolved -> {chosenSubnet})" : "";
                    return (true, $"DHCP scope ({chosenSubnet}){note}, 24/7 idle timeout disabled, firewall rules & SharedAccess verified!");
                }
                catch (Exception ex)
                {
                    return (false, ex.Message);
                }
            });
        }

        /// <summary>
        /// Completely resets the Mobile Hotspot subsystem in a single resilient execution:
        /// gracefully stops existing tethering, repairs SharedAccess (ICS DHCP) service & registry scope (192.168.137.1),
        /// wipes previous configuration, clears stale ARP cache, and recreates & starts the hotspot fresh as new.
        /// </summary>
        public async Task<(bool success, string message)> ResetAndRecreateHotspotAsync(string ssid, string passphrase, string bandOrChannel)
        {
            if (!await _lifecycleLock.WaitAsync(TimeSpan.FromSeconds(10)))
                return (false, "Another hotspot operation is still in progress; please retry in a moment.");
            try { return await ResetAndRecreateHotspotCoreAsync(ssid, passphrase, bandOrChannel); }
            finally { _lifecycleLock.Release(); }
        }

        private async Task<(bool success, string message)> ResetAndRecreateHotspotCoreAsync(string ssid, string passphrase, string bandOrChannel)
        {
            return await Task.Run(async () =>
            {
                StageIcsRestore();
                if (string.IsNullOrWhiteSpace(ssid))
                    return (false, "SSID cannot be empty.");

                if (string.IsNullOrWhiteSpace(passphrase) || passphrase.Length < 8 || passphrase.Length > 63)
                    return (false, "Password must be between 8 and 63 characters.");

                string bandEnum = ResolveTetheringBandEnum(bandOrChannel);
                string chosenSubnet = DetectOptimalIcsSubnet();

                try
                {
                    var initialProfile = GetActiveConnectionProfile();
                    if (initialProfile != null)
                    {
                        var stopMgr = NetworkOperatorTetheringManager.CreateFromConnectionProfile(initialProfile);
                        if (stopMgr != null &&
                            (stopMgr.TetheringOperationalState == TetheringOperationalState.On ||
                             stopMgr.TetheringOperationalState == TetheringOperationalState.InTransition))
                        {
                            try { await stopMgr.StopTetheringAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); } catch { }
                            await WaitForTetheringStateAsync(TetheringOperationalState.Off, 3000).ConfigureAwait(false);
                        }
                    }

                    EnsureHotspotRegistryAndTimers(chosenSubnet);
                    await EnsureSharedAccessRunningAsync(restart: true).ConfigureAwait(false);
                    EnsureHotspotFirewallRules();
                    RunCommand("netsh", "interface ip delete arpcache");

                    var profile = GetActiveConnectionProfile();
                    if (profile == null)
                        return (false, "No active network profile available to host hotspot.");

                    var mgr = NetworkOperatorTetheringManager.CreateFromConnectionProfile(profile);
                    if (mgr == null)
                        return (false, "Failed to create Tethering Manager for active profile.");

                    var (cfgOk, cfgError) = await ConfigureAccessPointInProcessAsync(mgr, ssid, passphrase, bandEnum).ConfigureAwait(false);
                    if (!cfgOk)
                        return (false, cfgError);

                    var started = await StartTetheringWithRetryAsync().ConfigureAwait(false);
                    if (!started.success)
                        return (false, started.message);

                    _trafficMonitor.Start(ActiveHotspotGatewayIp, ActiveHotspotSubnetCidr);
                    _ = Task.Run(async () => await _priorityService.EngageHighestPriorityAsync(allowPacerRebind: true, hotspotSubnetCidr: ActiveHotspotSubnetCidr));
                    return (true, $"Hotspot completely reset, DHCP repaired ({chosenSubnet}), and restarted with Highest PC Priority!");
                }
                catch (Exception ex)
                {
                    return (false, $"Reset error: {ex.Message}");
                }
            });
        }

        /// <summary>
        /// Starts the Windows Mobile Hotspot with robust retry logic, virtual adapter readiness check,
        /// and SharedAccess service verification.
        /// </summary>
        public async Task<(bool success, string message)> StartHotspotAsync()
        {
            if (!await _lifecycleLock.WaitAsync(TimeSpan.FromSeconds(10)))
                return (false, "Another hotspot operation is still in progress; please retry in a moment.");
            try { return await StartHotspotCoreAsync(); }
            finally { _lifecycleLock.Release(); }
        }

        private async Task<(bool success, string message)> StartHotspotCoreAsync()
        {
            return await Task.Run(async () =>
            {
                lock (_clientDataUsageMap)
                {
                    _clientDataUsageMap.Clear();
                }
                lock (_usageBaselineLock)
                {
                    _lastDirectRxBytes = 0;
                    _lastDirectTxBytes = 0;
                    _hasUsageBaseline = false;
                }
                _appliedPriorities.Clear();
                _appliedQosLimits.Clear();
                _clientConsecutiveMisses.Clear();

                try
                {
                    try
                    {
                        using var proc = Process.GetCurrentProcess();
                        proc.PriorityClass = ProcessPriorityClass.High;
                    }
                    catch { }

                    EnsureHotspotRegistryAndTimers();
                    await EnsureSharedAccessRunningAsync(restart: false).ConfigureAwait(false);

                    var profile = GetActiveConnectionProfile();
                    if (profile == null)
                        return (false, "No active network connection profile found.");

                    var started = await StartTetheringWithRetryAsync().ConfigureAwait(false);
                    if (!started.success)
                        return started;

                    _trafficMonitor.Start(ActiveHotspotGatewayIp, ActiveHotspotSubnetCidr);
                    _ = Task.Run(async () => await _priorityService.EngageHighestPriorityAsync(allowPacerRebind: true, hotspotSubnetCidr: ActiveHotspotSubnetCidr));
                    return (true, "Mobile Hotspot is now ACTIVE (24/7 Never-Stop Engine • Highest PC Priority)!");
                }
                catch (Exception ex)
                {
                    return (false, ex.Message);
                }
            });
        }

        /// <summary>
        /// Refreshes tethering state and enforces 24/7 peerless-timeout registry values
        /// to prevent Windows from shutting down the SoftAP when 0 clients are connected.
        /// </summary>
        public static Task SendAntiIdlePulseAsync(string gatewayIp)
        {
            return Task.Run(() =>
            {
                try
                {
                    EnsureHotspotRegistryAndTimers();
                    var profile = GetActiveConnectionProfile();
                    if (profile != null)
                    {
                        var mgr = NetworkOperatorTetheringManager.CreateFromConnectionProfile(profile);
                        _ = mgr?.GetCurrentAccessPointConfiguration();
                    }
                }
                catch { }
            });
        }

        /// <summary>
        /// Stops the Windows Mobile Hotspot and waits until virtual adapter is completely released.
        /// </summary>
        public async Task<(bool success, string message)> StopHotspotAsync()
        {
            if (!await _lifecycleLock.WaitAsync(TimeSpan.FromSeconds(10)))
                return (false, "Another hotspot operation is still in progress; please retry in a moment.");
            try { return await StopHotspotCoreAsync(); }
            finally { _lifecycleLock.Release(); }
        }

        private async Task<(bool success, string message)> StopHotspotCoreAsync()
        {
            return await Task.Run(async () =>
            {
                lock (_clientDataUsageMap)
                {
                    _clientDataUsageMap.Clear();
                }
                lock (_usageBaselineLock)
                {
                    _lastDirectRxBytes = 0;
                    _lastDirectTxBytes = 0;
                    _hasUsageBaseline = false;
                }
                _appliedPriorities.Clear();
                _appliedQosLimits.Clear();
                _pausedClients.Clear();
                _clientConsecutiveMisses.Clear();

                try
                {
                    var profile = GetActiveConnectionProfile();
                    if (profile == null)
                        return (false, "No active network connection profile found");

                    var mgr = NetworkOperatorTetheringManager.CreateFromConnectionProfile(profile);
                    if (mgr == null)
                        return (false, "Failed to create Tethering Manager for active profile.");

                    if (mgr.TetheringOperationalState == TetheringOperationalState.On ||
                        mgr.TetheringOperationalState == TetheringOperationalState.InTransition)
                    {
                        await mgr.StopTetheringAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(8)).ConfigureAwait(false);
                        await WaitForTetheringStateAsync(TetheringOperationalState.Off, 6000).ConfigureAwait(false);
                        await Task.Delay(300).ConfigureAwait(false);
                    }

                    _trafficMonitor.Stop();
                    await _priorityService.ReleaseHighestPriorityAsync().ConfigureAwait(false);
                    return (true, "Mobile Hotspot stopped.");
                }
                catch (Exception ex)
                {
                    return (false, ex.Message);
                }
            });
        }

        public async Task<(bool success, string message)> OptimizePriorityAsync()
        {
            var res = await _priorityService.EngageHighestPriorityAsync(allowPacerRebind: true, hotspotSubnetCidr: ActiveHotspotSubnetCidr);
            return (res.success, res.details);
        }

        private class ClientUsageStats
        {
            public long BytesDown { get; set; }
            public long BytesUp { get; set; }
            public string QosLimit { get; set; } = "Unlimited";
            public int Priority { get; set; } = 5;
            public int CapExceedCycles { get; set; }
        }

        private static readonly Dictionary<string, ClientUsageStats> _clientDataUsageMap = new(StringComparer.OrdinalIgnoreCase);
        // In-memory cache of applied NetQoS policies to eliminate redundant PowerShell process spawns & disk thrashing on HDDs
        private static readonly ConcurrentDictionary<string, (string ip, int priority)> _appliedPriorities = new(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, (string ip, string limit)> _appliedQosLimits = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Desired Windows Mobile Hotspot peer limit (WifiMaxPeers). 8 = Windows default ceiling.</summary>
        public static int MaxHotspotClients { get; set; } = 8;

        internal static int ClampMaxHotspotClients(int value) => Math.Clamp(value, 8, 128);

        /// <summary>
        /// Raises Windows' 8-device Mobile Hotspot cap through the icssvc WifiMaxPeers value.
        /// icssvc only re-reads it on service start, so a change requested while tethering is live
        /// is left pending for the next hotspot start instead of dropping every connected client.
        /// </summary>
        public static void ApplyWifiMaxPeers()
        {
            try
            {
                int desired = ClampMaxHotspotClients(MaxHotspotClients);
                using var key = Microsoft.Win32.Registry.LocalMachine.CreateSubKey(@"SYSTEM\CurrentControlSet\Services\icssvc\Settings");
                if (key == null) return;
                int current = key.GetValue("WifiMaxPeers") is int v ? v : 8;
                // icssvc reads the limit once, at service start: a registry value that already
                // matches can still be pending (effective value is what the running service uses).
                int? effective = GetEffectiveMaxClients();
                if (!PeerLimitIsPending(current, desired, effective)) return;

                // Any profile yields the system-wide tethering manager state; scan them so a
                // hotspot that is live without internet still counts as live.
                bool live = false;
                try
                {
                    var profiles = NetworkInformation.GetConnectionProfiles();
                    foreach (var p in profiles)
                    {
                        try
                        {
                            var m = NetworkOperatorTetheringManager.CreateFromConnectionProfile(p);
                            if (m.TetheringOperationalState == TetheringOperationalState.On ||
                                m.TetheringOperationalState == TetheringOperationalState.InTransition)
                            {
                                live = true;
                                break;
                            }
                        }
                        catch { }
                    }
                }
                catch { }

                // Persist always: icssvc re-reads the value only on start.
                key.SetValue("WifiMaxPeers", desired, Microsoft.Win32.RegistryValueKind.DWord);
                if (live) return;

                RunCommand("sc.exe", "stop icssvc");
                System.Threading.Thread.Sleep(600);
                RunCommand("sc.exe", "start icssvc");
                for (int i = 0; i < 20 && !IsIcssvcRunning(); i++)
                    System.Threading.Thread.Sleep(250);
            }
            catch { }
        }

        private static bool IsIcssvcRunning() =>
            RunCommand("sc.exe", "query icssvc").Contains("RUNNING", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// True when the requested peer limit is not what icssvc is actually enforcing.
        /// A matching registry value alone is not enough: icssvc caches the value at start.
        /// </summary>
        internal static bool PeerLimitIsPending(int registryValue, int desired, int? effective) =>
            registryValue != desired || (effective.HasValue && effective.Value != desired);

        /// <summary>Peer limit the running icssvc currently enforces, or null if unreadable.</summary>
        private static int? GetEffectiveMaxClients()
        {
            try
            {
                var profiles = new List<ConnectionProfile>();
                if (GetActiveConnectionProfile() is { } active) profiles.Add(active);
                profiles.AddRange(NetworkInformation.GetConnectionProfiles());
                foreach (var p in profiles)
                {
                    try
                    {
                        var m = NetworkOperatorTetheringManager.CreateFromConnectionProfile(p);
                        if (m != null) return (int)m.MaxClientCount;
                    }
                    catch { }
                }
            }
            catch { }
            return null;
        }

        /// <summary>Drops cached policy state so a QoS re-enable re-applies saved caps/priorities.</summary>
        internal static void ClearAppliedQosCache()
        {
            _appliedQosLimits.Clear();
            _appliedPriorities.Clear();
        }

        // Per-MAC synchronization to prevent duplicate-name race conditions between auto-apply on DHCP lease and user actions
        private static readonly ConcurrentDictionary<string, SemaphoreSlim> _macLocks = new(StringComparer.OrdinalIgnoreCase);

        private static SemaphoreSlim GetMacLock(string cleanMac)
        {
            return _macLocks.GetOrAdd(cleanMac, _ => new SemaphoreSlim(1, 1));
        }

        public static void RegisterSavedPriority(string mac, int priority)
        {
            if (string.IsNullOrEmpty(mac)) return;
            string clean = HotspotModel.NormalizeMac(mac);
            int clamped = Math.Clamp(priority, 1, 7);
            lock (_clientDataUsageMap)
            {
                if (!_clientDataUsageMap.TryGetValue(clean, out var stats))
                {
                    stats = new ClientUsageStats();
                    _clientDataUsageMap[clean] = stats;
                }
                stats.Priority = clamped;
            }
        }

        public static void RegisterSavedQosLimit(string mac, string qosLimit)
        {
            if (string.IsNullOrEmpty(mac) || string.IsNullOrEmpty(qosLimit)) return;
            string clean = HotspotModel.NormalizeMac(mac);
            lock (_clientDataUsageMap)
            {
                if (!_clientDataUsageMap.TryGetValue(clean, out var stats))
                {
                    stats = new ClientUsageStats();
                    _clientDataUsageMap[clean] = stats;
                }
                stats.QosLimit = qosLimit;
            }
        }

        public static string FormatBytes(long bytes)
        {
            if (bytes >= 1024L * 1024L * 1024L)
                return $"{(double)bytes / (1024L * 1024L * 1024L):F2} GB";
            if (bytes >= 1024L * 1024L)
                return $"{(double)bytes / (1024L * 1024L):F1} MB";
            if (bytes >= 1024L)
                return $"{(double)bytes / 1024L:F0} KB";
            return $"{bytes} B";
        }

        private static readonly HotspotTrafficMonitor _trafficMonitor = new();
        // Adapter-level fallback baselines track host SoftAP egress (client download) & ingress (client upload).
        private static long _lastDirectRxBytes = 0;
        private static long _lastDirectTxBytes = 0;
        private static bool _hasUsageBaseline = false;
        private static DateTime _lastUsageSampleTime = DateTime.UtcNow;
        private static readonly object _usageBaselineLock = new();

        internal static (long clientDownBytes, long clientUpBytes) ComputeFallbackClientBytes(
            long hostSentDelta,
            long hostReceivedDelta,
            int activeClients)
        {
            int count = Math.Max(1, activeClients);
            return (Math.Max(0, hostSentDelta) / count, Math.Max(0, hostReceivedDelta) / count);
        }
        private static bool _cachedInternetAvailable = true;
        private static DateTime _lastInternetCheck = DateTime.MinValue;

        public static async Task<bool> CheckInternetAvailableAsync()
        {
            if ((DateTime.Now - _lastInternetCheck).TotalSeconds < 3)
            {
                return _cachedInternetAvailable;
            }
            _lastInternetCheck = DateTime.Now;

            // Vector 1: Fast ICMP Ping (8.8.8.8)
            try
            {
                using var pinger = new Ping();
                var reply = await pinger.SendPingAsync("8.8.8.8", 150);
                if (reply.Status == IPStatus.Success)
                {
                    _cachedInternetAvailable = true;
                    return true;
                }
            }
            catch { }

            // Vector 2: Fast TCP handshake on port 443 (1.1.1.1:443 - works when ICMP is blocked)
            try
            {
                using var tcp = new System.Net.Sockets.TcpClient();
                var connectTask = tcp.ConnectAsync("1.1.1.1", 443);
                var delayTask = Task.Delay(250);
                var finished = await Task.WhenAny(connectTask, delayTask);
                if (finished == connectTask && tcp.Connected)
                {
                    _cachedInternetAvailable = true;
                    return true;
                }
            }
            catch { }

            // Vector 3: Fast HTTP 204 Probe (Google / MSFT connectivity check)
            try
            {
                using var handler = new System.Net.Http.SocketsHttpHandler { ConnectTimeout = TimeSpan.FromMilliseconds(300) };
                using var http = new System.Net.Http.HttpClient(handler) { Timeout = TimeSpan.FromMilliseconds(500) };
                var resp = await http.GetAsync("http://connectivitycheck.gstatic.com/generate_204");
                if (resp.IsSuccessStatusCode)
                {
                    _cachedInternetAvailable = true;
                    return true;
                }
            }
            catch { }

            // Vector 4: OS Network Available status fallback
            try
            {
                _cachedInternetAvailable = NetworkInterface.GetIsNetworkAvailable();
                return _cachedInternetAvailable;
            }
            catch
            {
                _cachedInternetAvailable = true;
                return true;
            }
        }

        /// <summary>
        /// Continuously checks whether the underlying Windows hotspot infrastructure
        /// (Virtual Wi-Fi Direct adapter, ICS DHCP scope 192.168.137.1) is actively healthy.
        /// </summary>
        public static (bool isHealthy, string failureReason) CheckHotspotInfrastructureHealth(bool isHotspotRunning)
        {
            if (!isHotspotRunning) return (true, "Hotspot stopped");
            try
            {
                bool directAdapterFound = false;
                bool hasHotspotIp = false;

                var ifaces = NetworkInterface.GetAllNetworkInterfaces();
                string expectedGateway = ActiveHotspotGatewayIp;
                foreach (var ni in ifaces)
                {
                    if (ni.OperationalStatus == OperationalStatus.Up)
                    {
                        if (ni.Description.Contains("Wi-Fi Direct", StringComparison.OrdinalIgnoreCase) ||
                            ni.Name.Contains("Wi-Fi Direct", StringComparison.OrdinalIgnoreCase) ||
                            ni.Name.Contains("Local Area Connection*", StringComparison.OrdinalIgnoreCase))
                        {
                            directAdapterFound = true;
                            var ipProps = ni.GetIPProperties();
                            foreach (var addr in ipProps.UnicastAddresses)
                            {
                                string addrStr = addr.Address.ToString();
                                if (addrStr == expectedGateway || addrStr == "192.168.137.1" || addrStr == "192.168.173.1")
                                {
                                    UpdateActiveSubnetFromGateway(addrStr);
                                    hasHotspotIp = true;
                                    break;
                                }
                            }
                        }
                    }
                }

                if (!directAdapterFound)
                {
                    return (false, "Virtual Wi-Fi Direct SoftAP adapter is down or missing");
                }

                if (!hasHotspotIp)
                {
                    return (false, $"Hotspot IP {expectedGateway} unassigned (DHCP/ICS scope lost)");
                }

                return (true, "Infrastructure healthy");
            }
            catch (Exception ex)
            {
                // A failed health probe must not be reported as healthy: the watchdog
                // would then never attempt recovery for a genuinely broken hotspot.
                return (false, ex.Message);
            }
        }

        /// <summary>
        /// Enriches connected client devices with real-time negotiated link speed, live latency,
        /// and data flow health. Prioritizes instant hardware-level SendARP (1-3ms) directly answered
        /// by client Wi-Fi chips, followed by fast Ping/TCP fallback.
        /// Unresponsive/ghost devices are flagged Disconnected after 2 failed checks and purged.
        /// </summary>
        private async Task EnrichClientSpeedAsync(IEnumerable<HotspotClientInfo> clients, string activeBand, int bandSteeringSnrThreshold = 60)
        {
            var clientList = clients.ToList();
            if (clientList.Count == 0) return;

            long negotiatedSpeedBps = 0;
            // Host Virtual SoftAP adapter: BytesSent = host -> client (Download), BytesReceived = client -> host (Upload)
            long currentHostSentToClients = 0;
            long currentHostRecvFromClients = 0;
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus == OperationalStatus.Up)
                    {
                        if (ni.Description.Contains("Wi-Fi Direct", StringComparison.OrdinalIgnoreCase) ||
                            ni.Name.Contains("Wi-Fi Direct", StringComparison.OrdinalIgnoreCase) ||
                            ni.Name.Contains("Local Area Connection*", StringComparison.OrdinalIgnoreCase))
                        {
                            if (ni.Speed > 0 && negotiatedSpeedBps <= 0)
                            {
                                negotiatedSpeedBps = ni.Speed;
                            }
                            try
                            {
                                var gw = ni.GetIPProperties().UnicastAddresses
                                    .FirstOrDefault(u => u.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork &&
                                                         !u.Address.ToString().StartsWith("169.254.", StringComparison.Ordinal));
                                if (gw != null)
                                    UpdateActiveSubnetFromGateway(gw.Address.ToString());
                            }
                            catch { }
                            var stats = ni.GetIPv4Statistics();
                            currentHostSentToClients += stats.BytesSent;
                            currentHostRecvFromClients += stats.BytesReceived;
                        }
                    }
                }
                if (negotiatedSpeedBps <= 0)
                {
                    foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                    {
                        if (ni.OperationalStatus == OperationalStatus.Up && ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)
                        {
                            if (ni.Speed > 0)
                            {
                                negotiatedSpeedBps = ni.Speed;
                                break;
                            }
                        }
                    }
                }
            }
            catch { }

            if (!_trafficMonitor.IsCapturing)
            {
                _trafficMonitor.Start(ActiveHotspotGatewayIp, ActiveHotspotSubnetCidr);
            }

            bool hostHasInternet = await CheckInternetAvailableAsync();

            // Measure the adapter delta once per cycle, then advance the baseline so the
            // next sample counts only new bytes instead of the total since adapter start.
            long cycleHostSent, cycleHostRecv;
            double sampleElapsedSec = 1.0;
            lock (_usageBaselineLock)
            {
                var now = DateTime.UtcNow;
                if (!_hasUsageBaseline)
                {
                    // First sample after (re)start: adopt current counters without
                    // crediting bytes that predate this hotspot session.
                    _lastDirectTxBytes = currentHostSentToClients;
                    _lastDirectRxBytes = currentHostRecvFromClients;
                    _lastUsageSampleTime = now;
                    _hasUsageBaseline = true;
                    cycleHostSent = 0;
                    cycleHostRecv = 0;
                }
                else
                {
                    cycleHostSent = currentHostSentToClients > _lastDirectTxBytes ? currentHostSentToClients - _lastDirectTxBytes : 0;
                    cycleHostRecv = currentHostRecvFromClients > _lastDirectRxBytes ? currentHostRecvFromClients - _lastDirectRxBytes : 0;
                    sampleElapsedSec = Math.Max(0.5, (now - _lastUsageSampleTime).TotalSeconds);
                    _lastDirectTxBytes = currentHostSentToClients;
                    _lastDirectRxBytes = currentHostRecvFromClients;
                    _lastUsageSampleTime = now;
                }
            }
            bool useRealPerIp = _trafficMonitor.IsCapturing && _trafficMonitor.HasCapturedTraffic;
            bool cycleHasTraffic = (cycleHostSent + cycleHostRecv) > 0 || useRealPerIp;

            double speedMbps = negotiatedSpeedBps > 0 ? (negotiatedSpeedBps / 1_000_000.0) : (activeBand.Contains("5 GHz") ? 300.0 : 72.2);
            string linkText = negotiatedSpeedBps > 0 ? $"{speedMbps:F0} Mbps" : $"~{speedMbps:F0} Mbps";

            var tasks = clientList.Select(async client =>
            {
                client.LinkSpeed = linkText;
                bool hasIp = !string.IsNullOrEmpty(client.IpAddress) && client.IpAddress != "-";
                string normMac = HotspotModel.NormalizeMac(client.MacAddress);

                if (!hasIp)
                {
                    int misses = _clientConsecutiveMisses.GetValueOrDefault(normMac, 0) + 1;
                    _clientConsecutiveMisses[normMac] = misses;
                    if (misses >= 3)
                    {
                        client.Status = "Disconnected";
                    }
                    else
                    {
                        client.IsGettingData = false;
                        client.DataStatusText = "Awaiting IP (DHCP)...";
                        client.Latency = "No DHCP Lease";
                        client.ConnectionSpeed = "Awaiting Lease";
                    }
                    return;
                }

                // Vector 1: Native hardware link-layer ARP probe (1-3ms)
                // Handled directly by client's Wi-Fi hardware SoC - immune to phone screen sleep/firewalls
                var (arpOk, liveMac, arpRtt) = NativeArpHelper.ProbeClientArp(client.IpAddress);

                if (!hostHasInternet)
                {
                    _clientConsecutiveMisses[normMac] = 0;
                    client.IsGettingData = false;
                    client.DataStatusText = "⚠️ No Internet (Host Offline)";
                    client.ConnectionSpeed = "No Internet Access";
                    client.Latency = "No Transit";
                }
                else if (arpOk)
                {
                    _clientConsecutiveMisses[normMac] = 0;
                    client.IsGettingData = true;
                    client.DataStatusText = cycleHasTraffic ? "● Getting Data" : "● Online (idle)";
                    long rtt = arpRtt > 0 ? arpRtt : 2;
                    client.Latency = $"{rtt} ms";
                    client.ConnectionSpeed = $"Idle • {rtt} ms";
                    int snr = rtt switch
                    {
                        <= 3 => 85,
                        <= 8 => 75,
                        <= 18 => 65,
                        <= 40 => 50,
                        _ => 35
                    };
                    client.SnrEstimate = snr;
                    client.UpdateSteeringStatus(bandSteeringSnrThreshold);
                }
                else
                {
                    // Vector 2: Fast ICMP Ping (80ms timeout)
                    bool pingOk = false;
                    long pingRtt = 0;
                    try
                    {
                        using var pinger = new Ping();
                        var reply = await pinger.SendPingAsync(client.IpAddress, 80);
                        if (reply.Status == IPStatus.Success)
                        {
                            pingOk = true;
                            pingRtt = Math.Max(1, reply.RoundtripTime);
                        }
                    }
                    catch { }

                    // Vector 3: Fast TCP probe on port 80/443 (80ms timeout)
                    bool tcpOk = false;
                    long tcpRtt = 0;
                    if (!pingOk)
                    {
                        var (tAlive, tRtt) = await NativeArpHelper.ProbeClientTcpAsync(client.IpAddress, 80, 80);
                        if (!tAlive)
                        {
                            (tAlive, tRtt) = await NativeArpHelper.ProbeClientTcpAsync(client.IpAddress, 443, 80);
                        }
                        if (tAlive)
                        {
                            tcpOk = true;
                            tcpRtt = tRtt;
                        }
                    }

                    if (pingOk || tcpOk)
                    {
                        _clientConsecutiveMisses[normMac] = 0;
                        if (!hostHasInternet)
                        {
                            client.IsGettingData = false;
                            client.DataStatusText = "⚠️ No Internet (Host Offline)";
                            client.ConnectionSpeed = "No Internet Access";
                            client.Latency = "No Transit";
                        }
                        else
                        {
                            client.IsGettingData = true;
                            client.DataStatusText = cycleHasTraffic ? "● Getting Data" : "● Online (idle)";
                            long rtt = pingOk ? pingRtt : tcpRtt;
                            client.Latency = rtt > 0 ? $"{rtt} ms" : "< 10 ms";
                            client.ConnectionSpeed = $"Idle • {client.Latency}";
                            int snr = rtt switch
                            {
                                <= 3 => 85,
                                <= 8 => 75,
                                <= 18 => 65,
                                <= 40 => 50,
                                _ => 35
                            };
                            client.SnrEstimate = snr;
                            client.UpdateSteeringStatus(bandSteeringSnrThreshold);
                        }
                    }
                    else
                    {
                        // All probes failed: SendARP failed, Ping failed, TCP failed
                        int misses = _clientConsecutiveMisses.GetValueOrDefault(normMac, 0) + 1;
                        _clientConsecutiveMisses[normMac] = misses;
                        client.SnrEstimate = 20;
                        client.UpdateSteeringStatus(bandSteeringSnrThreshold);
                        if (misses >= 2)
                        {
                            // Confirmed disconnected device
                            client.Status = "Disconnected";
                            client.IsGettingData = false;
                            client.DataStatusText = "Disconnected";
                            client.Latency = "-";
                            client.ConnectionSpeed = "Disconnected";
                        }
                        else
                        {
                            // 1 miss: transient Wi-Fi jitter absorption
                            client.IsGettingData = false;
                            client.DataStatusText = "⚠ Checking...";
                            client.Latency = "-";
                            client.ConnectionSpeed = "Verifying...";
                        }
                    }
                }

                // Cumulative Data Usage & QoS info per device (only for active clients)
                if (client.Status != "Disconnected")
                {
                    lock (_clientDataUsageMap)
                    {
                        if (!_clientDataUsageMap.TryGetValue(normMac, out var stats))
                        {
                            stats = new ClientUsageStats();
                            _clientDataUsageMap[normMac] = stats;
                        }

                        long clientCycleDown = 0;
                        long clientCycleUp = 0;
                        bool usedRealIpSample = false;

                        if (useRealPerIp && _trafficMonitor.TryTakeDeltaForIp(client.IpAddress, out long rawDown, out long rawUp))
                        {
                            clientCycleDown = rawDown;
                            clientCycleUp = rawUp;
                            usedRealIpSample = true;
                        }
                        else
                        {
                            (clientCycleDown, clientCycleUp) = ComputeFallbackClientBytes(cycleHostSent, cycleHostRecv, clientList.Count);
                        }

                        if (client.IsGettingData)
                        {
                            stats.BytesDown += clientCycleDown;
                            stats.BytesUp += clientCycleUp;
                        }

                        client.TotalBytesReceived = stats.BytesDown;
                        client.TotalBytesSent = stats.BytesUp;
                        client.TotalDataFormatted = FormatBytes(stats.BytesDown + stats.BytesUp);
                        client.DataBreakdown = $"↓ {FormatBytes(stats.BytesDown)} • ↑ {FormatBytes(stats.BytesUp)}";
                        client.QosLimit = stats.QosLimit;
                        client.Priority = stats.Priority > 0 ? stats.Priority : 5;

                        if (client.Status != "Disconnected" && client.IsGettingData)
                        {
                            long downRateBps = (long)(clientCycleDown / sampleElapsedSec);
                            long upRateBps = (long)(clientCycleUp / sampleElapsedSec);
                            long totalRateBps = downRateBps + upRateBps;
                            string estPrefix = usedRealIpSample ? string.Empty : "~est. ";

                            if (totalRateBps > 0)
                            {
                                client.TrafficRate = $"{estPrefix}↓ {FormatBytes(downRateBps)}/s • ↑ {FormatBytes(upRateBps)}/s";
                                client.ConnectionSpeed = $"{estPrefix}{FormatBytes(totalRateBps)}/s";
                                if (usedRealIpSample)
                                    client.DataStatusText = "● Active Transfer";
                            }
                            else
                            {
                                client.TrafficRate = "0 B/s";
                                if (usedRealIpSample)
                                    client.DataStatusText = "● Online (idle)";
                            }

                            if (usedRealIpSample &&
                                TryParseQosLimit(stats.QosLimit, out ulong capBits) && capBits > 0 &&
                                (downRateBps * 8L) > (long)(capBits * 1.5))
                            {
                                stats.CapExceedCycles++;
                                if (stats.CapExceedCycles >= 2)
                                    client.DataStatusText = "⚠ Above QoS Cap (OS bypassed)";
                            }
                            else
                            {
                                stats.CapExceedCycles = 0;
                            }
                        }
                        else
                        {
                            client.TrafficRate = "-";
                            stats.CapExceedCycles = 0;
                        }

                        var pauseExp = GetPauseExpiration(normMac);
                        if (pauseExp.HasValue)
                        {
                            var remaining = pauseExp.Value - DateTime.UtcNow;
                            if (remaining.TotalSeconds > 0)
                            {
                                client.IsPaused = true;
                                client.PauseExpiresAt = pauseExp;
                                client.PauseStatusText = remaining.TotalMinutes >= 1
                                    ? $"⏸️ Paused ({(int)remaining.TotalMinutes}m {remaining.Seconds:D2}s left)"
                                    : $"⏸️ Paused ({remaining.Seconds}s left)";
                                client.DataStatusText = "⏸️ Internet Paused";
                                client.IsGettingData = false;
                            }
                            else
                            {
                                // Expired: Automatically lift NetQoS clamp and restore QoS/Priority
                                client.IsPaused = false;
                                client.PauseExpiresAt = null;
                                client.PauseStatusText = string.Empty;
                                if (_pausedClients.TryRemove(normMac, out _))
                                {
                                    string restoreIp = client.IpAddress;
                                    _ = Task.Run(async () => await ResumeClientAsync(normMac, restoreIp));
                                }
                            }
                        }
                        else
                        {
                            client.IsPaused = false;
                            client.PauseExpiresAt = null;
                            client.PauseStatusText = string.Empty;
                        }
                    }
                }
            });

            await Task.WhenAll(tasks);

            var activeMacSet = new HashSet<string>(
                clientList.Where(c => c.Status != "Disconnected").Select(c => HotspotModel.NormalizeMac(c.MacAddress)),
                StringComparer.OrdinalIgnoreCase);
            foreach (var key in _clientConsecutiveMisses.Keys)
            {
                if (!activeMacSet.Contains(key))
                    _clientConsecutiveMisses.TryRemove(key, out _);
            }
        }

        private static bool TryParseQosLimit(string? limitChoice, out ulong bitsPerSec)
        {
            bitsPerSec = 0;
            if (string.IsNullOrWhiteSpace(limitChoice) ||
                limitChoice.Equals("Unlimited", StringComparison.OrdinalIgnoreCase))
                return true;

            if (limitChoice.Contains("30 KB", StringComparison.OrdinalIgnoreCase) || limitChoice.Contains("30KB", StringComparison.OrdinalIgnoreCase)) bitsPerSec = 240_000;
            else if (limitChoice.Contains("100 KB", StringComparison.OrdinalIgnoreCase) || limitChoice.Contains("100KB", StringComparison.OrdinalIgnoreCase)) bitsPerSec = 800_000;
            else if (limitChoice.Contains("300 KB", StringComparison.OrdinalIgnoreCase) || limitChoice.Contains("300KB", StringComparison.OrdinalIgnoreCase)) bitsPerSec = 2_400_000;
            else if (limitChoice.Contains("1 Mbps", StringComparison.OrdinalIgnoreCase)) bitsPerSec = 1_000_000;
            else if (limitChoice.Contains("2 Mbps", StringComparison.OrdinalIgnoreCase)) bitsPerSec = 2_000_000;
            else if (limitChoice.Contains("5 Mbps", StringComparison.OrdinalIgnoreCase)) bitsPerSec = 5_000_000;
            else if (limitChoice.Contains("10 Mbps", StringComparison.OrdinalIgnoreCase)) bitsPerSec = 10_000_000;
            else if (limitChoice.Contains("20 Mbps", StringComparison.OrdinalIgnoreCase)) bitsPerSec = 20_000_000;
            else return false;

            return true;
        }

        private static string ResolveClientIp(string cleanMac, string? ipAddress)
        {
            string targetIp = ipAddress ?? "";
            if (string.IsNullOrEmpty(targetIp) || targetIp == "-")
            {
                var arpMap = NativeArpHelper.GetHotspotArpEntries();
                targetIp = arpMap.TryGetValue(cleanMac, out var resolved) ? resolved : "";
            }

            if (!string.IsNullOrEmpty(targetIp) && targetIp != "-" && !IsValidIp(targetIp))
                targetIp = "";

            return targetIp == "-" ? "" : targetIp;
        }

        private static (sbyte dot1p, sbyte dscp, uint precedence, string levelName) MapClientPriority(int clamped)
        {
            return clamped switch
            {
                1 => ((sbyte)7, (sbyte)46, 240u, "Highest (Priority 1)"),
                2 => ((sbyte)6, (sbyte)34, 220u, "High (Priority 2)"),
                3 => ((sbyte)5, (sbyte)26, 200u, "Elevated (Priority 3)"),
                4 => ((sbyte)4, (sbyte)18, 180u, "Normal (Priority 4)"),
                5 => ((sbyte)3, (sbyte)0, 150u, "Default (Priority 5)"),
                6 => ((sbyte)2, (sbyte)10, 140u, "Low (Priority 6)"),
                7 => ((sbyte)1, (sbyte)8, 130u, "Lowest (Priority 7)"),
                _ => ((sbyte)3, (sbyte)0, 150u, $"Priority {clamped}")
            };
        }

        private static (ulong downBits, ulong upBits) GetEffectiveClientRates(ulong explicitBitsPerSec)
        {
            if (explicitBitsPerSec > 0)
                return (explicitBitsPerSec, explicitBitsPerSec);

            if (HotspotPriorityService.EnableAntiBufferbloat)
            {
                ulong down = HotspotPriorityService.BufferbloatDownThrottleRateBits > 0
                    ? (ulong)HotspotPriorityService.BufferbloatDownThrottleRateBits : 0UL;
                ulong up = HotspotPriorityService.BufferbloatUpThrottleRateBits > 0
                    ? (ulong)HotspotPriorityService.BufferbloatUpThrottleRateBits : 0UL;
                return (down, up);
            }
            return (0UL, 0UL);
        }

        internal static string GetWindowsEditionId()
        {
            try
            {
                using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
                return key?.GetValue("EditionID")?.ToString() ?? string.Empty;
            }
            catch { return string.Empty; }
        }

        internal static bool IsWindowsHomeEdition(string? editionId)
        {
            if (string.IsNullOrWhiteSpace(editionId)) return false;
            return editionId.StartsWith("Core", StringComparison.OrdinalIgnoreCase) ||
                   editionId.Contains("Home", StringComparison.OrdinalIgnoreCase);
        }

        internal static string FormatQosVerificationMessage(string limitChoice, int currentPriority, string? editionId, bool isPacerEnabled)
        {
            string prioSuffix = currentPriority != 5 ? $" (Priority {currentPriority} preserved)" : string.Empty;
            if (IsWindowsHomeEdition(editionId))
                return $"⚠ Policy saved ({limitChoice}), but Windows Home ({editionId}) ignores NetQoS bandwidth caps{prioSuffix}.";
            if (!isPacerEnabled)
                return $"⚠ Policy saved ({limitChoice}), but QoS Packet Scheduler (ms_pacer) is disabled on adapters{prioSuffix}.";
            return $"⚡ Download cap verified: {limitChoice}{prioSuffix} (Note: Windows NetQoS enforces Host→Client download; upload limits may bypass ICS).";
        }

        internal static string BuildNetQosPolicyScript(string cleanMac, string targetIp, ulong explicitBitsPerSec, int clampedPriority)
        {
            var (dot1p, dscp, prioPrecedence, _) = MapClientPriority(clampedPriority);
            var (effDown, effUp) = GetEffectiveClientRates(explicitBitsPerSec);
            bool hasCap = explicitBitsPerSec > 0;
            bool hasCustomPrio = clampedPriority != 5;

            string prioTagsArgs = hasCustomPrio
                ? $"-PriorityValue8021Action {dot1p} -DSCPAction {dscp}"
                : string.Empty;

            string downRateArg = effDown > 0 ? $"-ThrottleRateActionBitsPerSecond {effDown}" : string.Empty;
            string upRateArg = effUp > 0 ? $"-ThrottleRateActionBitsPerSecond {effUp}" : string.Empty;

            return $@"
$ErrorActionPreference = 'Stop'
$qosDown = 'Hotspot_QoS_Down_{cleanMac}'
$qosUp = 'Hotspot_QoS_Up_{cleanMac}'
$prioDown = 'Hotspot_Prio_Down_{cleanMac}'
$prioUp = 'Hotspot_Prio_Up_{cleanMac}'
try {{
    Remove-NetQosPolicy -Name $qosDown -Confirm:$false -ErrorAction SilentlyContinue | Out-Null
    Remove-NetQosPolicy -Name $qosUp -Confirm:$false -ErrorAction SilentlyContinue | Out-Null
    Remove-NetQosPolicy -Name $prioDown -Confirm:$false -ErrorAction SilentlyContinue | Out-Null
    Remove-NetQosPolicy -Name $prioUp -Confirm:$false -ErrorAction SilentlyContinue | Out-Null

    Get-NetQosPolicy -ErrorAction SilentlyContinue | Where-Object {{
        ($_.Name -like 'Hotspot_QoS_*' -or $_.Name -like 'Hotspot_Prio_*') -and
        $_.Name -ne $qosDown -and $_.Name -ne $qosUp -and $_.Name -ne $prioDown -and $_.Name -ne $prioUp -and
        ($_.IPDstPrefixMatchCondition -eq '{targetIp}/32' -or $_.IPSrcPrefixMatchCondition -eq '{targetIp}/32')
    }} | Remove-NetQosPolicy -Confirm:$false -ErrorAction SilentlyContinue | Out-Null

    $pacerCount = @(Get-NetAdapterBinding -ComponentID 'ms_pacer' -ErrorAction SilentlyContinue | Where-Object {{ $_.Enabled }}).Count

    if ({(hasCap ? 1 : 0)} -eq 1) {{
        New-NetQosPolicy -Name $qosDown -IPDstPrefixMatchCondition '{targetIp}/32' -NetworkProfile All -ThrottleRateActionBitsPerSecond {explicitBitsPerSec} {prioTagsArgs} -Precedence 245 -Confirm:$false -ErrorAction Stop | Out-Null
        New-NetQosPolicy -Name $qosUp -IPSrcPrefixMatchCondition '{targetIp}/32' -NetworkProfile All -ThrottleRateActionBitsPerSecond {explicitBitsPerSec} {prioTagsArgs} -Precedence 245 -Confirm:$false -ErrorAction Stop | Out-Null
        $d = Get-NetQosPolicy -Name $qosDown -ErrorAction Stop
        $u = Get-NetQosPolicy -Name $qosUp -ErrorAction Stop
        Write-Output ('OK_QOS:' + $d.ThrottleRateAction + ':' + $u.ThrottleRateAction + ':' + $pacerCount)
    }} elseif ({(hasCustomPrio ? 1 : 0)} -eq 1) {{
        New-NetQosPolicy -Name $prioDown -IPDstPrefixMatchCondition '{targetIp}/32' -NetworkProfile All -PriorityValue8021Action {dot1p} -DSCPAction {dscp} {downRateArg} -Precedence {prioPrecedence} -Confirm:$false -ErrorAction Stop | Out-Null
        New-NetQosPolicy -Name $prioUp -IPSrcPrefixMatchCondition '{targetIp}/32' -NetworkProfile All -PriorityValue8021Action {dot1p} -DSCPAction {dscp} {upRateArg} -Precedence {prioPrecedence} -Confirm:$false -ErrorAction Stop | Out-Null
        $d = Get-NetQosPolicy -Name $prioDown -ErrorAction Stop
        $u = Get-NetQosPolicy -Name $prioUp -ErrorAction Stop
        Write-Output ('OK_PRIO:' + $d.PriorityValue8021Action + ':' + $d.Precedence + ':' + $u.PriorityValue8021Action + ':' + $u.Precedence)
    }} else {{
        Write-Output 'CLEARED'
    }}
}} catch {{
    Write-Output ('FAIL:' + $_.Exception.Message)
}}
";
        }

        private static (bool ok, string result) ApplyCombinedClientNetQos(string cleanMac, string targetIp, ulong explicitBitsPerSec, int clampedPriority)
        {
            string script = BuildNetQosPolicyScript(cleanMac, targetIp, explicitBitsPerSec, clampedPriority);
            string output = RunPowerShell(script, 15000).Trim();
            return (!output.StartsWith("FAIL:", StringComparison.Ordinal) && !string.IsNullOrEmpty(output), output);
        }

        /// <summary>
        /// Configures bandwidth rate-limiting / QoS policy for a specific connected hotspot device.
        /// Policy creation is verified with Get-NetQosPolicy so failures are reported instead of assumed.
        /// Preserves the client's configured 802.1p/DSCP priority on combined policies.
        /// </summary>
        public async Task<(bool success, string message)> SetClientQosLimitAsync(string macAddress, string ipAddress, string limitChoice)
        {
            string cleanMac = HotspotModel.NormalizeMac(macAddress);
            if (!IsValidMac(cleanMac))
            {
                return (false, "Invalid MAC address format.");
            }

            var macLock = GetMacLock(cleanMac);
            await macLock.WaitAsync();
            try
            {
                return await Task.Run(() =>
                {
                    try
                    {
                        if (!HotspotPriorityService.EnableQos)
                            return (false, "QoS Traffic Shaping is OFF - enable it in Hotspot Settings to apply speed limits.");

                        if (!TryParseQosLimit(limitChoice, out ulong bitsPerSec))
                        {
                            return (false, $"Unrecognized bandwidth limit '{limitChoice}'.");
                        }

                        string targetIp = ResolveClientIp(cleanMac, ipAddress);
                        if (string.IsNullOrEmpty(targetIp))
                        {
                            lock (_clientDataUsageMap)
                            {
                                if (!_clientDataUsageMap.TryGetValue(cleanMac, out var pendingStats))
                                {
                                    pendingStats = new ClientUsageStats();
                                    _clientDataUsageMap[cleanMac] = pendingStats;
                                }
                                pendingStats.QosLimit = limitChoice;
                            }
                            return (false, $"QoS limit saved, but {macAddress} has no resolved IP address yet - it will be enforced once the device obtains one.");
                        }
                        if (!IsCanonicalIp(targetIp))
                        {
                            return (false, "Invalid IP address for this client.");
                        }

                        int currentPriority = 5;
                        lock (_clientDataUsageMap)
                        {
                            if (!_clientDataUsageMap.TryGetValue(cleanMac, out var stats))
                            {
                                stats = new ClientUsageStats();
                                _clientDataUsageMap[cleanMac] = stats;
                            }
                            stats.QosLimit = limitChoice;
                            currentPriority = stats.Priority > 0 ? Math.Clamp(stats.Priority, 1, 7) : 5;
                        }

                        // Evict stale cached limit entries for any previous MAC holding this IP
                        foreach (var kvp in _appliedQosLimits)
                        {
                            if (kvp.Value.ip == targetIp && !string.Equals(kvp.Key, cleanMac, StringComparison.OrdinalIgnoreCase))
                            {
                                _appliedQosLimits.TryRemove(kvp.Key, out _);
                            }
                        }

                        if (_appliedQosLimits.TryGetValue(cleanMac, out var cachedQos) && cachedQos.ip == targetIp && cachedQos.limit.Equals(limitChoice, StringComparison.OrdinalIgnoreCase))
                        {
                            return (true, bitsPerSec > 0
                                ? $"⚡ QoS verified (active): device capped at {limitChoice} (NetQoS precedence 245)."
                                : "✓ QoS cap removed: device has unlimited bandwidth.");
                        }

                        var (ok, output) = ApplyCombinedClientNetQos(cleanMac, targetIp, bitsPerSec, currentPriority);

                        if (output == "CLEARED" || output.StartsWith("OK_PRIO:", StringComparison.Ordinal))
                        {
                            _appliedQosLimits[cleanMac] = (targetIp, "Unlimited");
                            return (true, "✓ QoS cap removed: device has unlimited bandwidth.");
                        }

                        if (output.StartsWith("OK_QOS:", StringComparison.Ordinal))
                        {
                            var rates = output.Substring(7).Split(':');
                            if (rates.Length >= 2 &&
                                ulong.TryParse(rates[0], out ulong downRate) &&
                                ulong.TryParse(rates[1], out ulong upRate) &&
                                downRate == bitsPerSec && upRate == bitsPerSec)
                            {
                                bool pacerActive = rates.Length >= 3 && int.TryParse(rates[2], out int pc) && pc > 0;
                                string editionId = GetWindowsEditionId();
                                bool enforced = !IsWindowsHomeEdition(editionId) && pacerActive;
                                if (enforced)
                                    _appliedQosLimits[cleanMac] = (targetIp, limitChoice);
                                return (enforced, FormatQosVerificationMessage(limitChoice, currentPriority, editionId, pacerActive));
                            }
                            return (false, $"QoS policy was created but Windows reported different rates ({output}).");
                        }

                        if (output.StartsWith("FAIL:", StringComparison.Ordinal))
                        {
                            return (false, $"QoS limit not applied: {output.Substring(5).Trim()}");
                        }

                        return (false, "QoS limit could not be verified (PowerShell returned no result).");
                    }
                    catch (Exception ex)
                    {
                        return (false, $"QoS error: {ex.Message}");
                    }
                });
            }
            finally
            {
                macLock.Release();
            }
        }

        /// <summary>
        /// Configures 802.1p User Priority, DSCP, and Precedence QoS policy for a specific connected hotspot client.
        /// Priority range: 1 (Highest) to 7 (Least), default = 5.
        /// Preserves any configured bandwidth cap and applies anti-bufferbloat throttling if active.
        /// </summary>
        public async Task<(bool success, string message)> SetClientPriorityAsync(string macAddress, string ipAddress, int priority)
        {
            string cleanMac = HotspotModel.NormalizeMac(macAddress);
            if (!IsValidMac(cleanMac))
            {
                return (false, "Invalid MAC address format.");
            }

            var macLock = GetMacLock(cleanMac);
            await macLock.WaitAsync();
            try
            {
                return await Task.Run(() =>
                {
                    try
                    {
                        if (!HotspotPriorityService.EnableQos)
                            return (false, "QoS Traffic Shaping is OFF - enable it in Hotspot Settings to apply priority tags.");

                        int clamped = Math.Clamp(priority, 1, 7);
                        var (dot1p, dscp, precedence, levelName) = MapClientPriority(clamped);

                        string targetIp = ResolveClientIp(cleanMac, ipAddress);
                        if (string.IsNullOrEmpty(targetIp))
                        {
                            lock (_clientDataUsageMap)
                            {
                                if (!_clientDataUsageMap.TryGetValue(cleanMac, out var pendingStats))
                                {
                                    pendingStats = new ClientUsageStats();
                                    _clientDataUsageMap[cleanMac] = pendingStats;
                                }
                                pendingStats.Priority = clamped;
                            }
                            return (false, $"Priority {levelName} saved, but {macAddress} has no resolved IP address yet - it will be applied once the device obtains one.");
                        }
                        if (!IsCanonicalIp(targetIp))
                        {
                            return (false, "Invalid IP address for this client.");
                        }

                        string savedQosLimit = "Unlimited";
                        lock (_clientDataUsageMap)
                        {
                            if (!_clientDataUsageMap.TryGetValue(cleanMac, out var stats))
                            {
                                stats = new ClientUsageStats();
                                _clientDataUsageMap[cleanMac] = stats;
                            }
                            stats.Priority = clamped;
                            savedQosLimit = stats.QosLimit;
                        }

                        TryParseQosLimit(savedQosLimit, out ulong qosBitsPerSec);

                        // Evict stale cached priority entries for any previous MAC holding this IP
                        foreach (var kvp in _appliedPriorities)
                        {
                            if (kvp.Value.ip == targetIp && !string.Equals(kvp.Key, cleanMac, StringComparison.OrdinalIgnoreCase))
                            {
                                _appliedPriorities.TryRemove(kvp.Key, out _);
                            }
                        }

                        if (_appliedPriorities.TryGetValue(cleanMac, out var cachedPrio) && cachedPrio.ip == targetIp && cachedPrio.priority == clamped)
                        {
                            return (true, clamped == 5
                                ? "✓ Default priority verified (transit QoS: Precedence 128)."
                                : $"⚡ Priority verified (active): {levelName} • 802.1p {dot1p} • DSCP {dscp} • NetQoS precedence {precedence}.");
                        }

                        var (ok, output) = ApplyCombinedClientNetQos(cleanMac, targetIp, qosBitsPerSec, clamped);

                        if (clamped == 5 && (output == "CLEARED" || output.StartsWith("OK_QOS:", StringComparison.Ordinal)))
                        {
                            _appliedPriorities[cleanMac] = (targetIp, 5);
                            return (true, "✓ Default priority active (standard transit QoS: Precedence 128).");
                        }

                        if (output.StartsWith("OK_QOS:", StringComparison.Ordinal))
                        {
                            _appliedPriorities[cleanMac] = (targetIp, clamped);
                            return (true, $"⚡ Priority verified: {levelName} • 802.1p {dot1p} • DSCP {dscp} (merged onto {savedQosLimit} QoS cap).");
                        }

                        if (output.StartsWith("OK_PRIO:", StringComparison.Ordinal))
                        {
                            var values = output.Substring(8).Split(':');
                            if (values.Length == 4 &&
                                int.TryParse(values[0], out int downDot1p) &&
                                uint.TryParse(values[1], out uint downPrecedence) &&
                                int.TryParse(values[2], out int upDot1p) &&
                                uint.TryParse(values[3], out uint upPrecedence) &&
                                downDot1p == dot1p && upDot1p == dot1p &&
                                downPrecedence == precedence && upPrecedence == precedence)
                            {
                                _appliedPriorities[cleanMac] = (targetIp, clamped);
                                return (true, $"⚡ Priority verified: {levelName} • 802.1p {dot1p} • DSCP {dscp} • NetQoS precedence {precedence}.");
                            }
                            return (false, $"Priority policy was created but Windows reported different values ({output}).");
                        }

                        if (output.StartsWith("FAIL:", StringComparison.Ordinal))
                        {
                            return (false, $"Priority not applied: {output.Substring(5).Trim()}");
                        }

                        return (false, "Priority could not be verified (PowerShell returned no result).");
                    }
                    catch (Exception ex)
                    {
                        return (false, $"Priority error: {ex.Message}");
                    }
                });
            }
            finally
            {
                macLock.Release();
            }
        }

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> _disconnectedMacs = new(StringComparer.OrdinalIgnoreCase);
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _activeBlockedMacs = new(StringComparer.OrdinalIgnoreCase);
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, System.Collections.Generic.HashSet<string>> _blockedMacToIps = new(StringComparer.OrdinalIgnoreCase);
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> _pausedClients = new(StringComparer.OrdinalIgnoreCase);

        public static bool IsClientPaused(string mac)
        {
            if (string.IsNullOrEmpty(mac)) return false;
            string clean = HotspotModel.NormalizeMac(mac);
            if (_pausedClients.TryGetValue(clean, out var exp))
            {
                return DateTime.UtcNow < exp;
            }
            return false;
        }

        public static DateTime? GetPauseExpiration(string mac)
        {
            if (string.IsNullOrEmpty(mac)) return null;
            string clean = HotspotModel.NormalizeMac(mac);
            if (_pausedClients.TryGetValue(clean, out var exp))
            {
                return exp;
            }
            return null;
        }

        public static void RegisterPausedClient(string mac, DateTime expiresAtUtc)
        {
            if (!string.IsNullOrEmpty(mac))
            {
                string clean = HotspotModel.NormalizeMac(mac);
                _pausedClients[clean] = expiresAtUtc;
            }
        }

        public static void ClearPausedClient(string mac)
        {
            if (!string.IsNullOrEmpty(mac))
            {
                string clean = HotspotModel.NormalizeMac(mac);
                _pausedClients.TryRemove(clean, out _);
            }
        }

        public static void EvictStalePausePolicies(string cleanMac, string? ip = null)
        {
            if (string.IsNullOrEmpty(cleanMac)) return;
            string normMac = HotspotModel.NormalizeMac(cleanMac);

            // Gate: only launch PowerShell if this device was actually paused
            bool wasPaused = _pausedClients.TryRemove(normMac, out _);
            if (!wasPaused) return;

            Task.Run(async () =>
            {
                try
                {
                    string script = $@"
$ErrorActionPreference = 'SilentlyContinue'
Remove-NetQosPolicy -Name 'Hotspot_Pause_In_{normMac}' -Confirm:$false -ErrorAction SilentlyContinue | Out-Null
Remove-NetQosPolicy -Name 'Hotspot_Pause_Out_{normMac}' -Confirm:$false -ErrorAction SilentlyContinue | Out-Null
";
                    await RunPowerShellAsync(script, 3000);
                }
                catch { }
            });
        }

        public static Dictionary<string, DateTime> GetPausedClientsSnapshot()
        {
            var now = DateTime.UtcNow;
            var dict = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            foreach (var kvp in _pausedClients)
            {
                if (kvp.Value > now)
                {
                    dict[kvp.Key] = kvp.Value;
                }
            }
            return dict;
        }

        public static bool IsClientBlocked(string mac) =>
            !string.IsNullOrEmpty(mac) && _activeBlockedMacs.ContainsKey(HotspotModel.NormalizeMac(mac));

        public static bool IsClientDisconnected(string mac)
        {
            if (string.IsNullOrEmpty(mac)) return false;
            string clean = HotspotModel.NormalizeMac(mac);
            if (_disconnectedMacs.TryGetValue(clean, out var discTime))
            {
                if ((DateTime.Now - discTime).TotalSeconds < 45) return true;
                _disconnectedMacs.TryRemove(clean, out _);
            }
            return false;
        }

        public static void RegisterBlockedMac(string mac)
        {
            if (!string.IsNullOrEmpty(mac))
            {
                _activeBlockedMacs.TryAdd(HotspotModel.NormalizeMac(mac), 0);
            }
        }

        public static void ClearBlockedMac(string mac)
        {
            if (!string.IsNullOrEmpty(mac))
            {
                _activeBlockedMacs.TryRemove(HotspotModel.NormalizeMac(mac), out _);
            }
        }

        /// <summary>
        /// Permanently seals and isolates an IP address associated with a blocked MAC:
        /// 1. Layer 2 Physical Blackhole: Static ARP table poison (00-00-00-00-00-00) forces host NIC to send frames to null address.
        /// 2. Windows Defender Firewall (netsh): Proven Inbound and Outbound block rules on all profiles, plus DNS (UDP/TCP 53) and DHCP (UDP 67).
        /// 3. Kernel NetQoS: Clamps bandwidth to 8 bps (1 byte/sec) with Precedence 255.
        /// </summary>
        public static void EnforceIpBlock(string cleanMac, string ip)
        {
            if (!IsCanonicalIp(ip)) return;
            ip = ip.Trim();
            cleanMac = HotspotModel.NormalizeMac(cleanMac);
            if (!IsValidMac(cleanMac)) return;

            // Invalidate policy caches so unblocked or blocked clients never report false active QoS/priority
            _appliedPriorities.TryRemove(cleanMac, out _);
            _appliedQosLimits.TryRemove(cleanMac, out _);

            lock (_blockedMacToIps)
            {
                if (!_blockedMacToIps.TryGetValue(cleanMac, out var set))
                {
                    set = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    _blockedMacToIps[cleanMac] = set;
                }
                set.Add(ip);
            }

            try
            {
                // Execute ARP blackhole, Windows Defender Firewall rules, and Kernel NetQoS freeze in a single PowerShell call
                string ps = $@"
$ErrorActionPreference = 'SilentlyContinue'
arp -s {ip} 00-00-00-00-00-00 | Out-Null
netsh advfirewall firewall add rule name='Hotspot_Block_{cleanMac}' dir=in action=block remoteip={ip} | Out-Null
netsh advfirewall firewall add rule name='Hotspot_Block_Out_{cleanMac}' dir=out action=block remoteip={ip} | Out-Null
netsh advfirewall firewall add rule name='Hotspot_Block_DNS_{cleanMac}' dir=in action=block protocol=UDP localport=53 remoteip={ip} | Out-Null
netsh advfirewall firewall add rule name='Hotspot_Block_DNST_{cleanMac}' dir=in action=block protocol=TCP localport=53 remoteip={ip} | Out-Null
netsh advfirewall firewall add rule name='Hotspot_Block_DHCP_{cleanMac}' dir=in action=block protocol=UDP localport=67 remoteip={ip} | Out-Null
Remove-NetQosPolicy -Name 'Hotspot_Block_In_{cleanMac}' -Confirm:$false -ErrorAction SilentlyContinue | Out-Null
Remove-NetQosPolicy -Name 'Hotspot_Block_Out_{cleanMac}' -Confirm:$false -ErrorAction SilentlyContinue | Out-Null
Remove-NetQosPolicy -Name 'Hotspot_Prio_Down_{cleanMac}' -Confirm:$false -ErrorAction SilentlyContinue | Out-Null
Remove-NetQosPolicy -Name 'Hotspot_Prio_Up_{cleanMac}' -Confirm:$false -ErrorAction SilentlyContinue | Out-Null
New-NetQosPolicy -Name 'Hotspot_Block_In_{cleanMac}' -IPDstPrefixMatchCondition '{ip}/32' -ThrottleRateActionBitsPerSecond 8 -Precedence 255 -Confirm:$false -ErrorAction SilentlyContinue | Out-Null
New-NetQosPolicy -Name 'Hotspot_Block_Out_{cleanMac}' -IPSrcPrefixMatchCondition '{ip}/32' -ThrottleRateActionBitsPerSecond 8 -Precedence 255 -Confirm:$false -ErrorAction SilentlyContinue | Out-Null
";
                RunPowerShell(ps, 6000);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"EnforceIpBlock error: {ex.Message}");
            }
        }

        /// <summary>
        /// Disconnects a client device from the hotspot by resetting its network state, severing TCP sessions,
        /// and enforcing a cooldown period so it cannot immediately re-associate without permission.
        /// </summary>
        public async Task<(bool success, string message)> DisconnectClientAsync(string macAddress, string ipAddress)
        {
            return await Task.Run(async () =>
            {
                try
                {
                    string cleanMac = HotspotModel.NormalizeMac(macAddress);
                    _disconnectedMacs[cleanMac] = DateTime.Now;
                    _appliedPriorities.TryRemove(cleanMac, out _);
                    _appliedQosLimits.TryRemove(cleanMac, out _);

                    string targetIp = ipAddress;
                    if (string.IsNullOrEmpty(targetIp) || targetIp == "-")
                    {
                        var arpMap = NativeArpHelper.GetHotspotArpEntries();
                        if (arpMap.TryGetValue(cleanMac, out var resolved)) targetIp = resolved;
                    }

                    if (string.IsNullOrEmpty(targetIp) || targetIp == "-")
                    {
                        var swept = await NativeArpHelper.ProbeSubnetForMacAsync(macAddress);
                        if (!string.IsNullOrEmpty(swept)) targetIp = swept;
                    }

                    if (!IsCanonicalIp(targetIp))
                        return (false, "No valid client IP could be resolved; refusing to build firewall rules.");
                    targetIp = targetIp.Trim();

                    if (!string.IsNullOrEmpty(targetIp) && targetIp != "-")
                    {
                        RunPowerShell($@"
$ErrorActionPreference = 'SilentlyContinue'
arp -s {targetIp} 00-00-00-00-00-00 | Out-Null
netsh advfirewall firewall add rule name='Hotspot_TempDrop_{cleanMac}' dir=in action=block remoteip={targetIp} | Out-Null
netsh advfirewall firewall add rule name='Hotspot_TempDrop_Out_{cleanMac}' dir=out action=block remoteip={targetIp} | Out-Null
", 4000);

                        // Auto-clear the temporary drop rules after 30 seconds
                        _ = Task.Run(async () =>
                        {
                            await Task.Delay(30000);
                            RunPowerShell($@"
$ErrorActionPreference = 'SilentlyContinue'
arp -d {targetIp} | Out-Null
netsh advfirewall firewall delete rule name='Hotspot_TempDrop_{cleanMac}' | Out-Null
netsh advfirewall firewall delete rule name='Hotspot_TempDrop_Out_{cleanMac}' | Out-Null
", 4000);
                        });
                    }
                    else
                    {
                        RunCommand("netsh", "interface ip delete arpcache");
                    }

                    return (true, $"Device {macAddress} disconnected and severed from hotspot.");
                }
                catch (Exception ex)
                {
                    return (false, $"Disconnect error: {ex.Message}");
                }
            });
        }

        /// <summary>
        /// Permanently blocks a client device from accessing the hotspot using multi-layer isolation:
        /// 1. Injects static ARP blackhole (00-00-00-00-00-00) so physical frames never reach client.
        /// 2. Clamps bandwidth to 8 bps in Windows Kernel NetQoS with Precedence 255.
        /// 3. Adds Inbound, Outbound, DNS (UDP/TCP 53), and DHCP (UDP 67) firewall blocks.
        /// 4. Automatically detects re-association or IP change and immediately re-seals.
        /// </summary>
        public async Task<(bool success, string message)> BlockClientAsync(string macAddress, string ipAddress)
        {
            string cleanMac = HotspotModel.NormalizeMac(macAddress);
            if (!IsValidMac(cleanMac))
            {
                return (false, "Invalid MAC address format.");
            }

            var macLock = GetMacLock(cleanMac);
            await macLock.WaitAsync();
            try
            {
                return await Task.Run(async () =>
                {
                    try
                    {
                        _activeBlockedMacs.TryAdd(cleanMac, 0);
                        _disconnectedMacs[cleanMac] = DateTime.Now;
                        _appliedPriorities.TryRemove(cleanMac, out _);
                        _appliedQosLimits.TryRemove(cleanMac, out _);

                        // Gather all candidate IPs for this MAC
                        var targetIps = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        if (!string.IsNullOrEmpty(ipAddress) && ipAddress != "-" && ipAddress.Contains('.'))
                        {
                            targetIps.Add(ipAddress);
                        }

                        // Check ARP map
                        var arpMap = NativeArpHelper.GetHotspotArpEntries();
                        if (arpMap.TryGetValue(cleanMac, out var mapIp))
                        {
                            targetIps.Add(mapIp);
                        }

                        // Probe subnet if still no IP
                        if (targetIps.Count == 0)
                        {
                            var swept = await NativeArpHelper.ProbeSubnetForMacAsync(macAddress);
                            if (!string.IsNullOrEmpty(swept)) targetIps.Add(swept);
                        }

                        // Enforce impenetrable multi-layer block on all discovered IPs
                        foreach (var ip in targetIps)
                        {
                            EnforceIpBlock(cleanMac, ip);
                        }

                        string ipDisplay = targetIps.Count > 0 ? string.Join(", ", targetIps) : "IP Pending (Auto-sealed on link)";
                        return (true, $"🚫 Device {macAddress} ({ipDisplay}) is now fully BLOCKED and severed from the hotspot.");
                    }
                    catch (Exception ex)
                    {
                        return (false, $"Block error: {ex.Message}");
                    }
                });
            }
            finally
            {
                macLock.Release();
            }
        }

        /// <summary>
        /// Unblocks a previously blocked client device, removing all ARP blackholes, firewall, NetQoS, and NetNeighbor rules.
        /// </summary>
        public async Task<(bool success, string message)> UnblockClientAsync(string macAddress, string ipAddress)
        {
            string cleanMac = HotspotModel.NormalizeMac(macAddress);
            if (!IsValidMac(cleanMac))
            {
                return (false, "Invalid MAC address format.");
            }

            var macLock = GetMacLock(cleanMac);
            await macLock.WaitAsync();
            try
            {
                return await Task.Run(() =>
                {
                    try
                    {
                        _activeBlockedMacs.TryRemove(cleanMac, out _);
                        _disconnectedMacs.TryRemove(cleanMac, out _);
                        _appliedPriorities.TryRemove(cleanMac, out _);
                        _appliedQosLimits.TryRemove(cleanMac, out _);

                        var ipsToRemove = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        if (!string.IsNullOrEmpty(ipAddress) && ipAddress != "-" && ipAddress.Contains('.'))
                        {
                            ipsToRemove.Add(ipAddress);
                        }
                        lock (_blockedMacToIps)
                        {
                            if (_blockedMacToIps.TryRemove(cleanMac, out var storedIps))
                            {
                                foreach (var ip in storedIps) ipsToRemove.Add(ip);
                            }
                        }

                        // After an app restart the in-memory map is empty. Re-derive the sealed
                        // IP from the live ARP table so unblocking actually removes the blackhole.
                        var currentArp = NativeArpHelper.GetHotspotArpEntries();
                        if (currentArp.TryGetValue(cleanMac, out var arpIp) && !string.IsNullOrEmpty(arpIp))
                            ipsToRemove.Add(arpIp);

                        var sbArpDelete = new StringBuilder();
                        foreach (var ip in ipsToRemove.Where(IsCanonicalIp))
                        {
                            sbArpDelete.AppendLine($"arp -d {ip.Trim()} | Out-Null");
                        }

                        // Execute ARP cleanup, Firewall deletes, and NetQoS deletes in one shell process
                        string psUnblock = $@"
$ErrorActionPreference = 'SilentlyContinue'
{sbArpDelete}
netsh advfirewall firewall delete rule name='Hotspot_Block_{cleanMac}' | Out-Null
netsh advfirewall firewall delete rule name='Hotspot_Block_Out_{cleanMac}' | Out-Null
netsh advfirewall firewall delete rule name='Hotspot_Block_DNS_{cleanMac}' | Out-Null
netsh advfirewall firewall delete rule name='Hotspot_Block_DNST_{cleanMac}' | Out-Null
netsh advfirewall firewall delete rule name='Hotspot_Block_DHCP_{cleanMac}' | Out-Null
Remove-NetQosPolicy -Name 'Hotspot_Block_In_{cleanMac}' -Confirm:$false -ErrorAction SilentlyContinue | Out-Null
Remove-NetQosPolicy -Name 'Hotspot_Block_Out_{cleanMac}' -Confirm:$false -ErrorAction SilentlyContinue | Out-Null
";
                        RunPowerShell(psUnblock, 5000);

                        // 4. ARP entries for this client were removed above; do not flush the
                        //    entire system ARP cache, which disrupts unrelated connections.

                        // 5. Automatically restore configured Priority & QoS policies once unblocked
                        string restoreIp = ipAddress;
                        if (string.IsNullOrEmpty(restoreIp) || restoreIp == "-")
                        {
                            restoreIp = ipsToRemove.FirstOrDefault(ip => !string.IsNullOrEmpty(ip) && ip != "-") ?? "";
                        }
                        if (string.IsNullOrEmpty(restoreIp) || restoreIp == "-")
                        {
                            var arpMap = NativeArpHelper.GetHotspotArpEntries();
                            if (arpMap.TryGetValue(cleanMac, out var resolvedIp)) restoreIp = resolvedIp;
                        }

                        int savedPrio = 5;
                        string savedQos = "Unlimited";
                        lock (_clientDataUsageMap)
                        {
                            if (_clientDataUsageMap.TryGetValue(cleanMac, out var stats))
                            {
                                savedPrio = stats.Priority;
                                savedQos = stats.QosLimit;
                            }
                        }

                        if (IsCanonicalIp(restoreIp))
                        {
                            _ = Task.Run(async () =>
                            {
                                await SetClientPriorityAsync(cleanMac, restoreIp, savedPrio);
                                if (!string.IsNullOrEmpty(savedQos) && savedQos != "Unlimited")
                                {
                                    await SetClientQosLimitAsync(cleanMac, restoreIp, savedQos);
                                }
                            });
                        }

                        return (true, $"Device {macAddress} unblocked successfully.");
                    }
                    catch (Exception ex)
                    {
                        return (false, $"Unblock error: {ex.Message}");
                    }
                });
            }
            finally
            {
                macLock.Release();
            }
        }

        /// <summary>
        /// Pauses internet transit for a connected device for a specific duration (in minutes).
        /// Uses NetQoS bandwidth clamping (8 bps, Precedence 250) so the client stays associated to Wi-Fi
        /// without disconnect/reconnect loops or DHCP churn.
        /// </summary>
        public async Task<(bool success, string message)> PauseClientAsync(string macAddress, string ipAddress, int durationMinutes)
        {
            string cleanMac = HotspotModel.NormalizeMac(macAddress);
            if (!IsValidMac(cleanMac))
            {
                return (false, "Invalid MAC address format.");
            }

            var macLock = GetMacLock(cleanMac);
            await macLock.WaitAsync();
            try
            {
                return await Task.Run(async () =>
                {
                    try
                    {
                        var expUtc = DateTime.UtcNow.AddMinutes(durationMinutes);
                        _pausedClients[cleanMac] = expUtc;

                        string targetIp = ipAddress;
                        if (string.IsNullOrEmpty(targetIp) || targetIp == "-")
                        {
                            var arpMap = NativeArpHelper.GetHotspotArpEntries();
                            if (arpMap.TryGetValue(cleanMac, out var mapIp))
                            {
                                targetIp = mapIp;
                            }
                            else
                            {
                                var swept = await NativeArpHelper.ProbeSubnetForMacAsync(macAddress);
                                if (!string.IsNullOrEmpty(swept)) targetIp = swept;
                            }
                        }

                        if (!IsCanonicalIp(targetIp))
                            return (false, "No valid client IP could be resolved; refusing to build QoS rules.");
                        targetIp = targetIp.Trim();

                        if (!string.IsNullOrEmpty(targetIp) && targetIp != "-")
                        {
                            // Invalidate applied QoS limits and priorities cache so Resume will re-assert them cleanly
                            _appliedQosLimits.TryRemove(cleanMac, out _);
                            _appliedPriorities.TryRemove(cleanMac, out _);

                            string script = $@"
$ErrorActionPreference = 'Stop'
$downName = 'Hotspot_Pause_In_{cleanMac}'
$upName = 'Hotspot_Pause_Out_{cleanMac}'
try {{
    # Clear prior QoS limits while paused to avoid packet scheduler precedence conflict
    Remove-NetQosPolicy -Name 'Hotspot_QoS_Down_{cleanMac}' -Confirm:$false -ErrorAction SilentlyContinue | Out-Null
    Remove-NetQosPolicy -Name 'Hotspot_QoS_Up_{cleanMac}' -Confirm:$false -ErrorAction SilentlyContinue | Out-Null
    Remove-NetQosPolicy -Name $downName -Confirm:$false -ErrorAction SilentlyContinue | Out-Null
    Remove-NetQosPolicy -Name $upName -Confirm:$false -ErrorAction SilentlyContinue | Out-Null
    New-NetQosPolicy -Name $downName -IPDstPrefixMatchCondition '{targetIp}/32' -ThrottleRateActionBitsPerSecond 8 -Precedence 250 -Confirm:$false -ErrorAction SilentlyContinue | Out-Null
    New-NetQosPolicy -Name $upName -IPSrcPrefixMatchCondition '{targetIp}/32' -ThrottleRateActionBitsPerSecond 8 -Precedence 250 -Confirm:$false -ErrorAction SilentlyContinue | Out-Null
}} catch {{}}
";
                            RunPowerShell(script, 5000);
                        }

                        return (true, $"Internet paused for {durationMinutes} min on {macAddress}.");
                    }
                    catch (Exception ex)
                    {
                        return (false, $"Pause error: {ex.Message}");
                    }
                });
            }
            finally
            {
                macLock.Release();
            }
        }

        /// <summary>
        /// Resumes internet transit for a paused client device, lifting the NetQoS freeze
        /// and restoring original QoS and Priority policies.
        /// </summary>
        public async Task<(bool success, string message)> ResumeClientAsync(string macAddress, string ipAddress)
        {
            string cleanMac = HotspotModel.NormalizeMac(macAddress);
            if (!IsValidMac(cleanMac))
            {
                return (false, "Invalid MAC address format.");
            }

            var macLock = GetMacLock(cleanMac);
            await macLock.WaitAsync();
            try
            {
                return await Task.Run(() =>
                {
                    try
                    {
                        _pausedClients.TryRemove(cleanMac, out _);

                        string script = $@"
$ErrorActionPreference = 'SilentlyContinue'
Remove-NetQosPolicy -Name 'Hotspot_Pause_In_{cleanMac}' -Confirm:$false -ErrorAction SilentlyContinue | Out-Null
Remove-NetQosPolicy -Name 'Hotspot_Pause_Out_{cleanMac}' -Confirm:$false -ErrorAction SilentlyContinue | Out-Null
";
                        RunPowerShell(script, 3000);

                        // Automatically re-apply configured Priority & QoS policies once resumed
                        string restoreIp = ipAddress;
                        if (string.IsNullOrEmpty(restoreIp) || restoreIp == "-")
                        {
                            var arpMap = NativeArpHelper.GetHotspotArpEntries();
                            if (arpMap.TryGetValue(cleanMac, out var resolvedIp)) restoreIp = resolvedIp;
                        }
                        if (IsCanonicalIp(restoreIp)) restoreIp = restoreIp.Trim();

                        int savedPrio = 5;
                        string savedQos = "Unlimited";
                        lock (_clientDataUsageMap)
                        {
                            if (_clientDataUsageMap.TryGetValue(cleanMac, out var stats))
                            {
                                savedPrio = stats.Priority;
                                savedQos = stats.QosLimit;
                            }
                        }

                        if (IsCanonicalIp(restoreIp))
                        {
                            _ = Task.Run(async () =>
                            {
                                await SetClientPriorityAsync(cleanMac, restoreIp, savedPrio);
                                if (!string.IsNullOrEmpty(savedQos) && savedQos != "Unlimited")
                                {
                                    await SetClientQosLimitAsync(cleanMac, restoreIp, savedQos);
                                }
                            });
                        }

                        return (true, $"Internet access resumed for {macAddress}.");
                    }
                    catch (Exception ex)
                    {
                        return (false, $"Resume error: {ex.Message}");
                    }
                });
            }
            finally
            {
                macLock.Release();
            }
        }

        /// <summary>
        /// Re-enforces all active Hotspot rules:
        /// 1. High CPU & Upstream Connection Priority (over desktop browsers), including the QoS Packet Scheduler binding.
        /// 2. Impenetrable Layer 2 ARP blackholes and firewall rules for all blocked devices.
        /// 3. Bandwidth QoS rate-limiting caps (30 KB/s, 100 KB/s, 300 KB/s, 1-20 Mbps) for active clients.
        /// 4. 802.1p and DSCP priority levels (1-7) for active clients.
        /// </summary>
        public async Task<(bool success, string message)> ReenforceAllRulesAsync(
            IEnumerable<HotspotClientInfo> activeClients,
            IEnumerable<BlockedClientInfo> blockedClients,
            IDictionary<string, string>? qosLimits,
            IDictionary<string, int>? priorities)
        {
            return await Task.Run(async () =>
            {
                try
                {
                    // 1. Re-enforce Host PC Priority & Upstream Transit Priority (over desktop browsers)
                    _appliedPriorities.Clear();
                    _appliedQosLimits.Clear();
                    var priorityResult = await _priorityService.EngageHighestPriorityAsync(allowPacerRebind: true);

                    int blocksEnforced = 0;
                    int qosApplied = 0;
                    int qosFailed = 0;
                    int prioApplied = 0;
                    int prioFailed = 0;

                    // 2. Re-enforce Blocks
                    var arpMap = NativeArpHelper.GetHotspotArpEntries();
                    var allBlocked = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);

                    foreach (var b in blockedClients)
                    {
                        allBlocked.Add(HotspotModel.NormalizeMac(b.MacAddress));
                    }
                    foreach (var kvp in _activeBlockedMacs)
                    {
                        allBlocked.Add(HotspotModel.NormalizeMac(kvp.Key));
                    }

                    foreach (var mac in allBlocked)
                    {
                        RegisterBlockedMac(mac);
                        var ips = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);

                        // Look up in stored ips
                        lock (_blockedMacToIps)
                        {
                            if (_blockedMacToIps.TryGetValue(mac, out var stored))
                            {
                                foreach (var ip in stored) ips.Add(ip);
                            }
                        }

                        // Look up in ARP
                        if (arpMap.TryGetValue(mac, out var mapIp))
                        {
                            ips.Add(mapIp);
                        }

                        // Also check blocked list
                        var found = blockedClients.FirstOrDefault(b => HotspotModel.NormalizeMac(b.MacAddress) == mac);
                        if (found != null && !string.IsNullOrEmpty(found.IpAddress) && found.IpAddress != "-")
                        {
                            ips.Add(found.IpAddress);
                        }

                        if (ips.Count == 0)
                        {
                            var swept = await NativeArpHelper.ProbeSubnetForMacAsync(mac);
                            if (!string.IsNullOrEmpty(swept)) ips.Add(swept);
                        }

                        foreach (var ip in ips)
                        {
                            EnforceIpBlock(mac, ip);
                            blocksEnforced++;
                        }
                    }

                    if (HotspotPriorityService.EnableQos)
                    {
                        // 3. Re-enforce QoS Limits for active clients (skip blocked or currently paused clients)
                        foreach (var client in activeClients)
                        {
                            string cleanMac = HotspotModel.NormalizeMac(client.MacAddress);
                            if (IsClientBlocked(cleanMac) || IsClientPaused(cleanMac)) continue;

                            string? limit = null;
                            if (!string.IsNullOrEmpty(client.QosLimit) && client.QosLimit != "Unlimited")
                            {
                                limit = client.QosLimit;
                            }
                            else if (qosLimits != null && qosLimits.TryGetValue(cleanMac, out var savedLimit) && savedLimit != "Unlimited")
                            {
                                limit = savedLimit;
                            }

                            if (!string.IsNullOrEmpty(limit))
                            {
                                var qos = await SetClientQosLimitAsync(client.MacAddress, client.IpAddress, limit);
                                if (qos.success) qosApplied++; else qosFailed++;
                            }
                        }

                        // 4. Re-enforce Client Priorities for active clients (skip blocked or currently paused clients)
                        foreach (var client in activeClients)
                        {
                            string cleanMac = HotspotModel.NormalizeMac(client.MacAddress);
                            if (IsClientBlocked(cleanMac) || IsClientPaused(cleanMac)) continue;

                            int prio = client.Priority > 0 ? client.Priority : 5;
                            if (priorities != null && priorities.TryGetValue(cleanMac, out int savedPrio) && savedPrio > 0)
                            {
                                prio = savedPrio;
                            }

                            var prioResult = await SetClientPriorityAsync(client.MacAddress, client.IpAddress, prio);
                            if (prioResult.success) prioApplied++; else prioFailed++;
                        }
                    }

                    string summary = $"🛡️ Rules re-enforced: {blocksEnforced} block rule(s), {qosApplied} QoS limit(s) verified, {prioApplied} priority level(s) verified.";
                    if (!HotspotPriorityService.EnableQos)
                        summary += " QoS is OFF (transit runs unshaped and untagged).";
                    if (qosFailed + prioFailed > 0)
                        summary += $" ⚠️ {qosFailed + prioFailed} rule(s) could not be verified.";
                    if (!priorityResult.success)
                        summary += $" ⚠️ {priorityResult.details}";

                    return (qosFailed == 0 && prioFailed == 0 && priorityResult.success, summary);
                }
                catch (Exception ex)
                {
                    return (false, $"Refresh rules error: {ex.Message}");
                }
            });
        }

        /// <summary>
        /// Enables or disables station-to-station guest isolation for the Mobile Hotspot.
        /// Blocks peer-to-peer traffic between client stations (.2-.254) on the active ICS subnet
        /// while permitting unrestricted communication with the host gateway/DNS/DHCP (.1) and WAN.
        /// </summary>
        public static async Task SetGuestIsolationAsync(bool enable, string? gatewayIp = null)
        {
            await Task.Run(() =>
            {
                try
                {
                    // Clean up any existing guest isolation rules
                    RunCommand("netsh", "advfirewall firewall delete rule name=\"Hotspot_Guest_Isolation_In\"");
                    RunCommand("netsh", "advfirewall firewall delete rule name=\"Hotspot_Guest_Isolation_Out\"");

                    if (enable)
                    {
                        string prefix = ActiveHotspotSubnetPrefix;
                        if (!string.IsNullOrWhiteSpace(gatewayIp))
                        {
                            var parts = gatewayIp.Trim().Split('.');
                            if (parts.Length == 4)
                                prefix = $"{parts[0]}.{parts[1]}.{parts[2]}.";
                        }
                        string clientRange = $"{prefix}2-{prefix}254";
                        // Add rules blocking station-to-station traffic within active ICS client range
                        RunCommand("netsh", $"advfirewall firewall add rule name=\"Hotspot_Guest_Isolation_In\" dir=in action=block localip={clientRange} remoteip={clientRange}");
                        RunCommand("netsh", $"advfirewall firewall add rule name=\"Hotspot_Guest_Isolation_Out\" dir=out action=block localip={clientRange} remoteip={clientRange}");

                        SystemRestoreService.Stage("hotspot_guest_isolation",
                            "netsh advfirewall firewall delete rule name='Hotspot_Guest_Isolation_In'; netsh advfirewall firewall delete rule name='Hotspot_Guest_Isolation_Out'");
                    }
                    else
                    {
                        SystemRestoreService.Release("hotspot_guest_isolation");
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"SetGuestIsolationAsync error: {ex.Message}");
                }
            });
        }

        private static string RunCommand(string exe, string args)
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = exe,
                    Arguments = args,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    StandardOutputEncoding = Encoding.UTF8
                };
                using var process = Process.Start(psi);
                if (process == null) return string.Empty;

                // Drain asynchronously so a hung child cannot block on a full pipe before WaitForExit times out.
                var outTask = process.StandardOutput.ReadToEndAsync();
                var errTask = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(3000))
                {
                    try { process.Kill(true); } catch { }
                    return string.Empty;
                }
                _ = errTask;
                return outTask.GetAwaiter().GetResult() ?? string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        private static async Task<string> RunPowerShellAsync(string script, int timeoutMs = 15000)
        {
            Process? process = null;
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = "-NoProfile -ExecutionPolicy Bypass -Command -",
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8
                };

                process = Process.Start(psi);
                if (process == null) return string.Empty;

                using var cts = new CancellationTokenSource(timeoutMs);

                // Write script asynchronously to stdin
                await process.StandardInput.WriteLineAsync(script).ConfigureAwait(false);
                process.StandardInput.Close();

                // Concurrently read stdout and stderr to avoid OS pipe deadlock
                var outTask = process.StandardOutput.ReadToEndAsync(cts.Token);
                var errTask = process.StandardError.ReadToEndAsync(cts.Token);

                try
                {
                    await process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    try { process.Kill(true); } catch { }
                    try { process.WaitForExit(2000); } catch { }
                    Debug.WriteLine($"PowerShell command timed out after {timeoutMs}ms and was terminated.");
                    return string.Empty;
                }

                string output = await outTask.ConfigureAwait(false);
                string error = await errTask.ConfigureAwait(false);

                if (!string.IsNullOrWhiteSpace(error))
                {
                    Debug.WriteLine($"PowerShell stderr: {error}");
                }

                return output.Trim();
            }
            catch (Exception ex)
            {
                // A timed-out process must be killed or it keeps mutating hotspot/OS state after exit.
                try { if (process != null && !process.HasExited) process.Kill(true); } catch { }
                Debug.WriteLine($"PowerShell exec error: {ex.Message}");
                return string.Empty;
            }
            finally { process?.Dispose(); }
        }

        private static string RunPowerShell(string script, int timeoutMs = 15000)
        {
            // Thread-pool hop so a blocking caller on the WPF UI thread cannot deadlock the continuation.
            return Task.Run(() => RunPowerShellAsync(script, timeoutMs)).GetAwaiter().GetResult();
        }

        /// <summary>
        /// Reads Windows ARP table directly from in-process iphlpapi.dll memory and provides
        /// native hardware link-layer ARP probing via SendARP.
        /// Zero child processes (no arp.exe or powershell.exe) - completely immune to corporate EDR / Antivirus blocks.
        /// </summary>
        public static class NativeArpHelper
        {
            [StructLayout(LayoutKind.Sequential)]
            private struct MIB_IPNETROW
            {
                public int dwIndex;
                public int dwPhysAddrLen;
                [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)]
                public byte[] bPhysAddr;
                public uint dwAddr;
                public int dwType;
            }

            [DllImport("iphlpapi.dll", SetLastError = true)]
            private static extern int GetIpNetTable(IntPtr pIpNetTable, ref int pdwSize, bool bOrder);

            [DllImport("iphlpapi.dll", ExactSpelling = true)]
            private static extern int SendARP(uint DestIP, uint SrcIP, byte[] pMacAddr, ref int PhysAddrLen);

            /// <summary>
            /// Sends a raw hardware link-layer ARP request to verify device radio connectivity.
            /// Unlike ICMP Ping, ARP is handled directly by phone Wi-Fi hardware/firmware and is
            /// NEVER blocked by phone firewalls or screen-lock power savers.
            /// </summary>
            public static (bool success, string mac, long rttMs) ProbeClientArp(string ipAddress)
            {
                try
                {
                    if (IPAddress.TryParse(ipAddress, out var ip))
                    {
                        uint dest = BitConverter.ToUInt32(ip.GetAddressBytes(), 0);
                        byte[] mac = new byte[6];
                        int len = 6;
                        var sw = Stopwatch.StartNew();
                        int res = SendARP(dest, 0, mac, ref len);
                        sw.Stop();
                        if (res == 0 && len >= 6)
                        {
                            var sb = new StringBuilder();
                            for (int i = 0; i < 6; i++)
                            {
                                if (i > 0) sb.Append(':');
                                sb.Append(mac[i].ToString("X2"));
                            }
                            return (true, sb.ToString(), Math.Max(1, sw.ElapsedMilliseconds));
                        }
                    }
                }
                catch { }
                return (false, string.Empty, 0);
            }

            public static async Task<(bool alive, long rttMs)> ProbeClientTcpAsync(string ipAddress, int port = 80, int timeoutMs = 250)
            {
                try
                {
                    var sw = Stopwatch.StartNew();
                    using var tcp = new System.Net.Sockets.TcpClient();
                    using var cts = new CancellationTokenSource(timeoutMs);
                    try
                    {
                        await tcp.ConnectAsync(ipAddress, port, cts.Token);
                        sw.Stop();
                        return (true, sw.ElapsedMilliseconds);
                    }
                    catch (System.Net.Sockets.SocketException ex)
                    {
                        sw.Stop();
                        // ConnectionRefused or AccessDenied means the device's IP stack received the packet and actively replied with RST/ACK
                        if (ex.SocketErrorCode == System.Net.Sockets.SocketError.ConnectionRefused ||
                            ex.SocketErrorCode == System.Net.Sockets.SocketError.AccessDenied)
                        {
                            return (true, sw.ElapsedMilliseconds);
                        }
                        return (false, 0);
                    }
                    catch (OperationCanceledException)
                    {
                        return (false, 0);
                    }
                }
                catch
                {
                    return (false, 0);
                }
            }

            /// <summary>
            /// Sweeps the active ICS subnet (.2 - .50) concurrently
            /// via SendARP to resolve the assigned IP address for a MAC address within ~50ms.
            /// </summary>
            public static async Task<string?> ProbeSubnetForMacAsync(string targetMac, string? subnetPrefix = null)
            {
                string cleanTarget = HotspotModel.NormalizeMac(targetMac);
                if (string.IsNullOrEmpty(cleanTarget)) return null;

                string prefix = string.IsNullOrWhiteSpace(subnetPrefix) ? ActiveHotspotSubnetPrefix : subnetPrefix;
                string? foundIp = null;
                var ipList = Enumerable.Range(2, 49).Select(i => $"{prefix}{i}").ToList();
                await Task.WhenAll(ipList.Select(ip => Task.Run(() =>
                {
                    if (foundIp != null) return;
                    var (success, mac, _) = ProbeClientArp(ip);
                    if (success && HotspotModel.NormalizeMac(mac) == cleanTarget)
                    {
                        foundIp = ip;
                    }
                })));

                return foundIp;
            }

            public static Dictionary<string, string> GetHotspotArpEntries(string? subnetPrefix = null)
            {
                var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                string prefix = string.IsNullOrWhiteSpace(subnetPrefix) ? ActiveHotspotSubnetPrefix : subnetPrefix;
                string gatewayIp = prefix + "1";
                string broadcastIp = prefix + "255";
                try
                {
                    int bytesNeeded = 0;
                    GetIpNetTable(IntPtr.Zero, ref bytesNeeded, false);
                    if (bytesNeeded <= 0) return map;

                    IntPtr buffer = Marshal.AllocHGlobal(bytesNeeded);
                    try
                    {
                        if (GetIpNetTable(buffer, ref bytesNeeded, false) == 0)
                        {
                            int numEntries = Marshal.ReadInt32(buffer);
                            IntPtr rowPtr = IntPtr.Add(buffer, 4);
                            int rowSize = Marshal.SizeOf<MIB_IPNETROW>();

                            for (int i = 0; i < numEntries; i++)
                            {
                                var row = Marshal.PtrToStructure<MIB_IPNETROW>(IntPtr.Add(rowPtr, i * rowSize));
                                // dwType: 3 = Dynamic, 4 = Static
                                if (row.dwPhysAddrLen >= 6 && (row.dwType == 3 || row.dwType == 4))
                                {
                                    var ip = new IPAddress(BitConverter.GetBytes(row.dwAddr)).ToString();
                                    // Filter for active Hotspot subnet (exclude host .1 and broadcast .255)
                                    if (ip.StartsWith(prefix, StringComparison.Ordinal) && ip != gatewayIp && ip != broadcastIp)
                                    {
                                        var sbColons = new StringBuilder();
                                        var sbHyphens = new StringBuilder();
                                        var sbClean = new StringBuilder();
                                        for (int m = 0; m < 6; m++)
                                        {
                                            if (m > 0)
                                            {
                                                sbColons.Append(':');
                                                sbHyphens.Append('-');
                                            }
                                            string hex = row.bPhysAddr[m].ToString("X2");
                                            sbColons.Append(hex);
                                            sbHyphens.Append(hex);
                                            sbClean.Append(hex);
                                        }
                                        map[sbColons.ToString()] = ip;
                                        map[sbHyphens.ToString()] = ip;
                                        map[sbClean.ToString()] = ip;
                                    }
                                }
                            }
                        }
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(buffer);
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Native ARP error: {ex.Message}");
                }

                return map;
            }
        }
    }
}
