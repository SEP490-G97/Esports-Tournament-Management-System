using ETOMS_API.DTOs.Result;
using ETOMS_API.Models;
using ETOMS_API.Services.Impl;
using ETOMS_API.Utils;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ETOMS_API.Tests.Services;

// Unit test của ResultService (module RES): đội trưởng nộp báo cáo mù, hệ thống so hai báo cáo,
// khớp thì tự xác nhận, lệch thì khóa trận và mở tranh chấp. Chạy trên SQLite trong bộ nhớ vì phần so khớp
// dùng giao dịch và câu UPDATE khóa dòng trận.
public class ResultServiceTests : IDisposable
{
    private readonly InMemoryDb _t = new(sqlite: true);
    private readonly ResultService _svc;
    private readonly Account _organizer, _capA, _capB, _memberA;
    private readonly Team _teamA, _teamB;
    private readonly Tournament _tour;

    private static readonly List<(string Url, string FileType, long? SizeBytes)> Evidence = [("/uploads/ket-qua.png", "IMAGE", 120_000)];

    public ResultServiceTests()
    {
        _svc = new ResultService(_t.Uow, new ServiceCollection().BuildServiceProvider());
        var game = _t.Game();
        _organizer = _t.Player("Ban tổ chức", "ORGANIZER");
        _capA = _t.Player("Đội trưởng A"); _capB = _t.Player("Đội trưởng B"); _memberA = _t.Player("Thành viên A");
        _teamA = _t.Team(game, _capA, starters: [_memberA]);
        _teamB = _t.Team(game, _capB);
        _tour = _t.Tournament(game.GameId, _organizer.AccountId);
    }

    public void Dispose() => _t.Dispose();

    private Match NewMatch(string status = "READY", DateTime? scheduledAt = null, DateTime? deadline = null)
        => _t.Match(_tour, _t.Node(_tour), _teamA, _teamB, status, bestOf: 3, scheduledAt: scheduledAt, reportDeadlineAt: deadline);

    private static SubmitReportRequest Score(int my, int opp) => new() { MyScore = my, OpponentScore = opp };
    private static SubmitReportRequest Games(string winners) => new() { GameWinners = winners };

    private void RefereeRecorded(Match m, params Team[] winners)
    {
        for (var i = 0; i < winners.Length; i++)
            _t.Db.MatchGames.Add(new MatchGame { MatchId = m.MatchId, GameNo = i + 1, WinnerTeamId = winners[i].TeamId, UpdatedAt = DateTime.UtcNow });
        _t.Db.SaveChanges();
    }

    private async Task<Match> Reload(Match m) { _t.Forget(); return await _t.Db.Matches.SingleAsync(x => x.MatchId == m.MatchId); }

    // ===== Các lý do không được nộp báo cáo =====

    [Fact]
    public async Task Submit_MatchNotFound_Rejected()
    {
        var before = _t.Snapshot();
        var r = await _svc.SubmitReportAsync(999999, _capA.AccountId, Score(2, 0), Evidence);
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
        Assert.Equal("Không tìm thấy trận đấu.", r.Message);
    }

    [Theory]
    [InlineData("VERIFIED")]
    [InlineData("DISPUTED")]
    [InlineData("CANCELLED")]
    public async Task Submit_MatchClosed_Rejected(string status)
    {
        var m = NewMatch(status);
        var before = _t.Snapshot();
        var r = await _svc.SubmitReportAsync(m.MatchId, _capA.AccountId, Score(2, 0), Evidence);
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
        Assert.Equal("Trận đã có kết quả hoặc đang tranh chấp, không thể nộp báo cáo.", r.Message);
    }

    [Fact]
    public async Task Submit_NotCaptain_Rejected()
    {
        var m = NewMatch();
        var before = _t.Snapshot();
        var r = await _svc.SubmitReportAsync(m.MatchId, _memberA.AccountId, Score(2, 0), Evidence);
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
        Assert.Equal("Bạn không phải đội trưởng của đội nào trong trận này.", r.Message);
    }

    [Fact]
    public async Task Submit_NotCheckedIn_Conflict()
    {
        var m = NewMatch("PENDING");
        var before = _t.Snapshot();
        var r = await _svc.SubmitReportAsync(m.MatchId, _capA.AccountId, Score(2, 0), Evidence);
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
        Assert.Equal(409, r.StatusCode);
        Assert.Equal("Trận chưa bắt đầu: cả hai đội phải điểm danh xong mới báo cáo tỉ số được.", r.Message);
    }

