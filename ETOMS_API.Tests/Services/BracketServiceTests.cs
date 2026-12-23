using ETOMS_API.DTOs.Bracket;
using ETOMS_API.Models;
using ETOMS_API.Services.Impl;
using Microsoft.EntityFrameworkCore;

namespace ETOMS_API.Tests.Services;

// Unit test của BracketService (luồng chính 4: sinh nhánh đấu, khóa / mở khóa nhánh, đổi chỗ đội).
// SQLite trong bộ nhớ vì sinh nhánh chạy trong giao dịch. Giải mẫu: loại trực tiếp, 8 suất, đã đóng đăng ký.
// Đội được duyệt theo thứ tự đội 1, 2, 3... nên hạt giống theo thứ tự duyệt (BY_RANKING) là đội 1 = hạt giống 1.
public class BracketServiceTests : IDisposable
{
    private readonly InMemoryDb _t = new(sqlite: true);
    private readonly BracketService _svc;
    private readonly Game _game;
    private readonly Account _organizer;
    private readonly Tournament _tour;
    private readonly List<Team> _teams = new();

    public BracketServiceTests()
    {
        _svc = new BracketService(_t.Uow);
        _game = _t.Game();
        _organizer = _t.Player("Ban tổ chức", "ORGANIZER");
        _tour = _t.Tournament(_game.GameId, _organizer.AccountId, status: "PUBLISHED");
        _tour.RegCloseAt = DateTime.UtcNow.AddHours(-1); _tour.StartAt = DateTime.UtcNow.AddDays(2);
        _t.Db.SaveChanges();
    }

    public void Dispose() => _t.Dispose();

    // n đội được duyệt vào giải, duyệt cách nhau 1 phút theo thứ tự.
    private void Approve(int n)
    {
        var start = DateTime.UtcNow.AddDays(-3);
        for (int i = 0; i < n; i++)
        {
            var team = _t.Team(_game, _t.Player("Đội trưởng " + (_teams.Count + 1)));
            _t.Db.Registrations.Add(new Registration
            {
                TournamentId = _tour.TournamentId, TeamId = team.TeamId, SubmittedByAccountId = team.CaptainAccountId,
                Status = "APPROVED", PaymentStatus = "UNPAID", FinalPlacement = "NONE", ReviewedAt = start.AddMinutes(_teams.Count)
            });
            _teams.Add(team);
        }
        _t.Db.SaveChanges();
    }

    private int Seed(int rank) => _teams[rank - 1].TeamId;

    private void SetTour(Action<Tournament> change) { change(_tour); _t.Db.SaveChanges(); }

    private Task<ETOMS_API.Utils.Result> Generate(string method = "BY_RANKING", List<int>? manual = null, int? organizerId = null, int? tournamentId = null)
        => _svc.GenerateBracketAsync(tournamentId ?? _tour.TournamentId, new GenerateBracketRequest { SeedingMethod = method, ManualOrder = manual }, organizerId ?? _organizer.AccountId);

    private List<BracketNode> Nodes() { _t.Forget(); return _t.Db.BracketNodes.Where(n => n.TournamentId == _tour.TournamentId).ToList(); }
    private List<Match> Matches() { _t.Forget(); return _t.Db.Matches.Where(m => m.TournamentId == _tour.TournamentId).ToList(); }

    private async Task AssertRejected(Func<Task<ETOMS_API.Utils.Result>> call, string message)
    {
        var before = _t.Snapshot();
        var r = await call();
        Assert.False(r.IsSuccess);
        Assert.Equal(message, r.Message);
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
    }

    // ===== GenerateBracketAsync =====

    [Fact]
    public async Task Generate_FourTeamsSingleElimination_TwoSemisAndFinal()
    {
        Approve(4);
        SetTour(t => t.MaxTeams = 4);

        var r = await Generate();

        Assert.True(r.IsSuccess);
        Assert.Equal("Đã sinh nhánh đấu thành công.", r.Message);
        var nodes = Nodes(); var matches = Matches();
        Assert.Equal(3, nodes.Count);
        Assert.DoesNotContain(nodes, n => n.IsBye);
        var r1 = matches.Where(m => nodes.Single(n => n.BracketNodeId == m.BracketNodeId).RoundNo == 1)
            .OrderBy(m => nodes.Single(n => n.BracketNodeId == m.BracketNodeId).PositionInRound).ToList();
        Assert.Equal((Seed(1), Seed(4)), (r1[0].TeamAid!.Value, r1[0].TeamBid!.Value));   // hạt giống 1 gặp 4
        Assert.Equal((Seed(2), Seed(3)), (r1[1].TeamAid!.Value, r1[1].TeamBid!.Value));   // hạt giống 2 gặp 3
        var final = nodes.Single(n => n.RoundNo == 2);
        Assert.All(nodes.Where(n => n.RoundNo == 1), n => Assert.Equal(final.BracketNodeId, n.ParentNodeId));
        Assert.All(matches, m => Assert.Equal(("PENDING", "SELF"), (m.Status, m.CheckInMode)));
    }

