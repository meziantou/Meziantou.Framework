using System.IO.Compression;
using Meziantou.Framework.Compression.Internals.IO;

namespace Meziantou.Framework.Compression.Internals.Lzma;

/// <summary>
/// The implementation shared by <see cref="XzStream"/>, <see cref="LzmaStream"/> and <see cref="LZipStream"/>: a
/// decompression stream reads from a decoder over the base stream, a compression stream writes to an encoder whose output
/// is copied to the base stream after each part of a write.
/// </summary>
internal sealed class CodecStreamCore
{
    private readonly bool _leaveOpen;
    private readonly LzmaInputBuffer? _input;
    private readonly Stream? _decoder;
    private readonly PendingWriteStream? _output;
    private readonly CodecEncoderStream? _encoder;

    /// <summary>The error that interrupted a write: a part of the data is missing in the base stream, so the compressed data cannot be completed.</summary>
    private Exception? _writeError;
    private int _readState;
    private bool _disposed;

    private CodecStreamCore(Stream stream, bool leaveOpen, LzmaInputBuffer? input, Stream? decoder, PendingWriteStream? output, CodecEncoderStream? encoder)
    {
        BaseStream = stream;
        _leaveOpen = leaveOpen;
        _input = input;
        _decoder = decoder;
        _output = output;
        _encoder = encoder;
    }

    public Stream BaseStream { get; }

    public bool CanRead => !_disposed && _decoder is not null;

    public bool CanWrite => !_disposed && _encoder is not null;

    public bool CanSeek => !_disposed && _decoder is { CanSeek: true };

    public long Length => GetSeekableDecoder().Length;

    public long Position
    {
        get => GetSeekableDecoder().Position;
        set => GetSeekableDecoder().Position = value;
    }

    public long Seek(long offset, SeekOrigin origin) => GetSeekableDecoder().Seek(offset, origin);

