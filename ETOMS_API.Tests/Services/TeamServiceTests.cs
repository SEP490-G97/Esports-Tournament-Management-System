using ETOMS_API.DTOs.Team;
using ETOMS_API.Models;
using ETOMS_API.Services.Impl;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace ETOMS_API.Tests.Services;

// Unit test của TeamService (module TEAM): tạo đội, mã mời, gia nhập, đổi vị trí, loại, chuyển đội trưởng, rời và giải tán.
// Mỗi test dùng một database ảo trong bộ nhớ (InMemoryDb), luật game mặc định 3 chính thức + 1 dự bị như FC Online.
public class TeamServiceTests : IDisposable
{
    private readonly InMemoryDb _t = new();
    private readonly TeamService _svc;

    public TeamServiceTests() => _svc = new TeamService(_t.Uow, new MemoryCache(new MemoryCacheOptions()));

    public void Dispose() => _t.Dispose();

    private static CreateTeamRequest NewTeam(int gameId, string name = "Hòa Lạc FC", string tag = "HLFC") => new() { Name = name, Tag = tag, GameId = gameId };

    // ===== Bổ sung 22/12: các lỗi tìm được khi bấm thử luồng 2 và các nhánh sai còn thiếu test =====

    [Fact]
    public async Task CreateTeam_NameOneCharAfterTrim_Rejected()
    {
        var game = _t.Game(); var cap = _t.Player("Nguyễn Văn A");
        var before = _t.Snapshot();
        var r = await _svc.CreateTeamAsync(NewTeam(game.GameId, "a "), cap.AccountId);   // DTO cho qua: dài 2 ký tự
        Assert.Equal(before, _t.Snapshot());
        Assert.Equal("Tên đội phải từ 2 đến 150 ký tự.", r.Message);
    }

    [Fact]
    public async Task GenerateInvite_DisbandedTeam_Rejected()
    {
        var game = _t.Game(); var cap = _t.Player("Đội trưởng"); var team = _t.Team(game, cap, status: "DISBANDED");
        var before = _t.Snapshot();
        var r = await _svc.GenerateInviteAsync(team.TeamId, cap.AccountId, new CreateInviteRequest());
        Assert.Equal(before, _t.Snapshot());
        Assert.Equal("Đội đã giải tán, không tạo được mã mời.", r.Message);
    }

    [Fact]
    public async Task RevokeInvite_CodeCleared_JoinWithOldCodeFails()
    {
        var game = _t.Game(); var cap = _t.Player("Đội trưởng"); var team = _t.Team(game, cap);
        var code = (await _svc.GenerateInviteAsync(team.TeamId, cap.AccountId, new CreateInviteRequest())).Data!;
        Assert.Equal("Chỉ đội trưởng được thu hồi mã.", (await _svc.RevokeInviteAsync(team.TeamId, _t.Player("Người lạ").AccountId)).Message);

        Assert.Equal("Đã thu hồi mã mời.", (await _svc.RevokeInviteAsync(team.TeamId, cap.AccountId)).Message);
        var r = await _svc.JoinByCodeAsync(code, _t.Player("Người muốn vào").AccountId);
        Assert.Equal("Mã mời không tồn tại hoặc đã bị thu hồi.", r.Message);
    }

    [Fact]
    public async Task JoinByCode_AlreadyInThisTeam_Rejected()
    {
        var game = _t.Game(); var cap = _t.Player("Đội trưởng"); var b = _t.Player("B");
        var team = _t.Team(game, cap, starters: [b]);
        var code = (await _svc.GenerateInviteAsync(team.TeamId, cap.AccountId, new CreateInviteRequest())).Data!;
        var r = await _svc.JoinByCodeAsync(" " + code.ToLowerInvariant() + " ", b.AccountId);   // gõ chữ thường, thừa dấu cách
        Assert.Equal("Bạn đã ở trong đội này.", r.Message);
    }

    [Fact]
    public async Task JoinByCode_StartersFull_JoinsAsSubstitute()
    {
        var game = _t.Game(maxStarters: 2, maxSubs: 1); var cap = _t.Player("Đội trưởng");
        var team = _t.Team(game, cap, starters: [_t.Player("B")]);
        var code = (await _svc.GenerateInviteAsync(team.TeamId, cap.AccountId, new CreateInviteRequest())).Data!;
        var p = _t.Player("Người mới");
        Assert.True((await _svc.JoinByCodeAsync(code, p.AccountId)).IsSuccess);
        _t.Forget();
        Assert.Equal("SUBSTITUTE", (await _t.Db.TeamMembers.SingleAsync(m => m.TeamId == team.TeamId && m.AccountId == p.AccountId)).Slot);
    }

    [Fact]
    public async Task RespondInvitation_TeamFull_Rejected()
    {
        var game = _t.Game(maxStarters: 2, maxSubs: 0); var cap = _t.Player("Đội trưởng");
        var team = _t.Team(game, cap, starters: [_t.Player("B")]);
        var p = _t.Player("Người được mời");
        var inv = _t.Member(team, p, "STARTER", status: "PENDING", direction: "INVITED");
        var before = _t.Snapshot();
        var r = await _svc.RespondInvitationAsync(inv.TeamMemberId, p.AccountId, accept: true);
        Assert.Equal(before, _t.Snapshot());
        Assert.Equal("Đội đã đủ quân số theo luật của tựa game.", r.Message);
    }

    [Fact]
    public async Task RespondInvitation_AlreadyInOtherTeamOfGame_Rejected()
    {
        var game = _t.Game(); var team = _t.Team(game, _t.Player("Đội trưởng"));
        var p = _t.Player("Người được mời");
        _t.Team(game, _t.Player("Đội trưởng khác"), starters: [p]);
        var inv = _t.Member(team, p, "STARTER", status: "PENDING", direction: "INVITED");
        var before = _t.Snapshot();
        var r = await _svc.RespondInvitationAsync(inv.TeamMemberId, p.AccountId, accept: true);
        Assert.Equal(before, _t.Snapshot());
        Assert.Equal("Bạn đã thuộc một đội khác của tựa game này. Rời đội đó trước khi nhận lời mời.", r.Message);
    }

