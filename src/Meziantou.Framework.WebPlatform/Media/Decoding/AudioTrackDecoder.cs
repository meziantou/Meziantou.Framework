using Meziantou.Framework.WebPlatform.Media.Containers.Demuxing;
using Meziantou.Framework.WebPlatform.WebAudio.Decoding;
using Meziantou.Framework.WebPlatform.WebCodecs;

namespace Meziantou.Framework.WebPlatform.Media.Decoding;

/// <summary>
/// Decodes the audio track of a media element: it gives the interleaved samples at a position of the media timeline, at a
/// fixed sample rate and number of channels, decoding the packets in advance only as far as needed.
/// </summary>
internal sealed class AudioTrackDecoder : IDisposable
{
    // The decoding restarts at the packet of a position this far after the decoded audio, instead of decoding every packet
    private const double RestartSeconds = 2;

    // The audio kept before the position of the last read, for the consumers that read a little behind
    private const double HistorySeconds = 2;

    // The decoding of a restart starts this long before the position: the decoders need a few packets to converge (the
    // pre-roll of Opus is 80 ms, an AAC frame depends on the previous one)
    private const long PrerollMicroseconds = 200_000;

    private const int MaxPacketsPerCall = 4000;

    private readonly IMediaPacketSource _source;
    private readonly MediaAudioDecoder _decoder;
    private readonly List<DecodedChunk> _chunks = [];
    private long _decodedEnd;
    private bool _endOfStream;

    // The first frame the decoded audio can give without a restart: the decoding started at the beginning of the stream, or
    // a restart, and the audio before the history is released
    private long _availableFrom = long.MinValue;

    public AudioTrackDecoder(IMediaPacketSource source, MediaAudioDecoder decoder, int sampleRate, int channelCount)
    {
        _source = source;
        _decoder = decoder;
        SampleRate = sampleRate;
        ChannelCount = channelCount;
    }

    public int SampleRate { get; }

    public int ChannelCount { get; }

    /// <summary>Writes the samples of the frames from <paramref name="position"/>, interleaved; the frames that are not decoded are silence.</summary>
    /// <exception cref="Exception">The decoder failed.</exception>
    public void Read(long position, Span<float> destination)
    {
        destination.Clear();
        var frameCount = destination.Length / ChannelCount;
        if (frameCount == 0)
            return;

        var end = position + frameCount;
        if (position < _availableFrom || position > _decodedEnd + (long)(RestartSeconds * SampleRate))
        {
            Restart(position);
        }

        var budget = MaxPacketsPerCall;
        while (!_endOfStream && _decodedEnd < end && budget-- > 0)
        {
            var status = _source.TryReadPacket(out var packet);
            if (status is MediaDemuxerReadStatus.NeedMoreData)
                break;

            if (status is MediaDemuxerReadStatus.EndOfStream)
            {
                AddData(_decoder.Flush());
                _endOfStream = true;
                break;
            }

            var chunk = new EncodedAudioChunk(new EncodedAudioChunkInit
            {
                Type = packet.IsKey ? EncodedAudioChunkType.Key : EncodedAudioChunkType.Delta,
                Timestamp = packet.Timestamp,
                Duration = packet.Duration > 0 ? (ulong)packet.Duration : null,
                Data = packet.Data,
            });
            AddData(_decoder.Decode(chunk));
        }

        foreach (var chunk in _chunks)
        {
            var chunkEnd = chunk.Start + (chunk.Samples.Length / ChannelCount);
            var from = Math.Max(position, chunk.Start);
            var to = Math.Min(end, chunkEnd);
            if (from >= to)
                continue;

            chunk.Samples.AsSpan((int)((from - chunk.Start) * ChannelCount), (int)((to - from) * ChannelCount))
                .CopyTo(destination[(int)((from - position) * ChannelCount)..]);
        }

        // The audio before the history is released
        var history = position - (long)(HistorySeconds * SampleRate);
        while (_chunks.Count > 1 && _chunks[0].Start + (_chunks[0].Samples.Length / ChannelCount) < history)
        {
            _availableFrom = Math.Max(_availableFrom, _chunks[0].Start + (_chunks[0].Samples.Length / ChannelCount));
            _chunks.RemoveAt(0);
        }
    }

    private void AddData(IReadOnlyList<AudioData> data)
    {
        foreach (var item in data)
        {
            try
            {
                if (ToInterleaved(item) is { } samples && samples.Length > 0)
                {
                    var start = (long)Math.Round(item.Timestamp * (double)SampleRate / 1_000_000, MidpointRounding.AwayFromZero);
                    _chunks.Add(new DecodedChunk(start, samples));
                    _decodedEnd = Math.Max(_decodedEnd, start + (samples.Length / ChannelCount));
                }
            }
            finally
            {
                item.Close();
            }
        }
    }

    /// <summary>Converts decoded audio to interleaved samples at the sample rate and with the channels of the track.</summary>
    private float[]? ToInterleaved(AudioData data)
    {
        var frames = (int)data.NumberOfFrames;
        var channels = (int)data.NumberOfChannels;
        if (frames == 0 || channels == 0)
            return null;

        var planes = new float[channels][];
        for (var channel = 0; channel < channels; channel++)
        {
            var plane = new float[frames];
            data.CopyTo(unsafe(System.Runtime.InteropServices.MemoryMarshal.AsBytes(plane.AsSpan())), new AudioDataCopyToOptions { PlaneIndex = (uint)channel, Format = AudioSampleFormat.F32Planar });
            planes[channel] = plane;
        }

        if (data.SampleRate != SampleRate)
        {
            var length = (int)WebAudio.Decoding.AudioDecoder.GetResampledLength(frames, data.SampleRate, SampleRate);
            for (var channel = 0; channel < channels; channel++)
            {
                planes[channel] = Resampler.Resample(planes[channel], data.SampleRate, SampleRate, length);
            }

            frames = length;
        }

        // A mono source is played on every channel; the channels the source does not have are silent
        var samples = new float[(long)frames * ChannelCount];
        for (var channel = 0; channel < ChannelCount; channel++)
        {
            var source = channels == 1 ? planes[0] : channel < channels ? planes[channel] : null;
            if (source is null)
                continue;

            for (var frame = 0; frame < frames; frame++)
            {
                samples[(frame * ChannelCount) + channel] = source[frame];
            }
        }

        return samples;
    }

    /// <summary>Restarts the decoding a little before a position.</summary>
    private void Restart(long position)
    {
        var time = (long)(position * 1_000_000.0 / SampleRate);
        if (!_source.Seek(time - PrerollMicroseconds))
            return;

        _chunks.Clear();
        _decoder.Reset();
        _endOfStream = false;
        _decodedEnd = position;
        _availableFrom = position;
    }

    public void Dispose() => _decoder.Dispose();

    private sealed record DecodedChunk(long Start, float[] Samples);
}
