using System.Runtime.CompilerServices;
using ETOMS_API.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace ETOMS_API.Hubs;

// Thông báo thời gian thực (góp ý 28/11: "gửi thông báo thì tài khoản khác phải thấy ngay, không cần tải lại trang").
// Trình duyệt đã đăng nhập mở một kết nối SignalR tới /hubs/notifications (layout.js); mỗi khi một dòng Notification
// mới được lưu, máy chủ đẩy ngay tới đúng tài khoản nhận để chuông cập nhật số chưa đọc và hiện thông báo nhỏ.
// Không kết nối được (mạng chặn WebSocket...) thì chuông vẫn tự hỏi lại định kỳ như trước.
// 04/12: khách (chưa đăng nhập) cũng kết nối được để trang công khai (tỉ số trực tiếp, nhánh đấu) tự cập nhật qua tín hiệu
// "changed". Thông báo riêng "notify" vẫn chỉ gửi theo tài khoản (Clients.User) nên khách không nhận được gì của ai.
[AllowAnonymous]
public sealed class NotificationHub : Hub
{
    public const string Path = "/hubs/notifications";

    private readonly StreamChatStore _chat;
    private readonly ETOMS_API.Repositories.EtomsDbContext _db;

    public NotificationHub(StreamChatStore chat, ETOMS_API.Repositories.EtomsDbContext db)
    {
        _chat = chat;
        _db = db;
    }

    // ---------- Bình luận + tặng quà khi xem livestream (Hubs/StreamChat.cs) ----------
    private static string Room(int livestreamId) => "stream:" + livestreamId;
    private int? Me => int.TryParse(Context.User?.FindFirst("sub")?.Value, out var id) ? id : null;

    private static object Dto(StreamChatStore.Message m) => new
    {
        id = m.Id, livestreamId = m.LivestreamId, kind = m.Kind, accountId = m.AccountId, name = m.Name, avatarUrl = m.AvatarUrl,
        body = m.Body, giftCode = m.GiftCode, giftIcon = m.GiftIcon, giftLabel = m.GiftLabel, at = m.At
    };

    /// <summary>Vào khung bình luận của một livestream: nhận tin gần đây + danh sách quà; từ giờ nhận tin mới ngay.</summary>
    public async Task<object> JoinStream(int livestreamId)
    {
        var s = await StreamChatLookup.StreamAsync(_chat, _db, livestreamId, fresh: true) ?? throw new HubException("Livestream không còn tồn tại.");
        if (s.TournamentStatus == "DRAFT" && Me != s.OrganizerAccountId) throw new HubException("Livestream không còn tồn tại.");
        await Groups.AddToGroupAsync(Context.ConnectionId, Room(livestreamId));
        var viewer = Me is int id ? await StreamChatLookup.ViewerAsync(_chat, _db, id) : null;
        return new
        {
            messages = _chat.Recent(livestreamId).Select(Dto),
            gifts = StreamChatStore.Gifts.Select(g => new { code = g.Code, label = g.Label, icon = g.Icon }),
            giftCount = _chat.GiftCount(livestreamId),
            open = s.StreamStatus == "LIVE" && s.TournamentStatus != "CANCELLED",
            canSend = viewer is { Status: "ACTIVE" },
            canModerate = viewer is not null && (viewer.Role == "ADMIN" || viewer.AccountId == s.OrganizerAccountId),
            maxLength = StreamChatStore.MaxBody,
        };
    }

    public Task LeaveStream(int livestreamId) => Groups.RemoveFromGroupAsync(Context.ConnectionId, Room(livestreamId));

    private async Task<(StreamChatStore.StreamInfo S, StreamChatStore.Viewer V)> SenderAsync(int livestreamId)
    {
        if (Me is not int id) throw new HubException("Vui lòng đăng nhập để bình luận hoặc tặng quà.");
        var v = await StreamChatLookup.ViewerAsync(_chat, _db, id);
        if (v is null || v.Status != "ACTIVE") throw new HubException("Tài khoản của bạn hiện không được phép bình luận.");
        var s = await StreamChatLookup.StreamAsync(_chat, _db, livestreamId) ?? throw new HubException("Livestream không còn tồn tại.");
        if (s.StreamStatus != "LIVE" || s.TournamentStatus == "CANCELLED")
            throw new HubException("Livestream chưa phát hoặc đã kết thúc — khung bình luận đang đóng.");
        return (s, v);
    }

    public async Task SendStreamChat(int livestreamId, string body)
    {
        var text = StreamChatStore.Clean(body);
        if (text.Length == 0) throw new HubException("Vui lòng nhập nội dung bình luận.");
        var (_, v) = await SenderAsync(livestreamId);
        if (!_chat.TryThrottle(v.AccountId, "chat", TimeSpan.FromSeconds(2))) throw new HubException("Bạn bình luận nhanh quá, chờ một chút nhé.");
        var m = new StreamChatStore.Message(_chat.NextId(), livestreamId, "chat", v.AccountId, v.Name, v.AvatarUrl, text, null, null, null, DateTime.UtcNow);
        _chat.Add(m);
        await Clients.Group(Room(livestreamId)).SendAsync("streamChat", Dto(m));
    }

