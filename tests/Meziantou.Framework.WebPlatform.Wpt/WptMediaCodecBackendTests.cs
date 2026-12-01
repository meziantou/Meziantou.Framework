using System.Buffers.Binary;
using System.Security.Cryptography;
using Meziantou.Framework.WebPlatform.Media;
using Meziantou.Framework.WebPlatform.WebCodecs;
using Meziantou.Framework.WebPlatform.Wpt.Runner;

namespace Meziantou.Framework.WebPlatform.Wpt;

/// <summary>The decoders of the codecs of the tests, on the media files of the tests of WebCodecs.</summary>
public sealed class WptMediaCodecBackendTests
{
    // The chunks of audioDecoder-codec-specific-setup.js and videoDecoder-codec-specific-setup.js
    private static readonly (int Offset, int Size)[] FlacChunks = [(8288, 2276), (10564, 2038), (12602, 521)];
    private static readonly (int Offset, int Size)[] VorbisChunks = [(3968, 44), (4012, 21), (4033, 57), (4090, 37), (4127, 37), (4164, 107), (4271, 172)];
    private static readonly (int Offset, int Size)[] Vp8Chunks = [(522, 4826), (5355, 394), (5756, 621), (6384, 424), (6815, 532), (7354, 655), (8016, 670), (8693, 2413), (11113, 402), (11522, 686)];
    private static readonly (int Offset, int Size)[] Av1Chunks = [(48, 1938), (1986, 848), (2834, 3), (2837, 47), (2884, 3), (2887, 116), (3003, 3), (3006, 51), (3057, 25), (3082, 105)];
    private static readonly (int Offset, int Size)[] HevcChunks = [(0, 4894), (4894, 279), (5173, 327), (5500, 329), (5829, 308), (6137, 292), (6429, 352), (6781, 296), (7077, 216), (7293, 344)];

    private static byte[] ReadFile(string name)
    {
        var path = Path.Combine(WptPaths.Wpt, "webcodecs", name);
        Assert.SkipUnless(File.Exists(path), "The web-platform-tests are not downloaded");
        return File.ReadAllBytes(path);
    }

    private static int[] DecodeFlac()
    {
        var file = ReadFile("sfx.flac");
        var decoder = new FlacStreamDecoder(file.AsSpan(0, 8287));
        return [.. FlacChunks.SelectMany(chunk => decoder.DecodeFrame(file.AsSpan(chunk.Offset, chunk.Size)).Samples)];
    }

    [Fact]
    public void FlacDecoder_OutputsTheSamplesOfTheFile()
    {
        // The STREAMINFO block has the MD5 of the samples
        var samples = DecodeFlac();
        var bytes = new byte[samples.Length * 2];
        for (var i = 0; i < samples.Length; i++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i * 2), (short)samples[i]);
        }

#pragma warning disable CA5351 // The format of the file
        Assert.Equal(ReadFile("sfx.flac")[26..42], MD5.HashData(bytes));
