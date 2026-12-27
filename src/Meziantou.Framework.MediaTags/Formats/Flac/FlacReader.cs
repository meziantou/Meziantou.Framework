using System.Buffers;
using Meziantou.Framework.MediaTags.Internals;

namespace Meziantou.Framework.MediaTags.Formats.Flac;

internal sealed class FlacReader : IMediaTagReader
{
    public MediaTagResult<MediaTagInfo> ReadTags(Stream stream)
    {
        try
        {
            if (!TrySeekAfterFlacMagic(stream))
            {
                stream.Position = 0;
                Span<byte> magic = stackalloc byte[4];
                if (stream.ReadAtLeast(magic, magic.Length, throwOnEndOfStream: false) < magic.Length)
                    return MediaTagResult<MediaTagInfo>.Failure(MediaTagError.CorruptFile, "File too small for FLAC.");

                return MediaTagResult<MediaTagInfo>.Failure(MediaTagError.UnsupportedFormat, "Not a FLAC file.");
            }

            var tags = new MediaTagInfo();
            Span<byte> blockHeader = stackalloc byte[4];

            // Parse metadata blocks
            while (true)
            {
                if (stream.ReadAtLeast(blockHeader, 4, throwOnEndOfStream: false) < 4)
                    return MediaTagResult<MediaTagInfo>.Failure(MediaTagError.UnexpectedEndOfStream, "The file ended inside the FLAC metadata.");

                var isLast = (blockHeader[0] & 0x80) != 0;
                var blockType = (byte)(blockHeader[0] & 0x7F);
                var blockSize = (blockHeader[1] << 16) | (blockHeader[2] << 8) | blockHeader[3];

                if (blockType == FlacMetadataBlock.StreamInfo)
                {
                    // STREAMINFO is always 34 bytes
                    if (!StreamHelpers.TryReadExact(stream, blockSize, FlacMetadataBlock.MaxSize, out var blockData))
                        return TruncatedBlock();

                    if (blockSize >= 18)
                    {
                        // Sample rate: bits 80-99 (20 bits starting at byte 10)
                        var sampleRate = (blockData[10] << 12) | (blockData[11] << 4) | ((blockData[12] & 0xF0) >> 4);
                        // Total samples: bits 108-143 (36 bits starting at nibble in byte 13)
                        var totalSamples = ((long)(blockData[13] & 0x0F) << 32)
                            | ((long)blockData[14] << 24)
                            | ((long)blockData[15] << 16)
                            | ((long)blockData[16] << 8)
                            | blockData[17];

                        if (sampleRate > 0 && totalSamples > 0)
                        {
                            tags.Duration = TimeSpan.FromSeconds((double)totalSamples / sampleRate);
                        }
                    }
                }
                else if (blockType == FlacMetadataBlock.VorbisCommentType)
                {
                    if (!StreamHelpers.TryReadExactRented(stream, blockSize, FlacMetadataBlock.MaxSize, out var blockData))
                        return TruncatedBlock();

                    try
                    {
                        VorbisComment.VorbisCommentReader.TryParseBlock(blockData.AsSpan(0, blockSize), tags);
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(blockData);
                    }
                }
                else if (blockType == FlacMetadataBlock.Picture)
                {
                    if (!StreamHelpers.TryReadExactRented(stream, blockSize, FlacMetadataBlock.MaxSize, out var blockData))
                        return TruncatedBlock();

                    try
                    {
                        FlacPictureBlock.TryParse(blockData.AsSpan(0, blockSize), tags);
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(blockData);
                    }
                }
                else
                {
                    // Skip this block. A seek past the end of the file succeeds, so it would hide the truncation.
                    if (blockSize > stream.Length - stream.Position)
                        return TruncatedBlock();

                    stream.Seek(blockSize, SeekOrigin.Current);
                }

                if (isLast)
                    break;
            }

            VorbisComment.VorbisCommentReader.SetRepeatedCommentValues(tags);
            return MediaTagResult<MediaTagInfo>.Success(tags);
        }
        catch (Exception ex) when (MediaTagErrors.TryMap(ex, out var error))
        {
            return MediaTagResult<MediaTagInfo>.Failure(error, ex.Message);
        }
    }

    private static MediaTagResult<MediaTagInfo> TruncatedBlock()
        => MediaTagResult<MediaTagInfo>.Failure(MediaTagError.CorruptFile, "A FLAC metadata block runs past the end of the file.");

    private static bool TrySeekAfterFlacMagic(Stream stream)
    {
        if (!FlacStreamLocator.TryGetStreamStart(stream, out var streamStart))
            return false;

        stream.Position = streamStart + 4;
        return true;
    }
}
