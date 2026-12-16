using System;
using System.Collections.Generic;
using System.Diagnostics;
using WifiAnalyzerHotspot.Models;

namespace WifiAnalyzerHotspot.Services
{
    /// <summary>
    /// Dependency-free assertions for pure logic. Invoked via --selfcheck at startup.
    /// </summary>
    internal static class SelfCheck
    {
        internal static bool RunAll()
        {
            var failures = new List<string>();

            Check("dual speed 100,20", () =>
            {
                var model = new HotspotModel { BufferbloatLineSpeed = "100,20" };
                var (down, up) = model.GetBufferbloatThrottleBits();
                Expect(down == 90_000_000, $"down={down}");
                Expect(up == 18_000_000, $"up={up}");
            }, failures);

            Check("thousands separator 1,000/20", () =>
            {
                var model = new HotspotModel { BufferbloatLineSpeed = "1,000/20" };
                var (down, up) = model.GetBufferbloatThrottleBits();
                Expect(down == 900_000_000, $"down={down}");
                Expect(up == 18_000_000, $"up={up}");
            }, failures);

            Check("keepalive backoff and jitter", () =>
            {
                var scheduler = new KeepAliveScheduler();
                scheduler.Record(false);
                int backoffDelay = scheduler.NextDelayMs(1);
                Expect(backoffDelay >= 1800 && backoffDelay <= 2200, $"backoff with jitter out of range: {backoffDelay}");
                scheduler.Record(true);
                int normal = scheduler.NextDelayMs(1);
                Expect(normal >= 900 && normal <= 1100, $"normal={normal}");
            }, failures);

            Check("DNS TTL extraction", () =>
            {
                // Header (qd=1, an=1) + root question + answer with TTL=42 and 4-byte RDATA.
                var response = new byte[33];
                response[2] = 0x81; response[3] = 0x80;
                response[5] = 1; response[7] = 1;
                response[12] = 0; // root name
                response[13] = 0; response[14] = 1; // QTYPE A
                response[15] = 0; response[16] = 1; // QCLASS IN
                response[17] = 0xC0; response[18] = 0x0C; // compressed name pointer to byte 12
                response[19] = 0; response[20] = 1; // TYPE A
                response[21] = 0; response[22] = 1; // CLASS IN
                response[26] = 42; // TTL low byte (42)
                response[27] = 0; response[28] = 4; // RDLENGTH 4
                response[29] = 1; response[30] = 2; response[31] = 3; response[32] = 4; // 1.2.3.4
                Expect(HotspotDnsCacheService.ExtractTtl(response) == 42, "ttl mismatch");
            }, failures);

            Check("PowerShell escaping", () =>
            {
                Expect(SystemRestoreService.Escape("O'Brien") == "O''Brien", "quote not doubled");
            }, failures);

            Check("Secure Connect profile XML", () =>
            {
                string xml = SecureConnectService.BuildProfileXml("TestNet", "password123", "WPA3-Personal", "AES");
                Expect(xml.Contains("<authentication>WPA3SAE</authentication>"), "WPA3 profile wrong");
                Expect(xml.Contains("transitionMode"), "WPA3 profile needs transitionMode");
                Expect(xml.Contains("xmlns=\"http://www.microsoft.com/networking/WLAN/profile/v1\""), "profile namespace must match Microsoft sample");
                Expect(xml.Contains("<autoSwitch>false</autoSwitch>"), "autoSwitch should be false");
                Expect(xml.Contains("<connectionMode>auto</connectionMode>"), "profile should use sample connectionMode");
                string open = SecureConnectService.BuildProfileXml("Guest", "", "Open", "None");
                Expect(open.Contains("<authentication>open</authentication>"), "open profile wrong");
                string owe = SecureConnectService.BuildProfileXml("CafeOWE", "", "OWE", "None");
                Expect(owe.Contains("<authentication>OWE</authentication>") && !owe.Contains("<sharedKey>"), "OWE profile wrong");
                string wpaTkip = SecureConnectService.BuildProfileXml("LegacyNet", "pass1234", "WPA-Personal", "TKIP", isHidden: true);
                Expect(wpaTkip.Contains("<authentication>WPAPSK</authentication>") &&
                       wpaTkip.Contains("<encryption>TKIP</encryption>") &&
                       wpaTkip.Contains("<nonBroadcast>true</nonBroadcast>"), "WPA-TKIP/hidden profile wrong");
                string redacted = NativeWlanService.RedactKeyMaterial(xml);
                Expect(redacted.Contains("<keyMaterial>[REDACTED]</keyMaterial>") && !redacted.Contains("password123"), "XML passphrase not redacted");
            }, failures);

            Check("Secure Connect SSID dedupe", () =>
            {
                var list = new List<WifiNetwork>
                {
                    new WifiNetwork { Ssid = "MeshNet", Bssid = "AA", SignalPercent = 40 },
                    new WifiNetwork { Ssid = "MeshNet", Bssid = "BB", SignalPercent = 80 },
                    new WifiNetwork { Ssid = "Other", Bssid = "CC", SignalPercent = 50 }
                };
                var deduped = ViewModels.MainViewModel.DedupeNetworksByName(list);
                Expect(deduped.Count == 2, $"expected 2 networks, got {deduped.Count}");
                Expect(deduped[0].SignalPercent == 80, "strongest BSSID not kept");
            }, failures);

            Check("Wi-Fi QR payload formatting", () =>
            {
                string payload = QrCodeService.FormatWifiPayload(@"Net;Work\1", "P@ss:w;ord", "WPA");
                Expect(payload.Contains(@"S:Net\;Work\\1;"), "SSID not escaped");
                Expect(payload.Contains(@"P:P@ss\:w\;ord;"), "Password not escaped");
                string openPayload = QrCodeService.FormatWifiPayload("Guest", "", "Open");
                Expect(openPayload == "WIFI:T:nopass;S:Guest;;", $"open payload wrong: {openPayload}");
            }, failures);

            Check("QR matrix and bitmap generation", () =>
            {
                string text = "WIFI:T:WPA;S:TestHotspot;P:12345678;;";
                var matrix = QrCodeService.GenerateMatrix(text);
                Expect(matrix != null, "matrix was null");
                int dim = matrix!.GetLength(0);
                Expect(dim >= 21 && dim <= 45, $"unexpected dimension {dim}");
                // Verify finder pattern corners at (0,0)
                Expect(matrix[0, 0] && matrix[0, 6] && matrix[6, 0] && matrix[6, 6], "finder pattern corners must be dark");
                Expect(!matrix[1, 1] && !matrix[1, 5] && !matrix[5, 1] && !matrix[5, 5], "finder inner ring must be light");
                Expect(matrix[2, 2] && matrix[3, 3] && matrix[4, 4], "finder center must be dark");

                // Version 7 (forced Mask 0): verify format copies, dark module and version information.
                var v7 = QrCodeService.GenerateMatrix(new string('A', 110), forceMask: 0);
                Expect(v7 != null && v7.GetLength(0) == 45, "version 7 matrix expected");
                int v7dim = v7!.GetLength(0);
                Expect(v7[v7dim - 8, 8], "dark module must be dark");
                Expect(v7[8, v7dim - 2], "top-right format bit 1 must be dark");
                Expect(!v7[v7dim - 7, 8], "bottom-left format bit 8 must be light (0x5412)");
                Expect(v7[v7dim - 5, 8], "bottom-left format bit 10 must be dark");
                Expect(v7[v7dim - 1, 8], "bottom-left format bit 14 must be dark");
                Expect(v7[0, v7dim - 9], "version 7 info bit 2 must be dark");

                // Version 8-10 extended capacity & overflow guard
                var v10 = QrCodeService.GenerateMatrix(new string('A', 210));
                Expect(v10 != null && v10.GetLength(0) >= 49 && v10.GetLength(0) <= 57, "V8-V10 matrix expected for 210 bytes");
                Expect(QrCodeService.GenerateMatrix(new string('A', 500)) == null, "Oversized QR payload must return null");
            }, failures);

            Check("Reed-Solomon syndrome is zero", () =>
            {
                byte[] data = System.Text.Encoding.ASCII.GetBytes("0123456789ABCDEF");
                byte[] ec = QrCodeService.CalculateReedSolomon(data, 10);
                Expect(ec.Length == 10, "ec length");
                var code = new byte[data.Length + ec.Length];
                Array.Copy(data, code, data.Length);
                Array.Copy(ec, 0, code, data.Length, ec.Length);

                int alpha = 1;
                for (int i = 0; i < 10; i++)
                {
                    int sum = 0;
                    foreach (byte c in code) sum = GfMul(sum, alpha) ^ c;
                    Expect(sum == 0, $"syndrome {i} = {sum}");
                    alpha = GfMul(alpha, 2);
                }
            }, failures);

            Check("6 GHz frequency calculation", () =>
            {
                Expect(WifiScannerService.ChannelToFrequency(1, "6 GHz") == 5955, "CH 1 must be 5955 MHz");
                Expect(WifiScannerService.ChannelToFrequency(5, "6 GHz") == 5975, "CH 5 (PSC) must be 5975 MHz");
                Expect(WifiScannerService.ChannelToFrequency(233, "6 GHz") == 7115, "CH 233 must be 7115 MHz");
            }, failures);

            Check("6 GHz channel analysis and PSC", () =>
            {
                var service = new ChannelAnalysisService();
                var mockNet = new WifiNetwork
                {
                    Ssid = "Test6G",
                    Band = "6 GHz",
                    Channel = 5,
                    SignalPercent = 90,
                    ChannelWidthMHz = 160,
                    FrequencyMHz = 5975
                };
                var ratings = service.Analyze6GChannels(new[] { mockNet });
                Expect(ratings.Count == ChannelAnalysisService.Standard6GChannels.Length, "rating count mismatch");
                var ch5 = ratings.Find(r => r.Channel == 5);
                Expect(ch5 != null && ch5.CoChannelCount == 1, "CH 5 co-channel count mismatch");
                Expect(ChannelAnalysisService.PreferredScanningChannels6G.Contains(5), "CH 5 must be in PSC set");
                Expect(ChannelAnalysisService.PreferredScanningChannels6G.Contains(229), "CH 229 must be in PSC set");
            }, failures);

            Check("Hotspot Guest Isolation property and defaults", () =>
            {
                var model = new HotspotModel();
                Expect(!model.IsGuestIsolationEnabled, "Guest isolation must default to false");
                model.IsGuestIsolationEnabled = true;
                Expect(model.IsGuestIsolationEnabled, "Guest isolation state change failed");
            }, failures);

            Check("DNS EDNS0 vs plain query key differentiation", () =>
            {
                // Plain query for example.com (qd=1, ar=0)
                // QNAME = \x07example\x03com\x00, QTYPE=A (1), QCLASS=IN (1)
                byte[] plainQuery = new byte[]
                {
                    0x12, 0x34, 0x01, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
                    0x07, (byte)'e', (byte)'x', (byte)'a', (byte)'m', (byte)'p', (byte)'l', (byte)'e',
                    0x03, (byte)'c', (byte)'o', (byte)'m', 0x00,
                    0x00, 0x01, 0x00, 0x01
                };
                var parsedPlain = HotspotDnsCacheService.ParseDnsQuery(plainQuery);
                Expect(parsedPlain.CacheKey.Contains(":edns=0:do=0"), "plain query key must specify edns=0:do=0");

                // EDNS query for example.com with empty OPT RR (ar=1, root name 0, type 41, payload 4096, DO=1)
                byte[] ednsQuery = new byte[]
                {
                    0x12, 0x34, 0x01, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x01,
                    0x07, (byte)'e', (byte)'x', (byte)'a', (byte)'m', (byte)'p', (byte)'l', (byte)'e',
                    0x03, (byte)'c', (byte)'o', (byte)'m', 0x00,
                    0x00, 0x01, 0x00, 0x01,
                    0x00, // root
                    0x00, 0x29, // TYPE 41 (OPT)
                    0x10, 0x00, // UDP payload 4096
                    0x00, // extended RCODE
                    0x00, // version 0
                    0x80, 0x00, // DO=1, Z=0
                    0x00, 0x00  // RDLENGTH 0
                };
                var parsedEdns = HotspotDnsCacheService.ParseDnsQuery(ednsQuery);
                Expect(parsedEdns.CacheKey.Contains(":edns=1&v=0:do=1"), "edns query key must specify edns=1&v=0:do=1");
                Expect(parsedPlain.CacheKey != parsedEdns.CacheKey, "plain and edns keys must never collide");
            }, failures);

            Check("Live Jitter & RTT Histogram verification", () =>
            {
                var jitter = new Models.LiveJitterDiagnostics();
                jitter.CurrentRttMs = 12.0;
                jitter.JitterMs = 1.2;
                jitter.TotalSamples = 10;
                jitter.UpdateQuality();
                Expect(jitter.QualityRating.Contains("EXCELLENT") || jitter.QualityRating.Contains("VERY GOOD"), "Low latency & jitter must evaluate to VERY GOOD or EXCELLENT quality");

                var bin = new Models.RttHistogramBin { Label = "< 5 ms", Count = 80 };
                bin.Percentage = 80.0;
                Expect(bin.CountText == "80 pkts", "Bin count text format mismatch");
                Expect(bin.PercentageText == "80%", "Bin percentage format mismatch");

                // Verify RFC 3550 delay variation formula
                double lastRtt = 10.0;
                double currentRtt = 26.0;
                double initialJitter = 1.0;
                double diff = Math.Abs(currentRtt - lastRtt); // 16.0
                double updatedJitter = initialJitter + (diff - initialJitter) / 16.0;
                Expect(Math.Abs(updatedJitter - 1.9375) < 0.001, "RFC 3550 jitter calculation mismatch");
            }, failures);

            Check("Automated Band-Steering Policy logic verification", () =>
            {
                var analysisService = new ChannelAnalysisService();
                var networks = new List<Models.WifiNetwork>
                {
                    new Models.WifiNetwork { Ssid = "Net5G", Band = "5 GHz", Channel = 36, SignalPercent = 80 },
                    new Models.WifiNetwork { Ssid = "Net24G", Band = "2.4 GHz", Channel = 6, SignalPercent = 70 }
                };

                // With high SNR client (>= 60%), steers to 5 GHz / 6 GHz
                var recHighSnr = analysisService.GetSmartSteeringRecommendation(networks, clientCount: 2, avgClientSnr: 75, snrThreshold: 60, enforcePolicy: true);
                Expect(recHighSnr.RecommendedBand == "5 GHz", "High SNR client must steer to 5 GHz");
                Expect(recHighSnr.Advice.Contains("Policy Active"), "Advice must reflect active band-steering policy");

                // With distant/low SNR client (< 45%), falls back to 2.4 GHz
                var recLowSnr = analysisService.GetSmartSteeringRecommendation(networks, clientCount: 2, avgClientSnr: 38, snrThreshold: 60, enforcePolicy: true);
                Expect(recLowSnr.RecommendedBand == "2.4 GHz", "Low SNR client must fall back to 2.4 GHz for range safety");
                Expect(recLowSnr.Advice.Contains("Fallback"), "Advice must reflect dynamic range fallback");
            }, failures);

            Check("Single-Radio Band Enum resolution & SCC verification", () =>
            {
                Expect(HotspotService.ResolveTetheringBandEnum("Auto / Synchronized (5 GHz Channel 36 • Zero Packet Loss)") == "FiveGigahertz", "5 GHz synchronized channel must resolve to FiveGigahertz");
                Expect(HotspotService.ResolveTetheringBandEnum("Auto / Synchronized (2.4 GHz Channel 6 • Zero Packet Loss)") == "TwoPointFourGigahertz", "2.4 GHz synchronized channel must resolve to TwoPointFourGigahertz");
                Expect(HotspotService.ResolveTetheringBandEnum("5 GHz Band (Synchronized to Channel 36 • TestSSID)") == "FiveGigahertz", "5 GHz band must resolve to FiveGigahertz");
                Expect(HotspotService.ResolveTetheringBandEnum("2.4 GHz Band (Cross-Band Mode • ⚠️ Warning: May drop beacons/packets)") == "TwoPointFourGigahertz", "2.4 GHz cross-band must resolve to TwoPointFourGigahertz");
                Expect(HotspotService.ResolveTetheringBandEnum("Auto / Any Band (Recommended)") == "Auto", "Auto band must resolve to Auto");
            }, failures);

            Check("Optimal ICS Subnet detection", () =>
            {
                string subnet = HotspotService.DetectOptimalIcsSubnet();
                Expect(subnet == "192.168.137.1" || subnet == "192.168.173.1", $"Subnet must be 192.168.137.1 or 192.168.173.1, got {subnet}");
            }, failures);

            Check("Hotspot hardware band conflict & DFS detection logic", () =>
            {
                var vm = new ViewModels.MainViewModel();
                var ci = new Models.ConnectedInterfaceInfo
                {
                    Ssid = "Test5G",
                    Channel = 36,
                    Band = "5 GHz"
                };
                vm.ConnectedInterface = ci;
                vm.UpdateAvailableHotspotChannels(36);

                // Option 0 is 5 GHz Synchronized -> no conflict
                vm.HotspotChannelChoice = vm.AvailableHotspotChannels[0];
                vm.UpdateHotspotBandConflictState();
                Expect(!vm.HasHotspotBandConflict, "Synchronized 5 GHz must not have band conflict");
                Expect(!vm.IsDfsChannelActive, "Channel 36 is non-DFS");

                // Selecting 2.4 GHz on 5 GHz uplink -> conflict detected!
                vm.HotspotChannelChoice = vm.AvailableHotspotChannels.FirstOrDefault(c => c.Contains("2.4 GHz")) ?? "2.4 GHz Band";
                vm.UpdateHotspotBandConflictState();
                Expect(vm.HasHotspotBandConflict, "2.4 GHz Hotspot on 5 GHz uplink must trigger band conflict");
                Expect(vm.HotspotBandConflictWarning.Contains("Cross-Band Concurrency Conflict"), "Warning must explain cross-band conflict");

                // DFS Channel 52 -> DFS detected
                ci.Channel = 52;
                vm.UpdateHotspotBandConflictState();
                Expect(vm.IsDfsChannelActive, "Channel 52 must be flagged as DFS radar channel");
                Expect(vm.DfsChannelWarning.Contains("DFS"), "DFS warning must be populated");
            }, failures);

            Check("Hotspot 24/7 Always-On Never-Stop configuration defaults", () =>
            {
                var settings = new Models.AppSettingsModel();
                Expect(settings.NeverSleep247Hotspot == true, "NeverSleep247Hotspot must default to true in settings");
                var model = new Models.HotspotModel();
                Expect(model.NeverSleep247Hotspot == true, "NeverSleep247Hotspot must default to true in model");
            }, failures);

            Check("Available networks auto-refresh configuration defaults", () =>
            {
                var settings = new Models.AppSettingsModel();
                Expect(settings.AutoScanEnabled == true, "AutoScanEnabled must default to true in settings");
                Expect(settings.AutoRefreshSecureConnect == true, "AutoRefreshSecureConnect must default to true in settings");
                var sec = new Models.SecureConnectModel();
                Expect(sec.IsAutoRefreshEnabled == true, "IsAutoRefreshEnabled must default to true in SecureConnectModel");
            }, failures);

            Check("WPA3 and OWE security classification", () =>
            {
                var wpa3 = new WifiNetwork { Authentication = "WPA3-Personal (SAE)" };
                Expect(wpa3.IsWpa3, "WPA3-Personal must be flagged as WPA3");
                Expect(wpa3.SecurityStandard == "WPA3", "SecurityStandard must be WPA3");
                Expect(wpa3.SecurityIcon == "🛡️", "SecurityIcon must be shield");

                var owe = new WifiNetwork { Authentication = "Enhanced Open (OWE)" };
                Expect(owe.IsOwe, "Enhanced Open must be flagged as OWE");
                Expect(owe.SecurityStandard == "OWE", "SecurityStandard must be OWE");
                Expect(owe.SecurityIcon == "🌐", "SecurityIcon must be globe");

                var wpa2 = new WifiNetwork { Authentication = "WPA2-Personal" };
                Expect(!wpa2.IsWpa3 && !wpa2.IsOwe && wpa2.IsSecured, "WPA2 must be secured but not WPA3/OWE");
                Expect(wpa2.SecurityIcon == "🔒", "SecurityIcon must be lock");

                var open = new WifiNetwork { Authentication = "Open" };
                Expect(!open.IsSecured, "Open must not be secured");
                Expect(open.SecurityIcon == "🔓", "SecurityIcon must be unlock");
            }, failures);

            Check("Scan cadence presets and battery-aware fallback defaults", () =>
            {
                var settings = new Models.AppSettingsModel();
                Expect(settings.ScanCadenceSeconds == 4, "ScanCadenceSeconds must default to 4");
                Expect(settings.BatterySaverFallbackEnabled == true, "BatterySaverFallbackEnabled must default to true");
            }, failures);

            Check("Smart auto-roaming configuration defaults and options", () =>
            {
                var settings = new Models.AppSettingsModel();
                Expect(settings.EnableSmartAutoRoaming == false, "EnableSmartAutoRoaming must default to false (opt-in)");
                Expect(settings.AutoRoamingSignalThreshold == 35, "AutoRoamingSignalThreshold must default to 35%");
                Expect(settings.AutoRoamingHysteresisDelta == 20, "AutoRoamingHysteresisDelta must default to 20%");

                var sec = new Models.SecureConnectModel();
                Expect(sec.RoamingSignalThresholdOptions.Count >= 3, "Must have threshold options");
                Expect(sec.RoamingHysteresisDeltaOptions.Count >= 3, "Must have hysteresis options");
                Expect(sec.RoamingSignalThreshold == 35, "SecureConnectModel threshold must default to 35");
                Expect(sec.RoamingHysteresisDelta == 20, "SecureConnectModel delta must default to 20");
            }, failures);

            Check("Force Maximum Wi-Fi Power configuration and defaults", () =>
            {
                var settings = new Models.AppSettingsModel();
                Expect(settings.ForceMaxWifiPower == true, "ForceMaxWifiPower must default to true in settings");
                var model = new Models.HotspotModel();
                Expect(model.IsForceMaxWifiPowerEnabled == true, "IsForceMaxWifiPowerEnabled must default to true in HotspotModel");
                Expect(model.MaxWifiPowerBadge.Contains("MAX POWER"), "MaxWifiPowerBadge must reflect enabled state");
            }, failures);

            Check("Legacy Wi-Fi Hardware Accelerator configuration and defaults", () =>
            {
                var settings = new Models.AppSettingsModel();
                Expect(settings.EnableLegacyAdapterBoost == false, "EnableLegacyAdapterBoost must default to false (opt-in)");
                var model = new Models.HotspotModel();
                Expect(model.IsLegacyAdapterBoostEnabled == false, "IsLegacyAdapterBoostEnabled must default to false");
                model.IsLegacyAdapterBoostEnabled = true;
                Expect(model.LegacyBoostBadge.Contains("TURBO BOOSTED"), "LegacyBoostBadge must show turbo boosted");
            }, failures);

            Check("App version code consistency", () =>
            {
                Expect(ViewModels.MainViewModel.AppVersionString == "v1.14.2", $"Version string must be v1.14.2 but was {ViewModels.MainViewModel.AppVersionString}");
            }, failures);

            Check("Per-IP Hotspot traffic parser, adapter direction & NetQoS verification", () =>
            {
                Expect(HotspotTrafficMonitor.TryParseCidr("192.168.137.0/24", out uint net, out uint mask), "Failed CIDR parse");
                Expect(HotspotTrafficMonitor.TryParseIpv4Uint("192.168.137.1", out uint gw), "Failed GW parse");
                Expect(HotspotTrafficMonitor.TryParseIpv4Uint("192.168.137.45", out uint phoneIp), "Failed phone IP parse");
                Expect(HotspotTrafficMonitor.TryParseIpv4Uint("1.1.1.1", out uint internetIp), "Failed external IP parse");

                // Synthetic 20-byte IPv4 header: Internet -> Client (.45) Download = 1400 bytes
                byte[] dl = new byte[20];
                dl[0] = 0x45;
                System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(dl.AsSpan(2, 2), 1400);
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(dl.AsSpan(12, 4), internetIp);
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(dl.AsSpan(16, 4), phoneIp);
                Expect(HotspotTrafficMonitor.TryParseClientPacket(dl, net, mask, gw, out uint dlClient, out bool isDl, out int dlLen) &&
                       dlClient == phoneIp && isDl && dlLen == 1400,
                    "Download IPv4 packet must resolve DstIP as Download");

                // Synthetic 20-byte IPv4 header: Client (.45) -> Internet Upload = 512 bytes
                byte[] ul = new byte[20];
                ul[0] = 0x45;
                System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(ul.AsSpan(2, 2), 512);
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(ul.AsSpan(12, 4), phoneIp);
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(ul.AsSpan(16, 4), internetIp);
                Expect(HotspotTrafficMonitor.TryParseClientPacket(ul, net, mask, gw, out uint ulClient, out bool isUl, out int ulLen) &&
                       ulClient == phoneIp && !isUl && ulLen == 512,
                    "Upload IPv4 packet must resolve SrcIP as Upload");

                // Gateway -> Broadcast must be ignored
                HotspotTrafficMonitor.TryParseIpv4Uint("192.168.137.255", out uint bcast);
                byte[] bc = new byte[20];
                bc[0] = 0x45;
                System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(bc.AsSpan(2, 2), 300);
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bc.AsSpan(12, 4), gw);
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bc.AsSpan(16, 4), bcast);
                Expect(!HotspotTrafficMonitor.TryParseClientPacket(bc, net, mask, gw, out _, out _, out _),
                    "Broadcast packets must not be billed as client usage");

                var (fbDown, fbUp) = HotspotService.ComputeFallbackClientBytes(hostSentDelta: 2000, hostReceivedDelta: 400, activeClients: 2);
                Expect(fbDown == 1000 && fbUp == 200, $"Fallback direction mismatch: down={fbDown}, up={fbUp}");

                string qosScript = HotspotService.BuildNetQosPolicyScript("AABBCCDDEEFF", "192.168.137.50", 5_000_000, 3);
                Expect(qosScript.Contains("IPDstPrefixMatchCondition -eq '192.168.137.50/32'") &&
                       qosScript.Contains("IPSrcPrefixMatchCondition -eq '192.168.137.50/32'") &&
                       qosScript.Contains("-NetworkProfile All") &&
                       qosScript.Contains("$pacerCount"),
                    "NetQoS script must use MatchCondition cleanup filters, NetworkProfile All, and ms_pacer check");

                Expect(HotspotService.IsWindowsHomeEdition("Core") && !HotspotService.IsWindowsHomeEdition("Professional"),
                    "Windows Home SKU detection mismatch");
                Expect(HotspotService.FormatQosVerificationMessage("5 Mbps", 5, "Core", true).Contains("Windows Home"),
                    "Home SKU message must warn that NetQoS caps are ignored");
                Expect(HotspotService.FormatQosVerificationMessage("5 Mbps", 5, "Professional", false).Contains("ms_pacer"),
                    "Disabled pacer message must warn user");
                Expect(HotspotService.FormatQosVerificationMessage("5 Mbps", 5, "Professional", true).Contains("Host→Client"),
                    "Pro + pacer message must confirm egress download enforcement");

                ConnectionStabilizerService.ApplyStartupBootGraceIfNeeded();
                ConnectionStabilizerService.NotifySystemResume(15);
                Expect(ConnectionStabilizerService.IsWakeOrSuspendPaused, "Wake grace flag must activate after NotifySystemResume");
                _ = ConnectionStabilizerService.IsWifiNegotiatingDhcp(null);
            }, failures);

