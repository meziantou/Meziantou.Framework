using System.Buffers;
using System.Buffers.Binary;
using Meziantou.Framework.Compression.Internals.IO;

namespace Meziantou.Framework.Compression.Internals.SevenZip;

/// <summary>Finds the archive of a self-extracting file, after its executable stub.</summary>
internal static class SevenZipSignatureScanner
{
    /// <summary>The largest offset at which an archive is searched, as 7-Zip.</summary>
    public const int MaxOffset = 1 << 23;

    private const int BufferSize = 64 * 1024;

    /// <summary>
    /// Finds the first signature header in the first <see cref="MaxOffset"/> bytes after <paramref name="start"/>. The stubs
    /// contain the signature too, in their code, so the CRC of the header is also checked.
    /// </summary>
    /// <returns>The position of the archive in <paramref name="stream"/>, or -1.</returns>
    public static async ValueTask<long> FindAsync(Stream stream, long start, bool async, CancellationToken cancellationToken)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            stream.Position = start;
            var bufferPosition = start;
            var length = 0;
            while (true)
            {
                var read = await stream.ReadUpToAsync(buffer.AsMemory(length, BufferSize - length), BufferSize - length, async, cancellationToken).ConfigureAwait(false);
                length += read;
                var index = IndexOfSignatureHeader(buffer.AsSpan(0, length));
                if (index >= 0)
                    return bufferPosition + index - start > MaxOffset ? -1 : bufferPosition + index;

                // A header can start in the last bytes of the buffer
                var kept = Math.Min(length, SevenZipConstants.SignatureHeaderSize - 1);
                if (read is 0 || bufferPosition + length - kept - start > MaxOffset)
                    return -1;

                buffer.AsSpan(length - kept, kept).CopyTo(buffer);
                bufferPosition += length - kept;
                length = kept;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static int IndexOfSignatureHeader(ReadOnlySpan<byte> data)
    {
        const int HeaderSize = SevenZipConstants.SignatureHeaderSize;
        var index = 0;
        while (true)
        {
            var next = data[index..].IndexOf(SevenZipConstants.Signature);
            if (next < 0 || index + next + HeaderSize > data.Length)
                return -1;

            index += next;
            if (IsSignatureHeader(data.Slice(index, HeaderSize)))
                return index;

            index++;
        }
    }

    private static bool IsSignatureHeader(ReadOnlySpan<byte> header)
    {
        return header[6] is 0
            && System.IO.Hashing.Crc32.HashToUInt32(header[12..]) == BinaryPrimitives.ReadUInt32LittleEndian(header[8..]);
    }
}
