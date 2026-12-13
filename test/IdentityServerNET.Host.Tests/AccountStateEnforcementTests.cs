using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Claims;
using System.Text.RegularExpressions;
using System.Threading;
using Duende.IdentityModel;
using IdentityServer4.Models;
using IdentityServer4.Services;
using IdentityServerNET.Abstractions.DbContext;
using IdentityServerNET.Models;
using IdentityServerNET.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace IdentityServerNET.Host.Tests;

/// <summary>
/// Security finding H5: locked-out users and users with a pending forced password change
/// (<see cref="ApplicationUser.MustChangePassword"/>) must not obtain tokens, and the realm guard
/// applies to every interactive sign-in path.
/// </summary>
[Collection(HostTestCollection.Name)]
public class AccountStateEnforcementTests
{
    private const string LoginPath = "/Account/LoginPassword";
    private const string IdentifierPath = "/Account/Login";
    private const string ChangePasswordRequiredPath = "/Identity/Account/ChangePasswordRequired";
    private const string Password = "Passw0rd!";
    private const string NewPassword = "N3wPassw0rd!x";

    private readonly HostApplicationFactory _factory;

    public AccountStateEnforcementTests(HostApplicationFactory factory) => _factory = factory;

    // -----------------------------------------------------------------------------------------
    // ProfileService.IsActiveAsync
    // -----------------------------------------------------------------------------------------

    [Fact]
    public async Task IsActive_Is_True_For_Regular_User()
    {
        var user = await SeedUserAsync("h5-active@identityserver.net");

        Assert.True(await IsActiveAsync(user));
    }

    [Fact]
    public async Task IsActive_Is_False_For_Locked_Out_User()
    {
        var user = await SeedUserAsync("h5-locked@identityserver.net");

        using (var scope = _factory.Services.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var stored = await userManager.FindByIdAsync(user.Id);
            Assert.NotNull(stored);
            await userManager.SetLockoutEnabledAsync(stored!, true);
            var lockResult = await userManager.SetLockoutEndDateAsync(stored!, DateTimeOffset.UtcNow.AddDays(1));
            Assert.True(lockResult.Succeeded);
        }

        Assert.False(await IsActiveAsync(user));
    }

    [Fact]
    public async Task IsActive_Is_True_When_Lockout_Has_Expired()
    {
        var user = await SeedUserAsync("h5-lock-expired@identityserver.net");

        using (var scope = _factory.Services.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var stored = await userManager.FindByIdAsync(user.Id);
            await userManager.SetLockoutEnabledAsync(stored!, true);
            await userManager.SetLockoutEndDateAsync(stored!, DateTimeOffset.UtcNow.AddMinutes(-1));
        }

        Assert.True(await IsActiveAsync(user));
    }

    [Fact]
    public async Task IsActive_Is_False_For_User_With_Pending_Password_Change()
    {
        var user = await SeedUserAsync("h5-mustchange-isactive@identityserver.net", mustChangePassword: true);

        Assert.False(await IsActiveAsync(user));
    }

    // -----------------------------------------------------------------------------------------
    // MustChangePasswordMiddleware in front of the authorize endpoint
    // -----------------------------------------------------------------------------------------

