using System.Net;
using System.Text.RegularExpressions;
using IdentityServerNET.Abstractions.DbContext;
using IdentityServerNET.Models;
using IdentityServerNET.Models.IdentityServerWrappers;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace IdentityServerNET.Host.Tests;

/// <summary>
/// Security finding H2: the admin "Collections" page of a client rendered the stored collection
/// values (RedirectUris, AllowedCorsOrigins, ...) with <c>@Html.Raw</c> inside a <c>&lt;textarea&gt;</c>.
/// A (realm) client admin could store <c>&lt;/textarea&gt;&lt;script&gt;...</c>, which then ran in the
/// session of every admin (incl. the system admin) opening that client.
///
/// These tests boot the real host, sign in as a client administrator and verify that
/// <list type="bullet">
///   <item>a stored markup value is rendered HTML-encoded (cannot break out of the textarea),</item>
///   <item>the POST handler rejects invalid redirect URIs / markup server-side,</item>
///   <item>the POST handler only writes the collections the page offers (no AllowedScopes bypass).</item>
/// </list>
/// </summary>
[Collection(HostTestCollection.Name)]
public class AdminCollectionsXssTests
{
    private const string LoginPath = "/Account/Login";
    private const string LoginPasswordPath = "/Account/LoginPassword";
    private const string CollectionsPath = "/Admin/Clients/EditClient/Collections";
    private const string Password = "Passw0rd!";

    private const string XssPayload = "</textarea><script>alert('xss')</script>";

    private readonly HostApplicationFactory _factory;

    public AdminCollectionsXssTests(HostApplicationFactory factory) => _factory = factory;

    [Fact]
    public async Task StoredMarkupInRedirectUris_IsRenderedEncoded()
    {
        var clientId = $"xss-client-{Guid.NewGuid():N}";
        await SeedClientAsync(clientId, redirectUris: new[] { "https://app.example.com/cb", XssPayload });

        var http = await SignInAsClientAdminAsync();

        using var response = await http.GetAsync($"{CollectionsPath}?id={clientId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();

        // The page really shows the client's RedirectUris ...
        Assert.Contains("https://app.example.com/cb", html);
        // ... but the payload can no longer break out of the textarea:
        Assert.DoesNotContain(XssPayload, html);
        Assert.DoesNotContain("<script>alert(", html);
        Assert.Contains("&lt;/textarea&gt;&lt;script&gt;", html);
    }

    [Theory]
    [InlineData("RedirectUris", "javascript:alert(1)")]
    [InlineData("RedirectUris", "not-a-uri")]
    [InlineData("RedirectUris", XssPayload)]
    [InlineData("PostLogoutRedirectUris", "data:text/html,<script>alert(1)</script>")]
    [InlineData("AllowedCorsOrigins", "javascript:alert(1)")]
    [InlineData("IdentityProviderRestrictions", "<img src=x onerror=alert(1)>")]
    public async Task Post_RejectsInvalidValues(string propertyName, string value)
    {
        var clientId = $"xss-client-{Guid.NewGuid():N}";
        await SeedClientAsync(clientId, redirectUris: new[] { "https://app.example.com/cb" });

        var http = await SignInAsClientAdminAsync();
        using var response = await PostCollectionAsync(http, clientId, propertyName, value);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);

        var client = await FindClientAsync(clientId);
        var stored = (IEnumerable<string>?)typeof(ClientModel).GetProperty(propertyName)!.GetValue(client)
                     ?? Enumerable.Empty<string>();
        Assert.DoesNotContain(value, stored);
    }

    [Fact]
    public async Task Post_AcceptsValidRedirectUris()
    {
        var clientId = $"xss-client-{Guid.NewGuid():N}";
        await SeedClientAsync(clientId, redirectUris: new[] { "https://app.example.com/cb" });

        var http = await SignInAsClientAdminAsync();
        using var response = await PostCollectionAsync(http, clientId, "RedirectUris",
            "https://app.example.com/signin-oidc\nhttp://localhost:5000/cb\ncom.example.app:/oauth2redirect");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);

