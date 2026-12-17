using ETOMS_API.DTOs.Tournament;
using ETOMS_API.Models;
using ETOMS_API.Services.Impl;
using ETOMS_API.Utils;

namespace ETOMS_API.Tests.Services;

// Unit test của RefereeAssignmentService (luồng chính 4: gán trọng tài cho trận, TOUR-13).
// Nhánh mẫu đã khóa: hai trận vòng 1 (Đội A gặp Đội B, Đội C gặp Đội D), chưa có trọng tài.
public class RefereeAssignmentServiceTests : IDisposable
{
    private readonly InMemoryDb _t = new();
    private readonly RefereeAssignmentService _svc;
    private readonly Game _game;
    private readonly Tournament _tour;
    private readonly Team _a, _b, _c, _d;
    private readonly Match _m1, _m2;
    private readonly Account _referee;

    public RefereeAssignmentServiceTests()
    {
        _svc = new RefereeAssignmentService(_t.Uow);
        _game = _t.Game();
        var organizer = _t.Player("Ban tổ chức", "ORGANIZER");
        _a = _t.Team(_game, _t.Player("Đội trưởng A")); _b = _t.Team(_game, _t.Player("Đội trưởng B"));
        _c = _t.Team(_game, _t.Player("Đội trưởng C")); _d = _t.Team(_game, _t.Player("Đội trưởng D"));
        _tour = _t.Tournament(_game.GameId, organizer.AccountId, status: "ONGOING");
        _tour.BracketLockedAt = DateTime.UtcNow.AddDays(-1);
        _m1 = _t.Match(_tour, _t.Node(_tour, 1, 1), _a, _b, status: "PENDING", scheduledAt: DateTime.UtcNow.AddDays(1));
        _m2 = _t.Match(_tour, _t.Node(_tour, 1, 2), _c, _d, status: "PENDING", scheduledAt: DateTime.UtcNow.AddDays(1).AddHours(4));
        _referee = _t.Player("Trọng tài Minh");
        _t.Db.SaveChanges();
    }

    public void Dispose() => _t.Dispose();

    private int? RefereeOf(Match m) { _t.Forget(); return _t.Db.Matches.Single(x => x.MatchId == m.MatchId).RefereeAccountId; }

    private void Set(Match m, Action<Match> change) { var x = _t.Db.Matches.Single(y => y.MatchId == m.MatchId); change(x); _t.Db.SaveChanges(); }

    private Task<Result> Assign(Match m, int? refereeId, int? tournamentId = null)
        => _svc.AssignRefereeAsync(tournamentId ?? _tour.TournamentId, m.MatchId, refereeId);

    private async Task AssertRejected<TResult>(Func<Task<TResult>> call, string message) where TResult : Result
    {
        var before = _t.Snapshot();
        var r = await call();
        Assert.False(r.IsSuccess);
        Assert.Equal(message, r.Message);
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
    }

    // ===== AssignRefereeAsync =====

    [Fact]
    public async Task Assign_ValidReferee_SavedAndRefereeAndCaptainsNotified()
    {
        var r = await Assign(_m1, _referee.AccountId);

        Assert.True(r.IsSuccess);
        Assert.Equal("Đã gán trọng tài.", r.Message);
        Assert.Equal(_referee.AccountId, RefereeOf(_m1));
        Assert.Contains(_t.Db.Notifications, n => n.AccountId == _referee.AccountId && n.Title == "Phân công trọng tài"
            && n.Body == $"Bạn được gán làm trọng tài trận {_a.Name} vs {_b.Name} của giải {_tour.Name}.");
        Assert.Equal(2, _t.Db.Notifications.Count(n => (n.AccountId == _a.CaptainAccountId || n.AccountId == _b.CaptainAccountId)
            && n.Body == $"Trận {_a.Name} vs {_b.Name} của giải {_tour.Name} do Trọng tài Minh làm trọng tài."));
    }

    [Fact]
    public async Task Assign_RefereeWithNotificationsOff_NoNotificationForReferee()
    {
        var quiet = _t.Player("Trọng tài tắt thông báo");
        quiet.NotifyInApp = false; _t.Db.SaveChanges();
        await Assign(_m1, quiet.AccountId);
        Assert.DoesNotContain(_t.Db.Notifications, n => n.AccountId == quiet.AccountId);
    }

