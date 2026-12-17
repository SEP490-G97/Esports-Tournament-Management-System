using ETOMS_API.DTOs.Registration;
using ETOMS_API.Models;
using ETOMS_API.Services.Impl;
using ETOMS_API.Utils;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Moq;

namespace ETOMS_API.Tests.Services;

// Unit test luồng chính 3 (đăng ký giải và hàng chờ), phần sau khi đội đã nộp đơn:
// Ban tổ chức duyệt / từ chối (ReviewAsync), đôn đội từ danh sách chờ (PromoteWaitlistAsync),
// đội trưởng xác nhận suất chờ (AcceptWaitlistOfferAsync) và rút đơn (WithdrawAsync).
// SQLite trong bộ nhớ vì các hàm dùng giao dịch Serializable. Đơn được tạo bằng chính CreateAsync.
public class RegistrationReviewTests : IDisposable
{
    private readonly InMemoryDb _t = new(sqlite: true);
    private readonly TournamentRegistrationService _svc;
    private readonly Game _game;
    private readonly Account _organizer;
    private readonly Tournament _tour;
    private static readonly CancellationToken Ct = CancellationToken.None;
    private const string NoAccess = "Không tìm thấy giải hoặc bạn không có quyền quản lý giải này.";

    public RegistrationReviewTests()
    {
        var env = new Mock<IWebHostEnvironment>();
        env.Setup(e => e.ContentRootPath).Returns(Path.GetTempPath());
        _svc = new TournamentRegistrationService(_t.Uow, new PrivateFileStorage(env.Object));
        _game = _t.Game(maxStarters: 3, maxSubs: 1);
        _organizer = _t.Player("Ban tổ chức", "ORGANIZER");
        _tour = OpenTournament(maxTeams: 8);
    }

    public void Dispose() => _t.Dispose();

    private Tournament OpenTournament(int maxTeams, decimal fee = 0)
    {
        var t = _t.Tournament(_game.GameId, _organizer.AccountId, status: "PUBLISHED");
        t.RegOpenAt = DateTime.UtcNow.AddDays(-1); t.RegCloseAt = DateTime.UtcNow.AddDays(3); t.StartAt = DateTime.UtcNow.AddDays(5);
        t.MaxTeams = maxTeams; t.EntryFee = fee; t.BankAccountInfo = fee > 0 ? "Vietcombank 0123456789" : null; t.RulebookVersion = 1;
        _t.Db.SaveChanges();
        return t;
    }

    // Một đội mới (đội trưởng + 2 chính thức) nộp đơn vào giải bằng CreateAsync; trả về đội và mã đơn.
    private async Task<(Team Team, int RegId, Account[] Members)> Apply(Tournament tour)
    {
        var cap = _t.Player("Đội trưởng"); var b = _t.Player("Tuyển thủ B"); var c = _t.Player("Tuyển thủ C");
        var team = _t.Team(_game, cap, starters: [b, c]);
        var r = await _svc.CreateAsync(tour.TournamentId, cap.AccountId, new CreateRegistrationRequest
        {
            TeamId = team.TeamId, AcceptRulebook = true,
            Lineup = [new() { AccountId = cap.AccountId, Slot = "STARTER" }, new() { AccountId = b.AccountId, Slot = "STARTER" }, new() { AccountId = c.AccountId, Slot = "STARTER" }]
        }, null, null, Ct);
        Assert.True(r.IsSuccess, r.Message);
        return (team, r.Data!.RegistrationId, [cap, b, c]);
    }

    private Registration Reg(int id) { _t.Forget(); return _t.Db.Registrations.Single(x => x.RegistrationId == id); }

    private static ReviewRegistrationRequest Decide(string decision, string? reason = null) => new() { Decision = decision, Reason = reason };

    private Task<Result<RegistrationResponse>> Review(int regId, ReviewRegistrationRequest req, int? accountId = null, int? tournamentId = null)
        => _svc.ReviewAsync(tournamentId ?? _tour.TournamentId, regId, accountId ?? _organizer.AccountId, req, Ct);

    // Lời gọi bị từ chối: đúng mã, đúng thông báo, database không đổi.
    private async Task AssertRejected<TResult>(Func<Task<TResult>> call, int status, string message) where TResult : Result
    {
        var before = _t.Snapshot();
        var r = await call();
        Assert.False(r.IsSuccess);
        Assert.Equal(status, r.StatusCode);
        Assert.Equal(message, r.Message);
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
    }

