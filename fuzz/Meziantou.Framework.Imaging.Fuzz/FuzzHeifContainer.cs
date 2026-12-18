using System.Buffers.Binary;
using System.Text;

namespace Meziantou.Framework.Imaging.Fuzz;

/// <summary>
/// The parts of the ISO base media file format that the fuzz targets of the raw AV1 and HEVC streams and the mutators of the
/// HEIF family need: minimal AVIF and HEIC files around the coded data of a stream (a still image for one picture, an image
/// sequence otherwise, with an alpha plane or not), written here rather than by the encoders of the library, and the location
/// of the media data, of the boxes and of the NAL units of a file, so that a mutation changes the coded data or a table without
/// breaking what locates them.
/// </summary>
internal static class FuzzHeifContainer
{
    /// <summary>The auxiliary type of an HEVC alpha plane.</summary>
    public const string HevcAlphaAuxiliaryType = "urn:mpeg:hevc:2015:auxid:1";

    /// <summary>The coded data of an image or of a sequence: the samples, the size, the configuration box and the sample entry type.</summary>
    /// <param name="Samples">The coded pictures: one for a still image.</param>
    /// <param name="Width">The width of the pictures.</param>
    /// <param name="Height">The height of the pictures.</param>
    /// <param name="Configuration">The configuration box (<c>av1C</c> or <c>hvcC</c>), with its header.</param>
    /// <param name="SampleEntryType">The item type and sample entry type: <c>av01</c>, <c>hvc1</c> or <c>hev1</c>.</param>
    public sealed record Stream(IReadOnlyList<byte[]> Samples, int Width, int Height, byte[] Configuration, string SampleEntryType);

    /// <summary>Writes a still image (an item) or an image sequence (a track), with an alpha plane or not.</summary>
    /// <param name="color">The color plane.</param>
    /// <param name="alpha">The alpha plane, or <see langword="null"/>.</param>
    /// <param name="sequence">Whether to write a sequence, which a color plane of several pictures always is.</param>
    /// <param name="compositionOffsets">The composition offsets of the samples of a sequence (repeated), or <see langword="null"/> for none.</param>
    public static byte[] Write(Stream color, Stream? alpha, bool sequence, int[]? compositionOffsets = null)
    {
        var isAvif = color.SampleEntryType == "av01";
        if (color.Samples.Count == 1 && !sequence)
        {
            byte[] fileType = isAvif ? WriteBox("ftyp", [.. "avif"u8, 0, 0, 0, 0, .. "avif"u8, .. "mif1"u8, .. "miaf"u8]) : WriteBox("ftyp", [.. "heic"u8, 0, 0, 0, 0, .. "mif1"u8, .. "heic"u8]);
            return WriteStill(fileType, color, alpha, isAvif);
        }

        byte[] sequenceType = isAvif ? WriteBox("ftyp", [.. "avis"u8, 0, 0, 0, 0, .. "avis"u8, .. "msf1"u8, .. "iso8"u8, .. "miaf"u8]) : WriteBox("ftyp", [.. "hevc"u8, 0, 0, 0, 0, .. "hevc"u8, .. "msf1"u8]);
        return WriteSequence(sequenceType, color, alpha, compositionOffsets);
    }

    /// <summary>Returns whether the data start with a file type box.</summary>
    public static bool IsIsoBaseMedia(ReadOnlySpan<byte> data) => data.Length >= 12 && data.Slice(4, 4).SequenceEqual("ftyp"u8);

    /// <summary>Gets the ranges of the payloads of the top-level <c>mdat</c> boxes of a file.</summary>
    public static List<(int Offset, int Length)> FindMediaData(ReadOnlySpan<byte> data)
    {
        var result = new List<(int Offset, int Length)>();
        var offset = 0;
        while (offset + 8 <= data.Length)
        {
            ulong size = BinaryPrimitives.ReadUInt32BigEndian(data[offset..]);
            var headerLength = 8;
            if (size is 1)
            {
                if (offset + 16 > data.Length)
                    break;

                size = BinaryPrimitives.ReadUInt64BigEndian(data[(offset + 8)..]);
                headerLength = 16;
            }
            else if (size is 0)
            {
                size = (ulong)(data.Length - offset);
            }

            if (size < (ulong)headerLength || size > (ulong)(data.Length - offset))
                break;

            if (data.Slice(offset + 4, 4).SequenceEqual("mdat"u8) && (int)size > headerLength)
            {
                result.Add((offset + headerLength, (int)size - headerLength));
            }

            offset += (int)size;
        }

        return result;
    }

