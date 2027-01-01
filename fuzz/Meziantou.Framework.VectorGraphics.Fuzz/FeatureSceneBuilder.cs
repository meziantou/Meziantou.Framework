using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.VectorGraphics.Fuzz;

/// <summary>
/// Builds a scene of the elements that refer to other content (patterns, markers, uses, clipping paths), of the texts with
/// a spacing, on a path, with paints, outlines, moved spans, baselines, lengths and directions, of the view boxes, of the
/// paint options (paint orders, context paints, strokes that do not scale, focal radii, aspect ratios of images), of
/// the elements with a transform, a hyperlink or an identifier, and of the effects of the root. The SVG, the image and the PDF targets share it (the
/// image and PDF fuzzing projects link this file).
/// </summary>
/// <remarks>
/// The input is a list of elements: a byte selects the kind of element and its options, a byte picks a number and more
/// options, and the text up to the next NUL byte gives its text, hyperlink or identifier. The patterns, the markers and
/// the clipping paths are kept in pools that later elements reuse; a pattern or a marker can paint or mark its own
/// content, a clipping path can be cut by itself, and a use can draw one of its ancestors.
/// </remarks>
internal static class FeatureSceneBuilder
{
    // A PNG image of 2 by 2 pixels
    private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAIAAAD91JpzAAAAEklEQVR4nGP4zwAE/0Ho////AB/uBftt3M6tAAAAAElFTkSuQmCC");

    private static readonly double[] Values = [0, 1, -1, 0.5, 2.5, 10, -10, 50, 100, 1e-9, 1e6, -1e6, double.NaN, double.PositiveInfinity, double.NegativeInfinity, 3.3];

