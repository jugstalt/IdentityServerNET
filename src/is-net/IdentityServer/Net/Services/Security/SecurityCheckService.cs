#nullable enable

using IdentityServer.Net.Middleware;
using IdentityServer4.Services;
using IdentityServerNET.Extensions;
using IdentityServerNET.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace IdentityServerNET.Services.Security;

public enum SecurityCheckStatus
{
    Ok = 0,
    Info = 1,
    Warning = 2
}

public record SecurityCheckResult(
    string Id,
    SecurityCheckStatus Status,
    string Title,
    string Description,
    string? ConfigKey = null,
    IReadOnlyList<string>? Details = null);

/// <summary>
/// Evaluates the configuration (and the runtime <see cref="SecurityObservations"/>) for settings that
/// should be tightened. Shown to the system administrator on the admin "Security check" page; the
/// static findings are also logged once at startup.
/// </summary>
public class SecurityCheckService
{
    public const string DocumentationUrl =
        "https://docs.gviewonline.com/other/identityserver-net/en/getting-started/upgrade-security-release.html";

    /// <summary>
    /// Signing certificates created before this date were in use while older versions were running.
    /// </summary>
    public static readonly DateTime SecurityReleaseDate = new(2026, 12, 13, 0, 0, 0, DateTimeKind.Utc);

    private static readonly string[] ObsoleteKeys =
    [
        "IdentityServer:AddXForwardedProtoMiddleware",
        "IdentityServer:Configure:AddXForwardedProtoMiddleware",
        "IdentityServer:Configure:UseHttpsRedirection"
    ];

    private readonly IConfiguration _configuration;
    private readonly IHostEnvironment _environment;
    private readonly SecurityObservations _observations;
    private readonly IKeyMaterialService? _keyMaterialService;

    public SecurityCheckService(
        IConfiguration configuration,
        IHostEnvironment environment,
        SecurityObservations observations,
        IKeyMaterialService? keyMaterialService = null)
    {
        _configuration = configuration;
        _environment = environment;
        _observations = observations;
        _keyMaterialService = keyMaterialService;
    }

    public async Task<IReadOnlyList<SecurityCheckResult>> GetResultsAsync()
    {
        var results = StaticChecks().ToList();
        results.Add(await SigningCertificateCheckAsync());

        return results
            .OrderByDescending(r => r.Status)
            .ToList();
    }

    /// <summary>
    /// Checks that need neither runtime observations nor services that are resolved per request.
    /// </summary>
    public IEnumerable<SecurityCheckResult> StaticChecks()
    {
        yield return ModeCheck();
        yield return PublicOriginCheck();
        yield return TrustedProxiesCheck();
        yield return UntrustedForwardersCheck();
        yield return HostFilterCheck();
        yield return IssuerCheck();
        yield return InlineScriptsCheck();
        yield return DevelopmentCheck();
        yield return SeedingCheck();
        yield return ObsoleteKeysCheck();
    }

    public void LogStartupFindings(ILogger logger)
    {
        // "environment" is already reported by Program.cs (DevelopmentExposureWarnings)
        foreach (var result in StaticChecks().Where(r => r.Status != SecurityCheckStatus.Ok && r.Id != "environment"))
        {
            var level = result.Status == SecurityCheckStatus.Warning ? LogLevel.Warning : LogLevel.Information;
            logger.Log(level, "Security check: {Title} - {Description}{ConfigKey}",
                result.Title,
                result.Description,
                result.ConfigKey is null ? "" : $" ({result.ConfigKey})");
        }
    }

    private bool IsStrict => _configuration.IsStrictSecurityMode();

    private SecurityCheckResult ModeCheck()
        => IsStrict
            ? new("mode", SecurityCheckStatus.Ok, "Security mode",
                "Strict: missing settings fall back to the strict values.", SecurityModeExtensions.ModeKey)
            : new("mode", SecurityCheckStatus.Info, "Security mode",
                "Compatible: missing settings fall back to values that keep existing installations working, but are less strict. " +
                "Resolve the other points on this page, then set the mode to Strict.",
                SecurityModeExtensions.ModeKey);

    private SecurityCheckResult PublicOriginCheck()
        => _configuration.PublicOriginUri() is null
            ? new("public-origin", SecurityCheckStatus.Warning, "Public origin",
                "Not set. Links in e-mails are built from the request, host filtering is disabled and the issuer is derived from the request. " +
                "Set it to the URL users and clients use (e.g. https://auth.example.com).",
                "IdentityServer:PublicOrigin")
            : new("public-origin", SecurityCheckStatus.Ok, "Public origin",
                $"Set to {_configuration["IdentityServer:PublicOrigin"]}.", "IdentityServer:PublicOrigin");

