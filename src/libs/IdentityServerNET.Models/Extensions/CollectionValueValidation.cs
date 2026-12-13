using System;
using System.Collections.Generic;
using System.Linq;

namespace IdentityServerNET.Models.Extensions;

/// <summary>
/// Server-side validation for the string collections editable on the admin "Collections" pages
/// (client RedirectUris, PostLogoutRedirectUris, AllowedCorsOrigins, ...; API resource UserClaims).
///
/// Output encoding in the views is the actual XSS defence; this is defence in depth and keeps
/// obviously broken or dangerous values (e.g. <c>javascript:</c> redirect URIs, markup) out of the
/// store in the first place, since these values are also consumed outside the admin UI.
/// </summary>
static public class CollectionValueValidation
{
    private static readonly HashSet<string> RedirectUriProperties = new(StringComparer.Ordinal)
    {
        "RedirectUris",
        "PostLogoutRedirectUris"
    };

    private static readonly HashSet<string> OriginProperties = new(StringComparer.Ordinal)
    {
        "AllowedCorsOrigins"
    };

    // Schemes that must never be used as a redirect target: they execute script in, or read local
    // resources through, the browser instead of navigating to a client application.
    private static readonly HashSet<string> ForbiddenRedirectSchemes = new(StringComparer.OrdinalIgnoreCase)
    {
        "javascript",
        "vbscript",
        "data",
        "file",
        "blob",
        "about"
    };

    private static readonly char[] MarkupChars = { '<', '>', '"', '\'', '`' };

    /// <summary>
    /// Validates all values of the collection property <paramref name="propertyName"/>.
    /// Returns <c>null</c> if all values are valid, otherwise a (non-HTML) error message.
    /// </summary>
    static public string? Validate(string propertyName, IEnumerable<string> values)
    {
        foreach (var value in values ?? Enumerable.Empty<string>())
        {
            var error = ValidateValue(propertyName, value);
            if (error != null)
            {
                return error;
            }
        }

        return null;
    }

    /// <summary>
    /// Validates a single value. Returns <c>null</c> if valid, otherwise an error message.
    /// </summary>
    static public string? ValidateValue(string propertyName, string value)
    {
        if (String.IsNullOrWhiteSpace(value))
        {
            return $"{propertyName}: empty values are not allowed";
        }

        if (value.Any(Char.IsControl) || value.IndexOfAny(MarkupChars) >= 0)
        {
            return $"{propertyName}: value contains invalid characters (control characters or < > \" ' `)";
        }

        if (RedirectUriProperties.Contains(propertyName))
        {
            return IsValidRedirectUri(value)
                ? null
                : $"{propertyName}: '{value}' is not a valid absolute redirect URI";
        }

        if (OriginProperties.Contains(propertyName))
        {
            return IsValidCorsOrigin(value)
                ? null
                : $"{propertyName}: '{value}' is not a valid http(s) origin (e.g. https://app.example.com)";
        }

        return null;
    }

    /// <summary>
    /// A redirect URI must be absolute, contain no whitespace or fragment (RFC 6749 3.1.2) and must
    /// not use a script/local scheme. Custom schemes (native apps, e.g. <c>com.example.app:/cb</c>)
    /// remain allowed; http(s) URIs need a host.
    /// </summary>
    static public bool IsValidRedirectUri(string value)
    {
        if (String.IsNullOrWhiteSpace(value) || value.Any(Char.IsWhiteSpace))
        {
            return false;
        }

        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (ForbiddenRedirectSchemes.Contains(uri.Scheme) || uri.IsFile || uri.IsUnc)
        {
            return false;
        }

        if (value.Contains('#'))
        {
            return false;
        }

        if ((uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) && String.IsNullOrEmpty(uri.Host))
        {
            return false;
        }

        return true;
    }

    /// <summary>
    /// A CORS origin must be an absolute http(s) URI with a host and without user info.
    /// (A path is tolerated – it is stripped to scheme + authority when the origin is compared.)
    /// </summary>
    static public bool IsValidCorsOrigin(string value)
    {
        if (String.IsNullOrWhiteSpace(value) || value.Any(Char.IsWhiteSpace))
        {
            return false;
        }

        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri))
        {
            return false;
        }

        return (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
               && !String.IsNullOrEmpty(uri.Host)
               && String.IsNullOrEmpty(uri.UserInfo);
    }
}