    [Fact]
    public async Task Submit_BeforeMatchTime_Conflict()
    {
        var m = NewMatch(scheduledAt: new DateTime(2030, 1, 1, 5, 0, 0, DateTimeKind.Utc));
        var before = _t.Snapshot();
        var r = await _svc.SubmitReportAsync(m.MatchId, _capA.AccountId, Score(2, 0), Evidence);
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
        Assert.Equal(409, r.StatusCode);
        Assert.Equal("Trận chưa tới giờ thi đấu (12:00 01/01/2030). Báo cáo tỉ số sau khi trận diễn ra.", r.Message);
    }

    [Fact]
    public async Task Submit_AfterDeadline_Rejected()
    {
        var m = NewMatch(deadline: DateTime.UtcNow.AddMinutes(-1));
        var before = _t.Snapshot();
        var r = await _svc.SubmitReportAsync(m.MatchId, _capA.AccountId, Score(2, 0), Evidence);
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
        Assert.Equal(ReportDeadline.ClosedMessage, r.Message);
    }

    [Fact]
    public async Task Submit_NoEvidence_Rejected()
    {
        var m = NewMatch();
        var before = _t.Snapshot();
        var r = await _svc.SubmitReportAsync(m.MatchId, _capA.AccountId, Score(2, 0), []);
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
        Assert.Equal("Vui lòng đính kèm ảnh hoặc file minh chứng.", r.Message);
    }

    // Báo tỉ số chung cuộc hòa (không gửi từng ván): không xác định được đội thắng.
    [Fact]
    public async Task Submit_TieScoreWithoutGames_Rejected()
    {
        var m = NewMatch();
        var before = _t.Snapshot();
        var r = await _svc.SubmitReportAsync(m.MatchId, _capA.AccountId, Score(1, 1), Evidence);
        Assert.Equal(before, _t.Snapshot());
        Assert.Equal(ResultService.TieMessage, r.Message);
        Assert.Equal(new[] { ResultService.TieMessage }, r.FieldErrors!["MyScore"]);
    }

    [Fact]
    public async Task Submit_SecondTimeSameTeam_Rejected()
    {
        var m = NewMatch();
        await _svc.SubmitReportAsync(m.MatchId, _capA.AccountId, Score(2, 0), Evidence);
        var before = _t.Snapshot();
        var r = await _svc.SubmitReportAsync(m.MatchId, _capA.AccountId, Score(2, 1), Evidence);
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
        Assert.Equal("Đội của bạn đã nộp báo cáo cho trận này.", r.Message);
    }

    [Theory]
    [InlineData("M,X", "Chọn đội thắng của từng ván.")]
    [InlineData("M,M,O", "Sau ván 2 đã có đội thắng 2 ván — trận Bo3 kết thúc ở đó, không có ván 3.")]
    [InlineData("M", "Trận Bo3 cần một đội thắng 2 ván — hãy nhập đủ các ván đã đánh.")]
    public async Task Submit_WrongGameWinners_Rejected(string winners, string message)
    {
        var m = NewMatch();
        var before = _t.Snapshot();
        var r = await _svc.SubmitReportAsync(m.MatchId, _capA.AccountId, Games(winners), Evidence);
        Assert.Equal(before, _t.Snapshot());   // bị từ chối thì không lưu gì
        Assert.Equal(message, r.Message);
        _t.Forget();
        Assert.False(await _t.Db.MatchReports.AnyAsync());
    }

    // ===== Báo cáo đầu tiên =====

