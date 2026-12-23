using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ETOMS_API.Tests.Integration.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace ETOMS_API.Tests.Integration;

// Góp ý 23/12: "thầy cô chỉ nhập thông tin mà không theo demo — phải phòng hết".
// Mọi lệnh ghi (6 luồng chính trước, rồi các trang phụ) nhận dữ liệu nhập bừa từ ĐÚNG người có quyền, trên ĐÚNG giải /
// đội / trận của họ, ở đúng trạng thái của luồng. Mỗi lần chỉ đổi MỘT trường của một thân yêu cầu hợp lệ — bản gốc lấy từ
// Integration/Data/sample-bodies.json (body thật mà bộ test đã gửi thành công, ghi lại bởi EndpointRecorder).
// Yêu cầu:
//  - không lệnh nào trả 5xx;
//  - không ngoại lệ nào thoát khỏi action (đúng chỗ Visual Studio dừng "code nhảy ngược" khi chạy F5);
//  - lỗi 4xx luôn kèm câu tiếng Việt nói rõ lý do (không "Lỗi 400" trống, không câu tiếng Anh của framework);
//  - sau khi dữ liệu lạ đã vào, mọi trang đọc (GET) vẫn trả lời được.
// Dữ liệu lạ mà hệ thống vẫn nhận (chỉ khoảng trắng, 4000 ký tự, số âm, năm 0001...) in ra để soát tay.
[Collection(ApiCollection.Name)]
public partial class HostileInputSweepTests(ApiFixture api, ITestOutputHelper output)
{
    private sealed record Ep(string Key, string Method, string Pattern, ControllerActionDescriptor Action);
    private sealed record Shape(Type? JsonType, List<(string Name, Type Type)> FormFields, List<string> FileFields);
    private sealed record Mutation(string Label, Func<HttpContent?> Body, bool Suspicious);
    private enum Kind { Str, Int, Dec, Bool, Date, Arr, Obj, Unknown }

    private readonly List<string> _serverErrors = [], _noReason = [], _english = [], _accepted = [], _timeouts = [];
    private readonly SortedDictionary<int, int> _codes = [];
    private readonly List<string> _escapedAt = [];
    private readonly Dictionary<string, int> _unauthorized = [];
    private readonly HashSet<string> _covered = [];
    private readonly Dictionary<string, string> _ctx = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, Ep> _eps = null!;
    private Dictionary<string, string> _samples = null!;
    private int _requests;

    private static readonly string Long = new('Ạ', 4000);
    private static string U() => Guid.NewGuid().ToString("N")[..6];
    private static string Name(string what) => $"Giải Kiểm Thử Quét {what} {U()}";

    [LocalDbFact]
    public async Task EveryWrite_WithHostileInput_AnswersWithReason_AndNeverEscapes()
    {
        _eps = EndpointRecorder.AllApiEndpoints(api.Factory!.Services).Select(e => e.Key).Distinct()
            .Select(k => Describe(k)).Where(e => e is not null).ToDictionary(e => e!.Key, e => e!);
        _samples = LoadSamples();
        var escapeMark = api.Factory.Escapes.Count;

        await Scenario.CleanupPreviousRunsAsync();
        var admin = await api.As("admin@etoms.local");
        var org = await api.As(Scenario.Organizer);
        _ctx["gameId"] = Scenario.FcOnline.ToString();
        _ctx["gameNo"] = "1";
        _ctx["format"] = "a4";

        await Flow1_CreateTournament(org);
        var tPub = await Flow_PublishedManagement(org);
        await Flow3_Registration(org, tPub);
        await Flow4_BracketAndSchedule(org);
        await Flow5_MatchDay(org);
        await Flow6_ReportAndDispute(org);
        await Flow2_Teams();
        await Side_Organizations(admin);
        await Side_AccountAdminAuth(admin);
        await Leftovers(org, admin);
        await ReadEverything(org, admin);

        var escaped = api.Factory.Escapes.Since(escapeMark);
        output.WriteLine($"{_requests} yêu cầu, {_covered.Count} lệnh ghi; mã trả về: " + string.Join(", ", _codes.Select(c => $"{c.Key}×{c.Value}")));
        foreach (var x in _serverErrors) output.WriteLine("LỖI MÁY CHỦ " + x);
        foreach (var x in escaped) output.WriteLine("NGOẠI LỆ LỌT RA " + x);
        foreach (var x in _escapedAt) output.WriteLine("  ↳ do phép thử " + x);
        foreach (var x in _unauthorized.OrderByDescending(u => u.Value)) output.WriteLine($"401 {x.Value}× {x.Key}");
        foreach (var x in _timeouts) output.WriteLine("QUÁ GIỜ " + x);
        foreach (var x in _noReason) output.WriteLine("KHÔNG LÝ DO " + x);
        foreach (var x in _english) output.WriteLine("TIẾNG ANH " + x);
        foreach (var x in _accepted) output.WriteLine("NHẬN DỮ LIỆU LẠ " + x);

        Assert.Empty(_serverErrors);
        Assert.Empty(escaped);
        Assert.Empty(_timeouts);
        Assert.Empty(_noReason);
        Assert.Empty(_english);
        // Ngày vô nghĩa (năm 0001 / 9999) không được lệnh nào nhận (23/12: nhân bản giải từng nhận năm 0001).
        Assert.Empty(_accepted.Where(a => a.Contains(": năm 0001]") || a.Contains(": năm 9999]")));
    }

    // ───────────────────────────── Luồng 1: tạo giải (bản nháp, 6 bước) ─────────────────────────────
    private async Task Flow1_CreateTournament(HttpClient org)
    {
        var tid = await Scenario.CreatePublishedAsync(org, Name("nháp"), publish: false);
        _ctx["id"] = _ctx["tournamentId"] = tid.ToString();
        foreach (var k in new[]
        {
            "POST /api/TournamentSetup/step1", "PUT /api/TournamentSetup/{id}/step1", "PUT /api/TournamentSetup/{id}/step2-timeline",
            "PUT /api/TournamentSetup/{id}/step3-bo-config", "PUT /api/TournamentSetup/{id}/step4-finance",
            "PUT /api/TournamentSetup/{id}/step6-requirements", "POST /api/TournamentSetup/{id}/banner", "POST /api/TournamentSetup/{id}/publish"
        }) await Sweep(k, org);
    }

