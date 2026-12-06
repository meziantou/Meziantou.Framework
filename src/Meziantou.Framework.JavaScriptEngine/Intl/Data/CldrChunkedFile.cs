using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;

namespace Meziantou.Framework.JavaScriptEngine.Intl.Data;

/// <summary>
/// A data file made of independently Deflate-compressed chunks, so that only the chunks in use are decompressed. The
/// chunks are decompressed on first use and kept; the instances are thread-safe. Deflate is the only compression that
/// the browser (WebAssembly) decompresses.
/// <code>
/// "MFCD" formatVersion:u8 reserved:u8[3] chunkCount:u32 offset:u32[chunkCount + 1]   (little endian, from the file start)
/// chunk: uncompressedLength:u32 dictionary:varint deflate-data
/// </code>
/// A chunk may be compressed with a preset dictionary, as with deflateSetDictionary of zlib (dictionary = the index of
/// the chunk that contains it + 1, 0 for none): the Deflate data refers to the dictionary as if it preceded the data, so
/// the small chunks of a category compress much better with a dictionary of the strings that are common in the category.
/// The decompressors of .NET do not support preset dictionaries: the dictionary is given to the decompressor as a stored
/// block before the data, and its output is skipped.
/// </summary>
internal sealed class CldrChunkedFile
{
    public const byte FormatVersion = 3;

    /// <summary>The maximum size of a dictionary: the window of Deflate.</summary>
    public const int MaxDictionaryLength = 32768;

    private const int HeaderSize = 12;

    private readonly string? _resourceName;
    private readonly byte[]? _content;
    private readonly uint[] _offsets;
    private readonly byte[]?[] _chunks;

    private CldrChunkedFile(string? resourceName, byte[]? content, ReadOnlySpan<byte> offsets)
    {
        _resourceName = resourceName;
        _content = content;
        var chunkCount = (offsets.Length / 4) - 1;
        _offsets = new uint[chunkCount + 1];
        for (var i = 0; i < _offsets.Length; i++)
        {
            _offsets[i] = BinaryPrimitives.ReadUInt32LittleEndian(offsets[(i * 4)..]);
        }

        _chunks = new byte[]?[chunkCount];
    }

    public int ChunkCount => _chunks.Length;

    /// <summary>Gets the size of the file, in bytes.</summary>
    public long Length => _offsets[^1];

    /// <summary>Opens a data file embedded in the engine assembly.</summary>
    public static CldrChunkedFile FromResource(string resourceName)
    {
        using var stream = OpenResource(resourceName);
        var header = new byte[HeaderSize];
        stream.ReadExactly(header);
        var offsets = new byte[GetOffsetsLength(header)];
        stream.ReadExactly(offsets);
        return new CldrChunkedFile(resourceName, content: null, offsets);
    }

    /// <summary>Opens a data file from its content.</summary>
    public static CldrChunkedFile FromBytes(byte[] content)
    {
        return new CldrChunkedFile(resourceName: null, content, content.AsSpan(HeaderSize, GetOffsetsLength(content)));
    }

    /// <summary>Gets the decompressed content of a chunk.</summary>
    public byte[] GetChunk(int index)
    {
        var chunk = Volatile.Read(ref _chunks[index]);
        if (chunk is null)
        {
            chunk = Decompress(index);
            chunk = Interlocked.CompareExchange(ref _chunks[index], chunk, comparand: null) ?? chunk;
        }

        return chunk;
    }

    /// <summary>
    /// Decompresses a chunk without keeping it, for the chunks that are decoded into other structures once (e.g. the root
    /// collation table): the decompressed bytes are not retained.
    /// </summary>
    public byte[] ReadChunk(int index) => Volatile.Read(ref _chunks[index]) ?? Decompress(index);

    /// <summary>Gets the compressed size of a chunk, in bytes.</summary>
    public int GetCompressedChunkLength(int index) => (int)(_offsets[index + 1] - _offsets[index]);

