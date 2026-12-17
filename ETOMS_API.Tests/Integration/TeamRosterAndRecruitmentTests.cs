using System.Net;
using System.Net.Http.Json;
using ETOMS_API.Tests.Integration.Infrastructure;

namespace ETOMS_API.Tests.Integration;

[Collection(ApiCollection.Name)]
public class TeamRosterAndRecruitmentTests(ApiFixture api)
{
    private static string U(int n = 5) => Guid.NewGuid().ToString("N")[..n].ToUpperInvariant();

    private static Task<string?> MemberStatus(int teamId, int accountId) => TestDb.ScalarAsync<string>(
        "SELECT Status FROM TeamMember WHERE TeamID=@t AND AccountID=@a ORDER BY TeamMemberID DESC LIMIT 1", ("@t", teamId), ("@a", accountId));
    private static Task<string?> MemberSlot(int teamId, int accountId) => TestDb.ScalarAsync<string>(
        "SELECT Slot FROM TeamMember WHERE TeamID=@t AND AccountID=@a AND Status='ACTIVE'", ("@t", teamId), ("@a", accountId));
    private static Task<int> MemberRowId(int teamId, int accountId) => TestDb.ScalarAsync<int>(
        "SELECT TeamMemberID FROM TeamMember WHERE TeamID=@t AND AccountID=@a ORDER BY TeamMemberID DESC LIMIT 1", ("@t", teamId), ("@a", accountId));

    private static async Task<int> CreateTeam(HttpClient captain, string tag, params int[] invite)
    {
        var form = Json.Form(("Name", "Đội Đội Hình " + tag), ("Tag", tag), ("GameId", "7"));
        foreach (var id in invite) form.Add(new StringContent(id.ToString()), "InviteAccountIds");
        return (await (await captain.PostAsync("/api/teams", form)).OkJsonAsync()).Data().GetInt32();
    }

    [LocalDbFact]
    public async Task Invitations_AcceptDecline_SlotsSwap_Kick_TransferCaptain()
    {
        var (cap, capId, _) = await TeamApiTests.NewPlayerAsync(api, "rcap");
        var (b, bId, _) = await TeamApiTests.NewPlayerAsync(api, "rb");
        var (c, cId, _) = await TeamApiTests.NewPlayerAsync(api, "rc");
        var (d, dId, _) = await TeamApiTests.NewPlayerAsync(api, "rd");
        var (e, eId, _) = await TeamApiTests.NewPlayerAsync(api, "re");
        var tag = "R" + U();
        var teamId = await CreateTeam(cap, tag, bId, cId);
        Assert.Equal("PENDING", await MemberStatus(teamId, bId));

        Assert.Contains(tag, (await (await b.GetAsync("/api/teams/invitations")).OkJsonAsync()).GetRawText());
        await (await b.PostAsync($"/api/teams/invitations/{await MemberRowId(teamId, bId)}/accept", null)).OkJsonAsync();
        await (await c.PostAsync($"/api/teams/invitations/{await MemberRowId(teamId, cId)}/decline", null)).OkJsonAsync();
        Assert.Equal("ACTIVE", await MemberStatus(teamId, bId));
        Assert.Equal("REJECTED", await MemberStatus(teamId, cId));

        var code = (await (await cap.PostAsJsonAsync($"/api/teams/{teamId}/invite", new { expiresHours = 24 })).OkJsonAsync()).Data().GetString();
        Assert.Contains(code!, (await (await cap.GetAsync($"/api/teams/{teamId}/invite")).OkJsonAsync()).GetRawText());
        await (await d.PostAsJsonAsync("/api/teams/join", new { code })).OkJsonAsync();
        await (await e.PostAsJsonAsync("/api/teams/join", new { code })).OkJsonAsync();
        Assert.Equal("STARTER", await MemberSlot(teamId, dId));
        Assert.Equal("SUBSTITUTE", await MemberSlot(teamId, eId));

        var full = await cap.PostAsJsonAsync($"/api/teams/{teamId}/members/{eId}/slot", new { newSlot = "STARTER" });
        Assert.Equal(HttpStatusCode.BadRequest, full.StatusCode);
        await (await cap.PostAsJsonAsync($"/api/teams/{teamId}/members/swap-slot", new { starterAccountId = dId, substituteAccountId = eId })).OkJsonAsync();
        Assert.Equal("SUBSTITUTE", await MemberSlot(teamId, dId));
        Assert.Equal("STARTER", await MemberSlot(teamId, eId));

        Assert.False((await b.DeleteAsync($"/api/teams/{teamId}/members/{dId}")).IsSuccessStatusCode);
        await (await cap.DeleteAsync($"/api/teams/{teamId}/members/{dId}")).OkJsonAsync();
        Assert.Equal("REMOVED", await MemberStatus(teamId, dId));
        await (await cap.PostAsJsonAsync($"/api/teams/{teamId}/members/{eId}/slot", new { newSlot = "SUBSTITUTE" })).OkJsonAsync();
        Assert.Equal("SUBSTITUTE", await MemberSlot(teamId, eId));

        var detail = await (await api.Anonymous().GetAsync($"/api/teams/{teamId}")).OkJsonAsync();
        Assert.Contains(tag, detail.GetRawText());
        await (await cap.GetAsync($"/api/teams/{teamId}/dashboard")).OkJsonAsync();
        Assert.False((await b.GetAsync($"/api/teams/{teamId}/dashboard")).IsSuccessStatusCode, "dashboard is captain-only");

        await (await cap.PostAsJsonAsync($"/api/teams/{teamId}/captain", new { newCaptainAccountId = bId })).OkJsonAsync();
        Assert.Equal(bId, await TestDb.ScalarAsync<int>("SELECT CaptainAccountID FROM Team WHERE TeamID=@t", ("@t", teamId)));
        Assert.Equal("ACTIVE", await MemberStatus(teamId, capId));
    }

