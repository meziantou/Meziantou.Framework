using System.Diagnostics.CodeAnalysis;
using Meziantou.Framework.Compression.Internals.IO;
using Meziantou.Framework.Compression.Internals.Ppmd;

namespace Meziantou.Framework.Compression.Internals.SevenZip;

/// <summary>
/// The decoder of a folder and its position, kept between the entries of a solid folder so that reading the entries in
/// order decodes the folder once. It checks the CRC of the folder, when the archive stores one, at the end of the folder.
/// </summary>
internal sealed class SevenZipFolderCursor : IDisposable
{
    private const int SkipBufferSize = 80 * 1024;

    private readonly Stream _decoder;
    private readonly System.IO.Hashing.Crc32? _crc;
    private readonly CancellationToken _cancellationToken;
    private byte[]? _skipBuffer;

    /// <param name="source">The stream that contains the packed streams of the folder.</param>
    /// <param name="folder">The folder.</param>
    /// <param name="context">The password and the limits.</param>
    /// <param name="sourceLock">The lock to hold to use <paramref name="source"/>, or <see langword="null"/> when no other thread uses it.</param>
    /// <param name="memoryPool">The pool that keeps the memory of the PPMd model of the previous folder, or <see langword="null"/>.</param>
    /// <param name="maxDictionaryMemory">The memory that the dictionaries can use.</param>
    /// <param name="cancellationToken">The token that stops the synchronous reads.</param>
    public SevenZipFolderCursor(Stream source, SevenZipFolder folder, SevenZipDecoderContext context, Lock? sourceLock, PpmdMemoryPool? memoryPool, long maxDictionaryMemory, CancellationToken cancellationToken)
    {
        Source = source;
        Folder = folder;
        _cancellationToken = cancellationToken;

        // The CRC of a folder that has one file is the CRC of the file, which the stream of the entry checks
        _crc = folder.UnpackCrc is not null && folder.UnpackStreamCount is not 1 ? new() : null;
        _decoder = SevenZipFolderDecoder.Open(source, folder, context, sourceLock, memoryPool, maxDictionaryMemory);
    }

    public Stream Source { get; }

    public SevenZipFolder Folder { get; }

    public long Position { get; private set; }

    /// <summary>Gets or sets a value indicating whether a stream of an entry reads from the cursor.</summary>
    public bool InUse { get; set; }

    public int Read(Span<byte> buffer)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        var read = _decoder.Read(buffer);
        Advance(buffer[..read]);
        return read;
    }

    public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        var read = await _decoder.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        Advance(buffer.Span[..read]);
        return read;
    }

    private void Advance(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
            return;

        Position += data.Length;
        if (_crc is null)
            return;

        _crc.Append(data);
        if (Position == Folder.UnpackSize && _crc.GetCurrentHashAsUInt32() != Folder.UnpackCrc)
            throw new InvalidDataException("The CRC-32 of a folder of the 7z archive does not match.");
    }

    /// <summary>Decodes and discards the content up to <paramref name="position"/>.</summary>
    public void SkipTo(long position)
    {
        while (Position < position)
        {
            if (Read(GetSkipBuffer(position).Span) is 0)
                throw Truncated();
        }
    }

    /// <summary>Decodes and discards the content up to <paramref name="position"/>.</summary>
    public async ValueTask SkipToAsync(long position, CancellationToken cancellationToken)
    {
        while (Position < position)
        {
            if (await ReadAsync(GetSkipBuffer(position), cancellationToken).ConfigureAwait(false) is 0)
                throw Truncated();
        }
    }

    private Memory<byte> GetSkipBuffer(long position)
    {
        var remaining = position - Position;
        if (_skipBuffer is null || (_skipBuffer.Length < SkipBufferSize && _skipBuffer.Length < remaining))
        {
            _skipBuffer = new byte[(int)Math.Min(SkipBufferSize, remaining)];
        }

        return _skipBuffer.AsMemory(0, (int)Math.Min(_skipBuffer.Length, remaining));
    }

    private static InvalidDataException Truncated() => new("The content of a folder of the 7z archive is truncated.");

    public void Dispose() => _decoder.Dispose();
}
