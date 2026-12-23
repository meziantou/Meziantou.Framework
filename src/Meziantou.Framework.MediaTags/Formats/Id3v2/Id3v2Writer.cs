using System.Buffers.Binary;
using Meziantou.Framework.MediaTags.Internals;

namespace Meziantou.Framework.MediaTags.Formats.Id3v2;

internal static class Id3v2Writer
{
    /// <summary>The largest value a synchsafe tag size can hold.</summary>
    private const int MaxTagSize = 0x0FFFFFFF;

    private const string DefaultLanguage = "eng";

    /// <summary>
    /// Builds an ID3v2.4 tag.
    /// </summary>
    /// <param name="tags">The tags to write.</param>
    /// <param name="paddingSize">The number of padding bytes to append.</param>
    /// <param name="preservedFrames">Complete frames to write as they are, from <see cref="TryGetFramesToWrite"/>.</param>
    /// <param name="tag">The tag, or an empty array when there is nothing to write.</param>
    /// <param name="errorMessage">Why the tag could not be built.</param>
    /// <returns>
    /// <see langword="false"/> when the tags do not fit in an ID3v2 tag. Truncating the size field instead
    /// would produce a file that reads back as corrupt.
    /// </returns>
    public static bool TryBuildTag(MediaTagInfo tags, int paddingSize, IReadOnlyList<byte[]> preservedFrames, [NotNullWhen(true)] out byte[]? tag, out string? errorMessage)
    {
        tag = null;
        errorMessage = null;

        var frames = new List<byte[]>();

        AddTextFrame(frames, Id3v2FrameId.Title, NullSeparatedValues.Format(tags, nameof(MediaTagInfo.Title), tags.Title));
        AddTextFrame(frames, Id3v2FrameId.Artist, NullSeparatedValues.Format(tags, nameof(MediaTagInfo.Artist), tags.Artist));
        AddTextFrame(frames, Id3v2FrameId.Album, NullSeparatedValues.Format(tags, nameof(MediaTagInfo.Album), tags.Album));
        AddTextFrame(frames, Id3v2FrameId.AlbumArtist, NullSeparatedValues.Format(tags, nameof(MediaTagInfo.AlbumArtist), tags.AlbumArtist));

        if (tags.Genre is not null)
            AddTextFrame(frames, Id3v2FrameId.Genre, Id3v2Genre.Format(tags.Id3v2Genres is { } genres && genres[0] == tags.Genre ? genres : [NullSeparatedValues.Format(tags, nameof(MediaTagInfo.Genre), tags.Genre)]));

        AddParsedFrame(Id3v2FrameId.Year);
        AddParsedFrame(Id3v2FrameId.TrackNumber);
        AddParsedFrame(Id3v2FrameId.DiscNumber);

        AddTextFrame(frames, Id3v2FrameId.Composer, NullSeparatedValues.Format(tags, nameof(MediaTagInfo.Composer), tags.Composer));
        AddTextFrame(frames, Id3v2FrameId.Conductor, NullSeparatedValues.Format(tags, nameof(MediaTagInfo.Conductor), tags.Conductor));
        AddTextFrame(frames, Id3v2FrameId.Copyright, NullSeparatedValues.Format(tags, nameof(MediaTagInfo.Copyright), tags.Copyright));

        AddParsedFrame(Id3v2FrameId.Bpm);

        // TLEN is parsed by Id3v2Reader, so not writing it would drop the value on a read-modify-write. A duration
        // computed from the audio is not written: stored in the tag, it would override the audio on every later read.
        if (tags.Duration is { } duration && duration > TimeSpan.Zero && duration != tags.DurationFromAudio)
            AddTextFrame(frames, Id3v2FrameId.Duration, ((long)duration.TotalMilliseconds).ToString(CultureInfo.InvariantCulture));

        AddTextFrame(frames, Id3v2FrameId.Isrc, NullSeparatedValues.Format(tags, nameof(MediaTagInfo.Isrc), tags.Isrc));

        AddParsedFrame(Id3v2FrameId.Compilation);

        if (tags.Comment is not null)
            AddDescribedTextFrame(frames, Id3v2FrameId.Comment, GetLanguage(tags, Id3v2FrameId.Comment), NullSeparatedValues.Format(tags, nameof(MediaTagInfo.Comment), tags.Comment));

        if (tags.Lyrics is not null)
            AddDescribedTextFrame(frames, Id3v2FrameId.Lyrics, GetLanguage(tags, Id3v2FrameId.Lyrics), NullSeparatedValues.Format(tags, nameof(MediaTagInfo.Lyrics), tags.Lyrics));

        foreach (var picture in tags.Pictures)
        {
            // The MIME type and the description end at a null character, so one inside them would end them early
            // and shift the rest of the frame into the picture data.
            if (picture.MimeType?.Contains('\0', StringComparison.Ordinal) is true || picture.Description?.Contains('\0', StringComparison.Ordinal) is true)
            {
                errorMessage = "A picture MIME type or description cannot contain a null character in an ID3v2 tag.";
                return false;
            }

            if (picture.Data.Length > MaxTagSize)
            {
                errorMessage = $"A picture is too large for an ID3v2 frame ({picture.Data.Length} bytes, the maximum is {MaxTagSize}).";
                return false;
            }

            AddPictureFrame(frames, picture);
        }

        foreach (var (key, value) in TagFieldMapping.EnumerateReplayGainFields(tags))
        {
            AddUserDefinedTextFrame(frames, key, value);
        }

        foreach (var (key, value) in TagFieldMapping.EnumerateMusicBrainzTexts(tags, useVorbisNames: false))
        {
            // The recording ID has its own frame. A TXXX frame holds the values this frame cannot store.
            if (key == TagFieldMapping.MusicBrainzTrackIdItunes && Id3v2UniqueFileIdentifier.TryBuildMusicBrainzFrame(value, out var uniqueFileIdentifier))
                frames.Add(BuildFrame(Id3v2FrameId.UniqueFileIdentifier, uniqueFileIdentifier));
            else
                AddUserDefinedTextFrame(frames, key, value);
        }

        // Custom fields as TXXX
        foreach (var (key, value) in tags.CustomFields)
        {
            if (key.Contains('\0', StringComparison.Ordinal))
            {
                errorMessage = "A custom field name cannot contain a null character in an ID3v2 tag.";
                return false;
            }

            AddUserDefinedTextFrame(frames, key, NullSeparatedValues.Format(tags, NullSeparatedValues.GetCustomFieldName(key), value));
        }

        frames.AddRange(preservedFrames);

        // Calculate total frame size
        var totalFrameSize = 0L;
        foreach (var frame in frames)
        {
            totalFrameSize += frame.Length;
        }

        // A caller removing tags asks for no frames and no padding: produce no tag at all rather than an
        // empty one, so the file really does come back untagged.
        if (totalFrameSize == 0 && paddingSize == 0)
        {
            tag = [];
            return true;
        }

        var tagSize = totalFrameSize + paddingSize;
        if (tagSize > MaxTagSize)
        {
            errorMessage = $"The tags are too large for an ID3v2 tag ({tagSize} bytes, the maximum is {MaxTagSize}).";
            return false;
        }

        // Build the complete tag
        var result = new byte[10 + tagSize];

        // Header
        result[0] = (byte)'I';
        result[1] = (byte)'D';
        result[2] = (byte)'3';
        result[3] = 4; // Version 2.4
        result[4] = 0; // Revision
        result[5] = 0; // Flags
        SynchsafeInteger.Encode((int)tagSize, result.AsSpan(6, 4));

        // Write frames
        var offset = 10;
        foreach (var frame in frames)
        {
            frame.CopyTo(result, offset);
            offset += frame.Length;
        }

        // Remaining bytes are already 0 (padding)
        tag = result;
        return true;

        // The preserved frame holds a value the property does not represent, and the property did not change.
        void AddParsedFrame(string frameId)
        {
            if (!preservedFrames.Any(frame => Encoding.ASCII.GetString(frame, 0, 4) == frameId))
                AddTextFrame(frames, frameId, FormatParsedFrame(tags, frameId));
        }
    }

