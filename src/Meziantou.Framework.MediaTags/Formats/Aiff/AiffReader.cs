using System.Buffers.Binary;
using Meziantou.Framework.MediaTags.Internals;

namespace Meziantou.Framework.MediaTags.Formats.Aiff;

internal sealed class AiffReader : IMediaTagReader
{
    public MediaTagResult<MediaTagInfo> ReadTags(Stream stream)
    {
        try
        {
            stream.Position = 0;
            var tags = new MediaTagInfo();

            // Read FORM header
            Span<byte> header = stackalloc byte[12];
            if (stream.ReadAtLeast(header, 12, throwOnEndOfStream: false) < 12)
                return MediaTagResult<MediaTagInfo>.Failure(MediaTagError.CorruptFile, "File too small for AIFF.");

            if (header[0] != 'F' || header[1] != 'O' || header[2] != 'R' || header[3] != 'M')
                return MediaTagResult<MediaTagInfo>.Failure(MediaTagError.UnsupportedFormat, "Not an IFF file.");

            var formType = Encoding.ASCII.GetString(header[8..12]);
            if (formType is not ("AIFF" or "AIFC"))
                return MediaTagResult<MediaTagInfo>.Failure(MediaTagError.UnsupportedFormat, "Not an AIFF file.");

            // Reading is best effort: whatever chunks were parsed before a malformed one still carry usable
            // tags, and unlike the writer nothing is destroyed by using them.
            var chunks = AiffChunk.ReadChunks(stream, stream.Length, out _);
            ReadId3Chunks(chunks, tags);
            foreach (var chunk in chunks)
            {
                ProcessChunk(chunk, tags);
            }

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

    private static TimeSpan? TryReadDuration(List<AiffChunk> chunks)
    {
        // COMM chunk: channel count(2) + sample frame count(4) + sample size(2) + sample rate(10, an 80-bit extended float)
        if (chunks.Find(chunk => chunk.Id is AiffChunk.CommonChunkId)?.Data is not { Length: >= 18 } data)
            return null;

        var frameCount = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(2));
        var signAndExponent = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(8));
        var mantissa = BinaryPrimitives.ReadUInt64BigEndian(data.AsSpan(10));
        if (frameCount == 0 || mantissa == 0 || signAndExponent is 0 or >= 0x7FFF)
            return null;

        var sampleRate = Math.ScaleB((double)mantissa, signAndExponent - 16383 - 63);
        return sampleRate > 0 && double.IsFinite(sampleRate) ? DurationHelpers.FromSeconds(frameCount / sampleRate) : null;
    }

    /// <summary>
    /// Reads the ID3v2 tags before the other chunks, whatever their order: the writer keeps the annotations that are not the
    /// comment, and they must not be read as the comment in place of the one of the tag.
    /// </summary>
    private static void ReadId3Chunks(List<AiffChunk> chunks, MediaTagInfo tags)
    {
        foreach (var chunk in chunks)
        {
            if (AiffChunk.IsId3Chunk(chunk.Id) && chunk.Data is not null)
            {
                using var id3Stream = new MemoryStream(chunk.Data);
                Id3v2.Id3v2Reader.TryReadTag(id3Stream, tags);
            }
        }
    }

    /// <summary>Gets the annotations to keep next to the comment to write.</summary>
    /// <param name="chunks">The chunks of the file.</param>
    /// <param name="newComment">The comment to write.</param>
    public static List<AiffChunk> GetAdditionalAnnotations(List<AiffChunk> chunks, string newComment)
    {
        var annotations = chunks.FindAll(chunk => chunk is { Id: AiffChunk.AnnotationChunkId, Data: not null } && ReadAiffString(chunk.Data) is not null);
        if (annotations.Count == 0)
            return [];

        var tags = new MediaTagInfo();
        ReadId3Chunks(chunks, tags);
        if (string.IsNullOrEmpty(tags.Comment))
        {
            // The first annotation is the comment
            annotations.RemoveAt(0);
        }
        else if (tags.Comment != newComment)
        {
            // Some applications write the comment of the ID3v2 tag as an annotation too. A copy of the old comment must not stay.
            var copyIndex = annotations.FindIndex(chunk => ReadAiffString(chunk.Data!) == tags.Comment);
            if (copyIndex >= 0)
            {
                annotations.RemoveAt(copyIndex);
            }
        }

        return annotations;
    }

    private static void ProcessChunk(AiffChunk chunk, MediaTagInfo tags)
    {
        if (chunk.Data is not { } data)
            return;

        switch (chunk.Id)
        {
            case "NAME":
                tags.Title ??= ReadAiffString(data);
                break;

            case "AUTH":
                tags.Artist ??= ReadAiffString(data);
                break;

            case AiffChunk.AnnotationChunkId:
                if (string.IsNullOrEmpty(tags.Comment))
                    tags.Comment = ReadAiffString(data);

                break;

            case "(c) ":
                tags.Copyright ??= ReadAiffString(data);
                break;

            case "ISRC":
                tags.Isrc ??= ReadAiffString(data);
                break;
        }
    }

    private static string? ReadAiffString(byte[] data)
    {
        // The bytes after a null character are not part of the text.
        var length = data.AsSpan().IndexOf((byte)0);
        if (length < 0)
            length = data.Length;

        return length > 0 ? Encoding.Latin1.GetString(data, 0, length) : null;
    }
}
