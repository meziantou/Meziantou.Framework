using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of HTML-in-canvas (https://github.com/WICG/html-in-canvas): the input is the contents of a canvas whose content is
/// drawable. A rendering update records the snapshots of its drawable elements, then each one is drawn into the canvas: the
/// display lists must be balanced, the default sizes finite and positive, and the canvas transform set by
/// <c>drawElementImage()</c> must map the element to where it was drawn (also in its geometry).
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    /// <summary>The maximum number of drawable elements that the target draws.</summary>
    private const int CanvasDrawablesMaxElements = 16;

    private static string[] CanvasDrawablesTokens =>
    [
        " drawable", " content=drawable", "<canvas", "</canvas>", "<div", "<span", "<img", "<svg", "<dialog open>", " style=\"", "\">",
        "display: contents", "display: none", "position: fixed", "position: absolute", "transform: rotate(45deg)", "zoom: 2",
        "filter: blur(2px)", "opacity: 0.5", "overflow: scroll", "width: 10px", "height: 10px", "float: left", "column-count: 2",
    ];

    /// <summary>Draws the drawable elements of a canvas whose contents are the input, and checks their sizes and their geometries.</summary>
    public static void CanvasDrawElements(string input)
    {
        using var context = new BrowsingContext(new BrowsingContextOptions
        {
            RenderingBackend = new CheckingRenderingBackend(),
            ScriptingEnabled = true,
            TimeProvider = FrozenTimeProvider.Instance,
        });

        // The canvas is 128x96 CSS pixels, its bitmap 64x48 pixels: an element image is drawn at half its CSS size
        var document = context.Navigate("https://example.com/", _ => "<body style='margin: 0'><canvas content=drawable width=64 height=48 style='display: block; width: 128px; height: 96px'>" + input + "</canvas>");
        if (document.QuerySelector("canvas") is not HtmlCanvasElement canvas || canvas.GetContext("2d") is not CanvasRenderingContext2D context2D)
            return;

        document.RunCanvasPaintSteps();

        // The geometry of the elements is compared with the drawing when nothing transforms or zooms the canvas: the input can style it
        var hasTransformedAncestor = false;
        for (Element? ancestor = canvas; ancestor is not null; ancestor = ancestor.ParentElement)
        {
            var ancestorStyle = document.DefaultView!.GetComputedStyle(ancestor);
            hasTransformedAncestor |= IsTransformed(ancestorStyle) || ancestorStyle.GetPropertyValue("zoom") != "1";
        }

        // The bitmap is drawn in the content box of the canvas, wherever the input moves or resizes it (margins, borders,
        // paddings, sizes): one pixel of the bitmap is scaleX x scaleY CSS pixels, unless object-fit does not stretch it
        var canvasStyle = document.DefaultView!.GetComputedStyle(canvas);
        var canvasRect = canvas.GetBoundingClientRect();
        var contentLeft = canvasRect.Left + canvas.ClientLeft + GetPixels(canvasStyle, "padding-left");
        var contentTop = canvasRect.Top + canvas.ClientTop + GetPixels(canvasStyle, "padding-top");
        var scaleX = (canvas.ClientWidth - GetPixels(canvasStyle, "padding-left") - GetPixels(canvasStyle, "padding-right")) / 64.0;
        var scaleY = (canvas.ClientHeight - GetPixels(canvasStyle, "padding-top") - GetPixels(canvasStyle, "padding-bottom")) / 48.0;
        var checksGeometry = !hasTransformedAncestor && double.IsFinite(contentLeft) && double.IsFinite(contentTop) && double.IsFinite(scaleX) && double.IsFinite(scaleY) && canvasStyle.GetPropertyValue("object-fit") == "fill" && canvas.ClientWidth == canvasRect.Width - (2 * canvas.ClientLeft) && canvas.ClientHeight == canvasRect.Height - (2 * canvas.ClientTop);

        var offset = 0;
        foreach (var element in canvas.QuerySelectorAll("[drawable]").OfType<Element>().Take(CanvasDrawablesMaxElements))
        {
            ElementImageDefaultSize size;
            try
            {
                size = canvas.GetElementImageDefaultSize(element);
            }
            catch (DomException exception) when (exception.Name == "InvalidStateError")
            {
                // Not a drawable element of the canvas, or not rendered: it cannot be drawn either
                var drawn = true;
                try
                {
                    context2D.DrawElementImage(element, 0, 0);
                }
                catch (DomException drawException) when (drawException.Name == "InvalidStateError")
                {
                    drawn = false;
                }

                FuzzAssert.False(drawn, "an element without default size cannot be drawn");
                continue;
            }

            FuzzAssert.True(double.IsFinite(size.Width) && double.IsFinite(size.Height) && size.Width >= 0 && size.Height >= 0, $"the default size {size.Width}x{size.Height} is finite and positive");

            // (as drawImage(), an image of zero width or height draws nothing: the geometry is not updated either)
            if (size.Width == 0 || size.Height == 0)
                continue;

            // drawElementImage() sets the canvas transform to where the element is drawn (in the CSS pixels of the element: a zoomed
            // element has a scaled transform), so its geometry is where it is drawn
            offset = (offset + 7) % 32;
            context2D.ResetTransform();
            context2D.DrawElementImage(element, offset, offset + 1);
            var transform = canvas.GetElementTransform(element);
            FuzzAssert.True(transform.Is2D && transform.B == 0 && transform.C == 0, "the canvas transform of an element drawn without rotation is a 2D scale and translation");

            // The client rects of an inline box split around block-level boxes include the blocks split out of it, which the
            // snapshot does not cover (and a drawable block is placed by its own canvas transform): its geometry is not checked
            var style = document.DefaultView!.GetComputedStyle(element);
            var box = document.GetLayoutEngine().BoxTree?.GetPrincipalBox(element) as ContainerBox;
            var isSplitInline = box?.Continuation is not null;

            // The layout is not clamped as in the browsers (about 3.3e7 px): far from the origin of the element (e.g. the lines of
            // an inline box with a line height of 1e20 px), the doubles cannot represent the size of a client rect, which rounds to
            // an empty rect that its bounding rect ignores. The geometry is checked while it is precise to 0.01 px.
            // The client rects are relative to the canvas: the element can be far from the origin of the layout, where its snapshot and
            // its lines are measured (e.g. below a line with a line height of 1e16 px).
            var isPrecise = box is not null && CanvasDrawables.GetBounds(box) is var bounds &&
                Math.Abs(bounds.Left) < 1e12 && Math.Abs(bounds.Right) < 1e12 && Math.Abs(bounds.Top) < 1e12 && Math.Abs(bounds.Bottom) < 1e12;
            if (!IsTransformed(style) && checksGeometry && !isSplitInline && isPrecise)
            {
                var rect = element.GetBoundingClientRect();
                var (x, y) = (contentLeft + (scaleX * offset), contentTop + (scaleY * (offset + 1)));
                FuzzAssert.True(Math.Abs(rect.Left - x) < 0.01 && Math.Abs(rect.Top - y) < 0.01, $"the element is at ({rect.Left}, {rect.Top}) instead of where it is drawn ({x}, {y})");
                FuzzAssert.True(Math.Abs(rect.Width - (scaleX * size.Width)) < 0.01 && Math.Abs(rect.Height - (scaleY * size.Height)) < 0.01, $"the element is {rect.Width}x{rect.Height} instead of the size it is drawn at ({scaleX * size.Width}x{scaleY * size.Height})");
            }

            canvas.ClearElementGeometry(element);
            FuzzAssert.True(canvas.GetElementTransform(element).IsIdentity, "clearElementGeometry() resets the canvas transform");
        }

        // The pixels are read: the display lists of the canvas are rasterized (and checked by the backend)
        _ = context2D.GetImageData(0, 0, 1, 1);
    }

    /// <summary>Returns a computed length in pixels, or NaN when it is not resolved (a percentage of an element without box).</summary>
    private static double GetPixels(Css.Om.CssStyleDeclaration style, string property)
    {
        var value = style.GetPropertyValue(property).AsSpan();
        return value.EndsWith("px") && double.TryParse(value[..^2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var result) ? result : double.NaN;
    }

    private static bool IsTransformed(Css.Om.CssStyleDeclaration style)
        => style.GetPropertyValue("transform") != "none" || style.GetPropertyValue("translate") != "none" || style.GetPropertyValue("rotate") != "none"
            || style.GetPropertyValue("scale") != "none" || style.GetPropertyValue("offset-path") != "none";
}
