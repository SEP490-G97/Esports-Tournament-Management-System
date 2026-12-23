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
    private readonly IServiceScopeFactory _scopes;

    // Trận → giải (một trận không bao giờ đổi giải). Báo cáo / tranh chấp / bằng chứng chỉ có MatchId — cần biết giải của trận
    // để trang của GIẢI (bảng điều hành, quản lý, lịch) cũng tự cập nhật khi đội nộp báo cáo hay mở tranh chấp.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, int> MatchTournament = new();
    private const string UnresolvedMatch = "?match:";   // dấu tạm trong danh sách chủ đề: trận chưa biết giải, tra khi phát

    public LiveChangeInterceptor(IHubContext<NotificationHub> hub, ILogger<LiveChangeInterceptor> log, IServiceScopeFactory scopes)
    {
        _hub = hub;
        _log = log;
        _scopes = scopes;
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
        // Trận đang được theo dõi trong lần lưu này (thường service vừa đọc trận để kiểm luật) → nhớ giải của nó.
        foreach (var m in ctx.ChangeTracker.Entries<ETOMS_API.Models.Match>())
            if (m.Entity.MatchId > 0 && m.Entity.TournamentId > 0) MatchTournament[m.Entity.MatchId] = m.Entity.TournamentId;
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
            // Dòng thuộc một trận nhưng không có cột giải (báo cáo, tranh chấp, bằng chứng, yêu cầu đổi người...): thêm giải của trận.
            if (e.Metadata.FindProperty("TournamentId") is null && e.Metadata.FindProperty("MatchId") is not null
                && e.Property("MatchId").CurrentValue is int matchId && matchId > 0)
                topics.Add(MatchTournament.TryGetValue(matchId, out var tid) ? "tournament:" + tid : UnresolvedMatch + matchId);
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
        _ = SendAsync(topics).ContinueWith(t =>
            _log.LogWarning(t.Exception, "Phát tín hiệu dữ liệu thay đổi thất bại"), TaskContinuationOptions.OnlyOnFaulted);
    }

    // Phát "changed". Trận chưa biết giải (service đọc trận không theo dõi) thì tra 1 câu SQL bằng context riêng rồi mới phát.
    private async Task SendAsync(HashSet<string> topics)
    {
        var unresolved = topics.Where(t => t.StartsWith(UnresolvedMatch, StringComparison.Ordinal)).ToList();
        if (unresolved.Count > 0)
        {
            topics.ExceptWith(unresolved);
            var ids = unresolved.Select(t => int.Parse(t.AsSpan(UnresolvedMatch.Length))).ToList();
            try
            {
                using var scope = _scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<ETOMS_API.Repositories.EtomsDbContext>();
                var pairs = await db.Matches.AsNoTracking().Where(m => ids.Contains(m.MatchId))
                    .Select(m => new { m.MatchId, m.TournamentId }).ToListAsync();
                foreach (var p in pairs)
                {
                    MatchTournament[p.MatchId] = p.TournamentId;
                    topics.Add("tournament:" + p.TournamentId);
                }
            }
            catch (Exception ex) { _log.LogWarning(ex, "Không tra được giải của trận để phát thời gian thực"); }
        }
        await _hub.Clients.All.SendAsync("changed", new { topics = topics.ToArray() });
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