    /// <summary>Creates a scene.</summary>
    /// <param name="data">The input.</param>
    /// <param name="allowFilters">Whether the elements can have a filter.</param>
    /// <param name="hasDuplicateIds">Whether two elements have the same identifier.</param>
    /// <param name="hasRootEffects">Whether the root has a transform, an opacity, a clip...</param>
    /// <param name="wrapRoot">Whether the elements and the effects of the root are the ones of a group, the only child of the root: the drawing is the same.</param>
    /// <param name="explicitMoves">Whether the paths that start at the origin start with a move to it, instead of without a move: the drawing is the same.</param>
    public static Scene Create(ReadOnlySpan<byte> data, bool allowFilters, out bool hasDuplicateIds, out bool hasRootEffects, bool wrapRoot = false, bool explicitMoves = false)
    {
        hasDuplicateIds = false;
        hasRootEffects = false;
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var scene = new Scene(100, 80, "sans-serif") { Background = SceneColor.White };
        var groups = new Stack<SceneGroup>();
        var root = wrapRoot ? scene.Root.Add(new SceneGroup()) : scene.Root;
        groups.Push(root);
        var elements = new List<SceneElement>();
        var patterns = new List<PatternPaint>();
        var markers = new List<SceneMarker>();
        var clipPaths = new List<SceneClipPath>();
        var count = 0;
        while (data.Length >= 2 && count++ < 100)
        {
            var kind = FuzzReader.ReadByte(ref data);
            var option = FuzzReader.ReadByte(ref data);
            var value = FuzzReader.Pick(Values, option);
            var text = FuzzText.Decode(FuzzReader.ReadUntil(ref data, 0));
            var parent = groups.Peek();
            var color = new SceneColor((byte)(kind * 37), (byte)(option * 11), (byte)(kind * 5), (byte)(255 - (option & 0xC0)));
            SceneElement element;
            // The low 4 bits select the kind: the high bits are options that keep it
            switch (kind % 16)
            {
                case 0:
                    element = parent.Add(new SceneRectangle(value, 10, 30, 20) { Fill = GetPattern(kind, option, value, color), Stroke = (kind & 16) != 0 ? GetPattern((byte)(kind >> 1), option, value, color) : null, StrokeWidth = option % 5 });
                    break;

                case 1:
                    var builder = new PathBuilder().MoveTo(10, 10).LineTo(value, 30).QuadraticTo(40, value, 60, 20).ArcTo(value, 10, option, largeArc: (option & 1) != 0, sweep: (option & 2) != 0, 80, 60);
                    if ((kind & 16) != 0)
                    {
                        builder.Close().LineTo(5, value);
                    }

                    element = parent.Add(new ScenePath(builder.Build())
                    {
                        Stroke = color,
                        StrokeWidth = option % 4,
                        MarkerStart = (option & 4) != 0 ? GetMarker(kind, option, value, color) : null,
                        MarkerMid = (option & 8) != 0 ? GetMarker((byte)(kind + 1), option, value, color) : null,
                        MarkerEnd = (option & 16) != 0 ? GetMarker((byte)(kind + 2), option, value, color) : null,
                    });
                    break;

                case 2:
                    element = parent.Add(new SceneLine(0, value, 90, 70)
                    {
                        Stroke = color,
                        StrokeWidth = value,
                        MarkerStart = (option & 4) != 0 ? GetMarker(kind, option, value, color) : null,
                        MarkerEnd = (option & 8) != 0 ? GetMarker((byte)(kind + 1), option, value, color) : null,
                    });
                    break;

                case 3:
                    // A text with a spacing and lines, split in two spans that have their own spacing; the second span can
                    // be moved, shifted and turned, and have its own paints; the text can be outlined, painted with a
                    // pattern, stretched to a length, written from right to left, on another baseline
                    var moved = (option & 8) != 0;
                    var secondSpan = new SceneTextSpan(text[(text.Length / 2)..])
                    {
                        LetterSpacing = (option & 1) != 0 ? -value : null,
                        WordSpacing = (option & 2) != 0 ? value : null,
                        Decorations = (SceneTextDecorations)(option % 8),
                        X = moved && (kind & 32) != 0 ? value : null,
                        Y = moved && (option & 64) != 0 ? 60 : null,
                        Dx = moved ? value : 0,
                        Dy = moved ? option % 20 : 0,
                        BaselineShift = moved ? -value : 0,
                        GlyphRotation = moved && (option & 128) != 0 ? value : 0,
                        Fill = (option & 16) != 0 ? GetPattern(kind, option, value, color) : null,
                        Stroke = (option & 32) != 0 ? new SolidPaint(color) : null,
                        DecorationFill = (option & 4) != 0 ? new SolidPaint(SceneColor.Black) : null,
                    };
                    element = parent.Add(new SceneText(value, 40, [new SceneTextSpan(text[..(text.Length / 2)]), secondSpan], new SceneFont(1 + (kind % 20)), color)
                    {
                        LetterSpacing = value,
                        WordSpacing = (kind & 16) != 0 ? value : 0,
                        Anchor = (SceneTextAnchor)(option % 3),
                        Decorations = (SceneTextDecorations)(kind % 8),
                        Stroke = (option & 32) != 0 ? GetPattern((byte)(kind >> 1), option, value, color) : null,
                        StrokeWidth = option % 4,
                        StrokeDashArray = (option & 64) != 0 ? [value, 2] : null,
                        PaintOrder = (ScenePaintOrder)(option % 6),
                        Baseline = (SceneTextBaseline)(kind % 8),
                        TextLength = (option & 128) != 0 ? value : null,
                        LengthAdjust = (SceneTextLengthAdjust)(kind % 2),
                        Direction = (SceneTextDirection)((kind >> 4) % 2),
                    });
                    break;

                case 4:
                    // A text along a path, which can be closed, empty or without length
                    var textPath = (option % 4) switch
                    {
                        0 => new PathBuilder().MoveTo(10, 60).ArcTo(40, 40, 0, largeArc: false, sweep: true, 90, 60).Build(),
                        1 => new PathBuilder().AddCircle(50, 40, value).Build(),
                        2 => new PathBuilder().MoveTo(value, value).Build(),
                        _ => new PathBuilder().MoveTo(0, 0).LineTo(value, 50).CubicTo(10, value, 60, 0, 90, 70).Build(),
                    };
                    element = parent.Add(new SceneText(0, 0, text, new SceneFont(1 + (kind % 20)), color)
                    {
                        Path = (kind & 32) != 0 ? textPath.Reverse() : textPath,
                        PathStartOffset = value,
                        Anchor = (SceneTextAnchor)(kind % 3),
                        LetterSpacing = (option & 16) != 0 ? 2 : 0,
                        Decorations = (SceneTextDecorations)(option % 8),
                        Baseline = (SceneTextBaseline)(option % 8),
                        Stroke = (option & 32) != 0 ? new SolidPaint(color) : null,
                        TextLength = (option & 64) != 0 ? value : null,
                        LengthAdjust = (SceneTextLengthAdjust)((option >> 7) % 2),
                    });
                    break;

                case 5:
                    var viewBox = new SceneViewBox(new SceneBounds(0, 0, value, 10 + (option % 7)), new SceneBounds(5, 5, 1 + (kind % 90), 1 + (option % 70)))
                    {
                        Alignment = (SceneAspectRatio)(option % 10),
                        Slice = (option & 16) != 0,
                    };
                    var group = parent.Add(new SceneGroup { ViewBox = viewBox, Transform = (kind & 16) != 0 ? SceneTransform.Rotate(value, 50, 40) : null });
                    groups.Push(group);
                    element = group;
                    break;

                case 6:
                    if (groups.Count > 1)
                    {
                        groups.Pop();
                    }

                    continue;

                case 7:
                    // A use of an element of the scene, of an ancestor (a use in its own content), of the content of a pattern, or
                    // of an element that is not in the scene
                    SceneElement content = (kind & 16) != 0 && elements.Count > 0 ? elements[option % elements.Count]
                        : (kind & 32) != 0 ? groups.ElementAt(option % groups.Count)
                        : (option & 2) != 0 && patterns.Count > 0 ? patterns[option % patterns.Count].Content
                        : new SceneCircle(5, 5, value) { Fill = color, Hyperlink = (option & 1) != 0 ? text : null };
                    element = parent.Add(new SceneUse(content) { Transform = SceneTransform.Translate(value, option % 50) });
                    break;

                case 8:
                    element = parent.Add(new SceneCircle(50, 40, 1 + (option % 30)) { Fill = color, Hyperlink = text, Transform = SceneTransform.Scale(value, 2, 50, 40) });
                    break;

                case 9:
                    // A transformed element with a mask, a filter and a hyperlink: the effects are in the coordinates of its parent
                    var mask = new SceneMask { Mode = (SceneMaskMode)(option % 2) };
                    mask.Content.Add(new SceneRectangle(value, 0, 60, 60) { Fill = SceneColor.White });
                    element = parent.Add(new SceneRectangle(0, 0, 20, 20)
                    {
                        Fill = color,
                        Transform = SceneTransform.Rotate(value).Then(SceneTransform.Translate(30, 30)),
                        Mask = (option & 1) != 0 ? mask : null,
                        Filter = allowFilters && (option & 2) != 0 ? (option & 32) != 0 ? CreateFilterGraph(option, value, color) : new SceneBlurFilter(value) : null,
                        Hyperlink = (option & 4) != 0 ? text : null,
                    });
                    break;

                case 10:
                    element = parent.Add(new SceneRectangle(value, value, 10, 10) { Fill = color, Tooltip = text });
                    break;

                case 12:
                    // An element cut by a clipping path, in the coordinates of its parent
                    element = (option % 3) switch
                    {
                        0 => new SceneRectangle(0, 0, 80, 60) { Fill = color },
                        1 => new SceneText(value, 50, text, new SceneFont(10 + (option % 20)), color) { Rotation = value },
                        _ => new SceneGroup(),
                    };
                    if (element is SceneGroup clippedGroup)
                    {
                        clippedGroup.Add(new SceneCircle(50, 40, 30) { Fill = color });
                    }

                    element.Transform = (kind & 16) != 0 ? SceneTransform.Rotate(value, 50, 40) : null;
                    element.ClippingPath = GetClipPath(kind, option, value, text);
                    element.Mask = (kind & 32) != 0 ? new SceneMask() : null;
                    element.Mask?.Content.Add(new SceneRectangle(0, 0, 100, 80) { Fill = SceneColor.White });
                    parent.Add(element);
                    break;

                case 13:
                    // The paint options: the paint order, the context paints of the markers, a stroke that does not scale, a
                    // focal radius, an image that keeps its proportions
                    if ((option & 1) != 0)
                    {
                        element = parent.Add(new SceneImage(value, 10, 40, 1 + (kind % 50), Png) { Alignment = (SceneAspectRatio)(option % 10), Slice = (option & 2) != 0 });
                        break;
                    }

                    var contextMarker = new SceneMarker { Units = (SceneMarkerUnits)(kind % 2) };
                    contextMarker.Content.Add(new SceneCircle(0, 0, 3) { Fill = ContextPaint.Stroke, Stroke = ContextPaint.Fill, Transform = (kind & 32) != 0 ? SceneTransform.Rotate(value).Then(SceneTransform.Scale(2, 0.5)) : null });
                    element = parent.Add(new ScenePath(((option & 128) != 0 ? StartAtOrigin() : new PathBuilder().MoveTo(10, 10)).LineTo(value, 40).LineTo(90, 70).Build())
                    {
                        Fill = (option & 4) != 0 ? new RadialGradientPaint(50, 40, 30, value, 40, [new(0, color), new(1, SceneColor.Black)]) { FocalRadius = value, Spread = (SceneGradientSpread)(kind % 3) } : ContextPaint.Fill,
                        Stroke = (option & 8) != 0 ? ContextPaint.Stroke : color,
                        StrokeWidth = option % 6,
                        StrokeDashArray = (option & 16) != 0 ? [2, value] : null,
                        NonScalingStroke = (option & 32) != 0,
                        PaintOrder = (ScenePaintOrder)(kind % 6),
                        Transform = SceneTransform.Scale(value, 0.5, 50, 40),
                        MarkerStart = contextMarker,
                        MarkerMid = (option & 64) != 0 ? GetMarker(kind, option, value, color) : null,
                    });

                    // Cut by a clipping path of one shape, whose path has no first move either
                    if ((option & 128) != 0 && (kind & 16) != 0)
                    {
                        element.ClippingPath = new SceneClipPath();
                        element.ClippingPath.Content.Add(new ScenePath(StartAtOrigin().LineTo(80, value).LineTo(60, 70).Close().Build()) { Transform = SceneTransform.Scale(0.5, 0.8, 50, 40) });
                    }

                    break;

                case 14:
                    SetRootEffects(kind, option, FuzzReader.Pick(Values, (byte)text.Length), text, color);
                    hasRootEffects = true;
                    continue;

                default:
                    element = parent.Add(new SceneText(value, 70, text, new SceneFont(12), color) { Transform = SceneTransform.Translate(option % 20, value), Rotation = value, Hyperlink = (option & 1) != 0 ? text : null });
                    break;
            }

            elements.Add(element);
            element.Opacity = (kind & 0x80) != 0 ? (option % 11) / 10.0 : 1;
            if ((kind & 0x40) != 0 && SceneElement.IsValidId(text))
            {
                hasDuplicateIds |= !ids.Add(text);
                element.Id = text;
            }
        }

        return scene;

        PathBuilder StartAtOrigin() => explicitMoves ? new PathBuilder().MoveTo(0, 0) : new PathBuilder();

        // The effects of the root: each bit of the option is one of them, and there is always one at least
        void SetRootEffects(byte kind, byte option, double value, string text, SceneColor color)
        {
            root.Transform = (option & 1) != 0 ? (kind & 128) != 0 ? SceneTransform.Scale(0.5, value) : SceneTransform.Rotate(value, 50, 40).Then(SceneTransform.Translate(5, 3)) : null;
            root.Opacity = option is 0 || (option & 2) != 0 ? (kind >> 4) / 16.0 : 1;
            root.Mask = (option & 4) != 0 ? new SceneMask { Mode = (SceneMaskMode)((kind >> 4) % 2) } : null;
            root.Mask?.Content.Add(new SceneRectangle(value, 0, 60, 60) { Fill = color });
            root.ClippingPath = (option & 8) != 0 ? GetClipPath(kind, (byte)(option >> 2), value, text) : null;
            root.Clip = (option & 16) != 0 ? new SceneBounds(5, value, 60, 50) : null;
            root.ClipPath = (option & 32) != 0 ? new PathBuilder().AddCircle(50, 40, value).AddCircle(50, 40, 20).Build() : null;
            root.ClipRule = (SceneFillRule)((kind >> 4) % 2);
            root.ViewBox = (option & 64) != 0 ? new SceneViewBox(new SceneBounds(value, 0, 80, 60), new SceneBounds(5, 5, 70, 70)) { Slice = (kind & 16) != 0 } : null;
            root.BlendMode = (option & 128) != 0 ? (SceneBlendMode)(1 + ((kind >> 4) % 15)) : SceneBlendMode.Normal;
            root.Hyperlink = (kind & 16) != 0 ? text : null;
            root.Tooltip = (kind & 32) != 0 ? text : null;
            root.CssClass = (kind & 64) != 0 ? text : null;
            root.Filter = allowFilters && (kind & 128) != 0 ? CreateFilterGraph(option, value, color) : null;
        }

        // A pattern of the pool, or a new one; the content of a new pattern can be painted with the pattern itself
        PatternPaint GetPattern(byte kind, byte option, double value, SceneColor color)
        {
            if ((kind & 32) != 0 && patterns.Count > 0)
                return patterns[option % patterns.Count];

            var pattern = new PatternPaint(new SceneBounds(value, 0, 1 + (option % 10), (kind & 1) != 0 ? value : 8)) { Transform = (kind & 8) != 0 ? SceneTransform.Rotate(value) : null };
            pattern.Content.Add(new SceneCircle(2, 2, 2) { Fill = color, Hyperlink = "https://example.com/" });
            if ((kind & 4) != 0)
            {
                pattern.Content.Add(new SceneRectangle(4, 4, 4, 4) { Fill = pattern });
            }

            if ((kind & 2) != 0 && patterns.Count > 0)
            {
                pattern.Content.Add(new SceneRectangle(0, 4, 4, 4) { Fill = patterns[^1] });
            }

            // The first pattern paints with the new one: two patterns can paint with each other
            if ((option & 32) != 0 && patterns.Count > 0)
            {
                patterns[0].Content.Add(new SceneRectangle(4, 0, 4, 4) { Fill = pattern });
            }

            patterns.Add(pattern);
            return pattern;
        }

        // A clipping path of the pool, or a new one: shapes, texts, groups and uses, a shape cut by another clipping path; a
        // new clipping path can be cut by one of the pool, itself included
        SceneClipPath GetClipPath(byte kind, byte option, double value, string text)
        {
            if ((kind & 64) != 0 && clipPaths.Count > 0)
                return clipPaths[option % clipPaths.Count];

            var clipPath = new SceneClipPath();
            clipPath.Content.Add(new SceneCircle(30, 30, 25));
            clipPath.Content.Add(new ScenePath(new PathBuilder().AddRectangle(40, 10, value, 40).AddRectangle(50, 20, 10, 10).Build()) { FillRule = (SceneFillRule)(option % 2), Transform = (option & 2) != 0 ? SceneTransform.Translate(value, 5) : null });
            if ((option & 4) != 0)
            {
                clipPath.Content.Add(new SceneText(10, 70, text, new SceneFont(20), SceneColor.Black) { Path = (option & 8) != 0 ? new PathBuilder().MoveTo(0, 70).LineTo(100, value).Build() : null });
            }

            if ((option & 16) != 0)
            {
                var group = clipPath.Content.Add(new SceneGroup { Transform = SceneTransform.Scale(0.5, value) });
                group.Add(new SceneRectangle(0, 0, 50, 50) { CornerRadius = value });
                group.Add(new SceneLine(0, 0, 50, 50));
                group.Add(new SceneUse(group));
                if (clipPaths.Count > 0)
                {
                    group.Add(new SceneRectangle(60, 0, 30, 30) { ClippingPath = clipPaths[^1], Transform = SceneTransform.Rotate(value) });
                }
            }

            if ((option & 32) != 0 && elements.Count > 0)
            {
                clipPath.Content.Add(new SceneUse(elements[option % elements.Count]));
            }

            clipPaths.Add(clipPath);
            if ((option & 64) != 0)
            {
                clipPath.ClippingPath = clipPaths[option % clipPaths.Count];
            }

            return clipPath;
        }

        // A filter graph whose image primitive draws an element of the scene (an ancestor of the filtered element, or the
        // content of a pattern) or a new one, which the SVG refers to
        SceneFilterGraph CreateFilterGraph(byte option, double value, SceneColor color)
        {
            SceneElement content = (option & 64) != 0 && elements.Count > 0 ? elements[option % elements.Count]
                : (option & 128) != 0 ? groups.ElementAt(option % groups.Count)
                : new SceneCircle(5, 5, 5) { Fill = color };
            return new SceneFilterGraph([new SceneImagePrimitive(content), new SceneMergePrimitive(SceneFilterInput.SourceGraphic, SceneFilterInput.Previous)])
            {
                Region = (option & 16) != 0 && double.IsFinite(value) ? new SceneBounds(value, 0, 50, 50) : null,
            };
        }

        // A marker of the pool, or a new one; the content of a new marker can be marked with the marker itself
        SceneMarker GetMarker(byte kind, byte option, double value, SceneColor color)
        {
            if ((kind & 32) != 0 && markers.Count > 0)
                return markers[option % markers.Count];

            var marker = new SceneMarker
            {
                RefX = value,
                RefY = option % 5,
                Orientation = (SceneMarkerOrientation)(option % 3),
                Angle = value,
                Units = (SceneMarkerUnits)(kind % 2),
            };
            marker.Content.Add(new ScenePath(new PathBuilder().AddPolygon((0, 0), (10, 5), (0, 10)).Build()) { Fill = color });
            if ((kind & 4) != 0)
            {
                marker.Content.Add(new SceneLine(0, 0, 5, 5) { Stroke = color, MarkerEnd = marker });
            }

            markers.Add(marker);
            return marker;
        }
    }
}
