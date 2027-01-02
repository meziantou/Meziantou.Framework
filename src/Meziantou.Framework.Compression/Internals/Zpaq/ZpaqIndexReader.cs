using System.Buffers.Binary;
using System.Text;

namespace Meziantou.Framework.Compression.Internals.Zpaq;

/// <summary>
/// Reads the index of an archive. A journaling archive is a list of versions, each one being a block <c>c</c> that gives the
/// length of the data, the data (blocks <c>d</c>, which are skipped), a block <c>h</c> with the lengths and the hashes of the
/// fragments of each data block, and blocks <c>i</c> with the changes of the files. A streaming archive has no index: every
/// block is read.
/// </summary>
internal sealed class ZpaqIndexReader
{
    // jDC, 14 digits, the type, 10 digits
    private const int JournalNameLength = 28;
    private const int MaxAttributesLength = 65535;
    private const int FragmentEntryLength = ZpaqBlockReader.HashLength + 4;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly ZpaqSource _source;
    private readonly ZpaqReaderOptions _options;
    private readonly string _defaultName;
    private readonly long _maxMemoryUsage;
    private readonly int _maxEntryCount;
    private readonly ZpaqIndex _index = new();
    private readonly Dictionary<string, ZpaqFileItem> _files = new(StringComparer.Ordinal);

    // The approximate size of the objects of the index
    private long _memoryUsage;
    private long _order;

    // Whether the files of the requested version are read: the next versions are only listed
    private bool _isVersionRead;
    private bool _isCurrentVersionEmpty;
    private long _versionPosition;

    // Whether the current block can be the start of a version: its type is not known yet, or it is a block c
    private bool _canBeVersionStart;

    // The position of the data block that the next block h describes
    private long _dataPosition;
    private ZpaqFileItem? _streamingFile;

    private ZpaqIndexReader(ZpaqSource source, ArchiveReaderOptions options, ZpaqReaderOptions zpaqOptions, string defaultName)
    {
        _source = source;
        _options = zpaqOptions;
        _defaultName = defaultName;
        _maxMemoryUsage = options.MaxMemoryUsage;
        _maxEntryCount = options.MaxEntryCount;
    }

    /// <summary>Reads the index of an archive.</summary>
    /// <param name="source">The data of the archive.</param>
    /// <param name="options">The limits.</param>
    /// <param name="zpaqOptions">The version to read.</param>
    /// <param name="defaultName">The name of the first file of a streaming archive when the archive does not store it.</param>
    /// <param name="async">Whether the archive is read asynchronously.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <exception cref="ArgumentException">The archive does not have the requested version.</exception>
    /// <exception cref="InvalidDataException">The archive is corrupted.</exception>
    public static async ValueTask<ZpaqIndex> ReadAsync(ZpaqSource source, ArchiveReaderOptions options, ZpaqReaderOptions zpaqOptions, string defaultName, bool async, CancellationToken cancellationToken)
    {
        var reader = new ZpaqIndexReader(source, options, zpaqOptions, defaultName);
        await reader.ReadAsync(async, cancellationToken).ConfigureAwait(false);
        var index = reader._index;
        if (zpaqOptions.Version is { } version && version > index.Versions.Count)
            throw new ArgumentException(string.Create(CultureInfo.InvariantCulture, $"The archive does not have the version {version}: the number of its versions is {index.Versions.Count}."), nameof(zpaqOptions));

        return index;
    }

    private async ValueTask ReadAsync(bool async, CancellationToken cancellationToken)
    {
        var view = _source.OpenView(_source.DataStart);
        await using (view.ConfigureAwait(false))
        {
            using var reader = new ZpaqBlockReader(view, _source.DataStart);
            try
            {
                while (await ReadBlockAsync(reader, async, cancellationToken).ConfigureAwait(false))
                {
                }
            }
            catch (InvalidDataException) when (_isVersionRead)
            {
                // An older version can be read even when the next ones are damaged
            }
            catch (InvalidDataException) when (_canBeVersionStart && reader.IsEndOfStream && _index.Versions.Count > 0)
            {
                // Writing the start of the next version was interrupted: the previous versions are complete
                CompleteVersion(reader.BlockPosition);
            }
        }

        if (_index.EndPosition is 0)
        {
            CompleteVersion(_source.Length);
        }

        foreach (var file in _files.Values)
        {
            SetLength(file);
            _index.Files.Add(file);
        }

        _index.Files.Sort(static (x, y) =>
        {
            var result = GetFirstFragment(x).CompareTo(GetFirstFragment(y));
            return result is 0 ? x.Order.CompareTo(y.Order) : result;
        });

        static long GetFirstFragment(ZpaqFileItem file) => file.Segments is not null ? uint.MaxValue : file.Fragments is [var first, ..] ? first : 0;
    }

