using System.Globalization;
using System.Numerics;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the decoder of the S3TC (DXT) blocks of <c>WEBGL_compressed_texture_s3tc</c>. The first byte selects the
/// format (DXT1 RGB, DXT1 RGBA, DXT3, DXT5) and the next bytes are its blocks: every texel is a color with components in
/// [0, 1], the DXT1 RGB texels are opaque, the DXT1 RGBA texels are opaque or transparent black, and the DXT3 alphas are
/// multiples of 1/15.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private static readonly uint[] S3tcFormats = [0x83F0, 0x83F1, 0x83F2, 0x83F3];

    [FuzzTarget("webplatform-s3tc")]
    [FuzzSeedSource(nameof(GetS3tcBlocksSeeds))]
    public static void S3tcBlocks(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
            return;

        var format = S3tcFormats[data[0] % S3tcFormats.Length];
        var blockBytes = format is 0x83F0 or 0x83F1 ? 8 : 16;
        Span<Vector4> texels = stackalloc Vector4[16];
        Span<Vector4> again = stackalloc Vector4[16];
        for (var offset = 1; offset + blockBytes <= data.Length && offset < 1 + (64 * blockBytes); offset += blockBytes)
        {
            var block = data.Slice(offset, blockBytes);
            S3tc.DecodeBlock(format, block, texels);
            S3tc.DecodeBlock(format, block, again);
            FuzzAssert.True(texels.SequenceEqual(again), "the decoding is deterministic");
            foreach (var texel in texels)
            {
                FuzzAssert.True(IsUnit(texel.X) && IsUnit(texel.Y) && IsUnit(texel.Z) && IsUnit(texel.W), "the components are in [0, 1]");
                switch (format)
                {
                    case 0x83F0:
                        FuzzAssert.True(texel.W == 1, "the DXT1 RGB texels are opaque");
                        break;
                    case 0x83F1:
                        FuzzAssert.True(texel.W == 1 || texel == Vector4.Zero, "the DXT1 RGBA texels are opaque or transparent black");
                        break;
                    case 0x83F2:
                        FuzzAssert.True(MathF.Abs((texel.W * 15) - MathF.Round(texel.W * 15, MidpointRounding.ToEven)) < 1e-4f, "the DXT3 alphas have 4 bits");
                        break;
                }
            }
        }

        static bool IsUnit(float value) => value is >= 0 and <= 1;
    }

    private static IEnumerable<(string Name, byte[] Data)> GetS3tcBlocksSeeds()
    {
        byte[][] seeds =
        [
            // DXT1 RGB: red and blue, the four palette entries
            [0, 0x00, 0xF8, 0x1F, 0x00, 0xE4, 0xE4, 0xE4, 0xE4],

            // DXT1 RGBA in the 3-color mode: the index 3 is transparent black
            [1, 0x1F, 0x00, 0x00, 0xF8, 0xFF, 0x1B, 0x00, 0xE4],

            // DXT3: explicit alphas, then a white and black color block
            [2, 0x10, 0x32, 0x54, 0x76, 0x98, 0xBA, 0xDC, 0xFE, 0xFF, 0xFF, 0x00, 0x00, 0x00, 0x55, 0xAA, 0xFF],

            // DXT5: the 8-alpha and the 6-alpha modes
            [3, 0xFF, 0x00, 0x88, 0xC6, 0xFA, 0x88, 0xC6, 0xFA, 0xE0, 0x07, 0x00, 0x00, 0x1B, 0x1B, 0x1B, 0x1B,
                0x00, 0xFF, 0x88, 0xC6, 0xFA, 0x88, 0xC6, 0xFA, 0x00, 0x00, 0xE0, 0x07, 0xE4, 0xE4, 0xE4, 0xE4],
        ];

        for (var i = 0; i < seeds.Length; i++)
        {
            yield return ("s3tc-blocks-" + i.ToString(CultureInfo.InvariantCulture), seeds[i]);
        }
    }
}
