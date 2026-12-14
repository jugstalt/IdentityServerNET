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

/// <param name="Id">Stable identifier of the check.</param>
/// <param name="Status">Risk: Ok, Info (recommendation) or Warning.</param>
/// <param name="Title">Short name of the checked topic.</param>
/// <param name="ConfigKey">The configuration key(s) concerned (null if none).</param>
/// <param name="CurrentValue">The effective value / behaviour right now.</param>
/// <param name="RecommendedValue">What should be configured (null if nothing to do).</param>
/// <param name="Description">Why it matters and what to do.</param>
/// <param name="Details">Runtime observations or further values (e.g. hosts seen).</param>
public record SecurityCheckResult(
    string Id,
    SecurityCheckStatus Status,
    string Title,
    string? ConfigKey,
    string CurrentValue,
    string? RecommendedValue,
    string Description,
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

    private const string NotSet = "(not set)";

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

        // stable order within a status: the order of the checks
        return results
            .Select((r, i) => (r, i))
            .OrderByDescending(x => x.r.Status)
            .ThenBy(x => x.i)
            .Select(x => x.r)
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
            logger.Log(level, "Security check: {Title} - {Description} [{ConfigKey}: current {Current}, recommended {Recommended}]",
                result.Title,
                result.Description,
                result.ConfigKey ?? "-",
                result.CurrentValue,
                result.RecommendedValue ?? "-");
        }
    }

    private bool IsStrict => _configuration.IsStrictSecurityMode();

    private string? Value(string key)
    {
        var value = _configuration[key];
        return String.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private static string ListValue(IEnumerable<string> values)
    {
        var list = values.ToList();
        return list.Count == 0 ? NotSet : String.Join(", ", list);
    }

    private SecurityCheckResult ModeCheck()
    {
        var configured = Value(SecurityModeExtensions.ModeKey);
        var current = configured is null ? $"{NotSet} = Compatible" : _configuration.SecurityMode().ToString();

        return IsStrict
            ? new("mode", SecurityCheckStatus.Ok, "Security mode", SecurityModeExtensions.ModeKey,
                current, null,
                "Missing settings fall back to the strict values.")
            : new("mode", SecurityCheckStatus.Info, "Security mode", SecurityModeExtensions.ModeKey,
                current, "Strict",
                "Missing settings fall back to values that keep existing installations working, but are less strict. " +
                "Resolve the other points on this page first, then switch to Strict.");
    }

    private SecurityCheckResult PublicOriginCheck()
    {
        const string key = "IdentityServer:PublicOrigin";

        return _configuration.PublicOriginUri() is null
            ? new("public-origin", SecurityCheckStatus.Warning, "Public origin", key,
                Value(key) ?? NotSet, "https://<public host of this server>",
                "Links in e-mails are built from the request, host filtering is disabled and the issuer is derived from the request. " +
                "Set it to the URL users and clients use (with path, if the server runs under a path).")
            : new("public-origin", SecurityCheckStatus.Ok, "Public origin", key,
                Value(key)!, null,
                "Links in e-mails, host filtering and the issuer use this value.");
    }

    private SecurityCheckResult TrustedProxiesCheck()
    {
        const string key = ForwardedHeadersExtensions.SectionKey + ":KnownNetworks, KnownProxies";
        var section = _configuration.GetSection(ForwardedHeadersExtensions.SectionKey);

        if (_configuration.TrustAllProxies())
        {
            return new("trusted-proxies", SecurityCheckStatus.Warning, "Trusted proxies",
                ForwardedHeadersExtensions.SectionKey + ":TrustAllProxies",
                "true", "remove; set KnownNetworks / KnownProxies",
                "X-Forwarded-For/-Proto/-Host are accepted from every client: clients can fake their IP address " +
                "(rate limiting, bot detection) and the request host.");
        }

        if (_configuration.HasExplicitTrustedProxies())
        {
            var configured = ForwardedHeadersExtensions.ReadList(section.GetSection("KnownNetworks"))
                .Concat(ForwardedHeadersExtensions.ReadList(section.GetSection("KnownProxies")));

            return new("trusted-proxies", SecurityCheckStatus.Ok, "Trusted proxies", key,
                ListValue(configured), null,
                "Forwarded headers are accepted from loopback and these addresses only.");
        }

        return IsStrict
            ? new("trusted-proxies", SecurityCheckStatus.Ok, "Trusted proxies", key,
                $"{NotSet} = loopback only", null,
                "Forwarded headers are accepted from loopback only. Behind a reverse proxy on another host, configure its network or address.")
            : new("trusted-proxies", SecurityCheckStatus.Info, "Trusted proxies", key,
                $"{NotSet} = loopback + {String.Join(", ", ForwardedHeadersExtensions.PrivateNetworks)}",
                "network or address of your reverse proxy, e.g. 10.244.0.0/16",
                "Every host in the private networks can fake client IP addresses. Trust only your reverse proxy, as narrowly as possible. " +
                "Without a reverse proxy, any value (e.g. 127.0.0.1) turns the private networks off.");
    }

    private SecurityCheckResult UntrustedForwardersCheck()
    {
        const string key = ForwardedHeadersExtensions.SectionKey + ":KnownNetworks, KnownProxies";
        var forwarders = _observations.UntrustedForwarders;

        return forwarders.Count == 0
            ? new("untrusted-forwarders", SecurityCheckStatus.Ok, "Forwarded headers from untrusted addresses (observed)", key,
                "none observed", null,
                "No request with X-Forwarded-* headers from an untrusted address since the start of this instance.")
            : new("untrusted-forwarders", SecurityCheckStatus.Warning, "Forwarded headers from untrusted addresses (observed)", key,
                $"{forwarders.Count} address(es), see details", "add your reverse proxy's address",
                "Requests with X-Forwarded-* headers came from addresses that are not trusted proxies; the headers were ignored. " +
                "If one of them is your reverse proxy, the server sees the proxy's address instead of the client's and http instead of https.",
                Describe(forwarders));
    }

    private SecurityCheckResult HostFilterCheck()
    {
        const string key = "IdentityServer:AllowedHosts";
        var configured = ForwardedHeadersExtensions.ReadList(_configuration.GetSection(key)).ToList();
        var current = configured.Count == 0 ? NotSet : String.Join(", ", configured);

        if (PublicOriginHostFilteringMiddleware.GetAllowedHosts(_configuration) is null)
        {
            var reason = _configuration.PublicOriginUri() is null
                ? "Host filtering is off because PublicOrigin is not set."
                : "Host filtering is off (AllowedHosts contains \"*\" or ASP.NET Core's AllowedHosts filter is used).";

            return new("host-filter", SecurityCheckStatus.Info, "Host filtering", key,
                current + " = off", "internal host names only, e.g. identityserver",
                reason);
        }

        var foreignHosts = _observations.ForeignHosts;

        if (PublicOriginHostFilteringMiddleware.IsReportOnly(_configuration))
        {
            return new("host-filter", SecurityCheckStatus.Info, "Host filtering", key,
                $"{current} = report-only",
                foreignHosts.Count == 0 ? "internal host names, if any" : "the legitimate hosts from the details",
                "Requests for other host names than the PublicOrigin host are not rejected. " +
                (foreignHosts.Count == 0
                    ? "None observed since the start of this instance. "
                    : "Observed host names are listed below - add legitimate ones (e.g. internal service names). ") +
                "Host filtering blocks once AllowedHosts is set or the mode is Strict; PublicOrigin and localhost are always allowed.",
                Describe(foreignHosts));
        }

        return foreignHosts.Count == 0
            ? new("host-filter", SecurityCheckStatus.Ok, "Host filtering", key,
                $"{current} = blocking", null,
                "Requests for unknown host names are rejected.")
            : new("host-filter", SecurityCheckStatus.Info, "Host filtering", key,
                $"{current} = blocking", "add legitimate hosts from the details",
                "Requests for unknown host names are rejected. Rejected host names are listed below.",
                Describe(foreignHosts));
    }

    private SecurityCheckResult IssuerCheck()
    {
        const string key = "IdentityServer:IssuerUri";

        var explicitIssuer = _configuration.ExplicitIssuerUri();
        if (explicitIssuer is not null)
        {
            return new("issuer", SecurityCheckStatus.Ok, "Issuer", key,
                explicitIssuer, null,
                "The issuer of all tokens is fixed.");
        }

        var expected = _configuration.IdentityServerIssuerUri();
        if (IsStrict)
        {
            return new("issuer", SecurityCheckStatus.Ok, "Issuer", key,
                $"{NotSet} = {expected}", null,
                "The issuer of all tokens is PublicOrigin.");
        }

        var observed = _observations.RequestIssuers;
        var differing = observed.Where(o => !String.Equals(o.Value, expected, StringComparison.Ordinal)).ToList();
        var recommended = observed.Count == 1 ? observed[0].Value : "the issuer your clients expect" + (expected is null ? "" : $" (e.g. {expected})");

        if (differing.Count > 0)
        {
            return new("issuer", SecurityCheckStatus.Warning, "Issuer", key,
                $"{NotSet} = derived from request", recommended,
                $"The issuer derived from requests (details) differs from the value Strict mode would use ({expected ?? "-"}). " +
                "Clients reject tokens with a different issuer: pin the issuer your clients currently expect before switching to Strict.",
                Describe(observed));
        }

        return new("issuer", SecurityCheckStatus.Info, "Issuer", key,
            $"{NotSet} = derived from request", recommended,
            "The issuer is derived from the request host, which a caller can influence. " +
            (observed.Count > 0 ? "It currently matches PublicOrigin." : "No protocol requests observed yet."),
            Describe(observed));
    }

    private SecurityCheckResult InlineScriptsCheck()
        => _configuration.AllowInlineScripts()
            ? new("inline-scripts", SecurityCheckStatus.Warning, "Inline scripts", SecurityModeExtensions.AllowInlineScriptsKey,
                "true", "false (remove)",
                "The Content Security Policy allows inline JavaScript ('unsafe-inline'), so injected HTML could execute script. " +
                "Move the JavaScript of custom views into .js files.")
            : new("inline-scripts", SecurityCheckStatus.Ok, "Inline scripts", SecurityModeExtensions.AllowInlineScriptsKey,
                Value(SecurityModeExtensions.AllowInlineScriptsKey) ?? $"{NotSet} = false", null,
                "The Content Security Policy blocks inline JavaScript.");

    private SecurityCheckResult DevelopmentCheck()
    {
        const string key = "ASPNETCORE_ENVIRONMENT";

        if (!_environment.IsDevelopment())
        {
            return new("environment", SecurityCheckStatus.Ok, "Environment", key,
                _environment.EnvironmentName, null,
                "Not running in Development.");
        }

        var warnings = _configuration.DevelopmentExposureWarnings(isDevelopment: true);
        return warnings.Count > 0
            ? new("environment", SecurityCheckStatus.Warning, "Environment", key,
                _environment.EnvironmentName, "Production",
                "Development shows detailed error pages, logs personal data and sends no HSTS header. Never run a reachable server in Development.",
                warnings)
            : new("environment", SecurityCheckStatus.Info, "Environment", key,
                _environment.EnvironmentName, "Production (for any reachable server)",
                "Fine for local development (PublicOrigin is local).");
    }

    private SecurityCheckResult SeedingCheck()
    {
        const string key = DeploymentSafetyExtensions.MigrationsEnabledKey;
        var enabled = _configuration.MigrationsEnabled(_environment.IsDevelopment());
        var current = Value(key) ?? $"{NotSet} = {(enabled ? "on (Development)" : "off")}";

        return enabled && !_environment.IsDevelopment()
            ? new("seeding", SecurityCheckStatus.Info, "Seeding", key,
                current, "false (once the configuration is complete)",
                "Seeding from the configuration runs on every start.")
            : new("seeding", SecurityCheckStatus.Ok, "Seeding", key,
                current, null,
                enabled ? "Seeding runs in Development only." : "Seeding is off.");
    }

    private SecurityCheckResult ObsoleteKeysCheck()
    {
        var present = ObsoleteKeys.Where(k => Value(k) is not null).ToList();

        return present.Count == 0
            ? new("obsolete-keys", SecurityCheckStatus.Ok, "Obsolete settings", null,
                "none set", null,
                "No obsolete settings found.")
            : new("obsolete-keys", SecurityCheckStatus.Info, "Obsolete settings", String.Join(", ", present),
                "set", "remove",
                "These settings have no effect. Forwarded headers are configured with IdentityServer:ForwardedHeaders, " +
                "HTTPS redirection with IdentityServer:UseHttpsRedirection.");
    }

    private async Task<SecurityCheckResult> SigningCertificateCheckAsync()
    {
        const string title = "Signing certificate";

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
            return new("signing-certificate", SecurityCheckStatus.Ok, title, null,
                "no certificate-based key", null,
                "No certificate-based signing key found to check.");
        }

        var current = $"created {oldest:yyyy-MM-dd}";

        if (oldest >= SecurityReleaseDate)
        {
            return new("signing-certificate", SecurityCheckStatus.Ok, title, null,
                current, null,
                "Created after the security release.");
        }

        return _configuration.DenyRegisterAccount()
            ? new("signing-certificate", SecurityCheckStatus.Ok, title, null,
                current, null,
                "Created before the security release; self-registration is disabled.")
            : new("signing-certificate", SecurityCheckStatus.Info, title, null,
                current, $"renew (created after {SecurityReleaseDate:yyyy-MM-dd})",
                "Created before the security release while self-registration is enabled. Renewing the certificate invalidates all tokens " +
                "issued by older versions (all sessions and tokens expire once).");
    }

    private static IReadOnlyList<string> Describe(IEnumerable<SecurityObservations.Observation> observations)
        => observations
            .Select(o => $"{o.Value} ({o.Count}x, last {o.LastSeen:yyyy-MM-dd HH:mm} UTC)")
            .ToList();
}
