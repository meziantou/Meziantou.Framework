using Meziantou.Framework.Imaging.Internals;

namespace Meziantou.Framework.Imaging.Fuzz;

/// <summary>
/// The open bitstream units (OBUs) of a raw AV1 stream, with their size fields: split, joined, and wrapped into an AVIF file (a
/// still image for one temporal unit, an image sequence otherwise) whose size and configuration are those of its first sequence
/// header that parses.
/// </summary>
internal static class FuzzAv1Stream
{
    public const int SequenceHeader = 1;
    public const int TemporalDelimiter = 2;
    public const int Padding = 15;

    /// <summary>An open bitstream unit.</summary>
    /// <param name="Type">The type, from 0 to 15.</param>
    /// <param name="Extension">The extension byte (temporal and spatial layers), or <see langword="null"/>.</param>
    /// <param name="Payload">The payload.</param>
    public sealed record Unit(int Type, byte? Extension, byte[] Payload);

    /// <summary>Splits a stream into its units, or returns <see langword="null"/> when a unit has no size field or is cut.</summary>
    public static List<Unit>? Split(ReadOnlySpan<byte> data)
    {
        var units = new List<Unit>();
        var offset = 0;
        while (offset < data.Length)
        {
            var header = data[offset++];
            byte? extension = null;
            if ((header & 4) is not 0)
            {
                if (offset >= data.Length)
                    return null;

                extension = data[offset++];
            }

            if ((header & 2) is 0)
                return null;

            ulong size = 0;
            for (var i = 0; ; i++)
            {
                if (i is 8 || offset >= data.Length)
                    return null;

                var value = data[offset++];
                size |= (ulong)(value & 0x7F) << (7 * i);
                if ((value & 0x80) is 0)
                    break;
            }

            if (size > (ulong)(data.Length - offset))
                return null;

            units.Add(new Unit((header >> 3) & 15, extension, data.Slice(offset, (int)size).ToArray()));
            offset += (int)size;
        }

        return units;
    }

    /// <summary>Joins units, with size fields that match their payloads.</summary>
    public static byte[] Join(IEnumerable<Unit> units)
    {
        var result = new List<byte>();
        foreach (var unit in units)
        {
            // The forbidden and reserved bits stay clear: the decoder rejects the first and ignores the second
            result.Add((byte)((unit.Type << 3) | (unit.Extension is null ? 0 : 4) | 2));
            if (unit.Extension is { } extension)
            {
                result.Add(extension);
            }

            var size = (uint)unit.Payload.Length;
            do
            {
                var value = (byte)(size & 0x7F);
                size >>= 7;
                result.Add(size is 0 ? value : (byte)(value | 0x80));
            }
            while (size is not 0);

            result.AddRange(unit.Payload);
        }

        return [.. result];
    }

    /// <summary>Groups units into temporal units: a temporal unit starts at each temporal delimiter.</summary>
    public static List<List<Unit>> GroupTemporalUnits(IEnumerable<Unit> units)
    {
        var result = new List<List<Unit>>();
        foreach (var unit in units)
        {
            if (unit.Type is TemporalDelimiter || result.Count is 0)
            {
                result.Add([]);
            }

            result[^1].Add(unit);
        }

        return result;
    }

    /// <summary>
    /// Wraps a stream into an AVIF file, or returns <see langword="null"/> when it has no unit or is not a sequence of units. The
    /// size and the configuration of the file are those of the first sequence header that parses (64x64, 8-bit 4:2:0 without one).
    /// </summary>
    public static byte[]? Wrap(ReadOnlySpan<byte> data)
    {
        if (Split(data) is not { Count: > 0 } units)
            return null;

        var (width, height, bitDepth, subsamplingX, subsamplingY, monochrome) = (64, 64, 8, 1, 1, false);
        foreach (var unit in units)
        {
            if (unit.Type is not SequenceHeader)
                continue;

            try
            {
                var header = Av1SequenceHeader.Parse(unit.Payload, operatingPoint: 0);
                (width, height, bitDepth, subsamplingX, subsamplingY, monochrome) = (header.MaxFrameWidth, header.MaxFrameHeight, header.BitDepth, header.SubsamplingX, header.SubsamplingY, header.Monochrome);
                break;
            }
            catch (ImageException)
            {
                // A mutated header: the next one, if any
            }
        }

        var samples = GroupTemporalUnits(units).Select(Join).ToList();
        var stream = new FuzzHeifContainer.Stream(samples, width, height, FuzzHeifContainer.Av1Configuration(bitDepth, subsamplingX, subsamplingY, monochrome), "av01");
        return FuzzHeifContainer.Write(stream, alpha: null, sequence: false);
    }
}
