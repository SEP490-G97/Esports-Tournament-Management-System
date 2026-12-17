using System.Net.Http.Json;
using System.Text.Json;

namespace ETOMS_API.Tests.Integration.Infrastructure;

// Builds tournaments through the public API (same calls the web pages make). Direct SQL is used only to move
// timeline dates ("time travel"), never to create business data.
public static class Scenario
{
    public const string Organizer = "btc.tuan@demo.etoms";
    public const int FcOnline = 7;
    public const int OrganizationId = 2;

    public static readonly string[] FcCaptains =
        ["leehariii@demo.etoms", "sangjunior@demo.etoms", "lucero@demo.etoms", "hakumen@demo.etoms",
         "tabi@demo.etoms", "maestro@demo.etoms", "djokovic@demo.etoms", "bino7@demo.etoms"];

    public static async Task<int> CreatePublishedAsync(HttpClient org, string name, int maxTeams = 4, string format = "SINGLE_ELIMINATION",
        decimal entryFee = 0, bool requirePayment = false, int? groupCount = null, int? advancePerGroup = null, bool thirdPlace = false, bool publish = true)
    {
        var now = DateTime.UtcNow;
        var tid = (await (await org.PostAsJsonAsync("/api/TournamentSetup/step1", new
        {
            name, description = "Giải tạo tự động bởi kiểm thử tích hợp.", organizerName = "CLB Esports Sinh viên Hòa Lạc",
            organizationId = OrganizationId, location = "Trực tuyến", contactInfo = Organizer,
            gameId = FcOnline, format, hasThirdPlaceMatch = thirdPlace, groupCount, advancingPerGroup = advancePerGroup
        })).OkJsonAsync()).GetProperty("tournamentId").GetInt32();

        await (await org.PutAsJsonAsync($"/api/TournamentSetup/{tid}/step2-timeline", new
        {
            registrationOpenDate = now.AddHours(1), registrationCloseDate = now.AddDays(2),
            tournamentStartDate = now.AddDays(3), tournamentEndDate = now.AddDays(4), maxTeams
        })).OkJsonAsync();

        var board = await (await org.GetAsync($"/api/TournamentSetup/{tid}/step3-bo-config")).OkJsonAsync();
        var rounds = board.GetProperty("rounds").EnumerateArray()
            .Select(r => new { stageOrder = 1, roundName = r.Str("label") ?? "", roundNo = r.GetProperty("roundNo").GetInt32(), bestOf = 1 }).ToList();
        await (await org.PutAsJsonAsync($"/api/TournamentSetup/{tid}/step3-bo-config", new { roundConfigs = rounds })).OkJsonAsync();

        await (await org.PutAsJsonAsync($"/api/TournamentSetup/{tid}/step4-finance", new
        {
            entryFee, bankName = entryFee > 0 ? "BIDV" : "", accountNumber = entryFee > 0 ? "1234567890" : "",
            accountName = entryFee > 0 ? "NGUYEN VAN A" : "", prizePoolDescription = "Cúp và giấy chứng nhận"
        })).OkJsonAsync();

        if (!publish) return tid;
        await (await org.PostAsJsonAsync($"/api/TournamentSetup/{tid}/publish", new
        {
            requireStudentCard = false, requirePaymentBill = requirePayment, requireIgnVerify = false, additionalChecklistItems = Array.Empty<string>()
        })).OkJsonAsync();
        return tid;
    }

    public static Task OpenRegistrationAsync(int tid) =>
        TestDb.ExecAsync("UPDATE Tournament SET RegOpenAt = UTC_TIMESTAMP() - INTERVAL 1 MINUTE WHERE TournamentID=@t", ("@t", tid));

