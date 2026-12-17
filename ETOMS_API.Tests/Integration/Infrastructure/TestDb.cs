using MySql.Data.MySqlClient;

namespace ETOMS_API.Tests.Integration.Infrastructure;

// Integration/system tests only run against a LOCAL MySQL copy of etoms_db (never the shared team server).
// Set ETOMS_TEST_DB, e.g. "Server=127.0.0.1;Port=3307;Database=etoms_db;User=etoms_test;Password=...".
public static class TestDb
{
    public const string EnvVar = "ETOMS_TEST_DB";

    public static string? ConnectionString { get; } = Resolve(out var reason) ?? SetReason(reason);
    public static string? SkipReason { get; private set; }

    private static string? SetReason(string? reason) { SkipReason = reason; return null; }

    private static string? Resolve(out string? reason)
    {
        var cs = Environment.GetEnvironmentVariable(EnvVar);
        if (string.IsNullOrWhiteSpace(cs))
        {
            reason = $"{EnvVar} is not set; integration tests need a local MySQL copy of etoms_db.";
            return null;
        }
        var server = new MySqlConnectionStringBuilder(cs).Server;
        if (server is not ("127.0.0.1" or "localhost" or "::1"))
        {
            reason = $"{EnvVar} points to '{server}'. Integration tests refuse to run outside localhost.";
            return null;
        }
        reason = null;
        return cs;
    }

    public static async Task<int> ExecAsync(string sql, params (string Name, object? Value)[] args)
    {
        await using var conn = await OpenAsync();
        await using var cmd = Command(conn, sql, args);
        return await cmd.ExecuteNonQueryAsync();
    }

    public static async Task<T?> ScalarAsync<T>(string sql, params (string Name, object? Value)[] args)
    {
        await using var conn = await OpenAsync();
        await using var cmd = Command(conn, sql, args);
        var v = await cmd.ExecuteScalarAsync();
        return v is null or DBNull ? default : (T)Convert.ChangeType(v, Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T));
    }

    private static async Task<MySqlConnection> OpenAsync()
    {
        var cs = new MySqlConnectionStringBuilder(ConnectionString ?? throw new InvalidOperationException(SkipReason)) { CharacterSet = "utf8mb4", Pooling = false };   // 04/12: kết nối pool của tiến trình test bị hỏng ngầm (995) → mỗi lệnh mở kết nối mới
        var conn = new MySqlConnection(cs.ConnectionString);
        await conn.OpenAsync();
        return conn;
    }

    private static MySqlCommand Command(MySqlConnection conn, string sql, (string Name, object? Value)[] args)
    {
        var cmd = new MySqlCommand(sql, conn);
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return cmd;
    }
}

public sealed class LocalDbFactAttribute : FactAttribute
{
    public LocalDbFactAttribute()
    {
        if (TestDb.ConnectionString is null) Skip = TestDb.SkipReason;
    }
}

public sealed class LocalDbTheoryAttribute : TheoryAttribute
{
    public LocalDbTheoryAttribute()
    {
        if (TestDb.ConnectionString is null) Skip = TestDb.SkipReason;
    }
}
