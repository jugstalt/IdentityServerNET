using Microsoft.AspNetCore.Http;
using System;
using System.Linq;
using System.Threading.RateLimiting;

namespace IdentityServer.RateLimiting;

/// <summary>
/// Per-IP limit for the anonymous account endpoints that send e-mails (registration, the
/// confirmation step of an external login, forgot password). Registration no longer reveals whether
/// an address exists - it mails the address owner instead - so without a limit these endpoints
/// could be used to flood arbitrary mailboxes (and to burn the mail provider's quota).
/// Only POST requests count; showing the forms is never limited.
/// </summary>
public static class AccountMailRateLimiterFactory
{
    public static readonly PathString[] DefaultPaths =
    {
        "/Identity/Account/Register",
        "/Identity/Account/ExternalLogin",
        "/Identity/Account/ForgotPassword",
    };

    public static PartitionedRateLimiter<HttpContext> Create(int permitLimit, TimeSpan window)
        => Create(DefaultPaths, permitLimit, window);

    public static PartitionedRateLimiter<HttpContext> Create(PathString[] paths, int permitLimit, TimeSpan window)
    {
        return PartitionedRateLimiter.Create<HttpContext, string>(httpContext =>
        {
            if (!HttpMethods.IsPost(httpContext.Request.Method) ||
                !paths.Any(p => httpContext.Request.Path.StartsWithSegments(p, StringComparison.OrdinalIgnoreCase)))
            {
                return RateLimitPartition.GetNoLimiter("unrestricted");
            }

            // One bucket per client IP shared by all listed endpoints (RemoteIpAddress is only
            // taken from X-Forwarded-For for trusted proxies - see IdentityServer:ForwardedHeaders).
            var partitionKey = httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
            return RateLimitPartition.GetSlidingWindowLimiter(partitionKey, _ => new SlidingWindowRateLimiterOptions
            {
                PermitLimit = permitLimit,
                Window = window,
                SegmentsPerWindow = 4,
                QueueLimit = 0
            });
        });
    }
}
