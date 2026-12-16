using ETOMS_API.Repositories;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.EntityFrameworkCore;
using MySql.Data.MySqlClient;

namespace ETOMS_API.Exceptions;

// Nơi DUY NHẤT đổi ngoại lệ chưa bắt của API thành phản hồi JSON (tương đương @ControllerAdvice + @ExceptionHandler của Spring).
// Cùng dạng { message, fieldErrors } như ApiControllerBase để giao diện (js/api.js) đọc được.
// Trang HTML trả false: UseExceptionHandler tự hiện /errors/500.html.
public sealed class GlobalExceptionHandler(ILogger<GlobalExceptionHandler> log) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext ctx, Exception ex, CancellationToken ct)
    {
        // UseExceptionHandler("/errors/500.html") đã đổi Request.Path nên phải lấy đường dẫn gốc từ feature.
        PathString path = ctx.Features.Get<IExceptionHandlerPathFeature>()?.Path ?? ctx.Request.Path;
        if (!AnswersJson(ctx.Request.Method, path)) return false;

        var (status, message) = Map(ex);
        // Lỗi nghiệp vụ là chuyện bình thường, không ghi đỏ nhật ký; lỗi hệ thống ghi đủ stack trace.
        if (status >= 500)
            log.LogError(ex, "Lỗi chưa xử lý: {Method} {Path} (mã {TraceId})", ctx.Request.Method, path, ctx.TraceIdentifier);
        else if (ex is not AppException)
            log.LogWarning("{Method} {Path} trả {Status}: {Error}", ctx.Request.Method, path, status, ex.GetBaseException().Message);

        ctx.Response.StatusCode = status;
        var fieldErrors = new Dictionary<string, string>();
        // traceId chỉ kèm lỗi hệ thống: tìm đúng dòng trong nhật ký máy chủ khi người dùng báo lỗi.
        if (status >= 500) await ctx.Response.WriteAsJsonAsync(new { message, fieldErrors, traceId = ctx.TraceIdentifier }, ct);
        else await ctx.Response.WriteAsJsonAsync(new { message, fieldErrors }, ct);
        return true;
    }

    // /api/*, và các lệnh /auth/* gửi bằng fetch (đăng nhập, đăng ký...). GET /auth/*.html là trang HTML.
    private static bool AnswersJson(string method, PathString path)
        => path.StartsWithSegments("/api") || (path.StartsWithSegments("/auth") && !HttpMethods.IsGet(method));

    public static (int Status, string Message) Map(Exception ex) => ex switch
    {
        AppException app => (app.StatusCode, app.Message),
        // BadHttpRequestException kế thừa IOException nên phải xét trước DeadConnection.
        BadHttpRequestException { StatusCode: StatusCodes.Status413PayloadTooLarge } => (413, "Tệp hoặc dữ liệu gửi lên quá lớn."),
        BadHttpRequestException bad => (bad.StatusCode, "Dữ liệu gửi lên không hợp lệ."),
        // Dữ liệu vừa bị người khác xóa / đổi giữa lúc đọc và lưu (góp ý 25/11).
        _ when ex is DbUpdateConcurrencyException || MySqlError(ex) is 1451 or 1452
            => (409, "Dữ liệu bạn đang thao tác vừa được người khác thay đổi hoặc gỡ. Vui lòng tải lại trang rồi thử lại."),
        _ when DeadConnection.Is(ex) => (503, "Máy chủ tạm thời không kết nối được cơ sở dữ liệu. Vui lòng thử lại sau ít phút."),
        // Vi phạm ràng buộc khi lưu: trùng (1062), thiếu (1048), quá dài (1406), ngoài khoảng (1264), CHECK (3819).
        _ when MySqlError(ex) is 1062 or 1048 or 1406 or 1264 or 3819
            => (MySqlError(ex) == 1062 ? 409 : 400, "Không lưu được dữ liệu: dữ liệu chưa hợp lệ hoặc trùng với dữ liệu đã có."),
        _ => (500, "Hệ thống gặp lỗi khi xử lý yêu cầu. Vui lòng thử lại sau."),
    };

    private static int? MySqlError(Exception? ex)
    {
        for (; ex is not null; ex = ex.InnerException)
            if (ex is MySqlException my) return my.Number;
        return null;
    }
}
