using System.Net;
using System.Net.Http.Json;
using ETOMS_API.Tests.Integration.Infrastructure;

namespace ETOMS_API.Tests.Integration;

[Collection(ApiCollection.Name)]
public class GameRulesLineupPickBanTests(ApiFixture api)
{
    [LocalDbFact]
    public async Task Ruleset_Maps_Positions_ThenLineupPositions_AndPickBan()
    {
        var admin = await api.As("admin@etoms.local");
        var org = await api.As(Scenario.Organizer);
        var suffix = Guid.NewGuid().ToString("N")[..5];

        Assert.False((await org.PostAsJsonAsync("/api/game-rules/7/rulesets", new
        {
            name = "Bộ luật BTC " + suffix, minStarters = 3, maxStarters = 3, maxSubstitutes = 1, defaultFormat = "SINGLE_ELIMINATION",
            allowedEvidenceTypes = "png,jpg", maxEvidenceFileSizeMb = 10
        })).IsSuccessStatusCode, "only admins manage rulesets");

        var rs = (await (await admin.PostAsJsonAsync("/api/game-rules/7/rulesets", new
        {
            name = "FCO 3+1 kiểm thử " + suffix, minStarters = 3, maxStarters = 3, maxSubstitutes = 1, defaultFormat = "SINGLE_ELIMINATION",
            allowedEvidenceTypes = "png,jpg", maxEvidenceFileSizeMb = 10
        })).OkJsonAsync()).Data();
        var rulesetId = rs.GetProperty("gameRulesetId").GetInt32();
        Assert.Contains(rulesetId.ToString(), (await (await admin.GetAsync("/api/game-rules")).OkJsonAsync()).GetRawText());
        await (await admin.PutAsJsonAsync($"/api/game-rulesets/{rulesetId}", new
        {
            name = "FCO 3+1 kiểm thử " + suffix, minStarters = 3, maxStarters = 3, maxSubstitutes = 1, defaultFormat = "SINGLE_ELIMINATION",
            allowedEvidenceTypes = "png,jpg,mp4", maxEvidenceFileSizeMb = 20, status = "ACTIVE"
        })).OkJsonAsync();
        Assert.Equal(20, await TestDb.ScalarAsync<int>("SELECT MaxEvidenceFileSizeMb FROM GameRuleset WHERE GameRulesetID=@r", ("@r", rulesetId)));

        var maps = new List<int>();
        foreach (var m in new[] { "Sân Old Trafford", "Sân Anfield", "Sân Camp Nou" })
        {
            await (await admin.PostAsync($"/api/game-rulesets/{rulesetId}/maps", Json.Form(("Name", m)))).OkJsonAsync();
            maps.Add(await TestDb.ScalarAsync<int>("SELECT GameMapID FROM GameMap WHERE GameRulesetID=@r AND Name=@n", ("@r", rulesetId), ("@n", m)));
        }
        await (await admin.PostAsync($"/api/game-rulesets/{rulesetId}/maps/{maps[2]}", Json.Form(("Name", "Sân Camp Nou (2026)"), ("Status", "ACTIVE")))).OkJsonAsync();
        Assert.Equal(3, (await (await admin.GetAsync($"/api/game-rulesets/{rulesetId}/maps")).OkJsonAsync()).Data().GetArrayLength());

        var positions = new List<int>();
        foreach (var p in new[] { "Thủ môn", "Hậu vệ", "Tiền đạo" })
        {
            await (await admin.PostAsJsonAsync($"/api/game-rulesets/{rulesetId}/positions", new { name = p })).OkJsonAsync();
            positions.Add(await TestDb.ScalarAsync<int>("SELECT GamePositionID FROM GamePosition WHERE GameRulesetID=@r AND Name=@n", ("@r", rulesetId), ("@n", p)));
        }
        await (await admin.PutAsJsonAsync($"/api/game-rulesets/{rulesetId}/positions/{positions[1]}", new { name = "Trung vệ", status = "ACTIVE" })).OkJsonAsync();
        await (await admin.PostAsJsonAsync($"/api/game-rulesets/{rulesetId}/positions/{positions[2]}/move", new { direction = "up" })).OkJsonAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync($"/api/game-rulesets/{rulesetId}/positions/{positions[2]}/move", new { direction = "left" })).StatusCode);
        Assert.Equal(3, (await (await admin.GetAsync($"/api/game-rulesets/{rulesetId}/positions")).OkJsonAsync()).Data().GetArrayLength());

        // Tournament that uses the new ruleset.
        var tid = await Scenario.CreatePublishedAsync(org, $"Giải Kiểm Thử Bộ luật {DateTime.UtcNow:HHmmssfff}", publish: false);
        await (await org.PutAsJsonAsync($"/api/tournaments/{tid}/ruleset", new { gameRulesetId = rulesetId })).OkJsonAsync();
        await (await org.PostAsJsonAsync($"/api/TournamentSetup/{tid}/publish", new { requireStudentCard = false, requirePaymentBill = false, requireIgnVerify = false, additionalChecklistItems = Array.Empty<string>() })).OkJsonAsync();
        var other = await TestDb.ScalarAsync<int>("SELECT GameRulesetID FROM GameRuleset WHERE GameID=7 AND Status='ACTIVE' AND GameRulesetID<>@r LIMIT 1", ("@r", rulesetId));
        if (other > 0) Assert.Equal(HttpStatusCode.BadRequest, (await org.PutAsJsonAsync($"/api/tournaments/{tid}/ruleset", new { gameRulesetId = other })).StatusCode);
        await Scenario.OpenRegistrationAsync(tid);
        var capEmail = Scenario.FcCaptains[0];
        var cap = await api.As(capEmail);
        var regId = await Scenario.RegisterAndApproveAsync(api, org, tid, capEmail);
        await Scenario.RegisterAndApproveAsync(api, org, tid, Scenario.FcCaptains[1]);

        var board = (await (await cap.GetAsync($"/api/registrations/{regId}/lineup-positions")).OkJsonAsync()).Data();
        var starters = await TestDb.ScalarAsync<string>(@"SELECT GROUP_CONCAT(RegistrationLineupID ORDER BY RegistrationLineupID) FROM RegistrationLineup
            WHERE RegistrationID=@r AND Slot='STARTER'", ("@r", regId));
        var ids = starters!.Split(',').Select(int.Parse).ToList();
        Assert.Equal(HttpStatusCode.BadRequest, (await cap.PutAsJsonAsync($"/api/registrations/{regId}/lineup-positions",
            new { items = ids.Take(2).Select((id, i) => new { registrationLineupId = id, gamePositionId = (int?)positions[i] }) })).StatusCode);
        await (await cap.PutAsJsonAsync($"/api/registrations/{regId}/lineup-positions",
            new { items = ids.Select((id, i) => new { registrationLineupId = id, gamePositionId = (int?)positions[i] }) })).OkJsonAsync();
        Assert.Equal(3L, await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM RegistrationLineup WHERE RegistrationID=@r AND GamePositionID IS NOT NULL", ("@r", regId)));
        Assert.NotEqual(System.Text.Json.JsonValueKind.Undefined, board.ValueKind);

        // Bracket and pick/ban for the only match.
        await Scenario.CloseRegistrationAsync(tid);
        await Scenario.FitSlotsToApprovedAsync(tid);
        await (await org.PostAsJsonAsync($"/api/tournaments/{tid}/bracket/generate", new { seedingMethod = "RANDOM_DRAW" })).OkJsonAsync();
        await (await org.PostAsync($"/api/tournaments/{tid}/bracket/lock", null)).OkJsonAsync();
        var matchId = await TestDb.ScalarAsync<int>("SELECT MatchID FROM `Match` WHERE TournamentID=@t ORDER BY MatchID LIMIT 1", ("@t", tid));
        await (await org.GetAsync($"/api/matches/{matchId}/pick-ban")).OkJsonAsync();
        var wrongOrder = new { steps = new object[] { new { action = "DECIDER", gameMapId = maps[0] }, new { action = "BAN", side = "A", gameMapId = maps[1] } } };
        Assert.Equal(HttpStatusCode.BadRequest, (await org.PutAsJsonAsync($"/api/matches/{matchId}/pick-ban", wrongOrder)).StatusCode);
        await (await org.PutAsJsonAsync($"/api/matches/{matchId}/pick-ban", new
        {
            steps = new object[]
            {
                new { action = "BAN", side = "A", gameMapId = maps[0] },
                new { action = "BAN", side = "B", gameMapId = maps[1] },
                new { action = "DECIDER", gameMapId = maps[2] }
            }
        })).OkJsonAsync();
        Assert.Equal(3L, await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM MatchPickBan WHERE MatchID=@m", ("@m", matchId)));
        Assert.False((await cap.PutAsJsonAsync($"/api/matches/{matchId}/pick-ban", new { steps = Array.Empty<object>() })).IsSuccessStatusCode);

        // 14/12: đã có cấm/chọn mà mở khóa rồi sinh lại nhánh → trước đây lỗi FK_MatchPickBan_Match; nay xóa cấm/chọn của trận cũ.
        await (await org.PostAsync($"/api/tournaments/{tid}/bracket/unlock", null)).OkJsonAsync();
        await (await org.PostAsJsonAsync($"/api/tournaments/{tid}/bracket/generate", new { seedingMethod = "RANDOM_DRAW" })).OkJsonAsync();
        Assert.Equal(0L, await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM MatchPickBan WHERE MatchID=@m", ("@m", matchId)));
    }
}
