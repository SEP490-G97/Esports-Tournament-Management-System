using ETOMS_API.DTOs.Match;
using ETOMS_API.Models;
using ETOMS_API.Services.Impl;
using ETOMS_API.Utils;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ETOMS_API.Tests.Services;

// Unit test của MatchOpsService (luồng chính 5: ngày thi đấu — điểm danh, vắng mặt, thắng trắng).
// SQLite trong bộ nhớ vì thắng trắng khóa dòng trận bằng câu UPDATE trong giao dịch. Dùng ResultService và
// DisciplineService thật để đội thắng được đẩy lên trận sau như khi chạy thật.
// Nhánh mẫu: Bán kết 1 (Đội A gặp Đội B) và Bán kết 2 (Đội C gặp Đội D) dẫn vào Chung kết; giải đang diễn ra;
// Bán kết 1 đang mở điểm danh (khai cuộc sau 20 phút, cửa sổ mở từ 10 phút trước).
public class MatchOpsServiceTests : IDisposable
{
    private readonly InMemoryDb _t = new(sqlite: true);
    private readonly MatchOpsService _svc;
    private readonly Account _organizer, _referee, _capA, _capB, _memberA;
    private readonly Team _a, _b, _c, _d;
    private readonly Tournament _tour;
    private readonly Match _semi1, _semi2, _final;

    public MatchOpsServiceTests()
    {
        var results = new ResultService(_t.Uow, new ServiceCollection().BuildServiceProvider());
        _svc = new MatchOpsService(_t.Uow, results, new DisciplineService(_t.Uow, results));
        var game = _t.Game();
        _organizer = _t.Player("Ban tổ chức", "ORGANIZER");
        _referee = _t.Player("Trọng tài");
        _capA = _t.Player("Đội trưởng A"); _capB = _t.Player("Đội trưởng B"); _memberA = _t.Player("Thành viên A");
        _a = _t.Team(game, _capA, starters: [_memberA]); _b = _t.Team(game, _capB);
        _c = _t.Team(game, _t.Player("Đội trưởng C")); _d = _t.Team(game, _t.Player("Đội trưởng D"));
        _tour = _t.Tournament(game.GameId, _organizer.AccountId, status: "ONGOING");
        var finalNode = _t.Node(_tour, round: 2, position: 1);
        _semi1 = _t.Match(_tour, _t.Node(_tour, 1, 1, finalNode), _a, _b, status: "PENDING",
            scheduledAt: DateTime.UtcNow.AddMinutes(20), refereeAccountId: _referee.AccountId);
        _semi2 = _t.Match(_tour, _t.Node(_tour, 1, 2, finalNode), _c, _d, status: "PENDING", scheduledAt: DateTime.UtcNow.AddMinutes(20));
        _final = _t.Match(_tour, finalNode, null, null, status: "PENDING", scheduledAt: DateTime.UtcNow.AddDays(1));
        Set(_semi1, m => m.CheckInOpenAt = DateTime.UtcNow.AddMinutes(-10));
        Set(_semi2, m => m.CheckInOpenAt = DateTime.UtcNow.AddMinutes(-10));
    }

    public void Dispose() => _t.Dispose();

    private void Set(Match m, Action<Match> change)
    {
        _t.Forget();
        var x = _t.Db.Matches.Single(y => y.MatchId == m.MatchId); change(x); _t.Db.SaveChanges(); _t.Forget();
    }

    private Match Reload(Match m) { _t.Forget(); return _t.Db.Matches.Single(x => x.MatchId == m.MatchId); }

    private async Task AssertRejected(Func<Task<Result>> call, string message, int status = 400)
    {
        var before = _t.Snapshot();
        var r = await call();
        Assert.False(r.IsSuccess);
        Assert.Equal(status, r.StatusCode);
        Assert.Equal(message, r.Message);
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
    }

    // ===== SelfCheckInAsync: đội trưởng tự điểm danh =====

