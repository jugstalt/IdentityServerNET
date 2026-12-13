using System.Collections.Concurrent;
using System.Net;
using System.Text.RegularExpressions;
using IdentityServerNET.Abstractions.DbContext;
using IdentityServerNET.Models;
using IdentityServerNET.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.UI.Services;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace IdentityServerNET.Host.Tests;

/// <summary>
/// Registration must not reveal whether an e-mail address already has an account: new and existing
/// addresses get the same answer, and only the mailbox owner learns what happened (confirmation mail
/// vs. "account already exists" mail).
/// </summary>
[Collection(HostTestCollection.Name)]
public class RegistrationEnumerationTests
{
    private const string RegisterPath = "/Identity/Account/Register";
    private const string StrongPassword = "Passw0rd!x";
    private const string ExistingPassword = "Exist1ng!Pw";

    private readonly HostApplicationFactory _factory;

    public RegistrationEnumerationTests(HostApplicationFactory factory) => _factory = factory;

    [Fact]
    public async Task New_And_Existing_Address_Get_The_Same_Answer_And_Only_The_Mail_Differs()
    {
        var mails = new CapturingEmailSender();
        using var factory = CreateFactory(mails);

        const string existing = "reg-enum-existing@identityserver.net";
        const string fresh = "reg-enum-new@identityserver.net";
        await SeedUserAsync(factory, existing, emailConfirmed: true);

        using var existingResponse = await PostRegisterAsync(factory, existing, StrongPassword);
        using var freshResponse = await PostRegisterAsync(factory, fresh, StrongPassword);

        Assert.Equal(HttpStatusCode.Redirect, existingResponse.StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, freshResponse.StatusCode);
        Assert.Equal(
            NormalizeLocation(freshResponse, fresh),
            NormalizeLocation(existingResponse, existing));

        var existingMail = Assert.Single(mails.Sent, m => m.Email == existing);
        Assert.Equal(AccountMails.AccountExistsSubject, existingMail.Subject);
        Assert.Contains("/Identity/Account/ForgotPassword", existingMail.Html);

        var freshMail = Assert.Single(mails.Sent, m => m.Email == fresh);
        Assert.Equal(AccountMails.ConfirmEmailSubject, freshMail.Subject);

        // The existing account must be untouched: its password still works, no second user exists.
        using var scope = factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = await userManager.FindByEmailAsync(existing);
        Assert.NotNull(user);
        Assert.True(await userManager.CheckPasswordAsync(user!, ExistingPassword));
        Assert.False(await userManager.CheckPasswordAsync(user!, StrongPassword));
    }

    [Fact]
    public async Task Existing_Unconfirmed_Address_Gets_The_Confirmation_Mail_Again()
    {
        var mails = new CapturingEmailSender();
        using var factory = CreateFactory(mails);

        const string unconfirmed = "reg-enum-unconfirmed@identityserver.net";
        await SeedUserAsync(factory, unconfirmed, emailConfirmed: false);

        using var response = await PostRegisterAsync(factory, unconfirmed, StrongPassword);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("RegisterConfirmation", response.Headers.Location!.ToString());

        var mail = Assert.Single(mails.Sent, m => m.Email == unconfirmed);
        Assert.Equal(AccountMails.ConfirmEmailSubject, mail.Subject);
        Assert.Contains("/Identity/Account/ConfirmEmail", WebUtility.HtmlDecode(mail.Html));
    }

