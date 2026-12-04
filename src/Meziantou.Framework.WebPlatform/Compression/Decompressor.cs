using System.Buffers;
using System.IO.Compression;
using System.Runtime.Versioning;
using Meziantou.Framework.WebPlatform.Infra;

namespace Meziantou.Framework.WebPlatform.Compression;

/// <summary>
/// The decompression context of a <c>DecompressionStream</c> (https://compression.spec.whatwg.org/#decompressionstream).
/// The input is decoded as it is received; an invalid input throws an <see cref="InvalidDataException"/>.
/// </summary>
internal abstract class Decompressor : IDisposable
{
    public static Decompressor Create(CompressionFormat format)
    {
        if (format is CompressionFormat.Brotli)
        {
            if (OperatingSystem.IsBrowser())
                throw BrowserPlatform.NotSupported("Brotli");

            return new BrotliDecompressor();
        }

        return format switch
        {
            CompressionFormat.Deflate => new Inflater(InflaterWrapper.ZLib),
            CompressionFormat.DeflateRaw => new Inflater(InflaterWrapper.None),
            CompressionFormat.Gzip => new Inflater(InflaterWrapper.Gzip),
            _ => throw new ArgumentOutOfRangeException(nameof(format)),
        };
    }

    /// <summary>Whether the end of the compressed input has been reached.</summary>
    public abstract bool IsEnded { get; }

    /// <summary>Whether the end of the compressed input has been reached before the last chunk was fully consumed.</summary>
    public bool HasTrailingInput { get; protected set; }

    /// <summary>The maximum size of the chunks of the output.</summary>
    public const int OutputChunkSize = 65536;

    /// <summary>
    /// Decompresses a chunk and returns the output available so far (possibly empty), in chunks of
    /// <see cref="OutputChunkSize"/> bytes at most: the size of the output is not limited by the maximum length of an array.
    /// </summary>
    public abstract List<byte[]> Decompress(ReadOnlySpan<byte> input);

    /// <summary>Decompresses an empty input with the finish flag: throws when the end of the compressed input has not been reached.</summary>
    public List<byte[]> Finish()
    {
        if (!IsEnded)
            throw new InvalidDataException("The compressed data is truncated");

        return [];
    }

    /// <summary>Releases the native state of the decoder.</summary>
    public abstract void Dispose();
}

/// <summary>A Brotli decoder (RFC 7932), using the decoder of the base class library.</summary>
[UnsupportedOSPlatform("browser")]
internal sealed class BrotliDecompressor : Decompressor
{
    private BrotliDecoder _decoder;
    private bool _ended;
    private bool _disposed;

    public override bool IsEnded => _ended;

    public override List<byte[]> Decompress(ReadOnlySpan<byte> input)
    {
        HasTrailingInput = false;
        if (_ended)
        {
            HasTrailingInput = !input.IsEmpty;
            return [];
        }

        ObjectDisposedException.ThrowIf(_disposed, this);
        var chunks = new List<byte[]>();
        var buffer = new byte[OutputChunkSize];
        var length = 0;
        while (true)
        {
            var status = _decoder.Decompress(input, buffer.AsSpan(length), out var consumed, out var written);
            length += written;
            input = input[consumed..];
            if (length == buffer.Length || (status != OperationStatus.DestinationTooSmall && length > 0))
            {
                // The output is returned in chunks, so that its size is not limited by the maximum length of an array
                chunks.Add(buffer.AsSpan(0, length).ToArray());
                length = 0;
            }

            switch (status)
            {
                case OperationStatus.Done:
                    _ended = true;
                    HasTrailingInput = !input.IsEmpty;
                    Dispose();
                    return chunks;

                case OperationStatus.NeedMoreData:
                    return chunks;

                case OperationStatus.DestinationTooSmall:
                    continue;

                default:
                    Dispose();
                    throw new InvalidDataException("The Brotli compressed data is invalid");
            }
        }
    }

    public override void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;
            _decoder.Dispose();
        }
    }
}
