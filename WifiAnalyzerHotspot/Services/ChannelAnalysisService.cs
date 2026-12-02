using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media;
using WifiAnalyzerHotspot.Models;

namespace WifiAnalyzerHotspot.Services
{
    public class ChannelAnalysisService
    {
        private static readonly int[] Standard24GChannels = new[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14 };
        private static readonly int[] Standard5GChannels = new[] { 36, 40, 44, 48, 52, 56, 60, 64, 100, 104, 108, 112, 116, 120, 124, 128, 132, 136, 140, 144, 149, 153, 157, 161, 165 };
        public static readonly int[] Standard6GChannels = new[] { 1, 5, 21, 37, 53, 69, 85, 101, 117, 133, 149, 165, 181, 197, 213, 229, 233 };
        public static readonly HashSet<int> PreferredScanningChannels6G = new() { 5, 21, 37, 53, 69, 85, 101, 117, 133, 149, 165, 181, 197, 213, 229 };

        private static readonly HashSet<int> Dfs5GChannels = new() { 52, 56, 60, 64, 100, 104, 108, 112, 116, 120, 124, 128, 132, 136, 140, 144 };

        private static int GetBondedBlock5G(int ch, int widthMHz)
        {
            if (widthMHz >= 160)
            {
                if (ch >= 36 && ch <= 64) return 1;
                if (ch >= 100 && ch <= 128) return 2;
                return ch / 32;
            }
            if (widthMHz >= 80)
            {
                if (ch >= 36 && ch <= 48) return 10;
                if (ch >= 52 && ch <= 64) return 11;
                if (ch >= 100 && ch <= 112) return 12;
                if (ch >= 116 && ch <= 128) return 13;
                if (ch >= 132 && ch <= 144) return 14;
                if (ch >= 149 && ch <= 161) return 15;
                return ch;
            }
            if (widthMHz >= 40)
            {
                if (ch >= 36 && ch <= 40) return 100;
                if (ch >= 44 && ch <= 48) return 101;
                if (ch >= 52 && ch <= 56) return 102;
                if (ch >= 60 && ch <= 64) return 103;
                if (ch >= 100 && ch <= 104) return 104;
                if (ch >= 108 && ch <= 112) return 105;
                if (ch >= 116 && ch <= 120) return 106;
                if (ch >= 124 && ch <= 128) return 107;
                if (ch >= 132 && ch <= 136) return 108;
                if (ch >= 140 && ch <= 144) return 109;
                if (ch >= 149 && ch <= 153) return 110;
                if (ch >= 157 && ch <= 161) return 111;
            }
            return ch;
        }

        private static int GetBondedBlock6G(int ch, int widthMHz)
        {
            int span = widthMHz >= 320 ? 64 : widthMHz >= 160 ? 32 : widthMHz >= 80 ? 16 : widthMHz >= 40 ? 8 : 4;
            return Math.Max(0, (ch - 1) / span);
        }

        /// <summary>
        /// Analyzes 2.4 GHz channels and calculates congestion, co-channel &amp; adjacent interference, and ratings.
        /// </summary>
        public List<ChannelRating> Analyze24GChannels(IEnumerable<WifiNetwork> networks)
        {
            var netList = networks.Where(n => n.Band.Contains("2.4") && !n.Band.Contains("6")).ToList();
            var ratings = new List<ChannelRating>();

            foreach (var ch in Standard24GChannels)
            {
                int coChannel = 0;
                int overlap = 0;
                double penalty = 0;

                foreach (var net in netList)
                {
                    int diff = Math.Abs(net.Channel - ch);
                    double weight = Math.Max(0.1, (net.SignalPercent / 100.0));
                    int halfSpan = net.ChannelWidthMHz >= 40 ? 6 : 4;

                    if (diff == 0)
                    {
                        coChannel++;
                        penalty += 25 * weight;
                    }
                    else if (diff <= halfSpan)
                    {
                        overlap++;
                        double falloff = Math.Max(2.0, (halfSpan + 1 - diff) * (20.0 / (halfSpan + 1)));
                        penalty += falloff * weight;
                    }
                }

                int score = Math.Max(0, (int)Math.Round(100 - penalty));
                var rating = new ChannelRating
                {
                    Channel = ch,
                    Band = "2.4 GHz",
                    Score = score,
                    CoChannelCount = coChannel,
                    OverlapCount = overlap
                };

                FormatRating(rating, isPrimary24G: (ch == 1 || ch == 6 || ch == 11));
                ratings.Add(rating);
            }

            var bestPrimary = ratings
                .Where(r => r.Channel == 1 || r.Channel == 6 || r.Channel == 11)
                .OrderByDescending(r => r.Score)
                .ThenBy(r => r.CoChannelCount)
                .ThenBy(r => r.OverlapCount)
                .FirstOrDefault();

            if (bestPrimary != null)
            {
                bestPrimary.IsRecommended = true;
                bestPrimary.StatusText = "Best 2.4 GHz Choice (Recommended)";
                bestPrimary.BadgeBrush = Brushes.LimeGreen;
            }

            return ratings;
        }

