using ETOMS_API.DTOs.Tournament;
using ETOMS_API.Models;
using ETOMS_API.Services.Impl;
using ETOMS_API.Utils;

namespace ETOMS_API.Tests.Services;

// Luật tên giải (23/12): trong một tựa game không có hai giải trùng tên — tính mọi Ban tổ chức, cả bản nháp, không phân biệt
// hoa/thường và khoảng trắng thừa; giải đã hủy không tính. Trình tạo giải được test ở TournamentSetupServiceTests; file này
// test ba lối còn lại đặt/đổi tên: trang Sửa thông tin, Nhân bản giải, và điều kiện Xuất bản (chặn dữ liệu trùng cũ).
public class TournamentNameRuleTests : IDisposable
{
    private readonly InMemoryDb _t = new();
    private readonly Game _game, _otherGame;
    private readonly Account _organizer, _otherOrganizer;

    public TournamentNameRuleTests()
    {
        _game = _t.Game();
        _otherGame = _t.Game();
        _organizer = _t.Player("Ban tổ chức", "ORGANIZER");
        _otherOrganizer = _t.Player("Ban tổ chức khác", "ORGANIZER");
    }

    public void Dispose() => _t.Dispose();

    private Tournament Draft(string name, int? gameId = null, int? organizerId = null, string status = "DRAFT")
    {
        var t = _t.Tournament(gameId ?? _game.GameId, organizerId ?? _organizer.AccountId, status: status);
        t.Name = name;
        t.RulebookContent = "<p>Thể lệ giải: thi đấu BO3.</p>";
        t.IsOnline = true;
        t.RegOpenAt = DateTime.UtcNow.AddDays(1); t.RegCloseAt = DateTime.UtcNow.AddDays(5); t.StartAt = DateTime.UtcNow.AddDays(7);
        t.EndAt = DateTime.UtcNow.AddDays(8);
        _t.Db.SaveChanges();
        return t;
    }

    private Tournament Reload(int id) { _t.Forget(); return _t.Db.Tournaments.Single(x => x.TournamentId == id); }

    // Giá trị hiện tại của giải (trang Sửa thông tin gửi đủ mọi ô), chỉ đổi những gì test cần.
    private static TournamentSettingsValues ValuesOf(Tournament t) => new()
    {
        Name = t.Name, GameId = t.GameId, Description = t.Description, BannerUrl = t.BannerUrl, Region = t.Region, ContactInfo = t.ContactInfo,
        IsOnline = t.IsOnline, Venue = t.Venue, EntryFee = t.EntryFee, BankAccountInfo = t.BankAccountInfo, PrizeStructure = t.PrizeStructure,
        RequirePaymentProof = t.RequirePaymentProof, RequireInGameName = t.RequireInGameName, StarterCount = t.StarterCount,
        MaxSubstitutes = t.MaxSubstitutes, RegOpenAt = t.RegOpenAt, RegCloseAt = t.RegCloseAt, StartAt = t.StartAt, EndAt = t.EndAt,
        MaxTeams = t.MaxTeams, Format = t.Format, GroupCount = t.GroupCount, AdvancePerGroup = t.AdvancePerGroup,
        HasThirdPlaceMatch = t.HasThirdPlaceMatch, BestOfPerRound = t.BestOfPerRound
    };

    // ===== Trang Sửa thông tin (TournamentSettingsService) =====

    [Theory]
    [InlineData("Giải Xuân 2027")]
    [InlineData("GIẢI XUÂN 2027")]
    [InlineData(" Giải  Xuân   2027 ")]
    public async Task Settings_RenameToNameOfOtherOrganizersTournament_Rejected(string newName)
    {
        Draft("Giải Xuân 2027", organizerId: _otherOrganizer.AccountId, status: "PUBLISHED");
        var mine = Draft("Giải Của Tôi");
        var v = ValuesOf(mine); v.Name = newName;

        var r = await new TournamentSettingsService(_t.Uow).SaveSettingsAsync(mine.TournamentId, v);

        Assert.False(r.IsSuccess);
        Assert.Equal(TournamentNameRule.TakenMessage, r.FieldErrors!["Name"][0]);
        Assert.Equal("Giải Của Tôi", Reload(mine.TournamentId).Name);
    }

