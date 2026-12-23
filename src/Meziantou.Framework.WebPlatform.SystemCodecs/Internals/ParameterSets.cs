namespace Meziantou.Framework.WebPlatform.SystemCodecs.Internals;

/// <summary>
/// The parameter sets of an AVC or HEVC stream and the size of the lengths of its units: read from the description of
/// the configuration (the <c>AVCDecoderConfigurationRecord</c> or the <c>HEVCDecoderConfigurationRecord</c> of
/// ISO/IEC 14496-15), or collected from the units of an Annex B stream.
/// </summary>
internal sealed class ParameterSets
{
    public const int AvcSps = 7;
    public const int AvcPps = 8;
    public const int AvcAccessUnitDelimiter = 9;
    public const int HevcVps = 32;
    public const int HevcSps = 33;
    public const int HevcPps = 34;
    public const int HevcAccessUnitDelimiter = 35;

    public ParameterSets(bool isHevc, int lengthSize, List<byte[]> units)
    {
        IsHevc = isHevc;
        LengthSize = lengthSize;
        Units = units;
    }

    public bool IsHevc { get; }

    /// <summary>Gets the size of the length before each unit (1, 2 or 4), 4 for the Annex B streams once converted.</summary>
    public int LengthSize { get; }

    /// <summary>Gets the parameter sets: VPS (HEVC), SPS, then PPS.</summary>
    public List<byte[]> Units { get; }

    public bool HasRequiredUnits
    {
        get
        {
            bool hasVps = false, hasSps = false, hasPps = false;
            foreach (var unit in Units)
            {
                var type = IsHevc ? NalUnits.GetHevcType(unit) : NalUnits.GetAvcType(unit);
                hasVps |= IsHevc && type is HevcVps;
                hasSps |= type == (IsHevc ? HevcSps : AvcSps);
                hasPps |= type == (IsHevc ? HevcPps : AvcPps);
            }

            return hasSps && hasPps && (hasVps || !IsHevc);
        }
    }

    public bool IsParameterSet(ReadOnlySpan<byte> unit)
    {
        if (IsHevc)
            return NalUnits.GetHevcType(unit) is HevcVps or HevcSps or HevcPps or HevcAccessUnitDelimiter;

        return NalUnits.GetAvcType(unit) is AvcSps or AvcPps or AvcAccessUnitDelimiter;
    }

    public bool SequenceEqual(ParameterSets other)
    {
        if (other.IsHevc != IsHevc || other.Units.Count != Units.Count)
            return false;

        for (var i = 0; i < Units.Count; i++)
        {
            if (!Units[i].AsSpan().SequenceEqual(other.Units[i]))
                return false;
        }

        return true;
    }

    /// <summary>Reads an <c>AVCDecoderConfigurationRecord</c>.</summary>
    /// <exception cref="InvalidDataException">The record is invalid.</exception>
    public static ParameterSets ParseAvcDecoderConfigurationRecord(ReadOnlySpan<byte> data)
    {
        if (data.Length < 7 || data[0] != 1)
            throw new InvalidDataException("The AVC description is not an AVCDecoderConfigurationRecord");

        var lengthSize = (data[4] & 3) + 1;
        if (lengthSize == 3)
            throw new InvalidDataException("The length size of the AVC description is invalid");

        var units = new Collector(isHevc: false);
        var index = 5;
        var spsCount = data[index++] & 0x1F;
        ReadUnits(data, ref index, spsCount, AvcSps, units);
        if (index >= data.Length)
            throw new InvalidDataException("The AVC description is truncated");

        var ppsCount = data[index++];
        ReadUnits(data, ref index, ppsCount, AvcPps, units);
        return new ParameterSets(isHevc: false, lengthSize, units.ToList());
    }

    /// <summary>Reads an <c>HEVCDecoderConfigurationRecord</c>.</summary>
    /// <exception cref="InvalidDataException">The record is invalid.</exception>
    public static ParameterSets ParseHevcDecoderConfigurationRecord(ReadOnlySpan<byte> data)
    {
        if (data.Length < 23 || data[0] != 1)
            throw new InvalidDataException("The HEVC description is not an HEVCDecoderConfigurationRecord");

        var lengthSize = (data[21] & 3) + 1;
        if (lengthSize == 3)
            throw new InvalidDataException("The length size of the HEVC description is invalid");

        var arrayCount = data[22];
        var index = 23;
        var units = new Collector(isHevc: true);
        for (var i = 0; i < arrayCount; i++)
        {
            if (index + 3 > data.Length)
                throw new InvalidDataException("The HEVC description is truncated");

            var type = data[index] & 0x3F;
            var count = (data[index + 1] << 8) | data[index + 2];
            index += 3;
            ReadUnits(data, ref index, count, type, units);
        }

        return new ParameterSets(isHevc: true, lengthSize, units.ToList());
    }

    /// <summary>Collects the parameter sets of the units of an access unit, or returns null when it has none.</summary>
    /// <exception cref="InvalidDataException">The access unit has more parameter sets than the format allows.</exception>
    public static ParameterSets? FromUnits(bool isHevc, List<ReadOnlyMemory<byte>> units)
    {
        var collector = new Collector(isHevc);
        foreach (var unit in units)
        {
            collector.Add(isHevc ? NalUnits.GetHevcType(unit.Span) : NalUnits.GetAvcType(unit.Span), unit.Span);
        }

        var result = collector.ToList();
        return result.Count == 0 ? null : new ParameterSets(isHevc, lengthSize: 4, result);
    }

    private static void ReadUnits(ReadOnlySpan<byte> data, ref int index, int count, int type, Collector units)
    {
        for (var i = 0; i < count; i++)
        {
            if (index + 2 > data.Length)
                throw new InvalidDataException("The description is truncated");

            var length = (data[index] << 8) | data[index + 1];
            index += 2;
            if (length > data.Length - index)
                throw new InvalidDataException("A parameter set of the description is truncated");

            units.Add(type, data.Slice(index, length));
            index += length;
        }
    }

    /// <summary>
    /// Collects the parameter sets of a stream, in the order of VideoToolbox and of the Annex B streams: VPS, SPS, PPS. A
    /// parameter set is identified by an ID whose range is limited by the format, so a valid stream has a limited number of
    /// them; it can repeat them, and the repeated ones are kept once.
    /// </summary>
    private sealed class Collector(bool isHevc)
    {
        private readonly List<byte[]> _vps = [];
        private readonly List<byte[]> _sps = [];
        private readonly List<byte[]> _pps = [];

        /// <summary>Adds a unit, unless it is not a parameter set.</summary>
        /// <exception cref="InvalidDataException">The stream has more parameter sets of the type than the format allows.</exception>
        public void Add(int type, ReadOnlySpan<byte> unit)
        {
            // The ranges of vps_video_parameter_set_id (4 bits), seq_parameter_set_id and pic_parameter_set_id
            (List<byte[]> Units, int Limit)? target = (isHevc, type) switch
            {
                (true, HevcVps) => (_vps, 16),
                (true, HevcSps) => (_sps, 16),
                (true, HevcPps) => (_pps, 64),
                (false, AvcSps) => (_sps, 32),
                (false, AvcPps) => (_pps, 256),
                _ => null,
            };
            if (target is not var (units, limit))
                return;

            foreach (var existing in units)
            {
                if (unit.SequenceEqual(existing))
                    return;
            }

            if (units.Count == limit)
                throw new InvalidDataException($"The stream has more than {limit} parameter sets of the type {type}");

            units.Add(unit.ToArray());
        }

        public List<byte[]> ToList() => [.. _vps, .. _sps, .. _pps];
    }
}
