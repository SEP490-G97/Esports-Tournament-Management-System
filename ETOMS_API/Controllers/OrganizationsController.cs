using ETOMS_API.DTOs.Organization;
using ETOMS_API.Services.Interface;
using Microsoft.AspNetCore.Mvc;

namespace ETOMS_API.Controllers;

// STUB TẠM thêm kiểm quyền thay module ORG (Cấn Việt Hùng) — bản trước các action đổi dữ liệu
// (duyệt, đình chỉ, mời, đổi chủ nhiệm...) hoàn toàn không kiểm ai gọi, và CreateOrganization
// còn tin thẳng CreatedByAccountId do client tự gửi lên. Không phải bài làm cá nhân của Hùng.
[Route("api/organizations")]
public sealed class OrganizationsController : ApiControllerBase
{
    private readonly IOrganizationService _organizationService;
    private readonly ICurrentUser _currentUser;

    public OrganizationsController(IOrganizationService organizationService, ICurrentUser currentUser)
    {
        _organizationService = organizationService;
        _currentUser = currentUser;
    }

    [HttpGet]
    public async Task<IActionResult> GetPublicOrganizations(CancellationToken cancellationToken)
        => FromResult(await _organizationService.GetPublicOrganizationsAsync(cancellationToken));

    // Đơn vị của tài khoản đang đăng nhập (kể cả đơn vị chờ duyệt và lời mời chưa chấp nhận).
    [HttpGet("mine")]
    public async Task<IActionResult> GetMine(CancellationToken cancellationToken)
    {
        if (!_currentUser.IsAuthenticated) return Unauthorized();
        return FromResult(await _organizationService.GetMyOrganizationsAsync(_currentUser.UserId!.Value, cancellationToken));
    }

    [HttpGet("{organizationId:int}")]
    public async Task<IActionResult> GetPublicProfile(int organizationId, CancellationToken cancellationToken)
        => FromResult(await _organizationService.GetPublicProfileAsync(organizationId, _currentUser.UserId, User.IsInRole(ETOMS_API.Utils.AccountRoles.Admin), cancellationToken));

    [HttpPost]
    public async Task<IActionResult> CreateOrganization(
        [FromBody] CreateOrganizationRequest request,
        CancellationToken cancellationToken)
    {
        if (!_currentUser.IsAuthenticated) return Unauthorized();
        return FromResult(await _organizationService.CreateAsync(request, _currentUser.UserId!.Value, cancellationToken));
    }

    // Sửa thông tin hồ sơ đơn vị đang chờ duyệt (quay lại bước 1 của trang đăng ký).
    [HttpPut("{organizationId:int}")]
    public async Task<IActionResult> UpdatePendingOrganization(int organizationId, [FromBody] CreateOrganizationRequest request, CancellationToken cancellationToken)
    {
        if (!_currentUser.IsAuthenticated) return Unauthorized();
        return FromResult(await _organizationService.UpdatePendingAsync(organizationId, request, _currentUser.UserId!.Value, cancellationToken));
    }

    [HttpPost("{organizationId:int}/documents")]
    [Consumes("multipart/form-data")]
    public async Task<IActionResult> UploadDocument(
        int organizationId,
        [FromForm] string documentType,
        [FromForm] IFormFile file,
        CancellationToken cancellationToken)
    {
        var denied = await RequireChairOrAdminAsync(organizationId);
        if (denied is not null) return denied;
        return FromResult(await _organizationService.UploadDocumentAsync(
            organizationId, documentType, file, _currentUser.UserId!.Value, cancellationToken));
    }

    // GET api/organizations/{id}/documents — chủ nhiệm / Admin xem hồ sơ giấy tờ (organization-register.js làm tiếp bước 2).
    [HttpGet("{organizationId:int}/documents")]
    public async Task<IActionResult> GetDossier(int organizationId, CancellationToken cancellationToken)
    {
        var denied = await RequireChairOrAdminAsync(organizationId);
        if (denied is not null) return denied;
        return FromResult(await _organizationService.GetDossierAsync(organizationId, cancellationToken));
    }

    [HttpGet("review-queue")]
    public async Task<IActionResult> GetReviewQueue(CancellationToken cancellationToken)
    {
        if (!_currentUser.IsAuthenticated || !await _organizationService.IsAdminAsync(_currentUser.UserId!.Value))
            return StatusCode(403, new { message = "Chỉ Admin được xem hàng chờ duyệt." });
        return FromResult(await _organizationService.GetReviewQueueAsync(cancellationToken));
    }

    [HttpPost("{organizationId:int}/review")]
    public async Task<IActionResult> ReviewOrganization(
        int organizationId,
        [FromBody] ReviewOrganizationRequest request,
        CancellationToken cancellationToken)
    {
        if (!_currentUser.IsAuthenticated || !await _organizationService.IsAdminAsync(_currentUser.UserId!.Value))
            return StatusCode(403, new { message = "Chỉ Admin được xét duyệt đơn vị tổ chức." });
        return FromResult(await _organizationService.ReviewAsync(organizationId, request, _currentUser.UserId!.Value, cancellationToken));
    }

