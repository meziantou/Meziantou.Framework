using System.Globalization;
using System.Runtime.InteropServices;
using Meziantou.Framework.WebPlatform.Css.Cascade;
using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Css.Values;

namespace Meziantou.Framework.WebPlatform.Rendering;

/// <summary>
/// A color of the display list: the components of an sRGB color from 0 to 1, not premultiplied. The CSS colors are gamut
/// mapped to the gamut of the surface they are painted on (<see cref="FromCss(CssColor, RenderingColorSpace)"/>): the components of the colors of a Display
/// P3 surface that are outside of the sRGB gamut (e.g. <c>color(display-p3 0 1 0)</c>) are outside of [0, 1] (extended sRGB).
/// </summary>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct DisplayColor(float R, float G, float B, float A)
{
    /// <summary>Transparent black.</summary>
    public static DisplayColor Transparent => default;

    /// <summary>The longest text of a color memoized by <see cref="Parse(string)"/> (the longer values are rarely repeated).</summary>
    private const int MaxParsedColorLength = 256;

    /// <summary>The number of colors memoized by <see cref="Parse(string)"/> above which they are forgotten.</summary>
    private const int MaxParsedColorCount = 1024;

    /// <summary>The colors parsed by <see cref="Parse(string)"/> on the current thread, by text (null when the text is not a color).</summary>
    [ThreadStatic]
    private static Dictionary<string, DisplayColor?>? s_parsedColors;

    /// <summary>Opaque black.</summary>
    public static DisplayColor Black { get; } = new(0, 0, 0, 1);

    /// <summary>Opaque white.</summary>
    public static DisplayColor White { get; } = new(1, 1, 1, 1);

    /// <summary>Whether the color is fully transparent: painting it has no effect with the default compositing.</summary>
    public bool IsTransparent => A <= 0;

    /// <summary>Whether the color is fully opaque.</summary>
    public bool IsOpaque => A >= 1;

    /// <summary>Creates an opaque color from 8-bit sRGB components.</summary>
    public static DisplayColor FromRgb(byte r, byte g, byte b) => new(r / 255f, g / 255f, b / 255f, 1);

    /// <summary>Returns the color with its alpha multiplied by a factor (e.g. <c>fill-opacity</c>).</summary>
    public DisplayColor MultiplyAlpha(double factor) => this with { A = (float)(A * Math.Clamp(factor, 0, 1)) };

    /// <summary>
    /// Converts a used color (https://drafts.csswg.org/css-color-4/#resolving-color-values, e.g. the resolved value of a color
    /// property) to a display color, or returns null when it is not a color.
    /// </summary>
    /// <param name="color">The color.</param>
    /// <param name="gamut">
    /// The color space of the surface the color is painted on: the colors outside of its gamut are CSS gamut mapped
    /// (https://drafts.csswg.org/css-color-4/#css-gamut-mapping), as the surfaces have 8-bit components.
    /// </param>
    public static DisplayColor? FromCss(CssColor color, RenderingColorSpace gamut = RenderingColorSpace.Srgb)
    {
        // The legacy sRGB colors (rgb(), hsl() and hwb() without none) are 8-bit colors whose components are clamped to
        // [0, 255] (https://drafts.csswg.org/css-color-4/#css-serialization-of-srgb), as in the browsers: e.g.
        // hsl(120, 200%, 50%) is lime
        if (color.LegacyRgb)
            return new DisplayColor((float)Math.Clamp((color.Channels[0] ?? 0) / 255, 0, 1), (float)Math.Clamp((color.Channels[1] ?? 0) / 255, 0, 1), (float)Math.Clamp((color.Channels[2] ?? 0) / 255, 0, 1), (float)Math.Clamp(color.Alpha ?? 0, 0, 1));

        if (CssColorConversion.FromColor(color) is not { } components)
            return null;

        // https://drafts.csswg.org/css-color-4/#missing: the missing components (none) are zero when the color is rendered,
        // the alpha included
        return FromCss(components, gamut, defaultAlpha: 0);
    }

    /// <summary>Converts a used color painted by the current thread to a display color (<see cref="FromCssPainted(CssColorComponents, double)"/>), or returns null when it is not a color.</summary>
    internal static DisplayColor? FromCssPainted(CssColor color)
    {
        if (color.LegacyRgb)
            return FromCss(color);

        return CssColorConversion.FromColor(color) is { } components ? FromCssPainted(components, defaultAlpha: 0) : null;
    }

    /// <summary>
    /// Converts the components of a color painted by the current thread to a display color: the channels outside of sRGB, or of the
    /// gamut of the current <see cref="PaintForGamut"/> scope, are clipped, as the browsers paint the documents (they are kept when
    /// the scope keeps the colors outside of sRGB). The CSS gamut mapping only applies to the colors of the canvases.
    /// </summary>
    internal static DisplayColor FromCssPainted(CssColorComponents color, double defaultAlpha)
    {
        switch (CurrentGamutScope)
        {
            case { IsDetection: true } detection:
                if (!detection.HasOutOfGamutColors)
                {
                    var unmapped = FromCssUnmapped(color, defaultAlpha);
                    if (IsOutOfGamut(unmapped.R) || IsOutOfGamut(unmapped.G) || IsOutOfGamut(unmapped.B))
                    {
                        detection.HasOutOfGamutColors = true;
                    }
                }

                break;

            case { Gamut: { } gamut }:
                return FromCssClipped(color, gamut, defaultAlpha);

            case { }:
                return FromCssUnmapped(color, defaultAlpha);
        }

        return FromCssClipped(color, RenderingColorSpace.Srgb, defaultAlpha);

        static bool IsOutOfGamut(float component) => component is < -0.0001f or > 1.0001f;
    }

    /// <summary>
    /// The gamut of the colors painted by the current thread, when it is not the sRGB gamut of the documents (see
    /// <see cref="PaintForGamut"/>), or the detection of the colors outside of it.
    /// </summary>
    [field: ThreadStatic]
    internal static GamutScope? CurrentGamutScope { get; set; }

    /// <summary>
    /// The gamut the colors painted by the current thread are converted to: the one of the current <see cref="PaintForGamut"/>
    /// scope (null when the colors outside of sRGB are kept), or sRGB.
    /// </summary>
    internal static RenderingColorSpace? PaintedGamut => CurrentGamutScope is { IsDetection: false } scope ? scope.Gamut : RenderingColorSpace.Srgb;

    /// <summary>Detects the colors outside of sRGB that are converted by the current thread until the scope is disposed.</summary>
    internal static GamutScope DetectOutOfGamutColors() => new(isDetection: true, gamut: null);

    /// <summary>
    /// Converts the colors to the gamut of another surface than the document until the scope is disposed, or keeps the colors outside of
    /// sRGB when the gamut is null (a floating-point surface).
    /// </summary>
    internal static GamutScope PaintForGamut(RenderingColorSpace? gamut) => new(isDetection: false, gamut);

    internal sealed class GamutScope : IDisposable
    {
        private readonly GamutScope? _previous;

        public GamutScope(bool isDetection, RenderingColorSpace? gamut)
        {
            IsDetection = isDetection;
            Gamut = gamut;
            _previous = CurrentGamutScope;
            CurrentGamutScope = this;
        }

        public bool IsDetection { get; }

        public RenderingColorSpace? Gamut { get; }

        public bool HasOutOfGamutColors { get; set; }

        public void Dispose() => CurrentGamutScope = _previous;
    }

    /// <summary>Converts a CSS color to extended sRGB without gamut mapping, for floating-point canvases.</summary>
    internal static DisplayColor? FromCssUnmapped(CssColor color)
    {
        if (color.LegacyRgb)
            return FromCss(color);

        return CssColorConversion.FromColor(color) is { } components ? FromCssUnmapped(components, defaultAlpha: 0) : null;
    }

    /// <summary>Converts the components of a color to extended sRGB without gamut mapping.</summary>
    private static DisplayColor FromCssUnmapped(CssColorComponents color, double defaultAlpha)
    {
        var channels = CssColorConversion.FromXyz("srgb", CssColorConversion.ToXyz(color.Space, [color.Channels[0] ?? 0, color.Channels[1] ?? 0, color.Channels[2] ?? 0]));
        return new DisplayColor((float)channels[0], (float)channels[1], (float)channels[2], (float)Math.Clamp(color.Alpha ?? defaultAlpha, 0, 1));
    }

    /// <summary>
    /// Converts the components of a color to a display color, whose channels are clipped to the gamut of a surface. The colors
    /// whose lightness is 0% or 100% are black or white whatever their other components
    /// (https://drafts.csswg.org/css-color-4/#specifying-lab-lch), as when they are CSS gamut mapped.
    /// </summary>
    internal static DisplayColor FromCssClipped(CssColorComponents color, RenderingColorSpace gamut, double defaultAlpha)
    {
        if (color.Space is "lab" or "lch" or "oklab" or "oklch")
        {
            // The tolerance avoids a discontinuity for the values that are equal to the limits once they are rounded (WPT css/css-color/oklab-l-almost-1.html)
            const double Tolerance = 0.00001;
            var lightness = (color.Channels[0] ?? 0) / (color.Space is "lab" or "lch" ? 100 : 1);
            if (lightness is <= Tolerance or >= 1 - Tolerance)
            {
                var channel = lightness <= Tolerance ? 0f : 1f;
                return new DisplayColor(channel, channel, channel, (float)Math.Clamp(color.Alpha ?? defaultAlpha, 0, 1));
            }
        }

        if (gamut != RenderingColorSpace.DisplayP3)
        {
            var rgb = CssColorConversion.ToSrgb(color.Space, [color.Channels[0] ?? 0, color.Channels[1] ?? 0, color.Channels[2] ?? 0]);
            return new DisplayColor((float)Math.Clamp(rgb[0], 0, 1), (float)Math.Clamp(rgb[1], 0, 1), (float)Math.Clamp(rgb[2], 0, 1), (float)Math.Clamp(color.Alpha ?? defaultAlpha, 0, 1));
        }

        var p3 = CssColorConversion.FromXyz("display-p3", CssColorConversion.ToXyz(color.Space, [color.Channels[0] ?? 0, color.Channels[1] ?? 0, color.Channels[2] ?? 0]));
        var channels = CssColorConversion.FromXyz("srgb", CssColorConversion.ToXyz("display-p3", [Math.Clamp(p3[0], 0, 1), Math.Clamp(p3[1], 0, 1), Math.Clamp(p3[2], 0, 1)]));
        return new DisplayColor((float)channels[0], (float)channels[1], (float)channels[2], (float)Math.Clamp(color.Alpha ?? defaultAlpha, 0, 1));
    }

    /// <summary>Converts the components of a color to a display color, CSS gamut mapped to the gamut of a surface (<see cref="FromCss(CssColor, RenderingColorSpace)"/>).</summary>
    internal static DisplayColor FromCss(CssColorComponents color, RenderingColorSpace gamut, double defaultAlpha)
    {
        double[] channels = [color.Channels[0] ?? 0, color.Channels[1] ?? 0, color.Channels[2] ?? 0];
        var alpha = (float)Math.Clamp(color.Alpha ?? defaultAlpha, 0, 1);
        if (gamut == RenderingColorSpace.DisplayP3)
        {
            var p3 = CssColorConversion.GamutMap(color.Space, channels, "display-p3");
            var srgb = CssColorConversion.FromXyz("srgb", CssColorConversion.ToXyz("display-p3", p3));
            return new DisplayColor((float)srgb[0], (float)srgb[1], (float)srgb[2], alpha);
        }

        var rgb = CssColorConversion.GamutMap(color.Space, channels, "srgb");
        return new DisplayColor((float)rgb[0], (float)rgb[1], (float)rgb[2], alpha);
    }

    /// <summary>Whether the conversion of a CSS color to a display color only depends on the color: false in the scopes that change it (see <see cref="PaintForGamut"/>).</summary>
    internal static bool IsConversionConstant => CurrentGamutScope is null && !CssColor.KeepsOutOfRangeRgb;

    /// <summary>Parses a used color serialized by the style engine (e.g. <c>rgb(255, 0, 0)</c>), or returns null when it is not a color.</summary>
    public static DisplayColor? Parse(string value)
    {
        switch (value)
        {
            case "transparent" or "rgba(0, 0, 0, 0)":
                return Transparent;

            case "rgb(0, 0, 0)":
                return Black;

            case "rgb(255, 255, 255)":
                return White;
        }

        // The result only depends on the text (currentcolor, the system colors and light-dark() use their initial values), except
        // in the scopes that change how the colors are converted: the colors of the animations and of the other gamuts are not memoized
        if (!IsConversionConstant || value.Length > MaxParsedColorLength)
            return ParseUncached(value);

        var colors = s_parsedColors ??= new Dictionary<string, DisplayColor?>(StringComparer.Ordinal);
        if (colors.TryGetValue(value, out var result))
            return result;

        result = ParseUncached(value);
        if (colors.Count >= MaxParsedColorCount)
        {
            colors.Clear();
        }

        colors[value] = result;
        return result;
    }

    /// <summary>Parses a used color serialized by the style engine without the memoized colors of <see cref="Parse(string)"/>.</summary>
    internal static DisplayColor? ParseUncached(string value) => CssValueComputer.ParseCssColorValue(value) is { } color ? FromCssPainted(color) : null;

    /// <summary>Returns the color as <c>#rrggbb</c>, or <c>#rrggbbaa</c> when it is not opaque (the components are clamped and rounded to 8 bits).</summary>
    public override string ToString()
    {
        var text = string.Create(CultureInfo.InvariantCulture, $"#{ToByte(R):x2}{ToByte(G):x2}{ToByte(B):x2}");
        return IsOpaque ? text : string.Create(CultureInfo.InvariantCulture, $"{text}{ToByte(A):x2}");

        static int ToByte(float value) => (int)Math.Round(Math.Clamp(value, 0, 1) * 255, MidpointRounding.AwayFromZero);
    }
}

