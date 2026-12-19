using ETOMS_API.Models;
using ETOMS_API.Services.Impl;

namespace ETOMS_API.Tests.Services;

// Góp ý 19/12: 3 đội bằng nhau sau mọi tiêu chí tranh 2 suất, Ban tổ chức chọn 2 đội khi chuyển vòng.
// Sau khi đã vào nhánh loại trực tiếp, bảng xếp hạng phải để đội đi tiếp đứng trên đội bị loại (trước đây xếp theo mã đội).
public class GroupStandingTieOrderTests : IDisposable
{
    private readonly InMemoryDb _t = new(sqlite: true);

    public void Dispose() => _t.Dispose();

    [Fact]
    public async Task Advanced_TiedTeamsOrderedAdvancedFirst()
    {
        var game = _t.Game();
        var organizer = _t.Player("Ban tổ chức", "ORGANIZER");
        Team NewTeam(string n) => _t.Team(game, _t.Player("Đội trưởng " + n));
        Team a = NewTeam("A"), b = NewTeam("B"), c = NewTeam("C"), d = NewTeam("D");
        var tour = _t.Tournament(game.GameId, organizer.AccountId, status: "ONGOING", format: "HYBRID");
        tour.AdvancePerGroup = 2; _t.Db.SaveChanges();

        var id = 9000;
        BracketNode Node(string stage, int stageNo) { var n = new BracketNode
        {
            BracketNodeId = id++, TournamentId = tour.TournamentId, StageNo = stageNo, StageType = stage, NodeType = "MATCH_SLOT",
            GroupLabel = stage == "GROUP" ? "A" : null, RoundNo = 1, PositionInRound = id, IsBye = false, SeedingMethod = "MANUAL", Status = "LOCKED"
        }; _t.Db.BracketNodes.Add(n); _t.Db.SaveChanges(); return n; }
        void Played(Team x, Team y, Team winner)
        {
            var m = _t.Match(tour, Node("GROUP", 1), x, y, status: "VERIFIED", bestOf: 1);
            m.WinnerTeamId = winner.TeamId; m.ScoreA = winner == x ? 1 : 0; m.ScoreB = winner == y ? 1 : 0; _t.Db.SaveChanges();
        }
        // A, B, C cùng 6 điểm, đối đầu vòng tròn, cùng hiệu số và tổng ván → bằng nhau sau mọi tiêu chí.
        Played(a, d, a); Played(b, d, b); Played(c, d, c); Played(a, b, a); Played(b, c, b); Played(c, a, c);
        // BTC chọn B và C đi tiếp: hai đội có mặt ở vòng 1 loại trực tiếp.
        _t.Match(tour, Node("KNOCKOUT", 2), b, c, status: "PENDING");

        _t.Forget();
        var rows = (await new GroupStandingService(_t.Uow).GetStandingsAsync(tour.TournamentId, null))!.Groups.Single().Rows;

        Assert.Equal(new[] { b.TeamId, c.TeamId }, rows.Take(2).Select(r => r.TeamId).OrderBy(x => x).ToArray());
        Assert.Equal((a.TeamId, 3, "OUT", GroupStandingCalculator.OrganizerDecision), (rows[2].TeamId, rows[2].Position, rows[2].Mark, rows[2].DecidedBy));
        Assert.All(rows.Take(2), r => Assert.Equal((1, "QUALIFIED"), (r.Position, r.Mark)));
        Assert.Equal((d.TeamId, 4), (rows[3].TeamId, rows[3].Position));
    }
}
