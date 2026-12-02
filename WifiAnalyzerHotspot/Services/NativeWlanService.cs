using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using WifiAnalyzerHotspot.Models;

namespace WifiAnalyzerHotspot.Services
{
    /// <summary>
    /// Native WLAN API access for Secure Connect. Replaces localized netsh text parsing with
    /// structured data; all calls are best-effort and return empty on unsupported drivers.
    /// </summary>
    internal static class NativeWlanService
    {
        [DllImport("wlanapi.dll", SetLastError = true)]
        private static extern uint WlanOpenHandle(uint version, IntPtr reserved, out uint negotiated, out IntPtr handle);

        [DllImport("wlanapi.dll", SetLastError = true)]
        private static extern uint WlanCloseHandle(IntPtr handle, IntPtr reserved);

        [DllImport("wlanapi.dll", SetLastError = true)]
        private static extern uint WlanEnumInterfaces(IntPtr handle, IntPtr reserved, out IntPtr list);

        [DllImport("wlanapi.dll", SetLastError = true)]
        private static extern uint WlanGetAvailableNetworkList(IntPtr handle, ref Guid guid, uint flags, IntPtr reserved, out IntPtr list);

        [DllImport("wlanapi.dll", SetLastError = true)]
        private static extern uint WlanGetProfileList(IntPtr handle, ref Guid guid, IntPtr reserved, out IntPtr list);

        [DllImport("wlanapi.dll", SetLastError = true)]
        private static extern uint WlanConnect(IntPtr handle, ref Guid guid, ref WLAN_CONNECTION_PARAMETERS parameters, IntPtr reserved);

        [DllImport("wlanapi.dll", SetLastError = true)]
        private static extern uint WlanQueryInterface(
            IntPtr handle, ref Guid guid, int opcode, IntPtr reserved,
            out int dataSize, out IntPtr data, out IntPtr opcodeValueType);

        [DllImport("wlanapi.dll", SetLastError = true)]
        private static extern uint WlanDisconnect(IntPtr handle, ref Guid guid, IntPtr reserved);

        [DllImport("wlanapi.dll", SetLastError = true)]
        private static extern uint WlanSetInterface(
            IntPtr handle, ref Guid guid, int opcode, uint dataSize, IntPtr data, IntPtr reserved);

