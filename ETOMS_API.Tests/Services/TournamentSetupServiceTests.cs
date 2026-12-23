using ETOMS_API.DTOs.TournamentSetup;
using ETOMS_API.Exceptions;
using ETOMS_API.Models;
using ETOMS_API.Services.Impl;
using ETOMS_API.Utils;

namespace ETOMS_API.Tests.Services;

// Unit test của TournamentSetupService — LUỒNG CHÍNH 1: trình tạo giải 6 bước (TOUR-01..07).
// Mỗi bước: một ca hợp lệ + từng ca không hợp lệ. Ca không hợp lệ kiểm đúng câu báo lỗi VÀ database không đổi
// (so ảnh chụp toàn bộ dữ liệu trước/sau lời gọi).
// Bối cảnh chung: một Ban tổ chức là Chủ nhiệm của một đơn vị đã duyệt, một tựa game đang hoạt động.
public class TournamentSetupServiceTests : IDisposable
{
    private readonly InMemoryDb _t = new();
    private readonly TournamentSetupService _svc;
    private readonly Game _game;
    private readonly Account _organizer;
    private readonly Organization _org;

    public TournamentSetupServiceTests()
    {
        _svc = new TournamentSetupService(_t.Db);
        _game = _t.Game(maxStarters: 5, maxSubs: 2);
        _organizer = _t.Player("Ban tổ chức Hòa Lạc", "ORGANIZER");
        _org = Organization("CLB Esports Hòa Lạc", _organizer, "CHAIR");
    }

    public void Dispose() => _t.Dispose();

    // ---------- Dữ liệu dựng sẵn ----------

    private int _orgId = 500;

    private Organization Organization(string name, Account member, string role, string orgStatus = "ACTIVE", string memberStatus = "ACTIVE")
    {
        var org = new Organization
        {
            OrganizationId = _orgId++, Name = name, OrganizationType = "CLUB", Status = orgStatus,
            CreatedByAccountId = member.AccountId, CreatedAt = DateTime.UtcNow
        };
        _t.Db.Organizations.Add(org);
        _t.Db.OrganizationMembers.Add(new OrganizationMember
        {
            OrganizationMemberId = _orgId++, OrganizationId = org.OrganizationId, AccountId = member.AccountId,
            Role = role, Status = memberStatus, InvitedAt = DateTime.UtcNow, JoinedAt = DateTime.UtcNow
        });
        _t.Db.SaveChanges();
        return org;
    }

    private Step1GeneralInfoDto Step1(string name = "Giải Kiểm Thử Mùa Đông", string format = "SINGLE_ELIMINATION",
        int? groups = null, int? advance = null, int? orgId = null, bool thirdPlace = true) => new()
    {
        Name = name, Description = "Giải dành cho sinh viên.", GameId = _game.GameId, Format = format,
        GroupCount = groups, AdvancingPerGroup = advance, OrganizationId = orgId ?? _org.OrganizationId,
        Location = "Trực tuyến", ContactInfo = "btc@hoalac.vn", HasThirdPlaceMatch = thirdPlace
    };

    private static Step2TimelineDto Step2(int maxTeams = 8, double openInHours = 1, double regHours = 48, double gapHours = 2, double lengthHours = 24)
    {
        var open = DateTime.UtcNow.AddHours(openInHours);
        var close = open.AddHours(regHours);
        var start = close.AddHours(gapHours);
        return new Step2TimelineDto
        {
            RegistrationOpenDate = open, RegistrationCloseDate = close,
            TournamentStartDate = start, TournamentEndDate = start.AddHours(lengthHours), MaxTeams = maxTeams
        };
    }

    private async Task<Tournament> DraftAsync(string format = "SINGLE_ELIMINATION", int? groups = null, int? advance = null, int maxTeams = 8)
    {
        var id = await _svc.CreateStep1GeneralInfoAsync(_organizer.AccountId, Step1(format: format, groups: groups, advance: advance));
        await _svc.UpdateStep2TimelineAsync(id, Step2(maxTeams));
        return Reload(id);
    }

    private Tournament Reload(int id) { _t.Forget(); return _t.Db.Tournaments.Single(x => x.TournamentId == id); }

    // Gọi một bước và khẳng định bị từ chối: đúng loại lỗi, câu báo chứa đoạn mong đợi, database không đổi.
    private async Task Rejected<TEx>(Func<Task> call, string expected) where TEx : AppException
    {
        var before = _t.Snapshot();
        var ex = await Assert.ThrowsAsync<TEx>(call);
        Assert.Contains(expected, ex.Message);
        Assert.Equal(before, _t.Snapshot());
    }

    private Task Rejected(Func<Task> call, string expected) => Rejected<BadRequestException>(call, expected);

    // ===== Bước 1: thông tin chung + thể thức (CreateStep1GeneralInfoAsync) =====

    [Fact]
    public async Task Step1_Valid_CreatesDraftUnderOrganization()
    {
        var id = await _svc.CreateStep1GeneralInfoAsync(_organizer.AccountId, Step1());
        var t = Reload(id);
        Assert.Equal("DRAFT", t.Status);
        Assert.Equal("Giải Kiểm Thử Mùa Đông", t.Name);
        Assert.Equal(_org.OrganizationId, t.OrganizationId);
        Assert.Equal("CLB Esports Hòa Lạc", t.OrganizingUnit);
        Assert.Equal(2, t.MaxSubstitutes);               // theo luật game: 2 dự bị
        Assert.Equal(1, t.StarterCount);                 // MinStarters của game
        Assert.True(t.IsOnline);
        Assert.True(t.HasThirdPlaceMatch);
    }

