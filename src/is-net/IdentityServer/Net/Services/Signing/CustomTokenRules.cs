#nullable enable
using IdentityServerNET.Exceptions;
using Microsoft.Extensions.Configuration;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace IdentityServerNET.Services.Signing;

/// <summary>
/// Input rules for custom ("payload signing") tokens – security finding C1.
///
/// Custom tokens are signed with the IdP's main signing key and carry the real issuer. If the caller
/// could choose protocol / authorization claims (<c>aud</c>, <c>scope</c>, <c>sub</c>, <c>role</c>,
/// <c>client_id</c>, <c>exp</c>, …) the result would be indistinguishable from a genuine access
/// token for any API that trusts this IdP (including the built-in Secrets Vault API). Therefore:
/// <list type="bullet">
///   <item>claim names are restricted to a plain token charset (no URI claim types such as
///   <c>http://schemas.microsoft.com/ws/2008/06/identity/claims/role</c>),</item>
///   <item>reserved JWT / OIDC / OAuth / IdentityServer claim names are rejected
///   (case-insensitive, plus the IdentityServer <c>client_</c> prefix),</item>
///   <item>the lifetime is bounded by <c>IdentityServer:Signing:MaxLifetimeSeconds</c>
///   (default <see cref="DefaultMaxLifetimeSeconds"/>).</item>
/// </list>
/// </summary>
public static class CustomTokenRules
{
    public const string MaxLifetimeConfigKey = "IdentityServer:Signing:MaxLifetimeSeconds";
    public const int DefaultMaxLifetimeSeconds = 86400; // 24 h
    public const int MaxClaimNameLength = 128;

    private static readonly Regex ClaimNamePattern = new(@"^[A-Za-z0-9][A-Za-z0-9_.\-]*$", RegexOptions.CultureInvariant);

    /// <summary>
    /// Claim names a caller may never set on a custom token.
    /// </summary>
    public static readonly IReadOnlySet<string> ReservedClaimNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        // RFC 7519 registered claims
        "iss", "sub", "aud", "exp", "nbf", "iat", "jti",
        // OAuth / token exchange / PoP
        "scope", "scp", "client_id", "azp", "cnf", "act", "may_act", "confirmation",
        // OIDC / session
        "auth_time", "amr", "acr", "idp", "sid", "nonce", "at_hash", "c_hash", "s_hash", "events",
        "typ", "token_use", "reference_token_id", "jkt", "htm", "htu",
        // authorization-relevant identity claims (incl. Microsoft inbound-map short names)
        "role", "roles", "groups", "wids", "nameid", "unique_name", "upn", "oid", "tid",
        // IdentityServer.NET realm binding
        "realm",
    };

    public static void ValidateClaimNames(IEnumerable<string?>? claimNames)
    {
        var invalid = new List<string>();

        foreach (var name in claimNames ?? [])
        {
            if (!IsAllowedClaimName(name))
            {
                invalid.Add(name ?? "<null>");
            }
        }

        if (invalid.Count > 0)
        {
            throw new StatusMessageException(
                $"Reserved or invalid claim name(s): {String.Join(", ", invalid.Distinct())}. " +
                "Protocol and authorization claims (e.g. sub, aud, scope, role, client_id, exp) can't be signed.");
        }
    }

    public static bool IsAllowedClaimName(string? name)
    {
        if (String.IsNullOrWhiteSpace(name) || name.Length > MaxClaimNameLength)
        {
            return false;
        }

        if (!ClaimNamePattern.IsMatch(name))
        {
            return false;
        }

        if (ReservedClaimNames.Contains(name))
        {
            return false;
        }

        // IdentityServer emits client claims with the "client_" prefix (Client.ClientClaimsPrefix).
        if (name.StartsWith("client_", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return true;
    }

    public static int GetMaxLifetimeSeconds(IConfiguration? configuration)
    {
        var configured = configuration?[MaxLifetimeConfigKey];
        return int.TryParse(configured, out var value) && value > 0
            ? value
            : DefaultMaxLifetimeSeconds;
    }

    public static void ValidateLifetime(int lifeTime, int maxLifetimeSeconds)
    {
        if (lifeTime <= 0)
        {
            throw new StatusMessageException("Lifetime must be a positive number of seconds.");
        }

        if (lifeTime > maxLifetimeSeconds)
        {
            throw new StatusMessageException(
                $"Lifetime {lifeTime}s exceeds the allowed maximum of {maxLifetimeSeconds}s ({MaxLifetimeConfigKey}).");
        }
    }
}
