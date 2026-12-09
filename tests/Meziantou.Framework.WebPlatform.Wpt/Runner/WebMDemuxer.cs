using System.Buffers.Binary;

namespace Meziantou.Framework.WebPlatform.Wpt.Runner;

/// <summary>
/// Reads the tracks and the frames of a Matroska or WebM file (https://www.matroska.org/technical/elements.html), for the
/// media files of the tests: the blocks of the clusters (simple blocks and block groups, with Xiph, fixed-size and EBML lacing).
/// </summary>
internal static class WebMDemuxer
{
    private const uint EbmlHeader = 0x1A45DFA3;
    private const uint Segment = 0x18538067;
    private const uint Info = 0x1549A966;
    private const uint TimestampScale = 0x2AD7B1;
    private const uint Tracks = 0x1654AE6B;
    private const uint TrackEntry = 0xAE;
    private const uint TrackNumber = 0xD7;
    private const uint TrackType = 0x83;
    private const uint CodecId = 0x86;
    private const uint CodecPrivate = 0x63A2;
    private const uint Audio = 0xE1;
    private const uint SamplingFrequency = 0xB5;
    private const uint Channels = 0x9F;
    private const uint Cluster = 0x1F43B675;
    private const uint ClusterTimestamp = 0xE7;
    private const uint SimpleBlock = 0xA3;
    private const uint BlockGroup = 0xA0;
    private const uint Block = 0xA1;

    /// <summary>Returns whether the data starts with the EBML header of a Matroska or WebM file.</summary>
    public static bool IsWebM(ReadOnlySpan<byte> data) => data.Length >= 4 && BinaryPrimitives.ReadUInt32BigEndian(data) == EbmlHeader;

    /// <summary>Reads the tracks and the frames of the file (the frames of an invalid or truncated part of the file are ignored).</summary>
    public static WebMFile Read(ReadOnlyMemory<byte> file)
    {
        var tracks = new List<WebMTrack>();
        var frames = new List<WebMFrame>();
        var timestampScale = 1_000_000d;
        var data = file.Span;
        var offset = 0;
        while (TryReadElement(data, ref offset, out var id, out var size))
        {
            var length = size < 0 ? data.Length - offset : (int)Math.Min(size, data.Length - offset);
            if (id != Segment)
            {
                offset += length;
                continue;
            }

            var segmentEnd = offset + length;
            while (offset < segmentEnd && TryReadElement(data[..segmentEnd], ref offset, out id, out size))
            {
                // An element of unknown size (a cluster of a live stream) ends at the next element of the segment
                var content = size < 0 ? GetUnknownSizeContent(data[offset..segmentEnd]) : (int)Math.Min(size, segmentEnd - offset);
                var element = file.Slice(offset, content);
                offset += content;
                switch (id)
                {
                    case Info:
                        foreach (var (childId, value) in ReadChildren(element.Span))
                        {
                            if (childId == TimestampScale && ReadUnsigned(element.Span.Slice(value.Offset, value.Length)) is > 0 and var scale)
                            {
                                timestampScale = scale;
                            }
                        }

                        break;

                    case Tracks:
                        foreach (var (childId, value) in ReadChildren(element.Span))
                        {
                            if (childId == TrackEntry)
                            {
                                tracks.Add(ReadTrack(element.Slice(value.Offset, value.Length)));
                            }
                        }

                        break;

                    case Cluster:
                        ReadCluster(element, timestampScale / 1_000_000_000d, frames);
                        break;
                }
            }
        }

        return new WebMFile(tracks, frames);
    }

    /// <summary>The length of the content of an element of unknown size: up to the next cluster, or to the end of the data.</summary>
    private static int GetUnknownSizeContent(ReadOnlySpan<byte> data)
    {
        Span<byte> cluster = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(cluster, Cluster);
        var next = data.Length > 4 ? data[1..].IndexOf(cluster) : -1;
        return next < 0 ? data.Length : next + 1;
    }

