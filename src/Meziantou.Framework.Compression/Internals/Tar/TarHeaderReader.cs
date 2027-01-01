using System.Diagnostics.CodeAnalysis;
using System.Runtime.ExceptionServices;
using System.Text;
using Meziantou.Framework.Compression.Internals.IO;

namespace Meziantou.Framework.Compression.Internals.Tar;

/// <summary>
/// Reads the headers of a tar archive (the V7, ustar, PAX and GNU formats) from a stream that may not be seekable, with
/// synchronous or asynchronous reads. Only the times of the global extended attributes are used: with a global path or size,
/// the reader could disagree with the other tools. The entries that are not a file, a directory or a link (devices, FIFOs,
/// volume labels) are skipped.
/// </summary>
/// <remarks><c>System.Formats.Tar.TarReader</c> does not support the GNU format of the sparse files, and before .NET 11 it returns the sparse files of the PAX format as they are stored.</remarks>
[SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable", Justification = "The content streams are views of the stream of the archive, which the reader does not own")]
internal sealed class TarHeaderReader
{
    /// <summary>The length of a header. The content of an entry is padded to a multiple of it.</summary>
    public const int RecordLength = 512;

    // The largest extended attributes, and the largest long name, as System.Formats.Tar
    private const int MaxMetadataLength = 1024 * 1024;

    private const int SkipBufferLength = 64 * 1024;

    private readonly Stream _stream;
    private readonly bool _canSeek;
    private readonly long _maxMemoryUsage;
    private ExceptionDispatchInfo? _failure;

    // The part of the archive that is read: _length bytes from _position, whose first _filled bytes are in the buffer
    private State _state = State.Header;
    private byte[] _buffer = new byte[RecordLength];
    private long _position;
    private int _length = RecordLength;
    private int _filled;

    // The bytes to read and discard before the next header, when the stream is not seekable
    private byte[]? _skipBuffer;
    private long _contentToSkip;
    private long _paddingToSkip;

    // The metadata entries before the header of a file
    private string? _longName;
    private string? _longLinkName;
    private TarExtendedAttributes? _attributes;

    // The times of the global extended attributes, for the entries that do not have their own
    private DateTimeOffset? _globalModificationTime;
    private DateTimeOffset? _globalAccessTime;
    private DateTimeOffset? _globalCreationTime;

    // The header of a file whose sparse map is read
    private byte _type;
    private readonly byte[] _header = new byte[RecordLength];
    private long _storedLength;
    private List<TarSparseSegment>? _segments;
    private long _mapCount;
    private long _mapOffset;
    private long _mapValue;

    // The content of the last file that is returned
    private TarEntryHeader? _current;
    private BoundedReadStream? _currentContent;

    /// <param name="stream">The archive, from its current position.</param>
    /// <param name="maxMemoryUsage">The maximum size of the map of a sparse file.</param>
    public TarHeaderReader(Stream stream, long maxMemoryUsage)
    {
        _stream = stream;
        _canSeek = stream.CanSeek;
        _maxMemoryUsage = maxMemoryUsage;
        _position = _canSeek ? stream.Position : 0;
    }

    private enum State
    {
        Header,
        LongName,
        LongLinkName,
        ExtendedAttributes,
        GlobalExtendedAttributes,
        SparseHeaderExtension,
        SparseMap,
        Ended,
    }

    /// <summary>Reads the header of the next file, directory or link, after the content of the current one. Returns <see langword="null"/> at the end of the archive.</summary>
    public TarEntryHeader? ReadNext()
    {
        _failure?.Throw();
        try
        {
            SkipCurrent();
            while (_state is not State.Ended)
            {
                var read = _stream.Read(GetReadBuffer().Span);
                if (OnRead(read) is { } header)
                    return header;
            }

            return null;
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException)
        {
            _failure = ExceptionDispatchInfo.Capture(ex);
            throw;
        }
    }

    /// <inheritdoc cref="ReadNext"/>
    /// <remarks>The reader can still be used after a read that is canceled.</remarks>
    public async ValueTask<TarEntryHeader?> ReadNextAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _failure?.Throw();
        try
        {
            SkipCurrent();
            while (_state is not State.Ended)
            {
                var read = await _stream.ReadAsync(GetReadBuffer(), cancellationToken).ConfigureAwait(false);
                if (OnRead(read) is { } header)
                    return header;
            }

            return null;
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException)
        {
            _failure = ExceptionDispatchInfo.Capture(ex);
            throw;
        }
    }

    /// <summary>Opens the content of the last entry that is returned. When the stream is not seekable, the content can be read once.</summary>
    public Stream OpenCurrentContent()
    {
        var header = _current!;
        if (_canSeek)
            return header.CreateContentStream(new BoundedReadStream(_stream, header.DataOffset, header.StoredLength));

        return header.CreateContentStream(_currentContent!);
    }

    private void SkipCurrent()
    {
        if (_current is null)
            return;

        if (_canSeek)
        {
            Skip(_storedLength);
        }
        else
        {
            _contentToSkip = _currentContent!.Remaining;
            _paddingToSkip = GetPadding(_storedLength);
        }

        _current = null;
        _currentContent = null;
    }

    private static long GetPadding(long length) => -length & (RecordLength - 1);

    /// <summary>Skips the content of an entry and its padding, from the current position.</summary>
    private void Skip(long length)
    {
        if (_canSeek)
        {
            var end = _stream.Length;
            if (length > end - _position)
                throw Truncated();

            _position = Math.Min(end, _position + length + GetPadding(length));
        }
        else
        {
            _contentToSkip = length;
            _paddingToSkip = GetPadding(length);
        }
    }

    private Memory<byte> GetReadBuffer()
    {
        if (_contentToSkip + _paddingToSkip > 0)
        {
            _skipBuffer ??= new byte[SkipBufferLength];
            return _skipBuffer.AsMemory(0, (int)Math.Min(_skipBuffer.Length, _contentToSkip > 0 ? _contentToSkip : _paddingToSkip));
        }

        if (_canSeek && _stream.Position != _position + _filled)
        {
            _stream.Position = _position + _filled;
        }

        return _buffer.AsMemory(_filled, _length - _filled);
    }

    private TarEntryHeader? OnRead(int read)
    {
        if (read <= 0)
        {
            // The end of the archive is two blocks of zeros, but the tools also accept an archive that ends after an entry
            if (_state is not State.Header || _filled > 0 || _contentToSkip > 0 || _longName is not null || _longLinkName is not null || _attributes is not null)
                throw Truncated();

            _state = State.Ended;
            return null;
        }

        if (_contentToSkip > 0)
        {
            _contentToSkip -= read;
            return null;
        }

        if (_paddingToSkip > 0)
        {
            _paddingToSkip -= read;
            return null;
        }

        _filled += read;
        if (_filled < _length)
            return null;

        _position += _length;
        _filled = 0;
        var data = _buffer.AsSpan(0, _length);
        switch (_state)
        {
            case State.Header:
                return ReadHeader(data);

            case State.LongName:
                _longName = ReadText(data);
                EndMetadata();
                return null;

            case State.LongLinkName:
                _longLinkName = ReadText(data);
                EndMetadata();
                return null;

            case State.ExtendedAttributes:
                _attributes = TarExtendedAttributes.Parse(data, _maxMemoryUsage);
                EndMetadata();
                return null;

            case State.GlobalExtendedAttributes:
                ReadGlobalTimes(data);
                EndMetadata();
                return null;

            case State.SparseHeaderExtension:
                return ReadSparseHeaderSegments(data, count: 21, extensionFlagOffset: 504);

            default:
                return ReadSparseMap(data);
        }
    }

    private void EndMetadata()
    {
        var padding = GetPadding(_length);
        if (_canSeek)
        {
            _position = Math.Min(_stream.Length, _position + padding);
        }
        else
        {
            _paddingToSkip = padding;
        }

        MoveTo(State.Header, RecordLength);
    }

    private void MoveTo(State state, int length)
    {
        _state = state;
        _length = length;
        if (_buffer.Length < length)
        {
            _buffer = new byte[length];
        }
    }

    private TarEntryHeader? ReadHeader(ReadOnlySpan<byte> header)
    {
        if (!header.ContainsAnyExcept((byte)0))
        {
            _state = State.Ended;
            return null;
        }

        if (!HasValidChecksum(header))
            throw Corrupted("the checksum of a header is wrong");

        _type = header[156];
        var length = ParseNumber(header.Slice(124, 12));
        if (length < 0)
            throw Corrupted("the size of an entry is negative");

        switch (_type)
        {
            case (byte)'x':
                ReadMetadata(State.ExtendedAttributes, length);
                return null;

            case (byte)'L':
                ReadMetadata(State.LongName, length);
                return null;

            case (byte)'K':
                ReadMetadata(State.LongLinkName, length);
                return null;

            // The global attributes are optional: the ones that are too large are skipped
            case (byte)'g' when length > MaxMetadataLength:
                Skip(length);
                return null;

            case (byte)'g':
                ReadMetadata(State.GlobalExtendedAttributes, length);
                return null;
        }

        _storedLength = _attributes?.Size ?? length;
        switch (_type)
        {
            case (byte)'0' or 0 or (byte)'7':
                header.CopyTo(_header);
                if (_attributes?.HasSparseMapInContent is true)
                {
                    _segments = [];
                    _mapCount = -1;
                    _mapOffset = -1;
                    _mapValue = -1;
                    MoveTo(State.SparseMap, RecordLength);
                    return null;
                }

                if (_attributes is { SparseMajorVersion: not (null or "0") })
                    throw new NotSupportedException($"The format {_attributes.SparseMajorVersion}.{_attributes.SparseMinorVersion} of a sparse file of the tar archive is not supported.");

                return CreateEntry(_attributes?.SparseSegments, _attributes?.SparseLength);

            case (byte)'S':
                header.CopyTo(_header);
                _segments = [];
                return ReadSparseHeaderSegments(header[386..], count: 4, extensionFlagOffset: 482 - 386);

            case (byte)'1' or (byte)'2' or (byte)'3' or (byte)'4' or (byte)'5' or (byte)'6':
                if (_storedLength > 0)
                    throw Corrupted("an entry that has no content has a size");

                if (_type is not ((byte)'1' or (byte)'2' or (byte)'5'))
                {
                    ClearMetadata();
                    return null;
                }

                header.CopyTo(_header);
                return CreateEntry(segments: null, sparseLength: null);

            default:
                ClearMetadata();
                Skip(_storedLength);
                return null;
        }
    }

    private void ReadMetadata(State state, long length)
    {
        if (length > MaxMetadataLength)
            throw Corrupted("a metadata entry is larger than 1 MB");

        // (an entry without content changes nothing)
        if (length > 0)
        {
            MoveTo(state, (int)length);
        }
    }

    /// <summary>Replaces the global times by the ones of a global header. The invalid attributes are ignored, so that they do not prevent from reading the entries.</summary>
    private void ReadGlobalTimes(ReadOnlySpan<byte> data)
    {
        TarExtendedAttributes attributes;
        try
        {
            attributes = TarExtendedAttributes.Parse(data, _maxMemoryUsage);
        }
        catch (InvalidDataException)
        {
            return;
        }

        // (an empty or an invalid time removes the one of the previous global headers)
        _globalModificationTime = attributes.ModificationTime is { } modificationTime ? TryGetTime(modificationTime) : _globalModificationTime;
        _globalAccessTime = attributes.AccessTime is { } accessTime ? TryGetTime(accessTime) : _globalAccessTime;
        _globalCreationTime = attributes.CreationTime is { } creationTime ? TryGetTime(creationTime) : _globalCreationTime;
    }

    private void ClearMetadata()
    {
        _longName = null;
        _longLinkName = null;
        _attributes = null;
    }

    /// <summary>Reads the segments of the GNU format, from the header or from a record that extends it.</summary>
    private TarEntryHeader? ReadSparseHeaderSegments(ReadOnlySpan<byte> data, int count, int extensionFlagOffset)
    {
        for (var i = 0; i < count; i++)
        {
            var segment = data.Slice(i * 24, 24);

            // The map ends at the first segment that is not set
            if (segment[12] is 0)
                break;

            AddSegment(new TarSparseSegment(ParseNumber(segment[..12]), ParseNumber(segment[12..])));
        }

        if (data[extensionFlagOffset] is not 0)
        {
            MoveTo(State.SparseHeaderExtension, RecordLength);
            return null;
        }

        return CreateEntry(_segments, ParseNumber(_header.AsSpan(483, 12)));
    }

    /// <summary>
    /// Reads the map of the format 1.0 of PAX, at the start of the content and padded to a record: the number of segments,
    /// then the offset and the length of each one, in decimal, each number on a line.
    /// </summary>
    private TarEntryHeader? ReadSparseMap(ReadOnlySpan<byte> data)
    {
        _storedLength -= data.Length;
        if (_storedLength < 0)
            throw Corrupted("the map of a sparse file is truncated");

        foreach (var value in data)
        {
            if (value is >= (byte)'0' and <= (byte)'9')
            {
                if (_mapValue > (long.MaxValue / 10) - 1)
                    throw Corrupted("the map of a sparse file is invalid");

                _mapValue = (Math.Max(0, _mapValue) * 10) + (value - '0');
                continue;
            }

            if (value is not (byte)'\n' || _mapValue < 0)
                throw Corrupted("the map of a sparse file is invalid");

            if (_mapCount < 0)
            {
                _mapCount = _mapValue;
            }
            else if (_mapOffset < 0)
            {
                _mapOffset = _mapValue;
            }
            else
            {
                AddSegment(new TarSparseSegment(_mapOffset, _mapValue));
                _mapOffset = -1;
            }

            _mapValue = -1;
            if (_segments!.Count == _mapCount)
                return CreateEntry(_segments, _attributes!.SparseLength ?? throw Corrupted("a sparse file has no size"));
        }

        return null;
    }

    private void AddSegment(TarSparseSegment segment) => TarSparseSegment.Add(_segments!, segment, _maxMemoryUsage);

    private TarEntryHeader CreateEntry(List<TarSparseSegment>? segments, long? sparseLength)
    {
        var length = segments is null ? _storedLength : sparseLength ?? throw Corrupted("a sparse file has no size");
        if (segments is not null)
        {
            CheckSegments(segments, length, _storedLength);
        }

        var isFile = _type is not ((byte)'1' or (byte)'2' or (byte)'5');
        var name = (isFile ? _attributes?.SparseName : null) ?? _attributes?.Path ?? _longName ?? ReadName(_header);
        var isGnu = _header.AsSpan(257).StartsWith("ustar  "u8);
        _current = new TarEntryHeader
        {
            Kind = _type switch
            {
                (byte)'1' => TarEntryKind.HardLink,
                (byte)'2' => TarEntryKind.SymbolicLink,
                (byte)'5' => TarEntryKind.Directory,

                // The V7 format has no type for the directories: their name ends with a slash
                _ => length is 0 && name is [.., '/'] ? TarEntryKind.Directory : TarEntryKind.File,
            },
            Name = name,
            LinkName = _attributes?.LinkPath ?? _longLinkName ?? ReadText(_header.AsSpan(157, 100)),
            Mode = (UnixFileMode)(ParseNumber(_header.AsSpan(100, 8)) & 0xFFF),
            ModificationTime = (_attributes?.ModificationTime is { } modificationTime ? GetTime(modificationTime) : _globalModificationTime) ?? GetTime(_header.AsSpan(136, 12)),
            AccessTime = _attributes?.AccessTime is { } accessTime ? TryGetTime(accessTime) : _globalAccessTime ?? (_attributes is null && isGnu ? TryGetTime(_header.AsSpan(345, 12)) : null),
            CreationTime = _attributes?.CreationTime is { } creationTime ? TryGetTime(creationTime) : _globalCreationTime,
            Length = length,
            StoredLength = _storedLength,
            DataOffset = _position,
            SparseMap = segments?.ToArray(),
        };
        if (!_canSeek)
        {
            _currentContent = new BoundedReadStream(_stream, _storedLength);
        }

        _segments = null;
        ClearMetadata();
        MoveTo(State.Header, RecordLength);
        return _current;
    }

    private static void CheckSegments(List<TarSparseSegment> segments, long length, long storedLength)
    {
        if (length < 0)
            throw Corrupted("the size of a sparse file is negative");

        long end = 0;
        foreach (var segment in segments)
        {
            if (segment.Offset < end || segment.Length < 0 || segment.Offset > length || segment.Length > length - segment.Offset || segment.Length > storedLength)
                throw Corrupted("the map of a sparse file is invalid");

            end = segment.End;
            storedLength -= segment.Length;
        }
    }

    private static string ReadName(ReadOnlySpan<byte> header)
    {
        // The field after the magic of ustar is the start of a long path. The GNU format has other values there
        var name = ReadText(header[..100]);
        var prefix = header[257..].StartsWith("ustar\0"u8) ? ReadText(header.Slice(345, 155)) : "";
        return prefix.Length is 0 ? name
            : prefix is [.., '/'] ? prefix + name
            : prefix + "/" + name;
    }

    private static string ReadText(ReadOnlySpan<byte> field)
    {
        var end = field.IndexOf((byte)0);
        return Encoding.UTF8.GetString(end < 0 ? field : field[..end]);
    }

    /// <summary>Compares the checksum of a header with the sum of its bytes, where the checksum counts as spaces. Some old tools add signed bytes.</summary>
    private static bool HasValidChecksum(ReadOnlySpan<byte> header)
    {
        long sum = 0;
        long signedSum = 0;
        for (var i = 0; i < header.Length; i++)
        {
            var value = i is >= 148 and < 156 ? (byte)' ' : header[i];
            sum += value;
            signedSum += (sbyte)value;
        }

        var expected = ParseNumber(header.Slice(148, 8));
        return expected == sum || expected == signedSum;
    }

    /// <summary>Parses a number: octal digits, or, when the high bit of the first byte is set, a big-endian number in base 256.</summary>
    private static long ParseNumber(ReadOnlySpan<byte> field)
    {
        long value;
        if ((field[0] & 0x80) is not 0)
        {
            // The next bit is the sign
            value = (field[0] & 0x7F) << 25 >> 25;
            foreach (var digit in field[1..])
            {
                if (value is > long.MaxValue >> 8 or < long.MinValue >> 8)
                    throw Corrupted("a number of a header is too large");

                value = (value << 8) | digit;
            }

            return value;
        }

        var end = field.IndexOf((byte)0);
        field = (end < 0 ? field : field[..end]).Trim((byte)' ');
        value = 0;
        foreach (var digit in field)
        {
            if (digit is < (byte)'0' or > (byte)'7')
                throw Corrupted("a number of a header is invalid");

            // (a field has at most 12 digits)
            value = (value << 3) | (uint)(digit - '0');
        }

        return value;
    }

    private static DateTimeOffset? GetTime(ReadOnlySpan<byte> field) => field.ContainsAnyExcept((byte)0) ? GetTime((decimal)ParseNumber(field)) : null;

    private static DateTimeOffset? GetTime(string value)
    {
        return decimal.TryParse(value, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var seconds) ? GetTime(seconds) : null;
    }

    private static DateTimeOffset GetTime(decimal seconds)
    {
        // From the start of the year 1 to the end of the year 9999: the last second can have a fraction
        if (seconds is < -62135596800m or >= 253402300800m)
            throw Corrupted("the time of an entry is out of range");

        return DateTimeOffset.UnixEpoch.AddTicks((long)(seconds * TimeSpan.TicksPerSecond));
    }

    private static DateTimeOffset? TryGetTime(string value)
    {
        try
        {
            return GetTime(value);
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    private static DateTimeOffset? TryGetTime(ReadOnlySpan<byte> field)
    {
        try
        {
            return GetTime(field);
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    private static InvalidDataException Corrupted(string message) => new("The tar archive is corrupted: " + message + ".");

    private static InvalidDataException Truncated() => new("The tar archive is truncated.");
}
