using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using IdentityServerNET.Abstractions.DbContext;
using IdentityServerNET.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.UI.Services;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace IdentityServerNET.Host.Tests;

/// <summary>
/// Security finding C2 (end-to-end): an attacker triggers "forgot password" for a victim and
/// spoofs <c>X-Forwarded-Host</c> / <c>Host</c>. With <c>IdentityServer:PublicOrigin</c>
/// configured, the reset link in the mail must point to PublicOrigin, never to the spoofed host.
/// </summary>
[Collection(HostTestCollection.Name)]
public class MailLinkPoisoningTests
{
    private const string PublicOrigin = "https://id.example.com";
    private const string ForgotPasswordPath = "/Identity/Account/ForgotPassword";

    private readonly HostApplicationFactory _factory;

    public MailLinkPoisoningTests(HostApplicationFactory factory) => _factory = factory;

    [Fact]
    public async Task ForgotPassword_Link_Uses_PublicOrigin_Even_With_Spoofed_Forwarded_Host()
    {
        var mails = new CapturingEmailSender();
        using var factory = _factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("IdentityServer:PublicOrigin", PublicOrigin);
            // Worst case: forwarded headers trusted from everyone and no host filtering -> the
            // spoofed host really reaches the page; the link must still use PublicOrigin.
            // (Proxy trust and host filtering are covered by ForwardedHeadersPipelineTests.)
            b.UseSetting("IdentityServer:ForwardedHeaders:TrustAllProxies", "true");
            b.UseSetting("IdentityServer:AllowedHosts", "*");
            b.ConfigureTestServices(s => s.AddSingleton<IEmailSender>(mails));
        });

        const string email = "c2-reset-victim@identityserver.net";
        await SeedConfirmedUserAsync(factory, email);

        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var token = await GetAntiforgeryTokenAsync(client, ForgotPasswordPath);

        using var request = new HttpRequestMessage(HttpMethod.Post, ForgotPasswordPath)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["Input.Email"] = email,
                ["__RequestVerificationToken"] = token
            })
        };
        request.Headers.Add("X-Forwarded-Host", "evil.tld");
        request.Headers.Add("X-Forwarded-Proto", "http");

        using var response = await client.SendAsync(request);
        Assert.True((int)response.StatusCode is >= 300 and < 400, $"Unexpected status {response.StatusCode}");

        var mail = Assert.Single(mails.Sent, m => m.Email == email);
        var href = Regex.Match(mail.Html, "href='([^']+)'").Groups[1].Value;

        Assert.StartsWith($"{PublicOrigin}/Identity/Account/ResetPassword?code=", System.Net.WebUtility.HtmlDecode(href));
        Assert.DoesNotContain("evil.tld", mail.Html);
    }

    private static async Task SeedConfirmedUserAsync(WebApplicationFactory<Program> factory, string email)
    {
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<IUserDbContext>();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<ApplicationUser>>();

        if (await userDb.FindByNameAsync(email, CancellationToken.None) is not null)
        {
            return;
        }

        var user = new ApplicationUser
        {
            UserName = email,
            Email = email,
            EmailConfirmed = true,
            SecurityStamp = Guid.NewGuid().ToString()
        };
        user.PasswordHash = hasher.HashPassword(user, "Passw0rd!");

        var result = await userDb.CreateAsync(user, CancellationToken.None);
        Assert.True(result.Succeeded);
    }

    private static async Task<string> GetAntiforgeryTokenAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path);
        response.EnsureSuccessStatusCode();

        var match = Regex.Match(
            await response.Content.ReadAsStringAsync(),
            "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"",
            RegexOptions.Singleline);

        Assert.True(match.Success, $"No antiforgery token on {path}.");
        return match.Groups[1].Value;
    }

    private sealed class CapturingEmailSender : IEmailSender
    {
        public ConcurrentBag<(string Email, string Subject, string Html)> Sent { get; } = new();

        public Task SendEmailAsync(string email, string subject, string htmlMessage)
        {
            Sent.Add((email, subject, htmlMessage));
            return Task.CompletedTask;
        }
    }
}
