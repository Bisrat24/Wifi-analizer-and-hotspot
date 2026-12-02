using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using WifiAnalyzerHotspot.Models;

namespace WifiAnalyzerHotspot.Services
{
    public class NetworkSettingsService
    {
        private static readonly string SettingsDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WifiAnalyzerHotspot");
        private static readonly string SettingsFilePath = Path.Combine(SettingsDirectory, "settings.json");
        private const string StartupTaskName = "WifiAnalyzerHotspot";

        // Captured before any app-level override so disabling the proxy can restore it.
        private static readonly IWebProxy OriginalDefaultProxy = HttpClient.DefaultProxy;

        private readonly HttpClient _dohClient;

        public NetworkSettingsService()
        {
            _dohClient = new HttpClient(new SocketsHttpHandler
            {
                ConnectTimeout = TimeSpan.FromSeconds(3),
                PooledConnectionLifetime = TimeSpan.FromMinutes(2)
            })
            {
                Timeout = TimeSpan.FromSeconds(5)
            };
            _dohClient.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "WifiAnalyzerHotspot/1.2.5");
        }

        // ==================== PERSISTENCE ====================
        private static readonly object _saveLock = new();

        public AppSettingsModel LoadSettings()
        {
            lock (_saveLock)
            {
                try
                {
                    if (File.Exists(SettingsFilePath))
                    {
                        string json = File.ReadAllText(SettingsFilePath);
                        var loaded = JsonSerializer.Deserialize<AppSettingsModel>(json);
                        if (loaded != null)
                        {
                            // One-time migration for v1.3.1 profiles: ensure opt-in defaults to false
                            if (!loaded.HasMigratedGigabitOptIn)
                            {
                                loaded.PreserveGigabitLinkSpeed = false;
                                loaded.HasMigratedGigabitOptIn = true;
                            }

                            // Load backed up original driver values into optimizer memory
                            EthernetSpeedOptimizer.LoadOriginalValuesBackup(loaded.OriginalDriverPropertiesBackup);
                            EthernetSpeedOptimizer.HasModifiedDriverProperties = loaded.HasModifiedDriverProperties;
                            TcpGamingOptimizer.LoadOriginalTcpBackup(loaded.OriginalTcpSettingsBackup);

                            // Normalize legacy/renamed Bufferbloat target strings
                            if (!string.IsNullOrWhiteSpace(loaded.BufferbloatTarget))
                            {
                                if (loaded.BufferbloatTarget.Contains("Entire PC", StringComparison.OrdinalIgnoreCase))
                                {
                                    loaded.BufferbloatTarget = "Entire PC Uplink (All Adapters)";
                                }
                                else if (!loaded.BufferbloatTarget.Equals("Hotspot Only", StringComparison.OrdinalIgnoreCase))
                                {
                                    loaded.BufferbloatTarget = "Hotspot Only";
                                }
                            }

                            loaded.ProxyPassword = DpapiSecret.Unprotect(loaded.ProxyPassword);
                            loaded.HotspotPassword = DpapiSecret.Unprotect(loaded.HotspotPassword);
                            ApplyProxy(loaded);
                            bool isActuallyEnabledInOs = IsWindowsStartupEnabled();
                            if (loaded.StartWithWindows && !isActuallyEnabledInOs)
                            {
                                _lastConfiguredStartupEnabled = null;
                            }
                            else
                            {
                                _lastConfiguredStartupEnabled = loaded.StartWithWindows;
                            }
                            _lastConfiguredStartupMinimized = loaded.StartMinimized;
                            _lastConfiguredExePath = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "WifiAnalyzerHotspot.exe");
                            return loaded;
                        }
                    }
                }
                catch { }

                // Fresh profile (no prior settings file): start with migration flag set so user's explicit choices persist
                var defaults = new AppSettingsModel { HasMigratedGigabitOptIn = true };
                ApplyProxy(defaults);
                return defaults;
            }
        }

        public void SaveSettings(AppSettingsModel settings, Action<bool, string>? onStartupConfigured = null)
        {
            lock (_saveLock)
            {
                try
                {
                    // Ensure migration flag is set on any saved settings
                    settings.HasMigratedGigabitOptIn = true;

                    // Sync current driver backup and modified state into settings model for persistence
                    settings.OriginalDriverPropertiesBackup = new(EthernetSpeedOptimizer.GetOriginalValuesBackup(), StringComparer.OrdinalIgnoreCase);
                    settings.HasModifiedDriverProperties = EthernetSpeedOptimizer.HasModifiedDriverProperties;
                    settings.OriginalTcpSettingsBackup = new(TcpGamingOptimizer.GetOriginalTcpBackup(), StringComparer.OrdinalIgnoreCase);

                    Directory.CreateDirectory(SettingsDirectory);
                    var options = new JsonSerializerOptions { WriteIndented = true };
                    string json;
                    if (JsonSerializer.SerializeToNode(settings, options) is System.Text.Json.Nodes.JsonObject node)
                    {
                        node["ProxyPassword"] = DpapiSecret.Protect(settings.ProxyPassword);
                        node["HotspotPassword"] = DpapiSecret.Protect(settings.HotspotPassword);
                        json = node.ToJsonString(options);
                    }
                    else
                    {
                        json = JsonSerializer.Serialize(settings, options);
                    }

                    // Atomic write to prevent file corruption or racing reads
                    string tempPath = SettingsFilePath + ".tmp";
                    File.WriteAllText(tempPath, json);
                    File.Move(tempPath, SettingsFilePath, overwrite: true);

                    ApplyProxy(settings);
                    ConfigureWindowsStartup(settings.StartWithWindows, settings.StartMinimized, onStartupConfigured);
                }
                catch { }
            }
        }

        // ==================== WINDOWS STARTUP SCHEDULED TASK ====================
        // A highest-privileges logon task starts the app elevated without a UAC prompt.
        // The legacy HKCU Run entry is removed so startup is not triggered twice.
        private static readonly object _startupLock = new();
        private static string? _lastConfiguredExePath = null;
        private static bool? _lastConfiguredStartupEnabled = null;
        private static bool? _lastConfiguredStartupMinimized = null;

        public static void ConfigureWindowsStartup(bool enable, bool startMinimized, Action<bool, string>? onComplete = null)
        {
            string exePath = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "WifiAnalyzerHotspot.exe");

            lock (_startupLock)
            {
                if (_lastConfiguredStartupEnabled == enable &&
                    _lastConfiguredStartupMinimized == startMinimized &&
                    string.Equals(_lastConfiguredExePath, exePath, StringComparison.OrdinalIgnoreCase))
                {
                    onComplete?.Invoke(true, enable
                        ? $"Windows startup active ({(startMinimized ? "minimized to tray" : "normal window")})"
                        : "Windows startup disabled");
                    return; // State unchanged; eliminate redundant schtasks.exe process spawn
                }
            }

            Task.Run(() =>
            {
                lock (_startupLock)
                {
                    if (_lastConfiguredStartupEnabled == enable &&
                        _lastConfiguredStartupMinimized == startMinimized &&
                        string.Equals(_lastConfiguredExePath, exePath, StringComparison.OrdinalIgnoreCase))
                    {
                        return;
                    }
                    try
                    {
                        try
                        {
                            using var runKey = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", true);
                            runKey?.DeleteValue(StartupTaskName, false);
                        }
                        catch { }

                        var psi = new ProcessStartInfo
                        {
                            FileName = "schtasks.exe",
                            UseShellExecute = false,
                            CreateNoWindow = true,
                            RedirectStandardOutput = true,
                            RedirectStandardError = true
                        };

                        if (enable)
                        {
                            psi.ArgumentList.Add("/Create");
                            psi.ArgumentList.Add("/TN");
                            psi.ArgumentList.Add(StartupTaskName);
                            psi.ArgumentList.Add("/SC");
                            psi.ArgumentList.Add("ONLOGON");
                            psi.ArgumentList.Add("/RL");
                            psi.ArgumentList.Add("HIGHEST");
                            psi.ArgumentList.Add("/TR");
                            psi.ArgumentList.Add(startMinimized ? $"\"{exePath}\" --minimized" : $"\"{exePath}\"");
                            psi.ArgumentList.Add("/F");
                        }
                        else
                        {
                            psi.ArgumentList.Add("/Delete");
                            psi.ArgumentList.Add("/TN");
                            psi.ArgumentList.Add(StartupTaskName);
                            psi.ArgumentList.Add("/F");
                        }

                        using var p = Process.Start(psi);
                        if (p == null)
                        {
                            onComplete?.Invoke(false, "Could not start schtasks.exe");
                            return;
                        }
                        _ = p.StandardOutput.ReadToEndAsync();
                        string errText = string.Empty;
                        var errTask = p.StandardError.ReadToEndAsync();
                        bool exited = p.WaitForExit(8000);
                        if (!exited)
                        {
                            try { p.Kill(true); } catch { }
                            onComplete?.Invoke(false, "Startup task configuration timed out.");
                            return;
                        }
                        try { errText = errTask.GetAwaiter().GetResult().Trim(); } catch { }

                        if (p.ExitCode == 0 || (!enable && errText.Contains("cannot find", StringComparison.OrdinalIgnoreCase)))
                        {
                            _lastConfiguredStartupEnabled = enable;
                            _lastConfiguredStartupMinimized = startMinimized;
                            _lastConfiguredExePath = exePath;
                            onComplete?.Invoke(true, enable
                                ? $"✓ Scheduled elevated startup task created ({(startMinimized ? "minimized" : "windowed")})"
                                : "✓ Windows startup task removed");
                        }
                        else
                        {
                            onComplete?.Invoke(false, $"Startup task error (exit {p.ExitCode}): {(string.IsNullOrWhiteSpace(errText) ? "Run as Administrator" : errText)}");
                        }
                    }
                    catch (Exception ex)
                    {
                        onComplete?.Invoke(false, $"Startup configuration error: {ex.Message}");
                    }
                }
            });
        }

        public static bool IsWindowsStartupEnabled()
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", false);
                if (key?.GetValue(StartupTaskName) != null) return true;
            }
            catch { }

            try
            {
                using var taskKey = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                    $@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Schedule\TaskCache\Tree\{StartupTaskName}", false);
                if (taskKey != null) return true;
            }
            catch { }

            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "schtasks.exe",
                    Arguments = $"/Query /TN {StartupTaskName}",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                using var p = Process.Start(psi);
                if (p == null) return false;
                _ = p.StandardOutput.ReadToEndAsync();
                _ = p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(4000))
                {
                    try { p.Kill(true); } catch { }
                    return false;
                }
                return p.ExitCode == 0;
            }
            catch { return false; }
        }

        // ==================== PROXY APPLICATION & TESTING ====================
        public void ApplyProxy(AppSettingsModel settings)
        {
            try
            {
                if (settings.IsProxyEnabled)
                {
                    if (settings.ProxyType.Contains("System", StringComparison.OrdinalIgnoreCase))
                    {
                        HttpClient.DefaultProxy = WebRequest.GetSystemWebProxy();
                    }
                    else
                    {
                        var proxyUri = new Uri($"http://{settings.ProxyHost.Trim()}:{settings.ProxyPort}");
                        var proxy = new WebProxy(proxyUri, settings.ProxyBypassLocal);
                        if (!string.IsNullOrWhiteSpace(settings.ProxyUsername))
                        {
                            proxy.Credentials = new NetworkCredential(settings.ProxyUsername.Trim(), settings.ProxyPassword ?? "");
                        }
                        HttpClient.DefaultProxy = proxy;
                    }
                }
                else
                {
                    HttpClient.DefaultProxy = OriginalDefaultProxy;
                }
            }
            catch { }
        }

        public async Task<(bool success, double latencyMs, string message)> TestProxyAsync(AppSettingsModel settings)
        {
            try
            {
                var handler = new HttpClientHandler { UseProxy = true };
                if (settings.ProxyType.Contains("System", StringComparison.OrdinalIgnoreCase))
                {
                    handler.Proxy = WebRequest.GetSystemWebProxy();
                }
                else
                {
                    var proxyUri = new Uri($"http://{settings.ProxyHost.Trim()}:{settings.ProxyPort}");
                    var proxy = new WebProxy(proxyUri, settings.ProxyBypassLocal);
                    if (!string.IsNullOrWhiteSpace(settings.ProxyUsername))
                    {
                        proxy.Credentials = new NetworkCredential(settings.ProxyUsername.Trim(), settings.ProxyPassword ?? "");
                    }
                    handler.Proxy = proxy;
                }

                using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) };
                var sw = Stopwatch.StartNew();
                using var cts = new CancellationTokenSource(5000);
                using var req = new HttpRequestMessage(HttpMethod.Head, "http://www.msftconnecttest.com/connecttest.txt");
                using var resp = await client.SendAsync(req, cts.Token);
                sw.Stop();

                if (resp.IsSuccessStatusCode)
                {
                    return (true, sw.Elapsed.TotalMilliseconds, $"✓ Proxy Connected! Latency: {sw.Elapsed.TotalMilliseconds:F0} ms (HTTP {(int)resp.StatusCode})");
                }
                return (false, sw.Elapsed.TotalMilliseconds, $"⚠ Proxy responded with HTTP {(int)resp.StatusCode} {resp.ReasonPhrase}");
            }
            catch (Exception ex)
            {
                return (false, 0, $"✗ Proxy Connection Failed: {ex.Message}");
            }
        }

        // ==================== SECURE DNS (DoH) TESTING & ADAPTER SETUP ====================
        public async Task<(bool success, double latencyMs, string resolvedIp, string message)> TestDohAsync(string dohUrl, string hostToResolve = "cloudflare.com")
        {
            try
            {
                var sw = Stopwatch.StartNew();
                string queryUrl = dohUrl.Contains("?")
                    ? $"{dohUrl}&name={hostToResolve}&type=A"
                    : $"{dohUrl}?name={hostToResolve}&type=A";

                using var req = new HttpRequestMessage(HttpMethod.Get, queryUrl);
                req.Headers.TryAddWithoutValidation("Accept", "application/dns-json");

                using var cts = new CancellationTokenSource(4000);
                using var resp = await _dohClient.SendAsync(req, cts.Token);
                sw.Stop();

                if (resp.IsSuccessStatusCode)
                {
                    string body = await resp.Content.ReadAsStringAsync(cts.Token);
                    string ip = ExtractIpFromDnsJson(body);
                    return (true, sw.Elapsed.TotalMilliseconds, ip, $"✓ DoH Query Successful ({sw.Elapsed.TotalMilliseconds:F0} ms) • Resolved {hostToResolve} → {ip}");
                }
                return (false, sw.Elapsed.TotalMilliseconds, "", $"⚠ DoH Query Failed: HTTP {(int)resp.StatusCode}");
            }
            catch (Exception ex)
            {
                return (false, 0, "", $"✗ DoH Test Error: {ex.Message}");
            }
        }

        private static string ExtractIpFromDnsJson(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("Answer", out var answer) && answer.GetArrayLength() > 0)
                {
                    foreach (var item in answer.EnumerateArray())
                    {
                        if (item.TryGetProperty("data", out var dataProp))
                        {
                            string data = dataProp.GetString() ?? "";
                            if (IPAddress.TryParse(data, out _))
                            {
                                return data;
                            }
                        }
                    }
                }
            }
            catch { }
            return "Active (Resolved)";
        }

        public async Task<(bool success, string message)> ApplyDnsToAdapterAsync(
            string? adapterName,
            string provider,
            bool enableDohEncryption = false,
            string? customDohUrl = null)
        {
            if (string.IsNullOrWhiteSpace(adapterName))
                return (false, "No active network adapter found to configure.");

            string primaryIp = "1.1.1.1";
            string secondaryIp = "1.0.0.1";
            string dohTemplate = "https://cloudflare-dns.com/dns-query";

            if (provider.Contains("Google"))
            {
                primaryIp = "8.8.8.8";
                secondaryIp = "8.8.4.4";
                dohTemplate = "https://dns.google/dns-query";
            }
            else if (provider.Contains("Quad9"))
            {
                primaryIp = "9.9.9.9";
                secondaryIp = "149.112.112.112";
                dohTemplate = "https://dns.quad9.net/dns-query";
            }
            else if (provider.Contains("AdGuard"))
            {
                primaryIp = "94.140.14.14";
                secondaryIp = "94.140.15.15";
                dohTemplate = "https://dns.adguard-dns.com/dns-query";
            }
            else if (!string.IsNullOrWhiteSpace(customDohUrl))
            {
                dohTemplate = customDohUrl.Trim();
            }

            try
            {
                bool dohApplied = false;
                await Task.Run(async () =>
                {
                    await ProcessRunner.RunAsync("netsh", new[] { "interface", "ipv4", "set", "dnsservers", $"name={adapterName}", "static", primaryIp, "primary", "validate=no" }, timeoutMs: 4000).ConfigureAwait(false);
                    await ProcessRunner.RunAsync("netsh", new[] { "interface", "ipv4", "add", "dnsservers", $"name={adapterName}", secondaryIp, "index=2", "validate=no" }, timeoutMs: 4000).ConfigureAwait(false);

                    if (enableDohEncryption && !string.IsNullOrWhiteSpace(dohTemplate))
                    {
                        var dohRes = await ProcessRunner.RunAsync("netsh", new[]
                        {
                            "dns", "add", "encryption", $"server={primaryIp}", $"dohtemplate={dohTemplate}", "autoupgrade=yes", "udpfallback=yes"
                        }, timeoutMs: 4000).ConfigureAwait(false);
                        dohApplied = (dohRes.Completed && dohRes.ExitCode == 0);
                        await ProcessRunner.RunAsync("netsh", new[]
                        {
                            "dns", "add", "encryption", $"server={secondaryIp}", $"dohtemplate={dohTemplate}", "autoupgrade=yes", "udpfallback=yes"
                        }, timeoutMs: 4000).ConfigureAwait(false);
                    }

                    await ProcessRunner.RunAsync("ipconfig", new[] { "/flushdns" }, timeoutMs: 4000).ConfigureAwait(false);
                });

                string dohNote = enableDohEncryption
                    ? (dohApplied ? " + Windows DoH encryption enabled" : " (DoH template requires Windows 11 22H2+)")
                    : string.Empty;
                return (true, $"✓ Configured {provider} ({primaryIp}, {secondaryIp}) on adapter '{adapterName}'{dohNote}. DNS cache flushed.");
            }
            catch (Exception ex)
            {
                return (false, $"Failed to configure adapter DNS: {ex.Message}");
            }
        }

        public async Task<(bool success, string message)> RestoreDhcpDnsAsync(string? adapterName)
        {
            if (string.IsNullOrWhiteSpace(adapterName))
                return (false, "No active network adapter found.");

            try
            {
                await Task.Run(async () =>
                {
                    await ProcessRunner.RunAsync("netsh", new[] { "interface", "ipv4", "set", "dnsservers", $"name={adapterName}", "source=dhcp" }, timeoutMs: 4000).ConfigureAwait(false);
                    await ProcessRunner.RunAsync("ipconfig", new[] { "/flushdns" }, timeoutMs: 4000).ConfigureAwait(false);
                });

                return (true, $"✓ Restored automatic DHCP DNS on adapter '{adapterName}'.");
            }
            catch (Exception ex)
            {
                return (false, $"Failed to restore DHCP DNS: {ex.Message}");
            }
        }

        // ==================== CAPTIVE PORTAL HTTP HEAD PROBE ====================
        public async Task<(bool isCaptivePortal, int statusCode, string? redirectUrl, double latencyMs, string message)> ProbeCaptivePortalAsync(string probeUrl, int timeoutMs = 2500)
        {
            try
            {
                // Disallow automatic redirect to capture HTTP 302/307 captive portal redirection
                var handler = new HttpClientHandler
                {
                    AllowAutoRedirect = false
                };
                using var client = new HttpClient(handler) { Timeout = TimeSpan.FromMilliseconds(timeoutMs) };
                client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64)");
                client.DefaultRequestHeaders.TryAddWithoutValidation("Cache-Control", "no-cache");

                var sw = Stopwatch.StartNew();
                using var cts = new CancellationTokenSource(timeoutMs);
                using var req = new HttpRequestMessage(HttpMethod.Head, probeUrl);
                using var resp = await client.SendAsync(req, cts.Token);
                sw.Stop();

                int code = (int)resp.StatusCode;
                if (code == 301 || code == 302 || code == 307 || code == 308)
                {
                    string redirect = resp.Headers.Location?.ToString() ?? "Captive Login Page";
                    return (true, code, redirect, sw.Elapsed.TotalMilliseconds,
                        $"⚠ Captive Portal Login Detected (HTTP {code})! Redirect: {redirect}");
                }

                if (resp.IsSuccessStatusCode)
                {
                    return (false, code, null, sw.Elapsed.TotalMilliseconds,
                        $"✓ Internet Connected • HTTP {code} ({sw.Elapsed.TotalMilliseconds:F0} ms). No Captive Portal.");
                }

                return (false, code, null, sw.Elapsed.TotalMilliseconds,
                    $"HTTP HEAD returned status {code} ({sw.Elapsed.TotalMilliseconds:F0} ms)");
            }
            catch (Exception ex)
            {
                return (false, 0, null, 0, $"Probe error: {ex.Message}");
            }
        }
    }
}
