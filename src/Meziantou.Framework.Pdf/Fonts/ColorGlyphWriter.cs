using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Meziantou.Framework.Fonts;
using Meziantou.Framework.Imaging;

namespace Meziantou.Framework.Pdf.Fonts;

/// <summary>
/// Writes the glyph descriptions of the Type 3 fonts (ISO 32000-2, 9.6.4) of an embedded font: the paints of the
/// <c>COLR</c> table, the images of the <c>sbix</c> and <c>CBDT</c> tables, or the outline of the glyph filled with the
/// color of the text. The glyphs set their own colors (<c>d0</c>): the parts of a glyph that have the color of the text
/// keep the fill color the text is shown with.
/// </summary>
/// <remarks>
/// The layers of a glyph are transparency groups, composed with the blend modes of PDF; the operators of Porter and Duff
/// are made of soft masks. The gradients that PDF shadings draw as the font does (linear and radial gradients that pad)
/// are shadings of their own; the other ones are sampled on a grid. The opacity of the stops of a gradient is a soft mask.
/// </remarks>
internal sealed class ColorGlyphWriter
{
    // The samples of each side of the grid of a gradient that is sampled
    private const int GridSize = 64;

    // The number of intervals between two stops of different opacities in the function of the colors of a shading
    private const int PremultipliedSteps = 16;

    private readonly PdfDocument _document;
    private readonly EmbeddedPdfFont _font;
    private readonly Dictionary<long, PdfExtGState> _opacities = [];
    private readonly Dictionary<PdfBlendMode, PdfExtGState> _blendModes = [];
    private readonly Dictionary<ColorImage, PdfImage> _images = new(ReferenceEqualityComparer.Instance);
    private PdfFunction? _invert;

    public ColorGlyphWriter(PdfDocument document, EmbeddedPdfFont font)
    {
        _document = document;
        _font = font;
    }

    /// <summary>Writes the description of a glyph: its width (<c>d0</c>), then what it draws, in units of 1/1000 em.</summary>
    /// <returns>The box of what the glyph draws, in units of 1/1000 em; <see langword="null"/> when it draws nothing.</returns>
    public PdfRectangle? Write(PdfContentBuilder builder, int glyph)
    {
        var width = _font.GetWidth(glyph);
        builder.AppendRawContent(Encoding.ASCII.GetBytes(width.ToString("0.###", CultureInfo.InvariantCulture) + " 0 d0"));
        if (Prepare(glyph, out var box) is not { } draw)
            return null;

        // Some readers measure a glyph with what it paints, and put the emojis whose boxes are far apart on different lines when
        // they read the text: the box of a character, outside of the clip, paints nothing and has the size of the glyphs of a text
        if (width > 0 && _font.Ascent > _font.Descent)
        {
            builder.SaveGraphicsState().Rectangle(-10000, 0, 1, 1).Clip().EndPath()
                .Rectangle(0, Math.Round(_font.Descent, MidpointRounding.ToEven), Math.Round(width, MidpointRounding.ToEven), Math.Round(_font.Ascent - _font.Descent, MidpointRounding.ToEven)).Fill().RestoreGraphicsState();
        }

        var scale = 1000d / _font.Face.UnitsPerEm;
        builder.SaveGraphicsState().Transform(new PdfMatrix(scale, 0, 0, scale, 0, 0));
        draw(builder);
        builder.RestoreGraphicsState();
        return new PdfRectangle(box.Left * scale, box.Bottom * scale, box.Right * scale, box.Top * scale);
    }