    private static WebMTrack ReadTrack(ReadOnlyMemory<byte> entry)
    {
        long number = 0;
        long type = 0;
        var codec = "";
        byte[]? codecPrivate = null;
        double sampleRate = 0;
        long channels = 1;
        var span = entry.Span;
        foreach (var (id, value) in ReadChildren(span))
        {
            var content = span.Slice(value.Offset, value.Length);
            switch (id)
            {
                case TrackNumber:
                    number = ReadUnsigned(content);
                    break;

                case TrackType:
                    type = ReadUnsigned(content);
                    break;

                case CodecId:
                    codec = System.Text.Encoding.ASCII.GetString(content).TrimEnd('\0');
                    break;

                case CodecPrivate:
                    codecPrivate = content.ToArray();
                    break;

                case Audio:
                    foreach (var (audioId, audioValue) in ReadChildren(content))
                    {
                        var audioContent = content.Slice(audioValue.Offset, audioValue.Length);
                        if (audioId == SamplingFrequency)
                        {
                            sampleRate = audioContent.Length switch
                            {
                                4 => BinaryPrimitives.ReadSingleBigEndian(audioContent),
                                8 => BinaryPrimitives.ReadDoubleBigEndian(audioContent),
                                _ => 0,
                            };
                        }
                        else if (audioId == Channels)
                        {
                            channels = ReadUnsigned(audioContent);
                        }
                    }

                    break;
            }
        }

        return new WebMTrack(number, type == 1, type == 2, codec, codecPrivate, sampleRate, (int)Math.Clamp(channels, 1, 255));
    }

    private static void ReadCluster(ReadOnlyMemory<byte> cluster, double tick, List<WebMFrame> frames)
    {
        long clusterTimestamp = 0;
        foreach (var (id, value) in ReadChildren(cluster.Span))
        {
            var content = cluster.Slice(value.Offset, value.Length);
            switch (id)
            {
                case ClusterTimestamp:
                    clusterTimestamp = ReadUnsigned(content.Span);
                    break;

                case SimpleBlock:
                    ReadBlock(content, clusterTimestamp, tick, frames);
                    break;

                case BlockGroup:
                    foreach (var (groupId, groupValue) in ReadChildren(content.Span))
                    {
                        if (groupId == Block)
                        {
                            ReadBlock(content.Slice(groupValue.Offset, groupValue.Length), clusterTimestamp, tick, frames);
                        }
                    }

                    break;
            }
        }
    }

    /// <summary>Reads the frames of a block: the track number, the timestamp relative to the cluster, the flags, then the frames (laced or not).</summary>
    private static void ReadBlock(ReadOnlyMemory<byte> block, long clusterTimestamp, double tick, List<WebMFrame> frames)
    {
        var span = block.Span;
        var offset = 0;
        if (!TryReadVariableInteger(span, ref offset, out var track, out _) || span.Length - offset < 3)
            return;

        var timestamp = (clusterTimestamp + BinaryPrimitives.ReadInt16BigEndian(span[offset..])) * tick;
        var flags = span[offset + 2];
        offset += 3;
        var lacing = (flags >> 1) & 3;
        if (lacing == 0)
        {
            frames.Add(new WebMFrame(track, timestamp, block[offset..]));
            return;
        }

        if (offset >= span.Length)
            return;

        var count = span[offset++] + 1;
        var sizes = new long[count];
        switch (lacing)
        {
            case 1:
                // Xiph lacing: each size but the last is a sequence of bytes, 255 until the last one
                for (var i = 0; i < count - 1; i++)
                {
                    long size = 0;
                    byte value;
                    do
                    {
                        if (offset >= span.Length)
                            return;

                        value = span[offset++];
                        size += value;
                    }
                    while (value == 255);

                    sizes[i] = size;
                }

                break;

            case 3:
                // EBML lacing: the first size, then the signed differences with the previous size
                if (!TryReadVariableInteger(span, ref offset, out sizes[0], out _))
                    return;

                for (var i = 1; i < count - 1; i++)
                {
                    if (!TryReadVariableInteger(span, ref offset, out var difference, out var length))
                        return;

                    sizes[i] = sizes[i - 1] + difference - ((1L << ((7 * length) - 1)) - 1);
                }

                break;
        }

        var remaining = span.Length - offset;
        if (lacing == 2)
        {
            // Fixed-size lacing
            if (remaining % count != 0)
                return;

            Array.Fill(sizes, remaining / count);
        }
        else
        {
            sizes[^1] = remaining - sizes[..^1].Sum();
        }

        foreach (var size in sizes)
        {
            if (size < 0 || size > span.Length - offset)
                return;

            frames.Add(new WebMFrame(track, timestamp, block.Slice(offset, (int)size)));
            offset += (int)size;
        }
    }

