using System;
using System.Collections.Generic;
using System.Text;

namespace Glacier.Bundle.Budgeting
{
    /// <summary>
    /// Manages LLM token constraints, reservations, and budgeting policies.
    /// </summary>
    public class TokenBudget
    {
        private readonly object _budgetLock = new();
        private int _reservedTokens;

        public int TotalBudget { get; }

        public int ReservedTokens
        {
            get
            {
                lock (_budgetLock)
                {
                    return _reservedTokens;
                }
            }
        }

        public ITokenEstimator Estimator { get; }
        public ITokenSurprisalScorer SurprisalScorer { get; set; }
        public CompactionStrategy DefaultStrategy { get; set; }

        public int AvailableBudget
        {
            get
            {
                lock (_budgetLock)
                {
                    return (int)Math.Max(0L, (long)TotalBudget - _reservedTokens);
                }
            }
        }

        public TokenBudget(
            int totalBudget,
            ITokenEstimator? estimator = null,
            CompactionStrategy defaultStrategy = CompactionStrategy.StrictPrune,
            ITokenSurprisalScorer? surprisalScorer = null)
        {
            if (totalBudget <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(totalBudget), "Total token budget must be greater than zero.");
            }

            TotalBudget = totalBudget;
            Estimator = estimator ?? new HeuristicTokenEstimator();
            DefaultStrategy = defaultStrategy;
            SurprisalScorer = surprisalScorer ?? AdaptiveMarkovSurprisalScorer.Default;
        }

        public bool Reserve(int tokens)
        {
            if (tokens < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(tokens), "Reserved tokens cannot be negative.");
            }

