using System;
using System.Buffers;
using System.Collections.Generic;
using System.Text;
using Glacier.Bundle.Budgeting;
using Glacier.Bundle.Core;
using Xunit;

namespace Glacier.Bundle.Tests
{
    public class EntropyPruneTests
    {
        [Fact]
        public void AdaptiveMarkovScorer_RepeatedTextHasMuchLowerConditionalSurprisalThanNovelText()
        {
            var scorer = new AdaptiveMarkovSurprisalScorer();
            string context = string.Join('\n', new[]
            {
                "[INFO] Heartbeat worker-01 status=200 latency=1.2ms queue=0",
                "[INFO] Heartbeat worker-01 status=200 latency=1.2ms queue=0",
                "[INFO] Heartbeat worker-01 status=200 latency=1.2ms queue=0",
                "[INFO] Heartbeat worker-01 status=200 latency=1.2ms queue=0"
            });

            string redundant = "[INFO] Heartbeat worker-01 status=200 latency=1.2ms queue=0";
            string novel = "CRITICAL: WAL checksum mismatch 0x9F42A1 on shard-7 (port 6381)!";

            double redundantBits = scorer.ScoreSurprisalBits(redundant, context);
            double novelBits = scorer.ScoreSurprisalBits(novel, context);

            double redundantBpc = redundantBits / redundant.Length;
            double novelBpc = novelBits / novel.Length;

            Assert.True(redundantBpc < 1.5, $"Expected redundant text < 1.5 bits/char, got {redundantBpc:F3}");
            Assert.True(novelBpc > 4.0, $"Expected novel text > 4.0 bits/char, got {novelBpc:F3}");
            Assert.True(novelBpc > redundantBpc * 3.0, $"Expected novel ({novelBpc:F3}) >> redundant ({redundantBpc:F3})");
        }