    [Theory]
    [InlineData("ab")]          // 2 ký tự: dưới mức tối thiểu
    [InlineData("   ab   ")]    // khoảng trắng không tính
    [InlineData("")]
    public async Task Step1_NameTooShort_Rejected(string name) =>
        await Rejected(() => _svc.CreateStep1GeneralInfoAsync(_organizer.AccountId, Step1(name: name)), "Tên giải đấu phải từ 3 đến 200 ký tự.");

    [Fact]
    public async Task Step1_NameTooLong_Rejected() =>
        await Rejected(() => _svc.CreateStep1GeneralInfoAsync(_organizer.AccountId, Step1(name: new string('A', 201))), "Tên giải đấu phải từ 3 đến 200 ký tự.");

    [Fact]
    public async Task Step1_NameExactly3And200_Accepted()
    {
        Assert.True(await _svc.CreateStep1GeneralInfoAsync(_organizer.AccountId, Step1(name: "ABC")) > 0);
        Assert.True(await _svc.CreateStep1GeneralInfoAsync(_organizer.AccountId, Step1(name: new string('B', 200))) > 0);
    }

    [Fact]
    public async Task Step1_UnknownFormat_Rejected() =>
        await Rejected(() => _svc.CreateStep1GeneralInfoAsync(_organizer.AccountId, Step1(format: "SWISS")), "Thể thức giải đấu không hợp lệ.");

    [Fact]
    public async Task Step1_GameMissingOrInactive_Rejected()
    {
        var dto = Step1(); dto.GameId = 99999;
        await Rejected(() => _svc.CreateStep1GeneralInfoAsync(_organizer.AccountId, dto), "Tựa game được chọn không tồn tại hoặc đã ngừng hoạt động.");
        var inactive = _t.Game(status: "INACTIVE");
        dto.GameId = inactive.GameId;
        await Rejected(() => _svc.CreateStep1GeneralInfoAsync(_organizer.AccountId, dto), "Tựa game được chọn không tồn tại hoặc đã ngừng hoạt động.");
    }

    [Theory]
    [InlineData(null, 2)]
    [InlineData(3, 2)]          // không phải lũy thừa của 2
    [InlineData(32, 1)]         // quá 16 bảng
    public async Task Step1_Hybrid_BadGroupCount_Rejected(int? groups, int advance) =>
        await Rejected(() => _svc.CreateStep1GeneralInfoAsync(_organizer.AccountId, Step1(format: "HYBRID", groups: groups, advance: advance)),
            "Số bảng đấu phải là lũy thừa của 2: 2, 4, 8 hoặc 16.");

    [Theory]
    [InlineData(0)]
    [InlineData(9)]
    public async Task Step1_Hybrid_BadAdvancing_Rejected(int advance) =>
        await Rejected(() => _svc.CreateStep1GeneralInfoAsync(_organizer.AccountId, Step1(format: "HYBRID", groups: 2, advance: advance)),
            "Số đội đi tiếp mỗi bảng phải từ 1 đến 8.");

    [Fact]
    public async Task Step1_Hybrid_NeedsMoreThan128Teams_Rejected() =>
        await Rejected(() => _svc.CreateStep1GeneralInfoAsync(_organizer.AccountId, Step1(format: "HYBRID", groups: 16, advance: 8)),
            "vượt mức tối đa 128 đội");

    [Theory]
    [InlineData(2, 1, 16)]      // mặc định 16 đội
    [InlineData(4, 4, 32)]      // 16 đội vào knockout -> cần 32
    [InlineData(16, 4, 128)]    // 64 vào knockout -> cần 128
    public async Task Step1_Hybrid_DefaultMaxTeamsIsSmallestValid(int groups, int advance, int expectedMaxTeams)
    {
        var id = await _svc.CreateStep1GeneralInfoAsync(_organizer.AccountId, Step1(format: "HYBRID", groups: groups, advance: advance));
        var t = Reload(id);
        Assert.Equal(expectedMaxTeams, t.MaxTeams);
        Assert.Equal(groups, t.GroupCount);
        Assert.Equal(advance, t.AdvancePerGroup);
    }

    [Fact]
    public async Task Step1_RoundRobin_OneGroup_NoThirdPlace()
    {
        var t = Reload(await _svc.CreateStep1GeneralInfoAsync(_organizer.AccountId, Step1(format: "ROUND_ROBIN", thirdPlace: true)));
        Assert.Equal(1, t.GroupCount);
        Assert.Null(t.AdvancePerGroup);
        Assert.False(t.HasThirdPlaceMatch);   // vòng tròn không có trận tranh hạng Ba
    }

    [Fact]
    public async Task Step1_DoubleElimination_NoThirdPlaceMatch()
    {
        var t = Reload(await _svc.CreateStep1GeneralInfoAsync(_organizer.AccountId, Step1(format: "DOUBLE_ELIMINATION", thirdPlace: true)));
        Assert.False(t.HasThirdPlaceMatch);
    }

