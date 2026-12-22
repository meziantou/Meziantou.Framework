using System.Diagnostics.CodeAnalysis;
using Meziantou.Framework.Compression.Internals.IO;

namespace Meziantou.Framework.Compression.Internals.Ppmd;

/// <summary>The part of the PPMd decoders that does not depend on the variant: the length of the data, and the reads of the input.</summary>
internal abstract class PpmdDecoderStreamBase : ReadOnlyStreamBase
{
    // A valid stream never needs more bytes than the encoder wrote; a few zeros past the end tolerate a short flush
    private const int MaxExtraBytes = 4;

    /// <summary>
    /// More than the number of bytes that a symbol can read: at most an escape for each of the 64 orders, then the symbol, and
    /// at most 4 bytes for each of them.
    /// </summary>
    private const int MaxSymbolLength = 512;

    [SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "Disposed unless the stream stays open")]
    private readonly Stream _input;
    private readonly bool _leaveOpen;
    private PpmdStreamByteSource? _source;
    private long _remaining;
    private bool _initialized;
    private bool _finished;
    private bool _isReading;
    private bool _interrupted;
    private bool _disposed;

    /// <param name="input">The packed stream.</param>
    /// <param name="outputLength">The number of bytes to decode, or -1 to decode up to the end marker.</param>
    /// <param name="leaveOpen"><see langword="true"/> to leave <paramref name="input"/> open when the stream is disposed.</param>
    protected PpmdDecoderStreamBase(Stream input, long outputLength, bool leaveOpen)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentOutOfRangeException.ThrowIfLessThan(outputLength, -1);
        _input = input;
        _leaveOpen = leaveOpen;
        _remaining = outputLength;
        _finished = outputLength is 0;
    }

    /// <summary>Gets the number of bytes read after the end of the input.</summary>
    protected abstract int ExtraBytes { get; }

    /// <summary>Reads the start of the data, then creates the model.</summary>
    /// <returns><see langword="false"/> when the first bytes are not valid.</returns>
    protected abstract bool Initialize(PpmdByteSource source);

    /// <summary>Decodes symbols until <paramref name="buffer"/> is full, or until one of them is not a byte.</summary>
    /// <param name="buffer">The buffer to fill.</param>
    /// <param name="symbol">The last symbol: a byte, -1 for the end marker, or -2 for a data error.</param>
    /// <returns>The number of bytes decoded.</returns>
    protected abstract int DecodeSymbols(Span<byte> buffer, out int symbol);

    /// <summary>Returns the memory of the model.</summary>
    protected abstract void ReleaseModel();

    protected sealed override int ReadCore(Span<byte> buffer)
    {
        ThrowIfNotReadable();
        if (_finished || buffer.IsEmpty)
            return 0;

        InitializeModel();
        return Decode(Limit(buffer));
    }

    protected sealed override async ValueTask<int> ReadAsyncCore(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        ThrowIfNotReadable();
        if (_finished || buffer.IsEmpty)
            return 0;

        // A symbol cannot be decoded in two steps: the bytes it can need are buffered first, so that the decoder does not read the input
        var source = _source ??= new PpmdStreamByteSource(_input);
        var read = 0;
        while (read < buffer.Length && !_finished)
        {
            var count = buffer.Length - read;
            if (!source.IsEndOfStream)
            {
                count = Math.Min(count, source.Available / MaxSymbolLength);
                if (count is 0)
                {
                    if (read > 0)
                        break;

                    await FillAsync(source, cancellationToken).ConfigureAwait(false);
                    continue;
                }
            }

            // The start of the data is shorter than a symbol
            if (!_initialized)
            {
                InitializeModel();
                continue;
            }

            read += Decode(Limit(buffer.Span.Slice(read, count)));
        }

        return read;
    }

    private async ValueTask FillAsync(PpmdStreamByteSource source, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _isReading = true;
        try
        {
            await source.FillAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _isReading = false;
        }

        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    private void ThrowIfNotReadable()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_isReading)
            throw new InvalidOperationException("Another read of the stream is pending.");

        // The state of the model is undefined in the middle of a symbol
        if (_interrupted)
            throw new IOException("A previous read of the PPMd data failed: the next data cannot be decoded.");
    }

    private void InitializeModel()
    {
        if (_initialized)
            return;

        _interrupted = true;
        if (!Initialize(_source ??= new PpmdStreamByteSource(_input)))
            throw new InvalidDataException("The PPMd data is not valid.");

        _interrupted = false;
        _initialized = true;
    }

    private Span<byte> Limit(Span<byte> buffer) => _remaining >= 0 && buffer.Length > _remaining ? buffer[..(int)_remaining] : buffer;

    private int Decode(Span<byte> buffer)
    {
        _interrupted = true;
        var read = DecodeSymbols(buffer, out var symbol);
        _interrupted = false;
        if (symbol < 0)
        {
            // Without the end marker, the model stopped in the middle of a symbol: it cannot be continued
            if (symbol is not -1 || _remaining >= 0)
                throw new InvalidDataException(symbol is -1 ? "The PPMd data ends before the expected length." : "The PPMd data is corrupted.");

            _finished = true;
        }

        if (ExtraBytes > MaxExtraBytes)
            throw new InvalidDataException("Unexpected end of the PPMd data.");

        if (_remaining >= 0)
        {
            _remaining -= read;
            _finished = _remaining is 0;
        }

        return read;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            ReleaseModel();
            if (!_leaveOpen)
            {
                _input.Dispose();
            }
        }

        base.Dispose(disposing);
    }
}
