using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Imaging;
using Meziantou.Framework.Imaging.Drawing;
using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Rendering;
using Meziantou.Framework.Pdf.Rendering.Graphics;

namespace Meziantou.Framework.Pdf.Fuzz;

public static partial class PdfFuzzTargets
{
    private const int OptionalContentGroupCount = 6;

    // The nesting of a membership dictionary and of its visibility expressions that the renderer evaluates
    private const int MaxExpressionDepth = 16;

    // The unit, a scale, a rotation, a non-uniform scale, a skew and a reflection
    private static readonly string[] StrokeMatrices = ["1 0 0 1 0 0", "2 0 0 2 -30 -20", "0.8 0.6 -0.6 0.8 20 -10", "1.5 0 0 0.75 -10 10", "1 0 0.5 1 -10 0", "-1 0 0 1 64 0", "8 0 0 0.125 -200 20", "0 16 -0.0625 0 40 -300"];

    private static readonly byte[][] RenderingBytes = FuzzDictionary.Binary("\0", "\u0001", "\u0002", "\u0004", "\u000f", "\u0010", "\u003f", "\u0040", "\u0080", "\u0081", "\u0080\u0081", "ÿ", "ÿÿÿÿ");

    /// <summary>
    /// The layers of a page (8.11). The first byte is the intent and the zoom of the rendering, and the second one the
    /// number of times the usage applications (<c>/AS</c>) are repeated. The data is the usage of six groups, the arrays of
    /// groups, the groups that are off, the usage applications, then the nodes of visibility expressions (<c>/VE</c>) whose
    /// operands are groups or any node, itself included. The visibility of each group and of each expression is the one of a
    /// simple evaluation of the specification, and the work charged to the page grows with the size of the input only.
    /// </summary>
    [FuzzTarget("pdf-optional-content", MaxLength = 1024)]
    [FuzzSeedSource(nameof(GetOptionalContentSeeds))]
    [FuzzDictionary(nameof(RenderingBytes))]
    internal static void OptionalContentStates(byte options, byte repeat, ReadOnlySpan<byte> data)
    {
        var intent = FuzzReader.Pick([PdfRenderIntent.View, PdfRenderIntent.Print, PdfRenderIntent.Export], options);
        var zoom = FuzzReader.Pick([50.0, 100.0, 250.0], (byte)(options >> 4));
        var document = new PdfDocument();
        var usages = new byte[OptionalContentGroupCount];
        var groups = new PdfDictionary[OptionalContentGroupCount];
        var references = new PdfReference[OptionalContentGroupCount];
        for (var i = 0; i < groups.Length; i++)
        {
            usages[i] = FuzzReader.ReadByte(ref data);
            groups[i] = new PdfDictionary { [PdfNames.Type] = PdfName.Create("OCG"), [PdfNames.Name] = PdfString.FromText("Layer"), [PdfName.Create("Usage")] = CreateUsage(usages[i]) };
            references[i] = document.Objects.Add(groups[i]);
        }

        // The arrays of groups, which the usage applications share
        var masks = new byte[4];
        var arrays = new PdfReference[masks.Length];
        for (var i = 0; i < masks.Length; i++)
        {
            masks[i] = FuzzReader.ReadByte(ref data);
            arrays[i] = document.Objects.Add(CreateGroups(masks[i]));
        }

        var isOff = new bool[OptionalContentGroupCount];
        var offMask = FuzzReader.ReadByte(ref data);
        for (var i = 0; i < isOff.Length; i++)
        {
            isOff[i] = (offMask & (1 << i)) != 0;
        }

        // The usage applications, in the order of the array: each one replaces the states the ones before it gave
        var applications = new PdfArray();
        var applicationCount = FuzzReader.ReadByte(ref data) % 65;
        var entries = new (int Event, int Categories, int Array)[applicationCount];
        for (var i = 0; i < entries.Length; i++)
        {
            var value = FuzzReader.ReadByte(ref data);
            entries[i] = (value % 3, value >> 4, (value >> 2) & 3);
        }

        for (var i = 0; i < 1 + repeat; i++)
        {
            foreach (var (eventIndex, categories, array) in entries)
            {
                applications.Add(new PdfDictionary
                {
                    [PdfName.Create("Event")] = PdfName.Create(FuzzReader.Pick(["View", "Print", "Export"], (byte)eventIndex)),
                    [PdfName.Create("Category")] = CreateCategories(categories),
                    [PdfName.Create("OCGs")] = arrays[array],
                });
            }
        }

        // The states after the applications of an array are the ones after its last repetition
        foreach (var (eventIndex, categories, array) in entries)
        {
            for (var i = 0; i < OptionalContentGroupCount; i++)
            {
                if (eventIndex == (int)intent && (masks[array] & (1 << i)) != 0 && GetUsageState(usages[i], categories, zoom) is { } isOn)
                {
                    isOff[i] = !isOn;
                }
            }
        }

        document.Catalog[PdfName.Create("OCProperties")] = new PdfDictionary
        {
            [PdfName.Create("OCGs")] = new PdfArray([.. references]),
            [PdfNames.D] = new PdfDictionary { [PdfName.Create("OFF")] = CreateGroups(offMask), [PdfName.Create("AS")] = applications },
        };

        var nodes = new List<(int Operator, byte[] Operands)>();
        while (data.Length > 0 && nodes.Count < 128)
        {
            var head = FuzzReader.ReadByte(ref data);
            var count = Math.Min(head >> 3, data.Length);
            nodes.Add((head & 7, data[..count].ToArray()));
            data = data[count..];
        }

        var expressions = nodes.Select(_ => new PdfArray()).ToArray();
        var expressionReferences = expressions.Select(document.Objects.Add).ToArray();
        for (var i = 0; i < nodes.Count; i++)
        {
            expressions[i].Add(nodes[i].Operator switch { 0 or 1 or 2 => PdfName.Create("And"), 3 or 4 => PdfName.Create("Or"), 5 => PdfName.Create("Not"), 6 => PdfName.Create("Xor"), _ => PdfInteger.Get(1) });
            foreach (var operand in nodes[i].Operands)
            {
                expressions[i].Add(operand < 128 ? references[operand % OptionalContentGroupCount] : expressionReferences[(operand - 128) % nodes.Count]);
            }
        }

        // Each entry of /AS, each array of groups with each set of categories, and each operand at each depth
        var work = 256 + applications.Count + (arrays.Length * 16 * (OptionalContentGroupCount + 1)) + (MaxExpressionDepth * nodes.Sum(node => node.Operands.Length + 1));
        using var cache = new RenderCache(new PdfRenderOptions { Intent = intent, MaxOperations = work });
        var optionalContent = new OptionalContent(document, cache, zoom);
        for (var i = 0; i < groups.Length; i++)
        {
            FuzzAssert.True(optionalContent.IsVisibleGroup(groups[i]) == !isOff[i], $"The group {i} is {(isOff[i] ? "visible" : "hidden")}");
        }

        // The results of the expressions one level deeper than the ones computed
        var results = new bool[nodes.Count];
        Array.Fill(results, true);
        for (var depth = MaxExpressionDepth; depth >= 1; depth--)
        {
            var nested = results;
            results = [.. nodes.Select(node => Evaluate(node.Operator, [.. node.Operands.Select(operand => operand < 128 ? !isOff[operand % OptionalContentGroupCount] : nested[(operand - 128) % nodes.Count])]))];
        }

        for (var i = 0; i < nodes.Count; i++)
        {
            var membership = new PdfDictionary { [PdfNames.Type] = PdfName.Create("OCMD"), [PdfName.Create("VE")] = expressionReferences[i] };
            FuzzAssert.True(optionalContent.IsVisibleGroup(membership) == results[i], $"The expression {i} is {!results[i]}");
        }

        static bool Evaluate(int op, bool[] operands) => op switch
        {
            0 or 1 or 2 => operands.All(value => value),
            3 or 4 => operands.Any(value => value),
            5 => operands.Length > 0 && !operands[0],
            _ => true,
        };

        PdfArray CreateGroups(byte mask) => new([.. references.Where((_, i) => (mask & (1 << i)) != 0)]);

        static PdfArray CreateCategories(int categories) => new([.. new[] { "View", "Print", "Export", "Zoom" }.Where((_, i) => (categories & (1 << i)) != 0).Select(PdfName.Create)]);
    }

