using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Json;
using IdentityServer4.Models;
using IdentityServer4.Services;
using IdentityServerNET.Services.Signing;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Xunit;

namespace IdentityServerNET.Host.Tests;

/// <summary>
/// Security finding C1, bearer path: the host's own JWT bearer schemes (<c>Bearer-Signing</c>,
/// <c>Bearer-Secrets</c>) must only accept genuine access tokens (<c>typ=at+jwt</c> with
/// <c>client_id</c>), and the Signing API additionally requires the <c>signing-api</c> scope.
/// Custom tokens minted by the Signing API (<c>typ=custom+jwt</c>) – even ones carrying
/// <c>aud</c>/<c>scope</c>/<c>client_id</c> like the forgeries possible before the fix – are rejected.
///
/// The bearer handlers normally fetch metadata from <c>IdentityServer:PublicOrigin</c>, which is not
/// reachable in-memory; the test therefore pins their configuration to the host's own signing keys.
/// Tokens are signed with the host's real key material.
/// </summary>
[Collection(HostTestCollection.Name)]
public class BearerAccessTokenOnlyTests
{
    private const string Issuer = "https://localhost";

    private readonly HostApplicationFactory _factory;

    public BearerAccessTokenOnlyTests(HostApplicationFactory factory) => _factory = factory;

    [Fact]
    public async Task Signing_Api_Accepts_Genuine_Access_Token_With_Scope_And_Issues_Custom_Jwt()
    {
        var (factory, client) = await CreateHostAsync();
        using var _ = factory;

        var accessToken = await CreateAccessTokenAsync(factory, "signing-api", clientId: "signing-client", scopes: ["signing-api"]);

        using var response = await PostSigningAsync(client, accessToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.True(json.RootElement.GetProperty("success").GetBoolean(), json.RootElement.ToString());

        var signed = new JwtSecurityTokenHandler().ReadJwtToken(json.RootElement.GetProperty("token").GetString());
        Assert.Equal(CustomTokenService.CustomTokenJwtType, signed.Header.Typ);
    }

    [Fact]
    public async Task Signing_Api_Rejects_Access_Token_Without_Signing_Scope()
    {
        var (factory, client) = await CreateHostAsync();
        using var _ = factory;

        var accessToken = await CreateAccessTokenAsync(factory, "signing-api", clientId: "signing-client", scopes: ["other-api"]);

        using var response = await PostSigningAsync(client, accessToken);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Signing_Api_Rejects_Access_Token_Without_ClientId()
    {
        var (factory, client) = await CreateHostAsync();
        using var _ = factory;

        var accessToken = await CreateAccessTokenAsync(factory, "signing-api", clientId: null, scopes: ["signing-api"]);

        using var response = await PostSigningAsync(client, accessToken);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Signing_Api_Rejects_Forged_Custom_Token()
    {
        var (factory, client) = await CreateHostAsync();
        using var _ = factory;

        var forged = await CreateForgedCustomTokenAsync(factory, "signing-api", "signing-api");

        using var response = await PostSigningAsync(client, forged);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Secrets_Vault_Rejects_Forged_Custom_Token()
    {
        var (factory, client) = await CreateHostAsync();
        using var _ = factory;

        var forged = await CreateForgedCustomTokenAsync(factory, "secrets-vault", "secrets-vault.my-locker");

        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/secretsvault?path=my-locker/my-secret");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", forged);
        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Secrets_Vault_Still_Accepts_Genuine_Access_Token()
    {
        var (factory, client) = await CreateHostAsync();
        using var _ = factory;

        var accessToken = await CreateAccessTokenAsync(factory, "secrets-vault", clientId: "vault-client", scopes: ["secrets-vault.my-locker"]);

        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/secretsvault?path=my-locker/my-secret");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await client.SendAsync(request);

        // authenticated (the locker does not exist, so the controller answers with success=false)
        Assert.NotEqual(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.NotEqual(HttpStatusCode.Forbidden, response.StatusCode);
    }

    #region Helpers

    private static async Task<HttpResponseMessage> PostSigningAsync(HttpClient client, string bearer)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/signing?lifetime=300")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["hash"] = "1234567890" })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        return await client.SendAsync(request);
    }

    private async Task<(WebApplicationFactory<Program> Factory, HttpClient Client)> CreateHostAsync()
    {
        var factory = _factory.WithWebHostBuilder(_ => { });

        // Pin the bearer handlers' metadata to the host's own validation keys (no network fetch).
        var configuration = new OpenIdConnectConfiguration { Issuer = Issuer };
        using (var scope = factory.Services.CreateScope())
        {
            var keys = await scope.ServiceProvider.GetRequiredService<IKeyMaterialService>().GetValidationKeysAsync();
            foreach (var key in keys)
            {
                configuration.SigningKeys.Add(key.Key);
            }
        }

        var monitor = factory.Services.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>();
        foreach (var scheme in new[] { "Bearer-Signing", "Bearer-Secrets" })
        {
            var options = monitor.Get(scheme);
            options.Configuration = configuration;
            options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(configuration);
        }

        var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            BaseAddress = new Uri("https://localhost")
        });

        return (factory, client);
    }

    private static async Task<string> CreateAccessTokenAsync(WebApplicationFactory<Program> factory, string audience, string? clientId, string[] scopes)
    {
        var claims = new List<Claim>();
        if (clientId is not null)
        {
            claims.Add(new Claim("client_id", clientId));
        }
        claims.AddRange(scopes.Select(s => new Claim("scope", s)));

        var token = new IdentityServer4.Models.Token("access_token")
        {
            AccessTokenType = AccessTokenType.Jwt,
            Issuer = Issuer,
            Lifetime = 300,
            Audiences = { audience },
            Claims = claims
        };

        using var scope = factory.Services.CreateScope();
        var jwt = await scope.ServiceProvider.GetRequiredService<ITokenCreationService>().CreateTokenAsync(token);

        Assert.Equal("at+jwt", new JwtSecurityTokenHandler().ReadJwtToken(jwt).Header.Typ);
        return jwt;
    }

    /// <summary>
    /// A custom token with the claims a forger could set before the fix (aud, scope, client_id),
    /// signed by the real <see cref="CustomTokenService"/> pipeline (typ=custom+jwt).
    /// </summary>
    private static async Task<string> CreateForgedCustomTokenAsync(WebApplicationFactory<Program> factory, string audience, string scopeValue)
    {
        var token = new IdentityServer4.Models.Token(CustomTokenService.CustomTokenType)
        {
            AccessTokenType = AccessTokenType.Jwt,
            Issuer = Issuer,
            Lifetime = 300,
            Audiences = { audience },
            Claims = [new Claim("client_id", "forged-client"), new Claim("scope", scopeValue), new Claim("sub", "1")]
        };

        using var scope = factory.Services.CreateScope();
        var jwt = await scope.ServiceProvider.GetRequiredService<CustomTokenService>().CreateSecurityTokenAsync(token);

        Assert.Equal(CustomTokenService.CustomTokenJwtType, new JwtSecurityTokenHandler().ReadJwtToken(jwt).Header.Typ);
        return jwt;
    }

    #endregion
}
