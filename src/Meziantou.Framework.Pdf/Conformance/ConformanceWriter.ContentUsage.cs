using Meziantou.Framework.Pdf.Content;
using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Text;

namespace Meziantou.Framework.Pdf.Conformance;

/// <content>What the checks of PDF/A need from the content streams, which are read once for all the checks.</content>
internal static partial class ConformanceWriter
{
    /// <summary>
    /// The device color spaces and the inline images that the content of a document uses: the content streams of the
    /// pages, forms, patterns, soft masks, Type 3 glyphs and annotation appearances are read for the operators that select
    /// a color space. The default color spaces are looked up when the usages are checked, so that the usages stay valid
    /// when the conversion adds a default color space; any other change of the content needs to read it again.
    /// </summary>
    private sealed class ContentUsage
    {
        private readonly List<ColorUsage> _colors = [];
        private readonly HashSet<ColorUsage> _uniqueColors = [];

        // The streams that were read, with their inline images when they may have forbidden ones
        private readonly Dictionary<PdfStream, InlineImageUsage> _inlineImages = new(ReferenceEqualityComparer.Instance);

        // The resources a content uses give the default color spaces: a form without resources is read with those of each
        // content that paints it. The glyphs of a Type 3 font are visited once too, not for each operator that selects the font
        private readonly HashSet<(PdfObject Content, PdfDictionary? Resources)> _visited = [];

        private ContentUsage()
        {
        }

        public static ContentUsage Read(PdfDocument document)
        {
            var result = new ContentUsage();
            var pageNumber = 0;
            foreach (var page in document.Pages)
            {
                pageNumber++;
                var scope = new ContentScope(page.Resources, $"page {pageNumber}");
                if (page.Dictionary.Get<PdfDictionary>(PdfNames.Group) is { } group)
                {
                    result.UseColorSpace(group[PdfNames.CS], scope, depth: 0);
                }

                foreach (var content in page.GetContentStreams())
                {
                    result.ReadContent(content, scope, depth: 0);
                }

                foreach (var annotation in page.Annotations)
                {
                    // The appearances do not use the resources of the page
                    var annotationScope = new ContentScope(Resources: null, $"the {annotation.Subtype} annotation of page {pageNumber}");
                    foreach (var appearance in GetAppearanceStreams(annotation))
                    {
                        result.UseForm(appearance, annotationScope, depth: 0);
                    }
                }
            }

            return result;
        }

        /// <summary>Gets a value indicating whether the document paints with a device color space that no default color space replaces.</summary>
        public bool UsesDeviceColorSpace(DeviceColorSpace colorSpace) => _colors.Exists(usage => usage.ColorSpace == colorSpace && !usage.IsReplaced);

        /// <summary>
        /// Checks the use of the device color spaces (ISO 19005-1, 6.2.3.3; ISO 19005-2 and ISO 19005-4, 6.2.4.3):
        /// DeviceRGB needs an RGB output intent, DeviceCMYK a CMYK one, unless a <c>DefaultRGB</c> or <c>DefaultCMYK</c>
        /// color space replaces them; DeviceGray goes with any output intent.
        /// </summary>
        public void CheckDeviceColorSpaces(int part, string outputColorSpace, List<string> errors)
        {
            var clause = part == 1 ? "6.2.3.3" : "6.2.4.3";
            var reported = new HashSet<(DeviceColorSpace, string)>();
            foreach (var usage in _colors)
            {
                var (family, isOutput) = usage.ColorSpace == DeviceColorSpace.Rgb ? ("DeviceRGB", outputColorSpace == "RGB ") : ("DeviceCMYK", outputColorSpace == "CMYK");
                if (!isOutput && !usage.IsReplaced && reported.Add((usage.ColorSpace, usage.Where)))
                {
                    errors.Add($"PDF/A-{part} allows {family} only with an output intent of the same color space or a Default{family[6..]} color space (ISO 19005-{part}, {clause}): {usage.Where} uses {family} and the output intent is in {outputColorSpace.TrimEnd()} (use an ICC-based color space)");
                }
            }
        }

