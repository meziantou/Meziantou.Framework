using System.Diagnostics.CodeAnalysis;
using Meziantou.Framework.Compression.Internals.IO;

namespace Meziantou.Framework.Compression.Internals.SevenZip;

/// <summary>The content of an entry: a window of the output of a folder.</summary>
internal sealed class SevenZipEntryReadStream : ReadOnlyStreamBase
{
    [SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "Disposed only when owned")]
    private readonly SevenZipFolderCursor _cursor;
    private readonly bool _ownsCursor;
    private readonly bool _encrypted;
    private long _remaining;
    private bool _disposed;

    public SevenZipEntryReadStream(SevenZipFolderCursor cursor, long length, bool ownsCursor, bool encrypted)
    {
        _cursor = cursor;
        _remaining = length;
        _ownsCursor = ownsCursor;
        _encrypted = encrypted;
    }

    protected override int ReadCore(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_remaining <= 0 || buffer.IsEmpty)
            return 0;

        try
        {
            var read = _cursor.Read(buffer[..(int)Math.Min(buffer.Length, _remaining)]);
            _remaining -= read;
            return read;
        }
        catch (InvalidDataException ex) when (_encrypted)
        {
            throw CreateInvalidContentException(ex);
        }
    }

    protected override async ValueTask<int> ReadAsyncCore(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_remaining <= 0 || buffer.IsEmpty)
            return 0;

        try
        {
            var read = await _cursor.ReadAsync(buffer[..(int)Math.Min(buffer.Length, _remaining)], cancellationToken).ConfigureAwait(false);
            _remaining -= read;
            return read;
        }
        catch (InvalidDataException ex) when (_encrypted)
        {
            throw CreateInvalidContentException(ex);
        }
    }

    /// <summary>Creates the exception of an encrypted content that cannot be decoded: a wrong password gives random data.</summary>
    public static ArchivePasswordException CreateInvalidContentException(InvalidDataException innerException)
        => new("The content of the encrypted entry is invalid. The password may be wrong.", innerException);

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            if (_ownsCursor)
            {
                _cursor.Dispose();
            }
            else
            {
                _cursor.InUse = false;
            }
        }

        base.Dispose(disposing);
    }
}
