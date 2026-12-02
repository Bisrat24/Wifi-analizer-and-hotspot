using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using WifiAnalyzerHotspot.Models;

namespace WifiAnalyzerHotspot.Services
{
    public class SpeedTestService
    {
        private static readonly HttpClient _httpClient;

        static SpeedTestService()
        {
            var handler = new SocketsHttpHandler
            {
                AutomaticDecompression = System.Net.DecompressionMethods.None,
                PooledConnectionLifetime = TimeSpan.FromMinutes(3),
                MaxConnectionsPerServer = 16,
                EnableMultipleHttp2Connections = true
            };

            _httpClient = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
            _httpClient.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/124 Safari/537.36");
            _httpClient.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "*/*");
            _httpClient.DefaultRequestHeaders.TryAddWithoutValidation("Cache-Control", "no-cache");
        }

        // Diverse global multi-CDN endpoints (>=10 MB streaming payloads for accurate link saturation)
        private static readonly string[] CandidateDownloadUrls =
        {
            "https://speed.cloudflare.com/__down?bytes=25000000",
            "https://proof.ovh.net/files/10Mb.dat",
            "https://speed.hetzner.de/10MB.bin",
            "https://proof.ovh.net/files/100Mb.dat"
        };

        private static readonly string[] CandidateUploadUrls =
        {
            "https://speed.cloudflare.com/__up",
            "https://proof.ovh.net/cgi-bin/test.cgi"
        };

        private static readonly string[] PingTargets = { "1.1.1.1", "8.8.8.8", "9.9.9.9", "4.2.2.2" };

        // ─────────────────────────────────────────────────────────────────────────────
        public async Task RunFullTestAsync(SpeedTestMetrics metrics, Action<double> onGauge, CancellationToken ct)
        {
            try
            {
                UI(() => { metrics.Stage = SpeedTestStage.Ping; metrics.StatusMessage = "Measuring latency & jitter..."; metrics.Progress = 5; });
                bool online = await TestPingAsync(metrics, ct);
                if (ct.IsCancellationRequested) return;
                if (!online)
                {
                    UI(() => { metrics.Stage = SpeedTestStage.Failed; metrics.StatusMessage = "No internet route reachable for speed test."; metrics.Progress = 0; onGauge(0); });
                    return;
                }

                UI(() => { metrics.Stage = SpeedTestStage.Download; metrics.StatusMessage = "Selecting best CDN & testing download..."; metrics.Progress = 20; });
                await TestDownloadAsync(metrics, onGauge, ct);
                if (ct.IsCancellationRequested) return;

                UI(() => { metrics.Stage = SpeedTestStage.Upload; metrics.StatusMessage = "Measuring upload throughput..."; metrics.Progress = 65; });
                await TestUploadAsync(metrics, onGauge, ct);

                UI(() =>
                {
                    metrics.Stage = SpeedTestStage.Completed;
                    metrics.StatusMessage = $"Completed: ↓ {metrics.DownloadMbps} Mbps  ↑ {metrics.UploadMbps} Mbps  Ping {metrics.PingMs} ms";
                    metrics.Progress = 100;
                    onGauge(metrics.DownloadMbps);
                });
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                UI(() => { metrics.Stage = SpeedTestStage.Idle; metrics.StatusMessage = "Speed test cancelled."; onGauge(0); });
            }
            catch (Exception ex)
            {
                UI(() => { metrics.Stage = SpeedTestStage.Failed; metrics.StatusMessage = $"Speed test failed: {ex.Message}"; metrics.Progress = 0; onGauge(0); });
            }
        }