    /// <summary>Reads the next block of the archive, and moves to the one to read after it.</summary>
    /// <returns><see langword="false"/> when no other block must be read.</returns>
    private async ValueTask<bool> ReadBlockAsync(ZpaqBlockReader reader, bool async, CancellationToken cancellationToken)
    {
        _canBeVersionStart = true;
        if (!await reader.ReadBlockAsync(async, cancellationToken).ConfigureAwait(false))
            return false;

        var blockPosition = reader.BlockPosition;
        ZpaqBlockDecoder? decoder = null;
        for (var i = 0; await reader.ReadSegmentHeaderAsync(async, cancellationToken).ConfigureAwait(false) is { } header; i++)
        {
            if (!header.Comment.AsSpan().EndsWith("jDC\x01"u8))
            {
                // A streaming archive
                _canBeVersionStart = false;
                await reader.SkipSegmentAsync(async, cancellationToken).ConfigureAwait(false);
                var segmentHash = await reader.ReadSegmentEndAsync(async, cancellationToken).ConfigureAwait(false);
                if (!_isVersionRead)
                {
                    AddStreamingSegment(header, new ZpaqSegment(blockPosition, i, segmentHash));
                }

                continue;
            }

            var (date, type, number, length) = ParseJournalHeader(header);
            _canBeVersionStart = type is 'c';
            if (type is 'd' || (_isVersionRead && type is not 'c'))
            {
                await reader.SkipSegmentAsync(async, cancellationToken).ConfigureAwait(false);
                await reader.ReadSegmentEndAsync(async, cancellationToken).ConfigureAwait(false);
                continue;
            }

            if (type is not 'c' && _index.Versions.Count is 0)
                throw new InvalidDataException("A block of the index of the ZPAQ archive does not follow the start of a version.");

            byte[] data;
            try
            {
                if (i is 0)
                {
                    decoder = new ZpaqBlockDecoder(reader.Header, _maxMemoryUsage - _memoryUsage);
                }

                // The model continues the one of the previous segment
                if (decoder is null)
                    throw new InvalidDataException("The index of the ZPAQ archive is not valid.");

                decoder.StartSegment();
                data = await ReadSegmentAsync(reader, decoder, length, async, cancellationToken).ConfigureAwait(false);
            }
            catch (InvalidDataException) when (type is 'h' && !_isCurrentVersionEmpty)
            {
                await RecoverFragmentsAsync(number, async, cancellationToken).ConfigureAwait(false);

                // The next block has a locator tag
                reader.Seek(blockPosition + 1);
                return true;
            }

            switch (type)
            {
                case 'c':
                    if (await reader.ReadSegmentHeaderAsync(async, cancellationToken).ConfigureAwait(false) is not null)
                        throw new InvalidDataException("The start of a version of the ZPAQ archive is not valid.");

                    _canBeVersionStart = false;
                    return StartVersion(reader, blockPosition, date, data);

                case 'h':
                    ReadFragments(number, data);
                    break;

                default:
                    ReadFiles(data);
                    break;
            }
        }

        return true;
    }

    private bool StartVersion(ZpaqBlockReader reader, long blockPosition, long date, byte[] data)
    {
        if (data.Length < 8)
            throw new InvalidDataException("The start of a version of the ZPAQ archive is not valid.");

        CompleteVersion(blockPosition);
        var length = BinaryPrimitives.ReadInt64LittleEndian(data);

        // The version was being written: it is replaced by the next one
        if (length < 0)
            return false;

        if (!TryGetDate(date, out var versionDate))
            throw new InvalidDataException("The date of a version of the ZPAQ archive is not valid.");

        var number = _index.Versions.Count + 1;
        _isVersionRead = _isVersionRead || number > _options.Version || versionDate > _options.UntilDate;
        if (length > _source.Length - reader.Position)
            throw new InvalidDataException("The last version of the ZPAQ archive is truncated.");

        var version = new ZpaqArchiveVersion(number, versionDate);
        _index.Versions.Add(version);
        AddMemoryUsage(64);
        if (!_isVersionRead)
        {
            _index.Version = version;
        }

        // The position is set again when another version follows
        _index.EndPosition = 0;
        _versionPosition = blockPosition;
        _dataPosition = reader.Position;
        _isCurrentVersionEmpty = length is 0;
        reader.Seek(reader.Position + length);
        return true;
    }

