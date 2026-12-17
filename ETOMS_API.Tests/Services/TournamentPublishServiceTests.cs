using ETOMS_API.Models;
using ETOMS_API.Services.Impl;
using Microsoft.EntityFrameworkCore;

namespace ETOMS_API.Tests.Services;

// Unit test của TournamentPublishService (luồng chính 1: tạo - cấu hình - xuất bản giải, TOUR-09).
// Giải mẫu: nháp, đủ cả 6 điều kiện xuất bản (có thể lệ, lịch đúng thứ tự và còn hạn đăng ký, 8 suất,
// thi đấu trực tuyến, loại trực tiếp, miễn lệ phí). Mỗi test làm hỏng đúng một điều kiện.
public class TournamentPublishServiceTests : IDisposable
{
    private readonly InMemoryDb _t = new();
    private readonly TournamentPublishService _svc;
    private readonly Game _game;
    private readonly Account _organizer;
    private readonly Tournament _tour;

    public TournamentPublishServiceTests()
    {
        _svc = new TournamentPublishService(_t.Uow);
        _game = _t.Game();
        _organizer = _t.Player("Ban tổ chức", "ORGANIZER");
        _tour = _t.Tournament(_game.GameId, _organizer.AccountId, status: "DRAFT");
        _tour.RulebookContent = "<p>Thể lệ giải: thi đấu BO3, đội thua bị loại.</p>";
        _tour.IsOnline = true;
        _tour.RegOpenAt = DateTime.UtcNow.AddDays(1); _tour.RegCloseAt = DateTime.UtcNow.AddDays(5); _tour.StartAt = DateTime.UtcNow.AddDays(7);
        _t.Db.SaveChanges();
    }

    public void Dispose() => _t.Dispose();

    private Tournament Reload() { _t.Forget(); return _t.Db.Tournaments.Single(x => x.TournamentId == _tour.TournamentId); }

    private void Ruleset(int id, int minStarters, int maxStarters, int maxSubs, string status = "ACTIVE")
    {
        _t.Db.GameRulesets.Add(new GameRuleset
        {
            GameRulesetId = id, GameId = _game.GameId, Name = "Bộ luật " + id, MinStarters = minStarters, MaxStarters = maxStarters,
            MaxSubstitutes = maxSubs, DefaultFormat = "SINGLE_ELIMINATION", AllowedEvidenceTypes = "IMAGE", MaxEvidenceFileSizeMb = 10,
            Status = status, CreatedAt = DateTime.UtcNow
        });
        _t.Db.SaveChanges();
    }

    // Gọi xuất bản và khẳng định bị từ chối đúng thông báo, database không đổi.
    private async Task AssertRejected(string expected, int? organizerId = null, int? tournamentId = null)
    {
        var before = _t.Snapshot();
        var r = await _svc.PublishTournamentAsync(tournamentId ?? _tour.TournamentId, organizerId ?? _organizer.AccountId);
        Assert.False(r.IsSuccess);
        Assert.Equal(expected, r.Message);
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
    }

    // ===== PublishTournamentAsync =====

    [Fact]
    public async Task Publish_AllChecksPass_SetsPublished()
    {
        var r = await _svc.PublishTournamentAsync(_tour.TournamentId, _organizer.AccountId);

        Assert.True(r.IsSuccess);
        Assert.Equal("Đã xuất bản giải đấu.", r.Message);
        Assert.Equal("PUBLISHED", Reload().Status);
    }

    [Fact]
    public async Task Publish_NoRuleset_AttachesFirstMatchingActiveRuleset()
    {
        Ruleset(901, 5, 5, 2);                    // không khớp 3 người chính thức
        Ruleset(902, 1, 3, 1, status: "INACTIVE"); // khớp nhưng ngừng dùng
        Ruleset(903, 1, 3, 1);                    // khớp, còn dùng -> được chọn
        Ruleset(904, 1, 4, 2);                    // cũng khớp nhưng mã lớn hơn

        var r = await _svc.PublishTournamentAsync(_tour.TournamentId, _organizer.AccountId);

        Assert.True(r.IsSuccess);
        _t.Forget();
        var tr = Assert.Single(_t.Db.TournamentRulesets.Where(x => x.TournamentId == _tour.TournamentId));
        Assert.Equal(903, tr.GameRulesetId);
    }

