using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Meziantou.Framework.WebPlatform.Media;
using Meziantou.Framework.WebPlatform.SystemCodecs.Internals;
using Meziantou.Framework.WebPlatform.WebCodecs;
using static Meziantou.Framework.WebPlatform.SystemCodecs.GStreamer.GStreamerInterop;

namespace Meziantou.Framework.WebPlatform.SystemCodecs.GStreamer;

/// <summary>
/// A video decoder of GStreamer: the chunks are pushed to a pipeline created on the first key frame, and the frames are
/// converted to NV12 or BGRA by <c>videoconvert</c>. A reset or the end of the stream creates the pipeline again.
/// </summary>
[SupportedOSPlatform("linux")]
internal sealed class GStreamerVideoDecoder(MediaCodecString codec, VideoDecoderConfig config, byte[]? description, SystemMediaCodecOptions options) : MediaVideoDecoder
{
    private readonly List<VideoFrame> _frames = [];
    private GStreamerPipeline? _pipeline;

    public override IReadOnlyList<VideoFrame> Decode(EncodedVideoChunk chunk)
    {
        if (_pipeline is null)
        {
            if (chunk.Type != EncodedVideoChunkType.Key)
                throw new InvalidDataException("The first chunk must be a key frame");

            var caps = GStreamerCaps.GetVideoCaps(codec.Codec, description, config.CodedWidth, config.CodedHeight) ?? throw new InvalidDataException($"The codec '{codec}' is not supported");
            var format = options.VideoPixelFormat == VideoPixelFormat.BGRA ? "BGRA" : "NV12";
            _pipeline = GStreamerPipeline.Create(caps, $"videoconvert ! video/x-raw,format=(string){format}");
        }

        _pipeline.Push(chunk.Data.Span, chunk.Timestamp, chunk.Duration, OnSample);
        return TakeFrames();
    }

    public override IReadOnlyList<VideoFrame> Flush()
    {
        _pipeline?.EndOfStream(OnSample);
        _pipeline?.Dispose();
        _pipeline = null;
        return TakeFrames();
    }

    public override void Reset()
    {
        _pipeline?.Dispose();
        _pipeline = null;
        foreach (var frame in _frames)
        {
            frame.Close();
        }

        _frames.Clear();
    }

    protected override void Dispose(bool disposing)
    {
        Reset();
        _pipeline?.Dispose();
        base.Dispose(disposing);
    }

    private List<VideoFrame> TakeFrames()
    {
        var result = new List<VideoFrame>(_frames);
        _frames.Clear();
        return result;
    }

    /// <summary>
    /// The color space of the frames: the configuration, else the colorimetry of the caps, a name (<c>bt601</c>,
    /// <c>bt709</c>, <c>bt2020</c>) or <c>range:matrix:transfer:primaries</c>, else the convention for the streams that do not tell.
    /// </summary>
    private VideoColorSpaceInit GetColorSpace(string? colorimetry, int height)
    {
        VideoMatrixCoefficients? matrix = null;
        bool? fullRange = null;
        switch (colorimetry)
        {
            case "bt601":
                (matrix, fullRange) = (VideoMatrixCoefficients.Smpte170m, false);
                break;

            case "bt709":
                (matrix, fullRange) = (VideoMatrixCoefficients.Bt709, false);
                break;

            case "bt2020" or "bt2100-pq" or "bt2100-hlg":
                (matrix, fullRange) = (VideoMatrixCoefficients.Bt2020Ncl, false);
                break;

            case not null when colorimetry.Split(':') is [var range, var coefficients, _, _]:
                fullRange = range switch
                {
                    "1" => true,
                    "2" => false,
                    _ => null,
                };

                matrix = coefficients switch
                {
                    "3" => VideoMatrixCoefficients.Bt709,
                    "4" => VideoMatrixCoefficients.Smpte170m,
                    "6" => VideoMatrixCoefficients.Bt2020Ncl,
                    _ => null,
                };

                break;
        }

        return VideoColorSpaces.Create(config.ColorSpace, matrix, fullRange, height);
    }

    private void OnSample(nint sample)
    {
        unsafe
        {
            var structure = gst_caps_get_structure(gst_sample_get_caps(sample), 0);
            var width = GetInt(structure, "width");
            var height = GetInt(structure, "height");
            var buffer = gst_sample_get_buffer(sample);
            if (width <= 0 || height <= 0 || buffer == 0)
                return;

            var data = ReadBuffer(buffer);
            var timestamp = GStreamerPipeline.GetTimestamp(buffer) ?? 0;
            fixed (byte* pointer = data)
            {
                if (options.VideoPixelFormat == VideoPixelFormat.BGRA)
                {
                    if (data.Length < width * 4 * height)
                        throw new InvalidDataException("The decoded frame is smaller than its format");

                    _frames.Add(DecodedOutputs.CreateBgra(pointer, width * 4, width, height, timestamp, duration: null));
                }
                else
                {
                    // The default layout of GStreamer: the rows are aligned on 4 bytes, the chroma plane follows the luma plane of an even height
                    var stride = (width + 3) & ~3;
                    var chromaOffset = stride * ((height + 1) & ~1);
                    if (data.Length < chromaOffset + (stride * ((height + 1) / 2)))
                        throw new InvalidDataException("The decoded frame is smaller than its format");

                    var colorSpace = GetColorSpace(GetString(structure, "colorimetry"), height);
                    _frames.Add(DecodedOutputs.CreateNv12(pointer, stride, pointer + chromaOffset, stride, width, height, timestamp, duration: null, colorSpace));
                }
            }
        }
    }
}