    [Fact]
    public async Task SelfCheckIn_FirstTeam_WaitsForOpponent()
    {
        var r = await _svc.SelfCheckInAsync(_semi1.MatchId, _capA.AccountId);

        Assert.True(r.IsSuccess);
        Assert.Equal("Điểm danh thành công. Chờ đối thủ điểm danh.", r.Message);
        var m = Reload(_semi1);
        Assert.NotNull(m.TeamAcheckedInAt);
        Assert.Null(m.TeamBcheckedInAt);
        Assert.Equal("PENDING", m.Status);
    }

    [Fact]
    public async Task SelfCheckIn_BothTeams_MatchReadyAndLobbyOpened()
    {
        await _svc.SelfCheckInAsync(_semi1.MatchId, _capA.AccountId);
        var r = await _svc.SelfCheckInAsync(_semi1.MatchId, _capB.AccountId);

        Assert.Equal("Điểm danh thành công. Hai đội đã đủ — phòng chờ trận đã mở.", r.Message);
        Assert.Equal("READY", Reload(_semi1).Status);
        Assert.Equal(2, _t.Db.Notifications.Count(n => n.Title == "Phòng chờ trận đã mở"
            && (n.AccountId == _capA.AccountId || n.AccountId == _capB.AccountId)));
    }

    // Góp ý 19/12: nhánh chưa khóa (bản nháp) thì chưa điểm danh, chưa xử thắng trắng; người ngoài không mở được trang trận.
    [Fact]
    public async Task BracketNotLocked_CheckInWalkoverRejected_DetailHiddenFromOutsiders()
    {
        _t.Forget();
        var t = _t.Db.Tournaments.Single(x => x.TournamentId == _tour.TournamentId); t.BracketLockedAt = null; t.Status = "PUBLISHED";
        _t.Db.SaveChanges(); _t.Forget();

        await AssertRejected(() => _svc.SelfCheckInAsync(_semi1.MatchId, _capA.AccountId), BracketGate.NotLockedMessage, 409);
        await AssertRejected(() => _svc.ManualCheckInAsync(_semi1.MatchId, _organizer.AccountId, new ManualCheckInRequest { TeamSide = "A", Reason = "Đội báo qua điện thoại" }),
            BracketGate.NotLockedMessage, 409);
        await AssertRejected(() => _svc.ProcessWalkoverAsync(_semi1.MatchId, _organizer.AccountId, new WalkoverRequest { WinnerTeamId = _a.TeamId, Reason = "Đội B vắng" }),
            BracketGate.NotLockedMessage, 409);

        Assert.Null(await _svc.GetMatchDetailAsync(_semi1.MatchId, null));
        Assert.Null(await _svc.GetMatchDetailAsync(_semi1.MatchId, _capA.AccountId));
        Assert.NotNull(await _svc.GetMatchDetailAsync(_semi1.MatchId, _organizer.AccountId));
    }

    [Fact]
    public async Task SelfCheckIn_MatchWithoutSchedule_Allowed()
    {
        Set(_semi1, m => { m.ScheduledAt = null; m.CheckInOpenAt = null; });
        var r = await _svc.SelfCheckInAsync(_semi1.MatchId, _capA.AccountId);
        Assert.Equal("Điểm danh thành công. Chờ đối thủ điểm danh.", r.Message);
    }

    [Fact]
    public async Task SelfCheckIn_WindowNotOpenYet_Rejected()
    {
        Set(_semi1, m => { m.ScheduledAt = new DateTime(2030, 1, 10, 2, 0, 0, DateTimeKind.Utc); m.CheckInOpenAt = new DateTime(2030, 1, 10, 1, 30, 0, DateTimeKind.Utc); });
        await AssertRejected(() => _svc.SelfCheckInAsync(_semi1.MatchId, _capA.AccountId),
            "Cửa sổ điểm danh chưa mở. Mở trước giờ thi đấu 30 phút (lúc 08:30 10/01).");
    }

    [Fact]
    public async Task SelfCheckIn_AtKickOff_TooLate()
    {
        Set(_semi1, m => { m.ScheduledAt = DateTime.UtcNow.AddSeconds(-1); m.CheckInOpenAt = DateTime.UtcNow.AddMinutes(-31); });
        await AssertRejected(() => _svc.SelfCheckInAsync(_semi1.MatchId, _capA.AccountId), "Đã quá hạn. Vui lòng liên hệ Ban tổ chức.");
    }

