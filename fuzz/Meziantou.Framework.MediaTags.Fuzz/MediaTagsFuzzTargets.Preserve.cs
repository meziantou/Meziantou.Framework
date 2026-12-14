using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.MediaTags.Fuzz;

/// <summary>
/// Checks the values <see cref="MediaTagInfo"/> does not expose but a read-modify-write of another field keeps: the repeated
/// Vorbis comments, the full dates and the additional ID3v2 genres.
/// </summary>
public static partial class MediaTagsFuzzTargets
{
    /// <summary>The comments whose value is not stored as text, so it can be reformatted, and the one the target changes.</summary>
    private static readonly string[] ReformattedVorbisNames =
    [
        "TITLE", "TRACKNUMBER", "TRACKTOTAL", "DISCNUMBER", "DISCTOTAL", "BPM", "COMPILATION", "METADATA_BLOCK_PICTURE",
        "REPLAYGAIN_TRACK_GAIN", "REPLAYGAIN_TRACK_PEAK", "REPLAYGAIN_ALBUM_GAIN", "REPLAYGAIN_ALBUM_PEAK",
    ];

    /// <summary>
    /// <c>length, comments</c>: <c>comments</c> is a list of Vorbis comments separated by a new line, read from a FLAC file.
    /// <c>length</c> (16-bit little-endian) selects where the file is truncated.
    /// </summary>
    [FuzzTarget("mediatags-vorbis-comments")]
    [FuzzSeedSource(nameof(GetVorbisCommentsSeeds))]
    [FuzzDictionary(nameof(VorbisCommentsTokens))]
    internal static void VorbisComments(byte truncatedLengthByte1, byte truncatedLengthByte2, ReadOnlySpan<byte> data)
    {
        var truncatedLength = truncatedLengthByte1 | (truncatedLengthByte2 << 8);
        var comments = Encoding.UTF8.GetString(data).Split('\n').Where(comment => comment.Contains('=', StringComparison.Ordinal)).ToList();
        var file = BuildFlac(comments);

        var truncated = MediaFile.ReadTags(new MemoryStream(file[..(truncatedLength % file.Length)], writable: false), MediaFormat.Flac);
        FuzzAssert.False(truncated.IsSuccess, $"A FLAC file truncated to {truncatedLength % file.Length} of {file.Length} bytes is read");

        var read = MediaFile.ReadTags(new MemoryStream(file, writable: false), MediaFormat.Flac);
        FuzzAssert.True(read.IsSuccess, $"The file does not read: {read.Error} {read.ErrorMessage}");
        read.Value.Title = "Changed";

        var output = new MemoryStream();
        var write = MediaFile.WriteTags(new MemoryStream(file, writable: false), output, read.Value, MediaFormat.Flac);
        var areNamesValid = read.Value.CustomFields.Keys.All(IsValidVorbisName);
        FuzzAssert.Equal(areNamesValid, write.IsSuccess, $"The result of the write does not match the names of the comments: {write.ErrorMessage}");
        if (!write.IsSuccess)
        {
            FuzzAssert.Equal(MediaTagError.InvalidTagData, write.Error, $"The write fails with another error: {write.ErrorMessage}");
            return;
        }

        FuzzAssert.Equal(DescribeVorbisComments(comments), DescribeVorbisComments(ReadFlacComments(output.ToArray())), "Changing the title changes the other comments");

        // A changed field replaces all of its values
        var artist = read.Value.Artist + "x";
        read.Value.Artist = artist;
        var changed = new MemoryStream();
        FuzzAssert.True(MediaFile.WriteTags(new MemoryStream(file, writable: false), changed, read.Value, MediaFormat.Flac).IsSuccess, "The changed artist cannot be written");
        var artists = ReadFlacComments(changed.ToArray()).Where(comment => GetVorbisName(comment) is "ARTIST");
        FuzzAssert.Equal(artist, string.Join('\n', artists.Select(comment => comment[(comment.IndexOf('=', StringComparison.Ordinal) + 1)..])), "The changed artist does not replace the others");
    }