    [Fact]
    public async Task Step1_OrganizerWithoutOrganization_Rejected()
    {
        var lone = _t.Player("Ban tổ chức chưa có đơn vị", "ORGANIZER");
        await Rejected(() => _svc.CreateStep1GeneralInfoAsync(lone.AccountId, Step1(orgId: _org.OrganizationId)),
            "Bạn chưa thuộc đơn vị tổ chức nào đã được duyệt");
    }

    [Fact]
    public async Task Step1_OrganizationPendingOrMemberRoleOnly_DoesNotCount()
    {
        var a = _t.Player("Thành viên chờ duyệt", "ORGANIZER");
        Organization("Đơn vị chờ duyệt", a, "CHAIR", orgStatus: "PENDING");
        await Rejected(() => _svc.CreateStep1GeneralInfoAsync(a.AccountId, Step1(orgId: null)), "Bạn chưa thuộc đơn vị tổ chức nào đã được duyệt");
        var b = _t.Player("Trọng tài của đơn vị", "ORGANIZER");
        Organization("Đơn vị có trọng tài", b, "REFEREE");
        await Rejected(() => _svc.CreateStep1GeneralInfoAsync(b.AccountId, Step1(orgId: null)), "Bạn chưa thuộc đơn vị tổ chức nào đã được duyệt");
    }

    [Fact]
    public async Task Step1_OrganizationOfSomeoneElse_Rejected()
    {
        var other = _t.Player("Ban tổ chức khác", "ORGANIZER");
        var otherOrg = Organization("CLB Khác", other, "CHAIR");
        await Rejected(() => _svc.CreateStep1GeneralInfoAsync(_organizer.AccountId, Step1(orgId: otherOrg.OrganizationId)),
            "Bạn chỉ chọn được đơn vị tổ chức đã duyệt mà bạn là chủ nhiệm hoặc người điều hành giải.");
    }

    [Fact]
    public async Task Step1_TwoOrganizationsNoneChosen_Rejected_OneOrganization_PickedAutomatically()
    {
        var dto = Step1(); dto.OrganizationId = null;
        var t = Reload(await _svc.CreateStep1GeneralInfoAsync(_organizer.AccountId, dto));
        Assert.Equal(_org.OrganizationId, t.OrganizationId);       // chỉ một đơn vị: tự chọn

        Organization("CLB Thứ Hai", _organizer, "TOURNAMENT_OPERATOR");
        dto.Name = "Giải Kiểm Thử Thứ Hai";
        await Rejected(() => _svc.CreateStep1GeneralInfoAsync(_organizer.AccountId, dto), "Hãy chọn đơn vị tổ chức đứng tên giải.");
    }

    [Fact]
    public async Task Step1_FieldLengthLimits_Rejected()
    {
        var dto = Step1(); dto.Description = new string('m', 4001);
        await Rejected(() => _svc.CreateStep1GeneralInfoAsync(_organizer.AccountId, dto), "Mô tả giải tối đa 4000 ký tự.");
        dto = Step1(); dto.Location = new string('k', 101);
        await Rejected(() => _svc.CreateStep1GeneralInfoAsync(_organizer.AccountId, dto), "Khu vực tối đa 100 ký tự.");
        dto = Step1(); dto.ContactInfo = new string('c', 301);
        await Rejected(() => _svc.CreateStep1GeneralInfoAsync(_organizer.AccountId, dto), "Thông tin liên hệ tối đa 300 ký tự.");
    }

    [Fact]
    public async Task Step1_ExternalBannerLinkIgnored_UploadedBannerKept()
    {
        var dto = Step1(); dto.BannerUrl = "https://trang-ngoai.example/anh.png";
        Assert.Null(Reload(await _svc.CreateStep1GeneralInfoAsync(_organizer.AccountId, dto)).BannerUrl);
        dto = Step1(name: "Giải Có Ảnh Bìa"); dto.BannerUrl = "/uploads/banners/a.png";
        Assert.Equal("/uploads/banners/a.png", Reload(await _svc.CreateStep1GeneralInfoAsync(_organizer.AccountId, dto)).BannerUrl);
    }

    // ===== Luật tên giải (23/12): duy nhất trong một tựa game — mọi BTC, cả bản nháp, không phân biệt hoa/thường =====

    [Theory]
    [InlineData("Giải Kiểm Thử Mùa Đông")]          // lưu lại y nguyên (trước 23/12 thì ghi đè bản nháp cũ)
    [InlineData("giải kiểm thử MÙA ĐÔNG")]          // khác hoa/thường
    [InlineData("  Giải   Kiểm Thử Mùa Đông  ")]    // khoảng trắng thừa
    public async Task Step1_SameNameSameGame_Rejected_OldDraftUntouched(string again)
    {
        var first = await _svc.CreateStep1GeneralInfoAsync(_organizer.AccountId, Step1());
        await Rejected<ConflictException>(() => _svc.CreateStep1GeneralInfoAsync(_organizer.AccountId, Step1(name: again, format: "DOUBLE_ELIMINATION")),
            TournamentNameRule.TakenMessage);
        Assert.Equal("SINGLE_ELIMINATION", Reload(first).Format);   // bản nháp cũ không bị ghi đè
    }

