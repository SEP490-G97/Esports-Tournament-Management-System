using System.Collections.Concurrent;
using System.Text;
using ETOMS_API.Repositories;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace ETOMS_API.Hubs;

/// <summary>
/// Bình luận + tặng quà khi xem livestream (UC-46, góp ý 04/12). Đi qua cùng kết nối SignalR của <see cref="NotificationHub"/>:
/// mỗi livestream là một nhóm "stream:{id}"; tin mới phát tới mọi người đang xem kênh đó ngay lập tức.
/// <list type="bullet">
/// <item>Không thêm bảng (giới hạn 35 bảng): bình luận chỉ giữ trong bộ nhớ máy chủ, 80 tin gần nhất mỗi kênh, để người vào
/// sau vẫn thấy cuộc trò chuyện đang diễn ra. Máy chủ khởi động lại thì khung bình luận trống — như chat của buổi phát.</item>
/// <item>Quà là hiệu ứng ảo MIỄN PHÍ (tim, vỗ tay, cúp…), không mua, không có số dư (LI-02: không tích hợp thanh toán).</item>
/// <item>Khách xem được bình luận; muốn gửi phải đăng nhập, tài khoản đang hoạt động. Chỉ gửi khi kênh "Đang phát".</item>
/// <item>Chống spam: tối đa 200 ký tự, mỗi người 1 bình luận / 2 giây, 1 quà / 3 giây. Ban tổ chức của giải và Quản trị viên xóa được bình luận.</item>
/// </list>
/// </summary>
public sealed class StreamChatStore
{
    public const int MaxBody = 200;
    public static readonly TimeSpan ChatGap = TimeSpan.FromSeconds(2);   // mỗi người 1 bình luận / 2 giây
    public static readonly TimeSpan GiftGap = TimeSpan.FromSeconds(3);   // 1 quà / 3 giây
    private const int Keep = 80;

    public sealed record Gift(string Code, string Label, string Icon);

    public static readonly Gift[] Gifts =
    {
        new("HEART", "Thả tim", "❤️"), new("CLAP", "Vỗ tay", "👏"), new("FIRE", "Cháy quá", "🔥"),
        new("GG", "GG", "🎮"), new("TROPHY", "Cúp vô địch", "🏆"), new("ROCKET", "Tên lửa", "🚀"),
    };

    public sealed record Message(long Id, int LivestreamId, string Kind, int AccountId, string Name, string? AvatarUrl,
        string Body, string? GiftCode, string? GiftIcon, string? GiftLabel, DateTime At);

    public sealed record StreamInfo(int LivestreamId, int TournamentId, string StreamStatus, string TournamentStatus, int OrganizerAccountId, DateTime LoadedAt);
    public sealed record Viewer(int AccountId, string Name, string? AvatarUrl, string Role, string Status, DateTime LoadedAt);

    private long _seq;
    private readonly ConcurrentDictionary<int, LinkedList<Message>> _rooms = new();
    private readonly ConcurrentDictionary<int, int> _giftCounts = new();
    private readonly ConcurrentDictionary<string, DateTime> _lastSend = new();
    public readonly ConcurrentDictionary<int, StreamInfo> Streams = new();
    public readonly ConcurrentDictionary<int, Viewer> Viewers = new();

    public long NextId() => Interlocked.Increment(ref _seq);

    public IReadOnlyList<Message> Recent(int livestreamId)
    {
        if (!_rooms.TryGetValue(livestreamId, out var room)) return Array.Empty<Message>();
        lock (room) return room.ToList();
    }

    public int GiftCount(int livestreamId) => _giftCounts.GetValueOrDefault(livestreamId);

    public void Add(Message m)
    {
        var room = _rooms.GetOrAdd(m.LivestreamId, _ => new LinkedList<Message>());
        lock (room)
        {
            room.AddLast(m);
            while (room.Count > Keep) room.RemoveFirst();
        }
        if (m.Kind == "gift") _giftCounts.AddOrUpdate(m.LivestreamId, 1, (_, n) => n + 1);
    }

    public Message? Remove(int livestreamId, long messageId)
    {
        if (!_rooms.TryGetValue(livestreamId, out var room)) return null;
        lock (room)
        {
            var node = room.First;
            while (node is not null && node.Value.Id != messageId) node = node.Next;
            if (node is null) return null;
            room.Remove(node);
            return node.Value;
        }
    }