        /// <summary>Checks the inline images of the content streams: they are not encoded with <c>LZWDecode</c>, nor interpolated.</summary>
        public void CheckInlineImages(PdfDocument document, int part, List<string> errors)
        {
            foreach (var page in document.Pages)
            {
                var streams = page.GetContentStreams().ToList();
                if (streams.Count == 1)
                {
                    Check(streams[0]);
                }
                else if (streams.Exists(stream => _inlineImages.TryGetValue(stream, out var usage) && usage.HasImageData) && streams.Exists(stream => _inlineImages.TryGetValue(stream, out var usage) && usage.HasForbiddenEntry))
                {
                    // The streams of a page are one content: an inline image may be in two streams (7.8.2)
                    CheckData(page.GetContentData);
                }
            }

            foreach (var stream in GetContentStreams(document))
            {
                Check(stream);
            }

            void Check(PdfStream stream)
            {
                if (_inlineImages.TryGetValue(stream, out var usage))
                {
                    foreach (var entries in usage.ForbiddenEntries ?? [])
                    {
                        Report(entries);
                    }
                }
                else
                {
                    // A content that nothing paints
                    CheckData(stream.GetDecodedData);
                }
            }

            void CheckData(Func<byte[]> getData)
            {
                byte[] data;
                try
                {
                    data = getData();
                }
                catch (PdfException)
                {
                    return;
                }

                if (!MayHaveForbiddenInlineImages(data))
                    return;

                var reader = new ContentStreamReader(data);
                while (reader.TryRead(out var name))
                {
                    if (name == "BI" && reader.Operands is [{ Object: PdfDictionary inline }, ..])
                    {
                        Report(GetForbiddenInlineImageEntries(inline));
                    }
                }
            }

            void Report((bool Lzw, bool Interpolate) entries)
            {
                if (entries.Lzw)
                {
                    errors.Add($"PDF/A-{part} does not allow the LZWDecode filter (an inline image)");
                }

                if (entries.Interpolate)
                {
                    errors.Add($"PDF/A-{part} does not allow the interpolation of images (Interpolate)");
                }
            }
        }

        private void Use(DeviceColorSpace colorSpace, ContentScope scope)
        {
            var usage = new ColorUsage(colorSpace, scope.Resources, scope.Where);
            if (_uniqueColors.Add(usage))
            {
                _colors.Add(usage);
            }
        }

        private void UseColorSpace(PdfObject? value, ContentScope scope, int depth)
        {
            if (depth > 8)
                return;

            switch (Resolve(value))
            {
                case PdfName { Value: "DeviceRGB" or "RGB" }:
                    Use(DeviceColorSpace.Rgb, scope);
                    break;
                case PdfName { Value: "DeviceCMYK" or "CMYK" }:
                    Use(DeviceColorSpace.Cmyk, scope);
                    break;
                case PdfName name when scope.Resources?.Get<PdfDictionary>(PdfNames.ColorSpace)?.GetResolved(name) is { } named:
                    UseColorSpace(named, scope, depth + 1);
                    break;
                case PdfArray { Count: > 1 } array:
                    switch ((array.GetResolved(0) as PdfName)?.Value)
                    {
                        case "Indexed" or "I" or "Pattern":
                            UseColorSpace(array[1], scope, depth + 1);
                            break;
                        case "Separation" or "DeviceN" when array.Count > 2:
                            UseColorSpace(array[2], scope, depth + 1);
                            break;
                    }

                    break;
            }
        }

        private void UseShading(PdfObject? value, ContentScope scope)
        {
            var shading = Resolve(value) switch
            {
                PdfStream stream => stream.Dictionary,
                PdfDictionary dictionary => dictionary,
                _ => null,
            };
            UseColorSpace(shading?[PdfNames.ColorSpace], scope, depth: 0);
        }

        private void UseForm(PdfStream form, ContentScope parent, int depth)
        {
            var dictionary = form.Dictionary;
            var scope = parent.Enter(dictionary.GetResolved(PdfNames.Resources) as PdfDictionary);
            if (dictionary.Get<PdfDictionary>(PdfNames.Group) is { } group)
            {
                UseColorSpace(group[PdfNames.CS], scope, depth: 0);
            }

            ReadContent(form, scope, depth + 1);
        }

        private void UseXObject(PdfObject? value, ContentScope scope, int depth)
        {
            if (Resolve(value) is not PdfStream xobject)
                return;

            var dictionary = xobject.Dictionary;
            if (dictionary.GetName(PdfNames.Subtype) == PdfNames.Form)
            {
                UseForm(xobject, scope, depth);
            }
            else if (dictionary.Get<PdfBoolean>(PdfNames.ImageMask)?.Value is not true)
            {
                UseColorSpace(dictionary[PdfNames.ColorSpace], scope, depth: 0);
            }
        }

        private void UsePattern(PdfObject? value, ContentScope scope, int depth)
        {
            switch (Resolve(value))
            {
                case PdfStream tiling:
                    UseForm(tiling, scope, depth);
                    break;
                case PdfDictionary pattern when pattern.GetInteger(PatternTypeName) == 2:
                    UseShading(pattern[PdfNames.Shading], scope);
                    break;
            }
        }

        private void UseFont(PdfObject? value, ContentScope scope, int depth)
        {
            if (value is not PdfDictionary font || font.GetName(PdfNames.Subtype) != PdfNames.Type3 || font.Get<PdfDictionary>(PdfNames.CharProcs) is not { } glyphs)
                return;

            var glyphScope = scope.Enter(font.GetResolved(PdfNames.Resources) as PdfDictionary);
            if (depth >= MaxDepth || !_visited.Add((glyphs, glyphScope.Resources)))
                return;

            foreach (var (_, glyph) in glyphs)
            {
                if (PdfReference.ResolveIfReference(glyph) is PdfStream procedure)
                {
                    ReadContent(procedure, glyphScope, depth + 1);
                }
            }
        }

