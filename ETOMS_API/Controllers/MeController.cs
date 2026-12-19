using ETOMS_API.Repositories;
using ETOMS_API.Repositories.Interface;
using ETOMS_API.Utils;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using static ETOMS_API.DTOs.Auth.AuthDtos;

namespace ETOMS_API.Controllers
{
    [ApiController, Route("api"), Authorize]
    public class MeController(IAccountRepository accounts, IMemoryCache cache) : ControllerBase
    {
        // Mọi trang cần đăng nhập đều gọi /api/me trước khi tải dữ liệu, nên mỗi lần chuyển trang mất thêm một lượt hỏi
        // database ở xa (~150–200 ms). 19/12: giữ kết quả trong RAM 30 giây (cùng thời hạn với AccountStatusCache của
        // BanCheckMiddleware). Khóa gắn DataStamp: sửa hồ sơ, đổi ảnh, đổi vai trò trên máy chủ này là đổi khóa, lần gọi sau
        // đọc lại ngay; tài khoản bị khóa vẫn bị BanCheckMiddleware chặn trước khi tới đây.
        [HttpGet("me")]
        public async Task<IActionResult> Me(CancellationToken ct)
        {
            var id = int.Parse(User.FindFirst("sub")!.Value);
            var key = DataStamp.Key("me:" + id);
            if (cache.TryGetValue(key, out AccountDto? cached) && cached is not null) return Ok(cached);

            var a = await accounts.FindByIdAsync(id, ct);
            if (a is null) return Unauthorized();
            var dto = new AccountDto(a.AccountId, a.Email, a.FullName, a.AvatarUrl, a.Role);
            cache.Set(key, dto, AccountStatusCache.ActiveTtl);
            return Ok(dto);
        }
    }
}
