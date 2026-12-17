using ETOMS_API.DTOs.Bracket;
using ETOMS_API.Models;
using ETOMS_API.Services.Impl;
using ETOMS_API.Utils;

namespace ETOMS_API.Tests.Services;

// Unit test của MatchScheduleService (luồng chính 4: xếp lịch thi đấu, BRK-12).
// Nhánh mẫu đã khóa: 4 đội loại trực tiếp (Bán kết 1, Bán kết 2 -> Chung kết), các trận BO3 chưa có giờ.
// Giải khởi tranh 01:00 UTC 10/01/2030 (08:00 giờ Việt Nam), kết thúc 16:00 UTC 20/01/2030 (23:00 giờ Việt Nam).
// Thông báo lỗi in giờ Việt Nam (UTC+7), nên giờ trong test chọn cố định để so đúng từng chữ.
public class MatchScheduleServiceTests : IDisposable
{
    private readonly InMemoryDb _t = new();
    private readonly MatchScheduleService _svc;
    private readonly Tournament _tour;
    private readonly Team _a, _b, _c, _d;
    private readonly Match _semi1, _semi2, _final;
    private static DateTime Utc(int day, int hour, int minute = 0) => new(2030, 1, day, hour, minute, 0, DateTimeKind.Utc);

    public MatchScheduleServiceTests()
    {
        _svc = new MatchScheduleService(_t.Uow);
        var game = _t.Game();
        var organizer = _t.Player("Ban tổ chức", "ORGANIZER");
        _a = _t.Team(game, _t.Player("Đội trưởng A")); _b = _t.Team(game, _t.Player("Đội trưởng B"));
        _c = _t.Team(game, _t.Player("Đội trưởng C")); _d = _t.Team(game, _t.Player("Đội trưởng D"));
        _tour = _t.Tournament(game.GameId, organizer.AccountId, status: "ONGOING");
        _tour.StartAt = Utc(10, 1); _tour.EndAt = Utc(20, 16); _tour.BracketLockedAt = DateTime.UtcNow.AddDays(-1);
        var finalNode = _t.Node(_tour, round: 2, position: 1);
        _semi1 = _t.Match(_tour, _t.Node(_tour, 1, 1, finalNode), _a, _b, status: "PENDING");
        _semi2 = _t.Match(_tour, _t.Node(_tour, 1, 2, finalNode), _c, _d, status: "PENDING");
        _final = _t.Match(_tour, finalNode, null, null, status: "PENDING");
        foreach (var m in new[] { _semi1, _semi2, _final }) m.ScheduledAt = null;
        _t.Db.SaveChanges();
    }

    public void Dispose() => _t.Dispose();

    private Match Reload(Match m) { _t.Forget(); return _t.Db.Matches.Single(x => x.MatchId == m.MatchId); }

    private void Set(Match m, Action<Match> change)
    {
        var x = _t.Db.Matches.Single(y => y.MatchId == m.MatchId); change(x); _t.Db.SaveChanges();
    }

    private Task<Result<MatchScheduleBoardDto>> Schedule(Match m, DateTime? at, int? tournamentId = null)
        => _svc.ScheduleMatchAsync(tournamentId ?? _tour.TournamentId, m.MatchId, at);

    private async Task AssertRejected<TResult>(Func<Task<TResult>> call, string message) where TResult : Result
    {
        var before = _t.Snapshot();
        var r = await call();
        Assert.False(r.IsSuccess);
        Assert.Equal(message, r.Message);
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
    }

    // ===== ScheduleMatchAsync =====

