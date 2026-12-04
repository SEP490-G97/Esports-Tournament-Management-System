using ETOMS_API.Models;
using ETOMS_API.Repositories.Interface;
using ETOMS_API.Utils;
using Microsoft.EntityFrameworkCore;

namespace ETOMS_API.Services.Impl;

// RES-03 (góp ý 04/12): trận xong sớm thì không bắt chờ hết hạn theo lịch. "Trận xong" = lúc sớm nhất trong hai mốc:
//   - Trọng tài / BTC nhập ván quyết định ở Tỉ số trực tiếp (một đội thắng đủ số ván của loạt BO);
//   - một đội đã nộp báo cáo (đội đó đã đánh xong).
// Khi đó hạn = sớm hơn giữa hạn theo lịch và "trận xong + 15 phút". Hạn chỉ RÚT NGẮN; trọng tài xóa ván quyết định vì
// nhập nhầm thì hạn tính lại (về hạn theo lịch nếu chưa đội nào nộp). Đội chưa nộp được báo hạn mới ngay.
internal static class ReportDeadlineSync
{
    private static readonly string[] OpenStatuses = { "READY", "LIVE", "WAITING_REPORT" };

    /// <summary>Tính lại hạn báo cáo của trận — gọi SAU khi đã lưu ván / báo cáo (đọc từ DB), rồi lưu lại. Hạn bị rút ngắn thì báo đội trưởng của đội chưa nộp.</summary>
    public static async Task RecomputeAsync(IUnitOfWork uow, Match match)
    {
        if (!OpenStatuses.Contains(match.Status)) return;

        var reports = await uow.Repository<MatchReport>().Query().AsNoTracking()
            .Where(r => r.MatchId == match.MatchId).Select(r => new { r.TeamId, r.SubmittedAt }).ToListAsync();
        var games = await uow.Repository<MatchGame>().Query().AsNoTracking()
            .Where(g => g.MatchId == match.MatchId && g.WinnerTeamId != null)
            .OrderBy(g => g.GameNo).Select(g => new { g.GameNo, g.WinnerTeamId, g.UpdatedAt }).ToListAsync();

        DateTime? finished = null;
        // Mốc 1: ván quyết định của loạt BO.
        int need = match.BestOf / 2 + 1, winsA = 0, winsB = 0;
        foreach (var g in games)
        {
            if (g.WinnerTeamId == match.TeamAid) winsA++; else if (g.WinnerTeamId == match.TeamBid) winsB++;
            if (winsA >= need || winsB >= need) { finished = g.UpdatedAt ?? DateTime.UtcNow; break; }
        }
        // Mốc 2: báo cáo đầu tiên.
        var firstReport = reports.Count > 0 ? reports.Min(r => r.SubmittedAt) : (DateTime?)null;
        if (firstReport is DateTime fr && (finished is null || fr < finished)) finished = fr;

        var old = match.ReportDeadlineAt;
        // Trận xếp giờ trước khi có RES-03 không có hạn theo lịch (null): chỉ dùng mốc "trận xong + 15 phút", không suy hạn từ giờ
        // thi đấu cũ (sẽ rơi vào quá khứ và mở tranh chấp ngay).
        var next = ReportDeadline.Effective(old is null ? null : match.ScheduledAt, match.BestOf, finished);
        if (next == old) return;
        match.ReportDeadlineAt = next;   // match đang được theo dõi (tracked) → SaveChanges ghi đúng cột này

        // Chỉ báo khi hạn bị rút ngắn (từ 1 phút trở lên).
        if (next is not DateTime n || (old is DateTime o && o - n < TimeSpan.FromMinutes(1))) return;
        var reported = reports.Select(r => r.TeamId).ToHashSet();
        var teams = await uow.Repository<Team>().Query().AsNoTracking()
            .Where(t => t.TeamId == match.TeamAid || t.TeamId == match.TeamBid)
            .Select(t => new { t.TeamId, t.Name, t.CaptainAccountId }).ToListAsync();
        string Name(int? id) => teams.FirstOrDefault(t => t.TeamId == id)?.Name ?? "đội";
        var label = $"{Name(match.TeamAid)} vs {Name(match.TeamBid)}";
        var at = n.AddHours(7).ToString("HH:mm dd/MM/yyyy");
        foreach (var t in teams.Where(t => !reported.Contains(t.TeamId)))
        {
            await uow.Repository<Notification>().AddAsync(new Notification
            {
                AccountId = t.CaptainAccountId, NotificationType = "MATCH_RESULT",
                Title = "Trận đã kết thúc — nộp báo cáo kết quả",
                Body = $"Trận {label} đã kết thúc. Đội {t.Name} cần nộp báo cáo kết quả trước {at} ({(int)ReportDeadline.AfterFinish.TotalMinutes} phút sau khi trận kết thúc). Quá hạn, kết quả chốt theo trọng tài (hoặc Trọng tài phân xử) và đội bạn mất quyền khiếu nại trận này.",
                LinkUrl = "/result/submit.html?matchId=" + match.MatchId,
                Channel = "IN_APP", IsRead = false, SentAt = DateTime.UtcNow
            });
        }
    }
}
