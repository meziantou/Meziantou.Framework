using BenchmarkDotNet.Attributes;
using Meziantou.Framework.Imaging.Benchmarks.Infrastructure;
using Meziantou.Framework.Imaging.Drawing;
using Meziantou.Framework.Imaging.Typography;

namespace Meziantou.Framework.Imaging.Benchmarks;

/// <summary>
/// Blurs, shadows, filters and clip masks that cover most of a canvas, from one too small to use several workers to a large one,
/// with one worker and with several of them.
/// </summary>
/// <remarks>The profile command runs them with the default size and number of workers, or with the ones it is given (<c>Size=256 Workers=1</c>).</remarks>
[Config(typeof(WorkloadConfig))]
public class ParallelEffectBenchmarks : IDisposable
{
    private static readonly GradientStop[] Stops = [new(0, new Rgba64(65535, 0, 0, 65535)), new(0.3, new Rgba64(0, 65535, 0, 65535)), new(0.7, new Rgba64(0, 0, 65535, 32768)), new(1, new Rgba64(65535, 65535, 0, 65535))];

    private Image<Rgba32> _image = null!;
    private VectorPath _clip = null!;
    private Brush _gradient = null!;
    private FilterGraph _morphology = null!;
    private FilterGraph _convolution = null!;
    private FilterGraph _lighting = null!;
    private FilterGraph _turbulence = null!;
    private FilterGraph _displacement = null!;
    private FilterGraph _pointwise = null!;
    private BlurFilter _weightedBlur = null!;
    private BlurFilter _boxBlur = null!;
    private DropShadowFilter _shadow = null!;
    private TextLayout _text = null!;
    private GlyphCache _glyphs = null!;

    /// <summary>Gets or sets the width of the canvas, whose height is three quarters of it.</summary>
    [Params(256, 1024, 3072)]
    public int Size { get; set; } = 1024;

    [Params(1, 4, 8)]
    public int Workers { get; set; } = 8;

    private int Height => Size * 3 / 4;

    [GlobalSetup]
    public void Setup()
    {
        // The convolutions of a draw call count every weight they apply toward the limit of the pixels
        var limits = new ImageResourceLimits { MaxTotalPixels = long.MaxValue, MaxLiveAllocationBytes = 4L * 1024 * 1024 * 1024 };
        _image = new Image<Rgba32>(Size, Height, new Rgba32(255, 255, 255), new ImageConfiguration { MaxDegreeOfParallelism = Workers, Limits = limits });
        _gradient = new LinearGradientBrush(new PointD(0, 0), new PointD(Size, Height), Stops);
        _image.Draw(_gradient, static (canvas, brush) => canvas.Fill(brush));
        _clip = new VectorPathBuilder().AddEllipse(new PointD(Size / 2.0, Height / 2.0), Size * 0.45, Height * 0.45).Build();
        using (var font = typeof(ParallelEffectBenchmarks).Assembly.GetManifestResourceStream("fonts/NotoSans-Regular.subset.ttf")!)
        {
            // About 60 lines, whatever the size of the canvas
            var style = new TextStyle(Font.Load(font), Height / 82.0);
            _text = TextLayout.Create(string.Join(' ', Enumerable.Repeat("The quick brown fox jumps over the lazy dog.", 150)), style, new TextLayoutOptions { MaxWidth = Size });
        }

        _glyphs = new GlyphCache(8 << 20);
        _weightedBlur = new BlurFilter(1.5);
        _boxBlur = new BlurFilter(12);
        _shadow = new DropShadowFilter(new Rgba64(0, 0, 0, 40000), new PointD(6, 8), 8);
        _morphology = new FilterGraph(new MorphologyPrimitive(FilterMorphologyOperator.Dilate, 4, 4));
        _convolution = new FilterGraph(new ConvolveMatrixPrimitive(3, 3, [0, -1, 0, -1, 5, -1, 0, -1, 0]));
        _lighting = new FilterGraph(
            new GaussianBlurPrimitive(3, 3) { Input = FilterInput.SourceAlpha },
            new SpecularLightingPrimitive(new PointLight(Size / 2.0, -50, 200), new Rgba64(65535, 65535, 60000, 65535)) { SurfaceScale = 5, SpecularExponent = 20 });
        _turbulence = new FilterGraph(new TurbulencePrimitive(FilterTurbulenceType.FractalNoise, 0.02, 0.03, 4, 7));
        _displacement = new FilterGraph(new DisplacementMapPrimitive(20, FilterInput.SourceGraphic) { XChannel = FilterChannel.Red, YChannel = FilterChannel.Green });
        _pointwise = new FilterGraph(
            new ComponentTransferPrimitive { Red = TransferFunction.CreateGamma(1, 0.8, 0), Green = TransferFunction.CreateLinear(0.9, 0.05) },
            new ColorMatrixPrimitive(ColorMatrix.CreateSepia(0.4)),
            new OffsetPrimitive(new PointD(3.5, 2)),
            new CompositePrimitive(FilterCompositeOperator.Over, FilterInput.SourceGraphic),
            new BlendPrimitive(BlendMode.Multiply, FilterInput.SourceGraphic),
            new MergePrimitive(FilterInput.SourceGraphic, FilterInput.Previous));
    }

