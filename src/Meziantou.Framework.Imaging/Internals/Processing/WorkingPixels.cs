using System.Runtime.InteropServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>The pixels that an operation computes in <see cref="RgbaFloat"/> for an image of any format.</summary>
internal static class WorkingPixels
{
    /// <summary>Stores a row of computed pixels in a row of an image: the samples out of the range of its format are clipped.</summary>
    public static void Store(ReadOnlySpan<RgbaFloat> pixels, PixelFormat format, Span<byte> destination)
    {
        var bytes = unsafe(MemoryMarshal.AsBytes(pixels));
        if (format is PixelFormat.RgbaFloat)
        {
            bytes.CopyTo(destination);
        }
        else
        {
            PixelConverter.ConvertRow(PixelFormat.RgbaFloat, bytes, format, destination, floats: FloatSampleConversion.Clipping);
        }
    }
}
