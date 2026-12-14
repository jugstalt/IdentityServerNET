using System.Text;
using IdentityServer.Net.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace IdentityServerNET.Host.Tests;

/// <summary>
/// The anonymous /ui/logo, /ui/background and /ui/client-logo endpoints serve stored images through
/// <see cref="SafeImageResult"/>: the Content-Type is derived from the magic bytes (PNG/JPEG/WebP
/// only), never from a stored/claimed type, and nosniff is always set.
/// </summary>
public class SafeImageResultTests
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0x0D];
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0, 0x10, 0x4A, 0x46, 0x49, 0x46, 0, 1];
    private static readonly byte[] Webp = [0x52, 0x49, 0x46, 0x46, 0x24, 0, 0, 0, 0x57, 0x45, 0x42, 0x50];
    private static readonly byte[] Svg = Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\" onload=\"alert(1)\"/>");
    private static readonly byte[] Html = Encoding.UTF8.GetBytes("<html><script>alert(1)</script></html>");

    public static TheoryData<byte[]?, string?> MimeCases => new()
    {
        { Png, "image/png" },
        { Jpeg, "image/jpeg" },
        { Webp, "image/webp" },
        { Svg, null },
        { Html, null },
        { new byte[] { 0x89, 0x50 }, null },
        { null, null },
    };

    [Theory]
    [MemberData(nameof(MimeCases))]
    public void DetectImageMimeType_Whitelists_Raster_Formats_Only(byte[]? data, string? expected)
    {
        Assert.Equal(expected, ImageUploadValidator.DetectImageMimeType(data));
    }

    private static async Task<HttpContext> ExecuteAsync(byte[]? data)
    {
        var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services };
        context.Response.Body = new MemoryStream();
        await SafeImageResult.From(data).ExecuteAsync(context);
        return context;
    }

    [Fact]
    public async Task Png_Is_Served_As_Png_With_Nosniff()
    {
        var context = await ExecuteAsync(Png);

        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
        Assert.Equal("image/png", context.Response.ContentType);
        Assert.Equal("nosniff", context.Response.Headers["X-Content-Type-Options"].ToString());
    }

    [Fact]
    public async Task Html_Is_Never_Served()
    {
        var context = await ExecuteAsync(Html);

        Assert.Equal(StatusCodes.Status404NotFound, context.Response.StatusCode);
        Assert.Equal(0, context.Response.Body.Length);
        Assert.Equal("nosniff", context.Response.Headers["X-Content-Type-Options"].ToString());
    }

    [Fact]
    public async Task Svg_Is_Served_Sandboxed_Without_Scripts()
    {
        var context = await ExecuteAsync(Svg);

        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
        Assert.Equal("image/svg+xml", context.Response.ContentType);
        Assert.Equal("nosniff", context.Response.Headers["X-Content-Type-Options"].ToString());

        var csp = context.Response.Headers["Content-Security-Policy"].ToString();
        Assert.Contains("default-src 'none'", csp);
        Assert.Contains("sandbox", csp);
        Assert.DoesNotContain("script-src", csp);
    }

    [Theory]
    [InlineData("<?xml version=\"1.0\"?><svg xmlns=\"http://www.w3.org/2000/svg\"/>", true)]
    [InlineData("\uFEFF<svg/>", true)]
    [InlineData("<html><body>svg</body></html>", false)]
    [InlineData("plain text with <svg", false)]
    public void IsSvg_Detects_Svg_Documents(string content, bool expected)
        => Assert.Equal(expected, IdentityServer.Net.Services.SafeImageResult.IsSvg(Encoding.UTF8.GetBytes(content)));
}
