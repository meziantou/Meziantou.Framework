using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Meziantou.Framework.Imaging;
using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Rendering;
using Meziantou.Framework.Pdf.TestHarness;

namespace Meziantou.Framework.Pdf.Tests;

public sealed class PdfPageTests
{
    private static readonly PdfName StructParents = PdfName.Create("StructParents");

    /// <summary>A document whose page tree node rotates its pages and crops them.</summary>
    private static PdfDocument CreateRotatedTree()
    {
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 /Rotate 90 /CropBox [10 10 100 100] /MediaBox [0 0 200 200] >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R >>");
        return PdfDocument.Open(file.ToArray());
    }

    [Fact]
    public void AddedPagesDoNotInheritTheRotationAndTheCropBox()
    {
        var document = CreateRotatedTree();
        var added = document.Pages.Add(PdfSize.A4);
        var inserted = document.Pages.Insert(0, new PdfSize(300, 400));

        Assert.Equal(90, document.Pages[1].Rotation);
        Assert.Equal(new PdfRectangle(10, 10, 100, 100), document.Pages[1].CropBox);
        foreach (var page in new[] { added, inserted })
        {
            Assert.Equal(0, page.Rotation);
            Assert.Equal(page.MediaBox, page.CropBox);
            Assert.NotSame(document.Pages[1].Resources, page.Resources);
        }

        var read = PdfDocument.Open(document.ToByteArray());
        Assert.Equal([0, 90, 0], read.Pages.Select(page => page.Rotation));
        Assert.Equal(new PdfRectangle(0, 0, 300, 400), read.Pages[0].CropBox);
        Assert.Equal(PdfSize.A4.Width, read.Pages[2].CropBox.Width, 0.001);
    }

    [Fact]
    public void PagesAreAddedToAPageTreeWhoseRootIsAPage()
    {
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 3 0 R >>")
            .Add(3, "<< /Type /Page /MediaBox [0 0 100 100] >>");
        var document = PdfDocument.Open(file.ToArray());

        document.Pages.Add(new PdfSize(200, 200));

        var read = PdfDocument.Open(document.ToByteArray());
        Assert.Equal([100d, 200d], read.Pages.Select(page => page.MediaBox.Width));
    }

    [Fact]
    public void PagesAreAddedNextToAPageWhoseParentDoesNotHoldIt()
    {
        // The page inherits its media box from its /Parent, which is not the node of the tree that holds it
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 4 0 R >>")
            .Add(4, "<< /Type /Pages /Kids [] /Count 0 /MediaBox [0 0 100 100] >>");
        var document = PdfDocument.Open(file.ToArray());

        document.Pages.Insert(0, new PdfSize(200, 200));
        document.Pages.Add(new PdfSize(300, 300));

        var read = PdfDocument.Open(document.ToByteArray());
        Assert.Equal([200d, 100d, 300d], read.Pages.Select(page => page.MediaBox.Width));

        var removed = PdfDocument.Open(file.ToArray());
        removed.Pages.RemoveAt(0);
        Assert.Empty(PdfDocument.Open(removed.ToByteArray()).Pages);
    }

    [Fact]
    public void PagesAreAddedToATreeWhoseRootIsAReferenceToAReference()
    {
        // The /Pages of the catalog is a reference to an object that is a reference to the root (7.3.10)
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "6 0 R")
            .Add(3, "<< /Type /Page /Parent 6 0 R /MediaBox [0 0 100 100] >>")
            .Add(6, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        var document = PdfDocument.Open(file.ToArray());

        document.Pages.Duplicate(0);
        document.Pages.Add(new PdfSize(300, 300));

        var read = PdfDocument.Open(document.ToByteArray());
        Assert.Equal([100d, 100d, 300d], read.Pages.Select(page => page.MediaBox.Width));
    }

    [Fact]
    public void PageListedInTheAnnotationsWithAnotherGenerationIsNotAnAnnotation()
    {
        // In a repaired file that defines one generation of an object, a reference with another generation points to it too
        var file = new HandWrittenPdf { WriteXref = false }
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 /MediaBox [0 0 100 100] >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /Annots [4 1 R 5 0 R] >>")
            .Add(4, "<< /Type /Page /Parent 2 0 R >>")
            .Add(5, "<< /Type /Annot /Subtype /Square /Rect [0 0 10 10] >>");
        var document = PdfDocument.Open(file.ToArray());

        Assert.True(document.IsRepaired);
        Assert.Single(document.Pages[0].Annotations);
        Assert.Single(PdfDocument.Open(document.ToByteArray()).Pages[0].Annotations);
    }

