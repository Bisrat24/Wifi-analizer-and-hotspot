using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;
using WifiAnalyzerHotspot.Models;

namespace WifiAnalyzerHotspot.Services
{
    public class ConnectionStabilizerService : IDisposable
    {
        private CancellationTokenSource? _keepAliveCts;
        private CancellationTokenSource? _reconnectCts;

        private static readonly Dictionary<string, (int Attempts, DateTime LastAttempt)> _adapterResetHistory = new(StringComparer.OrdinalIgnoreCase);
        private static readonly object _adapterResetLock = new();

        private static readonly HttpClient _probeClient = new(new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(2),
            PooledConnectionLifetime = TimeSpan.FromMinutes(1),
            AllowAutoRedirect = false
        })
        { Timeout = TimeSpan.FromSeconds(5) };

        public static string CaptivePortalProbeUrl { get; set; } = "http://www.msftconnecttest.com/connecttest.txt";
        public static bool UseHttpHeadCaptivePortal { get; set; } = true;
        public static bool AutoDetectCaptivePortalRedirect { get; set; } = true;
        public static int ProbeTimeoutMs { get; set; } = 1500;
        private static int _settingsEpoch;
        private static int _secureConnectHandoverCount;
        private static volatile bool _isSystemSuspended;
        private static DateTime _wakeGraceUntilUtc = DateTime.MinValue;
        private static readonly object _wakeLock = new();
        public static volatile bool UserDisconnectedWifi;

        public static void NotifyNetworkSettingsChanged() => Interlocked.Increment(ref _settingsEpoch);
        public static void BeginSecureConnectHandover() => Interlocked.Increment(ref _secureConnectHandoverCount);
        public static void EndSecureConnectHandover()
        {
            if (Interlocked.Decrement(ref _secureConnectHandoverCount) < 0)
                Interlocked.Exchange(ref _secureConnectHandoverCount, 0);
        }
        public static bool IsSecureConnectHandoverActive => Volatile.Read(ref _secureConnectHandoverCount) > 0;

        public static void NotifySystemSuspend()
        {
            _isSystemSuspended = true;
        }

        public static void NotifySystemResume(int graceSeconds = 25)
        {
            _isSystemSuspended = false;
            var until = DateTime.UtcNow.AddSeconds(Math.Clamp(graceSeconds, 5, 60));
            lock (_wakeLock)
            {
                if (until > _wakeGraceUntilUtc) _wakeGraceUntilUtc = until;
            }
        }

        /// <summary>
        /// Grants a short startup stabilization window right after Windows cold boot / restart
        /// so early boot DHCP / WLAN AutoConfig / VPN negotiation is not mistaken for a dropped link.
        /// </summary>
        public static void ApplyStartupBootGraceIfNeeded(int graceSeconds = 20)
        {
            if (Environment.TickCount64 is >= 0 and < 120_000)
            {
                NotifySystemResume(graceSeconds);
            }
        }

