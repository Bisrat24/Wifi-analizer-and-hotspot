using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using WifiAnalyzerHotspot.Models;

namespace WifiAnalyzerHotspot.Services
{
    public class SecureConnectService : IDisposable
    {
        private static CancellationTokenSource? _pulseCts;
        private static readonly object _lock = new();
        private static bool _appliedPowerPolicy;

        /// <summary>
        /// Engages or disengages Secure Connect power features without restarting the Wi-Fi driver.
        /// Uses powercfg 802.11 PSP Maximum Performance and NetAdapterPowerManagement (never
        /// Set-NetAdapterAdvancedProperty, which forces NDIS miniport disable/enable resets).
        /// </summary>
        public static void SetFullPowerMode(bool enable)
        {
            lock (_lock)
            {
                try
                {
                    LegacyAdapterBoosterService.PreservePowerForSecureConnect = enable;
                    if (enable)
                    {
                        if (!_appliedPowerPolicy)
                        {
                            ApplySafePowerPolicy();
                            _appliedPowerPolicy = true;
                        }
                        StartMicroPulse();
                    }
                    else
                    {
                        StopMicroPulse();
                        _appliedPowerPolicy = false;
                        if (!LegacyAdapterBoosterService.IsMaxPowerActive)
                        {
                            SystemRestoreService.Release("SecureConnectPower");
                        }
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[SecureConnect] power mode error: {ex.Message}");
                }
            }
        }

        private static bool IsWifiConnected()
        {
            try
            {
                return NativeWlanService.GetCurrentConnection().connected;
            }
            catch { return false; }
        }

        /// <summary>
        /// Builds the non-disruptive Windows power policy script (powercfg PSP + device sleep off).
        /// Intentionally omits Set-NetAdapterAdvancedProperty to avoid Wi-Fi NIC resets.
        /// </summary>
        internal static string BuildSafePowerCommand(bool enable)
        {
            int pwrIndex = enable ? 0 : 2;
            string adapterMgmt = enable
                ? "if ($pm.AllowComputerToTurnOffDevice -eq 'Enabled') { Disable-NetAdapterPowerManagement -Name $a.Name -ErrorAction SilentlyContinue }"
                : "if ($pm.AllowComputerToTurnOffDevice -eq 'Disabled') { Enable-NetAdapterPowerManagement -Name $a.Name -ErrorAction SilentlyContinue }";

            return $@"
$ErrorActionPreference = 'SilentlyContinue'
powercfg /setacvalueindex scheme_current 19cbb8fa-5279-450e-adf0-77a9b699e642 12bbebe6-58d6-4636-95bb-3217ef867c1a {pwrIndex} | Out-Null
powercfg /setdcvalueindex scheme_current 19cbb8fa-5279-450e-adf0-77a9b699e642 12bbebe6-58d6-4636-95bb-3217ef867c1a {pwrIndex} | Out-Null
powercfg /setactive scheme_current | Out-Null
Get-NetAdapter | Where-Object {{ $_.InterfaceDescription -match 'Wireless|Wi-Fi|802\.11|WLAN' -and $_.Status -eq 'Up' }} | ForEach-Object {{
    $a = $_
    $pm = Get-NetAdapterPowerManagement -Name $a.Name -ErrorAction SilentlyContinue
    if ($pm) {{ {adapterMgmt} }}
}}
";
        }

        private static void ApplySafePowerPolicy()
        {
            if (LegacyAdapterBoosterService.IsMaxPowerActive) return;

            // Check whether Windows power scheme is already at index 0 before modifying/staging restore.
            var check = ProcessRunner.RunAsync("powercfg.exe",
                new[] { "/q", "scheme_current", "19cbb8fa-5279-450e-adf0-77a9b699e642", "12bbebe6-58d6-4636-95bb-3217ef867c1a" },
                timeoutMs: 4000).GetAwaiter().GetResult();

            bool alreadyAcZero = check.Completed && check.Output.Contains("Current AC Power Setting Index: 0x00000000", StringComparison.OrdinalIgnoreCase);
            bool alreadyDcZero = check.Completed && check.Output.Contains("Current DC Power Setting Index: 0x00000000", StringComparison.OrdinalIgnoreCase);

            if (!alreadyAcZero || !alreadyDcZero)
            {
                SystemRestoreService.Stage("SecureConnectPower", BuildSafePowerCommand(enable: false));
            }
            ProcessRunner.RunPowerShellAsync(BuildSafePowerCommand(enable: true), 8000).GetAwaiter().GetResult();
        }

        /// <summary>
        /// Non-disruptively re-checks powercfg PSP settings after Windows wakes from Sleep/Hibernate.
        /// </summary>
        internal static void ReassertPowerPolicyOnWake()
        {
            lock (_lock)
            {
                try
                {
                    if (!_appliedPowerPolicy) return;
                    ApplySafePowerPolicy();
                }
                catch { }
            }
        }

        private static void StartMicroPulse()
        {
            StopMicroPulse();
            _pulseCts = new CancellationTokenSource();
            var token = _pulseCts.Token;

            Task.Run(async () =>
            {
                using var ping = new Ping();
                var buffer = new byte[16];
                var options = new PingOptions(64, true);

                while (!token.IsCancellationRequested)
                {
                    try
                    {
                        if (!ConnectionStabilizerService.IsWakeOrSuspendPaused && IsWifiConnected())
                        {
                            // Ultra-lightweight keep-alive pulse keeps the 802.11 radio wake timer active
                            await ping.SendPingAsync("1.1.1.1", 400, buffer, options);
                        }
                    }
                    catch { }

                    try
                    {
                        await Task.Delay(8000, token);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                }
            }, token);
        }

        private static void StopMicroPulse()
        {
            try
            {
                _pulseCts?.Cancel();
                _pulseCts?.Dispose();
                _pulseCts = null;
            }
            catch { }
        }

        /// <summary>
        /// Builds the WLAN profile XML used for a temporary, non-persisted connection.
        /// </summary>
        internal static string BuildProfileXml(string ssid, string password, string authType, string encType, bool isHidden = false)
        {
            string result = BuildProfileXmlCore(ssid, password, authType, encType, isHidden);
            NativeWlanService.LogProfileXml(result);
            return result;
        }

        private static string BuildProfileXmlCore(string ssid, string password, string authType, string encType, bool isHidden = false)
        {
            bool isOwe = authType.Contains("OWE", StringComparison.OrdinalIgnoreCase) ||
                         authType.Contains("Enhanced Open", StringComparison.OrdinalIgnoreCase);
            bool requestedOpen = authType.Equals("Open", StringComparison.OrdinalIgnoreCase) ||
                                 authType.Equals("None", StringComparison.OrdinalIgnoreCase) ||
                                 isOwe;
            if (!requestedOpen && string.IsNullOrWhiteSpace(password))
                throw new ArgumentException("A security key is required for this network.");
            bool isPasswordless = requestedOpen || string.IsNullOrWhiteSpace(password);

            string xmlAuth = "WPA2PSK", xmlEnc = encType.Contains("TKIP", StringComparison.OrdinalIgnoreCase) ? "TKIP" : "AES";
            if (isOwe)
            {
                xmlAuth = "OWE";
                xmlEnc = "none";
            }
            else if (isPasswordless)
            {
                xmlAuth = "open";
                xmlEnc = "none";
            }
            else if (authType.Contains("WPA3", StringComparison.OrdinalIgnoreCase) ||
                     authType.Contains("SAE", StringComparison.OrdinalIgnoreCase))
            {
                xmlAuth = "WPA3SAE";
                xmlEnc = "AES";
            }
            else if (authType.Contains("WPA2", StringComparison.OrdinalIgnoreCase))
            {
                xmlAuth = "WPA2PSK";
            }
            else if (authType.Contains("WPA", StringComparison.OrdinalIgnoreCase))
            {
                xmlAuth = "WPAPSK";
            }

            string name = SecurityElement.Escape(ssid);
            string nonBroadcast = isHidden ? "<nonBroadcast>true</nonBroadcast>" : string.Empty;
            string transition = xmlAuth == "WPA3SAE"
                ? "<transitionMode xmlns=\"http://www.microsoft.com/networking/WLAN/profile/v4\">true</transitionMode>"
                : string.Empty;
            if (isPasswordless)
            {
                return $@"<?xml version=""1.0""?>
<WLANProfile xmlns=""http://www.microsoft.com/networking/WLAN/profile/v1"">
    <name>{name}</name>
    <SSIDConfig><SSID><name>{name}</name></SSID>{nonBroadcast}</SSIDConfig>
    <connectionType>ESS</connectionType>
    <connectionMode>auto</connectionMode>
    <autoSwitch>false</autoSwitch>
    <MSM><security><authEncryption>
        <authentication>{xmlAuth}</authentication><encryption>{xmlEnc}</encryption><useOneX>false</useOneX>
    </authEncryption></security></MSM>
</WLANProfile>";
            }

            return $@"<?xml version=""1.0""?>
<WLANProfile xmlns=""http://www.microsoft.com/networking/WLAN/profile/v1"">
    <name>{name}</name>
    <SSIDConfig><SSID><name>{name}</name></SSID>{nonBroadcast}</SSIDConfig>
    <connectionType>ESS</connectionType>
    <connectionMode>auto</connectionMode>
    <autoSwitch>false</autoSwitch>
    <MSM><security>
        <authEncryption>
            <authentication>{xmlAuth}</authentication><encryption>{xmlEnc}</encryption><useOneX>false</useOneX>{transition}
        </authEncryption>
        <sharedKey><keyType>passPhrase</keyType><protected>false</protected><keyMaterial>{SecurityElement.Escape(password)}</keyMaterial></sharedKey>
    </security></MSM>
</WLANProfile>";
        }

        /// <summary>
        /// Incrementally syncs Windows saved Wi-Fi networks into the Secure Connect store without overwriting existing edits.
        /// </summary>
        private static void SyncWindowsProfilesIntoStore()
        {
            try
            {
                var existing = new HashSet<string>(
                    SecureConnectProfileStore.Load().Select(p => p.Ssid),
                    StringComparer.OrdinalIgnoreCase);

                foreach (string name in NativeWlanService.GetProfileNames())
                {
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    if (existing.Contains(name)) continue;

                    var result = ProcessRunner.RunAsync("netsh.exe",
                        new[] { "wlan", "show", "profile", $"name={name}", "key=clear" },
                        timeoutMs: 5000).GetAwaiter().GetResult();
                    if (!result.Completed || result.ExitCode != 0) continue;

                    string auth = "WPA2-Personal";
                    string cipher = "AES";
                    string password = string.Empty;

                    var authMatch = Regex.Match(result.Output, @"Authentication\s*:\s*(.+)", RegexOptions.IgnoreCase);
                    if (authMatch.Success) auth = authMatch.Groups[1].Value.Trim();
                    var cipherMatch = Regex.Match(result.Output, @"Cipher\s*:\s*(.+)", RegexOptions.IgnoreCase);
                    if (cipherMatch.Success) cipher = cipherMatch.Groups[1].Value.Trim();
                    var keyMatch = Regex.Match(result.Output, @"Key Content\s*:\s*(.+)", RegexOptions.IgnoreCase);
                    if (keyMatch.Success) password = keyMatch.Groups[1].Value.Trim();

                    SecureConnectProfileStore.Upsert(new Models.SecureConnectProfile
                    {
                        Ssid = name,
                        AuthType = auth,
                        Encryption = cipher,
                        Password = password
                    });
                    existing.Add(name);
                }
            }
            catch (Exception ex) { Debug.WriteLine($"[SecureConnect] import failed: {ex.Message}"); }
        }

        internal static List<NativeWlanService.WifiAdapterInfo> GetWifiAdapters() =>
            NativeWlanService.EnumerateWifiInterfaces();

        internal static Task<(bool success, string message)> SetWifiRadioPowerAsync(bool turnOn, string? adapterName = null) =>
            NativeWlanService.SetRadioPowerAsync(turnOn, adapterName);

        /// <summary>
        /// Reads saved profiles synced from Windows WLAN + Secure Connect store.
        /// </summary>
        public static List<SavedWifiProfile> GetSavedProfiles()
        {
            SyncWindowsProfilesIntoStore();
            var windowsProfiles = new HashSet<string>(NativeWlanService.GetProfileNames(), StringComparer.OrdinalIgnoreCase);
            return SecureConnectProfileStore.Load().Select(p => new SavedWifiProfile
            {
                Name = p.Ssid,
                Ssid = p.Ssid,
                Authentication = p.AuthType,
                LastConnected = p.LastConnected,
                IsAutoConnect = windowsProfiles.Contains(p.Ssid) || !string.IsNullOrEmpty(p.Password)
            }).ToList();
        }

        /// <summary>
        /// Retrieves the cleartext security key/passphrase for a saved Wi-Fi profile.
        /// </summary>
        public static Task<string?> GetProfilePasswordAsync(string profileName)
        {
            if (string.IsNullOrWhiteSpace(profileName)) return Task.FromResult<string?>(null);
            var profile = SecureConnectProfileStore.Find(profileName);
            return Task.FromResult(profile?.Password);
        }

        /// <summary>
        /// Fast connects to a previously saved Wi-Fi profile using persistent Windows WLAN profiles.
        /// </summary>
        public static async Task<(bool success, string message)> ConnectToProfileAsync(string profileName, string? adapterName = null)
        {
            if (string.IsNullOrWhiteSpace(profileName))
                return (false, "Invalid profile name.");

            var profile = SecureConnectProfileStore.Find(profileName);
            bool hasWindowsProfile = NativeWlanService.GetProfileNames()
                .Any(n => n.Equals(profileName, StringComparison.OrdinalIgnoreCase));

            if (profile == null && !hasWindowsProfile)
                return (false, $"'{profileName}' is not a saved Wi-Fi profile.");

            try
            {
                (bool success, string message) result;
                if (hasWindowsProfile)
                {
                    result = await NativeWlanService.ConnectToProfileAsync(profileName, adapterName);
                    if (!result.success && profile != null && !profile.AuthType.Contains("Enterprise", StringComparison.OrdinalIgnoreCase))
                    {
                        // Retry by pushing the stored profile XML cleanly if Windows lacked/corrupted the profile
                        string xml = BuildProfileXml(profile.Ssid, profile.Password, profile.AuthType, profile.Encryption, profile.IsHidden);
                        result = await NativeWlanService.ConnectWithUserProfileAsync(xml, profile.Ssid, adapterName);
                    }
                }
                else
                {
                    if (profile!.AuthType.Contains("Enterprise", StringComparison.OrdinalIgnoreCase))
                        return (false, $"'{profileName}' requires 802.1X Enterprise sign-in via Windows network settings first.");

                    string xml = BuildProfileXml(profile.Ssid, profile.Password, profile.AuthType, profile.Encryption, profile.IsHidden);
                    result = await NativeWlanService.ConnectWithUserProfileAsync(xml, profile.Ssid, adapterName);
                }

                if (result.success && profile != null)
                {
                    profile.LastConnected = DateTime.Now;
                    SecureConnectProfileStore.Upsert(profile);
                }
                return result;
            }
            catch (Exception ex) { return (false, $"Connection failed: {ex.Message}"); }
        }

        /// <summary>
        /// Connects to any Wi-Fi network (new, hidden, or updated credentials) and persists it to Windows + Secure Connect.
        /// </summary>
        public static async Task<(bool success, string message)> ConnectWithPasswordAsync(
            string ssid,
            string password,
            string authType,
            string encType,
            string? adapterName = null,
            bool isHidden = false)
        {
            if (string.IsNullOrWhiteSpace(ssid))
                return (false, "SSID cannot be empty.");

            if (authType.Contains("Enterprise", StringComparison.OrdinalIgnoreCase))
            {
                bool hasWinProfile = NativeWlanService.GetProfileNames()
                    .Any(n => n.Equals(ssid, StringComparison.OrdinalIgnoreCase));
                if (hasWinProfile)
                    return await NativeWlanService.ConnectToProfileAsync(ssid, adapterName);

                return (false, $"'{ssid}' uses Enterprise (802.1X) authentication. Connect once via Windows Quick Settings, then Secure Connect can fast-reconnect.");
            }

            try
            {
                string xml = BuildProfileXml(ssid, password, authType, encType, isHidden);
                var result = await NativeWlanService.ConnectWithUserProfileAsync(xml, ssid, adapterName);
                if (!result.success) return result;

                SecureConnectProfileStore.Upsert(new Models.SecureConnectProfile
                {
                    Ssid = ssid,
                    AuthType = authType,
                    Encryption = encType,
                    Password = password,
                    IsHidden = isHidden,
                    LastConnected = DateTime.Now
                });
                return (true, $"Connected to '{ssid}' and saved profile.");
            }
            catch (Exception ex) { return (false, $"Failed to connect to '{ssid}': {ex.Message}"); }
        }

        /// <summary>
        /// Updates credentials for an existing saved profile and reconnects with it.
        /// </summary>
        public static Task<(bool success, string message)> UpdateAndConnectProfileAsync(
            string ssid, string newPassword, string authType, string encType, string? adapterName = null, bool isHidden = false)
        {
            return ConnectWithPasswordAsync(ssid, newPassword, authType, encType, adapterName, isHidden);
        }

        /// <summary>
        /// Disconnects the active Wi-Fi connection.
        /// </summary>
        public static Task<bool> DisconnectAsync(string? adapterName = null)
        {
            return Task.Run(async () => (await NativeWlanService.DisconnectAsync(adapterName)).success);
        }

        /// <summary>
        /// Forgets a profile from both Secure Connect and Windows WLAN profiles.
        /// </summary>
        public static async Task<bool> ForgetProfileAsync(string profileName, string? adapterName = null)
        {
            if (string.IsNullOrWhiteSpace(profileName)) return false;
            SecureConnectProfileStore.Remove(profileName);
            await NativeWlanService.DeleteProfileAsync(profileName, adapterName).ConfigureAwait(false);
            return true;
        }

        private static string RunCmd(string exe, params string[] args)
        {
            try
            {
                var psi = new ProcessStartInfo(exe)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                // ArgumentList quotes each value itself, so SSIDs with spaces or quotes
                // cannot break out into extra netsh arguments.
                foreach (string arg in args) psi.ArgumentList.Add(arg);

                using var proc = Process.Start(psi);
                if (proc == null) return string.Empty;

                string stdout = proc.StandardOutput.ReadToEnd();
                string stderr = proc.StandardError.ReadToEnd();
                proc.WaitForExit(3000);

                return stdout + " " + stderr;
            }
            catch
            {
                return string.Empty;
            }
        }

        public void Dispose()
        {
            StopMicroPulse();
            SystemRestoreService.Release("SecureConnectPower");
        }
    }
}