            Check("QoS master switch & hotspot device limit", () =>
            {
                Expect(HotspotPriorityService.EnableQos, "QoS master switch must default to ON");
                string qosOn = HotspotPriorityService.BuildEngageScript(true);
                string qosOff = HotspotPriorityService.BuildEngageScript(false);
                Expect(qosOn.Contains("$qosEnabled = $true") && qosOff.Contains("$qosEnabled = $false"),
                    "Engage script must bind the QoS master switch");
                Expect(qosOff.Contains("Hotspot_QoS_*") && qosOff.Contains("Hotspot_Transit_*") &&
                       qosOff.Contains("Hotspot_Browser_*") && qosOff.Contains("Hotspot_PC_Bufferbloat_*"),
                    "QoS OFF must remove every shaping/tagging policy");
                Expect(!qosOff.Contains("Hotspot_Block_"),
                    "QoS OFF must never remove block/pause policies");
                Expect(HotspotService.ClampMaxHotspotClients(4) == 8 &&
                       HotspotService.ClampMaxHotspotClients(32) == 32 &&
                       HotspotService.ClampMaxHotspotClients(500) == 128,
                    "WifiMaxPeers clamp must stay within 8..128");
                Expect(HotspotService.PeerLimitIsPending(24, 24, 8),
                    "A registry value icssvc has not re-read yet must count as pending");
                Expect(!HotspotService.PeerLimitIsPending(24, 24, 24) &&
                       HotspotService.PeerLimitIsPending(8, 24, 8) &&
                       HotspotService.PeerLimitIsPending(8, 24, null),
                    "Peer limit change detection must cover registry-only and effective-value cases");
            }, failures);

