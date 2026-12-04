using System.ComponentModel.DataAnnotations;

namespace ETOMS_API.DTOs.Bracket;

// BRK-01/BRK-02: tham số sinh nhánh đấu — chọn cách xếp hạt giống trước khi dựng cây.
public class GenerateBracketRequest
{
    [Required(ErrorMessage = "Vui lòng chọn cách xếp hạt giống.")]
    // BY_RANKING (thứ tự duyệt đơn) | RANDOM_DRAW (bốc thăm ngẫu nhiên) | MANUAL
    // — RANDOM_DRAW bốc thăm trong từng bậc Elo (góp ý 30/11, gộp 04/12); BY_ELO, TIER_DRAW vẫn nhận cho tương thích.
    // Hai cách mới lưu xuống BracketNode.SeedingMethod là BY_RANKING / RANDOM_DRAW (CHECK của bảng chỉ có 3 giá trị).
    public string SeedingMethod { get; set; } = "BY_RANKING";

    // Chỉ dùng khi SeedingMethod = MANUAL: danh sách TeamId theo đúng thứ tự hạt giống mong muốn.
    public List<int>? ManualOrder { get; set; }
}