    [Fact]
    public async Task Step1_SameNameAsOtherOrganizersTournament_DraftOrPublished_Rejected()
    {
        var other = _t.Player("Ban tổ chức khác", "ORGANIZER");
        Organization("CLB Khác", other, "CHAIR");
        var dto = Step1(); dto.OrganizationId = null;
        var theirs = await _svc.CreateStep1GeneralInfoAsync(other.AccountId, dto);

        await Rejected<ConflictException>(() => _svc.CreateStep1GeneralInfoAsync(_organizer.AccountId, Step1()), TournamentNameRule.TakenMessage);
        var t = Reload(theirs); t.Status = "PUBLISHED"; _t.Db.SaveChanges();
        await Rejected<ConflictException>(() => _svc.CreateStep1GeneralInfoAsync(_organizer.AccountId, Step1()), TournamentNameRule.TakenMessage);
    }

    [Fact]
    public async Task Step1_SameNameOtherGameOrCancelledTournament_Allowed()
    {
        var first = await _svc.CreateStep1GeneralInfoAsync(_organizer.AccountId, Step1());
        var lol = _t.Game();
        var dto = Step1(); dto.GameId = lol.GameId;
        var otherGame = await _svc.CreateStep1GeneralInfoAsync(_organizer.AccountId, dto);   // cùng tên, khác game: được
        Assert.NotEqual(first, otherGame);

        var t = Reload(first); t.Status = "CANCELLED"; _t.Db.SaveChanges();                   // giải đã hủy không giữ tên
        var again = await _svc.CreateStep1GeneralInfoAsync(_organizer.AccountId, Step1());
        Assert.Equal(3, _t.Db.Tournaments.Count());
        Assert.Equal("Giải Kiểm Thử Mùa Đông", Reload(again).Name);
    }

    [Fact]
    public async Task Step1_NameWhitespaceCollapsed()
    {
        var id = await _svc.CreateStep1GeneralInfoAsync(_organizer.AccountId, Step1(name: "  Giải   Xuân  2027 "));
        Assert.Equal("Giải Xuân 2027", Reload(id).Name);
    }

    // ===== Bước 1 (quay lại sửa): UpdateStep1GeneralInfoAsync =====

    [Fact]
    public async Task UpdateStep1_PublishedTournament_Rejected()
    {
        var t = await DraftAsync(); t.Status = "PUBLISHED"; _t.Db.SaveChanges();
        await Rejected(() => _svc.UpdateStep1GeneralInfoAsync(t.TournamentId, _organizer.AccountId, Step1(name: "Tên mới")),
            "Giải đấu không tồn tại hoặc đã công bố");
    }

    [Fact]
    public async Task UpdateStep1_RaiseGroups_MaxTeamsRaisedAutomatically()
    {
        var t = await DraftAsync("HYBRID", groups: 2, advance: 1, maxTeams: 4);
        Assert.Equal(4, t.MaxTeams);
        await _svc.UpdateStep1GeneralInfoAsync(t.TournamentId, _organizer.AccountId, Step1(format: "HYBRID", groups: 4, advance: 2));
        Assert.Equal(16, Reload(t.TournamentId).MaxTeams);
    }

    [Fact]
    public async Task UpdateStep1_ChangeGame_ResetsLineupSizeToNewGame()
    {
        var t = await DraftAsync();
        var lol = _t.Game(maxStarters: 5, maxSubs: 3);
        lol.MinStarters = 5; _t.Db.SaveChanges();
        var dto = Step1(); dto.GameId = lol.GameId;
        await _svc.UpdateStep1GeneralInfoAsync(t.TournamentId, _organizer.AccountId, dto);
        var after = Reload(t.TournamentId);
        Assert.Equal(5, after.StarterCount);
        Assert.Equal(3, after.MaxSubstitutes);
    }

    [Fact]
    public async Task UpdateStep1_RenameToTakenName_Rejected_KeepingOwnName_Allowed()
    {
        var mine = await DraftAsync();
        await _svc.CreateStep1GeneralInfoAsync(_organizer.AccountId, Step1(name: "Giải Đã Có"));
        await Rejected<ConflictException>(() => _svc.UpdateStep1GeneralInfoAsync(mine.TournamentId, _organizer.AccountId, Step1(name: "GIẢI ĐÃ CÓ")),
            TournamentNameRule.TakenMessage);
        // Giữ tên của chính mình, chỉ đổi thể thức: không bị coi là trùng với chính nó.
        await _svc.UpdateStep1GeneralInfoAsync(mine.TournamentId, _organizer.AccountId, Step1(format: "ROUND_ROBIN"));
        Assert.Equal("ROUND_ROBIN", Reload(mine.TournamentId).Format);
    }

    [Fact]
    public async Task UpdateStep1_LegacyDuplicate_OtherFieldsStillEditable()
    {
        // Hai bản nháp trùng tên có từ trước luật 23/12 (như #272, #273): vẫn sửa được phần khác, không bị chặn.
        var a = await DraftAsync();
        var b = await _svc.CreateStep1GeneralInfoAsync(_organizer.AccountId, Step1(name: "Tạm"));
        var t = Reload(b); t.Name = a.Name; _t.Db.SaveChanges();
        await _svc.UpdateStep1GeneralInfoAsync(b, _organizer.AccountId, Step1(format: "DOUBLE_ELIMINATION"));
        Assert.Equal("DOUBLE_ELIMINATION", Reload(b).Format);
    }

