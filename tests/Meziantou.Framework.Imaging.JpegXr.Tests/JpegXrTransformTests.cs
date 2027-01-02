using Meziantou.Framework.Imaging.Internals;

#pragma warning disable CA5394 // The samples must be the same each time the tests run

namespace Meziantou.Framework.Imaging.Tests;

/// <summary>
/// The transforms of JPEG XR are lossless: each forward function undoes the inverse one bit for bit, whatever the values are.
/// The inverse ones are checked against files of another encoder.
/// </summary>
public sealed class JpegXrTransformTests
{
    private delegate void Transform(Span<int> values);

    private static void AssertInverse(int length, Transform forward, Transform inverse)
    {
        var random = new Random(length);
        for (var i = 0; i < 2000; i++)
        {
            // From flat blocks to the largest samples of 16 bits, scaled by 8
            var range = 1 << (i % 20);
            var values = Enumerable.Range(0, length).Select(_ => random.Next(-range, range + 1)).ToArray();
            var transformed = values.ToArray();
            forward(transformed);
            inverse(transformed);
            Assert.Equal(values, transformed);
            inverse(transformed);
            forward(transformed);
            Assert.Equal(values, transformed);
        }
    }

    [Fact]
    public void TheFirstLevelIsReversible()
    {
        AssertInverse(
            16,
            values =>
            {
                var source = values.ToArray();
                JpegXrTransform.ForwardFirstLevel(source, 4, values);
            },
            values =>
            {
                var destination = new int[16];
                JpegXrTransform.InverseFirstLevel(values, destination, 4);
                destination.CopyTo(values);
            });
    }

    [Fact]
    public void TheSecondLevelIsReversible()
    {
        AssertInverse(16, JpegXrTransform.ForwardSecondLevel, JpegXrTransform.InverseSecondLevel);
        AssertInverse(8, JpegXrTransform.ForwardSecondLevel422, JpegXrTransform.InverseSecondLevel422);
        AssertInverse(4, JpegXrTransform.ForwardSecondLevel420, JpegXrTransform.InverseSecondLevel420);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheOverlapFiltersAreReversible(bool isSecondLevel)
    {
        AssertInverse(
            16,
            values => JpegXrTransform.ForwardOverlap4x4(values[..4], values[4..8], values[8..12], values[12..], isSecondLevel),
            values => JpegXrTransform.Overlap4x4(values[..4], values[4..8], values[8..12], values[12..], isSecondLevel, legacy: false, legacyQuantizer: 0));
        AssertInverse(
            4,
            values => JpegXrTransform.ForwardOverlapEdge4(ref values[0], ref values[1], ref values[2], ref values[3]),
            values => JpegXrTransform.OverlapEdge4(ref values[0], ref values[1], ref values[2], ref values[3], legacy: false));
        AssertInverse(
            4,
            values => JpegXrTransform.ForwardOverlap2x2(ref values[0], ref values[1], ref values[2], ref values[3]),
            values => JpegXrTransform.Overlap2x2(ref values[0], ref values[1], ref values[2], ref values[3], legacy: false));
        AssertInverse(
            2,
            values => JpegXrTransform.ForwardOverlapEdge2(ref values[0], ref values[1]),
            values => JpegXrTransform.OverlapEdge2(ref values[0], ref values[1], legacy: false));
    }
}
