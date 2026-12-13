using Duende.IdentityModel;
using IdentityServer4.Configuration;
using IdentityServer4.Models;
using IdentityServer4.Services;
using IdentityServer4.Stores;
using IdentityServerNET.Models;
using IdentityServer4.Extensions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IdentityModel.Tokens.Jwt;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;

namespace IdentityServerNET.Services.Signing;

public class CustomTokenService : DefaultTokenService
{
    /// <summary>Internal <see cref="IdentityServer4.Models.Token.Type"/> of custom (payload) tokens.</summary>
    public const string CustomTokenType = "custom_token";

    /// <summary>JWT header <c>typ</c> of custom (payload) tokens – deliberately not <c>at+jwt</c>.</summary>
    public const string CustomTokenJwtType = "custom+jwt";

    private readonly HttpContext _httpContext;
    private readonly IConfiguration _configuration;

    public CustomTokenService(
        IClaimsService claimsProvider,
        IReferenceTokenStore referenceTokenStore,
        ITokenCreationService creationService,
        IHttpContextAccessor contextAccessor,
        TimeProvider timeProvider,
        IKeyMaterialService keyMaterialService,
        IOptionsMonitor<IdentityServerOptions> options,
        ILogger<DefaultTokenService> logger,
        IConfiguration configuration = null) : base(claimsProvider, referenceTokenStore, creationService, contextAccessor, timeProvider, keyMaterialService, options.CurrentValue, logger)
    {
        _httpContext = contextAccessor.HttpContext;
        _configuration = configuration;
    }

    /// <summary>
    /// Upper bound for the lifetime of caller-supplied custom tokens
    /// (<see cref="CustomTokenRules.MaxLifetimeConfigKey"/>).
    /// </summary>
    public int MaxLifetimeSeconds => CustomTokenRules.GetMaxLifetimeSeconds(_configuration);

    //public override async Task<IdentityServer4.Models.Token> CreateIdentityTokenAsync(TokenCreationRequest request)
    //{
    //    _idTokenRequest = request;

    //    var id_token = await base.CreateIdentityTokenAsync(request);

    //    // store token and associated user info
    //    string client_id = request.ValidatedRequest.Client.ClientId;
    //    _sessionId = request.ValidatedRequest.SessionId;
    //    string user_id = request.Subject.GetSubjectId();

    //    return id_token;
    //}


    public IdentityServer4.Models.Token CreateCustomToken(string data)
    {
        return BuildToken(new NameValueCollection { { "token-data", data } }, 3600);
    }

    /// <summary>
    /// Creates a token from caller-supplied claims (Signing API, Admin "Sign Payload UI").
    /// Reserved protocol/authorization claim names and lifetimes above
    /// <see cref="MaxLifetimeSeconds"/> are rejected with a <see cref="IdentityServerNET.Exceptions.StatusMessageException"/>
    /// (security finding C1).
    /// </summary>
    public IdentityServer4.Models.Token CreateCustomToken(NameValueCollection claims, int lifeTime = 3600)
    {
        CustomTokenRules.ValidateClaimNames(claims?.AllKeys);
        CustomTokenRules.ValidateLifetime(lifeTime, MaxLifetimeSeconds);

        return BuildToken(claims, lifeTime);
    }

    public IdentityServer4.Models.Token CreateUserToken(ApplicationUser user, int lifeTime = 3600)
    {
        var claims = new NameValueCollection()
        {
            { JwtClaimTypes.Id, user.Id },
            { JwtClaimTypes.Name, user.UserName}
        };

        foreach (var role in user.Roles ?? [])
        {
            claims.Add(JwtClaimTypes.Role, role);
        }

        // Internal (trusted) token: claims are set by the server, not by a caller.
        return BuildToken(claims, lifeTime);
    }

    /// <summary>
    /// Custom tokens (<see cref="CustomTokenType"/>) are signed with the IdentityServer signing key
    /// but carry the JWT header <c>typ=custom+jwt</c> instead of <c>at+jwt</c>, so they can never be
    /// mistaken for (or accepted as) an access token by a resource server that checks the token
    /// type – including this server's own <c>Bearer-Secrets</c>/<c>Bearer-Signing</c> handlers
    /// (security finding C1). Any other token type is delegated to the default implementation.
    /// </summary>
    public override async Task<string> CreateSecurityTokenAsync(IdentityServer4.Models.Token token)
    {
        if (token?.Type != CustomTokenType)
        {
            return await base.CreateSecurityTokenAsync(token);
        }

        var credential = await KeyMaterialService.GetSigningCredentialsAsync(token.AllowedSigningAlgorithms)
            ?? throw new InvalidOperationException("No signing credential is configured. Can't create custom token");

        var header = new JwtHeader(credential);
        header[JwtHeaderParameterNames.Typ] = CustomTokenJwtType;

        // same key identification as DefaultTokenCreationService (x5t for X.509 keys)
        if (credential.Key is X509SecurityKey x509Key)
        {
            header["x5t"] = Base64UrlEncoder.Encode(x509Key.Certificate.GetCertHash());
        }

        var payload = token.CreateJwtPayload(Clock, Options, Logger);

        return new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(header, payload));
    }

    #region Helper

    private IdentityServer4.Models.Token BuildToken(NameValueCollection claims, int lifeTime)
    {
        return new IdentityServer4.Models.Token(CustomTokenType)
        {
            AccessTokenType = AccessTokenType.Jwt,
            Lifetime = lifeTime,
            Issuer = AppUrl(),
            Claims = claims?.AllKeys?
                           .Select(k => new Claim(k, claims[k]))
                           .ToArray() ?? []
        };
    }

    /// <summary>
    /// The issuer is the IdentityServer issuer URI (configured <c>IssuerUri</c>, otherwise the
    /// request origin as resolved by IdentityServer) – exactly what genuine tokens carry. It is
    /// never taken from raw request headers such as <c>X-Forwarded-For</c> (which holds a client
    /// IP and is fully attacker-controlled).
    /// </summary>
    private string AppUrl() => _httpContext.GetIdentityServerIssuerUri();

    #endregion
}
