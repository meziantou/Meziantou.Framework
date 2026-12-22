using System.Diagnostics.CodeAnalysis;
using Meziantou.Framework.Compression.Internals.IO;

namespace Meziantou.Framework.Compression.Internals.Zip;

/// <summary>
/// Reads the raw content of a streamed entry whose size is not known, up to its data descriptor. A position is the end of
/// the content when a data descriptor that matches the bytes read so far starts there: its compressed size is the number
/// of bytes before it (and, for a stored entry that is not encrypted, its CRC-32 and its uncompressed size are the ones of
/// these bytes), and it is followed by the signature of a header. Content that contains such a descriptor is read
/// incorrectly; it is very unlikely by chance (the size must match), as SharpCompress and Info-ZIP assume too.
/// The content is read from the buffer of the input, which is then at the byte that follows the descriptor.
/// </summary>
internal sealed class ZipDescriptorScanStream : ReadOnlyStreamBase
{
    [SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "The reader owns the input")]
    private readonly PushbackStream _input;
    private readonly bool _zip64;

    // The CRC-32 of the content read so far, for a stored entry
    private readonly System.IO.Hashing.Crc32? _crc;
    private long _position;

    /// <param name="input">The input, at the start of the content.</param>
    /// <param name="stored">Whether the entry is stored and not encrypted: the descriptor must have the CRC-32 and the length of the bytes before it.</param>
    /// <param name="zip64">Whether the entry is a zip64 entry (64-bit sizes in the descriptor).</param>
    public ZipDescriptorScanStream(PushbackStream input, bool stored, bool zip64)
    {
        _input = input;
        _crc = stored ? new() : null;
        _zip64 = zip64;
    }

    /// <summary>Gets the data descriptor, once the content is read to its end.</summary>
    public ZipDataDescriptor? Descriptor { get; private set; }

    protected override int ReadCore(Span<byte> buffer)
    {
        if (Descriptor is not null || buffer.IsEmpty)
            return 0;

        int read;
        while (!TryReadBuffered(buffer, out read))
        {
            _input.Fill(ZipDataDescriptor.MaxLookahead);
        }

        return read;
    }

    protected override async ValueTask<int> ReadAsyncCore(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        if (Descriptor is not null || buffer.IsEmpty)
            return 0;

        int read;
        while (!TryReadBuffered(buffer.Span, out read))
        {
            await _input.FillAsync(async: true, ZipDataDescriptor.MaxLookahead, cancellationToken).ConfigureAwait(false);
        }

        return read;
    }

    /// <summary>Reads the content that is in the buffer of the input, or returns <see langword="false"/> when the input must be read to know whether the next byte is in the content.</summary>
    private bool TryReadBuffered(Span<byte> buffer, out int read)
    {
        // A position is checked once the bytes of the longest descriptor and of the next signature are known
        var data = _input.Buffered;
        var length = Math.Min(buffer.Length, _input.IsEndOfInput ? data.Length : data.Length - ZipDataDescriptor.MaxLookahead + 1);
        if (length <= 0)
        {
            if (_input.IsEndOfInput)
                throw new InvalidDataException("The data descriptor of a zip entry is not found: the archive is truncated or corrupted.");

            read = 0;
            return false;
        }

        var descriptorLength = FindDescriptor(data, ref length);
        data[..length].CopyTo(buffer);
        _position += length;
        _input.Advance(length + descriptorLength);
        read = length;
        return true;
    }

    /// <summary>
    /// Finds the first descriptor that starts in the first <paramref name="length"/> bytes, and sets <paramref name="length"/>
    /// to its offset. The positions to check are the ones followed by the letters <c>PK</c> of the next signature, at the
    /// distance of one of the forms of a descriptor.
    /// </summary>
    /// <returns>The length of the descriptor, or 0 when there is none.</returns>
    private int FindDescriptor(ReadOnlySpan<byte> data, ref int length)
    {
        var hashed = 0;
        var position = 0;
        var searched = data[..Math.Min(data.Length, length + ZipDataDescriptor.MaxLength + 1)];
        while (position < length && position + ZipDataDescriptor.MinLength < searched.Length)
        {
            var signature = searched[(position + ZipDataDescriptor.MinLength)..].IndexOf("PK"u8);
            if (signature < 0)
                break;

            signature += position + ZipDataDescriptor.MinLength;
            position = Math.Max(position, signature - ZipDataDescriptor.MaxLength);
            for (; position < length && position <= signature - ZipDataDescriptor.MinLength; position++)
            {
                var candidate = data[position..];
                if (!ZipDataDescriptor.MayStartAt(candidate, _position + position))
                    continue;

                _crc?.Append(data[hashed..position]);
                hashed = position;
                if (ZipDataDescriptor.TryMatch(candidate, _position + position, _crc?.GetCurrentHashAsUInt32(), stored: _crc is not null, _zip64, requireNextSignature: true, out var descriptor, out var descriptorLength))
                {
                    Descriptor = descriptor;
                    length = position;
                    return descriptorLength;
                }
            }
        }

        _crc?.Append(data[hashed..length]);
        return 0;
    }
}
