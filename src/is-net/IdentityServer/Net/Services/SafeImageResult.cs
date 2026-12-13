#nullable enable

using Microsoft.AspNetCore.Http;
using System.Threading.Tasks;

namespace IdentityServer.Net.Services;

/// <summary>
/// Serves a stored (user-/admin-uploaded) image safely from the anonymous <c>/ui/*</c> endpoints:
/// the Content-Type comes only from the image's magic bytes (PNG/JPEG/WebP whitelist, see
/// <see cref="ImageUploadValidator.DetectImageMimeType"/>), never from the stored content type, and
/// <c>X-Content-Type-Options: nosniff</c> is always set. Anything that is not a whitelisted raster
/// image yields 404 instead of being delivered same-origin with an attacker-chosen type.
/// </summary>
public sealed class SafeImageResult : IResult
{
    private readonly byte[]? _data;

    private SafeImageResult(byte[]? data) => _data = data;

    public static IResult From(byte[]? data) => new SafeImageResult(data);

    public Task ExecuteAsync(HttpContext httpContext)
    {
        httpContext.Response.Headers["X-Content-Type-Options"] = "nosniff";

        var mime = ImageUploadValidator.DetectImageMimeType(_data);
        if (mime is null)
        {
            return Results.NotFound().ExecuteAsync(httpContext);
        }

        return Results.File(_data!, mime).ExecuteAsync(httpContext);
    }
}
