using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Meziantou.Framework.WebPlatform.Media;
using Meziantou.Framework.WebPlatform.SystemCodecs.Internals;
using Meziantou.Framework.WebPlatform.WebCodecs;
using static Meziantou.Framework.WebPlatform.SystemCodecs.Apple.AppleInterop;

namespace Meziantou.Framework.WebPlatform.SystemCodecs.Apple;

/// <summary>
/// An audio decoder of AudioToolbox (<c>AudioConverter</c>): AAC, MP3, FLAC, Opus and Vorbis, decoded to interleaved 32-bit
/// float samples. The converter is created on the first chunk: the AAC chunks without a description have an ADTS header
/// that gives the configuration.
/// </summary>
[SupportedOSPlatform("macos")]
internal sealed class AppleAudioDecoder : MediaAudioDecoder
{
    // The status of the input callback when it has given the packet of the chunk: the converter returns what it decoded
    private const int NoMoreDataNowStatus = 0x6D6F7265; // 'more'
    private const int OutputCapacityFrames = 4096;

    private readonly MediaCodecString _codec;
    private readonly AudioDecoderConfig _config;
    private readonly byte[]? _description;
    private readonly GCHandle[] _packets = new GCHandle[2];
    private nint _converter;
    private int _channels;
    private double _sampleRate;
    private bool _isAdts;
    private long? _nextTimestamp;

    public AppleAudioDecoder(MediaCodecString codec, AudioDecoderConfig config, byte[]? description)
    {
        _codec = codec;
        _config = config;
        _description = description;
    }

    /// <summary>Gets the format of the compressed packets of a codec, or 0.</summary>
    public static uint GetFormatId(MediaCodec codec) => codec switch
    {
        MediaCodec.Aac => KAudioFormatMpeg4Aac,
        MediaCodec.Mp3 => KAudioFormatMpegLayer3,
        MediaCodec.Flac => KAudioFormatFlac,
        MediaCodec.Opus => KAudioFormatOpus,
        MediaCodec.Vorbis => KAudioFormatVorbis,
        _ => 0,
    };

    public override IReadOnlyList<AudioData> Decode(EncodedAudioChunk chunk)
    {
        var data = chunk.Data.Span;
        if (data.IsEmpty)
            throw new InvalidDataException("The chunk is empty");

        if (_converter == 0)
        {
            CreateConverter(data);
        }

        var packet = _isAdts ? AudioBitstreams.RemoveAdtsHeaders(data) : data.ToArray();
        _nextTimestamp ??= chunk.Timestamp;
        return Convert(packet, endOfStream: false);
    }

    public override IReadOnlyList<AudioData> Flush()
    {
        unsafe
        {
            if (_converter == 0)
                return [];

            var result = Convert(packet: null, endOfStream: true);
            _ = AudioConverterReset(_converter);
            _nextTimestamp = null;
            return result;
        }
    }

    public override void Reset()
    {
        unsafe
        {
            if (_converter != 0)
            {
                _ = AudioConverterReset(_converter);
            }

            _nextTimestamp = null;
        }
    }

    protected override void Dispose(bool disposing)
    {
        unsafe
        {
            if (_converter != 0)
            {
                _ = AudioConverterDispose(_converter);
                _converter = 0;
            }

            for (var i = 0; i < _packets.Length; i++)
            {
                if (_packets[i].IsAllocated)
                {
                    _packets[i].Free();
                }
            }

            base.Dispose(disposing);
        }
    }

    private void CreateConverter(ReadOnlySpan<byte> firstChunk)
    {
        var input = new AudioStreamBasicDescription
        {
            FormatId = GetFormatId(_codec.Codec),
            SampleRate = _config.SampleRate,
            ChannelsPerFrame = _config.NumberOfChannels,
        };
        byte[]? cookie = null;
        switch (_codec.Codec)
        {
            case MediaCodec.Aac:
                var audioSpecificConfig = _description;
                if (audioSpecificConfig is null)
                {
                    if (AudioBitstreams.ReadAdtsHeader(firstChunk) is not { } adts)
                        throw new InvalidDataException("The AAC chunk has no ADTS header, and the configuration has no description");

                    audioSpecificConfig = adts.AudioSpecificConfig;
                    _isAdts = true;
                }

                cookie = AudioBitstreams.CreateEsDescriptor(audioSpecificConfig);
                input.FramesPerPacket = 1024;
                break;

            case MediaCodec.Mp3:
                var header = AudioBitstreams.ReadMpegAudioHeader(firstChunk);
                input.FramesPerPacket = (uint)(header?.SamplesPerFrame ?? 1152);
                if (header is { } mpeg)
                {
                    input.SampleRate = mpeg.SampleRate;
                    input.ChannelsPerFrame = (uint)mpeg.Channels;
                }

                break;

            case MediaCodec.Flac:
                if (_description is null || AudioBitstreams.ReadFlacStreamInfo(_description) is not { } streamInfo)
                    throw new InvalidDataException("The FLAC configuration has no STREAMINFO block");

                input.FramesPerPacket = (uint)streamInfo.MaximumBlockSize;
                input.SampleRate = streamInfo.SampleRate;
                input.ChannelsPerFrame = (uint)streamInfo.Channels;
                cookie = CreateFlacCookie(streamInfo.StreamInfo);
                break;

            case MediaCodec.Opus:
                input.SampleRate = 48000;
                input.FramesPerPacket = 960;
                cookie = _description;
                break;

            case MediaCodec.Vorbis:
                cookie = _description ?? throw new InvalidDataException("The Vorbis configuration has no description");
                break;
        }

        unsafe
        {
            if (cookie is not null)
            {
                // The format of the magic cookie completes the description (e.g. the SBR of HE-AAC doubles the sample rate)
                var completed = input;
                var size = (uint)sizeof(AudioStreamBasicDescription);
                fixed (byte* pointer = cookie)
                {
                    if (AudioFormatGetProperty(KAudioFormatPropertyFormatInfo, (uint)cookie.Length, pointer, &size, &completed) == 0 && completed.SampleRate > 0 && completed.ChannelsPerFrame > 0)
                    {
                        input = completed;
                    }
                }
            }

            _channels = (int)input.ChannelsPerFrame;
            _sampleRate = input.SampleRate;
            if (_channels <= 0 || _sampleRate <= 0)
                throw new InvalidDataException("The configuration has no sample rate or no channel");

            var output = new AudioStreamBasicDescription
            {
                SampleRate = _sampleRate,
                FormatId = KAudioFormatLinearPcm,
                FormatFlags = KAudioFormatFlagIsFloat | KAudioFormatFlagIsPacked,
                BytesPerPacket = (uint)(4 * _channels),
                FramesPerPacket = 1,
                BytesPerFrame = (uint)(4 * _channels),
                ChannelsPerFrame = (uint)_channels,
                BitsPerChannel = 32,
            };
            nint converter;
            var status = AudioConverterNew(&input, &output, &converter);
            if (status != 0)
                throw new InvalidDataException($"AudioToolbox cannot decode the stream ({FourCharCode(status)})");

            _converter = converter;
            if (cookie is not null)
            {
                fixed (byte* pointer = cookie)
                {
                    status = AudioConverterSetProperty(_converter, KAudioConverterDecompressionMagicCookie, (uint)cookie.Length, pointer);
                }

                if (status != 0)
                    throw new InvalidDataException($"The description of the configuration is invalid ({FourCharCode(status)})");
            }
        }
    }