    [Fact]
    public async Task Publish_AlreadyHasRuleset_KeepsIt()
    {
        Ruleset(901, 1, 3, 1); Ruleset(902, 1, 3, 1);
        _t.Db.TournamentRulesets.Add(new TournamentRuleset { TournamentRulesetId = 950, TournamentId = _tour.TournamentId, GameRulesetId = 902, CreatedAt = DateTime.UtcNow });
        _t.Db.SaveChanges();

        var r = await _svc.PublishTournamentAsync(_tour.TournamentId, _organizer.AccountId);

        Assert.True(r.IsSuccess);
        _t.Forget();
        var tr = Assert.Single(_t.Db.TournamentRulesets.Where(x => x.TournamentId == _tour.TournamentId));
        Assert.Equal(902, tr.GameRulesetId);
    }

    [Fact]
    public async Task Publish_NoMatchingRuleset_PublishesWithoutRuleset()
    {
        Ruleset(901, 5, 5, 2);

        var r = await _svc.PublishTournamentAsync(_tour.TournamentId, _organizer.AccountId);

        Assert.True(r.IsSuccess);
        _t.Forget();
        Assert.Empty(_t.Db.TournamentRulesets.Where(x => x.TournamentId == _tour.TournamentId));
    }

    [Fact]
    public async Task Publish_TournamentNotFound_Fails()
        => await AssertRejected("Không tìm thấy giải đấu.", tournamentId: 999_999);

    [Fact]
    public async Task Publish_NotOrganizerOfTournament_Fails()
    {
        var other = _t.Player("Ban tổ chức khác", "ORGANIZER");
        await AssertRejected("Chỉ Ban tổ chức của giải được xuất bản giải.", organizerId: other.AccountId);
    }

