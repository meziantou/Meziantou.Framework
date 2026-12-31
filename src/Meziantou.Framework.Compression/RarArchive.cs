using System.Diagnostics.CodeAnalysis;
using System.Text;
using Meziantou.Framework.Compression.Internals.IO;
using Meziantou.Framework.Compression.Internals.Rar;

namespace Meziantou.Framework.Compression;

/// <summary>
/// A RAR archive (RAR 1.5-4.x or RAR5) opened for random access from a seekable stream. It reads the archives created by
/// an SFX module, solid archives (an entry is decoded after the entries it depends on), multi-volume archives (see
/// <see cref="ArchiveReaderOptions.VolumeResolver"/>), and archives encrypted with AES, including their headers.
/// </summary>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Compression.Tests/RarArchiveTests.cs" ref:region="RarArchive_Read" ref:dedent="true">
/// using var stream = File.OpenRead(path);
/// using var archive = new RarArchive(stream);
/// Assert.Equal(RarFormatVersion.Rar5, archive.FormatVersion);
/// Assert.True(archive.IsSolid);
/// foreach (var entry in archive.Entries)
/// {
///     using var content = entry.Open();
///     using var buffer = new MemoryStream();
///     content.CopyTo(buffer);
///     Assert.Equal(entry.Length, buffer.Length);
/// }
/// </code>
/// </example>
public sealed class RarArchive : Archive, IRarEntrySource
{
    private const int MaxCommentLength = 1024 * 1024;

    // The archive does not keep a decoder that uses more memory, unless the next entry of the solid stream needs its data
    private const long MaxIdleDecoderMemory = 16 * 1024 * 1024;

    private readonly List<Stream> _volumes = [];
    private readonly bool _leaveOpen;
    private readonly ArchiveReaderOptions _options;
    private readonly RarKeyStore _keys;
    private readonly List<RarArchiveEntry> _entries = [];
    private readonly List<RarArchiveEntry> _compressedEntries = [];

    private readonly Func<int, bool, Stream?>? _volumeResolver;

    // The last compressed entry whose stream was closed: the next entries of its solid stream continue from it, and the other
    // ones reuse the buffers of its decoder
    private LastEntry? _lastEntry;

    // The last entry of a solid stream that could not be decoded: the next entries of the stream cannot be decoded either
    private (int StreamStart, int Index, Exception Error)? _failure;

    // The entry whose content each hard link shares, or null
    private Dictionary<RarArchiveEntry, RarArchiveEntry?>? _hardLinkTargets;

    /// <summary>Opens a RAR archive from a seekable stream.</summary>
    /// <param name="stream">The first volume of the archive. It must be readable and seekable.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
    /// <param name="leaveOpen"><see langword="true"/> to leave <paramref name="stream"/> open after the archive is disposed.</param>
    /// <exception cref="ArgumentException"><paramref name="stream"/> is not readable or not seekable.</exception>
    /// <exception cref="InvalidDataException">The stream is not a RAR archive, or the archive is corrupted.</exception>
    /// <exception cref="ArchivePasswordException">The headers are encrypted and the password is missing or wrong.</exception>
    /// <exception cref="NotSupportedException">The archive is a RAR 1.4 archive, or uses an encryption that is not supported.</exception>
    public RarArchive(Stream stream, ArchiveReaderOptions? options = null, bool leaveOpen = false)
        : this(stream, options, leaveOpen, volumeResolver: null)
    {
        InitializeAsync(async: false, CancellationToken.None).GetCompletedResult();
    }

