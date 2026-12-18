using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Meziantou.Framework.WebPlatform.Media;
using Meziantou.Framework.WebPlatform.SystemCodecs.Internals;
using Meziantou.Framework.WebPlatform.WebCodecs;
using static Meziantou.Framework.WebPlatform.SystemCodecs.MediaFoundation.MediaFoundationInterop;

namespace Meziantou.Framework.WebPlatform.SystemCodecs.MediaFoundation;

/// <summary>
/// An audio decoder of Media Foundation: AAC, MP3, FLAC and Opus, decoded to 32-bit float samples (or 16-bit integers,
/// converted). The transform is created on the first chunk: the AAC chunks without a description have an ADTS header that
/// gives the configuration.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class MediaFoundationAudioDecoder : MediaAudioDecoder
{
    private readonly MediaCodecString _codec;
    private readonly AudioDecoderConfig _config;
    private readonly byte[]? _description;
    private readonly List<AudioData> _outputs = [];
    private MediaFoundationTransform? _transform;
    private bool _isAdts;
    private bool _isFloat;
    private int _bitsPerSample;
    private int _channels;
    private int _sampleRate;
    private long? _nextTimestamp;

    public MediaFoundationAudioDecoder(MediaCodecString codec, AudioDecoderConfig config, byte[]? description)
    {
        _codec = codec;
        _config = config;
        _description = description;
    }

    public static Guid? GetSubtype(MediaCodec codec) => codec switch
    {
        MediaCodec.Aac => MfAudioFormatAac,
        MediaCodec.Mp3 => MfAudioFormatMp3,
        MediaCodec.Flac => MfAudioFormatFlac,
        MediaCodec.Opus => MfAudioFormatOpus,
        _ => null,
    };

    public override IReadOnlyList<AudioData> Decode(EncodedAudioChunk chunk)
    {
        EnsureStarted();
        var data = chunk.Data.Span;
        if (data.IsEmpty)
            throw new InvalidDataException("The chunk is empty");

        _transform ??= CreateTransform(data) ?? throw new InvalidDataException($"Media Foundation has no decoder that accepts the stream '{_codec}'");
        _nextTimestamp ??= chunk.Timestamp;

        var packet = _isAdts ? AudioBitstreams.RemoveAdtsHeaders(data) : data.ToArray();
        var sample = MediaFoundationTransform.CreateSample(packet, chunk.Timestamp, chunk.Duration, isKey: true);
        try
        {
            _transform.ProcessInput(sample, OnOutput, OnStreamChange);
        }
        finally
        {
            Release(sample);
        }

        _transform.ProcessOutputs(OnOutput, OnStreamChange);
        return TakeOutputs();
    }

    public override IReadOnlyList<AudioData> Flush()
    {
        _transform?.Drain(OnOutput, OnStreamChange);
        _nextTimestamp = null;
        return TakeOutputs();
    }

    public override void Reset()
    {
        _transform?.Flush();
        foreach (var output in _outputs)
        {
            output.Close();
        }

        _outputs.Clear();
        _nextTimestamp = null;
    }

    protected override void Dispose(bool disposing)
    {
        Reset();
        _transform?.Dispose();
        _transform = null;
        base.Dispose(disposing);
    }

    private List<AudioData> TakeOutputs()
    {
        var result = new List<AudioData>(_outputs);
        _outputs.Clear();
        return result;
    }

    private MediaFoundationTransform? CreateTransform(ReadOnlySpan<byte> firstChunk)
    {
        if (GetSubtype(_codec.Codec) is not { } subtype)
            return null;

        var sampleRate = (int)_config.SampleRate;
        var channels = (int)_config.NumberOfChannels;
        byte[]? userData = null;
        var bitsPerSample = 0;
        List<byte[]?>? userDataCandidates = null;
        switch (_codec.Codec)
        {
            case MediaCodec.Aac:
                var audioSpecificConfig = _description;
                if (audioSpecificConfig is null)
                {
                    var header = AudioBitstreams.ReadAdtsHeader(firstChunk) ?? throw new InvalidDataException("The AAC stream has no description and no ADTS header");
                    audioSpecificConfig = header.AudioSpecificConfig;
                    _isAdts = true;
                }

                if (AudioBitstreams.ReadAudioSpecificConfig(audioSpecificConfig) is var (configRate, configChannels))
                {
                    (sampleRate, channels) = (configRate, configChannels > 0 ? configChannels : channels);
                }

                // The end of an HEAACWAVEINFO structure (raw payload, unknown profile), then the AudioSpecificConfig
                userData = new byte[12 + audioSpecificConfig.Length];
                BinaryPrimitives.WriteUInt16LittleEndian(userData.AsSpan(2), 0xFE);
                audioSpecificConfig.CopyTo(userData.AsSpan(12));
                break;

            case MediaCodec.Mp3:
                if (AudioBitstreams.ReadMpegAudioHeader(firstChunk) is var (mpegRate, mpegChannels, _))
                {
                    (sampleRate, channels) = (mpegRate, mpegChannels);
                }

                break;

            case MediaCodec.Flac:
                if (_description is not null && AudioBitstreams.ReadFlacStreamInfo(_description) is var (_, flacRate, flacChannels, streamInfo))
                {
                    (sampleRate, channels) = (flacRate, flacChannels);
                    bitsPerSample = (((streamInfo[12] & 1) << 4) | (streamInfo[13] >> 4)) + 1;

                    // The format of the user data of the FLAC decoder is not documented: the STREAMINFO block, with or without its header
                    userDataCandidates = [streamInfo, [0x80, 0, 0, 34, .. streamInfo], _description];
                }

                break;

            case MediaCodec.Opus:
                userData = _description;
                break;
        }

        MediaFoundationTransform? transform = null;
        foreach (var candidate in userDataCandidates ?? [userData])
        {
            transform = MediaFoundationTransform.Create(MftCategoryAudioDecoder, MfMediaTypeAudio, subtype, mediaType =>
            {
                SetUInt32(mediaType, MfMtAudioSamplesPerSecond, (uint)sampleRate);
                SetUInt32(mediaType, MfMtAudioNumChannels, (uint)channels);
                if (bitsPerSample > 0)
                {
                    SetUInt32(mediaType, MfMtAudioBitsPerSample, (uint)bitsPerSample);
                }

                if (_codec.Codec == MediaCodec.Aac)
                {
                    SetUInt32(mediaType, MfMtAacPayloadType, 0);
                }

                if (candidate is not null)
                {
                    SetBlob(mediaType, MfMtUserData, candidate);
                }
            });

            if (transform is not null)
                break;
        }

        try
        {
            if (transform is null)
                return null;

            _transform = transform;
            OnStreamChange();
            transform.StartStreaming();
            transform = null;
            return _transform;
        }
        catch
        {
            _transform = null;
            throw;
        }
        finally
        {
            transform?.Dispose();
        }
    }

    private void OnStreamChange()
    {
        // 32-bit floats, else 16-bit integers
        if (!_transform!.SelectOutputType(ScoreOutputType))
            throw new InvalidDataException("The decoder of Media Foundation has no PCM output");

        var mediaType = _transform.GetOutputType();
        try
        {
            _ = GetGuid(mediaType, MfMtSubtype, out var subtype);
            _isFloat = subtype == MfAudioFormatFloat;
            Check(GetUInt32(mediaType, MfMtAudioBitsPerSample, out var bitsPerSample), "MF_MT_AUDIO_BITS_PER_SAMPLE");
            _bitsPerSample = (int)bitsPerSample;
            Check(GetUInt32(mediaType, MfMtAudioNumChannels, out var channels), "MF_MT_AUDIO_NUM_CHANNELS");
            Check(GetUInt32(mediaType, MfMtAudioSamplesPerSecond, out var sampleRate), "MF_MT_AUDIO_SAMPLES_PER_SECOND");
            _channels = (int)channels;
            _sampleRate = (int)sampleRate;
        }
        finally
        {
            Release(mediaType);
        }

        if (_channels <= 0 || _sampleRate <= 0)
            throw new InvalidDataException("The output of the decoder has no channel");
    }

    /// <summary>The output types, best first: 32-bit floats, then the integers of 16, 24 and 32 bits (the FLAC decoder only gives the depth of the stream).</summary>
    private static int ScoreOutputType(nint mediaType)
    {
        if (GetGuid(mediaType, MfMtSubtype, out var subtype) < 0 || GetUInt32(mediaType, MfMtAudioBitsPerSample, out var bits) < 0)
            return 0;

        if (subtype == MfAudioFormatFloat)
            return bits == 32 ? 4 : 0;

        if (subtype != MfAudioFormatPcm)
            return 0;

        return bits switch
        {
            16 => 3,
            24 => 2,
            32 => 1,
            _ => 0,
        };
    }

    private static float[] ToFloat(ReadOnlySpan<byte> bytes, int bitsPerSample)
    {
        var bytesPerSample = bitsPerSample / 8;
        var samples = new float[bytes.Length / bytesPerSample];
        for (var i = 0; i < samples.Length; i++)
        {
            var value = bytes.Slice(i * bytesPerSample, bytesPerSample);
            samples[i] = bitsPerSample switch
            {
                16 => BinaryPrimitives.ReadInt16LittleEndian(value) / 32768f,
                24 => ((value[0] | (value[1] << 8) | (value[2] << 16)) << 8 >> 8) / 8388608f,
                _ => (float)(BinaryPrimitives.ReadInt32LittleEndian(value) / 2147483648d),
            };
        }

        return samples;
    }

    private void OnOutput(nint sample)
    {
        try
        {
            var buffer = ConvertToContiguousBuffer(sample);
            try
            {
                var data = Lock(buffer, out var length);
                try
                {
                    float[] samples;
                    unsafe
                    {
                        var bytes = new ReadOnlySpan<byte>((void*)data, length);
                        if (_isFloat)
                        {
                            samples = MemoryMarshal.Cast<byte, float>(bytes[..(length / 4 * 4)]).ToArray();
                        }
                        else
                        {
                            samples = ToFloat(bytes, _bitsPerSample);
                        }
                    }

                    var frames = samples.Length / _channels;
                    if (frames == 0)
                        return;

                    // The timestamps continue from the first chunk: the decoders of Media Foundation do not all give the time of their outputs
                    var timestamp = _nextTimestamp ?? (GetSampleTime(sample, out var time) >= 0 ? time / 10 : 0);
                    _outputs.Add(DecodedOutputs.CreateF32(samples.AsSpan(0, frames * _channels), _channels, _sampleRate, timestamp));
                    _nextTimestamp = DecodedOutputs.AddFrames(timestamp, frames, _sampleRate);
                }
                finally
                {
                    Unlock(buffer);
                }
            }
            finally
            {
                Release(buffer);
            }
        }
        finally
        {
            Release(sample);
        }
    }
}
