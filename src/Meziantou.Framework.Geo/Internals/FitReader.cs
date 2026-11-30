using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace Meziantou.Framework.Geo.Internals;

/// <summary>
/// Reads the messages of FIT files. A file is a header, records and a CRC. A definition record gives the fields of a local
/// message type, and a data record is the values of the fields of its local message type.
/// </summary>
internal sealed class FitReader
{
    private const int RecordMessage = 20;
    private const int SessionMessage = 18;
    private const int EventMessage = 21;
    private const int CourseMessage = 31;
    private const int CoursePointMessage = 32;
    private const int TimestampField = 253;

    // The times before this number of seconds are relative to the start of the device
    private const uint MinimumAbsoluteTime = 0x10000000;

    // The size of the base types, by number: enum, sint8, uint8, sint16, uint16, sint32, uint32, string, float32, float64,
    // uint8z, uint16z, uint32z, byte, sint64, uint64, uint64z
    private static ReadOnlySpan<byte> BaseTypeSizes => [1, 1, 1, 2, 2, 4, 4, 1, 4, 8, 1, 2, 4, 1, 8, 8, 8];

    private static readonly DateTimeOffset Epoch = new(1989, 12, 31, 0, 0, 0, TimeSpan.Zero);

    private readonly Definition?[] _definitions = new Definition?[16];
    private readonly List<Record> _records = [];
    private readonly List<Session> _sessions = [];
    private readonly List<GeoFeature> _coursePoints = [];
    private uint _lastTimestamp;
    private bool _startsSegment = true;
    private string? _courseName;
    private string? _courseSport;

    public static GeoFeatureCollection Read(ReadOnlySpan<byte> data)
    {
        var collection = new GeoFeatureCollection();
        do
        {
            new FitReader().ReadFile(ref data, collection);
        }
        while (!data.IsEmpty);

        return collection;
    }

    private void ReadFile(ref ReadOnlySpan<byte> data, GeoFeatureCollection collection)
    {
        if (data.Length < 12)
            throw new FormatException("The data is too short for the header of a FIT file.");

        var headerLength = data[0];
        if (headerLength is not (12 or 14) || data.Length < headerLength || !data.Slice(8, 4).SequenceEqual(".FIT"u8))
            throw new FormatException("The data does not start with the header of a FIT file.");

        // The CRC of the header is optional: 0 when it is not computed
        if (headerLength is 14 && BinaryPrimitives.ReadUInt16LittleEndian(data[12..]) is not 0 and var headerCrc && headerCrc != ComputeCrc(data[..12]))
            throw new FormatException("The CRC of the header of the FIT file is not valid.");

        var dataLength = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
        if (dataLength > data.Length - headerLength - 2)
            throw new FormatException("The FIT file is truncated.");

        var end = headerLength + (int)dataLength;
        if (BinaryPrimitives.ReadUInt16LittleEndian(data[end..]) != ComputeCrc(data[..end]))
            throw new FormatException("The CRC of the FIT file is not valid.");

        ReadRecords(data[headerLength..end]);
        AddFeatures(collection);
        data = data[(end + 2)..];
    }

    private void ReadRecords(ReadOnlySpan<byte> data)
    {
        while (!data.IsEmpty)
        {
            var header = Take(ref data, 1)[0];
            if ((header & 0x80) is not 0)
            {
                // A compressed timestamp: the low 5 bits of the time, which rolls over every 32 seconds
                var offset = (uint)header & 0x1F;
                _lastTimestamp = unchecked((_lastTimestamp & ~0x1Fu) + offset + (offset < (_lastTimestamp & 0x1F) ? 0x20u : 0));
                ReadMessage(ref data, (header >> 5) & 3, _lastTimestamp);
            }
            else if ((header & 0x40) is not 0)
            {
                ReadDefinition(ref data, header & 0x0F, hasDeveloperFields: (header & 0x20) is not 0);
            }
            else
            {
                ReadMessage(ref data, header & 0x0F, timestamp: null);
            }
        }
    }

    private static ReadOnlySpan<byte> Take(ref ReadOnlySpan<byte> data, int length)
    {
        if (length > data.Length)
            throw new FormatException("A record of the FIT file is truncated.");

        var result = data[..length];
        data = data[length..];
        return result;
    }

