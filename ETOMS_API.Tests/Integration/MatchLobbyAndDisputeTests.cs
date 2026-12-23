using System.Net;
using System.Net.Http.Json;
using ETOMS_API.Tests.Integration.Infrastructure;

namespace ETOMS_API.Tests.Integration;

[Collection(ApiCollection.Name)]
public class MatchLobbyAndDisputeTests(ApiFixture api)
{
    private static string Name(string what) => $"Giải Kiểm Thử {what} {DateTime.UtcNow:HHmmssfff}";
    private static Task<string?> Status(int matchId) => TestDb.ScalarAsync<string>("SELECT Status FROM `Match` WHERE MatchID=@m", ("@m", matchId));

    private async Task<(int Tid, int MatchId, int TeamA, int TeamB, HttpClient CapA, HttpClient CapB, HttpClient Org)> OngoingMatch(string what, int pair)
    {
        var tid = await Scenario.CreateOngoingAsync(api, Name(what), Scenario.FcCaptains[pair], Scenario.FcCaptains[pair + 1]);
        var (m, a, b) = await Scenario.FirstPlayableMatchAsync(tid);
        return (tid, m, a, b, await api.As(await Scenario.CaptainEmailAsync(a)), await api.As(await Scenario.CaptainEmailAsync(b)), await api.As(Scenario.Organizer));
    }

    private static async Task ReportBoth(HttpClient capA, HttpClient capB, int matchId, int aWins)
    {
        await (await capA.PostAsync($"/api/matches/{matchId}/result/submission", Scenario.Report(aWins, 1 - aWins))).OkJsonAsync();
        await (await capB.PostAsync($"/api/matches/{matchId}/result/submission", Scenario.Report(1 - aWins, aWins))).OkJsonAsync();
    }

