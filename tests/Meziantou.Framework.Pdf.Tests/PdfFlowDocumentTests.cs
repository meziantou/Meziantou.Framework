using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Meziantou.Framework.Imaging;
using Meziantou.Framework.Pdf.Layout;
using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Rendering;

namespace Meziantou.Framework.Pdf.Tests;

public sealed class PdfFlowDocumentTests
{
    private static readonly PdfFlowOptions SmallPages = Small();

    [Fact]
    public void Example_FlowDocument()
    {
        #region Pdf_FlowDocument
        var flow = new PdfFlowDocument(new PdfFlowOptions
        {
            Title = "Quarterly report",
            Language = "en-US",
            Footer = (page, count) => $"Page {page} of {count}",
        });
        flow.TableOfContents()
            .Heading(1, "Summary")
            .Paragraph(text => text
                .Text("Sales grew by ")
                .Text("12%", new PdfTextStyle { Font = PdfFont.GetStandardFont(PdfStandardFont.HelveticaBold) })
                .Text(". See ")
                .Link("the website", new Uri("https://example.com")))
            .List(["North: +8%", "South: +15%"])
            .Heading(1, "Details")
            .Table(table => table
                .Columns(2, 1)
                .HeaderRow("Region", "Sales")
                .Row("North", "1,200")
                .Row("South", "1,500"));

        var document = flow.Build();
        #endregion

        var read = PdfDocument.Open(document.ToByteArray());
        var text = string.Join('\n', read.Pages.Select(page => page.ExtractText()));
        Assert.Contains("Sales grew by 12%. See the website", text);
        Assert.Contains("Page 1 of 1", text);
        Assert.Equal(["Summary", "Details"], read.Outlines.Select(item => item.Title));
        Assert.Equal("Quarterly report", read.Information.Title);
        Assert.Equal("en-US", read.Language);
        var root = Assert.Single(read.StructureTree.Elements);
        Assert.Equal("Document", root.Type);
        Assert.Equal(["TOC", "H1", "P", "L", "H1", "Table"], root.Children.Select(element => element.Type));
        var link = Assert.IsType<PdfLinkAnnotation>(read.Pages[0].Annotations.Single(annotation => annotation is PdfLinkAnnotation { Uri: not null }));
        Assert.Equal(new Uri("https://example.com"), link.Uri);
        Assert.Equal("the website", link.Contents);
    }

    [Fact]
    public void TheTextFlowsToTheNextPagesInsideTheMargins()
    {
        var flow = new PdfFlowDocument(SmallPages);
        for (var i = 0; i < 40; i++)
        {
            flow.Paragraph(string.Create(CultureInfo.InvariantCulture, $"Paragraph {i}: the quick brown fox jumps over the lazy dog, again and again, until the line breaks."));
        }

        var read = PdfDocument.Open(flow.Build().ToByteArray());

        Assert.True(read.Pages.Count > 3);
        foreach (var page in read.Pages)
        {
            foreach (var line in page.ExtractTextLayout().Lines)
            {
                Assert.True(line.Bounds.Left >= 29.5 && line.Bounds.Right <= 270.5, $"{line.Text}: {line.Bounds}");
                Assert.True(line.Bounds.Bottom >= 25 && line.Bounds.Top <= 275, $"{line.Text}: {line.Bounds}");
            }
        }

        var all = string.Join(' ', read.Pages.Select(page => page.ExtractText().ReplaceLineEndings(" ")));
        for (var i = 0; i < 40; i++)
        {
            Assert.Contains(string.Create(CultureInfo.InvariantCulture, $"Paragraph {i}:"), all);
        }
    }

    [Fact]
    public void AWordLongerThanTheLineIsBroken()
    {
        var flow = new PdfFlowDocument(SmallPages).Paragraph(new string('W', 100));

        var page = PdfDocument.Open(flow.Build().ToByteArray()).Pages[0];

        var lines = page.ExtractTextLayout().Lines;
        Assert.True(lines.Count > 2);
        Assert.All(lines, line => Assert.True(line.Bounds.Right <= 270.5, line.Bounds.ToString()));
        Assert.Equal(new string('W', 100), string.Concat(lines.Select(line => line.Text)));
    }

    [Fact]
    public void TheHeaderRowsAreRepeatedAndTheCellsSpanColumnsAndRows()
    {
        var flow = new PdfFlowDocument(SmallPages).Table(table =>
        {
            table.Columns(1, 1, 1).HeaderRow("Name", "Value", "Note");
            table.Row(row => row.Cell("Spans two rows", rowSpan: 2).Cell("Two columns", columnSpan: 2));
            table.Row("b", "c");
            for (var i = 0; i < 30; i++)
            {
                table.Row(string.Create(CultureInfo.InvariantCulture, $"Row {i}"), "x", "y");
            }
        });

        var read = PdfDocument.Open(flow.Build().ToByteArray());

        Assert.True(read.Pages.Count > 1);
        Assert.All(read.Pages, page => Assert.StartsWith("Name Value Note", page.ExtractText()));
        var table = Assert.Single(Assert.Single(read.StructureTree.Elements).Children);
        Assert.Equal("Table", table.Type);
        Assert.Equal(["THead", "TBody"], table.Children.Select(element => element.Type));
        var headerCells = table.Children[0].Children[0].Children;
        Assert.All(headerCells, cell => Assert.Equal(PdfName.Create("Column"), cell.GetAttribute("Table", "Scope")));
        var firstRow = table.Children[1].Children[0].Children;
        Assert.Equal(PdfInteger.Get(2), firstRow[0].GetAttribute("Table", "RowSpan"));
        Assert.Equal(PdfInteger.Get(2), firstRow[1].GetAttribute("Table", "ColSpan"));
        Assert.Null(firstRow[0].GetAttribute("Table", "ColSpan"));
    }

    [Fact]
    public void TablesAreChecked()
    {
        var flow = new PdfFlowDocument();

        Assert.Throws<ArgumentException>(() => flow.Table(table => { }));
        Assert.Throws<ArgumentException>(() => flow.Table(table => table.Columns(1).Row("a", "b")));
        Assert.Throws<InvalidOperationException>(() => flow.Table(table => table.Row("a").HeaderRow("b")));
        Assert.Throws<ArgumentOutOfRangeException>(() => flow.Heading(7, "x"));
        Assert.Throws<ArgumentOutOfRangeException>(() => flow.Columns(0, 0, _ => { }));
    }

    [Fact]
    public void CellsThatOverlapAreRefused()
    {
        var flow = new PdfFlowDocument();

        Assert.Throws<ArgumentException>(() => flow.Table(table => table
            .Columns(1, 1)
            .Row(row => row.Cell("a").Cell("b", rowSpan: 2))
            .Row(row => row.Cell("c", columnSpan: 2))));
    }

    [Fact]
    public void TheHeaderRowsAreNotRepeatedAboveARowThatFillsThePage()
    {
        var flow = new PdfFlowDocument(SmallPages).Table(table => table
            .Columns(1)
            .HeaderRow("Name")
            .Row(row => row.Cell(cell => cell.Paragraph("Top").Spacer(190).Paragraph("Bottom"))));

        var read = PdfDocument.Open(flow.Build().ToByteArray());

        Assert.Equal(2, read.Pages.Count);
        Assert.Equal("Name", read.Pages[0].ExtractText().Trim());
        Assert.Equal("Top\nBottom", read.Pages[1].ExtractText().Trim());
        Assert.All(read.Pages[1].ExtractTextLayout().Lines, line => Assert.True(line.Bounds.Bottom >= 29.5, $"{line.Text}: {line.Bounds}"));
    }

