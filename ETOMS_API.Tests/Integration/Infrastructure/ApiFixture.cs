using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace ETOMS_API.Tests.Integration.Infrastructure;

internal sealed class EtomsApiFactory : WebApplicationFactory<Program>
{
    public EtomsApiFactory()
    {
        // Program.cs reads the connection string before Build(): pass it through the environment.
        Environment.SetEnvironmentVariable("ConnectionStrings__EtomsDatabase", TestDb.ConnectionString);
        Environment.SetEnvironmentVariable("Email__Enabled", "false");
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.ConfigureTestServices(services =>
        {
            // Background workers change data on their own timers; tests drive every state change explicitly.
            foreach (var d in services.Where(d => d.ServiceType == typeof(IHostedService)).ToList()) services.Remove(d);
            services.AddSingleton<IStartupFilter, TestClientIpStartupFilter>();
            services.AddSingleton<IStartupFilter, TestMatchStartedStartupFilter>();
            services.AddSingleton<IStartupFilter, EndpointRecorder>();
            services.Configure<Microsoft.AspNetCore.Mvc.MvcOptions>(o => o.Filters.Add(new EscapedExceptionFilter(Escapes)));
        });
    }

    // Ngoại lệ thoát khỏi action (không bắt trong code của mình) — đúng các chỗ Visual Studio dừng khi chạy F5.
    public EscapedExceptions Escapes { get; } = new();
}

public sealed class EscapedExceptions
{
    private readonly ConcurrentQueue<string> _items = new();
    public int Count => _items.Count;
    public IReadOnlyList<string> All => _items.ToList();
    public IReadOnlyList<string> Since(int mark) => _items.Skip(mark).ToList();

    public void Add(HttpContext ctx, Exception ex) =>
        _items.Enqueue($"{ctx.Request.Method} {ctx.Request.Path} :: {ex.GetType().Name}: {ex.Message} @ {Where(ex)}");

    // Dòng đầu tiên trong code ETOMS_API (không phải code test) của stack trace: chỗ throw.
    private static string Where(Exception ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
            foreach (var line in (e.StackTrace ?? "").Split('\n'))
                if (line.Contains(" ETOMS_API.") && !line.Contains("ETOMS_API.Tests")) return line.Trim();
        return "?";
    }
}

internal sealed class EscapedExceptionFilter(EscapedExceptions sink) : Microsoft.AspNetCore.Mvc.Filters.IExceptionFilter
{
    public void OnException(Microsoft.AspNetCore.Mvc.Filters.ExceptionContext context) => sink.Add(context.HttpContext, context.Exception);
}

// Records which API endpoints were called and how they answered, to measure endpoint coverage of the suite.
internal sealed class EndpointRecorder : IStartupFilter
{
    public static readonly ConcurrentDictionary<string, int[]> Hits = new();
    public static readonly ConcurrentDictionary<string, string> Samples = new();
    private static readonly ConcurrentDictionary<string, byte> SampledPaths = new();

    // JSON giữ nguyên; multipart/x-www-form-urlencoded ghi thành {"form":{tên:giá trị}, "files":[tên trường tệp]}.
    private static async Task<string?> ReadSampleAsync(HttpRequest req)
    {
        try
        {
            if (req.HasJsonContentType())
            {
                req.EnableBuffering();
                using var reader = new StreamReader(req.Body, System.Text.Encoding.UTF8, leaveOpen: true);
                var buffer = new char[65536];
                var read = await reader.ReadBlockAsync(buffer, 0, buffer.Length);
                req.Body.Position = 0;
                return read < buffer.Length ? new string(buffer, 0, read) : null;
            }
            if (req.HasFormContentType)
            {
                req.EnableBuffering();
                var form = await req.ReadFormAsync();
                req.Body.Position = 0;
                return JsonSerializer.Serialize(new
                {
                    form = form.ToDictionary(f => f.Key, f => f.Value.ToString()),
                    files = form.Files.Select(f => f.Name).Distinct().ToArray()
                });
            }
        }
        catch { /* chỉ là mẫu: đọc không được thì bỏ */ }
        return null;
    }

    public static void WriteSamples(string path) =>
        File.WriteAllText(path, JsonSerializer.Serialize(Samples.OrderBy(s => s.Key).ToDictionary(s => s.Key, s => s.Value),
            new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));