    [Fact]
    public async Task Generate_FiveTeamsInEightSlots_TopThreeSeedsGetByes()
    {
        Approve(5);

        await Generate();

        var nodes = Nodes(); var matches = Matches();
        Assert.Equal(7, nodes.Count);                    // 4 + 2 + 1 ô
        var byes = nodes.Where(n => n.IsBye).Select(n => n.SeedTeamId!.Value).OrderBy(x => x).ToList();
        Assert.Equal(new[] { Seed(1), Seed(2), Seed(3) }.OrderBy(x => x), byes);
        Assert.Equal(4, matches.Count);                  // ô miễn đấu không tạo trận
        var r1Match = Assert.Single(matches, m => nodes.Single(n => n.BracketNodeId == m.BracketNodeId).RoundNo == 1);
        Assert.Equal((Seed(4), Seed(5)), (r1Match.TeamAid!.Value, r1Match.TeamBid!.Value));
        // Đội miễn đấu được điền sẵn vào trận vòng 2.
        var r2 = matches.Where(m => nodes.Single(n => n.BracketNodeId == m.BracketNodeId).RoundNo == 2)
            .OrderBy(m => nodes.Single(n => n.BracketNodeId == m.BracketNodeId).PositionInRound).ToList();
        Assert.Equal((Seed(1), (int?)null), (r2[0].TeamAid!.Value, r2[0].TeamBid));
        Assert.Equal((Seed(2), Seed(3)), (r2[1].TeamAid!.Value, r2[1].TeamBid!.Value));
    }

    [Fact]
    public async Task Generate_BestOfPerRound_AppliedToRoundsAndFinal()
    {
        Approve(4);
        SetTour(t => { t.MaxTeams = 4; t.BestOfPerRound = "R1:3,F:5"; });

        await Generate();

        var nodes = Nodes();
        foreach (var m in Matches())
            Assert.Equal(nodes.Single(n => n.BracketNodeId == m.BracketNodeId).RoundNo == 2 ? 5 : 3, m.BestOf);
    }

    [Fact]
    public async Task Generate_RoundRobinOneGroup_EveryPairPlaysOnce()
    {
        Approve(4);
        SetTour(t => { t.Format = "ROUND_ROBIN"; t.GroupCount = 1; t.MaxTeams = 4; });

        await Generate();

        var matches = Matches();
        Assert.Equal(6, matches.Count);                  // 4 đội: C(4,2) = 6 trận
        var pairs = matches.Select(m => (Math.Min(m.TeamAid!.Value, m.TeamBid!.Value), Math.Max(m.TeamAid!.Value, m.TeamBid!.Value))).Distinct().Count();
        Assert.Equal(6, pairs);
        Assert.All(Nodes(), n => Assert.Equal(("GROUP", "A"), (n.StageType, n.GroupLabel)));
    }

    [Fact]
    public async Task Generate_RoundRobinTwoGroups_SnakeDistribution()
    {
        Approve(6);
        SetTour(t => { t.Format = "ROUND_ROBIN"; t.GroupCount = 2; });

        await Generate();

        var nodes = Nodes(); var matches = Matches();
        HashSet<int> TeamsOf(string g) => matches.Where(m => nodes.Single(n => n.BracketNodeId == m.BracketNodeId).GroupLabel == g)
            .SelectMany(m => new[] { m.TeamAid!.Value, m.TeamBid!.Value }).ToHashSet();
        Assert.Equal(new HashSet<int> { Seed(1), Seed(4), Seed(5) }, TeamsOf("A"));   // rắn bò: 1, 4, 5
        Assert.Equal(new HashSet<int> { Seed(2), Seed(3), Seed(6) }, TeamsOf("B"));   //          2, 3, 6
        Assert.Equal(6, matches.Count);                  // mỗi bảng 3 trận
    }

