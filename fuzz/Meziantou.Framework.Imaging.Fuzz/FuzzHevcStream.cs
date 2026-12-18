using Meziantou.Framework.Imaging.Internals;

namespace Meziantou.Framework.Imaging.Fuzz;

/// <summary>
/// The NAL units of a raw HEVC byte stream (Rec. ITU-T H.265, Annex B): split at their start codes, joined, grouped into access
/// units, and wrapped into a HEIC file (a still <c>hvc1</c> item for one access unit, an image sequence of the brand <c>hevc</c>
/// otherwise) whose configuration record holds the parameter sets that precede the first slice segment. Every NAL unit stays in
/// its sample, so that the streams whose parameter sets change keep them.
/// </summary>
internal static class FuzzHevcStream
{
    public const int NalVps = 32;
    public const int NalSps = 33;
    public const int NalPps = 34;

    /// <summary>How a stream is wrapped, from the first byte of the input of <c>imaging-hevc-stream</c>.</summary>
    /// <param name="NalLengthSize">The number of bytes of the length of a NAL unit: 1, 2 or 4.</param>
    /// <param name="ParameterSetsInRecord">Whether the record has the parameter sets that precede the first slice segment.</param>
    /// <param name="ParameterSetsInSamples">Whether the samples keep the parameter sets of the stream.</param>
    /// <param name="SampleEntryType"><c>hvc1</c> or <c>hev1</c>.</param>
    /// <param name="ForceSequence">Whether a stream of one access unit is a sequence too.</param>
    /// <param name="CompositionOffsets">Whether the samples of a sequence have composition offsets (an order of presentation that is not the order of decoding).</param>
    /// <param name="Alpha">Whether the stream is also the alpha plane of itself: an auxiliary item, or an auxiliary track.</param>
    public sealed record Options(int NalLengthSize, bool ParameterSetsInRecord, bool ParameterSetsInSamples, string SampleEntryType, bool ForceSequence, bool CompositionOffsets, bool Alpha)
    {
        public static Options FromByte(byte value) => new(
            NalLengthSize: (value & 3) switch { 2 => 2, 3 => 1, _ => 4 },
            ParameterSetsInRecord: (value & 4) == 0,
            ParameterSetsInSamples: (value & 8) == 0,
            SampleEntryType: (value & 16) == 0 ? "hvc1" : "hev1",
            ForceSequence: (value & 32) != 0,
            CompositionOffsets: (value & 64) != 0,
            Alpha: (value & 128) != 0);
    }

    public static int GetNalUnitType(ReadOnlySpan<byte> nalUnit) => (nalUnit[0] >> 1) & 0x3F;

    /// <summary>Splits a byte stream at its start codes (00 00 01, after any number of zero bytes).</summary>
    public static List<byte[]> SplitAnnexB(ReadOnlySpan<byte> stream)
    {
        var units = new List<byte[]>();
        var start = -1;
        var i = 0;
        while (i + 2 < stream.Length)
        {
            if (stream[i] == 0 && stream[i + 1] == 0 && stream[i + 2] == 1)
            {
                if (start >= 0)
                {
                    AddUnit(units, stream[start..i]);
                }

                i += 3;
                start = i;
                continue;
            }

            i++;
        }

        if (start >= 0)
        {
            AddUnit(units, stream[start..]);
        }

        return units;

        // The zero bytes before the next start code belong to it
        static void AddUnit(List<byte[]> units, ReadOnlySpan<byte> unit)
        {
            unit = unit.TrimEnd((byte)0);
            if (unit.Length > 0)
            {
                units.Add(unit.ToArray());
            }
        }
    }

    /// <summary>Joins NAL units with 4-byte start codes.</summary>
    public static byte[] JoinAnnexB(IEnumerable<byte[]> units) => [.. units.SelectMany(unit => (byte[])[0, 0, 0, 1, .. unit])];

    /// <summary>
    /// Groups the NAL units of a stream, mutated or not, into access units (clause 7.4.2.4.4): an access unit starts with the
    /// first slice segment of a picture, or with a NAL unit that can only precede it (a parameter set, an access unit delimiter,
    /// a prefix SEI message) after the slice segments of the picture before.
    /// </summary>
    public static List<List<byte[]>> GroupAccessUnits(IEnumerable<byte[]> units)
    {
        var accessUnits = new List<List<byte[]>>();
        var current = new List<byte[]>();
        var hasSlice = false;
        foreach (var unit in units)
        {
            if (unit.Length < 2)
                continue;

            var type = GetNalUnitType(unit);
            var startsAccessUnit = type < 32
                ? hasSlice && unit.Length > 2 && (unit[2] & 0x80) is not 0
                : hasSlice && type is (>= 32 and <= 35) or 39 or (>= 41 and <= 44) or (>= 48 and <= 55);
            if (startsAccessUnit)
            {
                accessUnits.Add(current);
                current = [];
                hasSlice = false;
            }

            current.Add(unit);
            hasSlice |= type < 32;
        }

        if (current.Count > 0)
        {
            accessUnits.Add(current);
        }

        return accessUnits;
    }