/// <summary>
/// An audio decoder of GStreamer: the chunks are pushed to a pipeline created on the first chunk (after the headers of the
/// FLAC, Opus and Vorbis streams), and the samples are converted to interleaved 32-bit floats by <c>audioconvert</c>.
/// </summary>
[SupportedOSPlatform("linux")]
internal sealed class GStreamerAudioDecoder(MediaCodecString codec, AudioDecoderConfig config, byte[]? description) : MediaAudioDecoder
{
    private readonly List<AudioData> _outputs = [];
    private GStreamerPipeline? _pipeline;
    private long? _nextTimestamp;
    private readonly AudioInputTimeline _timeline = new();

    public override IReadOnlyList<AudioData> Decode(EncodedAudioChunk chunk)
    {
        var data = chunk.Data.Span;
        if (data.IsEmpty)
            throw new InvalidDataException("The chunk is empty");

        // A chunk that does not follow the previous one: the samples decoded so far keep their time, the next ones take the time of the chunk
        List<AudioData>? previous = null;
        if (_pipeline is not null && _timeline.IsDiscontinuity(chunk))
        {
            previous = [.. Flush()];
        }

        if (_pipeline is null)
        {
            var isAdts = codec.Codec == MediaCodec.Aac && description is null && AudioBitstreams.ReadAdtsHeader(data) is not null;
            var caps = GStreamerCaps.GetAudioCaps(codec.Codec, description, isAdts, config.SampleRate, config.NumberOfChannels) ?? throw new InvalidDataException($"The codec '{codec}' is not supported");
            _pipeline = GStreamerPipeline.Create(caps, "audioconvert ! audio/x-raw,format=(string)F32LE,layout=(string)interleaved");
            foreach (var header in GetHeaders())
            {
                _pipeline.Push(header, timestamp: null, duration: null, OnSample);
            }
        }

        _nextTimestamp ??= chunk.Timestamp;
        _timeline.Add(chunk);
        _pipeline.Push(data, chunk.Timestamp, chunk.Duration, OnSample);
        return previous is null ? TakeOutputs() : [.. previous, .. TakeOutputs()];
    }

    /// <summary>The headers of the streams whose decoders read them in-band.</summary>
    private List<byte[]> GetHeaders()
    {
        if (description is null)
            return [];

        return codec.Codec switch
        {
            // The identification header, and an empty comment header
            MediaCodec.Opus => [description, [.. "OpusTags"u8, 0, 0, 0, 0, 0, 0, 0, 0]],

            // The three headers, in Xiph lacing
            MediaCodec.Vorbis => SplitXiphHeaders(description),
            _ => [],
        };
    }

    private static List<byte[]> SplitXiphHeaders(byte[] description)
    {
        if (description.Length == 0)
            throw new InvalidDataException("The Vorbis description is empty");

        var count = description[0] + 1;
        var lengths = new int[count];
        var offset = 1;
        for (var i = 0; i < count - 1; i++)
        {
            int value;
            do
            {
                if (offset >= description.Length)
                    throw new InvalidDataException("The Vorbis description is truncated");

                value = description[offset++];
                lengths[i] += value;
            }
            while (value == 255);
        }

        var headers = new List<byte[]>(count);
        for (var i = 0; i < count; i++)
        {
            var length = i == count - 1 ? description.Length - offset : lengths[i];
            if (length < 0 || offset + length > description.Length)
                throw new InvalidDataException("The Vorbis description is truncated");

            headers.Add(description.AsSpan(offset, length).ToArray());
            offset += length;
        }

        return headers;
    }

    public override IReadOnlyList<AudioData> Flush()
    {
        _pipeline?.EndOfStream(OnSample);
        _pipeline?.Dispose();
        _pipeline = null;
        _nextTimestamp = null;
        _timeline.Reset();
        return TakeOutputs();
    }

    public override void Reset()
    {
        _pipeline?.Dispose();
        _pipeline = null;
        _nextTimestamp = null;
        _timeline.Reset();
        foreach (var output in _outputs)
        {
            output.Close();
        }

        _outputs.Clear();
    }

    protected override void Dispose(bool disposing)
    {
        Reset();
        _pipeline?.Dispose();
        base.Dispose(disposing);
    }

    private List<AudioData> TakeOutputs()
    {
        var result = new List<AudioData>(_outputs);
        _outputs.Clear();
        return result;
    }

    private void OnSample(nint sample)
    {
        unsafe
        {
            var structure = gst_caps_get_structure(gst_sample_get_caps(sample), 0);
            var channels = GetInt(structure, "channels");
            var sampleRate = GetInt(structure, "rate");
            var buffer = gst_sample_get_buffer(sample);
            if (channels <= 0 || sampleRate <= 0 || buffer == 0)
                return;

            var data = ReadBuffer(buffer);
            var samples = MemoryMarshal.Cast<byte, float>(data.AsSpan(0, data.Length / 4 * 4));
            var frames = samples.Length / channels;
            if (frames == 0)
                return;

            // The timestamps continue from the first chunk
            var timestamp = _nextTimestamp ?? GStreamerPipeline.GetTimestamp(buffer) ?? 0;
            _outputs.Add(DecodedOutputs.CreateF32(samples[..(frames * channels)], channels, sampleRate, timestamp));
            _nextTimestamp = DecodedOutputs.AddFrames(timestamp, frames, sampleRate);
        }
    }
}
