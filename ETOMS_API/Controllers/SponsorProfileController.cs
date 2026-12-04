using ETOMS_API.Repositories;
using ETOMS_API.Utils;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ETOMS_API.Controllers;

// UC-42 — trang công khai: bấm vào một nhà tài trợ (trang chủ, trang giải) thì mở hộp chi tiết.
// Nhà tài trợ gắn với từng giải (BR-SPN-01), nên "hồ sơ" gộp các dòng TournamentSponsor CÙNG TÊN của những giải đang
// công khai: logo, website, và danh sách giải mà nhà tài trợ đồng hành (kèm hạng ở từng giải). Không lộ thông tin liên hệ
// (ContactInfo chỉ Ban tổ chức xem). Không thêm bảng (giới hạn 35 bảng).
[Route("api/sponsors")]
public sealed class SponsorProfileController : ApiControllerBase
{
    private readonly EtomsDbContext _db;

    public SponsorProfileController(EtomsDbContext db) => _db = db;

    [HttpGet("profile")]
    public async Task<IActionResult> Profile([FromQuery] string? name, CancellationToken ct)
    {
        var key = (name ?? string.Empty).Trim();
        if (key.Length == 0 || key.Length > 150)
            return FromResult(Result.Failure("Không tìm thấy nhà tài trợ.", StatusCodes.Status404NotFound));

        var rows = await _db.TournamentSponsors.AsNoTracking()
            .Where(s => s.Name == key)
            .Where(s => s.Tournament.Status == "PUBLISHED" || s.Tournament.Status == "ONGOING" || s.Tournament.Status == "COMPLETED"
                     || (s.Tournament.Status == "CANCELLED" && s.ShowWhenCancelled))
            .OrderBy(s => s.Tournament.Status == "ONGOING" ? 0 : s.Tournament.Status == "PUBLISHED" ? 1 : 2)
            .ThenByDescending(s => s.Tournament.StartAt)
            .Select(s => new
            {
                s.Name, s.LogoUrl, s.WebsiteUrl, s.Tier, s.TournamentId,
                TournamentName = s.Tournament.Name, TournamentStatus = s.Tournament.Status,
                GameName = s.Tournament.Game.Title, s.Tournament.StartAt
            })
            .Take(50)
            .ToListAsync(ct);
        if (rows.Count == 0)
            return FromResult(Result.Failure("Không tìm thấy nhà tài trợ.", StatusCodes.Status404NotFound));

        int Rank(string tier) => Array.IndexOf(TournamentSponsorsApiController.Tiers, tier) is var i && i >= 0 ? i : 99;
        var best = rows.OrderBy(r => Rank(r.Tier)).First();
        return FromResult(Result.Success(new
        {
            best.Name,
            LogoUrl = rows.Select(r => r.LogoUrl).FirstOrDefault(u => !string.IsNullOrEmpty(u)),
            WebsiteUrl = rows.Select(r => r.WebsiteUrl).FirstOrDefault(u => !string.IsNullOrEmpty(u)),
            TopTier = best.Tier,
            TopTierLabel = TournamentSponsorsApiController.TierLabel(best.Tier),
            TournamentCount = rows.Count,
            Tournaments = rows.Select(r => new
            {
                r.TournamentId, r.TournamentName, r.GameName, r.StartAt,
                Status = StatusText.Tournament(r.TournamentStatus),
                StatusClass = StatusText.TournamentClass(r.TournamentStatus),
                r.Tier, TierLabel = TournamentSponsorsApiController.TierLabel(r.Tier)
            })
        }));
    }
}
