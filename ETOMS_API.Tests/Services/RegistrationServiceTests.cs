using ETOMS_API.DTOs.Registration;
using ETOMS_API.Models;
using ETOMS_API.Services.Impl;
using ETOMS_API.Utils;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Moq;

namespace ETOMS_API.Tests.Services;

// Unit test của TournamentRegistrationService.CreateAsync (module REG): đội trưởng gửi đơn đăng ký giải.
// Chạy trên SQLite trong bộ nhớ vì hàm dùng giao dịch Serializable. Giải mẫu: 3 chính thức + tối đa 1 dự bị, 8 suất,
// đang mở đăng ký; đội mẫu có đội trưởng + 3 thành viên.
public class RegistrationServiceTests : IDisposable
{
    private readonly InMemoryDb _t = new(sqlite: true);
    private readonly TournamentRegistrationService _svc;
    private readonly Game _game;
    private readonly Account _organizer, _cap, _b, _c, _d;
    private readonly Team _team;
    private readonly Tournament _tour;

    public RegistrationServiceTests()
    {
        var env = new Mock<IWebHostEnvironment>();
        env.Setup(e => e.ContentRootPath).Returns(Path.GetTempPath());
        _svc = new TournamentRegistrationService(_t.Uow, new PrivateFileStorage(env.Object));

        _game = _t.Game(maxStarters: 3, maxSubs: 1);
        _organizer = _t.Player("Ban tổ chức", "ORGANIZER");
        _cap = _t.Player("Đội trưởng"); _b = _t.Player("Tuyển thủ B"); _c = _t.Player("Tuyển thủ C"); _d = _t.Player("Tuyển thủ D");
        _team = _t.Team(_game, _cap, starters: [_b, _c], subs: [_d]);
        _tour = OpenTournament();
    }

    public void Dispose() => _t.Dispose();

    private Tournament OpenTournament(int maxTeams = 8, decimal fee = 0, bool requireProof = false)
    {
        var t = _t.Tournament(_game.GameId, _organizer.AccountId, status: "PUBLISHED");
        t.RegOpenAt = DateTime.UtcNow.AddDays(-1); t.RegCloseAt = DateTime.UtcNow.AddDays(3); t.StartAt = DateTime.UtcNow.AddDays(5);
        t.MaxTeams = maxTeams; t.EntryFee = fee; t.RequirePaymentProof = requireProof; t.RulebookVersion = 1;
        _t.Db.SaveChanges();
        return t;
    }

    private static RegistrationLineupRequest L(Account a, string slot) => new() { AccountId = a.AccountId, Slot = slot };

    private CreateRegistrationRequest FullLineup(bool accept = true, bool draft = false) => new()
    {
        TeamId = _team.TeamId, AcceptRulebook = accept, SaveAsDraft = draft,
        Lineup = [L(_cap, "STARTER"), L(_b, "STARTER"), L(_c, "STARTER"), L(_d, "SUBSTITUTE")]
    };

    private Task<Result<RegistrationResponse>> Submit(CreateRegistrationRequest req, int? accountId = null, int? tournamentId = null)
        => _svc.CreateAsync(tournamentId ?? _tour.TournamentId, accountId ?? _cap.AccountId, req, null, null, CancellationToken.None);

    // Một đội khác đã chiếm suất trong giải (đơn APPROVED).
    private void OtherTeamApproved(Tournament tour)
    {
        var t = _t.Team(_game, _t.Player("Đội trưởng khác"));
        _t.Db.Registrations.Add(new Registration { TournamentId = tour.TournamentId, TeamId = t.TeamId, SubmittedByAccountId = t.CaptainAccountId, Status = "APPROVED", PaymentStatus = "UNPAID", FinalPlacement = "NONE" });
        _t.Db.SaveChanges();
    }

    // ===== Tài khoản và giải =====

