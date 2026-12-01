using System.Text.Json.Serialization;

namespace Meziantou.Framework.Imaging.TestHarness.Fixtures;

/// <summary>
/// The expected pixel aspect ratio of an input (<c>ImageMetadata.PixelAspectRatio</c>): the terms of the <c>pasp</c> box of
/// an AVIF file (ISO/IEC 14496-12, section 12.1.4) and of the field of a DPX file, as they are stored; the Y and the X
/// densities of the <c>pHYs</c> chunk without unit of a PNG file; the ratio of the byte of a GIF file, in lowest terms.
/// </summary>
public sealed class PixelAspectRatioExpectation
{
    /// <summary>Gets the relative width of a pixel.</summary>
    [JsonPropertyName("horizontalSpacing")]
    public required long HorizontalSpacing { get; init; }

    /// <summary>Gets the relative height of a pixel.</summary>
    [JsonPropertyName("verticalSpacing")]
    public required long VerticalSpacing { get; init; }

    /// <summary>Returns <c>horizontal:vertical</c>.</summary>
    /// <returns>The description.</returns>
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{HorizontalSpacing}:{VerticalSpacing}");
}