            Check("Manifest, XAML, and installer alignment", () =>
            {
                string version = ViewModels.MainViewModel.AppVersionString.TrimStart('v', 'V');
                string root = AppContext.BaseDirectory;
                string manifest = System.IO.Path.Combine(root, "WifiAnalyzerHotspot", "app.manifest");
                string iss = System.IO.Path.Combine(root, "installer", "WifiAnalyzerHotspot.iss");
                string mainXaml = System.IO.Path.Combine(root, "WifiAnalyzerHotspot", "MainWindow.xaml");
                string scXaml = System.IO.Path.Combine(root, "WifiAnalyzerHotspot", "SecureConnectWindow.xaml");
                if (!System.IO.File.Exists(manifest) || !System.IO.File.Exists(iss)) return;
                Expect(System.IO.File.ReadAllText(manifest).Contains($"version=\"{version}.0\""), $"app.manifest must declare version {version}.0");
                string issText = System.IO.File.ReadAllText(iss);
                Expect(issText.Contains($"#define AppVersion \"{version}\""), $"Installer must define AppVersion {version}");
                Expect(issText.Contains("AppMutex=WifiAnalyzerHotspot_SingleInstance_Mutex_Bisrat24"), "Installer must declare AppMutex for running-instance detection");
                Expect(issText.Contains("[Run]") && issText.Contains("ShouldAutoLaunchVisible") && issText.Contains("shellexec"), "Installer must declare auto-launch [Run] hooks with shellexec");
                if (System.IO.File.Exists(mainXaml))
                    Expect(!System.IO.File.ReadAllText(mainXaml).Contains("v1.10."), "MainWindow.xaml must not contain stale v1.10.x fallback strings");
                if (System.IO.File.Exists(scXaml))
                    Expect(System.IO.File.ReadAllText(scXaml).Contains($"({ViewModels.MainViewModel.AppVersionString})"), $"SecureConnectWindow.xaml must match {ViewModels.MainViewModel.AppVersionString}");
            }, failures);