    // ─────────────── Giải đã công bố: thiết lập, thể lệ, nhà tài trợ, livestream, tin, truyền thông ───────────────
    private async Task<int> Flow_PublishedManagement(HttpClient org)
    {
        var tid = await Scenario.CreatePublishedAsync(org, Name("công bố"), maxTeams: 8, entryFee: 50000, requirePayment: true);
        await Scenario.OpenRegistrationAsync(tid);
        _ctx["id"] = _ctx["tournamentId"] = tid.ToString();
        foreach (var k in new[]
        {
            "PUT /api/tournaments/{tournamentId:int}/settings", "PUT /api/tournaments/{tournamentId:int}/ruleset",
            "PUT /api/tournaments/{tournamentId:int}/rulebook", "POST /api/tournaments/{tournamentId:int}/rulebook/pdf",
            "PUT /api/tournaments/{tournamentId:int}/penalty-threshold", "PUT /api/tournaments/{tournamentId:int}/tie-breakers",
            "POST /api/tournaments/{tournamentId:int}/sponsors", "POST /api/tournaments/{tournamentId:int}/livestreams",
            "POST /api/tournaments/{tournamentId:int}/news", "POST /api/marketing/tournaments/{tournamentId:int}/affiliate-links",
            "POST /api/tournaments/{tournamentId:int}/clone"
        }) await Sweep(k, org);

        await SetFromDb("sponsorId", "SELECT MAX(TournamentSponsorID) FROM TournamentSponsor WHERE TournamentID=@t", tid);
        await SetFromDb("livestreamId", "SELECT MAX(LivestreamID) FROM Livestream WHERE TournamentID=@t", tid);
        await SetFromDb("id", "SELECT MAX(ContentItemID) FROM ContentItem WHERE TournamentID=@t AND Kind='NEWS'", tid);
        await Sweep("PUT /api/tournaments/{tournamentId:int}/news/{id:int}", org);
        await Sweep("PUT /api/tournaments/{tournamentId:int}/sponsors/{sponsorId:int}", org);
        await Sweep("PUT /api/tournaments/{tournamentId:int}/livestreams/{livestreamId:int}", org);
        await Sweep("DELETE /api/tournaments/{tournamentId:int}/sponsors/{sponsorId:int}", org);
        await Sweep("DELETE /api/tournaments/{tournamentId:int}/livestreams/{livestreamId:int}", org);
        await SetFromDb("code", "SELECT Code FROM PromotionLink WHERE TournamentID=@t ORDER BY PromotionLinkID DESC LIMIT 1", tid);
        await Sweep("POST /api/marketing/affiliate-links/{code}/visit", api.Anonymous());
        return tid;
    }

    // ───────────────────────────── Luồng 3: đăng ký giải (có lệ phí) ─────────────────────────────
    private async Task Flow3_Registration(HttpClient org, int tid)
    {
        _ctx["id"] = _ctx["tournamentId"] = tid.ToString();
        var cap0 = await api.As(Scenario.FcCaptains[0]);
        var cap1 = await api.As(Scenario.FcCaptains[1]);
        // Bản gốc của đơn đăng ký: đội hình lấy đúng từ registration-options của đội trưởng này (như trang Đăng ký làm).
        _forms["POST /api/tournaments/{tournamentId:int}/registrations"] = await RegistrationFormAsync(cap0, tid);
        await Sweep("POST /api/tournaments/{tournamentId:int}/registrations", cap0);

        var reg1 = (await (await Scenario.RegisterAsync(cap1, tid, Scenario.EvidencePng)).OkJsonAsync()).Data().GetProperty("registrationId").GetInt32();
        _ctx["registrationId"] = reg1.ToString();
        await Sweep("POST /api/registrations/{registrationId:int}/payment-proof", cap1);
        await Sweep("PUT /api/registrations/{registrationId:int}/lineup-positions", cap1);
        await Sweep("PUT /api/tournaments/{tournamentId:int}/registrations/{registrationId:int}/payment-status", org);
        await Sweep("POST /api/tournaments/{tournamentId:int}/registrations/{registrationId:int}/review", org);
        await Sweep("POST /api/registrations/{registrationId:int}/waitlist-confirmation", cap1);
        await Sweep("POST /api/tournaments/{tournamentId:int}/waitlist/promote", org);
        await Sweep("POST /api/registrations/{registrationId:int}/withdraw", cap1);
        await Sweep("POST /api/tournaments/{tournamentId:int}/registrations/{registrationId:int}/refund", org);
    }

