using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace WifiAnalyzerHotspot.Services
{
    public class HotspotPriorityService
    {
        private static readonly SemaphoreSlim _priorityLock = new(1, 1);
        private static bool _isPriorityEngaged = false;
        private static bool _priorityVlanConfigured = false;

        public static bool IsPriorityEngaged => _isPriorityEngaged;
        public static bool PreserveGigabitLinkSpeed { get; set; } = false;
        /// <summary>
        /// Master switch. When off, this app creates no shaping/tagging policies at all
        /// (per-client caps, transit/browser tagging, anti-bufferbloat). Blocks/pauses are unaffected.
        /// </summary>
        public static bool EnableQos { get; set; } = true;
        public static bool EnableAntiBufferbloat { get; set; } = false;
        public static string BufferbloatTarget { get; set; } = "Hotspot Only";
        public static long BufferbloatDownThrottleRateBits { get; set; } = 0;
        public static long BufferbloatUpThrottleRateBits { get; set; } = 0;
        public static long BufferbloatThrottleRateBits
        {
            get => BufferbloatDownThrottleRateBits;
            set { BufferbloatDownThrottleRateBits = value; BufferbloatUpThrottleRateBits = value; }
        }

        private static string? GetUpstreamAdapterName()
        {
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.GetIPProperties().GatewayAddresses.Any(g =>
                            g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)))
                        return ni.Name;
                }
            }
            catch { }
            return null;
        }

        private static string Ps(string? value) => SystemRestoreService.Escape(value);

        /// <summary>
        /// Elevates network priority for the Hotspot without destabilizing the Windows desktop:
        /// 1. Sets process priority to High (optimal responsiveness without starving OS input/audio/DWM).
        /// 2. Optimizes Hotspot Virtual Adapter route metric (Metric = 5) for highest routing priority.
        /// 3. Binds the QoS Packet Scheduler (ms_pacer) - without it NetQoS cannot shape or tag traffic.
        /// 4. Prioritizes hotspot transit traffic (192.168.137.0/24) via NetQoS (Precedence 128, 802.1p Tag 7, DSCP 46).
        /// 5. Deprioritizes desktop browsers (Precedence 64).
        /// </summary>
        /// <param name="allowPacerRebind">
        /// When true, a disabled QoS Packet Scheduler binding may be enabled on the upstream adapter only.
        /// Rebinding briefly resets the link, so callers should only pass true for explicit user actions
        /// (hotspot start, refresh rules, priority button). The hotspot's own virtual adapter is always bound.
        /// </param>
        /// <param name="preserveGigabitLinkSpeed">
        /// Opt-in flag for auditing/optimizing physical Ethernet adapters to prevent 10 Mbps downshifting.
        /// If null, uses the global static PreserveGigabitLinkSpeed setting.
        /// </param>
        public async Task<(bool success, string details)> EngageHighestPriorityAsync(
            bool allowPacerRebind = false,
            bool? preserveGigabitLinkSpeed = null,
            string hotspotSubnetCidr = "192.168.137.0/24")
        {
            await _priorityLock.WaitAsync().ConfigureAwait(false);
            try
            {
                return await Task.Run(async () =>
                {
                    try
                    {
                        // 1. Elevate application process priority to High
                        try
                        {
                            using var proc = Process.GetCurrentProcess();
                            proc.PriorityClass = ProcessPriorityClass.High;
                        }
                        catch { }

                        // 2. System-level NetQoS & adapter routing via PowerShell script
                        bool checkPrioVlan = !_priorityVlanConfigured;
                        bool enableEthOpt = preserveGigabitLinkSpeed ?? PreserveGigabitLinkSpeed;
                        bool isEntirePc = EnableAntiBufferbloat && !string.IsNullOrEmpty(BufferbloatTarget) &&
                                          BufferbloatTarget.Contains("Entire PC", StringComparison.OrdinalIgnoreCase);
                        long downThrottle = (EnableAntiBufferbloat && BufferbloatDownThrottleRateBits > 0) ? BufferbloatDownThrottleRateBits : 0;
                        long upThrottle = (EnableAntiBufferbloat && BufferbloatUpThrottleRateBits > 0) ? BufferbloatUpThrottleRateBits : 0;
                        string subnet = string.IsNullOrWhiteSpace(hotspotSubnetCidr) ? "192.168.137.0/24" : hotspotSubnetCidr.Trim();
                        string script = BuildEngageScript(EnableQos)
                            .Replace("__ALLOW_REBIND__", allowPacerRebind ? "$true" : "$false")
                            .Replace("__CHECK_PRIO_VLAN__", checkPrioVlan ? "$true" : "$false")
                            .Replace("__BUFFERBLOAT_DOWN_THROTTLE__", downThrottle > 0 ? downThrottle.ToString() : "0")
                            .Replace("__BUFFERBLOAT_UP_THROTTLE__", upThrottle > 0 ? upThrottle.ToString() : "0")
                            .Replace("__BUFFERBLOAT_TARGET__", isEntirePc ? "Entire PC" : "Hotspot Only")
                            .Replace("__HOTSPOT_SUBNET__", Ps(subnet))
                            .Replace("__UPSTREAM_ADAPTER__", Ps(GetUpstreamAdapterName()));
                        string output = await RunPowerShellAsync(script, 30000);
                        Debug.WriteLine($"HotspotPriorityService engage output: {output}");

                    var pacerEnabled = new List<string>();
                    var pacerMissing = new List<string>();
                    var pacerDisabled = new List<string>();
                    var nicPrioEnabled = new List<string>();
                    var metricSet = new List<string>();
                    var restoreLines = new List<string>();
                    var failures = new List<string>();

                    bool hasNicPrioFail = false;
                    foreach (var raw in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                    {
                        string line = raw.Trim();
                        if (line.StartsWith("METRIC_ORIGINAL:", StringComparison.Ordinal))
                        {
                            var p = line.Substring("METRIC_ORIGINAL:".Length).Split('|');
                            if (p.Length == 2 && int.TryParse(p[1], out int metric))
                                restoreLines.Add($"try {{ Get-NetIPInterface -InterfaceAlias '{Ps(p[0])}' -AddressFamily IPv4 -ErrorAction SilentlyContinue | Set-NetIPInterface -InterfaceMetric {metric} -ErrorAction SilentlyContinue }} catch {{}}");
                        }
                        else if (line.StartsWith("NIC_PRIO_ORIGINAL:", StringComparison.Ordinal))
                        {
                            var p = line.Substring("NIC_PRIO_ORIGINAL:".Length).Split('|');
                            if (p.Length == 3)
                                restoreLines.Add($"try {{ Set-NetAdapterAdvancedProperty -Name '{Ps(p[0])}' -DisplayName '{Ps(p[1])}' -DisplayValue '{Ps(p[2])}' -ErrorAction SilentlyContinue }} catch {{}}");
                        }
                        else if (line.StartsWith("METRIC_SET:", StringComparison.Ordinal))
                            metricSet.Add(line.Substring("METRIC_SET:".Length).Trim());
                        else if (line.StartsWith("PACER_ENABLED:", StringComparison.Ordinal))
                            pacerEnabled.Add(line.Substring("PACER_ENABLED:".Length).Trim());
                        else if (line.StartsWith("PACER_MISSING:", StringComparison.Ordinal))
                            pacerMissing.Add(line.Substring("PACER_MISSING:".Length).Trim());
                        else if (line.StartsWith("PACER_DISABLED:", StringComparison.Ordinal))
                            pacerDisabled.Add(line.Substring("PACER_DISABLED:".Length).Trim());
                        else if (line.StartsWith("NIC_PRIO_ENABLED:", StringComparison.Ordinal))
                            nicPrioEnabled.Add(line.Substring("NIC_PRIO_ENABLED:".Length).Trim());
                        else if (line.StartsWith("NIC_PRIO_FAIL:", StringComparison.Ordinal))
                        {
                            hasNicPrioFail = true;
                            failures.Add(line.Substring("NIC_PRIO_FAIL:".Length).Trim());
                        }
                        else if (line.StartsWith("PACER_FAIL:", StringComparison.Ordinal) ||
                                 line.StartsWith("QOS_FAIL:", StringComparison.Ordinal))
                            failures.Add(line.Substring(line.IndexOf(':') + 1).Trim());
                    }

                    // Persist a restore script BEFORE reporting success so a crash can be rolled back.
                    if (restoreLines.Count > 0)
                        SystemRestoreService.Stage("QosAdapters", string.Join(Environment.NewLine, restoreLines));

                    // Unified Ethernet speed optimization (routed through the shared cache and concurrency lock)
                    var ethModified = new List<string>();
                    if (enableEthOpt)
                    {
                        var ethResults = await EthernetSpeedOptimizer.AuditAndOptimizeAsync(
                            null,
                            msg => Debug.WriteLine($"[Hotspot Priority] {msg}"),
                            forceRecheck: false).ConfigureAwait(false);

                        foreach (var res in ethResults)
                        {
                            if (res.Success && res.Property != "All" && res.Property != "None")
                            {
                                ethModified.Add($"{res.Adapter}: {res.Property} → {res.NewValue}");
                            }
                            else if (!res.Success && res.Property != "None")
                            {
                                failures.Add($"Ethernet {res.Adapter} ({res.Property}): {res.ErrorMessage}");
                            }
                        }
                    }

                    _isPriorityEngaged = true;
                    if (!hasNicPrioFail)
                    {
                        _priorityVlanConfigured = true;
                    }

                    var parts = new List<string>
                    {
                        "⚡ High Priority Active: High CPU priority • Upstream connection top priority (over browsers)" +
                        (metricSet.Count > 0 ? " • Route metric optimized" : "")
                    };

                    if (pacerEnabled.Count > 0)
                        parts.Add($"QoS Packet Scheduler enabled on {string.Join(", ", pacerEnabled)} (momentary link refresh; QoS tagging active)");

                    if (nicPrioEnabled.Count > 0)
                        parts.Add($"802.1p Priority & VLAN tagging enabled on physical uplink: {string.Join(", ", nicPrioEnabled)}");

                    if (ethModified.Count > 0)
                        parts.Add($"Ethernet link optimizations verified: {string.Join(", ", ethModified)}");

                    if (pacerMissing.Count > 0)
                        parts.Add($"⚠️ Adapter(s) without a QoS Packet Scheduler driver: {string.Join(", ", pacerMissing)}");

                    if (pacerDisabled.Count > 0)
                        parts.Add($"⚠️ QoS Packet Scheduler is disabled on {string.Join(", ", pacerDisabled)} - Windows will store rate limits but not enforce them. Enable it in adapter properties (QoS Packet Scheduler) or run: Enable-NetAdapterBinding -Name '<adapter>' -ComponentID ms_pacer");

                    if (failures.Count > 0)
                    {
                        parts.Add($"⚠️ QoS enforcement notice: {string.Join("; ", failures)}");
                        return (false, string.Join(" • ", parts));
                    }

                    return (true, string.Join(" • ", parts));
                }
                    catch (Exception ex)
                    {
                        return (false, $"Priority optimization warning: {ex.Message}");
                    }
                });
            }
            finally
            {
                _priorityLock.Release();
            }
        }

        internal static string BuildEngageScript(bool qosEnabled) =>
            EngageScript.Replace("__QOS_ENABLED__", qosEnabled ? "$true" : "$false");

        private const string EngageScript = @"
$ErrorActionPreference = 'SilentlyContinue'
$allowRebind = __ALLOW_REBIND__
$checkPriorityVlan = __CHECK_PRIO_VLAN__
$qosEnabled = __QOS_ENABLED__
$results = New-Object System.Collections.ArrayList
function Add-Result([string]$v) { [void]$results.Add($v) }

# A. Prioritize Hotspot Virtual Adapter Route Metric (Metric = 5). Originals are emitted
#    so they can be persisted and restored after a crash.
try {
    $metricIfaces = @(Get-NetIPInterface -AddressFamily IPv4 -ErrorAction SilentlyContinue |
        Where-Object { ($_.InterfaceAlias -like '*Wi-Fi Direct*' -or $_.InterfaceAlias -like '*Local Area Connection*') -and $_.ConnectionState -eq 'Connected' })
    foreach ($mi in $metricIfaces) {
        Add-Result ""METRIC_ORIGINAL:$($mi.InterfaceAlias)|$($mi.InterfaceMetric)""
        Set-NetIPInterface -InterfaceAlias $mi.InterfaceAlias -AddressFamily IPv4 -InterfaceMetric 5 -ErrorAction SilentlyContinue
        Add-Result ""METRIC_SET:$($mi.InterfaceAlias)""
    }
} catch {}

# B. QoS Packet Scheduler (ms_pacer) must be bound to every active adapter. Without it,
#    NetQoS policies are stored but never shape traffic or apply 802.1p tags.
#    The hotspot's own virtual adapter is always safe to bind. Rebinding the upstream adapter
#    briefly resets the link, so it only happens when the caller explicitly allowed it.
foreach ($adapter in @(Get-NetAdapter -ErrorAction SilentlyContinue)) {
    if ($adapter.Status -ne 'Up') { continue }
    $bind = Get-NetAdapterBinding -Name $adapter.Name -ComponentID 'ms_pacer' -ErrorAction SilentlyContinue
    if (-not $bind) { Add-Result ""PACER_MISSING:$($adapter.Name)""; continue }
    if ($bind.Enabled) { Add-Result ""PACER_OK:$($adapter.Name)""; continue }
    $isHotspotAdapter = ($adapter.Name -like '*Local Area Connection*' -or $adapter.InterfaceDescription -like '*Wi-Fi Direct*')
    $isUpstream = ($adapter.Name -eq '__UPSTREAM_ADAPTER__')
    if (-not $isHotspotAdapter -and -not ($allowRebind -and $isUpstream)) { Add-Result ""PACER_DISABLED:$($adapter.Name)""; continue }
    try {
        Enable-NetAdapterBinding -Name $adapter.Name -ComponentID 'ms_pacer' -ErrorAction Stop
        Start-Sleep -Milliseconds 900
        $after = Get-NetAdapterBinding -Name $adapter.Name -ComponentID 'ms_pacer' -ErrorAction SilentlyContinue
        if ($after -and $after.Enabled) { Add-Result ""PACER_ENABLED:$($adapter.Name)"" }
        else { Add-Result ""PACER_FAIL:$($adapter.Name) binding did not stick"" }
    } catch {
        Add-Result ""PACER_FAIL:$($adapter.Name) $($_.Exception.Message)""
    }
}

# C. Enable 802.1p Priority & VLAN Tagging on physical uplink adapters (checked at most once per session)
if ($checkPriorityVlan) {
    try {
        $physAdapters = @(Get-NetAdapter -Physical -ErrorAction SilentlyContinue | Where-Object { $_.Status -eq 'Up' -and $_.Name -eq '__UPSTREAM_ADAPTER__' })
        foreach ($pa in $physAdapters) {
            $props = @(Get-NetAdapterAdvancedProperty -Name $pa.Name -ErrorAction SilentlyContinue |
                Where-Object { $_.DisplayName -like '*Priority*' -or $_.DisplayName -like '*VLAN*' })
            foreach ($prop in $props) {
                if ($prop.DisplayValue -notlike '*Disable*' -and $prop.DisplayValue -ne 'Disabled') {
                    Add-Result ""NIC_PRIO_OK:$($pa.Name)""
                    continue
                }
                $valid = @($prop.ValidDisplayValues)
                $enableVal = $valid | Where-Object { $_ -like '*Priority*VLAN*Enable*' -or $_ -like '*Priority & VLAN*' } | Select-Object -First 1
                if (-not $enableVal) {
                    $enableVal = $valid | Where-Object { $_ -like '*Enable*' } | Select-Object -First 1
                }
                if ($enableVal) {
                    try {
                        Add-Result ""NIC_PRIO_ORIGINAL:$($pa.Name)|$($prop.DisplayName)|$($prop.DisplayValue)""
                        Set-NetAdapterAdvancedProperty -Name $pa.Name -DisplayName $prop.DisplayName -DisplayValue $enableVal -ErrorAction Stop
                        Add-Result ""NIC_PRIO_ENABLED:$($pa.Name) ($enableVal)""
                    } catch {
                        Add-Result ""NIC_PRIO_FAIL:$($pa.Name) $($_.Exception.Message)""
                    }
                } else {
                    Add-Result ""NIC_PRIO_SKIP:$($pa.Name) (no matching enabled value)""
                }
            }
        }
    } catch {
        Add-Result ""NIC_PRIO_FAIL:Global $($_.Exception.Message)""
    }
}

# D. Anti-Bufferbloat Queue Clamping & Hotspot Transit Prioritization
#    Client priorities (130-240), bandwidth caps (245) and blocks (255) still take precedence.
if (-not $qosEnabled) {
    # QoS master switch OFF: drop every shaping/tagging policy this app creates.
    # Device block/pause policies are access control, not QoS, and must survive.
    $qosOnly = @(Get-NetQosPolicy -ErrorAction SilentlyContinue | Where-Object {
        $_.Name -like 'Hotspot_QoS_*' -or $_.Name -like 'Hotspot_Prio_*' -or $_.Name -like 'Hotspot_Transit_*' -or
        $_.Name -like 'Hotspot_Browser_*' -or $_.Name -like 'Hotspot_PC_Bufferbloat_*' -or $_.Name -eq 'Hotspot_Gaming_FastPath' })
    foreach ($q in $qosOnly) { Remove-NetQosPolicy -Name $q.Name -Confirm:$false -ErrorAction SilentlyContinue | Out-Null }
    Add-Result 'QOS_OFF'
} else {
$bufferbloatDownThrottle = __BUFFERBLOAT_DOWN_THROTTLE__
$bufferbloatUpThrottle = __BUFFERBLOAT_UP_THROTTLE__
$bufferbloatTarget = '__BUFFERBLOAT_TARGET__'
$hotspotSubnet = '__HOTSPOT_SUBNET__'

try { Remove-NetQosPolicy -Name 'Hotspot_Transit_Up' -Confirm:$false -ErrorAction SilentlyContinue | Out-Null } catch {}
try { Remove-NetQosPolicy -Name 'Hotspot_Transit_Down' -Confirm:$false -ErrorAction SilentlyContinue | Out-Null } catch {}
try { Remove-NetQosPolicy -Name 'Hotspot_PC_Bufferbloat_Up' -Confirm:$false -ErrorAction SilentlyContinue | Out-Null } catch {}

if ($bufferbloatTarget -eq 'Entire PC') {
    # 1. Global uplink bufferbloat clamp for non-hotspot PC apps (Precedence 120: below browsers [122], transit [128], client priorities [130-240], caps [245], blocks [255])
    if ($bufferbloatUpThrottle -gt 0) {
        try {
            New-NetQosPolicy -Name 'Hotspot_PC_Bufferbloat_Up' -Precedence 120 -ThrottleRateActionBitsPerSecond $bufferbloatUpThrottle -Confirm:$false -ErrorAction Stop | Out-Null
            Get-NetQosPolicy -Name 'Hotspot_PC_Bufferbloat_Up' -ErrorAction Stop | Out-Null
        } catch {
            Add-Result ""QOS_FAIL:Hotspot_PC_Bufferbloat_Up $($_.Exception.Message)""
        }
    }
    # 2. Hotspot Transit policies: Hotspot clients get High Priority (802.1p=7, DSCP=46) and matching up/down throttle
    try {
        if ($bufferbloatUpThrottle -gt 0) {
            New-NetQosPolicy -Name 'Hotspot_Transit_Up' -IPSrcPrefixMatchCondition $hotspotSubnet -PriorityValue8021Action 7 -DSCPAction 46 -Precedence 128 -ThrottleRateActionBitsPerSecond $bufferbloatUpThrottle -Confirm:$false -ErrorAction Stop | Out-Null
        } else {
            New-NetQosPolicy -Name 'Hotspot_Transit_Up' -IPSrcPrefixMatchCondition $hotspotSubnet -PriorityValue8021Action 7 -DSCPAction 46 -Precedence 128 -Confirm:$false -ErrorAction Stop | Out-Null
        }
    } catch {
        Add-Result ""QOS_FAIL:Hotspot_Transit_Up $($_.Exception.Message)""
    }
    try {
        if ($bufferbloatDownThrottle -gt 0) {
            New-NetQosPolicy -Name 'Hotspot_Transit_Down' -IPDstPrefixMatchCondition $hotspotSubnet -PriorityValue8021Action 7 -DSCPAction 46 -Precedence 128 -ThrottleRateActionBitsPerSecond $bufferbloatDownThrottle -Confirm:$false -ErrorAction Stop | Out-Null
        } else {
            New-NetQosPolicy -Name 'Hotspot_Transit_Down' -IPDstPrefixMatchCondition $hotspotSubnet -PriorityValue8021Action 7 -DSCPAction 46 -Precedence 128 -Confirm:$false -ErrorAction Stop | Out-Null
        }
    } catch {
        Add-Result ""QOS_FAIL:Hotspot_Transit_Down $($_.Exception.Message)""
    }
} else {
    # Hotspot Only target: NetQoS throttles apply strictly to the hotspot subnet transit traffic
    try {
        if ($bufferbloatUpThrottle -gt 0) {
            New-NetQosPolicy -Name 'Hotspot_Transit_Up' -IPSrcPrefixMatchCondition $hotspotSubnet -PriorityValue8021Action 7 -DSCPAction 46 -Precedence 128 -ThrottleRateActionBitsPerSecond $bufferbloatUpThrottle -Confirm:$false -ErrorAction Stop | Out-Null
        } else {
            New-NetQosPolicy -Name 'Hotspot_Transit_Up' -IPSrcPrefixMatchCondition $hotspotSubnet -PriorityValue8021Action 7 -DSCPAction 46 -Precedence 128 -Confirm:$false -ErrorAction Stop | Out-Null
        }
        Get-NetQosPolicy -Name 'Hotspot_Transit_Up' -ErrorAction Stop | Out-Null
    } catch {
        Add-Result ""QOS_FAIL:Hotspot_Transit_Up $($_.Exception.Message)""
    }

    try {
        if ($bufferbloatDownThrottle -gt 0) {
            New-NetQosPolicy -Name 'Hotspot_Transit_Down' -IPDstPrefixMatchCondition $hotspotSubnet -PriorityValue8021Action 7 -DSCPAction 46 -Precedence 128 -ThrottleRateActionBitsPerSecond $bufferbloatDownThrottle -Confirm:$false -ErrorAction Stop | Out-Null
        } else {
            New-NetQosPolicy -Name 'Hotspot_Transit_Down' -IPDstPrefixMatchCondition $hotspotSubnet -PriorityValue8021Action 7 -DSCPAction 46 -Precedence 128 -Confirm:$false -ErrorAction Stop | Out-Null
        }
        Get-NetQosPolicy -Name 'Hotspot_Transit_Down' -ErrorAction Stop | Out-Null
    } catch {
        Add-Result ""QOS_FAIL:Hotspot_Transit_Down $($_.Exception.Message)""
    }
}

# D2. Ensure any legacy Hotspot_Gaming_FastPath policy is removed so it does not bypass the transit throttle
try {
    Remove-NetQosPolicy -Name 'Hotspot_Gaming_FastPath' -Confirm:$false -ErrorAction SilentlyContinue | Out-Null
} catch {}

# E. Keep desktop browsers below hotspot transit (Precedence 122 > PC_Bufferbloat_Up 120, < Transit 128).
#    In Entire PC mode, inherit the global upload clamp so browsers keep DSCP 8 deprioritization AND respect bufferbloat shaping.
#    -AppPathNameMatchCondition does NOT support wildcards, so the plain executable name is the only form Windows can match.
$browsers = @('chrome.exe', 'msedge.exe', 'firefox.exe', 'brave.exe', 'opera.exe', 'vivaldi.exe', 'tor.exe')
foreach ($b in $browsers) {
    $name = ""Hotspot_Browser_$b""
    try {
        Remove-NetQosPolicy -Name $name -Confirm:$false -ErrorAction SilentlyContinue | Out-Null
        if ($bufferbloatTarget -eq 'Entire PC' -and $bufferbloatUpThrottle -gt 0) {
            New-NetQosPolicy -Name $name -AppPathNameMatchCondition $b -PriorityValue8021Action 1 -DSCPAction 8 -Precedence 122 -ThrottleRateActionBitsPerSecond $bufferbloatUpThrottle -Confirm:$false -ErrorAction Stop | Out-Null
        } else {
            New-NetQosPolicy -Name $name -AppPathNameMatchCondition $b -PriorityValue8021Action 1 -DSCPAction 8 -Precedence 122 -Confirm:$false -ErrorAction Stop | Out-Null
        }
    } catch {
        Add-Result ""QOS_FAIL:$name $($_.Exception.Message)""
    }
}

}
foreach ($r in $results) { Write-Output $r }
Write-Output 'DONE'
";

        private const string CleanupScript = @"
$ErrorActionPreference = 'SilentlyContinue'
# NetQoS policies are persistent (PolicyStore = localhost), so every Hotspot_* policy must be
# deleted - stale per-IP QoS/priority/block rules would otherwise outlive the application.
$names = @(Get-NetQosPolicy -ErrorAction SilentlyContinue | Where-Object { $_.Name -like 'Hotspot_*' } | Select-Object -ExpandProperty Name)
foreach ($n in $names) {
    Remove-NetQosPolicy -Name $n -Confirm:$false -ErrorAction SilentlyContinue | Out-Null
}
Write-Output ('REMOVED:' + $names.Count)
";

        /// <summary>
        /// Releases priority and removes all NetQoS policies when the Hotspot stops.
        /// </summary>
        public void ReleaseHighestPriority()
        {
            _ = ReleaseHighestPriorityAsync();
        }

        public async Task ReleaseHighestPriorityAsync()
        {
            await _priorityLock.WaitAsync().ConfigureAwait(false);
            try
            {
                // Restore current process priority to Normal
                try
                {
                    using var proc = Process.GetCurrentProcess();
                    proc.PriorityClass = ProcessPriorityClass.Normal;
                }
                catch { }

                try
                {
                    await RunPowerShellAsync(CleanupScript, 15000).ConfigureAwait(false);
                }
                catch { }

                // Restore route metrics and NIC priority/VLAN properties after dropping policies.
                SystemRestoreService.RunPending();
                _isPriorityEngaged = false;
            }
            catch { }
            finally
            {
                _priorityLock.Release();
            }
        }

        /// <summary>
        /// Synchronous best-effort cleanup for process exit. NetQoS policies are persistent,
        /// so they must be removed even when the app closes without stopping the hotspot.
        /// </summary>
        public static void CleanupAllPolicies()
        {
            bool lockTaken = false;
            try
            {
                lockTaken = _priorityLock.Wait(5000);
                try
                {
                    using var proc = Process.GetCurrentProcess();
                    proc.PriorityClass = ProcessPriorityClass.Normal;
                }
                catch { }

                try
                {
                    // Run on the thread pool: this is called from the WPF UI thread during OnExit, and
                    // blocking there while an await needs that same Dispatcher would deadlock shutdown.
                    string output = Task.Run(() => RunPowerShellAsync(CleanupScript, 15000)).GetAwaiter().GetResult();
                    Debug.WriteLine($"HotspotPriorityService cleanup: {output}");
                }
                catch { }

                SystemRestoreService.RunPending();
                _isPriorityEngaged = false;
            }
            finally
            {
                if (lockTaken)
                    _priorityLock.Release();
            }
        }

        private static async Task<string> RunPowerShellAsync(string script, int timeoutMs = 10000)
        {
            Process? proc = null;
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
                    CreateNoWindow = true
                };

                proc = Process.Start(psi);
                if (proc == null) return string.Empty;

                using var cts = new CancellationTokenSource(timeoutMs);

                // Write script to stdin
                await proc.StandardInput.WriteLineAsync(script).ConfigureAwait(false);
                proc.StandardInput.Close();

                // Concurrently read stdout and stderr to prevent deadlocks
                var outTask = proc.StandardOutput.ReadToEndAsync(cts.Token);
                var errTask = proc.StandardError.ReadToEndAsync(cts.Token);

                await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false);
                string output = await outTask.ConfigureAwait(false);
                string error = await errTask.ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(error))
                    Debug.WriteLine($"HotspotPriorityService PowerShell stderr: {error.Trim()}");
                return output.Trim();
            }
            catch (Exception ex)
            {
                // A timed-out process must be killed or it keeps mutating global QoS state after exit.
                try { if (proc != null && !proc.HasExited) proc.Kill(true); } catch { }
                Debug.WriteLine($"HotspotPriorityService RunPowerShell error: {ex.Message}");
                return string.Empty;
            }
            finally { proc?.Dispose(); }
        }
    }
}
