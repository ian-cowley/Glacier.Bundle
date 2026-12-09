using System;
using System.Buffers;
using System.Collections.Generic;
using System.Text;

namespace Glacier.Bundle.Budgeting
{
    /// <summary>
    /// Fast, zero-dependency, Native AOT-compatible online adaptive PPM-C (Prediction by Partial Matching)
    /// byte-level Markov surprisal scorer. Measures information density in bits (<c>-log2 P(b_t | b_&lt;t)</c>)
    /// without external models or allocations on hot scoring paths.
    /// </summary>
    public sealed class AdaptiveMarkovSurprisalScorer : ITokenSurprisalScorer
    {
        /// <summary>
        /// Default maximum Markov context order (4 bytes).
        /// </summary>
        public const int DefaultMaxOrder = 4;

        /// <summary>
        /// Default upper bound on distinct context nodes retained per scoring pass.
        /// </summary>
        public const int DefaultMaxContexts = 65_536;

        /// <summary>
        /// Default threshold above which a single long line is subdivided into sentence/clause spans.
        /// </summary>
        public const int DefaultMaxLineLengthBeforeClauseSplit = 160;

        /// <summary>
        /// Shared default stateless-per-call instance suitable for concurrent use.
        /// </summary>
        public static AdaptiveMarkovSurprisalScorer Default { get; } = new();

        public int MaxOrder { get; }
        public int MaxContexts { get; }
        public int MaxLineLengthBeforeClauseSplit { get; }

        public AdaptiveMarkovSurprisalScorer(
            int maxOrder = DefaultMaxOrder,
            int maxContexts = DefaultMaxContexts,
            int maxLineLengthBeforeClauseSplit = DefaultMaxLineLengthBeforeClauseSplit)
        {
            if (maxOrder < 1 || maxOrder > 6)
            {
                throw new ArgumentOutOfRangeException(nameof(maxOrder), "MaxOrder must be between 1 and 6.");
            }
            if (maxContexts < 64)
            {
                throw new ArgumentOutOfRangeException(nameof(maxContexts), "MaxContexts must be at least 64.");
            }
            if (maxLineLengthBeforeClauseSplit < 32)
            {
                throw new ArgumentOutOfRangeException(nameof(maxLineLengthBeforeClauseSplit), "MaxLineLengthBeforeClauseSplit must be at least 32.");
            }

            MaxOrder = maxOrder;
            MaxContexts = maxContexts;
            MaxLineLengthBeforeClauseSplit = maxLineLengthBeforeClauseSplit;
        }

        /// <inheritdoc />
        public double ScoreSurprisalBits(ReadOnlySpan<char> text, ReadOnlySpan<char> context = default)
        {
            if (text.IsEmpty)
            {
                return 0.0;
            }

            var model = new PpmContextModel(MaxOrder, MaxContexts);
            if (!context.IsEmpty)
            {
                FeedChars(model, context);
            }

            return ScoreAndUpdateChars(model, text);
        }

        /// <inheritdoc />
        public IReadOnlyList<ScoredTextSpan> ScoreSpans(string text, ReadOnlySpan<char> context = default)
        {
            if (string.IsNullOrEmpty(text))
            {
                return Array.Empty<ScoredTextSpan>();
            }

            List<(int Start, int Length)> segments = SegmentText(text, MaxLineLengthBeforeClauseSplit);
            int count = segments.Count;
            if (count == 0)
            {
                return Array.Empty<ScoredTextSpan>();
            }

            double[] forwardBits = new double[count];
            double[] backwardBits = new double[count];

            // Pass 1: Causal forward PPM-C pass (context -> span 0 -> span 1 -> ... -> span N-1)
            var forwardModel = new PpmContextModel(MaxOrder, MaxContexts);
            if (!context.IsEmpty)
            {
                FeedChars(forwardModel, context);
            }

            for (int i = 0; i < count; i++)
            {
                var (start, len) = segments[i];
                ReadOnlySpan<char> slice = text.AsSpan(start, len);
                if (IsWhitespaceOnly(slice))
                {
                    forwardBits[i] = 0.0;
                    continue;
                }

                forwardBits[i] = ScoreAndUpdateChars(forwardModel, slice);
                forwardModel.FeedByte((byte)'\n');
            }

            // Pass 2: Reverse PPM-C pass (context -> span N-1 -> ... -> span 0)
            // Eliminates cold-start bias on the very first copy of repeated boilerplate while
            // keeping unique high-information spans high in BOTH directions.
            if (count > 1)
            {
                var backwardModel = new PpmContextModel(MaxOrder, MaxContexts);
                if (!context.IsEmpty)
                {
                    FeedChars(backwardModel, context);
                }

                for (int i = count - 1; i >= 0; i--)
                {
                    var (start, len) = segments[i];
                    ReadOnlySpan<char> slice = text.AsSpan(start, len);
                    if (IsWhitespaceOnly(slice))
                    {
                        backwardBits[i] = 0.0;
                        continue;
                    }

                    backwardBits[i] = ScoreAndUpdateChars(backwardModel, slice);
                    backwardModel.FeedByte((byte)'\n');
                }
            }
            else
            {
                backwardBits[0] = forwardBits[0];
            }

            var results = new ScoredTextSpan[count];
            for (int i = 0; i < count; i++)
            {
                var (start, len) = segments[i];
                if (len <= 0 || forwardBits[i] <= 0.0)
                {
                    results[i] = new ScoredTextSpan(start, len, 0.0, 0.0);
                    continue;
                }

                // Bidirectional surprisal:
                // - Unique spans have high forward AND high backward surprisal -> full score.
                // - Repeated boilerplate copy #1 has high forward, low backward -> penalized vs unique spans,
                //   yet still outranks copies #2..K (low forward AND low backward).
                double minDir = Math.Min(forwardBits[i], backwardBits[i]);
                double blendedBits = (0.70 * minDir) + (0.25 * forwardBits[i]) + (0.05 * backwardBits[i]);
                double meanBitsPerChar = blendedBits / len;

                results[i] = new ScoredTextSpan(start, len, blendedBits, meanBitsPerChar);
            }

            return results;
        }

