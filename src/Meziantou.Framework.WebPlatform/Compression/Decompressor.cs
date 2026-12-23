using System.Buffers;
using System.IO.Compression;
using System.Runtime.Versioning;
using Meziantou.Framework.WebPlatform.Infra;
using Meziantou.Framework.WebPlatform.Scripting;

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

    private OutputHandler? _addChunk;
    private List<byte[]> _chunks = [];

    /// <summary>Whether the end of the compressed input has been reached.</summary>
    public abstract bool IsEnded { get; }

    /// <summary>Whether the end of the compressed input has been reached before the last chunk was fully consumed.</summary>
    public bool HasTrailingInput { get; protected set; }

    /// <summary>The maximum size of the chunks of the output.</summary>
    public const int OutputChunkSize = 65536;

    /// <summary>Receives a chunk of the output, which is only valid during the call.</summary>
    public delegate void OutputHandler(ReadOnlySpan<byte> output);

    /// <summary>
    /// Decompresses a chunk and gives the output available so far to <paramref name="onOutput"/>, as it is produced, in chunks of
    /// <see cref="OutputChunkSize"/> bytes at most: a few bytes can expand to gigabytes, so the callback must check the limits
    /// of the script. The decompressor cannot be used after an exception (of the callback, or for an invalid input). The input
    /// may be invalid after the output that was given.
    /// </summary>
    public abstract void Decompress(ReadOnlySpan<byte> input, OutputHandler onOutput);

    /// <summary>Decompresses a chunk and returns the output available so far (possibly empty), in chunks of <see cref="OutputChunkSize"/> bytes at most.</summary>
    public List<byte[]> Decompress(ReadOnlySpan<byte> input)
    {
        var chunks = _chunks = [];
        Decompress(input, _addChunk ??= output => _chunks.Add(output.ToArray()));
        return chunks;
    }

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
    private byte[]? _buffer;
    private bool _ended;
    private bool _disposed;

    public override bool IsEnded => _ended;

    public override void Decompress(ReadOnlySpan<byte> input, OutputHandler onOutput)
    {
        HasTrailingInput = false;
        if (_ended)
        {
            HasTrailingInput = !input.IsEmpty;
            return;
        }

        ObjectDisposedException.ThrowIf(_disposed, this);
        var buffer = _buffer ??= new byte[OutputChunkSize];
        var length = 0;
        while (true)
        {
            var status = _decoder.Decompress(input, buffer.AsSpan(length), out var consumed, out var written);
            length += written;
            input = input[consumed..];
            if (length == buffer.Length || (status != OperationStatus.DestinationTooSmall && length > 0))
            {
                onOutput(buffer.AsSpan(0, length));
                length = 0;
                RunningScript.InterruptCheck?.Invoke();
            }

            switch (status)
            {
                case OperationStatus.Done:
                    _ended = true;
                    HasTrailingInput = !input.IsEmpty;
                    Dispose();
                    return;

                case OperationStatus.NeedMoreData:
                    return;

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
            _buffer = null;
            _decoder.Dispose();
        }
    }
}
