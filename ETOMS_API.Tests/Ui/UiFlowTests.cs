using ETOMS_API.Tests.Integration.Infrastructure;
using Microsoft.Playwright;

namespace ETOMS_API.Tests.Ui;

[Collection(UiCollection.Name)]
public class UiFlowTests(BrowserFixture b)
{
    [UiFact]
    public async Task Login_EmptyFields_ShowsRequiredMessage()
    {
        var (ctx, page, errors) = await b.NewPageAsync();
        await page.GotoAsync("/auth/login.html");
        await page.ClickAsync("#login-submit");
        Assert.Equal("Vui lòng nhập đầy đủ email và mật khẩu.", (await page.TextContentAsync("#login-error"))?.Trim());
        Assert.Empty(errors);
        await ctx.CloseAsync();
    }

    [UiFact]
    public async Task Login_WrongPassword_ShowsServerMessage()
    {
        var (ctx, page, _) = await b.NewPageAsync();
        await page.GotoAsync("/auth/login.html");
        await page.FillAsync("#login-identity", "btc.tuan@demo.etoms");
        await page.FillAsync("#login-password", "SaiMatKhau1");
        await page.ClickAsync("#login-submit");
        await page.WaitForFunctionAsync("() => document.getElementById('login-error').textContent.trim().length > 0");
        Assert.Equal("Email hoặc mật khẩu không đúng", (await page.TextContentAsync("#login-error"))?.Trim());
        await BrowserFixture.ShotAsync(page, "01-login-error");
        Assert.EndsWith("/auth/login.html", page.Url);
        await ctx.CloseAsync();
    }

    [UiFact]
    public async Task Login_Admin_LandsOnAdminDashboard()
    {
        var (ctx, page, errors) = await b.NewPageAsync();
        await b.LoginAsync(page, "admin@etoms.local");
        Assert.EndsWith("/admin/index.html", page.Url);
        await BrowserFixture.ShotAsync(page, "10-admin-dashboard");
        foreach (var (url, shot) in new[] { ("/admin/user.html", "11-admin-accounts"), ("/admin/games.html", "12-admin-games"),
                     ("/admin/game-rules.html", "13-admin-game-rules"), ("/admin/news.html", "14-admin-news"), ("/admin/stats.html", "15-admin-stats") })
        {
            await page.GotoAsync(url);
            await BrowserFixture.ShotAsync(page, shot);
        }
        Assert.Empty(errors);
        await ctx.CloseAsync();
    }

    [UiFact]
    public async Task Login_Organizer_LandsOnHome_AndCanOpenOrganizerPages()
    {
        var (ctx, page, errors) = await b.NewPageAsync();
        await b.LoginAsync(page, "btc.tuan@demo.etoms");
        Assert.Equal(UiTarget.BaseUrl + "/", page.Url);
        await page.GotoAsync("/registration/organizer.html");
        await BrowserFixture.ShotAsync(page, "20-organizer-hub");
        await page.GotoAsync("/tournament-setup/index.html");
        await BrowserFixture.ShotAsync(page, "21-organizer-setup-wizard");
        await page.GotoAsync("/organization/index.html");
        await BrowserFixture.ShotAsync(page, "22-organization");

        var tid = await TestDb.ScalarAsync<int>("SELECT MAX(TournamentID) FROM Tournament WHERE Status='COMPLETED' AND Name LIKE '%E2E%' AND OrganizerAccountID=6");
        if (tid > 0)
        {
            foreach (var (url, shot) in new[] { ($"/tournament/manage.html?id={tid}", "23-organizer-tournament-manage"),
                         ($"/registration/review.html?tournamentId={tid}", "24-organizer-registration-review"),
                         ($"/bracket/manage.html?id={tid}", "25-organizer-bracket"),
                         ($"/tournament/schedule.html?id={tid}", "26-organizer-schedule"),
                         ($"/tournament/referees.html?id={tid}", "27-organizer-referees") })
            {
                await page.GotoAsync(url);
                await BrowserFixture.ShotAsync(page, shot);
            }
        }
        Assert.Empty(errors);
        await ctx.CloseAsync();
    }