/// <summary>Whether a shape is filled or stroked.</summary>
internal enum PaintStyle : byte
{
    /// <summary>The interior of the shape is painted (with the fill rule of its path).</summary>
    Fill,

    /// <summary>The outline of the shape is painted with the <see cref="DisplayPaint.Stroke"/> properties.</summary>
    Stroke,
}

/// <summary>
/// The compositing and blending operators (https://drafts.fxtf.org/compositing-1/): the Porter-Duff operators of
/// <c>globalCompositeOperation</c> and the blend modes of <c>mix-blend-mode</c>, <c>background-blend-mode</c> and the canvas.
/// </summary>
internal enum BlendMode : byte
{
    /// <summary>source-over (the default).</summary>
    Normal,

    /// <summary>copy.</summary>
    Copy,

    /// <summary>clear (the destination is cleared where the source is drawn).</summary>
    Clear,

    /// <summary>source-in.</summary>
    SourceIn,

    /// <summary>source-out.</summary>
    SourceOut,

    /// <summary>source-atop.</summary>
    SourceAtop,

    /// <summary>destination-over.</summary>
    DestinationOver,

    /// <summary>destination-in (e.g. a mask layer).</summary>
    DestinationIn,

    /// <summary>destination-out.</summary>
    DestinationOut,