#pragma warning restore CA5351
    }

    [Fact]
    public void VorbisDecoder_OutputsTheSamplesOfTheFile()
    {
        // The FLAC file is a lossless encoding of the same sound (the sound of the Vorbis file is faded out after 4096 samples)
        var expected = DecodeFlac();
        var file = ReadFile("sfx-vorbis.ogg");
        byte[] description = [2, 30, 62, .. file.AsSpan(28, 30), .. file.AsSpan(101, 62), .. file.AsSpan(163, 3771)];
        var decoder = new VorbisStreamDecoder(description);
        Assert.Equal(48000, decoder.SampleRate);
        Assert.Equal(1, decoder.Channels);
        float[] samples = [.. VorbisChunks.SelectMany(chunk => decoder.DecodePacket(file.AsSpan(chunk.Offset, chunk.Size)))];
        Assert.Equal(4800, samples.Length);

        var (energy, error) = (0.0, 0.0);
        for (var i = 0; i < 4096; i++)
        {
            var value = expected[i] / 32768.0;
            energy += value * value;
            error += (samples[i] - value) * (samples[i] - value);
        }

        Assert.True(error * 1000 < energy, $"The signal-to-noise ratio is {10 * Math.Log10(energy / error):F1} dB");
    }

    [Fact]
    public void Vp8Decoder_DecodesTheKeyFrameAsTheWebPDecoder()
    {
        var file = ReadFile("vp8.webm");
        var decoder = new Vp8VideoDecoder();
        var data = file.AsMemory(Vp8Chunks[0].Offset, Vp8Chunks[0].Size);
        Assert.True(decoder.Decode(data));
        using var expected = Meziantou.Framework.Imaging.Internals.Vp8Decoder.Decode(Meziantou.Framework.Imaging.Internals.AllocationScope.Create(configuration: null, "Test"), data.ToArray(), 0, data.Length, CancellationToken.None);
        AssertPlane(expected.Y, expected.YStride, 320, 240, decoder.GetPlane(0));
        AssertPlane(expected.U, expected.UVStride, 160, 120, decoder.GetPlane(1));
        AssertPlane(expected.V, expected.UVStride, 160, 120, decoder.GetPlane(2));

        static void AssertPlane(ReadOnlySpan<byte> expected, int stride, int width, int height, byte[] actual)
        {
            for (var y = 0; y < height; y++)
            {
                Assert.Equal(expected.Slice(y * stride, width).ToArray(), actual.AsSpan(y * width, width).ToArray());
            }
        }
    }

    [Theory]
    [InlineData("vp8")]
    [InlineData("h265")]
    public void VideoDecoders_OutputTheFramesOfTheSameVideo(string codec)
    {
        // The files are encodings of the same 10 frames: an error of the inter prediction accumulates until the last frame. Their luma is compared.
        var expected = Decode(new VideoDecoderConfig { Codec = "av01.0.04M.08" }, "av1.mp4", Av1Chunks);
        var frames = codec == "vp8"
            ? DecodeVp8()
            : Decode(new VideoDecoderConfig { Codec = "hev1.1.6.L60.90" }, "h265.annexb", HevcChunks);
        Assert.Equal(10, expected.Count);
        Assert.Equal(10, frames.Count);
        for (var i = 0; i < frames.Count; i++)
        {
            var error = 0.0;
            for (var j = 0; j < frames[i].Length; j++)
            {
                var difference = frames[i][j] - expected[i][j];
                error += difference * difference;
            }

            var ratio = 10 * Math.Log10(255 * 255 / (error / frames[i].Length));
            Assert.True(ratio > 28, $"The peak signal-to-noise ratio of the frame {i} is {ratio:F1} dB");
        }
    }

    private static List<byte[]> DecodeVp8()
    {
        var file = ReadFile("vp8.webm");
        var decoder = new Vp8VideoDecoder();
        var frames = new List<byte[]>();
        foreach (var (offset, size) in Vp8Chunks)
        {
            Assert.True(decoder.Decode(file.AsMemory(offset, size)));
            frames.Add(decoder.GetPlane(0));
        }

        return frames;
    }

    private static List<byte[]> Decode(VideoDecoderConfig config, string name, (int Offset, int Size)[] chunks)
    {
        var file = ReadFile(name);
        var backend = new WptMediaCodecBackend();
        Assert.True(backend.IsConfigSupported(config));
        using var decoder = backend.CreateVideoDecoder(config);
        Assert.NotNull(decoder);
        var frames = new List<VideoFrame>();
        for (var i = 0; i < chunks.Length; i++)
        {
            var data = file.AsSpan(chunks[i].Offset, chunks[i].Size).ToArray();
            frames.AddRange(decoder.Decode(new EncodedVideoChunk(new EncodedVideoChunkInit { Type = i == 0 ? EncodedVideoChunkType.Key : EncodedVideoChunkType.Delta, Timestamp = i, Duration = 1, Data = data })));
        }

        frames.AddRange(decoder.Flush());
        return
        [
            .. frames.OrderBy(frame => frame.Timestamp).Select((frame, index) =>
            {
                Assert.Equal(index, frame.Timestamp);
                Assert.Equal(VideoPixelFormat.I420, frame.Format);
                var pixels = new byte[320 * 240 * 3 / 2];
                frame.CopyPixelsTo(pixels);
                frame.Close();
                return pixels[..(320 * 240)];
            }),
        ];
    }
}
