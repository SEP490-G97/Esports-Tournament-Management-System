using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ETOMS_API.Tests.Integration.Infrastructure;
using Xunit.Abstractions;

namespace ETOMS_API.Tests.Integration;

// End-to-end scenario through the real HTTP API and a real MySQL database (local copy):
// organizer creates and publishes a tournament, four captains register, the organizer approves,
// generates and locks the bracket, schedules matches, both captains report every match (blind double
// report), and the tournament finishes with a champion recorded.
[Collection(ApiCollection.Name)]
public class TournamentLifecycleE2ETests(ApiFixture api, ITestOutputHelper output)
{
    private const string Organizer = "btc.tuan@demo.etoms";
    private const int FcOnline = 7;
    private const int OrganizationId = 2;
    private static readonly string[] Captains =
        ["leehariii@demo.etoms", "sangjunior@demo.etoms", "lucero@demo.etoms", "hakumen@demo.etoms"];

    private int _step;

    private async Task<T> Step<T>(string name, Func<Task<T>> body)
    {
        _step++;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var r = await body();
            output.WriteLine($"STEP {_step:00} PASS  {name}  ({sw.ElapsedMilliseconds} ms)");
            return r;
        }
        catch (Exception ex)
        {
            output.WriteLine($"STEP {_step:00} FAIL  {name}: {ex.Message}");
            throw new Xunit.Sdk.XunitException($"Step {_step} '{name}' failed: {ex.Message}");
        }
    }

    private Task Step(string name, Func<Task> body) => Step(name, async () => { await body(); return true; });

    [LocalDbFact]
    public async Task SingleElimination_FourTeams_FromCreationToChampion()
    {
        var org = await api.As(Organizer);
        var now = DateTime.UtcNow;
        var name = "Giải Kiểm Thử E2E " + now.ToString("yyyyMMddHHmmss");
        int tid = 0;

        tid = await Step("Tạo giải bước 1 (thông tin chung, thể thức loại trực tiếp)", async () =>
        {
            var res = await org.PostAsJsonAsync("/api/TournamentSetup/step1", new
            {
                name, description = "Giải tạo tự động bởi kiểm thử tích hợp.", organizerName = "CLB Esports Sinh viên Hòa Lạc",
                organizationId = OrganizationId, location = "Trực tuyến", contactInfo = "btc.tuan@demo.etoms",
                gameId = FcOnline, format = "SINGLE_ELIMINATION", hasThirdPlaceMatch = false
            });
            return (await res.OkJsonAsync()).GetProperty("tournamentId").GetInt32();
        });

        await Step("Bước 2 sai: đóng đăng ký trước khi mở bị từ chối", async () =>
        {
            var bad = await org.PutAsJsonAsync($"/api/TournamentSetup/{tid}/step2-timeline", new
            {
                registrationOpenDate = now.AddDays(3), registrationCloseDate = now.AddDays(2),
                tournamentStartDate = now.AddDays(4), tournamentEndDate = now.AddDays(5), maxTeams = 4
            });
            Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        });

        await Step("Tạo giải bước 2 (mốc thời gian, 4 đội)", async () =>
            await (await org.PutAsJsonAsync($"/api/TournamentSetup/{tid}/step2-timeline", new
            {
                registrationOpenDate = now.AddHours(1), registrationCloseDate = now.AddDays(2),
                tournamentStartDate = now.AddDays(3), tournamentEndDate = now.AddDays(4), maxTeams = 4
            })).OkJsonAsync());

        await Step("Tạo giải bước 3 (BO theo vòng)", async () =>
        {
            var board = await (await org.GetAsync($"/api/TournamentSetup/{tid}/step3-bo-config")).OkJsonAsync();
            var rounds = board.GetProperty("rounds").EnumerateArray()
                .Select(r => new { stageOrder = 1, roundName = r.Str("label") ?? "", roundNo = r.GetProperty("roundNo").GetInt32(), bestOf = 1 })
                .ToList();
            Assert.NotEmpty(rounds);
            await (await org.PutAsJsonAsync($"/api/TournamentSetup/{tid}/step3-bo-config", new { roundConfigs = rounds })).OkJsonAsync();
        });

        await Step("Tạo giải bước 4 (miễn phí, cơ cấu giải thưởng)", async () =>
            await (await org.PutAsJsonAsync($"/api/TournamentSetup/{tid}/step4-finance", new
            {
                entryFee = 0, bankName = "", accountNumber = "", accountName = "", prizePoolDescription = "Cúp và giấy chứng nhận"
            })).OkJsonAsync());

        await Step("Giải nháp không hiện ở danh sách công khai", async () =>
        {
            Assert.Equal("DRAFT", await TestDb.ScalarAsync<string>("SELECT Status FROM Tournament WHERE TournamentID=@t", ("@t", tid)));
            var res = await api.Anonymous().GetAsync($"/api/tournaments/{tid}/overview");
            Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        });

        await Step("Công bố giải", async () =>
        {
            await (await org.PostAsJsonAsync($"/api/TournamentSetup/{tid}/publish", new
            {
                requireStudentCard = false, requirePaymentBill = false, requireIgnVerify = false, additionalChecklistItems = Array.Empty<string>()
            })).OkJsonAsync();
            Assert.Equal("PUBLISHED", await TestDb.ScalarAsync<string>("SELECT Status FROM Tournament WHERE TournamentID=@t", ("@t", tid)));
            await (await api.Anonymous().GetAsync($"/api/tournaments/{tid}/overview")).OkJsonAsync();
        });

        await Step("Đăng ký trước giờ mở bị từ chối", async () =>
        {
            var cap = await api.As(Captains[0]);
            var options = await cap.GetAsync($"/api/tournaments/{tid}/registration-options");
            Assert.Equal(HttpStatusCode.Conflict, options.StatusCode);
            Assert.Equal("Giải hiện không nhận đăng ký.", (await options.ReadJsonAsync()).Str("message"));
            var teamId = await TestDb.ScalarAsync<int>("SELECT TeamID FROM Team WHERE Tag='LHR' AND GameID=7");
            var res = await cap.PostAsync($"/api/tournaments/{tid}/registrations",
                Json.Form(("teamId", teamId.ToString()), ("lineupJson", "[]"), ("saveAsDraft", "false"), ("acceptRulebook", "true")));
            Assert.False(res.IsSuccessStatusCode);
            Assert.NotEqual(HttpStatusCode.UnsupportedMediaType, res.StatusCode);
            Assert.Equal(0L, await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM Registration WHERE TournamentID=@t", ("@t", tid)));
        });

        // Time travel: registration opens now (only the open time moves; the rest of the timeline is unchanged).
        await TestDb.ExecAsync("UPDATE Tournament SET RegOpenAt = UTC_TIMESTAMP() - INTERVAL 1 MINUTE WHERE TournamentID=@t", ("@t", tid));

        var registrationIds = new List<int>();
        foreach (var email in Captains)
        {
            var regId = await Step($"Đội trưởng {email} đăng ký đội (đội hình theo luật game)", async () =>
            {
                var cap = await api.As(email);
                var body = (await (await Scenario.RegisterAsync(cap, tid)).OkJsonAsync()).Data();
                Assert.Equal("PENDING", body.Str("status"));
                return body.GetProperty("registrationId").GetInt32();
            });
            registrationIds.Add(regId);
        }

        await Step("Một đội không được đăng ký hai lần", async () =>
        {
            var cap = await api.As(Captains[0]);
            var teamId = await TestDb.ScalarAsync<int>("SELECT TeamID FROM Registration WHERE RegistrationID=@r", ("@r", registrationIds[0]));
            var res = await cap.PostAsync($"/api/tournaments/{tid}/registrations",
                Json.Form(("teamId", teamId.ToString()), ("lineupJson", "[]"), ("saveAsDraft", "false"), ("acceptRulebook", "true")));
            Assert.True(res.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Conflict, $"{(int)res.StatusCode}");
            output.WriteLine("        → " + (await res.ReadJsonAsync()).Str("message"));
            Assert.Equal(1L, await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM Registration WHERE TournamentID=@t AND TeamID=@x", ("@t", tid), ("@x", teamId)));
        });

        await Step("Tuyển thủ không duyệt được đơn (chỉ BTC)", async () =>
        {
            var cap = await api.As(Captains[1]);
            var res = await cap.PostAsJsonAsync($"/api/tournaments/{tid}/registrations/{registrationIds[0]}/review", new { decision = "APPROVE" });
            Assert.True(res.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound, $"{(int)res.StatusCode}");
        });

        foreach (var regId in registrationIds)
            await Step($"BTC duyệt đơn #{regId}", async () =>
            {
                await (await org.PostAsJsonAsync($"/api/tournaments/{tid}/registrations/{regId}/review", new { decision = "APPROVE" })).OkJsonAsync();
                Assert.Equal("APPROVED", await TestDb.ScalarAsync<string>("SELECT Status FROM Registration WHERE RegistrationID=@r", ("@r", regId)));
            });

        await Step("Chưa đóng đăng ký thì chưa được sinh nhánh", async () =>
        {
            var res = await org.PostAsJsonAsync($"/api/tournaments/{tid}/bracket/generate", new { seedingMethod = "RANDOM_DRAW" });
            Assert.False(res.IsSuccessStatusCode);
        });

        // Time travel: registration closed a minute ago, kick-off in one hour.
        await TestDb.ExecAsync(@"UPDATE Tournament SET RegOpenAt = UTC_TIMESTAMP() - INTERVAL 2 DAY, RegCloseAt = UTC_TIMESTAMP() - INTERVAL 1 MINUTE,
            StartAt = UTC_TIMESTAMP() + INTERVAL 1 HOUR, EndAt = UTC_TIMESTAMP() + INTERVAL 2 DAY WHERE TournamentID=@t", ("@t", tid));

        await Step("Sinh nhánh đấu (bốc thăm ngẫu nhiên): 3 trận cho 4 đội", async () =>
        {
            await (await org.PostAsJsonAsync($"/api/tournaments/{tid}/bracket/generate", new { seedingMethod = "RANDOM_DRAW" })).OkJsonAsync();
            Assert.Equal(3L, await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM `Match` WHERE TournamentID=@t", ("@t", tid)));
        });

        await Step("Khóa nhánh đấu", async () =>
        {
            await (await org.PostAsync($"/api/tournaments/{tid}/bracket/lock", null)).OkJsonAsync();
            Assert.NotNull(await TestDb.ScalarAsync<DateTime?>("SELECT BracketLockedAt FROM Tournament WHERE TournamentID=@t", ("@t", tid)));
        });

        await Step("Xếp lịch vòng 1", async () =>
        {
            var board = (await (await org.GetAsync($"/api/tournaments/{tid}/schedule")).OkJsonAsync()).Data();
            var first = board.GetProperty("rounds").EnumerateArray().First();
            await (await org.PostAsJsonAsync($"/api/tournaments/{tid}/schedule/round", new
            {
                stageNo = first.GetProperty("stageNo").GetInt32(), roundNo = first.GetProperty("roundNo").GetInt32(),
                firstAt = Scenario.NextScheduleSlot(), gapMinutes = 30
            })).OkJsonAsync();
        });

        // Time travel: kick-off and match times are now in the past so matches can be played and reported.
        await TestDb.ExecAsync(@"UPDATE Tournament SET RegCloseAt = UTC_TIMESTAMP() - INTERVAL 10 MINUTE, StartAt = UTC_TIMESTAMP() - INTERVAL 5 MINUTE
            WHERE TournamentID=@t", ("@t", tid));
        await TestDb.ExecAsync(@"UPDATE `Match` SET ScheduledAt = UTC_TIMESTAMP() - INTERVAL 3 MINUTE, CheckInOpenAt = UTC_TIMESTAMP() - INTERVAL 20 MINUTE
            WHERE TournamentID=@t AND ScheduledAt IS NOT NULL", ("@t", tid));

        await Step("Bắt đầu giải (vòng đời PUBLISHED → ONGOING)", async () =>
        {
            var status = await TestDb.ScalarAsync<string>("SELECT Status FROM Tournament WHERE TournamentID=@t", ("@t", tid));
            if (status != "ONGOING")
                await (await org.PostAsync($"/api/tournaments/{tid}/lifecycle/start", null)).OkJsonAsync();
            Assert.Equal("ONGOING", await TestDb.ScalarAsync<string>("SELECT Status FROM Tournament WHERE TournamentID=@t", ("@t", tid)));
        });

        for (var round = 1; round <= 2; round++)
        {
            var matches = await MatchesOfRoundAsync(tid, round);
            if (round == 2)
            {
                await TestDb.ExecAsync(@"UPDATE `Match` SET ScheduledAt = UTC_TIMESTAMP() - INTERVAL 3 MINUTE, CheckInOpenAt = UTC_TIMESTAMP() - INTERVAL 20 MINUTE,
                    ReportDeadlineAt = UTC_TIMESTAMP() + INTERVAL 2 HOUR WHERE MatchID=@m", ("@m", matches[0].MatchId));
            }
            foreach (var m in matches)
            {
                await Step($"Vòng {round}: hai đội trưởng nộp báo cáo khớp nhau → trận #{m.MatchId} tự xác nhận", async () =>
                {
                    var capA = await api.As(await CaptainEmailAsync(m.TeamA));
                    var capB = await api.As(await CaptainEmailAsync(m.TeamB));
                    var page = (await (await capA.GetAsync($"/api/matches/{m.MatchId}/result/submission")).OkJsonAsync()).Data();
                    Assert.True(page.GetProperty("canSubmit").GetBoolean(), page.Str("cannotSubmitReason"));

                    await (await capA.PostAsync($"/api/matches/{m.MatchId}/result/submission", Scenario.Report(1, 0))).OkJsonAsync();
                    Assert.NotEqual("VERIFIED", await MatchStatusAsync(m.MatchId));
                    await (await capB.PostAsync($"/api/matches/{m.MatchId}/result/submission", Scenario.Report(0, 1))).OkJsonAsync();

                    Assert.Equal("VERIFIED", await MatchStatusAsync(m.MatchId));
                    Assert.Equal(m.TeamA, await TestDb.ScalarAsync<int>("SELECT WinnerTeamID FROM `Match` WHERE MatchID=@m", ("@m", m.MatchId)));
                });
            }
        }

        await Step("Kết thúc giải: COMPLETED, ghi nhận vô địch", async () =>
        {
            var status = await TestDb.ScalarAsync<string>("SELECT Status FROM Tournament WHERE TournamentID=@t", ("@t", tid));
            if (status != "COMPLETED")
                await (await org.PostAsJsonAsync($"/api/tournaments/{tid}/lifecycle/finish", new { })).OkJsonAsync();
            Assert.Equal("COMPLETED", await TestDb.ScalarAsync<string>("SELECT Status FROM Tournament WHERE TournamentID=@t", ("@t", tid)));
            var final = (await MatchesOfRoundAsync(tid, 2)).Single();
            var lifecycle = (await (await org.GetAsync($"/api/tournaments/{tid}/lifecycle")).OkJsonAsync()).Data();
            var podium = lifecycle.GetProperty("podium").EnumerateArray().ToList();
            Assert.Equal(final.TeamA, podium.First(p => p.GetProperty("rank").GetInt32() == 1).GetProperty("teamId").GetInt32());
        });

        await Step("Bảng nhánh công khai hiển thị kết quả", async () =>
            await (await api.Anonymous().GetAsync($"/api/tournaments/{tid}/bracket-view")).OkJsonAsync());

        await Step("Giải đã kết thúc không mở khóa nhánh được", async () =>
        {
            var res = await org.PostAsync($"/api/tournaments/{tid}/bracket/unlock", null);
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
            Assert.Equal("Giải đã kết thúc hoặc đã hủy, không thể mở khóa nhánh.", (await res.ReadJsonAsync()).Str("message"));
        });
    }

    private sealed record MatchRef(int MatchId, int TeamA, int TeamB);

    private static async Task<List<MatchRef>> MatchesOfRoundAsync(int tid, int round)
    {
        var ids = new List<MatchRef>();
        var count = await TestDb.ScalarAsync<long>(@"SELECT COUNT(*) FROM `Match` m JOIN BracketNode n ON n.BracketNodeID=m.BracketNodeID
            WHERE m.TournamentID=@t AND n.RoundNo=@r AND m.TeamAID IS NOT NULL AND m.TeamBID IS NOT NULL", ("@t", tid), ("@r", round));
        for (var i = 0; i < count; i++)
        {
            var row = await TestDb.ScalarAsync<string>(@"SELECT CONCAT(m.MatchID, ',', m.TeamAID, ',', m.TeamBID) FROM `Match` m
                JOIN BracketNode n ON n.BracketNodeID=m.BracketNodeID WHERE m.TournamentID=@t AND n.RoundNo=@r
                AND m.TeamAID IS NOT NULL AND m.TeamBID IS NOT NULL ORDER BY m.MatchID LIMIT 1 OFFSET " + i, ("@t", tid), ("@r", round));
            var p = row!.Split(',').Select(int.Parse).ToArray();
            ids.Add(new MatchRef(p[0], p[1], p[2]));
        }
        return ids;
    }

    private static Task<string?> MatchStatusAsync(int matchId) =>
        TestDb.ScalarAsync<string>("SELECT Status FROM `Match` WHERE MatchID=@m", ("@m", matchId));

    private static async Task<string> CaptainEmailAsync(int teamId) =>
        (await TestDb.ScalarAsync<string>("SELECT a.Email FROM Team t JOIN Account a ON a.AccountID=t.CaptainAccountID WHERE t.TeamID=@t", ("@t", teamId)))!;
}