    // ===== ReviewAsync: Ban tổ chức duyệt / từ chối đơn =====

    [Fact]
    public async Task Review_Approve_ApprovedLoggedAndCaptainNotified()
    {
        var (team, id, _) = await Apply(_tour);

        var r = await Review(id, Decide("APPROVE"));

        Assert.True(r.IsSuccess);
        Assert.Equal("Đã duyệt đơn đăng ký.", r.Message);
        var reg = Reg(id);
        Assert.Equal("APPROVED", reg.Status);
        Assert.NotNull(reg.ReviewedAt);
        Assert.True(await _t.Db.AuditLogs.AnyAsync(a => a.ObjectId == id && a.ActionType == "APPROVE" && a.BeforeValue == "PENDING" && a.AfterValue == "APPROVED"));
        Assert.True(await _t.Db.Notifications.AnyAsync(n => n.AccountId == team.CaptainAccountId && n.Title == "Đơn đăng ký được duyệt"));
    }

    [Fact]
    public async Task Review_DecisionIsCaseAndSpaceInsensitive()
    {
        var (_, id, _) = await Apply(_tour);
        var r = await Review(id, Decide("  approve "));
        Assert.Equal("Đã duyệt đơn đăng ký.", r.Message);
        Assert.Equal("APPROVED", Reg(id).Status);
    }

    [Fact]
    public async Task Review_RejectWithReason_RejectedReasonSavedAndSent()
    {
        var (team, id, _) = await Apply(_tour);

        var r = await Review(id, Decide("REJECT", "  Thiếu ảnh căn cước của tuyển thủ  "));

        Assert.True(r.IsSuccess);
        Assert.Equal("Đã từ chối đơn và lưu lý do.", r.Message);
        var reg = Reg(id);
        Assert.Equal(("REJECTED", "Thiếu ảnh căn cước của tuyển thủ"), (reg.Status, reg.ReviewNote));
        Assert.True(await _t.Db.Notifications.AnyAsync(n => n.AccountId == team.CaptainAccountId && n.Title == "Đơn đăng ký bị từ chối"
            && n.Body == $"Đơn đăng ký của đội {team.Name} bị từ chối: Thiếu ảnh căn cước của tuyển thủ"));
    }

    [Fact]
    public async Task Review_RejectFreesSlot_FirstWaitlistedInvited()
    {
        var tour = OpenTournament(maxTeams: 1);
        var (_, first, _) = await Apply(tour);              // chiếm suất duy nhất
        var (_, w1, _) = await Apply(tour);                 // chờ số 1
        var (_, w2, _) = await Apply(tour);                 // chờ số 2
        Assert.Equal(("WAITLISTED", (int?)1), (Reg(w1).Status, Reg(w1).WaitlistPosition));

        await Review(first, Decide("REJECT", "Đội hình không hợp lệ"), tournamentId: tour.TournamentId);

        var invited = Reg(w1);
        Assert.Equal("PENDING", invited.Status);
        Assert.Null(invited.WaitlistPosition);
        Assert.InRange(invited.WaitlistExpiresAt!.Value, DateTime.UtcNow.AddHours(23.9), DateTime.UtcNow.AddHours(24));
        Assert.Equal(("WAITLISTED", (int?)1), (Reg(w2).Status, Reg(w2).WaitlistPosition));   // dồn lên số 1
    }

    [Fact]
    public async Task Review_NotOrganizerOfTournament_404()
    {
        var (_, id, _) = await Apply(_tour);
        var other = _t.Player("Ban tổ chức khác", "ORGANIZER");
        await AssertRejected(() => Review(id, Decide("APPROVE"), accountId: other.AccountId), 404, NoAccess);
    }

    [Fact]
    public async Task Review_RegistrationOfAnotherTournament_404()
    {
        var other = OpenTournament(maxTeams: 8);
        var (_, id, _) = await Apply(other);
        await AssertRejected(() => Review(id, Decide("APPROVE")), 404, "Không tìm thấy đơn đăng ký.");
    }

