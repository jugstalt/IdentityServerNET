#nullable enable

using Microsoft.Extensions.Configuration;
using System;
using System.Collections.Generic;
using System.Net;

namespace IdentityServerNET.Extensions;

/// <summary>
/// Deployment-safety decisions taken at startup (security finding H6): seeding is decoupled from
/// the Development environment, and running in Development on a non-local PublicOrigin is reported.
/// </summary>
static public class DeploymentSafetyExtensions
{
    public const string MigrationsEnabledKey = "IdentityServer:Migrations:Enabled";

    /// <summary>
    /// Whether the configuration-driven seeding (<c>DevMigrationService</c>: clients, resources,
    /// roles, users from <c>IdentityServer:Migrations</c>) runs on startup.
    /// <c>IdentityServer:Migrations:Enabled</c> decides when set ("true"/"false"); when it is not
    /// set, seeding stays on in Development only (the previous behavior), so existing local setups
    /// keep working while production deployments can opt in without running in Development.
    /// </summary>
    static public bool MigrationsEnabled(this IConfiguration configuration, bool isDevelopment)
    {
        var value = configuration[MigrationsEnabledKey];

        if (bool.TryParse(value?.Trim(), out var enabled))
        {
            return enabled;
        }

        return isDevelopment;
    }

    /// <summary>
    /// True when <c>IdentityServer:PublicOrigin</c> is set, absolute and points to a loopback host
    /// (localhost, *.localhost, 127.0.0.0/8, ::1).
    /// </summary>
    static public bool PublicOriginIsLoopback(this IConfiguration configuration)
    {
        if (!Uri.TryCreate(configuration["IdentityServer:PublicOrigin"], UriKind.Absolute, out var uri))
        {
            return false;
        }

        var host = uri.Host.Trim('[', ']');

        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return IPAddress.TryParse(host, out var address) && IPAddress.IsLoopback(address);
    }

    /// <summary>
    /// Startup warnings for an insecure Development setup. Empty outside Development.
    /// <para>
    /// Deliberately warnings and not a startup abort: Development is legitimately used on
    /// non-loopback hosts (dev container image, Aspire, a LAN test box), and the shipped
    /// deployment templates no longer run in Development, so an abort would break development
    /// setups without protecting the templates any further.
    /// </para>
    /// </summary>
    static public IReadOnlyList<string> DevelopmentExposureWarnings(this IConfiguration configuration, bool isDevelopment)
    {
        var warnings = new List<string>();

        if (!isDevelopment)
        {
            return warnings;
        }

        var publicOrigin = configuration["IdentityServer:PublicOrigin"];
        var exposed = !String.IsNullOrWhiteSpace(publicOrigin) && !configuration.PublicOriginIsLoopback();

        if (exposed)
        {
            warnings.Add(
                $"SECURITY: ASPNETCORE_ENVIRONMENT=Development while IdentityServer:PublicOrigin ({publicOrigin}) is not a local address. " +
                "Development mode shows detailed exception pages (stack traces), logs personally identifiable information (ShowPII) and sends no HSTS header. " +
                "Never expose a Development instance publicly - set ASPNETCORE_ENVIRONMENT=Production " +
                $"(use {MigrationsEnabledKey}=true to keep seeding).");
        }

        var adminUsername = configuration["IdentityServer:AdminUsername"];
        if (!String.IsNullOrWhiteSpace(adminUsername))
        {
            warnings.Add(
                $"SECURITY: IdentityServer:AdminUsername ('{adminUsername}') is set in Development: all admin policies only check the user name " +
                "instead of the administrator roles." +
                (exposed ? " Combined with a non-local PublicOrigin this is unsafe - remove IdentityServer:AdminUsername." : ""));
        }

        return warnings;
    }
}
