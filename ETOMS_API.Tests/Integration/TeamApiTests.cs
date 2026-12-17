using System.Net;
using System.Net.Http.Json;
using ETOMS_API.Tests.Integration.Infrastructure;

namespace ETOMS_API.Tests.Integration;

[Collection(ApiCollection.Name)]
public class TeamApiTests(ApiFixture api)
{
    private const int FcOnline = 7;

    internal static async Task<(HttpClient Client, int AccountId, string Email)> NewPlayerAsync(ApiFixture api, string prefix)
    {
        var email = $"{prefix}.{Guid.NewGuid():N}"[..28] + "@test.etoms.vn";
        (await api.Anonymous().PostAsJsonAsync("/auth/register",
            new { email, password = "Test@12345", fullName = "Tuyển Thủ Kiểm Thử", dateOfBirth = "2001-05-20" })).EnsureSuccessStatusCode();
        var id = await TestDb.ScalarAsync<int>("SELECT AccountID FROM Account WHERE Email=@e", ("@e", email));
        return (await api.SignInAsync(email, "Test@12345"), id, email);
    }

    private static string Unique(int len = 6) => Guid.NewGuid().ToString("N")[..len].ToUpperInvariant();

    internal static async Task<int> CreateTeamAsync(HttpClient captain, string name, string tag, int gameId = FcOnline)
    {
        var body = await (await captain.PostAsync("/api/teams", Json.Form(("Name", name), ("Tag", tag), ("GameId", gameId.ToString())))).OkJsonAsync();
        return body.Data().GetInt32();
    }

    [LocalDbFact]
    public async Task CreateTeam_ValidInput_CaptainBecomesActiveMember()
    {
        var (captain, captainId, _) = await NewPlayerAsync(api, "cap");
        var tag = "T" + Unique(5);
        var teamId = await CreateTeamAsync(captain, "Đội Kiểm Thử " + tag, tag);

        Assert.Equal("ACTIVE", await TestDb.ScalarAsync<string>("SELECT Status FROM Team WHERE TeamID=@t", ("@t", teamId)));
        Assert.Equal(captainId, await TestDb.ScalarAsync<int>("SELECT CaptainAccountID FROM Team WHERE TeamID=@t", ("@t", teamId)));
        Assert.Equal(1L, await TestDb.ScalarAsync<long>(
            "SELECT COUNT(*) FROM TeamMember WHERE TeamID=@t AND AccountID=@a AND Status='ACTIVE'", ("@t", teamId), ("@a", captainId)));

        var mine = await (await captain.GetAsync("/api/teams/my-teams")).OkJsonAsync();
        Assert.Contains(tag, mine.GetRawText());
    }

    [LocalDbFact]
    public async Task CreateTeam_DuplicateNameInSameGame_IsRejected()
    {
        var (first, _, _) = await NewPlayerAsync(api, "dupa");
        var (second, _, _) = await NewPlayerAsync(api, "dupb");
        var name = "Trùng Tên " + Unique();
        await CreateTeamAsync(first, name, "A" + Unique(5));

        var res = await second.PostAsync("/api/teams", Json.Form(("Name", name), ("Tag", "B" + Unique(5)), ("GameId", "7")));
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Contains("Tên đội đã tồn tại", await res.Content.ReadAsStringAsync());
    }

    [LocalDbFact]
    public async Task CreateTeam_SecondTeamInSameGame_IsRejected()
    {
        var (captain, _, _) = await NewPlayerAsync(api, "two");
        await CreateTeamAsync(captain, "Đội Một " + Unique(), "O" + Unique(5));
        var res = await captain.PostAsync("/api/teams", Json.Form(("Name", "Đội Hai " + Unique()), ("Tag", "W" + Unique(5)), ("GameId", "7")));
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Contains("đã thuộc một đội", await res.Content.ReadAsStringAsync());
    }

    [LocalDbTheory]
    [InlineData("A", "Tên hợp lệ", "Thẻ đội phải từ 2 đến 10 ký tự.")]
    [InlineData("AB CD", "Tên hợp lệ", "Thẻ đội chỉ gồm chữ cái không dấu và chữ số")]
    [InlineData("ABCD", "X", "Tên đội phải từ 2 đến 150 ký tự.")]
    public async Task CreateTeam_InvalidInput_Returns400WithFieldMessage(string tag, string name, string message)
    {
        var (captain, _, _) = await NewPlayerAsync(api, "inv");
        var res = await captain.PostAsync("/api/teams", Json.Form(("Name", name), ("Tag", tag), ("GameId", "7")));
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Contains(message, await res.Content.ReadAsStringAsync());
    }

    [LocalDbFact]
    public async Task CreateTeam_Anonymous_Returns401()
        => Assert.Equal(HttpStatusCode.Unauthorized,
            (await api.Anonymous().PostAsync("/api/teams", Json.Form(("Name", "Ẩn danh"), ("Tag", "ANON"), ("GameId", "7")))).StatusCode);