    [Fact]
    public async Task Weak_Password_Gets_The_Same_Errors_For_New_And_Existing_Address_And_Sends_No_Mail()
    {
        var mails = new CapturingEmailSender();
        using var factory = CreateFactory(mails);

        const string existing = "reg-enum-weak-existing@identityserver.net";
        const string fresh = "reg-enum-weak-new@identityserver.net";
        await SeedUserAsync(factory, existing, emailConfirmed: true);

        using var existingResponse = await PostRegisterAsync(factory, existing, "weakpassword");
        using var freshResponse = await PostRegisterAsync(factory, fresh, "weakpassword");

        Assert.Equal(HttpStatusCode.OK, existingResponse.StatusCode);
        Assert.Equal(HttpStatusCode.OK, freshResponse.StatusCode);

        var existingErrors = ValidationErrors(await existingResponse.Content.ReadAsStringAsync());
        var freshErrors = ValidationErrors(await freshResponse.Content.ReadAsStringAsync());

        Assert.NotEmpty(freshErrors);
        Assert.Equal(freshErrors, existingErrors);
        Assert.DoesNotContain(existingErrors, e => e.Contains("taken", StringComparison.OrdinalIgnoreCase));
        Assert.Empty(mails.Sent);
    }

    [Fact]
    public async Task Register_Posts_Are_Rate_Limited_Per_Ip()
    {
        var mails = new CapturingEmailSender();
        using var factory = CreateFactory(mails, accountMailPermitLimit: 2);

        using var first = await PostRegisterAsync(factory, "reg-rl-1@identityserver.net", StrongPassword);
        using var second = await PostRegisterAsync(factory, "reg-rl-2@identityserver.net", StrongPassword);
        using var third = await PostRegisterAsync(factory, "reg-rl-3@identityserver.net", StrongPassword);

        Assert.Equal(HttpStatusCode.Redirect, first.StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, second.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, third.StatusCode);
        Assert.DoesNotContain(mails.Sent, m => m.Email == "reg-rl-3@identityserver.net");
    }

    private WebApplicationFactory<Program> CreateFactory(CapturingEmailSender mails, int accountMailPermitLimit = 1000)
        => _factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("IdentityServer:RateLimiting:AccountMail:PermitLimit", accountMailPermitLimit.ToString());
            b.ConfigureTestServices(s => s.AddSingleton<IEmailSender>(mails));
        });

    private static async Task<HttpResponseMessage> PostRegisterAsync(WebApplicationFactory<Program> factory, string email, string password)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            BaseAddress = new Uri("https://localhost")
        });

        // The GET is never rate limited, only the POST.
        var token = await GetAntiforgeryTokenAsync(client, RegisterPath);

        return await client.PostAsync(RegisterPath, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Input.Email"] = email,
            ["Input.GivenName"] = "---",
            ["Input.FamilyName"] = "---",
            ["Input.Company"] = "---",
            ["Input.PromotionCode"] = "---",
            ["Input.Password"] = password,
            ["Input.ConfirmPassword"] = password,
            ["__RequestVerificationToken"] = token
        }));
    }

    private static async Task SeedUserAsync(WebApplicationFactory<Program> factory, string email, bool emailConfirmed)
    {
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<IUserDbContext>();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<ApplicationUser>>();

        if (await userDb.FindByNameAsync(email.ToUpperInvariant(), CancellationToken.None) is not null ||
            await userDb.FindByNameAsync(email, CancellationToken.None) is not null)
        {
            return;
        }

        var user = new ApplicationUser
        {
            UserName = email,
            Email = email,
            EmailConfirmed = emailConfirmed,
            SecurityStamp = Guid.NewGuid().ToString()
        };
        user.PasswordHash = hasher.HashPassword(user, ExistingPassword);

        var result = await userDb.CreateAsync(user, CancellationToken.None);
        Assert.True(result.Succeeded);
    }

    private static string NormalizeLocation(HttpResponseMessage response, string email)
        => Uri.UnescapeDataString(response.Headers.Location!.ToString()).Replace(email, "{email}");

    private static string[] ValidationErrors(string html)
        => Regex.Matches(html, "<li>(.*?)</li>", RegexOptions.Singleline)
                .Select(m => WebUtility.HtmlDecode(m.Groups[1].Value).Trim())
                .Where(s => s.Length > 0)
                .ToArray();

    private static async Task<string> GetAntiforgeryTokenAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path);
        Assert.True(response.IsSuccessStatusCode, $"GET {path} returned {(int)response.StatusCode}");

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
