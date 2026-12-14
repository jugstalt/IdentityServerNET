#nullable enable

using IdentityServer4.Configuration;
using IdentityServerNET.Extensions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;

namespace IdentityServerNET.Extensions.DependencyInjection;

/// <summary>
/// Reverse-proxy related configuration (security finding C2).
///
/// <c>X-Forwarded-For/-Proto/-Host</c> are only honoured when the request comes from a trusted
/// proxy. Loopback is always trusted. When neither <c>KnownProxies</c> nor <c>KnownNetworks</c> is
/// configured, <c>IdentityServer:Security:Mode=Compatible</c> (default) additionally trusts the private
/// networks (<see cref="PrivateNetworks"/>) so existing installations behind a reverse proxy keep
/// working; <c>Strict</c> trusts loopback only. Further proxies are configured with
/// <list type="bullet">
///   <item><c>IdentityServer:ForwardedHeaders:KnownProxies</c> - IP addresses</item>
///   <item><c>IdentityServer:ForwardedHeaders:KnownNetworks</c> - CIDR networks (e.g. 10.0.0.0/8)</item>
///   <item><c>IdentityServer:ForwardedHeaders:ForwardLimit</c> - number of proxy hops to process (default 1)</item>
///   <item><c>IdentityServer:ForwardedHeaders:TrustAllProxies=true</c> - legacy behaviour, trusts every
///   client (insecure, logged as warning)</item>
/// </list>
/// Lists can be given as configuration arrays or as one string separated by <c>,</c> or <c>;</c>
/// (convenient for environment variables).
/// </summary>
static public class ForwardedHeadersExtensions
{
    public const string SectionKey = "IdentityServer:ForwardedHeaders";
    public const string LoggerCategory = "IdentityServerNET.ForwardedHeaders";

    /// <summary>
    /// Networks trusted by default in Compatible mode: RFC 1918 (IPv4) and unique local IPv6
    /// addresses - Docker, Kubernetes and typical reverse proxies. Clients from the internet cannot
    /// spoof forwarded headers; hosts inside these networks can.
    /// </summary>
    public static readonly string[] PrivateNetworks = ["10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "fc00::/7"];

    static public IServiceCollection AddIdentityServerForwardedHeaders(this IServiceCollection services)
    {
        services.AddOptions<ForwardedHeadersOptions>()
            .Configure<IConfiguration, ILoggerFactory>((options, configuration, loggerFactory)
                => options.ApplyIdentityServerConfiguration(configuration, loggerFactory.CreateLogger(LoggerCategory)));

        // Strict: the issuer must not be derived from the (caller controllable) request host.
        // Compatible: only an explicit IdentityServer:IssuerUri is applied, otherwise the issuer is
        // derived from the request as in earlier versions (reported on the security check page).
        services.AddOptions<IdentityServerOptions>()
            .Configure<IConfiguration>((options, configuration) =>
            {
                var issuerUri = configuration.IsStrictSecurityMode()
                    ? configuration.IdentityServerIssuerUri()
                    : configuration.ExplicitIssuerUri();
                if (issuerUri is not null)
                {
                    options.IssuerUri = issuerUri;
                }
            });

        return services;
    }

    static public ForwardedHeadersOptions ApplyIdentityServerConfiguration(
        this ForwardedHeadersOptions options,
        IConfiguration configuration,
        ILogger? logger = null)
    {
        logger ??= NullLogger.Instance;
        var section = configuration.GetSection(SectionKey);

        options.ForwardedHeaders =
            ForwardedHeaders.XForwardedFor |
            ForwardedHeaders.XForwardedProto |
            ForwardedHeaders.XForwardedHost;

        if (int.TryParse(section["ForwardLimit"], out var forwardLimit) && forwardLimit > 0)
        {
            options.ForwardLimit = forwardLimit;
        }

        if ("true".Equals(section["TrustAllProxies"], StringComparison.OrdinalIgnoreCase))
        {
            options.KnownIPNetworks.Clear();
            options.KnownProxies.Clear();

            logger.LogWarning(
                "{Key}:TrustAllProxies=true - X-Forwarded-For/-Proto/-Host are accepted from ANY client. " +
                "Clients can spoof their IP address (rate limiting, bot detection) and the request host/scheme. " +
                "Configure {Key}:KnownProxies or {Key}:KnownNetworks instead.",
                SectionKey, SectionKey, SectionKey);

            return options;
        }

        // Loopback (127.0.0.0/8, ::1) stays trusted: ASP.NET Core's defaults are kept.
        var configured = false;
        foreach (var entry in ReadList(section.GetSection("KnownProxies")))
        {
            if (IPAddress.TryParse(entry, out var address))
            {
                options.KnownProxies.Add(address);
                configured = true;
            }
            else
            {
                logger.LogWarning("Ignoring invalid {Key}:KnownProxies entry '{Entry}' (expected an IP address).", SectionKey, entry);
            }
        }

        foreach (var entry in ReadList(section.GetSection("KnownNetworks")))
        {
            if (System.Net.IPNetwork.TryParse(entry, out var network))
            {
                options.KnownIPNetworks.Add(network);
                configured = true;
            }
            else
            {
                logger.LogWarning("Ignoring invalid {Key}:KnownNetworks entry '{Entry}' (expected CIDR notation, e.g. 10.0.0.0/8).", SectionKey, entry);
            }
        }

        if (!configured && !configuration.IsStrictSecurityMode())
        {
            foreach (var network in PrivateNetworks)
            {
                options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network));
            }
        }

