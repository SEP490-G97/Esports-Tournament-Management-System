using ETOMS_API.DTOs.Recruitment;
using ETOMS_API.Exceptions;
using ETOMS_API.Models;
using ETOMS_API.Services.Impl;
using Microsoft.EntityFrameworkCore;

namespace ETOMS_API.Tests.Services;

// Unit test RecruitmentService — phần dính tới luồng chính 2 (mời / nhận người vào đội):
// duyệt đơn ứng tuyển (FA-05), mời tuyển thủ tự do (FA-06), đăng tin tuyển người (FA-01).
public class RecruitmentServiceTests : IDisposable
{
    private readonly InMemoryDb _t = new();
    private readonly RecruitmentService _svc;

    public RecruitmentServiceTests() => _svc = new RecruitmentService(_t.Db);

    public void Dispose() => _t.Dispose();

    private static ReviewApplicationDto Accept(bool yes) => new() { IsAccepted = yes };

    [Fact]
    public async Task ReviewApplication_Accept_ApplicantBecomesActiveMember()
    {
        var game = _t.Game(); var cap = _t.Player("Đội trưởng"); var team = _t.Team(game, cap);
        var p = _t.Player("Người ứng tuyển");
        var app = _t.Member(team, p, "STARTER", status: "PENDING", direction: "APPLIED");

        Assert.True(await _svc.ReviewApplicationAsync(cap.AccountId, app.TeamMemberId, Accept(true)));

        _t.Forget();
        var m = await _t.Db.TeamMembers.SingleAsync(x => x.TeamMemberId == app.TeamMemberId);
        Assert.Equal(("ACTIVE", "STARTER"), (m.Status, m.Slot));
    }

    // Duyệt người cuối cùng: tin tuyển đóng, các đơn / lời mời còn chờ thành REJECTED — trước 22/12 bị XÓA hẳn khỏi DB
    // (mất lịch sử, khác hẳn trang Đội hình).
    [Fact]
    public async Task ReviewApplication_AcceptLastSlot_PostClosedOthersRejectedNotDeleted()
    {
        var game = _t.Game(maxStarters: 2, maxSubs: 0); var cap = _t.Player("Đội trưởng"); var team = _t.Team(game, cap);
        _t.Db.RecruitmentPosts.Add(new RecruitmentPost
        {
            GameId = game.GameId, TeamId = team.TeamId, AuthorAccountId = cap.AccountId, PostType = "LOOKING_FOR_PLAYER",
            Title = "Tuyển chính thức", Status = "OPEN", CreatedAt = DateTime.UtcNow
        });
        _t.Db.SaveChanges();
        var app = _t.Member(team, _t.Player("Được duyệt"), "STARTER", status: "PENDING", direction: "APPLIED");
        _t.Member(team, _t.Player("Ứng tuyển khác"), "STARTER", status: "PENDING", direction: "APPLIED");
        _t.Member(team, _t.Player("Được mời"), "STARTER", status: "PENDING", direction: "INVITED");

        Assert.True(await _svc.ReviewApplicationAsync(cap.AccountId, app.TeamMemberId, Accept(true)));

        _t.Forget();
        Assert.Equal("CLOSED", (await _t.Db.RecruitmentPosts.SingleAsync(p => p.TeamId == team.TeamId)).Status);
        Assert.Equal(2, await _t.Db.TeamMembers.CountAsync(m => m.TeamId == team.TeamId && m.Status == "REJECTED"));
        Assert.Equal(0, await _t.Db.TeamMembers.CountAsync(m => m.TeamId == team.TeamId && m.Status == "PENDING"));
    }

    // Lỗi tìm được 22/12: đội trưởng gọi thẳng API duyệt đơn với mã của LỜI MỜI đội gửi là kéo được người vào đội
    // mà họ chưa đồng ý. Lời mời chỉ do chính tuyển thủ chấp nhận.
    [Fact]
    public async Task ReviewApplication_InvitationSentByTeam_NotFound_NoOneJoins()
    {
        var game = _t.Game(); var cap = _t.Player("Đội trưởng"); var team = _t.Team(game, cap);
        var inv = _t.Member(team, _t.Player("Người được mời"), "STARTER", status: "PENDING", direction: "INVITED");
        var before = _t.Snapshot();

        var ex = await Assert.ThrowsAsync<NotFoundException>(() => _svc.ReviewApplicationAsync(cap.AccountId, inv.TeamMemberId, Accept(true)));

        Assert.Equal("Yêu cầu ứng tuyển không tồn tại hoặc đã xử lý.", ex.Message);
        Assert.Equal(before, _t.Snapshot());
    }

