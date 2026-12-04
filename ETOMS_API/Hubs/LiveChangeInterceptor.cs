using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace ETOMS_API.Hubs;

/// <summary>
/// Cập nhật dữ liệu thời gian thực cho MỌI trang (góp ý 04/12: "như cuộc trò chuyện gửi tin nhắn — trọng tài điểm danh /
/// nhập tỉ số thì màn hình người chơi phải hiện ngay, không phải tải lại trang").
/// Sau mỗi lần lưu thành công, máy chủ phát một tín hiệu ngắn "changed" qua <see cref="NotificationHub"/> tới mọi trình duyệt
/// đang mở web, chỉ gồm các "chủ đề" vừa đổi, ví dụ <c>match:171</c>, <c>tournament:40</c>, <c>team:5</c>.
/// Tín hiệu KHÔNG chứa dữ liệu: trang nào đang xem đúng trận / giải / đội đó tự gọi lại API (đã kiểm quyền như thường) để vẽ lại.
/// </summary>
public sealed class LiveChangeInterceptor : SaveChangesInterceptor, IDbTransactionInterceptor
{
    // Bảng không ai đang "xem" trên trang, hoặc đổi liên tục mà không có ý nghĩa hiển thị: không phát.
    private static readonly HashSet<string> Ignored = new(StringComparer.OrdinalIgnoreCase)
    {
        "AuditLog", "AuthToken", "Notification",   // thông báo đã có kênh "notify" riêng
    };

    // Khóa ngoại → chủ đề. Vd đổi MatchReport của trận 171 thì trang trận 171 cũng tự làm mới.
    private static readonly (string Property, string Topic)[] Parents =
    {
        ("MatchId", "match"), ("TournamentId", "tournament"), ("TeamId", "team"), ("TeamAid", "team"), ("TeamBid", "team"),
        ("RegistrationId", "registration"), ("OrganizationId", "organization"), ("DisputeId", "dispute"), ("AccountId", "account"),
    };

    private readonly ConditionalWeakTable<DbContext, HashSet<string>> _pending = new();
    private readonly IHubContext<NotificationHub> _hub;
    private readonly ILogger<LiveChangeInterceptor> _log;

    public LiveChangeInterceptor(IHubContext<NotificationHub> hub, ILogger<LiveChangeInterceptor> log)
    {
        _hub = hub;
        _log = log;
    }

    // Thời gian thực chỉ là phần phụ: lỗi ở đây (vd thực thể lạ) TUYỆT ĐỐI không được làm hỏng thao tác lưu → bắt hết, ghi log.
    private void Collect(DbContext? ctx)
    {
        try { CollectCore(ctx); }
        catch (Exception ex) { _log.LogWarning(ex, "Không gom được chủ đề thay đổi để phát thời gian thực"); }
    }

