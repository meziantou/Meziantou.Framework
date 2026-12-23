using Meziantou.Framework.MediaTags.Internals;

namespace Meziantou.Framework.MediaTags.Formats.Ogg;

internal sealed class OggVorbisWriter : IMediaTagWriter
{
    private static readonly byte[] VorbisCommentPrefix = [0x03, (byte)'v', (byte)'o', (byte)'r', (byte)'b', (byte)'i', (byte)'s'];

    /// <summary>
    /// The framing bit that terminates a Vorbis comment header.
    /// </summary>
    /// <remarks>
    /// libvorbis rejects the whole header when this byte is missing, so a file written without it is refused by
    /// every libvorbis-based player even though this library reads it back happily. Opus must not have one:
    /// an OpusTags packet ends at its last comment.
    /// </remarks>
    private const byte VorbisFramingBit = 0x01;

    public MediaTagResult WriteTags(Stream inputStream, Stream outputStream, MediaTagInfo tags, MediaTagWriteOptions options)
    {
        try
        {
            inputStream.Position = 0;

            if (!VorbisComment.VorbisCommentWriter.TryValidate(tags, out var validationError))
                return MediaTagResult.Failure(MediaTagError.InvalidTagData, validationError);

            // "\x03vorbis" header + comments + framing bit
            return OggPacketUtilities.ReplacePacket(inputStream, outputStream, VorbisCommentPrefix, packet =>
            {
                var commentData = VorbisComment.VorbisCommentWriter.Build(tags, vendor: VorbisComment.VorbisCommentWriter.ReadVendor(packet.AsSpan(VorbisCommentPrefix.Length)));
                var newCommentPacket = new byte[VorbisCommentPrefix.Length + commentData.Length + 1];
                VorbisCommentPrefix.CopyTo(newCommentPacket, 0);
                commentData.CopyTo(newCommentPacket, VorbisCommentPrefix.Length);
                newCommentPacket[^1] = VorbisFramingBit;
                return newCommentPacket;
            });
        }
        catch (Exception ex) when (MediaTagErrors.TryMap(ex, out var error))
        {
            return MediaTagResult.Failure(error, ex.Message);
        }
    }
}
