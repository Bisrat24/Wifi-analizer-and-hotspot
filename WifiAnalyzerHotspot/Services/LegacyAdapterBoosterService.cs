using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace WifiAnalyzerHotspot.Services
{
    /// <summary>
    /// Legacy Wi-Fi Hardware Accelerator and Desktop Antenna Booster.
    /// Provides reversible Windows kernel, powercfg, and driver-level optimizations:
    /// 1. Force Maximum Wi-Fi Power (100% Tx power, disables 802.11 PSP and USB Selective Suspend).
    /// 2. LSO and RSC Hardware Offload Bypass (Host CPU packet segmentation prevents legacy FIFO overflows).
    /// 3. Short Guard Interval (ShortGI 400ns) and 40 MHz channel bandwidth optimization.
    /// 4. SharedAccess MTU Clamping (1472 bytes) and SISO bufferbloat prevention.
    /// </summary>
    public static class LegacyAdapterBoosterService
    {
        private static readonly SemaphoreSlim _lock = new(1, 1);
        private const string NetClassKey = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e972-e325-11ce-bfc1-08002be10318}";

        private static readonly ConcurrentDictionary<string, string?> _powerRegBackup = new(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, string?> _legacyRegBackup = new(StringComparer.OrdinalIgnoreCase);
        private static string? _originalAutoTuning;

        public static bool IsMaxPowerActive { get; private set; }
        public static bool IsLegacyBoostActive { get; private set; }
        public static bool PreservePowerForSecureConnect { get; set; }

        /// <summary>
        /// Forces 100% Maximum Wi-Fi Transmit Power across Windows Power Schemes and adapter drivers.
        /// </summary>
        public static async Task<(bool success, string message)> ApplyMaxWifiPowerAsync(
            bool enable,
            Action<string>? onLog = null,
            CancellationToken token = default)
        {
            await _lock.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (IsMaxPowerActive == enable && enable)
                {
                    return (true, "✓ Force Maximum Wi-Fi Power already active.");
                }

                onLog?.Invoke(enable
                    ? "[Power-Boost] Enforcing 100% Maximum Wi-Fi Transmit Power (Disabling 802.11 PSP & Selective Suspend)..."
                    : "[Power-Boost] Restoring default Windows power saving policies...");

                if (enable)
                {
                    SystemRestoreService.Stage("MaxWifiPower",
                        "powercfg /setacvalueindex scheme_current 19cbb8fa-5279-450e-adf0-77a9b699e642 12bbebe6-58d6-4636-95bb-3217ef867c1a 2; powercfg /setactive scheme_current");
                }
                else
                {
                    SystemRestoreService.Release("MaxWifiPower");
                }

                bool skipAdapterEnable = !enable && PreservePowerForSecureConnect;
                int pwrIndex = enable ? 0 : 2;
                string adapterPowerCmd = enable
                    ? "Disable-NetAdapterPowerManagement -Name $_.Name -ErrorAction SilentlyContinue"
                    : (skipAdapterEnable ? "" : "Enable-NetAdapterPowerManagement -Name $_.Name -ErrorAction SilentlyContinue");

                string pwrScript = $@"
try {{
    powercfg /setacvalueindex scheme_current 19cbb8fa-5279-450e-adf0-77a9b699e642 12bbebe6-58d6-4636-95bb-3217ef867c1a {pwrIndex} | Out-Null
    powercfg /setdcvalueindex scheme_current 19cbb8fa-5279-450e-adf0-77a9b699e642 12bbebe6-58d6-4636-95bb-3217ef867c1a {pwrIndex} | Out-Null
    powercfg /setactive scheme_current | Out-Null

    if ('{adapterPowerCmd}' -ne '') {{
        Get-NetAdapter | Where-Object {{ $_.InterfaceDescription -match 'Wi-Fi|Wireless|802.11|Virtual|Direct' }} | ForEach-Object {{
            {adapterPowerCmd}
        }}
    }}
}} catch {{}}
";
                await ProcessRunner.RunPowerShellAsync(pwrScript, timeoutMs: 12000, token: token).ConfigureAwait(false);

                int regModified = TuneDriverPowerRegistry(enable, onLog);

                IsMaxPowerActive = enable;
                string statusMsg = enable
                    ? $"✓ Force Maximum Wi-Fi Power active: 100% Tx power, 802.11 PSP disabled ({regModified} driver properties optimized)."
                    : $"✓ Default Wi-Fi power scheme restored ({regModified} driver properties reverted).";
                onLog?.Invoke($"[Power-Boost] {statusMsg}");
                return (true, statusMsg);
            }
            catch (Exception ex)
            {
                string err = $"Failed to configure Wi-Fi power: {ex.Message}";
                onLog?.Invoke($"[Power-Boost] ⚠️ {err}");
                return (false, err);
            }
            finally
            {
                _lock.Release();
            }
        }

        private static int TuneDriverPowerRegistry(bool enable, Action<string>? onLog)
        {
            int count = 0;
            string[] props = { "*TxPowerLevel", "TransmitPower", "TxPower", "SelectiveSuspend", "DisableSelectiveSuspend" };
            try
            {
                using var classKey = Registry.LocalMachine.OpenSubKey(NetClassKey, writable: true);
                if (classKey == null) return 0;

                foreach (string subName in classKey.GetSubKeyNames())
                {
                    if (subName.Length != 4) continue;
                    using var driverKey = classKey.OpenSubKey(subName, writable: true);
                    if (driverKey == null) continue;

                    string desc = driverKey.GetValue("DriverDesc")?.ToString() ?? "";
                    if (!desc.Contains("Wi-Fi", StringComparison.OrdinalIgnoreCase) &&
                        !desc.Contains("Wireless", StringComparison.OrdinalIgnoreCase) &&
                        !desc.Contains("802.11", StringComparison.OrdinalIgnoreCase) &&
                        !desc.Contains("WLAN", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (enable)
                    {
                        BackupAndSetReg(driverKey, subName, "*TxPowerLevel", "100", _powerRegBackup, ref count);
                        BackupAndSetReg(driverKey, subName, "TransmitPower", "5", _powerRegBackup, ref count);
                        BackupAndSetReg(driverKey, subName, "TxPower", "100", _powerRegBackup, ref count);
                        BackupAndSetReg(driverKey, subName, "SelectiveSuspend", "0", _powerRegBackup, ref count);
                        BackupAndSetReg(driverKey, subName, "DisableSelectiveSuspend", "1", _powerRegBackup, ref count);
                    }
                    else
                    {
                        foreach (string p in props)
                        {
                            RestoreReg(driverKey, subName, p, _powerRegBackup, ref count);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                onLog?.Invoke($"[Power-Boost] Driver registry inspection notice: {ex.Message}");
            }
            return count;
        }

        /// <summary>
        /// Engages Legacy Wi-Fi Hardware Acceleration: LSO/RSC offload bypass, ShortGI, MTU clamping, and SISO TCP tuning.
        /// </summary>
        public static async Task<(bool success, string message)> ApplyLegacyAdapterBoostAsync(
            bool enable,
            Action<string>? onLog = null,
            CancellationToken token = default)
        {
            await _lock.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (IsLegacyBoostActive == enable && enable)
                {
                    return (true, "✓ Legacy Wi-Fi Hardware Accelerator already active.");
                }

                onLog?.Invoke(enable
                    ? "[Legacy-Boost] Engaging Legacy Hardware Accelerator (Bypassing LSO/RSC offload, MTU 1472, ShortGI)..."
                    : "[Legacy-Boost] Restoring default hardware offload configuration...");

                if (enable)
                {
                    var autoTuneProbe = await ProcessRunner.RunPowerShellAsync("(Get-NetTCPSetting -SettingName Internet).AutoTuningLevelLocal", 4000, token).ConfigureAwait(false);
                    string curTune = (autoTuneProbe.Output ?? "").Trim().ToLowerInvariant();
                    _originalAutoTuning = curTune is "normal" or "restricted" or "highlyrestricted" or "disabled" or "experimental" ? curTune : "normal";

                    SystemRestoreService.Stage("LegacyBoost",
                        $"netsh int tcp set global autotuninglevel={_originalAutoTuning}; Get-NetAdapter | Where-Object {{ $_.InterfaceDescription -match 'Wi-Fi|Wireless|802.11|Direct' }} | ForEach-Object {{ Enable-NetAdapterLso -Name $_.Name -IPv4 -IPv6 -ErrorAction SilentlyContinue; Enable-NetAdapterRsc -Name $_.Name -IPv4 -IPv6 -ErrorAction SilentlyContinue; netsh interface ipv4 set subinterface $_.Name mtu=1500 store=persistent | Out-Null }}");
                }
                else
                {
                    SystemRestoreService.Release("LegacyBoost");
                }

                string targetTune = enable ? "restricted" : (_originalAutoTuning ?? "normal");
                string script = $@"
try {{
    Get-NetAdapter | Where-Object {{ $_.InterfaceDescription -match 'Wi-Fi|Wireless|802.11|Virtual|Direct' }} | ForEach-Object {{
        {(enable
            ? "Disable-NetAdapterLso -Name $_.Name -IPv4 -IPv6 -ErrorAction SilentlyContinue; Disable-NetAdapterRsc -Name $_.Name -IPv4 -IPv6 -ErrorAction SilentlyContinue"
            : "Enable-NetAdapterLso -Name $_.Name -IPv4 -IPv6 -ErrorAction SilentlyContinue; Enable-NetAdapterRsc -Name $_.Name -IPv4 -IPv6 -ErrorAction SilentlyContinue")}
    }}

    Get-NetAdapter | Where-Object {{ $_.InterfaceDescription -match 'Wi-Fi|Wireless|802.11|Direct' }} | ForEach-Object {{
        $mtuVal = {(enable ? 1472 : 1500)}
        netsh interface ipv4 set subinterface $_.Name mtu=$mtuVal store=persistent | Out-Null
    }}

    netsh int tcp set global autotuninglevel={targetTune} | Out-Null
}} catch {{}}
";
                await ProcessRunner.RunPowerShellAsync(script, timeoutMs: 15000, token: token).ConfigureAwait(false);

                int regModified = TuneLegacyDriverRegistry(enable, onLog);

                IsLegacyBoostActive = enable;
                string statusMsg = enable
                    ? $"✓ Legacy Wi-Fi Hardware Accelerator active: LSO/RSC CPU-offloaded, MTU clamped to 1472, ShortGI enabled ({regModified} driver parameters tuned)."
                    : $"✓ Default hardware offloads restored ({regModified} driver parameters reverted).";
                onLog?.Invoke($"[Legacy-Boost] {statusMsg}");
                return (true, statusMsg);
            }
            catch (Exception ex)
            {
                string err = $"Failed to apply legacy accelerator: {ex.Message}";
                onLog?.Invoke($"[Legacy-Boost] ⚠️ {err}");
                return (false, err);
            }
            finally
            {
                _lock.Release();
            }
        }

        private static int TuneLegacyDriverRegistry(bool enable, Action<string>? onLog)
        {
            int count = 0;
            string[] props = { "*ShortGI", "ShortGI20", "ShortGI40", "*ChannelWidth", "ChannelWidth" };
            try
            {
                using var classKey = Registry.LocalMachine.OpenSubKey(NetClassKey, writable: true);
                if (classKey == null) return 0;

                foreach (string subName in classKey.GetSubKeyNames())
                {
                    if (subName.Length != 4) continue;
                    using var driverKey = classKey.OpenSubKey(subName, writable: true);
                    if (driverKey == null) continue;

                    string desc = driverKey.GetValue("DriverDesc")?.ToString() ?? "";
                    if (!desc.Contains("Wi-Fi", StringComparison.OrdinalIgnoreCase) &&
                        !desc.Contains("Wireless", StringComparison.OrdinalIgnoreCase) &&
                        !desc.Contains("802.11", StringComparison.OrdinalIgnoreCase) &&
                        !desc.Contains("WLAN", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (enable)
                    {
                        BackupAndSetReg(driverKey, subName, "*ShortGI", "1", _legacyRegBackup, ref count);
                        BackupAndSetReg(driverKey, subName, "ShortGI20", "1", _legacyRegBackup, ref count);
                        BackupAndSetReg(driverKey, subName, "ShortGI40", "1", _legacyRegBackup, ref count);
                        BackupAndSetReg(driverKey, subName, "*ChannelWidth", "1", _legacyRegBackup, ref count);
                        BackupAndSetReg(driverKey, subName, "ChannelWidth", "1", _legacyRegBackup, ref count);
                    }
                    else
                    {
                        foreach (string p in props)
                        {
                            RestoreReg(driverKey, subName, p, _legacyRegBackup, ref count);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                onLog?.Invoke($"[Legacy-Boost] Driver registry notice: {ex.Message}");
            }
            return count;
        }

        private static void BackupAndSetReg(RegistryKey key, string subKeyName, string name, string value, ConcurrentDictionary<string, string?> backup, ref int count)
        {
            try
            {
                string backupKey = $"{subKeyName}|{name}";
                if (!backup.ContainsKey(backupKey))
                {
                    backup[backupKey] = key.GetValue(name)?.ToString();
                }
                key.SetValue(name, value, RegistryValueKind.String);
                count++;
            }
            catch { }
        }

        private static void RestoreReg(RegistryKey key, string subKeyName, string name, ConcurrentDictionary<string, string?> backup, ref int count)
        {
            try
            {
                string backupKey = $"{subKeyName}|{name}";
                if (!backup.TryRemove(backupKey, out string? orig)) return;
                if (orig == null)
                {
                    key.DeleteValue(name, throwOnMissingValue: false);
                }
                else
                {
                    key.SetValue(name, orig, RegistryValueKind.String);
                }
                count++;
            }
            catch { }
        }
    }
}
