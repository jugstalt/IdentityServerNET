#nullable enable
using Microsoft.AspNetCore.Identity;
using System;
using System.Linq;
using System.Security.Claims;

namespace IdentityServerNET.Authorization;

/// <summary>
/// Access rule for <c>POST /api/signing</c> (security finding C1).
///
/// The endpoint accepts two kinds of callers:
/// <list type="bullet">
///   <item><b>Bearer</b> (scheme <c>Bearer-Signing</c>): an API client holding an access token for
///   the <c>signing-api</c> audience. The token must be a genuine access token
///   (<c>typ=at+jwt</c> with <c>client_id</c>, enforced by <see cref="AccessTokenOnlyBearer"/> on the
///   scheme) and must carry the scope <see cref="RequiredScope"/>.</item>
///   <item><b>Cookie</b> (<c>Identity.Application</c>): an interactive, logged-in user. Previously
///   <em>every</em> logged-in user (self-registration is open by default) could sign arbitrary
///   payloads with the IdP's main signing key. Now only the holder of the <b>global</b>
///   <see cref="KnownRoles.SigningAdministrator"/> role (the same capability that guards the
///   Admin "Sign Payload UI") – or, in Development, the configured admin user name – is allowed,
///   and never when the signing UI is disabled (<c>IdentityServer:Admin:DenySigningUI</c>).</item>
/// </list>
///
/// The cookie role check deliberately evaluates <em>only</em> the cookie identity: when several
/// schemes authenticate the request, the merged principal would also contain claims from a bearer
/// token, and role claims inside a (possibly self-minted custom) bearer token must never satisfy
/// the cookie path. Realm admins hold only <c>role@realm</c> variants and are therefore excluded by
/// design – signing is a system-level capability.
/// </summary>
public static class SigningApiAuthorization
{
    public const string PolicyName = "signing-api-policy";
    public const string RequiredScope = "signing-api";

    public static bool IsAuthorized(ClaimsPrincipal? user, bool denySigningUi, string? developmentAdminUserName)
    {
        if (user is null)
        {
            return false;
        }

        var authenticated = user.Identities.Where(i => i.IsAuthenticated).ToArray();

        // Any authenticated non-cookie identity is the bearer path (JwtBearer validated the
        // signature, issuer, "signing-api" audience, typ=at+jwt and client_id). It additionally
        // needs the "signing-api" scope.
        if (authenticated.Any(i => !IsCookieIdentity(i) && AccessTokenOnlyBearer.HasScope(i, RequiredScope)))
        {
            return true;
        }

        var cookieIdentity = authenticated.FirstOrDefault(IsCookieIdentity);
        if (cookieIdentity is null || denySigningUi)
        {
            return false;
        }

        if (!String.IsNullOrWhiteSpace(developmentAdminUserName))
        {
            // Development shortcut, mirrors "admin-signing-ui-policy" in that mode (RequireUserName).
            return developmentAdminUserName.Equals(cookieIdentity.Name, StringComparison.Ordinal);
        }

        return new ClaimsPrincipal(cookieIdentity).IsInRole(KnownRoles.SigningAdministrator);
    }

    private static bool IsCookieIdentity(ClaimsIdentity identity)
        => identity.AuthenticationType == IdentityConstants.ApplicationScheme;
}