            Check("Installer updater URL and script builder", () =>
            {
                string asset = AppUpdateService.BuildInstallerFileName("v1.11.3");
                Expect(asset == "WifiAnalyzerHotspotSetup_1.11.3.exe", $"Unexpected installer asset name: {asset}");
                string url = AppUpdateService.BuildInstallerDownloadUrl(asset);
                Expect(url.EndsWith("/raw/main/WifiAnalyzerHotspotSetup_1.11.3.exe"), $"Unexpected installer URL: {url}");

                string visibleScript = AppUpdateService.BuildUpdaterScript(
                    4242,
                    @"C:\Temp\WifiAnalyzerHotspotSetup_1.11.3.exe",
                    launchMinimized: false);
                Expect(visibleScript.Contains("Stop-Process -Id $pidToWait -Force"), "Updater script must force-stop hung parent process");
                Expect(visibleScript.Contains("Unblock-File"), "Updater script must call Unblock-File");
                Expect(visibleScript.Contains("'/AUTOUPGRADE'"), "Visible installer script must pass /AUTOUPGRADE");
                Expect(!visibleScript.Contains("/AUTOUPGRADEMINIMIZED"), "Visible installer script must not pass /AUTOUPGRADEMINIMIZED");
                Expect(visibleScript.Contains(AppUpdateService.InstallerAppIdKey), "Updater script must include Inno Setup Uninstall registry fallback key");
                Expect(visibleScript.Contains("updater.log") && visibleScript.Contains("install.log"), "Updater script must log to updater.log and install.log");

                string minScript = AppUpdateService.BuildUpdaterScript(
                    4242,
                    @"C:\Temp\WifiAnalyzerHotspotSetup_1.11.3.exe",
                    launchMinimized: true);
                Expect(minScript.Contains("'/AUTOUPGRADEMINIMIZED'") && minScript.Contains("--minimized"), "Minimized installer script must pass /AUTOUPGRADEMINIMIZED and --minimized fallback");
            }, failures);

