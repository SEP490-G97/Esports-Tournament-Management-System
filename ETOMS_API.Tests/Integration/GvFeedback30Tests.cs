using System.Net;
using System.Net.Http.Json;
using ETOMS_API.Tests.Integration.Infrastructure;

namespace ETOMS_API.Tests.Integration;

// Góp ý GVHD 30/11: chia cặp theo Elo / bậc hạng, đổi cặp vòng loại trực tiếp sau khi khóa, báo cáo & phân xử theo từng ván.
[Collection(ApiCollection.Name)]
public class GvFeedback30Tests(ApiFixture api)
{
    private static string Name(string what) => $"Giải Kiểm Thử {what} {DateTime.UtcNow:HHmmssfff}";

    private static MultipartFormDataContent Games(string winners)
    {
        var form = Json.Form(("MyScore", "0"), ("OpponentScore", "0"), ("GameWinners", winners));
        var file = new ByteArrayContent(Scenario.EvidencePng);
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png");
        form.Add(file, "evidenceFiles", "ket-qua.png");
        return form;
    }

    private async Task<(int MatchId, HttpClient CapA, HttpClient CapB)> Bo3MatchAsync(string what)
    {
        var tid = await Scenario.CreateOngoingAsync(api, Name(what), Scenario.FcCaptains[4], Scenario.FcCaptains[5]);
        var (matchId, teamA, teamB) = await Scenario.FirstPlayableMatchAsync(tid);
        await TestDb.ExecAsync("UPDATE `Match` SET BestOf=3 WHERE MatchID=@m", ("@m", matchId));
        return (matchId, await api.As(await Scenario.CaptainEmailAsync(teamA)), await api.As(await Scenario.CaptainEmailAsync(teamB)));
    }

    [LocalDbFact]
    public async Task PerGame_AgreedReports_VerifyAndRecordEachGame()
    {
        var (matchId, capA, capB) = await Bo3MatchAsync("Từng ván khớp");
        Assert.Equal(HttpStatusCode.BadRequest, (await capA.PostAsync($"/api/matches/{matchId}/result/submission", Games("M,M,M"))).StatusCode);   // sai luật Bo3
        await (await capA.PostAsync($"/api/matches/{matchId}/result/submission", Games("M,O,M"))).OkJsonAsync();
        await (await capB.PostAsync($"/api/matches/{matchId}/result/submission", Games("O,M,O"))).OkJsonAsync();
        Assert.Equal("VERIFIED", await TestDb.ScalarAsync<string>("SELECT Status FROM `Match` WHERE MatchID=@m", ("@m", matchId)));
        Assert.Equal(2, await TestDb.ScalarAsync<int>("SELECT ScoreA FROM `Match` WHERE MatchID=@m", ("@m", matchId)));
        Assert.Equal(1, await TestDb.ScalarAsync<int>("SELECT ScoreB FROM `Match` WHERE MatchID=@m", ("@m", matchId)));
        Assert.Equal(3, await TestDb.ScalarAsync<int>("SELECT COUNT(*) FROM MatchGame WHERE MatchID=@m AND WinnerTeamID IS NOT NULL", ("@m", matchId)));
    }

    [LocalDbFact]
    public async Task PerGame_Conflict_RulingOnlyOnConflictingGames_SystemCountsScore()
    {
        var (matchId, capA, capB) = await Bo3MatchAsync("Từng ván lệch");
        await (await capA.PostAsync($"/api/matches/{matchId}/result/submission", Games("M,M"))).OkJsonAsync();       // A: A,A
        await (await capB.PostAsync($"/api/matches/{matchId}/result/submission", Games("M,O,O"))).OkJsonAsync();     // B: B,A,A
        Assert.Equal("DISPUTED", await TestDb.ScalarAsync<string>("SELECT Status FROM `Match` WHERE MatchID=@m", ("@m", matchId)));
        var disputeId = await TestDb.ScalarAsync<int>("SELECT DisputeID FROM Dispute WHERE MatchID=@m ORDER BY DisputeID DESC LIMIT 1", ("@m", matchId));
        var org = await api.As(Scenario.Organizer);

        var detail = await (await org.GetAsync($"/api/disputes/{disputeId}")).OkJsonAsync();
        var raw = detail.GetRawText();
        Assert.Contains("\"games\"", raw);
        Assert.Contains("\"agreed\":true", raw);    // ván 2 hai đội cùng khai A thắng

        var changeAgreed = await org.PostAsJsonAsync($"/api/disputes/{disputeId}/force-update", new { scoreA = 0, scoreB = 0, gameWinners = "B,B,A", reason = "Đổi cả ván đã khớp — phải bị chặn." });
        Assert.Equal(HttpStatusCode.BadRequest, changeAgreed.StatusCode);
        await (await org.PostAsJsonAsync($"/api/disputes/{disputeId}/force-update", new { scoreA = 0, scoreB = 0, gameWinners = "B,A,A", reason = "Xem minh chứng: ván 1 đội B thắng, ván 3 đội A thắng." })).OkJsonAsync();
        Assert.Equal("VERIFIED", await TestDb.ScalarAsync<string>("SELECT Status FROM `Match` WHERE MatchID=@m", ("@m", matchId)));
        Assert.Equal(2, await TestDb.ScalarAsync<int>("SELECT ScoreA FROM `Match` WHERE MatchID=@m", ("@m", matchId)));   // hệ thống đếm 2-1
        Assert.Equal(1, await TestDb.ScalarAsync<int>("SELECT ScoreB FROM `Match` WHERE MatchID=@m", ("@m", matchId)));
    }

