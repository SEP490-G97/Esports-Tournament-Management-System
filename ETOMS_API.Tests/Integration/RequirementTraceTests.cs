using System.Net;
using System.Net.Http.Json;
using ETOMS_API.Repositories;
using ETOMS_API.Services.Impl;
using ETOMS_API.Tests.Integration.Infrastructure;

namespace ETOMS_API.Tests.Integration;

// Round 3 (second part): behaviour added after the line-by-line comparison of the code with Report 3 —
// UC-26 A2, UC-28 A1, UC-30 step 4 / A2, UC-38 A2, UC-40 A1, UC-13 A4, UC-19 A1, UC-19 A3 / UC-33 A1, NUI-NOT-01 / UC-41 E1.
[Collection(ApiCollection.Name)]
public class RequirementTraceTests(ApiFixture api)
{
    private static string Name(string what) => $"Giải Kiểm Thử {what} {DateTime.UtcNow:HHmmssfff}";
    private static Task<string?> MatchStatus(int matchId) => TestDb.ScalarAsync<string>("SELECT Status FROM `Match` WHERE MatchID=@m", ("@m", matchId));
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

    private static Task<int> FinalOfAsync(int tid, int team, int notMatch) =>
        TestDb.ScalarAsync<int>("SELECT MatchID FROM `Match` WHERE TournamentID=@t AND (TeamAID=@x OR TeamBID=@x) AND MatchID<>@m", ("@t", tid), ("@x", team), ("@m", notMatch));

