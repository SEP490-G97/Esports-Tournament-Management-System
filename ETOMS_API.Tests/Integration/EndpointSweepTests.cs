using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using ETOMS_API.Tests.Integration.Infrastructure;
using Xunit.Abstractions;

namespace ETOMS_API.Tests.Integration;

// Calls every API endpoint of the application (discovered from the routing table, not from a hand-written list)
// as each kind of user, with ids that do not exist and an empty JSON body.
//  - No endpoint may answer 5xx (unhandled exception) for any role.
//  - A guest may not get a 2xx from any endpoint that changes data, except the public sign-in / sign-up flow.
[Collection(ApiCollection.Name)]
public partial class EndpointSweepTests(ApiFixture api, ITestOutputHelper output)
{
    public static TheoryData<string> Roles => new() { "GUEST", "PLAYER", "ORGANIZER", "ADMIN" };

    private static readonly HashSet<string> PublicWrites = new(StringComparer.OrdinalIgnoreCase)
    {
        "POST /auth/login", "POST /auth/google", "POST /auth/refresh", "POST /auth/logout", "POST /auth/register",
        "POST /auth/verify-email", "POST /auth/resend-verification", "POST /auth/forgot-password", "POST /auth/reset-password",
        "POST /api/marketing/affiliate-links/{code}/visit"
    };

    [GeneratedRegex(@"\{(\w+)(:[^}]*)?\}")]
    private static partial Regex RouteParam();

    internal static string FillRoute(string pattern) => RouteParam().Replace(pattern, m =>
        m.Groups[2].Value.Contains("int") || m.Groups[1].Value.EndsWith("Id", StringComparison.OrdinalIgnoreCase) || m.Groups[1].Value == "id"
            ? "999999"
            : m.Groups[1].Value == "format" ? "a4" : "KHONGTONTAI");

    private async Task<HttpClient> ClientFor(string role) => role switch
    {
        "GUEST" => api.Anonymous(),
        "PLAYER" => (await TeamApiTests.NewPlayerAsync(api, "sweep")).Client,
        "ORGANIZER" => await api.SignInAsync("btc.ha@demo.etoms"),
        _ => await api.SignInAsync("admin@etoms.local")
    };

    [LocalDbTheory, MemberData(nameof(Roles))]
    public async Task EveryEndpoint_AnswersWithoutServerError_AndGuestsCannotWrite(string role)
    {
        var client = await ClientFor(role);
        var endpoints = EndpointRecorder.AllApiEndpoints(api.Factory!.Services);
        var serverErrors = new List<string>();
        var guestWrites = new List<string>();
        var codes = new Dictionary<int, int>();

        foreach (var (key, _, _) in endpoints)
        {
            var method = key[..key.IndexOf(' ')];
            var pattern = key[(key.IndexOf(' ') + 1)..];
            var url = FillRoute(pattern);
            using var req = new HttpRequestMessage(new HttpMethod(method), url);
            if (method is "POST" or "PUT" or "PATCH") req.Content = new StringContent("{}", Encoding.UTF8, "application/json");
            var res = await client.SendAsync(req);
            var status = (int)res.StatusCode;
            codes[status] = codes.GetValueOrDefault(status) + 1;
            if (status >= 500) serverErrors.Add($"{key} -> {status} {Trim(await res.Content.ReadAsStringAsync())}");
            if (role == "GUEST" && method != "GET" && status < 300 && !PublicWrites.Contains(key))
                guestWrites.Add($"{key} -> {status}");
        }

        output.WriteLine($"{role}: {endpoints.Count} endpoints; " + string.Join(", ", codes.OrderBy(c => c.Key).Select(c => $"{c.Key}x{c.Value}")));
        foreach (var e in serverErrors) output.WriteLine("SERVER ERROR " + e);
        foreach (var e in guestWrites) output.WriteLine("GUEST WRITE " + e);
        Assert.True(endpoints.Count >= 230, $"only {endpoints.Count} endpoints discovered");
        Assert.Empty(serverErrors);
        Assert.Empty(guestWrites);
    }

    private static string Trim(string s) => s.Length > 160 ? s[..160] : s;
}