    [LocalDbFact]
    public async Task PlayerSearch_FindsFreeAgentsForCaptain()
    {
        var (cap, _, _) = await TeamApiTests.NewPlayerAsync(api, "scap");
        await CreateTeam(cap, "S" + U());
        var res = (await (await cap.GetAsync("/api/teams/player-search?q=Tuy%E1%BB%83n&gameId=7")).OkJsonAsync()).Data();
        Assert.True(res.GetArrayLength() > 0);
        foreach (var p in res.EnumerateArray())
            Assert.Contains("tuyển", (p.Str("fullName") ?? p.Str("displayName") ?? p.GetRawText()).ToLowerInvariant());
        Assert.Equal(HttpStatusCode.BadRequest, (await cap.GetAsync("/api/teams/player-search?q=a&gameId=7")).StatusCode);
    }

    [LocalDbFact]
    public async Task Recruitment_LfpLft_ApplyAcceptRejectWithdraw_AndInvite()
    {
        var (cap, _, _) = await TeamApiTests.NewPlayerAsync(api, "lcap");
        var tag = "L" + U();
        var teamId = await CreateTeam(cap, tag);

        Assert.Equal(HttpStatusCode.BadRequest, (await cap.PostAsJsonAsync("/api/Recruitment/lfp",
            new { teamId, requiredRole = "", requiredRank = "Kim cương", description = "" })).StatusCode);
        await (await cap.PostAsJsonAsync("/api/Recruitment/lfp",
            new { teamId, requiredRole = "Tiền đạo", requiredRank = "Kim cương", description = "Cần một tiền đạo chơi tối thứ 7." })).OkJsonAsync();
        var postId = await TestDb.ScalarAsync<int>("SELECT RecruitmentPostID FROM RecruitmentPost WHERE TeamID=@t AND Status='OPEN' ORDER BY RecruitmentPostID DESC LIMIT 1", ("@t", teamId));

        var (f, fId, _) = await TeamApiTests.NewPlayerAsync(api, "lf");
        var noIgn = await f.PostAsJsonAsync("/api/Recruitment/lft", new { gameId = 7, preferredRole = "Tiền vệ", currentRank = "Bạch kim", description = "" });
        Assert.Equal(HttpStatusCode.BadRequest, noIgn.StatusCode);
        await (await f.PutAsJsonAsync($"/api/profiles/{fId}/games/7", new { inGameName = "TienVe" + U() })).OkJsonAsync();
        await (await f.PostAsJsonAsync("/api/Recruitment/lft",
            new { gameId = 7, preferredRole = "Tiền vệ", currentRank = "Bạch kim", description = "Tìm đội thi đấu cuối tuần." })).OkJsonAsync();
        Assert.Contains("Tìm đội thi đấu cuối tuần.", System.Text.RegularExpressions.Regex.Unescape((await (await api.Anonymous().GetAsync("/api/Recruitment/board?postType=LFT&gameId=7&pageSize=50")).OkJsonAsync()).GetRawText()));

        Assert.Equal(HttpStatusCode.Unauthorized, (await api.Anonymous().PostAsJsonAsync("/api/Recruitment/apply", new { postId, message = "Khách" })).StatusCode);
        await (await f.PostAsJsonAsync("/api/Recruitment/apply", new { postId, message = "Em chơi tiền đạo 3 năm." })).OkJsonAsync();
        Assert.Contains(tag, (await (await f.GetAsync("/api/Recruitment/my-applications")).OkJsonAsync()).GetRawText());
        await (await cap.PostAsJsonAsync($"/api/Recruitment/applications/{await MemberRowId(teamId, fId)}/review", new { isAccepted = true })).OkJsonAsync();
        Assert.Equal("ACTIVE", await MemberStatus(teamId, fId));

        var (g, gId, _) = await TeamApiTests.NewPlayerAsync(api, "lg");
        await (await cap.PostAsJsonAsync("/api/Recruitment/lfp", new { teamId, requiredRole = "Thủ môn", requiredRank = "Vàng", description = "" })).OkJsonAsync();
        var post2 = await TestDb.ScalarAsync<int>("SELECT RecruitmentPostID FROM RecruitmentPost WHERE TeamID=@t AND Status='OPEN' ORDER BY RecruitmentPostID DESC LIMIT 1", ("@t", teamId));
        await (await g.PostAsJsonAsync("/api/Recruitment/apply", new { postId = post2, message = "Ứng tuyển thủ môn." })).OkJsonAsync();
        await (await cap.PostAsync($"/api/teams/{teamId}/members/{gId}/reject", null)).OkJsonAsync();
        Assert.Equal("REJECTED", await MemberStatus(teamId, gId));

        var (h, hId, _) = await TeamApiTests.NewPlayerAsync(api, "lh");
        await (await h.PostAsJsonAsync("/api/Recruitment/apply", new { postId = post2, message = "Ứng tuyển rồi rút." })).OkJsonAsync();
        await (await h.PostAsync($"/api/Recruitment/applications/{await MemberRowId(teamId, hId)}/withdraw", null)).OkJsonAsync();
        Assert.NotEqual("PENDING", await MemberStatus(teamId, hId));

        var (k, kId, _) = await TeamApiTests.NewPlayerAsync(api, "lk");
        await (await k.PostAsJsonAsync("/api/Recruitment/apply", new { postId = post2, message = "Ứng tuyển dự bị." })).OkJsonAsync();
        await (await cap.PostAsync($"/api/teams/{teamId}/members/{kId}/approve", null)).OkJsonAsync();
        Assert.Equal("ACTIVE", await MemberStatus(teamId, kId));

        var (i, iId, _) = await TeamApiTests.NewPlayerAsync(api, "li");
        var (cap2, _, _) = await TeamApiTests.NewPlayerAsync(api, "lcap2");
        var team2 = await CreateTeam(cap2, "M" + U());
        await (await cap2.PostAsJsonAsync("/api/Recruitment/invite", new { teamId = team2, playerAccountId = iId, message = "Mời bạn vào đội." })).OkJsonAsync();
        Assert.Equal("PENDING", await MemberStatus(team2, iId));
        await (await i.PostAsync($"/api/teams/invitations/{await MemberRowId(team2, iId)}/decline", null)).OkJsonAsync();
        Assert.Equal("REJECTED", await MemberStatus(team2, iId));
    }
}
