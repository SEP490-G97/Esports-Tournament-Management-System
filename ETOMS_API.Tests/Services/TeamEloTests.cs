using ETOMS_API.Models;
using ETOMS_API.Services.Impl;

namespace ETOMS_API.Tests.Services;

// Unit test của TeamElo: Elo của đội tính từ các trận đã xác nhận (khởi điểm 1000, K = 32) và bậc hạng khi chia cặp.
public class TeamEloTests : IDisposable
{
    private readonly InMemoryDb _t = new();
    private int _id = 5000;

    public void Dispose() => _t.Dispose();

    private Tournament Tour(int gameId)
    {
        var t = new Tournament { TournamentId = _id++, GameId = gameId, Name = "Giải " + _id, Format = "SINGLE_ELIMINATION", Status = "ONGOING", CreatedAt = DateTime.UtcNow };
        _t.Db.Tournaments.Add(t); _t.Db.SaveChanges();
        return t;
    }

    private void Match(Tournament t, int a, int b, int? winner, string status = "VERIFIED", string source = "AUTO_MATCHED", int minute = 0)
    {
        _t.Db.Matches.Add(new Match
        {
            MatchId = _id++, TournamentId = t.TournamentId, BracketNodeId = _id++, TeamAid = a, TeamBid = b, WinnerTeamId = winner,
            BestOf = 3, CheckInMode = "SELF", Status = status, ResultSource = source, VerifiedAt = new DateTime(2026, 12, 1, 12, minute, 0)
        });
        _t.Db.SaveChanges();
    }

    [Fact]
    public async Task Compute_NoMatches_Empty()
        => Assert.Empty(await TeamElo.ComputeAsync(_t.Uow, gameId: 7));

    [Fact]
    public async Task Compute_OneWinBetweenNewTeams_Plus16Minus16()
    {
        var t = Tour(7);
        Match(t, a: 1, b: 2, winner: 1);
        var elo = await TeamElo.ComputeAsync(_t.Uow, 7);
        Assert.Equal((1016, 1), elo[1]);
        Assert.Equal((984, 1), elo[2]);
    }

    [Fact]
    public async Task Compute_SecondWinAgainstWeakerTeam_GainsLess()
    {
        var t = Tour(7);
        Match(t, 1, 2, winner: 1, minute: 0);
        Match(t, 1, 2, winner: 1, minute: 10);
        var elo = await TeamElo.ComputeAsync(_t.Uow, 7);
        Assert.Equal((1031, 2), elo[1]);   // 1016 + 32 x (1 - 0,546) = 1030,5
        Assert.Equal((969, 2), elo[2]);
    }

    [Fact]
    public async Task Compute_UpsetWin_GainsMore()
    {
        var t = Tour(7);
        Match(t, 1, 2, winner: 1, minute: 0);   // 1: 1016, 2: 984
        Match(t, 2, 1, winner: 2, minute: 10);  // đội yếu hơn thắng: +17,5
        var elo = await TeamElo.ComputeAsync(_t.Uow, 7);
        Assert.Equal(1001, elo[2].Elo);
        Assert.Equal(999, elo[1].Elo);
    }

    [Theory]
    [InlineData("VERIFIED", "WALKOVER")]      // xử thắng trắng không tính
    [InlineData("READY", "AUTO_MATCHED")]     // trận chưa có kết quả
    [InlineData("DISPUTED", "AUTO_MATCHED")]  // đang tranh chấp
    public async Task Compute_MatchNotCounted(string status, string source)
    {
        var t = Tour(7);
        Match(t, 1, 2, winner: 1, status: status, source: source);
        Assert.Empty(await TeamElo.ComputeAsync(_t.Uow, 7));
    }

    [Fact]
    public async Task Compute_OtherGame_NotCounted()
    {
        Match(Tour(8), 1, 2, winner: 1);
        Assert.Empty(await TeamElo.ComputeAsync(_t.Uow, 7));
    }

    [Theory]
    [InlineData(0, 8, 0)]   // Kim cương
    [InlineData(1, 8, 0)]
    [InlineData(2, 8, 1)]   // Bạch kim
    [InlineData(5, 8, 2)]   // Vàng
    [InlineData(7, 8, 3)]   // Bạc
    [InlineData(2, 3, 2)]
    [InlineData(0, 0, 0)]   // giải chưa có đội
    public void TierOf_SplitsIntoFourTiers(int index, int teamCount, int tier) => Assert.Equal(tier, TeamElo.TierOf(index, teamCount));

    [Fact]
    public void TierNames_AreVietnamese() => Assert.Equal(new[] { "Kim cương", "Bạch kim", "Vàng", "Bạc" }, TeamElo.TierNames);
}