    /// <summary>destination-atop.</summary>
    DestinationAtop,

    /// <summary>xor.</summary>
    Xor,

    /// <summary>lighter (https://drafts.fxtf.org/compositing-1/#porterduffcompositingoperators_plus).</summary>
    Lighter,

    /// <summary>plus-lighter (https://drafts.fxtf.org/compositing-2/#porterduffcompositingoperators_plus_lighter).</summary>
    PlusLighter,

    /// <summary>multiply.</summary>
    Multiply,

    /// <summary>screen.</summary>
    Screen,

    /// <summary>overlay.</summary>
    Overlay,

    /// <summary>darken.</summary>
    Darken,

    /// <summary>lighten.</summary>
    Lighten,

    /// <summary>color-dodge.</summary>
    ColorDodge,

    /// <summary>color-burn.</summary>
    ColorBurn,

    /// <summary>hard-light.</summary>
    HardLight,

    /// <summary>soft-light.</summary>
    SoftLight,

    /// <summary>difference.</summary>
    Difference,

    /// <summary>exclusion.</summary>
    Exclusion,

    /// <summary>hue.</summary>
    Hue,

    /// <summary>saturation.</summary>
    Saturation,

    /// <summary>color.</summary>
    Color,

    /// <summary>luminosity.</summary>
    Luminosity,
}