    // ───────────────────────────── Luồng 4: nhánh đấu + lịch thi đấu ─────────────────────────────
    private async Task Flow4_BracketAndSchedule(HttpClient org)
    {
        var tid = await Scenario.CreatePublishedAsync(org, Name("nhánh"), maxTeams: 4);
        await Scenario.OpenRegistrationAsync(tid);
        for (var i = 2; i <= 5; i++) await Scenario.RegisterAndApproveAsync(api, org, tid, Scenario.FcCaptains[i]);
        await Scenario.CloseRegistrationAsync(tid);
        _ctx["id"] = _ctx["tournamentId"] = tid.ToString();
        var t = $"/api/tournaments/{tid}";

        await Sweep("POST /api/tournaments/{tournamentId:int}/bracket/generate", org);
        if (await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM `Match` WHERE TournamentID=@t", ("@t", tid)) == 0)
            await (await org.PostAsJsonAsync($"{t}/bracket/generate", new { seedingMethod = "RANDOM_DRAW" })).OkJsonAsync();
        await SetFromDb("matchId", "SELECT MIN(MatchID) FROM `Match` WHERE TournamentID=@t AND TeamAID IS NOT NULL AND TeamBID IS NOT NULL", tid);
        await SetFromDb("teamId", "SELECT TeamAID FROM `Match` WHERE MatchID=" + _ctx["matchId"], tid);
        await Sweep("POST /api/tournaments/{tournamentId:int}/bracket/swap", org);
        await Sweep("PUT /api/tournaments/{tournamentId:int}/bracket/tiebreaker", org);
        await Sweep("POST /api/tournaments/{tournamentId:int}/bracket/lock", org);
        await Sweep("POST /api/tournaments/{tournamentId:int}/bracket/unlock", org);
        await org.PostAsync($"{t}/bracket/lock", null);

        var board = (await (await org.GetAsync($"{t}/schedule")).OkJsonAsync()).Data();
        var first = board.GetProperty("rounds").EnumerateArray().First();
        _json["POST /api/tournaments/{tournamentId:int}/schedule/round"] = new JsonObject
        {
            ["stageNo"] = first.GetProperty("stageNo").GetInt32(), ["roundNo"] = first.GetProperty("roundNo").GetInt32(),
            ["firstAt"] = Scenario.NextScheduleSlot().ToString("s"), ["gapMinutes"] = 30
        };
        await Sweep("POST /api/tournaments/{tournamentId:int}/schedule/round", org);
        await Sweep("PUT /api/tournaments/{tournamentId:int}/schedule/matches/{matchId:int}", org);
        await Sweep("POST /api/tournaments/{tournamentId:int}/referee-board/round", org);
        await Sweep("PUT /api/tournaments/{tournamentId:int}/matches/{matchId:int}/referee", org);
        await Sweep("POST /api/tournaments/{tournamentId:int}/penalties", org);
        await SetFromDb("penaltyId", "SELECT MAX(PenaltyID) FROM Penalty WHERE TournamentID=@t", tid);
        await Sweep("POST /api/tournaments/{tournamentId:int}/penalties/{penaltyId:int}/cancel", org);
        await Sweep("POST /api/tournaments/{tournamentId:int}/stage-transition/preview", org);
        await Sweep("POST /api/tournaments/{tournamentId:int}/stage-transition", org);
        await Sweep("POST /api/tournaments/{tournamentId:int}/lifecycle/start", org);
        await Sweep("POST /api/tournaments/{tournamentId:int}/lifecycle/extend", org);
    }

    // ───────────────────────────── Luồng 5: ngày thi đấu (điểm danh, phòng, chat, thay người, tỉ số trực tiếp) ─────────────────────────────
    private async Task Flow5_MatchDay(HttpClient org)
    {
        var tid = await Scenario.CreateOngoingAsync(api, Name("thi đấu"), Scenario.FcCaptains[6], Scenario.FcCaptains[7]);
        var (m, a, b) = await Scenario.FirstPlayableMatchAsync(tid);
        var capA = await api.As(await Scenario.CaptainEmailAsync(a));
        var capB = await api.As(await Scenario.CaptainEmailAsync(b));
        _ctx["id"] = _ctx["tournamentId"] = tid.ToString();
        _ctx["matchId"] = m.ToString();
        _ctx["teamId"] = a.ToString();
        await TestDb.ExecAsync(@"UPDATE `Match` SET ScheduledAt = UTC_TIMESTAMP() + INTERVAL 5 MINUTE, CheckInOpenAt = UTC_TIMESTAMP() - INTERVAL 10 MINUTE
            WHERE MatchID=@m", ("@m", m));

        await Sweep("POST /api/matches/{matchId:int}/ops/self-checkin", capA, capB);
        await Sweep("POST /api/matches/{matchId:int}/ops/checkin", org);
        await Sweep("PUT /api/matches/{matchId:int}/ops/room", org, capA);
        await Sweep("POST /api/matches/{matchId:int}/ops/chat", capA, org);
        await SetFromDb("messageId", "SELECT MAX(MatchChatMessageID) FROM MatchChatMessage WHERE MatchID=@t", m);
        await Sweep("POST /api/matches/{matchId:int}/ops/chat/{messageId:int}/report", capB);
        await Sweep("POST /api/matches/{matchId:int}/ops/substitute-requests", capA);
        await SetFromDb("requestId", "SELECT MAX(MatchRequestID) FROM MatchRequest WHERE MatchID=@t", m);
        await Sweep("POST /api/matches/{matchId:int}/ops/substitute-requests/{requestId:int}/decide", org);
        await TestDb.ExecAsync("UPDATE `Match` SET ScheduledAt = UTC_TIMESTAMP() - INTERVAL 1 MINUTE WHERE MatchID=@m", ("@m", m));
        await Sweep("PUT /api/matches/{matchId:int}/pick-ban", capA, org);
        await Sweep("PUT /api/matches/{matchId:int}/live/games/{gameNo:int}", org);
        await Sweep("DELETE /api/matches/{matchId:int}/live/games/{gameNo:int}", org);
        await Sweep("POST /api/matches/{matchId:int}/ops/rematch", org);
        await Sweep("POST /api/matches/{matchId:int}/ops/forfeit", capA);
        await Sweep("POST /api/matches/{matchId:int}/ops/walkover", org);
        await Sweep("POST /api/matches/{matchId:int}/ops/disqualify", org);
        await Sweep("POST /api/matches/{matchId:int}/ops/cancel", org);
        await Sweep("POST /api/tournaments/{tournamentId:int}/lifecycle/finish", org);
    }

    // ───────────────────────────── Luồng 6: báo cáo mù + cắm cờ + phán quyết + khiếu nại ─────────────────────────────
    private async Task Flow6_ReportAndDispute(HttpClient org)
    {
        var tid = await Scenario.CreateOngoingAsync(api, Name("báo cáo"), Scenario.FcCaptains[0], Scenario.FcCaptains[1]);
        var (m, a, b) = await Scenario.FirstPlayableMatchAsync(tid);
        var capA = await api.As(await Scenario.CaptainEmailAsync(a));
        var capB = await api.As(await Scenario.CaptainEmailAsync(b));
        _ctx["id"] = _ctx["tournamentId"] = tid.ToString();
        _ctx["matchId"] = m.ToString();

        await Sweep("POST /api/matches/{matchId:int}/result/submission", capA);
        if (await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM MatchReport WHERE MatchID=@m AND TeamID=@t", ("@m", m), ("@t", a)) == 0)
            await (await capA.PostAsync($"/api/matches/{m}/result/submission", Scenario.Report(1, 0))).OkJsonAsync();
        await capB.PostAsync($"/api/matches/{m}/result/submission", Scenario.Report(0, 1));

        await Sweep("POST /api/matches/{matchId:int}/result/flag", capB);
        if (await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM Dispute WHERE MatchID=@m", ("@m", m)) == 0)
            await capB.PostAsJsonAsync($"/api/matches/{m}/result/flag", new { category = "CHEATING", note = "Đội bạn dùng tài khoản thuê chơi hộ, có video kèm theo." });
        await SetFromDb("id", "SELECT MAX(DisputeID) FROM Dispute WHERE MatchID=@t", m);
        Assert.True(_ctx.ContainsKey("id"), "không mở được tranh chấp để quét");

        await Sweep("POST /api/disputes/{id:int}/force-update", org);
        await org.PostAsJsonAsync($"/api/disputes/{_ctx["id"]}/force-update", new { scoreA = 1, scoreB = 0, isVoid = false, reason = "Giữ nguyên kết quả sau khi xem minh chứng." });
        await Sweep("POST /api/disputes/{id:int}/appeal", capB);
        await capB.PostAsJsonAsync($"/api/disputes/{_ctx["id"]}/appeal", new { reason = "Có thêm bằng chứng mới từ lịch sử đăng nhập của đội bạn." });
        await Sweep("POST /api/disputes/{id:int}/appeal/decision", org);
    }

    // ───────────────────────────── Luồng 2: lập đội + tuyển người ─────────────────────────────
    private async Task Flow2_Teams()
    {
        var (cap, capId, _) = await TeamApiTests.NewPlayerAsync(api, "qcap");
        var (p2, p2Id, p2Email) = await TeamApiTests.NewPlayerAsync(api, "qmem");
        var (p3, _, _) = await TeamApiTests.NewPlayerAsync(api, "qnew");
        var tag = "Q" + U()[..4].ToUpperInvariant();
        var team = await TeamApiTests.CreateTeamAsync(cap, "Đội Kiểm Thử Quét " + tag, tag);
        _ctx["id"] = _ctx["teamId"] = team.ToString();
        _ctx["targetAccountId"] = p2Id.ToString();
        _ctx["accountId"] = p2Id.ToString();
        _json["POST /api/teams/{id:int}/invite"] = _json.GetValueOrDefault("POST /api/teams/{id:int}/invite") ?? new JsonObject { ["identifier"] = p2Email };
        ReplaceSampleString("POST /api/teams/{id:int}/invite", p2Email);

        await Sweep("POST /api/teams", p3);
        await Sweep("POST /api/teams/{id:int}/invite", cap);
        await SetFromDb("teamMemberId", $"SELECT MAX(TeamMemberID) FROM TeamMember WHERE TeamID=@t AND AccountID={p2Id}", team);
        await Sweep("POST /api/teams/invitations/{teamMemberId:int}/decline", p2);
        await cap.PostAsJsonAsync($"/api/teams/{team}/invite", new { identifier = p2Email, email = p2Email });
        await SetFromDb("teamMemberId", $"SELECT MAX(TeamMemberID) FROM TeamMember WHERE TeamID=@t AND AccountID={p2Id}", team);
        await Sweep("POST /api/teams/invitations/{teamMemberId:int}/accept", p2);
        await Sweep("DELETE /api/teams/{id:int}/invite", cap);
        await Sweep("POST /api/teams/join", p3);
        await Sweep("POST /api/teams/{id:int}/members/{targetAccountId:int}/approve", cap);
        await Sweep("POST /api/teams/{id:int}/members/{targetAccountId:int}/reject", cap);
        await Sweep("POST /api/teams/{id:int}/members/{targetAccountId:int}/slot", cap);
        await Sweep("POST /api/teams/{id:int}/members/swap-slot", cap);
        await Sweep("POST /api/Recruitment/lfp", cap);
        await Sweep("POST /api/Recruitment/lft", p3);
        await Sweep("POST /api/Recruitment/apply", p3);
        await Sweep("POST /api/Recruitment/invite", cap);
        await SetFromDb("requestId", "SELECT MAX(TeamMemberID) FROM TeamMember WHERE TeamID=@t AND Status='PENDING'", team);
        await Sweep("POST /api/Recruitment/applications/{requestId}/review", cap);
        await SetFromDb("teamMemberId", "SELECT MAX(TeamMemberID) FROM TeamMember WHERE TeamID=@t", team);
        await Sweep("POST /api/Recruitment/applications/{teamMemberId:int}/withdraw", p3);
        await Sweep("POST /api/teams/{id:int}/captain", cap);
        await Sweep("POST /api/teams/{id:int}/leave", p2);
        await Sweep("DELETE /api/teams/{id:int}/members/{targetAccountId:int}", cap);
        await Sweep("DELETE /api/teams/{id:int}", cap);
        _ = capId;
    }

    // ───────────────────────────── Đơn vị tổ chức ─────────────────────────────
    private async Task Side_Organizations(HttpClient admin)
    {
        var (o1, o1Id, _) = await Scenario.NewOrganizerAsync(api);
        var (o2, o2Id, e2) = await Scenario.NewOrganizerAsync(api);
        var (_, _, e3) = await Scenario.NewOrganizerAsync(api);
        _json["POST /api/organizations"] = new JsonObject
        {
            ["name"] = "Đơn Vị Kiểm Thử Quét {U}", ["organizationType"] = "INDIVIDUAL", ["memberEmails"] = new JsonArray(e2, e3),
            ["contactEmail"] = "lienhe.{U}@test.etoms.vn", ["contactPhone"] = "0912345678", ["description"] = "Đơn vị lập ra để kiểm thử dữ liệu nhập bừa."
        };
        await Sweep("POST /api/organizations/invitee-check", o1);
        await Sweep("POST /api/organizations", o1);
        var orgId = await TestDb.ScalarAsync<int?>(@"SELECT MAX(o.OrganizationID) FROM Organization o JOIN OrganizationMember m ON m.OrganizationID=o.OrganizationID
            WHERE m.AccountID=@a AND m.Role='CHAIR'", ("@a", o1Id));
        Assert.True(orgId is > 0, "không tạo được đơn vị để quét");
        _ctx["organizationId"] = orgId!.Value.ToString();
        await SetFromDb("memberId", $"SELECT MAX(OrganizationMemberID) FROM OrganizationMember WHERE OrganizationID=@t AND AccountID={o2Id}", orgId.Value);
        await Sweep("PUT /api/organizations/{organizationId:int}", o1);
        await Sweep("POST /api/organizations/{organizationId:int}/documents", o1);
        await Sweep("POST /api/organizations/{organizationId:int}/members", o1);
        await Sweep("POST /api/organizations/{organizationId:int}/members/{memberId:int}/decline", o2);
        await Sweep("POST /api/organizations/{organizationId:int}/members/{memberId:int}/accept", o2);
        await Sweep("PATCH /api/organizations/{organizationId:int}/members/{memberId:int}", o1);
        await Sweep("POST /api/organizations/{organizationId:int}/review", admin);
        await Sweep("POST /api/organizations/{organizationId:int}/chair-transfer", o1);
        await Sweep("POST /api/organizations/{organizationId:int}/suspension", admin);
    }

    // ───────────────────────────── Hồ sơ, tài khoản, quản trị, đăng nhập ─────────────────────────────
    private async Task Side_AccountAdminAuth(HttpClient admin)
    {
        var (px, pxId, pxEmail) = await TeamApiTests.NewPlayerAsync(api, "qacc");
        var (_, pzId, _) = await TeamApiTests.NewPlayerAsync(api, "qban");
        _ctx["accountId"] = pxId.ToString();
        _ctx["id"] = pzId.ToString();
        foreach (var k in new[]
        {
            "PUT /api/profiles/{accountId:int}", "PUT /api/profiles/{accountId:int}/games/{gameId:int}",
            "PUT /api/profiles/{accountId:int}/notification-preferences", "POST /api/profiles/{accountId:int}/avatar",
            "POST /api/profiles/{accountId:int}/identity-documents", "POST /api/notifications/read-all"
        }) await Sweep(k, px);
        // Ảnh đại diện từ link: chỉ dùng địa chỉ bị chặn (không ra mạng ngoài khi kiểm thử).
        _json["POST /api/profiles/{accountId:int}/avatar/fetch"] = new JsonObject { ["url"] = "http://127.0.0.1:1/anh.png" };
        await Sweep("POST /api/profiles/{accountId:int}/avatar/fetch", px);
        await SetFromDb("notificationId", "SELECT MAX(NotificationID) FROM Notification WHERE AccountID=@t", pxId);
        await Sweep("POST /api/notifications/{notificationId:int}/read", px);

        await Sweep("POST /api/me/organizer-request", px);
        await Sweep("DELETE /api/me/organizer-request", px);
        await px.PostAsJsonAsync("/api/me/organizer-request", new { note = "Em muốn làm Ban tổ chức giải cho CLB của trường.", proposedEmail = $"btc.q{U()}@test.etoms.vn" });
        await Sweep("POST /api/admin/organizer-requests/{accountId:int}/reject", admin);
        await px.PostAsJsonAsync("/api/me/organizer-request", new { note = "Em muốn làm Ban tổ chức giải cho CLB của trường.", proposedEmail = $"btc.q{U()}@test.etoms.vn" });
        _json["POST /api/admin/organizer-requests/{accountId:int}/approve"] = new JsonObject
            { ["organizerEmail"] = "btc.q{U}@test.etoms.vn", ["organizerFullName"] = "Ban Tổ Chức Kiểm Thử" };
        await Sweep("POST /api/admin/organizer-requests/{accountId:int}/approve", admin);
        await Sweep("POST /api/me/organizer-request/organizer-password/reveal", px);
        await Sweep("POST /api/me/organizer-request/organizer-password/reissue", px);
        await Sweep("POST /api/admin/organizer-requests/{accountId:int}/reissue-approve", admin);
        _json["POST /api/me/change-password"] = new JsonObject
            { ["currentPassword"] = "Test@12345", ["newPassword"] = "Moi@123456", ["confirmPassword"] = "Moi@123456" };
        await Sweep("POST /api/me/change-password", px);

        await Sweep("POST /api/admin/accounts/{id:int}/ban", admin);
        await Sweep("POST /api/admin/accounts/{id:int}/unban", admin);
        await Sweep("POST /api/admin/accounts/{id:int}/request-handover", admin);

        // Danh mục dùng chung (game, banner, mẫu thông báo): quét xong thì trả DB kiểm thử về như cũ để các test khác không đổi.
        var maxGame = await TestDb.ScalarAsync<int>("SELECT MAX(GameID) FROM Game");
        var maxBanner = await TestDb.ScalarAsync<int?>("SELECT MAX(SystemBannerID) FROM SystemBanner") ?? 0;
        var template = await TestDb.ScalarAsync<string>("SELECT CONCAT(Title, '\u001f', Body) FROM ContentItem WHERE Kind='TEMPLATE' AND NotificationType='NEWS'");
        try
        {
            await Sweep("POST /api/admin/games", admin);
            var game = await TestDb.ScalarAsync<int>("SELECT MAX(GameID) FROM Game");
            if (game > maxGame)
            {
                _ctx["id"] = _ctx["gameId"] = game.ToString();
                await Sweep("PUT /api/admin/games/{id:int}", admin);
                await Sweep("POST /api/admin/games/{id:int}/toggle", admin);
                await Sweep("POST /api/game-rules/{gameId:int}/rulesets", admin);
                await SetFromDb("rulesetId", "SELECT MAX(GameRulesetID) FROM GameRuleset WHERE GameID=@t", game);
                await Sweep("PUT /api/game-rulesets/{rulesetId:int}", admin);
                await Sweep("POST /api/game-rulesets/{rulesetId:int}/maps", admin);
                await SetFromDb("mapId", "SELECT MAX(GameMapID) FROM GameMap WHERE GameRulesetID=" + _ctx.GetValueOrDefault("rulesetId", "0"), 0);
                await Sweep("POST /api/game-rulesets/{rulesetId:int}/maps/{mapId:int}", admin);
                await Sweep("POST /api/game-rulesets/{rulesetId:int}/positions", admin);
                await SetFromDb("positionId", "SELECT MAX(GamePositionID) FROM GamePosition WHERE GameRulesetID=" + _ctx.GetValueOrDefault("rulesetId", "0"), 0);
                await Sweep("PUT /api/game-rulesets/{rulesetId:int}/positions/{positionId:int}", admin);
                await Sweep("POST /api/game-rulesets/{rulesetId:int}/positions/{positionId:int}/move", admin);
            }
            await Sweep("POST /api/admin/banners", admin);
            await SetFromDb("id", "SELECT MAX(SystemBannerID) FROM SystemBanner WHERE SystemBannerID > @t", maxBanner);
            await Sweep("PUT /api/admin/banners/{id:int}", admin);
            await Sweep("POST /api/admin/banners/{id:int}/toggle", admin);
            await Sweep("DELETE /api/admin/banners/{id:int}", admin);
            await Sweep("POST /api/admin/news", admin);
            await SetFromDb("id", "SELECT MAX(ContentItemID) FROM ContentItem WHERE Kind='NEWS' AND TournamentID IS NULL", 0);
            await Sweep("PUT /api/admin/news/{id:int}", admin);
            _ctx["type"] = "NEWS";
            await Sweep("PUT /api/admin/notification-templates/{type}", admin);
            await Sweep("POST /api/admin/announcements", admin);
        }
        finally
        {
            var games = $"SELECT GameID FROM Game WHERE GameID > {maxGame}";
            await TestDb.ExecAsync($"DELETE FROM GameMap WHERE GameRulesetID IN (SELECT GameRulesetID FROM GameRuleset WHERE GameID IN ({games}))");
            await TestDb.ExecAsync($"DELETE FROM GamePosition WHERE GameRulesetID IN (SELECT GameRulesetID FROM GameRuleset WHERE GameID IN ({games}))");
            await TestDb.ExecAsync($"DELETE FROM GameRuleset WHERE GameID IN (SELECT GameID FROM (SELECT GameID FROM Game WHERE GameID > {maxGame}) g)");
            await TestDb.ExecAsync($"DELETE FROM Game WHERE GameID > {maxGame}");
            await TestDb.ExecAsync("DELETE FROM SystemBanner WHERE SystemBannerID > @b", ("@b", maxBanner));
            if (template?.Split('\u001f') is [var title, var body])
                await TestDb.ExecAsync("UPDATE ContentItem SET Title=@t, Body=@b WHERE Kind='TEMPLATE' AND NotificationType='NEWS'", ("@t", title), ("@b", body));
            _ctx["gameId"] = Scenario.FcOnline.ToString();
        }

        // Đăng nhập / đăng ký / quên mật khẩu: mỗi yêu cầu một khách mới (giới hạn tần suất tính theo IP).
        foreach (var k in new[]
        {
            "POST /auth/register", "POST /auth/login", "POST /auth/forgot-password", "POST /auth/reset-password/check",
            "POST /auth/reset-password", "POST /auth/verify-email", "POST /auth/resend-verification", "POST /auth/refresh", "POST /auth/logout"
        }) await Sweep(k, () => api.Anonymous());
        _ = pxEmail;
    }

    // Lệnh ghi chưa nằm trong luồng nào ở trên: vẫn quét, với ngữ cảnh cuối cùng.
    private async Task Leftovers(HttpClient org, HttpClient admin)
    {
        var skip = new HashSet<string>
        {
            "POST /auth/google",                               // gọi máy chủ Google thật
            "POST /api/tournaments/{tournamentId:int}/cancel", // quét riêng ở cuối
            "POST /api/tournaments/{tournamentId:int}/unpublish", "POST /api/tournaments/{tournamentId:int}/publish"
        };
        var (p, _, _) = await TeamApiTests.NewPlayerAsync(api, "qlft");
        foreach (var ep in _eps.Values.Where(e => e.Method != "GET" && !_covered.Contains(e.Key) && !skip.Contains(e.Key)).ToList())
        {
            output.WriteLine("quét bổ sung: " + ep.Key);
            await Sweep(ep.Key, org, p, admin);
        }
        var tid = await Scenario.CreatePublishedAsync(org, Name("hủy"));
        _ctx["id"] = _ctx["tournamentId"] = tid.ToString();
        await Sweep("POST /api/tournaments/{tournamentId:int}/unpublish", org);
        await Sweep("POST /api/tournaments/{tournamentId:int}/publish", org);
        await Sweep("POST /api/tournaments/{tournamentId:int}/cancel", org);
    }

    // Dữ liệu lạ đã vào DB: mọi lệnh đọc, với mọi loại người dùng, trên đúng các giải/trận/đội vừa quét, không được 5xx.
    private async Task ReadEverything(HttpClient org, HttpClient admin)
    {
        var (p, _, _) = await TeamApiTests.NewPlayerAsync(api, "qget");
        var tournaments = await TestDb.ScalarAsync<string>(
            "SELECT GROUP_CONCAT(TournamentID) FROM (SELECT TournamentID FROM Tournament WHERE Name LIKE 'Giải Kiểm Thử Quét%' ORDER BY TournamentID DESC LIMIT 6) x") ?? "";
        var clients = new[] { api.Anonymous(), p, org, admin, await api.As(Scenario.FcCaptains[0]) };
        foreach (var t in tournaments.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            _ctx["id"] = _ctx["tournamentId"] = t;
            await SetFromDb("matchId", "SELECT MIN(MatchID) FROM `Match` WHERE TournamentID=@t", int.Parse(t));
            foreach (var ep in _eps.Values.Where(e => e.Method == "GET"))
                foreach (var c in clients)
                    await Fire(c, ep.Key, "đọc", HttpMethod.Get, Fill(ep.Pattern), null, false);
        }
    }

    // ───────────────────────────── máy quét ─────────────────────────────
    private readonly Dictionary<string, JsonObject> _json = [];
    private readonly Dictionary<string, (Dictionary<string, string> Fields, List<string> Files)> _forms = [];

    private Task Sweep(string key, params HttpClient[] clients) => Sweep(key, clients.Select(c => (Func<HttpClient>)(() => c)).ToArray());

    private Task Sweep(string key, Func<HttpClient> fresh) => Sweep(key, [fresh]);

    private async Task Sweep(string key, Func<HttpClient>[] clients)
    {
        if (!_eps.TryGetValue(key, out var ep)) { output.WriteLine("KHÔNG CÓ LỆNH " + key); return; }
        _covered.Add(key);
        var method = new HttpMethod(ep.Method);
        foreach (var client in clients)
            foreach (var mu in Mutations(ep))
                await Fire(client(), key, mu.Label, method, Fill(ep.Pattern), mu.Body, mu.Suspicious);
    }

    private async Task Fire(HttpClient client, string key, string label, HttpMethod method, string url, Func<HttpContent?>? body, bool suspicious)
    {
        _requests++;
        using var req = new HttpRequestMessage(method, url) { Content = body?.Invoke() };
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        HttpResponseMessage res;
        var escapesBefore = api.Factory!.Escapes.Count;
        try { res = await client.SendAsync(req, cts.Token); }
        catch (OperationCanceledException) { _timeouts.Add($"{key} [{label}]"); return; }
        var status = (int)res.StatusCode;
        var text = await res.Content.ReadAsStringAsync();
        _codes[status] = _codes.GetValueOrDefault(status) + 1;
        var where = $"{key} [{label}] -> {status}";
        if (api.Factory.Escapes.Count > escapesBefore) _escapedAt.Add(where);
        if (status == 401) _unauthorized[key] = _unauthorized.GetValueOrDefault(key) + 1;
        if (status >= 500) _serverErrors.Add($"{where} {Trim(text)}");
        else if (status >= 400 && status is not (401 or 405 or 429))
        {
            var msg = MessageOf(text);
            if (string.IsNullOrWhiteSpace(msg)) { if (status is not (403 or 404)) _noReason.Add($"{where} «{Trim(text)}»"); }
            else if (!LooksVietnamese(msg)) _english.Add($"{where} «{Trim(msg)}»");
        }
        else if (status < 300 && suspicious) _accepted.Add($"{key} [{label}]");
    }

    private IEnumerable<Mutation> Mutations(Ep ep)
    {
        var shape = ShapeOf(ep.Action);
        _samples.TryGetValue(ep.Key, out var sample);
        var isForm = shape.FormFields.Count > 0 || shape.FileFields.Count > 0 || (sample?.StartsWith("{\"form\"") ?? false) || _forms.ContainsKey(ep.Key);
        if (isForm) return FormMutations(ep, shape, sample);
        if (shape.JsonType is not null || sample is not null || _json.ContainsKey(ep.Key)) return JsonMutations(ep, shape, sample);
        // Lệnh không có thân: gửi không thân, thân rỗng, thân lạ.
        return
        [
            new("không thân", () => null, false),
            new("{}", () => JsonBody("{}"), false),
            new("thân lạ", () => JsonBody("{\"x\":\"<script>alert(1)</script>\",\"id\":-1}"), false)
        ];
    }

    private IEnumerable<Mutation> JsonMutations(Ep ep, Shape shape, string? sample)
    {
        var props = JsonProps(shape.JsonType);
        JsonNode? root = _json.TryGetValue(ep.Key, out var given) ? given.DeepClone()
            : sample is not null ? TryParse(sample)
            : shape.JsonType is not null ? Default(shape.JsonType, "", 0) : null;
        if (root is JsonObject obj) { Remap(obj); Uniquify(obj); }

        var list = new List<Mutation>
        {
            new("{}", () => JsonBody("{}"), false),
            new("null", () => JsonBody("null"), false),
        };
        if (root is not JsonObject baseObj)
        {
            if (root is not null) list.Add(new("gốc", () => JsonBody(root.ToJsonString()), false));
            return list;
        }
        var names = baseObj.Select(p => p.Key).Union(props.Keys, StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var name in names)
        {
            var node = baseObj.FirstOrDefault(p => string.Equals(p.Key, name, StringComparison.OrdinalIgnoreCase));
            var kind = props.TryGetValue(name, out var t) ? KindOf(t) : KindOf(node.Value);
            list.Add(new($"{name}: bỏ trường", () => JsonBody(With(baseObj, name, null, remove: true)), false));
            foreach (var (label, value, susp) in Variants(kind, node.Value))
                list.Add(new($"{name}: {label}", () => JsonBody(With(baseObj, name, value)), susp));
            // Mảng đối tượng (vòng đấu, đội hình...): đổi từng trường của phần tử đầu.
            if (node.Value is JsonArray { Count: > 0 } arr && arr[0] is JsonObject el)
                foreach (var sub in el.Select(p => p.Key).ToList())
                    foreach (var (label, value, susp) in Variants(KindOf(el[sub]), el[sub]))
                        list.Add(new($"{name}[0].{sub}: {label}", () =>
                        {
                            var copy = (JsonObject)baseObj.DeepClone();
                            var target = (JsonObject)copy.First(p => p.Key == node.Key).Value!.AsArray()[0]!;
                            target[sub] = value?.DeepClone();
                            return JsonBody(copy.ToJsonString());
                        }, susp));
        }
        list.Add(new("gốc", () => JsonBody(baseObj.ToJsonString()), false));
        return list;
    }

    private IEnumerable<Mutation> FormMutations(Ep ep, Shape shape, string? sample)
    {
        Dictionary<string, string> fields; List<string> files;
        if (_forms.TryGetValue(ep.Key, out var given)) (fields, files) = (new(given.Fields), new(given.Files));
        else if (sample is not null && TryParse(sample) is JsonObject s && s["form"] is JsonObject f)
        {
            fields = f.ToDictionary(p => p.Key, p => p.Value?.GetValue<string>() ?? "");
            files = s["files"]?.AsArray().Select(x => x!.GetValue<string>()).ToList() ?? [];
        }
        else
        {
            fields = shape.FormFields.ToDictionary(x => x.Name, x => Default(x.Type, x.Name, 1)?.ToString() ?? "");
            files = [.. shape.FileFields.Take(1)];
        }
        foreach (var (n, _) in shape.FormFields) fields.TryAdd(n, "");
        foreach (var k in fields.Keys.ToList())
        {
            if (k.EndsWith("Id", StringComparison.OrdinalIgnoreCase) && _ctx.TryGetValue(k, out var id) && int.TryParse(fields[k], out _)) fields[k] = id;
            if (k.Equals("name", StringComparison.OrdinalIgnoreCase)) fields[k] = "Đội Kiểm Thử Quét {U}";
            if (k.Equals("tag", StringComparison.OrdinalIgnoreCase)) fields[k] = "Q{T}";
        }
        var fileNames = files.Union(shape.FileFields.Take(1)).Distinct().ToList();

        HttpContent Build(Dictionary<string, string> fs, Func<string, HttpContent?>? file)
        {
            var form = new MultipartFormDataContent();
            foreach (var (k, v) in fs) form.Add(new StringContent(Expand(v)), k);
            foreach (var fn in fileNames)
            {
                var c = file is null ? Png("anh.png") : file(fn);
                if (c is not null) form.Add(c, fn, c.Headers.ContentDisposition?.FileName?.Trim('"') ?? "anh.png");
            }
            return form;
        }

        var list = new List<Mutation> { new("gốc", () => Build(fields, null), false) };
        foreach (var name in fields.Keys.ToList())
        {
            list.Add(new($"{name}: bỏ trường", () => Build(fields.Where(x => x.Key != name).ToDictionary(), null), false));
            foreach (var (label, value, susp) in new (string, string, bool)[]
            {
                ("rỗng", "", false), ("khoảng trắng", "   ", true), ("4000 ký tự", Long, true), ("script", "<script>alert('x')</script>", false),
                ("emoji", "😀🎮🔥", false), ("-1", "-1", true), ("tràn số", "99999999999", false), ("chữ thay số", "abc", false),
                ("JSON hỏng", "[{\"accountId\":", false), ("chuỗi ngày 0001", "0001-01-01T00:00:00", true)
            })
                list.Add(new($"{name}: {label}", () => Build(new Dictionary<string, string>(fields) { [name] = value }, null), susp));
        }
        foreach (var fn in fileNames)
        {
            list.Add(new($"{fn}: không tệp", () => Build(fields, _ => null), false));
            list.Add(new($"{fn}: tệp rỗng", () => Build(fields, _ => Upload([], "rong.png", "image/png")), false));
            list.Add(new($"{fn}: ảnh giả", () => Build(fields, _ => Upload(Encoding.UTF8.GetBytes("không phải ảnh"), "gia.png", "image/png")), false));
            list.Add(new($"{fn}: tệp .exe", () => Build(fields, _ => Upload([0x4D, 0x5A, 0x90, 0x00], "virus.exe", "application/octet-stream")), false));
            list.Add(new($"{fn}: tên tệp lạ", () => Build(fields, _ => Upload(Scenario.EvidencePng, "../../<script>.png", "image/png")), false));
        }
        return list;
    }

    private static IEnumerable<(string Label, JsonNode? Value, bool Suspicious)> Variants(Kind kind, JsonNode? current) => kind switch
    {
        Kind.Str =>
        [
            ("null", null, false), ("rỗng", "", false), ("khoảng trắng", "   ", true), ("1 ký tự", "a", false), ("4000 ký tự", Long, true),
            ("script", "<script>alert('x')</script><img src=x onerror=alert(1)>", false), ("emoji", "😀🎮🔥 中文 ñ", false),
            ("SQL", "'; DROP TABLE Team; -- ", false), ("ký tự điều khiển", "\u0000\u0007\u001b", true), ("số thay chữ", 12345, false),
            ("mã lạ", "XYZ_KHONG_CO", false)
        ],
        Kind.Int =>
        [
            ("null", null, false), ("-1", -1, true), ("0", 0, false), ("int.Max", int.MaxValue, true), ("tràn số", 99999999999L, false),
            ("chữ", "abc", false), ("số lẻ", 1.5, false), ("chuỗi rỗng", "", false), ("id lạ", 999999, false)
        ],
        Kind.Dec => [("null", null, false), ("-1", -1, true), ("rất lớn", 1e15, true), ("tràn", 1e30, false), ("chữ", "abc", false)],
        Kind.Bool => [("null", null, false), ("chữ", "abc", false), ("số", 2, false)],
        Kind.Date =>
        [
            ("null", null, false), ("rỗng", "", false), ("chữ", "abc", false), ("năm 0001", "0001-01-01T00:00:00", true),
            ("năm 9999", "9999-12-31T23:59:59", true), ("30/02", "2026-02-30T10:00:00", false),
            ("5 năm trước", DateTime.UtcNow.AddYears(-5).ToString("s"), true), ("50 năm sau", DateTime.UtcNow.AddYears(50).ToString("s"), true)
        ],
        Kind.Arr =>
        [
            ("null", null, false), ("mảng rỗng", new JsonArray(), false), ("[null]", new JsonArray((JsonNode?)null), false),
            ("300 phần tử", new JsonArray(Enumerable.Range(0, 300).Select(_ => (current as JsonArray)?.FirstOrDefault()?.DeepClone() ?? JsonValue.Create("x")).ToArray()), true),
            ("chữ", "abc", false)
        ],
        Kind.Obj => [("null", null, false), ("{}", new JsonObject(), false), ("chữ", "abc", false)],
        _ => [("null", null, false), ("chữ", "abc", false), ("-1", -1, false)]
    };

    // ───────────────────────────── tiện ích ─────────────────────────────
    private Ep? Describe(string key)
    {
        var ds = api.Factory!.Services.GetRequiredService<EndpointDataSource>();
        foreach (var e in ds.Endpoints.OfType<RouteEndpoint>())
        {
            if (e.Metadata.GetMetadata<ControllerActionDescriptor>() is not { } cad) continue;
            foreach (var m in e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["GET"])
                if (EndpointRecorder.Key(m, e.RoutePattern.RawText!) == key) return new Ep(key, m, e.RoutePattern.RawText!, cad);
        }
        return null;
    }

    private static Dictionary<string, string> LoadSamples()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Integration", "Data", "sample-bodies.json");
        return File.Exists(path) ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path))! : [];
    }

    private void ReplaceSampleString(string key, string email)
    {
        if (_samples.TryGetValue(key, out var s) && TryParse(s) is JsonObject o)
        {
            foreach (var p in o.ToList())
                if (p.Value is JsonValue v && v.TryGetValue<string>(out var str) && str.Contains('@')) o[p.Key] = email;
            _json[key] = o;
        }
    }

    private async Task SetFromDb(string name, string sql, int t)
    {
        var v = await TestDb.ScalarAsync<object>(sql, ("@t", t));
        if (v is null or DBNull) _ctx.Remove(name);
        else _ctx[name] = Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture)!;
    }

    private async Task<(Dictionary<string, string>, List<string>)> RegistrationFormAsync(HttpClient captain, int tid)
    {
        var opts = (await (await captain.GetAsync($"/api/tournaments/{tid}/registration-options")).OkJsonAsync()).Data();
        var team = opts.GetProperty("teams").EnumerateArray().First();
        var members = team.GetProperty("members").EnumerateArray().ToList();
        var starters = opts.GetProperty("starterCount").GetInt32();
        var lineup = members.Where(m => m.Str("teamSlot") == "STARTER").Take(starters)
            .Select(m => new { accountId = m.GetProperty("accountId").GetInt32(), slot = "STARTER" }).ToList();
        return (new Dictionary<string, string>
        {
            ["teamId"] = team.GetProperty("teamId").GetInt32().ToString(), ["lineupJson"] = JsonSerializer.Serialize(lineup),
            ["saveAsDraft"] = "false", ["acceptRulebook"] = "true",
            ["declaredAmount"] = opts.GetProperty("entryFee").GetDecimal().ToString(System.Globalization.CultureInfo.InvariantCulture)
        }, ["paymentProof"]);
    }

    [GeneratedRegex(@"\{(\w+)(:[^}]*)?\}")]
    private static partial Regex RouteParam();

    private string Fill(string pattern) => "/" + RouteParam().Replace(pattern.TrimStart('/'), m => _ctx.GetValueOrDefault(m.Groups[1].Value, "999999"));

    private void Remap(JsonObject o)
    {
        foreach (var p in o.ToList())
        {
            if (p.Key.EndsWith("Id", StringComparison.OrdinalIgnoreCase) && p.Value is JsonValue v && v.TryGetValue<int>(out _)
                && _ctx.TryGetValue(p.Key, out var id) && int.TryParse(id, out var n))
                o[p.Key] = n;
            else if (p.Value is JsonObject inner) Remap(inner);
        }
    }

    private static void Uniquify(JsonObject o)
    {
        foreach (var p in o.ToList())
        {
            if (p.Value is not JsonValue v || !v.TryGetValue<string>(out var s)) continue;
            var k = p.Key.ToLowerInvariant();
            if (k is "name" or "tournamentname" or "title") o[p.Key] = s.Length > 0 && char.IsLetter(s[0]) && k != "title" ? "Giải Kiểm Thử Quét {U}" : s + " {U}";
            else if (k is "tag" or "shortcode") o[p.Key] = "Q{T}";
            else if (k.Contains("email") && s.Contains('@') && !s.EndsWith("@demo.etoms") && !s.EndsWith("etoms.local")) o[p.Key] = "kt.{U}@test.etoms.vn";
        }
    }

    private static string Expand(string s) => s.Replace("{U}", U()).Replace("{T}", U()[..4].ToUpperInvariant());

    private static HttpContent JsonBody(string json) => new StringContent(Expand(json), Encoding.UTF8, "application/json");

    private static string With(JsonObject baseObj, string name, JsonNode? value, bool remove = false)
    {
        var copy = (JsonObject)baseObj.DeepClone();
        var key = copy.Select(p => p.Key).FirstOrDefault(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase)) ?? name;
        if (remove) copy.Remove(key); else copy[key] = value?.DeepClone();
        return copy.ToJsonString();
    }