    [Fact]
    public async Task Generate_DoubleEliminationFourTeams_WinnersLosersAndGrandFinal()
    {
        Approve(4);
        SetTour(t => { t.Format = "DOUBLE_ELIMINATION"; t.MaxTeams = 4; });

        await Generate();

        var nodes = Nodes();
        Assert.Equal(3, nodes.Count(n => n.StageNo == 1));   // nhánh thắng: 2 + 1
        Assert.Equal(2, nodes.Count(n => n.StageNo == 2));   // nhánh thua: 2 vòng, mỗi vòng 1 trận
        Assert.Equal(1, nodes.Count(n => n.StageNo == 3));   // chung kết tổng
        Assert.Equal(6, Matches().Count);
    }

    [Fact]
    public async Task Generate_ManualOrder_FollowsGivenSeeds()
    {
        Approve(4);
        SetTour(t => t.MaxTeams = 4);

        await Generate("MANUAL", [Seed(4), Seed(3), Seed(2), Seed(1)]);

        var nodes = Nodes();
        var first = Matches().Single(m => nodes.Single(n => n.BracketNodeId == m.BracketNodeId) is { RoundNo: 1, PositionInRound: 1 });
        Assert.Equal((Seed(4), Seed(1)), (first.TeamAid!.Value, first.TeamBid!.Value));
        Assert.All(nodes, n => Assert.Equal("MANUAL", n.SeedingMethod));
    }

    [Fact]
    public async Task Generate_ByElo_StoredAsByRanking()
    {
        Approve(4);
        SetTour(t => t.MaxTeams = 4);
        await Generate("BY_ELO");
        Assert.All(Nodes(), n => Assert.Equal("BY_RANKING", n.SeedingMethod));
    }

    [Fact]
    public async Task Generate_RandomDraw_EveryTeamPlacedOnceAndSeedRecorded()
    {
        Approve(4);
        SetTour(t => t.MaxTeams = 4);

        await Generate("RANDOM_DRAW");

        var nodes = Nodes();
        Assert.All(nodes, n => Assert.Equal("RANDOM_DRAW", n.SeedingMethod));
        Assert.All(nodes, n => Assert.NotNull(n.SeedingRandomSeed));
        var placed = Matches().SelectMany(m => new[] { m.TeamAid, m.TeamBid }).Where(x => x.HasValue).Select(x => x!.Value).OrderBy(x => x);
        Assert.Equal(_teams.Select(t => t.TeamId).OrderBy(x => x), placed);
    }

    [Fact]
    public async Task Generate_Twice_ReplacesOldTree()
    {
        Approve(4);
        SetTour(t => t.MaxTeams = 4);
        await Generate();
        await Generate();
        Assert.Equal(3, Nodes().Count);
        Assert.Equal(3, Matches().Count);
    }

    // Sinh lại khi trận cũ đã có ván / báo cáo / tin nhắn: các dòng đó trỏ tới Match nên phải xóa trước, không lỗi khóa ngoại.
    [Fact]
    public async Task Generate_TwiceWithMatchData_OldRowsDeleted()
    {
        Approve(4);
        SetTour(t => t.MaxTeams = 4);
        await Generate();
        var m = Matches().First(x => x.TeamAid != null && x.TeamBid != null);
        _t.Db.MatchGames.Add(new MatchGame { MatchId = m.MatchId, GameNo = 1 });
        _t.Db.MatchReports.Add(new MatchReport { MatchId = m.MatchId, TeamId = m.TeamAid!.Value, ReportedByAccountId = _organizer.AccountId, ReportedScoreA = 1, ReportedScoreB = 0, Status = "SUBMITTED", SubmittedAt = DateTime.UtcNow });
        _t.Db.MatchChatMessages.Add(new MatchChatMessage { MatchId = m.MatchId, SenderAccountId = _organizer.AccountId, SenderRole = "ORGANIZER", Body = "Chào hai đội", SentAt = DateTime.UtcNow });
        _t.Db.SaveChanges();

        var r = await Generate();

        Assert.True(r.IsSuccess);
        Assert.Equal(3, Matches().Count);
        Assert.False(await _t.Db.MatchGames.AnyAsync(x => x.MatchId == m.MatchId));
        Assert.False(await _t.Db.MatchReports.AnyAsync(x => x.MatchId == m.MatchId));
        Assert.False(await _t.Db.MatchChatMessages.AnyAsync(x => x.MatchId == m.MatchId));
    }