/// <summary>The fill rules of the paths (https://svgwg.org/svg2-draft/painting.html#FillRuleProperty).</summary>
internal enum FillRule : byte
{
    /// <summary>nonzero.</summary>
    NonZero,

    /// <summary>evenodd.</summary>
    EvenOdd,
}

/// <summary>The shapes of the ends of the open subpaths of a stroke (https://svgwg.org/svg2-draft/painting.html#StrokeLinecapProperty).</summary>
internal enum LineCap : byte
{
    /// <summary>butt.</summary>
    Butt,

    /// <summary>round.</summary>
    Round,

    /// <summary>square.</summary>
    Square,
}

/// <summary>The shapes of the corners of a stroke (https://svgwg.org/svg2-draft/painting.html#StrokeLinejoinProperty).</summary>
internal enum LineJoin : byte
{
    /// <summary>miter.</summary>
    Miter,

    /// <summary>round.</summary>
    Round,

    /// <summary>bevel.</summary>
    Bevel,
}

/// <summary>The properties of a stroke.</summary>
/// <param name="Width">The width of the stroke (0 is a hairline of one device pixel).</param>
/// <param name="Cap">The shape of the ends of the open subpaths.</param>
/// <param name="Join">The shape of the corners.</param>
/// <param name="MiterLimit">The limit of the ratio of the miter length to the stroke width.</param>
/// <param name="Dashes">The lengths of the dashes and of the gaps (an even number of positive values), or null for a solid stroke.</param>
/// <param name="DashOffset">The distance into the dash pattern at the start of each subpath.</param>
internal sealed record StrokeStyle(double Width, LineCap Cap = LineCap.Butt, LineJoin Join = LineJoin.Miter, double MiterLimit = 4, double[]? Dashes = null, double DashOffset = 0)
{
    /// <summary>
    /// The maximum number of dashes of a stroke: beyond, the stroke is not dashed, as in Chromium (Skia gives up dashing a path
    /// beyond 1 million dashes).
    /// </summary>
    public const double MaxDashCount = 1_000_000;
}

