using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.SnapshotTesting;

namespace Meziantou.Framework.Pdf.Tests;

public sealed class PdfWriterTests
{
    private static readonly PdfSaveOptions Uncompressed = new() { CompressStreams = false, UseObjectStreams = false };

    [Fact]
    public void GoldenMinimalDocument()
    {
        var document = new PdfDocument();
        var page = document.Pages.Add(new PdfSize(200, 100));
        page.CreateContentBuilder()
            .SetFillRgb(1, 0, 0)
            .Rectangle(10, 10, 50, 30)
            .Fill()
            .DrawText("Hello", PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 12, 20, 60);

        Snapshot.Validate(Encoding.Latin1.GetString(document.ToByteArray(Uncompressed)));
    }

    [Fact]
    public void GoldenObjectStreams()
    {
        var document = new PdfDocument();
        document.Pages.Add(new PdfSize(200, 100)).CreateContentBuilder().MoveTo(0, 0).LineTo(10, 10).Stroke();

        var bytes = document.ToByteArray(new PdfSaveOptions { CompressStreams = false, UseObjectStreams = true });

        Snapshot.Validate(bytes, SnapshotType.Create("pdf"));
    }

    [Fact]
    public void SavingIsDeterministic()
    {
        static byte[] Create()
        {
            var document = new PdfDocument();
            document.Information.Title = "Same";
            document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawText("Same", PdfFont.GetStandardFont(PdfStandardFont.TimesRoman), 10, 10, 10);
            return document.ToByteArray();
        }

        Assert.Equal(Create(), Create());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void RoundTrip(bool compress, bool objectStreams)
    {
        var document = CreateRichDocument();

        var saved = document.ToByteArray(new PdfSaveOptions { CompressStreams = compress, UseObjectStreams = objectStreams });
        var read = PdfDocument.Open(saved);

        Assert.False(read.IsRepaired);
        Assert.Equal(PdfVersion.Pdf17, read.Version);
        Assert.Equal(3, read.Pages.Count);
        Assert.Equal("Title \u00E9\u4E2D", read.Information.Title);
        Assert.Equal("Author", read.Information.Author);
        Assert.Equal(new DateTimeOffset(2024, 1, 2, 3, 4, 5, TimeSpan.FromHours(-5)), read.Information.CreationDate);
        Assert.Equal("Page 1\nSecond line", read.Pages[0].ExtractText());
        Assert.Equal("Page 2", read.Pages[1].ExtractText());
        Assert.Equal(PdfSize.Letter.Width, read.Pages[2].MediaBox.Width);
        Assert.Equal(90, read.Pages[2].Rotation);

        Assert.HasCount(2, read.Outlines);
        Assert.Equal("Chapter 1", read.Outlines[0].Title);
        Assert.Same(read.Pages[0], read.Outlines[0].Destination!.Page);
        Assert.Single(read.Outlines[0].Children);
        Assert.Equal("Section 1.1", read.Outlines[0].Children[0].Title);
        Assert.Equal(PdfDestinationKind.Xyz, read.Outlines[0].Children[0].Destination!.Kind);
        Assert.Equal(700, read.Outlines[0].Children[0].Destination!.Top);
        Assert.True(read.Outlines[0].IsOpen);
        Assert.True(read.Outlines[1].IsBold);
        Assert.Equal(PdfColor.FromRgb(1, 0, 0), read.Outlines[1].Color);

        var links = read.Pages[0].Annotations.OfType<PdfLinkAnnotation>().ToList();
        Assert.HasCount(2, links);
        Assert.Equal(new Uri("https://www.meziantou.net/"), links[0].Uri);
        Assert.Same(read.Pages[1], links[1].Destination!.Page);
        Assert.Equal(new PdfRectangle(10, 20, 110, 40), links[0].Rectangle);
    }

    [Fact]
    public void RoundTripKeepsTheObjectGraph()
    {
        var document = CreateRichDocument();
        var first = document.ToByteArray(Uncompressed);

        var second = PdfDocument.Open(first).ToByteArray(Uncompressed);

        // A document written by the library and read back is written with the same objects; only the /ID differs
        Assert.Equal(RemoveId(first), RemoveId(second));
    }

    [Fact]
    public void RoundTripValidator()
    {
        var file = CreateRichDocument().ToByteArray();

        #region Pdf_ValidateRoundTrip
        var result = PdfRoundTripValidator.Validate(file);
        Assert.True(result.Succeeded, result.Failure?.ToString()); // Failure.Kind tells which check failed
        #endregion

        Assert.True(result.AreOutputsIdentical);
        Assert.True(result.AreOutputsStructurallyEquivalent);
        Assert.True(result.ComparesBytes);
        Assert.HasCount(3, result.OriginalSummary.Pages);
        Assert.Equal(result.FirstSummary!.Digest, result.SecondSummary!.Digest);
        Assert.Equal(1, result.FirstSummary.ObjectTypes["Catalog"]);
        Assert.Equal(3, result.FirstSummary.ObjectTypes["Page"]);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    public void RoundTripValidatorWithSaveOptions(bool compress, bool objectStreams, bool linearize)
    {
        var options = new PdfSaveOptions { CompressStreams = compress, UseObjectStreams = objectStreams, Linearize = linearize };

        var result = PdfRoundTripValidator.Validate(CreateRichDocument(), options);

        Assert.True(result.Succeeded, result.Failure?.ToString());
    }

    [Fact]
    public void RoundTripValidatorOfEncryptedDocumentComparesTheStructureOnly()
    {
        var document = CreateRichDocument();
        document.Encryption = new PdfEncryption("user", "owner") { Algorithm = PdfEncryptionAlgorithm.AesWith256BitKey };

        var result = PdfRoundTripValidator.Validate(document, readOptions: new PdfReadOptions { Password = "user" });

        Assert.True(result.Succeeded, result.Failure?.ToString());
        Assert.False(result.ComparesBytes);
        Assert.True(result.AreOutputsStructurallyEquivalent);
    }

    [Fact]
    public void RoundTripValidatorReportsUnreadableOutputs()
    {
        var document = CreateRichDocument();
        document.Encryption = new PdfEncryption("user", "owner");

        var result = PdfRoundTripValidator.Validate(document);

        Assert.Equal(PdfRoundTripFailureKind.ReadBackFailed, result.Failure!.Kind);
        Assert.Null(result.SecondOutput);
    }

    [Fact]
    public void InformationThatIsNotADictionaryIsNotWritten()
    {
        // /Info refers to an object the file does not have: the null object, which a second save would leave out
        var file = HandWrittenPdf.CreateSimple();
        file.Trailer = "<< /Size {size} /Root 1 0 R /Info 9 0 R >>";

        var result = PdfRoundTripValidator.Validate(file.ToArray(), saveOptions: Uncompressed);

        Assert.True(result.Succeeded, result.Failure?.ToString());
        Assert.DoesNotContain("/Info", Encoding.Latin1.GetString(result.FirstOutput.Span), StringComparison.Ordinal);
    }

    [Fact]
    public void NullTrailerEntriesAreNotWritten()
    {
        // A private entry of the trailer that refers to an object the file does not have is the null object
        var file = HandWrittenPdf.CreateSimple();
        file.Trailer = "<< /Size {size} /Root 1 0 R /Private 9 0 R >>";

        var result = PdfRoundTripValidator.Validate(file.ToArray(), saveOptions: Uncompressed);

        Assert.True(result.Succeeded, result.Failure?.ToString());
        Assert.DoesNotContain("/Private", Encoding.Latin1.GetString(result.FirstOutput.Span), StringComparison.Ordinal);
    }

    [Fact]
    public void ObjectsThatReferToTheNullObjectAreNotWritten()
    {
        // The object 6 is a reference to the object 7, which is null: the reference to it is the null object
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R /Private 6 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Extra [6 0 R] >>")
            .Add(6, "7 0 R")
            .Add(7, "null");

        foreach (var options in new[] { Uncompressed, new PdfSaveOptions { Linearize = true } })
        {
            var result = PdfRoundTripValidator.Validate(file.ToArray(), saveOptions: options);

            Assert.True(result.Succeeded, result.Failure?.ToString());
            Assert.Equal(3, result.FirstSummary!.ObjectCount);
        }
    }

    [Theory]
    [InlineData(7)]
    [InlineData(5000)]
    [InlineData(1_000_000)]
    public void ObjectsWithLargeNumbers(int number)
    {
        static byte[] Create(int number) => new HandWrittenPdf()
            .Add(1, string.Create(CultureInfo.InvariantCulture, $"<< /Type /Catalog /Pages 2 0 R /Private {number} 0 R >>"))
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, string.Create(CultureInfo.InvariantCulture, $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Extra [{number} 0 R] >>"))
            .Add(number, "<< /Value 42 >>")
            .ToArray();

        // The numbers of the file do not change what a full save writes
        foreach (var options in new[] { Uncompressed, new PdfSaveOptions { CompressStreams = false, UseObjectStreams = true }, new PdfSaveOptions { Linearize = true } })
        {
            var saved = PdfDocument.Open(Create(number)).ToByteArray(options);

            Assert.Equal(PdfDocument.Open(Create(6)).ToByteArray(options), saved);
            Assert.Equal(42, PdfDocument.Open(saved).Catalog.Get<PdfDictionary>(PdfName.Create("Private"))!.Get<PdfInteger>(PdfName.Create("Value"))!.Value);
        }
    }

    [Fact]
    public void DocumentSummaryDoesNotDependOnObjectNumbers()
    {
        var document = CreateRichDocument();
        var compact = PdfDocument.Open(document.ToByteArray(new PdfSaveOptions { UseObjectStreams = true }));
        var linearized = PdfDocument.Open(document.ToByteArray(new PdfSaveOptions { Linearize = true }));

        var first = PdfDocumentSummary.Create(compact);
        var second = PdfDocumentSummary.Create(linearized);
        Assert.Equal(first.Pages, second.Pages);

        compact.Pages[0].Rotation = 180;
        var changed = PdfDocumentSummary.Create(compact);
        Assert.NotEqual(first.Digest, changed.Digest);
        Assert.Equal(180, changed.Pages[0].Rotation);
        Assert.NotEqual(first.Pages[0], changed.Pages[0]);
    }

    [Fact]
    public void UnreachableObjectsAreNotWritten()
    {
        var document = new PdfDocument();
        document.Objects.Add(new PdfDictionary { [PdfName.Create("Orphan")] = PdfBoolean.True });
        document.Pages.Add(PdfSize.A5);

        var text = Encoding.Latin1.GetString(document.ToByteArray(Uncompressed));

        Assert.DoesNotContain("Orphan", text, StringComparison.Ordinal);
    }

    [Fact]
    public void RemovedPagesAreNotWritten()
    {
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A5).CreateContentBuilder().DrawText("Kept", PdfFont.GetStandardFont(PdfStandardFont.Courier), 10, 10, 10);
        document.Pages.Add(PdfSize.A5).CreateContentBuilder().DrawText("Removed", PdfFont.GetStandardFont(PdfStandardFont.Courier), 10, 10, 10);
        document.Pages.RemoveAt(1);

        var read = PdfDocument.Open(document.ToByteArray(Uncompressed));

        Assert.Single(read.Pages);
        Assert.Equal("Kept", read.Pages[0].ExtractText());
        Assert.DoesNotContain("Removed", Encoding.Latin1.GetString(document.ToByteArray(Uncompressed)), StringComparison.Ordinal);
    }

    [Fact]
    public void ARemovedPageThatAPageHasInItsKidsIsNotWritten()
    {
        // A page has no children: its /Kids does not put the page back in the page tree
        var document = PdfDocument.Open(new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 /MediaBox [0 0 200 200] >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /Private (Removed) >>")
            .Add(4, "<< /Type /Page /Parent 2 0 R /Kids [3 0 R] >>")
            .ToArray());
        document.Pages.RemoveAt(0);

        var saved = document.ToByteArray(Uncompressed);

        Assert.Single(PdfDocument.Open(saved).Pages);
        Assert.DoesNotContain("Removed", Encoding.Latin1.GetString(saved), StringComparison.Ordinal);
    }

    [Fact]
    public void IncrementalSaveAppendsTheChanges()
    {
        var original = HandWrittenPdf.CreateSimple().ToArray();
        var document = PdfDocument.Open(original);
        document.Information.Title = "Changed";
        document.Pages[0].CreateContentBuilder().DrawText("World", PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 12, 72, 700);

        using var output = new MemoryStream();
        document.SaveIncremental(output, Uncompressed);
        var updated = output.ToArray();

        Assert.Equal(original, updated.AsSpan(0, original.Length).ToArray());
        var appended = Encoding.Latin1.GetString(updated.AsSpan(original.Length));
        Assert.Contains("/Prev ", appended, StringComparison.Ordinal);
        Assert.DoesNotContain("\n4 0 obj", appended, StringComparison.Ordinal);
        Assert.StartsWith("3 0 obj", appended, StringComparison.Ordinal);

        var read = PdfDocument.Open(updated);
        Assert.False(read.IsRepaired);
        Assert.Equal("Changed", read.Information.Title);
        Assert.Equal("Hello\nWorld", read.Pages[0].ExtractText());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void IncrementalSaveOfAnUnchangedDocumentWritesTheOriginalFile(bool xrefStream)
    {
        var file = HandWrittenPdf.CreateSimple();
        file.UseXrefStream = xrefStream;
        var original = file.ToArray();
        var document = PdfDocument.Open(original);
        _ = document.Pages[0].ExtractText();

        using var output = new MemoryStream();
        document.SaveIncremental(output);

        Assert.Equal(original, output.ToArray());
    }

    [Fact]
    public void IncrementalSaveOfAChangedTrailerWritesAnUpdate()
    {
        var original = HandWrittenPdf.CreateSimple().ToArray();
        var document = PdfDocument.Open(original);
        document.Trailer[PdfName.Create("Private")] = PdfString.FromText("value");

        using var output = new MemoryStream();
        document.SaveIncremental(output);
        var appended = Encoding.Latin1.GetString(output.ToArray().AsSpan(original.Length));

        // A cross-reference section has at least one subsection (7.5.4): the update without objects is not written as an empty one
        Assert.DoesNotContain("xref\ntrailer", appended, StringComparison.Ordinal);
        Assert.StartsWith("1 0 obj", appended, StringComparison.Ordinal);
        Assert.Equal("value", PdfDocument.Open(output.ToArray()).Trailer.Get<PdfString>(PdfName.Create("Private"))!.ToText());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SaveMethodsWriteTheSameBytes(bool incremental)
    {
        var document = incremental ? PdfDocument.Open(CreateRichDocument().ToByteArray()) : CreateRichDocument();
        document.Information.Subject = "Changed";
        byte[] Save(Action<Stream> save)
        {
            using var stream = new MemoryStream();
            save(stream);
            return stream.ToArray();
        }

        var expected = incremental ? Save(s => document.SaveIncremental(s)) : document.ToByteArray();

        Assert.Equal(expected, incremental ? Save(s => document.SaveIncrementalAsync(s, cancellationToken: XunitCancellationToken).GetAwaiter().GetResult()) : Save(s => document.Save(s)));
        Assert.Equal(expected, incremental ? Save(s => document.SaveIncremental(s)) : Save(s => document.SaveAsync(s, cancellationToken: XunitCancellationToken).GetAwaiter().GetResult()));
        if (!incremental)
        {
            var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".pdf");
            try
            {
                document.Save(path);
                Assert.Equal(expected, File.ReadAllBytes(path));
            }
            finally
            {
                File.Delete(path);
            }
        }
    }

    [Fact]
    public void SaveReplacesTheContentOfAnExistingFile()
    {
        using var directory = TemporaryDirectory.Create();
        var path = directory.GetFullPath("file.pdf");
        var document = CreateRichDocument();
        File.WriteAllBytes(path, new byte[1_000_000]);

        document.Save(path);

        Assert.Equal(document.ToByteArray(), File.ReadAllBytes(path));
        Assert.Equal([path.Value], Directory.GetFiles(directory.FullPath));
    }

    [Fact]
    public void SaveKeepsAFileThatCannotBeOpened()
    {
        using var directory = TemporaryDirectory.Create();
        var path = directory.GetFullPath("file.pdf");
        File.WriteAllText(path, "content");
        File.SetAttributes(path, FileAttributes.ReadOnly);
        try
        {
            CreateRichDocument().Save(path);

            // A privileged user of Unix can write to a read-only file
            Assert.False(OperatingSystem.IsWindows());
            Assert.True(Environment.IsPrivilegedProcess);
        }
        catch (UnauthorizedAccessException)
        {
            Assert.Equal("content", File.ReadAllText(path));
        }
        finally
        {
            File.SetAttributes(path, FileAttributes.Normal);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SaveDeletesOnlyTheFileItCreatesWhenTheSerializationFails(bool exists)
    {
        using var directory = TemporaryDirectory.Create();
        var path = directory.GetFullPath("file.pdf");
        if (exists)
        {
            File.WriteAllText(path, "content");
        }

        // The data of the streams of the document cannot be read anymore
        var input = new MemoryStream(CreateRichDocument().ToByteArray(new PdfSaveOptions { UseObjectStreams = false }));
        var document = PdfDocument.OpenSeekable(input);
        input.Dispose();

        Assert.ThrowsAny<Exception>(() => document.Save(path));

        Assert.Equal(exists, File.Exists(path));
    }

    [Fact]
    public void LargeDocumentsAreWrittenThroughABoundedBuffer()
    {
        var document = new PdfDocument();
        var image = new byte[300_000];
        RandomNumberGenerator.Fill(image);
        for (var i = 0; i < 20; i++)
        {
            var stream = new PdfStream();
            stream.SetEncodedData(image);
            document.Pages.Add(PdfSize.A4).Dictionary[PdfName.Create("Private")] = document.Objects.Add(stream);
        }

        using var output = new WriteCountingStream();
        document.Save(output);

        // The file is written in blocks as it is serialized, not in one write of the whole file
        Assert.True(output.Length > 20 * image.Length);
        Assert.True(output.LargestWrite < 2 * image.Length, $"Largest write: {output.LargestWrite}");
        Assert.Equal(document.ToByteArray(), output.ToArray());
    }

    [Fact]
    public async Task SaveAsyncObservesCancellation()
    {
        var document = CreateRichDocument();
        using var canceled = new CancellationTokenSource();
        await canceled.CancelAsync();

        using var output = new MemoryStream();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => document.SaveAsync(output, cancellationToken: canceled.Token));
        Assert.Equal(0, output.Length);

        var incremental = PdfDocument.Open(document.ToByteArray());
        incremental.Information.Title = "Changed";
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => incremental.SaveIncrementalAsync(output, cancellationToken: canceled.Token));
        Assert.Equal(0, output.Length);
    }

    [Fact]
    public async Task SaveIncrementalAsyncObservesCancellationBetweenBlocks()
    {
        var original = new PdfDocument();
        var data = new byte[1_000_000];
        RandomNumberGenerator.Fill(data);
        var stream = new PdfStream();
        stream.SetEncodedData(data);
        original.Pages.Add(PdfSize.A4).Dictionary[PdfName.Create("Private")] = original.Objects.Add(stream);
        var document = PdfDocument.Open(original.ToByteArray(new PdfSaveOptions { CompressStreams = false }));
        document.Information.Title = "Changed";

        // The original file is written first; the token is canceled while it is written, before the update
        using var cancellation = new CancellationTokenSource();
        using var output = new WriteCountingStream { OnWrite = cancellation.Cancel };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => document.SaveIncrementalAsync(output, cancellationToken: cancellation.Token));
        Assert.Equal(1, output.WriteCount);
    }

    [Theory]
    [InlineData(10, false)]
    [InlineData(1000, true)]
    public void TheEntriesOfALargeCrossReferenceStreamAreWrittenAsDifferences(int count, bool hasPredictor)
    {
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4);
        var array = new PdfArray();
        for (var i = 0; i < count; i++)
        {
            array.Add(document.Objects.Add(PdfString.FromText("Object " + i.ToString(CultureInfo.InvariantCulture))));
        }

        document.Catalog[PdfName.Create("Private")] = array;
        var bytes = document.ToByteArray();

        var text = Encoding.Latin1.GetString(bytes);
        var xref = text[text.LastIndexOf(" 0 obj", StringComparison.Ordinal)..];
        Assert.Equal(hasPredictor, xref.Contains("/DecodeParms <</Predictor 12 /Columns ", StringComparison.Ordinal));
        if (hasPredictor)
        {
            Assert.HasCountLessThan(600, xref);
        }

        // An update of the file has a cross-reference stream too
        document = PdfDocument.Open(bytes);
        document.Information.Title = "Changed";
        using var output = new MemoryStream();
        document.SaveIncremental(output);
        foreach (var file in new[] { bytes, output.ToArray() })
        {
            var read = PdfDocument.Open(file);
            Assert.False(read.IsRepaired);
            var values = Assert.IsType<PdfArray>(read.Catalog[PdfName.Create("Private")]);
            Assert.Equal(Enumerable.Range(0, count).Select(i => "Object " + i.ToString(CultureInfo.InvariantCulture)), Enumerable.Range(0, count).Select(i => Assert.IsType<PdfString>(values.GetResolved(i)).ToText()));
        }
    }

    [Fact]
    public void IncrementalSaveOfACrossReferenceStream()
    {
        var file = HandWrittenPdf.CreateSimple().Compress(1, 2, 4);
        file.UseXrefStream = true;
        var original = file.ToArray();
        var document = PdfDocument.Open(original);
        document.Information.Author = "Me";

        using var output = new MemoryStream();
        document.SaveIncremental(output, Uncompressed);

        var appended = Encoding.Latin1.GetString(output.ToArray().AsSpan(original.Length));
        Assert.Contains("/Type /XRef", appended, StringComparison.Ordinal);
        var read = PdfDocument.Open(output.ToArray());
        Assert.False(read.IsRepaired);
        Assert.Equal("Me", read.Information.Author);
        Assert.Equal("Hello", read.Pages[0].ExtractText());
    }

    [Fact]
    public void IncrementalSaveNeedsAFile()
    {
        using var output = new MemoryStream();

        Assert.Throws<InvalidOperationException>(() => new PdfDocument().SaveIncremental(output));
    }

    [Fact]
    public void IncrementalSaveOfARepairedFileThrows()
    {
        var file = HandWrittenPdf.CreateSimple();
        file.WriteXref = false;
        var document = PdfDocument.Open(file.ToArray());

        using var output = new MemoryStream();
        Assert.Throws<InvalidOperationException>(() => document.SaveIncremental(output));
    }

    [Fact]
    public void RepairedFileCanBeSavedInFull()
    {
        var file = HandWrittenPdf.CreateSimple();
        file.OffsetError = 7;
        file.WriteXref = false;
        var document = PdfDocument.Open(file.ToArray());

        var read = PdfDocument.Open(document.ToByteArray());

        Assert.False(read.IsRepaired);
        Assert.Equal("Hello", read.Pages[0].ExtractText());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheVersionOfTheOptionsReplacesALaterVersionOfTheCatalog(bool linearize)
    {
        foreach (var version in new[] { "1.7", "1.3" })
        {
            var document = PdfDocument.Open(new HandWrittenPdf { Header = "%PDF-1.4\n" }
                .Add(1, $"<< /Type /Catalog /Version /{version} /Pages 2 0 R /Lang (en) >>")
                .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
                .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] >>")
                .ToArray());
            var saved = document.ToByteArray(new PdfSaveOptions { Version = PdfVersion.Pdf14, UseObjectStreams = false, Linearize = linearize });

            var read = PdfDocument.Open(saved);
            Assert.StartsWith("%PDF-1.4", Encoding.Latin1.GetString(saved), StringComparison.Ordinal);
            Assert.Equal(PdfVersion.Pdf14, read.Version);
            Assert.Equal("en", read.Language);
            Assert.Single(read.Pages);
            Assert.Empty(read.ValidateStructure());

            // The document does not change
            Assert.Equal(version, document.Catalog.GetName(PdfNames.Version)?.Value);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void IncrementalSaveKeepsTheOriginOfTheOffsets(bool countsFromHeader, bool useXrefStream)
    {
        const string Prefix = "9 bytes!\n";
        var file = new HandWrittenPdf { UseXrefStream = useXrefStream, Header = (countsFromHeader ? "" : Prefix) + "%PDF-1.7\n" }
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] >>")
            .ToArray();
        if (countsFromHeader)
        {
            file = [.. Encoding.Latin1.GetBytes(Prefix), .. file];
        }

        var document = PdfDocument.Open(file);
        document.Pages[0].Rotation = 90;
        document.Pages.Add(PdfSize.A5).CreateContentBuilder().DrawText("Text", PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 10, 10, 10);
        using var output = new MemoryStream();
        document.SaveIncremental(output);
        var saved = output.ToArray();

        // Every offset of the output has the origin of the original file: a file that counts from its header is right once
        // the bytes before it are removed
        var text = Encoding.Latin1.GetString(saved);
        var origin = countsFromHeader ? Prefix.Length : 0;
        var startXrefs = System.Text.RegularExpressions.Regex.Matches(text, @"startxref\n(?<offset>\d+)\n", System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(10));
        Assert.HasCount(2, startXrefs);
        foreach (System.Text.RegularExpressions.Match match in startXrefs)
        {
            var offset = int.Parse(match.Groups["offset"].Value, System.Globalization.CultureInfo.InvariantCulture) + origin;
            Assert.StartsWith(useXrefStream ? "<<" : "xref\n", useXrefStream ? text[(text.IndexOf("obj\n", offset, StringComparison.Ordinal) + 4)..] : text[offset..], StringComparison.Ordinal);
        }

        var read = PdfDocument.Open(saved[origin..]);
        Assert.HasCount(2, read.Pages);
        Assert.Equal(90, read.Pages[0].Rotation);
        Assert.Equal("Text", read.Pages[1].ExtractText());
        Assert.DoesNotContain(read.ValidateStructure(), diagnostic => diagnostic.Kind != PdfDiagnosticKind.HeaderNotAtStart);
        Assert.HasCount(2, PdfDocument.Open(saved).Pages);
        Assert.False(PdfDocument.Open(saved).IsRepaired);
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, null)]
    [InlineData(false, 3)]
    [InlineData(false, 1)]
    public void AnUpdateHasNoOffsetOfAnOlderObjectCountedFromTheStartOfTheFile(bool useXrefStream, int? objectNumber)
    {
        var original = new PdfDocument();
        original.Pages.Add(PdfSize.A4);
        var file = original.ToByteArray(new PdfSaveOptions { UseObjectStreams = useXrefStream });

        // The bytes before the header are as many as those between the two objects, or the two cross-reference sections: the
        // offset of the new one, from the header, is the offset of the old one from the start of the file
        var (_, oldOffset, newOffset) = Update(prefixLength: 10);
        var (read, _, _) = Update(checked((int)(newOffset - oldOffset)));

        Assert.False(read.IsRepaired);
        Assert.Equal(90, read.Pages[0].Rotation);
        Assert.Equal("Value", read.Catalog.GetName(PdfName.Create("Private"))?.Value);

        (PdfDocument Read, long OldOffset, long NewOffset) Update(int prefixLength)
        {
            var document = PdfDocument.Open([.. Enumerable.Repeat((byte)'x', prefixLength), .. file]);
            var previous = objectNumber is { } number ? document.Objects.GetEntry(number)!.Offset : document.Reader!.LastXrefOffset;
            document.Pages[0].Rotation = 90;
            document.Catalog[PdfName.Create("Private")] = PdfName.Create("Value");
            using var output = new MemoryStream();
            document.SaveIncremental(output);

            // Without the bytes before the header, no offset is ambiguous
            var update = PdfDocument.Open(output.ToArray()[prefixLength..]);
            Assert.Equal(90, update.Pages[0].Rotation);
            var current = objectNumber is { } updated ? update.Objects.GetEntry(updated)!.Offset : update.Reader!.LastXrefOffset;
            return (PdfDocument.Open(output.ToArray()), previous, current);
        }
    }

    [Fact]
    public void SavingALoadedDocumentAllocatesLittleForEachObject()
    {
        const int Count = 50_000;
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4);
        var array = new PdfArray();
        for (var i = 0; i < Count; i++)
        {
            array.Add(document.Objects.Add(new PdfDictionary { [PdfNames.N] = PdfInteger.Get(i), [PdfNames.S] = PdfNames.GoTo }));
        }

        document.Catalog[PdfName.Create("Private")] = array;
        document.Save(Stream.Null);
        var before = GC.GetAllocatedBytesForCurrentThread();
        document.Save(Stream.Null);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        // A stack or a list for each object is about 160 bytes more
        Assert.InRange(allocated / (double)Count, 0, 300);
    }