    private void ReadDefinition(ref ReadOnlySpan<byte> data, int localType, bool hasDeveloperFields)
    {
        var header = Take(ref data, 5);
        var isBigEndian = header[1] is not 0;
        var globalNumber = isBigEndian ? BinaryPrimitives.ReadUInt16BigEndian(header[2..]) : BinaryPrimitives.ReadUInt16LittleEndian(header[2..]);
        var fieldCount = header[4];
        var fieldData = Take(ref data, fieldCount * 3);
        var fields = new Field[fieldCount];
        var length = 0;
        for (var i = 0; i < fields.Length; i++)
        {
            fields[i] = new Field(fieldData[i * 3], length, fieldData[(i * 3) + 1], fieldData[(i * 3) + 2]);
            length += fields[i].Length;
        }

        if (hasDeveloperFields)
        {
            // The developer fields are skipped
            var developerData = Take(ref data, Take(ref data, 1)[0] * 3);
            for (var i = 1; i < developerData.Length; i += 3)
            {
                length += developerData[i];
            }
        }

        _definitions[localType] = new Definition(globalNumber, isBigEndian, fields, length);
    }

    private void ReadMessage(ref ReadOnlySpan<byte> data, int localType, uint? timestamp)
    {
        var definition = _definitions[localType] ?? throw new FormatException($"A record of the FIT file has the local message type {localType}, which is not defined.");
        var message = new Message(definition, Take(ref data, definition.Length));

        // The next compressed timestamps are relative to the timestamp of any message
        if (timestamp is null && message.GetInteger(TimestampField) is { } value)
        {
            timestamp = (uint)value;
            _lastTimestamp = timestamp.Value;
        }

        switch (definition.GlobalNumber)
        {
            case RecordMessage:
                ReadRecord(message, timestamp);
                break;

            case SessionMessage:
                _sessions.Add(new Session(GetTime(message.GetInteger(2)), GetSport(message.GetInteger(5))));
                break;

            case EventMessage:
                // The timer (0) stops: stop, stop all, stop and disable, stop and disable all
                if (message.GetInteger(0) is 0 && message.GetInteger(1) is 1 or 4 or 8 or 9)
                {
                    _startsSegment = true;
                }

                break;

            case CourseMessage:
                _courseSport = GetSport(message.GetInteger(4)) ?? _courseSport;
                _courseName = message.GetText(5) ?? _courseName;
                break;

            case CoursePointMessage:
                ReadCoursePoint(message, timestamp);
                break;
        }
    }

    private void ReadRecord(Message message, uint? timestamp)
    {
        if (message.GetPosition(0, 1) is not { } position)
            return;

        var altitude = message.GetNumber(78) ?? message.GetNumber(2);
        position = position with { Altitude = altitude / 5 - 500, Time = GetTime(timestamp) };
        var cadence = message.GetNumber(4);
        _records.Add(new Record(
            position,
            _startsSegment,
            HeartRate: message.GetNumber(3),
            Cadence: cadence + ((message.GetNumber(53) ?? 0) / 128),
            Distance: message.GetNumber(5) / 100,
            Speed: (message.GetNumber(73) ?? message.GetNumber(6)) / 1000,
            Power: message.GetNumber(7),
            Temperature: message.GetNumber(13)));
        _startsSegment = false;
    }

    private void ReadCoursePoint(Message message, uint? timestamp)
    {
        if (message.GetPosition(2, 3) is not { } position)
            return;

        var properties = new Dictionary<string, object?>(StringComparer.Ordinal) { [Gpx.TypePropertyName] = "wpt" };
        var time = GetTime(message.GetInteger(1) ?? timestamp);
        if (time is not null)
        {
            properties["time"] = time;
        }

        if (message.GetText(6) is { } name)
        {
            properties["name"] = name;
        }

        _coursePoints.Add(new GeoFeature(new GeoPoint(position with { Time = time }), properties));
    }

    private void AddFeatures(GeoFeatureCollection collection)
    {
        if (_courseName is not null)
        {
            collection.Name = _courseName;
        }

        // The sessions are sorted by their start; the ones without a start come first
        var sessions = _sessions.OrderBy(session => session.Start ?? DateTimeOffset.MinValue).ToArray();
        if (sessions.Length is 0)
        {
            sessions = [new Session(Start: null, _courseSport)];
        }

        var builders = new TrackBuilder?[sessions.Length];
        var current = 0;
        var previous = -1;
        foreach (var record in _records)
        {
            if (record.Position.Time is { } time)
            {
                current = FindSession(sessions, time);
            }

            (builders[current] ??= new TrackBuilder()).Add(record, startsSegment: record.StartsSegment || current != previous);
            previous = current;
        }

        for (var i = 0; i < sessions.Length; i++)
        {
            if (builders[i] is not { } builder)
                continue;

            var properties = new Dictionary<string, object?>(StringComparer.Ordinal) { [Gpx.TypePropertyName] = "trk" };
            if (_courseName is not null)
            {
                properties["name"] = _courseName;
            }

            if (sessions[i].Sport is { } sport)
            {
                properties["type"] = sport;
            }

            collection.Add(builder.Build(properties));
        }

        foreach (var point in _coursePoints)
        {
            collection.Add(point);
        }
    }

