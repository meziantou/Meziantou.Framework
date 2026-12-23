using Meziantou.Framework.MediaTags.Internals;

namespace Meziantou.Framework.MediaTags.Formats.Ogg;

internal sealed class OggOpusWriter : IMediaTagWriter
{
    private static readonly byte[] OpusTagsPrefix = "OpusTags"u8.ToArray();

    public MediaTagResult WriteTags(Stream inputStream, Stream outputStream, MediaTagInfo tags, MediaTagWriteOptions options)
    {
        try
        {
            inputStream.Position = 0;

            if (!VorbisComment.VorbisCommentWriter.TryValidate(tags, out var validationError))
                return MediaTagResult.Failure(MediaTagError.InvalidTagData, validationError);

            // An OpusTags packet has no framing bit, unlike a Vorbis comment header.
            return OggPacketUtilities.ReplacePacket(inputStream, outputStream, OpusTagsPrefix, packet =>
            {
                var existingComments = packet.AsSpan(OpusTagsPrefix.Length);
                var commentData = VorbisComment.VorbisCommentWriter.Build(tags, vendor: VorbisComment.VorbisCommentWriter.ReadVendor(existingComments), isOpus: true);

                // The data after the comments is padding, or data to preserve when the lowest bit of its first byte is set (RFC 7845, section 5.2)
                var additionalData = VorbisComment.VorbisCommentWriter.ReadDataAfterComments(existingComments);
                if (additionalData is not [var firstByte, ..] || (firstByte & 1) == 0)
                    additionalData = [];

                return [.. OpusTagsPrefix, .. commentData, .. additionalData];
            });
        }
        catch (Exception ex) when (MediaTagErrors.TryMap(ex, out var error))
        {
            return MediaTagResult.Failure(error, ex.Message);
        }
    }
}