    [Fact]
    public async Task Assign_SameRefereeAgain_NothingChanges()
    {
        await Assign(_m1, _referee.AccountId);
        var before = _t.Snapshot();
        var r = await Assign(_m1, _referee.AccountId);
        Assert.Equal("Trận đã có trọng tài này.", r.Message);
        Assert.Equal(before, _t.Snapshot());
    }

    [Fact]
    public async Task Assign_Null_RemovesReferee()
    {
        await Assign(_m1, _referee.AccountId);
        var r = await Assign(_m1, null);
        Assert.Equal("Đã bỏ trọng tài. Quyền phân xử trận này thuộc Ban tổ chức.", r.Message);
        Assert.Null(RefereeOf(_m1));
    }

    [Fact]
    public async Task Assign_RefereeIsMemberOfPlayingTeam_Rejected()
    {
        var player = _t.Player("Tuyển thủ đội B");
        _t.Member(_b, player, "STARTER");
        await AssertRejected(() => Assign(_m1, player.AccountId),
            $"Trọng tài không được là thành viên của một trong hai đội thi đấu. Người này thuộc đội {_b.Name}.");
    }

    [Fact]
    public async Task Assign_FormerMemberOfPlayingTeam_Allowed()
    {
        var former = _t.Player("Cựu thành viên đội A");
        _t.Member(_a, former, "STARTER", status: "LEFT");
        Assert.True((await Assign(_m1, former.AccountId)).IsSuccess);
    }

    [Fact]
    public async Task Assign_RefereeBusyAtSameTime_Rejected()
    {
        Set(_m2, m => m.ScheduledAt = _m1.ScheduledAt);
        await Assign(_m2, _referee.AccountId);
        await AssertRejected(() => Assign(_m1, _referee.AccountId), "Trọng tài này đã được gán vào trận khác cùng giờ.");
    }

    [Fact]
    public async Task Assign_OtherMatchSameTimeAlreadyFinished_Allowed()
    {
        Set(_m2, m => { m.ScheduledAt = _m1.ScheduledAt; m.RefereeAccountId = _referee.AccountId; m.Status = "VERIFIED"; });
        Assert.True((await Assign(_m1, _referee.AccountId)).IsSuccess);
    }

    [Fact]
    public async Task Assign_AccountNotFound_Rejected()
        => await AssertRejected(() => Assign(_m1, 999_999), "Tài khoản không tồn tại.");

    [Fact]
    public async Task Assign_AccountNotActive_Rejected()
    {
        var locked = _t.Player("Tài khoản bị khóa", status: "LOCKED");
        await AssertRejected(() => Assign(_m1, locked.AccountId), "Tài khoản này không thể làm trọng tài.");
    }

    [Theory]
    [InlineData("VERIFIED")]
    [InlineData("DISPUTED")]
    [InlineData("WALKOVER")]
    public async Task Assign_MatchFinishedOrDisputed_Rejected(string status)
    {
        Set(_m1, m => m.Status = status);
        await AssertRejected(() => Assign(_m1, _referee.AccountId), "Trận này không còn đổi được trọng tài.");
    }

    [Fact]
    public async Task Assign_BracketNotLocked_Rejected()
    {
        _tour.BracketLockedAt = null; _t.Db.SaveChanges();
        await AssertRejected(() => Assign(_m1, _referee.AccountId), "Nhánh đấu chưa khóa nên chưa gán được trọng tài.");
    }

    [Theory]
    [InlineData("COMPLETED")]
    [InlineData("CANCELLED")]
    public async Task Assign_TournamentEnded_Rejected(string status)
    {
        _tour.Status = status; _t.Db.SaveChanges();
        await AssertRejected(() => Assign(_m1, _referee.AccountId), "Giải đã kết thúc hoặc đã hủy, không thể gán trọng tài.");
    }

    [Fact]
    public async Task Assign_MatchOfAnotherTournament_Rejected()
    {
        var other = _t.Tournament(_game.GameId, _tour.OrganizerAccountId);
        var stray = _t.Match(other, _t.Node(other), _a, _c, status: "PENDING");
        await AssertRejected(() => Assign(stray, _referee.AccountId), "Không tìm thấy trận đấu trong giải này.");
    }

