using System.Net;
using System.Net.Http.Json;
using ETOMS_API.Services.Interface;
using ETOMS_API.Tests.Integration.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace ETOMS_API.Tests.Integration;

// Round 3: functions added after round 2 — UC-34 (issue / cancel penalty), UC-35 (threshold disqualification by the
// scheduler), UC-24 (disqualification settles every remaining match), UC-42 (sponsor management), UC-43 (audit log viewer
// and audit of admin catalogue changes) and the fix of DEF-01 (unlock button only when unlocking is possible).
[Collection(ApiCollection.Name)]
public class DisciplineSponsorAuditTests(ApiFixture api)
{
    private static string Name(string what) => $"Giải Kiểm Thử {what} {DateTime.UtcNow:HHmmssfff}";
    private static Task<string?> MatchStatus(int matchId) => TestDb.ScalarAsync<string>("SELECT Status FROM `Match` WHERE MatchID=@m", ("@m", matchId));
    private static Task<string?> RegStatus(int tid, int team) =>
        TestDb.ScalarAsync<string>("SELECT Status FROM Registration WHERE TournamentID=@t AND TeamID=@x", ("@t", tid), ("@x", team));

    private static object Penalty(int teamId, string severity, int points, string reason) => new { teamId, severity, points, reason };

    // ---------------------------------------------------------------- UC-34 + UC-35 (immediate)
    [LocalDbFact]
    public async Task Penalty_IssueCancelAndThreshold_DisqualifiesTeamAndSettlesItsMatch()
    {
        var tid = await Scenario.CreateOngoingWithThresholdAsync(api, Name("Kỷ luật"), 3,
            Scenario.FcCaptains[0], Scenario.FcCaptains[1], Scenario.FcCaptains[2], Scenario.FcCaptains[3]);
        var (matchId, teamA, teamB) = await Scenario.FirstPlayableMatchAsync(tid);
        var org = await api.As(Scenario.Organizer);
        var capA = await api.As(await Scenario.CaptainEmailAsync(teamA));
        var url = $"/api/tournaments/{tid}/penalties";

        var board = (await (await org.GetAsync($"/api/tournaments/{tid}/discipline")).OkJsonAsync()).Data();
        Assert.Equal(3, board.GetProperty("penaltyThreshold").GetInt32());
        Assert.Equal(4, board.GetProperty("teams").GetArrayLength());
        Assert.Equal(HttpStatusCode.Forbidden, (await capA.GetAsync($"/api/tournaments/{tid}/discipline")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.Anonymous().GetAsync($"/api/tournaments/{tid}/discipline")).StatusCode);

        // E1 (MSG-PEN-001), wrong severity, out-of-range points, wrong actor.
        var noReason = await org.PostAsJsonAsync(url, Penalty(teamA, "WARNING", 1, " "));
        Assert.Equal(HttpStatusCode.BadRequest, noReason.StatusCode);
        Assert.Equal("Vui lòng nhập lý do cấp thẻ phạt.", (await noReason.ReadJsonAsync()).Str("message"));
        Assert.Equal(HttpStatusCode.BadRequest, (await org.PostAsJsonAsync(url, Penalty(teamA, "DISQUALIFICATION", 1, "Mức phạt không cho phép"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await org.PostAsJsonAsync(url, Penalty(teamA, "WARNING", 101, "Điểm quá lớn"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await capA.PostAsJsonAsync(url, Penalty(teamB, "WARNING", 1, "Đội trưởng tự phạt đội bạn"))).StatusCode);

        // Normal flow: penalty recorded, total recalculated, captain notified, audit written.
        var first = await (await org.PostAsJsonAsync(url, Penalty(teamA, "WARNING", 1, "Vào phòng muộn 10 phút."))).OkJsonAsync();
        Assert.Contains("Tổng điểm phạt của đội: 1/3", first.Str("message"));
        var pid = await TestDb.ScalarAsync<int>("SELECT PenaltyID FROM Penalty WHERE TournamentID=@t AND TeamID=@x AND Severity='WARNING'", ("@t", tid), ("@x", teamA));
        Assert.Equal(1L, await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM AuditLog WHERE ActionType='ISSUE_PENALTY' AND ObjectID=@p", ("@p", pid)));
        Assert.True(await TestDb.ScalarAsync<long>(@"SELECT COUNT(*) FROM Notification n JOIN Team t ON t.CaptainAccountID=n.AccountID
            WHERE t.TeamID=@x AND n.NotificationType='PENALTY' AND n.Title='Đội bị cấp thẻ phạt'", ("@x", teamA)) >= 1);

        // A2: cancellation is a second linked entry; the original is kept with status CANCELLED (BR-PEN-01, BR-PEN-03).
        Assert.Equal(HttpStatusCode.BadRequest, (await org.PostAsJsonAsync($"{url}/{pid}/cancel", new { reason = "" })).StatusCode);
        var cancelled = await (await org.PostAsJsonAsync($"{url}/{pid}/cancel", new { reason = "Cấp nhầm đội." })).OkJsonAsync();
        // Dòng hủy phải lưu đúng 0 điểm (không bị DEFAULT 1 của cột Points điền vào) nên tổng của đội về 0.
        Assert.Equal("Đã hủy thẻ phạt. Tổng điểm phạt của đội: 0.", cancelled.Str("message"));
        Assert.Equal(0, await TestDb.ScalarAsync<int>("SELECT Points FROM Penalty WHERE CancelsPenaltyID=@p AND Severity='CANCELLATION'", ("@p", pid)));
        Assert.Contains("Total=0", await TestDb.ScalarAsync<string>("SELECT AfterValue FROM AuditLog WHERE ActionType='CANCEL_PENALTY' AND ObjectID=@p", ("@p", pid)));
        // Thẻ 0 điểm cũng lưu đúng 0.
        var zero = await (await org.PostAsJsonAsync(url, Penalty(teamA, "WARNING", 0, "Nhắc nhở thái độ trong phòng chờ."))).OkJsonAsync();
        Assert.Contains("Tổng điểm phạt của đội: 0/3", zero.Str("message"));
        Assert.Equal(0, await TestDb.ScalarAsync<int>("SELECT Points FROM Penalty WHERE TournamentID=@t AND TeamID=@x AND Severity='WARNING' AND Status='ACTIVE'", ("@t", tid), ("@x", teamA)));
        Assert.Equal("CANCELLED", await TestDb.ScalarAsync<string>("SELECT Status FROM Penalty WHERE PenaltyID=@p", ("@p", pid)));
        Assert.Equal("Cấp nhầm đội.", await TestDb.ScalarAsync<string>("SELECT CancelReason FROM Penalty WHERE CancelsPenaltyID=@p AND Severity='CANCELLATION'", ("@p", pid)));
        Assert.Equal(HttpStatusCode.Conflict, (await org.PostAsJsonAsync($"{url}/{pid}/cancel", new { reason = "Hủy lần hai." })).StatusCode);
        Assert.Equal(1L, await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM AuditLog WHERE ActionType='CANCEL_PENALTY' AND ObjectID=@p", ("@p", pid)));

        // The cancelled warning no longer counts: 3 new points reach the threshold exactly (A1 → UC-35, MSG-PEN-002).
        var major = await (await org.PostAsJsonAsync(url, Penalty(teamA, "MAJOR", 3, "Dùng tài khoản của người khác."))).OkJsonAsync();
        Assert.Equal("Đội đã đủ điểm phạt và bị tước quyền thi đấu.", major.Str("message"));
        Assert.Equal("DISQUALIFIED", await RegStatus(tid, teamA));
        Assert.Equal("WALKOVER", await MatchStatus(matchId));
        Assert.Equal(teamB, await TestDb.ScalarAsync<int>("SELECT WinnerTeamID FROM `Match` WHERE MatchID=@m", ("@m", matchId)));
        var audit = await TestDb.ScalarAsync<string>("SELECT AfterValue FROM AuditLog WHERE TournamentID=@t AND ActionType='DISQUALIFY' AND ObjectID=@x", ("@t", tid), ("@x", teamA));
        Assert.Contains("Cause=PENALTY_THRESHOLD", audit);
        Assert.Contains("Threshold=3", audit);
        Assert.Null(await TestDb.ScalarAsync<int?>("SELECT ActorAccountID FROM AuditLog WHERE TournamentID=@t AND ActionType='DISQUALIFY' AND ObjectID=@x", ("@t", tid), ("@x", teamA)));
        Assert.Equal(HttpStatusCode.BadRequest, (await org.PostAsJsonAsync(url, Penalty(teamA, "WARNING", 1, "Đội đã bị loại"))).StatusCode);

        // Public disciplinary record keeps all four entries (BR-PEN-01): warning, its cancellation, 0-point warning, major.
        var record = await (await api.Anonymous().GetAsync($"/api/teams/{teamA}/penalties")).OkJsonAsync();
        var rows = record.GetProperty("penalties").EnumerateArray().Where(p => p.GetProperty("tournamentId").GetInt32() == tid).ToList();
        Assert.Equal(4, rows.Count);
        Assert.Contains(rows, p => p.Str("severity") == "CANCELLATION" && p.GetProperty("cancelsPenaltyId").GetInt32() == pid);
        Assert.Contains(rows, p => p.GetProperty("penaltyId").GetInt32() == pid && p.Str("status") == "CANCELLED");
    }

    [LocalDbFact]
    public async Task PenaltyThreshold_OnlyOrganizer_OnlyBeforeStart_Validated()
    {
        var org = await api.As(Scenario.Organizer);
        var tid = await Scenario.CreatePublishedAsync(org, Name("Ngưỡng phạt"));
        var url = $"/api/tournaments/{tid}/penalty-threshold";
        Assert.Equal(HttpStatusCode.BadRequest, (await org.PutAsJsonAsync(url, new { threshold = 0 })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await (await api.As(Scenario.FcCaptains[0])).PutAsJsonAsync(url, new { threshold = 5 })).StatusCode);
        await (await org.PutAsJsonAsync(url, new { threshold = 5 })).OkJsonAsync();
        Assert.Equal(5, await TestDb.ScalarAsync<int>("SELECT PenaltyThreshold FROM Tournament WHERE TournamentID=@t", ("@t", tid)));
        await (await org.PutAsJsonAsync(url, new { threshold = (int?)null })).OkJsonAsync();
        Assert.Null(await TestDb.ScalarAsync<int?>("SELECT PenaltyThreshold FROM Tournament WHERE TournamentID=@t", ("@t", tid)));

        var ongoing = await Scenario.CreateOngoingAsync(api, Name("Ngưỡng sau khi bắt đầu"), Scenario.FcCaptains[4], Scenario.FcCaptains[5]);
        Assert.Equal(HttpStatusCode.Conflict, (await org.PutAsJsonAsync($"/api/tournaments/{ongoing}/penalty-threshold", new { threshold = 3 })).StatusCode);
        // Penalties are only issued while the tournament is ongoing.
        var team = await TestDb.ScalarAsync<int>("SELECT TeamID FROM Team t JOIN Account a ON a.AccountID=t.CaptainAccountID WHERE a.Email=@e LIMIT 1", ("@e", Scenario.FcCaptains[0]));
        Assert.Equal(HttpStatusCode.Conflict, (await org.PostAsJsonAsync($"/api/tournaments/{tid}/penalties", Penalty(team, "WARNING", 1, "Giải chưa diễn ra"))).StatusCode);
    }

    // ---------------------------------------------------------------- UC-35 scheduler sweep
    [LocalDbFact]
    public async Task PenaltyThresholdJob_DisqualifiedFinalist_LosesFinalOnceOpponentIsKnown()
    {
        var tid = await Scenario.CreateOngoingWithThresholdAsync(api, Name("Ngưỡng hẹn giờ"), 2,
            Scenario.FcCaptains[4], Scenario.FcCaptains[5], Scenario.FcCaptains[6], Scenario.FcCaptains[7]);
        var org = await api.As(Scenario.Organizer);
        var matches = (await TestDb.ScalarAsync<string>(@"SELECT GROUP_CONCAT(CONCAT(MatchID,':',TeamAID,':',TeamBID) ORDER BY MatchID) FROM `Match`
            WHERE TournamentID=@t AND TeamAID IS NOT NULL AND TeamBID IS NOT NULL", ("@t", tid)))!
            .Split(',').Select(s => s.Split(':').Select(int.Parse).ToArray()).ToList();
        Assert.Equal(2, matches.Count);
        var (m1, a1, b1) = (matches[0][0], matches[0][1], matches[0][2]);
        var (m2, a2, b2) = (matches[1][0], matches[1][1], matches[1][2]);

        // Semi 1: A1 wins and waits in the final with no opponent yet.
        await (await (await api.As(await Scenario.CaptainEmailAsync(a1))).PostAsync($"/api/matches/{m1}/result/submission", Scenario.Report(1, 0))).OkJsonAsync();
        await (await (await api.As(await Scenario.CaptainEmailAsync(b1))).PostAsync($"/api/matches/{m1}/result/submission", Scenario.Report(0, 1))).OkJsonAsync();
        Assert.Equal("VERIFIED", await MatchStatus(m1));
        var final = await TestDb.ScalarAsync<int>("SELECT MatchID FROM `Match` WHERE TournamentID=@t AND (TeamAID=@x OR TeamBID=@x) AND MatchID<>@m", ("@t", tid), ("@x", a1), ("@m", m1));

        // A1 reaches the threshold: disqualified, but the final has no opponent yet so it stays open (nothing to award).
        await (await org.PostAsJsonAsync($"/api/tournaments/{tid}/penalties", Penalty(a1, "MAJOR", 2, "Có hành vi xúc phạm trọng tài."))).OkJsonAsync();
        Assert.Equal("DISQUALIFIED", await RegStatus(tid, a1));
        Assert.Equal("PENDING", await MatchStatus(final));

        // Semi 2 finishes → the winner enters the final; the scheduled job awards it the walkover.
        await (await (await api.As(await Scenario.CaptainEmailAsync(a2))).PostAsync($"/api/matches/{m2}/result/submission", Scenario.Report(0, 1))).OkJsonAsync();
        await (await (await api.As(await Scenario.CaptainEmailAsync(b2))).PostAsync($"/api/matches/{m2}/result/submission", Scenario.Report(1, 0))).OkJsonAsync();
        using (var scope = api.Factory!.Services.CreateScope())
            Assert.True(await scope.ServiceProvider.GetRequiredService<IDisciplineService>().RunScheduledAsync() >= 1);
        Assert.Equal("WALKOVER", await MatchStatus(final));
        Assert.Equal(b2, await TestDb.ScalarAsync<int>("SELECT WinnerTeamID FROM `Match` WHERE MatchID=@m", ("@m", final)));
        // Running it again changes nothing.
        using (var scope = api.Factory!.Services.CreateScope())
            Assert.Equal(0, await scope.ServiceProvider.GetRequiredService<IDisciplineService>().RunScheduledAsync());
    }

    // ---------------------------------------------------------------- UC-24 (OBS-02 fixed)
    [LocalDbFact]
    public async Task ManualDisqualify_TeamLeavesTournament_AllRemainingMatchesSettled()
    {
        var tid = await Scenario.CreateOngoingAsync(api, Name("Loại thủ công"),
            Scenario.FcCaptains[0], Scenario.FcCaptains[1], Scenario.FcCaptains[2], Scenario.FcCaptains[3]);
        var (matchId, teamA, teamB) = await Scenario.FirstPlayableMatchAsync(tid);
        var org = await api.As(Scenario.Organizer);
        var res = await (await org.PostAsJsonAsync($"/api/matches/{matchId}/ops/disqualify", new { teamId = teamA, reason = "Gian lận bằng phần mềm thứ ba." })).OkJsonAsync();
        Assert.Contains("tước quyền", res.Str("message"));
        Assert.Equal("DISQUALIFIED", await RegStatus(tid, teamA));
        Assert.Equal(0L, await TestDb.ScalarAsync<long>(@"SELECT COUNT(*) FROM `Match` WHERE TournamentID=@t AND (TeamAID=@x OR TeamBID=@x)
            AND TeamAID IS NOT NULL AND TeamBID IS NOT NULL AND Status IN ('PENDING','READY','LIVE','WAITING_REPORT')", ("@t", tid), ("@x", teamA)));
        Assert.Equal(1L, await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM AuditLog WHERE TournamentID=@t AND ActionType='DISQUALIFY' AND ObjectType='TEAM' AND ObjectID=@x", ("@t", tid), ("@x", teamA)));
        // Both captains are told (UC-24 step 2).
        Assert.True(await TestDb.ScalarAsync<long>(@"SELECT COUNT(*) FROM Notification n JOIN Team t ON t.CaptainAccountID=n.AccountID
            WHERE t.TeamID=@x AND n.Title='Đội bị tước quyền thi đấu'", ("@x", teamA)) >= 1);
        Assert.True(await TestDb.ScalarAsync<long>(@"SELECT COUNT(*) FROM Notification n JOIN Team t ON t.CaptainAccountID=n.AccountID
            WHERE t.TeamID=@x AND n.Title='Đội bạn thắng trắng'", ("@x", teamB)) >= 1);
    }

    // ---------------------------------------------------------------- UC-42 sponsors
    [LocalDbFact]
    public async Task Sponsors_AddEditRemove_ShownByTierOnPublicPage()
    {
        var org = await api.As(Scenario.Organizer);
        var tid = await Scenario.CreatePublishedAsync(org, Name("Nhà tài trợ"));
        var url = $"/api/tournaments/{tid}/sponsors";
        HttpContent Form(string name, string tier, string? site = null, byte[]? logo = null)
        {
            var f = Json.Form(("Name", name), ("Tier", tier), ("WebsiteUrl", site ?? ""), ("ContactInfo", "0901 234 567"), ("ShowWhenCancelled", "false"));
            if (logo is not null)
            {
                var file = new ByteArrayContent(logo);
                file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png");
                f.Add(file, "logo", "logo.png");
            }
            return f;
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await (await api.As(Scenario.FcCaptains[0])).PostAsync(url, Form("Không phải BTC", "GOLD"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await org.PostAsync(url, Form("", "GOLD"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await org.PostAsync(url, Form("Hạng sai", "PLATINUM"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await org.PostAsync(url, Form("Web sai", "GOLD", "javascript:alert(1)"))).StatusCode);

        await (await org.PostAsync(url, Form("Công ty Bạc", "SILVER", "https://bac.example.vn"))).OkJsonAsync();
        var gold = (await (await org.PostAsync(url, Form("Tập đoàn Vàng", "GOLD", null, Scenario.Png(80, 80)))).OkJsonAsync()).Data().GetProperty("tournamentSponsorId").GetInt32();
        var dup = await org.PostAsync(url, Form("Tập đoàn Vàng", "BRONZE"));
        Assert.Equal(HttpStatusCode.BadRequest, dup.StatusCode);
        Assert.Equal("Nhà tài trợ này đã có trong danh sách của giải.", (await dup.ReadJsonAsync()).Str("message"));   // MSG-SPN-001

        var list = (await (await org.GetAsync(url)).OkJsonAsync()).Data().GetProperty("sponsors").EnumerateArray().ToList();
        Assert.Equal(new[] { "Tập đoàn Vàng", "Công ty Bạc" }, list.Select(s => s.Str("name")).ToArray());   // ordered by tier
        Assert.StartsWith("/uploads/sponsors/", list[0].Str("logoUrl"));

        // Public landing page shows them by tier; a cancelled tournament hides sponsors that chose not to stay (BR-SPN-02).
        var landing = (await (await api.Anonymous().GetAsync($"/api/marketing/tournaments/{tid}")).OkJsonAsync()).Data();
        Assert.Equal("GOLD", landing.GetProperty("sponsors")[0].Str("tier"));

        await (await org.PutAsync($"{url}/{gold}", Form("Tập đoàn Vàng Kim Cương", "DIAMOND"))).OkJsonAsync();
        Assert.Equal("DIAMOND", await TestDb.ScalarAsync<string>("SELECT Tier FROM TournamentSponsor WHERE TournamentSponsorID=@s", ("@s", gold)));
        var silver = list[1].GetProperty("tournamentSponsorId").GetInt32();
        await (await org.DeleteAsync($"{url}/{silver}")).OkJsonAsync();
        Assert.Equal(1L, await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM TournamentSponsor WHERE TournamentID=@t", ("@t", tid)));
        Assert.Equal(HttpStatusCode.NotFound, (await org.DeleteAsync($"{url}/{silver}")).StatusCode);

        await (await org.PostAsJsonAsync($"/api/tournaments/{tid}/cancel", new { reason = "Không đủ đội đăng ký, ban tổ chức hủy giải." })).OkJsonAsync();
        var afterCancel = (await (await api.Anonymous().GetAsync($"/api/marketing/tournaments/{tid}")).OkJsonAsync()).Data();
        Assert.Equal(0, afterCancel.GetProperty("sponsors").GetArrayLength());
        Assert.Equal(1L, await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM TournamentSponsor WHERE TournamentID=@t", ("@t", tid)));
    }

    // ---------------------------------------------------------------- UC-43 audit log
    [LocalDbFact]
    public async Task AuditLog_AdminReadsAll_OrganizerReadsOwnTournament_AdminChangesAreLogged()
    {
        var admin = await api.As("admin@etoms.local");
        var org = await api.As(Scenario.Organizer);
        var tid = await Scenario.CreateOngoingAsync(api, Name("Nhật ký"), Scenario.FcCaptains[6], Scenario.FcCaptains[7]);

        var own = (await (await org.GetAsync($"/api/tournaments/{tid}/audit-log")).OkJsonAsync()).Data();
        Assert.True(own.GetProperty("total").GetInt32() >= 1);   // LOCK_BRACKET at least
        Assert.All(own.GetProperty("items").EnumerateArray(), i => Assert.Equal(tid, i.GetProperty("tournamentId").GetInt32()));
        Assert.Contains(own.GetProperty("items").EnumerateArray(), i => i.Str("actionType") == "LOCK_BRACKET" && i.Str("actionLabel") == "Khóa nhánh đấu");
        var other = await Scenario.NewOrganizerAsync(api);
        Assert.Equal(HttpStatusCode.Forbidden, (await other.Client.GetAsync($"/api/tournaments/{tid}/audit-log")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await org.GetAsync("/api/admin/audit-logs")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/admin/audit-logs?actionType=DROP_TABLE")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/admin/audit-logs?keyword=" + new string('x', 101))).StatusCode);   // MSG-ADM-001

        // Admin catalogue change is now audited (GAME_STATUS), and the admin log finds it with the filters.
        var gameId = await TestDb.ScalarAsync<int>("SELECT GameID FROM Game WHERE Status='ACTIVE' ORDER BY GameID DESC LIMIT 1");
        await (await admin.PostAsync($"/api/admin/games/{gameId}/toggle", null)).OkJsonAsync();
        await (await admin.PostAsync($"/api/admin/games/{gameId}/toggle", null)).OkJsonAsync();
        var log = (await (await admin.GetAsync($"/api/admin/audit-logs?actionType=GAME_STATUS&keyword=admin&pageSize=5")).OkJsonAsync()).Data();
        var items = log.GetProperty("items").EnumerateArray().ToList();
        Assert.True(items.Count >= 2);
        Assert.Equal(gameId, items[0].GetProperty("objectId").GetInt32());
        Assert.Equal("Status=INACTIVE", items[0].Str("beforeValue"));

        // The log has no write endpoints.
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await admin.DeleteAsync("/api/admin/audit-logs")).StatusCode);
    }

    // ---------------------------------------------------------------- DEF-01 fixed
    [LocalDbFact]
    public async Task Bracket_CanUnlockOnlyWhenTheServerWouldAllowIt()
    {
        var tid = await Scenario.CreateOngoingAsync(api, Name("Mở khóa"), Scenario.FcCaptains[2], Scenario.FcCaptains[3]);
        var org = await api.As(Scenario.Organizer);
        Assert.True((await (await org.GetAsync($"/api/tournaments/{tid}/bracket")).OkJsonAsync()).Data().GetProperty("canUnlock").GetBoolean());
        var (matchId, teamA, teamB) = await Scenario.FirstPlayableMatchAsync(tid);
        await (await org.PostAsJsonAsync($"/api/matches/{matchId}/ops/walkover", new { winnerTeamId = teamA, reason = "Đội B vắng mặt." })).OkJsonAsync();
        Assert.False((await (await org.GetAsync($"/api/tournaments/{tid}/bracket")).OkJsonAsync()).Data().GetProperty("canUnlock").GetBoolean());
        Assert.False((await (await org.GetAsync($"/api/tournaments/{tid}/bracket-view")).OkJsonAsync()).Data().GetProperty("canUnlock").GetBoolean());
        Assert.False((await org.PostAsync($"/api/tournaments/{tid}/bracket/unlock", null)).IsSuccessStatusCode);
        _ = teamB;
    }
}