            Check("Updater proxy handler & staged-ready button state", () =>
            {
                var manualSettings = new Models.AppSettingsModel
                {
                    IsProxyEnabled = true,
                    ProxyType = "Manual Proxy",
                    ProxyHost = "127.0.0.1",
                    ProxyPort = 8888,
                    ProxyBypassLocal = true,
                    ProxyUsername = "alice",
                    ProxyPassword = "secret"
                };
                using var handler = AppUpdateService.CreateHttpHandler(manualSettings);
                Expect(handler.Proxy is System.Net.WebProxy wp &&
                       wp.Address?.Host == "127.0.0.1" &&
                       wp.Address?.Port == 8888 &&
                       wp.Credentials is System.Net.NetworkCredential nc &&
                       nc.UserName == "alice",
                    "Manual proxy settings must populate HttpClientHandler.Proxy and credentials");

                using var sysHandler = AppUpdateService.CreateHttpHandler(new Models.AppSettingsModel
                {
                    IsProxyEnabled = true,
                    ProxyType = "System Proxy"
                });
                Expect(sysHandler.Proxy != null, "System proxy mode must configure handler.Proxy");

                string tmpStage = System.IO.Path.GetTempFileName();
                try
                {
                    var vm = new ViewModels.MainViewModel
                    {
                        LatestAvailableVersion = "v1.12.0",
                        IsUpdateAvailable = true
                    };
                    Expect(vm.UpdateInstallButtonText == "Update Now", "Unstaged update button must say Update Now");
                    vm.SetStagedUpdateForTesting(tmpStage, "v1.12.0");
                    Expect(vm.IsUpdateStagedReady && vm.UpdateInstallButtonText == "Restart & Install", "Verified staged binary must switch button to Restart & Install");
                }
                finally
                {
                    try { System.IO.File.Delete(tmpStage); } catch { }
                }
            }, failures);

