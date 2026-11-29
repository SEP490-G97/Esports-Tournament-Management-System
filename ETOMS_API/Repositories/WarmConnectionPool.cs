using System.Collections.Concurrent;
using System.Data;
using MySql.Data.MySqlClient;

namespace ETOMS_API.Repositories;

// Database dùng chung ở xa (~160–240 ms mỗi lượt đi về). Đo thực tế: mỗi lần MySql.Data lấy kết nối từ pool của nó
// tốn thêm ~2 lượt (kiểm tra/khởi tạo lại kết nối), nên một API chỉ 1 câu SQL vẫn mất ~3 lượt.
// Nhóm này giữ sẵn tối đa MaxIdle kết nối ĐANG MỞ: mỗi request mượn một kết nối, chạy SQL ngay (1 lượt/câu), xong thì
// trả lại. Kết nối nhàn rỗi quá MaxIdleAge thì bỏ và mở mới, để không dùng phải kết nối đã bị mạng/máy chủ cắt
// (MySQL tự cắt sau wait_timeout = 8 giờ). Kết nối hỏng hoặc còn giao dịch dở thì không trả lại nhóm.
public sealed class WarmConnectionPool : IDisposable
{
    private const int MaxIdle = 16;
    private static readonly TimeSpan MaxIdleAge = TimeSpan.FromMinutes(5);
    private readonly string _connectionString;
    private readonly ConcurrentQueue<(MySqlConnection Conn, DateTime ReturnedAt)> _idle = new();

    public WarmConnectionPool(string connectionString) => _connectionString = connectionString;

    // Kết nối nằm chờ lâu hơn mức này thì hỏi thử máy chủ (Ping, 1 lượt) trước khi giao cho request.
    private static readonly TimeSpan PingAfter = TimeSpan.FromSeconds(30);

    public MySqlConnection Rent()
    {
        while (_idle.TryDequeue(out var item))
        {
            var age = DateTime.UtcNow - item.ReturnedAt;
            // State == Open chỉ là trạng thái phía máy mình: kết nối có thể đã bị mạng / tường lửa / máy chủ cắt ngầm
            // (máy ngủ, đổi wifi, NAT hết hạn) → câu SQL đầu tiên ném "An existing connection was forcibly closed by the
            // remote host" (lỗi 29/11 ở /api/notifications/unread-count). Chờ lâu thì Ping trước; hỏng thì bỏ, lấy cái khác.
            if (item.Conn.State == ConnectionState.Open && age < MaxIdleAge && (age < PingAfter || SafePing(item.Conn)))
                return item.Conn;
            item.Conn.Dispose(); // quá cũ, đã đóng hoặc không còn sống → bỏ
        }
        return new MySqlConnection(_connectionString); // EF tự mở ở câu SQL đầu tiên
    }

    private static bool SafePing(MySqlConnection conn)
    {
        try { return conn.Ping(); } catch { return false; }
    }

    public void Return(MySqlConnection conn)
    {
        if (conn.State == ConnectionState.Open && _idle.Count < MaxIdle)
            _idle.Enqueue((conn, DateTime.UtcNow));
        else
            conn.Dispose();
    }

    public void Dispose()
    {
        while (_idle.TryDequeue(out var item)) item.Conn.Dispose();
    }
}

// Một lần mượn cho một request (scoped): DbContext của request dùng kết nối này, hết request thì trả lại nhóm.
public sealed class WarmConnectionLease : IDisposable
{
    private readonly WarmConnectionPool _pool;
    public MySqlConnection Connection { get; }

    public WarmConnectionLease(WarmConnectionPool pool)
    {
        _pool = pool;
        Connection = pool.Rent();
    }

    public void Dispose() => _pool.Return(Connection);
}
