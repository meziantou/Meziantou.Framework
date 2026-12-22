using Meziantou.Framework.Compression.Internals.IO;

namespace Meziantou.Framework.Compression.Internals.Zip;

/// <summary>
/// The decoded content of a zip entry. When the content ends, it runs the end action (which checks the authentication code
/// of an AES entry, and reads the data descriptor of a streamed entry, whose length and CRC-32 then replace the expected
/// ones), then checks the length and the CRC-32. It differs from <see cref="ChecksumVerifyingStream"/> by this action, which
/// a streamed entry needs to know what to check.
/// </summary>
internal sealed class ZipEntryStream : ReadOnlyStreamBase
{
    private readonly Stream _inner;
    private readonly bool _passwordMayBeWrong;
    private readonly bool _verifyEnd;
    private readonly ZipEntryEndAction? _onEnd;
    private readonly Func<bool>? _isValid;
    private readonly System.IO.Hashing.Crc32 _crc = new();
    private long _expectedLength;
    private uint? _expectedCrc;
    private long _length;
    private bool _completed;
    private bool _interrupted;

    /// <param name="inner">The decoded content.</param>
    /// <param name="expectedLength">The length of the content, or -1 to read it to its end.</param>
    /// <param name="expectedCrc">The CRC-32 of the content, or <see langword="null"/> when it is not checked.</param>
    /// <param name="passwordMayBeWrong">Whether a mismatch may come from a wrong password (ZipCrypto): it is then reported with an <see cref="ArchivePasswordException"/>.</param>
    /// <param name="verifyEnd">Whether the decoder marks the end of its data (deflate): when the content has its expected length, the decoder must end there too.</param>
    /// <param name="onEnd">The action run when the content ends; it may return the length and the CRC-32 to check instead of the expected ones.</param>
    /// <param name="isValid">A function that returns <see langword="false"/> when the stream can no longer be read (the forward-only reader moved to the next entry).</param>
    public ZipEntryStream(Stream inner, long expectedLength, uint? expectedCrc, bool passwordMayBeWrong, bool verifyEnd, ZipEntryEndAction? onEnd, Func<bool>? isValid)
    {
        _inner = inner;
        _expectedLength = expectedLength;
        _expectedCrc = expectedCrc;
        _passwordMayBeWrong = passwordMayBeWrong;
        _verifyEnd = verifyEnd;
        _onEnd = onEnd;
        _isValid = isValid;
    }

    protected override int ReadCore(Span<byte> buffer)
    {
        var length = GetReadLength(buffer.Length);
        if (length <= 0)
        {
            if (length < 0)
            {
                CompleteAsync(async: false, CancellationToken.None).AsTask().GetAwaiter().GetResult();
            }

            return 0;
        }

        buffer = buffer[..length];
        var read = _inner.Read(buffer);
        AddContent(buffer[..read]);
        if (read is 0 || _length == _expectedLength)
        {
            CompleteAsync(async: false, CancellationToken.None).AsTask().GetAwaiter().GetResult();
        }

        return read;
    }

    protected override async ValueTask<int> ReadAsyncCore(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        var length = GetReadLength(buffer.Length);
        if (length <= 0)
        {
            if (length < 0)
            {
                await CompleteAsync(async: true, cancellationToken).ConfigureAwait(false);
            }

            return 0;
        }

        buffer = buffer[..length];
        var read = await _inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        AddContent(buffer.Span[..read]);
        if (read is 0 || _length == _expectedLength)
        {
            // When the end cannot be read (a cancellation), the caller does not get the bytes read: the next reads must fail
            // instead of skipping them
            _interrupted = read > 0;
            await CompleteAsync(async: true, cancellationToken).ConfigureAwait(false);
            _interrupted = false;
        }

        return read;
    }

    /// <summary>Gets the number of bytes to read, 0 when there is nothing to do, or -1 when the content has its expected length and must be completed.</summary>
    private int GetReadLength(int bufferLength)
    {
        if (_isValid is not null && !_isValid())
            throw new InvalidOperationException("The reader moved past this entry: its content can no longer be read.");

        if (_interrupted)
            throw new IOException("The last read of the content of the zip entry was interrupted: open the entry again.");

        if (_completed)
            return 0;

        if (_expectedLength < 0)
            return bufferLength;

        var remaining = _expectedLength - _length;
        return remaining <= 0 ? -1 : (int)Math.Min(remaining, bufferLength);
    }

    private void AddContent(ReadOnlySpan<byte> content)
    {
        _crc.Append(content);
        _length += content.Length;
    }

    /// <summary>Runs the end action, and checks the length and the CRC-32 of the content.</summary>
    private async ValueTask CompleteAsync(bool async, CancellationToken cancellationToken)
    {
        if (_verifyEnd && _length == _expectedLength)
        {
            // The data must end with the content. Otherwise, whether the decoder reports an error in the data after the
            // content depends on how much input it has buffered, so that the readers would not fail alike.
            var extra = new byte[1];
            if ((async ? await _inner.ReadAsync(extra, cancellationToken).ConfigureAwait(false) : _inner.Read(extra)) > 0)
                throw Fail($"The content of the zip entry is longer than {_expectedLength} bytes.");
        }

        if (_onEnd is not null && await _onEnd(async, cancellationToken).ConfigureAwait(false) is { } end)
        {
            _expectedLength = end.Length;
            _expectedCrc = end.Crc;
        }

        _completed = true;
        if (_expectedLength >= 0 && _length != _expectedLength)
            throw Fail($"The content of the zip entry ends after {_length} bytes instead of {_expectedLength}.");

        if (_expectedCrc is { } expected && _crc.GetCurrentHashAsUInt32() != expected)
            throw Fail("The CRC-32 of the content of the zip entry does not match the CRC-32 of the archive.");
    }

    private Exception Fail(string message) => _passwordMayBeWrong ? new ArchivePasswordException(message + " The password may be wrong.") : new InvalidDataException(message);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _inner.Dispose();
        }

        base.Dispose(disposing);
    }
}
