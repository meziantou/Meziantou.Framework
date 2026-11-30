using System.Buffers.Binary;

namespace Meziantou.Framework.Geo.Tests;

/// <summary>Writes FIT files. The fuzz targets use it too.</summary>
internal sealed class FitFileBuilder
{
    public const byte Enum = 0x00;
    public const byte SInt8 = 0x01;
    public const byte UInt8 = 0x02;
    public const byte String = 0x07;
    public const byte UInt16 = 0x84;
    public const byte SInt32 = 0x85;
    public const byte UInt32 = 0x86;

    private readonly List<byte> _data = [];
    private readonly Dictionary<int, (bool BigEndian, int[] Sizes)> _definitions = [];

    public static int Semicircles(double degrees) => (int)Math.Round(degrees * 2147483648 / 180, MidpointRounding.AwayFromZero);

    /// <summary>Adds a definition record.</summary>
    public FitFileBuilder Define(int localType, int globalNumber, (int Number, int Size, byte Type)[] fields, bool bigEndian = false, int? developerFieldSize = null)
    {
        _data.Add((byte)(0x40 | localType | (developerFieldSize is null ? 0 : 0x20)));
        _data.Add(0);
        _data.Add(bigEndian ? (byte)1 : (byte)0);
        AddInteger(globalNumber, 2, bigEndian);
        _data.Add((byte)fields.Length);
        foreach (var (number, size, type) in fields)
        {
            _data.AddRange([(byte)number, (byte)size, type]);
        }

        if (developerFieldSize is { } developerSize)
        {
            _data.AddRange([1, 0, (byte)developerSize, 0]);
        }

        _definitions[localType] = (bigEndian, [.. fields.Select(field => field.Size)]);
        return this;
    }

    /// <summary>Adds a data record: an integer or a text per field.</summary>
    public FitFileBuilder Add(int localType, params object[] values) => AddMessage((byte)localType, localType, values);

    /// <summary>Adds a data record with a compressed timestamp.</summary>
    public FitFileBuilder AddCompressed(int localType, int timeOffset, params object[] values) => AddMessage((byte)(0x80 | (localType << 5) | timeOffset), localType, values);

    /// <summary>Adds bytes as they are, such as the values of developer fields.</summary>
    public FitFileBuilder AddRaw(params byte[] data)
    {
        _data.AddRange(data);
        return this;
    }

    public byte[] Build(int headerLength = 14) => Build([.. _data], headerLength);

