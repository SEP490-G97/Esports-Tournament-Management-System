using System.Net;
using System.Net.Http.Json;
using ETOMS_API.Tests.Integration.Infrastructure;

namespace ETOMS_API.Tests.Integration;

[Collection(ApiCollection.Name)]
public class MatchOperationsApiTests(ApiFixture api)
{
    private static string Name(string what) => $"Giải Kiểm Thử {what} {DateTime.UtcNow:HHmmssfff}";

    // Góp ý 29/11: chưa điểm danh hoặc chưa tới giờ thi đấu thì KHÔNG báo cáo tỉ số được; báo cáo bị từ chối không làm
    // trận đổi trạng thái (trước đây trận "chờ điểm danh" nhảy sang "chờ báo cáo", trọng tài mất phần điểm danh).
    [LocalDbFact]
    public async Task Report_RequiresCheckInAndKickOff()
    {
        var tid = await Scenario.CreateOngoingAsync(api, Name("Báo cáo sớm"), Scenario.FcCaptains[4], Scenario.FcCaptains[5]);
        var (matchId, teamA, teamB) = await Scenario.FirstPlayableMatchAsync(tid);
        var capA = await api.As(await Scenario.CaptainEmailAsync(teamA));
        async Task<HttpResponseMessage> Post()
        {
            var req = new HttpRequestMessage(HttpMethod.Post, $"/api/matches/{matchId}/result/submission") { Content = Scenario.Report(1, 0) };
            req.Headers.Add(TestMatchStartedStartupFilter.KeepPendingHeader, "1");
            return await capA.SendAsync(req);
        }

        await TestDb.ExecAsync("UPDATE `Match` SET Status='PENDING', TeamACheckedInAt=NULL, TeamBCheckedInAt=NULL WHERE MatchID=@m", ("@m", matchId));
        Assert.Equal(HttpStatusCode.Conflict, (await Post()).StatusCode);                       // chưa điểm danh
        var info = new HttpRequestMessage(HttpMethod.Get, $"/api/matches/{matchId}/result/submission");
        info.Headers.Add(TestMatchStartedStartupFilter.KeepPendingHeader, "1");
        Assert.False((await (await capA.SendAsync(info)).OkJsonAsync()).Data().GetProperty("canSubmit").GetBoolean());
        Assert.Equal("PENDING", await TestDb.ScalarAsync<string>("SELECT Status FROM `Match` WHERE MatchID=@m", ("@m", matchId)));

        await TestDb.ExecAsync("UPDATE `Match` SET Status='READY', TeamACheckedInAt=UTC_TIMESTAMP(), TeamBCheckedInAt=UTC_TIMESTAMP(), ScheduledAt=UTC_TIMESTAMP() + INTERVAL 10 MINUTE WHERE MatchID=@m", ("@m", matchId));
        Assert.Equal(HttpStatusCode.Conflict, (await Post()).StatusCode);                       // điểm danh rồi nhưng chưa tới giờ

        await TestDb.ExecAsync("UPDATE `Match` SET ScheduledAt=UTC_TIMESTAMP() - INTERVAL 1 MINUTE WHERE MatchID=@m", ("@m", matchId));
        await (await Post()).OkJsonAsync();                                                     // trận đã diễn ra → báo cáo được
    }