    [Fact]
    public async Task ApproveMember_TeamFull_Rejected()
    {
        var game = _t.Game(maxStarters: 2, maxSubs: 0); var cap = _t.Player("Đội trưởng");
        var team = _t.Team(game, cap, starters: [_t.Player("B")]);
        var p = _t.Player("Người ứng tuyển");
        _t.Member(team, p, "STARTER", status: "PENDING", direction: "APPLIED");
        var before = _t.Snapshot();
        var r = await _svc.ApproveMemberAsync(team.TeamId, p.AccountId, cap.AccountId);
        Assert.Equal(before, _t.Snapshot());
        Assert.Equal("Đội đã đủ quân số theo luật, không thể duyệt thêm.", r.Message);
    }

    [Fact]
    public async Task RejectMember_InvitationCancelled_ApplicationRejected()
    {
        var game = _t.Game(); var cap = _t.Player("Đội trưởng"); var team = _t.Team(game, cap);
        var invited = _t.Player("Được mời"); var applied = _t.Player("Ứng tuyển");
        _t.Member(team, invited, "STARTER", status: "PENDING", direction: "INVITED");
        _t.Member(team, applied, "STARTER", status: "PENDING", direction: "APPLIED");

        Assert.Equal("Chỉ đội trưởng được từ chối đơn.", (await _svc.RejectMemberAsync(team.TeamId, invited.AccountId, applied.AccountId)).Message);
        Assert.Equal("Đã hủy lời mời.", (await _svc.RejectMemberAsync(team.TeamId, invited.AccountId, cap.AccountId)).Message);
        Assert.Equal("Đã từ chối đơn.", (await _svc.RejectMemberAsync(team.TeamId, applied.AccountId, cap.AccountId)).Message);
        _t.Forget();
        Assert.Equal(2, await _t.Db.TeamMembers.CountAsync(m => m.TeamId == team.TeamId && m.Status == "REJECTED"));
    }

    [Fact]
    public async Task LeaveAndTransfer_RosterLocked_Rejected()
    {
        var game = _t.Game(); var cap = _t.Player("Đội trưởng"); var b = _t.Player("B");
        var team = _t.Team(game, cap, starters: [b]);
        _t.RegisterIn(team, "ONGOING");
        var before = _t.Snapshot();
        Assert.Equal("Đội hình đang bị khóa vì đội có giải đã chốt nhánh hoặc đang thi đấu. Vui lòng liên hệ BTC/Trọng tài.",
            (await _svc.LeaveTeamAsync(team.TeamId, b.AccountId)).Message);
        Assert.Equal("Đội hình đang bị khóa vì đội có giải đã chốt nhánh hoặc đang thi đấu.",
            (await _svc.TransferCaptainAsync(team.TeamId, b.AccountId, cap.AccountId)).Message);
        Assert.Equal(before, _t.Snapshot());
    }

    // Trang Quản trị đội từng ghi "Có 1 đơn đang chờ duyệt — Xem & duyệt ngay" cho LỜI MỜI đội vừa gửi, trong khi đội
    // trưởng không duyệt thay được lời mời. Đếm riêng đơn ứng tuyển.
    [Fact]
    public async Task Dashboard_PendingSplitIntoApplicationsAndInvitations()
    {
        var game = _t.Game(); var cap = _t.Player("Đội trưởng"); var team = _t.Team(game, cap);
        _t.Member(team, _t.Player("Được mời 1"), "STARTER", status: "PENDING", direction: "INVITED");
        _t.Member(team, _t.Player("Được mời 2"), "STARTER", status: "PENDING", direction: "INVITED");
        _t.Member(team, _t.Player("Ứng tuyển"), "STARTER", status: "PENDING", direction: "APPLIED");

        var d = await _svc.GetDashboardAsync(team.TeamId);

        Assert.Equal((3, 1), (d!.PendingCount, d.PendingApplicationCount));
    }

    // Trước 22/12 giải tán đội để lại lời mời / đơn ứng tuyển PENDING và tin tuyển người OPEN — tuyển thủ thấy đơn
    // "đang chờ" một đội không còn tồn tại.
    [Fact]
    public async Task DisbandTeam_ClosesPendingInvitesApplicationsAndOpenPosts()
    {
        var game = _t.Game(); var cap = _t.Player("Đội trưởng"); var team = _t.Team(game, cap);
        _t.Member(team, _t.Player("Được mời"), "STARTER", status: "PENDING", direction: "INVITED");
        _t.Member(team, _t.Player("Ứng tuyển"), "STARTER", status: "PENDING", direction: "APPLIED");
        _t.Db.RecruitmentPosts.Add(new RecruitmentPost
        {
            GameId = game.GameId, TeamId = team.TeamId, AuthorAccountId = cap.AccountId, PostType = "LOOKING_FOR_PLAYER",
            Title = "Tuyển dự bị", Status = "OPEN", CreatedAt = DateTime.UtcNow
        });
        _t.Db.SaveChanges();

        Assert.True((await _svc.DisbandTeamAsync(team.TeamId, cap.AccountId)).IsSuccess);

        _t.Forget();
        Assert.Equal(0, await _t.Db.TeamMembers.CountAsync(m => m.TeamId == team.TeamId && (m.Status == "PENDING" || m.Status == "ACTIVE")));
        Assert.Equal("CLOSED", (await _t.Db.RecruitmentPosts.SingleAsync(p => p.TeamId == team.TeamId)).Status);
        Assert.Empty(await _svc.GetMyInvitationsAsync(cap.AccountId));
    }

