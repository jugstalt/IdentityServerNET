using System.Net;
using System.Text.RegularExpressions;
using IdentityServerNET.Abstractions.DbContext;
using IdentityServerNET.Extensions;
using IdentityServerNET.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace IdentityServerNET.Host.Tests;

/// <summary>
/// The admin security check (summary on the admin start page and the Security Check page) shows
/// server-wide configuration and is visible to system administrators only.
/// </summary>
[Collection(HostTestCollection.Name)]
public class SecurityCheckPageTests
{
    private const string Password = "Passw0rd!";

    private readonly HostApplicationFactory _factory;

    public SecurityCheckPageTests(HostApplicationFactory factory) => _factory = factory;

    [Fact]
    public async Task System_Administrator_Sees_The_Security_Check()
    {
        var client = await LoginAsync($"sysadmin-{Guid.NewGuid():N}@example.com", KnownRoles.UserAdministrator);

        using var page = await client.GetAsync("/Admin/SecurityCheck");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);

        var html = await page.Content.ReadAsStringAsync();
        Assert.Contains("data-check-id=\"mode\"", html);
        Assert.Contains("data-check-id=\"trusted-proxies\"", html);

        using var start = await client.GetAsync("/Admin");
        Assert.Equal(HttpStatusCode.OK, start.StatusCode);
        Assert.Contains("/Admin/SecurityCheck", await start.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Realm_Administrator_Does_Not_See_The_Security_Check()
    {
        var client = await LoginAsync($"realmadmin-{Guid.NewGuid():N}@example.com", $"{KnownRoles.UserAdministrator}@some-realm");

        using var page = await client.GetAsync("/Admin/SecurityCheck");
        Assert.NotEqual(HttpStatusCode.OK, page.StatusCode);
    }

    [Theory]
    [InlineData(new[] { KnownRoles.UserAdministrator }, true)]
    [InlineData(new[] { KnownRoles.RealmAdministrator }, true)]
    [InlineData(new[] { KnownRoles.UserAdministrator + "@realm1", KnownRoles.ClientAdministrator + "@realm1" }, false)]
    [InlineData(new string[0], false)]
    public void IsSystemAdministrator_Requires_A_Global_Admin_Role(string[] roles, bool expected)
        => Assert.Equal(expected, new ApplicationUser { UserName = "u", Roles = roles }.IsSystemAdministrator());

    #region Helpers

    private async Task<HttpClient> LoginAsync(string userName, params string[] roles)
    {
        var user = await SeedConfirmedUserAsync(userName, Password);
        foreach (var role in roles)
        {
            await AddRoleAsync(user, role);
        }

        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, BaseAddress = new Uri("https://localhost") });

        var token = await GetAntiforgeryTokenAsync(client, "/Account/Login");
        using (var r = await client.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Username"] = userName,
            ["button"] = "identify",
            ["__RequestVerificationToken"] = token
        })))
        {
            Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        }

        token = await GetAntiforgeryTokenAsync(client, "/Account/LoginPassword");
        using (var r = await client.PostAsync("/Account/LoginPassword", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Username"] = userName,
            ["Password"] = Password,
            ["button"] = "login",
            ["__RequestVerificationToken"] = token
        })))
        {
            Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        }

        return client;
    }

    private async Task<ApplicationUser> SeedConfirmedUserAsync(string userName, string password)
    {
        using var scope = _factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<IUserDbContext>();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<ApplicationUser>>();

        var user = new ApplicationUser
        {
            UserName = userName,
            Email = userName,
            EmailConfirmed = true,
            SecurityStamp = Guid.NewGuid().ToString()
        };
        user.PasswordHash = hasher.HashPassword(user, password);

        var result = await userDb.CreateAsync(user, CancellationToken.None);
        Assert.True(result.Succeeded, string.Join("; ", result.Errors.Select(e => e.Description)));

        return (await userDb.FindByNameAsync(userName.ToUpperInvariant(), CancellationToken.None))
            ?? (await userDb.FindByNameAsync(userName, CancellationToken.None))!;
    }

    private async Task AddRoleAsync(ApplicationUser user, string roleName)
    {
        using var scope = _factory.Services.CreateScope();
        var userDb = (IUserRoleDbContext)scope.ServiceProvider.GetRequiredService<IUserDbContext>();
        await userDb.AddToRoleAsync(user, roleName, CancellationToken.None);
    }

    private static async Task<string> GetAntiforgeryTokenAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path);
        response.EnsureSuccessStatusCode();

        var html = await response.Content.ReadAsStringAsync();
        var match = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"", RegexOptions.Singleline);

        Assert.True(match.Success, $"No antiforgery token on {path}");
        return match.Groups[1].Value;
    }

    #endregion
}