    [UiFact]
    public async Task Player_CannotUseAdminArea()
    {
        var (ctx, page, _) = await b.NewPageAsync();
        await b.LoginAsync(page, "dung.captain@demo.etoms");
        var res = await page.GotoAsync("/admin/user.html");
        await page.WaitForLoadStateAsync(LoadState.NetworkIdle);
        var text = await page.InnerTextAsync("body");
        var blocked = !page.Url.Contains("/admin/") || text.Contains("quyền") || text.Contains("403");
        Assert.True(blocked, page.Url);
        Assert.DoesNotContain("admin@etoms.local", text);
        await ctx.CloseAsync();
    }

    [UiFact]
    public async Task Register_ThenLogin_ThenCreateTeamThroughForms()
    {
        var (ctx, page, errors) = await b.NewPageAsync();
        var email = $"ui.{Guid.NewGuid():N}"[..20] + "@test.etoms.vn";

        await page.GotoAsync("/auth/register.html");
        await BrowserFixture.ShotAsync(page, "02-register");
        await page.FillAsync("#reg-gamertag", "Tuyển Thủ Giao Diện");
        await page.FillAsync("#reg-dob", "2001-03-15");
        await page.FillAsync("#reg-email", email);
        await page.FillAsync("#reg-password", "Test@12345");
        await page.FillAsync("#reg-confirm", "Test@12345");
        await page.ClickAsync("#submit");
        await page.WaitForURLAsync("**/auth/login.html", new() { Timeout = 15000 });

        await b.LoginAsync(page, email, "Test@12345");
        Assert.Equal(UiTarget.BaseUrl + "/", page.Url);
        await BrowserFixture.ShotAsync(page, "30-player-home");

        await page.GotoAsync("/team/create.html");
        await page.WaitForFunctionAsync("() => document.querySelectorAll('#GameId option').length > 1");
        var tag = "U" + Guid.NewGuid().ToString("N")[..5].ToUpperInvariant();
        await page.FillAsync("#Name", "Đội Giao Diện " + tag);
        await page.FillAsync("#Tag", tag);
        await page.SelectOptionAsync("#GameId", "7");
        await BrowserFixture.ShotAsync(page, "31-player-team-create");
        await page.ClickAsync("#create-form button[type=submit]");
        await page.WaitForURLAsync("**/team/dashboard.html?id=*", new() { Timeout = 15000 });
        await BrowserFixture.ShotAsync(page, "32-player-team-dashboard");

        Assert.Equal(1L, await TestDb.ScalarAsync<long>("SELECT COUNT(*) FROM Team WHERE Tag=@t AND GameID=7 AND Status='ACTIVE'", ("@t", tag)));
        Assert.Empty(errors);
        await ctx.CloseAsync();
    }

    [UiFact]
    public async Task Register_UnderEighteen_IsBlockedOnPage()
    {
        var (ctx, page, _) = await b.NewPageAsync();
        await page.GotoAsync("/auth/register.html");
        await page.FillAsync("#reg-gamertag", "Còn Nhỏ");
        await page.FillAsync("#reg-dob", DateTime.UtcNow.AddYears(-16).ToString("yyyy-MM-dd"));
        await page.FillAsync("#reg-email", $"teen.{Guid.NewGuid():N}"[..18] + "@test.etoms.vn");
        await page.FillAsync("#reg-password", "Test@12345");
        await page.FillAsync("#reg-confirm", "Test@12345");
        await page.ClickAsync("#submit");
        await page.WaitForTimeoutAsync(1500);
        Assert.EndsWith("/auth/register.html", page.Url);
        Assert.Contains("18", await page.InnerTextAsync("body"));
        await ctx.CloseAsync();
    }

