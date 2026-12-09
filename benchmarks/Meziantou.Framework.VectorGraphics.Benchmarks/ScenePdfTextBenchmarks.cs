using BenchmarkDotNet.Attributes;
using Meziantou.Framework.Pdf.VectorGraphics;

namespace Meziantou.Framework.VectorGraphics.Benchmarks;

/// <summary>Draws a scene of 40 labels as PDF with an embedded font: without spacing, and with a letter spacing, which lays each label out in clusters.</summary>
[MemoryDiagnoser]
public class ScenePdfTextBenchmarks
{
    private static readonly string[] Labels = ["Revenue (k€)", "Quarter", "Operating margin", "North America", "Europe, Middle East and Africa", "Asia Pacific", "Total", "Forecast for the next year"];

    private Scene _scene = null!;
    private Scene _spacedScene = null!;

    [Params("LiberationSans-Regular.woff2", "NotoSans-Regular.subset.ttf")]
    public string FontFile { get; set; } = "LiberationSans-Regular.woff2";

    [GlobalSetup]
    public void Setup()
    {
        var fonts = SceneFontCollection.Load(Path.Combine(AppContext.BaseDirectory, "TestData", FontFile));
        _scene = CreateScene(fonts, letterSpacing: 0);
        _spacedScene = CreateScene(fonts, letterSpacing: 1);
    }

    [Benchmark]
    public int Text() => _scene.ToPdf().Pages.Count;

    [Benchmark]
    public int Text_LetterSpacing() => _spacedScene.ToPdf().Pages.Count;

    private static Scene CreateScene(SceneFontCollection fonts, double letterSpacing)
    {
        var scene = new Scene(600, 800, fonts.FontFamily) { Fonts = fonts };
        for (var i = 0; i < 40; i++)
        {
            scene.Root.Add(new SceneText(10, 20 + (i * 19), Labels[i % Labels.Length], new SceneFont(12), SceneColor.Black) { LetterSpacing = letterSpacing });
        }

        return scene;
    }
}