    public static string Key(string method, string pattern) => method.ToUpperInvariant() + " /" + pattern.TrimStart('/');

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use(async (ctx, n) =>
        {
            var status = 500;
            // Body mẫu: lần đầu một lệnh ghi được chấp nhận (2xx) thì giữ lại thân yêu cầu — bộ quét dữ liệu nhập bừa
            // (HostileInputSweepTests) lấy làm bản gốc hợp lệ rồi đổi từng trường.
            string? sample = null;
            // PostAsJsonAsync gửi không kèm Content-Length (chunked) nên không lọc theo độ dài khai báo; ReadSampleAsync tự giới hạn.
            if (!HttpMethods.IsGet(ctx.Request.Method) && ctx.Request.ContentLength is null or (> 0 and < 65536)
                && (ctx.Request.HasJsonContentType() || ctx.Request.HasFormContentType))
            {
                var pathKey = ctx.Request.Method + " " + ctx.Request.Path;
                if (!SampledPaths.ContainsKey(pathKey))
                    sample = await ReadSampleAsync(ctx.Request);
            }
            try { await n(); status = ctx.Response.StatusCode; }
            finally
            {
                if (ctx.GetEndpoint() is Microsoft.AspNetCore.Routing.RouteEndpoint ep && ep.RoutePattern.RawText is { } raw)
                {
                    var key = Key(ctx.Request.Method, raw);
                    var counts = Hits.GetOrAdd(key, _ => new int[4]);
                    Interlocked.Increment(ref counts[0]);
                    Interlocked.Increment(ref counts[status < 300 ? 1 : status < 500 ? 2 : 3]);
                    if (sample is not null && status < 300)
                    {
                        Samples.TryAdd(key, sample);
                        SampledPaths.TryAdd(ctx.Request.Method + " " + ctx.Request.Path, 0);
                    }
                }
            }
        });
        next(app);
    };

    public static IReadOnlyList<(string Key, string Controller, string Action)> AllApiEndpoints(IServiceProvider services) =>
        services.GetRequiredService<Microsoft.AspNetCore.Routing.EndpointDataSource>().Endpoints
            .OfType<Microsoft.AspNetCore.Routing.RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<Microsoft.AspNetCore.Mvc.Controllers.ControllerActionDescriptor>() is not null)
            .SelectMany(e =>
            {
                var cad = e.Metadata.GetMetadata<Microsoft.AspNetCore.Mvc.Controllers.ControllerActionDescriptor>()!;
                var methods = e.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.HttpMethodMetadata>()?.HttpMethods ?? ["GET"];
                return methods.Select(m => (Key(m, e.RoutePattern.RawText!), cad.ControllerName, cad.ActionName));
            })
            .Distinct().OrderBy(x => x.Item1).ToList();

    public static void WriteReport(IServiceProvider services, string path)
    {
        var lines = new List<string> { "Endpoint,Controller,Action,Calls,Ok2xx,Client4xx,Server5xx" };
        foreach (var (key, controller, action) in AllApiEndpoints(services))
        {
            var c = Hits.TryGetValue(key, out var v) ? v : new int[4];
            lines.Add($"\"{key}\",{controller},{action},{c[0]},{c[1]},{c[2]},{c[3]}");
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllLines(path, lines);
    }
}

