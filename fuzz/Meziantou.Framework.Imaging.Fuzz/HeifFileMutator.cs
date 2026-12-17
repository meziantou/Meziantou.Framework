using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using Meziantou.Framework.Imaging.Internals;

namespace Meziantou.Framework.Imaging.Fuzz;

/// <summary>
/// Mutates a file of the HEIF family (<c>imaging-heic</c>, <c>imaging-avif</c>) in place, so that the offsets and the sizes of
/// the container stay valid: the HEVC NAL units of the media data (the slice segment data behind an intact slice segment header,
/// the header, the parameter sets, the SEI messages, the types, the layers, the lengths, two NAL units that change places, a NAL
/// unit that takes the place of another one, the end of the file at a NAL unit), the decoder configuration record, the fields of
/// the tables of the container (sample sizes, times, offsets, image sizes, grids), or the bytes of the media data of an AVIF file
/// (often near the start of an item, where the headers of the bitstream are). The cross-over puts a parameter set of another
/// file in place of a NAL unit.
/// </summary>
[SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "The mutations of a fuzzer need no secure randomness.")]
public sealed class HeifFileMutator : IFuzzMutator
{
    private static readonly string[] TableBoxes =
    [
        "stts", "ctts", "stsz", "stz2", "stsc", "stco", "co64", "stss", "elst", "tkhd", "mdhd", "mvhd", "stsd", "ispe", "clap", "pixi", "irot", "imir", "auxC", "auxi", "colr",
        "iloc", "iinf", "infe", "ipma", "pitm", "iref", "idat", "hvcC", "av1C", "tref", "hdlr", "ftyp", "ccst", "cslg", "grid",
    ];

    // A configuration of the parsers of the slice segment headers
    private static readonly ImageConfiguration Configuration = new();

    public int Mutate(Span<byte> data, int size, int maxSize, Random random)
    {
        var input = data[..size].ToArray();
        if (!FuzzHeifContainer.IsIsoBaseMedia(input))
            return size;

        var choice = random.Next(100);
        byte[]? result;
        if (FuzzHeifContainer.HasHevcConfiguration(input) && choice < 60)
        {
            result = MutateNalUnits(input, random);
        }
        else if (choice < 80)
        {
            result = MutateBoxes(input, random);
        }
        else
        {
            result = MutateMediaData(input, random);
        }

        return result is null ? size : MutationHelpers.Write(result, data, size, maxSize);
    }

    public int CrossOver(ReadOnlySpan<byte> data1, ReadOnlySpan<byte> data2, Span<byte> output, Random random)
    {
        var result = data1.ToArray();
        var units = FuzzHeifContainer.FindNalUnits(result);
        var otherSets = new List<FuzzHeifContainer.NalUnit>();
        foreach (var unit in FuzzHeifContainer.FindNalUnits(data2))
        {
            if (GetNalUnitType(data2, unit) is >= FuzzHevcStream.NalVps and <= FuzzHevcStream.NalPps)
            {
                otherSets.Add(unit);
            }
        }

        if (units.Count is 0 || otherSets.Count is 0 || result.Length > output.Length)
            return -1;

        var other = otherSets[random.Next(otherSets.Count)];
        if (!Replace(result, units[random.Next(units.Count)], data2.Slice(other.Offset, other.Length)))
            return -1;

        result.CopyTo(output);
        return result.Length;
    }