    /// <summary><c>version, date, genre</c>: the content of the date and genre frames of an ID3v2.3 or ID3v2.4 tag, separated by a new line.</summary>
    [FuzzTarget("mediatags-id3v2-values")]
    [FuzzSeedSource(nameof(GetId3v2ValuesSeeds))]
    [FuzzDictionary(nameof(Id3v2ValuesTokens))]
    internal static void Id3v2Values(byte versionByte, ReadOnlySpan<byte> data)
    {
        var version = (versionByte & 1) is 0 ? (byte)4 : (byte)3;
        var separator = data.IndexOf((byte)'\n');
        var date = separator < 0 ? [] : data[..separator];
        var genre = data[(separator + 1)..];
        var file = BuildId3v2(version, ("TDRC", (byte[])[3, .. date]), ("TCON", (byte[])[3, .. genre]));
        var options = new MediaTagWriteOptions { WriteId3v1Tag = false, Id3v2PaddingSize = 0 };

        var read = MediaFile.ReadTags(new MemoryStream(file, writable: false), MediaFormat.Mp3).Value;
        FuzzAssert.False(read.Genre?.Contains('\0', StringComparison.Ordinal) is true, "The genre has a null character");

        var written = Rewrite(file, read);
        var writtenFrames = ReadId3v2Frames(written);
        if (read.Year is not null)
        {
            FuzzAssert.Equal(Encoding.UTF8.GetString(date).TrimEnd('\0'), writtenFrames.GetValueOrDefault("TDRC"), "Changing the title changes the date");
        }

        var readBack = MediaFile.ReadTags(new MemoryStream(written, writable: false), MediaFormat.Mp3).Value;
        FuzzAssert.Equal(read.Year, readBack.Year, "Changing the title changes the year");
        FuzzAssert.Equal(read.Genre ?? "", readBack.Genre ?? "", "Changing the title changes the genre");

        var rewrittenFrames = ReadId3v2Frames(Rewrite(written, readBack));
        FuzzAssert.Equal(writtenFrames.GetValueOrDefault("TCON"), rewrittenFrames.GetValueOrDefault("TCON"), "Writing the genres again changes them");
        FuzzAssert.Equal(writtenFrames.GetValueOrDefault("TDRC"), rewrittenFrames.GetValueOrDefault("TDRC"), "Writing the date again changes it");

        byte[] Rewrite(byte[] input, MediaTagInfo tags)
        {
            tags.Title = "Changed";
            var output = new MemoryStream();
            var result = MediaFile.WriteTags(new MemoryStream(input, writable: false), output, tags, MediaFormat.Mp3, options);
            FuzzAssert.True(result.IsSuccess, $"The write fails: {result.Error} {result.ErrorMessage}");
            return output.ToArray();
        }
    }

    private static bool IsValidVorbisName(string name) => name.All(c => c is >= ' ' and <= '}' and not '=');

    private static string GetVorbisName(string comment) => comment[..comment.IndexOf('=', StringComparison.Ordinal)].ToUpperInvariant() switch
    {
        "DESCRIPTION" => "COMMENT",
        "UNSYNCEDLYRICS" => "LYRICS",
        "MUSICBRAINZ TRACK ID" => "MUSICBRAINZ_TRACKID",
        "MUSICBRAINZ ARTIST ID" => "MUSICBRAINZ_ARTISTID",
        "MUSICBRAINZ ALBUM ID" => "MUSICBRAINZ_ALBUMID",
        "MUSICBRAINZ RELEASE GROUP ID" => "MUSICBRAINZ_RELEASEGROUPID",
        var name => name,
    };

    private static string DescribeVorbisComments(List<string> comments)
    {
        var lines = comments
            .Select(comment => (Name: GetVorbisName(comment), Value: comment[(comment.IndexOf('=', StringComparison.Ordinal) + 1)..]))
            .Where(comment => !ReformattedVorbisNames.Contains(comment.Name, StringComparer.Ordinal))
            .GroupBy(comment => comment.Name, StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .SelectMany(group =>
            {
                // A date that cannot be parsed is a custom field, which is not written next to the date
                var values = group.Select(comment => comment.Value);
                return (group.Key is "DATE" ? values.Order(StringComparer.Ordinal) : values).Select(value => FuzzAssert.Format(group.Key) + " = " + FuzzAssert.Format(value));
            });
        return string.Join('\n', lines);
    }

    /// <summary>Builds a FLAC file without audio: its STREAMINFO block and a block of the given comments.</summary>
    private static byte[] BuildFlac(List<string> comments)
    {
        var block = new List<byte>();
        block.AddRange(new byte[4]);
        AddInt32(comments.Count);
        foreach (var comment in comments)
        {
            var bytes = Encoding.UTF8.GetBytes(comment);
            AddInt32(bytes.Length);
            block.AddRange(bytes);
        }

        return [.. "fLaC"u8, 0, 0, 0, 34, .. new byte[34], 0x84, (byte)(block.Count >> 16), (byte)(block.Count >> 8), (byte)block.Count, .. block];

        void AddInt32(int value) => block.AddRange(BitConverter.GetBytes(value));
    }

    private static List<string> ReadFlacComments(byte[] file)
    {
        var result = new List<string>();
        var offset = 4;
        while (offset + 4 <= file.Length)
        {
            var type = file[offset] & 0x7F;
            var isLast = (file[offset] & 0x80) is not 0;
            var size = (file[offset + 1] << 16) | (file[offset + 2] << 8) | file[offset + 3];
            offset += 4;
            if (type is 4)
            {
                var position = offset + 4 + ReadInt32(offset);
                var count = ReadInt32(position);
                position += 4;
                for (var i = 0; i < count; i++)
                {
                    var length = ReadInt32(position);
                    result.Add(Encoding.UTF8.GetString(file, position + 4, length));
                    position += 4 + length;
                }
            }

            offset += size;
            if (isLast)
                break;
        }

        return result;

        int ReadInt32(int position) => BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(position));
    }

