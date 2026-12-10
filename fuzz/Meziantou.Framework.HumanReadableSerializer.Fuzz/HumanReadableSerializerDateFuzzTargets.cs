using System.Buffers.Binary;
using System.Globalization;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.HumanReadable;

namespace Meziantou.Framework.HumanReadableSerializerFuzz;

/// <summary>
/// Serializes a <see cref="DateTime"/> of each kind or a <see cref="DateTimeOffset"/>, and checks the output against the custom
/// format "yyyy-MM-dd'T'HH:mm:ss[.fffffff]" followed by "Z" (Utc) or the offset (Local and <see cref="DateTimeOffset"/>).
/// </summary>
public static class HumanReadableSerializerDateFuzzTargets
{
    private const byte WholeSecondFlag = 0x80;
    private const int MaxOffsetMinutes = 14 * 60;

    public static IReadOnlyList<FuzzTarget> All { get; } =
    [
        new("human-readable-serializer-date", SerializeDate) { Seeds = GetSeeds },
    ];

    /// <summary>
    /// The input is an option byte (bits 0-1: Utc, Local, Unspecified or <see cref="DateTimeOffset"/>; bit 7: remove the fraction of second),
    /// the ticks (8 bytes, little endian), then the offset in minutes (2 bytes, little endian).
    /// </summary>
    private static void SerializeDate(ReadOnlySpan<byte> data)
    {
        var options = FuzzInput.ReadByte(ref data);
        var ticks = (long)(ReadUInt64(ref data) % (ulong)(DateTime.MaxValue.Ticks + 1));
        if ((options & WholeSecondFlag) != 0)
        {
            ticks -= ticks % TimeSpan.TicksPerSecond;
        }

        var hasFraction = ticks % TimeSpan.TicksPerSecond != 0;
        string output;
        string expected;
        switch (options & 3)
        {
            case 0:
                var utc = new DateTime(ticks, DateTimeKind.Utc);
                output = HumanReadableSerializer.Serialize(utc);
                expected = utc.ToString(hasFraction ? "yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'" : "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
                break;

            case 1:
                var local = new DateTime(ticks, DateTimeKind.Local);
                output = HumanReadableSerializer.Serialize(local);
                expected = local.ToString(hasFraction ? "yyyy-MM-dd'T'HH:mm:ss.fffffffzzz" : "yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);
                break;

            case 2:
                var unspecified = new DateTime(ticks, DateTimeKind.Unspecified);
                output = HumanReadableSerializer.Serialize(unspecified);
                expected = unspecified.ToString(hasFraction ? "yyyy-MM-dd'T'HH:mm:ss.fffffff" : "yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);
                break;

            default:
                var offset = TimeSpan.FromMinutes((ReadUInt16(ref data) % ((2 * MaxOffsetMinutes) + 1)) - MaxOffsetMinutes);
                var utcTicks = ticks - offset.Ticks;
                if (utcTicks < 0 || utcTicks > DateTime.MaxValue.Ticks)
                    return;

                var dateTimeOffset = new DateTimeOffset(ticks, offset);
                output = HumanReadableSerializer.Serialize(dateTimeOffset);
                expected = dateTimeOffset.ToString(hasFraction ? "yyyy-MM-dd'T'HH:mm:ss.fffffffzzz" : "yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);
                break;
        }

        FuzzAssert.Equal(expected, output, "The date is not written in the expected format");
    }

    private static ulong ReadUInt64(ref ReadOnlySpan<byte> data)
    {
        Span<byte> bytes = stackalloc byte[sizeof(ulong)];
        for (var i = 0; i < bytes.Length; i++)
        {
            bytes[i] = FuzzInput.ReadByte(ref data);
        }

        return BinaryPrimitives.ReadUInt64LittleEndian(bytes);
    }

    private static ushort ReadUInt16(ref ReadOnlySpan<byte> data)
    {
        var low = FuzzInput.ReadByte(ref data);
        var high = FuzzInput.ReadByte(ref data);
        return (ushort)(low | (high << 8));
    }

    private static IEnumerable<FuzzSeed> GetSeeds()
    {
        // The dates of the unit tests
        var dateTimes = new[]
        {
            new DateTime(2123, 4, 5, 6, 7, 8, DateTimeKind.Unspecified),
            new DateTime(2123, 4, 5, 6, 7, 8, 9, DateTimeKind.Unspecified),
            new DateTime(2123, 4, 5, 6, 7, 8, DateTimeKind.Unspecified).AddTicks(1),
            new DateTime(2123, 4, 5, 6, 7, 8, DateTimeKind.Unspecified).AddTicks(5000),
            new DateTime(2123, 4, 5, 6, 7, 8, DateTimeKind.Unspecified).AddTicks(1234567),
            new DateTime(2000, 1, 2, 3, 4, 5, DateTimeKind.Unspecified),
            new DateTime(1, 1, 1, 14, 0, 0, DateTimeKind.Unspecified),
            new DateTime(9999, 12, 31, 9, 59, 59, DateTimeKind.Unspecified),
            new DateTime(9999, 12, 31, 23, 59, 59, DateTimeKind.Unspecified),
            DateTime.MinValue,
            DateTime.MaxValue,
        };

        var offsets = new short[] { 0, 5 * 60, -5 * 60, -(9 * 60) - 30, MaxOffsetMinutes, -MaxOffsetMinutes };
        for (var i = 0; i < dateTimes.Length; i++)
        {
            for (var kind = 0; kind < 3; kind++)
            {
                yield return new FuzzSeed(FormattableString.Invariant($"date-{i}-kind-{kind}"), CreateSeed((byte)kind, dateTimes[i].Ticks, 0));
            }

            foreach (var offset in offsets)
            {
                yield return new FuzzSeed(FormattableString.Invariant($"date-{i}-offset-{offset}"), CreateSeed(3, dateTimes[i].Ticks, offset));
            }
        }
    }

    private static byte[] CreateSeed(byte options, long ticks, short offsetMinutes)
    {
        var result = new byte[1 + sizeof(long) + sizeof(short)];
        result[0] = options;
        BinaryPrimitives.WriteInt64LittleEndian(result.AsSpan(1), ticks);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(1 + sizeof(long)), (ushort)(offsetMinutes + MaxOffsetMinutes));
        return result;
    }
}