    [LocalDbFact]
    public async Task ConflictingReports_OpenDispute_ThenOrganizerRulesFinalScore()
    {
        var tid = await Scenario.CreateOngoingAsync(api, Name("Tranh chấp"), Scenario.FcCaptains[4], Scenario.FcCaptains[5]);
        var (matchId, teamA, teamB) = await Scenario.FirstPlayableMatchAsync(tid);
        var capA = await api.As(await Scenario.CaptainEmailAsync(teamA));
        var capB = await api.As(await Scenario.CaptainEmailAsync(teamB));
        var org = await api.As(Scenario.Organizer);

        await (await capA.PostAsync($"/api/matches/{matchId}/result/submission", Scenario.Report(1, 0))).OkJsonAsync();
        var hidden = (await (await capB.GetAsync($"/api/matches/{matchId}/result/evidence")).OkJsonAsync()).Data();
        Assert.False(hidden.GetProperty("isVisible").GetBoolean());

        await (await capB.PostAsync($"/api/matches/{matchId}/result/submission", Scenario.Report(1, 0))).OkJsonAsync();
        Assert.Equal("DISPUTED", await TestDb.ScalarAsync<string>("SELECT Status FROM `Match` WHERE MatchID=@m", ("@m", matchId)));
        var disputeId = await TestDb.ScalarAsync<int>("SELECT DisputeID FROM Dispute WHERE MatchID=@m ORDER BY DisputeID DESC LIMIT 1", ("@m", matchId));
        Assert.Equal("CONFLICTING_REPORT", await TestDb.ScalarAsync<string>("SELECT OpenReason FROM Dispute WHERE DisputeID=@d", ("@d", disputeId)));

        var queue = await (await org.GetAsync("/api/disputes")).OkJsonAsync();
        Assert.Contains($"\"disputeId\":{disputeId}", queue.GetRawText());

        var detail = (await (await org.GetAsync($"/api/disputes/{disputeId}")).OkJsonAsync()).Data();
        Assert.True(detail.GetProperty("canRule").GetBoolean());
        Assert.Equal(2, detail.GetProperty("reports").GetArrayLength());
        Assert.Equal("UNDER_REVIEW", await TestDb.ScalarAsync<string>("SELECT Status FROM Dispute WHERE DisputeID=@d", ("@d", disputeId)));

        var shortReason = await org.PostAsJsonAsync($"/api/disputes/{disputeId}/force-update", new { scoreA = 1, scoreB = 0, isVoid = false, reason = "ngắn" });
        Assert.Equal(HttpStatusCode.BadRequest, shortReason.StatusCode);

        Assert.False((await capA.PostAsJsonAsync($"/api/disputes/{disputeId}/force-update",
            new { scoreA = 1, scoreB = 0, isVoid = false, reason = "Đội trưởng tự phân xử cho mình thắng" })).IsSuccessStatusCode);

        await (await org.PostAsJsonAsync($"/api/disputes/{disputeId}/force-update",
            new { scoreA = 0, scoreB = 1, isVoid = false, reason = "Ảnh minh chứng của đội B cho thấy đội B thắng ván duy nhất." })).OkJsonAsync();
        Assert.Equal("VERIFIED", await TestDb.ScalarAsync<string>("SELECT Status FROM `Match` WHERE MatchID=@m", ("@m", matchId)));
        Assert.Equal(teamB, await TestDb.ScalarAsync<int>("SELECT WinnerTeamID FROM `Match` WHERE MatchID=@m", ("@m", matchId)));

        var evidence = (await (await api.Anonymous().GetAsync($"/api/matches/{matchId}/result/evidence")).OkJsonAsync()).Data();
        Assert.True(evidence.GetProperty("isVisible").GetBoolean());
        Assert.Equal(2, evidence.GetProperty("reports").GetArrayLength());
    }