    /// <summary>Gets whether a chunk was decompressed.</summary>
    public bool IsChunkLoaded(int index) => Volatile.Read(ref _chunks[index]) is not null;

    private byte[] ReadCompressedChunk(int index)
    {
        var start = _offsets[index];
        var length = GetCompressedChunkLength(index);
        if (_content is not null)
            return _content.AsSpan((int)start, length).ToArray();

        using var stream = OpenResource(_resourceName!);
        stream.Seek(start, SeekOrigin.Begin);
        var result = new byte[length];
        stream.ReadExactly(result);
        return result;
    }

    private static int GetOffsetsLength(ReadOnlySpan<byte> header)
    {
        if (header.Length < HeaderSize || !header[..4].SequenceEqual("MFCD"u8))
            throw new InvalidDataException("The CLDR data file is invalid");

        if (header[4] != FormatVersion)
            throw new InvalidDataException("The format of the CLDR data file is not supported: " + header[4]);

        return (BinaryPrimitives.ReadInt32LittleEndian(header[8..]) + 1) * 4;
    }

    private byte[] Decompress(int index)
    {
        var compressed = ReadCompressedChunk(index);
        var reader = new CldrBinaryReader(compressed, 4);
        if (compressed.Length < 5)
            throw new InvalidDataException("A chunk of the CLDR data file is invalid");

        var length = BinaryPrimitives.ReadInt32LittleEndian(compressed);
        var dictionaryIndex = (long)reader.ReadVarUInt64() - 1;
        if (length < 0 || dictionaryIndex >= _chunks.Length || dictionaryIndex == index)
            throw new InvalidDataException("A chunk of the CLDR data file is invalid");

        if (dictionaryIndex < 0)
            return Inflate(compressed, reader.Position, compressed.Length - reader.Position, skip: 0, length);

        // A stored block (BFINAL = 0, BTYPE = 00, LEN, NLEN) that contains the dictionary, then the data
        var dictionary = GetChunk((int)dictionaryIndex);
        if (dictionary.Length > MaxDictionaryLength)
            throw new InvalidDataException("A dictionary of the CLDR data file is invalid");

        var inputLength = 5 + dictionary.Length + compressed.Length - reader.Position;
        var input = ArrayPool<byte>.Shared.Rent(inputLength);
        try
        {
            input[0] = 0;
            BinaryPrimitives.WriteUInt16LittleEndian(input.AsSpan(1), (ushort)dictionary.Length);
            BinaryPrimitives.WriteUInt16LittleEndian(input.AsSpan(3), (ushort)~dictionary.Length);
            dictionary.CopyTo(input, 5);
            compressed.AsSpan(reader.Position).CopyTo(input.AsSpan(5 + dictionary.Length));
            return Inflate(input, 0, inputLength, dictionary.Length, length);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(input);
        }
    }

    // Decompresses the data and skips the first bytes of the output (the dictionary)
    private static byte[] Inflate(byte[] input, int offset, int count, int skip, int length)
    {
        var result = new byte[length];
        using var stream = new MemoryStream(input, offset, count, writable: false);
        using var deflate = new DeflateStream(stream, CompressionMode.Decompress);
        try
        {
            if (skip > 0)
            {
                var skipped = ArrayPool<byte>.Shared.Rent(skip);
                try
                {
                    deflate.ReadExactly(skipped, 0, skip);
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(skipped);
                }
            }

            deflate.ReadExactly(result);
        }
        catch (EndOfStreamException ex)
        {
            throw new InvalidDataException("A chunk of the CLDR data file is invalid", ex);
        }

        if (deflate.ReadByte() >= 0)
            throw new InvalidDataException("A chunk of the CLDR data file is invalid");

        return result;
    }

    private static Stream OpenResource(string resourceName)
    {
        return typeof(CldrChunkedFile).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException("The CLDR data is not embedded in the assembly: " + resourceName);
    }
}
