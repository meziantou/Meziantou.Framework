using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Meziantou.Framework.Pdf.Content;
using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Text;

namespace Meziantou.Framework.Pdf;

/// <summary>
/// What a page shows, as elements that can be compared: its lines of text, the images, the paths and the shadings it
/// paints, with their positions in default user space. <see cref="PdfDocumentComparer"/> compares the elements of two
/// documents.
/// </summary>
public sealed class PdfPageElements
{
    private const int MaxElements = 100_000;
    private const int MaxFormDepth = 16;
    private const int MaxOperations = 2_000_000;

    private PdfPageElements(PdfRectangle visibleBox, double width, double height, int rotation, IReadOnlyList<PdfTextElement> text, IReadOnlyList<PdfImageElement> images, IReadOnlyList<PdfPathElement> paths, IReadOnlyList<PdfShadingElement> shadings, IReadOnlyList<PdfPatternElement> patterns, bool isTruncated)
    {
        VisibleBox = visibleBox;
        Width = width;
        Height = height;
        Rotation = rotation;
        Text = text;
        Images = images;
        Paths = paths;
        Shadings = shadings;
        Patterns = patterns;
        IsTruncated = isTruncated;
    }

    /// <summary>Gets the width of the crop box of the page.</summary>
    public double Width { get; }

    /// <summary>Gets the height of the crop box of the page.</summary>
    public double Height { get; }

    /// <summary>Gets the region of the page that is shown, in default user space: the crop box, clipped to the media box.</summary>
    public PdfRectangle VisibleBox { get; }

    /// <summary>Gets the rotation of the page, in degrees.</summary>
    public int Rotation { get; }

    /// <summary>Gets the lines of text, in the order of the content.</summary>
    public IReadOnlyList<PdfTextElement> Text { get; }

    /// <summary>Gets the images painted, in the order of the content.</summary>
    public IReadOnlyList<PdfImageElement> Images { get; }

    /// <summary>Gets the paths painted (filled or stroked; the clipping paths are not), in the order of the content, forms included.</summary>
    public IReadOnlyList<PdfPathElement> Paths { get; }

    /// <summary>Gets the shadings painted, in the order of the content, forms included.</summary>
    public IReadOnlyList<PdfShadingElement> Shadings { get; }

    /// <summary>
    /// Gets a value indicating whether the page has more elements than those listed: more than 100,000 paths or shadings, more
    /// than 2,000,000 operators, forms nested more than 16 levels deep, or a text or a form that exceeds the limits of the
    /// document (<see cref="PdfReadOptions"/>). The others are not listed.
    /// </summary>
    public bool IsTruncated { get; }

    /// <summary>Gets the patterns that paint the paths, in the order of the content, except the shading patterns that fill them, which are in <see cref="Shadings"/>.</summary>
    internal IReadOnlyList<PdfPatternElement> Patterns { get; }

    // The entries of an image dictionary that change what it shows (8.9.5), inline abbreviations included (8.9.7), and
    // its optional content group (8.11.3.3), which can hide it
    private static readonly PdfName[] ImageDisplayKeys = [.. new[] { "ColorSpace", "CS", "BitsPerComponent", "BPC", "Decode", "D", "ImageMask", "IM", "Mask", "SMask", "SMaskInData", "Filter", "F", "DecodeParms", "DP", "OC" }.Select(PdfName.Create)];

