using System.Data.Common;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore.Diagnostics;
using MySql.Data.MySqlClient;

namespace ETOMS_API.Repositories;

/// <summary>
/// Tự nối lại khi kết nối tới database chết NGẦM (lỗi 04/12 trên máy các bạn, cả sau PR #32):
/// "Fatal error encountered during command execution" → "Reading from the stream has failed" (EndOfStreamException)
/// hoặc "Unable to write data to the transport connection ... (10053)". DB chung ở xa, mạng / wifi chập chờn làm socket
/// đang mở bị cắt giữa hai câu SQL, kể cả khi đã có gói giữ kết nối (Keepalive) và Ping.
///
/// Trước đây lỗi bay lên tới code service (vd OrganizationService.GetMyOrganizationsAsync) rồi middleware mới chạy lại
/// request — nhưng Visual Studio đang debug đã DỪNG ở dòng service ("Exception User-Unhandled"). Interceptor này tự chạy
/// câu SQL: gặp kết nối chết thì mở kết nối mới và chạy lại NGAY tại đây, lỗi không bao giờ tới code service.
///
/// Chỉ chạy lại khi chắc chắn an toàn:
/// <list type="bullet">
/// <item>không nằm trong giao dịch (mở kết nối mới là mất giao dịch → để lỗi đi như cũ, SaveChanges tự rollback);</item>
/// <item>câu ĐỌC (SELECT / SHOW / WITH), hoặc lỗi xảy ra lúc GỬI câu lệnh (máy chủ chưa nhận đủ gói → chưa chạy gì).</item>
/// </list>
/// Trước khi mở giao dịch trên một kết nối đã im lặng vài giây thì Ping trước; chết thì nối lại.
/// Không dùng ExecutionStrategy thử lại của EF (làm treo MySql.Data — xem DeadConnection.cs).
/// </summary>
public sealed class DeadConnectionRetryInterceptor : DbCommandInterceptor, IDbTransactionInterceptor
{
    private readonly ILogger<DeadConnectionRetryInterceptor> _log;

    // Lần cuối kết nối chạy SQL thành công (Ticks UTC) — để biết kết nối có vừa "còn sống" hay không.
    private static readonly ConditionalWeakTable<DbConnection, StrongBox<long>> LastOk = new();
    private static readonly TimeSpan PingBeforeTransactionAfter = TimeSpan.FromSeconds(3);

    public DeadConnectionRetryInterceptor(ILogger<DeadConnectionRetryInterceptor> log) => _log = log;

    private static void Touch(DbConnection? c)
    {
        if (c is null) return;
        LastOk.GetValue(c, _ => new StrongBox<long>()).Value = DateTime.UtcNow.Ticks;
    }

    private static bool CanRetry(DbCommand command) => command.Transaction is null && command.Connection is not null;

    private static bool IsRead(DbCommand command)
    {
        var sql = command.CommandText.AsSpan().TrimStart();
        return sql.StartsWith("SELECT", StringComparison.OrdinalIgnoreCase) || sql.StartsWith("SHOW", StringComparison.OrdinalIgnoreCase)
            || sql.StartsWith("WITH", StringComparison.OrdinalIgnoreCase) || sql.StartsWith("(SELECT", StringComparison.OrdinalIgnoreCase);
    }

    // Câu GHI không chạy lại được (không biết máy chủ đã chạy chưa), nên kiểm tra kết nối TRƯỚC khi gửi:
    // kết nối im lặng quá vài giây thì Ping; chết thì nối lại rồi mới gửi câu lệnh.
    private void EnsureAliveForWrite(DbCommand command)
    {
        if (IsRead(command) || command.Connection is not MySqlConnection my || !NeedsCheck(my)) return;
        if (!SafePing(my)) Reconnect(my, new IOException("Ping thất bại trước câu lệnh ghi"));
        else Touch(my);
    }

    private async Task EnsureAliveForWriteAsync(DbCommand command)
    {
        if (IsRead(command) || command.Connection is not MySqlConnection my || !NeedsCheck(my)) return;
        if (!await SafePingAsync(my)) await ReconnectAsync(my, new IOException("Ping thất bại trước câu lệnh ghi"));
        else Touch(my);
    }

    private static bool SafeToRerun(DbCommand command, Exception ex)
    {
        if (IsRead(command)) return true;
        // Câu GHI: chỉ chạy lại khi lỗi ở bước gửi (máy chủ chưa nhận được câu lệnh).
        for (var e = ex; e is not null; e = e.InnerException)
            if (e.Message.Contains("Unable to write data", StringComparison.Ordinal) || e.Message.Contains("Connection must be valid and open", StringComparison.Ordinal))
                return true;
        return false;
    }

    private void Reconnect(DbConnection c, Exception ex)
    {
        WarmConnectionPool.MarkNetworkFailure();
        _log.LogInformation("Kết nối database vừa bị cắt ({Reason}) — đã tự nối lại và chạy lại câu lệnh.", ex.GetBaseException().Message);
        try { c.Close(); } catch { /* đã chết */ }
        try { if (c is MySqlConnection my) MySqlConnection.ClearPool(my); } catch { }
        try { c.Open(); }
        catch (Exception e2) when (DbFailover.TrySwitch(e2)) { c.ConnectionString = DbFailover.Current; c.Open(); }   // DB chung mất hẳn → dự phòng
    }

    private async Task ReconnectAsync(DbConnection c, Exception ex)
    {
        WarmConnectionPool.MarkNetworkFailure();
        _log.LogInformation("Kết nối database vừa bị cắt ({Reason}) — đã tự nối lại và chạy lại câu lệnh.", ex.GetBaseException().Message);
        try { await c.CloseAsync(); } catch { /* đã chết */ }
        try { if (c is MySqlConnection my) MySqlConnection.ClearPool(my); } catch { }
        try { await c.OpenAsync(CancellationToken.None); }
        catch (Exception e2) when (DbFailover.TrySwitch(e2)) { c.ConnectionString = DbFailover.Current; await c.OpenAsync(CancellationToken.None); }   // DB chung mất hẳn → dự phòng
    }