    // Đội vừa đủ quân số qua bất kỳ đường nào (mã mời, nhận lời mời, duyệt ở trang Đội hình) thì tin tuyển đóng và các
    // lời mời / đơn còn chờ bị từ chối — bấm thử 22/12: đội 4/4 mà tin "Tuyển dự bị" vẫn mở, người khác vẫn ứng tuyển được.
    private RecruitmentPost OpenPost(Game game, Team team, Account author)
    {
        var post = new RecruitmentPost
        {
            GameId = game.GameId, TeamId = team.TeamId, AuthorAccountId = author.AccountId, PostType = "LOOKING_FOR_PLAYER",
            Title = "Tuyển dự bị", Status = "OPEN", CreatedAt = DateTime.UtcNow
        };
        _t.Db.RecruitmentPosts.Add(post);
        _t.Db.SaveChanges();
        return post;
    }

    private async Task AssertRecruitmentClosed(Team team)
    {
        _t.Forget();
        Assert.Equal("CLOSED", (await _t.Db.RecruitmentPosts.SingleAsync(p => p.TeamId == team.TeamId)).Status);
        Assert.Equal(0, await _t.Db.TeamMembers.CountAsync(m => m.TeamId == team.TeamId && m.Status == "PENDING"));
        Assert.Equal(2, await _t.Db.TeamMembers.CountAsync(m => m.TeamId == team.TeamId && m.Status == "REJECTED"));   // giữ dòng
    }

    [Fact]
    public async Task JoinByCode_LastSlot_ClosesPostAndRejectsPending()
    {
        var game = _t.Game(maxStarters: 2, maxSubs: 0); var cap = _t.Player("Đội trưởng"); var team = _t.Team(game, cap);
        OpenPost(game, team, cap);
        _t.Member(team, _t.Player("Được mời"), "STARTER", status: "PENDING", direction: "INVITED");
        _t.Member(team, _t.Player("Ứng tuyển"), "STARTER", status: "PENDING", direction: "APPLIED");
        var code = (await _svc.GenerateInviteAsync(team.TeamId, cap.AccountId, new CreateInviteRequest())).Data!;

        Assert.True((await _svc.JoinByCodeAsync(code, _t.Player("Người vào bằng mã").AccountId)).IsSuccess);

        await AssertRecruitmentClosed(team);
    }

    [Fact]
    public async Task RespondInvitation_LastSlot_ClosesPostAndRejectsPending()
    {
        var game = _t.Game(maxStarters: 2, maxSubs: 0); var cap = _t.Player("Đội trưởng"); var team = _t.Team(game, cap);
        OpenPost(game, team, cap);
        var p = _t.Player("Được mời trước");
        var inv = _t.Member(team, p, "STARTER", status: "PENDING", direction: "INVITED");
        _t.Member(team, _t.Player("Được mời sau"), "STARTER", status: "PENDING", direction: "INVITED");
        _t.Member(team, _t.Player("Ứng tuyển"), "STARTER", status: "PENDING", direction: "APPLIED");

        Assert.True((await _svc.RespondInvitationAsync(inv.TeamMemberId, p.AccountId, accept: true)).IsSuccess);

        await AssertRecruitmentClosed(team);
    }

    [Fact]
    public async Task ApproveMember_LastSlot_ClosesPostAndRejectsPending()
    {
        var game = _t.Game(maxStarters: 2, maxSubs: 0); var cap = _t.Player("Đội trưởng"); var team = _t.Team(game, cap);
        OpenPost(game, team, cap);
        var p = _t.Player("Ứng tuyển được duyệt");
        _t.Member(team, p, "STARTER", status: "PENDING", direction: "APPLIED");
        _t.Member(team, _t.Player("Ứng tuyển khác"), "STARTER", status: "PENDING", direction: "APPLIED");
        _t.Member(team, _t.Player("Được mời"), "STARTER", status: "PENDING", direction: "INVITED");

        Assert.True((await _svc.ApproveMemberAsync(team.TeamId, p.AccountId, cap.AccountId)).IsSuccess);

        await AssertRecruitmentClosed(team);
    }

    [Fact]
    public async Task JoinByCode_SlotsLeft_PostAndPendingKept()
    {
        var game = _t.Game(maxStarters: 3, maxSubs: 1); var cap = _t.Player("Đội trưởng"); var team = _t.Team(game, cap);
        OpenPost(game, team, cap);
        _t.Member(team, _t.Player("Ứng tuyển"), "STARTER", status: "PENDING", direction: "APPLIED");
        var code = (await _svc.GenerateInviteAsync(team.TeamId, cap.AccountId, new CreateInviteRequest())).Data!;

        Assert.True((await _svc.JoinByCodeAsync(code, _t.Player("Người vào bằng mã").AccountId)).IsSuccess);   // 2/4

        _t.Forget();
        Assert.Equal("OPEN", (await _t.Db.RecruitmentPosts.SingleAsync(p => p.TeamId == team.TeamId)).Status);
        Assert.Equal(1, await _t.Db.TeamMembers.CountAsync(m => m.TeamId == team.TeamId && m.Status == "PENDING"));
    }

    // ===== CreateTeamAsync =====

    [Fact]
    public async Task CreateTeam_ValidData_CaptainBecomesStarter()
    {
        var game = _t.Game(); var cap = _t.Player("Nguyễn Văn A");
        var r = await _svc.CreateTeamAsync(NewTeam(game.GameId, "  Hòa Lạc FC  ", " HLFC "), cap.AccountId);

        Assert.True(r.IsSuccess);
        Assert.Equal("Tạo đội thành công.", r.Message);
        _t.Forget();
        var team = await _t.Db.Teams.SingleAsync(x => x.TeamId == r.Data);
        Assert.Equal("Hòa Lạc FC", team.Name);
        Assert.Equal("HLFC", team.Tag);
        var m = await _t.Db.TeamMembers.SingleAsync(x => x.TeamId == r.Data);
        Assert.Equal((cap.AccountId, "STARTER", "ACTIVE"), (m.AccountId, m.Slot, m.Status));
    }

