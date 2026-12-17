using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ETOMS_API.Tests.Integration.Infrastructure;

namespace ETOMS_API.Tests.Integration;

[Collection(ApiCollection.Name)]
public class AuthorizationApiTests(ApiFixture api)
{
    public static TheoryData<string> AdminOnly => new()
    {
        "/api/admin/accounts", "/api/admin/games", "/api/admin/news", "/api/admin/stats", "/api/admin/banners"
    };

    [LocalDbTheory, MemberData(nameof(AdminOnly))]
    public async Task AdminEndpoint_Anonymous_Returns401(string url)
        => Assert.Equal(HttpStatusCode.Unauthorized, (await api.Anonymous().GetAsync(url)).StatusCode);

    [LocalDbTheory, MemberData(nameof(AdminOnly))]
    public async Task AdminEndpoint_Player_Returns403(string url)
        => Assert.Equal(HttpStatusCode.Forbidden, (await (await api.As("dung.captain@demo.etoms")).GetAsync(url)).StatusCode);

    [LocalDbTheory, MemberData(nameof(AdminOnly))]
    public async Task AdminEndpoint_Organizer_Returns403(string url)
        => Assert.Equal(HttpStatusCode.Forbidden, (await (await api.As("btc.tuan@demo.etoms")).GetAsync(url)).StatusCode);

    [LocalDbTheory, MemberData(nameof(AdminOnly))]
    public async Task AdminEndpoint_Admin_Returns200(string url)
        => await (await (await api.As("admin@etoms.local")).GetAsync(url)).OkJsonAsync();

    [LocalDbFact]
    public async Task OrganizerHub_Player_Returns403_Organizer_Returns200()
    {
        Assert.Equal(HttpStatusCode.Forbidden, (await (await api.As("dung.captain@demo.etoms")).GetAsync("/api/organizer/tournaments")).StatusCode);
        await (await (await api.As("btc.tuan@demo.etoms")).GetAsync("/api/organizer/tournaments")).OkJsonAsync();
    }

    [LocalDbFact]
    public async Task TeamCreation_Organizer_IsRejected()
    {
        var res = await (await api.As("btc.tuan@demo.etoms")).PostAsync("/api/teams",
            Json.Form(("Name", "Đội của BTC"), ("Tag", "BTCX"), ("GameId", "7")));
        Assert.True(res.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.BadRequest, $"{(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        Assert.Equal(0L, await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM Team WHERE Tag='BTCX' AND CaptainAccountID=6"));
    }

    [LocalDbFact]
    public async Task OtherOrganizersTournament_CannotBeEdited()
    {
        var foreignId = await TestDb.ScalarAsync<int>(
            "SELECT TournamentID FROM Tournament WHERE OrganizerAccountID <> 6 AND Status='DRAFT' ORDER BY TournamentID LIMIT 1");
        var res = await (await api.As("btc.tuan@demo.etoms")).GetAsync($"/api/tournaments/{foreignId}/settings");
        Assert.True(res.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound, $"{(int)res.StatusCode}");
    }

    [LocalDbFact]
    public async Task AnotherPlayersProfileUpdate_IsRejected()
    {
        var res = await (await api.As("dung.captain@demo.etoms")).PutAsync("/api/profiles/6",
            JsonContent.Create(new { fullName = "Bị sửa trộm" }));
        Assert.True(res.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound or HttpStatusCode.Unauthorized, $"{(int)res.StatusCode}");
        Assert.NotEqual("Bị sửa trộm", await TestDb.ScalarAsync<string>("SELECT FullName FROM Account WHERE AccountID=6"));
    }
}

[Collection(ApiCollection.Name)]
public class PublicApiTests(ApiFixture api)
{
    public static TheoryData<string> PublicUrls => new()
    {
        "/api/home/summary", "/api/tournaments", "/api/tournaments/filters", "/api/rankings?gameId=7", "/api/rankings/seasons",
        "/api/news", "/api/teams", "/api/teams/games", "/api/organizations", "/api/home/banners", "/api/recruitment/board"
    };

