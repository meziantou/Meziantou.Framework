using System.Diagnostics.CodeAnalysis;

namespace Meziantou.Framework.Imaging.Fuzz;

/// <summary>
/// Mutates a raw AV1 stream (<c>imaging-av1-stream</c>) at the level of its open bitstream units, with consistent size fields,
/// so that the mutations reach what a blind mutation rarely does: units dropped, duplicated, reordered, cut, given another type
/// or another layer, inserted (padding, temporal delimiters, reserved types, metadata) or taken from another stream (the
/// cross-over), and temporal units dropped, duplicated or swapped. They exercise the order of the units the decoder accepts
/// behind an intact container.
/// </summary>
[SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "The mutations of a fuzzer need no secure randomness.")]
public sealed class Av1StreamMutator : IFuzzMutator
{
    // Reserved types included: 0, 9 to 14
    private static readonly int[] Types = [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 14, 15];

    // Padding, a temporal delimiter, a reserved type and metadata
    private static readonly int[] InsertedTypes = [FuzzAv1Stream.Padding, FuzzAv1Stream.TemporalDelimiter, 9, 5];

    public int Mutate(Span<byte> data, int size, int maxSize, Random random)
    {
        if (FuzzAv1Stream.Split(data[..size]) is not { Count: > 0 } units)
            return size;

        var count = 1 + random.Next(random.Next(100) < 70 ? 2 : 5);
        for (var i = 0; i < count && units.Count > 0; i++)
        {
            MutateUnits(units, random);
        }

        return MutationHelpers.Write(FuzzAv1Stream.Join(units), data, size, maxSize);
    }

    /// <summary>Inserts a unit of the second stream (its sequence header, a frame of another size or bit depth) into the first one.</summary>
    public int CrossOver(ReadOnlySpan<byte> data1, ReadOnlySpan<byte> data2, Span<byte> output, Random random)
    {
        if (FuzzAv1Stream.Split(data1) is not { } units || FuzzAv1Stream.Split(data2) is not { Count: > 0 } otherUnits)
            return -1;

        units.Insert(random.Next(units.Count + 1), otherUnits[random.Next(otherUnits.Count)]);
        var result = FuzzAv1Stream.Join(units);
        if (result.Length > output.Length)
            return -1;

        result.CopyTo(output);
        return result.Length;
    }

    private static void MutateUnits(List<FuzzAv1Stream.Unit> units, Random random)
    {
        var index = random.Next(units.Count);
        switch (random.Next(12))
        {
            case 0:
                units.RemoveAt(index);
                break;

            case 1:
                // A second copy, often right after the first one: a repeated sequence header, frame header or tile group
                units.Insert(random.Next(2) == 0 ? index + 1 : random.Next(units.Count + 1), units[index]);
                break;

            case 2:
            {
                var unit = units[index];
                units.RemoveAt(index);
                units.Insert(random.Next(units.Count + 1), unit);
                break;
            }

            case 3 when index + 1 < units.Count:
                (units[index], units[index + 1]) = (units[index + 1], units[index]);
                break;

            case 4:
                units[index] = units[index] with { Type = Types[random.Next(Types.Length)] };
                break;

            case 5:
                // The extension: removed, or added with any temporal and spatial layer
                units[index] = units[index] with { Extension = units[index].Extension is null ? (byte)random.Next(256) : null };
                break;

            case 6 or 7:
            {
                // The payload, often near its start, where the headers are
                var payload = units[index].Payload.ToArray();
                if (payload.Length > 0)
                {
                    var position = random.Next(random.Next(100) < 60 ? Math.Min(payload.Length, 16) : payload.Length);
                    payload[position] = random.Next(100) < 70 ? (byte)(payload[position] ^ (1 << random.Next(8))) : (byte)random.Next(256);
                    units[index] = units[index] with { Payload = payload };
                }

                break;
            }

            case 8:
                // A payload cut short or empty, with a size field that says so
                units[index] = units[index] with { Payload = units[index].Payload[..random.Next(units[index].Payload.Length + 1)] };
                break;

            case 9:
            {
                // Padding, a temporal delimiter or a unit of a reserved type, anywhere
                var type = InsertedTypes[random.Next(InsertedTypes.Length)];
                var payload = new byte[type is FuzzAv1Stream.TemporalDelimiter ? 0 : random.Next(8)];
                random.NextBytes(payload);
                units.Insert(random.Next(units.Count + 1), new FuzzAv1Stream.Unit(type, Extension: null, payload));
                break;
            }

            case 10:
                // The stream ends at a unit
                units.RemoveRange(index + 1, units.Count - index - 1);
                break;

            default:
            {
                // The temporal units of the stream: dropped, duplicated or swapped
                var temporalUnits = FuzzAv1Stream.GroupTemporalUnits(units);
                if (temporalUnits.Count < 2)
                    break;

                var a = random.Next(temporalUnits.Count);
                var b = random.Next(temporalUnits.Count);
                switch (random.Next(3))
                {
                    case 0:
                        temporalUnits.RemoveAt(a);
                        break;
                    case 1:
                        temporalUnits.Insert(b, temporalUnits[a]);
                        break;
                    default:
                        (temporalUnits[a], temporalUnits[b]) = (temporalUnits[b], temporalUnits[a]);
                        break;
                }

                units.Clear();
                units.AddRange(temporalUnits.SelectMany(temporalUnit => temporalUnit));
                break;
            }
        }
    }
}
