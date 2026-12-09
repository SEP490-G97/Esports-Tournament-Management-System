using ETOMS_API.Models;
using ETOMS_API.Repositories.Interface;
using Microsoft.EntityFrameworkCore;

namespace ETOMS_API.Services.Impl;

// Góp ý 09/12: trận có trọng tài (hoặc đã có người nhập Tỉ số trực tiếp) thì đội trưởng chỉ báo cáo tỉ số SAU KHI tỉ số các ván
// đã nhập xong — một đội thắng đủ số ván của loạt BO. Trước đó nút "Báo cáo tỉ số" chưa hiện và máy chủ cũng chặn.
// Trận không có trọng tài và chưa ai nhập tỉ số trực tiếp thì giữ luật cũ (báo cáo sau khi điểm danh + tới giờ thi đấu).
internal static class LiveReportGate
{
    /// <summary>Lý do chưa mở báo cáo (null = đã mở / không áp dụng).</summary>
    public static async Task<string?> WaitReasonAsync(IUnitOfWork uow, Match match)
    {
        var winners = await uow.Repository<MatchGame>().Query().AsNoTracking()
            .Where(g => g.MatchId == match.MatchId && g.WinnerTeamId != null)
            .Select(g => g.WinnerTeamId).ToListAsync();
        if (match.RefereeAccountId is null && winners.Count == 0) return null;

        int need = match.BestOf / 2 + 1;
        int a = winners.Count(w => w == match.TeamAid), b = winners.Count(w => w == match.TeamBid);
        if (a >= need || b >= need) return null;
        return winners.Count == 0
            ? $"Trọng tài chưa nhập tỉ số các ván. Đội trưởng báo cáo tỉ số sau khi trọng tài nhập xong (một đội thắng {need} ván)."
            : $"Trọng tài đang nhập tỉ số các ván ({a}–{b}). Đội trưởng báo cáo tỉ số sau khi trọng tài nhập xong (một đội thắng {need} ván).";
    }
}
