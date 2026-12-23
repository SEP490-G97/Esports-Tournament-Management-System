using ETOMS_API.DTOs.Result;
using ETOMS_API.Models;
using ETOMS_API.Services.Impl;
using ETOMS_API.Services.Interface;
using ETOMS_API.Utils;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ETOMS_API.Tests.Services;

// Unit test luồng chính 6 (báo cáo mù và VAR), phần sau khi tranh chấp đã mở: trọng tài / Ban tổ chức phán quyết
// (ForceUpdateAsync), đội khiếu nại (AppealAsync) và kết luận khiếu nại (DecideAppealAsync).
// Tranh chấp được tạo bằng đúng đường thật: hai đội trưởng nộp báo cáo lệch nhau (SubmitReportAsync), Ban tổ chức mở hồ sơ
// (GetDisputeDetailAsync chuyển sang Đang xem xét). Trận là Bán kết 1 (Đội A gặp Đội B, BO3) dẫn vào Chung kết.
// SQLite trong bộ nhớ; ResultService dùng dịch vụ thật cho tước quyền (MatchOpsService) và tính lại thứ hạng.
public class DisputeRulingTests : IDisposable
{
    private readonly InMemoryDb _t = new(sqlite: true);
    private readonly ResultService _svc;
    private readonly Account _organizer, _capA, _capB, _memberA;
    private readonly Team _a, _b;
    private readonly Tournament _tour;
    private readonly Match _semi, _final;
    private static readonly List<(string Url, string FileType, long? SizeBytes)> Evidence = [("/uploads/ket-qua.png", "IMAGE", 120_000)];
    private const string Reason = "Xem ảnh kết quả của hai đội, đội A thắng ván 3";

    public DisputeRulingTests()
    {
        var services = new ServiceCollection();
        ResultService? results = null;
        services.AddSingleton<ITournamentLifecycleService>(_ => new TournamentLifecycleService(_t.Uow, new GroupStandingService(_t.Uow)));
        services.AddSingleton<IMatchOpsService>(_ => new MatchOpsService(_t.Uow, results!, new DisciplineService(_t.Uow, results!)));
        results = new ResultService(_t.Uow, services.BuildServiceProvider());
        _svc = results;

        var game = _t.Game();
        _organizer = _t.Player("Ban tổ chức", "ORGANIZER");
        _capA = _t.Player("Đội trưởng A"); _capB = _t.Player("Đội trưởng B"); _memberA = _t.Player("Thành viên A");
        _a = _t.Team(game, _capA, starters: [_memberA]); _b = _t.Team(game, _capB);
        _tour = _t.Tournament(game.GameId, _organizer.AccountId, status: "ONGOING");
        var finalNode = _t.Node(_tour, round: 2, position: 1);
        _semi = _t.Match(_tour, _t.Node(_tour, 1, 1, finalNode), _a, _b, status: "READY", bestOf: 3);
        _final = _t.Match(_tour, finalNode, null, null, status: "PENDING", scheduledAt: DateTime.UtcNow.AddDays(1));
    }

    public void Dispose() => _t.Dispose();

    private static SubmitReportRequest Games(string winners) => new() { GameWinners = winners };
    private static SubmitReportRequest Score(int my, int opp) => new() { MyScore = my, OpponentScore = opp };

    // A khai A,B,A (A thắng 2-1); B khai A,B,B (B thắng 2-1): ván 1, 2 khớp, ván 3 lệch. Trả về mã tranh chấp đang xem xét.
    private async Task<int> DisputeUnderReview(SubmitReportRequest? byA = null, SubmitReportRequest? byB = null)
    {
        await _svc.SubmitReportAsync(_semi.MatchId, _capA.AccountId, byA ?? Games("M,O,M"), Evidence);
        await _svc.SubmitReportAsync(_semi.MatchId, _capB.AccountId, byB ?? Games("O,M,M"), Evidence);
        _t.Forget();
        var id = (await _t.Db.Disputes.SingleAsync(d => d.MatchId == _semi.MatchId)).DisputeId;
        await _svc.GetDisputeDetailAsync(id, _organizer.AccountId);   // mở hồ sơ -> UNDER_REVIEW
        _t.Forget();
        return id;
    }

