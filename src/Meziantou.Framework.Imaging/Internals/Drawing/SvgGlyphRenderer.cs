using System.Runtime.InteropServices;
using Meziantou.Framework.Imaging.Drawing;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>Draws the glyphs a font describes with SVG documents (the <c>SVG </c> table) into images, with the drawing of the library.</summary>
/// <remarks>
/// <para>
/// OpenType specification, "SVG - Scalable vector graphics table". The element of the glyph is drawn as a <c>use</c>
/// element of a new document would draw it: without the styles and the transformations of its ancestors, with the
/// transformation of the <c>viewBox</c> of the root element, fitted into its viewport: the em square, or the
/// <c>width</c> and <c>height</c> of the root in font units, never clipped. Without <c>viewBox</c>, a unit of the
/// document is a font unit. The y axis goes down from the baseline. The elements nested deeper than 64 levels (through
/// <c>use</c> elements too) and the paints with more than 16 fallbacks are not drawn; a clipping path is made of its
/// first 256 shapes, each union charged for the segments of the shapes before it and for the pairs of segments it compares.
/// </para>
/// <para>
/// The subset is what the glyphs of the fonts use, and what the specification requires: the shapes (<c>path</c>,
/// <c>rect</c>, <c>circle</c>, <c>ellipse</c>, <c>line</c>, <c>polyline</c>, <c>polygon</c>), <c>g</c>, <c>use</c>,
/// fills and strokes with their opacity, colors (with <c>currentColor</c>, the color of the text, which is black: the
/// image of a glyph is made once for every brush), the colors of the palettes of the font (<c>var(--colorN, fallback)</c>),
/// linear and radial gradients, clipping paths in user space, the opacity of a group, and the PNG and JPEG images of
/// <c>image</c> elements. The elements the specification forbids, and the optional ones (masks, patterns, filters,
/// markers, stylesheets), draw nothing.
/// </para>
/// <para>
/// The glyph is drawn once per size, into an image of the pixels it covers, which becomes a <see cref="ColorGlyph"/>
/// like the images of <c>sbix</c> and <c>CBDT</c>. A document that is not well-formed, or that has no element for the
/// glyph, gives no glyph: the outline of the glyph is drawn instead. A value that is not valid is ignored, as SVG says.
/// Every element read, every element drawn (the ones <c>use</c> repeats included), every character of path data and
/// every 16 pixels of the images of <c>image</c> elements are charged to the <see cref="GlyphBudget"/> of the glyph, and so
/// is the surface that is painted, before it is (<see cref="ChargePaintedSurface"/>): a few <c>use</c> elements repeat a
/// shape, or a layer, over the whole image as many times as the budget has operations. A layer only covers what is drawn on it. An
/// <c>image</c> element is decoded once, however many <c>use</c> elements repeat it.
/// </para>
/// </remarks>
internal static class SvgGlyphRenderer
{
    // The largest image of a glyph: a larger glyph is drawn at a lower resolution and scaled when it is drawn.
    private const int MaxImageSide = 4096;
    private const long MaxImagePixels = 16L * 1024 * 1024;

    // The pixels of the images of image elements that cost an operation of the budget: the default budget decodes as
    // many pixels as the largest image of a glyph holds.
    private const int ImagePixelsPerOperation = 16;

    // How deep the elements, the use elements and the references of gradients can nest, and how many fallbacks a paint can have
    private const int MaxDepth = 64;
    private const int MaxPaintFallbacks = 16;

    // The shapes of a clipping path that are united: each union goes over the shapes before it
    private const int MaxClipShapes = 256;

    // The surface a glyph paints: the boxes of its shapes, of its images, of its clips and of its layers, one over another,
    // in squares of an em. The time to draw the glyph is in proportion to it, at every size. The emoji fonts
    // paint up to 16 squares of an em: the first ones are free, so that they load under any budget, and each one after
    // them costs an operation of the budget for every 1/8192 of it (154 squares with the default budget).
    private const int FreeEmSquares = 32;
    private const int OperationsPerEmSquare = 8192;

    // A layer is an image of its own, however small
    private const int LayerCost = 16;

    // More operations than any budget holds
    private const long MaxCharge = long.MaxValue / 4;

    /// <summary>Draws the SVG glyph of a font at a size, and makes the display list that draws its image.</summary>
    /// <param name="face">The font.</param>
    /// <param name="glyph">The glyph and its document.</param>
    /// <param name="palette">The palette the colors of the font come from.</param>
    /// <param name="size">The size the glyph is drawn at, in pixels per em.</param>
    /// <param name="budget">The complexity budget of the glyph.</param>
    /// <returns><see langword="null"/> when the document cannot be read or does not describe the glyph.</returns>
    /// <exception cref="FontResourceLimitException">The glyph exceeds the complexity limit, or its document the size limit.</exception>
    public static ColorGlyph? CreateGlyph(FontFace face, in SvgGlyph glyph, int palette, double size, ref GlyphBudget budget)
    {
        ReadOnlyMemory<byte> bytes;
        try
        {
            bytes = face.GetSvgDocument(glyph);
        }
        catch (InvalidFontException)
        {
            return null;
        }

        var document = SvgGlyphDocument.Read(bytes, ref budget);
        if (document?.GetElementById("glyph" + glyph.GlyphId.ToString(System.Globalization.CultureInfo.InvariantCulture)) is not { IsForeign: false } element)
            return null;

        var builder = new Builder(face, document, (uint)palette < (uint)face.PaletteCount ? palette : 0, budget);
        try
        {
            var ops = builder.Build(element);
            budget = builder.Budget;
            return Rasterize(face, ops, size, ref budget);
        }
        catch (ArgumentException)
        {
            // A value of the document the drawing of the library does not accept (a coordinate beyond its limits).
            budget = builder.Budget;
            return null;
        }
        finally
        {
            builder.DisposeImages();
        }
    }

