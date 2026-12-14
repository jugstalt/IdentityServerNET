// Copyright (c) Brock Allen & Dominick Baier. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.


using IdentityServerNET.Extensions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace IdentityServer;

// Registered as a global MVC filter in Program.cs (options.Filters.Add<SecurityHeadersAttribute>()),
// so it applies to every MVC view AND every Razor Page automatically - Razor Pages render a
// PageResult rather than a ViewResult, which is why this previously needed to be added by hand to
// each controller and never covered the Admin area or the Identity account pages at all.
public class SecurityHeadersAttribute : ActionFilterAttribute
{
    // https://developer.mozilla.org/en-US/docs/Web/HTTP/Headers/Content-Security-Policy
    // script-src 'self' WITHOUT 'unsafe-inline': every script lives in wwwroot (js/*.js, lib/*), data is handed
    // over via data-* attributes and event handlers are attached from script (no <script> blocks, no on*="..."
    // attributes, no javascript: links in any view). Any future HTML injection therefore can't execute script.
    // Keep it that way: do NOT add inline scripts/handlers to views - put them in a wwwroot/js file instead.
    // style-src still needs 'unsafe-inline': views use inline style="..." attributes and <style> blocks, and
    // ASP.NET Core's validation summary renders <li style="display:none">. Without it they silently inherit
    // default-src 'self' and browsers ignore them (looks like a rendering bug, not a CSP block).
    // img-src data: is required for Bootstrap SVG checkmarks, inline SVG icons in CSS background-image and the
    // login captcha image.
    public const string ContentSecurityPolicy =
        "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; object-src 'none'; frame-ancestors 'none'; sandbox allow-forms allow-same-origin allow-scripts; base-uri 'self';";

    // Opt-in only (IdentityServer:Security:AllowInlineScripts=true) for custom views that still contain
    // inline JavaScript. Reported on the admin security check page.
    public const string ContentSecurityPolicyWithInlineScripts =
        "default-src 'self'; script-src 'self' 'unsafe-inline'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; object-src 'none'; frame-ancestors 'none'; sandbox allow-forms allow-same-origin allow-scripts; base-uri 'self';";

    public override void OnResultExecuting(ResultExecutingContext context)
    {
        var result = context.Result;
        if (result is ViewResult || result is PageResult)
        {
            // https://developer.mozilla.org/en-US/docs/Web/HTTP/Headers/X-Content-Type-Options
            if (!context.HttpContext.Response.Headers.ContainsKey("X-Content-Type-Options"))
            {
                context.HttpContext.Response.Headers.Append("X-Content-Type-Options", "nosniff");
            }

            // https://developer.mozilla.org/en-US/docs/Web/HTTP/Headers/X-Frame-Options
            if (!context.HttpContext.Response.Headers.ContainsKey("X-Frame-Options"))
            {
                context.HttpContext.Response.Headers.Append("X-Frame-Options", "SAMEORIGIN");
            }

            var configuration = context.HttpContext.RequestServices?.GetService<IConfiguration>();
            var csp = configuration?.AllowInlineScripts() == true
                ? ContentSecurityPolicyWithInlineScripts
                : ContentSecurityPolicy;
            // also consider adding upgrade-insecure-requests once you have HTTPS in place for production
            //csp += "upgrade-insecure-requests;";
            // also an example if you need client images to be displayed from twitter
            // csp += "img-src 'self' https://pbs.twimg.com;";

            // once for standards compliant browsers
            if (!context.HttpContext.Response.Headers.ContainsKey("Content-Security-Policy"))
            {
                context.HttpContext.Response.Headers.Append("Content-Security-Policy", csp);
            }
            // and once again for IE
            if (!context.HttpContext.Response.Headers.ContainsKey("X-Content-Security-Policy"))
            {
                context.HttpContext.Response.Headers.Append("X-Content-Security-Policy", csp);
            }

            // https://developer.mozilla.org/en-US/docs/Web/HTTP/Headers/Referrer-Policy
            var referrer_policy = "no-referrer";
            if (!context.HttpContext.Response.Headers.ContainsKey("Referrer-Policy"))
            {
                context.HttpContext.Response.Headers.Append("Referrer-Policy", referrer_policy);
            }
        }
    }
}
