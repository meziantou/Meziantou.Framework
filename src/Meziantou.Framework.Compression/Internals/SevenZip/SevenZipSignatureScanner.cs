using System.Buffers;
using System.Buffers.Binary;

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
    public static long Find(Stream stream, long start)
    {
        const int HeaderSize = SevenZipConstants.SignatureHeaderSize;
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            stream.Position = start;
            var bufferPosition = start;
            var length = 0;
            while (true)
            {
                var read = stream.ReadAtLeast(buffer.AsSpan(length, BufferSize - length), BufferSize - length, throwOnEndOfStream: false);
                length += read;
                var data = buffer.AsSpan(0, length);
                var index = 0;
                while (true)
                {
                    var next = data[index..].IndexOf(SevenZipConstants.Signature);
                    if (next < 0 || index + next + HeaderSize > length)
                        break;

                    index += next;
                    if (bufferPosition + index - start > MaxOffset)
                        return -1;

                    if (IsSignatureHeader(data.Slice(index, HeaderSize)))
                        return bufferPosition + index;

                    index++;
                }

                // A header can start in the last bytes of the buffer
                var kept = Math.Min(length, HeaderSize - 1);
                if (read is 0 || bufferPosition + length - kept - start > MaxOffset)
                    return -1;

                data[^kept..].CopyTo(buffer);
                bufferPosition += length - kept;
                length = kept;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static bool IsSignatureHeader(ReadOnlySpan<byte> header)
    {
        return header[6] is 0
            && System.IO.Hashing.Crc32.HashToUInt32(header[12..]) == BinaryPrimitives.ReadUInt32LittleEndian(header[8..]);
    }
}
