using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;

namespace Meziantou.Framework.Globalization.Cldr;

/// <summary>
/// A data file made of independently Deflate-compressed chunks, so that only the chunks in use are decompressed. The
/// chunks are decompressed on first use and kept; the instances are thread-safe. Deflate is the only compression that
/// the browser (WebAssembly) decompresses.
/// <code>
/// "MFCD" formatVersion:u8 flags:u8 reserved:u8[2] chunkCount:u32 offset:u32[chunkCount + 1]   (little endian, from the file start)
/// chunk: uncompressedLength:u32 deflate-data      (flags = 0)
/// chunk: data                                      (flags = <see cref="StoredFlag"/>)
/// </code>
/// A file whose chunks are stored (not compressed) is read in place: an embedded resource is read from the memory of the
/// loaded assembly (<see cref="UnmanagedMemoryStream.PositionPointer"/>), so its chunks take no memory on the heap.
/// </summary>
internal sealed class CldrChunkedFile
{
    public const byte FormatVersion = 3;

    /// <summary>The flag of the files whose chunks are stored, not compressed.</summary>
    public const byte StoredFlag = 1;

    private const int HeaderSize = 12;

    private readonly string? _resourceName;
    private readonly byte[]? _content;
    private readonly uint[] _offsets;
    private readonly byte[]?[] _chunks;

    // The stored file in the memory of the loaded assembly; the stream keeps it alive
    private readonly UnmanagedMemoryStream? _resourceStream;
    private readonly byte* _resourcePointer;

    private CldrChunkedFile(string? resourceName, byte[]? content, ReadOnlySpan<byte> header, ReadOnlySpan<byte> offsets)
    {
        _resourceName = resourceName;
        _content = content;
        IsStored = (header[5] & StoredFlag) != 0;
        var chunkCount = (offsets.Length / 4) - 1;
        _offsets = new uint[chunkCount + 1];
        for (var i = 0; i < _offsets.Length; i++)
        {
            _offsets[i] = BinaryPrimitives.ReadUInt32LittleEndian(offsets[(i * 4)..]);
            if (_offsets[i] < (i == 0 ? HeaderSize + offsets.Length : _offsets[i - 1]) || _offsets[i] > int.MaxValue)
                throw new InvalidDataException("The CLDR data file is invalid");
        }

        if (content is not null && content.Length < _offsets[^1])
            throw new InvalidDataException("The CLDR data file is invalid");

        _chunks = new byte[]?[chunkCount];
    }

    public int ChunkCount => _chunks.Length;

    /// <summary>Gets whether the chunks are stored, not compressed: they are read in place.</summary>
    public bool IsStored { get; }

    /// <summary>Gets the size of the file, in bytes.</summary>
    public long Length => _offsets[^1];

    /// <summary>Opens a data file embedded in the assembly that compiles this file.</summary>
    public static CldrChunkedFile FromResource(string resourceName)
    {
        var stream = OpenResource(resourceName);
        var header = new byte[HeaderSize];
        stream.ReadExactly(header);
        var offsets = new byte[GetOffsetsLength(header)];
        stream.ReadExactly(offsets);
        if ((header[5] & StoredFlag) == 0)
        {
            stream.Dispose();
            return new CldrChunkedFile(resourceName, content: null, header, offsets);
        }

        // A stored file is read in place: from the memory of the assembly when the resource is mapped (the stream is
        // kept, not disposed: it is the owner of the memory), else from a copy
        if (stream is UnmanagedMemoryStream unmanaged)
        {
            unsafe
            {
                return new CldrChunkedFile(resourceName, header, offsets, unmanaged, unmanaged.PositionPointer - unmanaged.Position);
            }
        }

        using (stream)
        {
            var content = new byte[stream.Length];
            stream.Position = 0;
            stream.ReadExactly(content);
            return new CldrChunkedFile(resourceName, content, header, offsets);
        }
    }

    /// <summary>Opens a data file from its content.</summary>
    public static CldrChunkedFile FromBytes(byte[] content)
    {
        return new CldrChunkedFile(resourceName: null, content, content, content.AsSpan(HeaderSize, GetOffsetsLength(content)));
    }

    private unsafe CldrChunkedFile(string resourceName, ReadOnlySpan<byte> header, ReadOnlySpan<byte> offsets, UnmanagedMemoryStream stream, byte* pointer)
        : this(resourceName, content: null, header, offsets)
    {
        if (stream.Length < Length)
            throw new InvalidDataException("The CLDR data file is invalid");

        _resourceStream = stream;
        unsafe
        {
            _resourcePointer = pointer;
        }
    }

    /// <summary>
    /// Gets the content of a chunk: in place for a stored file, else decompressed (and kept, see <see cref="GetChunk"/>).
    /// </summary>
    public ReadOnlySpan<byte> GetChunkSpan(int index)
    {
        if (!IsStored)
            return GetChunk(index);

        var start = (int)_offsets[index];
        var length = GetCompressedChunkLength(index);
        if (_content is not null)
            return _content.AsSpan(start, length);

        Debug.Assert(_resourceStream is not null);
        unsafe
        {
            // The memory of the assembly is valid for as long as the stream is alive (the instance keeps it)
            return new ReadOnlySpan<byte>(_resourcePointer + start, length);
        }
    }

    /// <summary>Gets the decompressed content of a chunk.</summary>
    public byte[] GetChunk(int index)
    {
        var chunk = Volatile.Read(ref _chunks[index]);
        if (chunk is null)
        {
            chunk = IsStored ? GetChunkSpan(index).ToArray() : Decompress(index);
            chunk = Interlocked.CompareExchange(ref _chunks[index], chunk, comparand: null) ?? chunk;
        }

        return chunk;
    }

    /// <summary>
    /// Decompresses a chunk without keeping it, for the chunks that are decoded into other structures once (e.g. the root
    /// collation table): the decompressed bytes are not retained.
    /// </summary>
    public byte[] ReadChunk(int index) => Volatile.Read(ref _chunks[index]) ?? (IsStored ? GetChunkSpan(index).ToArray() : Decompress(index));

    /// <summary>Gets the compressed (or stored) size of a chunk, in bytes.</summary>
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

        if (header[4] != FormatVersion || (header[5] & ~StoredFlag) != 0)
            throw new InvalidDataException("The format of the CLDR data file is not supported: " + header[4]);

        return (BinaryPrimitives.ReadInt32LittleEndian(header[8..]) + 1) * 4;
    }

    private byte[] Decompress(int index)
    {
        var compressed = ReadCompressedChunk(index);
        if (compressed.Length < 4)
            throw new InvalidDataException("A chunk of the CLDR data file is invalid");

        var length = BinaryPrimitives.ReadInt32LittleEndian(compressed);
        if (length < 0)
            throw new InvalidDataException("A chunk of the CLDR data file is invalid");

        var result = new byte[length];
        using var input = new MemoryStream(compressed, 4, compressed.Length - 4, writable: false);
        using var deflate = new DeflateStream(input, CompressionMode.Decompress);
        try
        {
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