    /// <summary>Reads the elements of a page. The parts of the content that cannot be read are skipped.</summary>
    /// <param name="page">The page.</param>
    /// <returns>The elements.</returns>
    public static PdfPageElements Create(PdfPage page)
    {
        ArgumentNullException.ThrowIfNull(page);

        var crop = page.CropBox;
        var text = new List<PdfTextElement>();
        var isTruncated = false;

        // The content is decoded once for its three readers. The text extraction skips the streams that cannot be decoded
        byte[]? content = null;
        PdfException? error = null;
        try
        {
            content = page.GetContentData();
        }
        catch (PdfException ex)
        {
            error = ex;
        }

        try
        {
            foreach (var line in TextExtractor.ExtractLayout(page, PdfTextExtractionOptions.Default, content).Lines)
            {
                text.Add(new PdfTextElement(line.Text, line.Bounds));
            }
        }
        catch (PdfException ex)
        {
            isTruncated = ex is PdfResourceLimitException;
        }

        if (error is PdfResourceLimitException)
        {
            ExceptionDispatchInfo.Throw(error);
        }

        // An image painted several times is decoded once
        var images = new List<PdfImageElement>();
        var digests = new Dictionary<PdfDictionary, string>(ReferenceEqualityComparer.Instance);
        try
        {
            foreach (var image in content is null ? [] : PdfImageExtractor.Extract(page, content))
            {
                if (!digests.TryGetValue(image.Dictionary, out var digest))
                {
                    digest = GetImageDigest(image);
                    digests.Add(image.Dictionary, digest);
                }

                images.Add(new PdfImageElement(image.Bounds, image.Width, image.Height, digest) { Matrix = image.Matrix });
            }
        }
        catch (PdfException ex) when (ex is not PdfResourceLimitException)
        {
        }

        var walker = new ContentWalker();
        try
        {
            if (content is not null)
            {
                walker.Walk(content, page.Resources, PdfMatrix.Identity, depth: 0);
            }
        }
        catch (PdfException)
        {
        }

        return new PdfPageElements(page.VisibleBox, crop.Width, crop.Height, page.Rotation, text, images, walker.Paths, walker.Shadings, walker.Patterns, isTruncated || walker.IsTruncated);
    }

