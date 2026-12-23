using System.Collections.Concurrent;
using ETOMS_API.Utils;
using ETOMS_API.DTOs.Result;
using ETOMS_API.Repositories.Interface;
using ETOMS_API.Services.Interface;
using ETOMS_API.Models;
using Microsoft.EntityFrameworkCore;

namespace ETOMS_API.Services.Impl;

// Khóa trong-tiến-trình theo MatchID — chống race khi 2 đội trưởng nộp báo cáo cùng lúc (RES-02).
// Chỉ chạy 1 instance nên khóa bộ nhớ là đủ; nhiều instance thì phải đổi sang khóa tầng DB.
internal static class MatchReconcileLock
{
    private static readonly ConcurrentDictionary<int, SemaphoreSlim> Locks = new();
    public static SemaphoreSlim Get(int matchId) => Locks.GetOrAdd(matchId, _ => new SemaphoreSlim(1, 1));
}

public class ResultService : IResultService
{
    private readonly IUnitOfWork _uow;
    private readonly IServiceProvider _services;

    // IServiceProvider: lấy ITournamentLifecycleService lúc cần (UC-33 A1) mà không tạo vòng phụ thuộc khi dựng service.
    public ResultService(IUnitOfWork uow, IServiceProvider services)
    {
        _uow = uow;
        _services = services;
    }

    private static readonly string[] OpenMatchStatuses = { "PENDING", "READY", "LIVE", "WAITING_REPORT" };

    // BR-RES-08: trận đã xác nhận phải có đội thắng. Tỉ số hòa thì "ScoreA > ScoreB ? A : B" sẽ âm thầm cho đội B thắng,
    // nên chặn ở mọi chỗ nhận tỉ số chung cuộc (báo cáo, phán quyết, khiếu nại) — trang Tranh chấp cũng báo đúng câu này.
    internal const string TieMessage = "Phải có đội thắng: hai tỉ số không được bằng nhau.";

    // Trận chỉ nhận báo cáo tỉ số khi đã DIỄN RA: cả hai đội điểm danh xong (READY trở đi) và đã tới giờ thi đấu.
    // Trả về lý do chưa báo cáo được, hoặc null nếu được báo cáo.
    private static string? NotStartedReason(Match match, DateTime nowUtc)
    {
        if (match.Status == "PENDING")
            return "Trận chưa bắt đầu: cả hai đội phải điểm danh xong mới báo cáo tỉ số được.";
        if (match.Status == "READY" && match.ScheduledAt is DateTime at && at > nowUtc)
            return $"Trận chưa tới giờ thi đấu ({at.AddHours(7):HH:mm dd/MM/yyyy}). Báo cáo tỉ số sau khi trận diễn ra.";
        return null;
    }

    // ===== RES-01 (UC-27) =====

    public async Task<ReportSubmissionPageDto?> GetSubmissionPageAsync(int matchId, int captainAccountId)
    {
        var match = await _uow.Repository<Match>().Query()
            .Include(m => m.TeamA).Include(m => m.TeamB).Include(m => m.Tournament)
            .FirstOrDefaultAsync(m => m.MatchId == matchId);
        if (match is null) return null;

        var myTeamId = await ResolveCaptainTeamIdAsync(match, captainAccountId);
        if (myTeamId is null) return null;

        var opponentTeamId = myTeamId == match.TeamAid ? match.TeamBid : match.TeamAid;
        var alreadyReported = await _uow.Repository<MatchReport>()
            .AnyAsync(r => r.MatchId == matchId && r.TeamId == myTeamId.Value);

        bool canSubmit = true;
        string? reason = null;
        if (!OpenMatchStatuses.Contains(match.Status))
        {
            canSubmit = false;
            reason = "Trận đã có kết quả hoặc đang tranh chấp, không thể nộp báo cáo.";
        }
        else if (alreadyReported)
        {
            canSubmit = false;
            reason = "Đội của bạn đã nộp báo cáo cho trận này.";
        }
        else if (NotStartedReason(match, DateTime.UtcNow) is { } notStarted)
        {
            canSubmit = false;
            reason = notStarted;
        }
        else if (ReportDeadline.HasPassed(match.ReportDeadlineAt, DateTime.UtcNow))
        {
            // UC-27 E3 / UC-29: cửa sổ báo cáo đã đóng.
            canSubmit = false;
            reason = ReportDeadline.ClosedMessage;
        }
        else if (opponentTeamId is null)
        {
            canSubmit = false;
            reason = "Trận chưa xác định đủ hai đội.";
        }
        else if (await LiveReportGate.WaitReasonAsync(_uow, match) is { } waitLive)
        {
            canSubmit = false;
            reason = waitLive;
        }

        return new ReportSubmissionPageDto
        {
            MatchId = match.MatchId,
            TournamentId = match.TournamentId,
            TournamentName = match.Tournament.Name,
            BestOf = match.BestOf,
            MyTeamName = (myTeamId == match.TeamAid ? match.TeamA?.Name : match.TeamB?.Name) ?? "",
            OpponentTeamName = (opponentTeamId == match.TeamAid ? match.TeamA?.Name : match.TeamB?.Name) ?? "— chưa xác định —",
            MatchStatus = match.Status,
            ReportDeadlineAt = match.ReportDeadlineAt,
            AlreadyReported = alreadyReported,
            CanSubmit = canSubmit,
            CannotSubmitReason = reason
        };
    }

    public async Task<Result> SubmitReportAsync(int matchId, int captainAccountId, SubmitReportRequest request,
        List<(string Url, string FileType, long? SizeBytes)> evidenceFiles)
    {
        var match = await _uow.Repository<Match>().GetByIdAsync(matchId);
        if (match is null) return Result.Failure("Không tìm thấy trận đấu.");
        if (!OpenMatchStatuses.Contains(match.Status))
            return Result.Failure("Trận đã có kết quả hoặc đang tranh chấp, không thể nộp báo cáo.");

        var myTeamId = await ResolveCaptainTeamIdAsync(match, captainAccountId);
        if (myTeamId is null) return Result.Failure("Bạn không phải đội trưởng của đội nào trong trận này.");
        // Góp ý 19/12: nhánh nháp (chưa khóa) thì chưa đấu, chưa báo cáo.
        if (!await _uow.Repository<Tournament>().AnyAsync(t => t.TournamentId == match.TournamentId && t.BracketLockedAt != null))
            return Result.Failure(BracketGate.NotLockedMessage, StatusCodes.Status409Conflict);

        // Góp ý 29/11: chưa điểm danh / chưa tới giờ thi đấu thì chưa báo cáo được (trước đây trận còn "chờ điểm danh"
        // vẫn nộp được báo cáo, trận nhảy sang "chờ báo cáo" nên như thể đã điểm danh và trọng tài mất phần điểm danh).
        if (NotStartedReason(match, DateTime.UtcNow) is { } notStarted)
            return Result.Failure(notStarted, StatusCodes.Status409Conflict);

        // Góp ý 09/12: trận có trọng tài thì chờ trọng tài nhập xong tỉ số các ván.
        if (await LiveReportGate.WaitReasonAsync(_uow, match) is { } waitLive)
            return Result.Failure(waitLive, StatusCodes.Status409Conflict);

        // UC-30 A2: kết quả trận trước (đưa đội vào trận này) đang bị tranh chấp → trận này tạm đóng băng.
        if (await IsFrozenByUpstreamDisputeAsync(matchId))
            return Result.Failure(FrozenMessage, StatusCodes.Status409Conflict);

        // E1 (MSG-RES-001) — BR-RES-01: đúng một báo cáo cho một đội trong một trận, không sửa/rút lại.
        if (await _uow.Repository<MatchReport>().AnyAsync(r => r.MatchId == matchId && r.TeamId == myTeamId.Value))
            return Result.Failure("Đội của bạn đã nộp báo cáo cho trận này.");

        // E3 (MSG-MAT-002): hết hạn trong lúc đội trưởng đang điền form → từ chối, UC-29 tiếp quản.
        if (ReportDeadline.HasPassed(match.ReportDeadlineAt, DateTime.UtcNow))
            return Result.Failure(ReportDeadline.ClosedMessage);

        // E2 (MSG-RES-003)
        if (evidenceFiles.Count == 0)
            return Result.Failure("Vui lòng đính kèm ảnh hoặc file minh chứng.");

        var (scoreA, scoreB, perGameStored, scoreError) = ReportedScores(request, match, myTeamId.Value);
        if (scoreError is not null) return scoreError;

        // Ghi trong giao dịch có KHÓA DÒNG TRẬN (23/12). Trước đây không khóa nên:
        //  - đội bấm nộp 2 lần gần như cùng lúc (2 tab): cả hai qua bước kiểm "đã nộp chưa", lần sau vấp khóa duy nhất
        //    UQ_MatchReport_TeamMatch của DB → ném lỗi SQL (Visual Studio dừng, người dùng thấy lỗi 500);
        //  - nộp đúng lúc trọng tài xử thua / hệ thống tự mở tranh chấp quá hạn: báo cáo ghi đè trạng thái trận về "Chờ báo cáo".
        // Nay bên tới sau chờ bên trước xong, rồi kiểm lại trạng thái và báo cáo đã có NGAY TRONG khóa → trả câu báo, không ném lỗi.
        await using (var tx = await _uow.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted))
        {
            if (!await MatchStatusGuard.LockIfStatusAsync(_uow, matchId, OpenMatchStatuses))
                return Result.Failure(MatchStatusGuard.ChangedMessage, StatusCodes.Status409Conflict);
            if (await _uow.Repository<MatchReport>().AnyAsync(r => r.MatchId == matchId && r.TeamId == myTeamId.Value))
                return Result.Failure("Đội của bạn đã nộp báo cáo cho trận này.");

            var report = new MatchReport
            {
                MatchId = matchId,
                TeamId = myTeamId.Value,
                ReportedByAccountId = captainAccountId,
                ReportedScoreA = scoreA,
                ReportedScoreB = scoreB,
                PerGameScores = perGameStored,
                Status = "SUBMITTED",
                SubmittedAt = DateTime.UtcNow   // giờ UTC của ứng dụng (mốc "trận xong" của hạn báo cáo), không phụ thuộc múi giờ máy chủ DB
            };
            await _uow.Repository<MatchReport>().AddAsync(report);
            await _uow.SaveChangesAsync(); // cần MatchReportId cho Attachment

            foreach (var f in evidenceFiles)
            {
                await _uow.Repository<Attachment>().AddAsync(new Attachment
                {
                    OwnerType = "MATCH_REPORT",
                    OwnerId = report.MatchReportId,
                    FileUrl = f.Url,
                    FileType = f.FileType,
                    SizeBytes = f.SizeBytes,
                    UploadedByAccountId = captainAccountId
                });
            }

            // Chỉ đổi cột trạng thái (trận đang được theo dõi). KHÔNG gọi Update(match): Update ghi lại MỌI cột bằng giá trị đọc
            // trước khi khóa → đè mất hạn báo cáo / tỉ số mà bên kia vừa ghi.
            match.Status = "WAITING_REPORT";
            await _uow.SaveChangesAsync();
            await tx.CommitAsync();
        }

        var reportCount = await _uow.Repository<MatchReport>().Query().CountAsync(r => r.MatchId == matchId);
        if (reportCount >= 2)
        {
            var sem = MatchReconcileLock.Get(matchId);
            await sem.WaitAsync();
            try { await ReconcileAsync(matchId); }
            finally { sem.Release(); }

            var finalMatch = await _uow.Repository<Match>().GetByIdAsync(matchId);
            if (finalMatch?.Status == "DISPUTED")
                return Result.Success("Đã nộp báo cáo. Kết quả chưa khớp (giữa hai đội, hoặc với tỉ số trọng tài ghi trong trận) — trận đấu đã bị khóa và chuyển cho Trọng tài phân xử.");
            return Result.Success("Đã nộp báo cáo. Hai báo cáo khớp nhau — trận đấu đã được xác nhận tự động.");
        }