    /// <summary>Returns the identifiers and the ranges of the content of the child elements.</summary>
    private static List<(uint Id, (int Offset, int Length) Value)> ReadChildren(ReadOnlySpan<byte> data)
    {
        var children = new List<(uint, (int, int))>();
        var offset = 0;
        while (TryReadElement(data, ref offset, out var id, out var size))
        {
            var length = size < 0 ? data.Length - offset : (int)Math.Min(size, data.Length - offset);
            children.Add((id, (offset, length)));
            offset += length;
        }

        return children;
    }

    /// <summary>Reads the header of an element: its identifier (with its length marker) and the size of its content (-1 when unknown).</summary>
    private static bool TryReadElement(ReadOnlySpan<byte> data, ref int offset, out uint id, out long size)
    {
        id = 0;
        size = 0;
        if (offset >= data.Length || data[offset] < 0x10)
            return false;

        var idLength = System.Numerics.BitOperations.LeadingZeroCount((uint)data[offset]) - 23;
        if (data.Length - offset < idLength)
            return false;

        for (var i = 0; i < idLength; i++)
        {
            id = (id << 8) | data[offset + i];
        }

        var position = offset + idLength;
        if (!TryReadVariableInteger(data, ref position, out size, out var sizeLength))
            return false;

        // All the bits of the value set: the size is unknown
        if (size == (1L << (7 * sizeLength)) - 1)
        {
            size = -1;
        }

        offset = position;
        return true;
    }

    /// <summary>Reads a variable-size integer: the number of leading zeros of the first byte gives its length (1 to 8 bytes).</summary>
    private static bool TryReadVariableInteger(ReadOnlySpan<byte> data, ref int offset, out long value, out int length)
    {
        value = 0;
        length = 0;
        if (offset >= data.Length || data[offset] == 0)
            return false;

        length = System.Numerics.BitOperations.LeadingZeroCount((uint)data[offset]) - 23;
        if (data.Length - offset < length)
            return false;

        value = data[offset] & ((0x80 >> (length - 1)) - 1);
        for (var i = 1; i < length; i++)
        {
            value = (value << 8) | data[offset + i];
        }

        offset += length;
        return true;
    }

    private static long ReadUnsigned(ReadOnlySpan<byte> data)
    {
        long value = 0;
        foreach (var b in data[..Math.Min(data.Length, 8)])
        {
            value = (value << 8) | b;
        }

        return value;
    }
}

/// <summary>The tracks and the frames of a Matroska or WebM file.</summary>
internal sealed record WebMFile(IReadOnlyList<WebMTrack> Tracks, IReadOnlyList<WebMFrame> Frames);

/// <summary>A track of a Matroska or WebM file.</summary>
internal sealed record WebMTrack(long Number, bool IsVideo, bool IsAudio, string CodecId, byte[]? CodecPrivate, double SampleRate, int Channels);

/// <summary>A frame of a track of a Matroska or WebM file, with its timestamp in seconds.</summary>
internal sealed record WebMFrame(long Track, double Timestamp, ReadOnlyMemory<byte> Data);
