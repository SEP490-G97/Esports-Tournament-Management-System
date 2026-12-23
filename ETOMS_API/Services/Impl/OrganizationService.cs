using ETOMS_API.DTOs.Organization;
using ETOMS_API.Models;
using ETOMS_API.Repositories.Interface;
using ETOMS_API.Services.Interface;
using ETOMS_API.Utils;
using Microsoft.EntityFrameworkCore;

namespace ETOMS_API.Services.Impl;

public sealed class OrganizationService : IOrganizationService
{
    // Góp ý nhóm 18/11: tối thiểu 3 Ban tổ chức (tính cả chủ nhiệm) mới lập được đơn vị; form không hỏi loại hình nữa.
    public const int MinOrganizers = 3;
    private const string DefaultType = "INDIVIDUAL";   // giấy tờ: hồ sơ năng lực / minh chứng hoạt động — dùng được cho mọi đơn vị

    private static readonly HashSet<string> OrganizationTypes = new(StringComparer.Ordinal)
    {
        "UNIVERSITY_CLUB",
        "EVENT_COMPANY",
        "INDIVIDUAL"
    };

    private static readonly IReadOnlyDictionary<string, string[]> RequiredDocumentTypes =
        new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["UNIVERSITY_CLUB"] = ["Xác nhận hoặc quyết định thành lập của trường"],
            ["EVENT_COMPANY"] = ["Giấy chứng nhận đăng ký doanh nghiệp"],
            ["INDIVIDUAL"] = ["Hồ sơ năng lực hoặc minh chứng hoạt động tổ chức giải"]
        };

    private static readonly HashSet<string> MemberRoles = new(StringComparer.Ordinal)
    {
        "CHAIR",
        "TOURNAMENT_OPERATOR",
        "MARKETING",
        "REFEREE"
    };

    private readonly IUnitOfWork _unitOfWork;
    private readonly PrivateFileStorage _fileStorage;
    private readonly IWebHostEnvironment _env;

    public OrganizationService(IUnitOfWork unitOfWork, PrivateFileStorage fileStorage, IWebHostEnvironment env)
    {
        _unitOfWork = unitOfWork;
        _fileStorage = fileStorage;
        _env = env;
    }































    // Logo đơn vị (28/11): trước đây lưu thẳng chữ người dùng gõ. Nay link phải tải về được và đúng là ảnh (BannerImage:
    // kiểm chữ ký tệp, chống SSRF, ≤ 5 MB) rồi lưu bản sao trong hệ thống; giữ nguyên nếu là ảnh đã lưu (/uploads/...).
    private async Task<(string? Url, string? Error)> ResolveLogoAsync(string? link, string? current, CancellationToken ct)
    {
        var value = NormalizeOptional(link);
        if (value is null) return (null, null);
        if (value == current || value.StartsWith("/uploads/", StringComparison.OrdinalIgnoreCase)) return (value, null);
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || (uri.Scheme != "http" && uri.Scheme != "https"))
            return (null, "Logo phải là liên kết ảnh bắt đầu bằng http:// hoặc https://.");
        var (saved, error) = await BannerImage.SaveAsync(null, value, _env, ct);
        return saved is null ? (null, "Logo: " + (error ?? "không tải được ảnh từ liên kết này.")) : (saved, null);
    }

    public async Task<Result<OrganizationCreatedResponse>> CreateAsync(
        CreateOrganizationRequest request,
        int creatorAccountId,
        CancellationToken cancellationToken)
    {
        // Góp ý nhóm 18/11: không hỏi loại hình nữa. Cột OrganizationType vẫn NOT NULL (CHECK) nên gán loại chung nhất,
        // giấy tờ yêu cầu là "hồ sơ năng lực / minh chứng hoạt động tổ chức giải" — hợp cho mọi kiểu đơn vị.
        var type = string.IsNullOrWhiteSpace(request.OrganizationType) ? DefaultType : request.OrganizationType.Trim().ToUpperInvariant();
        if (!OrganizationTypes.Contains(type))
        {
            return Result<OrganizationCreatedResponse>.FieldFailure(
                nameof(request.OrganizationType),
                "Loại đơn vị không hợp lệ.");
        }

        // Đơn vị cần tối thiểu MinOrganizers tài khoản Ban tổ chức (tính cả người lập): người lập nhập email các
        // Ban tổ chức cùng lập; họ nhận lời mời và phải chấp nhận trước khi Admin duyệt hồ sơ.
        var emails = (request.MemberEmails ?? new List<string>())
            .Select(e => (e ?? "").Trim()).Where(e => e.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (emails.Count < MinOrganizers - 1)
        {
            return Result<OrganizationCreatedResponse>.FieldFailure(nameof(request.MemberEmails),
                $"Đơn vị cần ít nhất {MinOrganizers} tài khoản Ban tổ chức: nhập email của ít nhất {MinOrganizers - 1} Ban tổ chức cùng lập (ngoài bạn).");
        }
        var cofounders = await _unitOfWork.Repository<Account>().Query().AsNoTracking()
            .Where(a => emails.Contains(a.Email))
            .Select(a => new { a.AccountId, a.Email, a.Role, a.Status })
            .ToListAsync(cancellationToken);
        foreach (var e in emails)
        {
            var acc = cofounders.FirstOrDefault(a => string.Equals(a.Email, e, StringComparison.OrdinalIgnoreCase));
            if (acc is null)
                return Result<OrganizationCreatedResponse>.FieldFailure(nameof(request.MemberEmails), $"Không tìm thấy tài khoản có email {e}.");
            if (acc.AccountId == creatorAccountId)
                return Result<OrganizationCreatedResponse>.FieldFailure(nameof(request.MemberEmails), "Không nhập email của chính bạn — bạn đã là chủ nhiệm.");
            if (acc.Role != "ORGANIZER" || acc.Status != "ACTIVE")
                return Result<OrganizationCreatedResponse>.FieldFailure(nameof(request.MemberEmails),
                    $"{e} không phải tài khoản Ban tổ chức đang hoạt động. Người này cần được Admin cấp tài khoản Ban tổ chức trước.");
            var other = await OtherOrganizationNameAsync(acc.AccountId, null, cancellationToken);
            if (other is not null)
                return Result<OrganizationCreatedResponse>.FieldFailure(nameof(request.MemberEmails), $"{e} đã thuộc đơn vị \"{other}\". {OneOrgRule}");
        }

        var creator = await _unitOfWork.Repository<Account>().Query().AsNoTracking()
            .Where(account => account.AccountId == creatorAccountId)
            .Select(account => new { account.Role, account.Status })
            .FirstOrDefaultAsync(cancellationToken);
        if (creator is null)
        {
            return Result.Failure<OrganizationCreatedResponse>("Không tìm thấy tài khoản đăng ký.", StatusCodes.Status404NotFound);
        }
        // Ban tổ chức là một tổ chức gồm các tài khoản Ban tổ chức (Admin cấp riêng). Tuyển thủ muốn tổ chức giải
        // thì xin làm Ban tổ chức ở Hồ sơ cá nhân trước, không tự lập đơn vị bằng tài khoản tuyển thủ.
        if (creator.Role != "ORGANIZER" || creator.Status != "ACTIVE")
        {
            return Result.Failure<OrganizationCreatedResponse>(
                "Chỉ tài khoản Ban tổ chức được lập đơn vị tổ chức. Tuyển thủ hãy gửi yêu cầu làm Ban tổ chức ở trang Hồ sơ cá nhân.",
                StatusCodes.Status403Forbidden);
        }
        // Mỗi BTC một đơn vị — áp cho cả NGƯỜI LẬP (trước 23/12 chỉ kiểm người cùng lập nên chủ nhiệm đơn vị A vẫn lập được đơn vị B).
        var creatorOrg = await OtherOrganizationNameAsync(creatorAccountId, null, cancellationToken);
        if (creatorOrg is not null)
            return Result.Failure<OrganizationCreatedResponse>($"Bạn đã thuộc đơn vị \"{creatorOrg}\". {OneOrgRule}", StatusCodes.Status409Conflict);

        var contactPhone = PhoneNumber.Normalize(request.ContactPhone);
        if (!PhoneNumber.IsValid(contactPhone))
            return Result<OrganizationCreatedResponse>.FieldFailure(nameof(request.ContactPhone), PhoneNumber.Message);

        var (logoUrl, logoError) = await ResolveLogoAsync(request.LogoUrl, null, cancellationToken);
        if (logoError is not null) return Result<OrganizationCreatedResponse>.FieldFailure(nameof(request.LogoUrl), logoError);

        // Tên đơn vị là duy nhất (UQ_Organization_Name, không phân biệt hoa/thường). Trước 23/12 không kiểm → đặt trùng tên là
        // SaveChanges ném lỗi SQL (Visual Studio dừng, người dùng thấy lỗi 500). Nay báo ngay dưới ô Tên.
        var orgName = TournamentNameRule.Normalize(request.Name);
        if (orgName.Length == 0)
            return Result<OrganizationCreatedResponse>.FieldFailure(nameof(request.Name), "Nhập tên hiển thị của đơn vị.");
        if (await OrganizationNameTakenAsync(orgName, 0, cancellationToken))
            return Result<OrganizationCreatedResponse>.FieldFailure(nameof(request.Name), OrganizationNameTaken);

        var organization = new Organization
        {
            Name = orgName,
            OrganizationType = type,
            ParentOrganization = NormalizeOptional(request.ParentOrganization),
            ContactEmail = NormalizeOptional(request.ContactEmail),
            ContactPhone = contactPhone,
            WebsiteUrl = NormalizeOptional(request.WebsiteUrl),
            LogoUrl = logoUrl,
            Description = NormalizeOptional(request.Description),
            Status = "PENDING",
            CreatedByAccountId = creatorAccountId,
            CreatedAt = DateTime.UtcNow
        };
        var chair = new OrganizationMember
        {
            AccountId = creatorAccountId,
            Role = "CHAIR",
            Status = "ACTIVE",
            JoinedAt = DateTime.UtcNow,
            InvitedAt = DateTime.UtcNow
        };
        organization.OrganizationMembers.Add(chair);
        foreach (var acc in cofounders.Where(a => a.AccountId != creatorAccountId))
            organization.OrganizationMembers.Add(new OrganizationMember { AccountId = acc.AccountId, Role = "TOURNAMENT_OPERATOR", Status = "INVITED", InvitedAt = DateTime.UtcNow });
        _unitOfWork.Repository<Organization>().Add(organization);
        foreach (var acc in cofounders.Where(a => a.AccountId != creatorAccountId))
            _unitOfWork.Repository<Notification>().Add(new Notification
            {
                AccountId = acc.AccountId,
                NotificationType = "SYSTEM",
                Title = "Lời mời cùng lập đơn vị tổ chức",
                Body = $"Bạn được mời cùng lập đơn vị \"{organization.Name}\" (vai trò Điều hành giải). Mở \"Đơn vị của tôi\" để chấp nhận — đơn vị cần đủ {MinOrganizers} Ban tổ chức chấp nhận mới được duyệt.",
                LinkUrl = "/organization/index.html?mine=1",
                Channel = "IN_APP",
                IsRead = false,
                SentAt = DateTime.UtcNow
            });
        try { await _unitOfWork.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateException)
        {
            // Hai người đăng ký cùng một tên đúng cùng lúc: khóa duy nhất của DB chặn người thứ hai.
            return Result<OrganizationCreatedResponse>.FieldFailure(nameof(request.Name), OrganizationNameTaken);
        }

        return Result.Success(
            new OrganizationCreatedResponse(
                organization.OrganizationId,
                organization.Status,
                OrganizationStatusLabel(organization.Status),
                RequiredDocumentTypes[type]),
            "Đã gửi hồ sơ đăng ký đơn vị tổ chức.");
    }

    public async Task<Result<OrganizationDocumentResponse>> UploadDocumentAsync(
        int organizationId,
        string documentType,
        IFormFile file,
        int uploaderAccountId,
        CancellationToken cancellationToken)
    {
        if (file is null)
        {
            return Result<OrganizationDocumentResponse>.FieldFailure(nameof(file), "Hãy chọn tệp giấy tờ để tải lên.");
        }

        var organization = await FindOrganizationAsync(organizationId, cancellationToken);
        if (organization is null)
        {
            return Result.Failure<OrganizationDocumentResponse>("Không tìm thấy đơn vị tổ chức.", StatusCodes.Status404NotFound);
        }

        if (organization.Status != "PENDING")
        {
            return Result.Failure<OrganizationDocumentResponse>("Chỉ hồ sơ đang chờ xét duyệt mới được bổ sung giấy tờ.");
        }

        var normalizedType = (documentType ?? string.Empty).Trim();
        if (normalizedType.Length == 0)
        {
            return Result<OrganizationDocumentResponse>.FieldFailure(nameof(documentType), "Loại giấy tờ không được để trống.");
        }
        var requiredTypes = RequiredDocumentTypes[organization.OrganizationType];
        var typeIndex = Array.IndexOf(requiredTypes, normalizedType);
        if (typeIndex < 0)
        {
            return Result<OrganizationDocumentResponse>.FieldFailure(
                nameof(documentType),
                "Loại giấy tờ không thuộc danh sách yêu cầu của loại đơn vị này.");
        }

        var uploadedCount = await _unitOfWork.Repository<Attachment>().Query()
            .CountAsync(item => item.OwnerType == OrganizationOwnerType && item.OwnerId == organizationId, cancellationToken);
        if (uploadedCount >= MaxDocumentsPerOrganization)
        {
            return Result<OrganizationDocumentResponse>.FieldFailure(
                nameof(file), $"Mỗi hồ sơ được tải tối đa {MaxDocumentsPerOrganization} giấy tờ.");
        }

        StoredPrivateFile storedFile;
        try
        {
            storedFile = await _fileStorage.SaveAsync(
                file, "organization-documents", cancellationToken, OrganizationDocumentName.Prefix(typeIndex, file.FileName));
        }
        catch (InvalidDataException exception)
        {
            return Result<OrganizationDocumentResponse>.FieldFailure(nameof(file), exception.Message);
        }

        // Lược đồ v2.2: giấy tờ đơn vị nằm ở Attachment (OwnerType = ORGANIZATION), không có bảng riêng.
        var document = new Attachment
        {
            OwnerType = OrganizationOwnerType,
            OwnerId = organizationId,
            FileUrl = storedFile.RelativePath,
            FileType = storedFile.RelativePath.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) ? "DOCUMENT" : "IMAGE",
            SizeBytes = file.Length,
            UploadedByAccountId = uploaderAccountId,
            UploadedAt = DateTime.UtcNow
        };
        _unitOfWork.Repository<Attachment>().Add(document);

        try
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch
        {
            await _fileStorage.DeleteAsync(storedFile.RelativePath);
            throw;
        }

        return Result.Success(ToDocumentResponse(document, organization.OrganizationType), "Tải giấy tờ đơn vị thành công.");
    }

    public async Task<Result<OrganizationReviewResponse>> ReviewAsync(
        int organizationId,
        ReviewOrganizationRequest request,
        int reviewerAccountId,
        CancellationToken cancellationToken)
    {
        var organization = await FindOrganizationAsync(organizationId, cancellationToken);
        if (organization is null)
        {
            return Result.Failure<OrganizationReviewResponse>("Không tìm thấy đơn vị tổ chức.", StatusCodes.Status404NotFound);
        }

        if (organization.Status != "PENDING")
        {
            return Result.Failure<OrganizationReviewResponse>("Hồ sơ không còn ở trạng thái chờ xét duyệt.", StatusCodes.Status409Conflict);
        }

        var decision = request.Decision.Trim().ToUpperInvariant();
        if (decision is not ("APPROVE" or "REJECT"))
        {
            return Result<OrganizationReviewResponse>.FieldFailure(nameof(request.Decision), "Quyết định chỉ được là APPROVE hoặc REJECT.");
        }

        var documents = (await _unitOfWork.Repository<Attachment>().Query()
            .AsNoTracking()
            .Where(document => document.OwnerType == OrganizationOwnerType && document.OwnerId == organizationId)
            .OrderBy(document => document.UploadedAt)
            .ToListAsync(cancellationToken))
            .Select(document => ToDocumentResponse(document, organization.OrganizationType))
            .ToArray();
        var reason = NormalizeOptional(request.Reason);
        if (decision == "REJECT" && reason is null)
        {
            return Result<OrganizationReviewResponse>.FieldFailure(nameof(request.Reason), "Từ chối hồ sơ phải ghi rõ lý do.");
        }
        if (decision == "APPROVE")
        {
            var uploadedTypes = documents
                .Select(document => document.DocumentType)
                .ToHashSet(StringComparer.Ordinal);
            var missingTypes = RequiredDocumentTypes[organization.OrganizationType]
                .Where(requiredType => !uploadedTypes.Contains(requiredType))
                .ToArray();
            if (missingTypes.Length > 0)
            {
                return Result<OrganizationReviewResponse>.FieldFailure(
                    nameof(request.Decision),
                    $"Chưa thể duyệt hồ sơ. Còn thiếu: {string.Join(", ", missingTypes)}.");
            }
            var activeOrganizers = await _unitOfWork.Repository<OrganizationMember>().Query()
                .CountAsync(m => m.OrganizationId == organizationId && m.Status == "ACTIVE", cancellationToken);
            if (activeOrganizers < MinOrganizers)
            {
                return Result<OrganizationReviewResponse>.FieldFailure(nameof(request.Decision),
                    $"Chưa thể duyệt: đơn vị mới có {activeOrganizers}/{MinOrganizers} Ban tổ chức đã chấp nhận tham gia.");
            }
        }

        organization.Status = decision == "APPROVE" ? "ACTIVE" : "REJECTED";
        organization.ReviewReason = reason;
        organization.ReviewedByAccountId = reviewerAccountId;
        organization.ReviewedAt = DateTime.UtcNow;
        _unitOfWork.Repository<Organization>().Update(organization);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return Result.Success(new OrganizationReviewResponse(
            organization.OrganizationId,
            organization.Name,
            organization.OrganizationType,
            organization.Status,
            OrganizationStatusLabel(organization.Status),
            organization.ReviewReason,
            organization.CreatedAt,
            RequiredDocumentTypes[organization.OrganizationType],
            documents));
    }

    // Hồ sơ của MỘT đơn vị (loại giấy tờ bắt buộc + giấy tờ đã tải) — trang Tạo hồ sơ dùng để làm tiếp bước 2 sau khi tải lại
    // trang (trước 23/12 F5 ở bước 2 là mất chỗ bổ sung giấy tờ, vì không trang nào khác cho tải giấy tờ).
    public async Task<Result<OrganizationReviewResponse>> GetDossierAsync(int organizationId, CancellationToken cancellationToken)
    {
        var organization = await _unitOfWork.Repository<Organization>().Query().AsNoTracking()
            .FirstOrDefaultAsync(item => item.OrganizationId == organizationId, cancellationToken);
        if (organization is null)
            return Result.Failure<OrganizationReviewResponse>("Không tìm thấy đơn vị tổ chức.", StatusCodes.Status404NotFound);
        var documents = await _unitOfWork.Repository<Attachment>().Query().AsNoTracking()
            .Where(item => item.OwnerType == OrganizationOwnerType && item.OwnerId == organizationId)
            .OrderBy(item => item.UploadedAt)
            .ToListAsync(cancellationToken);
        return Result.Success(new OrganizationReviewResponse(
            organization.OrganizationId,
            organization.Name,
            organization.OrganizationType,
            organization.Status,
            OrganizationStatusLabel(organization.Status),
            organization.ReviewReason,
            organization.CreatedAt,
            RequiredDocumentTypes[organization.OrganizationType],
            documents.Select(document => ToDocumentResponse(document, organization.OrganizationType)).ToArray()));
    }

    public async Task<Result<IReadOnlyList<OrganizationReviewResponse>>> GetReviewQueueAsync(
        CancellationToken cancellationToken)
    {
        var organizations = await _unitOfWork.Repository<Organization>().Query()
            .AsNoTracking()
            .Where(item => item.Status == "PENDING")
            .OrderBy(item => item.CreatedAt)
            .ToListAsync(cancellationToken);
        var organizationIds = organizations.Select(item => item.OrganizationId).ToArray();
        var typeByOrganization = organizations.ToDictionary(item => item.OrganizationId, item => item.OrganizationType);
        var documents = await _unitOfWork.Repository<Attachment>().Query()
            .AsNoTracking()
            .Where(item => item.OwnerType == OrganizationOwnerType && organizationIds.Contains(item.OwnerId))
            .OrderBy(item => item.UploadedAt)
            .ToListAsync(cancellationToken);
        var documentsByOrganization = documents
            .GroupBy(item => item.OwnerId)
            .ToDictionary(group => group.Key,
                group => group.Select(item => ToDocumentResponse(item, typeByOrganization[group.Key])).ToArray());

        var queue = organizations.Select(organization => new OrganizationReviewResponse(
            organization.OrganizationId,
            organization.Name,
            organization.OrganizationType,
            organization.Status,
            OrganizationStatusLabel(organization.Status),
            organization.ReviewReason,
            organization.CreatedAt,
            RequiredDocumentTypes[organization.OrganizationType],
            documentsByOrganization.TryGetValue(organization.OrganizationId, out var organizationDocuments)
                ? organizationDocuments
                : []))
            .ToArray();

        return Result.Success<IReadOnlyList<OrganizationReviewResponse>>(queue);
    }

    public async Task<Result<PublicOrganizationResponse>> GetPublicProfileAsync(
        int organizationId,
        int? viewerAccountId,
        bool viewerIsAdmin,
        CancellationToken cancellationToken)
    {
        var organization = await _unitOfWork.Repository<Organization>().Query()
            .AsNoTracking()
            .FirstOrDefaultAsync(item => item.OrganizationId == organizationId, cancellationToken);
        // Đơn vị chưa duyệt / bị từ chối / bị đình chỉ không công khai, nhưng thành viên của chính đơn vị đó
        // (kể cả người đang được mời) và Admin vẫn phải mở được — thanh điều hướng có liên kết tới đơn vị của tôi.
        var visible = organization is not null && (organization.Status == "ACTIVE" || viewerIsAdmin ||
            (viewerAccountId is int viewer && await _unitOfWork.Repository<OrganizationMember>().Query()
                .AnyAsync(m => m.OrganizationId == organizationId && m.AccountId == viewer && m.Status != "REMOVED", cancellationToken)));
        if (!visible)
        {
            return Result.Failure<PublicOrganizationResponse>("Không tìm thấy đơn vị tổ chức.", StatusCodes.Status404NotFound);
        }

        return Result.Success(await ToPublicResponseAsync(organization!, cancellationToken) with
        {
            Status = organization!.Status,
            StatusLabel = OrganizationStatusLabel(organization.Status)
        });
    }

    public async Task<Result<IReadOnlyList<PublicOrganizationResponse>>> GetPublicOrganizationsAsync(
        CancellationToken cancellationToken)
    {
        var organizations = await _unitOfWork.Repository<Organization>().Query()
            .AsNoTracking()
            .Where(item => item.Status == "ACTIVE")
            .OrderBy(item => item.Name)
            .ToListAsync(cancellationToken);

        var stats = await LoadOrganizationStatsAsync(organizations.Select(item => item.OrganizationId).ToArray(), cancellationToken);
        var responses = organizations.Select(organization => ToPublicResponse(organization, stats)).ToList();

        return Result.Success<IReadOnlyList<PublicOrganizationResponse>>(responses);
    }

    private async Task<PublicOrganizationResponse> ToPublicResponseAsync(
        Organization organization,
        CancellationToken cancellationToken)
        => ToPublicResponse(organization, await LoadOrganizationStatsAsync([organization.OrganizationId], cancellationToken));

    private static PublicOrganizationResponse ToPublicResponse(Organization organization, OrganizationStats stats)
        => new(
            organization.OrganizationId,
            organization.Name,
            organization.OrganizationType,
            OrganizationTypeLabel(organization.OrganizationType),
            organization.ParentOrganization,
            organization.ContactEmail,
            organization.ContactPhone,
            organization.WebsiteUrl,
            organization.LogoUrl,
            organization.Description,
            stats.TournamentsOf(organization.OrganizationId),
            stats.ReputationOf(organization.OrganizationId));

    public async Task<Result<IReadOnlyList<OrganizationMemberResponse>>> GetMembersAsync(
        int organizationId,
        CancellationToken cancellationToken)
    {
        var organizationExists = await _unitOfWork.Repository<Organization>().Query()
            .AnyAsync(item => item.OrganizationId == organizationId, cancellationToken);
        if (!organizationExists)
        {
            return Result.Failure<IReadOnlyList<OrganizationMemberResponse>>("Không tìm thấy đơn vị tổ chức.", StatusCodes.Status404NotFound);
        }

        var members = await _unitOfWork.Repository<OrganizationMember>().Query()
            .AsNoTracking()
            .Where(member => member.OrganizationId == organizationId && member.Status != "REMOVED")
            .OrderBy(member => member.Role)
            .ThenBy(member => member.Account.FullName)
            .Select(ToMemberProjection())
            .ToListAsync(cancellationToken);

        return Result.Success<IReadOnlyList<OrganizationMemberResponse>>(members);
    }

    public async Task<Result<IReadOnlyList<MyOrganizationResponse>>> GetMyOrganizationsAsync(int accountId, CancellationToken cancellationToken)
    {
        var rows = await _unitOfWork.Repository<OrganizationMember>().Query().AsNoTracking()
            .Where(member => member.AccountId == accountId && member.Status != "REMOVED")
            .Select(member => new
            {
                member.OrganizationId,
                member.Organization.Name,
                OrgStatus = member.Organization.Status,
                member.OrganizationMemberId,
                member.Role,
                member.Status
            })
            .ToListAsync(cancellationToken);
        // Lời mời đang chờ lên đầu để người dùng thấy ngay việc cần làm.
        IReadOnlyList<MyOrganizationResponse> list = rows
            .OrderBy(r => r.Status == "INVITED" ? 0 : 1).ThenBy(r => r.Name)
            .Select(r => new MyOrganizationResponse(r.OrganizationId, r.Name, r.OrgStatus, OrganizationStatusLabel(r.OrgStatus),
                r.OrganizationMemberId, r.Role, MemberRoleLabel(r.Role), r.Status, MemberStatusLabel(r.Status)))
            .ToList();
        return Result.Success(list);
    }

    public async Task<Result<OrganizationMemberResponse>> InviteMemberAsync(
        int organizationId,
        InviteOrganizationMemberRequest request,
        CancellationToken cancellationToken)
    {
        var organization = await FindOrganizationAsync(organizationId, cancellationToken);
        if (organization is null)
        {
            return Result.Failure<OrganizationMemberResponse>("Không tìm thấy đơn vị tổ chức.", StatusCodes.Status404NotFound);
        }

        // Đơn vị CHỜ DUYỆT cũng mời được: cần đủ 3 Ban tổ chức chấp nhận mới được duyệt, người cùng lập từ chối / nhập
        // nhầm email thì chủ nhiệm mời người khác (trước đây bị kẹt dưới 3 người, không bao giờ duyệt được).
        if (organization.Status is not ("ACTIVE" or "PENDING"))
        {
            return Result.Failure<OrganizationMemberResponse>("Chỉ đơn vị đang hoạt động hoặc đang chờ duyệt mới được mời thành viên.");
        }

        var role = request.Role.Trim().ToUpperInvariant();
        // Mời chỉ cho vai trò thành viên; chủ nhiệm đổi qua "Bàn giao chủ nhiệm" (một đơn vị một chủ nhiệm).
        if (!MemberRoles.Contains(role) || role == "CHAIR")
        {
            return Result<OrganizationMemberResponse>.FieldFailure(nameof(request.Role), "Vai trò thành viên không hợp lệ.");
        }

        // Mời theo email (dễ dùng) hoặc mã tài khoản. Thành viên đơn vị phải là tài khoản Ban tổ chức đang hoạt động.
        var email = (request.Email ?? string.Empty).Trim();
        if (email.Length == 0 && request.AccountId < 1)
        {
            return Result<OrganizationMemberResponse>.FieldFailure(nameof(request.Email), "Nhập email tài khoản Ban tổ chức cần mời.");
        }
        var account = await _unitOfWork.Repository<Account>().Query()
            .AsNoTracking()
            .FirstOrDefaultAsync(item => email.Length > 0 ? item.Email == email : item.AccountId == request.AccountId, cancellationToken);
        if (account is null)
        {
            return Result<OrganizationMemberResponse>.FieldFailure(nameof(request.Email), "Không tìm thấy tài khoản có email này.");
        }
        if (account.Role != "ORGANIZER" || account.Status != "ACTIVE")
        {
            return Result<OrganizationMemberResponse>.FieldFailure(nameof(request.Email),
                "Chỉ mời được tài khoản Ban tổ chức. Người này cần được Admin cấp tài khoản Ban tổ chức trước.");
        }

        var existing = await _unitOfWork.Repository<OrganizationMember>().Query()
            .AnyAsync(member => member.OrganizationId == organizationId
                && member.AccountId == account.AccountId
                && member.Status != "REMOVED", cancellationToken);
        if (existing)
        {
            return Result<OrganizationMemberResponse>.FieldFailure(nameof(request.Email), "Tài khoản đã là thành viên hoặc đang có lời mời của đơn vị.");
        }
        var otherOrg = await OtherOrganizationNameAsync(account.AccountId, organizationId, cancellationToken);
        if (otherOrg is not null)
        {
            return Result<OrganizationMemberResponse>.FieldFailure(nameof(request.Email), $"Tài khoản này đã thuộc đơn vị \"{otherOrg}\". {OneOrgRule}");
        }

        var member = new OrganizationMember
        {
            OrganizationId = organizationId,
            AccountId = account.AccountId,
            Role = role,
            Status = "INVITED",
            InvitedAt = DateTime.UtcNow
        };
        _unitOfWork.Repository<OrganizationMember>().Add(member);
        // Báo người được mời: bấm vào là tới đúng đơn vị để Chấp nhận (trước đây không có thông báo nên không ai biết có lời mời).
        _unitOfWork.Repository<Notification>().Add(new Notification
        {
            AccountId = account.AccountId,
            NotificationType = "SYSTEM",
            Title = "Lời mời vào đơn vị tổ chức",
            Body = $"Bạn được mời vào đơn vị \"{organization.Name}\" với vai trò {MemberRoleLabel(role)}. Mở đơn vị để chấp nhận lời mời.",
            LinkUrl = "/organization/details.html?id=" + organizationId,
            Channel = "IN_APP",
            IsRead = false,
            SentAt = DateTime.UtcNow
        });
        // Bấm mời 2 lần / 2 người cùng mời một tài khoản: UX_OrganizationMember_Current chặn lần sau → báo, không ném lỗi SQL.
        try { await _unitOfWork.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateException)
        {
            return Result<OrganizationMemberResponse>.FieldFailure("Email", "Tài khoản này vừa được mời hoặc đã ở trong đơn vị.");
        }

        return Result.Success(new OrganizationMemberResponse(
            member.OrganizationMemberId,
            account.AccountId,
            account.FullName,
            member.Role,
            MemberRoleLabel(member.Role),
            member.Status,
            MemberStatusLabel(member.Status),
            member.InvitedAt,
            member.JoinedAt),
            "Đã gửi lời mời tham gia đơn vị.");
    }

    public async Task<Result<OrganizationMemberResponse>> AcceptInvitationAsync(
        int organizationId,
        int memberId,
        int accountId,
        CancellationToken cancellationToken)
    {
        var member = await _unitOfWork.Repository<OrganizationMember>().Query()
            .FirstOrDefaultAsync(item => item.OrganizationId == organizationId
                && item.OrganizationMemberId == memberId
                && item.Status == "INVITED", cancellationToken);
        if (member is null)
        {
            return Result.Failure<OrganizationMemberResponse>("Không tìm thấy lời mời đang chờ xác nhận.", StatusCodes.Status404NotFound);
        }
        if (member.AccountId != accountId)
        {
            return Result.Failure<OrganizationMemberResponse>("Chỉ người được mời mới được tự xác nhận lời mời này.", StatusCodes.Status403Forbidden);
        }
        var otherOrg = await OtherOrganizationNameAsync(accountId, organizationId, cancellationToken);
        if (otherOrg is not null)
        {
            return Result.Failure<OrganizationMemberResponse>(
                $"Bạn đã thuộc đơn vị \"{otherOrg}\" nên không nhận lời mời này được. {OneOrgRule} Bạn có thể từ chối lời mời.", StatusCodes.Status409Conflict);
        }

        member.Status = "ACTIVE";
        member.JoinedAt = DateTime.UtcNow;
        _unitOfWork.Repository<OrganizationMember>().Update(member);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        var account = await _unitOfWork.Repository<Account>().Query()
            .AsNoTracking()
            .FirstAsync(item => item.AccountId == member.AccountId, cancellationToken);
        return Result.Success(new OrganizationMemberResponse(
            member.OrganizationMemberId,
            account.AccountId,
            account.FullName,
            member.Role,
            MemberRoleLabel(member.Role),
            member.Status,
            MemberStatusLabel(member.Status),
            member.InvitedAt,
            member.JoinedAt),
            "Đã chấp nhận lời mời tham gia đơn vị.");
    }

    // Góp ý 28/11: mỗi tài khoản Ban tổ chức chỉ thuộc MỘT đơn vị. Đơn vị đang có hiệu lực = chờ duyệt / hoạt động /
    // bị đình chỉ (đơn vị bị từ chối không tính). Lời mời chưa chấp nhận không tính — người được mời tự chọn.
    private const string OneOrgRule = "Mỗi tài khoản Ban tổ chức chỉ thuộc một đơn vị.";
    private async Task<string?> OtherOrganizationNameAsync(int accountId, int? exceptOrganizationId, CancellationToken ct) =>
        await _unitOfWork.Repository<OrganizationMember>().Query().AsNoTracking()
            .Where(m => m.AccountId == accountId && m.Status == "ACTIVE"
                && (exceptOrganizationId == null || m.OrganizationId != exceptOrganizationId)
                && (m.Organization.Status == "ACTIVE" || m.Organization.Status == "PENDING" || m.Organization.Status == "SUSPENDED"))
            .Select(m => m.Organization.Name)
            .FirstOrDefaultAsync(ct);

    // Kiểm ngay khi chủ nhiệm gõ email người cần mời (giao diện gọi trước khi bấm Mời / Gửi đơn) — cùng luật với lúc mời thật.
    public async Task<Result<InviteeCheckResponse>> CheckInviteeAsync(string? email, int? organizationId, int viewerAccountId, CancellationToken ct)
    {
        var e = (email ?? string.Empty).Trim();
        InviteeCheckResponse Bad(string m) => new(false, m);
        if (e.Length == 0) return Result.Success(Bad("Nhập email tài khoản Ban tổ chức."));
        var acc = await _unitOfWork.Repository<Account>().Query().AsNoTracking()
            .Where(a => a.Email == e).Select(a => new { a.AccountId, a.Role, a.Status, a.FullName }).FirstOrDefaultAsync(ct);
        if (acc is null) return Result.Success(Bad("Không tìm thấy tài khoản có email này."));
        if (acc.AccountId == viewerAccountId) return Result.Success(Bad("Đây là email của chính bạn."));
        if (acc.Role != "ORGANIZER" || acc.Status != "ACTIVE")
            return Result.Success(Bad("Đây không phải tài khoản Ban tổ chức đang hoạt động — người này cần được Admin cấp tài khoản Ban tổ chức trước."));
        if (organizationId is int oid && await _unitOfWork.Repository<OrganizationMember>().Query()
                .AnyAsync(m => m.OrganizationId == oid && m.AccountId == acc.AccountId && m.Status != "REMOVED", ct))
            return Result.Success(Bad("Tài khoản đã là thành viên hoặc đang có lời mời của đơn vị."));
        var other = await OtherOrganizationNameAsync(acc.AccountId, organizationId, ct);
        if (other is not null) return Result.Success(Bad($"Tài khoản này đã thuộc đơn vị \"{other}\". {OneOrgRule}"));
        return Result.Success(new InviteeCheckResponse(true, $"Mời được: {acc.FullName}."));
    }

    // Người được mời từ chối lời mời (trước đây chỉ có nút Chấp nhận). Báo chủ nhiệm đơn vị.
    public async Task<Result> DeclineInvitationAsync(int organizationId, int memberId, int accountId, CancellationToken ct)
    {
        var member = await _unitOfWork.Repository<OrganizationMember>().Query()
            .Include(m => m.Organization).Include(m => m.Account)
            .FirstOrDefaultAsync(m => m.OrganizationId == organizationId && m.OrganizationMemberId == memberId && m.Status == "INVITED", ct);
        if (member is null) return Result.Failure("Không tìm thấy lời mời đang chờ xác nhận.", StatusCodes.Status404NotFound);
        if (member.AccountId != accountId) return Result.Failure("Chỉ người được mời mới được từ chối lời mời này.", StatusCodes.Status403Forbidden);
        member.Status = "REMOVED";
        _unitOfWork.Repository<OrganizationMember>().Update(member);
        var chairIds = await _unitOfWork.Repository<OrganizationMember>().Query().AsNoTracking()
            .Where(m => m.OrganizationId == organizationId && m.Role == "CHAIR" && m.Status == "ACTIVE").Select(m => m.AccountId).ToListAsync(ct);
        foreach (var chairId in chairIds)
            _unitOfWork.Repository<Notification>().Add(new Notification
            {
                AccountId = chairId, NotificationType = "SYSTEM", Title = "Lời mời vào đơn vị bị từ chối",
                Body = $"{member.Account.FullName} đã từ chối lời mời vào đơn vị \"{member.Organization.Name}\". Bạn có thể mời người khác.",
                LinkUrl = "/organization/details.html?id=" + organizationId, Channel = "IN_APP", IsRead = false, SentAt = DateTime.UtcNow
            });
        await _unitOfWork.SaveChangesAsync(ct);
        return Result.Success("Đã từ chối lời mời.");
    }

    public async Task<Result<OrganizationMemberResponse>> UpdateMemberRoleAsync(
        int organizationId,
        int memberId,
        string role,
        CancellationToken cancellationToken)
    {
        var normalizedRole = role.Trim().ToUpperInvariant();
        if (normalizedRole is not ("TOURNAMENT_OPERATOR" or "MARKETING" or "REFEREE"))
        {
            return Result<OrganizationMemberResponse>.FieldFailure(nameof(role), "Vai trò mới chỉ được là Điều hành giải, Truyền thông hoặc Trọng tài.");
        }

        var member = await _unitOfWork.Repository<OrganizationMember>().Query()
            .FirstOrDefaultAsync(item => item.OrganizationId == organizationId
                && item.OrganizationMemberId == memberId
                && item.Status != "REMOVED", cancellationToken);
        if (member is null)
        {
            return Result.Failure<OrganizationMemberResponse>("Không tìm thấy thành viên của đơn vị.", StatusCodes.Status404NotFound);
        }

        if (member.Role == normalizedRole)
        {
            return Result.Failure<OrganizationMemberResponse>("Thành viên đã có vai trò này.");
        }

        // Góp ý nhóm 18/11 mục 30: Trọng tài đang được phân ở trận CHƯA kết thúc của giải thuộc đơn vị thì không đổi vai trò
        // (trận đó sẽ mất trọng tài hợp lệ giữa chừng). Gỡ khỏi các trận ở trang Trọng tài của giải trước; giải xong thì đổi được.
        if (member.Role == "REFEREE")
        {
            var busy = await _unitOfWork.Repository<Match>().Query().AsNoTracking()
                // Trận đã xong là VERIFIED / WALKOVER (bảng Match không có trạng thái COMPLETED — điều kiện cũ "!= COMPLETED"
                // làm mọi trận đã đánh vẫn bị coi là "đang bận" nên không đổi được vai trò, lỗi 22/11).
                .Where(m => m.RefereeAccountId == member.AccountId
                    && m.Tournament.OrganizationId == organizationId
                    && m.Status != "VERIFIED" && m.Status != "WALKOVER" && m.Status != "CANCELLED"
                    && m.Tournament.Status != "COMPLETED" && m.Tournament.Status != "CANCELLED")
                .GroupBy(m => m.Tournament.Name)
                .Select(g => new { Name = g.Key, Count = g.Count() })
                .ToListAsync(cancellationToken);
            if (busy.Count > 0)
            {
                var where = string.Join(", ", busy.Select(b => $"{b.Count} trận của \"{b.Name}\""));
                return Result.Failure<OrganizationMemberResponse>(
                    $"Thành viên đang làm trọng tài {where} chưa kết thúc. Gỡ trọng tài khỏi các trận đó (trang Trọng tài của giải) rồi mới đổi vai trò.",
                    StatusCodes.Status409Conflict);
            }
        }

        var oldRole = member.Role;
        member.Role = normalizedRole;
        _unitOfWork.Repository<OrganizationMember>().Update(member);
        // Góp ý 22/11 "hiển thị role chi tiết hơn khi đổi role": người được đổi nhận thông báo vai trò mới.
        var orgName = await _unitOfWork.Repository<Organization>().Query().Where(o => o.OrganizationId == organizationId)
            .Select(o => o.Name).FirstOrDefaultAsync(cancellationToken);
        await _unitOfWork.Repository<Notification>().AddAsync(new Notification
        {
            AccountId = member.AccountId, NotificationType = "SYSTEM", Title = "Vai trò trong đơn vị đã thay đổi",
            Body = $"Vai trò của bạn trong {orgName} đổi từ {MemberRoleLabel(oldRole)} thành {MemberRoleLabel(normalizedRole)}.",
            LinkUrl = "/organization/details.html?id=" + organizationId, Channel = "IN_APP", IsRead = false, SentAt = DateTime.UtcNow
        });
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        var account = await _unitOfWork.Repository<Account>().Query()
            .AsNoTracking()
            .FirstAsync(item => item.AccountId == member.AccountId, cancellationToken);
        return Result.Success(new OrganizationMemberResponse(
            member.OrganizationMemberId,
            account.AccountId,
            account.FullName,
            member.Role,
            MemberRoleLabel(member.Role),
            member.Status,
            MemberStatusLabel(member.Status),
            member.InvitedAt,
            member.JoinedAt),
            "Cập nhật vai trò thành viên thành công.");
    }

    public async Task<Result> TransferChairAsync(
        int organizationId,
        int newChairAccountId,
        CancellationToken cancellationToken)
    {
        var organizationExists = await _unitOfWork.Repository<Organization>().Query()
            .AnyAsync(item => item.OrganizationId == organizationId && item.Status == "ACTIVE", cancellationToken);
        if (!organizationExists)
        {
            return Result.Failure("Không tìm thấy đơn vị đang hoạt động.", StatusCodes.Status404NotFound);
        }

        var members = _unitOfWork.Repository<OrganizationMember>();
        var currentChair = await members.Query().FirstOrDefaultAsync(
            item => item.OrganizationId == organizationId && item.Role == "CHAIR" && item.Status == "ACTIVE",
            cancellationToken);
        var nextChair = await members.Query().FirstOrDefaultAsync(
            item => item.OrganizationId == organizationId
                && item.AccountId == newChairAccountId
                && item.Status == "ACTIVE",
            cancellationToken);
        if (currentChair is null || nextChair is null)
        {
            return Result.Failure("Chủ nhiệm hiện tại hoặc thành viên nhận bàn giao không hợp lệ.", StatusCodes.Status409Conflict);
        }

        if (currentChair.OrganizationMemberId == nextChair.OrganizationMemberId)
        {
            return Result.Failure("Tài khoản này hiện đã là chủ nhiệm.", StatusCodes.Status409Conflict);
        }

        // UX_OrganizationMember_Chair: mỗi đơn vị đúng MỘT chủ nhiệm đang hoạt động, DB kiểm sau TỪNG câu UPDATE. Lưu chung một lần
        // thì EF sắp câu theo mã thành viên: người nhận có mã nhỏ hơn (vd bàn giao lại cho người lập đơn vị) được nâng TRƯỚC →
        // hai chủ nhiệm → lỗi SQL (23/12). Nay hạ người cũ, lưu, rồi mới nâng người mới — cùng một giao dịch.
        try
        {
            await using var tx = await _unitOfWork.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, cancellationToken);
            currentChair.Role = "TOURNAMENT_OPERATOR";
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            nextChair.Role = "CHAIR";
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Hai người cùng bàn giao một lúc: người sau thấy đơn vị đã có chủ nhiệm mới.
            return Result.Failure("Quyền chủ nhiệm vừa được bàn giao ở nơi khác. Tải lại trang để xem.", StatusCodes.Status409Conflict);
        }

        return Result.Success("Đã bàn giao quyền chủ nhiệm đơn vị.");
    }

    public async Task<Result<OrganizationReputationResponse>> GetReputationAsync(
        int organizationId,
        CancellationToken cancellationToken)
    {
        var organizationExists = await _unitOfWork.Repository<Organization>().Query()
            .AnyAsync(item => item.OrganizationId == organizationId && item.Status == "ACTIVE", cancellationToken);
        if (!organizationExists)
        {
            return Result.Failure<OrganizationReputationResponse>("Không tìm thấy đơn vị đang hoạt động.", StatusCodes.Status404NotFound);
        }

        var stats = await LoadOrganizationStatsAsync([organizationId], cancellationToken);
        return Result.Success(stats.ReputationOf(organizationId));
    }

    // Số liệu giải + uy tín cho nhiều đơn vị cùng lúc: luôn 4 câu SQL dù có bao nhiêu đơn vị
    // (trước đây mỗi đơn vị 7 câu → danh sách đơn vị bị N+1, rất chậm khi database ở xa).
    private sealed record TournamentRow(int OrganizationId, int TournamentId, string Name, string Status, DateTime StartAt, string? GameTitle, DateTime CreatedAt);
    private sealed record DisputeRow(int OrganizationId, int MatchId, DateTime OpenedAt, DateTime? ResolvedAt);

    private sealed class OrganizationStats(
        IReadOnlyList<TournamentRow> tournaments,
        IReadOnlyDictionary<int, int> matchCounts,
        IReadOnlyList<DisputeRow> disputes,
        IReadOnlyDictionary<int, int> refundCounts)
    {
        public IReadOnlyList<OrganizationTournamentResponse> TournamentsOf(int organizationId)
            => tournaments
                .Where(item => item.OrganizationId == organizationId && item.Status != "DRAFT")
                .OrderByDescending(item => item.StartAt)
                .Select(item => new OrganizationTournamentResponse(
                    item.TournamentId,
                    item.Name,
                    item.Status,
                    TournamentStatusLabel(item.Status),
                    item.StartAt,
                    item.GameTitle,
                    item.CreatedAt))
                .ToList();

        public OrganizationReputationResponse ReputationOf(int organizationId)
        {
            var own = tournaments.Where(item => item.OrganizationId == organizationId).ToList();
            var totalTournaments = own.Count;
            var completedTournaments = own.Count(item => item.Status == "COMPLETED");
            var totalMatches = matchCounts.GetValueOrDefault(organizationId);
            var ownDisputes = disputes.Where(item => item.OrganizationId == organizationId).ToList();
            var disputedMatches = ownDisputes.Select(item => item.MatchId).Distinct().Count();
            var resolvedDisputes = ownDisputes.Where(item => item.ResolvedAt != null).ToList();
            var refundCount = refundCounts.GetValueOrDefault(organizationId);

            var completionRate = totalTournaments == 0
                ? 0
                : decimal.Round(completedTournaments * 100m / totalTournaments, 2);
            var disputeRate = totalMatches == 0
                ? 0
                : decimal.Round(disputedMatches * 100m / totalMatches, 2);
            double? averageResolutionHours = resolvedDisputes.Count == 0
                ? null
                : resolvedDisputes.Average(item => (item.ResolvedAt!.Value - item.OpenedAt).TotalHours);

            return new OrganizationReputationResponse(
                organizationId,
                completedTournaments,
                totalTournaments,
                completionRate,
                disputedMatches,
                totalMatches,
                disputeRate,
                averageResolutionHours,
                refundCount);
        }
    }

    private async Task<OrganizationStats> LoadOrganizationStatsAsync(
        int[] organizationIds,
        CancellationToken cancellationToken)
    {
        if (organizationIds.Length == 0)
        {
            return new OrganizationStats([], new Dictionary<int, int>(), [], new Dictionary<int, int>());
        }

        var tournaments = await _unitOfWork.Repository<Tournament>().Query()
            .AsNoTracking()
            .Where(item => item.OrganizationId != null && organizationIds.Contains(item.OrganizationId.Value))
            .Select(item => new TournamentRow(item.OrganizationId!.Value, item.TournamentId, item.Name, item.Status, item.StartAt, item.Game.Title, item.CreatedAt))
            .ToListAsync(cancellationToken);
        var matchCounts = await _unitOfWork.Repository<Match>().Query()
            .Where(item => item.Tournament.OrganizationId != null && organizationIds.Contains(item.Tournament.OrganizationId.Value))
            .GroupBy(item => item.Tournament.OrganizationId!.Value)
            .Select(group => new { OrganizationId = group.Key, Count = group.Count() })
            .ToDictionaryAsync(item => item.OrganizationId, item => item.Count, cancellationToken);
        var disputes = await _unitOfWork.Repository<Dispute>().Query()
            .Where(item => item.Match.Tournament.OrganizationId != null && organizationIds.Contains(item.Match.Tournament.OrganizationId.Value))
            .Select(item => new DisputeRow(item.Match.Tournament.OrganizationId!.Value, item.MatchId, item.OpenedAt, item.ResolvedAt))
            .ToListAsync(cancellationToken);
        var refundCounts = await _unitOfWork.Repository<PaymentRecord>().Query()
            .Where(item => item.RecordKind == "REFUND"
                && item.Registration.Tournament.OrganizationId != null
                && organizationIds.Contains(item.Registration.Tournament.OrganizationId.Value))
            .GroupBy(item => item.Registration.Tournament.OrganizationId!.Value)
            .Select(group => new { OrganizationId = group.Key, Count = group.Count() })
            .ToDictionaryAsync(item => item.OrganizationId, item => item.Count, cancellationToken);

        return new OrganizationStats(tournaments, matchCounts, disputes, refundCounts);
    }

    public async Task<Result> SuspendAsync(
        int organizationId,
        string reason,
        CancellationToken cancellationToken,
        int? actorAccountId = null)
    {
        var organization = await FindOrganizationAsync(organizationId, cancellationToken);
        if (organization is null)
        {
            return Result.Failure("Không tìm thấy đơn vị tổ chức.", StatusCodes.Status404NotFound);
        }

        if (organization.Status != "ACTIVE")
        {
            return Result.Failure("Chỉ đơn vị đang hoạt động mới có thể bị đình chỉ.", StatusCodes.Status409Conflict);
        }

        var normalizedReason = reason.Trim();
        if (normalizedReason.Length == 0)
        {
            return Result.FieldFailure(nameof(reason), "Lý do đình chỉ không được để trống.");
        }

        organization.Status = "SUSPENDED";
        organization.SuspensionReason = normalizedReason;
        organization.SuspendedAt = DateTime.UtcNow;
        _unitOfWork.Repository<Organization>().Update(organization);
        // BR-ADM-01 / UC-43: đình chỉ đơn vị có trong nhật ký.
        await _unitOfWork.Repository<AuditLog>().AddAsync(new AuditLog
        {
            ActorAccountId = actorAccountId, ActionType = "SUSPEND_ORGANIZATION", ObjectType = "ORGANIZATION", ObjectId = organizationId,
            BeforeValue = "Status=ACTIVE", AfterValue = "Status=SUSPENDED", Reason = normalizedReason.Length > 1000 ? normalizedReason[..1000] : normalizedReason,
            CreatedAt = DateTime.UtcNow
        });
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return Result.Success("Đã đình chỉ đơn vị tổ chức.");
    }

    // Góp ý nhóm 18/11 mục 26: ở bước 2 (giấy tờ) quay lại sửa thông tin bước 1. Chỉ chủ nhiệm, chỉ khi hồ sơ còn CHỜ DUYỆT
    // (đã duyệt thì thông tin công khai đổi qua quy trình khác). Danh sách người cùng lập không sửa ở đây — mời thêm ở trang đơn vị.
    public async Task<Result> UpdatePendingAsync(int organizationId, CreateOrganizationRequest request, int accountId, CancellationToken cancellationToken)
    {
        var organization = await FindOrganizationAsync(organizationId, cancellationToken);
        if (organization is null) return Result.Failure("Không tìm thấy đơn vị tổ chức.", StatusCodes.Status404NotFound);
        if (!await IsActiveChairAsync(organizationId, accountId))
            return Result.Failure("Chỉ chủ nhiệm đơn vị được sửa hồ sơ.", StatusCodes.Status403Forbidden);
        if (organization.Status != "PENDING")
            return Result.Failure("Hồ sơ đã được xét duyệt nên không sửa ở bước đăng ký nữa.", StatusCodes.Status409Conflict);
        var name = TournamentNameRule.Normalize(request.Name);
        if (name.Length == 0) return Result.FieldFailure(nameof(request.Name), "Nhập tên hiển thị của đơn vị.");
        if (await OrganizationNameTakenAsync(name, organizationId, cancellationToken))
            return Result.FieldFailure(nameof(request.Name), OrganizationNameTaken);
        var phone = PhoneNumber.Normalize(request.ContactPhone);
        if (!PhoneNumber.IsValid(phone)) return Result.FieldFailure(nameof(request.ContactPhone), PhoneNumber.Message);
        var (logoUrl, logoError) = await ResolveLogoAsync(request.LogoUrl, organization.LogoUrl, cancellationToken);
        if (logoError is not null) return Result.FieldFailure(nameof(request.LogoUrl), logoError);

        organization.Name = name;
        organization.ParentOrganization = NormalizeOptional(request.ParentOrganization);
        organization.ContactEmail = NormalizeOptional(request.ContactEmail);
        organization.ContactPhone = phone;
        organization.WebsiteUrl = NormalizeOptional(request.WebsiteUrl);
        organization.LogoUrl = logoUrl;
        organization.Description = NormalizeOptional(request.Description);
        _unitOfWork.Repository<Organization>().Update(organization);
        try { await _unitOfWork.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateException) { return Result.FieldFailure(nameof(request.Name), OrganizationNameTaken); }
        return Result.Success("Đã cập nhật thông tin đơn vị.");
    }

    private const string OrganizationNameTaken = "Đã có đơn vị tổ chức mang tên này. Hãy đặt tên khác.";

    // Tên đơn vị đã có ở đơn vị khác chưa (mọi trạng thái — khóa duy nhất của DB tính cả đơn vị bị từ chối / đình chỉ).
    private Task<bool> OrganizationNameTakenAsync(string name, int exceptOrganizationId, CancellationToken ct)
        => _unitOfWork.Repository<Organization>().Query()
            .AnyAsync(o => o.OrganizationId != exceptOrganizationId && o.Name == name, ct);

    private async Task<Organization?> FindOrganizationAsync(int organizationId, CancellationToken cancellationToken)
        => await _unitOfWork.Repository<Organization>().Query()
            .FirstOrDefaultAsync(item => item.OrganizationId == organizationId, cancellationToken);

    private static System.Linq.Expressions.Expression<Func<OrganizationMember, OrganizationMemberResponse>> ToMemberProjection()
        => member => new OrganizationMemberResponse(
            member.OrganizationMemberId,
            member.AccountId,
            member.Account.FullName,
            member.Role,
            MemberRoleLabel(member.Role),
            member.Status,
            MemberStatusLabel(member.Status),
            member.InvitedAt,
            member.JoinedAt);

    private static string OrganizationTypeLabel(string type) => type switch
    {
        "UNIVERSITY_CLUB" => "Câu lạc bộ cấp trường",
        "EVENT_COMPANY" => "Công ty tổ chức sự kiện",
        "INDIVIDUAL" => "Cá nhân",
        _ => "Không xác định"
    };

    private static string OrganizationStatusLabel(string status) => status switch
    {
        "PENDING" => "Chờ xét duyệt",
        "ACTIVE" => "Đang hoạt động",
        "REJECTED" => "Bị từ chối",
        "SUSPENDED" => "Bị đình chỉ",
        _ => "Không xác định"
    };

    private static string MemberRoleLabel(string role) => role switch
    {
        "CHAIR" => "Chủ nhiệm đơn vị",
        "TOURNAMENT_OPERATOR" => "Điều hành giải",
        "MARKETING" => "Truyền thông",
        "REFEREE" => "Trọng tài",
        _ => "Không xác định"
    };

    private static string MemberStatusLabel(string status) => status switch
    {
        "INVITED" => "Đã gửi lời mời",
        "ACTIVE" => "Đang hoạt động",
        "REMOVED" => "Đã rời đơn vị",
        _ => "Không xác định"
    };

    private static string TournamentStatusLabel(string status) => status switch
    {
        "DRAFT" => "Bản nháp",
        "PUBLISHED" => "Đã công bố",
        "ONGOING" => "Đang diễn ra",
        "COMPLETED" => "Đã kết thúc",
        "CANCELLED" => "Đã hủy",
        _ => "Không xác định"
    };

    private const string OrganizationOwnerType = "ORGANIZATION";
    private const int MaxDocumentsPerOrganization = 10;

    // Loại giấy tờ + tên gốc đọc lại từ tên tệp đã lưu (OrganizationDocumentName); tệp cũ không theo
    // quy ước thì hiện "Giấy tờ đơn vị" và tên tệp lưu trữ.
    private static OrganizationDocumentResponse ToDocumentResponse(Attachment document, string organizationType)
    {
        var (typeIndex, originalName) = OrganizationDocumentName.Parse(document.FileUrl);
        var types = RequiredDocumentTypes.TryGetValue(organizationType, out var list) ? list : [];
        return new(
            document.AttachmentId,
            document.OwnerId,
            typeIndex is int i && i >= 0 && i < types.Length ? types[i] : "Giấy tờ đơn vị",
            originalName ?? Path.GetFileName(document.FileUrl),
            document.UploadedAt);
    }

    private static string? NormalizeOptional(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    public async Task<bool> IsAdminAsync(int accountId)
        => await _unitOfWork.Repository<Account>().Query()
            .AnyAsync(a => a.AccountId == accountId && a.Role == "ADMIN");

    public async Task<bool> IsActiveChairAsync(int organizationId, int accountId)
        => await _unitOfWork.Repository<OrganizationMember>().Query()
            .AnyAsync(m => m.OrganizationId == organizationId && m.AccountId == accountId
                && m.Role == "CHAIR" && m.Status == "ACTIVE");
}
