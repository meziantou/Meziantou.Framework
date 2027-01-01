using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.MediaTags.Fuzz;

/// <summary>
/// Checks the values <see cref="MediaTagInfo"/> does not expose but a read-modify-write of another field keeps: the repeated
/// Vorbis comments, the full dates, the dates that cannot be parsed and the additional ID3v2 genres.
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
        CheckVorbisPositions(comments, output.ToArray());

        // A changed field replaces all of its values
        var artist = read.Value.Artist + "x";
        read.Value.Artist = artist;
        var changed = new MemoryStream();
        FuzzAssert.True(MediaFile.WriteTags(new MemoryStream(file, writable: false), changed, read.Value, MediaFormat.Flac).IsSuccess, "The changed artist cannot be written");
        var artists = ReadFlacComments(changed.ToArray()).Where(comment => GetVorbisName(comment) is "ARTIST");
        FuzzAssert.Equal(artist, string.Join('\n', artists.Select(comment => comment[(comment.IndexOf('=', StringComparison.Ordinal) + 1)..])), "The changed artist does not replace the others");

        CheckVorbisFallbackNames(comments, file, read.Value);
        CheckVorbisCommentBlocks(comments);
    }

    /// <summary>Checks that the comments are kept when each one is in its own block.</summary>
    private static void CheckVorbisCommentBlocks(List<string> comments)
    {
        // The names that only apply without a main one are read at the end of their block
        comments = [.. comments.Where(comment => !IsFallback(comment))];
        var file = BuildFlac(comments, commentsPerBlock: 1);
        var tags = MediaFile.ReadTags(new MemoryStream(file, writable: false), MediaFormat.Flac).Value;
        tags.Title = "Changed";

        var output = new MemoryStream();
        var write = MediaFile.WriteTags(new MemoryStream(file, writable: false), output, tags, MediaFormat.Flac);
        FuzzAssert.True(write.IsSuccess, $"The tags of several blocks cannot be written: {write.ErrorMessage}");
        FuzzAssert.Equal(DescribeVorbisComments(comments), DescribeVorbisComments(ReadFlacComments(output.ToArray())), "Changing the title changes the other comments of several blocks");
        CheckVorbisPositions(comments, output.ToArray());
    }

    /// <summary>Checks that the track and disc comments of a file, and those of the file written from it, are all kept.</summary>
    private static void CheckVorbisPositions(List<string> comments, byte[] written)
    {
        var writtenComments = ReadFlacComments(written);
        foreach (var (numberName, totalName) in (ReadOnlySpan<(string, string)>)[("TRACKNUMBER", "TRACKTOTAL"), ("DISCNUMBER", "DISCTOTAL")])
        {
            // A number with a total, such as "3/12", is written as two comments
            if (comments.Any(comment => GetVorbisName(comment) == numberName && comment.Contains('/', StringComparison.Ordinal)))
                continue;

            foreach (var name in (ReadOnlySpan<string>)[numberName, totalName])
            {
                FuzzAssert.Equal(comments.Count(comment => GetVorbisName(comment) == name), writtenComments.Count(comment => GetVorbisName(comment) == name), $"Changing the title changes the number of {name} comments");
            }
        }

        var rewritten = new MemoryStream();
        var tags = MediaFile.ReadTags(new MemoryStream(written, writable: false), MediaFormat.Flac).Value;
        FuzzAssert.True(MediaFile.WriteTags(new MemoryStream(written, writable: false), rewritten, tags, MediaFormat.Flac).IsSuccess, "The written file cannot be written again");
        FuzzAssert.Equal(Describe(writtenComments), Describe(ReadFlacComments(rewritten.ToArray())), "Writing the tags read from a written file changes the track and disc comments");

        static string Describe(List<string> comments)
            => string.Join('\n', comments.Where(comment => GetVorbisName(comment) is "TRACKNUMBER" or "TRACKTOTAL" or "DISCNUMBER" or "DISCTOTAL").Select(comment => FuzzAssert.Format(comment)));
    }

    /// <summary>Checks that the main names win over TOTALTRACKS, TOTALDISCS and YEAR, and that changing the properties leaves none of them with an old value.</summary>
    private static void CheckVorbisFallbackNames(List<string> comments, byte[] file, MediaTagInfo tags)
    {
        var mainFile = BuildFlac([.. comments.Where(comment => !IsFallback(comment))]);
        var main = MediaFile.ReadTags(new MemoryStream(mainFile, writable: false), MediaFormat.Flac).Value;
        FuzzAssert.Equal(main.TrackTotal ?? GetFallbackNumber("TOTALTRACKS"), tags.TrackTotal, "The track total is not the one of the main names, or else of TOTALTRACKS");
        FuzzAssert.Equal(main.DiscTotal ?? GetFallbackNumber("TOTALDISCS"), tags.DiscTotal, "The disc total is not the one of the main names, or else of TOTALDISCS");
        if (main.Year is not null)
        {
            FuzzAssert.Equal(main.Year, tags.Year, "The year is not the one of DATE");
        }

        var trackTotal = tags.TrackTotal is 15 ? 16 : 15;
        var discTotal = tags.DiscTotal is 15 ? 16 : 15;
        var year = tags.Year is 2015 ? 2016 : 2015;
        (tags.TrackTotal, tags.DiscTotal, tags.Year) = (trackTotal, discTotal, year);
        var output = new MemoryStream();
        FuzzAssert.True(MediaFile.WriteTags(new MemoryStream(file, writable: false), output, tags, MediaFormat.Flac).IsSuccess, "The changed totals and year cannot be written");

        // The aliases that are left are the custom fields, whose value does not parse
        var fallbacks = ReadFlacComments(output.ToArray()).Where(IsFallback).ToList();
        var readBack = MediaFile.ReadTags(new MemoryStream(BuildFlac(fallbacks), writable: false), MediaFormat.Flac).Value;
        FuzzAssert.True(readBack is { TrackTotal: null, DiscTotal: null, Year: null }, "An alias keeps an old value");

        output.Position = 0;
        var written = MediaFile.ReadTags(output, MediaFormat.Flac).Value;
        FuzzAssert.Equal((trackTotal, discTotal, year), (written.TrackTotal ?? -1, written.DiscTotal ?? -1, written.Year ?? -1), "The changed totals and year do not read back");

        int? GetFallbackNumber(string name)
        {
            foreach (var comment in comments)
            {
                var separator = comment.IndexOf('=', StringComparison.Ordinal);
                if (comment[..separator].ToUpperInvariant() == name && int.TryParse(comment.AsSpan(separator + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var value))
                    return value;
            }

            return null;
        }
    }

    private static bool IsFallback(string comment) => comment[..comment.IndexOf('=', StringComparison.Ordinal)].ToUpperInvariant() is "TOTALTRACKS" or "TOTALDISCS" or "YEAR";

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
        if (read.Year is not null || date.ContainsAnyExcept((byte)0))
        {
            FuzzAssert.Equal(Encoding.UTF8.GetString(date).TrimEnd('\0'), writtenFrames.GetValueOrDefault("TDRC")?.TrimEnd('\0'), "Changing the title changes the date");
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

    /// <summary>
    /// <c>version, id, frames</c>: the frames of an ID3v2.3 or ID3v2.4 tag, separated by a new line, after the ID to write. A frame is
    /// <c>U</c> then the content of a <c>UFID</c> frame, or <c>T</c> then the description, a null character and the text of a <c>TXXX</c> frame.
    /// </summary>
    [FuzzTarget("mediatags-id3v2-identifiers")]
    [FuzzSeedSource(nameof(GetId3v2IdentifiersSeeds))]
    [FuzzDictionary(nameof(Id3v2IdentifiersTokens))]
    internal static void Id3v2Identifiers(byte versionByte, ReadOnlySpan<byte> data)
    {
        var separator = data.IndexOf((byte)'\n');
        var newId = Encoding.UTF8.GetString(separator < 0 ? data : data[..separator]);
        data = separator < 0 ? [] : data[(separator + 1)..];

        var frames = new List<(string Id, byte[] Data)>();
        while (!data.IsEmpty)
        {
            separator = data.IndexOf((byte)'\n');
            var line = separator < 0 ? data : data[..separator];
            data = separator < 0 ? [] : data[(separator + 1)..];
            if (line is [(byte)'U', .. var identifier])
            {
                frames.Add(("UFID", identifier.ToArray()));
            }
            else if (line is [(byte)'T', .. var text])
            {
                frames.Add(("TXXX", [3, .. text]));
            }
        }

        var file = BuildId3v2((versionByte & 1) is 0 ? (byte)4 : (byte)3, [.. frames]);
        var expected = GetIds(frames, "UFID").Concat(GetIds(frames, "TXXX")).FirstOrDefault();
        FuzzAssert.Equal(expected, Read(file).MusicBrainzTrackId, "The recording ID is not the one of the UFID frame, or else of the TXXX frame");

        foreach (var id in new[] { expected, newId, null })
        {
            var tags = Read(file);
            tags.MusicBrainzTrackId = id;
            // An identifier that is not text is not read when the tag has another ID, as there is one per owner
            CheckWrite(tags, id, keepUnreadable: id is null && expected is null);

            // The tags do not have the native fields of the file, which are kept
            CheckWrite(new MediaTagInfo { MusicBrainzTrackId = id }, id, keepUnreadable: id is null);
        }

        static MediaTagInfo Read(byte[] file) => MediaFile.ReadTags(new MemoryStream(file, writable: false), MediaFormat.Mp3).Value;

        void CheckWrite(MediaTagInfo tags, string? id, bool keepUnreadable)
        {
            var output = new MemoryStream();
            var result = MediaFile.WriteTags(new MemoryStream(file, writable: false), output, tags, MediaFormat.Mp3, new MediaTagWriteOptions { WriteId3v1Tag = false, Id3v2PaddingSize = 0 });
            FuzzAssert.True(result.IsSuccess, $"The write fails: {result.Error} {result.ErrorMessage}");

            var written = output.ToArray();
            var writtenFrames = written.AsSpan().StartsWith("ID3"u8) ? ReadId3v2FrameList(written) : [];
            var ids = GetIds(writtenFrames, "UFID").Concat(GetIds(writtenFrames, "TXXX"));
            var firstId = id is null ? null : GetFirstValue(id);
            FuzzAssert.Equal(FuzzAssert.Format(firstId), string.Join(", ", ids.Select(FuzzAssert.Format).DefaultIfEmpty(FuzzAssert.Format(null))), "The recording IDs of the written file are not the one of the property");
            FuzzAssert.Equal(firstId, Read(written).MusicBrainzTrackId, "The recording ID does not read back");
            FuzzAssert.Equal(DescribeOtherIdentifiers(frames, keepUnreadable), DescribeOtherIdentifiers(writtenFrames, keepUnreadable: true), "The other UFID frames change");
        }

        static IEnumerable<string> GetIds(List<(string Id, byte[] Data)> frames, string frameId)
        {
            foreach (var (name, content) in frames)
            {
                if (name != frameId)
                    continue;

                var start = frameId is "UFID" ? 0 : 1;
                var end = Array.IndexOf(content, (byte)0);
                if (end < 0)
                    continue;

                var owner = Encoding.UTF8.GetString(content, start, end - start);
                var value = Encoding.UTF8.GetString(content, end + 1, content.Length - end - 1).TrimEnd('\0');
                if (frameId is "TXXX")
                    value = GetFirstValue(value);

                if (frameId is "UFID" ? owner is "http://musicbrainz.org" && IsReadableIdentifier(value) : owner.ToUpperInvariant() is "MUSICBRAINZ TRACK ID" or "MUSICBRAINZ_TRACKID")
                    yield return value;
            }
        }

        static bool IsReadableIdentifier(string value) => value.Length > 0 && value.All(c => c is >= ' ' and <= '~');

        static string DescribeOtherIdentifiers(List<(string Id, byte[] Data)> frames, bool keepUnreadable)
            => string.Join('\n', frames.Where(frame => frame.Id is "UFID" && !GetIds([frame], "UFID").Any() && (keepUnreadable || !frame.Data.AsSpan().StartsWith("http://musicbrainz.org\0"u8))).Select(frame => Convert.ToHexString(frame.Data)));
    }

    /// <summary>
    /// <c>track gain, album gain, comments</c>: the gains to write, as signed bytes in dB, then the comments of an Opus file, separated by a new line.
    /// </summary>
    [FuzzTarget("mediatags-opus-gains")]
    [FuzzSeedSource(nameof(GetOpusGainsSeeds))]
    [FuzzDictionary(nameof(OpusGainsTokens))]
    internal static void OpusGains(byte trackGainByte, byte albumGainByte, ReadOnlySpan<byte> data)
    {
        var comments = Encoding.UTF8.GetString(data).Split('\n').Where(comment => comment.Contains('=', StringComparison.Ordinal)).ToList();
        if (comments.Sum(comment => Encoding.UTF8.GetByteCount(comment) + 4) > 50_000)
            return;

        var file = BuildOpus(comments);
        var tags = Read(file);

        // The ReplayGain comments are read as in a FLAC file, but the valid R128 ones win
        var replayGain = MediaFile.ReadTags(new MemoryStream(BuildFlac(comments), writable: false), MediaFormat.Flac).Value.ReplayGain;
        var trackGain = GetR128Gain("R128_TRACK_GAIN") ?? replayGain?.TrackGain;
        var albumGain = GetR128Gain("R128_ALBUM_GAIN") ?? replayGain?.AlbumGain;
        FuzzAssert.Equal((trackGain, albumGain), (tags.ReplayGain?.TrackGain, tags.ReplayGain?.AlbumGain), "The gains are not the ones of the R128 comments, or else of the ReplayGain ones");
        FuzzAssert.Equal((replayGain?.TrackPeak, replayGain?.AlbumPeak), (tags.ReplayGain?.TrackPeak, tags.ReplayGain?.AlbumPeak), "The peaks differ from the ones of a FLAC file");
        if (!tags.CustomFields.Keys.All(IsValidVorbisName))
            return;

        CheckWrite(tags.ReplayGain);
        CheckWrite((tags.ReplayGain ?? default) with { TrackGain = (sbyte)trackGainByte, AlbumGain = (sbyte)albumGainByte });
        CheckWrite((tags.ReplayGain ?? default) with { TrackGain = null });
        CheckWrite(null);

        static MediaTagInfo Read(byte[] file) => MediaFile.ReadTags(new MemoryStream(file, writable: false), MediaFormat.OggOpus).Value;

        static bool HasName(string comment, string name) => comment[..comment.IndexOf('=', StringComparison.Ordinal)].ToUpperInvariant() == name;

        void CheckWrite(ReplayGainInfo? gain)
        {
            var newTags = Read(file);
            newTags.Title = "Changed";
            newTags.ReplayGain = gain;
            var output = new MemoryStream();
            var result = MediaFile.WriteTags(new MemoryStream(file, writable: false), output, newTags, MediaFormat.OggOpus);
            FuzzAssert.True(result.IsSuccess, $"The write fails: {result.Error} {result.ErrorMessage}");

            var expected = new MediaTagInfo { ReplayGain = gain };
            RoundOpusGains(expected, MediaFormat.OggOpus);
            var written = output.ToArray();
            var writtenGain = Read(written).ReplayGain;
            FuzzAssert.Equal((expected.ReplayGain?.TrackGain, expected.ReplayGain?.AlbumGain), (writtenGain?.TrackGain, writtenGain?.AlbumGain), "The gains do not read back");

            var writtenComments = ReadOpusComments(written);
            foreach (var (value, r128Name, replayGainName) in ((double?, string, string)[])[(gain?.TrackGain, "R128_TRACK_GAIN", "REPLAYGAIN_TRACK_GAIN"), (gain?.AlbumGain, "R128_ALBUM_GAIN", "REPLAYGAIN_ALBUM_GAIN")])
            {
                if (value is not null)
                {
                    FuzzAssert.Equal(1, writtenComments.Count(comment => HasName(comment, r128Name) || HasName(comment, replayGainName)), $"The file does not have a single comment for {r128Name}");
                    FuzzAssert.Equal(GetR128Units(value.Value) is not null, writtenComments.Any(comment => HasName(comment, r128Name)), $"The gain {value} is not stored in the expected comment");
                }
            }

            FuzzAssert.Equal(DescribeVorbisComments([.. comments.Where(comment => !IsR128(comment))]), DescribeVorbisComments([.. writtenComments.Where(comment => !IsR128(comment))]), "Changing the gains changes the other comments");
        }

        static bool IsR128(string comment) => HasName(comment, "R128_TRACK_GAIN") || HasName(comment, "R128_ALBUM_GAIN");

        double? GetR128Gain(string name)
        {
            foreach (var comment in comments)
            {
                var value = comment.AsSpan(comment.IndexOf('=', StringComparison.Ordinal) + 1);
                if (HasName(comment, name) && !value.ContainsAnyExcept("+-0123456789") && int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var units) && units is >= -32768 and <= 32767)
                    return (units / 256d) + 5;
            }

            return null;
        }
    }

    private static bool IsValidVorbisName(string name) => name.All(c => c is >= ' ' and <= '}' and not '=');

    private static string GetVorbisName(string comment) => comment[..comment.IndexOf('=', StringComparison.Ordinal)].ToUpperInvariant() switch
    {
        "DESCRIPTION" => "COMMENT",
        "UNSYNCEDLYRICS" => "LYRICS",
        "YEAR" => "DATE",
        "TOTALTRACKS" => "TRACKTOTAL",
        "TOTALDISCS" => "DISCTOTAL",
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

    /// <summary>Builds a FLAC file without audio: its STREAMINFO block and the blocks of the given comments, a single one by default.</summary>
    private static byte[] BuildFlac(List<string> comments, int commentsPerBlock = int.MaxValue)
    {
        var file = new List<byte>([.. "fLaC"u8, 0, 0, 0, 34, .. new byte[34]]);
        var start = 0;
        do
        {
            var count = Math.Min(commentsPerBlock, comments.Count - start);
            var block = BuildCommentBlock(comments.GetRange(start, count));
            start += count;
            file.AddRange([(byte)(start == comments.Count ? 0x84 : 0x04), (byte)(block.Length >> 16), (byte)(block.Length >> 8), (byte)block.Length]);
            file.AddRange(block);
        }
        while (start < comments.Count);

        return [.. file];
    }

    private static byte[] BuildCommentBlock(List<string> comments)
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

        return [.. block];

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
                result.AddRange(ReadCommentBlock(file.AsSpan(offset, size)));
            }

            offset += size;
            if (isLast)
                break;
        }

        return result;
    }

    private static List<string> ReadCommentBlock(ReadOnlySpan<byte> block)
    {
        var result = new List<string>();
        block = block[(4 + BinaryPrimitives.ReadInt32LittleEndian(block))..];
        var count = BinaryPrimitives.ReadInt32LittleEndian(block);
        block = block[4..];
        for (var i = 0; i < count; i++)
        {
            var length = BinaryPrimitives.ReadInt32LittleEndian(block);
            result.Add(Encoding.UTF8.GetString(block.Slice(4, length)));
            block = block[(4 + length)..];
        }

        return result;
    }

    /// <summary>Builds an Opus file without audio: its identification header and the given comments, each in a page.</summary>
    private static byte[] BuildOpus(List<string> comments)
    {
        return
        [
            .. BuildPage(headerType: 2, sequence: 0, [.. "OpusHead"u8, 1, 2, 0, 0, 0x80, 0xBB, 0, 0, 0, 0, 0]),
            .. BuildPage(headerType: 4, sequence: 1, [.. "OpusTags"u8, .. BuildCommentBlock(comments)]),
        ];

        static byte[] BuildPage(byte headerType, byte sequence, byte[] packet)
        {
            byte[] lacing = [.. Enumerable.Repeat((byte)255, packet.Length / 255), (byte)(packet.Length % 255)];
            byte[] page = [.. "OggS"u8, 0, headerType, .. new byte[8], 1, 0, 0, 0, sequence, 0, 0, 0, 0, 0, 0, 0, checked((byte)lacing.Length), .. lacing, .. packet];
            var checksum = 0u;
            foreach (var value in page)
            {
                checksum ^= (uint)value << 24;
                for (var i = 0; i < 8; i++)
                {
                    checksum = (checksum & 0x8000_0000) is 0 ? checksum << 1 : (checksum << 1) ^ 0x04C1_1DB7;
                }
            }

            BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(22), checksum);
            return page;
        }
    }

    /// <summary>Reads the comments of a file <see cref="BuildOpus"/> built, or that was written from one.</summary>
    private static List<string> ReadOpusComments(byte[] file)
    {
        var packets = new List<byte>();
        var offset = 0;
        for (var page = 0; offset < file.Length; page++)
        {
            var segmentCount = file[offset + 26];
            var size = file.AsSpan(offset + 27, segmentCount).ToArray().Sum(value => value);
            offset += 27 + segmentCount;
            if (page > 0)
            {
                packets.AddRange(file.AsSpan(offset, size));
            }

            offset += size;
        }

        return ReadCommentBlock(packets.ToArray().AsSpan("OpusTags"u8.Length));
    }

    /// <summary>Rounds the gains to the 1/256 dB an Opus file stores, when they are in the range of its comments: -128 to 128 dB around the 5 dB between the two references.</summary>
    private static void RoundOpusGains(MediaTagInfo tags, MediaFormat format)
    {
        if (format is not MediaFormat.OggOpus || tags.ReplayGain is not { } gain)
            return;

        tags.ReplayGain = gain with { TrackGain = Round(gain.TrackGain), AlbumGain = Round(gain.AlbumGain) };

        static double? Round(double? value) => value is not null && GetR128Units(value.Value) is { } units ? (units / 256) + 5 : value;
    }

    private static double? GetR128Units(double gain)
    {
        var units = Math.Round((gain - 5) * 256, MidpointRounding.ToEven);
        return units is >= -32768 and <= 32767 ? units : null;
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
        foreach (var (id, data) in ReadId3v2FrameList(file))
        {
            if (id[0] is 'T')
            {
                result[id] = Encoding.UTF8.GetString(data, 1, data.Length - 1);
            }
        }

        return result;
    }

    /// <summary>Reads the frames of the ID3v2.4 tag the writer produces.</summary>
    private static List<(string Id, byte[] Data)> ReadId3v2FrameList(byte[] file)
    {
        var result = new List<(string Id, byte[] Data)>();
        var end = 10 + ReadSynchsafe(6);
        var offset = 10;
        while (offset + 10 <= end)
        {
            var size = ReadSynchsafe(offset + 4);
            result.Add((Encoding.ASCII.GetString(file, offset, 4), file[(offset + 10)..(offset + 10 + size)]));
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
            ("equal-numbers", "TRACKNUMBER=3\nTRACKNUMBER=3\nTRACKTOTAL=12\nTRACKTOTAL=12\nDISCNUMBER=1\nDISCNUMBER=1\nDISCTOTAL=2\nDISCTOTAL=2"),
            ("equal-numbers-with-totals", "TRACKNUMBER=3/12\nTRACKTOTAL=12\nTRACKNUMBER=3/12\nTOTALTRACKS=12\nDISCNUMBER=/2\nDISCNUMBER=/2"),
            ("total-aliases", "TRACKNUMBER=3\nTOTALTRACKS=12\nDISCNUMBER=1\nTOTALDISCS=2\nYEAR=1999"),
            ("total-aliases-first", "TOTALTRACKS=12\nTOTALDISCS=2\nYEAR=1999\nTRACKTOTAL=15\nDISCNUMBER=1/3\nDATE=2001-02-03"),
            ("total-aliases-invalid", "TOTALTRACKS=many\nTotalTracks=12\nTOTALDISCS=?\nYEAR=unknown\nYEAR=2024-07-26\nDATE=other"),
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

    private static IEnumerable<(string Name, byte[] Data)> GetOpusGainsSeeds()
    {
        (string Name, string Comments)[] seeds =
        [
            ("empty", ""),
            ("r128", "R128_TRACK_GAIN=-573\nR128_ALBUM_GAIN=111\nMOOD=Happy"),
            ("replaygain", "REPLAYGAIN_TRACK_GAIN=-3.21 dB\nREPLAYGAIN_ALBUM_GAIN=1.00 dB\nREPLAYGAIN_TRACK_PEAK=0.500000"),
            ("both", "REPLAYGAIN_TRACK_GAIN=-3.21 dB\nr128_track_gain=-573\nR128_TRACK_GAIN=1\nREPLAYGAIN_TRACK_GAIN=2"),
            ("invalid", "R128_TRACK_GAIN=32768\nR128_ALBUM_GAIN= 1\nREPLAYGAIN_ALBUM_GAIN=loud"),
            ("limits", "R128_TRACK_GAIN=-32768\nR128_ALBUM_GAIN=+32767"),
            ("out-of-range", "REPLAYGAIN_TRACK_GAIN=-124 dB\nREPLAYGAIN_ALBUM_GAIN=NaN"),
        ];
        foreach (var (name, comments) in seeds)
        {
            yield return (name, [0xF9, 3, .. Encoding.UTF8.GetBytes(comments)]);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetId3v2IdentifiersSeeds()
    {
        (string Name, string Frames)[] seeds =
        [
            ("ufid", "new-id\nUhttp://musicbrainz.org\0file-id"),
            ("text", "new-id\nTMusicBrainz Track Id\0text-id\nTMUSICBRAINZ_TRACKID\0other-id"),
            ("both", "new-id\nTMusicBrainz Track Id\0text-id\nUhttp://example.com\0other\nUhttp://musicbrainz.org\0file-id\0"),
            ("repeated", "new-id\nUhttp://musicbrainz.org\0first\nUhttp://musicbrainz.org\0second"),
            ("not-text", "new-id\nUhttp://musicbrainz.org\0\u0001\u0002\nTMusicBrainz Track Id\0text-id"),
            ("empty", "\nUhttp://musicbrainz.org\0\nU\nT\nUowner"),
            ("not-ascii", "\u00E9\nUhttp://musicbrainz.org\0file-id"),
            ("too-long", new string('0', 65) + "\nUhttp://musicbrainz.org\0" + new string('1', 65)),
        ];
        foreach (var (name, frames) in seeds)
        {
            for (byte version = 0; version < 2; version++)
            {
                yield return (string.Create(CultureInfo.InvariantCulture, $"{name}-{version}"), [version, .. Encoding.UTF8.GetBytes(frames)]);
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
