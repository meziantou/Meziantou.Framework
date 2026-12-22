using System.Diagnostics.CodeAnalysis;
using System.IO.Compression;
using Meziantou.Framework.Compression.Internals.BZip2;
using Meziantou.Framework.Compression.Internals.IO;

namespace Meziantou.Framework.Compression;

/// <summary>
/// Compresses or decompresses bzip2 data (.bz2), as <see cref="GZipStream"/> does for gzip. The decompression reads the
/// concatenated streams of pbzip2 and lbzip2 and the randomized blocks of old versions of bzip2, checks the CRC of each
/// block and of each stream, and throws an <see cref="InvalidDataException"/> for invalid data. The compression produces
/// the data of <c>bzip2</c>, which ends when the stream is disposed.
/// </summary>
/// <remarks>
/// <para>
/// As <c>bzip2</c>, the decompression ignores the data after the last stream, such as padding, but it throws an
/// <see cref="InvalidDataException"/> when they are another stream that is truncated, or whose header is damaged. A read returns
/// the data that are already decompressed, without waiting for more data.
/// </para>
/// <para>
/// When a write fails or is canceled, the compressed data miss a part of the input: the next writes throw an
/// <see cref="IOException"/>, and disposing the stream does not write the end of the data, so that they do not look valid.
/// </para>
/// </remarks>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Compression.Tests/BZip2StreamTests.cs" ref:region="BZip2Stream_RoundTrip" ref:dedent="true">
/// var data = "Hello, bzip2! Hello, bzip2!"u8.ToArray();
///
/// using var compressed = new MemoryStream();
/// using (var bzip2 = new BZip2Stream(compressed, new BZip2CompressionOptions { BlockSize = 9 }, leaveOpen: true))
/// {
///     bzip2.Write(data);
/// }
///
/// compressed.Position = 0;
/// using var decompress = new BZip2Stream(compressed, CompressionMode.Decompress);
/// using var result = new MemoryStream();
/// decompress.CopyTo(result);
/// Assert.Equal(data, result.ToArray());
/// </code>
/// </example>
public sealed class BZip2Stream : Stream
{
    // The data of a write are compressed in slices, so that the compressed data of a large write are not all in memory
    private const int WriteSliceLength = 1 << 18;