    private void CollectCore(DbContext? ctx)
    {
        if (ctx is null) return;
        HashSet<string>? topics = null;
        foreach (var e in ctx.ChangeTracker.Entries())
        {
            if (e.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted)) continue;
            var type = e.Metadata.ClrType.Name;
            if (Ignored.Contains(type)) continue;
            topics ??= new HashSet<string>(StringComparer.Ordinal);
            topics.Add(type.ToLowerInvariant() + ":*");   // trang danh sách (vd trọng tài xem mọi trận) nghe theo loại
            // Khóa chính: dòng mới chưa có mã — lấy lại sau khi lưu (SavedChanges).
            if (e.State != EntityState.Added && Key(e) is { } id) topics.Add(type.ToLowerInvariant() + ":" + id);
            foreach (var (prop, topic) in Parents)
            {
                var p = e.Metadata.FindProperty(prop);
                if (p is null) continue;
                var entry = e.Property(prop);
                if (entry.CurrentValue is int cur && cur > 0) topics.Add(topic + ":" + cur);
                if (e.State == EntityState.Modified && entry.OriginalValue is int old && old > 0) topics.Add(topic + ":" + old);
            }
        }
        if (topics is not null)
        {
            // Dòng mới: nhớ lại entry để lấy mã sau khi lưu.
            var added = ctx.ChangeTracker.Entries().Where(x => x.State == EntityState.Added && !Ignored.Contains(x.Metadata.ClrType.Name)).ToList();
            if (added.Count > 0)
            {
                if (_added.TryGetValue(ctx, out var prevAdded)) prevAdded.AddRange(added); else _added.AddOrUpdate(ctx, added);
            }
            if (_pending.TryGetValue(ctx, out var prev)) prev.UnionWith(topics); else _pending.AddOrUpdate(ctx, topics);
        }
    }

    private readonly ConditionalWeakTable<DbContext, List<Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry>> _added = new();

    private static string? Key(Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry e)
    {
        var pk = e.Metadata.FindPrimaryKey();
        if (pk is null || pk.Properties.Count != 1) return null;
        return e.Property(pk.Properties[0].Name).CurrentValue is int id && id > 0 ? id.ToString() : null;
    }

    private void Push(DbContext? ctx, bool committed = false)
    {
        try { PushCore(ctx, committed); }
        catch (Exception ex) { _log.LogWarning(ex, "Phát tín hiệu dữ liệu thay đổi thất bại"); Drop(ctx); }
    }

    private void PushCore(DbContext? ctx, bool committed)
    {
        if (ctx is null || !_pending.TryGetValue(ctx, out var topics)) return;
        // Đang trong giao dịch: trang khác đọc lại lúc này vẫn thấy dữ liệu CŨ (chưa commit) → chờ commit rồi mới phát.
        if (!committed && ctx.Database.CurrentTransaction is not null) { AddNewKeys(ctx, topics); return; }
        AddNewKeys(ctx, topics);
        _pending.Remove(ctx);
        // Không chờ: phát chậm hay lỗi cũng không làm chậm / hỏng thao tác vừa lưu.
        _ = _hub.Clients.All.SendAsync("changed", new { topics = topics.ToArray() }).ContinueWith(t =>
            _log.LogWarning(t.Exception, "Phát tín hiệu dữ liệu thay đổi thất bại"), TaskContinuationOptions.OnlyOnFaulted);
    }

    private void AddNewKeys(DbContext ctx, HashSet<string> topics)
    {
        if (!_added.TryGetValue(ctx, out var added)) return;
        _added.Remove(ctx);
        foreach (var e in added)
            if (Key(e) is { } id) topics.Add(e.Metadata.ClrType.Name.ToLowerInvariant() + ":" + id);
    }

    private void Drop(DbContext? ctx)
    {
        if (ctx is null) return;
        _pending.Remove(ctx);
        _added.Remove(ctx);
    }

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Collect(eventData.Context);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Collect(eventData.Context);
        return ValueTask.FromResult(result);
    }

    public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        Push(eventData.Context);
        return result;
    }

    public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        Push(eventData.Context);
        return ValueTask.FromResult(result);
    }

    // Giao dịch do code tự mở (BeginTransaction): phát sau khi commit; rollback thì bỏ.
    public void TransactionCommitted(System.Data.Common.DbTransaction transaction, TransactionEndEventData eventData) => Push(eventData.Context, committed: true);

    public Task TransactionCommittedAsync(System.Data.Common.DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        Push(eventData.Context, committed: true);
        return Task.CompletedTask;
    }

    public void TransactionRolledBack(System.Data.Common.DbTransaction transaction, TransactionEndEventData eventData) => Drop(eventData.Context);

    public Task TransactionRolledBackAsync(System.Data.Common.DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        Drop(eventData.Context);
        return Task.CompletedTask;
    }

    public override void SaveChangesFailed(DbContextErrorEventData eventData) => Drop(eventData.Context);

    public override Task SaveChangesFailedAsync(DbContextErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        Drop(eventData.Context);
        return Task.CompletedTask;
    }
}
