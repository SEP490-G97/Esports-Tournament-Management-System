using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using ETOMS_API.Tests.Integration.Infrastructure;

namespace ETOMS_API.Tests.Integration;

[Collection(ApiCollection.Name)]
public class ProfileApiTests(ApiFixture api)
{
    private static MultipartFormDataContent Png(string field, string name = "anh.png")
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(Scenario.Png(128, 128));
        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(file, field, name);
        return form;
    }

    [LocalDbFact]
    public async Task Profile_ReadUpdate_OwnerOnly_WithPhoneRule()
    {
        var (me, id, email) = await TeamApiTests.NewPlayerAsync(api, "prof");
        Assert.Contains(email, (await (await me.GetAsync($"/api/profiles/{id}")).OkJsonAsync()).GetRawText());
        Assert.False((await me.GetAsync("/api/profiles/6")).IsSuccessStatusCode);

        await (await me.PutAsJsonAsync($"/api/profiles/{id}", new { fullName = "Tuyển Thủ Đã Sửa", phone = "0912345678", socialLinks = "https://facebook.com/etoms" })).OkJsonAsync();
        Assert.Equal("Tuyển Thủ Đã Sửa", await TestDb.ScalarAsync<string>("SELECT FullName FROM Account WHERE AccountID=@a", ("@a", id)));
        Assert.Equal("0912345678", await TestDb.ScalarAsync<string>("SELECT Phone FROM Account WHERE AccountID=@a", ("@a", id)));

        Assert.Equal(HttpStatusCode.BadRequest, (await me.PutAsJsonAsync($"/api/profiles/{id}", new { fullName = "Tên", phone = "123" })).StatusCode);
        var eleven = await me.PutAsJsonAsync($"/api/profiles/{id}", new { fullName = "Tên Hợp Lệ", phone = "09123456789" });
        Assert.Equal(HttpStatusCode.BadRequest, eleven.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await me.PutAsJsonAsync($"/api/profiles/{id}", new { fullName = "A" })).StatusCode);
    }

    [LocalDbFact]
    public async Task Avatar_UploadPng_RejectsNonImage_AndBlocksInternalUrlFetch()
    {
        var (me, id, _) = await TeamApiTests.NewPlayerAsync(api, "ava");
        await (await me.PostAsync($"/api/profiles/{id}/avatar", Png("file"))).OkJsonAsync();
        Assert.StartsWith("/uploads/", await TestDb.ScalarAsync<string>("SELECT AvatarUrl FROM Account WHERE AccountID=@a", ("@a", id)));

        var fake = new MultipartFormDataContent { { new ByteArrayContent("<script>x</script>"u8.ToArray()), "file", "anh.png" } };
        Assert.Equal(HttpStatusCode.BadRequest, (await me.PostAsync($"/api/profiles/{id}/avatar", fake)).StatusCode);

        var ssrf = await me.PostAsJsonAsync($"/api/profiles/{id}/avatar/fetch", new { url = "http://127.0.0.1:3307/avatar.png" });
        Assert.Equal(HttpStatusCode.BadRequest, ssrf.StatusCode);
        Assert.False((await me.PostAsync("/api/profiles/6/avatar", Png("file"))).IsSuccessStatusCode);
    }

    [LocalDbFact]
    public async Task GameAccount_And_NotificationPreferences()
    {
        var (me, id, _) = await TeamApiTests.NewPlayerAsync(api, "ign");
        await (await me.PutAsJsonAsync($"/api/profiles/{id}/games/7", new { inGameName = "KiemThuFC" })).OkJsonAsync();
        Assert.Equal("KiemThuFC", await TestDb.ScalarAsync<string>(
            "SELECT Value FROM PlayerCredential WHERE AccountID=@a AND GameID=7 AND CredentialType='IN_GAME_NAME'", ("@a", id)));
        Assert.Equal(HttpStatusCode.BadRequest, (await me.PutAsJsonAsync($"/api/profiles/{id}/games/7", new { inGameName = "K" })).StatusCode);

        var prefs = await (await me.GetAsync($"/api/profiles/{id}/notification-preferences")).OkJsonAsync();
        Assert.NotEqual(System.Text.Json.JsonValueKind.Undefined, prefs.ValueKind);
        await (await me.PutAsJsonAsync($"/api/profiles/{id}/notification-preferences", new { notifyInApp = true, notifyEmail = false })).OkJsonAsync();
        Assert.False(await TestDb.ScalarAsync<bool>("SELECT NotifyEmail FROM Account WHERE AccountID=@a", ("@a", id)));
    }

    [LocalDbFact]
    public async Task IdentityDocument_UploadListDownload_OwnerOnly()
    {
        var (me, id, _) = await TeamApiTests.NewPlayerAsync(api, "doc");
        await (await me.PostAsync($"/api/profiles/{id}/identity-documents", Png("file", "the-sinh-vien.png"))).OkJsonAsync();
        var credentialId = await TestDb.ScalarAsync<int>("SELECT PlayerCredentialID FROM PlayerCredential WHERE AccountID=@a AND CredentialType<>'IN_GAME_NAME' ORDER BY PlayerCredentialID DESC LIMIT 1", ("@a", id));
        Assert.True(credentialId > 0);
        Assert.Contains(credentialId.ToString(), (await (await me.GetAsync($"/api/profiles/{id}/identity-documents")).OkJsonAsync()).GetRawText());

        var file = await me.GetAsync($"/api/profiles/{id}/identity-documents/{credentialId}/file");
        Assert.Equal(HttpStatusCode.OK, file.StatusCode);
        Assert.Equal("image/png", file.Content.Headers.ContentType?.MediaType);

        var (other, _, _) = await TeamApiTests.NewPlayerAsync(api, "doc2");
        Assert.False((await other.GetAsync($"/api/profiles/{id}/identity-documents/{credentialId}/file")).IsSuccessStatusCode);
        Assert.False((await api.Anonymous().GetAsync($"/api/profiles/{id}/identity-documents/{credentialId}/file")).IsSuccessStatusCode);
    }

    [LocalDbFact]
    public async Task PublicProfile_MatchHistory_TeamRanking()
    {
        var lee = await TestDb.ScalarAsync<int>("SELECT AccountID FROM Account WHERE Email='leehariii@demo.etoms'");
        var pub = await (await api.Anonymous().GetAsync($"/api/profiles/{lee}/public")).OkJsonAsync();
        Assert.Contains("LeeHariii", pub.GetRawText());
        Assert.DoesNotContain("leehariii@demo.etoms", pub.GetRawText());
        await (await api.Anonymous().GetAsync($"/api/profiles/{lee}/match-history")).OkJsonAsync();
        var team = await TestDb.ScalarAsync<int>("SELECT TeamID FROM Team WHERE Tag='LHR' AND GameID=7");
        await (await api.Anonymous().GetAsync($"/api/rankings/teams/{team}")).OkJsonAsync();
    }
}
