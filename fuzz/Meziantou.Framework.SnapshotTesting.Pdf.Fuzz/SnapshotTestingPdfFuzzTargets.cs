using System.Text.Json;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Pdf;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.SnapshotTesting.Pdf.Fuzz;

/// <summary>The snapshots of a document that opens are valid, and the same for two readings of the file.</summary>
public static class SnapshotTestingPdfFuzzTargets
{
    private const PdfSnapshotMetadata AllMetadata = PdfSnapshotMetadata.All | PdfSnapshotMetadata.Content;

    private static readonly PdfReadOptions ReadOptions = new()
    {
        MaxDecodedStreamLength = 4 * 1024 * 1024,
        MaxNestingDepth = 64,
    };

    private static readonly string[] Tokens =
    [
        "%PDF-1.7", "%%EOF", "obj", "endobj", "stream", "endstream", "xref", "trailer", "startxref", "<<", ">>", "[", "]", "R", "null", "1 0 R",
        "/Type", "/Catalog", "/Pages", "/Page", "/Kids", "/Count", "/Parent", "/MediaBox", "/CropBox", "/Rotate", "/Resources", "/Contents", "/Font", "/XObject",
        "/Outlines", "/First", "/Next", "/Title", "/Info", "/Author", "/CreationDate", "(D:20260102030405+01'00')", "/Lang", "/Metadata", "/Annots", "/Annot", "/Subtype", "/Link", "/Rect", "/URI",
        "/Length", "/Filter", "/FlateDecode", " re f", " Tj", " cm", " Do", " sh", "-0.0001", "1e308", "99999999999999999999",
    ];

    /// <summary>The input is the metadata to write, then a PDF file: the metadata is a valid JSON document.</summary>
    [FuzzTarget("pdf-snapshot-metadata", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(GetMetadataSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Metadata(byte metadata, ReadOnlySpan<byte> data)
    {
        var file = data.ToArray();
        byte[] expected;
        byte[] actual;
        int pageCount;
        try
        {
            var document = PdfDocument.Open(file, ReadOptions);
            pageCount = document.Pages.Count;
            expected = PdfMetadataWriter.Write(document, (PdfSnapshotMetadata)metadata & AllMetadata);
            actual = PdfMetadataWriter.Write(PdfDocument.Open(file, ReadOptions), (PdfSnapshotMetadata)metadata & AllMetadata);
        }
        catch (PdfException)
        {
            return;
        }

        CheckMetadata(expected, pageCount);
        FuzzAssert.True(expected.AsSpan().SequenceEqual(actual), "The metadata of the same file is different.");
    }

    /// <summary>The input is a PDF file: its snapshots are the metadata and one image per page, or the file when it is not a document.</summary>
    [FuzzTarget("pdf-snapshot-serializer")]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Serialize(ReadOnlySpan<byte> data)
    {
        var file = data.ToArray();
        var expected = Serialize(file);
        if (expected is null)
            return;

        if (expected is [{ Extension: "pdf" } snapshot])
        {
            FuzzAssert.True(file.AsSpan().SequenceEqual(snapshot.Data), "The file that is not a document is changed.");
            return;
        }

        CheckMetadata(expected[0].Data, expected.Count - 1);
        FuzzAssert.True(expected.Skip(1).All(static page => page.Extension is "png"), "A page is not a PNG file.");

        var actual = Serialize(file);
        FuzzAssert.True(actual is not null && actual.Count == expected.Count, "The same file does not have the same number of snapshots.");
        for (var i = 0; i < expected.Count; i++)
        {
            FuzzAssert.True(expected[i].Data.AsSpan().SequenceEqual(actual[i].Data), $"The snapshot {i} of the same file is different.");
        }
    }

    private static IReadOnlyList<SnapshotData>? Serialize(byte[] file)
    {
        try
        {
            FuzzAssert.True(new PdfSnapshotSerializer(new PdfSnapshotSettings { Dpi = 9 }).TrySerialize(SnapshotType.Pdf, file, out var result), "The file is not serialized.");
            return result.Data;
        }
        catch (PdfException)
        {
            // Encrypted, or beyond the limits of the renderer
            return null;
        }
    }

    private static void CheckMetadata(byte[] data, int pageCount)
    {
        FuzzAssert.True(data is [.., (byte)'}', (byte)'\n'] && !data.Contains((byte)'\r'), "The metadata is not a text file with line feeds.");
        try
        {
            using var json = JsonDocument.Parse(data, new JsonDocumentOptions { MaxDepth = 1000 });
            FuzzAssert.Equal(pageCount, json.RootElement.GetProperty("pageCount").GetInt32(), "The number of pages is not the one of the document.");
            FuzzAssert.Equal(pageCount, json.RootElement.GetProperty("pages").GetArrayLength(), "The metadata does not have every page.");
            FuzzAssert.False(HasNegativeZero(json.RootElement), "The metadata has a negative zero.");
        }
        catch (JsonException ex)
        {
            FuzzAssert.Fail("The metadata is not valid JSON: " + ex.Message);
        }
    }

    /// <summary>Indicates whether a number, or a coordinate at the end of the description of an element (<c>[0 0 30 40]</c>), is a negative zero.</summary>
    private static bool HasNegativeZero(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Number => element.GetRawText() is "-0",
        JsonValueKind.Array => element.EnumerateArray().Any(HasNegativeZero),
        JsonValueKind.Object => element.EnumerateObject().Any(static property => property.Name is "content" ? property.Value.EnumerateObject().Any(static elements => elements.Value.EnumerateArray().Any(HasNegativeZeroCoordinate)) : HasNegativeZero(property.Value)),
        _ => false,
    };

    private static bool HasNegativeZeroCoordinate(JsonElement element)
    {
        var description = element.GetString()!;
        return description[(description.LastIndexOf('[', StringComparison.Ordinal) + 1)..^1].Split(' ').Contains("-0", StringComparer.Ordinal);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds()
    {
        var assembly = typeof(SnapshotTestingPdfFuzzTargets).Assembly;
        foreach (var name in assembly.GetManifestResourceNames().Where(name => name.StartsWith("Seeds/", StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var stream = FuzzResources.Open(assembly, name);
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            yield return (name["Seeds/".Length..].Replace('.', '-'), buffer.ToArray());
        }

        yield return ("not-a-pdf", "not a pdf"u8.ToArray());
        yield return ("coordinates", CreateDocument("-0.0001 -0.0001 30 40 re f 1e30 0 0 1e30 1e30 0 cm 1e30 1e30 5 5 re f"));
    }

    private static IEnumerable<(string Name, byte[] Data)> GetMetadataSeeds() => GetSeeds().Select(static seed => (seed.Name, (byte[])[(byte)AllMetadata, .. seed.Data]));

    private static byte[] CreateDocument(string content)
    {
        var document = new PdfDocument();
        document.Information.Title = "Title \u540d";
        document.Pages.Add(new PdfSize(200, 100)).Dictionary[PdfName.Create("Contents")] = document.Objects.Add(new PdfStream(new PdfDictionary(), Encoding.ASCII.GetBytes(content)));
        return document.ToByteArray();
    }
}