    [Fact]
    public async Task Create_EmailNotVerified_Forbidden()
    {
        _cap.EmailVerifiedAt = null; _t.Db.SaveChanges();
        var before = _t.Snapshot();
        var r = await Submit(FullLineup());
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
        Assert.Equal(403, r.StatusCode);
        Assert.Equal("Tài khoản phải hoạt động và xác minh email trước khi đăng ký giải.", r.Message);
    }

    [Fact]
    public async Task Create_OrganizerAccount_Forbidden()
    {
        var before = _t.Snapshot();
        var r = await Submit(FullLineup(), accountId: _organizer.AccountId);
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
        Assert.Equal(403, r.StatusCode);
        Assert.Equal("Chỉ đội trưởng (tài khoản tuyển thủ) được đăng ký giải.", r.Message);
    }

    [Fact]
    public async Task Create_TournamentNotFound_404()
    {
        var before = _t.Snapshot();
        var r = await Submit(FullLineup(), tournamentId: 999999);
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
        Assert.Equal(404, r.StatusCode);
        Assert.Equal("Không tìm thấy giải đấu.", r.Message);
    }

    [Theory]
    [InlineData("DRAFT", -1, 3, false)]    // giải chưa công bố
    [InlineData("PUBLISHED", 1, 3, false)] // chưa tới giờ mở đăng ký
    [InlineData("PUBLISHED", -3, -1, false)] // đã đóng đăng ký
    [InlineData("PUBLISHED", -1, 3, true)] // đã chốt nhánh
    public async Task Create_RegistrationNotOpen_Conflict(string status, int openInDays, int closeInDays, bool bracketLocked)
    {
        _tour.Status = status; _tour.RegOpenAt = DateTime.UtcNow.AddDays(openInDays); _tour.RegCloseAt = DateTime.UtcNow.AddDays(closeInDays);
        _tour.BracketLockedAt = bracketLocked ? DateTime.UtcNow : null; _t.Db.SaveChanges();
        var before = _t.Snapshot();
        var r = await Submit(FullLineup());
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
        Assert.Equal(409, r.StatusCode);
        Assert.Equal("Giải hiện không nhận đăng ký.", r.Message);
    }

    [Fact]
    public async Task Create_RulebookNotAccepted_Rejected()
    {
        var before = _t.Snapshot();
        var r = await Submit(FullLineup(accept: false));
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
        Assert.Equal("Bạn cần xác nhận đồng ý với thể lệ giải.", r.Message);
    }

    [Fact]
    public async Task Create_PaidTournamentWithoutReceipt_Rejected()
    {
        var paid = OpenTournament(fee: 50000, requireProof: true);
        var before = _t.Snapshot();
        var r = await Submit(FullLineup(), tournamentId: paid.TournamentId);
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
        Assert.Equal("Giải yêu cầu tải biên lai lệ phí trước khi gửi đơn.", r.Message);
    }

    // ===== Đội =====

    [Fact]
    public async Task Create_NotCaptain_Forbidden()
    {
        var before = _t.Snapshot();
        var r = await Submit(FullLineup(), accountId: _b.AccountId);
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
        Assert.Equal(403, r.StatusCode);
        Assert.Equal("Bạn không phải đội trưởng của đội hợp lệ.", r.Message);
    }

    [Fact]
    public async Task Create_TeamOfOtherGame_Rejected()
    {
        var cap2 = _t.Player("Đội trưởng game khác");
        var other = _t.Team(_t.Game(), cap2, starters: [_t.Player("X"), _t.Player("Y")]);
        var before = _t.Snapshot();
        var r = await Submit(new CreateRegistrationRequest { TeamId = other.TeamId, AcceptRulebook = true }, accountId: cap2.AccountId);
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
        Assert.Equal("Đội và giải phải thuộc cùng một tựa game.", r.Message);
    }