    [Fact]
    public async Task ReviewApplication_Reject_RowKeptAsRejected()
    {
        var game = _t.Game(); var cap = _t.Player("Đội trưởng"); var team = _t.Team(game, cap);
        var app = _t.Member(team, _t.Player("Người ứng tuyển"), "STARTER", status: "PENDING", direction: "APPLIED");

        Assert.True(await _svc.ReviewApplicationAsync(cap.AccountId, app.TeamMemberId, Accept(false)));

        _t.Forget();
        Assert.Equal("REJECTED", (await _t.Db.TeamMembers.SingleAsync(x => x.TeamMemberId == app.TeamMemberId)).Status);
    }

    [Fact]
    public async Task ReviewApplication_RosterLocked_Conflict()
    {
        var game = _t.Game(); var cap = _t.Player("Đội trưởng"); var team = _t.Team(game, cap);
        var app = _t.Member(team, _t.Player("Người ứng tuyển"), "STARTER", status: "PENDING", direction: "APPLIED");
        _t.RegisterIn(team, "ONGOING");
        var before = _t.Snapshot();

        var ex = await Assert.ThrowsAsync<ConflictException>(() => _svc.ReviewApplicationAsync(cap.AccountId, app.TeamMemberId, Accept(true)));

        Assert.Equal("Đội hình đang bị khóa vì đội có giải đã chốt nhánh hoặc đang thi đấu.", ex.Message);
        Assert.Equal(before, _t.Snapshot());
    }

    [Fact]
    public async Task ReviewApplication_ApplicantAlreadyInOtherTeam_Conflict()
    {
        var game = _t.Game(); var cap = _t.Player("Đội trưởng"); var team = _t.Team(game, cap);
        var p = _t.Player("Người ứng tuyển");
        var app = _t.Member(team, p, "STARTER", status: "PENDING", direction: "APPLIED");
        _t.Team(game, _t.Player("Đội trưởng khác"), starters: [p]);
        var before = _t.Snapshot();

        var ex = await Assert.ThrowsAsync<ConflictException>(() => _svc.ReviewApplicationAsync(cap.AccountId, app.TeamMemberId, Accept(true)));

        Assert.Equal("Không thể duyệt: người này đã thuộc một đội khác trong tựa game.", ex.Message);
        Assert.Equal(before, _t.Snapshot());
    }

    [Fact]
    public async Task ReviewApplication_NotCaptain_Forbidden()
    {
        var game = _t.Game(); var team = _t.Team(game, _t.Player("Đội trưởng"));
        var app = _t.Member(team, _t.Player("Người ứng tuyển"), "STARTER", status: "PENDING", direction: "APPLIED");
        await Assert.ThrowsAsync<ForbiddenException>(() => _svc.ReviewApplicationAsync(_t.Player("Người lạ").AccountId, app.TeamMemberId, Accept(true)));
    }

    [Fact]
    public async Task InviteFreeAgent_DisbandedTeam_Conflict()
    {
        var game = _t.Game(); var cap = _t.Player("Đội trưởng"); var team = _t.Team(game, cap, status: "DISBANDED");
        var p = _t.Player("Tuyển thủ tự do");
        var before = _t.Snapshot();
        var ex = await Assert.ThrowsAsync<ConflictException>(() => _svc.InviteFreeAgentAsync(cap.AccountId,
            new InviteFreeAgentDto { TeamId = team.TeamId, PlayerAccountId = p.AccountId }));
        Assert.Equal("Đội đã giải tán, không mời thêm được.", ex.Message);
        Assert.Equal(before, _t.Snapshot());
    }

