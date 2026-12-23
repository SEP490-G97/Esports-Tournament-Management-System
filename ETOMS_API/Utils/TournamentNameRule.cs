using ETOMS_API.Models;
using Microsoft.EntityFrameworkCore;

namespace ETOMS_API.Utils;

// Luật tên giải (23/12, nhóm yêu cầu sau khi thấy hai BTC tạo hai giải LMHT trùng tên): trong MỘT tựa game không có hai giải
// cùng tên — tính mọi Ban tổ chức, tính cả bản nháp, không phân biệt hoa/thường và khoảng trắng thừa; giải đã hủy không tính.
// Cùng tinh thần luật tên đội (duy nhất trong một tựa game). Áp dụng ở: trình tạo giải (bước 1), trang Sửa thông tin,
// nhân bản giải, và điều kiện xuất bản (chặn cả dữ liệu trùng có từ trước luật này).
internal static class TournamentNameRule
{
    public const string TakenMessage = "Tựa game này đã có giải mang tên này. Hãy đặt tên khác, ví dụ thêm mùa hoặc năm.";

    // Bỏ khoảng trắng hai đầu và gộp nhiều khoảng trắng liền nhau thành một ("Giải   A " → "Giải A"). Tên đội cũng dùng (TeamService).
    public static string Normalize(string? name) => string.Join(' ', (name ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    // Đã có giải khác (khác exceptTournamentId, chưa hủy) cùng tựa game mang tên này chưa.
    public static Task<bool> IsTakenAsync(IQueryable<Tournament> tournaments, string name, int gameId, int exceptTournamentId = 0)
    {
        var lower = Normalize(name).ToLower();
        return tournaments.AnyAsync(t => t.GameId == gameId && t.Status != "CANCELLED"
            && t.TournamentId != exceptTournamentId && t.Name.ToLower() == lower);
    }

    // Tên hoặc tựa game có đổi so với giải đang sửa không (chỉ kiểm trùng khi đổi, để giải cũ đang trùng vẫn sửa được phần khác).
    public static bool Changes(Tournament t, string newName, int newGameId) =>
        t.GameId != newGameId || !string.Equals(Normalize(t.Name), Normalize(newName), StringComparison.OrdinalIgnoreCase);

    // Hệ thống chạy một máy chủ: khóa trong tiến trình để hai yêu cầu cùng lúc (bấm đúp, hai BTC cùng tạo một tên)
    // không cùng qua bước kiểm rồi cùng ghi. Giữ khóa từ lúc kiểm tới khi SaveChanges xong.
    public static readonly SemaphoreSlim Gate = new(1, 1);
}
