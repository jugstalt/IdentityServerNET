#nullable enable
using IdentityServer4.Models;
using IdentityServerNET.Abstractions.DbContext;
using IdentityServerNET.Models;
using IdentityServerNET.Models.Extensions;
using System.Threading;
using System.Threading.Tasks;

namespace IdentityServerNET.Services;

/// <summary>
/// Realm guard shared by all interactive sign-in paths (password, passkey, 2FA, recovery code).
/// Checked <em>before</em> the session cookie is issued so a user of a foreign realm never gets a
/// session for a realm-scoped client. <c>ProfileService.IsActiveAsync</c> enforces the same rule at
/// token issuance as the last line of defence.
/// </summary>
public static class RealmLoginGuard
{
    /// <summary>
    /// Returns false when the client is realm-scoped and the user's e-mail domain does not belong
    /// to that realm (and is not explicitly allowed by the client). Global clients (no realm suffix)
    /// and requests without an authorization context always return true.
    /// </summary>
    public static async Task<bool> IsUserAllowedForClientAsync(
        IRealmDbContext? realmDb,
        ApplicationUser user,
        Client? client,
        CancellationToken cancellationToken = default)
    {
        if (realmDb is null || client?.ClientId.HasRealm() != true)
            return true;

        var email = string.IsNullOrEmpty(user.Email) ? user.UserName : user.Email;
        if (string.IsNullOrEmpty(email))
            return false;

        int at = email!.LastIndexOf('@');
        if (at <= 0 || at == email.Length - 1)
            return false;

        var domain = email.Substring(at + 1).ToLowerInvariant();
        var realm = await realmDb.FindByDomainAsync(domain, cancellationToken);
        return client.ClientAllowsUser(realm?.Name, domain);
    }
}