    [Fact]
    public async Task InviteFreeAgent_Valid_PendingInvitationAndNotification()
    {
        var game = _t.Game(); var cap = _t.Player("Đội trưởng"); var team = _t.Team(game, cap);
        var p = _t.Player("Tuyển thủ tự do");

        Assert.True(await _svc.InviteFreeAgentAsync(cap.AccountId, new InviteFreeAgentDto { TeamId = team.TeamId, PlayerAccountId = p.AccountId }));

        _t.Forget();
        var inv = await _t.Db.TeamMembers.SingleAsync(m => m.TeamId == team.TeamId && m.AccountId == p.AccountId);
        Assert.Equal(("PENDING", "INVITED"), (inv.Status, inv.Direction));
        // Link tới mục Lời mời của tuyển thủ (không phải trang mã mời của đội trưởng).
        Assert.True(await _t.Db.Notifications.AnyAsync(n => n.AccountId == p.AccountId && n.LinkUrl == "/team/mine.html#invitations"));
        // Mời lần hai khi lời mời cũ còn chờ thì báo trùng.
        await Assert.ThrowsAsync<ConflictException>(() => _svc.InviteFreeAgentAsync(cap.AccountId,
            new InviteFreeAgentDto { TeamId = team.TeamId, PlayerAccountId = p.AccountId }));
    }

    // ===== ApplyToLFPAsync =====

    private RecruitmentPost OpenPost(Game game, Team team, Account cap)
    {
        var post = new RecruitmentPost
        {
            GameId = game.GameId, TeamId = team.TeamId, AuthorAccountId = cap.AccountId, PostType = "LOOKING_FOR_PLAYER",
            Title = "Tuyển dự bị", Status = "OPEN", CreatedAt = DateTime.UtcNow
        };
        _t.Db.RecruitmentPosts.Add(post);
        _t.Db.SaveChanges();
        return post;
    }

    // Bấm thử 22/12: lời nhắn gõ ở hộp "Ứng tuyển vào đội" không được lưu, đội trưởng không đọc được.
    [Fact]
    public async Task Apply_MessageSavedTrimmed_BlankMessageStoredAsNull()
    {
        var game = _t.Game(); var cap = _t.Player("Đội trưởng"); var team = _t.Team(game, cap);
        var post = OpenPost(game, team, cap);
        var a = _t.Player("Có lời nhắn"); var b = _t.Player("Không lời nhắn");

        Assert.True(await _svc.ApplyToLFPAsync(a.AccountId, new ApplyLFPPostDto { PostId = post.RecruitmentPostId, Message = "  Rảnh tối thứ 3, 5.  " }));
        Assert.True(await _svc.ApplyToLFPAsync(b.AccountId, new ApplyLFPPostDto { PostId = post.RecruitmentPostId, Message = "   " }));

        _t.Forget();
        Assert.Equal("Rảnh tối thứ 3, 5.", (await _t.Db.TeamMembers.SingleAsync(m => m.AccountId == a.AccountId)).Message);
        Assert.Null((await _t.Db.TeamMembers.SingleAsync(m => m.AccountId == b.AccountId)).Message);
    }

    // Người từng bị loại (dòng REMOVED cũ) vẫn ứng tuyển lại được; đơn còn chờ thì không nộp trùng (BR-FA-01).
    [Fact]
    public async Task Apply_AfterBeingRemoved_Allowed_SecondPendingRejected()
    {
        var game = _t.Game(); var cap = _t.Player("Đội trưởng"); var team = _t.Team(game, cap);
        var post = OpenPost(game, team, cap);
        var p = _t.Player("Từng bị loại");
        _t.Member(team, p, "SUBSTITUTE", status: "REMOVED", direction: "APPLIED");

        Assert.True(await _svc.ApplyToLFPAsync(p.AccountId, new ApplyLFPPostDto { PostId = post.RecruitmentPostId }));
        var ex = await Assert.ThrowsAsync<ConflictException>(() => _svc.ApplyToLFPAsync(p.AccountId, new ApplyLFPPostDto { PostId = post.RecruitmentPostId }));
        Assert.Equal("Bạn đã nộp đơn ứng tuyển vào đội này và đang chờ duyệt.", ex.Message);
    }

    [Fact]
    public async Task Apply_ClosedPost_NotFound()
    {
        var game = _t.Game(); var cap = _t.Player("Đội trưởng"); var team = _t.Team(game, cap);
        var post = OpenPost(game, team, cap);
        post.Status = "CLOSED"; _t.Db.SaveChanges();
        var p = _t.Player("Đến muộn");
        var before = _t.Snapshot();

        var ex = await Assert.ThrowsAsync<NotFoundException>(() => _svc.ApplyToLFPAsync(p.AccountId, new ApplyLFPPostDto { PostId = post.RecruitmentPostId }));

        Assert.Equal("Bài đăng tuyển không tồn tại hoặc đã đóng.", ex.Message);
        Assert.Equal(before, _t.Snapshot());
    }
}
