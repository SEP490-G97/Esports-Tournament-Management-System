using System.Net;
using System.Net.Http.Json;
using ETOMS_API.Tests.Integration.Infrastructure;

namespace ETOMS_API.Tests.Integration;

// Góp ý giao diện 23/11/2026 (mục 6, 8, 14): các thay đổi phía máy chủ đi kèm.
[Collection(ApiCollection.Name)]
public class FeedbackRound23Tests(ApiFixture api)
{
    // Mục 6: đơn vị chưa duyệt không công khai, nhưng thành viên của đơn vị và Admin mở được hồ sơ (có trạng thái).
    [LocalDbFact]
    public async Task PendingOrganization_VisibleToMemberAndAdmin_HiddenFromOthers()
    {
        var (chair, _, _) = await Scenario.NewOrganizerAsync(api);
        var (_, _, cofounder1) = await Scenario.NewOrganizerAsync(api);
        var (_, _, cofounder2) = await Scenario.NewOrganizerAsync(api);
        var (outsider, _, _) = await Scenario.NewOrganizerAsync(api);
        var name = "Đơn vị Chờ Duyệt " + Guid.NewGuid().ToString("N")[..6];
        await (await chair.PostAsJsonAsync("/api/organizations", new
        {
            name, organizationType = "INDIVIDUAL", memberEmails = new[] { cofounder1, cofounder2 }, contactEmail = "lienhe@test.etoms.vn", contactPhone = "0912345678", description = "Kiểm thử góp ý 23/11."
        })).OkJsonAsync();
        var orgId = await TestDb.ScalarAsync<int>("SELECT OrganizationID FROM Organization WHERE Name=@n", ("@n", name));

        var mine = (await (await chair.GetAsync($"/api/organizations/{orgId}")).OkJsonAsync()).Data();
        Assert.Equal("PENDING", mine.Str("status"));
        Assert.Equal("Chờ xét duyệt", mine.Str("statusLabel"));
        Assert.Equal("PENDING", (await (await (await api.As("admin@etoms.local")).GetAsync($"/api/organizations/{orgId}")).OkJsonAsync()).Data().Str("status"));
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.GetAsync($"/api/organizations/{orgId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await api.Anonymous().GetAsync($"/api/organizations/{orgId}")).StatusCode);
    }

    // Mục 8: thể lệ mẫu đầy đủ theo tựa game, chỉ Ban tổ chức của giải lấy được.
    [LocalDbFact]
    public async Task RulebookTemplate_BuiltFromGameRules_OnlyForTheOrganizer()
    {
        var org = await api.As(Scenario.Organizer);
        var tid = await Scenario.CreatePublishedAsync(org, "Giải Kiểm Thử Thể lệ mẫu " + Guid.NewGuid().ToString("N")[..6]);

        var html = (await (await org.GetAsync($"/api/tournaments/{tid}/rulebook/template")).OkJsonAsync()).GetProperty("data").GetString()!;
        Assert.Contains("1. Thông tin chung", html);
        Assert.Contains("Luật riêng của FC Online", html);
        Assert.Contains("1 đấu 1", html);
        Assert.Contains("Điểm danh mở trước giờ thi đấu 30 phút", html);
        Assert.DoesNotContain("&#", html);   // chữ tiếng Việt không bị mã hóa thành thực thể HTML

        var (other, _, _) = await Scenario.NewOrganizerAsync(api);
        Assert.Equal(HttpStatusCode.Forbidden, (await other.GetAsync($"/api/tournaments/{tid}/rulebook/template")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.Anonymous().GetAsync($"/api/tournaments/{tid}/rulebook/template")).StatusCode);
    }

    // Mục 14: tin nhắn phòng chờ báo cho đội kia một thông báo (gộp, không mỗi tin một thông báo), bấm vào mở khung chat.
    [LocalDbFact]
    public async Task ChatMessage_NotifiesOtherCaptainOnce_WithLobbyLink()
    {
        var tid = await Scenario.CreateOngoingAsync(api, "Giải Kiểm Thử Thông báo chat " + Guid.NewGuid().ToString("N")[..6],
            Scenario.FcCaptains[0], Scenario.FcCaptains[1]);
        // Không đòi trận đã có giờ: khi chạy cả bộ, lịch có thể bị lùi vì trùng giờ với giải kiểm thử khác cùng đội trưởng;
        // CheckInBothAsync tự đặt lại giờ thi đấu.
        var row = (await TestDb.ScalarAsync<string>(@"SELECT CONCAT(MatchID, ',', TeamAID, ',', TeamBID) FROM `Match`
            WHERE TournamentID=@t AND TeamAID IS NOT NULL AND TeamBID IS NOT NULL ORDER BY MatchID LIMIT 1", ("@t", tid)))!.Split(',').Select(int.Parse).ToArray();
        var (matchId, teamA, teamB) = (row[0], row[1], row[2]);
        await Scenario.CheckInBothAsync(api, matchId, teamA, teamB);

        var sender = await api.As(await Scenario.CaptainEmailAsync(teamA));
        var receiverId = await TestDb.ScalarAsync<int>("SELECT CaptainAccountID FROM Team WHERE TeamID=@t", ("@t", teamB));
        var link = $"/match/detail.html?id={matchId}#lobby-box";
        for (var i = 1; i <= 2; i++)
            await (await sender.PostAsJsonAsync($"/api/matches/{matchId}/ops/chat", new { content = "Tin kiểm thử " + i })).OkJsonAsync();

        Assert.Equal(1L, await TestDb.ScalarAsync<long>(
            "SELECT COUNT(*) FROM Notification WHERE AccountID=@a AND LinkUrl=@l AND IsRead=0", ("@a", receiverId), ("@l", link)));
    }
}
