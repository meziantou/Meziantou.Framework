using System.Runtime.Versioning;
using Meziantou.Framework.WebPlatform.Media;
using Meziantou.Framework.WebPlatform.SystemCodecs.Internals;
using Meziantou.Framework.WebPlatform.WebCodecs;
using static Meziantou.Framework.WebPlatform.SystemCodecs.MediaFoundation.MediaFoundationInterop;

namespace Meziantou.Framework.WebPlatform.SystemCodecs.MediaFoundation;

/// <summary>
/// A video decoder of Media Foundation: AVC and HEVC (Annex B streams: the units of a stream described by an
/// <c>avcC</c> or <c>hvcC</c> record are converted, with the parameter sets before each key frame), VP8, VP9 and AV1 (with
/// the extensions of the Microsoft Store). The transform is created on the first key frame and decodes in software. Its
/// NV12 output is converted to BGRA when the options ask for it.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class MediaFoundationVideoDecoder : MediaVideoDecoder
{
    private readonly MediaCodecString _codec;
    private readonly VideoDecoderConfig _config;
    private readonly SystemMediaCodecOptions _options;
    private readonly ParameterSets? _parameterSets;
    private readonly List<VideoFrame> _frames = [];
    private MediaFoundationTransform? _transform;
    private OutputFormat? _format;

    public MediaFoundationVideoDecoder(MediaCodecString codec, VideoDecoderConfig config, byte[]? description, SystemMediaCodecOptions options)
    {
        _codec = codec;
        _config = config;
        _options = options;
        if (description is not null)
        {
            _parameterSets = codec.Codec switch
            {
                MediaCodec.Avc => ParameterSets.ParseAvcDecoderConfigurationRecord(description),
                MediaCodec.Hevc => ParameterSets.ParseHevcDecoderConfigurationRecord(description),
                _ => null,
            };
        }
    }

    public static Guid? GetSubtype(MediaCodec codec) => codec switch
    {
        MediaCodec.Avc => MfVideoFormatH264,
        MediaCodec.Hevc => MfVideoFormatHevc,
        MediaCodec.Vp8 => MfVideoFormatVp80,
        MediaCodec.Vp9 => MfVideoFormatVp90,
        MediaCodec.Av1 => MfVideoFormatAv1,
        _ => null,
    };

    public override IReadOnlyList<VideoFrame> Decode(EncodedVideoChunk chunk)
    {
        EnsureStarted();
        var isKey = chunk.Type == EncodedVideoChunkType.Key;
        var data = PrepareInput(chunk.Data, isKey);
        if (_transform is null)
        {
            if (!isKey)
                throw new InvalidDataException("The first chunk must be a key frame");

            _transform = CreateTransform(data) ?? throw new InvalidDataException($"Media Foundation has no decoder that accepts the stream '{_codec}'");
        }

        var sample = MediaFoundationTransform.CreateSample(data, chunk.Timestamp, chunk.Duration, isKey);
        try
        {
            _transform.ProcessInput(sample, OnOutput, OnStreamChange);
        }
        finally
        {
            Release(sample);
        }

        _transform.ProcessOutputs(OnOutput, OnStreamChange);
        return TakeFrames();
    }

    public override IReadOnlyList<VideoFrame> Flush()
    {
        _transform?.Drain(OnOutput, OnStreamChange);
        return TakeFrames();
    }

    public override void Reset()
    {
        _transform?.Flush();
        foreach (var frame in _frames)
        {
            frame.Close();
        }

        _frames.Clear();
    }

    protected override void Dispose(bool disposing)
    {
        Reset();
        _transform?.Dispose();
        _transform = null;
        base.Dispose(disposing);
    }

    private List<VideoFrame> TakeFrames()
    {
        var result = new List<VideoFrame>(_frames);
        _frames.Clear();
        return result;
    }

    /// <summary>The bytes given to the transform: the AVC and HEVC decoders read Annex B streams.</summary>
    private byte[] PrepareInput(ReadOnlyMemory<byte> data, bool isKey)
    {
        if (_parameterSets is not { } parameterSets)
            return data.ToArray();

        var units = NalUnits.SplitLengthPrefixed(data, parameterSets.LengthSize);
        if (isKey)
        {
            units.RemoveAll(unit => parameterSets.IsParameterSet(unit.Span));
            units.InsertRange(0, parameterSets.Units.Select(unit => (ReadOnlyMemory<byte>)unit));
        }

        return NalUnits.ToAnnexB(units);
    }

    private MediaFoundationTransform? CreateTransform(ReadOnlyMemory<byte> firstChunk)
    {
        if (GetSubtype(_codec.Codec) is not { } subtype)
            return null;

        var width = _config.CodedWidth ?? 0;
        var height = _config.CodedHeight ?? 0;
        if ((width == 0 || height == 0) && _codec.Codec == MediaCodec.Vp9 && VideoBitstreams.ReadVp9KeyFrameSize(firstChunk.Span) is var (vp9Width, vp9Height))
        {
            width = (uint)vp9Width;
            height = (uint)vp9Height;
        }

        // The HEVC decoder offers no output type, and accepts no input, before it knows the size of the pictures
        if ((width == 0 || height == 0) && _codec.Codec == MediaCodec.Hevc && VideoBitstreams.ReadHevcSequenceParameterSetSize(firstChunk) is var (hevcWidth, hevcHeight))
        {
            width = (uint)hevcWidth;
            height = (uint)hevcHeight;
        }

        var transform = MediaFoundationTransform.Create(MftCategoryVideoDecoder, MfMediaTypeVideo, subtype, mediaType =>
        {
            if (width > 0 && height > 0)
            {
                SetUInt64(mediaType, MfMtFrameSize, ((ulong)width << 32) | height);
            }
        });

        try
        {
            if (transform is null)
                return null;

            // Some decoders offer their output types once they have read the parameter sets: the type is then set when the stream changes
            _ = transform.SelectOutputType(IsNv12);
            transform.StartStreaming();
            _format = null;
            var result = transform;
            transform = null;
            return result;
        }
        finally
        {
            transform?.Dispose();
        }
    }

    private static int IsNv12(nint mediaType) => GetGuid(mediaType, MfMtSubtype, out var subtype) >= 0 && subtype == MfVideoFormatNv12 ? 1 : 0;

    private void OnStreamChange()
    {
        if (_transform is null || !_transform.SelectOutputType(IsNv12))
            throw new InvalidDataException("The decoder of Media Foundation has no NV12 output");

        _format = null;
    }

    private void OnOutput(nint sample)
    {
        try
        {
            _format ??= ReadOutputFormat();
            var timestamp = GetSampleTime(sample, out var time) >= 0 ? time / 10 : 0;
            ulong? duration = GetSampleDuration(sample, out var length) >= 0 && length > 0 ? (ulong)(length / 10) : null;
            _frames.Add(CreateFrame(sample, _format, timestamp, duration));
        }
        finally
        {
            Release(sample);
        }
    }

    private OutputFormat ReadOutputFormat()
    {
        var mediaType = _transform!.GetOutputType();
        try
        {
            Check(GetUInt64(mediaType, MfMtFrameSize, out var frameSize), "MF_MT_FRAME_SIZE");
            var frameWidth = (int)(frameSize >> 32);
            var frameHeight = (int)(frameSize & 0xFFFFFFFF);
            var stride = GetUInt32(mediaType, MfMtDefaultStride, out var defaultStride) >= 0 ? (int)defaultStride : frameWidth;

            // The visible area: the minimum display aperture (an MFVideoArea: the offsets, then the size)
            var (left, top, width, height) = (0, 0, frameWidth, frameHeight);
            if (GetBlob(mediaType, MfMtMinimumDisplayAperture) is { Length: >= 16 } aperture)
            {
                left = BitConverter.ToInt16(aperture, 2);
                top = BitConverter.ToInt16(aperture, 6);
                width = BitConverter.ToInt32(aperture, 8);
                height = BitConverter.ToInt32(aperture, 12);
            }
            else if (_config.CodedWidth is { } codedWidth && _config.CodedHeight is { } codedHeight && codedWidth <= frameWidth && codedHeight <= frameHeight)
            {
                (width, height) = ((int)codedWidth, (int)codedHeight);
            }

            if (left < 0 || top < 0 || width <= 0 || height <= 0 || left + width > frameWidth || top + height > frameHeight)
            {
                (left, top, width, height) = (0, 0, frameWidth, frameHeight);
            }

            return new OutputFormat(frameWidth, frameHeight, Math.Abs(stride), left & ~1, top & ~1, width, height, GetColorSpace(mediaType, frameHeight));
        }
        finally
        {
            Release(mediaType);
        }
    }

    /// <summary>The color space of the frames: the configuration, else the matrix and the range of the output type.</summary>
    private VideoColorSpaceInit GetColorSpace(nint mediaType, int height)
    {
        VideoMatrixCoefficients? matrix = GetUInt32(mediaType, MfMtYuvMatrix, out var transferMatrix) < 0 ? null : transferMatrix switch
        {
            1 => VideoMatrixCoefficients.Bt709,
            2 => VideoMatrixCoefficients.Smpte170m,
            4 or 5 => VideoMatrixCoefficients.Bt2020Ncl,
            _ => null,
        };

        bool? fullRange = GetUInt32(mediaType, MfMtVideoNominalRange, out var range) < 0 ? null : range == 1;
        return VideoColorSpaces.Create(_config.ColorSpace, matrix, fullRange, height);
    }

    private VideoFrame CreateFrame(nint sample, OutputFormat format, long timestamp, ulong? duration)
    {
        var buffer = ConvertToContiguousBuffer(sample);
        try
        {
            // The pitch of a 2D buffer can differ from the default stride of the media type
            nint data = 0;
            var pitch = 0;
            var is2D = QueryInterface(buffer, IidImf2DBuffer, out var buffer2D) >= 0 && Lock2D(buffer2D, out data, out pitch) >= 0;
            int length = 0;
            if (!is2D)
            {
                data = Lock(buffer, out length);
                pitch = format.Stride;
            }

            try
            {
                if (!is2D && length < (pitch * format.FrameHeight) + (pitch * ((format.FrameHeight + 1) / 2)))
                    throw new InvalidDataException("The decoded frame is smaller than its format");

                VideoFrame frame;
                unsafe
                {
                    var luma = (byte*)data + (format.Top * pitch) + format.Left;
                    var chroma = (byte*)data + (pitch * format.FrameHeight) + (format.Top / 2 * pitch) + format.Left;
                    frame = DecodedOutputs.CreateNv12(luma, pitch, chroma, pitch, format.Width, format.Height, timestamp, duration, format.ColorSpace);
                }

                return _options.VideoPixelFormat == VideoPixelFormat.BGRA ? ToBgra(frame) : frame;
            }
            finally
            {
                if (is2D)
                {
                    Unlock2D(buffer2D);
                }
                else
                {
                    Unlock(buffer);
                }

                Release(buffer2D);
            }
        }
        finally
        {
            Release(buffer);
        }
    }

    private static VideoFrame ToBgra(VideoFrame frame)
    {
        try
        {
            var options = new VideoFrameCopyToOptions { Format = VideoPixelFormat.BGRA };
            var pixels = new byte[frame.AllocationSize(options)];
            frame.CopyPixelsTo(pixels, options);
            return new VideoFrame(pixels, new VideoFrameBufferInit
            {
                Format = VideoPixelFormat.BGRA,
                CodedWidth = frame.CodedWidth,
                CodedHeight = frame.CodedHeight,
                Timestamp = frame.Timestamp,
                Duration = frame.Duration,
            });
        }
        finally
        {
            frame.Close();
        }
    }

    private sealed record OutputFormat(int FrameWidth, int FrameHeight, int Stride, int Left, int Top, int Width, int Height, VideoColorSpaceInit ColorSpace);
}