    [LocalDbFact]
    public async Task OnlyCaptainsOfTheMatchCanReport()
    {
        var tid = await Scenario.CreateOngoingAsync(api, Name("Quyền báo cáo"), Scenario.FcCaptains[6], Scenario.FcCaptains[7]);
        var (matchId, _, _) = await Scenario.FirstPlayableMatchAsync(tid);
        var outsider = await api.As("dung.captain@demo.etoms");
        var res = await outsider.PostAsync($"/api/matches/{matchId}/result/submission", Scenario.Report(1, 0));
        Assert.False(res.IsSuccessStatusCode);
        Assert.NotEqual(HttpStatusCode.UnsupportedMediaType, res.StatusCode);
        Assert.Equal(0L, await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM MatchReport WHERE MatchID=@m", ("@m", matchId)));
    }

    [LocalDbFact]
    public async Task LiveScore_OrganizerEntersGame_PublicSeesIt_PlayerCannotEdit()
    {
        var tid = await Scenario.CreateOngoingAsync(api, Name("Tỉ số trực tiếp"), Scenario.FcCaptains[6], Scenario.FcCaptains[7]);
        var (matchId, teamA, teamB) = await Scenario.FirstPlayableMatchAsync(tid);
        var org = await api.As(Scenario.Organizer);

        var early = await org.PutAsJsonAsync($"/api/matches/{matchId}/live/games/1", new { scoreA = 1, scoreB = 0 });
        Assert.Equal(HttpStatusCode.BadRequest, early.StatusCode);
        Assert.Contains("điểm danh", (await early.ReadJsonAsync()).Str("message"));
        await Scenario.CheckInBothAsync(api, matchId, teamA, teamB);

        var player = await api.As(await Scenario.CaptainEmailAsync(teamA));
        var denied = await player.PutAsJsonAsync($"/api/matches/{matchId}/live/games/1", new { scoreA = 3, scoreB = 0 });
        Assert.False(denied.IsSuccessStatusCode);

        var negative = await org.PutAsJsonAsync($"/api/matches/{matchId}/live/games/1", new { scoreA = -1, scoreB = 0 });
        Assert.Equal(HttpStatusCode.BadRequest, negative.StatusCode);

        await (await org.PutAsJsonAsync($"/api/matches/{matchId}/live/games/1", new { scoreA = 2, scoreB = 1 })).OkJsonAsync();
        var live = (await (await api.Anonymous().GetAsync($"/api/matches/{matchId}/live")).OkJsonAsync()).Data();
        var game = live.GetProperty("games").EnumerateArray().Single(g => g.GetProperty("gameNo").GetInt32() == 1);
        Assert.Equal(2, game.GetProperty("scoreA").GetInt32());
        Assert.Equal(1, game.GetProperty("scoreB").GetInt32());
    }

    // Góp ý 04/12 (lo ngại của nhóm): đang có bên khác đổi trận (vd tiến trình hết hạn báo cáo đang chốt) thì xử thắng trắng phải
    // CHỜ, rồi thấy trạng thái đã đổi → trả câu báo 409, không ghi đè, không lỗi SQL.
    [LocalDbFact]
    public async Task Walkover_WaitsForConcurrentChange_ThenReturnsFriendlyConflict()
    {
        var tid = await Scenario.CreateOngoingAsync(api, Name("Xử thua đồng thời"), Scenario.FcCaptains[0], Scenario.FcCaptains[1]);
        var (matchId, teamA, teamB) = await Scenario.FirstPlayableMatchAsync(tid);
        await Scenario.CheckInBothAsync(api, matchId, teamA, teamB);
        var org = await api.As(Scenario.Organizer);

        var cs = new MySql.Data.MySqlClient.MySqlConnectionStringBuilder(TestDb.ConnectionString!) { Pooling = false }.ConnectionString;
        await using var conn = new MySql.Data.MySqlClient.MySqlConnection(cs);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await using (var lockCmd = new MySql.Data.MySqlClient.MySqlCommand("SELECT Status FROM `Match` WHERE MatchID=@m FOR UPDATE", conn, tx))
        {
            lockCmd.Parameters.AddWithValue("@m", matchId);
            await lockCmd.ExecuteScalarAsync();
        }

        var walkover = org.PostAsJsonAsync($"/api/matches/{matchId}/ops/walkover", new { winnerTeamId = teamA, reason = "Đội B vắng mặt." });
        await Task.Delay(1500);
        Assert.False(walkover.IsCompleted, "Xử thắng trắng phải chờ khóa dòng trận.");

        await using (var change = new MySql.Data.MySqlClient.MySqlCommand("UPDATE `Match` SET Status='DISPUTED' WHERE MatchID=@m", conn, tx))
        {
            change.Parameters.AddWithValue("@m", matchId);
            await change.ExecuteNonQueryAsync();
        }
        await tx.CommitAsync();

        var res = await walkover;
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        Assert.Contains("vừa được cập nhật", (await res.ReadJsonAsync()).GetRawText());
        Assert.Equal("DISPUTED", await TestDb.ScalarAsync<string>("SELECT Status FROM `Match` WHERE MatchID=@m", ("@m", matchId)));
    }

    // Góp ý 04/12: đã nhập tỉ số ván sau thì ván trước đã chốt, chỉ ván cuối cùng còn sửa được.
    [LocalDbFact]
    public async Task LiveScore_EarlierGameLocked_AfterNextGameEntered()
    {
        var tid = await Scenario.CreateOngoingAsync(api, Name("Chốt ván trước"), Scenario.FcCaptains[6], Scenario.FcCaptains[7]);
        var (matchId, teamA, teamB) = await Scenario.FirstPlayableMatchAsync(tid);
        await TestDb.ExecAsync("UPDATE `Match` SET BestOf=5 WHERE MatchID=@m", ("@m", matchId));
        await Scenario.CheckInBothAsync(api, matchId, teamA, teamB);
        var org = await api.As(Scenario.Organizer);

        await (await org.PutAsJsonAsync($"/api/matches/{matchId}/live/games/1", new { scoreA = 3, scoreB = 2 })).OkJsonAsync();
        await (await org.PutAsJsonAsync($"/api/matches/{matchId}/live/games/1", new { scoreA = 3, scoreB = 1 })).OkJsonAsync();   // chưa có ván 2: còn sửa được
        await (await org.PutAsJsonAsync($"/api/matches/{matchId}/live/games/2", new { scoreA = 4, scoreB = 5 })).OkJsonAsync();

        var locked = await org.PutAsJsonAsync($"/api/matches/{matchId}/live/games/1", new { scoreA = 1, scoreB = 2 });
        Assert.Equal(HttpStatusCode.BadRequest, locked.StatusCode);
        Assert.Contains("đã chốt", (await locked.ReadJsonAsync()).GetRawText());

        await (await org.PutAsJsonAsync($"/api/matches/{matchId}/live/games/2", new { scoreA = 4, scoreB = 6 })).OkJsonAsync();   // ván cuối vẫn sửa được
        await (await org.PutAsJsonAsync($"/api/matches/{matchId}/live/games/3", new { scoreA = 2, scoreB = 0 })).OkJsonAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await org.PutAsJsonAsync($"/api/matches/{matchId}/live/games/2", new { scoreA = 9, scoreB = 0 })).StatusCode);