    [Fact]
    public void NumbersReadFromAFileKeepTheirValue()
    {
        var file = HandWrittenPdf.CreateSimple()
            .Add(6, "<< /Matrix [0.0000004 0 0 -0.0000004 0.5 +.25] /FontMatrix [0.00048828125 0 0 0.00048828125 0 0] /Large [123456789012345678901234567890.0 0.1 -0.0 4. 1.000000]>>")
            .Add(1, "<< /Type /Catalog /Pages 2 0 R /Private 6 0 R >>")
            .ToArray();
        var options = new PdfSaveOptions { UseObjectStreams = false, CompressStreams = false };
        var document = PdfDocument.Open(file);
        document.Catalog.Get<PdfDictionary>(PdfName.Create("Private"))![PdfName.Create("New")] = PdfReal.Get(0.0000004);
        var saved = document.ToByteArray(options);

        var text = Encoding.Latin1.GetString(saved);
        Assert.Contains("/Matrix [0.0000004 0 0 -0.0000004 0.5 0.25]", text, StringComparison.Ordinal);
        Assert.Contains("/FontMatrix [0.00048828125 0 0 0.00048828125 0 0]", text, StringComparison.Ordinal);
        Assert.Contains("/Large [123456789012345677877719597056 0.1 0 4 1]", text, StringComparison.Ordinal);

        // The numbers of the application keep six decimals
        Assert.Contains("/New 0>>", text, StringComparison.Ordinal);
        Assert.Equal(PdfDocument.Open(file).ToByteArray(options)[^200..], PdfDocument.Open(PdfDocument.Open(file).ToByteArray(options)).ToByteArray(options)[^200..]);
    }

