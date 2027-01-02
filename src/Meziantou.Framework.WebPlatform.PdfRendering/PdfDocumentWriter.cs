using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Meziantou.Framework.Fonts;
using Meziantou.Framework.Pdf;
using Meziantou.Framework.WebPlatform.Css.Fonts;
using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Imaging;
using Meziantou.Framework.WebPlatform.Rendering;
using Meziantou.Framework.WebPlatform.Scripting;
using ImageConfiguration = Meziantou.Framework.Imaging.ImageConfiguration;
using ImageResourceLimits = Meziantou.Framework.Imaging.ImageResourceLimits;
using ImagingImage = Meziantou.Framework.Imaging.Image;
using Rgba32 = Meziantou.Framework.Imaging.Rgba32;

namespace Meziantou.Framework.WebPlatform.PdfRendering;

/// <summary>Writes the printed pages of a document into a PDF document: the pages, the metadata, the structure, the links and the outline.</summary>
internal sealed class PdfDocumentWriter
{
    private readonly Dictionary<(FontFile File, int FaceIndex, string Instance), PdfFont?> _fonts = [];

    /// <summary>The faces of the instances of the variable fonts: each run has the values of its axes, and a new instance of a font reads its tables again.</summary>
    private readonly Dictionary<FontInstanceKey, FontFace?> _instances = [];

    // The font of the last run: most runs have the font of the one before them
    private (FontFile? File, int FaceIndex, FontFace? Face, PdfFont? Font) _lastFont;
    private readonly Dictionary<(PdfFont Font, int Glyph), bool> _colorGlyphs = [];
    private readonly Dictionary<(PdfFont Font, int Glyph), string> _colorGlyphTexts = [];
    private readonly Dictionary<ImageKey, PdfImage?> _images = [];
    private readonly Dictionary<(double Alpha, PdfBlendMode BlendMode), PdfExtGState> _graphicsStates = [];
    private RenderingBackend? _rasterizationBackend;

    public PdfDocumentWriter(Document document, PdfPrintOptions options, bool hasAllPages)
    {
        Document = document;
        Options = options;
        var tagged = options.Tagged || options.PdfUAConformance != PdfUAConformance.None || options.PdfAConformance is PdfAConformance.PdfA1A or PdfAConformance.PdfA2A or PdfAConformance.PdfA3A;
        Structure = new PdfDocumentStructure(document, tagged, hasAllPages);
    }

    public Document Document { get; }

    public PdfPrintOptions Options { get; }

    public PdfDocument Pdf { get; } = new();

    public PdfDocumentStructure Structure { get; }

    /// <summary>The backend whose surfaces rasterize what PDF cannot draw: the one of the browsing context, else a backend of Meziantou.Framework.WebPlatform.Imaging.</summary>
    public RenderingBackend RasterizationBackend => Document.BrowsingContext?.Options.RenderingBackend ?? (_rasterizationBackend ??= new ImagingRenderingBackend());

    /// <summary>The images of the items that PDF cannot draw (null when they are transparent), for the ones that are drawn again on the same page or on another one.</summary>
    public Dictionary<RasterizedItems, RasterizedImage?> RasterizedImages { get; } = [];

    /// <summary>The functions of the gradients, shared by the content of the document.</summary>
    public GradientFunctionCache GradientFunctions { get; } = new();

    /// <summary>The check of the cancellation of the printing, called for each item, or null.</summary>
    public Action? InterruptCheck { get; } = RunningScript.InterruptCheck;

    public PdfDocument Write(IReadOnlyList<PrintedPage> pages)
    {
        WriteMetadata();
        for (var i = 0; i < pages.Count; i++)
        {
            Measure(i, pages[i].DisplayList, pages[i].Size);
        }

        Structure.BuildTree(Pdf);

        var pdfPages = new List<(PdfPage Page, PhysicalSize Size)>(pages.Count);
        foreach (var page in pages)
        {
            Structure.PageIndex = pdfPages.Count;
            var size = page.Size;
            var pdfPage = Pdf.Pages.Add(new PdfSize(size.Width * PdfGeometry.PointsPerPixel, size.Height * PdfGeometry.PointsPerPixel));
            pdfPages.Add((pdfPage, size));

            var pageMatrix = PdfGeometry.GetPageMatrix(size.Height);
            var builder = pdfPage.CreateContentBuilder();
            builder.Transform(PdfGeometry.ToPdf(pageMatrix));
            var state = new WriterState(pageMatrix, DisplayMatrix.Identity, pageMatrix, new PhysicalRect(0, 0, size.Width, size.Height));
            new DisplayListPdfWriter(this, builder, state, Structure.IsTagged ? pdfPage : null).Write(page.DisplayList);
        }

        if (Options.IncludeLinks)
        {
            Structure.AddLinks(pdfPages);
        }

        Structure.SortTree();

        if (Options.IncludeOutlines)
        {
            Structure.AddOutlines(Pdf, pdfPages);
        }

        if (Options.AnchorCallback is { } anchorCallback)
        {
            Structure.ReportAnchors(anchorCallback, pdfPages);
        }

        return Pdf;
    }