    /// <summary>
    /// Gets the payloads of the boxes of a type, wherever they are: the four characters of the type are searched, and the size
    /// that precedes them must fit the file.
    /// </summary>
    public static List<(int Offset, int Length)> FindBoxes(ReadOnlySpan<byte> data, ReadOnlySpan<byte> type)
    {
        var result = new List<(int Offset, int Length)>();
        var position = 4;
        while (position + 4 <= data.Length)
        {
            var index = data[position..].IndexOf(type);
            if (index < 0)
                break;

            position += index;
            var size = BinaryPrimitives.ReadUInt32BigEndian(data[(position - 4)..]);
            if (size >= 8 && size <= (uint)(data.Length - position + 4))
            {
                result.Add((position + 4, (int)size - 8));
            }

            position += 4;
        }

        return result;
    }

    /// <summary>A NAL unit of a file: the position of its length, the number of bytes of the length, and the length.</summary>
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    public readonly record struct NalUnit(int LengthOffset, int LengthSize, int Length)
    {
        public int Offset => LengthOffset + LengthSize;
    }

    /// <summary>Returns whether a file has an HEVC decoder configuration record.</summary>
    public static bool HasHevcConfiguration(ReadOnlySpan<byte> data) => IsIsoBaseMedia(data) && data.IndexOf("hvcC"u8) >= 4;

    /// <summary>
    /// Gets the NAL units of the media data of a file: the payload of each <c>mdat</c> box is walked from its start as a sequence
    /// of NAL units preceded by their length (whose size the first <c>hvcC</c> record tells), for as long as the lengths fit and
    /// the headers are those of NAL units of the base layer. What follows (other items, metadata) is left out.
    /// </summary>
    public static List<NalUnit> FindNalUnits(ReadOnlySpan<byte> data)
    {
        var result = new List<NalUnit>();
        var records = FindBoxes(data, "hvcC"u8);
        var lengthSize = records.Count is 0 || records[0].Length < 23 ? 4 : (data[records[0].Offset + 21] & 3) switch
        {
            0 => 1,
            1 => 2,
            _ => 4,
        };
        foreach (var (offset, length) in FindMediaData(data))
        {
            var position = offset;
            var end = offset + length;
            while (position + lengthSize + 2 <= end)
            {
                var nalLength = 0;
                for (var i = 0; i < lengthSize; i++)
                {
                    nalLength = (nalLength << 8) | data[position + i];
                }

                // forbidden_zero_bit is 0, nuh_layer_id is 0 and nuh_temporal_id_plus1 is not 0
                var header = data.Slice(position + lengthSize, 2);
                if (nalLength < 2 || nalLength > end - position - lengthSize || (header[0] & 0x81) is not 0 || (header[1] & 7) is 0)
                {
                    position++;
                    continue;
                }

                result.Add(new NalUnit(position, lengthSize, nalLength));
                position += lengthSize + nalLength;
            }
        }

        return result;
    }

    /// <summary>Writes an <c>av1C</c> box: version 1, the profile of the bit depth and of the chroma format, without configuration units.</summary>
    public static byte[] Av1Configuration(int bitDepth, int subsamplingX, int subsamplingY, bool monochrome)
    {
        var profile = bitDepth is 12 || (subsamplingX == 1 && subsamplingY == 0) ? 2 : subsamplingX == 0 && !monochrome ? 1 : 0;
        var flags = (bitDepth > 8 ? 0x40 : 0) | (bitDepth is 12 ? 0x20 : 0) | (monochrome ? 0x10 : 0) | (subsamplingX << 3) | (subsamplingY << 2);
        return WriteBox("av1C", [0x81, (byte)(profile << 5), (byte)flags, 0x00]);
    }

    /// <summary>
    /// Writes an <c>hvcC</c> box: the profile, the tier and the level of the sequence parameter set (when it has them), the chroma
    /// format and the bit depths, the size of the lengths of the NAL units, and arrays of parameter sets.
    /// </summary>
    public static byte[] HevcConfiguration(ReadOnlySpan<byte> profileTierLevel, int chromaFormat, int bitDepthLuma, int bitDepthChroma, int nalLengthSize, IEnumerable<(int NalUnitType, List<byte[]> NalUnits)> arrays)
    {
        var record = new List<byte> { 1 };
        if (profileTierLevel.Length >= 12)
        {
            record.AddRange(profileTierLevel[..12]);
        }
        else
        {
            record.AddRange([0x01, 0x60, 0, 0, 0, 0x90, 0, 0, 0, 0, 0, 90]);
        }

        record.AddRange([0xF0, 0x00, 0xFC, (byte)(0xFC | (chromaFormat & 3)), (byte)(0xF8 | ((bitDepthLuma - 8) & 7)), (byte)(0xF8 | ((bitDepthChroma - 8) & 7)), 0, 0]);
        record.Add((byte)(0x08 | ((nalLengthSize - 1) & 3)));
        var list = arrays.ToList();
        record.Add((byte)list.Count);
        foreach (var (type, units) in list)
        {
            record.Add((byte)(0x80 | type));
            record.AddRange(UInt16(units.Count));
            foreach (var unit in units)
            {
                record.AddRange(UInt16(unit.Length));
                record.AddRange(unit);
            }
        }

        return WriteBox("hvcC", [.. record]);
    }

