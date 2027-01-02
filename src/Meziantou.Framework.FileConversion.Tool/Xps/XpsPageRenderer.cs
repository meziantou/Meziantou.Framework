using System.Runtime.CompilerServices;
using System.Xml;
using Meziantou.Framework.Pdf;

namespace Meziantou.Framework.FileConversionTool.Xps;

/// <summary>
/// Draws a fixed page (<c>.fpage</c>) on a PDF page: the <c>Glyphs</c> are text, and the <c>Path</c> elements are paths. The markup that
/// is not valid is ignored, as if it were missing.
/// </summary>
internal sealed class XpsPageRenderer(PdfDocument document, XpsResources resources, XpsNavigation navigation, string documentPartName, string pagePartName, CancellationToken cancellationToken)
{
    private const double PointsPerUnit = 72d / 96;

    private readonly XpsBrushes _brushes = new(document, resources);
    private readonly XpsText _text = new(resources);
    private PdfPage? _page;
    private XpsRect _pageRegion;

    /// <summary>Adds the page to the document.</summary>
    /// <exception cref="InvalidDataException">The part is not a fixed page, or its size is not valid.</exception>
    public void Render(XmlDocument content)
    {
        if (content.DocumentElement is not { LocalName: "FixedPage" } root || !XpsPackage.IsXpsNamespace(root.NamespaceURI))
            throw new InvalidDataException($"The part '{pagePartName}' is not a page");

        if (XpsElement.GetNumber(root, "Width") is not ({ } width and > 0) || XpsElement.GetNumber(root, "Height") is not ({ } height and > 0))
            throw new InvalidDataException($"The size of the page '{pagePartName}' is not valid");

        _page = document.Pages.Add(new PdfSize(width * PointsPerUnit, height * PointsPerUnit));
        navigation.AddPage(documentPartName, pagePartName, _page);
        var markup = new XpsMarkup(content, pagePartName, resources);
        _brushes.DrawVisual = (visual, target) => DrawElement(visual, markup, target);

        // The unit is 1/96 inch, and the y axis is downward
        var matrix = new PdfMatrix(PointsPerUnit, 0, 0, -PointsPerUnit, 0, height * PointsPerUnit);
        var builder = _page.CreateContentBuilder();
        builder.SaveGraphicsState().Transform(matrix);
        _pageRegion = XpsRect.FromSize(0, 0, width * PointsPerUnit, height * PointsPerUnit);
        var target = new XpsTarget(builder, matrix, _pageRegion, matrix);
        AddAnchor(root, _pageRegion);
        foreach (var child in XpsElement.Children(root))
        {
            DrawElement(child, markup, target);
        }

        builder.RestoreGraphicsState();
    }

    /// <summary>Draws an element and its children.</summary>
    /// <returns>The rectangle of the element in the page, or null when it is not visible or it is the content of a brush.</returns>
    private XpsRect? DrawElement(XmlElement element, XpsMarkup markup, XpsTarget parent)
    {
        RuntimeHelpers.EnsureSufficientExecutionStack();
        cancellationToken.ThrowIfCancellationRequested();
        if (element.LocalName is not ("Canvas" or "Path" or "Glyphs"))
            return null;

        var transform = markup.GetMatrix(element, "RenderTransform");
        if (parent.Transform(transform) is not { } target)
            return null;

        var opacity = Math.Clamp(XpsElement.GetNumber(element, "Opacity") ?? 1, 0, 1);
        var clip = markup.GetGeometry(element, "Clip");
        var mask = markup.GetProperty(element, "OpacityMask");
        var builder = target.Builder;
        builder.SaveGraphicsState();
        if (transform != PdfMatrix.Identity)
        {
            builder.Transform(transform);
        }

        if (clip is not null)
        {
            if (!clip.AppendFill(builder))
            {
                builder.Rectangle(0, 0, 0, 0);
            }

            builder.Clip(clip.FillRule).EndPath();
        }

        var bounds = element.LocalName switch
        {
            "Canvas" => DrawCanvas(element, markup, target, opacity, mask),
            "Path" => DrawPath(element, markup, target, opacity, mask),
            _ => DrawGlyphs(element, markup, target, opacity, mask),
        };
        builder.RestoreGraphicsState();

        if (bounds is { } value && target.PageMatrix is not null)
        {
            AddAnchor(element, value);
            if (XpsElement.GetAttribute(element, "FixedPage.NavigateUri") is { Length: > 0 } uri && value.Intersect(_pageRegion) is { Width: > 0, Height: > 0 } visible)
            {
                navigation.AddLink(_page!, documentPartName, pagePartName, visible, uri);
            }
        }

        return bounds;
    }

    private void AddAnchor(XmlElement element, XpsRect bounds)
    {
        if (XpsElement.GetAttribute(element, "Name") is { Length: > 0 } name)
        {
            // (Bottom: the y axis of the page is upward)
            navigation.AddAnchor(documentPartName, name, PdfDestination.Xyz(_page!, bounds.Left, bounds.Bottom));
        }
    }