    private void WriteMetadata()
    {
        Pdf.PdfUAConformance = Options.PdfUAConformance;
        Pdf.PdfAConformance = Options.PdfAConformance;

        var title = Options.Title ?? Document.Title;
        if (!string.IsNullOrWhiteSpace(title))
        {
            Pdf.Information.Title = title.Trim();
        }

        if (Document.DocumentElement?.GetAttribute("lang") is { Length: > 0 } language)
        {
            Pdf.Language = language;
        }

        Pdf.Information.Author = GetMetadata("author");
        Pdf.Information.Subject = GetMetadata("description");
        Pdf.Information.Keywords = GetMetadata("keywords");

        string? GetMetadata(string name)
        {
            foreach (var meta in Document.GetElementsByTagName("meta"))
            {
                if (string.Equals(meta.GetAttribute("name"), name, StringComparison.OrdinalIgnoreCase) && meta.GetAttribute("content") is { Length: > 0 } content && !string.IsNullOrWhiteSpace(content))
                    return content.Trim();
            }

            return null;
        }
    }

    /// <summary>Records where the items of a page paint the elements of the document (the first pass, before the structure tree is built).</summary>
    private void Measure(int pageIndex, DisplayList displayList, PhysicalSize size)
    {
        var saved = new Stack<(DisplayMatrix Matrix, PhysicalRect Clip, Node? ImageSource, bool IsMask)>();
        var (matrix, clip, imageSource, isMask) = (DisplayMatrix.Identity, new PhysicalRect(0, 0, size.Width, size.Height), (Node?)null, false);
        foreach (var item in displayList.Items)
        {
            switch (item)
            {
                case SaveItem save:
                    saved.Push((matrix, clip, imageSource, isMask));
                    imageSource = Structure.GetImageSource(save, imageSource);
                    break;

                case SaveLayerItem layer:
                    saved.Push((matrix, clip, imageSource, isMask));
                    isMask |= PdfGeometry.IsMask(layer.BlendMode);
                    break;

                case RestoreItem:
                    if (saved.Count > 0)
                    {
                        (matrix, clip, imageSource, isMask) = saved.Pop();
                    }

                    break;

                case TransformItem transform:
                    matrix = matrix.PreConcat(transform.Matrix);
                    break;

                case ClipRectItem clipRect:
                    clip = PdfGeometry.Intersect(clip, PdfGeometry.Transform(matrix, clipRect.Rect));
                    break;

                case ClipRoundedRectItem clipRect:
                    clip = PdfGeometry.Intersect(clip, PdfGeometry.Transform(matrix, clipRect.Rect.Rect));
                    break;

                case ClipPathItem clipPath:
                    clip = PdfGeometry.Intersect(clip, PdfGeometry.Transform(matrix, clipPath.Path.GetBounds()));
                    break;

                default:
                    if (!isMask)
                    {
                        Structure.Record(pageIndex, item, imageSource, PdfGeometry.GetBounds(item) is { } bounds ? PdfGeometry.Transform(matrix, bounds) : null, clip);
                    }

                    break;
            }
        }
    }

    /// <summary>Returns the face of a font, or null when it cannot be drawn.</summary>
    public FontFace? GetFace(DisplayFont font)
    {
        if (!(font.Size > 0) || !double.IsFinite(font.Size) || font.File.Faces is not { } faces || (uint)font.FaceIndex >= (uint)faces.Count)
            return null;

        var openTypeFont = faces[font.FaceIndex];
        if (font.Variations.Length == 0 || !openTypeFont.Variations.IsVariable)
            return openTypeFont.Face;

        var key = new FontInstanceKey(font.File, font.FaceIndex, font.Variations);
        if (!_instances.TryGetValue(key, out var face))
        {
            try
            {
                face = openTypeFont.Variations.CreateInstance(font.Variations).Face;
            }
            catch (FontException)
            {
                face = null;
            }

            _instances.Add(key, face);
        }

        return face;
    }

