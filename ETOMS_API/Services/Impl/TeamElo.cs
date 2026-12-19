using ETOMS_API.Models;
using ETOMS_API.Repositories.Interface;
using Microsoft.EntityFrameworkCore;

namespace ETOMS_API.Services.Impl;

// Góp ý GVHD 30/11: "Xử lí ngẫu nhiên: ngẫu nhiên theo elo, bậc rank (ví dụ tỉ lệ để các bậc rank gặp nhau)".
// Elo của đội tính từ MỌI trận đã có kết quả thật (VERIFIED, không tính xử thắng trắng) của cùng tựa game, theo thứ tự
// thời gian: khởi điểm 1000, hệ số K = 32 (công thức Elo chuẩn). Không lưu bảng riêng (giới hạn 35 bảng) — tính lại mỗi
// lần sinh nhánh, số trận ít nên nhanh.
// Bậc hạng chia theo vị trí Elo trong danh sách đội của giải (mỗi bậc ~1/4 số đội): Kim cương, Bạch kim, Vàng, Bạc.
internal static class TeamElo
{
    public const int Start = 1000;
    private const double K = 32;
    public static readonly string[] TierNames = { "Kim cương", "Bạch kim", "Vàng", "Bạc" };

    public static Task<Dictionary<int, (int Elo, int Played)>> ComputeAsync(IUnitOfWork uow, int gameId)
        => ComputeAsync(uow.Repository<Match>().Query(), gameId);

    // Dùng chung cho nơi không có IUnitOfWork (trang Đội tham dự đọc thẳng DbContext).
    public static async Task<Dictionary<int, (int Elo, int Played)>> ComputeAsync(IQueryable<Match> matches, int gameId)
    {
        var games = await matches.AsNoTracking()
            .Where(m => m.Tournament.GameId == gameId && m.Status == "VERIFIED" && m.ResultSource != "WALKOVER"
                && m.WinnerTeamId != null && m.TeamAid != null && m.TeamBid != null)
            .OrderBy(m => m.VerifiedAt ?? m.ScheduledAt).ThenBy(m => m.MatchId)
            .Select(m => new { A = m.TeamAid!.Value, B = m.TeamBid!.Value, W = m.WinnerTeamId!.Value })
            .ToListAsync();

        var rating = new Dictionary<int, double>();
        var played = new Dictionary<int, int>();
        double R(int id) => rating.TryGetValue(id, out var r) ? r : Start;
        foreach (var g in games)
        {
            double ra = R(g.A), rb = R(g.B);
            double expectA = 1.0 / (1.0 + Math.Pow(10, (rb - ra) / 400.0));
            double scoreA = g.W == g.A ? 1 : 0;
            rating[g.A] = Math.Max(0, ra + K * (scoreA - expectA));   // Elo không âm (góp ý 04/12)
            rating[g.B] = Math.Max(0, rb + K * ((1 - scoreA) - (1 - expectA)));
            played[g.A] = played.GetValueOrDefault(g.A) + 1;
            played[g.B] = played.GetValueOrDefault(g.B) + 1;
        }
        return rating.Keys.Union(played.Keys).ToDictionary(id => id, id => ((int)Math.Round(R(id)), played.GetValueOrDefault(id)));
    }

    /// <summary>Bậc (0 = Kim cương … 3 = Bạc) theo vị trí trong danh sách đã xếp Elo giảm dần.</summary>
    public static int TierOf(int indexInEloOrder, int teamCount)
        => teamCount <= 0 ? 0 : Math.Min(TierNames.Length - 1, indexInEloOrder * TierNames.Length / teamCount);
}