    [SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "Disposed unless the stream stays open")]
    private readonly Stream _stream;
    private readonly bool _leaveOpen;
    private readonly BZip2DecoderStream? _decoder;
    private readonly BZip2EncoderStream? _encoder;
    private readonly PendingWriteStream? _output;
    private Exception? _writeFailure;
    private bool _disposed;

    /// <summary>Initializes a new instance of the <see cref="BZip2Stream"/> class to compress or decompress a stream.</summary>
    /// <param name="stream">The stream to read the compressed data from, or to write them to.</param>
    /// <param name="mode">Whether to compress (with the blocks of 900 kB of <c>bzip2 -9</c>) or to decompress.</param>
    /// <param name="leaveOpen">Whether <paramref name="stream"/> stays open when this stream is disposed.</param>
    public BZip2Stream(Stream stream, CompressionMode mode, bool leaveOpen = false)
    {
        ArgumentNullException.ThrowIfNull(stream);

        _stream = stream;
        _leaveOpen = leaveOpen;
        switch (mode)
        {
            case CompressionMode.Decompress:
                if (!stream.CanRead)
                    throw new ArgumentException("The stream is not readable.", nameof(stream));

                _decoder = new BZip2DecoderStream(stream, leaveOpen: true);
                break;

            case CompressionMode.Compress:
                if (!stream.CanWrite)
                    throw new ArgumentException("The stream is not writable.", nameof(stream));

                _output = new PendingWriteStream();
                _encoder = new BZip2EncoderStream(_output, 9, leaveOpen: true);
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(mode));
        }
    }

    /// <summary>Initializes a new instance of the <see cref="BZip2Stream"/> class to compress a stream at a compression level.</summary>
    /// <param name="stream">The stream to write the compressed data to.</param>
    /// <param name="compressionLevel">
    /// The compression level: <see cref="CompressionLevel.Fastest"/> and <see cref="CompressionLevel.NoCompression"/> use blocks of
    /// 100 kB, the other levels use blocks of 900 kB. The data are always compressed.
    /// </param>
    /// <param name="leaveOpen">Whether <paramref name="stream"/> stays open when this stream is disposed.</param>
    public BZip2Stream(Stream stream, CompressionLevel compressionLevel, bool leaveOpen = false)
        : this(stream, new BZip2CompressionOptions { BlockSize = GetBlockSize(compressionLevel) }, leaveOpen)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="BZip2Stream"/> class to compress a stream with options.</summary>
    /// <param name="stream">The stream to write the compressed data to.</param>
    /// <param name="options">The options of the compression.</param>
    /// <param name="leaveOpen">Whether <paramref name="stream"/> stays open when this stream is disposed.</param>
    public BZip2Stream(Stream stream, BZip2CompressionOptions options, bool leaveOpen = false)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(options);
        if (!stream.CanWrite)
            throw new ArgumentException("The stream is not writable.", nameof(stream));

        _stream = stream;
        _leaveOpen = leaveOpen;
        _output = new PendingWriteStream();
        _encoder = new BZip2EncoderStream(_output, options.BlockSize, leaveOpen: true, maxDegreeOfParallelism: options.MaxDegreeOfParallelism);
    }

    /// <summary>Gets the maximum number of threads that compress the data, or 0 when the stream decompresses.</summary>
    internal int MaxCompressionThreads => _encoder?.MaxThreads ?? 0;

    /// <summary>Gets the size of the blocks of a compression level, in hundreds of kB.</summary>
    internal static int GetBlockSize(CompressionLevel compressionLevel) => compressionLevel is CompressionLevel.Fastest or CompressionLevel.NoCompression ? 1 : 9;

    /// <summary>Gets the stream the compressed data are read from or written to.</summary>
    public Stream BaseStream => _stream;

    /// <inheritdoc />
    public override bool CanRead => !_disposed && _decoder is not null;

    /// <inheritdoc />
    public override bool CanWrite => !_disposed && _encoder is not null;

    /// <inheritdoc />
    public override bool CanSeek => false;

    /// <inheritdoc />
    public override long Length => throw new NotSupportedException();

    /// <inheritdoc />
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    /// <inheritdoc />
    public override int Read(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        return Read(buffer.AsSpan(offset, count));
    }

    /// <inheritdoc />
    public override int Read(Span<byte> buffer) => EnsureDecoder().Read(buffer);

    /// <inheritdoc />
    public override int ReadByte() => EnsureDecoder().ReadByte();

    /// <inheritdoc />
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        ValidateBufferArguments(buffer, offset, count);
        return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    /// <inheritdoc />
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => EnsureDecoder().ReadAsync(buffer, cancellationToken);

    /// <inheritdoc />
    public override void Write(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        Write(buffer.AsSpan(offset, count));
    }

    /// <inheritdoc />
    public override void Write(ReadOnlySpan<byte> buffer)
    {
        var encoder = EnsureEncoder();
        try
        {
            while (!buffer.IsEmpty)
            {
                var length = Math.Min(buffer.Length, WriteSliceLength);
                encoder.Write(buffer[..length]);
                _output!.CopyPendingTo(_stream);
                buffer = buffer[length..];
            }
        }
        catch (Exception ex)
        {
            _writeFailure = ex;
            throw;
        }
    }

    /// <inheritdoc />
    public override void WriteByte(byte value) => Write([value]);

    /// <inheritdoc />
    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        ValidateBufferArguments(buffer, offset, count);
        return WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    /// <inheritdoc />
    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var encoder = EnsureEncoder();
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            while (!buffer.IsEmpty)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var length = Math.Min(buffer.Length, WriteSliceLength);
                encoder.Write(buffer.Span[..length]);
                await _output!.CopyPendingToAsync(_stream, cancellationToken).ConfigureAwait(false);
                buffer = buffer[length..];
            }
        }
        catch (Exception ex)
        {
            _writeFailure = ex;
            throw;
        }
    }

    /// <summary>
    /// Writes the blocks that are full to the base stream, and flushes it. The other data are written when their block is full,
    /// or when the stream is disposed: flushing the stream does not change the compressed data.
    /// </summary>
    public override void Flush()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_encoder is null)
            return;

        var encoder = EnsureEncoder();
        try
        {
            encoder.Flush();
            _output!.CopyPendingTo(_stream);
        }
        catch (Exception ex)
        {
            _writeFailure = ex;
            throw;
        }

        _stream.Flush();
    }

    /// <inheritdoc cref="Flush" />
    /// <param name="cancellationToken">The token to cancel the operation.</param>
    public override async Task FlushAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (_encoder is null)
            return;

        var encoder = EnsureEncoder();
        try
        {
            encoder.Flush();
            await _output!.CopyPendingToAsync(_stream, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _writeFailure = ex;
            throw;
        }

        await _stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    /// <inheritdoc />
    public override void SetLength(long value) => throw new NotSupportedException();

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            try
            {
                // The encoder writes the end of the data to the pending output
                _decoder?.Dispose();
                _encoder?.Dispose();
                if (_encoder is not null && _writeFailure is null)
                {
                    _output!.CopyPendingTo(_stream);
                    _stream.Flush();
                }
            }
            finally
            {
                _output?.Dispose();
                if (!_leaveOpen)
                {
                    _stream.Dispose();
                }
            }
        }

        base.Dispose(disposing);
    }

    /// <inheritdoc />
    public override async ValueTask DisposeAsync()
    {
        if (!_disposed)
        {
            _disposed = true;
            try
            {
                _decoder?.Dispose();
                _encoder?.Dispose();
                if (_encoder is not null && _writeFailure is null)
                {
                    await _output!.CopyPendingToAsync(_stream, CancellationToken.None).ConfigureAwait(false);
                    await _stream.FlushAsync(CancellationToken.None).ConfigureAwait(false);
                }
            }
            finally
            {
                _output?.Dispose();
                if (!_leaveOpen)
                {
                    await _stream.DisposeAsync().ConfigureAwait(false);
                }
            }
        }

        await base.DisposeAsync().ConfigureAwait(false);
    }

    private BZip2DecoderStream EnsureDecoder()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _decoder ?? throw new NotSupportedException("The stream compresses data: it cannot be read.");
    }

    private BZip2EncoderStream EnsureEncoder()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_encoder is null)
            throw new NotSupportedException("The stream decompresses data: it cannot be written.");

        if (_writeFailure is not null)
            throw new IOException("A previous write to the stream failed: the compressed data are incomplete.", _writeFailure);

        return _encoder;
    }
}