    /// <summary>Reads what a glyph draws, which validates it, before anything is written.</summary>
    /// <param name="glyph">The glyph.</param>
    /// <param name="box">The box of what the glyph draws, in font units.</param>
    /// <returns>What draws the glyph in font units; <see langword="null"/> when it draws nothing.</returns>
    private Action<PdfContentBuilder>? Prepare(int glyph, out PdfRectangle box)
    {
        box = default;
        var face = _font.Face;
        using var scratch = new GlyphScratch(face.Data.Environment.CreateAllocator("Pdf"));
        if (_font.DrawsColorGlyphs)
        {
            try
            {
                // (reading the entry of a glyph of malformed color tables fails too)
                var budget = new GlyphBudget(face.Data.Limits);
                if (face.IsColorGlyph(glyph) && face.BuildColorGlyph(glyph, palette: 0, scratch, ref budget) is { } colorGlyph)
                {
                    if (colorGlyph.IsEmpty)
                        return null;

                    var outlines = new Dictionary<int, PathCommand[]>();
                    foreach (var op in colorGlyph.Ops)
                    {
                        if (op.Kind is ColorOpKind.FillGlyph or ColorOpKind.PushClipGlyph && !outlines.ContainsKey(op.Glyph))
                        {
                            outlines.Add(op.Glyph, DecodeOutline(op.Glyph, scratch, throwOnError: true) ?? []);
                        }
                    }

                    box = new PdfRectangle(colorGlyph.XMin, colorGlyph.YMin, colorGlyph.XMax, colorGlyph.YMax);
                    return builder => DrawColorGlyph(builder, colorGlyph, outlines);
                }
            }
            catch (FontException)
            {
                // A malformed color glyph is drawn as its outline
            }
        }

        if ((_font.DrawsColorGlyphs || face.IsBitmapOnly) && TryCreateBitmap(glyph, out var image, out var rectangle, out var isMirrored))
        {
            box = rectangle;
            if (isMirrored)
            {
                // The image is mirrored in its rectangle
                return builder => builder
                    .SaveGraphicsState()
                    .Transform(new PdfMatrix(-1, 0, 0, 1, rectangle.Left + rectangle.Right, 0))
                    .DrawImage(image, rectangle.Left, rectangle.Bottom, rectangle.Width, rectangle.Height)
                    .RestoreGraphicsState();
            }

            return builder => builder.DrawImage(image, rectangle.Left, rectangle.Bottom, rectangle.Width, rectangle.Height);
        }

        if (DecodeOutline(glyph, scratch, throwOnError: false) is { Length: > 0 } outline)
        {
            box = GetBox(outline);
            return builder =>
            {
                WritePath(builder, outline, matrix: null);
                builder.Fill();
            };
        }

        return null;
    }

    /// <summary>Gets the box of the points of an outline, which contains its curves.</summary>
    private static PdfRectangle GetBox(PathCommand[] outline)
    {
        var (left, bottom, right, top) = (double.MaxValue, double.MaxValue, double.MinValue, double.MinValue);
        foreach (var command in outline)
        {
            if (command.Kind == PathCommandKind.Close)
                continue;

            Add(command.X1, command.Y1);
            if (command.Kind == PathCommandKind.CurveTo)
            {
                Add(command.X2, command.Y2);
                Add(command.X3, command.Y3);
            }
        }

        return left <= right ? new PdfRectangle(left, bottom, right, top) : default;

        void Add(double x, double y)
        {
            left = Math.Min(left, x);
            bottom = Math.Min(bottom, y);
            right = Math.Max(right, x);
            top = Math.Max(top, y);
        }
    }

    private PathCommand[]? DecodeOutline(int glyph, GlyphScratch scratch, bool throwOnError)
    {
        var face = _font.Face;
        var recorder = new PathRecorder();
        try
        {
            var budget = new GlyphBudget(face.Data.Limits);
            face.DecodeOutline(glyph, recorder, scratch, ref budget);
        }
        catch (FontException) when (!throwOnError)
        {
            return null;
        }

        return [.. recorder.Commands];
    }

    /// <summary>Finds the image of a glyph in the largest strike of the font, and its rectangle in font units.</summary>
    private bool TryCreateBitmap(int glyph, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out PdfImage? image, out PdfRectangle rectangle, out bool isMirrored)
    {
        var face = _font.Face;
        image = null;
        rectangle = default;
        isMirrored = false;
        try
        {
            if (!face.TryGetBitmapGlyph(glyph, double.MaxValue, out var bitmap) || bitmap.PixelsPerEmX <= 0 || bitmap.PixelsPerEmY <= 0)
                return false;

            isMirrored = bitmap.IsMirrored;
            int sourceWidth;
            int sourceHeight;
            if (bitmap.Format is BitmapGlyphFormat.Mask or BitmapGlyphFormat.Bgra)
            {
                // A bitmap without pixels, such as the one of a space, draws nothing
                if (bitmap.Width <= 0 || bitmap.Height <= 0)
                    return false;

                var budget = new GlyphBudget(face.Data.Limits);
                var decoded = face.DecodeBitmap(bitmap, ref budget);
                image = GetImage(decoded);
                (sourceWidth, sourceHeight) = (decoded.Width, decoded.Height);
            }
            else
            {
                image = PdfImage.Load(face.Data.Bytes.Span.Slice(bitmap.Offset, bitmap.Length));
                (sourceWidth, sourceHeight) = (image.Width, image.Height);
            }

            // The image as the font places it: a pixel of the strike is a fraction of the em
            var unitsPerPixelX = (double)face.UnitsPerEm / bitmap.PixelsPerEmX;
            var unitsPerPixelY = (double)face.UnitsPerEm / bitmap.PixelsPerEmY;
            var left = bitmap.Left * unitsPerPixelX;
            var top = bitmap.Bottom is { } bottom ? (bottom + sourceHeight) * unitsPerPixelY : bitmap.Top * unitsPerPixelY;
            var height = sourceHeight * unitsPerPixelY;
            rectangle = PdfRectangle.FromSize(left, top - height, sourceWidth * unitsPerPixelX, height);
            return double.IsFinite(rectangle.Width) && double.IsFinite(rectangle.Height);
        }
        catch (Exception ex) when (ex is FontException or ArgumentException)
        {
            // A malformed image draws nothing
            image = null;
            return false;
        }
    }

