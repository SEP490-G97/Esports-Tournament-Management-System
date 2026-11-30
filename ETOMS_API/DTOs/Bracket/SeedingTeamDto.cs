namespace ETOMS_API.DTOs.Bracket;

// BRK-02: 1 đội trong danh sách xếp hạt giống (đã được duyệt — APPROVED).
public class SeedingTeamDto
{
    public int TeamId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Tag { get; set; } = string.Empty;
    public int SeedRank { get; set; } // 1 = hạt giống cao nhất (theo thứ tự duyệt đơn)
    // Góp ý 30/11: Elo tính từ các trận đã có kết quả của cùng tựa game, và bậc hạng theo Elo trong giải.
    public int Elo { get; set; }
    public int MatchesPlayed { get; set; }
    public int Tier { get; set; }          // 0 = Kim cương … 3 = Bạc
    public string TierLabel { get; set; } = string.Empty;
}