    private static ColorGlyph Rasterize(FontFace face, List<Op> ops, double size, ref GlyphBudget budget)
    {
        var bounds = Bounds.Empty;
        AddBounds(ops, ref bounds);

        // The viewport of the document is not clipped, but nothing is drawn beyond an em around the box of the font.
        double em = face.UnitsPerEm;
        bounds = bounds.Intersect(new Bounds(face.XMin - em, -face.YMax - em, face.XMax + em, -face.YMin + em));
        var scale = size / face.UnitsPerEm;
        if (bounds.IsEmpty || !(scale > 0))
            return ColorGlyph.FromImage(new ColorImage(1, 1, new byte[4]), 0, 0, 1, 1);

        var (left, top, width, height) = GetPixels(bounds, scale);
        var pixels = (long)width * height;
        if (width > MaxImageSide || height > MaxImageSide || pixels > MaxImagePixels)
        {
            scale *= Math.Min(Math.Min((double)MaxImageSide / width, (double)MaxImageSide / height), Math.Sqrt((double)MaxImagePixels / pixels));
            (left, top, width, height) = GetPixels(bounds, scale);
            width = Math.Min(width, MaxImageSide);
            height = Math.Min(height, MaxImageSide);
        }

        // Charged before anything is drawn
        ChargePaintedSurface(ops, bounds, 1 / scale, em * em, ref budget);
        var transform = AffineTransform.CreateScale(scale, scale).Then(AffineTransform.CreateTranslation(-left, -top));
        using var image = new Image<Rgba32>(width, height, new Rgba32(0, 0, 0, 0), ImageFontEnvironment.GetConfiguration(face));
        image.Draw((ops, transform), (canvas, state) => canvas.Transform(state.transform, state.ops, Draw));
        var data = new byte[width * height * 4];
        image.Frames[0].CopyPixelBytesTo(data);

        // The image in font units, with the y axis up
        return ColorGlyph.FromImage(new ColorImage(width, height, data), left / scale, -top / scale, width / scale, height / scale);

        static (int Left, int Top, int Width, int Height) GetPixels(Bounds bounds, double scale)
        {
            var left = Math.Floor(bounds.Left * scale);
            var top = Math.Floor(bounds.Top * scale);
            var width = Math.Max(1, Math.Ceiling(bounds.Right * scale) - left);
            var height = Math.Max(1, Math.Ceiling(bounds.Bottom * scale) - top);
            return ((int)left, (int)top, (int)Math.Min(width, int.MaxValue / 8), (int)Math.Min(height, int.MaxValue / 8));
        }
    }

    /// <summary>Finds the box of what each operation draws, in the space of the glyph, and adds it to a box.</summary>
    private static void AddBounds(List<Op> ops, ref Bounds bounds)
    {
        foreach (var op in ops)
        {
            switch (op)
            {
                case ShapeOp shape:
                    var box = shape.Fill is not null ? shape.Path.Bounds : RectangleD.Empty;
                    if (shape.Pen is not null)
                    {
                        var stroke = shape.Path.GetBounds(shape.Pen);
                        box = box.IsEmpty ? stroke : RectangleD.Union(box, stroke);
                    }

                    op.Box = Bounds.From(shape.Transform.TransformBounds(box));
                    break;

                case ImageOp image:
                    op.Box = Bounds.From(image.Transform.TransformBounds(image.Destination));
                    break;

                case GroupOp group:
                    var inner = Bounds.Empty;
                    AddBounds(group.Children, ref inner);
                    if (group.Clip is not null)
                    {
                        inner = inner.Intersect(Bounds.From(group.Clip.Bounds));
                    }

                    op.Box = inner;
                    break;
            }

            bounds = bounds.Union(op.Box);
        }
    }

    /// <summary>
    /// Charges the surface the operations of a glyph paint, and finds the part of the image each layer is drawn on. What is
    /// charged does not depend on the size of the text: it leaves out the pixels added around a layer.
    /// </summary>
    /// <param name="ops">The operations, whose boxes are known.</param>
    /// <param name="visible">The box of the image, or of the part of it the clips and the layers above the operations let through.</param>
    /// <param name="pixel">The size of a pixel of the image, in the space of the glyph.</param>
    /// <param name="emSquare">The surface of a square of an em, in the space of the glyph.</param>
    /// <param name="budget">The complexity budget of the glyph.</param>
    /// <exception cref="FontResourceLimitException">The glyph exceeds the complexity limit.</exception>
    private static void ChargePaintedSurface(List<Op> ops, Bounds visible, double pixel, double emSquare, ref GlyphBudget budget)
    {
        double painted = 0;
        long charged = 0;
        Add(ops, visible, visible, ref budget);

        void Add(List<Op> ops, Bounds visible, Bounds chargedVisible, ref GlyphBudget budget)
        {
            foreach (var op in ops)
            {
                var box = op.Box.Intersect(chargedVisible);
                switch (op)
                {
                    case ShapeOp { Fill: not null, Pen: not null }:
                        Charge(box, count: 2, ref budget);
                        break;

                    case GroupOp group:
                        var inner = visible;
                        var chargedInner = chargedVisible;
                        if (group.Clip is not null)
                        {
                            var clip = Bounds.From(group.Clip.Bounds);
                            inner = inner.Intersect(clip);
                            chargedInner = chargedInner.Intersect(clip);
                            Charge(chargedInner, count: 1, ref budget);
                        }

                        if (group.Opacity < 1)
                        {
                            // The box of a stroke comes from its chords: a margin around it holds the curve itself
                            var visibleBox = op.Box.Intersect(visible);
                            inner = inner.Intersect(Inflate(visibleBox, GetMargin(visibleBox) + (2 * pixel)));
                            chargedInner = chargedInner.Intersect(Inflate(box, GetMargin(box)));
                            group.LayerBox = inner;
                            budget.Charge(LayerCost);
                            Charge(chargedInner, count: 1, ref budget);
                        }

                        Add(group.Children, inner, chargedInner, ref budget);
                        break;

                    default:
                        Charge(box, count: 1, ref budget);
                        break;
                }
            }
        }

        static double GetMargin(Bounds box) => box.IsEmpty ? 0 : (box.Right - box.Left + box.Bottom - box.Top) / 32;

        static Bounds Inflate(Bounds box, double margin) => new(box.Left - margin, box.Top - margin, box.Right + margin, box.Bottom + margin);

        void Charge(Bounds box, int count, ref GlyphBudget budget)
        {
            if (box.IsEmpty)
                return;

            painted += (box.Right - box.Left) * (box.Bottom - box.Top) / emSquare * count;
            var cost = Math.Ceiling((painted - FreeEmSquares) * OperationsPerEmSquare);
            if (cost > charged)
            {
                var total = cost < MaxCharge ? (long)cost : MaxCharge;
                budget.Charge(total - charged);
                charged = total;
            }
        }
    }

    private static void Draw(DrawingCanvas canvas, List<Op> ops)
    {
        foreach (var op in ops)
        {
            switch (op)
            {
                case ShapeOp shape:
                    canvas.Transform(shape.Transform, shape, DrawShape);
                    break;

                case ImageOp image:
                    canvas.Transform(image.Transform, image, (canvas, image) => canvas.DrawImage(image.Image.Frames[0], image.Destination));
                    break;

                case GroupOp group when group.Clip is not null:
                    canvas.Clip(group.Clip, group, DrawLayer, group.ClipRule);
                    break;

                case GroupOp group:
                    DrawLayer(canvas, group);
                    break;
            }
        }
    }

    private static void DrawShape(DrawingCanvas canvas, ShapeOp shape)
    {
        if (shape.Fill is not null)
        {
            canvas.Fill(shape.Fill, shape.Path, shape.FillRule);
        }

        if (shape.Pen is not null)
        {
            canvas.Stroke(shape.Pen, shape.Path);
        }
    }