    private PdfImage GetImage(ColorImage image)
    {
        if (!_images.TryGetValue(image, out var result))
        {
            using var pixels = Image.WrapMemory<Rgba32>(image.Pixels.ToArray(), image.Width, image.Height);
            result = PdfImage.FromImage(pixels);
            _images.Add(image, result);
        }

        return result;
    }

    /// <summary>Runs the operations of the display list of a color glyph.</summary>
    private void DrawColorGlyph(PdfContentBuilder root, ColorGlyph glyph, Dictionary<int, PathCommand[]> outlines)
    {
        var numbers = glyph.Numbers;
        var box = new PdfRectangle(glyph.XMin, glyph.YMin, glyph.XMax, glyph.YMax);
        var current = new Layer(form: null, root);
        var parents = new Stack<Layer>();
        foreach (var op in glyph.Ops)
        {
            var builder = current.Builder;
            switch (op.Kind)
            {
                case ColorOpKind.FillGlyph:
                    Fill(builder, glyph, glyph.Paints[op.Paint], outlines[op.Glyph], GetMatrix(numbers, op.Transform), box);
                    break;

                case ColorOpKind.FillClip:
                    Fill(builder, glyph, glyph.Paints[op.Paint], outline: null, matrix: null, box);
                    break;

                case ColorOpKind.FillImage:
                    builder.SaveGraphicsState().Rectangle(box).Clip().EndPath();
                    DrawImagePaint(builder, glyph, glyph.Paints[op.Paint]);
                    builder.RestoreGraphicsState();
                    break;

                case ColorOpKind.PushClipGlyph:
                    builder.SaveGraphicsState();
                    WritePath(builder, outlines[op.Glyph], GetMatrix(numbers, op.Transform));
                    builder.Clip().EndPath();
                    current.Depth++;
                    break;

                case ColorOpKind.PushClipBox:
                    {
                        builder.SaveGraphicsState();
                        var sides = numbers.Slice(op.Paint, 4);
                        var matrix = GetMatrix(numbers, op.Transform) ?? PdfMatrix.Identity;
                        var (x0, y0) = matrix.Transform(sides[0], sides[1]);
                        var (x1, y1) = matrix.Transform(sides[0], sides[3]);
                        var (x2, y2) = matrix.Transform(sides[2], sides[3]);
                        var (x3, y3) = matrix.Transform(sides[2], sides[1]);
                        builder.MoveTo(x0, y0).LineTo(x1, y1).LineTo(x2, y2).LineTo(x3, y3).ClosePath().Clip().EndPath();
                        current.Depth++;
                        break;
                    }

                case ColorOpKind.PopClip when current.Depth > 0:
                    builder.RestoreGraphicsState();
                    current.Depth--;
                    break;

                case ColorOpKind.PushLayer:
                    parents.Push(current);
                    current = CreateLayer(box);
                    break;

                case ColorOpKind.PopLayer when parents.Count > 0:
                    {
                        var source = current;
                        current = parents.Pop();
                        Close(source);
                        Compose(current, source.Form!, (ColorCompositeMode)op.Paint, box);
                        break;
                    }
            }
        }

        while (parents.Count > 0)
        {
            var source = current;
            current = parents.Pop();
            Close(source);
            Compose(current, source.Form!, ColorCompositeMode.SourceOver, box);
        }

        for (; current.Depth > 0; current.Depth--)
        {
            current.Builder.RestoreGraphicsState();
        }
    }

    private Layer CreateLayer(PdfRectangle box)
    {
        var form = _document.CreateForm(box, matrix: null, new PdfTransparencyGroup { Isolated = true });
        return new Layer(form, form.CreateContentBuilder());
    }

    private static void Close(Layer layer)
    {
        for (; layer.Depth > 0; layer.Depth--)
        {
            layer.Builder.RestoreGraphicsState();
        }

        layer.Builder.Complete();
    }