    /// <summary>
    /// The digest of the samples of an image (the file of a JPEG or JPEG 2000 image) and of the entries of its dictionary
    /// that change what it shows, with the objects they refer to: its lossless compression, its metadata, its name or the
    /// order of its entries do not change it. When the data cannot be decoded, the encoded data and its filters are used.
    /// </summary>
    private static string GetImageDigest(PdfImageOccurrence image)
    {
        var isDecoded = ObjectDigest.TryDecode(image.EncodedData, image.Dictionary, image.DecodeLimits, out var data);
        var display = new PdfDictionary();
        foreach (var key in ImageDisplayKeys)
        {
            if (image.Dictionary[key] is { } value && !(isDecoded && (key == PdfNames.Filter || key == PdfNames.DecodeParms || key == PdfNames.DP)))
            {
                display[key] = value;
            }
        }

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(data.Span);
        hash.AppendData(Encoding.ASCII.GetBytes(ObjectDigest.Compute(display)));
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    /// <summary>
    /// Gets the line segments a page paints, in default user space: the segments of the stroked paths (the edges of their
    /// rectangles included), and the center lines of the filled rectangles thinner than <paramref name="maxThickness"/>,
    /// which tables use as rules.
    /// </summary>
    internal static List<(double X1, double Y1, double X2, double Y2)> GetRules(PdfPage page, double maxThickness)
    {
        var walker = new ContentWalker { Rules = [], MaxRuleThickness = maxThickness };
        try
        {
            walker.Walk(page.GetContentData(), page.Resources, PdfMatrix.Identity, depth: 0);
        }
        catch (PdfException)
        {
        }

        return walker.Rules;
    }

    /// <summary>
    /// Follows the graphics state of a content (8.4): the transformation, the colors and the paths it paints; or only the
    /// line segments it paints, when <see cref="Rules"/> is set.
    /// </summary>
    private sealed class ContentWalker
    {
        // The longest text of a color operator that is formatted without an allocation
        private const int MaxColorTextLength = 256;

        private static readonly PdfName PatternTypeName = PdfName.Create("PatternType");
        private static readonly PdfName ShadingTypeName = PdfName.Create("ShadingType");

        private readonly HashSet<PdfStream> _activeForms = new(ReferenceEqualityComparer.Instance);
        private readonly List<(double X1, double Y1, double X2, double Y2)> _segments = [];
        private readonly List<(double X1, double Y1, double X2, double Y2)> _thinRectangles = [];

        // The digests of the objects, computed once however many times the content uses them
        private readonly Dictionary<PdfObject, string> _shadingDigests = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<PdfObject, string> _colorDigests = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<PdfObject, string> _patternDigests = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<PdfStream, string> _streamDigests = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<(string? Space, string? Pattern), string> _digests = [];

        // The texts of the color operators: a page has a few colors
        private readonly Dictionary<string, string> _colorTexts = new(StringComparer.Ordinal);

        private (double X, double Y) _current;
        private (double X, double Y) _start;
        private int _operations;

        // The bounding box of the points of the current path, or null when it has none
        private PathBounds? _bounds;

        public List<(double X1, double Y1, double X2, double Y2)>? Rules { get; init; }

        public double MaxRuleThickness { get; init; }

        public List<PdfPathElement> Paths { get; } = [];

        public List<PdfShadingElement> Shadings { get; } = [];

        public List<PdfPatternElement> Patterns { get; } = [];

        public bool IsTruncated { get; private set; }

        /// <summary>Walks a content. A form inherits the colors of the content that paints it (8.10.1).</summary>
        public void Walk(ReadOnlyMemory<byte> content, PdfDictionary? resources, PdfMatrix ctm, int depth, Color? fill = null, Color? stroke = null)
        {
            var reader = new ContentStreamReader(content);
            var stack = new Stack<(PdfMatrix Ctm, Color? Fill, Color? Stroke)>();
            Span<double> numbers = stackalloc double[6];
            while (reader.TryRead(out var name))
            {
                if (_operations++ >= MaxOperations)
                {
                    IsTruncated = true;
                    return;
                }

                var operands = reader.Operands;
                switch (name)
                {
                    case "q":
                        if (stack.Count < 256)
                        {
                            stack.Push((ctm, fill, stroke));
                        }

                        break;
                    case "Q":
                        if (stack.TryPop(out var saved))
                        {
                            (ctm, fill, stroke) = saved;
                        }

                        break;
                    case "cm" when TryGetNumbers(operands, numbers):
                        ctm = new PdfMatrix(numbers[0], numbers[1], numbers[2], numbers[3], numbers[4], numbers[5]) * ctm;
                        break;

                    case "g" or "rg" or "k" or "sc" or "scn" or "cs" when Rules is null:
                        fill = GetColor(fill, name, reader, resources);
                        break;
                    case "G" or "RG" or "K" or "SC" or "SCN" or "CS" when Rules is null:
                        stroke = GetColor(stroke, name, reader, resources);
                        break;

                    case "m" when TryGetNumbers(operands, numbers[..2]):
                        _start = _current = AddPoint(ctm, numbers[0], numbers[1]);
                        break;
                    case "l" when TryGetNumbers(operands, numbers[..2]):
                        var point = AddPoint(ctm, numbers[0], numbers[1]);
                        AddSegment(_current, point);
                        _current = point;
                        break;
                    case "h":
                        AddSegment(_current, _start);
                        _current = _start;
                        break;
                    case "c" when TryGetNumbers(operands, numbers):
                        // A curve is not a rule: the next segment starts at its end
                        AddPoint(ctm, numbers[0], numbers[1]);
                        AddPoint(ctm, numbers[2], numbers[3]);
                        _current = AddPoint(ctm, numbers[4], numbers[5]);
                        break;
                    case "v" or "y" when TryGetNumbers(operands, numbers[..4]):
                        AddPoint(ctm, numbers[0], numbers[1]);
                        _current = AddPoint(ctm, numbers[2], numbers[3]);
                        break;
                    case "re" when TryGetNumbers(operands, numbers[..4]):
                        var a = AddPoint(ctm, numbers[0], numbers[1]);
                        var b = AddPoint(ctm, numbers[0] + numbers[2], numbers[1]);
                        var c = AddPoint(ctm, numbers[0] + numbers[2], numbers[1] + numbers[3]);
                        var d = AddPoint(ctm, numbers[0], numbers[1] + numbers[3]);
                        _start = _current = a;
                        if (Rules is not null)
                        {
                            AddSegment(a, b);
                            AddSegment(b, c);
                            AddSegment(c, d);
                            AddSegment(d, a);

                            // A thin filled rectangle is a rule: its center line, along its longer side
                            var width = Math.Abs(b.X - a.X) + Math.Abs(b.Y - a.Y);
                            var height = Math.Abs(d.X - a.X) + Math.Abs(d.Y - a.Y);
                            if (Math.Min(width, height) <= MaxRuleThickness)
                            {
                                _thinRectangles.Add(width >= height
                                    ? ((a.X + d.X) / 2, (a.Y + d.Y) / 2, (b.X + c.X) / 2, (b.Y + c.Y) / 2)
                                    : ((a.X + b.X) / 2, (a.Y + b.Y) / 2, (d.X + c.X) / 2, (d.Y + c.Y) / 2));
                            }
                        }

                        break;

                    case "f" or "F" or "f*":
                        PaintRules(stroke: false);
                        AddPath(PdfPathPaint.Fill, fill, stroke);
                        AddPatternShading(fill?.Pattern);
                        break;
                    case "S" or "s":
                        if (name == "s")
                        {
                            AddSegment(_current, _start);
                        }

                        PaintRules(stroke: true);
                        AddPath(PdfPathPaint.Stroke, fill, stroke);
                        break;
                    case "B" or "B*" or "b" or "b*":
                        if (name is "b" or "b*")
                        {
                            AddSegment(_current, _start);
                        }

                        PaintRules(stroke: true);
                        AddPath(PdfPathPaint.FillAndStroke, fill, stroke);
                        AddPatternShading(fill?.Pattern);
                        break;
                    case "n":
                        PaintRules(stroke: false, paint: false);
                        _bounds = null;
                        break;

                    case "sh" when Rules is null && operands.Length > 0 && reader.TryGetName(operands[0], out var shadingName) && GetResource(resources, PdfNames.Shading, shadingName) is { } shading:
                        AddShading(shading, ctm);
                        break;

                    case "Do" when operands.Length > 0 && reader.TryGetName(operands[^1], out var xobjectName) && GetResource(resources, PdfNames.XObject, xobjectName) is PdfStream form && form.Dictionary.GetName(PdfNames.Subtype)?.Value == "Form":
                        if (depth >= MaxFormDepth)
                        {
                            IsTruncated = true;
                        }
                        else if (_activeForms.Add(form))
                        {
                            // A form does not continue the path of its parent
                            var bounds = _bounds;
                            _bounds = null;
                            try
                            {
                                Walk(form.GetDecodedData(), form.Dictionary.GetResolved(PdfNames.Resources) as PdfDictionary ?? resources, GetMatrix(form.Dictionary) * ctm, depth + 1, fill, stroke);
                            }
                            catch (PdfException ex)
                            {
                                IsTruncated |= ex is PdfResourceLimitException;
                            }
                            finally
                            {
                                _bounds = bounds;
                                _activeForms.Remove(form);
                            }
                        }

                        break;
                }
            }
        }

        private static PdfMatrix GetMatrix(PdfDictionary dictionary)
        {
            return dictionary.GetResolved(PdfNames.Matrix) is PdfArray { Count: 6 } array
                ? new PdfMatrix(array.GetNumber(0), array.GetNumber(1), array.GetNumber(2), array.GetNumber(3), array.GetNumber(4), array.GetNumber(5))
                : PdfMatrix.Identity;
        }

        private void AddSegment((double X, double Y) from, (double X, double Y) to)
        {
            if (Rules is not null && _segments.Count < MaxElements && double.IsFinite(from.X) && double.IsFinite(from.Y) && double.IsFinite(to.X) && double.IsFinite(to.Y))
            {
                _segments.Add((from.X, from.Y, to.X, to.Y));
            }
        }

        /// <summary>The path is painted: its segments are rules when it is stroked, its thin rectangles when it is filled.</summary>
        private void PaintRules(bool stroke, bool paint = true)
        {
            if (Rules is not null && paint && Rules.Count < MaxElements)
            {
                Rules.AddRange(stroke ? _segments : _thinRectangles);
            }

            _segments.Clear();
            _thinRectangles.Clear();
        }

        private void AddPath(PdfPathPaint paint, Color? fill, Color? stroke)
        {
            if (_bounds is { } bounds && Rules is null)
            {
                if (Paths.Count < MaxElements)
                {
                    fill = paint == PdfPathPaint.Stroke ? null : fill;
                    stroke = paint == PdfPathPaint.Fill ? null : stroke;
                    Paths.Add(new PdfPathElement(new PdfRectangle(bounds.Left, bounds.Bottom, bounds.Right, bounds.Top), paint, fill?.Text, stroke?.Text) { FillSource = fill?.Source, StrokeSource = stroke?.Source });
                    AddPattern(fill, isFill: true);
                    AddPattern(stroke, isFill: false);
                }
                else
                {
                    IsTruncated = true;
                }
            }

            _bounds = null;
        }

        /// <summary>Records where a pattern is: its matrix is compared with the tolerance, unlike what it shows.</summary>
        private void AddPattern(Color? color, bool isFill)
        {
            // The shading that fills a path is an element of the page
            if (color?.Pattern is not { } pattern || (isFill && GetShading(pattern) is not null) || GetDictionary(pattern) is not { } dictionary)
                return;

            if (Patterns.Count < MaxElements)
            {
                Patterns.Add(new PdfPatternElement(GetPatternDigest(pattern), GetMatrix(dictionary)));
            }
            else
            {
                IsTruncated = true;
            }
        }

        /// <summary>A path filled with a shading pattern paints the shading of the pattern, in the space of the pattern (8.7.3.1).</summary>
        private void AddPatternShading(PdfObject? pattern)
        {
            if (GetShading(pattern) is { } shading)
            {
                AddShading(shading, GetMatrix(GetDictionary(pattern)!));
            }
        }

        /// <summary>Gets the shading of a shading pattern, or <see langword="null"/> for another pattern.</summary>
        private static PdfObject? GetShading(PdfObject? pattern) => GetDictionary(pattern) is { } dictionary && dictionary.GetInteger(PatternTypeName) == 2 ? dictionary.GetResolved(PdfNames.Shading) : null;

        private static PdfDictionary? GetDictionary(PdfObject? value) => value is PdfStream stream ? stream.Dictionary : value as PdfDictionary;

        private void AddShading(PdfObject shading, PdfMatrix ctm)
        {
            if (GetDictionary(shading) is not { } dictionary)
                return;

            if (Shadings.Count >= MaxElements)
            {
                IsTruncated = true;
                return;
            }

            Shadings.Add(new PdfShadingElement((int)dictionary.GetInteger(ShadingTypeName), ctm, GetShadingDigest(shading)));
        }

        private string GetShadingDigest(PdfObject shading)
        {
            if (!_shadingDigests.TryGetValue(shading, out var digest))
            {
                digest = ObjectDigest.Compute(shading);
                _shadingDigests.Add(shading, digest);
            }

            return digest;
        }

        /// <summary>Adds a point to the bounding box of the path, unless it is not finite.</summary>
        /// <returns>The point in default user space.</returns>
        private (double X, double Y) AddPoint(PdfMatrix ctm, double x, double y)
        {
            var point = ctm.Transform(x, y);
            if (!double.IsFinite(point.X) || !double.IsFinite(point.Y))
                return point;

            // The first of two equal coordinates is kept, which can be zero and negative zero
            _bounds = _bounds is { } bounds
                ? new PathBounds(
                    point.X < bounds.Left ? point.X : bounds.Left,
                    point.Y < bounds.Bottom ? point.Y : bounds.Bottom,
                    point.X > bounds.Right ? point.X : bounds.Right,
                    point.Y > bounds.Top ? point.Y : bounds.Top)
                : new PathBounds(point.X, point.Y, point.X, point.Y);
            return point;
        }

        /// <summary>Gets the last operands, when they are numbers.</summary>
        private static bool TryGetNumbers(ReadOnlySpan<ContentOperand> operands, Span<double> values)
        {
            if (operands.Length < values.Length)
                return false;

            operands = operands[^values.Length..];
            for (var i = 0; i < values.Length; i++)
            {
                if (!operands[i].TryGetNumber(out values[i]))
                    return false;
            }

            return true;
        }

        /// <summary>Gets the color that an operator sets: the current one when it is the same.</summary>
        private Color GetColor(Color? current, string name, ContentStreamReader reader, PdfDictionary? resources)
        {
            var operands = reader.Operands;
            string? space = null;
            PdfObject? pattern = null;
            switch (name)
            {
                case "cs" or "CS":
                    if (operands.Length > 0 && reader.TryGetName(operands[^1], out var spaceName))
                    {
                        var value = GetResource(resources, PdfNames.ColorSpace, spaceName) ?? spaceName;
                        space = value is PdfName device ? "/" + device.Value : GetDigest(value);
                    }

                    break;
                case "sc" or "SC" or "scn" or "SCN":
                    space = current?.Space;
                    if (name is "scn" or "SCN" && operands.Length > 0 && reader.TryGetName(operands[^1], out var patternName))
                    {
                        pattern = GetResource(resources, PdfNames.Pattern, patternName);
                    }

                    break;
            }

            var text = GetColorText(reader, operands, name);
            if (current is not null && ReferenceEquals(current.Text, text) && string.Equals(current.Space, space, StringComparison.Ordinal) && ReferenceEquals(current.Pattern, pattern))
                return current;

            return new Color(text, space, pattern, GetSource(reader, operands, name, text, space, pattern));
        }

        /// <summary>
        /// Gets what the operands of a color stand for: the numbers, and the digest of the color space and of the pattern. The
        /// names of the resources do not matter. The operators of the device colors have no resource.
        /// </summary>
        private PdfPathColorSource? GetSource(ContentStreamReader reader, ReadOnlySpan<ContentOperand> operands, string name, string text, string? space, PdfObject? pattern)
        {
            if (space is null && pattern is null)
                return null;

            var key = (space, pattern is null ? null : GetPatternDigest(pattern));
            if (!_digests.TryGetValue(key, out var digest))
            {
                digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(space + "\n" + key.Item2)));
                _digests.Add(key, digest);
            }

            // The name of the color space, or of the pattern, is the last operand
            var hasResourceName = name is "cs" or "CS" || pattern is not null;
            return new PdfPathColorSource(hasResourceName ? GetColorText(reader, operands[..^1], name) : text, digest);
        }

