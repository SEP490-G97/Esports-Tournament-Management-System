using System.Net;
using System.Net.Http.Json;
using ETOMS_API.Tests.Integration.Infrastructure;

namespace ETOMS_API.Tests.Integration;

// 22/12 (lỗi khi bảo vệ): trình tạo giải, thể thức vòng bảng rồi loại trực tiếp. Cấu hình sai phải trả 400 kèm câu báo
// tiếng Việt chỉ cách sửa (trước đây ném BadRequestException ra khỏi controller → Visual Studio dừng ở dòng throw).
[Collection(ApiCollection.Name)]
public class TournamentSetupHybridRulesTests(ApiFixture api)
{
    private static Task<int> MaxTeams(int tid) => TestDb.ScalarAsync<int>("SELECT MaxTeams FROM Tournament WHERE TournamentID=@t", ("@t", tid));

    private static async Task<int> Step1Async(HttpClient org, int groups, int advance) =>
        (await (await org.PostAsJsonAsync("/api/TournamentSetup/step1", Step1Body(groups, advance))).OkJsonAsync())
            .GetProperty("tournamentId").GetInt32();

    private static object Step1Body(int groups, int advance) => new
    {
        name = $"Giải Kiểm Thử Vòng Bảng {DateTime.UtcNow:HHmmssfff}", description = "Kiểm thử luật vòng bảng.",
        organizationId = Scenario.OrganizationId, location = "Trực tuyến", contactInfo = Scenario.Organizer,
        gameId = Scenario.FcOnline, format = "HYBRID", hasThirdPlaceMatch = false, groupCount = groups, advancingPerGroup = advance
    };

    private static object Step2Body(int maxTeams)
    {
        var now = DateTime.UtcNow;
        return new
        {
            registrationOpenDate = now.AddHours(1), registrationCloseDate = now.AddDays(2),
            tournamentStartDate = now.AddDays(3), tournamentEndDate = now.AddDays(4), maxTeams
        };
    }

    [LocalDbFact]
    public async Task Step2_TwoGroupsTwoAdvancing_FourTeams_Rejected400WithHowToFix()
    {
        var org = await api.As(Scenario.Organizer);
        var tid = await Step1Async(org, groups: 2, advance: 2);

        var res = await org.PutAsJsonAsync($"/api/TournamentSetup/{tid}/step2-timeline", Step2Body(4));
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        var message = (await res.ReadJsonAsync()).Str("message") ?? "";
        Assert.Contains("4 đội vào knockout", message);
        Assert.Contains("Tăng số đội tối đa", message);

        // Hợp lệ: 8 đội (vào knockout 4 = một nửa).
        await (await org.PutAsJsonAsync($"/api/TournamentSetup/{tid}/step2-timeline", Step2Body(8))).OkJsonAsync();
        Assert.Equal(8, await MaxTeams(tid));
    }

    // 22/12: F5 sau khi lưu bước 1 rồi lưu lại → trước đây ra hai giải trùng tên.
    // 23/12: tên giải là duy nhất trong một tựa game — gửi lại bị chặn 409 (không ghi đè bản nháp cũ),
    // trang tạo giải làm tiếp bản nháp qua ?id= (GET /api/TournamentSetup/{id}).
    [LocalDbFact]
    public async Task Step1_SubmittedAgainAfterReload_ReusesDraft_NoDuplicate()
    {
        var org = await api.As(Scenario.Organizer);
        var body = Step1Body(groups: 2, advance: 1);
        var first = (await (await org.PostAsJsonAsync("/api/TournamentSetup/step1", body)).OkJsonAsync()).GetProperty("tournamentId").GetInt32();
        var again = await org.PostAsJsonAsync("/api/TournamentSetup/step1", body);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Contains("đã có giải mang tên này", (await again.ReadJsonAsync()).Str("message") ?? "");

        var name = await TestDb.ScalarAsync<string>("SELECT Name FROM Tournament WHERE TournamentID=@t", ("@t", first));
        Assert.Equal(1, await TestDb.ScalarAsync<long>(
            "SELECT COUNT(*) FROM Tournament WHERE GameID=(SELECT GameID FROM Tournament WHERE TournamentID=@t) AND LOWER(Name)=LOWER(@n)",
            ("@t", first), ("@n", name!)));

        // Làm tiếp bản nháp: đọc lại đúng những gì đã lưu.
        var draft = await (await org.GetAsync($"/api/TournamentSetup/{first}")).OkJsonAsync();
        Assert.Equal(first, draft.GetProperty("tournamentId").GetInt32());
        Assert.Equal(name, draft.Str("name"));
        Assert.Equal("HYBRID", draft.Str("format"));
    }

    [LocalDbFact]
    public async Task Step1_ConfigNeedingOver128Teams_Rejected400()
    {
        var org = await api.As(Scenario.Organizer);
        var res = await org.PostAsJsonAsync("/api/TournamentSetup/step1", Step1Body(groups: 16, advance: 8));
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Contains("vượt mức tối đa 128 đội", (await res.ReadJsonAsync()).Str("message") ?? "");
    }

    [LocalDbFact]
    public async Task Step1_BackAndRaiseGroups_MaxTeamsRaisedToSmallestValidValue()
    {
        var org = await api.As(Scenario.Organizer);
        var tid = await Step1Async(org, groups: 2, advance: 1);
        await (await org.PutAsJsonAsync($"/api/TournamentSetup/{tid}/step2-timeline", Step2Body(4))).OkJsonAsync();
        Assert.Equal(4, await MaxTeams(tid));

        // Quay lại bước 1 đổi thành 4 bảng × 2 đội đi tiếp: cần ít nhất 16 đội — máy chủ tự nâng, không để cấu hình sai.
        await (await org.PutAsJsonAsync($"/api/TournamentSetup/{tid}/step1", Step1Body(groups: 4, advance: 2))).OkJsonAsync();
        Assert.Equal(16, await MaxTeams(tid));
    }
}