    [Theory]
    [InlineData("ORGANIZER")]
    [InlineData("ADMIN")]
    public async Task CreateTeam_NotPlayer_Forbidden(string role)
    {
        var game = _t.Game(); var who = _t.Player("Ban tổ chức", role);
        var before = _t.Snapshot();
        var r = await _svc.CreateTeamAsync(NewTeam(game.GameId), who.AccountId);
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì

        Assert.False(r.IsSuccess);
        Assert.Equal(403, r.StatusCode);
        Assert.Equal("Chỉ tài khoản tuyển thủ được tạo đội. Ban tổ chức và quản trị viên không tham gia thi đấu.", r.Message);
    }

    [Fact]
    public async Task CreateTeam_InactiveGame_Rejected()
    {
        var game = _t.Game(status: "INACTIVE"); var cap = _t.Player("Nguyễn Văn A");
        var before = _t.Snapshot();
        var r = await _svc.CreateTeamAsync(NewTeam(game.GameId), cap.AccountId);
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
        Assert.Equal("Tựa game không hợp lệ hoặc đã ngừng hoạt động.", r.Message);
    }

    [Fact]
    public async Task CreateTeam_DuplicateNameInSameGame_Rejected()
    {
        var game = _t.Game(); var other = _t.Team(game, _t.Player("Đội trưởng cũ"));
        var who = _t.Player("Nguyễn Văn A");
        var before = _t.Snapshot();
        var r = await _svc.CreateTeamAsync(NewTeam(game.GameId, other.Name, "NEW1"), who.AccountId);
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
        Assert.Equal("Tên đội đã tồn tại trong tựa game này, vui lòng chọn tên khác.", r.Message);
    }

    [Fact]
    public async Task CreateTeam_DuplicateTagInSameGame_Rejected()
    {
        var game = _t.Game(); var other = _t.Team(game, _t.Player("Đội trưởng cũ"));
        var who = _t.Player("Nguyễn Văn A");
        var before = _t.Snapshot();
        var r = await _svc.CreateTeamAsync(NewTeam(game.GameId, "Tên mới", other.Tag), who.AccountId);
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
        Assert.Equal("Thẻ đội đã tồn tại trong tựa game này, vui lòng chọn thẻ khác.", r.Message);
    }

    [Fact]
    public async Task CreateTeam_SameNameInOtherGame_Allowed()
    {
        var other = _t.Team(_t.Game(), _t.Player("Đội trưởng cũ"));
        var r = await _svc.CreateTeamAsync(NewTeam(_t.Game().GameId, other.Name, other.Tag), _t.Player("Nguyễn Văn A").AccountId);
        Assert.True(r.IsSuccess);
    }

    [Fact]
    public async Task CreateTeam_AlreadyInTeamOfSameGame_Rejected()
    {
        var game = _t.Game(); var cap = _t.Player("Nguyễn Văn A");
        _t.Team(game, _t.Player("Đội trưởng khác"), starters: [cap]);
        var before = _t.Snapshot();
        var r = await _svc.CreateTeamAsync(NewTeam(game.GameId), cap.AccountId);
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
        Assert.Equal("Bạn đã thuộc một đội trong tựa game này, không thể tạo thêm đội.", r.Message);
    }

    [Theory]
    [InlineData(500, true)]
    [InlineData(501, false)]
    public async Task CreateTeam_DescriptionLength(int length, bool ok)
    {
        var game = _t.Game(); var req = NewTeam(game.GameId); req.Description = new string('a', length);
        var who = _t.Player("Nguyễn Văn A");
        var before = _t.Snapshot();
        var r = await _svc.CreateTeamAsync(req, who.AccountId);
        if (!ok) Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
        Assert.Equal(ok, r.IsSuccess);
        if (!ok) Assert.Equal("Giới thiệu đội tối đa 500 ký tự.", r.Message);
    }

    [Fact]
    public async Task CreateTeam_InviteMaxPlayers_SendsInvitations()
    {
        // 3 chính thức + 1 dự bị = 4 người, đội trưởng chiếm 1 suất nên mời được tối đa 3 người.
        var game = _t.Game(); var cap = _t.Player("Nguyễn Văn A");
        var ids = new List<int> { _t.Player("B").AccountId, _t.Player("C").AccountId, _t.Player("D").AccountId };
        var req = NewTeam(game.GameId); req.InviteAccountIds = ids;
        var r = await _svc.CreateTeamAsync(req, cap.AccountId);

        Assert.True(r.IsSuccess);
        Assert.Equal("Tạo đội thành công. Đã gửi lời mời tới 3 tuyển thủ.", r.Message);
        _t.Forget();
        Assert.Equal(3, await _t.Db.TeamMembers.CountAsync(m => m.TeamId == r.Data && m.Status == "PENDING" && m.Direction == "INVITED"));
        Assert.Equal(3, await _t.Db.Notifications.CountAsync(n => ids.Contains(n.AccountId)));
    }

    [Fact]
    public async Task CreateTeam_TooManyInvites_Rejected()
    {
        var game = _t.Game(); var req = NewTeam(game.GameId);
        req.InviteAccountIds = [_t.Player("B").AccountId, _t.Player("C").AccountId, _t.Player("D").AccountId, _t.Player("E").AccountId];
        var who = _t.Player("Nguyễn Văn A");
        var before = _t.Snapshot();
        var r = await _svc.CreateTeamAsync(req, who.AccountId);
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
        Assert.Equal("Tựa game này mỗi đội tối đa 4 người, nên chỉ mời được tối đa 3 tuyển thủ.", r.Message);
    }

    [Fact]
    public async Task CreateTeam_InviteSelf_Rejected()
    {
        var game = _t.Game(); var cap = _t.Player("Nguyễn Văn A");
        var req = NewTeam(game.GameId); req.InviteAccountIds = [cap.AccountId];
        var before = _t.Snapshot();
        var r = await _svc.CreateTeamAsync(req, cap.AccountId);
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
        Assert.Equal("Không cần mời chính mình — bạn là đội trưởng.", r.Message);
    }

