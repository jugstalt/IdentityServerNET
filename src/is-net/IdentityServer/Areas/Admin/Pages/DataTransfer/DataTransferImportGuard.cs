#nullable enable

using Duende.IdentityModel;
using IdentityServerNET.Extensions;
using IdentityServerNET.Models;
using IdentityServerNET.Models.Extensions;
using IdentityServerNET.Models.IdentityServerWrappers;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;

namespace IdentityServer.Areas.Admin.Pages.DataTransfer;

/// <summary>
/// Sanitizes the content of a DataTransfer import before it is written, so an import can never grant
/// more than the corresponding admin pages would (security finding H3):
/// <list type="bullet">
/// <item>user roles — only roles that exist in the user's target realm (same rule as
/// <c>Users/EditUser/UserRoles</c>); a realm admin can thus never import a user holding a global
/// system role such as <c>realm-administrator</c>.</item>
/// <item>user claims — role claims are dropped: ASP.NET Identity puts stored user claims into the
/// login principal, so a <c>role</c> claim would satisfy <c>RequireRole(...)</c> just like a real role.</item>
/// <item>client scopes — only scopes assignable to the client's realm (same rule as
/// <c>Clients/EditClient/Scopes</c>).</item>
/// <item>API resource scopes — a realm admin may not define scopes carrying another realm's suffix or
/// a foreign Secrets Vault locker scope.</item>
/// </list>
/// All methods mutate the passed object and return what was removed, for the import summary.
/// </summary>
public static class DataTransferImportGuard
{
    private static readonly HashSet<string> RoleClaimTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        JwtClaimTypes.Role,
        ClaimTypes.Role,
    };

    /// <summary>
    /// Keeps only roles contained in <paramref name="allowedRoleNames"/> (the existing roles of the
    /// user's target realm). Returns the removed role names.
    /// </summary>
    public static IReadOnlyList<string> FilterUserRoles(ApplicationUser user, ISet<string> allowedRoleNames)
    {
        if (user.Roles is null || user.Roles.Count == 0)
        {
            return [];
        }

        var kept = new List<string>();
        var removed = new List<string>();
        foreach (var role in user.Roles)
        {
            if (!string.IsNullOrWhiteSpace(role) && allowedRoleNames.Contains(role))
            {
                if (!kept.Contains(role, StringComparer.Ordinal))
                {
                    kept.Add(role);
                }
            }
            else
            {
                removed.Add(role ?? "");
            }
        }

        user.Roles = kept.Count > 0 ? kept : null;
        return removed;
    }

    /// <summary>Removes role claims from the user's stored claims. Returns the removed claim values.</summary>
    public static IReadOnlyList<string> RemoveRoleClaims(ApplicationUser user)
    {
        if (user.Claims is null || user.Claims.Count == 0)
        {
            return [];
        }

        var removed = user.Claims
            .Where(c => c is not null && RoleClaimTypes.Contains(c.Type))
            .Select(c => c.Value)
            .ToList();

        if (removed.Count > 0)
        {
            user.Claims = user.Claims
                .Where(c => c is not null && !RoleClaimTypes.Contains(c.Type))
                .ToList();
        }

        return removed;
    }

    /// <summary>
    /// The scope names a client of <paramref name="targetRealm"/> may be granted, given the resources
    /// that exist (same rules as the client "Scopes" admin page). The standard OIDC scopes
    /// (openid, profile, offline_access, ...) are always allowed — they are global by definition.
    /// </summary>
    public static ISet<string> GetAssignableClientScopes(
        string? targetRealm,
        IEnumerable<ApiResourceModel>? apiResources,
        IEnumerable<IdentityResourceModel>? identityResources)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);

        foreach (var identity in identityResources ?? [])
        {
            if (identity?.Name is not null &&
                RealmScopeAssignmentRules.IsIdentityResourceAssignable(identity.Name, targetRealm))
            {
                result.Add(identity.Name);
            }
        }

        foreach (var api in apiResources ?? [])
        {
            if (api?.Name is null || api.Scopes is null ||
                !RealmScopeAssignmentRules.IsApiResourceAssignable(api.Name, targetRealm))
            {
                continue;
            }

            foreach (var scope in api.Scopes)
            {
                if (scope?.Name is not null &&
                    RealmScopeAssignmentRules.IsApiScopeAssignable(api.Name, scope.Name, targetRealm) &&
                    RealmScopeAssignmentRules.IsSecretsVaultScopeGrantAllowed(scope.Name, targetRealm))
                {
                    result.Add(scope.Name);
                }
            }
        }

        return result;
    }

    /// <summary>
    /// Keeps only the client's allowed scopes that are assignable for its realm. Returns the removed scopes.
    /// </summary>
    public static IReadOnlyList<string> FilterClientScopes(ClientModel client, ISet<string> assignableScopes)
    {
        if (client.AllowedScopes is null || client.AllowedScopes.Count == 0)
        {
            return [];
        }

        var kept = new List<string>();
        var removed = new List<string>();
        foreach (var scope in client.AllowedScopes)
        {
            if (!string.IsNullOrWhiteSpace(scope) &&
                (assignableScopes.Contains(scope) || scope.IsGlobalReservedName()))
            {
                kept.Add(scope);
            }
            else
            {
                removed.Add(scope ?? "");
            }
        }

        client.AllowedScopes = kept;
        return removed;
    }

    /// <summary>
    /// For a realm admin (<paramref name="realm"/> not null): drops API resource scopes that carry
    /// another realm's suffix or name a Secrets Vault locker of another realm / the system.
    /// The system admin (<paramref name="realm"/> null) is not restricted. Returns the removed scopes.
    /// </summary>
    public static IReadOnlyList<string> FilterApiResourceScopes(ApiResourceModel api, string? realm)
    {
        if (realm is null || api.Scopes is null || api.Scopes.Count == 0)
        {
            return [];
        }

        var kept = new List<ScopeModel>();
        var removed = new List<string>();
        foreach (var scope in api.Scopes)
        {
            var name = scope?.Name;
            var scopeRealm = name.GetRealm();
            bool allowed = !string.IsNullOrWhiteSpace(name)
                           && (scopeRealm is null || string.Equals(scopeRealm, realm, StringComparison.Ordinal))
                           && RealmScopeAssignmentRules.IsSecretsVaultScopeGrantAllowed(name, realm);

            if (allowed)
            {
                kept.Add(scope!);
            }
            else
            {
                removed.Add(name ?? "");
            }
        }

        api.Scopes = kept;
        return removed;
    }

    /// <summary>Deep copy via the export serialization, so export-time stripping never touches the store's instances.</summary>
    public static ApplicationUser CloneUser(ApplicationUser user)
        => JsonConvert.DeserializeObject<ApplicationUser>(JsonConvert.SerializeObject(user))!;

    /// <summary>
    /// Removes credential material from a user for a default (non-sensitive) export: password hash,
    /// security stamp, 2FA authenticator key and recovery codes, and the
    /// failed-login counter. The lock state itself (IsLocked, LockoutEnabled, LockoutEnd) is kept on
    /// purpose — dropping it would silently unlock locked accounts on re-import.
    /// Passkeys (public keys only, domain-bound) are kept.
    /// </summary>
    public static void StripSensitiveUserData(ApplicationUser user)
    {
        user.PasswordHash = null;
        user.SecurityStamp = null;
        user.AccessFailedCount = 0;
        StripTwoFactorData(user);
    }

    /// <summary>Removes authenticator key / recovery codes and disables 2FA. Returns whether anything was present.</summary>
    public static bool StripTwoFactorData(ApplicationUser user)
    {
        bool had = !string.IsNullOrEmpty(user.AuthenticatorKey)
                   || (user.TfaRecoveryCodes?.Any() ?? false)
                   || user.TwoFactorEnabled;

        user.AuthenticatorKey = "";
        user.TfaRecoveryCodes = null;
        user.TwoFactorEnabled = false;
        return had;
    }
}