    [LocalDbFact]
    public async Task InviteCode_JoinApproveLeave_FullMembershipCycle()
    {
        var (captain, _, _) = await NewPlayerAsync(api, "own");
        var (player, playerId, _) = await NewPlayerAsync(api, "mem");
        var tag = "M" + Unique(5);
        var teamId = await CreateTeamAsync(captain, "Đội Thành Viên " + tag, tag);

        var code = (await (await captain.PostAsJsonAsync($"/api/teams/{teamId}/invite", new { expiresHours = 24 })).OkJsonAsync()).Data().GetString();
        Assert.False(string.IsNullOrEmpty(code));

        Assert.False((await player.PostAsJsonAsync($"/api/teams/{teamId}/invite", new { expiresHours = 24 })).IsSuccessStatusCode);

        await (await player.PostAsJsonAsync("/api/teams/join", new { code })).OkJsonAsync();
        var status = await TestDb.ScalarAsync<string>("SELECT Status FROM TeamMember WHERE TeamID=@t AND AccountID=@a ORDER BY TeamMemberID DESC LIMIT 1",
            ("@t", teamId), ("@a", playerId));
        if (status == "PENDING")
            await (await captain.PostAsync($"/api/teams/{teamId}/members/{playerId}/approve", null)).OkJsonAsync();

        Assert.Equal("ACTIVE", await TestDb.ScalarAsync<string>("SELECT Status FROM TeamMember WHERE TeamID=@t AND AccountID=@a ORDER BY TeamMemberID DESC LIMIT 1",
            ("@t", teamId), ("@a", playerId)));
        var roster = await (await captain.GetAsync($"/api/teams/{teamId}/roster")).OkJsonAsync();
        Assert.Contains(playerId.ToString(), roster.GetRawText());

        var again = await player.PostAsJsonAsync("/api/teams/join", new { code });
        Assert.Equal(HttpStatusCode.BadRequest, again.StatusCode);

        await (await player.PostAsync($"/api/teams/{teamId}/leave", null)).OkJsonAsync();
        Assert.NotEqual("ACTIVE", await TestDb.ScalarAsync<string>("SELECT Status FROM TeamMember WHERE TeamID=@t AND AccountID=@a ORDER BY TeamMemberID DESC LIMIT 1",
            ("@t", teamId), ("@a", playerId)));
    }

    [LocalDbFact]
    public async Task JoinWithUnknownCode_Returns400()
    {
        var (player, _, _) = await NewPlayerAsync(api, "nocode");
        var res = await player.PostAsJsonAsync("/api/teams/join", new { code = "KHONGCO-" + Unique(8) });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Contains("Mã mời không tồn tại", await res.Content.ReadAsStringAsync());
    }

    [LocalDbFact]
    public async Task RevokedInviteCode_CannotBeUsed()
    {
        var (captain, _, _) = await NewPlayerAsync(api, "rev");
        var (player, _, _) = await NewPlayerAsync(api, "revp");
        var tag = "R" + Unique(5);
        var teamId = await CreateTeamAsync(captain, "Đội Thu Hồi " + tag, tag);
        var code = (await (await captain.PostAsJsonAsync($"/api/teams/{teamId}/invite", new { expiresHours = 24 })).OkJsonAsync()).Data().GetString();

        await (await captain.DeleteAsync($"/api/teams/{teamId}/invite")).OkJsonAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await player.PostAsJsonAsync("/api/teams/join", new { code })).StatusCode);
    }

    [LocalDbFact]
    public async Task DissolveTeam_ByCaptain_MarksTeamInactive_NonCaptainCannot()
    {
        var (captain, _, _) = await NewPlayerAsync(api, "dis");
        var (other, _, _) = await NewPlayerAsync(api, "diso");
        var tag = "D" + Unique(5);
        var teamId = await CreateTeamAsync(captain, "Đội Giải Tán " + tag, tag);

        Assert.False((await other.DeleteAsync($"/api/teams/{teamId}")).IsSuccessStatusCode);
        Assert.Equal("ACTIVE", await TestDb.ScalarAsync<string>("SELECT Status FROM Team WHERE TeamID=@t", ("@t", teamId)));

        await (await captain.DeleteAsync($"/api/teams/{teamId}")).OkJsonAsync();
        Assert.NotEqual("ACTIVE", await TestDb.ScalarAsync<string>("SELECT Status FROM Team WHERE TeamID=@t", ("@t", teamId)));
    }

    [LocalDbFact]
    public async Task TeamList_FiltersByGameAndRejectsBadPageSize()
    {
        var list = await (await api.Anonymous().GetAsync("/api/teams?gameId=7&pageSize=48&q=LeeHariii")).OkJsonAsync();
        Assert.Contains("LeeHariii", list.GetRawText());
        Assert.Equal(HttpStatusCode.BadRequest, (await api.Anonymous().GetAsync("/api/teams?pageSize=49")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await api.Anonymous().GetAsync("/api/teams?pageSize=100000")).StatusCode);
    }
}
