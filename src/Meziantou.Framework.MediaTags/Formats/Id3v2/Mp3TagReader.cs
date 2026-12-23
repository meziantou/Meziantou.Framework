using System.Buffers;
using System.Buffers.Binary;
using Meziantou.Framework.MediaTags.Internals;

namespace Meziantou.Framework.MediaTags.Formats.Id3v2;

internal sealed class Mp3TagReader : IMediaTagReader
{
    internal const int MaxResyncBytes = 64 * 1024;

    /// <summary>The number of bytes the frame scans read at once.</summary>
    private const int FrameScanWindowSize = 64 * 1024;

    /// <summary>The largest frame this reader inspects for a VBR header.</summary>
    private const int MaxFirstFrameSize = 4096;

    private static readonly int[] Mpeg1Layer1BitRates =
    [
        32_000, 64_000, 96_000, 128_000, 160_000, 192_000, 224_000, 256_000, 288_000, 320_000, 352_000, 384_000, 416_000, 448_000,
    ];

    private static readonly int[] Mpeg1Layer2BitRates =
    [
        32_000, 48_000, 56_000, 64_000, 80_000, 96_000, 112_000, 128_000, 160_000, 192_000, 224_000, 256_000, 320_000, 384_000,
    ];

    private static readonly int[] Mpeg1Layer3BitRates =
    [
        32_000, 40_000, 48_000, 56_000, 64_000, 80_000, 96_000, 112_000, 128_000, 160_000, 192_000, 224_000, 256_000, 320_000,
    ];

    private static readonly int[] Mpeg2Layer1BitRates =
    [
        32_000, 48_000, 56_000, 64_000, 80_000, 96_000, 112_000, 128_000, 144_000, 160_000, 176_000, 192_000, 224_000, 256_000,
    ];

    private static readonly int[] Mpeg2Layer2Or3BitRates =
    [
        8_000, 16_000, 24_000, 32_000, 40_000, 48_000, 56_000, 64_000, 80_000, 96_000, 112_000, 128_000, 144_000, 160_000,
    ];

    public MediaTagResult<MediaTagInfo> ReadTags(Stream stream)
    {
        try
        {
            var tags = new MediaTagInfo { NativeFields = [] };

            // Try ID3v2 first (at start of file)
            stream.Position = 0;
            Id3v2Reader.TryReadTag(stream, tags);

            // Then the APE, Lyrics3 and ID3v1 tags at the end of the file: they only fill the fields the ID3v2 tag does not set.
            // "TAG" inside the ID3v2 tag is not an ID3v1 tag, even in the last 128 bytes of the file. The items of the APE
            // tag that no property represents are not read: the writer replaces the APE tag with the ID3v2 tag.
            if (Mp3AudioLocator.TryLocate(stream, out var audioStart, out _, out _))
            {
                _ = Ape.ApeFileReader.TryReadEndTags(stream, Mp3AudioLocator.GetMinimumTailTagStart(stream, audioStart), tags, readNativeFields: false, out _);

                // The ID3v2 tag that replaces the APE tag does not store a picture without data.
                for (var i = tags.Pictures.Count - 1; i >= 0; i--)
                {
                    if (tags.Pictures[i].Data.Length == 0)
                        tags.Pictures.RemoveAt(i);
                }
            }
            else
            {
                Id3v1.Id3v1Reader.TryReadTag(stream, tags);
            }

            Id3v2Genre.Normalize(tags);
            Id3v2Writer.RemoveConflicts(tags);

            if (tags.Duration is null)
            {
                tags.Duration = TryReadDuration(stream);
                tags.DurationFromAudio = tags.Duration;
            }

            return MediaTagResult<MediaTagInfo>.Success(tags);
        }
        catch (Exception ex) when (MediaTagErrors.TryMap(ex, out var error))
        {
            return MediaTagResult<MediaTagInfo>.Failure(error, ex.Message);
        }
    }