    [Fact]
    public async Task Create_NotEnoughMembers_Rejected()
    {
        var cap2 = _t.Player("Đội trưởng đội 2 người");
        var small = _t.Team(_game, cap2, starters: [_t.Player("X")]);
        var before = _t.Snapshot();
        var r = await Submit(new CreateRegistrationRequest { TeamId = small.TeamId, AcceptRulebook = true }, accountId: cap2.AccountId);
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
        Assert.Equal("Đội cần ít nhất 3 thành viên để đăng ký giải này (hiện có 2). Hãy mời thêm thành viên trước.", r.Message);
    }

    [Fact]
    public async Task Create_OrganizerIsTeamMember_Rejected()
    {
        _t.Member(_team, _organizer, "SUBSTITUTE");
        var before = _t.Snapshot();
        var r = await Submit(FullLineup());
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
        Assert.Equal("Đội có thành viên là Ban tổ chức của giải này nên không được đăng ký thi đấu giải đó.", r.Message);
    }

    // ===== Đội hình =====

    [Fact]
    public async Task Create_WrongStarterCount_Rejected()
    {
        var req = FullLineup() with { Lineup = [L(_cap, "STARTER"), L(_b, "STARTER"), L(_c, "SUBSTITUTE")] };
        var before = _t.Snapshot();
        var r = await Submit(req);
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
        Assert.Equal("Cần chọn chính xác 3 tuyển thủ chính thức theo luật giải.", r.Message);
    }

    [Fact]
    public async Task Create_SamePlayerTwice_Rejected()
    {
        var req = FullLineup() with { Lineup = [L(_cap, "STARTER"), L(_b, "STARTER"), L(_b, "STARTER")] };
        var before = _t.Snapshot();
        var r = await Submit(req);
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
        Assert.Equal("Đội hình phải có thành viên và không được trùng người chơi.", r.Message);
    }

    [Fact]
    public async Task Create_InvalidSlot_Rejected()
    {
        var req = FullLineup() with { Lineup = [L(_cap, "CAPTAIN"), L(_b, "STARTER"), L(_c, "STARTER")] };
        var before = _t.Snapshot();
        var r = await Submit(req);
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
        Assert.Equal("Vị trí chỉ được là STARTER hoặc SUBSTITUTE.", r.Message);
    }

    [Fact]
    public async Task Create_TooManySubstitutes_Rejected()
    {
        var e = _t.Player("Tuyển thủ E"); _t.Member(_team, e, "SUBSTITUTE");
        var req = FullLineup() with { Lineup = [.. FullLineup().Lineup, L(e, "SUBSTITUTE")] };
        var before = _t.Snapshot();
        var r = await Submit(req);
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
        Assert.Equal("Số tuyển thủ dự bị vượt quá giới hạn của giải hoặc tựa game.", r.Message);
    }

    [Fact]
    public async Task Create_PlayerNotInTeam_Rejected()
    {
        var req = FullLineup() with { Lineup = [L(_cap, "STARTER"), L(_b, "STARTER"), L(_t.Player("Người ngoài"), "STARTER")] };
        var before = _t.Snapshot();
        var r = await Submit(req);
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
        Assert.Equal("Mọi thành viên đăng ký phải thuộc đội hình đang hoạt động của đội.", r.Message);
    }

    [Fact]
    public async Task Create_InGameNameRequiredButMissing_ListsNames()
    {
        _tour.RequireInGameName = true; _t.Db.SaveChanges();
        foreach (var a in new[] { _cap, _d })
            _t.Db.PlayerCredentials.Add(new PlayerCredential { AccountId = a.AccountId, GameId = _game.GameId, CredentialType = "IN_GAME_NAME", Value = "ign" + a.AccountId, CreatedAt = DateTime.UtcNow });
        _t.Db.SaveChanges();
        var before = _t.Snapshot();
        var r = await Submit(FullLineup());
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
        Assert.Equal("Giải yêu cầu tên trong game (IGN). Chưa khai IGN cho tựa game này: Tuyển thủ B, Tuyển thủ C. Mỗi người tự khai ở Hồ sơ cá nhân → Tài khoản game.", r.Message);
    }

