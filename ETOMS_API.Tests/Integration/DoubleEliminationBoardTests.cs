using System.Net.Http.Json;
using System.Text.Json;
using ETOMS_API.Tests.Integration.Infrastructure;

namespace ETOMS_API.Tests.Integration;

// Góp ý 08/12: sơ đồ Loại kép 7 đội (8 suất, 1 trận miễn vòng) — kiểm dữ liệu sơ đồ trả cho trang Nhánh đấu.
[Collection(ApiCollection.Name)]
public class DoubleEliminationBoardTests(ApiFixture api)
{
    [LocalDbFact]
    public async Task SevenTeams_Board_HasThreeBlocks_AndShortPlaceholders()
    {
        await Scenario.CleanupPreviousRunsAsync();
        var org = await api.As(Scenario.Organizer);
        var tid = await Scenario.CreatePublishedAsync(org, $"Giải Kiểm Thử Loại kép 7 đội {DateTime.UtcNow:HHmmssfff}", maxTeams: 8, format: "DOUBLE_ELIMINATION");
        await Scenario.OpenRegistrationAsync(tid);
        foreach (var c in Scenario.FcCaptains.Take(7)) await Scenario.RegisterAndApproveAsync(api, org, tid, c);
        await Scenario.CloseRegistrationAsync(tid);
        await (await org.PostAsJsonAsync($"/api/tournaments/{tid}/bracket/generate", new { seedingMethod = "BY_RANKING" })).OkJsonAsync();

        var board = await (await org.GetAsync($"/api/tournaments/{tid}/bracket-view")).OkJsonAsync();
        var b = board.TryGetProperty("data", out var d) ? d : board;
        Assert.True(b.GetProperty("isDoubleElimination").GetBoolean());
        var stages = b.GetProperty("stages").EnumerateArray().ToList();
        Assert.Equal(new[] { 1, 2, 3 }, stages.Select(s => s.GetProperty("stageNo").GetInt32()));
        Assert.Equal(7, stages[0].GetProperty("nodes").GetArrayLength());   // 4 + 2 + 1 (có 1 ô miễn vòng)
        Assert.Equal(5, stages[1].GetProperty("nodes").GetArrayLength());   // 1 + 2 + 1 + 1
        Assert.Equal(1, stages[2].GetProperty("nodes").GetArrayLength());

        var names = stages.SelectMany(s => s.GetProperty("nodes").EnumerateArray())
            .SelectMany(n => new[] { n.GetProperty("teamA").Str("name"), n.GetProperty("teamB").Str("name") }).ToList();
        Assert.Contains("Vô địch nhánh thắng", names);
        Assert.Contains("Vô địch nhánh thua", names);
        Assert.Contains("Thua Chung kết nhánh thắng", names);
        Assert.DoesNotContain(names, n => n != null && n.Contains("Nhánh thắng ·"));
        // Không ô nào nhận "đội thua" của trận miễn vòng.
        var byeLabel = stages[0].GetProperty("nodes").EnumerateArray().First(n => n.GetProperty("isBye").GetBoolean()).Str("label");
        Assert.DoesNotContain("Thua " + byeLabel, names);
    }
}