    /// <summary>Sets the size of the last version, which ends at a position.</summary>
    private void CompleteVersion(long position)
    {
        _index.EndPosition = position;
        if (_index.Versions is [.., var last])
        {
            last.CompressedSize = position - _versionPosition;
        }
    }

    private void ReadFragments(long firstFragment, byte[] data)
    {
        if (data.Length % FragmentEntryLength is not 4)
            throw new InvalidDataException("The fragments of a block of the ZPAQ archive are not valid.");

        var blockLength = BinaryPrimitives.ReadUInt32LittleEndian(data);
        if (_isCurrentVersionEmpty && blockLength > 0)
        {
            _index.IsIndex = true;
        }

        var count = data.Length / FragmentEntryLength;
        var ends = new int[count];
        var hashes = new byte[count * ZpaqBlockReader.HashLength];
        long end = 0;
        for (var i = 0; i < count; i++)
        {
            var entry = data.AsSpan(4 + (i * FragmentEntryLength), FragmentEntryLength);
            entry[..ZpaqBlockReader.HashLength].CopyTo(hashes.AsSpan(i * ZpaqBlockReader.HashLength));
            end += BinaryPrimitives.ReadUInt32LittleEndian(entry[ZpaqBlockReader.HashLength..]);
            ends[i] = ToBlockOffset(end);
        }

        AddBlock(new ZpaqDataBlock(_dataPosition, firstFragment, ends, hashes));
        _dataPosition += blockLength;
    }

    private static int ToBlockOffset(long offset)
    {
        if (offset > Array.MaxLength)
            throw new InvalidDataException("A block of the ZPAQ archive is too large.");

        return (int)offset;
    }

    private void AddBlock(ZpaqDataBlock block)
    {
        if (block.FirstFragment < 1 || block.FirstFragment + block.FragmentCount > uint.MaxValue)
            throw new InvalidDataException("The identifier of a fragment of the ZPAQ archive is not valid.");

        if (block.FragmentCount > 0)
        {
            AddMemoryUsage(64 + (block.FragmentCount * (long)FragmentEntryLength));
            _index.AddBlock(block);
        }
    }

    /// <summary>
    /// Reads the fragments of a data block from the block itself, when the block that describes it is damaged: the data end
    /// with the lengths of the fragments, the identifier of the first one, and their number.
    /// </summary>
    private async ValueTask RecoverFragmentsAsync(long firstFragment, bool async, CancellationToken cancellationToken)
    {
        var view = _source.OpenView(_dataPosition);
        await using (view.ConfigureAwait(false))
        {
            using var reader = new ZpaqBlockReader(view, _dataPosition);
            if (!await reader.ReadBlockAsync(async, cancellationToken).ConfigureAwait(false)
                || await reader.ReadSegmentHeaderAsync(async, cancellationToken).ConfigureAwait(false) is not { } header)
            {
                throw new InvalidDataException("The fragments of a block of the ZPAQ archive are not valid.");
            }

            var (_, type, _, length) = ParseJournalHeader(header);
            var decoder = new ZpaqBlockDecoder(reader.Header, _maxMemoryUsage - _memoryUsage);
            decoder.StartSegment();
            var data = await ReadSegmentAsync(reader, decoder, length, async, cancellationToken).ConfigureAwait(false);
            if (type is not 'd' || data.Length < 8 || await reader.ReadSegmentHeaderAsync(async, cancellationToken).ConfigureAwait(false) is not null)
                throw new InvalidDataException("The fragments of a block of the ZPAQ archive are not valid.");

            AddBlock(ReadTrailer(_dataPosition, firstFragment, data));
            _dataPosition = reader.Position;
        }
    }