    [Fact]
    public async Task CreateTeam_InviteBannedPlayer_Rejected()
    {
        var game = _t.Game(); var req = NewTeam(game.GameId);
        req.InviteAccountIds = [_t.Player("Bị khóa", status: "BANNED").AccountId];
        var who = _t.Player("Nguyễn Văn A");
        var before = _t.Snapshot();
        var r = await _svc.CreateTeamAsync(req, who.AccountId);
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
        Assert.Equal("Có tuyển thủ được mời không tồn tại hoặc đang bị khóa.", r.Message);
        _t.Forget();
        Assert.Equal(0, await _t.Db.Teams.CountAsync());
    }

    // ===== GenerateInviteAsync / JoinByCodeAsync =====

    [Fact]
    public async Task GenerateInvite_Captain_Gets8CharCode()
    {
        var game = _t.Game(); var cap = _t.Player("Đội trưởng"); var team = _t.Team(game, cap);
        var r = await _svc.GenerateInviteAsync(team.TeamId, cap.AccountId, new CreateInviteRequest { ExpiresHours = 24 });

        Assert.True(r.IsSuccess);
        Assert.Matches("^[A-HJ-NP-Z2-9]{8}$", r.Data);
        _t.Forget();
        var saved = await _t.Db.Teams.SingleAsync(x => x.TeamId == team.TeamId);
        Assert.Equal(r.Data, saved.InviteCode);
        Assert.NotNull(saved.InviteExpiresAt);
    }

    [Fact]
    public async Task GenerateInvite_NotCaptain_Rejected()
    {
        var game = _t.Game(); var member = _t.Player("Thành viên"); var team = _t.Team(game, _t.Player("Đội trưởng"), starters: [member]);
        var before = _t.Snapshot();
        var r = await _svc.GenerateInviteAsync(team.TeamId, member.AccountId, new CreateInviteRequest());
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
        Assert.Equal("Chỉ đội trưởng được tạo mã mời.", r.Message);
    }

    [Theory]
    [InlineData(0, "STARTER")]     // còn 2 suất chính thức
    [InlineData(1, "STARTER")]     // còn đúng 1 suất chính thức
    [InlineData(2, "SUBSTITUTE")]  // hết suất chính thức, vào dự bị
    public async Task JoinByCode_PicksFreeSlot(int extraStarters, string expectedSlot)
    {
        var game = _t.Game(); var cap = _t.Player("Đội trưởng");
        var team = _t.Team(game, cap, starters: Enumerable.Range(0, extraStarters).Select(i => _t.Player("CT " + i)).ToArray());
        var code = (await _svc.GenerateInviteAsync(team.TeamId, cap.AccountId, new CreateInviteRequest())).Data!;
        var joiner = _t.Player("Người mới");

        var r = await _svc.JoinByCodeAsync(" " + code.ToLowerInvariant() + " ", joiner.AccountId);

        Assert.True(r.IsSuccess);
        Assert.Equal("Gia nhập đội thành công.", r.Message);
        _t.Forget();
        Assert.Equal(expectedSlot, (await _t.Db.TeamMembers.SingleAsync(m => m.AccountId == joiner.AccountId)).Slot);
    }

    [Fact]
    public async Task JoinByCode_TeamFull_Rejected()
    {
        var game = _t.Game(); var cap = _t.Player("Đội trưởng");
        var team = _t.Team(game, cap, starters: [_t.Player("B"), _t.Player("C")], subs: [_t.Player("D")]);
        var code = (await _svc.GenerateInviteAsync(team.TeamId, cap.AccountId, new CreateInviteRequest())).Data!;
        var who = _t.Player("Người thứ 5");
        var before = _t.Snapshot();
        var r = await _svc.JoinByCodeAsync(code, who.AccountId);
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
        Assert.Equal("Đội đã đủ quân số theo luật, không thể nhận thêm.", r.Message);
    }

    [Fact]
    public async Task JoinByCode_WrongCode_Rejected()
    {
        var who = _t.Player("Người mới");
        var before = _t.Snapshot();
        var r = await _svc.JoinByCodeAsync("ZZZZ9999", who.AccountId);
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
        Assert.Equal("Mã mời không tồn tại hoặc đã bị thu hồi.", r.Message);
    }

    [Fact]
    public async Task JoinByCode_ExpiredCode_Rejected()
    {
        var game = _t.Game(); var team = _t.Team(game, _t.Player("Đội trưởng"));
        team.InviteCode = "ABCD2345"; team.InviteExpiresAt = DateTime.UtcNow.AddMinutes(-1); _t.Db.SaveChanges();
        var who = _t.Player("Người mới");
        var before = _t.Snapshot();
        var r = await _svc.JoinByCodeAsync("ABCD2345", who.AccountId);
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
        Assert.Equal("Mã mời đã hết hạn.", r.Message);
    }

    [Fact]
    public async Task JoinByCode_RevokedCode_Rejected()
    {
        var game = _t.Game(); var cap = _t.Player("Đội trưởng"); var team = _t.Team(game, cap);
        var code = (await _svc.GenerateInviteAsync(team.TeamId, cap.AccountId, new CreateInviteRequest())).Data!;
        await _svc.RevokeInviteAsync(team.TeamId, cap.AccountId);
        var who = _t.Player("Người mới");
        var before = _t.Snapshot();
        var r = await _svc.JoinByCodeAsync(code, who.AccountId);
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
        Assert.Equal("Mã mời không tồn tại hoặc đã bị thu hồi.", r.Message);
    }

    [Fact]
    public async Task JoinByCode_AlreadyInOtherTeamOfGame_Rejected()
    {
        var game = _t.Game(); var p = _t.Player("Người chơi");
        _t.Team(game, _t.Player("Đội trưởng 1"), starters: [p]);
        var cap2 = _t.Player("Đội trưởng 2"); var team2 = _t.Team(game, cap2);
        var code = (await _svc.GenerateInviteAsync(team2.TeamId, cap2.AccountId, new CreateInviteRequest())).Data!;
        var before = _t.Snapshot();
        var r = await _svc.JoinByCodeAsync(code, p.AccountId);
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
        Assert.Equal("Bạn đã thuộc một đội khác trong tựa game này.", r.Message);
    }

