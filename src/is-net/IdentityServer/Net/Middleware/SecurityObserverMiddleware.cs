#nullable enable

using IdentityServer4.Configuration;
using IdentityServerNET.Extensions;
using IdentityServerNET.Extensions.DependencyInjection;
using IdentityServerNET.Services.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using System;
using System.Threading.Tasks;

namespace IdentityServer.Net.Middleware;

/// <summary>
/// Runs <em>before</em> <c>UseForwardedHeaders()</c>: records requests that carry X-Forwarded-*
/// headers from an address that is not a trusted proxy (the headers are ignored for them) - most
/// likely a reverse proxy that still has to be added to <c>KnownProxies</c>/<c>KnownNetworks</c>.
/// </summary>
public class ForwardedHeadersObserverMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ForwardedHeadersOptions _options;
    private readonly SecurityObservations _observations;

    public ForwardedHeadersObserverMiddleware(
        RequestDelegate next,
        IOptions<ForwardedHeadersOptions> options,
        SecurityObservations observations)
    {
        _next = next;
        _options = options.Value;
        _observations = observations;
    }

    public Task Invoke(HttpContext context)
    {
        var headers = context.Request.Headers;
        if ((headers.ContainsKey(_options.ForwardedForHeaderName) ||
             headers.ContainsKey(_options.ForwardedProtoHeaderName) ||
             headers.ContainsKey(_options.ForwardedHostHeaderName)) &&
            !_options.IsTrustedProxy(context.Connection.RemoteIpAddress))
        {
            var remote = context.Connection.RemoteIpAddress;
            if (remote?.IsIPv4MappedToIPv6 == true)
            {
                remote = remote.MapToIPv4();
            }

            _observations.ForwardedHeadersFromUntrustedAddress(remote?.ToString() ?? "(unknown)");
        }

        return _next(context);
    }
}

/// <summary>
/// Runs after the app base path is applied: while no fixed issuer is configured (Compatible mode
/// without <c>IdentityServer:IssuerUri</c>), records the issuer IdentityServer derives from protocol
/// requests, so the admin can pin exactly that value before switching to Strict.
/// </summary>
public class IssuerObserverMiddleware
{
    private readonly RequestDelegate _next;
    private readonly IdentityServerOptions _options;
    private readonly SecurityObservations _observations;
    private readonly string? _expectedIssuer;

    public IssuerObserverMiddleware(
        RequestDelegate next,
        IdentityServerOptions options,
        IConfiguration configuration,
        SecurityObservations observations)
    {
        _next = next;
        _options = options;
        _observations = observations;
        _expectedIssuer = configuration.IdentityServerIssuerUri();
    }

    public Task Invoke(HttpContext context)
    {
        if (String.IsNullOrWhiteSpace(_options.IssuerUri) && IsProtocolRequest(context.Request) && !IsLoopbackHost(context.Request.Host))
        {
            // Same derivation as IdentityServer4's HttpContextExtensions.GetIdentityServerIssuerUri()
            var issuer = $"{context.Request.Scheme}://{context.Request.Host.Value}{context.Request.PathBase.Value}".TrimEnd('/');
            if (_options.LowerCaseIssuerUri)
            {
                issuer = issuer.ToLowerInvariant();
            }

            _observations.RequestIssuer(issuer, _expectedIssuer);
        }

        return _next(context);
    }

    private static bool IsProtocolRequest(HttpRequest request)
        => request.Path.StartsWithSegments("/.well-known", StringComparison.OrdinalIgnoreCase) ||
           request.Path.StartsWithSegments("/connect", StringComparison.OrdinalIgnoreCase);

    // Health probes and local tools call with Host: localhost - not what clients see.
    private static bool IsLoopbackHost(HostString host)
        => host.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
           host.Host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) ||
           host.Host == "127.0.0.1" || host.Host == "[::1]";
}
