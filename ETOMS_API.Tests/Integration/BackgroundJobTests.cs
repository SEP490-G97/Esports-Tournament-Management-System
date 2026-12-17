using System.Net.Http.Json;
using ETOMS_API.Services.Impl;
using ETOMS_API.Services.Interface;
using ETOMS_API.Tests.Integration.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace ETOMS_API.Tests.Integration;

// Each hosted worker only wakes up on a timer and calls one service method. These tests call exactly that
// method on real data (instead of waiting for the timer) and check the effect in the database.
[Collection(ApiCollection.Name)]
public class BackgroundJobTests(ApiFixture api)
{
    private static string Name(string what) => $"Giải Kiểm Thử Job {what} {DateTime.UtcNow:HHmmssfff}";

    private async Task<T> Run<T>(Func<IServiceProvider, Task<T>> job)
    {
        using var scope = api.Factory!.Services.CreateScope();
        return await job(scope.ServiceProvider);
    }

    private static Task<string?> MatchStatus(int matchId) => TestDb.ScalarAsync<string>("SELECT Status FROM `Match` WHERE MatchID=@m", ("@m", matchId));

    [LocalDbFact]
    public async Task ReportTimeoutWorker_OneSidedReportAfterDeadline_OpensTimeoutDispute()
    {
        var tid = await Scenario.CreateOngoingAsync(api, Name("Quá hạn báo cáo"), Scenario.FcCaptains[0], Scenario.FcCaptains[1]);
        var (matchId, teamA, _) = await Scenario.FirstPlayableMatchAsync(tid);
        await (await (await api.As(await Scenario.CaptainEmailAsync(teamA))).PostAsync($"/api/matches/{matchId}/result/submission", Scenario.Report(1, 0))).OkJsonAsync();
        await TestDb.ExecAsync("UPDATE `Match` SET ReportDeadlineAt = UTC_TIMESTAMP() - INTERVAL 1 MINUTE WHERE MatchID=@m", ("@m", matchId));

        var now = DateTime.UtcNow;
        var due = await Run(sp => sp.GetRequiredService<IResultService>().GetOverdueReportMatchIdsAsync(now, default));
        Assert.Contains(matchId, due);
        Assert.True(await Run(sp => sp.GetRequiredService<IResultService>().CloseReportWindowAsync(matchId, now, default)));
        Assert.Equal("DISPUTED", await MatchStatus(matchId));
        Assert.Equal("REPORT_TIMEOUT", await TestDb.ScalarAsync<string>("SELECT OpenReason FROM Dispute WHERE MatchID=@m ORDER BY DisputeID DESC LIMIT 1", ("@m", matchId)));
        Assert.False(await Run(sp => sp.GetRequiredService<IResultService>().CloseReportWindowAsync(matchId, now, default)));
    }

    // Góp ý 04/12 — các trường hợp hết hạn báo cáo khi trọng tài đã ghi đủ tỉ số từng ván.
    private async Task<(int MatchId, int TeamA, int TeamB, HttpClient Org)> RefereeScoredBo3Async(string what, int pair)
    {
        var tid = await Scenario.CreateOngoingAsync(api, Name(what), Scenario.FcCaptains[pair], Scenario.FcCaptains[pair + 1]);
        var (matchId, teamA, teamB) = await Scenario.FirstPlayableMatchAsync(tid);
        await TestDb.ExecAsync("UPDATE `Match` SET BestOf=3 WHERE MatchID=@m", ("@m", matchId));
        await Scenario.CheckInBothAsync(api, matchId, teamA, teamB);
        var org = await api.As(Scenario.Organizer);
        await (await org.PutAsJsonAsync($"/api/matches/{matchId}/live/games/1", new { scoreA = 3, scoreB = 1 })).OkJsonAsync();
        await (await org.PutAsJsonAsync($"/api/matches/{matchId}/live/games/2", new { scoreA = 2, scoreB = 0 })).OkJsonAsync();
        return (matchId, teamA, teamB, org);
    }

    private async Task<bool> CloseAfterDeadline(int matchId)
    {
        await TestDb.ExecAsync("UPDATE `Match` SET ReportDeadlineAt = UTC_TIMESTAMP() - INTERVAL 1 MINUTE WHERE MatchID=@m", ("@m", matchId));
        var now = DateTime.UtcNow;
        return await Run(sp => sp.GetRequiredService<IResultService>().CloseReportWindowAsync(matchId, now, default));
    }