    public async Task SendStreamGift(int livestreamId, string giftCode)
    {
        var gift = StreamChatStore.Gifts.FirstOrDefault(g => g.Code == giftCode) ?? throw new HubException("Quà không hợp lệ.");
        var (_, v) = await SenderAsync(livestreamId);
        if (!_chat.TryThrottle(v.AccountId, "gift", TimeSpan.FromSeconds(3))) throw new HubException("Bạn tặng quà nhanh quá, chờ vài giây nhé.");
        var m = new StreamChatStore.Message(_chat.NextId(), livestreamId, "gift", v.AccountId, v.Name, v.AvatarUrl,
            "đã tặng " + gift.Label, gift.Code, gift.Icon, gift.Label, DateTime.UtcNow);
        _chat.Add(m);
        await Clients.Group(Room(livestreamId)).SendAsync("streamChat", Dto(m));
    }

    /// <summary>Ban tổ chức của giải / Quản trị viên gỡ bình luận không phù hợp.</summary>
    public async Task DeleteStreamChat(int livestreamId, long messageId)
    {
        if (Me is not int id) throw new HubException("Vui lòng đăng nhập.");
        var v = await StreamChatLookup.ViewerAsync(_chat, _db, id);
        var s = await StreamChatLookup.StreamAsync(_chat, _db, livestreamId) ?? throw new HubException("Livestream không còn tồn tại.");
        if (v is null || !(v.Role == "ADMIN" || v.AccountId == s.OrganizerAccountId))
            throw new HubException("Chỉ Ban tổ chức của giải hoặc Quản trị viên mới gỡ được bình luận.");
        if (_chat.Remove(livestreamId, messageId) is not null)
            await Clients.Group(Room(livestreamId)).SendAsync("streamChatRemoved", new { id = messageId });
    }
}

/// <summary>Định danh người dùng của SignalR = claim "sub" (mã tài khoản) trong JWT.</summary>
public sealed class SubClaimUserIdProvider : IUserIdProvider
{
    public string? GetUserId(HubConnectionContext connection) => connection.User?.FindFirst("sub")?.Value;
}

/// <summary>
/// Sau khi lưu thành công, đẩy các thông báo mới (hiện trong web, chưa đọc) tới người nhận qua <see cref="NotificationHub"/>.
/// Một chỗ chung cho mọi nơi tạo Notification (duyệt đơn, mời vào đội, kết quả trận, thông báo hệ thống...).
/// Đăng ký SAU NotificationEmailInterceptor để thấy đúng cài đặt "Nhận thông báo trong web" của từng người.
/// </summary>
public sealed class NotificationPushInterceptor : SaveChangesInterceptor
{
    private readonly ConditionalWeakTable<DbContext, List<Notification>> _pending = new();
    private readonly IHubContext<NotificationHub> _hub;
    private readonly ILogger<NotificationPushInterceptor> _log;

    public NotificationPushInterceptor(IHubContext<NotificationHub> hub, ILogger<NotificationPushInterceptor> log)
    {
        _hub = hub;
        _log = log;
    }

    private void Collect(DbContext? ctx)
    {
        if (ctx is null) return;
        var added = ctx.ChangeTracker.Entries<Notification>().Where(e => e.State == EntityState.Added).Select(e => e.Entity).ToList();
        if (added.Count > 0) _pending.AddOrUpdate(ctx, added);
    }

    private void Push(DbContext? ctx)
    {
        if (ctx is null || !_pending.TryGetValue(ctx, out var list)) return;
        _pending.Remove(ctx);
        try { PushCore(list); }
        catch (Exception ex) { _log.LogWarning(ex, "Đẩy thông báo thời gian thực thất bại"); }   // phần phụ: không làm hỏng thao tác lưu
    }

    private void PushCore(List<Notification> list)
    {
        // Chỉ dòng đã lưu thật (có mã) và hiện trong web (IsRead = false); dòng chỉ gửi email thì không đẩy.
        foreach (var g in list.Where(n => n.NotificationId > 0 && !n.IsRead).GroupBy(n => n.AccountId))
        {
            var last = g.OrderByDescending(n => n.NotificationId).First();
            var payload = new { count = g.Count(), title = last.Title, body = last.Body, linkUrl = last.LinkUrl, type = last.NotificationType };
            // Không chờ: đẩy chậm hay lỗi cũng không làm chậm / hỏng thao tác vừa lưu.
            _ = _hub.Clients.User(g.Key.ToString()).SendAsync("notify", payload).ContinueWith(t =>
                _log.LogWarning(t.Exception, "Đẩy thông báo thời gian thực tới tài khoản {Id} thất bại", g.Key),
                TaskContinuationOptions.OnlyOnFaulted);
        }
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

    public override void SaveChangesFailed(DbContextErrorEventData eventData) { if (eventData.Context is { } c) _pending.Remove(c); }

    public override Task SaveChangesFailedAsync(DbContextErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        if (eventData.Context is { } c) _pending.Remove(c);
        return Task.CompletedTask;
    }
}