        private void ReadContent(PdfStream stream, ContentScope scope, int depth)
        {
            if (depth > MaxDepth || !_visited.Add((stream, scope.Resources)))
                return;

            byte[] data;
            try
            {
                data = stream.GetDecodedData();
            }
            catch (PdfException)
            {
                // The content has no usage: it is not decoded again for its inline images
                _inlineImages.TryAdd(stream, default);
                return;
            }

            List<(bool Lzw, bool Interpolate)>? forbiddenEntries = null;
            var resources = scope.Resources;
            var reader = new ContentStreamReader(data);
            while (reader.TryRead(out var name))
            {
                var operands = reader.Operands;
                switch (name)
                {
                    case "rg" or "RG":
                        Use(DeviceColorSpace.Rgb, scope);
                        break;
                    case "k" or "K":
                        Use(DeviceColorSpace.Cmyk, scope);
                        break;
                    case "cs" or "CS" when operands.Length == 1 && reader.TryGetName(operands[0], out var colorSpace):
                        UseColorSpace(colorSpace, scope, depth: 0);
                        break;
                    case "sh" when operands.Length == 1 && reader.TryGetName(operands[0], out var shading):
                        UseShading(resources?.Get<PdfDictionary>(PdfNames.Shading)?[shading], scope);
                        break;
                    case "scn" or "SCN" when operands.Length > 0 && reader.TryGetName(operands[^1], out var pattern):
                        UsePattern(resources?.Get<PdfDictionary>(PdfNames.Pattern)?[pattern], scope, depth);
                        break;
                    case "Do" when operands.Length == 1 && reader.TryGetName(operands[0], out var xobject):
                        UseXObject(resources?.Get<PdfDictionary>(PdfNames.XObject)?[xobject], scope, depth);
                        break;
                    case "gs" when operands.Length == 1 && reader.TryGetName(operands[0], out var state):
                        var stateValue = resources?.Get<PdfDictionary>(PdfNames.ExtGState)?.GetResolved(state);
                        if (GetSoftMaskGroup(stateValue) is { } mask)
                        {
                            UseForm(mask, scope, depth);
                        }

                        // A graphics state can select a font as Tf does (8.4.5)
                        if (stateValue is PdfDictionary stateDictionary && ExtGStateFont.TryGet(stateDictionary, out var stateFont, out _))
                        {
                            UseFont(stateFont, scope, depth);
                        }

                        break;
                    case "BI" when operands.Length > 0 && operands[0].Object is PdfDictionary image:
                        if (image.GetResolved(PdfNames.ImageMask) is not PdfBoolean { Value: true } && image.GetResolved(InlineImageMaskName) is not PdfBoolean { Value: true })
                        {
                            UseColorSpace(image[PdfNames.ColorSpace] ?? image[PdfNames.CS], scope, depth: 0);
                        }

                        var entries = GetForbiddenInlineImageEntries(image);
                        if (entries != default && forbiddenEntries?.Contains(entries) is not true)
                        {
                            (forbiddenEntries ??= []).Add(entries);
                        }

                        break;
                    case "Tf" when operands.Length > 0 && reader.TryGetName(operands[0], out var fontName):
                        UseFont(resources?.Get<PdfDictionary>(PdfNames.Font)?.GetResolved(fontName), scope, depth);
                        break;
                }
            }

            _inlineImages.TryAdd(stream, new InlineImageUsage(HasInlineImageData(data), HasForbiddenInlineImageEntry(data), forbiddenEntries));
        }

        /// <summary>The inline images of a stream.</summary>
        /// <param name="HasImageData">Whether the stream may have the data of an inline image.</param>
        /// <param name="HasForbiddenEntry">Whether the stream may have an entry that PDF/A does not allow.</param>
        /// <param name="ForbiddenEntries">The combinations of forbidden entries of the inline images, in the order they are found.</param>
        private readonly record struct InlineImageUsage(bool HasImageData, bool HasForbiddenEntry, List<(bool Lzw, bool Interpolate)>? ForbiddenEntries);

        /// <summary>The use of a device color space.</summary>
        private readonly record struct ColorUsage(DeviceColorSpace ColorSpace, PdfDictionary? Resources, string Where)
        {
            /// <summary>Gets a value indicating whether the default color space of the resources replaces the device color space.</summary>
            public bool IsReplaced => Resources?.Get<PdfDictionary>(PdfNames.ColorSpace)?.ContainsKey(ColorSpace == DeviceColorSpace.Rgb ? DefaultRgbName : DefaultCmykName) is true;
        }

        /// <summary>The resources a content stream uses, and what uses them, for the messages.</summary>
        private readonly record struct ContentScope(PdfDictionary? Resources, string Where)
        {
            /// <summary>The scope of a form, a pattern or a glyph: its resources, or the current ones when it has none.</summary>
            public ContentScope Enter(PdfDictionary? resources) => new(resources ?? Resources, Where);
        }
    }

    /// <summary>The device color spaces that need an output intent of the same color space.</summary>
    private enum DeviceColorSpace
    {
        Rgb,
        Cmyk,
    }
}