    [LocalDbTheory, MemberData(nameof(PublicUrls))]
    public async Task PublicEndpoint_AnonymousGets200Json(string url)
    {
        var res = await api.Anonymous().GetAsync(url);
        await res.OkJsonAsync();
        Assert.Equal("application/json", res.Content.Headers.ContentType?.MediaType);
    }

    [LocalDbFact]
    public async Task TournamentDirectory_HidesDraftTournaments()
    {
        var body = await (await api.Anonymous().GetAsync("/api/tournaments?pageSize=100")).OkJsonAsync();
        var text = body.GetRawText();
        var draftName = await TestDb.ScalarAsync<string>("SELECT Name FROM Tournament WHERE Status='DRAFT' ORDER BY TournamentID DESC LIMIT 1");
        Assert.DoesNotContain(JsonSerializer.Serialize(draftName)[1..^1], text);
    }

    [LocalDbFact]
    public async Task TournamentOverview_PublishedIs200_UnknownIs404()
    {
        var id = await TestDb.ScalarAsync<int>("SELECT TournamentID FROM Tournament WHERE Status IN ('PUBLISHED','ONGOING') ORDER BY TournamentID LIMIT 1");
        var overview = await (await api.Anonymous().GetAsync($"/api/tournaments/{id}/overview")).OkJsonAsync();
        Assert.Contains(await TestDb.ScalarAsync<string>("SELECT Name FROM Tournament WHERE TournamentID=@i", ("@i", id)) ?? "?", overview.GetRawText().Replace("\\u0026", "&"));
        Assert.Equal(HttpStatusCode.NotFound, (await api.Anonymous().GetAsync("/api/tournaments/999999/overview")).StatusCode);
    }

    [LocalDbFact]
    public async Task OngoingTournament_BracketViewAndScheduleArePublic()
    {
        var id = await TestDb.ScalarAsync<int>("SELECT TournamentID FROM Tournament WHERE Status='ONGOING' AND BracketLockedAt IS NOT NULL ORDER BY TournamentID LIMIT 1");
        await (await api.Anonymous().GetAsync($"/api/tournaments/{id}/bracket-view")).OkJsonAsync();
        await (await api.Anonymous().GetAsync($"/api/tournaments/{id}/participants")).OkJsonAsync();
    }

    [LocalDbFact]
    public async Task LiveScore_OfExistingMatchIsPublic()
    {
        var matchId = await TestDb.ScalarAsync<int>("SELECT MatchID FROM `Match` ORDER BY MatchID LIMIT 1");
        var live = (await (await api.Anonymous().GetAsync($"/api/matches/{matchId}/live")).OkJsonAsync()).Data();
        Assert.Equal(matchId, live.GetProperty("matchId").GetInt32());
        Assert.False(live.GetProperty("canEdit").GetBoolean());
    }

    [LocalDbFact]
    public async Task UnknownApiRoute_ReturnsJson404NotHtmlPage()
    {
        var res = await api.Anonymous().GetAsync("/api/khong-ton-tai");
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        Assert.NotEqual("text/html", res.Content.Headers.ContentType?.MediaType);
    }

    [LocalDbTheory]
    [InlineData("/")]
    [InlineData("/auth/login.html")]
    [InlineData("/tournament/index.html")]
    [InlineData("/team/create.html")]
    [InlineData("/admin/index.html")]
    public async Task StaticPage_IsServedAsHtmlWithNoCache(string url)
    {
        var res = await api.Anonymous().GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("text/html", res.Content.Headers.ContentType?.MediaType);
        Assert.Contains("no-cache", res.Headers.CacheControl?.ToString() ?? "");
    }

    [LocalDbFact]
    public async Task UnknownPage_RendersCustom404Page()
    {
        var res = await api.Anonymous().GetAsync("/trang-khong-ton-tai.html");
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        Assert.Contains("404", await res.Content.ReadAsStringAsync());
    }
}