        [Fact]
        public void EntropyPrune_RetainsStrictlyMoreCriticalFactsThanHeadTailAndStrictPrune()
        {
            // Realistic verbose agent/system log with 4 critical facts buried in the middle among repetitive boilerplate
            var sb = new StringBuilder();
            for (int i = 0; i < 14; i++)
            {
                sb.AppendLine("[INFO] 2026-12-09T07:00:00Z HealthCheck worker-pool-alpha status=OK active_jobs=0 cpu=4.2% mem=312MB");
            }
            sb.AppendLine("ALERT_1: DenseOrderBook crossed-book anomaly detected on market 0x8B3F7C (bid=0.74 >= ask=0.73).");
            for (int i = 0; i < 10; i++)
            {
                sb.AppendLine("[INFO] 2026-12-09T07:00:00Z HealthCheck worker-pool-alpha status=OK active_jobs=0 cpu=4.2% mem=312MB");
            }
            sb.AppendLine("CONSTRAINT_2: NEVER enable Tier1AllowTakerEntries on Helsinki VPS 65.21.55.250; keep PostOnly <= $0.82.");
            for (int i = 0; i < 10; i++)
            {
                sb.AppendLine("[INFO] 2026-12-09T07:00:00Z HealthCheck worker-pool-alpha status=OK active_jobs=0 cpu=4.2% mem=312MB");
            }
            sb.AppendLine("BUGFIX_3: Root cause was missing OnBestBidAsk pruning in ClobJsonSpanParser line 418.");
            for (int i = 0; i < 10; i++)
            {
                sb.AppendLine("[INFO] 2026-12-09T07:00:00Z HealthCheck worker-pool-alpha status=OK active_jobs=0 cpu=4.2% mem=312MB");
            }
            sb.AppendLine("METRIC_4: Causal 30s-dwell backtest achieved 94.3% WR (33W/2L, +$114.02, 0/184 negative 24h windows).");
            for (int i = 0; i < 14; i++)
            {
                sb.AppendLine("[INFO] 2026-12-09T07:00:00Z HealthCheck worker-pool-alpha status=OK active_jobs=0 cpu=4.2% mem=312MB");
            }

            string verboseTrace = sb.ToString();
            string[] criticalFacts =
            {
                "0x8B3F7C",
                "65.21.55.250",
                "ClobJsonSpanParser",
                "94.3% WR"
            };

            const int tightBudget = 140; // ~560 chars out of ~6,500 chars (~91% compression!)

            var entropyBuilder = new CompactingBundleBuilder(
                new TokenBudget(tightBudget, defaultStrategy: CompactionStrategy.EntropyPrune));
            entropyBuilder.AddSection("Trace", 100, verboseTrace);
            string entropyOut = entropyBuilder.Build();

            var headTailBuilder = new CompactingBundleBuilder(
                new TokenBudget(tightBudget, defaultStrategy: CompactionStrategy.HeadTailTruncate));
            headTailBuilder.AddSection("Trace", 100, verboseTrace);
            string headTailOut = headTailBuilder.Build();

            var strictBuilder = new CompactingBundleBuilder(
                new TokenBudget(tightBudget, defaultStrategy: CompactionStrategy.StrictPrune));
            strictBuilder.AddSection("Trace", 100, verboseTrace);
            string strictOut = strictBuilder.Build();

            int entropyHits = CountPresent(entropyOut, criticalFacts);
            int headTailHits = CountPresent(headTailOut, criticalFacts);
            int strictHits = CountPresent(strictOut, criticalFacts);

            Assert.Equal(4, entropyHits);
            Assert.True(entropyHits > headTailHits, $"Expected EntropyPrune ({entropyHits}) > HeadTailTruncate ({headTailHits})");
            Assert.True(entropyHits > strictHits, $"Expected EntropyPrune ({entropyHits}) > StrictPrune ({strictHits})");

            // Verify budget compliance
            var estimator = new HeuristicTokenEstimator();
            Assert.True(estimator.EstimateTokens(entropyOut) <= tightBudget,
                $"EntropyPrune output exceeded budget: {estimator.EstimateTokens(entropyOut)} > {tightBudget}");

            // Verify original reading order is preserved!
            int pos1 = entropyOut.IndexOf("ALERT_1", StringComparison.Ordinal);
            int pos2 = entropyOut.IndexOf("CONSTRAINT_2", StringComparison.Ordinal);
            int pos3 = entropyOut.IndexOf("BUGFIX_3", StringComparison.Ordinal);
            int pos4 = entropyOut.IndexOf("METRIC_4", StringComparison.Ordinal);
            Assert.True(pos1 >= 0 && pos1 < pos2 && pos2 < pos3 && pos3 < pos4,
                $"Expected original reading order preserved, got indices {pos1}, {pos2}, {pos3}, {pos4}");
        }

        [Fact]
        public void EntropyPrune_SupportsPluggableCustomSurprisalScorer()
        {
            var customScorer = new KeywordBoostMockScorer("SECRET_INVARIANT");
            var budget = new TokenBudget(
                totalBudget: 30,
                defaultStrategy: CompactionStrategy.EntropyPrune,
                surprisalScorer: customScorer);

            string text = string.Join('\n', new[]
            {
                "Line 1: Normal introductory sentence with routine words.",
                "Line 2: SECRET_INVARIANT must never be dropped.",
                "Line 3: Another routine concluding sentence here.",
                "Line 4: More filler text to push past the token limit."
            });

            var builder = new CompactingBundleBuilder(budget);
            builder.AddSection("Doc", 10, text);
            string output = builder.Build();

            Assert.Contains("SECRET_INVARIANT", output);
            Assert.True(budget.EstimateTokens(output) <= 30);
        }

        [Fact]
        public void EntropyPrune_WorksAsPerSectionStrategyOverrideUnderStrictPrune()
        {
            var budget = new TokenBudget(totalBudget: 95, defaultStrategy: CompactionStrategy.StrictPrune);
            var builder = new CompactingBundleBuilder(budget);

            builder.AddSection("System", 100, "SYSTEM: Always verify invariants before deploy.", isFixed: true);

            var logSb = new StringBuilder();
            for (int i = 0; i < 8; i++)
            {
                logSb.AppendLine("[DEBUG] Polling telemetry endpoint /metrics -> 200 OK (0ms)");
            }
            logSb.AppendLine("[ERROR] Vault decryption failed on node-eu-04 with code E_AUTH_771");
            for (int i = 0; i < 8; i++)
            {
                logSb.AppendLine("[DEBUG] Polling telemetry endpoint /metrics -> 200 OK (0ms)");
            }

            builder.AddSection("Telemetry", 50, logSb.ToString(), strategyOverride: CompactionStrategy.EntropyPrune);

            string output = builder.Build();
            Assert.Contains("SYSTEM: Always verify invariants", output);
            Assert.Contains("E_AUTH_771", output);
            Assert.True(budget.EstimateTokens(output) <= 95);
        }