        private static bool IsWhitespaceOnly(ReadOnlySpan<char> span)
        {
            for (int i = 0; i < span.Length; i++)
            {
                if (!char.IsWhiteSpace(span[i]))
                {
                    return false;
                }
            }
            return true;
        }

        private static void FeedChars(PpmContextModel model, ReadOnlySpan<char> chars)
        {
            int maxBytes = Encoding.UTF8.GetMaxByteCount(chars.Length);
            byte[]? rented = maxBytes > 1024 ? ArrayPool<byte>.Shared.Rent(maxBytes) : null;
            Span<byte> buf = rented != null ? rented.AsSpan(0, maxBytes) : stackalloc byte[maxBytes];
            try
            {
                int written = Encoding.UTF8.GetBytes(chars, buf);
                model.Feed(buf.Slice(0, written));
            }
            finally
            {
                if (rented != null)
                {
                    ArrayPool<byte>.Shared.Return(rented);
                }
            }
        }

        private static double ScoreAndUpdateChars(PpmContextModel model, ReadOnlySpan<char> chars)
        {
            int maxBytes = Encoding.UTF8.GetMaxByteCount(chars.Length);
            byte[]? rented = maxBytes > 1024 ? ArrayPool<byte>.Shared.Rent(maxBytes) : null;
            Span<byte> buf = rented != null ? rented.AsSpan(0, maxBytes) : stackalloc byte[maxBytes];
            try
            {
                int written = Encoding.UTF8.GetBytes(chars, buf);
                return model.ScoreAndUpdate(buf.Slice(0, written));
            }
            finally
            {
                if (rented != null)
                {
                    ArrayPool<byte>.Shared.Return(rented);
                }
            }
        }

        internal static List<(int Start, int Length)> SegmentText(string text, int maxLineLengthBeforeClauseSplit)
        {
            var segments = new List<(int Start, int Length)>();
            int pos = 0;
            int n = text.Length;

            while (pos < n)
            {
                int lineStart = pos;
                int nl = text.IndexOf('\n', pos);
                int lineEnd;
                if (nl < 0)
                {
                    lineEnd = n;
                    pos = n;
                }
                else
                {
                    lineEnd = nl;
                    if (lineEnd > lineStart && text[lineEnd - 1] == '\r')
                    {
                        lineEnd--;
                    }
                    pos = nl + 1;
                }

                int lineLen = lineEnd - lineStart;
                if (lineLen <= 0)
                {
                    continue;
                }

                if (lineLen <= maxLineLengthBeforeClauseSplit)
                {
                    segments.Add((lineStart, lineLen));
                }
                else
                {
                    SplitLongLineIntoClauses(text, lineStart, lineLen, segments);
                }
            }

            return segments;
        }

        private static void SplitLongLineIntoClauses(
            string text,
            int lineStart,
            int lineLen,
            List<(int Start, int Length)> output)
        {
            int lineEnd = lineStart + lineLen;
            int segStart = lineStart;

            for (int i = lineStart; i < lineEnd; i++)
            {
                char c = text[i];
                bool isBoundary = (c == '.' || c == '!' || c == '?' || c == ';') &&
                                  (i + 1 < lineEnd && char.IsWhiteSpace(text[i + 1]));

                if (isBoundary && (i - segStart + 1) >= 24)
                {
                    int segEnd = i + 1;
                    output.Add((segStart, segEnd - segStart));

                    int next = segEnd;
                    while (next < lineEnd && char.IsWhiteSpace(text[next]))
                    {
                        next++;
                    }
                    segStart = next;
                    i = next - 1;
                }
            }

            if (segStart < lineEnd)
            {
                output.Add((segStart, lineEnd - segStart));
            }
        }

