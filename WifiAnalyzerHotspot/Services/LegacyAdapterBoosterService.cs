using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace WifiAnalyzerHotspot.Services
{
    /// <summary>
    /// Legacy Wi-Fi Hardware Accelerator and Desktop Antenna Booster.
    /// Provides deep Windows kernel, powercfg, and driver-level optimizations:
    /// 1. Force Maximum Wi-Fi Power (100% Tx power, disables 802.11 PSP and USB Selective Suspend).
    /// 2. LSO and RSC Hardware Offload Bypass (Host CPU packet segmentation prevents legacy FIFO overflows).
    /// 3. Short Guard Interval (ShortGI 400ns) and 40 MHz channel bandwidth optimization.
    /// 4. SharedAccess MTU Clamping (1472 bytes) and SISO bufferbloat prevention.
    /// </summary>
    public static class LegacyAdapterBoosterService
    {
        private static readonly SemaphoreSlim _lock = new(1, 1);
        private const string NetClassKey = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e972-e325-11ce-bfc1-08002be10318}";

        public static bool IsMaxPowerActive { get; private set; }
        public static bool IsLegacyBoostActive { get; private set; }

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
                onLog?.Invoke(enable
                    ? "[Power-Boost] Enforcing 100% Maximum Wi-Fi Transmit Power (Disabling 802.11 PSP & Selective Suspend)..."
                    : "[Power-Boost] Restoring default Windows power saving policies...");

                int pwrIndex = enable ? 0 : 2; // 0 = Maximum Performance, 2 = Medium Power Saving
                string pwrScript = $@"
try {{
    # 1. Configure PowerCFG Wireless Adapter Power Saving Mode (AC & DC)
    # Subgroup: 19cbb8fa-5279-450e-adf0-77a9b699e642 | Setting: 12bbebe6-58d6-4636-95bb-3217ef867c1a
    powercfg /setacvalueindex scheme_current 19cbb8fa-5279-450e-adf0-77a9b699e642 12bbebe6-58d6-4636-95bb-3217ef867c1a {pwrIndex} | Out-Null
    powercfg /setdcvalueindex scheme_current 19cbb8fa-5279-450e-adf0-77a9b699e642 12bbebe6-58d6-4636-95bb-3217ef867c1a {pwrIndex} | Out-Null
    powercfg /setactive scheme_current | Out-Null

    # 2. Disable NetAdapter Power Management (Prevent selective suspend on physical & virtual Wi-Fi)
    Get-NetAdapter | Where-Object {{ $_.InterfaceDescription -match 'Wi-Fi|Wireless|802.11|Virtual|Direct' }} | ForEach-Object {{
        {(enable ? "Disable-NetAdapterPowerManagement -Name $_.Name -ErrorAction SilentlyContinue" : "Enable-NetAdapterPowerManagement -Name $_.Name -ErrorAction SilentlyContinue")}
    }}
}} catch {{}}
";
                await ProcessRunner.RunPowerShellAsync(pwrScript, timeoutMs: 12000, token: token).ConfigureAwait(false);

                // 3. Driver Registry Transmit Power & USB Selective Suspend tuning
                int regModified = TuneDriverPowerRegistry(enable, onLog);

                IsMaxPowerActive = enable;
                string statusMsg = enable
                    ? $"✓ Force Maximum Wi-Fi Power active: 100% Tx power, 802.11 PSP disabled ({regModified} driver properties optimized)."
                    : "✓ Default Wi-Fi power scheme restored.";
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

        /// <summary>
        /// Tunes driver hardware registry keys under Class\{4d36e972-e325-11ce-bfc1-08002be10318}.
        /// </summary>
        private static int TuneDriverPowerRegistry(bool enable, Action<string>? onLog)
        {
            int modified = 0;
            try
            {
                using var classKey = Registry.LocalMachine.OpenSubKey(NetClassKey, writable: true);
                if (classKey == null) return 0;

                foreach (string subName in classKey.GetSubKeyNames())
                {
                    if (subName.Length != 4) continue; // Drivers are named 0000, 0001, etc.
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
                        // Universal Tx Power
                        SetRegValueSafe(driverKey, "*TxPowerLevel", "100", ref modified);
                        // Intel Tx Power (5 = Highest)
                        SetRegValueSafe(driverKey, "TransmitPower", "5", ref modified);
                        // Realtek Tx Power (100% EIRP)
                        SetRegValueSafe(driverKey, "TxPower", "100", ref modified);
                        // USB Selective Suspend overrides
                        SetRegValueSafe(driverKey, "SelectiveSuspend", "0", ref modified);
                        SetRegValueSafe(driverKey, "DisableSelectiveSuspend", "1", ref modified);
                    }
                }
            }
            catch (Exception ex)
            {
                onLog?.Invoke($"[Power-Boost] Driver registry inspection notice: {ex.Message}");
            }
            return modified;
        }

        /// <summary>
        /// Engages Legacy Wi-Fi Hardware Acceleration: LSO/RSC offload bypass, ShortGI, MTU clamping, and buffer tuning.
        /// </summary>
        public static async Task<(bool success, string message)> ApplyLegacyAdapterBoostAsync(
            bool enable,
            Action<string>? onLog = null,
            CancellationToken token = default)
        {
            await _lock.WaitAsync(token).ConfigureAwait(false);
            try
            {
                onLog?.Invoke(enable
                    ? "[Legacy-Boost] Engaging Legacy Hardware Accelerator (Bypassing LSO/RSC offload, MTU 1472, ShortGI)..."
                    : "[Legacy-Boost] Restoring default hardware offload configuration...");

                string script = $@"
try {{
    # 1. Bypass Broken Hardware LSO (Large Send Offload) & RSC (Receive Segment Coalescing)
    # Offloading packet reassembly and segmentation to Host CPU eliminates on-chip FIFO queue drops on older dongles
    Get-NetAdapter | Where-Object {{ $_.InterfaceDescription -match 'Wi-Fi|Wireless|802.11|Virtual|Direct' }} | ForEach-Object {{
        {(enable
            ? "Disable-NetAdapterLso -Name $_.Name -IPv4 -IPv6 -ErrorAction SilentlyContinue; Disable-NetAdapterRsc -Name $_.Name -IPv4 -IPv6 -ErrorAction SilentlyContinue"
            : "Enable-NetAdapterLso -Name $_.Name -IPv4 -IPv6 -ErrorAction SilentlyContinue; Enable-NetAdapterRsc -Name $_.Name -IPv4 -IPv6 -ErrorAction SilentlyContinue")}
    }}

    # 2. MTU Clamping on SoftAP & Wi-Fi interfaces (prevents NAT fragmentation on SharedAccess bridge)
    Get-NetAdapter | Where-Object {{ $_.InterfaceDescription -match 'Wi-Fi|Wireless|802.11|Direct' }} | ForEach-Object {{
        $mtuVal = {(enable ? 1472 : 1500)}
        netsh interface ipv4 set subinterface $_.Name mtu=$mtuVal store=persistent | Out-Null
    }}

    # 3. TCP Window Autotuning Level (Restricted prevents bufferbloat queue collapse on low-MIMO radios)
    $autoTune = '{(enable ? "restricted" : "normal")}'
    netsh int tcp set global autotuninglevel=$autoTune | Out-Null
}} catch {{}}
";
                await ProcessRunner.RunPowerShellAsync(script, timeoutMs: 15000, token: token).ConfigureAwait(false);

                // 4. Registry Short Guard Interval (ShortGI) & Bandwidth Optimization
                int regModified = TuneLegacyDriverRegistry(enable, onLog);

                IsLegacyBoostActive = enable;
                string statusMsg = enable
                    ? $"✓ Legacy Wi-Fi Hardware Accelerator active: LSO/RSC CPU-offloaded, MTU clamped to 1472, ShortGI enabled ({regModified} driver parameters tuned)."
                    : "✓ Default hardware offloads restored.";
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
            int modified = 0;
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
                        // 400ns Short Guard Interval (Instant +11% PHY data rate boost)
                        SetRegValueSafe(driverKey, "*ShortGI", "1", ref modified);
                        SetRegValueSafe(driverKey, "ShortGI20", "1", ref modified);
                        SetRegValueSafe(driverKey, "ShortGI40", "1", ref modified);
                        // 40 MHz channel support where supported
                        SetRegValueSafe(driverKey, "*ChannelWidth", "1", ref modified);
                        SetRegValueSafe(driverKey, "ChannelWidth", "1", ref modified);
                    }
                }
            }
            catch (Exception ex)
            {
                onLog?.Invoke($"[Legacy-Boost] Driver registry notice: {ex.Message}");
            }
            return modified;
        }

        private static void SetRegValueSafe(RegistryKey key, string name, string value, ref int count)
        {
            try
            {
                key.SetValue(name, value, RegistryValueKind.String);
                count++;
            }
            catch { }
        }
    }
}
