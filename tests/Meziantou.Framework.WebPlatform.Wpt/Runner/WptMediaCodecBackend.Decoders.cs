using System.Buffers.Binary;
using Meziantou.Framework.Imaging.Internals;
using Meziantou.Framework.WebPlatform.Media;
using Meziantou.Framework.WebPlatform.WebCodecs;

namespace Meziantou.Framework.WebPlatform.Wpt.Runner;

/// <content>
/// The decoders of the compressed formats: AV1 and H.265 (the decoders of the AVIF and HEIC sequences of
/// Meziantou.Framework.Imaging), VP8 (<see cref="Vp8VideoDecoder"/>), FLAC (<see cref="FlacStreamDecoder"/>) and Vorbis
/// (<see cref="VorbisStreamDecoder"/>).
/// </content>
internal sealed partial class WptMediaCodecBackend
{
    /// <summary>Returns a frame of planar samples (the samples of the planes are stored with 16 bits, whatever their depth).</summary>
    private static VideoFrame CreateFrame(Func<int, Av1Plane> getPlane, int width, int height, int left, int top, int bitDepth, int subsamplingX, int subsamplingY, EncodedVideoChunk chunk)
    {
        var format = (subsamplingX, subsamplingY, bitDepth) switch
        {
            (1, 1, 8) => VideoPixelFormat.I420,
            (1, 1, 10) => VideoPixelFormat.I420P10,
            (1, 1, 12) => VideoPixelFormat.I420P12,
            (1, 0, 8) => VideoPixelFormat.I422,
            (1, 0, 10) => VideoPixelFormat.I422P10,
            (1, 0, 12) => VideoPixelFormat.I422P12,
            (0, 0, 8) => VideoPixelFormat.I444,
            (0, 0, 10) => VideoPixelFormat.I444P10,
            (0, 0, 12) => VideoPixelFormat.I444P12,
            _ => throw new InvalidDataException("The sample format of the frame is not supported"),
        };
        using var data = new MemoryStream();
        Span<byte> sample = stackalloc byte[2];
        for (var index = 0; index < 3; index++)
        {
            var (subX, subY) = index == 0 ? (0, 0) : (subsamplingX, subsamplingY);
            var plane = getPlane(index);
            for (var y = 0; y < (height + subY) >> subY; y++)
            {
                foreach (var value in plane.GetRow((top >> subY) + y).Slice(left >> subX, (width + subX) >> subX))
                {
                    BinaryPrimitives.WriteUInt16LittleEndian(sample, value);
                    data.Write(sample[..(bitDepth > 8 ? 2 : 1)]);
                }
            }
        }

        return new VideoFrame(data.ToArray(), new VideoFrameBufferInit { Format = format, CodedWidth = (uint)width, CodedHeight = (uint)height, Timestamp = chunk.Timestamp, Duration = chunk.Duration });
    }

    /// <summary>Decodes AV1: a chunk is a temporal unit.</summary>
    private sealed class Av1VideoDecoder : MediaVideoDecoder
    {
        private Av1Decoder _decoder = CreateDecoder();

        public override IReadOnlyList<VideoFrame> Decode(EncodedVideoChunk chunk)
        {
            var data = chunk.Data.ToArray();
            if (data.Length == 0)
                throw new InvalidDataException("The chunk is empty");

            _decoder.SetInput(data, 0, data.Length);
            var frames = new List<VideoFrame>();
            while (_decoder.DecodeNextOutputFrame(CancellationToken.None) is { } frame)
            {
                try
                {
                    if (frame.PlaneCount != 3)
                        throw new InvalidDataException("The monochrome frames are not supported");

                    var plane = frame.GetPlane(0);
                    frames.Add(CreateFrame(frame.GetPlane, plane.Width, plane.Height, left: 0, top: 0, frame.Sequence.BitDepth, frame.Sequence.SubsamplingX, frame.Sequence.SubsamplingY, chunk));
                }
                finally
                {
                    frame.Release();
                }
            }

            return frames;
        }

        public override void Reset()
        {
            _decoder.Dispose();
            _decoder = CreateDecoder();
        }

        protected override void Dispose(bool disposing)
        {
            _decoder.Dispose();
            base.Dispose(disposing);
        }

        private static Av1Decoder CreateDecoder() => new(AllocationScope.Create(configuration: null, nameof(Av1VideoDecoder)));
    }

    /// <summary>
    /// Decodes H.265: a chunk is an access unit, of NAL units preceded by their length when the configuration has a
    /// description (a decoder configuration record), else by a start code (Annex B).
    /// </summary>
    private sealed class HevcVideoDecoder : MediaVideoDecoder
    {
        private readonly byte[]? _record;
        private readonly Dictionary<int, EncodedVideoChunk> _chunks = [];
        private HevcDecoder _decoder;
        private int _accessUnitIndex;
        private bool _isFlushed;

        public HevcVideoDecoder(VideoDecoderConfig config)
        {
            _record = config.Description as byte[];
            if (_record is { Length: < 23 })
                throw new InvalidDataException("The decoder configuration record is truncated");

            _decoder = CreateDecoder();
        }

        public override IReadOnlyList<VideoFrame> Decode(EncodedVideoChunk chunk)
        {
            if (chunk.Data.IsEmpty)
                throw new InvalidDataException("The chunk is empty");

            if (_isFlushed)
            {
                Reset();
            }

            var data = _record is null ? FromAnnexB(chunk.Data.Span) : chunk.Data.ToArray();
            _chunks.Add(_accessUnitIndex++, chunk);
            _decoder.SetInput(data, 0, data.Length, _record is null ? 4 : HeicConfigurationRecord.GetNalUnitLengthSize(_record));
            return GetFrames();
        }

