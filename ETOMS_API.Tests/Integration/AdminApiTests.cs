using System.Net;
using System.Net.Http.Json;
using ETOMS_API.Tests.Integration.Infrastructure;

namespace ETOMS_API.Tests.Integration;

[Collection(ApiCollection.Name)]
public class AdminApiTests(ApiFixture api)
{
    private const string Admin = "admin@etoms.local";
    private static string U(int n = 6) => Guid.NewGuid().ToString("N")[..n].ToUpperInvariant();
    private static string Iso(DateTime d) => d.ToString("yyyy-MM-ddTHH:mm:ssZ");

    private static MultipartFormDataContent Banner(string title, string type = "EVENT")
    {
        var form = Json.Form(("Title", title), ("Description", "Sự kiện kiểm thử banner"), ("LinkUrl", "/tournament/index.html"), ("BannerType", type),
            ("StartAt", Iso(DateTime.UtcNow.AddHours(-1))), ("EndAt", Iso(DateTime.UtcNow.AddDays(1))), ("DisplayOrder", "1"), ("IsActive", "true"));
        var file = new ByteArrayContent(Scenario.EvidencePng);
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png");
        form.Add(file, "ImageFile", "banner.png");
        return form;
    }

    [LocalDbFact]
    public async Task Banner_CreateUpdateToggleDelete_AndPublicVisibility()
    {
        var admin = await api.As(Admin);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsync("/api/admin/banners", Banner("Sai loại", "POPUP"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await (await api.As("dung.captain@demo.etoms")).PostAsync("/api/admin/banners", Banner("Tuyển thủ"))).StatusCode);

        var title = "Banner kiểm thử " + U();
        var id = (await (await admin.PostAsync("/api/admin/banners", Banner(title))).OkJsonAsync()).GetProperty("systemBannerId").GetInt32();
        var pub = await (await api.Anonymous().GetAsync($"/api/home/banners/{id}")).OkJsonAsync();
        Assert.Equal(title, pub.Str("title"));

        await (await admin.PutAsync($"/api/admin/banners/{id}", Banner(title + " (đã sửa)"))).OkJsonAsync();
        Assert.Equal(title + " (đã sửa)", await TestDb.ScalarAsync<string>("SELECT Title FROM SystemBanner WHERE SystemBannerID=@i", ("@i", id)));

        await (await admin.PostAsync($"/api/admin/banners/{id}/toggle", null)).OkJsonAsync();
        Assert.False(await TestDb.ScalarAsync<bool>("SELECT IsActive FROM SystemBanner WHERE SystemBannerID=@i", ("@i", id)));
        Assert.Equal(HttpStatusCode.NotFound, (await api.Anonymous().GetAsync($"/api/home/banners/{id}")).StatusCode);

        await (await admin.DeleteAsync($"/api/admin/banners/{id}")).OkJsonAsync();
        Assert.Equal(0L, await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM SystemBanner WHERE SystemBannerID=@i", ("@i", id)));
    }

    [LocalDbFact]
    public async Task Announcement_ToOrganizers_CreatesInAppNotifications()
    {
        var admin = await api.As(Admin);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/admin/announcements",
            new { title = "Thông báo", body = "Nội dung thông báo kiểm thử", targetRoles = "ORGANIZER", channel = "SMS" })).StatusCode);

        var title = "Thông báo BTC " + U();
        var res = await (await admin.PostAsJsonAsync("/api/admin/announcements",
            new { title, body = "Lịch bảo trì hệ thống tối nay từ 22:00.", targetRoles = "ORGANIZER", channel = "IN_APP" })).OkJsonAsync();
        var organizers = await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM Account WHERE Role='ORGANIZER' AND Status='ACTIVE'");
        Assert.Equal(organizers, res.GetProperty("inApp").GetInt64());
        Assert.Equal(1L, await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM Notification WHERE AccountID=6 AND Title=@t", ("@t", title)));
        Assert.Equal(0L, await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM Notification WHERE AccountID=12 AND Title=@t", ("@t", title)));
        Assert.Contains(title, (await (await admin.GetAsync("/api/admin/announcements")).OkJsonAsync()).GetRawText());

        var notifId = await TestDb.ScalarAsync<int>("SELECT NotificationID FROM Notification WHERE AccountID=6 AND Title=@t", ("@t", title));
        await (await (await api.As("btc.tuan@demo.etoms")).PostAsync($"/api/notifications/{notifId}/read", null)).OkJsonAsync();
        Assert.True(await TestDb.ScalarAsync<bool>("SELECT IsRead FROM Notification WHERE NotificationID=@n", ("@n", notifId)));
        Assert.False((await (await api.As("dung.captain@demo.etoms")).PostAsync($"/api/notifications/{notifId}/read", null)).IsSuccessStatusCode);
    }

    [LocalDbFact]
    public async Task Game_CreateUpdateToggle_WithValidation()
    {
        var admin = await api.As(Admin);
        var code = "T" + U(5);
        MultipartFormDataContent Game(string title, int min, int max) => Json.Form(("Title", title), ("ShortCode", code),
            ("MinStarters", min.ToString()), ("MaxStarters", max.ToString()), ("MaxSubstitutes", "1"),
            ("DefaultFormat", "SINGLE_ELIMINATION"), ("AllowedEvidenceTypes", "png,jpg"), ("MaxEvidenceFileSizeMb", "10"));

        var bad = await admin.PostAsync("/api/admin/games", Game("Game sai số người", 5, 3));
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);

        var title = "Game Kiểm Thử " + code;
        var id = (await (await admin.PostAsync("/api/admin/games", Game(title, 1, 1))).OkJsonAsync()).GetProperty("gameId").GetInt32();
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsync("/api/admin/games", Game(title, 1, 1))).StatusCode);

        await (await admin.PutAsync($"/api/admin/games/{id}", Game(title + " 2", 1, 2))).OkJsonAsync();
        Assert.Equal(2, await TestDb.ScalarAsync<int>("SELECT MaxStarters FROM Game WHERE GameID=@g", ("@g", id)));

        await (await admin.PostAsync($"/api/admin/games/{id}/toggle", null)).OkJsonAsync();
        Assert.NotEqual("ACTIVE", await TestDb.ScalarAsync<string>("SELECT Status FROM Game WHERE GameID=@g", ("@g", id)));
        await (await admin.PostAsync($"/api/admin/games/{id}/toggle", null)).OkJsonAsync();
        Assert.Equal("ACTIVE", await TestDb.ScalarAsync<string>("SELECT Status FROM Game WHERE GameID=@g", ("@g", id)));
    }

    [LocalDbFact]
    public async Task News_PublishThenHide_ControlsPublicVisibility()
    {
        var admin = await api.As(Admin);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/admin/news",
            new { title = "Tin ngắn", body = "quá ngắn", status = "PUBLISHED", isPinned = false })).StatusCode);

        var title = "Tin kiểm thử " + U();
        var body = "Nội dung tin tức kiểm thử đủ dài để vượt qua kiểm tra tối thiểu hai mươi ký tự.";
        var id = (await (await admin.PostAsJsonAsync("/api/admin/news", new { title, body, status = "PUBLISHED", isPinned = false })).OkJsonAsync())
            .GetProperty("contentItemId").GetInt32();
        Assert.Contains(title, (await (await api.Anonymous().GetAsync($"/api/news/{id}")).OkJsonAsync()).GetRawText());

        await (await admin.PutAsJsonAsync($"/api/admin/news/{id}", new { title, body, status = "HIDDEN", isPinned = false })).OkJsonAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await api.Anonymous().GetAsync($"/api/news/{id}")).StatusCode);
    }

    // DEF-02 (found in round 2, fixed in round 3): only one news item may be pinned (unique index UX_ContentItem_Pinned);
    // pinning a second item used to end in HTTP 500. The API now unpins the previous item in the same transaction.
    [LocalDbFact]
    public async Task News_PinningWhileAnotherIsPinned_MovesThePin()
    {
        var admin = await api.As(Admin);
        var body = "Nội dung tin ghim kiểm thử đủ dài để vượt qua kiểm tra tối thiểu hai mươi ký tự.";
        var first = (await (await admin.PostAsJsonAsync("/api/admin/news", new { title = "Tin ghim A " + U(), body, status = "PUBLISHED", isPinned = false })).OkJsonAsync()).GetProperty("contentItemId").GetInt32();
        await admin.PutAsJsonAsync($"/api/admin/news/{first}", new { title = "Tin ghim A", body, status = "PUBLISHED", isPinned = true });
        var second = await admin.PostAsJsonAsync("/api/admin/news", new { title = "Tin ghim B " + U(), body, status = "PUBLISHED", isPinned = true });
        Assert.True(second.IsSuccessStatusCode, $"DEF-02: {(int)second.StatusCode} {(await second.Content.ReadAsStringAsync())[..Math.Min(120, (await second.Content.ReadAsStringAsync()).Length)]}");
        Assert.Equal(1L, await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM ContentItem WHERE Kind='NEWS' AND IsPinned=1"));
    }

    [LocalDbFact]
    public async Task OrganizerRequest_SubmitCancelResubmit_ThenAdminApprovesAndAnotherIsRejected()
    {
        var (player, playerId, _) = await TeamApiTests.NewPlayerAsync(api, "orgreq");
        var proposed = $"btc.{Guid.NewGuid():N}"[..20] + "@test.etoms.vn";
        await (await player.PostAsJsonAsync("/api/me/organizer-request", new { note = "Em là trưởng ban sự kiện của CLB, muốn tổ chức giải.", proposedEmail = proposed })).OkJsonAsync();
        Assert.Equal("PENDING", await TestDb.ScalarAsync<string>("SELECT OrganizerRequestStatus FROM Account WHERE AccountID=@a", ("@a", playerId)));
        Assert.Contains("PENDING", (await (await player.GetAsync("/api/me/organizer-request")).OkJsonAsync()).GetRawText());

        await (await player.DeleteAsync("/api/me/organizer-request")).OkJsonAsync();
        Assert.Equal("NONE", await TestDb.ScalarAsync<string>("SELECT OrganizerRequestStatus FROM Account WHERE AccountID=@a", ("@a", playerId)));

        await (await player.PostAsJsonAsync("/api/me/organizer-request", new { note = "Gửi lại đơn xin làm Ban tổ chức.", proposedEmail = proposed })).OkJsonAsync();
        var admin = await api.As(Admin);
        Assert.Contains(playerId.ToString(), (await (await admin.GetAsync("/api/admin/organizer-requests")).OkJsonAsync()).GetRawText());
        await (await admin.PostAsJsonAsync($"/api/admin/organizer-requests/{playerId}/approve", new { organizerEmail = proposed, organizerFullName = "Ban Tổ Chức Kiểm Thử" })).OkJsonAsync();
        Assert.Equal("ORGANIZER", await TestDb.ScalarAsync<string>("SELECT Role FROM Account WHERE Email=@e", ("@e", proposed)));
        Assert.Equal("PLAYER", await TestDb.ScalarAsync<string>("SELECT Role FROM Account WHERE AccountID=@a", ("@a", playerId)));

        var (other, otherId, _) = await TeamApiTests.NewPlayerAsync(api, "orgrej");
        await (await other.PostAsJsonAsync("/api/me/organizer-request", new { note = "Xin làm Ban tổ chức để mở giải cho lớp.", proposedEmail = $"x.{Guid.NewGuid():N}"[..14] + "@test.etoms.vn" })).OkJsonAsync();
        await (await admin.PostAsJsonAsync($"/api/admin/organizer-requests/{otherId}/reject", new { reason = "Chưa cung cấp thông tin đơn vị tổ chức." })).OkJsonAsync();
        Assert.Equal("REJECTED", await TestDb.ScalarAsync<string>("SELECT OrganizerRequestStatus FROM Account WHERE AccountID=@a", ("@a", otherId)));
    }

    // Góp ý 28/11: Admin duyệt thì KHÔNG thấy mật khẩu; người xin xem mật khẩu tài khoản Ban tổ chức đúng MỘT lần ở hồ sơ.
    // Xem lại phải gửi yêu cầu và Admin xác nhận; xem lại thì mật khẩu mới thay mật khẩu cũ.
    [LocalDbFact]
    public async Task OrganizerRequest_PasswordShownOnce_ReissueNeedsAdmin()
    {
        var (player, playerId, _) = await TeamApiTests.NewPlayerAsync(api, "orgpw");
        var orgEmail = $"btc.{Guid.NewGuid():N}"[..20] + "@test.etoms.vn";
        await (await player.PostAsJsonAsync("/api/me/organizer-request", new { note = "Em là trưởng ban sự kiện của CLB, muốn tổ chức giải." })).OkJsonAsync();
        var admin = await api.As(Admin);
        var approved = (await (await admin.PostAsJsonAsync($"/api/admin/organizer-requests/{playerId}/approve", new { organizerEmail = orgEmail })).OkJsonAsync()).GetRawText();
        Assert.DoesNotContain("temporaryPassword", approved);

        Assert.Contains("\"passwordState\":\"AVAILABLE\"", (await (await player.GetAsync("/api/me/organizer-request")).OkJsonAsync()).GetRawText());
        var first = (await (await player.PostAsync("/api/me/organizer-request/organizer-password/reveal", null)).OkJsonAsync()).Data().Str("password")!;
        Assert.NotNull(await api.As(orgEmail, first));                                   // đăng nhập được bằng mật khẩu vừa xem
        Assert.Equal(HttpStatusCode.Conflict, (await player.PostAsync("/api/me/organizer-request/organizer-password/reveal", null)).StatusCode);   // không hiện lại
        Assert.Contains("\"passwordState\":\"REVEALED\"", (await (await player.GetAsync("/api/me/organizer-request")).OkJsonAsync()).GetRawText());

        await (await player.PostAsync("/api/me/organizer-request/organizer-password/reissue", null)).OkJsonAsync();
        Assert.Equal(HttpStatusCode.Conflict, (await player.PostAsync("/api/me/organizer-request/organizer-password/reveal", null)).StatusCode);   // chờ Admin
        Assert.Contains(playerId.ToString(), (await (await admin.GetAsync("/api/admin/organizer-requests/reissues")).OkJsonAsync()).GetRawText());
        await (await admin.PostAsync($"/api/admin/organizer-requests/{playerId}/reissue-approve", null)).OkJsonAsync();
        var second = (await (await player.PostAsync("/api/me/organizer-request/organizer-password/reveal", null)).OkJsonAsync()).Data().Str("password")!;
        Assert.NotEqual(first, second);
        Assert.NotNull(await api.As(orgEmail, second));
        var old = await api.Anonymous().PostAsJsonAsync("/auth/login", new { email = orgEmail, password = first, remember = false });
        Assert.False(old.IsSuccessStatusCode);                                            // mật khẩu cũ hết hiệu lực
    }

    [LocalDbFact]
    public async Task BanImpact_AndHandoverReminder_ForOrganizationChair()
    {
        var admin = await api.As(Admin);
        var impact = await (await admin.GetAsync("/api/admin/accounts/9/ban-impact")).OkJsonAsync();
        Assert.True(impact.GetProperty("chairedOrganizations").GetArrayLength() > 0);
        await (await admin.PostAsJsonAsync("/api/admin/accounts/9/request-handover", new { reason = "Vui lòng chuyển chức Chủ nhiệm trước khi tài khoản bị xử lý." })).OkJsonAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await (await api.As("dung.captain@demo.etoms")).GetAsync("/api/admin/accounts/9/ban-impact")).StatusCode);
    }
    // Góp ý 24/11: tìm "Bao" phải ra cả "Bảo" (không phân biệt dấu); sắp xếp theo tên và số dòng mỗi trang.
    [LocalDbFact]
    public async Task Accounts_SearchIgnoresVietnameseAccents_SortAndPageSize()
    {
        var admin = await api.As(Admin);
        var name = await TestDb.ScalarAsync<string>("SELECT FullName FROM Account WHERE Role = 'PLAYER' AND Status = 'ACTIVE' AND FullName LIKE '%ả%' COLLATE utf8mb4_bin AND FullName NOT LIKE '%đ%' COLLATE utf8mb4_bin AND FullName NOT LIKE '%Đ%' COLLATE utf8mb4_bin ORDER BY AccountID LIMIT 1");
        Assert.False(string.IsNullOrEmpty(name));
        var id = await TestDb.ScalarAsync<int>("SELECT AccountID FROM Account WHERE FullName = @n COLLATE utf8mb4_bin ORDER BY AccountID LIMIT 1", ("@n", name!));
        // Cả họ tên bỏ dấu (vd "Tran Bao Anh") phải ra đúng tài khoản "Trần Bảo Anh".
        var plain = new string(name!.Normalize(System.Text.NormalizationForm.FormD)
            .Where(c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark).ToArray())
            .Replace('đ', 'd').Replace('Đ', 'D');
        var res = await (await admin.GetAsync($"/api/admin/accounts?q={Uri.EscapeDataString(plain)}&pageSize=100")).OkJsonAsync();
        Assert.Contains(res.GetProperty("items").EnumerateArray(), i => i.GetProperty("accountId").GetInt32() == id);

        var sorted = await (await admin.GetAsync("/api/admin/accounts?sort=name&pageSize=10")).OkJsonAsync();
        Assert.Equal(10, sorted.GetProperty("pageSize").GetInt32());
        Assert.True(sorted.GetProperty("items").GetArrayLength() <= 10);
    }

    // Trang đặt lại mật khẩu kiểm link ngay khi mở (không tiêu thụ token).
    [LocalDbFact]
    public async Task ResetLinkCheck_UnknownTokenIsInvalid()
    {
        var res = await (await api.Anonymous().PostAsJsonAsync("/auth/reset-password/check", new { token = "khong-ton-tai-" + U(12) })).OkJsonAsync();
        Assert.Equal("INVALID", res.Str("status"));
    }
}
