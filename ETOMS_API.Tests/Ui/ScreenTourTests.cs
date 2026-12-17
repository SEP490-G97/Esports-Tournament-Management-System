using ETOMS_API.Tests.Integration.Infrastructure;
using Microsoft.Playwright;

namespace ETOMS_API.Tests.Ui;

// Chụp các màn hình có trong mã nguồn mà Report 3 chưa có bản vẽ mẫu (UC-45/46/47/48/50/51, trang trọng tài).
// Mỗi trang phải tải xong không lỗi JavaScript.
[Collection(UiCollection.Name)]
public class ScreenTourTests(BrowserFixture b)
{
    [UiFact]
    public async Task ScreenTour_PagesWithoutMockup_LoadWithoutErrors()
    {
        var tid = await TestDb.ScalarAsync<int>(
            "SELECT COALESCE(MAX(t.TournamentID),0) FROM Tournament t WHERE t.OrganizerAccountID=6 AND t.Status='ONGOING'");
        Assert.True(tid > 0, "No ongoing tournament of btc.tuan in the test database.");
        var mid = await TestDb.ScalarAsync<int>(
            "SELECT COALESCE(MIN(MatchID),0) FROM `Match` WHERE TournamentID=@t AND TeamAID IS NOT NULL AND TeamBID IS NOT NULL", ("@t", tid));

        var (ctx, page, errors) = await b.NewPageAsync();
        await b.LoginAsync(page, "btc.tuan@demo.etoms");
        foreach (var (url, shot) in new[]
                 {
                     ($"/tournament/live.html?id={tid}", "70-organizer-live-score"),
                     ($"/tournament/livestreams.html?id={tid}", "71-organizer-livestreams"),
                     ($"/tournament/ruleset.html?id={tid}", "72-organizer-tournament-ruleset"),
                     ($"/match/pick-ban.html?id={mid}", "73-match-pick-ban"),
                     ("/organization/index.html", "74-organization-list"),
                     ("/organization/register.html", "75-organization-register"),
                 })
        {
            await page.GotoAsync(url);
            await page.WaitForLoadStateAsync(LoadState.NetworkIdle);
            await BrowserFixture.ShotAsync(page, shot);
        }
        var oid = await TestDb.ScalarAsync<int>(
            "SELECT COALESCE(MIN(o.OrganizationID),0) FROM Organization o JOIN OrganizationMember m ON m.OrganizationID=o.OrganizationID WHERE m.AccountID=6 AND o.Status='ACTIVE'");
        if (oid > 0)
        {
            await page.GotoAsync($"/organization/details.html?id={oid}");
            await page.WaitForLoadStateAsync(LoadState.NetworkIdle);
            await BrowserFixture.ShotAsync(page, "76-organization-details");
        }
        Assert.Empty(errors);
        await ctx.CloseAsync();

        // Đội trưởng: vị trí trong đội hình của một đơn đã duyệt.
        var rid = await TestDb.ScalarAsync<int>(
            "SELECT COALESCE(MIN(r.RegistrationID),0) FROM Registration r JOIN Team tm ON tm.TeamID=r.TeamID JOIN Account a ON a.AccountID=tm.CaptainAccountID WHERE a.Email='hakumen@demo.etoms'");
        var (cctx, cpage, cerrors) = await b.NewPageAsync();
        await b.LoginAsync(cpage, "hakumen@demo.etoms");
        if (rid > 0)
        {
            await cpage.GotoAsync($"/registration/lineup-positions.html?id={rid}");
            await cpage.WaitForLoadStateAsync(LoadState.NetworkIdle);
            await BrowserFixture.ShotAsync(cpage, "77-captain-lineup-positions");
        }
        await cpage.GotoAsync("/profile/index.html");
        await cpage.WaitForLoadStateAsync(LoadState.NetworkIdle);
        await BrowserFixture.ShotAsync(cpage, "78-player-profile-organizer-request");
        Assert.Empty(cerrors);
        await cctx.CloseAsync();

        // Trọng tài: danh sách trận được phân công.
        var referee = await TestDb.ScalarAsync<string>(
            "SELECT a.Email FROM Account a JOIN `Match` m ON m.RefereeAccountID=a.AccountID WHERE a.Email LIKE '%@demo.etoms' AND a.Status='ACTIVE' ORDER BY m.MatchID LIMIT 1");
        if (!string.IsNullOrEmpty(referee))
        {
            var (rctx, rpage, rerrors) = await b.NewPageAsync();
            await b.LoginAsync(rpage, referee);
            await rpage.GotoAsync("/referee/index.html");
            await rpage.WaitForLoadStateAsync(LoadState.NetworkIdle);
            await BrowserFixture.ShotAsync(rpage, "79-referee-matches");
            Assert.Empty(rerrors);
            await rctx.CloseAsync();
        }
    }
}