        public override IReadOnlyList<VideoFrame> Flush()
        {
            _decoder.EndOfSequence();
            _isFlushed = true;
            return GetFrames();
        }

        public override void Reset()
        {
            _decoder.Dispose();
            _decoder = CreateDecoder();
            _chunks.Clear();
            _accessUnitIndex = 0;
            _isFlushed = false;
        }

        protected override void Dispose(bool disposing)
        {
            _decoder.Dispose();
            base.Dispose(disposing);
        }

        private List<VideoFrame> GetFrames()
        {
            var frames = new List<VideoFrame>();
            while (_decoder.DecodeNextOutputPicture(CancellationToken.None) is { } picture)
            {
                try
                {
                    var sps = picture.Sps;
                    if (picture.PlaneCount != 3 || !_chunks.Remove(picture.AccessUnitIndex, out var chunk))
                        throw new InvalidDataException("The picture is not supported");

                    frames.Add(CreateFrame(picture.GetPlane, sps.OutputWidth, sps.OutputHeight, sps.OutputLeft, sps.OutputTop, sps.BitDepth, sps.SubWidthC - 1, sps.SubHeightC - 1, chunk));
                }
                finally
                {
                    picture.Release();
                }
            }

            return frames;
        }

        private HevcDecoder CreateDecoder()
        {
            var decoder = new HevcDecoder(AllocationScope.Create(configuration: null, nameof(HevcVideoDecoder)));
            if (_record is not null)
            {
                var position = default(HeicConfigurationRecord.Position);
                while (HeicConfigurationRecord.TryReadNalUnit(_record, ref position, out var nalUnit))
                {
                    decoder.AddParameterSet(nalUnit);
                }
            }

            return decoder;
        }

        /// <summary>Replaces the start codes (<c>00 00 01</c>) of the NAL units by their lengths.</summary>
        private static byte[] FromAnnexB(ReadOnlySpan<byte> data)
        {
            var start = data.IndexOf<byte>([0, 0, 1]);
            if (start < 0)
                throw new InvalidDataException("The chunk has no NAL unit");

            using var result = new MemoryStream();
            Span<byte> length = stackalloc byte[4];
            data = data[(start + 3)..];
            while (!data.IsEmpty)
            {
                var end = data.IndexOf<byte>([0, 0, 1]);
                var nalUnit = (end < 0 ? data : data[..end]).TrimEnd((byte)0);
                BinaryPrimitives.WriteInt32BigEndian(length, nalUnit.Length);
                result.Write(length);
                result.Write(nalUnit);
                data = end < 0 ? default : data[(end + 3)..];
            }

            return result.ToArray();
        }
    }

    /// <summary>Decodes FLAC: a chunk is a frame, the description is the beginning of the stream (its STREAMINFO block).</summary>
    private sealed class FlacAudioDecoder(byte[] description) : MediaAudioDecoder
    {
        private readonly FlacStreamDecoder _decoder = new(description);

        public override IReadOnlyList<AudioData> Decode(EncodedAudioChunk chunk)
        {
            var (samples, sampleRate, channels, bitsPerSample) = _decoder.DecodeFrame(chunk.Data.Span);
            var isShort = bitsPerSample <= 16;
            var output = new byte[samples.Length * (isShort ? 2 : 4)];
            for (var i = 0; i < samples.Length; i++)
            {
                if (isShort)
                {
                    BinaryPrimitives.WriteInt16LittleEndian(output.AsSpan(i * 2), (short)(samples[i] << (16 - bitsPerSample)));
                }
                else
                {
                    BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(i * 4), samples[i] << (32 - bitsPerSample));
                }
            }

            return [new AudioData(new AudioDataInit { Format = isShort ? AudioSampleFormat.S16 : AudioSampleFormat.S32, SampleRate = sampleRate, NumberOfFrames = (uint)(samples.Length / channels), NumberOfChannels = (uint)channels, Timestamp = chunk.Timestamp, Data = output })];
        }
    }

    /// <summary>Decodes Vorbis: the description has the three header packets, the first chunk outputs no audio.</summary>
    private sealed class VorbisAudioDecoder(byte[] description) : MediaAudioDecoder
    {
        private readonly VorbisStreamDecoder _decoder = new(description);

        // The timestamp of the first chunk, whose audio is output with the second one
        private long? _firstTimestamp;
        private long _outputFrames;

        public override IReadOnlyList<AudioData> Decode(EncodedAudioChunk chunk)
        {
            var samples = _decoder.DecodePacket(chunk.Data.Span);

            // The first chunk only primes the decoder, and the timestamps of the outputs follow each other. As for Opus, the
            // samples that are not output shift the timestamps of a stream that starts before 0 (as in Chromium)
            if (_firstTimestamp is not { } firstTimestamp)
            {
                _firstTimestamp = chunk.Timestamp < 0 ? chunk.Timestamp + ((_decoder.LastBlockSize / 2 * 1_000_000L) + (_decoder.SampleRate / 2)) / _decoder.SampleRate : chunk.Timestamp;
                return [];
            }

            if (samples.Length == 0)
                return [];

            var frames = samples.Length / _decoder.Channels;
            var timestamp = firstTimestamp + (_outputFrames * 1_000_000 / _decoder.SampleRate);
            _outputFrames += frames;
            return [new AudioData(new AudioDataInit { Format = AudioSampleFormat.F32, SampleRate = _decoder.SampleRate, NumberOfFrames = (uint)frames, NumberOfChannels = (uint)_decoder.Channels, Timestamp = timestamp, Data = ToBytes(samples) })];
        }

        public override IReadOnlyList<AudioData> Flush()
        {
            Reset();
            return [];
        }

        public override void Reset()
        {
            _decoder.Reset();
            _firstTimestamp = null;
            _outputFrames = 0;
        }
    }
}
