using System.Net;
using System.Net.Http.Json;
using ETOMS_API.Tests.Integration.Infrastructure;

namespace ETOMS_API.Tests.Integration;

// Góp ý 25/11: hủy trận = xử thua cả hai đội; đội trưởng điểm danh được cả khi trận chưa xếp giờ.
[Collection(ApiCollection.Name)]
public class MatchCancelTests(ApiFixture api)
{
    private static string Name(string what) => $"Giải Kiểm Thử {what} {DateTime.UtcNow:HHmmssfff}";
    private static Task<string?> Status(int matchId) => TestDb.ScalarAsync<string>("SELECT Status FROM `Match` WHERE MatchID=@m", ("@m", matchId));
    private static Task<int?> Winner(int matchId) => TestDb.ScalarAsync<int?>("SELECT WinnerTeamID FROM `Match` WHERE MatchID=@m", ("@m", matchId));

    private async Task Report(int matchId, int winner, int loser)
    {
        await (await (await api.As(await Scenario.CaptainEmailAsync(winner))).PostAsync($"/api/matches/{matchId}/result/submission", Scenario.Report(1, 0))).OkJsonAsync();
        await (await (await api.As(await Scenario.CaptainEmailAsync(loser))).PostAsync($"/api/matches/{matchId}/result/submission", Scenario.Report(0, 1))).OkJsonAsync();
    }