    /// <summary>Composes a layer with the layer under it.</summary>
    private void Compose(Layer backdrop, PdfForm source, ColorCompositeMode mode, PdfRectangle box)
    {
        var builder = backdrop.Builder;
        if (GetBlendMode(mode) is { } blendMode)
        {
            if (!_blendModes.TryGetValue(blendMode, out var state))
            {
                state = new PdfExtGState { BlendMode = blendMode };
                _blendModes.Add(blendMode, state);
            }

            builder.SaveGraphicsState().SetGraphicsState(state).DrawForm(source).RestoreGraphicsState();
            return;
        }

        switch (mode)
        {
            case ColorCompositeMode.SourceOver or ColorCompositeMode.Plus:
                builder.DrawForm(source);
                return;

            case ColorCompositeMode.Destination:
                return;
        }

        if (backdrop.Form is null || backdrop.Depth != 0)
        {
            // The backdrop is not a layer of its own: the source is drawn over it, or not at all
            if (mode is not (ColorCompositeMode.Clear or ColorCompositeMode.DestinationIn or ColorCompositeMode.DestinationOut))
            {
                builder.DrawForm(source);
            }

            return;
        }

        // The backdrop is complete: a new layer draws the composition of the two
        Close(backdrop);
        var destination = backdrop.Form;
        var composite = CreateLayer(box);
        var target = composite.Builder;
        switch (mode)
        {
            case ColorCompositeMode.Source:
                target.DrawForm(source);
                break;

            case ColorCompositeMode.DestinationOver:
                target.DrawForm(source).DrawForm(destination);
                break;

            case ColorCompositeMode.SourceIn:
                DrawMasked(target, source, destination, inverted: false);
                break;

            case ColorCompositeMode.DestinationIn:
                DrawMasked(target, destination, source, inverted: false);
                break;

            case ColorCompositeMode.SourceOut:
                DrawMasked(target, source, destination, inverted: true);
                break;

            case ColorCompositeMode.DestinationOut:
                DrawMasked(target, destination, source, inverted: true);
                break;

            // The two parts of these modes are added (Porter-Duff): PDF composes them with source over, which is exact where
            // the layers are opaque or transparent, and lets their translucent overlap fade (PDF has no additive composition)
            case ColorCompositeMode.SourceAtop:
                DrawMasked(target, destination, source, inverted: true);
                DrawMasked(target, source, destination, inverted: false);
                break;

            case ColorCompositeMode.DestinationAtop:
                DrawMasked(target, source, destination, inverted: true);
                DrawMasked(target, destination, source, inverted: false);
                break;

            case ColorCompositeMode.Xor:
                DrawMasked(target, destination, source, inverted: true);
                DrawMasked(target, source, destination, inverted: true);
                break;
        }

        backdrop.Form = composite.Form;
        backdrop.Builder = target;
    }

    /// <summary>Draws a layer where another one is opaque, or transparent when <paramref name="inverted"/> is <see langword="true"/>.</summary>
    private void DrawMasked(PdfContentBuilder builder, PdfForm form, PdfForm mask, bool inverted)
    {
        var transfer = inverted ? _invert ??= PdfFunction.Exponential([1], [0]) : null;
        builder.SaveGraphicsState()
            .SetGraphicsState(new PdfExtGState { SoftMask = PdfSoftMask.FromAlpha(mask, transfer) })
            .DrawForm(form)
            .RestoreGraphicsState();
    }

    private static PdfBlendMode? GetBlendMode(ColorCompositeMode mode) => mode switch
    {
        ColorCompositeMode.Screen => PdfBlendMode.Screen,
        ColorCompositeMode.Overlay => PdfBlendMode.Overlay,
        ColorCompositeMode.Darken => PdfBlendMode.Darken,
        ColorCompositeMode.Lighten => PdfBlendMode.Lighten,
        ColorCompositeMode.ColorDodge => PdfBlendMode.ColorDodge,
        ColorCompositeMode.ColorBurn => PdfBlendMode.ColorBurn,
        ColorCompositeMode.HardLight => PdfBlendMode.HardLight,
        ColorCompositeMode.SoftLight => PdfBlendMode.SoftLight,
        ColorCompositeMode.Difference => PdfBlendMode.Difference,
        ColorCompositeMode.Exclusion => PdfBlendMode.Exclusion,
        ColorCompositeMode.Multiply => PdfBlendMode.Multiply,
        ColorCompositeMode.Hue => PdfBlendMode.Hue,
        ColorCompositeMode.Saturation => PdfBlendMode.Saturation,
        ColorCompositeMode.Color => PdfBlendMode.Color,
        ColorCompositeMode.Luminosity => PdfBlendMode.Luminosity,
        _ => null,
    };

