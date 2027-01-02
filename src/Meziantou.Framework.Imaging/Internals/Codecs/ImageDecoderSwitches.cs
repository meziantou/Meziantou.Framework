using System.Diagnostics.CodeAnalysis;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The feature switches of the built-in decoders. The <c>MeziantouFrameworkImagingDecoders</c> MSBuild property
/// (<c>Meziantou.Framework.Imaging.targets</c>) sets to <see langword="false"/> the ones of the formats it does not list, and
/// the trimmer then replaces the properties with constants and removes the decoders that only they lead to.
/// </summary>
/// <remarks>
/// The trimmer only understands a condition that reads a property directly: guard the code that refers to a decoder with
/// <c>if (ImageDecoderSwitches.Png)</c>, never with <see cref="IsEnabled"/>, which is for the errors.
/// </remarks>
internal static class ImageDecoderSwitches
{
    [FeatureSwitchDefinition("Meziantou.Framework.Imaging.PngDecoder.IsSupported")]
    public static bool Png => Get("Meziantou.Framework.Imaging.PngDecoder.IsSupported");

    [FeatureSwitchDefinition("Meziantou.Framework.Imaging.GifDecoder.IsSupported")]
    public static bool Gif => Get("Meziantou.Framework.Imaging.GifDecoder.IsSupported");

    [FeatureSwitchDefinition("Meziantou.Framework.Imaging.JpegDecoder.IsSupported")]
    public static bool Jpeg => Get("Meziantou.Framework.Imaging.JpegDecoder.IsSupported");

    [FeatureSwitchDefinition("Meziantou.Framework.Imaging.WebPDecoder.IsSupported")]
    public static bool WebP => Get("Meziantou.Framework.Imaging.WebPDecoder.IsSupported");

    [FeatureSwitchDefinition("Meziantou.Framework.Imaging.QoiDecoder.IsSupported")]
    public static bool Qoi => Get("Meziantou.Framework.Imaging.QoiDecoder.IsSupported");

    [FeatureSwitchDefinition("Meziantou.Framework.Imaging.BmpDecoder.IsSupported")]
    public static bool Bmp => Get("Meziantou.Framework.Imaging.BmpDecoder.IsSupported");

    [FeatureSwitchDefinition("Meziantou.Framework.Imaging.TgaDecoder.IsSupported")]
    public static bool Tga => Get("Meziantou.Framework.Imaging.TgaDecoder.IsSupported");

    [FeatureSwitchDefinition("Meziantou.Framework.Imaging.PnmDecoder.IsSupported")]
    public static bool Pnm => Get("Meziantou.Framework.Imaging.PnmDecoder.IsSupported");

    [FeatureSwitchDefinition("Meziantou.Framework.Imaging.TiffDecoder.IsSupported")]
    public static bool Tiff => Get("Meziantou.Framework.Imaging.TiffDecoder.IsSupported");

    [FeatureSwitchDefinition("Meziantou.Framework.Imaging.IcoDecoder.IsSupported")]
    public static bool Ico => Get("Meziantou.Framework.Imaging.IcoDecoder.IsSupported");

    [FeatureSwitchDefinition("Meziantou.Framework.Imaging.CurDecoder.IsSupported")]
    public static bool Cur => Get("Meziantou.Framework.Imaging.CurDecoder.IsSupported");

    [FeatureSwitchDefinition("Meziantou.Framework.Imaging.AniDecoder.IsSupported")]
    public static bool Ani => Get("Meziantou.Framework.Imaging.AniDecoder.IsSupported");

    [FeatureSwitchDefinition("Meziantou.Framework.Imaging.AvifDecoder.IsSupported")]
    public static bool Avif => Get("Meziantou.Framework.Imaging.AvifDecoder.IsSupported");

    [FeatureSwitchDefinition("Meziantou.Framework.Imaging.JpegXlDecoder.IsSupported")]
    public static bool JpegXl => Get("Meziantou.Framework.Imaging.JpegXlDecoder.IsSupported");

    [FeatureSwitchDefinition("Meziantou.Framework.Imaging.HeicDecoder.IsSupported")]
    public static bool Heic => Get("Meziantou.Framework.Imaging.HeicDecoder.IsSupported");

    [FeatureSwitchDefinition("Meziantou.Framework.Imaging.Jpeg2000Decoder.IsSupported")]
    public static bool Jpeg2000 => Get("Meziantou.Framework.Imaging.Jpeg2000Decoder.IsSupported");