    /// <summary>Adds the header and the CRC to records.</summary>
    public static byte[] Build(byte[] records, int headerLength = 14)
    {
        var file = new byte[headerLength + records.Length + 2];
        file[0] = (byte)headerLength;
        file[1] = 0x10;
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(4), records.Length);
        ".FIT"u8.CopyTo(file.AsSpan(8));
        if (headerLength is 14)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(12), ComputeCrc(file.AsSpan(0, 12)));
        }

        records.CopyTo(file, headerLength);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(file.Length - 2), ComputeCrc(file.AsSpan(0, file.Length - 2)));
        return file;
    }

    // The table-driven algorithm of the FIT protocol, not the one of the reader
    private static ushort ComputeCrc(ReadOnlySpan<byte> data)
    {
        ReadOnlySpan<ushort> table = [0x0000, 0xCC01, 0xD801, 0x1400, 0xF001, 0x3C00, 0x2800, 0xE401, 0xA001, 0x6C00, 0x7800, 0xB401, 0x5000, 0x9C01, 0x8801, 0x4400];
        ushort crc = 0;
        foreach (var value in data)
        {
            crc = (ushort)((crc >> 4) ^ table[crc & 0xF] ^ table[value & 0xF]);
            crc = (ushort)((crc >> 4) ^ table[crc & 0xF] ^ table[value >> 4]);
        }

        return crc;
    }

    private FitFileBuilder AddMessage(byte header, int localType, object[] values)
    {
        _data.Add(header);
        var (bigEndian, sizes) = _definitions[localType];
        for (var i = 0; i < values.Length; i++)
        {
            if (values[i] is string text)
            {
                var bytes = new byte[sizes[i]];
                System.Text.Encoding.UTF8.GetBytes(text).CopyTo(bytes, 0);
                _data.AddRange(bytes);
            }
            else
            {
                AddInteger(Convert.ToInt64(values[i], System.Globalization.CultureInfo.InvariantCulture), sizes[i], bigEndian);
            }
        }

        return this;
    }

    private void AddInteger(long value, int size, bool bigEndian)
    {
        for (var i = 0; i < size; i++)
        {
            _data.Add((byte)(value >> (8 * (bigEndian ? size - 1 - i : i))));
        }
    }

    /// <summary>A run in two segments, with a session and the common fields.</summary>
    public static byte[] CreateActivity()
    {
        const uint Start = 1_000_000_000;
        return new FitFileBuilder()
            .Define(0, 0, [(0, 1, Enum)])
            .Add(0, 4)
            .Define(1, 20, [(253, 4, UInt32), (0, 4, SInt32), (1, 4, SInt32), (2, 2, UInt16), (3, 1, UInt8), (4, 1, UInt8), (5, 4, UInt32), (6, 2, UInt16), (7, 2, UInt16), (13, 1, SInt8)])
            .Add(1, Start, Semicircles(48.85), Semicircles(2.35), (35 + 500) * 5, 120, 80, 0, 2500, 210, -2)
            .Add(1, Start + 1, Semicircles(48.86), Semicircles(2.36), (36 + 500) * 5, 0xFF, 81, 100_00, 0xFFFF, 0xFFFF, 0x7F)
            .Define(2, 21, [(253, 4, UInt32), (0, 1, Enum), (1, 1, Enum)])
            .Add(2, Start + 2, 0, 4)
            .Add(1, Start + 60, 0x7FFFFFFF, 0x7FFFFFFF, 0xFFFF, 130, 0xFF, 0xFFFFFFFF, 0xFFFF, 0xFFFF, 0x7F)
            .Add(1, Start + 61, Semicircles(-48.87), Semicircles(-2.37), 0xFFFF, 0xFF, 0xFF, 0xFFFFFFFF, 0xFFFF, 0xFFFF, 0x7F)
            .Define(3, 18, [(253, 4, UInt32), (2, 4, UInt32), (5, 1, Enum)])
            .Add(3, Start + 62, Start, 1)
            .Build();
    }

    /// <summary>A big-endian course, with a course point, enhanced altitudes and compressed timestamps.</summary>
    public static byte[] CreateCourse()
    {
        const uint Start = 1_000_000_030; // 30 modulo 32 is 30
        return new FitFileBuilder()
            .Define(0, 31, [(4, 1, Enum), (5, 16, String)], bigEndian: true)
            .Add(0, 2, "Col d'Èze")
            .Define(1, 32, [(1, 4, UInt32), (2, 4, SInt32), (3, 4, SInt32), (6, 8, String)], bigEndian: true)
            .Add(1, Start, Semicircles(43.7), Semicircles(7.3), "Summit")
            .Define(2, 20, [(253, 4, UInt32), (0, 4, SInt32), (1, 4, SInt32), (78, 4, UInt32), (73, 4, UInt32), (4, 1, UInt8), (53, 1, UInt8)], bigEndian: true)
            .Add(2, Start, Semicircles(43.7), Semicircles(7.3), (507 + 500) * 5, 5250, 90, 64)
            .Define(3, 20, [(0, 4, SInt32), (1, 4, SInt32)], bigEndian: true)
            .AddCompressed(3, (int)((Start + 1) % 32), Semicircles(43.71), Semicircles(7.31))
            .AddCompressed(3, (int)((Start + 4) % 32), Semicircles(43.72), Semicircles(7.32))
            .Build(headerLength: 12);
    }
}
