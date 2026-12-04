using MySql.Data.MySqlClient;

namespace ETOMS_API.Repositories;

// Lỗi 04/12 trên máy các bạn: "Fatal error encountered during command execution —> Unable to write data to the transport
// connection: An established connection was aborted by the software in your host machine (10053)".
// Kết nối nằm trong WarmConnectionPool vẫn báo State = Open nhưng socket đã chết (mạng chập chờn / đổi wifi / máy ngủ làm
// gói giữ kết nối TCP thất bại → Windows tự huỷ socket). Câu SQL đầu tiên dùng nó hỏng ngay.
// Program.cs bắt lỗi này: request ĐỌC (GET) được chạy lại một lần trên kết nối mới; mọi request đều báo cho
// WarmConnectionPool để các kết nối đang nằm chờ được Ping lại trước khi dùng.
// (Không dùng ExecutionStrategy thử lại của EF: bật nó làm EF đệm kết quả và MySql.Data treo mọi truy vấn — đã thử 04/12.)
public static class DeadConnection
{
    /// <summary>Lỗi do kết nối tới database chết (gửi / nhận / mở không được), không phải lỗi câu SQL.</summary>
    public static bool Is(Exception? exception)
    {
        for (var e = exception; e is not null; e = e.InnerException)
        {
            if (e is IOException or System.Net.Sockets.SocketException) return true;
            if (e is MySqlException my && (my.Message.StartsWith("Unable to connect to any of the specified MySQL hosts", StringComparison.Ordinal)
                || my.Message.Contains("Connection must be valid and open", StringComparison.Ordinal))) return true;
            if (e is InvalidOperationException op && op.Message.Contains("Connection must be valid and open", StringComparison.Ordinal)) return true;
        }
        return false;
    }
}