    /// <summary>Gets the text of a frame for which <see cref="Id3v2Reader.IsParsedFrame"/> is <see langword="true"/>, or <see langword="null"/> when the properties are not set.</summary>
    private static string? FormatParsedFrame(MediaTagInfo tags, string frameId) => frameId switch
    {
        Id3v2FrameId.Year => RecordingDate.Format(tags, RecordingDateSource.Id3v2),

        // The number and the total share one frame, so writing the frame only when the number is set would
        // discard a total that was supplied on its own.
        Id3v2FrameId.TrackNumber => TagFieldMapping.FormatNumberPair(tags.TrackNumber, tags.TrackTotal),
        Id3v2FrameId.DiscNumber => TagFieldMapping.FormatNumberPair(tags.DiscNumber, tags.DiscTotal),
        Id3v2FrameId.Bpm => tags.Bpm?.ToString(CultureInfo.InvariantCulture),
        _ => tags.IsCompilation switch
        {
            null => null,
            true => "1",
            false => "0",
        },
    };

    private static void AddTextFrame(List<byte[]> frames, string frameId, string? value)
    {
        if (string.IsNullOrEmpty(value))
            return;

        var textData = Id3v2TextEncoding.EncodeString(value);
        frames.Add(BuildFrame(frameId, textData));
    }

