#nullable enable
using Microsoft.AspNetCore.Authentication.JwtBearer;
using System;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;

namespace IdentityServerNET.Authorization;

/// <summary>
/// Restricts this server's own JWT bearer schemes (<c>Bearer-Secrets</c>, <c>Bearer-Signing</c>) to
/// genuine IdentityServer access tokens (security finding C1):
/// <list type="bullet">
///   <item>the JWT header must be <c>typ=at+jwt</c> – custom (payload) tokens from the Signing API are
///   signed with the same key but carry <c>typ=custom+jwt</c> and are rejected here, as are
///   identity tokens (<c>typ=JWT</c>);</item>
///   <item>the token must contain a <c>client_id</c> claim (IdentityServer always emits it on access
///   tokens).</item>
/// </list>
/// </summary>
public static class AccessTokenOnlyBearer
{
    public const string AccessTokenJwtType = "at+jwt";
    public const string ClientIdClaimType = "client_id";

    public static void Configure(JwtBearerOptions options)
    {
        options.TokenValidationParameters.ValidTypes = [AccessTokenJwtType];

        var events = options.Events ?? new JwtBearerEvents();
        var previous = events.OnTokenValidated;
        events.OnTokenValidated = async context =>
        {
            if (previous is not null)
            {
                await previous(context);
            }

            if (context.Result is null && !HasClientId(context.Principal))
            {
                context.Fail("Only access tokens (with client_id) are accepted.");
            }
        };
        options.Events = events;
    }

    public static bool HasClientId(ClaimsPrincipal? principal)
        => principal?.Claims.Any(c => c.Type == ClientIdClaimType && !String.IsNullOrWhiteSpace(c.Value)) == true;

    /// <summary>
    /// True if the principal carries <paramref name="scope"/> – as one of several <c>scope</c> claims
    /// (JSON array) or within a space-delimited <c>scope</c> value.
    /// </summary>
    public static bool HasScope(ClaimsIdentity identity, string scope)
        => identity.Claims
                   .Where(c => c.Type == "scope")
                   .SelectMany(c => c.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                   .Any(s => s == scope);
}