    /// <summary>
    /// Computes the duration from the first audio frame, or from all of them when it does not hold the number of frames.
    /// </summary>
    /// <remarks>
    /// The Xing/Info/VBRI header an encoder writes into the first frame carries the exact frame count. Without it, the bit
    /// rate of the first frame tells nothing about the next ones, so the header of every frame is read.
    /// </remarks>
    private static TimeSpan? TryReadDuration(Stream stream)
    {
        if (!stream.CanSeek || !stream.CanRead)
            return null;

        var originalPosition = stream.Position;
        byte[]? window = null;
        try
        {
            if (!Mp3AudioLocator.TryLocate(stream, out var audioStart, out var audioEnd, out _) || audioEnd - audioStart < 4)
                return null;

            window = ArrayPool<byte>.Shared.Rent(FrameScanWindowSize);
            if (!TryFindFirstFrame(stream, audioStart, audioEnd, window, out var frameOffset, out var frame))
                return null;

            if (TryReadVbrFrameCount(stream, frameOffset, frame, audioEnd, out var frameCount, out var discardedSamples, out var isHeaderFrame))
                return TimeSpan.FromSeconds((((double)frameCount * frame.SamplesPerFrame) - discardedSamples) / frame.SampleRate);

            if (TryCountFrames(stream, frameOffset, audioEnd, frame, window, out var scannedFrameCount))
            {
                // The frame of a Xing header holds no audio
                if (isHeaderFrame)
                    scannedFrameCount--;

                return scannedFrameCount > 0 ? TimeSpan.FromSeconds((double)scannedFrameCount * frame.SamplesPerFrame / frame.SampleRate) : null;
            }

            return null;
        }
        finally
        {
            if (window is not null)
                ArrayPool<byte>.Shared.Return(window);

            stream.Position = originalPosition;
        }
    }

    /// <summary>Counts the frames of the stream the given frame starts.</summary>
    /// <param name="window">The buffer the headers are read through: the bytes that follow a header are read with it, so a frame does not cost a read of the stream.</param>
    /// <returns><see langword="false"/> when a large part of the audio is not made of frames of this stream.</returns>
    internal static bool TryCountFrames(Stream stream, long frameOffset, long audioEnd, in Mp3FrameHeader firstFrame, byte[] window, out long count)
    {
        count = 0;
        var scanWindow = new FrameScanWindow(window);
        var offset = frameOffset;
        var resyncBytes = 0;
        while (offset + 4 <= audioEnd)
        {
            if (!scanWindow.TryLoad(stream, offset, audioEnd))
                return false;

            var data = scanWindow.Data;
            var index = scanWindow.GetIndex(offset);

            // The bit rate and the padding change from a frame to another, but not the format of the audio.
            if (TryParseFrameHeader(data.Slice(index, 4), out var frame)
                && frame.SampleRate == firstFrame.SampleRate && frame.SamplesPerFrame == firstFrame.SamplesPerFrame && frame.IsMpeg1 == firstFrame.IsMpeg1
                && offset + frame.FrameLength <= audioEnd)
            {
                count++;
                offset += frame.FrameLength;
                resyncBytes = 0;
                continue;
            }

            // The positions skipped before the next sync byte are not frames either, and the loop is still running at
            // each of them: they hold no sync byte, so they all count as resynchronization bytes.
            var skipped = GetPositionsBeforeNextSyncByte(data, index);
            offset += skipped;
            resyncBytes += skipped;
            if (resyncBytes >= MaxResyncBytes)
                return false;
        }

        return true;
    }

    /// <param name="window">The buffer the headers are read through.</param>
    internal static bool TryFindFirstFrame(Stream stream, long audioStart, long audioEnd, byte[] window, out long frameOffset, out Mp3FrameHeader frame)
    {
        frameOffset = 0;
        frame = default;

        var scanWindow = new FrameScanWindow(window);
        var currentOffset = audioStart;
        var resyncBytes = 0;

        while (currentOffset + 4 <= audioEnd && resyncBytes < MaxResyncBytes)
        {
            if (!scanWindow.TryLoad(stream, currentOffset, audioEnd))
                return false;

            var data = scanWindow.Data;
            var index = scanWindow.GetIndex(currentOffset);
            if (TryParseFrameHeader(data.Slice(index, 4), out var parsed) && currentOffset + parsed.FrameLength <= audioEnd)
            {
                frameOffset = currentOffset;
                frame = parsed;
                return true;
            }

            // The positions skipped before the next sync byte hold no frame. The resynchronization limit only grows over
            // them, so checking it after the jump stops the loop as checking it at each of them would.
            var skipped = GetPositionsBeforeNextSyncByte(data, index);
            currentOffset += skipped;
            resyncBytes += skipped;
        }

        return false;
    }