    [Fact]
    public async Task JoinByCode_Organizer_Forbidden()
    {
        var who = _t.Player("Ban tổ chức", "ORGANIZER");
        var before = _t.Snapshot();
        var r = await _svc.JoinByCodeAsync("ABCD2345", who.AccountId);
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
        Assert.Equal(403, r.StatusCode);
        Assert.Equal("Chỉ tài khoản tuyển thủ được tham gia đội. Ban tổ chức và quản trị viên dùng tài khoản riêng, không có đội.", r.Message);
    }

    // ===== RespondInvitationAsync =====

    [Fact]
    public async Task RespondInvitation_Accept_BecomesActiveMember()
    {
        var game = _t.Game(); var cap = _t.Player("Đội trưởng"); var team = _t.Team(game, cap); var p = _t.Player("Người được mời");
        var inv = _t.Member(team, p, "STARTER", status: "PENDING", direction: "INVITED");

        var r = await _svc.RespondInvitationAsync(inv.TeamMemberId, p.AccountId, accept: true);

        Assert.True(r.IsSuccess);
        Assert.Equal($"Đã gia nhập đội {team.Name}.", r.Message);
        _t.Forget();
        Assert.Equal("ACTIVE", (await _t.Db.TeamMembers.SingleAsync(m => m.TeamMemberId == inv.TeamMemberId)).Status);
        Assert.True(await _t.Db.Notifications.AnyAsync(n => n.AccountId == cap.AccountId));
    }

    [Fact]
    public async Task RespondInvitation_Decline_Rejected()
    {
        var game = _t.Game(); var team = _t.Team(game, _t.Player("Đội trưởng")); var p = _t.Player("Người được mời");
        var inv = _t.Member(team, p, "STARTER", status: "PENDING", direction: "INVITED");
        var r = await _svc.RespondInvitationAsync(inv.TeamMemberId, p.AccountId, accept: false);
        Assert.Equal("Đã từ chối lời mời.", r.Message);
        _t.Forget();
        Assert.Equal("REJECTED", (await _t.Db.TeamMembers.SingleAsync(m => m.TeamMemberId == inv.TeamMemberId)).Status);
    }

    [Fact]
    public async Task RespondInvitation_RosterLocked_Rejected()
    {
        var game = _t.Game(); var team = _t.Team(game, _t.Player("Đội trưởng")); var p = _t.Player("Người được mời");
        var inv = _t.Member(team, p, "STARTER", status: "PENDING", direction: "INVITED");
        _t.RegisterIn(team, "ONGOING");
        var before = _t.Snapshot();
        var r = await _svc.RespondInvitationAsync(inv.TeamMemberId, p.AccountId, accept: true);
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
        Assert.Equal("Đội đang thi đấu nên tạm khóa đội hình, hãy chấp nhận sau khi giải kết thúc.", r.Message);
    }

    [Fact]
    public async Task RespondInvitation_OtherPersonsInvitation_NotFound()
    {
        var game = _t.Game(); var team = _t.Team(game, _t.Player("Đội trưởng"));
        var inv = _t.Member(team, _t.Player("Người được mời"), "STARTER", status: "PENDING", direction: "INVITED");
        var who = _t.Player("Người khác");
        var before = _t.Snapshot();
        var r = await _svc.RespondInvitationAsync(inv.TeamMemberId, who.AccountId, accept: true);
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
        Assert.Equal(404, r.StatusCode);
        Assert.Equal("Không tìm thấy lời mời hoặc lời mời đã được xử lý.", r.Message);
    }

    // ===== ChangeSlotAsync / SwapSlotsAsync =====

    [Fact]
    public async Task ChangeSlot_StarterToSubstitute_Saved()
    {
        var game = _t.Game(); var cap = _t.Player("Đội trưởng"); var b = _t.Player("B");
        var team = _t.Team(game, cap, starters: [b]);
        var r = await _svc.ChangeSlotAsync(team.TeamId, b.AccountId, "SUBSTITUTE", cap.AccountId);
        Assert.Equal("Đã cập nhật vị trí.", r.Message);
        _t.Forget();
        Assert.Equal("SUBSTITUTE", (await _t.Db.TeamMembers.SingleAsync(m => m.AccountId == b.AccountId)).Slot);
    }

    [Fact]
    public async Task ChangeSlot_NoStarterSlotLeft_Rejected()
    {
        var game = _t.Game(); var cap = _t.Player("Đội trưởng"); var d = _t.Player("D");
        var team = _t.Team(game, cap, starters: [_t.Player("B"), _t.Player("C")], subs: [d]);
        var before = _t.Snapshot();
        var r = await _svc.ChangeSlotAsync(team.TeamId, d.AccountId, "STARTER", cap.AccountId);
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
        Assert.Equal("Đã đủ 3 suất chính thức theo luật.", r.Message);
    }

    [Fact]
    public async Task ChangeSlot_Captain_Rejected()
    {
        var game = _t.Game(); var cap = _t.Player("Đội trưởng"); var team = _t.Team(game, cap);
        var before = _t.Snapshot();
        var r = await _svc.ChangeSlotAsync(team.TeamId, cap.AccountId, "SUBSTITUTE", cap.AccountId);
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
        Assert.Equal("Không thể đổi vị trí của đội trưởng.", r.Message);
    }

    [Fact]
    public async Task ChangeSlot_InvalidSlot_Rejected()
    {
        var before = _t.Snapshot();
        var r = await _svc.ChangeSlotAsync(1, 2, "CAPTAIN", 3);
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
        Assert.Equal("Vị trí không hợp lệ.", r.Message);
    }

