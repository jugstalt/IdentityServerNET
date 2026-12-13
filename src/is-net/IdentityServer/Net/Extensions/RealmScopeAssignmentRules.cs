#nullable enable

using IdentityServerNET.Models.Extensions;
using System;
using System.Linq;

namespace IdentityServerNET.Extensions;

/// <summary>
/// Which resources/scopes a client of a given realm may be granted. Shared by the client "Scopes"
/// admin page and the DataTransfer import, so both enforce exactly the same rules.
/// </summary>
public static class RealmScopeAssignmentRules
{
    /// <summary>System API resources whose scopes are shared with every realm.</summary>
    public static readonly string[] SharedSystemApiResourceNames = { "secrets-vault" };

    public const string SecretsVaultResourceName = "secrets-vault";

    /// <summary>
    /// Identity resources: a client may be assigned scopes from resources of its own realm plus the
    /// global (system) ones — the latter carry the standard OIDC scopes (openid, profile, ...) every
    /// realm needs, so they stay visible to everyone by design.
    /// </summary>
    public static bool IsIdentityResourceAssignable(string? resourceName, string? realm)
        => resourceName.BelongsToRealm(realm) || !resourceName.HasRealm();

    /// <summary>
    /// API resources: unlike identity resources, a custom API resource typically represents one specific
    /// backend service, not something every realm's clients need — a realm admin should not automatically
    /// see (and be able to grant a client) every other tenant's or the system's own custom APIs. Only the
    /// caller's own realm's API resources, plus the small set of genuinely shared system resources, are
    /// assignable.
    /// </summary>
    public static bool IsApiResourceAssignable(string? resourceName, string? realm)
        => resourceName.BelongsToRealm(realm)
           || (realm is not null && SharedSystemApiResourceNames.Contains(resourceName));

    /// <summary>
    /// Unlike other shared APIs, individual scopes on the global "secrets-vault" resource each guard a
    /// different tenant's private locker (e.g. "secrets-vault.my-locker@acme") — the resource itself has
    /// no realm, but a specific scope on it does. Only the caller's own realm's locker scopes (or, for
    /// the system admin, un-suffixed/global ones) may be assigned to a client. The base scope (named
    /// exactly like the resource, "secrets-vault") is the general "may call this API at all" gate, not
    /// tied to any locker/tenant, so it stays visible to everyone — a client needs it alongside its own
    /// locker scope to retrieve secrets.
    /// </summary>
    public static bool IsApiScopeAssignable(string? resourceName, string? scopeName, string? realm)
        => resourceName != SecretsVaultResourceName || scopeName == resourceName || scopeName.BelongsToRealm(realm);

    /// <summary>
    /// Whether a scope name may be granted to a client of <paramref name="realm"/> regardless of the
    /// resource it is found on: "secrets-vault.*" locker scopes only for the own realm.
    /// </summary>
    public static bool IsSecretsVaultScopeGrantAllowed(string? scopeName, string? realm)
        => scopeName is null
           || !scopeName.StartsWith(SecretsVaultResourceName + ".", StringComparison.OrdinalIgnoreCase)
           || scopeName.BelongsToRealm(realm);
}