    /// <summary>
    /// Gets the number of positions from <paramref name="index"/> to the next one, among those whose 4 bytes are in
    /// <paramref name="window"/>, that starts with the first byte of the sync word, or to the first one whose 4 bytes are not.
    /// </summary>
    /// <remarks>A frame header starts with <c>0xFF</c>, so <see cref="TryParseFrameHeader"/> fails at every skipped position.</remarks>
    private static int GetPositionsBeforeNextSyncByte(ReadOnlySpan<byte> window, int index)
    {
        // index + 4 <= window.Length, so the candidates index + 1 to window.Length - 4 form a span that may be empty.
        var candidates = window[(index + 1)..(window.Length - 3)];
        var next = candidates.IndexOf((byte)0xFF);
        return (next >= 0 ? next : candidates.Length) + 1;
    }

    /// <summary>
    /// Reads the frame count from the Xing, Info or VBRI header stored inside the first frame.
    /// </summary>
    private static bool TryReadVbrFrameCount(Stream stream, long frameOffset, in Mp3FrameHeader frame, long audioEnd, out uint frameCount, out int discardedSamples, out bool isHeaderFrame)
    {
        frameCount = 0;
        discardedSamples = 0;
        isHeaderFrame = false;

        var frameLength = Math.Min(frame.FrameLength, MaxFirstFrameSize);
        if (frameLength < 4 || frameOffset + frameLength > audioEnd)
            return false;

        Span<byte> frameData = stackalloc byte[MaxFirstFrameSize];
        frameData = frameData[..frameLength];

        stream.Position = frameOffset;
        if (stream.ReadAtLeast(frameData, frameLength, throwOnEndOfStream: false) < frameLength)
            return false;

        // Xing (VBR) and Info (CBR) sit after the frame header and the side information.
        var xingOffset = 4 + GetSideInfoSize(frame);
        if (xingOffset + 12 <= frameData.Length)
        {
            var magic = frameData.Slice(xingOffset, 4);
            if (magic.SequenceEqual("Xing"u8) || magic.SequenceEqual("Info"u8))
            {
                isHeaderFrame = true;
                var flags = BinaryPrimitives.ReadUInt32BigEndian(frameData.Slice(xingOffset + 4, 4));
                if ((flags & 0x0000_0001) != 0)
                {
                    frameCount = BinaryPrimitives.ReadUInt32BigEndian(frameData.Slice(xingOffset + 8, 4));
                    discardedSamples = ReadDiscardedSamples(frameData[xingOffset..], flags);
                    if (discardedSamples >= (long)frameCount * frame.SamplesPerFrame)
                        discardedSamples = 0;

                    return frameCount > 0;
                }
            }
        }

        // VBRI is written by the Fraunhofer encoder at a fixed offset instead.
        const int VbriOffset = 4 + 32;
        if (VbriOffset + 18 <= frameData.Length && frameData.Slice(VbriOffset, 4).SequenceEqual("VBRI"u8))
        {
            frameCount = BinaryPrimitives.ReadUInt32BigEndian(frameData.Slice(VbriOffset + 14, 4));
            return frameCount > 0;
        }

        return false;
    }

    /// <summary>Gets the number of samples the encoder added before and after the audio, which its extension of the Xing header stores.</summary>
    private static int ReadDiscardedSamples(ReadOnlySpan<byte> header, uint flags)
    {
        const int EncoderDelayOffset = 21;

        // The fields the flags declare: frame count, size, table of contents and quality.
        var offset = 8
            + ((flags & 0x1) != 0 ? 4 : 0)
            + ((flags & 0x2) != 0 ? 4 : 0)
            + ((flags & 0x4) != 0 ? 100 : 0)
            + ((flags & 0x8) != 0 ? 4 : 0);
        if (header.Length < offset + EncoderDelayOffset + 3)
            return 0;

        var extension = header[offset..];
        if (!extension.StartsWith("LAME"u8) && !extension.StartsWith("Lavc"u8) && !extension.StartsWith("Lavf"u8))
            return 0;

        var delays = extension.Slice(EncoderDelayOffset, 3);
        var delay = (delays[0] << 4) | (delays[1] >> 4);
        var padding = ((delays[1] & 0x0F) << 8) | delays[2];
        return delay + padding;
    }

    private static int GetSideInfoSize(in Mp3FrameHeader frame)
    {
        if (frame.IsMpeg1)
            return frame.IsMono ? 17 : 32;

        return frame.IsMono ? 9 : 17;
    }