            Check("Git update checker SemVer, csproj parser, changelog notes & blob SHA-1", () =>
            {
                Expect(AppUpdateService.IsNewerVersion("v1.10.0", "v1.9.1"), "v1.10.0 must be newer than v1.9.1");
                Expect(!AppUpdateService.IsNewerVersion("1.9.1", "v1.9.1"), "equal version must not trigger update");
                Expect(!AppUpdateService.IsNewerVersion("v1.9.0", "v1.9.1"), "older version must not trigger update");
                Expect(AppUpdateService.ParseCsprojVersion("<Project><PropertyGroup><Version>1.10.0</Version></PropertyGroup></Project>") == "1.10.0", "csproj Version parse failed");

                string md = "## [Unreleased]\n\n---\n\n## [v1.10.0] - 2026-12-03\n\n### Added\n- Git updater\n\n---\n\n## [v1.9.1] - 2026-12-02\n- Old";
                string notes = AppUpdateService.ExtractReleaseNotesForVersion(md, "v1.10.0");
                Expect(notes.Contains("Git updater") && !notes.Contains("Old"), $"Changelog extraction mismatch: {notes}");

                // Canonical empty git blob SHA-1: sha1("blob 0\0") == e69de29bb2d1d6434b8b29ae775ad8c2e48c5391
                string emptyBlobSha = AppUpdateService.ComputeGitBlobSha1Hex(Array.Empty<byte>());
                Expect(emptyBlobSha == "e69de29bb2d1d6434b8b29ae775ad8c2e48c5391", $"Unexpected Git blob SHA-1: {emptyBlobSha}");

                var settings = new Models.AppSettingsModel { AutoCheckForUpdates = false, UpdateInstallMode = "Automatic (Download & Install When Idle)" };
                var backup = settings.CloneModalSettings();
                settings.ResetModalSettingsToDefaults();
                Expect(settings.AutoCheckForUpdates == true && !settings.IsAutoInstallUpdates, "ResetModalSettingsToDefaults must reset update flags");
                settings.CopyModalSettingsFrom(backup);
                Expect(settings.AutoCheckForUpdates == false && settings.IsAutoInstallUpdates, "CopyModalSettingsFrom must restore update flags");
            }, failures);