    private static void AddDescribedTextFrame(List<byte[]> frames, string frameId, string language, string value)
    {
        // COMM and USLT frames: encoding(1) + language(3) + description(null-terminated) + text. The description is empty.
        byte[] frameData = [Id3v2TextEncoding.Utf8, .. Encoding.Latin1.GetBytes(language), 0, .. Encoding.UTF8.GetBytes(value)];
        frames.Add(BuildFrame(frameId, frameData));
    }

    private static string GetLanguage(MediaTagInfo tags, string frameId)
        => (frameId == Id3v2FrameId.Comment ? tags.Id3v2CommentLanguage : tags.Id3v2LyricsLanguage) ?? DefaultLanguage;

    /// <summary>Gets whether a frame is a comment or lyrics without a description, of which there is one per language.</summary>
    private static bool IsTranslation(MediaNativeField field, [NotNullWhen(true)] out string? language)
    {
        language = null;
        if (field.TagType != MediaTagType.Id3v2 || field.Id is not (Id3v2FrameId.Comment or Id3v2FrameId.Lyrics) || (field.Flags & Id3v2Reader.V24EncryptionFlag) != 0)
            return false;

        if (Id3v2Reader.GetDescription(field.Data) is not "")
            return false;

        language = Encoding.Latin1.GetString(field.Data, 1, 3);
        return true;
    }

    /// <summary>Gets whether a frame is the MusicBrainz identifier, and its content as the reader decodes it: the owner can follow a group identifier, or be compressed.</summary>
    private static bool IsMusicBrainzIdentifier(MediaNativeField field, out ReadOnlySpan<byte> payload)
    {
        payload = default;
        if (field.TagType != MediaTagType.Id3v2 || field.Id != Id3v2FrameId.UniqueFileIdentifier)
            return false;

        if (!TryDecode(field, out payload))
            return false;

        return Id3v2UniqueFileIdentifier.IsMusicBrainzFrame(payload);
    }

    private static bool TryDecode(MediaNativeField field, out ReadOnlySpan<byte> payload)
    {
        payload = default;
        if (Id3v2Reader.DecodeV24Payload(field.Data, (ushort)field.Flags, tagIsUnsynchronised: false, new InflateBudget(field.Data.Length)) is not { } decodedPayload)
            return false;

        payload = decodedPayload.Span;
        return true;
    }

