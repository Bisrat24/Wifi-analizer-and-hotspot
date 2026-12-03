using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace WifiAnalyzerHotspot.Services
{
    public sealed class UpdateCheckResult
    {
        public bool Success { get; init; }
        public bool IsUpdateAvailable { get; init; }
        public string CurrentVersion { get; init; } = string.Empty;
        public string LatestVersion { get; init; } = string.Empty;
        public string ReleaseNotes { get; init; } = string.Empty;
        public string ErrorMessage { get; init; } = string.Empty;
    }

    public sealed class UpdateDownloadResult
    {
        public bool Success { get; init; }
        public string StagedFilePath { get; init; } = string.Empty;
        public string ErrorMessage { get; init; } = string.Empty;
    }

    /// <summary>
    /// Checks GitHub origin/main for newer releases, downloads the published Inno Setup installer,
    /// verifies PE structure + installer version + Git blob SHA-1 integrity, and launches the upgrade + restart.
    /// </summary>
    public static class AppUpdateService
    {
        private const string RepoOwner = "Bisrat24";
        private const string RepoName = "Wifi-analizer-and-hotspot";
        private const string Branch = "main";
        internal const string InstallerAppIdKey = @"{7A8E5F4C-9B2D-4E6A-8C31-5D0F1B2A3E44}_is1";

        private static readonly string CsprojRawUrl =
            $"https://raw.githubusercontent.com/{RepoOwner}/{RepoName}/{Branch}/WifiAnalyzerHotspot/WifiAnalyzerHotspot.csproj";
        private static readonly string ChangelogRawUrl =
            $"https://raw.githubusercontent.com/{RepoOwner}/{RepoName}/{Branch}/CHANGELOG.md";
        private static readonly string GitTreeApiUrl =
            $"https://api.github.com/repos/{RepoOwner}/{RepoName}/git/trees/{Branch}";

        internal static string BuildInstallerFileName(string version)
        {
            if (TryParseSemVer(version, out var parsed))
            {
                var n = Normalize3(parsed);
                return $"WifiAnalyzerHotspotSetup_{n.Major}.{n.Minor}.{n.Build}.exe";
            }
            string clean = (version ?? string.Empty).Trim().TrimStart('v', 'V');
            return $"WifiAnalyzerHotspotSetup_{clean}.exe";
        }

        internal static string BuildInstallerDownloadUrl(string installerFileName) =>
            $"https://github.com/{RepoOwner}/{RepoName}/raw/{Branch}/{Uri.EscapeDataString(installerFileName)}";

        private static readonly string UpdatesDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WifiAnalyzerHotspot", "updates");

        internal static HttpClientHandler CreateHttpHandler(Models.AppSettingsModel? settings)
        {
            var handler = new HttpClientHandler { UseProxy = true };
            if (settings != null && settings.IsProxyEnabled)
            {
                if (settings.ProxyType.Contains("Manual", StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrWhiteSpace(settings.ProxyHost) &&
                    settings.ProxyPort > 0)
                {
                    var proxyUri = new Uri($"http://{settings.ProxyHost.Trim()}:{settings.ProxyPort}");
                    var proxy = new WebProxy(proxyUri, settings.ProxyBypassLocal);
                    if (!string.IsNullOrWhiteSpace(settings.ProxyUsername))
                    {
                        proxy.Credentials = new NetworkCredential(settings.ProxyUsername.Trim(), settings.ProxyPassword ?? string.Empty);
                    }
                    handler.Proxy = proxy;
                }
                else
                {
                    handler.Proxy = WebRequest.GetSystemWebProxy();
                }
            }
            return handler;
        }

        private static HttpClient CreateClient(Models.AppSettingsModel? settings, TimeSpan timeout)
        {
            var client = new HttpClient(CreateHttpHandler(settings), disposeHandler: true) { Timeout = timeout };
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "WifiAnalyzerHotspot-Updater/1.0");
            client.DefaultRequestHeaders.TryAddWithoutValidation("Cache-Control", "no-cache");
            return client;
        }

        internal static bool TryParseSemVer(string? raw, out Version version)
        {
            version = new Version(0, 0, 0);
            if (string.IsNullOrWhiteSpace(raw)) return false;

            string cleaned = raw.Trim();
            if (cleaned.StartsWith("v", StringComparison.OrdinalIgnoreCase))
                cleaned = cleaned.Substring(1);

            int plusIdx = cleaned.IndexOf('+');
            if (plusIdx >= 0) cleaned = cleaned.Substring(0, plusIdx);
            int dashIdx = cleaned.IndexOf('-');
            if (dashIdx >= 0) cleaned = cleaned.Substring(0, dashIdx);

            string[] parts = cleaned.Split('.', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2 || parts.Length > 4) return false;
            if (!int.TryParse(parts[0], out int major) || major < 0) return false;
            if (!int.TryParse(parts[1], out int minor) || minor < 0) return false;
            int build = 0;
            if (parts.Length >= 3 && (!int.TryParse(parts[2], out build) || build < 0)) return false;
            int rev = 0;
            if (parts.Length == 4 && (!int.TryParse(parts[3], out rev) || rev < 0)) return false;

            version = parts.Length == 4 ? new Version(major, minor, build, rev) : new Version(major, minor, build);
            return true;
        }

        internal static bool IsNewerVersion(string? remoteRaw, string? currentRaw)
        {
            if (!TryParseSemVer(remoteRaw, out var remote) || !TryParseSemVer(currentRaw, out var current))
                return false;
            return Normalize3(remote) > Normalize3(current);
        }

        private static Version Normalize3(Version v) =>
            new(Math.Max(0, v.Major), Math.Max(0, v.Minor), Math.Max(0, v.Build));

        internal static string ParseCsprojVersion(string csprojXml)
        {
            if (string.IsNullOrWhiteSpace(csprojXml)) return string.Empty;
            var match = Regex.Match(csprojXml, @"<Version>\s*([^<\s]+)\s*</Version>", RegexOptions.IgnoreCase);
            return match.Success ? match.Groups[1].Value.Trim() : string.Empty;
        }

        internal static string ExtractReleaseNotesForVersion(string changelogMarkdown, string version)
        {
            if (string.IsNullOrWhiteSpace(changelogMarkdown) || string.IsNullOrWhiteSpace(version))
                return string.Empty;

            string cleanVer = version.Trim().TrimStart('v', 'V');
            var headerPattern = new Regex(
                $@"^##\s*\[v?{Regex.Escape(cleanVer)}\].*$",
                RegexOptions.Multiline | RegexOptions.IgnoreCase);
            var startMatch = headerPattern.Match(changelogMarkdown);
            if (!startMatch.Success) return string.Empty;

            int bodyStart = startMatch.Index + startMatch.Length;
            if (bodyStart >= changelogMarkdown.Length) return string.Empty;

            string rest = changelogMarkdown.Substring(bodyStart);
            var nextSection = Regex.Match(rest, @"^(\s*---\s*|\s*##\s*\[)", RegexOptions.Multiline);
            string section = nextSection.Success ? rest.Substring(0, nextSection.Index) : rest;
            return section.Trim();
        }

        internal static string ComputeGitBlobSha1Hex(byte[] content)
        {
            byte[] header = Encoding.UTF8.GetBytes($"blob {content.Length}\0");
            using var sha1 = SHA1.Create();
            sha1.TransformBlock(header, 0, header.Length, null, 0);
            sha1.TransformFinalBlock(content, 0, content.Length);
            return Convert.ToHexStringLower(sha1.Hash ?? Array.Empty<byte>());
        }

        public static async Task<UpdateCheckResult> CheckForUpdateAsync(
            string currentVersion,
            Models.AppSettingsModel? settings = null,
            CancellationToken token = default)
        {
            string normalizedCurrent = currentVersion.StartsWith("v", StringComparison.OrdinalIgnoreCase)
                ? currentVersion
                : $"v{currentVersion}";

            try
            {
                using var http = CreateClient(settings, TimeSpan.FromSeconds(15));
                long ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                string csproj = await http.GetStringAsync($"{CsprojRawUrl}?t={ts}", token).ConfigureAwait(false);
                string remoteVer = ParseCsprojVersion(csproj);
                if (!TryParseSemVer(remoteVer, out _))
                {
                    return new UpdateCheckResult
                    {
                        Success = false,
                        CurrentVersion = normalizedCurrent,
                        ErrorMessage = "Could not parse remote version from GitHub repository."
                    };
                }

                string latestDisplay = remoteVer.StartsWith("v", StringComparison.OrdinalIgnoreCase) ? remoteVer : $"v{remoteVer}";
                bool isNewer = IsNewerVersion(remoteVer, normalizedCurrent);
                string notes = string.Empty;

                if (isNewer)
                {
                    try
                    {
                        string changelog = await http.GetStringAsync($"{ChangelogRawUrl}?t={ts}", token).ConfigureAwait(false);
                        notes = ExtractReleaseNotesForVersion(changelog, remoteVer);
                    }
                    catch { }
                }

                return new UpdateCheckResult
                {
                    Success = true,
                    IsUpdateAvailable = isNewer,
                    CurrentVersion = normalizedCurrent,
                    LatestVersion = latestDisplay,
                    ReleaseNotes = notes
                };
            }
            catch (OperationCanceledException)
            {
                return new UpdateCheckResult
                {
                    Success = false,
                    CurrentVersion = normalizedCurrent,
                    ErrorMessage = "Update check canceled."
                };
            }
            catch (Exception ex)
            {
                return new UpdateCheckResult
                {
                    Success = false,
                    CurrentVersion = normalizedCurrent,
                    ErrorMessage = $"Could not reach GitHub: {ex.Message}"
                };
            }
        }

        public static async Task<UpdateDownloadResult> DownloadAndVerifyAsync(
            string expectedMinVersion,
            IProgress<int>? progress = null,
            Models.AppSettingsModel? settings = null,
            CancellationToken token = default)
        {
            try
            {
                string installerFileName = BuildInstallerFileName(expectedMinVersion);
                string? expectedSha = null;
                long expectedSize = -1;
                bool treeLookupOk = false;

                // Query GitHub Git Trees API for exact blob SHA-1 and byte size of the versioned setup installer.
                try
                {
                    using var apiClient = CreateClient(settings, TimeSpan.FromSeconds(15));
                    using var treeReq = new HttpRequestMessage(HttpMethod.Get, GitTreeApiUrl);
                    treeReq.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");
                    using var treeResp = await apiClient.SendAsync(treeReq, token).ConfigureAwait(false);
                    if (treeResp.IsSuccessStatusCode)
                    {
                        treeLookupOk = true;
                        string json = await treeResp.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                        using var doc = JsonDocument.Parse(json);
                        if (doc.RootElement.TryGetProperty("tree", out var treeArr) && treeArr.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var entry in treeArr.EnumerateArray())
                            {
                                if (entry.TryGetProperty("path", out var pathProp) &&
                                    string.Equals(pathProp.GetString(), installerFileName, StringComparison.Ordinal))
                                {
                                    expectedSha = entry.TryGetProperty("sha", out var sProp) ? sProp.GetString() : null;
                                    expectedSize = entry.TryGetProperty("size", out var szProp) && szProp.TryGetInt64(out long sz) ? sz : -1;
                                    break;
                                }
                            }
                        }
                    }
                    else if (treeResp.StatusCode == HttpStatusCode.Forbidden || (int)treeResp.StatusCode == 429)
                    {
                        return new UpdateDownloadResult
                        {
                            Success = false,
                            ErrorMessage = "GitHub API rate limit reached while verifying installer checksum; please retry in a few minutes."
                        };
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    return new UpdateDownloadResult
                    {
                        Success = false,
                        ErrorMessage = $"Could not verify GitHub installer checksum: {ex.Message}"
                    };
                }

                if (treeLookupOk && string.IsNullOrWhiteSpace(expectedSha))
                {
                    return new UpdateDownloadResult
                    {
                        Success = false,
                        ErrorMessage = $"Installer package {installerFileName} is still publishing on GitHub — please retry shortly."
                    };
                }

                Directory.CreateDirectory(UpdatesDirectory);
                foreach (string oldExe in Directory.GetFiles(UpdatesDirectory, "*.exe"))
                {
                    try { File.Delete(oldExe); } catch { }
                }
                string stagedPath = Path.Combine(UpdatesDirectory, installerFileName);

                long ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                using var downloadClient = CreateClient(settings, TimeSpan.FromMinutes(4));
                string downloadUrl = $"{BuildInstallerDownloadUrl(installerFileName)}?t={ts}";

                using var resp = await downloadClient.GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    string err = resp.StatusCode == HttpStatusCode.NotFound
                        ? $"Installer package {installerFileName} is not yet available on GitHub — please retry shortly."
                        : $"Installer download failed (HTTP {(int)resp.StatusCode}).";
                    return new UpdateDownloadResult { Success = false, ErrorMessage = err };
                }

                long totalBytes = resp.Content.Headers.ContentLength ?? (expectedSize > 0 ? expectedSize : -1);
                await using (var remoteStream = await resp.Content.ReadAsStreamAsync(token).ConfigureAwait(false))
                await using (var fs = new FileStream(stagedPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
                {
                    var buffer = new byte[81920];
                    long downloaded = 0;
                    int lastReportedPct = -1;
                    int read;
                    while ((read = await remoteStream.ReadAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false)) > 0)
                    {
                        await fs.WriteAsync(buffer, 0, read, token).ConfigureAwait(false);
                        downloaded += read;
                        if (totalBytes > 0 && progress != null)
                        {
                            int pct = Math.Clamp((int)((downloaded * 100L) / totalBytes), 0, 100);
                            if (pct != lastReportedPct)
                            {
                                lastReportedPct = pct;
                                progress.Report(pct);
                            }
                        }
                    }
                }

                byte[] downloadedBytes = await File.ReadAllBytesAsync(stagedPath, token).ConfigureAwait(false);
                if (downloadedBytes.Length < 1_000_000 || downloadedBytes[0] != (byte)'M' || downloadedBytes[1] != (byte)'Z')
                {
                    try { File.Delete(stagedPath); } catch { }
                    return new UpdateDownloadResult
                    {
                        Success = false,
                        ErrorMessage = "Downloaded installer failed Windows PE executable validation."
                    };
                }

                if (expectedSize > 0 && downloadedBytes.Length != expectedSize)
                {
                    try { File.Delete(stagedPath); } catch { }
                    return new UpdateDownloadResult
                    {
                        Success = false,
                        ErrorMessage = $"Downloaded installer size mismatch ({downloadedBytes.Length} vs {expectedSize} bytes)."
                    };
                }

                if (!string.IsNullOrWhiteSpace(expectedSha))
                {
                    string actualSha = ComputeGitBlobSha1Hex(downloadedBytes);
                    if (!actualSha.Equals(expectedSha, StringComparison.OrdinalIgnoreCase))
                    {
                        try { File.Delete(stagedPath); } catch { }
                        return new UpdateDownloadResult
                        {
                            Success = false,
                            ErrorMessage = "Installer integrity verification failed (Git blob SHA-1 mismatch)."
                        };
                    }
                }

                var fvi = FileVersionInfo.GetVersionInfo(stagedPath);
                if (!TryParseSemVer(fvi.FileVersion, out var downloadedVer) ||
                    !TryParseSemVer(expectedMinVersion, out var minVer) ||
                    Normalize3(downloadedVer) < Normalize3(minVer))
                {
                    try { File.Delete(stagedPath); } catch { }
                    return new UpdateDownloadResult
                    {
                        Success = false,
                        ErrorMessage = $"Installer version ({fvi.FileVersion ?? "unknown"}) is behind {expectedMinVersion} — please retry shortly."
                    };
                }

                progress?.Report(100);
                return new UpdateDownloadResult
                {
                    Success = true,
                    StagedFilePath = stagedPath
                };
            }
            catch (OperationCanceledException)
            {
                return new UpdateDownloadResult { Success = false, ErrorMessage = "Update download canceled." };
            }
            catch (Exception ex)
            {
                return new UpdateDownloadResult { Success = false, ErrorMessage = $"Download error: {ex.Message}" };
            }
        }

        public static bool CanSelfUpdateRunningExecutable(out string? currentExePath, out string reason)
        {
            currentExePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(currentExePath) || !File.Exists(currentExePath))
            {
                reason = "Cannot locate running executable path.";
                return false;
            }
            if (!Path.GetFileName(currentExePath).Equals("WifiAnalyzerHotspot.exe", StringComparison.OrdinalIgnoreCase))
            {
                reason = "In-app upgrade requires running WifiAnalyzerHotspot.exe directly (not dotnet dev host).";
                return false;
            }

            reason = string.Empty;
            return true;
        }

        internal static string BuildUpdaterScript(int pid, string installerPath, bool launchMinimized)
        {
            string updatesDir = Path.GetDirectoryName(installerPath) ?? UpdatesDirectory;
            string logPath = Path.Combine(updatesDir, "updater.log");
            string installLogPath = Path.Combine(updatesDir, "install.log");
            string autoSwitch = launchMinimized ? "/AUTOUPGRADEMINIMIZED" : "/AUTOUPGRADE";
            string fallbackArgs = launchMinimized ? " -ArgumentList '--minimized'" : string.Empty;

            static string Esc(string s) => s.Replace("'", "''");

            return $@"
$pidToWait = {pid}
$installer = '{Esc(installerPath)}'
$updatesDir = '{Esc(updatesDir)}'
$log = '{Esc(logPath)}'
$installLog = '{Esc(installLogPath)}'

function Write-UpdateLog([string]$msg) {{
    try {{
        $ts = Get-Date -Format 'yyyy-MM-dd HH:mm:ss'
        Add-Content -Path $log -Value ""[$ts] $msg"" -Encoding UTF8 -ErrorAction SilentlyContinue
    }} catch {{}}
}}

Write-UpdateLog ""Installer updater started for PID $pidToWait -> $installer (minimized={launchMinimized})""

for ($w = 0; $w -lt 30; $w++) {{
    if (-not (Get-Process -Id $pidToWait -ErrorAction SilentlyContinue)) {{ break }}
    Start-Sleep -Milliseconds 500
}}
if (Get-Process -Id $pidToWait -ErrorAction SilentlyContinue) {{
    Write-UpdateLog ""PID $pidToWait still alive after 15s; forcing exit.""
    try {{ Stop-Process -Id $pidToWait -Force -ErrorAction SilentlyContinue }} catch {{}}
    for ($w = 0; $w -lt 10; $w++) {{
        if (-not (Get-Process -Id $pidToWait -ErrorAction SilentlyContinue)) {{ break }}
        Start-Sleep -Milliseconds 300
    }}
}}

Start-Sleep -Milliseconds 400

if (Test-Path $installer) {{
    try {{ Unblock-File -Path $installer -ErrorAction SilentlyContinue }} catch {{}}
    Write-UpdateLog ""Auto-starting installer ({autoSwitch})...""
    try {{
        $proc = Start-Process -FilePath $installer -ArgumentList @('/SP-', '/SILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '{autoSwitch}', ""/LOG=$installLog"") -WorkingDirectory $updatesDir -Wait -PassThru -ErrorAction Stop
        Write-UpdateLog ""Installer exited with code $($proc.ExitCode).""
    }} catch {{
        Write-UpdateLog ""Installer launch failed: $($_.Exception.Message)""
    }}

    Start-Sleep -Milliseconds 1200
    if (-not (Get-Process -Name 'WifiAnalyzerHotspot' -ErrorAction SilentlyContinue)) {{
        $installedDir = $null
        try {{
            $reg = Get-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{InstallerAppIdKey}' -ErrorAction SilentlyContinue
            if ($reg -and $reg.InstallLocation) {{ $installedDir = $reg.InstallLocation.TrimEnd('\') }}
        }} catch {{}}
        if (-not $installedDir) {{ $installedDir = Join-Path $env:LOCALAPPDATA 'Programs\WifiAnalyzerHotspot' }}
        $installedExe = Join-Path $installedDir 'WifiAnalyzerHotspot.exe'
        if (Test-Path $installedExe) {{
            try {{
                Write-UpdateLog ""Fallback launching installed executable: $installedExe""
                Start-Process -FilePath $installedExe -WorkingDirectory $installedDir{fallbackArgs} -ErrorAction Stop
            }} catch {{
                Write-UpdateLog ""Fallback launch failed: $($_.Exception.Message)""
            }}
        }} else {{
            Write-UpdateLog ""ERROR: Installed executable not found at $installedExe""
        }}
    }} else {{
        Write-UpdateLog ""Verified upgraded WifiAnalyzerHotspot.exe is running.""
    }}
}} else {{
    Write-UpdateLog ""ERROR: Staged installer missing at $installer""
}}

try {{ Remove-Item -Path $MyInvocation.MyCommand.Path -Force -ErrorAction SilentlyContinue }} catch {{}}
";
        }

        public static (bool launched, string error) LaunchUpdaterAndPrepareRestart(string stagedInstallerPath, bool launchMinimized)
        {
            if (!CanSelfUpdateRunningExecutable(out _, out string reason))
                return (false, reason);

            if (string.IsNullOrWhiteSpace(stagedInstallerPath) || !File.Exists(stagedInstallerPath))
                return (false, "Staged update installer is missing.");

            try
            {
                Directory.CreateDirectory(UpdatesDirectory);
                string scriptPath = Path.Combine(UpdatesDirectory, "apply_update.ps1");
                string script = BuildUpdaterScript(Environment.ProcessId, stagedInstallerPath, launchMinimized);
                File.WriteAllText(scriptPath, script, Encoding.UTF8);

                var psi = new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptPath}\"",
                    WorkingDirectory = UpdatesDirectory,
                    UseShellExecute = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };

                Process.Start(psi);
                return (true, string.Empty);
            }
            catch (Exception ex)
            {
                return (false, $"Failed to launch installer updater: {ex.Message}");
            }
        }

        public static void CleanupOldUpdateArtifacts()
        {
            try
            {
                string? exe = Environment.ProcessPath;
                if (!string.IsNullOrWhiteSpace(exe))
                {
                    string bak = exe + ".bak";
                    if (File.Exists(bak))
                    {
                        try { File.Delete(bak); } catch { }
                    }
                }
                if (Directory.Exists(UpdatesDirectory))
                {
                    foreach (string f in Directory.GetFiles(UpdatesDirectory))
                    {
                        string name = Path.GetFileName(f);
                        if (string.Equals(name, "updater.log", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(name, "install.log", StringComparison.OrdinalIgnoreCase))
                            continue;
                        try { File.Delete(f); } catch { }
                    }
                }
            }
            catch { }
        }
    }
}
