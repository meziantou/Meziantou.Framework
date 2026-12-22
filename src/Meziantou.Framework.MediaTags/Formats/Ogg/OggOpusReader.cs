using System.Buffers;
using Meziantou.Framework.MediaTags.Internals;

namespace Meziantou.Framework.MediaTags.Formats.Ogg;

internal sealed class OggOpusReader : IMediaTagReader
{
    private static readonly byte[] OpusTagsPrefix = "OpusTags"u8.ToArray();

    public MediaTagResult<MediaTagInfo> ReadTags(Stream stream)
    {
        try
        {
            stream.Position = 0;
            var tags = new MediaTagInfo();

            // The comment packet is at the front of the stream, so only the leading pages are read.
            stream.Position = 0;
            if (OggPacketUtilities.TryFindHeaderPacket(stream, OpusTagsPrefix, out var opusTags, out var opusTagsLength))
            {
                try
                {
                    VorbisComment.VorbisCommentReader.TryParse(opusTags.AsSpan(OpusTagsPrefix.Length, opusTagsLength - OpusTagsPrefix.Length), tags, isOpus: true);
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(opusTags);
                }
            }

            tags.Duration ??= OggDuration.Read(stream, isOpus: true);

            return MediaTagResult<MediaTagInfo>.Success(tags);
        }
        catch (Exception ex) when (MediaTagErrors.TryMap(ex, out var error))
        {
            return MediaTagResult<MediaTagInfo>.Failure(error, ex.Message);
        }
    }
}