    // Góp ý 04/12: trọng tài ghi 2-0 ở Tỉ số trực tiếp, hai đội cùng báo 2-1 → KHÔNG tự xác nhận, mở tranh chấp.
    [LocalDbFact]
    public async Task ReportsAgree_ButDifferFromRefereeLiveScore_OpensDispute()
    {
        var (_, matchId, teamA, teamB, capA, capB, org) = await OngoingMatch("Lệch trọng tài", 2);
        await TestDb.ExecAsync("UPDATE `Match` SET BestOf=3 WHERE MatchID=@m", ("@m", matchId));
        await Scenario.CheckInBothAsync(api, matchId, teamA, teamB);
        await (await org.PutAsJsonAsync($"/api/matches/{matchId}/live/games/1", new { scoreA = 3, scoreB = 1 })).OkJsonAsync();
        await (await org.PutAsJsonAsync($"/api/matches/{matchId}/live/games/2", new { scoreA = 2, scoreB = 0 })).OkJsonAsync();

        await (await capA.PostAsync($"/api/matches/{matchId}/result/submission", Scenario.Report(2, 1))).OkJsonAsync();
        var last = await (await capB.PostAsync($"/api/matches/{matchId}/result/submission", Scenario.Report(1, 2))).OkJsonAsync();
        Assert.Contains("chưa khớp", last.GetRawText());

        Assert.Equal("DISPUTED", await Status(matchId));
        Assert.Equal(1L, await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM Dispute WHERE MatchID=@m AND OpenReason='CONFLICTING_REPORT' AND Status='OPEN'", ("@m", matchId)));
        Assert.Null(await TestDb.ScalarAsync<int?>("SELECT WinnerTeamID FROM `Match` WHERE MatchID=@m", ("@m", matchId)));
    }

    // Góp ý 09/12: trận có trọng tài — đội trưởng chỉ báo cáo được sau khi trọng tài nhập xong tỉ số các ván (một đội thắng đủ).
    [LocalDbFact]
    public async Task Report_OpensOnlyAfterRefereeFinishesLiveScore()
    {
        var (_, matchId, teamA, teamB, capA, _, org) = await OngoingMatch("Chờ trọng tài", 6);
        var orgId = await TestDb.ScalarAsync<int>("SELECT AccountID FROM Account WHERE Email=@e", ("@e", Scenario.Organizer));
        await TestDb.ExecAsync("UPDATE `Match` SET BestOf=3, RefereeAccountID=@r WHERE MatchID=@m", ("@r", orgId), ("@m", matchId));
        await Scenario.CheckInBothAsync(api, matchId, teamA, teamB);

        async Task<(bool Can, string? Reason)> Page()
        {
            var p = await (await capA.GetAsync($"/api/matches/{matchId}/result/submission")).OkJsonAsync();
            var d = p.TryGetProperty("data", out var x) ? x : p;
            return (d.GetProperty("canSubmit").GetBoolean(), d.Str("cannotSubmitReason"));
        }
        var (can, reason) = await Page();
        Assert.False(can);
        Assert.Contains("Trọng tài chưa nhập tỉ số", reason);
        var early = await capA.PostAsync($"/api/matches/{matchId}/result/submission", Scenario.Report(2, 0));
        Assert.Equal(System.Net.HttpStatusCode.Conflict, early.StatusCode);

        await (await org.PutAsJsonAsync($"/api/matches/{matchId}/live/games/1", new { scoreA = 3, scoreB = 1 })).OkJsonAsync();
        (can, reason) = await Page();
        Assert.False(can);
        Assert.Contains("(1–0)", reason);
        var detail = (await (await capA.GetAsync($"/api/matches/{matchId}/ops")).OkJsonAsync());
        Assert.False(string.IsNullOrEmpty((detail.TryGetProperty("data", out var dd) ? dd : detail).Str("reportWaitReason")));

        // Thắng 2 ván đầu của Bo3: loạt đã phân định, ván 3 không đánh → mở báo cáo.
        await (await org.PutAsJsonAsync($"/api/matches/{matchId}/live/games/2", new { scoreA = 2, scoreB = 0 })).OkJsonAsync();
        (can, _) = await Page();
        Assert.True(can);
        await (await capA.PostAsync($"/api/matches/{matchId}/result/submission", Scenario.Report(2, 0))).OkJsonAsync();
        Assert.Equal("WAITING_REPORT", await Status(matchId));
    }

    // Góp ý 04/12: trận xong (trọng tài nhập ván quyết định) thì đội chưa nộp chỉ còn 15 phút; xóa ván quyết định thì hạn trả lại như lịch.
    [LocalDbFact]
    public async Task ReportDeadline_ShortensTo15Minutes_WhenMatchFinishes()
    {
        var (_, matchId, teamA, teamB, capA, _, org) = await OngoingMatch("Hạn sau trận", 4);
        await TestDb.ExecAsync("UPDATE `Match` SET BestOf=3, ReportDeadlineAt = UTC_TIMESTAMP() + INTERVAL 3 HOUR WHERE MatchID=@m", ("@m", matchId));
        await Scenario.CheckInBothAsync(api, matchId, teamA, teamB);
        Task<long> SecondsLeft() => TestDb.ScalarAsync<long>("SELECT TIMESTAMPDIFF(SECOND, UTC_TIMESTAMP(), ReportDeadlineAt) FROM `Match` WHERE MatchID=@m", ("@m", matchId));

        await (await org.PutAsJsonAsync($"/api/matches/{matchId}/live/games/1", new { scoreA = 3, scoreB = 1 })).OkJsonAsync();
        Assert.True(await SecondsLeft() > 3600, "Chưa phân định loạt BO3 thì hạn chưa đổi.");

        await (await org.PutAsJsonAsync($"/api/matches/{matchId}/live/games/2", new { scoreA = 2, scoreB = 0 })).OkJsonAsync();
        var left = await SecondsLeft();
        Assert.InRange(left, 13 * 60, 16 * 60);
        var capBId = await TestDb.ScalarAsync<int>("SELECT CaptainAccountID FROM Team WHERE TeamID=@t", ("@t", teamB));
        Assert.True(await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM Notification WHERE AccountID=@a AND LinkUrl=@l AND Title LIKE 'Trận đã kết thúc%'",
            ("@a", capBId), ("@l", "/result/submit.html?matchId=" + matchId)) >= 1);

        // Đội A nộp sau đó: hạn không bị kéo dài.
        await (await capA.PostAsync($"/api/matches/{matchId}/result/submission", Scenario.Report(2, 0))).OkJsonAsync();
        Assert.InRange(await SecondsLeft(), 13 * 60, 16 * 60);
        Assert.Equal("WAITING_REPORT", await Status(matchId));
    }