    private static void DrawLayer(DrawingCanvas canvas, GroupOp group)
    {
        if (group.Opacity < 1)
        {
            // Nothing of the group is in the image, or in the clips around it
            if (group.LayerBox.IsEmpty)
                return;

            canvas.Layer(RectangleD.FromLTRB(group.LayerBox.Left, group.LayerBox.Top, group.LayerBox.Right, group.LayerBox.Bottom), group.Opacity, group.Children, Draw);
        }
        else
        {
            Draw(canvas, group.Children);
        }
    }

    /// <summary>Turns the elements of a glyph into operations of the drawing of the library, in the space of the glyph.</summary>
    private sealed class Builder(FontFace face, SvgGlyphDocument document, int palette, GlyphBudget budget)
    {
        private readonly HashSet<SvgElement> _activeUses = new(ReferenceEqualityComparer.Instance);

        // The image of each image element, decoded on its first visit (null when it draws nothing): a use element that
        // repeats the element draws the same image.
        private readonly Dictionary<SvgElement, Image<Rgba32>?> _images = new(ReferenceEqualityComparer.Instance);
        private GlyphBudget _budget = budget;
        private PathCombiner.WorkBudget? _combineBudget;

        public GlyphBudget Budget => _budget;

        public void Charge(long count) => _budget.Charge(count);

        /// <summary>Reads a transformation list, charged to the budget before it is read: an element is read on each visit.</summary>
        private AffineTransform ParseTransform(string? text)
        {
            // The shortest transformation, "scale(1)", has eight characters.
            if (text is not null)
            {
                _budget.Charge(1 + (text.Length / 8));
            }

            return SvgValues.ParseTransform(text);
        }

        /// <summary>Gets the width of the viewport of the document in its user units, the reference of the horizontal percentages.</summary>
        public double ViewportWidth { get; private set; } = face.UnitsPerEm;

        /// <summary>Gets the height of the viewport of the document in its user units, the reference of the vertical percentages.</summary>
        public double ViewportHeight { get; private set; } = face.UnitsPerEm;

        /// <summary>Gets the reference of the other percentages (radii, stroke widths): the normalized diagonal of the viewport.</summary>
        public double Viewport => Math.Sqrt(((ViewportWidth * ViewportWidth) + (ViewportHeight * ViewportHeight)) / 2);

        public List<Op> Build(SvgElement element)
        {
            var root = document.Root;
            var ops = new List<Op>();
            var transform = GetViewportTransform(root);

            // The root element is the glyph: its content is drawn, with its own styles. Else the element is drawn alone.
            if (ReferenceEquals(element, root))
            {
                if (root.GetAttribute("display") is "none")
                    return ops;

                var style = Style.Initial.Inherit(root, this);
                AddGroup(root, style, transform, ops, depth: 0, (builder, element, style, transform, ops, depth) => builder.AddChildren(element, style, transform, ops, depth));
            }
            else
            {
                AddElement(element, Style.Initial, transform, ops, depth: 0);
            }

            return ops;
        }

        public void DisposeImages()
        {
            foreach (var image in _images.Values)
            {
                image?.Dispose();
            }

            _images.Clear();
        }

        /// <summary>
        /// The transformation of the viewport of the root element, in font units: the em square, unless <c>width</c>
        /// and <c>height</c> give another size, which a <c>viewBox</c> is fitted into (<c>preserveAspectRatio</c>).
        /// Without <c>viewBox</c>, a user unit is a font unit, and the viewport is the reference of the percentages.
        /// </summary>
        private AffineTransform GetViewportTransform(SvgElement root)
        {
            double em = face.UnitsPerEm;
            var width = SvgValues.TryParseLength(root.GetAttribute("width"), em, out var w) && w > 0 ? w : em;
            var height = SvgValues.TryParseLength(root.GetAttribute("height"), em, out var h) && h > 0 ? h : em;
            if (!TryGetViewBox(root, out var viewBox))
            {
                ViewportWidth = width;
                ViewportHeight = height;
                return AffineTransform.Identity;
            }

            ViewportWidth = viewBox.Width;
            ViewportHeight = viewBox.Height;
            return FitViewBox(viewBox.X, viewBox.Y, viewBox.Width, viewBox.Height, width, height, root.GetAttribute("preserveAspectRatio"));
        }

        /// <summary>Reads the <c>viewBox</c> of an element: four numbers, a width and a height greater than zero.</summary>
        private static bool TryGetViewBox(SvgElement element, out RectangleD viewBox)
        {
            // A fifth number makes the list invalid: the rest of the attribute is not read.
            var values = SvgValues.ParseNumberList(element.GetAttribute("viewBox"), maxCount: 5);
            if (values is [var x, var y, var width, var height] && width > 0 && height > 0)
            {
                viewBox = new RectangleD(x, y, width, height);
                return true;
            }

            viewBox = default;
            return false;
        }

        /// <summary>Gets the reference of the percentages of an attribute: the width of the viewport for a horizontal length, its height for a vertical one.</summary>
        public double GetReference(string attribute) => attribute switch
        {
            "x" or "width" or "cx" or "rx" or "x1" or "x2" or "fx" => ViewportWidth,
            "y" or "height" or "cy" or "ry" or "y1" or "y2" or "fy" => ViewportHeight,
            _ => Viewport,
        };

        /// <summary>Fits a box into a viewport, as <c>preserveAspectRatio</c> says (<c>none</c>, or <c>meet</c> or <c>slice</c> with an alignment).</summary>
        private static AffineTransform FitViewBox(double x, double y, double width, double height, double viewportWidth, double viewportHeight, string? preserveAspectRatio)
        {
            var scaleX = viewportWidth / width;
            var scaleY = viewportHeight / height;
            var value = preserveAspectRatio.AsSpan().Trim();
            if (value.StartsWith("defer", StringComparison.Ordinal))
            {
                value = value[5..].TrimStart();
            }

            var space = value.IndexOf(' ');
            var align = space < 0 ? value : value[..space];
            var isSlice = space >= 0 && value[(space + 1)..].Trim().SequenceEqual("slice");
            if (align.SequenceEqual("none"))
                return AffineTransform.CreateTranslation(-x, -y).Then(AffineTransform.CreateScale(scaleX, scaleY));

            var scale = isSlice ? Math.Max(scaleX, scaleY) : Math.Min(scaleX, scaleY);
            var alignX = 0.5;
            var alignY = 0.5;
            if (align.Length == 8)
            {
                alignX = align[..4] switch { "xMin" => 0, "xMax" => 1, _ => 0.5 };
                alignY = align[4..] switch { "YMin" => 0, "YMax" => 1, _ => 0.5 };
            }

            var offsetX = (viewportWidth - (width * scale)) * alignX;
            var offsetY = (viewportHeight - (height * scale)) * alignY;
            return AffineTransform.CreateTranslation(-x, -y).Then(AffineTransform.CreateScale(scale, scale)).Then(AffineTransform.CreateTranslation(offsetX, offsetY));
        }