    [UiFact]
    public async Task Player_PagesForTeamsRegistrationsAndProfile()
    {
        var (ctx, page, errors) = await b.NewPageAsync();
        await b.LoginAsync(page, "leehariii@demo.etoms");
        foreach (var (url, shot) in new[] { ("/team/mine.html", "33-player-my-teams"), ("/registration/mine.html", "34-player-registrations"),
                     ("/profile/index.html", "35-player-profile"), ("/free-agent/index.html", "36-player-recruitment"),
                     ("/rankings/index.html", "37-rankings") })
        {
            await page.GotoAsync(url);
            await BrowserFixture.ShotAsync(page, shot);
        }
        var mid = await TestDb.ScalarAsync<int>(@"SELECT MAX(m.MatchID) FROM `Match` m JOIN Team t ON t.TeamID IN (m.TeamAID, m.TeamBID)
            WHERE t.Tag='LHR' AND m.Status='VERIFIED'");
        if (mid > 0)
        {
            await page.GotoAsync($"/match/detail.html?id={mid}");
            await BrowserFixture.ShotAsync(page, "38-player-match-detail");
            await page.GotoAsync($"/result/submit.html?matchId={mid}");
            await BrowserFixture.ShotAsync(page, "39-player-result-submit");
        }
        Assert.Empty(errors);
        await ctx.CloseAsync();
    }

    // Round 3: UC-34 (issue / cancel penalty), UC-42 (sponsor), UC-43 (audit log pages) through the real pages, and the
    // DEF-01 fix (no "Mở khóa nhánh" button on a completed tournament).
    [UiFact]
    public async Task Organizer_DisciplineSponsorsAuditLog_ThroughPages()
    {
        // Bỏ giải do các test khác tạo (tên "Giải Kiểm Thử …"): chạy chung thì các test đó đổi trạng thái giải giữa chừng.
        var tid = await TestDb.ScalarAsync<int>(@"SELECT COALESCE(MAX(t.TournamentID), 0) FROM Tournament t WHERE t.Status='ONGOING' AND t.OrganizerAccountID=6
            AND t.PenaltyThreshold IS NULL AND t.Name NOT LIKE 'Giải Kiểm Thử%' AND EXISTS (SELECT 1 FROM Registration r WHERE r.TournamentID=t.TournamentID AND r.Status='APPROVED')");
        Assert.True(tid > 0, "No ongoing tournament of btc.tuan in the test database.");
        var (ctx, page, errors) = await b.NewPageAsync();
        await b.LoginAsync(page, "btc.tuan@demo.etoms");

        // UC-34: empty reason is refused on the page (MSG-PEN-001), then a warning is issued and cancelled.
        await page.GotoAsync($"/tournament/discipline.html?id={tid}");
        await page.WaitForSelectorAsync("#issue-form");
        await page.ClickAsync("#issue-form button[type=submit]");
        Assert.Equal("Vui lòng nhập lý do cấp thẻ phạt.", (await page.TextContentAsync("#issue-form [data-field-error=Reason]"))?.Trim());
        await page.SelectOptionAsync("#pf-sev", "WARNING");
        await page.FillAsync("#pf-reason", "Kiểm thử giao diện: vào phòng muộn.");
        await page.ClickAsync("#issue-form button[type=submit]");
        await page.ClickAsync("#etoms-modal-ok");
        await page.WaitForFunctionAsync("() => (document.getElementById('flash').textContent || '').indexOf('Đã cấp thẻ phạt') >= 0");
        await BrowserFixture.ShotAsync(page, "60-organizer-discipline");
        var pid = await TestDb.ScalarAsync<int>("SELECT MAX(PenaltyID) FROM Penalty WHERE TournamentID=@t AND Reason='Kiểm thử giao diện: vào phòng muộn.'", ("@t", tid));
        await page.ClickAsync($"[data-cancel='{pid}']");
        await page.FillAsync($"#cf-{pid}", "Kiểm thử giao diện: cấp nhầm.");
        await page.ClickAsync($"[data-cancel-form='{pid}'] button[type=submit]");
        await page.WaitForFunctionAsync("() => (document.getElementById('flash').textContent || '').indexOf('Đã hủy thẻ phạt') >= 0");
        Assert.Equal("CANCELLED", await TestDb.ScalarAsync<string>("SELECT Status FROM Penalty WHERE PenaltyID=@p", ("@p", pid)));

        // UC-42: add a sponsor through the form.
        var sponsor = "Nhà tài trợ giao diện " + DateTime.UtcNow.ToString("HHmmssfff");
        await page.GotoAsync($"/tournament/sponsors.html?id={tid}");
        await page.WaitForSelectorAsync("#spn-form");
        await page.FillAsync("#sp-name", sponsor);
        await page.SelectOptionAsync("#sp-tier", "SILVER");
        await page.FillAsync("#sp-site", "https://nhataitro.example.vn");
        await page.ClickAsync("#spn-form button[type=submit]");
        await page.WaitForFunctionAsync("() => (document.getElementById('flash').textContent || '').indexOf('Đã thêm nhà tài trợ') >= 0");
        await BrowserFixture.ShotAsync(page, "61-organizer-sponsors");
        Assert.Equal("SILVER", await TestDb.ScalarAsync<string>("SELECT Tier FROM TournamentSponsor WHERE TournamentID=@t AND Name=@n", ("@t", tid), ("@n", sponsor)));

        // UC-43: the tournament audit log shows the penalty just issued and cancelled.
        await page.GotoAsync($"/tournament/audit-log.html?id={tid}");
        await page.WaitForSelectorAsync("#log-root table");
        var log = await page.InnerTextAsync("#log-root");
        Assert.Contains("Cấp thẻ phạt", log);
        Assert.Contains("Hủy thẻ phạt", log);
        await BrowserFixture.ShotAsync(page, "62-organizer-audit-log");

        // DEF-01: a completed tournament offers no unlock button on either bracket page.
        var done = await TestDb.ScalarAsync<int>("SELECT COALESCE(MAX(TournamentID), 0) FROM Tournament WHERE Status='COMPLETED' AND OrganizerAccountID=6 AND BracketLockedAt IS NOT NULL");
        if (done > 0)
        {
            await page.GotoAsync($"/bracket/manage.html?id={done}");
            await page.WaitForLoadStateAsync(LoadState.NetworkIdle);
            Assert.Equal(0, await page.Locator("#unlock-btn").CountAsync());
            await page.GotoAsync($"/tournament/bracket.html?id={done}");
            await page.WaitForLoadStateAsync(LoadState.NetworkIdle);
            Assert.Equal(0, await page.Locator("#bk-unlock").CountAsync());
        }
        Assert.Empty(errors);
        await ctx.CloseAsync();

        var (actx, apage, aerrors) = await b.NewPageAsync();
        await b.LoginAsync(apage, "admin@etoms.local");
        await apage.GotoAsync("/admin/audit-log.html");
        await apage.WaitForSelectorAsync("#log-root table");
        // Thanh lọc tự áp dụng khi đổi (Ui.autoFilter, mục 14 góp ý 23/11) — không còn nút "Lọc".
        await apage.SelectOptionAsync("#lf-action", "ISSUE_PENALTY");
        await apage.WaitForFunctionAsync("() => !!document.querySelector('#log-root table') && document.querySelector('#log-root').innerText.indexOf('Cấp thẻ phạt') >= 0");
        await BrowserFixture.ShotAsync(apage, "63-admin-audit-log");
        Assert.Empty(aerrors);
        await actx.CloseAsync();
    }

    [UiFact]
    public async Task PublicTournamentPages_ShowCompletedE2ETournament()
    {
        var (ctx, page, errors) = await b.NewPageAsync();
        await page.GotoAsync("/");
        await BrowserFixture.ShotAsync(page, "00-home");
        await page.GotoAsync("/tournament/index.html");
        await BrowserFixture.ShotAsync(page, "03-tournament-directory");

        var tid = await TestDb.ScalarAsync<int>("SELECT MAX(TournamentID) FROM Tournament WHERE Status='COMPLETED' AND Name LIKE '%E2E%'");
        await page.GotoAsync($"/events/index.html?id={tid}");
        await page.WaitForLoadStateAsync(LoadState.NetworkIdle);
        await BrowserFixture.ShotAsync(page, "05-tournament-public-page");
        await page.GotoAsync($"/tournament/bracket.html?id={tid}");
        await page.WaitForLoadStateAsync(LoadState.NetworkIdle);
        await BrowserFixture.ShotAsync(page, "04-tournament-bracket");
        var name = await TestDb.ScalarAsync<string>("SELECT Name FROM Tournament WHERE TournamentID=@t", ("@t", tid));
        Assert.Contains(name!, await page.InnerTextAsync("body"));
        Assert.Empty(errors);
        await ctx.CloseAsync();
    }
}

[Collection(UiCollection.Name)]
public class PageSmokeTests(BrowserFixture b)
{
    private static string WebRoot => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "ETOMS_API", "wwwroot"));