    [Fact]
    public async Task Schedule_FirstTime_SetsCheckInAndReportDeadlineAndNotifies()
    {
        var r = await Schedule(_semi1, Utc(10, 2));

        Assert.True(r.IsSuccess);
        Assert.Equal("Đã xếp giờ thi đấu. Điểm danh mở lúc 08:30 10/01/2030.", r.Message);
        var m = Reload(_semi1);
        Assert.Equal(Utc(10, 2), m.ScheduledAt);
        Assert.Equal(Utc(10, 1, 30), m.CheckInOpenAt);          // trước giờ đấu 30 phút
        Assert.Equal(Utc(10, 6), m.ReportDeadlineAt);           // BO3: 3 x 60 phút + 60 phút
        var body = $"Trận Bán kết · Trận 1 của giải {_tour.Name} thi đấu lúc 09:00 10/01/2030. Check-in mở lúc 08:30 10/01/2030.";
        Assert.Equal(2, _t.Db.Notifications.Count(n => n.Title == "Lịch thi đấu" && n.Body == body
            && (n.AccountId == _a.CaptainAccountId || n.AccountId == _b.CaptainAccountId)));
    }

    [Fact]
    public async Task Schedule_SecondsAreDropped()
    {
        await Schedule(_semi1, Utc(10, 2).AddSeconds(42));
        Assert.Equal(Utc(10, 2), Reload(_semi1).ScheduledAt);
    }

    [Fact]
    public async Task Schedule_ChangeExistingTime_Rescheduled()
    {
        await Schedule(_semi1, Utc(10, 2));
        var r = await Schedule(_semi1, Utc(10, 3));
        Assert.Equal("Đã dời giờ thi đấu và báo cho hai đội.", r.Message);
        Assert.Equal(Utc(10, 3), Reload(_semi1).ScheduledAt);
    }

    [Fact]
    public async Task Schedule_SameTime_NothingChanges()
    {
        await Schedule(_semi1, Utc(10, 2));
        var before = _t.Snapshot();
        var r = await Schedule(_semi1, Utc(10, 2));
        Assert.Equal("Trận đã có đúng giờ này.", r.Message);
        Assert.Equal(before, _t.Snapshot());
    }

    [Fact]
    public async Task Schedule_ClearTime_AllTimesRemoved()
    {
        await Schedule(_semi1, Utc(10, 2));
        var r = await Schedule(_semi1, null);
        Assert.Equal("Đã bỏ giờ của trận.", r.Message);
        var m = Reload(_semi1);
        Assert.Equal(((DateTime?)null, (DateTime?)null, (DateTime?)null), (m.ScheduledAt, m.CheckInOpenAt, m.ReportDeadlineAt));
    }

    [Fact]
    public async Task Schedule_ClearUnscheduled_NothingChanges()
    {
        var before = _t.Snapshot();
        var r = await Schedule(_semi1, null);
        Assert.Equal("Trận này chưa có giờ.", r.Message);
        Assert.Equal(before, _t.Snapshot());
    }

    [Fact]
    public async Task Schedule_DifferentTeamsSameTime_AllowedInParallel()
    {
        await Schedule(_semi1, Utc(10, 2));
        var r = await Schedule(_semi2, Utc(10, 2));
        Assert.True(r.IsSuccess);
    }

    [Fact]
    public async Task Schedule_BracketNotLocked_Rejected()
    {
        _tour.BracketLockedAt = null; _t.Db.SaveChanges();
        await AssertRejected(() => Schedule(_semi1, Utc(10, 2)), "Nhánh đấu chưa khóa nên chưa xếp lịch được.");
    }

    [Theory]
    [InlineData("COMPLETED")]
    [InlineData("CANCELLED")]
    public async Task Schedule_TournamentEnded_Rejected(string status)
    {
        _tour.Status = status; _t.Db.SaveChanges();
        await AssertRejected(() => Schedule(_semi1, Utc(10, 2)), "Giải đã kết thúc hoặc đã hủy nên không xếp lịch được.");
    }

    [Fact]
    public async Task Schedule_TournamentNotFound_Rejected()
        => await AssertRejected(() => Schedule(_semi1, Utc(10, 2), tournamentId: 999_999), "Không tìm thấy giải đấu.");

    [Fact]
    public async Task Schedule_MatchOfAnotherTournament_Rejected()
    {
        var other = _t.Tournament(_tour.GameId, _tour.OrganizerAccountId);
        var stray = _t.Match(other, _t.Node(other), _a, _c, status: "PENDING");
        await AssertRejected(() => Schedule(stray, Utc(10, 2)), "Không tìm thấy trận đấu trong giải này.");
    }

