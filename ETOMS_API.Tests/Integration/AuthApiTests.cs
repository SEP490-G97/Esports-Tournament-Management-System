using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using ETOMS_API.Tests.Integration.Infrastructure;

namespace ETOMS_API.Tests.Integration;

[Collection(ApiCollection.Name)]
public class AuthApiTests(ApiFixture api)
{
    private static string NewEmail(string prefix) => $"{prefix}.{Guid.NewGuid():N}"[..30] + "@test.etoms.vn";

    private static object Register(string email, string password = "Test@12345", string name = "Người Kiểm Thử", string dob = "2000-01-15")
        => new { email, password, fullName = name, dateOfBirth = dob };

    [LocalDbFact]
    public async Task Login_ValidDemoAccount_ReturnsTokenUserAndHttpOnlyRefreshCookie()
    {
        var res = await api.Anonymous().PostAsJsonAsync("/auth/login", new { email = "btc.tuan@demo.etoms", password = ApiFixture.DemoPassword });
        var body = await res.OkJsonAsync();

        Assert.False(string.IsNullOrEmpty(body.Str("accessToken")));
        Assert.Equal("ORGANIZER", body.GetProperty("user").Str("role"));
        var cookie = Assert.Single(res.Headers.GetValues("Set-Cookie"), c => c.StartsWith("refresh_token="));
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
    }

    [LocalDbFact]
    public async Task Login_WrongPassword_Returns401WithVietnameseMessage()
    {
        var res = await api.Anonymous().PostAsJsonAsync("/auth/login", new { email = "btc.tuan@demo.etoms", password = "SaiMatKhau1" });
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
        Assert.Equal("Email hoặc mật khẩu không đúng", (await res.ReadJsonAsync()).Str("message"));
    }