        private void AddChildren(SvgElement element, Style style, AffineTransform transform, List<Op> ops, int depth)
        {
            foreach (var child in element.Children)
            {
                AddElement(child, style, transform, ops, depth + 1);
            }
        }

        // The elements nested deeper than the limit (in the document or through use elements) are not drawn: the walk
        // is recursive, and the budget alone would allow more levels than the stack holds.
        private void AddElement(SvgElement element, Style parentStyle, AffineTransform parentTransform, List<Op> ops, int depth)
        {
            _budget.Charge(1);
            if (depth >= MaxDepth || element.IsForeign || element.GetAttribute("display") is "none")
                return;

            var style = parentStyle.Inherit(element, this);
            var transform = ParseTransform(element.GetAttribute("transform")).Then(parentTransform);
            switch (element.Name)
            {
                case "g":
                case "svg":
                    AddGroup(element, style, transform, ops, depth, (builder, element, style, transform, ops, depth) => builder.AddChildren(element, style, transform, ops, depth));
                    break;

                case "use":
                    AddUse(element, style, transform, ops, depth);
                    break;

                case "image":
                    AddGroup(element, style, transform, ops, depth, (builder, element, style, transform, ops, depth) => builder.AddImage(element, style, transform, ops));
                    break;

                default:
                    if (IsShape(element.Name))
                    {
                        AddGroup(element, style, transform, ops, depth, (builder, element, style, transform, ops, depth) => builder.AddShape(element, style, transform, ops));
                    }

                    break;
            }
        }

        private static bool IsShape(string name) => name is "path" or "rect" or "circle" or "ellipse" or "line" or "polyline" or "polygon";

        /// <summary>Adds what an element draws, in a group when it has an opacity or a clipping path.</summary>
        private void AddGroup(SvgElement element, Style style, AffineTransform transform, List<Op> ops, int depth, Action<Builder, SvgElement, Style, AffineTransform, List<Op>, int> add)
        {
            var opacity = SvgValues.TryParseNumberOrPercentage(element.GetAttribute("opacity"), 1, out var value) ? Math.Clamp(value, 0, 1) : 1;
            if (opacity == 0)
                return;

            VectorPath? clip = null;
            var clipRule = FillRule.NonZero;
            if (element.GetAttribute("clip-path") is { } clipPath && document.GetElementByUrl(clipPath, out _) is { Name: "clipPath", IsForeign: false } clipElement
                && !TryBuildClip(clipElement, transform, depth, out clip, out clipRule))
            {
                return;
            }

            if (opacity == 1 && clip is null)
            {
                add(this, element, style, transform, ops, depth);
                return;
            }

            var group = new GroupOp(opacity, clip, clipRule);
            add(this, element, style, transform, group.Children, depth);
            if (group.Children.Count > 0)
            {
                ops.Add(group);
            }
        }

        private void AddUse(SvgElement element, Style style, AffineTransform transform, List<Op> ops, int depth)
        {
            // A use element that refers to itself or to one of its ancestors is an error: it draws nothing.
            if (depth >= MaxDepth || document.GetElementByIri(element.GetAttribute("href")) is not { IsForeign: false } target || IsAncestorOrSelf(target, element) || !_activeUses.Add(target))
                return;

            try
            {
                var x = GetLength(element, "x");
                var y = GetLength(element, "y");
                var translated = AffineTransform.CreateTranslation(x, y).Then(transform);
                AddGroup(element, style, translated, ops, depth, (builder, _, style, transform, ops, depth) =>
                {
                    // A symbol is drawn only through a use element, as a group with its own opacity and clipping path.
                    if (target.Name == "symbol")
                    {
                        if (target.GetAttribute("display") is not "none" && depth + 1 < MaxDepth)
                        {
                            builder.AddSymbol(element, target, style, transform, ops, depth + 1);
                        }
                    }
                    else
                    {
                        builder.AddElement(target, style, transform, ops, depth + 1);
                    }
                });
            }
            finally
            {
                _activeUses.Remove(target);
            }
        }

        /// <summary>
        /// Adds a symbol a use element refers to. SVG 2, "The symbol element": the symbol establishes a viewport at the
        /// position of the use element, whose <c>width</c> and <c>height</c> (else those of the symbol, else 100%) size
        /// it; its <c>viewBox</c> is fitted into it (<c>preserveAspectRatio</c>), and what overflows is clipped. The
        /// percentages of its content refer to that viewport.
        /// </summary>
        private void AddSymbol(SvgElement use, SvgElement symbol, Style style, AffineTransform transform, List<Op> ops, int depth)
        {
            var width = GetViewportSize(use, symbol, "width", ViewportWidth);
            var height = GetViewportSize(use, symbol, "height", ViewportHeight);
            if (!(width > 0 && height > 0))
                return;

            // The transformation of the symbol moves its viewport and its content together.
            var symbolTransform = ParseTransform(symbol.GetAttribute("transform")).Then(transform);
            var contentTransform = symbolTransform;
            var viewportWidth = width;
            var viewportHeight = height;
            if (TryGetViewBox(symbol, out var viewBox))
            {
                contentTransform = FitViewBox(viewBox.X, viewBox.Y, viewBox.Width, viewBox.Height, width, height, symbol.GetAttribute("preserveAspectRatio")).Then(contentTransform);
                viewportWidth = viewBox.Width;
                viewportHeight = viewBox.Height;
            }

            var symbolStyle = style.Inherit(symbol, this);
            var savedWidth = ViewportWidth;
            var savedHeight = ViewportHeight;
            ViewportWidth = viewportWidth;
            ViewportHeight = viewportHeight;
            try
            {
                var viewport = new VectorPathBuilder().AddRectangle(new RectangleD(0, 0, width, height)).Build().Transform(symbolTransform);
                var clipped = new GroupOp(1, viewport, FillRule.NonZero);
                AddGroup(symbol, symbolStyle, contentTransform, clipped.Children, depth, (builder, element, style, transform, ops, depth) => builder.AddChildren(element, style, transform, ops, depth));
                if (clipped.Children.Count > 0)
                {
                    ops.Add(clipped);
                }
            }
            finally
            {
                ViewportWidth = savedWidth;
                ViewportHeight = savedHeight;
            }
        }

        // The size of the viewport of a symbol: the attribute of the use element, else that of the symbol, else 100% of
        // the viewport the use element is in.
        private static double GetViewportSize(SvgElement use, SvgElement symbol, string attribute, double reference)
        {
            if (SvgValues.TryParseLength(use.GetAttribute(attribute), reference, out var value) && value >= 0)
                return value;

            if (SvgValues.TryParseLength(symbol.GetAttribute(attribute), reference, out value) && value >= 0)
                return value;

            return reference;
        }