        var client = await FindClientAsync(clientId);
        Assert.Equal(
            new[] { "https://app.example.com/signin-oidc", "http://localhost:5000/cb", "com.example.app:/oauth2redirect" },
            client!.RedirectUris);
    }

    [Theory]
    [InlineData("AllowedScopes")]      // has its own, realm-aware page
    [InlineData("AllowedGrantTypes")]  // has its own page
    [InlineData("ClientId")]           // not a collection at all
    public async Task Post_CannotWritePropertiesNotOfferedOnThePage(string propertyName)
    {
        var clientId = $"xss-client-{Guid.NewGuid():N}";
        await SeedClientAsync(clientId, redirectUris: new[] { "https://app.example.com/cb" });

        var http = await SignInAsClientAdminAsync();
        using var response = await PostCollectionAsync(http, clientId, propertyName, "secrets-vault.foreign-locker@other-realm");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);

        var client = await FindClientAsync(clientId);
        Assert.NotNull(client);
        Assert.Equal(clientId, client!.ClientId);
        Assert.DoesNotContain("secrets-vault.foreign-locker@other-realm", client.AllowedScopes ?? Array.Empty<string>());
        Assert.DoesNotContain("secrets-vault.foreign-locker@other-realm", client.AllowedGrantTypes ?? Array.Empty<string>());
    }

    #region Helpers

    private async Task<HttpResponseMessage> PostCollectionAsync(HttpClient http, string clientId, string propertyName, string value)
    {
        var token = await GetAntiforgeryTokenAsync(http, $"{CollectionsPath}?id={clientId}");

        return await http.PostAsync($"{CollectionsPath}?id={clientId}", new FormUrlEncodedContent(
            new Dictionary<string, string>
            {
                ["Input.ClientId"] = clientId,
                ["Input.PropertyName"] = propertyName,
                ["Input.PropertyValue"] = value,
                ["__RequestVerificationToken"] = token
            }));
    }

    private async Task SeedClientAsync(string clientId, string[] redirectUris)
    {
        using var scope = _factory.Services.CreateScope();
        var clientDb = (IClientDbContextModify)scope.ServiceProvider.GetRequiredService<IClientDbContext>();

        await clientDb.AddClientAsync(new ClientModel
        {
            ClientId = clientId,
            ClientName = clientId,
            RedirectUris = redirectUris,
            AllowedScopes = new[] { "openid" },
            AllowedGrantTypes = new[] { "authorization_code" }
        });
    }

    private async Task<ClientModel?> FindClientAsync(string clientId)
    {
        using var scope = _factory.Services.CreateScope();
        var clientDb = scope.ServiceProvider.GetRequiredService<IClientDbContext>();
        return await clientDb.FindClientByIdAsync(clientId);
    }

    /// <summary>
    /// Seeds a user holding the global client-administrator role (system scope: the test host
    /// resolves no realm for "localhost") and signs it in through the real two-step login.
    /// </summary>
    private async Task<HttpClient> SignInAsClientAdminAsync()
    {
        const string userName = "xss-client-admin@identityserver.net";

        using (var scope = _factory.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            var userDb = sp.GetRequiredService<IUserDbContext>();
            var passwordHasher = sp.GetRequiredService<IPasswordHasher<ApplicationUser>>();

            if (await userDb.FindByNameAsync(userName, CancellationToken.None) is null)
            {
                var user = new ApplicationUser
                {
                    UserName = userName,
                    Email = userName,
                    EmailConfirmed = true,
                    SecurityStamp = Guid.NewGuid().ToString(),
                    Roles = new List<string> { "identityserver-client-administrator" }
                };
                user.PasswordHash = passwordHasher.HashPassword(user, Password);

                var result = await userDb.CreateAsync(user, CancellationToken.None);
                Assert.True(result.Succeeded, string.Join("; ", result.Errors.Select(e => e.Description)));
            }
        }

        var http = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, BaseAddress = new Uri("https://localhost") });

        var identifierToken = await GetAntiforgeryTokenAsync(http, LoginPath);
        using (var r = await http.PostAsync(LoginPath, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Username"] = userName,
            ["button"] = "identify",
            ["__RequestVerificationToken"] = identifierToken
        })))
        {
            Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        }

        var passwordToken = await GetAntiforgeryTokenAsync(http, LoginPasswordPath);
        using (var r = await http.PostAsync(LoginPasswordPath, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Username"] = userName,
            ["Password"] = Password,
            ["button"] = "login",
            ["__RequestVerificationToken"] = passwordToken
        })))
        {
            Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        }

        return http;
    }

    private static async Task<string> GetAntiforgeryTokenAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var html = await response.Content.ReadAsStringAsync();
        var match = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"", RegexOptions.Singleline);

        Assert.True(match.Success, $"Could not locate the antiforgery token on {path}.");
        return match.Groups[1].Value;
    }

    #endregion
}
