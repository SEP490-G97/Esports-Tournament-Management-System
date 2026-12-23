using ETOMS_API.DTOs.Recruitment;
using ETOMS_API.Services.Interface;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ETOMS_API.Controllers
{
    // STUB TẠM sửa lại kiểm quyền thay module FA (Nguyễn Quang Anh) — GetCurrentAccountId() cũ
    // đọc sai claim (luôn ra 0 cho mọi người, kể cả JWT thật), nên mọi hành động ở đây trước
    // giờ chạy như tài khoản 0 không tồn tại. Không phải bài làm cá nhân của Quang Anh.
    [ApiController]
    [Route("api/[controller]")]
    public class RecruitmentController : ApiControllerBase
    {
        private readonly IRecruitmentService _recruitmentService;
        private readonly ICurrentUser _currentUser;

        public RecruitmentController(IRecruitmentService recruitmentService, ICurrentUser currentUser)
        {
            _recruitmentService = recruitmentService;
            _currentUser = currentUser;
        }

        private bool TryGetAccountId(out int accountId)
        {
            accountId = _currentUser.UserId ?? 0;
            return _currentUser.IsAuthenticated;
        }

        [HttpPost("lfp")]
        public Task<IActionResult> CreateLFP([FromBody] CreateLFPPostDto dto) => Guard(async () =>
        {
            if (!TryGetAccountId(out var accountId)) return Unauthorized();
            int postId = await _recruitmentService.CreateLFPPostAsync(accountId, dto);
            return CreatedAtAction(nameof(CreateLFP), new { id = postId }, new { Message = "Đăng tin LFP thành công", PostId = postId });
        });

        [HttpPost("lft")]
        public Task<IActionResult> CreateLFT([FromBody] CreateLFTPostDto dto) => Guard(async () =>
        {
            if (!TryGetAccountId(out var accountId)) return Unauthorized();
            int postId = await _recruitmentService.CreateLFTPostAsync(accountId, dto);
            return CreatedAtAction(nameof(CreateLFT), new { id = postId }, new { Message = "Đăng tin LFT thành công", PostId = postId });
        });

        [HttpGet("board")]
        [AllowAnonymous]
        public Task<IActionResult> GetBoard([FromQuery] RecruitmentBoardQueryDto query) => Guard(async () =>
        {
            var result = await _recruitmentService.GetRecruitmentBoardAsync(query);
            return Ok(result);
        });

        [HttpPost("apply")]
        public Task<IActionResult> Apply([FromBody] ApplyLFPPostDto dto) => Guard(async () =>
        {
            if (!TryGetAccountId(out var accountId)) return Unauthorized();
            await _recruitmentService.ApplyToLFPAsync(accountId, dto);
            return Ok(new { Message = "Gửi đơn ứng tuyển thành công." });
        });

        [HttpPost("applications/{requestId}/review")]
        public Task<IActionResult> ReviewApplication(int requestId, [FromBody] ReviewApplicationDto dto) => Guard(async () =>
        {
            if (!TryGetAccountId(out var accountId)) return Unauthorized();
            await _recruitmentService.ReviewApplicationAsync(accountId, requestId, dto);
            return Ok(new { Message = "Xử lý đơn ứng tuyển thành công." });
        });

        // Đơn ứng tuyển đang chờ của tôi (Hồ sơ; trang Tìm đội ẩn nút "Ứng tuyển" với đội đã nộp).
        [HttpGet("my-applications")]
        public Task<IActionResult> MyApplications() => Guard(async () =>
        {
            if (!TryGetAccountId(out var accountId)) return Unauthorized();
            return Ok(await _recruitmentService.GetMyApplicationsAsync(accountId));
        });

        [HttpPost("applications/{teamMemberId:int}/withdraw")]
        public Task<IActionResult> WithdrawApplication(int teamMemberId) => Guard(async () =>
        {
            if (!TryGetAccountId(out var accountId)) return Unauthorized();
            await _recruitmentService.WithdrawApplicationAsync(accountId, teamMemberId);
            return Ok(new { Message = "Đã rút đơn ứng tuyển." });
        });

        [HttpPost("invite")]
        public Task<IActionResult> InvitePlayer([FromBody] InviteFreeAgentDto dto) => Guard(async () =>
        {
            if (!TryGetAccountId(out var accountId)) return Unauthorized();
            await _recruitmentService.InviteFreeAgentAsync(accountId, dto);
            return Ok(new { Message = "Đã gửi lời mời tới người chơi." });
        });
    }
}