    public static Task CloseRegistrationAsync(int tid) =>
        TestDb.ExecAsync(@"UPDATE Tournament SET RegOpenAt = UTC_TIMESTAMP() - INTERVAL 2 DAY, RegCloseAt = UTC_TIMESTAMP() - INTERVAL 1 MINUTE,
            StartAt = UTC_TIMESTAMP() + INTERVAL 1 HOUR, EndAt = UTC_TIMESTAMP() + INTERVAL 20 DAY WHERE TournamentID=@t", ("@t", tid));

    // Luật 23/11: phải duyệt HƠN MỘT NỬA số suất mới sinh được nhánh, mà bước 2 cho tối thiểu 4 suất (cần 3 đội).
    // Các kịch bản 2 đội (một trận chung kết) hạ số suất xuống đúng số đội đã duyệt trên DB kiểm thử (CK_Tournament_Scale cho phép ≥ 2).
    public static Task FitSlotsToApprovedAsync(int tid) =>
        TestDb.ExecAsync(@"UPDATE Tournament t SET t.MaxTeams = GREATEST(2, (SELECT COUNT(*) FROM Registration r WHERE r.TournamentID = t.TournamentID AND r.Status = 'APPROVED'))
            WHERE t.TournamentID=@t", ("@t", tid));

    // Lineup from the registration options: starters first, then substitutes, within the tournament's limits.
    public static async Task<HttpResponseMessage> RegisterAsync(HttpClient captain, int tid, byte[]? paymentProof = null)
    {
        var opts = (await (await captain.GetAsync($"/api/tournaments/{tid}/registration-options")).OkJsonAsync()).Data();
        var starters = opts.GetProperty("starterCount").GetInt32();
        var subs = opts.GetProperty("maxSubstitutes").GetInt32();
        var team = opts.GetProperty("teams").EnumerateArray().First();
        var members = team.GetProperty("members").EnumerateArray().ToList();
        var lineup = members.Where(m => m.Str("teamSlot") == "STARTER").Take(starters)
            .Select(m => new { accountId = m.GetProperty("accountId").GetInt32(), slot = "STARTER" })
            .Concat(members.Where(m => m.Str("teamSlot") == "SUBSTITUTE").Take(subs)
                .Select(m => new { accountId = m.GetProperty("accountId").GetInt32(), slot = "SUBSTITUTE" }))
            .ToList();
        var form = Json.Form(
            ("teamId", team.GetProperty("teamId").GetInt32().ToString()),
            ("lineupJson", JsonSerializer.Serialize(lineup)),
            ("saveAsDraft", "false"),
            ("acceptRulebook", "true"));
        if (paymentProof is not null)
        {
            var file = new ByteArrayContent(paymentProof);
            file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png");
            form.Add(file, "paymentProof", "bien-lai.png");
            form.Add(new StringContent(opts.GetProperty("entryFee").GetDecimal().ToString(System.Globalization.CultureInfo.InvariantCulture)), "declaredAmount");
        }
        return await captain.PostAsync($"/api/tournaments/{tid}/registrations", form);
    }

    public static async Task<int> RegisterAndApproveAsync(ApiFixture api, HttpClient org, int tid, string captainEmail)
    {
        var regId = (await (await RegisterAsync(await api.As(captainEmail), tid)).OkJsonAsync()).Data().GetProperty("registrationId").GetInt32();
        await (await org.PostAsJsonAsync($"/api/tournaments/{tid}/registrations/{regId}/review", new { decision = "APPROVE" })).OkJsonAsync();
        return regId;
    }

    // Published → registrations approved → bracket generated, locked, round 1 scheduled and started (ONGOING).
    public static Task<int> CreateOngoingAsync(ApiFixture api, string name, params string[] captains)
        => CreateOngoingWithThresholdAsync(api, name, null, captains);

    // Same, with the penalty threshold of UC-35 published before the tournament starts (through the API).
    // Lịch thi đấu không cho một tuyển thủ có hai trận chồng giờ ở hai giải (góp ý 22/11). Các giải kiểm thử dùng lại cùng các đội
    // trưởng FC Online nên mỗi giải nhận một khung giờ riêng (cách nhau 3 giờ; trận BO1 chiếm 60 phút), và các giải kiểm thử
    // còn treo của lần chạy trước được hủy một lần ở đầu lần chạy (chỉ giải tên "Giải Kiểm Thử…", chỉ trên DB kiểm thử cục bộ).
    private static int _slot;
    private static readonly DateTime RunStartedUtc = DateTime.UtcNow;
    private static Task? _cleanup;
    private static readonly object CleanupLock = new();

    public static DateTime NextScheduleSlot() => DateTime.UtcNow.AddHours(1).AddMinutes(5).AddHours(3 * Interlocked.Increment(ref _slot));

    public static Task CleanupPreviousRunsAsync()
    {
        lock (CleanupLock)
            return _cleanup ??= TestDb.ExecAsync(@"UPDATE Tournament SET Status = 'CANCELLED', CancelReason = 'Dọn giải kiểm thử của lần chạy trước'
                WHERE Name LIKE 'Giải Kiểm Thử%' AND Status IN ('PUBLISHED','ONGOING') AND CreatedAt < @t", ("@t", RunStartedUtc.AddSeconds(-2)));   // đệm 2 giây (DATETIME làm tròn giây); lần chạy liền trước vẫn được dọn
    }

    public static async Task<int> CreateOngoingWithThresholdAsync(ApiFixture api, string name, int? penaltyThreshold, params string[] captains)
    {
        await CleanupPreviousRunsAsync();
        var org = await api.As(Organizer);
        var tid = await CreatePublishedAsync(org, name, maxTeams: Math.Max(4, captains.Length));
        if (penaltyThreshold is int th)
            await (await org.PutAsJsonAsync($"/api/tournaments/{tid}/penalty-threshold", new { threshold = th })).OkJsonAsync();
        await OpenRegistrationAsync(tid);
        foreach (var c in captains) await RegisterAndApproveAsync(api, org, tid, c);
        await CloseRegistrationAsync(tid);
        if (captains.Length < 3) await FitSlotsToApprovedAsync(tid);
        await (await org.PostAsJsonAsync($"/api/tournaments/{tid}/bracket/generate", new { seedingMethod = "RANDOM_DRAW" })).OkJsonAsync();
        await (await org.PostAsync($"/api/tournaments/{tid}/bracket/lock", null)).OkJsonAsync();
        var board = (await (await org.GetAsync($"/api/tournaments/{tid}/schedule")).OkJsonAsync()).Data();
        var first = board.GetProperty("rounds").EnumerateArray().First();
        await (await org.PostAsJsonAsync($"/api/tournaments/{tid}/schedule/round", new
        {
            stageNo = first.GetProperty("stageNo").GetInt32(), roundNo = first.GetProperty("roundNo").GetInt32(),
            firstAt = NextScheduleSlot(), gapMinutes = 30
        })).OkJsonAsync();
        await TestDb.ExecAsync(@"UPDATE Tournament SET RegCloseAt = UTC_TIMESTAMP() - INTERVAL 10 MINUTE, StartAt = UTC_TIMESTAMP() - INTERVAL 5 MINUTE
            WHERE TournamentID=@t", ("@t", tid));
        await TestDb.ExecAsync(@"UPDATE `Match` SET ScheduledAt = UTC_TIMESTAMP() - INTERVAL 3 MINUTE, CheckInOpenAt = UTC_TIMESTAMP() - INTERVAL 20 MINUTE
            WHERE TournamentID=@t AND TeamAID IS NOT NULL AND TeamBID IS NOT NULL", ("@t", tid));   // cả trận bị luật "không chồng giờ" bỏ qua khi xếp lịch (đội trưởng dùng chung giữa các test) — tránh FirstPlayableMatch trả null
        if (await TestDb.ScalarAsync<string>("SELECT Status FROM Tournament WHERE TournamentID=@t", ("@t", tid)) != "ONGOING")
            await (await org.PostAsync($"/api/tournaments/{tid}/lifecycle/start", null)).OkJsonAsync();
        return tid;
    }

    public static async Task<(int MatchId, int TeamA, int TeamB)> FirstPlayableMatchAsync(int tid)
    {
        var row = await TestDb.ScalarAsync<string>(@"SELECT CONCAT(MatchID, ',', TeamAID, ',', TeamBID) FROM `Match`
            WHERE TournamentID=@t AND TeamAID IS NOT NULL AND TeamBID IS NOT NULL AND ScheduledAt IS NOT NULL ORDER BY MatchID LIMIT 1", ("@t", tid));
        var p = row!.Split(',').Select(int.Parse).ToArray();
        return (p[0], p[1], p[2]);
    }

    // A new organizer account through the real flow: a player asks, the admin approves and hands over a temporary password.
    public static async Task<(HttpClient Client, int AccountId, string Email)> NewOrganizerAsync(ApiFixture api)
    {
        var (player, playerId, _) = await ETOMS_API.Tests.Integration.TeamApiTests.NewPlayerAsync(api, "toorg");
        var email = $"btc.{Guid.NewGuid():N}"[..20] + "@test.etoms.vn";
        await (await player.PostAsJsonAsync("/api/me/organizer-request", new { note = "Em muốn làm Ban tổ chức giải cho CLB của trường.", proposedEmail = email })).OkJsonAsync();
        var admin = await api.As("admin@etoms.local");
        var res = await (await admin.PostAsJsonAsync($"/api/admin/organizer-requests/{playerId}/approve", new { organizerEmail = email, organizerFullName = "Ban Tổ Chức Kiểm Thử" })).OkJsonAsync();
        var id = res.Data().GetProperty("organizerAccountId").GetInt32();
        // Góp ý 28/11: Admin không nhận mật khẩu — người xin xem mật khẩu đúng một lần ở hồ sơ của họ.
        var temp = (await (await player.PostAsync("/api/me/organizer-request/organizer-password/reveal", null)).OkJsonAsync()).Data().Str("password")!;
        return (await api.SignInAsync(email, temp), id, email);
    }

    // Self check-in is only open between CheckInOpenAt and the scheduled time, so the match is moved to start in 5 minutes.
    public static async Task CheckInBothAsync(ApiFixture api, int matchId, int teamA, int teamB)
    {
        await TestDb.ExecAsync(@"UPDATE `Match` SET ScheduledAt = UTC_TIMESTAMP() + INTERVAL 5 MINUTE, CheckInOpenAt = UTC_TIMESTAMP() - INTERVAL 10 MINUTE
            WHERE MatchID=@m", ("@m", matchId));
        await (await (await api.As(await CaptainEmailAsync(teamA))).PostAsync($"/api/matches/{matchId}/ops/self-checkin", null)).OkJsonAsync();
        await (await (await api.As(await CaptainEmailAsync(teamB))).PostAsync($"/api/matches/{matchId}/ops/self-checkin", null)).OkJsonAsync();
        // Góp ý 29/11: chỉ báo cáo tỉ số được khi trận đã tới giờ — điểm danh xong thì coi như trận đã bắt đầu.
        await TestDb.ExecAsync("UPDATE `Match` SET ScheduledAt = UTC_TIMESTAMP() - INTERVAL 1 MINUTE WHERE MatchID=@m", ("@m", matchId));
    }

    public static async Task<string> CaptainEmailAsync(int teamId) =>
        (await TestDb.ScalarAsync<string>("SELECT a.Email FROM Team t JOIN Account a ON a.AccountID=t.CaptainAccountID WHERE t.TeamID=@t", ("@t", teamId)))!;

    public static readonly byte[] EvidencePng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");

    // Valid PNG of any size (solid colour), built by hand: signature, IHDR, zlib IDAT, IEND with CRC-32.
    public static byte[] Png(int width, int height)
    {
        static uint Crc(byte[] data)
        {
            var crc = 0xFFFFFFFFu;
            foreach (var b in data)
            {
                crc ^= b;
                for (var k = 0; k < 8; k++) crc = (crc & 1) != 0 ? 0xEDB88320u ^ (crc >> 1) : crc >> 1;
            }
            return ~crc;
        }
        static void Chunk(Stream s, string type, byte[] data)
        {
            var len = BitConverter.GetBytes(data.Length); Array.Reverse(len); s.Write(len);
            var td = System.Text.Encoding.ASCII.GetBytes(type).Concat(data).ToArray();
            s.Write(td);
            var crc = BitConverter.GetBytes(Crc(td)); Array.Reverse(crc); s.Write(crc);
        }
        var raw = new MemoryStream();
        for (var y = 0; y < height; y++) { raw.WriteByte(0); for (var x = 0; x < width; x++) raw.Write([30, 90, 200]); }
        var z = new MemoryStream();
        using (var zs = new System.IO.Compression.ZLibStream(z, System.IO.Compression.CompressionLevel.Fastest, true)) raw.WriteTo(zs);
        var ms = new MemoryStream();
        ms.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var ihdr = new byte[13];
        BitConverter.GetBytes(width).Reverse().ToArray().CopyTo(ihdr, 0);
        BitConverter.GetBytes(height).Reverse().ToArray().CopyTo(ihdr, 4);
        ihdr[8] = 8; ihdr[9] = 2;
        Chunk(ms, "IHDR", ihdr);
        Chunk(ms, "IDAT", z.ToArray());
        Chunk(ms, "IEND", []);
        return ms.ToArray();
    }

    public static MultipartFormDataContent Report(int myScore, int opponentScore)
    {
        var form = Json.Form(("MyScore", myScore.ToString()), ("OpponentScore", opponentScore.ToString()));
        var file = new ByteArrayContent(EvidencePng);
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png");
        form.Add(file, "evidenceFiles", "ket-qua.png");
        return form;
    }
}
