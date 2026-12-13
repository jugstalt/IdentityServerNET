using System.Net;
using System.Reflection;
using System.Text.RegularExpressions;
using IdentityServerNET;
using IdentityServerNET.Abstractions.DbContext;
using IdentityServerNET.Abstractions.Security;
using IdentityServerNET.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace IdentityServerNET.Host.Tests;

/// <summary>
/// Finding H1 (CSRF via state-changing GET handlers in the admin area): every admin action that
/// changes data must be a POST handler (Razor Pages validate the antiforgery token on POST
/// automatically). A crafted link (top-level GET navigation, which still carries the SameSite=Lax
/// auth cookie) to one of the former <c>OnGet…</c> handlers must not change anything.
/// </summary>
[Collection(HostTestCollection.Name)]
public class AdminCsrfTests
{
    private const string Password = "Passw0rd!";

    // Named GET handlers in the admin area that are known to be read-only / side-effect free.
    // Anything else named OnGet<Handler> is treated as a regression.
    private static readonly HashSet<string> ReadOnlyNamedGetHandlers = new()
    {
        "IdentityServer.Areas.Admin.Pages.DataTransfer.IndexModel.OnGetExportAsync",   // file download
        "IdentityServer.Areas.Admin.Pages.Resources.EditApi.ScopesModel.OnGetCancel",  // plain redirect
    };

    private readonly HostApplicationFactory _factory;

    public AdminCsrfTests(HostApplicationFactory factory) => _factory = factory;

    [Fact]
    public void AdminPages_HaveNoNamedGetHandlers_ExceptKnownReadOnlyOnes()
    {
        var offenders = typeof(Program).Assembly.GetTypes()
            .Where(t => typeof(PageModel).IsAssignableFrom(t)
                        && t.Namespace?.StartsWith("IdentityServer.Areas.Admin.Pages", StringComparison.Ordinal) == true)
            .SelectMany(t => t.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly))
            .Where(m => m.Name.StartsWith("OnGet", StringComparison.Ordinal)
                        && m.Name != "OnGet" && m.Name != "OnGetAsync")
            .Select(m => $"{m.DeclaringType!.FullName}.{m.Name}")
            .Where(name => !ReadOnlyNamedGetHandlers.Contains(name))
            .ToList();

        Assert.True(offenders.Count == 0,
            "State-changing admin handlers must be POST (CSRF): " + string.Join(", ", offenders));
    }

    [Fact]
    public async Task BotDetection_ClearIp_ViaGet_ChangesNothing_PostRequiresAntiforgery()
    {
        var botDetection = _factory.Services.GetRequiredService<ILoginBotDetection>();
        var ip = $"198.51.100.{Random.Shared.Next(1, 254)}";
        await botDetection.AddSuspiciousIpAsync(ip);

        var client = await LoginAsAdminAsync($"csrf-admin-bot-{Guid.NewGuid():N}@identityserver.net");
        var url = $"/Admin/BotDetection?handler=ClearIp&key={Uri.EscapeDataString(ip)}";

        // Crafted link: top-level GET to the former handler.
        using (var get = await client.GetAsync(url))
        {
            Assert.True(get.StatusCode is HttpStatusCode.OK or HttpStatusCode.Redirect, $"GET returned {get.StatusCode}");
        }
        Assert.True((await botDetection.GetSuspiciousIpsAsync()).Any(e => e.Key == ip), "GET must not clear the IP");

        // Cross-site form POST without a valid antiforgery token.
        using (var post = await client.PostAsync(url, new FormUrlEncodedContent(new Dictionary<string, string>())))
        {
            Assert.Equal(HttpStatusCode.BadRequest, post.StatusCode);
        }
        Assert.True((await botDetection.GetSuspiciousIpsAsync()).Any(e => e.Key == ip), "POST without antiforgery token must not clear the IP");

        // Legitimate UI: POST with the page's token.
        var token = await GetAntiforgeryTokenAsync(client, "/Admin/BotDetection");
        using (var post = await client.PostAsync(url, Form(token)))
        {
            Assert.Equal(HttpStatusCode.Redirect, post.StatusCode);
        }
        Assert.False((await botDetection.GetSuspiciousIpsAsync()).Any(e => e.Key == ip), "POST with antiforgery token must clear the IP");
    }

    [Fact]
    public async Task UserRoles_RemoveRole_ViaGet_ChangesNothing_PostWithTokenWorks()
    {
        const string victimRole = "csrf-test-role";
        var victim = await SeedConfirmedUserAsync($"csrf-victim-{Guid.NewGuid():N}@identityserver.net", Password);
        await AddRoleAsync(victim, victimRole);

        var client = await LoginAsAdminAsync($"csrf-admin-roles-{Guid.NewGuid():N}@identityserver.net");
        var url = $"/Admin/Users/EditUser/UserRoles?handler=Remove&id={Uri.EscapeDataString(victim.Id)}&roleName={victimRole}";

        using (var get = await client.GetAsync(url))
        {
            Assert.True(get.StatusCode is HttpStatusCode.OK or HttpStatusCode.Redirect, $"GET returned {get.StatusCode}");
        }
        Assert.Contains(victimRole, await GetRolesAsync(victim.Id));

        using (var post = await client.PostAsync(url, new FormUrlEncodedContent(new Dictionary<string, string>())))
        {
            Assert.Equal(HttpStatusCode.BadRequest, post.StatusCode);
        }
        Assert.Contains(victimRole, await GetRolesAsync(victim.Id));

        var token = await GetAntiforgeryTokenAsync(client, $"/Admin/Users/EditUser/UserRoles?id={Uri.EscapeDataString(victim.Id)}");
        using (var post = await client.PostAsync(url, Form(token)))
        {
            Assert.Equal(HttpStatusCode.Redirect, post.StatusCode);
        }
        Assert.DoesNotContain(victimRole, await GetRolesAsync(victim.Id));
    }

    #region Helpers

    private static FormUrlEncodedContent Form(string token) =>
        new(new Dictionary<string, string> { ["__RequestVerificationToken"] = token });

    private async Task<HttpClient> LoginAsAdminAsync(string userName)
    {
        var admin = await SeedConfirmedUserAsync(userName, Password);
        await AddRoleAsync(admin, KnownRoles.UserAdministrator);
        await AddRoleAsync(admin, KnownRoles.RoleAdministrator);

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

    private async Task<IEnumerable<string>> GetRolesAsync(string userId)
    {
        using var scope = _factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<IUserDbContext>();
        var user = await userDb.FindByIdAsync(userId, CancellationToken.None);
        return user?.Roles ?? Enumerable.Empty<string>();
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