    [Fact]
    public void ARowTallerThanThePageIsSplitBetweenThePages()
    {
        var flow = new PdfFlowDocument(TinyPages());
        flow.Table(table =>
        {
            table.HeaderRow(["a", "b"]);
            table.Row(cells =>
            {
                cells.Cell("c");
                cells.Cell(string.Join(' ', Enumerable.Repeat("word", 60)));
            });
        });

        var read = PdfDocument.Open(flow.Build().ToByteArray());

        Assert.True(read.Pages.Count > 1);
        AssertLinesInsideTinyPages(read);
        Assert.All(read.Pages, page => Assert.StartsWith("a b", page.ExtractText()));
        Assert.Equal(60, CountWords(read, "word"));
        Assert.Equal(1, CountWords(read, "c"));

        // The cells are laid out again in the parts of the row: their structure elements are not repeated
        var cells = Assert.Single(read.StructureTree.Elements).Children[0].Children[1].Children[0].Children;
        Assert.Equal(["TD", "TD"], cells.Select(element => element.Type));
        Assert.All(cells, cell => Assert.Equal(["P"], cell.Children.Select(element => element.Type)));
    }

    [Fact]
    public void ARowTallerThanAColumnIsSplitBetweenTheColumns()
    {
        var flow = new PdfFlowDocument(TinyPages());
        flow.Columns(2, 10, columns => columns.Table(table =>
        {
            table.HeaderRow(["a", "b"]);
            table.Row(cells =>
            {
                cells.Cell("c");
                cells.Cell(string.Join(' ', Enumerable.Repeat("word", 60)));
            });
        }));

        var read = PdfDocument.Open(flow.Build().ToByteArray());

        AssertLinesInsideTinyPages(read);
        Assert.Equal(60, CountWords(read, "word"));
        var lines = read.Pages[0].ExtractTextLayout().Lines;
        Assert.Contains(lines, line => line.Text.Contains("word", StringComparison.Ordinal) && line.Bounds.Left < 100);
        Assert.Contains(lines, line => line.Text.Contains("word", StringComparison.Ordinal) && line.Bounds.Left > 100);
    }

    [Fact]
    public void RowsSpannedByACellTallerThanThePageAreSplitBetweenThePages()
    {
        var flow = new PdfFlowDocument(TinyPages());
        flow.Table(table =>
        {
            table.HeaderRow(["a", "b"]);
            table.Row(row => row.Cell(string.Join(' ', Enumerable.Repeat("span", 50)), rowSpan: 2).Cell(string.Join(' ', Enumerable.Repeat("first", 40))));
            table.Row(row => row.Cell(string.Join(' ', Enumerable.Repeat("second", 40))));
            table.Row("after", "end");
        });

        var read = PdfDocument.Open(flow.Build().ToByteArray());

        Assert.True(read.Pages.Count > 2);
        AssertLinesInsideTinyPages(read);
        Assert.All(read.Pages, page => Assert.StartsWith("a b", page.ExtractText()));
        Assert.Equal(50, CountWords(read, "span"));
        Assert.Equal(40, CountWords(read, "first"));
        Assert.Equal(40, CountWords(read, "second"));
        Assert.Equal(1, CountWords(read, "after"));

        // The second row starts below the first one, the spanning cell continues next to them
        var lines = read.Pages.SelectMany((page, index) => page.ExtractTextLayout().Lines.Select(line => (Page: index, line.Text, line.Bounds))).ToList();
        var lastFirst = lines.Last(line => line.Text.Contains("first", StringComparison.Ordinal));
        var firstSecond = lines.First(line => line.Text.Contains("second", StringComparison.Ordinal));
        Assert.True(firstSecond.Page > lastFirst.Page || firstSecond.Bounds.Top <= lastFirst.Bounds.Bottom, $"{lastFirst} {firstSecond}");
    }

    private static PdfFlowOptions TinyPages() => new()
    {
        PageSize = new PdfSize(200, 220),
        MarginLeft = 20,
        MarginRight = 20,
        MarginTop = 20,
        MarginBottom = 20,
    };

    private static void AssertLinesInsideTinyPages(PdfDocument document)
    {
        foreach (var page in document.Pages)
        {
            foreach (var line in page.ExtractTextLayout().Lines)
            {
                Assert.True(line.Bounds.Left >= 19 && line.Bounds.Right <= 181, $"{line.Text}: {line.Bounds}");
                Assert.True(line.Bounds.Bottom >= 19 && line.Bounds.Top <= 201, $"{line.Text}: {line.Bounds}");
            }
        }
    }