    [Fact]
    public async Task UpdateStep1_ChangeGame_DropsRulesetOfOldGame_SameGameKeepsIt()
    {
        var t = await DraftAsync();
        _t.Db.GameRulesets.Add(new GameRuleset
        {
            GameRulesetId = 900, GameId = _game.GameId, Name = "Bộ luật game cũ", MinStarters = 1, MaxStarters = 5, MaxSubstitutes = 2,
            DefaultFormat = "SINGLE_ELIMINATION", AllowedEvidenceTypes = "IMAGE", MaxEvidenceFileSizeMb = 10, Status = "ACTIVE", CreatedAt = DateTime.UtcNow
        });
        _t.Db.TournamentRulesets.Add(new TournamentRuleset { TournamentId = t.TournamentId, GameRulesetId = 900, CreatedAt = DateTime.UtcNow });
        _t.Db.SaveChanges();

        await _svc.UpdateStep1GeneralInfoAsync(t.TournamentId, _organizer.AccountId, Step1(format: "DOUBLE_ELIMINATION"));
        Assert.True(_t.Db.TournamentRulesets.Any(x => x.TournamentId == t.TournamentId));   // cùng game: giữ bộ luật

        var lol = _t.Game();
        var dto = Step1(); dto.GameId = lol.GameId;
        await _svc.UpdateStep1GeneralInfoAsync(t.TournamentId, _organizer.AccountId, dto);
        _t.Forget();
        Assert.False(_t.Db.TournamentRulesets.Any(x => x.TournamentId == t.TournamentId));  // đổi game: gỡ bộ luật game cũ
    }

    // ===== Mở lại bản nháp trong trình tạo giải (GetDraftAsync) =====

    [Fact]
    public async Task GetDraft_ReturnsWhatWasSaved_PublishedConflict_MissingNotFound()
    {
        var t = await DraftAsync("HYBRID", groups: 2, advance: 2, maxTeams: 8);
        var d = await _svc.GetDraftAsync(t.TournamentId);
        Assert.Equal((t.Name, "HYBRID", (int?)2, (int?)2, 8, _game.GameId), (d.Name, d.Format, d.GroupCount, d.AdvancePerGroup, d.MaxTeams, d.GameId));
        Assert.Equal(t.RegCloseAt, d.RegCloseAt);

        t.Status = "PUBLISHED"; _t.Db.SaveChanges();
        await Assert.ThrowsAsync<ConflictException>(() => _svc.GetDraftAsync(t.TournamentId));
        await Assert.ThrowsAsync<NotFoundException>(() => _svc.GetDraftAsync(999_999));
    }

    // ===== Bước 2: thời gian + số đội (UpdateStep2TimelineAsync) =====

    [Fact]
    public async Task Step2_Valid_SavesTimelineAndSize()
    {
        var id = await _svc.CreateStep1GeneralInfoAsync(_organizer.AccountId, Step1());
        var dto = Step2(maxTeams: 32);
        await _svc.UpdateStep2TimelineAsync(id, dto);
        var t = Reload(id);
        Assert.Equal(32, t.MaxTeams);
        Assert.Equal(dto.RegistrationCloseDate.ToUniversalTime(), t.RegCloseAt, TimeSpan.FromSeconds(1));
        Assert.NotNull(t.EndAt);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(6)]
    [InlineData(12)]
    [InlineData(256)]
    [InlineData(0)]
    public async Task Step2_MaxTeamsNotPowerOfTwoBetween4And128_Rejected(int maxTeams)
    {
        var id = await _svc.CreateStep1GeneralInfoAsync(_organizer.AccountId, Step1());
        await Rejected(() => _svc.UpdateStep2TimelineAsync(id, Step2(maxTeams)), "Số đội tối đa phải là lũy thừa của 2, từ 4 đến 128");
    }

    [Fact]
    public async Task Step2_OpenInThePast_Rejected()
    {
        var id = await _svc.CreateStep1GeneralInfoAsync(_organizer.AccountId, Step1());
        await Rejected(() => _svc.UpdateStep2TimelineAsync(id, Step2(openInHours: -1)), "Thời gian mở đăng ký phải từ hiện tại trở đi");
    }

    [Fact]
    public async Task Step2_OpenFewMinutesAgo_AcceptedAsToleranceForSlowSave()
    {
        var id = await _svc.CreateStep1GeneralInfoAsync(_organizer.AccountId, Step1());
        await _svc.UpdateStep2TimelineAsync(id, Step2(openInHours: -3.0 / 60));   // 3 phút trước: vẫn nhận (cho lệch 5 phút)
    }

