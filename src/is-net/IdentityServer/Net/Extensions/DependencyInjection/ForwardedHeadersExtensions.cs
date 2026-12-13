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
/// proxy. By default that is loopback only (ASP.NET Core default). Further proxies are configured
/// with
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

    static public IServiceCollection AddIdentityServerForwardedHeaders(this IServiceCollection services)
    {
        services.AddOptions<ForwardedHeadersOptions>()
            .Configure<IConfiguration, ILoggerFactory>((options, configuration, loggerFactory)
                => options.ApplyIdentityServerConfiguration(configuration, loggerFactory.CreateLogger(LoggerCategory)));

        // Issuer must not be derived from the (attacker controllable) request host.
        services.AddOptions<IdentityServerOptions>()
            .Configure<IConfiguration>((options, configuration) =>
            {
                var issuerUri = configuration.IdentityServerIssuerUri();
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
        foreach (var entry in ReadList(section.GetSection("KnownProxies")))
        {
            if (IPAddress.TryParse(entry, out var address))
            {
                options.KnownProxies.Add(address);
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
            }
            else
            {
                logger.LogWarning("Ignoring invalid {Key}:KnownNetworks entry '{Entry}' (expected CIDR notation, e.g. 10.0.0.0/8).", SectionKey, entry);
            }
        }

        return options;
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
