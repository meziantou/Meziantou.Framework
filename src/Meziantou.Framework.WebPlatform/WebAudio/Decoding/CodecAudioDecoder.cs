using Meziantou.Framework.WebPlatform.Media;
using Meziantou.Framework.WebPlatform.Media.Containers.Demuxing;
using Meziantou.Framework.WebPlatform.WebCodecs;

namespace Meziantou.Framework.WebPlatform.WebAudio.Decoding;

/// <summary>
/// Decodes the audio files that the library does not decode by itself (MP3, AAC, Opus, Vorbis...) for <c>decodeAudioData()</c>:
/// the first audio track of the container is demuxed, and its packets are decoded by the audio decoder of a
/// <see cref="MediaCodecBackend"/>.
/// </summary>
internal static class CodecAudioDecoder
{
    /// <summary>Decodes a file in steps of a packet: the elements are null until the last one, which is the decoded audio.</summary>
    /// <exception cref="InvalidDataException">The container or the codec is not supported, or the decoder failed.</exception>
    public static IEnumerable<DecodedAudio?> DecodeInSteps(ReadOnlyMemory<byte> data, MediaCodecBackend codecs, Action<double, long, int> checkLength, long maxDecodedSize, (MediaCodecRegistry Registry, IMediaCodecOwner Owner)? codecOwner)
    {
        var demuxer = MediaDemuxer.Create(data, isComplete: true);
        if (demuxer is null || !demuxer.HasTracks)
            throw new InvalidDataException("The format of the audio is not supported");

        var track = demuxer.Tracks.FirstOrDefault(track => !track.IsVideo && track.Codec.Length > 0)
            ?? throw new InvalidDataException("The file has no audio track with a supported codec");

        var config = DecodingMediaBackend.CreateAudioConfig(track);
        if (!codecs.IsConfigSupported(config))
            throw new InvalidDataException($"The codec '{track.Codec}' of the audio is not supported");

        var decoder = codecs.CreateAudioDecoder(config)
            ?? throw new InvalidDataException($"The codec '{track.Codec}' of the audio is not supported");

        // The length is checked after each chunk: the decoder limits the output of a chunk
        decoder.MaxDecodedSize = maxDecodedSize;
        codecOwner?.Registry.Add(codecOwner.Value.Owner, decoder);
        try
        {
            var output = new Output(checkLength);
            var reader = demuxer.CreateTrackReader(track.Id);
            while (DecodePacket(demuxer, reader, decoder, output))
            {
                yield return null;
            }

            yield return output.ToDecodedAudio();
        }
        finally
        {
            if (codecOwner is { Registry: var registry })
            {
                registry.Release(decoder);
            }
            else
            {
                decoder.Dispose();
            }
        }
    }

    /// <summary>Decodes the next packet, or the end of the stream. Returns whether the stream has more packets.</summary>
    private static bool DecodePacket(MediaDemuxer demuxer, MediaDemuxerTrackReader reader, MediaAudioDecoder decoder, Output output)
    {
        try
        {
            var status = reader.TryReadPacket(out var packet);
            if (status is MediaDemuxerReadStatus.Packet)
            {
                var chunk = new EncodedAudioChunk(new EncodedAudioChunkInit
                {
                    Type = packet.IsKey ? EncodedAudioChunkType.Key : EncodedAudioChunkType.Delta,
                    Timestamp = packet.Timestamp,
                    Duration = packet.Duration > 0 ? (ulong)packet.Duration : null,
                    Data = packet.Data,
                });
                output.Add(decoder.Decode(chunk));
                return true;
            }

            // An invalid resource is an error, even after valid packets
            if (status is MediaDemuxerReadStatus.Error)
                throw new InvalidDataException(demuxer.Error ?? "The file is invalid");

            output.Add(decoder.Flush());
            return false;
        }
        catch (Exception ex) when (ex is not InvalidDataException and not OutOfMemoryException)
        {
            throw new InvalidDataException("The audio cannot be decoded: " + ex.Message, ex);
        }
    }

    /// <summary>The decoded samples, appended in order; the frames before the time 0 (the priming of the encoder) are dropped.</summary>
    private sealed class Output(Action<double, long, int> checkLength)
    {
        private List<float>[]? _channels;
        private float _sampleRate;
        private bool _started;

        public long FrameCount => _channels is null ? 0 : _channels[0].Count;

        public void Add(IReadOnlyList<AudioData> data)
        {
            foreach (var item in data)
            {
                try
                {
                    Append(item);
                }
                finally
                {
                    item.Close();
                }
            }
        }

        private void Append(AudioData data)
        {
            var frames = (int)data.NumberOfFrames;
            var channels = (int)data.NumberOfChannels;
            if (frames == 0 || channels == 0)
                return;

            if (_channels is null)
            {
                _sampleRate = data.SampleRate;
                _channels = new List<float>[channels];
                for (var i = 0; i < channels; i++)
                {
                    _channels[i] = [];
                }
            }

            if (data.SampleRate != _sampleRate)
                throw new InvalidDataException("The sample rate of the decoded audio changes");

            var skip = 0;
            if (!_started)
            {
                // The first samples of some codecs (the pre-skip of Opus, the priming of AAC) precede the time 0
                if (data.Timestamp < 0)
                {
                    skip = (int)Math.Min(frames, Math.Round(-data.Timestamp * (double)_sampleRate / 1_000_000, MidpointRounding.AwayFromZero));
                }

                _started = skip < frames;
            }

            checkLength(_sampleRate, FrameCount + frames - skip, _channels.Length);

            var plane = new float[frames];
            for (var channel = 0; channel < _channels.Length; channel++)
            {
                // A channel the data does not have repeats its last channel
                data.CopyTo(unsafe(System.Runtime.InteropServices.MemoryMarshal.AsBytes(plane.AsSpan())), new AudioDataCopyToOptions { PlaneIndex = (uint)Math.Min(channel, channels - 1), Format = AudioSampleFormat.F32Planar });
                _channels[channel].AddRange(plane.AsSpan(skip));
            }
        }

        public DecodedAudio ToDecodedAudio()
        {
            if (_channels is null)
                throw new InvalidDataException("The audio has no sample frame");

            return new DecodedAudio([.. _channels.Select(channel => channel.ToArray())], _sampleRate);
        }
    }
}