    [Theory]
    [InlineData(20, 2, 24, "kéo dài ít nhất 1 ngày")]                     // nhận đơn chỉ 20 giờ
    [InlineData(48, 0.5, 24, "Khai mạc phải sau đóng đăng ký ít nhất 1 giờ")]
    [InlineData(48, -1, 24, "Ngày khai mạc phải sau thời gian đóng đăng ký.")]
    [InlineData(48, 2, 0.5, "Giải phải kéo dài ít nhất 1 giờ")]
    [InlineData(48, 2, -1, "Ngày kết thúc phải sau ngày khai mạc.")]
    public async Task Step2_TimelineGapsTooShort_Rejected(double regHours, double gapHours, double lengthHours, string expected)
    {
        var id = await _svc.CreateStep1GeneralInfoAsync(_organizer.AccountId, Step1());
        await Rejected(() => _svc.UpdateStep2TimelineAsync(id, Step2(regHours: regHours, gapHours: gapHours, lengthHours: lengthHours)), expected);
    }

    [Theory]
    [InlineData(2, 2, 4, "4 đội vào knockout, quá nhiều so với 4 đội tham dự")]   // lỗi lúc bảo vệ 22/12
    [InlineData(4, 1, 4, "Với 4 bảng, mỗi bảng cần ít nhất 2 đội")]
    [InlineData(4, 2, 8, "8 đội vào knockout, quá nhiều so với 8 đội tham dự")]
    public async Task Step2_Hybrid_TooFewTeamsForGroups_Rejected(int groups, int advance, int maxTeams, string expected)
    {
        var id = await _svc.CreateStep1GeneralInfoAsync(_organizer.AccountId, Step1(format: "HYBRID", groups: groups, advance: advance));
        await Rejected(() => _svc.UpdateStep2TimelineAsync(id, Step2(maxTeams)), expected);
    }

    [Fact]
    public async Task Step2_Hybrid_ExactlyHalfAdvancing_Accepted()
    {
        var id = await _svc.CreateStep1GeneralInfoAsync(_organizer.AccountId, Step1(format: "HYBRID", groups: 2, advance: 2));
        await _svc.UpdateStep2TimelineAsync(id, Step2(8));   // 4 vào knockout = một nửa của 8
        Assert.Equal(8, Reload(id).MaxTeams);
    }

    [Fact]
    public async Task Step2_NotDraftOrMissing_Rejected()
    {
        await Rejected(() => _svc.UpdateStep2TimelineAsync(99999, Step2()), "Giải đấu không tồn tại hoặc không ở trạng thái nháp.");
        var t = await DraftAsync(); t.Status = "PUBLISHED"; _t.Db.SaveChanges();
        await Rejected(() => _svc.UpdateStep2TimelineAsync(t.TournamentId, Step2()), "Giải đấu không tồn tại hoặc không ở trạng thái nháp.");
    }

    // ===== Bước 3: số ván mỗi trận theo vòng (Get/UpdateStep3BoConfigAsync) =====

    [Fact]
    public async Task Step3_Board_8TeamsKnockout_3RoundsWithSuggestedBestOf()
    {
        var t = await DraftAsync(maxTeams: 8);
        var board = await _svc.GetStep3BoConfigAsync(t.TournamentId);
        Assert.Equal(8, board.KnockoutTeams);
        Assert.Equal([1, 3, 5], board.Rounds.Select(r => r.BestOf).ToArray());   // tứ kết BO1, bán kết BO3, chung kết BO5
    }

    [Fact]
    public async Task Step3_Board_HybridCountsOnlyKnockoutTeams_RoundRobinHasNone()
    {
        var hybrid = await DraftAsync("HYBRID", groups: 4, advance: 2, maxTeams: 16);
        Assert.Equal(8, (await _svc.GetStep3BoConfigAsync(hybrid.TournamentId)).KnockoutTeams);
        var rr = Reload(await _svc.CreateStep1GeneralInfoAsync(_organizer.AccountId, Step1(name: "Giải Vòng Tròn", format: "ROUND_ROBIN")));
        var board = await _svc.GetStep3BoConfigAsync(rr.TournamentId);
        Assert.Empty(board.Rounds);
        Assert.NotNull(board.Note);
    }

    [Fact]
    public async Task Step3_Board_MissingTournament_NotFound() =>
        await Assert.ThrowsAsync<NotFoundException>(() => _svc.GetStep3BoConfigAsync(99999));

    [Fact]
    public async Task Step3_Valid_SavesRoundsAndFinal()
    {
        var t = await DraftAsync(maxTeams: 8);
        await _svc.UpdateStep3BoConfigAsync(t.TournamentId, Bo((1, 1), (2, 3), (3, 7)));
        Assert.Equal("R1:1,R2:3,F:7", Reload(t.TournamentId).BestOfPerRound);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(0)]
    [InlineData(9)]
    public async Task Step3_BestOfNotOdd1To7_Rejected(int bestOf)
    {
        var t = await DraftAsync(maxTeams: 8);
        await Rejected(() => _svc.UpdateStep3BoConfigAsync(t.TournamentId, Bo((1, 1), (2, bestOf), (3, 5))),
            "Số ván mỗi trận (Best of) chỉ được là 1, 3, 5 hoặc 7.");
    }

