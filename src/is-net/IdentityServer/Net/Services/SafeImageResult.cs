#nullable enable

using Microsoft.AspNetCore.Http;
using System;
using System.Threading.Tasks;

namespace IdentityServer.Net.Services;

/// <summary>
/// Serves a stored (user-/admin-uploaded) image safely from the anonymous <c>/ui/*</c> endpoints:
/// the Content-Type comes only from the image's magic bytes (PNG/JPEG/WebP whitelist, see
/// <see cref="ImageUploadValidator.DetectImageMimeType"/>), never from the stored content type, and
/// <c>X-Content-Type-Options: nosniff</c> is always set. Anything that is not a whitelisted raster
/// image yields 404 instead of being delivered same-origin with an attacker-chosen type.
/// <para>
/// SVG images (logos stored by earlier versions) are served as <c>image/svg+xml</c> with a
/// Content-Security-Policy that forbids scripts and sandboxes the document: embedded in
/// <c>&lt;img&gt;</c> SVG never runs scripts, and opened directly the browser applies the policy.
/// </para>
/// </summary>
public sealed class SafeImageResult : IResult
{
    public const string SvgContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; img-src data:; sandbox";

    private readonly byte[]? _data;

    private SafeImageResult(byte[]? data) => _data = data;

    public static IResult From(byte[]? data) => new SafeImageResult(data);

    public Task ExecuteAsync(HttpContext httpContext)
    {
        httpContext.Response.Headers["X-Content-Type-Options"] = "nosniff";

        var mime = ImageUploadValidator.DetectImageMimeType(_data);
        if (mime is null && IsSvg(_data))
        {
            httpContext.Response.Headers["Content-Security-Policy"] = SvgContentSecurityPolicy;
            return Results.File(_data!, "image/svg+xml").ExecuteAsync(httpContext);
        }

        if (mime is null)
        {
            return Results.NotFound().ExecuteAsync(httpContext);
        }

        return Results.File(_data!, mime).ExecuteAsync(httpContext);
    }

    /// <summary>
    /// True when the data is an SVG document (optional BOM, XML declaration, comments or doctype
    /// before the <c>&lt;svg</c> root element).
    /// </summary>
    public static bool IsSvg(byte[]? data)
    {
        if (data is null || data.Length < 5)
        {
            return false;
        }

        string head;
        try
        {
            head = System.Text.Encoding.UTF8.GetString(data, 0, Math.Min(data.Length, 4096)).TrimStart('\uFEFF').TrimStart();
        }
        catch (ArgumentException)
        {
            return false;
        }

        if (!head.StartsWith("<", StringComparison.Ordinal))
        {
            return false;
        }

        return head.Contains("<svg", StringComparison.OrdinalIgnoreCase);
    }
}
