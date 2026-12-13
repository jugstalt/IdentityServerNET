using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace IdentityServerNET.Models.Extensions;

/// <summary>
/// Single source of truth for the naming rules of the secrets vault (locker and secret names)
/// and for parsing a secret path (<c>locker/secret[/version]</c>).
///
/// Locker and secret names end up as directory names in file-based stores, so they are
/// restricted to a whitelist: letters, digits, <c>.</c>, <c>_</c>, <c>-</c>. A name must not
/// start or end with a dot and must not contain <c>..</c>. Path separators (<c>/</c>, <c>\</c>),
/// drive/stream separators (<c>:</c>) and control characters are never allowed.
/// A locker name may additionally carry a realm suffix (<c>my-locker@acme</c>), see
/// <see cref="RealmConventionExtensions"/>.
/// </summary>
public static class SecretsVaultNames
{
    public const int MaxNameLength = 128;
    public const char PathSeparator = '/';

    // \z instead of $: "$" would also match before a trailing newline
    private static readonly Regex _localNameShape =
        new(@"^[A-Za-z0-9._-]+\z", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>
    /// A valid secret name (no realm suffix, see class remarks).
    /// </summary>
    public static bool IsValidSecretName(string? name)
        => IsValidLocalName(name);

    /// <summary>
    /// A valid locker name: a valid local name, optionally followed by <c>@realm</c>.
    /// </summary>
    public static bool IsValidLockerName(string? name)
    {
        if (string.IsNullOrEmpty(name) || name!.Length > MaxNameLength)
        {
            return false;
        }

        int idx = name.IndexOf(RealmConventionExtensions.RealmSeparator);
        if (idx < 0)
        {
            return IsValidLocalName(name);
        }

        if (idx != name.LastIndexOf(RealmConventionExtensions.RealmSeparator))
        {
            return false;
        }

        // the suffix must be a well-formed realm slug (GetRealm returns null otherwise)
        string? realm = name.GetRealm();
        if (realm is null || realm.Length != name.Length - idx - 1)
        {
            return false;
        }

        return IsValidLocalName(name.Substring(0, idx));
    }

    /// <summary>
    /// Parses a secret path <c>locker/secret</c> or <c>locker/secret/versionTimeStamp</c>.
    /// Returns <c>false</c> for anything that does not strictly match (invalid names, traversal
    /// sequences, backslashes, empty segments, non-numeric or signed version stamps, ...).
    /// </summary>
    public static bool TryParsePath(string? path, out string lockerName, out string secretName, out long? versionTimeStamp)
    {
        lockerName = string.Empty;
        secretName = string.Empty;
        versionTimeStamp = null;

        if (string.IsNullOrEmpty(path))
        {
            return false;
        }

        var parts = path!.Split(PathSeparator);
        if (parts.Length < 2 || parts.Length > 3)
        {
            return false;
        }

        if (!IsValidLockerName(parts[0]) || !IsValidSecretName(parts[1]))
        {
            return false;
        }

        if (parts.Length == 3)
        {
            if (!long.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out long stamp))
            {
                return false;
            }

            versionTimeStamp = stamp;
        }

        lockerName = parts[0];
        secretName = parts[1];

        return true;
    }

    /// <summary>
    /// Whether a client may reference a secret in the given locker (client secret of type
    /// <c>SecretsVault-Secret</c>): the locker must belong to the client's realm — global clients
    /// reference global lockers, realm clients only lockers of their own realm.
    /// </summary>
    public static bool IsLockerAccessibleForClient(string? lockerName, string? clientId)
        => IsValidLockerName(lockerName) && lockerName.BelongsToRealm(clientId.GetRealm());

    private static bool IsValidLocalName(string? name)
    {
        if (string.IsNullOrEmpty(name) || name!.Length > MaxNameLength)
        {
            return false;
        }

        if (!_localNameShape.IsMatch(name))
        {
            return false;
        }

        // ".", "..", "..x", ".hidden", "name." (Windows silently strips trailing dots → aliasing)
        if (name[0] == '.' || name[name.Length - 1] == '.' || name.Contains(".."))
        {
            return false;
        }

        return true;
    }
}
