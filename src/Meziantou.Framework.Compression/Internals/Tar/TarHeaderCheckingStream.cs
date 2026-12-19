#if !NET11_0_OR_GREATER
using System.Diagnostics.CodeAnalysis;

namespace Meziantou.Framework.Compression.Internals.Tar;

/// <summary>
/// A view of a tar stream that rejects the header of a metadata entry (extended attributes, GNU long name) larger than
/// <see cref="MaxMetadataSize"/>. <see cref="System.Formats.Tar.TarReader"/> allocates a buffer of the size of such an entry
/// before reading its content: in .NET 10, a 1.6 GB size in a small archive allocates 1.6 GB before reporting that the archive
/// is truncated (fuzz regression). .NET 11 rejects these entries itself, with the same limit.
/// </summary>
/// <remarks>
/// <see cref="System.Formats.Tar.TarReader"/> reads a header with a read of one record (512 bytes). The records are checked
/// while <see cref="IsReadingHeaders"/> is <see langword="true"/>: the reader of the archive sets it only while the reads are
/// headers, the content of their metadata entries, or the padding that ends the content of an entry (less than a record). A
/// read that starts in the content of a metadata entry is not a header, even when it is one record (a long name of 511
/// characters and its NUL terminator).
/// </remarks>
internal sealed class TarHeaderCheckingStream : Stream
{
    /// <summary>The largest metadata entry that .NET 11 reads (<c>TarHeader.MaxMetadataBlockSize</c>).</summary>
    internal const int MaxMetadataSize = 1024 * 1024;

    private const int RecordSize = 512;
    private const int SizeOffset = 124;
    private const int SizeLength = 12;
    private const int TypeFlagOffset = 156;

    [SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "The view does not own the stream")]
    private readonly Stream _inner;

    // The number of bytes read from a stream that is not seekable
    private long _position;

    // The end of the content of the last metadata entry whose header was checked
    private long _metadataContentEnd = -1;

    public TarHeaderCheckingStream(Stream inner)
    {
        _inner = inner;
    }

    /// <summary>Gets or sets a value indicating whether the records that are read are headers to check.</summary>
    public bool IsReadingHeaders { get; set; } = true;

    public override bool CanRead => true;

    public override bool CanSeek => _inner.CanSeek;

    public override bool CanWrite => false;

    public override long Length => _inner.Length;

    public override long Position
    {
        get => _inner.Position;
        set => _inner.Position = value;
    }

    private long CurrentPosition => _inner.CanSeek ? _inner.Position : _position;

    public override int Read(Span<byte> buffer)
    {
        var start = CurrentPosition;
        var read = _inner.Read(buffer);
        if (IsPartOfHeader(buffer.Length, read, start))
        {
            // A decompression stream can return a part of a header: the header is checked whole
            read += _inner.ReadAtLeast(buffer[read..], RecordSize - read, throwOnEndOfStream: false);
        }

        OnRead(buffer, read, start);
        return read;
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var start = CurrentPosition;
        var read = await _inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        if (IsPartOfHeader(buffer.Length, read, start))
        {
            read += await _inner.ReadAtLeastAsync(buffer[read..], RecordSize - read, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
        }

        OnRead(buffer.Span, read, start);
        return read;
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        return Read(buffer.AsSpan(offset, count));
    }

    public override int ReadByte()
    {
        Span<byte> value = stackalloc byte[1];
        return Read(value) is 1 ? value[0] : -1;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        ValidateBufferArguments(buffer, offset, count);
        return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);

    public override void Flush()
    {
    }

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    private bool IsHeader(int bufferLength, long start) => IsReadingHeaders && bufferLength is RecordSize && start >= _metadataContentEnd;

    private bool IsPartOfHeader(int bufferLength, int read, long start) => read is > 0 and < RecordSize && IsHeader(bufferLength, start);

    private void OnRead(ReadOnlySpan<byte> buffer, int read, long start)
    {
        if (!_inner.CanSeek)
        {
            _position += read;
        }

        if (read is RecordSize && IsHeader(buffer.Length, start))
        {
            CheckHeader(buffer, start + RecordSize);
        }
    }

    /// <summary>
    /// Rejects the header of an entry whose content <see cref="System.Formats.Tar.TarReader"/> reads in memory (the extended
    /// attributes of PAX, and the long names and link targets of GNU) when the content is larger than <see cref="MaxMetadataSize"/>.
    /// </summary>
    /// <param name="header">The record that was read.</param>
    /// <param name="contentStart">The position after the record: the start of the content of the entry.</param>
    private void CheckHeader(ReadOnlySpan<byte> header, long contentStart)
    {
        if (header[TypeFlagOffset] is not ((byte)'x' or (byte)'g' or (byte)'L' or (byte)'K'))
            return;

        if (!TryParseSize(header.Slice(SizeOffset, SizeLength), out var size))
            return;

        if (size > MaxMetadataSize)
            throw new InvalidDataException("The tar archive is corrupted: a metadata entry is larger than 1 MB.");

        _metadataContentEnd = contentStart + (long)size;
    }

    /// <summary>
    /// Parses the size field as <see cref="System.Formats.Tar.TarReader"/> does: base-256 when the high bit of its first byte is
    /// set, octal digits otherwise. A value that overflows is <see cref="ulong.MaxValue"/>. A field that is not a number is
    /// left to the reader, which reports it.
    /// </summary>
    private static bool TryParseSize(ReadOnlySpan<byte> field, out ulong size)
    {
        size = 0;
        if ((field[0] & 0x80) is not 0)
        {
            // The first byte holds the sign (0x80 is positive, 0xFF is negative) and the other bytes the value, big-endian
            if (field[0] is not 0x80)
                return false;

            foreach (var value in field[1..])
            {
                if (size > ulong.MaxValue >> 8)
                {
                    size = ulong.MaxValue;
                    return true;
                }

                size = (size << 8) | value;
            }

            return true;
        }

        field = field.TrimEnd("\0 "u8);
        foreach (var value in field)
        {
            if (value is < (byte)'0' or > (byte)'7')
                return false;

            if (size > ulong.MaxValue >> 3)
            {
                size = ulong.MaxValue;
                return true;
            }

            size = (size << 3) | (uint)(value - '0');
        }

        return true;
    }
}
#endif
