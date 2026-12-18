using System.Diagnostics.CodeAnalysis;
using Meziantou.Framework.Imaging.Internals;

namespace Meziantou.Framework.Imaging.Fuzz;

/// <summary>
/// Mutates a raw HEVC stream (<c>imaging-hevc-stream</c>: an option byte, then the byte stream) at the level of its NAL units
/// before it is wrapped: NAL units dropped, duplicated, swapped, given another type or cut; bytes of a NAL unit changed, inserted
/// or removed; access units dropped, duplicated or swapped; end of sequence, end of bitstream and access unit delimiter NAL
/// units inserted; the wrapping options changed. The cross-over brings the parameter sets of another stream, in place of those of
/// the stream or beside them, or another stream after the stream or in the middle of it (a coded video sequence of another size or
/// format).
/// </summary>
[SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "The mutations of a fuzzer need no secure randomness.")]
public sealed class HevcStreamMutator : IFuzzMutator
{
    public int Mutate(Span<byte> data, int size, int maxSize, Random random)
    {
        if (size < 2)
            return size;

        var options = data[0];
        var units = FuzzHevcStream.SplitAnnexB(data[1..size]);
        if (units.Count is 0)
            return size;

        var count = 1 + random.Next(random.Next(100) < 70 ? 2 : 5);
        for (var i = 0; i < count && units.Count > 0; i++)
        {
            switch (random.Next(10))
            {
                case 0:
                    units.RemoveAt(random.Next(units.Count));
                    break;

                case 1:
                    units.Insert(random.Next(units.Count + 1), units[random.Next(units.Count)]);
                    break;

                case 2:
                {
                    var a = random.Next(units.Count);
                    var b = random.Next(units.Count);
                    (units[a], units[b]) = (units[b], units[a]);
                    break;
                }

                case 3:
                {
                    // Access units are dropped, duplicated or change places
                    var accessUnits = FuzzHevcStream.GroupAccessUnits(units);
                    if (accessUnits.Count < 2)
                        break;

                    var a = random.Next(accessUnits.Count);
                    var b = random.Next(accessUnits.Count);
                    switch (random.Next(3))
                    {
                        case 0:
                            accessUnits.RemoveAt(a);
                            break;
                        case 1:
                            accessUnits.Insert(b, accessUnits[a]);
                            break;
                        default:
                            (accessUnits[a], accessUnits[b]) = (accessUnits[b], accessUnits[a]);
                            break;
                    }

                    units = [.. accessUnits.SelectMany(accessUnit => accessUnit)];
                    break;
                }

                case 4:
                {
                    // The stream ends at a NAL unit
                    var kept = 1 + random.Next(units.Count);
                    units.RemoveRange(kept, units.Count - kept);
                    break;
                }

                case 5:
                    // An end of sequence, an end of bitstream or an access unit delimiter NAL unit
                    units.Insert(random.Next(units.Count + 1), [(byte)(((int[])[35, 36, 36, 37])[random.Next(4)] << 1), 1, 0x50]);
                    break;

                case 6:
                {
                    // Another NAL unit type
                    var index = random.Next(units.Count);
                    var copy = units[index].ToArray();
                    if (copy.Length < 2)
                        break;

                    ReadOnlySpan<byte> types = [0, 1, 8, 9, 6, 7, 16, 17, 18, 19, 20, 21, 32, 33, 34, 36, 39, 40];
                    copy[0] = (byte)((copy[0] & 0x81) | (types[random.Next(types.Length)] << 1));
                    units[index] = copy;
                    break;
                }

                case 7:
                    // The wrapping options
                    options ^= (byte)(1 << random.Next(8));
                    break;

                default:
                {
                    // Bytes of a NAL unit are changed, inserted or removed
                    var index = random.Next(units.Count);
                    var bytes = new List<byte>(units[index]);
                    if (bytes.Count < 3)
                        break;

                    var position = 2 + random.Next(bytes.Count - 2);
                    switch (random.Next(5))
                    {
                        case 0:
                            bytes.RemoveRange(position, Math.Min(bytes.Count - position, 1 + random.Next(4)));
                            break;
                        case 1:
                            bytes.InsertRange(position, Enumerable.Range(0, 1 + random.Next(4)).Select(_ => (byte)random.Next(256)));
                            break;
                        case 2:
                            bytes.RemoveRange(position, bytes.Count - position);
                            break;
                        default:
                            bytes[position] ^= (byte)(1 << random.Next(8));
                            break;
                    }

                    units[index] = [.. bytes];
                    break;
                }
            }
        }

        return MutationHelpers.Write([options, .. FuzzHevcStream.JoinAnnexB(units)], data, size, maxSize);
    }

    public int CrossOver(ReadOnlySpan<byte> data1, ReadOnlySpan<byte> data2, Span<byte> output, Random random)
    {
        if (data1.Length < 2 || data2.Length < 2)
            return -1;

        var units = FuzzHevcStream.SplitAnnexB(data1[1..]);
        var otherUnits = FuzzHevcStream.SplitAnnexB(data2[1..]).Where(unit => unit.Length >= 2).ToList();
        if (otherUnits.Count is 0)
            return -1;

        var otherSets = otherUnits.Where(unit => FuzzHevcStream.GetNalUnitType(unit) is >= FuzzHevcStream.NalVps and <= FuzzHevcStream.NalPps).ToList();
        if (otherSets.Count > 0 && random.Next(2) == 0)
        {
            // A parameter set of another stream, in place of one of the stream or beside them
            var set = otherSets[random.Next(otherSets.Count)];
            var type = FuzzHevcStream.GetNalUnitType(set);
            var same = Enumerable.Range(0, units.Count).Where(index => units[index].Length >= 2 && FuzzHevcStream.GetNalUnitType(units[index]) == type).ToList();
            if (same.Count > 0 && random.Next(100) < 60)
            {
                units[same[random.Next(same.Count)]] = set;
            }
            else
            {
                units.Insert(random.Next(units.Count + 1), set);
            }
        }
        else
        {
            // Another stream follows the stream, or is in the middle of it, with or without an end of sequence NAL unit before it
            var position = random.Next(100) < 60 ? units.Count : random.Next(units.Count + 1);
            var inserted = otherUnits.Take(1 + random.Next(Math.Min(otherUnits.Count, 40))).ToList();
            if (random.Next(100) < 40)
            {
                inserted.Insert(0, [(byte)((random.Next(100) < 70 ? 36 : 37) << 1), 1]);
            }

            units.InsertRange(position, inserted);
        }

        byte[] result = [data1[0], .. FuzzHevcStream.JoinAnnexB(units)];
        if (result.Length > output.Length)
            return -1;

        result.CopyTo(output);
        return result.Length;
    }
}