    /// <summary>Returns the font of a face of a font file, or of an instance of it, or null when it cannot be embedded.</summary>
    public PdfFont? GetFont(FontFile file, int faceIndex, FontFace face)
    {
        if (_lastFont.Face == face && _lastFont.File == file && _lastFont.FaceIndex == faceIndex)
            return _lastFont.Font;

        var font = FindFont(file, faceIndex, face);
        _lastFont = (file, faceIndex, face, font);
        return font;
    }

    private PdfFont? FindFont(FontFile file, int faceIndex, FontFace face)
    {
        // Different values of the axes can give the same instance: the instance is known by its coordinates
        var key = (file, faceIndex, face.Instance is { } instance ? string.Join(",", instance.UserCoordinates.ToArray().Select(value => value.ToString(CultureInfo.InvariantCulture))) : "");
        if (!_fonts.TryGetValue(key, out var font))
        {
            try
            {
                font = PdfFont.FromFace(face, new PdfFontOptions { IgnoreEmbeddingRestrictions = Options.IgnoreFontEmbeddingRestrictions });
            }
            catch (UnsupportedPdfFeatureException)
            {
                font = null;
            }

            _fonts.Add(key, font);
        }

        return font;
    }

    /// <summary>Returns whether a glyph shows the same text as the other times the document shows it: a font gives one text to each glyph.</summary>
    public bool HasSameText(PdfFont font, int glyph, string text)
        => _colorGlyphTexts.TryAdd((font, glyph), text) || string.Equals(_colorGlyphTexts[(font, glyph)], text, StringComparison.Ordinal);

    /// <summary>
    /// Returns whether a font shows a glyph as the rendering backends draw it: an outline, or a color glyph that PDF does not
    /// approximate. The others are the glyphs of the SVG table, the ones that are malformed, the images that are the coverage
    /// of the color of the text, the gradients that no shading of PDF draws (they are sampled) or that have the color of the
    /// text, and the layers that are added.
    /// </summary>
    public bool IsShownWithItsColors(PdfFont font, FontFace face, int glyph)
    {
        if (!_colorGlyphs.TryGetValue((font, glyph), out var result))
        {
            try
            {
                result = Compute();
            }
            catch (FontException)
            {
                result = false;
            }

            _colorGlyphs.Add((font, glyph), result);
        }

        return result;

        bool Compute()
        {
            if (!face.IsColorGlyph(glyph))
                return !face.TryGetSvgGlyph(glyph, out _) && (!face.HasBitmapGlyphs || !face.TryGetBitmapGlyph(glyph, double.MaxValue, out var bitmap) || bitmap.Format is not BitmapGlyphFormat.Mask);

            using var scratch = new GlyphScratch(face.Data.Environment.CreateAllocator("PdfRendering"));
            var budget = new GlyphBudget(face.Data.Limits);
            if (face.BuildColorGlyph(glyph, palette: 0, scratch, ref budget) is not { } colorGlyph)
                return true;

            foreach (var op in colorGlyph.Ops)
            {
                if (op.Kind is ColorOpKind.PopLayer && (ColorCompositeMode)op.Paint is ColorCompositeMode.Plus)
                    return false;
            }

            foreach (var paint in colorGlyph.Paints)
            {
                if (paint.Kind is ColorPaintKind.Solid)
                {
                    // Some readers ignore the opacity of the parts of a Type 3 glyph that have the color of the text
                    if (colorGlyph.Stops[paint.FirstStop] is { IsForeground: true, Alpha: < 1 })
                        return false;

                    continue;
                }

                if (paint.Kind is not (ColorPaintKind.Linear or ColorPaintKind.Radial) || paint.Extend != 0)
                    return false;

                foreach (var stop in colorGlyph.Stops.Slice(paint.FirstStop, paint.StopCount))
                {
                    if (stop.IsForeground)
                        return false;
                }
            }

            return true;
        }
    }

