// The LZMA, LZMA2 and XZ codecs are ports of the LZMA SDK by Igor Pavlov and of xz-utils (liblzma), which are in the public domain.
using System.IO.Compression;
using Meziantou.Framework.Compression.Internals.Lzma;

namespace Meziantou.Framework.Compression;

/// <summary>
/// Compresses and decompresses the XZ format (.xz) of xz-utils, like <see cref="GZipStream"/> does for gzip.
/// </summary>
/// <remarks>
/// <para>
/// The decompression reads concatenated streams and their stream padding, every check (none, CRC32, CRC64 and SHA-256),
/// which it verifies, the blocks and the index, which it verifies too, and the LZMA2, delta and BCJ filters (x86, PowerPC,
/// IA-64, ARM, ARM-Thumb, SPARC, ARM64 and RISC-V). Corrupt data throws an <see cref="InvalidDataException"/>, a filter or
/// an option the decoder does not support throws a <see cref="NotSupportedException"/>. A check whose type is unknown is
/// ignored, unless <see cref="XzDecompressionOptions.ThrowOnUnsupportedCheck"/> is <see langword="true"/>.
/// </para>
/// <para>
/// <see cref="XzDecompressionOptions"/> limits the memory, decompresses the blocks on several threads, or makes the stream
/// seekable.
/// </para>
/// <para>
/// The compression writes LZMA2 blocks with the presets of xz, after the filters of <see cref="XzCompressionOptions.Filters"/>.
/// <see cref="Flush"/> ends the current LZMA2 chunk, so that the data written so far can be decompressed. It ends the current
/// block when <see cref="XzCompressionOptions.MaxDegreeOfParallelism"/> is not 1, or with a branch filter.
/// </para>
/// <para>
/// When a write to the base stream fails or is canceled, the compressed data is incomplete: the next writes throw an
/// <see cref="IOException"/>, and disposing the stream does not write the end of the data.
/// </para>
/// </remarks>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Compression.Tests/XzStreamTests.cs" ref:region="XzStream_RoundTrip" ref:dedent="true">
/// var data = "Hello, XZ! Hello, XZ! Hello, XZ!"u8.ToArray();
///
/// using var compressed = new MemoryStream();
/// using (var xz = new XzStream(compressed, new XzCompressionOptions { Preset = 9, Check = XzCheck.Sha256 }, leaveOpen: true))
/// {
///     xz.Write(data);
/// }
///
/// compressed.Position = 0;
/// using var decompress = new XzStream(compressed, CompressionMode.Decompress);
/// using var result = new MemoryStream();
/// decompress.CopyTo(result);
/// Assert.Equal(data, result.ToArray());
/// </code>
/// </example>
public sealed class XzStream : Stream
{
    private readonly CodecStreamCore _core;

    /// <summary>Initializes a new instance of the <see cref="XzStream"/> class that compresses with the default options, or decompresses.</summary>
    /// <param name="stream">The stream to write the compressed data to, or to read it from.</param>
    /// <param name="mode">Whether to compress or decompress.</param>
    /// <param name="leaveOpen"><see langword="true"/> to leave <paramref name="stream"/> open when the stream is disposed.</param>
    public XzStream(Stream stream, CompressionMode mode, bool leaveOpen = false)
    {
        _core = CodecStreamCore.Create(stream, mode, leaveOpen, input => CreateReader(stream, input, new XzDecompressionOptions()), output => CreateWriter(output, new XzCompressionOptions()));
    }

    /// <summary>Initializes a decompression stream whose decoder allocates at most <paramref name="maxMemoryUsage"/> bytes for its window (the archive readers).</summary>
    internal XzStream(Stream stream, bool leaveOpen, long maxMemoryUsage)
    {
        _core = CodecStreamCore.CreateDecompressor(stream, leaveOpen, input => new XzReader(input, maxMemoryUsage, maxDegreeOfParallelism: 1, throwOnUnsupportedCheck: false));
    }

    /// <summary>Initializes a new instance of the <see cref="XzStream"/> class that compresses at a compression level.</summary>
    /// <param name="stream">The stream to write the compressed data to.</param>
    /// <param name="compressionLevel">The compression level: <see cref="CompressionLevel.Optimal"/> is the preset 6, <see cref="CompressionLevel.Fastest"/> the preset 1, <see cref="CompressionLevel.NoCompression"/> the preset 0, and <see cref="CompressionLevel.SmallestSize"/> the preset 9.</param>
    /// <param name="leaveOpen"><see langword="true"/> to leave <paramref name="stream"/> open when the stream is disposed.</param>
    public XzStream(Stream stream, CompressionLevel compressionLevel, bool leaveOpen = false)
    {
        var options = new XzCompressionOptions { Preset = CodecStreamCore.GetPreset(compressionLevel) };
        _core = CodecStreamCore.CreateCompressor(stream, leaveOpen, output => CreateWriter(output, options));
    }