        private static bool IsAncestorOrSelf(SvgElement candidate, SvgElement element)
        {
            for (var current = element; current is not null; current = current.Parent)
            {
                if (ReferenceEquals(current, candidate))
                    return true;
            }

            return false;
        }

        private void AddShape(SvgElement element, Style style, AffineTransform transform, List<Op> ops)
        {
            if (!style.IsVisible || CreatePath(element) is not { } path)
                return;

            var fill = element.Name is "line" ? null : CreateBrush(style.Fill, style.FillOpacity, path);
            Pen? pen = null;
            if (style.StrokeWidth > 0 && CreateBrush(style.Stroke, style.StrokeOpacity, path) is { } strokeBrush)
            {
                if (style.DashPattern.Length > 0)
                {
                    ChargeDashes(path, style.DashPattern);
                }

                pen = new Pen(strokeBrush, style.StrokeWidth)
                {
                    LineCap = style.LineCap,
                    LineJoin = style.LineJoin,
                    MiterLimit = style.MiterLimit,
                    DashPattern = style.DashPattern,
                    DashOffset = style.DashPattern.Length > 0 ? style.DashOffset : 0,
                };
            }

            if (fill is not null || pen is not null)
            {
                _budget.Charge(1);
                ops.Add(new ShapeOp(path, transform, fill, style.FillRule, pen));
            }
        }

        /// <summary>
        /// Charges the dashes of a stroke, one operation each: their number is the length of the path over the length of
        /// the pattern, whatever the transformation, which can make them smaller than a pixel.
        /// </summary>
        private void ChargeDashes(VectorPath path, ReadOnlySpan<double> pattern)
        {
            double patternLength = 0;
            foreach (var length in pattern)
            {
                patternLength += length;
            }

            // A pattern of an odd number of lengths is used twice
            var dashesPerPattern = pattern.Length % 2 == 0 ? pattern.Length / 2 : pattern.Length;
            var dashes = Math.Ceiling(path.GetLength() / patternLength) * dashesPerPattern;
            _budget.Charge(dashes < MaxCharge ? (long)dashes : MaxCharge);
        }

        /// <summary>Makes the outline of a shape element, in its user space; <see langword="null"/> for a shape that draws nothing.</summary>
        private VectorPath? CreatePath(SvgElement element)
        {
            var builder = new VectorPathBuilder();
            switch (element.Name)
            {
                case "path":
                    var data = element.GetAttribute("d");
                    if (data is null)
                        return null;

                    _budget.Charge(data.Length);
                    return VectorPath.TryParseSvgPathData(data, out var path) ? path : null;

                case "rect":
                    var x = GetLength(element, "x");
                    var y = GetLength(element, "y");
                    var width = GetLength(element, "width");
                    var height = GetLength(element, "height");
                    if (!(width > 0 && height > 0))
                        return null;

                    // SVG 1.1, "The rect element": a missing radius is the other one, and both are at most half the side.
                    var hasRx = SvgValues.TryParseLength(element.GetAttribute("rx"), ViewportWidth, out var rx) && rx >= 0;
                    var hasRy = SvgValues.TryParseLength(element.GetAttribute("ry"), ViewportHeight, out var ry) && ry >= 0;
                    if (!hasRx)
                    {
                        rx = hasRy ? ry : 0;
                    }

                    if (!hasRy)
                    {
                        ry = rx;
                    }

                    rx = Math.Min(rx, width / 2);
                    ry = Math.Min(ry, height / 2);
                    var rectangle = new RectangleD(x, y, width, height);
                    return (rx > 0 && ry > 0 ? builder.AddRoundedRectangle(rectangle, rx, ry) : builder.AddRectangle(rectangle)).Build();

                case "circle":
                    var r = GetLength(element, "r");
                    return r > 0 ? builder.AddCircle(new PointD(GetLength(element, "cx"), GetLength(element, "cy")), r).Build() : null;

                case "ellipse":
                    var radiusX = GetLength(element, "rx");
                    var radiusY = GetLength(element, "ry");
                    return radiusX > 0 && radiusY > 0 ? builder.AddEllipse(new PointD(GetLength(element, "cx"), GetLength(element, "cy")), radiusX, radiusY).Build() : null;

                case "line":
                    return builder.MoveTo(GetLength(element, "x1"), GetLength(element, "y1")).LineTo(GetLength(element, "x2"), GetLength(element, "y2")).Build();

                case "polyline":
                case "polygon":
                    // An odd number of coordinates draws the points before the last one.
                    // The text is charged before it is read: the list grows with it.
                    var pointsText = element.GetAttribute("points");
                    _budget.Charge(pointsText?.Length ?? 0);
                    var points = SvgValues.ParseNumberList(pointsText);
                    if (points.Count < 4)
                        return null;

                    builder.MoveTo(points[0], points[1]);
                    for (var i = 2; i + 1 < points.Count; i += 2)
                    {
                        builder.LineTo(points[i], points[i + 1]);
                    }

                    if (element.Name == "polygon")
                    {
                        builder.Close();
                    }

                    return builder.Build();

                default:
                    return null;
            }
        }

        private double GetLength(SvgElement element, string attribute) => SvgValues.TryParseLength(element.GetAttribute(attribute), GetReference(attribute), out var value) ? value : 0;

        /// <summary>Adds an image element: an image of a format the library reads, in a <c>data:</c> URL.</summary>
        private void AddImage(SvgElement element, Style style, AffineTransform transform, List<Op> ops)
        {
            var width = GetLength(element, "width");
            var height = GetLength(element, "height");
            if (!style.IsVisible || !(width > 0 && height > 0))
                return;

            if (!_images.TryGetValue(element, out var image))
            {
                image = DecodeImage(element.GetAttribute("href"));
                _images.Add(element, image);
            }

            if (image is null)
                return;

            var x = GetLength(element, "x");
            var y = GetLength(element, "y");
            var fit = FitViewBox(0, 0, image.Width, image.Height, width, height, element.GetAttribute("preserveAspectRatio"));
            var destination = fit.TransformBounds(new RectangleD(0, 0, image.Width, image.Height));
            destination = new RectangleD(destination.X + x, destination.Y + y, destination.Width, destination.Height);

            // The image is clipped to its viewport when preserveAspectRatio slices it.
            var viewport = new VectorPathBuilder().AddRectangle(new RectangleD(x, y, width, height)).Build().Transform(transform);
            var group = new GroupOp(1, viewport, FillRule.NonZero);
            group.Children.Add(new ImageOp(image, destination, transform));
            ops.Add(group);
        }