    [FeatureSwitchDefinition("Meziantou.Framework.Imaging.OpenExrDecoder.IsSupported")]
    public static bool OpenExr => Get("Meziantou.Framework.Imaging.OpenExrDecoder.IsSupported");

    [FeatureSwitchDefinition("Meziantou.Framework.Imaging.RadianceDecoder.IsSupported")]
    public static bool Radiance => Get("Meziantou.Framework.Imaging.RadianceDecoder.IsSupported");

    [FeatureSwitchDefinition("Meziantou.Framework.Imaging.PsdDecoder.IsSupported")]
    public static bool Psd => Get("Meziantou.Framework.Imaging.PsdDecoder.IsSupported");

    [FeatureSwitchDefinition("Meziantou.Framework.Imaging.DngDecoder.IsSupported")]
    public static bool Dng => Get("Meziantou.Framework.Imaging.DngDecoder.IsSupported");

    [FeatureSwitchDefinition("Meziantou.Framework.Imaging.DdsDecoder.IsSupported")]
    public static bool Dds => Get("Meziantou.Framework.Imaging.DdsDecoder.IsSupported");

    [FeatureSwitchDefinition("Meziantou.Framework.Imaging.DpxDecoder.IsSupported")]
    public static bool Dpx => Get("Meziantou.Framework.Imaging.DpxDecoder.IsSupported");

    [FeatureSwitchDefinition("Meziantou.Framework.Imaging.CineonDecoder.IsSupported")]
    public static bool Cineon => Get("Meziantou.Framework.Imaging.CineonDecoder.IsSupported");

    [FeatureSwitchDefinition("Meziantou.Framework.Imaging.Ktx2Decoder.IsSupported")]
    public static bool Ktx2 => Get("Meziantou.Framework.Imaging.Ktx2Decoder.IsSupported");

    [FeatureSwitchDefinition("Meziantou.Framework.Imaging.JpegXrDecoder.IsSupported")]
    public static bool JpegXr => Get("Meziantou.Framework.Imaging.JpegXrDecoder.IsSupported");

    /// <summary>Gets a value indicating whether the decoder of a format is enabled.</summary>
    /// <param name="format">The format.</param>
    /// <returns><see langword="false"/> if the application disabled the decoder; <see langword="true"/> for a format without any built-in decoder.</returns>
    public static bool IsEnabled(ImageFormat format) => format switch
    {
        ImageFormat.Png => Png,
        ImageFormat.Gif => Gif,
        ImageFormat.Jpeg => Jpeg,
        ImageFormat.WebP => WebP,
        ImageFormat.Qoi => Qoi,
        ImageFormat.Bmp => Bmp,
        ImageFormat.Tga => Tga,
        ImageFormat.Pnm => Pnm,
        ImageFormat.Tiff => Tiff,
        ImageFormat.Ico => Ico,
        ImageFormat.Cur => Cur,
        ImageFormat.Ani => Ani,
        ImageFormat.Avif => Avif,
        ImageFormat.JpegXl => JpegXl,
        ImageFormat.Heic => Heic,
        ImageFormat.Jpeg2000 => Jpeg2000,
        ImageFormat.OpenExr => OpenExr,
        ImageFormat.Radiance => Radiance,
        ImageFormat.Psd => Psd,
        ImageFormat.Dng => Dng,
        ImageFormat.Dds => Dds,
        ImageFormat.Dpx => Dpx,
        ImageFormat.Cineon => Cineon,
        ImageFormat.Ktx2 => Ktx2,
        ImageFormat.JpegXr => JpegXr,
        _ => true,
    };

    /// <summary>Throws when the decoder of a format is disabled.</summary>
    /// <param name="format">The format of the data.</param>
    /// <exception cref="UnsupportedImageFeatureException">The decoder is disabled.</exception>
    public static void ThrowIfDisabled(ImageFormat format)
    {
        if (!IsEnabled(format))
            throw CreateDisabledException(format);
    }

    /// <summary>Creates the exception for data whose decoder is disabled.</summary>
    /// <param name="format">The format of the data.</param>
    /// <returns>The exception.</returns>
    public static UnsupportedImageFeatureException CreateDisabledException(ImageFormat format)
        => new($"The {ImageFormatNames.Get(format)} decoder is disabled in this application. Add '{format}' to the MeziantouFrameworkImagingDecoders MSBuild property to enable it.", format, "Disabled decoder");

    private static bool Get(string name) => !AppContext.TryGetSwitch(name, out var isEnabled) || isEnabled;
}