    /// <summary>
    /// Returns the PDF image of an image, or null when it cannot be decoded: a JPEG image is embedded as it is, the other
    /// images are decoded by the rendering backend of the browsing context.
    /// </summary>
    public PdfImage? GetImage(PaintImage image)
    {
        var key = new ImageKey(image);
        if (_images.TryGetValue(key, out var result))
            return result;

        if (image.MimeType is "image/jpeg" && image.Orientation == ExifOrientation.TopLeft && image.Frame == 0 && !image.Data.IsEmpty)
        {
            try
            {
                result = PdfImage.FromJpeg(image.Data.Span);
            }
            catch (Exception ex) when (ex is PdfException or ArgumentException)
            {
                result = null;
            }
        }

        if (result is null && Document.BrowsingContext?.Options.RenderingBackend is { } backend && image.GetDecodedImage(backend) is { Width: > 0, Height: > 0 } decoded)
        {
            try
            {
                var pixels = new byte[checked(decoded.Width * decoded.Height * 4)];
                decoded.ReadPixels(pixels);
                result = CreateImage(pixels, decoded.Width, decoded.Height, decoded.Width * 4, image.Data);
            }
            catch (Exception ex) when (ex is OutOfMemoryException or OverflowException)
            {
                // The image needs too much memory: it is not drawn, as an image that cannot be decoded
                result = null;
            }

            image.ReleaseDecodedImage();
        }

        _images.Add(key, result);
        return result;
    }

    /// <summary>Creates the PDF image of pixels (RGBA, not premultiplied) of the rendering backend, whose limits are the ones that apply to them. The encoded image they come from, if any, can have compressed data that the document stores as it is.</summary>
    public static PdfImage CreateImage(Memory<byte> pixels, int width, int height, int stride, ReadOnlyMemory<byte> source = default)
    {
        // The default limits of an image are lower than the ones of the images and of the surfaces of the backend
        var configuration = new ImageConfiguration
        {
            Limits = new ImageResourceLimits { MaxWidth = width, MaxHeight = height, MaxFramePixels = (long)width * height },
        };
        using var bitmap = ImagingImage.WrapMemory<Rgba32>(pixels, width, height, stride, configuration: configuration);
        return PdfImage.FromImage(bitmap, source);
    }

    /// <summary>Returns the graphics state of an opacity and a blend mode (shared by the content of the document).</summary>
    public PdfExtGState GetGraphicsState(double alpha, PdfBlendMode blendMode)
    {
        if (!_graphicsStates.TryGetValue((alpha, blendMode), out var state))
        {
            state = new PdfExtGState
            {
                FillAlpha = alpha < 1 ? alpha : null,
                StrokeAlpha = alpha < 1 ? alpha : null,
                BlendMode = blendMode != PdfBlendMode.Normal ? blendMode : null,
            };
            _graphicsStates.Add((alpha, blendMode), state);
        }

        return state;
    }

    /// <summary>
    /// The identity of an image in the PDF document. The elements that show the same resource have their own instances of its
    /// image: they are the same image when they have the same URL and the same encoded bytes. A bitmap (the snapshot of a
    /// canvas, the frame of a video) has no encoded bytes, and its URL does not identify its pixels: it is only itself.
    /// </summary>
    private readonly struct ImageKey(PaintImage image) : IEquatable<ImageKey>
    {
        private readonly PaintImage _image = image;

        public bool Equals(ImageKey other)
        {
            if (ReferenceEquals(_image, other._image))
                return true;

            var data = _image.Data;
            var otherData = other._image.Data;
            return !data.IsEmpty
                && _image.Orientation == other._image.Orientation
                && _image.Frame == other._image.Frame
                && _image.Url == other._image.Url
                && (data.Equals(otherData) || data.Span.SequenceEqual(otherData.Span));
        }

        public override bool Equals([NotNullWhen(true)] object? obj) => obj is ImageKey other && Equals(other);

        public override int GetHashCode()
            => _image.Data.IsEmpty ? RuntimeHelpers.GetHashCode(_image) : HashCode.Combine(_image.Url, _image.Orientation, _image.Frame, _image.Data.Length);
    }

    /// <summary>The values of the axes of a variable font.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly struct FontInstanceKey(FontFile file, int faceIndex, FontVariationSetting[] variations) : IEquatable<FontInstanceKey>
    {
        private readonly FontFile _file = file;
        private readonly int _faceIndex = faceIndex;
        private readonly FontVariationSetting[] _variations = variations;

        // (the runs of a text share the array of their font)
        public bool Equals(FontInstanceKey other) => _file == other._file && _faceIndex == other._faceIndex && (_variations == other._variations || _variations.AsSpan().SequenceEqual(other._variations));

        public override bool Equals([NotNullWhen(true)] object? obj) => obj is FontInstanceKey other && Equals(other);

        public override int GetHashCode()
        {
            var hash = new HashCode();
            hash.Add(_file);
            hash.Add(_faceIndex);
            foreach (var variation in _variations)
            {
                hash.Add(variation);
            }

            return hash.ToHashCode();
        }
    }
}
