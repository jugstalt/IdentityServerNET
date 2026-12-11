using SkiaSharp;
using System;
using System.IO;

namespace IdentityServerNET.CaptchaRenderers;

/// <summary>
/// Embedded typefaces for captcha rendering.
/// The Linux native assets (SkiaSharp.NativeAssets.Linux.NoDependencies) come without
/// fontconfig, so system fonts cannot be resolved by family name there. Loading the fonts
/// from embedded resources renders identically on Windows, full and chiseled Linux images.
/// </summary>
internal static class CaptchaFonts
{
    private static readonly Lazy<SKTypeface> _sansBold = new(() => Load("DejaVuSans-Bold.ttf"));
    private static readonly Lazy<SKTypeface> _serif = new(() => Load("DejaVuSerif.ttf"));

    public static SKTypeface SansBold => _sansBold.Value;
    public static SKTypeface Serif => _serif.Value;

    private static SKTypeface Load(string fileName)
    {
        var resourceName = $"IdentityServerNET.CaptchaRenderers.Fonts.{fileName}";

        using var stream = typeof(CaptchaFonts).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Embedded font resource '{resourceName}' not found");

        // copy into memory: SKTypeface.FromStream may read lazily from the stream
        var ms = new MemoryStream();
        stream.CopyTo(ms);
        ms.Position = 0;

        return SKTypeface.FromStream(ms)
            ?? throw new InvalidOperationException($"Embedded font '{fileName}' could not be loaded");
    }
}
