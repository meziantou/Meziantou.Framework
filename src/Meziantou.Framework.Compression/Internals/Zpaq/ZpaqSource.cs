using System.Diagnostics.CodeAnalysis;
using Meziantou.Framework.Compression.Internals.IO;

namespace Meziantou.Framework.Compression.Internals.Zpaq;

/// <summary>The data of an archive, decrypted. Each reader has its own view, with its own position.</summary>
internal sealed class ZpaqSource : IDisposable
{
    private readonly Stream _stream;
    private readonly bool _leaveOpen;
    private readonly long _start;
    private readonly Lock _lock = new();

    private ZpaqSource(Stream stream, bool leaveOpen, long start)
    {
        _stream = stream;
        _leaveOpen = leaveOpen;
        _start = start;
        Length = stream.Length - start;
    }

    /// <summary>Gets the number of bytes of the archive, its salt included.</summary>
    public long Length { get; }

    /// <summary>Gets the position of the first block.</summary>
    public long DataStart => Cipher is null ? 0 : ZpaqCipher.SaltLength;

    public ZpaqCipher? Cipher { get; private set; }

    /// <summary>Opens the archive that starts at the position of a seekable stream.</summary>
    /// <exception cref="InvalidDataException">The data are the ones of another format, or they are empty.</exception>
    /// <exception cref="ArchivePasswordException">The archive is encrypted and the password is missing or wrong.</exception>
    public static async ValueTask<ZpaqSource> CreateAsync(Stream stream, string? password, bool leaveOpen, bool async, CancellationToken cancellationToken)
    {
        var source = new ZpaqSource(stream, leaveOpen, stream.Position);
        try
        {
            await source.InitializeAsync(password, async, cancellationToken).ConfigureAwait(false);
            return source;
        }
        catch
        {
            source.Dispose();
            throw;
        }
    }

    private async ValueTask InitializeAsync(string? password, bool async, CancellationToken cancellationToken)
    {
        var header = new byte[FormatDetector.PeekLength];
        var view = OpenView();
        await using (view.ConfigureAwait(false))
        {
            var length = await view.ReadUpToAsync(header, header.Length, async, cancellationToken).ConfigureAwait(false);
            if (length is 0)
                throw new InvalidDataException("The ZPAQ archive is empty.");

            var (format, compression) = FormatDetector.DetectOuter(header.AsSpan(0, length));
            if (format is ArchiveFormat.Zpaq)
                return;

            if (password is null || !ZpaqCipher.IsEncrypted(header.AsSpan(0, length)))
            {
                // Other data can precede the first block, as in a self-extracting archive
                view.Position = 0;
                using var reader = new ZpaqBlockReader(view);
                if (await reader.ReadBlockAsync(async, cancellationToken).ConfigureAwait(false))
                    return;

                if (password is null && format is ArchiveFormat.Unknown && compression is CompressionFormat.None && ZpaqCipher.IsEncrypted(header.AsSpan(0, length)))
                    throw new ArchivePasswordException("The data are not a ZPAQ archive, or the archive is encrypted and the password is missing.");

                throw new InvalidDataException("The data are not a ZPAQ archive.");
            }

            Cipher = ZpaqCipher.Create(password, header.AsSpan(0, ZpaqCipher.SaltLength));
            if (length > ZpaqCipher.SaltLength)
            {
                var start = header.AsMemory(ZpaqCipher.SaltLength, Math.Min(4, length - ZpaqCipher.SaltLength));
                Cipher.Transform(start.Span, ZpaqCipher.SaltLength);
                if (!start.Span.SequenceEqual(ZpaqBlockReader.LocatorTag[..4]) && !start.Span.StartsWith(ZpaqBlockReader.BlockSignature))
                    throw new ArchivePasswordException("The password of the ZPAQ archive is wrong, or the data are not a ZPAQ archive.");
            }
        }
    }

    /// <summary>Creates a seekable stream of the decrypted data. Several views can be read from several threads synchronously.</summary>
    public Stream OpenView(long position = 0) => new View(this) { Position = position };

    public void Dispose()
    {
        Cipher?.Dispose();
        if (!_leaveOpen)
        {
            _stream.Dispose();
        }
    }

    [SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "The archive owns the source")]
    private sealed class View(ZpaqSource source) : ReadOnlyStreamBase
    {
        private long _position;

        public override bool CanSeek => true;

        public override long Length => source.Length;

        public override long Position
        {
            get => _position;
            set => _position = value;
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            _position = origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => _position + offset,
                _ => Length + offset,
            };
            return _position;
        }

        protected override int ReadCore(Span<byte> buffer)
        {
            int read;
            lock (source._lock)
            {
                source._stream.Position = source._start + _position;
                read = source._stream.Read(buffer);
            }

            return Complete(buffer[..read]);
        }

        protected override async ValueTask<int> ReadAsyncCore(Memory<byte> buffer, CancellationToken cancellationToken)
        {
            source._stream.Position = source._start + _position;
            var read = await source._stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            return Complete(buffer.Span[..read]);
        }

        private int Complete(Span<byte> data)
        {
            source.Cipher?.Transform(data, _position);
            _position += data.Length;
            return data.Length;
        }
    }
}