    public static CodecStreamCore CreateDecompressor(Stream stream, bool leaveOpen, Func<LzmaInputBuffer, Stream> createDecoder)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanRead)
            throw new ArgumentException("The stream must be readable.", nameof(stream));

        var input = new LzmaInputBuffer(stream, leaveOpen: true);
        return new CodecStreamCore(stream, leaveOpen, input, createDecoder(input), output: null, encoder: null);
    }

    public static CodecStreamCore CreateCompressor(Stream stream, bool leaveOpen, Func<Stream, CodecEncoderStream> createEncoder)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanWrite)
            throw new ArgumentException("The stream must be writable.", nameof(stream));

        // The header of the format is copied to the base stream with the first write, so that it can be written asynchronously
        var output = new PendingWriteStream();
        return new CodecStreamCore(stream, leaveOpen, input: null, decoder: null, output, createEncoder(output));
    }

    public static CodecStreamCore Create(Stream stream, CompressionMode mode, bool leaveOpen, Func<LzmaInputBuffer, Stream> createDecoder, Func<Stream, CodecEncoderStream> createEncoder)
    {
        return mode switch
        {
            CompressionMode.Decompress => CreateDecompressor(stream, leaveOpen, createDecoder),
            CompressionMode.Compress => CreateCompressor(stream, leaveOpen, createEncoder),
            _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "The compression mode is not supported."),
        };
    }

    /// <summary>Gets the preset of a <see cref="CompressionLevel"/>.</summary>
    public static int GetPreset(CompressionLevel compressionLevel)
    {
        return compressionLevel switch
        {
            CompressionLevel.Optimal => 6,
            CompressionLevel.Fastest => 1,
            CompressionLevel.NoCompression => 0,
            CompressionLevel.SmallestSize => 9,
            _ => throw new ArgumentOutOfRangeException(nameof(compressionLevel), compressionLevel, "The compression level is not supported."),
        };
    }

    public int Read(Span<byte> buffer)
    {
        var decoder = EnsureDecoder();
        if (Volatile.Read(ref _readState) != ReadState.Idle)
            throw PendingRead();

        return decoder.Read(buffer);
    }

    public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        var decoder = EnsureDecoder();
        if (Interlocked.CompareExchange(ref _readState, ReadState.Reading, ReadState.Idle) != ReadState.Idle)
            throw PendingRead();

        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return await decoder.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (Interlocked.CompareExchange(ref _readState, ReadState.Idle, ReadState.Reading) == ReadState.Disposed)
            {
                decoder.Dispose();
                _input!.Dispose();
            }
        }
    }

    public void Write(ReadOnlySpan<byte> buffer)
    {
        var encoder = EnsureEncoder();
        try
        {
            while (encoder.EncodePart(buffer, out var consumed))
            {
                buffer = buffer[consumed..];
                _output!.CopyPendingTo(BaseStream);
            }
        }
        catch (Exception ex)
        {
            _writeError = ex;
            throw;
        }
    }

    public async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken)
    {
        var encoder = EnsureEncoder();
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            while (encoder.EncodePart(buffer.Span, out var consumed))
            {
                buffer = buffer[consumed..];
                cancellationToken.ThrowIfCancellationRequested();
                await _output!.CopyPendingToAsync(BaseStream, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _writeError = ex;
            throw;
        }
    }

    public void Flush()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_encoder is not null)
        {
            ThrowIfWriteFailed();
            try
            {
                while (_encoder.FlushPart())
                {
                    _output!.CopyPendingTo(BaseStream);
                }

                _encoder.Flush();
                _output!.CopyPendingTo(BaseStream);
            }
            catch (Exception ex)
            {
                _writeError = ex;
                throw;
            }

            BaseStream.Flush();
        }
    }

    public async Task FlushAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_encoder is not null)
        {
            ThrowIfWriteFailed();
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                while (_encoder.FlushPart())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await _output!.CopyPendingToAsync(BaseStream, cancellationToken).ConfigureAwait(false);
                }

                _encoder.Flush();
                await _output!.CopyPendingToAsync(BaseStream, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _writeError = ex;
                throw;
            }

            await BaseStream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        try
        {
            if (_encoder is not null && _writeError is null)
            {
                while (_encoder.FlushPart())
                {
                    _output!.CopyPendingTo(BaseStream);
                }

                _encoder.Dispose();
                _output!.CopyPendingTo(BaseStream);
                BaseStream.Flush();
            }
        }
        finally
        {
            _encoder?.Abort();
            DisposeDecoder();
            if (!_leaveOpen)
            {
                BaseStream.Dispose();
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;

        _disposed = true;
        try
        {
            if (_encoder is not null && _writeError is null)
            {
                while (_encoder.FlushPart())
                {
                    await _output!.CopyPendingToAsync(BaseStream, CancellationToken.None).ConfigureAwait(false);
                }

                _encoder.Dispose();
                await _output!.CopyPendingToAsync(BaseStream, CancellationToken.None).ConfigureAwait(false);
                await BaseStream.FlushAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            _encoder?.Abort();
            DisposeDecoder();
            if (!_leaveOpen)
            {
                await BaseStream.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Disposes the decoder, whose buffers return to the shared pool. A pending asynchronous read still uses them: it fails
    /// when the base stream completes, and disposes the decoder itself.
    /// </summary>
    private void DisposeDecoder()
    {
        if (_decoder is null)
            return;

        if (Interlocked.CompareExchange(ref _readState, ReadState.Disposed, ReadState.Reading) == ReadState.Reading)
        {
            _input!.Abort();
            return;
        }

        _decoder.Dispose();
        _input!.Dispose();
    }

    private static InvalidOperationException PendingRead() => new("Another read of the stream is pending.");

    private Stream GetSeekableDecoder()
    {
        if (_decoder is not { CanSeek: true })
            throw new NotSupportedException("The stream does not support seeking.");

        return EnsureDecoder();
    }

    private Stream EnsureDecoder()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _decoder ?? throw new NotSupportedException("The stream is a compression stream: it does not support reading.");
    }

    private CodecEncoderStream EnsureEncoder()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_encoder is null)
            throw new NotSupportedException("The stream is a decompression stream: it does not support writing.");

        ThrowIfWriteFailed();
        return _encoder;
    }

    private void ThrowIfWriteFailed()
    {
        if (_writeError is not null)
            throw new IOException("The compressed data is incomplete, because a previous write failed or was canceled.", _writeError);
    }

    /// <summary>The values of <see cref="_readState"/>.</summary>
    private static class ReadState
    {
        public const int Idle = 0;

        /// <summary>An asynchronous read uses the decoder.</summary>
        public const int Reading = 1;

        /// <summary>The stream was disposed during an asynchronous read.</summary>
        public const int Disposed = 2;
    }
}
