using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Pdf.Layout;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Fuzz;

public static partial class PdfFuzzTargets
{
    // The characters of the texts of mixed directions: they have a width, so that the order of the text is the one of the
    // positions. The Arabic letters have a glyph in the font of the text, the other characters in the fallback font.
    private static readonly Lazy<string> DirectionCharacters = new(() =>
    {
        var arabic = LoadFont("NotoNaskhArabic-Regular.subset.ttf");
        var letters = Enumerable.Range(0x0621, 0x2A).Select(c => (char)c).Where(c => char.IsLetter(c) && arabic.CanEncode(c.ToString())).Take(12);
        return "abcde  \n12(),.[]-+%/<>" + string.Concat(letters);
    });

    private static readonly string[] AutomaticColumnTokens = ["|", "\n", "\u00AD", "\u200B", "\t", " ", "-", "\u00A0", "AV", "To", "i", "W"];

    /// <summary>
    /// The input is a width, the length of a run, an alignment, then the characters of a text of mixed directions. The
    /// characters of each line are displayed in the order of the bidirectional algorithm (UAX #9), resolved in the whole
    /// paragraph, whether the line is justified or not, and the document has its text inside the margins.
    /// </summary>
    [FuzzTarget("pdf-flow-directions", MaxLength = 512)]
    [FuzzSeedSource(nameof(GetFlowDirectionSeeds))]
    internal static void FlowDirections(byte widthByte, byte runLengthByte, byte alignmentByte, ReadOnlySpan<byte> data)
    {
        var characters = DirectionCharacters.Value;
        var builder = new StringBuilder();
        foreach (var value in data)
        {
            // One space between the words, and none around the line breaks: each character of a line has one place in the text
            var c = characters[value % characters.Length];
            if (c is ' ' or '\n' && (builder.Length == 0 || builder[^1] is ' ' or '\n'))
                continue;

            builder.Append(c);
        }

        var text = builder.ToString().TrimEnd(' ', '\n');
        if (text.Length == 0)
            return;

        var runLength = 1 + (runLengthByte % 32);
        var width = 30d + widthByte;
        var arabic = FallbackFonts.Value[2];
        var helvetica = FallbackFonts.Value[3];
        var runs = new List<FlowRun>();
        for (var start = 0; start < text.Length;)
        {
            // The runs of one font, as the fallback fonts give them
            var isArabic = arabic.CanEncode(text[start].ToString());
            var end = start + 1;
            while (end < text.Length && end - start < runLength && arabic.CanEncode(text[end].ToString()) == isArabic)
            {
                end++;
            }

            runs.Add(new FlowRun(text[start..end], new PdfTextStyle { Font = isArabic ? arabic : helvetica }, Link: null));
            start = end;
        }

        // The levels of the characters: each line of the text has the direction of the first strong character of the text
        var rightToLeft = UnicodeBidi.GetParagraphLevel(text) == 1;
        var levels = new byte[text.Length];
        for (var start = 0; start < text.Length;)
        {
            var end = text.IndexOf('\n', start, StringComparison.Ordinal) is >= 0 and var index ? index + 1 : text.Length;
            UnicodeBidi.ResolveLevels(text.AsSpan(start, end - start), rightToLeft ? UnicodeBidiDirection.RightToLeft : UnicodeBidiDirection.LeftToRight, levels.AsSpan(start, end - start));
            start = end;
        }

        var position = 0;
        foreach (var line in FlowText.Break([.. runs], run => (run.Style!.Font!, 10, PdfColor.Black), width, 1.2))
        {
            var lineText = string.Concat(line.Fragments.Select(fragment => fragment.Text));
            while (position < text.Length && text[position] is ' ' or '\n' && !lineText.StartsWith(text[position], StringComparison.Ordinal))
            {
                position++;
            }

            FuzzAssert.True(string.CompareOrdinal(text, position, lineText, 0, lineText.Length) == 0, "The lines do not have the characters of the text");
            FuzzAssert.Equal(rightToLeft, line.RightToLeft, "A line does not have the direction of the text");
            var lineLevels = levels.AsSpan(position, lineText.Length).ToArray();
            UnicodeBidi.ResetLineLevels(lineText, rightToLeft ? 1 : 0, lineLevels);
            var order = new int[lineText.Length];
            UnicodeBidi.GetVisualOrder(lineText, lineLevels, order);
            var expected = string.Concat(order.Select(i => lineText[i]));
            FuzzAssert.Equal(expected, GetDisplayedText(line.Fragments), "The characters of a line are not in display order");
            FuzzAssert.Equal(expected.Replace(" ", "", StringComparison.Ordinal), GetDisplayedText(line.GetWords()).Replace(" ", "", StringComparison.Ordinal), "The words of a justified line are not in display order");
            position += lineText.Length;
        }

        FuzzAssert.Equal(text.Length, position, "The lines do not have all the characters of the text");

        var flow = new PdfFlowDocument(new PdfFlowOptions
        {
            Font = arabic,
            FallbackFonts = [helvetica],
            PageSize = new PdfSize(40 + width, 300),
            MarginLeft = 20,
            MarginRight = 20,
            Header = (_, _) => text.Split('\n')[0],
        });
        flow.Paragraph(text, new PdfParagraphStyle { Alignment = (PdfTextAlignment)(alignmentByte % 4) }).List([text]).Heading(1, text);
        var document = flow.Build();
        foreach (var page in PdfDocument.Open(document.ToByteArray()).Pages)
        {
            // The header is centered on the page, whatever its width
            foreach (var line in page.ExtractTextLayout().Lines.Where(line => line.Bounds.Top < 230))
            {
                FuzzAssert.True(line.Bounds.Left >= 15 && line.Bounds.Right <= 25 + width, $"A line is outside of the margins: {line.Bounds}");
            }
        }

        static string GetDisplayedText(List<FlowFragment> fragments)
        {
            var positions = FlowLine.GetPositions(fragments, 20, spaceExtra: 1);
            var result = new StringBuilder();
            foreach (var i in Enumerable.Range(0, positions.Length).OrderBy(i => positions[i]))
            {
                var fragment = fragments[i];
                result.Append(fragment.Level % 2 == 1 ? new string([.. fragment.Text.Reverse()]) : fragment.Text);
            }

            return result.ToString();
        }
    }