    // ---------- Đọc (ToList, First, Count...) ----------
    public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
    {
        if (result.HasResult || !CanRetry(command)) return result;
        EnsureAliveForWrite(command);
        try { var r = command.ExecuteReader(); Touch(command.Connection); return InterceptionResult<DbDataReader>.SuppressWithResult(r); }
        catch (Exception ex) when (DeadConnection.Is(ex) && SafeToRerun(command, ex))
        {
            Reconnect(command.Connection!, ex);
            var r = command.ExecuteReader();
            Touch(command.Connection);
            return InterceptionResult<DbDataReader>.SuppressWithResult(r);
        }
    }

    public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
        InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        if (result.HasResult || !CanRetry(command)) return result;
        await EnsureAliveForWriteAsync(command);
        try { var r = await command.ExecuteReaderAsync(cancellationToken); Touch(command.Connection); return InterceptionResult<DbDataReader>.SuppressWithResult(r); }
        catch (Exception ex) when (DeadConnection.Is(ex) && SafeToRerun(command, ex))
        {
            await ReconnectAsync(command.Connection!, ex);
            var r = await command.ExecuteReaderAsync(cancellationToken);
            Touch(command.Connection);
            return InterceptionResult<DbDataReader>.SuppressWithResult(r);
        }
    }

    // ---------- Một giá trị (SqlQuery scalar) ----------
    public override InterceptionResult<object> ScalarExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
    {
        if (result.HasResult || !CanRetry(command)) return result;
        EnsureAliveForWrite(command);
        try { var v = command.ExecuteScalar(); Touch(command.Connection); return InterceptionResult<object>.SuppressWithResult(v!); }
        catch (Exception ex) when (DeadConnection.Is(ex) && SafeToRerun(command, ex))
        {
            Reconnect(command.Connection!, ex);
            var v = command.ExecuteScalar();
            Touch(command.Connection);
            return InterceptionResult<object>.SuppressWithResult(v!);
        }
    }

    public override async ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand command, CommandEventData eventData,
        InterceptionResult<object> result, CancellationToken cancellationToken = default)
    {
        if (result.HasResult || !CanRetry(command)) return result;
        await EnsureAliveForWriteAsync(command);
        try { var v = await command.ExecuteScalarAsync(cancellationToken); Touch(command.Connection); return InterceptionResult<object>.SuppressWithResult(v!); }
        catch (Exception ex) when (DeadConnection.Is(ex) && SafeToRerun(command, ex))
        {
            await ReconnectAsync(command.Connection!, ex);
            var v = await command.ExecuteScalarAsync(cancellationToken);
            Touch(command.Connection);
            return InterceptionResult<object>.SuppressWithResult(v!);
        }
    }

    // ---------- Ghi (ExecuteUpdate / ExecuteDelete / SQL tay) ----------
    public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
    {
        if (result.HasResult || !CanRetry(command)) return result;
        EnsureAliveForWrite(command);
        try { var n = command.ExecuteNonQuery(); Touch(command.Connection); return InterceptionResult<int>.SuppressWithResult(n); }
        catch (Exception ex) when (DeadConnection.Is(ex) && SafeToRerun(command, ex))
        {
            Reconnect(command.Connection!, ex);
            var n = command.ExecuteNonQuery();
            Touch(command.Connection);
            return InterceptionResult<int>.SuppressWithResult(n);
        }
    }

    public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
        InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        if (result.HasResult || !CanRetry(command)) return result;
        await EnsureAliveForWriteAsync(command);
        try { var n = await command.ExecuteNonQueryAsync(cancellationToken); Touch(command.Connection); return InterceptionResult<int>.SuppressWithResult(n); }
        catch (Exception ex) when (DeadConnection.Is(ex) && SafeToRerun(command, ex))
        {
            await ReconnectAsync(command.Connection!, ex);
            var n = await command.ExecuteNonQueryAsync(cancellationToken);
            Touch(command.Connection);
            return InterceptionResult<int>.SuppressWithResult(n);
        }
    }

    // ---------- Trước khi mở giao dịch (SaveChanges nhiều câu, BeginTransaction) ----------
    // Trong giao dịch không chạy lại được, nên kiểm tra kết nối TRƯỚC: im lặng quá vài giây thì Ping; chết thì nối lại.
    private bool NeedsCheck(DbConnection c) =>
        !LastOk.TryGetValue(c, out var box) || DateTime.UtcNow.Ticks - Interlocked.Read(ref box.Value) > PingBeforeTransactionAfter.Ticks;

    public InterceptionResult<DbTransaction> TransactionStarting(DbConnection connection, TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result)
    {
        if (NeedsCheck(connection) && connection is MySqlConnection my && !SafePing(my))
            Reconnect(connection, new IOException("Ping thất bại trước khi mở giao dịch"));
        return result;
    }

    public async ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(DbConnection connection, TransactionStartingEventData eventData,
        InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default)
    {
        if (NeedsCheck(connection) && connection is MySqlConnection my && !await SafePingAsync(my))
            await ReconnectAsync(connection, new IOException("Ping thất bại trước khi mở giao dịch"));
        return result;
    }

    private static bool SafePing(MySqlConnection c) { try { return c.Ping(); } catch { return false; } }
    private static async Task<bool> SafePingAsync(MySqlConnection c) { try { return await c.PingAsync(); } catch { return false; } }

}