    /// <summary>Initializes a new instance of the <see cref="XzStream"/> class that compresses with options.</summary>
    /// <param name="stream">The stream to write the compressed data to.</param>
    /// <param name="options">The options of the compression.</param>
    /// <param name="leaveOpen"><see langword="true"/> to leave <paramref name="stream"/> open when the stream is disposed.</param>
    public XzStream(Stream stream, XzCompressionOptions options, bool leaveOpen = false)
    {
        ArgumentNullException.ThrowIfNull(options);
        _core = CodecStreamCore.CreateCompressor(stream, leaveOpen, output => CreateWriter(output, options));
    }

    /// <summary>Initializes a new instance of the <see cref="XzStream"/> class that decompresses with options.</summary>
    /// <param name="stream">The stream to read the compressed data from.</param>
    /// <param name="options">The options of the decompression.</param>
    /// <param name="leaveOpen"><see langword="true"/> to leave <paramref name="stream"/> open when the stream is disposed.</param>
    /// <exception cref="ArgumentException"><see cref="XzDecompressionOptions.EnableSeeking"/> is <see langword="true"/> and <paramref name="stream"/> is not seekable.</exception>
    public XzStream(Stream stream, XzDecompressionOptions options, bool leaveOpen = false)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.EnableSeeking && stream is { CanSeek: false })
            throw new ArgumentException("The stream must be seekable when seeking is enabled.", nameof(stream));

        _core = CodecStreamCore.CreateDecompressor(stream, leaveOpen, input => CreateReader(stream, input, options));
    }

    /// <summary>Gets the stream that contains the compressed data.</summary>
    public Stream BaseStream => _core.BaseStream;

    /// <inheritdoc />
    public override bool CanRead => _core.CanRead;

    /// <inheritdoc />
    public override bool CanWrite => _core.CanWrite;

    /// <inheritdoc />
    public override bool CanSeek => _core.CanSeek;

    /// <summary>Gets the size of the decompressed data, when <see cref="XzDecompressionOptions.EnableSeeking"/> is <see langword="true"/>.</summary>
    /// <exception cref="NotSupportedException">The stream is not seekable.</exception>
    /// <exception cref="InvalidDataException">The index of the XZ data is corrupt.</exception>
    public override long Length => _core.Length;

    /// <summary>Gets or sets the position in the decompressed data, when <see cref="XzDecompressionOptions.EnableSeeking"/> is <see langword="true"/>.</summary>
    /// <exception cref="NotSupportedException">The stream is not seekable.</exception>
    public override long Position
    {
        get => _core.Position;
        set => _core.Position = value;
    }

    private static Stream CreateReader(Stream stream, LzmaInputBuffer input, XzDecompressionOptions options)
    {
        if (options.EnableSeeking)
            return new XzSeekableReader(stream, input, options.MaxMemoryUsage, options.ThrowOnUnsupportedCheck);

        return new XzReader(input, options.MaxMemoryUsage, options.GetThreadCount(), options.ThrowOnUnsupportedCheck);
    }

    private static XzWriter CreateWriter(Stream output, XzCompressionOptions options) => new(output, options.CreateSettings(), options.GetCheckType(), options.BlockSize, options.MaxDegreeOfParallelism, options.Filters);

    /// <inheritdoc />
    public override int Read(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        return _core.Read(buffer.AsSpan(offset, count));
    }

    /// <inheritdoc />
    public override int Read(Span<byte> buffer) => _core.Read(buffer);

    /// <inheritdoc />
    public override int ReadByte()
    {
        Span<byte> value = stackalloc byte[1];
        return _core.Read(value) is 1 ? value[0] : -1;
    }

    /// <inheritdoc />
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        ValidateBufferArguments(buffer, offset, count);
        return _core.ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    /// <inheritdoc />
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => _core.ReadAsync(buffer, cancellationToken);

    /// <inheritdoc />
    public override void Write(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        _core.Write(buffer.AsSpan(offset, count));
    }

    /// <inheritdoc />
    public override void Write(ReadOnlySpan<byte> buffer) => _core.Write(buffer);

    /// <inheritdoc />
    public override void WriteByte(byte value) => _core.Write([value]);

    /// <inheritdoc />
    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        ValidateBufferArguments(buffer, offset, count);
        return _core.WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    /// <inheritdoc />
    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) => _core.WriteAsync(buffer, cancellationToken);

    /// <inheritdoc />
    public override void Flush() => _core.Flush();

    /// <inheritdoc />
    public override Task FlushAsync(CancellationToken cancellationToken) => _core.FlushAsync(cancellationToken);

    /// <summary>Sets the position in the decompressed data, when <see cref="XzDecompressionOptions.EnableSeeking"/> is <see langword="true"/>.</summary>
    /// <param name="offset">The offset from <paramref name="origin"/>.</param>
    /// <param name="origin">The start of the offset.</param>
    /// <returns>The new position.</returns>
    /// <exception cref="NotSupportedException">The stream is not seekable.</exception>
    public override long Seek(long offset, SeekOrigin origin) => _core.Seek(offset, origin);

    /// <inheritdoc />
    public override void SetLength(long value) => throw new NotSupportedException();

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _core.Dispose();
        }

        base.Dispose(disposing);
    }

    /// <inheritdoc />
    public override async ValueTask DisposeAsync()
    {
        await _core.DisposeAsync().ConfigureAwait(false);
        await base.DisposeAsync().ConfigureAwait(false);
    }
}