    // ===== Gửi đơn thành công =====

    [Fact]
    public async Task Create_ValidApplication_PendingAndOrganizerNotified()
    {
        var r = await Submit(FullLineup());

        Assert.True(r.IsSuccess);
        Assert.Equal("Đã gửi đơn đăng ký, đang chờ ban tổ chức xét duyệt.", r.Message);
        _t.Forget();
        var reg = await _t.Db.Registrations.Include(x => x.RegistrationLineups).SingleAsync(x => x.TournamentId == _tour.TournamentId);
        Assert.Equal(("PENDING", "UNPAID", 1), (reg.Status, reg.PaymentStatus, reg.RulebookVersionAccepted));
        Assert.Equal(4, reg.RegistrationLineups.Count);
        Assert.True(await _t.Db.Notifications.AnyAsync(n => n.AccountId == _organizer.AccountId && n.Title == "Đơn đăng ký mới"));
        Assert.True(await _t.Db.Notifications.AnyAsync(n => n.AccountId == _cap.AccountId && n.Title == "Đã gửi đơn đăng ký"));
    }

    [Fact]
    public async Task Create_SecondApplication_Conflict()
    {
        await Submit(FullLineup());
        var before = _t.Snapshot();
        var r = await Submit(FullLineup());
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
        Assert.Equal(409, r.StatusCode);
        Assert.Equal("Đội đã có đơn còn hiệu lực trong giải này.", r.Message);
    }

    [Fact]
    public async Task Create_LastFreeSlot_Pending()
    {
        var tour = OpenTournament(maxTeams: 2);
        OtherTeamApproved(tour);                                    // còn đúng 1 suất
        var r = await Submit(FullLineup(), tournamentId: tour.TournamentId);
        Assert.Equal("Đã gửi đơn đăng ký, đang chờ ban tổ chức xét duyệt.", r.Message);
    }

    [Fact]
    public async Task Create_NoFreeSlot_Waitlisted()
    {
        var tour = OpenTournament(maxTeams: 2);
        OtherTeamApproved(tour); OtherTeamApproved(tour);           // hết suất
        var r = await Submit(FullLineup(), tournamentId: tour.TournamentId);

        Assert.Equal("Đội đã được thêm vào danh sách chờ.", r.Message);
        _t.Forget();
        var reg = await _t.Db.Registrations.SingleAsync(x => x.TournamentId == tour.TournamentId && x.TeamId == _team.TeamId);
        Assert.Equal(("WAITLISTED", (int?)1), (reg.Status, reg.WaitlistPosition));
    }

    [Fact]
    public async Task Create_SaveAsDraft_NotSentToOrganizer()
    {
        var r = await Submit(FullLineup(accept: false, draft: true));

        Assert.Equal("Đã lưu bản nháp riêng cho đội trưởng; bản nháp chưa được gửi cho ban tổ chức.", r.Message);
        _t.Forget();
        Assert.Equal("DRAFT", (await _t.Db.Registrations.SingleAsync()).Status);
        Assert.False(await _t.Db.Notifications.AnyAsync(n => n.AccountId == _organizer.AccountId));
    }

    // ===== Bổ sung 23/12 (luồng 3): các nhánh của CreateAsync chưa có test =====

    // Bản nháp rồi gửi thật: dùng lại đúng dòng nháp (không sinh đơn thứ hai), chuyển PENDING và báo Ban tổ chức.
    [Fact]
    public async Task Create_DraftThenSubmit_SameRowBecomesPending()
    {
        await Submit(FullLineup(accept: false, draft: true));
        var r = await Submit(FullLineup());

        Assert.Equal("Đã gửi đơn đăng ký, đang chờ ban tổ chức xét duyệt.", r.Message);
        _t.Forget();
        var reg = await _t.Db.Registrations.Include(x => x.RegistrationLineups).SingleAsync();
        Assert.Equal(("PENDING", 4), (reg.Status, reg.RegistrationLineups.Count));
        Assert.NotNull(reg.ConsentAt);
        Assert.True(await _t.Db.Notifications.AnyAsync(n => n.AccountId == _organizer.AccountId && n.Title == "Đơn đăng ký mới"));
    }

