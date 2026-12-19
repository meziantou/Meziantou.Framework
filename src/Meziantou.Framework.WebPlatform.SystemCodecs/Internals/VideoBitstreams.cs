using Meziantou.Framework.WebPlatform.Media;

namespace Meziantou.Framework.WebPlatform.SystemCodecs.Internals;

/// <summary>The headers of the HEVC, VP9 and AV1 streams that the decoders of the operating systems need.</summary>
internal static class VideoBitstreams
{
    /// <summary>Reads the size of a VP9 key frame (the uncompressed header of the VP9 bitstream specification, section 6.2).</summary>
    public static (int Width, int Height)? ReadVp9KeyFrameSize(ReadOnlySpan<byte> data)
    {
        var reader = new BitReader(data);
        if (reader.Read(2) != 2) // frame_marker
            return null;

        var profile = reader.Read(1) | (reader.Read(1) << 1);
        if (profile == 3)
        {
            reader.Read(1);
        }

        if (reader.Read(1) == 1) // show_existing_frame
            return null;

        if (reader.Read(1) != 0) // frame_type: 0 is a key frame
            return null;

        reader.Read(2); // show_frame, error_resilient_mode
        if (reader.Read(24) != 0x498342) // frame_sync_code
            return null;

        // color_config
        if (profile >= 2)
        {
            reader.Read(1); // ten_or_twelve_bit
        }

        var colorSpace = reader.Read(3);
        if (colorSpace != 7) // CS_RGB
        {
            reader.Read(1); // color_range
            if (profile is 1 or 3)
            {
                reader.Read(3); // subsampling_x, subsampling_y, reserved_zero
            }
        }
        else if (profile is 1 or 3)
        {
            reader.Read(1);
        }

        var width = reader.Read(16) + 1;
        var height = reader.Read(16) + 1;
        return reader.IsPastEnd ? null : (width, height);
    }

    /// <summary>
    /// Writes the content of the <c>vpcC</c> box (VP Codec ISO Media File Format Binding, version 1) of a VP9 stream from its
    /// codec string: the profile, the level and the bit depth (4:2:0, BT.709 by default).
    /// </summary>
    public static byte[] CreateVpcC(MediaCodecString codec)
    {
        return
        [
            1, 0, 0, 0, // version 1, flags
            (byte)codec.Profile,
            (byte)codec.Level,
            (byte)((codec.BitDepth << 4) | (1 << 1)), // bitDepth, chromaSubsampling 1 (4:2:0 colocated), videoFullRangeFlag 0
            1, 1, 1, // colourPrimaries, transferCharacteristics, matrixCoefficients: BT.709
            0, 0, // codecIntializationDataSize
        ];
    }

    /// <summary>Finds the sequence header OBU of an AV1 temporal unit (AV1 bitstream specification, section 5.3).</summary>
    public static ReadOnlySpan<byte> FindAv1SequenceHeader(ReadOnlySpan<byte> data)
    {
        var index = 0;
        while (index < data.Length)
        {
            var start = index;
            var header = data[index++];
            var type = (header >> 3) & 0xF;
            var hasExtension = (header & 4) != 0;
            var hasSize = (header & 2) != 0;
            if (hasExtension)
            {
                index++;
            }

            long size;
            if (hasSize)
            {
                if (!TryReadLeb128(data, ref index, out size))
                    return default;
            }
            else
            {
                size = data.Length - index;
            }

            if (index > data.Length || size > data.Length - index)
                return default;

            index += (int)size;
            if (type == 1)
                return data[start..index];
        }

        return default;
    }

    /// <summary>
    /// Writes the content of the <c>av1C</c> box (AV1 Codec ISO Media File Format Binding) of an AV1 stream from its codec
    /// string and its sequence header OBU.
    /// </summary>
    public static byte[] CreateAv1C(MediaCodecString codec, ReadOnlySpan<byte> sequenceHeader)
    {
        // The OBU of the configOBUs must have its size field
        byte[] obu;
        if (sequenceHeader.Length > 0 && (sequenceHeader[0] & 2) == 0)
        {
            var headerLength = Math.Min((sequenceHeader[0] & 4) != 0 ? 2 : 1, sequenceHeader.Length);
            var payload = sequenceHeader[headerLength..];
            var size = new List<byte>();
            var value = payload.Length;
            do
            {
                var next = (byte)(value & 0x7F);
                value >>= 7;
                size.Add(value != 0 ? (byte)(next | 0x80) : next);
            }
            while (value != 0);

            obu = new byte[headerLength + size.Count + payload.Length];
            sequenceHeader[..headerLength].CopyTo(obu);
            obu[0] |= 2;
            size.CopyTo(obu, headerLength);
            payload.CopyTo(obu.AsSpan(headerLength + size.Count));
        }
        else
        {
            obu = sequenceHeader.ToArray();
        }

        var result = new byte[4 + obu.Length];
        result[0] = 0x81; // marker, version 1
        result[1] = (byte)((codec.Profile << 5) | (codec.Level & 0x1F));
        result[2] = (byte)((codec.IsHighTier ? 0x80 : 0) | (codec.BitDepth > 8 ? 0x40 : 0) | (codec.BitDepth == 12 ? 0x20 : 0) | (codec.Profile == 0 ? 0x0C : codec.Profile == 2 ? 0x08 : 0));
        obu.CopyTo(result.AsSpan(4));
        return result;
    }