    /// <summary>Fills an outline, or the whole clip, with a paint.</summary>
    private void Fill(PdfContentBuilder builder, ColorGlyph glyph, in ColorPaint paint, PathCommand[]? outline, PdfMatrix? matrix, PdfRectangle box)
    {
        builder.SaveGraphicsState();
        if (outline is null)
        {
            builder.Rectangle(box);
        }
        else
        {
            WritePath(builder, outline, matrix);
        }

        switch (paint.Kind)
        {
            case ColorPaintKind.Solid:
                {
                    var stop = glyph.Stops[paint.FirstStop];
                    if (stop.Alpha > 0)
                    {
                        SetOpacity(builder, stop.Alpha);

                        // The color of the text is the fill color the glyph is shown with
                        if (!stop.IsForeground)
                        {
                            builder.SetFillColor(PdfColor.FromRgb(Clamp(stop.Red), Clamp(stop.Green), Clamp(stop.Blue)));
                        }

                        builder.Fill();
                    }
                    else
                    {
                        builder.EndPath();
                    }

                    break;
                }

            case ColorPaintKind.Image:
                builder.Clip().EndPath();
                DrawImagePaint(builder, glyph, paint);
                break;

            default:
                builder.Clip().EndPath();
                PaintGradient(builder, glyph, paint, box);
                break;
        }

        builder.RestoreGraphicsState();
    }

    private void DrawImagePaint(PdfContentBuilder builder, ColorGlyph glyph, in ColorPaint paint)
    {
        if (glyph.Image is not { Width: > 0, Height: > 0 } image)
            return;

        // The left and the top of the image, and the size of one of its pixels
        var geometry = glyph.Numbers.Slice(paint.Geometry, 4);
        var width = geometry[2] * image.Width;
        var height = geometry[3] * image.Height;
        builder.DrawImage(GetImage(image), geometry[0], geometry[1] - height, width, height);
    }

    private void SetOpacity(PdfContentBuilder builder, double alpha)
    {
        if (alpha >= 1)
            return;

        // The opacities are rounded to 1/1000: the glyphs of a font share their graphics states
        var key = (long)Math.Round(alpha * 1000, MidpointRounding.AwayFromZero);
        if (!_opacities.TryGetValue(key, out var state))
        {
            state = new PdfExtGState { FillAlpha = key / 1000d };
            _opacities.Add(key, state);
        }

        builder.SetGraphicsState(state);
    }

    /// <summary>Paints a gradient over the clip.</summary>
    private void PaintGradient(PdfContentBuilder builder, ColorGlyph glyph, in ColorPaint paint, PdfRectangle box)
    {
        var matrix = GetMatrix(glyph.Numbers, paint.Transform) ?? PdfMatrix.Identity;
        if (!matrix.TryInvert(out var inverse))
            return;

        var stops = NormalizeStops(glyph.Stops.Slice(paint.FirstStop, paint.StopCount));
        if (stops.Length == 0 || stops.All(stop => !(stop.Alpha > 0)))
            return;

        // The box of the glyph in the space of the paint, which the shadings cover
        var area = TransformBox(box, inverse);
        builder.Transform(matrix);
        var minAlpha = stops.Min(stop => stop.Alpha);
        var maxAlpha = stops.Max(stop => stop.Alpha);
        if (minAlpha == maxAlpha)
        {
            SetOpacity(builder, maxAlpha);
        }
        else
        {
            // The opacity of the stops: a gradient of gray levels, the luminosity of a soft mask
            var mask = _document.CreateForm(area, matrix: null, new PdfTransparencyGroup { ColorSpace = PdfDeviceColorSpace.Gray, Isolated = true });
            var content = mask.CreateContentBuilder();
            content.PaintShading(CreateShading(glyph, paint, stops, area, alpha: true));
            content.Complete();
            builder.SetGraphicsState(new PdfExtGState { SoftMask = PdfSoftMask.FromLuminosity(mask) });
        }

        builder.PaintShading(CreateShading(glyph, paint, stops, area, alpha: false));
    }