        /// <summary>Gets a digest of what a pattern shows, without its matrix.</summary>
        private string GetPatternDigest(PdfObject pattern)
        {
            if (_patternDigests.TryGetValue(pattern, out var digest))
                return digest;

            if (GetShading(pattern) is { } shading)
            {
                digest = "shading " + GetShadingDigest(shading);
            }
            else if (GetDictionary(pattern) is { } dictionary)
            {
                // The patterns of a page often share their resources, which are read once
                var entries = dictionary.CloneShallow();
                foreach (var key in (ReadOnlySpan<PdfName>)[PdfNames.Matrix, PdfNames.Resources, PdfNames.Filter, PdfNames.DecodeParms, PdfNames.DP, PdfNames.DL])
                {
                    entries.Remove(key);
                }

                digest = ObjectDigest.Compute(entries, _streamDigests);
                if (dictionary.GetResolved(PdfNames.Resources) is { } resources)
                {
                    digest += " " + GetDigest(resources);
                }

                if (pattern is PdfStream cell)
                {
                    digest += " " + ObjectDigest.ComputeData(cell, _streamDigests);
                }
            }
            else
            {
                digest = GetDigest(pattern);
            }

            _patternDigests.Add(pattern, digest);
            return digest;
        }

        private string GetDigest(PdfObject value)
        {
            if (!_colorDigests.TryGetValue(value, out var digest))
            {
                digest = ObjectDigest.Compute(value, _streamDigests);
                _colorDigests.Add(value, digest);
            }

            return digest;
        }

