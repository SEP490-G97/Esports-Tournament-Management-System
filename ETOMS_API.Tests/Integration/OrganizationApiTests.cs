using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using ETOMS_API.Tests.Integration.Infrastructure;

namespace ETOMS_API.Tests.Integration;

[Collection(ApiCollection.Name)]
public class OrganizationApiTests(ApiFixture api)
{
    private const string IndividualDocument = "Hồ sơ năng lực hoặc minh chứng hoạt động tổ chức giải";

    private static Task<int> MemberId(int orgId, int accountId) => TestDb.ScalarAsync<int>(
        "SELECT OrganizationMemberID FROM OrganizationMember WHERE OrganizationID=@o AND AccountID=@a", ("@o", orgId), ("@a", accountId));

    private static MultipartFormDataContent Document(string type)
    {
        var form = Json.Form(("documentType", type));
        var file = new ByteArrayContent(Scenario.Png(200, 200));
        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(file, "file", "ho-so-nang-luc.png");
        return form;
    }

    [LocalDbFact]
    public async Task Organization_FullLifecycle_CreateDocumentsMembersApproveRolesChairSuspend()
    {
        var (chair, chairId, _) = await Scenario.NewOrganizerAsync(api);
        var (b, bId, bEmail) = await Scenario.NewOrganizerAsync(api);
        var (c, cId, cEmail) = await Scenario.NewOrganizerAsync(api);
        var (d, dId, dEmail) = await Scenario.NewOrganizerAsync(api);
        var admin = await api.As("admin@etoms.local");
        var name = "Đơn vị Kiểm Thử " + Guid.NewGuid().ToString("N")[..6];

        Assert.Equal(HttpStatusCode.BadRequest, (await chair.PostAsJsonAsync("/api/organizations", new { name, organizationType = "CLB_KHONG_CO" })).StatusCode);
        Assert.False((await (await api.As("dung.captain@demo.etoms")).PostAsJsonAsync("/api/organizations", new { name, organizationType = "INDIVIDUAL" })).IsSuccessStatusCode);

        await (await chair.PostAsJsonAsync("/api/organizations", new
        {
            name, organizationType = "INDIVIDUAL", memberEmails = new[] { bEmail, cEmail },
            contactEmail = "lienhe@test.etoms.vn", contactPhone = "0912345678", description = "Đơn vị tạo bởi kiểm thử tích hợp."
        })).OkJsonAsync();
        var orgId = await TestDb.ScalarAsync<int>("SELECT OrganizationID FROM Organization WHERE Name=@n", ("@n", name));
        Assert.Equal("PENDING", await TestDb.ScalarAsync<string>("SELECT Status FROM Organization WHERE OrganizationID=@o", ("@o", orgId)));

        // 23/12: tên đơn vị trùng (khác hoa/thường, thừa khoảng trắng) → 400 kèm lỗi dưới ô Tên. Trước đây không kiểm nên
        // khóa duy nhất UQ_Organization_Name của DB ném lỗi SQL → 500.
        var (other, _, _) = await Scenario.NewOrganizerAsync(api);
        var (_, _, o2Email) = await Scenario.NewOrganizerAsync(api);
        var (_, _, o3Email) = await Scenario.NewOrganizerAsync(api);
        var dup = await other.PostAsJsonAsync("/api/organizations", new
        {
            name = "  " + name.ToUpperInvariant().Replace(" ", "   ") + " ", organizationType = "INDIVIDUAL", memberEmails = new[] { o2Email, o3Email },
            contactEmail = "lienhe2@test.etoms.vn", contactPhone = "0912345679", description = "Đơn vị trùng tên tạo bởi kiểm thử tích hợp."
        });
        Assert.Equal(HttpStatusCode.BadRequest, dup.StatusCode);
        Assert.Contains("Đã có đơn vị tổ chức mang tên này", System.Text.RegularExpressions.Regex.Unescape(await dup.Content.ReadAsStringAsync()));
        Assert.Contains(name, System.Text.RegularExpressions.Regex.Unescape((await (await chair.GetAsync("/api/organizations/mine")).OkJsonAsync()).GetRawText()));

        await (await chair.PutAsJsonAsync($"/api/organizations/{orgId}", new
        {
            name, organizationType = "INDIVIDUAL", contactEmail = "lienhe@test.etoms.vn", contactPhone = "0912345678", description = "Mô tả đã cập nhật."
        })).OkJsonAsync();
        Assert.Equal("Mô tả đã cập nhật.", await TestDb.ScalarAsync<string>("SELECT Description FROM Organization WHERE OrganizationID=@o", ("@o", orgId)));

        Assert.Equal(HttpStatusCode.BadRequest, (await chair.PostAsync($"/api/organizations/{orgId}/documents", Document("Loại không có"))).StatusCode);
        await (await chair.PostAsync($"/api/organizations/{orgId}/documents", Document(IndividualDocument))).OkJsonAsync();

        // 23/12: trang Tạo hồ sơ làm tiếp bước 2 sau F5 — chủ nhiệm đọc lại được giấy tờ đã tải; người khác thì không.
        var dossier = (await (await chair.GetAsync($"/api/organizations/{orgId}/documents")).OkJsonAsync()).GetRawText();
        Assert.Contains("requiredDocumentTypes", dossier);
        Assert.Contains("ho-so-nang-luc.png", dossier);
        Assert.Equal(HttpStatusCode.Forbidden, (await b.GetAsync($"/api/organizations/{orgId}/documents")).StatusCode);

        // 23/12: mỗi BTC một đơn vị — áp cho cả người lập (trước đây chủ nhiệm đơn vị đang chờ duyệt vẫn lập được đơn vị thứ hai).
        var (_, _, f1) = await Scenario.NewOrganizerAsync(api);
        var (_, _, f2) = await Scenario.NewOrganizerAsync(api);
        var second = await chair.PostAsJsonAsync("/api/organizations", new
        {
            name = name + " thứ hai", organizationType = "INDIVIDUAL", memberEmails = new[] { f1, f2 },
            contactEmail = "lienhe3@test.etoms.vn", contactPhone = "0912345670", description = "Đơn vị thứ hai của cùng người lập."
        });
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Contains("Bạn đã thuộc đơn vị", System.Text.RegularExpressions.Regex.Unescape(await second.Content.ReadAsStringAsync()));

        var early = await admin.PostAsJsonAsync($"/api/organizations/{orgId}/review", new { decision = "APPROVE" });
        Assert.Equal(HttpStatusCode.BadRequest, early.StatusCode);
        Assert.Contains("1/3", await early.Content.ReadAsStringAsync());

        await (await b.PostAsync($"/api/organizations/{orgId}/members/{await MemberId(orgId, bId)}/accept", null)).OkJsonAsync();
        await (await c.PostAsync($"/api/organizations/{orgId}/members/{await MemberId(orgId, cId)}/accept", null)).OkJsonAsync();

        Assert.Equal(HttpStatusCode.Forbidden, (await chair.PostAsJsonAsync($"/api/organizations/{orgId}/review", new { decision = "APPROVE" })).StatusCode);
        Assert.Contains(orgId.ToString(), (await (await admin.GetAsync("/api/organizations/review-queue")).OkJsonAsync()).GetRawText());
        await (await admin.PostAsJsonAsync($"/api/organizations/{orgId}/review", new { decision = "APPROVE" })).OkJsonAsync();
        Assert.Equal("ACTIVE", await TestDb.ScalarAsync<string>("SELECT Status FROM Organization WHERE OrganizationID=@o", ("@o", orgId)));

        await (await api.Anonymous().GetAsync($"/api/organizations/{orgId}")).OkJsonAsync();
        await (await api.Anonymous().GetAsync($"/api/organizations/{orgId}/reputation")).OkJsonAsync();
        await (await chair.GetAsync($"/api/organizations/{orgId}/members")).OkJsonAsync();

        Assert.Equal(HttpStatusCode.BadRequest, (await chair.PostAsJsonAsync($"/api/organizations/{orgId}/members", new { email = dEmail, role = "CHAIR" })).StatusCode);
        Assert.False((await b.PostAsJsonAsync($"/api/organizations/{orgId}/members", new { email = dEmail, role = "REFEREE" })).IsSuccessStatusCode);
        await (await chair.PostAsJsonAsync($"/api/organizations/{orgId}/members", new { email = dEmail, role = "REFEREE" })).OkJsonAsync();
        var dMember = await MemberId(orgId, dId);
        await (await d.PostAsync($"/api/organizations/{orgId}/members/{dMember}/accept", null)).OkJsonAsync();
        await (await chair.PatchAsJsonAsync($"/api/organizations/{orgId}/members/{dMember}", new { role = "MARKETING" })).OkJsonAsync();
        Assert.Equal("MARKETING", await TestDb.ScalarAsync<string>("SELECT Role FROM OrganizationMember WHERE OrganizationMemberID=@m", ("@m", dMember)));

        await (await chair.PostAsJsonAsync($"/api/organizations/{orgId}/chair-transfer", new { newChairAccountId = bId })).OkJsonAsync();
        Assert.Equal("CHAIR", await TestDb.ScalarAsync<string>("SELECT Role FROM OrganizationMember WHERE OrganizationID=@o AND AccountID=@a", ("@o", orgId), ("@a", bId)));
        Assert.NotEqual("CHAIR", await TestDb.ScalarAsync<string>("SELECT Role FROM OrganizationMember WHERE OrganizationID=@o AND AccountID=@a", ("@o", orgId), ("@a", chairId)));

        // 23/12: bàn giao NGƯỢC lại cho người lập (mã thành viên nhỏ hơn) — trước đây EF nâng người nhận trước khi hạ người cũ,
        // vấp UX_OrganizationMember_Chair (2 chủ nhiệm) → lỗi 500. Rồi bàn giao lại cho B để phần sau giữ nguyên.
        await (await b.PostAsJsonAsync($"/api/organizations/{orgId}/chair-transfer", new { newChairAccountId = chairId })).OkJsonAsync();
        Assert.Equal("CHAIR", await TestDb.ScalarAsync<string>("SELECT Role FROM OrganizationMember WHERE OrganizationID=@o AND AccountID=@a", ("@o", orgId), ("@a", chairId)));
        Assert.Equal(1L, await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM OrganizationMember WHERE OrganizationID=@o AND Role='CHAIR' AND Status='ACTIVE'", ("@o", orgId)));
        await (await chair.PostAsJsonAsync($"/api/organizations/{orgId}/chair-transfer", new { newChairAccountId = bId })).OkJsonAsync();

        Assert.Equal(HttpStatusCode.Forbidden, (await b.PostAsJsonAsync($"/api/organizations/{orgId}/suspension", new { reason = "Tự đình chỉ" })).StatusCode);
        await (await admin.PostAsJsonAsync($"/api/organizations/{orgId}/suspension", new { reason = "Vi phạm quy chế tổ chức giải (kiểm thử)." })).OkJsonAsync();
        Assert.Equal("SUSPENDED", await TestDb.ScalarAsync<string>("SELECT Status FROM Organization WHERE OrganizationID=@o", ("@o", orgId)));
        // Round 3: the suspension is in the audit log with the acting admin (BR-ADM-01, UC-43).
        Assert.Equal(1L, await TestDb.ScalarAsync<long>(@"SELECT COUNT(*) FROM AuditLog WHERE ActionType='SUSPEND_ORGANIZATION' AND ObjectID=@o
            AND ActorAccountID IS NOT NULL", ("@o", orgId)));

        var blocked = await b.PostAsJsonAsync("/api/TournamentSetup/step1", new
        {
            name = "Giải của đơn vị bị đình chỉ", description = "x", organizerName = name, organizationId = orgId,
            location = "Trực tuyến", contactInfo = "x", gameId = 7, format = "SINGLE_ELIMINATION", hasThirdPlaceMatch = false
        });
        Assert.False(blocked.IsSuccessStatusCode);
    }

    [LocalDbFact]
    public async Task Organization_RejectRequiresReason()
    {
        var (chair, _, _) = await Scenario.NewOrganizerAsync(api);
        var (_, _, e1) = await Scenario.NewOrganizerAsync(api);
        var (_, _, e2) = await Scenario.NewOrganizerAsync(api);
        var name = "Đơn vị Bị Từ Chối " + Guid.NewGuid().ToString("N")[..6];
        var alone = await chair.PostAsJsonAsync("/api/organizations", new { name, organizationType = "INDIVIDUAL" });
        Assert.Equal(HttpStatusCode.BadRequest, alone.StatusCode);
        Assert.Contains("ít nhất 3", await alone.Content.ReadAsStringAsync());
        await (await chair.PostAsJsonAsync("/api/organizations", new { name, organizationType = "INDIVIDUAL", memberEmails = new[] { e1, e2 } })).OkJsonAsync();
        var orgId = await TestDb.ScalarAsync<int>("SELECT OrganizationID FROM Organization WHERE Name=@n", ("@n", name));
        var admin = await api.As("admin@etoms.local");
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync($"/api/organizations/{orgId}/review", new { decision = "REJECT" })).StatusCode);
        await (await admin.PostAsJsonAsync($"/api/organizations/{orgId}/review", new { decision = "REJECT", reason = "Thiếu hồ sơ năng lực." })).OkJsonAsync();
        Assert.Equal("REJECTED", await TestDb.ScalarAsync<string>("SELECT Status FROM Organization WHERE OrganizationID=@o", ("@o", orgId)));
    }

    // Góp ý 28/11: mỗi tài khoản Ban tổ chức chỉ thuộc một đơn vị — không mời / không lập cùng / không chấp nhận được khi đã
    // thuộc đơn vị khác; kiểm ngay khi gõ email; người được mời từ chối được lời mời.
    [LocalDbFact]
    public async Task Organization_OneOrganizationPerOrganizer_AndDeclineInvitation()
    {
        var (chair1, _, _) = await Scenario.NewOrganizerAsync(api);
        var (b, bId, bEmail) = await Scenario.NewOrganizerAsync(api);
        var (c, cId, cEmail) = await Scenario.NewOrganizerAsync(api);
        var name1 = "Đơn vị Một " + Guid.NewGuid().ToString("N")[..6];
        await (await chair1.PostAsJsonAsync("/api/organizations", new { name = name1, organizationType = "INDIVIDUAL", memberEmails = new[] { bEmail, cEmail } })).OkJsonAsync();
        var org1 = await TestDb.ScalarAsync<int>("SELECT OrganizationID FROM Organization WHERE Name=@n", ("@n", name1));
        await (await b.PostAsync($"/api/organizations/{org1}/members/{await MemberId(org1, bId)}/accept", null)).OkJsonAsync();   // b đã thuộc đơn vị 1

        var (chair2, _, _) = await Scenario.NewOrganizerAsync(api);
        var (d, dId, dEmail) = await Scenario.NewOrganizerAsync(api);
        var (_, _, eEmail) = await Scenario.NewOrganizerAsync(api);
        var createWithB = await chair2.PostAsJsonAsync("/api/organizations", new { name = "Đơn vị Lỗi " + Guid.NewGuid().ToString("N")[..6], organizationType = "INDIVIDUAL", memberEmails = new[] { bEmail, dEmail } });
        Assert.Equal(HttpStatusCode.BadRequest, createWithB.StatusCode);
        Assert.Contains("đã thuộc đơn vị", System.Text.RegularExpressions.Regex.Unescape(await createWithB.Content.ReadAsStringAsync()));

        var name2 = "Đơn vị Hai " + Guid.NewGuid().ToString("N")[..6];
        await (await chair2.PostAsJsonAsync("/api/organizations", new { name = name2, organizationType = "INDIVIDUAL", memberEmails = new[] { dEmail, eEmail } })).OkJsonAsync();
        var org2 = await TestDb.ScalarAsync<int>("SELECT OrganizationID FROM Organization WHERE Name=@n", ("@n", name2));

        // Kiểm khi gõ + mời thật: b đã thuộc đơn vị 1.
        var check = System.Text.RegularExpressions.Regex.Unescape((await (await chair2.PostAsJsonAsync("/api/organizations/invitee-check", new { email = bEmail, organizationId = org2 })).OkJsonAsync()).GetRawText());
        Assert.Contains("\"ok\":false", check);
        Assert.Contains("đã thuộc đơn vị", check);
        Assert.Equal(HttpStatusCode.BadRequest, (await chair2.PostAsJsonAsync($"/api/organizations/{org2}/members", new { email = bEmail, role = "REFEREE" })).StatusCode);

        // c mới được mời (chưa thuộc đơn vị nào) nên mời tiếp được; c nhận đơn vị 1 rồi thì không nhận đơn vị 2 được nữa.
        Assert.Contains("\"ok\":true", (await (await chair2.PostAsJsonAsync("/api/organizations/invitee-check", new { email = cEmail, organizationId = org2 })).OkJsonAsync()).GetRawText());
        await (await chair2.PostAsJsonAsync($"/api/organizations/{org2}/members", new { email = cEmail, role = "REFEREE" })).OkJsonAsync();
        await (await c.PostAsync($"/api/organizations/{org1}/members/{await MemberId(org1, cId)}/accept", null)).OkJsonAsync();
        Assert.Equal(HttpStatusCode.Conflict, (await c.PostAsync($"/api/organizations/{org2}/members/{await MemberId(org2, cId)}/accept", null)).StatusCode);

        // Từ chối lời mời: chỉ chính người được mời; xong thì trạng thái REMOVED.
        Assert.False((await chair2.PostAsync($"/api/organizations/{org2}/members/{await MemberId(org2, dId)}/decline", null)).IsSuccessStatusCode);
        await (await d.PostAsync($"/api/organizations/{org2}/members/{await MemberId(org2, dId)}/decline", null)).OkJsonAsync();
        Assert.Equal("REMOVED", await TestDb.ScalarAsync<string>("SELECT Status FROM OrganizationMember WHERE OrganizationID=@o AND AccountID=@a", ("@o", org2), ("@a", dId)));
    }
}
