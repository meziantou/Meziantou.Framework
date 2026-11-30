namespace Meziantou.Framework.Pdf.Objects;

/// <summary>The samples of a JPEG or JPEG 2000 image, decoded with their precision (<see cref="PdfStream.DecodeImageSamples"/>).</summary>
/// <remarks>
/// The rows are from top to bottom, the pixels from left to right, the components of a pixel next to each other, without
/// padding between the rows. A component of 16 bits has its high byte first, as in the samples of a PDF image. The opacity
/// of the image is not in the samples.
/// </remarks>
public sealed class PdfImageSamples
{
    internal PdfImageSamples(int width, int height, int componentCount, int bitsPerComponent, int sourceBitsPerComponent, byte[] data)
    {
        Width = width;
        Height = height;
        ComponentCount = componentCount;
        BitsPerComponent = bitsPerComponent;
        SourceBitsPerComponent = sourceBitsPerComponent;
        DataArray = data;
    }

    /// <summary>Gets the width of the image, in pixels.</summary>
    public int Width { get; }

    /// <summary>Gets the height of the image, in pixels.</summary>
    public int Height { get; }

    /// <summary>Gets the number of components of a pixel: 1 (gray) or 3 (red, green and blue).</summary>
    public int ComponentCount { get; }

    /// <summary>Gets the number of bits of each component of <see cref="Data"/>: 16 when the image has more than 8 bits per component, 8 otherwise.</summary>
    public int BitsPerComponent { get; }

    /// <summary>Gets the number of bits of each component in the image. The components are scaled to the whole range of <see cref="BitsPerComponent"/> when it is different.</summary>
    public int SourceBitsPerComponent { get; }

    /// <summary>Gets the samples: <see cref="Width"/> x <see cref="Height"/> x <see cref="ComponentCount"/> x <see cref="BitsPerComponent"/> / 8 bytes.</summary>
    public ReadOnlyMemory<byte> Data => DataArray;

    internal byte[] DataArray { get; }
}