    /// <summary>Changes NAL units in place: the offsets and the sizes of the container stay those of the file.</summary>
    private static byte[]? MutateNalUnits(byte[] input, Random random)
    {
        var units = FuzzHeifContainer.FindNalUnits(input);
        if (units.Count is 0)
            return null;

        var result = input.ToArray();
        var slices = units.Where(unit => GetNalUnitType(result, unit) < 32 && unit.Length > 3).ToList();
        var parameterSets = units.Where(unit => GetNalUnitType(result, unit) is >= 32 and <= 34 && unit.Length > 3).ToList();
        var messages = units.Where(unit => GetNalUnitType(result, unit) is 39 or 40 && unit.Length > 3).ToList();
        var count = 1 + random.Next(random.Next(100) < 70 ? 2 : 6);
        for (var i = 0; i < count; i++)
        {
            switch (random.Next(19))
            {
                case < 8 when slices.Count > 0:
                {
                    // The slice segment data, behind the header of the slice segment
                    var unit = slices[random.Next(slices.Count)];
                    var start = Math.Min(unit.Length - 1, GetSliceDataOffset(result, unit, units));
                    MutationHelpers.MutateBytes(random, result, unit.Offset + start, unit.Length - start, nearStart: random.Next(100) < 30);
                    break;
                }

                case < 10 when slices.Count > 0:
                {
                    // The slice segment header
                    var unit = slices[random.Next(slices.Count)];
                    MutationHelpers.MutateBytes(random, result, unit.Offset + 2, Math.Min(unit.Length - 2, 2 + random.Next(12)), nearStart: false);
                    break;
                }

                case < 12 when parameterSets.Count > 0:
                {
                    var unit = parameterSets[random.Next(parameterSets.Count)];
                    MutationHelpers.MutateBytes(random, result, unit.Offset + 2, unit.Length - 2, nearStart: false);
                    break;
                }

                case 12 when messages.Count > 0:
                {
                    var unit = messages[random.Next(messages.Count)];
                    MutationHelpers.MutateBytes(random, result, unit.Offset + 2, unit.Length - 2, nearStart: random.Next(100) < 60);
                    break;
                }

                case 13:
                {
                    // Another NAL unit type: a slice segment of another kind of picture, an end of sequence, a reserved type
                    var unit = units[random.Next(units.Count)];
                    ReadOnlySpan<byte> types = [0, 1, 8, 9, 6, 7, 16, 17, 18, 19, 20, 21, 22, 32, 33, 34, 35, 36, 37, 38, 39, 40, 41, 48, 63];
                    result[unit.Offset] = (byte)((result[unit.Offset] & 0x81) | (types[random.Next(types.Length)] << 1));
                    break;
                }

                case 14:
                {
                    // The layer and the temporal sub-layer of a NAL unit
                    var unit = units[random.Next(units.Count)];
                    result[unit.Offset + 1] = random.Next(2) == 0 ? (byte)(1 + random.Next(7)) : (byte)random.Next(256);
                    break;
                }

                case 15 when units.Count > 1:
                {
                    // Two NAL units that follow each other change places
                    var index = random.Next(units.Count - 1);
                    var first = units[index];
                    var second = units[index + 1];
                    if (second.LengthOffset != first.Offset + first.Length)
                        break;

                    var a = result.AsSpan(first.LengthOffset, first.LengthSize + first.Length).ToArray();
                    var b = result.AsSpan(second.LengthOffset, second.LengthSize + second.Length).ToArray();
                    b.CopyTo(result.AsSpan(first.LengthOffset));
                    a.CopyTo(result.AsSpan(first.LengthOffset + b.Length));
                    units[index] = new FuzzHeifContainer.NalUnit(first.LengthOffset, second.LengthSize, second.Length);
                    units[index + 1] = new FuzzHeifContainer.NalUnit(first.LengthOffset + b.Length, first.LengthSize, first.Length);
                    break;
                }

                case 16:
                {
                    // A NAL unit takes the place of another one
                    var other = units[random.Next(units.Count)];
                    Replace(result, units[random.Next(units.Count)], input.AsSpan(other.Offset, other.Length));
                    break;
                }

                case 17:
                {
                    // The length of a NAL unit
                    var unit = units[random.Next(units.Count)];
                    var value = random.Next(4) switch
                    {
                        0 => unit.Length - 1,
                        1 => unit.Length + 1,
                        2 => (int)Math.Min(MutationHelpers.InterestingValues[random.Next(MutationHelpers.InterestingValues.Length)], int.MaxValue),
                        _ => random.Next(Math.Max(1, unit.Length * 2)),
                    };
                    WriteLength(result, unit.LengthOffset, unit.LengthSize, value);
                    break;
                }

                case 18:
                {
                    // The file ends at a NAL unit
                    var unit = units[random.Next(units.Count)];
                    return result.AsSpan(0, random.Next(2) == 0 ? unit.LengthOffset : unit.Offset + Math.Min(unit.Length, 2)).ToArray();
                }

                default:
                {
                    // The decoder configuration record: its fields, the counts and the lengths of its arrays, its parameter sets
                    var records = FuzzHeifContainer.FindBoxes(result, "hvcC"u8);
                    if (records.Count is 0)
                        break;

                    var (offset, length) = records[random.Next(records.Count)];
                    if (length is 0)
                        break;

                    if (random.Next(100) < 40)
                    {
                        MutationHelpers.MutateBytes(random, result, offset, Math.Min(length, 23), nearStart: false);
                    }
                    else if (length > 26 && random.Next(2) == 0)
                    {
                        // A 16-bit count or length
                        var position = offset + 22 + random.Next(Math.Min(length - 24, 24));
                        BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(position), (ushort)MutationHelpers.InterestingValues[random.Next(MutationHelpers.InterestingValues.Length)]);
                    }
                    else
                    {
                        MutationHelpers.MutateBytes(random, result, offset, length, nearStart: false);
                    }

                    break;
                }
            }
        }

