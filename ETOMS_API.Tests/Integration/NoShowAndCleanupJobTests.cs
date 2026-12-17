using System.Net.Http.Json;
using ETOMS_API.Services.Impl;
using ETOMS_API.Services.Interface;
using ETOMS_API.Tests.Integration.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace ETOMS_API.Tests.Integration;

// Round 3: the two Non-UI functions of Report 3 §3.1.4 that round 2 found missing.
// NUI-MAT-02 (mark no-show and award walkover at the check-in deadline) and NUI-ADM-01 (clean up expired data).
[Collection(ApiCollection.Name)]
public class NoShowAndCleanupJobTests(ApiFixture api)
{
    private static string Name(string what) => $"Giải Kiểm Thử Job {what} {DateTime.UtcNow:HHmmssfff}";
    private static Task<string?> MatchStatus(int matchId) => TestDb.ScalarAsync<string>("SELECT Status FROM `Match` WHERE MatchID=@m", ("@m", matchId));

    private async Task<T> Run<T>(Func<IServiceProvider, Task<T>> job)
    {
        using var scope = api.Factory!.Services.CreateScope();
        return await job(scope.ServiceProvider);
    }

    [LocalDbFact]
    public async Task NoShowJob_OnlyOneTeamCheckedIn_AwardsWalkover_BothAbsentLeftToOrganizer()
    {
        var tid = await Scenario.CreateOngoingAsync(api, Name("Vắng mặt"),
            Scenario.FcCaptains[0], Scenario.FcCaptains[1], Scenario.FcCaptains[2], Scenario.FcCaptains[3]);
        var pairs = (await TestDb.ScalarAsync<string>(@"SELECT GROUP_CONCAT(CONCAT(MatchID,':',TeamAID,':',TeamBID) ORDER BY MatchID) FROM `Match`
            WHERE TournamentID=@t AND TeamAID IS NOT NULL AND TeamBID IS NOT NULL", ("@t", tid)))!
            .Split(',').Select(s => s.Split(':').Select(int.Parse).ToArray()).ToList();
        var (m1, a1, b1) = (pairs[0][0], pairs[0][1], pairs[0][2]);
        var m2 = pairs[1][0];

        // Team A of match 1 checks in inside the window; team B never does. Match 2: nobody checks in.
        await TestDb.ExecAsync(@"UPDATE `Match` SET ScheduledAt = UTC_TIMESTAMP() + INTERVAL 5 MINUTE, CheckInOpenAt = UTC_TIMESTAMP() - INTERVAL 10 MINUTE WHERE MatchID=@m", ("@m", m1));
        await (await (await api.As(await Scenario.CaptainEmailAsync(a1))).PostAsync($"/api/matches/{m1}/ops/self-checkin", null)).OkJsonAsync();

        // Before the deadline nothing happens.
        await Run(sp => sp.GetRequiredService<IMatchOpsService>().ProcessNoShowsAsync(DateTime.UtcNow));
        Assert.Equal("PENDING", await MatchStatus(m1));

        // Time travel: kick-off (= end of the check-in window) has passed.
        await TestDb.ExecAsync("UPDATE `Match` SET ScheduledAt = UTC_TIMESTAMP() - INTERVAL 1 MINUTE WHERE MatchID=@m", ("@m", m1));
        Assert.True(await Run(sp => sp.GetRequiredService<IMatchOpsService>().ProcessNoShowsAsync(DateTime.UtcNow)) >= 1);
        Assert.Equal("WALKOVER", await MatchStatus(m1));
        Assert.Equal(a1, await TestDb.ScalarAsync<int>("SELECT WinnerTeamID FROM `Match` WHERE MatchID=@m", ("@m", m1)));
        var after = await TestDb.ScalarAsync<string>("SELECT AfterValue FROM AuditLog WHERE ActionType='WALKOVER' AND ObjectID=@m AND ActorAccountID IS NULL", ("@m", m1));
        Assert.Contains($"NoShowTeamId={b1}", after);
        Assert.Contains("Cause=NO_SHOW", after);
        Assert.True(await TestDb.ScalarAsync<long>(@"SELECT COUNT(*) FROM Notification n JOIN Team t ON t.CaptainAccountID=n.AccountID
            WHERE t.TeamID=@b AND n.Title='Đội bạn bị xử thua vì vắng mặt'", ("@b", b1)) >= 1);
        // Winner advanced to the final.
        Assert.Equal(1L, await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM `Match` WHERE TournamentID=@t AND MatchID NOT IN (@m1,@m2) AND (TeamAID=@a OR TeamBID=@a)",
            ("@t", tid), ("@m1", m1), ("@m2", m2), ("@a", a1)));

        // Both absent: left to the organizer (UC-23 A1), even though kick-off has passed.
        Assert.Equal("PENDING", await MatchStatus(m2));

        // The organizer can override the automatic decision with a recorded reason (MF-08) through "Hủy & đấu lại" (UC-26).
        var org = await api.As(Scenario.Organizer);
        await (await org.PostAsJsonAsync($"/api/matches/{m1}/ops/rematch", new { reason = "Đội B có minh chứng lỗi máy chủ khi điểm danh." })).OkJsonAsync();
        Assert.Equal("PENDING", await MatchStatus(m1));
    }

    [LocalDbFact]
    public async Task CleanupJob_RemovesInviteCodesAndTokensExpiredForMoreThanSevenDays()
    {
        var (captain, captainId, _) = await TeamApiTests.NewPlayerAsync(api, "clean");
        var tag = "C" + Guid.NewGuid().ToString("N")[..5].ToUpperInvariant();
        var teamId = await TeamApiTests.CreateTeamAsync(captain, "Đội Dọn Dữ Liệu " + tag, tag);
        var code = (await (await captain.PostAsJsonAsync($"/api/teams/{teamId}/invite", new { expiresHours = 1 })).OkJsonAsync()).Data().GetString();
        Assert.False(string.IsNullOrEmpty(code));

        // Recently expired: kept (the user still sees "expired"). Expired 8 days ago: removed.
        await TestDb.ExecAsync("UPDATE Team SET InviteExpiresAt = UTC_TIMESTAMP() - INTERVAL 1 DAY WHERE TeamID=@t", ("@t", teamId));
        await Run(sp => sp.GetRequiredService<DataCleanupService>().RunAsync(DateTime.UtcNow));
        Assert.Equal(code, await TestDb.ScalarAsync<string>("SELECT InviteCode FROM Team WHERE TeamID=@t", ("@t", teamId)));

        await TestDb.ExecAsync("UPDATE Team SET InviteExpiresAt = UTC_TIMESTAMP() - INTERVAL 8 DAY WHERE TeamID=@t", ("@t", teamId));
        var tokens = await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM AuthToken WHERE AccountID=@a", ("@a", captainId));
        Assert.True(tokens >= 1);   // the refresh token of the sign-in
        await TestDb.ExecAsync("UPDATE AuthToken SET ExpiresAt = UTC_TIMESTAMP() - INTERVAL 8 DAY WHERE AccountID=@a", ("@a", captainId));

        var (invites, removed) = await Run(sp => sp.GetRequiredService<DataCleanupService>().RunAsync(DateTime.UtcNow));
        Assert.True(invites >= 1);
        Assert.True(removed >= tokens);
        Assert.Null(await TestDb.ScalarAsync<string>("SELECT InviteCode FROM Team WHERE TeamID=@t", ("@t", teamId)));
        Assert.Equal(0L, await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM AuthToken WHERE AccountID=@a", ("@a", captainId)));
    }
}