    [LocalDbFact]
    // 14/12 (TH5 của nhóm, thay cho góp ý 30/11 "hệ thống tự giải quyết"): hai đội báo lệch nhau, một đội khớp trọng tài
    // → MỞ tranh chấp, không tự xác nhận theo trọng tài nữa.
    public async Task PerGame_ConflictButLiveRecordComplete_DisputeOpened()
    {
        var (matchId, capA, capB) = await Bo3MatchAsync("Từng ván trực tiếp");
        var teamA = await TestDb.ScalarAsync<int>("SELECT TeamAID FROM `Match` WHERE MatchID=@m", ("@m", matchId));
        var teamB = await TestDb.ScalarAsync<int>("SELECT TeamBID FROM `Match` WHERE MatchID=@m", ("@m", matchId));
        await TestDb.ExecAsync("INSERT INTO MatchGame (MatchID, GameNo, WinnerTeamID) VALUES (@m,1,@b),(@m,2,@b)", ("@m", matchId), ("@b", teamB));
        await (await capA.PostAsync($"/api/matches/{matchId}/result/submission", Games("M,M"))).OkJsonAsync();       // A khai A thắng — lệch trọng tài
        await (await capB.PostAsync($"/api/matches/{matchId}/result/submission", Games("M,M"))).OkJsonAsync();       // B khai B thắng — khớp trọng tài
        Assert.Equal("DISPUTED", await TestDb.ScalarAsync<string>("SELECT Status FROM `Match` WHERE MatchID=@m", ("@m", matchId)));
        Assert.Equal(1, await TestDb.ScalarAsync<int>("SELECT COUNT(*) FROM Dispute WHERE MatchID=@m AND OpenReason='CONFLICTING_REPORT'", ("@m", matchId)));
        Assert.NotEqual(teamA, teamB);
    }

    [LocalDbFact]
    public async Task Seeding_EloAndTierDraw()
    {
        await Scenario.CleanupPreviousRunsAsync();
        var org = await api.As(Scenario.Organizer);
        var tid = await Scenario.CreatePublishedAsync(org, Name("Bốc theo bậc"), maxTeams: 4);
        await Scenario.OpenRegistrationAsync(tid);
        foreach (var c in Scenario.FcCaptains.Take(4)) await Scenario.RegisterAndApproveAsync(api, org, tid, c);
        await Scenario.CloseRegistrationAsync(tid);

        var teams = (await (await org.GetAsync($"/api/tournaments/{tid}/bracket/approved-teams")).OkJsonAsync()).GetRawText();
        Assert.Contains("\"elo\"", teams);
        Assert.Contains("Kim cương", teams);

        await (await org.PostAsJsonAsync($"/api/tournaments/{tid}/bracket/generate", new { seedingMethod = "TIER_DRAW" })).OkJsonAsync();
        Assert.Equal("RANDOM_DRAW", await TestDb.ScalarAsync<string>("SELECT SeedingMethod FROM BracketNode WHERE TournamentID=@t LIMIT 1", ("@t", tid)));
        await (await org.PostAsJsonAsync($"/api/tournaments/{tid}/bracket/generate", new { seedingMethod = "BY_ELO" })).OkJsonAsync();
        Assert.Equal("BY_RANKING", await TestDb.ScalarAsync<string>("SELECT SeedingMethod FROM BracketNode WHERE TournamentID=@t LIMIT 1", ("@t", tid)));
    }

    [LocalDbFact]
    public async Task KnockoutSwap_AfterLock_SwapsTeamsBetweenTwoUpcomingMatchesOfTheSameRound()
    {
        var tid = await Scenario.CreateOngoingAsync(api, Name("Đổi cặp"), Scenario.FcCaptains.Take(4).ToArray());
        var org = await api.As(Scenario.Organizer);
        var rows = (await TestDb.ScalarAsync<string>(@"SELECT GROUP_CONCAT(CONCAT(m.MatchID,':',m.TeamAID,':',m.TeamBID) ORDER BY m.MatchID SEPARATOR ';')
            FROM `Match` m JOIN BracketNode n ON n.BracketNodeID=m.BracketNodeID
            WHERE m.TournamentID=@t AND n.RoundNo=1 AND m.TeamAID IS NOT NULL AND m.TeamBID IS NOT NULL", ("@t", tid)))!
            .Split(';').Select(r => r.Split(':').Select(int.Parse).ToArray()).ToArray();
        Assert.True(rows.Length >= 2);
        int m1 = rows[0][0], a1 = rows[0][1], m2 = rows[1][0], a2 = rows[1][1];
        await (await org.PostAsJsonAsync($"/api/tournaments/{tid}/bracket/swap", new { teamAId = a1, teamBId = a2 })).OkJsonAsync();
        Assert.Equal(a2, await TestDb.ScalarAsync<int>("SELECT TeamAID FROM `Match` WHERE MatchID=@m", ("@m", m1)));
        Assert.Equal(a1, await TestDb.ScalarAsync<int>("SELECT TeamAID FROM `Match` WHERE MatchID=@m", ("@m", m2)));

        // Trận đã điểm danh thì không đổi được nữa.
        await TestDb.ExecAsync("UPDATE `Match` SET TeamACheckedInAt=UTC_TIMESTAMP() WHERE MatchID=@m", ("@m", m1));
        Assert.False((await org.PostAsJsonAsync($"/api/tournaments/{tid}/bracket/swap", new { teamAId = a2, teamBId = a1 })).IsSuccessStatusCode);
    }
}