    private XpsRect? DrawCanvas(XmlElement element, XpsMarkup markup, XpsTarget target, double opacity, XpsProperty? mask)
    {
        XpsRect? bounds = null;
        DrawGroup(markup, target, opacity, mask, target.GetVisibleBounds(), content =>
        {
            foreach (var child in XpsElement.Children(element))
            {
                if (DrawElement(child, markup, content) is { } childBounds)
                {
                    bounds = bounds?.Union(childBounds) ?? childBounds;
                }
            }
        });

        return bounds;
    }

    private XpsRect? DrawPath(XmlElement element, XpsMarkup markup, XpsTarget target, double opacity, XpsProperty? mask)
    {
        if (markup.GetGeometry(element, "Data") is not { } geometry || geometry.GetBounds() is not { } bounds)
            return null;

        var visibleBounds = target.GetVisibleBounds();
        var thickness = Math.Abs(XpsElement.GetNumber(element, "StrokeThickness") ?? 1);
        var miterLimit = Math.Max(1, XpsElement.GetNumber(element, "StrokeMiterLimit") ?? 10);
        var stroke = thickness > 0 ? markup.GetProperty(element, "Stroke") : null;
        var fill = markup.GetProperty(element, "Fill");

        // The joins and the square caps go out of the geometry
        var paintedBounds = stroke is null ? bounds : bounds.Inflate(thickness * Math.Max(miterLimit, 2) / 2);
        if (visibleBounds.Intersect(paintedBounds) is { } painted)
        {
            // The opacity of an element with one paint is the one of the paint
            var isSinglePaint = (fill is null || stroke is null) && mask is null;
            DrawGroup(markup, target, isSinglePaint ? 1 : opacity, mask, painted, content =>
            {
                var alpha = isSinglePaint ? opacity : 1;
                var isImage = fill is not null && _brushes.TryDrawTile(fill, markup, content, geometry, painted, alpha);
                var fillPaint = fill is null || isImage ? null : _brushes.CreatePaint(fill, markup, content, painted);
                var strokePaint = stroke is null ? null : _brushes.CreatePaint(stroke, markup, content, painted);
                if (strokePaint is not null)
                {
                    content.Builder.SaveGraphicsState();
                    SetStrokeStyle(element, content.Builder, thickness, miterLimit);
                }

                if (fillPaint is { Mask: null } && strokePaint is { Mask: null, Alpha: 1 } && alpha is 1 && geometry.IsUniform)
                {
                    SetAlpha(content.Builder, fillPaint, strokePaint, alpha);
                    fillPaint.SetFill(content.Builder);
                    strokePaint.SetStroke(content.Builder);
                    if (geometry.AppendFill(content.Builder))
                    {
                        content.Builder.FillAndStroke(geometry.FillRule);
                    }
                }
                else
                {
                    if (fillPaint is not null && fillPaint.Alpha * alpha > 0)
                    {
                        content.Builder.SaveGraphicsState();
                        SetAlpha(content.Builder, fillPaint, stroke: null, alpha);
                        fillPaint.SetFill(content.Builder);
                        if (geometry.AppendFill(content.Builder))
                        {
                            content.Builder.Fill(geometry.FillRule);
                        }

                        content.Builder.RestoreGraphicsState();
                    }

                    if (strokePaint is not null && strokePaint.Alpha * alpha > 0)
                    {
                        SetAlpha(content.Builder, fill: null, strokePaint, alpha);
                        strokePaint.SetStroke(content.Builder);
                        if (geometry.AppendStroke(content.Builder))
                        {
                            content.Builder.Stroke();
                        }
                    }
                }

                if (strokePaint is not null)
                {
                    content.Builder.RestoreGraphicsState();
                }
            });
        }

        return target.PageMatrix is { } pageMatrix ? bounds.Transform(pageMatrix) : null;
    }

    private XpsRect? DrawGlyphs(XmlElement element, XpsMarkup markup, XpsTarget target, double opacity, XpsProperty? mask)
    {
        if (markup.GetProperty(element, "Fill") is not { } fill || _text.CreateRun(element, markup.GetPartName(element)) is not { } run)
            return null;

        var bounds = run.GetBounds();
        if (target.GetVisibleBounds().Intersect(bounds) is { } painted)
        {
            // The stroke that makes the glyphs bold is over their fill
            var isSinglePaint = !run.IsBold && mask is null;
            DrawGroup(markup, target, isSinglePaint ? 1 : opacity, mask, painted, content =>
            {
                var alpha = isSinglePaint ? opacity : 1;
                if (_brushes.CreatePaint(fill, markup, content, painted) is not { } paint || paint.Alpha * alpha is 0)
                    return;

                if (run.IsBold && paint.Alpha * alpha < 1)
                {
                    // A group gives the same opacity to the fill and to the stroke
                    DrawWithState(content, new PdfExtGState { FillAlpha = paint.Alpha * alpha, StrokeAlpha = paint.Alpha * alpha }, painted, group =>
                    {
                        if (_brushes.CreatePaint(fill, markup, group, painted) is { } opaquePaint)
                        {
                            DrawRun(group, run, opaquePaint, alpha: 1 / opaquePaint.Alpha);
                        }
                    });
                }
                else
                {
                    DrawRun(content, run, paint, alpha);
                }
            });
        }

        return target.PageMatrix is { } pageMatrix ? bounds.Transform(pageMatrix) : null;
    }