    /// <summary>Creates the usage dictionary of a group from a byte: two bits for the state of each category, and for the range of zooms.</summary>
    private static PdfDictionary CreateUsage(byte usage)
    {
        var dictionary = new PdfDictionary();
        foreach (var (index, category) in new[] { "View", "Print", "Export" }.Index())
        {
            if (((usage >> (index * 2)) & 3) is var state and not 0)
            {
                dictionary[PdfName.Create(category)] = new PdfDictionary { [PdfName.Create(category + "State")] = PdfName.Create(state switch { 1 => "ON", 2 => "OFF", _ => "Unknown" }) };
            }
        }

        if (GetZoomRange(usage) is { } range)
        {
            var zoom = new PdfDictionary { [PdfName.Create("min")] = PdfArray.FromNumbers(range.Min)[0] };
            if (double.IsFinite(range.Max))
            {
                zoom[PdfName.Create("max")] = PdfArray.FromNumbers(range.Max)[0];
            }

            dictionary[PdfName.Create("Zoom")] = zoom;
        }

        return dictionary;
    }

    private static (double Min, double Max)? GetZoomRange(byte usage) => (usage >> 6) switch
    {
        0 => null,
        1 => (0, 100),
        2 => (100, double.PositiveInfinity),
        _ => (75, 200),
    };