    private static readonly Dictionary<string, string?> RoleAccounts = new()
    {
        ["GUEST"] = null, ["PLAYER"] = "leehariii@demo.etoms", ["ORGANIZER"] = "btc.tuan@demo.etoms", ["ADMIN"] = "admin@etoms.local"
    };

    public static TheoryData<string, string> AllPagesAllRoles()
    {
        var data = new TheoryData<string, string>();
        var pages = Directory.EnumerateFiles(WebRoot, "*.html", SearchOption.AllDirectories)
            .Select(f => "/" + Path.GetRelativePath(WebRoot, f).Replace('\\', '/'))
            .Where(p => !p.StartsWith("/partials/") && !p.StartsWith("/lib/"))
            .OrderBy(p => p);
        foreach (var p in pages)
            foreach (var role in RoleAccounts.Keys)
                data.Add(role, p);
        return data;
    }

    private static Lazy<Task<Dictionary<string, int>>> Ids { get; } = new(async () => new Dictionary<string, int>
    {
        ["tid"] = await TestDb.ScalarAsync<int>("SELECT MAX(TournamentID) FROM Tournament WHERE Status='COMPLETED' AND OrganizerAccountID=6 AND Name LIKE '%E2E%'"),
        ["team"] = await TestDb.ScalarAsync<int>("SELECT TeamID FROM Team WHERE Tag='LHR' AND GameID=7"),
        ["account"] = await TestDb.ScalarAsync<int>("SELECT AccountID FROM Account WHERE Email='leehariii@demo.etoms'"),
        ["dispute"] = await TestDb.ScalarAsync<int>("SELECT MAX(d.DisputeID) FROM Dispute d JOIN `Match` m ON m.MatchID=d.MatchID JOIN Tournament t ON t.TournamentID=m.TournamentID WHERE t.OrganizerAccountID=6")
    });