    private Match Reload(Match m) { _t.Forget(); return _t.Db.Matches.Single(x => x.MatchId == m.MatchId); }
    private Dispute LoadDispute(int id) { _t.Forget(); return _t.Db.Disputes.Single(x => x.DisputeId == id); }

    private async Task AssertRejected(Func<Task<Result>> call, string message, int status = 400)
    {
        var before = _t.Snapshot();
        var r = await call();
        Assert.False(r.IsSuccess);
        Assert.Equal(status, r.StatusCode);
        Assert.Equal(message, r.Message);
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
    }

    // ===== ForceUpdateAsync: phán quyết VAR =====

    [Fact]
    public async Task Rule_ByGames_MatchVerifiedWinnerAdvancedTeamsNotified()
    {
        var id = await DisputeUnderReview();

        var r = await _svc.ForceUpdateAsync(id, _organizer.AccountId, new ForceUpdateRequest { GameWinners = "A,B,A", Reason = Reason });

        Assert.True(r.IsSuccess);
        Assert.Equal("Đã ghi nhận phán quyết VAR.", r.Message);
        var m = Reload(_semi);
        Assert.Equal(("VERIFIED", "VAR_RULING", 2, 1, (int?)_a.TeamId), (m.Status, m.ResultSource, m.ScoreA!.Value, m.ScoreB!.Value, m.WinnerTeamId));
        Assert.Equal(_a.TeamId, Reload(_final).TeamAid);                     // đội thắng vào Chung kết
        var d = LoadDispute(id);
        Assert.Equal(("RESOLVED", 2, 1, Reason, (int?)_organizer.AccountId), (d.Status, d.FinalScoreA!.Value, d.FinalScoreB!.Value, d.RulingReason, d.ResolvedByAccountId));
        Assert.True(await _t.Db.AuditLogs.AnyAsync(a => a.ActionType == "FORCE_UPDATE" && a.ObjectId == _semi.MatchId
            && a.AfterValue == $"Status=VERIFIED;ScoreA=2;ScoreB=1;WinnerTeamId={_a.TeamId}"));
        var games = await _t.Db.MatchGames.Where(g => g.MatchId == _semi.MatchId).OrderBy(g => g.GameNo).Select(g => g.WinnerTeamId).ToListAsync();
        Assert.Equal(new int?[] { _a.TeamId, _b.TeamId, _a.TeamId }, games);
        var body = $"Trận #{_semi.MatchId}: tỉ số chính thức {_a.Name} 2 – 1 {_b.Name}, {_a.Name} thắng. Lý do: {Reason}";
        foreach (var who in new[] { _capA, _memberA, _capB })
            Assert.Contains(_t.Db.Notifications, n => n.AccountId == who.AccountId && n.Title == "Trọng tài đã ra phán quyết trận đấu" && n.Body == body);
    }

    [Fact]
    public async Task Rule_ByScore_TeamBWins()
    {
        var id = await DisputeUnderReview(Score(2, 0), Score(2, 1));
        await _svc.ForceUpdateAsync(id, _organizer.AccountId, new ForceUpdateRequest { ScoreA = 1, ScoreB = 2, Reason = Reason });
        var m = Reload(_semi);
        Assert.Equal((1, 2, (int?)_b.TeamId), (m.ScoreA!.Value, m.ScoreB!.Value, m.WinnerTeamId));
        Assert.Equal(_b.TeamId, Reload(_final).TeamAid);
    }

    [Fact]
    public async Task Rule_Void_MatchCancelledNoOneAdvances()
    {
        var id = await DisputeUnderReview();

        var r = await _svc.ForceUpdateAsync(id, _organizer.AccountId, new ForceUpdateRequest { IsVoid = true, Reason = "Cả hai đội dùng tài khoản không đăng ký" });

        Assert.True(r.IsSuccess);
        var m = Reload(_semi);
        Assert.Equal(("CANCELLED", "VAR_RULING", (int?)null, (int?)null), (m.Status, m.ResultSource, m.WinnerTeamId, m.ScoreA));
        Assert.Null(Reload(_final).TeamAid);
        Assert.Equal("RESOLVED", LoadDispute(id).Status);
    }