    [Fact]
    public async Task SelfCheckIn_AlreadyCheckedIn_Rejected()
    {
        Set(_semi1, m => m.TeamAcheckedInAt = new DateTime(2026, 12, 9, 1, 5, 0, DateTimeKind.Utc));
        await AssertRejected(() => _svc.SelfCheckInAsync(_semi1.MatchId, _capA.AccountId), "Đội bạn đã điểm danh lúc 08:05.");
    }

    [Fact]
    public async Task SelfCheckIn_TeamMemberNotCaptain_Forbidden()
        => await AssertRejected(() => _svc.SelfCheckInAsync(_semi1.MatchId, _memberA.AccountId),
            "Chỉ đội trưởng của hai đội trong trận mới điểm danh được.", 403);

    [Fact]
    public async Task SelfCheckIn_Organizer_Forbidden()
        => await AssertRejected(() => _svc.SelfCheckInAsync(_semi1.MatchId, _organizer.AccountId),
            "Chỉ đội trưởng của hai đội trong trận mới điểm danh được.", 403);

    [Theory]
    [InlineData("VERIFIED")]
    [InlineData("WALKOVER")]
    [InlineData("CANCELLED")]
    public async Task SelfCheckIn_MatchFinished_Rejected(string status)
    {
        Set(_semi1, m => m.Status = status);
        await AssertRejected(() => _svc.SelfCheckInAsync(_semi1.MatchId, _capA.AccountId), "Trận không còn ở giai đoạn điểm danh.");
    }

    [Fact]
    public async Task SelfCheckIn_OpponentNotKnownYet_Rejected()
    {
        Set(_final, m => { m.TeamAid = _a.TeamId; m.ScheduledAt = null; });
        await AssertRejected(() => _svc.SelfCheckInAsync(_final.MatchId, _capA.AccountId), "Trận chưa đủ hai đội nên chưa điểm danh được.");
    }

    // Điểm danh hộ ô còn trống thì đội vào sau sẽ bị coi là đã điểm danh sẵn.
    [Theory]
    [InlineData("A")]
    [InlineData("B")]
    public async Task ManualCheckIn_OpponentNotKnownYet_Rejected(string side)
    {
        Set(_final, m => m.TeamAid = _a.TeamId);
        await AssertRejected(() => _svc.ManualCheckInAsync(_final.MatchId, _organizer.AccountId, Manual(side)),
            "Trận chưa đủ hai đội nên chưa điểm danh được.");
    }

    [Fact]
    public async Task SelfCheckIn_PreviousMatchDisputed_Frozen()
    {
        Set(_semi1, m => { m.Status = "DISPUTED"; m.WinnerTeamId = _a.TeamId; m.ScoreA = 2; m.ScoreB = 1; });
        Set(_final, m => { m.TeamAid = _a.TeamId; m.TeamBid = _c.TeamId; m.ScheduledAt = null; });
        await AssertRejected(() => _svc.SelfCheckInAsync(_final.MatchId, _capA.AccountId), ResultService.FrozenMessage, 409);
    }

    [Fact]
    public async Task SelfCheckIn_MatchNotFound_404()
        => await AssertRejected(() => _svc.SelfCheckInAsync(999_999, _capA.AccountId), "Không tìm thấy trận đấu.", 404);

    // ===== ManualCheckInAsync: trọng tài / Ban tổ chức điểm danh hộ =====

    private static ManualCheckInRequest Manual(string side, string reason = "Đội báo mất mạng, đã xác nhận qua điện thoại") => new() { TeamSide = side, Reason = reason };

    [Fact]
    public async Task ManualCheckIn_ByReferee_RecordedWithReasonAndLog()
    {
        var r = await _svc.ManualCheckInAsync(_semi1.MatchId, _referee.AccountId, Manual(" b "));

        Assert.True(r.IsSuccess);
        Assert.Equal("Đã điểm danh thủ công.", r.Message);
        var m = Reload(_semi1);
        Assert.NotNull(m.TeamBcheckedInAt);
        Assert.Equal(("MANUAL_OVERRIDE", "Đội báo mất mạng, đã xác nhận qua điện thoại"), (m.CheckInMode, m.OverrideReason));
        Assert.True(await _t.Db.AuditLogs.AnyAsync(a => a.ActionType == "MANUAL_CHECKIN" && a.ObjectId == _semi1.MatchId && a.AfterValue == "TeamSide=B"));
    }