    private SecurityCheckResult TrustedProxiesCheck()
    {
        const string key = "IdentityServer:ForwardedHeaders:KnownProxies / KnownNetworks";

        if (_configuration.TrustAllProxies())
        {
            return new("trusted-proxies", SecurityCheckStatus.Warning, "Trusted proxies",
                "TrustAllProxies is enabled: X-Forwarded-For/-Proto/-Host are accepted from every client, so clients can fake their IP address " +
                "(rate limiting, bot detection) and the request host. Configure the addresses of your reverse proxies instead.",
                "IdentityServer:ForwardedHeaders:TrustAllProxies");
        }

        if (_configuration.HasExplicitTrustedProxies())
        {
            return new("trusted-proxies", SecurityCheckStatus.Ok, "Trusted proxies",
                "Forwarded headers are accepted from loopback and the configured proxies only.", key);
        }

        return IsStrict
            ? new("trusted-proxies", SecurityCheckStatus.Ok, "Trusted proxies",
                "Forwarded headers are accepted from loopback only.", key)
            : new("trusted-proxies", SecurityCheckStatus.Info, "Trusted proxies",
                "Not configured: forwarded headers are accepted from loopback and all private networks (" +
                String.Join(", ", ForwardedHeadersExtensions.PrivateNetworks) + "). " +
                "Every host in these networks can fake client IP addresses. Configure the network or addresses of your reverse proxy as narrowly as possible.",
                key);
    }

    private SecurityCheckResult UntrustedForwardersCheck()
    {
        var forwarders = _observations.UntrustedForwarders;

        return forwarders.Count == 0
            ? new("untrusted-forwarders", SecurityCheckStatus.Ok, "Forwarded headers from untrusted addresses",
                "None observed since the start of this instance.")
            : new("untrusted-forwarders", SecurityCheckStatus.Warning, "Forwarded headers from untrusted addresses",
                "Requests with X-Forwarded-* headers came from addresses that are not trusted proxies; the headers were ignored. " +
                "If one of them is your reverse proxy, add it to KnownProxies or KnownNetworks - otherwise the server sees the proxy's address " +
                "instead of the client's and http instead of https.",
                "IdentityServer:ForwardedHeaders:KnownProxies / KnownNetworks",
                Describe(forwarders));
    }

    private SecurityCheckResult HostFilterCheck()
    {
        const string key = "IdentityServer:AllowedHosts";

        if (PublicOriginHostFilteringMiddleware.GetAllowedHosts(_configuration) is null)
        {
            var reason = _configuration.PublicOriginUri() is null
                ? "disabled because PublicOrigin is not set"
                : "disabled (AllowedHosts contains \"*\" or ASP.NET Core's AllowedHosts filter is used)";

            return new("host-filter", SecurityCheckStatus.Info, "Host filtering",
                $"Host filtering is {reason}.", key);
        }

        var foreignHosts = _observations.ForeignHosts;

        if (PublicOriginHostFilteringMiddleware.IsReportOnly(_configuration))
        {
            return new("host-filter", SecurityCheckStatus.Info, "Host filtering",
                "Report-only: requests for other host names than the PublicOrigin host are not rejected. " +
                (foreignHosts.Count == 0
                    ? "No such requests observed since the start of this instance. "
                    : "Add the legitimate hosts listed below (e.g. internal service names) to AllowedHosts. ") +
                "Host filtering blocks once AllowedHosts is set or the mode is Strict.",
                key,
                Describe(foreignHosts));
        }

        return foreignHosts.Count == 0
            ? new("host-filter", SecurityCheckStatus.Ok, "Host filtering",
                "Requests for unknown host names are rejected.", key)
            : new("host-filter", SecurityCheckStatus.Info, "Host filtering",
                "Requests for unknown host names are rejected. Rejected hosts are listed below - add legitimate ones to AllowedHosts.",
                key,
                Describe(foreignHosts));
    }

    private SecurityCheckResult IssuerCheck()
    {
        const string key = "IdentityServer:IssuerUri";

        var explicitIssuer = _configuration.ExplicitIssuerUri();
        if (explicitIssuer is not null)
        {
            return new("issuer", SecurityCheckStatus.Ok, "Issuer", $"Fixed: {explicitIssuer}.", key);
        }

        var expected = _configuration.IdentityServerIssuerUri();
        if (IsStrict)
        {
            return new("issuer", SecurityCheckStatus.Ok, "Issuer", $"Fixed from PublicOrigin: {expected}.", key);
        }

        var observed = _observations.RequestIssuers;
        var differing = observed.Where(o => !String.Equals(o.Value, expected, StringComparison.Ordinal)).ToList();

        if (differing.Count > 0)
        {
            return new("issuer", SecurityCheckStatus.Warning, "Issuer",
                "The issuer is derived from the request and differs from the value Strict mode would use (" + (expected ?? "-") + "). " +
                "Clients reject tokens with a different issuer: set IssuerUri to the issuer your clients currently expect (listed below) before switching to Strict.",
                key,
                Describe(observed));
        }

        return new("issuer", SecurityCheckStatus.Info, "Issuer",
            "Not fixed: the issuer is derived from the request host, which a caller can influence. " +
            (observed.Count > 0
                ? "It currently matches PublicOrigin. "
                : "") +
            "Set IssuerUri to the issuer your clients expect.",
            key,
            Describe(observed));
    }

