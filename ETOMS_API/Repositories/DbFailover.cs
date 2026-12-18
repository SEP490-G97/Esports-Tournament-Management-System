using System.Diagnostics;
using System.Net.Sockets;
using MySql.Data.MySqlClient;

namespace ETOMS_API.Repositories;

// 18/12: tự chuyển sang database DỰ PHÒNG khi database chính (DB chung ở xa) không với tới — mất mạng, server nhóm tắt...
// Chỉ bật khi có ConnectionStrings:EtomsFallback (thường là bản sao DB chung trên MySQL của máy, xem tools/offline);
// không cấu hình thì mọi thứ chạy y như cũ.
//  - Lúc khởi động: thử DB chính (tối đa vài giây); không được thì chạy luôn trên dự phòng.
//  - Đang chạy: mở kết nối tới DB chính thất bại → chuyển hẳn sang dự phòng (KHÔNG tự quay lại, để dữ liệu không bị
//    chia đôi giữa hai nơi). Muốn về DB chính thì chạy lại ứng dụng khi mạng đã ổn.
//  - Offline:MysqldExe (+ Offline:MysqldArgs): dự phòng là MySQL trên máy mà chưa bật thì tự bật.
[DebuggerNonUserCode]
public static class DbFailover
{
    private static readonly object Gate = new();
    private static string _current = "";
    private static string? _fallback;
    private static ILogger? _log;

    /// <summary>Chuỗi kết nối đang dùng (chính, hoặc dự phòng sau khi đã chuyển).</summary>
    public static string Current => Volatile.Read(ref _current);
    public static bool Enabled => _fallback is not null;
    public static bool OnFallback { get; private set; }
    /// <summary>Tăng mỗi lần chuyển: kết nối mở trước đó (tới DB chính) không được dùng lại.</summary>
    public static int Generation { get; private set; }

    public static void Configure(string primary, string? fallback, IConfiguration cfg, ILogger log)
    {
        _log = log;
        _current = primary;
        if (string.IsNullOrWhiteSpace(fallback)) return;
        var fb = new MySqlConnectionStringBuilder(fallback) { CharacterSet = "utf8mb4" };
        _fallback = fb.ConnectionString;
        StartLocalServer(fb, cfg);
        // DB chính ở xa: chờ mở kết nối tối đa 8 giây (bắt tay SSL bình thường 1–4 giây) rồi mới coi là mất kết nối
        var pb = new MySqlConnectionStringBuilder(primary);
        if (pb.ConnectionTimeout > 8) pb.ConnectionTimeout = 8;
        _current = pb.ConnectionString;
        if (!CanOpen(_current)) SwitchToFallback(new Exception("Không mở được kết nối tới database chính lúc khởi động"));
    }

    /// <summary>Lỗi khi MỞ kết nối tới DB chính → chuyển sang dự phòng. Trả true nếu đang (hoặc vừa) dùng dự phòng.</summary>
    public static bool TrySwitch(Exception ex)
    {
        if (!Enabled || ex is OperationCanceledException) return false;
        if (!OnFallback) SwitchToFallback(ex);
        return true;
    }

    private static void SwitchToFallback(Exception ex)
    {
        lock (Gate)
        {
            if (OnFallback || _fallback is null) return;
            OnFallback = true;
            Volatile.Write(ref _current, _fallback);
            Generation++;
            try { MySqlConnection.ClearAllPools(); } catch { /* bỏ qua */ }
            _log?.LogWarning("Database chính không với tới ({Reason}) — ĐÃ CHUYỂN SANG DATABASE DỰ PHÒNG. Chạy lại ứng dụng để dùng lại database chính.",
                ex.GetBaseException().Message);
        }
    }

    private static bool CanOpen(string cs)
    {
        try { using var c = new MySqlConnection(cs); c.Open(); return true; }
        catch { return false; }
    }

    // Dự phòng là MySQL trên chính máy này mà chưa chạy: tự bật (ẩn cửa sổ) và chờ tối đa 20 giây.
    private static void StartLocalServer(MySqlConnectionStringBuilder fb, IConfiguration cfg)
    {
        var exe = cfg["Offline:MysqldExe"];
        if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe) || fb.Server is not ("127.0.0.1" or "localhost")) return;
        var port = (int)(fb.Port == 0 ? 3306 : fb.Port);
        if (PortOpen(port)) return;
        try
        {
            Process.Start(new ProcessStartInfo(exe, cfg["Offline:MysqldArgs"] ?? "")
            {
                UseShellExecute = false, CreateNoWindow = true,
                WorkingDirectory = cfg["Offline:WorkingDirectory"] ?? Path.GetDirectoryName(exe)!
            });
            for (var i = 0; i < 40 && !PortOpen(port); i++) Thread.Sleep(500);
            _log?.LogInformation("Đã bật MySQL dự phòng trên máy (cổng {Port}).", port);
        }
        catch (Exception e) { _log?.LogWarning("Không bật được MySQL dự phòng: {Error}", e.Message); }
    }

    private static bool PortOpen(int port)
    {
        try { using var t = new TcpClient(); return t.ConnectAsync("127.0.0.1", port).Wait(300) && t.Connected; }
        catch { return false; }
    }
}
