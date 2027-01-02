using Meziantou.Framework.Imaging.TestHarness.Fixtures;
using Meziantou.Framework.Imaging.TestHarness.Golden;

namespace Meziantou.Framework.Imaging.Tests.Conformance;

/// <summary>
/// The JPEG XR fixtures of the golden corpus cover what the decoder reads: the generic suites compare every valid fixture with
/// its reference (<c>EagerLoadConformanceTests</c>), and these tests check that every feature has fixtures, and that the files
/// the decoder rejects are identified as JPEG XR.
/// </summary>
public sealed class JpegXrDecoderConformanceTests
{
    [Theory]
    [InlineData("jxr.samples=gray8")]
    [InlineData("jxr.samples=gray16")]
    [InlineData("jxr.samples=gray-fixed16")]
    [InlineData("jxr.samples=gray-half")]
    [InlineData("jxr.samples=gray-float")]
    [InlineData("jxr.samples=rgb8")]
    [InlineData("jxr.samples=rgb16")]
    [InlineData("jxr.samples=rgb-fixed16")]
    [InlineData("jxr.samples=rgb-half")]
    [InlineData("jxr.samples=bgra8")]
    [InlineData("jxr.samples=rgba16")]
    [InlineData("jxr.samples=rgba-half")]
    [InlineData("jxr.samples=rgba-float")]
    [InlineData("jxr.compression=lossless")]
    [InlineData("jxr.compression=lossy")]
    [InlineData("jxr.order=spatial")]
    [InlineData("jxr.order=frequency")]
    [InlineData("jxr.overlap=0")]
    [InlineData("jxr.overlap=1")]
    [InlineData("jxr.overlap=2")]
    [InlineData("jxr.chroma=400")]
    [InlineData("jxr.chroma=420")]
    [InlineData("jxr.chroma=422")]
    [InlineData("jxr.chroma=444")]
    [InlineData("jxr.bands=no-flexbits")]
    [InlineData("jxr.bands=no-highpass")]
    [InlineData("jxr.bands=dc-only")]
    [InlineData("jxr.trimmed-flexbits")]
    [InlineData("jxr.alpha=codestream")]
    [InlineData("jxr.alpha=plane")]
    [InlineData("jxr.tiles")]
    [InlineData("jxr.container-version=0")]
    [InlineData("jxr.resolution")]
    [InlineData("jxr.orientation")]
    [InlineData("jxr.icc")]
    [InlineData("jxr.xmp")]
    public void EveryFeatureHasValidFixtures(string feature)
    {
        Assert.Contains(GoldenCorpus.Default.Fixtures, fixture => fixture.IsValid && fixture.Entry.HasFeature(feature));
    }

    [Fact]
    public void ErrorFixturesAreIdentifiedAsJpegXr()
    {
        var fixtures = GoldenCorpus.Default.Fixtures.Where(fixture => fixture.Entry.Format == "jxr" && !fixture.IsValid).ToList();
        Assert.NotEmpty(fixtures);
        foreach (var fixture in fixtures)
        {
            Assert.Equal(ImageFormat.JpegXr, Image.DetectFormat(fixture.ReadInput()));
        }
    }
}