        [Fact]
        public void EntropyPrune_WriteToMatchesBuildAndSplitsLongSingleLineParagraphs()
        {
            string longParagraph =
                "The routine periodic heartbeat check completed successfully without any anomalies. " +
                "The routine periodic heartbeat check completed successfully without any anomalies. " +
                "The routine periodic heartbeat check completed successfully without any anomalies. " +
                "CRITICAL: FPGA DMA ring buffer overflow at address 0xDEADBEEF requires immediate reset! " +
                "The routine periodic heartbeat check completed successfully without any anomalies. " +
                "The routine periodic heartbeat check completed successfully without any anomalies.";

            var budget = new TokenBudget(totalBudget: 45, defaultStrategy: CompactionStrategy.EntropyPrune);
            var builder = new CompactingBundleBuilder(budget);
            builder.AddSection("Paragraph", 100, longParagraph);

            string built = builder.Build();
            var buffer = new ArrayBufferWriter<char>();
            builder.WriteTo(buffer);
            string written = new string(buffer.WrittenSpan);

            Assert.Equal(built, written);
            Assert.Contains("0xDEADBEEF", built);
            Assert.True(budget.EstimateTokens(built) <= 45);
        }

        [Fact]
        public void EntropyPrune_HandlesTinyBudgetsAndEdgeInputsSafely()
        {
            var budget = new TokenBudget(totalBudget: 3, defaultStrategy: CompactionStrategy.EntropyPrune);
            var builder = new CompactingBundleBuilder(budget);
            builder.AddSection("Huge", 10, "Line A: some text\nLine B: UNIQUE_TOKEN_999999999\nLine C: some text");

            string result = builder.Build();
            Assert.True(budget.EstimateTokens(result) <= 3);
            Assert.Equal(string.Empty, budget.PruneByEntropy(string.Empty, 10));
            Assert.Equal(string.Empty, budget.PruneByEntropy("hello world", 0));
            Assert.Equal("short", budget.PruneByEntropy("short", 10));
        }

        private static int CountPresent(string text, string[] needles)
        {
            int hits = 0;
            foreach (string needle in needles)
            {
                if (text.Contains(needle, StringComparison.Ordinal))
                {
                    hits++;
                }
            }
            return hits;
        }

        private sealed class KeywordBoostMockScorer : ITokenSurprisalScorer
        {
            private readonly string _keyword;

            public KeywordBoostMockScorer(string keyword) => _keyword = keyword;

            public double ScoreSurprisalBits(ReadOnlySpan<char> text, ReadOnlySpan<char> context = default) =>
                text.IndexOf(_keyword, StringComparison.Ordinal) >= 0 ? 1000.0 : 1.0;

            public IReadOnlyList<ScoredTextSpan> ScoreSpans(string text, ReadOnlySpan<char> context = default)
            {
                var spans = new List<ScoredTextSpan>();
                int pos = 0;
                while (pos < text.Length)
                {
                    int nl = text.IndexOf('\n', pos);
                    int end = nl < 0 ? text.Length : nl;
                    int len = end - pos;
                    if (len > 0)
                    {
                        bool hit = text.AsSpan(pos, len).IndexOf(_keyword, StringComparison.Ordinal) >= 0;
                        double density = hit ? 100.0 : 0.5;
                        spans.Add(new ScoredTextSpan(pos, len, density * len, density));
                    }
                    pos = nl < 0 ? text.Length : nl + 1;
                }
                return spans;
            }
        }
    }
}