    private static ByteArrayContent Upload(byte[] bytes, string name, string type)
    {
        var c = new ByteArrayContent(bytes);
        c.Headers.ContentType = new MediaTypeHeaderValue(type);
        c.Headers.ContentDisposition = new ContentDispositionHeaderValue("form-data") { FileName = name };
        return c;
    }

    private static ByteArrayContent Png(string name) => Upload(Scenario.Png(64, 64), name, "image/png");

    private static JsonNode? TryParse(string s) { try { return JsonNode.Parse(s); } catch { return null; } }

    private static string? MessageOf(string body)
    {
        if (TryParse(body) is not JsonObject o) return null;
        var m = o.FirstOrDefault(p => p.Key.Equals("message", StringComparison.OrdinalIgnoreCase)).Value;
        return m is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    }

    [GeneratedRegex("[àáạảãâầấậẩẫăằắặẳẵèéẹẻẽêềếệểễìíịỉĩòóọỏõôồốộổỗơờớợởỡùúụủũưừứựửữỳýỵỷỹđ]", RegexOptions.IgnoreCase)]
    private static partial Regex VietnameseLetter();

    [GeneratedRegex(@"\b(The (value|field|JSON)|is required|is invalid|One or more|Exception|Object reference|Sequence contains|could not be converted|must be)\b")]
    private static partial Regex FrameworkEnglish();