        /// <summary>
        /// Analyzes 5 GHz channels using true UNII 40/80/160 MHz channel bonding blocks.
        /// </summary>
        public List<ChannelRating> Analyze5GChannels(IEnumerable<WifiNetwork> networks)
        {
            var netList = networks.Where(n => n.Band.Contains("5") && !n.Band.Contains("6")).ToList();
            var ratings = new List<ChannelRating>();

            foreach (var ch in Standard5GChannels)
            {
                int coChannel = 0;
                int overlap = 0;
                double penalty = 0;
                bool isDfs = Dfs5GChannels.Contains(ch);

                foreach (var net in netList)
                {
                    int diff = Math.Abs(net.Channel - ch);
                    double weight = Math.Max(0.1, (net.SignalPercent / 100.0));

                    if (diff == 0)
                    {
                        coChannel++;
                        penalty += 20 * weight;
                    }
                    else if (net.ChannelWidthMHz >= 40 && GetBondedBlock5G(ch, net.ChannelWidthMHz) == GetBondedBlock5G(net.Channel, net.ChannelWidthMHz))
                    {
                        overlap++;
                        penalty += 10 * weight;
                    }
                }

                int score = Math.Max(0, (int)Math.Round(100 - penalty));
                var rating = new ChannelRating
                {
                    Channel = ch,
                    Band = "5 GHz",
                    Score = score,
                    CoChannelCount = coChannel,
                    OverlapCount = overlap
                };

                FormatRating(rating, isPrimary24G: false);
                if (isDfs) rating.StatusText += " (DFS)";
                ratings.Add(rating);
            }

            var best5G = ratings
                .OrderByDescending(r => r.Score)
                .ThenBy(r => Dfs5GChannels.Contains(r.Channel) ? 1 : 0) // Prefer non-DFS when tied for SoftAP compatibility
                .ThenBy(r => r.CoChannelCount)
                .ThenBy(r => r.OverlapCount)
                .FirstOrDefault();
            if (best5G != null)
            {
                best5G.IsRecommended = true;
                best5G.StatusText = Dfs5GChannels.Contains(best5G.Channel)
                    ? "Best 5 GHz Choice (DFS - Router Only)"
                    : "Best 5 GHz Choice (Cleanest • Hotspot Safe)";
                best5G.BadgeBrush = Brushes.LimeGreen;
            }

            return ratings;
        }

