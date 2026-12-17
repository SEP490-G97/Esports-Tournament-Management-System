using Microsoft.Playwright;

namespace ETOMS_API.Tests.Ui;

// System/UI tests drive the installed Google Chrome against a running ETOMS server.
// Set ETOMS_UI_BASE (e.g. http://localhost:5137) to a server that uses the LOCAL test database.
public static class UiTarget
{
    public static string? BaseUrl { get; } = Environment.GetEnvironmentVariable("ETOMS_UI_BASE")?.TrimEnd('/');
    public static string? ScreenshotDir { get; } = Environment.GetEnvironmentVariable("ETOMS_UI_SCREENSHOTS");
}

public sealed class UiFactAttribute : FactAttribute
{
    public UiFactAttribute() { if (UiTarget.BaseUrl is null) Skip = "ETOMS_UI_BASE is not set; UI tests need a running ETOMS server."; }
}

public sealed class UiTheoryAttribute : TheoryAttribute
{
    public UiTheoryAttribute() { if (UiTarget.BaseUrl is null) Skip = "ETOMS_UI_BASE is not set; UI tests need a running ETOMS server."; }
}

public sealed class BrowserFixture : IAsyncLifetime
{
    private IPlaywright? _pw;
    public IBrowser Browser { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        if (UiTarget.BaseUrl is null) return;
        _pw = await Playwright.CreateAsync();
        // The target is a local server: skip the machine's proxy settings. A PAC file in Windows Internet Settings
        // otherwise makes every new browser context wait 7-13 s before its first request.
        Browser = await _pw.Chromium.LaunchAsync(new() { Channel = "chrome", Headless = true, Args = ["--no-proxy-server"] });
    }

    public async Task<(IBrowserContext Ctx, IPage Page, List<string> Errors)> NewPageAsync()
    {
        var ctx = await Browser.NewContextAsync(new() { BaseURL = UiTarget.BaseUrl, Locale = "vi-VN", ViewportSize = new() { Width = 1366, Height = 900 } });
        var page = await ctx.NewPageAsync();
        var errors = new List<string>();
        page.PageError += (_, e) => errors.Add(e);
        return (ctx, page, errors);
    }

    public async Task LoginAsync(IPage page, string email, string password = "Demo@1234")
    {
        for (var attempt = 0; ; attempt++)
        {
            await page.GotoAsync("/auth/login.html");
            await page.FillAsync("#login-identity", email);
            await page.FillAsync("#login-password", password);
            await page.ClickAsync("#login-submit");
            try
            {
                await page.WaitForURLAsync(u => !u.Contains("/auth/login.html"), new() { Timeout = 15000 });
                await page.WaitForLoadStateAsync(LoadState.NetworkIdle);
                return;
            }
            catch (TimeoutException) when (attempt == 0)
            {
                if (!(await page.TextContentAsync("#login-error") ?? "").Contains("quá nhiều lần")) throw;
                await Task.Delay(TimeSpan.FromSeconds(61));   // login limit: 10 attempts per minute per IP
            }
        }
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Lazy<Task<string>>> _states = new();

    public Task<(IBrowserContext Ctx, IPage Page, List<string> Errors)> NewPlayerPageAsync() => NewPageAsAsync("dung.captain@demo.etoms");

    // Signs in once per account and reuses the session (token in localStorage + refresh cookie) for many pages.
    public async Task<(IBrowserContext Ctx, IPage Page, List<string> Errors)> NewPageAsAsync(string email)
    {
        var state = await _states.GetOrAdd(email, e => new Lazy<Task<string>>(async () =>
        {
            var (c, p, _) = await NewPageAsync();
            await LoginAsync(p, e);
            var s = await c.StorageStateAsync();
            await c.CloseAsync();
            return s;
        })).Value;
        var ctx = await Browser.NewContextAsync(new()
        {
            BaseURL = UiTarget.BaseUrl, Locale = "vi-VN", ViewportSize = new() { Width = 1366, Height = 900 }, StorageState = state
        });
        var page = await ctx.NewPageAsync();
        var errors = new List<string>();
        page.PageError += (_, e) => errors.Add(e);
        return (ctx, page, errors);
    }

    public static async Task ShotAsync(IPage page, string name)
    {
        if (UiTarget.ScreenshotDir is null) return;
        Directory.CreateDirectory(UiTarget.ScreenshotDir);
        await page.WaitForLoadStateAsync(LoadState.NetworkIdle);
        await page.WaitForTimeoutAsync(400);
        await page.ScreenshotAsync(new() { Path = Path.Combine(UiTarget.ScreenshotDir, name + ".png"), FullPage = false });
    }

    public async Task DisposeAsync()
    {
        if (_pw is null) return;
        await Browser.CloseAsync();
        _pw.Dispose();
    }
}

[CollectionDefinition(Name)]
public sealed class UiCollection : ICollectionFixture<BrowserFixture>
{
    public const string Name = "ETOMS UI (Chrome)";
}