    private static ZpaqDataBlock ReadTrailer(long position, long firstFragment, ReadOnlySpan<byte> data)
    {
        var count = BinaryPrimitives.ReadUInt32LittleEndian(data[^4..]);
        var storedFirstFragment = BinaryPrimitives.ReadUInt32LittleEndian(data[^8..]);
        if (count > (data.Length - 8) / 4 || (storedFirstFragment is not 0 && storedFirstFragment != firstFragment))
            throw new InvalidDataException("The fragments of a block of the ZPAQ archive are not valid.");

        var fragments = data[..^(8 + ((int)count * 4))];
        var lengths = data[fragments.Length..];
        var ends = new int[count];
        var hashes = new byte[count * ZpaqBlockReader.HashLength];
        var start = 0;
        for (var i = 0; i < ends.Length; i++)
        {
            var length = BinaryPrimitives.ReadUInt32LittleEndian(lengths[(i * 4)..]);
            if (length > fragments.Length - start)
                throw new InvalidDataException("The fragments of a block of the ZPAQ archive are not valid.");

            ZpaqHash.Compute(fragments.Slice(start, (int)length), hashes.AsSpan(i * ZpaqBlockReader.HashLength));
            start += (int)length;
            ends[i] = start;
        }

        return new ZpaqDataBlock(position, firstFragment, ends, hashes);
    }

    private void ReadFiles(ReadOnlySpan<byte> data)
    {
        while (!data.IsEmpty)
        {
            var date = (long)ReadUInt64(ref data);
            var nameLength = data.IndexOf((byte)0);
            if (nameLength is < 0 or > ZpaqBlockReader.MaxTextLength)
                throw CreateInvalidIndexException();

            var name = DecodeName(data[..nameLength], out var rawName);
            data = data[(nameLength + 1)..];
            if (date is 0)
            {
                _files.Remove(name);
                continue;
            }

            var attributes = ReadArray(ref data, elementLength: 1);
            if (attributes.Length > MaxAttributesLength)
                throw CreateInvalidIndexException();

            ulong attributesValue = 0;
            for (var i = 0; i < Math.Min(attributes.Length, 8); i++)
            {
                attributesValue |= (ulong)attributes[i] << (i * 8);
            }

            var fragmentBytes = ReadArray(ref data, elementLength: 4);
            var fragments = fragmentBytes.IsEmpty ? [] : new uint[fragmentBytes.Length / 4];
            for (var i = 0; i < fragments.Length; i++)
            {
                fragments[i] = BinaryPrimitives.ReadUInt32LittleEndian(fragmentBytes[(i * 4)..]);
            }

            AddMemoryUsage(128 + (name.Length * 2) + fragmentBytes.Length);
            AddFile(new ZpaqFileItem
            {
                Name = name,
                RawName = rawName,
                Date = date,
                Attributes = attributesValue,
                Fragments = fragments,
            });
        }
    }

    private static ulong ReadUInt64(ref ReadOnlySpan<byte> data)
    {
        if (data.Length < 8)
            throw CreateInvalidIndexException();

        var value = BinaryPrimitives.ReadUInt64LittleEndian(data);
        data = data[8..];
        return value;
    }

    private static ReadOnlySpan<byte> ReadArray(ref ReadOnlySpan<byte> data, int elementLength)
    {
        if (data.Length < 4)
            throw CreateInvalidIndexException();

        var count = BinaryPrimitives.ReadUInt32LittleEndian(data);
        data = data[4..];
        if (count > data.Length / elementLength)
            throw CreateInvalidIndexException();

        var result = data[..((int)count * elementLength)];
        data = data[result.Length..];
        return result;
    }

    private static InvalidDataException CreateInvalidIndexException() => new("The index of the files of the ZPAQ archive is not valid.");