    private static async Task<List<int[]>> SemisAsync(int tid) =>
        (await TestDb.ScalarAsync<string>(@"SELECT GROUP_CONCAT(CONCAT(MatchID,':',TeamAID,':',TeamBID) ORDER BY MatchID) FROM `Match`
            WHERE TournamentID=@t AND TeamAID IS NOT NULL AND TeamBID IS NOT NULL", ("@t", tid)))!
            .Split(',').Select(s => s.Split(':').Select(int.Parse).ToArray()).ToList();

    private static Task<int> OtherMatchAsync(int tid, int m1, int m2) =>
        TestDb.ScalarAsync<int>("SELECT MatchID FROM `Match` WHERE TournamentID=@t AND MatchID NOT IN (@a,@b) ORDER BY MatchID LIMIT 1", ("@t", tid), ("@a", m1), ("@b", m2));

    [LocalDbFact]
    public async Task CancelMatch_BothTeamsLose_TheOtherFinalistWinsByWalkoverWhenItArrives()
    {
        var tid = await Scenario.CreateOngoingAsync(api, Name("Hủy trận chờ"),
            Scenario.FcCaptains[0], Scenario.FcCaptains[1], Scenario.FcCaptains[2], Scenario.FcCaptains[3]);
        var semis = await SemisAsync(tid);
        var (m1, a1, b1) = (semis[0][0], semis[0][1], semis[0][2]);
        var (m2, a2, b2) = (semis[1][0], semis[1][1], semis[1][2]);
        var final = await OtherMatchAsync(tid, m1, m2);
        var org = await api.As(Scenario.Organizer);
        var capA1 = await api.As(await Scenario.CaptainEmailAsync(a1));

        Assert.Equal(HttpStatusCode.Forbidden, (await capA1.PostAsJsonAsync($"/api/matches/{m1}/ops/cancel", new { reason = "Đội tự hủy trận" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await org.PostAsJsonAsync($"/api/matches/{m1}/ops/cancel", new { reason = "" })).StatusCode);
        await (await org.PostAsJsonAsync($"/api/matches/{m1}/ops/cancel", new { reason = "Cả hai đội dàn xếp kết quả, có bằng chứng tin nhắn." })).OkJsonAsync();

        Assert.Equal("CANCELLED", await Status(m1));
        Assert.Equal("WALKOVER", await TestDb.ScalarAsync<string>("SELECT ResultSource FROM `Match` WHERE MatchID=@m", ("@m", m1)));
        Assert.Null(await Winner(m1));
        Assert.True((await (await capA1.GetAsync($"/api/matches/{m1}/ops")).OkJsonAsync()).GetProperty("doubleLoss").GetBoolean());
        foreach (var team in new[] { a1, b1 })
            Assert.True(await TestDb.ScalarAsync<long>(@"SELECT COUNT(*) FROM Notification n JOIN Team t ON t.CaptainAccountID=n.AccountID
                WHERE t.TeamID=@x AND n.Title='Trận đấu bị hủy, cả hai đội bị xử thua'", ("@x", team)) >= 1);
        // Không thể hủy lần nữa / đấu tiếp trận đã hủy.
        Assert.False((await org.PostAsJsonAsync($"/api/matches/{m1}/ops/cancel", new { reason = "Hủy lần hai cho chắc." })).IsSuccessStatusCode);

        // Chung kết chưa có ai từ nhánh m1; đội thắng bán kết 2 lên là thắng trắng luôn và vô địch.
        Assert.Equal(0L, await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM `Match` WHERE MatchID=@m AND (TeamAID IN (@a,@b) OR TeamBID IN (@a,@b))", ("@m", final), ("@a", a1), ("@b", b1)));
        await Report(m2, a2, b2);
        Assert.Equal("WALKOVER", await Status(final));
        Assert.Equal(a2, await Winner(final));
    }

    [LocalDbFact]
    public async Task CancelMatch_WhenTheOtherFinalistIsAlreadyThere_ItWinsByWalkoverAtOnce()
    {
        var tid = await Scenario.CreateOngoingAsync(api, Name("Hủy trận ngay"),
            Scenario.FcCaptains[4], Scenario.FcCaptains[5], Scenario.FcCaptains[6], Scenario.FcCaptains[7]);
        var semis = await SemisAsync(tid);
        var (m1, a1, b1) = (semis[0][0], semis[0][1], semis[0][2]);
        var (m2, a2, b2) = (semis[1][0], semis[1][1], semis[1][2]);
        var final = await OtherMatchAsync(tid, m1, m2);
        var org = await api.As(Scenario.Organizer);

        await Report(m1, a1, b1);
        Assert.Equal(1L, await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM `Match` WHERE MatchID=@m AND (TeamAID=@x OR TeamBID=@x)", ("@m", final), ("@x", a1)));
        await (await org.PostAsJsonAsync($"/api/matches/{m2}/ops/cancel", new { reason = "Cả hai đội vắng mặt không lý do." })).OkJsonAsync();

        Assert.Equal("CANCELLED", await Status(m2));
        Assert.Equal("WALKOVER", await Status(final));
        Assert.Equal(a1, await Winner(final));
        Assert.True(await TestDb.ScalarAsync<long>(@"SELECT COUNT(*) FROM Notification n JOIN Team t ON t.CaptainAccountID=n.AccountID
            WHERE t.TeamID=@x AND n.Title='Đội bạn thắng trắng' AND n.LinkUrl=@l", ("@x", a1), ("@l", "/match/detail.html?id=" + final)) >= 1);
        Assert.True(b2 > 0);
    }

    [LocalDbFact]
    public async Task Captain_CanCheckIn_WhenTheMatchHasNoScheduledTime()
    {
        var tid = await Scenario.CreateOngoingAsync(api, Name("Điểm danh chưa xếp giờ"), Scenario.FcCaptains[0], Scenario.FcCaptains[1]);
        var (matchId, teamA, teamB) = await Scenario.FirstPlayableMatchAsync(tid);
        await TestDb.ExecAsync("UPDATE `Match` SET ScheduledAt = NULL, CheckInOpenAt = NULL, TeamACheckedInAt = NULL, TeamBCheckedInAt = NULL, Status='PENDING' WHERE MatchID=@m", ("@m", matchId));
        var capA = await api.As(await Scenario.CaptainEmailAsync(teamA));
        var capB = await api.As(await Scenario.CaptainEmailAsync(teamB));

        await (await capA.PostAsync($"/api/matches/{matchId}/ops/self-checkin", null)).OkJsonAsync();
        Assert.False((await capA.PostAsync($"/api/matches/{matchId}/ops/self-checkin", null)).IsSuccessStatusCode);   // không điểm danh hai lần
        await (await capB.PostAsync($"/api/matches/{matchId}/ops/self-checkin", null)).OkJsonAsync();
        Assert.Equal("READY", await Status(matchId));
        Assert.True(tid > 0);
    }
}