    /// <summary>
    /// The input is a number of columns, the alignments of the columns, then the cells: an alignment byte, a span byte and a
    /// text up to a zero byte. A table whose alignments come from its columns and its cells is laid out as the same table with
    /// the alignment in the style of each paragraph, also when its rows are split between pages.
    /// </summary>
    [FuzzTarget("pdf-flow-table-alignment", MaxLength = 1024)]
    [FuzzSeedSource(nameof(GetFlowTableAlignmentSeeds))]
    internal static void FlowTableAlignment(byte columnCountByte, ushort columnAlignmentBits, ReadOnlySpan<byte> data)
    {
        var columnCount = 1 + (columnCountByte % 4);
        var columnAlignments = new PdfTextAlignment?[columnCount];
        for (var i = 0; i < columnCount; i++)
        {
            columnAlignments[i] = GetAlignment(columnAlignmentBits >> (i * 3));
        }

        // The columns are filled from left to right, so the first column of each cell is known
        var hasHeader = (columnCountByte & 4) != 0;
        var rows = new List<List<(string Text, PdfTextAlignment? Cell, PdfTextAlignment? Paragraph, int Column, int Span)>> { new() };
        var column = 0;
        while (data.Length >= 2 && rows.Count <= 32)
        {
            var alignmentByte = data[0];
            var spanByte = data[1];
            data = data[2..];
            var end = data.IndexOf((byte)0);
            var text = new string([.. (end < 0 ? data : data[..end]).ToArray().Select(value => value == '\n' ? '\n' : (char)(' ' + (value % 95)))]);
            data = end < 0 ? [] : data[(end + 1)..];
            if (column == columnCount)
            {
                rows.Add([]);
                column = 0;
            }

            var span = 1 + (spanByte % (columnCount - column));
            rows[^1].Add((text, GetAlignment(alignmentByte), GetAlignment(alignmentByte >> 3), column, span));
            column += span;
        }

        var actual = Build(resolve: false);
        var expected = Build(resolve: true);
        FuzzAssert.Equal(expected.Pages.Count, actual.Pages.Count, "The alignments change the number of pages");
        for (var i = 0; i < expected.Pages.Count; i++)
        {
            FuzzAssert.True(expected.Pages[i].GetContentData().AsSpan().SequenceEqual(actual.Pages[i].GetContentData()), "The alignment of a cell or of a column is not the one of its paragraphs");
        }

        PdfDocument Build(bool resolve)
        {
            var flow = new PdfFlowDocument(new PdfFlowOptions { PageSize = new PdfSize(240, 160), MarginLeft = 20, MarginRight = 20, MarginTop = 20, MarginBottom = 20 });
            flow.Table(table =>
            {
                table.Columns(Enumerable.Repeat(1d, columnCount).ToArray());
                if (!resolve)
                {
                    table.ColumnAlignments(columnAlignments);
                }

                for (var i = 0; i < rows.Count; i++)
                {
                    var row = rows[i];
                    if (i == 0 && hasHeader)
                    {
                        table.HeaderRow(cells => AddCells(cells, row));
                    }
                    else
                    {
                        table.Row(cells => AddCells(cells, row));
                    }
                }
            });
            return flow.Build();

            void AddCells(PdfFlowRowBuilder cells, List<(string Text, PdfTextAlignment? Cell, PdfTextAlignment? Paragraph, int Column, int Span)> row)
            {
                foreach (var cell in row)
                {
                    var alignment = resolve ? cell.Paragraph ?? cell.Cell ?? columnAlignments[cell.Column] : cell.Paragraph;
                    var style = new PdfParagraphStyle { SpaceAfter = 0, Alignment = alignment };
                    if (resolve || cell.Cell is null)
                    {
                        cells.Cell(content => content.Paragraph(cell.Text, style), cell.Span);
                    }
                    else if (cell.Paragraph is null)
                    {
                        cells.Cell(cell.Text, cell.Cell.Value, cell.Span);
                    }
                    else
                    {
                        cells.Cell(content => content.Paragraph(cell.Text, style), cell.Cell.Value, cell.Span);
                    }
                }
            }
        }

        // The values from 4 are no alignment
        static PdfTextAlignment? GetAlignment(int bits) => (bits & 7) is < 4 and var value ? (PdfTextAlignment)value : null;
    }