/// <summary>
/// How an image is sampled when it is scaled (https://drafts.csswg.org/css-images-3/#the-image-rendering): the backend chooses
/// the filters of each quality.
/// </summary>
internal enum ImageSampling : byte
{
    /// <summary><c>auto</c>, <c>smooth</c>: a smooth interpolation (e.g. bilinear with mipmaps).</summary>
    Smooth,

    /// <summary><c>high-quality</c>: a higher quality interpolation (e.g. bicubic).</summary>
    HighQuality,

    /// <summary><c>pixelated</c>, <c>crisp-edges</c>: the nearest neighbor.</summary>
    Pixelated,
}

/// <summary>How a shader is extended outside of its area: the gradients outside of their stops, the images outside of their bounds.</summary>
internal enum SpreadMode : byte
{
    /// <summary>The edge color is repeated (the edge pixels of an image).</summary>
    Pad,

    /// <summary>The pattern is repeated.</summary>
    Repeat,

    /// <summary>The pattern is repeated and mirrored.</summary>
    Reflect,

    /// <summary>Nothing is painted (transparent black).</summary>
    Decal,
}

/// <summary>A color stop of a gradient: its offset from 0 to 1 and its color.</summary>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct GradientStop(double Offset, DisplayColor Color);

/// <summary>
/// A shader of a <see cref="DisplayPaint"/>: the color of each point of a painted shape (a gradient, an image pattern), in the
/// coordinates of the display list where the shape is drawn, transformed by <see cref="LocalTransform"/>.
/// </summary>
internal abstract record DisplayShader
{
    /// <summary>The transform from the coordinates of the shader to the coordinates of the shape, or null for the identity.</summary>
    public DisplayMatrix? LocalTransform { get; init; }
}

/// <summary>
/// A gradient (https://drafts.csswg.org/css-images-3/#gradients, https://html.spec.whatwg.org/multipage/canvas.html#canvasgradient):
/// the colors are interpolated between the stops in sRGB, premultiplied by alpha when <see cref="InterpolatesPremultiplied"/>
/// is set (the other interpolation color spaces of CSS are expanded into more stops by the painting).
/// </summary>
internal abstract record GradientShader(GradientStop[] Stops, SpreadMode Spread) : DisplayShader
{
    /// <summary>Whether the colors are interpolated premultiplied by alpha (https://drafts.csswg.org/css-color-4/#interpolation-alpha).</summary>
    public bool InterpolatesPremultiplied { get; init; } = true;
}

/// <summary>A linear gradient from <paramref name="Start"/> (offset 0) to <paramref name="End"/> (offset 1).</summary>
internal sealed record LinearGradientShader(PhysicalOffset Start, PhysicalOffset End, GradientStop[] Stops, SpreadMode Spread = SpreadMode.Pad) : GradientShader(Stops, Spread);

