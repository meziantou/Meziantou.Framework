using Meziantou.Framework.Compression.Internals.IO;

namespace Meziantou.Framework.Compression.Internals.Rar;

/// <summary>
/// Reads the content of a RAR entry and checks, at its end, its length and its CRC-32 or BLAKE2sp hash (converted with
/// the hash key when RAR5 makes them depend on the encryption key). A mismatch throws an <see cref="InvalidDataException"/>,
/// or an <see cref="ArchivePasswordException"/> for an encrypted entry, where a wrong password produces garbage.
/// </summary>
internal sealed class RarVerifyingStream : ReadOnlyStreamBase
{
    private readonly Stream _inner;
    private readonly long _expectedLength;
    private readonly Func<(uint? Crc, byte[]? Blake2, bool UseMac)> _expectedHashes;
    private readonly byte[]? _hashKey;
    private readonly bool _passwordUnchecked;
    private readonly string _name;
    private readonly System.IO.Hashing.Crc32 _crc = new();
    private readonly Blake2sp? _blake2;
    private long _length;
    private bool _checked;
    private bool _disposed;

    /// <param name="inner">The decoded content, disposed with the stream.</param>
    /// <param name="name">The name of the entry.</param>
    /// <param name="expectedLength">The length of the content, or -1 when it is unknown.</param>
    /// <param name="expectedHashes">Returns the CRC-32 and the hash of the archive, and whether they are converted with <paramref name="hashKey"/>, read when the content ends (the last part of an entry split between volumes has them).</param>
    /// <param name="computeBlake2">Whether the archive stores a BLAKE2sp hash.</param>
    /// <param name="hashKey">The key that converts the CRC and the hash, or <see langword="null"/> when they are never converted.</param>
    /// <param name="passwordUnchecked">Whether the content, or the content it depends on in a solid archive, is decrypted with a password that the archive cannot check: corrupted data are then reported as a password error.</param>
    public RarVerifyingStream(Stream inner, string name, long expectedLength, Func<(uint? Crc, byte[]? Blake2, bool UseMac)> expectedHashes, bool computeBlake2, byte[]? hashKey, bool passwordUnchecked)
    {
        _inner = inner;
        _name = name;
        _expectedLength = expectedLength;
        _expectedHashes = expectedHashes;
        _hashKey = hashKey;
        _passwordUnchecked = passwordUnchecked;
        _blake2 = computeBlake2 ? new Blake2sp() : null;
    }

    public override bool CanSeek => false;

    public override long Length => _expectedLength >= 0 ? _expectedLength : throw new NotSupportedException();

    protected override int ReadCore(Span<byte> buffer)
    {
        buffer = buffer[..GetReadLength(buffer.Length)];
        if (buffer.IsEmpty)
            return 0;

        int read;
        try
        {
            read = _inner.Read(buffer);
        }
        catch (InvalidDataException ex) when (_passwordUnchecked)
        {
            throw CreateCorruptedException(ex);
        }

        Append(buffer[..read]);
        return read;
    }

    protected override async ValueTask<int> ReadAsyncCore(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        buffer = buffer[..GetReadLength(buffer.Length)];
        if (buffer.IsEmpty)
            return 0;

        int read;
        try
        {
            read = await _inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidDataException ex) when (_passwordUnchecked)
        {
            throw CreateCorruptedException(ex);
        }

        Append(buffer.Span[..read]);
        return read;
    }

    /// <summary>Gets the number of bytes to read: 0 at the end of the content, which is checked.</summary>
    private int GetReadLength(int length)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_expectedLength < 0)
            return length;

        var remaining = _expectedLength - _length;
        if (remaining is 0)
        {
            Check();
        }

        return (int)Math.Min(length, remaining);
    }

    private void Append(ReadOnlySpan<byte> data)
    {
        _crc.Append(data);
        _blake2?.Append(data);
        _length += data.Length;
        if (data.IsEmpty || _length == _expectedLength)
        {
            Check();
        }
    }

    private ArchivePasswordException CreateCorruptedException(InvalidDataException ex) => new($"The content of the entry '{_name}' is corrupted. The password may be wrong.", ex);

    private void Check()
    {
        if (_checked)
            return;

        _checked = true;
        if (_expectedLength >= 0 && _length != _expectedLength)
            throw Fail($"The content of the entry '{_name}' ends after {_length} bytes instead of {_expectedLength}.");

        var (expectedCrc, expectedBlake2, useMac) = _expectedHashes();
        var hashKey = useMac ? _hashKey : null;
        if (expectedBlake2 is not null && _blake2 is not null)
        {
            var hash = _blake2.GetHash();
            if (hashKey is not null)
            {
                hash = RarKeyStore.ConvertBlake2(hash, hashKey);
            }

            if (!hash.AsSpan().SequenceEqual(expectedBlake2))
                throw Fail($"The BLAKE2sp hash of the content of the entry '{_name}' does not match the hash of the archive.");
        }

        if (expectedCrc is { } crc)
        {
            var actual = _crc.GetCurrentHashAsUInt32();
            if (hashKey is not null)
            {
                actual = RarKeyStore.ConvertCrc(actual, hashKey);
            }

            if (actual != crc)
                throw Fail($"The CRC-32 of the content of the entry '{_name}' does not match the CRC-32 of the archive.");
        }
    }

    private Exception Fail(string message) => _passwordUnchecked ? new ArchivePasswordException(message + " The password may be wrong.") : new InvalidDataException(message);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _disposed = true;
            _inner.Dispose();
        }

        base.Dispose(disposing);
    }
}
