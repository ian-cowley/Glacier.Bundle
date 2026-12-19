namespace Glacier.Bundle.Tests;

using System;
using Glacier.Bundle.Budgeting;
using Xunit;

public sealed class Wave2TokenEstimatorOverflowTests
{
    [Theory]
    [InlineData(1e-10)]
    [InlineData(0.0)]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Ctor_RejectsTinyOrInvalidCharsPerToken(double cpt)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new HeuristicTokenEstimator(cpt));
    }

    [Fact]
    public void EstimateTokens_SmallCharsPerToken_SaturatesInsteadOfWrappingToOne()
    {
        var est = new HeuristicTokenEstimator(1e-3);
        string text = new string('a', 5_000_000);
        // 5e6 / 1e-3 = 5e9 > int.MaxValue
        Assert.Equal(int.MaxValue, est.EstimateTokens(text));
    }

    [Fact]
    public void EstimateTokens_DefaultRatio_Unchanged()
    {
        var est = new HeuristicTokenEstimator();
        Assert.Equal(3, est.EstimateTokens("abcdefghi"));
        Assert.Equal(0, est.EstimateTokens(""));
    }
}
