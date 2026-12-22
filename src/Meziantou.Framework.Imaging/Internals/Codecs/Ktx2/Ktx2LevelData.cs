using System.Buffers.Binary;
using System.IO.Compression;
using Meziantou.Framework.Hashing;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The data of one level of a texture: read where it is when it is not supercompressed, inflated whole when it is
/// (Zstandard, ZLIB), or the slices of its BasisLZ images. An entry of a collection gets the inflated image and the BasisLZ
/// codebooks from the <see cref="Ktx2CollectionCache"/>.
/// </summary>
internal sealed class Ktx2LevelData : IDisposable
{
    private readonly RandomAccessSource _source;
    private readonly Ktx2Texture _texture;
    private readonly Ktx2Level _entry;
    private readonly Ktx2CollectionCache? _cache;
    private PooledBuffer? _inflated;
    private long _inflatedOffset;
    private AllocationCharge? _restOfLevel;
    private Etc1SCodebooks? _codebooks;

    private Ktx2LevelData(RandomAccessSource source, Ktx2Texture texture, int level, Ktx2CollectionCache? cache)
    {
        _cache = cache;
        _source = source;
        _texture = texture;
        _entry = texture.LevelIndex[level];
    }

    public static Ktx2LevelData Open(RandomAccessSource source, Ktx2Texture texture, int level, ImageCodecContext context)
    {
        var data = new Ktx2LevelData(source, texture, level, cache: null);
        try
        {
            if (IsInflated(texture))
            {
                data._inflated = Inflate(source, texture, level, context);
            }

            return data;
        }
        catch
        {
            data.Dispose();
            throw;
        }
    }

    /// <summary>Opens the level of one image of a collection.</summary>
    public static Ktx2LevelData Open(RandomAccessSource source, Ktx2Texture texture, Ktx2Subresource subresource, ImageCodecContext context, Ktx2CollectionCache? cache)
    {
        // A level of one image is not kept: the entries of a chain of levels do not share anything
        var level = subresource.MipLevel;
        if (cache is null || (IsInflated(texture) && (long)texture.Layers * texture.FaceCount * texture.GetLevelDepth(level) == 1))
            return Open(source, texture, level, context);

        var data = new Ktx2LevelData(source, texture, level, cache);
        if (IsInflated(texture))
        {
            (data._inflated, data._inflatedOffset, data._restOfLevel) = cache.GetImage(source, subresource, context);
        }

        return data;
    }

    /// <summary>Reads bytes of the level, once inflated.</summary>
    public void Read(long offset, Span<byte> destination)
    {
        if (_inflated is not null)
        {
            _inflated.Span.Slice((int)(offset - _inflatedOffset), destination.Length).CopyTo(destination);
            return;
        }

        _source.Read(_entry.Offset + offset, destination);
    }

    /// <summary>Decodes the ETC1S blocks of an image of a BasisLZ level.</summary>
    public Etc1SIndices DecodeEtc1S(Ktx2Subresource subresource, Etc1SIndices? previous, ImageCodecContext context)
    {
        var image = _texture.BasisImages[_texture.GetBasisImageIndex(subresource)];
        var (columns, rows) = _texture.GetBlockCounts(subresource.MipLevel);
        _codebooks ??= _cache?.GetCodebooks(_source, context) ?? Etc1SCodebooks.Read(_source, _texture, context);
        return Etc1SIndices.Decode(_source, _texture, _codebooks, _entry, image, columns, rows, previous, context);
    }

    public void Dispose()
    {
        _inflated?.Dispose();
        _inflated = null;
        _restOfLevel?.Dispose();
        _restOfLevel = null;
        _codebooks?.Dispose();
        _codebooks = null;
    }

    /// <summary>Determines whether the levels of a texture are inflated whole.</summary>
    private static bool IsInflated(Ktx2Texture texture) => texture.Scheme is Ktx2Format.SchemeZstandard or Ktx2Format.SchemeZlib;

    /// <summary>
    /// Determines whether inflating a level copies its compressed bytes: the ZLIB stream reads a buffer, and the bytes of an
    /// input read from a stream are buffered.
    /// </summary>
    public static bool CopiesCompressedBytes(RandomAccessSource source, Ktx2Texture texture) => texture.Scheme == Ktx2Format.SchemeZlib || !source.IsInMemory;