    // The last session that starts before the time, or the first one. A file can hold many sessions and records: no scan.
    private static int FindSession(Session[] sessions, DateTimeOffset time)
    {
        var low = 0;
        var high = sessions.Length - 1;
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            if ((sessions[middle].Start ?? DateTimeOffset.MinValue) <= time)
            {
                low = middle;
            }
            else
            {
                high = middle - 1;
            }
        }

        return low;
    }

    private static DateTimeOffset? GetTime(long? seconds) => seconds is >= MinimumAbsoluteTime and <= uint.MaxValue and var value ? Epoch.AddSeconds(value) : null;

    private static string? GetSport(long? sport) => sport switch
    {
        null => null,
        0 => "generic",
        1 => "running",
        2 => "cycling",
        3 => "transition",
        4 => "fitness_equipment",
        5 => "swimming",
        10 => "training",
        11 => "walking",
        12 => "cross_country_skiing",
        13 => "alpine_skiing",
        14 => "snowboarding",
        15 => "rowing",
        16 => "mountaineering",
        17 => "hiking",
        18 => "multisport",
        19 => "paddling",
        { } value => value.ToString(CultureInfo.InvariantCulture),
    };

    // CRC-16 (ARC)
    internal static ushort ComputeCrc(ReadOnlySpan<byte> data)
    {
        var crc = 0;
        foreach (var value in data)
        {
            crc ^= value;
            for (var i = 0; i < 8; i++)
            {
                crc = (crc & 1) is 0 ? crc >> 1 : (crc >> 1) ^ 0xA001;
            }
        }

        return (ushort)crc;
    }

    private sealed record Definition(int GlobalNumber, bool IsBigEndian, Field[] Fields, int Length);

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Field(byte Number, int Offset, byte Length, byte BaseType);

    private sealed record Session(DateTimeOffset? Start, string? Sport);

    private sealed record Record(GeoPosition Position, bool StartsSegment, double? HeartRate, double? Cadence, double? Distance, double? Speed, double? Power, double? Temperature);

    /// <summary>The values of a data record.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly ref struct Message(Definition definition, ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> _data = data;

        /// <summary>Gets the first value of an integer field, or <see langword="null"/> when the field is missing or has the invalid value of its type.</summary>
        public long? GetInteger(int number)
        {
            if (!TryGetField(number, out var field, out var value))
                return null;

            var isBigEndian = definition.IsBigEndian;
            switch (field.BaseType & 0x1F)
            {
                case 0 or 2 or 13:
                    return value[0] is 0xFF ? null : value[0];
                case 1:
                    return (sbyte)value[0] is sbyte.MaxValue ? null : (sbyte)value[0];
                case 3:
                    var int16 = isBigEndian ? BinaryPrimitives.ReadInt16BigEndian(value) : BinaryPrimitives.ReadInt16LittleEndian(value);
                    return int16 is short.MaxValue ? null : int16;
                case 4:
                    var uint16 = isBigEndian ? BinaryPrimitives.ReadUInt16BigEndian(value) : BinaryPrimitives.ReadUInt16LittleEndian(value);
                    return uint16 is ushort.MaxValue ? null : uint16;
                case 5:
                    var int32 = isBigEndian ? BinaryPrimitives.ReadInt32BigEndian(value) : BinaryPrimitives.ReadInt32LittleEndian(value);
                    return int32 is int.MaxValue ? null : int32;
                case 6:
                    var uint32 = isBigEndian ? BinaryPrimitives.ReadUInt32BigEndian(value) : BinaryPrimitives.ReadUInt32LittleEndian(value);
                    return uint32 is uint.MaxValue ? null : uint32;
                case 10:
                    return value[0] is 0 ? null : value[0];
                case 11:
                    var uint16z = isBigEndian ? BinaryPrimitives.ReadUInt16BigEndian(value) : BinaryPrimitives.ReadUInt16LittleEndian(value);
                    return uint16z is 0 ? null : uint16z;
                case 12:
                    var uint32z = isBigEndian ? BinaryPrimitives.ReadUInt32BigEndian(value) : BinaryPrimitives.ReadUInt32LittleEndian(value);
                    return uint32z is 0 ? null : uint32z;
                case 14:
                    var int64 = isBigEndian ? BinaryPrimitives.ReadInt64BigEndian(value) : BinaryPrimitives.ReadInt64LittleEndian(value);
                    return int64 is long.MaxValue ? null : int64;
                case 15 or 16:
                    // The invalid values are 0xFF..FF and 0: the fields of 64 bits read here are never above long.MaxValue
                    var uint64 = isBigEndian ? BinaryPrimitives.ReadUInt64BigEndian(value) : BinaryPrimitives.ReadUInt64LittleEndian(value);
                    return uint64 > long.MaxValue || (uint64 is 0 && (field.BaseType & 0x1F) is 16) ? null : (long)uint64;
                default:
                    return null;
            }
        }

        /// <summary>Gets the first value of a number field, or <see langword="null"/> when the field is missing or has the invalid value of its type.</summary>
        public double? GetNumber(int number)
        {
            if (!TryGetField(number, out var field, out var value))
                return null;

            double result;
            switch (field.BaseType & 0x1F)
            {
                case 8:
                    result = definition.IsBigEndian ? BinaryPrimitives.ReadSingleBigEndian(value) : BinaryPrimitives.ReadSingleLittleEndian(value);
                    break;
                case 9:
                    result = definition.IsBigEndian ? BinaryPrimitives.ReadDoubleBigEndian(value) : BinaryPrimitives.ReadDoubleLittleEndian(value);
                    break;
                default:
                    return GetInteger(number);
            }

            return double.IsFinite(result) ? result : null;
        }

        /// <summary>Gets a text field, or <see langword="null"/> when the field is missing or empty.</summary>
        public string? GetText(int number)
        {
            if (!TryGetField(number, out var field, out var value) || (field.BaseType & 0x1F) is not 7)
                return null;

            var end = value.IndexOf((byte)0);
            var text = Encoding.UTF8.GetString(end < 0 ? value : value[..end]);

            // The control characters, which cannot be written to XML, are not valid in a name
            text = string.Concat(text.Where(c => !char.IsControl(c) && c is not ('\uFFFE' or '\uFFFF')));
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }

        /// <summary>Gets the position of two fields in semicircles: 2^31 semicircles are 180 degrees.</summary>
        public GeoPosition? GetPosition(int latitudeNumber, int longitudeNumber)
        {
            if (GetInteger(latitudeNumber) is not { } latitude || GetInteger(longitudeNumber) is not { } longitude)
                return null;

            const double DegreesPerSemicircle = 180.0 / 2147483648;
            var position = new GeoPosition(longitude * DegreesPerSemicircle, latitude * DegreesPerSemicircle);
            return Math.Abs(position.Latitude) <= 90 && Math.Abs(position.Longitude) <= 180 ? position : null;
        }

        private bool TryGetField(int number, out Field field, out ReadOnlySpan<byte> value)
        {
            foreach (var item in definition.Fields)
            {
                if (item.Number != number)
                    continue;

                // A field whose size is not a multiple of the size of its type is an array of bytes, which no field read here is
                field = item;
                value = _data.Slice(item.Offset, item.Length);
                var type = item.BaseType & 0x1F;
                return type < BaseTypeSizes.Length && item.Length >= BaseTypeSizes[type] && item.Length % BaseTypeSizes[type] is 0;
            }

            field = default;
            value = default;
            return false;
        }
    }

    private sealed class TrackBuilder
    {
        private readonly GeoPositionDataBuilder _data = new();
        private readonly List<List<GeoPosition>> _lines = [];

        public void Add(Record record, bool startsSegment)
        {
            if (startsSegment || _lines.Count is 0)
            {
                _lines.Add([]);
            }

            _lines[^1].Add(record.Position);
            _data.Set(GeoPositionData.HeartRate, record.HeartRate);
            _data.Set(GeoPositionData.Cadence, record.Cadence);
            _data.Set(GeoPositionData.Distance, record.Distance);
            _data.Set(GeoPositionData.Speed, record.Speed);
            _data.Set(GeoPositionData.Power, record.Power);
            _data.Set(GeoPositionData.Temperature, record.Temperature);
            _data.MoveNext();
        }

        public GeoFeature Build(Dictionary<string, object?> properties) => new(new GeoMultiLineString(_lines.Select(line => new GeoLineString(line))), properties) { PositionData = _data.Build() };
    }
}