    [Fact]
    public async Task Settings_MoveToGameThatHasSameName_Rejected_OtherGameOrCancelledFree()
    {
        Draft("Giải Xuân 2027", gameId: _otherGame.GameId);
        var mine = Draft("Giải Xuân 2027");                 // cùng tên nhưng khác game: hợp lệ
        var v = ValuesOf(mine); v.GameId = _otherGame.GameId;
        var r = await new TournamentSettingsService(_t.Uow).SaveSettingsAsync(mine.TournamentId, v);
        Assert.Equal(TournamentNameRule.TakenMessage, r.FieldErrors!["Name"][0]);

        var cancelled = Draft("Giải Hè 2027", status: "CANCELLED");
        v = ValuesOf(Reload(mine.TournamentId)); v.Name = "Giải Hè 2027";
        Assert.True((await new TournamentSettingsService(_t.Uow).SaveSettingsAsync(mine.TournamentId, v)).IsSuccess);
        Assert.Equal("Giải Hè 2027", Reload(mine.TournamentId).Name);
        Assert.NotEqual(cancelled.TournamentId, mine.TournamentId);
    }

    [Fact]
    public async Task Settings_LegacyDuplicate_EditOtherFields_Allowed_NameTooShortRejected()
    {
        Draft("Giải Trùng Cũ", organizerId: _otherOrganizer.AccountId, status: "PUBLISHED");
        var mine = Draft("Giải Trùng Cũ");                 // trùng có từ trước luật 23/12
        var v = ValuesOf(mine); v.Description = "Mô tả mới";
        Assert.True((await new TournamentSettingsService(_t.Uow).SaveSettingsAsync(mine.TournamentId, v)).IsSuccess);
        Assert.Equal("Mô tả mới", Reload(mine.TournamentId).Description);

        v = ValuesOf(Reload(mine.TournamentId)); v.Name = "  ab  ";
        var r = await new TournamentSettingsService(_t.Uow).SaveSettingsAsync(mine.TournamentId, v);
        Assert.Equal("Tên giải đấu phải từ 3 đến 200 ký tự.", r.FieldErrors!["Name"][0]);
    }

    // ===== Nhân bản giải (TournamentCloneService) =====

    private static CloneTournamentRequest Clone(string name) => new()
    {
        Name = name, RegOpenAt = DateTime.UtcNow.AddDays(2), RegCloseAt = DateTime.UtcNow.AddDays(6), StartAt = DateTime.UtcNow.AddDays(9)
    };

    [Fact]
    public async Task Clone_KeepingSourceName_Rejected_NewNameAccepted()
    {
        var source = Draft("Giải Gốc", status: "COMPLETED");
        var svc = new TournamentCloneService(_t.Uow);

        var same = await svc.CloneTournamentAsync(source.TournamentId, Clone("giải gốc"));
        Assert.Equal(TournamentNameRule.TakenMessage, same.FieldErrors!["Name"][0]);

        var ok = await svc.CloneTournamentAsync(source.TournamentId, Clone("  Giải Gốc   Mùa 2 "));
        Assert.True(ok.IsSuccess);
        Assert.Equal("Giải Gốc Mùa 2", Reload(ok.Data).Name);
        var twice = await svc.CloneTournamentAsync(source.TournamentId, Clone("Giải Gốc Mùa 2"));
        Assert.Equal(TournamentNameRule.TakenMessage, twice.FieldErrors!["Name"][0]);
    }

    // ===== Xuất bản (TournamentPublishService): dữ liệu trùng có từ trước luật =====

    [Fact]
    public async Task Publish_LegacyDuplicateName_BlockedUntilRenamed()
    {
        Draft("LMHT Cúp Tân Xuân 2027");
        var dup = Draft("LMHT Cúp Tân Xuân 2027");
        var publish = new TournamentPublishService(_t.Uow);

        var status = await publish.GetPublishStatusAsync(dup.TournamentId);
        Assert.False(status!.CanPublish);
        Assert.False(status.Checks.Single(c => c.Key == "NAME").IsOk);
        var r = await publish.PublishTournamentAsync(dup.TournamentId, _organizer.AccountId);
        Assert.False(r.IsSuccess);
        Assert.Contains(TournamentNameRule.TakenMessage, r.Message);

        var t = Reload(dup.TournamentId); t.Name = "LMHT Cúp Tân Xuân 2027 - Bảng B"; _t.Db.SaveChanges();
        Assert.True((await new TournamentPublishService(_t.Uow).PublishTournamentAsync(dup.TournamentId, _organizer.AccountId)).IsSuccess);
    }

    [Fact]
    public void Normalize_TrimsAndCollapsesWhitespace()
    {
        Assert.Equal("Giải A B", TournamentNameRule.Normalize("  Giải \t A   B \n"));
        Assert.Equal(string.Empty, TournamentNameRule.Normalize(null));
    }
}
