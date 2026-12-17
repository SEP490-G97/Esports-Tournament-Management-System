using ETOMS_API.Services.Impl;

namespace ETOMS_API.Tests.Services;

public class BracketLabelsTests
{
    [Theory]
    [InlineData(4, 4, "Chung kết")]
    [InlineData(4, 3, "Bán kết")]
    [InlineData(4, 2, "Tứ kết")]
    [InlineData(4, 1, "Vòng 1")]
    [InlineData(5, 5, "Chung kết")]
    [InlineData(5, 4, "Bán kết")]
    [InlineData(5, 3, "Tứ kết")]
    [InlineData(5, 2, "Vòng 2")]
    [InlineData(5, 1, "Vòng 1")]
    public void KnockoutRound_ReturnsCorrectLabel(int finalRound, int roundNo, string expected)
    {
        Assert.Equal(expected, BracketLabels.KnockoutRound(finalRound, roundNo));
    }

    [Fact]
    public void KnockoutRound_NullRoundNo_TreatsAsZero()
    {
        var result = BracketLabels.KnockoutRound(3, null);
        Assert.Equal("Vòng ", result);
    }
}