        /// <summary>
        /// Analyzes 6 GHz (Wi-Fi 6E / Wi-Fi 7) channels with true 80/160/320 MHz sub-band bonding and PSC prioritization.
        /// </summary>
        public List<ChannelRating> Analyze6GChannels(IEnumerable<WifiNetwork> networks)
        {
            var netList = networks.Where(n => (n.Band != null && n.Band.Contains("6")) || n.FrequencyMHz >= 5925).ToList();
            var ratings = new List<ChannelRating>();

            foreach (var ch in Standard6GChannels)
            {
                int coChannel = 0;
                int overlap = 0;
                double penalty = 0;
                bool isPsc = PreferredScanningChannels6G.Contains(ch);

                foreach (var net in netList)
                {
                    int diff = Math.Abs(net.Channel - ch);
                    double weight = Math.Max(0.1, (net.SignalPercent / 100.0));
                    int width = net.ChannelWidthMHz > 0 ? net.ChannelWidthMHz : 80;

                    if (diff == 0)
                    {
                        coChannel++;
                        penalty += 20 * weight;
                    }
                    else if (width >= 40 && GetBondedBlock6G(ch, width) == GetBondedBlock6G(net.Channel, width))
                    {
                        overlap++;
                        penalty += 8 * weight;
                    }
                }

                int score = Math.Max(0, (int)Math.Round(100 - penalty));
                var rating = new ChannelRating
                {
                    Channel = ch,
                    Band = "6 GHz",
                    Score = score,
                    CoChannelCount = coChannel,
                    OverlapCount = overlap
                };

                FormatRating(rating, isPrimary24G: false);
                if (isPsc && rating.Score >= 60)
                {
                    rating.StatusText = rating.Score >= 85 ? "Clear (PSC Fast Beacon)" : "PSC (Low Congestion)";
                }
                ratings.Add(rating);
            }

            var best6G = ratings
                .Where(r => PreferredScanningChannels6G.Contains(r.Channel))
                .OrderByDescending(r => r.Score)
                .ThenBy(r => r.CoChannelCount)
                .ThenBy(r => r.OverlapCount)
                .FirstOrDefault() ?? ratings.OrderByDescending(r => r.Score).ThenBy(r => r.OverlapCount).FirstOrDefault();

            if (best6G != null)
            {
                best6G.IsRecommended = true;
                best6G.StatusText = "Best 6 GHz Choice (Cleanest PSC)";
                best6G.BadgeBrush = Brushes.LimeGreen;
            }

            return ratings;
        }

        private static void FormatRating(ChannelRating rating, bool isPrimary24G)
        {
            if (rating.Score >= 85)
            {
                rating.Stars = "★★★★★";
                rating.StatusText = isPrimary24G ? "Excellent (Non-overlapping)" : "Clear";
                rating.BadgeBrush = Brushes.LimeGreen;
            }
            else if (rating.Score >= 70)
            {
                rating.Stars = "★★★★☆";
                rating.StatusText = "Good (Low Congestion)";
                rating.BadgeBrush = Brushes.Cyan;
            }
            else if (rating.Score >= 50)
            {
                rating.Stars = "★★★☆☆";
                rating.StatusText = "Moderate Traffic";
                rating.BadgeBrush = Brushes.Gold;
            }
            else if (rating.Score >= 30)
            {
                rating.Stars = "★★☆☆☆";
                rating.StatusText = "Congested";
                rating.BadgeBrush = Brushes.Orange;
            }
            else
            {
                rating.Stars = "★☆☆☆☆";
                rating.StatusText = "Heavy Interference";
                rating.BadgeBrush = Brushes.Red;
            }

            // Flag non-standard overlapping 2.4 GHz channels accurately without contradicting 5-star labels
            if (rating.Band.Contains("2.4") && !isPrimary24G && rating.Score > 50)
            {
                rating.Stars = "★★★☆☆";
                rating.StatusText = rating.Channel <= 11
                    ? "Overlapping Channel (Avoid 2-5, 7-10)"
                    : "Regional Edge Channel (Regulated)";
                rating.BadgeBrush = Brushes.Orange;
            }
        }