    [Fact]
    public async Task Submit_FirstReport_WaitsForOpponentWith15Minutes()
    {
        var m = NewMatch();
        var before = DateTime.UtcNow;
        // Đội B báo theo góc nhìn của mình: thua ván 1, thắng ván 2 và 3 → theo cột của trận là 1-2.
        var r = await _svc.SubmitReportAsync(m.MatchId, _capB.AccountId, Games("O,M,M"), Evidence);

        Assert.True(r.IsSuccess);
        Assert.StartsWith("Đã nộp báo cáo thành công. Chờ đội đối thủ nộp báo cáo (hạn ", r.Message);
        var saved = await Reload(m);
        Assert.Equal("WAITING_REPORT", saved.Status);
        Assert.InRange(saved.ReportDeadlineAt!.Value, before.AddMinutes(15).AddSeconds(-1), DateTime.UtcNow.AddMinutes(15).AddSeconds(1));
        var rep = await _t.Db.MatchReports.SingleAsync();
        Assert.Equal((1, 2, "G:A,B,B", "SUBMITTED"), (rep.ReportedScoreA, rep.ReportedScoreB, rep.PerGameScores, rep.Status));
        Assert.Equal(1, await _t.Db.Attachments.CountAsync(a => a.OwnerType == "MATCH_REPORT" && a.OwnerId == rep.MatchReportId));
        Assert.True(await _t.Db.Notifications.AnyAsync(n => n.AccountId == _capA.AccountId && n.Title == "Trận đã kết thúc — nộp báo cáo kết quả"));
    }

    // ===== Hai báo cáo: so khớp =====

    [Fact]
    public async Task Submit_TwoReportsAgree_AutoVerified()
    {
        var m = NewMatch();
        await _svc.SubmitReportAsync(m.MatchId, _capA.AccountId, Score(2, 1), Evidence);
        var r = await _svc.SubmitReportAsync(m.MatchId, _capB.AccountId, Score(1, 2), Evidence);

        Assert.Equal("Đã nộp báo cáo. Hai báo cáo khớp nhau — trận đấu đã được xác nhận tự động.", r.Message);
        var saved = await Reload(m);
        Assert.Equal(("VERIFIED", "AUTO_MATCHED", 2, 1, _teamA.TeamId), (saved.Status, saved.ResultSource, saved.ScoreA, saved.ScoreB, saved.WinnerTeamId));
        Assert.All(await _t.Db.MatchReports.ToListAsync(), x => Assert.Equal("MATCHED", x.Status));
        Assert.True(await _t.Db.AuditLogs.AnyAsync(a => a.ActionType == "AUTO_VERIFY" && a.ObjectId == m.MatchId));
        Assert.False(await _t.Db.Disputes.AnyAsync());
    }

    [Fact]
    public async Task Submit_TwoReportsSameGames_GamesSaved()
    {
        var m = NewMatch();
        await _svc.SubmitReportAsync(m.MatchId, _capA.AccountId, Games("M,O,M"), Evidence);
        await _svc.SubmitReportAsync(m.MatchId, _capB.AccountId, Games("O,M,O"), Evidence);

        _t.Forget();
        var games = await _t.Db.MatchGames.Where(g => g.MatchId == m.MatchId).OrderBy(g => g.GameNo).Select(g => g.WinnerTeamId).ToListAsync();
        Assert.Equal(new int?[] { _teamA.TeamId, _teamB.TeamId, _teamA.TeamId }, games);
    }

    [Fact]
    public async Task Submit_TwoReportsDisagree_DisputeOpened()
    {
        var m = NewMatch();
        await _svc.SubmitReportAsync(m.MatchId, _capA.AccountId, Score(2, 0), Evidence);
        var r = await _svc.SubmitReportAsync(m.MatchId, _capB.AccountId, Score(2, 1), Evidence);   // B nói B thắng

        Assert.Equal("Đã nộp báo cáo. Kết quả chưa khớp (giữa hai đội, hoặc với tỉ số trọng tài ghi trong trận) — trận đấu đã bị khóa và chuyển cho Trọng tài phân xử.", r.Message);
        var saved = await Reload(m);
        Assert.Equal("DISPUTED", saved.Status);
        Assert.Null(saved.WinnerTeamId);
        var d = await _t.Db.Disputes.SingleAsync();
        Assert.Equal(("CONFLICTING_REPORT", "OPEN"), (d.OpenReason, d.Status));
        Assert.All(await _t.Db.MatchReports.ToListAsync(), x => Assert.Equal("CONFLICTING", x.Status));
        Assert.True(await _t.Db.Notifications.AnyAsync(n => n.AccountId == _organizer.AccountId && n.Title == "Tranh chấp mới: kết quả không khớp"));
        foreach (var who in new[] { _capA, _capB, _memberA })
            Assert.True(await _t.Db.Notifications.AnyAsync(n => n.AccountId == who.AccountId && n.Title == "Trận đấu đang tranh chấp"));
    }