    private static bool? GetUsageState(byte usage, int categories, double zoom)
    {
        bool? result = null;
        for (var i = 0; i < 3; i++)
        {
            if ((categories & (1 << i)) != 0 && ((usage >> (i * 2)) & 3) is var state and (1 or 2))
            {
                result = result is not false && state == 1;
            }
        }

        if ((categories & 8) != 0 && GetZoomRange(usage) is { } range)
        {
            result = result is not false && zoom >= range.Min && zoom < range.Max;
        }

        return result;
    }

    private static IEnumerable<(string Name, byte[] Data)> GetOptionalContentSeeds()
    {
        byte[] groups = [0x01, 0x02, 0x24, 0x18, 0x42, 0xC1, 0b1, 0b110, 0b111000, 0b111111, 0b10];
        yield return ("groups", [0, 0, .. groups, 0]);
        yield return ("applications", [0, 0, .. groups, 4, 0x10, 0x9C, 0x24, 0x48]);
        yield return ("print", [1, 0, .. groups, 6, 0x21, 0x21, 0x2D, 0xAD, 0x19, 0xF1]);
        yield return ("zoom", [0x20, 1, .. groups, 3, 0x8C, 0x9C, 0x18]);

        // A long /AS array of the same groups
        yield return ("long-applications", [0, 255, .. groups, 64, .. Enumerable.Range(0, 64).Select(i => (byte)((i * 16) + 12))]);

        // Operators over the groups, then over the first expressions; an expression that contains itself
        yield return ("operators", [0, 0, .. groups, 0, 0x10, 0, 1, 0x13, 1, 2, 0x0D, 1, 0x05, 0x0E, 1, 0x0F, 1, 0x18, 128, 129, 130, 0x15, 131, 0]);
        yield return ("cycle", [0, 0, .. groups, 0, 0x0D, 128, 0x10, 128, 1]);

        // Nested expressions: each one has the next one as its operands, which gives 31^16 paths
        yield return ("nested-and", [0, 0, .. groups, 0, .. Enumerable.Range(0, 20).SelectMany(i => new byte[] { 0xF8 }.Concat(Enumerable.Repeat((byte)(128 + i + 1), 31))), 0x08, 0]);
        yield return ("nested-or", [0, 0, .. groups, 0, .. Enumerable.Range(0, 20).SelectMany(i => new byte[] { (byte)(0xF8 + (i % 2 == 0 ? 3 : 0)) }.Concat(Enumerable.Repeat((byte)(128 + i + 1), 31))), 0x0B, 1]);
    }

