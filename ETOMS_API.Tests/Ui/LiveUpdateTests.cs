using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using ETOMS_API.Tests.Integration.Infrastructure;

namespace ETOMS_API.Tests.Ui;

// Góp ý 04/12: "như cuộc trò chuyện gửi tin nhắn — trọng tài điểm danh thì màn hình người khác phải hiện ngay,
// không phải tải lại trang". Một trình duyệt đang xem trang trận; Ban tổ chức điểm danh ở nơi khác (API);
// trang phải tự hiện "Đã điểm danh" và KHÔNG bị tải lại (biến đánh dấu trên window vẫn còn).
[Collection(UiCollection.Name)]
public class LiveUpdateTests(BrowserFixture b)
{
    [UiFact]
    public async Task CheckInByOrganizer_ShowsOnOpenMatchPage_WithoutReload()
    {
        var matchId = await TestDb.ScalarAsync<int>(@"SELECT COALESCE(MAX(m.MatchID), 0) FROM `Match` m JOIN Tournament t ON t.TournamentID = m.TournamentID
            WHERE t.OrganizerAccountID = 6 AND t.Status = 'ONGOING' AND m.Status = 'PENDING'
              AND m.TeamAID IS NOT NULL AND m.TeamBID IS NOT NULL AND m.TeamACheckedInAt IS NULL AND m.TeamBCheckedInAt IS NULL");
        Assert.True(matchId > 0, "No pending match of btc.tuan in the test database.");

        var (ctx, page, errors) = await b.NewPageAsync();   // khách đang xem trang trận
        await page.GotoAsync($"/match/detail.html?id={matchId}");
        await page.WaitForSelectorAsync(".mh-team");
        await page.WaitForTimeoutAsync(1500);              // chờ kết nối thời gian thực
        await page.EvaluateAsync("() => { window.__noReload = 42; }");
        Assert.Equal(0, await page.Locator(".mh-pill.ok").CountAsync());

        using var http = new HttpClient { BaseAddress = new Uri(UiTarget.BaseUrl!) };
        var login = await http.PostAsJsonAsync("/auth/login", new { email = "btc.tuan@demo.etoms", password = "Demo@1234", remember = true });
        var token = (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var res = await http.PostAsJsonAsync($"/api/matches/{matchId}/ops/checkin", new { teamSide = "A", reason = "Kiểm thử cập nhật thời gian thực." });
        Assert.True(res.IsSuccessStatusCode, await res.Content.ReadAsStringAsync());

        await page.WaitForSelectorAsync(".mh-pill.ok", new() { Timeout = 10000 });
        Assert.Equal(42, await page.EvaluateAsync<int>("() => window.__noReload || 0"));   // vẽ lại tại chỗ, không tải lại trang
        Assert.Empty(errors);
        await ctx.CloseAsync();
    }

    // Góp ý 14/12: Ban tổ chức (đã đăng nhập) đang mở trang trận, con trỏ đang ở một ô nhập (gõ dở); trận được điểm danh
    // ở nơi khác (đội trưởng hoặc phiên khác) → trang phải tự hiện "Đã điểm danh" ngay, không F5, không mất chữ đang gõ.
    // Trước đây trang hoãn vẽ lại mãi khi có ô đang được chọn. (Tài khoản đội trưởng mẫu ở DB thử không dùng mật khẩu chung
    // nên điểm danh bằng phiên Ban tổ chức thứ hai — với trang đang mở, nguồn thay đổi là như nhau.)
    [UiFact]
    public async Task CheckInElsewhere_UpdatesOrganizerMatchPage_WhileTyping()
    {
        var matchId = await TestDb.ScalarAsync<int>(@"SELECT COALESCE(MAX(m.MatchID), 0) FROM `Match` m JOIN Tournament t ON t.TournamentID = m.TournamentID
            WHERE t.OrganizerAccountID = 6 AND t.Status = 'ONGOING' AND m.Status = 'PENDING'
              AND m.TeamAID IS NOT NULL AND m.TeamBID IS NOT NULL AND m.TeamACheckedInAt IS NULL AND m.TeamBCheckedInAt IS NULL");
        Assert.True(matchId > 0, "No pending match of btc.tuan in the test database.");

        var (ctx, page, errors) = await b.NewPageAsync();   // Ban tổ chức đang xem trang trận
        await b.LoginAsync(page, "btc.tuan@demo.etoms");
        await page.GotoAsync($"/match/detail.html?id={matchId}");
        await page.WaitForSelectorAsync(".mh-team");
        await page.WaitForTimeoutAsync(1500);              // chờ kết nối thời gian thực
        await page.EvaluateAsync("() => { window.__noReload = 42; }");
        Assert.Equal(0, await page.Locator(".mh-pill.ok").CountAsync());
        // Đúng tình huống lỗi: Ban tổ chức để con trỏ trong một ô nhập (gõ dở) — trước đây trang hoãn vẽ lại mãi.
        var typedField = await page.EvaluateAsync<string>(@"() => {
            const el = [...document.querySelectorAll('#match-root input[type=text], #match-root input:not([type]), #match-root textarea')]
                .find(x => x.offsetParent !== null && !x.disabled && (x.id || x.name));
            if (!el) return '';
            el.focus(); el.value = 'đang gõ dở'; el.dispatchEvent(new Event('input', { bubbles: true }));
            return el.id ? '#' + el.id : '[name=""' + el.name + '""]';
        }");

        using var http = new HttpClient { BaseAddress = new Uri(UiTarget.BaseUrl!) };
        var login = await http.PostAsJsonAsync("/auth/login", new { email = "btc.tuan@demo.etoms", password = "Demo@1234", remember = true });
        var token = (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var res = await http.PostAsJsonAsync($"/api/matches/{matchId}/ops/checkin", new { teamSide = "B", reason = "Kiểm thử cập nhật thời gian thực khi đang gõ." });
        Assert.True(res.IsSuccessStatusCode, await res.Content.ReadAsStringAsync());

        await page.WaitForSelectorAsync(".mh-pill.ok", new() { Timeout = 10000 });
        Assert.Equal(42, await page.EvaluateAsync<int>("() => window.__noReload || 0"));
        Assert.NotEqual("", typedField);   // trang Ban tổ chức phải có ô nhập để tái hiện đúng tình huống
        // chữ đang gõ dở và con trỏ vẫn giữ nguyên sau khi trang tự cập nhật
        Assert.Equal("đang gõ dở", await page.Locator(typedField).InputValueAsync());
        Assert.True(await page.EvaluateAsync<bool>($"() => document.activeElement === document.querySelector('{typedField.Replace("'", "\\'")}')"));
        Assert.Empty(errors);
        await ctx.CloseAsync();
    }

    // Góp ý 04/12: "tạo thêm chỗ bình luận và tặng quà ở chỗ livestream". Người chơi đã đăng nhập bình luận + tặng quà;
    // khách đang xem cùng kênh thấy ngay (không tải lại); khách thì chỉ thấy lời mời đăng nhập, không có ô gửi.
    [UiFact]
    public async Task LivestreamComment_AndGift_ShowForOtherViewersInstantly()
    {
        var sid = await TestDb.ScalarAsync<int>(@"SELECT COALESCE(MIN(l.LivestreamID), 0) FROM Livestream l
            JOIN Tournament t ON t.TournamentID = l.TournamentID WHERE l.Status = 'LIVE' AND t.Status IN ('PUBLISHED', 'ONGOING')");
        var tid = await TestDb.ScalarAsync<int>("SELECT TournamentID FROM Livestream WHERE LivestreamID = @id", ("@id", sid));
        Assert.True(sid > 0, "No live livestream in a public tournament in the test database.");
        var url = $"/tournament/live.html?id={tid}&stream={sid}";

        var (gctx, guest, gErrors) = await b.NewPageAsync();
        await guest.GotoAsync(url);
        await guest.WaitForSelectorAsync(".stream-chat .sc-closed a[href*='/auth/login.html']");   // khách: mời đăng nhập
        Assert.Equal(0, await guest.Locator(".sc-form").CountAsync());
        await guest.EvaluateAsync("() => { window.__noReload = 7; }");
        var giftsBefore = int.Parse(await guest.Locator(".sc-gifts-count b").TextContentAsync() ?? "0");

        // Đăng nhập ngay trong tab này (phiên theo tab giữ token ở sessionStorage của tab — đúng cách người dùng thật mở trang).
        var (pctx, player, pErrors) = await b.NewPageAsync();
        await b.LoginAsync(player, "dung.captain@demo.etoms");
        await player.GotoAsync(url);
        try { await player.WaitForSelectorAsync(".sc-form input[name=body]", new() { Timeout = 15000 }); }
        catch (TimeoutException) { Assert.Fail("Chat panel: " + await player.Locator(".stream-chat").InnerTextAsync() + " | token: " + await player.EvaluateAsync<bool>("() => !!(window.Auth && Auth.getAccessToken())") + " | errors: " + string.Join("; ", pErrors)); }
        var text = "Bình luận kiểm thử " + Guid.NewGuid().ToString("N")[..8];
        await player.FillAsync(".sc-form input[name=body]", text);
        await player.ClickAsync(".sc-form button[type=submit]");
        await player.WaitForSelectorAsync($".sc-row:has-text('{text}')", new() { Timeout = 10000 });

        await guest.WaitForSelectorAsync($".sc-row:has-text('{text}')", new() { Timeout = 10000 });   // khách thấy ngay
        await player.ClickAsync(".sc-giftbtn[data-gift='HEART']");
        await guest.WaitForSelectorAsync(".sc-row.sc-gift", new() { Timeout = 10000 });
        Assert.Equal(giftsBefore + 1, int.Parse(await guest.Locator(".sc-gifts-count b").TextContentAsync() ?? "0"));
        Assert.Equal(7, await guest.EvaluateAsync<int>("() => window.__noReload || 0"));

        // Chống spam (lỗi 04/12: bấm quà liên tục làm máy chủ ném lỗi, debugger dừng → "Server timeout"):
        // hàng quà tự khóa trong lúc chờ; gọi thẳng máy chủ thì nhận { ok: false, message } chứ không phải lỗi.
        Assert.True(await player.Locator(".sc-giftbtn[data-gift='CLAP']").IsDisabledAsync());
        var again = await player.EvaluateAsync<JsonElement>("() => EtomsLive.invoke('SendStreamGift', " + sid + ", 'CLAP')");
        Assert.False(again.GetProperty("ok").GetBoolean());
        Assert.Contains("nhanh quá", again.GetProperty("message").GetString());
        await player.WaitForFunctionAsync("() => !document.querySelector('.sc-giftbtn[data-gift=CLAP]').disabled", null, new() { Timeout = 6000 });

        Assert.Empty(gErrors);
        Assert.Empty(pErrors);
        await gctx.CloseAsync();
        await pctx.CloseAsync();
    }

    // Góp ý 04/12: "nhà tài trợ không bấm được xem chi tiết hay có tác dụng gì à" — bấm thẻ nhà tài trợ mở hộp chi tiết
    // (hạng, các giải được tài trợ, website).
    [UiFact]
    public async Task SponsorCard_OpensDetailDialog()
    {
        var tid = await TestDb.ScalarAsync<int>(@"SELECT COALESCE(MIN(s.TournamentID), 0) FROM TournamentSponsor s
            JOIN Tournament t ON t.TournamentID = s.TournamentID WHERE t.Status IN ('PUBLISHED', 'ONGOING')");
        Assert.True(tid > 0, "No sponsor of a public tournament in the test database.");
        var (ctx, page, errors) = await b.NewPageAsync();
        await page.GotoAsync($"/bracket/view.html?id={tid}");
        var card = page.Locator("#ov-sponsors [data-sponsor]").First;
        await card.WaitForAsync(new() { Timeout = 10000 });
        var name = await card.GetAttributeAsync("data-sponsor");
        await card.ClickAsync();
        await page.WaitForSelectorAsync(".sponsor-modal.show .sp-tour", new() { Timeout = 10000 });
        Assert.Contains(name!, await page.Locator(".sponsor-modal .modal-title").TextContentAsync() ?? "");
        Assert.True(await page.Locator($".sponsor-modal .sp-tour[href='/bracket/view.html?id={tid}']").CountAsync() == 1);
        await page.Keyboard.PressAsync("Escape");
        await page.WaitForSelectorAsync(".sponsor-modal.show", new() { State = Microsoft.Playwright.WaitForSelectorState.Detached, Timeout = 3000 });
        Assert.Empty(errors);
        await ctx.CloseAsync();
    }

    // Góp ý 04/12: "trên tất cả các trang đều có realtime" — không chỉ trang trận: trang tổng quan giải cũng vẽ lại tại chỗ.
    // Khách đang xem tổng quan giải; Ban tổ chức thêm nhà tài trợ (API) → thẻ nhà tài trợ hiện ngay, trang không tải lại.
    [UiFact]
    public async Task TournamentOverview_ShowsNewSponsor_WithoutReload()
    {
        var tid = await TestDb.ScalarAsync<int>(@"SELECT COALESCE(MAX(TournamentID), 0) FROM Tournament
            WHERE OrganizerAccountID = 6 AND Status IN ('PUBLISHED', 'ONGOING')");
        Assert.True(tid > 0, "No public tournament of btc.tuan in the test database.");

        var (ctx, page, errors) = await b.NewPageAsync();
        await page.GotoAsync($"/bracket/view.html?id={tid}");
        await page.WaitForSelectorAsync("#overview-root .ov-fact, #overview-root .card-etoms");
        await page.WaitForTimeoutAsync(1500);              // chờ kết nối thời gian thực
        await page.EvaluateAsync("() => { window.__noReload = 9; }");

        using var http = new HttpClient { BaseAddress = new Uri(UiTarget.BaseUrl!) };
        var login = await http.PostAsJsonAsync("/auth/login", new { email = "btc.tuan@demo.etoms", password = "Demo@1234", remember = true });
        var token = (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var name = "Tài trợ tức thời " + Guid.NewGuid().ToString("N")[..8];
        using var form = new MultipartFormDataContent { { new StringContent(name), "Name" }, { new StringContent("GOLD"), "Tier" } };
        var res = await http.PostAsync($"/api/tournaments/{tid}/sponsors", form);
        Assert.True(res.IsSuccessStatusCode, await res.Content.ReadAsStringAsync());
        var sponsorId = (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("tournamentSponsorId").GetInt32();
        try
        {
            await page.WaitForSelectorAsync($"#ov-sponsors [data-sponsor='{name}']", new() { Timeout = 10000 });
            Assert.Equal(9, await page.EvaluateAsync<int>("() => window.__noReload || 0"));
            Assert.Empty(errors);
        }
        finally
        {
            await http.DeleteAsync($"/api/tournaments/{tid}/sponsors/{sponsorId}");
            await ctx.CloseAsync();
        }
    }
}
