#nullable enable

using IdentityServerNET.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using System;
using System.Threading.Tasks;

namespace IdentityServer.Net.Middleware;

/// <summary>
/// Blocks every request from an authenticated user whose <see cref="ApplicationUser.MustChangePassword"/>
/// flag is set, redirecting to <see cref="ChangePasswordRequiredPath"/> instead. This is the single
/// enforcement point for one-time/temporary passwords — it runs after every sign-in path (password,
/// passkey, external login) rather than duplicating the check in each of them.
/// <para>
/// The middleware is registered <em>before</em> <c>UseIdentityServer()</c> so that it also sees the
/// interactive OIDC authorize endpoint (<c>/connect/authorize</c> and <c>/connect/authorize/callback</c>).
/// Without that, a user with a one-time password could log in and receive a code/tokens straight from the
/// authorize callback without ever changing the password. After the change, the user is sent back to
/// the original authorize request (ReturnUrl). Non-interactive token flows (ROPC, refresh tokens) are
/// blocked in <c>ProfileService.IsActiveAsync</c>.
/// </para>
/// </summary>
public class MustChangePasswordMiddleware
{
    private const string ChangePasswordRequiredPath = "/Identity/Account/ChangePasswordRequired";

    // Requests that must still work while a password change is pending: the gate page itself, the way
    // out (logout), and the branding assets the gate page needs to render.
    private static readonly string[] AllowedPathPrefixes =
    {
        ChangePasswordRequiredPath,
        "/Account/Logout",
        "/Identity/Account/Logout",
        "/ui",
        "/.well-known",
    };

    // Interactive OIDC endpoints that must be gated. Every other /connect endpoint (token, endsession,
    // checksession, userinfo, introspection, revocation, ...) stays reachable: they are either not
    // cookie-authenticated or are needed for logout/session monitoring.
    private const string AuthorizeEndpointPrefix = "/connect/authorize";

    private readonly RequestDelegate _next;

    public MustChangePasswordMiddleware(RequestDelegate next) => _next = next;

    public async Task InvokeAsync(HttpContext context, UserManager<ApplicationUser> userManager)
    {
        if (context.User.Identity?.IsAuthenticated == true && !IsAllowedPath(context.Request.Path))
        {
            var user = await userManager.GetUserAsync(context.User);
            if (user?.MustChangePassword == true)
            {
                var pathBase = context.Request.PathBase;
                var returnUrl = $"{pathBase}{context.Request.Path}{context.Request.QueryString}";
                context.Response.Redirect($"{pathBase}{ChangePasswordRequiredPath}?ReturnUrl={Uri.EscapeDataString(returnUrl)}");
                return;
            }
        }

        await _next(context);
    }

    internal static bool IsAllowedPath(PathString path)
    {
        var value = path.Value ?? "/";

        if (value.StartsWith("/connect", StringComparison.OrdinalIgnoreCase))
        {
            return !value.StartsWith(AuthorizeEndpointPrefix, StringComparison.OrdinalIgnoreCase);
        }

        foreach (var prefix in AllowedPathPrefixes)
        {
            if (value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
}