    [Fact]
    public async Task Submit_TwoReportsAgreeButRefereeRecordDiffers_DisputeOpened()
    {
        var m = NewMatch();
        RefereeRecorded(m, _teamA, _teamA);                          // trọng tài ghi 2-0
        await _svc.SubmitReportAsync(m.MatchId, _capA.AccountId, Score(2, 1), Evidence);
        await _svc.SubmitReportAsync(m.MatchId, _capB.AccountId, Score(1, 2), Evidence);   // hai đội cùng báo 2-1

        Assert.Equal("DISPUTED", (await Reload(m)).Status);
        Assert.Equal("CONFLICTING_REPORT", (await _t.Db.Disputes.SingleAsync()).OpenReason);
    }

    // 14/12 — TH5 của nhóm: một đội khớp trọng tài, một đội lệch → mở tranh chấp, thông báo nói rõ đội nào lệch.
    // (Trước đây hệ thống tự xác nhận theo trọng tài, không mở tranh chấp.)
    [Fact]
    public async Task Submit_OneReportMatchesReferee_OtherDiffers_DisputeOpened()
    {
        var m = NewMatch();
        RefereeRecorded(m, _teamB, _teamA, _teamA);                  // trọng tài ghi A thắng 2-1
        await _svc.SubmitReportAsync(m.MatchId, _capA.AccountId, Score(2, 1), Evidence);   // A: A thắng 2-1 — khớp trọng tài
        await _svc.SubmitReportAsync(m.MatchId, _capB.AccountId, Score(2, 1), Evidence);   // B nói B thắng — lệch

        var saved = await Reload(m);
        Assert.Equal("DISPUTED", saved.Status);
        Assert.Null(saved.WinnerTeamId);
        var d = await _t.Db.Disputes.SingleAsync();
        Assert.Equal(("CONFLICTING_REPORT", "OPEN"), (d.OpenReason, d.Status));
        Assert.True(await _t.Db.Notifications.AnyAsync(n => n.AccountId == _capB.AccountId && n.Title == "Trận đấu đang tranh chấp"
            && n.Body!.Contains("khớp kết quả trọng tài") && n.Body.Contains("bị lệch")));
        Assert.False(await _t.Db.Notifications.AnyAsync(n => n.Title == "Kết quả trận đã được xác nhận"));
    }

    // 14/12 — TH4 của nhóm: hai đội báo khác nhau và cả hai đều khác trọng tài → mở tranh chấp.
    [Fact]
    public async Task Submit_TwoReportsDisagree_BothDifferFromReferee_DisputeOpened()
    {
        var m = NewMatch();
        RefereeRecorded(m, _teamA, _teamA);                          // trọng tài ghi A thắng 2-0
        await _svc.SubmitReportAsync(m.MatchId, _capA.AccountId, Score(2, 1), Evidence);   // A: 2-1
        await _svc.SubmitReportAsync(m.MatchId, _capB.AccountId, Score(2, 1), Evidence);   // B nói B thắng 2-1

        Assert.Equal("DISPUTED", (await Reload(m)).Status);
        Assert.Equal("CONFLICTING_REPORT", (await _t.Db.Disputes.SingleAsync()).OpenReason);
        Assert.True(await _t.Db.Notifications.AnyAsync(n => n.AccountId == _capA.AccountId && n.Title == "Trận đấu đang tranh chấp"
            && n.Body!.Contains("đều lệch kết quả trọng tài")));
    }

    [Fact]
    public async Task Submit_Verified_WinnerMovesToNextMatch()
    {
        var final = _t.Node(_tour, round: 2, position: 1);
        var semi = _t.Node(_tour, round: 1, position: 2, parent: final);   // vị trí chẵn → vào ô B của trận sau
        var finalMatch = _t.Match(_tour, final, null, null, "PENDING");
        var m = _t.Match(_tour, semi, _teamA, _teamB);

        await _svc.SubmitReportAsync(m.MatchId, _capA.AccountId, Score(0, 2), Evidence);
        await _svc.SubmitReportAsync(m.MatchId, _capB.AccountId, Score(2, 0), Evidence);

        var next = await Reload(finalMatch);
        Assert.Null(next.TeamAid);
        Assert.Equal(_teamB.TeamId, next.TeamBid);
    }
}
