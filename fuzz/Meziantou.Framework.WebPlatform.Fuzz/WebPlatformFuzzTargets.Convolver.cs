using System.Globalization;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.WebAudio;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the <c>ConvolverNode</c>: an input of 1 or 2 channels through a response of 1, 2 or 4 channels, rendered by
/// render quanta of any size (the response is convolved in the time domain up to 64 frames, else by partitions of a render
/// quantum in the frequency domain). Without normalization, every output sample is the convolution of the definition.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private static readonly uint[] ConvolverResponseChannels = [1, 2, 4];

    [FuzzTarget("webplatform-convolver")]
    [FuzzSeedSource(nameof(GetConvolverSeeds))]
    public static void Convolver(ReadOnlySpan<byte> data)
    {
        var position = 0;
        var bytes = data.ToArray();
        byte Next() => position < bytes.Length ? bytes[position++] : (byte)0;

        var renderQuantumSize = (uint)(Next() + 1);
        var responseChannels = ConvolverResponseChannels[Next() % ConvolverResponseChannels.Length];
        var inputChannels = (uint)((Next() % 2) + 1);
        var normalize = Next() % 2 == 1;
        var responseLength = (Next() * 3) + 1;
        var inputLength = (Next() * 2) + 1;
        const float SampleRate = 8000;

        // The samples are the next bytes (repeated when the input is too short), from -1 to 1
        var sampleIndex = 0;
        var samples = bytes.AsSpan(position).ToArray();
        float NextSample() => samples.Length == 0 ? 0 : (sbyte)samples[sampleIndex++ % samples.Length] / 128f;

        var response = new AudioBuffer(new AudioBufferOptions { NumberOfChannels = responseChannels, Length = (uint)responseLength, SampleRate = SampleRate });
        for (var channel = 0; channel < responseChannels; channel++)
        {
            var channelData = response.GetChannelData(channel);
            for (var i = 0; i < channelData.Length; i++)
            {
                channelData[i] = NextSample();
            }
        }

        var input = new AudioBuffer(new AudioBufferOptions { NumberOfChannels = inputChannels, Length = (uint)inputLength, SampleRate = SampleRate });
        for (var channel = 0; channel < inputChannels; channel++)
        {
            var channelData = input.GetChannelData(channel);
            for (var i = 0; i < channelData.Length; i++)
            {
                channelData[i] = NextSample();
            }
        }

        var length = (uint)(inputLength + responseLength + 10);
        var context = new OfflineAudioContext(new OfflineAudioContextOptions { NumberOfChannels = 2, Length = length, SampleRate = SampleRate, RenderSizeHint = renderQuantumSize });
        var convolver = new ConvolverNode(context, new ConvolverOptions { Buffer = response, DisableNormalization = !normalize });
        var source = new AudioBufferSourceNode(context, new AudioBufferSourceOptions { Buffer = input });
        source.Connect(convolver).Connect(context.Destination);
        source.Start();
        var rendering = context.StartRendering();
        FuzzAssert.True(rendering.IsCompletedSuccessfully, "The offline rendering did not complete");
        var output = rendering.Result;

        // https://webaudio.github.io/web-audio-api/#Convolution-channel-configurations
        double Convolve(int inputChannel, int responseChannel, int n, out double bound)
        {
            var inputSamples = input.GetChannelData(Math.Min(inputChannel, (int)inputChannels - 1));
            var responseSamples = response.GetChannelData(responseChannel);
            var sum = 0.0;
            bound = 0.0;
            for (var k = Math.Max(0, n - inputLength + 1); k <= Math.Min(n, responseLength - 1); k++)
            {
                sum += responseSamples[k] * (double)inputSamples[n - k];
                bound += Math.Abs(responseSamples[k] * (double)inputSamples[n - k]);
            }

            return sum;
        }

        for (var channel = 0; channel < 2; channel++)
        {
            var outputSamples = output.GetChannelData(channel);
            for (var n = 0; n < outputSamples.Length; n++)
            {
                FuzzAssert.True(float.IsFinite(outputSamples[n]), $"Channel {channel.ToString(CultureInfo.InvariantCulture)}, sample {n.ToString(CultureInfo.InvariantCulture)} is not finite");
                if (normalize)
                    continue;

                double expected;
                double bound;
                if (responseChannels == 4)
                {
                    expected = Convolve(0, channel, n, out var bound0) + Convolve(1, channel + 2, n, out var bound1);
                    bound = bound0 + bound1;
                }
                else
                {
                    expected = Convolve(channel, responseChannels == 1 ? 0 : channel, n, out bound);
                }

                // The error of the transforms and of the rounding to a float is far below 1e-5 of the sum of the magnitudes
                FuzzAssert.True(Math.Abs(outputSamples[n] - expected) <= 1e-5 * (1 + bound), $"Channel {channel.ToString(CultureInfo.InvariantCulture)}, sample {n.ToString(CultureInfo.InvariantCulture)}: {outputSamples[n].ToString(CultureInfo.InvariantCulture)} instead of {expected.ToString(CultureInfo.InvariantCulture)}");
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetConvolverSeeds()
    {
        // The scenarios of the unit tests (WebAudioTests.ConvolverNode_*): render quantum size - 1, response channels, input
        // channels, normalization, response length / 3, input length / 2, then the samples
        byte[][] scenarios =
        [
            [127, 0, 0, 0, 33, 128, 64, 192, 1, 255, 100, 7],
            [127, 0, 1, 0, 50, 100, 10, 20, 30, 40, 50, 60, 70, 80, 90, 100],
            [127, 1, 1, 0, 80, 120, 200, 3, 57, 99, 140, 13],
            [127, 2, 1, 0, 70, 90, 5, 250, 125, 60, 33],
            [0, 1, 1, 0, 40, 30, 77, 88, 99, 111, 222],
            [1, 0, 1, 1, 40, 30, 1, 2, 3, 4, 5, 6, 7, 8, 9],
            [36, 1, 0, 0, 100, 60, 128, 127, 0, 1, 255],
            [255, 1, 1, 1, 255, 255, 17, 34, 51, 68, 85, 102],
            [127, 0, 0, 0, 4, 100, 64],
            [127, 1, 1, 0, 21, 100, 1, 2, 3],
        ];

        for (var i = 0; i < scenarios.Length; i++)
        {
            yield return ("convolver-" + i.ToString(CultureInfo.InvariantCulture), scenarios[i]);
        }
    }
}
