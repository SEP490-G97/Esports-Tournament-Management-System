namespace ETOMS_API.Exceptions;

// Lỗi nghiệp vụ do chính hệ thống ném ra: Message viết tiếng Việt và được phép hiện cho người dùng.
// Service chỉ cần throw, controller không phải try/catch — GlobalExceptionHandler đổi thành mã HTTP + { message }.
// Ngoại lệ khác (NullReference, LINQ, EF...) coi là lỗi hệ thống: thông báo gốc không đưa ra giao diện.
public abstract class AppException(int statusCode, string message) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}

/// <summary>400 — dữ liệu nhập chưa hợp lệ.</summary>
public sealed class BadRequestException(string message) : AppException(StatusCodes.Status400BadRequest, message);

/// <summary>403 — đã đăng nhập nhưng không có quyền.</summary>
public sealed class ForbiddenException(string message) : AppException(StatusCodes.Status403Forbidden, message);

/// <summary>404 — không có dữ liệu cần tìm.</summary>
public sealed class NotFoundException(string message) : AppException(StatusCodes.Status404NotFound, message);

/// <summary>409 — dữ liệu hợp lệ nhưng trạng thái hiện tại không cho phép (đội đã đủ người, đơn đã nộp...).</summary>
public sealed class ConflictException(string message) : AppException(StatusCodes.Status409Conflict, message);