        // ─────────────────────────────────────────────────────────────────────────────
        private async Task<bool> TestPingAsync(SpeedTestMetrics metrics, CancellationToken ct)
        {
            // 1. Discover fastest reachable endpoint first so jitter is measured against ONE consistent server
            string bestTarget = "1.1.1.1";
            double bestLatency = double.MaxValue;
            using var probePing = new Ping();
            foreach (string target in PingTargets)
            {
                if (ct.IsCancellationRequested) return false;
                try
                {
                    var reply = await probePing.SendPingAsync(target, 900).WaitAsync(ct);
                    if (reply.Status == IPStatus.Success && reply.RoundtripTime < bestLatency)
                    {
                        bestLatency = reply.RoundtripTime;
                        bestTarget = target;
                    }
                }
                catch { }
            }

            using var ping = new Ping();
            var latencies = new List<double>();
            bool useTcpFallback = bestLatency == double.MaxValue;

            for (int i = 0; i < 6 && !ct.IsCancellationRequested; i++)
            {
                try
                {
                    if (!useTcpFallback)
                    {
                        var sw = Stopwatch.StartNew();
                        var reply = await ping.SendPingAsync(bestTarget, 1200).WaitAsync(ct);
                        sw.Stop();
                        if (reply.Status == IPStatus.Success)
                        {
                            latencies.Add(Math.Max(0.1, reply.RoundtripTime > 0 ? reply.RoundtripTime : sw.Elapsed.TotalMilliseconds));
                        }
                        else
                        {
                            double t = await TcpLatencyAsync(bestTarget, 443, ct);
                            if (t > 0) latencies.Add(t);
                        }
                    }
                    else
                    {
                        string target = PingTargets[i % PingTargets.Length];
                        double t = await TcpLatencyAsync(target, 443, ct);
                        if (t > 0)
                        {
                            bestTarget = target;
                            useTcpFallback = false;
                            latencies.Add(t);
                        }
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch
                {
                    double t = await TcpLatencyAsync(bestTarget, 443, ct);
                    if (t > 0) latencies.Add(t);
                }

                int ci = i;
                UI(() => metrics.Progress = 5 + (ci * 3));
                await Task.Delay(25, ct);
            }

            if (latencies.Count > 0)
            {
                double avg = latencies.Average();
                double jitter = latencies.Count > 1
                    ? Enumerable.Range(1, latencies.Count - 1).Select(i => Math.Abs(latencies[i] - latencies[i - 1])).Average()
                    : 0;
                UI(() => { metrics.PingMs = Math.Round(avg, 1); metrics.JitterMs = Math.Round(jitter, 1); });
                return true;
            }
            else
            {
                UI(() => { metrics.PingMs = 0; metrics.JitterMs = 0; });
                return false;
            }
        }

        private static async Task<double> TcpLatencyAsync(string host, int port, CancellationToken ct)
        {
            try
            {
                var sw = Stopwatch.StartNew();
                using var tcp = new TcpClient();
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(900);
                await tcp.ConnectAsync(host, port, cts.Token);
                sw.Stop();
                return sw.Elapsed.TotalMilliseconds;
            }
            catch { return -1; }
        }

        // ─────────────────────────────────────────────────────────────────────────────
        // Pre-flight probe to discover fastest responsive download endpoints
        private static async Task<List<string>> SelectResponsiveDownloadUrlsAsync(CancellationToken ct)
        {
            var responsive = new List<(string url, long latency)>();
            var tasks = CandidateDownloadUrls.Select(async url =>
            {
                try
                {
                    var sw = Stopwatch.StartNew();
                    using var req = new HttpRequestMessage(HttpMethod.Get, url);
                    req.Headers.Range = new RangeHeaderValue(0, 1024);
                    using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    cts.CancelAfter(1500);
                    using var resp = await _httpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
                    sw.Stop();
                    if (resp.IsSuccessStatusCode || resp.StatusCode == System.Net.HttpStatusCode.PartialContent)
                    {
                        lock (responsive)
                        {
                            responsive.Add((url, sw.ElapsedMilliseconds));
                        }
                    }
                }
                catch { }
            });

            await Task.WhenAll(tasks);

            var sorted = responsive.OrderBy(r => r.latency).Select(r => r.url).ToList();
            if (sorted.Count == 0)
            {
                sorted.Add("https://speed.cloudflare.com/__down?bytes=25000000");
                sorted.Add("https://proof.ovh.net/files/10Mb.dat");
            }
            return sorted;
        }

        // ─────────────────────────────────────────────────────────────────────────────
        // DOWNLOAD — 4 parallel streams, continuous loop, 800 ms sliding window
        private async Task TestDownloadAsync(SpeedTestMetrics metrics, Action<double> onGauge, CancellationToken ct)
        {
            const int TEST_MS = 7000;
            const int STREAMS = 4;
            const int RAMP_MS = 1200;

            var activeUrls = await SelectResponsiveDownloadUrlsAsync(ct);
            if (ct.IsCancellationRequested) return;

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TEST_MS + 1000);

            long totalBytes = 0;
            var tasks = new List<Task>();
            var sw = Stopwatch.StartNew();

            for (int s = 0; s < STREAMS; s++)
            {
                int sid = s;
                tasks.Add(Task.Run(async () =>
                {
                    byte[] buf = new byte[128 * 1024];
                    while (!cts.IsCancellationRequested && sw.ElapsedMilliseconds < TEST_MS)
                    {
                        try
                        {
                            string url = activeUrls[(sid + (int)(DateTime.UtcNow.Ticks % activeUrls.Count)) % activeUrls.Count];
                            string fullUrl = url.Contains('?') ? $"{url}&stream={sid}&t={DateTime.UtcNow.Ticks}" : $"{url}?stream={sid}&t={DateTime.UtcNow.Ticks}";
                            using var req = new HttpRequestMessage(HttpMethod.Get, fullUrl);
                            using var resp = await _httpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
                            if (!resp.IsSuccessStatusCode && resp.StatusCode != System.Net.HttpStatusCode.PartialContent)
                            {
                                await Task.Delay(50, cts.Token);
                                continue;
                            }
                            using var body = await resp.Content.ReadAsStreamAsync(cts.Token);
                            int read;
                            while ((read = await body.ReadAsync(buf.AsMemory(), cts.Token)) > 0)
                            {
                                Interlocked.Add(ref totalBytes, read);
                                if (sw.ElapsedMilliseconds >= TEST_MS) { cts.Cancel(); break; }
                            }
                        }
                        catch (OperationCanceledException) { break; }
                        catch { await Task.Delay(40, cts.Token); }
                    }
                }, cts.Token));
            }

            // Sliding-window measurement loop
            var history = new List<(long ms, long bytes)>();
            var samples = new List<double>();

            while (!cts.IsCancellationRequested && sw.ElapsedMilliseconds < TEST_MS)
            {
                await Task.Delay(80, ct);
                long now = sw.ElapsedMilliseconds;
                long cur = Interlocked.Read(ref totalBytes);
                history.Add((now, cur));

                while (history.Count > 1 && (now - history[0].ms) > 800) history.RemoveAt(0);

                if (history.Count >= 2)
                {
                    var oldest = history[0];
                    long db = cur - oldest.bytes;
                    long dt = now - oldest.ms;
                    if (dt > 100 && db > 0)
                    {
                        double mbps = (db * 8.0) / (dt * 1000.0);
                        if (now >= RAMP_MS) samples.Add(mbps);

                        long nowCopy = now;
                        UI(() =>
                        {
                            metrics.DownloadMbps = Math.Round(mbps, 2);
                            metrics.Progress = Math.Min(60, 20 + (nowCopy / (double)TEST_MS * 40));
                            onGauge(mbps);
                        });
                    }
                }
            }

            try { await Task.WhenAll(tasks); } catch { }
            sw.Stop();

            // Unbiased steady-state post-ramp average
            double final;
            if (samples.Count >= 3)
            {
                final = samples.Average();
            }
            else if (totalBytes > 0 && sw.ElapsedMilliseconds > 0)
            {
                final = (totalBytes * 8.0) / (sw.ElapsedMilliseconds * 1000.0);
            }
            else
            {
                final = 0.0;
            }

            final = Math.Round(final, 2);
            UI(() => { metrics.DownloadMbps = final; onGauge(final); });
        }

        // Custom HttpContent reporting transmitted bytes in real time so slow uplinks don't report 0.00 Mbps
        private sealed class ProgressPayloadContent : HttpContent
        {
            private readonly byte[] _data;
            private readonly Action<int> _onBytesWritten;

            public ProgressPayloadContent(byte[] data, Action<int> onBytesWritten)
            {
                _data = data;
                _onBytesWritten = onBytesWritten;
                Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            }

            protected override async Task SerializeToStreamAsync(System.IO.Stream stream, System.Net.TransportContext? context)
            {
                const int sliceSize = 16 * 1024;
                int offset = 0;
                while (offset < _data.Length)
                {
                    int chunk = Math.Min(sliceSize, _data.Length - offset);
                    await stream.WriteAsync(_data.AsMemory(offset, chunk)).ConfigureAwait(false);
                    offset += chunk;
                    _onBytesWritten(chunk);
                }
            }

            protected override bool TryComputeLength(out long length)
            {
                length = _data.Length;
                return true;
            }
        }

        // ─────────────────────────────────────────────────────────────────────────────
        // UPLOAD — streaming push with live byte progress and zero echo bloat
        private async Task TestUploadAsync(SpeedTestMetrics metrics, Action<double> onGauge, CancellationToken ct)
        {
            const int TEST_MS = 6000;
            const int STREAMS = 3;
            const int CHUNK = 512 * 1024; // 512 KB per payload chunk
            const int RAMP_MS = 900;

            // Probe reachable upload target
            string uploadUrl = CandidateUploadUrls[0];
            foreach (var candidate in CandidateUploadUrls)
            {
                if (ct.IsCancellationRequested) return;
                try
                {
                    using var probeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    probeCts.CancelAfter(1500);
                    using var testContent = new ByteArrayContent(new byte[1024]);
                    using var req = new HttpRequestMessage(HttpMethod.Post, candidate) { Content = testContent };
                    using var testResp = await _httpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, probeCts.Token);
                    if (testResp.IsSuccessStatusCode)
                    {
                        uploadUrl = candidate;
                        break;
                    }
                }
                catch { }
            }

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TEST_MS + 1000);