    [Fact]
    public async Task Rule_DisqualifyCheater_OpponentWinsAndAdvances()
    {
        var id = await DisputeUnderReview();

        var r = await _svc.ForceUpdateAsync(id, _organizer.AccountId, new ForceUpdateRequest { DisqualifyTeamId = _b.TeamId, Reason = "Đội B dùng phần mềm gian lận" });

        Assert.True(r.IsSuccess);
        Assert.Equal("Đã ghi nhận phán quyết: Đã tước quyền thi đấu của đội. Đối thủ được xử thắng và đi tiếp vào vòng sau.", r.Message);
        var m = Reload(_semi);
        Assert.Equal(("WALKOVER", (int?)_a.TeamId), (m.Status, m.WinnerTeamId));
        Assert.Equal(_a.TeamId, Reload(_final).TeamAid);
        var d = LoadDispute(id);
        Assert.Equal(("RESOLVED", 1, 0), (d.Status, d.FinalScoreA!.Value, d.FinalScoreB!.Value));
        Assert.True(await _t.Db.Penalties.AnyAsync(p => p.TeamId == _b.TeamId && p.Severity == "DISQUALIFICATION"));
    }

    [Fact]
    public async Task Rule_ByAssignedReferee_Allowed()
    {
        var referee = _t.Player("Trọng tài");
        var id = await DisputeUnderReview();
        var m = _t.Db.Matches.Single(x => x.MatchId == _semi.MatchId); m.RefereeAccountId = referee.AccountId; _t.Db.SaveChanges();
        Assert.True((await _svc.ForceUpdateAsync(id, referee.AccountId, new ForceUpdateRequest { GameWinners = "A,B,A", Reason = Reason })).IsSuccess);
    }

    [Fact]
    public async Task Rule_OrganizerWhenRefereeAssigned_Rejected()
    {
        var referee = _t.Player("Trọng tài");
        var id = await DisputeUnderReview();
        var m = _t.Db.Matches.Single(x => x.MatchId == _semi.MatchId); m.RefereeAccountId = referee.AccountId; _t.Db.SaveChanges();
        await AssertRejected(() => _svc.ForceUpdateAsync(id, _organizer.AccountId, new ForceUpdateRequest { GameWinners = "A,B,A", Reason = Reason }),
            "Chỉ Trọng tài được gán hoặc Ban tổ chức của giải được phán quyết.");
    }