    /// <summary>Gets whether a frame holds a value that its property does not represent, such as the track <c>A1</c>, and the properties read from it.</summary>
    private static bool IsUnparsedFrame(MediaNativeField field, [NotNullWhen(true)] out MediaTagInfo? tags)
    {
        tags = null;
        return field.TagType == MediaTagType.Id3v2 && Id3v2Reader.IsParsedFrame(field.Id) && TryDecode(field, out var payload) && !Id3v2Reader.TryParseFrame(field.Id, payload, out tags);
    }

    /// <summary>Removes the native fields that the properties set after they were read replace. See <see cref="FilterConflicts"/>.</summary>
    internal static void RemoveConflicts(MediaTagInfo tags)
    {
        if (tags.NativeFields is { Count: > 0 } fields)
            tags.NativeFields = FilterConflicts(fields, tags);
    }

    /// <summary>
    /// Removes the frames that cannot be written next to the ones of the properties: the comments and the lyrics in the same
    /// language, and all of them when the property is not set, as one of them would then be read as the property; the
    /// MusicBrainz identifier that is not text, when the property is set, as there is one identifier per owner; and the values
    /// that could not be parsed, when the property is changed.
    /// </summary>
    internal static List<MediaNativeField> FilterConflicts(IEnumerable<MediaNativeField> fields, MediaTagInfo tags)
    {
        var languages = new HashSet<(string, string)>();
        var parsedFrameIds = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<MediaNativeField>();
        foreach (var field in fields)
        {
            if (IsTranslation(field, out var language))
            {
                var value = field.Id == Id3v2FrameId.Comment ? tags.Comment : tags.Lyrics;
                if (value is null || language == GetLanguage(tags, field.Id) || !languages.Add((field.Id, language)))
                    continue;
            }

            if (tags.MusicBrainzTrackId is not null && IsMusicBrainzIdentifier(field, out _))
                continue;

            if (IsUnparsedFrame(field, out var frameTags) && (FormatParsedFrame(tags, field.Id) != FormatParsedFrame(frameTags, field.Id) || !parsedFrameIds.Add(field.Id)))
                continue;

            result.Add(field);
        }

        return result;
    }

    private static void AddPictureFrame(List<byte[]> frames, MediaPicture picture)
    {
        // APIC frame: encoding(1) + MIME(null-terminated) + type(1) + description(null-terminated) + data
        var mimeBytes = Encoding.ASCII.GetBytes(picture.MimeType ?? "image/jpeg");
        var descBytes = Encoding.UTF8.GetBytes(picture.Description ?? "");
        var frameData = new byte[1 + mimeBytes.Length + 1 + 1 + descBytes.Length + 1 + picture.Data.Length];
        var pos = 0;

        frameData[pos++] = Id3v2TextEncoding.Utf8; // encoding
        mimeBytes.CopyTo(frameData, pos);
        pos += mimeBytes.Length;
        frameData[pos++] = 0; // null terminator for MIME
        frameData[pos++] = (byte)picture.PictureType;
        descBytes.CopyTo(frameData, pos);
        pos += descBytes.Length;
        frameData[pos++] = 0; // null terminator for description
        picture.Data.CopyTo(frameData, pos);

        frames.Add(BuildFrame(Id3v2FrameId.Picture, frameData));
    }

    private static void AddUserDefinedTextFrame(List<byte[]> frames, string description, string value)
    {
        // TXXX frame: encoding(1) + description(null-terminated) + value
        var descBytes = Encoding.UTF8.GetBytes(description);
        var valueBytes = Encoding.UTF8.GetBytes(value);
        var frameData = new byte[1 + descBytes.Length + 1 + valueBytes.Length];
        frameData[0] = Id3v2TextEncoding.Utf8;
        descBytes.CopyTo(frameData, 1);
        frameData[1 + descBytes.Length] = 0;
        valueBytes.CopyTo(frameData, 1 + descBytes.Length + 1);
        frames.Add(BuildFrame(Id3v2FrameId.UserDefinedText, frameData));
    }