    [Fact]
    public async Task Step3_MissingDuplicateOrUnknownRound_Rejected()
    {
        var t = await DraftAsync(maxTeams: 8);
        await Rejected(() => _svc.UpdateStep3BoConfigAsync(t.TournamentId, Bo((1, 1), (3, 5))), "Hãy chọn Best of cho đủ tất cả các vòng.");
        await Rejected(() => _svc.UpdateStep3BoConfigAsync(t.TournamentId, Bo((1, 1), (1, 3), (3, 5))), "bị khai báo hai lần");
        await Rejected(() => _svc.UpdateStep3BoConfigAsync(t.TournamentId, Bo((1, 1), (2, 3), (4, 5))), "Vòng 4 không có trong nhánh của giải");
        await Rejected(() => _svc.UpdateStep3BoConfigAsync(t.TournamentId, new Step3BoConfigDto { RoundConfigs = null! }), "Thiếu cấu hình Best of.");
    }

    [Fact]
    public async Task Step3_RoundRobin_ClearsBestOfPerRound()
    {
        var rr = Reload(await _svc.CreateStep1GeneralInfoAsync(_organizer.AccountId, Step1(format: "ROUND_ROBIN")));
        rr.BestOfPerRound = "F:5"; _t.Db.SaveChanges();
        await _svc.UpdateStep3BoConfigAsync(rr.TournamentId, Bo());
        Assert.Null(Reload(rr.TournamentId).BestOfPerRound);
    }

    // Lỗi bấm thử 22/12: 2 bảng × 2 (bán kết = R1) lưu "R1:3,F:5", quay lại đổi 4 bảng × 2 (tứ kết = R1) thì
    // tứ kết thành BO3 còn bán kết BO1. Đổi số vòng knockout phải xóa cấu hình cũ để bước 3 gợi ý lại.
    [Fact]
    public async Task Step3_KnockoutShapeChangedAtStep1_OldBestOfForgotten()
    {
        var t = await DraftAsync("HYBRID", groups: 2, advance: 2, maxTeams: 8);
        await _svc.UpdateStep3BoConfigAsync(t.TournamentId, Bo((1, 3), (2, 5)));
        Assert.Equal("R1:3,F:5", Reload(t.TournamentId).BestOfPerRound);

        await _svc.UpdateStep1GeneralInfoAsync(t.TournamentId, _organizer.AccountId, Step1(format: "HYBRID", groups: 4, advance: 2));

        Assert.Null(Reload(t.TournamentId).BestOfPerRound);
        var board = await _svc.GetStep3BoConfigAsync(t.TournamentId);
        Assert.Equal(new[] { 1, 3, 5 }, board.Rounds.Select(r => r.BestOf));   // tứ kết BO1, bán kết BO3, chung kết BO5
    }

    [Fact]
    public async Task Step3_KnockoutShapeChangedAtStep2_OldBestOfForgotten_SameShapeKept()
    {
        var t = await DraftAsync(maxTeams: 8);
        await _svc.UpdateStep3BoConfigAsync(t.TournamentId, Bo((1, 1), (2, 3), (3, 7)));

        await _svc.UpdateStep2TimelineAsync(t.TournamentId, Step2(maxTeams: 8, regHours: 72));   // chỉ đổi giờ
        Assert.Equal("R1:1,R2:3,F:7", Reload(t.TournamentId).BestOfPerRound);
        await _svc.UpdateStep1GeneralInfoAsync(t.TournamentId, _organizer.AccountId, Step1(name: "Giải Đổi Tên"));   // chỉ đổi tên
        Assert.Equal("R1:1,R2:3,F:7", Reload(t.TournamentId).BestOfPerRound);

        await _svc.UpdateStep2TimelineAsync(t.TournamentId, Step2(maxTeams: 16));   // 3 vòng → 4 vòng
        Assert.Null(Reload(t.TournamentId).BestOfPerRound);
    }

    private static Step3BoConfigDto Bo(params (int Round, int BestOf)[] rounds) => new()
    {
        RoundConfigs = rounds.Select(r => new RoundBoConfigDto { StageOrder = 1, RoundNo = r.Round, BestOf = r.BestOf }).ToList()
    };

    // ===== Bước 4: lệ phí + giải thưởng (UpdateStep4FinanceAsync) =====

    [Fact]
    public async Task Step4_FreeTournament_NoBankNoReceipt()
    {
        var t = await DraftAsync();
        await _svc.UpdateStep4FinanceAsync(t.TournamentId, new Step4FinanceDto { EntryFee = 0, PrizePoolDescription = "  Cúp và giấy khen  " });
        var after = Reload(t.TournamentId);
        Assert.Equal(0, after.EntryFee);
        Assert.Null(after.BankAccountInfo);
        Assert.False(after.RequirePaymentProof);
        Assert.Equal("Cúp và giấy khen", after.PrizeStructure);
    }

    [Fact]
    public async Task Step4_PaidTournament_BankStoredNormalized_ReceiptRequired()
    {
        var t = await DraftAsync();
        await _svc.UpdateStep4FinanceAsync(t.TournamentId, new Step4FinanceDto
            { EntryFee = 200_000, BankName = "BIDV", AccountNumber = "1234 5678 90", AccountName = "Nguyễn Văn Đức" });
        var after = Reload(t.TournamentId);
        Assert.Equal("BIDV | STK: 1234567890 | ChuTK: NGUYEN VAN DUC", after.BankAccountInfo);
        Assert.True(after.RequirePaymentProof);   // 19/12: có lệ phí thì bắt buộc biên lai
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(100_000_001)]
    public async Task Step4_FeeOutOfRange_Rejected(decimal fee)
    {
        var t = await DraftAsync();
        await Rejected(() => _svc.UpdateStep4FinanceAsync(t.TournamentId, new Step4FinanceDto { EntryFee = fee }),
            "Lệ phí tham gia phải từ 0 đến 100.000.000 VNĐ.");
    }

