using System.Diagnostics;
using System.Net.Sockets;
using MySql.Data.MySqlClient;

namespace ETOMS_API.Repositories;

// 22/12: BỎ hẳn việc tự chuyển sang database dự phòng giữa chừng (DbFailover cũ). Chuyển giữa chừng làm dữ liệu
// chia đôi hai nơi: bản sao trên máy cũ hơn DB chung nên mất mạng rồi có lại là báo "không tìm thấy trận", giải tạo
// lúc đó nằm ở bản sao. Nay ứng dụng chỉ dùng ĐÚNG MỘT database ghi trong ConnectionStrings.
// Còn giữ một việc: database là MySQL trên chính máy này (chạy offline) mà chưa bật thì tự bật
// (Offline:MysqldExe + Offline:MysqldArgs + Offline:WorkingDirectory), chờ tối đa 20 giây.
[DebuggerNonUserCode]
public static class LocalMySql
{
    public static void EnsureStarted(string connectionString, IConfiguration cfg, ILogger log)
    {
        var exe = cfg["Offline:MysqldExe"];
        if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe)) return;
        var cs = new MySqlConnectionStringBuilder(connectionString);
        if (cs.Server is not ("127.0.0.1" or "localhost")) return;
        var port = (int)(cs.Port == 0 ? 3306 : cs.Port);
        if (PortOpen(port)) return;
        try
        {
            Process.Start(new ProcessStartInfo(exe, cfg["Offline:MysqldArgs"] ?? "")
            {
                UseShellExecute = false, CreateNoWindow = true,
                WorkingDirectory = cfg["Offline:WorkingDirectory"] ?? Path.GetDirectoryName(exe)!
            });
            for (var i = 0; i < 40 && !PortOpen(port); i++) Thread.Sleep(500);
            log.LogInformation("Đã bật MySQL trên máy (cổng {Port}).", port);
        }
        catch (Exception e) { log.LogWarning("Không bật được MySQL trên máy: {Error}", e.Message); }
    }

    private static bool PortOpen(int port)
    {
        try { using var t = new TcpClient(); return t.ConnectAsync("127.0.0.1", port).Wait(300) && t.Connected; }
        catch { return false; }
    }
}
