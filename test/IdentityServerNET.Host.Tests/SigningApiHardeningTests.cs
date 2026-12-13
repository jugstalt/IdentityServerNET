using IdentityServer4.Configuration;
using IdentityServerNET;
using IdentityServerNET.Authorization;
using IdentityServerNET.Exceptions;
using IdentityServerNET.Services.Signing;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using System.Collections.Specialized;
using System.Security.Claims;
using Xunit;

namespace IdentityServerNET.Host.Tests;

/// <summary>
/// Unit tests for the C1 hardening of the Signing API ("token forgery via /api/signing"):
/// cookie-caller authorization, reserved-claim rejection, lifetime cap and header-independent issuer.
/// </summary>
public class SigningApiHardeningTests
{
    #region SigningApiAuthorization

    private static ClaimsIdentity CookieIdentity(params string[] roles)
    {
        var identity = new ClaimsIdentity(IdentityConstants.ApplicationScheme, ClaimTypes.Name, ClaimTypes.Role);
        identity.AddClaim(new Claim(ClaimTypes.Name, "alice@example.com"));
        foreach (var role in roles)
        {
            identity.AddClaim(new Claim(ClaimTypes.Role, role));
        }
        return identity;
    }

    [Fact]
    public void Cookie_User_Without_Signing_Role_Is_Denied()
    {
        var user = new ClaimsPrincipal(CookieIdentity());
        Assert.False(SigningApiAuthorization.IsAuthorized(user, denySigningUi: false, developmentAdminUserName: null));
    }

    [Fact]
    public void Cookie_User_With_Other_Admin_Role_Is_Denied()
    {
        var user = new ClaimsPrincipal(CookieIdentity(KnownRoles.SecretsVaultAdministrator, KnownRoles.UserAdministrator));
        Assert.False(SigningApiAuthorization.IsAuthorized(user, false, null));
    }

    [Fact]
    public void Cookie_User_With_Global_Signing_Role_Is_Allowed()
    {
        var user = new ClaimsPrincipal(CookieIdentity(KnownRoles.SigningAdministrator));
        Assert.True(SigningApiAuthorization.IsAuthorized(user, false, null));
    }

    [Fact]
    public void Cookie_User_With_Realm_Scoped_Signing_Role_Is_Denied()
    {
        var user = new ClaimsPrincipal(CookieIdentity($"{KnownRoles.SigningAdministrator}@acme"));
        Assert.False(SigningApiAuthorization.IsAuthorized(user, false, null));
    }

    [Fact]
    public void Cookie_User_Is_Denied_When_Signing_UI_Is_Disabled()
    {
        var user = new ClaimsPrincipal(CookieIdentity(KnownRoles.SigningAdministrator));
        Assert.False(SigningApiAuthorization.IsAuthorized(user, denySigningUi: true, null));
    }

    [Fact]
    public void Development_Admin_User_Name_Is_Required_In_Development_Mode()
    {
        var user = new ClaimsPrincipal(CookieIdentity(KnownRoles.SigningAdministrator));
        Assert.True(SigningApiAuthorization.IsAuthorized(user, false, "alice@example.com"));
        Assert.False(SigningApiAuthorization.IsAuthorized(user, false, "admin@example.com"));
    }

