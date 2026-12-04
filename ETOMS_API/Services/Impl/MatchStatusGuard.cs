using ETOMS_API.Models;
using ETOMS_API.Repositories.Interface;
using Microsoft.EntityFrameworkCore;

namespace ETOMS_API.Services.Impl;

// Chống hai thao tác cùng đổi kết quả một trận một lúc (góp ý 04/12): ví dụ đang chờ hết hạn báo cáo thì tiến trình nền
// tự chốt kết quả / mở tranh chấp, đúng lúc đó trọng tài bấm xử thua hoặc đấu lại. Trước khi đổi trận, mỗi bên gọi
// LockIfStatusAsync TRONG giao dịch: câu "UPDATE ... SET Status = Status WHERE MatchID = @m AND Status IN (...)" vừa khóa
// dòng trận tới khi giao dịch kết thúc, vừa kiểm trạng thái ngay trong DB. Bên tới sau phải chờ bên trước commit, rồi
// thấy trạng thái đã đổi → nhận false và dừng êm (trả câu báo), không ghi đè, không ném lỗi SQL.
internal static class MatchStatusGuard
{
    public const string ChangedMessage = "Trận vừa được cập nhật (đã có kết quả, bị xử thua hoặc đang được xử lý). Vui lòng tải lại trang.";

    /// <summary>true = trận vẫn ở một trong các trạng thái cho trước và dòng trận đã được khóa tới cuối giao dịch.</summary>
    public static async Task<bool> LockIfStatusAsync(IUnitOfWork uow, int matchId, IReadOnlyCollection<string> statuses, CancellationToken ct = default)
    {
        var list = statuses.ToList();
        // MySql.Data trả số dòng KHỚP điều kiện (không phải số dòng đổi giá trị) nên SET Status = Status vẫn trả 1.
        return await uow.Repository<Match>().Query()
            .Where(m => m.MatchId == matchId && list.Contains(m.Status))
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.Status, m => m.Status), ct) > 0;
    }

    public static Task<bool> LockIfStatusAsync(IUnitOfWork uow, int matchId, string status, CancellationToken ct = default)
        => LockIfStatusAsync(uow, matchId, new[] { status }, ct);
}