    // Lưu nháp hai lần (đổi đội hình) vẫn chỉ một bản nháp, đội hình là bản mới nhất.
    [Fact]
    public async Task Create_SaveDraftTwice_LineupReplaced()
    {
        await Submit(FullLineup(accept: false, draft: true));
        var r = await Submit(new CreateRegistrationRequest
        {
            TeamId = _team.TeamId, SaveAsDraft = true,
            Lineup = [L(_cap, "STARTER"), L(_b, "STARTER"), L(_d, "STARTER")]
        });

        Assert.True(r.IsSuccess, r.Message);
        _t.Forget();
        var reg = await _t.Db.Registrations.Include(x => x.RegistrationLineups).SingleAsync();
        Assert.Equal("DRAFT", reg.Status);
        Assert.Equal(new[] { _cap.AccountId, _b.AccountId, _d.AccountId }.OrderBy(x => x),
            reg.RegistrationLineups.Select(x => x.AccountId).OrderBy(x => x));
        Assert.Equal(3, await _t.Db.RegistrationLineups.CountAsync());   // dòng cũ đã xóa, không để mồ côi
    }

    // Hàng chờ đánh số nối tiếp: đội vào sau nhận vị trí 2.
    [Fact]
    public async Task Create_SecondWaitlistedTeam_Position2()
    {
        var tour = OpenTournament(maxTeams: 1);
        OtherTeamApproved(tour);
        var first = _t.Team(_game, _t.Player("Đội trưởng chờ 1"), starters: [_t.Player("E"), _t.Player("F")]);
        _t.Db.Registrations.Add(new Registration { TournamentId = tour.TournamentId, TeamId = first.TeamId, SubmittedByAccountId = first.CaptainAccountId, Status = "WAITLISTED", WaitlistPosition = 1, PaymentStatus = "UNPAID", FinalPlacement = "NONE" });
        _t.Db.SaveChanges();

        var r = await Submit(FullLineup(), tournamentId: tour.TournamentId);

        Assert.Equal("Đội đã được thêm vào danh sách chờ.", r.Message);
        _t.Forget();
        Assert.Equal(2, (await _t.Db.Registrations.SingleAsync(x => x.TournamentId == tour.TournamentId && x.TeamId == _team.TeamId)).WaitlistPosition);
        Assert.True(await _t.Db.Notifications.AnyAsync(n => n.AccountId == _cap.AccountId && n.Body!.Contains("vị trí chờ 2")));
    }

    // Trang xét duyệt của BTC: việc cần làm lên đầu — đơn chờ duyệt, rồi hàng chờ theo vị trí, rồi đơn đã xử lý;
    // cùng nhóm thì theo giờ gửi. Đơn nháp không hiện.
    [Fact]
    public async Task OrganizerList_PendingFirst_ThenWaitlistByPosition_ThenOthers()
    {
        var t0 = DateTime.UtcNow.AddHours(-10);
        void Add(string name, string status, int hoursAfter, int? position = null)
        {
            var team = _t.Team(_game, _t.Player("Đội trưởng " + name));
            team.Name = name;
            _t.Db.Registrations.Add(new Registration
            {
                TournamentId = _tour.TournamentId, TeamId = team.TeamId, SubmittedByAccountId = team.CaptainAccountId, Status = status,
                WaitlistPosition = position, SubmittedAt = t0.AddHours(hoursAfter), PaymentStatus = "UNPAID", FinalPlacement = "NONE"
            });
        }
        Add("Duyệt sớm", "APPROVED", 1);
        Add("Chờ 2", "WAITLISTED", 2, position: 2);
        Add("Nháp", "DRAFT", 3);
        Add("Chờ duyệt muộn", "PENDING", 6);
        Add("Chờ 1", "WAITLISTED", 4, position: 1);
        Add("Chờ duyệt sớm", "PENDING", 5);
        Add("Từ chối", "REJECTED", 0);
        _t.Db.SaveChanges();

        var r = await _svc.GetTournamentRegistrationsAsync(_tour.TournamentId, _organizer.AccountId, "ALL", null, CancellationToken.None);

        Assert.Equal(["Chờ duyệt sớm", "Chờ duyệt muộn", "Chờ 1", "Chờ 2", "Từ chối", "Duyệt sớm"],
            r.Data!.Registrations.Select(x => x.TeamName).ToArray());
    }