    private static int CountWords(PdfDocument document, string word) => document.Pages.Sum(page => page.ExtractText().Split([' ', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries).Count(text => text == word));

    [Fact]
    public void TheHeadingsOfTheCellsAreInTheOutline()
    {
        var flow = new PdfFlowDocument(SmallPages)
            .Paragraph("First page")
            .PageBreak()
            .Paragraph("Second page")
            .Spacer(100)
            .Table(table => table.Columns(1).Row(row => row.Cell(cell => cell.Heading(1, "In a cell").Paragraph("Text"))));

        var read = PdfDocument.Open(flow.Build().ToByteArray());

        var item = Assert.Single(read.Outlines);
        Assert.Equal("In a cell", item.Title);
        Assert.Same(read.Pages[1], item.Destination!.Page);
        Assert.InRange(item.Destination.Top!.Value, 130, 160);
    }

    [Fact]
    public void ColumnsThatWouldNotHoldALineStartOnTheNextPage()
    {
        var flow = new PdfFlowDocument(SmallPages)
            .Paragraph("Before")
            .Spacer(220)
            .Columns(2, 10, columns => columns.Paragraph("In a column"));

        var read = PdfDocument.Open(flow.Build().ToByteArray());

        Assert.Equal(2, read.Pages.Count);
        Assert.Equal("Before", read.Pages[0].ExtractText().Trim());
        Assert.Equal("In a column", read.Pages[1].ExtractText().Trim());
    }

    [Fact]
    public void TheLinksAreInTheReadingOrderOfTheirParagraph()
    {
        var flow = new PdfFlowDocument(SmallPages).Paragraph(text => text
            .Text("Before ")
            .Link("first", new Uri("https://example.com/1"))
            .Text(" between ")
            .Link("second", new Uri("https://example.com/2")));

        var read = PdfDocument.Open(flow.Build().ToByteArray());

        var paragraph = Assert.Single(Assert.Single(read.StructureTree.Elements).Children);
        var kids = Assert.IsType<PdfArray>(paragraph.Dictionary[PdfName.Create("K")]);
        var types = kids.Select(kid => (kid is PdfReference reference ? reference.Resolve() : kid) switch
        {
            PdfInteger => "MCID",
            PdfDictionary dictionary => dictionary.GetName(PdfName.Create("S"))?.Value ?? "MCR",
            _ => "?",
        });
        Assert.Equal(["MCID", "Link", "MCID", "Link"], types.Select(type => type == "MCR" ? "MCID" : type));
        Assert.Equal(["Link", "Link"], paragraph.Children.Select(element => element.Type));
    }

    [Fact]
    public void CellsHoldBlocks()
    {
        using var image = new Meziantou.Framework.Imaging.Image<Meziantou.Framework.Imaging.Rgba32>(20, 10);
        var flow = new PdfFlowDocument(SmallPages).Table(table => table
            .Columns(1, 1)
            .Row(row => row
                .Cell(cell => cell.Paragraph("Text").List(["One", "Two"], ordered: true))
                .Cell(cell => cell.Image(PdfImage.FromImage(image), "A red rectangle", width: 40).Table(nested => nested.Row("Nested")))));

        var read = PdfDocument.Open(flow.Build().ToByteArray());

        var text = read.Pages[0].ExtractText();
        Assert.Contains("1. One", text);
        Assert.Contains("2. Two", text);
        Assert.Contains("Nested", text);
        var cells = Assert.Single(read.StructureTree.Elements).Children[0].Children[0].Children[0].Children;
        Assert.Equal(["P", "L"], cells[0].Children.Select(element => element.Type));
        Assert.Equal(["Figure", "Table"], cells[1].Children.Select(element => element.Type));
        Assert.Equal("A red rectangle", cells[1].Children[0].AlternateDescription);
        Assert.IsType<PdfArray>(cells[1].Children[0].GetAttribute("Layout", "BBox"));
    }

    [Fact]
    public void TheTableOfContentsGivesThePagesOfTheHeadings()
    {
        var flow = new PdfFlowDocument(SmallPages).TableOfContents("Index");
        for (var chapter = 1; chapter <= 3; chapter++)
        {
            flow.PageBreak().Heading(1, string.Create(CultureInfo.InvariantCulture, $"Chapter {chapter}"));
            for (var i = 0; i < 10; i++)
            {
                flow.Paragraph("Some text of the chapter that takes a line or two of the page.");
            }

            flow.Heading(2, string.Create(CultureInfo.InvariantCulture, $"Section {chapter}.1")).Paragraph("End.");
        }

        var read = PdfDocument.Open(flow.Build().ToByteArray());

        var contents = read.Pages[0].ExtractText().Split('\n');
        var headings = read.Outlines.SelectMany(item => new[] { item }.Concat(item.Children)).ToList();
        Assert.HasCount(6, headings);
        // Each entry, then its page number at the right
        var expected = new List<string> { "Index" };
        foreach (var heading in headings)
        {
            var page = read.Pages.IndexOf(heading.Destination!.Page) + 1;
            expected.Add(heading.Title + " " + page.ToString(CultureInfo.InvariantCulture));
            Assert.Contains(heading.Title, read.Pages[page - 1].ExtractText());
        }

        Assert.Equal(expected, contents.Select(line => line.Trim()));

        var links = read.Pages[0].Annotations.OfType<PdfLinkAnnotation>().ToList();
        Assert.HasCount(6, links);
        Assert.Equal(headings.Select(heading => heading.Destination!.Page), links.Select(link => link.Destination!.Page));
        Assert.Equal(["P", "TOCI", "TOCI", "TOCI", "TOCI", "TOCI", "TOCI"], Assert.Single(read.StructureTree.Elements).Children[0].Children.Select(element => element.Type));
    }

    [Fact]
    public void ColumnsFillOneColumnThenTheNext()
    {
        var flow = new PdfFlowDocument(SmallPages)
            .Columns(2, 10, columns =>
            {
                for (var i = 0; i < 20; i++)
                {
                    columns.Paragraph(string.Create(CultureInfo.InvariantCulture, $"Item {i}"));
                }
            });
        flow.Paragraph("After the columns");

        var read = PdfDocument.Open(flow.Build().ToByteArray());

        var lines = read.Pages[0].ExtractTextLayout().Lines;
        Assert.Contains(lines, line => line.Text == "Item 0" && line.Bounds.Left < 100);
        Assert.Contains(lines, line => line.Text.StartsWith("Item 1", StringComparison.Ordinal) && line.Bounds.Left > 150);
        Assert.All(lines, line => Assert.True(line.Bounds.Right <= 270.5, line.Text));
        var after = read.Pages.SelectMany(page => page.ExtractTextLayout().Lines).Single(line => line.Text == "After the columns");
        Assert.True(after.Bounds.Left < 40);
    }

    [Fact]
    public void ARightToLeftParagraphIsAlignedToTheRight()
    {
        var font = PdfFont.Load(TestHarness.RepositoryPaths.Fonts / "noto-sans-hebrew" / "NotoSansHebrew-Regular.ttf");
        var flow = new PdfFlowDocument(Small(font)).Paragraph("שלום עולם");

        var page = PdfDocument.Open(flow.Build().ToByteArray()).Pages[0];

        var line = Assert.Single(page.ExtractTextLayout().Lines);
        Assert.True(line.Bounds.Right > 265 && line.Bounds.Left > 150, line.Bounds.ToString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheBracketsOfALineOfMixedDirectionsAreNotReadAsTheirMirror(bool embedded)
    {
        // The line has more Hebrew letters than Latin ones: a reader takes its paragraph for a right-to-left one
        var hebrew = PdfFont.Load(TestHarness.RepositoryPaths.Fonts / "noto-sans-hebrew" / "NotoSansHebrew-Regular.ttf");
        var latin = embedded ? PdfFont.Load(TestHarness.RepositoryPaths.Fonts / "noto-sans" / "NotoSans-Regular.subset.ttf") : PdfFont.GetStandardFont(PdfStandardFont.Helvetica);
        var options = new PdfFlowOptions { Font = latin, FallbackFonts = [hebrew], PageSize = new PdfSize(300, 200), MarginLeft = 20, MarginRight = 20, Tagged = false };

        var page = PdfDocument.Open(new PdfFlowDocument(options).Paragraph("a) \u05E9\u05DC\u05D5\u05DD").Build().ToByteArray()).Pages[0];

        var text = page.ExtractText();
        Assert.Contains("a)", text, StringComparison.Ordinal);
        Assert.DoesNotContain("(", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(PdfTextAlignment.Left)]
    [InlineData(PdfTextAlignment.Center)]
    [InlineData(PdfTextAlignment.Right)]
    [InlineData(PdfTextAlignment.Justify)]
    public void TheWordsOfMixedDirectionsAreInTheOrderOfTheParagraph(PdfTextAlignment alignment)
    {
        // The Hebrew words are written with capital letters in the expected lines, which are from left to right (UAX #9)
        AssertLines(
            "ABCD EFGH IJKL ABCD EFG HI JKL ABCDE word FGH IJKL ABCD red green blue EFG (12) HI JKL ABCD EFG.",
            ["word ABCDE JKL HI EFG ABCD IJKL EFGH ABCD", "JKL HI )12( EFG red green blue ABCD IJKL FGH", ".EFG ABCD"],
            rightToLeft: true);
        AssertLines(
            "word word ABCD EFGH IJKL word word word ABCD EFGH IJKL ABCD red ABCD 12 EFGH green.",
            ["word word IJKL EFGH ABCD word word word", "ABCD IJKL EFGH ABCD red EFGH 12 ABCD green."],
            rightToLeft: false);

        // A line break does not change the direction of the paragraph
        AssertLines("ABCD\nword EFGH\nred green", ["ABCD", "EFGH word", "red green"], rightToLeft: true);

        void AssertLines(string text, string[] expected, bool rightToLeft)
        {
            var hebrew = PdfFont.Load(TestHarness.RepositoryPaths.Fonts / "noto-sans-hebrew" / "NotoSansHebrew-Regular.ttf");
            var options = new PdfFlowOptions { Font = hebrew, FallbackFonts = [PdfFont.GetStandardFont(PdfStandardFont.Helvetica)], PageSize = new PdfSize(265, 400), MarginLeft = 20, MarginRight = 20 };
            var logical = new string([.. text.Select(c => char.IsAsciiLetterUpper(c) ? (char)(c - 'A' + '\u05D0') : c)]);
            var page = PdfDocument.Open(new PdfFlowDocument(options).Paragraph(logical, new PdfParagraphStyle { Alignment = alignment }).Build().ToByteArray()).Pages[0];

            var lines = page.ExtractTextLayout().Lines;
            Assert.Equal(string.Join('|', expected), string.Join('|', lines.Select(GetVisualText)));
            for (var i = 0; i < lines.Count; i++)
            {
                var isLast = i == lines.Count - 1 || text.Contains('\n', StringComparison.Ordinal);
                var isLeft = alignment == PdfTextAlignment.Left || (alignment == PdfTextAlignment.Justify && (!isLast || !rightToLeft));
                var isRight = alignment == PdfTextAlignment.Right || (alignment == PdfTextAlignment.Justify && (!isLast || rightToLeft));
                Assert.Equal(isLeft, lines[i].Bounds.Left < 21.5);
                Assert.Equal(isRight, lines[i].Bounds.Right > 243.5);
            }
        }

        // The glyphs of a line from left to right: a part of Hebrew text is one glyph with its text in logical order
        static string GetVisualText(PdfTextLine line)
        {
            var result = new System.Text.StringBuilder();
            var right = double.PositiveInfinity;
            foreach (var glyph in line.Glyphs.OrderBy(glyph => glyph.Bounds.Left))
            {
                // The spaces of a justified line are not drawn
                result.Append(glyph.Bounds.Left > right + 1 ? " " : "");
                right = glyph.Bounds.Right;
                var text = new string([.. glyph.Text.Select(c => c >= '\u05D0' ? (char)(c - '\u05D0' + 'A') : c)]);
                result.AppendJoin(' ', text.Split(' ').Reverse());
            }

            return string.Join(' ', result.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
        }
    }

    [Fact]
    public void AlignmentsAndJustification()
    {
        var text = "The quick brown fox jumps over the lazy dog and runs away into the forest.";
        var flow = new PdfFlowDocument(SmallPages)
            .Paragraph(text, new PdfParagraphStyle { Alignment = PdfTextAlignment.Justify })
            .Paragraph("Right", new PdfParagraphStyle { Alignment = PdfTextAlignment.Right })
            .Paragraph("Center", new PdfParagraphStyle { Alignment = PdfTextAlignment.Center });

        var lines = PdfDocument.Open(flow.Build().ToByteArray()).Pages[0].ExtractTextLayout().Lines;

        Assert.True(lines[0].Bounds.Right > 268, "The first line of a justified paragraph fills the width");
        Assert.True(lines.Single(line => line.Text == "Right").Bounds.Right > 268);
        var center = lines.Single(line => line.Text == "Center").Bounds;
        Assert.True(Math.Abs(((center.Left + center.Right) / 2) - 150) < 2, center.ToString());
    }

    [Fact]
    public void Example_FlowDocumentTableAlignment()
    {
        #region PdfFlowDocument_TableAlignment
        var flow = new PdfFlowDocument(new PdfFlowOptions { Title = "Invoice", Language = "en-US" });
        flow.Table(table => table
            .Columns(3, 1)
            .ColumnAlignments(PdfTextAlignment.Left, PdfTextAlignment.Right) // also for the header row
            .HeaderRow("Description", "Amount")
            .Row("Consulting, 3 days", "2,400.00")
            .Row("Training", "950.00")
            .Row(row => row
                .Cell("Total", PdfTextAlignment.Right) // instead of the alignment of the column
                .Cell("3,350.00")));

        var document = flow.Build();
        #endregion

        // The page is 595 points wide: the content is from 72 to 523, and the second column starts at 410
        var lines = GetWordBounds(document);
        Assert.InRange(lines["Description"].Left, 75.5, 78);
        Assert.InRange(lines["Training"].Left, 75.5, 78);
        Assert.InRange(lines["Total"].Right, 404, 407);
        Assert.All(["Amount", "2,400.00", "950.00", "3,350.00"], text => Assert.InRange(lines[text].Right, 517, 520));
    }

    [Fact]
    public void TheAlignmentOfAParagraphIsTheOneOfItsStyleThenOfItsCellThenOfItsColumn()
    {
        // The content is from 30 to 270: the columns start at 30, 110 and 190
        var flow = new PdfFlowDocument(SmallPages).Table(table => table
            .ColumnAlignments(null, PdfTextAlignment.Right)
            .Columns(1, 1, 1)
            .Row("none", "column", "missing")
            .Row(row => row
                .Cell("cell", PdfTextAlignment.Right)
                .Cell(cell => cell
                    .Paragraph("style", new PdfParagraphStyle { Alignment = PdfTextAlignment.Left })
                    .Heading(2, "title")
                    .List(["item"])
                    .Table(nested => nested.Row("nested")))
                .Cell(cell => cell.Paragraph("blocks"), PdfTextAlignment.Right))
            .Row(row => row.Cell("first", columnSpan: 2).Cell("x"))
            .Row(row => row.Cell("y").Cell("second", columnSpan: 2)));

        var words = GetWordBounds(flow.Build());

        AssertLeft("none", 30);
        AssertRight("column", 190);
        AssertLeft("missing", 190);
        AssertRight("cell", 110);
        AssertLeft("style", 110);
        AssertRight("title", 190);
        AssertRight("item", 190);
        AssertLeft("nested", 114);
        AssertRight("blocks", 270);
        AssertLeft("first", 30);
        AssertRight("second", 270);

        // The label of the item is next to its text
        Assert.InRange(words["item"].Left - words["•"].Right, 0, 12);

        void AssertLeft(string text, double cellLeft) => Assert.InRange(words[text].Left, cellLeft + 3, cellLeft + 6);
        void AssertRight(string text, double cellRight) => Assert.InRange(words[text].Right, cellRight - 6, cellRight - 3);
    }

    [Fact]
    public void TheCellsOfARightToLeftTextWithoutAlignmentStartAtTheRight()
    {
        var font = PdfFont.Load(TestHarness.RepositoryPaths.Fonts / "noto-sans-hebrew" / "NotoSansHebrew-Regular.ttf");
        var flow = new PdfFlowDocument(Small(font)).Table(table => table.Columns(1).ColumnAlignments([null]).Row("שלום עולם"));
        var aligned = new PdfFlowDocument(Small(font)).Table(table => table.Columns(1).ColumnAlignments(PdfTextAlignment.Left).Row("שלום עולם"));

        Assert.True(Assert.Single(flow.Build().Pages[0].ExtractTextLayout().Lines).Bounds.Left > 150);
        Assert.True(Assert.Single(aligned.Build().Pages[0].ExtractTextLayout().Lines).Bounds.Left < 40);
    }

    [Fact]
    public void TheAlignmentOfAColumnIsKeptInTheRowsSplitBetweenThePages()
    {
        var flow = new PdfFlowDocument(TinyPages()).Table(table => table
            .ColumnAlignments(PdfTextAlignment.Left, PdfTextAlignment.Right)
            .HeaderRow("a", "b")
            .Row("c", string.Join(' ', Enumerable.Repeat("word", 60))));

        var read = PdfDocument.Open(flow.Build().ToByteArray());

        Assert.True(read.Pages.Count > 1);
        var rights = read.Pages.SelectMany(page => page.ExtractTextLayout().Lines).SelectMany(line => line.Words).Where(word => word.Text == "word").GroupBy(word => (word.Bounds.Bottom, word.Bounds.Top)).Select(line => line.Max(word => word.Bounds.Right)).ToList();
        Assert.All(rights, right => Assert.InRange(right, rights[0] - 0.1, rights[0] + 0.1));
        Assert.All(read.Pages, page => Assert.InRange(page.ExtractTextLayout().Lines[0].Words.Single(word => word.Text == "b").Bounds.Right, rights[0] - 1, rights[0] + 1));
    }

    [Fact]
    public void ATableWithMoreAlignmentsThanColumnsIsRefused()
    {
        var flow = new PdfFlowDocument();

        Assert.Throws<ArgumentException>(() => flow.Table(table => table.ColumnAlignments(PdfTextAlignment.Left, PdfTextAlignment.Right).Row("a")));

        // The last call gives the alignments
        flow.Table(table => table.ColumnAlignments(PdfTextAlignment.Left, PdfTextAlignment.Right).ColumnAlignments(PdfTextAlignment.Center).Row("a"));
    }

    private static Dictionary<string, PdfRectangle> GetWordBounds(PdfDocument document)
    {
        var result = new Dictionary<string, PdfRectangle>(StringComparer.Ordinal);
        foreach (var word in PdfDocument.Open(document.ToByteArray()).Pages[0].ExtractTextLayout().Lines.SelectMany(line => line.Words))
        {
            result.TryAdd(word.Text, word.Bounds);
        }

        return result;
    }

    [Fact]
    public void ADocumentWithEmbeddedFontsIsPdfUA()
    {
        var font = PdfFont.Load(TestHarness.RepositoryPaths.Fonts / "noto-sans" / "NotoSans-Regular.subset.ttf");
        using var image = new Meziantou.Framework.Imaging.Image<Meziantou.Framework.Imaging.Rgba32>(4, 4);
        var flow = new PdfFlowDocument(new PdfFlowOptions { Font = font, Title = "Office", Language = "en", Footer = (page, _) => page.ToString(CultureInfo.InvariantCulture) });
        flow.Heading(1, "AVATAR").Paragraph("Office").List(["Office"]).Image(PdfImage.FromImage(image), "Office").Rule().Table(table => table.HeaderRow("Office").Row("Office"));
        var document = flow.Build();
        document.PdfUAConformance = PdfUAConformance.PdfUA1;

        var read = PdfDocument.Open(document.ToByteArray());

        var report = PdfAccessibilityInspector.Inspect(read);
        Assert.True(report.HasNoIssues, string.Join("; ", report.Issues));
    }

    [Fact]
    public void AnUntaggedDocumentHasNoStructure()
    {
        var flow = new PdfFlowDocument(new PdfFlowOptions { Tagged = false, CreateOutline = false }).Heading(1, "Title").Paragraph("Text");

        var read = PdfDocument.Open(flow.Build().ToByteArray());

        Assert.False(read.StructureTree.Exists);
        Assert.Empty(read.Outlines);
        Assert.Equal("Title\nText", read.Pages[0].ExtractText().Trim());
    }

    [Fact]
    public void StructureAttributes()
    {
        var document = new PdfDocument();
        var element = document.StructureTree.AddElement("TH");

        element.SetAttribute("Table", "Scope", PdfName.Create("Row"));
        element.SetAttribute("Layout", "Placement", PdfName.Create("Block"));
        element.SetAttribute("Table", "ColSpan", PdfInteger.Get(3));

        Assert.Equal(PdfName.Create("Row"), element.GetAttribute("Table", "Scope"));
        Assert.Equal(PdfInteger.Get(3), element.GetAttribute("Table", "ColSpan"));
        Assert.Equal(PdfName.Create("Block"), element.GetAttribute("Layout", "Placement"));
        Assert.HasCount(2, Assert.IsType<PdfArray>(element.Dictionary[PdfName.Create("A")]));
        element.SetAttribute("Table", "Scope", value: null);
        Assert.Null(element.GetAttribute("Table", "Scope"));
        Assert.Null(element.GetAttribute("List", "ListNumbering"));
        element.SetAttribute("List", "ListNumbering", value: null);
        Assert.HasCount(2, Assert.IsType<PdfArray>(element.Dictionary[PdfName.Create("A")]));
    }

    [Fact]
    public void Example_FlowDocumentHyphenation()
    {
        #region PdfFlowDocument_Hyphenation
        var flow = new PdfFlowDocument(new PdfFlowOptions
        {
            PageSize = new PdfSize(200, 400),
            MarginLeft = 20,
            MarginRight = 20,
            Language = "en-US",

            // The words that do not fit at the end of a line are hyphenated with the bundled dictionary of the language
            Hyphenate = true,
        });
        flow.Paragraph("Hyphenation of the internationalization documentation is straightforward.")
            .Paragraph("A paragraph that is never hyphenated", new PdfParagraphStyle { Hyphenate = false });

        var document = flow.Build();
        #endregion

        var read = PdfDocument.Open(document.ToByteArray());
        var lines = read.Pages[0].ExtractTextLayout().Lines.Select(line => line.Text).ToList();
        Assert.Contains(lines, line => line.EndsWith('-', StringComparison.Ordinal));
        Assert.All(read.Pages[0].ExtractTextLayout().Lines, line => Assert.True(line.Bounds.Right <= 180.5, $"{line.Text}: {line.Bounds}"));

        // The search joins the parts of a hyphenated word
        Assert.Single(read.FindText("internationalization"));
        Assert.Single(read.FindText("documentation"));
    }

    [Fact]
    public void AWordLongerThanTheLineIsHyphenated()
    {
        var flow = new PdfFlowDocument(new PdfFlowOptions { PageSize = new PdfSize(120, 300), MarginLeft = 10, MarginRight = 10, Language = "en", Hyphenate = true })
            .Paragraph("incomprehensibilities");

        var read = PdfDocument.Open(flow.Build().ToByteArray());

        var lines = read.Pages[0].ExtractTextLayout().Lines.Select(line => line.Text).ToList();
        Assert.HasCountGreaterThanOrEqual(2, lines);
        Assert.All(lines.SkipLast(1), line => Assert.EndsWith("-", line, StringComparison.Ordinal));
        Assert.Equal("incomprehensibilities", string.Concat(lines).Replace("-", "", StringComparison.Ordinal));

        // Each part ends at a hyphenation point of the dictionary
        var points = new int[32];
        var count = PdfPatternHyphenator.FromLanguage("en")!.Hyphenate("incomprehensibilities", points);
        var position = 0;
        foreach (var line in lines.SkipLast(1))
        {
            position += line.Length - 1;
            Assert.Contains(position, points[..count]);
        }
    }

    [Fact]
    public void AWordOverSeveralLinesIsHyphenatedOnce()
    {
        var hyphenator = new RecordingHyphenator(PdfPatternHyphenator.FromLanguage("en")!);
        var flow = new PdfFlowDocument(new PdfFlowOptions { PageSize = new PdfSize(70, 300), MarginLeft = 10, MarginRight = 10, Hyphenate = true, Hyphenator = hyphenator })
            .Paragraph("incomprehensibilities");

        var lines = PdfDocument.Open(flow.Build().ToByteArray()).Pages[0].ExtractTextLayout().Lines.Select(line => line.Text).ToList();

        Assert.HasCountGreaterThanOrEqual(3, lines);
        Assert.Equal("incomprehensibilities", string.Concat(lines).Replace("-", "", StringComparison.Ordinal));
        Assert.Equal(["incomprehensibilities"], hyphenator.Words);
    }

    private sealed class RecordingHyphenator(IPdfHyphenator inner) : IPdfHyphenator
    {
        public List<string> Words { get; } = [];

        public int Hyphenate(ReadOnlySpan<char> word, Span<int> breakPositions)
        {
            Words.Add(word.ToString());
            return inner.Hyphenate(word, breakPositions);
        }
    }

    [Fact]
    public void TheParagraphsAreHyphenatedWithTheHyphenatorOfTheirStyle()
    {
        var hyphenator = new PdfPatternHyphenator(Hyphenator.Parse("a1b"));
        var text = string.Join(' ', Enumerable.Repeat("aaaaaaabaaaaaaa", 4));

        Assert.Contains("aaaaaaabaaaaaaa aaaaaaabaaaaaaa aaaaaaa-", GetLines(new PdfFlowDocument(Small()).Paragraph(text, new PdfParagraphStyle { Hyphenate = true, Hyphenator = hyphenator })));
        Assert.DoesNotContain(GetLines(new PdfFlowDocument(Hyphenated(hyphenator)).Heading(1, text)), line => line.EndsWith('-', StringComparison.Ordinal));
        Assert.DoesNotContain(GetLines(new PdfFlowDocument(Small()).Paragraph(text)), line => line.EndsWith('-', StringComparison.Ordinal));
        Assert.Contains(GetLines(new PdfFlowDocument(Hyphenated(hyphenator)).Paragraph(text)), line => line.EndsWith('-', StringComparison.Ordinal));

        static PdfFlowOptions Hyphenated(IPdfHyphenator hyphenator) => new() { PageSize = new PdfSize(300, 300), MarginLeft = 30, MarginRight = 30, MarginTop = 30, MarginBottom = 30, Hyphenate = true, Hyphenator = hyphenator };

        static List<string> GetLines(PdfFlowDocument flow) => [.. PdfDocument.Open(flow.Build().ToByteArray()).Pages.SelectMany(page => page.ExtractTextLayout().Lines).Select(line => line.Text)];
    }

    [Fact]
    public void WithoutADictionaryTheWordsAreNotHyphenated()
    {
        var flow = new PdfFlowDocument(new PdfFlowOptions { PageSize = new PdfSize(120, 300), MarginLeft = 10, MarginRight = 10, Language = "ja", Hyphenate = true })
            .Paragraph("incomprehensibilities");

        var lines = PdfDocument.Open(flow.Build().ToByteArray()).Pages[0].ExtractTextLayout().Lines;

        Assert.DoesNotContain(lines, line => line.Text.EndsWith('-', StringComparison.Ordinal));
    }

    [Fact]
    public void Example_FlowDocumentFallbackFonts()
    {
        #region PdfFlowDocument_FallbackFonts
        var flow = new PdfFlowDocument(new PdfFlowOptions
        {
            Font = PdfFont.Load(TestHarness.RepositoryPaths.Fonts / "noto-sans" / "NotoSans-Regular.subset.ttf"),

            // The characters the font does not have, such as the emojis, are shown with the color font
            FallbackFonts = [PdfFont.Load(TestHarness.RepositoryPaths.Fonts / "noto-color-emoji" / "Noto-COLRv1.subset.ttf")],
        });
        flow.Paragraph("Office AVATAR \U0001F600 \U0001F44D\U0001F3FD");

        var document = flow.Build();
        #endregion

        var page = PdfDocument.Open(document.ToByteArray()).Pages[0];
        Assert.Equal("Office AVATAR \U0001F600 \U0001F44D\U0001F3FD", page.ExtractText());
        var fonts = page.Resources!.Get<PdfDictionary>(PdfNames.Font)!;
        Assert.Equal(["Type0", "Type0", "Type3"], fonts.Keys.Select(key => fonts.Get<PdfDictionary>(key)!.GetName(PdfNames.Subtype)!.Value).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void TheFallbackFontsOfARunAreThoseOfItsStyle()
    {
        var text = PdfFont.Load(TestHarness.RepositoryPaths.Fonts / "noto-sans" / "NotoSans-Regular.subset.ttf");
        var emoji = PdfFont.Load(TestHarness.RepositoryPaths.Fonts / "noto-color-emoji" / "Noto-COLRv1.subset.ttf");
        var flow = new PdfFlowDocument(new PdfFlowOptions { Font = text, PageSize = new PdfSize(300, 300), MarginLeft = 20, MarginRight = 20 });
        flow.Paragraph(builder => builder
            .Text("Office ")
            .Text("\U0001F600 AVATAR", new PdfTextStyle { FallbackFonts = [emoji], FontSize = 20 }));
        Assert.Throws<ArgumentException>(() => new PdfFlowDocument(new PdfFlowOptions { Font = text }).Paragraph("\U0001F600").Build());

        var page = PdfDocument.Open(flow.Build().ToByteArray()).Pages[0];
        Assert.Equal("Office \U0001F600 AVATAR", page.ExtractText());
        var line = Assert.Single(page.ExtractTextLayout().Lines);
        Assert.Equal(text.GetTextWidth("Office ", 11) + text.GetTextWidth("\U0001F600 AVATAR", 20, [emoji]), line.Bounds.Width, 1);
    }

    [Fact]
    public void TheFallbackFontsAreUsedForTheListsTheHeadersAndTheFooters()
    {
        var hebrew = PdfFont.Load(TestHarness.RepositoryPaths.Fonts / "noto-sans-hebrew" / "NotoSansHebrew-Regular.ttf");
        var emoji = PdfFont.Load(TestHarness.RepositoryPaths.Fonts / "noto-color-emoji" / "Noto-COLRv1.subset.ttf");
        var helvetica = PdfFont.GetStandardFont(PdfStandardFont.Helvetica);
        PdfFont[] fallbackFonts = [helvetica, emoji];
        var flow = new PdfFlowDocument(new PdfFlowOptions
        {
            Font = hebrew,
            FallbackFonts = fallbackFonts,
            Header = (_, _) => "\u05D0\u05D1 header",
            Footer = (page, count) => $"Page {page}/{count} \U0001F600",
        });
        flow.TableOfContents().Heading(1, "Heading").List(["item"]).List(["one", "two"], ordered: true);

        var page = PdfDocument.Open(flow.Build().ToByteArray()).Pages[0];

        var lines = page.ExtractTextLayout().Lines;
        Assert.Contains(lines, line => line.Text == "\u2022 item");
        Assert.Contains(lines, line => line.Text == "1. one");
        var footer = lines.Single(line => line.Text == "Page 1/1 \U0001F600");
        Assert.Equal(hebrew.GetTextWidth("Page 1/1 \U0001F600", 11 * 0.9, fallbackFonts), footer.Bounds.Width, tolerance: 0.5);
        Assert.Equal(PdfSize.A4.Width / 2, (footer.Bounds.Left + footer.Bounds.Right) / 2, tolerance: 0.5);

        // The Hebrew word of the header is on the right: the header is a right-to-left text
        var header = lines.Single(line => line.Text.Contains("header", StringComparison.Ordinal)).Glyphs.OrderBy(glyph => glyph.Bounds.Left).ToArray();
        Assert.Equal("h", header[0].Text);
        Assert.Contains("\u05D0", header[^1].Text);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void TheLinesAreShapedOnce(bool tableOfContents)
    {
        var font = PdfFont.Load(TestHarness.RepositoryPaths.Fonts / "noto-sans" / "NotoSans-Regular.subset.ttf");
        Build();

        // Shaping a text is most of the memory a document allocates: about 150 bytes for each character
        var before = GC.GetAllocatedBytesForCurrentThread();
        var length = Build();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(allocated < 260L * length, string.Create(CultureInfo.InvariantCulture, $"{allocated / (double)length} bytes for each character"));

        int Build()
        {
            var random = new Random(7560);
            var flow = new PdfFlowDocument(new PdfFlowOptions { Font = font });
            if (tableOfContents)
            {
                flow.TableOfContents("AVATAR");
            }

            var characters = 0;
            for (var i = 0; i < 100; i++)
            {
                if (i % 10 == 0)
                {
                    flow.Heading(1, "Office");
                }

                // Many different words, so that the widths of the words are not the ones of the last words
                var text = string.Join(' ', Enumerable.Range(0, 80).Select(_ => new string([.. Enumerable.Range(0, 7).Select(_ => "ATVRoficex"[random.Next(10)])])));
                characters += text.Length;
                flow.Paragraph(text);
            }

            Assert.HasCountGreaterThanOrEqual(10, flow.Build().Pages);
            return characters;
        }
    }

    [Fact]
    public void Example_FlowDocumentDrawing()
    {
        #region PdfFlowDocument_Drawing
        var flow = new PdfFlowDocument(new PdfFlowOptions { Title = "Progress", Language = "en-US" });
        flow.Paragraph("The project is 60% complete:")
            .Drawing(width: 300, height: 20, context =>
            {
                // The box of the drawing on the page, scaled down when it is wider than the column
                var box = context.Bounds;
                context.Content
                    .SetFillColor(PdfColor.FromRgb(0.85, 0.85, 0.85)).Rectangle(box).Fill()
                    .SetFillColor(PdfColor.FromRgb(0.2, 0.6, 0.2)).Rectangle(box.Left, box.Bottom, box.Width * 0.6, box.Height).Fill();
            }, alternateDescription: "A progress bar at 60%");

        var document = flow.Build();
        #endregion

        var figure = Assert.Single(document.StructureTree.Elements).Children[1];
        Assert.Equal("Figure", figure.Type);
        Assert.Equal("A progress bar at 60%", figure.AlternateDescription);
        using var image = document.Pages[0].Render(new PdfRenderOptions { Dpi = 72 });
        var row = (int)(72 + (11 * 1.25) + 8 + 10); // the middle of the drawing, below the margin, the line of the paragraph and the space after it
        Assert.Equal(new Rgba32(51, 153, 51), image.Frames[0][100, row]);
        Assert.Equal(image.Frames[0][300, row].R, image.Frames[0][300, row].G);
        Assert.InRange(image.Frames[0][300, row].R, 200, 230);
    }

    [Fact]
    public void ADrawingThatDoesNotFitMovesToTheNextPage()
    {
        var calls = new List<(PdfPage Page, PdfRectangle Bounds, double Scale, PdfStructureElement? Element)>();
        var flow = new PdfFlowDocument(SmallPages)
            .Paragraph(string.Join(' ', Enumerable.Repeat("word", 120)))
            .Drawing(400, 200, context =>
            {
                calls.Add((context.Page, context.Bounds, context.Scale, context.StructureElement));
                context.Content.Rectangle(context.Bounds).Fill();
            }, "A rectangle")
            .Drawing(100, 1000, context => calls.Add((context.Page, context.Bounds, context.Scale, context.StructureElement)));

        var document = flow.Build();

        Assert.HasCount(2, calls);
        Assert.Equal(3, document.Pages.Count);

        // Scaled down to the width of the column (240 points), on the next page
        var (page, bounds, scale, element) = calls[0];
        Assert.Same(document.Pages[1], page);
        Assert.Equal(0.6, scale, 6);
        Assert.Equal(new PdfRectangle(30, 150, 270, 270), bounds);
        Assert.Equal("Figure", element?.Type);

        // Scaled down to the height of the page, an artifact without an alternate description
        (page, bounds, scale, element) = calls[1];
        Assert.Same(document.Pages[2], page);
        Assert.Equal(240, bounds.Height, 6);
        Assert.Null(element);
        Assert.Equal(["P", "Figure"], Assert.Single(document.StructureTree.Elements).Children.Select(child => child.Type));
        Assert.Throws<ArgumentOutOfRangeException>(() => flow.Drawing(0, 10, _ => { }));
        Assert.Throws<ArgumentOutOfRangeException>(() => flow.Drawing(10, double.NaN, _ => { }));
    }

    [Fact]
    public void ADrawingAtTheTopOfColumnsBelowAParagraphMovesToTheNextPage()
    {
        var calls = new List<(PdfPage Page, PdfRectangle Bounds, double Scale)>();
        void Draw(PdfFlowDrawingContext context) => calls.Add((context.Page, context.Bounds, context.Scale));
        var flow = new PdfFlowDocument(SmallPages)
            .Paragraph("Introduction")
            .Spacer(100)
            .Columns(2, 10, columns => columns.Drawing(100, 200, Draw).Drawing(100, 100, Draw).Drawing(20, 1000, Draw));

        var document = flow.Build();

        // The columns below the paragraph are too low for the first drawing, which has its size at the top of the next page
        Assert.HasCount(3, calls);
        Assert.Same(document.Pages[1], calls[0].Page);
        Assert.Equal(1, calls[0].Scale);
        Assert.Equal(new PdfRectangle(30, 70, 130, 270), calls[0].Bounds);

        // The next one is in the second column
        Assert.Same(document.Pages[1], calls[1].Page);
        Assert.Equal(new PdfRectangle(155, 170, 255, 270), calls[1].Bounds);

        // A drawing taller than a page is as tall as a column of a page
        Assert.Same(document.Pages[2], calls[2].Page);
        Assert.Equal(240, calls[2].Bounds.Height, tolerance: 1e-6);
    }

    [Fact]
    public void AnImageAtTheTopOfColumnsBelowAParagraphMovesToTheNextPage()
    {
        using var pixels = new Image<Rgba32>(4, 4);
        var image = PdfImage.FromImage(pixels);
        var flow = new PdfFlowDocument()
            .Spacer(1)
            .Paragraph("Intro")
            .Paragraph("x", new PdfParagraphStyle { SpaceAfter = 560 })
            .Columns(2, 20, columns => columns.Image(image, "alt", 200).Paragraph("after"));

        var document = flow.Build();

        Assert.HasCount(2, document.Pages);
        Assert.DoesNotContain(" Do", GetContent(document.Pages[0]));
        Assert.Contains("200 0 0 200 72 569.889764 cm", GetContent(document.Pages[1]));
        Assert.Equal("after", document.Pages[1].ExtractText());
    }

    private static string GetContent(PdfPage page) => System.Text.Encoding.ASCII.GetString(page.GetContentData());

    [Theory]
    [InlineData("image")]
    [InlineData("drawing")]
    [InlineData("heading")]
    [InlineData("table")]
    [InlineData("table-header")]
    [InlineData("list")]
    [InlineData("columns")]
    [InlineData("spacer")]
    public void AHeadingIsOnThePageOfTheBlockThatFollowsIt(string block)
    {
        using var pixels = new Image<Rgba32>(4, 4);
        var image = PdfImage.FromImage(pixels);

        // For every place of the heading on the page
        for (var space = 0; space <= 230; space += 10)
        {
            var drawingPages = new List<PdfPage>();
            void AddFigure(PdfFlowContainer container) => container.Drawing(50, 80, context => drawingPages.Add(context.Page));
            var flow = new PdfFlowDocument(SmallPages).Paragraph("Intro", new PdfParagraphStyle { SpaceAfter = space }).Heading(1, "Chapter").Heading(2, "Section");
            switch (block)
            {
                case "image":
                    flow.Image(image, "alt", 100);
                    break;
                case "drawing":
                    AddFigure(flow);
                    break;
                case "heading":
                    flow.Heading(3, "Paragraph");
                    AddFigure(flow);
                    break;
                case "table":
                    flow.Table(table => table.Row(row => row.Cell("first").Cell(AddFigure)).Row("a", "b"));
                    break;
                case "table-header":
                    flow.Table(table => table.HeaderRow("first", "h").Row(row => row.Cell(AddFigure).Cell("b")));
                    break;
                case "list":
                    flow.List([AddFigure, item => item.Paragraph("b")]);
                    break;
                case "columns":
                    flow.Columns(2, 10, AddFigure);
                    break;
                case "spacer":
                    flow.Spacer(20);
                    AddFigure(flow);
                    break;
            }

            var document = flow.Build();

            var page = document.Pages.Single(page => page.ExtractText().Contains("Chapter", StringComparison.Ordinal));
            Assert.Contains("Section", page.ExtractText());
            if (block == "image")
            {
                Assert.Contains(" Do", GetContent(page));
            }
            else
            {
                Assert.Same(page, drawingPages[0]);
            }

            // No page is empty, and the header rows are not repeated
            Assert.InRange(document.Pages.Count, 1, 2);
            Assert.Contains("Intro", document.Pages[0].ExtractText());
            Assert.True(CountWords(document, "first") <= 1);
        }
    }

    [Fact]
    public void AHeadingBeforeABlockAsTallAsThePageDoesNotLeaveAnEmptyPage()
    {
        var pages = new List<PdfPage>();
        var document = new PdfFlowDocument(SmallPages).Heading(1, "Title").Heading(2, "Figure").Drawing(100, 1000, context => pages.Add(context.Page)).Build();

        Assert.HasCount(2, document.Pages);
        Assert.Equal("Title\nFigure", document.Pages[0].ExtractText().ReplaceLineEndings("\n"));
        Assert.Same(document.Pages[1], Assert.Single(pages));

        // More headings than a page has room for
        var flow = new PdfFlowDocument(SmallPages);
        for (var i = 0; i < 300; i++)
        {
            flow.Heading(1, "Title");
        }

        document = flow.Build();
        Assert.Equal(300, CountWords(document, "Title"));
        Assert.All(document.Pages, page => Assert.Contains("Title", page.ExtractText()));
    }

    [Fact]
    public void TheHeaderRowsOfATableAreNotAloneAtTheBottomOfAPage()
    {
        var flow = new PdfFlowDocument().Paragraph("Intro", new PdfParagraphStyle { SpaceAfter = 640 }).Table(table => table.HeaderRow("H1", "H2").Row("a\nb\nc", "d"));

        var document = flow.Build();

        Assert.HasCount(2, document.Pages);
        Assert.Equal("Intro", document.Pages[0].ExtractText());
        Assert.Equal(1, CountWords(document, "H1"));

        // The first row is taller than a page: it starts below its header, on the first page when it has room for a line
        foreach (var (space, isOnFirstPage) in ((double, bool)[])[(100, true), (660, false)])
        {
            document = new PdfFlowDocument()
                .Paragraph("Intro", new PdfParagraphStyle { SpaceAfter = space })
                .Table(table => table.HeaderRow("H1", "H2").Row(string.Join('\n', Enumerable.Repeat("line", 100)), "d"))
                .Build();

            Assert.Equal(100, CountWords(document, "line"));
            Assert.Equal(isOnFirstPage, document.Pages[0].ExtractText().Contains("H1", StringComparison.Ordinal));
            Assert.All(document.Pages.Skip(isOnFirstPage ? 0 : 1), page => Assert.Contains("line", page.ExtractText()));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheLinksOfTheRepeatedHeaderRowsAreInTheStructureTree(bool tagged)
    {
        var flow = new PdfFlowDocument(new PdfFlowOptions { PageSize = new PdfSize(300, 300), Tagged = tagged }).Table(table =>
        {
            table.Columns(1).HeaderRow(row => row.Cell(cell => cell.Paragraph(paragraph => paragraph.Link("site", new Uri("https://example.com/")))));
            for (var i = 0; i < 30; i++)
            {
                table.Row(row => row.Cell(cell => cell.Paragraph(paragraph => paragraph.Link("row", new Uri("https://example.com/row")))));
            }
        });

        var read = PdfDocument.Open(flow.Build().ToByteArray());

        // The header rows are repeated on all the pages. The annotation of a link must be tagged (ISO 14289-1, 7.18.5), and an
        // artifact cannot be: a tagged document has the links of the header row on its first page only
        Assert.HasCountGreaterThanOrEqual(3, read.Pages);
        Assert.All(read.Pages, page => Assert.StartsWith("site", page.ExtractText()));
        var annotations = read.Pages.SelectMany(page => page.Annotations).ToList();
        Assert.HasCount(30 + (tagged ? 1 : read.Pages.Count), annotations);
        Assert.All(annotations, annotation => Assert.Equal(tagged, annotation.Dictionary.ContainsKey(PdfName.Create("StructParent"))));
    }

    [Fact]
    public void ADrawingInARepeatedHeaderRowIsDrawnOnEachPage()
    {
        var pages = new List<PdfPage>();
        var flow = new PdfFlowDocument(SmallPages).Table(table =>
        {
            table.Columns(1, 1).HeaderRow(row => row.Cell(cell => cell.Drawing(20, 10, context => pages.Add(context.Page))).Cell("Value"));
            for (var i = 0; i < 40; i++)
            {
                table.Row("Row " + i.ToString(CultureInfo.InvariantCulture), "Value");
            }
        });

        var document = flow.Build();

        Assert.True(document.Pages.Count > 1);
        Assert.Equal(document.Pages, pages);
    }

    [Fact]
    public void ADrawingInATableCellIsPlacedWithTheCell()
    {
        PdfRectangle? bounds = null;
        var flow = new PdfFlowDocument(SmallPages).Table(table => table
            .Columns(1, 1)
            .Row(row => row.Cell("Text").Cell(cell => cell.Drawing(50, 20, context => bounds = context.Bounds))));

        flow.Build();

        Assert.NotNull(bounds);
        Assert.True(bounds.Value.Left >= 150 && bounds.Value.Top <= 270, bounds.ToString());
    }

    private static PdfFlowOptions Small(PdfFont? font = null) => new()
    {
        PageSize = new PdfSize(300, 300),
        MarginLeft = 30,
        MarginRight = 30,
        MarginTop = 30,
        MarginBottom = 30,
        Font = font ?? PdfFont.GetStandardFont(PdfStandardFont.Helvetica),
    };

    [Theory]
    [InlineData("hyph\u00ADen\u00ADation", "hyphenation")]
    [InlineData("a\u2028b", "a\nb")]
    [InlineData("a\fb", "a\nb")]
    [InlineData("a\u0085b", "a\nb")]
    [InlineData("a\vb", "a\nb")]
    [InlineData("a\r\nb", "a\nb")]
    [InlineData("a\rb\nc", "a\nb\nc")]
    [InlineData("a \u2029", "a")]
    [InlineData("\u00AD", "")]
    [InlineData("path/\u200Bto/\u200Bfile", "path/to/file")]
    [InlineData("a\tb", "a b")]
    [InlineData("\u200B", "")]
    public void TheBreakCharactersAreNotShown(string text, string expected)
    {
        var document = new PdfFlowDocument(SmallPages).Paragraph(text).Build();

        Assert.Equal(expected, document.Pages[0].ExtractText());
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void AParagraphOfManyRunsHasTheLinesOfItsText()
    {
        // The runs of a source listing with colors: words, empty runs, and a line break after some of them
        var font = PdfFont.GetStandardFont(PdfStandardFont.Helvetica);
        var random = new Random(7561);
        var texts = Enumerable.Range(0, 20_000).Select(_ => random.Next(10) switch { 0 => "", 1 => "\n", 2 => "\n\n", 3 => "ab\u00ADcd", 4 => " ", _ => new string('x', random.Next(1, 8)) + " " }).ToArray();

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var lines = FlowText.Break([.. texts.Select(text => new FlowRun(text, null, null))], _ => (font, 10, PdfColor.Black), 150, 1.2);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromMinutes(1), stopwatch.Elapsed.ToString());

        var expected = FlowText.Break([new FlowRun(string.Concat(texts), null, null)], _ => (font, 10, PdfColor.Black), 150, 1.2);
        Assert.Equal(expected.Select(GetText), lines.Select(GetText));
        Assert.Equal(expected.Select(line => line.EndsParagraph), lines.Select(line => line.EndsParagraph));
        Assert.Equal(expected.Select(line => line.Height), lines.Select(line => line.Height));

        static string GetText(FlowLine line) => string.Concat(line.Fragments.Select(fragment => fragment.Text));
    }

    [Fact]
    public void ThePartsOfALongWordFitTheLineWithTheirKerning()
    {
        // The kerning of the font moves some of these letters away from each other
        var font = PdfFont.Load(TestHarness.RepositoryPaths.Fonts / "noto-sans/NotoSans-Regular.subset.ttf");
        for (var size = 8; size <= 20; size++)
        {
            var flow = new PdfFlowDocument(new PdfFlowOptions { Font = font, FontSize = size, PageSize = new PdfSize(115, 400), MarginLeft = 20, MarginRight = 20 });
            flow.Paragraph(string.Concat(Enumerable.Repeat("TTTTTTT[", 8)));

            var document = flow.Build();

            Assert.Equal(64, document.Pages.Sum(page => page.ExtractTextLayout().Lines.Sum(line => line.Glyphs.Count)));
            Assert.All(document.Pages.SelectMany(page => page.ExtractTextLayout().Lines), line => Assert.True(line.Bounds.Right <= 95.05, $"{size}: {line.Text} {line.Bounds}"));
        }
    }

    [Fact]
    public void ASoftHyphenAtTheEndOfALineIsShown()
    {
        var font = PdfFont.GetStandardFont(PdfStandardFont.Helvetica);
        FlowRun[] runs = [new FlowRun("hyph\u00ADen\u00AD", null, null), new FlowRun("ation", null, null)];
        for (var width = 1d; width < font.GetTextWidth("hyphenation", 12) + 20; width++)
        {
            var lines = FlowText.Break(runs, _ => (font, 12, PdfColor.Black), width, 1.2).Select(line => string.Concat(line.Fragments.Select(fragment => fragment.Text))).ToList();

            Assert.DoesNotContain('\u00AD', string.Concat(lines));
            Assert.Equal("hyphenation", string.Concat(lines).Replace("-", "", StringComparison.Ordinal));
            Assert.All(lines, line => Assert.True(line.Length == 1 || font.GetTextWidth(line, 12) <= width, line));
            Assert.DoesNotContain("", lines);
            if (width > 12)
            {
                Assert.Equal(PdfTextWrapper.Wrap("hyph\u00ADen\u00ADation", font, 12, width).Select(line => line.Text).Where(line => line.Length > 0), lines);
            }
        }
    }
}
