using System.Net;
using System.Net.Http.Json;
using ETOMS_API.Tests.Integration.Infrastructure;

namespace ETOMS_API.Tests.Integration;

[Collection(ApiCollection.Name)]
public class EmailAndGoogleAuthTests(EmailEnabledFixture mail) : IClassFixture<EmailEnabledFixture>
{
    private static string NewEmail(string p) => $"{p}.{Guid.NewGuid():N}"[..24] + "@test.etoms.vn";

    [LocalDbFact]
    public async Task Register_RequiresEmailVerification_TokenIsSingleUse()
    {
        var email = NewEmail("verify");
        var reg = await (await mail.Client().PostAsJsonAsync("/auth/register",
            new { email, password = "Test@12345", fullName = "Người Xác Minh", dateOfBirth = "2000-02-02" })).OkJsonAsync();
        Assert.False(reg.GetProperty("activated").GetBoolean());
        Assert.Equal("PENDING_VERIFY", await TestDb.ScalarAsync<string>("SELECT Status FROM Account WHERE Email=@e", ("@e", email)));

        var login = await mail.Client().PostAsJsonAsync("/auth/login", new { email, password = "Test@12345" });
        Assert.Equal(HttpStatusCode.Forbidden, login.StatusCode);
        Assert.Equal("EMAIL_NOT_VERIFIED", (await login.ReadJsonAsync()).Str("code"));

        var token = CapturingEmailSender.LastToken(email, "Xác minh");
        Assert.False(string.IsNullOrEmpty(token));
        Assert.Equal(HttpStatusCode.BadRequest, (await mail.Client().PostAsJsonAsync("/auth/verify-email", new { token = "sai-token" })).StatusCode);
        await (await mail.Client().PostAsJsonAsync("/auth/verify-email", new { token })).OkJsonAsync();
        Assert.False((await mail.Client().PostAsJsonAsync("/auth/verify-email", new { token })).IsSuccessStatusCode);
        await (await mail.Client().PostAsJsonAsync("/auth/login", new { email, password = "Test@12345" })).OkJsonAsync();
    }

    [LocalDbFact]
    public async Task ResendVerification_SendsNewWorkingLink_SameAnswerForUnknownEmail()
    {
        var email = NewEmail("resend");
        (await mail.Client().PostAsJsonAsync("/auth/register", new { email, password = "Test@12345", fullName = "Người Gửi Lại", dateOfBirth = "2000-03-03" })).EnsureSuccessStatusCode();
        var before = CapturingEmailSender.Sent.Count(m => m.To == email);

        var known = await (await mail.Client().PostAsJsonAsync("/auth/resend-verification", new { email })).OkJsonAsync();
        var unknown = await (await mail.Client().PostAsJsonAsync("/auth/resend-verification", new { email = NewEmail("khongco") })).OkJsonAsync();
        Assert.Equal(known.Str("message"), unknown.Str("message"));
        Assert.True(CapturingEmailSender.Sent.Count(m => m.To == email) > before);

        await (await mail.Client().PostAsJsonAsync("/auth/verify-email", new { token = CapturingEmailSender.LastToken(email, "Xác minh") })).OkJsonAsync();
        Assert.Equal("ACTIVE", await TestDb.ScalarAsync<string>("SELECT Status FROM Account WHERE Email=@e", ("@e", email)));
    }

    [LocalDbFact]
    public async Task ForgotAndResetPassword_FullFlow()
    {
        var email = NewEmail("forgot");
        (await mail.Client().PostAsJsonAsync("/auth/register", new { email, password = "Test@12345", fullName = "Người Quên Mật Khẩu", dateOfBirth = "2000-04-04" })).EnsureSuccessStatusCode();
        await (await mail.Client().PostAsJsonAsync("/auth/verify-email", new { token = CapturingEmailSender.LastToken(email, "Xác minh") })).OkJsonAsync();

        var known = await (await mail.Client().PostAsJsonAsync("/auth/forgot-password", new { email })).OkJsonAsync();
        var unknown = await (await mail.Client().PostAsJsonAsync("/auth/forgot-password", new { email = NewEmail("khongco") })).OkJsonAsync();
        Assert.Equal(known.Str("message"), unknown.Str("message"));

        var token = CapturingEmailSender.LastToken(email, "Đặt lại");
        Assert.False(string.IsNullOrEmpty(token));
        Assert.Equal(HttpStatusCode.BadRequest, (await mail.Client().PostAsJsonAsync("/auth/reset-password", new { token, newPassword = "yeu12345" })).StatusCode);
        await (await mail.Client().PostAsJsonAsync("/auth/reset-password", new { token, newPassword = "MoiHon@2026" })).OkJsonAsync();
        Assert.False((await mail.Client().PostAsJsonAsync("/auth/reset-password", new { token, newPassword = "LanHai@2026" })).IsSuccessStatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await mail.Client().PostAsJsonAsync("/auth/login", new { email, password = "Test@12345" })).StatusCode);
        await (await mail.Client().PostAsJsonAsync("/auth/login", new { email, password = "MoiHon@2026" })).OkJsonAsync();
        Assert.Contains(CapturingEmailSender.Sent, m => m.To == email && m.Subject.Contains("đã được thay đổi"));
    }

    [LocalDbFact]
    public async Task GoogleSignIn_CreatesPlayerOnce_RejectsUnverifiedAndInvalidTokens()
    {
        var email = NewEmail("google");
        var sub = "g-" + Guid.NewGuid().ToString("N")[..12];
        var first = await (await mail.Client().PostAsJsonAsync("/auth/google", new { credential = $"fake|{sub}|{email}|true|Người Dùng Google" })).OkJsonAsync();
        Assert.Equal("PLAYER", first.GetProperty("user").Str("role"));
        Assert.Equal(sub, await TestDb.ScalarAsync<string>("SELECT GoogleSubjectId FROM Account WHERE Email=@e", ("@e", email)));

        await (await mail.Client().PostAsJsonAsync("/auth/google", new { credential = $"fake|{sub}|{email}|true|Người Dùng Google" })).OkJsonAsync();
        Assert.Equal(1L, await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM Account WHERE Email=@e", ("@e", email)));

        var unverified = await mail.Client().PostAsJsonAsync("/auth/google", new { credential = $"fake|g-x|{NewEmail("gx")}|false|X" });
        Assert.Equal(HttpStatusCode.Unauthorized, unverified.StatusCode);
        Assert.Equal("Email Google chưa được xác minh", (await unverified.ReadJsonAsync()).Str("message"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await mail.Client().PostAsJsonAsync("/auth/google", new { credential = "token-gia" })).StatusCode);
    }
}