    [LocalDbFact]
    public async Task Login_UnknownEmail_Returns401()
    {
        var res = await api.Anonymous().PostAsJsonAsync("/auth/login", new { email = "khongtontai@test.etoms.vn", password = "Test@12345" });
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [LocalDbFact]
    public async Task Login_MoreThanTenAttemptsPerMinute_Returns429()
    {
        var client = api.Anonymous();
        var codes = new List<HttpStatusCode>();
        for (var i = 0; i < 11; i++)
            codes.Add((await client.PostAsJsonAsync("/auth/login", new { email = "khongtontai@test.etoms.vn", password = "Test@12345" })).StatusCode);

        Assert.All(codes.Take(10), c => Assert.Equal(HttpStatusCode.Unauthorized, c));
        Assert.Equal(HttpStatusCode.TooManyRequests, codes[10]);
    }

    [LocalDbFact]
    public async Task Me_WithoutToken_Returns401()
        => Assert.Equal(HttpStatusCode.Unauthorized, (await api.Anonymous().GetAsync("/api/me")).StatusCode);

    [LocalDbFact]
    public async Task Me_WithTamperedToken_Returns401()
    {
        var client = api.Anonymous();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiI1In0.invalid");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/me")).StatusCode);
    }

    [LocalDbFact]
    public async Task Me_WithToken_ReturnsOwnAccount()
    {
        var me = await (await (await api.As("dung.captain@demo.etoms")).GetAsync("/api/me")).OkJsonAsync();
        Assert.Equal("dung.captain@demo.etoms", me.Str("email"));
        Assert.Equal("PLAYER", me.Str("role"));
    }

    [LocalDbFact]
    public async Task Register_ThenLogin_NewPlayerAccountWorks()
    {
        var email = NewEmail("reg");
        var reg = await api.Anonymous().PostAsJsonAsync("/auth/register", Register(email));
        Assert.Equal(HttpStatusCode.Created, reg.StatusCode);

        var client = await api.SignInAsync(email, "Test@12345");
        var me = await (await client.GetAsync("/api/me")).OkJsonAsync();
        Assert.Equal("PLAYER", me.Str("role"));
        Assert.Equal("ACTIVE", await TestDb.ScalarAsync<string>("SELECT Status FROM Account WHERE Email=@e", ("@e", email)));
    }

    [LocalDbFact]
    public async Task Register_DuplicateEmail_IsRejected()
    {
        var res = await api.Anonymous().PostAsJsonAsync("/auth/register", Register("BTC.TUAN@demo.etoms"));
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
    }

    [LocalDbFact]
    public async Task Register_WeakPassword_Returns400()
    {
        var res = await api.Anonymous().PostAsJsonAsync("/auth/register", Register(NewEmail("weak"), password: "abc12345"));
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [LocalDbFact]
    public async Task Register_UnderEighteen_Returns400()
    {
        var dob = DateTime.UtcNow.AddYears(-17).ToString("yyyy-MM-dd");
        var res = await api.Anonymous().PostAsJsonAsync("/auth/register", Register(NewEmail("teen"), dob: dob));
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Equal(0L, await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM Account WHERE DateOfBirth=@d", ("@d", dob)));
    }

    [LocalDbFact]
    public async Task Register_InvalidEmail_Returns400()
        => Assert.Equal(HttpStatusCode.BadRequest,
            (await api.Anonymous().PostAsJsonAsync("/auth/register", Register("khong-phai-email"))).StatusCode);

    [LocalDbFact]
    public async Task RefreshAndLogout_CookieRotatesThenIsRevoked()
    {
        var client = api.Anonymous();
        (await client.PostAsJsonAsync("/auth/login", new { email = "btc.ha@demo.etoms", password = ApiFixture.DemoPassword })).EnsureSuccessStatusCode();

        var refreshed = await (await client.PostAsync("/auth/refresh", null)).OkJsonAsync();
        Assert.False(string.IsNullOrEmpty(refreshed.Str("accessToken")));

        (await client.PostAsync("/auth/logout", null)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync("/auth/refresh", null)).StatusCode);
    }

    // Góp ý 19/12 "dùng được một lúc bị văng ra": lượt làm mới bị bỏ dở (chuyển trang giữa chừng) nên trình duyệt
    // gửi lại refresh token CŨ — trong 60 giây vẫn được cấp token mới; token đã thu hồi (đăng xuất) thì không.
    [LocalDbFact]
    public async Task Refresh_OldTokenResentWithinGrace_StillSignedIn_ButNotAfterLogout()
    {
        var raw = api.Factory!.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false });
        raw.DefaultRequestHeaders.Add(TestClientIpStartupFilter.Header, ApiFixture.NextIp());
        static string CookieOf(HttpResponseMessage r) =>
            r.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("refresh_token=")).Split(';')[0];
        async Task<HttpResponseMessage> RefreshWith(string cookie)
        {
            var req = new HttpRequestMessage(HttpMethod.Post, "/auth/refresh");
            req.Headers.Add("Cookie", cookie);
            return await raw.SendAsync(req);
        }

        var login = await raw.PostAsJsonAsync("/auth/login", new { email = "btc.ha@demo.etoms", password = ApiFixture.DemoPassword });
        login.EnsureSuccessStatusCode();
        var first = CookieOf(login);

        var lost = await RefreshWith(first);              // máy chủ đã đổi token, giả sử trình duyệt không nhận được
        Assert.Equal(HttpStatusCode.OK, lost.StatusCode);
        var again = await RefreshWith(first);             // trình duyệt gửi lại token cũ
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        var current = CookieOf(again);

        var logout = new HttpRequestMessage(HttpMethod.Post, "/auth/logout");
        logout.Headers.Add("Cookie", current);
        (await raw.SendAsync(logout)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Unauthorized, (await RefreshWith(current)).StatusCode);
    }

    [LocalDbFact]
    public async Task Refresh_WithoutCookie_Returns401()
        => Assert.Equal(HttpStatusCode.Unauthorized, (await api.Anonymous().PostAsync("/auth/refresh", null)).StatusCode);

    [LocalDbFact]
    public async Task ChangePassword_WrongCurrentPassword_IsRejected_ThenCorrectOneWorks()
    {
        var email = NewEmail("pwd");
        (await api.Anonymous().PostAsJsonAsync("/auth/register", Register(email))).EnsureSuccessStatusCode();
        var client = await api.SignInAsync(email, "Test@12345");

        var wrong = await client.PostAsJsonAsync("/api/me/change-password", new { currentPassword = "Sai@12345", newPassword = "Moi@123456" });
        Assert.False(wrong.IsSuccessStatusCode);

        (await client.PostAsJsonAsync("/api/me/change-password", new { currentPassword = "Test@12345", newPassword = "Moi@123456" })).EnsureSuccessStatusCode();
        await api.SignInAsync(email, "Moi@123456");
    }

    [LocalDbFact]
    public async Task BannedAccount_CannotLogin_AndExistingTokenIsBlocked()
    {
        var email = NewEmail("ban");
        (await api.Anonymous().PostAsJsonAsync("/auth/register", Register(email))).EnsureSuccessStatusCode();
        var player = await api.SignInAsync(email, "Test@12345");
        var id = await TestDb.ScalarAsync<int>("SELECT AccountID FROM Account WHERE Email=@e", ("@e", email));

        var admin = await api.As("admin@etoms.local");
        (await admin.PostAsJsonAsync($"/api/admin/accounts/{id}/ban", new { reason = "Vi phạm quy định kiểm thử tự động" })).EnsureSuccessStatusCode();

        var login = await api.Anonymous().PostAsJsonAsync("/auth/login", new { email, password = "Test@12345" });
        Assert.Equal(HttpStatusCode.Forbidden, login.StatusCode);
        Assert.Equal("ACCOUNT_BANNED", (await login.ReadJsonAsync()).Str("code"));
        Assert.Equal(HttpStatusCode.Forbidden, (await player.GetAsync("/api/teams/mine")).StatusCode);

        (await admin.PostAsJsonAsync($"/api/admin/accounts/{id}/unban", new { note = "Kết thúc kiểm thử" })).EnsureSuccessStatusCode();
        await api.SignInAsync(email, "Test@12345");
    }
}