    /// <summary>
    /// Reads the size of the pictures of an HEVC stream in the Annex B format from its sequence parameter set (ITU-T H.265,
    /// section 7.3.2.2), cropped by its conformance window, or null when the data has no sequence parameter set.
    /// </summary>
    public static (int Width, int Height)? ReadHevcSequenceParameterSetSize(ReadOnlyMemory<byte> annexB)
    {
        foreach (var unit in NalUnits.SplitAnnexB(annexB))
        {
            if (NalUnits.GetHevcType(unit.Span) != 33 || unit.Length < 3)
                continue;

            // The emulation prevention bytes (00 00 03) are not part of the payload
            var payload = new List<byte>(unit.Length);
            var zeros = 0;
            foreach (var value in unit.Span[2..])
            {
                if (zeros >= 2 && value == 3)
                {
                    zeros = 0;
                    continue;
                }

                zeros = value == 0 ? zeros + 1 : 0;
                payload.Add(value);
            }

            var reader = new BitReader(payload.ToArray());
            _ = reader.Read(4); // sps_video_parameter_set_id
            var maxSubLayersMinus1 = reader.Read(3);
            _ = reader.Read(1); // sps_temporal_id_nesting_flag

            // profile_tier_level: the general profile and level (96 bits), then the flags and the profiles of the sub-layers (88 bits, and 8 bits of level)
            _ = reader.Read(32);
            _ = reader.Read(32);
            _ = reader.Read(32);
            var subLayerProfilePresent = new bool[maxSubLayersMinus1];
            var subLayerLevelPresent = new bool[maxSubLayersMinus1];
            for (var i = 0; i < maxSubLayersMinus1; i++)
            {
                subLayerProfilePresent[i] = reader.Read(1) == 1;
                subLayerLevelPresent[i] = reader.Read(1) == 1;
            }

            if (maxSubLayersMinus1 > 0)
            {
                for (var i = maxSubLayersMinus1; i < 8; i++)
                {
                    _ = reader.Read(2);
                }
            }

            for (var i = 0; i < maxSubLayersMinus1; i++)
            {
                if (subLayerProfilePresent[i])
                {
                    _ = reader.Read(32);
                    _ = reader.Read(32);
                    _ = reader.Read(24);
                }

                if (subLayerLevelPresent[i])
                {
                    _ = reader.Read(8);
                }
            }

            _ = reader.ReadExpGolomb(); // sps_seq_parameter_set_id
            var chromaFormat = reader.ReadExpGolomb();
            if (chromaFormat == 3)
            {
                _ = reader.Read(1); // separate_colour_plane_flag
            }

            var width = reader.ReadExpGolomb();
            var height = reader.ReadExpGolomb();
            if (reader.Read(1) == 1)
            {
                // The conformance window, in chroma samples
                var (subWidth, subHeight) = chromaFormat switch
                {
                    1 => (2, 2),
                    2 => (2, 1),
                    _ => (1, 1),
                };

                width -= subWidth * (reader.ReadExpGolomb() + reader.ReadExpGolomb());
                height -= subHeight * (reader.ReadExpGolomb() + reader.ReadExpGolomb());
            }

            return reader.IsPastEnd || width is <= 0 or > 16384 || height is <= 0 or > 16384 ? null : (width, height);
        }

        return null;
    }

    private static bool TryReadLeb128(ReadOnlySpan<byte> data, ref int index, out long value)
    {
        value = 0;
        for (var i = 0; i < 8; i++)
        {
            if (index >= data.Length)
                return false;

            var current = data[index++];
            value |= (long)(current & 0x7F) << (i * 7);
            if ((current & 0x80) == 0)
                return true;
        }

        return false;
    }

    private ref struct BitReader(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private int _position;

        public readonly bool IsPastEnd => _position > _data.Length * 8;

        /// <summary>Reads an unsigned exponential-Golomb code, ue(v).</summary>
        public int ReadExpGolomb()
        {
            var leadingZeros = 0;
            while (Read(1) == 0)
            {
                if (++leadingZeros > 30 || IsPastEnd)
                    return -1;
            }

            return (1 << leadingZeros) - 1 + Read(leadingZeros);
        }

        public int Read(int count)
        {
            var result = 0;
            for (var i = 0; i < count; i++)
            {
                var byteIndex = _position >> 3;
                var bit = byteIndex < _data.Length ? (_data[byteIndex] >> (7 - (_position & 7))) & 1 : 0;
                result = (result << 1) | bit;
                _position++;
            }

            return result;
        }
    }
}