    [Theory]
    [InlineData("APPROVED")]
    [InlineData("REJECTED")]
    [InlineData("WITHDRAWN")]
    public async Task Review_NotPending_Conflict(string status)
    {
        var (_, id, _) = await Apply(_tour);
        var reg = _t.Db.Registrations.Single(x => x.RegistrationId == id); reg.Status = status; _t.Db.SaveChanges();
        await AssertRejected(() => Review(id, Decide("APPROVE")), 409, "Chỉ đơn đang chờ xét duyệt mới có thể được xử lý.");
    }

    [Fact]
    public async Task Review_WaitlistOfferNotYetConfirmed_Conflict()
    {
        var (_, id, _) = await Apply(_tour);
        var reg = _t.Db.Registrations.Single(x => x.RegistrationId == id); reg.WaitlistExpiresAt = DateTime.UtcNow.AddHours(10); _t.Db.SaveChanges();
        await AssertRejected(() => Review(id, Decide("APPROVE")), 409, "Chỉ đơn đang chờ xét duyệt mới có thể được xử lý.");
    }

    [Theory]
    [InlineData("MAYBE")]
    [InlineData("")]
    public async Task Review_UnknownDecision_FieldError(string decision)
    {
        var (_, id, _) = await Apply(_tour);
        await AssertRejected(() => Review(id, Decide(decision)), 400, "Quyết định chỉ được là APPROVE hoặc REJECT.");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    public async Task Review_RejectWithoutReason_FieldError(string? reason)
    {
        var (_, id, _) = await Apply(_tour);
        await AssertRejected(() => Review(id, Decide("REJECT", reason)), 400, "Từ chối đơn phải ghi rõ lý do.");
    }

    [Fact]
    public async Task Review_ApproveAfterMemberLeftTeam_LineupInvalid()
    {
        var (team, id, m) = await Apply(_tour);
        var tm = _t.Db.TeamMembers.Single(x => x.TeamId == team.TeamId && x.AccountId == m[2].AccountId);
        tm.Status = "LEFT"; tm.LeftAt = DateTime.UtcNow; _t.Db.SaveChanges();
        await AssertRejected(() => Review(id, Decide("APPROVE")), 400,
            "Đội hình của đơn không còn hợp lệ (cần đúng 3 tuyển thủ chính thức đang thuộc đội và tài khoản còn hoạt động). Hãy từ chối kèm lý do để đội trưởng nộp lại.");
    }

    [Fact]
    public async Task Review_ApproveAfterMemberAccountLocked_LineupInvalid()
    {
        var (_, id, m) = await Apply(_tour);
        var acc = _t.Db.Accounts.Single(x => x.AccountId == m[1].AccountId); acc.Status = "LOCKED"; _t.Db.SaveChanges();
        await AssertRejected(() => Review(id, Decide("APPROVE")), 400,
            "Đội hình của đơn không còn hợp lệ (cần đúng 3 tuyển thủ chính thức đang thuộc đội và tài khoản còn hoạt động). Hãy từ chối kèm lý do để đội trưởng nộp lại.");
    }

    [Fact]
    public async Task Review_RejectAfterMemberLeftTeam_StillAllowed()
    {
        var (team, id, m) = await Apply(_tour);
        var tm = _t.Db.TeamMembers.Single(x => x.TeamId == team.TeamId && x.AccountId == m[2].AccountId);
        tm.Status = "LEFT"; tm.LeftAt = DateTime.UtcNow; _t.Db.SaveChanges();
        var r = await Review(id, Decide("REJECT", "Thiếu người"));
        Assert.Equal("Đã từ chối đơn và lưu lý do.", r.Message);
    }

    // ===== PromoteWaitlistAsync: Ban tổ chức đôn đội từ danh sách chờ =====

    // Giải 1 suất: đơn đầu chiếm suất, hai đơn sau vào danh sách chờ. Trả về (chiếm suất, chờ 1, chờ 2).
    private async Task<(Tournament Tour, int Holder, int W1, int W2)> FullTournament()
    {
        var tour = OpenTournament(maxTeams: 1);
        var (_, holder, _) = await Apply(tour);
        var (_, w1, _) = await Apply(tour);
        var (_, w2, _) = await Apply(tour);
        return (tour, holder, w1, w2);
    }

    private void SetStatus(int regId, string status)
    {
        var reg = _t.Db.Registrations.Single(x => x.RegistrationId == regId); reg.Status = status; _t.Db.SaveChanges(); _t.Forget();
    }

    [Fact]
    public async Task Promote_FreeSlot_FirstInQueueInvitedFor24Hours()
    {
        var (tour, holder, w1, w2) = await FullTournament();
        SetStatus(holder, "WITHDRAWN");   // suất trống mà chưa ai được mời

        var r = await _svc.PromoteWaitlistAsync(tour.TournamentId, null, _organizer.AccountId, Ct);

        Assert.True(r.IsSuccess);
        Assert.Equal("Đã gửi lời mời suất chờ; đội trưởng có 24 giờ để xác nhận.", r.Message);
        Assert.Equal((w1, (int?)1), (r.Data!.RegistrationId, r.Data.WaitlistPosition));
        Assert.Equal(("PENDING", (int?)null), (Reg(w1).Status, Reg(w1).WaitlistPosition));
        Assert.Equal((int?)1, Reg(w2).WaitlistPosition);
        Assert.True(await _t.Db.AuditLogs.AnyAsync(a => a.ObjectId == w1 && a.ActionType == "PROMOTE_WAITLIST" && a.BeforeValue == "WAITLISTED:1"));
    }

    [Fact]
    public async Task Promote_ChosenRegistration_SecondInQueueInvited()
    {
        var (tour, holder, w1, w2) = await FullTournament();
        SetStatus(holder, "WITHDRAWN");

        var r = await _svc.PromoteWaitlistAsync(tour.TournamentId, w2, _organizer.AccountId, Ct);

        Assert.True(r.IsSuccess);
        Assert.Equal((w2, (int?)2), (r.Data!.RegistrationId, r.Data.WaitlistPosition));
        Assert.Equal("PENDING", Reg(w2).Status);
        Assert.Equal(("WAITLISTED", (int?)1), (Reg(w1).Status, Reg(w1).WaitlistPosition));
    }

    [Fact]
    public async Task Promote_NoFreeSlot_Conflict()
    {
        var (tour, _, _, _) = await FullTournament();
        await AssertRejected(() => _svc.PromoteWaitlistAsync(tour.TournamentId, null, _organizer.AccountId, Ct), 409, "Giải hiện không còn suất trống.");
    }

    [Fact]
    public async Task Promote_RegistrationClosed_Conflict()
    {
        var (tour, holder, _, _) = await FullTournament();
        SetStatus(holder, "WITHDRAWN");
        var t = _t.Db.Tournaments.Single(x => x.TournamentId == tour.TournamentId); t.RegCloseAt = DateTime.UtcNow.AddMinutes(-1); _t.Db.SaveChanges();
        await AssertRejected(() => _svc.PromoteWaitlistAsync(tour.TournamentId, null, _organizer.AccountId, Ct), 409, "Không thể đôn đội khi giải đã đóng đăng ký.");
    }

    [Fact]
    public async Task Promote_BracketLocked_Conflict()
    {
        var (tour, holder, _, _) = await FullTournament();
        SetStatus(holder, "WITHDRAWN");
        var t = _t.Db.Tournaments.Single(x => x.TournamentId == tour.TournamentId); t.BracketLockedAt = DateTime.UtcNow; _t.Db.SaveChanges();
        await AssertRejected(() => _svc.PromoteWaitlistAsync(tour.TournamentId, null, _organizer.AccountId, Ct), 409, "Không thể đôn đội khi giải đã đóng đăng ký.");
    }

    [Fact]
    public async Task Promote_NotOrganizer_404()
    {
        var (tour, holder, _, _) = await FullTournament();
        SetStatus(holder, "WITHDRAWN");
        var other = _t.Player("Ban tổ chức khác", "ORGANIZER");
        await AssertRejected(() => _svc.PromoteWaitlistAsync(tour.TournamentId, null, other.AccountId, Ct), 404, NoAccess);
    }

    [Fact]
    public async Task Promote_EmptyWaitlist_404()
    {
        var tour = OpenTournament(maxTeams: 2);
        await Apply(tour);
        await AssertRejected(() => _svc.PromoteWaitlistAsync(tour.TournamentId, null, _organizer.AccountId, Ct), 404, "Không còn đội trong danh sách chờ.");
    }

    [Fact]
    public async Task Promote_ChosenRegistrationNotWaitlisted_404()
    {
        var (tour, holder, _, _) = await FullTournament();
        SetStatus(holder, "WITHDRAWN");
        await AssertRejected(() => _svc.PromoteWaitlistAsync(tour.TournamentId, holder, _organizer.AccountId, Ct), 404, "Không còn đội trong danh sách chờ.");
    }

    [Fact]
    public async Task Promote_FirstInQueueLineupInvalid_Conflict()
    {
        var tour = OpenTournament(maxTeams: 1);
        var (_, holder, _) = await Apply(tour);
        var (team, _, m) = await Apply(tour);
        SetStatus(holder, "WITHDRAWN");
        var tm = _t.Db.TeamMembers.Single(x => x.TeamId == team.TeamId && x.AccountId == m[1].AccountId);
        tm.Status = "LEFT"; tm.LeftAt = DateTime.UtcNow; _t.Db.SaveChanges();
        await AssertRejected(() => _svc.PromoteWaitlistAsync(tour.TournamentId, null, _organizer.AccountId, Ct), 409,
            "Đội hình không còn đáp ứng luật số người, tên trong game và giấy tờ định danh; hãy cập nhật đội hình trước khi đôn.");
    }

    // ===== AcceptWaitlistOfferAsync: đội trưởng xác nhận lời mời suất chờ =====

    // Giải 1 suất, đơn chiếm suất bị từ chối nên đội chờ số 1 được mời. Trả về (đội được mời, mã đơn).
    private async Task<(Team Team, int RegId)> Invited()
    {
        var tour = OpenTournament(maxTeams: 1);
        var (_, holder, _) = await Apply(tour);
        var (team, w1, _) = await Apply(tour);
        await Review(holder, Decide("REJECT", "Không đủ điều kiện"), tournamentId: tour.TournamentId);
        Assert.NotNull(Reg(w1).WaitlistExpiresAt);
        return (team, w1);
    }

    [Fact]
    public async Task Accept_ValidOffer_PendingReviewAndOrganizerNotified()
    {
        var (team, id) = await Invited();

        var r = await _svc.AcceptWaitlistOfferAsync(id, team.CaptainAccountId, Ct);

        Assert.True(r.IsSuccess);
        Assert.Equal("Đã xác nhận suất chờ. Đơn đang chờ ban tổ chức xét duyệt.", r.Message);
        Assert.Equal(("PENDING", (DateTime?)null), (Reg(id).Status, Reg(id).WaitlistExpiresAt));
        Assert.True(await _t.Db.Notifications.AnyAsync(n => n.AccountId == _organizer.AccountId && n.Title == "Đội xác nhận suất chờ"));
    }

    [Fact]
    public async Task Accept_ThenOrganizerCanApprove()
    {
        var (team, id) = await Invited();
        await _svc.AcceptWaitlistOfferAsync(id, team.CaptainAccountId, Ct);
        var tourId = Reg(id).TournamentId;
        var r = await Review(id, Decide("APPROVE"), tournamentId: tourId);
        Assert.Equal("Đã duyệt đơn đăng ký.", r.Message);
    }

    [Fact]
    public async Task Accept_NotCaptain_Forbidden()
    {
        var (_, id) = await Invited();
        var stranger = _t.Player("Người lạ");
        await AssertRejected(() => _svc.AcceptWaitlistOfferAsync(id, stranger.AccountId, Ct), 403, "Chỉ đội trưởng mới được xác nhận suất chờ.");
    }

    [Fact]
    public async Task Accept_NoOffer_Conflict()
    {
        var (team, id, _) = await Apply(_tour);   // đơn PENDING thường, không có lời mời
        await AssertRejected(() => _svc.AcceptWaitlistOfferAsync(id, team.CaptainAccountId, Ct), 409, "Đơn này không có lời mời suất chờ đang cần xác nhận.");
    }

    [Fact]
    public async Task Accept_OfferExpired_Conflict()
    {
        var (team, id) = await Invited();
        var reg = _t.Db.Registrations.Single(x => x.RegistrationId == id); reg.WaitlistExpiresAt = DateTime.UtcNow.AddSeconds(-1); _t.Db.SaveChanges();
        await AssertRejected(() => _svc.AcceptWaitlistOfferAsync(id, team.CaptainAccountId, Ct), 409, "Thời hạn xác nhận đã hết hoặc giải đã đóng đăng ký.");
    }

    [Fact]
    public async Task Accept_RegistrationNotFound_404()
    {
        var cap = _t.Player("Đội trưởng");
        await AssertRejected(() => _svc.AcceptWaitlistOfferAsync(999_999, cap.AccountId, Ct), 404, "Không tìm thấy đơn đăng ký.");
    }

    // ===== WithdrawAsync: đội trưởng rút đơn =====

    [Fact]
    public async Task Withdraw_PendingFreeTournament_WithdrawnBothSidesNotified()
    {
        var (team, id, _) = await Apply(_tour);

        var r = await _svc.WithdrawAsync(id, team.CaptainAccountId, Ct);

        Assert.True(r.IsSuccess);
        Assert.Equal("Đã rút đơn. Suất trống được mời cho đội đầu danh sách chờ (nếu có).", r.Message);
        Assert.Equal("WITHDRAWN", Reg(id).Status);
        Assert.True(await _t.Db.Notifications.AnyAsync(n => n.AccountId == _organizer.AccountId && n.Title == "Đội đã rút đăng ký"));
        Assert.True(await _t.Db.Notifications.AnyAsync(n => n.AccountId == team.CaptainAccountId && n.Title == "Đội đã rời giải"));
    }

    [Fact]
    public async Task Withdraw_ApprovedWithQueue_FirstWaitlistedInvited()
    {
        var (tour, holder, w1, _) = await FullTournament();
        await Review(holder, Decide("APPROVE"), tournamentId: tour.TournamentId);
        var cap = _t.Db.Registrations.Include(x => x.Team).Single(x => x.RegistrationId == holder).Team.CaptainAccountId;

        await _svc.WithdrawAsync(holder, cap, Ct);

        Assert.Equal("PENDING", Reg(w1).Status);
        Assert.NotNull(Reg(w1).WaitlistExpiresAt);
    }

    [Fact]
    public async Task Withdraw_PaidFeeConfirmed_MessageSaysNoRefund()
    {
        var paid = OpenTournament(maxTeams: 8, fee: 50_000);
        var (team, id, _) = await Apply(paid);
        var reg = _t.Db.Registrations.Single(x => x.RegistrationId == id); reg.PaymentStatus = "CONFIRMED"; _t.Db.SaveChanges();

        var r = await _svc.WithdrawAsync(id, team.CaptainAccountId, Ct);

        Assert.Equal("Đã rút đơn. Lệ phí 50.000 đ đội đã nộp không được hoàn lại. Suất trống được mời cho đội đầu danh sách chờ (nếu có).", r.Message);
    }

    [Fact]
    public async Task Withdraw_PaidFeeNotPaidYet_NoRefundNote()
    {
        var paid = OpenTournament(maxTeams: 8, fee: 50_000);
        var (team, id, _) = await Apply(paid);
        var r = await _svc.WithdrawAsync(id, team.CaptainAccountId, Ct);
        Assert.Equal("Đã rút đơn. Suất trống được mời cho đội đầu danh sách chờ (nếu có).", r.Message);
    }

    [Fact]
    public async Task Withdraw_NotCaptain_Forbidden()
    {
        var (_, id, m) = await Apply(_tour);
        await AssertRejected(() => _svc.WithdrawAsync(id, m[1].AccountId, Ct), 403, "Chỉ đội trưởng mới được rút đơn.");
    }

    [Fact]
    public async Task Withdraw_BracketLocked_Conflict()
    {
        var (team, id, _) = await Apply(_tour);
        var t = _t.Db.Tournaments.Single(x => x.TournamentId == _tour.TournamentId); t.BracketLockedAt = DateTime.UtcNow; _t.Db.SaveChanges();
        await AssertRejected(() => _svc.WithdrawAsync(id, team.CaptainAccountId, Ct), 409, "Không thể rút đơn sau khi khóa nhánh đấu.");
    }

    [Theory]
    [InlineData("REJECTED")]
    [InlineData("WITHDRAWN")]
    public async Task Withdraw_AlreadyClosedApplication_Conflict(string status)
    {
        var (team, id, _) = await Apply(_tour);
        SetStatus(id, status);
        await AssertRejected(() => _svc.WithdrawAsync(id, team.CaptainAccountId, Ct), 409, "Trạng thái đơn hiện tại không thể rút.");
    }

    [Fact]
    public async Task Withdraw_RegistrationNotFound_404()
    {
        var cap = _t.Player("Đội trưởng");
        await AssertRejected(() => _svc.WithdrawAsync(999_999, cap.AccountId, Ct), 404, "Không tìm thấy đơn đăng ký.");
    }
}