        [DllImport("wlanapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern uint WlanSetProfile(
            IntPtr handle, ref Guid guid, uint flags, string profileXml,
            IntPtr allUserSecurity, [MarshalAs(UnmanagedType.Bool)] bool overwrite,
            IntPtr reserved, out uint reasonCode);

        [DllImport("wlanapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern uint WlanDeleteProfile(IntPtr handle, ref Guid guid, string profileName, IntPtr reserved);

        [DllImport("wlanapi.dll")]
        private static extern void WlanFreeMemory(IntPtr memory);

        [DllImport("wlanapi.dll", CharSet = CharSet.Unicode)]
        private static extern uint WlanReasonCodeToString(uint reasonCode, int bufferLength, System.Text.StringBuilder buffer, IntPtr reserved);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WLAN_INTERFACE_INFO
        {
            public Guid InterfaceGuid;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Description;
            public int State;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WLAN_INTERFACE_INFO_LIST
        {
            public uint Count;
            public uint Index;
            public WLAN_INTERFACE_INFO InterfaceInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DOT11_SSID
        {
            public uint Length;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] Bytes;
        }

        // Exact SDK layout (WLAN_AVAILABLE_NETWORK). Field order matters for pointer walking.
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WLAN_AVAILABLE_NETWORK
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string ProfileName;
            public DOT11_SSID Ssid;
            public uint BssType;
            public uint NumberOfBssids;
            [MarshalAs(UnmanagedType.Bool)] public bool NetworkConnectable;
            public uint NotConnectableReason;
            public uint NumberOfPhyTypes;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public uint[] PhyTypes;
            [MarshalAs(UnmanagedType.Bool)] public bool MorePhyTypes;
            public uint SignalQuality;
            [MarshalAs(UnmanagedType.Bool)] public bool SecurityEnabled;
            public uint DefaultAuthAlgorithm;
            public uint DefaultCipherAlgorithm;
            public uint Flags;
            public uint Reserved;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WLAN_AVAILABLE_NETWORK_LIST
        {
            public uint Count;
            public uint Index;
            public WLAN_AVAILABLE_NETWORK Network;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WLAN_PROFILE_INFO
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Name;
            public uint Flags;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WLAN_PROFILE_INFO_LIST
        {
            public uint Count;
            public uint Index;
            public WLAN_PROFILE_INFO Profile;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WLAN_CONNECTION_PARAMETERS
        {
            public uint Mode; // 0 = profile
            [MarshalAs(UnmanagedType.LPWStr)] public string Profile;
            public IntPtr Ssid;
            public IntPtr BssidList;
            public uint BssType;
            public uint Flags;
        }

        // Only the leading fields are needed; reading a prefix of the native struct is safe.
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WLAN_CONNECTION_ATTRIBUTES_MIN
        {
            public int State; // 1 = connected
            public int ConnectionMode;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Profile;
            public DOT11_SSID Ssid;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WLAN_PHY_RADIO_STATE
        {
            public uint PhyIndex;
            public int SoftwareRadioState; // 1 = on, 2 = off
            public int HardwareRadioState; // 1 = on, 2 = off
        }

        internal sealed class WifiAdapterInfo
        {
            public Guid Guid { get; init; }
            public string Name { get; init; } = string.Empty;
            public string Description { get; init; } = string.Empty;
            public int State { get; init; }
            public bool IsConnected => State == 1;
            public bool IsConnecting => State == 5 || State == 6 || State == 7;
            public bool IsSoftwareRadioOff { get; init; }
            public bool IsHardwareRadioOff { get; init; }
            public bool IsAdapterDisabled { get; init; }
            public string StatusLabel =>
                IsAdapterDisabled ? "Adapter Disabled" :
                IsHardwareRadioOff ? "Hardware Radio Off" :
                IsSoftwareRadioOff ? "Wi-Fi Radio Off" :
                State switch
                {
                    1 => "Connected",
                    3 => "Disconnecting",
                    5 or 6 or 7 => "Connecting",
                    0 => "Not Ready",
                    _ => "Disconnected"
                };
        }

        private static readonly SemaphoreSlim _connectLock = new(1, 1);

        private static readonly string LogPath = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WifiAnalyzerHotspot", "wlan_debug.log");

        private static void Log(string message)
        {
            try
            {
                var dir = System.IO.Path.GetDirectoryName(LogPath)!;
                System.IO.Directory.CreateDirectory(dir);
                var file = new System.IO.FileInfo(LogPath);
                if (file.Exists && file.Length > 256 * 1024) System.IO.File.Delete(LogPath);
                System.IO.File.AppendAllText(LogPath, $"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}");
            }
            catch { }
        }

        private static string Describe(uint code) => code == 0 ? "OK" : new Win32Exception((int)code).Message;

        internal static string DescribeReason(uint reason)
        {
            try
            {
                var sb = new StringBuilder(512);
                uint rc = WlanReasonCodeToString(reason, sb.Capacity, sb, IntPtr.Zero);
                return rc == 0 && sb.Length > 0 ? sb.ToString() : $"reason {reason} (0x{reason:X})";
            }
            catch { return $"reason {reason} (0x{reason:X})"; }
        }

        private static bool TryOpen(out IntPtr handle, out List<Guid> interfaces)
        {
            handle = IntPtr.Zero;
            interfaces = new List<Guid>();
            try
            {
                uint openResult = WlanOpenHandle(2, IntPtr.Zero, out _, out handle);
                if (openResult != 0 || handle == IntPtr.Zero)
                {
                    Log($"WlanOpenHandle={Describe(openResult)}");
                    return false;
                }
                IntPtr listPtr = IntPtr.Zero;
                uint enumResult = WlanEnumInterfaces(handle, IntPtr.Zero, out listPtr);
                if (enumResult != 0 || listPtr == IntPtr.Zero)
                {
                    Log($"WlanEnumInterfaces={Describe(enumResult)}");
                    WlanCloseHandle(handle, IntPtr.Zero);
                    handle = IntPtr.Zero;
                    return false;
                }
                try
                {
                    var list = Marshal.PtrToStructure<WLAN_INTERFACE_INFO_LIST>(listPtr);
                    if (list.Count == 0) Log("interfaces=0 (adapter waking or disabled)");
                    IntPtr item = new IntPtr(listPtr.ToInt64() + 8);
                    int size = Marshal.SizeOf<WLAN_INTERFACE_INFO>();
                    for (int i = 0; i < list.Count; i++)
                    {
                        interfaces.Add(Marshal.PtrToStructure<WLAN_INTERFACE_INFO>(item).InterfaceGuid);
                        item = new IntPtr(item.ToInt64() + size);
                    }
                }
                finally { WlanFreeMemory(listPtr); }

                if (interfaces.Count == 0)
                {
                    WlanCloseHandle(handle, IntPtr.Zero);
                    handle = IntPtr.Zero;
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                if (handle != IntPtr.Zero)
                {
                    try { WlanCloseHandle(handle, IntPtr.Zero); } catch { }
                    handle = IntPtr.Zero;
                }
                Debug.WriteLine($"[NativeWlan] open failed: {ex.Message}");
                return false;
            }
        }

        private static async Task<(bool ok, IntPtr handle, List<Guid> interfaces)> TryOpenWithWakeRetryAsync(int maxWaitMs = 3000)
        {
            var deadline = DateTime.UtcNow.AddMilliseconds(maxWaitMs);
            while (true)
            {
                if (TryOpen(out var handle, out var interfaces))
                    return (true, handle, interfaces);

                if (DateTime.UtcNow >= deadline)
                    return (false, IntPtr.Zero, new List<Guid>());

                await Task.Delay(500).ConfigureAwait(false);
            }
        }

        internal static string RedactKeyMaterial(string xml)
        {
            return System.Text.RegularExpressions.Regex.Replace(
                xml,
                @"<keyMaterial>.*?</keyMaterial>",
                "<keyMaterial>[REDACTED]</keyMaterial>",
                System.Text.RegularExpressions.RegexOptions.Singleline | System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        }

        internal static void LogProfileXml(string xml)
        {
            string redacted = RedactKeyMaterial(xml);
            Log("PROFILE_XML: " + redacted.Replace(Environment.NewLine, " "));
        }

        internal static List<WifiNetwork> GetAvailableNetworks()
        {
            var result = new List<WifiNetwork>();
            if (!TryOpen(out var handle, out var interfaces)) return result;
            try
            {
                int color = 0;
                foreach (var guid in interfaces)
                {
                    var ifaceGuid = guid;
                    IntPtr listPtr = IntPtr.Zero;
                    uint scanResult = WlanGetAvailableNetworkList(handle, ref ifaceGuid, 0, IntPtr.Zero, out listPtr);
                    Log($"WlanGetAvailableNetworkList={Describe(scanResult)}");
                    if (scanResult != 0 || listPtr == IntPtr.Zero) continue;
                    try
                    {
                        var list = Marshal.PtrToStructure<WLAN_AVAILABLE_NETWORK_LIST>(listPtr);
                        Log($"availableNetworks={list.Count}, structSize={Marshal.SizeOf<WLAN_AVAILABLE_NETWORK>()}");
                        IntPtr item = new IntPtr(listPtr.ToInt64() + 8);
                        int size = Marshal.SizeOf<WLAN_AVAILABLE_NETWORK>();
                        for (int i = 0; i < list.Count; i++)
                        {
                            var net = Marshal.PtrToStructure<WLAN_AVAILABLE_NETWORK>(item);
                            item = new IntPtr(item.ToInt64() + size);

                            int length = (int)Math.Min(net.Ssid.Length, 32);
                            string ssid = length > 0 && net.Ssid.Bytes != null
                                ? Encoding.UTF8.GetString(net.Ssid.Bytes, 0, length)
                                : string.Empty;
                            if (string.IsNullOrWhiteSpace(ssid)) continue;

                            int signal = (int)Math.Clamp(net.SignalQuality, 0, 100);
                            // WLAN_AVAILABLE_NETWORK has no channel field; decode the actual PHY values.
                            // OFDM/VHT/DMG are 5 GHz; FHSS/DSSS/HRDSSS/ERP/HT/HE default to 2.4 GHz
                            // because HT/HE can be either band and WLAN_AVAILABLE_NETWORK has no channel.
                            var phys = net.PhyTypes == null
                                ? Enumerable.Empty<uint>()
                                : net.PhyTypes.Take((int)Math.Min(net.NumberOfPhyTypes, (uint)net.PhyTypes.Length));
                            bool is5G = phys.Any(p => p == 5 || p == 9 || p == 10);
                            string band = is5G ? "5 GHz" : "2.4 GHz";
                            string auth = MapAuth(net.DefaultAuthAlgorithm, net.SecurityEnabled);

                            result.Add(new WifiNetwork
                            {
                                Ssid = ssid,
                                Bssid = string.Empty,
                                SignalPercent = signal,
                                Rssi = (signal / 2) - 100,
                                Band = band,
                                Channel = 0,
                                FrequencyMHz = 0,
                                ChannelWidthMHz = 20,
                                Authentication = auth,
                                Encryption = MapCipher(net.DefaultCipherAlgorithm),
                                RadioType = "802.11ax",
                                IsSaved = (net.Flags & 0x2) != 0 || !string.IsNullOrWhiteSpace(net.ProfileName),
                                ColorIndex = color++
                            });
                        }
                    }
                    finally { WlanFreeMemory(listPtr); }
                }
            }
            catch (Exception ex) { Debug.WriteLine($"[NativeWlan] scan failed: {ex.Message}"); }
            finally
            {
                WlanCloseHandle(handle, IntPtr.Zero);
            }
            return result.OrderByDescending(n => n.SignalPercent)
                         .DistinctBy(n => n.Ssid, StringComparer.OrdinalIgnoreCase)
                         .ToList();
        }

        internal static List<string> GetProfileNames()
        {
            var names = new List<string>();
            if (!TryOpen(out var handle, out var interfaces)) return names;
            try
            {
                foreach (var guid in interfaces)
                {
                    var ifaceGuid = guid;
                    IntPtr listPtr = IntPtr.Zero;
                    if (WlanGetProfileList(handle, ref ifaceGuid, IntPtr.Zero, out listPtr) != 0 || listPtr == IntPtr.Zero) continue;
                    try
                    {
                        var list = Marshal.PtrToStructure<WLAN_PROFILE_INFO_LIST>(listPtr);
                        IntPtr item = new IntPtr(listPtr.ToInt64() + 8);
                        int size = Marshal.SizeOf<WLAN_PROFILE_INFO>();
                        for (int i = 0; i < list.Count; i++)
                        {
                            string name = Marshal.PtrToStructure<WLAN_PROFILE_INFO>(item).Name;
                            item = new IntPtr(item.ToInt64() + size);
                            if (!string.IsNullOrWhiteSpace(name) && !names.Contains(name, StringComparer.OrdinalIgnoreCase)) names.Add(name);
                        }
                    }
                    finally { WlanFreeMemory(listPtr); }
                }
            }
            catch (Exception ex) { Debug.WriteLine($"[NativeWlan] profile list failed: {ex.Message}"); }
            finally { WlanCloseHandle(handle, IntPtr.Zero); }
            return names;
        }

        private static (bool swOff, bool hwOff, int phyCount) QueryRadioState(IntPtr handle, Guid guid)
        {
            IntPtr data = IntPtr.Zero;
            try
            {
                uint rc = WlanQueryInterface(handle, ref guid, 4 /* wlan_intf_opcode_radio_state */, IntPtr.Zero,
                    out int dataSize, out data, out _);
                if (rc != 0 || data == IntPtr.Zero || dataSize < 4) return (false, false, 0);

                int count = Math.Clamp(Marshal.ReadInt32(data, 0), 0, 64);
                if (count == 0 || dataSize < 4 + count * 12) return (false, false, count);

                bool anyOn = false;
                bool allSwOff = true;
                bool anyHwOff = false;
                for (int i = 0; i < count; i++)
                {
                    int sw = Marshal.ReadInt32(data, 4 + i * 12 + 4);
                    int hw = Marshal.ReadInt32(data, 4 + i * 12 + 8);
                    if (sw == 1 && hw != 2) anyOn = true;
                    if (sw != 2) allSwOff = false;
                    if (hw == 2) anyHwOff = true;
                }
                return (!anyOn && allSwOff, anyHwOff, count);
            }
            catch { return (false, false, 0); }
            finally
            {
                if (data != IntPtr.Zero) WlanFreeMemory(data);
            }
        }

        internal static List<WifiAdapterInfo> EnumerateWifiInterfaces()
        {
            var result = new List<WifiAdapterInfo>();
            var nics = Array.Empty<System.Net.NetworkInformation.NetworkInterface>();
            try { nics = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces(); } catch { }

            if (TryOpen(out var handle, out _))
            {
                try
                {
                    IntPtr listPtr = IntPtr.Zero;
                    if (WlanEnumInterfaces(handle, IntPtr.Zero, out listPtr) == 0 && listPtr != IntPtr.Zero)
                    {
                        try
                        {
                            var list = Marshal.PtrToStructure<WLAN_INTERFACE_INFO_LIST>(listPtr);
                            IntPtr item = new IntPtr(listPtr.ToInt64() + 8);
                            int size = Marshal.SizeOf<WLAN_INTERFACE_INFO>();
                            for (int i = 0; i < list.Count; i++)
                            {
                                var info = Marshal.PtrToStructure<WLAN_INTERFACE_INFO>(item);
                                item = new IntPtr(item.ToInt64() + size);

                                var matchedNic = nics.FirstOrDefault(n =>
                                    Guid.TryParse(n.Id, out var g) && g == info.InterfaceGuid);
                                string name = matchedNic?.Name ?? info.Description;
                                var (swOff, hwOff, _) = QueryRadioState(handle, info.InterfaceGuid);
                                result.Add(new WifiAdapterInfo
                                {
                                    Guid = info.InterfaceGuid,
                                    Name = name,
                                    Description = info.Description,
                                    State = info.State,
                                    IsSoftwareRadioOff = swOff,
                                    IsHardwareRadioOff = hwOff,
                                    IsAdapterDisabled = false
                                });
                            }
                        }
                        finally { WlanFreeMemory(listPtr); }
                    }
                }
                finally { WlanCloseHandle(handle, IntPtr.Zero); }
            }

            return result;
        }

        internal static async Task<(bool success, string message)> SetRadioPowerAsync(bool turnOn, string? adapterName = null)
        {
            await _connectLock.WaitAsync().ConfigureAwait(false);
            try
            {
                var (ok, handle, interfaces) = await TryOpenWithWakeRetryAsync(3000).ConfigureAwait(false);
                if (!ok)
                    return (false, "Wi-Fi adapter is still initializing or disabled.");

                try
                {
                    var guid = SelectInterface(interfaces, adapterName, handle);
                    if (guid == Guid.Empty) return (false, "No Wi-Fi adapter found.");

                    var (_, _, phyCount) = QueryRadioState(handle, guid);
                    int count = Math.Clamp(phyCount, 1, 16);
                    bool anySet = false;
                    uint lastErr = 0;

                    for (uint i = 0; i < count; i++)
                    {
                        var state = new WLAN_PHY_RADIO_STATE
                        {
                            PhyIndex = i,
                            SoftwareRadioState = turnOn ? 1 : 2,
                            HardwareRadioState = 0
                        };
                        int sz = Marshal.SizeOf<WLAN_PHY_RADIO_STATE>();
                        IntPtr ptr = Marshal.AllocHGlobal(sz);
                        try
                        {
                            Marshal.StructureToPtr(state, ptr, false);
                            uint rc = WlanSetInterface(handle, ref guid, 4 /* wlan_intf_opcode_radio_state */, (uint)sz, ptr, IntPtr.Zero);
                            if (rc == 0) anySet = true;
                            else lastErr = rc;
                        }
                        finally { Marshal.FreeHGlobal(ptr); }
                    }

                    if (anySet)
                    {
                        await Task.Delay(500).ConfigureAwait(false);
                        return (true, turnOn ? "✓ Wi-Fi radio turned ON." : "Wi-Fi radio turned OFF.");
                    }
                    return (false, $"Could not change Wi-Fi radio state: {Describe(lastErr)}");
                }
                finally { WlanCloseHandle(handle, IntPtr.Zero); }
            }
            catch (Exception ex) { return (false, $"Radio control failed: {ex.Message}"); }
            finally { _connectLock.Release(); }
        }

        private static bool IsWifiNic(System.Net.NetworkInformation.NetworkInterface n) =>
            n.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Wireless80211 &&
            !n.Name.Contains('*');

        private static Guid SelectInterface(List<Guid> interfaces, string? adapterName, IntPtr handle)
        {
            if (!string.IsNullOrWhiteSpace(adapterName))
            {
                try
                {
                    // Strictly match Wireless80211 NICs so an Ethernet interface name can never misroute a Wi-Fi operation.
                    var matchingNic = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n =>
                        IsWifiNic(n) &&
                        (n.Name.Equals(adapterName, StringComparison.OrdinalIgnoreCase) ||
                         n.Description.Equals(adapterName, StringComparison.OrdinalIgnoreCase)));
                    if (matchingNic != null && Guid.TryParse(matchingNic.Id, out var nicGuid) && interfaces.Contains(nicGuid))
                        return nicGuid;
                }
                catch { }

                IntPtr listPtr = IntPtr.Zero;
                if (WlanEnumInterfaces(handle, IntPtr.Zero, out listPtr) == 0 && listPtr != IntPtr.Zero)
                {
                    try
                    {
                        var list = Marshal.PtrToStructure<WLAN_INTERFACE_INFO_LIST>(listPtr);
                        IntPtr item = new IntPtr(listPtr.ToInt64() + 8);
                        int size = Marshal.SizeOf<WLAN_INTERFACE_INFO>();
                        for (int i = 0; i < list.Count; i++)
                        {
                            var info = Marshal.PtrToStructure<WLAN_INTERFACE_INFO>(item);
                            item = new IntPtr(item.ToInt64() + size);
                            if (interfaces.Contains(info.InterfaceGuid) &&
                                info.Description.IndexOf(adapterName, StringComparison.OrdinalIgnoreCase) >= 0)
                                return info.InterfaceGuid;
                        }
                    }
                    finally { WlanFreeMemory(listPtr); }
                }
            }
            return interfaces.Count > 0 ? interfaces[0] : Guid.Empty;
        }

        private static List<string> GetInterfaceProfileNames(IntPtr handle, Guid guid)
        {
            var names = new List<string>();
            IntPtr listPtr = IntPtr.Zero;
            if (WlanGetProfileList(handle, ref guid, IntPtr.Zero, out listPtr) != 0 || listPtr == IntPtr.Zero) return names;
            try
            {
                var list = Marshal.PtrToStructure<WLAN_PROFILE_INFO_LIST>(listPtr);
                IntPtr item = new IntPtr(listPtr.ToInt64() + 8);
                int size = Marshal.SizeOf<WLAN_PROFILE_INFO>();
                for (int i = 0; i < list.Count; i++)
                {
                    string name = Marshal.PtrToStructure<WLAN_PROFILE_INFO>(item).Name;
                    item = new IntPtr(item.ToInt64() + size);
                    if (!string.IsNullOrWhiteSpace(name)) names.Add(name);
                }
            }
            finally { WlanFreeMemory(listPtr); }
            return names;
        }

        private static (bool connected, string ssid, string profile) QueryCurrentConnection(IntPtr handle, Guid guid)
        {
            try
            {
                IntPtr data = IntPtr.Zero;
                uint rc = WlanQueryInterface(handle, ref guid, 7 /* current_connection */, IntPtr.Zero,
                    out _, out data, out _);
                if (rc != 0 && rc != 5023 /* ERROR_INVALID_STATE when disconnected */)
                    Log($"WlanQueryInterface={Describe(rc)}");
                if (rc != 0 || data == IntPtr.Zero)
                    return (false, string.Empty, new Win32Exception((int)rc).Message);

                try
                {
                    var attr = Marshal.PtrToStructure<WLAN_CONNECTION_ATTRIBUTES_MIN>(data);
                    int length = (int)Math.Min(attr.Ssid.Length, 32);
                    string ssid = length > 0 && attr.Ssid.Bytes != null
                        ? Encoding.UTF8.GetString(attr.Ssid.Bytes, 0, length)
                        : string.Empty;
                    return (attr.State == 1, ssid, attr.Profile ?? string.Empty);
                }
                finally { WlanFreeMemory(data); }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[NativeWlan] query current connection failed: {ex.Message}");
                return (false, string.Empty, string.Empty);
            }
        }

        internal static (bool connected, string ssid) GetCurrentConnection(string? adapterName = null)
        {
            if (!TryOpen(out var handle, out var interfaces)) return (false, string.Empty);
            try
            {
                var guid = SelectInterface(interfaces, adapterName, handle);
                if (guid == Guid.Empty) return (false, string.Empty);
                var (connected, ssid, _) = QueryCurrentConnection(handle, guid);
                return (connected, ssid);
            }
            finally { WlanCloseHandle(handle, IntPtr.Zero); }
        }

        private static string? ResolveWifiAdapterName(Guid guid, string? fallbackName)
        {
            try
            {
                var nic = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
                    .FirstOrDefault(n => IsWifiNic(n) && Guid.TryParse(n.Id, out var g) && g == guid);
                if (nic != null) return nic.Name;
            }
            catch { }
            return null;
        }

        internal static async Task<(bool success, string message)> ConnectToProfileAsync(
            string profileName, string? adapterName = null, int timeoutMs = 8000)
        {
            if (string.IsNullOrWhiteSpace(profileName)) return (false, "Invalid profile name.");
            await _connectLock.WaitAsync().ConfigureAwait(false);
            try
            {
                var (ok, handle, interfaces) = await TryOpenWithWakeRetryAsync(3000).ConfigureAwait(false);
                if (!ok)
                    return (false, "Wi-Fi adapter is still initializing or disabled.");

                try
                {
                    var guid = SelectInterface(interfaces, adapterName, handle);
                    if (guid == Guid.Empty) return (false, "No Wi-Fi adapter found.");

                    var parameters = new WLAN_CONNECTION_PARAMETERS
                    {
                        Mode = 0,
                        Profile = profileName,
                        BssType = 1, // infrastructure
                        Flags = 0
                    };
                    uint error = WlanConnect(handle, ref guid, ref parameters, IntPtr.Zero);
                    if (error == 21 || error == 5023)
                    {
                        await Task.Delay(700).ConfigureAwait(false);
                        error = WlanConnect(handle, ref guid, ref parameters, IntPtr.Zero);
                    }
                    Log($"WlanConnect(saved:{profileName})={Describe(error)}");
                    if (error != 0)
                        return (false, new Win32Exception((int)error).Message);

                    var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
                    string lastSsid = string.Empty;
                    while (DateTime.UtcNow < deadline)
                    {
                        await Task.Delay(300).ConfigureAwait(false);
                        var (connected, ssid, profile) = QueryCurrentConnection(handle, guid);
                        lastSsid = ssid;
                        if (connected && (ssid.Equals(profileName, StringComparison.OrdinalIgnoreCase) ||
                                          profile.Equals(profileName, StringComparison.OrdinalIgnoreCase)))
                            return (true, $"Connected to '{profileName}'.");
                    }
                    return (false, string.IsNullOrWhiteSpace(lastSsid)
                        ? "Connection did not complete (verify password or signal)."
                        : $"Connection not confirmed (current network: {lastSsid}).");
                }
                catch (Exception ex)
                {
                    return (false, $"Connection failed: {ex.Message}");
                }
                finally { WlanCloseHandle(handle, IntPtr.Zero); }
            }
            finally { _connectLock.Release(); }
        }

        internal static async Task<(bool success, string message)> DisconnectAsync(string? adapterName = null)
        {
            await _connectLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (!TryOpen(out var handle, out var interfaces)) return (false, "Native WLAN API is unavailable.");
                try
                {
                    var guid = SelectInterface(interfaces, adapterName, handle);
                    if (guid == Guid.Empty) return (false, "No Wi-Fi adapter found.");
                    uint error = WlanDisconnect(handle, ref guid, IntPtr.Zero);
                    if (error != 0) return (false, new Win32Exception((int)error).Message);
                    for (int i = 0; i < 10; i++)
                    {
                        await Task.Delay(200).ConfigureAwait(false);
                        var state = QueryCurrentConnection(handle, guid);
                        if (!state.connected) return (true, "Disconnected.");
                    }
                    return (true, "Disconnect requested.");
                }
                catch (Exception ex) { return (false, ex.Message); }
                finally { WlanCloseHandle(handle, IntPtr.Zero); }
            }
            finally { _connectLock.Release(); }
        }

        /// <summary>
        /// Saves/updates a persistent per-user Windows WLAN profile and connects using it.
        /// Never deletes an active in-use profile; rolls back a newly created profile only if connecting fails.
        /// </summary>
        internal static async Task<(bool success, string message)> ConnectWithUserProfileAsync(
            string profileXml, string expectedSsid, string? adapterName = null, int timeoutMs = 10000)
        {
            if (string.IsNullOrWhiteSpace(profileXml) || string.IsNullOrWhiteSpace(expectedSsid))
                return (false, "Invalid profile or SSID.");

            await _connectLock.WaitAsync().ConfigureAwait(false);
            try
            {
                var (ok, handle, interfaces) = await TryOpenWithWakeRetryAsync(3000).ConfigureAwait(false);
                if (!ok)
                    return (false, "Wi-Fi adapter is still initializing or disabled.");

                bool createdNew = false;
                bool connectedOk = false;
                var guid = Guid.Empty;
                try
                {
                    guid = SelectInterface(interfaces, adapterName, handle);
                    if (guid == Guid.Empty) return (false, "No Wi-Fi adapter found.");

                    bool existedBefore = GetInterfaceProfileNames(handle, guid)
                        .Any(p => p.Equals(expectedSsid, StringComparison.OrdinalIgnoreCase));

                    uint setResult = WlanSetProfile(handle, ref guid, 2 /* WLAN_PROFILE_USER */, profileXml,
                        IntPtr.Zero, true, IntPtr.Zero, out uint reason);
                    Log($"WlanSetProfile(user)={Describe(setResult)}, reason={reason} ({DescribeReason(reason)})");

                    if (setResult != 0)
                    {
                        string? wifiName = ResolveWifiAdapterName(guid, adapterName);
                        return await ConnectViaNetshProfileAsync(profileXml, expectedSsid, wifiName, timeoutMs, keepOnSuccess: true).ConfigureAwait(false);
                    }

                    createdNew = !existedBefore;

                    var parameters = new WLAN_CONNECTION_PARAMETERS
                    {
                        Mode = 0, // wlan_connection_mode_profile
                        Profile = expectedSsid,
                        BssType = 1,
                        Flags = 0
                    };
                    uint connectResult = WlanConnect(handle, ref guid, ref parameters, IntPtr.Zero);
                    Log($"WlanConnect(userProfile)={Describe(connectResult)}");
                    if (connectResult != 0)
                        return (false, $"WlanConnect failed: {Describe(connectResult)}");

                    var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
                    string lastSsid = string.Empty;
                    while (DateTime.UtcNow < deadline)
                    {
                        await Task.Delay(300).ConfigureAwait(false);
                        var (connected, ssid, profile) = QueryCurrentConnection(handle, guid);
                        lastSsid = ssid;
                        if (connected && (ssid.Equals(expectedSsid, StringComparison.OrdinalIgnoreCase) ||
                                          profile.Equals(expectedSsid, StringComparison.OrdinalIgnoreCase)))
                        {
                            connectedOk = true;
                            return (true, $"Connected to '{expectedSsid}'.");
                        }
                    }

                    return (false, string.IsNullOrWhiteSpace(lastSsid)
                        ? "Authentication failed or timed out — check network security key."
                        : $"Connection not confirmed (current network: {lastSsid}).");
                }
                catch (Exception ex) { return (false, $"Connection failed: {ex.Message}"); }
                finally
                {
                    if (!connectedOk && createdNew && guid != Guid.Empty)
                    {
                        uint deleteResult = WlanDeleteProfile(handle, ref guid, expectedSsid, IntPtr.Zero);
                        Log($"WlanDeleteProfile(rollback)={Describe(deleteResult)}");
                    }
                    WlanCloseHandle(handle, IntPtr.Zero);
                }
            }
            finally { _connectLock.Release(); }
        }

        internal static Task<bool> DeleteProfileAsync(string profileName, string? adapterName = null)
        {
            if (string.IsNullOrWhiteSpace(profileName)) return Task.FromResult(false);
            return Task.Run(async () =>
            {
                await _connectLock.WaitAsync().ConfigureAwait(false);
                try
                {
                    if (!TryOpen(out var handle, out var interfaces)) return false;
                    try
                    {
                        bool anyDeleted = false;
                        foreach (var guid in interfaces)
                        {
                            var ifaceGuid = guid;
                            uint rc = WlanDeleteProfile(handle, ref ifaceGuid, profileName, IntPtr.Zero);
                            if (rc == 0) anyDeleted = true;
                        }
                        return anyDeleted;
                    }
                    finally { WlanCloseHandle(handle, IntPtr.Zero); }
                }
                finally { _connectLock.Release(); }
            });
        }

        private static async Task<(bool success, string message)> ConnectViaNetshProfileAsync(
            string profileXml, string profileName, string? wifiAdapterName, int timeoutMs, bool keepOnSuccess)
        {
            string tempPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"sc_profile_{Guid.NewGuid():N}.xml");
            bool connectedOk = false;
            try
            {
                System.IO.File.WriteAllText(tempPath, profileXml);
                var addArgs = new List<string> { "wlan", "add", "profile", $"filename={tempPath}", "user=current" };
                if (!string.IsNullOrWhiteSpace(wifiAdapterName)) addArgs.Add($"interface={wifiAdapterName}");
                var add = await ProcessRunner.RunAsync("netsh.exe", addArgs, timeoutMs: 8000).ConfigureAwait(false);
                Log($"netsh add profile={add.ExitCode} {add.Error}");
                if (!add.Completed || add.ExitCode != 0)
                    return (false, $"netsh add profile failed: {add.Error}");

                var connectArgs = new List<string> { "wlan", "connect", $"name={profileName}" };
                if (!string.IsNullOrWhiteSpace(wifiAdapterName)) connectArgs.Add($"interface={wifiAdapterName}");
                var connect = await ProcessRunner.RunAsync("netsh.exe", connectArgs, timeoutMs: 8000).ConfigureAwait(false);
                Log($"netsh connect={connect.ExitCode} {connect.Error}");
                if (!connect.Completed || connect.ExitCode != 0)
                    return (false, $"netsh connect failed: {connect.Error}");

                var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
                while (DateTime.UtcNow < deadline)
                {
                    await Task.Delay(300).ConfigureAwait(false);
                    var (connected, ssid) = GetCurrentConnection(wifiAdapterName);
                    if (connected && ssid.Equals(profileName, StringComparison.OrdinalIgnoreCase))
                    {
                        connectedOk = true;
                        return (true, $"Connected to '{profileName}'.");
                    }
                }
                return (false, "Authentication failed or timed out after netsh fallback.");
            }
            catch (Exception ex) { return (false, ex.Message); }
            finally
            {
                try
                {
                    if (!keepOnSuccess || !connectedOk)
                    {
                        var deleteArgs = new List<string> { "wlan", "delete", "profile", $"name={profileName}" };
                        if (!string.IsNullOrWhiteSpace(wifiAdapterName)) deleteArgs.Add($"interface={wifiAdapterName}");
                        await ProcessRunner.RunAsync("netsh.exe", deleteArgs, timeoutMs: 5000).ConfigureAwait(false);
                    }
                    if (System.IO.File.Exists(tempPath)) System.IO.File.Delete(tempPath);
                }
                catch { }
            }
        }

        private static string MapAuth(uint algorithm, bool secured)
        {
            // DOT11_AUTH_ALGORITHM values used by the WLAN API (wlanapi.h).
            return algorithm switch
            {
                1 or 2 => "Open",
                3 or 4 => "WPA-Personal",
                5 => "WPA-None",
                6 => "WPA2-Enterprise",
                7 => "WPA2-Personal",
                8 => "WPA3-Enterprise",
                9 => "WPA3-Personal (SAE)",
                10 => "Enhanced Open (OWE)",
                11 => "WPA3-Enterprise (192-bit)",
                _ => secured ? "WPA2-Personal" : "Open"
            };
        }

        private static string MapCipher(uint algorithm)
        {
            return algorithm switch
            {
                0x01 => "WEP",
                0x02 => "TKIP",
                0x04 => "AES (CCMP)",
                0x06 => "AES (CCMP-256)",
                _ => "AES"
            };
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct SYSTEM_POWER_STATUS
        {
            public byte ACLineStatus; // 0 = Offline (Battery), 1 = Online (AC), 255 = Unknown
            public byte BatteryFlag;
            public byte BatteryLifePercent;
            public byte SystemStatusFlag;
            public int BatteryLifeTime;
            public int BatteryFullLifeTime;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS lpSystemPowerStatus);

        public static bool CheckBatteryPowerSaver(out int batteryPercent)
        {
            batteryPercent = -1;
            try
            {
                if (GetSystemPowerStatus(out var status))
                {
                    batteryPercent = status.BatteryLifePercent;
                    // ACLineStatus 0 means running on DC battery (unplugged)
                    return status.ACLineStatus == 0 && status.BatteryLifePercent < 25;
                }
            }
            catch { }
            return false;
        }
    }
}
