using System.Net.Http.Json;
using ETOMS_API.Tests.Integration.Infrastructure;
using Xunit.Abstractions;

namespace ETOMS_API.Tests.Integration;

[Collection(ApiCollection.Name)]
public class StageTransitionTests(ApiFixture api, ITestOutputHelper output)
{
    [LocalDbFact]
    public async Task Hybrid_GroupStandings_ThenStageTransitionCreatesKnockout()
    {
        var org = await api.As(Scenario.Organizer);
        var tid = await Scenario.CreatePublishedAsync(org, $"Giải Kiểm Thử Vòng bảng {DateTime.UtcNow:HHmmssfff}",
            maxTeams: 4, format: "HYBRID", groupCount: 2, advancePerGroup: 1);
        await Scenario.OpenRegistrationAsync(tid);
        foreach (var c in Scenario.FcCaptains.Take(4)) await Scenario.RegisterAndApproveAsync(api, org, tid, c);
        await Scenario.CloseRegistrationAsync(tid);
        await (await org.PostAsJsonAsync($"/api/tournaments/{tid}/bracket/generate", new { seedingMethod = "RANDOM_DRAW" })).OkJsonAsync();
        await (await org.PostAsync($"/api/tournaments/{tid}/bracket/lock", null)).OkJsonAsync();
        var groupMatches = await TestDb.ScalarAsync<long>(@"SELECT COUNT(*) FROM `Match` m JOIN BracketNode n ON n.BracketNodeID=m.BracketNodeID
            WHERE m.TournamentID=@t AND n.StageType='GROUP'", ("@t", tid));
        Assert.Equal(2L, groupMatches);

        var before = (await (await org.GetAsync($"/api/tournaments/{tid}/stage-transition")).OkJsonAsync()).Data();
        output.WriteLine("before: " + before.GetRawText()[..Math.Min(300, before.GetRawText().Length)]);

        await TestDb.ExecAsync(@"UPDATE Tournament SET RegCloseAt = UTC_TIMESTAMP() - INTERVAL 10 MINUTE, StartAt = UTC_TIMESTAMP() - INTERVAL 5 MINUTE WHERE TournamentID=@t", ("@t", tid));
        await TestDb.ExecAsync(@"UPDATE `Match` SET ScheduledAt = UTC_TIMESTAMP() - INTERVAL 3 MINUTE, CheckInOpenAt = UTC_TIMESTAMP() - INTERVAL 20 MINUTE,
            ReportDeadlineAt = UTC_TIMESTAMP() + INTERVAL 2 HOUR WHERE TournamentID=@t", ("@t", tid));
        if (await TestDb.ScalarAsync<string>("SELECT Status FROM Tournament WHERE TournamentID=@t", ("@t", tid)) != "ONGOING")
            await (await org.PostAsync($"/api/tournaments/{tid}/lifecycle/start", null)).OkJsonAsync();

        for (var i = 0; i < 2; i++)
        {
            var row = (await TestDb.ScalarAsync<string>(@"SELECT CONCAT(m.MatchID, ',', m.TeamAID, ',', m.TeamBID) FROM `Match` m JOIN BracketNode n ON n.BracketNodeID=m.BracketNodeID
                WHERE m.TournamentID=@t AND n.StageType='GROUP' ORDER BY m.MatchID LIMIT 1 OFFSET " + i, ("@t", tid)))!.Split(',').Select(int.Parse).ToArray();
            await (await (await api.As(await Scenario.CaptainEmailAsync(row[1]))).PostAsync($"/api/matches/{row[0]}/result/submission", Scenario.Report(1, 0))).OkJsonAsync();
            await (await (await api.As(await Scenario.CaptainEmailAsync(row[2]))).PostAsync($"/api/matches/{row[0]}/result/submission", Scenario.Report(0, 1))).OkJsonAsync();
        }

        var standings = await (await api.Anonymous().GetAsync($"/api/tournaments/{tid}/standings")).OkJsonAsync();
        Assert.Contains("\"points\":3", standings.GetRawText());

        var preview = (await (await org.PostAsJsonAsync($"/api/tournaments/{tid}/stage-transition/preview", new { decisions = Array.Empty<object>() })).OkJsonAsync()).Data();
        output.WriteLine("preview: " + preview.GetRawText()[..Math.Min(300, preview.GetRawText().Length)]);
        var koBefore = await TestDb.ScalarAsync<long>(@"SELECT COUNT(*) FROM `Match` m JOIN BracketNode n ON n.BracketNodeID=m.BracketNodeID
            WHERE m.TournamentID=@t AND n.StageType='KNOCKOUT' AND m.TeamAID IS NOT NULL AND m.TeamBID IS NOT NULL", ("@t", tid));
        await (await org.PostAsJsonAsync($"/api/tournaments/{tid}/stage-transition", new { decisions = Array.Empty<object>() })).OkJsonAsync();
        var koAfter = await TestDb.ScalarAsync<long>(@"SELECT COUNT(*) FROM `Match` m JOIN BracketNode n ON n.BracketNodeID=m.BracketNodeID
            WHERE m.TournamentID=@t AND n.StageType='KNOCKOUT' AND m.TeamAID IS NOT NULL AND m.TeamBID IS NOT NULL", ("@t", tid));
        Assert.True(koAfter > koBefore, $"knockout matches with both teams: before {koBefore}, after {koAfter}");
        // Report 3, E1: running the transition again finds nothing to do and creates no duplicate knockout matches.
        await org.PostAsJsonAsync($"/api/tournaments/{tid}/stage-transition", new { decisions = Array.Empty<object>() });
        Assert.Equal(koAfter, await TestDb.ScalarAsync<long>(@"SELECT COUNT(*) FROM `Match` m JOIN BracketNode n ON n.BracketNodeID=m.BracketNodeID
            WHERE m.TournamentID=@t AND n.StageType='KNOCKOUT' AND m.TeamAID IS NOT NULL AND m.TeamBID IS NOT NULL", ("@t", tid)));
    }

    [LocalDbFact]
    public async Task ThirdPlace_StatusAvailableForKnockoutWithThirdPlaceMatch()
    {
        var org = await api.As(Scenario.Organizer);
        var tid = await Scenario.CreatePublishedAsync(org, $"Giải Kiểm Thử Hạng Ba {DateTime.UtcNow:HHmmssfff}", thirdPlace: true);
        var dto = (await (await org.GetAsync($"/api/tournaments/{tid}/third-place")).OkJsonAsync()).Data();
        Assert.NotEqual(System.Text.Json.JsonValueKind.Undefined, dto.ValueKind);
        output.WriteLine(dto.GetRawText());
    }
}
