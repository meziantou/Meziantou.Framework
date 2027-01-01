using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Imaging.Internals;

namespace Meziantou.Framework.Imaging.Fuzz;

/// <summary>
/// The search of the HEVC encoder: the intra prediction modes, the transform trees, transform skip, and the choice of the
/// levels. The input is four bytes of options, then a page of samples that the pictures repeat, moved by a sample in each
/// picture of a sequence. The decoder outputs the planes that the encoder predicts the next blocks from, and a lossless
/// picture is the source.
/// </summary>
public static partial class ImagingFuzzTargets
{
    [FuzzTarget("imaging-hevc-encoder")]
    [FuzzSeedSource(nameof(GetHevcEncoderSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void HevcEncoderTarget(byte options, byte qualityByte, byte sizeByte, byte pageByte, ReadOnlySpan<byte> data)
    {
        // The options: the effort, the chroma format and the tools; the quality, or a lossless picture above 100; the width
        // and the height; the page, the bit depth, the number of pictures, and whether the second column of coding tree
        // blocks is a shade, whose quantization parameter is not the one of the page. The pictures are small: the search of
        // the highest efforts takes milliseconds for each coding tree block, which the instrumentation multiplies
        var effort = (options & 15) % 10;
        var chromaFormatIdc = (options >> 4) & 3;
        var isLossless = qualityByte > 100;
        var width = 1 + ((sizeByte & 15) * 3);
        var height = 1 + ((sizeByte >> 4) * 3);
        var pageSide = 3 + (pageByte & 15);
        var bitDepth = 8 + (2 * (((pageByte >> 4) & 3) % 3));
        var isUneven = (pageByte & 0x80) is not 0;
        var pictureCount = (pageByte & 0x40) is 0 ? 1 : 3;
        var scope = AllocationScope.Create(ImageConfiguration.Default, nameof(HevcEncoderTarget));
        var settings = new HevcEncoderSettings(width, height, bitDepth, chromaFormatIdc, ColourPrimaries: 1, TransferCharacteristics: 13, MatrixCoeffs: chromaFormatIdc is 3 && isLossless ? 0 : 6, FullRange: true, ChromaSampleLocType: 0, StillPicture: pictureCount is 1, isLossless, isLossless ? 100 : qualityByte, effort, KeyFrameInterval: 0, Wavefront: (options & 0x40) is not 0, OptimizeQuantization: (options & 0x80) is not 0);
        using var encoder = new HevcEncoder(scope, settings);
        using var decoder = new HevcDecoder(scope);
        decoder.AddParameterSet(encoder.VideoParameterSet.Span);
        decoder.AddParameterSet(encoder.SequenceParameterSet.Span);
        decoder.AddParameterSet(encoder.PictureParameterSet.Span);
        var max = (1 << bitDepth) - 1;
        for (var index = 0; index < pictureCount; index++)
        {
            for (var plane = 0; plane < (chromaFormatIdc is 0 ? 1 : 3); plane++)
            {
                var buffer = encoder.GetSourcePlane(plane);
                for (var y = 0; y < buffer.Height; y++)
                {
                    var row = buffer.GetRow(y);
                    for (var x = 0; x < row.Length; x++)
                    {
                        var position = ((y % pageSide) * pageSide) + ((x + index) % pageSide) + (plane * 7);
                        var value = isUneven && x >= 32 ? 90 + ((x + y) / 4) : data.IsEmpty ? 0 : data[position % data.Length];
                        row[x] = (ushort)(value * max / 255);
                    }
                }
            }

            encoder.BeginFrame();
            while (!encoder.Encode(CancellationToken.None))
            {
            }

            // The pictures are not reordered: each one is output as soon as it is decoded
            var payload = encoder.Payload.ToArray();
            decoder.SetInput(payload, 0, payload.Length, nalLengthSize: 4);
            var picture = decoder.DecodeNextOutputPicture(CancellationToken.None);
            FuzzAssert.True(picture is not null, "The output has no picture");
            try
            {
                for (var plane = 0; plane < picture.PlaneCount; plane++)
                {
                    var decoded = picture.GetPlane(plane);
                    var expected = encoder.Reconstruction.GetPlane(plane);
                    for (var y = 0; y < decoded.Height; y++)
                    {
                        FuzzAssert.True(expected.GetRow(y).SequenceEqual(decoded.GetRow(y)), $"The row {y} of the plane {plane} is not the row that the encoder reconstructed");
                    }

                    if (isLossless)
                    {
                        var source = encoder.GetSourcePlane(plane);
                        for (var y = 0; y < source.Height; y++)
                        {
                            FuzzAssert.True(source.GetRow(y).SequenceEqual(decoded.GetRow(y)[..source.Width]), $"The row {y} of the plane {plane} is not the row of the source");
                        }
                    }
                }
            }
            finally
            {
                picture.Release();
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetHevcEncoderSeeds()
    {
        // The contents of the unit tests: text, whose blocks skip the transform, shades, whose levels are chosen, and flat
        // pictures, at every effort, in every chroma format
        var text = new byte[256];
        var shades = new byte[256];
        var state = 4321u;
        for (var i = 0; i < text.Length; i++)
        {
            state = (state * 1103515245) + 12345;
            text[i] = ((state >> 16) % 4) is 0 ? (byte)20 : (byte)250;
            shades[i] = (byte)(((i % 16) * 9) + ((i / 16) * 5) + ((state >> 20) % 6));
        }

        for (var effort = 0; effort <= 9; effort++)
        {
            yield return ($"text-effort-{effort}", [(byte)(0x10 | effort), 55, 0xBA, 13, .. text]);
        }

        yield return ("shades-444-effort-9", [0x39, 70, 0xAB, 13, .. shades]);
        yield return ("shades-422-10-bits", [0x25, 30, 0xAB, 0x1D, .. shades]);
        yield return ("shades-gray-12-bits", [0x07, 95, 0xAB, 0x2D, .. shades]);
        yield return ("text-wavefront-optimized", [0xD5, 45, 0xFF, 12, .. text]);
        yield return ("shades-uneven", [0x15, 40, 0xFF, 0x8D, .. shades]);
        yield return ("text-uneven-wavefront-effort-9", [0x59, 60, 0xFF, 0x9D, .. text]);
        yield return ("text-sequence", [0x15, 50, 0xBA, 0x4D, .. text]);
        yield return ("shades-sequence-effort-9", [0x19, 65, 0xBA, 0x4D, .. shades]);
        yield return ("text-lossless", [0x35, 200, 0xBA, 13, .. text]);
        yield return ("flat", [0x15, 50, 0xBA, 0, 128]);
    }
}