    [Fact]
    public async Task Schedule_LessThan30MinutesFromNow_Rejected()
    {
        _tour.StartAt = DateTime.UtcNow.AddDays(-1); _tour.EndAt = null; _t.Db.SaveChanges();
        await AssertRejected(() => Schedule(_semi1, DateTime.UtcNow.AddMinutes(20)), "Giờ thi đấu phải sau hiện tại ít nhất 30 phút để đủ thời gian check-in.");
    }

    [Fact]
    public async Task Schedule_BeforeTournamentStart_Rejected()
        => await AssertRejected(() => Schedule(_semi1, Utc(10, 0)),
            "Giờ thi đấu phải nằm trong thời gian thi đấu của giải, từ 08:00 10/01/2030 đến 23:00 20/01/2030.");

    [Fact]
    public async Task Schedule_AfterTournamentEnd_Rejected()
        => await AssertRejected(() => Schedule(_semi1, Utc(20, 17)),
            "Giờ thi đấu phải nằm trong thời gian thi đấu của giải, từ 08:00 10/01/2030 đến 23:00 20/01/2030.");

    [Fact]
    public async Task Schedule_ExactlyAtStartAndEnd_Allowed()
    {
        Assert.True((await Schedule(_semi1, Utc(10, 1))).IsSuccess);
        Assert.True((await Schedule(_semi2, Utc(20, 16))).IsSuccess);
    }

    [Fact]
    public async Task Schedule_NoEndDate_OnlyStartChecked()
    {
        _tour.EndAt = null; _t.Db.SaveChanges();
        await AssertRejected(() => Schedule(_semi1, Utc(9, 23)), "Giờ thi đấu phải từ lúc giải khởi tranh (08:00 10/01/2030) trở đi.");
    }

    [Fact]
    public async Task Schedule_FinalNotAfterSemi_Rejected()
    {
        await Schedule(_semi1, Utc(10, 5));
        await AssertRejected(() => Schedule(_final, Utc(10, 4)), "Trận này phải sau Bán kết · Trận 1 (12:00 10/01/2030).");
    }

    [Fact]
    public async Task Schedule_SemiNotBeforeFinal_Rejected()
    {
        await Schedule(_final, Utc(10, 10));
        await AssertRejected(() => Schedule(_semi2, Utc(10, 11)), "Trận này phải trước Chung kết (17:00 10/01/2030).");
    }

    [Fact]
    public async Task Schedule_SameRefereeOverlapping_Rejected()
    {
        var referee = _t.Player("Trọng tài");
        Set(_semi1, m => m.RefereeAccountId = referee.AccountId);
        Set(_semi2, m => m.RefereeAccountId = referee.AccountId);
        await Schedule(_semi1, Utc(10, 2));
        await AssertRejected(() => Schedule(_semi2, Utc(10, 4)),
            "Trọng tài của trận đã được gán vào Bán kết · Trận 1 lúc 09:00 10/01/2030 (dự kiến tới 12:00 10/01/2030).");
    }

    [Fact]
    public async Task Schedule_SameRefereeRightAfterPreviousEnds_Allowed()
    {
        var referee = _t.Player("Trọng tài");
        Set(_semi1, m => m.RefereeAccountId = referee.AccountId);
        Set(_semi2, m => m.RefereeAccountId = referee.AccountId);
        await Schedule(_semi1, Utc(10, 2));
        Assert.True((await Schedule(_semi2, Utc(10, 5))).IsSuccess);   // BO3 kết thúc 05:00
    }

    [Theory]
    [InlineData("READY")]
    [InlineData("VERIFIED")]
    public async Task Schedule_MatchStartedOrFinished_Rejected(string status)
    {
        Set(_semi1, m => m.Status = status);
        await AssertRejected(() => Schedule(_semi1, Utc(10, 2)), "Trận đã bắt đầu hoặc đã có kết quả nên không đổi giờ được.");
    }