    [GlobalCleanup]
    public void Cleanup() => Dispose();

    public void Dispose()
    {
        _image?.Dispose();
        GC.SuppressFinalize(this);
    }

    [Benchmark]
    [Workload("Blur 6 of an ellipse")]
    public int Blur()
    {
        _image.Draw(this, static (canvas, state) => canvas.Blur(6, state.DrawEllipse));
        return _image.Width;
    }

    [Benchmark]
    [Workload("Blur 32 of an ellipse")]
    public int BlurLarge()
    {
        _image.Draw(this, static (canvas, state) => canvas.Blur(32, state.DrawEllipse));
        return _image.Width;
    }

    [Benchmark]
    [Workload("Blur 6 of the whole canvas: blur of the backdrop")]
    public int BlurBackdrop()
    {
        _image.Draw(static canvas => canvas.BlurBackdrop(6));
        return _image.Width;
    }

    [Benchmark]
    [Workload("Shadow of an ellipse, with a blur of 8")]
    public int DropShadow()
    {
        _image.Draw(this, static (canvas, state) => canvas.Shadow(new Rgba64(0, 0, 0, 40000), new PointD(6, 8), 8, state.DrawEllipse));
        return _image.Width;
    }

    [Benchmark]
    [Workload("Inner shadow of an ellipse, with a blur of 8")]
    public int InnerShadow()
    {
        _image.Draw(this, static (canvas, state) => canvas.InnerShadow(new Rgba64(0, 0, 0, 40000), new PointD(6, 8), 8, state.DrawEllipse));
        return _image.Width;
    }

    [Benchmark]
    [Workload("Blur filter 1.5 of an ellipse: Gaussian weights")]
    public int FilterBlurWeights() => Filter(_weightedBlur);

    [Benchmark]
    [Workload("Blur filter 12 of an ellipse: three box blurs per axis")]
    public int FilterBlurBoxes() => Filter(_boxBlur);

    [Benchmark]
    [Workload("Drop shadow filter 8 of an ellipse")]
    public int FilterDropShadow() => Filter(_shadow);

    [Benchmark]
    [Workload("Layer over the backdrop of the whole canvas blurred by a filter of 12")]
    public int BackdropLayer()
    {
        _image.Draw(this, static (canvas, state) => canvas.BackdropLayer(state._boxBlur, new RectangleD(0, 0, state.Size, state.Height), 1, static _ => { }));
        return _image.Width;
    }

    [Benchmark]
    [Workload("Dilation by 4 pixels of an ellipse")]
    public int FilterMorphology() => Filter(_morphology);

    [Benchmark]
    [Workload("3x3 convolution of an ellipse")]
    public int FilterConvolution() => Filter(_convolution);

    [Benchmark]
    [Workload("Specular light on the blurred alpha of an ellipse")]
    public int FilterLighting() => Filter(_lighting);

    [Benchmark]
    [Workload("Fractal noise of 4 octaves over the canvas")]
    public int FilterTurbulence() => Filter(_turbulence);

    [Benchmark]
    [Workload("Displacement of an ellipse by its own colors")]
    public int FilterDisplacement() => Filter(_displacement);

    [Benchmark]
    [Workload("Component transfer, color matrix, offset, composite, blend and merge of an ellipse")]
    public int FilterPointwise() => Filter(_pointwise);

    [Benchmark]
    [Workload("Gradient over the canvas clipped to an ellipse")]
    public int ClipEllipse()
    {
        _image.Draw(this, static (canvas, state) => canvas.Clip(state._clip, inner => inner.Fill(state._gradient)));
        return _image.Width;
    }

    [Benchmark]
    [Workload("Ellipse seen through the luminance of the gradient of the canvas")]
    public int LuminanceMask()
    {
        _image.Draw(this, static (canvas, state) => canvas.Mask(state, static (mask, state) => mask.Fill(state._gradient), static (content, state) => state.DrawEllipse(content), MaskMode.Luminance));
        return _image.Width;
    }

    [Benchmark]
    [Workload("Page of text over the canvas")]
    public int TextPage()
    {
        _image.Draw(this, static (canvas, state) => canvas.FillText(state._gradient, state._text, new PointD(0, 0)));
        return _image.Width;
    }

    [Benchmark]
    [Workload("Page of text over the canvas, with glyph masks")]
    public int TextPageGlyphMasks()
    {
        _image.Draw(this, static (canvas, state) => canvas.GlyphMasks(state._glyphs, state, static (inner, state) => inner.FillText(state._gradient, state._text, new PointD(0, 0))));
        return _image.Width;
    }

    private void DrawEllipse(DrawingCanvas canvas) => canvas.FillEllipse(_gradient, new PointD(Size / 2.0, Height / 2.0), Size * 0.45, Height * 0.45);

    private int Filter(Filter filter)
    {
        _image.Draw((Benchmarks: this, Filter: filter), static (canvas, state) => canvas.Filter(state.Filter, state.Benchmarks.DrawEllipse));
        return _image.Width;
    }
}
