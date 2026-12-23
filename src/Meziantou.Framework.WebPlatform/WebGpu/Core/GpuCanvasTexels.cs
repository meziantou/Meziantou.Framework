using System.Runtime.Intrinsics;

namespace Meziantou.Framework.WebPlatform.WebGpu;

/// <summary>
/// Converts the texels of a canvas (in the formats of <see cref="GpuCanvasContext"/>: bgra8unorm, rgba8unorm and rgba16float,
/// with premultiplied colors) to the pixels of a bitmap: 8 bits per component, not premultiplied.
/// </summary>
internal static class GpuCanvasTexels
{
    private static byte[]? s_unpremultiplied;

    /// <summary>The 8-bit component c of a color premultiplied by the alpha a, divided by the alpha, at the index (a &lt;&lt; 8) | c.</summary>
    private static byte[] Unpremultiplied => s_unpremultiplied ??= CreateUnpremultiplied();

    /// <summary>Whether the texels of the format have the size of the pixels: they can be converted in place.</summary>
    public static bool CanConvertInPlace(GpuTextureFormat format) => format is GpuTextureFormat.Bgra8unorm or GpuTextureFormat.Rgba8unorm;

    /// <summary>
    /// Converts the texels to pixels. The two spans can be the same memory when <see cref="CanConvertInPlace"/> is true. The
    /// alpha of the texels is ignored when the canvas is opaque.
    /// </summary>
    public static void Convert(GpuTextureFormat format, bool opaque, ReadOnlySpan<byte> texels, Span<byte> rgba)
    {
        if (!CanConvertInPlace(format))
        {
            ConvertComponents(format, opaque, texels, rgba);
        }
        else if (opaque)
        {
            ConvertOpaque(texels, rgba, red: format == GpuTextureFormat.Bgra8unorm ? 2 : 0);
        }
        else
        {
            Unpremultiply(texels, rgba, red: format == GpuTextureFormat.Bgra8unorm ? 2 : 0);
        }
    }

    private static void ConvertOpaque(ReadOnlySpan<byte> texels, Span<byte> rgba, int red)
    {
        var i = 0;
        if (Vector128.IsHardwareAccelerated)
        {
            var alpha = Vector128.Create((byte)0, 0, 0, 255, 0, 0, 0, 255, 0, 0, 0, 255, 0, 0, 0, 255);
            if (red == 0)
            {
                for (; i <= texels.Length - Vector128<byte>.Count; i += Vector128<byte>.Count)
                {
                    (Vector128.Create(texels[i..]) | alpha).CopyTo(rgba[i..]);
                }
            }
            else
            {
                for (; i <= texels.Length - Vector128<byte>.Count; i += Vector128<byte>.Count)
                {
                    var swapped = Vector128.Shuffle(Vector128.Create(texels[i..]), Vector128.Create((byte)2, 1, 0, 3, 6, 5, 4, 7, 10, 9, 8, 11, 14, 13, 12, 15));
                    (swapped | alpha).CopyTo(rgba[i..]);
                }
            }
        }

        for (; i <= texels.Length - 4; i += 4)
        {
            var texel = texels.Slice(i, 4);
            var (r, g, b) = (texel[red], texel[1], texel[2 - red]);
            var pixel = rgba.Slice(i, 4);
            pixel[0] = r;
            pixel[1] = g;
            pixel[2] = b;
            pixel[3] = 255;
        }
    }

    private static void Unpremultiply(ReadOnlySpan<byte> texels, Span<byte> rgba, int red)
    {
        var table = Unpremultiplied;
        for (var i = 0; i <= texels.Length - 4; i += 4)
        {
            var texel = texels.Slice(i, 4);
            var (r, g, b, a) = (texel[red], texel[1], texel[2 - red], texel[3]);
            var row = table.AsSpan(a << 8, 256);
            var pixel = rgba.Slice(i, 4);
            pixel[0] = row[r];
            pixel[1] = row[g];
            pixel[2] = row[b];
            pixel[3] = a;
        }
    }

    private static byte[] CreateUnpremultiplied()
    {
        var table = new byte[256 * 256];
        for (var alpha = 1; alpha < 256; alpha++)
        {
            for (var component = 0; component < 256; component++)
            {
                table[(alpha << 8) | component] = ToByte(Unpremultiply(component / 255.0, alpha / 255.0));
            }
        }

        return table;
    }

    private static void ConvertComponents(GpuTextureFormat format, bool opaque, ReadOnlySpan<byte> texels, Span<byte> rgba)
    {
        var blockBytes = GpuFormats.Get(format).BlockBytes;
        Span<double> value = stackalloc double[4];
        for (var i = 0; i < texels.Length / blockBytes; i++)
        {
            GpuTexelCodec.Decode(format, texels.Slice(i * blockBytes, blockBytes), value);
            var alpha = opaque ? 1 : Math.Clamp(value[3], 0, 1);
            for (var c = 0; c < 3; c++)
            {
                var component = Math.Clamp(value[c], 0, 1);
                rgba[(i * 4) + c] = ToByte(opaque ? component : Unpremultiply(component, alpha));
            }

            rgba[(i * 4) + 3] = ToByte(alpha);
        }
    }

    private static double Unpremultiply(double component, double alpha) => alpha == 0 ? 0 : Math.Min(1, component / alpha);

    private static byte ToByte(double value) => (byte)Math.Floor((value * 255) + 0.5);
}