        /// <summary>
        /// Returns true when the Wi-Fi adapter is associated at Layer 2 but still waiting on DHCP
        /// (APIPA 169.254.x.x address, missing IPv4 address, or missing default gateway).
        /// </summary>
        internal static bool IsWifiNegotiatingDhcp(string? adapterName)
        {
            try
            {
                var (connected, _) = NativeWlanService.GetCurrentConnection(string.IsNullOrWhiteSpace(adapterName) ? null : adapterName);
                if (!connected) return false;

                var wifi = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n =>
                    n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 &&
                    n.OperationalStatus == OperationalStatus.Up &&
                    (string.IsNullOrWhiteSpace(adapterName) || n.Name.Equals(adapterName, StringComparison.OrdinalIgnoreCase)));
                if (wifi == null) return true;

                var props = wifi.GetIPProperties();
                bool hasRoutableIpv4 = props.UnicastAddresses.Any(u =>
                {
                    if (u.Address.AddressFamily != AddressFamily.InterNetwork) return false;
                    byte[] b = u.Address.GetAddressBytes();
                    return !(b[0] == 169 && b[1] == 254) && !(b[0] == 127);
                });
                bool hasGateway = props.GatewayAddresses.Any(g =>
                    g.Address.AddressFamily == AddressFamily.InterNetwork &&
                    !g.Address.Equals(IPAddress.Any) && !g.Address.Equals(IPAddress.None));

                return !hasRoutableIpv4 || !hasGateway;
            }
            catch { return false; }
        }

        public static bool IsWakeOrSuspendPaused
        {
            get
            {
                if (_isSystemSuspended) return true;
                lock (_wakeLock) { return DateTime.UtcNow < _wakeGraceUntilUtc; }
            }
        }

        public static int WakeGraceSecondsRemaining
        {
            get
            {
                if (_isSystemSuspended) return 25;
                lock (_wakeLock)
                {
                    return Math.Max(0, (int)Math.Ceiling((_wakeGraceUntilUtc - DateTime.UtcNow).TotalSeconds));
                }
            }
        }

        public static bool IsPlaceholderTarget(string? target)
        {
            if (string.IsNullOrWhiteSpace(target)) return true;
            string t = target.Trim();
            return t.Equals("Africa", StringComparison.OrdinalIgnoreCase)
                || t.Equals("Not Connected", StringComparison.OrdinalIgnoreCase)
                || t.Equals("No Wi-Fi Adapter", StringComparison.OrdinalIgnoreCase)
                || t.StartsWith("Disconnected", StringComparison.OrdinalIgnoreCase);
        }

        private bool _powerEventsSubscribed;
        public ConnectionStabilizerService()
        {
            try
            {
                SystemEvents.PowerModeChanged += OnPowerModeChanged;
                _powerEventsSubscribed = true;
            }
            catch { }
        }

        private static void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.Suspend)
            {
                NotifySystemSuspend();
            }
            else if (e.Mode == PowerModes.Resume)
            {
                NotifySystemResume(25);
            }
        }

        public void Dispose()
        {
            if (_powerEventsSubscribed)
            {
                try { SystemEvents.PowerModeChanged -= OnPowerModeChanged; } catch { }
                _powerEventsSubscribed = false;
            }
            StopKeepAlive();
            StopActiveReconnect();
        }

        // Rotating ping targets — if one is blocked by ISP we fail-over
        private static readonly string[] _pingTargets = { "1.1.1.1", "8.8.8.8", "9.9.9.9", "208.67.222.222" };
        private static readonly ConcurrentDictionary<string, long> _lastObservedSpeedByAdapter = new(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, DateTime> _last10MInvalidationByAdapter = new(StringComparer.OrdinalIgnoreCase);

        // ═══════════════════════════════════════════════════════════════════
        //  ACTIVE KEEP-ALIVE
        // ═══════════════════════════════════════════════════════════════════
        public void StartKeepAlive(ConnectionStabilizerModel model)
        {
            StopKeepAlive();
            _keepAliveCts = new CancellationTokenSource();
            var token = _keepAliveCts.Token;

            model.IsKeepAliveActive       = true;
            model.KeepAliveStatusText     = $"● Active – Pulsing every {model.KeepAliveIntervalSeconds}s → {model.KeepAliveTarget}";
            model.PacketsSent             = 0;
            model.PacketsSuccess          = 0;
            model.PacketsLost             = 0;

            Task.Run(async () =>
            {
                using var ping = new Ping();
                var scheduler = new KeepAliveScheduler();
                double totalLatency = 0;
                long totalSamples = 0;
                int pingTargetIndex = 0;

                try
                {
                    while (!token.IsCancellationRequested)
                    {
                        if (IsWakeOrSuspendPaused || !HasActiveNetwork())
                        {
                            UI(() => model.KeepAliveStatusText = IsWakeOrSuspendPaused
                                ? $"● Active – Stabilizing after system wake ({WakeGraceSecondsRemaining}s)"
                                : "● Active – Skipped: no active network adapter");
                            await Task.Delay(Math.Max(1000, model.KeepAliveIntervalSeconds * 1000), token);
                            continue;
                        }

                        string rawTarget = string.IsNullOrWhiteSpace(model.KeepAliveTarget) ? "1.1.1.1" : model.KeepAliveTarget.Trim();
                        // Strip any display suffix like "(Google DNS)" that users might type
                        string target = rawTarget.Split(new[] { ' ', '(', '\t' }, StringSplitOptions.RemoveEmptyEntries)[0];
                        int timeoutMs = Math.Clamp(ProbeTimeoutMs, 500, 10000);

                        double latencyMs = -1;
                        bool success = false;
                        string status = "Timeout";

                        // ── Primary probe ──────────────────────────────────────
                        if (model.KeepAliveMethod.Contains("TCP"))
                        {
                            latencyMs = await ProbeTcpAsync(target, 53, timeoutMs);
                            if (latencyMs < 0) latencyMs = await ProbeTcpAsync(target, 443, timeoutMs);
                            success = latencyMs >= 0;
                            status = success ? $"TCP OK  {latencyMs:F0} ms" : "TCP Timeout";
                        }
                        else if (model.KeepAliveMethod.Contains("HTTP"))
                        {
                            string probeUrl = (target.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                                               target.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                                ? target
                                : (!string.IsNullOrWhiteSpace(CaptivePortalProbeUrl)
                                    ? CaptivePortalProbeUrl
                                    : "http://www.msftconnecttest.com/connecttest.txt");

                            var (pLatency, isCaptive, redirectUrl) = await ProbeHttpAsync(probeUrl, Math.Max(timeoutMs, 2000));
                            if (pLatency < 0 && !isCaptive)
                            {
                                // Secondary fallback probe if primary failed
                                (pLatency, isCaptive, redirectUrl) = await ProbeHttpAsync("http://connectivitycheck.gstatic.com/generate_204", timeoutMs);
                            }

                            if (isCaptive)
                            {
                                latencyMs = pLatency;
                                success = false;
                                status = "⚠ Captive Portal Redirect";
                                UI(() =>
                                {
                                    model.IsCaptivePortalDetected = true;
                                    model.CaptivePortalRedirectUrl = redirectUrl ?? string.Empty;
                                    model.CaptivePortalNotice = $"⚠️ Captive Portal Login Required: {redirectUrl}";
                                });
                            }
                            else
                            {
                                latencyMs = pLatency;
                                success = latencyMs >= 0;
                                status = success ? $"{(UseHttpHeadCaptivePortal ? "HTTP HEAD" : "HTTP GET")} OK  {latencyMs:F0} ms" : "HTTP Timeout";
                                if (success && model.IsCaptivePortalDetected)
                                {
                                    UI(() =>
                                    {
                                        model.IsCaptivePortalDetected = false;
                                        model.CaptivePortalNotice = string.Empty;
                                    });
                                }
                            }
                        }
                        else // ICMP Ping (default)
                        {
                            // Try user-specified target first (if IP/host differs), then rotate fallback targets
                            var candidateTargets = new List<string>();
                            if (!string.IsNullOrWhiteSpace(target) &&
                                !target.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                            {
                                candidateTargets.Add(target);
                            }
                            for (int i = 0; i < _pingTargets.Length; i++)
                            {
                                string cand = _pingTargets[(pingTargetIndex + i) % _pingTargets.Length];
                                if (!candidateTargets.Contains(cand, StringComparer.OrdinalIgnoreCase))
                                    candidateTargets.Add(cand);
                            }

                            foreach (string t in candidateTargets)
                            {
                                try
                                {
                                    var reply = await ping.SendPingAsync(t, timeoutMs);
                                    if (reply.Status == IPStatus.Success)
                                    {
                                        latencyMs = reply.RoundtripTime;
                                        success = true;
                                        status = $"ICMP OK  {latencyMs:F0} ms  ({t})";
                                        break;
                                    }
                                }
                                catch { /* try next */ }
                            }

                            // If ICMP fully failed, try TCP fallback to avoid false-positive drops
                            if (!success)
                            {
                                latencyMs = await ProbeTcpAsync(IPAddress.TryParse(target, out _) ? target : "1.1.1.1", 443, Math.Min(timeoutMs, 1500));
                                success = latencyMs >= 0;
                                status = success ? $"TCP OK  {latencyMs:F0} ms  (ICMP blocked?)" : "All probes failed";
                            }

                            pingTargetIndex = (pingTargetIndex + 1) % _pingTargets.Length;
                        }

                        // ── Quality classification ─────────────────────────────
                        string quality = latencyMs < 0 ? "✗ No Signal"
                                       : latencyMs < 30 ? "Excellent"
                                       : latencyMs < 80 ? "Good"
                                       : latencyMs < 150 ? "Fair"
                                       : latencyMs < 300 ? "Poor"
                                       : "Very Poor";

                        // ── Flash pulse animation ──────────────────────────────
                        UI(() => model.IsPulseGlowing = true);

                        scheduler.Record(success);

                        double cap = latencyMs;
                        bool capOk = success;
                        string capSt = $"{status}  [{quality}]";
                        if (scheduler.FailureCount > 0)
                            capSt += $"  (backoff x{Math.Min(8, 1 << Math.Min(scheduler.FailureCount, 3))})";

                        UI(() =>
                        {
                            model.PacketsSent++;
                            if (capOk)
                            {
                                model.PacketsSuccess++;
                                model.CurrentLatencyMs = cap;
                                totalLatency += cap;
                                totalSamples++;
                                model.AvgLatencyMs = totalLatency / totalSamples;
                            }
                            else
                            {
                                model.PacketsLost++;
                            }

                            model.KeepAliveStatusText = $"● Active – Last: {capSt} | Loss: {model.PacketLossPercent:F1}%";

                            // Insert new heartbeat entry at front (newest first)
                            model.HeartbeatHistory.Insert(0, new HeartbeatEntry
                            {
                                Time = DateTime.Now.ToString("HH:mm:ss"),
                                LatencyMs = cap >= 0 ? cap : 0,
                                IsSuccess = capOk,
                                StatusText = capSt
                            });

                            int maxHeartbeats = model.KeepAliveLogLimit > 0 ? model.KeepAliveLogLimit : 100;
                            while (model.HeartbeatHistory.Count > maxHeartbeats)
                                model.HeartbeatHistory.RemoveAt(model.HeartbeatHistory.Count - 1);
                        });

                        await Task.Delay(140, token);
                        UI(() => model.IsPulseGlowing = false);

                        int waitMs = scheduler.NextDelayMs(model.KeepAliveIntervalSeconds);
                        await Task.Delay(waitMs, token);
                    }
                }
                catch (OperationCanceledException) { }
                finally
                {
                    UI(() =>
                    {
                        model.IsPulseGlowing = false;
                        model.IsKeepAliveActive = false;
                    });
                }
            }, token);
        }

        private static bool HasActiveNetwork()
        {
            try
            {
                return NetworkInterface.GetAllNetworkInterfaces().Any(ni =>
                    ni.OperationalStatus == OperationalStatus.Up &&
                    (ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ||
                     ni.NetworkInterfaceType == NetworkInterfaceType.Ethernet) &&
                    ni.GetIPProperties().UnicastAddresses.Any(a =>
                        a.Address.AddressFamily == AddressFamily.InterNetwork ||
                        (a.Address.AddressFamily == AddressFamily.InterNetworkV6 && !a.Address.IsIPv6LinkLocal)));
            }
            catch { return true; } // if detection fails, do not suppress the pulse
        }

        public void StopKeepAlive()
        {
            _keepAliveCts?.Cancel();
            _keepAliveCts?.Dispose();
            _keepAliveCts = null;
        }

        // ═══════════════════════════════════════════════════════════════════
        //  ACTIVE RECONNECT
        // ═══════════════════════════════════════════════════════════════════
        public void StartActiveReconnect(ConnectionStabilizerModel model)
        {
            StopActiveReconnect();
            _reconnectCts = new CancellationTokenSource();
            var token = _reconnectCts.Token;

            var (adapterName, isEthernet) = GetActiveLinkAdapterInfo(model.TargetSsid ?? "");
            string targetDisplay = !string.IsNullOrWhiteSpace(model.TargetSsid) 
                ? model.TargetSsid 
                : (isEthernet ? "Ethernet (Cable Connection)" : "Wi-Fi");

            model.IsReconnectActive  = true;
            model.ReconnectStatusText = $"Watching '{targetDisplay}' (threshold: {model.FailureThreshold} drops)";
            Log(model, $"Active Reconnect watchdog started for '{(isEthernet ? "Ethernet" : "SSID")}: {targetDisplay}' [Adapter: {adapterName}].");

            Task.Run(async () =>
            {
                try
                {
                    if (isEthernet)
                    {
                        await EnsureEthernetFullSpeedAsync(adapterName, model, forceRecheck: false, token);
                    }

                    using var ping = new Ping();
                    int fails = 0;
                    int dhcpWaitCycles = 0;
                    int checkCycle = 0;
                    DateTime lastReconnectAttempt = DateTime.MinValue;
                    DateTime lastLoopTickUtc = DateTime.UtcNow;

                    while (!token.IsCancellationRequested)
                    {
                        var nowUtc = DateTime.UtcNow;
                        if ((nowUtc - lastLoopTickUtc).TotalSeconds > 12)
                        {
                            // Detect Modern Standby / S3 sleep jumps even if PowerModeChanged arrives late
                            NotifySystemResume(25);
                            fails = 0;
                        }
                        lastLoopTickUtc = nowUtc;

                        if (IsWakeOrSuspendPaused)
                        {
                            fails = 0;
                            UI(() => model.ReconnectStatusText = $"Resuming after sleep (stabilizing Wi-Fi & DHCP {WakeGraceSecondsRemaining}s)...");
                            await Task.Delay(2000, token);
                            continue;
                        }

                        var (liveAdapter, liveIsEth) = GetActiveLinkAdapterInfo(model.TargetSsid ?? "");
                        if (!string.IsNullOrEmpty(liveAdapter))
                        {
                            adapterName = liveAdapter;
                            isEthernet = liveIsEth;
                        }
                        string cleanTarget = IsPlaceholderTarget(model.TargetSsid) ? string.Empty : model.TargetSsid!.Trim();
                        targetDisplay = !string.IsNullOrEmpty(cleanTarget)
                            ? cleanTarget
                            : (isEthernet ? "Ethernet (Cable Connection)" : "Wi-Fi");

                        if (!isEthernet && UserDisconnectedWifi)
                        {
                            fails = 0;
                            UI(() => model.ReconnectStatusText = "Standby – Wi-Fi disconnected by user");
                            await Task.Delay(2000, token);
                            continue;
                        }

                        // ── Connectivity probe (dual-target for robustness) ────
                        bool alive = await IsInternetAliveAsync(ping);

                        if (alive)
                        {
                            if (fails > 0) Log(model, $"Link recovered after {fails} missed check(s).");
                            fails = 0;
                            dhcpWaitCycles = 0;
                            if (!isEthernet) UserDisconnectedWifi = false;

                            // Periodic quality update every 10 cycles
                            if (++checkCycle % 10 == 0)
                            {
                                double lat = await MeasureBestPingAsync(ping);
                                string q = lat < 0 ? "?" : lat < 60 ? "Excellent" : lat < 150 ? "Good" : lat < 300 ? "Fair" : "Poor";
                                UI(() => model.ReconnectStatusText = $"Link Healthy – {targetDisplay}  [{q} {(lat >= 0 ? lat.ToString("F0") + " ms" : "?")}]");
                            }
                            else
                            {
                                UI(() => model.ReconnectStatusText = $"Link Healthy – {targetDisplay}");
                            }
                        }
                        else
                        {
                            if (IsSecureConnectHandoverActive)
                            {
                                fails = 0;
                                UI(() => model.ReconnectStatusText = "Paused – Secure Connect handover in progress");
                                await Task.Delay(1500, token);
                                continue;
                            }

                            if (!isEthernet && string.IsNullOrEmpty(cleanTarget))
                            {
                                fails = 0;
                                UI(() => model.ReconnectStatusText = "Standby – Connect to a Wi-Fi network first");
                                await Task.Delay(2000, token);
                                continue;
                            }

                            if (!isEthernet && IsWifiNegotiatingDhcp(adapterName) && dhcpWaitCycles < 8)
                            {
                                fails = 0;
                                dhcpWaitCycles++;
                                UI(() => model.ReconnectStatusText = $"Acquiring DHCP / Gateway after Wi-Fi link ({dhcpWaitCycles}/8)...");
                                await Task.Delay(2000, token);
                                continue;
                            }

                            // Check if we are still within the grace buffer from a previous reconnect attempt
                            int bufferSec = Math.Max(5, model.ReconnectBufferSeconds);
                            double elapsedSinceLast = (DateTime.UtcNow - lastReconnectAttempt).TotalSeconds;

                            if (elapsedSinceLast < bufferSec)
                            {
                                int secRemaining = (int)Math.Ceiling(bufferSec - elapsedSinceLast);
                                UI(() => model.ReconnectStatusText = $"Waiting for VPN / DHCP to negotiate ({secRemaining}s grace buffer)...");
                                await Task.Delay(1500, token);
                                continue;
                            }

                            fails++;
                            UI(() => model.ReconnectStatusText = $"⚠ Stalled link – {fails}/{model.FailureThreshold} drops detected");

                            if (fails >= model.FailureThreshold)
                            {
                                lastReconnectAttempt = DateTime.UtcNow;
                                fails = 0;

                                UI(() =>
                                {
                                    model.TotalDropsDetected++;
                                    model.ReconnectStatusText = "🔄 DROP DETECTED! Initiating reconnect...";
                                });

                                string target = string.IsNullOrWhiteSpace(model.TargetSsid) ? "" : model.TargetSsid.Trim();
                                bool isEthLink = isEthernet || target.Contains("Ethernet", StringComparison.OrdinalIgnoreCase);
                                Log(model, $"[DROP #{model.TotalDropsDetected}] {model.FailureThreshold} consecutive probe failures on {(isEthLink ? "Ethernet" : "Wi-Fi")}. Strategy: {model.ReconnectStrategy}");

                                // ── Execute Recovery strategies ────────────────
                                await ExecuteRecoveryAsync(model, $"Watchdog drop #{model.TotalDropsDetected}", token);
                                lastReconnectAttempt = DateTime.UtcNow;
                                fails = 0;
                            }
                        }

                        await Task.Delay(2000, token);
                    }
                }
                catch (OperationCanceledException) { }
                finally
                {
                    UI(() => model.IsReconnectActive = false);
                }
            }, token);
        }

        /// <summary>
        /// Executes the configured recovery strategy (Adapter Reset, DHCP Renew, Radio Cycle, or Fast Re-auth),
        /// holds the VPN/DHCP grace buffer, verifies restoration, and logs results.
        /// </summary>
        public async Task<bool> ExecuteRecoveryAsync(ConnectionStabilizerModel model, string reason, CancellationToken token = default)
        {
            bool isManual = reason.Contains("Manual", StringComparison.OrdinalIgnoreCase);
            var (adapterName, isEthernet) = GetActiveLinkAdapterInfo(model.TargetSsid ?? "");
            string target = IsPlaceholderTarget(model.TargetSsid) ? "" : model.TargetSsid!.Trim();
            bool isEthLink = isEthernet || target.Contains("Ethernet", StringComparison.OrdinalIgnoreCase);

            Log(model, $"[RECOVERY] Executing {model.ReconnectStrategy} on {(isEthLink ? "Ethernet" : "Wi-Fi")} (Trigger: {reason})...");

            // ── Execute Recovery strategies ────────────────
            if (isEthLink)
            {
                // Disarm any driver power throttles / 10 Mbps locks before executing recovery
                await EnsureEthernetFullSpeedAsync(adapterName, model, isManual, token);

                // ==================== ETHERNET RECONNECTION ====================
                if (model.ReconnectStrategy.Contains("Adapter Reset"))
                {
                    if (!string.IsNullOrEmpty(adapterName) && TryReserveAdapterReset(adapterName, model))
                    {
                        Log(model, $"Resetting Ethernet adapter '{adapterName}' (disable → enable)...");
                        await RunCmdAsync("netsh", "interface", "set", "interface", adapterName, "disabled");
                        try { await Task.Delay(1500, token); }
                        finally { await RunCmdAsync("netsh", "interface", "set", "interface", adapterName, "enabled"); }
                        await Task.Delay(4000, token); // Allow 4s for Gigabit/Fast-Ethernet auto-negotiation to complete
                    }
                    await RunCmdAsync("ipconfig", "/renew");
                }
                else if (model.ReconnectStrategy.Contains("DHCP"))
                {
                    Log(model, "Renewing Ethernet DHCP lease & flushing DNS...");
                    await RunCmdAsync("ipconfig", "/flushdns");
                    await RunCmdAsync("ipconfig", "/release");
                    try { await Task.Delay(800, token); }
                    finally { await RunCmdAsync("ipconfig", "/renew"); }
                }
                else // Fast Re-auth / Re-negotiate (default)
                {
                    Log(model, "Re-negotiating Ethernet link & refreshing ARP cache...");
                    await RunCmdAsync("netsh", "interface", "ip", "delete", "arpcache");
                    await RunCmdAsync("ipconfig", "/renew");
                }
            }
            else
            {
                if (!isManual && (IsSecureConnectHandoverActive || IsWakeOrSuspendPaused || UserDisconnectedWifi))
                {
                    Log(model, "[RECOVERY] Skipped Wi-Fi reset/reconnect: wake stabilization, manual disconnect, or Secure Connect handover active.");
                    return false;
                }

                // Check radio / association state before disrupting the adapter
                var wifiAdapters = NativeWlanService.EnumerateWifiInterfaces();
                var activeWifi = wifiAdapters.FirstOrDefault(w => w.Name.Equals(adapterName, StringComparison.OrdinalIgnoreCase))
                                 ?? wifiAdapters.FirstOrDefault();
                if (!isManual && activeWifi != null)
                {
                    if (activeWifi.IsSoftwareRadioOff || activeWifi.IsHardwareRadioOff)
                    {
                        Log(model, "[RECOVERY] Skipped Wi-Fi reset: Wi-Fi radio is turned OFF.");
                        return false;
                    }
                    if (activeWifi.IsConnecting)
                    {
                        Log(model, "[RECOVERY] Deferred Wi-Fi reset: adapter is currently associating/authenticating.");
                        return false;
                    }
                }

                // ==================== WI-FI RECONNECTION ====================
                if (model.ReconnectStrategy.Contains("Adapter Reset"))
                {
                    if (string.IsNullOrWhiteSpace(target) && !isManual)
                    {
                        Log(model, "[RECOVERY] Skipped Adapter Reset: no target Wi-Fi SSID configured.");
                        return false;
                    }

                    // Try soft re-association FIRST before disabling/enabling the Wi-Fi NIC.
                    if (!string.IsNullOrWhiteSpace(target))
                    {
                        Log(model, $"Attempting soft Wi-Fi reconnect to '{target}' before adapter reset...");
                        await ConnectToWifiAsync(target, adapterName);
                        await Task.Delay(3000, token);
                        var (reconnected, _) = NativeWlanService.GetCurrentConnection(adapterName);
                        if (reconnected)
                        {
                            Log(model, $"[RECOVERY] Soft reconnect succeeded for '{target}'; skipped NIC disable/enable.");
                            ClearAdapterResetHistory(adapterName);
                            goto PostRecoveryVerify;
                        }
                    }

                    if (!string.IsNullOrEmpty(adapterName) && TryReserveAdapterReset(adapterName, model))
                    {
                        Log(model, $"Resetting Wi-Fi adapter '{adapterName}' (disable → enable)...");
                        await RunCmdAsync("netsh", "interface", "set", "interface", adapterName, "disabled");
                        try { await Task.Delay(1200, token); }
                        finally { await RunCmdAsync("netsh", "interface", "set", "interface", adapterName, "enabled"); }
                        await Task.Delay(2500, token);
                    }
                    await ConnectToWifiAsync(target, adapterName);
                }
                else if (model.ReconnectStrategy.Contains("DHCP"))
                {
                    Log(model, "Reconnecting Wi-Fi and renewing DHCP lease...");
                    await ConnectToWifiAsync(target, adapterName);
                    await Task.Delay(1500, token);
                    await RunCmdAsync("ipconfig", "/release");
                    try { await Task.Delay(500, token); }
                    finally { await RunCmdAsync("ipconfig", "/renew"); }
                }
                else if (model.ReconnectStrategy.Contains("Radio"))
                {
                    Log(model, "Disconnecting then reconnecting Wi-Fi radio...");
                    await RunCmdAsync("netsh", "wlan", "disconnect");
                    await Task.Delay(1000, token);
                    await ConnectToWifiAsync(target, adapterName);
                }
                else // Fast Wi-Fi Re-auth (default)
                {
                    Log(model, $"Sending fast re-auth to AP '{target}'...");
                    await ConnectToWifiAsync(target, adapterName);
                }
            }

        PostRecoveryVerify:
            // ── Buffer / Grace Period (gives Cisco AnyConnect, VPN, DHCP handshake time to establish) ──
            int bufferSec = Math.Max(5, model.ReconnectBufferSeconds);
            Log(model, $"[BUFFER] Reconnect action executed. Holding {bufferSec}s stabilization buffer for VPN & DHCP...");
            UI(() => model.ReconnectStatusText = $"Stabilizing VPN / DHCP link ({bufferSec}s buffer)...");

            DateTime bufferEnd = DateTime.UtcNow.AddSeconds(bufferSec);
            bool restored = false;
            using var ping = new Ping();

            while (DateTime.UtcNow < bufferEnd && !token.IsCancellationRequested)
            {
                int secLeft = (int)Math.Ceiling((bufferEnd - DateTime.UtcNow).TotalSeconds);
                if (secLeft > 0)
                {
                    UI(() => model.ReconnectStatusText = $"Waiting for VPN / DHCP ({secLeft}s buffer remaining)...");
                }

                restored = await VerifyLinkRestoredAsync(ping, adapterName);
                if (restored)
                {
                    await Task.Delay(2000, token);
                    break;
                }

                await Task.Delay(1500, token);
            }

            if (restored)
            {
                ClearAdapterResetHistory(adapterName);
                UI(() =>
                {
                    model.TotalReconnected++;
                    model.LastReconnectTime = DateTime.Now.ToString("HH:mm:ss");
                    model.ReconnectStatusText = $"✓ Restored at {model.LastReconnectTime}";
                });
                string targetDisplay = !string.IsNullOrWhiteSpace(model.TargetSsid) ? model.TargetSsid.Trim() : (isEthLink ? "Ethernet" : "Active AP");
                Log(model, $"[SUCCESS] Connection successfully restored & stabilized for '{targetDisplay}' at {DateTime.Now:HH:mm:ss} (total: {model.TotalReconnected}).");
            }
            else
            {
                Log(model, $"[BUFFER COMPLETE] Link is still handshaking. Enforcing 8s cooldown before resuming watchdog...");
                UI(() => model.ReconnectStatusText = "VPN / Gateway still establishing (cooling down)...");
                await Task.Delay(8000, token);
            }

            UpdateActiveLinkSpeed(model);
            return restored;
        }

        private static async Task<bool> VerifyLinkRestoredAsync(Ping ping, string adapterName)
        {
            try
            {
                var nic = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n =>
                    n.OperationalStatus == OperationalStatus.Up &&
                    (string.IsNullOrWhiteSpace(adapterName) || n.Name.Equals(adapterName, StringComparison.OrdinalIgnoreCase)) &&
                    (n.NetworkInterfaceType == NetworkInterfaceType.Ethernet || n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211));
                if (nic == null) return false;

                var props = nic.GetIPProperties();
                bool hasIp = props.UnicastAddresses.Any(a =>
                    a.Address.AddressFamily == AddressFamily.InterNetwork ||
                    (a.Address.AddressFamily == AddressFamily.InterNetworkV6 && !a.Address.IsIPv6LinkLocal));
                bool hasGateway = props.GatewayAddresses.Any(g =>
                    !g.Address.Equals(IPAddress.Any) && !g.Address.Equals(IPAddress.IPv6Any));
                bool hasDns = props.DnsAddresses.Any(d =>
                    d.AddressFamily == AddressFamily.InterNetwork || d.AddressFamily == AddressFamily.InterNetworkV6);
                if (!hasIp || !hasGateway || !hasDns) return false;

                return await IsInternetAliveAsync(ping).ConfigureAwait(false);
            }
            catch { return false; }
        }

        /// <summary>
        /// Manually triggers an immediate connection reconnect/reset on demand from the UI button.
        /// </summary>
        public async Task<bool> TriggerManualReconnectAsync(ConnectionStabilizerModel model)
        {
            if (model.IsManualReconnecting) return false;
            model.IsManualReconnecting = true;
            try
            {
                Log(model, $"[MANUAL RESET] Manual connection reset triggered by user ({model.ReconnectStrategy}).");
                EthernetSpeedOptimizer.InvalidateAuditCache();
                UI(() => model.ReconnectStatusText = "⚡ Executing manual reconnect & adapter reset...");
                bool ok = await ExecuteRecoveryAsync(model, "Manual Reset Button", CancellationToken.None);
                return ok;
            }
            catch (Exception ex)
            {
                Log(model, $"[MANUAL RESET ERROR] {ex.Message}");
                return false;
            }
            finally
            {
                model.IsManualReconnecting = false;
            }
        }

        /// <summary>
        /// Discovers the active physical network adapter (Ethernet or Wi-Fi) carrying live internet traffic
        /// and calculates its real-time negotiated link speed (1.0 Gbps, 100 Mbps, etc.).
        /// Prevents misidentifying 10 Mbps virtual VPN/TAP/Bluetooth adapters as physical Ethernet.
        /// </summary>
        public void UpdateActiveLinkSpeed(ConnectionStabilizerModel model)
        {
            try
            {
                var ifaces = NetworkInterface.GetAllNetworkInterfaces();
                var physical = ifaces.Where(i => i.OperationalStatus == OperationalStatus.Up && !IsVirtualOrDummyAdapter(i)).ToList();

                // 1. Prioritize physical adapter holding the active IPv4 Default Gateway (carrying live internet traffic)
                var gatewayAdapter = physical.FirstOrDefault(i =>
                {
                    try
                    {
                        var props = i.GetIPProperties();
                        return props != null && props.GatewayAddresses != null &&
                               props.GatewayAddresses.Any(g => g.Address != null &&
                                                              g.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork &&
                                                              !g.Address.Equals(System.Net.IPAddress.Any) &&
                                                              !g.Address.Equals(System.Net.IPAddress.None));
                    }
                    catch { return false; }
                });

                var activeEth = physical.FirstOrDefault(i => i.NetworkInterfaceType == NetworkInterfaceType.Ethernet);
                var activeWifi = physical.FirstOrDefault(i => i.NetworkInterfaceType == NetworkInterfaceType.Wireless80211);

                // Priority: Active Gateway adapter > Physical Ethernet > Physical Wi-Fi > Fallback non-virtual
                var primary = gatewayAdapter ?? activeEth ?? activeWifi ?? ifaces.FirstOrDefault(i => i.OperationalStatus == OperationalStatus.Up && !IsVirtualOrDummyAdapter(i));
                if (primary != null)
                {
                    long speedBps = primary.Speed;
                    bool isEth = primary.NetworkInterfaceType == NetworkInterfaceType.Ethernet;
                    string speedFormatted;

                    if (speedBps >= 1_000_000_000)
                    {
                        speedFormatted = $"{speedBps / 1_000_000_000.0:0.#} Gbps";
                    }
                    else if (speedBps >= 100_000_000)
                    {
                        speedFormatted = $"{speedBps / 1_000_000.0:0} Mbps";
                    }
                    else if (speedBps > 10_000_000)
                    {
                        speedFormatted = $"{speedBps / 1_000_000.0:0} Mbps";
                    }
                    else if (speedBps == 10_000_000)
                    {
                        bool isGigabitCapable = primary.Description.Contains("GbE", StringComparison.OrdinalIgnoreCase) ||
                                                primary.Description.Contains("Gigabit", StringComparison.OrdinalIgnoreCase) ||
                                                primary.Description.Contains("1000", StringComparison.OrdinalIgnoreCase) ||
                                                primary.Description.Contains("Realtek PCIe GbE", StringComparison.OrdinalIgnoreCase) ||
                                                primary.Description.Contains("Intel(R) Ethernet", StringComparison.OrdinalIgnoreCase);
                        if (isGigabitCapable)
                        {
                            // Invalidate session cache only on transition into 10 Mbps or after 10-minute backoff per adapter
                            // Prevents continuous cache thrashing on genuinely 10 Mbps switches/cables
                            _lastObservedSpeedByAdapter.TryGetValue(primary.Name, out long lastSpeed);
                            _last10MInvalidationByAdapter.TryGetValue(primary.Name, out DateTime last10MTime);

                            if (lastSpeed != 10_000_000 || (DateTime.UtcNow - last10MTime) > TimeSpan.FromMinutes(10))
                            {
                                _last10MInvalidationByAdapter[primary.Name] = DateTime.UtcNow;
                                EthernetSpeedOptimizer.InvalidateAuditCache(primary.Name);
                            }
                        }
                        speedFormatted = isGigabitCapable ? "10 Mbps (Check cable/port)" : "10 Mbps";
                    }
                    else if (speedBps > 0)
                    {
                        speedFormatted = $"{speedBps / 1_000.0:0} Kbps";
                    }
                    else
                    {
                        speedFormatted = "No Link";
                    }

                    _lastObservedSpeedByAdapter[primary.Name] = speedBps;

                    string ifType = isEth ? "Ethernet" : "Wi-Fi";
                    // Show the SSID the adapter is actually connected to; TargetSsid is the
                    // stabilizer's watched network and goes stale when the link changes.
                    string netName = isEth
                        ? primary.Name
                        : (GetLiveWifiSsid() ?? (string.IsNullOrWhiteSpace(model.TargetSsid) ? primary.Name : model.TargetSsid));
                    string detail = speedBps <= 0 
                        ? $"(No active link on {primary.Name})" 
                        : (isEth ? $"(Ethernet: {primary.Name})" : $"(Wi-Fi: {netName})");

                    UI(() =>
                    {
                        model.ActiveLinkSpeedText = speedFormatted;
                        model.ActiveInterfaceType = ifType;
                        model.ActiveNetworkName = netName;
                        model.ActiveSpeedSummaryDetail = detail;
                    });
                }
                else
                {
                    UI(() =>
                    {
                        model.ActiveLinkSpeedText = "No Link";
                        model.ActiveInterfaceType = "None";
                        model.ActiveSpeedSummaryDetail = "(No active link)";
                    });
                }
            }
            catch { }
        }

        private static bool IsVirtualOrDummyAdapter(NetworkInterface i)
        {
            if (i.Name.Contains('*')) return true;
            string desc = i.Description ?? "";
            string name = i.Name ?? "";
            return desc.Contains("Virtual", StringComparison.OrdinalIgnoreCase)
                || desc.Contains("Loopback", StringComparison.OrdinalIgnoreCase)
                || desc.Contains("Pseudo", StringComparison.OrdinalIgnoreCase)
                || desc.Contains("TAP", StringComparison.OrdinalIgnoreCase)
                || desc.Contains("VPN", StringComparison.OrdinalIgnoreCase)
                || desc.Contains("AnyConnect", StringComparison.OrdinalIgnoreCase)
                || desc.Contains("WireGuard", StringComparison.OrdinalIgnoreCase)
                || desc.Contains("Tunnel", StringComparison.OrdinalIgnoreCase)
                || desc.Contains("Tailscale", StringComparison.OrdinalIgnoreCase)
                || desc.Contains("ZeroTier", StringComparison.OrdinalIgnoreCase)
                || desc.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase)
                || desc.Contains("VMware", StringComparison.OrdinalIgnoreCase)
                || desc.Contains("VirtualBox", StringComparison.OrdinalIgnoreCase)
                || desc.Contains("Bluetooth", StringComparison.OrdinalIgnoreCase)
                || desc.Contains("PANGP", StringComparison.OrdinalIgnoreCase)
                || desc.Contains("WFP", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Bluetooth", StringComparison.OrdinalIgnoreCase)
                || name.Contains("vEthernet", StringComparison.OrdinalIgnoreCase);
        }

        public void StopActiveReconnect()
        {
            _reconnectCts?.Cancel();
            _reconnectCts?.Dispose();
            _reconnectCts = null;
        }

        // ═══════════════════════════════════════════════════════════════════
        //  HELPERS
        // ═══════════════════════════════════════════════════════════════════

        /// <summary>Probes two DNS servers; returns true if at least one responds.</summary>
        private static async Task<bool> IsInternetAliveAsync(Ping ping)
        {
            // Try ICMP first to two independent anycast DNS resolvers
            foreach (string t in new[] { "1.1.1.1", "8.8.8.8" })
            {
                try
                {
                    var r = await ping.SendPingAsync(t, 1000);
                    if (r.Status == IPStatus.Success) return true;
                }
                catch { }
            }

            // ICMP fully failed — try TCP to Cloudflare port 443 as final check
            double tcp = await ProbeTcpAsync("1.1.1.1", 443, 1200);
            return tcp >= 0;
        }

        private static async Task<double> MeasureBestPingAsync(Ping ping)
        {
            var results = new System.Collections.Generic.List<double>();
            foreach (string t in _pingTargets)
            {
                try
                {
                    var r = await ping.SendPingAsync(t, 800);
                    if (r.Status == IPStatus.Success) results.Add(r.RoundtripTime);
                }
                catch { }
            }
            return results.Count > 0 ? results.Min() : -1;
        }

        private static string? GetLiveWifiSsid()
        {
            try
            {
                var (connected, ssid) = NativeWlanService.GetCurrentConnection();
                if (connected && !string.IsNullOrWhiteSpace(ssid)) return ssid.Trim();
            }
            catch { }
            return null;
        }

        private static (string name, bool isEthernet) GetActiveLinkAdapterInfo(string target)
        {
            try
            {
                var ifaces = NetworkInterface.GetAllNetworkInterfaces();
                var physical = ifaces.Where(i => !IsVirtualOrDummyAdapter(i)).ToList();

                bool targetEthernet = target.Contains("Ethernet", StringComparison.OrdinalIgnoreCase);

                if (targetEthernet)
                {
                    var eth = physical.FirstOrDefault(i => i.NetworkInterfaceType == NetworkInterfaceType.Ethernet 
                        && i.OperationalStatus == OperationalStatus.Up);
                    if (eth != null) return (eth.Name, true);

                    var ethFallback = physical.FirstOrDefault(i => i.NetworkInterfaceType == NetworkInterfaceType.Ethernet);
                    if (ethFallback != null) return (ethFallback.Name, true);
                }

                // Check active adapter with Default Gateway first (carrying live internet traffic)
                var gatewayAdapter = physical.FirstOrDefault(i =>
                {
                    try
                    {
                        if (i.OperationalStatus != OperationalStatus.Up) return false;
                        var props = i.GetIPProperties();
                        return props != null && props.GatewayAddresses != null &&
                               props.GatewayAddresses.Any(g => g.Address != null &&
                                                              g.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork &&
                                                              !g.Address.Equals(System.Net.IPAddress.Any) &&
                                                              !g.Address.Equals(System.Net.IPAddress.None));
                    }
                    catch { return false; }
                });

                if (gatewayAdapter != null)
                {
                    bool isEth = gatewayAdapter.NetworkInterfaceType == NetworkInterfaceType.Ethernet;
                    return (gatewayAdapter.Name, isEth);
                }

                // Check active Wi-Fi connection
                var wifi = physical.FirstOrDefault(i => i.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 
                    && i.OperationalStatus == OperationalStatus.Up);
                if (wifi != null && !targetEthernet)
                {
                    return (wifi.Name, false);
                }

                // Check active Ethernet connection
                var activeEth = physical.FirstOrDefault(i => i.NetworkInterfaceType == NetworkInterfaceType.Ethernet 
                    && i.OperationalStatus == OperationalStatus.Up);
                if (activeEth != null)
                {
                    return (activeEth.Name, true);
                }

                // Fallbacks
                var fallbackWifi = physical.FirstOrDefault(i => i.NetworkInterfaceType == NetworkInterfaceType.Wireless80211);
                if (fallbackWifi != null) return (fallbackWifi.Name, false);

                var fallbackEth = physical.FirstOrDefault(i => i.NetworkInterfaceType == NetworkInterfaceType.Ethernet);
                if (fallbackEth != null) return (fallbackEth.Name, true);
            }
            catch { }
            return (string.Empty, false);
        }

        private static async Task<double> ProbeTcpAsync(string host, int port, int timeoutMs)
        {
            try
            {
                var sw = Stopwatch.StartNew();
                using var client = new TcpClient();
                using var cts    = new CancellationTokenSource(timeoutMs);
                await client.ConnectAsync(host, port, cts.Token);
                sw.Stop();
                return sw.Elapsed.TotalMilliseconds;
            }
            catch { return -1; }
        }

        private static async Task<(double latencyMs, bool isCaptive, string? redirectUrl)> ProbeHttpAsync(string url, int timeoutMs)
        {
            try
            {
                var sw = Stopwatch.StartNew();
                using var cts = new CancellationTokenSource(timeoutMs);
                HttpMethod method = UseHttpHeadCaptivePortal ? HttpMethod.Head : HttpMethod.Get;
                using var req = new HttpRequestMessage(method, url);
                req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64)");
                req.Headers.TryAddWithoutValidation("Cache-Control", "no-cache");
                using var resp = await _probeClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);

                if (method == HttpMethod.Head &&
                    (resp.StatusCode == HttpStatusCode.MethodNotAllowed || resp.StatusCode == HttpStatusCode.Forbidden))
                {
                    using var getReq = new HttpRequestMessage(HttpMethod.Get, url);
                    getReq.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64)");
                    getReq.Headers.TryAddWithoutValidation("Cache-Control", "no-cache");
                    using var getResp = await _probeClient.SendAsync(getReq, HttpCompletionOption.ResponseHeadersRead, cts.Token);
                    sw.Stop();
                    return InterpretProbeResponse(getResp, sw.Elapsed.TotalMilliseconds);
                }

                sw.Stop();
                return InterpretProbeResponse(resp, sw.Elapsed.TotalMilliseconds);
            }
            catch { return (-1, false, null); }
        }

        private static (double latencyMs, bool isCaptive, string? redirectUrl) InterpretProbeResponse(HttpResponseMessage resp, double elapsedMs)
        {
            int code = (int)resp.StatusCode;
            if (AutoDetectCaptivePortalRedirect && (code == 301 || code == 302 || code == 307 || code == 308))
            {
                string? loc = resp.Headers.Location?.ToString();
                return (elapsedMs, true, loc);
            }

            if (resp.IsSuccessStatusCode)
            {
                return (elapsedMs, false, null);
            }

            return (-1, false, null);
        }

        private static void Log(ConnectionStabilizerModel model, string message)
        {
            UI(() =>
            {
                model.ReconnectLogs.Insert(0, $"[{DateTime.Now:HH:mm:ss}] {message}");
                int maxLogs = model.ReconnectLogLimit > 0 ? model.ReconnectLogLimit : 100;
                while (model.ReconnectLogs.Count > maxLogs)
                    model.ReconnectLogs.RemoveAt(model.ReconnectLogs.Count - 1);
            });
        }

        private static async Task RunCmdAsync(string exe, params string[] args)
        {
            await ProcessRunner.RunAsync(exe, args, timeoutMs: 8000).ConfigureAwait(false);
        }

        /// <summary>Connects by SSID first, falling back to app-saved Secure Connect profile when Windows profile is absent.</summary>
        private static async Task ConnectToWifiAsync(string ssid, string adapterName)
        {
            if (string.IsNullOrWhiteSpace(ssid)) return;
            bool isWifiAdapter = !string.IsNullOrWhiteSpace(adapterName) &&
                NetworkInterface.GetAllNetworkInterfaces().Any(n =>
                    n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 &&
                    n.Name.Equals(adapterName, StringComparison.OrdinalIgnoreCase));

            var args = new List<string> { "wlan", "connect", $"ssid={ssid}" };
            if (isWifiAdapter) args.Add($"interface={adapterName}");
            var procRes = await ProcessRunner.RunAsync("netsh", args.ToArray(), timeoutMs: 8000).ConfigureAwait(false);
            if (!procRes.Completed || procRes.ExitCode != 0)
            {
                await SecureConnectService.ConnectToProfileAsync(ssid, isWifiAdapter ? adapterName : null).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Caps adapter disable/enable cycles to 3 per 10 minutes so a persistently failing
        /// link cannot be thrashed into an unusable state.
        /// </summary>
        private static bool TryReserveAdapterReset(string adapterName, ConnectionStabilizerModel model)
        {
            if (string.IsNullOrEmpty(adapterName)) return false;
            var now = DateTime.UtcNow;
            lock (_adapterResetLock)
            {
                _adapterResetHistory.TryGetValue(adapterName, out var hist);
                bool withinWindow = (now - hist.LastAttempt) < TimeSpan.FromMinutes(10);
                if (withinWindow && hist.Attempts >= 3)
                {
                    Log(model, $"[BACKOFF] Adapter reset throttled for '{adapterName}' (3 attempts in 10 min). Using fast re-auth instead.");
                    return false;
                }
                _adapterResetHistory[adapterName] = (withinWindow ? hist.Attempts + 1 : 1, now);
                return true;
            }
        }

        private static void ClearAdapterResetHistory(string adapterName)
        {
            if (string.IsNullOrEmpty(adapterName)) return;
            lock (_adapterResetLock)
            {
                _adapterResetHistory.Remove(adapterName);
            }
        }

        /// <summary>
        /// Audits and optimizes physical Ethernet adapters to permanently prevent 10 Mbps link throttling.
        /// Disarms Realtek/Intel power-saving mechanisms (WOL &amp; Shutdown Link Speed downshift, Green Ethernet,
        /// Energy-Efficient Ethernet, Advanced EEE, Power Saving Mode, Gigabit Lite, and Auto Disable Gigabit)
        /// and ensures Speed &amp; Duplex is set to Auto Negotiation.
        /// 
        /// Respects the user's PreserveGigabitLinkSpeed opt-in preference and leverages session caching.
        /// </summary>
        public static async Task EnsureEthernetFullSpeedAsync(
            string? adapterName = null,
            ConnectionStabilizerModel? model = null,
            bool forceRecheck = false,
            CancellationToken token = default)
        {
            if (model != null && !model.PreserveGigabitLinkSpeed)
            {
                return;
            }

            try
            {
                await EthernetSpeedOptimizer.AuditAndOptimizeAsync(
                    adapterName,
                    msg => { if (model != null) Log(model, msg); },
                    forceRecheck,
                    token).ConfigureAwait(false);
            }
            catch { }
        }

        private static void UI(Action a)
        {
            if (Application.Current != null && Application.Current.Dispatcher != null)
            {
                try
                {
                    Application.Current.Dispatcher.BeginInvoke(a);
                }
                catch { }
            }
            else
            {
                try { a(); } catch { }
            }
        }
    }
}