    /// <summary>Sets the fields of the archive, without reading it (<see cref="InitializeAsync"/>).</summary>
    /// <param name="stream">The first volume of the archive.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
    /// <param name="leaveOpen"><see langword="true"/> to leave <paramref name="stream"/> open after the archive is disposed.</param>
    /// <param name="volumeResolver">Finds a volume from its index and from whether the volumes are named <c>name.partN.rar</c> (or <c>name.rNN</c>), when <see cref="ArchiveReaderOptions.VolumeResolver"/> is <see langword="null"/>.</param>
    private RarArchive(Stream stream, ArchiveReaderOptions? options, bool leaveOpen, Func<int, bool, Stream?>? volumeResolver)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanRead || !stream.CanSeek)
            throw new ArgumentException("The stream must be readable and seekable. Use the forward-only reader for other streams.", nameof(stream));

        _options = options ?? new ArchiveReaderOptions();
        _volumeResolver = _options.VolumeResolver is { } resolver ? (index, _) => resolver(index) : volumeResolver;
        _keys = new RarKeyStore(_options.Password, _options.MaxKeyDerivationIterations);
        _leaveOpen = leaveOpen;
        _volumes.Add(stream);
    }

    /// <summary>Opens a RAR archive from a seekable stream, and reads its headers asynchronously: the synchronous methods of the stream that read it are not used.</summary>
    /// <param name="stream">The first volume of the archive. It must be readable and seekable.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
    /// <param name="leaveOpen"><see langword="true"/> to leave <paramref name="stream"/> open after the archive is disposed.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The archive.</returns>
    /// <exception cref="ArgumentException"><paramref name="stream"/> is not readable or not seekable.</exception>
    /// <exception cref="InvalidDataException">The stream is not a RAR archive, or the archive is corrupted.</exception>
    /// <exception cref="ArchivePasswordException">The headers are encrypted and the password is missing or wrong.</exception>
    /// <exception cref="NotSupportedException">The archive is a RAR 1.4 archive, or uses an encryption that is not supported.</exception>
    /// <example>
    /// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Compression.Tests/RarArchiveTests.cs" ref:region="RarArchive_CreateAsync" ref:dedent="true">
    /// // The stream may refuse synchronous reads
    /// await using var archive = await RarArchive.CreateAsync(stream, cancellationToken: cancellationToken);
    /// foreach (var entry in archive.Entries)
    /// {
    ///     await using var content = await entry.OpenAsync(cancellationToken);
    ///     using var buffer = new MemoryStream();
    ///     await content.CopyToAsync(buffer, cancellationToken);
    ///     Assert.Equal(entry.Length, buffer.Length);
    /// }
    /// </code>
    /// </example>
    public static Task<RarArchive> CreateAsync(Stream stream, ArchiveReaderOptions? options = null, bool leaveOpen = false, CancellationToken cancellationToken = default)
    {
        return CreateAsync(async: true, stream, options, leaveOpen, volumeResolver: null, cancellationToken).AsTask();
    }

    internal static async ValueTask<RarArchive> CreateAsync(bool async, Stream stream, ArchiveReaderOptions? options, bool leaveOpen, Func<int, bool, Stream?>? volumeResolver, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var archive = new RarArchive(stream, options, leaveOpen, volumeResolver);
        await archive.InitializeAsync(async, cancellationToken).ConfigureAwait(false);
        return archive;
    }

    private async ValueTask InitializeAsync(bool async, CancellationToken cancellationToken)
    {
        try
        {
            await LoadAsync(async, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            DisposeVolumes();
            throw;
        }
    }

    /// <inheritdoc/>
    public override ArchiveFormat Format => ArchiveFormat.Rar;

    /// <summary>Gets the entries of the archive, in the order of the archive. The service headers (comments, quick open data, ...) are not entries.</summary>
    public new IReadOnlyList<RarArchiveEntry> Entries => _entries;

    /// <summary>Gets the version of the format of the archive.</summary>
    public RarFormatVersion FormatVersion { get; private set; }

    /// <summary>Gets a value indicating whether the archive is solid: the entries continue the compression dictionary of the previous ones.</summary>
    public bool IsSolid { get; private set; }

    /// <summary>Gets a value indicating whether the archive is a volume of a multi-volume archive.</summary>
    public bool IsMultiVolume { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the archive was opened from its first volume, or is not a multi-volume archive. When it
    /// is <see langword="false"/>, the entries that start in the previous volumes are not in <see cref="Entries"/>. The
    /// volumes of RAR 2.x do not store it: it is <see langword="false"/> only when the volume starts with the rest of an entry.
    /// </summary>
    public bool IsFirstVolume { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the archive continues in a volume that was not found (see
    /// <see cref="ArchiveReaderOptions.VolumeResolver"/>): the entries of the missing volumes are not in <see cref="Entries"/>.
    /// The volumes of RAR 2.x may not store it when no entry is split between the last volume that was read and the next one.
    /// </summary>
    public bool IsNextVolumeMissing { get; private set; }

    /// <summary>Gets the number of volumes that were read.</summary>
    public int VolumeCount => _volumes.Count;

    /// <summary>
    /// Gets the comment of the archive, or <see langword="null"/> when there is none, or when it cannot be decoded (a
    /// RAR 1.5 compression, a missing password, corrupted data).
    /// </summary>
    public string? Comment { get; private set; }

    /// <summary>Gets the entry whose full name is <paramref name="entryName"/> (an ordinal comparison), or <see langword="null"/> when there is none.</summary>
    /// <param name="entryName">The path of the entry in the archive, with <c>/</c> separators.</param>
    /// <returns>The first entry whose <see cref="ArchiveEntry.FullName"/> is <paramref name="entryName"/>, or <see langword="null"/>.</returns>
    public new RarArchiveEntry? GetEntry(string entryName)
    {
        ArgumentNullException.ThrowIfNull(entryName);
        foreach (var entry in _entries)
        {
            if (string.Equals(entry.FullName, entryName, StringComparison.Ordinal))
                return entry;
        }

        return null;
    }

    /// <summary>
    /// Creates a forward-only reader of a RAR archive, which reads a stream that does not need to be seekable. The entries
    /// it returns are <see cref="RarArchiveEntry"/> instances whose <see cref="RarArchiveEntry.Archive"/> is <see langword="null"/>.
    /// </summary>
    internal static ArchiveReader CreateForwardReader(Stream stream, ArchiveReaderOptions? options, bool leaveOpen)
    {
        ArgumentNullException.ThrowIfNull(stream);
        return new RarForwardReader(stream, options, leaveOpen);
    }

    /// <summary>Gets the memory of the decoder that the archive keeps while no entry is open.</summary>
    internal long IdleDecoderMemory => _lastEntry?.Decoded.Unpacker.MemoryUsage ?? 0;

    private protected override IReadOnlyList<ArchiveEntry> GetEntries() => _entries;

    private protected override void ThrowIfIncomplete()
    {
        if (!IsFirstVolume)
            throw new InvalidDataException("The RAR archive is not opened from its first volume: the entries that start in the previous volumes are missing.");

        if (IsNextVolumeMissing)
            throw new InvalidDataException($"The volume {VolumeCount + 1} of the RAR archive is missing.");
    }

    private async ValueTask LoadAsync(bool async, CancellationToken cancellationToken)
    {
        RarEntryData? pending = null;
        var isCommentRead = false;
        RarMainHeader? previousMain = null;
        for (var volumeIndex = 0; ; volumeIndex++)
        {
            var reader = new RarHeaderReader(new RarInput(_volumes[volumeIndex]), _options, _keys);
            if (async)
            {
                await reader.ReadSignatureAndMainHeaderAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                reader.ReadSignatureAndMainHeader();
            }

            var main = reader.MainHeader;
            if (previousMain is null)
            {
                FormatVersion = reader.Format;
                IsSolid = main.IsSolid;
                IsMultiVolume = main.IsVolume;
                Comment = main.OldComment;
                isCommentRead = Comment is not null;
            }
            else
            {
                reader.CheckIsNextVolume(FormatVersion, previousMain);
            }

            previousMain = main;
            RarFileHeader? firstFile = null;
            RarEndHeader? end = null;
            while ((async ? await reader.ReadNextAsync(cancellationToken).ConfigureAwait(false) : reader.ReadNext()) is { } header)
            {
                switch (header)
                {
                    case RarFileHeader { Kind: RarHeaderKind.File } file:
                        firstFile ??= file;
                        isCommentRead = true;
                        if (file.SplitBefore)
                        {
                            // Otherwise, the entry starts in a volume that is not read: it is skipped
                            if (pending is not null && pending.IsContinuedBy(file, volumeIndex))
                            {
                                pending.AddPart(file);
                            }

                            break;
                        }

                        pending = new RarEntryData(file, volumeIndex);
                        AddEntry(pending);
                        break;

                    case RarFileHeader { Kind: RarHeaderKind.Service } service:
                        // The comment is before the files
                        if (!isCommentRead && string.Equals(service.Name, "CMT", StringComparison.Ordinal) && !service.SplitBefore)
                        {
                            isCommentRead = true;
                            Comment = await ReadCommentAsync(service, volumeIndex, async, cancellationToken).ConfigureAwait(false);
                        }

                        break;

                    case RarEndHeader endHeader:
                        end = endHeader;
                        break;
                }
            }

            if (volumeIndex is 0)
            {
                IsFirstVolume = IsFirst(main, firstFile, end);
            }

            // The volumes of RAR 2.x have no end header: only the next volume tells that it exists
            var isContinued = end?.HasNextVolume ?? false;
            isContinued |= pending is { IsSplitAfter: true };
            if (!main.IsVolume || (end is not null && !isContinued))
                break;

            var next = _volumeResolver?.Invoke(volumeIndex + 1, main.NewVolumeNaming);
            if (next is null)
            {
                IsNextVolumeMissing = isContinued;
                break;
            }

            if (!next.CanRead || !next.CanSeek)
            {
                next.Dispose();
                throw new InvalidDataException("The volumes of a RAR archive must be readable and seekable streams.");
            }

            _volumes.Add(next);
        }
    }

    private static bool IsFirst(RarMainHeader main, RarFileHeader? firstFile, RarEndHeader? end)
    {
        if (!main.IsVolume || main.IsFirstVolume)
            return true;

        // RAR5 and RAR 3.0 to 4.x mark the first volume, RAR 2.x does not: it has no end header with the number of the volume
        return main.VolumeNumber is null && end?.VolumeNumber is null && firstFile is null or { SplitBefore: false, UnpackVersion: < 29 };
    }

    private void AddEntry(RarEntryData data)
    {
        if (_entries.Count >= _options.MaxEntryCount)
            throw new InvalidDataException($"The archive has more than the maximum number of entries ({_options.MaxEntryCount}).");

        var entry = new RarArchiveEntry(data, this);
        _entries.Add(entry);
        if (data.IsCompressed)
        {
            var index = _compressedEntries.Count;
            entry.CompressedIndex = index;
            entry.SolidStreamStart = data.Header.IsSolid && index > 0 ? _compressedEntries[index - 1].SolidStreamStart : index;
            _compressedEntries.Add(entry);
        }
    }

    private async ValueTask<string?> ReadCommentAsync(RarFileHeader header, int volumeIndex, bool async, CancellationToken cancellationToken)
    {
        if (header.UnpackedSize is < 0 or > MaxCommentLength || header.DataSize > MaxCommentLength)
            return null;

        try
        {
            var data = new RarEntryData(header, volumeIndex);
            var unpacker = data.IsCompressed ? RarDecoding.CreateUnpacker(header, _options.MaxMemoryUsage) : null;
            using var stream = OpenContent(data, unpacker);
            using var buffer = new MemoryStream();
            if (async)
            {
                await stream.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                stream.CopyTo(buffer);
            }

            var bytes = buffer.GetBuffer().AsSpan(0, (int)buffer.Length);
            string comment;
            if (header.Format is RarFormatVersion.Rar5)
            {
                comment = Encoding.UTF8.GetString(bytes);
            }
            else if ((header.Attributes & 1) != 0)
            {
                // The comments of RAR 2.9-4.x are UTF-16 when the first bit of their sub-flags is set, OEM text otherwise
                comment = Encoding.Unicode.GetString(bytes);
            }
            else
            {
                comment = _options.EntryNameEncoding?.GetString(bytes) ?? (System.Text.Unicode.Utf8.IsValid(bytes) ? Encoding.UTF8.GetString(bytes) : Encoding.Latin1.GetString(bytes));
            }

            // The comment may end with a null character
            var end = comment.IndexOf('\0', StringComparison.Ordinal);
            return end >= 0 ? comment[..end] : comment;
        }
        catch (Exception ex) when (RarDecoding.IsFormatException(ex))
        {
            return null;
        }
    }

    ValueTask<Stream> IRarEntrySource.OpenEntryAsync(RarArchiveEntry entry, bool async, CancellationToken cancellationToken) => OpenEntryAsync(entry, async, cancellationToken);

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The stream that is returned owns the other ones")]
    private async ValueTask<Stream> OpenEntryAsync(RarArchiveEntry entry, bool async, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        var data = entry.Data;
        var header = data.Header;
        if (header.IsDirectory || header.RedirectionType is RarRedirectionType.UnixSymlink or RarRedirectionType.WindowsSymlink or RarRedirectionType.WindowsJunction)
            return new MemoryStream([], writable: false);

        if (header.RedirectionType is RarRedirectionType.HardLink or RarRedirectionType.FileCopy)
        {
            _hardLinkTargets ??= FindHardLinkTargets();
            var target = _hardLinkTargets[entry] ?? throw new InvalidDataException($"The target of the link '{entry.FullName}', '{header.RedirectionTarget}', is not an entry of the archive.");
            return await OpenEntryAsync(target, async, cancellationToken).ConfigureAwait(false);
        }

        if (data.IsSplitAfter)
            throw new InvalidDataException($"The entry '{entry.FullName}' continues in a volume that is missing.");

        RarDecoding.CheckSupported(header);
        if (!data.IsCompressed)
            return OpenContent(data, unpacker: null);

        var position = entry.CompressedIndex;
        var start = entry.SolidStreamStart;
        if (_failure is { } failure && failure.StreamStart == start && failure.Index < position)
            throw RarDecoding.CreateDependencyException(entry.FullName, failure.Error);

        RarUnpacker? unpacker = null;
        var passwordUnchecked = false;
        var next = start;
        if (_lastEntry is { } last)
        {
            _lastEntry = null;
            unpacker = last.Decoded.Unpacker;
            await using (last.Decoded.ConfigureAwait(false))
            {
                if (last.Index >= start && last.Index < position && !unpacker.IsBroken)
                {
                    // The caller may not have read the entry to its end
                    await DrainAsync(last, async, cancellationToken).ConfigureAwait(false);
                    passwordUnchecked = last.PasswordUnchecked;
                    next = last.Index + 1;
                }
            }
        }

        // Decode the entries this one depends on
        for (; next < position; next++)
        {
            var previous = Open(next);
            await using (previous.Decoded.ConfigureAwait(false))
            {
                await DrainAsync(previous, async, cancellationToken).ConfigureAwait(false);
            }
        }

        var current = Open(position);
        return new DecodedEntryStream(CreateVerifyingStream(data, new NonClosingStream(current.Decoded), current.HashKey, passwordUnchecked), isReading => Close(current, isReading));

        LastEntry Open(int index)
        {
            var part = _compressedEntries[index].Data;
            RarDecoding.CheckSupported(part.Header);
            passwordUnchecked |= part.HasUncheckedPassword;
            var solid = index != start && RarDecoding.CanContinue(unpacker, part.Header);
            unpacker = RarDecoding.GetUnpacker(unpacker, part.Header, _options.MaxMemoryUsage);
            var decoded = (RarUnpackStream)OpenDecoded(part, unpacker, solid, out var hashKey);
            return new LastEntry(decoded, index, passwordUnchecked, hashKey);
        }
    }

    private async ValueTask DrainAsync(LastEntry entry, bool async, CancellationToken cancellationToken)
    {
        var data = _compressedEntries[entry.Index];
        try
        {
            await RarDecoding.DrainAsync(entry.Decoded, data.FullName, entry.PasswordUnchecked, async, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (RarDecoding.IsFormatException(ex))
        {
            _failure = (data.SolidStreamStart, entry.Index, ex);
            throw;
        }
    }

    /// <summary>Keeps the decoder of an entry whose stream is closed, unless it cannot be used again or it uses too much memory.</summary>
    private void Close(LastEntry entry, bool isReading)
    {
        var next = entry.Index + 1;
        var isContinued = next < _compressedEntries.Count && _compressedEntries[next].SolidStreamStart != next;
        if (IsDisposed || isReading || (!isContinued && entry.Decoded.Unpacker.MemoryUsage > MaxIdleDecoderMemory))
        {
            entry.Decoded.Dispose();
            return;
        }

        _lastEntry?.Decoded.Dispose();
        _lastEntry = entry;
    }

    /// <summary>Finds, for each hard link and file copy, the last entry before it whose name is its target, and that has its own content.</summary>
    private Dictionary<RarArchiveEntry, RarArchiveEntry?> FindHardLinkTargets()
    {
        var result = new Dictionary<RarArchiveEntry, RarArchiveEntry?>();
        var entries = new Dictionary<string, RarArchiveEntry>(StringComparer.Ordinal);
        foreach (var entry in _entries)
        {
            if (entry.HardLinkTarget is { } target)
            {
                result.Add(entry, entries.GetValueOrDefault(target));
            }
            else
            {
                entries[entry.FullName] = entry;
            }
        }

        return result;
    }

    private Stream OpenDecoded(RarEntryData data, RarUnpacker? unpacker, bool solid, out byte[]? hashKey)
    {
        var header = data.Header;
        Stream packed = new RarPartsStream(_volumes, data);
        hashKey = null;
        try
        {
            if (header.IsEncrypted)
            {
                packed = RarDecoding.Decrypt(packed, header, _keys, out hashKey);
            }

            return RarDecoding.OpenDecoded(packed, header, unpacker, solid);
        }
        catch
        {
            packed.Dispose();
            throw;
        }
    }

    private RarVerifyingStream OpenContent(RarEntryData data, RarUnpacker? unpacker)
    {
        var decoded = OpenDecoded(data, unpacker, solid: false, out var hashKey);
        return CreateVerifyingStream(data, decoded, hashKey, data.HasUncheckedPassword);
    }

    private static RarVerifyingStream CreateVerifyingStream(RarEntryData data, Stream decoded, byte[]? hashKey, bool passwordUnchecked)
    {
        return new RarVerifyingStream(decoded, data.Header.Name, data.Header.UnpackedSize, () => (data.Crc32, data.Blake2, data.UseMac), data.Blake2 is not null, hashKey, passwordUnchecked);
    }

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _lastEntry?.Decoded.Dispose();
            _lastEntry = null;
            DisposeVolumes();
        }

        base.Dispose(disposing);
    }

    private void DisposeVolumes()
    {
        for (var i = _leaveOpen ? 1 : 0; i < _volumes.Count; i++)
        {
            _volumes[i].Dispose();
        }
    }

    /// <summary>An entry being decoded: <paramref name="PasswordUnchecked"/> tells whether it depends on an encrypted entry whose password cannot be checked.</summary>
    private sealed record LastEntry(RarUnpackStream Decoded, int Index, bool PasswordUnchecked, byte[]? HashKey);

    /// <summary>The content of a compressed entry, whose decoder goes back to the archive when the stream is closed.</summary>
    private sealed class DecodedEntryStream(RarVerifyingStream inner, Action<bool> close) : ReadOnlyStreamBase
    {
        private bool _isReading;
        private bool _disposed;

        public override long Length => inner.Length;

        protected override int ReadCore(Span<byte> buffer) => inner.Read(buffer);

        protected override async ValueTask<int> ReadAsyncCore(Memory<byte> buffer, CancellationToken cancellationToken)
        {
            if (_isReading)
                throw new InvalidOperationException("Another read of the stream is pending.");

            _isReading = true;
            try
            {
                return await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _isReading = false;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_disposed)
            {
                _disposed = true;
                inner.Dispose();
                close(_isReading);
            }

            base.Dispose(disposing);
        }
    }
}