        return options;
    }

    /// <summary>
    /// True when <c>KnownProxies</c> or <c>KnownNetworks</c> has at least one entry.
    /// </summary>
    static public bool HasExplicitTrustedProxies(this IConfiguration configuration)
    {
        var section = configuration.GetSection(SectionKey);
        return ReadList(section.GetSection("KnownProxies")).Any() || ReadList(section.GetSection("KnownNetworks")).Any();
    }

    static public bool TrustAllProxies(this IConfiguration configuration)
        => "true".Equals(configuration.GetSection(SectionKey)["TrustAllProxies"], StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether forwarded headers from <paramref name="remoteAddress"/> are applied with these options
    /// (same rules as ASP.NET Core's ForwardedHeadersMiddleware: no known proxies/networks = all trusted).
    /// </summary>
    static public bool IsTrustedProxy(this ForwardedHeadersOptions options, IPAddress? remoteAddress)
    {
        if (options.KnownProxies.Count == 0 && options.KnownIPNetworks.Count == 0)
        {
            return true;
        }

        if (remoteAddress is null)
        {
            return false;
        }

        if (remoteAddress.IsIPv4MappedToIPv6)
        {
            remoteAddress = remoteAddress.MapToIPv4();
        }

        return options.KnownProxies.Contains(remoteAddress) ||
               options.KnownIPNetworks.Any(n => n.Contains(remoteAddress));
    }

    /// <summary>
    /// <c>IdentityServer:IssuerUri</c> if set, otherwise null.
    /// </summary>
    static public string? ExplicitIssuerUri(this IConfiguration configuration)
    {
        var explicitIssuer = configuration["IdentityServer:IssuerUri"];
        return String.IsNullOrWhiteSpace(explicitIssuer) ? null : explicitIssuer.Trim();
    }

    /// <summary>
    /// The issuer URI to use: <c>IdentityServer:IssuerUri</c> if set, otherwise
    /// <c>IdentityServer:PublicOrigin</c> (without trailing slash). Null if neither is configured,
    /// in which case IdentityServer4 falls back to the request URL.
    /// </summary>
    static public string? IdentityServerIssuerUri(this IConfiguration configuration)
    {
        var explicitIssuer = configuration["IdentityServer:IssuerUri"];
        if (!String.IsNullOrWhiteSpace(explicitIssuer))
        {
            return explicitIssuer.Trim();
        }

        return configuration.PublicOriginUri()?.GetLeftPart(UriPartial.Path).TrimEnd('/');
    }

    /// <summary>
    /// Reads a list from a configuration section: either array children
    /// (<c>Key:0</c>, <c>Key:1</c>, ...) or a single value separated by ',' or ';'.
    /// </summary>
    static public IEnumerable<string> ReadList(IConfigurationSection section)
    {
        var values = section.GetChildren().Select(c => c.Value).ToList();
        values.Add(section.Value);

        return values
            .Where(v => !String.IsNullOrWhiteSpace(v))
            .SelectMany(v => v!.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }
}