    internal static byte[] BuildFrame(string frameId, ReadOnlySpan<byte> data, ushort flags = 0)
    {
        // ID3v2.4 frame: 4-byte ID + 4-byte synchsafe size + 2-byte flags + data
        var frame = new byte[10 + data.Length];
        Encoding.ASCII.GetBytes(frameId, frame.AsSpan(0, 4));
        SynchsafeInteger.Encode(data.Length, frame.AsSpan(4, 4));
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(8, 2), flags);
        data.CopyTo(frame.AsSpan(10));
        return frame;
    }

    /// <summary>
    /// Gets the frames to write in addition to the ones <see cref="TryBuildTag"/> builds from the properties of
    /// <paramref name="tags"/>: its native fields, or when it has none, the frames of the existing tag this library does not read.
    /// </summary>
    /// <param name="existingTag">A stream positioned on the existing ID3v2 tag, or <see langword="null"/> when there is none. Its position is restored.</param>
    /// <param name="tags">The tags to write.</param>
    /// <param name="options">The write options.</param>
    /// <param name="frames">The complete frames.</param>
    /// <param name="error">Why a native field cannot be written.</param>
    /// <remarks>
    /// Publisher, sort names, ratings, PRIV and the like are the user's data. Without them, every tag edit of a
    /// <see cref="MediaTagInfo"/> that was not read from the file would delete them.
    /// </remarks>
    public static bool TryGetFramesToWrite(Stream? existingTag, MediaTagInfo tags, MediaTagWriteOptions options, out List<byte[]> frames, [NotNullWhen(false)] out string? error)
    {
        frames = [];
        error = null;
        if (!options.PreserveUnrecognizedFrames)
            return true;

        if (NativeFieldSelector.GetFieldsToWrite(tags, MediaTagType.Id3v2) is { } nativeFields)
        {
            foreach (var field in nativeFields)
            {
                if (!TryValidateNativeField(field, tags, out error))
                    return false;
            }

            foreach (var field in FilterConflicts(nativeFields, tags))
            {
                frames.Add(BuildFrame(field.Id, field.Data, (ushort)field.Flags));
            }

            return true;
        }

        if (existingTag is null)
            return true;

        var originalPosition = existingTag.Position;
        try
        {
            if (Id3v2Reader.TryReadFrames(existingTag, out var header, out var existingFrames))
            {
                foreach (var field in FilterConflicts(SelectNativeFields(existingFrames, header), tags))
                {
                    frames.Add(BuildFrame(field.Id, field.Data, (ushort)field.Flags));
                }
            }
        }
        finally
        {
            existingTag.Position = originalPosition;
        }

        return true;
    }

    /// <summary>Checks that a native field is a frame the reader reads back as a native field.</summary>
    private static bool TryValidateNativeField(MediaNativeField field, MediaTagInfo tags, [NotNullWhen(false)] out string? error)
    {
        error = null;
        if (field.Id.Length != 4 || !field.Id.All(c => c is (>= 'A' and <= 'Z') or (>= '0' and <= '9')))
        {
            error = $"'{field.Id}' is not a valid ID3v2.4 frame identifier: it has four upper-case letters or digits.";
            return false;
        }

        // Tag alter preservation: the frame is discarded when the tag is altered, so it would not read back.
        if (field.Flags is < 0 or > ushort.MaxValue || (field.Flags & 0x4000) != 0)
        {
            error = $"The native ID3v2 frame '{field.Id}' has the flags {field.Flags}, which are not 16-bit ID3v2.4 frame flags without the tag alter preservation flag.";
            return false;
        }

        if (IsRegeneratedFrame(field.Id) && !IsUnparsedFrame(field, out _))
        {
            error = $"The ID3v2 frame '{field.Id}' is written from a property of MediaTagInfo, and cannot be written as a native field.";
            return false;
        }

        if (IsMusicBrainzIdentifier(field, out var payload) && Id3v2UniqueFileIdentifier.TryReadMusicBrainzId(payload, out _))
        {
            error = $"The MusicBrainz '{field.Id}' frame is written from {nameof(MediaTagInfo)}.{nameof(MediaTagInfo.MusicBrainzTrackId)}, and cannot be written as a native field.";
            return false;
        }

        // The comment and the lyrics are the COMM and USLT frames without a description. The ones in other languages are native.
        if (IsTranslation(field, out var language) && language != GetLanguage(tags, field.Id))
            return true;

        if (field.Id is Id3v2FrameId.Comment or Id3v2FrameId.Lyrics
            && ((field.Flags & Id3v2Reader.V24EncryptionFlag) != 0 || Id3v2Reader.GetDescription(field.Data) is not { Length: > 0 }))
        {
            error = $"A native '{field.Id}' frame must have a description or another language: the one without a description is written from a property of MediaTagInfo.";
            return false;
        }

        return true;
    }

    /// <summary>Gets the frames of a tag this library does not read, converted to ID3v2.4.</summary>
    internal static List<MediaNativeField> SelectNativeFields(List<Id3v2Frame> frames, in Id3v2Header header)
    {
        var result = new List<MediaNativeField>();

        // The frames the reader turned into the comment and the lyrics are regenerated from MediaTagInfo.
        var commentIndex = Id3v2Reader.SelectDescribedTextFrame(frames, header.MajorVersion, Id3v2FrameId.Comment);
        var lyricsIndex = Id3v2Reader.SelectDescribedTextFrame(frames, header.MajorVersion, Id3v2FrameId.Lyrics);

        for (var i = 0; i < frames.Count; i++)
        {
            if (i == commentIndex || i == lyricsIndex)
                continue;

            var frame = frames[i];

            // The value of these frames is only regenerated when it was parsed.
            var normalizedFrameId = Id3v2Reader.NormalizeFrameId(frame.Id, header.MajorVersion);
            if (Id3v2Reader.IsParsedFrame(normalizedFrameId))
            {
                if (frame.Payload is { } text && !Id3v2Reader.TryParseFrame(normalizedFrameId, text.Span, out _))
                    result.Add(new MediaNativeField { TagType = MediaTagType.Id3v2, Id = normalizedFrameId, Data = text.ToArray(), Flags = GetV24StatusFlags(frame, header.MajorVersion) });

                continue;
            }

            // ID3v2.2 frame identifiers have three characters, and there is no general mapping to ID3v2.4 for the
            // frames this library does not know.
            if (header.MajorVersion == 2)
                continue;

            var frameId = header.MajorVersion == 3 ? ConvertV23FrameId(frame.Id) : frame.Id;
            if (frameId is null || IsRegeneratedFrame(frameId))
                continue;

            // Described frames (iTunNORM, ...) and the ones in other languages are kept.
            if (frameId is Id3v2FrameId.Comment or Id3v2FrameId.Lyrics
                && (frame.Payload is not { } payload || Id3v2Reader.GetDescription(payload.Span) is null))
            {
                continue;
            }

            // The MusicBrainz recording ID is regenerated too. The identifiers of the other owners are kept.
            if (frameId == Id3v2FrameId.UniqueFileIdentifier && frame.Payload is { } identifier && Id3v2UniqueFileIdentifier.TryReadMusicBrainzId(identifier.Span, out _))
                continue;

            var preserved = header.MajorVersion == 4
                ? PreserveV24Frame(frame, header.Unsynchronisation)
                : PreserveV23Frame(frame);

            if (preserved is var (data, flags))
                result.Add(new MediaNativeField { TagType = MediaTagType.Id3v2, Id = frameId, Data = data, Flags = flags });
        }

        return result;
    }

    /// <summary>Gets the file alter preservation and read-only flags of a frame, as ID3v2.4 stores them.</summary>
    private static ushort GetV24StatusFlags(in Id3v2Frame frame, byte majorVersion) => majorVersion switch
    {
        // ID3v2.3 status flags are one bit to the left of their ID3v2.4 equivalents.
        3 => (ushort)((frame.Flags >> 1) & 0x3000),
        4 => (ushort)(frame.Flags & 0x3000),
        _ => 0,
    };

    private static (byte[] Data, ushort Flags)? PreserveV24Frame(in Id3v2Frame frame, bool tagIsUnsynchronised)
    {
        // Tag alter preservation: the frame must be discarded when the tag is altered and the frame is unknown.
        if ((frame.Flags & 0x4000) != 0)
            return null;

        // File alter preservation and read-only are kept; the format flags describe the stored content.
        var statusFlags = GetV24StatusFlags(frame, majorVersion: 4);
        if (frame.Payload is { } payload)
            return (payload.ToArray(), statusFlags);

        // An encrypted frame cannot be decoded, so it is copied as stored. Unsynchronisation declared on the
        // tag applied to it, and the rebuilt tag does not declare it, so the frame has to.
        var flags = tagIsUnsynchronised ? (ushort)(frame.Flags | Id3v2Reader.V24UnsynchronisationFlag) : frame.Flags;
        return (frame.StoredData.ToArray(), flags);
    }

    private static (byte[] Data, ushort Flags)? PreserveV23Frame(in Id3v2Frame frame)
    {
        // Tag alter preservation
        if ((frame.Flags & 0x8000) != 0)
            return null;

        // The stored content is converted when it cannot be decoded, except when it is encrypted.
        if (frame.Payload is not { } payload)
            return Id3v2Chapter.TryConvertStoredFrame(frame.StoredData.Span, frame.Flags, out var data, out var flags) ? (data, flags) : null;

        var statusFlags = GetV24StatusFlags(frame, majorVersion: 3);
        return (Id3v2Chapter.IsChapterFrame(frame.Id) ? Id3v2Chapter.ConvertV23ToV24(frame.Id, payload.Span) : payload.ToArray(), statusFlags);
    }

    /// <summary>
    /// Gets the ID3v2.4 identifier of an ID3v2.3 frame, or <see langword="null"/> for a frame that has no place
    /// in an ID3v2.4 tag.
    /// </summary>
    internal static string? ConvertV23FrameId(string frameId) => frameId switch
    {
        // The date parts are regenerated as TDRC.
        Id3v2FrameId.YearV23 or Id3v2FrameId.DateV23 or Id3v2FrameId.TimeV23 or "TRDA" => null,

        // Frames removed in ID3v2.4, and replaced by frames with a different layout
        "TSIZ" or "RVAD" or "EQUA" => null,

        "TORY" => "TDOR",
        "IPLS" => "TIPL",
        _ => frameId,
    };

    private static bool IsRegeneratedFrame(string frameId)
    {
        return frameId is Id3v2FrameId.Title or Id3v2FrameId.Artist or Id3v2FrameId.Album or Id3v2FrameId.AlbumArtist
            or Id3v2FrameId.Genre or Id3v2FrameId.Year or Id3v2FrameId.TrackNumber or Id3v2FrameId.DiscNumber
            or Id3v2FrameId.Composer or Id3v2FrameId.Conductor or Id3v2FrameId.Copyright or Id3v2FrameId.Bpm
            or Id3v2FrameId.Duration or Id3v2FrameId.Isrc or Id3v2FrameId.Compilation
            or Id3v2FrameId.Picture or Id3v2FrameId.UserDefinedText;
    }
}