    [Fact]
    public void ObjectStreamsNeedPdf15()
    {
        var document = new PdfDocument { Version = PdfVersion.Pdf14 };

        Assert.StartsWith("%PDF-1.5", Encoding.ASCII.GetString(document.ToByteArray(new PdfSaveOptions { UseObjectStreams = true })), StringComparison.Ordinal);
        Assert.StartsWith("%PDF-1.4", Encoding.ASCII.GetString(document.ToByteArray(new PdfSaveOptions { UseObjectStreams = false })), StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => document.ToByteArray(new PdfSaveOptions { UseObjectStreams = true, Version = PdfVersion.Pdf14 }));
    }

    [Fact]
    public void FileIdentifierKeepsItsFirstPart()
    {
        var file = HandWrittenPdf.CreateSimple();
        file.Trailer = "<< /Size {size} /Root 1 0 R /ID [<0102> <0304>] >>";

        var saved = PdfDocument.Open(file.ToArray()).ToByteArray();
        var id = PdfDocument.Open(saved).Trailer.Get<PdfArray>(PdfName.Create("ID"))!;

        Assert.Equal(new byte[] { 1, 2 }, id.GetResolved(0) is PdfString first ? first.Bytes.ToArray() : null);
        Assert.Equal(16, ((PdfString)id.GetResolved(1)).Bytes.Length);
    }