    private void AddFile(ZpaqFileItem file)
    {
        file.Order = _order++;
        _files[file.Name] = file;
        if (_files.Count > _maxEntryCount)
            throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"The archive has more than the maximum number of entries ({_maxEntryCount})."));
    }

    private void AddStreamingSegment(ZpaqSegmentHeader header, ZpaqSegment segment)
    {
        _index.IsStreaming = true;
        if (header.Name.Length > 0 || _streamingFile is null)
        {
            byte[]? rawName = null;
            _streamingFile = new ZpaqFileItem
            {
                Name = header.Name.Length > 0 ? DecodeName(header.Name, out rawName).Replace('\\', '/') : _defaultName,
                RawName = rawName,
                Segments = [],
            };
            AddFile(_streamingFile);
            AddMemoryUsage(256 + (_streamingFile.Name.Length * 2));
        }

        AddMemoryUsage(64);
        _streamingFile.Segments!.Add(segment);
        var length = ParseLength(header.Comment);
        _streamingFile.Length = length < 0 || _streamingFile.Length < 0 || length > long.MaxValue - _streamingFile.Length ? -1 : _streamingFile.Length + length;
    }

    /// <summary>Gets the length that starts a comment, or -1.</summary>
    private static long ParseLength(ReadOnlySpan<byte> comment)
    {
        var end = comment.IndexOf((byte)' ');
        return long.TryParse(end < 0 ? comment : comment[..end], NumberStyles.None, CultureInfo.InvariantCulture, out var result) ? result : -1;
    }

    private void SetLength(ZpaqFileItem file)
    {
        if (file.Segments is not null)
            return;

        foreach (var fragment in file.Fragments)
        {
            if (_index.FindBlock(fragment, out var index) is not { } block)
            {
                file.Length = -1;
                return;
            }

            file.Length += block.GetLength(index);
        }
    }

    private static string DecodeName(ReadOnlySpan<byte> name, out byte[]? rawName)
    {
        try
        {
            rawName = null;
            return StrictUtf8.GetString(name);
        }
        catch (DecoderFallbackException)
        {
            rawName = name.ToArray();
            return Encoding.Latin1.GetString(name);
        }
    }

    private void AddMemoryUsage(long length)
    {
        _memoryUsage += length;
        if (_memoryUsage > _maxMemoryUsage)
            throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"The index of the archive needs more memory than the maximum ({_maxMemoryUsage} bytes)."));
    }

    /// <summary>Parses the name and the comment of a segment of a journaling archive.</summary>
    private static (long Date, char Type, long Number, long Length) ParseJournalHeader(ZpaqSegmentHeader header)
    {
        var name = header.Name.AsSpan();
        if (name.Length is JournalNameLength
            && name.StartsWith("jDC"u8)
            && long.TryParse(name[3..17], NumberStyles.None, CultureInfo.InvariantCulture, out var date)
            && name[17] is (byte)'c' or (byte)'d' or (byte)'h' or (byte)'i'
            && long.TryParse(name[18..], NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            && number <= uint.MaxValue
            && ParseLength(header.Comment) is var length and >= 0 and <= uint.MaxValue)
        {
            return (date, (char)name[17], number, length);
        }

        throw new InvalidDataException("The name of a block of the ZPAQ archive is not valid.");
    }

    /// <summary>Decodes a whole segment, and checks its length and its hash.</summary>
    private async ValueTask<byte[]> ReadSegmentAsync(ZpaqBlockReader reader, ZpaqBlockDecoder decoder, long length, bool async, CancellationToken cancellationToken)
    {
        if (length > _maxMemoryUsage - _memoryUsage || length >= Array.MaxLength)
            throw new InvalidDataException("A block of the index of the ZPAQ archive is too large.");

        // The length is not trusted: the buffer grows with the content. Its additional byte tells when there are more data
        var buffer = new byte[Math.Min((int)length, 64 * 1024) + 1];
        var written = 0;
        while (true)
        {
            var read = await reader.ReadSegmentAsync(decoder, buffer.AsMemory(written), async, cancellationToken).ConfigureAwait(false);
            if (read is 0)
                break;

            written += read;
            if (written > length)
                break;

            if (written == buffer.Length)
            {
                Array.Resize(ref buffer, (int)Math.Min(length + 1, buffer.Length * 2L));
            }
        }

        if (written != length)
            throw new InvalidDataException("The length of a block of the index of the ZPAQ archive is not valid.");

        var hash = await reader.ReadSegmentEndAsync(async, cancellationToken).ConfigureAwait(false);
        var data = buffer.AsSpan(0, written);
        if (hash is not null && !ZpaqHash.Matches(data, hash))
            throw new InvalidDataException("The hash of a block of the index of the ZPAQ archive does not match.");

        return data.ToArray();
    }

    /// <summary>Converts a date, whose decimal digits are <c>yyyyMMddHHmmss</c>, in UTC.</summary>
    public static bool TryGetDate(long value, out DateTimeOffset date)
    {
        date = default;
        var day = value / 1_000_000;
        var time = (int)(value % 1_000_000);
        if (value < 0 || day > 9999_12_31)
            return false;

        var year = (int)(day / 10000);
        var month = (int)(day / 100 % 100);
        var dayOfMonth = (int)(day % 100);
        if (year is 0 || month is < 1 or > 12 || dayOfMonth < 1 || dayOfMonth > DateTime.DaysInMonth(year, month) || time / 10000 > 23 || time / 100 % 100 > 59 || time % 100 > 60)
            return false;

        // A leap second is the end of the previous second
        date = new DateTimeOffset(year, month, dayOfMonth, time / 10000, time / 100 % 100, Math.Min(time % 100, 59), TimeSpan.Zero);
        return true;
    }
}