        /// <summary>
        /// Compact, Native AOT-safe PPM-C adaptive Markov byte model supporting orders 0..6.
        /// </summary>
        internal sealed class PpmContextModel
        {
            private readonly int _maxOrder;
            private readonly int _maxContexts;
            private readonly Dictionary<ulong, ContextNode> _contexts;
            private readonly byte[] _history;
            private int _historyCount;

            public PpmContextModel(int maxOrder = DefaultMaxOrder, int maxContexts = DefaultMaxContexts)
            {
                _maxOrder = maxOrder;
                _maxContexts = maxContexts;
                _contexts = new Dictionary<ulong, ContextNode>(Math.Min(maxContexts, 1024));
                _history = new byte[maxOrder];
                _historyCount = 0;
            }

            public void Feed(ReadOnlySpan<byte> bytes)
            {
                for (int i = 0; i < bytes.Length; i++)
                {
                    FeedByte(bytes[i]);
                }
            }

            public void FeedByte(byte sym)
            {
                int maxOrd = Math.Min(_maxOrder, _historyCount);
                for (int order = 0; order <= maxOrd; order++)
                {
                    ulong key = MakeContextKey(order);
                    if (_contexts.TryGetValue(key, out ContextNode? node))
                    {
                        node.Increment(sym);
                    }
                    else if (_contexts.Count < _maxContexts)
                    {
                        var created = new ContextNode();
                        created.Increment(sym);
                        _contexts[key] = created;
                    }
                }

                PushHistory(sym);
            }

            public double ScoreAndUpdate(ReadOnlySpan<byte> bytes)
            {
                double totalBits = 0.0;
                for (int i = 0; i < bytes.Length; i++)
                {
                    byte sym = bytes[i];
                    totalBits += ScoreByte(sym);
                    FeedByte(sym);
                }
                return totalBits;
            }

            private double ScoreByte(byte sym)
            {
                double escapeProb = 1.0;
                int maxOrd = Math.Min(_maxOrder, _historyCount);

                for (int order = maxOrd; order >= 0; order--)
                {
                    ulong key = MakeContextKey(order);
                    if (_contexts.TryGetValue(key, out ContextNode? node) && node.TotalCount > 0)
                    {
                        int count = node.GetCount(sym);
                        int denom = node.TotalCount + node.DistinctCount;
                        if (count > 0)
                        {
                            double p = escapeProb * ((double)count / denom);
                            return -Math.Log2(Math.Max(p, 1e-12));
                        }

                        escapeProb *= (double)node.DistinctCount / denom;
                    }
                }

                double fallbackP = escapeProb / 256.0;
                return -Math.Log2(Math.Max(fallbackP, 1e-12));
            }

            private ulong MakeContextKey(int order)
            {
                if (order == 0)
                {
                    return 0UL;
                }

                if (order <= 4)
                {
                    ulong packed = (ulong)order << 56;
                    for (int i = 0; i < order; i++)
                    {
                        packed |= (ulong)_history[_historyCount - order + i] << (i * 8);
                    }
                    return packed;
                }

                // Orders 5..6: 56-bit FNV-1a hash tagged with order in top byte
                ulong hash = 14695981039346656037UL;
                for (int i = 0; i < order; i++)
                {
                    hash ^= _history[_historyCount - order + i];
                    hash *= 1099511628211UL;
                }
                return ((ulong)order << 56) | (hash & 0x00FFFFFFFFFFFFFFUL);
            }

            private void PushHistory(byte sym)
            {
                if (_historyCount < _maxOrder)
                {
                    _history[_historyCount++] = sym;
                }
                else
                {
                    for (int i = 1; i < _maxOrder; i++)
                    {
                        _history[i - 1] = _history[i];
                    }
                    _history[_maxOrder - 1] = sym;
                }
            }

            private sealed class ContextNode
            {
                private byte[] _symbols = new byte[4];
                private int[] _counts = new int[4];
                public int DistinctCount;
                public int TotalCount;

                public int GetCount(byte sym)
                {
                    for (int i = 0; i < DistinctCount; i++)
                    {
                        if (_symbols[i] == sym)
                        {
                            return _counts[i];
                        }
                    }
                    return 0;
                }

                public void Increment(byte sym)
                {
                    TotalCount++;
                    for (int i = 0; i < DistinctCount; i++)
                    {
                        if (_symbols[i] == sym)
                        {
                            _counts[i]++;
                            return;
                        }
                    }

                    if (DistinctCount == _symbols.Length)
                    {
                        int newCap = Math.Min(256, _symbols.Length * 2);
                        Array.Resize(ref _symbols, newCap);
                        Array.Resize(ref _counts, newCap);
                    }

                    _symbols[DistinctCount] = sym;
                    _counts[DistinctCount] = 1;
                    DistinctCount++;
                }
            }
        }
    }
}
