#pragma warning disable CA5394 // The data of the benchmarks is not security sensitive
using BenchmarkDotNet.Attributes;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Benchmarks;

/// <summary>
/// Reads and saves documents encrypted with AES-128, whose password is cheap to check: the time is spent in the decryption
/// and the encryption of the objects. One document has many strings (the arrays of a name tree and the entries of
/// annotations), not in object streams as in the files of the writers of PDF 1.6, the other a large stream.
/// </summary>
[MemoryDiagnoser]
public class PdfAesDecryptionBenchmark
{
    // The strings of the objects of an object stream are not encrypted on their own (7.6.2)
    private static readonly PdfSaveOptions NoObjectStreams = new() { UseObjectStreams = false };

    private byte[] _strings = [];
    private byte[] _stream = [];

    [GlobalSetup]
    public void Setup()
    {
        _strings = CreateStringsDocument();
        _stream = CreateStreamDocument();
    }

    [Benchmark]
    public int ReadStrings()
    {
        var document = PdfDocument.Open(_strings);
        var count = 0;
        foreach (var reference in document.Objects.GetReferences())
        {
            if (document.Objects.Resolve(reference) is PdfArray array)
            {
                count += array.Count;
            }
        }

        return count;
    }

    [Benchmark]
    public int SaveStrings() => PdfDocument.Open(_strings).ToByteArray(NoObjectStreams).Length;

    [Benchmark]
    public int ReadStream()
    {
        var document = PdfDocument.Open(_stream);
        var length = 0;
        foreach (var reference in document.Objects.GetReferences())
        {
            if (document.Objects.Resolve(reference) is PdfStream stream)
            {
                length += stream.EncodedData.Length;
            }
        }

        return length;
    }

    private static byte[] CreateStringsDocument()
    {
        var document = new PdfDocument();
        var page = document.Pages.Add(PdfSize.A4);
        document.Encryption = new PdfEncryption("", "owner") { Algorithm = PdfEncryptionAlgorithm.AesWith128BitKey };

        // The leaves of a name tree: 64 names and values each
        var kids = new PdfArray();
        for (var leaf = 0; leaf < 50; leaf++)
        {
            var names = new PdfArray();
            for (var i = 0; i < 64; i++)
            {
                names.Add(PdfString.FromText($"Destination-{leaf:D3}-{i:D3}"));
                names.Add(PdfString.FromText($"https://example.com/documents/{leaf}/{i}"));
            }

            kids.Add(document.Objects.Add(new PdfDictionary { [PdfName.Create("Names")] = names }));
        }

        document.Catalog[PdfName.Create("Names")] = new PdfDictionary { [PdfName.Create("Dests")] = document.Objects.Add(new PdfDictionary { [PdfName.Create("Kids")] = kids }) };

        // Annotations with a few strings each
        var annotations = new PdfArray();
        for (var i = 0; i < 500; i++)
        {
            annotations.Add(document.Objects.Add(new PdfDictionary
            {
                [PdfName.Create("Type")] = PdfName.Create("Annot"),
                [PdfName.Create("Subtype")] = PdfName.Create("Text"),
                [PdfName.Create("Contents")] = PdfString.FromText($"Comment number {i} on the page"),
                [PdfName.Create("T")] = PdfString.FromText("Reviewer"),
                [PdfName.Create("NM")] = PdfString.FromText($"annotation-{i:D4}"),
                [PdfName.Create("M")] = PdfString.FromText("D:20261208120000Z"),
            }));
        }

        page.Dictionary[PdfName.Create("Annots")] = annotations;
        return document.ToByteArray(NoObjectStreams);
    }

    private static byte[] CreateStreamDocument()
    {
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4);
        document.Encryption = new PdfEncryption("", "owner") { Algorithm = PdfEncryptionAlgorithm.AesWith128BitKey };
        var payload = new byte[4 << 20];
        new Random(42).NextBytes(payload);
        var stream = new PdfStream(new PdfDictionary());
        stream.SetEncodedData(payload);
        document.Trailer[PdfName.Create("Payload")] = document.Objects.Add(stream);
        return document.ToByteArray();
    }
}