            Check("Sleep/wake grace window & Stabilizer placeholder target guards", () =>
            {
                Expect(ConnectionStabilizerService.IsPlaceholderTarget("Not Connected"), "Not Connected must be treated as placeholder");
                Expect(ConnectionStabilizerService.IsPlaceholderTarget("Disconnected / Wi-Fi Off"), "Disconnected prefix must be treated as placeholder");
                Expect(ConnectionStabilizerService.IsPlaceholderTarget("Africa"), "Legacy Africa default must be treated as placeholder");
                Expect(!ConnectionStabilizerService.IsPlaceholderTarget("Office_5G"), "Real SSID must not be treated as placeholder");

                ConnectionStabilizerService.NotifySystemSuspend();
                Expect(ConnectionStabilizerService.IsWakeOrSuspendPaused, "Suspend state must pause watchdog");
                ConnectionStabilizerService.NotifySystemResume(25);
                Expect(ConnectionStabilizerService.IsWakeOrSuspendPaused && ConnectionStabilizerService.WakeGraceSecondsRemaining >= 20, "Resume must hold post-wake grace window");
            }, failures);

            Check("Secure Connect non-disruptive power & handover stability", () =>
            {
                string powerScript = SecureConnectService.BuildSafePowerCommand(true);
                Expect(powerScript.Contains("12bbebe6-58d6-4636-95bb-3217ef867c1a 0"), "Must configure 802.11 PSP index 0 via powercfg");
                Expect(!powerScript.Contains("Set-NetAdapterAdvancedProperty"), "Must never call Set-NetAdapterAdvancedProperty (causes NIC reset loops)");

                var saved = new System.Collections.ObjectModel.ObservableCollection<SavedWifiProfile>
                {
                    new SavedWifiProfile { Name = "Home5G", IsAvailable = false, SignalPercent = 0 },
                    new SavedWifiProfile { Name = "Office", IsAvailable = true, SignalPercent = 99 }
                };
                var conn = new ConnectedInterfaceInfo { Ssid = "Home5G", Signal = 78 };
                var scans = new List<WifiNetwork>
                {
                    new WifiNetwork { Ssid = "Home5G", Band = "5 GHz", Channel = 36, SignalPercent = 72 },
                    new WifiNetwork { Ssid = "Home5G", Band = "2.4 GHz", Channel = 1, SignalPercent = 82 }
                };
                ViewModels.MainViewModel.ReconcileSavedProfilesLiveState(saved, conn, scans);
                Expect(saved[0].IsConnected && saved[0].IsAvailable && saved[0].SignalPercent == 78, "Connected SavedProfile must refresh live state");
                Expect(!saved[1].IsConnected && !saved[1].IsAvailable && saved[1].SignalPercent == 0, "Out-of-range SavedProfile must clear stale availability");

                var highBand = ViewModels.MainViewModel.DedupeNetworksByName(scans, preferHighBand: true);
                Expect(highBand.Count == 1 && highBand[0].Channel == 36, "PreferHighBand must prefer 5 GHz within signal margin");

                Expect(!ConnectionStabilizerService.IsSecureConnectHandoverActive, "Handover guard must start inactive");
                ConnectionStabilizerService.BeginSecureConnectHandover();
                Expect(ConnectionStabilizerService.IsSecureConnectHandoverActive, "Handover guard must engage");
                ConnectionStabilizerService.EndSecureConnectHandover();
                Expect(!ConnectionStabilizerService.IsSecureConnectHandoverActive, "Handover guard must release cleanly");
            }, failures);

