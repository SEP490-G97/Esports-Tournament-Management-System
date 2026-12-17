using ETOMS_API.Services.Impl;
using static ETOMS_API.Services.Impl.GroupStandingCalculator;

namespace ETOMS_API.Tests.Services;

public class GroupStandingCalculatorTests
{
    [Fact]
    public void ParseOrder_NullOrEmpty_ReturnsDefault()
    {
        Assert.Equal(DefaultOrder.ToList(), ParseOrder(null));
        Assert.Equal(DefaultOrder.ToList(), ParseOrder(""));
        Assert.Equal(DefaultOrder.ToList(), ParseOrder("   "));
    }

    [Fact]
    public void ParseOrder_VietnameseNames_Preserves()
    {
        var stored = "Đối đầu trực tiếp,Hiệu số ván,Tổng ván thắng,Bốc thăm";
        var result = ParseOrder(stored);
        Assert.Equal(new[] { HeadToHead, GameDifference, GamesWon, DrawLots }, result);
    }

    [Fact]
    public void ParseOrder_LegacyEnglishCodes_TranslatesToVietnamese()
    {
        var stored = "HEAD_TO_HEAD,GAME_DIFFERENCE,TOTAL_GAMES_WON,RANDOM_DRAW";
        var result = ParseOrder(stored);
        Assert.Equal(new[] { HeadToHead, GameDifference, GamesWon, DrawLots }, result);
    }

    // Góp ý 25/11: trận bị hủy xử thua cả hai đội — mỗi đội một trận đã đấu và một trận thua, không ai có điểm.
    [Fact]
    public void Compute_DoubleLoss_CountsALossForBothTeams()
    {
        var rows = Compute(new[]
        {
            new GroupMatch(1, 2, null, null, null, "CANCELLED", "WALKOVER"),
            new GroupMatch(1, 3, 2, 0, 1, "VERIFIED", "AUTO_MATCHED"),
            new GroupMatch(2, 3, null, null, null, "CANCELLED", "VAR_RULING")   // hủy kết quả chờ BTC: chưa tính
        }, DefaultOrder);
        var t1 = rows.Single(r => r.TeamId == 1); var t2 = rows.Single(r => r.TeamId == 2); var t3 = rows.Single(r => r.TeamId == 3);
        Assert.Equal((2, 1, 1, 3), (t1.Played, t1.Won, t1.Lost, t1.Points));
        Assert.Equal((1, 0, 1, 0), (t2.Played, t2.Won, t2.Lost, t2.Points));
        Assert.Equal((1, 0, 1, 0), (t3.Played, t3.Won, t3.Lost, t3.Points));
        Assert.True(IsDoubleLoss(new GroupMatch(1, 2, null, null, null, "CANCELLED", "WALKOVER")));
        Assert.False(IsDoubleLoss(new GroupMatch(1, 2, null, null, null, "CANCELLED", "VAR_RULING")));
        Assert.False(IsDoubleLoss(new GroupMatch(1, 2, null, null, null, "CANCELLED")));
    }

    [Fact]
    public void ParseOrder_IncompleteOrder_FallsBackToDefault()
    {
        var stored = "Đối đầu trực tiếp,Bốc thăm";
        var result = ParseOrder(stored);
        Assert.Equal(DefaultOrder.ToList(), result);
    }

    [Fact]
    public void IsDecided_VerifiedWithWinner_ReturnsTrue()
    {
        var m = new GroupMatch(1, 2, 2, 1, 1, "VERIFIED");
        Assert.True(IsDecided(m));
    }

    [Fact]
    public void IsDecided_WalkoverWithWinner_ReturnsTrue()
    {
        var m = new GroupMatch(1, 2, null, null, 1, "WALKOVER");
        Assert.True(IsDecided(m));
    }

    [Fact]
    public void IsDecided_ReadyMatch_ReturnsFalse()
    {
        var m = new GroupMatch(1, 2, null, null, null, "READY");
        Assert.False(IsDecided(m));
    }

