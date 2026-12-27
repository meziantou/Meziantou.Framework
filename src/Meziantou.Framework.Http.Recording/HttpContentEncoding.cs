using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.Versioning;

namespace Meziantou.Framework.Http.Recording;

/// <summary>Decodes the bodies that have a <c>Content-Encoding</c> header.</summary>
internal static class HttpContentEncoding
{
    public const string HeaderName = "Content-Encoding";
    private const string ContentLengthHeaderName = "Content-Length";

    /// <summary>The largest body that is decoded. A few megabytes can decompress to more than what the memory or a JSON string can hold.</summary>
    private const int MaxDecodedLength = 100 * 1024 * 1024;

    /// <summary>The largest number of encodings that are decoded. A server applies one or two, and each one can decompress to <see cref="MaxDecodedLength"/>.</summary>
    private const int MaxEncodingCount = 5;

    /// <summary>Gets the encodings applied to a body, in the order the server applied them. <c>identity</c> is not an encoding.</summary>
    public static List<string> GetEncodings(Dictionary<string, string[]>? headers)
    {
        var result = new List<string>();
        if (headers is null)
            return result;

        foreach (var (name, values) in headers)
        {
            if (!string.Equals(name, HeaderName, StringComparison.OrdinalIgnoreCase) || values is null)
                continue;

            foreach (var value in values)
            {
                foreach (var encoding in (value ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (!string.Equals(encoding, "identity", StringComparison.OrdinalIgnoreCase))
                    {
                        result.Add(encoding);
                    }
                }
            }
        }

        return result;
    }

    /// <summary>Removes the headers that describe the encoded response body.</summary>
    public static void RemoveHeaders(HttpRecordingEntry entry)
    {
        entry.ResponseHeaders?.Remove(HeaderName);
        entry.ResponseHeaders?.Remove(ContentLengthHeaderName);
    }

    /// <summary>Copies the headers that describe the encoded response body.</summary>
    public static void CopyHeaders(HttpRecordingEntry source, HttpRecordingEntry destination)
    {
        foreach (var name in (ReadOnlySpan<string>)[HeaderName, ContentLengthHeaderName])
        {
            if (source.ResponseHeaders?.TryGetValue(name, out var values) is true)
            {
                destination.ResponseHeaders ??= new(StringComparer.OrdinalIgnoreCase);
                destination.ResponseHeaders[name] = values;
            }
        }
    }

    /// <summary>Decodes a body. Returns <see langword="false"/> when an encoding is not known, when the body is not encoded with it, when there are too many encodings, or when the decoded body is too large.</summary>
    public static bool TryDecode(byte[] body, List<string> encodings, [NotNullWhen(true)] out byte[]? decodedBody)
    {
        decodedBody = null;
        if (encodings.Count > MaxEncodingCount)
            return false;

        var current = body;
        for (var i = encodings.Count - 1; i >= 0; i--)
        {
            if (Decode(current, encodings[i]) is not { } decoded)
                return false;

            current = decoded;
        }

        decodedBody = current;
        return true;
    }

    /// <summary>
    /// Decodes a body, or returns <see langword="null"/> when it is not entirely made of valid data or is too large. The decompression streams
    /// do not report truncated or trailing data, so this checks it: replacing such a body with what they decode would lose data.
    /// </summary>
    private static byte[]? Decode(byte[] body, string encoding)
    {
        if (string.Equals(encoding, "gzip", StringComparison.OrdinalIgnoreCase) || string.Equals(encoding, "x-gzip", StringComparison.OrdinalIgnoreCase))
        {
            // The last 4 bytes are the length of the data
            return ReadToEnd(new GZipStream(new MemoryStream(body, writable: false), CompressionMode.Decompress)) is { } data && body.Length > 4 && BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(body.Length - 4)) == (uint)data.Length
                ? data
                : null;
        }

        // Some servers send raw deflate data, which has no checksum to tell whether it is complete. It is not decoded.
        if (string.Equals(encoding, "deflate", StringComparison.OrdinalIgnoreCase))
        {
            // The last 4 bytes are the checksum of the data
            return ReadToEnd(new ZLibStream(new MemoryStream(body, writable: false), CompressionMode.Decompress)) is { } data && body.Length > 4 && BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(body.Length - 4)) == ComputeAdler32(data)
                ? data
                : null;
        }

        if (string.Equals(encoding, "br", StringComparison.OrdinalIgnoreCase) && !OperatingSystem.IsBrowser())
            return DecodeBrotli(body);

#if NET11_0_OR_GREATER
        if (string.Equals(encoding, "zstd", StringComparison.OrdinalIgnoreCase) && !OperatingSystem.IsBrowser())
        {
            // The stream reports truncated data, and moves back to the start of the trailing data
            using var input = new MemoryStream(body, writable: false);
            using var stream = new ZstandardStream(input, CompressionMode.Decompress, leaveOpen: true);
            return ReadToEnd(stream) is { } data && body.Length > 0 && input.Position == input.Length
                ? data
                : null;
        }
#endif

        return null;
    }

    [UnsupportedOSPlatform("browser")]
    private static byte[]? DecodeBrotli(ReadOnlySpan<byte> body)
    {
        using var output = new MemoryStream();
        using var decoder = new BrotliDecoder();
        var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            while (true)
            {
                var status = decoder.Decompress(body, buffer, out var consumed, out var written);
                if (output.Length + written > MaxDecodedLength)
                    return null;

                output.Write(buffer, 0, written);
                body = body[consumed..];
                if (status is OperationStatus.Done)
                    return body.IsEmpty ? output.ToArray() : null;

                if (status is not OperationStatus.DestinationTooSmall)
                    return null;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>Reads and disposes a decompression stream. Returns <see langword="null"/> when the compressed data is not valid, or when it is too large once decompressed.</summary>
    private static byte[]? ReadToEnd(Stream stream)
    {
        using (stream)
        {
            using var output = new MemoryStream();
            var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
            try
            {
                while (stream.Read(buffer, 0, buffer.Length) is > 0 and var read)
                {
                    if (output.Length + read > MaxDecodedLength)
                        return null;

                    output.Write(buffer, 0, read);
                }

                return output.ToArray();
            }
            catch (InvalidDataException)
            {
                return null;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }
    }

    /// <summary>Computes the checksum of the zlib format (RFC 1950, section 8.2).</summary>
    private static uint ComputeAdler32(ReadOnlySpan<byte> data)
    {
        const uint Modulo = 65521;

        // The largest number of bytes whose sums cannot overflow
        const int BlockLength = 5552;

        uint a = 1;
        uint b = 0;
        while (!data.IsEmpty)
        {
            var block = data[..Math.Min(data.Length, BlockLength)];
            foreach (var value in block)
            {
                a += value;
                b += a;
            }

            a %= Modulo;
            b %= Modulo;
            data = data[block.Length..];
        }

        return (b << 16) | a;
    }
}