        /// <summary>
        /// Decodes the image of a <c>data:</c> URL; <see langword="null"/> for a URL that is not one, or an image the library
        /// does not read. Its pixels are charged to the budget before it is decoded, one operation for every
        /// <see cref="ImagePixelsPerOperation"/> of them: a few bytes describe a large image.
        /// </summary>
        /// <exception cref="FontResourceLimitException">The image exceeds the budget of the glyph.</exception>
        private Image<Rgba32>? DecodeImage(string? href)
        {
            if (href is null)
                return null;

            var url = href.AsSpan().Trim();
            var comma = url.IndexOf(',');
            if (!url.StartsWith("data:", StringComparison.OrdinalIgnoreCase) || comma < 0 || !url[..comma].EndsWith(";base64", StringComparison.OrdinalIgnoreCase))
                return null;

            // The data is charged before it is decoded, from the span of the attribute: nothing is copied before.
            var data = url[(comma + 1)..];
            _budget.Charge(data.Length);
            var bytes = new byte[(data.Length / 4 * 3) + 3];
            if (!Convert.TryFromBase64Chars(data, bytes, out var written))
                return null;

            // An image beyond the limits of the configuration is an error, not an image left out (the decoder throws it).
            var configuration = ImageFontEnvironment.GetConfiguration(face);
            var encoded = bytes.AsSpan(0, written);
            Image<Rgba32> image;
            long pixels;
            try
            {
                var info = Image.Identify(encoded, new ImageIdentifyOptions { Configuration = configuration });
                pixels = (long)info.Width * info.Height;
                _budget.Charge(pixels / ImagePixelsPerOperation);
                image = Image.Load<Rgba32>(encoded, new ImageDecodeOptions { Configuration = configuration, FrameLimit = 1 });
            }
            catch (Exception exception) when (exception is InvalidImageContentException or UnknownImageFormatException or UnsupportedImageFeatureException)
            {
                return null;
            }

            // The decoded image is the one that was charged
            if ((long)image.Width * image.Height > pixels)
            {
                image.Dispose();
                return null;
            }

            return image;
        }

        /// <summary>Makes the brush of a paint for a shape, with an opacity; <see langword="null"/> for a paint that draws nothing.</summary>
        private Brush? CreateBrush(Paint paint, double opacity, VectorPath path)
        {
            return paint.Kind switch
            {
                PaintKind.Color when paint.Alpha * opacity > 0 => new SolidBrush(ToColor(paint.Red, paint.Green, paint.Blue, paint.Alpha * opacity)),
                PaintKind.Gradient => CreateGradientBrush(paint.Gradient!, opacity, path),
                _ => null,
            };
        }

        private static Rgba64 ToColor(double red, double green, double blue, double alpha)
            => new(ToSample(red), ToSample(green), ToSample(blue), ToSample(alpha));

        private static ushort ToSample(double value) => (ushort)Math.Round(Math.Clamp(value, 0, 1) * ushort.MaxValue, MidpointRounding.AwayFromZero);

        /// <summary>Makes the brush of a gradient element, with the attributes and the stops of the gradients it refers to.</summary>
        private Brush? CreateGradientBrush(SvgElement gradient, double opacity, VectorPath path)
        {
            var isRadial = gradient.Name == "radialGradient";
            var chain = new List<SvgElement>();
            for (var current = gradient; current is not null && chain.Count < MaxDepth && !chain.Contains(current); current = document.GetElementByIri(current.GetAttribute("href")))
            {
                if (current.IsForeign || current.Name is not ("linearGradient" or "radialGradient"))
                    break;

                _budget.Charge(1);
                chain.Add(current);
            }

            string? Get(string attribute, bool isGeometry)
            {
                foreach (var element in chain)
                {
                    if ((!isGeometry || element.Name == gradient.Name) && element.GetAttribute(attribute) is { } value)
                        return value;
                }

                return null;
            }

            var stops = CreateStops(chain.FirstOrDefault(element => element.Children.Exists(child => child.Name == "stop")), opacity);
            if (stops.Count == 0)
                return null;

            if (stops.Count == 1)
                return new SolidBrush(stops[0].Color);

            // The coordinates are fractions of the box of the shape, unless the gradient is in user space.
            var isBoundingBox = Get("gradientUnits", isGeometry: false) is not "userSpaceOnUse";
            var unitsTransform = AffineTransform.Identity;
            var isUserSpace = !isBoundingBox;
            if (isBoundingBox)
            {
                var box = path.GetTightBounds();
                if (!(box.Width > 0 && box.Height > 0))
                    return null;

                unitsTransform = new AffineTransform(box.Width, 0, 0, box.Height, box.X, box.Y);
            }

            // A percentage is a fraction of the box of the shape, or of the viewport in user space.
            double Reference(string attribute) => isUserSpace ? GetReference(attribute) : 1;
            double Coordinate(string attribute, double defaultValue) => SvgValues.TryParseLength(Get(attribute, isGeometry: true), Reference(attribute), out var value) ? value : defaultValue;

            var brushTransform = ParseTransform(Get("gradientTransform", isGeometry: false)).Then(unitsTransform);
            var spread = Get("spreadMethod", isGeometry: false) switch
            {
                "reflect" => GradientSpreadMode.Reflect,
                "repeat" => GradientSpreadMode.Repeat,
                _ => GradientSpreadMode.Pad,
            };

            var stopArray = CollectionsMarshal.AsSpan(stops);
            if (isRadial)
            {
                var cx = Coordinate("cx", 0.5 * Reference("cx"));
                var cy = Coordinate("cy", 0.5 * Reference("cy"));
                var r = Coordinate("r", 0.5 * Reference("r"));
                var fx = Coordinate("fx", cx);
                var fy = Coordinate("fy", cy);
                if (r < 0)
                    return null;

                if (r == 0)
                    return new SolidBrush(stops[^1].Color);

                // SVG 1.1: a focal point outside the circle is moved onto it.
                var distance = Math.Sqrt(((fx - cx) * (fx - cx)) + ((fy - cy) * (fy - cy)));
                if (distance > r * 0.999)
                {
                    fx = cx + ((fx - cx) * r * 0.999 / distance);
                    fy = cy + ((fy - cy) * r * 0.999 / distance);
                }

                return new RadialGradientBrush(new PointD(cx, cy), r, stopArray)
                {
                    FocalPoint = new PointD(fx, fy),
                    SpreadMode = spread,
                    Transform = brushTransform,
                };
            }

            var x1 = Coordinate("x1", 0);
            var y1 = Coordinate("y1", 0);
            var x2 = Coordinate("x2", Reference("x2"));
            var y2 = Coordinate("y2", 0);
            if (x1 == x2 && y1 == y2)
                return new SolidBrush(stops[^1].Color);

            return new LinearGradientBrush(new PointD(x1, y1), new PointD(x2, y2), stopArray)
            {
                SpreadMode = spread,
                Transform = brushTransform,
            };
        }