    /// <summary>Creates the shading of the colors, or of the opacities, of a gradient.</summary>
    private static PdfShading CreateShading(ColorGlyph glyph, in ColorPaint paint, GradientStop[] stops, PdfRectangle area, bool alpha)
    {
        var geometry = glyph.Numbers[paint.Geometry..];
        var colorSpace = alpha ? PdfDeviceColorSpace.Gray : PdfDeviceColorSpace.Rgb;
        if (paint.Extend == 0)
        {
            switch (paint.Kind)
            {
                case ColorPaintKind.Linear when geometry[5] != 0 && ((geometry[2] * geometry[2]) + (geometry[3] * geometry[3])) is var squaredLength && squaredLength > 0 && double.IsFinite(squaredLength):
                    {
                        // The position is the projection on a vector divided by its squared length: the color line
                        // goes from the origin plus the vector times its first position to its last one
                        var vectorX = geometry[2] / squaredLength;
                        var vectorY = geometry[3] / squaredLength;
                        var start = geometry[4];
                        var end = geometry[4] + (1 / geometry[5]);
                        return PdfShading.Axial(colorSpace, geometry[0] + (start * vectorX), geometry[1] + (start * vectorY), geometry[0] + (end * vectorX), geometry[1] + (end * vectorY), CreateFunction(stops, alpha), extendStart: true, extendEnd: true);
                    }

                case ColorPaintKind.Radial when geometry[7] != 0:
                    {
                        var start = geometry[6];
                        var end = geometry[6] + (1 / geometry[7]);
                        var startRadius = geometry[2] + (start * (geometry[5] - geometry[2]));
                        var endRadius = geometry[2] + (end * (geometry[5] - geometry[2]));
                        if (startRadius >= 0 && endRadius >= 0 && double.IsFinite(startRadius) && double.IsFinite(endRadius))
                        {
                            return PdfShading.Radial(
                                colorSpace,
                                geometry[0] + (start * (geometry[3] - geometry[0])),
                                geometry[1] + (start * (geometry[4] - geometry[1])),
                                startRadius,
                                geometry[0] + (end * (geometry[3] - geometry[0])),
                                geometry[1] + (end * (geometry[4] - geometry[1])),
                                endRadius,
                                CreateFunction(stops, alpha),
                                extendStart: true,
                                extendEnd: true);
                        }

                        break;
                    }
            }
        }

        // The other gradients are sampled on a grid that covers the glyph
        var width = Math.Max(area.Width, 1e-3);
        var height = Math.Max(area.Height, 1e-3);
        var components = alpha ? 1 : 3;
        var samples = new byte[GridSize * GridSize * components];
        var index = 0;
        for (var row = 0; row < GridSize; row++)
        {
            var y = area.Bottom + (row * height / (GridSize - 1));
            for (var column = 0; column < GridSize; column++)
            {
                var x = area.Left + (column * width / (GridSize - 1));
                var color = Evaluate(geometry, paint, stops, x, y);
                if (alpha)
                {
                    samples[index++] = ToByte(color.Alpha);
                }
                else
                {
                    samples[index++] = ToByte(color.Red);
                    samples[index++] = ToByte(color.Green);
                    samples[index++] = ToByte(color.Blue);
                }
            }
        }

        double[] domain = [area.Left, area.Left + width, area.Bottom, area.Bottom + height];
        double[] range = alpha ? [0, 1] : [0, 1, 0, 1, 0, 1];
        var function = PdfFunction.Sampled([GridSize, GridSize], 8, domain, range, samples);
        return PdfShading.FunctionBased(colorSpace, function, domain);

        static byte ToByte(double value) => (byte)Math.Round(Clamp(value) * 255, MidpointRounding.AwayFromZero);
    }

    private static PdfFunction CreateFunction(GradientStop[] stops, bool alpha)
    {
        var values = new List<(double Position, PdfColor Color)>(stops.Length);
        for (var i = 0; i < stops.Length; i++)
        {
            var stop = stops[i];
            values.Add((stop.Offset, alpha ? PdfColor.FromGray(Clamp(stop.Alpha)) : PdfColor.FromRgb(Clamp(stop.Red), Clamp(stop.Green), Clamp(stop.Blue))));

            // The renderers of the fonts interpolate the colors multiplied by their opacity, and the shading interpolates
            // the colors and the opacities (the soft mask) separately: between two stops of different opacities, the
            // colors of intermediate stops follow the interpolation of the fonts
            if (!alpha && i + 1 < stops.Length && stops[i + 1].Alpha != stop.Alpha && stops[i + 1].Offset > stop.Offset)
            {
                var next = stops[i + 1];
                for (var step = 1; step < PremultipliedSteps; step++)
                {
                    var u = step / (double)PremultipliedSteps;
                    var mixed = stop.Alpha + (u * (next.Alpha - stop.Alpha));
                    if (!(mixed > 0))
                        continue;

                    values.Add((
                        stop.Offset + (u * (next.Offset - stop.Offset)),
                        PdfColor.FromRgb(
                            Clamp(((stop.Red * stop.Alpha) + (u * ((next.Red * next.Alpha) - (stop.Red * stop.Alpha)))) / mixed),
                            Clamp(((stop.Green * stop.Alpha) + (u * ((next.Green * next.Alpha) - (stop.Green * stop.Alpha)))) / mixed),
                            Clamp(((stop.Blue * stop.Alpha) + (u * ((next.Blue * next.Alpha) - (stop.Blue * stop.Alpha)))) / mixed))));
                }
            }
        }

        return PdfFunction.Gradient([.. values]);
    }

