using ETOMS_API.Services.Impl;

namespace ETOMS_API.Tests.Services;

public class DoubleEliminationTests
{
    [Fact]
    public void IsDoubleElimination_CorrectFormat_ReturnsTrue()
    {
        Assert.True(DoubleElimination.IsDoubleElimination("DOUBLE_ELIMINATION"));
    }

    [Fact]
    public void IsDoubleElimination_OtherFormat_ReturnsFalse()
    {
        Assert.False(DoubleElimination.IsDoubleElimination("SINGLE_ELIMINATION"));
        Assert.False(DoubleElimination.IsDoubleElimination(null));
    }

    [Theory]
    [InlineData(8, 1, 2)]
    [InlineData(8, 2, 2)]
    [InlineData(8, 3, 1)]
    [InlineData(8, 4, 1)]
    public void LosersRoundCount_ReturnsExpected(int size, int round, int expected)
    {
        Assert.Equal(expected, DoubleElimination.LosersRoundCount(size, round));
    }

    [Theory]
    [InlineData(3, 1, 1)]
    [InlineData(3, 2, 2)]
    [InlineData(3, 3, 2)]
    [InlineData(3, 4, 3)]
    public void LosersBestOfRound_ReturnsExpected(int winnersRounds, int losersRound, int expected)
    {
        Assert.Equal(expected, DoubleElimination.LosersBestOfRound(winnersRounds, losersRound));
    }

    [Theory]
    [InlineData(3, 2, 1, 2)]
    [InlineData(3, 2, 2, 1)]
    [InlineData(3, 3, 1, 1)]
    public void DropPosition_ReturnsExpected(int winnersRounds, int round, int position, int expected)
    {
        Assert.Equal(expected, DoubleElimination.DropPosition(winnersRounds, round, position));
    }

    [Fact]
    public void LosersNodeExists_Round1_BothReal_ReturnsTrue()
    {
        var byeR1 = new[] { false, false, false, false };
        Assert.True(DoubleElimination.LosersNodeExists(1, 1, byeR1));
    }

    [Fact]
    public void LosersNodeExists_Round1_OneBye_ReturnsFalse()
    {
        var byeR1 = new[] { true, false, false, false };
        Assert.False(DoubleElimination.LosersNodeExists(1, 1, byeR1));
    }

    [Fact]
    public void LosersNodeExists_Round2_BothByes_ReturnsFalse()
    {
        var byeR1 = new[] { true, true, false, false };
        Assert.False(DoubleElimination.LosersNodeExists(2, 1, byeR1));
    }

    [Fact]
    public void LosersNodeExists_Round3AndAbove_AlwaysTrue()
    {
        var byeR1 = new[] { true, true, true, true };
        Assert.True(DoubleElimination.LosersNodeExists(3, 1, byeR1));
    }

    [Fact]
    public void StageLabel_ReturnsVietnameseLabels()
    {
        Assert.Equal("Nhánh thắng", DoubleElimination.StageLabel(1));
        Assert.Equal("Nhánh thua", DoubleElimination.StageLabel(2));
        Assert.Equal("Chung kết tổng", DoubleElimination.StageLabel(3));
    }

    [Fact]
    public void MinTeams_IsThree()
    {
        Assert.Equal(3, DoubleElimination.MinTeams);
    }

    // 7 đội (8 suất, trận 1 vòng 1 là miễn đấu) — đúng cây trong ảnh góp ý 08/12.
    private static DoubleElimination.Layout SevenTeams()
    {
        static ETOMS_API.Models.BracketNode N(int stage, int round, int pos, bool bye = false) =>
            new() { StageType = "KNOCKOUT", StageNo = stage, RoundNo = round, PositionInRound = pos, IsBye = bye };
        return new DoubleElimination.Layout(new[]
        {
            N(1, 1, 1, bye: true), N(1, 1, 2), N(1, 1, 3), N(1, 1, 4), N(1, 2, 1), N(1, 2, 2), N(1, 3, 1),
            N(2, 1, 2), N(2, 2, 1), N(2, 2, 2), N(2, 3, 1), N(2, 4, 1),
            N(3, 1, 1)
        });
    }

    [Fact]
    public void SourceLabel_SevenTeams_ShortPlaceholderNames()
    {
        var de = SevenTeams();
        // Nhánh thua vòng 2 trận 1: ô A nhận đội thua Tứ kết 2 (Tứ kết 1 là miễn đấu), ô B nhận đội thua Bán kết 2 (đảo chiều).
        var lb21 = de.Get(2, 2, 1)!;
        var a = de.Feeder(lb21, true)!.Value;
        var b = de.Feeder(lb21, false)!.Value;
        Assert.Equal("Thua Tứ kết · Trận 2", de.SourceLabel(a.From, a.Loser));
        Assert.Equal("Thua Bán kết · Trận 2", de.SourceLabel(b.From, b.Loser));
        // Chung kết nhánh thua nhận đội thua chung kết nhánh thắng.
        var lbFinal = de.Get(2, 4, 1)!;
        var drop = de.Feeder(lbFinal, false)!.Value;
        Assert.Equal("Thua Chung kết nhánh thắng", de.SourceLabel(drop.From, drop.Loser));
        // Chung kết tổng.
        var gfA = de.Feeder(de.GrandFinal!, true)!.Value;
        var gfB = de.Feeder(de.GrandFinal!, false)!.Value;
        Assert.Equal("Vô địch nhánh thắng", de.SourceLabel(gfA.From, gfA.Loser));
        Assert.Equal("Vô địch nhánh thua", de.SourceLabel(gfB.From, gfB.Loser));
    }
}
