using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using ETOMS_API.Services.Interface;
using ETOMS_API.Utils;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using static ETOMS_API.DTOs.Auth.AuthDtos;

namespace ETOMS_API.Tests.Integration.Infrastructure;

// Records outgoing e-mails instead of sending them, so tests can read the one-time links ETOMS puts in them.
public sealed class CapturingEmailSender : IEmailSender
{
    public static readonly ConcurrentQueue<(string To, string Subject, string Html)> Sent = new();

    public Task SendAsync(string toEmail, string subject, string htmlBody, CancellationToken ct = default)
    {
        Sent.Enqueue((toEmail, subject, htmlBody));
        return Task.CompletedTask;
    }

    public static string? LastToken(string to, string subjectPart)
    {
        var mail = Sent.Reverse().FirstOrDefault(m => m.To.Equals(to, StringComparison.OrdinalIgnoreCase) && m.Subject.Contains(subjectPart));
        if (mail.Html is null) return null;
        var m = Regex.Match(mail.Html, @"token=([^""'&<\s]+)");
        return m.Success ? Uri.UnescapeDataString(m.Groups[1].Value) : null;
    }
}

// Test double for Google: credential "fake|subject|email|verified|name".
public sealed class FakeGoogleTokenValidator : IGoogleTokenValidator
{
    public Task<GoogleUser?> ValidateAsync(string credential)
    {
        var p = (credential ?? "").Split('|');
        return Task.FromResult(p.Length == 5 && p[0] == "fake" ? new GoogleUser(p[1], p[2], p[3] == "true", p[4], null) : null);
    }
}

internal sealed class EmailEnabledFactory : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.ConfigureTestServices(services =>
        {
            // Keep only the notification mail worker: these tests check that queued notification e-mails are really sent.
            foreach (var d in services.Where(d => d.ServiceType == typeof(IHostedService) && d.ImplementationType?.Name != "NotificationMailWorker").ToList()) services.Remove(d);
            services.AddSingleton<Microsoft.AspNetCore.Hosting.IStartupFilter, TestClientIpStartupFilter>();
            services.AddSingleton<Microsoft.AspNetCore.Hosting.IStartupFilter, EndpointRecorder>();
            services.PostConfigure<EmailOptions>(o => { o.Enabled = true; o.Host = "smtp.test.invalid"; o.User = "etoms"; o.Password = "test"; o.FromAddress = "no-reply@test.etoms.vn"; });
            foreach (var d in services.Where(d => d.ServiceType == typeof(IEmailSender)).ToList()) services.Remove(d);
            services.AddScoped<IEmailSender, CapturingEmailSender>();
            foreach (var d in services.Where(d => d.ServiceType == typeof(IGoogleTokenValidator)).ToList()) services.Remove(d);
            services.AddSingleton<IGoogleTokenValidator, FakeGoogleTokenValidator>();
        });
    }
}

public sealed class EmailEnabledFixture : IDisposable
{
    internal EmailEnabledFactory? Factory { get; } = TestDb.ConnectionString is null ? null : new EmailEnabledFactory();

    public HttpClient Client()
    {
        var c = Factory!.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true, AllowAutoRedirect = false });
        c.DefaultRequestHeaders.Add(TestClientIpStartupFilter.Header, ApiFixture.NextIp());
        return c;
    }

    public void Dispose() => Factory?.Dispose();
}
