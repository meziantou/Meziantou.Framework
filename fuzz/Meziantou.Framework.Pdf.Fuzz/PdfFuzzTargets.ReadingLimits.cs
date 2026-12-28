using System.Globalization;
using System.IO.Compression;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Fuzz;

public static partial class PdfFuzzTargets
{
    private static readonly PdfEncryptionAlgorithm[] EncryptionAlgorithms = [PdfEncryptionAlgorithm.Rc4With40BitKey, PdfEncryptionAlgorithm.Rc4With128BitKey, PdfEncryptionAlgorithm.AesWith128BitKey, PdfEncryptionAlgorithm.AesWith256BitKey];

    private static readonly string[] EncryptionTokens = ["/Crypt", "/Identity", "/StdCF", "/XRef", "/Metadata", "/EmbeddedFile", "/ASCIIHexDecode", "/ObjStm", "[/Crypt /ASCIIHexDecode]", "[/Crypt]", "\n"];

    /// <summary>
    /// The first byte selects a structure, the two next ones how many times it is repeated, and the rest is its content: the
    /// entries of a cross-reference stream, the offsets of the objects of an object stream in a content that is repeated, or
    /// objects each in the previous one. Reading the file only throws <see cref="PdfException"/>, and allocates memory in
    /// proportion to its length and to the length of its object streams.
    /// </summary>
    [FuzzTarget("pdf-reading-limits", MaxLength = 1024)]
    [FuzzSeedSource(nameof(GetReadingLimitsSeeds))]
    [FuzzDictionary(nameof(PdfTokens))]
    internal static void ReadingLimits(byte structure, byte high, byte low, ReadOnlySpan<byte> data)
    {
        const int EntryLength = 4;
        var count = (high << 8) | low;
        var file = new List<byte>("%PDF-1.7\n1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n2 0 obj\n<< /Type /Pages /Kids [] /Count 0 >>\nendobj\n"u8.ToArray());
        var decodedLength = 0;
        if (data.IsEmpty)
        {
            data = [0];
        }

        switch (structure % 3)
        {
            case 0:
                // The entries repeat the data; the ones of the catalog and of the page tree come first
                var entries = new byte[(count * 16 * EntryLength) + (3 * EntryLength)];
                byte[] first = [0, 0, 0, 0, 1, 0, 9, 0, 1, 0, 58, 0];
                first.CopyTo(entries, 0);
                Repeat(data, entries.AsSpan(first.Length));
                var xref = file.Count;
                AddCompressedStream(file, 3, entries, string.Create(CultureInfo.InvariantCulture, $"/Type /XRef /W [1 2 1] /Index [0 3 10 {count * 16}] /Size {(count * 16) + 10} /Root 1 0 R"));
                AddText(file, string.Create(CultureInfo.InvariantCulture, $"startxref\n{xref}\n%%EOF\n"));
                break;

            case 1:
                // Each pair of bytes of the first half of the data is the offset of an object; the second half is the content
                var offsets = data[..(data.Length / 2)];
                var header = new StringBuilder();
                var objectCount = Math.Min(count, 2000);
                for (var i = 0; i < objectCount; i++)
                {
                    var offset = offsets.Length < 2 ? 0 : (offsets[(i * 2) % (offsets.Length - 1)] << 8) | offsets[((i * 2) % (offsets.Length - 1)) + 1];
                    header.Append(CultureInfo.InvariantCulture, $"{10 + i} {offset} ");
                }

                var content = new byte[header.Length + 65536];
                Encoding.ASCII.GetBytes(header.ToString()).CopyTo(content, 0);
                Repeat(data[(data.Length / 2)..], content.AsSpan(header.Length));
                decodedLength = content.Length;
                AddCompressedStream(file, 3, content, string.Create(CultureInfo.InvariantCulture, $"/Type /ObjStm /N {objectCount} /First {header.Length}"));
                break;

            default:
                var positions = new List<int>();
                for (var i = 0; i < Math.Min(count, 2000); i++)
                {
                    positions.Add(file.Count);
                    AddText(file, string.Create(CultureInfo.InvariantCulture, $"{10 + i} 0 obj"));
                    file.AddRange(data[..Math.Min(data.Length, 64)]);
                }

                var table = file.Count;
                AddText(file, string.Create(CultureInfo.InvariantCulture, $"\nxref\n0 3\n0000000000 65535 f \n0000000009 00000 n \n0000000058 00000 n \n10 {positions.Count}\n"));
                foreach (var position in positions)
                {
                    AddText(file, string.Create(CultureInfo.InvariantCulture, $"{position:D10} 00000 n \n"));
                }

                AddText(file, string.Create(CultureInfo.InvariantCulture, $"trailer\n<< /Size {10 + positions.Count} /Root 1 0 R >>\nstartxref\n{table + 1}\n%%EOF\n"));
                break;
        }

        var bytes = file.ToArray();
        var before = GC.GetAllocatedBytesForCurrentThread();
        try
        {
            PdfDocument.Open(bytes, new PdfReadOptions { LoadAllObjects = true });
        }
        catch (PdfException)
        {
        }

        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        var maximum = (96L * 1024 * 1024) + (1024L * (bytes.Length + decodedLength));
        FuzzAssert.True(allocated <= maximum, $"{allocated} bytes are allocated to read a file of {bytes.Length} bytes, whose object stream has {decodedLength} bytes");

        static void Repeat(ReadOnlySpan<byte> value, Span<byte> destination)
        {
            for (var i = 0; i < destination.Length; i += value.Length)
            {
                value[..Math.Min(value.Length, destination.Length - i)].CopyTo(destination[i..]);
            }
        }

        static void AddText(List<byte> file, string text) => file.AddRange(Encoding.Latin1.GetBytes(text));

        static void AddCompressedStream(List<byte> file, int number, byte[] data, string dictionary)
        {
            using var compressed = new MemoryStream();
            using (var zlib = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
            {
                zlib.Write(data);
            }

            AddText(file, string.Create(CultureInfo.InvariantCulture, $"{number} 0 obj\n<< {dictionary} /Filter /FlateDecode /Length {compressed.Length} >>\nstream\n"));
            file.AddRange(compressed.ToArray());
            AddText(file, "\nendstream\nendobj\n");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetReadingLimitsSeeds()
    {
        yield return ("identical-entries", [0, 255, 255, 1, 0, 9, 0]);
        yield return ("free-entries", [0, 255, 255, 0, 0, 0, 0]);
        yield return ("compressed-entries", [0, 16, 0, 2, 0, 3, 0, 2, 0, 3, 1]);
        yield return FuzzSeed.FromText("same-offset", [1, 2, 0, 0, 0], "[0 0 0 0 0 0 0 0");
        yield return FuzzSeed.FromText("adjacent-objects", [1, 0, 4, 0, 0, 0, 4, 0, 8, 0, 12], "(a) [1] <<>> 12 ");
        yield return FuzzSeed.FromText("nested-strings", [2, 7, 208], "(");
        yield return FuzzSeed.FromText("nested-arrays", [2, 1, 0], "[ ");
        yield return FuzzSeed.FromText("objects", [2, 1, 0], " << /A (b) >> endobj\n");
    }

    /// <summary>
    /// The input is a PDF file, opened from memory and from a seekable stream that is read on demand and gives a few bytes
    /// for each read. Both read the same document, with the same revisions, the same texts and the same bytes when it is
    /// saved, or both throw a documented exception.
    /// </summary>
    [FuzzTarget("pdf-seekable", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(GetPdfSeeds))]
    [FuzzDictionary(nameof(PdfTokens))]
    internal static void Seekable(ReadOnlySpan<byte> data)
    {
        var file = data.ToArray();
        var options = new PdfReadOptions { MaxDecodedStreamLength = 1 << 20 };
        var expected = Read(() => PdfDocument.Open(file, options));
        using var stream = new ShortReadStream(file);
        var actual = Read(() => PdfDocument.OpenSeekable(stream, options));

        FuzzAssert.Equal(expected.Error, actual.Error, "The document read from a stream does not have the error of the document read from memory");
        FuzzAssert.Equal(expected.Pages, actual.Pages, "The document read from a stream does not have the pages of the document read from memory");
        FuzzAssert.Equal(expected.Text, actual.Text, "The document read from a stream does not have the text of the document read from memory");
        FuzzAssert.Equal(expected.Revisions, actual.Revisions, "The document read from a stream does not have the revisions of the document read from memory");
        FuzzAssert.True(expected.Saved.AsSpan().SequenceEqual(actual.Saved), "The document read from a stream is not saved as the document read from memory");

        static (string? Error, int Pages, string Text, string Revisions, byte[] Saved) Read(Func<PdfDocument> open)
        {
            try
            {
                var document = open();
                var text = string.Concat(document.Pages.Take(MaxReadPages).Select(page => page.ExtractText()));
                var revisions = string.Join(' ', document.Revisions.Select(revision => revision.Length));

                // The initialization vectors of an encrypted file are random
                return (null, document.Pages.Count, text, revisions, document.IsEncrypted ? [] : document.ToByteArray());
            }
            catch (PdfException ex)
            {
                return (ex.GetType().Name, 0, "", "", []);
            }
        }
    }

    private sealed class ShortReadStream(byte[] data) : MemoryStream(data, writable: false)
    {
        public override int Read(Span<byte> buffer) => base.Read(buffer[..Math.Min(buffer.Length, 1000)]);

        public override int Read(byte[] buffer, int offset, int count) => base.Read(buffer, offset, Math.Min(count, 1000));
    }

    /// <summary>
    /// The first byte selects the algorithm of the encryption and the second one its permissions; the next lines are the
    /// user password, the owner password, the title and the entries of the dictionary of the content stream (a <c>/Type</c>
    /// and a <c>/Filter</c>), and the rest is a text. A document saved with an <see cref="PdfEncryption"/> opens with the
    /// two passwords and with no other one, and none of its streams is in clear; so does another document saved with the
    /// encryption of the first one, new or read from a file.
    /// </summary>
    [FuzzTarget("pdf-encryption", MaxLength = 1024)]
    [FuzzSeedSource(nameof(GetEncryptionSeeds))]
    [FuzzDictionary(nameof(EncryptionTokens))]
    internal static void Encryption(byte algorithm, byte permissions, ReadOnlySpan<byte> data)
    {
        const string Marker = "This text of the content stream is not in clear";

        // The passwords of the oldest algorithms have 32 bytes
        var userPassword = Limit(FuzzReader.ReadUntil(ref data, (byte)'\n'));
        var ownerPassword = Limit(FuzzReader.ReadUntil(ref data, (byte)'\n'));
        var title = FuzzText.Decode(FuzzReader.ReadUntil(ref data, (byte)'\n')) + " ";
        var type = Encoding.Latin1.GetString(FuzzReader.ReadUntil(ref data, (byte)'\n'));
        var filter = Encoding.Latin1.GetString(FuzzReader.ReadUntil(ref data, (byte)'\n'));
        var encryption = new PdfEncryption(userPassword, ownerPassword)
        {
            Algorithm = FuzzReader.Pick(EncryptionAlgorithms, algorithm),
            Permissions = (PdfPermissions)(permissions << 2) & PdfPermissions.All,
            EncryptMetadata = (algorithm & 0x80) == 0,
        };

        var content = new PdfStream();
        content.SetData((byte[])[.. Encoding.ASCII.GetBytes("% " + Marker + " "), .. data], compressible: false);
        if (type.Length > 1 && type[1..] != "Metadata" && !type.Contains('\0', StringComparison.Ordinal))
        {
            content.Dictionary[PdfNames.Type] = PdfName.Create(type[1..]);
        }

        if (filter == "/Crypt")
        {
            content.Dictionary[PdfNames.Filter] = PdfNames.Crypt;
        }
        else if (filter == "[/Crypt]")
        {
            content.Dictionary[PdfNames.Filter] = new PdfArray(PdfNames.Crypt);
            content.Dictionary[PdfNames.DecodeParms] = new PdfArray(new PdfDictionary { [PdfNames.Name] = PdfName.Create("Identity") });
        }

        var expected = content.EncodedData.ToArray();
        var document = new PdfDocument { Encryption = encryption };
        var page = document.Pages.Add(PdfSize.A4);
        page.Dictionary[PdfNames.Contents] = document.Objects.Add(content);
        document.Information.Title = title;

        // Not every title is read as it was set (a surrogate alone, a language escape): the encryption does not change it
        var expectedTitle = PdfDocument.Open(new PdfDocument { Information = { Title = title } }.ToByteArray()).Information.Title;

        byte[] saved;
        try
        {
            saved = document.ToByteArray();
        }
        catch (ArgumentException)
        {
            // A character that PDFDocEncoding or SASLprep does not have
            return;
        }

        var read = Check(saved);
        CheckOther(new PdfDocument(), read);
        CheckOther(PdfDocument.Open(new PdfDocument { Pages = { PdfSize.A5 } }.ToByteArray()), read);

        void CheckOther(PdfDocument other, PdfDocument source)
        {
            other.Pages.Insert(0, source.Pages[0]);
            other.Information.Title = title;
            other.Encryption = source.Encryption;
            Check(other.ToByteArray());
        }

        PdfDocument Check(byte[] file)
        {
            FuzzAssert.False(file.AsSpan().IndexOf(Encoding.ASCII.GetBytes(Marker)) >= 0, "A stream is in clear in an encrypted document");
            var asUser = Open(file, userPassword, "user");
            Open(file, ownerPassword.Length == 0 ? userPassword : ownerPassword, "owner");
            try
            {
                // A password longer than 32 bytes has the same prefix as another one: this one starts with a character of its own
                PdfDocument.Open(file, new PdfReadOptions { Password = "\u0021not the password " + userPassword.Length.ToString(CultureInfo.InvariantCulture) });
                FuzzAssert.True(userPassword.StartsWith("!not", StringComparison.Ordinal) || ownerPassword.StartsWith("!not", StringComparison.Ordinal), "An encrypted document opens with a wrong password");
            }
            catch (PdfPasswordException)
            {
            }

            return asUser;
        }

        PdfDocument Open(byte[] file, string password, string name)
        {
            try
            {
                var result = PdfDocument.Open(file, new PdfReadOptions { Password = password, LoadAllObjects = true });
                FuzzAssert.True(result.IsEncrypted && !result.IsRepaired, $"The document opened with the {name} password is repaired or is not encrypted");
                FuzzAssert.Equal(encryption.Algorithm, result.Encryption!.Algorithm, $"The document opened with the {name} password has another algorithm");
                FuzzAssert.Equal(encryption.Permissions, result.Encryption.Permissions, $"The document opened with the {name} password has other permissions");
                FuzzAssert.Equal(expectedTitle, result.Information.Title, $"The document opened with the {name} password has another title");
                var stream = result.Pages[0].Dictionary.Get<PdfStream>(PdfNames.Contents);
                FuzzAssert.True(stream is not null && stream.GetDecodedData().AsSpan().SequenceEqual(expected), $"The document opened with the {name} password has another content");
                return result;
            }
            catch (PdfException ex)
            {
                FuzzAssert.Fail($"The document does not open with the {name} password: {ex.Message}");
                throw;
            }
        }

        static string Limit(ReadOnlySpan<byte> password)
        {
            var text = FuzzText.Decode(password);
            return text.Length > 32 ? text[..32] : text;
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetEncryptionSeeds()
    {
        for (byte algorithm = 0; algorithm < EncryptionAlgorithms.Length; algorithm++)
        {
            var name = EncryptionAlgorithms[algorithm].ToString();
            yield return FuzzSeed.FromText(name, [algorithm, 0xFF], "user\nowner\nTitle\n\n\nText");
            yield return FuzzSeed.FromText(name + "-crypt-filter", [algorithm, 0x01], "user\nowner\nTitle\n\n/Crypt\nText");
            yield return FuzzSeed.FromText(name + "-identity", [algorithm, 0x00], "user\n\n\u4E2D\n\n[/Crypt]\nText");
            yield return FuzzSeed.FromText(name + "-type", [(byte)(algorithm | 0x80), 0x10], "\nowner\nTitle\n/XRef\n\nText");
        }

        yield return FuzzSeed.FromText("unicode-password", [3, 0xFF], "\u4E2D\u6587\n\uFB01le\u00AD\nTitle\n/EmbeddedFile\n\n");
    }
}