    // Pages read their ids from the query string; each folder means a different kind of id.
    private static async Task<string> WithIds(string path)
    {
        var ids = await Ids.Value;
        var tid = ids["tid"];
        var match = await TestDb.ScalarAsync<int>("SELECT MAX(m.MatchID) FROM `Match` m WHERE m.TournamentID=@t AND (m.TeamAID=@x OR m.TeamBID=@x)", ("@t", tid), ("@x", ids["team"]));
        var reg = await TestDb.ScalarAsync<int>("SELECT RegistrationID FROM Registration WHERE TournamentID=@t AND TeamID=@x", ("@t", tid), ("@x", ids["team"]));
        var id = path switch
        {
            _ when path.StartsWith("/match/") => match,
            _ when path.StartsWith("/team/") => ids["team"],
            _ when path.StartsWith("/organization/") => 2,
            _ when path.StartsWith("/profile/") => ids["account"],
            _ when path.StartsWith("/result/dispute") => ids["dispute"],
            _ => tid
        };
        return $"{path}?id={id}&tournamentId={tid}&matchId={match}&teamId={ids["team"]}&registrationId={reg}";
    }

    // Every page, opened by every kind of user, loads without an uncaught JavaScript error or an HTTP 5xx response.
    [UiTheory, MemberData(nameof(AllPagesAllRoles))]
    public async Task Page_LoadsWithoutErrors_ForEveryRole(string role, string path)
    {
        var account = RoleAccounts[role];
        var (ctx, page, errors) = account is null || path.StartsWith("/auth/") ? await b.NewPageAsync() : await b.NewPageAsAsync(account);
        var failed = new List<string>();
        page.Response += (_, r) => { if (r.Status >= 500) failed.Add($"{r.Status} {r.Url}"); };
        await page.GotoAsync(await WithIds(path));
        await page.WaitForLoadStateAsync(Microsoft.Playwright.LoadState.NetworkIdle);
        await page.WaitForTimeoutAsync(250);
        Assert.True(errors.Count == 0, string.Join(" | ", errors));
        Assert.True(failed.Count == 0, string.Join(" | ", failed));
        await ctx.CloseAsync();
    }
}