        /// <summary>Gets the text of a color operator and of its operands: the same string for the same color.</summary>
        private string GetColorText(ContentStreamReader reader, ReadOnlySpan<ContentOperand> operands, string name)
        {
            if (operands.Length > 32)
            {
                operands = operands[..32];
            }

            Span<char> buffer = stackalloc char[MaxColorTextLength];
            var length = 0;
            foreach (var operand in operands)
            {
                int written;
                if (operand.TryGetNumber(out var number))
                {
                    if (!number.TryFormat(buffer[length..], out written, "0.###", CultureInfo.InvariantCulture))
                        return Format(operands);
                }
                else
                {
                    var value = reader.GetObject(operand);
                    var valueText = value is PdfName valueName ? "/" + valueName.Value : value.ToString() ?? "";
                    if (!valueText.TryCopyTo(buffer[length..]))
                        return Format(operands);

                    written = valueText.Length;
                }

                length += written;
                if (length == buffer.Length)
                    return Format(operands);

                buffer[length++] = ' ';
            }

            if (!name.TryCopyTo(buffer[length..]))
                return Format(operands);

            var lookup = _colorTexts.GetAlternateLookup<ReadOnlySpan<char>>();
            ReadOnlySpan<char> text = buffer[..(length + name.Length)];
            if (!lookup.TryGetValue(text, out var result))
            {
                result = text.ToString();
                _colorTexts.Add(result, result);
            }

            return result;

            string Format(ReadOnlySpan<ContentOperand> operands)
            {
                var builder = new StringBuilder();
                foreach (var operand in operands)
                {
                    var value = reader.GetObject(operand);
                    builder.Append(value switch
                    {
                        PdfNumber number => number.DoubleValue.ToString("0.###", CultureInfo.InvariantCulture),
                        PdfName valueName => "/" + valueName.Value,
                        _ => value.ToString(),
                    }).Append(' ');
                }

                return builder.Append(name).ToString();
            }
        }

        private static PdfObject? GetResource(PdfDictionary? resources, PdfName category, PdfName name)
        {
            try
            {
                return resources?.GetResolved(category) is PdfDictionary dictionary ? dictionary.GetResolved(name) : null;
            }
            catch (PdfException)
            {
                return null;
            }
        }

        /// <summary>A current color (8.6.8).</summary>
        /// <param name="Text">The operator that sets it, with its operands.</param>
        /// <param name="Space">The digest of the color space <c>cs</c> selected, or its name when it is not a resource; <see langword="null"/> for a device color.</param>
        /// <param name="Pattern">The pattern.</param>
        /// <param name="Source">What the operands stand for, when they name a resource.</param>
        public sealed record Color(string Text, string? Space, PdfObject? Pattern, PdfPathColorSource? Source);

        [StructLayout(LayoutKind.Auto)]
        private readonly record struct PathBounds(double Left, double Bottom, double Right, double Top);
    }
}
