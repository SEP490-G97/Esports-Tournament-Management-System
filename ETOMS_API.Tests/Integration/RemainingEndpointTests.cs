using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using ETOMS_API.Tests.Integration.Infrastructure;

namespace ETOMS_API.Tests.Integration;

[Collection(ApiCollection.Name)]
public class RemainingEndpointTests(ApiFixture api)
{
    private static MultipartFormDataContent Png(string field, string name)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(Scenario.Png(320, 200));
        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(file, field, name);
        return form;
    }

    [LocalDbFact]
    public async Task IdentityDocuments_RequiredByTournament_VisibleToOrganizerOnly()
    {
        var (cap, capId, _) = await TeamApiTests.NewPlayerAsync(api, "idcap");
        var tag = "I" + Guid.NewGuid().ToString("N")[..5].ToUpperInvariant();
        var teamId = (await (await cap.PostAsync("/api/teams", Json.Form(("Name", "Đội Định Danh " + tag), ("Tag", tag), ("GameId", "7")))).OkJsonAsync()).Data().GetInt32();
        var code = (await (await cap.PostAsJsonAsync($"/api/teams/{teamId}/invite", new { expiresHours = 24 })).OkJsonAsync()).Data().GetString();
        var players = new List<(HttpClient Client, int Id)> { (cap, capId) };
        for (var i = 0; i < 3; i++)
        {
            var (p, pid, _) = await TeamApiTests.NewPlayerAsync(api, "idmem");
            await (await p.PostAsJsonAsync("/api/teams/join", new { code })).OkJsonAsync();
            players.Add((p, pid));
        }
        foreach (var (client, id) in players)
            await (await client.PostAsync($"/api/profiles/{id}/identity-documents", Png("file", "cccd.png"))).OkJsonAsync();

        var org = await api.As(Scenario.Organizer);
        var tid = await Scenario.CreatePublishedAsync(org, $"Giải Kiểm Thử Định danh {DateTime.UtcNow:HHmmssfff}", publish: false);
        await (await org.PostAsJsonAsync($"/api/TournamentSetup/{tid}/publish", new { requireStudentCard = true, requirePaymentBill = false, requireIgnVerify = false, additionalChecklistItems = Array.Empty<string>() })).OkJsonAsync();
        Assert.True(await TestDb.ScalarAsync<bool>("SELECT RequireIdentityDocument FROM Tournament WHERE TournamentID=@t", ("@t", tid)));
        await Scenario.OpenRegistrationAsync(tid);

        var regId = (await (await Scenario.RegisterAsync(cap, tid)).OkJsonAsync()).Data().GetProperty("registrationId").GetInt32();
        var credentialId = await TestDb.ScalarAsync<int>("SELECT PlayerCredentialID FROM PlayerCredential WHERE AccountID=@a AND CredentialType<>'IN_GAME_NAME' ORDER BY PlayerCredentialID DESC LIMIT 1", ("@a", capId));
        var url = $"/api/registrations/{regId}/players/{capId}/identity-documents/{credentialId}";
        var doc = await org.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, doc.StatusCode);
        Assert.Equal("image/png", doc.Content.Headers.ContentType?.MediaType);
        Assert.False((await (await api.As("btc.ha@demo.etoms")).GetAsync(url)).IsSuccessStatusCode);
        Assert.False((await api.Anonymous().GetAsync(url)).IsSuccessStatusCode);
    }

    // Depends on public RSS feeds and a public image on the internet (the only external calls ETOMS makes besides Google sign-in).
    [LocalDbFact]
    public async Task ExternalNews_AndAvatarFromPublicUrl()
    {
        // Mỗi lần chạy kiểm thử đăng thêm tin ETOMS mới nhất nên trang đầu có thể toàn tin ETOMS: tìm qua vài trang.
        string? id = null;
        for (var page = 1; page <= 5 && id is null; page++)
            foreach (var item in FindItems(await (await api.Anonymous().GetAsync($"/api/news?pageSize=30&page={page}")).OkJsonAsync()))
                if (item.TryGetProperty("id", out var v) && v.ValueKind == JsonValueKind.String && !v.GetString()!.StartsWith("etoms")) { id = v.GetString(); break; }
        Assert.False(string.IsNullOrEmpty(id), "no external news item returned (RSS feeds unreachable?)");
        var ext = await api.Anonymous().GetAsync($"/api/news/external/{Uri.EscapeDataString(id!)}");
        await ext.OkJsonAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await api.Anonymous().GetAsync("/api/news/external/khong-ton-tai")).StatusCode);

        var (me, myId, _) = await TeamApiTests.NewPlayerAsync(api, "avaurl");
        var fetched = await me.PostAsJsonAsync($"/api/profiles/{myId}/avatar/fetch",
            new { url = "https://www.google.com/images/branding/googlelogo/2x/googlelogo_color_272x92dp.png" });
        Assert.Equal(HttpStatusCode.OK, fetched.StatusCode);
        Assert.StartsWith("image/", fetched.Content.Headers.ContentType?.MediaType);
        Assert.True((await fetched.Content.ReadAsByteArrayAsync()).Length > 100);
        Assert.Equal("no-store", fetched.Headers.CacheControl?.ToString());
        Assert.Null(await TestDb.ScalarAsync<string>("SELECT AvatarUrl FROM Account WHERE AccountID=@a", ("@a", myId)));
    }

    private static IEnumerable<JsonElement> FindItems(JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.Array) { foreach (var e in root.EnumerateArray()) yield return e; yield break; }
        if (root.ValueKind != JsonValueKind.Object) yield break;
        foreach (var p in root.EnumerateObject())
            foreach (var e in FindItems(p.Value)) yield return e;
    }
}
