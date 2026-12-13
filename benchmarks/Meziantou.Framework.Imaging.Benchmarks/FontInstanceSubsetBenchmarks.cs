using BenchmarkDotNet.Attributes;
using Meziantou.Framework.Imaging.Benchmarks.Infrastructure;
using Meziantou.Framework.Imaging.Typography;

namespace Meziantou.Framework.Imaging.Benchmarks;

/// <summary>
/// Subsetting of an instance of a variable font with CFF2 outlines (Noto Sans CJK JP, 566 glyphs, bold), as a PDF
/// document embeds it: every glyph of the font, and 12 glyphs spread over the whole font.
/// </summary>
[Config(typeof(WorkloadConfig))]
public class FontInstanceSubsetBenchmarks
{
    private FontFace _face = null!;
    private int[] _allGlyphs = null!;
    private int[] _fewGlyphs = null!;

    [GlobalSetup]
    public void Setup()
    {
        _face = Font.Load(ReadResource("fonts/NotoSansCJKjp-Variable.subset.otf")).Face.WithCoordinates([700 << 16]);
        _allGlyphs = [.. Enumerable.Range(0, _face.GlyphCount)];
        _fewGlyphs = [.. Enumerable.Range(0, _face.GlyphCount).Where(glyph => glyph % 50 == 5)];
    }

    [Benchmark(Baseline = true)]
    [Workload("Noto Sans CJK JP (CFF2, bold instance, 566 glyphs): all the glyphs", ReturnsOutputBytes = true)]
    public int SubsetAllGlyphs() => FontSubsetter.SubsetCff(_face, _allGlyphs, "ABCDEF+Subset").Length;

    [Benchmark]
    [Workload("Noto Sans CJK JP (CFF2, bold instance, 566 glyphs): 12 glyphs", ReturnsOutputBytes = true)]
    public int SubsetFewGlyphs() => FontSubsetter.SubsetCff(_face, _fewGlyphs, "ABCDEF+Subset").Length;

    private static byte[] ReadResource(string name)
    {
        using var resource = typeof(FontInstanceSubsetBenchmarks).Assembly.GetManifestResourceStream(name) ?? throw new InvalidOperationException($"The resource '{name}' is missing.");
        using var buffer = new MemoryStream();
        resource.CopyTo(buffer);
        return buffer.ToArray();
    }
}