    // Tên bảng là một chữ cái A–Z nên tối đa 26 bảng.
    [Fact]
    public async Task Generate_MoreThan26Groups_Rejected()
    {
        Approve(30);
        SetTour(t => { t.Format = "ROUND_ROBIN"; t.MaxTeams = 54; t.GroupCount = 27; });
        await AssertRejected(() => Generate(),
            "Tối đa 26 bảng (đặt tên A–Z), giải đang đặt 27 bảng. Hãy giảm số bảng ở trang Sửa thông tin giải.");
    }

    [Fact]
    public async Task Generate_ExactlyMoreThanHalfApproved_Succeeds()
    {
        Approve(5);                                      // 8 suất: cần tối thiểu 5
        var r = await Generate();
        Assert.True(r.IsSuccess);
    }

    [Fact]
    public async Task Generate_HalfOrFewerApproved_Rejected()
    {
        Approve(4);                                      // 8 suất: 4 đội chưa đủ
        await AssertRejected(() => Generate(),
            "Cần ít nhất 5 đội đã được duyệt (hơn một nửa trong 8 suất) để sinh nhánh đấu — hiện có 4 đội. Hãy gia hạn đăng ký hoặc hủy giải.");
    }

    [Fact]
    public async Task Generate_DoubleEliminationTwoTeams_NeedsThree()
    {
        Approve(2);
        SetTour(t => { t.Format = "DOUBLE_ELIMINATION"; t.MaxTeams = 4; });
        await AssertRejected(() => Generate(),
            "Cần ít nhất 3 đội đã được duyệt (hơn một nửa trong 4 suất) để sinh nhánh đấu — hiện có 2 đội. Hãy gia hạn đăng ký hoặc hủy giải.");
    }

    [Fact]
    public async Task Generate_RegistrationStillOpen_Rejected()
    {
        Approve(5);
        SetTour(t => { t.RegCloseAt = new DateTime(2030, 1, 1, 3, 0, 0, DateTimeKind.Utc); t.StartAt = new DateTime(2030, 1, 5, 3, 0, 0, DateTimeKind.Utc); });
        await AssertRejected(() => Generate(), "Giải còn nhận đăng ký đến 10:00 01/01/2030. Chỉ sinh nhánh sau khi đóng đăng ký.");
    }

    [Fact]
    public async Task Generate_TournamentNotFound_Rejected()
        => await AssertRejected(() => Generate(tournamentId: 999_999), "Không tìm thấy giải đấu.");

    [Fact]
    public async Task Generate_NotOrganizer_Rejected()
    {
        Approve(5);
        var other = _t.Player("Ban tổ chức khác", "ORGANIZER");
        await AssertRejected(() => Generate(organizerId: other.AccountId), "Chỉ ban tổ chức của giải được sinh nhánh đấu.");
    }

    [Fact]
    public async Task Generate_BracketLocked_Rejected()
    {
        Approve(5);
        SetTour(t => t.BracketLockedAt = DateTime.UtcNow);
        await AssertRejected(() => Generate(), "Nhánh đấu đã khóa, không thể sinh lại.");
    }

    [Theory]
    [InlineData("COMPLETED")]
    [InlineData("CANCELLED")]
    public async Task Generate_TournamentEnded_Rejected(string status)
    {
        Approve(5);
        SetTour(t => t.Status = status);
        await AssertRejected(() => Generate(), "Giải đã kết thúc hoặc đã hủy.");
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("stranger")]
    [InlineData("null")]
    [InlineData("duplicate")]
    public async Task Generate_ManualOrderInvalid_Rejected(string kind)
    {
        Approve(5);
        var outsider = _t.Team(_game, _t.Player("Đội ngoài giải"));
        List<int>? order = kind switch
        {
            "missing" => [Seed(1), Seed(2), Seed(3), Seed(4)],
            "stranger" => [Seed(1), Seed(2), Seed(3), Seed(4), outsider.TeamId],
            "duplicate" => [Seed(1), Seed(1), Seed(2), Seed(3), Seed(4)],   // đủ 5 nhưng một đội hai lần, thiếu đội 5
            _ => null
        };
        await AssertRejected(() => Generate("MANUAL", order), "Thứ tự thủ công không hợp lệ — phải đủ và đúng danh sách đội đã duyệt, mỗi đội đúng một lần.");
    }

    // ===== LockBracketAsync =====