/// <summary>
/// A radial gradient between two circles (https://html.spec.whatwg.org/multipage/canvas.html#dom-context-2d-createradialgradient):
/// the offset 0 is the start circle, 1 the end circle. The elliptical gradients of CSS are circles scaled by <see cref="DisplayShader.LocalTransform"/>.
/// </summary>
internal sealed record RadialGradientShader(PhysicalOffset StartCenter, double StartRadius, PhysicalOffset EndCenter, double EndRadius, GradientStop[] Stops, SpreadMode Spread = SpreadMode.Pad) : GradientShader(Stops, Spread);

/// <summary>
/// A conic gradient around <paramref name="Center"/> (https://drafts.csswg.org/css-images-4/#conic-gradients,
/// https://html.spec.whatwg.org/multipage/canvas.html#dom-context-2d-createconicgradient): the offset 0 is at
/// <paramref name="StartAngle"/> (in radians, clockwise from the positive x axis), the offsets increase clockwise.
/// </summary>
internal sealed record ConicGradientShader(PhysicalOffset Center, double StartAngle, GradientStop[] Stops, SpreadMode Spread = SpreadMode.Pad) : GradientShader(Stops, Spread);

/// <summary>
/// An image pattern (the tiles of a background image, a canvas pattern): the image is drawn with its top-left corner at the
/// origin, one CSS px per image pixel, transformed by <see cref="DisplayShader.LocalTransform"/>, and extended in each axis.
/// </summary>
internal sealed record ImageShader(PaintImage Image, SpreadMode SpreadX, SpreadMode SpreadY, ImageSampling Sampling = ImageSampling.Smooth) : DisplayShader
{
    /// <summary>
    /// The area of the image that is drawn (in image pixels), or null for the whole image: the image is cropped to it, at the
    /// same position, and extended from its edges. The pixels outside of the area are never sampled, so a scaled slice of an
    /// image (a slice of a border image) has no color of the pixels next to it at its edges.
    /// </summary>
    public PhysicalRect? SourceRect { get; init; }

    /// <summary>
    /// Whether each repeated tile is the image scaled alone, as the image of a replaced box (the tiles of a background image):
    /// the edges of a scaled tile are then interpolated with the pixels of the image only, where the filter of a repeated image
    /// mixes its first row with its last one. A canvas pattern is a repeated image (its edges are mixed, as in the browsers).
    /// </summary>
    public bool ScalesTiles { get; init; }
}

/// <summary>
/// The image of a shader in a rectangle from (0, 0) to <paramref name="Size"/>, filtered (the <c>filter()</c> image function,
/// https://drafts.fxtf.org/filter-effects/#FilterCSSImageValue): transparent outside of the rectangle.
/// </summary>
internal sealed record FilteredShader(DisplayShader Content, PhysicalSize Size, DisplayFilter[] Filters) : DisplayShader;

/// <summary>
/// The drawing of a display list in a rectangle from (0, 0) to <paramref name="Size"/> (an SVG image painted by its document, the
/// tile of an SVG pattern, https://svgwg.org/svg2-draft/pservers.html#PatternElement): transparent outside of the rectangle.
/// </summary>
internal sealed record DisplayListShader(DisplayList Content, PhysicalSize Size) : DisplayShader
{
    /// <summary>
    /// Whether the display list is the drawing of a canvas (a paint worklet, https://drafts.css-houdini.org/css-paint-api-1/): it
    /// is rasterized into a bitmap of the resolution of the device, with the precision of the bitmaps of the canvases.
    /// </summary>
    public bool IsCanvasRecording { get; init; }
}

/// <summary>
/// A pattern of tiles (the tiles of a background layer, https://drafts.csswg.org/css-backgrounds/#background-repeat): the
/// <paramref name="Content"/> shader fills the tile from (0, 0) to <paramref name="TileSize"/>, and the tile is repeated every
/// <paramref name="TileSize"/> + <paramref name="Spacing"/> in the axes whose spread mode is <see cref="SpreadMode.Repeat"/>
/// (the spacing is transparent; <see cref="SpreadMode.Decal"/> paints a single tile in that axis), transformed by <see cref="DisplayShader.LocalTransform"/>.
/// </summary>
internal sealed record TiledShader(DisplayShader Content, PhysicalSize TileSize, PhysicalSize Spacing, SpreadMode SpreadX, SpreadMode SpreadY) : DisplayShader;

/// <summary>
/// How a shape, a text or an image is painted: a color or a shader, filled or stroked, composited with a blend mode.
/// </summary>
internal sealed record DisplayPaint
{
    /// <summary>Creates a paint that fills with a color.</summary>
    public DisplayPaint(DisplayColor color)
    {
        Color = color;
    }