    [Theory]
    [InlineData("", "", "", "Giải có lệ phí phải nhập đủ ngân hàng")]
    [InlineData("BIDV", "", "NGUYEN VAN A", "Nhập đủ cả ngân hàng, số tài khoản và chủ tài khoản")]
    [InlineData("Ngân hàng lạ", "1234567890", "NGUYEN VAN A", "Vui lòng chọn ngân hàng trong danh sách.")]
    [InlineData("BIDV", "12345", "NGUYEN VAN A", "Số tài khoản chỉ gồm chữ số, dài 6–20 số.")]
    [InlineData("BIDV", "12345abc90", "NGUYEN VAN A", "Số tài khoản chỉ gồm chữ số, dài 6–20 số.")]
    [InlineData("BIDV", "1234567890", "A", "Tên chủ tài khoản chỉ gồm chữ cái và khoảng trắng")]
    [InlineData("BIDV", "1234567890", "NGUYEN VAN 9", "Tên chủ tài khoản chỉ gồm chữ cái và khoảng trắng")]
    public async Task Step4_PaidTournament_BadBankInfo_Rejected(string bank, string number, string holder, string expected)
    {
        var t = await DraftAsync();
        await Rejected(() => _svc.UpdateStep4FinanceAsync(t.TournamentId, new Step4FinanceDto
            { EntryFee = 50_000, BankName = bank, AccountNumber = number, AccountName = holder }), expected);
    }

    [Fact]
    public async Task Step4_PrizeTooLongOrNotDraft_Rejected()
    {
        var t = await DraftAsync();
        await Rejected(() => _svc.UpdateStep4FinanceAsync(t.TournamentId, new Step4FinanceDto { PrizePoolDescription = new string('p', 20001) }),
            "Cơ cấu giải thưởng tối đa 20000 ký tự.");
        t = Reload(t.TournamentId); t.Status = "PUBLISHED"; _t.Db.SaveChanges();
        await Rejected(() => _svc.UpdateStep4FinanceAsync(t.TournamentId, new Step4FinanceDto()), "Giải đấu không ở trạng thái hợp lệ.");
    }

    // ===== Bước 6: yêu cầu hồ sơ (SaveStep6RequirementsAsync) — giải vẫn là Bản nháp =====

    [Fact]
    public async Task Step6_SavesRequirements_StaysDraft_ReceiptFollowsFee()
    {
        var t = await DraftAsync();
        await _svc.SaveStep6RequirementsAsync(t.TournamentId, new Step5RequirementDto
            { RequireStudentCard = true, RequireIgnVerify = false, RequirePaymentBill = true });
        var after = Reload(t.TournamentId);
        Assert.Equal("DRAFT", after.Status);
        Assert.True(after.RequireIdentityDocument);
        Assert.False(after.RequireInGameName);
        Assert.False(after.RequirePaymentProof);   // miễn phí: không bắt biên lai dù ô gửi lên là true
    }

    [Fact]
    public async Task Step6_AlreadyPublished_Conflict()
    {
        var t = await DraftAsync(); t.Status = "PUBLISHED"; _t.Db.SaveChanges();
        await Rejected<ConflictException>(() => _svc.SaveStep6RequirementsAsync(t.TournamentId, new Step5RequirementDto()),
            "Giải đấu không tồn tại hoặc đã được công bố.");
    }

    // ===== Quyền và ảnh bìa =====

    [Fact]
    public async Task CanManage_CreatorOrAdminOnly()
    {
        var t = await DraftAsync();
        var admin = _t.Player("Quản trị", "ADMIN");
        var stranger = _t.Player("Ban tổ chức khác", "ORGANIZER");
        Assert.True(await _svc.CanManageAsync(t.TournamentId, _organizer.AccountId));
        Assert.True(await _svc.CanManageAsync(t.TournamentId, admin.AccountId));
        Assert.False(await _svc.CanManageAsync(t.TournamentId, stranger.AccountId));
        Assert.Null(await _svc.CanManageAsync(99999, _organizer.AccountId));
    }

    [Fact]
    public async Task IsOrganizerOrAdmin_PlayerIsNot()
    {
        Assert.True(await _svc.IsOrganizerOrAdminAsync(_organizer.AccountId));
        Assert.False(await _svc.IsOrganizerOrAdminAsync(_t.Player("Tuyển thủ").AccountId));
        Assert.False(await _svc.IsOrganizerOrAdminAsync(99999));
    }

    [Fact]
    public async Task SetBanner_FinishedOrCancelledTournament_Refused()
    {
        var t = await DraftAsync();
        Assert.True(await _svc.SetBannerAsync(t.TournamentId, "/uploads/banners/x.png"));
        t = Reload(t.TournamentId); t.Status = "CANCELLED"; _t.Db.SaveChanges();
        Assert.False(await _svc.SetBannerAsync(t.TournamentId, "/uploads/banners/y.png"));
        Assert.Equal("/uploads/banners/x.png", Reload(t.TournamentId).BannerUrl);
    }
}
