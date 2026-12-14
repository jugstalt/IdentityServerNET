#nullable enable

using IdentityServerNET.Extensions;
using IdentityServerNET.Extensions.DependencyInjection;
using IdentityServerNET.Services.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace IdentityServer.Net.Middleware;

/// <summary>
/// Rejects requests whose (effective) host is not the host of <c>IdentityServer:PublicOrigin</c>
/// (security finding C2: host header poisoning of discovery document, links, ...).
/// <para>
/// Runs directly after <c>UseForwardedHeaders()</c>, so behind a <em>trusted</em> proxy the
/// forwarded host (X-Forwarded-Host) is checked, not the internal host the proxy used to reach the
/// container. Allowed are: the PublicOrigin host, loopback names (local health checks) and the
/// entries of <c>IdentityServer:AllowedHosts</c> (e.g. an internal service name; wildcards like
/// <c>*.example.com</c> are supported).
/// </para>
/// <para>
/// Disabled when PublicOrigin is not set, when <c>IdentityServer:AllowedHosts</c> contains <c>*</c>,
/// or when ASP.NET Core's own <c>AllowedHosts</c> is configured (then that filter applies instead).
/// </para>
/// <para>
/// Report-only (requests are passed on and only recorded for the admin security check) in
/// <c>IdentityServer:Security:Mode=Compatible</c> as long as <c>IdentityServer:AllowedHosts</c> is not
/// configured, so health probes and internal callers of existing installations keep working.
/// </para>
/// </summary>
public class PublicOriginHostFilteringMiddleware
{
    private static readonly string[] LoopbackHosts = ["localhost", "127.0.0.1", "[::1]"];

    private readonly RequestDelegate _next;
    private readonly ILogger<PublicOriginHostFilteringMiddleware> _logger;
    private readonly IList<StringSegment>? _allowedHosts;
    private readonly bool _reportOnly;
    private readonly SecurityObservations _observations;

    public PublicOriginHostFilteringMiddleware(
        RequestDelegate next,
        IConfiguration configuration,
        SecurityObservations observations,
        ILogger<PublicOriginHostFilteringMiddleware> logger)
    {
        _next = next;
        _logger = logger;
        _observations = observations;
        _allowedHosts = GetAllowedHosts(configuration);
        _reportOnly = IsReportOnly(configuration);

        if (_allowedHosts is null)
        {
            _logger.LogInformation("PublicOrigin host filtering is disabled.");
        }
        else
        {
            _logger.LogInformation("PublicOrigin host filtering{ReportOnly} - allowed hosts: {AllowedHosts}",
                _reportOnly ? " (report-only)" : "", String.Join(", ", _allowedHosts));
        }
    }

    /// <summary>
    /// Compatible mode without explicitly configured <c>IdentityServer:AllowedHosts</c>.
    /// </summary>
    static public bool IsReportOnly(IConfiguration configuration)
        => !configuration.IsStrictSecurityMode() && !configuration.HasExplicitAllowedHosts();

    public Task Invoke(HttpContext context)
    {
        if (_allowedHosts is null)
        {
            return _next(context);
        }

        var host = context.Request.Host;
        if (host.HasValue && HostString.MatchesAny(host.Host, _allowedHosts))
        {
            return _next(context);
        }

        _observations.ForeignHost(host.Value ?? "(none)", blocked: !_reportOnly);

        if (_reportOnly)
        {
            return _next(context);
        }

        _logger.LogDebug("Rejected request with host '{Host}' (not allowed by PublicOrigin host filtering).", host.Value);

        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        return Task.CompletedTask;
    }

    /// <summary>
    /// The allowed host patterns, or null if filtering is disabled.
    /// </summary>
    static public IList<StringSegment>? GetAllowedHosts(IConfiguration configuration)
    {
        // ASP.NET Core's HostFilteringMiddleware is active -> do not filter twice
        if (!String.IsNullOrWhiteSpace(configuration["AllowedHosts"]))
        {
            return null;
        }

        var publicOrigin = configuration.PublicOriginUri();
        if (publicOrigin is null)
        {
            return null;
        }

        var additionalHosts = ForwardedHeadersExtensions.ReadList(configuration.GetSection("IdentityServer:AllowedHosts")).ToArray();
        if (additionalHosts.Contains("*"))
        {
            return null;
        }

        return new[] { publicOrigin.HostNameType == UriHostNameType.Dns ? publicOrigin.IdnHost : publicOrigin.Host }
            .Concat(LoopbackHosts)
            .Concat(additionalHosts)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(h => new StringSegment(h))
            .ToList();
    }
}