    /// <summary>The color, or the alpha the shader is multiplied by (only the alpha of the color is used with a shader).</summary>
    public DisplayColor Color { get; init; }

    /// <summary>The shader, or null for the solid <see cref="Color"/>.</summary>
    public DisplayShader? Shader { get; init; }

    /// <summary>Whether the shapes are filled or stroked.</summary>
    public PaintStyle Style { get; init; }

    /// <summary>The properties of the stroke when <see cref="Style"/> is <see cref="PaintStyle.Stroke"/>.</summary>
    public StrokeStyle? Stroke { get; init; }

    /// <summary>The compositing and blending operator.</summary>
    public BlendMode BlendMode { get; init; }

    /// <summary>Whether the edges are antialiased.</summary>
    public bool AntiAlias { get; init; } = true;

    /// <summary>
    /// The standard deviation of a Gaussian blur of the coverage of the shape (a blurred shadow, https://drafts.csswg.org/css-backgrounds/#shadow-blur),
    /// or 0.
    /// </summary>
    public double BlurSigma { get; init; }

    /// <summary>Creates a paint that strokes with a color.</summary>
    public static DisplayPaint ForStroke(DisplayColor color, StrokeStyle stroke) => new(color) { Style = PaintStyle.Stroke, Stroke = stroke };
}

/// <summary>
/// A filter effect of a layer (https://drafts.fxtf.org/filter-effects/#FilterProperty): the CSS filter functions are blurs,
/// drop shadows and color matrices; the filters of the SVG filter elements are graphs of primitives (#376, #377).
/// </summary>
internal abstract record DisplayFilter
{
    /// <summary>
    /// Returns the area that filters can draw in from the drawings in a rectangle: the rectangle with the reach of the blurs and
    /// of the offsets of the shadows, within the regions of the SVG filters; null when it is not known.
    /// </summary>
    public static PhysicalRect? GetReach(DisplayFilter[] filters, PhysicalRect bounds)
    {
        var rect = bounds;
        foreach (var filter in filters)
        {
            switch (filter)
            {
                case BlurFilter blur:
                    rect = rect.Expand(new Sides<double>(3 * Math.Abs(blur.DeviationY), 3 * Math.Abs(blur.DeviationX), 3 * Math.Abs(blur.DeviationY), 3 * Math.Abs(blur.DeviationX)));
                    break;
                case DropShadowFilter shadow:
                    var reach = 3 * Math.Abs(shadow.Deviation);
                    rect = rect.Union(rect.Translate(shadow.Offset).Expand(new Sides<double>(reach, reach, reach, reach)));
                    break;
                case FilterGraph graph:
                    rect = graph.Region;
                    break;
                case ColorMatrixFilter or LuminanceToAlphaFilter:
                    break;
                default:
                    return null;
            }
        }

        return double.IsFinite(rect.Width) && double.IsFinite(rect.Height) && double.IsFinite(rect.X) && double.IsFinite(rect.Y) ? rect : null;
    }
}

/// <summary>A Gaussian blur (https://drafts.fxtf.org/filter-effects/#funcdef-filter-blur), with a standard deviation per axis.</summary>
internal sealed record BlurFilter(double DeviationX, double DeviationY) : DisplayFilter;

/// <summary>A drop shadow (https://drafts.fxtf.org/filter-effects/#funcdef-filter-drop-shadow): the alpha of the input offset, blurred and colored, below the input.</summary>
internal sealed record DropShadowFilter(PhysicalOffset Offset, double Deviation, DisplayColor Color) : DisplayFilter
{
    /// <summary>
    /// Whether only the shadow is drawn, without the input over it (e.g. the shadows of the canvas, composited separately from
    /// the shapes, https://html.spec.whatwg.org/multipage/canvas.html#drawing-model).
    /// </summary>
    public bool ShadowOnly { get; init; }
}

/// <summary>
/// A color matrix (https://drafts.fxtf.org/filter-effects/#feColorMatrixElement): 4 rows of 5 values that compute R, G, B, A
/// (not premultiplied, from 0 to 1) from R, G, B, A and 1. The functions brightness(), contrast(), grayscale(), hue-rotate(),
/// invert(), opacity(), saturate() and sepia() are color matrices.
/// </summary>
internal sealed record ColorMatrixFilter(float[] Matrix) : DisplayFilter;