    // ---------------------------------------------------------------- UC-26 A1 / A2 (DEF-07)
    [LocalDbFact]
    public async Task Rematch_RemovesAdvancedWinner_AndResetsALaterMatchAlreadyPlayed()
    {
        var tid = await Scenario.CreateOngoingAsync(api, Name("Đấu lại nhánh"),
            Scenario.FcCaptains[0], Scenario.FcCaptains[1], Scenario.FcCaptains[2], Scenario.FcCaptains[3]);
        var semis = await SemisAsync(tid);
        var (m1, a1, b1) = (semis[0][0], semis[0][1], semis[0][2]);
        var (m2, a2, b2) = (semis[1][0], semis[1][1], semis[1][2]);
        var org = await api.As(Scenario.Organizer);
        await Report(m1, a1, b1);
        await Report(m2, a2, b2);
        var final = await FinalOfAsync(tid, a1, m1);
        await TestDb.ExecAsync(@"UPDATE `Match` SET ScheduledAt = UTC_TIMESTAMP() - INTERVAL 3 MINUTE, CheckInOpenAt = UTC_TIMESTAMP() - INTERVAL 20 MINUTE,
            ReportDeadlineAt = UTC_TIMESTAMP() + INTERVAL 2 HOUR WHERE MatchID=@m", ("@m", final));
        await Report(final, a1, a2);
        Assert.Equal("VERIFIED", await MatchStatus(final));

        // Step 3 / A2: the preview lists the final already played on the semi-final result.
        var preview = (await (await org.GetAsync($"/api/matches/{m1}/ops/rematch-preview")).OkJsonAsync()).Data();
        Assert.Contains(preview.EnumerateArray(), x => x.GetProperty("matchId").GetInt32() == final);
        Assert.Equal(HttpStatusCode.Forbidden, (await (await api.As(Scenario.FcCaptains[0])).GetAsync($"/api/matches/{m1}/ops/rematch-preview")).StatusCode);

        var res = await (await org.PostAsJsonAsync($"/api/matches/{m1}/ops/rematch", new { reason = "Máy chủ game lỗi giữa trận bán kết." })).OkJsonAsync();
        Assert.Contains("1 trận đã đánh phía sau", res.Str("message"));
        Assert.Equal("PENDING", await MatchStatus(m1));
        Assert.Equal("PENDING", await MatchStatus(final));
        Assert.Null(await Winner(final));
        Assert.Equal(0L, await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM MatchReport WHERE MatchID=@m", ("@m", final)));
        // The semi-final winner is no longer in the final; the other finalist stays.
        Assert.Equal(0L, await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM `Match` WHERE MatchID=@m AND (TeamAID=@x OR TeamBID=@x)", ("@m", final), ("@x", a1)));
        Assert.Equal(1L, await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM `Match` WHERE MatchID=@m AND (TeamAID=@x OR TeamBID=@x)", ("@m", final), ("@x", a2)));
        Assert.Equal(2L, await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM AuditLog WHERE ActionType='REMATCH' AND ObjectID IN (@a,@b)", ("@a", m1), ("@b", final)));
        // Step 2: both captains of the semi-final are told; A2: the other finalist too.
        foreach (var team in new[] { a1, b1 })
            Assert.True(await TestDb.ScalarAsync<long>(@"SELECT COUNT(*) FROM Notification n JOIN Team t ON t.CaptainAccountID=n.AccountID
                WHERE t.TeamID=@x AND n.Title='Trận đấu được cho đấu lại'", ("@x", team)) >= 1);
        Assert.True(await TestDb.ScalarAsync<long>(@"SELECT COUNT(*) FROM Notification n JOIN Team t ON t.CaptainAccountID=n.AccountID
            WHERE t.TeamID=@x AND n.Title='Trận đã đánh của đội bạn sẽ đấu lại'", ("@x", a2)) >= 1);

        // A1: no later match played → only the slot in the final is cleared.
        Assert.Equal(0, (await (await org.GetAsync($"/api/matches/{m2}/ops/rematch-preview")).OkJsonAsync()).Data().GetArrayLength());
        await (await org.PostAsJsonAsync($"/api/matches/{m2}/ops/rematch", new { reason = "Đội khiếu nại lỗi đường truyền." })).OkJsonAsync();
        Assert.Equal(0L, await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM `Match` WHERE MatchID=@m AND (TeamAID IS NOT NULL OR TeamBID IS NOT NULL)", ("@m", final)));
    }

    // ---------------------------------------------------------------- UC-28 A1, UC-30 step 4 and A2
    [LocalDbFact]
    public async Task Disputes_AlertTheAdjudicator_AndAFlaggedResultFreezesTheNextMatch()
    {
        var tid = await Scenario.CreateOngoingAsync(api, Name("Đóng băng"),
            Scenario.FcCaptains[4], Scenario.FcCaptains[5], Scenario.FcCaptains[6], Scenario.FcCaptains[7]);
        var semis = await SemisAsync(tid);
        var (m1, a1, b1) = (semis[0][0], semis[0][1], semis[0][2]);
        var (m2, a2, b2) = (semis[1][0], semis[1][1], semis[1][2]);
        var organizerId = await TestDb.ScalarAsync<int>("SELECT OrganizerAccountID FROM Tournament WHERE TournamentID=@t", ("@t", tid));

        // UC-28 A1: conflicting reports → the organizer (no referee assigned) is alerted.
        await (await (await api.As(await Scenario.CaptainEmailAsync(a1))).PostAsync($"/api/matches/{m1}/result/submission", Scenario.Report(1, 0))).OkJsonAsync();
        await (await (await api.As(await Scenario.CaptainEmailAsync(b1))).PostAsync($"/api/matches/{m1}/result/submission", Scenario.Report(1, 0))).OkJsonAsync();
        Assert.Equal("DISPUTED", await MatchStatus(m1));
        var d1 = await TestDb.ScalarAsync<int>("SELECT DisputeID FROM Dispute WHERE MatchID=@m ORDER BY DisputeID DESC LIMIT 1", ("@m", m1));
        Assert.Equal(1L, await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM Notification WHERE AccountID=@a AND NotificationType='DISPUTE' AND LinkUrl=@l",
            ("@a", organizerId), ("@l", "/result/dispute.html?id=" + d1)));

        // UC-30: semi 2 is verified and its winner advanced; a flag alerts the adjudicator and freezes the final.
        await Report(m2, a2, b2);
        var final = await FinalOfAsync(tid, a2, m2);
        await (await (await api.As(await Scenario.CaptainEmailAsync(b2))).PostAsJsonAsync($"/api/matches/{m2}/result/flag",
            new { category = "CHEATING", note = "Đội thắng dùng tài khoản thuê chơi hộ, có video kèm theo." })).OkJsonAsync();
        var d2 = await TestDb.ScalarAsync<int>("SELECT DisputeID FROM Dispute WHERE MatchID=@m ORDER BY DisputeID DESC LIMIT 1", ("@m", m2));
        Assert.Equal(1L, await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM Notification WHERE AccountID=@a AND Title='Trận bị cắm cờ nghi vấn' AND LinkUrl=@l",
            ("@a", organizerId), ("@l", "/result/dispute.html?id=" + d2)));

        await TestDb.ExecAsync("UPDATE `Match` SET ScheduledAt = UTC_TIMESTAMP() + INTERVAL 5 MINUTE, CheckInOpenAt = UTC_TIMESTAMP() - INTERVAL 10 MINUTE WHERE MatchID=@m", ("@m", final));
        var capA2 = await api.As(await Scenario.CaptainEmailAsync(a2));
        var checkin = await capA2.PostAsync($"/api/matches/{final}/ops/self-checkin", null);
        Assert.Equal(HttpStatusCode.Conflict, checkin.StatusCode);
        Assert.Equal(ResultService.FrozenMessage, (await checkin.ReadJsonAsync()).Str("message"));
        Assert.Equal(HttpStatusCode.Conflict, (await capA2.PostAsync($"/api/matches/{final}/result/submission", Scenario.Report(1, 0))).StatusCode);

        // After the ruling the final is no longer frozen.
        var org = await api.As(Scenario.Organizer);
        await (await org.GetAsync($"/api/disputes/{d2}")).OkJsonAsync();
        await (await org.PostAsJsonAsync($"/api/disputes/{d2}/force-update",
            new { scoreA = 1, scoreB = 0, isVoid = false, reason = "Video không chứng minh được việc thuê người chơi hộ." })).OkJsonAsync();
        Assert.NotEqual(HttpStatusCode.Conflict, (await capA2.PostAsync($"/api/matches/{final}/ops/self-checkin", null)).StatusCode);
    }

    // ---------------------------------------------------------------- UC-19 A3 / UC-33 A1 + UC-19 A1
    [LocalDbFact]
    public async Task RulingAfterCompletion_RecomputesPlacings()
    {
        var tid = await Scenario.CreateOngoingAsync(api, Name("Tính lại hạng"), Scenario.FcCaptains[0], Scenario.FcCaptains[1]);
        var (matchId, teamA, teamB) = await Scenario.FirstPlayableMatchAsync(tid);
        await Report(matchId, teamA, teamB);
        var org = await api.As(Scenario.Organizer);
        await (await org.PostAsJsonAsync($"/api/tournaments/{tid}/lifecycle/finish", new { })).OkJsonAsync();
        Assert.Equal("COMPLETED", await TestDb.ScalarAsync<string>("SELECT Status FROM Tournament WHERE TournamentID=@t", ("@t", tid)));
        Assert.Equal(1, await TestDb.ScalarAsync<int>("SELECT FinalRank FROM Registration WHERE TournamentID=@t AND TeamID=@x", ("@t", tid), ("@x", teamA)));

        await (await (await api.As(await Scenario.CaptainEmailAsync(teamB))).PostAsJsonAsync($"/api/matches/{matchId}/result/flag",
            new { category = "WRONG_SCORE", note = "Ảnh của đội thắng chụp ván đấu khác, có video ván thật." })).OkJsonAsync();
        var d = await TestDb.ScalarAsync<int>("SELECT DisputeID FROM Dispute WHERE MatchID=@m ORDER BY DisputeID DESC LIMIT 1", ("@m", matchId));
        await (await org.GetAsync($"/api/disputes/{d}")).OkJsonAsync();
        var ruled = await (await org.PostAsJsonAsync($"/api/disputes/{d}/force-update",
            new { scoreA = 0, scoreB = 1, isVoid = false, reason = "Video ván thật cho thấy đội B thắng." })).OkJsonAsync();
        Assert.Contains("tính lại", ruled.Str("message"));
        Assert.Equal(1, await TestDb.ScalarAsync<int>("SELECT FinalRank FROM Registration WHERE TournamentID=@t AND TeamID=@x", ("@t", tid), ("@x", teamB)));
        Assert.Equal(2, await TestDb.ScalarAsync<int>("SELECT FinalRank FROM Registration WHERE TournamentID=@t AND TeamID=@x", ("@t", tid), ("@x", teamA)));
        Assert.Equal("CHAMPION", await TestDb.ScalarAsync<string>("SELECT FinalPlacement FROM Registration WHERE TournamentID=@t AND TeamID=@x", ("@t", tid), ("@x", teamB)));
    }

    [LocalDbFact]
    public async Task DisqualifiedTeam_HistoryShowsTheTournamentMarkedDisqualified()
    {
        var tid = await Scenario.CreateOngoingAsync(api, Name("Lịch sử bị loại"), Scenario.FcCaptains[2], Scenario.FcCaptains[3]);
        var (matchId, teamA, _) = await Scenario.FirstPlayableMatchAsync(tid);
        await (await (await api.As(Scenario.Organizer)).PostAsJsonAsync($"/api/matches/{matchId}/ops/disqualify", new { teamId = teamA, reason = "Gian lận bằng phần mềm thứ ba." })).OkJsonAsync();
        var team = await (await api.Anonymous().GetAsync($"/api/teams/{teamA}")).OkJsonAsync();
        var row = team.Data().GetProperty("tournamentHistory").EnumerateArray().First(h => h.GetProperty("tournamentId").GetInt32() == tid);
        Assert.Equal("DISQUALIFIED", row.Str("registrationStatus"));
    }

    // ---------------------------------------------------------------- UC-38 A2 (DEF-08)
    [LocalDbFact]
    public async Task Leaderboard_EqualPoints_FewerTournamentsPlayedRankFirst()
    {
        var games = await TestDb.ScalarAsync<string>("SELECT GROUP_CONCAT(DISTINCT GameID) FROM vw_Leaderboard");
        foreach (var g in (games ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var rows = (await (await api.Anonymous().GetAsync($"/api/rankings?gameId={g}")).OkJsonAsync()).Data().EnumerateArray().ToList();
            for (var i = 1; i < rows.Count; i++)
            {
                var (p0, p1) = (rows[i - 1].GetProperty("achievementPoint").GetDecimal(), rows[i].GetProperty("achievementPoint").GetDecimal());
                Assert.True(p0 >= p1);
                if (p0 == p1)
                    Assert.True(rows[i - 1].GetProperty("tournamentPlayed").GetInt64() <= rows[i].GetProperty("tournamentPlayed").GetInt64());
            }
        }
    }

    // ---------------------------------------------------------------- UC-40 A1
    [LocalDbFact]
    public async Task BindingNotification_IsRecordedEvenWhenInAppNotificationsAreOff()
    {
        var org = await api.As(Scenario.Organizer);
        var tid = await Scenario.CreatePublishedAsync(org, Name("Thông báo ràng buộc"));
        await Scenario.OpenRegistrationAsync(tid);
        await Scenario.RegisterAndApproveAsync(api, org, tid, Scenario.FcCaptains[6]);
        var captain = await api.As(Scenario.FcCaptains[6]);
        var captainId = await TestDb.ScalarAsync<int>("SELECT AccountID FROM Account WHERE Email=@e", ("@e", Scenario.FcCaptains[6]));
        await (await captain.PutAsJsonAsync($"/api/profiles/{captainId}/notification-preferences", new { notifyInApp = false, notifyEmail = false })).OkJsonAsync();
        try
        {
            await (await org.PostAsJsonAsync($"/api/tournaments/{tid}/cancel", new { reason = "Không đủ đội đăng ký, ban tổ chức hủy giải." })).OkJsonAsync();
            Assert.Equal(1L, await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM Notification WHERE AccountID=@a AND Title='Giải đấu đã bị hủy' AND Body LIKE CONCAT('%', @n, '%')",
                ("@a", captainId), ("@n", await TestDb.ScalarAsync<string>("SELECT Name FROM Tournament WHERE TournamentID=@t", ("@t", tid)))));
            // The cancellation now uses the channel that the e-mail sender handles (DEF-06).
            Assert.Equal("IN_APP", await TestDb.ScalarAsync<string>("SELECT Channel FROM Notification WHERE AccountID=@a AND Title='Giải đấu đã bị hủy' ORDER BY NotificationID DESC LIMIT 1", ("@a", captainId)));
        }
        finally
        {
            await (await captain.PutAsJsonAsync($"/api/profiles/{captainId}/notification-preferences", new { notifyInApp = true, notifyEmail = true })).OkJsonAsync();
        }
    }

    // ---------------------------------------------------------------- UC-13 A4
    [LocalDbFact]
    public async Task TournamentNews_PublishedByOrganizer_ShownOnTournamentAndNewsPages()
    {
        var org = await api.As(Scenario.Organizer);
        var tid = await Scenario.CreatePublishedAsync(org, Name("Tin giải"));
        var url = $"/api/tournaments/{tid}/news";
        var empty = await org.PostAsJsonAsync(url, new { title = "", body = "Nội dung", status = "PUBLISHED" });
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        Assert.Equal("Vui lòng nhập đầy đủ thông tin bắt buộc.", (await empty.ReadJsonAsync()).Str("message"));   // E5
        var other = await Scenario.NewOrganizerAsync(api);
        Assert.Equal(HttpStatusCode.Forbidden, (await other.Client.PostAsJsonAsync(url, new { title = "Tin lạ", body = "Không phải BTC", status = "PUBLISHED" })).StatusCode);

        var title = "Lịch thi đấu vòng bảng " + DateTime.UtcNow.ToString("HHmmssfff");
        var id = (await (await org.PostAsJsonAsync(url, new { title, body = "Vòng bảng bắt đầu lúc 19 giờ thứ Bảy.", status = "PUBLISHED" })).OkJsonAsync()).Data().GetProperty("contentItemId").GetInt32();
        var draft = (await (await org.PostAsJsonAsync(url, new { title = "Bản nháp " + title, body = "Chưa đăng.", status = "DRAFT" })).OkJsonAsync()).Data().GetProperty("contentItemId").GetInt32();

        var pub = (await (await api.Anonymous().GetAsync(url)).OkJsonAsync()).Data().GetProperty("items").EnumerateArray().Select(i => i.GetProperty("contentItemId").GetInt32()).ToList();
        Assert.Contains(id, pub);
        Assert.DoesNotContain(draft, pub);
        Assert.Contains(title, (await (await api.Anonymous().GetAsync($"/api/news/{id}")).OkJsonAsync()).GetRawText());

        await (await org.PutAsJsonAsync($"{url}/{id}", new { title, body = "Đã ẩn.", status = "HIDDEN" })).OkJsonAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await api.Anonymous().GetAsync($"/api/news/{id}")).StatusCode);
    }

    // ---------------------------------------------------------------- NUI-NOT-01 / UC-41 E1 (templates)
    [LocalDbFact]
    public async Task NotificationTemplates_OnlyKnownVariables_AdminOnly()
    {
        var admin = await api.As("admin@etoms.local");
        var list = await (await admin.GetAsync("/api/admin/notification-templates")).OkJsonAsync();
        Assert.Equal(7, list.GetProperty("templates").GetArrayLength());
        Assert.Equal(HttpStatusCode.Forbidden, (await (await api.As(Scenario.Organizer)).GetAsync("/api/admin/notification-templates")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/admin/notification-templates/KHONG_CO", new { title = "Tiêu đề", body = "Nội dung mẫu", status = "HIDDEN" })).StatusCode);
        var bad = await admin.PutAsJsonAsync("/api/admin/notification-templates/NEWS", new { title = "{tieu_de}", body = "Xin chào {ho_ten}", status = "HIDDEN" });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Contains("{ho_ten}", (await bad.ReadJsonAsync()).Str("message"));
        await (await admin.PutAsJsonAsync("/api/admin/notification-templates/NEWS", new { title = "[ETOMS] {tieu_de}", body = "Xin chào {ten},\n{noi_dung}", status = "HIDDEN" })).OkJsonAsync();
        Assert.Equal("HIDDEN", await TestDb.ScalarAsync<string>("SELECT Status FROM ContentItem WHERE Kind='TEMPLATE' AND NotificationType='NEWS'"));
    }

    [Fact]
    public void TemplateRendering_UnknownValueOrMissingLink_SendsNothing()
    {
        Assert.Equal("Chào An: Kết quả", NotificationEmailInterceptor.RenderTemplate("Chào {ten}: {tieu_de}", "An", "Kết quả", "x", null));
        Assert.Null(NotificationEmailInterceptor.RenderTemplate("Chào {ho_ten}", "An", "t", "b", null));
        Assert.Null(NotificationEmailInterceptor.RenderTemplate("Xem: {lien_ket}", "An", "t", "b", null));
        Assert.Equal("Xem: https://etoms/x", NotificationEmailInterceptor.RenderTemplate("Xem: {lien_ket}", "An", "t", "b", "https://etoms/x"));
    }
}