    // ISO/IEC 23008-12: a primary item with its size and its configuration, and an auxiliary alpha item that refers to it
    private static byte[] WriteStill(byte[] fileType, Stream color, Stream? alpha, bool isAvif)
    {
        var alphaType = isAvif ? "urn:mpeg:mpegB:cicp:systems:auxiliary:alpha" : HevcAlphaAuxiliaryType;
        var items = alpha is null ? [color] : new[] { color, alpha };
        byte[] itemInformation = [0, (byte)items.Length, .. items.SelectMany((item, index) => WriteFullBox("infe", 2, 0, [0, (byte)(index + 1), 0, 0, .. Encoding.ASCII.GetBytes(item.SampleEntryType), 0]))];
        var propertyBoxes = new List<byte>();
        var associations = new List<byte>();
        var propertyIndex = 0;
        for (var i = 0; i < items.Length; i++)
        {
            propertyBoxes.AddRange(WriteFullBox("ispe", 0, 0, [.. UInt32(items[i].Width), .. UInt32(items[i].Height)]));
            propertyBoxes.AddRange(items[i].Configuration);
            List<byte> itemAssociations = [(byte)(propertyIndex + 1), (byte)(0x80 | (propertyIndex + 2))];
            propertyIndex += 2;
            if (i == 1)
            {
                propertyBoxes.AddRange(WriteFullBox("auxC", 0, 0, [.. Encoding.ASCII.GetBytes(alphaType), 0]));
                itemAssociations.Add((byte)(0x80 | ++propertyIndex));
            }

            associations.AddRange([0, (byte)(i + 1), (byte)itemAssociations.Count, .. itemAssociations]);
        }

        var properties = WriteBox("iprp", [.. WriteBox("ipco", [.. propertyBoxes]), .. WriteFullBox("ipma", 0, 0, [.. UInt32(items.Length), .. associations])]);
        byte[] references = alpha is null ? [] : WriteFullBox("iref", 0, 0, WriteBox("auxl", [0, 2, 0, 1, 0, 1]));
        var data = items.Select(item => item.Samples[0]).ToArray();

        // The offset of an item is in the payload of the 'mdat' box, which follows the 'meta' box
        byte[] BuildMeta(int dataOffset)
        {
            var location = new List<byte> { 0x44, 0x00, 0, (byte)items.Length };
            for (var i = 0; i < items.Length; i++)
            {
                location.AddRange([0, (byte)(i + 1), 0, 0, 0, 1, .. UInt32(dataOffset), .. UInt32(data[i].Length)]);
                dataOffset += data[i].Length;
            }

            return WriteFullBox("meta", 0, 0,
            [
                .. WriteFullBox("hdlr", 0, 0, [0, 0, 0, 0, .. "pict"u8, .. new byte[12], 0]),
                .. WriteFullBox("pitm", 0, 0, [0, 1]),
                .. WriteFullBox("iloc", 0, 0, [.. location]),
                .. WriteFullBox("iinf", 0, 0, itemInformation),
                .. references,
                .. properties,
            ]);
        }

        var meta = BuildMeta(fileType.Length + BuildMeta(0).Length + 8);
        return [.. fileType, .. meta, .. WriteBox("mdat", [.. data.SelectMany(bytes => bytes)])];
    }