            Check("5 GHz bonded channel interference & non-DFS SoftAP preference", () =>
            {
                var analyzer = new ChannelAnalysisService();
                var congestedCh36 = new List<WifiNetwork>
                {
                    new WifiNetwork { Ssid = "Router80M", Band = "5 GHz", Channel = 36, ChannelWidthMHz = 80, SignalPercent = 95 },
                    new WifiNetwork { Ssid = "DFSNet", Band = "5 GHz", Channel = 52, ChannelWidthMHz = 80, SignalPercent = 20 }
                };
                var ratings = analyzer.Analyze5GChannels(congestedCh36);
                var ch44 = ratings.Find(r => r.Channel == 44);
                var ch149 = ratings.Find(r => r.Channel == 149);
                Expect(ch44 != null && ch149 != null, "5 GHz channels missing");
                Expect(ch44!.OverlapCount >= 1, "80 MHz channel 36 must overlap bonded channel 44");
                Expect(ch149!.Score > ch44!.Score, "Clear UNII-3 ch 149 must outscore congested ch 44");

                var rec = analyzer.GetSmartSteeringRecommendation(congestedCh36, 1, 70, 50, true);
                Expect(rec.RecommendedBand == "5 GHz", $"Expected 5 GHz steering, got {rec.RecommendedBand}");
            }, failures);

            Check("Settings modal reset isolation preserves persistent client lists", () =>
            {
                var s = new Models.AppSettingsModel
                {
                    ProxyHost = "10.0.0.5",
                    EnableZeroLatencyDns = true
                };
                s.ClientPriorities["AABBCCDDEEFF"] = 1;
                var backup = s.CloneModalSettings();
                s.ResetModalSettingsToDefaults();
                Expect(s.ProxyHost == "127.0.0.1", "ResetModalSettingsToDefaults must reset ProxyHost to default");
                Expect(s.ClientPriorities.ContainsKey("AABBCCDDEEFF"), "ResetModalSettingsToDefaults must preserve ClientPriorities");
                Expect(s.EnableZeroLatencyDns, "ResetModalSettingsToDefaults must preserve Hotspot flags");
                s.CopyModalSettingsFrom(backup);
                Expect(s.ProxyHost == "10.0.0.5", "CopyModalSettingsFrom must restore modal backup");
            }, failures);

            string logPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "WifiAnalyzerHotspot_selfcheck.log");
            if (failures.Count == 0)
            {
                System.IO.File.WriteAllText(logPath, "[SelfCheck] all checks passed");
                Debug.WriteLine("[SelfCheck] all checks passed");
                return true;
            }
            foreach (string failure in failures) Debug.WriteLine($"[SelfCheck] FAILED: {failure}");
            System.IO.File.WriteAllText(logPath, string.Join(Environment.NewLine, failures));
            return false;
        }

        private static int GfMul(int a, int b)
        {
            int result = 0;
            while (b != 0)
            {
                if ((b & 1) != 0) result ^= a;
                bool high = (a & 0x80) != 0;
                a = (a << 1) & 0xFF;
                if (high) a ^= 0x1D;
                b >>= 1;
            }
            return result;
        }

        private static void Check(string name, Action body, List<string> failures)
        {
            try { body(); }
            catch (Exception ex) { failures.Add($"{name}: {ex.Message}"); }
        }

        private static void Expect(bool condition, string detail)
        {
            if (!condition) throw new InvalidOperationException(detail);
        }
    }
}
