using Meziantou.Framework.WebPlatform.Media;
using Meziantou.Framework.WebPlatform.WebCodecs;

namespace Meziantou.Framework.WebPlatform.WebAudio.Decoding;

/// <summary>The linear PCM of a decoded audio file: one array of samples per channel.</summary>
internal sealed record DecodedAudio(float[][] Channels, float SampleRate);

/// <summary>
/// Decodes the audio files of <c>decodeAudioData()</c> (https://webaudio.github.io/web-audio-api/#dom-baseaudiocontext-decodeaudiodata):
/// the format is sniffed from the content (WAV or FLAC), the samples are decoded to linear PCM, then resampled to the sample
/// rate of the context.
/// </summary>
internal static class AudioDecoder
{
    /// <summary>
    /// The default maximum size, in bytes, of the samples of all the channels of a decoded audio, before and after its
    /// resampling: the size of the largest channel of an <see cref="AudioBuffer"/>. A small compressed stream (e.g. FLAC
    /// constant subframes) can describe much more audio than its size.
    /// </summary>
    internal static long DefaultMaxDecodedSize => Array.MaxLength;

    /// <summary>
    /// Decodes an audio file and resamples it to <paramref name="sampleRate"/>: WAV and FLAC are decoded by the library, the
    /// other formats are demuxed and decoded by the audio decoders of <paramref name="codecs"/>.
    /// </summary>
    /// <exception cref="InvalidDataException">The format is not supported, the file is invalid, or the decoded audio does not fit in an <see cref="AudioBuffer"/>.</exception>
    public static DecodedAudio Decode(ReadOnlyMemory<byte> data, float sampleRate, MediaCodecBackend? codecs)
        => GetResult(DecodeInSteps(data, sampleRate, codecs, DefaultMaxDecodedSize, codecOwner: null));

    /// <summary>
    /// <see cref="Decode"/> in steps of a few milliseconds: the decoding advances with the enumeration, whose elements are null
    /// until the last one, which is the decoded audio.
    /// </summary>
    /// <param name="data">The file.</param>
    /// <param name="sampleRate">The sample rate of the result.</param>
    /// <param name="codecs">The codecs of the formats that the library does not decode by itself.</param>
    /// <param name="maxDecodedSize">The maximum size, in bytes, of the samples of all the channels, before and after the resampling: a larger file is invalid.</param>
    /// <param name="codecOwner">The registry and the owner of the codec that the decoding uses, or null when the enumeration always ends.</param>
    /// <exception cref="InvalidDataException">The format is not supported, the file is invalid, or the decoded audio is too large.</exception>
    public static IEnumerable<DecodedAudio?> DecodeInSteps(ReadOnlyMemory<byte> data, float sampleRate, MediaCodecBackend? codecs, long maxDecodedSize, (MediaCodecRegistry Registry, IMediaCodecOwner Owner)? codecOwner)
    {
        DecodedAudio? decoded = null;
        foreach (var step in DecodeFile(data, codecs, CheckLength, maxDecodedSize, codecOwner))
        {
            decoded = step;
            yield return null;
        }

        if (decoded is null)
            throw new InvalidOperationException("The decoding has no result");

        if (decoded.Channels.Length is 0 or > AudioNode.MaxChannels)
            throw new InvalidDataException($"The audio has {decoded.Channels.Length} channels: an AudioBuffer has from 1 to {AudioNode.MaxChannels} channels");

        var length = decoded.Channels[0].Length;
        if (length == 0)
            throw new InvalidDataException("The audio has no sample frame");

        if (decoded.SampleRate != sampleRate)
        {
            var channels = new float[decoded.Channels.Length][];
            for (var i = 0; i < channels.Length; i++)
            {
                var resampler = new Resampler(decoded.Channels[i], decoded.SampleRate, sampleRate, (int)GetResampledLength(length, decoded.SampleRate, sampleRate));
                while (!resampler.Advance())
                {
                    yield return null;
                }

                channels[i] = resampler.Output;
            }

            decoded = new DecodedAudio(channels, sampleRate);
        }

        yield return decoded;

        void CheckLength(double rate, long frames, int channels) => AudioDecoder.CheckLength(frames, channels, rate, sampleRate, maxDecodedSize);
    }

    /// <summary>Runs all the steps of a decoding.</summary>
    public static DecodedAudio GetResult(IEnumerable<DecodedAudio?> steps)
    {
        foreach (var step in steps)
        {
            if (step is not null)
                return step;
        }

        throw new InvalidOperationException("The decoding has no result");
    }

    private static IEnumerable<DecodedAudio?> DecodeFile(ReadOnlyMemory<byte> data, MediaCodecBackend? codecs, Action<double, long, int> checkLength, long maxDecodedSize, (MediaCodecRegistry Registry, IMediaCodecOwner Owner)? codecOwner)
    {
        if (WavDecoder.IsWav(data.Span))
            return WavDecoder.DecodeInSteps(data, checkLength);

        if (FlacDecoder.TryGetStreamOffset(data.Span, out var offset))
            return FlacDecoder.DecodeInSteps(data[offset..], checkLength, maxDecodedSize);

        if (codecs is null)
            throw new InvalidDataException("The format of the audio is not supported (only WAV and FLAC are decoded)");

        return CodecAudioDecoder.DecodeInSteps(data, codecs, checkLength, maxDecodedSize, codecOwner);
    }

    /// <summary>The number of frames of the audio resampled to the sample rate of the context.</summary>
    internal static long GetResampledLength(long frames, double sourceRate, double targetRate)
    {
        if (sourceRate == targetRate)
            return frames;

        // The exact number of frames when the ratio is rational in the sample rates (e.g. 44100 Hz to 48000 Hz)
        return (long)Math.Ceiling((frames * targetRate / sourceRate) - 1e-7);
    }

    /// <summary>Rejects the audio whose resampled length does not fit in an <see cref="AudioBuffer"/>, or whose samples are larger than <paramref name="maxDecodedSize"/>, before its samples are decoded.</summary>
    private static void CheckLength(long frames, int channels, double sourceRate, double targetRate, long maxDecodedSize)
    {
        if (sourceRate is < AudioBuffer.MinSampleRate or > AudioBuffer.MaxSampleRate)
            throw new InvalidDataException($"The sample rate {sourceRate} of the audio is not between {AudioBuffer.MinSampleRate} and {AudioBuffer.MaxSampleRate}");

        var length = GetResampledLength(frames, sourceRate, targetRate);
        if (length * sizeof(float) > Array.MaxLength)
            throw new InvalidDataException($"The audio of {frames} frames resampled from {sourceRate} Hz to {targetRate} Hz has {length} frames: it does not fit in an AudioBuffer");

        if (Math.Max(frames, length) * channels * sizeof(float) > maxDecodedSize)
            throw new InvalidDataException($"The audio of {frames} frames and {channels} channels resampled from {sourceRate} Hz to {targetRate} Hz is larger than {maxDecodedSize} bytes");
    }
}