    [Fact]
    public void IsFinished_Cancelled_ReturnsTrue()
    {
        var m = new GroupMatch(1, 2, null, null, null, "CANCELLED");
        Assert.True(IsFinished(m));
    }

    [Fact]
    public void Compute_TwoTeams_OneMatch_WinnerIsFirst()
    {
        var matches = new[]
        {
            new GroupMatch(1, 2, 2, 0, 1, "VERIFIED")
        };

        var rows = Compute(matches, DefaultOrder.ToList());

        Assert.Equal(2, rows.Count);
        var first = rows.First(r => r.Position == 1);
        var second = rows.First(r => r.Position == 2);
        Assert.Equal(1, first.TeamId);
        Assert.Equal(2, second.TeamId);
        Assert.Equal(3, first.Points);
        Assert.Equal(0, second.Points);
    }

    [Fact]
    public void Compute_ThreeTeams_RoundRobin_CorrectPositions()
    {
        var matches = new[]
        {
            new GroupMatch(1, 2, 2, 1, 1, "VERIFIED"),
            new GroupMatch(1, 3, 2, 0, 1, "VERIFIED"),
            new GroupMatch(2, 3, 2, 1, 2, "VERIFIED")
        };

        var rows = Compute(matches, DefaultOrder.ToList());

        Assert.Equal(3, rows.Count);
        Assert.Equal(1, rows.First(r => r.TeamId == 1).Position);
        Assert.Equal(2, rows.First(r => r.TeamId == 2).Position);
        Assert.Equal(3, rows.First(r => r.TeamId == 3).Position);
    }

    [Fact]
    public void Compute_TiedOnPoints_HeadToHeadBreaksTie()
    {
        // 1 beats 2, 2 beats 3, 3 beats 1 — all 3 points
        var matches = new[]
        {
            new GroupMatch(1, 2, 2, 0, 1, "VERIFIED"),
            new GroupMatch(2, 3, 2, 0, 2, "VERIFIED"),
            new GroupMatch(3, 1, 2, 0, 3, "VERIFIED")
        };

        var rows = Compute(matches, DefaultOrder.ToList());

        Assert.Equal(3, rows.Count);
        Assert.True(rows.All(r => r.Points == 3));
    }

    [Fact]
    public void Compute_OrganizerDecision_BreaksTie()
    {
        // All 3 points, same head-to-head, same game diff
        var matches = new[]
        {
            new GroupMatch(1, 2, 2, 1, 1, "VERIFIED"),
            new GroupMatch(2, 3, 2, 1, 2, "VERIFIED"),
            new GroupMatch(3, 1, 2, 1, 3, "VERIFIED")
        };

        var decided = new[] { new[] { 3, 1, 2 } as IReadOnlyList<int> };
        var rows = Compute(matches, DefaultOrder.ToList(), decided);

        var team3 = rows.First(r => r.TeamId == 3);
        Assert.Equal(1, team3.Position);
        Assert.Equal(OrganizerDecision, team3.DecidedBy);
    }

    [Fact]
    public void Compute_ReadyMatches_NotCounted()
    {
        var matches = new[]
        {
            new GroupMatch(1, 2, null, null, null, "READY"),
            new GroupMatch(1, 3, null, null, null, "READY")
        };

        var rows = Compute(matches, DefaultOrder.ToList());

        Assert.True(rows.All(r => r.Played == 0 && r.Points == 0));
    }

    [Fact]
    public void Compute_GamesWonAndLost_TrackedCorrectly()
    {
        var matches = new[]
        {
            new GroupMatch(1, 2, 3, 1, 1, "VERIFIED")
        };

        var rows = Compute(matches, DefaultOrder.ToList());

        var team1 = rows.First(r => r.TeamId == 1);
        Assert.Equal(3, team1.GamesWon);
        Assert.Equal(1, team1.GamesLost);
        Assert.Equal(2, team1.Diff);

        var team2 = rows.First(r => r.TeamId == 2);
        Assert.Equal(1, team2.GamesWon);
        Assert.Equal(3, team2.GamesLost);
        Assert.Equal(-2, team2.Diff);
    }
}