    /// <summary>true = được gửi; false = gửi quá nhanh.</summary>
    public bool TryThrottle(int accountId, string kind, TimeSpan gap)
    {
        var key = kind + ":" + accountId;
        var now = DateTime.UtcNow;
        var ok = true;
        _lastSend.AddOrUpdate(key, now, (_, last) => { if (now - last < gap) { ok = false; return last; } return now; });
        return ok;
    }

    /// <summary>Bỏ ký tự điều khiển, gộp khoảng trắng, cắt đúng giới hạn.</summary>
    public static string Clean(string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return string.Empty;
        var sb = new StringBuilder(body.Length);
        var space = false;
        foreach (var ch in body.Trim())
        {
            if (char.IsControl(ch) || char.IsWhiteSpace(ch)) { if (!space) sb.Append(' '); space = true; continue; }
            sb.Append(ch);
            space = false;
        }
        var s = sb.ToString().Trim();
        return s.Length > MaxBody ? s[..MaxBody] : s;
    }
}

/// <summary>Đọc DB cho khung bình luận — có bộ nhớ đệm ngắn vì DB chung ở xa (~200 ms/lượt).</summary>
internal static class StreamChatLookup
{
    private static readonly TimeSpan StreamTtl = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan ViewerTtl = TimeSpan.FromMinutes(5);

    public static async Task<StreamChatStore.StreamInfo?> StreamAsync(StreamChatStore store, EtomsDbContext db, int livestreamId, bool fresh = false)
    {
        if (!fresh && store.Streams.TryGetValue(livestreamId, out var c) && DateTime.UtcNow - c.LoadedAt < StreamTtl) return c;
        var s = await db.Livestreams.AsNoTracking().Where(x => x.LivestreamId == livestreamId)
            .Select(x => new { x.LivestreamId, x.TournamentId, x.Status, TStatus = x.Tournament.Status, x.Tournament.OrganizerAccountId })
            .FirstOrDefaultAsync();
        if (s is null) { store.Streams.TryRemove(livestreamId, out _); return null; }
        var info = new StreamChatStore.StreamInfo(s.LivestreamId, s.TournamentId, s.Status, s.TStatus, s.OrganizerAccountId, DateTime.UtcNow);
        store.Streams[livestreamId] = info;
        return info;
    }

    public static async Task<StreamChatStore.Viewer?> ViewerAsync(StreamChatStore store, EtomsDbContext db, int accountId)
    {
        if (store.Viewers.TryGetValue(accountId, out var c) && DateTime.UtcNow - c.LoadedAt < ViewerTtl) return c;
        var a = await db.Accounts.AsNoTracking().Where(x => x.AccountId == accountId)
            .Select(x => new { x.AccountId, x.FullName, x.AvatarUrl, x.Role, x.Status })
            .FirstOrDefaultAsync();
        if (a is null) return null;
        var v = new StreamChatStore.Viewer(a.AccountId, a.FullName, a.AvatarUrl, a.Role, a.Status, DateTime.UtcNow);
        store.Viewers[accountId] = v;
        return v;
    }
}

/// <summary>
/// Lỗi kết nối database chết (10053, như PR #32) khi gọi hàm của hub: báo WarmConnectionPool để kết nối nằm chờ được Ping lại,
/// và trả câu dễ hiểu cho trình duyệt thay vì lỗi kỹ thuật. Lần bấm sau dùng kết nối mới.
/// </summary>
public sealed class HubDeadConnectionFilter : IHubFilter
{
    public async ValueTask<object?> InvokeMethodAsync(HubInvocationContext invocationContext, Func<HubInvocationContext, ValueTask<object?>> next)
    {
        try { return await next(invocationContext); }
        catch (Exception ex) when (ex is not HubException && DeadConnection.Is(ex))
        {
            WarmConnectionPool.MarkNetworkFailure();
            // Trả câu báo thay vì ném lỗi (ném lỗi làm debugger dừng, máy chủ đứng, trình duyệt báo hết thời gian chờ).
            return new { ok = false, message = "Mất kết nối tạm thời tới máy chủ dữ liệu, vui lòng thử lại." };
        }
    }
}