    private void DrawRun(XpsTarget target, XpsGlyphRun run, XpsPaint paint, double alpha)
    {
        SetAlpha(target.Builder, paint, paint, alpha);
        paint.SetFill(target.Builder);
        if (run.IsBold)
        {
            paint.SetStroke(target.Builder);
        }

        run.Draw(target.Builder);
    }

    /// <summary>Draws what has an opacity or a mask as a whole in a transparency group, or directly when it has none.</summary>
    private void DrawGroup(XpsMarkup markup, XpsTarget target, double opacity, XpsProperty? mask, XpsRect bounds, Action<XpsTarget> draw)
    {
        if (opacity is 1 && mask is null)
        {
            draw(target);
            return;
        }

        PdfSoftMask? softMask = null;
        if (mask is not null)
        {
            // A mask that cannot be read hides nothing
            softMask = _brushes.CreateOpacityMask(mask, markup, bounds, out var maskOpacity);
            opacity *= maskOpacity;
        }

        DrawWithState(target, new PdfExtGState { FillAlpha = opacity, StrokeAlpha = opacity, SoftMask = softMask }, bounds, draw);
    }

    private void DrawWithState(XpsTarget target, PdfExtGState state, XpsRect bounds, Action<XpsTarget> draw)
    {
        var form = document.CreateForm(bounds.ToPdfRectangle(), matrix: null, new PdfTransparencyGroup { ColorSpace = PdfDeviceColorSpace.Rgb, Isolated = true });
        draw(new XpsTarget(form.CreateContentBuilder(), PdfMatrix.Identity, bounds, target.PageMatrix));
        target.Builder.SaveGraphicsState().SetGraphicsState(state).DrawForm(form).RestoreGraphicsState();
    }

    private void SetAlpha(PdfContentBuilder builder, XpsPaint? fill, XpsPaint? stroke, double alpha)
    {
        var fillAlpha = Math.Clamp((fill?.Alpha ?? 1) * alpha, 0, 1);
        var strokeAlpha = Math.Clamp((stroke?.Alpha ?? 1) * alpha, 0, 1);
        if ((fill ?? stroke)?.Mask is { } mask)
        {
            builder.SetGraphicsState(new PdfExtGState { FillAlpha = fillAlpha, StrokeAlpha = strokeAlpha, SoftMask = mask });
        }
        else if (fillAlpha < 1 || strokeAlpha < 1)
        {
            builder.SetGraphicsState(resources.GetAlphaState(fillAlpha, strokeAlpha));
        }
    }

    private static void SetStrokeStyle(XmlElement element, PdfContentBuilder builder, double thickness, double miterLimit)
    {
        builder.SetLineWidth(thickness);
        var dashes = XpsElement.GetAttribute(element, "StrokeDashArray") is { } value ? XpsValues.ParseNumbers(value) ?? [] : [];

        // The lengths are multiples of the thickness
        var total = 0d;
        for (var i = 0; i < dashes.Length; i++)
        {
            dashes[i] = Math.Max(0, dashes[i]) * thickness;
            total += dashes[i];
        }

        var hasDashes = total > 0;
        if (hasDashes)
        {
            // The pattern of an odd number of lengths is drawn twice before it repeats. The phase cannot be negative
            var period = dashes.Length % 2 is 0 ? total : 2 * total;
            var phase = (XpsElement.GetNumber(element, "StrokeDashOffset") ?? 0) * thickness % period;
            builder.SetDashPattern(dashes, phase < 0 ? phase + period : phase);
        }

        // A PDF line has the same cap at its start, at its end and at its dashes
        var cap = XpsElement.GetAttribute(element, hasDashes ? "StrokeDashCap" : "StrokeStartLineCap");
        if (!hasDashes && cap is null or "Flat")
        {
            cap = XpsElement.GetAttribute(element, "StrokeEndLineCap");
        }

        builder.SetLineCap(cap switch
        {
            "Square" => PdfLineCap.ProjectingSquare,
            "Round" or "Triangle" => PdfLineCap.Round,
            _ => PdfLineCap.Butt,
        });
        builder.SetLineJoin(XpsElement.GetAttribute(element, "StrokeLineJoin") switch
        {
            "Bevel" => PdfLineJoin.Bevel,
            "Round" => PdfLineJoin.Round,
            _ => PdfLineJoin.Miter,
        });
        builder.SetMiterLimit(miterLimit);
    }
}