    /// <summary>Gets the color of a gradient at a point of the space of its paint, as the renderers of the fonts do.</summary>
    private static GradientStop Evaluate(ReadOnlySpan<double> geometry, in ColorPaint paint, GradientStop[] stops, double x, double y)
    {
        double t;
        int line;
        switch (paint.Kind)
        {
            case ColorPaintKind.Linear:
                t = ((x - geometry[0]) * geometry[2]) + ((y - geometry[1]) * geometry[3]);
                line = 4;
                break;

            case ColorPaintKind.Radial:
                if (!TryGetRadialPosition(x - geometry[0], y - geometry[1], geometry[2], geometry[3] - geometry[0], geometry[4] - geometry[1], geometry[5] - geometry[2], out t))
                    return default;

                line = 6;
                break;

            default:
                {
                    // The angle around the center, in half turns from 0 to 2
                    var angle = Math.Atan2(y - geometry[1], x - geometry[0]) / Math.PI;
                    if (angle < 0)
                    {
                        angle += 2;
                    }

                    var sweep = geometry[3] - geometry[2];
                    t = sweep != 0 ? (angle - geometry[2]) / sweep : angle < geometry[2] ? double.NegativeInfinity : double.PositiveInfinity;
                    line = 4;
                    break;
                }
        }

        var scale = geometry[line + 1];
        t -= geometry[line];
        if (scale == 0)
            return t < 0 ? stops[0] : stops[^1];

        t *= scale;
        switch (paint.Extend)
        {
            case 1:
                t -= Math.Floor(t);
                break;

            case 2:
                t -= 2 * Math.Floor(t / 2);
                if (t > 1)
                {
                    t = 2 - t;
                }

                break;

            default:
                t = t < 0 ? 0 : t > 1 ? 1 : t;
                break;
        }

        var index = 0;
        while (index < stops.Length - 1 && stops[index + 1].Offset <= t)
        {
            index++;
        }

        var first = stops[index];
        if (index == stops.Length - 1 || !(t > first.Offset))
            return first;

        // The colors multiplied by their opacity are interpolated
        var second = stops[index + 1];
        var u = (t - first.Offset) / (second.Offset - first.Offset);
        var mixed = first.Alpha + (u * (second.Alpha - first.Alpha));
        if (!(mixed > 0))
            return default;

        return new GradientStop(
            t,
            ((first.Red * first.Alpha) + (u * ((second.Red * second.Alpha) - (first.Red * first.Alpha)))) / mixed,
            ((first.Green * first.Alpha) + (u * ((second.Green * second.Alpha) - (first.Green * first.Alpha)))) / mixed,
            ((first.Blue * first.Alpha) + (u * ((second.Blue * second.Alpha) - (first.Blue * first.Alpha)))) / mixed,
            mixed);
    }

    /// <summary>
    /// Gets the position of a point on the color line of a gradient between two circles: the greatest t for which the
    /// circle of center c0 + t (c1 - c0) and of radius r0 + t (r1 - r0), which must be positive, goes through the point.
    /// </summary>
    private static bool TryGetRadialPosition(double px, double py, double r0, double cx, double cy, double dr, out double t)
    {
        var a = (cx * cx) + (cy * cy) - (dr * dr);
        var b = (px * cx) + (py * cy) + (r0 * dr);
        var c = (px * px) + (py * py) - (r0 * r0);
        if (a == 0)
        {
            t = b != 0 ? c / (2 * b) : double.NaN;
            return double.IsFinite(t) && r0 + (t * dr) > 0;
        }

        var discriminant = (b * b) - (a * c);
        if (!(discriminant >= 0))
        {
            t = 0;
            return false;
        }

        var root = Math.Sqrt(discriminant);
        var first = (b + root) / a;
        var second = (b - root) / a;
        t = Math.Max(first, second);
        if (r0 + (t * dr) > 0)
            return true;

        t = Math.Min(first, second);
        return r0 + (t * dr) > 0;
    }

    /// <summary>
    /// Gets the stops of a color line from 0 to 1, in increasing order: the first color before the first stop, the
    /// last one after the last stop. The color of the text is black: a shading has colors of its own.
    /// </summary>
    private static GradientStop[] NormalizeStops(ReadOnlySpan<ColorStop> stops)
    {
        if (stops.IsEmpty)
            return [];

        var result = new List<GradientStop>(stops.Length + 2);
        foreach (var stop in stops)
        {
            var offset = double.IsNaN(stop.Offset) ? 0 : Math.Clamp(stop.Offset, 0, 1);
            if (result.Count > 0 && offset < result[^1].Offset)
            {
                offset = result[^1].Offset;
            }

            result.Add(stop.IsForeground
                ? new GradientStop(offset, 0, 0, 0, Clamp(stop.Alpha))
                : new GradientStop(offset, Clamp(stop.Red), Clamp(stop.Green), Clamp(stop.Blue), Clamp(stop.Alpha)));
        }

        if (result[0].Offset > 0)
        {
            result.Insert(0, result[0] with { Offset = 0 });
        }

        if (result[^1].Offset < 1 || result.Count == 1)
        {
            result.Add(result[^1] with { Offset = 1 });
        }

        return [.. result];
    }

    private static double Clamp(double value) => double.IsNaN(value) ? 0 : Math.Clamp(value, 0, 1);