        return result;
    }

    /// <summary>Changes a field of a table of the container, in place.</summary>
    private static byte[]? MutateBoxes(byte[] input, Random random)
    {
        var result = input.ToArray();
        var count = 1 + random.Next(3);
        var changed = false;
        for (var i = 0; i < count; i++)
        {
            var boxes = FuzzHeifContainer.FindBoxes(result, Encoding.ASCII.GetBytes(TableBoxes[random.Next(TableBoxes.Length)]));
            if (boxes.Count is 0)
                continue;

            var (offset, length) = boxes[random.Next(boxes.Count)];
            if (length <= 0)
                continue;

            changed = true;
            switch (random.Next(6))
            {
                case 0 or 1 when length >= 4:
                {
                    // A 32-bit field: an interesting value, or its value more or less a little
                    var position = offset + (random.Next(length / 4) * 4);
                    var value = BinaryPrimitives.ReadUInt32BigEndian(result.AsSpan(position));
                    value = random.Next(4) switch
                    {
                        0 => value + 1,
                        1 => value - 1,
                        2 => value * 2,
                        _ => MutationHelpers.InterestingValues[random.Next(MutationHelpers.InterestingValues.Length)],
                    };
                    BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(position), value);
                    break;
                }

                case 2 when length >= 2:
                {
                    var position = offset + random.Next(length - 1);
                    BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(position), (ushort)MutationHelpers.InterestingValues[random.Next(MutationHelpers.InterestingValues.Length)]);
                    break;
                }

                case 3 when length >= 8:
                {
                    // Two entries of a table change places
                    var a = offset + (random.Next(length / 4) * 4);
                    var b = offset + (random.Next(length / 4) * 4);
                    var first = BinaryPrimitives.ReadUInt32BigEndian(result.AsSpan(a));
                    BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(a), BinaryPrimitives.ReadUInt32BigEndian(result.AsSpan(b)));
                    BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(b), first);
                    break;
                }

                default:
                    MutationHelpers.MutateBytes(random, result, offset, length, nearStart: random.Next(2) == 0);
                    break;
            }
        }

        return changed ? result : null;
    }

    /// <summary>Overwrites bytes of the payload of an <c>mdat</c> box, often near its start, where the headers of the bitstream are.</summary>
    private static byte[]? MutateMediaData(byte[] input, Random random)
    {
        var ranges = FuzzHeifContainer.FindMediaData(input);
        if (ranges.Count == 0)
            return null;

        var result = input.ToArray();
        var count = 1 + random.Next(random.Next(100) < 70 ? 2 : 6);
        for (var i = 0; i < count; i++)
        {
            var (offset, length) = ranges[random.Next(ranges.Count)];
            MutationHelpers.MutateBytes(random, result, offset, length, nearStart: random.Next(100) < 35);
        }

        return result;
    }

    /// <summary>Puts a NAL unit in the place of another one: what is left of the place is filler data.</summary>
    private static bool Replace(byte[] result, FuzzHeifContainer.NalUnit target, ReadOnlySpan<byte> source)
    {
        var left = target.Length - source.Length;
        if (left < 0 || (left is not 0 && left < target.LengthSize + 2))
            return false;

        WriteLength(result, target.LengthOffset, target.LengthSize, source.Length);
        source.CopyTo(result.AsSpan(target.Offset));
        if (left > 0)
        {
            var filler = target.Offset + source.Length;
            WriteLength(result, filler, target.LengthSize, left - target.LengthSize);
            result.AsSpan(filler + target.LengthSize, left - target.LengthSize).Fill(0xFF);
            result[filler + target.LengthSize] = 38 << 1;
            result[filler + target.LengthSize + 1] = 1;
        }

        return true;
    }

    private static int GetNalUnitType(ReadOnlySpan<byte> data, FuzzHeifContainer.NalUnit unit) => (data[unit.Offset] >> 1) & 0x3F;

    private static void WriteLength(byte[] data, int offset, int size, int value)
    {
        for (var i = 0; i < size; i++)
        {
            data[offset + i] = (byte)(value >> (8 * (size - 1 - i)));
        }
    }

    /// <summary>
    /// Gets the position of the slice segment data in a slice segment NAL unit: where the library, with the parameter sets of the
    /// file, finds the end of the slice segment header; or a guess when it cannot tell.
    /// </summary>
    private static int GetSliceDataOffset(byte[] data, FuzzHeifContainer.NalUnit unit, List<FuzzHeifContainer.NalUnit> units)
    {
        var guess = Math.Min(unit.Length - 1, 2 + Math.Min(12, unit.Length / 4));
        try
        {
            var nalUnit = data.AsSpan(unit.Offset, unit.Length);
            var header = HevcNalUnitHeader.Read(nalUnit);
            var rbsp = FuzzHevcStream.GetRbsp(nalUnit);
            var ppsId = HevcSliceSegmentHeader.ReadPicParameterSetId(rbsp, header, out _);
            HevcPictureParameterSet? pps = null;
            var sequenceParameterSets = new List<HevcSequenceParameterSet>();
            foreach (var candidate in EnumerateParameterSets(data, units))
            {
                var type = (candidate.Span[0] >> 1) & 0x3F;
                if (type is FuzzHevcStream.NalSps)
                {
                    sequenceParameterSets.Add(HevcSequenceParameterSet.ParseRbsp(FuzzHevcStream.GetRbsp(candidate.Span)));
                }
                else if (type is FuzzHevcStream.NalPps && pps is null)
                {
                    var parsed = HevcPictureParameterSet.ParseRbsp(FuzzHevcStream.GetRbsp(candidate.Span));
                    pps = parsed.PicParameterSetId == ppsId ? parsed : null;
                }
            }

            var sps = pps is null ? null : sequenceParameterSets.Find(item => item.SeqParameterSetId == pps.SeqParameterSetId);
            if (pps is null || sps is null)
                return guess;

            var scope = AllocationScope.Create(Configuration, nameof(HeifFileMutator));
            using var layout = HevcPictureLayout.Create(scope, sps, pps);
            var dataOffset = HevcSliceSegmentHeader.Parse(rbsp, header, layout, sliceHeader: null).DataOffset;

            // The position in the NAL unit of a position in its payload without the emulation prevention bytes
            var zeros = 0;
            var payloadIndex = 0;
            for (var i = 2; i < nalUnit.Length; i++)
            {
                if (zeros >= 2 && nalUnit[i] is 3)
                {
                    zeros = 0;
                    continue;
                }

                if (payloadIndex == dataOffset)
                    return i;

                payloadIndex++;
                zeros = nalUnit[i] is 0 ? zeros + 1 : 0;
            }

            return guess;
        }
        catch (Exception exception) when (exception is ImageException or ArgumentException or IndexOutOfRangeException)
        {
            return guess;
        }
    }

    // The parameter sets of a file: those of its decoder configuration records, then those of its media data
    private static IEnumerable<ReadOnlyMemory<byte>> EnumerateParameterSets(byte[] data, List<FuzzHeifContainer.NalUnit> units)
    {
        foreach (var (offset, length) in FuzzHeifContainer.FindBoxes(data, "hvcC"u8))
        {
            if (length < 23)
                continue;

            var position = offset + 23;
            var end = offset + length;
            for (int array = 0, arrayCount = data[offset + 22]; array < arrayCount && position + 3 <= end; array++)
            {
                var count = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(position + 1));
                position += 3;
                for (var i = 0; i < count && position + 2 <= end; i++)
                {
                    var nalLength = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(position));
                    position += 2;
                    if (nalLength < 2 || nalLength > end - position)
                        yield break;

                    yield return data.AsMemory(position, nalLength);
                    position += nalLength;
                }
            }
        }

        foreach (var unit in units)
        {
            if (((data[unit.Offset] >> 1) & 0x3F) is FuzzHevcStream.NalSps or FuzzHevcStream.NalPps)
                yield return data.AsMemory(unit.Offset, unit.Length);
        }
    }
}