        /// <summary>
        /// Cross-analyzes ambient 2.4 GHz, 5 GHz, and 6 GHz spectrum and active client SNR to provide smart band &amp; channel steering advice.
        /// When automated band-steering policy enforcement is enabled, actively steers dual-band clients to 5 GHz / 6 GHz
        /// if client SNR exceeds the configured threshold, with dynamic fallback to 2.4 GHz if clients are distant.
        /// </summary>
        public (string RecommendedBand, string RecommendedChannel, string Advice) GetSmartSteeringRecommendation(
            IEnumerable<WifiNetwork> networks,
            int clientCount = 0,
            double avgClientSnr = 70.0,
            int snrThreshold = 60,
            bool enforcePolicy = true)
        {
            var netList = networks.ToList();
            bool has5GNetworks = netList.Any(n => (n.Band != null && (n.Band.Contains("5") || n.Band.Contains("6"))) || n.Channel > 14);

            var r24 = Analyze24GChannels(netList);
            var r5 = Analyze5GChannels(netList);
            var r6 = Analyze6GChannels(netList);

            var best24 = r24.Where(r => r.Channel == 1 || r.Channel == 6 || r.Channel == 11)
                            .OrderByDescending(r => r.Score)
                            .FirstOrDefault();

            // Prefer non-DFS channels for Windows SoftAP compatibility
            var best5 = r5.Where(r => !Dfs5GChannels.Contains(r.Channel))
                          .OrderByDescending(r => r.Score)
                          .FirstOrDefault() ?? r5.OrderByDescending(r => r.Score).FirstOrDefault();

            var best6 = r6.Where(r => PreferredScanningChannels6G.Contains(r.Channel))
                          .OrderByDescending(r => r.Score)
                          .FirstOrDefault();

            bool has6GNetworks = netList.Any(n => (n.Band != null && n.Band.Contains("6")) || n.FrequencyMHz >= 5925);
            int score24 = best24?.Score ?? 50;
            int score5 = has5GNetworks ? (best5?.Score ?? 90) : 0;
            int ch24 = best24?.Channel ?? 1;
            int ch5 = best5?.Channel ?? 36;
            string extra6G = has6GNetworks && best6 != null ? $" • Cleanest 6 GHz PSC: CH {best6.Channel} ({best6.Score}/100)" : "";

            // Automated Band-Steering Advisory
            if (enforcePolicy && has5GNetworks)
            {
                // Fallback condition: If clients are connected but experience weak SNR (< 45%), steer to 2.4 GHz for range safety
                if (clientCount > 0 && avgClientSnr < 45.0)
                {
                    string fallbackAdvice = $"⚠️ Dynamic Steering Fallback: Connected clients report low SNR ({avgClientSnr:F0}% < 45%). Recommend 2.4 GHz (Channel {ch24}) for coverage{extra6G}.";
                    return ("2.4 GHz", "2.4 GHz Band (Standard Compatibility)", fallbackAdvice);
                }

                // Optimal condition: Client SNR >= threshold (or no clients yet, preparing clean 5G/6G broadcast)
                if (clientCount == 0 || avgClientSnr >= snrThreshold)
                {
                    string policyAdvice = clientCount > 0
                        ? $"⚡ Band-Steering Policy Active: Clients healthy for 5 GHz (CH {ch5}, SNR: {avgClientSnr:F0}% ≥ {snrThreshold}% threshold){extra6G}."
                        : $"⚡ Band-Steering Policy Active: 5 GHz non-DFS CH {ch5} primed (Score: {score5}/100){extra6G}.";
                    return ("5 GHz", "5 GHz Band (High Speed 5 GHz • Auto-channel)", policyAdvice);
                }
            }

            // Standard RF cleanliness comparison fallback
            if (has5GNetworks && (score24 < 55 || score5 >= 80))
            {
                string advice = score24 < 55
                    ? $"⚠️ 2.4 GHz is congested (Score: {score24}/100). Auto-Steer recommends non-DFS 5 GHz CH {ch5} ({score5}/100){extra6G}."
                    : $"⚡ 5 GHz Band Recommended: Clean non-DFS CH {ch5} with minimal interference (Score: {score5}/100){extra6G}.";
                return ("5 GHz", "5 GHz Band (High Speed 5 GHz • Auto-channel)", advice);
            }
            else
            {
                string advice = has5GNetworks
                    ? $"✓ 2.4 GHz Channel {ch24} is optimal (Score: {score24}/100, {best24?.CoChannelCount ?? 0} competing APs){extra6G}."
                    : $"✓ 2.4 GHz Band Recommended (Channel {ch24}): Optimal standard spectrum ({best24?.CoChannelCount ?? 0} competing APs, score: {score24}/100).";
                return ("2.4 GHz", "2.4 GHz Band (Standard Compatibility)", advice);
            }
        }
    }
}
