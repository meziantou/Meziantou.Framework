using BenchmarkDotNet.Attributes;
using Meziantou.Framework.Imaging.VectorGraphics;

namespace Meziantou.Framework.VectorGraphics.Benchmarks;

/// <summary>Draws scenes of many shapes as images. Each shape has its own paints, as the conversion of a <see cref="SceneColor"/> to a paint creates one.</summary>
[MemoryDiagnoser]
public class SceneImageRenderBenchmarks
{
    private Scene _chart = null!;
    private Scene _scatter = null!;

    [GlobalSetup]
    public void Setup()
    {
        _chart = CreateChart();
        _scatter = CreateScatter();
    }

    // 21 dashed grid lines, 300 filled and stroked bars, and a line series
    [Benchmark]
    public int Chart() => Render(_chart);

    // 2000 filled and stroked circles
    [Benchmark]
    public int Scatter() => Render(_scatter);

    private static int Render(Scene scene)
    {
        using var image = scene.ToImage();
        return image.Width;
    }

    private static Scene CreateChart()
    {
        var scene = new Scene(800, 600, "sans-serif") { Background = SceneColor.White };
        for (var i = 0; i <= 20; i++)
        {
            scene.Root.Add(new SceneLine(50, 50 + (i * 25.123), 780, 50 + (i * 25.123)) { Stroke = (SceneColor)"#e5e7eb", StrokeDashArray = [2, 3] });
        }

        for (var i = 0; i < 300; i++)
        {
            var height = 10 + (i * 7.3 % 450.7);
            scene.Root.Add(new SceneRectangle(50 + (i * 2.41), 550 - height, 2.1, height) { Fill = (SceneColor)"#3b82f6", Stroke = (SceneColor)"#1d4ed8", StrokeWidth = 0.5 });
        }

        var builder = new PathBuilder().MoveTo(50, 300);
        for (var i = 1; i < 200; i++)
        {
            builder.LineTo(50 + (i * 3.651), 300 + (Math.Sin(i / 10.0) * 120.123456));
        }

        scene.Root.Add(new ScenePath(builder.Build()) { Fill = null, Stroke = (SceneColor)"#ef4444", StrokeWidth = 2 });
        return scene;
    }

    private static Scene CreateScatter()
    {
        var scene = new Scene(800, 600, "sans-serif") { Background = SceneColor.White };
        for (var i = 0; i < 2000; i++)
        {
            scene.Root.Add(new SceneCircle(20 + (i * 37.7 % 760), 20 + (i * 53.3 % 560), 3) { Fill = (SceneColor)"#3b82f680", Stroke = (SceneColor)"#1d4ed8", StrokeWidth = 1 });
        }

        return scene;
    }
}