    /// <summary>Inflates a level.</summary>
    /// <param name="source">The input.</param>
    /// <param name="texture">The texture.</param>
    /// <param name="level">The level.</param>
    /// <param name="context">The operation context. Its scope is charged with the level while it is inflated, whatever the scope of the buffer.</param>
    /// <param name="tryRent">Gets the buffer of the level, or <see langword="null"/> to rent it from the scope of the operation.</param>
    /// <returns>The buffer, whose first bytes are the level.</returns>
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The buffer is returned to the caller, or disposed when the inflation fails.")]
    public static PooledBuffer Inflate(RandomAccessSource source, Ktx2Texture texture, int level, ImageCodecContext context, Func<int, PooledBuffer?>? tryRent = null)
    {
        var entry = texture.LevelIndex[level];
        if (entry.UncompressedLength > int.MaxValue - 64)
            throw new ImageResourceLimitException(ImageResourceLimitKind.LiveAllocationBytes, context.Limits.MaxLiveAllocationBytes, entry.UncompressedLength);

        // The uncompressed length is the one the images of the level have (validated): an expansion beyond it is an error
        var length = (int)entry.UncompressedLength;
        using var reservation = context.Scope.Reserve(context.Scope.GetChargedSize(length), AllocationKind.DecoderState);
        PooledBuffer? inflated = null;
        PooledBuffer? copy = null;
        try
        {
            inflated = tryRent?.Invoke(length) ?? reservation.Rent(length, clear: false);
            if (!source.TryGetSpan(entry.Offset, entry.Length, out var compressed))
            {
                copy = source.ReadToBuffer(entry.Offset, entry.Length);
                compressed = copy.Span;
            }

            var destination = inflated.Span[..length];
            if (texture.Scheme == Ktx2Format.SchemeZstandard)
            {
                try
                {
                    new ZstdDecoder().Decompress(compressed, destination);
                }
                catch (InvalidDataException exception)
                {
                    throw new InvalidImageContentException(string.Create(CultureInfo.InvariantCulture, $"The KTX 2.0 file is invalid: the Zstandard data of the level {level} are malformed: {exception.Message}"), ImageFormat.Ktx2, exception);
                }
            }
            else
            {
                // The ZLIB stream reads a buffer: a copy rented from the scope when the input is a span
                if (copy is null)
                {
                    copy = context.Scope.Rent(compressed.Length, AllocationKind.DecoderState, clear: false);
                    compressed.CopyTo(copy.Span);
                }

                InflateZlib(copy, destination, level, context.CancellationToken);
            }

            return inflated;
        }
        catch
        {
            inflated?.Dispose();
            throw;
        }
        finally
        {
            copy?.Dispose();
        }
    }

    private static void InflateZlib(PooledBuffer stored, Span<byte> destination, int level, CancellationToken cancellationToken)
    {
        var compressed = stored.Span;
        if (compressed.Length < 6)
            throw Ktx2Format.Invalid(string.Create(CultureInfo.InvariantCulture, $"the ZLIB data of the level {level} are truncated."));

        try
        {
            using var input = new ZlibInputStream(stored.RawBuffer, stored.Length);
            using var zlib = new ZLibStream(input, CompressionMode.Decompress);
            var written = 0;
            while (written < destination.Length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var read = zlib.Read(destination[written..]);
                if (read <= 0)
                    throw Ktx2Format.Invalid(string.Create(CultureInfo.InvariantCulture, $"the ZLIB data of the level {level} produce {written} bytes; {destination.Length} are expected."));

                written += read;
            }

            Span<byte> extra = stackalloc byte[1];
            if (zlib.Read(extra) != 0)
                throw Ktx2Format.Invalid(string.Create(CultureInfo.InvariantCulture, $"the ZLIB data of the level {level} produce more than {destination.Length} bytes."));

            // The stream needs its whole checksum to end: when it ends before the last byte, other bytes follow it
            if (!input.IsRead)
                throw Ktx2Format.Invalid(string.Create(CultureInfo.InvariantCulture, $"the ZLIB data of the level {level} are followed by other bytes."));
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException)
        {
            throw new InvalidImageContentException(string.Create(CultureInfo.InvariantCulture, $"The KTX 2.0 file is invalid: the ZLIB data of the level {level} are malformed."), ImageFormat.Ktx2, exception);
        }

        // ZLibStream reports a truncated stream as a clean end: the checksum must be its last four bytes
        if (Adler32.Compute(destination) != BinaryPrimitives.ReadUInt32BigEndian(compressed[^4..]))
            throw Ktx2Format.Invalid(string.Create(CultureInfo.InvariantCulture, $"the ZLIB data of the level {level} are truncated, followed by other bytes, or do not match their checksum."));
    }

    /// <summary>
    /// The compressed bytes of a level, whose last bytes are given one at a time: a ZLIB stream that ends before the last
    /// one leaves it unread, whatever the size of the reads of <see cref="ZLibStream"/>.
    /// </summary>
    private sealed class ZlibInputStream(byte[] data, int length) : Stream
    {
        private const int ChecksumLength = 4;

        private int _position;

        /// <summary>Gets a value indicating whether every byte was read.</summary>
        public bool IsRead => _position == length;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            var available = Math.Max(length - ChecksumLength - _position, Math.Min(1, length - _position));
            var count = Math.Min(available, buffer.Length);
            data.AsSpan(_position, count).CopyTo(buffer);
            _position += count;
            return count;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