    /// <summary>Removes the emulation prevention bytes of the payload of a NAL unit (after its two-byte header).</summary>
    public static byte[] GetRbsp(ReadOnlySpan<byte> nalUnit)
    {
        var result = new List<byte>(nalUnit.Length);
        var zeros = 0;
        for (var i = 2; i < nalUnit.Length; i++)
        {
            if (zeros >= 2 && nalUnit[i] is 3)
            {
                zeros = 0;
                continue;
            }

            result.Add(nalUnit[i]);
            zeros = nalUnit[i] is 0 ? zeros + 1 : 0;
        }

        return [.. result];
    }

    /// <summary>Wraps the NAL units of a stream into a HEIC file; <see langword="null"/> when they have no picture or do not fit the options.</summary>
    public static byte[]? Wrap(List<byte[]> units, Options options)
    {
        if (Describe(units, options) is not { } color)
            return null;

        var alpha = options.Alpha ? Describe(units, options) : null;
        return FuzzHeifContainer.Write(color, alpha, options.ForceSequence, options.CompositionOffsets ? [80, 0, 40, 120] : null);
    }

    // The configuration record and the samples of a stream
    private static FuzzHeifContainer.Stream? Describe(List<byte[]> units, Options options)
    {
        units = [.. units.Where(unit => unit.Length >= 2)];
        var arrays = new List<(int NalUnitType, List<byte[]> NalUnits)>();
        foreach (var unit in units)
        {
            var type = GetNalUnitType(unit);
            if (type < 32)
                break;

            if (type is NalVps or NalSps or NalPps && unit.Length <= ushort.MaxValue)
            {
                var index = arrays.FindIndex(array => array.NalUnitType == type);
                if (index < 0)
                {
                    arrays.Add((type, []));
                    index = arrays.Count - 1;
                }

                if (arrays[index].NalUnits.Count < 64)
                {
                    arrays[index].NalUnits.Add(unit);
                }
            }
        }

        var (width, height, chromaFormat, bitDepthLuma, bitDepthChroma) = (64, 64, 1, 8, 8);
        byte[] profileTierLevel = [];
        foreach (var unit in units)
        {
            if (GetNalUnitType(unit) is not NalSps)
                continue;

            try
            {
                var rbsp = GetRbsp(unit);
                var sps = HevcSequenceParameterSet.ParseRbsp(rbsp);
                width = sps.PicWidthInLumaSamples - (sps.SubWidthC * (sps.ConfWinLeftOffset + sps.ConfWinRightOffset));
                height = sps.PicHeightInLumaSamples - (sps.SubHeightC * (sps.ConfWinTopOffset + sps.ConfWinBottomOffset));
                chromaFormat = sps.ChromaFormatIdc;
                if (HevcSequenceParameterSet.TryReadBitDepths(unit, out var luma, out var chroma))
                {
                    (bitDepthLuma, bitDepthChroma) = (luma, chroma);
                }

                profileTierLevel = rbsp.Length >= 13 ? rbsp[1..13] : [];
                break;
            }
            catch (ImageException)
            {
                // A mutated stream: the sizes of the container are then arbitrary
            }
        }

        // A 16-bit depth is written as 8 in the three bits of the record, as in the files of the encoders: the decoder reads the
        // depth of the sequence parameter set the record holds
        var configuration = FuzzHeifContainer.HevcConfiguration(profileTierLevel, chromaFormat, Math.Clamp(bitDepthLuma, 8, 16), Math.Clamp(bitDepthChroma, 8, 16), options.NalLengthSize, options.ParameterSetsInRecord ? arrays : []);
        var samples = new List<byte[]>();
        foreach (var accessUnit in GroupAccessUnits(units))
        {
            var kept = options.ParameterSetsInSamples ? accessUnit : [.. accessUnit.Where(unit => GetNalUnitType(unit) is not (NalVps or NalSps or NalPps))];
            if (kept.Count is 0 || (options.NalLengthSize < 4 && kept.Exists(unit => unit.Length >= 1 << (8 * options.NalLengthSize))))
                continue;

            samples.Add(ToLengthPrefixed(kept, options.NalLengthSize));
        }

        return samples.Count is 0 ? null : new FuzzHeifContainer.Stream(samples, Math.Clamp(width, 1, 65535), Math.Clamp(height, 1, 65535), configuration, options.SampleEntryType);
    }

    private static byte[] ToLengthPrefixed(List<byte[]> units, int lengthSize)
    {
        var result = new List<byte>();
        foreach (var unit in units)
        {
            for (var i = lengthSize - 1; i >= 0; i--)
            {
                result.Add((byte)(unit.Length >> (8 * i)));
            }

            result.AddRange(unit);
        }

        return [.. result];
    }
}