    [Fact]
    public async Task Schedule_CheckInAlreadyOpen_Rejected()
    {
        Set(_semi1, m => { m.ScheduledAt = DateTime.UtcNow.AddMinutes(10); m.CheckInOpenAt = DateTime.UtcNow.AddMinutes(-20); });
        await AssertRejected(() => Schedule(_semi1, Utc(10, 2)), "Trận đã mở điểm danh nên không dời giờ được.");
    }

    [Fact]
    public async Task Schedule_PastKickOffNobodyCheckedIn_CanReschedule()
    {
        Set(_semi1, m => { m.ScheduledAt = DateTime.UtcNow.AddMinutes(-10); m.CheckInOpenAt = DateTime.UtcNow.AddMinutes(-40); });
        Assert.True((await Schedule(_semi1, Utc(10, 2))).IsSuccess);
    }

    [Fact]
    public async Task Schedule_PastKickOffOneTeamCheckedIn_Rejected()
    {
        Set(_semi1, m => { m.ScheduledAt = DateTime.UtcNow.AddMinutes(-10); m.CheckInOpenAt = DateTime.UtcNow.AddMinutes(-40); m.TeamAcheckedInAt = DateTime.UtcNow.AddMinutes(-15); });
        await AssertRejected(() => Schedule(_semi1, Utc(10, 2)),
            "Đã qua giờ thi đấu và có đội đã điểm danh, trận được xử theo quy trình vắng mặt nên không dời giờ được.");
    }

    // ===== ScheduleRoundAsync =====

    [Fact]
    public async Task ScheduleRound_TwoSemis_SpacedByGap()
    {
        var r = await _svc.ScheduleRoundAsync(_tour.TournamentId, new ScheduleRoundRequest { StageNo = 1, RoundNo = 1, FirstAt = Utc(10, 2), GapMinutes = 180 });

        Assert.True(r.IsSuccess);
        Assert.Equal("Đã xếp 2 trận.", r.Message);
        Assert.Equal(2, r.Data!.ScheduledCount);
        Assert.Equal(Utc(10, 2), Reload(_semi1).ScheduledAt);
        Assert.Equal(Utc(10, 5), Reload(_semi2).ScheduledAt);
    }

    [Fact]
    public async Task ScheduleRound_SharedRefereeTooClose_SecondSkipped()
    {
        var referee = _t.Player("Trọng tài");
        Set(_semi1, m => m.RefereeAccountId = referee.AccountId);
        Set(_semi2, m => m.RefereeAccountId = referee.AccountId);

        var r = await _svc.ScheduleRoundAsync(_tour.TournamentId, new ScheduleRoundRequest { StageNo = 1, RoundNo = 1, FirstAt = Utc(10, 2), GapMinutes = 60 });

        Assert.Equal("Đã xếp 1 trận, bỏ qua 1 trận.", r.Message);
        Assert.Equal("Bán kết · Trận 2: Trọng tài của trận đã được gán vào Bán kết · Trận 1 lúc 09:00 10/01/2030 (dự kiến tới 12:00 10/01/2030).",
            Assert.Single(r.Data!.Skipped));
        Assert.Null(Reload(_semi2).ScheduledAt);
    }

    [Fact]
    public async Task ScheduleRound_EmptyRound_Rejected()
        => await AssertRejected(() => _svc.ScheduleRoundAsync(_tour.TournamentId, new ScheduleRoundRequest { StageNo = 1, RoundNo = 5, FirstAt = Utc(10, 2), GapMinutes = 60 }),
            "Vòng này không có trận nào.");

    [Fact]
    public async Task ScheduleRound_BracketNotLocked_Rejected()
    {
        _tour.BracketLockedAt = null; _t.Db.SaveChanges();
        await AssertRejected(() => _svc.ScheduleRoundAsync(_tour.TournamentId, new ScheduleRoundRequest { StageNo = 1, RoundNo = 1, FirstAt = Utc(10, 2), GapMinutes = 60 }),
            "Nhánh đấu chưa khóa nên chưa xếp lịch được.");
    }
}
