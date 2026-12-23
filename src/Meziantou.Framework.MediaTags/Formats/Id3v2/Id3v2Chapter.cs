using System.Buffers.Binary;
using Meziantou.Framework.MediaTags.Internals;

namespace Meziantou.Framework.MediaTags.Formats.Id3v2;

/// <summary>
/// Converts the frames of the ID3v2 chapter addendum, which contain other frames: their headers depend on the version of the tag.
/// </summary>
/// <remarks>See https://id3.org/id3v2-chapters-1.0.</remarks>
internal static class Id3v2Chapter
{
    private const string ChapterFrameId = "CHAP";
    private const string TableOfContentsFrameId = "CTOC";

    private const int FrameHeaderSize = 10;

    public static bool IsChapterFrame(string frameId) => frameId is ChapterFrameId or TableOfContentsFrameId;

    /// <summary>
    /// Converts the content of an ID3v2.3 frame to ID3v2.4. The content is returned as it is when it is malformed.
    /// </summary>
    public static byte[] ConvertV23ToV24(string frameId, ReadOnlySpan<byte> payload)
    {
        if (!TryGetSubFramesOffset(frameId, payload, out var offset))
            return payload.ToArray();

        var result = new List<byte>(payload.Length);
        result.AddRange(payload[..offset]);
        while (offset < payload.Length)
        {
            var remaining = payload[offset..];
            if (!remaining.ContainsAnyExcept((byte)0))
                break;

            if (remaining.Length < FrameHeaderSize || !Id3v2Reader.IsValidFrameId(remaining[..4]))
                return payload.ToArray();

            var size = BinaryPrimitives.ReadUInt32BigEndian(remaining[4..]);
            if (size > remaining.Length - FrameHeaderSize)
                return payload.ToArray();

            var flags = BinaryPrimitives.ReadUInt16BigEndian(remaining[8..]);
            var data = remaining.Slice(FrameHeaderSize, (int)size);
            offset += FrameHeaderSize + (int)size;
            if (GetV24FrameId(Encoding.ASCII.GetString(remaining[..4])) is { } id && TryConvertStoredFrame(data, flags, out var convertedData, out var convertedFlags))
                result.AddRange(Id3v2Writer.BuildFrame(id, convertedData, convertedFlags));
        }

        return [.. result];
    }

    /// <summary>
    /// Converts the stored content of an ID3v2.3 frame to ID3v2.4 without decoding it. The fields its flags add are in another
    /// order, and have another format.
    /// </summary>
    /// <returns><see langword="false"/> when the frame has no equivalent, or must be discarded because the tag is altered.</returns>
    public static bool TryConvertStoredFrame(ReadOnlySpan<byte> data, ushort flags, out byte[] convertedData, out ushort convertedFlags)
    {
        convertedData = [];

        // ID3v2.3 status flags are one bit to the left of their ID3v2.4 equivalents.
        convertedFlags = (ushort)((flags >> 1) & 0x3000);
        if ((flags & 0x8000) != 0 || (flags & Id3v2Reader.V23EncryptionFlag) != 0)
            return false;

        // ID3v2.3: decompressed size, then group identifier. ID3v2.4: group identifier, then synchsafe data length.
        var isCompressed = (flags & Id3v2Reader.V23CompressionFlag) != 0;
        var isGrouped = (flags & Id3v2Reader.V23GroupingFlag) != 0;
        var prefixLength = (isCompressed ? 4 : 0) + (isGrouped ? 1 : 0);
        if (data.Length < prefixLength)
            return false;

        Span<byte> prefix = stackalloc byte[5];
        var length = 0;
        if (isGrouped)
        {
            convertedFlags |= Id3v2Reader.V24GroupingFlag;
            prefix[length++] = data[prefixLength - 1];
        }

        if (isCompressed)
        {
            var decompressedSize = BinaryPrimitives.ReadUInt32BigEndian(data);
            if (decompressedSize > SynchsafeInteger.MaxValue)
                return false;

            convertedFlags |= Id3v2Reader.V24CompressionFlag | Id3v2Reader.V24DataLengthIndicatorFlag;
            SynchsafeInteger.Encode((int)decompressedSize, prefix[length..]);
            length += 4;
        }

        convertedData = [.. prefix[..length], .. data[prefixLength..]];
        return true;
    }

    /// <summary>Gets the ID3v2.4 identifier of a frame inside a chapter, where nothing is regenerated from the properties.</summary>
    private static string? GetV24FrameId(string frameId) => frameId is Id3v2FrameId.YearV23 ? Id3v2FrameId.Year : Id3v2Writer.ConvertV23FrameId(frameId);

    private static bool TryGetSubFramesOffset(string frameId, ReadOnlySpan<byte> payload, out int offset)
    {
        // Both frames start with the null-terminated identifier of the element.
        offset = payload.IndexOf((byte)0) + 1;
        if (offset == 0)
            return false;

        if (frameId == ChapterFrameId)
        {
            // Start time, end time, start offset and end offset
            offset += 16;
            return offset <= payload.Length;
        }

        // Flags, number of entries, and the null-terminated identifiers of these entries
        if (offset + 2 > payload.Length)
            return false;

        var entryCount = payload[offset + 1];
        offset += 2;
        for (var i = 0; i < entryCount; i++)
        {
            var length = payload[offset..].IndexOf((byte)0);
            if (length < 0)
                return false;

            offset += length + 1;
        }

        return true;
    }
}