        Assert.Equal(1, await TestDb.ScalarAsync<int>("SELECT ScoreB FROM MatchGame WHERE MatchID=@m AND GameNo=1", ("@m", matchId)));
        Assert.Equal(6, await TestDb.ScalarAsync<int>("SELECT ScoreB FROM MatchGame WHERE MatchID=@m AND GameNo=2", ("@m", matchId)));
    }

    [LocalDbFact]
    public async Task Livestream_ValidLinkIsEmbedded_HttpLinkRejected_ThenDeleted()
    {
        var org = await api.As(Scenario.Organizer);
        var tid = await Scenario.CreatePublishedAsync(org, Name("Livestream"));

        var bad = await org.PostAsJsonAsync($"/api/tournaments/{tid}/livestreams", new { streamUrl = "http://www.youtube.com/watch?v=dQw4w9WgXcQ", title = "Kênh chính" });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Contains("https://", (await bad.ReadJsonAsync()).Str("message"));

        var created = (await (await org.PostAsJsonAsync($"/api/tournaments/{tid}/livestreams",
            new { streamUrl = "https://www.youtube.com/watch?v=dQw4w9WgXcQ", title = "Kênh chính" })).OkJsonAsync()).Data();
        Assert.Equal("YOUTUBE", created.Str("platform"));
        Assert.Equal("https://www.youtube.com/embed/dQw4w9WgXcQ", created.Str("embedUrl"));
        var id = created.GetProperty("livestreamId").GetInt32();

        var outsider = await api.As("btc.ha@demo.etoms");
        Assert.False((await outsider.DeleteAsync($"/api/tournaments/{tid}/livestreams/{id}")).IsSuccessStatusCode);

        var list = await (await api.Anonymous().GetAsync($"/api/tournaments/{tid}/livestreams")).OkJsonAsync();
        Assert.Contains("dQw4w9WgXcQ", list.GetRawText());

        await (await org.DeleteAsync($"/api/tournaments/{tid}/livestreams/{id}")).OkJsonAsync();
        Assert.Equal(0L, await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM Livestream WHERE LivestreamID=@l", ("@l", id)));
    }

    [LocalDbFact]
    public async Task MatchChat_CaptainPosts_OrganizerReads_OutsiderBlocked()
    {
        var tid = await Scenario.CreateOngoingAsync(api, Name("Chat trận"), Scenario.FcCaptains[4], Scenario.FcCaptains[5]);
        var (matchId, teamA, teamB) = await Scenario.FirstPlayableMatchAsync(tid);
        var cap = await api.As(await Scenario.CaptainEmailAsync(teamA));

        var closed = await cap.PostAsJsonAsync($"/api/matches/{matchId}/ops/chat", new { content = "Gửi trước khi điểm danh" });
        Assert.Equal(HttpStatusCode.BadRequest, closed.StatusCode);
        Assert.Contains("điểm danh", (await closed.ReadJsonAsync()).Str("message"));

        await Scenario.CheckInBothAsync(api, matchId, teamA, teamB);
        Assert.Equal("READY", await TestDb.ScalarAsync<string>("SELECT Status FROM `Match` WHERE MatchID=@m", ("@m", matchId)));

        Assert.Equal(HttpStatusCode.BadRequest, (await cap.PostAsJsonAsync($"/api/matches/{matchId}/ops/chat", new { content = "" })).StatusCode);
        await (await cap.PostAsJsonAsync($"/api/matches/{matchId}/ops/chat", new { content = "Đội A đã sẵn sàng vào phòng." })).OkJsonAsync();

        var chat = await (await (await api.As(Scenario.Organizer)).GetAsync($"/api/matches/{matchId}/ops/chat")).OkJsonAsync();
        Assert.Contains("Đội A đã sẵn sàng vào phòng.", chat.GetRawText());

        var outsider = await api.As("dung.captain@demo.etoms");
        Assert.False((await outsider.PostAsJsonAsync($"/api/matches/{matchId}/ops/chat", new { content = "Tin nhắn lạ" })).IsSuccessStatusCode);
    }

    [LocalDbFact]
    public async Task Walkover_OrganizerAwardsWin_MatchClosed()
    {
        var tid = await Scenario.CreateOngoingAsync(api, Name("Xử thắng"), Scenario.FcCaptains[6], Scenario.FcCaptains[7]);
        var (matchId, teamA, _) = await Scenario.FirstPlayableMatchAsync(tid);
        var org = await api.As(Scenario.Organizer);

        var noReason = await org.PostAsJsonAsync($"/api/matches/{matchId}/ops/walkover", new { winnerTeamId = teamA, reason = "" });
        Assert.Equal(HttpStatusCode.BadRequest, noReason.StatusCode);

        await (await org.PostAsJsonAsync($"/api/matches/{matchId}/ops/walkover",
            new { winnerTeamId = teamA, reason = "Đội B không có mặt sau 15 phút kể từ giờ thi đấu." })).OkJsonAsync();
        Assert.Equal("WALKOVER", await TestDb.ScalarAsync<string>("SELECT Status FROM `Match` WHERE MatchID=@m", ("@m", matchId)));
        Assert.Equal(teamA, await TestDb.ScalarAsync<int>("SELECT WinnerTeamID FROM `Match` WHERE MatchID=@m", ("@m", matchId)));
    }
}