    private static byte[] BuildId3v2(byte version, params (string Id, byte[] Data)[] frames)
    {
        var body = new List<byte>();
        foreach (var (id, data) in frames)
        {
            body.AddRange(Encoding.ASCII.GetBytes(id));
            body.AddRange(version is 4 ? Synchsafe(data.Length) : [(byte)(data.Length >> 24), (byte)(data.Length >> 16), (byte)(data.Length >> 8), (byte)data.Length]);
            body.AddRange([0, 0]);
            body.AddRange(data);
        }

        return [.. "ID3"u8, version, 0, 0, .. Synchsafe(body.Count), .. body, 0xFF, 0xFB, 0x90, 0x00];

        static byte[] Synchsafe(int value) => [(byte)((value >> 21) & 0x7F), (byte)((value >> 14) & 0x7F), (byte)((value >> 7) & 0x7F), (byte)(value & 0x7F)];
    }

    /// <summary>Reads the text of the UTF-8 text frames of the ID3v2.4 tag the writer produces.</summary>
    private static Dictionary<string, string> ReadId3v2Frames(byte[] file)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var end = 10 + ReadSynchsafe(6);
        var offset = 10;
        while (offset + 10 <= end)
        {
            var size = ReadSynchsafe(offset + 4);
            if (file[offset] is (byte)'T')
            {
                result[Encoding.ASCII.GetString(file, offset, 4)] = Encoding.UTF8.GetString(file, offset + 11, size - 1);
            }

            offset += 10 + size;
        }

        return result;

        int ReadSynchsafe(int position) => (file[position] << 21) | (file[position + 1] << 14) | (file[position + 2] << 7) | file[position + 3];
    }

    private static IEnumerable<(string Name, byte[] Data)> GetVorbisCommentsSeeds()
    {
        (string Name, string Comments)[] seeds =
        [
            ("empty", ""),
            ("repeated", "ARTIST=Alice\nMOOD=Happy\nartist=Bob\nMood=Sad\nGENRE=Rock\nGENRE=Pop"),
            ("aliases", "DESCRIPTION=a\nCOMMENT=b\nUNSYNCEDLYRICS=c\nLYRICS=d\nMusicBrainz Track Id=e\nMUSICBRAINZ_TRACKID=f"),
            ("dates", "DATE=2024-07-26\nDATE=2024\nDATE=unknown\nDATE=other\nDATE=2020-01-01T10:20:30Z"),
            ("numbers", "TRACKNUMBER=3\nTRACKNUMBER=4/10\nTRACKTOTAL=12\nDISCNUMBER=A1\nBPM=1\nBPM=2\nCOMPILATION=1\nCOMPILATION=0"),
            ("replaygain", "REPLAYGAIN_TRACK_GAIN=-1.00 dB\nREPLAYGAIN_TRACK_GAIN=-2.00 dB\nREPLAYGAIN_ALBUM_PEAK=loud"),
            ("invalid-names", "é=value"),
            ("control-name", "A\tB=value"),
            ("name-limits", " }=value\n=empty name"),
            ("tilde-name", "A~=value"),
        ];
        foreach (var (name, comments) in seeds)
        {
            foreach (var length in (byte[])[4, 6, 20, 42])
            {
                yield return (string.Create(CultureInfo.InvariantCulture, $"{name}-{length}"), [length, 0, .. Encoding.UTF8.GetBytes(comments)]);
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetId3v2ValuesSeeds()
    {
        string[] values = ["2024\n17", "2024-07-26T14:30\n17\0Pop", "2024\u00002025\n\0Rock\0\0Pop", "unknown\n(51)(39)", "2024-07-26\n(4)Eurodisco", "\n(17)((text)", "20240726\nRX\0CR\0(RX)", "2024\n(200)\0255", "2024\n(17)17\0(17)(foo"];
        for (var i = 0; i < values.Length; i++)
        {
            for (byte version = 0; version < 2; version++)
            {
                yield return (string.Create(CultureInfo.InvariantCulture, $"{i}-{version}"), [version, .. Encoding.UTF8.GetBytes(values[i])]);
            }
        }
    }
}