    [Fact]
    public async Task Rule_Captain_Rejected()
    {
        var id = await DisputeUnderReview();
        await AssertRejected(() => _svc.ForceUpdateAsync(id, _capA.AccountId, new ForceUpdateRequest { GameWinners = "A,B,A", Reason = Reason }),
            "Chỉ Trọng tài được gán hoặc Ban tổ chức của giải được phán quyết.");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Rule_NoReason_Rejected(string reason)
    {
        var id = await DisputeUnderReview();
        await AssertRejected(() => _svc.ForceUpdateAsync(id, _organizer.AccountId, new ForceUpdateRequest { GameWinners = "A,B,A", Reason = reason }),
            "Vui lòng nhập lý do phán quyết.");
    }

    [Fact]
    public async Task Rule_ChangesGameBothTeamsAgreed_Rejected()
    {
        var id = await DisputeUnderReview();
        await AssertRejected(() => _svc.ForceUpdateAsync(id, _organizer.AccountId, new ForceUpdateRequest { GameWinners = "B,B", Reason = Reason }),
            "Ván 1: hai đội đã khai cùng một đội thắng nên hệ thống giữ nguyên kết quả ván này.");
    }

    // Hai đội cùng khai A,B,A nhưng trọng tài ghi trực tiếp A,B,B: ván 3 hai đội "khớp nhau" vẫn là LỆCH (lệch trọng tài),
    // không bị khóa khi phán quyết; ván 1, 2 khớp cả trọng tài thì vẫn giữ nguyên.
    [Fact]
    public async Task TeamsAgreeButDifferFromReferee_GameIsMismatchAndCanBeRuled()
    {
        foreach (var (no, w) in new[] { (1, _a), (2, _b), (3, _b) })
            _t.Db.MatchGames.Add(new MatchGame { MatchId = _semi.MatchId, GameNo = no, WinnerTeamId = w.TeamId, UpdatedAt = DateTime.UtcNow });
        _t.Db.SaveChanges();
        var id = await DisputeUnderReview(Games("M,O,M"), Games("O,M,O"));

        var detail = await _svc.GetDisputeDetailAsync(id, _organizer.AccountId);
        Assert.NotNull(detail);
        Assert.Equal(new[] { true, true, false }, detail!.Games.Select(g => g.Agreed).ToArray());
        Assert.Equal(("A", "A", "B"), (detail.Games[2].ByTeamA, detail.Games[2].ByTeamB, detail.Games[2].Live));

        await AssertRejected(() => _svc.ForceUpdateAsync(id, _organizer.AccountId, new ForceUpdateRequest { GameWinners = "B,B", Reason = Reason }),
            "Ván 1: hai đội đã khai cùng một đội thắng nên hệ thống giữ nguyên kết quả ván này.");
        var r = await _svc.ForceUpdateAsync(id, _organizer.AccountId, new ForceUpdateRequest { GameWinners = "A,B,B", Reason = Reason });
        Assert.True(r.IsSuccess, r.Message);
        var m = Reload(_semi);
        Assert.Equal((1, 2, (int?)_b.TeamId), (m.ScoreA!.Value, m.ScoreB!.Value, m.WinnerTeamId));
    }

    [Fact]
    public async Task Rule_GameLettersInvalid_Rejected()
    {
        var id = await DisputeUnderReview();
        await AssertRejected(() => _svc.ForceUpdateAsync(id, _organizer.AccountId, new ForceUpdateRequest { GameWinners = "A,X,A", Reason = Reason }),
            "Chọn đội thắng của từng ván.");
    }

    [Fact]
    public async Task Rule_NotEnoughGamesForBo3_Rejected()
    {
        var id = await DisputeUnderReview(Score(2, 0), Score(2, 1));
        await AssertRejected(() => _svc.ForceUpdateAsync(id, _organizer.AccountId, new ForceUpdateRequest { GameWinners = "A,B", Reason = Reason }),
            "Trận Bo3 cần một đội thắng 2 ván — hãy nhập đủ các ván đã đánh.");
    }

    [Fact]
    public async Task Rule_MoreGamesThanBo3_Rejected()
    {
        var id = await DisputeUnderReview(Score(2, 0), Score(2, 1));
        await AssertRejected(() => _svc.ForceUpdateAsync(id, _organizer.AccountId, new ForceUpdateRequest { GameWinners = "A,B,A,B", Reason = Reason }),
            "Trận Bo3 có tối đa 3 ván.");
    }

    [Fact]
    public async Task Rule_GameAfterMatchAlreadyDecided_Rejected()
    {
        var id = await DisputeUnderReview(Score(2, 0), Score(2, 1));
        await AssertRejected(() => _svc.ForceUpdateAsync(id, _organizer.AccountId, new ForceUpdateRequest { GameWinners = "A,A,B", Reason = Reason }),
            "Sau ván 2 đã có đội thắng 2 ván — trận Bo3 kết thúc ở đó, không có ván 3.");
    }

    [Fact]
    public async Task Rule_DisqualifyTeamNotInMatch_Rejected()
    {
        var id = await DisputeUnderReview();
        var outsider = _t.Team(_t.Db.Games.First(), _t.Player("Đội trưởng ngoài"));
        await AssertRejected(() => _svc.ForceUpdateAsync(id, _organizer.AccountId, new ForceUpdateRequest { DisqualifyTeamId = outsider.TeamId, Reason = Reason }),
            "Đội vi phạm không thuộc trận này.");
    }

    [Fact]
    public async Task Rule_DisputeStillOpenNotReviewed_Rejected()
    {
        await _svc.SubmitReportAsync(_semi.MatchId, _capA.AccountId, Games("M,O,M"), Evidence);
        await _svc.SubmitReportAsync(_semi.MatchId, _capB.AccountId, Games("O,M,M"), Evidence);
        _t.Forget();
        var id = _t.Db.Disputes.Single().DisputeId;
        await AssertRejected(() => _svc.ForceUpdateAsync(id, _organizer.AccountId, new ForceUpdateRequest { GameWinners = "A,B,A", Reason = Reason }),
            "Tranh chấp không ở trạng thái đang xem xét.");
    }

    [Fact]
    public async Task Rule_AlreadyResolved_Rejected()
    {
        var id = await DisputeUnderReview();
        await _svc.ForceUpdateAsync(id, _organizer.AccountId, new ForceUpdateRequest { GameWinners = "A,B,A", Reason = Reason });
        await AssertRejected(() => _svc.ForceUpdateAsync(id, _organizer.AccountId, new ForceUpdateRequest { GameWinners = "A,B,B", Reason = Reason }),
            "Tranh chấp không ở trạng thái đang xem xét.");
    }

    [Fact]
    public async Task Rule_DisputeNotFound_Rejected()
        => await AssertRejected(() => _svc.ForceUpdateAsync(999_999, _organizer.AccountId, new ForceUpdateRequest { GameWinners = "A,B,A", Reason = Reason }),
            "Không tìm thấy tranh chấp.");

    // ===== AppealAsync: đội khiếu nại phán quyết =====

    private async Task<int> Ruled()
    {
        var id = await DisputeUnderReview();
        await _svc.ForceUpdateAsync(id, _organizer.AccountId, new ForceUpdateRequest { GameWinners = "A,B,A", Reason = Reason });
        _t.Forget();
        return id;
    }

    [Fact]
    public async Task Appeal_LosingCaptain_BackToReviewAndOrganizerNotified()
    {
        var id = await Ruled();

        var r = await _svc.AppealAsync(id, _capB.AccountId, new AppealRequest { Reason = "Ảnh ván 3 cho thấy đội B thắng" });

        Assert.True(r.IsSuccess);
        Assert.Equal("Đã gửi khiếu nại. Trọng tài/Ban tổ chức sẽ xem xét lại.", r.Message);
        var d = LoadDispute(id);
        Assert.Equal(("UNDER_REVIEW", 1, "PENDING", "Ảnh ván 3 cho thấy đội B thắng"), (d.Status, d.AppealCount, d.AppealStatus, d.AppealReason));
        Assert.Contains(_t.Db.Notifications, n => n.AccountId == _organizer.AccountId && n.Title == "Có đội khiếu nại phán quyết"
            && n.Body == $"Trận #{_semi.MatchId}: {_b.Name} khiếu nại phán quyết. Lý do: Ảnh ván 3 cho thấy đội B thắng");
    }

    [Fact]
    public async Task Appeal_AfterAppealClosed_Rejected()
    {
        var id = await Ruled();
        await _svc.AppealAsync(id, _capB.AccountId, new AppealRequest { Reason = "Ảnh ván 3 cho thấy đội B thắng" });
        await _svc.DecideAppealAsync(id, _organizer.AccountId, new AppealDecisionRequest { Upheld = false, OutcomeNote = "Ảnh không rõ" });
        // Sau khi bác, tranh chấp đã đóng nên lần khiếu nại thứ hai bị chặn ngay ở trạng thái.
        await AssertRejected(() => _svc.AppealAsync(id, _capB.AccountId, new AppealRequest { Reason = "Khiếu nại lần hai" }),
            "Chỉ khiếu nại được phán quyết đã có kết luận.");
    }

    [Fact]
    public async Task Appeal_ResolvedButAlreadyAppealedOnce_Rejected()
    {
        var id = await Ruled();
        var d = _t.Db.Disputes.Single(x => x.DisputeId == id); d.AppealCount = 1; d.AppealStatus = "REJECTED"; d.AppealOutcomeNote = "Đã xét"; d.AppealReason = "Lần 1"; _t.Db.SaveChanges();
        await AssertRejected(() => _svc.AppealAsync(id, _capB.AccountId, new AppealRequest { Reason = "Khiếu nại lần hai" }),
            "Phán quyết này đã được khiếu nại một lần.");
    }

    [Fact]
    public async Task Appeal_NotCaptain_Rejected()
    {
        var id = await Ruled();
        await AssertRejected(() => _svc.AppealAsync(id, _memberA.AccountId, new AppealRequest { Reason = "Không đồng ý" }),
            "Bạn không phải đội trưởng của đội nào trong trận này.");
    }

    [Fact]
    public async Task Appeal_BeforeRuling_Rejected()
    {
        var id = await DisputeUnderReview();
        await AssertRejected(() => _svc.AppealAsync(id, _capB.AccountId, new AppealRequest { Reason = "Không đồng ý" }),
            "Chỉ khiếu nại được phán quyết đã có kết luận.");
    }

    [Fact]
    public async Task Appeal_TeamMissedReportDeadline_Rejected()
    {
        // Đội B không nộp báo cáo; hết hạn, trọng tài đã phán quyết. Đội B không được khiếu nại.
        await _svc.SubmitReportAsync(_semi.MatchId, _capA.AccountId, Games("M,O,M"), Evidence);
        _t.Forget();
        var m = _t.Db.Matches.Single(x => x.MatchId == _semi.MatchId); m.Status = "DISPUTED"; m.ReportDeadlineAt = DateTime.UtcNow.AddMinutes(-5);
        _t.Db.Disputes.Add(new Dispute { DisputeId = 880, MatchId = _semi.MatchId, OpenReason = "CONFLICTING_REPORT", Status = "UNDER_REVIEW", AppealStatus = "NONE", OpenedAt = DateTime.UtcNow });
        _t.Db.SaveChanges();
        await _svc.ForceUpdateAsync(880, _organizer.AccountId, new ForceUpdateRequest { GameWinners = "A,B,A", Reason = Reason });
        await AssertRejected(() => _svc.AppealAsync(880, _capB.AccountId, new AppealRequest { Reason = "Không đồng ý" }),
            "Đội bạn không nộp báo cáo kết quả đúng hạn nên không thể khiếu nại trận này.", 409);
    }

    [Fact]
    public async Task Appeal_DisputeNotFound_Rejected()
        => await AssertRejected(() => _svc.AppealAsync(999_999, _capB.AccountId, new AppealRequest { Reason = "Không đồng ý" }), "Không tìm thấy phán quyết.");

    // ===== DecideAppealAsync: kết luận khiếu nại =====

    private async Task<int> Appealed()
    {
        var id = await Ruled();
        await _svc.AppealAsync(id, _capB.AccountId, new AppealRequest { Reason = "Ảnh ván 3 cho thấy đội B thắng" });
        _t.Forget();
        return id;
    }

    [Fact]
    public async Task DecideAppeal_Reject_OldRulingKeptAndTeamsNotified()
    {
        var id = await Appealed();

        var r = await _svc.DecideAppealAsync(id, _organizer.AccountId, new AppealDecisionRequest { Upheld = false, OutcomeNote = "Ảnh ván 3 không rõ tên đội" });

        Assert.Equal("Đã bác khiếu nại.", r.Message);
        var d = LoadDispute(id);
        Assert.Equal(("CLOSED", "REJECTED", "Ảnh ván 3 không rõ tên đội"), (d.Status, d.AppealStatus, d.AppealOutcomeNote));
        Assert.Equal(_a.TeamId, Reload(_semi).WinnerTeamId);
        Assert.Contains(_t.Db.Notifications, n => n.AccountId == _capB.AccountId && n.Title == "Khiếu nại đã được xem xét"
            && n.Body == $"Trận #{_semi.MatchId}: khiếu nại bị bác, phán quyết cũ giữ nguyên. Kết luận: Ảnh ván 3 không rõ tên đội");
        Assert.True(await _t.Db.AuditLogs.AnyAsync(a => a.ActionType == "APPEAL_DECISION" && a.AfterValue == "AppealStatus=REJECTED"));
    }

    // ===== GetAuditTrailAsync: lịch sử phán quyết khi có khiếu nại =====

    [Fact]
    public async Task History_AppealPending_RulingStillShownThenPendingAppeal()
    {
        var id = await Appealed();

        var trail = await _svc.GetAuditTrailAsync(_semi.MatchId, _capA.AccountId);

        var kinds = trail!.Events.Select(e => e.Kind).ToList();
        Assert.Equal(new[] { "DISPUTED", "FORCE_UPDATE", "APPEAL_PENDING" }, kinds.Where(k => k != "AUTO_VERIFY"));
        Assert.Equal("Phán quyết VAR: 2-1", trail.Events.Single(e => e.Kind == "FORCE_UPDATE").Title);
        Assert.Equal("Ảnh ván 3 cho thấy đội B thắng", trail.Events.Single(e => e.Kind == "APPEAL_PENDING").Detail);
        Assert.Null(trail.AppealableDisputeId);   // đã khiếu nại thì hết form khiếu nại
    }

    [Fact]
    public async Task History_AppealRejected_DecisionAfterRuling()
    {
        var id = await Appealed();
        await _svc.DecideAppealAsync(id, _organizer.AccountId, new AppealDecisionRequest { Upheld = false, OutcomeNote = "Ảnh ván 3 không rõ tên đội" });
        _t.Forget();

        var trail = await _svc.GetAuditTrailAsync(_semi.MatchId, _capB.AccountId);

        var kinds = trail!.Events.Select(e => e.Kind).Where(k => k != "AUTO_VERIFY").ToList();
        Assert.Equal(new[] { "DISPUTED", "FORCE_UPDATE", "APPEAL" }, kinds);
        var decision = trail.Events.Single(e => e.Kind == "APPEAL");
        Assert.Equal(("Khiếu nại bị bác", "Ảnh ván 3 không rõ tên đội"), (decision.Title, decision.Detail));
        Assert.True(decision.At >= trail.Events.Single(e => e.Kind == "FORCE_UPDATE").At);
        Assert.False(trail.CanAppeal);
    }

    [Fact]
    public async Task Rule_WhileAppealPending_RejectedAndRulingKept()
    {
        var id = await Appealed();

        await AssertRejected(() => _svc.ForceUpdateAsync(id, _organizer.AccountId, new ForceUpdateRequest { GameWinners = "B,B,A", Reason = Reason }),
            ResultService.AppealPendingMessage, 409);
        var d = LoadDispute(id);
        Assert.Equal(("UNDER_REVIEW", "PENDING", (int?)2, (int?)1), (d.Status, d.AppealStatus, d.FinalScoreA, d.FinalScoreB));
        Assert.False((await _svc.GetDisputeDetailAsync(id, _organizer.AccountId))!.CanRule);
    }

    [Fact]
    public async Task DecideAppeal_Twice_SecondRejected()
    {
        var id = await Appealed();
        await _svc.DecideAppealAsync(id, _organizer.AccountId, new AppealDecisionRequest { Upheld = false, OutcomeNote = "Ảnh ván 3 không rõ tên đội" });
        _t.Forget();

        await AssertRejected(() => _svc.DecideAppealAsync(id, _organizer.AccountId, new AppealDecisionRequest { Upheld = true, NewScoreA = 1, NewScoreB = 2, OutcomeNote = "Xem lại thì đội B thắng" }),
            "Không có khiếu nại nào đang chờ xử lý.");
        Assert.Equal(_a.TeamId, Reload(_semi).WinnerTeamId);
    }

    [Fact]
    public async Task DecideAppeal_Uphold_NewScoreAppliedAndWinnerChanged()
    {
        var id = await Appealed();

        var r = await _svc.DecideAppealAsync(id, _organizer.AccountId, new AppealDecisionRequest { Upheld = true, OutcomeNote = "Ảnh gốc ván 3 xác nhận đội B thắng", NewScoreA = 1, NewScoreB = 2 });

        Assert.Equal("Đã chấp nhận khiếu nại, cập nhật tỉ số mới.", r.Message);
        var m = Reload(_semi);
        Assert.Equal((1, 2, (int?)_b.TeamId), (m.ScoreA!.Value, m.ScoreB!.Value, m.WinnerTeamId));
        Assert.Equal(_b.TeamId, Reload(_final).TeamAid);                      // đội đi tiếp đổi theo
        var d = LoadDispute(id);
        Assert.Equal(("CLOSED", "ACCEPTED"), (d.Status, d.AppealStatus));
        Assert.Equal("[Khiếu nại được chấp nhận] Ảnh gốc ván 3 xác nhận đội B thắng", d.RulingReason);
    }

    // BR-RES-08: trận đã xác nhận phải có đội thắng — tỉ số hòa trước đây âm thầm cho đội B thắng.
    [Fact]
    public async Task Rule_TieScore_Rejected()
    {
        var id = await DisputeUnderReview(Score(2, 0), Score(2, 1));
        await AssertRejected(() => _svc.ForceUpdateAsync(id, _organizer.AccountId, new ForceUpdateRequest { ScoreA = 1, ScoreB = 1, Reason = Reason }),
            ResultService.TieMessage);
    }

    [Fact]
    public async Task Rule_VoidWithZeroScores_StillAllowed()
    {
        var id = await DisputeUnderReview();
        var r = await _svc.ForceUpdateAsync(id, _organizer.AccountId, new ForceUpdateRequest { ScoreA = 0, ScoreB = 0, IsVoid = true, Reason = Reason });
        Assert.True(r.IsSuccess);
        Assert.Equal("CANCELLED", Reload(_semi).Status);
    }

    [Fact]
    public async Task DecideAppeal_UpholdWithTieScore_Rejected()
    {
        var id = await Appealed();
        await AssertRejected(() => _svc.DecideAppealAsync(id, _organizer.AccountId, new AppealDecisionRequest { Upheld = true, OutcomeNote = "Chấp nhận khiếu nại", NewScoreA = 1, NewScoreB = 1 }),
            ResultService.TieMessage);
    }

    [Fact]
    public async Task DecideAppeal_UpholdWithoutNewScore_Rejected()
    {
        var id = await Appealed();
        await AssertRejected(() => _svc.DecideAppealAsync(id, _organizer.AccountId, new AppealDecisionRequest { Upheld = true, OutcomeNote = "Chấp nhận" }),
            "Chấp nhận khiếu nại thì phải nhập tỉ số mới.");
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public async Task DecideAppeal_NoOutcomeNote_Rejected(string note)
    {
        var id = await Appealed();
        await AssertRejected(() => _svc.DecideAppealAsync(id, _organizer.AccountId, new AppealDecisionRequest { Upheld = false, OutcomeNote = note }),
            "Vui lòng nhập kết luận khiếu nại.");
    }

    [Fact]
    public async Task DecideAppeal_NoPendingAppeal_Rejected()
    {
        var id = await Ruled();
        await AssertRejected(() => _svc.DecideAppealAsync(id, _organizer.AccountId, new AppealDecisionRequest { Upheld = false, OutcomeNote = "Bác" }),
            "Không có khiếu nại nào đang chờ xử lý.");
    }

    [Fact]
    public async Task DecideAppeal_Captain_Rejected()
    {
        var id = await Appealed();
        await AssertRejected(() => _svc.DecideAppealAsync(id, _capA.AccountId, new AppealDecisionRequest { Upheld = false, OutcomeNote = "Bác" }),
            "Chỉ Trọng tài được gán hoặc Ban tổ chức của giải được kết luận khiếu nại.");
    }

    [Fact]
    public async Task DecideAppeal_DisputeNotFound_Rejected()
        => await AssertRejected(() => _svc.DecideAppealAsync(999_999, _organizer.AccountId, new AppealDecisionRequest { Upheld = false, OutcomeNote = "Bác" }),
            "Không tìm thấy phán quyết.");
}