    [Fact]
    public void PagesAreAddedNextToAPageOfANodeThatIsADirectObject()
    {
        // The second page is in a node held by a direct object, which cannot be its /Parent: the node is made indirect
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R << /Type /Pages /Kids [4 0 R] /Count 1 >>] /Count 2 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] >>")
            .Add(4, "<< /Type /Page /MediaBox [0 0 200 200] >>");
        var document = PdfDocument.Open(file.ToArray());

        document.Pages.Duplicate(1);
        document.Pages.Insert(1, new PdfSize(300, 300));
        document.Pages.Move(0, 3);

        Assert.Equal([300d, 200d, 200d, 100d], PdfDocument.Open(document.ToByteArray()).Pages.Select(page => page.MediaBox.Width));
    }

    [Fact]
    public void PagesAreAddedToARootThatIsADirectObject()
    {
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages << /Type /Pages /Kids [3 0 R] /Count 1 >> >>")
            .Add(3, "<< /Type /Page /MediaBox [0 0 100 100] >>");
        var document = PdfDocument.Open(file.ToArray());

        document.Pages.Insert(0, new PdfSize(200, 200));

        Assert.Equal([200d, 100d], PdfDocument.Open(document.ToByteArray()).Pages.Select(page => page.MediaBox.Width));
    }

    [Fact]
    public void ANewPageOfAPlainTreeHasNoRotationNorCropBoxEntry()
    {
        var page = new PdfDocument().Pages.Add(PdfSize.A4);

        Assert.False(page.Dictionary.ContainsKey(PdfNames.Rotate));
        Assert.False(page.Dictionary.ContainsKey(PdfNames.CropBox));
    }

    [Fact]
    public void EachContentBuilderStartsWithTheDefaultGraphicsState()
    {
        var document = new PdfDocument();
        var page = document.Pages.Add(new PdfSize(100, 100));
        page.CreateContentBuilder().Translate(50, 50).SetFillRgb(0, 1, 0);
        page.CreateContentBuilder().Rectangle(0, 0, 40, 100).Clip().EndPath();
        page.CreateContentBuilder().Rectangle(0, 0, 10, 10).Fill();
        page.CreateContentBuilder().Rectangle(80, 80, 10, 10).Fill();

        var streams = page.Dictionary.Get<PdfArray>(PdfNames.Contents)!.Select(item => Encoding.ASCII.GetString(((PdfStream)PdfReference.ResolveIfReference(item)).GetDecodedData())).ToList();
        Assert.HasCount(5, streams);
        Assert.Equal("q\nq\nq\n", streams[0]);
        Assert.All(streams.Skip(2), stream => Assert.StartsWith("Q\n", stream, StringComparison.Ordinal));
        using var image = page.Render(new PdfRenderOptions { UseSystemFonts = false });

        // Black (not translated, not green), and not clipped by the second builder
        AssertColor(Pixel(image, 5, 5), 0, 0, 0);
        AssertColor(Pixel(image, 85, 85), 0, 0, 0);
        AssertColor(Pixel(image, 55, 55), 255, 255, 255);
    }

    [Fact]
    public void ContentBuildersOfAPageReadAreIsolated()
    {
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Contents 4 0 R >>")
            .Add(4, HandWrittenPdf.Stream("50 50 cm"));
        var document = PdfDocument.Open(file.ToArray());
        document.Pages[0].CreateContentBuilder().Translate(10, 10);
        document.Pages[0].CreateContentBuilder().Rectangle(0, 0, 10, 10).Fill();

        var read = PdfDocument.Open(document.ToByteArray());
        using var image = read.Pages[0].Render(new PdfRenderOptions { UseSystemFonts = false });
        AssertColor(Pixel(image, 5, 5), 0, 0, 0);
        AssertColor(Pixel(image, 65, 65), 255, 255, 255);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-2")]
    [InlineData("1e400")]
    [InlineData("(text)")]
    public void AnInvalidUserUnitIsTheDefault(string value)
    {
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 50] /UserUnit " + value + " >>");
        var page = PdfDocument.Open(file.ToArray()).Pages[0];

        Assert.Equal(1, page.UserUnit);
        using var image = page.Render(new PdfRenderOptions { UseSystemFonts = false });
        Assert.Equal(100, image.Width);
        Assert.Equal(50, image.Height);
    }

    [Fact]
    public void AValidUserUnitScalesThePage()
    {
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 50] /UserUnit 2 >>");
        var page = PdfDocument.Open(file.ToArray()).Pages[0];

        Assert.Equal(2, page.UserUnit);
        Assert.Equal(new PdfSize(200, 100), page.DisplaySize);
    }

    [Fact]
    public void AnEmptyBoxIsNotValid()
    {
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 0 200] >>")
            .Add(4, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 50] /CropBox [10 10 10 40] >>");
        var pages = PdfDocument.Open(file.ToArray()).Pages;

        Assert.Equal(new PdfSize(612, 792), pages[0].DisplaySize);
        Assert.Equal(new PdfSize(100, 50), pages[1].DisplaySize);
    }

    [Fact]
    public void ABoxEmptyOnceWrittenIsNotValid()
    {
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 0.0000001] >>")
            .Add(4, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 50] /CropBox [10 10 10.0000004 40] >>");
        var document = PdfDocument.Open(file.ToArray());

        Assert.Equal(new PdfRectangle(0, 0, 612, 792), document.Pages[0].MediaBox);
        Assert.Equal(new PdfRectangle(0, 0, 100, 50), document.Pages[1].CropBox);

        var read = PdfDocument.Open(document.ToByteArray());
        Assert.Equal(new PdfRectangle(0, 0, 612, 792), read.Pages[0].MediaBox);
        Assert.Equal(new PdfRectangle(0, 0, 100, 50), read.Pages[1].CropBox);
    }

    [Fact]
    public void ResourcesSharedByPagesAreCopiedBeforeTheyChange()
    {
        // The pages share an indirect resource dictionary, and the second one an indirect font category with the first
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R 4 0 R 5 0 R] /Count 3 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Resources 6 0 R >>")
            .Add(4, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Resources 6 0 R >>")
            .Add(5, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Resources << /Font 7 0 R >> >>")
            .Add(6, "<< /Font 7 0 R >>")
            .Add(7, "<< /F1 8 0 R >>")
            .Add(8, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");
        var original = file.ToArray();
        var document = PdfDocument.Open(original);
        var courier = PdfFont.GetStandardFont(PdfStandardFont.Courier);
        document.Pages[0].CreateContentBuilder().DrawText("A", courier, 10, 0, 0);
        document.Pages[2].CreateContentBuilder().DrawText("B", courier, 10, 0, 0);

        using var output = new MemoryStream();
        document.SaveIncremental(output);
        Assert.Equal(original, output.ToArray()[..original.Length]);

        var read = PdfDocument.Open(output.ToArray());
        Assert.Equal(2, FontCount(read.Pages[0]));
        Assert.Equal(1, FontCount(read.Pages[1]));
        Assert.Equal(2, FontCount(read.Pages[2]));
        Assert.Equal(1, read.Objects.Resolve(read.Pages[1].Dictionary.Get<PdfDictionary>(PdfNames.Resources)![PdfNames.Font] as PdfReference ?? throw new InvalidOperationException()) is PdfDictionary fonts ? fonts.Count : 0);

        // The font the pages shared is still shared
        Assert.Equal(
            read.Pages[0].Resources!.Get<PdfDictionary>(PdfNames.Font)![PdfName.Create("F1")],
            read.Pages[1].Resources!.Get<PdfDictionary>(PdfNames.Font)![PdfName.Create("F1")]);

        static int FontCount(PdfPage page) => page.Resources!.Get<PdfDictionary>(PdfNames.Font)!.Count;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RemovingAPageRemovesTheDestinationsOfTheDeepBookmarks(bool isOutlineLoaded)
    {
        const int Depth = 300;
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R /Outlines 10 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] >>")
            .Add(10, "<< /Type /Outlines /First 11 0 R /Last 11 0 R >>");
        for (var i = 0; i < Depth; i++)
        {
            var children = i + 1 < Depth ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $" /First {12 + i} 0 R /Last {12 + i} 0 R") : "";
            file.Add(11 + i, string.Create(System.Globalization.CultureInfo.InvariantCulture, $"<< /Title (T) /Parent {10 + i} 0 R /Dest [3 0 R /Fit]{children} >>"));
        }

        var document = PdfDocument.Open(file.ToArray());
        if (isOutlineLoaded)
        {
            Assert.Single(document.Outlines);
        }

        document.Pages.RemoveAt(0);

        var read = PdfDocument.Open(document.ToByteArray());
        Assert.Empty(read.Pages);
        foreach (var reference in read.Objects.GetReferences())
        {
            Assert.False(reference.Resolve() is PdfDictionary dictionary && dictionary.ContainsKey(PdfNames.Dest));
        }
    }

    [Fact]
    public void RemovingAPageRemovesTheReferencesToIt()
    {
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R /Outlines 10 0 R /OpenAction [4 0 R /Fit] /Dests 20 0 R /Names << /Dests 21 0 R >> >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Annots [5 0 R 6 0 R 7 0 R] >>")
            .Add(4, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] >>")
            .Add(5, "<< /Type /Annot /Subtype /Link /Rect [0 0 10 10] /Dest [4 0 R /Fit] >>")
            .Add(6, "<< /Type /Annot /Subtype /Link /Rect [0 0 10 10] /A << /S /GoTo /D [4 0 R /XYZ 0 0 0] >> >>")
            .Add(7, "<< /Type /Annot /Subtype /Link /Rect [0 0 10 10] /A << /S /URI /URI (https://example.com) >> >>")
            .Add(10, "<< /Type /Outlines /First 11 0 R /Last 12 0 R /Count 2 >>")
            .Add(11, "<< /Title (One) /Parent 10 0 R /Next 12 0 R /Dest [3 0 R /Fit] >>")
            .Add(12, "<< /Title (Two) /Parent 10 0 R /Prev 11 0 R /Dest [4 0 R /Fit] >>")
            .Add(20, "<< /old [4 0 R /Fit] /kept [3 0 R /Fit] >>")
            .Add(21, "<< /Names [(a) [3 0 R /Fit] (b) << /D [4 0 R /Fit] >>] >>");
        var original = file.ToArray();

        foreach (var incremental in new[] { false, true })
        {
            var document = PdfDocument.Open(original);
            var removed = document.Pages[1].Reference;
            document.Pages.RemoveAt(1);

            using var output = new MemoryStream();
            if (incremental)
            {
                document.SaveIncremental(output);
            }
            else
            {
                document.Save(output);
            }

            var read = PdfDocument.Open(output.ToArray());
            Assert.Single(read.Pages);
            Assert.False(read.Catalog.ContainsKey(PdfName.Create("OpenAction")));
            Assert.Equal(["One", "Two"], read.Outlines.Select(item => item.Title));
            Assert.NotNull(read.Outlines[0].Destination);
            Assert.Null(read.Outlines[1].Destination);
            var links = read.Pages[0].Annotations.OfType<PdfLinkAnnotation>().ToList();
            Assert.HasCount(3, links);
            Assert.Null(links[0].Destination);
            Assert.Null(links[1].Destination);
            Assert.False(links[1].Dictionary.ContainsKey(PdfNames.A));
            Assert.Equal(new Uri("https://example.com"), links[2].Uri);
            Assert.Equal([PdfName.Create("kept")], read.Catalog.Get<PdfDictionary>(PdfNames.Dests)!.Keys);
            Assert.HasCount(2, read.Catalog.Get<PdfDictionary>(PdfNames.Names)!.Get<PdfDictionary>(PdfNames.Dests)!.Get<PdfArray>(PdfNames.Names)!);

            if (!incremental)
            {
                // The page is not written anymore
                Assert.DoesNotContain(read.Objects.GetReferences(), reference => read.Objects.Resolve(reference) is PdfDictionary { Count: > 0 } page && page.IsType(PdfNames.Page) && page != read.Pages[0].Dictionary);
            }

            _ = removed;
        }
    }

    [Theory]
    [InlineData("/Threads [<< /F 11 0 R >>]", "", "")]
    [InlineData("/AA << /WC << /S /GoTo /D [4 0 R /Fit] >> >>", "", "")]
    [InlineData("/OpenAction << /S /URI /URI (u) /Next << /S /GoTo /D [4 0 R /Fit] >> >>", "", "")]
    [InlineData("/AcroForm << /Fields [<< /FT /Tx /T (f) /AA << /C << /S /GoTo /D [4 0 R /Fit] >> >> >>] >>", "", "")]
    [InlineData("", "/AA << /O << /S /GoTo /D [4 0 R /Fit] >> >>", "")]
    [InlineData("", "/B [10 0 R]", "")]
    [InlineData("", "", "/A << /S /URI /URI (u) /Next << /S /GoTo /D [4 0 R /Fit] >> >>")]
    [InlineData("", "", "/AA << /E << /S /GoTo /D [4 0 R /Fit] >> >>")]
    [InlineData("", "", "/Private 9 0 R")]
    [InlineData("/PieceInfo << /App << /Private 8 0 R >> >>", "", "")]
    public void AFullSaveDoesNotWriteAPageThatTheRemainingObjectsReferTo(string catalog, string page, string annotation)
    {
        // The objects 8 and 9 are references to the page removed: a chain
        var original = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R " + catalog + " >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Annots [5 0 R] " + page + " >>")
            .Add(4, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Contents 6 0 R /B [11 0 R] >>")
            .Add(5, "<< /Type /Annot /Subtype /Link /Rect [0 0 10 10] " + annotation + " >>")
            .Add(6, HandWrittenPdf.Stream("% The content of the removed page"))
            .Add(8, "9 0 R")
            .Add(9, "4 0 R")
            .Add(10, "<< /Type /Bead /P 3 0 R /R [0 0 50 50] /N 11 0 R /V 11 0 R >>")
            .Add(11, "<< /Type /Bead /P 4 0 R /R [0 0 50 50] /N 10 0 R /V 10 0 R >>")
            .ToArray();
        foreach (var linearize in new[] { false, true })
        {
            var document = PdfDocument.Open(original);
            document.Pages.RemoveAt(1);
            var saved = document.ToByteArray(new PdfSaveOptions { CompressStreams = false, Linearize = linearize });

            Assert.DoesNotContain("The content of the removed page", Encoding.Latin1.GetString(saved), StringComparison.Ordinal);
            var read = PdfDocument.Open(saved);
            Assert.Single(read.Pages);
            Assert.Empty(read.Diagnostics);
        }
    }

    [Fact]
    public void RemovingAPageKeepsThePageTreeThatIsAlsoTheNameTreeOfTheDestinations()
    {
        var document = PdfDocument.Open(new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R /Names << /Dests 2 0 R >> >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R 4 0 R 5 0 R] /Count 3 /MediaBox [0 0 100 100] /Names [(A) [3 0 R /Fit] (B) [4 0 R /Fit]] >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R >>")
            .Add(4, "<< /Type /Page /Parent 2 0 R >>")
            .Add(5, "<< /Type /Page /Parent 2 0 R >>")
            .ToArray());

        document.Pages.RemoveAt(0);

        var read = PdfDocument.Open(document.ToByteArray());
        Assert.False(read.IsRepaired);
        Assert.Equal(2, read.Pages.Count);
        var names = read.Catalog.Get<PdfDictionary>(PdfNames.Names)!.Get<PdfDictionary>(PdfNames.Dests)!.Get<PdfArray>(PdfNames.Names)!;
        Assert.Equal("B", Assert.IsType<PdfString>(names[0]).ToText());
        Assert.Same(read.Pages[0].Dictionary, Assert.IsType<PdfArray>(names.GetResolved(1)).GetResolved(0));
    }

    [Fact]
    public void RemovingAPageRemovesItsBeadsFromTheArticleThreads()
    {
        var document = PdfDocument.Open(new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R /Threads [10 0 R 20 0 R] >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R 4 0 R 5 0 R] /Count 3 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /B [11 0 R 21 0 R] >>")
            .Add(4, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /B [12 0 R] >>")
            .Add(5, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /B [13 0 R] >>")
            .Add(10, "<< /Type /Thread /F 11 0 R /I << /Title (Article) >> >>")
            .Add(11, "<< /Type /Bead /T 10 0 R /P 3 0 R /R [0 0 50 50] /N 12 0 R /V 13 0 R >>")
            .Add(12, "<< /Type /Bead /P 4 0 R /R [0 0 50 50] /N 13 0 R /V 11 0 R >>")
            .Add(13, "<< /Type /Bead /P 5 0 R /R [0 0 50 50] /N 11 0 R /V 12 0 R >>")
            .Add(20, "<< /Type /Thread /F 21 0 R >>")
            .Add(21, "<< /Type /Bead /T 20 0 R /P 3 0 R /R [0 0 50 50] /N 21 0 R /V 21 0 R >>")
            .ToArray());
        var removedThread = Assert.IsType<PdfDictionary>(document.Catalog.Get<PdfArray>(PdfName.Create("Threads"))!.GetResolved(1));
        document.Pages.RemoveAt(0);
        Assert.False(removedThread.ContainsKey(PdfNames.F));

        var read = PdfDocument.Open(document.ToByteArray());
        var threads = read.Catalog.Get<PdfArray>(PdfName.Create("Threads"))!;
        var thread = Assert.IsType<PdfDictionary>(threads.GetResolved(0));
        Assert.HasCount(1, threads);
        var first = thread.Get<PdfDictionary>(PdfNames.F)!;
        var second = first.Get<PdfDictionary>(PdfNames.N)!;
        Assert.Same(read.Pages[0].Dictionary, first.Get<PdfDictionary>(PdfNames.P));
        Assert.Same(read.Pages[1].Dictionary, second.Get<PdfDictionary>(PdfNames.P));
        Assert.Same(thread, first.Get<PdfDictionary>(PdfName.Create("T")));
        Assert.Same(first, second.Get<PdfDictionary>(PdfNames.N));
        Assert.Same(second, first.Get<PdfDictionary>(PdfName.Create("V")));
        Assert.Same(first, second.Get<PdfDictionary>(PdfName.Create("V")));

        document.Pages.RemoveRange(0, 2);
        Assert.False(PdfDocument.Open(document.ToByteArray()).Catalog.ContainsKey(PdfName.Create("Threads")));
    }

    [Theory]
    [InlineData("[3 0 R 3 0 R 4 0 R]", "[]", 3)]
    [InlineData("[3 0 R 5 0 R 4 0 R]", "[3 0 R 6 0 R 3 0 R]", 5)]
    [InlineData("[7 0 R 4 0 R]", "[]", 2)]
    [InlineData("[7 0 R 3 0 R 4 0 R]", "[]", 3)]
    public void APageSeveralTimesInThePageTreeIsRemoved(string kids, string otherKids, int count)
    {
        // The object 7 is a reference to the page removed, which the catalog refers to
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R /Private [3 0 R 7 0 R] >>")
            .Add(2, $"<< /Type /Pages /Kids {kids} /Count {count} /MediaBox [0 0 100 100] >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /Private (Removed) >>")
            .Add(4, "<< /Type /Page /Parent 2 0 R >>")
            .Add(5, $"<< /Type /Pages /Parent 2 0 R /Kids {otherKids} /Count 3 >>")
            .Add(6, "<< /Type /Page /Parent 5 0 R >>")
            .Add(7, "3 0 R")
            .ToArray();
        foreach (var together in new[] { false, true })
        {
            var document = PdfDocument.Open(file);
            var pageCount = document.Pages.Count;
            if (together)
            {
                Assert.Equal(1, document.Pages.RemoveAll(page => page.Dictionary.ContainsKey(PdfName.Create("Private"))));
            }
            else
            {
                document.Pages.RemoveAt(0);
            }

            var saved = document.ToByteArray(new PdfSaveOptions { UseObjectStreams = false });
            Assert.DoesNotContain("(Removed)", Encoding.Latin1.GetString(saved), StringComparison.Ordinal);
            var read = PdfDocument.Open(saved);
            Assert.Equal(pageCount - 1, read.Pages.Count);
            Assert.Equal(pageCount - 1, read.Catalog.Get<PdfDictionary>(PdfNames.Pages)!.GetInteger(PdfNames.Count));
            Assert.Empty(read.Diagnostics);
        }
    }

    [Fact]
    public void APagePutBackInThePageTreeIsWritten()
    {
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A5);
        var page = document.Pages.Add(PdfSize.A4);
        document.Pages.RemoveAt(1);
        document.Catalog.Get<PdfDictionary>(PdfNames.Pages)!.Get<PdfArray>(PdfNames.Kids)!.Add(page.Reference);

        Assert.HasCount(2, PdfDocument.Open(document.ToByteArray()).Pages);
    }

    /// <summary>Creates a tagged file: each page has a bookmark, a link, and elements nested in a chain under its own element.</summary>
    private static byte[] CreateTaggedPages(int pageCount, int elementsPerPage)
    {
        const int First = 10;
        var stride = elementsPerPage + 3;
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R /Outlines 3 0 R /StructTreeRoot 4 0 R >>")
            .Add(2, string.Create(CultureInfo.InvariantCulture, $"<< /Type /Pages /Count {pageCount} /Kids [{string.Join(' ', Enumerable.Range(0, pageCount).Select(i => $"{First + (i * stride)} 0 R"))}] >>"))
            .Add(3, string.Create(CultureInfo.InvariantCulture, $"<< /Type /Outlines /First {First + 1} 0 R /Last {First + ((pageCount - 1) * stride) + 1} 0 R >>"))
            .Add(4, string.Create(CultureInfo.InvariantCulture, $"<< /Type /StructTreeRoot /K [{string.Join(' ', Enumerable.Range(0, pageCount).Select(i => $"{First + (i * stride) + 3} 0 R"))}] >>"));
        for (var i = 0; i < pageCount; i++)
        {
            var page = First + (i * stride);
            var next = i + 1 < pageCount ? string.Create(CultureInfo.InvariantCulture, $"/Next {page + stride + 1} 0 R") : "";
            file.Add(page, string.Create(CultureInfo.InvariantCulture, $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 {100 + i}] /Annots [{page + 2} 0 R] >>"));
            file.Add(page + 1, string.Create(CultureInfo.InvariantCulture, $"<< /Title (Page) /Parent 3 0 R /Dest [{page} 0 R /Fit] {next} >>"));
            file.Add(page + 2, string.Create(CultureInfo.InvariantCulture, $"<< /Type /Annot /Subtype /Link /Rect [0 0 10 10] /Dest [{First} 0 R /Fit] >>"));
            for (var j = 0; j < elementsPerPage; j++)
            {
                var element = page + 3 + j;
                var kid = j + 1 < elementsPerPage ? string.Create(CultureInfo.InvariantCulture, $"{element + 1} 0 R") : "0";
                file.Add(element, string.Create(CultureInfo.InvariantCulture, $"<< /Type /StructElem /S /P /P {(j == 0 ? 4 : element - 1)} 0 R /Pg {page} 0 R /K {kid} >>"));
            }
        }

        return file.ToArray();
    }

    [Theory]
    [InlineData(10)]
    [InlineData(70)]
    [InlineData(1000)]
    public void RemovingAPageRemovesItsContentFromTheDeepStructureElements(int depth)
    {
        var document = PdfDocument.Open(CreateTaggedPages(pageCount: 2, elementsPerPage: depth));
        document.Pages.RemoveAt(1);

        // The save writes the references left as null: the elements must not have them anymore
        var kid = document.Catalog.Get<PdfDictionary>(PdfNames.StructTreeRoot)!.Get<PdfArray>(PdfNames.K)!.GetResolved(1) as PdfDictionary;
        var count = 0;
        for (; kid is not null; kid = kid.Get<PdfDictionary>(PdfNames.K))
        {
            Assert.False(kid.ContainsKey(PdfName.Create("Pg")));
            count++;
        }

        Assert.Equal(depth, count);
        var read = PdfDocument.Open(document.ToByteArray());
        Assert.Single(read.Objects.GetReferences(), reference => reference.Resolve() is PdfDictionary dictionary && dictionary.IsType(PdfNames.Page));
    }

    [Fact]
    public void RemovingPagesTogetherGivesTheResultOfRemovingThemOneByOne()
    {
        var file = CreateTaggedPages(pageCount: 12, elementsPerPage: 3);
        var expected = PdfDocument.Open(file);
        foreach (var index in new[] { 11, 7, 6, 5, 2, 0 })
        {
            expected.Pages.RemoveAt(index);
        }

        var all = PdfDocument.Open(file);
        var heights = new HashSet<double> { 100, 102, 105, 106, 107, 111 };
        #region PdfPageCollection_RemoveAll
        // Read the structures of the document once, whatever the number of pages
        var removedCount = all.Pages.RemoveAll(page => heights.Contains(page.MediaBox.Height));
        #endregion

        var ranges = PdfDocument.Open(file);
        ranges.Pages.RemoveRange(11, 1);
        ranges.Pages.RemoveRange(5, 3);
        ranges.Pages.RemoveRange(2, 1);
        ranges.Pages.RemoveRange(4, 0);
        ranges.Pages.RemoveRange(0, 1);

        Assert.Equal(6, removedCount);
        Assert.Equal([101, 103, 104, 108, 109, 110], all.Pages.Select(page => page.MediaBox.Height));
        Assert.Equal([0, 1, 2, 3, 4, 5], all.Pages.Select(all.Pages.IndexOf));
        var options = new PdfSaveOptions { CompressStreams = false };
        Assert.Equal(expected.ToByteArray(options), all.ToByteArray(options));
        Assert.Equal(expected.ToByteArray(options), ranges.ToByteArray(options));
        Assert.Equal(0, all.Pages.RemoveAll(_ => false));
        Assert.Throws<ArgumentOutOfRangeException>(() => all.Pages.RemoveRange(-1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => all.Pages.RemoveRange(0, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => all.Pages.RemoveRange(5, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => all.Pages.RemoveRange(7, 0));
        Assert.HasCount(6, all.Pages);
    }

    [Fact]
    public void RemovingManyTaggedPagesAllocatesInProportionToTheDocument()
    {
        Assert.InRange(Measure(400, removeAll: true) / Measure(100, removeAll: true), 0, 7);

        // One by one too: the memory of the walks is reused
        Assert.InRange(Measure(400, removeAll: false) / Measure(100, removeAll: false), 0, 7);

        static double Measure(int pageCount, bool removeAll)
        {
            var document = PdfDocument.Open(CreateTaggedPages(pageCount, elementsPerPage: 20));
            Assert.HasCount(pageCount, document.Pages);
            var before = GC.GetAllocatedBytesForCurrentThread();
            if (removeAll)
            {
                document.Pages.RemoveAll(page => page.MediaBox.Height > 100);
            }
            else
            {
                while (document.Pages.Count > 1)
                {
                    document.Pages.RemoveAt(document.Pages.Count - 1);
                }
            }

            Assert.Single(document.Pages);
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
    }

    [Fact]
    public void RemovingAPageRemovesItsContentFromTheStructureTree()
    {
        var document = new PdfDocument();
        var root = document.StructureTree.AddElement("Document");
        var first = root.AddElement("P");
        var second = root.AddElement("P");
        var font = PdfFont.GetStandardFont(PdfStandardFont.Helvetica);
        var page1 = document.Pages.Add(PdfSize.A5);
        var page2 = document.Pages.Add(PdfSize.A5);
        page1.CreateContentBuilder().BeginStructureElement(first).DrawText("One", font, 10, 10, 10).EndMarkedContent();
        page2.CreateContentBuilder().BeginStructureElement(second).DrawText("Two", font, 10, 10, 10).EndMarkedContent();
        var link = page2.Annotations.AddLink(new PdfRectangle(0, 0, 10, 10), new Uri("https://example.com"));
        second.AddAnnotation(link);

        document.Pages.RemoveAt(1);
        var read = PdfDocument.Open(document.ToByteArray());

        Assert.Single(read.Pages);
        var elements = read.StructureTree.Elements[0].Children;
        Assert.HasCount(2, elements);
        Assert.NotNull(elements[0].Dictionary[PdfNames.K]);
        Assert.Empty(elements[1].Dictionary.Get<PdfArray>(PdfNames.K)!);
        var nums = read.StructureTree.Elements[0].Dictionary.Get<PdfDictionary>(PdfNames.P)!.Get<PdfDictionary>(PdfName.Create("ParentTree"))!.Get<PdfArray>(PdfName.Create("Nums"))!;
        Assert.HasCount(2, nums);
    }

    [Fact]
    public void PageBoxes()
    {
        var document = new PdfDocument();
        var page = document.Pages.Add(new PdfSize(600, 800));
        page.CropBox = new PdfRectangle(10, 10, 590, 790);

        Assert.Equal(page.CropBox, page.BleedBox);
        Assert.Equal(page.CropBox, page.TrimBox);
        Assert.Equal(page.CropBox, page.ArtBox);

        page.BleedBox = new PdfRectangle(20, 20, 580, 780);
        page.TrimBox = new PdfRectangle(30, 30, 570, 770);
        page.ArtBox = new PdfRectangle(40, 40, 560, 760);
        page.Rotation = 90;
        Assert.Throws<ArgumentException>(() => page.TrimBox = new PdfRectangle(0, 0, double.NaN, 1));
        Assert.Throws<ArgumentException>(() => page.MediaBox = new PdfRectangle(0, 0, double.PositiveInfinity, 1));

        var read = PdfDocument.Open(document.ToByteArray()).Pages[0];
        Assert.Equal(new PdfRectangle(20, 20, 580, 780), read.BleedBox);
        Assert.Equal(new PdfRectangle(30, 30, 570, 770), read.TrimBox);
        Assert.Equal(new PdfRectangle(40, 40, 560, 760), read.ArtBox);
        Assert.Equal(new PdfRectangle(10, 10, 590, 790), read.CropBox);
        Assert.Equal(90, read.Rotation);
    }

    [Fact]
    public void TheBoxesOfAFileAreRead()
    {
        // The boxes are not inherited (Table 31): the node's trim box is ignored
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 /TrimBox [1 1 2 2] /CropBox [5 5 95 95] >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /ArtBox [10 20 30 40] >>");
        var page = PdfDocument.Open(file.ToArray()).Pages[0];

        Assert.Equal(new PdfRectangle(5, 5, 95, 95), page.TrimBox);
        Assert.Equal(new PdfRectangle(5, 5, 95, 95), page.BleedBox);
        Assert.Equal(new PdfRectangle(10, 20, 30, 40), page.ArtBox);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public void DisplayCoordinates(int rotation)
    {
        // A page cropped at a nonzero origin: a mark drawn at the top-left corner of the display appears there
        var document = new PdfDocument();
        var page = document.Pages.Add(new PdfSize(300, 200));
        page.CropBox = new PdfRectangle(50, 20, 250, 120);
        page.Rotation = rotation;

        var size = page.DisplaySize;
        Assert.Equal(rotation is 90 or 270 ? new PdfSize(100, 200) : new PdfSize(200, 100), size);
        page.CreateContentBuilder()
            .Transform(page.DisplayToUserSpace)
            .SetFillRgb(1, 0, 0)
            .Rectangle(0, size.Height - 10, 10, 10)
            .Fill();

        // The corners of the display space are the corners of the crop box
        var corners = new[] { (0d, 0d), (size.Width, 0d), (0d, size.Height), (size.Width, size.Height) }
            .Select(point => page.DisplayToUserSpace.Transform(point.Item1, point.Item2))
            .Select(point => (Math.Round(point.X, 6, MidpointRounding.AwayFromZero), Math.Round(point.Y, 6, MidpointRounding.AwayFromZero)))
            .ToHashSet();
        Assert.True(corners.SetEquals([(50, 20), (250, 20), (50, 120), (250, 120)]));
        var back = page.UserSpaceToDisplay.Transform(page.DisplayToUserSpace.Transform(12, 34).X, page.DisplayToUserSpace.Transform(12, 34).Y);
        Assert.Equal(12, back.X, 6);
        Assert.Equal(34, back.Y, 6);

        using var image = page.Render(new PdfRenderOptions { UseSystemFonts = false });
        Assert.Equal((int)size.Width, image.Width);
        AssertColor(image.Frames[0][5, 5], 255, 0, 0);
        AssertColor(image.Frames[0][image.Width - 5, image.Height - 5], 255, 255, 255);
    }

    [Fact]
    public void DisplayCoordinatesAreInPointsWithAUserUnit()
    {
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 50] /UserUnit 3 /Rotate 90 >>");
        var page = PdfDocument.Open(file.ToArray()).Pages[0];

        Assert.Equal(new PdfSize(150, 300), page.DisplaySize);
        var (x, y) = page.DisplayToUserSpace.Transform(150, 300);
        Assert.Equal(0, x, 6);
        Assert.Equal(50, y, 6);
    }

    [Fact]
    public void MovePages()
    {
        // A tree of two nodes: the second rotates its pages
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 3 /MediaBox [0 0 100 100] /Resources << /Font << /F1 9 0 R >> >> >>")
            .Add(3, "<< /Type /Pages /Parent 2 0 R /Kids [5 0 R 6 0 R] /Count 2 >>")
            .Add(4, "<< /Type /Pages /Parent 2 0 R /Kids [7 0 R] /Count 1 /Rotate 90 >>")
            .Add(5, "<< /Type /Page /Parent 3 0 R /Contents 10 0 R >>")
            .Add(6, "<< /Type /Page /Parent 3 0 R /Contents 11 0 R >>")
            .Add(7, "<< /Type /Page /Parent 4 0 R /Contents 12 0 R >>")
            .Add(9, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")
            .Add(10, HandWrittenPdf.Stream("BT /F1 10 Tf (A) Tj ET"))
            .Add(11, HandWrittenPdf.Stream("BT /F1 10 Tf (B) Tj ET"))
            .Add(12, HandWrittenPdf.Stream("BT /F1 10 Tf (C) Tj ET"));
        var original = file.ToArray();
        var document = PdfDocument.Open(original);
        var a = document.Pages[0];

        document.Pages.Move(0, 2);
        document.Pages.Move(2, 1);
        document.Pages.Move(0, 2);

        Assert.Equal(["A", "C", "B"], document.Pages.Select(page => page.ExtractText()));
        Assert.Same(a, document.Pages[0]);
        Assert.Throws<ArgumentOutOfRangeException>(() => document.Pages.Move(0, 3));

        using var output = new MemoryStream();
        document.SaveIncremental(output);
        var read = PdfDocument.Open(output.ToArray());
        Assert.Equal(["A", "C", "B"], read.Pages.Select(page => page.ExtractText()));
        Assert.Equal([0, 90, 0], read.Pages.Select(page => page.Rotation));
        Assert.Equal(3, read.Catalog.Get<PdfDictionary>(PdfNames.Pages)!.GetInteger(PdfNames.Count));
        Assert.Equal(3, read.Pages[1].Dictionary.Get<PdfDictionary>(PdfNames.Parent)!.GetInteger(PdfNames.Count));
        Assert.Equal(0, read.Objects.Resolve(read.Catalog.Get<PdfDictionary>(PdfNames.Pages)!.Get<PdfArray>(PdfNames.Kids)![0] as PdfReference ?? throw new InvalidOperationException()) is PdfDictionary first ? first.GetInteger(PdfNames.Count) : -1);
    }

    [Fact]
    public void MovingAPageKeepsTheDestinationsToIt()
    {
        var document = new PdfDocument();
        var first = document.Pages.Add(PdfSize.A5);
        var second = document.Pages.Add(PdfSize.A5);
        document.Outlines.Add("Second", PdfDestination.Fit(second));
        first.Annotations.AddLink(new PdfRectangle(0, 0, 10, 10), PdfDestination.Fit(second));

        document.Pages.Move(1, 0);
        var read = PdfDocument.Open(document.ToByteArray());

        Assert.Same(read.Pages[0], read.Outlines[0].Destination!.Page);
        Assert.Same(read.Pages[0], read.Pages[1].Annotations.OfType<PdfLinkAnnotation>().Single().Destination!.Page);
    }

    [Fact]
    public void DuplicatePages()
    {
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 /Rotate 180 /Resources << /Font << /F1 5 0 R >> >> >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Contents 4 0 R /StructParents 0 /Annots [6 0 R 7 0 R] >>")
            .Add(4, HandWrittenPdf.Stream("BT /F1 10 Tf (Page) Tj ET"))
            .Add(5, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")
            .Add(6, "<< /Type /Annot /Subtype /Text /Rect [0 0 10 10] /Contents (Note) /P 3 0 R /NM (n1) >>")
            .Add(7, "<< /Type /Annot /Subtype /Widget /FT /Tx /T (field) /Rect [0 0 10 10] /P 3 0 R >>");
        var original = file.ToArray();
        var document = PdfDocument.Open(original);

        var copy = document.Pages.Duplicate(0);
        copy.CreateContentBuilder().DrawText("Copy", PdfFont.GetStandardFont(PdfStandardFont.Courier), 10, 0, 50);

        using var output = new MemoryStream();
        document.SaveIncremental(output);
        var read = PdfDocument.Open(output.ToArray());
        Assert.HasCount(2, read.Pages);
        Assert.Equal("Page", read.Pages[0].ExtractText());
        Assert.Equal("Page\nCopy", read.Pages[1].ExtractText());
        Assert.Equal(180, read.Pages[1].Rotation);
        Assert.False(read.Pages[1].Dictionary.ContainsKey(StructParents));
        Assert.HasCount(1, read.Pages[0].Resources!.Get<PdfDictionary>(PdfNames.Font)!);

        // The note is copied, the widget is not
        var annotation = Assert.Single(read.Pages[1].Annotations);
        Assert.Equal("Note", annotation.Contents);
        Assert.Equal(read.Pages[1].Reference, annotation.Dictionary[PdfNames.P]);
        Assert.False(annotation.Dictionary.ContainsKey(PdfName.Create("NM")));
        Assert.HasCount(2, read.Pages[0].Annotations);
    }

    [Fact]
    public void AChangeOfADuplicatedPageDoesNotChangeTheOriginal()
    {
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /AA << /O << /S /URI /URI (https://example.com) /Next [<< /S /Named /N /NextPage >>] >> >> /Group << /S /Transparency /CS [/CalGray << /WhitePoint [1 1 1] >>] >> /PieceInfo << /App << /Private << /A [1 [2 3]] >> >> >> /Resources << /ExtGState << /G << /CA 1 /D [[1] 0] >> >> /Font << /F << /Type /Font /Subtype /Type1 /BaseFont /Helvetica >> >> >> /Annots [6 0 R << /Type /Annot /Subtype /Square /Rect [0 0 5 5] /BS << /W 1 >> >>] >>")
            .Add(6, "<< /Type /Annot /Subtype /Link /Rect [0 0 10 10] /BS << /W 1 /D [3 2] >> /A << /S /URI /URI (https://example.com) >> /MK << /BG [1 0 0] >> /AP << /N 7 0 R >> /P 3 0 R >>")
            .Add(7, HandWrittenPdf.Stream("", " /Type /XObject /Subtype /Form /BBox [0 0 1 1]"));
        var document = PdfDocument.Open(file.ToArray());
        var original = document.Pages[0];
        var expected = GetTexts(original);

        var copy = document.Pages.Duplicate(0);

        Assert.HasCount(2, copy.Annotations);
        Assert.Same(original.Annotations[0].Dictionary.Get<PdfDictionary>(PdfName.Create("AP"))!.GetResolved(PdfNames.N), copy.Annotations[0].Dictionary.Get<PdfDictionary>(PdfName.Create("AP"))!.GetResolved(PdfNames.N));
        copy.AdditionalActions[PdfActionTrigger.PageOpen] = null;
        copy.Annotations[0].Border.Width = 5;

        // Each direct dictionary and array of the page and of its annotations
        var changes = Change(copy.Dictionary) + copy.Annotations.Sum(annotation => Change(annotation.Dictionary));
        Assert.True(changes > 20, $"{changes} changes");
        Assert.Equal(expected.Page, GetTexts(original).Page);
        Assert.Equal(expected.Annotations, GetTexts(original).Annotations);

        static (string Page, string[] Annotations) GetTexts(PdfPage page) => (page.Dictionary.ToString()!, [.. page.Annotations.Select(annotation => annotation.Dictionary.ToString()!)]);

        static int Change(PdfObject value)
        {
            var count = 1;
            switch (value)
            {
                case PdfDictionary dictionary:
                    foreach (var (_, item) in dictionary)
                    {
                        count += item is PdfDictionary or PdfArray ? Change(item) : 0;
                    }

                    dictionary[PdfName.Create("Changed")] = PdfBoolean.True;
                    break;

                case PdfArray array:
                    foreach (var item in array)
                    {
                        count += item is PdfDictionary or PdfArray ? Change(item) : 0;
                    }

                    array.Add(PdfBoolean.True);
                    break;
            }

            return count;
        }
    }

    [Theory]
    [InlineData("add")]
    [InlineData("insert")]
    [InlineData("duplicate")]
    [InlineData("add twice")]
    public void TheRepliesOfACopiedPageAreRepliesToTheCopies(string operation)
    {
        // The replies come before their comment, one replies to a widget, one is a direct object, and an action names an annotation
        var source = PdfDocument.Open(new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 /MediaBox [0 0 100 100] >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /AA << /O << /S /Hide /T 10 0 R >> >> /Annots [12 0 R 11 0 R 10 0 R 13 0 R 14 0 R << /Type /Annot /Subtype /Text /Rect [0 0 9 9] /Contents (direct) /IRT 10 0 R >> 15 0 R 16 0 R] >>")
            .Add(4, "<< /Type /Page /Parent 2 0 R /Annots [17 0 R] >>")
            .Add(10, "<< /Type /Annot /Subtype /Text /Rect [0 0 9 9] /Contents (comment) /P 3 0 R /Popup 14 0 R >>")
            .Add(11, "<< /Type /Annot /Subtype /Text /Rect [0 0 9 9] /Contents (reply) /IRT 10 0 R /RT /Group /P 3 0 R >>")
            .Add(12, "<< /Type /Annot /Subtype /Text /Rect [0 0 9 9] /Contents (reply of reply) /IRT 11 0 R /P 3 0 R >>")
            .Add(13, "<< /Type /Annot /Subtype /Widget /FT /Tx /T (f) /Rect [0 0 9 9] /P 3 0 R >>")
            .Add(14, "<< /Type /Annot /Subtype /Popup /Rect [0 0 9 9] /Parent 10 0 R >>")
            .Add(15, "<< /Type /Annot /Subtype /Text /Rect [0 0 9 9] /Contents (reply to widget) /IRT 13 0 R /RT /R >>")
            .Add(16, "<< /Subtype /Link /Rect [0 0 9 9] /Contents (link) /A << /S /Hide /T [11 0 R 17 0 R] >> >>")
            .Add(17, "<< /Subtype /Text /Rect [0 0 9 9] /Contents (other page) >>")
            .ToArray());
        var target = operation == "duplicate" ? source : new PdfDocument();
        var pageCount = operation == "add twice" ? 2 : 1;
        for (var i = 0; i < pageCount; i++)
        {
            _ = operation switch
            {
                "insert" => target.Pages.Insert(0, source.Pages[0]),
                "duplicate" => target.Pages.Duplicate(0),
                _ => target.Pages.Add(source.Pages[0]),
            };
        }

        var read = PdfDocument.Open(target.ToByteArray());
        foreach (var page in read.Pages.Where((_, index) => operation != "duplicate" || index == 1))
        {
            var annotations = page.Annotations.ToDictionary(annotation => annotation.Contents!, StringComparer.Ordinal);
            Assert.Equal(["comment", "direct", "link", "reply", "reply of reply", "reply to widget"], annotations.Keys.Order(StringComparer.Ordinal));
            Assert.Same(annotations["comment"], ((PdfMarkupAnnotation)annotations["reply"]).InReplyTo);
            Assert.Same(annotations["reply"], ((PdfMarkupAnnotation)annotations["reply of reply"]).InReplyTo);
            Assert.Same(annotations["comment"], ((PdfMarkupAnnotation)annotations["direct"]).InReplyTo);
            Assert.False(annotations["reply to widget"].Dictionary.ContainsKey(PdfName.Create("IRT")));
            Assert.False(annotations["reply to widget"].Dictionary.ContainsKey(PdfName.Create("RT")));
            Assert.Equal(PdfName.Create("Group"), annotations["reply"].Dictionary[PdfName.Create("RT")]);
            Assert.Same(annotations["comment"].Dictionary, page.Dictionary.Get<PdfDictionary>(PdfName.Create("AA"))!.Get<PdfDictionary>(PdfName.Create("O"))!.GetResolved(PdfName.Create("T")));
            var hidden = annotations["link"].Dictionary.Get<PdfDictionary>(PdfNames.A)!.Get<PdfArray>(PdfName.Create("T"))!;
            Assert.Same(annotations["reply"].Dictionary, hidden.GetResolved(0));
        }

        if (operation != "duplicate")
        {
            // No annotation is on no page
            var annotations = read.Objects.GetReferences().Select(reference => reference.Resolve()).OfType<PdfDictionary>().Count(dictionary => dictionary.ContainsKey(PdfNames.Rect));
            Assert.Equal(6 * pageCount, annotations);

            // The annotation of the other page is known once this page is imported
            target.Pages.Add(source.Pages[1]);
            var last = PdfDocument.Open(target.ToByteArray());
            Assert.Same(last.Pages[^1].Annotations[0].Dictionary, last.Pages[0].Annotations.Single(annotation => annotation.Contents == "link").Dictionary.Get<PdfDictionary>(PdfNames.A)!.Get<PdfArray>(PdfName.Create("T"))!.GetResolved(1));
        }
    }

    [Fact]
    public void ALongChainOfRepliesIsImported()
    {
        // More replies than the depth of the objects the importer follows
        const int Count = 1000;
        var source = new PdfDocument();
        var annotations = source.Pages.Add(PdfSize.A4).Annotations;
        PdfMarkupAnnotation comment = annotations.AddNote(new PdfPoint(10, 10), "comment");
        for (var i = 0; i < Count; i++)
        {
            comment = annotations.AddReply(comment, "reply");
        }

        var target = new PdfDocument();
        var page = target.Pages.Add(source.Pages[0]);

        var copies = page.Annotations.OfType<PdfMarkupAnnotation>().ToArray();
        Assert.HasCount(Count + 1, copies);
        for (var i = 1; i < copies.Length; i++)
        {
            Assert.Same(copies[i - 1], copies[i].InReplyTo);
        }
    }

    [Theory]
    [InlineData("/Type /StructElem ")]
    [InlineData("")]
    public void TheStructureIsNotImportedWithTheStructureDestinationOfALink(string type)
    {
        var source = PdfDocument.Open(new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R /StructTreeRoot 9 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R 5 0 R] /Count 2 /MediaBox [0 0 100 100] >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /Annots [4 0 R 6 0 R] >>")
            .Add(4, "<< /Type /Annot /Subtype /Link /Rect [0 0 9 9] /A << /S /GoTo /D [5 0 R /Fit] /SD [10 0 R /Fit] >> >>")
            .Add(5, "<< /Type /Page /Parent 2 0 R >>")
            .Add(6, "<< /Type /Annot /Subtype /Link /Rect [0 0 9 9] /Element 11 0 R /Dest [10 0 R /Fit] /A << /S /URI /URI (https://example.com) /P 5 0 R >> >>")
            .Add(9, "<< /Type /StructTreeRoot /K [10 0 R 11 0 R] >>")
            .Add(10, "<< " + type + "/S /H1 /P 9 0 R /Pg 5 0 R /Alt (Secret heading) >>")
            .Add(11, "<< " + type + "/S /P /P 10 0 R /Pg 5 0 R /Alt (Secret text) >>")
            .ToArray());

        var target = new PdfDocument();
        target.Pages.Add(source.Pages[0]);

        var file = target.ToByteArray(new PdfSaveOptions { UseObjectStreams = false, CompressStreams = false });
        var text = Encoding.Latin1.GetString(file);
        Assert.DoesNotContain("Secret", text);
        Assert.DoesNotContain("StructElem", text);
        Assert.DoesNotContain("StructTreeRoot", text);
        Assert.DoesNotContain("/SD", text);

        target.Pages.Add(source.Pages[1]);
        var read = PdfDocument.Open(target.ToByteArray());
        Assert.Same(read.Pages[1], ((PdfLinkAnnotation)read.Pages[0].Annotations[0]).Destination!.Page);
        Assert.Equal("https://example.com", read.Pages[0].Annotations[1].Dictionary.Get<PdfDictionary>(PdfNames.A)!.GetText(PdfName.Create("URI")));

        // The structure of a duplicated page is the one of its document
        source.Pages.Duplicate(0);
        Assert.NotNull(((PdfLinkAnnotation)source.Pages[1].Annotations[0]).Destination!.StructureElement);
    }

    [Fact]
    public void TheMediaOfARenditionActionIsImported()
    {
        // The /Type of a rendition and of a media clip is optional. As a structure element, they have a /S name and a /P dictionary
        var source = PdfDocument.Open(new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 100 100] >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /Annots [4 0 R] >>")
            .Add(4, "<< /Type /Annot /Subtype /Screen /Rect [0 0 9 9] /P 3 0 R /A << /S /Rendition /OP 0 /AN 4 0 R /R 5 0 R >> >>")
            .Add(5, "<< /S /MR /N (Video) /C 6 0 R /P << /MH << /C true >> >> >>")
            .Add(6, "<< /S /MCD /CT (video/mp4) /D << /Type /Filespec /F (video.mp4) >> /P << /TF (TEMPACCESS) >> >>")
            .ToArray());

        var target = new PdfDocument();
        target.Pages.Add(source.Pages[0]);

        var read = PdfDocument.Open(target.ToByteArray());
        var action = Assert.Single(read.Pages[0].Annotations).Dictionary.Get<PdfDictionary>(PdfNames.A);
        var rendition = action!.Get<PdfDictionary>(PdfName.Create("R"));
        Assert.NotNull(rendition);
        Assert.Equal("Video", rendition.GetText(PdfNames.N));
        var clip = rendition.Get<PdfDictionary>(PdfNames.C);
        Assert.NotNull(clip);
        Assert.Equal("video/mp4", clip.GetText(PdfName.Create("CT")));
    }

    [Fact]
    public void ImportPages()
    {
        var font = PdfFont.Load(File.ReadAllBytes(TestHarness.RepositoryPaths.Fonts / "noto-sans" / "NotoSans-Regular.subset.ttf"));
        var source = new PdfDocument();
        var sourcePage1 = source.Pages.Add(new PdfSize(200, 100));
        var sourcePage2 = source.Pages.Add(new PdfSize(300, 100));
        sourcePage1.CreateContentBuilder().DrawText("First", font, 12, 10, 10);
        sourcePage2.CreateContentBuilder().DrawText("Second", font, 12, 10, 10);
        sourcePage1.Annotations.AddLink(new PdfRectangle(0, 0, 10, 10), PdfDestination.Fit(sourcePage2));
        sourcePage2.Annotations.AddLink(new PdfRectangle(0, 0, 10, 10), PdfDestination.Fit(sourcePage1));
        sourcePage2.Rotation = 90;

        var target = PdfDocument.Open(HandWrittenPdf.CreateSimple().ToArray());
        var imported1 = target.Pages.Add(sourcePage1);
        var imported2 = target.Pages.Add(sourcePage2);
        target.Pages.Insert(0, sourcePage1);

        var read = PdfDocument.Open(target.ToByteArray());
        Assert.Equal(["First", "Hello", "First", "Second"], read.Pages.Select(page => page.ExtractText()));
        Assert.Equal(90, read.Pages[3].Rotation);
        Assert.Equal(new PdfRectangle(0, 0, 300, 100), read.Pages[3].MediaBox);

        // The links go to the copies (the copy made when the link was), forward links included; the font is shared by the copies of a document
        Assert.Same(read.Pages[3], read.Pages[2].Annotations.OfType<PdfLinkAnnotation>().Single().Destination!.Page);
        Assert.Same(read.Pages[2], read.Pages[3].Annotations.OfType<PdfLinkAnnotation>().Single().Destination!.Page);
        Assert.Same(read.Pages[3], read.Pages[0].Annotations.OfType<PdfLinkAnnotation>().Single().Destination!.Page);
        Assert.Equal(read.Pages[0].Resources!.Get<PdfDictionary>(PdfNames.Font)!.First().Value, read.Pages[3].Resources!.Get<PdfDictionary>(PdfNames.Font)!.First().Value);
        Assert.NotSame(imported1, imported2);
    }

    [Fact]
    public void ImportPagesOfAnEncryptedDocument()
    {
        var source = new PdfDocument { Encryption = new PdfEncryption("user", "owner") };
        source.Pages.Add(PdfSize.A5).CreateContentBuilder().DrawText("Secret", PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 12, 10, 10);
        var encrypted = PdfDocument.Open(source.ToByteArray(), new PdfReadOptions { Password = "user" });

        var target = new PdfDocument();
        target.Pages.Add(encrypted.Pages[0]);

        var read = PdfDocument.Open(target.ToByteArray());
        Assert.False(read.IsEncrypted);
        Assert.Equal("Secret", read.Pages[0].ExtractText());
    }

    [Fact]
    public void ImportFollowsTheIndirectObjectsThatAreReferences()
    {
        var source = PdfDocument.Open(new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Chain 4 0 R /Loop 6 0 R /Cycle 7 0 R >>")
            .Add(4, "5 0 R")
            .Add(5, "(end)")
            .Add(6, "6 0 R")
            .Add(7, "8 0 R")
            .Add(8, "7 0 R")
            .ToArray());

        var target = new PdfDocument();
        target.Pages.Add(source.Pages[0]);

        var page = PdfDocument.Open(target.ToByteArray()).Pages[0].Dictionary;
        Assert.Equal("end", page.GetText(PdfName.Create("Chain")));
        Assert.Same(PdfNull.Instance, page[PdfName.Create("Loop")]);
        Assert.Same(PdfNull.Instance, page[PdfName.Create("Cycle")]);
    }

    [Fact]
    public void ImportResolvesTheNamedDestinations()
    {
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R /Names << /Dests << /Names [(target) [4 0 R /Fit]] >> >> >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 /MediaBox [0 0 100 100] >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /Annots [5 0 R] >>")
            .Add(4, "<< /Type /Page /Parent 2 0 R >>")
            .Add(5, "<< /Type /Annot /Subtype /Link /Rect [0 0 10 10] /Dest (target) >>");
        var source = PdfDocument.Open(file.ToArray());

        var target = new PdfDocument();
        target.Pages.Add(source.Pages[0]);
        target.Pages.Add(source.Pages[1]);

        var read = PdfDocument.Open(target.ToByteArray());
        Assert.Same(read.Pages[1], read.Pages[0].Annotations.OfType<PdfLinkAnnotation>().Single().Destination!.Page);
    }

    #region Pdf_MergeDocuments
    public static byte[] Merge(IEnumerable<byte[]> files)
    {
        var result = new PdfDocument();
        foreach (var file in files)
        {
            // The source documents must stay open until the result is saved
            var source = PdfDocument.Open(file);
            foreach (var page in source.Pages)
            {
                result.Pages.Add(page);
            }
        }

        return result.ToByteArray();
    }
    #endregion

    [Fact]
    public void Example_MergeDocuments()
    {
        var merged = Merge([HandWrittenPdf.CreateSimple("One").ToArray(), HandWrittenPdf.CreateSimple("Two").ToArray()]);

        Assert.Equal(["One", "Two"], PdfDocument.Open(merged).Pages.Select(page => page.ExtractText()));
    }

    [Fact]
    public void Example_ReorderPages()
    {
        var document = new PdfDocument();
        var font = PdfFont.GetStandardFont(PdfStandardFont.Helvetica);
        foreach (var text in new[] { "Cover", "Chapter", "Contents" })
        {
            document.Pages.Add(PdfSize.A5).CreateContentBuilder().DrawText(text, font, 12, 20, 20);
        }

        #region Pdf_ReorderPages
        // Move the table of contents after the cover, and repeat the cover at the end
        document.Pages.Move(2, 1);
        document.Pages.Insert(document.Pages.Count, document.Pages[0]);
        #endregion

        Assert.Equal(["Cover", "Contents", "Chapter", "Cover"], document.Pages.Select(page => page.ExtractText()));
    }

    [Fact]
    public void Example_DisplayCoordinates()
    {
        var document = new PdfDocument();
        var page = document.Pages.Add(PdfSize.A4);
        page.Rotation = 90;

        #region Pdf_DisplayCoordinates
        // Draw a stamp at the top-left corner of the page as it is displayed, whatever its rotation and crop box
        var size = page.DisplaySize;
        page.CreateContentBuilder()
            .Transform(page.DisplayToUserSpace)
            .DrawText("DRAFT", PdfFont.GetStandardFont(PdfStandardFont.HelveticaBold), 24, 20, size.Height - 40);
        #endregion

        Assert.Equal(PdfSize.A4.Height, size.Width, 6);
        Assert.Equal("DRAFT", PdfDocument.Open(document.ToByteArray()).Pages[0].ExtractText());
    }

    [Fact]
    public void Example_PageLabels()
    {
        var document = new PdfDocument();
        for (var i = 0; i < 8; i++)
        {
            document.Pages.Add(PdfSize.A5);
        }

        #region Pdf_PageLabels
        // i, ii, iii for the front matter, then 1, 2, 3... and A-1, A-2 for the appendix
        document.PageLabels.Set(0, new PdfPageLabel(PdfPageLabelStyle.LowercaseRoman));
        document.PageLabels.Set(3, new PdfPageLabel(PdfPageLabelStyle.Decimal));
        document.PageLabels.Set(6, new PdfPageLabel(PdfPageLabelStyle.Decimal, prefix: "A-"));
        #endregion

        var read = PdfDocument.Open(document.ToByteArray());
        Assert.Equal(["i", "ii", "iii", "1", "2", "3", "A-1", "A-2"], read.Pages.Select(page => page.Label));
        Assert.Equal([0, 3, 6], read.PageLabels.Select(range => range.Key));
    }

    [Fact]
    public void PageLabelsOfAFileAreRead()
    {
        // A number tree of two leaves (7.9.7), the styles of table 161, a start number, a range without style
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R /PageLabels 10 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R 4 0 R 5 0 R 6 0 R 7 0 R 8 0 R] /Count 6 /MediaBox [0 0 100 100] >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R >>").Add(4, "<< /Type /Page /Parent 2 0 R >>").Add(5, "<< /Type /Page /Parent 2 0 R >>")
            .Add(6, "<< /Type /Page /Parent 2 0 R >>").Add(7, "<< /Type /Page /Parent 2 0 R >>").Add(8, "<< /Type /Page /Parent 2 0 R >>")
            .Add(10, "<< /Kids [11 0 R 12 0 R] >>")
            .Add(11, "<< /Limits [0 2] /Nums [0 << /S /R /St 4 >> 2 << /P (Cover) >>] >>")
            .Add(12, "<< /Limits [3 5] /Nums [3 << /S /a /St 26 >> 5 << /S /D /P (p.) /St 10 >>] >>");
        var document = PdfDocument.Open(file.ToArray());

        Assert.Equal(["IV", "V", "Cover", "z", "aa", "p.10"], document.Pages.Select(page => page.Label));
        Assert.Equal(new PdfPageLabel(PdfPageLabelStyle.LowercaseLetters, startNumber: 26), document.PageLabels.First(range => range.Key == 3).Value);

        // A change rewrites the tree as one node
        Assert.True(document.PageLabels.Remove(2));
        Assert.False(document.PageLabels.Remove(1));
        var read = PdfDocument.Open(document.ToByteArray());
        Assert.Equal(["IV", "V", "VI", "z", "aa", "p.10"], read.Pages.Select(page => page.Label));
        read.PageLabels.Clear();
        Assert.Null(read.Pages[0].Label);
        Assert.False(read.Catalog.ContainsKey(PdfName.Create("PageLabels")));
    }

    [Theory]
    [InlineData(PdfPageLabelStyle.UppercaseRoman, 1994, "MCMXCIV")]
    [InlineData(PdfPageLabelStyle.LowercaseRoman, 49, "xlix")]
    [InlineData(PdfPageLabelStyle.UppercaseLetters, 1, "A")]
    [InlineData(PdfPageLabelStyle.UppercaseLetters, 27, "AA")]
    [InlineData(PdfPageLabelStyle.LowercaseLetters, 53, "aaa")]
    [InlineData(PdfPageLabelStyle.LowercaseLetters, 52, "zz")]
    [InlineData(PdfPageLabelStyle.None, 5, "")]
    public void PageLabelStyles(PdfPageLabelStyle style, int number, string expected)
    {
        Assert.Equal(expected, new PdfPageLabel(style, startNumber: number).GetLabel(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PdfPageLabel(style, startNumber: 0));
    }

    [Fact]
    public void LongPageLabelsAreNotTruncated()
    {
        Assert.Equal(new string('A', 1001), new PdfPageLabel(PdfPageLabelStyle.UppercaseLetters, startNumber: 26_001).GetLabel(0));
        Assert.Equal(new string('z', 100_000), new PdfPageLabel(PdfPageLabelStyle.LowercaseLetters, startNumber: 2_600_000).GetLabel(0));
        Assert.Throws<PdfResourceLimitException>(() => new PdfPageLabel(PdfPageLabelStyle.UppercaseLetters, startNumber: 2_600_000).GetLabel(1));
        Assert.Throws<PdfResourceLimitException>(() => new PdfPageLabel(PdfPageLabelStyle.LowercaseLetters, startNumber: int.MaxValue).GetLabel(int.MaxValue));
        Assert.Equal(new string('m', 99_000) + "xlix", new PdfPageLabel(PdfPageLabelStyle.LowercaseRoman, startNumber: 99_000_049).GetLabel(0));
        Assert.Throws<PdfResourceLimitException>(() => new PdfPageLabel(PdfPageLabelStyle.LowercaseRoman, startNumber: 100_000_000).GetLabel(0));
        Assert.Throws<PdfResourceLimitException>(() => new PdfPageLabel(PdfPageLabelStyle.UppercaseRoman, startNumber: int.MaxValue).GetLabel(int.MaxValue));
    }

    [Fact]
    public void PageLabelsFollowTheChangesOfTheirObjects()
    {
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R /PageLabels 10 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] >>")
            .Add(10, "<< /Kids [11 0 R] >>")
            .Add(11, "<< /Nums [0 12 0 R] >>")
            .Add(12, "<< /S /D >>");
        var document = PdfDocument.Open(file.ToArray());
        var page = document.Pages[0];
        Assert.Equal("1", page.Label);

        PdfDictionary GetObject(int number) => Assert.IsType<PdfDictionary>(document.Objects.TryGetReference(number, out var reference) ? reference.Resolve() : PdfNull.Instance);

        GetObject(12)[PdfName.Create("P")] = PdfString.FromText("P-");
        Assert.Equal("P-1", page.Label);

        GetObject(11).Get<PdfArray>(PdfName.Create("Nums"))![1] = new PdfDictionary { [PdfNames.S] = PdfName.Create("R") };
        Assert.Equal("I", page.Label);

        Assert.True(document.Objects.TryGetReference(11, out var node));
        document.Objects.Set(node, new PdfDictionary { [PdfName.Create("Nums")] = new PdfArray(PdfInteger.Get(0), new PdfDictionary { [PdfNames.S] = PdfName.Create("a") }) });
        Assert.Equal("a", page.Label);

        document.Objects.Remove(node);
        Assert.Null(page.Label);

        GetObject(10).Get<PdfArray>(PdfNames.Kids)!.Add(new PdfDictionary { [PdfName.Create("Nums")] = new PdfArray(PdfInteger.Get(0), new PdfDictionary { [PdfName.Create("P")] = PdfString.FromText("X") }) });
        Assert.Equal("X", page.Label);

        document.PageLabels.Set(0, new PdfPageLabel(PdfPageLabelStyle.Decimal, startNumber: 5));
        Assert.Equal("5", page.Label);
        foreach (var range in document.PageLabels)
        {
            document.PageLabels.Remove(range.Key);
        }

        Assert.Null(page.Label);
        document.Catalog[PdfName.Create("PageLabels")] = new PdfDictionary { [PdfName.Create("Nums")] = new PdfArray(PdfInteger.Get(1), new PdfDictionary { [PdfNames.S] = PdfName.Create("R") }) };
        Assert.Equal("1", page.Label);
        Assert.Equal("I", document.PageLabels.GetLabel(1));
        document.PageLabels.Clear();
        Assert.Null(page.Label);
    }

    [Fact]
    public void TheIndexesOfThePagesFollowTheirChanges()
    {
        var document = new PdfDocument();
        var expected = new List<PdfPage>();
        for (var i = 0; i < 5; i++)
        {
            expected.Add(document.Pages.Add(PdfSize.A4));
            AssertIndexes();
        }

        expected.Insert(2, document.Pages.Insert(2, PdfSize.A4));
        AssertIndexes();

        var moved = expected[0];
        document.Pages.Move(0, 4);
        expected.RemoveAt(0);
        expected.Insert(4, moved);
        AssertIndexes();

        foreach (var index in new[] { 1, 4, 0 })
        {
            var removed = expected[index];
            document.Pages.RemoveAt(index);
            expected.RemoveAt(index);
            Assert.Equal(-1, document.Pages.IndexOf(removed));
            AssertIndexes();
            Assert.Equal(-1, document.Pages.IndexOf(removed));
            Assert.Null(removed.Label);
        }

        var read = PdfDocument.Open(document.ToByteArray());
        Assert.Equal([0, 1, 2], read.Pages.Select(read.Pages.IndexOf));
        Assert.Equal(-1, document.Pages.IndexOf(read.Pages[0]));

        void AssertIndexes() => Assert.Equal(Enumerable.Range(0, expected.Count), expected.Select(document.Pages.IndexOf));
    }

    [Fact]
    public void TheLabelsOfThePagesReadTheRangesOnce()
    {
        const int PageCount = 2000;
        var document = new PdfDocument();
        var nums = new PdfArray();
        for (var i = 0; i < PageCount; i++)
        {
            document.Pages.Add(PdfSize.A4);
            nums.Add(PdfInteger.Get(i));
            nums.Add(new PdfDictionary { [PdfName.Create("P")] = PdfString.FromText("L"), [PdfNames.S] = PdfName.Create("D"), [PdfName.Create("St")] = PdfInteger.Get(i + 1) });
        }

        document.Catalog[PdfName.Create("PageLabels")] = new PdfDictionary { [PdfName.Create("Nums")] = nums };

        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var count = document.Pages.Count(page => page.Label is ['L', ..]);
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;

        // Reading the ranges for each page allocates more than 400 MB. The other tests can make them be read again a few times
        Assert.Equal(PageCount, count);
        Assert.True(allocated < 100 * 1024 * 1024, allocated.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal("L2000", document.PageLabels.GetLabel(PageCount - 1));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    public void Example_StampAPageOnOtherPages(int rotation)
    {
        var letterhead = new PdfDocument();
        var source = letterhead.Pages.Add(new PdfSize(200, 100));
        source.CropBox = new PdfRectangle(50, 0, 150, 100);
        source.Rotation = rotation;
        source.CreateContentBuilder().SetFillRgb(1, 0, 0).Rectangle(50, 0, 20, 20).Fill();
        var document = new PdfDocument();
        document.Pages.Add(new PdfSize(200, 200));
        document.Pages.Add(new PdfSize(200, 200));
        var sourcePage = letterhead.Pages[0];

        #region Pdf_StampPage
        // The page of another document becomes a form: painted on each page, under or over their content
        var form = document.CreateFormFromPage(sourcePage);
        foreach (var page in document.Pages)
        {
            page.CreateContentBuilder().DrawForm(form);
        }
        #endregion

        Assert.Equal(sourcePage.VisibleBox, form.BoundingBox);
        var read = PdfDocument.Open(document.ToByteArray());
        foreach (var page in read.Pages)
        {
            // The lower-left corner of the source, at the origin; turned clockwise to the top-left corner of the display when the page is rotated
            using var image = page.Render(new PdfRenderOptions { UseSystemFonts = false });
            if (rotation == 0)
            {
                AssertColor(Pixel(image, 5, 5), 255, 0, 0);
            }
            else
            {
                AssertColor(Pixel(image, 5, 95), 255, 0, 0);
                Assert.Equal(new PdfSize(100, 100), sourcePage.DisplaySize);
            }

            AssertColor(Pixel(image, 150, 150), 255, 255, 255);
        }

        Assert.Equal(read.Pages[0].Resources!.Get<PdfDictionary>(PdfNames.XObject)!.First().Value, read.Pages[1].Resources!.Get<PdfDictionary>(PdfNames.XObject)!.First().Value);
    }

    [Fact]
    public void Example_ExtractImages()
    {
        using var pixels = Image.ImportPixelData<Rgba32>([new Rgba32(255, 0, 0, 255), new Rgba32(0, 0, 255, 128)], 2, 1);
        var pdfImage = PdfImage.FromImage(pixels);
        var document = new PdfDocument();
        var builder = document.Pages.Add(PdfSize.A5).CreateContentBuilder().DrawImage(pdfImage, 10, 20, 100, 50);
        var logo = document.CreateForm(new PdfRectangle(0, 0, 10, 10));
        logo.CreateContentBuilder().DrawImage(pdfImage, 0, 0, 10, 10);
        builder.Translate(200, 300).DrawForm(logo);

        // An inline image: one gray sample, in hexadecimal, painted in a 5 x 5 square
        builder.AppendRawContent("q 5 0 0 5 300 300 cm BI /W 1 /H 1 /BPC 8 /CS /G /F /AHx ID 80> EI Q"u8);
        var page = PdfDocument.Open(document.ToByteArray()).Pages[0];

        #region Pdf_ExtractImages
        foreach (var image in page.GetImages())
        {
            // Where the image is on the page, and its pixels, with its color space and its soft mask applied
            var bounds = image.Bounds;
            using var decoded = image.Decode();
        }
        #endregion

        var images = page.GetImages();
        Assert.HasCount(3, images);
        Assert.Equal(new PdfRectangle(10, 20, 110, 70), images[0].Bounds);
        Assert.Equal(new PdfRectangle(200, 300, 210, 310), images[1].Bounds);
        Assert.Equal(images[0].Reference, images[1].Reference);
        Assert.False(images[0].IsInline);
        Assert.Equal("Im1", images[0].Name);
        Assert.Equal(2, images[0].Width);
        Assert.Equal(PdfNames.DeviceRGB, images[0].ColorSpace);
        Assert.NotNull(images[0].SoftMask);
        using (var decoded = images[0].Decode()!)
        {
            Assert.Equal(new Rgba32(255, 0, 0, 255), decoded.Frames[0][0, 0]);
            Assert.Equal(new Rgba32(0, 0, 255, 128), decoded.Frames[0][1, 0]);
        }

        var inline = images[2];
        Assert.True(inline.IsInline);
        Assert.Null(inline.Reference);
        Assert.Equal(new PdfRectangle(500, 600, 505, 605), inline.Bounds); // after the translation of the form
        Assert.Equal(PdfNames.DeviceGray, inline.ColorSpace);
        Assert.Equal(8, inline.BitsPerComponent);
        using var inlineImage = inline.Decode()!;
        Assert.Equal(128, inlineImage.Frames[0][0, 0].R);
    }

    [Theory]
    [InlineData("10 0 0 20 5 6 cm /Im1 Do", 10, 0, 0, 20, 5, 6)]
    [InlineData("9 9 10 0 0 20 5 6 cm /Im1 Do", 10, 0, 0, 20, 5, 6)] // The last operands
    [InlineData("10 [1 2] /Name 20 5.5 (6) cm /Im1 Do", 10, 0, 0, 20, 5.5, 0)] // The operands that are not numbers are 0
    [InlineData("10 0 0 20 5 cm /Im1 Do", 1, 0, 0, 1, 0, 0)]
    [InlineData("1 [2 /Im2] << /A 1 >> /Im1 Do", 1, 0, 0, 1, 0, 0)]
    public void GetImages_ReadsTheLastOperands(string content, double a, double b, double c, double d, double e, double f)
    {
        var document = CreateRedactionDocument(content, "/XObject << /Im1 6 0 R >>", "<< /Subtype /Image /Width 1 /Height 1 /BitsPerComponent 8 /ColorSpace /DeviceGray /Length 1 >>\nstream\nx\nendstream");

        var image = Assert.Single(document.Pages[0].GetImages());

        Assert.Equal("Im1", image.Name);
        Assert.Equal(new PdfMatrix(a, b, c, d, e, f), image.Matrix);
    }

    [Theory]
    [InlineData("/Im1 [1 2] Do")]
    [InlineData("/Im1 (text) Do")]
    [InlineData("Do")]
    [InlineData("5 BI /W 1 /H 1 /BPC 8 /CS /G ID x EI")]
    public void GetImages_IgnoresTheOperatorsWithOtherOperands(string content)
    {
        const string InlineImage = "BI /W 1 /H 1 /BPC 8 /CS /G ID y EI";
        var document = CreateRedactionDocument(content + " " + InlineImage, "/XObject << /Im1 6 0 R >>", "<< /Subtype /Image /Width 1 /Height 1 /BitsPerComponent 8 /ColorSpace /DeviceGray /Length 1 >>\nstream\nx\nendstream");

        var image = Assert.Single(document.Pages[0].GetImages());

        Assert.True(image.IsInline);
        Assert.Equal("y"u8.ToArray(), image.EncodedData.ToArray());
    }

    [Fact]
    public void GetImages_KeepsTheKeysOfAnInlineImageWithANullCharacter()
    {
        // #00 is a null character, which a name read from a file can have, but not a name created from a string (fuzz regression)
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A5).CreateContentBuilder().AppendRawContent("q 5 0 0 5 300 300 cm BI /W 1 /H 1 /BPC 8 /CS /G /A#00b 1 /F /AHx ID 80> EI Q"u8);

        var image = Assert.Single(PdfDocument.Open(document.ToByteArray()).Pages[0].GetImages());
        Assert.Equal(1, image.Width);
        Assert.Contains(image.Dictionary, entry => entry.Key.Value == "A\0b");
    }

    [Fact]
    public void Example_Underlay()
    {
        var document = new PdfDocument();
        var page = document.Pages.Add(new PdfSize(200, 200));
        page.CreateContentBuilder().Scale(2, 2).SetFillRgb(1, 0, 0).Rectangle(0, 0, 50, 50).Fill();

        #region Pdf_Underlay
        // A background: the content of the page is painted over it
        page.CreateContentBuilder(PdfContentPlacement.Under)
            .SetFillRgb(0.9, 0.9, 1)
            .Rectangle(page.MediaBox)
            .Fill()
            .Complete();
        #endregion

        using var image = PdfDocument.Open(document.ToByteArray()).Pages[0].Render(new PdfRenderOptions { UseSystemFonts = false, Dpi = 72 });
        AssertColor(Pixel(image, 50, 50), 255, 0, 0);
        AssertColor(Pixel(image, 150, 150), 230, 230, 255);
    }

    [Fact]
    public void CreateContentBuilder_UnderlaysDoNotChangeTheGraphicsStateOfThePage()
    {
        var document = CreateRedactionDocument("1 0 0 rg 0 0 100 100 re f");
        var page = document.Pages[0];

        // The first underlay is painted over the second one, and both under the page; the overlay is painted over all
        page.CreateContentBuilder(PdfContentPlacement.Under).Scale(3, 3).SetFillRgb(0, 1, 0).Rectangle(0, 0, 50, 50).Fill().Complete();
        page.CreateContentBuilder(PdfContentPlacement.Under).SetFillRgb(0, 0, 1).Rectangle(0, 0, 200, 200).Fill().Complete();
        page.CreateContentBuilder().SetFillGray(0).Rectangle(180, 180, 20, 20).Fill().Complete();

        using var image = PdfDocument.Open(document.ToByteArray()).Pages[0].Render(new PdfRenderOptions { UseSystemFonts = false, Dpi = 72 });
        AssertColor(Pixel(image, 50, 50), 255, 0, 0);
        AssertColor(Pixel(image, 120, 120), 0, 255, 0);
        AssertColor(Pixel(image, 170, 170), 0, 0, 255);
        AssertColor(Pixel(image, 190, 190), 0, 0, 0);
    }

    [Fact]
    public void CreateContentBuilder_RejectsAnUnknownPlacement()
    {
        var page = new PdfDocument().Pages.Add(PdfSize.A4);

        Assert.Throws<ArgumentOutOfRangeException>("placement", () => page.CreateContentBuilder((PdfContentPlacement)2));
    }

    [Fact]
    public void Example_Watermark()
    {
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4);
        document.Pages.Add(new PdfSize(500, 500));

        #region Pdf_Watermark
        // On every page, along its diagonal; the text is drawn once and painted by each page
        document.AddWatermark("DRAFT", new PdfWatermarkOptions { Opacity = 0.2 });
        #endregion

        var read = PdfDocument.Open(document.ToByteArray());
        foreach (var page in read.Pages)
        {
            var size = page.DisplaySize;
            var line = Assert.Single(page.ExtractTextLayout().Lines);
            Assert.Equal("DRAFT", line.Text);
            Assert.Equal(Math.Atan2(size.Height, size.Width) * 180 / Math.PI, line.Glyphs[0].Angle, 0.01);
            // Centered on its capital letters: the box of the line, with the ascent and the descent, is a little off center
            Assert.Equal(size.Width / 2, (line.Bounds.Left + line.Bounds.Right) / 2, 20.0);
            Assert.Equal(size.Height / 2, (line.Bounds.Bottom + line.Bounds.Top) / 2, 20.0);
            Assert.True(line.Bounds.Left >= 0 && line.Bounds.Right <= size.Width && line.Bounds.Bottom >= 0 && line.Bounds.Top <= size.Height);
            Assert.Contains("/Artifact", Encoding.Latin1.GetString(page.GetContentData()));
        }

        Assert.Equal(read.Pages[0].Resources!.Get<PdfDictionary>(PdfNames.XObject)!.First().Value, read.Pages[1].Resources!.Get<PdfDictionary>(PdfNames.XObject)!.First().Value);
    }

    [Fact]
    public void AddWatermark_FollowsTheRotationOfThePage()
    {
        var document = new PdfDocument();
        var page = document.Pages.Add(new PdfSize(200, 400));
        page.Rotation = 90;

        page.AddWatermark("TOP SECRET", new PdfWatermarkOptions { Rotation = 0, FontSize = 20, Placement = PdfContentPlacement.Under });

        // Horizontal on the display: turned by 90 degrees in user space, centered on the page
        var glyph = PdfDocument.Open(document.ToByteArray()).Pages[0].ExtractTextLayout().Lines[0].Glyphs[0];
        Assert.Equal(90, glyph.Angle, 0.01);
        Assert.Equal(20, glyph.FontSize, 0.01);
    }

    [Fact]
    public void Example_WatermarkInACorner()
    {
        using var directory = TemporaryDirectory.Create();
        var input = directory / "card.pdf";
        var output = directory / "confidential.pdf";
        PdfDocumentTests.CreateCard(input);

        WatermarkInACorner(input, output);

        // The card is 300 x 180. The box of the text ends at the margin: its advance on the right, the descender of
        // Helvetica Bold (AFM: -207) at the bottom
        var line = Assert.Single(PdfDocument.Open(output).Pages[0].ExtractTextLayout().Lines, line => line.Text == "CONFIDENTIAL");
        Assert.Equal(0, line.Glyphs[0].Angle, 0.01);
        Assert.Equal(300 - 12, line.Glyphs[^1].End.X, 0.01);
        Assert.Equal(12 + (0.207 * 14), line.Glyphs[0].Origin.Y, 0.01);
    }

#pragma warning disable xUnit1013 // An example of the documentation, called by DocumentationImageTests
    #region Pdf_WatermarkInACorner
    public static void WatermarkInACorner(string inputPath, string outputPath)
    {
        var document = PdfDocument.Open(inputPath);

        // Horizontal, in the lower-right corner of every page, 12 points from its edges
        document.AddWatermark("CONFIDENTIAL", new PdfWatermarkOptions
        {
            Position = PdfWatermarkPosition.BottomRight,
            Margin = 12,
            FontSize = 14,
        });

        document.Save(outputPath);
    }
    #endregion
#pragma warning restore xUnit1013

    [Fact]
    public void AddWatermark_AnchorsTheTextOnTheDisplayOfARotatedPage()
    {
        var document = new PdfDocument();
        var page = document.Pages.Add(new PdfSize(200, 400));
        page.Rotation = 90;

        page.AddWatermark("COPY", new PdfWatermarkOptions { Position = PdfWatermarkPosition.BottomLeft, Margin = 20, FontSize = 20 });

        // The page is displayed turned by 90 degrees clockwise: the lower-left corner of the display is the lower-right
        // corner of the user space, and the text goes up from it. The baseline is above the descender of Helvetica Bold
        // (AFM: -207), at the margin
        var line = Assert.Single(PdfDocument.Open(document.ToByteArray()).Pages[0].ExtractTextLayout().Lines);
        Assert.Equal("COPY", line.Text);
        Assert.Equal(90, line.Glyphs[0].Angle, 0.01);
        Assert.Equal(200 - 20 - (0.207 * 20), line.Glyphs[0].Origin.X, 0.01);
        Assert.Equal(20, line.Glyphs[0].Origin.Y, 0.01);
    }

    [Theory]
    [InlineData(1, 2, new[] { false, true, true, false })]
    [InlineData(2, 100, new[] { false, false, true, true })]
    [InlineData(0, null, new[] { true, true, true, true })]
    [InlineData(5, null, new[] { false, false, false, false })]
    public void AddWatermark_PaintsThePagesOfTheRange(int first, int? last, bool[] expected)
    {
        var document = new PdfDocument();
        for (var i = 0; i < 4; i++)
        {
            document.Pages.Add(PdfSize.A5);
        }

        document.AddWatermark("DRAFT", new PdfWatermarkOptions { FirstPageIndex = first, LastPageIndex = last });

        // The pages of the range paint the same form; the others are not changed
        var read = PdfDocument.Open(document.ToByteArray());
        var forms = read.Pages.Select(page => page.Resources?.Get<PdfDictionary>(PdfNames.XObject)?.Select(entry => entry.Value).SingleOrDefault()).ToArray();
        Assert.Equal(expected, forms.Select(form => form is not null));
        Assert.HasCountLessThanOrEqual(1, forms.Where(form => form is not null).Distinct());
        for (var i = 0; i < expected.Length; i++)
        {
            Assert.Equal(expected[i], read.Pages[i].GetContentData().Length > 0);
        }
    }

    [Fact]
    public void Example_TiledWatermark()
    {
        using var directory = TemporaryDirectory.Create();
        var input = directory / "blank.pdf";
        var output = directory / "confidential.pdf";
        var document = new PdfDocument();
        document.Pages.Add(new PdfSize(300, 200));
        document.Pages.Add(new PdfSize(300, 200));
        document.Save(input);

        TiledWatermark(input, output);

        var read = PdfDocument.Open(output);
        var patterns = read.Pages.Select(page => Assert.Single(page.Resources!.Get<PdfDictionary>(PdfName.Create("Pattern"))!).Value).ToArray();
        Assert.Equal(patterns[0], patterns[1]); // the pages of the same size share the pattern
        Assert.Contains("/Artifact", Encoding.Latin1.GetString(read.Pages[0].GetContentData()));

        using var image = read.Pages[0].Render(new PdfRenderOptions { Dpi = 72, UseSystemFonts = false });
        foreach (var (x, y) in new[] { (0, 0), (250, 0), (0, 150), (250, 150) })
        {
            Assert.True(HasTintedPixel(image, x, y, 50, 50), $"No text in the corner at ({x}, {y})");
        }

        static bool HasTintedPixel(Image<Rgba32> image, int left, int bottom, int width, int height)
        {
            for (var x = left; x < left + width; x++)
            {
                for (var y = bottom; y < bottom + height; y++)
                {
                    if (Pixel(image, x, y).R < 245)
                        return true;
                }
            }

            return false;
        }
    }

#pragma warning disable xUnit1013 // An example of the documentation, called by DocumentationImageTests
    #region Pdf_TiledWatermark
    public static void TiledWatermark(string inputPath, string outputPath)
    {
        var document = PdfDocument.Open(inputPath);

        // Repeated over the whole page, along its diagonal, the rows offset by half a copy
        document.AddWatermark("CONFIDENTIAL", new PdfWatermarkOptions
        {
            IsTiled = true,
            FontSize = 18,
            TileSpacing = 12,
        });

        document.Save(outputPath);
    }
    #endregion
#pragma warning restore xUnit1013

    [Fact]
    public void AddWatermark_TilesTheTextOnARotatedPage()
    {
        var document = new PdfDocument();
        var page = document.Pages.Add(new PdfSize(200, 300));
        page.Rotation = 90;

        page.AddWatermark("DRAFT", new PdfWatermarkOptions { IsTiled = true, Rotation = 0, Opacity = 1, Color = PdfColor.Black });

        // The rows are horizontal on the display, which is 300 x 200: some lines of pixels are between two rows of text,
        // and every corner has text
        using var image = PdfDocument.Open(document.ToByteArray()).Pages[0].Render(new PdfRenderOptions { Dpi = 72, UseSystemFonts = false });
        Assert.Equal(300, image.Width);
        Assert.Equal(200, image.Height);
        Assert.Contains(Enumerable.Range(0, 200), y => Enumerable.Range(0, 300).All(x => Pixel(image, x, y).R > 250));
        foreach (var (x, y) in new[] { (0, 0), (270, 0), (0, 170), (270, 170) })
        {
            Assert.Contains(Enumerable.Range(x, 30), i => Enumerable.Range(y, 30).Any(j => Pixel(image, i, j).R < 128));
        }
    }

    [Fact]
    public void WatermarkOptions_RejectInvalidValues()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new PdfWatermarkOptions { Margin = -1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new PdfWatermarkOptions { Margin = double.NaN });
        Assert.Throws<ArgumentOutOfRangeException>(() => new PdfWatermarkOptions { FirstPageIndex = -1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new PdfWatermarkOptions { LastPageIndex = -1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new PdfWatermarkOptions { TileSpacing = -1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new PdfWatermarkOptions { TileSpacing = double.PositiveInfinity });
        Assert.Throws<ArgumentOutOfRangeException>(() => new PdfWatermarkOptions { Position = (PdfWatermarkPosition)9 });

        var page = new PdfDocument().Pages.Add(PdfSize.A4);
        Assert.Throws<ArgumentOutOfRangeException>(() => page.AddWatermark("DRAFT", new PdfWatermarkOptions { Rotation = double.NaN }));
        Assert.Null(page.Resources?.Get<PdfDictionary>(PdfNames.XObject));
    }

    [Theory]
    [InlineData(-0.1)]
    [InlineData(1.5)]
    [InlineData(double.NaN)]
    public void AddWatermark_RejectsAnInvalidOpacity(double opacity)
    {
        var page = new PdfDocument().Pages.Add(PdfSize.A4);

        Assert.Throws<ArgumentOutOfRangeException>(() => page.AddWatermark("DRAFT", new PdfWatermarkOptions { Opacity = opacity }));
        Assert.Throws<ArgumentException>(() => page.AddWatermark(""));
    }

    /// <summary>A one-page document of 200 x 200 points with Helvetica as /F1, the content, and other objects from 6.</summary>
    [Fact]
    public void RemovingAPageKeepsThePageThatIsAWidgetOfIt()
    {
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [] >> >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R 4 0 R 5 0 R] /Count 3 /MediaBox [0 0 100 100] >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /Annots [4 0 R] >>")
            .Add(4, "<< /Type /Page /Subtype /Widget /Parent 2 0 R >>")
            .Add(5, "<< /Type /Page /Parent 2 0 R >>")
            .ToArray();
        var document = PdfDocument.Open(file);

        document.Pages.RemoveAt(0);

        Assert.Equal(2, document.Pages.Count);
        Assert.Equal(2, PdfDocument.Open(document.ToByteArray()).Pages.Count);
    }

    private static PdfDocument CreateRedactionDocument(string content, string resources = "", params string[] objects)
    {
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Resources << /Font << /F1 4 0 R >> " + resources + " >> /Contents 5 0 R >>")
            .Add(4, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>")
            .Add(5, HandWrittenPdf.Stream(content));
        for (var i = 0; i < objects.Length; i++)
        {
            file.Add(6 + i, objects[i]);
        }

        return PdfDocument.Open(file.ToArray());
    }

    private static PdfTextGlyph FindGlyph(PdfPage page, string text) => page.ExtractTextLayout().Lines.SelectMany(line => line.Glyphs).First(glyph => glyph.Text == text);

    [Fact]
    public void Example_Redact()
    {
        #region Pdf_Redact
        var document = new PdfDocument();
        var font = PdfFont.GetStandardFont(PdfStandardFont.Helvetica);
        var page = document.Pages.Add(PdfSize.A4);
        page.CreateContentBuilder()
            .DrawText("Name: John Smith", font, 12, 72, 720);

        // Removes the content under the rectangle and paints it black; the document can then only be saved as a whole
        var result = page.Redact([new PdfRectangle(108, 715, 200, 732)]);
        var redacted = PdfDocument.Open(document.ToByteArray());

        Assert.Equal("Name:", redacted.Pages[0].ExtractText().Trim());
        #endregion

        Assert.Equal(11, result.RemovedGlyphCount);
    }

    [Fact]
    public void Example_RedactWords()
    {
        var document = new PdfDocument();
        var page = document.Pages.Add(PdfSize.A4);
        page.CreateContentBuilder().DrawText("Card number: 4111 1111 1111 1111", PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 12, 72, 720);

        #region Pdf_RedactWords
        // The boxes of the words to remove, found in the text of the page
        var areas = page.ExtractTextLayout().Lines
            .SelectMany(line => line.Words)
            .Where(word => word.Text.All(char.IsAsciiDigit))
            .Select(word => word.Bounds);
        page.Redact(areas);
        #endregion

        Assert.Equal("Card number:", PdfDocument.Open(document.ToByteArray()).Pages[0].ExtractText().Trim());
    }

    [Fact]
    public void Example_RedactText()
    {
        var document = new PdfDocument();
        var font = PdfFont.GetStandardFont(PdfStandardFont.Helvetica);
        document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawText("Contact: John Smith, project lead", font, 12, 72, 720);
        document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawText("Approved by JOHN SMITH", font, 12, 72, 720);

        #region Pdf_RedactText
        // Removes every occurrence of the name from the pages, whatever its case
        var result = document.RedactText("John Smith", new PdfTextSearchOptions { IgnoreCase = true });
        var redacted = PdfDocument.Open(document.ToByteArray());

        Assert.Equal(2, result.MatchCount);
        Assert.Equal("Contact: , project lead", redacted.Pages[0].ExtractText());
        #endregion

        Assert.Equal([0, 1], result.PageResults.Keys.Order());
        Assert.Equal(20, result.RemovedGlyphCount);
        Assert.Equal("Approved by", redacted.Pages[1].ExtractText().Trim());
        Assert.Empty(redacted.FindText("smith", new PdfTextSearchOptions { IgnoreCase = true }));
    }

    [Fact]
    public void Example_RedactTextGroup()
    {
        var document = new PdfDocument();
        var font = PdfFont.GetStandardFont(PdfStandardFont.Helvetica);
        document.Pages.Add(PdfSize.A4).CreateContentBuilder()
            .DrawText("Phone: 555-1234", font, 12, 72, 720)
            .DrawText("Fax: 555-9876", font, 12, 72, 700);

        #region Pdf_RedactTextGroup
        // Removes the numbers and keeps the labels: the redaction takes the groups of the matches
        var pattern = new Regex(@"(?:Phone|Fax): (?<number>[0-9-]+)", RegexOptions.None, TimeSpan.FromSeconds(1));
        var numbers = document.FindText(pattern).Select(match => match.GetGroup("number")!).ToList();
        document.RedactText(numbers);
        #endregion

        Assert.Equal("Phone:\nFax:", PdfDocument.Open(document.ToByteArray()).Pages[0].ExtractText().Replace(" \n", "\n", StringComparison.Ordinal).Trim());
    }

    [Fact]
    public void RedactText_KeepsTheNeighborGlyphs()
    {
        var document = new PdfDocument();
        var font = PdfFont.GetStandardFont(PdfStandardFont.Helvetica);
        var page = document.Pages.Add(PdfSize.A4);

        // The boxes of the glyphs of the lines touch: the font is 12 points high, as the lines
        page.CreateContentBuilder()
            .DrawText("abcdef top", font, 12, 72, 720)
            .DrawText("abcdef bottom", font, 12, 72, 708);

        var result = page.RedactText(page.FindText("cd").Take(1), new PdfRedactionOptions { FillColor = null });

        Assert.Equal(1, result.MatchCount);
        Assert.Equal(2, result.RemovedGlyphCount);
        Assert.Equal(["c", "d"], result.Matches[0].Glyphs.Select(glyph => glyph.Text));
        var text = PdfDocument.Open(document.ToByteArray()).Pages[0].ExtractText();
        Assert.Equal("ab ef top\nabcdef bottom", text);
    }

    [Theory]
    [InlineData("\\255")]
    [InlineData(" ")]
    [InlineData("\\240")]
    [InlineData(" \\255 ")]
    public void RedactText_TheBlankGlyphsNextToAMatchDoNotLimitTheArea(string blank)
    {
        // A soft hyphen (255) and a no-break space (240) show nothing: the glyph after the blank ones stays
        var document = CreateRedactionDocument("BT /F1 10 Tf 10 100 Td (ab" + blank + "cd) Tj ET");
        var page = document.Pages[0];
        var d = FindGlyph(page, "d").Origin;

        var result = page.RedactText("ab", redactionOptions: new PdfRedactionOptions { FillColor = null });

        Assert.Equal(1, result.MatchCount);
        Assert.Equal(2, result.RemovedGlyphCount);
        var read = PdfDocument.Open(document.ToByteArray()).Pages[0];
        Assert.DoesNotContain("a", read.ExtractText());
        Assert.DoesNotContain("b", read.ExtractText());
        Assert.EndsWith("cd", read.ExtractText());
        Assert.Equal(d.X, FindGlyph(read, "d").Origin.X, 0.001);
    }

    [Fact]
    public void RedactText_ASpanOfTwoLines()
    {
        var document = new PdfDocument();
        var font = PdfFont.GetStandardFont(PdfStandardFont.TimesRoman);
        var page = document.Pages.Add(PdfSize.A4);
        page.CreateContentBuilder()
            .DrawText("Account owner: Jane", font, 12, 72, 720)
            .DrawText("Doe since 2020", font, 12, 72, 706);

        var result = page.RedactText("Jane Doe");

        Assert.Equal(1, result.MatchCount);
        Assert.HasCount(2, result.Matches[0].Bounds);
        Assert.Equal(7, result.RemovedGlyphCount);
        Assert.Equal("Account owner:\nsince 2020", PdfDocument.Open(document.ToByteArray()).Pages[0].ExtractText().Replace(" \n", "\n", StringComparison.Ordinal).TrimStart().Replace("\n ", "\n", StringComparison.Ordinal));
    }

    [Fact]
    public void RedactText_KeepsASmallerTextThatStartsAtTheSameOriginAndIsNotMatched()
    {
        var document = new PdfDocument();
        var page = document.Pages.Add(PdfSize.A4);

        // The layout joins the two texts in a line, "Annual reportAnnual report": the second word is not a whole word
        page.CreateContentBuilder()
            .DrawText("Annual report", PdfFont.GetStandardFont(PdfStandardFont.HelveticaBold), 20, 72, 720)
            .DrawText("Annual report", PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 11, 72, 720);
        var options = new PdfTextSearchOptions { WholeWord = true, ReadingOrder = PdfTextReadingOrder.Layout };

        var result = document.RedactText("Annual", options, new PdfRedactionOptions { FillColor = null });

        Assert.Equal(1, result.MatchCount);
        Assert.Equal(6, result.RemovedGlyphCount);
        var matched = result.Matches[0].Glyphs[0];
        var kept = PdfDocument.Open(document.ToByteArray()).Pages[0].ExtractTextLayout(new PdfTextExtractionOptions { ReadingOrder = PdfTextReadingOrder.Layout }).Lines.SelectMany(line => line.Glyphs).Where(glyph => glyph.Text == "A").ToList();
        var glyph = Assert.Single(kept);
        Assert.Equal(matched.Origin, glyph.Origin);
        Assert.True(glyph.Bounds.Height < matched.Bounds.Height);
    }

    [Theory]
    [InlineData(0, 90)]
    [InlineData(90, 0)]
    [InlineData(0, 30)]
    public void RedactText_RotatedText(int pageRotation, double textAngle)
    {
        var document = new PdfDocument();
        var page = document.Pages.Add(PdfSize.A4);
        page.Rotation = pageRotation;
        page.CreateContentBuilder()
            .SaveGraphicsState()
            .Translate(300, 300)
            .Rotate(textAngle)
            .DrawText("A rotated secret line", PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 20, 0, 0)
            .RestoreGraphicsState();

        var result = page.RedactText("secret", redactionOptions: new PdfRedactionOptions { FillColor = null });

        // The areas of rotated text are the boxes of its glyphs: they can reach the spaces around the match
        Assert.Equal(1, result.MatchCount);
        Assert.Equal(textAngle % 90 == 0 ? 6 : 8, result.RemovedGlyphCount);
        var read = PdfDocument.Open(document.ToByteArray()).Pages[0];
        Assert.Empty(read.FindText("secret"));
        Assert.Single(read.FindText("A rotated"));
        Assert.Single(read.FindText("line"));
    }

    [Theory]
    [InlineData("redact")]
    [InlineData("remove")]
    [InlineData("duplicate")]
    [InlineData("import")]
    [InlineData("linearize")]
    public void APageWithNullResourcesKeepsTheInheritedOnes(string change)
    {
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 /MediaBox [0 0 200 200] /Resources << /Font << /F1 5 0 R >> >> >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /Contents 6 0 R >>")
            .Add(4, "<< /Type /Page /Parent 2 0 R /Resources null /Contents 7 0 R >>")
            .Add(5, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>")
            .Add(6, HandWrittenPdf.Stream("BT /F1 10 Tf 10 10 Td (SECRET) Tj ET"))
            .Add(7, HandWrittenPdf.Stream("BT /F1 10 Tf 10 10 Td (Public) Tj ET"))
            .ToArray();
        var document = PdfDocument.Open(file);
        switch (change)
        {
            case "redact":
                Assert.Equal(1, document.RedactText("SECRET").MatchCount);
                break;
            case "remove":
                document.Pages.RemoveAt(0);
                break;
            case "duplicate":
                document.Pages.Duplicate(1);
                break;
            case "import":
                var target = new PdfDocument();
                target.Pages.Add(document.Pages[1]);
                document = target;
                break;
        }

        var read = PdfDocument.Open(document.ToByteArray(new PdfSaveOptions { Linearize = change == "linearize" }));

        Assert.Equal("Public", read.Pages[^1].ExtractText().Trim());
    }

    [Fact]
    public void RedactText_NoMatch()
    {
        var document = new PdfDocument();
        var page = document.Pages.Add(PdfSize.A4);
        page.CreateContentBuilder().DrawText("Nothing to hide", PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 12, 72, 720);
        var contents = page.Dictionary[PdfNames.Contents];

        var result = page.RedactText("secret");
        var documentResult = document.RedactText(new Regex("[0-9]", RegexOptions.None, TimeSpan.FromSeconds(1)));

        Assert.Equal(0, result.MatchCount);
        Assert.False(result.HasChanges);
        Assert.Empty(result.PageResults);
        Assert.Empty(result.FindRetainedResources());
        Assert.Equal(0, documentResult.MatchCount);
        Assert.Same(contents, page.Dictionary[PdfNames.Contents]);
        Assert.False(document.HasRedactions);
    }

    [Fact]
    public void RedactText_RejectsTheMatchesOfAnotherPage()
    {
        var document = new PdfDocument();
        var font = PdfFont.GetStandardFont(PdfStandardFont.Helvetica);
        document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawText("secret", font, 12, 72, 720);
        document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawText("secret", font, 12, 72, 720);
        var other = new PdfDocument();
        other.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawText("secret", font, 12, 72, 720);

        var matches = document.Pages[0].FindText("secret").ToList();

        Assert.Throws<ArgumentException>(() => document.Pages[1].RedactText(matches));
        Assert.Throws<ArgumentException>(() => other.RedactText(matches));
        Assert.Throws<ArgumentNullException>(() => document.RedactText((string)null!));
    }

    [Theory]
    [InlineData("Witness: secret", "14 TL T* (next) Tj")]
    [InlineData("Witness: secret", "0 -14 Td (next) Tj")]
    [InlineData("Witness: secret", "0 -14 TD (next) Tj")]
    [InlineData("Witness: secret", "14 TL (next) '")]
    [InlineData("Witness: secret", "14 TL 0 0 (next) \"")]
    [InlineData("Witness: secret", "1 0 0 1 10 86 Tm (next) Tj")]
    [InlineData("Witness: secret", "ET BT 10 86 Td (next) Tj")]
    [InlineData("secret", "0 -14 Td (next) Tj")]
    [InlineData("secret", "ET Q q BT /F1 10 Tf 10 86 Td (next) Tj")]
    [InlineData("secret", "ET Q q q Q BT /F1 10 Tf 10 86 Td (next) Tj")]
    public void RedactText_DoesNotWriteTheWidthOfTheTextRemovedAtTheEndOfALine(string text, string next)
    {
        var document = CreateRedactionDocument($"q BT /F1 10 Tf 10 100 Td ({text}) Tj {next} ET Q");

        document.Pages[0].RedactText("secret", redactionOptions: new PdfRedactionOptions { FillColor = null });

        var page = PdfDocument.Open(document.ToByteArray()).Pages[0];
        Assert.DoesNotMatch(@"-\d+(\.\d+)?\s*\]", Encoding.Latin1.GetString(page.GetContentData()));
        Assert.Equal(text.Replace("secret", "", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal) + "next", Regex.Replace(page.ExtractText(), @"\s", "", RegexOptions.None, TimeSpan.FromSeconds(1)));
        Assert.Equal(86, FindGlyph(page, "x").Bounds.Bottom + 2, tolerance: 1);
        Assert.Equal(21.12, FindGlyph(page, "x").Bounds.Left, tolerance: 0.01);
    }

    [Theory]
    [InlineData("(ab) Tj (secret) Tj (z) Tj")]
    [InlineData("(ab) Tj (sec) Tj [(re) 100 (t)] TJ (z) Tj")]
    [InlineData("(ab) Tj (secret) Tj 1 0 0 rg [-200] TJ (z) Tj")]
    [InlineData("(ab) Tj (secret) Tj /F1 20 Tf (z) Tj")]
    [InlineData("(absecretz) Tj")]
    [InlineData("(ab) Tj (secret) Tj ET (z) Tj BT /F1 10 Tf 10 100 Td")]
    [InlineData("(ab) Tj (secret) Tj q 50 50 Td Q (z) Tj")]
    [InlineData("0 Tr /F1 0 Tf 0 Tc (ab) Tj /F1 10 Tf (secret) Tj (z) Tj")]
    public void RedactText_KeepsTheTextOfTheSameLineInPlace(string content)
    {
        var document = CreateRedactionDocument("BT /F1 10 Tf 10 100 Td " + content + " 0 -20 Td (next) Tj ET");
        var expected = FindGlyph(document.Pages[0], "z").Bounds.Left;

        document.Pages[0].RedactText("secret");

        var page = PdfDocument.Open(document.ToByteArray()).Pages[0];
        Assert.DoesNotContain("s", page.ExtractText(), StringComparison.Ordinal);
        Assert.Equal(expected, FindGlyph(page, "z").Bounds.Left, tolerance: 0.01);
        Assert.Equal(10, FindGlyph(page, "n").Bounds.Left, tolerance: 0.01);
    }

    [Theory]
    [InlineData(14)]
    [InlineData(10)]
    [InlineData(8)]
    public void RedactText_ErasesTheImageUnderTheWholeMatch(int leading)
    {
        // The text layer of a scanned page: the visible words are in the image
        var document = CreateRedactionDocument(
            $"q 200 0 0 200 0 0 cm /Im1 Do Q BT 3 Tr {leading} TL /F1 12 Tf 10 100 Td (above) Tj T* (a secret word) Tj T* (below) Tj ET",
            "/XObject << /Im1 6 0 R >>",
            "<< /Type /XObject /Subtype /Image /Width 200 /Height 200 /ColorSpace /DeviceGray /BitsPerComponent 1 /Length 5000 >>\nstream\n" + new string('\0', 5000) + "\nendstream");
        var match = Assert.Single(document.Pages[0].FindText("secret"));
        var box = match.Glyphs.Aggregate(match.Glyphs[0].Bounds, (union, glyph) => new PdfRectangle(Math.Min(union.Left, glyph.Bounds.Left), Math.Min(union.Bottom, glyph.Bounds.Bottom), Math.Max(union.Right, glyph.Bounds.Right), Math.Max(union.Top, glyph.Bounds.Top)));

        var result = document.Pages[0].RedactText("secret", redactionOptions: new PdfRedactionOptions { FillColor = null });

        Assert.Equal(6, result.RemovedGlyphCount);
        var page = PdfDocument.Open(document.ToByteArray()).Pages[0];
        Assert.Contains("above", page.ExtractText(), StringComparison.Ordinal);
        Assert.Contains("below", page.ExtractText(), StringComparison.Ordinal);
        using var image = page.Render(new PdfRenderOptions { Dpi = 72, UseSystemFonts = false });
        for (var y = (int)Math.Ceiling(box.Bottom); y < (int)box.Top; y++)
        {
            for (var x = (int)Math.Ceiling(box.Left); x < (int)box.Right; x++)
            {
                AssertColor(Pixel(image, x, y), 255, 255, 255);
            }
        }

        AssertColor(Pixel(image, 150, 50), 0, 0, 0);
    }

    [Theory]
    [InlineData("50 0 0 5e19 0 0", 1)]
    [InlineData("5e19 0 0 200 0 0", 1)]
    [InlineData("50 0 1 5e19 0 0", 1)]
    [InlineData("5e19 5e18 -5e18 5e19 0 0", 1)]
    [InlineData("50 0 0 5e19 100 0", 0)] // Next to the area
    public void Redact_AnImageMuchLargerThanThePageLosesItsPixels(string matrix, int expected)
    {
        // The area is a part of the last row or of the first column that the coordinates of the pixels cannot describe
        var values = string.Join(' ', matrix.Split(' ').Select(value => double.Parse(value, CultureInfo.InvariantCulture).ToString("F0", CultureInfo.InvariantCulture)));
        var document = CreateRedactionDocument("q " + values + " cm BI /W 2 /H 2 /CS /G /BPC 8 /F /AHx ID 00000000> EI Q");

        var result = document.Pages[0].Redact([new PdfRectangle(20, 20, 60, 120)], new PdfRedactionOptions { FillColor = null });

        Assert.Equal(expected, result.RedactedImageCount);
    }

    [Theory]
    [InlineData("-667.241299394890 24.769865817061 -1713.690297363008 63.616983475357 1292.210676849386 -12.620164947425")]
    [InlineData("-41904.268511046794 -401.985286441965 4923.421119086434 47.230101351333 1232.786599490380 119.547857013270")]
    public void Redact_AnImageFlattenedToALineLosesItsPixels(string matrix)
    {
        // The rounding errors of the inverse of the matrix are larger than the image: the pixels under the areas are not known
        var document = CreateRedactionDocument("q " + matrix + " cm BI /W 64 /H 64 /CS /G /BPC 8 /F /AHx ID " + new string('0', 64 * 64 * 2) + "> EI Q");

        var result = document.Pages[0].Redact([new PdfRectangle(20, 20, 60, 120), new PdfRectangle(100, 100, 130, 150)], new PdfRedactionOptions { FillColor = null });

        Assert.Equal(1, result.RedactedImageCount);
        Assert.Empty(document.Pages[0].GetImages());
    }

    [Theory]
    [InlineData("q BT 7 Tr /F1 24 Tf 20 100 Td (SECRET) Tj ET 1 0 0 rg 0 0 200 200 re f Q")]
    [InlineData("q BT 7 Tr /F1 24 Tf 20 100 Td (SEC) Tj [(RE) 10 (T)] TJ ( ) Tj ET 1 0 0 rg 0 0 200 200 re f Q")]
    [InlineData("q BT 4 Tr 1 1 1 rg /F1 24 Tf 20 100 Td (SECRET) Tj 3 Tr (kept) Tj ET 1 0 0 rg 0 0 200 200 re f Q")]
    [InlineData("q BT 7 Tr /None 24 Tf 20 100 Td (SECRET) Tj ET 1 0 0 rg 0 0 200 200 re f Q")]
    [InlineData("q BT 7 Tr /F1 24 Tf 20 100 Td ( ) Tj ET 1 0 0 rg 0 0 200 200 re f Q")] // A blank glyph clips everything
    public void Redact_ATextThatClipsShowsNothingMore(string content)
    {
        var document = CreateRedactionDocument(content);

        document.Pages[0].Redact([new PdfRectangle(10, 90, 130, 125)], new PdfRedactionOptions { FillColor = null });

        Assert.Equal(0, CountRedPixels(PdfDocument.Open(document.ToByteArray()).Pages[0]));
    }

    [Theory]
    [InlineData("q BT 7 Tr /F1 24 Tf 20 100 Td (SECRET) Tj 0 -60 Td (KEPT) Tj ET 1 0 0 rg 0 0 200 200 re f Q")]
    [InlineData("q BT 0 Tr /F1 24 Tf 20 100 Td (SECRET) Tj ET 1 0 0 rg 0 0 200 80 re f Q")]
    [InlineData("q BT 7 Tr /F1 24 Tf 20 100 Td (SECRET) Tj ET Q BT 7 Tr /F1 24 Tf 20 40 Td (KEPT) Tj ET 1 0 0 rg 0 0 200 200 re f")]
    public void Redact_ATextThatClipsKeepsWhatItsOtherGlyphsShow(string content)
    {
        var document = CreateRedactionDocument(content);

        document.Pages[0].Redact([new PdfRectangle(10, 90, 150, 125)], new PdfRedactionOptions { FillColor = null });

        Assert.InRange(CountRedPixels(PdfDocument.Open(document.ToByteArray()).Pages[0]), 50, 16_000);
    }

    [Theory]
    [InlineData("300 300 10 10 re 1 0 0 rg /Sh1 sh 50 50 re W n 0 0 200 200 re f")]
    [InlineData("150 0 50 50 re W /Sh1 sh 1 0 0 rg 300 300 10 10 re n 0 0 200 200 re f")]
    public void Redact_APathThatIsNotPaintedShowsNothingMore(string content)
    {
        const string Shading = "/Shading << /Sh1 << /ShadingType 2 /ColorSpace /DeviceRGB /Coords [0 0 200 0] /Extend [true true] /Function << /FunctionType 2 /Domain [0 1] /C0 [0 0 1] /C1 [0 0 1] /N 1 >> >> >>";
        var document = CreateRedactionDocument(content, Shading);
        var before = CountRedPixels(document.Pages[0]);

        document.Pages[0].Redact([new PdfRectangle(20, 20, 60, 120)], new PdfRedactionOptions { FillColor = null });

        Assert.InRange(CountRedPixels(PdfDocument.Open(document.ToByteArray()).Pages[0]), 0, before);
    }

    [Theory]
    [InlineData("0 0 5 5 re 1 0 0 1 60 60 cm f")]
    [InlineData("20 0 m 20 200 l q Q 80 w S")]
    [InlineData("20 0 m 20 200 l BT ET 80 w S")]
    [InlineData("0 150 10 10 re W BT ET 0 60 200 30 re f /Sh1 sh")]
    [InlineData("0 150 10 10 re BT ET 0 60 200 30 re W n /Sh1 sh")]
    [InlineData("q 0 150 10 10 re W q Q /Sh1 sh n /Sh1 sh Q")]
    [InlineData("0 0 5 5 re W 1 0 0 1 60 60 cm n /Sh1 sh")]
    [InlineData("0 0 200 200 re W n 0 150 10 10 re W q Q 0 60 200 30 re f /Sh1 sh")]
    public void Redact_APathThatNoOperatorPaintsDoesNotShowMore(string content)
    {
        // Some readers add the path to the next one: the clips of the redaction must not end it
        const string Resources = "/Shading << /Sh1 << /ShadingType 2 /ColorSpace /DeviceGray /Coords [0 0 200 0] /Function << /FunctionType 2 /Domain [0 1] /C0 [0] /C1 [0.5] /N 1 >> /Extend [true true] >> >>";
        var options = new PdfRenderOptions { Dpi = 72, UseSystemFonts = false };
        using var original = CreateRedactionDocument(content, Resources).Pages[0].Render(options);
        var document = CreateRedactionDocument(content, Resources);

        document.Pages[0].Redact([new PdfRectangle(50, 50, 100, 100)], new PdfRedactionOptions { FillColor = null });

        using var image = PdfDocument.Open(document.ToByteArray()).Pages[0].Render(options);
        for (var y = 0; y < 200; y++)
        {
            for (var x = 0; x < 200; x++)
            {
                if ((x is > 50 and < 99 && y is > 50 and < 99) || Pixel(original, x, y).R == 255)
                {
                    AssertColor(Pixel(image, x, y), 255, 255, 255);
                }
            }
        }
    }

    // F2 is a font that is not a standard one, without widths: a reader shows its glyphs with the widths of the font it has
    private static PdfDocument CreateRedactionDocumentWithoutWidths(string content)
    {
        var document = CreateRedactionDocument(content);
        document.Pages[0].Resources!.Get<PdfDictionary>(PdfNames.Font)![PdfName.Create("F2")] = new PdfDictionary
        {
            [PdfNames.Type] = PdfNames.Font,
            [PdfNames.Subtype] = PdfNames.TrueType,
            [PdfNames.BaseFont] = PdfName.Create("Custom"),
            [PdfNames.Encoding] = PdfName.Create("WinAnsiEncoding"),
        };
        return document;
    }

    [Theory]
    [InlineData("BT /F2 20 Tf 10 100 Td (Public SECRET) Tj ET", 75, 90, 190, 125, "")]
    [InlineData("BT /F2 20 Tf 10 100 Td (Public SECRET) Tj ET", 0, 90, 9, 125, "Public SECRET")] // Before the text
    [InlineData("BT /F2 20 Tf 10 100 Td (Public SECRET) Tj ET", 75, 50, 190, 90, "Public SECRET")] // Another line
    [InlineData("BT /F2 20 Tf 10 100 Td (Public) Tj 0 -40 Td (Line) Tj ET", 75, 90, 190, 125, "Line")] // The next line has a position
    [InlineData("BT /F2 20 Tf 10 100 Td (Public) Tj 1 0 0 1 10 60 Tm (Line) Tj ET", 75, 90, 190, 125, "Line")]
    [InlineData("BT /F2 20 Tf 10 100 Td (A) Tj ET BT /F1 20 Tf 10 60 Td (Line) Tj ET", 75, 90, 190, 125, "Line")]
    [InlineData("BT /F2 20 Tf 10 100 Td (A) Tj /F1 20 Tf (SECRET) Tj ET", 150, 90, 190, 125, "")] // What follows has no known position either
    [InlineData("BT /F1 20 Tf 10 100 Td (B) Tj /F2 20 Tf (SECRET) Tj ET", 150, 90, 190, 125, "B")] // What precedes has one
    [InlineData("BT /F2 20 Tf 100 100 Td [(A) -5000 (B)] TJ ET", 101, 90, 105, 125, "")] // Without the first glyph, B would move
    [InlineData("BT /F2 20 Tf -100 Tz 190 100 Td (SECRET) Tj ET", 10, 90, 50, 125, "")] // Toward the left
    [InlineData("BT /F2 20 Tf -100 Tz 100 100 Td (SECRET) Tj ET", 120, 90, 190, 125, "SECRET")]
    [InlineData("BT /F2 20 Tf 0 1 -1 0 100 10 Tm (SECRET) Tj ET", 80, 150, 105, 190, "")] // Upward
    [InlineData("BT /F2 20 Tf 0 1 -1 0 100 10 Tm (SECRET) Tj ET", 120, 150, 190, 190, "SECRET")]
    [InlineData("BT /F2 10 Tf 0.7 0.7 -0.7 0.7 10 10 Tm (SECRET) Tj ET", 150, 150, 160, 160, "")] // On the diagonal
    [InlineData("BT /F2 10 Tf 0.7 0.7 -0.7 0.7 10 10 Tm (SECRET) Tj ET", 150, 50, 190, 90, "SECRET")] // Next to it
    public void Redact_ATextWithoutWidthsIsRemovedWhereItCanBe(string content, double left, double bottom, double right, double top, string expected)
    {
        var document = CreateRedactionDocumentWithoutWidths(content);

        document.Pages[0].Redact([new PdfRectangle(left, bottom, right, top)], new PdfRedactionOptions { FillColor = null });

        Assert.Equal(expected, PdfDocument.Open(document.ToByteArray()).Pages[0].ExtractText().Trim());
    }

    [Fact]
    public void RedactText_ATextWithoutWidthsIsRemovedWithItsLine()
    {
        var document = CreateRedactionDocumentWithoutWidths("BT /F2 20 Tf 10 100 Td (Public SECRET) Tj 0 -40 Td (Line) Tj ET");

        var result = document.RedactText("SECRET", redactionOptions: new PdfRedactionOptions { FillColor = null });

        Assert.Equal(1, result.MatchCount);
        Assert.Equal("Line", PdfDocument.Open(document.ToByteArray()).Pages[0].ExtractText().Trim());
    }

    [Theory]
    [InlineData("0.98 0.17 -0.17 0.98")]
    [InlineData("0.98 -0.17 0.17 0.98")]
    [InlineData("-0.7 0.7 -0.7 -0.7")]
    public void RedactText_ARotatedTextWithoutWidthsOverAnotherText(string rotation)
    {
        // The areas are made smaller at the glyphs of the other text, which starts at the same place
        var document = CreateRedactionDocumentWithoutWidths("q " + rotation + " 100 100 cm BT /F2 11 Tf (This report.) Tj ET BT /F2 11 Tf (Val) Tj ET Q");

        var result = document.RedactText("Val", redactionOptions: new PdfRedactionOptions { FillColor = null });

        Assert.Equal(1, result.MatchCount);
        Assert.Empty(PdfDocument.Open(document.ToByteArray()).FindText("Val"));
    }

    [Theory]
    [InlineData("Custom", 0, 16.67)] // The widths of Helvetica, Times and Courier
    [InlineData("Custom-Bold", 0, 17.22)]
    [InlineData("Custom", 2, 17.22)]
    [InlineData("CustomMono", 0, 16)]
    [InlineData("Custom", 1, 16)]
    public void AFontWithoutWidthsHasThoseOfASimilarStandardFont(string name, int flags, double expected)
    {
        var document = CreateRedactionDocumentWithoutWidths("BT /F2 10 Tf 10 100 Td (AB) Tj ET");
        var font = document.Pages[0].Resources!.Get<PdfDictionary>(PdfNames.Font)!.Get<PdfDictionary>(PdfName.Create("F2"))!;
        font[PdfNames.BaseFont] = PdfName.Create(name);
        font[PdfNames.FontDescriptor] = new PdfDictionary { [PdfNames.Flags] = PdfInteger.Get(flags) };

        Assert.Equal(expected, FindGlyph(document.Pages[0], "B").Origin.X, tolerance: 0.01);
    }

    [Fact]
    public void Redact_TheCopiesDoNotHaveANameThatTheContentUses()
    {
        // The page has no form named Rd1: its operator shows nothing
        var document = CreateRedactionDocument(
            "/Fm1 Do q 1 0 0 1 0 100 cm /Rd1 Do Q",
            "/XObject << /Fm1 6 0 R >>",
            HandWrittenPdf.Stream("BT /F1 10 Tf 10 10 Td (SECRET) Tj 0 40 Td (Public) Tj ET", " /Type /XObject /Subtype /Form /BBox [0 0 100 100] /Resources << /Font << /F1 4 0 R >> >>"));

        document.Pages[0].Redact([new PdfRectangle(0, 0, 100, 30)], new PdfRedactionOptions { FillColor = null });

        Assert.Equal("Public", PdfDocument.Open(document.ToByteArray()).Pages[0].ExtractText().Trim());
    }

    [Fact]
    public void Redact_FindsTheTextAfterTheUndefinedCodesOfAStandardFont()
    {
        // Each undefined code moves the text by the width of a space: 2.78 points
        var document = CreateRedactionDocument("BT /F1 10 Tf 10 100 Td (\\001\\001\\001\\001\\001\\001\\001\\001\\001\\001\\001\\001\\001\\001\\001\\001\\001\\001\\001\\001SECRET) Tj ET");
        Assert.Equal(65.6, FindGlyph(document.Pages[0], "S").Origin.X, tolerance: 0.01);

        var result = document.Pages[0].Redact([new PdfRectangle(60, 90, 150, 120)], new PdfRedactionOptions { FillColor = null });

        Assert.True(result.RemovedGlyphCount >= 6);
        Assert.Equal("", PdfDocument.Open(document.ToByteArray()).Pages[0].ExtractText().Trim());
    }

    [Fact]
    public void Redact_RemovesTheTextShownAfterAMatrixThatIsRestored()
    {
        // The text moves inside q and Q: the text after them is on the first line again, for the renderer as for the redaction
        var document = CreateRedactionDocument("BT /F1 24 Tf 1 0 0 rg 20 100 Td q 0 -60 Td (kept) Tj Q (SECRET) Tj ET");
        var before = CountRedPixels(document.Pages[0]);

        var result = document.Pages[0].Redact([new PdfRectangle(0, 90, 200, 130)], new PdfRedactionOptions { FillColor = null });

        Assert.Equal(6, result.RemovedGlyphCount);
        var page = PdfDocument.Open(document.ToByteArray()).Pages[0];
        Assert.InRange(CountRedPixels(page), 1, before - 1);
        using var image = page.Render(new PdfRenderOptions { Dpi = 72, UseSystemFonts = false });
        Assert.All(Enumerable.Range(0, 200 * 40), i => AssertColor(Pixel(image, i % 200, 90 + (i / 200)), 255, 255, 255));
    }

    [Fact]
    public void Redact_RemovesTheThumbnailAndThePrivateDataOfTheApplications()
    {
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R /PieceInfo << /App << /Private 9 0 R >> >> >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Resources << /Font << /F1 4 0 R >> /XObject << /Fm1 6 0 R >> /Properties << /P1 << /MCAF [8 0 R] >> >> >> /Contents 5 0 R /Thumb 7 0 R /Metadata 8 0 R /PieceInfo << /App << /Private << /Text (LEAK1) >> >> >> >>")
            .Add(4, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")
            .Add(5, HandWrittenPdf.Stream("/Fm1 Do /Span /P1 BDC BT /F1 10 Tf 10 50 Td (SECRET) Tj ET EMC"))
            .Add(6, HandWrittenPdf.Stream("BT /F1 10 Tf 10 100 Td (SECRET) Tj ET", " /Type /XObject /Subtype /Form /BBox [0 0 200 200] /PieceInfo << /App << /Private 8 0 R >> >> /Metadata 8 0 R /OPI << /2.0 << /F (LEAK2) >> >> /Ref << /F (LEAK3) /Page 0 >> /AF [8 0 R]"))
            .Add(7, HandWrittenPdf.Stream("LEAK4", " /Width 5 /Height 1 /ColorSpace /DeviceGray /BitsPerComponent 8"))
            .Add(8, HandWrittenPdf.Stream("LEAK5"))
            .Add(9, HandWrittenPdf.Stream("LEAK6"));
        var document = PdfDocument.Open(file.ToArray());

        var result = document.Pages[0].Redact([new PdfRectangle(0, 0, 200, 200)]);

        Assert.Equal(12, result.RemovedGlyphCount);
        var bytes = document.ToByteArray(new PdfSaveOptions { CompressStreams = false });
        Assert.DoesNotContain("LEAK", Encoding.Latin1.GetString(bytes), StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET", Encoding.Latin1.GetString(bytes), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(2, 12)]
    [InlineData(4, 8)]
    public void Redact_CopiesAFormOnceForTheSameContent(int fanOut, int depth)
    {
        // Each form paints the next one several times at the same place
        var paint = string.Concat(Enumerable.Repeat("/X Do ", fanOut));
        var forms = Enumerable.Range(0, depth).Select(i => HandWrittenPdf.Stream(
            i == depth - 1 ? "BT /F1 10 Tf 10 100 Td (S) Tj 0 -50 Td (K) Tj ET" : paint,
            $" /Type /XObject /Subtype /Form /BBox [0 0 200 200] /Resources << /Font << /F1 4 0 R >> /XObject << /X {7 + i} 0 R >> >>")).ToArray();
        forms[^1] = forms[^1].Replace($"/X {6 + depth} 0 R", "", StringComparison.Ordinal);
        var document = CreateRedactionDocument(paint, "/XObject << /X 6 0 R >>", forms);
        var length = document.ToByteArray().Length;

        var result = document.Pages[0].Redact([new PdfRectangle(0, 90, 200, 120)], new PdfRedactionOptions { FillColor = null });

        Assert.Equal((int)Math.Pow(fanOut, depth), result.RemovedGlyphCount);
        var bytes = document.ToByteArray();
        Assert.HasCountLessThan(2 * length, bytes);
        using var image = PdfDocument.Open(bytes).Pages[0].Render(new PdfRenderOptions { Dpi = 72, UseSystemFonts = false });
        AssertColor(Pixel(image, 11, 53), 0, 0, 0, tolerance: 200);
        Assert.Empty(result.FindRetainedResources());
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void Redact_StoresAnImagePaintedSeveralTimesOnce()
    {
        // 80 paintings at a place, 2 at another
        var random = new Random(0);
        var pixels = string.Create(100 * 100, random, static (span, random) =>
        {
            foreach (ref var c in span)
            {
                c = (char)random.Next(1, 256);
            }
        });
        var paint = "q 100 0 0 100 0 0 cm " + string.Concat(Enumerable.Repeat("/Im1 Do ", 80)) + "Q q 100 0 0 100 50 0 cm /Im1 Do /Im1 Do Q";
        var document = CreateRedactionDocument(paint, "/XObject << /Im1 6 0 R >>", HandWrittenPdf.Stream(pixels, " /Type /XObject /Subtype /Image /Width 100 /Height 100 /ColorSpace /DeviceGray /BitsPerComponent 8"));

        var result = document.Pages[0].Redact([new PdfRectangle(60, 0, 80, 100)], new PdfRedactionOptions { FillColor = null });

        Assert.Equal(82, result.RedactedImageCount);
        var page = PdfDocument.Open(document.ToByteArray()).Pages[0];
        Assert.Equal(2, page.Resources!.Get<PdfDictionary>(PdfNames.XObject)!.Count);
        Assert.Equal(82, page.GetImages().Count);
    }

    private static int CountRedPixels(PdfPage page)
    {
        using var image = page.Render(new PdfRenderOptions { Dpi = 72, UseSystemFonts = false });
        var count = 0;
        for (var y = 0; y < image.Height; y++)
        {
            for (var x = 0; x < image.Width; x++)
            {
                var pixel = image.Frames[0][x, y];
                if (pixel.R > 200 && pixel.G < 128)
                {
                    count++;
                }
            }
        }

        return count;
    }

    [Fact]
    public void Redact_KeepsTheOtherGlyphsInPlace()
    {
        var document = CreateRedactionDocument("BT /F1 12 Tf 2 Tc 110 Tz 10 100 Td [(AB) -250 (CD)] TJ (EF) Tj ET");
        var page = document.Pages[0];
        var before = FindGlyph(page, "E").Origin;
        var d = FindGlyph(page, "D").Origin;
        var c = FindGlyph(page, "C");

        // C only
        var result = page.Redact([new PdfRectangle(c.Bounds.Left + 1, 90, c.Bounds.Right - 1, 120)], new PdfRedactionOptions { FillColor = null });

        Assert.Equal(1, result.RemovedGlyphCount);
        var read = PdfDocument.Open(document.ToByteArray()).Pages[0];
        Assert.Equal("ABDEF", read.ExtractText().Replace(" ", "", StringComparison.Ordinal));
        Assert.Equal(before.X, FindGlyph(read, "E").Origin.X, 0.001);
        Assert.Equal(d.X, FindGlyph(read, "D").Origin.X, 0.001);
    }

    [Fact]
    public void Redact_RemovesInvisibleTextAndTheLinesOfApostropheOperators()
    {
        var document = CreateRedactionDocument("BT /F1 10 Tf 14 TL 3 Tr 10 150 Td (secret) Tj 0 Tr (top) ' 1 0 (bottom) \" ET");
        var page = document.Pages[0];

        // The first two lines: the invisible text and "top"
        var result = page.Redact([new PdfRectangle(0, 130, 200, 170)], new PdfRedactionOptions { FillColor = null });

        Assert.Equal(9, result.RemovedGlyphCount);
        var read = PdfDocument.Open(document.ToByteArray()).Pages[0];
        Assert.Equal("bottom", read.ExtractText().Trim());
        Assert.Equal(150 - 28, FindGlyph(read, "b").Origin.Y, 0.001);
        Assert.DoesNotContain("secret", Encoding.Latin1.GetString(read.GetContentData()));
    }

    [Fact]
    public void Redact_RedactsACopyOfAFormPaintedOnSeveralPages()
    {
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R 7 0 R] /Count 2 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Resources << /XObject << /Fm1 6 0 R >> >> /Contents 5 0 R >>")
            .Add(4, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")
            .Add(5, HandWrittenPdf.Stream("q 1 0 0 1 10 10 cm /Fm1 Do Q"))
            .Add(6, HandWrittenPdf.Stream("BT /F1 10 Tf 0 0 Td (Left) Tj 100 0 Td (Right) Tj ET", " /Type /XObject /Subtype /Form /BBox [0 0 200 20] /Resources << /Font << /F1 4 0 R >> >>"))
            .Add(7, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Resources << /XObject << /Fm1 6 0 R >> >> /Contents 5 0 R >>");
        var document = PdfDocument.Open(file.ToArray());

        var result = document.Pages[0].Redact([new PdfRectangle(100, 0, 200, 50)]);

        Assert.Equal(5, result.RemovedGlyphCount);
        var read = PdfDocument.Open(document.ToByteArray());
        Assert.Equal("Left", read.Pages[0].ExtractText().Trim());
        Assert.Equal("Left Right", read.Pages[1].ExtractText().Trim());
        Assert.False(read.Pages[0].Resources!.Get<PdfDictionary>(PdfNames.XObject)!.ContainsKey(PdfName.Create("Fm1")));
    }

    [Fact]
    public void Redact_AFormUsesTheTextStateOfTheContentThatPaintsIt()
    {
        // The font is set by the page, before the form shows its text
        var document = CreateRedactionDocument(
            "BT /F1 10 Tf ET /Fm1 Do",
            "/XObject << /Fm1 6 0 R >>",
            HandWrittenPdf.Stream("BT 10 10 Td (Left) Tj 100 0 Td (Right) Tj ET", " /Type /XObject /Subtype /Form /BBox [0 0 200 200] /Resources << >>"));

        var result = document.Pages[0].Redact([new PdfRectangle(100, 0, 200, 50)]);

        Assert.Equal(5, result.RemovedGlyphCount);
        Assert.Equal("Left", PdfDocument.Open(document.ToByteArray()).Pages[0].ExtractText().Trim());
    }

    [Fact]
    public void Redact_KeepsTheResourcesThatAFormWithoutResourcesUses()
    {
        // The form has no resources: it paints the image of the page, outside the area
        var document = CreateRedactionDocument(
            "q 50 0 0 50 0 0 cm /Im1 Do Q q 1 0 0 1 120 120 cm /Fm1 Do Q",
            "/XObject << /Im1 6 0 R /Fm1 7 0 R >>",
            HandWrittenPdf.Stream("FF0000", " /Type /XObject /Subtype /Image /Width 1 /Height 1 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /ASCIIHexDecode"),
            HandWrittenPdf.Stream("q 50 0 0 50 0 0 cm /Im1 Do Q", " /Type /XObject /Subtype /Form /BBox [0 0 50 50]"));

        var result = document.Pages[0].Redact([new PdfRectangle(0, 0, 100, 100)], new PdfRedactionOptions { FillColor = null });

        Assert.Equal(1, result.RedactedImageCount);
        var images = PdfDocument.Open(document.ToByteArray()).Pages[0].GetImages();
        Assert.Equal(new PdfRectangle(120, 120, 170, 170), Assert.Single(images).Bounds);
    }

    [Theory]
    [InlineData("/Fm1 Do", false)]
    [InlineData("/Fm1 Do", true)]
    [InlineData("q 1 0 0 1 0 100 cm /Fm1 Do Q", false)]
    public void Redact_RemovesTheTextOfAFormOutsideItsBoundingBox(string content, bool nested)
    {
        // The bounding box clips SECRET, which the text extraction reads. The nested form has a
        // bounding box that contains it, inside one that clips it
        const string Text = "BT /F1 10 Tf 10 10 Td (Public) Tj 0 70 Td (SECRET) Tj ET";
        var document = CreateRedactionDocument(
            content,
            "/XObject << /Fm1 6 0 R >>",
            HandWrittenPdf.Stream(nested ? "/Fm2 Do" : Text, $" /Type /XObject /Subtype /Form /BBox [0 0 100 30] /Resources << {(nested ? "/XObject << /Fm2 7 0 R >>" : "/Font << /F1 4 0 R >>")} >>"),
            HandWrittenPdf.Stream(Text, " /Type /XObject /Subtype /Form /BBox [0 0 200 200] /Resources << /Font << /F1 4 0 R >> >>"));
        var page = document.Pages[0];
        var words = page.ExtractTextLayout().Lines.SelectMany(line => line.Words).Where(word => word.Text == "SECRET").Select(word => word.Bounds).ToArray();
        var result = page.Redact(words, new PdfRedactionOptions { FillColor = null });

        Assert.Equal(6, result.RemovedGlyphCount);
        Assert.Empty(result.FindRetainedResources());
        var saved = document.ToByteArray(new PdfSaveOptions { CompressStreams = false });
        Assert.Equal("Public", PdfDocument.Open(saved).Pages[0].ExtractText().Trim());
        Assert.DoesNotContain("SECRET", Encoding.Latin1.GetString(saved), StringComparison.Ordinal);
    }

    [Fact]
    public void Redact_KeepsWhatAFormOutsideTheAreasShows()
    {
        // The bounding box is outside the area: the path and the stroke of the glyph that reach it are clipped,
        // and the text without a font is not read
        const string Content = "(no font) Tj 0 0 200 200 re f BT /F1 10 Tf 1 Tr 200 w 120 120 Td (Kept) Tj ET";
        var document = CreateRedactionDocument(
            "/Fm1 Do",
            "/XObject << /Fm1 6 0 R >>",
            HandWrittenPdf.Stream(Content, " /Type /XObject /Subtype /Form /BBox [110 110 200 200] /Resources << /Font << /F1 4 0 R >> >>"));
        var page = document.Pages[0];
        var contents = page.Dictionary[PdfNames.Contents];

        var result = page.Redact([new PdfRectangle(0, 0, 100, 100)], new PdfRedactionOptions { FillColor = null });

        Assert.False(result.HasChanges);
        Assert.Same(contents, page.Dictionary[PdfNames.Contents]);
    }

    [Fact]
    public void Redact_KeepsTheFormsOutsideTheAreasThatCannotBeRead()
    {
        // A form that cannot be decoded, and forms nested too deep: the text extraction does not read them
        var objects = new List<string> { HandWrittenPdf.Stream("not flate data", " /Type /XObject /Subtype /Form /BBox [110 110 200 200] /Filter /FlateDecode") };
        for (var i = 1; i <= 40; i++)
        {
            objects.Add(HandWrittenPdf.Stream("/X Do", $" /Type /XObject /Subtype /Form /BBox [{(i == 1 ? "110 110 200 200" : "0 0 200 200")}] /Resources << /XObject << /X {6 + i + 1} 0 R >> >>"));
        }

        objects.Add(HandWrittenPdf.Stream("", " /Type /XObject /Subtype /Form /BBox [0 0 200 200]"));
        var page = CreateRedactionDocument("/Bad Do /X Do", "/XObject << /Bad 6 0 R /X 7 0 R >>", [.. objects]).Pages[0];

        Assert.False(page.Redact([new PdfRectangle(0, 0, 100, 100)]).HasChanges);
    }

    [Theory]
    [InlineData("SECRET", 80, 6)]
    [InlineData("Public", 120, 0)]
    public void Redact_AFormThatPaintsItselfOutsideTheAreas(string text, int y, int expected)
    {
        // The forms paint each other: in a copy of the first one, the second one must not paint the original
        var document = CreateRedactionDocument(
            "/Fm1 Do",
            "/XObject << /Fm1 6 0 R >>",
            HandWrittenPdf.Stream($"BT /F1 10 Tf 10 {y} Td ({text}) Tj ET /Fm2 Do", " /Type /XObject /Subtype /Form /BBox [110 110 200 200] /Resources << /Font << /F1 4 0 R >> /XObject << /Fm2 7 0 R >> >>"),
            HandWrittenPdf.Stream("/Fm1 Do", " /Type /XObject /Subtype /Form /BBox [0 0 200 200] /Resources << /XObject << /Fm1 6 0 R >> >>"));
        var page = document.Pages[0];
        var contents = page.Dictionary[PdfNames.Contents];

        var result = page.Redact([new PdfRectangle(0, 70, 100, 100)], new PdfRedactionOptions { FillColor = null });

        Assert.Equal(expected, result.RemovedGlyphCount);
        Assert.Empty(result.FindRetainedResources());
        if (expected == 0)
        {
            Assert.Same(contents, page.Dictionary[PdfNames.Contents]);
        }

        Assert.DoesNotContain("SECRET", Encoding.Latin1.GetString(document.ToByteArray(new PdfSaveOptions { CompressStreams = false })), StringComparison.Ordinal);
    }

    [Fact]
    public void Redact_IgnoresTheRestoreOperatorsWithoutASave()
    {
        var document = CreateRedactionDocument("BT /F1 10 Tf 20 Tc 10 10 Td (x) Tj ET Q BT 10 100 Td (Kept) Tj ET");
        var bounds = FindGlyph(document.Pages[0], "t").Bounds;

        var result = document.Pages[0].Redact([new PdfRectangle(0, 0, 50, 50)]);

        Assert.Equal(1, result.RemovedGlyphCount);
        Assert.Equal(bounds, FindGlyph(PdfDocument.Open(document.ToByteArray()).Pages[0], "t").Bounds);
    }

    [Theory]
    [InlineData("2 0 0 2 5 5 cm q BT /F1 10 Tf 60 60 Td (Kept) Tj ET", false)]
    [InlineData("q 2 0 0 2 5 5 cm q BT /F1 10 Tf 60 60 Td (Kept) Tj ET", true)]
    [InlineData("0.5 0 0 0.5 0 0 cm 20 Tc Q BT /F1 10 Tf 250 250 Td (Kept) Tj ET", false)]
    [InlineData("0.5 0 0 0.5 0 0 cm 20 Tc Q BT /F1 10 Tf 250 250 Td (Kept) Tj ET", true)]
    public void Redact_TheStateOfAnUnbalancedContentStays(string content, bool removes)
    {
        // The area is painted at its place, and the content before it does not move
        var document = CreateRedactionDocument((removes ? "20 20 5 5 re f " : "") + content);
        var bounds = FindGlyph(document.Pages[0], "t").Bounds;

        document.Pages[0].Redact([new PdfRectangle(10, 10, 60, 60)], new PdfRedactionOptions { FillColor = PdfColor.FromRgb(0, 1, 0) });

        var page = PdfDocument.Open(document.ToByteArray()).Pages[0];
        Assert.Equal(bounds, FindGlyph(page, "t").Bounds);
        using var image = page.Render(new PdfRenderOptions { Dpi = 72, UseSystemFonts = false });
        Assert.Equal(new Rgba32(0, 255, 0, 255), image.Frames[0][35, 165]);
        Assert.Equal(new Rgba32(255, 255, 255, 255), image.Frames[0][90, 110]);
    }

    [Theory]
    [InlineData(" /Resources 6 0 R", "/Fm2 Do")]
    [InlineData("", "/Fm1 Do")]
    [InlineData("", "/Fm2 Do")]
    public void Redact_ACopyDoesNotKeepTheOriginalsThroughItsResources(string formResources, string content)
    {
        // The resources of the page are those of the forms: they name the forms and the image that lose content
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Resources 6 0 R /Contents 5 0 R >>")
            .Add(4, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")
            .Add(5, HandWrittenPdf.Stream(content + " q 20 0 0 20 0 0 cm /Im1 Do Q"))
            .Add(6, "<< /Font << /F1 4 0 R >> /XObject << /Fm1 7 0 R /Fm2 8 0 R /Im1 9 0 R >> >>")
            .Add(7, HandWrittenPdf.Stream("BT /F1 10 Tf 10 10 Td (SECRET) Tj 0 140 Td (Public) Tj ET", " /Type /XObject /Subtype /Form /BBox [0 0 200 200]" + formResources))
            .Add(8, HandWrittenPdf.Stream("/Fm1 Do", " /Type /XObject /Subtype /Form /BBox [0 0 200 200]" + formResources))
            .Add(9, HandWrittenPdf.Stream("C0FFEE", " /Type /XObject /Subtype /Image /Width 1 /Height 1 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /ASCIIHexDecode"));
        var document = PdfDocument.Open(file.ToArray());

        var result = document.Pages[0].Redact([new PdfRectangle(0, 0, 100, 100)]);

        Assert.Equal(6, result.RemovedGlyphCount);
        Assert.Empty(result.FindRetainedResources());
        var saved = document.ToByteArray(new PdfSaveOptions { CompressStreams = false });
        Assert.Equal("Public", PdfDocument.Open(saved).Pages[0].ExtractText().Trim());
        Assert.DoesNotContain("SECRET", Encoding.Latin1.GetString(saved), StringComparison.Ordinal);
        Assert.DoesNotContain("C0FFEE", Encoding.Latin1.GetString(saved), StringComparison.Ordinal);
    }

    [Fact]
    public void Redact_KeepsTheXObjectsThatTheGlyphsOfATypeThreeFontUse()
    {
        // The font has no resources: its glyph paints the form of the page, which loses content where the page paints it
        var document = CreateRedactionDocument(
            "/Fm1 Do BT /F3 10 Tf 150 150 Td (S) Tj ET",
            "/XObject << /Fm1 6 0 R >> /Font << /F1 4 0 R /F3 7 0 R >>",
            HandWrittenPdf.Stream("0 0 50 50 re f", " /Type /XObject /Subtype /Form /BBox [0 0 50 50]"),
            "<< /Type /Font /Subtype /Type3 /FontBBox [0 0 50 50] /FontMatrix [0.01 0 0 0.01 0 0] /Encoding << /Differences [83 /a] >> /CharProcs << /a 8 0 R >> /FirstChar 83 /LastChar 83 /Widths [50] >>",
            HandWrittenPdf.Stream("50 0 d0 /Fm1 Do"));
        var page = document.Pages[0];

        page.Redact([new PdfRectangle(0, 0, 100, 100)]);

        Assert.True(page.Resources!.Get<PdfDictionary>(PdfNames.XObject)!.ContainsKey(PdfName.Create("Fm1")));
    }

    [Theory]
    [InlineData("q 50 0 0 50 0 0 cm /Im1 Do Q")]
    [InlineData("q 50 0 0 50 0 0 cm BI /W 1 /H 1 /CS /RGB /BPC 8 /F /AHx ID C0FFEE> EI Q")]
    public void Redact_ErasesThePixelsOfTheImagesAFormClips(string content)
    {
        var document = CreateRedactionDocument(
            "/Fm1 Do",
            "/XObject << /Fm1 6 0 R >>",
            HandWrittenPdf.Stream(content, " /Type /XObject /Subtype /Form /BBox [110 110 200 200] /Resources << " + (content.Contains("/Im1", StringComparison.Ordinal) ? "/XObject << /Im1 7 0 R >>" : "") + " >>"),
            HandWrittenPdf.Stream("C0FFEE", " /Type /XObject /Subtype /Image /Width 1 /Height 1 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /ASCIIHexDecode"));
        var page = document.Pages[0];

        var result = page.Redact([Assert.Single(page.GetImages()).Bounds]);

        Assert.Equal(1, result.RedactedImageCount);
        Assert.Empty(result.FindRetainedResources());
        var saved = document.ToByteArray(new PdfSaveOptions { CompressStreams = false });
        Assert.Empty(PdfDocument.Open(saved).Pages[0].GetImages());
        Assert.DoesNotContain("C0FFEE", Encoding.Latin1.GetString(saved), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("q 50 0 0 50 0 0 cm /Im1 Do Q")]
    [InlineData("q 50 0 0 50 0 0 cm BI /W 1 /H 1 /CS /RGB /BPC 8 /F /Unknown ID C0FFEE EI Q")]
    public void Redact_TheImagesAFormClipsThatCannotBeDecodedDoNotThrow(string content)
    {
        static PdfPage Create(string content, string bbox) => CreateRedactionDocument(
            "/Fm1 Do",
            "/XObject << /Fm1 6 0 R >>",
            HandWrittenPdf.Stream(content, $" /Type /XObject /Subtype /Form /BBox [{bbox}] /Resources << /XObject << /Im1 7 0 R >> >>"),
            HandWrittenPdf.Stream("C0FFEE", " /Type /XObject /Subtype /Image /Width 1 /Height 1 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /Unknown")).Pages[0];

        Assert.False(Create(content, "110 110 200 200").Redact([new PdfRectangle(0, 0, 100, 100)]).HasChanges);
        Assert.ThrowsAny<PdfException>(() => Create(content, "0 0 200 200").Redact([new PdfRectangle(0, 0, 100, 100)]));
    }

    [Fact]
    public void Redact_KeepsTheRotatedInlineImagesThatOnlyTheirBoxTouchesAnArea()
    {
        var page = CreateRedactionDocument("q 50 50 -50 50 100 50 cm BI /W 1 /H 1 /CS /RGB /BPC 8 /F /AHx ID C0FFEE> EI Q").Pages[0];

        Assert.False(page.Redact([new PdfRectangle(51, 51, 55, 55)]).HasChanges);
        Assert.Single(page.GetImages());
    }

    [Fact]
    public void Redact_AnImageTallerThanTheLimitsOfTheImageConfigurationThrowsAPdfException()
    {
        // 2000000 samples are fewer than the limit of the samples, but the image is taller than the 1048576 pixels of the configuration
        var page = CreateRedactionDocument("q 50 0 0 50 0 0 cm BI /W 1 /H 2000000 /CS /G /BPC 8 ID \0 EI Q").Pages[0];

        Assert.Throws<PdfResourceLimitException>(() => page.Redact([new PdfRectangle(0, 0, 100, 100)]));
    }

    [Theory]
    [InlineData("BI /W 9440 /H 10010 ID \0 EI", false)]
    [InlineData("BI /W 9000 /H 9000 /CS /RGB /BPC 8 ID \0 EI", false)]
    [InlineData("BI /W 9440 /H 10010 /IM true ID \0 EI", false)]
    [InlineData("/Im1 Do", false)]
    [InlineData("BI /W 9440 /H 10010 ID \0 EI", true)]
    [InlineData("/Im1 Do", true)]
    public void Redact_ALargeImageWithoutDataIsRefusedBeforeItsPixelsAreAllocated(string image, bool isClippedOut)
    {
        // A few bytes declare 94 million pixels (81 for RGB, below the limit of the samples), which took more than 1 GB (fuzz regression)
        var bbox = isClippedOut ? "110 110 200 200" : "0 0 200 200";
        var page = CreateRedactionDocument(
            "/Fm1 Do",
            "/XObject << /Fm1 6 0 R >>",
            HandWrittenPdf.Stream($"q 100 0 0 100 0 0 cm {image} Q", $" /Type /XObject /Subtype /Form /BBox [{bbox}] /Resources << /XObject << /Im1 7 0 R >> >>"),
            HandWrittenPdf.Stream("0", " /Type /XObject /Subtype /Image /Width 9440 /Height 10010 /ColorSpace /DeviceGray /BitsPerComponent 8")).Pages[0];

        var before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Throws<PdfResourceLimitException>(() => page.Redact([new PdfRectangle(20, 20, 60, 120)]));
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(allocated < 16 * 1024 * 1024, $"{allocated} bytes allocated");
    }

    [Theory]
    [InlineData(4097, 525_312, true)]
    [InlineData(4097, 525_311, false)]
    [InlineData(4096, 0, true)]
    public void Redact_ALargeDamagedImageNeedsAQuarterOfItsData(int width, int length, bool isRedacted)
    {
        // Rows of 513 bytes for the width of 4097: a quarter of the data is 525312 bytes. 4096 x 4096 pixels need no data
        var document = CreateRedactionDocument(
            "q 100 0 0 100 0 0 cm /Im1 Do Q",
            "/XObject << /Im1 6 0 R >>",
            HandWrittenPdf.Stream(new string('0', length), $" /Type /XObject /Subtype /Image /Width {width} /Height 4096 /ColorSpace /DeviceGray /BitsPerComponent 1"));
        PdfRectangle[] areas = [new PdfRectangle(0, 0, 50, 200)];

        if (isRedacted)
        {
            Assert.Equal(1, document.Pages[0].Redact(areas).RedactedImageCount);
        }
        else
        {
            Assert.Throws<PdfResourceLimitException>(() => document.Pages[0].Redact(areas));
        }
    }

    [Fact]
    public void Redact_ErasesThePixelsOfTheDecodedImageInPlace()
    {
        // A pixel takes 4 bytes decoded, then 3 for its color and 1 for its alpha in the new image, and 3 for the samples
        // of the file: the decoded image is not copied (4 more bytes)
        const int Size = 1000;
        using var pixels = new Image<Rgba32>(Size, Size, new Rgba32(255, 0, 0, 255));
        var document = new PdfDocument();
        document.Pages.Add(new PdfSize(200, 200)).CreateContentBuilder().DrawImage(PdfImage.FromImage(pixels), 0, 0, 100, 100);
        var page = PdfDocument.Open(document.ToByteArray(new PdfSaveOptions { CompressStreams = false })).Pages[0];

        var before = GC.GetAllocatedBytesForCurrentThread();
        var result = page.Redact([new PdfRectangle(50, 0, 200, 200)]);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(1, result.RedactedImageCount);
        Assert.True(allocated < 12 * Size * Size, $"{allocated} bytes allocated");
    }

    [Theory]
    [InlineData("JPXDecode")]
    [InlineData("DCTDecode")]
    public void Redact_AnImageThatImagingCannotDecodeThrowsAPdfException(string filter)
    {
        // The data is too short to be an image: the exception of Imaging is the content of the document that is not valid
        var page = CreateRedactionDocument("q 50 0 0 50 0 0 cm BI /W 1 /H 1 /CS /G /BPC 8 /F /" + filter + " ID 00> EI Q").Pages[0];

        Assert.Throws<InvalidPdfContentException>(() => page.Redact([new PdfRectangle(0, 0, 100, 100)]));
        Assert.Throws<InvalidPdfContentException>(() => page.GetImages().Single().Decode());
    }

    [Fact]
    public void Redact_RemovesTheImagesWithoutPixelsLeftFromTheResources()
    {
        var document = CreateRedactionDocument(
            "q 50 0 0 50 0 0 cm /Im1 Do Q",
            "/XObject << /Im1 6 0 R >>",
            HandWrittenPdf.Stream("FF0000", " /Type /XObject /Subtype /Image /Width 1 /Height 1 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /ASCIIHexDecode"));

        document.Pages[0].Redact([new PdfRectangle(0, 0, 100, 100)]);

        var read = PdfDocument.Open(document.ToByteArray());
        Assert.Empty(read.Pages[0].GetImages());
        Assert.False(read.Pages[0].Resources!.Get<PdfDictionary>(PdfNames.XObject)!.ContainsKey(PdfName.Create("Im1")));
    }

    [Fact]
    public void Redact_RemovesThePathsInsideTheAreasAndClipsThePathsThatCrossThem()
    {
        // A red rectangle inside the area, a blue one across it
        var document = CreateRedactionDocument("1 0 0 rg 20 20 20 20 re f 0 0 1 rg 10 100 180 40 re f");
        var page = document.Pages[0];

        var result = page.Redact([new PdfRectangle(0, 0, 100, 150)], new PdfRedactionOptions { FillColor = null });

        Assert.Equal(1, result.RemovedPathCount);
        Assert.Equal(1, result.ClippedPathCount);
        var read = PdfDocument.Open(document.ToByteArray()).Pages[0];
        Assert.DoesNotContain("20 20 20 20 re", Encoding.Latin1.GetString(read.GetContentData()));
        using var image = read.Render(new PdfRenderOptions { UseSystemFonts = false, Dpi = 72 });
        AssertColor(Pixel(image, 30, 30), 255, 255, 255);
        AssertColor(Pixel(image, 50, 120), 255, 255, 255);
        AssertColor(Pixel(image, 150, 120), 0, 0, 255);
    }

    [Theory]
    [InlineData("/a 0 200 200 re f")]
    [InlineData("0 0 m 200 0 l 200 200 l (a) 200 l f")]
    [InlineData("80 80 m 90 80 l 90 90 l h (a) 0 200 200 re f")]
    [InlineData("0 0 200 200 90 re f")]
    public void Redact_ClipsThePathsWhosePointsCannotBeRead(string content)
    {
        // Readers use 0 for an operand that is not a number: the path is painted across the area
        var document = CreateRedactionDocument(content);

        var result = document.Pages[0].Redact([new PdfRectangle(50, 50, 100, 100)], new PdfRedactionOptions { FillColor = null });

        Assert.Equal(1, result.ClippedPathCount);
        using var image = PdfDocument.Open(document.ToByteArray()).Pages[0].Render(new PdfRenderOptions { UseSystemFonts = false, Dpi = 72 });
        AssertColor(Pixel(image, 85, 75), 255, 255, 255);
        AssertColor(Pixel(image, 150, 30), 0, 0, 0);
    }

    [Fact]
    public void Redact_ClipsThePathsPaintedWithDifferentTransformationMatrices()
    {
        // Two paths with a matrix, one with another, and one with the first again: each clip is in the user space of its path
        const string Content = "q 1 0 0 1 10 20 cm 0 0 100 50 re f 5 5 100 50 re f Q q 2 0 0 2 0 0 cm 5 5 40 40 re f Q q 1 0 0 1 10 20 cm 0 0 90 90 re f Q 10 10 80 80 re f";
        var document = CreateRedactionDocument(Content);

        var result = document.Pages[0].Redact([new PdfRectangle(40, 40, 60, 60)], new PdfRedactionOptions { FillColor = null });

        Assert.Equal(5, result.ClippedPathCount);
        var page = PdfDocument.Open(document.ToByteArray()).Pages[0];
        var operators = Encoding.ASCII.GetString(page.GetContentData()).Split('\n');
        Assert.Equal(["30 20 20 20 re", "30 20 20 20 re", "20 20 10 10 re", "30 20 20 20 re", "40 40 20 20 re"], operators.Where(line => line is "30 20 20 20 re" or "20 20 10 10 re" or "40 40 20 20 re"));
        using var image = page.Render(new PdfRenderOptions { Dpi = 72, UseSystemFonts = false });
        AssertColor(Pixel(image, 50, 50), 255, 255, 255);
        AssertColor(Pixel(image, 35, 50), 0, 0, 0);
        AssertColor(Pixel(image, 65, 50), 0, 0, 0);
        AssertColor(Pixel(image, 50, 65), 0, 0, 0);
    }

    [Fact]
    public void Redact_ClipsAPathOnlyWithTheAreasItTouches()
    {
        // A rule across each area: a clip of all the areas for each rule would be 200 times longer
        var content = string.Concat(Enumerable.Range(0, 200).Select(i => string.Create(CultureInfo.InvariantCulture, $"0 {i} 200 1 re f ")));
        var document = CreateRedactionDocument(content);

        var result = document.Pages[0].Redact(Enumerable.Range(0, 200).Select(i => new PdfRectangle(50, i, 60, i + 1)), new PdfRedactionOptions { FillColor = null });

        Assert.Equal(200, result.ClippedPathCount);
        var page = PdfDocument.Open(document.ToByteArray()).Pages[0];
        Assert.HasCountLessThan(10 * content.Length, page.GetContentData());
        using var image = page.Render(new PdfRenderOptions { Dpi = 72, UseSystemFonts = false });
        Assert.All(Enumerable.Range(0, 200), y =>
        {
            AssertColor(Pixel(image, 55, y), 255, 255, 255);
            Assert.True(Pixel(image, 45, y).R < 200);
            Assert.True(Pixel(image, 65, y).R < 200);
        });
    }

    [Theory]
    [InlineData("0 0 m 200 200 l S")]
    [InlineData("q 0.7 0.7 -0.7 0.7 0 0 cm 0 -100 300 200 re f Q")]
    [InlineData("q 0 1 -1 0 200 0 cm 0 0 200 200 re f Q")]
    [InlineData("q 0 0 180 200 re W n /Sh1 sh Q")]
    [InlineData("/Sh1 sh")]
    public void Redact_APathDoesNotPaintInAnyAreaItTouches(string content)
    {
        var document = CreateRedactionDocument(content, "/Shading << /Sh1 << /ShadingType 2 /ColorSpace /DeviceGray /Coords [0 0 200 0] /Function << /FunctionType 2 /Domain [0 1] /C0 [0] /C1 [0.5] /N 1 >> /Extend [true true] >> >>");
        PdfRectangle[] areas = [new(10, 10, 30, 30), new(90, 90, 110, 110), new(170, 170, 195, 195), new(0, 150, 10, 160)];

        document.Pages[0].Redact(areas, new PdfRedactionOptions { FillColor = null });

        using var image = PdfDocument.Open(document.ToByteArray()).Pages[0].Render(new PdfRenderOptions { Dpi = 72, UseSystemFonts = false });
        foreach (var area in areas)
        {
            AssertColor(Pixel(image, (int)area.Left + 5, (int)area.Bottom + 5), 255, 255, 255);
        }

        Assert.True(Pixel(image, 60, 60).R < 200);
    }

    [Theory]
    [InlineData("1000000000 0 0 1000000000 0 0", true)] // The coordinates of the areas have more than six decimals
    [InlineData("0.0000001 0 0 0.0000001 0 0", true)] // The coordinates of the areas are larger than those that the renderer draws
    [InlineData("0 1000000000 -1000000000 0 200 0", true)]
    [InlineData("1000 0 0 0.000001 0 0", true)]
    [InlineData("1 4545311690170995969 0 10 2 0", false)] // Almost degenerate: the inverse of the matrix does not give the areas back
    [InlineData("1000000000 1000000000 1000000000 1000000001 0 0", false)]
    public void Redact_AMatrixThatLosesTheAreasPaintsNothingInThem(string matrix, bool isClipped)
    {
        // The path covers the page: its corners are the inverse of those of a larger rectangle
        var values = Array.ConvertAll(matrix.Split(' '), value => decimal.Parse(value, CultureInfo.InvariantCulture));
        var determinant = (values[0] * values[3]) - (values[1] * values[2]);
        var path = Corner(-100, -100) + " m " + Corner(300, -100) + " l " + Corner(300, 300) + " l " + Corner(-100, 300) + " l h";
        PdfRectangle[] areas = [new(20, 20, 60, 120), new(100, 100, 130, 150)];

        var (shadingResult, shadingPixel) = RedactContent("/Sh1 sh");
        Assert.Equal(1, shadingResult.RedactedShadingCount);
        Assert.Equal(isClipped, shadingPixel < 200);

        var (fillResult, fillPixel) = RedactContent(path + " f");
        Assert.Equal(isClipped ? (1, 0) : (0, 1), (fillResult.ClippedPathCount, fillResult.RemovedPathCount));
        if (isClipped && !matrix.Contains("0.000", StringComparison.Ordinal))
        {
            // The renderer does not draw the points of a path that a small scale makes too large
            Assert.True(fillPixel < 200);
        }

        // The path that is not painted anymore still clips
        RedactContent("q " + path + " W f /Sh1 sh Q");

        (PdfRedactionResult Result, byte PixelOutsideTheAreas) RedactContent(string content)
        {
            var document = CreateRedactionDocument(matrix + " cm " + content, "/Shading << /Sh1 << /ShadingType 2 /ColorSpace /DeviceGray /Coords [0 0 200 0] /Function << /FunctionType 2 /Domain [0 1] /C0 [0] /C1 [0.5] /N 1 >> /Extend [true true] >> >>");
            var result = document.Pages[0].Redact(areas, new PdfRedactionOptions { FillColor = null });

            using var image = PdfDocument.Open(document.ToByteArray()).Pages[0].Render(new PdfRenderOptions { Dpi = 72, UseSystemFonts = false });
            foreach (var area in areas)
            {
                for (var y = (int)area.Bottom + 1; y < area.Top - 1; y++)
                {
                    for (var x = (int)area.Left + 1; x < area.Right - 1; x++)
                    {
                        AssertColor(Pixel(image, x, y), 255, 255, 255);
                    }
                }
            }

            return (result, Pixel(image, 80, 80).R);
        }

        string Corner(decimal x, decimal y)
        {
            var (offsetX, offsetY) = (x - values[4], y - values[5]);
            return string.Create(CultureInfo.InvariantCulture, $"{((values[3] * offsetX) - (values[2] * offsetY)) / determinant:F12} {((values[0] * offsetY) - (values[1] * offsetX)) / determinant:F12}");
        }
    }

    [Theory]
    [InlineData(false, "q\nq\nq\n\nQ\nQ\nQ\n")]
    [InlineData(true, "q\nq\nq\n\nQ\nQ\nQ\n0 1 0 rg\n15 15 25 25 re\nf\n")]
    public void Redact_EndsTheStatesTheContentLeavesOpen(bool fill, string expected)
    {
        var document = CreateRedactionDocument("q q 20 20 10 10 re f");

        document.Pages[0].Redact([new PdfRectangle(15, 15, 40, 40)], new PdfRedactionOptions { FillColor = fill ? PdfColor.FromRgb(0, 1, 0) : null });

        Assert.Equal(expected, Encoding.ASCII.GetString(document.Pages[0].GetContentData()));
        Assert.Equal(expected, Encoding.ASCII.GetString(PdfDocument.Open(document.ToByteArray()).Pages[0].GetContentData()));
    }

    [Fact]
    public void Redact_PaintsTheAreasOverAContentThatDoesNotChange()
    {
        var document = CreateRedactionDocument("q 100 100 10 10 re f");

        document.Pages[0].Redact([new PdfRectangle(15, 15, 40, 40)], new PdfRedactionOptions { FillColor = PdfColor.FromRgb(0, 1, 0) });

        Assert.Equal("q\nq 100 100 10 10 re f\nQ\nQ\n0 1 0 rg\n15 15 25 25 re\nf\n", Encoding.ASCII.GetString(document.Pages[0].GetContentData()));
    }

    [Fact]
    public void Redact_ErasesThePixelsOfTheImagesUnderTheAreas()
    {
        using var pixels = new Image<Rgba32>(10, 10, new Rgba32(255, 0, 0, 255));
        var document = new PdfDocument();
        var page = document.Pages.Add(new PdfSize(200, 200));
        page.CreateContentBuilder().DrawImage(PdfImage.FromImage(pixels), 0, 0, 100, 100);
        page.CreateContentBuilder().AppendRawContent("q 50 0 0 50 120 120 cm BI /W 1 /H 1 /BPC 8 /CS /G /F /AHx ID 00> EI Q"u8);

        // The right half of the image, and the whole inline image
        var result = page.Redact([new PdfRectangle(50, 0, 200, 200)], new PdfRedactionOptions { FillColor = null });

        Assert.Equal(2, result.RedactedImageCount);
        var read = PdfDocument.Open(document.ToByteArray()).Pages[0];
        var images = read.GetImages();
        Assert.HasCount(1, images);
        using var image = read.Render(new PdfRenderOptions { UseSystemFonts = false, Dpi = 72 });
        AssertColor(Pixel(image, 25, 50), 255, 0, 0);
        AssertColor(Pixel(image, 75, 50), 255, 255, 255);
        AssertColor(Pixel(image, 140, 140), 255, 255, 255);
    }

    [Fact]
    public void Redact_RemovesTheAnnotationsAndTheFieldsUnderTheAreas()
    {
        var document = new PdfDocument();
        var page = document.Pages.Add(new PdfSize(200, 200));
        var note = page.Annotations.AddNote(new PdfPoint(20, 20), "secret");
        page.Annotations.AddLink(new PdfRectangle(150, 150, 190, 190), new Uri("https://example.com"));
        var field = document.Form.AddTextField(page, "ssn", new PdfRectangle(10, 50, 90, 70));
        field.Value = "123-45-6789";

        var result = page.Redact([new PdfRectangle(0, 0, 100, 100)]);

        Assert.Equal(2, result.RemovedAnnotationCount);
        var bytes = document.ToByteArray(new PdfSaveOptions { CompressStreams = false });
        var text = Encoding.Latin1.GetString(bytes);
        Assert.DoesNotContain("secret", text);
        Assert.DoesNotContain("123-45-6789", text);
        var read = PdfDocument.Open(bytes);
        Assert.HasCount(1, read.Pages[0].Annotations);
        Assert.Empty(read.Form.GetFields());
        Assert.NotNull(note);
    }

    [Fact]
    public void Redact_RemovesTheReplacementTextOfTheSequencesThatLoseContent()
    {
        var document = CreateRedactionDocument(
            "/Span << /ActualText (hidden) >> BDC BT /F1 10 Tf 10 10 Td (x) Tj ET EMC /Span /P1 BDC BT /F1 10 Tf 10 100 Td (y) Tj ET EMC /Span /P2 BDC BT /F1 10 Tf 150 150 Td (z) Tj ET EMC",
            "/Properties << /P1 << /ActualText (also hidden) >> /P2 << /ActualText (kept) >> >>");
        var page = document.Pages[0];

        page.Redact([new PdfRectangle(0, 0, 100, 120)]);

        var read = PdfDocument.Open(document.ToByteArray(new PdfSaveOptions { CompressStreams = false }));
        Assert.Equal("kept", read.Pages[0].ExtractText().Trim());
        var properties = read.Pages[0].Resources!.Get<PdfDictionary>(PdfNames.Properties)!;
        Assert.False(properties.ContainsKey(PdfName.Create("P1")));
        Assert.True(properties.ContainsKey(PdfName.Create("P2")));
        Assert.DoesNotContain("hidden", Encoding.Latin1.GetString(read.Pages[0].GetContentData()));
    }

    [Theory]
    [InlineData("/Span << /Contents (SECRET) /Private [(SECRET)] >> BDC BT /F1 10 Tf 10 10 Td (x) Tj ET EMC", "")]
    [InlineData("/Span /P1 BDC BT /F1 10 Tf 10 10 Td (x) Tj ET EMC", "/Properties << /P1 << /Private (SECRET) >> >>")]
    [InlineData("BT /F1 10 Tf 10 10 Td (x) Tj ET /Point << /Value (SECRET) >> DP", "")]
    [InlineData("BT /F1 10 Tf 10 10 Td (x) Tj ET /Point /P1 DP", "/Properties << /P1 << /Private (SECRET) >> >>")]
    [InlineData("BT /F1 10 Tf 10 10 Td (x) Tj ET BX (SECRET) foo EX", "")]
    [InlineData("BT /F1 10 Tf 10 10 Td (x) Tj ET (SECRET) q [(SECRET)] Q", "")]
    [InlineData("BT /F1 10 Tf 10 10 Td (x) Tj ET", "/XObject << /X1 << /Type /XObject /Subtype /Form /BBox [0 0 1 1] >> /X2 6 0 R >>")]
    [InlineData("/X2 Do", "/XObject << /X2 7 0 R >>")]
    public void Redact_RemovesTheStringsThatNothingShows(string content, string resources)
    {
        var document = CreateRedactionDocument(
            content + " BT /F1 10 Tf 10 150 Td (kept) Tj ET",
            resources,
            HandWrittenPdf.Stream("BT /F1 10 Tf 10 10 Td (SECRET) Tj ET", " /Type /XObject /Subtype /Form /BBox [0 0 100 100]"),
            HandWrittenPdf.Stream("BT /F1 10 Tf 10 10 Td (x) Tj ET", " /Type /XObject /Subtype /Form /BBox [0 0 100 100] /Name (SECRET) /LastModified (SECRET) /Private (SECRET) /Resources << /Font << /F1 4 0 R >> >>"));
        document.Pages[0].Dictionary[PdfName.Create("AF")] = new PdfArray(new PdfDictionary { [PdfNames.Type] = PdfName.Create("Filespec"), [PdfNames.F] = PdfString.FromText("SECRET") });

        document.Pages[0].Redact([new PdfRectangle(0, 0, 100, 100)], new PdfRedactionOptions { FillColor = null });

        var data = document.ToByteArray(new PdfSaveOptions { CompressStreams = false, UseObjectStreams = false });
        Assert.DoesNotContain("SECRET", Encoding.Latin1.GetString(data));
        Assert.Equal("kept", PdfDocument.Open(data).Pages[0].ExtractText().Trim());
    }

    [Fact]
    public void Redact_KeepsWhatIsNotRemoved()
    {
        // The structure of the sequence that loses content, the point of another content, and the form that an appearance paints with the resources of the page
        var document = CreateRedactionDocument(
            "/Span << /MCID 3 /Lang (en) /Private (hidden) >> BDC BT /F1 10 Tf 10 10 Td (x) Tj ET EMC /OC /G1 BDC BT /F1 10 Tf 10 10 Td (y) Tj ET EMC /Fm2 Do",
            "/Properties << /G1 8 0 R >> /XObject << /Fm1 6 0 R /Fm2 6 0 R /Appearance 7 0 R >>",
            HandWrittenPdf.Stream("/Point << /Value (point) >> DP BT /F1 10 Tf 10 150 Td (kept) Tj ET", " /Type /XObject /Subtype /Form /BBox [0 0 200 200]"),
            HandWrittenPdf.Stream("/Fm1 Do", " /Type /XObject /Subtype /Form /BBox [0 0 200 200]"),
            "<< /Type /OCG /Name (Layer) >>");
        document.Pages[0].Dictionary[PdfNames.Annots] = new PdfArray(new PdfDictionary
        {
            [PdfNames.Type] = PdfName.Create("Annot"),
            [PdfNames.Subtype] = PdfName.Create("Stamp"),
            [PdfNames.Rect] = PdfArray.FromNumbers(0, 100, 200, 200),
            [PdfName.Create("AP")] = new PdfDictionary { [PdfNames.N] = document.Pages[0].Resources!.Get<PdfDictionary>(PdfNames.XObject)![PdfName.Create("Appearance")]! },
        });

        document.Pages[0].Redact([new PdfRectangle(0, 0, 100, 50)], new PdfRedactionOptions { FillColor = null });

        var page = PdfDocument.Open(document.ToByteArray()).Pages[0];
        var content = Encoding.Latin1.GetString(page.GetContentData());
        Assert.Contains("/MCID 3", content);
        Assert.Contains("/Lang", content);
        Assert.DoesNotContain("hidden", content);
        Assert.Equal("OCG", page.Resources!.Get<PdfDictionary>(PdfNames.Properties)!.Get<PdfDictionary>(PdfName.Create("G1"))!.GetName(PdfNames.Type)?.Value);
        Assert.Equal("kept", page.ExtractText().Trim());
        Assert.True(page.Resources!.Get<PdfDictionary>(PdfNames.XObject)!.ContainsKey(PdfName.Create("Fm1")));
    }

    [Fact]
    public void Redact_KeepsThePathsAcrossTheOperatorsOfColors()
    {
        // The color is set between the rectangle and the operator that fills it
        var document = CreateRedactionDocument("20 20 20 20 re 1 0 0 rg f");

        var result = document.Pages[0].Redact([new PdfRectangle(0, 0, 100, 100)], new PdfRedactionOptions { FillColor = null });

        Assert.Equal(1, result.RemovedPathCount);
        Assert.DoesNotContain("20 20 20 20 re", Encoding.Latin1.GetString(PdfDocument.Open(document.ToByteArray()).Pages[0].GetContentData()));
    }

    [Theory]
    [InlineData("20 20 20 20 re /Sh1 sh 150 150 20 20 re f")]
    [InlineData("20 20 20 20 re BT ET f")]
    [InlineData("q 20 20 20 20 re /Sh1 sh Q q 150 150 20 20 re W n /Sh1 sh Q")]
    [InlineData("20 20 20 20 re W BT ET n 0 0 200 200 re f")]
    public void Redact_RemovesThePathsThatAnotherOperatorEnds(string content)
    {
        // The path is not painted by the operator that should: a reader can keep it for the next one
        var document = CreateRedactionDocument(content, "/Shading << /Sh1 << /ShadingType 2 /ColorSpace /DeviceGray /Coords [0 0 200 0] /Function << /FunctionType 2 /Domain [0 1] /C0 [0] /C1 [0] /N 1 >> >> >>");

        document.Pages[0].Redact([new PdfRectangle(10, 10, 50, 50)], new PdfRedactionOptions { FillColor = null });

        var page = PdfDocument.Open(document.ToByteArray()).Pages[0];
        Assert.DoesNotContain("20 20 20 20 re", Encoding.Latin1.GetString(page.GetContentData()));
        using var image = page.Render(new PdfRenderOptions { Dpi = 72, UseSystemFonts = false });
        AssertColor(Pixel(image, 30, 30), 255, 255, 255);
    }

    [Fact]
    public void Redact_RemovesTheReplacementTextOfAClippedPath()
    {
        // A label drawn as a path that crosses the area
        var document = CreateRedactionDocument("/Figure << /Alt (Secret label) >> BDC 50 50 100 20 re f EMC");

        var result = document.Pages[0].Redact([new PdfRectangle(0, 0, 100, 100)]);

        Assert.Equal(1, result.ClippedPathCount);
        var bytes = PdfDocument.Open(document.ToByteArray(new PdfSaveOptions { CompressStreams = false })).ToByteArray(new PdfSaveOptions { CompressStreams = false });
        Assert.DoesNotContain("Secret label", Encoding.Latin1.GetString(bytes));
    }

    [Fact]
    public void Redact_DoesNotWriteTheImagesOfTheResourcesThePageInherited()
    {
        // The resources are those of the page tree: the page has none of its own
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 /Resources << /XObject << /Im1 5 0 R >> >> >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Contents 4 0 R >>")
            .Add(4, HandWrittenPdf.Stream("q 50 0 0 50 0 0 cm /Im1 Do Q"))
            .Add(5, HandWrittenPdf.Stream("C0FFEE", " /Type /XObject /Subtype /Image /Width 1 /Height 1 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /ASCIIHexDecode"));
        var document = PdfDocument.Open(file.ToArray());

        document.Pages[0].Redact([new PdfRectangle(0, 0, 100, 100)]);

        var bytes = document.ToByteArray(new PdfSaveOptions { CompressStreams = false });
        Assert.DoesNotContain("C0FFEE", Encoding.Latin1.GetString(bytes));
        Assert.Empty(PdfDocument.Open(bytes).Pages[0].GetImages());
    }

    [Fact]
    public void Redact_ErasesOnlyThePixelsUnderTheAreaOfARotatedImage()
    {
        using var pixels = new Image<Rgba32>(100, 100, new Rgba32(255, 0, 0, 255));
        var document = new PdfDocument();
        var page = document.Pages.Add(new PdfSize(400, 400));

        // The image turned by 45 degrees around its lower-left corner, one pixel per point
        page.CreateContentBuilder().Translate(200, 50).Rotate(45).DrawImage(PdfImage.FromImage(pixels), 0, 0, 100, 100);

        // A 10 x 10 square on the image: its box in the pixels of the image is twice as large
        page.Redact([new PdfRectangle(195, 115, 205, 125)], new PdfRedactionOptions { FillColor = null });

        using var image = PdfDocument.Open(document.ToByteArray()).Pages[0].GetImages()[0].Decode()!;
        var erased = 0;
        for (var y = 0; y < image.Height; y++)
        {
            for (var x = 0; x < image.Width; x++)
            {
                if (image.Frames[0][x, y].A == 0)
                {
                    erased++;
                }
            }
        }

        Assert.True(erased is > 100 and < 170, $"{erased} pixels erased");
    }

    [Theory]
    [InlineData("200 0 0 1000000000000000000 0 0", 1)]
    [InlineData("200 0 0 10000000000000000000 0 0", 1)]
    [InlineData("200 0 0 10000000000000000000 0 -5000000000000000000", 2)]
    [InlineData("200 0 0 -10000000000000000000 0 5000000000000000000", 2)]
    public void Redact_ErasesThePixelUnderAnAreaThatIsLessThanThePrecisionOfItsPosition(string matrix, int erasedRows)
    {
        // The area is on the first column of the image. Its top and its bottom are at the same position in the rows
        var document = CreateRedactionDocument($"q {matrix} cm BI /W 2 /H 2 /CS /G /BPC 8 /F /AHx ID 10203040> EI Q");

        var result = document.Pages[0].Redact([new PdfRectangle(20, 50, 60, 150)], new PdfRedactionOptions { FillColor = null });

        Assert.Equal(1, result.RedactedImageCount);
        using var image = PdfDocument.Open(document.ToByteArray()).Pages[0].GetImages()[0].Decode()!;
        Assert.Equal(erasedRows, Enumerable.Range(0, 2).Count(y => image.Frames[0][0, y].A == 0));
        Assert.All(Enumerable.Range(0, 2), y => image.Frames[0][1, y].A == 255);
    }

    [Theory]
    [InlineData(50, -5, 10, 100, 20, 10, 30, 40, 50, 80)]

    // The sides of the area cross the boundaries of the rows on whole pixels every 3 rows (x = column + 10 - row / 3,
    // y = 30 - row), and its top and bottom are boundaries of rows
    [InlineData(40, 0, 10, 30, 0, 0, 15, 6, 31, 21)]
    public void Redact_ErasesThePixelsUnderTheAreaOfASkewedImage(double a, double b, double c, double d, double e, double f, double left, double bottom, double right, double top)
    {
        // A skewed image of 40 x 30 pixels: the area is a parallelogram in the pixels of the image, and its box is larger
        const int Width = 40;
        const int Height = 30;
        var matrix = new PdfMatrix(a, b, c, d, e, f);
        var area = new PdfRectangle(left, bottom, right, top);
        var document = CreateRedactionDocument(string.Create(CultureInfo.InvariantCulture, $"q {matrix.A} {matrix.B} {matrix.C} {matrix.D} {matrix.E} {matrix.F} cm BI /W {Width} /H {Height} /CS /G /BPC 8 /F /AHx ID {new string('F', 2 * Width * Height)}> EI Q"));

        document.Pages[0].Redact([area], new PdfRedactionOptions { FillColor = null });

        using var image = PdfDocument.Open(document.ToByteArray()).Pages[0].GetImages()[0].Decode()!;
        var inside = 0;
        var overlapping = 0;
        var outside = 0;
        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++)
            {
                // The corners of the cell of the pixel in the page: (0, 0) is the lower-left corner of the last row
                PdfPoint[] corners = [Transform(x, y + 1), Transform(x + 1, y + 1), Transform(x + 1, y), Transform(x, y)];
                var isErased = image.Frames[0][x, y].A == 0;
                if (corners.All(IsStrictlyInside))
                {
                    Assert.True(isErased, $"The pixel ({x}, {y}) inside the area is not erased");
                    inside++;
                }
                else if (corners.All(corner => corner.X < area.Left) || corners.All(corner => corner.X > area.Right) || corners.All(corner => corner.Y < area.Bottom) || corners.All(corner => corner.Y > area.Top))
                {
                    // A cell that only touches the area along a side or at a corner is not checked: the rounding of the
                    // inverse matrix can erase it, which shows nothing more than keeping it
                    Assert.False(isErased, $"The pixel ({x}, {y}) outside the area is erased");
                    outside++;
                }
                else if (Enumerable.Range(0, 64).Any(i => IsStrictlyInside(Transform(x + (((i % 8) + 0.5) / 8), y + (((i / 8) + 0.5) / 8)))))
                {
                    // A cell partly under the area: the part under the area must not stay readable
                    Assert.True(isErased, $"The pixel ({x}, {y}) partly under the area is not erased");
                    overlapping++;
                }
            }
        }

        Assert.True(inside > 0 && overlapping > 0 && outside > 0, $"{inside} pixels inside the area, {overlapping} pixels partly under it, {outside} pixels outside");

        bool IsStrictlyInside(PdfPoint point) => point.X > area.Left && point.X < area.Right && point.Y > area.Bottom && point.Y < area.Top;

        // A point of the grid of the pixels in the page: the unit square of the image has the last row at the bottom
        PdfPoint Transform(double column, double row)
        {
            var u = column / Width;
            var v = 1 - (row / Height);
            return new((matrix.A * u) + (matrix.C * v) + matrix.E, (matrix.B * u) + (matrix.D * v) + matrix.F);
        }
    }

    [Fact]
    public void Redact_PaintsTheAreasWithTheFillColor()
    {
        var document = CreateRedactionDocument("BT /F1 10 Tf 10 10 Td (x) Tj ET");

        document.Pages[0].Redact([new PdfRectangle(100, 100, 150, 150)], new PdfRedactionOptions { FillColor = PdfColor.FromRgb(0, 1, 0) });

        using var image = PdfDocument.Open(document.ToByteArray()).Pages[0].Render(new PdfRenderOptions { UseSystemFonts = false, Dpi = 72 });
        AssertColor(Pixel(image, 125, 125), 0, 255, 0);
        AssertColor(Pixel(image, 175, 175), 255, 255, 255);
    }

    [Theory]
    [InlineData("BT /F1 10 Tf -6 Tc 10 100 Td (SECRET) Tj ET", 6)]
    [InlineData("BT /F1 10 Tf -20 Tc 82 100 Td (SECRET) Tj ET", 2)]
    [InlineData("BT /F1 10 Tf 10 100 Td [(S) 600 (E)] TJ ET", 2)]
    public void Redact_RemovesTheGlyphsWhoseAdvanceIsShorterThanWhatTheyPaint(string content, int expected)
    {
        var document = CreateRedactionDocument(content, "/Font << /F1 6 0 R >>", "<< /Type /Font /Subtype /Type1 /BaseFont /Courier >>");

        var result = document.Pages[0].Redact([new PdfRectangle(12, 97, 15, 110)]);

        Assert.Equal(expected, result.RemovedGlyphCount);
        if (expected == 6)
        {
            Assert.Equal("", PdfDocument.Open(document.ToByteArray()).Pages[0].ExtractText().Trim());
        }
    }

    [Fact]
    public void Redact_ReadsTheSpacingsOfAQuoteOperatorWithTooManyOperandsAsTheRenderer()
    {
        // The word spacing is 1 and the character spacing 0
        var document = CreateRedactionDocument("BT /F1 10 Tf 14 TL 10 150 Td 1 0 -260 (xx) \" ET");
        var glyph = document.Pages[0].ExtractTextLayout().Lines[0].Glyphs[^1].Bounds;

        var result = document.Pages[0].Redact([glyph]);

        Assert.True(result.RemovedGlyphCount > 0);
        Assert.NotEqual("xx", PdfDocument.Open(document.ToByteArray()).Pages[0].ExtractText().Trim());
    }

    [Theory]
    [InlineData("0 Tr 1 w", 0)]
    [InlineData("1 Tr 1 w", 0)]
    [InlineData("1 Tr 8 w", 1)]
    [InlineData("2 Tr 8 w", 1)]
    public void Redact_RemovesTheGlyphsWhoseStrokeTouchesAnArea(string state, int expected)
    {
        var document = CreateRedactionDocument($"BT /F1 20 Tf {state} 100 100 Td (l) Tj ET");

        // 3 points at the left of the glyph, from x = 101
        var result = document.Pages[0].Redact([new PdfRectangle(97.5, 105, 98.5, 110)]);

        Assert.Equal(expected, result.RemovedGlyphCount);
    }

    [Theory]
    [InlineData("0 0 d0 -500 0 400 400 re f", 1)]
    [InlineData("0 0 d0 0 0 400 400 re f", 0)]
    [InlineData("0 0 d0 -400 0 m 400 0 l n 0 0 400 400 re f", 0)]
    [InlineData("0 0 d0 q 400 0 0 400 -500 0 cm BI /W 1 /H 1 /CS /G /BPC 8 ID a EI Q", 1)]
    [InlineData("0 0 -500 0 400 400 d1 /Sh1 sh", 1)]
    [InlineData("0 0 100 0 400 400 d1 /Sh1 sh", 0)]
    [InlineData("0 0 d0 /Sh1 sh", 1)]
    public void Redact_RemovesTheType3GlyphsThatPaintInAnArea(string procedure, int expected)
    {
        var document = CreateRedactionDocument(
            "BT /F1 20 Tf 100 100 Td (a) Tj ET",
            "/Font << /F1 6 0 R >>",
            "<< /Type /Font /Subtype /Type3 /FontBBox [0 0 0 0] /FontMatrix [0.001 0 0 0.001 0 0] /Encoding << /Differences [97 /a] >> /CharProcs << /a 7 0 R >> /FirstChar 97 /LastChar 97 /Widths [500] /Resources << >> >>",
            HandWrittenPdf.Stream(procedure));

        // At the left of the origin of the glyph
        var result = document.Pages[0].Redact([new PdfRectangle(91, 101, 97, 104)]);

        Assert.Equal(expected, result.RemovedGlyphCount);
    }

    [Fact]
    public void Redact_FindsTheResourcesThatRetainTheRemovedContent()
    {
        static PdfDocument Create() => CreateRedactionDocument(
            "q 1 0 0 1 10 10 cm /Fm1 Do Q q 1 0 0 1 10 100 cm /Fm1 Do Q",
            "/XObject << /Fm1 6 0 R >>",
            HandWrittenPdf.Stream("BT /F1 10 Tf 0 0 Td (SECRET) Tj ET", " /Type /XObject /Subtype /Form /BBox [0 0 200 20] /Resources << /Font << /F1 4 0 R >> >>"));

        var area = new PdfRectangle(0, 0, 200, 50);
        var document = Create();

        #region Pdf_RedactRetainedResources
        var result = document.Pages[0].Redact([area]);

        // The form is painted a second time, outside the area: its content is still in the saved file
        var retained = result.FindRetainedResources();
        #endregion

        Assert.Equal(6, result.RemovedGlyphCount);
        Assert.Equal(6, Assert.Single(retained).ObjectNumber);
        Assert.Contains("SECRET", Encoding.Latin1.GetString(document.ToByteArray(new PdfSaveOptions { CompressStreams = false })), StringComparison.Ordinal);

        document = Create();
        result = document.Pages[0].Redact([area, new PdfRectangle(0, 90, 200, 120)]);
        Assert.Empty(result.FindRetainedResources());
        Assert.DoesNotContain("SECRET", Encoding.Latin1.GetString(document.ToByteArray(new PdfSaveOptions { CompressStreams = false })), StringComparison.Ordinal);
    }

    [Fact]
    public void Redact_FindsTheContentStreamsThatOtherPagesShare()
    {
        var document = CreateRedactionDocument("BT /F1 10 Tf 10 10 Td (SECRET) Tj ET");
        document.Pages.Duplicate(0);
        var area = new PdfRectangle(0, 0, 200, 50);

        var first = document.Pages[0].Redact([area]);
        Assert.Single(first.FindRetainedResources());

        document.Pages[1].Redact([area]);
        Assert.Empty(first.FindRetainedResources());
    }

    [Fact]
    public void Redact_ABatchRemovesTheInheritedResourcesWhenTheLastPageIsRedacted()
    {
        static PdfDocument Create()
        {
            var file = new HandWrittenPdf()
                .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
                .Add(2, "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 /MediaBox [0 0 200 200] /Resources << /XObject << /Im1 6 0 R >> >> >>")
                .Add(5, HandWrittenPdf.Stream("q 50 0 0 50 0 0 cm /Im1 Do Q"))
                .Add(6, HandWrittenPdf.Stream("C0FFEE", " /Type /XObject /Subtype /Image /Width 1 /Height 1 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /ASCIIHexDecode"));
            for (var i = 3; i <= 4; i++)
            {
                file.Add(i, "<< /Type /Page /Parent 2 0 R /Contents 5 0 R >>");
            }

            return PdfDocument.Open(file.ToArray());
        }

        var document = Create();
        document.Pages[0].Annotations.AddRedaction([new PdfRectangle(0, 0, 100, 100)]);
        document.ApplyRedactions();
        Assert.Single(PdfDocument.Open(document.ToByteArray()).Pages[1].GetImages());

        document = Create();
        foreach (var page in document.Pages)
        {
            page.Annotations.AddRedaction([new PdfRectangle(0, 0, 100, 100)]);
        }

        Assert.Equal(2, document.ApplyRedactions());
        Assert.DoesNotContain("C0FFEE", Encoding.Latin1.GetString(document.ToByteArray(new PdfSaveOptions { CompressStreams = false })), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Redact_KeepsTheResourcesOfAPageThatIsTheParentOfTheRedactedPage(bool batch)
    {
        // The parent of the first page is the second page, which has resources of its own
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 /MediaBox [0 0 200 200] >>")
            .Add(3, "<< /Type /Page /Parent 4 0 R /Contents 5 0 R >>")
            .Add(4, "<< /Type /Page /Parent 2 0 R /Contents 5 0 R /Resources << /XObject << /Im1 6 0 R >> >> >>")
            .Add(5, HandWrittenPdf.Stream("q 50 0 0 50 0 0 cm /Im1 Do Q"))
            .Add(6, HandWrittenPdf.Stream("C0FFEE", " /Type /XObject /Subtype /Image /Width 1 /Height 1 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /ASCIIHexDecode"));
        var document = PdfDocument.Open(file.ToArray());
        if (batch)
        {
            document.Pages[0].Annotations.AddRedaction([new PdfRectangle(0, 0, 100, 100)]);
            Assert.Equal(1, document.ApplyRedactions());
        }
        else
        {
            document.Pages[0].Redact([new PdfRectangle(0, 0, 100, 100)]);
        }

        var read = PdfDocument.Open(document.ToByteArray());
        Assert.Empty(read.Pages[0].GetImages());
        Assert.Single(read.Pages[1].GetImages());
    }

    [Fact]
    public void GetImages_CountsTheSameImagesOfAForm()
    {
        // The images of a form have the operator of the page that paints the form: the ordinal is among the same images
        var document = new PdfDocument();
        using var source = new Image<Rgb24>(1, 1);
        var image = PdfImage.FromImage(source);
        var form = document.CreateForm(new PdfRectangle(0, 0, 100, 100));
        const string InlineImage = "BI /W 1 /H 1 /BPC 8 /CS /G ID {0} EI ";
        form.CreateContentBuilder().AppendRawContent(Encoding.ASCII.GetBytes(string.Concat("ABAAB".Select(c => InlineImage.Replace("{0}", c.ToString(), StringComparison.Ordinal))))).DrawImage(image, 0, 0, 10, 10).DrawImage(image, 10, 0, 10, 10);
        document.Pages.Add(new PdfSize(100, 100)).CreateContentBuilder().DrawForm(form).DrawForm(form);

        var images = document.Pages[0].GetImages();

        Assert.Equal([0, 0, 1, 2, 1, 0, 1, 0, 0, 1, 2, 1, 0, 1], images.Select(occurrence => occurrence.Ordinal));
        Assert.HasCount(2, images.Select(occurrence => occurrence.OperationIndex).Distinct());
    }

    [Fact]
    public void GetImages_ManyInlineImagesOfAForm()
    {
        // 50,000 images of 1,000 bytes painted by one operator: comparing them with each other would read 1 TB
        const int Count = 50_000;
        var document = new PdfDocument();
        var form = document.CreateForm(new PdfRectangle(0, 0, 100, 100));
        form.CreateContentBuilder().AppendRawContent(Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("BI /W 40 /H 25 /BPC 8 /CS /G ID " + new string('A', 1000) + " EI ", Count))));
        document.Pages.Add(new PdfSize(100, 100)).CreateContentBuilder().DrawForm(form);

        var images = document.Pages[0].GetImages();

        Assert.HasCount(Count, images);
        Assert.Equal(Count - 1, images[^1].Ordinal);
    }

    [Theory]
    [InlineData(10, false)]
    [InlineData(10, true)]
    [InlineData(22, false)]
    [InlineData(22, true)]
    public void GetImages_FormsThatPaintTheNextOneTwice(int depth, bool isCycle)
    {
        // The forms are painted 2^depth times: their number is bounded, even when they paint no image
        var objects = new List<string>();
        for (var i = 1; i < depth; i++)
        {
            objects.Add(HandWrittenPdf.Stream("/X Do /X Do", $" /Type /XObject /Subtype /Form /BBox [0 0 9 9] /Resources << /XObject << /X {6 + i} 0 R >> >>"));
        }

        objects.Add(HandWrittenPdf.Stream("/X Do", $" /Type /XObject /Subtype /Form /BBox [0 0 9 9] /Resources << /XObject << {(isCycle ? "/X 6 0 R" : "")} >> >>"));
        var page = CreateRedactionDocument("/X Do", "/XObject << /X 6 0 R >>", [.. objects]).Pages[0];

        if (depth is 10)
        {
            Assert.Empty(page.GetImages());
        }
        else
        {
            Assert.Throws<PdfResourceLimitException>(() => page.GetImages());
        }
    }

    [Fact]
    public void GetImages_ManyFormsOfAPage()
    {
        const int Count = 200_000;
        var page = CreateRedactionDocument(
            string.Concat(Enumerable.Repeat("/X Do\n", Count)) + "/Im1 Do",
            "/XObject << /X 6 0 R /Im1 7 0 R >>",
            HandWrittenPdf.Stream("0 0 9 9 re f", " /Type /XObject /Subtype /Form /BBox [0 0 9 9]"),
            HandWrittenPdf.Stream("FF", " /Type /XObject /Subtype /Image /Width 1 /Height 1 /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /ASCIIHexDecode")).Pages[0];

        Assert.Equal(Count, Assert.Single(page.GetImages()).OperationIndex);
    }

    [Fact]
    public void GetImages_ReadsTheLastOperandsAsTheRenderer()
    {
        var page = CreateRedactionDocument(
            "q 7 50 0 0 50 10 20 cm 7 /Im1 Do Q",
            "/XObject << /Im1 6 0 R >>",
            HandWrittenPdf.Stream("FF", " /Type /XObject /Subtype /Image /Width 1 /Height 1 /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /ASCIIHexDecode")).Pages[0];

        Assert.Equal(new PdfRectangle(10, 20, 60, 70), Assert.Single(page.GetImages()).Bounds);
    }

    [Fact]
    public void GetImages_ThrowsWhenTheListWouldNotBeComplete()
    {
        static PdfPage Create(int count) => CreateRedactionDocument(
            string.Concat(Enumerable.Repeat("/Im1 Do\n", count)),
            "/XObject << /Im1 6 0 R >>",
            HandWrittenPdf.Stream("FF", " /Type /XObject /Subtype /Image /Width 1 /Height 1 /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /ASCIIHexDecode")).Pages[0];

        Assert.HasCount(100_000, Create(100_000).GetImages());
        Assert.Throws<PdfResourceLimitException>(() => Create(100_001).GetImages());
        Assert.Throws<PdfResourceLimitException>(() => PdfPageElements.Create(Create(100_001)));
    }

    [Theory]
    [InlineData(32, true)]
    [InlineData(33, false)]
    public void GetImages_ThrowsWhenTheFormsAreNestedTooDeep(int depth, bool isComplete)
    {
        var objects = new List<string>();
        for (var i = 1; i <= depth; i++)
        {
            objects.Add(HandWrittenPdf.Stream("/X Do", $" /Type /XObject /Subtype /Form /BBox [0 0 9 9] /Resources << /XObject << /X {6 + i} 0 R >> >>"));
        }

        objects.Add(HandWrittenPdf.Stream("FF", " /Type /XObject /Subtype /Image /Width 1 /Height 1 /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /ASCIIHexDecode"));
        var page = CreateRedactionDocument("/X Do", "/XObject << /X 6 0 R >>", [.. objects]).Pages[0];

        if (isComplete)
        {
            Assert.Single(page.GetImages());
        }
        else
        {
            Assert.Throws<PdfResourceLimitException>(() => page.GetImages());
        }
    }

    [Fact]
    public void Redact_ARedactedDocumentCannotBeSavedIncrementally()
    {
        var document = CreateRedactionDocument("BT /F1 10 Tf 10 10 Td (x) Tj ET");

        document.Pages[0].Redact([new PdfRectangle(0, 0, 50, 50)]);

        Assert.Throws<InvalidOperationException>(() => document.SaveIncremental(new MemoryStream()));
    }

    [Fact]
    public void Redact_DoesNotChangeThePageWhenAContentStreamCannotBeDecoded()
    {
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Contents 4 0 R >>")
            .Add(4, HandWrittenPdf.Stream("not flate data", " /Filter /FlateDecode"));
        var document = PdfDocument.Open(file.ToArray());
        var contents = document.Pages[0].Dictionary[PdfNames.Contents];

        Assert.Throws<InvalidPdfContentException>(() => document.Pages[0].Redact([new PdfRectangle(0, 0, 50, 50)]));

        Assert.Same(contents, document.Pages[0].Dictionary[PdfNames.Contents]);
    }

    private static Rgba32 Pixel(Image<Rgba32> image, int x, int y) => image.Frames[0][x, image.Height - 1 - y];

    private static void AssertColor(Rgba32 pixel, int r, int g, int b, int tolerance = 2)
    {
        Assert.True(Math.Abs(pixel.R - r) <= tolerance && Math.Abs(pixel.G - g) <= tolerance && Math.Abs(pixel.B - b) <= tolerance, $"The pixel is ({pixel.R}, {pixel.G}, {pixel.B}), not ({r}, {g}, {b})");
    }

    [Fact]
    public void PagesAreArrangedNUp()
    {
        var source = new PdfDocument();
        var font = PdfFont.GetStandardFont(PdfStandardFont.Helvetica);
        for (var i = 1; i <= 5; i++)
        {
            source.Pages.Add(PdfSize.A5).CreateContentBuilder().DrawText("Page " + i.ToString(CultureInfo.InvariantCulture), font, 20, 50, 500);
        }

        source.Pages[1].Rotation = 90;

        #region Pdf_NUp
        var sheets = PdfImposition.CreateNUp(source, new PdfNUpOptions { Columns = 2, Rows = 2, SheetSize = PdfSize.A4, Margin = 20, Spacing = 10, DrawBorders = true });
        #endregion

        Assert.HasCount(2, sheets.Pages);
        Assert.Equal(PdfSize.A4.Width, sheets.Pages[0].MediaBox.Width);
        var read = PdfDocument.Open(sheets.ToByteArray());
        var words = read.Pages[0].ExtractTextLayout().Lines.Where(line => line.Glyphs[0].Angle == 0).SelectMany(line => line.Words).ToList();
        Assert.Equal(["1", "3", "4"], words.Where(word => word.Text != "Page").Select(word => word.Text).Order(StringComparer.Ordinal));
        Assert.Equal("Page 5", read.Pages[1].ExtractText());

        // The first page is in the top left cell, the fourth in the bottom right one
        var page1 = words.Single(word => word.Text == "1").Bounds;
        var page4 = words.Single(word => word.Text == "4").Bounds;
        Assert.True(page1.Left < 297 && page1.Bottom > 421);
        Assert.True(page4.Left > 297 && page4.Bottom < 421);

        // Right to left: the first page on the right
        var rightToLeft = PdfImposition.CreateNUp(source, new PdfNUpOptions { Columns = 2, Order = PdfNUpOrder.HorizontalRightToLeft });
        var first = PdfDocument.Open(rightToLeft.ToByteArray()).Pages[0].ExtractTextLayout().Lines.SelectMany(line => line.Words).Single(word => word.Text == "1").Bounds;
        Assert.True(first.Left > PdfSize.A5.Width);
        Assert.Equal(PdfSize.A5.Width * 2, rightToLeft.Pages[0].MediaBox.Width, 0.001);
    }

    [Fact]
    public void ScannedSpreadsAreSplit()
    {
        var document = new PdfDocument();
        var font = PdfFont.GetStandardFont(PdfStandardFont.Helvetica);
        document.Pages.Add(PdfSize.A5).CreateContentBuilder().DrawText("Cover", font, 20, 50, 500);
        var spread = document.Pages.Add(PdfSize.A4.ToLandscape());
        spread.CreateContentBuilder().DrawText("Left", font, 20, 50, 300).DrawText("Right", font, 20, 500, 300);
        var rotated = document.Pages.Add(PdfSize.A4);
        rotated.Rotation = 90;
        rotated.CreateContentBuilder().DrawText("Bottom", font, 20, 100, 100).DrawText("Top", font, 20, 100, 700);

        #region Pdf_SplitSpreads
        var count = PdfImposition.SplitSpreads(document);
        #endregion

        Assert.Equal(2, count);
        var read = PdfDocument.Open(document.ToByteArray());
        Assert.Equal(["Cover", "Left", "Right", "Bottom", "Top"], read.Pages.Select(Visible));
        var crop = read.Pages[1].CropBox;
        Assert.Equal(0, crop.Left);
        Assert.Equal(PdfSize.A4.Height / 2, crop.Right, 0.001);
        Assert.Equal(PdfSize.A4.Width, crop.Top, 0.001);
        Assert.Equal(PdfSize.A4.Height / 2, read.Pages[2].DisplaySize.Width, 0.001);

        static string Visible(PdfPage page)
        {
            var crop = page.CropBox;
            return string.Join(" ", page.ExtractTextLayout().Lines.SelectMany(line => line.Words).Where(word => word.Bounds.Left >= crop.Left - 1 && word.Bounds.Right <= crop.Right + 1 && word.Bounds.Bottom >= crop.Bottom - 1 && word.Bounds.Top <= crop.Top + 1).Select(word => word.Text));
        }
    }

    [Theory]
    [InlineData("[3 0 R]", "Kids: 3 A B")]
    [InlineData("[3 0 R 9 0 R]", "Kids: 3 A B 9")]
    [InlineData("[3 0 R null]", "Kids: 3 A B null")]
    public void AppendedPagesFollowTheLastPage(string kids, string expected)
    {
        // The kids after the last page that are not pages are kept
        var document = PdfDocument.Open(new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids " + kids + " /Count 1 /MediaBox [0 0 100 100] >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R >>")
            .ToArray());
        var a = document.Pages.Add(PdfSize.A4).Reference;
        var b = document.Pages.Add(PdfSize.A4).Reference;

        var names = document.Pages[0].Dictionary.Get<PdfDictionary>(PdfNames.Parent)!.Get<PdfArray>(PdfNames.Kids)!
            .Select(kid => kid.Equals(a) ? "A" : kid.Equals(b) ? "B" : kid is PdfReference reference ? reference.ObjectNumber.ToString(System.Globalization.CultureInfo.InvariantCulture) : "null");
        Assert.Equal(expected, "Kids: " + string.Join(' ', names));
        Assert.Equal([a, b], document.Pages.Skip(1).Select(page => page.Reference));
        Assert.HasCount(3, PdfDocument.Open(document.ToByteArray()).Pages);
    }

    [Theory]
    [InlineData("/BaseState /ON /OFF [6 0 R]")]
    [InlineData("/BaseState /OFF /ON [7 0 R]")]
    public void TheLayersOfImportedPagesKeepTheirState(string configuration)
    {
        var source = OpenLayers(configuration);
        var other = OpenLayers("/ON [6 0 R 7 0 R]");
        var target = new PdfDocument();
        target.Pages.Add(new PdfSize(100, 100));
        target.OptionalContent.AddGroup("Own", visible: false);
        target.Pages.Add(source.Pages[0]);
        target.Pages.Add(source.Pages[0]);
        target.Pages.Add(other.Pages[0]);

        foreach (var document in new[] { PdfImposition.CreateNUp(source, new PdfNUpOptions { Columns = 1, Rows = 1 }), target })
        {
            var read = PdfDocument.Open(document.ToByteArray());
            var page = read.Pages[document == target ? 1 : 0];
            using var image = Rendering.PdfRenderer.RenderPage(page, new Rendering.PdfRenderOptions { Dpi = 72 });
            Assert.Equal(255, image.Frames[0][25, 50].G); // The hidden layer
            Assert.Equal(0, image.Frames[0][75, 50].G); // The visible layer
            Assert.Equal(document == target ? 5 : 2, read.OptionalContent.Groups.Count);
            using var alternate = Rendering.PdfRenderer.RenderPage(page, new Rendering.PdfRenderOptions { Dpi = 72, OptionalContentConfiguration = "Alternate" });
            Assert.Equal(0, alternate.Frames[0][25, 50].G);
            Assert.Equal(255, alternate.Frames[0][75, 50].G);
        }

        Assert.Equal([false, false, true, true, true], target.OptionalContent.Groups.Select(group => group.IsVisible));
        Assert.Equal(["Own", "Hidden", "Visible", "Hidden", "Visible"], target.OptionalContent.Groups.Select(group => group.Name));
        Assert.HasCount(3, target.OptionalContent.DefaultConfiguration!.Dictionary.Get<PdfArray>(PdfName.Create("Order"))!);

        static PdfDocument OpenLayers(string configuration) => PdfDocument.Open(new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R /OCProperties << /OCGs [6 0 R 7 0 R] /D << " + configuration + " /Order [[(Layers) 6 0 R 7 0 R]] >> /Configs [<< /Name (Alternate) /BaseState /OFF /ON [6 0 R] >>] >> >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Resources << /Properties << /A 6 0 R /B 7 0 R >> >> /Contents 4 0 R >>")
            .Add(4, HandWrittenPdf.Stream("1 0 0 rg /OC /A BDC 0 0 50 100 re f EMC /OC /B BDC 50 0 50 100 re f EMC"))
            .Add(6, "<< /Type /OCG /Name (Hidden) >>")
            .Add(7, "<< /Type /OCG /Name (Visible) >>")
            .ToArray());
    }

    [Theory]
    [InlineData("/Sh1 sh", 1)]
    [InlineData("q 0 0 100 100 re W n /Sh1 sh Q", 1)]
    [InlineData("q 60 0 30 100 re W n /Sh1 sh Q", 0)] // Clipped out of the area
    [InlineData("q 60 0 30 100 re W n Q /Sh1 sh", 1)] // The clip is restored
    [InlineData("q 60 0 (a) 100 re W n /Sh1 sh Q", 1)] // The clip is not known
    [InlineData("q 2 0 0 2 0 0 cm /Sh1 sh Q", 1)]
    [InlineData("q 10 10 20 20 re W n /Sh1 sh Q", 1)] // Inside the area
    [InlineData("/Fm Do", 1)]
    public void ShadingsAreRedacted(string content, int count)
    {
        var document = PdfDocument.Open(new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Resources << /Shading << /Sh1 5 0 R >> /XObject << /Fm 6 0 R >> >> /Contents 4 0 R >>")
            .Add(4, HandWrittenPdf.Stream(content))
            .Add(5, "<< /ShadingType 2 /ColorSpace /DeviceRGB /Coords [0 0 100 0] /Extend [true true] /Function << /FunctionType 2 /Domain [0 1] /C0 [1 0 0] /C1 [1 0 0] /N 1 >> >>")
            .Add(6, HandWrittenPdf.Stream("/Sh1 sh", " /Type /XObject /Subtype /Form /BBox [0 0 100 100] /Resources << /Shading << /Sh1 5 0 R >> >>"))
            .ToArray());
        using var before = Rendering.PdfRenderer.RenderPage(document.Pages[0], new Rendering.PdfRenderOptions { Dpi = 72 });

        var result = document.Pages[0].Redact([new PdfRectangle(0, 0, 50, 100)], new PdfRedactionOptions { FillColor = null });

        Assert.Equal(count, result.RedactedShadingCount);
        Assert.Equal(count > 0, result.HasChanges);
        using var after = Rendering.PdfRenderer.RenderPage(PdfDocument.Open(document.ToByteArray()).Pages[0], new Rendering.PdfRenderOptions { Dpi = 72 });
        for (var x = 0; x < 100; x++)
        {
            if (x is not (49 or 50))
            {
                Assert.Equal(x < 50 ? 255 : before.Frames[0][x, 50].G, after.Frames[0][x, 50].G);
            }
        }
    }

    [Fact]
    public void Example_ReplaceText()
    {
        var document = new PdfDocument();
        var font = PdfFont.GetStandardFont(PdfStandardFont.Helvetica);
        document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawText("Status: Draft", font, 12, 72, 720);
        document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawText("This Draft is confidential", font, 12, 72, 720);

        #region Pdf_ReplaceText
        // Shows another text in place of every occurrence, in the same font and size
        var result = document.ReplaceText("Draft", "Final");
        var edited = PdfDocument.Open(document.ToByteArray());

        Assert.Equal(2, result.ReplacedCount);
        Assert.Equal("Status: Final", edited.Pages[0].ExtractText());
        #endregion

        Assert.Empty(result.SkippedMatches);
        Assert.Equal("This Final is confidential", edited.Pages[1].ExtractText());
    }

    [Fact]
    public void Example_ReplaceTextGroups()
    {
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawText("Total: 120 EUR", PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 12, 72, 720);

        #region Pdf_ReplaceTextGroups
        // The replacement refers to the groups of the regular expression
        var pattern = new Regex(@"(?<amount>[0-9]+) EUR", RegexOptions.None, TimeSpan.FromSeconds(1));
        document.ReplaceText(pattern, "${amount} USD");
        #endregion

        Assert.Equal("Total: 120 USD", PdfDocument.Open(document.ToByteArray()).Pages[0].ExtractText());
    }

    [Fact]
    public void ReplaceText_KeepsTheFollowingGlyphsInPlace()
    {
        var document = CreateRedactionDocument("BT /F1 10 Tf 10 100 Td (Hello world) Tj ET");
        var w = FindGlyph(document.Pages[0], "w").Origin;

        var result = document.Pages[0].ReplaceText("Hello", "Hi");

        Assert.Equal(1, result.ReplacedCount);
        var read = PdfDocument.Open(document.ToByteArray()).Pages[0];
        Assert.Equal("Hi world", Regex.Replace(read.ExtractText(), " +", " ", RegexOptions.None, TimeSpan.FromSeconds(1)));
        Assert.Equal(w.X, FindGlyph(read, "w").Origin.X, 0.001);
        Assert.Equal(10, FindGlyph(read, "H").Origin.X, 0.001);
    }

    [Fact]
    public void ReplaceText_MoveFollowingText()
    {
        var document = CreateRedactionDocument("BT /F1 10 Tf 10 100 Td (Hello world) Tj ET");
        var page = document.Pages[0];
        var w = FindGlyph(page, "w").Origin;
        var font = PdfFont.GetStandardFont(PdfStandardFont.Helvetica);
        var difference = font.GetTextWidth("Hello", 10) - font.GetTextWidth("Hi", 10);

        page.ReplaceText("Hello", "Hi", options: new PdfTextReplaceOptions { Fit = PdfTextReplacementFit.MoveFollowingText });

        var read = PdfDocument.Open(document.ToByteArray()).Pages[0];
        Assert.Equal("Hi world", read.ExtractText());
        Assert.Equal(w.X - difference, FindGlyph(read, "w").Origin.X, 0.001);
    }

    [Fact]
    public void ReplaceText_MoveFollowingText_KeepsTheNextOperatorInPlace()
    {
        var document = CreateRedactionDocument("BT /F1 10 Tf 10 100 Td (Hello world) Tj (next) Tj ET");
        var page = document.Pages[0];
        var n = FindGlyph(page, "n").Origin;

        page.ReplaceText("Hello", "Hi", options: new PdfTextReplaceOptions { Fit = PdfTextReplacementFit.MoveFollowingText });

        var read = PdfDocument.Open(document.ToByteArray()).Pages[0];
        Assert.Equal(n.X, FindGlyph(read, "n").Origin.X, 0.001);
    }

    [Fact]
    public void ReplaceText_TextPaintedAtTheSamePlace_ReplacesTheMatchOnly()
    {
        var document = CreateRedactionDocument("BT /F1 10 Tf 10 100 Td (A) Tj ET BT /F1 10 Tf 10 100 Td (B) Tj ET");

        var result = document.Pages[0].ReplaceText("B", "C");

        Assert.Equal(1, result.ReplacedCount);
        var content = Encoding.ASCII.GetString(PdfDocument.Open(document.ToByteArray()).Pages[0].GetContentData());
        Assert.Contains("(A)", content, StringComparison.Ordinal);
        Assert.Contains("(C)", content, StringComparison.Ordinal);
        Assert.DoesNotContain("(B)", content, StringComparison.Ordinal);
    }

    [Fact]
    public void ReplaceText_AReplacementText_IsSkipped()
    {
        var document = CreateRedactionDocument("/Span << /ActualText (Hello) >> BDC BT /F1 10 Tf 10 100 Td (H) Tj ET EMC BT /F1 10 Tf 10 80 Td (H) Tj ET");

        var result = document.Pages[0].ReplaceText("H", "J");

        Assert.Equal(1, result.ReplacedCount);
        Assert.Equal(PdfTextReplaceFailureKind.GlyphsNotFound, Assert.Single(result.SkippedMatches).Reason);
    }

    [Fact]
    public void ReplaceText_FallbackFont_IncludesTheWordSpacing()
    {
        // The font of the text has no glyph for é: the standard fallback font shows the replacement, whose space takes the word spacing
        var document = CreateRedactionDocument("BT /F2 10 Tf 5 Tw 10 100 Td (Hi) Tj (next) Tj ET", "/Font << /F2 6 0 R >>", "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /FirstChar 72 /LastChar 105 /Widths [722 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 278] /Encoding << /Differences [72 /H 105 /i] >> >>");
        var n = FindGlyph(document.Pages[0], "n").Origin;

        var result = document.Pages[0].ReplaceText("Hi", "é a", options: new PdfTextReplaceOptions { FallbackFont = PdfFont.GetStandardFont(PdfStandardFont.Helvetica) });

        Assert.Equal(1, result.ReplacedCount);
        var read = PdfDocument.Open(document.ToByteArray()).Pages[0];
        Assert.Equal(n.X, FindGlyph(read, "n").Origin.X, 0.001);
    }

    [Fact]
    public void ReplaceText_CompressAWiderReplacement()
    {
        var document = CreateRedactionDocument("BT /F1 10 Tf 10 100 Td (Hi world) Tj ET");
        var w = FindGlyph(document.Pages[0], "w").Origin;

        document.Pages[0].ReplaceText("Hi", "Hey", options: new PdfTextReplaceOptions { Fit = PdfTextReplacementFit.Compress });

        var read = PdfDocument.Open(document.ToByteArray()).Pages[0];
        Assert.Equal("Hey world", read.ExtractText());
        Assert.Equal(w.X, FindGlyph(read, "w").Origin.X, 0.001);
        var glyphs = read.ExtractTextLayout().Lines[0].Glyphs;
        Assert.True(glyphs.First(glyph => glyph.Text == "y").End.X <= w.X - 2.7 + 0.001);
        Assert.Contains(" Tz", Encoding.ASCII.GetString(read.GetContentData()), StringComparison.Ordinal);
    }

    [Fact]
    public void ReplaceText_AMatchSpanningSeveralOperators()
    {
        var document = CreateRedactionDocument("BT /F1 10 Tf 10 100 Td (Hel) Tj [(lo) -250 (world)] TJ ET");
        var w = FindGlyph(document.Pages[0], "w").Origin;

        var result = document.Pages[0].ReplaceText("Hello", "Bye");

        Assert.Equal(1, result.ReplacedCount);
        var read = PdfDocument.Open(document.ToByteArray()).Pages[0];
        Assert.Equal("Bye world", Regex.Replace(read.ExtractText(), " +", " ", RegexOptions.None, TimeSpan.FromSeconds(1)));
        Assert.Equal(w.X, FindGlyph(read, "w").Origin.X, 0.001);
    }

    [Fact]
    public void DeleteText_KeepsTheOtherGlyphs()
    {
        var document = CreateRedactionDocument("BT /F1 10 Tf 10 100 Td (Code: secret 42) Tj ET");
        var digit = FindGlyph(document.Pages[0], "4").Origin;

        var result = document.DeleteText("secret ");

        Assert.Equal(1, result.ReplacedCount);
        var read = PdfDocument.Open(document.ToByteArray()).Pages[0];
        Assert.DoesNotContain("secret", read.ExtractText(), StringComparison.Ordinal);
        Assert.Equal(digit.X, FindGlyph(read, "4").Origin.X, 0.001);
    }

    [Theory]
    [InlineData("q BT 7 Tr /F1 24 Tf 20 100 Td (SECRET) Tj ET 1 0 0 rg 0 0 200 200 re f Q", "")]
    [InlineData("q BT 7 Tr /F1 24 Tf 20 100 Td (SECRET) Tj ET 1 0 0 rg 0 0 200 200 re f Q", " ")]
    [InlineData("q BT 7 Tr /F1 24 Tf 20 100 Td (SEC) Tj [(RE) 10 (T)] TJ ( ) Tj ET 1 0 0 rg 0 0 200 200 re f Q", "")]
    [InlineData("q BT 4 Tr 1 1 1 rg /F1 24 Tf 20 100 Td (SECRET) Tj 3 Tr (kept) Tj ET 1 0 0 rg 0 0 200 200 re f Q", "")]
    public void ReplaceText_ATextThatClips_ShowsNothingMore(string content, string replacement)
    {
        var document = CreateRedactionDocument(content);

        var result = document.ReplaceText("SECRET", replacement);

        Assert.Equal(1, result.ReplacedCount);
        Assert.Equal(0, CountRedPixels(PdfDocument.Open(document.ToByteArray()).Pages[0]));
    }

    [Theory]
    [InlineData("q BT 7 Tr /F1 24 Tf 20 100 Td (SECRET) Tj 0 -60 Td (KEPT) Tj ET 1 0 0 rg 0 0 200 200 re f Q", "")]
    [InlineData("q BT 7 Tr /F1 24 Tf 20 100 Td (SECRET) Tj ET 1 0 0 rg 0 0 200 200 re f Q", "PUBLIC")]
    [InlineData("q BT 0 Tr /F1 24 Tf 20 100 Td (SECRET) Tj ET 1 0 0 rg 0 0 200 80 re f Q", "")]
    [InlineData("q BT 7 Tr /F1 24 Tf 20 100 Td (SECRET) Tj ET Q BT 7 Tr /F1 24 Tf 20 40 Td (KEPT) Tj ET 1 0 0 rg 0 0 200 200 re f", "")]
    public void ReplaceText_ATextThatClips_KeepsWhatItsOtherGlyphsShow(string content, string replacement)
    {
        var document = CreateRedactionDocument(content);

        var result = document.ReplaceText("SECRET", replacement);

        Assert.Equal(1, result.ReplacedCount);
        Assert.InRange(CountRedPixels(PdfDocument.Open(document.ToByteArray()).Pages[0]), 50, 16_000);
    }

    [Fact]
    public void ReplaceText_WithoutAMatch_DoesNotReadTheContentAgain()
    {
        // The text is not searched here: the matches are those of a search that found nothing
        var content = string.Concat(Enumerable.Range(0, 2000).Select(i => string.Create(CultureInfo.InvariantCulture, $"BT /F1 1 Tf 10 {i % 200} Td (Lorem ipsum dolor sit amet) Tj ET\n")));
        var document = CreateRedactionDocument(content);
        var page = document.Pages[0];
        var matches = page.FindText("absent").ToList();

        var before = GC.GetAllocatedBytesForCurrentThread();
        var result = page.ReplaceText(matches, "new");
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, result.ReplacedCount);
        Assert.Empty(result.SkippedMatches);
        Assert.True(allocated < 10_000, $"{allocated} bytes allocated");
        Assert.Equal(content, Encoding.ASCII.GetString(page.GetContentData()).TrimEnd() + "\n");
    }

    [Fact]
    public void ReplaceText_ManyMatchesAtTheSamePlace()
    {
        // Each glyph was looked for from the start of the list of the glyphs of its place
        const int Count = 20_000;
        var document = CreateRedactionDocument(string.Concat(Enumerable.Repeat("BT /F1 10 Tf 10 100 Td (secret) Tj ET\n", Count)));

        var result = document.Pages[0].ReplaceText("secret", "public");

        Assert.Equal(Count, result.ReplacedCount);
        Assert.Empty(result.SkippedMatches);
        Assert.DoesNotContain("secret", Encoding.ASCII.GetString(document.Pages[0].GetContentData()), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(2, 12)]
    [InlineData(4, 6)]
    public void ReplaceText_CopiesAFormOnceForTheSameContent(int fanOut, int depth)
    {
        // Each form paints the next one several times at the same place
        var paint = string.Concat(Enumerable.Repeat("/X Do ", fanOut));
        var forms = Enumerable.Range(0, depth).Select(i => HandWrittenPdf.Stream(
            i == depth - 1 ? "BT /F1 10 Tf 10 100 Td (S) Tj ET" : paint,
            " /Type /XObject /Subtype /Form /BBox [0 0 200 200] /Resources << /Font << /F1 4 0 R >>" + (i == depth - 1 ? "" : $" /XObject << /X {7 + i} 0 R >>") + " >>")).ToArray();
        var document = CreateRedactionDocument(paint, "/XObject << /X 6 0 R >>", forms);
        var length = document.ToByteArray().Length;

        var result = document.Pages[0].ReplaceText("S", "T");

        Assert.Empty(result.SkippedMatches);
        var bytes = document.ToByteArray();
        Assert.HasCountLessThan(2 * length, bytes);
        Assert.DoesNotContain("S", PdfDocument.Open(bytes).Pages[0].ExtractText(), StringComparison.Ordinal);
    }

    [Fact]
    public void ReplaceText_InAFormPaintedByTwoPages_ChangesOnlyThePage()
    {
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Resources << /XObject << /X1 6 0 R >> >> /Contents 5 0 R >>")
            .Add(4, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Resources << /XObject << /X1 6 0 R >> >> /Contents 5 0 R >>")
            .Add(5, HandWrittenPdf.Stream("/X1 Do"))
            .Add(6, HandWrittenPdf.Stream("BT /F1 10 Tf 10 100 Td (Header text) Tj ET", " /Type /XObject /Subtype /Form /BBox [0 0 200 200] /Resources << /Font << /F1 7 0 R >> >>"))
            .Add(7, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        var document = PdfDocument.Open(file.ToArray());

        var result = document.Pages[0].ReplaceText("Header", "Footer");

        Assert.Equal(1, result.ReplacedCount);
        var read = PdfDocument.Open(document.ToByteArray());
        Assert.Equal("Footer text", read.Pages[0].ExtractText());
        Assert.Equal("Header text", read.Pages[1].ExtractText());
    }

    [Fact]
    public void ReplaceText_ASubsetFontWithoutTheGlyphs_UsesTheFallbackFont()
    {
        var builder = new PdfDocument();
        builder.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawText("Hello world", PdfFont.Load(RepositoryPaths.Fonts / "noto-sans/NotoSans-Regular.subset.ttf"), 12, 72, 720);
        var document = PdfDocument.Open(builder.ToByteArray());

        // The subset has the glyphs of "Hello world" only
        var low = document.Pages[0].ReplaceText("world", "low");
        Assert.Equal(1, low.ReplacedCount);
        Assert.Equal("Hello low", Regex.Replace(PdfDocument.Open(document.ToByteArray()).Pages[0].ExtractText(), " +", " ", RegexOptions.None, TimeSpan.FromSeconds(1)));

        var skipped = document.Pages[0].ReplaceText("Hello", "Bye");
        Assert.Equal(PdfTextReplaceFailureKind.CannotEncode, Assert.Single(skipped.SkippedMatches).Reason);

        var replaced = document.Pages[0].ReplaceText("Hello", "Bye", options: new PdfTextReplaceOptions { FallbackFont = PdfFont.GetStandardFont(PdfStandardFont.Helvetica) });
        Assert.Equal(1, replaced.ReplacedCount);
        Assert.Equal("Bye low", Regex.Replace(PdfDocument.Open(document.ToByteArray()).Pages[0].ExtractText(), " +", " ", RegexOptions.None, TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public void ReplaceText_TheDocumentCanBeSavedIncrementally()
    {
        var document = CreateRedactionDocument("BT /F1 10 Tf 10 100 Td (Version 1) Tj ET");

        document.ReplaceText("1", "2");

        using var stream = new MemoryStream();
        document.SaveIncremental(stream);
        Assert.Equal("Version 2", PdfDocument.Open(stream.ToArray()).Pages[0].ExtractText());
    }

    [Fact]
    public void Example_ReplaceImage()
    {
        using var red = new Image<Rgba32>(4, 2, new Rgba32(255, 0, 0, 255));
        var builder = new PdfDocument();
        builder.Pages.Add(PdfSize.A5).CreateContentBuilder().DrawImage(PdfImage.FromImage(red), 10, 20, 100, 50);
        var document = PdfDocument.Open(builder.ToByteArray());
        using var blue = new Image<Rgba32>(10, 10, new Rgba32(0, 0, 255, 255));

        #region Pdf_ReplaceImage
        // Shows another image at the place of the first image of the page; Fit keeps its proportions
        var page = document.Pages[0];
        var logo = page.GetImages()[0];
        page.ReplaceImage(logo, PdfImage.FromImage(blue), PdfImageFit.Fit);
        #endregion

        var image = Assert.Single(PdfDocument.Open(document.ToByteArray()).Pages[0].GetImages());
        Assert.Equal(10, image.Width);
        Assert.Equal(35, image.Bounds.Left, 0.001);
        Assert.Equal(85, image.Bounds.Right, 0.001);
        Assert.Equal(20, image.Bounds.Bottom, 0.001);
        Assert.Equal(70, image.Bounds.Top, 0.001);
    }

    [Theory]
    [InlineData(PdfImageFit.Stretch, 10, 110, 20, 70)]
    [InlineData(PdfImageFit.Fill, 10, 110, -5, 95)]
    public void ReplaceImage_Fit(PdfImageFit fit, double left, double right, double bottom, double top)
    {
        using var red = new Image<Rgba32>(4, 2, new Rgba32(255, 0, 0, 255));
        var document = new PdfDocument();
        var page = document.Pages.Add(PdfSize.A5);
        page.CreateContentBuilder().DrawImage(PdfImage.FromImage(red), 10, 20, 100, 50);
        using var blue = new Image<Rgba32>(10, 10, new Rgba32(0, 0, 255, 255));

        Assert.True(page.ReplaceImage(page.GetImages()[0], PdfImage.FromImage(blue), fit));

        var bounds = Assert.Single(PdfDocument.Open(document.ToByteArray()).Pages[0].GetImages()).Bounds;
        Assert.Equal(new PdfRectangle(left, bottom, right, top), new PdfRectangle(Math.Round(bounds.Left, 3, MidpointRounding.AwayFromZero), Math.Round(bounds.Bottom, 3, MidpointRounding.AwayFromZero), Math.Round(bounds.Right, 3, MidpointRounding.AwayFromZero), Math.Round(bounds.Top, 3, MidpointRounding.AwayFromZero)));
    }

    [Fact]
    public void RemoveImage_AnInlineImageAndAnImageOfAForm()
    {
        using var pixels = new Image<Rgba32>(2, 2, new Rgba32(255, 0, 0, 255));
        var pdfImage = PdfImage.FromImage(pixels);
        var builder = new PdfDocument();
        var content = builder.Pages.Add(PdfSize.A5).CreateContentBuilder().DrawImage(pdfImage, 10, 20, 100, 50);
        var logo = builder.CreateForm(new PdfRectangle(0, 0, 10, 10));
        logo.CreateContentBuilder().DrawImage(pdfImage, 0, 0, 10, 10);
        content.Translate(200, 300).DrawForm(logo);
        content.AppendRawContent("q 5 0 0 5 300 300 cm BI /W 1 /H 1 /BPC 8 /CS /G /F /AHx ID 80> EI Q"u8);
        builder.Pages.Add(PdfSize.A5).CreateContentBuilder().DrawForm(logo);
        var document = PdfDocument.Open(builder.ToByteArray());
        var page = document.Pages[0];
        var images = page.GetImages();
        Assert.HasCount(3, images);

        Assert.True(page.RemoveImage(images.Single(image => image.IsInline)));
        Assert.True(page.RemoveImage(page.GetImages().Single(image => image.Bounds.Left > 100)));

        var read = PdfDocument.Open(document.ToByteArray());
        Assert.Equal(10, Assert.Single(read.Pages[0].GetImages()).Bounds.Left, 0.001);

        // The form keeps its image on the other page
        Assert.Single(read.Pages[1].GetImages());
    }

    [Fact]
    public void RemoveImage_TheSameImageTwiceAtTheSamePlace_RemovesTheOccurrenceOnly()
    {
        var document = CreateRedactionDocument(
            "q 0 0 50 50 re W n 100 0 0 100 0 0 cm /Im1 Do Q q 50 50 50 50 re W n 100 0 0 100 0 0 cm /Im1 Do Q",
            "/XObject << /Im1 6 0 R >>",
            HandWrittenPdf.Stream("ÿ", " /Type /XObject /Subtype /Image /Width 1 /Height 1 /ColorSpace /DeviceGray /BitsPerComponent 8"));
        var page = document.Pages[0];
        var images = page.GetImages();
        Assert.HasCount(2, images);

        Assert.True(page.RemoveImage(images[1]));

        var content = Encoding.ASCII.GetString(PdfDocument.Open(document.ToByteArray()).Pages[0].GetContentData());
        Assert.Single(Regex.Matches(content, "/Im1 Do", RegexOptions.None, TimeSpan.FromSeconds(1)));
        Assert.Matches(@"^q\s+0 0 50 50 re\s+W\s+n\s+100 0 0 100 0 0 cm\s+/Im1 Do", content);
    }

    [Fact]
    public void RemoveImage_ReadsOnlyThePagesThatCanPaintTheImage()
    {
        // The second page paints the image through two forms; the content of the third one cannot be read
        const string Image = " /Type /XObject /Subtype /Image /Width 1 /Height 1 /ColorSpace /DeviceGray /BitsPerComponent 8";
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R 4 0 R 5 0 R] /Count 3 /MediaBox [0 0 200 200] >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /Resources << /XObject << /Im1 9 0 R /Fm1 10 0 R >> >> /Contents 11 0 R >>")
            .Add(4, "<< /Type /Page /Parent 2 0 R /Resources << /XObject << /Fm1 6 0 R >> >> /Contents 12 0 R >>")
            .Add(5, "<< /Type /Page /Parent 2 0 R /Resources << /XObject << /Fm1 10 0 R >> >> /Contents 13 0 R >>")
            .Add(6, HandWrittenPdf.Stream("/Fm2 Do", " /Type /XObject /Subtype /Form /BBox [0 0 200 200] /Resources << /XObject << /Fm2 7 0 R /Fm1 6 0 R >> >>"))
            .Add(7, HandWrittenPdf.Stream("q 100 0 0 100 0 0 cm /Im1 Do Q", " /Type /XObject /Subtype /Form /BBox [0 0 200 200] /Resources << /XObject << /Im1 8 0 R >> >>"))
            .Add(8, HandWrittenPdf.Stream("a", Image))
            .Add(9, HandWrittenPdf.Stream("b", Image))
            .Add(10, HandWrittenPdf.Stream("/Im1 Do", " /Type /XObject /Subtype /Form /BBox [0 0 200 200] /Resources << /XObject << /Im1 9 0 R >> >>"))
            .Add(11, HandWrittenPdf.Stream("/Im1 Do /Fm1 Do"))
            .Add(12, HandWrittenPdf.Stream("/Fm1 Do /Fm1 Do"))
            .Add(13, HandWrittenPdf.Stream("not deflated", " /Filter /FlateDecode"));
        var document = PdfDocument.Open(file.ToArray());

        Assert.Equal(2, document.RemoveImage(document.Pages[1].GetImages()[0].Reference!));

        Assert.HasCount(2, document.Pages[0].GetImages());
        Assert.Empty(document.Pages[1].GetImages());
        Assert.ThrowsAny<PdfException>(() => document.RemoveImage(document.Pages[0].GetImages()[0].Reference!));
    }

    [Fact]
    public void RemoveImage_KeepsTheResourceOfAType3FontWithoutResources()
    {
        var document = CreateRedactionDocument(
            "q 10 0 0 10 0 0 cm /Im1 Do Q BT /F2 10 Tf 10 100 Td (a) Tj ET",
            "/XObject << /Im1 6 0 R >> /Font << /F2 7 0 R >>",
            HandWrittenPdf.Stream("ÿ", " /Type /XObject /Subtype /Image /Width 1 /Height 1 /ColorSpace /DeviceGray /BitsPerComponent 8"),
            "<< /Type /Font /Subtype /Type3 /FontBBox [0 0 1000 1000] /FontMatrix [0.001 0 0 0.001 0 0] /CharProcs << /a 8 0 R >> /Encoding << /Differences [97 /a] >> /FirstChar 97 /LastChar 97 /Widths [1000] >>",
            HandWrittenPdf.Stream("1000 0 d0 q 1000 0 0 1000 0 0 cm /Im1 Do Q"));
        var page = document.Pages[0];

        Assert.True(page.RemoveImage(page.GetImages()[0]));

        var read = PdfDocument.Open(document.ToByteArray()).Pages[0];
        Assert.NotNull(read.Resources!.Get<PdfDictionary>(PdfNames.XObject)?[PdfName.Create("Im1")]);
    }

    [Fact]
    public void RemoveImage_AnInlineImageBeforeBinaryOperators_KeepsTheFollowingContent()
    {
        // The rewritten content gives the length of the inline image: the operators that follow it are not read as its data
        var document = CreateRedactionDocument(
            "BI /W 1 /H 1 /CS /G /BPC 8 ID \u0080 EI" + new string(' ', 40) + "\u0091\u0007 q 10 0 0 10 50 50 cm /Im1 Do Q q 10 0 0 10 90 90 cm /Im1 Do Q",
            "/XObject << /Im1 6 0 R >>",
            HandWrittenPdf.Stream("ÿ", " /Type /XObject /Subtype /Image /Width 1 /Height 1 /ColorSpace /DeviceGray /BitsPerComponent 8"));
        var page = document.Pages[0];
        Assert.HasCount(3, page.GetImages());

        Assert.True(page.RemoveImage(page.GetImages()[^1]));

        var read = PdfDocument.Open(document.ToByteArray()).Pages[0];
        Assert.HasCount(2, read.GetImages());
        Assert.Contains("\u0091\u0007", Encoding.Latin1.GetString(read.GetContentData()), StringComparison.Ordinal);
    }

    /// <summary>A page whose image is in an optional content group that is hidden.</summary>
    private static PdfDocument CreateDocumentWithAHiddenImage(string image)
    {
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R /OCProperties << /OCGs [6 0 R] /D << /OFF [6 0 R] >> >> >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Resources << /XObject << /Im1 5 0 R >> >> /Contents 4 0 R >>")
            .Add(4, HandWrittenPdf.Stream("q 200 0 0 200 0 0 cm /Im1 Do Q"))
            .Add(5, image)
            .Add(6, "<< /Type /OCG /Name (Scan) >>");
        return PdfDocument.Open(file.ToArray());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void AnImageThatReplacesAHiddenImage_StaysHidden(int operation)
    {
        // A page of dark dots, large enough to compress
        var random = new Random(0);
        var pixels = string.Create(400 * 400, random, static (span, random) =>
        {
            for (var i = 0; i < span.Length; i++)
            {
                var isInk = i % 400 % 20 < 4 && i / 400 % 20 < 4;
                span[i] = (char)(isInk ? 10 : random.Next(225, 250));
            }
        });
        var document = CreateDocumentWithAHiddenImage(HandWrittenPdf.Stream(pixels, " /Type /XObject /Subtype /Image /Width 400 /Height 400 /ColorSpace /DeviceGray /BitsPerComponent 8 /OC 6 0 R /StructParent 3"));
        using var red = new Image<Rgba32>(2, 2, new Rgba32(255, 0, 0, 255));
        var page = document.Pages[0];
        var occurrence = Assert.Single(page.GetImages());
        switch (operation)
        {
            case 0:
                Assert.True(page.ReplaceImage(occurrence, PdfImage.FromImage(red), PdfImageFit.Stretch));
                break;
            case 1:
                document.ReplaceImage(occurrence.Reference!, PdfImage.FromImage(red));
                Assert.Equal(3, Assert.Single(page.GetImages()).Dictionary.GetInteger(PdfName.Create("StructParent"), -1));
                break;
            default:
                Assert.Equal(1, document.CompressScannedImages());
                break;
        }

        var read = PdfDocument.Open(document.ToByteArray());
        Assert.Equal(0, CountPaintedPixels(read));

        // The image is there: it is shown with its group
        Assert.True(read.Catalog.Get<PdfDictionary>(PdfName.Create("OCProperties"))!.Get<PdfDictionary>(PdfName.Create("D"))!.Remove(PdfName.Create("OFF")));
        Assert.Equal(200 * 200, CountPaintedPixels(PdfDocument.Open(read.ToByteArray())));

        static int CountPaintedPixels(PdfDocument document)
        {
            using var image = document.Pages[0].Render(new PdfRenderOptions { Dpi = 72, UseSystemFonts = false, Background = null });
            var count = 0;
            for (var y = 0; y < image.Height; y++)
            {
                for (var x = 0; x < image.Width; x++)
                {
                    count += image.Frames[0][x, y].A > 0 ? 1 : 0;
                }
            }

            return count;
        }
    }

    /// <summary>A tagged document whose figure has an image as its content, with an object reference.</summary>
    /// <param name="content">The content of each page, which paints the image /Im1.</param>
    /// <param name="isSingleKid">Whether the kids of the figure are the reference, not an array.</param>
    private static PdfDocument CreateDocumentWithATaggedImage(string[] content, bool isSingleKid)
    {
        // A page of dark dots, large enough to compress
        var pixels = string.Create(400 * 400, 0, static (span, _) =>
        {
            for (var i = 0; i < span.Length; i++)
            {
                var isInk = i % 400 % 20 < 4 && i / 400 % 20 < 4;
                span[i] = (char)(isInk ? 10 : 225 + (i * 7919 % 25));
            }
        });
        var kid = "<< /Type /OBJR /Obj 5 0 R /Pg 10 0 R >>";
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R /MarkInfo << /Marked true >> /StructTreeRoot 6 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [" + string.Join(' ', content.Select((_, i) => FormattableString.Invariant($"{10 + (2 * i)} 0 R"))) + "] /Count " + content.Length.ToString(CultureInfo.InvariantCulture) + " /MediaBox [0 0 200 200] >>")
            .Add(5, HandWrittenPdf.Stream(pixels, " /Type /XObject /Subtype /Image /Width 400 /Height 400 /ColorSpace /DeviceGray /BitsPerComponent 8 /StructParent 0"))
            .Add(6, "<< /Type /StructTreeRoot /K [7 0 R] /ParentTree << /Nums [0 7 0 R] >> /ParentTreeNextKey 1 >>")
            .Add(7, "<< /Type /StructElem /S /Figure /P 6 0 R /Alt (A scan) /K " + (isSingleKid ? kid : "[" + kid + "]") + " >>");
        for (var i = 0; i < content.Length; i++)
        {
            file.Add(10 + (2 * i), FormattableString.Invariant($"<< /Type /Page /Parent 2 0 R /Resources << /XObject << /Im1 5 0 R >> >> /Contents {11 + (2 * i)} 0 R >>"));
            file.Add(11 + (2 * i), HandWrittenPdf.Stream(content[i]));
        }

        return PdfDocument.Open(file.ToArray());
    }

    [Theory]
    [InlineData(false, false, 1, 1)]
    [InlineData(false, true, 1, 1)]
    [InlineData(false, false, 2, 2)] // Another page paints the old image
    [InlineData(true, false, 1, 1)]
    [InlineData(true, true, 1, 1)]
    [InlineData(true, false, 3, 3)] // Each page has its own content in the structure
    public void AnImageThatReplacesATaggedImage_IsInTheStructure(bool compress, bool isSingleKid, int pageCount, int referenceCount)
    {
        var document = CreateDocumentWithATaggedImage([.. Enumerable.Repeat("q 200 0 0 200 0 0 cm /Im1 Do Q", pageCount)], isSingleKid);
        using var red = new Image<Rgba32>(2, 2, new Rgba32(255, 0, 0, 255));
        if (compress)
        {
            Assert.Equal(pageCount, document.CompressScannedImages());
        }
        else
        {
            Assert.True(document.Pages[0].ReplaceImage(document.Pages[0].GetImages()[0], PdfImage.FromImage(red), PdfImageFit.Stretch));
        }

        var read = PdfDocument.Open(document.ToByteArray());
        var figure = Assert.Single(read.StructureTree.Elements);
        var parentTree = read.Catalog.Get<PdfDictionary>(PdfName.Create("StructTreeRoot"))!.Get<PdfDictionary>(PdfName.Create("ParentTree"))!.Get<PdfArray>(PdfName.Create("Nums"))!;
        var kids = figure.Dictionary.Get<PdfArray>(PdfNames.K)!.Select(kid => Assert.IsType<PdfDictionary>(PdfReference.ResolveIfReference(kid))).ToList();
        Assert.HasCount(referenceCount, kids);
        var painted = read.Pages.SelectMany(page => page.Resources!.Get<PdfDictionary>(PdfNames.XObject)!.Select(entry => PdfReference.ResolveIfReference(entry.Value))).ToList();
        foreach (var kid in kids)
        {
            // The element has an object that a page paints, and the parent tree gives the element of this object
            var stream = kid.Get<PdfStream>(PdfName.Create("Obj"))!;
            Assert.Contains(stream, painted);
            var key = stream.Dictionary.GetInteger(PdfName.Create("StructParent"), -1);
            var index = Enumerable.Range(0, parentTree.Count / 2).Single(i => parentTree.GetNumber(2 * i) == key);
            Assert.Same(figure.Dictionary, parentTree.GetResolved((2 * index) + 1));
        }

        Assert.HasCount(referenceCount, kids.Select(kid => kid.Get<PdfStream>(PdfName.Create("Obj"))).Distinct());
        Assert.HasCount(referenceCount * 2, parentTree);

        // The image replaced everywhere is not in the file anymore
        var scans = read.Objects.GetReferences().Count(reference => reference.Resolve() is PdfStream stream && stream.Dictionary.GetInteger(PdfNames.Width, 0) == 400 && stream.Dictionary.GetName(PdfNames.ColorSpace) == PdfNames.DeviceGray && !stream.Dictionary.GetBoolean(PdfNames.ImageMask));
        Assert.Equal(!compress && pageCount > 1 ? 1 : 0, scans);
        if (!compress)
        {
            using var image = read.Pages[0].Render(new PdfRenderOptions { Dpi = 72, UseSystemFonts = false });
            Assert.Equal(new Rgba32(255, 0, 0, 255), image.Frames[0][0, 0]);
            Assert.Equal(new Rgba32(255, 0, 0, 255), image.Frames[0][199, 199]);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void ATaggedImageThatIsRemoved_IsNotInTheFile(int operation)
    {
        var document = CreateDocumentWithATaggedImage(["q 100 0 0 100 0 0 cm /Im1 Do Q"], isSingleKid: false);
        var page = document.Pages[0];
        switch (operation)
        {
            case 0:
                Assert.True(page.RemoveImage(page.GetImages()[0]));
                break;
            case 1:
                Assert.Equal(1, document.RemoveImage(page.GetImages()[0].Reference!));
                break;
            case 2:
                page.Redact([new PdfRectangle(0, 0, 200, 200)]);
                break;
            default:
                // Half of the image: the pixels under the area must not be in the file
                page.Redact([new PdfRectangle(0, 0, 50, 200)]);
                break;
        }

        var read = PdfDocument.Open(document.ToByteArray());
        var painted = read.Pages[0].GetImages().Select(image => image.Reference!.Resolve()).ToList();
        Assert.HasCount(operation == 3 ? 1 : 0, painted);

        // The images of the file are the one the page paints, and its soft mask
        painted.AddRange([.. painted.Select(image => ((PdfStream)image!).Dictionary.GetResolved(PdfName.Create("SMask"))!)]);
        var images = read.Objects.GetReferences().Select(reference => reference.Resolve()).Where(item => item is PdfStream stream && stream.Dictionary.GetName(PdfNames.Subtype) == PdfNames.Image).ToList();
        Assert.HasCount(painted.Count, images);
        foreach (var image in images)
        {
            Assert.Contains(image, painted);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Redact_TheStructureDoesNotKeepARedactedForm(bool isPaintedElsewhere)
    {
        var second = isPaintedElsewhere ? " 8 0 R" : "";
        var document = PdfDocument.Open(new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R /StructTreeRoot 6 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R" + second + "] /Count " + (isPaintedElsewhere ? "2" : "1") + " /MediaBox [0 0 200 200] >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /Resources << /XObject << /Fm1 5 0 R >> >> /Contents 4 0 R >>")
            .Add(4, HandWrittenPdf.Stream("/Fm1 Do"))
            .Add(5, HandWrittenPdf.Stream("/P << /MCID 0 >> BDC BT /F1 10 Tf 10 100 Td (public) Tj 0 -50 Td (secret) Tj ET EMC", " /Type /XObject /Subtype /Form /BBox [0 0 200 200] /StructParents 0 /Resources << /Font << /F1 << /Type /Font /Subtype /Type1 /BaseFont /Helvetica >> >> >>"))
            .Add(6, "<< /Type /StructTreeRoot /K 7 0 R /ParentTree << /Nums [0 [7 0 R]] >> /ParentTreeNextKey 1 >>")
            .Add(7, "<< /Type /StructElem /S /P /P 6 0 R /K << /Type /MCR /Pg 3 0 R /Stm 5 0 R /MCID 0 >> >>")
            .Add(8, "<< /Type /Page /Parent 2 0 R /Resources << /XObject << /Fm1 5 0 R >> >> /Contents 9 0 R >>")
            .Add(9, HandWrittenPdf.Stream("/Fm1 Do"))
            .ToArray());

        var result = document.Pages[0].Redact([new PdfRectangle(0, 40, 200, 70)]);

        Assert.HasCount(isPaintedElsewhere ? 1 : 0, result.FindRetainedResources());
        var read = PdfDocument.Open(document.ToByteArray());
        Assert.Equal("public", read.Pages[0].ExtractText().Trim());
        var contents = read.Objects.GetReferences().Select(reference => reference.Resolve()).OfType<PdfStream>().Select(stream => Encoding.Latin1.GetString(stream.GetDecodedData()));
        Assert.Equal(isPaintedElsewhere, contents.Any(content => content.Contains("secret", StringComparison.Ordinal)));

        // The element keeps the content of the form that a page paints
        var form = Assert.Single(read.StructureTree.Elements).Dictionary.Get<PdfDictionary>(PdfNames.K)!.Get<PdfStream>(PdfName.Create("Stm"));
        Assert.Same(read.Pages[isPaintedElsewhere ? 1 : 0].Resources!.Get<PdfDictionary>(PdfNames.XObject)!.Select(entry => PdfReference.ResolveIfReference(entry.Value)).Single(), form);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(3, false)]
    [InlineData(4, false)]
    [InlineData(0, true)]
    [InlineData(3, true)]
    public void TheStructureDoesNotKeepAnEditedForm(int operation, bool isPaintedElsewhere)
    {
        // The form 5 has a tagged text and an image, and the form 12 paints it
        var second = isPaintedElsewhere ? " 8 0 R" : "";
        var document = PdfDocument.Open(new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R /StructTreeRoot 6 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R" + second + "] /Count " + (isPaintedElsewhere ? "2" : "1") + " /MediaBox [0 0 200 200] >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /Resources << /XObject << /Fm2 12 0 R >> >> /Contents 4 0 R >>")
            .Add(4, HandWrittenPdf.Stream("/Fm2 Do"))
            .Add(5, HandWrittenPdf.Stream("/P << /MCID 0 >> BDC BT /F1 10 Tf 10 100 Td (public) Tj 0 -50 Td (secret) Tj ET EMC q 9 0 0 9 0 0 cm /Im1 Do Q", " /Type /XObject /Subtype /Form /BBox [0 0 200 200] /StructParents 0 /Resources << /XObject << /Im1 10 0 R >> /Font << /F1 << /Type /Font /Subtype /Type1 /BaseFont /Helvetica >> >> >>"))
            .Add(6, "<< /Type /StructTreeRoot /K 7 0 R /ParentTree << /Nums [0 [7 0 R]] >> /ParentTreeNextKey 1 >>")
            .Add(7, "<< /Type /StructElem /S /P /P 6 0 R /K << /Type /MCR /Pg 3 0 R /Stm 5 0 R /MCID 0 >> >>")
            .Add(8, "<< /Type /Page /Parent 2 0 R /Resources << /XObject << /Fm1 5 0 R >> >> /Contents 9 0 R >>")
            .Add(9, HandWrittenPdf.Stream("/Fm1 Do"))
            .Add(10, HandWrittenPdf.Stream("X", " /Type /XObject /Subtype /Image /Width 1 /Height 1 /ColorSpace /DeviceGray /BitsPerComponent 8"))
            .Add(12, HandWrittenPdf.Stream("/Fm1 Do", " /Type /XObject /Subtype /Form /BBox [0 0 200 200] /Resources << /XObject << /Fm1 5 0 R >> >>"))
            .ToArray());
        var page = document.Pages[0];
        var isText = operation < 3;
        switch (operation)
        {
            case 0:
                Assert.Single(page.ReplaceText("secret", "public").ReplacedMatches);
                break;
            case 1:
                Assert.Single(page.DeleteText("secret").ReplacedMatches);
                break;
            case 2:
                Assert.Single(document.ReplaceText("secret", "public").ReplacedMatches);
                break;
            case 3:
                Assert.True(page.RemoveImage(page.GetImages()[0]));
                break;
            default:
                Assert.Equal(1, document.RemoveImage(page.GetImages()[0].Reference!));
                break;
        }

        var read = PdfDocument.Open(document.ToByteArray());
        var streams = read.Objects.GetReferences().Select(reference => reference.Resolve()).OfType<PdfStream>().ToList();
        var isInTheFile = isText
            ? streams.Exists(stream => Encoding.Latin1.GetString(stream.GetDecodedData()).Contains("secret", StringComparison.Ordinal))
            : streams.Exists(stream => stream.Dictionary.GetName(PdfNames.Subtype) == PdfNames.Image);
        Assert.Equal(isPaintedElsewhere, isInTheFile);

        // The element has the content of the form that a page paints
        var form = Assert.Single(read.StructureTree.Elements).Dictionary.Get<PdfDictionary>(PdfNames.K)!.Get<PdfStream>(PdfName.Create("Stm"));
        var resources = read.Pages[isPaintedElsewhere ? 1 : 0].Resources!;
        if (!isPaintedElsewhere)
        {
            resources = GetForm(resources).Dictionary.Get<PdfDictionary>(PdfNames.Resources)!;
        }

        Assert.Same(GetForm(resources), form);

        static PdfStream GetForm(PdfDictionary resources) => (PdfStream)PdfReference.ResolveIfReference(Assert.Single(resources.Get<PdfDictionary>(PdfNames.XObject)!).Value);
    }

    [Fact]
    public void ReplaceImage_TheReplacementKeepsNoTraceOfTheGroupOfAnotherImage()
    {
        // The same new image replaces an image of a group and one that is in no group
        using var red = new Image<Rgba32>(2, 2, new Rgba32(255, 0, 0, 255));
        var replacement = PdfImage.FromImage(red);
        var document = CreateDocumentWithAHiddenImage(HandWrittenPdf.Stream("a", " /Type /XObject /Subtype /Image /Width 1 /Height 1 /ColorSpace /DeviceGray /BitsPerComponent 8 /OC 6 0 R"));
        document.ReplaceImage(document.Pages[0].GetImages()[0].Reference!, replacement);

        document.Pages.Add(new PdfSize(200, 200)).CreateContentBuilder().DrawImage(replacement, 0, 0, 200, 200);

        var read = PdfDocument.Open(document.ToByteArray());
        Assert.Equal(0, CountRedPixels(read.Pages[0]));
        Assert.Equal(200 * 200, CountRedPixels(read.Pages[1]));
    }

    [Fact]
    public void ReplaceImage_AnOccurrenceOfAnotherPage_Throws()
    {
        using var pixels = new Image<Rgba32>(2, 2, new Rgba32(255, 0, 0, 255));
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A5).CreateContentBuilder().DrawImage(PdfImage.FromImage(pixels), 10, 20, 100, 50);
        var other = document.Pages.Add(PdfSize.A5);

        Assert.Throws<ArgumentException>(() => other.RemoveImage(document.Pages[0].GetImages()[0]));
    }

    [Fact]
    public void Example_ReplaceAndRemoveImageEverywhere()
    {
        using var red = new Image<Rgba32>(2, 2, new Rgba32(255, 0, 0, 255));
        using var blue = new Image<Rgba32>(3, 3, new Rgba32(0, 0, 255, 255));
        var builder = new PdfDocument();
        var image = PdfImage.FromImage(red);
        builder.Pages.Add(PdfSize.A5).CreateContentBuilder().DrawImage(image, 10, 20, 100, 50);
        builder.Pages.Add(PdfSize.A5).CreateContentBuilder().DrawImage(image, 10, 20, 100, 50);
        var document = PdfDocument.Open(builder.ToByteArray());

        #region Pdf_ReplaceImageEverywhere
        // Every page that paints the image shows the new one
        var reference = document.Pages[0].GetImages()[0].Reference!;
        document.ReplaceImage(reference, PdfImage.FromImage(blue));
        #endregion

        var read = PdfDocument.Open(document.ToByteArray());
        Assert.All(read.Pages, page => Assert.Equal(3, Assert.Single(page.GetImages()).Width));

        Assert.Equal(2, document.RemoveImage(reference));
        read = PdfDocument.Open(document.ToByteArray());
        Assert.All(read.Pages, page => Assert.Empty(page.GetImages()));
    }

    [Fact]
    public void Example_ConvertColorsToGray()
    {
        using var photo = new Image<Rgba32>(4, 4, new Rgba32(200, 30, 30, 255));
        var document = new PdfDocument();
        document.Pages.Add(new PdfSize(200, 200)).CreateContentBuilder()
            .SetFillColor(PdfColor.FromRgb(0.1, 0.4, 0.9)).Rectangle(10, 10, 80, 80).Fill()
            .SetFillColor(PdfColor.FromCmyk(0, 0.8, 0.8, 0)).Rectangle(110, 10, 80, 80).Fill()
            .DrawImage(PdfImage.FromImage(photo), 10, 110, 80, 80)
            .PaintShading(PdfShading.Axial(PdfDeviceColorSpace.Rgb, 110, 0, 190, 0, PdfFunction.Exponential(PdfColor.FromRgb(1, 0, 0), PdfColor.FromRgb(0, 0, 1))));

        #region Pdf_ConvertColorsToGray
        // Converts the content, the images and the shadings of every page to shades of gray
        var result = document.ConvertColors(PdfDeviceColorSpace.Gray);
        #endregion

        Assert.Equal(1, result.ContentStreamCount);
        Assert.Equal(1, result.ImageCount);
        Assert.Equal(1, result.ShadingCount);
        Assert.Empty(result.KeptColors);
        using var image = Rendering.PdfRenderer.RenderPage(PdfDocument.Open(document.ToByteArray()).Pages[0], new Rendering.PdfRenderOptions { Dpi = 36 });
        var frame = image.Frames[0];
        for (var y = 0; y < image.Height; y++)
        {
            for (var x = 0; x < image.Width; x++)
            {
                var pixel = frame[x, y];
                Assert.True(pixel.R == pixel.G && pixel.G == pixel.B, $"The pixel ({x}, {y}) is {pixel}");
            }
        }
    }

    [Fact]
    public void ConvertColors_ToCmyk_ReplacesTheRgbOperators()
    {
        var document = CreateRedactionDocument("0.2 0.4 0.6 rg 1 0 0 RG 0 g 10 10 50 50 re B BT /F1 10 Tf 10 100 Td (Text) Tj ET");

        var result = document.ConvertColors(PdfDeviceColorSpace.Cmyk);

        Assert.Equal(1, result.ContentStreamCount);
        var content = Encoding.ASCII.GetString(PdfDocument.Open(document.ToByteArray()).Pages[0].GetContentData());
        Assert.DoesNotContain(" rg", content, StringComparison.Ordinal);
        Assert.DoesNotContain(" RG", content, StringComparison.Ordinal);
        Assert.DoesNotContain(" g", content, StringComparison.Ordinal);

        // The black of DeviceGray becomes the black ink alone
        Assert.Contains("0 0 0 1 k", content, StringComparison.Ordinal);
        Assert.Equal("Text", PdfDocument.Open(document.ToByteArray()).Pages[0].ExtractText());
    }

    [Fact]
    public void ConvertColors_ToCmyk_ConvertsAColorOnceForAllItsOperators()
    {
        var content = string.Concat(Enumerable.Range(0, 5000).Select(i => string.Create(CultureInfo.InvariantCulture, $"0.{i % 10} 0.3 0.7 rg 0 0 1 1 re f\n")));

        // The first conversion solves the grid of the inks, once for all the documents
        Convert(PdfDeviceColorSpace.Cmyk);
        var gray = Convert(PdfDeviceColorSpace.Gray);
        var cmyk = Convert(PdfDeviceColorSpace.Cmyk);

        // The CMYK operators have four operands; solving the inks allocates about 400 bytes for each operator
        Assert.True(cmyk - gray < 5000 * 250, $"{cmyk} bytes allocated, {gray} to convert to gray");

        long Convert(PdfDeviceColorSpace target)
        {
            var document = CreateRedactionDocument(content);
            var before = GC.GetAllocatedBytesForCurrentThread();
            document.ConvertColors(target);
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
    }

    [Fact]
    public void ConvertColors_RendersTheSameColors()
    {
        var builder = new PdfDocument();
        builder.Pages.Add(new PdfSize(100, 100)).CreateContentBuilder()
            .SetFillColor(PdfColor.FromRgb(0.1, 0.6, 0.3)).Rectangle(0, 0, 50, 100).Fill()
            .SetFillColor(PdfColor.FromRgb(0.9, 0.8, 0.1)).Rectangle(50, 0, 50, 100).Fill();
        var bytes = builder.ToByteArray();
        using var before = Rendering.PdfRenderer.RenderPage(PdfDocument.Open(bytes).Pages[0], new Rendering.PdfRenderOptions { Dpi = 72 });
        var document = PdfDocument.Open(bytes);

        document.ConvertColors(PdfDeviceColorSpace.Cmyk);

        using var after = Rendering.PdfRenderer.RenderPage(PdfDocument.Open(document.ToByteArray()).Pages[0], new Rendering.PdfRenderOptions { Dpi = 72 });
        foreach (var x in new[] { 25, 75 })
        {
            var expected = before.Frames[0][x, 50];
            var actual = after.Frames[0][x, 50];
            var difference = Math.Max(Math.Abs(expected.R - actual.R), Math.Max(Math.Abs(expected.G - actual.G), Math.Abs(expected.B - actual.B)));
            Assert.True(difference <= 12, $"{expected} became {actual}");
        }
    }

    [Fact]
    public void ConvertColors_TheTargetColorsDoNotChange()
    {
        var document = CreateRedactionDocument("0.2 0.4 0.6 rg 10 10 50 50 re f");

        Assert.Equal(1, document.ConvertColors(PdfDeviceColorSpace.Cmyk).ContentStreamCount);
        var content = document.Pages[0].GetContentData();

        var second = document.ConvertColors(PdfDeviceColorSpace.Cmyk);

        Assert.Equal(0, second.ContentStreamCount);
        Assert.Equal(content, document.Pages[0].GetContentData());
        Assert.Equal(0, CreateRedactionDocument("1 0 0 rg 10 10 50 50 re f").ConvertColors(PdfDeviceColorSpace.Rgb).ContentStreamCount);
    }

    [Theory]
    [InlineData(true, "/CS0 cs 1 sc")]
    [InlineData(false, "0.")]
    public void ConvertColors_SpotColors(bool preserveSpotColors, string expected)
    {
        var document = CreateRedactionDocument(
            "/CS0 cs 1 sc 10 10 50 50 re f",
            "/ColorSpace << /CS0 [/Separation /Gold /DeviceCMYK 6 0 R] >>",
            "<< /FunctionType 2 /Domain [0 1] /C0 [0 0 0 0] /C1 [0 0.2 1 0.1] /N 1 >>");

        var result = document.ConvertColors(PdfDeviceColorSpace.Rgb, new PdfColorConversionOptions { PreserveSpotColors = preserveSpotColors });

        var content = Encoding.ASCII.GetString(PdfDocument.Open(document.ToByteArray()).Pages[0].GetContentData());
        Assert.Contains(expected, content, StringComparison.Ordinal);
        if (preserveSpotColors)
        {
            Assert.Equal(["Kept the spot color /Gold"], result.KeptColors);
        }
        else
        {
            Assert.Contains(" rg", content, StringComparison.Ordinal);
            Assert.DoesNotContain(" sc", content, StringComparison.Ordinal);
            Assert.Empty(result.KeptColors);
        }
    }

    [Fact]
    public void ConvertColors_AnUncoloredPattern()
    {
        var document = CreateRedactionDocument(
            "/CS0 cs 1 0 0 /P1 scn 10 10 50 50 re f",
            "/ColorSpace << /CS0 [/Pattern /DeviceRGB] >> /Pattern << /P1 6 0 R >>",
            HandWrittenPdf.Stream("0 0 5 5 re f", " /PatternType 1 /PaintType 2 /TilingType 1 /BBox [0 0 10 10] /XStep 10 /YStep 10 /Resources << >>"));

        document.ConvertColors(PdfDeviceColorSpace.Gray);

        // The operator names a color space of the resources (8.6.8)
        var page = PdfDocument.Open(document.ToByteArray()).Pages[0];
        var content = Encoding.ASCII.GetString(page.GetContentData());
        var name = Assert.Single(Regex.Matches(content, @"/(?<name>\w+) cs", RegexOptions.None, TimeSpan.FromSeconds(1))).Groups["name"].Value;
        var space = page.Resources!.Get<PdfDictionary>(PdfNames.ColorSpace)!.Get<PdfArray>(PdfName.Create(name))!;
        Assert.Equal(["Pattern", "DeviceGray"], space.Select(item => ((PdfName)item).Value));
        Assert.Matches(@"0\.\d+ /P1 scn", content);
    }

    [Fact]
    public void ConvertColors_AColorSpaceThatContainsItself_IsKept()
    {
        var document = CreateRedactionDocument("/CS0 cs 1 0 0 /P1 scn 10 10 50 50 re f", "/ColorSpace << /CS0 6 0 R >>", "[/Pattern 6 0 R]");

        var result = document.ConvertColors(PdfDeviceColorSpace.Gray);

        Assert.Contains(result.KeptColors, item => item.Contains("nested", StringComparison.Ordinal));
    }

    [Fact]
    public void ConvertColors_AFormWithTheColorSpaceOfThePage()
    {
        // The form sets a color in the color space of the content that paints it (8.10.1): red, then blue
        var document = CreateRedactionDocument(
            "/DeviceRGB cs /X1 Do /CS0 cs /X1 Do",
            "/XObject << /X1 6 0 R >> /ColorSpace << /CS0 [/Indexed /DeviceRGB 0 <0000FF>] >>",
            HandWrittenPdf.Stream("1 0 0 sc 0 0 10 10 re f", " /Type /XObject /Subtype /Form /BBox [0 0 10 10]"));

        document.ConvertColors(PdfDeviceColorSpace.Rgb);

        using var image = PdfRenderer.RenderPage(PdfDocument.Open(document.ToByteArray()).Pages[0], new PdfRenderOptions { Dpi = 72 });
        var pixel = image.Frames[0][5, image.Height - 5];
        Assert.Equal(new Rgba32(0, 0, 255, 255), pixel);
        var content = Encoding.ASCII.GetString(PdfDocument.Open(document.ToByteArray()).Pages[0].GetContentData());
        Assert.HasCount(2, Regex.Matches(content, @"/\w+ Do", RegexOptions.None, TimeSpan.FromSeconds(1)).Select(match => match.Value).Distinct(StringComparer.Ordinal));
    }

    [Fact]
    public void ConvertColors_TheDefaultColorSpaceOfTheResources()
    {
        // DefaultGray maps the grays to a calibrated gray with a gamma: the conversion keeps what the page shows
        var document = CreateRedactionDocument("0.5 g 0 0 100 100 re f", "/ColorSpace << /DefaultGray [/CalGray << /WhitePoint [0.9505 1 1.089] /Gamma 2.2 >>] >>");
        using var before = PdfRenderer.RenderPage(PdfDocument.Open(document.ToByteArray()).Pages[0], new PdfRenderOptions { Dpi = 72 });

        var result = document.ConvertColors(PdfDeviceColorSpace.Gray);

        Assert.Equal(1, result.ContentStreamCount);
        var read = PdfDocument.Open(document.ToByteArray()).Pages[0];
        Assert.Null(read.Resources!.Get<PdfDictionary>(PdfNames.ColorSpace)?[PdfName.Create("DefaultGray")]);
        using var after = PdfRenderer.RenderPage(read, new PdfRenderOptions { Dpi = 72 });
        Assert.InRange(Math.Abs(before.Frames[0][50, 150].R - after.Frames[0][50, 150].R), 0, 2);
    }

    [Fact]
    public void ConvertColors_AType3GlyphWithTheResourcesOfItsFont()
    {
        var document = CreateRedactionDocument(
            "BT /F2 10 Tf 10 100 Td (a) Tj ET",
            "/Font << /F2 6 0 R >>",
            "<< /Type /Font /Subtype /Type3 /FontBBox [0 0 1000 1000] /FontMatrix [0.001 0 0 0.001 0 0] /CharProcs << /a 7 0 R >> /Encoding << /Differences [97 /a] >> /FirstChar 97 /LastChar 97 /Widths [1000] /Resources << /ColorSpace << /CS0 /DeviceRGB >> >> >>",
            HandWrittenPdf.Stream("1000 0 d0 /CS0 cs 1 0 0 sc 0 0 1000 1000 re f"));

        document.ConvertColors(PdfDeviceColorSpace.Gray);

        var read = PdfDocument.Open(document.ToByteArray());
        var glyph = (PdfStream)read.Pages[0].Resources!.Get<PdfDictionary>(PdfNames.Font)!.Get<PdfDictionary>(PdfName.Create("F2"))!.Get<PdfDictionary>(PdfName.Create("CharProcs"))!.GetResolved(PdfName.Create("a"))!;
        Assert.Matches(@"0\.\d+ g", Encoding.ASCII.GetString(glyph.GetDecodedData()));
    }

    [Fact]
    public void ConvertColors_FormsThatShareTheirResources()
    {
        // Two forms have the same resource dictionary and paint a third one, which uses the color space of the content that
        // paints it: it is converted once for each color space
        const string Shared = " /Type /XObject /Subtype /Form /BBox [0 0 50 50] /Resources 9 0 R";
        var document = CreateRedactionDocument(
            "/DeviceRGB cs /X Do q 1 0 0 1 50 0 cm /Lab cs /A Do Q q 1 0 0 1 100 0 cm /DeviceRGB cs /B Do Q",
            "/XObject << /X 6 0 R /A 7 0 R /B 8 0 R >> /ColorSpace << /Lab [/Lab << /WhitePoint [0.9505 1 1.089] /Range [-100 100 -100 100] >>] >>",
            HandWrittenPdf.Stream("1 0 0 sc 0 0 50 50 re f", " /Type /XObject /Subtype /Form /BBox [0 0 50 50]"),
            HandWrittenPdf.Stream("/X Do", Shared),
            HandWrittenPdf.Stream("/X Do", Shared),
            "<< /XObject << /X 6 0 R >> >>");

        document.ConvertColors(PdfDeviceColorSpace.Gray);

        using var image = PdfRenderer.RenderPage(PdfDocument.Open(document.ToByteArray()).Pages[0], new PdfRenderOptions { Dpi = 72, Background = null });
        foreach (var x in new[] { 25, 75, 125 })
        {
            Assert.Equal(255, image.Frames[0][x, image.Height - 25].A);
        }

        Assert.Equal(0, image.Frames[0][175, image.Height - 25].A);
    }

    [Fact]
    public void ConvertColors_GlyphsThatPaintAFormInSeveralColorSpaces()
    {
        // The resources of the glyphs are those of the font (9.6.4): the form is converted for each color space, and both
        // glyphs find their copy, and the one that does not change still finds the form
        var document = CreateRedactionDocument(
            "BT /F2 50 Tf 0 100 Td (abc) Tj ET",
            "/Font << /F2 6 0 R >>",
            "<< /Type /Font /Subtype /Type3 /FontBBox [0 0 1000 1000] /FontMatrix [0.001 0 0 0.001 0 0] /CharProcs << /a 7 0 R /b 8 0 R /c 9 0 R >> /Encoding << /Differences [97 /a /b /c] >> /FirstChar 97 /LastChar 99 /Widths [1000 1000 1000] /Resources << /XObject << /X 10 0 R >> /ColorSpace << /CS0 [/Indexed /DeviceRGB 1 <0000FF00FF00>] /Lab [/Lab << /WhitePoint [0.9505 1 1.089] /Range [-100 100 -100 100] >>] >> >> >>",
            HandWrittenPdf.Stream("1000 0 d0 /DeviceRGB cs /X Do"),
            HandWrittenPdf.Stream("1000 0 d0 /Lab cs /X Do"),
            HandWrittenPdf.Stream("1000 0 d0 /CS0 cs /X Do"),
            HandWrittenPdf.Stream("1 sc 0 0 1000 1000 re f", " /Type /XObject /Subtype /Form /BBox [0 0 1000 1000]"));

        document.ConvertColors(PdfDeviceColorSpace.Gray);

        using var image = PdfRenderer.RenderPage(PdfDocument.Open(document.ToByteArray()).Pages[0], new PdfRenderOptions { Dpi = 72, Background = null });
        foreach (var x in new[] { 25, 75, 125 })
        {
            var pixel = image.Frames[0][x, image.Height - 125];
            Assert.Equal(255, pixel.A);
            Assert.True(pixel.R == pixel.G && pixel.G == pixel.B, $"The pixel at {x} is {pixel}");
        }
    }

    [Fact]
    public void ConvertColors_ReportsTheSoftMasksAndTheDefaultAppearances()
    {
        var document = CreateRedactionDocument(
            "/GS1 gs 0 0 10 10 re f",
            "/ExtGState << /GS1 << /SMask << /S /Luminosity /G 6 0 R >> >> >>",
            HandWrittenPdf.Stream("1 0 0 rg 0 0 10 10 re f", " /Type /XObject /Subtype /Form /BBox [0 0 10 10] /Group << /S /Transparency >>"));
        document.Catalog[PdfNames.AcroForm] = new PdfDictionary { [PdfName.Create("DA")] = new PdfString("/Helv 0 Tf 1 0 0 rg"u8.ToArray(), isHexadecimal: false) };

        var result = document.ConvertColors(PdfDeviceColorSpace.Gray);

        Assert.Contains(result.KeptColors, item => item.Contains("soft masks", StringComparison.Ordinal));
        Assert.Contains(result.KeptColors, item => item.Contains("/DA", StringComparison.Ordinal));
    }

    [Fact]
    public void ConvertColors_AShadingWhoseFunctionTakesTooManyInputs_IsKept()
    {
        var document = CreateRedactionDocument(
            "/Sh1 sh",
            "/Shading << /Sh1 << /ShadingType 2 /ColorSpace /DeviceRGB /Coords [0 0 100 0] /Function << /FunctionType 4 /Domain [0 1 0 1 0 1] /Range [0 1 0 1 0 1] /Length 9 >> >> >>");

        var result = document.ConvertColors(PdfDeviceColorSpace.Gray);

        Assert.Equal(0, result.ShadingCount);
    }

    [Fact]
    public void ConvertColors_ToCmyk_AGrayImageUsesTheBlackInk()
    {
        var document = CreateRedactionDocument(
            "q 100 0 0 100 0 0 cm /Im1 Do Q",
            "/XObject << /Im1 6 0 R >>",
            HandWrittenPdf.Stream("\u0080\u0080", " /Type /XObject /Subtype /Image /Width 2 /Height 1 /ColorSpace /DeviceGray /BitsPerComponent 8"));

        document.ConvertColors(PdfDeviceColorSpace.Cmyk);

        var image = Assert.Single(PdfDocument.Open(document.ToByteArray()).Pages[0].GetImages());
        Assert.Equal("DeviceCMYK", image.Dictionary.GetName(PdfNames.ColorSpace)!.Value);
        var data = ((PdfStream)image.Reference!.Resolve()!).GetDecodedData();
        Assert.Equal([0, 0, 0, 127, 0, 0, 0, 127], data);
    }

    [Fact]
    public void ConvertColors_AFormAndAnAnnotation()
    {
        var document = CreateRedactionDocument(
            "/X1 Do",
            "/XObject << /X1 6 0 R >>",
            HandWrittenPdf.Stream("1 0 0 rg 0 0 10 10 re f", " /Type /XObject /Subtype /Form /BBox [0 0 10 10] /Group << /S /Transparency /CS /DeviceRGB >>"));
        document.Pages[0].Dictionary[PdfName.Create("Annots")] = new PdfArray { new PdfDictionary { [PdfNames.Type] = PdfName.Create("Annot"), [PdfNames.Subtype] = PdfName.Create("Square"), [PdfName.Create("Rect")] = PdfArray.FromNumbers(0, 0, 10, 10), [PdfName.Create("C")] = PdfArray.FromNumbers(1, 0, 0) } };

        var result = document.ConvertColors(PdfDeviceColorSpace.Gray);

        Assert.Equal(1, result.AnnotationCount);
        var read = PdfDocument.Open(document.ToByteArray());
        var form = (PdfStream)read.Pages[0].Resources!.Get<PdfDictionary>(PdfNames.XObject)!.GetResolved(PdfName.Create("X1"))!;
        Assert.Matches(@"^0\.\d+ g", Encoding.ASCII.GetString(form.GetDecodedData()));
        Assert.Equal("DeviceGray", form.Dictionary.Get<PdfDictionary>(PdfNames.Group)!.GetName(PdfName.Create("CS"))!.Value);
        Assert.Single(read.Pages[0].Annotations[0].Dictionary.Get<PdfArray>(PdfName.Create("C"))!);
    }

    [Fact]
    public void ConvertColors_AJpegImageStaysJpeg()
    {
        using var photo = new Image<Rgba32>(16, 16, new Rgba32(30, 120, 220, 255));
        var builder = new PdfDocument();
        builder.Pages.Add(new PdfSize(100, 100)).CreateContentBuilder().DrawImage(PdfImage.FromImageAsJpeg(photo), 0, 0, 100, 100);
        var document = PdfDocument.Open(builder.ToByteArray());

        var result = document.ConvertColors(PdfDeviceColorSpace.Cmyk);

        Assert.Equal(1, result.ImageCount);
        var image = Assert.Single(PdfDocument.Open(document.ToByteArray()).Pages[0].GetImages());
        Assert.Equal("DCTDecode", Assert.Single(image.Filters).Value);
        Assert.Equal("DeviceCMYK", image.Dictionary.GetName(PdfNames.ColorSpace)!.Value);
        using var decoded = image.Decode();
        var pixel = decoded!.Frames[0][8, 8];
        Assert.True(pixel.B >= 150 && pixel.R <= 90 && pixel.B > pixel.G && pixel.G > pixel.R, pixel.ToString());
    }

    [Fact]
    public void ConvertColors_AnInlineImage()
    {
        var document = CreateRedactionDocument("q 10 0 0 10 0 0 cm BI /W 1 /H 1 /BPC 8 /CS /RGB ID ÿ\u0000\u0000 EI Q");

        var result = document.ConvertColors(PdfDeviceColorSpace.Gray);

        Assert.Equal(1, result.ImageCount);
        var image = Assert.Single(PdfDocument.Open(document.ToByteArray()).Pages[0].GetImages());
        Assert.True(image.IsInline);
        Assert.Equal("DeviceGray", image.Dictionary.GetName(PdfNames.ColorSpace)!.Value);
    }

    /// <summary>A document whose page is a scan: a page of text on a tinted gradient rendered at 150 pixels per inch, stored without loss.</summary>
    private static (PdfDocument Document, Image<Rgba32> Scan) CreateScannedDocument()
    {
        var source = new PdfDocument();
        var font = PdfFont.GetStandardFont(PdfStandardFont.TimesRoman);
        var builder = source.Pages.Add(PdfSize.Letter).CreateContentBuilder()
            .PaintShading(PdfShading.Axial(PdfDeviceColorSpace.Rgb, 0, 0, 0, 792, PdfFunction.Exponential(PdfColor.FromRgb(0.97, 0.95, 0.88), PdfColor.FromRgb(0.92, 0.93, 0.97))));
        for (var line = 0; line < 30; line++)
        {
            builder.DrawText("Minutes of the meeting of the board, item " + line.ToString(CultureInfo.InvariantCulture) + ": the budget is approved.", font, 12, 72, 720 - (line * 20));
        }

        builder.SetFillColor(PdfColor.FromRgb(0.7, 0.1, 0.1)).Rectangle(400, 60, 120, 80).Fill();
        var scan = Rendering.PdfRenderer.RenderPage(source.Pages[0], new Rendering.PdfRenderOptions { Dpi = 150 });
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.Letter).CreateContentBuilder().DrawImage(PdfImage.FromImage(scan), 0, 0, 612, 792);
        return (PdfDocument.Open(document.ToByteArray()), scan);
    }

    [Fact]
    public void Example_CompressScannedImages()
    {
        var (document, scan) = CreateScannedDocument();
        using var original = scan;
        var before = document.ToByteArray().Length;

        #region Pdf_CompressScannedImages
        // Splits the scanned pages into a sharp mask of the text and two small JPEG images
        var count = document.CompressScannedImages();
        #endregion

        Assert.Equal(1, count);
        var bytes = document.ToByteArray();
        Assert.True(bytes.Length * 3 < before, $"{bytes.Length} bytes, {before} before");
        var page = PdfDocument.Open(bytes).Pages[0];
        Assert.HasCount(2, page.GetImages());

        // The page looks like the scan
        using var rendered = Rendering.PdfRenderer.RenderPage(page, new Rendering.PdfRenderOptions { Dpi = 150 });
        Assert.Equal(original.Width, rendered.Width);
        long difference = 0;
        for (var y = 0; y < original.Height; y++)
        {
            for (var x = 0; x < original.Width; x++)
            {
                var (expected, actual) = (original.Frames[0][x, y], rendered.Frames[0][x, y]);
                difference += Math.Abs(expected.R - actual.R) + Math.Abs(expected.G - actual.G) + Math.Abs(expected.B - actual.B);
            }
        }

        var mean = difference / (3.0 * original.Width * original.Height);
        Assert.True(mean < 4, $"The mean difference is {mean}");
    }

    [Fact]
    public void CompressScannedImages_SeveralImagesOfAPage()
    {
        var (_, scan) = CreateScannedDocument();
        using var original = scan;
        using var top = scan.Clone();
        top.Crop(new Rectangle(0, 0, scan.Width, scan.Height / 2));
        using var bottom = scan.Clone();
        bottom.Crop(new Rectangle(0, scan.Height / 2, scan.Width, scan.Height / 2));
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.Letter).CreateContentBuilder()
            .DrawImage(PdfImage.FromImage(top), 0, 396, 612, 396)
            .DrawImage(PdfImage.FromImage(bottom), 0, 0, 612, 396);
        document = PdfDocument.Open(document.ToByteArray());
        var options = new PdfScanCompressionOptions { MinPageCoverage = 0.4 };

        Assert.Equal(2, document.CompressScannedImages(options));

        document = PdfDocument.Open(document.ToByteArray());
        Assert.HasCount(4, document.Pages[0].GetImages());
        Assert.Equal(0, document.CompressScannedImages(options));
    }

    [Fact]
    public void CompressScannedImages_AScanOfSeveralPagesIsCompressedOnce()
    {
        var (single, scan) = CreateScannedDocument();
        using var original = scan;
        var image = PdfImage.FromImage(scan);
        var document = new PdfDocument();
        for (var i = 0; i < 10; i++)
        {
            // The scan is also painted twice on a page, and by some pages at half its size
            var builder = document.Pages.Add(i % 2 == 0 ? PdfSize.Letter : new PdfSize(306, 396)).CreateContentBuilder();
            builder.DrawImage(image, 0, 0, i % 2 == 0 ? 612 : 306, i % 2 == 0 ? 792 : 396);
            if (i == 0)
            {
                builder.DrawImage(image, 0, 0, 612, 792);
            }
        }

        document = PdfDocument.Open(document.ToByteArray());
        Assert.Equal(1, single.CompressScannedImages());

        Assert.Equal(11, document.CompressScannedImages());

        // The images of the two sizes, and the pages
        var (expected, actual) = (single.ToByteArray().Length, document.ToByteArray().Length);
        Assert.True(actual < (2 * expected) + 10_000, $"{actual} bytes, {expected} for a page");
        var references = PdfDocument.Open(document.ToByteArray()).Pages.SelectMany(page => page.GetImages()).Select(item => item.Reference).Distinct();
        Assert.HasCount(4, references);
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void CompressScannedImages_AScanWhoseColorsAreThoseOfEachPage()
    {
        // The default color space of the second page replaces the white of the scan by pink
        var random = new Random(0);
        var pixels = string.Create(400 * 400, random, static (span, random) =>
        {
            for (var i = 0; i < span.Length; i++)
            {
                var isInk = i % 400 % 20 < 4 && i / 400 % 20 < 4;
                span[i] = (char)(isInk ? 10 : random.Next(225, 250));
            }
        });
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 /MediaBox [0 0 200 200] >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /Resources << /XObject << /Im1 6 0 R >> >> /Contents 5 0 R >>")
            .Add(4, "<< /Type /Page /Parent 2 0 R /Resources << /XObject << /Im1 6 0 R >> /ColorSpace << /DefaultGray [/Separation /Red /DeviceRGB << /FunctionType 2 /Domain [0 1] /C0 [0 0 0] /C1 [1 0.7 0.7] /N 1 >>] >> >> /Contents 5 0 R >>")
            .Add(5, HandWrittenPdf.Stream("q 200 0 0 200 0 0 cm /Im1 Do Q"))
            .Add(6, HandWrittenPdf.Stream(pixels, " /Type /XObject /Subtype /Image /Width 400 /Height 400 /ColorSpace /DeviceGray /BitsPerComponent 8"));
        var document = PdfDocument.Open(file.ToArray());

        Assert.Equal(2, document.CompressScannedImages());

        var read = PdfDocument.Open(document.ToByteArray());
        AssertPaper(read.Pages[0], 237, 237);
        AssertPaper(read.Pages[1], 237, 166);

        static void AssertPaper(PdfPage page, byte red, byte green)
        {
            using var image = page.Render(new PdfRenderOptions { Dpi = 72, UseSystemFonts = false });
            AssertColor(Pixel(image, 106, 106), red, green, green, tolerance: 20);
        }
    }

    [Fact]
    public void CompressScannedImages_AFinePatternTakesATimeInProportionOfItsPixels()
    {
        // Dots that cover the page: only a corner has the color of the paper, which the cells of the background take one after
        // the other. It took minutes when each step looked at all the cells.
        const int Size = 2000;
        using var image = new Image<Rgba32>(Size, Size, new Rgba32(255, 255, 255, 255));
        for (var y = 0; y < Size; y++)
        {
            for (var x = 0; x < Size; x++)
            {
                if ((x > 100 || y > 100) && x % 4 < 2 && y % 3 == 0)
                {
                    image.Frames[0][x, y] = new Rgba32(0, 0, 0, 255);
                }
            }
        }

        var document = new PdfDocument();
        document.Pages.Add(new PdfSize(1440, 1440)).CreateContentBuilder().DrawImage(PdfImage.FromImage(image), 0, 0, 1440, 1440);

        // The file has the image: whether its layers are smaller does not matter
        Assert.InRange(document.CompressScannedImages(new PdfScanCompressionOptions { BackgroundResolution = 100 }), 0, 1);
    }

    [Fact]
    public void CompressScannedImages_KeepsTheSmallImagesAndThePhotos()
    {
        using var small = new Image<Rgba32>(40, 40, new Rgba32(10, 10, 10, 255));
        using var photo = new Image<Rgba32>(300, 400, new Rgba32(120, 160, 200, 255));
        var document = new PdfDocument();
        var page = document.Pages.Add(PdfSize.Letter);
        page.CreateContentBuilder()
            .DrawImage(PdfImage.FromImage(small), 0, 0, 612, 792)
            .DrawImage(PdfImage.FromImage(photo), 0, 0, 612, 792);

        Assert.Equal(0, page.CompressScannedImages());
        Assert.HasCount(2, page.GetImages());
    }

    [Fact]
    public void CompressScannedImages_AnImageWithItsOwnTransparency_IsKept()
    {
        var pixels = new string('\u0080', 200 * 200);
        var document = CreateRedactionDocument(
            "q 200 0 0 200 0 0 cm /Im1 Do Q",
            "/XObject << /Im1 6 0 R >>",
            HandWrittenPdf.Stream(pixels, " /Type /XObject /Subtype /Image /Width 200 /Height 200 /ColorSpace /DeviceGray /BitsPerComponent 8 /SMaskInData 1"));

        Assert.Equal(0, document.CompressScannedImages());
    }

    [Fact]
    public void CompressScannedImages_Options()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new PdfScanCompressionOptions { MinPageCoverage = 2 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new PdfScanCompressionOptions { JpegQuality = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new PdfScanCompressionOptions { BackgroundResolution = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new PdfColorConversionOptions { JpegQuality = 101 });
    }
}
