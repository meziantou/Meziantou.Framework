using System.Buffers.Binary;
using System.IO.Compression;
using Meziantou.Framework.Fonts;
using Meziantou.Framework.Imaging.CorpusGenerator.Common;

// Rewrites WOFF2 files in place with their Brotli stream stored uncompressed (see readme.md). The arguments are WOFF2
// files, or folders whose WOFF2 files are rewritten.
if (args.Length == 0)
{
    Console.Error.WriteLine("Usage: dotnet run --project tools/Meziantou.Framework.Fonts.UncompressedWoff2 -- <file.woff2 | folder>...");
    return 1;
}

var environment = new PooledFontEnvironment(FontResourceLimits.Default, 1L << 30);
foreach (var argument in args)
{
    var files = Directory.Exists(argument) ? Directory.GetFiles(argument, "*.woff2").Order(StringComparer.Ordinal).ToArray() : [argument];
    foreach (var file in files)
    {
        var original = File.ReadAllBytes(file);
        var rewritten = Rewrite(original);

        // The font the file holds must not change: the rewritten file expands to the same bytes
        var expected = FontLoader.Load(original, environment)[0].Data.Bytes;
        var actual = FontLoader.Load(rewritten, environment)[0].Data.Bytes;
        if (!expected.Span.SequenceEqual(actual.Span))
            throw new InvalidOperationException($"'{file}' does not expand to the same font once rewritten");

        if (!original.AsSpan().SequenceEqual(rewritten))
        {
            File.WriteAllBytes(file, rewritten);
        }

        Console.WriteLine($"{Path.GetFileName(file)}: {original.Length} -> {rewritten.Length} bytes");
    }
}

return 0;

static byte[] Rewrite(byte[] file)
{
    const int HeaderLength = 48;
    if (file.Length < HeaderLength || BinaryPrimitives.ReadUInt32BigEndian(file) != 0x774F4632)
        throw new InvalidOperationException("The file is not a WOFF2 file");

    // A collection has a second directory, and the metadata and private data blocks follow the stream: none of the
    // bundled fonts has them
    if (BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(4)) == 0x74746366)
        throw new InvalidOperationException("Font collections are not supported");

    if (BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(28)) != 0 || BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(40)) != 0)
        throw new InvalidOperationException("WOFF2 files with metadata or private data are not supported");

    // Section 4.1: the table directory, whose entries have a variable length, precedes the stream
    var tableCount = BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(12));
    var compressedLength = (int)BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(20));
    var cursor = HeaderLength;
    for (var i = 0; i < tableCount; i++)
    {
        var flags = file[cursor++];
        var tag = flags & 0x3F;
        if (tag == 63)
        {
            cursor += 4;
        }

        ReadBase128(file, ref cursor);
        var version = flags >> 6;
        var isTransformed = tag is 10 or 11 ? version == 0 : version != 0;
        if (isTransformed)
        {
            ReadBase128(file, ref cursor);
        }
    }

    byte[] tables;
    using (var input = new MemoryStream(file, cursor, compressedLength, writable: false))
    using (var brotli = new BrotliStream(input, CompressionMode.Decompress))
    using (var output = new MemoryStream())
    {
        brotli.CopyTo(output);
        tables = output.ToArray();
    }

    var stored = FontStoredBrotli.Write(tables);
    var result = new byte[(cursor + stored.Length + 3) & ~3];
    file.AsSpan(0, cursor).CopyTo(result);
    stored.CopyTo(result, cursor);
    BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(8), (uint)result.Length);
    BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(20), (uint)stored.Length);
    return result;
}

static void ReadBase128(byte[] data, ref int cursor)
{
    for (var i = 0; i < 5; i++)
    {
        if ((data[cursor++] & 0x80) == 0)
            return;
    }

    throw new InvalidOperationException("Invalid UIntBase128 value");
}