    [Fact]
    public async Task Lock_GeneratedBracket_LockedNodesAndAuditLog()
    {
        Approve(4); SetTour(t => t.MaxTeams = 4);
        await Generate();

        var r = await _svc.LockBracketAsync(_tour.TournamentId, _organizer.AccountId);

        Assert.True(r.IsSuccess);
        Assert.Equal("Đã khóa nhánh đấu. Đội hình các đội và cổng đăng ký đã đóng. Bước tiếp theo: xếp lịch thi đấu.", r.Message);
        _t.Forget();
        var tour = _t.Db.Tournaments.Single(x => x.TournamentId == _tour.TournamentId);
        Assert.NotNull(tour.BracketLockedAt);
        Assert.Equal(_organizer.AccountId, tour.BracketLockedByAccountId);
        Assert.All(Nodes(), n => Assert.Equal("LOCKED", n.Status));
        Assert.True(await _t.Db.AuditLogs.AnyAsync(a => a.ActionType == "LOCK_BRACKET" && a.ObjectId == _tour.TournamentId));
    }

    [Fact]
    public async Task Lock_NoBracketYet_Rejected()
        => await AssertRejected(() => _svc.LockBracketAsync(_tour.TournamentId, _organizer.AccountId), "Chưa sinh nhánh đấu, không thể khóa.");

    [Fact]
    public async Task Lock_AlreadyLocked_Rejected()
    {
        SetTour(t => t.BracketLockedAt = DateTime.UtcNow);
        await AssertRejected(() => _svc.LockBracketAsync(_tour.TournamentId, _organizer.AccountId), "Nhánh đấu đã được khóa trước đó.");
    }

    [Fact]
    public async Task Lock_NotOrganizer_Rejected()
    {
        var other = _t.Player("Ban tổ chức khác", "ORGANIZER");
        await AssertRejected(() => _svc.LockBracketAsync(_tour.TournamentId, other.AccountId), "Chỉ ban tổ chức của giải được khóa nhánh đấu.");
    }

    [Fact]
    public async Task Lock_TournamentNotFound_Rejected()
        => await AssertRejected(() => _svc.LockBracketAsync(999_999, _organizer.AccountId), "Không tìm thấy giải đấu.");

    // ===== UnlockBracketAsync =====

    private async Task GenerateAndLock()
    {
        Approve(4); SetTour(t => t.MaxTeams = 4);
        await Generate();
        await _svc.LockBracketAsync(_tour.TournamentId, _organizer.AccountId);
    }

    // Góp ý 19/12: nhánh nháp chỉ BTC thấy; khóa rồi mới công bố; mở khóa lại thì người ngoài lại không thấy.
    [Fact]
    public async Task BracketView_OnlyOrganizerSeesUnlockedDraft()
    {
        var view = new BracketViewService(_t.Uow);
        var outsider = _t.Player("Khán giả");
        Approve(4); SetTour(t => t.MaxTeams = 4);
        await Generate();

        async Task<bool> Sees(int? viewer) { _t.Forget(); return (await view.GetBracketAsync(_tour.TournamentId, viewer))!.CanViewBracket; }

        Assert.Equal((false, false, true), (await Sees(null), await Sees(outsider.AccountId), await Sees(_organizer.AccountId)));
        Assert.Equal(ETOMS_API.Utils.BracketGate.HiddenNotice, (await view.GetBracketAsync(_tour.TournamentId, null))!.Notice);

        await _svc.LockBracketAsync(_tour.TournamentId, _organizer.AccountId);
        Assert.Equal((true, true), (await Sees(null), await Sees(outsider.AccountId)));

        await _svc.UnlockBracketAsync(_tour.TournamentId, _organizer.AccountId);
        Assert.Equal((false, false, true), (await Sees(null), await Sees(outsider.AccountId), await Sees(_organizer.AccountId)));
    }