    private static byte[] CreateFlacCookie(byte[] streamInfo)
    {
        // The 'dfLa' box of the MP4 files, with its header: the version and the flags, then the STREAMINFO metadata block,
        // marked as the last one. AudioToolbox rejects the content of the box without its header.
        var result = new byte[8 + 4 + 4 + streamInfo.Length];
        BinaryPrimitives.WriteInt32BigEndian(result, result.Length);
        "dfLa"u8.CopyTo(result.AsSpan(4));
        result[12] = 0x80;
        result[15] = (byte)streamInfo.Length;
        streamInfo.CopyTo(result, 16);
        return result;
    }

    private List<AudioData> Convert(byte[]? packet, bool endOfStream)
    {
        var samples = new List<float>();
        unsafe
        {
            var state = new InputState { Channels = (uint)_channels, EndOfStream = endOfStream ? 1 : 0 };
            if (packet is not null)
            {
                // The converter may read the packet until it asks for the next one: keep the last two packets alive
                if (_packets[1].IsAllocated)
                {
                    _packets[1].Free();
                }

                _packets[1] = _packets[0];
                _packets[0] = GCHandle.Alloc(packet, GCHandleType.Pinned);
                state.Data = (byte*)_packets[0].AddrOfPinnedObject();
                state.Size = (uint)packet.Length;
            }

            var buffer = new float[OutputCapacityFrames * _channels];
            fixed (float* output = buffer)
            {
                while (true)
                {
                    var frames = (uint)OutputCapacityFrames;
                    var bufferList = new AudioBufferList
                    {
                        NumberBuffers = 1,
                        Buffer = new AudioBuffer { NumberChannels = (uint)_channels, DataByteSize = (uint)(buffer.Length * sizeof(float)), Data = output },
                    };
                    var status = AudioConverterFillComplexBuffer(_converter, &ProvideInput, &state, &frames, &bufferList, null);
                    for (var i = 0; i < frames * _channels; i++)
                    {
                        samples.Add(output[i]);
                    }

                    if (status == NoMoreDataNowStatus)
                        break;

                    if (status != 0)
                        throw new InvalidDataException($"AudioToolbox cannot decode the chunk ({FourCharCode(status)})");

                    if (frames == 0)
                        break;
                }
            }
        }

        if (samples.Count == 0)
            return [];

        var timestamp = _nextTimestamp ?? 0;
        var frameCount = samples.Count / _channels;
        _nextTimestamp = DecodedOutputs.AddFrames(timestamp, frameCount, _sampleRate);
        return [DecodedOutputs.CreateF32(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(samples), _channels, (float)_sampleRate, timestamp)];
    }

    [UnmanagedCallersOnly]
    private static unsafe int ProvideInput(nint converter, uint* packetCount, AudioBufferList* data, AudioStreamPacketDescription** packetDescriptions, void* userData)
    {
        unsafe
        {
            var state = (InputState*)userData;
            if (state->Consumed != 0 || state->Data is null)
            {
                *packetCount = 0;
                data->Buffer.Data = null;
                data->Buffer.DataByteSize = 0;
                return state->EndOfStream != 0 ? 0 : NoMoreDataNowStatus;
            }

            data->NumberBuffers = 1;
            data->Buffer.NumberChannels = state->Channels;
            data->Buffer.Data = state->Data;
            data->Buffer.DataByteSize = state->Size;
            *packetCount = 1;
            if (packetDescriptions is not null)
            {
                state->PacketDescription = new AudioStreamPacketDescription { StartOffset = 0, VariableFramesInPacket = 0, DataByteSize = state->Size };
                *packetDescriptions = &state->PacketDescription;
            }

            state->Consumed = 1;
            return 0;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct InputState
    {
        public byte* Data;
        public uint Size;
        public uint Channels;
        public int Consumed;
        public int EndOfStream;
        public AudioStreamPacketDescription PacketDescription;
    }
}