            lock (_budgetLock)
            {
                if ((long)_reservedTokens + tokens > TotalBudget)
                {
                    return false;
                }

                _reservedTokens += tokens;
                return true;
            }
        }

        public void Release(int tokens)
        {
            if (tokens < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(tokens), "Released tokens cannot be negative.");
            }

            lock (_budgetLock)
            {
                _reservedTokens = Math.Max(0, _reservedTokens - tokens);
            }
        }

        public void ResetReservation()
        {
            lock (_budgetLock)
            {
                _reservedTokens = 0;
            }
        }

        public int EstimateTokens(string text) => Estimator.EstimateTokens(text);

        public string TruncateToTokens(string text, int maxTokens) => Estimator.TruncateToTokens(text, maxTokens);

        /// <summary>
        /// Performs Head-Tail truncation preserving the beginning and ending portions with a truncation marker in the center.
        /// </summary>
        public string TruncateHeadTail(string text, int maxTokens, double headRatio = 0.6)
        {
            if (string.IsNullOrEmpty(text) || maxTokens <= 0)
            {
                return string.Empty;
            }

            int currentTokens = Estimator.EstimateTokens(text);
            if (currentTokens <= maxTokens)
            {
                return text;
            }

            headRatio = Math.Clamp(headRatio, 0.1, 0.9);
            const string marker = "\n... [TRUNCATED] ...\n";
            int markerTokens = Estimator.EstimateTokens(marker);
            int availableContentTokens = maxTokens - markerTokens;

            if (availableContentTokens < 2)
            {
                return Estimator.TruncateToTokens(text, maxTokens);
            }

            int headTokens = Math.Clamp((int)(availableContentTokens * headRatio), 1, availableContentTokens - 1);
            int tailTokens = Math.Max(1, availableContentTokens - headTokens);

            string head = Estimator.TruncateToTokens(text, headTokens);
            int safeHeadLen = HeuristicTokenEstimator.SnapEndToGraphemeBoundary(text, Math.Min(head.Length, text.Length));
            if (safeHeadLen == head.Length)
            {
                safeHeadLen = HeuristicTokenEstimator.SnapEndToWordBoundary(text, safeHeadLen);
            }
            if (safeHeadLen != head.Length)
            {
                head = text.Substring(0, safeHeadLen);
            }

            // Keep floating-point charsPerToken so tail capacity is not lost to integer truncation
            double charsPerToken = Math.Max(1.0, text.Length / (double)currentTokens);
            int tailCharEstimate = Math.Max(1, (int)Math.Floor(tailTokens * charsPerToken));
            int tailStartIndex = Math.Max(head.Length, text.Length - tailCharEstimate);
            tailStartIndex = HeuristicTokenEstimator.SnapStartToGraphemeBoundary(text, tailStartIndex);

            // Snap tailStartIndex forward to a word boundary within a bounded window if it landed mid-word
            if (tailStartIndex > head.Length &&
                tailStartIndex < text.Length &&
                !char.IsWhiteSpace(text[tailStartIndex - 1]) &&
                !char.IsWhiteSpace(text[tailStartIndex]))
            {
                int remainingTailChars = text.Length - tailStartIndex;
                int maxAdvance = Math.Min(text.Length, tailStartIndex + Math.Max(1, (int)(remainingTailChars * 0.3)));
                for (int i = tailStartIndex; i < maxAdvance; i++)
                {
                    if (char.IsWhiteSpace(text[i]))
                    {
                        int nextWord = i + 1;
                        while (nextWord < text.Length && char.IsWhiteSpace(text[nextWord]))
                        {
                            nextWord++;
                        }
                        if (nextWord < text.Length)
                        {
                            tailStartIndex = HeuristicTokenEstimator.SnapStartToGraphemeBoundary(text, nextWord);
                        }
                        break;
                    }
                }
            }

            string tail = tailStartIndex < text.Length ? text.Substring(tailStartIndex) : string.Empty;

            int omittedChars = Math.Max(0, tailStartIndex - head.Length);
            string detailedMarker = $"\n... [TRUNCATED {omittedChars} CHARACTERS] ...\n";

            string result = head + detailedMarker + tail;
            if (Estimator.EstimateTokens(result) <= maxTokens)
            {
                return result;
            }

            result = head + marker + tail;
            if (Estimator.EstimateTokens(result) <= maxTokens)
            {
                return result;
            }

            return Estimator.TruncateToTokens(text, maxTokens);
        }

        /// <summary>
        /// Performs information-theoretic entropy pruning using <see cref="SurprisalScorer"/>,
        /// dropping the lowest-surprisal (most predictable/redundant) lines or clauses first
        /// while retaining high-information spans in their original reading order.
        /// </summary>
        public string PruneByEntropy(string text, int maxTokens, ReadOnlySpan<char> context = default)
        {
            if (string.IsNullOrEmpty(text) || maxTokens <= 0)
            {
                return string.Empty;
            }

            if (Estimator.EstimateTokens(text) <= maxTokens)
            {
                return text;
            }

            ITokenSurprisalScorer scorer = SurprisalScorer ?? AdaptiveMarkovSurprisalScorer.Default;
            IReadOnlyList<ScoredTextSpan> rawSpans = scorer.ScoreSpans(text, context);
            if (rawSpans == null || rawSpans.Count <= 1)
            {
                return Estimator.TruncateToTokens(text, maxTokens);
            }

            var candidates = new List<(ScoredTextSpan Span, string Slice, int Tokens, double Density, double TotalBits)>(rawSpans.Count);
            for (int i = 0; i < rawSpans.Count; i++)
            {
                ScoredTextSpan s = rawSpans[i];
                if (s.StartIndex < 0 || s.Length <= 0 || s.StartIndex + s.Length > text.Length)
                {
                    continue;
                }

                string slice = text.Substring(s.StartIndex, s.Length);
                int tok = Estimator.EstimateTokens(slice);
                if (tok <= 0)
                {
                    continue;
                }

                double density = double.IsFinite(s.MeanSurprisalBitsPerChar) ? s.MeanSurprisalBitsPerChar : 0.0;
                double totalBits = double.IsFinite(s.SurprisalBits) ? s.SurprisalBits : 0.0;
                candidates.Add((s, slice, tok, density, totalBits));
            }

            if (candidates.Count <= 1)
            {
                return Estimator.TruncateToTokens(text, maxTokens);
            }

            // Rank spans by information density (bits/char) descending, tie-breaking by total bits then reading order.
            int[] rankOrder = new int[candidates.Count];
            for (int i = 0; i < rankOrder.Length; i++)
            {
                rankOrder[i] = i;
            }

            Array.Sort(rankOrder, (a, b) =>
            {
                int cmp = candidates[b].Density.CompareTo(candidates[a].Density);
                if (cmp != 0) return cmp;
                cmp = candidates[b].TotalBits.CompareTo(candidates[a].TotalBits);
                if (cmp != 0) return cmp;
                return candidates[a].Span.StartIndex.CompareTo(candidates[b].Span.StartIndex);
            });

            int sepTokens = Math.Max(0, Estimator.EstimateTokens("\n"));
            var keptRankPositions = new List<int>(candidates.Count);
            int usedTokens = 0;

            for (int r = 0; r < rankOrder.Length; r++)
            {
                int idx = rankOrder[r];
                int candTokens = candidates[idx].Tokens;
                int addTokens = candTokens + (keptRankPositions.Count > 0 ? sepTokens : 0);

                if (usedTokens + addTokens <= maxTokens)
                {
                    keptRankPositions.Add(r);
                    usedTokens += addTokens;
                }
            }

            if (keptRankPositions.Count == 0)
            {
                // Even the single highest-surprisal span exceeds maxTokens: truncate that highest-information span.
                string bestSlice = candidates[rankOrder[0]].Slice;
                return Estimator.TruncateToTokens(bestSlice, maxTokens);
            }

            // Assemble kept spans in original reading order; if estimator non-additivity pushes slightly over maxTokens,
            // drop the lowest-surprisal kept span(s) until strictly within budget.
            while (keptRankPositions.Count > 0)
            {
                string assembled = AssembleSpansInReadingOrder(text, candidates, rankOrder, keptRankPositions);
                if (Estimator.EstimateTokens(assembled) <= maxTokens)
                {
                    return assembled;
                }

                // keptRankPositions is ordered in ascending rank (highest surprisal first), so the last element is lowest surprisal.
                keptRankPositions.RemoveAt(keptRankPositions.Count - 1);
            }

            return Estimator.TruncateToTokens(candidates[rankOrder[0]].Slice, maxTokens);
        }

        private static string AssembleSpansInReadingOrder(
            string originalText,
            List<(ScoredTextSpan Span, string Slice, int Tokens, double Density, double TotalBits)> candidates,
            int[] rankOrder,
            List<int> keptRankPositions)
        {
            int[] origIndices = new int[keptRankPositions.Count];
            for (int i = 0; i < keptRankPositions.Count; i++)
            {
                origIndices[i] = rankOrder[keptRankPositions[i]];
            }

            Array.Sort(origIndices, (a, b) => candidates[a].Span.StartIndex.CompareTo(candidates[b].Span.StartIndex));

            var sb = new StringBuilder();
            for (int i = 0; i < origIndices.Length; i++)
            {
                var cur = candidates[origIndices[i]];
                if (i > 0)
                {
                    var prev = candidates[origIndices[i - 1]];
                    int prevEnd = prev.Span.StartIndex + prev.Span.Length;
                    bool hadNewlineBetween = false;
                    if (prevEnd < cur.Span.StartIndex)
                    {
                        hadNewlineBetween = originalText.AsSpan(prevEnd, cur.Span.StartIndex - prevEnd).IndexOf('\n') >= 0;
                    }
                    sb.Append(hadNewlineBetween ? '\n' : ' ');
                }
                sb.Append(cur.Slice);
            }

            return sb.ToString();
        }
    }
}