    private static bool LooksVietnamese(string m) => VietnameseLetter().IsMatch(m) && !FrameworkEnglish().IsMatch(m);

    private static string Trim(string s) => s.Length > 220 ? s[..220] : s;

    private static Shape ShapeOf(ControllerActionDescriptor a)
    {
        Type? json = null;
        var form = new List<(string, Type)>();
        var files = new List<string>();
        foreach (var p in a.Parameters)
        {
            var src = p.BindingInfo?.BindingSource;
            var name = p.BindingInfo?.BinderModelName ?? p.Name;
            if (src == BindingSource.Body) json = p.ParameterType;
            else if (IsFile(p.ParameterType)) files.Add(name);
            else if (src == BindingSource.Form || src == BindingSource.FormFile)
            {
                if (IsSimple(p.ParameterType)) form.Add((name, p.ParameterType));
                else
                    foreach (var pr in p.ParameterType.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(x => x.CanWrite))
                    {
                        var fname = pr.GetCustomAttribute<FromFormAttribute>()?.Name ?? pr.Name;
                        if (IsFile(pr.PropertyType)) files.Add(fname); else form.Add((fname, pr.PropertyType));
                    }
            }
        }
        return new(json, form, files);
    }

    private static bool IsFile(Type t) => typeof(IFormFile).IsAssignableFrom(t) || typeof(IFormFileCollection).IsAssignableFrom(t)
        || (t.IsGenericType && t.GetGenericArguments()[0] == typeof(IFormFile));