    [HttpGet("{organizationId:int}/members")]
    public async Task<IActionResult> GetMembers(int organizationId, CancellationToken cancellationToken)
        => FromResult(await _organizationService.GetMembersAsync(organizationId, cancellationToken));

    [HttpPost("{organizationId:int}/members")]
    public async Task<IActionResult> InviteMember(
        int organizationId,
        [FromBody] InviteOrganizationMemberRequest request,
        CancellationToken cancellationToken)
    {
        var denied = await RequireChairOrAdminAsync(organizationId);
        if (denied is not null) return denied;
        return FromResult(await _organizationService.InviteMemberAsync(organizationId, request, cancellationToken));
    }

    [HttpPost("{organizationId:int}/members/{memberId:int}/accept")]
    public async Task<IActionResult> AcceptInvitation(
        int organizationId,
        int memberId,
        CancellationToken cancellationToken)
    {
        if (!_currentUser.IsAuthenticated) return Unauthorized();
        return FromResult(await _organizationService.AcceptInvitationAsync(
            organizationId, memberId, _currentUser.UserId!.Value, cancellationToken));
    }

    // Người được mời từ chối lời mời vào đơn vị.
    [HttpPost("{organizationId:int}/members/{memberId:int}/decline")]
    public async Task<IActionResult> DeclineInvitation(int organizationId, int memberId, CancellationToken cancellationToken)
    {
        if (!_currentUser.IsAuthenticated) return Unauthorized();
        return FromResult(await _organizationService.DeclineInvitationAsync(organizationId, memberId, _currentUser.UserId!.Value, cancellationToken));
    }

    // Kiểm email người cần mời ngay khi đang gõ (ô mời thành viên / ô email người cùng lập đơn vị).
    // Có organizationId: chỉ chủ nhiệm đơn vị hoặc Admin. Không có (đang lập đơn vị mới): tài khoản Ban tổ chức.
    // POST (email nằm trong thân yêu cầu, không nằm trên đường dẫn / nhật ký truy cập).
    public sealed record InviteeCheckRequest(string? Email, int? OrganizationId);

    [HttpPost("invitee-check")]
    public async Task<IActionResult> CheckInvitee([FromBody] InviteeCheckRequest request, CancellationToken cancellationToken)
    {
        if (!_currentUser.IsAuthenticated) return Unauthorized();
        var email = request?.Email;
        var organizationId = request?.OrganizationId;
        if (organizationId is int oid)
        {
            var denied = await RequireChairOrAdminAsync(oid);
            if (denied is not null) return denied;
        }
        else if (!User.IsInRole(ETOMS_API.Utils.AccountRoles.Organizer) && !User.IsInRole(ETOMS_API.Utils.AccountRoles.Admin))
        {
            return StatusCode(403, new { message = "Chỉ tài khoản Ban tổ chức được kiểm email người cùng lập đơn vị." });
        }
        return FromResult(await _organizationService.CheckInviteeAsync(email, organizationId, _currentUser.UserId!.Value, cancellationToken));
    }

    [HttpPatch("{organizationId:int}/members/{memberId:int}")]
    public async Task<IActionResult> UpdateMemberRole(
        int organizationId,
        int memberId,
        [FromBody] UpdateOrganizationMemberRoleRequest request,
        CancellationToken cancellationToken)
    {
        var denied = await RequireChairOrAdminAsync(organizationId);
        if (denied is not null) return denied;
        return FromResult(await _organizationService.UpdateMemberRoleAsync(
            organizationId, memberId, request.Role, cancellationToken));
    }

    [HttpPost("{organizationId:int}/chair-transfer")]
    public async Task<IActionResult> TransferChair(
        int organizationId,
        [FromBody] TransferOrganizationChairRequest request,
        CancellationToken cancellationToken)
    {
        var denied = await RequireChairOrAdminAsync(organizationId);
        if (denied is not null) return denied;
        return FromResult(await _organizationService.TransferChairAsync(
            organizationId, request.NewChairAccountId, cancellationToken));
    }

    [HttpGet("{organizationId:int}/reputation")]
    public async Task<IActionResult> GetReputation(int organizationId, CancellationToken cancellationToken)
        => FromResult(await _organizationService.GetReputationAsync(organizationId, cancellationToken));

    [HttpPost("{organizationId:int}/suspension")]
    public async Task<IActionResult> SuspendOrganization(
        int organizationId,
        [FromBody] SuspendOrganizationRequest request,
        CancellationToken cancellationToken)
    {
        if (!_currentUser.IsAuthenticated || !await _organizationService.IsAdminAsync(_currentUser.UserId!.Value))
            return StatusCode(403, new { message = "Chỉ Admin được đình chỉ đơn vị tổ chức." });
        return FromResult(await _organizationService.SuspendAsync(organizationId, request.Reason, cancellationToken, _currentUser.UserId));
    }

    private async Task<IActionResult?> RequireChairOrAdminAsync(int organizationId)
    {
        if (!_currentUser.IsAuthenticated) return Unauthorized();
        var uid = _currentUser.UserId!.Value;
        if (await _organizationService.IsActiveChairAsync(organizationId, uid) || await _organizationService.IsAdminAsync(uid))
            return null;
        return StatusCode(403, new { message = "Chỉ chủ nhiệm đơn vị hoặc Admin được thao tác." });
    }
}
