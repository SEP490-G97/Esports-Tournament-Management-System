using Microsoft.EntityFrameworkCore.Diagnostics;

namespace ETOMS_API.Repositories;

// Góp ý GVHD 30/11: "sang trang mới thì dữ liệu phải cập nhật luôn chứ không phải đợi load lại".
// Vài API đọc nhiều được giữ trong RAM vài chục giây (nhánh đấu, bảng xếp hạng vòng bảng, trang chủ, thống kê, danh mục)
// vì database ở xa. Trước đây sau một thao tác ghi, người dùng vẫn thấy bản cũ cho tới khi hết hạn.
// Nay mỗi lần lưu thay đổi xuống database thì "con dấu dữ liệu" tăng lên; khóa cache gắn con dấu này nên lần đọc kế tiếp
// tự bỏ bản cũ và lấy dữ liệu mới (bản cũ tự hết hạn trong RAM).
public static class DataStamp
{
    private static long _value;

    public static long Value => Interlocked.Read(ref _value);

    public static void Bump() => Interlocked.Increment(ref _value);

    /// <summary>Khóa cache kèm con dấu dữ liệu hiện tại.</summary>
    public static string Key(string baseKey) => baseKey + "@" + Value;
}

/// <summary>Tăng <see cref="DataStamp"/> sau mỗi lần SaveChanges có ghi dòng nào.</summary>
public sealed class DataStampInterceptor : SaveChangesInterceptor
{
    public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        if (result > 0) DataStamp.Bump();
        return result;
    }

    public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        if (result > 0) DataStamp.Bump();
        return ValueTask.FromResult(result);
    }
}

/// <summary>
/// Tăng <see cref="DataStamp"/> cả với lệnh ghi KHÔNG đi qua SaveChanges: ExecuteUpdate/ExecuteDelete và SQL viết tay
/// (vd chuyển Chủ nhiệm đơn vị đổi Tournament.OrganizerAccountId, ghim/bỏ ghim tin). Thiếu phần này thì các thay đổi đó
/// vẫn bị cache cũ che tới khi hết hạn (kiểm lại 03/12).
/// </summary>
public sealed class DataStampCommandInterceptor : DbCommandInterceptor
{
    public override int NonQueryExecuted(System.Data.Common.DbCommand command, CommandExecutedEventData eventData, int result)
    {
        if (result > 0) DataStamp.Bump();
        return result;
    }

    public override ValueTask<int> NonQueryExecutedAsync(System.Data.Common.DbCommand command, CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        if (result > 0) DataStamp.Bump();
        return ValueTask.FromResult(result);
    }
}