    [LocalDbFact]
    public async Task Lobby_ManualCheckIn_Room_ChatReport_Substitution()
    {
        var (_, matchId, teamA, teamB, capA, capB, org) = await OngoingMatch("Phòng chờ", 0);
        await TestDb.ExecAsync(@"UPDATE `Match` SET ScheduledAt = UTC_TIMESTAMP() + INTERVAL 5 MINUTE, CheckInOpenAt = UTC_TIMESTAMP() - INTERVAL 10 MINUTE WHERE MatchID=@m", ("@m", matchId));
        await (await capA.GetAsync($"/api/matches/{matchId}/ops")).OkJsonAsync();

        Assert.False((await capA.PostAsJsonAsync($"/api/matches/{matchId}/ops/checkin", new { teamSide = "B", reason = "Đội trưởng tự điểm danh hộ" })).IsSuccessStatusCode);
        await (await org.PostAsJsonAsync($"/api/matches/{matchId}/ops/checkin", new { teamSide = "A", reason = "Đội A báo lỗi mạng, BTC xác nhận có mặt." })).OkJsonAsync();
        Assert.NotNull(await TestDb.ScalarAsync<DateTime?>("SELECT TeamACheckedInAt FROM `Match` WHERE MatchID=@m", ("@m", matchId)));
        await (await capB.PostAsync($"/api/matches/{matchId}/ops/self-checkin", null)).OkJsonAsync();
        Assert.Equal("READY", await Status(matchId));

        // Góp ý 25/11: chỉ trọng tài / BTC nhập và sửa mã phòng; cả hai đội trưởng chỉ xem (sao chép).
        Assert.Equal(HttpStatusCode.Forbidden, (await capB.PutAsJsonAsync($"/api/matches/{matchId}/ops/room", new { roomCode = "SAI", roomPassword = "1" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await capA.PutAsJsonAsync($"/api/matches/{matchId}/ops/room", new { roomCode = "SAI", roomPassword = "1" })).StatusCode);
        await (await org.PutAsJsonAsync($"/api/matches/{matchId}/ops/room", new { roomCode = "ETOMS-123", roomPassword = "2468" })).OkJsonAsync();
        Assert.Equal("ETOMS-123", await TestDb.ScalarAsync<string>("SELECT RoomCode FROM `Match` WHERE MatchID=@m", ("@m", matchId)));
        var capView = await (await capA.GetAsync($"/api/matches/{matchId}/ops")).OkJsonAsync();
        Assert.Equal("ETOMS-123", capView.GetProperty("roomCode").GetString());
        Assert.False(capView.GetProperty("canSetRoom").GetBoolean());

        await (await capA.PostAsJsonAsync($"/api/matches/{matchId}/ops/chat", new { content = "Phòng ETOMS-123 đã mở." })).OkJsonAsync();
        var msgId = await TestDb.ScalarAsync<long>("SELECT MatchChatMessageID FROM MatchChatMessage WHERE MatchID=@m ORDER BY MatchChatMessageID DESC LIMIT 1", ("@m", matchId));
        Assert.False((await capA.PostAsJsonAsync($"/api/matches/{matchId}/ops/chat/{msgId}/report", new { note = "Tự báo cáo" })).IsSuccessStatusCode);
        await (await capB.PostAsJsonAsync($"/api/matches/{matchId}/ops/chat/{msgId}/report", new { note = "Tin nhắn gây hiểu nhầm." })).OkJsonAsync();

        var outId = await TestDb.ScalarAsync<int>("SELECT rl.AccountID FROM RegistrationLineup rl JOIN Registration r ON r.RegistrationID=rl.RegistrationID JOIN `Match` m ON m.TournamentID=r.TournamentID WHERE m.MatchID=@m AND r.TeamID=@t AND rl.Slot='STARTER' ORDER BY rl.AccountID DESC LIMIT 1", ("@m", matchId), ("@t", teamA));
        var inId = await TestDb.ScalarAsync<int>("SELECT rl.AccountID FROM RegistrationLineup rl JOIN Registration r ON r.RegistrationID=rl.RegistrationID JOIN `Match` m ON m.TournamentID=r.TournamentID WHERE m.MatchID=@m AND r.TeamID=@t AND rl.Slot='SUBSTITUTE' LIMIT 1", ("@m", matchId), ("@t", teamA));
        Assert.False((await capB.PostAsJsonAsync($"/api/matches/{matchId}/ops/substitute-requests", new { teamId = teamA, outAccountId = outId, inAccountId = inId, reason = "Đội khác xin hộ" })).IsSuccessStatusCode);
        await (await capA.PostAsJsonAsync($"/api/matches/{matchId}/ops/substitute-requests", new { teamId = teamA, outAccountId = outId, inAccountId = inId, reason = "Tuyển thủ chính bị ốm." })).OkJsonAsync();
        var list = await (await org.GetAsync($"/api/matches/{matchId}/ops/substitute-requests")).OkJsonAsync();
        var reqId = await TestDb.ScalarAsync<int>("SELECT MatchRequestID FROM MatchRequest WHERE MatchID=@m AND RequestKind='SUBSTITUTION' ORDER BY MatchRequestID DESC LIMIT 1", ("@m", matchId));
        Assert.Contains(reqId.ToString(), list.GetRawText());
        await (await org.PostAsJsonAsync($"/api/matches/{matchId}/ops/substitute-requests/{reqId}/decide", new { approve = true })).OkJsonAsync();
        Assert.Equal("APPROVED", await TestDb.ScalarAsync<string>("SELECT Status FROM MatchRequest WHERE MatchRequestID=@r", ("@r", reqId)));
        Assert.False((await org.PostAsJsonAsync($"/api/matches/{matchId}/ops/substitute-requests/{reqId}/decide", new { approve = false })).IsSuccessStatusCode);
    }

    [LocalDbFact]
    public async Task Rematch_ThenForfeitByCaptain()
    {
        var (_, matchId, teamA, teamB, capA, _, org) = await OngoingMatch("Đấu lại", 2);
        Assert.False((await capA.PostAsJsonAsync($"/api/matches/{matchId}/ops/rematch", new { reason = "Đội tự xin đấu lại" })).IsSuccessStatusCode);
        await (await org.PostAsJsonAsync($"/api/matches/{matchId}/ops/rematch", new { reason = "Máy chủ game gặp sự cố giữa trận." })).OkJsonAsync();
        Assert.NotEqual("VERIFIED", await Status(matchId));

        Assert.False((await capA.PostAsJsonAsync($"/api/matches/{matchId}/ops/forfeit", new { teamId = teamB, reason = "Bỏ cuộc hộ đội bạn" })).IsSuccessStatusCode);
        await (await capA.PostAsJsonAsync($"/api/matches/{matchId}/ops/forfeit", new { teamId = teamA, reason = "Đội thiếu người do trùng lịch thi." })).OkJsonAsync();
        Assert.Equal("WALKOVER", await Status(matchId));
        Assert.Equal(teamB, await TestDb.ScalarAsync<int>("SELECT WinnerTeamID FROM `Match` WHERE MatchID=@m", ("@m", matchId)));
    }

    [LocalDbFact]
    public async Task Disqualify_AwardsWinToOpponent()
    {
        var (tid, matchId, teamA, teamB, _, _, org) = await OngoingMatch("Tước quyền", 4);
        Assert.Equal(HttpStatusCode.BadRequest, (await org.PostAsJsonAsync($"/api/matches/{matchId}/ops/disqualify", new { teamId = teamA, reason = "" })).StatusCode);
        await (await org.PostAsJsonAsync($"/api/matches/{matchId}/ops/disqualify", new { teamId = teamA, reason = "Sử dụng tài khoản của người khác." })).OkJsonAsync();
        Assert.Equal("WALKOVER", await Status(matchId));
        Assert.Equal(teamB, await TestDb.ScalarAsync<int>("SELECT WinnerTeamID FROM `Match` WHERE MatchID=@m", ("@m", matchId)));
        Assert.Equal(1L, await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM Penalty WHERE TournamentID=@t AND TeamID=@x AND Severity='DISQUALIFICATION' AND Status='ACTIVE'", ("@t", tid), ("@x", teamA)));
        // UC-24 postcondition (round 2 observation OBS-02, fixed in round 3): the team is out of the tournament.
        Assert.Equal("DISQUALIFIED", await TestDb.ScalarAsync<string>("SELECT Status FROM Registration WHERE TournamentID=@t AND TeamID=@x", ("@t", tid), ("@x", teamA)));
    }

    [LocalDbFact]
    public async Task VerifiedResult_History_Flag_Ruling_Appeal_Decision()
    {
        var (_, matchId, teamA, teamB, capA, capB, org) = await OngoingMatch("Khiếu nại", 6);
        await ReportBoth(capA, capB, matchId, aWins: 1);
        Assert.Equal("VERIFIED", await Status(matchId));
        Assert.Contains("AUTO_VERIFY", (await (await api.Anonymous().GetAsync($"/api/matches/{matchId}/result/history")).OkJsonAsync()).GetRawText());

        Assert.Equal(HttpStatusCode.BadRequest, (await capB.PostAsJsonAsync($"/api/matches/{matchId}/result/flag", new { category = "WRONG_SCORE", note = "ngắn" })).StatusCode);
        await (await capB.PostAsJsonAsync($"/api/matches/{matchId}/result/flag", new { category = "CHEATING", note = "Đội A dùng tài khoản thuê chơi hộ, có video kèm theo." })).OkJsonAsync();
        Assert.Equal("DISPUTED", await Status(matchId));
        var disputeId = await TestDb.ScalarAsync<int>("SELECT DisputeID FROM Dispute WHERE MatchID=@m ORDER BY DisputeID DESC LIMIT 1", ("@m", matchId));
        Assert.Equal("FLAGGED", await TestDb.ScalarAsync<string>("SELECT OpenReason FROM Dispute WHERE DisputeID=@d", ("@d", disputeId)));

        // Góp ý 25/11: đội cắm cờ (khiếu nại) thì Ban tổ chức nhận tin nhắn.
        var organizerId = await TestDb.ScalarAsync<int>("SELECT t.OrganizerAccountID FROM Tournament t JOIN `Match` m ON m.TournamentID=t.TournamentID WHERE m.MatchID=@m", ("@m", matchId));
        Assert.Equal(1L, await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM Notification WHERE AccountID=@a AND Title='Trận bị cắm cờ nghi vấn' AND LinkUrl=@l",
            ("@a", organizerId), ("@l", "/result/dispute.html?id=" + disputeId)));

        await (await org.GetAsync($"/api/disputes/{disputeId}")).OkJsonAsync();
        await (await org.PostAsJsonAsync($"/api/disputes/{disputeId}/force-update",
            new { scoreA = 1, scoreB = 0, isVoid = false, reason = "Video không đủ căn cứ, giữ nguyên kết quả." })).OkJsonAsync();
        foreach (var team in new[] { teamA, teamB })
            Assert.True(await CaptainNotified(team, "Khiếu nại trận đấu đã được xử lý", "/result/history.html?matchId=" + matchId));

        Assert.Equal(HttpStatusCode.BadRequest, (await capB.PostAsJsonAsync($"/api/disputes/{disputeId}/appeal", new { reason = "ngắn" })).StatusCode);
        await (await capB.PostAsJsonAsync($"/api/disputes/{disputeId}/appeal", new { reason = "Có thêm bằng chứng mới từ lịch sử đăng nhập." })).OkJsonAsync();
        Assert.Equal("PENDING", await TestDb.ScalarAsync<string>("SELECT AppealStatus FROM Dispute WHERE DisputeID=@d", ("@d", disputeId)));
        Assert.Equal(1L, await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM Notification WHERE AccountID=@a AND Title='Có đội khiếu nại phán quyết' AND LinkUrl=@l",
            ("@a", organizerId), ("@l", "/result/dispute.html?id=" + disputeId)));
        await (await org.PostAsJsonAsync($"/api/disputes/{disputeId}/appeal/decision",
            new { upheld = false, outcomeNote = "Bằng chứng mới không chứng minh được gian lận." })).OkJsonAsync();
        Assert.Equal("REJECTED", await TestDb.ScalarAsync<string>("SELECT AppealStatus FROM Dispute WHERE DisputeID=@d", ("@d", disputeId)));
        Assert.True(await CaptainNotified(teamB, "Khiếu nại đã được xem xét", "/result/history.html?matchId=" + matchId));
        Assert.Equal(teamA, await TestDb.ScalarAsync<int>("SELECT WinnerTeamID FROM `Match` WHERE MatchID=@m", ("@m", matchId)));
        Assert.True(teamB > 0);
    }

    // Góp ý 23/11 mục 15: xác nhận MỘT đội gian lận → đội đó bị tước quyền, đối thủ thắng trắng và đi tiếp (nhánh không kẹt).
    [LocalDbFact]
    public async Task Ruling_OneTeamCheated_DisqualifiesItAndOpponentAdvances()
    {
        var (tid, matchId, teamA, teamB, capA, capB, org) = await OngoingMatch("Phán quyết gian lận", 4);
        await ReportBoth(capA, capB, matchId, aWins: 1);
        await (await capB.PostAsJsonAsync($"/api/matches/{matchId}/result/flag", new { category = "CHEATING", note = "Đội A dùng phần mềm thứ ba, có video kèm theo." })).OkJsonAsync();
        var disputeId = await TestDb.ScalarAsync<int>("SELECT DisputeID FROM Dispute WHERE MatchID=@m ORDER BY DisputeID DESC LIMIT 1", ("@m", matchId));
        await (await org.GetAsync($"/api/disputes/{disputeId}")).OkJsonAsync();   // BTC mở tranh chấp → đang xem xét

        Assert.Equal(HttpStatusCode.BadRequest, (await org.PostAsJsonAsync($"/api/disputes/{disputeId}/force-update",
            new { scoreA = 0, scoreB = 0, disqualifyTeamId = 999999, reason = "Đội không thuộc trận này." })).StatusCode);
        await (await org.PostAsJsonAsync($"/api/disputes/{disputeId}/force-update",
            new { scoreA = 0, scoreB = 0, disqualifyTeamId = teamA, reason = "Replay xác nhận đội A dùng phần mềm thứ ba." })).OkJsonAsync();

        Assert.Equal("WALKOVER", await Status(matchId));
        Assert.Equal(teamB, await TestDb.ScalarAsync<int>("SELECT WinnerTeamID FROM `Match` WHERE MatchID=@m", ("@m", matchId)));
        Assert.Equal("RESOLVED", await TestDb.ScalarAsync<string>("SELECT Status FROM Dispute WHERE DisputeID=@d", ("@d", disputeId)));
        Assert.Equal("DISQUALIFIED", await TestDb.ScalarAsync<string>("SELECT Status FROM Registration WHERE TournamentID=@t AND TeamID=@x", ("@t", tid), ("@x", teamA)));
        // Góp ý 25/11: xử lý khiếu nại xong thì cả hai đội trưởng nhận thông báo.
        foreach (var team in new[] { teamA, teamB })
            Assert.True(await CaptainNotified(team, "Khiếu nại trận đấu đã được xử lý", "/result/history.html?matchId=" + matchId));
    }

    // 28/11 (kịch bản tranh chấp LMHT 30/11): hai báo cáo lệch → tranh chấp; đội trưởng VÀ thành viên của cả hai đội nhận tin
    // "Trận đấu đang tranh chấp", rồi tin phán quyết; trang trận cho biết đã có phán quyết (HasRuling) để mở lịch sử.
    [LocalDbFact]
    public async Task ConflictingReports_BothTeamsMembersSeeDisputeAndRuling()
    {
        var (_, matchId, teamA, teamB, capA, capB, org) = await OngoingMatch("Thành viên thấy tranh chấp", 2);
        // Đội FC Online chỉ có đội trưởng: thêm một thành viên dự bị cho đội A để kiểm thông báo tới thành viên.
        var memberId = await TestDb.ScalarAsync<int>(@"SELECT a.AccountID FROM Account a WHERE a.Role='PLAYER' AND a.Status='ACTIVE'
            AND NOT EXISTS (SELECT 1 FROM TeamMember x WHERE x.AccountID=a.AccountID AND x.Status='ACTIVE' AND x.GameID=(SELECT GameID FROM Team WHERE TeamID=@t))
            ORDER BY a.AccountID LIMIT 1", ("@t", teamA));
        await TestDb.ExecAsync(@"INSERT INTO TeamMember (TeamID, GameID, AccountID, Slot, Direction, Status, JoinedAt)
            SELECT @t, GameID, @a, 'SUBSTITUTE', 'INVITED', 'ACTIVE', UTC_TIMESTAMP() FROM Team WHERE TeamID=@t", ("@t", teamA), ("@a", memberId));
        try
        {
            await (await capA.PostAsync($"/api/matches/{matchId}/result/submission", Scenario.Report(1, 0))).OkJsonAsync();
            await (await capB.PostAsync($"/api/matches/{matchId}/result/submission", Scenario.Report(1, 0))).OkJsonAsync();   // cả hai cùng báo thắng
            Assert.Equal("DISPUTED", await Status(matchId));
            var history = "/result/history.html?matchId=" + matchId;
            Assert.Equal(0L, await NotNotified(teamA, teamB, "Trận đấu đang tranh chấp", history));
            Assert.Equal(1L, await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM Notification WHERE AccountID=@a AND Title='Trận đấu đang tranh chấp' AND LinkUrl=@l", ("@a", memberId), ("@l", history)));
            Assert.Contains("DISPUTED", (await (await api.Anonymous().GetAsync($"/api/matches/{matchId}/result/history")).OkJsonAsync()).GetRawText());

            var disputeId = await TestDb.ScalarAsync<int>("SELECT DisputeID FROM Dispute WHERE MatchID=@m ORDER BY DisputeID DESC LIMIT 1", ("@m", matchId));
            await (await org.GetAsync($"/api/disputes/{disputeId}")).OkJsonAsync();
            await (await org.PostAsJsonAsync($"/api/disputes/{disputeId}/force-update",
                new { scoreA = 1, scoreB = 0, isVoid = false, reason = "Ảnh bảng điểm của cả hai đội đều ghi đội A thắng." })).OkJsonAsync();
            Assert.Equal(0L, await NotNotified(teamA, teamB, "Trọng tài đã ra phán quyết trận đấu", history));
            Assert.Equal(1L, await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM Notification WHERE AccountID=@a AND Title='Trọng tài đã ra phán quyết trận đấu' AND LinkUrl=@l", ("@a", memberId), ("@l", history)));
            Assert.True((await (await capB.GetAsync($"/api/matches/{matchId}/ops")).OkJsonAsync()).GetProperty("hasRuling").GetBoolean());
            // Ô khiếu nại chỉ hiện cho đội trưởng hai đội; người không phải đội trưởng chỉ xem lịch sử.
            Assert.True((await (await capB.GetAsync($"/api/matches/{matchId}/result/history")).OkJsonAsync()).GetProperty("canAppeal").GetBoolean());
            var anon = await (await api.Anonymous().GetAsync($"/api/matches/{matchId}/result/history")).OkJsonAsync();
            Assert.False(anon.GetProperty("canAppeal").GetBoolean());
            Assert.Contains("FORCE_UPDATE", anon.GetRawText());
        }
        finally
        {
            await TestDb.ExecAsync("UPDATE TeamMember SET Status='LEFT', LeftAt=UTC_TIMESTAMP() WHERE TeamID=@t AND AccountID=@a AND Status='ACTIVE'", ("@t", teamA), ("@a", memberId));
        }
    }

    // 23/12: bấm "Gửi báo cáo" hai lần (hai tab) cùng lúc → đúng một báo cáo, lần kia bị từ chối gọn (không lỗi 500).
    // Hai đội cùng cắm cờ một lúc → đúng một tranh chấp đang mở, không lỗi 500.
    [LocalDbFact]
    public async Task ConcurrentReportAndFlag_OneRowEach_NoServerError()
    {
        var (_, matchId, _, _, capA, capB, org) = await OngoingMatch("Gửi trùng", 2);
        var reports = await Task.WhenAll(
            capA.PostAsync($"/api/matches/{matchId}/result/submission", Scenario.Report(1, 0)),
            capA.PostAsync($"/api/matches/{matchId}/result/submission", Scenario.Report(1, 0)));
        Assert.All(reports, r => Assert.True((int)r.StatusCode < 500, $"Gửi báo cáo trả {(int)r.StatusCode}"));
        Assert.Equal(1, reports.Count(r => r.IsSuccessStatusCode));
        Assert.Equal(1L, await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM MatchReport WHERE MatchID=@m", ("@m", matchId)));

        await (await capB.PostAsync($"/api/matches/{matchId}/result/submission", Scenario.Report(0, 1))).OkJsonAsync();
        Assert.Equal("VERIFIED", await Status(matchId));

        var flags = await Task.WhenAll(
            capA.PostAsJsonAsync($"/api/matches/{matchId}/result/flag", new { category = "CHEATING", note = "Đội B dùng tài khoản thuê chơi hộ, có video." }),
            capB.PostAsJsonAsync($"/api/matches/{matchId}/result/flag", new { category = "CHEATING", note = "Đội A dùng phần mềm thứ ba, có video kèm theo." }));
        Assert.All(flags, r => Assert.True((int)r.StatusCode < 500, $"Cắm cờ trả {(int)r.StatusCode}"));
        Assert.Equal(1, flags.Count(r => r.IsSuccessStatusCode));
        Assert.Equal("DISPUTED", await Status(matchId));
        Assert.Equal(1L, await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM Dispute WHERE MatchID=@m", ("@m", matchId)));

        // Trọng tài / BTC bấm "Ra phán quyết" hai lần cùng lúc → đúng một phán quyết, một dòng nhật ký FORCE_UPDATE.
        var disputeId = await TestDb.ScalarAsync<int>("SELECT DisputeID FROM Dispute WHERE MatchID=@m", ("@m", matchId));
        await (await org.GetAsync($"/api/disputes/{disputeId}")).OkJsonAsync();
        var rulings = await Task.WhenAll(
            org.PostAsJsonAsync($"/api/disputes/{disputeId}/force-update", new { scoreA = 1, scoreB = 0, isVoid = false, reason = "Video không đủ căn cứ, giữ nguyên kết quả." }),
            org.PostAsJsonAsync($"/api/disputes/{disputeId}/force-update", new { scoreA = 1, scoreB = 0, isVoid = false, reason = "Video không đủ căn cứ, giữ nguyên kết quả." }));
        Assert.All(rulings, r => Assert.True((int)r.StatusCode < 500, $"Phán quyết trả {(int)r.StatusCode}"));
        Assert.Equal(1, rulings.Count(r => r.IsSuccessStatusCode));
        Assert.Equal("VERIFIED", await Status(matchId));
        Assert.Equal(1L, await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM AuditLog WHERE ActionType='FORCE_UPDATE' AND ObjectID=@m", ("@m", matchId)));
    }

    // Số người (đội trưởng + thành viên đang hoạt động của hai đội) CHƯA nhận thông báo có tiêu đề/link đã cho.
    private static Task<long> NotNotified(int teamA, int teamB, string title, string link) =>
        TestDb.ScalarAsync<long>(@"SELECT COUNT(*) FROM (SELECT CaptainAccountID AS AccountID FROM Team WHERE TeamID IN (@a,@b)
              UNION SELECT AccountID FROM TeamMember WHERE TeamID IN (@a,@b) AND Status='ACTIVE') p
            WHERE NOT EXISTS (SELECT 1 FROM Notification n WHERE n.AccountID=p.AccountID AND n.Title=@ti AND n.LinkUrl=@l)",
            ("@a", teamA), ("@b", teamB), ("@ti", title), ("@l", link));

    private static async Task<bool> CaptainNotified(int teamId, string title, string link) =>
        await TestDb.ScalarAsync<long>(@"SELECT COUNT(*) FROM Notification n JOIN Team t ON t.CaptainAccountID=n.AccountID
            WHERE t.TeamID=@x AND n.Title=@ti AND n.LinkUrl=@l", ("@x", teamId), ("@ti", title), ("@l", link)) >= 1;

    // Trận bị "hủy kết quả" sau phán quyết vẫn xử tiếp được (trước đây bị chặn "trận đã kết thúc" → nhánh kẹt).
    [LocalDbFact]
    public async Task VoidedRuling_OrganizerCanStillAwardWalkover()
    {
        var (_, matchId, teamA, teamB, capA, capB, org) = await OngoingMatch("Hủy kết quả", 6);
        await ReportBoth(capA, capB, matchId, aWins: 1);
        await (await capB.PostAsJsonAsync($"/api/matches/{matchId}/result/flag", new { category = "CHEATING", note = "Nghi cả hai đội thỏa thuận dàn xếp kết quả." })).OkJsonAsync();
        var disputeId = await TestDb.ScalarAsync<int>("SELECT DisputeID FROM Dispute WHERE MatchID=@m ORDER BY DisputeID DESC LIMIT 1", ("@m", matchId));
        await (await org.GetAsync($"/api/disputes/{disputeId}")).OkJsonAsync();
        await (await org.PostAsJsonAsync($"/api/disputes/{disputeId}/force-update",
            new { scoreA = 0, scoreB = 0, isVoid = true, reason = "Chưa đủ căn cứ, hủy kết quả để xem xét tiếp." })).OkJsonAsync();
        Assert.Equal("CANCELLED", await Status(matchId));
        Assert.True((await (await org.GetAsync($"/api/matches/{matchId}/ops")).OkJsonAsync()).GetProperty("awaitingDecision").GetBoolean());

        Assert.False((await capA.PostAsJsonAsync($"/api/matches/{matchId}/ops/walkover", new { winnerTeamId = teamA, reason = "Đội tự xử thắng" })).IsSuccessStatusCode);
        await (await org.PostAsJsonAsync($"/api/matches/{matchId}/ops/walkover", new { winnerTeamId = teamB, reason = "Đội A vi phạm, xử thắng cho đội B." })).OkJsonAsync();
        Assert.Equal("WALKOVER", await Status(matchId));
        Assert.Equal(teamB, await TestDb.ScalarAsync<int>("SELECT WinnerTeamID FROM `Match` WHERE MatchID=@m", ("@m", matchId)));
    }

    [LocalDbFact]
    public async Task LiveScore_ClearLastGame_AndUpdateLivestream()
    {
        var (tid, matchId, teamA, teamB, _, _, org) = await OngoingMatch("Xóa ván", 0);
        await Scenario.CheckInBothAsync(api, matchId, teamA, teamB);
        await (await org.PutAsJsonAsync($"/api/matches/{matchId}/live/games/1", new { scoreA = 1, scoreB = 0 })).OkJsonAsync();
        await (await org.DeleteAsync($"/api/matches/{matchId}/live/games/1")).OkJsonAsync();
        Assert.Equal(0L, await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM MatchGame WHERE MatchID=@m AND ScoreA IS NOT NULL", ("@m", matchId)));

        var created = (await (await org.PostAsJsonAsync($"/api/tournaments/{tid}/livestreams", new { streamUrl = "https://www.twitch.tv/etomsdemo", title = "Kênh phụ" })).OkJsonAsync()).Data();
        var id = created.GetProperty("livestreamId").GetInt32();
        await (await org.PutAsJsonAsync($"/api/tournaments/{tid}/livestreams/{id}", new { streamUrl = "https://www.twitch.tv/etomsdemo", title = "Kênh phụ (đang phát)", matchId, status = "LIVE" })).OkJsonAsync();
        Assert.Equal("LIVE", await TestDb.ScalarAsync<string>("SELECT Status FROM Livestream WHERE LivestreamID=@l", ("@l", id)));
        Assert.Equal(matchId, await TestDb.ScalarAsync<int>("SELECT MatchID FROM Livestream WHERE LivestreamID=@l", ("@l", id)));
    }
}