    [Fact]
    public void IncrementalSaveOfAReplacedStreamWritesIt()
    {
        var file = HandWrittenPdf.CreateSimple();
        file.Add(6, HandWrittenPdf.Stream("AAAA"));
        file.Add(7, HandWrittenPdf.Stream("BBBB"));
        file.Trailer = "<< /Size {size} /Root 1 0 R /A 6 0 R /B 7 0 R >>";
        var original = file.ToArray();
        var document = PdfDocument.Open(original);
        Assert.True(document.Objects.TryGetReference(6, out var first));
        Assert.True(document.Objects.TryGetReference(7, out var second));
        var replacement = (PdfStream)document.Objects.Resolve(second);
        _ = document.Objects.Resolve(first);

        // Both streams have the same dictionary and the same version of their data: only their bytes differ
        document.Objects.Set(first, replacement);
        using var output = new MemoryStream();
        document.SaveIncremental(output, Uncompressed);

        var read = PdfDocument.Open(output.ToArray());
        Assert.True(read.Objects.TryGetReference(6, out var updated));
        Assert.Equal("BBBB"u8.ToArray(), ((PdfStream)read.Objects.Resolve(updated)).GetDecodedData().ToArray());
    }

    [Fact]
    public void IncrementalSaveOfAStreamChangedInPlaceWritesIt()
    {
        var original = HandWrittenPdf.CreateSimple().ToArray();
        var document = PdfDocument.Open(original);
        Assert.True(document.Objects.TryGetReference(5, out var content));
        ((PdfStream)document.Objects.Resolve(content)).SetData("BT /F1 12 Tf 72 720 Td (World) Tj ET"u8);

        using var output = new MemoryStream();
        document.SaveIncremental(output, Uncompressed);

        Assert.Equal("World", PdfDocument.Open(output.ToArray()).Pages[0].ExtractText());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TrailerEntriesArePreserved(bool xrefStream)
    {
        var file = HandWrittenPdf.CreateSimple();
        file.UseXrefStream = xrefStream;
        file.Trailer = "<< /Size {size} /Root 1 0 R /Private (secret) /PrivateRef 4 0 R >>";
        var document = PdfDocument.Open(file.ToArray());
        document.Information.Title = "Changed";

        using var output = new MemoryStream();
        document.SaveIncremental(output, Uncompressed);
        var updated = PdfDocument.Open(output.ToArray());
        var full = PdfDocument.Open(document.ToByteArray());

        foreach (var read in new[] { updated, full })
        {
            Assert.Equal("Changed", read.Information.Title);
            Assert.Equal("secret", read.Trailer.Get<PdfString>(PdfName.Create("Private"))!.ToText());
            Assert.Equal("Helvetica", read.Trailer.Get<PdfDictionary>(PdfName.Create("PrivateRef"))!.GetName(PdfName.Create("BaseFont"))!.Value);
            Assert.False(read.Trailer.ContainsKey(PdfName.Create("W")));
            Assert.False(read.Trailer.ContainsKey(PdfName.Create("Prev")));
        }
    }

    [Fact]
    public void CrossReferenceEntriesOfADamagedTrailerAreNotKept()
    {
        var file = HandWrittenPdf.CreateSimple();
        file.Trailer = "<< /Size {size} /Root 1 0 R /W [1 2 1] /Index [5 1] /Filter /FlateDecode /DecodeParms << /Predictor 12 >> /Private 1 >>";
        var document = PdfDocument.Open(file.ToArray());

        Assert.False(document.Trailer.ContainsKey(PdfName.Create("W")));
        Assert.False(document.Trailer.ContainsKey(PdfName.Create("Filter")));
        foreach (var options in new[] { PdfSaveOptions.Default, Uncompressed })
        {
            var read = PdfDocument.Open(document.ToByteArray(options));
            Assert.False(read.IsRepaired);
            Assert.Equal(1, read.Trailer.GetInteger(PdfName.Create("Private"), 0));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void IncrementalSaveWritesFreeEntriesForRemovedObjects(bool xrefStream)
    {
        var file = HandWrittenPdf.CreateSimple();
        file.Add(6, "<< /Removed true >>");
        file.UseXrefStream = xrefStream;
        file.Trailer = "<< /Size {size} /Root 1 0 R /Private 6 0 R >>";
        var original = file.ToArray();
        var document = PdfDocument.Open(original);
        Assert.True(document.Objects.TryGetReference(6, out var removed));

        Assert.True(document.Objects.Remove(removed));
        Assert.False(document.Objects.Remove(removed));
        Assert.Same(PdfNull.Instance, document.Objects.Resolve(removed));
        Assert.False(document.Objects.TryGetReference(6, out _));
        var added = document.Objects.Add(new PdfDictionary { [PdfName.Create("Added")] = PdfBoolean.True });
        Assert.True(added.ObjectNumber > 6);
        document.Catalog[PdfName.Create("Added")] = added;

        using var output = new MemoryStream();
        document.SaveIncremental(output, Uncompressed);
        var updated = output.ToArray();

        Assert.Equal(original, updated.AsSpan(0, original.Length).ToArray());
        if (!xrefStream)
        {
            Assert.Contains("\n0000000000 00001 f \n", Encoding.Latin1.GetString(updated.AsSpan(original.Length)), StringComparison.Ordinal);
        }

        var read = PdfDocument.Open(updated);
        Assert.False(read.IsRepaired);
        Assert.False(read.Objects.TryGetReference(6, out _));
        Assert.Null(read.Trailer.GetResolved(PdfName.Create("Private")));
        Assert.Equal(PdfBoolean.True, read.Catalog.Get<PdfDictionary>(PdfName.Create("Added"))!.GetResolved(PdfName.Create("Added")));
        Assert.Equal("Hello", read.Pages[0].ExtractText());

        // The earlier revision keeps the object
        Assert.True(PdfDocument.Open(original).Objects.TryGetReference(6, out _));

        // A new object of the updated file does not take the free number
        Assert.True(read.Objects.Add(PdfBoolean.True).ObjectNumber > added.ObjectNumber);
    }

    [Fact]
    public void RemovedObjectsAreWrittenAsNullInAFullSave()
    {
        var document = new PdfDocument();
        var removed = document.Objects.Add(new PdfDictionary { [PdfName.Create("Removed")] = PdfBoolean.True });
        document.Catalog[PdfName.Create("Private")] = removed;

        Assert.True(document.Objects.Remove(removed));
        var text = Encoding.Latin1.GetString(document.ToByteArray(Uncompressed));

        Assert.Contains("/Private null", text, StringComparison.Ordinal);
        Assert.DoesNotContain("/Removed", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ReferencesToAnotherDocumentAreRejected()
    {
        var other = new PdfDocument();
        var foreign = other.Objects.Add(new PdfDictionary { [PdfName.Create("Foreign")] = PdfBoolean.True });
        var document = PdfDocument.Open(HandWrittenPdf.CreateSimple().ToArray());
        document.Catalog[PdfName.Create("Private")] = foreign;

        using var output = new MemoryStream();
        var incremental = Assert.Throws<InvalidOperationException>(() => document.SaveIncremental(output));
        var full = Assert.Throws<InvalidOperationException>(() => document.ToByteArray());

        Assert.Contains("another document", incremental.Message, StringComparison.Ordinal);
        Assert.Contains("another document", full.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void NamesWithANullCharacterAreRejected()
    {
        Assert.Throws<ArgumentException>(() => PdfName.Create("A\0B"));
        Assert.Throws<ArgumentException>(() => new PdfName("A\0B"));
        Assert.Throws<ArgumentException>(() => new PdfDictionary { ["A\0B"] = PdfBoolean.True });
    }

    [Fact]
    public void NamesReadFromAFileAreWrittenAsTheyWereRead()
    {
        var file = HandWrittenPdf.CreateSimple();
        file.Trailer = "<< /Size {size} /Root 1 0 R /Private /A#00B /Escaped /A#20B#23 >>";
        var document = PdfDocument.Open(file.ToArray());
        Assert.Equal("A\0B", document.Trailer.GetName(PdfName.Create("Private"))!.Value);

        // The library does not create such a name, but a file it reads keeps its names: the save writes what it read
        var text = Encoding.Latin1.GetString(document.ToByteArray(Uncompressed));

        Assert.Contains("/Private /A#00B", text, StringComparison.Ordinal);
        Assert.Contains("/Escaped /A#20B#23", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ObjectsCanBeAddedToAFileWithAnOversizedSize()
    {
        var file = HandWrittenPdf.CreateSimple();
        file.Trailer = "<< /Size 2147483647 /Root 1 0 R >>";
        var document = PdfDocument.Open(file.ToArray());

        document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawText("Added", PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 12, 72, 700);
        document.Objects.Add(PdfBoolean.True);

        using var output = new MemoryStream();
        document.SaveIncremental(output);
        var updated = PdfDocument.Open(output.ToArray());
        Assert.False(updated.IsRepaired);
        Assert.Equal(2, updated.Pages.Count);
        Assert.Equal("Added", updated.Pages[1].ExtractText());
        Assert.Equal(2, PdfDocument.Open(document.ToByteArray()).Pages.Count);
    }

    [Fact]
    public void AddingAnObjectWithoutNumberLeftThrows()
    {
        var original = HandWrittenPdf.CreateSimple().ToArray();
        var file = HandWrittenPdf.AppendUpdate(original, [(2147483645, "true")], "<< /Size 2147483646 /Root 1 0 R /Prev {prev} >>");
        var document = PdfDocument.Open(file);
        Assert.False(document.IsRepaired);

        var exception = Assert.Throws<InvalidOperationException>(() => document.Objects.Add(PdfBoolean.True));

        Assert.Contains("No object number is left", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void IncrementalSaveOfACrossReferenceStreamUsesObjectStreams()
    {
        var file = HandWrittenPdf.CreateSimple();
        file.UseXrefStream = true;
        var original = file.ToArray();
        var document = PdfDocument.Open(original);
        document.Information.Title = "Changed";
        document.Pages[0].CreateContentBuilder().DrawText("World", PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 12, 72, 700);

        using var output = new MemoryStream();
        document.SaveIncremental(output, new PdfSaveOptions { CompressStreams = false });
        var appended = Encoding.Latin1.GetString(output.ToArray().AsSpan(original.Length));
        using var withoutObjectStreams = new MemoryStream();
        document.SaveIncremental(withoutObjectStreams, Uncompressed);

        Assert.Contains("/Type /ObjStm", appended, StringComparison.Ordinal);
        Assert.DoesNotContain("/Type /ObjStm", Encoding.Latin1.GetString(withoutObjectStreams.ToArray().AsSpan(original.Length)), StringComparison.Ordinal);
        foreach (var bytes in new[] { output.ToArray(), withoutObjectStreams.ToArray() })
        {
            var read = PdfDocument.Open(bytes);
            Assert.False(read.IsRepaired);
            Assert.Equal("Changed", read.Information.Title);
            Assert.Equal("Hello\nWorld", read.Pages[0].ExtractText());
        }

        // A table-based file keeps writing the objects one by one
        var table = HandWrittenPdf.CreateSimple().ToArray();
        var tableDocument = PdfDocument.Open(table);
        tableDocument.Information.Title = "Changed";
        using var tableOutput = new MemoryStream();
        tableDocument.SaveIncremental(tableOutput);
        Assert.DoesNotContain("/ObjStm", Encoding.Latin1.GetString(tableOutput.ToArray().AsSpan(table.Length)), StringComparison.Ordinal);
    }

    [Fact]
    public void IncrementalObjectStreamsOfAnEncryptedDocument()
    {
        var source = new PdfDocument { Encryption = new PdfEncryption("user", "owner") { Algorithm = PdfEncryptionAlgorithm.AesWith128BitKey } };
        source.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawText("Hello", PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 12, 72, 700);
        var original = source.ToByteArray();
        var document = PdfDocument.Open(original, new PdfReadOptions { Password = "user" });
        document.Information.Title = "Secret title";

        using var output = new MemoryStream();
        document.SaveIncremental(output);

        Assert.DoesNotContain("Secret title", Encoding.Latin1.GetString(output.ToArray()), StringComparison.Ordinal);
        var read = PdfDocument.Open(output.ToArray(), new PdfReadOptions { Password = "user" });
        Assert.Equal("Secret title", read.Information.Title);
        Assert.Equal("Hello", read.Pages[0].ExtractText());
    }

    [Fact]
    public void LinearizedFilesStartWithTheFirstPage()
    {
        var document = CreateRichDocument();

        var bytes = document.ToByteArray(new PdfSaveOptions { Linearize = true });
        var text = Encoding.Latin1.GetString(bytes);
        var read = PdfDocument.Open(bytes);

        Assert.False(read.IsRepaired);
        Assert.Equal(3, read.Pages.Count);
        Assert.Equal("Page 1\nSecond line", read.Pages[0].ExtractText());
        Assert.Equal("Page 2", read.Pages[1].ExtractText());
        Assert.HasCount(2, read.Outlines);

        // The linearization parameter dictionary is the first object (F.3.3): /L is the length of the file, /O the
        // first page, /N the number of pages, and the first page object follows the hint stream
        var dictionary = text[(text.IndexOf("obj\n", StringComparison.Ordinal) + 4)..text.IndexOf("endobj", StringComparison.Ordinal)];
        Assert.StartsWith("<< /Linearized 1 /L " + bytes.Length.ToString(CultureInfo.InvariantCulture) + " ", dictionary, StringComparison.Ordinal);
        Assert.Contains(" /N 3 ", dictionary, StringComparison.Ordinal);
        Assert.True(read.Objects.TryGetReference((int)GetNumber(dictionary, "/O "), out var firstPage));
        Assert.Equal(read.Pages[0].Reference.ObjectNumber, firstPage.ObjectNumber);
        var end = GetNumber(dictionary, "/E ");
        Assert.True(text.IndexOf("/Contents", StringComparison.Ordinal) < end);
        Assert.HasCount(3, text.Split("\nxref\n"));
        Assert.DoesNotContain("/ObjStm", text, StringComparison.Ordinal);

        Assert.Equal(bytes, document.ToByteArray(new PdfSaveOptions { Linearize = true }));
    }

    [Fact]
    public void LinearizingAFormSharedByThePagesAllocatesInProportionToTheDocument()
    {
        Assert.InRange(Measure(200) / Measure(50), 0, 7);

        static double Measure(int pageCount)
        {
            var document = new PdfDocument();
            var kids = new PdfArray();
            var root = document.Objects.Add(new PdfDictionary { [PdfName.Create("T")] = PdfString.FromText("form1"), [PdfNames.Kids] = kids });
            for (var i = 0; i < pageCount; i++)
            {
                var page = document.Pages.Add(PdfSize.A4);
                var annotations = new PdfArray();
                page.Dictionary[PdfNames.Annots] = annotations;
                for (var j = 0; j < 20; j++)
                {
                    var widget = document.Objects.Add(new PdfDictionary
                    {
                        [PdfNames.Subtype] = PdfName.Create("Widget"),
                        [PdfName.Create("FT")] = PdfName.Create("Tx"),
                        [PdfName.Create("T")] = PdfString.FromText("f" + i + "_" + j),
                        [PdfNames.Rect] = PdfArray.FromNumbers(0, j * 10, 100, (j * 10) + 9),
                        [PdfNames.Parent] = root,
                    });
                    annotations.Add(widget);
                    kids.Add(widget);
                }
            }

            document.Catalog[PdfName.Create("AcroForm")] = new PdfDictionary { [PdfName.Create("Fields")] = new PdfArray(root) };
            var before = GC.GetAllocatedBytesForCurrentThread();
            var saved = document.ToByteArray(new PdfSaveOptions { Linearize = true });
            var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            var read = PdfDocument.Open(saved);
            Assert.HasCount(pageCount, read.Pages);
            Assert.HasCount(pageCount * 20, read.Form.GetFields());
            Assert.Empty(read.ValidateStructure());
            return allocated;
        }
    }

    [Fact]
    public void LinearizedFilesHaveTheObjectsThatOnlyAWidgetOrAStructureDestinationReaches()
    {
        // The field is not one of the form, and the element is not in the structure tree
        var document = PdfDocument.Open(new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Annots [4 0 R 5 0 R] >>")
            .Add(4, "<< /Type /Annot /Subtype /Widget /Rect [0 0 10 10] /Parent 6 0 R >>")
            .Add(5, "<< /Type /Annot /Subtype /Link /Rect [0 0 10 10] /A << /S /GoTo /D [3 0 R /Fit] /SD [7 0 R /Fit] >> >>")
            .Add(6, "<< /T (Orphan) /Kids [4 0 R] /Private 8 0 R >>")
            .Add(7, "<< /Type /StructElem /S /H1 /Pg 3 0 R >>")
            .Add(8, "(Private)")
            .ToArray());

        var read = PdfDocument.Open(document.ToByteArray(new PdfSaveOptions { Linearize = true }));

        var annotations = read.Pages[0].Annotations;
        var field = annotations[0].Dictionary.Get<PdfDictionary>(PdfNames.Parent)!;
        Assert.Equal("Orphan", field.GetText(PdfName.Create("T")));
        Assert.Equal("Private", field.GetText(PdfName.Create("Private")));
        Assert.Same(annotations[0].Dictionary, field.Get<PdfArray>(PdfNames.Kids)!.GetResolved(0));
        var element = Assert.IsType<PdfDictionary>(annotations[1].Dictionary.Get<PdfDictionary>(PdfNames.A)!.Get<PdfArray>(PdfName.Create("SD"))!.GetResolved(0));
        Assert.Equal("H1", element.GetName(PdfNames.S)?.Value);
        Assert.Empty(read.ValidateStructure());
    }

    [Fact]
    public void LinearizedFilesHaveThePageAttributesOnThePages()
    {
        var source = new PdfDocument();
        for (var i = 0; i < 2; i++)
        {
            source.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawText("P" + i, PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 12, 72, 700);
        }

        var tree = source.Catalog.Get<PdfDictionary>(PdfName.Create("Pages"))!;
        tree[PdfName.Create("Resources")] = source.Pages[0].Dictionary[PdfName.Create("Resources")];
        tree[PdfName.Create("MediaBox")] = PdfArray.FromNumbers(0, 0, 300, 300);
        foreach (var page in source.Pages)
        {
            page.Dictionary.Remove(PdfName.Create("Resources"));
            page.Dictionary.Remove(PdfName.Create("MediaBox"));
        }

        var read = PdfDocument.Open(source.ToByteArray(new PdfSaveOptions { Linearize = true }));

        Assert.False(read.Catalog.Get<PdfDictionary>(PdfName.Create("Pages"))!.ContainsKey(PdfName.Create("MediaBox")));
        Assert.True(read.Pages[1].Dictionary.ContainsKey(PdfName.Create("MediaBox")));
        Assert.Equal(300, read.Pages[1].MediaBox.Width);
        Assert.Equal("P1", read.Pages[1].ExtractText());

        // The document itself is not changed
        Assert.True(tree.ContainsKey(PdfName.Create("MediaBox")));
    }

    [Fact]
    public void LinearizationIsRefusedWhenItCannotApply()
    {
        var encrypted = CreateRichDocument();
        encrypted.Encryption = new PdfEncryption("user", "owner");
        var opened = PdfDocument.Open(CreateRichDocument().ToByteArray());
        using var output = new MemoryStream();

        Assert.Throws<InvalidOperationException>(() => encrypted.ToByteArray(new PdfSaveOptions { Linearize = true }));
        Assert.Throws<InvalidOperationException>(() => new PdfDocument().ToByteArray(new PdfSaveOptions { Linearize = true }));
        Assert.Throws<InvalidOperationException>(() => opened.SaveIncremental(output, new PdfSaveOptions { Linearize = true }));
    }

    [Fact]
    public void LinearizationFollowsReferencesToReferences()
    {
        // The catalog, the page tree and the second page are reached through references to references
        var file = new HandWrittenPdf { Trailer = "<< /Size {size} /Root 10 0 R >>" }
            .Add(1, "<< /Type /Catalog /Pages 12 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R 13 0 R] /Count 2 /MediaBox [0 0 100 100] /Resources << /Font << /F1 7 0 R >> >> >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /Contents 5 0 R >>")
            .Add(4, "<< /Type /Page /Parent 2 0 R /Contents 6 0 R >>")
            .Add(5, HandWrittenPdf.Stream("BT /F1 12 Tf 10 10 Td (P0) Tj ET"))
            .Add(6, HandWrittenPdf.Stream("BT /F1 12 Tf 10 10 Td (P1) Tj ET"))
            .Add(7, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>")
            .Add(10, "11 0 R")
            .Add(11, "1 0 R")
            .Add(12, "2 0 R")
            .Add(13, "4 0 R");
        var document = PdfDocument.Open(file.ToArray());

        var bytes = document.ToByteArray(new PdfSaveOptions { Linearize = true });
        var read = PdfDocument.Open(bytes);

        Assert.False(read.IsRepaired);
        Assert.Equal(2, read.Pages.Count);
        Assert.Equal("P0", read.Pages[0].ExtractText());
        Assert.Equal("P1", read.Pages[1].ExtractText());
        Assert.Equal(100, read.Pages[1].MediaBox.Width);
        Assert.Equal(bytes, document.ToByteArray(new PdfSaveOptions { Linearize = true, MaxLinearizedBufferLength = 0 }));
    }

    [Fact]
    public void LinearizationFollowsAReferenceToTheCatalogInAnObjectStream()
    {
        // A malformed file found by fuzzing: the object that the trailer's /Root refers to is a reference to the catalog
        var data = Convert.FromBase64String(
            "dHJhaWxlciA8PCAvUm9vdCA3IDAgUgolJUVPRgolUERGLTEuNwolv/ei/goxIDAgb2JqCjw8IC9UeXBlIC9PYmpTdG0gL0xlbmd0aCAxODAgL0ZpbHRlciAvRmxhdGVEZWNvZGUgL04gNCAvRmlyc3QgMjAgPj4Kc3RyZWFtCnicTY7LCsIwEEX3fsX9gzRp7QNKFi24EaFUd+Ii2lAK0kiagv69k5SIJAwDc+7lCCRIkWbIUJTYQ/B0V9dgnRr1QpcEPdjl89JgrXLqaUZIGYjWrLMDBztOw4IrFXj2Fumt4MfOTs/OY3nAijDLMKsYPOlhUo15E5XQy7lAUQl/6ZSleNTp9WJW+6B6332g7m3h5O8BKf3/84gajVp0wL28nbQFO693FzhP8xgKEIW+gA5LwGVuZHN0cmVhbQplbmRvYmoKNiAwIG9iago8PCAvTGVuZ3RoIDM3IC9GaWx0ZXIgL0ZsYXRlRGVjb2RlID4+CnN0cmVhbQp4nHMKUdB3M1QwNFIISVMwNwIiA4WQFAUNj9QKTYWQLABtBAdIZW5kc3RyZWFtCmVuZG9iago3IDAgb2JqCjw8IC9MZW5ndGggMzEgL0ZpbHRlciAvRmxhdGVEZWNvZGUgPj4Kc3RyZWFtCnic4zJQ0DUyUAhJUdBwLE7OzLcw1VQIyeICADwcBXFlbmRzdHJlYW0KZW5kb2JqCjggMCBvYmoKPDwgL0ZpbHRlciBbIC9BU0NJSUhleERlY29kZSAvUnVuTGVuZ3RoRGVjb2RlIF0gL0xlbmd0aCA1NyA+PgpzdHJlYW0KRkQyMDE3MzAyMDJEMzIzMDIwNTQ2NDIwMjg1Mjc1NkU0QzY1NkU2Nzc0NjgyOTIwNTQ2QTBBODA+ZW5kc3RyZWFtCmVuZG9iago5IDAgb2JqCjw8IC9MZW5ndGggMTAgL0ZpbHRlciAvRmxhdGVEZWNvZGUgPj4Kc3RyZWFtCniccw0BAADgAJplbmRzdHJlYW0KZW5kb2JqCjEwIDA3IDAgb2JqCjIgMCBSIGVuIG9iago8PCAvVHlwZSAvWFJlZiAvTGVuZ3RoIDQyIC9GaWx0ZXIgL0YAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAElEIFs8MDIwOGRkZGQyZWEwZmM1NzAgUmQ1NmMzZjY3MjM3ZjYyMGU2PjwwMjA4ZGRkZDJlYTBmYzUvQ2F0YWxvZzc1NmMzZjY3MjM3ZjY+MDYyZV0gPj4Kc3RyZWFtCnicY2IAAiZGBn4Q8YmBCchjRCL+M6r9BbKyQRKpQIJxOogVwAAAbp4E+AplbmRzdHJlYW0KZW5kb2JqCnN0YXJ0eHJlZgo3MzQKJSVFT0YK");
        var document = PdfDocument.Open(data);

        var bytes = document.ToByteArray(new PdfSaveOptions { Linearize = true });
        var read = PdfDocument.Open(bytes);

        Assert.Equal(document.Pages.Count, read.Pages.Count);
        Assert.Equal(bytes, document.ToByteArray(new PdfSaveOptions { Linearize = true, MaxLinearizedBufferLength = 0 }));
    }

    internal static PdfDocument CreateRichDocument()
    {
        var document = new PdfDocument();
        document.Information.Title = "Title \u00E9\u4E2D";
        document.Information.Author = "Author";
        document.Information.CreationDate = new DateTimeOffset(2024, 1, 2, 3, 4, 5, TimeSpan.FromHours(-5));
        var helvetica = PdfFont.GetStandardFont(PdfStandardFont.Helvetica);
        var page1 = document.Pages.Add(PdfSize.A4);
        page1.CreateContentBuilder()
            .BeginText()
            .SetFont(helvetica, 12)
            .SetTextLeading(14)
            .MoveTextPosition(72, 750)
            .ShowText("Page 1")
            .ShowTextOnNextLine("Second line")
            .EndText();
        var page2 = document.Pages.Add(PdfSize.A4);
        page2.CreateContentBuilder().DrawText("Page 2", PdfFont.GetStandardFont(PdfStandardFont.TimesBold), 20, 100, 700);
        var page3 = document.Pages.Add(PdfSize.Letter);
        page3.Rotation = 90;

        var chapter = document.Outlines.Add("Chapter 1", PdfDestination.Fit(page1));
        chapter.IsOpen = true;
        chapter.Children.Add("Section 1.1", PdfDestination.Xyz(page1, 0, 700));
        var chapter2 = document.Outlines.Add("Chapter 2", PdfDestination.FitHorizontally(page2, 500));
        chapter2.IsBold = true;
        chapter2.Color = PdfColor.FromRgb(1, 0, 0);

        page1.Annotations.AddLink(new PdfRectangle(10, 20, 110, 40), new Uri("https://www.meziantou.net/"));
        page1.Annotations.AddLink(new PdfRectangle(10, 50, 110, 70), PdfDestination.Fit(page2));
        return document;
    }

    private sealed class WriteCountingStream : MemoryStream
    {
        public int WriteCount { get; private set; }

        public int LargestWrite { get; private set; }

        public Action? OnWrite { get; init; }

        public override void Write(byte[] buffer, int offset, int count)
        {
            WriteCount++;
            LargestWrite = Math.Max(LargestWrite, count);
            base.Write(buffer, offset, count);
            OnWrite?.Invoke();
        }

        public override void Write(ReadOnlySpan<byte> buffer) => Write(buffer.ToArray(), 0, buffer.Length);

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Write(buffer.Span);
            return ValueTask.CompletedTask;
        }
    }

    private static long GetNumber(string dictionary, string key)
    {
        var start = dictionary.IndexOf(key, StringComparison.Ordinal) + key.Length;
        var end = dictionary.IndexOf(' ', start, StringComparison.Ordinal);
        return long.Parse(dictionary[start..end], CultureInfo.InvariantCulture);
    }

    private static string RemoveId(byte[] file)
    {
        var text = Encoding.Latin1.GetString(file);
        var index = text.IndexOf("/ID [", StringComparison.Ordinal);
        return text[..index] + text[text.IndexOf(']', index, StringComparison.Ordinal)..];
    }

    [Theory]
    [InlineData(0)]
    [InlineData(100)]
    [InlineData(100_000)]
    public async Task ALinearizedFileIsTheSameWhateverTheMemory(int maxLength)
    {
        var document = new PdfDocument();
        for (var i = 0; i < 5; i++)
        {
            var page = document.Pages.Add(PdfSize.A4);
            page.CreateContentBuilder().DrawText("Page " + i.ToString(System.Globalization.CultureInfo.InvariantCulture), PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 12, 72, 700);
            var stream = new PdfStream();

            // Data that does not compress to less than the limits
            var data = System.Security.Cryptography.RandomNumberGenerator.GetBytes(200_000);
            stream.SetData(data);
            page.Dictionary[PdfName.Create("PieceInfo")] = new PdfDictionary { [PdfName.Create("Data")] = document.Objects.Add(stream) };
        }

        var expected = document.ToByteArray(new PdfSaveOptions { Linearize = true });
        var options = new PdfSaveOptions { Linearize = true, MaxLinearizedBufferLength = maxLength };
        Assert.Equal(expected, document.ToByteArray(options));

        using var stream2 = new MemoryStream();
        document.Save(stream2, options);
        Assert.Equal(expected, stream2.ToArray());

        // A document read from a stream, whose data is copied from the stream
        using var input = new MemoryStream(expected);
        var read = PdfDocument.Open(input);
        var expectedCopy = PdfDocument.Open(expected).ToByteArray(new PdfSaveOptions { Linearize = true });
        using var output = new MemoryStream();
        await read.SaveAsync(output, options, TestContext.Current.CancellationToken);
        Assert.Equal(expectedCopy, output.ToArray());
    }
}