    [Fact]
    public async Task ManualCheckIn_SecondTeam_MatchReady()
    {
        await _svc.SelfCheckInAsync(_semi1.MatchId, _capA.AccountId);
        await _svc.ManualCheckInAsync(_semi1.MatchId, _organizer.AccountId, Manual("B"));
        Assert.Equal("READY", Reload(_semi1).Status);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task ManualCheckIn_NoReason_Rejected(string reason)
        => await AssertRejected(() => _svc.ManualCheckInAsync(_semi1.MatchId, _referee.AccountId, Manual("A", reason)),
            "Điểm danh thủ công bắt buộc phải có lý do.");

    [Fact]
    public async Task ManualCheckIn_ReasonFourChars_Rejected()
        => await AssertRejected(() => _svc.ManualCheckInAsync(_semi1.MatchId, _referee.AccountId, Manual("A", "abcd")), "Lý do phải từ 5 đến 500 ký tự.");

    [Fact]
    public async Task ManualCheckIn_ReasonFiveChars_Accepted()
        => Assert.True((await _svc.ManualCheckInAsync(_semi1.MatchId, _referee.AccountId, Manual("A", "abcde"))).IsSuccess);

    [Fact]
    public async Task ManualCheckIn_UnknownSide_Rejected()
        => await AssertRejected(() => _svc.ManualCheckInAsync(_semi1.MatchId, _referee.AccountId, Manual("C")), "Phải chọn đội A hoặc B.");

    [Fact]
    public async Task ManualCheckIn_Captain_Forbidden()
        => await AssertRejected(() => _svc.ManualCheckInAsync(_semi1.MatchId, _capA.AccountId, Manual("A")),
            "Chỉ trọng tài của trận hoặc BTC mới được thao tác.", 403);

    [Fact]
    public async Task ManualCheckIn_MatchFinished_Rejected()
    {
        Set(_semi1, m => m.Status = "VERIFIED");
        await AssertRejected(() => _svc.ManualCheckInAsync(_semi1.MatchId, _referee.AccountId, Manual("A")), "Trận không còn ở trạng thái chờ check-in.");
    }

    // ===== ProcessNoShowsAsync: hết giờ điểm danh, tự xử thắng trắng đội có mặt =====

    private void KickOffPassed(Match match, bool aIn, bool bIn)
        => Set(match, m =>
        {
            m.ScheduledAt = new DateTime(2026, 12, 9, 7, 0, 0, DateTimeKind.Utc);
            m.CheckInOpenAt = m.ScheduledAt.Value.AddMinutes(-30);
            m.TeamAcheckedInAt = aIn ? m.ScheduledAt.Value.AddMinutes(-20) : null;
            m.TeamBcheckedInAt = bIn ? m.ScheduledAt.Value.AddMinutes(-20) : null;
        });

    private static readonly DateTime After = new(2026, 12, 9, 7, 1, 0, DateTimeKind.Utc);

    [Fact]
    public async Task NoShow_OnlyTeamACheckedIn_AWinsAndAdvances()
    {
        KickOffPassed(_semi1, aIn: true, bIn: false);

        var done = await _svc.ProcessNoShowsAsync(After);

        Assert.Equal(1, done);
        var m = Reload(_semi1);
        Assert.Equal(("WALKOVER", "WALKOVER", (int?)_a.TeamId), (m.Status, m.ResultSource, m.WinnerTeamId));
        Assert.Equal(_a.TeamId, Reload(_final).TeamAid);                     // đội thắng lên Chung kết
        var log = await _t.Db.AuditLogs.SingleAsync(a => a.ObjectId == _semi1.MatchId && a.ActionType == "WALKOVER");
        Assert.Null(log.ActorAccountId);                                    // hệ thống thực hiện
        Assert.Equal($"Tự động: đội {_b.Name} không điểm danh trước giờ thi đấu 14:00 09/12/2026.", log.Reason);
        Assert.Contains(_t.Db.Notifications, n => n.AccountId == _capB.AccountId && n.Title == "Đội bạn bị xử thua vì vắng mặt");
        Assert.Contains(_t.Db.Notifications, n => n.AccountId == _capA.AccountId && n.Title == "Đội bạn thắng trắng");
        Assert.Contains(_t.Db.Notifications, n => n.AccountId == _organizer.AccountId && n.Title == "Trận được xử thắng trắng tự động");
    }

    [Fact]
    public async Task NoShow_OnlyTeamBCheckedIn_BWins()
    {
        KickOffPassed(_semi1, aIn: false, bIn: true);
        await _svc.ProcessNoShowsAsync(After);
        Assert.Equal(_b.TeamId, Reload(_semi1).WinnerTeamId);
    }

    [Fact]
    public async Task NoShow_TwoMatchesDue_BothProcessed()
    {
        KickOffPassed(_semi1, aIn: true, bIn: false);
        KickOffPassed(_semi2, aIn: false, bIn: true);
        Assert.Equal(2, await _svc.ProcessNoShowsAsync(After));
        var final = Reload(_final);
        Assert.Equal((_a.TeamId, _d.TeamId), (final.TeamAid!.Value, final.TeamBid!.Value));
    }

    [Fact]
    public async Task NoShow_BothTeamsAbsent_LeftForOrganizer()
    {
        KickOffPassed(_semi1, aIn: false, bIn: false);
        var before = _t.Snapshot();
        Assert.Equal(0, await _svc.ProcessNoShowsAsync(After));
        Assert.Equal(before, _t.Snapshot());
    }

    [Fact]
    public async Task NoShow_BothTeamsPresent_NothingToDo()
    {
        KickOffPassed(_semi1, aIn: true, bIn: true);
        var before = _t.Snapshot();
        Assert.Equal(0, await _svc.ProcessNoShowsAsync(After));
        Assert.Equal(before, _t.Snapshot());
    }

    [Fact]
    public async Task NoShow_ExactlyAtKickOff_Processed()
    {
        KickOffPassed(_semi1, aIn: true, bIn: false);
        Assert.Equal(1, await _svc.ProcessNoShowsAsync(new DateTime(2026, 12, 9, 7, 0, 0, DateTimeKind.Utc)));
    }

    [Fact]
    public async Task NoShow_OneMinuteBeforeKickOff_NotYet()
    {
        KickOffPassed(_semi1, aIn: true, bIn: false);
        var before = _t.Snapshot();
        Assert.Equal(0, await _svc.ProcessNoShowsAsync(new DateTime(2026, 12, 9, 6, 59, 0, DateTimeKind.Utc)));
        Assert.Equal(before, _t.Snapshot());
    }

    [Fact]
    public async Task NoShow_TournamentNotOngoing_Skipped()
    {
        KickOffPassed(_semi1, aIn: true, bIn: false);
        _t.Forget();
        var t = _t.Db.Tournaments.Single(x => x.TournamentId == _tour.TournamentId); t.Status = "PUBLISHED"; _t.Db.SaveChanges();
        Assert.Equal(0, await _svc.ProcessNoShowsAsync(After));
        Assert.Equal("PENDING", Reload(_semi1).Status);
    }

    // ===== ProcessWalkoverAsync: trọng tài / Ban tổ chức xử thắng trắng =====

    private static WalkoverRequest Walkover(int winner, string reason = "Đội B không có mặt sau 15 phút chờ") => new() { WinnerTeamId = winner, Reason = reason };

    [Fact]
    public async Task Walkover_ByOrganizer_WinnerSetLoggedAndAdvanced()
    {
        var r = await _svc.ProcessWalkoverAsync(_semi1.MatchId, _organizer.AccountId, Walkover(_a.TeamId));

        Assert.True(r.IsSuccess);
        Assert.Equal("Đã xử thắng trắng.", r.Message);
        var m = Reload(_semi1);
        Assert.Equal(("WALKOVER", "WALKOVER", (int?)_a.TeamId), (m.Status, m.ResultSource, m.WinnerTeamId));
        Assert.Equal(_a.TeamId, Reload(_final).TeamAid);
        Assert.True(await _t.Db.AuditLogs.AnyAsync(a => a.ActorAccountId == _organizer.AccountId && a.ActionType == "WALKOVER"
            && a.AfterValue == $"WinnerTeamId={_a.TeamId}" && a.Reason == "Đội B không có mặt sau 15 phút chờ"));
    }

    [Fact]
    public async Task Walkover_ByReferee_Allowed()
    {
        var r = await _svc.ProcessWalkoverAsync(_semi1.MatchId, _referee.AccountId, Walkover(_b.TeamId));
        Assert.True(r.IsSuccess);
        Assert.Equal(_b.TeamId, Reload(_semi1).WinnerTeamId);
    }

    [Fact]
    public async Task Walkover_AfterRulingCancelledResult_Allowed()
    {
        Set(_semi1, m => { m.Status = "CANCELLED"; m.ResultSource = "VAR_RULING"; });
        Assert.True((await _svc.ProcessWalkoverAsync(_semi1.MatchId, _organizer.AccountId, Walkover(_a.TeamId))).IsSuccess);
    }

    [Fact]
    public async Task Walkover_NoReason_Rejected()
        => await AssertRejected(() => _svc.ProcessWalkoverAsync(_semi1.MatchId, _organizer.AccountId, Walkover(_a.TeamId, " ")),
            "Vui lòng nêu lý do xử thắng trắng.");

    [Fact]
    public async Task Walkover_Reason501Chars_Rejected()
        => await AssertRejected(() => _svc.ProcessWalkoverAsync(_semi1.MatchId, _organizer.AccountId, Walkover(_a.TeamId, new string('x', 501))),
            "Lý do phải từ 5 đến 500 ký tự.");

    [Fact]
    public async Task Walkover_Reason500Chars_Accepted()
        => Assert.True((await _svc.ProcessWalkoverAsync(_semi1.MatchId, _organizer.AccountId, Walkover(_a.TeamId, new string('x', 500)))).IsSuccess);

    [Fact]
    public async Task Walkover_WinnerNotInMatch_Rejected()
        => await AssertRejected(() => _svc.ProcessWalkoverAsync(_semi1.MatchId, _organizer.AccountId, Walkover(_c.TeamId)), "Đội thắng không thuộc trận này.");

    // Chung kết mới có Đội A (Bán kết 2 chưa xong): xử thắng lúc này thì đội thắng Bán kết 2 mất trận.
    [Fact]
    public async Task Walkover_OpponentNotKnownYet_Rejected()
    {
        Set(_final, m => m.TeamAid = _a.TeamId);
        await AssertRejected(() => _svc.ProcessWalkoverAsync(_final.MatchId, _organizer.AccountId, Walkover(_a.TeamId)),
            "Trận chưa đủ hai đội nên chưa xử thắng trắng được.");
    }

    [Theory]
    [InlineData("VERIFIED", null)]
    [InlineData("WALKOVER", "WALKOVER")]
    [InlineData("CANCELLED", "WALKOVER")]
    public async Task Walkover_MatchAlreadyEnded_Rejected(string status, string? source)
    {
        Set(_semi1, m => { m.Status = status; m.ResultSource = source; });
        await AssertRejected(() => _svc.ProcessWalkoverAsync(_semi1.MatchId, _organizer.AccountId, Walkover(_a.TeamId)),
            "Trận đã kết thúc, không thể xử thắng trắng.");
    }

    [Fact]
    public async Task Walkover_Captain_Forbidden()
        => await AssertRejected(() => _svc.ProcessWalkoverAsync(_semi1.MatchId, _capA.AccountId, Walkover(_a.TeamId)),
            "Chỉ trọng tài của trận hoặc BTC mới được thao tác.", 403);

    [Fact]
    public async Task Walkover_MatchNotFound_404()
        => await AssertRejected(() => _svc.ProcessWalkoverAsync(999_999, _organizer.AccountId, Walkover(_a.TeamId)), "Không tìm thấy trận đấu.", 404);

    // ===== ForfeitAsync: đội trưởng xin bỏ cuộc =====

    [Fact]
    public async Task Forfeit_ByCaptain_OpponentWinsAndAdvances()
    {
        var r = await _svc.ForfeitAsync(_semi1.MatchId, _capB.AccountId, new ForfeitRequest { TeamId = _b.TeamId, Reason = "Thiếu người do ốm" });

        Assert.Equal("Đã ghi nhận đội bỏ cuộc.", r.Message);
        var m = Reload(_semi1);
        Assert.Equal(("WALKOVER", (int?)_a.TeamId), (m.Status, m.WinnerTeamId));
        Assert.Equal(_a.TeamId, Reload(_final).TeamAid);
        Assert.True(await _t.Db.AuditLogs.AnyAsync(a => a.ActionType == "WALKOVER" && a.Reason == "Đội trưởng xin bỏ cuộc: Thiếu người do ốm"));
    }

    [Fact]
    public async Task Forfeit_ForOtherTeam_Forbidden()
        => await AssertRejected(() => _svc.ForfeitAsync(_semi1.MatchId, _capA.AccountId, new ForfeitRequest { TeamId = _b.TeamId, Reason = "Thiếu người do ốm" }),
            "Chỉ đội trưởng của đội trong trận này mới được xin bỏ cuộc.", 403);

    [Fact]
    public async Task Forfeit_MatchFinished_Rejected()
    {
        Set(_semi1, m => m.Status = "VERIFIED");
        await AssertRejected(() => _svc.ForfeitAsync(_semi1.MatchId, _capB.AccountId, new ForfeitRequest { TeamId = _b.TeamId, Reason = "Thiếu người do ốm" }),
            "Trận đã kết thúc, không thể bỏ cuộc.");
    }

    // Chung kết mới có Đội A: bỏ cuộc lúc này thì trận không có đội thắng, đội thắng Bán kết 2 vào sau sẽ kẹt.
    [Fact]
    public async Task Forfeit_OpponentNotKnownYet_Rejected()
    {
        Set(_final, m => m.TeamAid = _a.TeamId);
        await AssertRejected(() => _svc.ForfeitAsync(_final.MatchId, _capA.AccountId, new ForfeitRequest { TeamId = _a.TeamId, Reason = "Thiếu người do ốm" }),
            "Trận chưa đủ hai đội nên chưa bỏ cuộc được.");
    }

    // ===== DisqualifyAsync: trọng tài / Ban tổ chức tước quyền thi đấu =====

    [Fact]
    public async Task Disqualify_TeamB_PenaltyAddedAWinsAndAdvances()
    {
        var r = await _svc.DisqualifyAsync(_semi1.MatchId, _referee.AccountId, new DisqualifyRequest { TeamId = _b.TeamId, Reason = "Dùng phần mềm gian lận" });

        Assert.True(r.IsSuccess);
        Assert.Equal("Đã tước quyền thi đấu của đội.", r.Message);
        var m = Reload(_semi1);
        Assert.Equal(("WALKOVER", (int?)_a.TeamId), (m.Status, m.WinnerTeamId));
        Assert.Equal(_a.TeamId, Reload(_final).TeamAid);
        Assert.True(await _t.Db.Penalties.AnyAsync(p => p.TeamId == _b.TeamId && p.Severity == "DISQUALIFICATION" && p.MatchId == _semi1.MatchId));
        Assert.Contains(_t.Db.Notifications, n => n.AccountId == _capA.AccountId && n.Title == "Đội bạn thắng trắng");
    }

    [Fact]
    public async Task Disqualify_OpponentNotKnownYet_Rejected()
    {
        Set(_final, m => m.TeamAid = _a.TeamId);
        await AssertRejected(() => _svc.DisqualifyAsync(_final.MatchId, _organizer.AccountId, new DisqualifyRequest { TeamId = _a.TeamId, Reason = "Dùng phần mềm gian lận" }),
            "Trận chưa đủ hai đội nên chưa tước quyền ở trận này được.");
    }

    [Fact]
    public async Task Disqualify_Captain_Forbidden()
        => await AssertRejected(() => _svc.DisqualifyAsync(_semi1.MatchId, _capA.AccountId, new DisqualifyRequest { TeamId = _b.TeamId, Reason = "Dùng phần mềm gian lận" }),
            "Chỉ trọng tài của trận hoặc BTC mới được thao tác.", 403);
}
