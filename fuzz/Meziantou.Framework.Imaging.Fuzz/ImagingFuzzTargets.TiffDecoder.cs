using System.Runtime.InteropServices;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Imaging.Formats;
using Meziantou.Framework.Imaging.Metadata;

namespace Meziantou.Framework.Imaging.Fuzz;

/// <summary>
/// A raw TIFF file (classic and BigTIFF, both byte orders, strips and tiles, the compressions, several pages), checked by
/// <see cref="RawImageTarget"/>: the identifications, the load, the collection of the pages and a region agree, and the
/// sequential reader refuses the file.
/// </summary>
public static partial class ImagingFuzzTargets
{
    // The headers, the tags (little-endian), the field types and the compressions. A property: All, in another file of the
    // class, reads it, and the initializers of the files of a partial class run in no defined order
    private static string[] TiffDecoderTokens =>
    [
        "II*\0", "MM\0*", "II+\0\u0008\0\0\0", "MM\0+\0\u0008\0\0",
        "\0\u0001", "\u0001\u0001", "\u0002\u0001", "\u0003\u0001", "\u0006\u0001", "\n\u0001", "\u0011\u0001", "\u0012\u0001", "\u0015\u0001",
        "\u0016\u0001", "\u0017\u0001", "\u001C\u0001", "=\u0001", "@\u0001", "B\u0001", "C\u0001", "D\u0001",
        "E\u0001", "J\u0001", "R\u0001", "S\u0001", "[\u0001", "\u0012\u0002", "\u0014\u0002", RawToken(0xBC, 0x02),
        RawToken(0x73, 0x87), RawToken(0x69, 0x87), "\u0003\0", "\u0004\0", "\u0010\0", "\u0005\0", "\u0007\0", "\u0008\0", RawToken(0x05, 0x80),
        RawToken(0xB2, 0x80), "\u0001\0\0\0", "\0\0\0\0", RawToken(0xFF, 0xFF, 0xFF, 0xFF),
    ];

    private static void TiffDecoderTarget(ReadOnlySpan<byte> data) => RawImageTarget(data, ImageFormat.Tiff);

    /// <summary>The embedded files, and the pages that the encoder writes with each of its layouts and compressions.</summary>
    private static IEnumerable<FuzzSeed> GetTiffDecoderSeeds()
    {
        foreach (var seed in GetEmbeddedSeeds("Seeds/tiff/"))
        {
            yield return seed;
        }

        using var rgb = CreateTiffSeedImage<Rgb24>(23, 17);
        yield return EncodeTiffSeed("rgb24-deflate", rgb, new TiffEncoder());
        yield return EncodeTiffSeed("rgb24-lzw-strips-predictor", rgb, new TiffEncoder { Compression = TiffCompression.Lzw, Predictor = TiffPredictor.HorizontalDifferencing, RowsPerStrip = 3 });
        yield return EncodeTiffSeed("rgb24-packbits-tiles-bigendian", rgb, new TiffEncoder { Compression = TiffCompression.PackBits, TileWidth = 16, TileHeight = 16, BigEndian = true });
        yield return EncodeTiffSeed("rgb24-none-planes-bigtiff", rgb, new TiffEncoder { Compression = TiffCompression.None, SeparatePlanes = true, BigTiff = true, RowsPerStrip = 5 });
        yield return EncodeTiffSeed("rgb24-jpeg", rgb, new TiffEncoder { Compression = TiffCompression.Jpeg });

        // Few colors: a color map, and black and white
        using var palette = CreateTiffSeedLevels(21, 13, levels: 16);
        yield return EncodeTiffSeed("rgb24-indexed-lzw", palette, new TiffEncoder { Compression = TiffCompression.Lzw, PixelLayout = TiffPixelLayout.Indexed });
        using var bilevel = CreateTiffSeedLevels(37, 19, levels: 2);
        yield return EncodeTiffSeed("bilevel-ccitt-g3", bilevel, new TiffEncoder { Compression = TiffCompression.CcittGroup3, PixelLayout = TiffPixelLayout.Bilevel });
        yield return EncodeTiffSeed("bilevel-ccitt-g4-tiles", bilevel, new TiffEncoder { Compression = TiffCompression.CcittGroup4, PixelLayout = TiffPixelLayout.Bilevel, TileWidth = 16, TileHeight = 16 });

        using var rgba = CreateTiffSeedImage<Rgba64>(9, 7);
        yield return EncodeTiffSeed("rgba64-deflate-planes-tiles", rgba, new TiffEncoder { SeparatePlanes = true, TileWidth = 16, TileHeight = 16 });

        using var gray = CreateTiffSeedImage<Gray16>(13, 6);
        yield return EncodeTiffSeed("gray16-lzw-bigtiff-bigendian", gray, new TiffEncoder { Compression = TiffCompression.Lzw, BigTiff = true, BigEndian = true });

        // A floating-point page without ICC profile is linear light
        using var floats = CreateTiffSeedImage<RgbaFloat>(6, 5);
        floats.Metadata.TransferFunction = ColorTransferFunction.Linear;
        yield return EncodeTiffSeed("rgbafloat-deflate", floats, new TiffEncoder { RowsPerStrip = 2 });

        // A document whose pages differ in size and pixel format
        using var collection = ImageCollection.Create(ImageCollectionKind.Pages);
        using var second = CreateTiffSeedImage<Gray8>(5, 9);
        using var third = CreateTiffSeedImage<Rgba32>(4, 4);
        collection.Add(rgb);
        collection.Add(second);
        collection.Add(third);
        using var stream = new MemoryStream();
        collection.Save(stream, new TiffEncoder { RowsPerStrip = 2 });
        yield return new FuzzSeed("pages-deflate", stream.ToArray());
    }

    private static Image<TPixel> CreateTiffSeedImage<TPixel>(int width, int height)
        where TPixel : unmanaged
    {
        var bytes = new byte[width * height * Marshal.SizeOf<TPixel>()];
        for (var i = 0; i < bytes.Length; i++)
        {
            bytes[i] = (byte)((i * 37) + (i / 11));
        }

        // Floating-point samples in [0, 1]
        if (typeof(TPixel) == typeof(RgbaFloat))
        {
            var floats = new float[bytes.Length / sizeof(float)];
            for (var i = 0; i < floats.Length; i++)
            {
                floats[i] = (i % 17) / 16f;
            }

            Buffer.BlockCopy(floats, 0, bytes, 0, bytes.Length);
        }

        return Image.ImportPixelBytes<TPixel>(bytes, width, height);
    }

    /// <summary>Gray pixels of <paramref name="levels"/> values, stored as RGB.</summary>
    private static Image<Rgb24> CreateTiffSeedLevels(int width, int height, int levels)
    {
        var bytes = new byte[width * height * 3];
        for (var i = 0; i < width * height; i++)
        {
            bytes.AsSpan(i * 3, 3).Fill((byte)((((i * 7) + (i / width)) % levels) * 255 / (levels - 1)));
        }

        return Image.ImportPixelBytes<Rgb24>(bytes, width, height);
    }

    private static FuzzSeed EncodeTiffSeed(string name, Image image, TiffEncoder encoder) => new(name, Save(image, encoder));
}
