#nullable enable

using Microsoft.Extensions.Configuration;
using System;
using System.Linq;

namespace IdentityServerNET.Extensions;

/// <summary>
/// Security mode of the server (<c>IdentityServer:Security:Mode</c>).
/// </summary>
public enum SecurityMode
{
    /// <summary>
    /// Default when nothing is configured: settings that are not configured fall back to values that
    /// keep existing installations working after an update (trust forwarded headers from private
    /// networks, host filtering only reports, issuer derived from the request). The admin
    /// "Security check" page and the log show what should be configured.
    /// </summary>
    Compatible,

    /// <summary>
    /// Missing settings fall back to the strict values (forwarded headers from loopback only, host
    /// filtering blocks, issuer from PublicOrigin). Requires <c>IdentityServer:PublicOrigin</c>.
    /// </summary>
    Strict
}

static public class SecurityModeExtensions
{
    public const string ModeKey = "IdentityServer:Security:Mode";
    public const string AllowInlineScriptsKey = "IdentityServer:Security:AllowInlineScripts";

    static public SecurityMode SecurityMode(this IConfiguration configuration)
        => Enum.TryParse<SecurityMode>(configuration[ModeKey]?.Trim(), ignoreCase: true, out var mode)
            ? mode
            : Extensions.SecurityMode.Compatible;

    static public bool IsStrictSecurityMode(this IConfiguration configuration)
        => configuration.SecurityMode() == Extensions.SecurityMode.Strict;

    /// <summary>
    /// Whether the Content Security Policy allows inline scripts (<c>'unsafe-inline'</c>).
    /// Off in every mode unless explicitly enabled (for custom views that still use inline JavaScript).
    /// </summary>
    static public bool AllowInlineScripts(this IConfiguration configuration)
        => "true".Equals(configuration[AllowInlineScriptsKey]?.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// True when <c>IdentityServer:AllowedHosts</c> has at least one entry.
    /// </summary>
    static public bool HasExplicitAllowedHosts(this IConfiguration configuration)
        => DependencyInjection.ForwardedHeadersExtensions
            .ReadList(configuration.GetSection("IdentityServer:AllowedHosts"))
            .Any();

    /// <summary>
    /// Throws when the configuration contradicts the selected security mode
    /// (Strict without PublicOrigin).
    /// </summary>
    static public void ValidateSecurityMode(this IConfiguration configuration)
    {
        if (configuration.IsStrictSecurityMode() && configuration.PublicOriginUri() is null)
        {
            throw new InvalidOperationException(
                $"{ModeKey}=Strict requires IdentityServer:PublicOrigin (the public URL of the server, e.g. https://auth.example.com). " +
                $"Set IdentityServer:PublicOrigin or use {ModeKey}=Compatible.");
        }
    }
}
