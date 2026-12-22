using System.Diagnostics.CodeAnalysis;
using Meziantou.Framework.Compression.Internals.IO;
using Meziantou.Framework.Compression.Internals.Lzma;

namespace Meziantou.Framework.Compression.Internals.SevenZip;

/// <summary>
/// The output of the 7z writer. The encoders only write synchronously: while <see cref="IsDeferred"/> is set, their output is
/// kept in memory until <see cref="CopyPendingAsync"/> writes it to the stream asynchronously. The first failure of the stream
/// is remembered: what it holds is then unknown, so nothing more is written to it.
/// </summary>
internal sealed class SevenZipOutputStream : WriteOnlyStreamBase
{
    [SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "The archive owns the stream")]
    private readonly Stream _stream;
    private readonly SegmentedBuffer _pending = new();
    private long _position;

    public SevenZipOutputStream(Stream stream)
    {
        _stream = stream;
        _position = stream.Position;
    }

    /// <summary>Gets the position in the stream after the bytes written so far, including the ones kept in memory.</summary>
    public override long Position
    {
        get => _position;
        set => throw new NotSupportedException();
    }

    /// <summary>Gets or sets a value indicating whether the bytes are kept in memory.</summary>
    public bool IsDeferred { get; set; }

    /// <summary>Gets the exception that made the output unusable, or <see langword="null"/>.</summary>
    public Exception? Failure { get; private set; }

    /// <summary>Rejects the next writes.</summary>
    public void Fail(Exception exception)
    {
        Failure ??= exception;
        _pending.Clear();
    }

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        ThrowIfFailed();
        if (IsDeferred)
        {
            _pending.Write(buffer);
        }
        else
        {
            CopyPending();
            try
            {
                _stream.Write(buffer);
            }
            catch (Exception ex)
            {
                Fail(ex);
                throw;
            }
        }

        _position += buffer.Length;
    }

    private void CopyPending()
    {
        if (_pending.Length is 0)
            return;

        try
        {
            _pending.WriteTo(_stream);
            _pending.Clear();
        }
        catch (Exception ex)
        {
            Fail(ex);
            throw;
        }
    }

    /// <summary>Writes the bytes kept in memory to the stream.</summary>
    public async ValueTask CopyPendingAsync(bool async, CancellationToken cancellationToken)
    {
        ThrowIfFailed();
        if (!async)
        {
            CopyPending();
            return;
        }

        try
        {
            for (var i = 0; i < _pending.SegmentCount; i++)
            {
                await _stream.WriteAsync(_pending.GetSegmentMemory(i), cancellationToken).ConfigureAwait(false);
            }

            _pending.Clear();
        }
        catch (Exception ex)
        {
            Fail(ex);
            throw;
        }
    }

    /// <summary>Overwrites bytes of the stream, then goes back to its end.</summary>
    public async ValueTask OverwriteAsync(long position, ReadOnlyMemory<byte> data, bool async)
    {
        await CopyPendingAsync(async, CancellationToken.None).ConfigureAwait(false);
        try
        {
            _stream.Position = position;
            if (async)
            {
                await _stream.WriteAsync(data).ConfigureAwait(false);
            }
            else
            {
                _stream.Write(data.Span);
            }

            _stream.Position = _position;
        }
        catch (Exception ex)
        {
            Fail(ex);
            throw;
        }
    }

    private void ThrowIfFailed()
    {
        if (Failure is not null)
            throw new IOException("The 7z archive cannot be written: a previous write failed.", Failure);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _pending.Dispose();
        }

        base.Dispose(disposing);
    }
}
