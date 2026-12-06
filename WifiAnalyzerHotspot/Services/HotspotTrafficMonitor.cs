using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace WifiAnalyzerHotspot.Services
{
    /// <summary>
    /// Captures real per-client IPv4 packet byte counts on the Hotspot virtual SoftAP gateway IP
    /// via an elevated raw IPv4 socket (SIO_RCVALL), eliminating adapter-wide even-split estimates.
    /// </summary>
    public sealed class HotspotTrafficMonitor : IDisposable
    {
        private sealed class ByteCounter
        {
            public long DownBytes;
            public long UpBytes;
        }

        private readonly object _lock = new();
        private readonly ConcurrentDictionary<uint, ByteCounter> _counters = new();
        private Socket? _socket;
        private CancellationTokenSource? _cts;
        private string _boundGatewayIp = string.Empty;
        private string _boundSubnetCidr = string.Empty;
        private int _hasCapturedTraffic;
        private volatile bool _isCapturing;

        public bool IsCapturing => _isCapturing;
        public bool HasCapturedTraffic => Volatile.Read(ref _hasCapturedTraffic) != 0;

        internal static bool TryParseIpv4Uint(string? ipText, out uint value)
        {
            value = 0;
            if (string.IsNullOrWhiteSpace(ipText)) return false;
            if (!IPAddress.TryParse(ipText.Trim(), out var addr) || addr.AddressFamily != AddressFamily.InterNetwork)
                return false;
            value = BinaryPrimitives.ReadUInt32BigEndian(addr.GetAddressBytes());
            return true;
        }

        internal static bool TryParseCidr(string? cidr, out uint network, out uint mask)
        {
            network = 0;
            mask = 0;
            if (string.IsNullOrWhiteSpace(cidr)) return false;
            var parts = cidr.Trim().Split('/');
            if (parts.Length != 2) return false;
            if (!TryParseIpv4Uint(parts[0], out uint baseIp)) return false;
            if (!int.TryParse(parts[1], out int prefixLen) || prefixLen < 1 || prefixLen > 32) return false;
            mask = prefixLen == 32 ? uint.MaxValue : ~(uint.MaxValue >> prefixLen);
            network = baseIp & mask;
            return true;
        }

        private static bool IsUsableClientIp(uint ip, uint subnetNetwork, uint subnetMask, uint gatewayIp, uint broadcastIp)
        {
            if (ip == 0 || ip == uint.MaxValue || ip == gatewayIp || ip == broadcastIp) return false;
            if ((ip & 0xF0000000u) == 0xE0000000u) return false; // IPv4 multicast 224.0.0.0/4
            return (ip & subnetMask) == subnetNetwork;
        }

        /// <summary>
        /// Inspects a raw IPv4 packet and resolves whether it represents Download (to client DstIP)
        /// or Upload (from client SrcIP) inside the Hotspot subnet.
        /// </summary>
        internal static bool TryParseClientPacket(
            ReadOnlySpan<byte> packet,
            uint subnetNetwork,
            uint subnetMask,
            uint gatewayIp,
            out uint clientIp,
            out bool isDownload,
            out int byteLength)
        {
            clientIp = 0;
            isDownload = false;
            byteLength = 0;

            if (packet.Length < 20) return false;
            if ((packet[0] >> 4) != 4) return false;

            int ihl = (packet[0] & 0x0F) * 4;
            if (ihl < 20 || ihl > packet.Length) return false;

            int totalLen = BinaryPrimitives.ReadUInt16BigEndian(packet.Slice(2, 2));
            if (totalLen < ihl) totalLen = packet.Length;

            uint src = BinaryPrimitives.ReadUInt32BigEndian(packet.Slice(12, 4));
            uint dst = BinaryPrimitives.ReadUInt32BigEndian(packet.Slice(16, 4));
            uint broadcast = subnetNetwork | ~subnetMask;

            bool dstIsClient = IsUsableClientIp(dst, subnetNetwork, subnetMask, gatewayIp, broadcast);
            bool srcIsClient = IsUsableClientIp(src, subnetNetwork, subnetMask, gatewayIp, broadcast);

            if (dstIsClient && !srcIsClient)
            {
                clientIp = dst;
                isDownload = true;
                byteLength = totalLen;
                return true;
            }

            if (srcIsClient && !dstIsClient)
            {
                clientIp = src;
                isDownload = false;
                byteLength = totalLen;
                return true;
            }

            return false;
        }

        public void Start(string gatewayIp, string subnetCidr)
        {
            lock (_lock)
            {
                if (_isCapturing &&
                    string.Equals(_boundGatewayIp, gatewayIp, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(_boundSubnetCidr, subnetCidr, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                StopLocked();

                if (!TryParseIpv4Uint(gatewayIp, out uint gwIp) ||
                    !TryParseCidr(subnetCidr, out uint subnetNet, out uint subnetMask) ||
                    !IPAddress.TryParse(gatewayIp, out var bindAddr))
                {
                    return;
                }

                try
                {
                    var sock = new Socket(AddressFamily.InterNetwork, SocketType.Raw, ProtocolType.IP)
                    {
                        ReceiveBufferSize = 1024 * 1024
                    };
                    sock.Bind(new IPEndPoint(bindAddr, 0));
                    sock.IOControl(IOControlCode.ReceiveAll, BitConverter.GetBytes(1), null);

                    _socket = sock;
                    _cts = new CancellationTokenSource();
                    _boundGatewayIp = gatewayIp;
                    _boundSubnetCidr = subnetCidr;
                    _counters.Clear();
                    Interlocked.Exchange(ref _hasCapturedTraffic, 0);
                    _isCapturing = true;

                    var token = _cts.Token;
                    _ = Task.Factory.StartNew(
                        () => CaptureLoop(sock, subnetNet, subnetMask, gwIp, token),
                        token,
                        TaskCreationOptions.LongRunning,
                        TaskScheduler.Default);
                }
                catch
                {
                    StopLocked();
                }
            }
        }

        private void CaptureLoop(Socket sock, uint subnetNet, uint subnetMask, uint gwIp, CancellationToken token)
        {
            byte[] buffer = new byte[65536];
            try
            {
                while (!token.IsCancellationRequested)
                {
                    int received = sock.Receive(buffer);
                    if (received <= 0) continue;

                    if (TryParseClientPacket(buffer.AsSpan(0, received), subnetNet, subnetMask, gwIp,
                            out uint clientIp, out bool isDownload, out int byteLen))
                    {
                        var counter = _counters.GetOrAdd(clientIp, static _ => new ByteCounter());
                        if (isDownload)
                            Interlocked.Add(ref counter.DownBytes, byteLen);
                        else
                            Interlocked.Add(ref counter.UpBytes, byteLen);
                        Interlocked.Exchange(ref _hasCapturedTraffic, 1);
                    }
                }
            }
            catch
            {
                // Socket closed cleanly on Stop() or adapter reset
            }
            finally
            {
                _isCapturing = false;
            }
        }

        public bool TryTakeDeltaForIp(string? clientIp, out long downBytes, out long upBytes)
        {
            downBytes = 0;
            upBytes = 0;
            if (!TryParseIpv4Uint(clientIp, out uint ip)) return false;
            if (!_counters.TryGetValue(ip, out var counter)) return true;

            downBytes = Interlocked.Exchange(ref counter.DownBytes, 0);
            upBytes = Interlocked.Exchange(ref counter.UpBytes, 0);
            return true;
        }

        public void Stop()
        {
            lock (_lock)
            {
                StopLocked();
            }
        }

        private void StopLocked()
        {
            _isCapturing = false;
            _boundGatewayIp = string.Empty;
            _boundSubnetCidr = string.Empty;
            Interlocked.Exchange(ref _hasCapturedTraffic, 0);

            try { _cts?.Cancel(); } catch { }
            try { _socket?.Close(); } catch { }
            try { _socket?.Dispose(); } catch { }
            try { _cts?.Dispose(); } catch { }

            _socket = null;
            _cts = null;
            _counters.Clear();
        }

        public void Dispose() => Stop();
    }
}
