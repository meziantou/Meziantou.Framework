using System.Runtime.InteropServices;
using Meziantou.Framework.WebPlatform.WebCodecs;

namespace Meziantou.Framework.WebPlatform.SystemCodecs.Internals;

/// <summary>Creates the <see cref="VideoFrame"/> and <see cref="AudioData"/> objects from the buffers of the decoders.</summary>
internal static class DecodedOutputs
{
    /// <summary>Copies NV12 planes (a luma plane, then a plane of interleaved chroma samples of half the size).</summary>
    public static unsafe VideoFrame CreateNv12(byte* luma, nint lumaStride, byte* chroma, nint chromaStride, int width, int height, long timestamp, ulong? duration, VideoColorSpaceInit? colorSpace)
    {
        var chromaWidth = ((width + 1) / 2) * 2;
        var chromaHeight = (height + 1) / 2;
        var data = new byte[(width * height) + (chromaWidth * chromaHeight)];
        unsafe
        {
            for (var y = 0; y < height; y++)
            {
                new ReadOnlySpan<byte>(luma + (y * lumaStride), width).CopyTo(data.AsSpan(y * width, width));
            }

            var offset = width * height;
            for (var y = 0; y < chromaHeight; y++)
            {
                new ReadOnlySpan<byte>(chroma + (y * chromaStride), chromaWidth).CopyTo(data.AsSpan(offset + (y * chromaWidth), chromaWidth));
            }
        }

        return new VideoFrame(data, new VideoFrameBufferInit
        {
            Format = VideoPixelFormat.NV12,
            CodedWidth = (uint)width,
            CodedHeight = (uint)height,
            Timestamp = timestamp,
            Duration = duration,
            ColorSpace = colorSpace,
        });
    }

    /// <summary>Copies BGRA pixels.</summary>
    public static unsafe VideoFrame CreateBgra(byte* pixels, nint stride, int width, int height, long timestamp, ulong? duration)
    {
        var rowLength = width * 4;
        var data = new byte[rowLength * height];
        unsafe
        {
            for (var y = 0; y < height; y++)
            {
                new ReadOnlySpan<byte>(pixels + (y * stride), rowLength).CopyTo(data.AsSpan(y * rowLength, rowLength));
            }
        }

        return new VideoFrame(data, new VideoFrameBufferInit
        {
            Format = VideoPixelFormat.BGRA,
            CodedWidth = (uint)width,
            CodedHeight = (uint)height,
            Timestamp = timestamp,
            Duration = duration,
        });
    }

    /// <summary>Creates an audio data object from interleaved 32-bit float samples.</summary>
    public static AudioData CreateF32(ReadOnlySpan<float> samples, int channels, float sampleRate, long timestamp)
    {
        return new AudioData(new AudioDataInit
        {
            Format = AudioSampleFormat.F32,
            SampleRate = sampleRate,
            NumberOfChannels = (uint)channels,
            NumberOfFrames = (uint)(samples.Length / channels),
            Timestamp = timestamp,
            Data = unsafe(MemoryMarshal.AsBytes(samples)).ToArray(),
        });
    }

    /// <summary>Gets the timestamp of a sample that follows <paramref name="frames"/> samples of a timestamp.</summary>
    public static long AddFrames(long timestamp, long frames, double sampleRate) => timestamp + (long)Math.Round(frames * 1_000_000.0 / sampleRate, MidpointRounding.AwayFromZero);
}
