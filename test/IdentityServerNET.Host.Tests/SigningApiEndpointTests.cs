using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using IdentityServerNET.Abstractions.DbContext;
using IdentityServerNET.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace IdentityServerNET.Host.Tests;

/// <summary>
/// End-to-end tests for security finding C1 against the real host: a logged-in user without the
/// global signing-administrator role must no longer be able to mint tokens via <c>POST /api/signing</c>;
/// a signing administrator still can, but not with reserved protocol/authorization claims, not
/// with an unbounded lifetime and never with an issuer taken from <c>X-Forwarded-For</c>.
/// </summary>
[Collection(HostTestCollection.Name)]
public class SigningApiEndpointTests
{
    private const string LoginPath = "/Account/Login";
    private const string LoginPasswordPath = "/Account/LoginPassword";
    private const string SigningApiPath = "/api/signing";
    private const string AdminSigningPagePath = "/Admin/Signing";
    private const string Password = "Passw0rd!";

    private readonly HostApplicationFactory _factory;

    public SigningApiEndpointTests(HostApplicationFactory factory) => _factory = factory;

    [Fact]
    public async Task Anonymous_Caller_Cannot_Sign()
    {
        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, BaseAddress = new Uri("https://localhost") });

        using var response = await client.PostAsync(SigningApiPath, Form(("hash", "abc")));

        Assert.NotEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain("\"token\"", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Logged_In_User_Without_Signing_Role_Cannot_Sign()
    {
        const string userName = "signing-plain-user@identityserver.net";
        await SeedConfirmedUserAsync(userName);
        var client = await LoginAsync(userName);

        // A valid, user-bound antiforgery token (the logout prompt renders a form for any logged-in
        // user), so the request is rejected by authorization - not merely by the CSRF filter.
        var antiforgeryToken = await GetAntiforgeryTokenAsync(client, "/Account/Logout");

        using var response = await client.PostAsync(SigningApiPath,
            Form(("hash", "abc"), ("__RequestVerificationToken", antiforgeryToken)));

        // Forbid is issued on both schemes: depending on which handler writes last the result is the
        // cookie's redirect to AccessDenied or the bearer handler's 403 - both are a denial.
        if (response.StatusCode == HttpStatusCode.Redirect)
        {
            Assert.Contains("AccessDenied", response.Headers.Location?.ToString() ?? "", StringComparison.OrdinalIgnoreCase);
        }
        else
        {
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
        Assert.DoesNotContain("\"token\"", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Signing_Administrator_Can_Sign_Payload_With_Real_Issuer()
    {
        var (client, antiforgeryToken) = await LoginSigningAdminAsync("signing-admin-ok@identityserver.net");

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{SigningApiPath}?lifetime=600")
        {
            Content = Form(("hash", "1234567890"), ("name", "doc1"), ("__RequestVerificationToken", antiforgeryToken))
        };
        request.Headers.Add("X-Forwarded-For", "https://evil.example");

        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.True(json.RootElement.GetProperty("success").GetBoolean(), json.RootElement.ToString());

        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(json.RootElement.GetProperty("token").GetString());
        Assert.DoesNotContain("evil", jwt.Issuer);
        Assert.Contains(jwt.Claims, c => c.Type == "hash" && c.Value == "1234567890");
        Assert.DoesNotContain(jwt.Claims, c => c.Type == "__RequestVerificationToken");
        Assert.InRange((jwt.ValidTo - jwt.ValidFrom).TotalSeconds, 1, 600);
    }

    [Theory]
    [InlineData("aud", "secrets-vault")]
    [InlineData("scope", "secrets-vault.my-locker")]
    [InlineData("sub", "1")]
    [InlineData("role", "identityserver-secretsvault-administrator")]
    [InlineData("client_id", "some-client")]
    [InlineData("exp", "4102444800")]
    public async Task Signing_Administrator_Cannot_Sign_Reserved_Claims(string claim, string value)
    {
        var (client, antiforgeryToken) = await LoginSigningAdminAsync("signing-admin-reserved@identityserver.net");

        using var response = await client.PostAsync(SigningApiPath,
            Form(("hash", "abc"), (claim, value), ("__RequestVerificationToken", antiforgeryToken)));

        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.False(json.RootElement.GetProperty("success").GetBoolean());
        Assert.False(json.RootElement.TryGetProperty("token", out _));
    }

    [Fact]
    public async Task Signing_Administrator_Cannot_Exceed_Max_Lifetime()
    {
        var (client, antiforgeryToken) = await LoginSigningAdminAsync("signing-admin-lifetime@identityserver.net");

        using var response = await client.PostAsync($"{SigningApiPath}?lifetime=315360000",
            Form(("hash", "abc"), ("__RequestVerificationToken", antiforgeryToken)));

        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.False(json.RootElement.GetProperty("success").GetBoolean());
    }

    #region Helpers

    private static FormUrlEncodedContent Form(params (string Key, string Value)[] fields)
        => new(fields.Select(f => new KeyValuePair<string, string>(f.Key, f.Value)));

    private async Task<(HttpClient Client, string AntiforgeryToken)> LoginSigningAdminAsync(string userName)
    {
        // The Admin area root additionally requires "admin-policy" (any user/role/resource/client
        // admin role), so the user also holds a global user-administrator role to reach the page.
        await SeedConfirmedUserAsync(userName, KnownRoles.SigningAdministrator, KnownRoles.UserAdministrator);
        var client = await LoginAsync(userName);

        // An antiforgery token bound to the authenticated user, taken from the Admin signing page
        // (which itself requires the signing-administrator role).
        var token = await GetAntiforgeryTokenAsync(client, AdminSigningPagePath);
        return (client, token);
    }

    private async Task<HttpClient> LoginAsync(string userName)
    {
        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, BaseAddress = new Uri("https://localhost") });

        var identifierToken = await GetAntiforgeryTokenAsync(client, LoginPath);
        using (var identify = await client.PostAsync(LoginPath, Form(
                   ("Username", userName), ("button", "identify"), ("__RequestVerificationToken", identifierToken))))
        {
            Assert.Equal(HttpStatusCode.Redirect, identify.StatusCode);
        }

        var passwordToken = await GetAntiforgeryTokenAsync(client, LoginPasswordPath);
        using (var login = await client.PostAsync(LoginPasswordPath, Form(
                   ("Username", userName), ("Password", Password), ("button", "login"), ("__RequestVerificationToken", passwordToken))))
        {
            Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        }

        return client;
    }

    private async Task SeedConfirmedUserAsync(string userName, params string[] roles)
    {
        using var scope = _factory.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var userDb = sp.GetRequiredService<IUserDbContext>();
        var passwordHasher = sp.GetRequiredService<IPasswordHasher<ApplicationUser>>();

        if (await userDb.FindByNameAsync(userName, CancellationToken.None) is not null)
        {
            return;
        }

        var user = new ApplicationUser
        {
            UserName = userName,
            Email = userName,
            EmailConfirmed = true,
            SecurityStamp = Guid.NewGuid().ToString(),
            Roles = roles
        };
        user.PasswordHash = passwordHasher.HashPassword(user, Password);

        var result = await userDb.CreateAsync(user, CancellationToken.None);
        Assert.True(result.Succeeded, string.Join("; ", result.Errors.Select(e => $"{e.Code}:{e.Description}")));
    }

    private static async Task<string> GetAntiforgeryTokenAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path);
        Assert.True(response.IsSuccessStatusCode, $"GET {path} returned {(int)response.StatusCode} {response.Headers.Location}");

        var html = await response.Content.ReadAsStringAsync();
        var match = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"", RegexOptions.Singleline);
        Assert.True(match.Success, $"Could not locate the antiforgery token on {path}.");
        return match.Groups[1].Value;
    }

    #endregion
}