    private static IEnumerable<(string Name, byte[] Data)> GetFlowTableAlignmentSeeds()
    {
        var words = string.Join(' ', Enumerable.Repeat("word", 60));

        // Two columns, at the left and at the right, with a header row; the cells have no alignment (0x3F) unless they give one
        yield return FuzzSeed.FromText("invoice", [5, 0x10, 0x00], "\u003F\0Description\0\u003F\0Amount\0\u003F\0Training\0\u003F\0950.00\0\u003A\0Total\0\u003F\0950.00");
        yield return FuzzSeed.FromText("spans", [2, 0x0A, 0x00], "\u003F\u0001Two columns\0\u003F\0a\0\u0039\u0002Three columns");
        yield return FuzzSeed.FromText("style", [1, 0x12, 0x00], "\u0002\0Left\0\u000A\0Center\0\u0017\0Right\0\u001F\0Justified text of several lines");
        yield return FuzzSeed.FromText("tall-row", [5, 0x10, 0x00], "\u003F\0a\0\u003F\0b\0\u003F\0c\0\u003F\0" + words);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetFlowDirectionSeeds()
    {
        // Letters of the characters above: 22 and more are the Arabic ones
        yield return ("latin-in-arabic", [200, 31, 3, .. FromPattern("ABCD EFGH ABCD ab cde EFG (12) AB. abc DEF")]);
        yield return ("arabic-in-latin", [120, 31, 1, .. FromPattern("abc ABCD EFGH IJ abc 12 ABC [de] + AB")]);
        yield return ("line-breaks", [60, 2, 2, .. FromPattern("ABC\nabc DE\nab cd 1,2%")]);

        static byte[] FromPattern(string pattern) => [.. pattern.Select(c => (byte)(char.IsAsciiLetterUpper(c) ? 22 + c - 'A' : "abcde  \n12(),.[]-+%/<>".IndexOf(c, StringComparison.Ordinal)))];
    }

    /// <summary>
    /// The input is a font, a font size, a padding, then the texts of the cells of a row, separated by <c>|</c>. The columns
    /// are automatic and the rectangle has room for them: no paragraph of a cell is broken into lines.
    /// </summary>
    [FuzzTarget("pdf-table-auto-columns", MaxLength = 512)]
    [FuzzSeedSource(nameof(GetAutomaticColumnSeeds))]
    [FuzzDictionary(nameof(AutomaticColumnTokens))]
    internal static void AutomaticColumns(byte fontIndex, byte sizeByte, byte paddingByte, string input)
    {
        var font = FuzzReader.Pick(TextWrappingFonts.Value, fontIndex);
        var text = new string([.. input.Take(300).Where(c => c is '\n' or '\t' or PdfTextWrapper.SoftHyphen or PdfTextWrapper.ZeroWidthSpace || (!char.IsSurrogate(c) && !PdfTextWrapper.IsMandatoryBreak(c) && font.CanEncode(c.ToString())))]);
        var cells = text.Split('|');
        var table = new PdfTable { Font = font, FontSize = 1 + (sizeByte / 7d), CellPadding = paddingByte / 13d };
        foreach (var _ in cells)
        {
            table.Columns.Add(new PdfTableColumn(PdfTableColumnWidth.Auto));
        }

        table.AddRow(cells);
        var lineCount = cells.Max(cell => PdfTextWrapper.Wrap(cell, font, table.FontSize, double.PositiveInfinity).Count);
        var contentHeight = ((font.Ascent - font.Descent) * table.FontSize / 1000) + ((lineCount - 1) * table.LineHeight * table.FontSize);

        var builder = new PdfDocument().Pages.Add(PdfSize.A4).CreateContentBuilder();
        var result = builder.DrawTable(table, new PdfRectangle(100 / 3d, 0, 100_000, 100_000));

        FuzzAssert.True(result.IsComplete, "The table is not drawn");
        var height = 100_000 - result.Bottom;
        FuzzAssert.True(Math.Abs(height - contentHeight - (2 * table.CellPadding)) < 1e-6, $"The text of an automatic column is broken into lines: the height is {height} for {lineCount} lines");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetAutomaticColumnSeeds()
    {
        yield return FuzzSeed.FromText("words", [4, 63, 52], "Product|Quantity|Unit price|$310.00");
        yield return FuzzSeed.FromText("embedded", [14, 70, 40], "AVATAR|Office|To");
        yield return FuzzSeed.FromText("soft-hyphens", [4, 60, 0], "co\u00ADop\u00ADi|a\u00AD|x\u200By\tz");
        yield return FuzzSeed.FromText("paragraphs", [8, 63, 3], "one\ntwo three|four");
    }

    /// <summary>
    /// The input is a font, a font size, the size of a text box, an alignment, then a text. The text drawn box after box from
    /// the positions of the lines that do not fit has the content, and the errors, of the text drawn from the texts left.
    /// </summary>
    [FuzzTarget("pdf-text-box-chain", MaxLength = 1024)]
    [FuzzSeedSource(nameof(GetTextBoxChainSeeds))]
    [FuzzDictionary(nameof(TextWrappingTokens))]
    internal static void TextBoxChain(byte fontIndex, byte sizeByte, byte widthByte, byte heightByte, byte alignmentByte, string text)
    {
        var font = FuzzReader.Pick(TextWrappingFonts.Value, fontIndex);
        var size = 1 + (sizeByte / 8d);
        var area = new PdfRectangle(0, 0, widthByte, heightByte * 2);
        var options = new PdfTextBoxOptions { Alignment = (PdfTextAlignment)(alignmentByte % 4) };
        var index = 0;
        var remaining = text;
        for (var i = 0; i < 32; i++)
        {
            var (expected, expectedError) = Draw(builder => builder.DrawTextBox(remaining, font, size, area, options, out remaining));
            var start = index;
            var (actual, actualError) = Draw(builder => builder.DrawTextBox(text, start, font, size, area, options, out index));
            FuzzAssert.Equal(expectedError, actualError, "The error depends on the text before the position");
            FuzzAssert.True(expected.AsSpan().SequenceEqual(actual), "The content depends on the text before the position");
            if (expectedError is not null)
                return;

            FuzzAssert.Equal(text.Length - remaining.Length, index, "The position is not the one of the text left");
            FuzzAssert.True(index > start || index == text.Length || actual.Length == 0, "A box has lines and the position does not move");
            if (index == start || index == text.Length)
                return;
        }

        static (byte[] Content, string? Error) Draw(Action<PdfContentBuilder> draw)
        {
            var page = new PdfDocument().Pages.Add(PdfSize.A4);
            string? error = null;
            try
            {
                draw(page.CreateContentBuilder());
            }
            catch (ArgumentException ex)
            {
                error = ex.Message;
            }

            return (page.GetContentData(), error);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetTextBoxChainSeeds()
    {
        yield return FuzzSeed.FromText("words", [4, 72, 60, 8, 0], "The quick brown fox jumps over the lazy dog, then goes back.");
        yield return FuzzSeed.FromText("embedded-justified", [14, 72, 90, 12, 3], "AVATAR Office AVATAR To Office\n\nAVATAR To Office AVATAR");
        yield return FuzzSeed.FromText("soft-hyphens", [4, 60, 30, 8, 1], "extra\u00ADordinary\u200Bwords\tand\u2029paragraphs");
        yield return FuzzSeed.FromText("long-word", [0, 40, 10, 10, 2], new string('x', 60));
        yield return FuzzSeed.FromText("no-room", [0, 72, 60, 1, 0], "one two");
        yield return FuzzSeed.FromText("missing-glyph", [0, 72, 30, 8, 0], "one two three \u4E2D");
    }

    // The numbers of the operators: the usual ones, then those whose sums and products are not finite
    private static readonly double[] OperandValues = [0, 1, -1, 0.5, 10, 100, -250.25, 1e-300, 1e10, 1e300, double.MaxValue, double.MinValue, double.NaN, double.PositiveInfinity, double.NegativeInfinity];

    /// <summary>
    /// Each operator is a byte, then a byte per number. An operator that throws leaves the content and the state of the
    /// builder unchanged, and the content of a page drawn this way has balanced operators with finite operands.
    /// </summary>
    [FuzzTarget("pdf-content-operators", MaxLength = 512)]
    [FuzzSeedSource(nameof(GetContentOperatorSeeds))]
    internal static void ContentOperators(ReadOnlySpan<byte> data)
    {
        var embedded = TextWrappingFonts.Value[^2];
        var helvetica = FallbackFonts.Value[3];
        var page = new PdfDocument().Pages.Add(PdfSize.A4);
        var builder = page.CreateContentBuilder();
        var content = page.GetContentData();
        for (var count = 0; count < 64 && data.Length > 0; count++)
        {
            var state = (builder.IsInTextObject, builder.GraphicsStateDepth, builder.MarkedContentDepth);
            var name = data[0] % 24;
            data = data[1..];
            try
            {
                Run(name, ref data);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                FuzzAssert.Equal(state, (builder.IsInTextObject, builder.GraphicsStateDepth, builder.MarkedContentDepth), "An operator that is refused changes the state");
                FuzzAssert.True(content.AsSpan().SequenceEqual(page.GetContentData()), "An operator that is refused changes the content");
            }

            content = page.GetContentData();
        }

        if (builder.IsInTextObject)
        {
            builder.EndText();
        }

        for (var depth = builder.MarkedContentDepth; depth > 0; depth--)
        {
            builder.EndMarkedContent();
        }

        for (var depth = builder.GraphicsStateDepth; depth > 0; depth--)
        {
            builder.RestoreGraphicsState();
        }

        builder.Complete();
        page.ExtractText();

        void Run(int name, ref ReadOnlySpan<byte> data)
        {
            switch (name)
            {
                case 0: builder.SaveGraphicsState(); break;
                case 1: builder.RestoreGraphicsState(); break;
                case 2: builder.BeginText(); break;
                case 3: builder.EndText(); break;
                case 4: builder.SetFont(helvetica, Next(ref data)); break;
                case 5: builder.SetFont(embedded, Next(ref data)); break;
                case 6: builder.SetTextRise(Next(ref data)); break;
                case 7: builder.ShowText("AV fi"); break;
                case 8: builder.ShowText(PdfTextSegment.FromText("a"), PdfTextSegment.FromText("b")); break;
                case 9: builder.ShowText("a", embedded, Next(ref data), [helvetica]); break;
                case 10: builder.ShowGlyphs([new PdfGlyph(1, Next(ref data), Next(ref data)), new PdfGlyph(2, Next(ref data), Next(ref data))], "ab"); break;
                case 11: builder.SetTextMatrix(new PdfMatrix(1, 0, 0, Next(ref data), Next(ref data), 0)); break;
                case 12: builder.SetDashPattern([Next(ref data), Next(ref data)], Next(ref data)); break;
                case 13: builder.Ellipse(Next(ref data), Next(ref data), Next(ref data), Next(ref data)); break;
                case 14: builder.Rectangle(new PdfRectangle(Next(ref data), Next(ref data), Next(ref data), Next(ref data))); break;
                case 15: builder.DrawText("AV", (data.Length & 1) == 0 ? embedded : helvetica, Next(ref data), Next(ref data), Next(ref data)); break;
                case 16: builder.DrawTextBox("a b\nc", (data.Length & 1) == 0 ? embedded : helvetica, Next(ref data), new PdfRectangle(Next(ref data), Next(ref data), Next(ref data), Next(ref data)), new PdfTextBoxOptions { Alignment = (PdfTextAlignment)(data.Length % 4), LineHeight = Next(ref data) }); break;
                case 17: builder.DrawInvisibleText([new PdfTextCluster("a(", Next(ref data), Next(ref data), Next(ref data))], Next(ref data), new PdfMatrix(1, 0, 0, Next(ref data), Next(ref data), 0)); break;
                case 18: builder.DrawImage(PdfImage.FromBilevel([0], 1, 1), Next(ref data), Next(ref data), Next(ref data), Next(ref data)); break;
                case 19:
                    var table = new PdfTable(new PdfTableColumn(PdfTableColumnWidth.Auto), new PdfTableColumn(PdfTableColumnWidth.Relative())) { FontSize = Next(ref data), CellPadding = Next(ref data) };
                    table.AddRow("a", "b c").Background = PdfColor.Black;
                    builder.DrawTable(table, new PdfRectangle(Next(ref data), Next(ref data), Next(ref data), Next(ref data)));
                    break;
                case 20: builder.BeginMarkedContent("Span"); break;
                case 21: builder.EndMarkedContent(); break;
                case 22: builder.SetFillColorComponents(Next(ref data), Next(ref data)); break;
                default: builder.Transform(new PdfMatrix(Next(ref data), Next(ref data), Next(ref data), Next(ref data), Next(ref data), Next(ref data))); break;
            }
        }

        static double Next(ref ReadOnlySpan<byte> data) => FuzzReader.Pick(OperandValues, FuzzReader.ReadByte(ref data));
    }

    private static IEnumerable<(string Name, byte[] Data)> GetContentOperatorSeeds()
    {
        yield return ("text", [0, 2, 5, 4, 6, 1, 11, 1, 5, 7, 8, 9, 4, 10, 0, 0, 5, 1, 3, 1]);
        yield return ("not-finite", [22, 3, 13, 15, 12, 1, 1, 14, 4, 4, 13, 2, 5, 12, 3, 13, 4, 4, 13, 4, 19, 4, 1, 0, 0, 12, 5]);
        yield return ("boxes", [16, 4, 0, 0, 5, 5, 1, 17, 1, 1, 1, 1, 1, 1, 18, 1, 1, 1, 1, 19, 1, 1, 0, 0, 5, 5, 20, 21]);
    }

    /// <summary>The content the blocks of a flow document have, to find what the layout leaves out or draws twice.</summary>
    private sealed class FlowContent
    {
        private readonly Dictionary<char, int> _characters = [];

        public int Images { get; set; }

        public int Drawings { get; set; }

        public void Add(string text) => Count(_characters, text, 1);

        /// <summary>Checks that the pages show the characters and the images once, apart from the artifacts: the repeated header rows, the header and the footer.</summary>
        public void CheckIsDrawnOnce(PdfDocument document)
        {
            var characters = new Dictionary<char, int>(_characters);
            var images = 0;
            foreach (var page in document.Pages)
            {
                RemoveArtifacts(page);
                images += page.GetImages().Count;
                foreach (var line in page.ExtractTextLayout().Lines)
                {
                    foreach (var glyph in line.Glyphs)
                    {
                        Count(characters, glyph.Text, -1);
                    }
                }
            }

            var differences = string.Join(", ", characters.Where(item => item.Value != 0).Select(item => $"U+{(int)item.Key:X4}: {-item.Value}"));
            FuzzAssert.Equal("", differences, "The characters are not drawn once");
            FuzzAssert.Equal(Images, images, "The images are not drawn once");
        }

        // The hyphens at the ends of the lines are not in the text, the zero width spaces are not shown, and a control character
        // has no text in WinAnsiEncoding. The brackets of a right-to-left text are drawn mirrored: a bracket and its mirror are
        // the same character. A format character that the font has no glyph for is not drawn
        private static void Count(Dictionary<char, int> characters, string text, int value)
        {
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (!char.IsWhiteSpace(c) && !char.IsControl(c) && char.GetUnicodeCategory(text, i) is not UnicodeCategory.Format && c is not '-')
                {
                    var key = UnicodeProperties.TryGetBidiMirroringGlyph(c, out var mirrored) && mirrored < c ? (char)mirrored : c;
                    characters[key] = characters.GetValueOrDefault(key) + value;
                }
            }
        }

        // The flow documents write an operator per line, and an artifact has no other marked content
        private static void RemoveArtifacts(PdfPage page)
        {
            var result = new StringBuilder();
            var isArtifact = false;
            foreach (var line in Encoding.Latin1.GetString(page.GetContentData()).Split('\n'))
            {
                isArtifact |= line.StartsWith("/Artifact", StringComparison.Ordinal);
                if (!isArtifact)
                {
                    result.Append(line).Append('\n');
                }

                isArtifact &= line != "EMC";
            }

            page.Dictionary[PdfNames.Contents] = new PdfStream(new PdfDictionary(), Encoding.Latin1.GetBytes(result.ToString()));
        }
    }
}