    [Fact]
    public async Task SwapSlots_StarterAndSubstitute_Swapped()
    {
        var game = _t.Game(); var cap = _t.Player("Đội trưởng"); var b = _t.Player("B"); var d = _t.Player("D");
        var team = _t.Team(game, cap, starters: [b, _t.Player("C")], subs: [d]);
        var r = await _svc.SwapSlotsAsync(team.TeamId, b.AccountId, d.AccountId, cap.AccountId);
        Assert.Equal("Đã đổi chỗ chính thức và dự bị.", r.Message);
        _t.Forget();
        Assert.Equal("SUBSTITUTE", (await _t.Db.TeamMembers.SingleAsync(m => m.AccountId == b.AccountId)).Slot);
        Assert.Equal("STARTER", (await _t.Db.TeamMembers.SingleAsync(m => m.AccountId == d.AccountId)).Slot);
    }

    [Fact]
    public async Task SwapSlots_TwoStarters_Rejected()
    {
        var game = _t.Game(); var cap = _t.Player("Đội trưởng"); var b = _t.Player("B"); var c = _t.Player("C");
        var team = _t.Team(game, cap, starters: [b, c]);
        var before = _t.Snapshot();
        var r = await _svc.SwapSlotsAsync(team.TeamId, b.AccountId, c.AccountId, cap.AccountId);
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
        Assert.Equal("Cần chọn một tuyển thủ chính thức và một tuyển thủ dự bị để đổi chỗ.", r.Message);
    }

    // ===== KickMemberAsync =====

    [Fact]
    public async Task KickMember_Captain_RemovesMember()
    {
        var game = _t.Game(); var cap = _t.Player("Đội trưởng"); var b = _t.Player("B");
        var team = _t.Team(game, cap, starters: [b]);
        var r = await _svc.KickMemberAsync(team.TeamId, b.AccountId, cap.AccountId);
        Assert.Equal("Đã loại thành viên khỏi đội.", r.Message);
        _t.Forget();
        var m = await _t.Db.TeamMembers.SingleAsync(x => x.AccountId == b.AccountId);
        Assert.Equal("REMOVED", m.Status);
        Assert.NotNull(m.LeftAt);
    }

    [Fact]
    public async Task KickMember_NotCaptain_Rejected()
    {
        var game = _t.Game(); var b = _t.Player("B"); var c = _t.Player("C");
        var team = _t.Team(game, _t.Player("Đội trưởng"), starters: [b, c]);
        var before = _t.Snapshot();
        var r = await _svc.KickMemberAsync(team.TeamId, c.AccountId, b.AccountId);
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
        Assert.Equal("Chỉ đội trưởng được thao tác.", r.Message);
    }

    [Theory]
    [InlineData("ONGOING", false)]     // giải đang diễn ra
    [InlineData("PUBLISHED", true)]    // đã chốt nhánh, chưa bắt đầu
    public async Task KickMember_RosterLocked_Rejected(string tournamentStatus, bool bracketLocked)
    {
        var game = _t.Game(); var cap = _t.Player("Đội trưởng"); var b = _t.Player("B");
        var team = _t.Team(game, cap, starters: [b]);
        _t.RegisterIn(team, tournamentStatus, bracketLocked: bracketLocked);
        var before = _t.Snapshot();
        var r = await _svc.KickMemberAsync(team.TeamId, b.AccountId, cap.AccountId);
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
        Assert.Equal("Đội hình đang bị khóa vì đội có giải đã chốt nhánh hoặc đang thi đấu.", r.Message);
    }

    [Fact]
    public async Task KickMember_TournamentCompleted_NotLocked()
    {
        var game = _t.Game(); var cap = _t.Player("Đội trưởng"); var b = _t.Player("B");
        var team = _t.Team(game, cap, starters: [b]);
        _t.RegisterIn(team, "COMPLETED", bracketLocked: true);
        var r = await _svc.KickMemberAsync(team.TeamId, b.AccountId, cap.AccountId);
        Assert.True(r.IsSuccess);
    }

    // ===== ApproveMemberAsync =====

    [Fact]
    public async Task ApproveMember_Application_Joins()
    {
        var game = _t.Game(); var cap = _t.Player("Đội trưởng"); var team = _t.Team(game, cap); var p = _t.Player("Người xin vào");
        _t.Member(team, p, "STARTER", status: "PENDING", direction: "APPLIED");
        var r = await _svc.ApproveMemberAsync(team.TeamId, p.AccountId, cap.AccountId);
        Assert.Equal("Đã duyệt đơn, thành viên gia nhập đội.", r.Message);
    }

    [Fact]
    public async Task ApproveMember_InvitationSentByTeam_Rejected()
    {
        var game = _t.Game(); var cap = _t.Player("Đội trưởng"); var team = _t.Team(game, cap); var p = _t.Player("Người được mời");
        _t.Member(team, p, "STARTER", status: "PENDING", direction: "INVITED");
        var before = _t.Snapshot();
        var r = await _svc.ApproveMemberAsync(team.TeamId, p.AccountId, cap.AccountId);
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
        Assert.Equal("Đây là lời mời đội đã gửi, đang chờ tuyển thủ chấp nhận. Đội trưởng chỉ có thể hủy lời mời.", r.Message);
    }

    // ===== TransferCaptainAsync =====

    [Fact]
    public async Task TransferCaptain_ToStarter_NewCaptainNotified()
    {
        var game = _t.Game(); var cap = _t.Player("Đội trưởng"); var b = _t.Player("B");
        var team = _t.Team(game, cap, starters: [b]);
        var r = await _svc.TransferCaptainAsync(team.TeamId, b.AccountId, cap.AccountId);

        Assert.Equal("Đã chuyển quyền đội trưởng. Đội trưởng mới đã nhận thông báo.", r.Message);
        _t.Forget();
        Assert.Equal(b.AccountId, (await _t.Db.Teams.SingleAsync(x => x.TeamId == team.TeamId)).CaptainAccountId);
        Assert.True(await _t.Db.Notifications.AnyAsync(n => n.AccountId == b.AccountId && n.Title == "Bạn đã trở thành đội trưởng"));
    }