    // ISO/IEC 14496-12: a 'pict' track whose samples are the pictures, in one chunk, and an 'auxv' alpha track that refers to it
    private static byte[] WriteSequence(byte[] fileType, Stream color, Stream? alpha, int[]? compositionOffsets)
    {
        var tracks = alpha is null ? [color] : new[] { color, alpha };
        var alphaType = color.SampleEntryType == "av01" ? "urn:mpeg:mpegB:cicp:systems:auxiliary:alpha" : HevcAlphaAuxiliaryType;
        var duration = tracks.Max(track => track.Samples.Count);
        byte[] BuildMovie(int dataOffset)
        {
            var movie = new List<byte>(WriteFullBox("mvhd", 0, 0,
            [
                .. new byte[8], 0, 0, 0, 10, .. UInt32(duration), 0, 1, 0, 0, 1, 0, .. new byte[10],
                0, 1, 0, 0, .. new byte[12], 0, 1, 0, 0, .. new byte[12], 0x40, 0, 0, 0,
                .. new byte[24], 0, 0, 0, (byte)(tracks.Length + 1),
            ]));
            for (var t = 0; t < tracks.Length; t++)
            {
                var track = tracks[t];
                var count = track.Samples.Count;
                byte[] auxiliary = t == 1 ? WriteFullBox("auxi", 0, 0, [.. Encoding.ASCII.GetBytes(alphaType), 0]) : [];
                byte[] sampleEntry =
                [
                    0, 0, 0, 0, 0, 0, 0, 1, .. new byte[16], .. UInt16(track.Width), .. UInt16(track.Height), 0, 0x48, 0, 0, 0, 0x48, 0, 0, 0, 0, 0, 0, 0, 1, .. new byte[32], 0, 0x18, 0xFF, 0xFF,
                    .. track.Configuration, .. auxiliary,
                ];
                byte[] compositions = [];
                if (compositionOffsets is { Length: > 0 } && t == 0)
                {
                    compositions = WriteFullBox("ctts", 0, 0, [.. UInt32(count), .. Enumerable.Range(0, count).SelectMany(index => (byte[])[0, 0, 0, 1, .. UInt32(compositionOffsets[index % compositionOffsets.Length])])]);
                }

                var sampleTable = WriteBox("stbl",
                [
                    .. WriteFullBox("stsd", 0, 0, [0, 0, 0, 1, .. WriteBox(track.SampleEntryType, sampleEntry)]),
                    .. WriteFullBox("stts", 0, 0, [0, 0, 0, 1, .. UInt32(count), 0, 0, 0, 1]),
                    .. compositions,
                    .. WriteFullBox("stsc", 0, 0, [0, 0, 0, 1, 0, 0, 0, 1, .. UInt32(count), 0, 0, 0, 1]),
                    .. WriteFullBox("stsz", 0, 0, [0, 0, 0, 0, .. UInt32(count), .. track.Samples.SelectMany(sample => UInt32(sample.Length))]),
                    .. WriteFullBox("stco", 0, 0, [0, 0, 0, 1, .. UInt32(dataOffset)]),
                ]);
                dataOffset += track.Samples.Sum(sample => sample.Length);
                var media = WriteBox("mdia",
                [
                    .. WriteFullBox("mdhd", 0, 0, [.. new byte[8], 0, 0, 0, 10, .. UInt32(count), 0x55, 0xC4, 0, 0]),
                    .. WriteFullBox("hdlr", 0, 0, [0, 0, 0, 0, .. (t == 0 ? "pict"u8 : "auxv"u8), .. new byte[12], 0]),
                    .. WriteBox("minf", [.. WriteFullBox("vmhd", 0, 1, new byte[8]), .. sampleTable]),
                ]);
                var trackHeader = WriteFullBox("tkhd", 0, 3,
                [
                    .. new byte[8], 0, 0, 0, (byte)(t + 1), 0, 0, 0, 0, .. UInt32(count), .. new byte[16],
                    0, 1, 0, 0, .. new byte[12], 0, 1, 0, 0, .. new byte[12], 0x40, 0, 0, 0,
                    .. UInt16(track.Width), 0, 0, .. UInt16(track.Height), 0, 0,
                ]);
                byte[] trackReferences = t == 1 ? WriteBox("tref", WriteBox("auxl", [0, 0, 0, 1])) : [];
                movie.AddRange(WriteBox("trak", [.. trackHeader, .. trackReferences, .. media]));
            }

            return WriteBox("moov", [.. movie]);
        }

        var moov = BuildMovie(fileType.Length + BuildMovie(0).Length + 8);
        return [.. fileType, .. moov, .. WriteBox("mdat", [.. tracks.SelectMany(track => track.Samples).SelectMany(sample => sample)])];
    }

    public static byte[] WriteBox(string type, ReadOnlySpan<byte> payload)
    {
        var box = new byte[8 + payload.Length];
        BinaryPrimitives.WriteUInt32BigEndian(box, (uint)box.Length);
        Encoding.ASCII.GetBytes(type, box.AsSpan(4, 4));
        payload.CopyTo(box.AsSpan(8));
        return box;
    }

    private static byte[] WriteFullBox(string type, byte version, int flags, ReadOnlySpan<byte> payload)
        => WriteBox(type, [version, (byte)(flags >> 16), (byte)(flags >> 8), (byte)flags, .. payload]);

    private static byte[] UInt32(int value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];

    private static byte[] UInt16(int value) => [(byte)(value >> 8), (byte)value];
}