    private static PdfMatrix? GetMatrix(ReadOnlySpan<double> numbers, int index)
    {
        if (index < 0)
            return null;

        var values = numbers.Slice(index, 6);
        return new PdfMatrix(values[0], values[1], values[2], values[3], values[4], values[5]);
    }

    private static PdfRectangle TransformBox(PdfRectangle box, PdfMatrix matrix)
    {
        var (x0, y0) = matrix.Transform(box.Left, box.Bottom);
        var (x1, y1) = matrix.Transform(box.Left, box.Top);
        var (x2, y2) = matrix.Transform(box.Right, box.Top);
        var (x3, y3) = matrix.Transform(box.Right, box.Bottom);
        return new PdfRectangle(Math.Min(Math.Min(x0, x1), Math.Min(x2, x3)), Math.Min(Math.Min(y0, y1), Math.Min(y2, y3)), Math.Max(Math.Max(x0, x1), Math.Max(x2, x3)), Math.Max(Math.Max(y0, y1), Math.Max(y2, y3)));
    }

    /// <summary>
    /// Writes an outline. Its points are rounded to a decimal of the font units that is at most 1/10000 em, which no size shows: the control points of the curves and the
    /// transformed outlines have decimals that would be most of the size of a glyph.
    /// </summary>
    private void WritePath(PdfContentBuilder builder, PathCommand[] commands, PdfMatrix? matrix)
    {
        var transform = matrix ?? PdfMatrix.Identity;
        var decimals = Math.Max(0, 4 - (int)Math.Log10(_font.Face.UnitsPerEm));
        foreach (var command in commands)
        {
            var (x1, y1) = Transform(command.X1, command.Y1);
            switch (command.Kind)
            {
                case PathCommandKind.MoveTo:
                    builder.MoveTo(x1, y1);
                    break;

                case PathCommandKind.LineTo:
                    builder.LineTo(x1, y1);
                    break;

                case PathCommandKind.CurveTo:
                    {
                        var (x2, y2) = Transform(command.X2, command.Y2);
                        var (x3, y3) = Transform(command.X3, command.Y3);
                        builder.CurveTo(x1, y1, x2, y2, x3, y3);
                        break;
                    }

                default:
                    builder.ClosePath();
                    break;
            }
        }

        (double X, double Y) Transform(double x, double y)
        {
            var (tx, ty) = transform.Transform(x, y);
            return (Math.Round(tx, decimals, MidpointRounding.ToEven), Math.Round(ty, decimals, MidpointRounding.ToEven));
        }
    }

    /// <summary>A layer of a color glyph: the transparency group it draws on (none for the glyph itself), and the content of the group.</summary>
    private sealed class Layer(PdfForm? form, PdfContentBuilder builder)
    {
        public PdfForm? Form { get; set; } = form;

        public PdfContentBuilder Builder { get; set; } = builder;

        /// <summary>Gets or sets the number of clips the layer has open.</summary>
        public int Depth { get; set; }
    }

    /// <summary>A stop of a color line, or a color of a gradient: its components are not multiplied by its opacity.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct GradientStop(double Offset, double Red, double Green, double Blue, double Alpha);

    private enum PathCommandKind
    {
        MoveTo,
        LineTo,
        CurveTo,
        Close,
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct PathCommand(PathCommandKind Kind, double X1, double Y1, double X2 = 0, double Y2 = 0, double X3 = 0, double Y3 = 0);

    /// <summary>Records the outline of a glyph as path operators, the quadratic curves as cubic ones.</summary>
    private sealed class PathRecorder : OutlineSink
    {
        private double _x;
        private double _y;

        public List<PathCommand> Commands { get; } = [];

        public override void MoveTo(double x, double y)
        {
            Commands.Add(new PathCommand(PathCommandKind.MoveTo, x, y));
            (_x, _y) = (x, y);
        }

        public override void LineTo(double x, double y)
        {
            Commands.Add(new PathCommand(PathCommandKind.LineTo, x, y));
            (_x, _y) = (x, y);
        }

        public override void QuadraticTo(double controlX, double controlY, double x, double y)
        {
            Commands.Add(new PathCommand(
                PathCommandKind.CurveTo,
                _x + (2d / 3 * (controlX - _x)),
                _y + (2d / 3 * (controlY - _y)),
                x + (2d / 3 * (controlX - x)),
                y + (2d / 3 * (controlY - y)),
                x,
                y));
            (_x, _y) = (x, y);
        }

        public override void CubicTo(double control1X, double control1Y, double control2X, double control2Y, double x, double y)
        {
            Commands.Add(new PathCommand(PathCommandKind.CurveTo, control1X, control1Y, control2X, control2Y, x, y));
            (_x, _y) = (x, y);
        }

        public override void Close() => Commands.Add(new PathCommand(PathCommandKind.Close, 0, 0));
    }
}