    [Fact]
    public async Task TransferCaptain_SubstituteWithFreeStarterSlot_MovedToStarter()
    {
        var game = _t.Game(); var cap = _t.Player("Đội trưởng"); var d = _t.Player("D");
        var team = _t.Team(game, cap, subs: [d]);
        var r = await _svc.TransferCaptainAsync(team.TeamId, d.AccountId, cap.AccountId);
        Assert.True(r.IsSuccess);
        _t.Forget();
        Assert.Equal("STARTER", (await _t.Db.TeamMembers.SingleAsync(m => m.AccountId == d.AccountId)).Slot);
    }

    [Fact]
    public async Task TransferCaptain_SubstituteButStartersFull_Rejected()
    {
        var game = _t.Game(); var cap = _t.Player("Đội trưởng"); var d = _t.Player("D");
        var team = _t.Team(game, cap, starters: [_t.Player("B"), _t.Player("C")], subs: [d]);
        var before = _t.Snapshot();
        var r = await _svc.TransferCaptainAsync(team.TeamId, d.AccountId, cap.AccountId);
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
        Assert.Equal("Đã đủ 3 suất chính thức theo luật — không thể đưa người nhận lên chính thức.", r.Message);
    }

    [Fact]
    public async Task TransferCaptain_ToNonMember_Rejected()
    {
        var game = _t.Game(); var cap = _t.Player("Đội trưởng"); var team = _t.Team(game, cap);
        var who = _t.Player("Người ngoài");
        var before = _t.Snapshot();
        var r = await _svc.TransferCaptainAsync(team.TeamId, who.AccountId, cap.AccountId);
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
        Assert.Equal("Người nhận phải là thành viên đang hoạt động của đội.", r.Message);
    }

    [Fact]
    public async Task TransferCaptain_ToSelf_Rejected()
    {
        var game = _t.Game(); var cap = _t.Player("Đội trưởng"); var team = _t.Team(game, cap);
        var before = _t.Snapshot();
        var r = await _svc.TransferCaptainAsync(team.TeamId, cap.AccountId, cap.AccountId);
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
        Assert.Equal("Người nhận phải khác đội trưởng hiện tại.", r.Message);
    }

    // ===== LeaveTeamAsync =====

    [Fact]
    public async Task LeaveTeam_Member_Left()
    {
        var game = _t.Game(); var b = _t.Player("B"); var team = _t.Team(game, _t.Player("Đội trưởng"), starters: [b]);
        var r = await _svc.LeaveTeamAsync(team.TeamId, b.AccountId);
        Assert.Equal("Bạn đã rời đội.", r.Message);
        _t.Forget();
        Assert.Equal("LEFT", (await _t.Db.TeamMembers.SingleAsync(m => m.AccountId == b.AccountId)).Status);
    }

    [Fact]
    public async Task LeaveTeam_Captain_MustTransferFirst()
    {
        var game = _t.Game(); var cap = _t.Player("Đội trưởng"); var team = _t.Team(game, cap);
        var before = _t.Snapshot();
        var r = await _svc.LeaveTeamAsync(team.TeamId, cap.AccountId);
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
        Assert.Equal("Đội trưởng phải chuyển quyền hoặc giải tán đội trước khi rời.", r.Message);
    }

    [Fact]
    public async Task LeaveTeam_NotMember_Rejected()
    {
        var game = _t.Game(); var team = _t.Team(game, _t.Player("Đội trưởng"));
        var who = _t.Player("Người ngoài");
        var before = _t.Snapshot();
        var r = await _svc.LeaveTeamAsync(team.TeamId, who.AccountId);
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
        Assert.Equal("Bạn không thuộc đội này.", r.Message);
    }

    // ===== DisbandTeamAsync =====

    [Fact]
    public async Task DisbandTeam_NoTournament_AllMembersLeft()
    {
        var game = _t.Game(); var cap = _t.Player("Đội trưởng");
        var team = _t.Team(game, cap, starters: [_t.Player("B")], subs: [_t.Player("D")]);
        var r = await _svc.DisbandTeamAsync(team.TeamId, cap.AccountId);

        Assert.Equal("Đã giải tán đội. Lịch sử thi đấu được giữ lại.", r.Message);
        _t.Forget();
        Assert.Equal("DISBANDED", (await _t.Db.Teams.SingleAsync(x => x.TeamId == team.TeamId)).Status);
        Assert.Equal(0, await _t.Db.TeamMembers.CountAsync(m => m.TeamId == team.TeamId && m.Status == "ACTIVE"));
    }

    [Theory]
    [InlineData("PUBLISHED", "PENDING")]
    [InlineData("PUBLISHED", "WAITLISTED")]
    [InlineData("ONGOING", "APPROVED")]
    public async Task DisbandTeam_InUnfinishedTournament_Rejected(string tournamentStatus, string registrationStatus)
    {
        var game = _t.Game(); var cap = _t.Player("Đội trưởng"); var team = _t.Team(game, cap);
        _t.RegisterIn(team, tournamentStatus, registrationStatus);
        var before = _t.Snapshot();
        var r = await _svc.DisbandTeamAsync(team.TeamId, cap.AccountId);
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
        Assert.Equal("Không thể giải tán: đội đang tham gia một giải chưa kết thúc.", r.Message);
    }

    [Fact]
    public async Task DisbandTeam_AlreadyDisbanded_Rejected()
    {
        var game = _t.Game(); var cap = _t.Player("Đội trưởng"); var team = _t.Team(game, cap, status: "DISBANDED");
        var before = _t.Snapshot();
        var r = await _svc.DisbandTeamAsync(team.TeamId, cap.AccountId);
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
        Assert.Equal("Đội đã được giải tán.", r.Message);
    }
}