    [Fact]
    public async Task Assign_TournamentNotFound_Rejected()
        => await AssertRejected(() => Assign(_m1, _referee.AccountId, tournamentId: 999_999), "Không tìm thấy giải đấu.");

    // Giải đứng tên đơn vị: chỉ thành viên vai trò Trọng tài (REFEREE) đang hoạt động của đơn vị.
    private void TournamentOfOrganization(string? refereeRole, string refereeStatus = "ACTIVE")
    {
        _t.Db.Organizations.Add(new Organization
        {
            OrganizationId = 700, Name = "CLB Thể thao điện tử", OrganizationType = "CLUB", Status = "APPROVED",
            CreatedByAccountId = _tour.OrganizerAccountId, CreatedAt = DateTime.UtcNow
        });
        if (refereeRole is not null)
            _t.Db.OrganizationMembers.Add(new OrganizationMember
            {
                OrganizationMemberId = 701, OrganizationId = 700, AccountId = _referee.AccountId, Role = refereeRole, Status = refereeStatus, InvitedAt = DateTime.UtcNow
            });
        _tour.OrganizationId = 700;
        _t.Db.SaveChanges();
    }

    [Fact]
    public async Task Assign_OrganizationReferee_Allowed()
    {
        TournamentOfOrganization("REFEREE");
        Assert.True((await Assign(_m1, _referee.AccountId)).IsSuccess);
    }

    [Theory]
    [InlineData(null, "ACTIVE")]          // không thuộc đơn vị
    [InlineData("MEMBER", "ACTIVE")]      // thuộc đơn vị nhưng không phải trọng tài
    [InlineData("REFEREE", "INVITED")]    // chưa nhận lời mời
    public async Task Assign_NotRefereeOfOrganization_Rejected(string? role, string status)
    {
        TournamentOfOrganization(role, status);
        await AssertRejected(() => Assign(_m1, _referee.AccountId),
            "Chỉ gán được thành viên có vai trò Trọng tài của đơn vị đứng tên giải. Chủ nhiệm đơn vị phân vai ở trang Quản lý đơn vị.");
    }

    // ===== AssignRoundAsync =====

    private Task<Result<AssignRoundResultDto>> AssignRound(int refereeId, int round = 1)
        => _svc.AssignRoundAsync(_tour.TournamentId, new AssignRoundRefereeRequest { StageNo = 1, RoundNo = round, RefereeAccountId = refereeId });

    [Fact]
    public async Task AssignRound_DifferentTimes_AllAssigned()
    {
        var r = await AssignRound(_referee.AccountId);
        Assert.Equal("Đã gán 2 trận.", r.Message);
        Assert.Equal((_referee.AccountId, _referee.AccountId), (RefereeOf(_m1)!.Value, RefereeOf(_m2)!.Value));
    }

    [Fact]
    public async Task AssignRound_SameTime_SecondSkipped()
    {
        Set(_m2, m => m.ScheduledAt = _m1.ScheduledAt);
        var r = await AssignRound(_referee.AccountId);
        Assert.Equal("Đã gán 1 trận, bỏ qua 1 trận.", r.Message);
        Assert.Equal($"{_c.Name} vs {_d.Name}: Trọng tài này đã được gán vào trận khác cùng giờ.", Assert.Single(r.Data!.SkippedMatches));
        Assert.Null(RefereeOf(_m2));
    }

    [Fact]
    public async Task AssignRound_RefereePlaysInOneMatch_ThatMatchSkipped()
    {
        _t.Member(_c, _referee, "STARTER");
        var r = await AssignRound(_referee.AccountId);
        Assert.Equal("Đã gán 1 trận, bỏ qua 1 trận.", r.Message);
        Assert.Equal(_referee.AccountId, RefereeOf(_m1));
        Assert.Null(RefereeOf(_m2));
    }

    [Fact]
    public async Task AssignRound_EmptyRound_Rejected()
        => await AssertRejected(() => AssignRound(_referee.AccountId, round: 3), "Vòng này không có trận nào.");

    [Fact]
    public async Task AssignRound_AccountNotFound_Rejected()
        => await AssertRejected(() => AssignRound(999_999), "Tài khoản không tồn tại.");
}
