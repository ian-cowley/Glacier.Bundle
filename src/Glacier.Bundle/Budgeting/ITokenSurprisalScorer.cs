using System;
using System.Collections.Generic;

namespace Glacier.Bundle.Budgeting
{
    /// <summary>
    /// Represents a scored contiguous text segment (line, sentence, or clause) with its
    /// information-theoretic surprisal in bits (<c>-log2 P(span | context)</c>).
    /// </summary>
    public readonly record struct ScoredTextSpan(
        int StartIndex,
        int Length,
        double SurprisalBits,
        double MeanSurprisalBitsPerChar);

    /// <summary>
    /// Computes information-theoretic surprisal (<c>-log2 P(x_t | x_&lt;t)</c>) in bits for text
    /// or segmented text spans. Enables plugging in either a neural language-model scorer
    /// (e.g. from <c>Glacier.Inference</c>) or a fast zero-dependency offline statistical predictor.
    /// </summary>
    public interface ITokenSurprisalScorer
    {
        /// <summary>
        /// Computes total conditional surprisal in bits of <paramref name="text"/> given optional
        /// preceding <paramref name="context"/>.
        /// </summary>
        double ScoreSurprisalBits(ReadOnlySpan<char> text, ReadOnlySpan<char> context = default);

        /// <summary>
        /// Segments <paramref name="text"/> into non-overlapping spans (lines or clauses) in original
        /// reading order and computes each span's surprisal in bits and normalized bits per character.
        /// </summary>
        IReadOnlyList<ScoredTextSpan> ScoreSpans(string text, ReadOnlySpan<char> context = default);
    }
}
