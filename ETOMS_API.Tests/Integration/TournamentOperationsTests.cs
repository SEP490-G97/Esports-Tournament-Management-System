using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using ETOMS_API.Tests.Integration.Infrastructure;

namespace ETOMS_API.Tests.Integration;

[Collection(ApiCollection.Name)]
public class TournamentOperationsTests(ApiFixture api)
{
    private static string Name(string what) => $"Giải Kiểm Thử {what} {DateTime.UtcNow:HHmmssfff}";

    private static MultipartFormDataContent File(string field, byte[] bytes, string fileName, string type, params (string, string)[] fields)
    {
        var form = Json.Form(fields);
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue(type);
        form.Add(file, field, fileName);
        return form;
    }

    private static Task<int> RegId(int tid, string captainEmail) => TestDb.ScalarAsync<int>(
        @"SELECT r.RegistrationID FROM Registration r JOIN Team t ON t.TeamID=r.TeamID JOIN Account a ON a.AccountID=t.CaptainAccountID
          WHERE r.TournamentID=@t AND a.Email=@e ORDER BY r.RegistrationID DESC LIMIT 1", ("@t", tid), ("@e", captainEmail));

    [LocalDbFact]
    public async Task PaidTournament_ProofVerifyWithdrawRefund_EvidenceOnly()
    {
        var org = await api.As(Scenario.Organizer);
        var tid = await Scenario.CreatePublishedAsync(org, Name("Lệ phí"), entryFee: 50000, requirePayment: true);
        Assert.Equal("BIDV | STK: 1234567890 | ChuTK: NGUYEN VAN A", await TestDb.ScalarAsync<string>("SELECT BankAccountInfo FROM Tournament WHERE TournamentID=@t", ("@t", tid)));
        await Scenario.OpenRegistrationAsync(tid);
        var capEmail = Scenario.FcCaptains[0];
        var cap = await api.As(capEmail);
        var noProof = await Scenario.RegisterAsync(cap, tid);
        Assert.Equal(HttpStatusCode.BadRequest, noProof.StatusCode);
        Assert.Contains("biên lai", (await noProof.ReadJsonAsync()).Str("message"));
        var regId = (await (await Scenario.RegisterAsync(cap, tid, Scenario.Png(300, 500))).OkJsonAsync()).Data().GetProperty("registrationId").GetInt32();
        Assert.Equal("PROOF_SUBMITTED", await TestDb.ScalarAsync<string>("SELECT PaymentStatus FROM Registration WHERE RegistrationID=@r", ("@r", regId)));

        Assert.False((await org.PostAsync($"/api/tournaments/{tid}/registrations/{regId}/refund",
            Json.Form(("amount", "50000"), ("refundMethod", "Chuyển khoản")))).IsSuccessStatusCode, "refund before confirmation/withdrawal");

        await (await cap.PostAsync($"/api/registrations/{regId}/payment-proof",
            File("file", Scenario.Png(300, 500), "bien-lai.png", "image/png", ("declaredAmount", "50000")))).OkJsonAsync();
        Assert.Equal(1L, await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM PaymentRecord WHERE RegistrationID=@r AND RecordKind='PROOF' AND IsCurrent=1", ("@r", regId)));
        var proofId = await TestDb.ScalarAsync<int>("SELECT PaymentRecordID FROM PaymentRecord WHERE RegistrationID=@r AND RecordKind='PROOF' AND IsCurrent=1", ("@r", regId));

        await (await cap.GetAsync($"/api/registrations/{regId}")).OkJsonAsync();
        await (await org.GetAsync($"/api/tournaments/{tid}/registrations/{regId}")).OkJsonAsync();
        var file = await org.GetAsync($"/api/registrations/{regId}/payments/{proofId}/file");
        Assert.Equal(HttpStatusCode.OK, file.StatusCode);
        Assert.Equal("image/png", file.Content.Headers.ContentType?.MediaType);
        Assert.False((await (await api.As("dung.captain@demo.etoms")).GetAsync($"/api/registrations/{regId}/payments/{proofId}/file")).IsSuccessStatusCode);

        Assert.Equal(HttpStatusCode.BadRequest, (await org.PutAsJsonAsync($"/api/tournaments/{tid}/registrations/{regId}/payment-status", new { status = "PAID" })).StatusCode);
        await (await org.PutAsJsonAsync($"/api/tournaments/{tid}/registrations/{regId}/payment-status", new { status = "CONFIRMED" })).OkJsonAsync();
        Assert.Equal("CONFIRMED", await TestDb.ScalarAsync<string>("SELECT PaymentStatus FROM Registration WHERE RegistrationID=@r", ("@r", regId)));

        // Góp ý 08/12: đơn đã duyệt + lệ phí đã xác nhận thì không đối soát lại (giao diện cũng ẩn ô ghi chú + 2 nút).
        await (await org.PostAsJsonAsync($"/api/tournaments/{tid}/registrations/{regId}/review", new { decision = "APPROVE" })).OkJsonAsync();
        var again = await org.PutAsJsonAsync($"/api/tournaments/{tid}/registrations/{regId}/payment-status", new { status = "UNPAID" });
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Contains("đã duyệt", (await again.ReadJsonAsync()).Str("message"));
        Assert.Equal("CONFIRMED", await TestDb.ScalarAsync<string>("SELECT PaymentStatus FROM Registration WHERE RegistrationID=@r", ("@r", regId)));

        await (await cap.PostAsync($"/api/registrations/{regId}/withdraw", null)).OkJsonAsync();
        await (await org.PostAsync($"/api/tournaments/{tid}/registrations/{regId}/refund", Json.Form(
            ("amount", "50000"), ("refundDate", DateTime.UtcNow.ToString("yyyy-MM-dd")), ("refundMethod", "Chuyển khoản"), ("note", "Hoàn đủ lệ phí")))).OkJsonAsync();
        Assert.Equal("REFUNDED", await TestDb.ScalarAsync<string>("SELECT PaymentStatus FROM Registration WHERE RegistrationID=@r", ("@r", regId)));
        Assert.Equal(1L, await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM PaymentRecord WHERE RegistrationID=@r AND RecordKind='REFUND'", ("@r", regId)));
    }

    [LocalDbFact]
    public async Task Waitlist_AutoOfferOnWithdrawal_AndPromoteAfterRaisingCapacity()
    {
        var org = await api.As(Scenario.Organizer);
        var tid = await Scenario.CreatePublishedAsync(org, Name("Hàng chờ"), maxTeams: 4);
        await Scenario.OpenRegistrationAsync(tid);
        foreach (var c in Scenario.FcCaptains.Take(4)) await Scenario.RegisterAndApproveAsync(api, org, tid, c);
        var cap5 = await api.As(Scenario.FcCaptains[4]);
        var cap6 = await api.As(Scenario.FcCaptains[5]);
        var w1 = (await (await Scenario.RegisterAsync(cap5, tid)).OkJsonAsync()).Data().GetProperty("registrationId").GetInt32();
        var w2 = (await (await Scenario.RegisterAsync(cap6, tid)).OkJsonAsync()).Data().GetProperty("registrationId").GetInt32();
        Assert.Equal(2L, await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM Registration WHERE TournamentID=@t AND Status='WAITLISTED'", ("@t", tid)));

        Assert.Equal(HttpStatusCode.Conflict, (await org.PostAsJsonAsync($"/api/tournaments/{tid}/waitlist/promote", new { registrationId = w1 })).StatusCode);
        await (await (await api.As(Scenario.FcCaptains[3])).PostAsync($"/api/registrations/{await RegId(tid, Scenario.FcCaptains[3])}/withdraw", null)).OkJsonAsync();
        Assert.NotNull(await TestDb.ScalarAsync<DateTime?>("SELECT WaitlistExpiresAt FROM Registration WHERE RegistrationID=@r", ("@r", w1)));
        await (await cap5.PostAsync($"/api/registrations/{w1}/waitlist-confirmation", null)).OkJsonAsync();
        Assert.NotEqual("WAITLISTED", await TestDb.ScalarAsync<string>("SELECT Status FROM Registration WHERE RegistrationID=@r", ("@r", w1)));

        var values = System.Text.Json.Nodes.JsonNode.Parse((await (await org.GetAsync($"/api/tournaments/{tid}/settings")).OkJsonAsync()).Data().GetProperty("values").GetRawText())!.AsObject();
        values["maxTeams"] = 8;
        await (await org.PutAsync($"/api/tournaments/{tid}/settings", JsonContent.Create(values))).OkJsonAsync();
        await (await org.PostAsJsonAsync($"/api/tournaments/{tid}/waitlist/promote", new { registrationId = w2 })).OkJsonAsync();
        await (await cap6.PostAsync($"/api/registrations/{w2}/waitlist-confirmation", null)).OkJsonAsync();
        Assert.NotEqual("WAITLISTED", await TestDb.ScalarAsync<string>("SELECT Status FROM Registration WHERE RegistrationID=@r", ("@r", w2)));
    }
    [LocalDbFact]
    public async Task TieBreakers_Bracket_GenerateSwapLockUnlock()
    {
        var org = await api.As(Scenario.Organizer);
        var tid = await Scenario.CreatePublishedAsync(org, Name("Nhánh"));
        await Scenario.OpenRegistrationAsync(tid);
        foreach (var c in Scenario.FcCaptains.Take(4)) await Scenario.RegisterAndApproveAsync(api, org, tid, c);

        var order = new[] { "GAME_DIFFERENCE", "HEAD_TO_HEAD", "TOTAL_GAMES_WON", "RANDOM_DRAW" };
        Assert.Equal(HttpStatusCode.BadRequest, (await org.PutAsJsonAsync($"/api/tournaments/{tid}/tie-breakers", new { order = order.Take(2) })).StatusCode);
        await (await org.PutAsJsonAsync($"/api/tournaments/{tid}/tie-breakers", new { order })).OkJsonAsync();
        var cfg = (await (await org.GetAsync($"/api/tournaments/{tid}/bracket/tiebreaker")).OkJsonAsync()).Data();
        Assert.Equal("Hiệu số ván", cfg.GetProperty("order")[0].GetString());
        await (await org.PutAsJsonAsync($"/api/tournaments/{tid}/bracket/tiebreaker", new { order = new[] { "Đối đầu trực tiếp", "Hiệu số ván", "Tổng ván thắng", "Bốc thăm" } })).OkJsonAsync();

        await Scenario.CloseRegistrationAsync(tid);
        var approved = await (await org.GetAsync($"/api/tournaments/{tid}/bracket/approved-teams")).OkJsonAsync();
        Assert.Equal(4, approved.Data().GetArrayLength());
        await (await org.PostAsJsonAsync($"/api/tournaments/{tid}/bracket/generate", new { seedingMethod = "BY_RANKING" })).OkJsonAsync();
        await (await org.GetAsync($"/api/tournaments/{tid}/bracket")).OkJsonAsync();

        var t1 = await TestDb.ScalarAsync<int>("SELECT TeamAID FROM `Match` WHERE TournamentID=@t AND TeamAID IS NOT NULL ORDER BY MatchID LIMIT 1", ("@t", tid));
        var t2 = await TestDb.ScalarAsync<int>("SELECT TeamAID FROM `Match` WHERE TournamentID=@t AND TeamAID IS NOT NULL ORDER BY MatchID DESC LIMIT 1", ("@t", tid));
        var m1 = await TestDb.ScalarAsync<int>("SELECT MatchID FROM `Match` WHERE TournamentID=@t AND (TeamAID=@x OR TeamBID=@x)", ("@t", tid), ("@x", t1));
        await (await org.PostAsJsonAsync($"/api/tournaments/{tid}/bracket/swap", new { teamAId = t1, teamBId = t2 })).OkJsonAsync();
        Assert.NotEqual(m1, await TestDb.ScalarAsync<int>("SELECT MatchID FROM `Match` WHERE TournamentID=@t AND (TeamAID=@x OR TeamBID=@x)", ("@t", tid), ("@x", t1)));

        await (await org.PostAsync($"/api/tournaments/{tid}/bracket/lock", null)).OkJsonAsync();
        // Góp ý GVHD 30/11: nhánh đã khóa vẫn đổi được CẶP ĐẤU giữa hai trận chưa đá cùng vòng (trước đây bị chặn).
        await (await org.PostAsJsonAsync($"/api/tournaments/{tid}/bracket/swap", new { teamAId = t1, teamBId = t2 })).OkJsonAsync();
        Assert.Equal(m1, await TestDb.ScalarAsync<int>("SELECT MatchID FROM `Match` WHERE TournamentID=@t AND (TeamAID=@x OR TeamBID=@x)", ("@t", tid), ("@x", t1)));
        await (await org.PostAsync($"/api/tournaments/{tid}/bracket/unlock", null)).OkJsonAsync();
        Assert.Null(await TestDb.ScalarAsync<DateTime?>("SELECT BracketLockedAt FROM Tournament WHERE TournamentID=@t", ("@t", tid)));
        Assert.False((await (await api.As("btc.ha@demo.etoms")).PostAsync($"/api/tournaments/{tid}/bracket/lock", null)).IsSuccessStatusCode);
    }

    [LocalDbFact]
    public async Task Rulebook_VersionedSaves_ConflictOnStaleVersion_PdfUpload()
    {
        var org = await api.As(Scenario.Organizer);
        var tid = await Scenario.CreatePublishedAsync(org, Name("Thể lệ"));
        var current = (await (await api.Anonymous().GetAsync($"/api/tournaments/{tid}/rulebook")).OkJsonAsync()).Data();
        var version = current.GetProperty("version").GetInt32();

        await (await org.PutAsJsonAsync($"/api/tournaments/{tid}/rulebook", new { content = "<p>Điều 1. Mỗi trận thi đấu BO1.</p>", baseVersion = version })).OkJsonAsync();
        Assert.Equal(version, await TestDb.ScalarAsync<int>("SELECT RulebookVersion FROM Tournament WHERE TournamentID=@t", ("@t", tid)));
        await (await org.PutAsJsonAsync($"/api/tournaments/{tid}/rulebook", new { content = "<p>Điều 1. Mỗi trận thi đấu BO3.</p>", baseVersion = version })).OkJsonAsync();
        Assert.Equal(version + 1, await TestDb.ScalarAsync<int>("SELECT RulebookVersion FROM Tournament WHERE TournamentID=@t", ("@t", tid)));
        var stale = await org.PutAsJsonAsync($"/api/tournaments/{tid}/rulebook", new { content = "<p>Bản cũ ghi đè</p>", baseVersion = version });
        Assert.False(stale.IsSuccessStatusCode);
        Assert.Contains("phiên bản", (await stale.ReadJsonAsync()).Str("message"));
        Assert.Contains("Điều 1", System.Text.RegularExpressions.Regex.Unescape((await (await api.Anonymous().GetAsync($"/api/tournaments/{tid}/rulebook/versions")).OkJsonAsync()).GetRawText()) + System.Text.RegularExpressions.Regex.Unescape((await (await api.Anonymous().GetAsync($"/api/tournaments/{tid}/rulebook")).OkJsonAsync()).GetRawText()));

        var pdf = "%PDF-1.4\n1 0 obj<<>>endobj\ntrailer<<>>\n%%EOF"u8.ToArray();
        await (await org.PostAsync($"/api/tournaments/{tid}/rulebook/pdf", File("file", pdf, "the-le.pdf", "application/pdf"))).OkJsonAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await org.PostAsync($"/api/tournaments/{tid}/rulebook/pdf", File("file", Scenario.Png(80, 80), "the-le.pdf", "application/pdf"))).StatusCode);
    }

    [LocalDbFact]
    public async Task DraftTournament_SettingsStep1RulesetBanner_PublishUnpublish()
    {
        var org = await api.As(Scenario.Organizer);
        var tid = await Scenario.CreatePublishedAsync(org, Name("Nháp"), publish: false);

        await (await org.PutAsJsonAsync($"/api/TournamentSetup/{tid}/step1", new
        {
            name = Name("Nháp đã đổi tên"), description = "Mô tả mới", organizerName = "CLB", organizationId = Scenario.OrganizationId,
            location = "Hòa Lạc", contactInfo = "btc.tuan@demo.etoms", gameId = Scenario.FcOnline, format = "SINGLE_ELIMINATION", hasThirdPlaceMatch = true
        })).OkJsonAsync();
        Assert.True(await TestDb.ScalarAsync<bool>("SELECT HasThirdPlaceMatch FROM Tournament WHERE TournamentID=@t", ("@t", tid)));

        var settings = (await (await org.GetAsync($"/api/tournaments/{tid}/settings")).OkJsonAsync()).Data();
        var values = System.Text.Json.Nodes.JsonNode.Parse(settings.GetProperty("values").GetRawText())!.AsObject();
        values["description"] = "Mô tả cập nhật từ trang cài đặt.";
        await (await org.PutAsync($"/api/tournaments/{tid}/settings", JsonContent.Create(values))).OkJsonAsync();
        Assert.Equal("Mô tả cập nhật từ trang cài đặt.", await TestDb.ScalarAsync<string>("SELECT Description FROM Tournament WHERE TournamentID=@t", ("@t", tid)));

        var ruleset = (await (await org.GetAsync($"/api/tournaments/{tid}/ruleset")).OkJsonAsync()).Data();
        var rulesetId = await TestDb.ScalarAsync<int>("SELECT GameRulesetID FROM GameRuleset WHERE GameID=7 AND Status='ACTIVE' ORDER BY GameRulesetID LIMIT 1");
        if (rulesetId > 0)
        {
            await (await org.PutAsJsonAsync($"/api/tournaments/{tid}/ruleset", new { gameRulesetId = rulesetId })).OkJsonAsync();
            Assert.Equal(rulesetId, await TestDb.ScalarAsync<int>("SELECT GameRulesetID FROM TournamentRuleset WHERE TournamentID=@t", ("@t", tid)));
        }
        Assert.NotEqual(System.Text.Json.JsonValueKind.Undefined, ruleset.ValueKind);

        await (await org.PostAsync($"/api/TournamentSetup/{tid}/banner", File("file", Scenario.Png(1200, 400), "bia.png", "image/png"))).OkJsonAsync();
        Assert.StartsWith("/uploads/", await TestDb.ScalarAsync<string>("SELECT BannerUrl FROM Tournament WHERE TournamentID=@t", ("@t", tid)));

        var blocked = (await (await org.GetAsync($"/api/tournaments/{tid}/publish-status")).OkJsonAsync()).Data();
        Assert.False(blocked.GetProperty("canPublish").GetBoolean());
        Assert.False((await org.PostAsync($"/api/tournaments/{tid}/publish", null)).IsSuccessStatusCode);
        await (await org.PutAsJsonAsync($"/api/tournaments/{tid}/rulebook", new { content = "<p>Thể lệ giải nháp.</p>", baseVersion = 1 })).OkJsonAsync();
        var v2 = System.Text.Json.Nodes.JsonNode.Parse((await (await org.GetAsync($"/api/tournaments/{tid}/settings")).OkJsonAsync()).Data().GetProperty("values").GetRawText())!.AsObject();
        v2["isOnline"] = true;
        await (await org.PutAsync($"/api/tournaments/{tid}/settings", JsonContent.Create(v2))).OkJsonAsync();
        var status = (await (await org.GetAsync($"/api/tournaments/{tid}/publish-status")).OkJsonAsync()).Data();
        Assert.True(status.GetProperty("canPublish").GetBoolean(), status.GetRawText());
        await (await org.PostAsync($"/api/tournaments/{tid}/publish", null)).OkJsonAsync();
        Assert.Equal("PUBLISHED", await TestDb.ScalarAsync<string>("SELECT Status FROM Tournament WHERE TournamentID=@t", ("@t", tid)));
        await (await org.PostAsync($"/api/tournaments/{tid}/unpublish", null)).OkJsonAsync();
        Assert.Equal("DRAFT", await TestDb.ScalarAsync<string>("SELECT Status FROM Tournament WHERE TournamentID=@t", ("@t", tid)));
    }

    [LocalDbFact]
    public async Task Referees_BoardCandidatesAssignRound_AndScheduleSingleMatch()
    {
        var org = await api.As(Scenario.Organizer);
        var tid = await Scenario.CreateOngoingAsync(api, Name("Trọng tài"), Scenario.FcCaptains[4], Scenario.FcCaptains[5], Scenario.FcCaptains[6], Scenario.FcCaptains[7]);
        await (await org.GetAsync($"/api/tournaments/{tid}/referee-board")).OkJsonAsync();
        var candidates = await (await org.GetAsync($"/api/tournaments/{tid}/referee-candidates")).OkJsonAsync();
        Assert.Contains("trongtai.long@demo.etoms", candidates.GetRawText());

        var (matchId, _, _) = await Scenario.FirstPlayableMatchAsync(tid);
        // Khung giờ riêng của lượt chạy: trọng tài 11 dùng chung cho nhiều test, giờ cố định "+2 tiếng" sẽ trùng lịch
        // với test khác (quy tắc một trọng tài không ở hai trận cùng lúc, kể cả khác giải).
        var slot = Scenario.NextScheduleSlot();
        await TestDb.ExecAsync("UPDATE `Match` SET ScheduledAt = @at WHERE MatchID=@m", ("@at", slot), ("@m", matchId));
        await (await org.PutAsJsonAsync($"/api/tournaments/{tid}/matches/{matchId}/referee", new { refereeAccountId = 11 })).OkJsonAsync();
        Assert.Equal(11, await TestDb.ScalarAsync<int>("SELECT RefereeAccountID FROM `Match` WHERE MatchID=@m", ("@m", matchId)));
        Assert.False((await org.PutAsJsonAsync($"/api/tournaments/{tid}/matches/{matchId}/referee", new { refereeAccountId = 12 })).IsSuccessStatusCode);
        await TestDb.ExecAsync("UPDATE `Match` SET ScheduledAt = @at WHERE TournamentID=@t AND ScheduledAt IS NOT NULL", ("@at", slot), ("@t", tid));
        await (await org.PostAsJsonAsync($"/api/tournaments/{tid}/referee-board/round", new { stageNo = 1, roundNo = 1, refereeAccountId = 11 })).OkJsonAsync();

        await TestDb.ExecAsync("UPDATE `Match` SET ScheduledAt = @at, CheckInOpenAt = @open WHERE MatchID=@m", ("@at", slot), ("@open", slot.AddMinutes(-30)), ("@m", matchId));
        var at = slot.AddHours(1);
        await (await org.PutAsJsonAsync($"/api/tournaments/{tid}/schedule/matches/{matchId}", new { scheduledAt = at })).OkJsonAsync();
        var stored = await TestDb.ScalarAsync<DateTime>("SELECT ScheduledAt FROM `Match` WHERE MatchID=@m", ("@m", matchId));
        Assert.True(Math.Abs((stored - at).TotalMinutes) < 2, stored.ToString("o"));
    }

    [LocalDbFact]
    public async Task ShortOfTeams_ExtendRegistration()
    {
        var org = await api.As(Scenario.Organizer);
        var tid = await Scenario.CreatePublishedAsync(org, Name("Gia hạn"));
        await Scenario.OpenRegistrationAsync(tid);
        await Scenario.RegisterAndApproveAsync(api, org, tid, Scenario.FcCaptains[0]);
        await Scenario.CloseRegistrationAsync(tid);
        var lifecycle = (await (await org.GetAsync($"/api/tournaments/{tid}/lifecycle")).OkJsonAsync()).Data();
        Assert.True(lifecycle.GetProperty("shortOfTeams").GetBoolean());
        var now = DateTime.UtcNow;
        await (await org.PostAsJsonAsync($"/api/tournaments/{tid}/lifecycle/extend", new { regCloseAt = now.AddDays(2), startAt = now.AddDays(3), endAt = now.AddDays(4) })).OkJsonAsync();
        Assert.True(await TestDb.ScalarAsync<DateTime>("SELECT RegCloseAt FROM Tournament WHERE TournamentID=@t", ("@t", tid)) > now.AddDays(1));
    }

    [LocalDbFact]
    public async Task Marketing_ReportsShareDashboardCancelBoard()
    {
        var org = await api.As(Scenario.Organizer);
        var tid = await Scenario.CreatePublishedAsync(org, Name("Truyền thông"));
        await (await api.Anonymous().GetAsync($"/api/marketing/tournaments/{tid}")).OkJsonAsync();
        var link = (await (await org.PostAsJsonAsync($"/api/marketing/tournaments/{tid}/affiliate-links", new { label = "Fanpage CLB" })).OkJsonAsync()).Data();
        var code = link.Str("code")!;
        Assert.Contains(code, (await (await org.GetAsync($"/api/marketing/tournaments/{tid}/affiliate-links")).OkJsonAsync()).GetRawText());
        await (await api.Anonymous().PostAsync($"/api/marketing/affiliate-links/{code}/visit", null)).OkJsonAsync();
        Assert.True(await TestDb.ScalarAsync<int>("SELECT VisitCount FROM PromotionLink WHERE Code=@c", ("@c", code)) >= 1);

        var qr = await api.Anonymous().GetAsync($"/api/marketing/tournaments/{tid}/qr.svg");
        Assert.Equal("image/svg+xml", qr.Content.Headers.ContentType?.MediaType);
        var poster = await api.Anonymous().GetAsync($"/api/marketing/tournaments/{tid}/materials/square.svg?code={code}");
        Assert.Equal(HttpStatusCode.OK, poster.StatusCode);
        Assert.Contains("<svg", await poster.Content.ReadAsStringAsync());

        await (await org.GetAsync($"/api/tournaments/{tid}/dashboard")).OkJsonAsync();
        await (await org.GetAsync($"/api/tournaments/{tid}/cancel")).OkJsonAsync();
        await (await org.GetAsync($"/api/reports/tournaments/{tid}")).OkJsonAsync();
        var excel = await org.GetAsync($"/api/reports/tournaments/{tid}/excel");
        Assert.Equal(HttpStatusCode.OK, excel.StatusCode);
        Assert.True((await excel.Content.ReadAsByteArrayAsync()).Length > 100);
        Assert.False((await (await api.As("btc.ha@demo.etoms")).GetAsync($"/api/reports/tournaments/{tid}")).IsSuccessStatusCode);

        var share = await api.Anonymous().GetAsync($"/share/tournaments/{tid}");
        Assert.Equal(HttpStatusCode.OK, share.StatusCode);
        var shareHtml = await share.Content.ReadAsStringAsync();
        Assert.Contains("og:title", shareHtml);
        Assert.DoesNotContain("ETOMS</h1>", shareHtml);   // tiêu đề lớn là tên giải, "· ETOMS" chỉ ở thẻ <title>

        // 23/12: link chia sẻ sai → trang báo lỗi HTML có nút về danh sách giải (trước đây một dòng chữ thô trên nền trắng).
        var missing = await api.Anonymous().GetAsync("/share/tournaments/999999999");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal("text/html", missing.Content.Headers.ContentType?.MediaType);
        Assert.Contains("/tournament/index.html", await missing.Content.ReadAsStringAsync());
    }
}