    /// <summary>
    /// The first byte is a pattern (a gradient, or a colored or uncolored tiling pattern), a line cap and a line join, the
    /// second one the width of a line (0, one pixel, from 224) and the third one the current transformation matrix. The data is
    /// the points of the line: stroked with the pattern, it paints the pixels that the outline of the stroke paints when it is
    /// filled. A line thinner than a pixel paints those that it paints in black.
    /// </summary>
    [FuzzTarget("pdf-pattern-strokes", MaxLength = 32)]
    [FuzzSeedSource(nameof(GetPatternStrokeSeeds))]
    [FuzzDictionary(nameof(RenderingBytes))]
    internal static void PatternStrokes(byte options, byte widthByte, byte matrixByte, ReadOnlySpan<byte> data)
    {
        if (data.Length < 4)
            return;

        var pattern = options & 3;
        var (lineCap, cap) = (options & 4) != 0 ? (LineCap.Square, 2) : (LineCap.Butt, 0);
        var (lineJoin, join) = (options & 8) != 0 ? (LineJoin.Bevel, 2) : (LineJoin.Miter, 0);
        var isClosed = (options & 16) != 0;
        var width = widthByte >= 224 ? 0 : 2 + (widthByte % 32 / 2.0);
        var matrix = FuzzReader.Pick(StrokeMatrices, matrixByte);
        var numbers = matrix.Split(' ').Select(number => double.Parse(number, CultureInfo.InvariantCulture)).ToArray();

        // The pen is not the one of user space when it is thinner than a pixel
        var isThin = width * Math.Min(double.Hypot(numbers[0], numbers[1]), double.Hypot(numbers[2], numbers[3])) < 1;
        var line = new StringBuilder();
        var builder = new VectorPathBuilder();
        for (var i = 0; i + 1 < data.Length; i += 2)
        {
            var (x, y) = (data[i] % 65, data[i + 1] % 65);
            line.Append(CultureInfo.InvariantCulture, $"{x} {y} {(i == 0 ? 'm' : 'l')} ");
            _ = i == 0 ? builder.MoveTo(x, y) : builder.LineTo(x, y);
        }

        if (isClosed)
        {
            line.Append("h ");
            builder.Close();
        }

        // The round caps and joins are left out: the renderer flattens their arcs after the transformation, the outline before
        var outline = new StringBuilder();
        foreach (var segment in builder.Build().Widen(new Pen(new SolidBrush(new Rgba64(0, 0, 0)), isThin ? 1 : width) { LineCap = lineCap, LineJoin = lineJoin, MiterLimit = 4 }).EnumerateSegments())
        {
            switch (segment.Kind)
            {
                case PathSegmentKind.MoveTo:
                    outline.Append(CultureInfo.InvariantCulture, $"{segment.Point.X:0.########} {segment.Point.Y:0.########} m ");
                    break;
                case PathSegmentKind.LineTo:
                    outline.Append(CultureInfo.InvariantCulture, $"{segment.Point.X:0.########} {segment.Point.Y:0.########} l ");
                    break;
                case PathSegmentKind.Close:
                    outline.Append("h ");
                    break;
                default:
                    FuzzAssert.Fail($"The outline of a line without round caps and joins has a {segment.Kind} segment");
                    break;
            }
        }

        var (space, color) = pattern == 3 ? ("/Uncolored", "0 0.5 0 /P3") : ("/Pattern", "/P" + pattern.ToString(CultureInfo.InvariantCulture));
        var stroked = Render(string.Create(CultureInfo.InvariantCulture, $"{space} CS {color} SCN {matrix} cm {width} w {cap} J {join} j 4 M {line}S"));
        var filled = isThin ? PaintThrough() : Render($"{space} cs {color} scn {matrix} cm {outline}f");
        for (var i = 0; i < stroked.Length; i++)
        {
            var difference = Math.Max(Math.Abs(stroked[i].R - filled[i].R), Math.Max(Math.Abs(stroked[i].G - filled[i].G), Math.Abs(stroked[i].B - filled[i].B)));
            FuzzAssert.True(difference <= 2, $"The pixel ({i % 64}, {i / 64}) of the stroke is {stroked[i]} instead of {filled[i]}");
        }

        // The page painted with the pattern, seen through the line
        Rgba32[] PaintThrough()
        {
            var painted = Render($"{space} cs {color} scn 0 0 64 64 re f");
            var mask = Render(string.Create(CultureInfo.InvariantCulture, $"{matrix} cm {width} w {cap} J {join} j 4 M {line}S"));
            return [.. painted.Zip(mask, (pixel, black) => new Rgba32(Blend(pixel.R, black.R), Blend(pixel.G, black.R), Blend(pixel.B, black.R), 255))];
        }

        static byte Blend(byte color, byte background) => (byte)(background + (((255 - background) * color) + 127) / 255);

        static Rgba32[] Render(string content)
        {
            var bytes = CreatePdfASeed(
                content,
                "<< /Pattern << /P0 5 0 R /P1 6 0 R /P2 7 0 R /P3 8 0 R >> /ColorSpace << /Uncolored [/Pattern /DeviceRGB] >> >>",
                "/MediaBox [0 0 64 64]",
                "",
                "<< /PatternType 2 /Shading << /ShadingType 2 /ColorSpace /DeviceRGB /Coords [0 10 64 50] /Function 9 0 R /Extend [true true] >> >>",
                "<< /PatternType 2 /Shading << /ShadingType 3 /ColorSpace /DeviceRGB /Coords [20 40 0 30 32 40] /Function 9 0 R /Extend [true true] >> >>",
                PdfASeedStream("0 0 1 rg 0 0 12 12 re f 1 0 0 rg 0 0 12 5 re 0 0 4 12 re f", "/PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 12 12] /XStep 12 /YStep 12 /Matrix [1 0.2 0 1 3 1] /Resources << >>"),
                PdfASeedStream("0 0 6 12 re f", "/PatternType 1 /PaintType 2 /TilingType 1 /BBox [0 0 12 12] /XStep 12 /YStep 12 /Resources << >>"),
                "<< /FunctionType 2 /Domain [0 1] /C0 [1 0 0] /C1 [0 0 1] /N 1 >>");
            using var image = PdfRenderer.RenderPage(PdfDocument.Open(bytes).Pages[0], new PdfRenderOptions { UseSystemFonts = false });
            FuzzAssert.Equal(64, image.Width, "The page does not have its size");
            return Pixels(image);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetPatternStrokeSeeds()
    {
        for (byte i = 0; i < 8; i++)
        {
            yield return ("line-" + i.ToString(CultureInfo.InvariantCulture), [i, 16, i, 5, 40, 60, 40]);
        }

        yield return ("thin", [0, 255, 0, 5, 40, 60, 42]);
        yield return ("thin-wide", [3, 255, 6, 28, 10, 30, 60]);
        yield return ("thin-high", [1, 255, 7, 10, 30, 60, 28]);
        yield return ("rectangle", [16, 10, 0, 15, 15, 50, 15, 50, 50, 15, 50]);
        yield return ("miter", [2, 6, 1, 10, 10, 50, 20, 10, 30]);
        yield return ("crossing", [9, 20, 4, 10, 10, 50, 50, 10, 50, 50, 10]);
        yield return ("points", [5, 30, 3, 32, 32, 32, 32, 40, 32]);
    }

    /// <summary>
    /// The data is rectangles, of four bytes each, on the pixels of the page: each one is a clipping path inside the one
    /// before it, in a coordinate system moved, reflected or turned by the first byte. What is painted is the intersection
    /// of the rectangles.
    /// </summary>
    [FuzzTarget("pdf-nested-clips", MaxLength = 128)]
    [FuzzSeedSource(nameof(GetNestedClipSeeds))]
    [FuzzDictionary(nameof(RenderingBytes))]
    internal static void NestedClips(byte options, ReadOnlySpan<byte> data)
    {
        const int Size = 32;
        var content = new StringBuilder((options & 3) switch { 0 => "", 1 => "1 0 0 -1 0 32 cm ", 2 => "0 1 -1 0 32 0 cm ", _ => "2 0 0 2 0 0 cm " });
        var unit = (options & 3) == 3 ? 2 : 1;
        var (left, bottom, right, top) = (0, 0, Size, Size);
        for (var i = 0; i + 3 < data.Length; i += 4)
        {
            // A width or a height can be negative, and an empty rectangle hides everything
            var (x, y, width, height) = ((data[i] % 40) - 4, (data[i + 1] % 40) - 4, (sbyte)data[i + 2] % 40, (sbyte)data[i + 3] % 40);
            content.Append(CultureInfo.InvariantCulture, $"{x} {y} {width} {height} re {((options & 4) != 0 ? "W*" : "W")} n ");
            left = Math.Max(left, Math.Min(x, x + width) * unit);
            bottom = Math.Max(bottom, Math.Min(y, y + height) * unit);
            right = Math.Min(right, Math.Max(x, x + width) * unit);
            top = Math.Min(top, Math.Max(y, y + height) * unit);
        }

        content.Append("0 0 0 rg -10 -10 60 60 re f");
        var bytes = CreatePdfASeed(content.ToString(), "<< >>", "/MediaBox [0 0 32 32]", "");
        using var image = PdfRenderer.RenderPage(PdfDocument.Open(bytes).Pages[0], new PdfRenderOptions { UseSystemFonts = false });
        var pixels = Pixels(image);
        for (var row = 0; row < Size; row++)
        {
            for (var column = 0; column < Size; column++)
            {
                // The center of the pixel in the coordinates of the rectangles: the reflection, then the rotation
                var (x, y) = (options & 3) switch
                {
                    1 => (column, row),
                    2 => (Size - 1 - row, Size - 1 - column),
                    _ => (column, Size - 1 - row),
                };
                var expected = x >= left && x < right && y >= bottom && y < top ? new Rgba32(0, 0, 0) : new Rgba32(255, 255, 255);
                FuzzAssert.Equal(expected, pixels[(row * Size) + column], $"The pixel ({column}, {row}) is not clipped as the intersection of the rectangles");
            }
        }
    }

    /// <summary>
    /// The data is rectangles without height or without width, of three bytes each (the first byte of the data turns the
    /// page): each one paints the pixels it touches and only them, one pixel thick.
    /// </summary>
    [FuzzTarget("pdf-thin-rectangles", MaxLength = 64)]
    [FuzzSeedSource(nameof(GetThinRectangleSeeds))]
    [FuzzDictionary(nameof(RenderingBytes))]
    internal static void ThinRectangles(byte options, ReadOnlySpan<byte> data)
    {
        const int Size = 32;
        var isReflected = (options & 1) != 0;
        var content = new StringBuilder(isReflected ? "1 0 0 -1 0 32 cm 0 0 0 rg " : "0 0 0 rg ");
        var isPainted = new bool[Size * Size];
        for (var i = 0; i + 2 < data.Length; i += 3)
        {
            // In the middle of a pixel in the direction of the thickness, so that the pixel does not depend on a rounding
            var (position, start, length) = (data[i] % Size, (data[i + 1] % 40) - 4, (sbyte)data[i + 2] % 40);
            var isVertical = (data[i] & 0x80) != 0;
            content.Append(CultureInfo.InvariantCulture, $"{(isVertical ? $"{position}.5 {start} 0 {length}" : $"{start} {position}.5 {length} 0")} re {((options & 2) != 0 ? "f*" : "f")} ");
            for (var along = Math.Max(0, Math.Min(start, start + length)); along < Math.Min(Size, Math.Max(start, start + length)); along++)
            {
                var (x, y) = isVertical ? (position, along) : (along, position);
                isPainted[((isReflected ? y : Size - 1 - y) * Size) + x] = true;
            }
        }

        var bytes = CreatePdfASeed(content.ToString(), "<< >>", "/MediaBox [0 0 32 32]", "");
        using var image = PdfRenderer.RenderPage(PdfDocument.Open(bytes).Pages[0], new PdfRenderOptions { UseSystemFonts = false });
        var pixels = Pixels(image);
        for (var i = 0; i < pixels.Length; i++)
        {
            FuzzAssert.Equal(isPainted[i] ? new Rgba32(0, 0, 0) : new Rgba32(255, 255, 255), pixels[i], $"The pixel ({i % Size}, {i / Size}) is not the one of the rectangles");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetThinRectangleSeeds()
    {
        yield return ("horizontal", [0, 10, 8, 16]);
        yield return ("vertical", [1, 0x8A, 8, 16]);
        yield return ("reversed", [2, 10, 30, 0xEC, 0x8A, 30, 0xEC]);
        yield return ("empty", [0, 10, 8, 0]);
        yield return ("outside", [3, 5, 0, 39, 0x85, 39, 39]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetNestedClipSeeds()
    {
        yield return ("none", [0]);
        yield return ("one", [0, 8, 8, 16, 16]);
        yield return ("nested", [1, .. Enumerable.Range(0, 8).SelectMany(i => new[] { (byte)(5 + i), (byte)(6 + i), (byte)(28 - (2 * i)), (byte)(27 - (2 * i)) })]);
        yield return ("growing", [2, .. Enumerable.Range(0, 8).SelectMany(i => new[] { (byte)(12 - i), (byte)(12 - i), (byte)(12 + (2 * i)), (byte)(12 + (2 * i)) })]);
        yield return ("crossing", [4, 4, 14, 32, 8, 14, 4, 8, 32]);
        yield return ("apart", [3, 4, 4, 5, 5, 14, 14, 3, 3]);
        yield return ("reversed", [0, 30, 30, 0xEC, 0xEC, 28, 10, 0xF0, 12]);
        yield return ("empty", [0, 8, 8, 0, 10]);
    }

    /// <summary>
    /// The first byte is the type of an annotation that the library adds, and the others are its opacities, set one after
    /// the other. Its appearance has the last one: it is drawn without the entry of the annotation, and flattened, as with
    /// it. An annotation that is opaque again is drawn as the annotation whose opacity never changed.
    /// </summary>
    [FuzzTarget("pdf-annotation-opacity", MaxLength = 8)]
    [FuzzSeedSource(nameof(GetAnnotationOpacitySeeds))]
    [FuzzDictionary(nameof(RenderingBytes))]
    internal static void AnnotationOpacities(byte kind, ReadOnlySpan<byte> opacities)
    {
        var (document, annotation) = Create();
        var isUpdated = false;
        foreach (var opacity in opacities)
        {
            annotation.Opacity = opacity / 255.0;
            if (opacity % 5 == 1)
            {
                isUpdated = true;
                FuzzAssert.True(annotation.UpdateAppearance(), "The library does not draw an annotation it added");
            }
        }

        var expected = Render(document);
        annotation.Dictionary.Remove(PdfName.Create("CA"));
        Check(expected, Render(document), 0, "The appearance does not have the opacity of the annotation");

        // The update can draw the annotation in another way than its creation
        if (!isUpdated)
        {
            annotation.Opacity = 1;
            Check(Render(Create().Document), Render(document), 0, "The annotation is not opaque again");
        }

        annotation.Opacity = opacities.Length > 0 ? opacities[^1] / 255.0 : 1;
        FuzzAssert.Equal(1, document.FlattenAnnotations(new PdfAnnotationFlattenOptions { Filter = _ => true }), "The annotation is not flattened");
        Check(expected, Render(document), 1, "The flattened annotation does not have the opacity of the annotation");

        (PdfDocument Document, PdfMarkupAnnotation Annotation) Create()
        {
            var created = new PdfDocument();
            var page = created.Pages.Add(new PdfSize(64, 64));
            page.CreateContentBuilder().SetFillRgb(0.2, 0, 0.4).Rectangle(0, 0, 64, 30).Fill().Complete();
            var annotations = page.Annotations;
            var box = new PdfRectangle(8, 8, 56, 56);
            PdfPoint[] points = [new(12, 12), new(50, 20), new(30, 52)];
            var color = PdfColor.FromRgb(0.9, 0.6, 0.1);
            var fill = PdfColor.FromRgb(0.1, 0.8, 0.3);
            return (created, (kind % 14) switch
            {
                0 => annotations.AddTextMarkup(PdfTextMarkupKind.Highlight, [box]),
                1 => annotations.AddTextMarkup(PdfTextMarkupKind.Underline, [box]),
                2 => annotations.AddTextMarkup(PdfTextMarkupKind.Squiggly, [box]),
                3 => annotations.AddTextMarkup(PdfTextMarkupKind.StrikeOut, [box]),
                4 => annotations.AddSquare(box, color, fill, 6),
                5 => annotations.AddCircle(box, color, fill, 6),
                6 => annotations.AddLine(points[0], points[1], color, 5, PdfLineEnding.Circle, PdfLineEnding.ClosedArrow),
                7 => annotations.AddPolygon(points, color, fill, 5),
                8 => annotations.AddPolyLine(points, color, 5),
                9 => annotations.AddInk([points, [new PdfPoint(10, 40), new PdfPoint(54, 30)]], color, 5),
                10 => annotations.AddCaret(box, color: color),
                11 => annotations.AddStamp(box, "DRAFT", color),
                12 => annotations.AddFreeText(box, "Text", fontSize: 10, color: color),
                _ => annotations.AddNote(new PdfPoint(20, 20), "note", color),
            });
        }

        static Rgba32[] Render(PdfDocument document)
        {
            using var image = PdfRenderer.RenderPage(PdfDocument.Open(document.ToByteArray()).Pages[0], new PdfRenderOptions { UseSystemFonts = false });
            return Pixels(image);
        }

        static void Check(Rgba32[] expected, Rgba32[] actual, int tolerance, string message)
        {
            FuzzAssert.Equal(expected.Length, actual.Length, "The page does not have its size");
            for (var i = 0; i < expected.Length; i++)
            {
                var (x, y) = (expected[i], actual[i]);
                FuzzAssert.True(Math.Abs(x.R - y.R) <= tolerance && Math.Abs(x.G - y.G) <= tolerance && Math.Abs(x.B - y.B) <= tolerance, $"{message}: the pixel ({i % 64}, {i / 64}) is {y} instead of {x}");
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetAnnotationOpacitySeeds()
    {
        for (byte i = 0; i < 14; i++)
        {
            yield return ("annotation-" + i.ToString(CultureInfo.InvariantCulture), [i, 200, 128]);
        }

        yield return ("opaque", [0, 255]);
        yield return ("unchanged", [4]);
        yield return ("transparent", [7, 0]);
        yield return ("updated", [0, 100, 51, 255, 102]);
    }
}