        // Đội này đã đánh xong → đội còn lại chỉ còn 15 phút (hoặc hạn theo lịch nếu sớm hơn).
        await ReportDeadlineSync.RecomputeAsync(_uow, match);
        await _uow.SaveChangesAsync();
        return Result.Success(match.ReportDeadlineAt is DateTime dl
            ? $"Đã nộp báo cáo thành công. Chờ đội đối thủ nộp báo cáo (hạn {dl.AddHours(7):HH:mm dd/MM/yyyy})."
            : "Đã nộp báo cáo thành công. Chờ đội đối thủ nộp báo cáo.");
    }

    // Tỉ số của một báo cáo, quy đổi từ góc nhìn đội trưởng (đội tôi / đối thủ) sang đúng cột TeamA / TeamB của trận.
    // Góp ý 30/11: báo cáo theo TỪNG VÁN (M = đội mình, O = đối thủ): hệ thống kiểm đúng luật BoN, tự đếm tỉ số chung cuộc
    // và lưu danh sách ván dạng A/B để khi lệch thì so được từng ván. Không gửi từng ván thì dùng tỉ số chung cuộc (không được hòa).
    private static (int ScoreA, int ScoreB, string? PerGame, Result? Error) ReportedScores(SubmitReportRequest request, Match match, int myTeamId)
    {
        bool iAmA = myTeamId == match.TeamAid;
        if (string.IsNullOrWhiteSpace(request.GameWinners))
        {
            if (request.MyScore == request.OpponentScore)
                return (0, 0, null, Result.FieldFailure(nameof(request.MyScore), TieMessage));
            return iAmA ? (request.MyScore, request.OpponentScore, request.PerGameScores, null)
                        : (request.OpponentScore, request.MyScore, request.PerGameScores, null);
        }

        var mine = iAmA ? 'A' : 'B';
        var opp = iAmA ? 'B' : 'A';
        var tokens = request.GameWinners.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(t => t.ToUpperInvariant()).ToList();
        if (tokens.Count == 0 || tokens.Any(t => t is not ("M" or "O")))
            return (0, 0, null, Result.FieldFailure(nameof(request.GameWinners), "Chọn đội thắng của từng ván."));
        var winners = tokens.Select(t => t == "M" ? mine : opp).ToList();
        if (PerGameResult.Validate(winners, match.BestOf) is { } bad)
            return (0, 0, null, Result.FieldFailure(nameof(request.GameWinners), bad));
        var (a, b) = PerGameResult.Count(winners);
        return (a, b, PerGameResult.ToStored(winners), null);
    }

    // ===== RES-02 (UC-28) =====

    public async Task ReconcileAsync(int matchId)
    {
        Match? match;
        int? advanceTo = null;
        // Góp ý 04/12: khóa dòng trận + kiểm lại trạng thái trong DB (trọng tài có thể vừa xử thua / đấu lại). Đẩy đội thắng
        // sang trận sau làm SAU khi commit (như xử thắng trắng).
        await using (var tx = await _uow.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted))
        {
            if (!await MatchStatusGuard.LockIfStatusAsync(_uow, matchId, "WAITING_REPORT")) return;
            match = await _uow.Repository<Match>().GetByIdAsync(matchId);
            if (match is null) return;
            advanceTo = await ReconcileLockedAsync(match);
            await tx.CommitAsync();
        }
        if (advanceTo is int winner) await AdvanceWinnerAsync(match, winner);
    }

    // Trả đội thắng cần đẩy sang trận sau (null = mở tranh chấp / chưa đủ báo cáo).
    private async Task<int?> ReconcileLockedAsync(Match match)
    {
        var matchId = match.MatchId;
        var reports = await _uow.Repository<MatchReport>().Query()
            .Where(r => r.MatchId == matchId).ToListAsync();
        if (reports.Count < 2) return null;

        var repA = reports[0];
        var repB = reports[1];
        bool agree = repA.ReportedScoreA == repB.ReportedScoreA && repA.ReportedScoreB == repB.ReportedScoreB;
        // Góp ý 04/12: trọng tài đã ghi đủ kết quả từng ván (Tỉ số trực tiếp) thì hai báo cáo khớp nhau vẫn phải khớp với bản ghi
        // của trọng tài (trước đây chỉ so hai đội với nhau: trọng tài ghi 2-0, hai đội cùng báo 2-1 vẫn tự xác nhận 2-1).
        var live = await LiveGameWinnersAsync(match);
        if (agree && live is not null && !SameAsLive(repA, live))
        {
            var (la, lb) = PerGameResult.Count(live);
            await OpenConflictDisputeAsync(match, reports,
                $"Trận #{match.MatchId}: hai đội cùng báo {repA.ReportedScoreA}-{repA.ReportedScoreB} nhưng kết quả từng ván trọng tài ghi trực tiếp là {la}-{lb}. Trận đã bị khóa, cần kiểm tra minh chứng và phân xử.",
                $"Trận #{match.MatchId}: báo cáo của hai đội không khớp với kết quả trọng tài ghi trong trận nên trận chuyển sang tranh chấp. Trọng tài sẽ xem bằng chứng và ra phán quyết; kết quả sẽ được thông báo cho cả hai đội.");
            return null;
        }

        if (agree)
            return await VerifyAgreedReportsAsync(match, repA, repB, reports);

        if (live is not null)
        {
            // 14/12 (chốt TH4, TH5 của nhóm): hai báo cáo lệch nhau thì LUÔN mở tranh chấp, kể cả khi trọng tài đã ghi tỉ số
            // trực tiếp. Trước đây hệ thống tự xác nhận theo trọng tài (góp ý 30/11) nên đội nhận tin "lệch" còn trọng tài thấy
            // trận đã chốt đúng như mình ghi ("khớp"), không có tranh chấp nào. Nay nói rõ đội nào khớp / lệch với trọng tài.
            var detail = await LiveConflictDetailAsync(match, reports, live);
            await OpenConflictDisputeAsync(match, reports,
                $"Trận #{match.MatchId}: {detail}. Trận đã bị khóa, mở hồ sơ tranh chấp để phân xử.",
                $"Trận #{match.MatchId}: kết quả lệch — {detail}. Trận chuyển sang tranh chấp; trọng tài sẽ xem bằng chứng và ra phán quyết, kết quả sẽ được thông báo cho cả hai đội.");
            return null;
        }

        await OpenConflictDisputeAsync(match, reports,
            $"Trận #{match.MatchId}: hai đội trưởng báo tỉ số khác nhau. Trận đã bị khóa, mở hồ sơ tranh chấp để phân xử.",
            $"Trận #{match.MatchId}: báo cáo tỉ số của hai đội không khớp nên trận chuyển sang tranh chấp. Trọng tài sẽ xem bằng chứng và ra phán quyết; kết quả sẽ được thông báo cho cả hai đội.");
        return null;
    }

    // UC-28 bước chính: hai báo cáo mù khớp nhau → trận Đã xác nhận, ghi nhật ký, trả đội thắng để đẩy sang trận sau.
    private async Task<int?> VerifyAgreedReportsAsync(Match match, MatchReport repA, MatchReport repB, List<MatchReport> reports)
    {
        match.ScoreA = repA.ReportedScoreA;
        match.ScoreB = repA.ReportedScoreB;
        match.WinnerTeamId = repA.ReportedScoreA > repA.ReportedScoreB ? match.TeamAid : match.TeamBid;
        match.Status = "VERIFIED";
        match.ResultSource = "AUTO_MATCHED";
        match.VerifiedAt = DateTime.UtcNow;
        _uow.Repository<Match>().Update(match);

        foreach (var r in reports) { r.Status = "MATCHED"; _uow.Repository<MatchReport>().Update(r); }

        await _uow.Repository<AuditLog>().AddAsync(new AuditLog
        {
            ActorAccountId = null,
            TournamentId = match.TournamentId,
            ActionType = "AUTO_VERIFY",
            ObjectType = "MATCH",
            ObjectId = match.MatchId,
            AfterValue = $"ScoreA={match.ScoreA};ScoreB={match.ScoreB};WinnerTeamId={match.WinnerTeamId}",
            Reason = "Hai báo cáo mù khớp nhau."
        });

        // Hai báo cáo cùng danh sách ván → ghi kết quả từng ván của trận (MatchGame) để xem lại.
        var gA = PerGameResult.ParseStored(repA.PerGameScores);
        var gB = PerGameResult.ParseStored(repB.PerGameScores);
        if (gA is not null && gB is not null && gA.SequenceEqual(gB)) await SaveGameWinnersAsync(match, gA, null);

        await _uow.SaveChangesAsync();
        return match.WinnerTeamId;
    }

    // Câu giải thích hai báo cáo lệch nhau khi trọng tài đã ghi tỉ số từng ván: TH5 một đội khớp trọng tài, TH4 cả hai đều lệch.
    private async Task<string> LiveConflictDetailAsync(Match match, List<MatchReport> reports, List<char> live)
    {
        var (la, lb) = PerGameResult.Count(live);
        var names = await _uow.Repository<Team>().Query().AsNoTracking()
            .Where(t => t.TeamId == match.TeamAid || t.TeamId == match.TeamBid)
            .ToDictionaryAsync(t => t.TeamId, t => t.Name);
        string Name(int teamId) => names.TryGetValue(teamId, out var n) ? n : "Một đội";
        string Claim(MatchReport r) => $"{r.ReportedScoreA}-{r.ReportedScoreB}";

        var okRep = reports.FirstOrDefault(r => SameAsLive(r, live));
        if (okRep is not null)
        {
            var wrong = reports.First(r => r != okRep);
            return $"báo cáo của {Name(okRep.TeamId)} ({Claim(okRep)}) khớp kết quả trọng tài ghi trong trận ({la}-{lb}), " +
                   $"còn báo cáo của {Name(wrong.TeamId)} ({Claim(wrong)}) bị lệch";
        }
        return $"hai đội báo khác nhau ({Name(reports[0].TeamId)} {Claim(reports[0])}, {Name(reports[1].TeamId)} {Claim(reports[1])}) " +
               $"và đều lệch kết quả trọng tài ghi trong trận ({la}-{lb})";
    }

    // Báo cáo (đã khớp giữa hai đội) có giống kết quả từng ván trọng tài ghi không: cùng tỉ số chung cuộc, và nếu báo cáo
    // có danh sách từng ván thì cùng đội thắng từng ván.
    private static bool SameAsLive(MatchReport report, List<char> live)
    {
        var (la, lb) = PerGameResult.Count(live);
        if (report.ReportedScoreA != la || report.ReportedScoreB != lb) return false;
        return PerGameResult.ParseStored(report.PerGameScores) is not { } games || games.SequenceEqual(live);
    }

    // UC-28 A1: khóa trận, mở tranh chấp "báo cáo lệch nhau", báo trọng tài (không có thì Ban tổ chức) và hai đội.
    private async Task OpenConflictDisputeAsync(Match match, List<MatchReport> reports, string adjudicatorBody, string teamsBody)
    {
        match.Status = "DISPUTED";
        _uow.Repository<Match>().Update(match);
        foreach (var r in reports) { r.Status = "CONFLICTING"; _uow.Repository<MatchReport>().Update(r); }

        var dispute = new Dispute
        {
            MatchId = match.MatchId,
            OpenReason = "CONFLICTING_REPORT",
            Status = "OPEN"
        };
        await _uow.Repository<Dispute>().AddAsync(dispute);
        await _uow.SaveChangesAsync();
        await NotifyAdjudicatorAsync(match, "Tranh chấp mới: kết quả không khớp", adjudicatorBody, dispute.DisputeId);
        // Hai đội (đội trưởng + thành viên) biết trận của mình đang tranh chấp, chờ trọng tài phán quyết.
        await NotifyTeamsAsync(match, "DISPUTE", "Trận đấu đang tranh chấp", teamsBody, "/result/history.html?matchId=" + match.MatchId);
        await _uow.SaveChangesAsync();
    }

    // Kết quả từng ván trọng tài/BTC ghi trực tiếp (bảng MatchGame, mục Tỉ số trực tiếp), dạng A/B liên tục từ ván 1.
    // Trả null nếu chưa ghi đủ để phân thắng thua theo luật BoN.
    private async Task<List<char>?> LiveGameWinnersAsync(Match match)
    {
        var games = await _uow.Repository<MatchGame>().Query().AsNoTracking()
            .Where(g => g.MatchId == match.MatchId && g.WinnerTeamId != null)
            .OrderBy(g => g.GameNo).Select(g => new { g.GameNo, g.WinnerTeamId }).ToListAsync();
        var list = new List<char>();
        foreach (var g in games)
        {
            if (g.GameNo != list.Count + 1) break;   // thiếu ván giữa chừng → dừng
            if (g.WinnerTeamId == match.TeamAid) list.Add('A');
            else if (g.WinnerTeamId == match.TeamBid) list.Add('B');
            else return null;
        }
        return list.Count > 0 && PerGameResult.Validate(list, match.BestOf) is null ? list : null;
    }

    // Ghi kết quả từng ván chốt cuối vào MatchGame (ván có sẵn thì cập nhật đội thắng, ván thừa thì bỏ đội thắng).
    private async Task SaveGameWinnersAsync(Match match, IReadOnlyList<char> winners, int? byAccountId)
    {
        var existing = await _uow.Repository<MatchGame>().Query().Where(g => g.MatchId == match.MatchId).ToListAsync();
        for (var i = 0; i < winners.Count; i++)
        {
            var winner = winners[i] == 'A' ? match.TeamAid : match.TeamBid;
            var row = existing.FirstOrDefault(g => g.GameNo == i + 1);
            if (row is null)
                await _uow.Repository<MatchGame>().AddAsync(new MatchGame { MatchId = match.MatchId, GameNo = i + 1, WinnerTeamId = winner, UpdatedByAccountId = byAccountId, UpdatedAt = DateTime.UtcNow });
            else if (row.WinnerTeamId != winner)
            {
                row.WinnerTeamId = winner; row.UpdatedByAccountId = byAccountId; row.UpdatedAt = DateTime.UtcNow;
                _uow.Repository<MatchGame>().Update(row);
            }
        }
        foreach (var extra in existing.Where(g => g.GameNo > winners.Count && g.WinnerTeamId != null))
        {
            extra.WinnerTeamId = null; extra.UpdatedByAccountId = byAccountId; extra.UpdatedAt = DateTime.UtcNow;
            _uow.Repository<MatchGame>().Update(extra);
        }
    }

    // ===== RES-03 (UC-29) — đóng cửa sổ báo cáo khi quá hạn =====
    // Trận đang đánh (READY/LIVE, chưa có báo cáo) hoặc đã có đúng một báo cáo (WAITING_REPORT).
    // PENDING không thuộc job này: chưa đủ hai đội check-in là việc của UC-23 (xử thua do vắng mặt).
    private static readonly string[] ReportableStatuses = { "READY", "LIVE", "WAITING_REPORT" };

    public async Task<IReadOnlyList<int>> GetOverdueReportMatchIdsAsync(DateTime nowUtc, CancellationToken ct = default)
    {
        // Chỉ trận CÓ hạn: trận xếp giờ trước khi có RES-03 không có hạn nên không bị tự đóng.
        return await _uow.Repository<Match>().Query()
            .Where(m => m.ReportDeadlineAt != null && m.ReportDeadlineAt <= nowUtc && ReportableStatuses.Contains(m.Status))
            .OrderBy(m => m.ReportDeadlineAt)
            .Select(m => m.MatchId)
            .Take(100)
            .ToListAsync(ct);
    }

    // Trả về true khi đã đóng cửa sổ và mở tranh chấp. Gọi trong MatchReconcileLock để không chen với
    // lần đối chiếu của RES-02 khi đội thứ hai nộp đúng lúc hết hạn.
    public async Task<bool> CloseReportWindowAsync(int matchId, DateTime nowUtc, CancellationToken ct = default)
    {
        var sem = MatchReconcileLock.Get(matchId);
        await sem.WaitAsync(ct);
        try
        {
            Match? match;
            int? advanceTo = null;
            await using (var tx = await _uow.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, ct))
            {
                // E1 + góp ý 04/12: khóa dòng trận và kiểm lại trạng thái NGAY TRONG DB — giữa lúc quét và lúc xử lý, trọng tài /
                // BTC có thể đã xử thua, đấu lại, phân xử. Bên kia đang ghi thì chờ nó xong rồi mới kiểm.
                if (!await MatchStatusGuard.LockIfStatusAsync(_uow, matchId, ReportableStatuses, ct)) return false;
                match = await _uow.Repository<Match>().Query()
                    .Include(m => m.Tournament).Include(m => m.TeamA).Include(m => m.TeamB)
                    .FirstOrDefaultAsync(m => m.MatchId == matchId, ct);
                if (match is null || !ReportableStatuses.Contains(match.Status)
                    || !ReportDeadline.HasPassed(match.ReportDeadlineAt, nowUtc))
                    return false;

                var reports = await _uow.Repository<MatchReport>().Query()
                    .Where(r => r.MatchId == matchId).ToListAsync(ct);
                if (reports.Count >= 2) return false; // đủ hai bản thì RES-02 đối chiếu, không phải quá hạn

                // BR-RES-07: mỗi trận chỉ một tranh chấp đang mở.
                if (await _uow.Repository<Dispute>().AnyAsync(d => d.MatchId == matchId && d.Status != "RESOLVED" && d.Status != "CLOSED"))
                    return false;

                // Góp ý 04/12 (TH1, TH3 của nhóm): trọng tài đã ghi đủ kết quả từng ván ở Tỉ số trực tiếp thì hệ thống tự chốt khi
                //   - không đội nào nộp, hoặc
                //   - chỉ một đội nộp và báo cáo đó khớp kết quả trọng tài ghi.
                // Còn lại (trọng tài không ghi, hoặc báo cáo duy nhất khác trọng tài) → tranh chấp "Quá hạn báo cáo" như cũ.
                var live = await LiveGameWinnersAsync(match);
                if (live is not null && (reports.Count == 0 || SameAsLive(reports[0], live)))
                {
                    await VerifyByRefereeAfterTimeoutAsync(match, reports, live, nowUtc);
                    advanceTo = match.WinnerTeamId;
                }
                else
                {
                    match.Status = "DISPUTED";
                    // A1: không đội nào nộp thì tranh chấp mở mà không kèm báo cáo nào.
                    var dispute = new Dispute { MatchId = matchId, OpenReason = "REPORT_TIMEOUT", Status = "OPEN", AppealStatus = "NONE", OpenedAt = nowUtc };
                    await _uow.Repository<Dispute>().AddAsync(dispute);
                    await _uow.SaveChangesAsync(); // cần DisputeId cho đường dẫn trong thông báo

                    await NotifyReportTimeoutAsync(match, reports, dispute.DisputeId, nowUtc);
                    await _uow.SaveChangesAsync();
                }
                await tx.CommitAsync(ct);
            }
            if (advanceTo is int winner) await AdvanceWinnerAsync(match, winner);
            return true;
        }
        finally { sem.Release(); }
    }

    private const string MissedReportMessage = "Đội bạn không nộp báo cáo kết quả đúng hạn nên không thể khiếu nại trận này.";

    // Đội đã để hết hạn báo cáo mà không nộp (trận có hạn, hạn đã qua, đội không có báo cáo nào).
    private async Task<bool> MissedReportAsync(Match match, int teamId)
        => ReportDeadline.HasPassed(match.ReportDeadlineAt, DateTime.UtcNow)
           && !await _uow.Repository<MatchReport>().AnyAsync(r => r.MatchId == match.MatchId && r.TeamId == teamId);

    // Hết hạn báo cáo, trọng tài đã ghi đủ kết quả từng ván: chốt theo bản ghi đó (chưa lưu đẩy đội thắng — làm sau commit).
    private async Task VerifyByRefereeAfterTimeoutAsync(Match match, List<MatchReport> reports, List<char> live, DateTime nowUtc)
    {
        var (la, lb) = PerGameResult.Count(live);
        match.ScoreA = la;
        match.ScoreB = lb;
        match.WinnerTeamId = la > lb ? match.TeamAid : match.TeamBid;
        match.Status = "VERIFIED";
        match.ResultSource = "VAR_RULING";
        match.VerifiedAt = nowUtc;
        foreach (var r in reports) r.Status = "MATCHED";

        string teamA = match.TeamA?.Name ?? "Đội A", teamB = match.TeamB?.Name ?? "Đội B";
        string missing = reports.Count == 0
            ? "cả hai đội đều không nộp báo cáo"
            : $"chỉ {(reports[0].TeamId == match.TeamAid ? teamA : teamB)} nộp báo cáo (khớp kết quả trọng tài), {(reports[0].TeamId == match.TeamAid ? teamB : teamA)} không nộp";
        await _uow.Repository<AuditLog>().AddAsync(new AuditLog
        {
            ActorAccountId = null, TournamentId = match.TournamentId, ActionType = "AUTO_VERIFY", ObjectType = "MATCH", ObjectId = match.MatchId,
            AfterValue = $"ScoreA={la};ScoreB={lb};WinnerTeamId={match.WinnerTeamId};Games={PerGameResult.ToStored(live)}",
            Reason = $"Hết hạn báo cáo, {missing}; hệ thống xác nhận theo kết quả từng ván trọng tài ghi trực tiếp trong trận."
        });
        await NotifyTeamsAsync(match, "MATCH_RESULT", "Kết quả trận đã được xác nhận",
            $"Trận {teamA} vs {teamB}: hết hạn báo cáo, {missing}. Hệ thống xác nhận theo kết quả trọng tài ghi trong trận — tỉ số {la}-{lb}. Đội không nộp báo cáo đúng hạn không khiếu nại được kết quả này.",
            "/match/detail.html?id=" + match.MatchId);
        await _uow.SaveChangesAsync();
    }

    private async Task NotifyReportTimeoutAsync(Match match, List<MatchReport> reports, int disputeId, DateTime nowUtc)
    {
        string teamA = match.TeamA?.Name ?? "Đội A", teamB = match.TeamB?.Name ?? "Đội B";
        string label = $"{teamA} vs {teamB} ({match.Tournament.Name})";
        string deadline = match.ReportDeadlineAt!.Value.AddHours(7).ToString("HH:mm dd/MM/yyyy");

        // Bước 4: nói rõ trận dừng vì THIẾU báo cáo, và đội nào thiếu.
        string missing = reports.Count == 0
            ? "cả hai đội đều chưa nộp báo cáo kết quả"
            : $"đội {(reports[0].TeamId == match.TeamAid ? teamB : teamA)} chưa nộp báo cáo kết quả " +
              $"(đội {(reports[0].TeamId == match.TeamAid ? teamA : teamB)} đã nộp)";
        string adjudicatorRole = match.RefereeAccountId.HasValue ? "Trọng tài" : "Ban tổ chức";

        var sent = new HashSet<int>();
        async Task Send(int? accountId, string title, string body, string link)
        {
            if (accountId is not int id || !sent.Add(id)) return;
            await _uow.Repository<Notification>().AddAsync(new Notification
            {
                AccountId = id,
                NotificationType = "DISPUTE",
                Title = title,
                Body = body.Length > 1000 ? body[..1000] : body,
                LinkUrl = link,
                Channel = "IN_APP",
                IsRead = false,
                SentAt = nowUtc
            });
        }

        // Bước 3: báo người phân xử — Trọng tài được gán, không có thì Ban tổ chức.
        int adjudicator = match.RefereeAccountId ?? match.Tournament.OrganizerAccountId;
        await Send(adjudicator, "Tranh chấp mới: quá hạn báo cáo",
            $"Trận {label} đã hết hạn báo cáo lúc {deadline} nhưng {missing}. Trận đã chuyển sang tranh chấp, cần bạn phân xử.",
            "/result/dispute.html?id=" + disputeId);
        // Hậu điều kiện: Ban tổ chức luôn được báo, kể cả khi trận đã có trọng tài.
        await Send(match.Tournament.OrganizerAccountId, "Trận quá hạn báo cáo",
            $"Trận {label} đã hết hạn báo cáo lúc {deadline} nhưng {missing}. Trận đã chuyển cho {adjudicatorRole} phân xử.",
            "/result/evidence.html?matchId=" + match.MatchId);

        var captainBody = $"Trận {label} đã dừng vì thiếu báo cáo: hết hạn lúc {deadline} nhưng {missing}. " +
                          $"Báo cáo thiếu không tự quyết định kết quả — {adjudicatorRole} sẽ phân xử.";
        await Send(match.TeamA?.CaptainAccountId, "Trận đã dừng vì thiếu báo cáo", captainBody, "/result/evidence.html?matchId=" + match.MatchId);
        await Send(match.TeamB?.CaptainAccountId, "Trận đã dừng vì thiếu báo cáo", captainBody, "/result/evidence.html?matchId=" + match.MatchId);
    }

    // Đẩy đội thắng lên vị trí ở vòng trên — cùng logic với BracketService (trước đây là cầu nối
    // tạm PickWinner, giờ RES-02/RES-07 gọi trực tiếp vì đã có luồng kết quả thật).
    private async Task AdvanceWinnerAsync(Match match, int winnerTeamId)
    {
        var node = await _uow.Repository<BracketNode>().GetByIdAsync(match.BracketNodeId);
        if (node is null) return;
        if (node.StageType == "KNOCKOUT" && DoubleElimination.IsDoubleElimination(await _uow.Repository<Tournament>().Query()
                .Where(t => t.TournamentId == match.TournamentId).Select(t => t.Format).FirstOrDefaultAsync()))
        {
            await AdvanceDoubleEliminationAsync(match, node, winnerTeamId);
            return;
        }
        if (node.ParentNodeId is null) return;

        var parentMatch = await _uow.Repository<Match>().Query()
            .FirstOrDefaultAsync(m => m.BracketNodeId == node.ParentNodeId.Value);
        if (parentMatch is null) return;

        bool isLeftChild = (node.PositionInRound ?? 1) % 2 == 1;
        if (isLeftChild) parentMatch.TeamAid = winnerTeamId; else parentMatch.TeamBid = winnerTeamId;
        _uow.Repository<Match>().Update(parentMatch);
        await _uow.SaveChangesAsync();

        // Nhánh bên kia của trận sau đã bị hủy xử thua cả hai đội → không còn đối thủ: đội vừa lên thắng trắng và đi tiếp.
        var sibling = await _uow.Repository<BracketNode>().Query()
            .FirstOrDefaultAsync(n => n.ParentNodeId == node.ParentNodeId && n.BracketNodeId != node.BracketNodeId && !n.IsBye);
        if (sibling is null) return;
        var siblingMatch = await _uow.Repository<Match>().Query().FirstOrDefaultAsync(m => m.BracketNodeId == sibling.BracketNodeId);
        if (siblingMatch is not null && IsDoubleLoss(siblingMatch) && IsUndecided(parentMatch))
            await AwardByeWalkoverAsync(parentMatch, winnerTeamId);
    }

    // ===== Hủy trận, xử thua cả hai đội =====
    // Trận CANCELLED + ResultSource WALKOVER + không có đội thắng (CK_Match_Source cho phép, không cần đổi DB).
    public static bool IsDoubleLoss(Match m) => m.Status == "CANCELLED" && m.ResultSource == "WALKOVER" && m.WinnerTeamId is null;
    public static bool OpenStatus(string status) => OpenMatchStatuses.Contains(status);
    private static bool IsUndecided(Match m) => m.WinnerTeamId is null && m.Status is "PENDING" or "READY";

    // Không ai từ trận bị hủy đi tiếp: đội ở nhánh còn lại của trận sau (nếu đã có) thắng trắng; nhánh còn lại cũng bị
    // hủy thì trận sau cũng bị hủy và lan tiếp lên trên; nhánh còn lại chưa đánh thì chờ — đội thắng ở đó lên sẽ thắng trắng.
    public async Task PropagateDoubleLossAsync(int matchId)
    {
        var match = await _uow.Repository<Match>().GetByIdAsync(matchId);
        if (match is null) return;
        var node = await _uow.Repository<BracketNode>().GetByIdAsync(match.BracketNodeId);
        if (node is null || node.StageType != "KNOCKOUT" || node.ParentNodeId is null) return;
        var parent = await _uow.Repository<Match>().Query().FirstOrDefaultAsync(m => m.BracketNodeId == node.ParentNodeId.Value);
        if (parent is null || !IsUndecided(parent)) return;

        bool isLeftChild = (node.PositionInRound ?? 1) % 2 == 1;
        int? other = isLeftChild ? parent.TeamBid : parent.TeamAid;
        if (isLeftChild) parent.TeamAid = null; else parent.TeamBid = null;

        if (other is int team)
        {
            await AwardByeWalkoverAsync(parent, team);
            return;
        }
        var sibling = await _uow.Repository<BracketNode>().Query()
            .FirstOrDefaultAsync(n => n.ParentNodeId == node.ParentNodeId && n.BracketNodeId != node.BracketNodeId && !n.IsBye);
        var siblingMatch = sibling is null ? null
            : await _uow.Repository<Match>().Query().FirstOrDefaultAsync(m => m.BracketNodeId == sibling.BracketNodeId);
        if (siblingMatch is not null && IsDoubleLoss(siblingMatch))
        {
            parent.Status = "CANCELLED"; parent.ResultSource = "WALKOVER"; parent.WinnerTeamId = null;
            parent.VerifiedAt = DateTime.UtcNow;
            _uow.Repository<Match>().Update(parent);
            await _uow.Repository<AuditLog>().AddAsync(new AuditLog
            {
                ActorAccountId = null, TournamentId = parent.TournamentId, ActionType = "WALKOVER", ObjectType = "MATCH",
                ObjectId = parent.MatchId, AfterValue = "Status=CANCELLED; DoubleLoss=AUTO",
                Reason = "Tự động: cả hai trận trước đều bị hủy xử thua cả hai đội nên trận này không còn đội nào."
            });
            await _uow.SaveChangesAsync();
            await PropagateDoubleLossAsync(parent.MatchId);
            return;
        }
        _uow.Repository<Match>().Update(parent);
        await _uow.SaveChangesAsync();
    }

    // Trận sau chỉ còn một đội vì đối thủ đến từ trận bị hủy → xử thắng trắng cho đội đó (người thực hiện = hệ thống).
    private async Task AwardByeWalkoverAsync(Match parent, int teamId)
    {
        parent.Status = "WALKOVER"; parent.ResultSource = "WALKOVER"; parent.WinnerTeamId = teamId;
        _uow.Repository<Match>().Update(parent);
        await _uow.Repository<AuditLog>().AddAsync(new AuditLog
        {
            ActorAccountId = null, TournamentId = parent.TournamentId, ActionType = "WALKOVER", ObjectType = "MATCH",
            ObjectId = parent.MatchId, AfterValue = $"WinnerTeamId={teamId}; Cause=OPPONENT_MATCH_CANCELLED",
            Reason = "Tự động: trận cung cấp đối thủ đã bị hủy, xử thua cả hai đội."
        });
        var captain = await _uow.Repository<Team>().Query().Where(t => t.TeamId == teamId).Select(t => (int?)t.CaptainAccountId).FirstOrDefaultAsync();
        if (captain is int cap)
            await AddNotificationAsync(cap, "MATCH_RESULT", "Đội bạn thắng trắng",
                $"Trận cung cấp đối thủ cho trận #{parent.MatchId} đã bị hủy và xử thua cả hai đội, nên đội bạn thắng trắng và đi tiếp.",
                "/match/detail.html?id=" + parent.MatchId);
        await _uow.SaveChangesAsync();
        await AdvanceWinnerAsync(parent, teamId);
    }

    private async Task<Dictionary<int, string>> TeamNamesAsync(Match match) =>
        await _uow.Repository<Team>().Query().Where(t => t.TeamId == match.TeamAid || t.TeamId == match.TeamBid)
            .ToDictionaryAsync(t => t.TeamId, t => t.Name);

    private Task AddNotificationAsync(int accountId, string type, string title, string body, string link)
        => _uow.Repository<Notification>().AddAsync(new Notification
        {
            AccountId = accountId, NotificationType = type, Title = title,
            Body = body.Length > 1000 ? body[..1000] : body, LinkUrl = link,
            Channel = "IN_APP", IsRead = false, SentAt = DateTime.UtcNow
        });

    // Tiêu đề tin phán quyết: tranh chấp do một đội cắm cờ (khiếu nại) giữ tiêu đề cũ (góp ý 25/11); hai báo cáo lệch nhau hay
    // quá hạn báo cáo thì đây là phán quyết của trọng tài (28/11).
    private static string RulingTitle(Dispute d) => d.OpenReason == "FLAGGED" ? "Khiếu nại trận đấu đã được xử lý" : "Trọng tài đã ra phán quyết trận đấu";

    // Báo cả hai đội của trận: đội trưởng và mọi thành viên đang hoạt động (tranh chấp mở, phán quyết, kết luận khiếu nại).
    // 28/11: trước đây chỉ báo đội trưởng, thành viên không biết trận của đội mình đang tranh chấp / đã có phán quyết.
    private async Task NotifyTeamsAsync(Match match, string type, string title, string body, string link)
    {
        var captains = await _uow.Repository<Team>().Query()
            .Where(t => t.TeamId == match.TeamAid || t.TeamId == match.TeamBid)
            .Select(t => t.CaptainAccountId).ToListAsync();
        var members = await _uow.Repository<TeamMember>().Query()
            .Where(m => (m.TeamId == match.TeamAid || m.TeamId == match.TeamBid) && m.Status == "ACTIVE")
            .Select(m => m.AccountId).ToListAsync();
        foreach (var to in captains.Concat(members).Distinct()) await AddNotificationAsync(to, type, title, body, link);
    }

    // BRK-05 Loại kép: đội thắng đi tiếp theo ParentNodeId; đội thua ở nhánh thắng rơi xuống nhánh thua
    // (thua ở nhánh thua hoặc chung kết tổng là bị loại). Ô đích tính xác định (DoubleElimination.Layout), nên
    // phán quyết lại (VAR, khiếu nại) chỉ ghi đè đúng hai ô đó.
    private async Task AdvanceDoubleEliminationAsync(Match match, BracketNode node, int winnerTeamId)
    {
        var nodes = await _uow.Repository<BracketNode>().Query()
            .Where(n => n.TournamentId == match.TournamentId && n.StageType == "KNOCKOUT").ToListAsync();
        var layout = new DoubleElimination.Layout(nodes);
        int? loserTeamId = match.TeamAid == winnerTeamId ? match.TeamBid : match.TeamAid;

        async Task Place(DoubleElimination.Slot? slot, int teamId)
        {
            if (slot is null) return;
            var target = await _uow.Repository<Match>().Query().FirstOrDefaultAsync(m => m.BracketNodeId == slot.Node.BracketNodeId);
            if (target is null) return;
            if (slot.SideA) target.TeamAid = teamId; else target.TeamBid = teamId;
            _uow.Repository<Match>().Update(target);
        }

        await Place(layout.WinnerTo(node), winnerTeamId);
        if (loserTeamId is int loser) await Place(layout.LoserTo(node), loser);
        await _uow.SaveChangesAsync();
    }

    // ===== UC-30 A2: đóng băng vị trí phía sau của trận đang tranh chấp =====
    public const string FrozenMessage = "Kết quả trận trước đưa đội vào trận này đang bị tranh chấp, trận tạm đóng băng cho tới khi có phán quyết.";

    public async Task<bool> IsFrozenByUpstreamDisputeAsync(int matchId)
    {
        var tid = await _uow.Repository<Match>().Query().Where(m => m.MatchId == matchId).Select(m => (int?)m.TournamentId).FirstOrDefaultAsync();
        if (tid is null) return false;
        var disputed = await _uow.Repository<Match>().Query()
            .Where(m => m.TournamentId == tid && m.Status == "DISPUTED" && m.WinnerTeamId != null && m.MatchId != matchId)
            .ToListAsync();
        foreach (var d in disputed)
            if ((await DownstreamSlotsAsync(d)).Any(s => s.Target.MatchId == matchId)) return true;
        return false;
    }

    // UC-28 A1 / UC-30 bước 4: báo người phân xử. Ban tổ chức LUÔN nhận tin (góp ý 25/11: có đội khiếu nại thì phải
    // có tin nhắn cho BTC); trận có trọng tài thì trọng tài cũng nhận.
    private async Task NotifyAdjudicatorAsync(Match match, string title, string body, int disputeId)
    {
        var organizerId = await _uow.Repository<Tournament>().Query().Where(t => t.TournamentId == match.TournamentId)
            .Select(t => t.OrganizerAccountId).FirstAsync();
        foreach (var to in new[] { organizerId, match.RefereeAccountId }.Where(x => x.HasValue).Select(x => x!.Value).Distinct())
            await AddNotificationAsync(to, "DISPUTE", title, body, "/result/dispute.html?id=" + disputeId);
    }

    // ===== UC-26: gỡ kết quả đã đẩy sang trận sau =====
    private static bool Played(Match m) =>
        m.WinnerTeamId != null || m.ScoreA != null || m.ScoreB != null || (m.Status != "PENDING" && m.Status != "READY");

    public async Task<IReadOnlyList<Match>> RevertAdvancementAsync(int matchId, bool apply)
    {
        var reset = new List<Match>();
        await RevertAsync(matchId, apply, reset, new HashSet<int>());
        if (apply) await _uow.SaveChangesAsync();
        return reset;
    }

    // Các ô (trận, phía A?, đội) mà kết quả của trận này đã ghi đội vào.
    private async Task<List<(Match Target, bool SideA, int TeamId)>> DownstreamSlotsAsync(Match match)
    {
        var slots = new List<(Match, bool, int)>();
        if (match.WinnerTeamId is not int winner) return slots;
        int? loser = match.TeamAid == winner ? match.TeamBid : match.TeamAid;
        var node = await _uow.Repository<BracketNode>().GetByIdAsync(match.BracketNodeId);
        if (node is null || node.StageType != "KNOCKOUT") return slots;   // vòng bảng: không đẩy ai, bảng điểm tự tính lại

        async Task Add(int nodeId, bool sideA, int team)
        {
            var t = await _uow.Repository<Match>().Query().FirstOrDefaultAsync(m => m.BracketNodeId == nodeId);
            if (t is not null && (sideA ? t.TeamAid : t.TeamBid) == team) slots.Add((t, sideA, team));
        }

        var format = await _uow.Repository<Tournament>().Query().Where(t => t.TournamentId == match.TournamentId).Select(t => t.Format).FirstOrDefaultAsync();
        if (DoubleElimination.IsDoubleElimination(format))
        {
            var nodes = await _uow.Repository<BracketNode>().Query()
                .Where(n => n.TournamentId == match.TournamentId && n.StageType == "KNOCKOUT").ToListAsync();
            var layout = new DoubleElimination.Layout(nodes);
            if (layout.WinnerTo(node) is { } w) await Add(w.Node.BracketNodeId, w.SideA, winner);
            if (loser is int l && layout.LoserTo(node) is { } ls) await Add(ls.Node.BracketNodeId, ls.SideA, l);
            return slots;
        }
        if (node.ParentNodeId is int parentId)
        {
            await Add(parentId, (node.PositionInRound ?? 1) % 2 == 1, winner);
            // Đội thua bán kết vào trận tranh hạng Ba (cùng vòng với chung kết, vị trí 2, không có nút cha).
            var parent = await _uow.Repository<BracketNode>().GetByIdAsync(parentId);
            if (loser is int l && parent is not null && parent.ParentNodeId is null)
            {
                var third = await _uow.Repository<BracketNode>().Query().FirstOrDefaultAsync(n => n.TournamentId == match.TournamentId
                    && n.StageType == "KNOCKOUT" && n.StageNo == parent.StageNo && n.RoundNo == parent.RoundNo
                    && n.PositionInRound == 2 && n.ParentNodeId == null);
                if (third is not null)
                {
                    var tm = await _uow.Repository<Match>().Query().FirstOrDefaultAsync(m => m.BracketNodeId == third.BracketNodeId);
                    if (tm is not null && tm.TeamAid == l) slots.Add((tm, true, l));
                    else if (tm is not null && tm.TeamBid == l) slots.Add((tm, false, l));
                }
            }
        }
        return slots;
    }

    private async Task RevertAsync(int matchId, bool apply, List<Match> reset, HashSet<int> seen)
    {
        if (!seen.Add(matchId)) return;
        var match = await _uow.Repository<Match>().GetByIdAsync(matchId);
        if (match is null) return;
        foreach (var (target, sideA, _) in await DownstreamSlotsAsync(match))
        {
            if (Played(target))
            {
                // A2: trận phía sau đã đánh trên kết quả sắp hủy → hủy luôn (đệ quy trước khi xóa đội thắng của nó).
                await RevertAsync(target.MatchId, apply, reset, seen);
                if (reset.All(r => r.MatchId != target.MatchId)) reset.Add(target);
                if (apply)
                {
                    foreach (var r in await _uow.Repository<MatchReport>().Query().Where(r => r.MatchId == target.MatchId).ToListAsync())
                        _uow.Repository<MatchReport>().Remove(r);
                    target.ScoreA = null; target.ScoreB = null; target.WinnerTeamId = null;
                    target.ResultSource = null; target.VerifiedAt = null;
                    target.Status = "PENDING";
                }
            }
            if (apply)
            {
                if (sideA) target.TeamAid = null; else target.TeamBid = null;
                target.TeamAcheckedInAt = null; target.TeamBcheckedInAt = null;
                target.CheckInMode = "SELF"; target.OverrideReason = null;
                _uow.Repository<Match>().Update(target);
            }
        }
    }

    // ===== RES-04 + RES-09 (UC-39) =====

    public async Task<MatchEvidenceDto?> GetEvidenceAsync(int matchId, int? viewerAccountId)
    {
        var match = await _uow.Repository<Match>().Query()
            .Include(m => m.TeamA).Include(m => m.TeamB)
            .FirstOrDefaultAsync(m => m.MatchId == matchId);
        if (match is null) return null;

        var dto = new MatchEvidenceDto
        {
            MatchId = match.MatchId,
            TeamAName = match.TeamA?.Name ?? "",
            TeamBName = match.TeamB?.Name ?? "",
            MatchStatus = match.Status
        };

        var reports = await _uow.Repository<MatchReport>().Query()
            .Include(r => r.Team)
            .Where(r => r.MatchId == matchId).ToListAsync();

        // BR-RES-02: còn trong cửa sổ "mù" (chưa đủ 2 báo cáo và trận chưa đóng cửa sổ báo cáo) → không lộ gì.
        bool windowStillOpen = OpenMatchStatuses.Contains(match.Status);
        if (reports.Count < 2 && windowStillOpen)
        {
            dto.IsVisible = false;
            dto.HiddenReason = reports.Count == 0
                ? "Chưa có báo cáo nào được nộp."
                : "Đang chờ đội còn lại nộp báo cáo. Minh chứng chỉ công khai khi đủ hai báo cáo hoặc hết thời gian báo cáo.";
            return dto;
        }

        dto.IsVisible = true;
        dto.ClosedOnTimeout = await _uow.Repository<Dispute>()
            .AnyAsync(d => d.MatchId == matchId && d.OpenReason == "REPORT_TIMEOUT");
        foreach (var r in reports)
        {
            var files = await _uow.Repository<Attachment>().Query()
                .Where(a => a.OwnerType == "MATCH_REPORT" && a.OwnerId == r.MatchReportId)
                .Select(a => new EvidenceFileDto { FileUrl = a.FileUrl, FileType = a.FileType })
                .ToListAsync();
            dto.Reports.Add(new ReportEvidenceDto
            {
                TeamName = r.Team.Name,
                ScoreA = r.ReportedScoreA,
                ScoreB = r.ReportedScoreB,
                SubmittedAt = r.SubmittedAt,
                Files = files
            });
        }

        dto.CanFlag = viewerAccountId.HasValue && (match.Status == "VERIFIED" || match.Status == "WAITING_REPORT");
        return dto;
    }

    public async Task<MatchAuditTrailDto?> GetAuditTrailAsync(int matchId, int? viewerAccountId = null)
    {
        var match = await _uow.Repository<Match>().Query()
            .Include(m => m.TeamA).Include(m => m.TeamB)
            .FirstOrDefaultAsync(m => m.MatchId == matchId);
        if (match is null) return null;

        var dto = new MatchAuditTrailDto
        {
            MatchId = match.MatchId,
            TeamAName = match.TeamA?.Name ?? "",
            TeamBName = match.TeamB?.Name ?? ""
        };

        if (match.ResultSource == "AUTO_MATCHED" && match.VerifiedAt.HasValue)
        {
            dto.Events.Add(new AuditTrailEventDto
            {
                At = match.VerifiedAt.Value,
                Kind = "AUTO_VERIFY",
                Title = "Hai báo cáo mù khớp nhau — trận tự động xác nhận",
                Detail = $"Tỉ số {match.ScoreA}-{match.ScoreB}, đội thắng: {(match.WinnerTeamId == match.TeamAid ? match.TeamA?.Name : match.TeamB?.Name)}"
            });
        }

        var disputes = await _uow.Repository<Dispute>().Query()
            .Include(d => d.FlaggedByAccount).Include(d => d.ResolvedByAccount)
            .Where(d => d.MatchId == matchId).ToListAsync();

        var disputeIds = disputes.Select(d => d.DisputeId).ToList();
        var appealDecisions = disputeIds.Count == 0 ? new Dictionary<int, DateTime?>() : (await _uow.Repository<AuditLog>().Query()
                .Where(a => a.ActionType == "APPEAL_DECISION" && a.ObjectType == "DISPUTE" && a.ObjectId != null && disputeIds.Contains(a.ObjectId.Value))
                .Select(a => new { Id = a.ObjectId!.Value, a.CreatedAt }).ToListAsync())
            .GroupBy(a => a.Id).ToDictionary(g => g.Key, g => (DateTime?)g.Max(a => a.CreatedAt));

        foreach (var d in disputes)
        {
            if (d.OpenReason == "FLAGGED")
            {
                dto.Events.Add(new AuditTrailEventDto
                {
                    At = d.OpenedAt,
                    Kind = "FLAGGED",
                    Title = $"Bị cắm cờ nghi vấn ({FlagCategoryLabel(d.FlagCategory)})",
                    Detail = d.FlagNote,
                    ActorName = d.FlaggedByAccount?.FullName
                });
            }
            else if (d.OpenReason == "CONFLICTING_REPORT")
            {
                dto.Events.Add(new AuditTrailEventDto { At = d.OpenedAt, Kind = "DISPUTED", Title = "Hai báo cáo lệch nhau — mở tranh chấp" });
            }

            // Phán quyết vẫn hiện khi đang bị khiếu nại (tranh chấp quay về UNDER_REVIEW) để hai đội thấy cái đang bị xem lại.
            if (d.ResolvedAt.HasValue)
            {
                dto.Events.Add(new AuditTrailEventDto
                {
                    At = d.ResolvedAt.Value,
                    Kind = "FORCE_UPDATE",
                    Title = $"Phán quyết VAR: {d.FinalScoreA}-{d.FinalScoreB}",
                    Detail = d.RulingReason,
                    ActorName = d.ResolvedByAccount?.FullName
                });
            }
            if (d.AppealStatus == "PENDING")
            {
                // Bảng Dispute không lưu giờ khiếu nại: xếp ngay sau phán quyết, giao diện không in giờ cho mục này.
                dto.Events.Add(new AuditTrailEventDto
                {
                    At = d.ResolvedAt ?? d.OpenedAt,
                    Kind = "APPEAL_PENDING",
                    Title = "Đang chờ xem xét khiếu nại",
                    Detail = d.AppealReason
                });
            }
            else if (d.AppealStatus is "ACCEPTED" or "REJECTED")
            {
                // Giờ kết luận lấy từ nhật ký APPEAL_DECISION (DecideAppealAsync ghi); dữ liệu cũ thiếu thì dùng giờ phán quyết.
                // Nhật ký chỉ lưu tới giây nên không cho đứng trước phán quyết (chấp nhận khiếu nại thì hai việc cùng một giây).
                appealDecisions.TryGetValue(d.DisputeId, out var decidedAt);
                var ruledAt = d.ResolvedAt ?? d.OpenedAt;
                dto.Events.Add(new AuditTrailEventDto
                {
                    At = decidedAt is DateTime t && t > ruledAt ? t : ruledAt,
                    Kind = "APPEAL",
                    Title = d.AppealStatus == "ACCEPTED" ? "Khiếu nại được chấp nhận" : "Khiếu nại bị bác",
                    Detail = d.AppealOutcomeNote
                });
            }
        }

        dto.Events = dto.Events.OrderBy(e => e.At).ToList();

        dto.AppealableDisputeId = disputes
            .Where(d => d.Status == "RESOLVED" && d.AppealStatus == "NONE")
            .Select(d => (int?)d.DisputeId)
            .FirstOrDefault();
        dto.CanAppeal = dto.AppealableDisputeId is not null && viewerAccountId is int viewer
            && (match.TeamA?.CaptainAccountId == viewer || match.TeamB?.CaptainAccountId == viewer);

        return dto;
    }

    private static string FlagCategoryLabel(string? c) => c switch
    {
        "WRONG_SCORE" => "Sai tỉ số",
        "CHEATING" => "Gian lận",
        "INELIGIBLE_PLAYER" => "Cầu thủ không đủ điều kiện",
        _ => "Khác"
    };

    // ===== RES-05 (UC-30) =====

    private static readonly string[] FlaggableStatuses = { "VERIFIED", "WAITING_REPORT" };

    public async Task<Result> FlagMatchAsync(int matchId, int accountId, FlagMatchRequest request)
    {
        // 23/12: loại nghi vấn lạ trước đây đi thẳng xuống Dispute.FlagCategory → CHECK CK_Dispute_FlagCat chặn → lỗi khi lưu.
        request.Category = (request.Category ?? "").Trim().ToUpperInvariant();
        if (request.Category is not ("WRONG_SCORE" or "CHEATING" or "INELIGIBLE_PLAYER" or "OTHER"))
            return Result.Failure("Loại nghi vấn không hợp lệ. Hãy chọn: sai tỉ số, gian lận, cầu thủ không đủ điều kiện hoặc khác.");
        request.Note = (request.Note ?? "").Trim();
        if (request.Note.Length < 10)
            return Result.Failure("Lý do phải từ 10 đến 1000 ký tự.");
        var match = await _uow.Repository<Match>().GetByIdAsync(matchId);
        if (match is null) return Result.Failure("Không tìm thấy trận đấu.");
        if (!FlaggableStatuses.Contains(match.Status))
            return Result.Failure("Chỉ cắm cờ được trận đã có báo cáo/kết quả công khai.");

        // Góp ý 04/12: người thuộc đội không nộp báo cáo trong hạn thì mất quyền khiếu nại trận đó.
        var flaggerTeams = await _uow.Repository<Team>().Query()
            .Where(t => (t.TeamId == match.TeamAid || t.TeamId == match.TeamBid)
                && (t.CaptainAccountId == accountId || t.TeamMembers.Any(x => x.AccountId == accountId && x.Status == "ACTIVE")))
            .Select(t => t.TeamId).ToListAsync();
        foreach (var teamId in flaggerTeams)
            if (await MissedReportAsync(match, teamId)) return Result.Failure(MissedReportMessage, StatusCodes.Status409Conflict);

        // Cùng khóa với đối chiếu báo cáo / đóng cửa sổ báo cáo (MatchReconcileLock + khóa dòng trận, 23/12): hai người cùng cắm cờ,
        // hoặc cắm cờ đúng lúc hệ thống tự mở tranh chấp quá hạn → trước đây lần sau vấp chỉ mục UX_Dispute_LivePerMatch và ném
        // lỗi SQL. Nay bên tới sau chờ, kiểm lại trong khóa rồi trả câu báo.
        var sem = MatchReconcileLock.Get(matchId);
        await sem.WaitAsync();
        try
        {
            await using var tx = await _uow.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted);
            if (!await MatchStatusGuard.LockIfStatusAsync(_uow, matchId, FlaggableStatuses))
                return Result.Failure(MatchStatusGuard.ChangedMessage, StatusCodes.Status409Conflict);

            // A1/BR-RES-07: tối đa 1 tranh chấp đang mở trên 1 trận.
            if (await _uow.Repository<Dispute>().AnyAsync(d => d.MatchId == matchId && (d.Status == "OPEN" || d.Status == "UNDER_REVIEW")))
                return Result.Failure("Trận này đang được xem xét. Không mở thêm tranh chấp thứ hai.");

            var dispute = new Dispute
            {
                MatchId = matchId,
                OpenReason = "FLAGGED",
                FlaggedByAccountId = accountId,
                FlagCategory = request.Category,
                FlagNote = request.Note,
                Status = "OPEN"
            };
            await _uow.Repository<Dispute>().AddAsync(dispute);

            match.Status = "DISPUTED";   // chỉ đổi cột trạng thái — không Update(match) (ghi đè mọi cột bằng giá trị cũ)
            await _uow.SaveChangesAsync();

            // UC-30 bước 4: báo người phân xử. A2: trận đã đẩy đội thắng đi thì trận phía sau tạm đóng băng
            // (IsFrozenByUpstreamDisputeAsync chặn điểm danh và nộp báo cáo ở đó cho tới khi có phán quyết).
            await NotifyAdjudicatorAsync(match, "Trận bị cắm cờ nghi vấn",
                $"Trận #{match.MatchId} bị cắm cờ ({FlagCategoryLabel(request.Category)}): {request.Note}", dispute.DisputeId);
            await _uow.SaveChangesAsync();
            await tx.CommitAsync();
        }
        finally { sem.Release(); }

        return Result.Success("Đã ghi nhận cờ nghi vấn. Trận đấu đã bị đóng băng chờ xem xét.");
    }

    // ===== RES-06 (UC-31) =====

    public async Task<IReadOnlyList<DisputeListItemDto>> GetDisputeQueueAsync(int adjudicatorAccountId)
    {
        var disputes = await _uow.Repository<Dispute>().Query()
            .Include(d => d.Match).ThenInclude(m => m.TeamA)
            .Include(d => d.Match).ThenInclude(m => m.TeamB)
            .Include(d => d.Match).ThenInclude(m => m.Tournament)
            .Where(d => d.Status == "OPEN" || d.Status == "UNDER_REVIEW")
            .Where(d => d.Match.RefereeAccountId == adjudicatorAccountId
                     || (d.Match.RefereeAccountId == null && d.Match.Tournament.OrganizerAccountId == adjudicatorAccountId))
            .OrderBy(d => d.OpenedAt)
            .ToListAsync();

        return disputes.Select(d => new DisputeListItemDto
        {
            DisputeId = d.DisputeId,
            MatchId = d.MatchId,
            TournamentId = d.Match.TournamentId,
            TournamentName = d.Match.Tournament.Name,
            TeamAName = d.Match.TeamA?.Name ?? "",
            TeamBName = d.Match.TeamB?.Name ?? "",
            OpenReason = d.OpenReason,
            Status = d.Status,
            OpenedAt = d.OpenedAt
        }).ToList();
    }

    public async Task<bool?> IsAdjudicatorAsync(int disputeId, int accountId)
    {
        var dispute = await _uow.Repository<Dispute>().Query()
            .Include(d => d.Match).ThenInclude(m => m.Tournament)
            .FirstOrDefaultAsync(d => d.DisputeId == disputeId);
        if (dispute is null) return null;
        return dispute.Match.RefereeAccountId == accountId
            || (dispute.Match.RefereeAccountId == null && dispute.Match.Tournament.OrganizerAccountId == accountId);
    }

    public async Task<DisputeDetailDto?> GetDisputeDetailAsync(int disputeId, int viewerAccountId)
    {
        var dispute = await _uow.Repository<Dispute>().Query()
            .Include(d => d.Match).ThenInclude(m => m.TeamA)
            .Include(d => d.Match).ThenInclude(m => m.TeamB)
            .Include(d => d.FlaggedByAccount)
            .Include(d => d.ResolvedByAccount)
            .FirstOrDefaultAsync(d => d.DisputeId == disputeId);
        if (dispute is null) return null;

        // Mở hồ sơ thì chuyển sang Under Review (gắn với người đang xem) nếu còn ở OPEN.
        if (dispute.Status == "OPEN")
        {
            dispute.Status = "UNDER_REVIEW";
            _uow.Repository<Dispute>().Update(dispute);
            await _uow.SaveChangesAsync();
        }

        var match = dispute.Match;
        var reports = await _uow.Repository<MatchReport>().Query()
            .Include(r => r.Team)
            .Where(r => r.MatchId == match.MatchId).ToListAsync();

        var reportDtos = new List<ReportEvidenceDto>();
        foreach (var r in reports)
        {
            var files = await _uow.Repository<Attachment>().Query()
                .Where(a => a.OwnerType == "MATCH_REPORT" && a.OwnerId == r.MatchReportId)
                .Select(a => new EvidenceFileDto { FileUrl = a.FileUrl, FileType = a.FileType })
                .ToListAsync();
            reportDtos.Add(new ReportEvidenceDto
            {
                TeamName = r.Team.Name, ScoreA = r.ReportedScoreA, ScoreB = r.ReportedScoreB,
                SubmittedAt = r.SubmittedAt, Files = files
            });
        }

        var chat = await _uow.Repository<MatchChatMessage>().Query()
            .Include(c => c.SenderAccount)
            .Where(c => c.MatchId == match.MatchId)
            .OrderBy(c => c.SentAt)
            .Select(c => new ChatLogItemDto { SenderName = c.SenderAccount.FullName, Content = c.Body, SentAt = c.SentAt })
            .ToListAsync();

        return new DisputeDetailDto
        {
            DisputeId = dispute.DisputeId,
            MatchId = match.MatchId,
            TournamentId = match.TournamentId,
            TeamAName = match.TeamA?.Name ?? "", TeamAId = match.TeamAid ?? 0,
            TeamBName = match.TeamB?.Name ?? "", TeamBId = match.TeamBid ?? 0,
            OpenReason = dispute.OpenReason,
            Status = dispute.Status,
            FlagCategory = dispute.FlagCategory,
            FlagNote = dispute.FlagNote,
            FlaggedByName = dispute.FlaggedByAccount?.FullName,
            Reports = reportDtos,
            ChatLog = chat,
            FinalScoreA = dispute.FinalScoreA,
            FinalScoreB = dispute.FinalScoreB,
            RulingReason = dispute.RulingReason,
            ResolvedByName = dispute.ResolvedByAccount?.FullName,
            ResolvedAt = dispute.ResolvedAt,
            AppealCount = dispute.AppealCount,
            AppealReason = dispute.AppealReason,
            AppealStatus = dispute.AppealStatus,
            AppealOutcomeNote = dispute.AppealOutcomeNote,
            CanRule = dispute.Status == "UNDER_REVIEW" && dispute.AppealStatus != "PENDING",   // khiếu nại đang chờ thì kết luận ở form khiếu nại
            BestOf = match.BestOf,
            Games = await CompareGamesAsync(match, reports)
        };
    }

    // Góp ý 30/11: so TỪNG VÁN giữa báo cáo của đội A, đội B và tỉ số trực tiếp (nếu trọng tài đã ghi). Ván hai đội cùng
    // khai một đội thắng là "khớp" — trọng tài chỉ cần xem các ván lệch.
    private async Task<List<DisputeGameDto>> CompareGamesAsync(Match match, List<MatchReport> reports)
    {
        var byA = PerGameResult.ParseStored(reports.FirstOrDefault(r => r.TeamId == match.TeamAid)?.PerGameScores);
        var byB = PerGameResult.ParseStored(reports.FirstOrDefault(r => r.TeamId == match.TeamBid)?.PerGameScores);
        var liveRows = await _uow.Repository<MatchGame>().Query().AsNoTracking()
            .Where(g => g.MatchId == match.MatchId && g.WinnerTeamId != null).ToListAsync();
        string? LiveOf(int no)
        {
            var w = liveRows.FirstOrDefault(g => g.GameNo == no)?.WinnerTeamId;
            return w == null ? null : w == match.TeamAid ? "A" : w == match.TeamBid ? "B" : null;
        }
        if (byA is null && byB is null && liveRows.Count == 0) return new();
        var count = Math.Max(match.BestOf, Math.Max(byA?.Count ?? 0, byB?.Count ?? 0));
        var list = new List<DisputeGameDto>();
        for (var i = 0; i < count; i++)
        {
            string? a = byA is not null && i < byA.Count ? byA[i].ToString() : null;
            string? b = byB is not null && i < byB.Count ? byB[i].ToString() : null;
            list.Add(new DisputeGameDto { GameNo = i + 1, ByTeamA = a, ByTeamB = b, Live = LiveOf(i + 1),
                // Trọng tài đã ghi tỉ số trực tiếp thì hai đội khai giống nhau mà khác trọng tài vẫn là LỆCH.
                Agreed = a is not null && a == b && (liveRows.Count == 0 || LiveOf(i + 1) == a) });
        }
        return list;
    }

    // ===== RES-07 (UC-32) =====

    internal const string AppealPendingMessage = "Phán quyết đang bị khiếu nại: hãy kết luận ở phần \"Khiếu nại đang chờ xử lý\".";

    // Trọng tài và Ban tổ chức cùng bấm "Ra phán quyết" (hoặc bấm hai lần): xếp hàng theo trận bằng MatchReconcileLock.
    // Người sau đọc lại tranh chấp sau khi người trước xong → thấy đã RESOLVED và bị từ chối, không ghi/đẩy đội thắng hai lần.
    // (Đi qua khiếu nại thì DecideAppealAsync đã khóa dòng tranh chấp nên gọi thẳng phần lõi.)
    public async Task<Result> ForceUpdateAsync(int disputeId, int adjudicatorAccountId, ForceUpdateRequest request)
    {
        var matchId = await _uow.Repository<Dispute>().Query().AsNoTracking()
            .Where(d => d.DisputeId == disputeId).Select(d => (int?)d.MatchId).FirstOrDefaultAsync();
        if (matchId is null) return Result.Failure("Không tìm thấy tranh chấp.");
        var sem = MatchReconcileLock.Get(matchId.Value);
        await sem.WaitAsync();
        try
        {
            return await ForceUpdateCoreAsync(disputeId, adjudicatorAccountId, request, viaAppeal: false);
        }
        finally
        {
            sem.Release();
        }
    }

    // viaAppeal = true khi DecideAppealAsync chấp nhận khiếu nại và ghi tỉ số mới. Gọi thẳng (form "Ra phán quyết") thì
    // không được phán lại khi khiếu nại còn chờ: nếu không, tranh chấp thành RESOLVED mà khiếu nại vẫn PENDING và không
    // chấp nhận được nữa (ForceUpdate chỉ nhận UNDER_REVIEW).
    private async Task<Result> ForceUpdateCoreAsync(int disputeId, int adjudicatorAccountId, ForceUpdateRequest request, bool viaAppeal)
    {
        var dispute = await _uow.Repository<Dispute>().Query()
            .Include(d => d.Match)
            .FirstOrDefaultAsync(d => d.DisputeId == disputeId);
        if (dispute is null) return Result.Failure("Không tìm thấy tranh chấp.");
        if (dispute.Status != "UNDER_REVIEW") return Result.Failure("Tranh chấp không ở trạng thái đang xem xét.");
        if (!viaAppeal && dispute.AppealStatus == "PENDING") return Result.Failure(AppealPendingMessage, StatusCodes.Status409Conflict);
        if (await IsAdjudicatorAsync(disputeId, adjudicatorAccountId) != true)
            return Result.Failure("Chỉ Trọng tài được gán hoặc Ban tổ chức của giải được phán quyết.");

        // E1/MSG-RES-004 — cũng được CHECK constraint CK_Dispute_Ruling chặn ở tầng DB (BR-RES-04).
        if (string.IsNullOrWhiteSpace(request.Reason))
            return Result.FieldFailure(nameof(request.Reason), "Vui lòng nhập lý do phán quyết.");

        var match = dispute.Match;

        // Mục 15 (23/11): xác nhận một đội gian lận → tước quyền đội đó qua đúng luồng MAT-11 (phạt DISQUALIFICATION,
        // trận này thắng trắng cho đối thủ + đẩy đối thủ vào vòng sau, các trận còn lại của đội vi phạm xử thắng trắng).
        // Trước đây chỉ có "hủy kết quả" → trận CANCELLED, không ai đi tiếp, nhánh đấu kẹt.
        if (request.DisqualifyTeamId is int cheater)
        {
            if (cheater != match.TeamAid && cheater != match.TeamBid)
                return Result.FieldFailure(nameof(request.DisqualifyTeamId), "Đội vi phạm không thuộc trận này.");
            var ops = _services.GetRequiredService<IMatchOpsService>();
            var dq = await ops.DisqualifyAsync(match.MatchId, adjudicatorAccountId,
                new DTOs.Match.DisqualifyRequest { TeamId = cheater, Reason = request.Reason.Trim() });
            if (!dq.IsSuccess) return dq;

            dispute.Status = "RESOLVED";
            dispute.FinalScoreA = cheater == match.TeamAid ? 0 : 1;   // CK_Dispute_Ruling cần tỉ số: ghi 1–0 cho đội được xử thắng
            dispute.FinalScoreB = cheater == match.TeamAid ? 1 : 0;
            dispute.RulingReason = request.Reason.Trim();
            dispute.ResolvedByAccountId = adjudicatorAccountId;
            dispute.ResolvedAt = DateTime.UtcNow;
            _uow.Repository<Dispute>().Update(dispute);
            var dqNames = await TeamNamesAsync(match);
            var cheaterName = dqNames.GetValueOrDefault(cheater, "Đội vi phạm");
            var otherName = dqNames.GetValueOrDefault(cheater == match.TeamAid ? match.TeamBid ?? 0 : match.TeamAid ?? 0, "đối thủ");
            await NotifyTeamsAsync(match, "DISPUTE", RulingTitle(dispute),
                $"Trận #{match.MatchId}: Ban tổ chức/trọng tài kết luận {cheaterName} vi phạm và bị tước quyền thi đấu; {otherName} được xử thắng và đi tiếp. Lý do: {request.Reason.Trim()}",
                "/result/history.html?matchId=" + match.MatchId);
            await _uow.SaveChangesAsync();
            var recomputedDq = await _services.GetRequiredService<ITournamentLifecycleService>().RecomputeCompletedAsync(match.TournamentId);
            return Result.Success("Đã ghi nhận phán quyết: " + dq.Message + " Đối thủ được xử thắng và đi tiếp vào vòng sau." +
                (recomputedDq ? " Thứ hạng và điểm của giải đã được tính lại." : ""));
        }

        // Góp ý 30/11: phán quyết theo TỪNG VÁN. Ván hai báo cáo đã khai giống nhau thì giữ nguyên (hệ thống đã xác nhận);
        // trọng tài chọn đội thắng ở các ván lệch; tỉ số chung cuộc do hệ thống đếm, đúng luật BoN.
        List<char>? ruledGames = null;
        if (!request.IsVoid && !string.IsNullOrWhiteSpace(request.GameWinners))
        {
            ruledGames = PerGameResult.ParseLetters(request.GameWinners);
            if (ruledGames is null) return Result.FieldFailure(nameof(request.GameWinners), "Chọn đội thắng của từng ván.");
            var reps = await _uow.Repository<MatchReport>().Query().AsNoTracking().Where(r => r.MatchId == match.MatchId).ToListAsync();
            var byA = PerGameResult.ParseStored(reps.FirstOrDefault(r => r.TeamId == match.TeamAid)?.PerGameScores);
            var byB = PerGameResult.ParseStored(reps.FirstOrDefault(r => r.TeamId == match.TeamBid)?.PerGameScores);
            // Trọng tài đã ghi tỉ số trực tiếp thì ván hai đội khai giống nhau nhưng khác trọng tài vẫn là ván lệch, được phán quyết lại.
            var live = await _uow.Repository<MatchGame>().Query().AsNoTracking()
                .Where(g => g.MatchId == match.MatchId && g.WinnerTeamId != null)
                .Select(g => new { g.GameNo, g.WinnerTeamId }).ToListAsync();
            bool LiveAgrees(int gameNo, char side)
            {
                if (live.Count == 0) return true;
                var w = live.FirstOrDefault(g => g.GameNo == gameNo)?.WinnerTeamId;
                return w is not null && w == (side == 'A' ? match.TeamAid : match.TeamBid);
            }
            for (var i = 0; byA is not null && byB is not null && i < Math.Min(byA.Count, byB.Count); i++)
                if (byA[i] == byB[i] && LiveAgrees(i + 1, byA[i]) && (i >= ruledGames.Count || ruledGames[i] != byA[i]))
                    return Result.FieldFailure(nameof(request.GameWinners), $"Ván {i + 1}: hai đội đã khai cùng một đội thắng nên hệ thống giữ nguyên kết quả ván này.");
            if (PerGameResult.Validate(ruledGames, match.BestOf) is { } bad)
                return Result.FieldFailure(nameof(request.GameWinners), bad);
            (request.ScoreA, request.ScoreB) = PerGameResult.Count(ruledGames);
        }
        if (!request.IsVoid && request.ScoreA == request.ScoreB)
            return Result.FieldFailure(nameof(request.ScoreA), TieMessage);

        dispute.Status = "RESOLVED";
        dispute.FinalScoreA = request.ScoreA;
        dispute.FinalScoreB = request.ScoreB;
        dispute.RulingReason = request.Reason;
        dispute.ResolvedByAccountId = adjudicatorAccountId;
        dispute.ResolvedAt = DateTime.UtcNow;
        _uow.Repository<Dispute>().Update(dispute);

        var before = $"Status={match.Status};ScoreA={match.ScoreA};ScoreB={match.ScoreB};WinnerTeamId={match.WinnerTeamId}";

        if (request.IsVoid)
        {
            // A1: không đội nào thắng — hủy kết quả, để Ban tổ chức xử lý tiếp (BR-RES-08 không cho VERIFIED khi không có đội thắng).
            match.Status = "CANCELLED";
            match.ScoreA = null; match.ScoreB = null; match.WinnerTeamId = null;
            match.ResultSource = "VAR_RULING";
            match.VerifiedAt = DateTime.UtcNow;
        }
        else
        {
            match.ScoreA = request.ScoreA;
            match.ScoreB = request.ScoreB;
            match.WinnerTeamId = request.ScoreA > request.ScoreB ? match.TeamAid : match.TeamBid;
            match.Status = "VERIFIED";
            match.ResultSource = "VAR_RULING";
            match.VerifiedAt = DateTime.UtcNow;
        }
        _uow.Repository<Match>().Update(match);

        await _uow.Repository<AuditLog>().AddAsync(new AuditLog
        {
            ActorAccountId = adjudicatorAccountId,
            TournamentId = match.TournamentId,
            ActionType = "FORCE_UPDATE",
            ObjectType = "MATCH",
            ObjectId = match.MatchId,
            BeforeValue = before,
            AfterValue = $"Status={match.Status};ScoreA={match.ScoreA};ScoreB={match.ScoreB};WinnerTeamId={match.WinnerTeamId}",
            Reason = request.Reason
        });
        if (ruledGames is not null) await SaveGameWinnersAsync(match, ruledGames, adjudicatorAccountId);   // ghi kết quả từng ván đã phán quyết

        // Góp ý 25/11 (mở rộng 28/11): phán quyết xong phải báo hai đội — đội trưởng và thành viên.
        var names = await TeamNamesAsync(match);
        var outcome = request.IsVoid
            ? "kết quả trận bị hủy; Ban tổ chức sẽ quyết định tiếp (xử thắng trắng, tước quyền, hủy trận hoặc cho đấu lại)"
            : $"tỉ số chính thức {names.GetValueOrDefault(match.TeamAid ?? 0, "Đội A")} {match.ScoreA} – {match.ScoreB} {names.GetValueOrDefault(match.TeamBid ?? 0, "Đội B")}, {names.GetValueOrDefault(match.WinnerTeamId ?? 0, "đội thắng")} thắng";
        await NotifyTeamsAsync(match, "DISPUTE", RulingTitle(dispute),
            $"Trận #{match.MatchId}: {outcome}. Lý do: {request.Reason.Trim()}", "/result/history.html?matchId=" + match.MatchId);

        await _uow.SaveChangesAsync();

        if (!request.IsVoid && match.WinnerTeamId.HasValue)
            await AdvanceWinnerAsync(match, match.WinnerTeamId.Value);

        // UC-19 A3 / UC-33 A1: giải đã kết thúc mà kết quả đổi → tính lại hạng, danh hiệu và điểm.
        var recomputed = await _services.GetRequiredService<ITournamentLifecycleService>().RecomputeCompletedAsync(match.TournamentId);
        return Result.Success(recomputed ? "Đã ghi nhận phán quyết VAR. Thứ hạng và điểm của giải đã được tính lại." : "Đã ghi nhận phán quyết VAR.");
    }

    // ===== RES-08 (UC-33) =====

    public async Task<Result> AppealAsync(int disputeId, int captainAccountId, AppealRequest request)
    {
        var dispute = await _uow.Repository<Dispute>().Query()
            .Include(d => d.Match)
            .FirstOrDefaultAsync(d => d.DisputeId == disputeId);
        if (dispute is null) return Result.Failure("Không tìm thấy phán quyết.");
        if (dispute.Status != "RESOLVED") return Result.Failure("Chỉ khiếu nại được phán quyết đã có kết luận.");

        var captainTeamId = await ResolveCaptainTeamIdAsync(dispute.Match, captainAccountId);
        if (captainTeamId is null) return Result.Failure("Bạn không phải đội trưởng của đội nào trong trận này.");
        // Góp ý 04/12: đội không nộp báo cáo trong hạn thì không khiếu nại được phán quyết của trận đó.
        if (await MissedReportAsync(dispute.Match, captainTeamId.Value))
            return Result.Failure(MissedReportMessage, StatusCodes.Status409Conflict);

        // E2/MSG-RES-005 — cũng được CK_Dispute_AppealN (0–1) chặn ở tầng DB (BR-RES-05).
        const string appealedOnce = "Phán quyết này đã được khiếu nại một lần.";
        if (dispute.AppealCount >= 1) return Result.Failure(appealedOnce);

        // Hai đội trưởng bấm khiếu nại cùng lúc: khóa dòng tranh chấp rồi kiểm lại ngay trong DB, bên tới sau thấy đã khiếu nại.
        await using var tx = await _uow.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted);
        if (!await LockDisputeIfAsync(disputeId, d => d.Status == "RESOLVED" && d.AppealCount == 0))
            return Result.Failure(appealedOnce);

        dispute.AppealCount = 1;
        dispute.AppealReason = request.Reason;
        dispute.AppealStatus = "PENDING";
        dispute.Status = "UNDER_REVIEW";
        _uow.Repository<Dispute>().Update(dispute);
        // Góp ý 25/11: đội khiếu nại thì Ban tổ chức (và trọng tài của trận) phải nhận tin nhắn.
        var teamName = (await TeamNamesAsync(dispute.Match)).GetValueOrDefault(captainTeamId.Value, "Một đội");
        await NotifyAdjudicatorAsync(dispute.Match, "Có đội khiếu nại phán quyết",
            $"Trận #{dispute.MatchId}: {teamName} khiếu nại phán quyết. Lý do: {request.Reason}", dispute.DisputeId);
        await _uow.SaveChangesAsync();
        await tx.CommitAsync();

        return Result.Success("Đã gửi khiếu nại. Trọng tài/Ban tổ chức sẽ xem xét lại.");
    }

    public async Task<Result> DecideAppealAsync(int disputeId, int adjudicatorAccountId, AppealDecisionRequest request)
    {
        var dispute = await _uow.Repository<Dispute>().Query()
            .Include(d => d.Match)
            .FirstOrDefaultAsync(d => d.DisputeId == disputeId);
        if (dispute is null) return Result.Failure("Không tìm thấy phán quyết.");
        const string noPendingAppeal = "Không có khiếu nại nào đang chờ xử lý.";
        if (dispute.AppealStatus != "PENDING") return Result.Failure(noPendingAppeal);
        if (await IsAdjudicatorAsync(disputeId, adjudicatorAccountId) != true)
            return Result.Failure("Chỉ Trọng tài được gán hoặc Ban tổ chức của giải được kết luận khiếu nại.");

        // E1/BR-RES-09 — cũng được CK_Dispute_AppealOut chặn ở tầng DB.
        if (string.IsNullOrWhiteSpace(request.OutcomeNote))
            return Result.FieldFailure(nameof(request.OutcomeNote), "Vui lòng nhập kết luận khiếu nại.");

        if (request.Upheld)
        {
            if (request.NewScoreA is null || request.NewScoreB is null)
                return Result.FieldFailure(nameof(request.NewScoreA), "Chấp nhận khiếu nại thì phải nhập tỉ số mới.");
            if (request.NewScoreA == request.NewScoreB)
                return Result.FieldFailure(nameof(request.NewScoreA), TieMessage);
        }

        // Trọng tài và Ban tổ chức cùng kết luận (hoặc bấm hai lần): chỉ lần đầu được ghi, lần sau thấy khiếu nại đã đóng.
        await using var tx = await _uow.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted);
        if (!await LockDisputeIfAsync(disputeId, d => d.AppealStatus == "PENDING"))
            return Result.Failure(noPendingAppeal);

        if (request.Upheld)
        {
            // Gọi ForceUpdateAsync TRƯỚC khi đổi dispute.Status: hàm đó chỉ chấp nhận tranh chấp
            // đang ở UNDER_REVIEW (chính trạng thái hiện tại), và tự set Status=RESOLVED khi xong.
            // Nếu đổi sang CLOSED trước rồi mới gọi, ForceUpdateAsync luôn thất bại — tỉ số mới
            // không bao giờ được áp dụng dù khiếu nại đã lưu là ACCEPTED (không gọi lại được nữa
            // vì AppealStatus khi đó không còn PENDING).
            var forceUpdate = await ForceUpdateCoreAsync(disputeId, adjudicatorAccountId, viaAppeal: true, request: new ForceUpdateRequest
            {
                ScoreA = request.NewScoreA.Value,
                ScoreB = request.NewScoreB.Value,
                Reason = $"[Khiếu nại được chấp nhận] {request.OutcomeNote}"
            });
            if (!forceUpdate.IsSuccess) return forceUpdate;

            dispute.AppealStatus = "ACCEPTED";
            dispute.AppealOutcomeNote = request.OutcomeNote;
            dispute.Status = "CLOSED";
            _uow.Repository<Dispute>().Update(dispute);
            await _uow.SaveChangesAsync();
        }
        else
        {
            dispute.AppealStatus = "REJECTED";
            dispute.AppealOutcomeNote = request.OutcomeNote;
            dispute.Status = "CLOSED";
            _uow.Repository<Dispute>().Update(dispute);
            // Chấp nhận khiếu nại thì ForceUpdateAsync ở trên đã báo đội trưởng kèm tỉ số mới; bác thì báo ở đây.
            await NotifyTeamsAsync(dispute.Match, "DISPUTE", "Khiếu nại đã được xem xét",
                $"Trận #{dispute.MatchId}: khiếu nại bị bác, phán quyết cũ giữ nguyên. Kết luận: {request.OutcomeNote}",
                "/result/history.html?matchId=" + dispute.MatchId);
            await _uow.SaveChangesAsync();
        }

        await _uow.Repository<AuditLog>().AddAsync(new AuditLog
        {
            ActorAccountId = adjudicatorAccountId,
            TournamentId = dispute.Match.TournamentId,
            ActionType = "APPEAL_DECISION",
            ObjectType = "DISPUTE",
            ObjectId = dispute.DisputeId,
            AfterValue = $"AppealStatus={dispute.AppealStatus}",
            Reason = request.OutcomeNote
        });
        await _uow.SaveChangesAsync();
        await tx.CommitAsync();

        return Result.Success(request.Upheld ? "Đã chấp nhận khiếu nại, cập nhật tỉ số mới." : "Đã bác khiếu nại.");
    }

    // ===== Dùng chung =====

    // Khóa dòng tranh chấp tới cuối giao dịch nếu nó vẫn thỏa điều kiện (cùng cách MatchStatusGuard): câu UPDATE giữ nguyên
    // giá trị nhưng bắt bên tới sau phải chờ bên trước commit rồi mới kiểm, nên hai yêu cầu cùng lúc không cùng lọt.
    private async Task<bool> LockDisputeIfAsync(int disputeId, System.Linq.Expressions.Expression<Func<Dispute, bool>> stillValid)
        => await _uow.Repository<Dispute>().Query()
            .Where(d => d.DisputeId == disputeId).Where(stillValid)
            .ExecuteUpdateAsync(s => s.SetProperty(d => d.AppealCount, d => d.AppealCount)) > 0;

    public async Task<bool> IsMatchCaptainAsync(int matchId, int accountId)
    {
        var match = await _uow.Repository<Match>().GetByIdAsync(matchId);
        if (match is null) return false;
        return await ResolveCaptainTeamIdAsync(match, accountId) is not null;
    }

    public async Task<int?> GetCaptainTeamIdAsync(int matchId, int accountId)
    {
        var match = await _uow.Repository<Match>().GetByIdAsync(matchId);
        return match is null ? null : await ResolveCaptainTeamIdAsync(match, accountId);
    }

    public async Task AdvanceWinnerAsync(int matchId, int winnerTeamId)
    {
        var match = await _uow.Repository<Match>().GetByIdAsync(matchId);
        if (match is not null) await AdvanceWinnerAsync(match, winnerTeamId);
    }

    private async Task<int?> ResolveCaptainTeamIdAsync(Match match, int accountId)
    {
        if (match.TeamAid.HasValue && await _uow.Repository<Team>().AnyAsync(t => t.TeamId == match.TeamAid.Value && t.CaptainAccountId == accountId))
            return match.TeamAid;
        if (match.TeamBid.HasValue && await _uow.Repository<Team>().AnyAsync(t => t.TeamId == match.TeamBid.Value && t.CaptainAccountId == accountId))
            return match.TeamBid;
        return null;
    }
}