    [Fact]
    public async Task MustChangePassword_User_Is_Sent_To_Change_Password_Before_Authorize_Callback()
    {
        const string userName = "h5-mustchange-flow@identityserver.net";
        await SeedUserAsync(userName, mustChangePassword: true);

        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, BaseAddress = new Uri("https://localhost") });

        // Log in with the one-time password (the login itself is allowed) ...
        await LoginAsync(client, userName, Password);

        // ... but the authorize endpoint (initial request and callback) is gated.
        const string callbackUrl = "/connect/authorize/callback?client_id=h5-client&response_type=code&state=xyz";
        foreach (var url in new[] { callbackUrl, "/connect/authorize?client_id=h5-client&response_type=code" })
        {
            using var gated = await client.GetAsync(url);
            Assert.Equal(HttpStatusCode.Redirect, gated.StatusCode);
            var location = gated.Headers.Location!.OriginalString;
            Assert.StartsWith(ChangePasswordRequiredPath + "?ReturnUrl=", location);
            Assert.Equal(url, Uri.UnescapeDataString(location.Substring(location.IndexOf('=') + 1)));
        }

        // Discovery stays reachable (not an interactive endpoint).
        using (var discovery = await client.GetAsync("/.well-known/openid-configuration"))
        {
            Assert.Equal(HttpStatusCode.OK, discovery.StatusCode);
        }

        // Change the password - the user is sent back to the original authorize callback.
        var changeUrl = $"{ChangePasswordRequiredPath}?ReturnUrl={Uri.EscapeDataString(callbackUrl)}";
        var token = await GetAntiforgeryTokenAsync(client, changeUrl);
        using (var changed = await client.PostAsync(changeUrl, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Input.OldPassword"] = Password,
            ["Input.NewPassword"] = NewPassword,
            ["Input.ConfirmPassword"] = NewPassword,
            ["__RequestVerificationToken"] = token
        })))
        {
            Assert.Equal(HttpStatusCode.Redirect, changed.StatusCode);
            Assert.Equal(callbackUrl, changed.Headers.Location!.OriginalString);
        }

        // Afterwards the gate is open (IdentityServer itself handles the request).
        using (var afterChange = await client.GetAsync(callbackUrl))
        {
            var location = afterChange.Headers.Location?.OriginalString ?? "";
            Assert.DoesNotContain(ChangePasswordRequiredPath, location);
        }

        using var scope = _factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var stored = await userManager.FindByNameAsync(userName);
        Assert.False(stored!.MustChangePassword);
        Assert.True(await IsActiveAsync(stored));
    }

    [Fact]
    public async Task Regular_User_Is_Not_Gated_On_Authorize_Endpoint()
    {
        const string userName = "h5-regular-authorize@identityserver.net";
        await SeedUserAsync(userName);

        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, BaseAddress = new Uri("https://localhost") });
        await LoginAsync(client, userName, Password);

        using var response = await client.GetAsync("/connect/authorize?client_id=h5-client&response_type=code");
        var location = response.Headers.Location?.OriginalString ?? "";
        Assert.DoesNotContain(ChangePasswordRequiredPath, location);
    }

    // -----------------------------------------------------------------------------------------
    // RealmLoginGuard (shared by password, passkey, 2FA and recovery-code sign-in)
    // -----------------------------------------------------------------------------------------

    [Theory]
    [InlineData("alice@acme.com", "app@acme", true)]      // own realm
    [InlineData("bob@other.com", "app@acme", false)]      // foreign domain, realm client
    [InlineData("bob@other.com", "global-app", true)]     // global client
    [InlineData("no-at-sign", "app@acme", false)]         // no e-mail domain at all
    public async Task RealmLoginGuard_Applies_Realm_Rule(string email, string clientId, bool expected)
    {
        var user = new ApplicationUser { UserName = email, Email = email.Contains('@') ? email : null };
        var client = new Client { ClientId = clientId };

        Assert.Equal(expected, await RealmLoginGuard.IsUserAllowedForClientAsync(new FakeRealmDb(), user, client));
    }

    [Fact]
    public async Task RealmLoginGuard_Allows_Everything_Without_Realm_Store_Or_Client()
    {
        var user = new ApplicationUser { UserName = "bob@other.com", Email = "bob@other.com" };

        Assert.True(await RealmLoginGuard.IsUserAllowedForClientAsync(null, user, new Client { ClientId = "app@acme" }));
        Assert.True(await RealmLoginGuard.IsUserAllowedForClientAsync(new FakeRealmDb(), user, null));
    }

    // -----------------------------------------------------------------------------------------
    // Helpers
    // -----------------------------------------------------------------------------------------

    private async Task<bool> IsActiveAsync(ApplicationUser user)
    {
        using var scope = _factory.Services.CreateScope();
        var profileService = scope.ServiceProvider.GetRequiredService<IProfileService>();

        var principal = new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim(JwtClaimTypes.Subject, user.Id),
            new Claim(ClaimTypes.NameIdentifier, user.Id)
        }, "test"));

        var context = new IsActiveContext(principal, new Client { ClientId = "h5-client" }, "test");
        await profileService.IsActiveAsync(context);
        return context.IsActive;
    }

    private async Task<ApplicationUser> SeedUserAsync(string userName, bool mustChangePassword = false)
    {
        using var scope = _factory.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var userDb = sp.GetRequiredService<IUserDbContext>();
        var passwordHasher = sp.GetRequiredService<IPasswordHasher<ApplicationUser>>();

        var existing = await userDb.FindByNameAsync(userName, CancellationToken.None);
        if (existing is not null)
        {
            await userDb.DeleteAsync(existing, CancellationToken.None);
        }

        var user = new ApplicationUser
        {
            UserName = userName,
            Email = userName,
            EmailConfirmed = true,
            SecurityStamp = Guid.NewGuid().ToString(),
            MustChangePassword = mustChangePassword
        };
        user.PasswordHash = passwordHasher.HashPassword(user, Password);

        var result = await userDb.CreateAsync(user, CancellationToken.None);
        Assert.True(result.Succeeded,
            "Seeding the test user failed: " + string.Join("; ", result.Errors.Select(e => $"{e.Code}:{e.Description}")));

        var stored = await userDb.FindByNameAsync(userName, CancellationToken.None);
        Assert.NotNull(stored);
        return stored!;
    }

    private static async Task LoginAsync(HttpClient client, string userName, string password)
    {
        var identifierToken = await GetAntiforgeryTokenAsync(client, IdentifierPath);
        using (var identifier = await client.PostAsync(IdentifierPath, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Username"] = userName,
            ["button"] = "identify",
            ["__RequestVerificationToken"] = identifierToken
        })))
        {
            Assert.Equal(HttpStatusCode.Redirect, identifier.StatusCode);
        }

        var passwordToken = await GetAntiforgeryTokenAsync(client, LoginPath);
        using var login = await client.PostAsync(LoginPath, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Username"] = userName,
            ["Password"] = password,
            ["button"] = "login",
            ["__RequestVerificationToken"] = passwordToken
        }));

        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        Assert.Contains(
            login.Headers.TryGetValues("Set-Cookie", out var cookies) ? cookies : Enumerable.Empty<string>(),
            c => c.StartsWith(".AspNetCore.Identity.Application", StringComparison.OrdinalIgnoreCase));
    }

    private static async Task<string> GetAntiforgeryTokenAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path);
        response.EnsureSuccessStatusCode();

        var html = await response.Content.ReadAsStringAsync();
        var match = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"", RegexOptions.Singleline);
        Assert.True(match.Success, $"Could not locate the antiforgery token on {path}.");
        return match.Groups[1].Value;
    }

    private sealed class FakeRealmDb : IRealmDbContext
    {
        public Task<RealmModel?> FindByDomainAsync(string domain, CancellationToken cancellationToken)
            => Task.FromResult(domain == "acme.com" ? new RealmModel { Name = "acme" } : null);

        public Task<RealmModel?> FindByNameAsync(string realmName, CancellationToken cancellationToken)
            => Task.FromResult(realmName == "acme" ? new RealmModel { Name = "acme" } : null);

        public Task<IEnumerable<RealmModel>> GetAllAsync(CancellationToken cancellationToken)
            => Task.FromResult<IEnumerable<RealmModel>>(new[] { new RealmModel { Name = "acme" } });

        public Task CreateAsync(RealmModel realm, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task UpdateAsync(RealmModel realm, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task DeleteAsync(RealmModel realm, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
