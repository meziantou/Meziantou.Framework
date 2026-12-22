using System.Diagnostics.CodeAnalysis;
using Meziantou.Framework.Compression.Internals.IO;

namespace Meziantou.Framework.Compression.Internals.Rar;

/// <summary>The compressed data of an entry of a seekable RAR archive: its parts in the volumes, read one after the other.</summary>
internal sealed class RarPartsStream : ReadOnlyStreamBase
{
    [SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "The archive owns the volumes")]
    private readonly IReadOnlyList<Stream> _volumes;
    private readonly RarEntryData _data;
    private int _nextPart;
    private BoundedReadStream? _current;

    public RarPartsStream(IReadOnlyList<Stream> volumes, RarEntryData data)
    {
        _volumes = volumes;
        _data = data;
    }

    protected override int ReadCore(Span<byte> buffer)
    {
        if (buffer.IsEmpty)
            return 0;

        while (_current is not null || MoveToNextPart())
        {
            var read = _current!.Read(buffer);
            if (read > 0)
                return read;

            CompletePart();
        }

        return 0;
    }

    protected override async ValueTask<int> ReadAsyncCore(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        if (buffer.IsEmpty)
            return 0;

        while (_current is not null || MoveToNextPart())
        {
            var read = await _current!.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read > 0)
                return read;

            CompletePart();
        }

        return 0;
    }

    private bool MoveToNextPart()
    {
        if (_nextPart >= _data.PartCount)
            return false;

        var part = _data.GetPart(_nextPart++);
        _current = new BoundedReadStream(_volumes[part.Volume], part.Offset, part.Length);
        return true;
    }

    private void CompletePart()
    {
        if (_current!.Remaining > 0)
            throw new InvalidDataException("The RAR archive is truncated.");

        _current.Dispose();
        _current = null;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _current?.Dispose();
        }

        base.Dispose(disposing);
    }
}