    [Fact]
    public async Task Unlock_NoMatchPlayed_UnlockedAndBackToPublished()
    {
        await GenerateAndLock();
        var tour = _t.Db.Tournaments.Single(x => x.TournamentId == _tour.TournamentId); tour.Status = "ONGOING";
        // Góp ý 19/12: trận đã gán trọng tài, hai đội đã điểm danh (READY) — mở khóa phải gỡ hết.
        var played = _t.Db.Matches.Where(m => m.TournamentId == _tour.TournamentId && m.TeamAid != null && m.TeamBid != null).OrderBy(m => m.MatchId).First();
        played.RefereeAccountId = _organizer.AccountId; played.TeamAcheckedInAt = played.TeamBcheckedInAt = DateTime.UtcNow;
        played.Status = "READY"; played.RoomCode = "PHONG-1";
        _t.Db.SaveChanges();

        var r = await _svc.UnlockBracketAsync(_tour.TournamentId, _organizer.AccountId);

        Assert.True(r.IsSuccess);
        Assert.StartsWith("Đã mở khóa nhánh đấu — nhánh trở lại bản nháp", r.Message);
        _t.Forget();
        tour = _t.Db.Tournaments.Single(x => x.TournamentId == _tour.TournamentId);
        Assert.Equal(("PUBLISHED", (DateTime?)null), (tour.Status, tour.BracketLockedAt));
        Assert.All(Nodes(), n => Assert.Equal("DRAFT", n.Status));
        var after = _t.Db.Matches.Single(m => m.MatchId == played.MatchId);
        Assert.Equal(("PENDING", (int?)null, (DateTime?)null, (DateTime?)null, (string?)null),
            (after.Status, after.RefereeAccountId, after.TeamAcheckedInAt, after.TeamBcheckedInAt, after.RoomCode));
    }

    [Fact]
    public async Task Unlock_MatchAlreadyHasResult_Rejected()
    {
        await GenerateAndLock();
        var m = _t.Db.Matches.First(x => x.TournamentId == _tour.TournamentId && x.TeamAid != null);
        m.Status = "VERIFIED"; m.ScoreA = 2; m.ScoreB = 0; m.WinnerTeamId = m.TeamAid; _t.Db.SaveChanges();
        await AssertRejected(() => _svc.UnlockBracketAsync(_tour.TournamentId, _organizer.AccountId), "Đã có trận bắt đầu hoặc có kết quả, không thể mở khóa nhánh đấu.");
    }

    [Fact]
    public async Task Unlock_NotLocked_Rejected()
        => await AssertRejected(() => _svc.UnlockBracketAsync(_tour.TournamentId, _organizer.AccountId), "Nhánh đấu chưa bị khóa.");

    [Fact]
    public async Task Unlock_TournamentCompleted_Rejected()
    {
        await GenerateAndLock();
        var tour = _t.Db.Tournaments.Single(x => x.TournamentId == _tour.TournamentId); tour.Status = "COMPLETED"; _t.Db.SaveChanges();
        await AssertRejected(() => _svc.UnlockBracketAsync(_tour.TournamentId, _organizer.AccountId), "Giải đã kết thúc hoặc đã hủy, không thể mở khóa nhánh.");
    }

    // ===== SwapTeamsAsync (trước khi khóa) =====

    [Fact]
    public async Task Swap_BeforeLock_TeamsExchangePlaces()
    {
        Approve(4); SetTour(t => t.MaxTeams = 4);
        await Generate();

        var r = await _svc.SwapTeamsAsync(_tour.TournamentId, Seed(1), Seed(2), _organizer.AccountId);

        Assert.True(r.IsSuccess);
        Assert.Equal("Đã đổi chỗ 2 đội trong nhánh đấu.", r.Message);
        var nodes = Nodes();
        var r1 = Matches().Where(m => nodes.Single(n => n.BracketNodeId == m.BracketNodeId).RoundNo == 1)
            .OrderBy(m => nodes.Single(n => n.BracketNodeId == m.BracketNodeId).PositionInRound).ToList();
        Assert.Equal((Seed(2), Seed(4)), (r1[0].TeamAid!.Value, r1[0].TeamBid!.Value));
        Assert.Equal((Seed(1), Seed(3)), (r1[1].TeamAid!.Value, r1[1].TeamBid!.Value));
    }

    [Fact]
    public async Task Swap_SameTeam_Rejected()
    {
        Approve(4); SetTour(t => t.MaxTeams = 4);
        await Generate();
        await AssertRejected(() => _svc.SwapTeamsAsync(_tour.TournamentId, Seed(1), Seed(1), _organizer.AccountId), "Hãy kéo sang một đội khác.");
    }

    [Fact]
    public async Task Swap_TeamNotInBracket_Rejected()
    {
        Approve(4); SetTour(t => t.MaxTeams = 4);
        await Generate();
        var outsider = _t.Team(_game, _t.Player("Đội ngoài giải"));
        await AssertRejected(() => _svc.SwapTeamsAsync(_tour.TournamentId, Seed(1), outsider.TeamId, _organizer.AccountId), "Đội không nằm trong nhánh đấu của giải này.");
    }
}