    [Fact]
    public void Role_Claims_From_Another_Unauthenticated_Identity_Do_Not_Count()
    {
        var user = new ClaimsPrincipal(CookieIdentity());
        // An identity without AuthenticationType is not authenticated: its role must not leak into the cookie check.
        user.AddIdentity(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Role, KnownRoles.SigningAdministrator) }));

        Assert.False(SigningApiAuthorization.IsAuthorized(user, false, null));
    }

    [Fact]
    public void Bearer_Caller_With_Signing_Scope_Is_Allowed()
    {
        var user = new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim("client_id", "signing-client"),
            new Claim("scope", "openid"),
            new Claim("scope", "signing-api")
        }, "AuthenticationTypes.Federation"));
        Assert.True(SigningApiAuthorization.IsAuthorized(user, false, null));
    }

    [Fact]
    public void Bearer_Caller_With_Space_Delimited_Signing_Scope_Is_Allowed()
    {
        var user = new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim("client_id", "signing-client"),
            new Claim("scope", "openid signing-api")
        }, "AuthenticationTypes.Federation"));
        Assert.True(SigningApiAuthorization.IsAuthorized(user, false, null));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("secrets-vault.locker")]
    [InlineData("signing-api.other")]
    [InlineData("my-signing-api")]
    public void Bearer_Caller_Without_Signing_Scope_Is_Denied(string? scope)
    {
        var identity = new ClaimsIdentity(new[] { new Claim("client_id", "signing-client") }, "AuthenticationTypes.Federation");
        if (scope is not null)
        {
            identity.AddClaim(new Claim("scope", scope));
        }
        Assert.False(SigningApiAuthorization.IsAuthorized(new ClaimsPrincipal(identity), false, null));
    }

    [Fact]
    public void Bearer_Without_Scope_Does_Not_Fall_Back_To_Cookie_Roles_Of_Bearer()
    {
        // bearer identity carrying a role claim but no scope: must not pass in any way
        var identity = new ClaimsIdentity(new[]
        {
            new Claim("client_id", "c"),
            new Claim(ClaimTypes.Role, KnownRoles.SigningAdministrator)
        }, "AuthenticationTypes.Federation");
        Assert.False(SigningApiAuthorization.IsAuthorized(new ClaimsPrincipal(identity), false, null));
    }

    [Fact]
    public void AccessTokenOnlyBearer_Requires_ClientId()
    {
        Assert.False(AccessTokenOnlyBearer.HasClientId(null));
        Assert.False(AccessTokenOnlyBearer.HasClientId(new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("sub", "1") }, "x"))));
        Assert.False(AccessTokenOnlyBearer.HasClientId(new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("client_id", " ") }, "x"))));
        Assert.True(AccessTokenOnlyBearer.HasClientId(new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("client_id", "c") }, "x"))));
    }

    [Fact]
    public void AccessTokenOnlyBearer_Configure_Accepts_Only_AtJwt()
    {
        var options = new Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerOptions();
        AccessTokenOnlyBearer.Configure(options);

        Assert.Equal(new[] { "at+jwt" }, options.TokenValidationParameters.ValidTypes);
        Assert.NotNull(options.Events.OnTokenValidated);
    }

    [Fact]
    public void Anonymous_Caller_Is_Denied()
    {
        Assert.False(SigningApiAuthorization.IsAuthorized(new ClaimsPrincipal(new ClaimsIdentity()), false, null));
        Assert.False(SigningApiAuthorization.IsAuthorized(null, false, null));
    }

    #endregion

    #region CustomTokenRules

    [Theory]
    [InlineData("iss")]
    [InlineData("sub")]
    [InlineData("aud")]
    [InlineData("AUD")]
    [InlineData("exp")]
    [InlineData("nbf")]
    [InlineData("iat")]
    [InlineData("jti")]
    [InlineData("scope")]
    [InlineData("scp")]
    [InlineData("client_id")]
    [InlineData("client_role")]
    [InlineData("role")]
    [InlineData("roles")]
    [InlineData("amr")]
    [InlineData("idp")]
    [InlineData("auth_time")]
    [InlineData("sid")]
    [InlineData("cnf")]
    [InlineData("act")]
    [InlineData("azp")]
    [InlineData("realm")]
    [InlineData("http://schemas.microsoft.com/ws/2008/06/identity/claims/role")]
    [InlineData("http://schemas.microsoft.com/identity/claims/scope")]
    [InlineData("role ")]
    [InlineData("")]
    [InlineData(" ")]
    public void Reserved_Or_Invalid_Claim_Names_Are_Rejected(string name)
    {
        Assert.False(CustomTokenRules.IsAllowedClaimName(name));
        Assert.Throws<StatusMessageException>(() => CustomTokenRules.ValidateClaimNames(new[] { "name", name }));
    }

    [Theory]
    [InlineData("token-data")]
    [InlineData("name")]
    [InlineData("hash")]
    [InlineData("document.id")]
    [InlineData("my_claim-1")]
    public void Payload_Claim_Names_Are_Allowed(string name)
    {
        Assert.True(CustomTokenRules.IsAllowedClaimName(name));
        CustomTokenRules.ValidateClaimNames(new[] { name });
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(CustomTokenRules.DefaultMaxLifetimeSeconds + 1)]
    [InlineData(int.MaxValue)]
    public void Lifetime_Outside_Bounds_Is_Rejected(int lifeTime)
    {
        Assert.Throws<StatusMessageException>(() =>
            CustomTokenRules.ValidateLifetime(lifeTime, CustomTokenRules.DefaultMaxLifetimeSeconds));
    }

    [Fact]
    public void Max_Lifetime_Is_Configurable()
    {
        Assert.Equal(CustomTokenRules.DefaultMaxLifetimeSeconds, CustomTokenRules.GetMaxLifetimeSeconds(null));
        Assert.Equal(CustomTokenRules.DefaultMaxLifetimeSeconds, CustomTokenRules.GetMaxLifetimeSeconds(Config("-5")));
        Assert.Equal(600, CustomTokenRules.GetMaxLifetimeSeconds(Config("600")));
    }

    #endregion

    #region CustomTokenService

    [Fact]
    public void Issuer_Is_Not_Taken_From_X_Forwarded_For()
    {
        var service = CreateService(out var httpContext);
        httpContext.Request.Headers["X-Forwarded-For"] = "https://evil.example";

        var token = service.CreateCustomToken(new NameValueCollection { { "hash", "abc" } });

        Assert.Equal("https://idp.example.com", token.Issuer);
    }

    [Fact]
    public void Issuer_Uses_Configured_IssuerUri()
    {
        var service = CreateService(out _, new IdentityServerOptions { IssuerUri = "https://issuer.example.com" });

        var token = service.CreateCustomToken(new NameValueCollection { { "hash", "abc" } });

        Assert.Equal("https://issuer.example.com", token.Issuer);
    }

    [Fact]
    public void CreateCustomToken_Rejects_Reserved_Claims()
    {
        var service = CreateService(out _);

        Assert.Throws<StatusMessageException>(() => service.CreateCustomToken(new NameValueCollection
        {
            { "aud", "secrets-vault" },
            { "scope", "secrets-vault.my-locker" }
        }));
    }

    [Fact]
    public void CreateCustomToken_Rejects_Lifetime_Above_Configured_Maximum()
    {
        var service = CreateService(out _, configuration: Config("600"));

        Assert.Throws<StatusMessageException>(() =>
            service.CreateCustomToken(new NameValueCollection { { "hash", "abc" } }, 601));

        var token = service.CreateCustomToken(new NameValueCollection { { "hash", "abc" } }, 600);
        Assert.Equal(600, token.Lifetime);
        Assert.Contains(token.Claims, c => c.Type == "hash" && c.Value == "abc");
    }

    [Fact]
    public async Task Custom_Token_Has_Custom_Jwt_Type()
    {
        var service = CreateService(out _);

        var token = service.CreateCustomToken(new NameValueCollection { { "hash", "abc" } });
        var jwt = await service.CreateSecurityTokenAsync(token);

        var parsed = new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler().ReadJwtToken(jwt);
        Assert.Equal(CustomTokenService.CustomTokenJwtType, parsed.Header.Typ);
        Assert.NotEqual("at+jwt", parsed.Header.Typ);
        Assert.Equal("https://idp.example.com", parsed.Issuer);
        Assert.Contains(parsed.Claims, c => c.Type == "hash" && c.Value == "abc");
        Assert.DoesNotContain(parsed.Claims, c => c.Type == "aud" || c.Type == "client_id" || c.Type == "scope");
    }

    private static IConfiguration Config(string maxLifetime) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [CustomTokenRules.MaxLifetimeConfigKey] = maxLifetime })
            .Build();

    private static CustomTokenService CreateService(
        out DefaultHttpContext httpContext,
        IdentityServerOptions? options = null,
        IConfiguration? configuration = null)
    {
        options ??= new IdentityServerOptions();

        var services = new ServiceCollection();
        services.AddSingleton(options);

        httpContext = new DefaultHttpContext { RequestServices = services.BuildServiceProvider() };
        httpContext.Request.Scheme = "https";
        httpContext.Request.Host = new HostString("idp.example.com");

        return new CustomTokenService(
            claimsProvider: null!,
            referenceTokenStore: null!,
            creationService: null!,
            contextAccessor: new HttpContextAccessor { HttpContext = httpContext },
            timeProvider: TimeProvider.System,
            keyMaterialService: new TestKeyMaterialService(),
            options: new StaticOptionsMonitor(options),
            logger: NullLogger<IdentityServer4.Services.DefaultTokenService>.Instance,
            configuration: configuration);
    }

    private sealed class TestKeyMaterialService : IdentityServer4.Services.IKeyMaterialService
    {
        private static readonly Microsoft.IdentityModel.Tokens.SigningCredentials Credentials = new(
            new Microsoft.IdentityModel.Tokens.RsaSecurityKey(System.Security.Cryptography.RSA.Create(2048)) { KeyId = "test" },
            Microsoft.IdentityModel.Tokens.SecurityAlgorithms.RsaSha256);

        public Task<IEnumerable<IdentityServer4.Models.SecurityKeyInfo>> GetValidationKeysAsync()
            => Task.FromResult(Enumerable.Empty<IdentityServer4.Models.SecurityKeyInfo>());

        public Task<Microsoft.IdentityModel.Tokens.SigningCredentials> GetSigningCredentialsAsync(IEnumerable<string>? allowedAlgorithms = null)
            => Task.FromResult(Credentials);

        public Task<IEnumerable<Microsoft.IdentityModel.Tokens.SigningCredentials>> GetAllSigningCredentialsAsync()
            => Task.FromResult<IEnumerable<Microsoft.IdentityModel.Tokens.SigningCredentials>>(new[] { Credentials });
    }

    private sealed class StaticOptionsMonitor(IdentityServerOptions value) : IOptionsMonitor<IdentityServerOptions>
    {
        public IdentityServerOptions CurrentValue => value;
        public IdentityServerOptions Get(string? name) => value;
        public IDisposable? OnChange(Action<IdentityServerOptions, string?> listener) => null;
    }

    #endregion
}