    [Fact]
    public async Task Create_WrongPromotionCode_FieldError()
    {
        var before = _t.Snapshot();
        var r = await Submit(FullLineup() with { PromotionLinkCode = "KHONGCO" });
        Assert.Equal(before, _t.Snapshot());
        Assert.Equal(["Mã cộng tác viên không hợp lệ cho giải đấu này."], r.FieldErrors![nameof(CreateRegistrationRequest.PromotionLinkCode)]);
    }

    // Tuyển thủ đã nằm trong đội hình đơn khác (còn hiệu lực) của cùng giải thì không được đăng ký lần nữa — vd vừa rời
    // đội cũ đã đăng ký sang đội này.
    [Fact]
    public async Task Create_PlayerInOtherLiveRegistration_NamesListed()
    {
        var other = _t.Team(_game, _t.Player("Đội trưởng khác"));
        var reg = new Registration { TournamentId = _tour.TournamentId, TeamId = other.TeamId, SubmittedByAccountId = other.CaptainAccountId, Status = "PENDING", PaymentStatus = "UNPAID", FinalPlacement = "NONE" };
        reg.RegistrationLineups.Add(new RegistrationLineup { AccountId = _b.AccountId, Slot = "STARTER" });
        _t.Db.Registrations.Add(reg);
        _t.Db.SaveChanges();
        var before = _t.Snapshot();

        var r = await Submit(FullLineup());

        Assert.Equal(before, _t.Snapshot());
        Assert.Equal(["Tuyển thủ B đã có mặt trong đội hình đăng ký khác của giải này."], r.FieldErrors![nameof(CreateRegistrationRequest.Lineup)]);
    }

    [Fact]
    public async Task Create_DisbandedTeam_Forbidden()
    {
        _team.Status = "DISBANDED"; _t.Db.SaveChanges();
        var before = _t.Snapshot();
        var r = await Submit(FullLineup());
        Assert.Equal(before, _t.Snapshot());
        Assert.Equal((403, "Bạn không phải đội trưởng của đội hợp lệ."), (r.StatusCode, r.Message));
    }

    // Đơn cũ đã rút / bị từ chối không chặn đơn mới (chỉ đơn CÒN HIỆU LỰC mới tính trùng).
    [Theory]
    [InlineData("WITHDRAWN")]
    [InlineData("REJECTED")]
    [InlineData("EXPIRED")]
    public async Task Create_AfterClosedApplication_Allowed(string oldStatus)
    {
        _t.Db.Registrations.Add(new Registration { TournamentId = _tour.TournamentId, TeamId = _team.TeamId, SubmittedByAccountId = _cap.AccountId, Status = oldStatus, PaymentStatus = "UNPAID", FinalPlacement = "NONE" });
        _t.Db.SaveChanges();

        var r = await Submit(FullLineup());

        Assert.True(r.IsSuccess, r.Message);
        _t.Forget();
        Assert.Equal(1, await _t.Db.Registrations.CountAsync(x => x.TeamId == _team.TeamId && x.Status == "PENDING"));
    }
}