    [Theory]
    [InlineData("PUBLISHED")]
    [InlineData("ONGOING")]
    [InlineData("CANCELLED")]
    public async Task Publish_NotDraft_Fails(string status)
    {
        _tour.Status = status; _t.Db.SaveChanges();
        await AssertRejected("Chỉ giải đang nháp mới xuất bản được.");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    [InlineData("<p> </p><br>")]
    [InlineData("<p>&nbsp;</p>")]
    public async Task Publish_NoRulebookText_Fails(string? rulebook)
    {
        _tour.RulebookContent = rulebook; _t.Db.SaveChanges();
        await AssertRejected("Giải chưa có thể lệ. Hãy soạn thể lệ trước khi xuất bản.");
    }

    [Fact]
    public async Task Publish_RegCloseNotBeforeStart_Fails()
    {
        _tour.RegCloseAt = _tour.StartAt; _t.Db.SaveChanges();   // đóng đăng ký trùng giờ khai mạc
        await AssertRejected("Thời gian đóng đăng ký phải trước ngày khai mạc.");
    }

    [Fact]
    public async Task Publish_RegOpenAfterRegClose_Fails()
    {
        _tour.RegOpenAt = _tour.RegCloseAt.AddHours(1); _t.Db.SaveChanges();
        await AssertRejected("Thời gian đóng đăng ký phải trước ngày khai mạc.");
    }

    [Fact]
    public async Task Publish_RegistrationAlreadyClosed_Fails()
    {
        _tour.RegOpenAt = DateTime.UtcNow.AddDays(-5); _tour.RegCloseAt = DateTime.UtcNow.AddMinutes(-1); _t.Db.SaveChanges();
        await AssertRejected("Thời gian đăng ký đã qua. Hãy sửa lại lịch giải.");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    public async Task Publish_MaxTeamsBelowTwo_Fails(int maxTeams)
    {
        _tour.MaxTeams = maxTeams; _t.Db.SaveChanges();
        await AssertRejected("Giải phải cho phép ít nhất hai đội.");
    }

    [Fact]
    public async Task Publish_MaxTeamsExactlyTwo_Succeeds()
    {
        _tour.MaxTeams = 2; _t.Db.SaveChanges();
        var r = await _svc.PublishTournamentAsync(_tour.TournamentId, _organizer.AccountId);
        Assert.True(r.IsSuccess);
        Assert.Equal("PUBLISHED", Reload().Status);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    public async Task Publish_OfflineWithoutVenue_Fails(string? venue)
    {
        _tour.IsOnline = false; _tour.Venue = venue; _t.Db.SaveChanges();
        await AssertRejected("Giải không thi đấu trực tuyến phải có địa điểm.");
    }

    [Fact]
    public async Task Publish_OfflineWithVenue_Succeeds()
    {
        _tour.IsOnline = false; _tour.Venue = "Nhà văn hóa Thanh niên, TP.HCM"; _t.Db.SaveChanges();
        var r = await _svc.PublishTournamentAsync(_tour.TournamentId, _organizer.AccountId);
        Assert.True(r.IsSuccess);
    }

    [Theory]
    [InlineData("ROUND_ROBIN", null, null)]
    [InlineData("ROUND_ROBIN", 0, null)]
    [InlineData("HYBRID", null, 2)]
    [InlineData("HYBRID", 2, null)]
    [InlineData("HYBRID", 2, 0)]
    public async Task Publish_GroupStageNotConfigured_Fails(string format, int? groups, int? advance)
    {
        _tour.Format = format; _tour.GroupCount = groups; _tour.AdvancePerGroup = advance; _t.Db.SaveChanges();
        await AssertRejected("Giải có vòng bảng phải khai số bảng và số đội đi tiếp.");
    }

    [Theory]
    [InlineData("ROUND_ROBIN", 1, null)]
    [InlineData("HYBRID", 1, 1)]
    public async Task Publish_GroupStageMinimumConfig_Succeeds(string format, int? groups, int? advance)
    {
        _tour.Format = format; _tour.GroupCount = groups; _tour.AdvancePerGroup = advance; _t.Db.SaveChanges();
        var r = await _svc.PublishTournamentAsync(_tour.TournamentId, _organizer.AccountId);
        Assert.True(r.IsSuccess);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    public async Task Publish_FeeWithoutBankAccount_Fails(string? bank)
    {
        _tour.EntryFee = 200_000; _tour.BankAccountInfo = bank; _t.Db.SaveChanges();
        await AssertRejected("Giải có lệ phí phải có tài khoản nhận tiền.");
    }

    [Fact]
    public async Task Publish_FeeWithBankAccount_Succeeds()
    {
        _tour.EntryFee = 200_000; _tour.BankAccountInfo = "Vietcombank 0123456789 - Ban tổ chức"; _t.Db.SaveChanges();
        var r = await _svc.PublishTournamentAsync(_tour.TournamentId, _organizer.AccountId);
        Assert.True(r.IsSuccess);
    }

    [Fact]
    public async Task Publish_SeveralChecksFail_ListsAllMessagesInOrder()
    {
        _tour.RulebookContent = null; _tour.MaxTeams = 1; _tour.EntryFee = 50_000; _t.Db.SaveChanges();
        await AssertRejected("Giải chưa có thể lệ. Hãy soạn thể lệ trước khi xuất bản. Giải phải cho phép ít nhất hai đội. Giải có lệ phí phải có tài khoản nhận tiền.");
    }

    // ===== UnpublishTournamentAsync =====

    private async Task AssertUnpublishRejected(string expected, int? organizerId = null, int? tournamentId = null)
    {
        var before = _t.Snapshot();
        var r = await _svc.UnpublishTournamentAsync(tournamentId ?? _tour.TournamentId, organizerId ?? _organizer.AccountId);
        Assert.False(r.IsSuccess);
        Assert.Equal(expected, r.Message);
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
    }

    [Fact]
    public async Task Unpublish_PublishedWithoutRegistration_BackToDraft()
    {
        _tour.Status = "PUBLISHED"; _t.Db.SaveChanges();

        var r = await _svc.UnpublishTournamentAsync(_tour.TournamentId, _organizer.AccountId);

        Assert.True(r.IsSuccess);
        Assert.Equal("Đã gỡ xuất bản, giải trở về trạng thái nháp.", r.Message);
        Assert.Equal("DRAFT", Reload().Status);
    }

    [Fact]
    public async Task Unpublish_TournamentNotFound_Fails()
        => await AssertUnpublishRejected("Không tìm thấy giải đấu.", tournamentId: 999_999);

    [Fact]
    public async Task Unpublish_NotOrganizerOfTournament_Fails()
    {
        _tour.Status = "PUBLISHED"; _t.Db.SaveChanges();
        var other = _t.Player("Ban tổ chức khác", "ORGANIZER");
        await AssertUnpublishRejected("Chỉ Ban tổ chức của giải được gỡ xuất bản.", organizerId: other.AccountId);
    }

    [Theory]
    [InlineData("DRAFT")]
    [InlineData("ONGOING")]
    public async Task Unpublish_NotPublished_Fails(string status)
    {
        _tour.Status = status; _t.Db.SaveChanges();
        await AssertUnpublishRejected("Chỉ giải đã xuất bản và chưa bắt đầu mới gỡ được.");
    }

    [Theory]
    [InlineData("PENDING")]
    [InlineData("REJECTED")]
    public async Task Unpublish_HasAnyRegistration_Fails(string regStatus)
    {
        _tour.Status = "PUBLISHED";
        var cap = _t.Player("Đội trưởng");
        var team = _t.Team(_game, cap);
        _t.Db.Registrations.Add(new Registration { RegistrationId = 960, TournamentId = _tour.TournamentId, TeamId = team.TeamId, SubmittedByAccountId = cap.AccountId, Status = regStatus });
        _t.Db.SaveChanges();
        await AssertUnpublishRejected("Giải đã có đơn đăng ký nên không thể gỡ xuất bản.");
    }
}