    internal static bool TryParseFrameHeader(ReadOnlySpan<byte> header, out Mp3FrameHeader frame)
    {
        frame = default;
        if (header.Length < 4)
            return false;

        var headerValue = ((uint)header[0] << 24) | ((uint)header[1] << 16) | ((uint)header[2] << 8) | header[3];

        // Sync word: first 11 bits must be set.
        if ((headerValue & 0xFFE00000) != 0xFFE00000)
            return false;

        var versionBits = (int)((headerValue >> 19) & 0b11);
        var layerBits = (int)((headerValue >> 17) & 0b11);
        var bitrateIndex = (int)((headerValue >> 12) & 0b1111);
        var sampleRateIndex = (int)((headerValue >> 10) & 0b11);
        var padding = (int)((headerValue >> 9) & 0b1);
        var channelMode = (int)((headerValue >> 6) & 0b11);

        if (versionBits is 0b01 || layerBits is 0b00 || bitrateIndex is 0b0000 or 0b1111 || sampleRateIndex is 0b11)
            return false;

        var sampleRate = GetSampleRate(versionBits, sampleRateIndex);
        if (sampleRate <= 0)
            return false;

        var layer = 4 - layerBits;
        var isMpeg1 = versionBits == 0b11;
        var bitrate = GetBitrate(layer, isMpeg1, bitrateIndex);
        if (bitrate <= 0)
            return false;

        int samplesPerFrame;
        int frameLength;
        switch (layer)
        {
            case 1:
                samplesPerFrame = 384;
                frameLength = (((12 * bitrate) / sampleRate) + padding) * 4;
                break;

            case 2:
                samplesPerFrame = 1152;
                frameLength = ((144 * bitrate) / sampleRate) + padding;
                break;

            case 3:
                samplesPerFrame = isMpeg1 ? 1152 : 576;
                frameLength = (((isMpeg1 ? 144 : 72) * bitrate) / sampleRate) + padding;
                break;

            default:
                return false;
        }

        if (frameLength <= 4)
            return false;

        frame = new Mp3FrameHeader
        {
            FrameLength = frameLength,
            SamplesPerFrame = samplesPerFrame,
            SampleRate = sampleRate,
            BitRate = bitrate,
            IsMpeg1 = isMpeg1,
            IsMono = channelMode == 0b11,
        };
        return true;
    }

    private static int GetSampleRate(int versionBits, int sampleRateIndex)
    {
        var sampleRate = sampleRateIndex switch
        {
            0 => 44_100,
            1 => 48_000,
            2 => 32_000,
            _ => 0,
        };

        return versionBits switch
        {
            0b11 => sampleRate,      // MPEG 1
            0b10 => sampleRate / 2,  // MPEG 2
            0b00 => sampleRate / 4,  // MPEG 2.5
            _ => 0,
        };
    }

    private static int GetBitrate(int layer, bool isMpeg1, int bitrateIndex)
    {
        if (bitrateIndex < 1 || bitrateIndex > 14)
            return 0;

        var tableIndex = bitrateIndex - 1;
        return (isMpeg1, layer) switch
        {
            (true, 1) => Mpeg1Layer1BitRates[tableIndex],
            (true, 2) => Mpeg1Layer2BitRates[tableIndex],
            (true, 3) => Mpeg1Layer3BitRates[tableIndex],
            (false, 1) => Mpeg2Layer1BitRates[tableIndex],
            (false, 2) or (false, 3) => Mpeg2Layer2Or3BitRates[tableIndex],
            _ => 0,
        };
    }

    /// <summary>The bytes of the stream a frame scan reads, from the position of a header to the end of the audio or of the buffer.</summary>
    private struct FrameScanWindow(byte[] buffer)
    {
        private long _start;
        private int _length;

        public readonly ReadOnlySpan<byte> Data => buffer.AsSpan(0, _length);

        public readonly int GetIndex(long offset) => (int)(offset - _start);

        /// <summary>Reads the bytes from <paramref name="offset"/> when the 4 bytes of the header there are not in the window.</summary>
        /// <returns><see langword="false"/> when the stream ends before these 4 bytes.</returns>
        public bool TryLoad(Stream stream, long offset, long audioEnd)
        {
            if (offset >= _start && offset + 4 <= _start + _length)
                return true;

            // ReadAtLeast stops only at the end of the stream, so a stream that returns a few bytes per read fills the window as well.
            var length = (int)Math.Min(buffer.Length, audioEnd - offset);
            stream.Position = offset;
            _start = offset;
            _length = stream.ReadAtLeast(buffer.AsSpan(0, length), length, throwOnEndOfStream: false);
            return _length >= 4;
        }
    }

    internal readonly record struct Mp3FrameHeader
    {
        public int FrameLength { get; init; }
        public int SamplesPerFrame { get; init; }
        public int SampleRate { get; init; }
        public int BitRate { get; init; }
        public bool IsMpeg1 { get; init; }
        public bool IsMono { get; init; }
    }
}