    private static bool IsSimple(Type t)
    {
        t = Nullable.GetUnderlyingType(t) ?? t;
        return t.IsPrimitive || t.IsEnum || t == typeof(string) || t == typeof(decimal) || t == typeof(DateTime) || t == typeof(DateTimeOffset) || t == typeof(DateOnly) || t == typeof(Guid);
    }

    private static Dictionary<string, Type> JsonProps(Type? t)
    {
        var d = new Dictionary<string, Type>(StringComparer.OrdinalIgnoreCase);
        if (t is null || IsSimple(t) || t.IsArray) return d;
        foreach (var p in t.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            d[p.GetCustomAttribute<System.Text.Json.Serialization.JsonPropertyNameAttribute>()?.Name ?? JsonNamingPolicy.CamelCase.ConvertName(p.Name)] = p.PropertyType;
        return d;
    }

    private static Kind KindOf(Type t)
    {
        t = Nullable.GetUnderlyingType(t) ?? t;
        if (t == typeof(string) || t.IsEnum) return Kind.Str;
        if (t == typeof(int) || t == typeof(long) || t == typeof(short) || t == typeof(byte)) return Kind.Int;
        if (t == typeof(decimal) || t == typeof(double) || t == typeof(float)) return Kind.Dec;
        if (t == typeof(bool)) return Kind.Bool;
        if (t == typeof(DateTime) || t == typeof(DateTimeOffset) || t == typeof(DateOnly)) return Kind.Date;
        if (t != typeof(string) && typeof(System.Collections.IEnumerable).IsAssignableFrom(t)) return Kind.Arr;
        return t.IsClass ? Kind.Obj : Kind.Unknown;
    }

    private static Kind KindOf(JsonNode? n) => n switch
    {
        JsonArray => Kind.Arr,
        JsonObject => Kind.Obj,
        JsonValue v when v.TryGetValue<string>(out var s) => Regex.IsMatch(s, @"^\d{4}-\d{2}-\d{2}") ? Kind.Date : Kind.Str,
        JsonValue v when v.TryGetValue<bool>(out _) => Kind.Bool,
        JsonValue v when v.TryGetValue<int>(out _) => Kind.Int,
        JsonValue => Kind.Dec,
        _ => Kind.Unknown
    };

    private JsonNode? Default(Type t, string name, int depth)
    {
        t = Nullable.GetUnderlyingType(t) ?? t;
        var n = name.ToLowerInvariant();
        switch (KindOf(t))
        {
            case Kind.Str:
                if (t.IsEnum) return Enum.GetNames(t)[0];
                return n.Contains("email") ? "kt.{U}@test.etoms.vn" : n.Contains("phone") ? "0912345678"
                    : n.Contains("url") || n.Contains("link") ? "https://www.youtube.com/watch?v=abcdefghijk"
                    : n.Contains("password") ? "Test@12345"
                    : n is "name" or "title" ? "Giải Kiểm Thử Quét {U}"
                    : "Nội dung kiểm thử đủ dài để qua kiểm tra độ dài tối thiểu của trường này.";
            case Kind.Int: return n.EndsWith("id") && _ctx.TryGetValue(name, out var id) && int.TryParse(id, out var i) ? i : 1;
            case Kind.Dec: return 0;
            case Kind.Bool: return false;
            case Kind.Date: return t == typeof(DateOnly) ? "2001-05-20" : DateTime.UtcNow.AddDays(2).ToString("s");
            case Kind.Arr:
                var el = t.IsArray ? t.GetElementType()! : t.IsGenericType ? t.GetGenericArguments()[0] : typeof(string);
                return depth < 2 ? new JsonArray(Default(el, name, depth + 1)) : new JsonArray();
            case Kind.Obj:
                if (depth >= 3) return new JsonObject();
                var o = new JsonObject();
                foreach (var (pn, pt) in JsonProps(t)) o[pn] = Default(pt, pn, depth + 1);
                return o;
            default: return null;
        }
    }
}
