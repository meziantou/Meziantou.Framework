using System.Text;
using Meziantou.Framework.Compression.Internals.IO;

namespace Meziantou.Framework.Compression.Internals.Zip;

/// <summary>
/// Decrypts the traditional PKWARE encryption (ZipCrypto, APPNOTE 6.1). The 12-byte encryption header is read and checked
/// when the stream is created: its last byte must be the high byte of the CRC (or of the MS-DOS time when the entry has a
/// data descriptor). A wrong password passes this check once in 256 times; the CRC of the content catches the others.
/// </summary>
internal sealed class ZipCryptoDecryptStream : ReadOnlyStreamBase
{
    private readonly Stream _input;
    private ZipCryptoKeys _keys;

    private ZipCryptoDecryptStream(Stream input, ZipCryptoKeys keys)
    {
        _input = input;
        _keys = keys;
    }

    /// <summary>Reads and checks the encryption header, and creates the stream that decrypts the content that follows it.</summary>
    /// <exception cref="ArchivePasswordException">The password is wrong.</exception>
    public static async ValueTask<ZipCryptoDecryptStream> CreateAsync(bool async, Stream input, string password, Encoding passwordEncoding, byte checkByte, CancellationToken cancellationToken)
    {
        var header = new byte[ZipCryptoKeys.HeaderLength];
        if (async)
        {
            await input.ReadExactlyOrThrowAsync(header, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            input.ReadExactlyOrThrow(header);
        }

        var keys = ZipCryptoKeys.Create(password, passwordEncoding);
        keys.Decrypt(header);
        if (header[^1] != checkByte)
            throw new ArchivePasswordException("The password of the zip entry is wrong.");

        return new ZipCryptoDecryptStream(input, keys);
    }

    protected override int ReadCore(Span<byte> buffer)
    {
        var read = _input.Read(buffer);
        _keys.Decrypt(buffer[..read]);
        return read;
    }

    protected override async ValueTask<int> ReadAsyncCore(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        var read = await _input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        _keys.Decrypt(buffer.Span[..read]);
        return read;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _input.Dispose();
        }

        base.Dispose(disposing);
    }
}
