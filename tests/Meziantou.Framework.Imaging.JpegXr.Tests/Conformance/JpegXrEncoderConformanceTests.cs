using Meziantou.Framework.Imaging.Formats;
using Meziantou.Framework.Imaging.TestHarness.Adapters;
using Meziantou.Framework.Imaging.TestHarness.Golden;
using static Meziantou.Framework.Imaging.Tests.Conformance.LosslessEncoderAssertions;

namespace Meziantou.Framework.Imaging.Tests.Conformance;

/// <summary>
/// Lossless JPEG XR encoding of every raw reference of the golden corpus, in every pixel format, with a layout of tiles and
/// an overlap that change with the case: every sample must be reproduced, including the colors of fully transparent pixels.
/// The library reads the output back; jxrlib decodes the same kinds of output in <c>InteropTests/JpegXrInteropTests</c>.
/// </summary>
public sealed class JpegXrEncoderConformanceTests
{
    public static TheoryData<string, string> Cases() => LosslessEncoderAssertions.Cases();

    [Theory]
    [MemberData(nameof(Cases))]
    public void EncodingPreservesEverySample(string id, string format)
    {
        var fixture = GoldenCorpus.Default.Get(id);
        var pixelFormat = Enum.Parse<PixelFormat>(format);
        var index = id.Length;
        foreach (var (name, source) in EncoderSources.GetStills(fixture, pixelFormat))
        {
            var encoder = new JpegXrEncoder
            {
                MetadataHandling = MetadataHandling.Strip,
                Overlap = (JpegXrOverlap)(1 + (index % 3)),
                TileWidth = index % 2 * 32,
                TileHeight = index % 5 == 0 ? 16 : 0,
            };
            index++;
            var context = $"{id} {name} as {pixelFormat}, {encoder.Overlap}, tiles of {encoder.TileWidth}x{encoder.TileHeight}";
            using var image = EncoderSources.CreateImage(source, pixelFormat);
            var data = Encode(image, encoder);
            AssertLibraryReadsBack(data, PixelFormats.GetBitsPerComponent(pixelFormat) == 16 ? ToRgba16(source) : ToRgba8(source), context);

            // Gray pixels with alpha have no format of their own
            Assert.Equal(pixelFormat switch
            {
                PixelFormat.Bgra32 or PixelFormat.La16 => PixelFormat.Rgba32,
                PixelFormat.La32 => PixelFormat.Rgba64,
                _ => pixelFormat,
            }, Image.Identify(data).PixelFormat);
        }
    }
}
