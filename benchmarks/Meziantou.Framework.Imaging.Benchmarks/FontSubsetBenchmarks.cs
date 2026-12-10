using BenchmarkDotNet.Attributes;
using Meziantou.Framework.Imaging.Benchmarks.Infrastructure;
using Meziantou.Framework.Imaging.Typography;

namespace Meziantou.Framework.Imaging.Benchmarks;

/// <summary>
/// Font subsetting, as a PDF document embeds a font: about 80 glyphs of a font with TrueType outlines (Noto Sans
/// Duployan, 3,059 glyphs), with and without the instructions, and of a font with CFF outlines (Noto Sans CJK JP,
/// 1,099 glyphs). The glyphs are spread over the whole font.
/// </summary>
[Config(typeof(WorkloadConfig))]
public class FontSubsetBenchmarks
{
    private FontFace _trueType = null!;
    private FontFace _cff = null!;
    private int[] _trueTypeGlyphs = null!;
    private int[] _cffGlyphs = null!;

    [GlobalSetup]
    public void Setup()
    {
        _trueType = Font.Load(ReadResource("fonts/NotoSansDuployan-Regular.subset.ttf")).Face;
        _cff = Font.Load(ReadResource("fonts/NotoSansCJKjp-Regular.subset.otf")).Face;
        _trueTypeGlyphs = [.. Enumerable.Range(0, _trueType.GlyphCount).Where(glyph => glyph % 38 == 5)];
        _cffGlyphs = [.. Enumerable.Range(0, _cff.GlyphCount).Where(glyph => glyph % 14 == 5)];
    }

    [Benchmark(Baseline = true)]
    [Workload("Noto Sans Duployan (3,059 glyphs): 80 glyphs, with instructions", ReturnsOutputBytes = true)]
    public int SubsetTrueTypeHinted() => FontSubsetter.SubsetTrueType(_trueType, _trueTypeGlyphs, keepHinting: true).Length;

    [Benchmark]
    [Workload("Noto Sans Duployan (3,059 glyphs): 80 glyphs, without instructions", ReturnsOutputBytes = true)]
    public int SubsetTrueTypeUnhinted() => FontSubsetter.SubsetTrueType(_trueType, _trueTypeGlyphs, keepHinting: false).Length;

    [Benchmark]
    [Workload("Noto Sans CJK JP (CFF, 1,099 glyphs): 79 glyphs", ReturnsOutputBytes = true)]
    public int SubsetCff() => FontSubsetter.SubsetCff(_cff, _cffGlyphs, "ABCDEF+Subset").Length;

    private static byte[] ReadResource(string name)
    {
        using var resource = typeof(FontSubsetBenchmarks).Assembly.GetManifestResourceStream(name) ?? throw new InvalidOperationException($"The resource '{name}' is missing.");
        using var buffer = new MemoryStream();
        resource.CopyTo(buffer);
        return buffer.ToArray();
    }
}
