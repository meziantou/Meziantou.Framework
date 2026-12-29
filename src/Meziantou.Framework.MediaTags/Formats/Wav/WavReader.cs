using System.Buffers.Binary;
using Meziantou.Framework.MediaTags.Internals;

namespace Meziantou.Framework.MediaTags.Formats.Wav;

internal sealed class WavReader : IMediaTagReader
{
    public MediaTagResult<MediaTagInfo> ReadTags(Stream stream)
    {
        try
        {
            stream.Position = 0;
            var tags = new MediaTagInfo();

            // Read RIFF header
            Span<byte> riffHeader = stackalloc byte[12];
            if (stream.ReadAtLeast(riffHeader, 12, throwOnEndOfStream: false) < 12)
                return MediaTagResult<MediaTagInfo>.Failure(MediaTagError.CorruptFile, "File too small for WAV.");

            if (riffHeader[0] != 'R' || riffHeader[1] != 'I' || riffHeader[2] != 'F' || riffHeader[3] != 'F')
                return MediaTagResult<MediaTagInfo>.Failure(MediaTagError.UnsupportedFormat, "Not a RIFF file.");

            if (riffHeader[8] != 'W' || riffHeader[9] != 'A' || riffHeader[10] != 'V' || riffHeader[11] != 'E')
                return MediaTagResult<MediaTagInfo>.Failure(MediaTagError.UnsupportedFormat, "Not a WAV file.");

            // Reading is best effort: whatever chunks were parsed before a malformed one still carry usable
            // tags, and unlike the writer nothing is destroyed by using them.
            var chunks = RiffChunk.ReadChunks(stream, stream.Length, out _);

            var infoEncoding = RiffTextEncoding.Get(chunks);

            // Look for LIST-INFO chunk
            foreach (var chunk in chunks)
            {
                if (chunk.Id is RiffChunk.InfoListId)
                {
                    // Texts in an unknown encoding are not read: a write refuses the file rather than replacing them with wrong ones.
                    if (infoEncoding is not null)
                        ReadInfoChunks(chunk.SubChunks, infoEncoding, tags);
                }
                else if (RiffChunk.IsId3Chunk(chunk.Id))
                {
                    // ID3v2 tag embedded in WAV
                    if (chunk.Data is not null)
                    {
                        using var id3Stream = new MemoryStream(chunk.Data);
                        Id3v2.Id3v2Reader.TryReadTag(id3Stream, tags);
                    }
                }
            }

            Id3v2.Id3v2Genre.Normalize(tags);
            Id3v2.Id3v2Writer.RemoveConflicts(tags);

            if (tags.Duration is null)
            {
                tags.Duration = TryReadDuration(chunks);
                tags.DurationFromAudio = tags.Duration;
            }
            return MediaTagResult<MediaTagInfo>.Success(tags);
        }
        catch (Exception ex) when (MediaTagErrors.TryMap(ex, out var error))
        {
            return MediaTagResult<MediaTagInfo>.Failure(error, ex.Message);
        }
    }

    private static TimeSpan? TryReadDuration(List<RiffChunk> chunks)
    {
        RiffChunk? formatChunk = null;
        RiffChunk? dataChunk = null;
        RiffChunk? factChunk = null;

        foreach (var chunk in chunks)
        {
            switch (chunk.Id)
            {
                case "fmt ":
                    formatChunk = chunk;
                    break;

                case "data":
                    dataChunk = chunk;
                    break;

                case "fact":
                    factChunk = chunk;
                    break;
            }
        }

        if (formatChunk?.Data is not { Length: >= 16 } formatData)
            return null;

        var sampleRate = BinaryPrimitives.ReadUInt32LittleEndian(formatData.AsSpan(4));
        var byteRate = BinaryPrimitives.ReadUInt32LittleEndian(formatData.AsSpan(8));
        var blockAlign = BinaryPrimitives.ReadUInt16LittleEndian(formatData.AsSpan(12));
        if (sampleRate == 0)
            return null;

        if (factChunk?.Data is { Length: >= 4 } factData)
        {
            var sampleCount = BinaryPrimitives.ReadUInt32LittleEndian(factData);
            if (sampleCount > 0)
                return TimeSpan.FromSeconds(sampleCount / (double)sampleRate);
        }

        if (dataChunk is null || dataChunk.Size <= 0)
            return null;

        if (byteRate > 0)
            return TimeSpan.FromSeconds(dataChunk.Size / (double)byteRate);

        if (blockAlign > 0)
            return TimeSpan.FromSeconds(dataChunk.Size / ((double)sampleRate * blockAlign));

        return null;
    }

    private static void ReadInfoChunks(List<RiffChunk> chunks, Encoding encoding, MediaTagInfo tags)
    {
        foreach (var chunk in chunks)
        {
            // A chunk identifier is four printable characters. Anything else comes from a misaligned parse, and
            // cannot be stored back as a custom field name.
            if (chunk.Data is null || !IsValidInfoId(chunk.Id))
                continue;

            // The texts end with a null character. Old applications leave garbage after it.
            var value = encoding.GetString(chunk.Data);
            var end = value.IndexOf('\0', StringComparison.Ordinal);
            if (end >= 0)
                value = value[..end];

            if (string.IsNullOrEmpty(value))
                continue;

            switch (chunk.Id)
            {
                case "INAM": tags.Title ??= value; break;
                case "IART": tags.Artist ??= value; break;
                case "IPRD": tags.Album ??= value; break;
                case "IGNR": tags.Genre ??= value; break;
                case "ICRD": // Creation date
                    _ = RecordingDate.TryApply(tags, value, RecordingDateSource.Other);
                    break;
                case "ITRK":
                    if (tags.TrackNumber is null && TagFieldMapping.TryParseNumberPair(value, out var track, out var trackTotal))
                    {
                        tags.TrackTotal ??= trackTotal;
                        tags.TrackNumber = TagFieldMapping.GetPosition(track, tags.TrackTotal);
                    }
                    else
                    {
                        tags.CustomFields.TryAdd(chunk.Id, value);
                    }

                    break;
                case "ICMT": tags.Comment ??= value; break;
                case "ILYR": tags.Lyrics ??= value; break;
                case "ISRC": tags.Isrc ??= value; break;
                case "ICOP": tags.Copyright ??= value; break;

                // IENG is the engineer, not the composer: RIFF INFO has no composer field.
                default:
                    tags.CustomFields.TryAdd(chunk.Id, value);
                    break;
            }
        }
    }

    private static bool IsValidInfoId(string id)
    {
        foreach (var c in id)
        {
            if (c is < ' ' or > '~')
                return false;
        }

        return true;
    }
}