    [LocalDbFact]
    public async Task ReportTimeout_NoReports_RefereeScored_VerifiedByReferee()
    {
        var (matchId, teamA, _, _) = await RefereeScoredBo3Async("Không ai nộp", 4);
        Assert.True(await CloseAfterDeadline(matchId));
        Assert.Equal("VERIFIED", await MatchStatus(matchId));
        Assert.Equal("2-0", await TestDb.ScalarAsync<string>("SELECT CONCAT(ScoreA,'-',ScoreB) FROM `Match` WHERE MatchID=@m", ("@m", matchId)));
        Assert.Equal(teamA, await TestDb.ScalarAsync<int>("SELECT WinnerTeamID FROM `Match` WHERE MatchID=@m", ("@m", matchId)));
        Assert.Equal(0L, await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM Dispute WHERE MatchID=@m", ("@m", matchId)));
    }

    [LocalDbFact]
    public async Task ReportTimeout_OneReportMatchesReferee_Verified_AndMissingTeamCannotFlag()
    {
        var (matchId, teamA, teamB, _) = await RefereeScoredBo3Async("Một đội nộp khớp", 6);
        await (await (await api.As(await Scenario.CaptainEmailAsync(teamA))).PostAsync($"/api/matches/{matchId}/result/submission", Scenario.Report(2, 0))).OkJsonAsync();
        Assert.True(await CloseAfterDeadline(matchId));
        Assert.Equal("VERIFIED", await MatchStatus(matchId));

        var capB = await api.As(await Scenario.CaptainEmailAsync(teamB));
        var flag = await capB.PostAsJsonAsync($"/api/matches/{matchId}/result/flag", new { category = "WRONG_SCORE", note = "Đội tôi không đồng ý với tỉ số này, có video kèm theo." });
        Assert.False(flag.IsSuccessStatusCode);
        Assert.Contains("không nộp báo cáo", (await flag.ReadJsonAsync()).GetRawText());
        Assert.Equal("VERIFIED", await MatchStatus(matchId));
    }

    [LocalDbFact]
    public async Task ReportTimeout_OneReportDiffersFromReferee_OpensTimeoutDispute()
    {
        var (matchId, teamA, _, _) = await RefereeScoredBo3Async("Một đội nộp lệch", 2);
        await (await (await api.As(await Scenario.CaptainEmailAsync(teamA))).PostAsync($"/api/matches/{matchId}/result/submission", Scenario.Report(2, 1))).OkJsonAsync();
        Assert.True(await CloseAfterDeadline(matchId));
        Assert.Equal("DISPUTED", await MatchStatus(matchId));
        Assert.Equal("REPORT_TIMEOUT", await TestDb.ScalarAsync<string>("SELECT OpenReason FROM Dispute WHERE MatchID=@m ORDER BY DisputeID DESC LIMIT 1", ("@m", matchId)));
    }

    [LocalDbFact]
    public async Task CheckInReminderWorker_RemindsBothCaptainsOnce()
    {
        var tid = await Scenario.CreateOngoingAsync(api, Name("Nhắc điểm danh"), Scenario.FcCaptains[2], Scenario.FcCaptains[3]);
        var (matchId, teamA, teamB) = await Scenario.FirstPlayableMatchAsync(tid);
        await TestDb.ExecAsync(@"UPDATE `Match` SET Status='PENDING', CheckInOpenAt = UTC_TIMESTAMP() - INTERVAL 5 MINUTE, ScheduledAt = UTC_TIMESTAMP() + INTERVAL 25 MINUTE,
            TeamACheckedInAt = NULL, TeamBCheckedInAt = NULL WHERE MatchID=@m", ("@m", matchId));
        var sql = @"SELECT COUNT(*) FROM Notification n JOIN Team t ON t.CaptainAccountID=n.AccountID
            WHERE t.TeamID IN (@a,@b) AND n.NotificationType='CHECKIN_REMINDER' AND n.LinkUrl LIKE CONCAT('%', @m, '%')";
        await Run(sp => sp.GetRequiredService<CheckInReminderService>().SendDueRemindersAsync(DateTime.UtcNow, default));
        Assert.Equal(2L, await TestDb.ScalarAsync<long>(sql, ("@a", teamA), ("@b", teamB), ("@m", matchId.ToString())));
        await Run(sp => sp.GetRequiredService<CheckInReminderService>().SendDueRemindersAsync(DateTime.UtcNow, default));
        Assert.Equal(2L, await TestDb.ScalarAsync<long>(sql, ("@a", teamA), ("@b", teamB), ("@m", matchId.ToString())));
    }

    [LocalDbFact]
    public async Task LifecycleWorker_StartsAndFinishes_ThenRankingWorkerRecordsPlacements()
    {
        var org = await api.As(Scenario.Organizer);
        var tid = await Scenario.CreatePublishedAsync(org, Name("Vòng đời tự động"));
        await Scenario.OpenRegistrationAsync(tid);
        await Scenario.RegisterAndApproveAsync(api, org, tid, Scenario.FcCaptains[4]);
        await Scenario.RegisterAndApproveAsync(api, org, tid, Scenario.FcCaptains[5]);
        await Scenario.CloseRegistrationAsync(tid);
        await Scenario.FitSlotsToApprovedAsync(tid);
        await (await org.PostAsJsonAsync($"/api/tournaments/{tid}/bracket/generate", new { seedingMethod = "RANDOM_DRAW" })).OkJsonAsync();
        await (await org.PostAsync($"/api/tournaments/{tid}/bracket/lock", null)).OkJsonAsync();
        await TestDb.ExecAsync("UPDATE Tournament SET RegCloseAt = UTC_TIMESTAMP() - INTERVAL 10 MINUTE, StartAt = UTC_TIMESTAMP() - INTERVAL 1 MINUTE WHERE TournamentID=@t", ("@t", tid));

        await Run(sp => sp.GetRequiredService<ITournamentLifecycleService>().RunScheduledAsync(default));
        Assert.Equal("ONGOING", await TestDb.ScalarAsync<string>("SELECT Status FROM Tournament WHERE TournamentID=@t", ("@t", tid)));

        await TestDb.ExecAsync(@"UPDATE `Match` SET ScheduledAt = UTC_TIMESTAMP() - INTERVAL 3 MINUTE, CheckInOpenAt = UTC_TIMESTAMP() - INTERVAL 20 MINUTE,
            ReportDeadlineAt = UTC_TIMESTAMP() + INTERVAL 2 HOUR WHERE TournamentID=@t", ("@t", tid));
        var (matchId, teamA, teamB) = await Scenario.FirstPlayableMatchAsync(tid);
        await (await (await api.As(await Scenario.CaptainEmailAsync(teamA))).PostAsync($"/api/matches/{matchId}/result/submission", Scenario.Report(1, 0))).OkJsonAsync();
        await (await (await api.As(await Scenario.CaptainEmailAsync(teamB))).PostAsync($"/api/matches/{matchId}/result/submission", Scenario.Report(0, 1))).OkJsonAsync();

        await Run(sp => sp.GetRequiredService<ITournamentLifecycleService>().RunScheduledAsync(default));
        Assert.Equal("COMPLETED", await TestDb.ScalarAsync<string>("SELECT Status FROM Tournament WHERE TournamentID=@t", ("@t", tid)));
        Assert.Equal(1, await TestDb.ScalarAsync<int>("SELECT FinalRank FROM Registration WHERE TournamentID=@t AND TeamID=@x", ("@t", tid), ("@x", teamA)));

        await Run(async sp => { await sp.GetRequiredService<IRankingService>().FinalizeCompletedTournamentsAsync(default); return true; });
        Assert.Equal("CHAMPION", await TestDb.ScalarAsync<string>("SELECT FinalPlacement FROM Registration WHERE TournamentID=@t AND TeamID=@x", ("@t", tid), ("@x", teamA)));
        Assert.Equal("RUNNER_UP", await TestDb.ScalarAsync<string>("SELECT FinalPlacement FROM Registration WHERE TournamentID=@t AND TeamID=@x", ("@t", tid), ("@x", teamB)));
    }

    [LocalDbFact]
    public async Task WaitlistWorker_ExpiredOfferPassesToNextTeam()
    {
        var org = await api.As(Scenario.Organizer);
        var tid = await Scenario.CreatePublishedAsync(org, Name("Hết hạn hàng chờ"), maxTeams: 4);
        await Scenario.OpenRegistrationAsync(tid);
        foreach (var c in Scenario.FcCaptains.Take(4)) await Scenario.RegisterAndApproveAsync(api, org, tid, c);
        var w1 = (await (await Scenario.RegisterAsync(await api.As(Scenario.FcCaptains[4]), tid)).OkJsonAsync()).Data().GetProperty("registrationId").GetInt32();
        var w2 = (await (await Scenario.RegisterAsync(await api.As(Scenario.FcCaptains[5]), tid)).OkJsonAsync()).Data().GetProperty("registrationId").GetInt32();
        var leaver = await TestDb.ScalarAsync<int>(@"SELECT r.RegistrationID FROM Registration r JOIN Team t ON t.TeamID=r.TeamID JOIN Account a ON a.AccountID=t.CaptainAccountID
            WHERE r.TournamentID=@t AND a.Email=@e", ("@t", tid), ("@e", Scenario.FcCaptains[3]));
        await (await (await api.As(Scenario.FcCaptains[3])).PostAsync($"/api/registrations/{leaver}/withdraw", null)).OkJsonAsync();
        Assert.NotNull(await TestDb.ScalarAsync<DateTime?>("SELECT WaitlistExpiresAt FROM Registration WHERE RegistrationID=@r", ("@r", w1)));

        await TestDb.ExecAsync("UPDATE Registration SET WaitlistExpiresAt = UTC_TIMESTAMP() - INTERVAL 1 MINUTE WHERE RegistrationID=@r", ("@r", w1));
        await Run(async sp => { await sp.GetRequiredService<ITournamentRegistrationService>().ProcessWaitlistsAsync(default); return true; });
        Assert.Equal("EXPIRED", await TestDb.ScalarAsync<string>("SELECT Status FROM Registration WHERE RegistrationID=@r", ("@r", w1)));
        Assert.NotNull(await TestDb.ScalarAsync<DateTime?>("SELECT WaitlistExpiresAt FROM Registration WHERE RegistrationID=@r", ("@r", w2)));
    }

    [LocalDbFact]
    public async Task ThirdPlaceWorker_CreatesThirdPlaceMatchAfterSemifinals()
    {
        var org = await api.As(Scenario.Organizer);
        var tid = await Scenario.CreatePublishedAsync(org, Name("Hạng Ba"), thirdPlace: true);
        await Scenario.OpenRegistrationAsync(tid);
        foreach (var c in Scenario.FcCaptains.Skip(4).Take(4)) await Scenario.RegisterAndApproveAsync(api, org, tid, c);
        await Scenario.CloseRegistrationAsync(tid);
        await (await org.PostAsJsonAsync($"/api/tournaments/{tid}/bracket/generate", new { seedingMethod = "RANDOM_DRAW" })).OkJsonAsync();
        await (await org.PostAsync($"/api/tournaments/{tid}/bracket/lock", null)).OkJsonAsync();
        await TestDb.ExecAsync("UPDATE Tournament SET RegCloseAt = UTC_TIMESTAMP() - INTERVAL 10 MINUTE, StartAt = UTC_TIMESTAMP() - INTERVAL 5 MINUTE, Status='ONGOING' WHERE TournamentID=@t", ("@t", tid));
        await TestDb.ExecAsync(@"UPDATE `Match` SET ScheduledAt = UTC_TIMESTAMP() - INTERVAL 3 MINUTE, CheckInOpenAt = UTC_TIMESTAMP() - INTERVAL 20 MINUTE,
            ReportDeadlineAt = UTC_TIMESTAMP() + INTERVAL 2 HOUR WHERE TournamentID=@t", ("@t", tid));
        var matchesBefore = await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM `Match` WHERE TournamentID=@t", ("@t", tid));

        for (var i = 0; i < 2; i++)
        {
            var row = (await TestDb.ScalarAsync<string>(@"SELECT CONCAT(m.MatchID, ',', m.TeamAID, ',', m.TeamBID) FROM `Match` m JOIN BracketNode n ON n.BracketNodeID=m.BracketNodeID
                WHERE m.TournamentID=@t AND n.RoundNo=1 ORDER BY m.MatchID LIMIT 1 OFFSET " + i, ("@t", tid)))!.Split(',').Select(int.Parse).ToArray();
            await (await (await api.As(await Scenario.CaptainEmailAsync(row[1]))).PostAsync($"/api/matches/{row[0]}/result/submission", Scenario.Report(1, 0))).OkJsonAsync();
            await (await (await api.As(await Scenario.CaptainEmailAsync(row[2]))).PostAsync($"/api/matches/{row[0]}/result/submission", Scenario.Report(0, 1))).OkJsonAsync();
        }

        await Run(sp => sp.GetRequiredService<IThirdPlaceService>().RunScheduledAsync(default));
        var after = await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM `Match` WHERE TournamentID=@t", ("@t", tid));
        Assert.Equal(matchesBefore + 1, after);
        var third = await (await org.GetAsync($"/api/tournaments/{tid}/third-place")).OkJsonAsync();
        Assert.NotEqual(System.Text.Json.JsonValueKind.Undefined, third.ValueKind);
        await Run(sp => sp.GetRequiredService<IThirdPlaceService>().RunScheduledAsync(default));
        Assert.Equal(after, await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM `Match` WHERE TournamentID=@t", ("@t", tid)));
    }

    // Góp ý 25/11: một bán kết bị hủy xử thua cả hai đội → chung kết và trận tranh hạng Ba đều xử thắng trắng cho đội còn lại.
    [LocalDbFact]
    public async Task CancelledSemiFinal_FinalAndThirdPlaceGoToTheRemainingTeams()
    {
        var org = await api.As(Scenario.Organizer);
        var tid = await Scenario.CreatePublishedAsync(org, Name("Hạng Ba hủy trận"), thirdPlace: true);
        await Scenario.OpenRegistrationAsync(tid);
        foreach (var c in Scenario.FcCaptains.Take(4)) await Scenario.RegisterAndApproveAsync(api, org, tid, c);
        await Scenario.CloseRegistrationAsync(tid);
        await (await org.PostAsJsonAsync($"/api/tournaments/{tid}/bracket/generate", new { seedingMethod = "RANDOM_DRAW" })).OkJsonAsync();
        await (await org.PostAsync($"/api/tournaments/{tid}/bracket/lock", null)).OkJsonAsync();
        await TestDb.ExecAsync("UPDATE Tournament SET RegCloseAt = UTC_TIMESTAMP() - INTERVAL 10 MINUTE, StartAt = UTC_TIMESTAMP() - INTERVAL 5 MINUTE, Status='ONGOING' WHERE TournamentID=@t", ("@t", tid));
        await TestDb.ExecAsync(@"UPDATE `Match` SET ScheduledAt = UTC_TIMESTAMP() - INTERVAL 3 MINUTE, CheckInOpenAt = UTC_TIMESTAMP() - INTERVAL 20 MINUTE,
            ReportDeadlineAt = UTC_TIMESTAMP() + INTERVAL 2 HOUR WHERE TournamentID=@t", ("@t", tid));
        int[] Semi(string s) => s.Split(',').Select(int.Parse).ToArray();
        var s1 = Semi((await TestDb.ScalarAsync<string>(@"SELECT CONCAT(m.MatchID, ',', m.TeamAID, ',', m.TeamBID) FROM `Match` m JOIN BracketNode n ON n.BracketNodeID=m.BracketNodeID
            WHERE m.TournamentID=@t AND n.RoundNo=1 ORDER BY m.MatchID LIMIT 1", ("@t", tid)))!);
        var s2 = Semi((await TestDb.ScalarAsync<string>(@"SELECT CONCAT(m.MatchID, ',', m.TeamAID, ',', m.TeamBID) FROM `Match` m JOIN BracketNode n ON n.BracketNodeID=m.BracketNodeID
            WHERE m.TournamentID=@t AND n.RoundNo=1 ORDER BY m.MatchID LIMIT 1 OFFSET 1", ("@t", tid)))!);

        await (await org.PostAsJsonAsync($"/api/matches/{s1[0]}/ops/cancel", new { reason = "Cả hai đội dàn xếp tỉ số." })).OkJsonAsync();
        await (await (await api.As(await Scenario.CaptainEmailAsync(s2[1]))).PostAsync($"/api/matches/{s2[0]}/result/submission", Scenario.Report(1, 0))).OkJsonAsync();
        await (await (await api.As(await Scenario.CaptainEmailAsync(s2[2]))).PostAsync($"/api/matches/{s2[0]}/result/submission", Scenario.Report(0, 1))).OkJsonAsync();
        await Run(sp => sp.GetRequiredService<IThirdPlaceService>().RunScheduledAsync(default));

        // Chung kết: đội thắng bán kết 2 thắng trắng. Hạng Ba: đội thua bán kết 2 thắng trắng.
        Assert.Equal(s2[1], await TestDb.ScalarAsync<int>(@"SELECT m.WinnerTeamID FROM `Match` m JOIN BracketNode n ON n.BracketNodeID=m.BracketNodeID
            WHERE m.TournamentID=@t AND n.RoundNo=2 AND n.ParentNodeID IS NULL AND m.Status='WALKOVER' ORDER BY n.PositionInRound LIMIT 1", ("@t", tid)));
        Assert.Equal(1L, await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM `Match` WHERE TournamentID=@t AND Status='WALKOVER' AND WinnerTeamID=@x", ("@t", tid), ("@x", s2[2])));
    }

    [LocalDbFact]
    public async Task StageTransitionWorker_AdvancesFinishedGroupStage()
    {
        var org = await api.As(Scenario.Organizer);
        var tid = await Scenario.CreatePublishedAsync(org, Name("Chuyển vòng tự động"), maxTeams: 4, format: "HYBRID", groupCount: 2, advancePerGroup: 1);
        await Scenario.OpenRegistrationAsync(tid);
        foreach (var c in Scenario.FcCaptains.Take(4)) await Scenario.RegisterAndApproveAsync(api, org, tid, c);
        await Scenario.CloseRegistrationAsync(tid);
        await (await org.PostAsJsonAsync($"/api/tournaments/{tid}/bracket/generate", new { seedingMethod = "RANDOM_DRAW" })).OkJsonAsync();
        await (await org.PostAsync($"/api/tournaments/{tid}/bracket/lock", null)).OkJsonAsync();
        await TestDb.ExecAsync("UPDATE Tournament SET RegCloseAt = UTC_TIMESTAMP() - INTERVAL 10 MINUTE, StartAt = UTC_TIMESTAMP() - INTERVAL 5 MINUTE, Status='ONGOING' WHERE TournamentID=@t", ("@t", tid));
        await TestDb.ExecAsync(@"UPDATE `Match` SET ScheduledAt = UTC_TIMESTAMP() - INTERVAL 3 MINUTE, CheckInOpenAt = UTC_TIMESTAMP() - INTERVAL 20 MINUTE,
            ReportDeadlineAt = UTC_TIMESTAMP() + INTERVAL 2 HOUR WHERE TournamentID=@t", ("@t", tid));
        for (var i = 0; i < 2; i++)
        {
            var row = (await TestDb.ScalarAsync<string>(@"SELECT CONCAT(m.MatchID, ',', m.TeamAID, ',', m.TeamBID) FROM `Match` m JOIN BracketNode n ON n.BracketNodeID=m.BracketNodeID
                WHERE m.TournamentID=@t AND n.StageType='GROUP' ORDER BY m.MatchID LIMIT 1 OFFSET " + i, ("@t", tid)))!.Split(',').Select(int.Parse).ToArray();
            await (await (await api.As(await Scenario.CaptainEmailAsync(row[1]))).PostAsync($"/api/matches/{row[0]}/result/submission", Scenario.Report(1, 0))).OkJsonAsync();
            await (await (await api.As(await Scenario.CaptainEmailAsync(row[2]))).PostAsync($"/api/matches/{row[0]}/result/submission", Scenario.Report(0, 1))).OkJsonAsync();
        }
        var sql = @"SELECT COUNT(*) FROM `Match` m JOIN BracketNode n ON n.BracketNodeID=m.BracketNodeID
            WHERE m.TournamentID=@t AND n.StageType='KNOCKOUT' AND m.TeamAID IS NOT NULL AND m.TeamBID IS NOT NULL";
        var before = await TestDb.ScalarAsync<long>(sql, ("@t", tid));
        await Run(sp => sp.GetRequiredService<IStageTransitionService>().RunScheduledAsync(default));
        Assert.True(await TestDb.ScalarAsync<long>(sql, ("@t", tid)) > before);
    }
}

[Collection(ApiCollection.Name)]
public class NotificationMailWorkerTests(EmailEnabledFixture mail) : IClassFixture<EmailEnabledFixture>
{
    [LocalDbFact]
    public async Task InAppNotification_IsAlsoEmailed_OnlyToUsersWhoOptedIn()
    {
        async Task<(HttpClient Client, int Id, string Email)> Verified(string p)
        {
            var email = $"{p}.{Guid.NewGuid():N}"[..22] + "@test.etoms.vn";
            (await mail.Client().PostAsJsonAsync("/auth/register", new { email, password = "Test@12345", fullName = "Người Nhận Thư", dateOfBirth = "2000-05-05" })).EnsureSuccessStatusCode();
            await (await mail.Client().PostAsJsonAsync("/auth/verify-email", new { token = CapturingEmailSender.LastToken(email, "Xác minh") })).OkJsonAsync();
            var c = mail.Client();
            var login = await (await c.PostAsJsonAsync("/auth/login", new { email, password = "Test@12345" })).OkJsonAsync();
            c.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", login.Str("accessToken"));
            return (c, await TestDb.ScalarAsync<int>("SELECT AccountID FROM Account WHERE Email=@e", ("@e", email)), email);
        }

        var (wants, wantsId, wantsEmail) = await Verified("mailon");
        var (_, noId, noEmail) = await Verified("mailoff");
        await (await wants.PutAsJsonAsync($"/api/profiles/{wantsId}/notification-preferences", new { notifyInApp = true, notifyEmail = true })).OkJsonAsync();
        await TestDb.ExecAsync("UPDATE Account SET NotifyEmail=0 WHERE AccountID=@a", ("@a", noId));

        var (captain, _, _) = await Verified("mailcap");
        var tag = "N" + Guid.NewGuid().ToString("N")[..5].ToUpperInvariant();
        var form = Json.Form(("Name", "Đội Thư " + tag), ("Tag", tag), ("GameId", "7"));
        form.Add(new StringContent(wantsId.ToString()), "InviteAccountIds");
        form.Add(new StringContent(noId.ToString()), "InviteAccountIds");
        await (await captain.PostAsync("/api/teams", form)).OkJsonAsync();

        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline && !CapturingEmailSender.Sent.Any(m => m.To == wantsEmail && m.Subject.StartsWith("[ETOMS]")))
            await Task.Delay(200);
        Assert.Contains(CapturingEmailSender.Sent, m => m.To == wantsEmail && m.Subject.StartsWith("[ETOMS]"));
        // Lời chào "Chào mừng bạn đến với ETOMS" được gửi lúc xác minh email (khi người này còn bật email) — không thuộc phép thử này.
        Assert.DoesNotContain(CapturingEmailSender.Sent, m => m.To == noEmail && m.Subject.StartsWith("[ETOMS]") && !m.Subject.Contains("Chào mừng"));
        Assert.Equal(1L, await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM Notification WHERE AccountID=@a AND Title<>'Chào mừng bạn đến với ETOMS'", ("@a", noId)));
    }

    private async Task<(HttpClient Client, int Id, string Email)> VerifiedAsync(string p)
    {
        var email = $"{p}.{Guid.NewGuid():N}"[..22] + "@test.etoms.vn";
        (await mail.Client().PostAsJsonAsync("/auth/register", new { email, password = "Test@12345", fullName = "Người Nhận Thư", dateOfBirth = "2000-05-05" })).EnsureSuccessStatusCode();
        await (await mail.Client().PostAsJsonAsync("/auth/verify-email", new { token = CapturingEmailSender.LastToken(email, "Xác minh") })).OkJsonAsync();
        return (await SignInAsync(email, "Test@12345"), await TestDb.ScalarAsync<int>("SELECT AccountID FROM Account WHERE Email=@e", ("@e", email)), email);
    }

    private async Task<HttpClient> SignInAsync(string email, string password)
    {
        var c = mail.Client();
        var login = await (await c.PostAsJsonAsync("/auth/login", new { email, password })).OkJsonAsync();
        c.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", login.Str("accessToken"));
        return c;
    }

    private static async Task InviteAsync(HttpClient captain, params int[] invitees)
    {
        var tag = "N" + Guid.NewGuid().ToString("N")[..5].ToUpperInvariant();
        var form = Json.Form(("Name", "Đội Thư " + tag), ("Tag", tag), ("GameId", "7"));
        foreach (var id in invitees) form.Add(new StringContent(id.ToString()), "InviteAccountIds");
        await (await captain.PostAsync("/api/teams", form)).OkJsonAsync();
    }

    private static async Task<bool> WaitForMailAsync(Func<(string To, string Subject, string Html), bool> match)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline && !CapturingEmailSender.Sent.Any(match)) await Task.Delay(200);
        return CapturingEmailSender.Sent.Any(match);
    }

    // NUI-NOT-01: a published template builds the e-mail of its notification type.
    [LocalDbFact]
    public async Task PublishedTemplate_BuildsTheEmail_OfItsNotificationType()
    {
        var admin = await SignInAsync("admin@etoms.local", "Demo@1234");
        var (_, toId, toEmail) = await VerifiedAsync("tplto");
        var (captain, _, _) = await VerifiedAsync("tplcap");
        await (await admin.PutAsJsonAsync("/api/admin/notification-templates/SYSTEM",
            new { title = "[ETOMS-MẪU] {tieu_de}", body = "Chào {ten},\n{noi_dung}\nMở: {lien_ket}", status = "PUBLISHED" })).OkJsonAsync();
        try
        {
            await InviteAsync(captain, toId);
            Assert.True(await WaitForMailAsync(m => m.To == toEmail && m.Subject.StartsWith("[ETOMS-MẪU] Lời mời vào đội")));
            var html = System.Net.WebUtility.HtmlDecode(CapturingEmailSender.Sent.Last(m => m.To == toEmail && m.Subject.StartsWith("[ETOMS-MẪU]")).Html);
            Assert.Contains("Chào Người Nhận Thư", html);
            Assert.Contains("/team/mine.html#invitations", html);
        }
        finally
        {
            await (await admin.PutAsJsonAsync("/api/admin/notification-templates/SYSTEM",
                new { title = "[ETOMS] {tieu_de}", body = "Chào {ten},\n{noi_dung}", status = "HIDDEN" })).OkJsonAsync();
        }
    }

    // Góp ý 23/11 mục 11: xác minh email xong thì có lời chào trong web và một email chào mừng.
    [LocalDbFact]
    public async Task VerifiedAccount_GetsWelcome_InAppAndByEmail()
    {
        var (_, id, email) = await VerifiedAsync("welcome");
        Assert.Equal(1L, await TestDb.ScalarAsync<long>(
            "SELECT COUNT(*) FROM Notification WHERE AccountID=@a AND Title='Chào mừng bạn đến với ETOMS' AND LinkUrl='/profile/index.html'", ("@a", id)));
        Assert.True(await WaitForMailAsync(m => m.To == email && m.Subject.Contains("Chào mừng bạn đến với ETOMS")));
    }

    // UC-40 step 4: in-app off + e-mail on → e-mail only (not a new item in the bell); both off → nothing recorded.
    [LocalDbFact]
    public async Task Preferences_InAppOff_EmailOnly_BothOff_NothingRecorded()
    {
        var (emailOnly, emailOnlyId, emailOnlyAddress) = await VerifiedAsync("onlymail");
        var (none, noneId, _) = await VerifiedAsync("nothing");
        await (await emailOnly.PutAsJsonAsync($"/api/profiles/{emailOnlyId}/notification-preferences", new { notifyInApp = false, notifyEmail = true })).OkJsonAsync();
        await (await none.PutAsJsonAsync($"/api/profiles/{noneId}/notification-preferences", new { notifyInApp = false, notifyEmail = false })).OkJsonAsync();
        var (captain, _, _) = await VerifiedAsync("prefcap");
        await InviteAsync(captain, emailOnlyId, noneId);

        Assert.True(await WaitForMailAsync(m => m.To == emailOnlyAddress && m.Subject.Contains("Lời mời vào đội")));
        Assert.Equal("EMAIL", await TestDb.ScalarAsync<string>("SELECT Channel FROM Notification WHERE AccountID=@a ORDER BY NotificationID DESC LIMIT 1", ("@a", emailOnlyId)));
        Assert.Equal(1, await TestDb.ScalarAsync<int>("SELECT IsRead FROM Notification WHERE AccountID=@a ORDER BY NotificationID DESC LIMIT 1", ("@a", emailOnlyId)));
        Assert.Equal(0L, await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM Notification WHERE AccountID=@a AND Title<>'Chào mừng bạn đến với ETOMS'", ("@a", noneId)));
    }
}
