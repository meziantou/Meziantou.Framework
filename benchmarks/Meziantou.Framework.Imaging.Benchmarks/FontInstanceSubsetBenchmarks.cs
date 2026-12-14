using BenchmarkDotNet.Attributes;
using Meziantou.Framework.Imaging.Benchmarks.Infrastructure;
using Meziantou.Framework.Imaging.Typography;

namespace Meziantou.Framework.Imaging.Benchmarks;

/// <summary>
/// Subsetting of an instance of a variable font, as a PDF document embeds it: every glyph of the font, and a few glyphs
/// spread over the whole font. The fonts are Noto Sans CJK JP (CFF2 outlines) and Noto Sans (TrueType outlines), in bold.
/// </summary>
[Config(typeof(WorkloadConfig))]
public class FontInstanceSubsetBenchmarks
{
    private FontFace _face = null!;
    private int[] _allGlyphs = null!;
    private int[] _fewGlyphs = null!;
    private FontFace _trueTypeFace = null!;
    private int[] _allTrueTypeGlyphs = null!;
    private int[] _fewTrueTypeGlyphs = null!;

    [GlobalSetup]
    public void Setup()
    {
        _face = Font.Load(ReadResource("fonts/NotoSansCJKjp-Variable.subset.otf")).Face.WithCoordinates([700 << 16]);
        _allGlyphs = [.. Enumerable.Range(0, _face.GlyphCount)];
        _fewGlyphs = [.. Enumerable.Range(0, _face.GlyphCount).Where(glyph => glyph % 50 == 5)];

        var trueTypeFace = Font.Load(ReadResource("fonts/NotoSans-Variable.subset.ttf")).Face;
        var coordinates = new int[trueTypeFace.Axes.Length];
        for (var i = 0; i < coordinates.Length; i++)
        {
            coordinates[i] = trueTypeFace.Axes[i].Tag == ShapingFeature.ToTag("wght") ? 700 << 16 : trueTypeFace.Axes[i].Default;
        }

        _trueTypeFace = trueTypeFace.WithCoordinates(coordinates);
        _allTrueTypeGlyphs = [.. Enumerable.Range(0, _trueTypeFace.GlyphCount)];
        _fewTrueTypeGlyphs = [.. Enumerable.Range(0, _trueTypeFace.GlyphCount).Where(glyph => glyph % 20 == 5)];
    }

    [Benchmark(Baseline = true)]
    [Workload("Noto Sans CJK JP (CFF2, bold instance, 566 glyphs): all the glyphs", ReturnsOutputBytes = true)]
    public int SubsetAllGlyphs() => FontSubsetter.SubsetCff(_face, _allGlyphs, "ABCDEF+Subset").Length;

    [Benchmark]
    [Workload("Noto Sans CJK JP (CFF2, bold instance, 566 glyphs): 12 glyphs", ReturnsOutputBytes = true)]
    public int SubsetFewGlyphs() => FontSubsetter.SubsetCff(_face, _fewGlyphs, "ABCDEF+Subset").Length;

    [Benchmark]
    [Workload("Noto Sans (TrueType, bold instance): all the glyphs", ReturnsOutputBytes = true)]
    public int SubsetAllTrueTypeGlyphs() => FontSubsetter.SubsetTrueType(_trueTypeFace, _allTrueTypeGlyphs).Length;

    [Benchmark]
    [Workload("Noto Sans (TrueType, bold instance): a glyph out of 20", ReturnsOutputBytes = true)]
    public int SubsetFewTrueTypeGlyphs() => FontSubsetter.SubsetTrueType(_trueTypeFace, _fewTrueTypeGlyphs).Length;

    private static byte[] ReadResource(string name)
    {
        using var resource = typeof(FontInstanceSubsetBenchmarks).Assembly.GetManifestResourceStream(name) ?? throw new InvalidOperationException($"The resource '{name}' is missing.");
        using var buffer = new MemoryStream();
        resource.CopyTo(buffer);
        return buffer.ToArray();
    }
}
