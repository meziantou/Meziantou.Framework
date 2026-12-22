using Meziantou.Framework.Compression.Internals.IO;

namespace Meziantou.Framework.Compression.Internals.SevenZip;

/// <summary>
/// The content of a new entry: it computes the CRC and the length, and writes to the folder writer. Any failure makes the
/// folder writer unusable, because the encoders have received a part of the content.
/// </summary>
internal sealed class SevenZipEntryWriteStream : WriteOnlyStreamBase
{
    /// <summary>The number of bytes to encode between two asynchronous writes.</summary>
    private const int AsyncChunkSize = 1 << 18;

    private readonly SevenZipFolderWriter _writer;
    private readonly SevenZipFileItem _item;
    private readonly long? _expectedLength;
    private readonly System.IO.Hashing.Crc32 _crc = new();
    private Stream? _content;
    private long _length;
    private bool _disposed;

    /// <param name="writer">The writer of the folders.</param>
    /// <param name="item">The entry.</param>
    /// <param name="expectedLength">The length of the content when it is known, to choose the parameters of the encoder.</param>
    public SevenZipEntryWriteStream(SevenZipFolderWriter writer, SevenZipFileItem item, long? expectedLength)
    {
        _writer = writer;
        _item = item;
        _expectedLength = expectedLength;
    }

    /// <summary>Gets or sets an action called once the entry is complete.</summary>
    public Action? Completed { get; set; }

    /// <summary>Gets a value indicating whether the encoders have received some content.</summary>
    public bool HasContent => _content is not null;

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (buffer.IsEmpty)
            return;

        _writer.ThrowIfUnusable();
        try
        {
            WriteCore(buffer);
        }
        catch (Exception ex)
        {
            _writer.Fail(ex);
            throw;
        }
    }

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (buffer.IsEmpty)
            return;

        _writer.ThrowIfUnusable();
        try
        {
            while (!buffer.IsEmpty)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var count = Math.Min(buffer.Length, AsyncChunkSize);
                _writer.Output.IsDeferred = true;
                try
                {
                    WriteCore(buffer.Span[..count]);
                }
                finally
                {
                    _writer.Output.IsDeferred = false;
                }

                await _writer.Output.CopyPendingAsync(async: true, cancellationToken).ConfigureAwait(false);
                buffer = buffer[count..];
            }
        }
        catch (Exception ex)
        {
            _writer.Fail(ex);
            throw;
        }
    }

    private void WriteCore(ReadOnlySpan<byte> buffer)
    {
        _content ??= _writer.BeginContent(_item, _expectedLength);
        _content.Write(buffer);
        _crc.Append(buffer);
        _length += buffer.Length;
    }

    public override Task FlushAsync(CancellationToken cancellationToken)
    {
        return cancellationToken.IsCancellationRequested ? Task.FromCanceled(cancellationToken) : Task.CompletedTask;
    }

    /// <summary>Closes the stream without adding the entry to a folder. The encoders must not have received any content.</summary>
    public void Discard()
    {
        _disposed = true;
        Completed?.Invoke();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            var task = CompleteAsync(async: false);
            System.Diagnostics.Debug.Assert(task.IsCompleted);
            task.GetAwaiter().GetResult();
        }

        base.Dispose(disposing);
    }

    public override async ValueTask DisposeAsync()
    {
        if (!_disposed)
        {
            _disposed = true;
            await CompleteAsync(async: true).ConfigureAwait(false);
        }

        await base.DisposeAsync().ConfigureAwait(false);
    }

    private async Task CompleteAsync(bool async)
    {
        try
        {
            // The failure of a write is already reported by the write, and the archive reports it again when it is disposed
            if (_writer.IsUsable)
            {
                await _writer.EndEntryAsync(_item, _length, _crc.GetCurrentHashAsUInt32(), async).ConfigureAwait(false);
            }
        }
        finally
        {
            Completed?.Invoke();
        }
    }
}