// Since 29/11 a score report is only accepted once both teams checked in and the match time has come. Most tests report
// right after the bracket is generated, so before a report is posted this filter plays the match "start": both teams
// checked in, status READY, kick-off one minute ago. A test that checks the rule itself sends KeepPendingHeader.
internal sealed class TestMatchStartedStartupFilter : IStartupFilter
{
    public const string KeepPendingHeader = "X-Test-Keep-Pending";
    private static readonly System.Text.RegularExpressions.Regex Submission = new(@"^/api/matches/(\d+)/result/submission$");

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use(async (ctx, n) =>
        {
            var m = Submission.Match(ctx.Request.Path.Value ?? "");
            if (m.Success && (HttpMethods.IsPost(ctx.Request.Method) || HttpMethods.IsGet(ctx.Request.Method)) && !ctx.Request.Headers.ContainsKey(KeepPendingHeader))
            {
                await TestDb.ExecAsync(@"UPDATE `Match` SET
                        TeamACheckedInAt = COALESCE(TeamACheckedInAt, UTC_TIMESTAMP()),
                        TeamBCheckedInAt = COALESCE(TeamBCheckedInAt, UTC_TIMESTAMP()),
                        Status = 'READY',
                        ScheduledAt = CASE WHEN ScheduledAt IS NULL OR ScheduledAt > UTC_TIMESTAMP() THEN UTC_TIMESTAMP() - INTERVAL 1 MINUTE ELSE ScheduledAt END
                    WHERE MatchID=@m AND Status='PENDING' AND TeamAID IS NOT NULL AND TeamBID IS NOT NULL", ("@m", int.Parse(m.Groups[1].Value)));
                await TestDb.ExecAsync(@"UPDATE `Match` SET ScheduledAt = UTC_TIMESTAMP() - INTERVAL 1 MINUTE
                    WHERE MatchID=@m AND Status='READY' AND ScheduledAt > UTC_TIMESTAMP()", ("@m", int.Parse(m.Groups[1].Value)));
            }
            await n();
        });
        next(app);
    };
}

// TestServer has no client IP, so every request would share one rate-limit bucket. Each test client sends its own IP.
internal sealed class TestClientIpStartupFilter : IStartupFilter
{
    public const string Header = "X-Test-Client-IP";

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use(async (ctx, n) =>
        {
            if (ctx.Request.Headers.TryGetValue(Header, out var ip) && IPAddress.TryParse(ip, out var addr))
                ctx.Connection.RemoteIpAddress = addr;
            await n();
        });
        next(app);
    };
}

public sealed class ApiFixture : IDisposable
{
    public const string DemoPassword = "Demo@1234";
    private static int _ipCounter;

    internal EtomsApiFactory? Factory { get; } = TestDb.ConnectionString is null ? null : new EtomsApiFactory();
    private readonly ConcurrentDictionary<string, Lazy<Task<HttpClient>>> _sessions = new();

    public HttpClient Anonymous()
    {
        var client = Factory!.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true, AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Add(TestClientIpStartupFilter.Header, NextIp());
        return client;
    }

    // One cached signed-in client per account (keeps the login rate limit untouched).
    public Task<HttpClient> As(string email, string password = DemoPassword) =>
        _sessions.GetOrAdd(email, e => new Lazy<Task<HttpClient>>(() => SignInAsync(e, password))).Value;

    public async Task<HttpClient> SignInAsync(string email, string password = DemoPassword)
    {
        var client = Anonymous();
        var res = await client.PostAsJsonAsync("/auth/login", new { email, password, remember = false });
        var body = await res.Content.ReadAsStringAsync();
        if (res.StatusCode != HttpStatusCode.OK)
            throw new InvalidOperationException($"Login {email} failed: {(int)res.StatusCode} {body}");
        var token = JsonDocument.Parse(body).RootElement.GetProperty("accessToken").GetString();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    public static string NextIp() => $"10.77.{Interlocked.Increment(ref _ipCounter) / 250 % 250}.{_ipCounter % 250 + 1}";

    public void Dispose()
    {
        if (Factory is null) return;
        var report = Environment.GetEnvironmentVariable("ETOMS_COVERAGE_REPORT");
        if (!string.IsNullOrEmpty(report))
        {
            EndpointRecorder.WriteReport(Factory.Services, report);
            var dir = Path.GetDirectoryName(report)!;
            EndpointRecorder.WriteSamples(Path.Combine(dir, "sample-bodies.json"));
            File.WriteAllLines(Path.Combine(dir, "escaped-exceptions.txt"), Factory.Escapes.All);
        }
        Factory.Dispose();
    }
}

[CollectionDefinition(Name)]
public sealed class ApiCollection : ICollectionFixture<ApiFixture>
{
    public const string Name = "ETOMS API (local MySQL)";
}

public static class Json
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public static async Task<JsonElement> ReadJsonAsync(this HttpResponseMessage res)
    {
        var text = await res.Content.ReadAsStringAsync();
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
    }

    public static async Task<JsonElement> OkJsonAsync(this HttpResponseMessage res)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode} {res.RequestMessage?.Method} {res.RequestMessage?.RequestUri}: {text}");
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
    }

    public static string? Str(this JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    // Most ETOMS endpoints answer { message, data }.
    public static JsonElement Data(this JsonElement e) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty("data", out var d) ? d : e;

    public static MultipartFormDataContent Form(params (string Name, string Value)[] fields)
    {
        var form = new MultipartFormDataContent();
        foreach (var (name, value) in fields) form.Add(new StringContent(value), name);
        return form;
    }
}