        /// <summary>Reads the stops of a gradient: an offset is clamped to [0, 1] and is never less than the one before it.</summary>
        private List<GradientStop> CreateStops(SvgElement? gradient, double opacity)
        {
            var stops = new List<GradientStop>();
            if (gradient is null)
                return stops;

            double previous = 0;
            foreach (var stop in gradient.Children)
            {
                if (stop.Name != "stop" || stop.IsForeign)
                    continue;

                _budget.Charge(1);
                var offset = SvgValues.TryParseNumberOrPercentage(stop.GetAttribute("offset"), 1, out var value) ? Math.Clamp(value, 0, 1) : 0;
                offset = Math.Max(offset, previous);
                previous = offset;
                var color = ParsePaint(stop.GetAttribute("stop-color"), Paint.Black, Paint.Black) is { Kind: PaintKind.Color } paint ? paint : Paint.Black;
                var stopOpacity = SvgValues.TryParseNumberOrPercentage(stop.GetAttribute("stop-opacity"), 1, out var alpha) ? Math.Clamp(alpha, 0, 1) : 1;
                stops.Add(new GradientStop(offset, ToColor(color.Red, color.Green, color.Blue, color.Alpha * stopOpacity * opacity)));
            }

            return stops;
        }

        /// <summary>Makes the clipping path an element refers to, in the space of the glyph.</summary>
        /// <returns><see langword="false"/> when the path clips everything; <paramref name="result"/> is <see langword="null"/> when it clips nothing.</returns>
        private bool TryBuildClip(SvgElement clipPath, AffineTransform transform, int depth, out VectorPath? result, out FillRule clipRule)
        {
            clipRule = FillRule.NonZero;
            result = null;

            // A clipping path in the box of the element is not supported: the element is not clipped.
            if (clipPath.GetAttribute("clipPathUnits") is "objectBoundingBox")
                return true;

            var clipTransform = ParseTransform(clipPath.GetAttribute("transform")).Then(transform);
            var shapes = 0;
            long segments = 0;
            foreach (var child in clipPath.Children)
            {
                _budget.Charge(1);
                if (shapes == MaxClipShapes)
                    break;

                var element = child;
                var childTransform = clipTransform;
                if (child.IsForeign || child.GetAttribute("display") is "none")
                    continue;

                if (child.Name == "use")
                {
                    if (depth >= MaxDepth || document.GetElementByIri(child.GetAttribute("href")) is not { IsForeign: false } target || !IsShape(target.Name))
                        continue;

                    var x = GetLength(child, "x");
                    var y = GetLength(child, "y");
                    childTransform = AffineTransform.CreateTranslation(x, y).Then(ParseTransform(child.GetAttribute("transform")).Then(clipTransform));
                    element = target;
                }

                if (!IsShape(element.Name) || element.GetAttribute("visibility") is "hidden" or "collapse" || CreatePath(element) is not { } path)
                    continue;

                path = path.Transform(ParseTransform(element.GetAttribute("transform")).Then(childTransform));
                shapes++;

                // A union rebuilds the shapes before it: it is charged for all of their segments.
                segments += CountSegments(path);
                _budget.Charge(segments);
                var rule = element.GetAttribute("clip-rule") ?? child.GetAttribute("clip-rule") ?? clipPath.GetAttribute("clip-rule");
                if (result is null)
                {
                    result = path;
                    clipRule = rule is "evenodd" ? FillRule.EvenOdd : FillRule.NonZero;
                }
                else
                {
                    // The work of the union is charged too: it grows with the square of the segments for shapes stacked on each other.
                    _combineBudget ??= new PathCombiner.WorkBudget(Charge);
                    result = PathCombiner.Combine(result, path, PathCombineMode.Union, clipRule, rule is "evenodd" ? FillRule.EvenOdd : FillRule.NonZero, _combineBudget, CancellationToken.None);
                    clipRule = FillRule.NonZero;
                }
            }

            return result is not null;
        }

        private static long CountSegments(VectorPath path)
        {
            long count = 0;
            foreach (var _ in path.EnumerateSegments())
            {
                count++;
            }

            return count;
        }

        /// <summary>
        /// Reads a paint: <c>none</c>, a color, <c>currentColor</c>, a gradient (<c>url(#id)</c> with a fallback), or a
        /// color of the palette (<c>var(--colorN, fallback)</c>).
        /// </summary>
        /// <returns>The paint, or <paramref name="inherited"/> when the value is not valid.</returns>
        public Paint ParsePaint(string? text, Paint inherited, Paint currentColor)
        {
            if (text is null)
                return inherited;

            // The fallbacks are read in a loop, at most MaxPaintFallbacks of them, each one charged to the budget.
            _budget.Charge(1 + (text.Length / 64));
            var value = text.AsSpan().Trim();
            for (var fallbacks = 0; fallbacks <= MaxPaintFallbacks; fallbacks++)
            {
                if (value.SequenceEqual("none"))
                    return Paint.None;

                if (value.SequenceEqual("inherit"))
                    return inherited;

                // The context paints (deprecated) are the color of the text, like currentColor.
                if (value.Equals("currentColor", StringComparison.OrdinalIgnoreCase) || value.SequenceEqual("context-fill") || value.SequenceEqual("context-stroke"))
                    return currentColor;

                if (value.StartsWith("url(", StringComparison.OrdinalIgnoreCase))
                {
                    var element = document.GetElementByUrl(value, out var fallback);
                    if (element is { IsForeign: false, Name: "linearGradient" or "radialGradient" })
                        return new Paint(PaintKind.Gradient, 0, 0, 0, 1, element);

                    if (fallback.IsEmpty)
                        return Paint.None;

                    value = fallback;
                    continue;
                }

                if (value.StartsWith("var(", StringComparison.OrdinalIgnoreCase) && value is [.., ')'])
                {
                    var arguments = value[4..^1];
                    var comma = arguments.IndexOf(',');
                    var name = (comma < 0 ? arguments : arguments[..comma]).Trim();
                    if (name.StartsWith("--color", StringComparison.Ordinal) && int.TryParse(name[7..], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var entry)
                        && face.TryGetPaletteColor(palette, entry, out var red, out var green, out var blue, out var alpha))
                    {
                        return new Paint(PaintKind.Color, red / 255.0, green / 255.0, blue / 255.0, alpha / 255.0, Gradient: null);
                    }

                    if (comma < 0)
                        return inherited;

                    value = arguments[(comma + 1)..].Trim();
                    continue;
                }

                return SvgValues.TryParseColor(value, out var r, out var g, out var b) ? new Paint(PaintKind.Color, r, g, b, 1, Gradient: null) : inherited;
            }

            return inherited;
        }
    }