    private SecurityCheckResult InlineScriptsCheck()
        => _configuration.AllowInlineScripts()
            ? new("inline-scripts", SecurityCheckStatus.Warning, "Inline scripts",
                "The Content Security Policy allows inline JavaScript ('unsafe-inline'). Injected HTML could execute script. " +
                "Move the JavaScript of custom views into .js files and remove this setting.",
                SecurityModeExtensions.AllowInlineScriptsKey)
            : new("inline-scripts", SecurityCheckStatus.Ok, "Inline scripts",
                "The Content Security Policy blocks inline JavaScript.", SecurityModeExtensions.AllowInlineScriptsKey);

    private SecurityCheckResult DevelopmentCheck()
    {
        if (!_environment.IsDevelopment())
        {
            return new("environment", SecurityCheckStatus.Ok, "Environment", $"{_environment.EnvironmentName}.", "ASPNETCORE_ENVIRONMENT");
        }

        var warnings = _configuration.DevelopmentExposureWarnings(isDevelopment: true);
        return warnings.Count > 0
            ? new("environment", SecurityCheckStatus.Warning, "Environment",
                "Running in Development: detailed error pages, logging of personal data and no HSTS. Never run a reachable server in Development.",
                "ASPNETCORE_ENVIRONMENT",
                warnings)
            : new("environment", SecurityCheckStatus.Info, "Environment",
                "Running in Development (local PublicOrigin). Use Production for any reachable server.",
                "ASPNETCORE_ENVIRONMENT");
    }

    private SecurityCheckResult SeedingCheck()
        => _configuration.MigrationsEnabled(_environment.IsDevelopment()) && !_environment.IsDevelopment()
            ? new("seeding", SecurityCheckStatus.Info, "Seeding",
                "Seeding from the configuration runs on every start. Disable it once the configuration is complete.",
                DeploymentSafetyExtensions.MigrationsEnabledKey)
            : new("seeding", SecurityCheckStatus.Ok, "Seeding",
                "No seeding outside Development.", DeploymentSafetyExtensions.MigrationsEnabledKey);

    private SecurityCheckResult ObsoleteKeysCheck()
    {
        var present = ObsoleteKeys.Where(k => !String.IsNullOrWhiteSpace(_configuration[k])).ToList();

        return present.Count == 0
            ? new("obsolete-keys", SecurityCheckStatus.Ok, "Obsolete settings", "None set.")
            : new("obsolete-keys", SecurityCheckStatus.Info, "Obsolete settings",
                "These settings have no effect and can be removed. Forwarded headers are configured with IdentityServer:ForwardedHeaders, " +
                "HTTPS redirection with IdentityServer:UseHttpsRedirection.",
                Details: present);
    }

    private async Task<SecurityCheckResult> SigningCertificateCheckAsync()
    {
        const string title = "Signing certificate";

        if (_configuration.DenyRegisterAccount())
        {
            return new("signing-certificate", SecurityCheckStatus.Ok, title, "Self-registration is disabled.");
        }

        DateTime? oldest = null;
        try
        {
            if (_keyMaterialService is not null)
            {
                foreach (var credentials in await _keyMaterialService.GetAllSigningCredentialsAsync())
                {
                    if (credentials.Key is X509SecurityKey x509 && x509.Certificate is not null)
                    {
                        var notBefore = x509.Certificate.NotBefore.ToUniversalTime();
                        oldest = oldest is null || notBefore < oldest ? notBefore : oldest;
                    }
                }
            }
        }
        catch (Exception)
        {
            // informational check only
        }

        if (oldest is null)
        {
            return new("signing-certificate", SecurityCheckStatus.Ok, title, "No certificate-based signing key found to check.");
        }

        return oldest < SecurityReleaseDate
            ? new("signing-certificate", SecurityCheckStatus.Info, title,
                $"The signing certificate was created on {oldest:yyyy-MM-dd}, before the {SecurityReleaseDate:yyyy-MM-dd} security release, and self-registration is enabled. " +
                "Renewing the certificate is recommended: it invalidates all tokens issued by older versions (all sessions and tokens expire once).")
            : new("signing-certificate", SecurityCheckStatus.Ok, title, $"Created on {oldest:yyyy-MM-dd}.");
    }

    private static IReadOnlyList<string> Describe(IEnumerable<SecurityObservations.Observation> observations)
        => observations
            .Select(o => $"{o.Value} ({o.Count}x, last {o.LastSeen:yyyy-MM-dd HH:mm} UTC)")
            .ToList();
}