[Collection(ApiCollection.Name)]
public class RegistrationAndTournamentApiTests(ApiFixture api)
{
    private static string Name(string what) => $"Giải Kiểm Thử {what} {DateTime.UtcNow:HHmmssfff}";

    [LocalDbFact]
    public async Task Captain_WithdrawsPendingRegistration_ThenCanRegisterAgain()
    {
        var org = await api.As(Scenario.Organizer);
        var tid = await Scenario.CreatePublishedAsync(org, Name("Rút đơn"));
        await Scenario.OpenRegistrationAsync(tid);
        var cap = await api.As(Scenario.FcCaptains[0]);

        var regId = (await (await Scenario.RegisterAsync(cap, tid)).OkJsonAsync()).Data().GetProperty("registrationId").GetInt32();
        await (await cap.PostAsync($"/api/registrations/{regId}/withdraw", null)).OkJsonAsync();
        Assert.Equal("WITHDRAWN", await TestDb.ScalarAsync<string>("SELECT Status FROM Registration WHERE RegistrationID=@r", ("@r", regId)));

        var again = (await (await Scenario.RegisterAsync(cap, tid)).OkJsonAsync()).Data();
        Assert.Equal("PENDING", again.Str("status"));
    }

    [LocalDbFact]
    public async Task Organizer_RejectsWithReason_CaptainIsNotified()
    {
        var org = await api.As(Scenario.Organizer);
        var tid = await Scenario.CreatePublishedAsync(org, Name("Từ chối"));
        await Scenario.OpenRegistrationAsync(tid);
        var cap = await api.As(Scenario.FcCaptains[1]);
        var captainId = await TestDb.ScalarAsync<int>("SELECT AccountID FROM Account WHERE Email=@e", ("@e", Scenario.FcCaptains[1]));
        var before = await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM Notification WHERE AccountID=@a", ("@a", captainId));

        var regId = (await (await Scenario.RegisterAsync(cap, tid)).OkJsonAsync()).Data().GetProperty("registrationId").GetInt32();
        await (await org.PostAsJsonAsync($"/api/tournaments/{tid}/registrations/{regId}/review",
            new { decision = "REJECT", reason = "Đội hình chưa đủ tên trong game theo thể lệ." })).OkJsonAsync();

        Assert.Equal("REJECTED", await TestDb.ScalarAsync<string>("SELECT Status FROM Registration WHERE RegistrationID=@r", ("@r", regId)));
        Assert.True(await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM Notification WHERE AccountID=@a", ("@a", captainId)) > before);

        var unread = await (await cap.GetAsync("/api/notifications/unread-count")).OkJsonAsync();
        Assert.True(unread.GetProperty("unread").GetInt32() > 0);
        await (await cap.PostAsync("/api/notifications/read-all", null)).OkJsonAsync();
        Assert.Equal(0, (await (await cap.GetAsync("/api/notifications/unread-count")).OkJsonAsync()).GetProperty("unread").GetInt32());
    }

    [LocalDbFact]
    public async Task FullTournament_NextRegistrationGoesToWaitlist()
    {
        var org = await api.As(Scenario.Organizer);
        var tid = await Scenario.CreatePublishedAsync(org, Name("Hàng đợi"), maxTeams: 4);
        await Scenario.OpenRegistrationAsync(tid);
        foreach (var c in Scenario.FcCaptains.Take(4)) await Scenario.RegisterAndApproveAsync(api, org, tid, c);

        var fifth = (await (await Scenario.RegisterAsync(await api.As(Scenario.FcCaptains[4]), tid)).OkJsonAsync()).Data();
        Assert.Equal("WAITLISTED", fifth.Str("status"));
        Assert.Equal(1, fifth.GetProperty("waitlistPosition").GetInt32());

        var list = (await (await org.GetAsync($"/api/tournaments/{tid}/registrations")).OkJsonAsync()).Data();
        Assert.Equal(0, list.GetProperty("availableSlots").GetInt32());
        Assert.Equal(1, list.GetProperty("waitlistCount").GetInt32());
    }

    [LocalDbFact]
    public async Task CancelTournament_RequiresReason_ThenStatusCancelledAndPublicSeesReason()
    {
        var org = await api.As(Scenario.Organizer);
        var tid = await Scenario.CreatePublishedAsync(org, Name("Hủy giải"));

        Assert.Equal(HttpStatusCode.BadRequest, (await org.PostAsJsonAsync($"/api/tournaments/{tid}/cancel", new { reason = "" })).StatusCode);
        Assert.False((await (await api.As("btc.ha@demo.etoms")).PostAsJsonAsync($"/api/tournaments/{tid}/cancel", new { reason = "Không phải giải của tôi" })).IsSuccessStatusCode);

        await (await org.PostAsJsonAsync($"/api/tournaments/{tid}/cancel", new { reason = "Không đủ nhà tài trợ để tổ chức." })).OkJsonAsync();
        Assert.Equal("CANCELLED", await TestDb.ScalarAsync<string>("SELECT Status FROM Tournament WHERE TournamentID=@t", ("@t", tid)));
        Assert.Equal("Không đủ nhà tài trợ để tổ chức.", await TestDb.ScalarAsync<string>("SELECT CancelReason FROM Tournament WHERE TournamentID=@t", ("@t", tid)));

        Assert.Equal(HttpStatusCode.Conflict, (await (await api.As(Scenario.FcCaptains[0])).GetAsync($"/api/tournaments/{tid}/registration-options")).StatusCode);
    }

    [LocalDbFact]
    public async Task CloneTournament_CreatesNewDraftWithSameFormat()
    {
        var org = await api.As(Scenario.Organizer);
        var source = await Scenario.CreatePublishedAsync(org, Name("Gốc nhân bản"));
        var now = DateTime.UtcNow;
        var name = Name("Bản sao");

        var res = await org.PostAsJsonAsync($"/api/tournaments/{source}/clone",
            new { name, regOpenAt = now.AddDays(5), regCloseAt = now.AddDays(7), startAt = now.AddDays(8) });
        await res.OkJsonAsync();

        var cloneId = await TestDb.ScalarAsync<int>("SELECT TournamentID FROM Tournament WHERE Name=@n", ("@n", name));
        Assert.Equal("DRAFT", await TestDb.ScalarAsync<string>("SELECT Status FROM Tournament WHERE TournamentID=@t", ("@t", cloneId)));
        Assert.Equal(await TestDb.ScalarAsync<string>("SELECT Format FROM Tournament WHERE TournamentID=@t", ("@t", source)),
            await TestDb.ScalarAsync<string>("SELECT Format FROM Tournament WHERE TournamentID=@t", ("@t", cloneId)));
    }

    [LocalDbFact]
    public async Task Step2_RegistrationWindowUnder24Hours_IsRejectedWithVietnameseMessage()
    {
        var org = await api.As(Scenario.Organizer);
        var tid = (await (await org.PostAsJsonAsync("/api/TournamentSetup/step1", new
        {
            name = Name("Mốc sai"), description = "Kiểm tra mốc thời gian.", organizerName = "CLB", organizationId = Scenario.OrganizationId,
            location = "Trực tuyến", contactInfo = Scenario.Organizer, gameId = Scenario.FcOnline, format = "SINGLE_ELIMINATION", hasThirdPlaceMatch = false
        })).OkJsonAsync()).GetProperty("tournamentId").GetInt32();
        var now = DateTime.UtcNow;
        var res = await org.PutAsJsonAsync($"/api/TournamentSetup/{tid}/step2-timeline", new
        {
            registrationOpenDate = now.AddHours(1), registrationCloseDate = now.AddHours(10),
            tournamentStartDate = now.AddDays(2), tournamentEndDate = now.AddDays(3), maxTeams = 4
        });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Contains("ít nhất 1 ngày", await res.Content.ReadAsStringAsync());
    }

    [LocalDbFact]
    public async Task Organizer_NotInApprovedOrganization_CannotCreateTournament()
    {
        var res = await (await api.As("btc.nam@demo.etoms")).PostAsJsonAsync("/api/TournamentSetup/step1", new
        {
            name = Name("Đơn vị bị đình chỉ"), description = "x", organizerName = "Đội Sự kiện Giờ Vàng", organizationId = 6,
            location = "Trực tuyến", contactInfo = "btc.nam@demo.etoms", gameId = Scenario.FcOnline, format = "SINGLE_ELIMINATION", hasThirdPlaceMatch = false
        });
        Assert.False(res.IsSuccessStatusCode);
        Assert.NotEqual(HttpStatusCode.UnsupportedMediaType, res.StatusCode);
    }

    [LocalDbFact]
    public async Task Player_CannotCreateTournament()
    {
        var res = await (await api.As("dung.captain@demo.etoms")).PostAsJsonAsync("/api/TournamentSetup/step1", new
        {
            name = Name("Tuyển thủ tạo"), description = "x", organizerName = "x", location = "x", contactInfo = "x",
            gameId = Scenario.FcOnline, format = "SINGLE_ELIMINATION"
        });
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
    }
}