    /// <summary>The properties an element inherits from its parent.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Style(
        Paint Color,
        Paint Fill,
        double FillOpacity,
        FillRule FillRule,
        Paint Stroke,
        double StrokeOpacity,
        double StrokeWidth,
        LineCap LineCap,
        LineJoin LineJoin,
        double MiterLimit,
        double[] DashPatternArray,
        double DashOffset,
        bool IsVisible)
    {
        // The color of the text: an image of a glyph is made for every brush, so it is black.
        public static Style Initial { get; } = new(Paint.Black, Paint.Black, 1, FillRule.NonZero, Paint.None, 1, 1, LineCap.Butt, LineJoin.Miter, 4, [], 0, IsVisible: true);

        public ReadOnlySpan<double> DashPattern => DashPatternArray;

        public Style Inherit(SvgElement element, Builder builder)
        {
            if (element.Attributes.Count == 0)
                return this;

            var color = builder.ParsePaint(element.GetAttribute("color"), Color, Color) is { Kind: PaintKind.Color } value ? value : Color;
            var dashArray = DashPatternArray;
            if (element.GetAttribute("stroke-dasharray") is { } dashes)
            {
                // A list of lengths; a list with a value that is not a length, or a negative one, is not valid. Its size is
                // charged each time an element is visited (use elements visit it again).
                builder.Charge(1 + (dashes.Length / 64));
                var values = SvgValues.ParseLengthList(dashes, builder.Viewport);
                if (dashes.Trim() is "none")
                {
                    dashArray = [];
                }
                else if (values is not null)
                {
                    dashArray = values.Count == 0 || values.Exists(value => value < 0) || values.TrueForAll(value => value == 0) ? [] : [.. values];
                }
            }

            return this with
            {
                Color = color,
                Fill = builder.ParsePaint(element.GetAttribute("fill"), Fill, color),
                FillOpacity = GetOpacity(element, "fill-opacity", FillOpacity),
                FillRule = element.GetAttribute("fill-rule") switch
                {
                    "evenodd" => FillRule.EvenOdd,
                    "nonzero" => FillRule.NonZero,
                    _ => FillRule,
                },
                Stroke = builder.ParsePaint(element.GetAttribute("stroke"), Stroke, color),
                StrokeOpacity = GetOpacity(element, "stroke-opacity", StrokeOpacity),
                StrokeWidth = SvgValues.TryParseLength(element.GetAttribute("stroke-width"), builder.Viewport, out var width) && width >= 0 ? width : StrokeWidth,
                LineCap = element.GetAttribute("stroke-linecap") switch
                {
                    "butt" => LineCap.Butt,
                    "round" => LineCap.Round,
                    "square" => LineCap.Square,
                    _ => LineCap,
                },
                LineJoin = element.GetAttribute("stroke-linejoin") switch
                {
                    "miter" => LineJoin.Miter,
                    "round" => LineJoin.Round,
                    "bevel" => LineJoin.Bevel,
                    _ => LineJoin,
                },
                MiterLimit = SvgValues.TryParseNumber(element.GetAttribute("stroke-miterlimit"), out var limit) && limit >= 1 ? limit : MiterLimit,
                DashPatternArray = dashArray,
                DashOffset = SvgValues.TryParseLength(element.GetAttribute("stroke-dashoffset"), builder.Viewport, out var offset) ? offset : DashOffset,
                IsVisible = element.GetAttribute("visibility") switch
                {
                    "visible" => true,
                    "hidden" or "collapse" => false,
                    _ => IsVisible,
                },
            };

            static double GetOpacity(SvgElement element, string attribute, double inherited)
                => SvgValues.TryParseNumberOrPercentage(element.GetAttribute(attribute), 1, out var value) ? Math.Clamp(value, 0, 1) : inherited;
        }
    }

    private enum PaintKind
    {
        None,
        Color,
        Gradient,
    }

    /// <summary>A paint: nothing, a color (with the opacity of a color of the palette), or a gradient element.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Paint(PaintKind Kind, double Red, double Green, double Blue, double Alpha, SvgElement? Gradient)
    {
        public static Paint None => default;

        public static Paint Black => new(PaintKind.Color, 0, 0, 0, 1, Gradient: null);
    }

    /// <summary>A box in the space of the glyph, which can be empty.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Bounds(double Left, double Top, double Right, double Bottom)
    {
        public static Bounds Empty => new(double.PositiveInfinity, double.PositiveInfinity, double.NegativeInfinity, double.NegativeInfinity);

        public bool IsEmpty => !(Right > Left && Bottom > Top);

        public static Bounds From(RectangleD rectangle) => rectangle.IsEmpty && rectangle.Width == 0 && rectangle.Height == 0 ? Empty : new(rectangle.Left, rectangle.Top, rectangle.Right, rectangle.Bottom);

        public Bounds Union(Bounds other) => new(Math.Min(Left, other.Left), Math.Min(Top, other.Top), Math.Max(Right, other.Right), Math.Max(Bottom, other.Bottom));

        public Bounds Intersect(Bounds other) => new(Math.Max(Left, other.Left), Math.Max(Top, other.Top), Math.Min(Right, other.Right), Math.Min(Bottom, other.Bottom));
    }

    private abstract class Op
    {
        /// <summary>Gets or sets the box of what the operation draws, in the space of the glyph (<see cref="AddBounds"/>).</summary>
        public Bounds Box { get; set; }
    }

    /// <summary>A shape: its outline in its user space, the transformation to the space of the glyph, its fill and its stroke.</summary>
    private sealed class ShapeOp(VectorPath path, AffineTransform transform, Brush? fill, FillRule fillRule, Pen? pen) : Op
    {
        public VectorPath Path { get; } = path;

        public AffineTransform Transform { get; } = transform;

        public Brush? Fill { get; } = fill;

        public FillRule FillRule { get; } = fillRule;

        public Pen? Pen { get; } = pen;
    }

    private sealed class ImageOp(Image<Rgba32> image, RectangleD destination, AffineTransform transform) : Op
    {
        public Image<Rgba32> Image { get; } = image;

        public RectangleD Destination { get; } = destination;

        public AffineTransform Transform { get; } = transform;
    }

    /// <summary>A group with an opacity, or clipped by a path in the space of the glyph.</summary>
    private sealed class GroupOp(double opacity, VectorPath? clip, FillRule clipRule) : Op
    {
        public double Opacity { get; } = opacity;

        public VectorPath? Clip { get; } = clip;

        public FillRule ClipRule { get; } = clipRule;

        public List<Op> Children { get; } = [];

        /// <summary>Gets or sets the box of the layer the group is drawn on when it has an opacity, in the space of the glyph (<see cref="ChargePaintedSurface"/>).</summary>
        public Bounds LayerBox { get; set; }
    }
}