            long totalSent = 0;
            var tasks = new List<Task>();
            var sw = Stopwatch.StartNew();

            byte[] payload = new byte[CHUNK];
            new Random(1337).NextBytes(payload);

            for (int s = 0; s < STREAMS; s++)
            {
                int sid = s;
                tasks.Add(Task.Run(async () =>
                {
                    while (!cts.IsCancellationRequested && sw.ElapsedMilliseconds < TEST_MS)
                    {
                        try
                        {
                            string url = $"{uploadUrl}?s={sid}&t={DateTime.UtcNow.Ticks}";
                            using var content = new ProgressPayloadContent(payload, bytes => Interlocked.Add(ref totalSent, bytes));
                            using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = content };

                            using var chunkCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
                            chunkCts.CancelAfter(5000);

                            using var resp = await _httpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, chunkCts.Token);
                            if (!resp.IsSuccessStatusCode)
                            {
                                await Task.Delay(50, cts.Token);
                            }
                        }
                        catch (OperationCanceledException) { break; }
                        catch { await Task.Delay(30, cts.Token); }
                    }
                }, cts.Token));
            }

            // Sliding-window measurement loop
            var history = new List<(long ms, long bytes)>();
            var samples = new List<double>();

            while (!cts.IsCancellationRequested && sw.ElapsedMilliseconds < TEST_MS)
            {
                await Task.Delay(90, ct);
                long now = sw.ElapsedMilliseconds;
                long cur = Interlocked.Read(ref totalSent);
                history.Add((now, cur));

                while (history.Count > 1 && (now - history[0].ms) > 800) history.RemoveAt(0);

                if (history.Count >= 2)
                {
                    var oldest = history[0];
                    long db = cur - oldest.bytes;
                    long dt = now - oldest.ms;
                    if (dt > 100 && db > 0)
                    {
                        double mbps = (db * 8.0) / (dt * 1000.0);
                        if (now >= RAMP_MS) samples.Add(mbps);

                        long nowCopy = now;
                        UI(() =>
                        {
                            metrics.UploadMbps = Math.Round(mbps, 2);
                            metrics.Progress = Math.Min(95, 65 + (nowCopy / (double)TEST_MS * 30));
                            onGauge(mbps);
                        });
                    }
                }
            }

            try { await Task.WhenAll(tasks); } catch { }
            sw.Stop();

            double finalUp;
            if (samples.Count >= 3)
            {
                finalUp = samples.Average();
            }
            else if (totalSent > 0 && sw.ElapsedMilliseconds > 0)
            {
                finalUp = (totalSent * 8.0) / (sw.ElapsedMilliseconds * 1000.0);
            }
            else
            {
                finalUp = 0.0;
            }

            finalUp = Math.Round(finalUp, 2);
            UI(() => { metrics.UploadMbps = finalUp; onGauge(finalUp); });
        }

        // ─────────────────────────────────────────────────────────────────────────────
        private static void UI(Action a)
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.CheckAccess())
                dispatcher.BeginInvoke(a);
            else
                a();
        }
    }
}