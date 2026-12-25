using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.JavaScript;
using Meziantou.Framework.WebPlatform.Scripting;
using Meziantou.Framework.WebPlatform.Tests.Scripting;
using Meziantou.Framework.WebPlatform.WebAudio;
using Meziantou.Framework.WebPlatform.WebAudio.Rendering;
using Microsoft.Extensions.Time.Testing;

namespace Meziantou.Framework.WebPlatform.Tests.JavaScript;

/// <summary>The Web Audio API (https://webaudio.github.io/web-audio-api/).</summary>
public sealed class WebAudioTests : IDisposable
{
    private readonly BrowsingContextScope _contexts = new();
    private readonly List<ScriptError> _errors = [];
    private readonly ScriptEngine _engine = TestScriptEngines.Create();
    private readonly FakeTimeProvider _clock = new();

    public void Dispose()
    {
        _contexts.Dispose();
        TestScriptEngines.Dispose(_engine);
    }

    private Document Load(string html)
    {
        var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = _engine,
            TimeProvider = _clock,
            UnhandledScriptError = (_, error) => _errors.Add(error),
        });

        var document = context.Navigate("https://example.com/page.html", _ => html);
        _contexts.EventLoop.RunUntilIdle();
        Assert.Empty(_errors.Select(error => error.Message));
        return document;
    }

    private static Span<byte> Bytes(float[] values) => unsafe(System.Runtime.InteropServices.MemoryMarshal.AsBytes(values.AsSpan()));

    private static AudioBuffer Render(OfflineAudioContext context)
    {
        var task = context.StartRendering();
        Assert.True(task.IsCompletedSuccessfully);
        return task.Result;
    }

    [Fact]
    public void OfflineAudioContext_WithoutWindow_RendersSynchronously()
    {
        var context = new OfflineAudioContext(1, 256, 8000);
        var source = new ConstantSourceNode(context, new ConstantSourceOptions { Offset = 0.25f });
        var gain = new GainNode(context, new GainOptions { Gain = 2 });
        source.Connect(gain).Connect(context.Destination);
        source.Start(64 / 8000.0);
        source.Stop(192 / 8000.0);

        var buffer = Render(context);

        Assert.Equal(256u, buffer.Length);
        Assert.Equal(AudioContextState.Closed, context.State);
        Assert.Equal(256 / 8000.0, context.CurrentTime);
        var samples = buffer.GetChannelData(0);
        Assert.True(samples[..64].IndexOfAnyExcept(0f) < 0);
        Assert.True(samples[64..192].IndexOfAnyExcept(0.5f) < 0);
        Assert.True(samples[192..].IndexOfAnyExcept(0f) < 0);
    }

    [Fact]
    public void AudioParam_Automation_ComputesTheValuesOfTheEvents()
    {
        var context = new OfflineAudioContext(1, 16000, 4000);
        var source = new ConstantSourceNode(context);
        source.Offset.SetValueAtTime(1, 0);
        source.Offset.LinearRampToValueAtTime(2, 1);
        source.Offset.ExponentialRampToValueAtTime(8, 2);
        source.Offset.SetTargetAtTime(0, 2, 0.5f);
        source.Offset.SetValueCurveAtTime([1, 3], 3, 1);
        source.Connect(context.Destination);
        source.Start();

        var samples = Render(context).GetChannelData(0);

        Assert.Equal(1f, samples[0]);
        Assert.Equal(1.5f, samples[2000]);
        Assert.Equal(2f, samples[4000]);
        Assert.Equal((float)(2 * Math.Pow(4, 0.5)), samples[6000]);
        Assert.Equal(8f, samples[8000]);
        Assert.Equal((float)(8 * Math.Exp(-1)), samples[10000]);
        Assert.Equal(1f, samples[12000]);
        Assert.Equal(2f, samples[14000]);
    }

    [Fact]
    public void AudioParam_CancelAndHoldAtTime_HoldsTheValueOfTheRamp()
    {
        var context = new OfflineAudioContext(1, 8000, 4000);
        var source = new ConstantSourceNode(context);
        source.Offset.SetValueAtTime(0, 0);
        source.Offset.LinearRampToValueAtTime(1, 1);
        source.Offset.CancelAndHoldAtTime(0.5);
        source.Connect(context.Destination);
        source.Start();

        var samples = Render(context).GetChannelData(0);

        Assert.Equal(0.25f, samples[1000]);
        Assert.Equal(0.5f, samples[2000]);
        Assert.Equal(0.5f, samples[6000]);
    }

    [Fact]
    public void AudioParam_Exceptions()
    {
        var context = new OfflineAudioContext(1, 128, 8000);
        var gain = new GainNode(context);

        Assert.Throws<RangeErrorException>(() => gain.Gain.SetValueAtTime(1, -1));
        Assert.Throws<RangeErrorException>(() => gain.Gain.ExponentialRampToValueAtTime(0, 1));
        Assert.Throws<RangeErrorException>(() => gain.Gain.SetTargetAtTime(1, 0, -1));
        gain.Gain.SetValueCurveAtTime([0, 1], 1, 1);
        Assert.Equal("NotSupportedError", Assert.Throws<DomException>(() => gain.Gain.SetValueAtTime(1, 1.5)).Name);
        Assert.Equal("InvalidStateError", Assert.Throws<DomException>(() => gain.Gain.SetValueCurveAtTime([0], 3, 1)).Name);

        var source = new AudioBufferSourceNode(context);
        Assert.Equal("InvalidStateError", Assert.Throws<DomException>(() => source.PlaybackRate.AutomationRate = AutomationRate.ARate).Name);
    }

    [Fact]
    public void ChannelMixing_UpMixesMonoToStereo()
    {
        var context = new OfflineAudioContext(2, 128, 8000);
        var source = new ConstantSourceNode(context);
        source.Connect(context.Destination);
        source.Start();

        var buffer = Render(context);

        Assert.Equal(1f, buffer.GetChannelData(0)[0]);
        Assert.Equal(1f, buffer.GetChannelData(1)[0]);
    }

    [Fact]
    public void AudioBuffer_TotalSizeOfTheChannels_IsLimited()
    {
        // Each channel could be allocated, but not the 32 channels together
        var exception = Assert.Throws<DomException>(() => new AudioBuffer(new AudioBufferOptions { NumberOfChannels = 32, Length = 100_000_000, SampleRate = 8000 }));
        Assert.Equal("NotSupportedError", exception.Name);
        Assert.Equal(2u, new AudioBuffer(new AudioBufferOptions { NumberOfChannels = 2, Length = 1000, SampleRate = 8000 }).NumberOfChannels);
    }

    [Fact]
    public void AudioSampleReader_SampleRateOfTheSource_IsLimited()
    {
        // The frames of a quantum at the sample rate of the source would overflow the size of the buffer
        var context = new AudioContext(new AudioContextOptions { SampleRate = 3000 });
        var reader = new AudioSampleReader(context);
        var output = new AudioBus(32, 128);
        reader.Read(new LargeSampleRateSource(), output, 128, gain: 1);

        Assert.Equal(32, output.NumberOfChannels);
        Assert.All(output.GetChannelSpan(31).ToArray(), sample => Assert.Equal(0.5f, sample));
    }

    private sealed class LargeSampleRateSource : IAudioSampleSource
    {
        public int AudioSampleRate => int.MaxValue;

        public int AudioChannelCount => 32;

        public long AudioPosition => 1L << 40;

        public void ReadAudio(long position, Span<float> destination) => destination.Fill(0.5f);
    }

    [Fact]
    public void AudioBufferSourceNode_PlaysTheBufferWithSubSampleStart()
    {
        var context = new OfflineAudioContext(1, 128, 8000);
        var buffer = new AudioBuffer(new AudioBufferOptions { Length = 8, SampleRate = 8000 });
        var samples = buffer.GetChannelData(0);
        for (var i = 0; i < samples.Length; i++)
        {
            samples[i] = i + 1;
        }

        var source = new AudioBufferSourceNode(context, new AudioBufferSourceOptions { Buffer = buffer });
        source.Connect(context.Destination);
        source.Start(10.5 / 8000);

        var output = Render(context).GetChannelData(0);

        Assert.Equal(0f, output[10]);
        Assert.Equal(1.5f, output[11]);
        Assert.Equal(7.5f, output[17]);

        // After the last frame, the signal is extrapolated from the last two frames
        Assert.Equal(8.5f, output[18]);
        Assert.Equal(0f, output[19]);
    }

    [Fact]
    public void Graph_CycleWithoutDelayIsMuted()
    {
        var context = new OfflineAudioContext(1, 128, 8000);
        var source = new ConstantSourceNode(context);
        var gain1 = new GainNode(context);
        var gain2 = new GainNode(context);
        source.Connect(gain1).Connect(gain2).Connect(gain1);
        gain2.Connect(context.Destination);
        source.Start();

        var output = Render(context).GetChannelData(0);

        Assert.True(output.IndexOfAnyExcept(0f) < 0);
    }

    [Fact]
    public void AudioNode_ConnectionErrors()
    {
        var context1 = new OfflineAudioContext(1, 128, 8000);
        var context2 = new OfflineAudioContext(1, 128, 8000);
        var gain = new GainNode(context1);

        Assert.Equal("InvalidAccessError", Assert.Throws<DomException>(() => gain.Connect(context2.Destination)).Name);
        Assert.Equal("IndexSizeError", Assert.Throws<DomException>(() => gain.Connect(context1.Destination, 1)).Name);
        Assert.Equal("InvalidAccessError", Assert.Throws<DomException>(() => gain.Disconnect(context1.Destination)).Name);
        Assert.Equal("NotSupportedError", Assert.Throws<DomException>(() => gain.ChannelCount = 0).Name);
        Assert.Equal("NotSupportedError", Assert.Throws<DomException>(() => context1.Destination.ChannelCount = 2).Name);
    }

    [Fact]
    public void OscillatorNode_SineMatchesTheMathematicalSine()
    {
        var context = new OfflineAudioContext(1, 256, 48000);
        var oscillator = new OscillatorNode(context, new OscillatorOptions { Frequency = 1000 });
        oscillator.Connect(context.Destination);
        oscillator.Start();

        var samples = Render(context).GetChannelData(0);

        for (var i = 0; i < samples.Length; i++)
        {
            Assert.True(Math.Abs(samples[i] - Math.Sin(2 * Math.PI * 1000 * i / 48000)) < 1e-6, $"Sample {i}");
        }
    }

    [Fact]
    public void OscillatorNode_SquareIsBandLimitedAndNormalized()
    {
        var context = new OfflineAudioContext(1, 4800, 48000);
        var oscillator = new OscillatorNode(context, new OscillatorOptions { Type = OscillatorType.Square, Frequency = 100 });
        oscillator.Connect(context.Destination);
        oscillator.Start();

        var samples = Render(context).GetChannelData(0);

        var max = 0f;
        foreach (var sample in samples)
        {
            max = Math.Max(max, Math.Abs(sample));
        }

        // The normalization of the full waveform applies to the band-limited one (its Gibbs oscillations are smaller)
        Assert.True(max is > 0.95f and <= 1.0001f, $"Maximum {max}");
        // The flat parts are below the overshoot of the Gibbs phenomenon, which is normalized to 1
        Assert.True(samples[120] is > 0.8f and < 0.9f, $"Sample {samples[120]}");
        Assert.True(samples[360] is < -0.8f and > -0.9f, $"Sample {samples[360]}");
    }

    [Fact]
    public void DelayNode_DelaysTheInput()
    {
        // The delay time is a float: 200 frames at 8192 Hz is exact
        var context = new OfflineAudioContext(1, 512, 8192);
        var buffer = new AudioBuffer(new AudioBufferOptions { Length = 1, SampleRate = 8192 });
        buffer.GetChannelData(0)[0] = 1;
        var source = new AudioBufferSourceNode(context, new AudioBufferSourceOptions { Buffer = buffer });
        var delay = new DelayNode(context, new DelayOptions { DelayTime = 200 / 8192.0 });
        source.Connect(delay).Connect(context.Destination);
        source.Start();

        var samples = Render(context).GetChannelData(0);

        Assert.Equal(200, samples.IndexOfAnyExcept(0f));
        Assert.Equal(1f, samples[200]);
        Assert.Equal(-1, samples[201..].IndexOfAnyExcept(0f));
    }

    [Fact]
    public void DelayNode_InACycleDelaysByARenderQuantum()
    {
        var context = new OfflineAudioContext(1, 512, 8000);
        var buffer = new AudioBuffer(new AudioBufferOptions { Length = 1, SampleRate = 8000 });
        buffer.GetChannelData(0)[0] = 1;
        var source = new AudioBufferSourceNode(context, new AudioBufferSourceOptions { Buffer = buffer });
        var gain = new GainNode(context, new GainOptions { Gain = 0.5f });
        var delay = new DelayNode(context, new DelayOptions { DelayTime = 0 });
        source.Connect(gain);
        gain.Connect(delay).Connect(gain);
        gain.Connect(context.Destination);
        source.Start();

        var samples = Render(context).GetChannelData(0);

        Assert.Equal(0.5f, samples[0]);
        Assert.Equal(0.25f, samples[128]);
        Assert.Equal(0.125f, samples[256]);
    }

    [Fact]
    public void DelayNode_InACycleWithAMaxDelayTimeBelowARenderQuantumDelaysByARenderQuantum()
    {
        var context = new OfflineAudioContext(1, 512, 8000);
        var buffer = new AudioBuffer(new AudioBufferOptions { Length = 1, SampleRate = 8000 });
        buffer.GetChannelData(0)[0] = 1;
        var source = new AudioBufferSourceNode(context, new AudioBufferSourceOptions { Buffer = buffer });
        var gain = new GainNode(context, new GainOptions { Gain = 0.5f });
        var delay = new DelayNode(context, new DelayOptions { MaxDelayTime = 0.001, DelayTime = 0.001 });
        delay.DelayTime.SetValueAtTime(0, 0.02);
        source.Connect(gain);
        gain.Connect(delay).Connect(gain);
        gain.Connect(context.Destination);
        source.Start();

        var samples = Render(context).GetChannelData(0);

        Assert.Equal(0.5f, samples[0]);
        Assert.Equal(0.25f, samples[128]);
        Assert.Equal(0.125f, samples[256]);
        Assert.Equal(0.0625f, samples[384]);
    }

    [Fact]
    public void ChannelSplitterAndMerger_SwapTheChannels()
    {
        var context = new OfflineAudioContext(2, 128, 8000);
        var left = new ConstantSourceNode(context, new ConstantSourceOptions { Offset = 1 });
        var right = new ConstantSourceNode(context, new ConstantSourceOptions { Offset = 2 });
        var merger1 = new ChannelMergerNode(context, new ChannelMergerOptions { NumberOfInputs = 2 });
        var splitter = new ChannelSplitterNode(context, new ChannelSplitterOptions { NumberOfOutputs = 2 });
        var merger2 = new ChannelMergerNode(context, new ChannelMergerOptions { NumberOfInputs = 2 });
        left.Connect(merger1, 0, 0);
        right.Connect(merger1, 0, 1);
        merger1.Connect(splitter);
        splitter.Connect(merger2, 0, 1);
        splitter.Connect(merger2, 1, 0);
        merger2.Connect(context.Destination);
        left.Start();
        right.Start();

        var buffer = Render(context);

        Assert.Equal(2f, buffer.GetChannelData(0)[0]);
        Assert.Equal(1f, buffer.GetChannelData(1)[0]);
        Assert.Equal("InvalidStateError", Assert.Throws<DomException>(() => merger1.ChannelCount = 2).Name);
        Assert.Equal("IndexSizeError", Assert.Throws<DomException>(() => new ChannelSplitterNode(context, new ChannelSplitterOptions { NumberOfOutputs = 33 })).Name);
    }

    [Fact]
    public void BiquadFilterNode_FiltersAndComputesTheFrequencyResponse()
    {
        var context = new OfflineAudioContext(1, 4096, 8000);
        var filter = new BiquadFilterNode(context, new BiquadFilterOptions { Type = BiquadFilterType.Lowpass, Frequency = 500 });
        float[] frequencies = [0, 500, 3999, 5000];
        var magnitudes = new float[4];
        var phases = new float[4];
        filter.GetFrequencyResponse(Bytes(frequencies), Bytes(magnitudes), Bytes(phases));

        Assert.True(Math.Abs(magnitudes[0] - 1) < 1e-6);
        Assert.True(magnitudes[2] < 1e-3);
        Assert.True(float.IsNaN(magnitudes[3]));

        // A constant input converges to the DC gain of the filter
        var source = new ConstantSourceNode(context);
        source.Connect(filter).Connect(context.Destination);
        source.Start();
        var samples = Render(context).GetChannelData(0);
        Assert.True(Math.Abs(samples[^1] - 1) < 1e-4);
    }

    [Fact]
    public void IIRFilterNode_MatchesTheEquivalentBiquad()
    {
        var context = new OfflineAudioContext(2, 1024, 8000);
        var coefficients = BiquadFilterNode.ComputeCoefficients(BiquadFilterType.Highpass, 1000, 0, 1, 0, 8000);
        var iir = new IIRFilterNode(context, new IIRFilterOptions { Feedforward = [coefficients.B0, coefficients.B1, coefficients.B2], Feedback = [1, coefficients.A1, coefficients.A2] });
        var biquad = new BiquadFilterNode(context, new BiquadFilterOptions { Type = BiquadFilterType.Highpass, Frequency = 1000 });
        var merger = new ChannelMergerNode(context, new ChannelMergerOptions { NumberOfInputs = 2 });
        var oscillator = new OscillatorNode(context, new OscillatorOptions { Type = OscillatorType.Sawtooth, Frequency = 300 });
        oscillator.Connect(iir).Connect(merger, 0, 0);
        oscillator.Connect(biquad).Connect(merger, 0, 1);
        merger.Connect(context.Destination);
        oscillator.Start();

        var buffer = Render(context);

        var iirSamples = buffer.GetChannelData(0);
        var biquadSamples = buffer.GetChannelData(1);
        for (var i = 0; i < iirSamples.Length; i++)
        {
            Assert.True(Math.Abs(iirSamples[i] - biquadSamples[i]) < 1e-5, $"Sample {i}");
        }

        Assert.Equal("InvalidStateError", Assert.Throws<DomException>(() => new IIRFilterNode(context, new IIRFilterOptions { Feedforward = [0], Feedback = [1] })).Name);
        Assert.Equal("NotSupportedError", Assert.Throws<DomException>(() => new IIRFilterNode(context, new IIRFilterOptions { Feedforward = [1], Feedback = [] })).Name);
    }

    [Fact]
    public void ConvolverNode_WithAnImpulseOutputsItsInput()
    {
        var context = new OfflineAudioContext(1, 1024, 8000);
        var impulse = new AudioBuffer(new AudioBufferOptions { Length = 300, SampleRate = 8000 });
        impulse.GetChannelData(0)[100] = 1;
        var convolver = new ConvolverNode(context, new ConvolverOptions { Buffer = impulse, DisableNormalization = true });
        var input = new AudioBuffer(new AudioBufferOptions { Length = 256, SampleRate = 8000 });
        var inputSamples = input.GetChannelData(0);
        for (var i = 0; i < inputSamples.Length; i++)
        {
            inputSamples[i] = (float)Math.Sin(i / 10.0);
        }

        var source = new AudioBufferSourceNode(context, new AudioBufferSourceOptions { Buffer = input });
        source.Connect(convolver).Connect(context.Destination);
        source.Start();

        var output = Render(context).GetChannelData(0);

        Assert.Equal(-1, output[..100].IndexOfAnyExcept(0f));
        for (var i = 0; i < 256; i++)
        {
            Assert.True(Math.Abs(output[100 + i] - inputSamples[i]) < 1e-6, $"Sample {i}");
        }

        Assert.Equal(-1, output[356..].IndexOfAnyExcept(0f));
    }

    [Fact]
    public void ConvolverNode_WithAShortResponse_ComputesTheConvolution()
    {
        // A response of at most 64 frames is convolved in the time domain
        var context = new OfflineAudioContext(1, 1024, 8000);
        var response = new AudioBuffer(new AudioBufferOptions { Length = 13, SampleRate = 8000 });
        var responseSamples = response.GetChannelData(0);
        for (var i = 0; i < responseSamples.Length; i++)
        {
            responseSamples[i] = (i + 1) * (i % 2 == 0 ? 0.05f : -0.03f);
        }

        var convolver = new ConvolverNode(context, new ConvolverOptions { Buffer = response, DisableNormalization = true });
        var input = new AudioBuffer(new AudioBufferOptions { Length = 300, SampleRate = 8000 });
        var inputSamples = input.GetChannelData(0);
        for (var i = 0; i < inputSamples.Length; i++)
        {
            inputSamples[i] = (float)Math.Sin(i / 7.0);
        }

        var source = new AudioBufferSourceNode(context, new AudioBufferSourceOptions { Buffer = input });
        source.Connect(convolver).Connect(context.Destination);
        source.Start();

        var output = Render(context).GetChannelData(0);

        // The input ends at frame 300 and the response at frame 312: the history wraps many times and the tail is silent
        for (var n = 0; n < output.Length; n++)
        {
            var expected = 0.0;
            for (var k = 0; k < responseSamples.Length; k++)
            {
                if (n - k is >= 0 and < 300)
                {
                    expected += responseSamples[k] * (double)inputSamples[n - k];
                }
            }

            Assert.True(Math.Abs(output[n] - expected) < 1e-6, $"Sample {n}: {output[n]} instead of {expected}");
        }

        Assert.Equal(-1, output[312..].IndexOfAnyExcept(0f));
    }

#pragma warning disable CA5394 // The values are reproducible (seeded), not secret
    [Theory]
    [InlineData(128u, 1u, 1u)]
    [InlineData(128u, 1u, 2u)]
    [InlineData(128u, 2u, 2u)]
    [InlineData(128u, 4u, 2u)]
    [InlineData(1u, 2u, 2u)]
    [InlineData(2u, 1u, 2u)]
    [InlineData(37u, 2u, 1u)]
    [InlineData(256u, 2u, 2u)]
    public void ConvolverNode_WithALongResponse_ComputesTheConvolution(uint renderQuantumSize, uint responseChannels, uint inputChannels)
    {
        // A response of more than 64 frames is convolved by partitions of a render quantum, in the frequency domain
        const int ResponseLength = 1000;
        const int InputLength = 700;
        var context = new OfflineAudioContext(new OfflineAudioContextOptions { NumberOfChannels = 2, Length = 2048, SampleRate = 8000, RenderSizeHint = renderQuantumSize });
        var random = new Random(42);
        var response = new AudioBuffer(new AudioBufferOptions { NumberOfChannels = responseChannels, Length = ResponseLength, SampleRate = 8000 });
        for (var channel = 0; channel < responseChannels; channel++)
        {
            var samples = response.GetChannelData(channel);
            for (var i = 0; i < samples.Length; i++)
            {
                samples[i] = (random.NextSingle() - 0.5f) * MathF.Exp(-4f * i / ResponseLength);
            }
        }

        var input = new AudioBuffer(new AudioBufferOptions { NumberOfChannels = inputChannels, Length = InputLength, SampleRate = 8000 });
        for (var channel = 0; channel < inputChannels; channel++)
        {
            var samples = input.GetChannelData(channel);
            for (var i = 0; i < samples.Length; i++)
            {
                samples[i] = random.NextSingle() - 0.5f;
            }
        }

        var convolver = new ConvolverNode(context, new ConvolverOptions { Buffer = response, DisableNormalization = true });
        var source = new AudioBufferSourceNode(context, new AudioBufferSourceOptions { Buffer = input });
        source.Connect(convolver).Connect(context.Destination);
        source.Start();

        var output = Render(context);

        // https://webaudio.github.io/web-audio-api/#Convolution-channel-configurations: the left output is the left input
        // convolved with the first channel of the response (plus the right input convolved with the third one in true stereo)
        double Convolve(int inputChannel, int responseChannel, int n)
        {
            var inputSamples = input.GetChannelData(Math.Min(inputChannel, (int)inputChannels - 1));
            var responseSamples = response.GetChannelData(responseChannel);
            var sum = 0.0;
            for (var k = Math.Max(0, n - InputLength + 1); k <= Math.Min(n, ResponseLength - 1); k++)
            {
                sum += responseSamples[k] * (double)inputSamples[n - k];
            }

            return sum;
        }

        for (var channel = 0; channel < 2; channel++)
        {
            var samples = output.GetChannelData(channel);
            for (var n = 0; n < samples.Length; n++)
            {
                var expected = responseChannels switch
                {
                    1 => Convolve(channel, 0, n),
                    2 => Convolve(channel, channel, n),
                    _ => Convolve(0, channel, n) + Convolve(1, channel + 2, n),
                };

                Assert.True(Math.Abs(samples[n] - expected) < 1e-5, $"Channel {channel}, sample {n}: {samples[n]} instead of {expected}");
            }

            Assert.Equal(-1, samples[(InputLength + ResponseLength - 1)..].IndexOfAnyExcept(0f));
        }
    }

    [Theory]
    [InlineData(1, 65)]
    [InlineData(1, 1100)]
    [InlineData(3, 80)]
    [InlineData(5, 3000)]
    [InlineData(63, 20_000)]
    [InlineData(64, 129)]
    [InlineData(128, 65)]
    [InlineData(128, 128)]
    [InlineData(128, 129)]
    [InlineData(128, 2047)]
    [InlineData(128, 2048)]
    [InlineData(128, 40_000)]
    [InlineData(441, 30_000)]
    [InlineData(5000, 70)]
    [InlineData(5000, 4999)]
    [InlineData(5000, 15_000)]
    [InlineData(20_000, 45_000)]
    public void Convolver_ComputesTheConvolution(int blockSize, int responseLength)
    {
        var random = new Random(responseLength);
        var response = new float[responseLength];
        for (var i = 0; i < response.Length; i++)
        {
            response[i] = random.NextSingle() - 0.5f;
        }

        // The input is made of a few samples, on the boundaries of the blocks and everywhere
        var length = (int)(Math.Ceiling((responseLength + 40_000.0) / blockSize) * blockSize);
        var input = new SortedDictionary<int, float> { [0] = 0.5f, [blockSize - 1] = -0.25f, [Math.Min(blockSize, length - 1)] = 0.75f, [length - 1] = 1 };
        for (var i = 0; i < 40; i++)
        {
            input[random.Next(length)] = random.NextSingle() - 0.5f;
        }

        const double Scale = 0.5;
        var expected = new double[length];
        foreach (var (position, sample) in input)
        {
            for (var i = 0; i < responseLength && position + i < length; i++)
            {
                expected[position + i] += sample * Scale * response[i];
            }
        }

        // The second pass checks that nothing remains of the first one
        var convolver = new Convolver(response, Scale, blockSize);
        AssertConvolution(convolver, "first pass");
        convolver.Reset();
        AssertConvolution(convolver, "after a reset");
        AssertConvolution(convolver.CloneResponse(), "clone");

        void AssertConvolution(Convolver convolver, string description)
        {
            var block = new float[blockSize];
            var output = new float[blockSize];
            for (var start = 0; start < length; start += blockSize)
            {
                Array.Clear(block);
                var silent = true;
                for (var i = 0; i < blockSize; i++)
                {
                    if (input.TryGetValue(start + i, out var sample))
                    {
                        block[i] = sample;
                        silent = false;
                    }
                }

                convolver.Process(silent ? [] : block, output, accumulate: false);
                for (var i = 0; i < blockSize; i++)
                {
                    if (Math.Abs(output[i] - expected[start + i]) > 1e-6)
                        Assert.Fail($"{description}, sample {start + i}: {output[i]} instead of {expected[start + i]}");
                }
            }
        }
    }

    [Fact]
    public void Convolver_LongResponseWithASmallRenderQuantum_DoesNotMultiplyThePartsOfAQuantum()
    {
        // The parts of a response of 3 million samples would be as many transforms with a render quantum of 1 frame
        var response = new float[3_000_000];
        Array.Fill(response, 0.001f);
        var sample = CpuTimeBudget.Run("The convolution of 40,000 samples with a response of 3 million samples", TimeSpan.FromSeconds(60), () =>
        {
            var convolver = new Convolver(response, 1, blockSize: 1);
            var output = new float[1];
            for (var i = 0; i < 40_000; i++)
            {
                convolver.Process([1f], output, accumulate: false);
            }

            return output[0];
        });

        Assert.True(Math.Abs(sample - 40) < 0.001, $"{sample}");
    }

    [Theory]
    [InlineData(4)]
    [InlineData(8)]
    [InlineData(128)]
    [InlineData(4096)]
    public void RealFft_ComputesTheFirstHalfOfTheSpectrum(int size)
    {
        var random = new Random(size);
        var values = new double[size];
        for (var i = 0; i < size; i++)
        {
            values[i] = random.NextDouble() - 0.5;
        }

        var expectedReal = values.ToArray();
        var expectedImaginary = new double[size];
        Fft.Get(size).Transform(expectedReal, expectedImaginary, inverse: false);

        var fft = RealFft.Get(size);
        var real = new double[fft.BinCount];
        var imaginary = new double[fft.BinCount];
        fft.Forward(values, real, imaginary);
        expectedImaginary[0] = expectedReal[size / 2];
        for (var i = 0; i < fft.BinCount; i++)
        {
            Assert.True(Math.Abs(real[i] - expectedReal[i]) < 1e-11, $"Real part of the bin {i}");
            Assert.True(Math.Abs(imaginary[i] - expectedImaginary[i]) < 1e-11, $"Imaginary part of the bin {i}");
        }

        var result = new double[size];
        fft.Inverse(real, imaginary, result);
        for (var i = 0; i < size; i++)
        {
            Assert.True(Math.Abs((result[i] / size) - values[i]) < 1e-14, $"Value {i}");
        }
    }

    [Fact]
    public void Fft_OnlyTheTablesOfTheSmallSizesAreKept()
    {
        var small = GetReference(1024);
        var large = GetReference(1 << 18);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.True(small.IsAlive);
        Assert.False(large.IsAlive);

        // A large size is shared while it is used
        var fft = Fft.Get(1 << 18);
        Assert.Same(fft, Fft.Get(1 << 18));

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static WeakReference GetReference(int size) => new(Fft.Get(size));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(8)]
    [InlineData(16)]
    [InlineData(64)]
    [InlineData(256)]
    [InlineData(2048)]
    public void Fft_ComputesTheValuesOfTheRadix2Algorithm(int size)
    {
        // The vectorized butterflies do the operations of the scalar algorithm: the results are the same, bit for bit
        var random = new Random(size);
        foreach (var inverse in new[] { false, true })
        {
            var real = new double[size];
            var imaginary = new double[size];
            for (var i = 0; i < size; i++)
            {
                real[i] = random.NextDouble() - 0.5;
                imaginary[i] = i % 3 == 0 ? 0 : random.NextDouble() - 0.5;
            }

            var expectedReal = real.ToArray();
            var expectedImaginary = imaginary.ToArray();
            ScalarFft(expectedReal, expectedImaginary, inverse);

            Fft.Get(size).Transform(real, imaginary, inverse);

            Assert.Equal(expectedReal.Select(BitConverter.DoubleToInt64Bits), real.Select(BitConverter.DoubleToInt64Bits));
            Assert.Equal(expectedImaginary.Select(BitConverter.DoubleToInt64Bits), imaginary.Select(BitConverter.DoubleToInt64Bits));
        }

        static void ScalarFft(double[] real, double[] imaginary, bool inverse)
        {
            var n = real.Length;
            var bits = System.Numerics.BitOperations.Log2((uint)n);
            for (var i = 0; i < n; i++)
            {
                var j = 0;
                for (var b = 0; b < bits; b++)
                {
                    j |= ((i >> b) & 1) << (bits - 1 - b);
                }

                if (j > i)
                {
                    (real[i], real[j]) = (real[j], real[i]);
                    (imaginary[i], imaginary[j]) = (imaginary[j], imaginary[i]);
                }
            }

            var sign = inverse ? 1.0 : -1.0;
            for (var length = 2; length <= n; length <<= 1)
            {
                var half = length >> 1;
                var step = n / length;
                for (var start = 0; start < n; start += length)
                {
                    for (var k = 0; k < half; k++)
                    {
                        var wr = Math.Cos(2 * Math.PI * (k * step) / n);
                        var wi = sign * Math.Sin(2 * Math.PI * (k * step) / n);
                        var a = start + k;
                        var b = a + half;
                        var xr = (real[b] * wr) - (imaginary[b] * wi);
                        var xi = (real[b] * wi) + (imaginary[b] * wr);
                        real[b] = real[a] - xr;
                        imaginary[b] = imaginary[a] - xi;
                        real[a] += xr;
                        imaginary[a] += xi;
                    }
                }
            }
        }
    }
#pragma warning restore CA5394

    [Fact]
    public void WaveShaperNode_MapsTheInputWithTheCurve()
    {
        var context = new OfflineAudioContext(1, 128, 8000);
        var source = new ConstantSourceNode(context, new ConstantSourceOptions { Offset = 0.5f });
        var shaper = new WaveShaperNode(context, new WaveShaperOptions { Curve = [-1, 0, 2] });
        source.Connect(shaper).Connect(context.Destination);
        source.Start();

        Assert.Equal(1f, Render(context).GetChannelData(0)[0]);
        Assert.Equal("InvalidStateError", Assert.Throws<DomException>(() => shaper.Curve = [0, 1]).Name);
    }

    [Fact]
    public void Panners_PanTheInput()
    {
        var context = new OfflineAudioContext(2, 128, 8000);
        var source = new ConstantSourceNode(context);
        var stereoPanner = new StereoPannerNode(context, new StereoPannerOptions { Pan = -1 });
        var panner = new PannerNode(context, new PannerOptions { PositionX = 1, RolloffFactor = 0 });
        var merger = new ChannelMergerNode(context, new ChannelMergerOptions { NumberOfInputs = 2 });
        var splitter1 = new ChannelSplitterNode(context, new ChannelSplitterOptions { NumberOfOutputs = 2 });
        var splitter2 = new ChannelSplitterNode(context, new ChannelSplitterOptions { NumberOfOutputs = 2 });
        source.Connect(stereoPanner).Connect(splitter1);
        source.Connect(panner).Connect(splitter2);

        // Channel 0: the right channel of the stereo panner (silent); channel 1: the right channel of the panner (the whole signal)
        splitter1.Connect(merger, 1, 0);
        splitter2.Connect(merger, 1, 1);
        merger.Connect(context.Destination);
        source.Start();

        var buffer = Render(context);

        Assert.True(Math.Abs(buffer.GetChannelData(0)[0]) < 1e-7);
        Assert.True(Math.Abs(buffer.GetChannelData(1)[0] - 1) < 1e-6);
    }

    [Fact]
    public void AnalyserNode_ProvidesTheTimeDomainAndFrequencyData()
    {
        var context = new OfflineAudioContext(1, 2048, 8000);
        var oscillator = new OscillatorNode(context, new OscillatorOptions { Frequency = 1000 });
        var analyser = new AnalyserNode(context, new AnalyserOptions { FftSize = 256, SmoothingTimeConstant = 0 });
        oscillator.Connect(analyser).Connect(context.Destination);
        oscillator.Start();

        var output = Render(context).GetChannelData(0);
        var timeDomain = new float[256];
        analyser.GetFloatTimeDomainData(Bytes(timeDomain));
        var frequencies = new float[128];
        analyser.GetFloatFrequencyData(Bytes(frequencies));

        Assert.Equal(output[^1], timeDomain[^1]);
        Assert.Equal(output[^256], timeDomain[0]);

        // The peak is the bin of 1000 Hz (128 bins from 0 to 4000 Hz)
        var peak = 0;
        for (var i = 1; i < frequencies.Length; i++)
        {
            if (frequencies[i] > frequencies[peak])
            {
                peak = i;
            }
        }

        Assert.Equal(32, peak);
        Assert.Equal("IndexSizeError", Assert.Throws<DomException>(() => analyser.FftSize = 100).Name);
    }

    [Fact]
    public void DynamicsCompressorNode_ReducesTheGainOfALoudSignal()
    {
        var context = new OfflineAudioContext(1, 8192, 8000);
        var source = new ConstantSourceNode(context);
        var compressor = new DynamicsCompressorNode(context);
        source.Connect(compressor).Connect(context.Destination);
        source.Start();

        var samples = Render(context).GetChannelData(0);

        Assert.True(compressor.Reduction < -5, $"Reduction {compressor.Reduction}");
        Assert.True(samples[^1] < 1);
        Assert.Equal("InvalidStateError", Assert.Throws<DomException>(() => compressor.Ratio.AutomationRate = AutomationRate.ARate).Name);
    }

    [Fact]
    public void DynamicsCompressorNode_AutomaticMakeupGain_CannotBeModified()
    {
        var context = new OfflineAudioContext(1, 256, 8000);
        var compressor = new DynamicsCompressorNode(context);
        var source = new ConstantSourceNode(context);

        // The makeup gain of the default threshold, knee and ratio: 0.6 * -(the compression curve of 0 dB)
        Assert.Equal(5.28f, compressor.MakeupGain.Value, 0.01f);
        Assert.Equal(0f, compressor.MakeupGain.DefaultValue);
        Assert.Equal(AutomationRate.KRate, compressor.MakeupGain.AutomationRate);
        Assert.Equal("InvalidStateError", Assert.Throws<DomException>(() => compressor.MakeupGain.Value = 2).Name);
        Assert.Equal("InvalidStateError", Assert.Throws<DomException>(() => compressor.MakeupGain.SetValueAtTime(2, 0)).Name);
        Assert.Equal("InvalidStateError", Assert.Throws<DomException>(() => compressor.MakeupGain.CancelScheduledValues(0)).Name);
        Assert.Equal("InvalidStateError", Assert.Throws<DomException>(() => source.Connect(compressor.MakeupGain)).Name);
    }

    [Fact]
    public void DynamicsCompressorNode_FixedMakeupGain_AmplifiesTheSignal()
    {
        static float RenderLastSample(float makeupGain)
        {
            var context = new OfflineAudioContext(1, 8192, 8000);
            var source = new ConstantSourceNode(context, new ConstantSourceOptions { Offset = 0.01f });
            var compressor = new DynamicsCompressorNode(context, new DynamicsCompressorOptions { MakeupGain = makeupGain });
            source.Connect(compressor).Connect(context.Destination);
            source.Start();
            return Render(context).GetChannelData(0)[^1];
        }

        var context = new OfflineAudioContext(1, 256, 8000);
        var compressor = new DynamicsCompressorNode(context, new DynamicsCompressorOptions { MakeupGain = 6 });
        Assert.Equal(6f, compressor.MakeupGain.Value);
        compressor.MakeupGain.Value = 3;
        Assert.Equal(3f, compressor.MakeupGain.Value);

        // A quiet signal is not compressed: the makeup gain in dB is applied to it
        Assert.Equal(0.01f, RenderLastSample(0), 0.0001f);
        Assert.Equal(0.01f * MathF.Pow(10, 20f / 20), RenderLastSample(20), 0.0001f);
    }

    [Fact]
    public void Script_DynamicsCompressorNode_MakeupGain()
    {
        var document = Load("""
            <script>
              const context = new OfflineAudioContext(1, 256, 8000);
              const automatic = new DynamicsCompressorNode(context);
              const fixed = new DynamicsCompressorNode(context, { makeupGain: 4 });
              let error;
              try { automatic.makeupGain.value = 1; } catch (e) { error = e.name; }
              document.title = [automatic.makeupGain.value.toFixed(1), fixed.makeupGain.value, automatic.makeupGain.automationRate, error].join();
            </script>
            """);

        Assert.Equal("5.3,4,k-rate,InvalidStateError", document.Title);
    }

    [Fact]
    public void Script_RendersAnOfflineContext()
    {
        var document = Load("""
            <script>
              const context = new OfflineAudioContext({ numberOfChannels: 1, length: 256, sampleRate: 8000 });
              const events = [];
              context.onstatechange = () => events.push('statechange:' + context.state);
              context.oncomplete = e => events.push('complete:' + e.renderedBuffer.length);
              const source = new ConstantSourceNode(context, { offset: 0.5 });
              source.connect(context.destination);
              source.start();
              source.onended = () => events.push('ended');
              source.stop(0.01);
              const promise = context.startRendering();
              events.push('state:' + context.state);
              promise.then(buffer => {
                const data = buffer.getChannelData(0);
                document.title = [data[0], data[79], data[80], buffer.duration, context.currentTime, data === buffer.getChannelData(0), ...events].join();
              });
            </script>
            """);

        Assert.Equal("0.5,0.5,0,0.032,0.032,true,state:running,statechange:running,ended", document.Title);
    }

    [Theory]
    [InlineData("for (let i = 0; i < 20; i++) context.createChannelSplitter(32);")]
    [InlineData("for (let i = 0; i < 100; i++) context.createGain();")]
    [InlineData("const buffer = context.createBuffer(1, 1_000_000, 768000); const convolver = context.createConvolver(); convolver.buffer = buffer;")]
    [InlineData("const source = context.createConstantSource(); const gain = context.createGain(); gain.channelCount = 32; gain.channelCountMode = 'explicit'; source.connect(gain).connect(context.destination); source.start(); context.startRendering();")]
    public void Script_BuffersOfTheNodesAboveTheMemoryLimitOfTheScript_AreRefused(string script)
    {
        using var engine = new JavaScriptScriptEngine(new JavaScriptScriptEngineOptions { MemoryLimit = 32 * 1024 * 1024 });
        var errors = new List<string>();
        var context = _contexts.Create(new BrowsingContextOptions { ScriptEngine = engine, TimeProvider = _clock, UnhandledScriptError = (_, error) => errors.Add(error.Message) });
        var before = GC.GetAllocatedBytesForCurrentThread();
        var document = context.Navigate("https://example.com/", _ => $$"""
            <script>
              const context = new OfflineAudioContext({ numberOfChannels: 1, length: 1, sampleRate: 768000, renderSizeHint: 460800 });
              document.title = 'started';
              {{script}}
              document.title = 'continued';
            </script>
            """);
        _contexts.EventLoop.RunUntilIdle();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal("started", document.Title);
        Assert.Single(errors);
        Assert.True(allocated < 50_000_000, $"{allocated} bytes");
    }

    [Theory]
    [InlineData("gain.connect(context.destination);")]
    [InlineData("const target = context.createGain(); gain.connect(target.gain);")]
    [InlineData("gain.channelCountMode = 'max'; gain.connect(context.destination); gain.channelCountMode = 'explicit';")]
    [InlineData("gain.channelCount = 1; gain.connect(context.destination); gain.channelCount = 32;")]
    [InlineData("const source = context.createBufferSource(); source.connect(context.destination); source.buffer = context.createBuffer(32, 1, 48000);")]
    [InlineData("const source = context.createBufferSource(); source.buffer = context.createBuffer(32, 1, 48000); source.start();")]
    [InlineData("gain.channelCount = 1; for (let i = 0; i < 20; i++) { const other = context.createGain(); other.channelCount = 8; other.channelCountMode = 'explicit'; gain.connect(other); }")]
    public void Script_BuffersOfARunningContextAboveTheMemoryLimitOfTheScript_AreRefused(string script)
    {
        foreach (var createContext in (string[])["new AudioContext({ sampleRate: 48000, renderSizeHint: 288000 })", "new OfflineAudioContext({ numberOfChannels: 1, length: 2880000, sampleRate: 48000, renderSizeHint: 288000 }); context.suspend(0).then(steps); context.startRendering()"])
        {
            using var engine = new JavaScriptScriptEngine(new JavaScriptScriptEngineOptions { MemoryLimit = 32 * 1024 * 1024 });
            var errors = new List<string>();
            var context = _contexts.Create(new BrowsingContextOptions { ScriptEngine = engine, TimeProvider = _clock, UnhandledScriptError = (_, error) => errors.Add(error.Message) });
            var document = context.Navigate("https://example.com/", _ => $$"""
                <script>
                  function steps() {
                    document.title = 'started';
                    const gain = context.createGain();
                    gain.channelCount = 32;
                    gain.channelCountMode = 'explicit';
                    {{script}}
                    document.title = 'continued';
                  }

                  const context = {{createContext}};
                  if (context instanceof AudioContext) setTimeout(steps, 100);
                </script>
                """);

            // The context renders after the script is stopped, without the buffers that the script asked for
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 20; i++)
            {
                _contexts.EventLoop.RunUntilIdle();
                _clock.Advance(TimeSpan.FromSeconds(1));
            }

            var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Equal("started", document.Title);
            Assert.Single(errors);
            Assert.True(allocated < 50_000_000, $"{createContext}: {allocated} bytes");
        }
    }

    // The delay lines are allocated by the rendering, and their size does not depend on the render quantum. A worklet node refused
    // by the limit is not rendered.
    [Theory]
    [InlineData("", "for (let i = 0; i < 4; i++) source.connect(context.createDelay(179)).connect(context.destination);", false)]
    [InlineData("", "for (let i = 0; i < 20; i++) source.connect(context.createDelay(1)).connect(context.destination);", true)]
    [InlineData("", "for (let i = 0; i < 60; i++) source.connect(context.createDelay(10)).connect(context.destination);", false)]
    [InlineData("", "const merger = context.createChannelMerger(32); for (let i = 0; i < 32; i++) new OscillatorNode(context).connect(context.createDelay(1)).connect(merger, 0, i);", true)]
    [InlineData("", "const merger = context.createChannelMerger(32); source.connect(merger); for (let i = 0; i < 32; i++) merger.connect(new GainNode(context)).connect(context.createDelay(1)).connect(context.destination);", false)]
    [InlineData("", "const merger = context.createChannelMerger(32); const gain = context.createGain(); source.connect(gain); for (let i = 0; i < 32; i++) gain.connect(context.createDelay(1)).connect(context.destination); merger.connect(gain);", false)]
    [InlineData("", "for (let i = 0; i < 32; i++) { const delay = context.createDelay(1); source.connect(delay).connect(context.destination); delay.channelCount = 32; delay.channelCountMode = 'explicit'; }", false)]
    [InlineData(", renderSizeHint: 288000", "new AudioWorkletNode(context, 'p');", false)]
    public async Task Script_BuffersAllocatedByTheRenderingAboveTheMemoryLimitOfTheScript_AreRefused(string options, string script, bool isAllowed)
    {
        using var engine = new JavaScriptScriptEngine(new JavaScriptScriptEngineOptions { MemoryLimit = 64 * 1024 * 1024 });
        var errors = new List<string>();
        var context = _contexts.Create(new BrowsingContextOptions { ScriptEngine = engine, TimeProvider = _clock, UnhandledScriptError = (_, error) => errors.Add(error.Message) });
        var document = context.Navigate("https://example.com/", _ => $$"""
            <script>
              const code = `registerProcessor('p', class extends AudioWorkletProcessor {
                static get parameterDescriptors() { return Array.from({ length: 200 }, (_, i) => ({ name: 'p' + i })); }
                process() { return true; }
              });`;
              const context = new OfflineAudioContext({ numberOfChannels: 1, length: 1152000, sampleRate: 48000 {{options}} });
              const source = context.createBufferSource();
              source.buffer = context.createBuffer(2, 128, 48000);
              source.loop = true;
              source.start();
              (async () => {
                await context.audioWorklet.addModule('data:text/javascript,' + encodeURIComponent(code));
                context.suspend(context.renderQuantumSize / 48000).then(() => {
                  document.title = 'started';
                  setTimeout(() => context.resume(), 100);
                  {{script}}
                  document.title = 'continued';
                });
                await context.startRendering();
                document.title += ',rendered';
              })();
            </script>
            """);
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 500 && !document.Title.EndsWith("rendered", StringComparison.Ordinal); i++)
        {
            using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            await _contexts.EventLoop.RunUntilIdleAsync(cancellation.Token);
            _clock.Advance(TimeSpan.FromSeconds(1));
        }

        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(isAllowed ? "continued,rendered" : "started,rendered", document.Title);
        Assert.Equal(isAllowed ? 0 : 1, errors.Count);
        Assert.True(allocated < 150_000_000, $"{allocated} bytes");
    }

    [Fact]
    public void Script_ManyConnectionsInAGraphWithDelays_DoNotUseTheMemoryLimitOfTheScript()
    {
        // With the 32 channels of the merger, the delay lines would be larger than the limit, but their input is mono: the memory of
        // the graph is not counted again for each connection, which would allocate more than the limit
        using var engine = new JavaScriptScriptEngine(new JavaScriptScriptEngineOptions { MemoryLimit = 64 * 1024 * 1024 });
        var errors = new List<string>();
        var context = _contexts.Create(new BrowsingContextOptions { ScriptEngine = engine, TimeProvider = _clock, UnhandledScriptError = (_, error) => errors.Add(error.Message) });
        var document = context.Navigate("https://example.com/", _ => """
            <script>
              const context = new OfflineAudioContext(1, 128, 48000);
              const source = context.createConstantSource();
              const merger = context.createChannelMerger(32);
              for (let i = 0; i < 100; i++) source.connect(context.createDelay(1)).connect(merger, 0, i % 32);
              for (let i = 0; i < 500; i++) source.connect(context.createGain()).connect(context.destination);
              document.title = 'done';
            </script>
            """);
        Assert.Empty(errors);
        Assert.Equal("done", document.Title);
    }

    [Fact(DisableParallelization = true)]
    public void Script_ManyConnectionsWithALargeRenderQuantum_AreCountedInLinearTime()
    {
        var document = CpuTimeBudget.Run("Connecting the nodes", TimeSpan.FromSeconds(10), () => Load("""
            <script>
              const context = new OfflineAudioContext({ numberOfChannels: 1, length: 256, sampleRate: 8000, renderSizeHint: 129 });
              const source = context.createConstantSource();
              for (let i = 0; i < 50_000; i++) source.connect(context.createGain());
              document.title = 'done';
            </script>
            """));

        Assert.Equal("done", document.Title);
    }

    [Fact]
    public void Script_TheTimersRunDuringALongRendering()
    {
        // The render quanta of a graph of many nodes are slow: the frames of a task are limited by their duration too
        var document = Load("""
            <script>
              const context = new OfflineAudioContext({ numberOfChannels: 1, length: 16000, sampleRate: 48000, renderSizeHint: 1 });
              const source = context.createConstantSource();
              source.start();
              for (let i = 0; i < 400; i++)
                source.connect(context.createGain()).connect(context.destination);

              let tasks = 0;
              const channel = new MessageChannel();
              channel.port1.onmessage = () => { tasks++; channel.port2.postMessage(''); };
              channel.port2.postMessage('');
              context.startRendering().then(buffer => { channel.port1.close(); document.title = `${buffer.getChannelData(0)[15999]} ${tasks > 2}`; });
            </script>
            """);

        Assert.Equal("400 true", document.Title);
    }

    [Fact]
    public void Script_GetChannelDataSharesTheSamplesUntilTheContentIsAcquired()
    {
        var document = Load("""
            <script>
              const context = new OfflineAudioContext(1, 128, 8000);
              const buffer = context.createBuffer(1, 4, 8000);
              const data = buffer.getChannelData(0);
              data[0] = 1;
              const copy = new Float32Array(4);
              buffer.copyFromChannel(copy, 0);
              const source = new AudioBufferSourceNode(context, { buffer });
              source.connect(context.destination);
              source.start();
              data[0] = 2;
              context.startRendering().then(rendered => {
                document.title = [copy[0], buffer.getChannelData(0)[0], buffer.getChannelData(0) === data, rendered.getChannelData(0)[0]].join();
              });
            </script>
            """);

        Assert.Equal("1,1,false,1", document.Title);
    }

    [Fact]
    public void Script_TransferredChannelDataIsNoLongerReadOrWrittenByTheBuffer()
    {
        var document = Load("""
            <script>
              const context = new OfflineAudioContext(1, 128, 8000);
              const buffer = context.createBuffer(1, 4, 8000);
              const data = buffer.getChannelData(0);
              data[0] = 1;
              const moved = new Float32Array(data.buffer.transfer());
              moved[1] = 3;
              buffer.copyToChannel(new Float32Array([5, 6, 7, 8]), 0);
              const copy = new Float32Array([9, 9, 9, 9]);
              buffer.copyFromChannel(copy, 0);
              document.title = [moved.join(' '), copy.join(' '), buffer.getChannelData(0) === data, data.length, buffer.length].join();
            </script>
            """);

        Assert.Equal("1 3 0 0,9 9 9 9,true,0,4", document.Title);
    }

    [Fact]
    public void Script_SuspendAndResume()
    {
        var document = Load("""
            <script>
              const context = new OfflineAudioContext(1, 512, 8000);
              const source = new ConstantSourceNode(context);
              source.connect(context.destination);
              source.start();
              const times = [];
              context.suspend(256 / 8000).then(() => {
                times.push(context.currentTime * 8000, context.state);
                source.offset.value = 2;
                return context.resume();
              });
              context.startRendering().then(buffer => {
                const data = buffer.getChannelData(0);
                document.title = [...times, data[255], data[256]].join();
              });
            </script>
            """);

        Assert.Equal("256,suspended,1,2", document.Title);
    }

    private static AudioBuffer Decode(BaseAudioContext context, byte[] data)
    {
        var task = context.DecodeAudioData(data);
        Assert.True(task.IsCompletedSuccessfully);
        return task.Result;
    }

    private static byte[] CreateWav(int sampleRate, short[][] channels)
    {
        var frames = channels[0].Length;
        var dataLength = frames * channels.Length * 2;
        var bytes = new byte[44 + dataLength];
        var span = bytes.AsSpan();
        "RIFF"u8.CopyTo(span);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(span[4..], 36 + dataLength);
        "WAVEfmt "u8.CopyTo(span[8..]);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(span[16..], 16);
        System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(span[20..], 1);
        System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(span[22..], (short)channels.Length);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(span[24..], sampleRate);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(span[28..], sampleRate * channels.Length * 2);
        System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(span[32..], (short)(channels.Length * 2));
        System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(span[34..], 16);
        "data"u8.CopyTo(span[36..]);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(span[40..], dataLength);
        for (var i = 0; i < frames; i++)
        {
            for (var c = 0; c < channels.Length; c++)
            {
                System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(span[(44 + (((i * channels.Length) + c) * 2))..], channels[c][i]);
            }
        }

        return bytes;
    }

    [Fact]
    public void DecodeAudioData_DecodesAWavFile()
    {
        var context = new OfflineAudioContext(2, 128, 8000);
        var wav = CreateWav(8000, [[0, 16384, -32768, 32767], [100, 200, 300, 400]]);

        var buffer = Decode(context, wav);

        Assert.Equal(2u, buffer.NumberOfChannels);
        Assert.Equal(4u, buffer.Length);
        Assert.Equal(8000f, buffer.SampleRate);
        Assert.Equal([0f, 0.5f, -1f, 32767 / 32768f], buffer.GetChannelData(0).ToArray());
        Assert.Equal(300 / 32768f, buffer.GetChannelData(1)[2]);
    }

    [Fact]
    public void DecodeAudioData_ResamplesToTheSampleRateOfTheContext()
    {
        var context = new OfflineAudioContext(1, 128, 16000);
        var sine = new short[800];
        for (var i = 0; i < sine.Length; i++)
        {
            sine[i] = (short)Math.Round(16384 * Math.Sin(2 * Math.PI * 200 * i / 8000), MidpointRounding.AwayFromZero);
        }

        var buffer = Decode(context, CreateWav(8000, [sine]));

        Assert.Equal(1600u, buffer.Length);
        Assert.Equal(16000f, buffer.SampleRate);
        var samples = buffer.GetChannelData(0);
        for (var i = 200; i < 1400; i++)
        {
            Assert.True(Math.Abs(samples[i] - (0.5 * Math.Sin(2 * Math.PI * 200 * i / 16000))) < 0.01, $"Frame {i}: {samples[i]}");
        }
    }

    [Fact]
    public void DecodeAudioData_DecodesAFlacStream()
    {
        // A 16-bit stereo stream at 8000 Hz with one frame of 4 samples: the left channel is verbatim, the side channel
        // (left - right) is constant
        var writer = new FlacBitWriter();
        void Write(long value, int count) => writer.Write(value, count);
        Write(0x664C6143, 32); // fLaC
        Write(0x80, 8); // The last metadata block, STREAMINFO
        Write(34, 24);
        Write(4, 16);
        Write(4, 16);
        Write(0, 48);
        Write(8000, 20);
        Write(1, 3);
        Write(15, 5);
        Write(4, 36);
        Write(0, 128);

        Write(0xFFF8, 16); // The frame header
        Write(6, 4); // The block size in 8 bits
        Write(0, 4); // The sample rate of STREAMINFO
        Write(8, 4); // Left and side
        Write(4, 3); // 16 bits
        Write(0, 1);
        Write(0, 8); // Frame 0
        Write(3, 8); // Block size - 1
        Write(0, 8); // CRC-8

        Write(0b0_000001_0, 8); // A verbatim subframe
        Write(1000, 16);
        Write(-2000, 16);
        Write(16384, 16);
        Write(-16384, 16);
        Write(0b0_000000_0, 8); // A constant subframe (17 bits for the side channel)
        Write(-100, 17);
        writer.AlignToByte();
        Write(0, 16); // CRC-16

        var buffer = Decode(new OfflineAudioContext(1, 128, 8000), writer.ToArray());

        Assert.Equal(4u, buffer.Length);
        Assert.Equal([1000 / 32768f, -2000 / 32768f, 0.5f, -0.5f], buffer.GetChannelData(0).ToArray());
        Assert.Equal([1100 / 32768f, -1900 / 32768f, 16484 / 32768f, -16284 / 32768f], buffer.GetChannelData(1).ToArray());
    }

    [Fact]
    public void DecodeAudioData_RejectsAFlacFrameWhoseSampleRateIsOutOfRange()
    {
        // The STREAMINFO block gives 44100 Hz, but the frame gives 1 Hz: the audio would be resampled from 1 Hz
        var writer = new FlacBitWriter();
        void Write(long value, int count) => writer.Write(value, count);
        Write(0x664C6143, 32); // fLaC
        Write(0x80, 8); // The last metadata block, STREAMINFO
        Write(34, 24);
        Write(4, 16);
        Write(4, 16);
        Write(0, 48);
        Write(44100, 20);
        Write(0, 3); // 1 channel
        Write(15, 5); // 16 bits
        Write(4, 36);
        Write(0, 128);

        Write(0xFFF8, 16); // The frame header
        Write(6, 4); // The block size in 8 bits
        Write(13, 4); // The sample rate in 16 bits, in Hz
        Write(0, 4); // Mono
        Write(4, 3); // 16 bits
        Write(0, 1);
        Write(0, 8); // Frame 0
        Write(3, 8); // Block size - 1
        Write(1, 16); // 1 Hz
        Write(0, 8); // CRC-8

        Write(0b0_000000_0, 8); // A constant subframe
        Write(1000, 16);
        writer.AlignToByte();
        Write(0, 16); // CRC-16

        var task = new OfflineAudioContext(1, 128, 8000).DecodeAudioData(writer.ToArray());

        Assert.True(task.IsFaulted);
        Assert.Equal("EncodingError", Assert.IsType<DomException>(task.Exception!.InnerException).Name);
    }

    [Fact]
    public void DecodeAudioData_RejectsAFlacStreamWhoseSamplesAreTooLarge()
    {
        // 100M frames of 8 channels: each channel fits in an AudioBuffer, but all the samples take 3.2 GB
        var writer = new FlacBitWriter();
        void Write(long value, int count) => writer.Write(value, count);
        Write(0x664C6143, 32); // fLaC
        Write(0x80, 8); // The last metadata block, STREAMINFO
        Write(34, 24);
        Write(4, 16);
        Write(4, 16);
        Write(0, 48);
        Write(8000, 20);
        Write(7, 3); // 8 channels
        Write(15, 5); // 16 bits
        Write(100_000_000, 36);
        Write(0, 128);

        Write(0xFFF8, 16); // The frame header
        Write(6, 4); // The block size in 8 bits
        Write(0, 4); // The sample rate of STREAMINFO
        Write(7, 4); // 8 independent channels
        Write(4, 3); // 16 bits
        Write(0, 1);
        Write(0, 8); // Frame 0
        Write(3, 8); // Block size - 1
        Write(0, 8); // CRC-8
        for (var c = 0; c < 8; c++)
        {
            Write(0b0_000000_0, 8); // A constant subframe
            Write(1000, 16);
        }

        writer.AlignToByte();
        Write(0, 16); // CRC-16

        var task = new OfflineAudioContext(1, 128, 8000).DecodeAudioData(writer.ToArray());

        Assert.True(task.IsFaulted);
        Assert.Equal("EncodingError", Assert.IsType<DomException>(task.Exception!.InnerException).Name);
    }

    [Fact(DisableParallelization = true)]
    public void DecodeAudioData_CorruptedFlacFrames_AreSkippedAfterTheDataTheyRead()
    {
        // A valid frame, a frame whose header is corrupted, a valid frame, then 10,000 frame headers of 9 bytes whose verbatim
        // subframe of 65,536 samples reaches the end of the data: the search for the next frame starts after the data that a
        // corrupted frame read, so the headers inside that data are not decoded again
        var writer = new FlacBitWriter();
        void Write(long value, int count) => writer.Write(value, count);
        void WriteFrame(int number, int value)
        {
            Write(0xFFF8, 16); // The frame header
            Write(6, 4); // The block size in 8 bits
            Write(0, 4); // The sample rate of STREAMINFO
            Write(0, 4); // Mono
            Write(4, 3); // 16 bits
            Write(0, 1);
            Write(number, 8);
            Write(3, 8); // Block size - 1
            Write(0, 8); // CRC-8
            Write(0b0_000000_0, 8); // A constant subframe
            Write(value, 16);
            writer.AlignToByte();
            Write(0, 16); // CRC-16
        }

        Write(0x664C6143, 32); // fLaC
        Write(0x80, 8); // The last metadata block, STREAMINFO
        Write(34, 24);
        Write(4, 16);
        Write(65535, 16);
        Write(0, 48);
        Write(8000, 20);
        Write(0, 3); // 1 channel
        Write(15, 5); // 16 bits
        Write(0, 36); // The number of samples is unknown
        Write(0, 128);

        WriteFrame(0, 1000);
        Write(0xFFF8, 16);
        Write(0, 4); // A reserved block size
        Write(0, 12);
        WriteFrame(1, 2000);
        for (var i = 0; i < 10_000; i++)
        {
            Write(0xFFF8, 16);
            Write(7, 4); // The block size in 16 bits
            Write(0, 4);
            Write(0, 4);
            Write(4, 3);
            Write(0, 1);
            Write(2, 8);
            Write(65535, 16);
            Write(0, 8);
            Write(0b0_000001_0, 8); // A verbatim subframe
        }

        var data = writer.ToArray();
        var buffer = CpuTimeBudget.Run("Decoding a FLAC stream with many corrupted frames", TimeSpan.FromSeconds(1), () => Decode(new OfflineAudioContext(1, 128, 8000), data));
        Assert.Equal([1000 / 32768f, 1000 / 32768f, 1000 / 32768f, 1000 / 32768f, 2000 / 32768f, 2000 / 32768f, 2000 / 32768f, 2000 / 32768f], buffer.GetChannelData(0).ToArray());
    }

    /// <summary>Writes the bits of a FLAC stream, most significant bit first.</summary>
    private sealed class FlacBitWriter
    {
        private readonly System.Text.StringBuilder _bits = new();

        public void Write(long value, int count)
        {
            for (var i = count - 1; i >= 0; i--)
            {
                _bits.Append(((value >> i) & 1) != 0 ? '1' : '0');
            }
        }

        public void AlignToByte()
        {
            while (_bits.Length % 8 != 0)
            {
                _bits.Append('0');
            }
        }

        public byte[] ToArray()
        {
            var bytes = new byte[_bits.Length / 8];
            for (var i = 0; i < bytes.Length; i++)
            {
                bytes[i] = Convert.ToByte(_bits.ToString(i * 8, 8), 2);
            }

            return bytes;
        }
    }

    [Fact]
    public void Script_DecodeAudioData_DetachesTheBufferAndRejectsTheErrors()
    {
        var document = Load("""
            <script>
              const context = new OfflineAudioContext(1, 128, 8000);
              const results = [];
              const data = new ArrayBuffer(8);
              const promise = context.decodeAudioData(data, null, error => results.push('callback ' + error.name));
              results.push(data.byteLength, data.detached);
              promise.catch(error => {
                results.push(error.name);
                return context.decodeAudioData(data);
              }).catch(error => {
                results.push(error.name);
                document.title = results.join();
              });
            </script>
            """);

        Assert.Equal("0,true,callback EncodingError,EncodingError,DataCloneError", document.Title);
    }

    // createFlac(sampleRate, frameCount): a mono FLAC stream of unknown length, whose frames have 65536 samples of silence in 13 bytes
    private const string CreateFlacScript = """
        <script>
          function createFlac(sampleRate, frameCount) {
            const file = new Uint8Array(42 + frameCount * 13);
            file.set([0x66, 0x4c, 0x61, 0x43, 0x80, 0, 0, 34, 0xff, 0xff, 0xff, 0xff]);
            new DataView(file.buffer).setUint32(18, ((sampleRate << 12) | (15 << 4)) >>> 0);
            for (let i = 0; i < frameCount; i++)
              file.set([0xff, 0xf8, 0x70, 0, 0, 0xff, 0xff, 0, 0, 0x10, 0, 0, 0], 42 + i * 13);
            return file.buffer;
          }
        </script>
        """;

    [Fact]
    public void Script_DecodeAudioData_TheTasksRunDuringTheDecodingOfALongFile()
    {
        var document = Load(CreateFlacScript + """
            <script>
              const context = new OfflineAudioContext(1, 128, 3000);
              const results = [];
              let tasks = 0;
              const channel = new MessageChannel();
              channel.port1.onmessage = () => { tasks++; channel.port2.postMessage(''); };
              channel.port2.postMessage('');
              const long = context.decodeAudioData(createFlac(768000, 256)).then(buffer => results.push('long', buffer.length, tasks > 2));
              const short = context.decodeAudioData(createFlac(3000, 1)).then(buffer => results.push('short', buffer.length));
              Promise.all([long, short]).then(() => { channel.port1.close(); document.title = results.join(); });
            </script>
            """);

        Assert.Equal("long,65536,true,short,65536", document.Title);
    }

    [Fact]
    public void Script_DecodeAudioData_AFileLargerThanTheLimitIsRejected()
    {
        var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = _engine,
            TimeProvider = _clock,
            MaxDecodedAudioSize = 1024 * 1024,
            UnhandledScriptError = (_, error) => _errors.Add(error),
        });

        var before = GC.GetAllocatedBytesForCurrentThread();
        var document = context.Navigate("https://example.com/", _ => CreateFlacScript + """
            <script>
              const results = [];
              const decode = (frameCount, sourceRate, targetRate) => new OfflineAudioContext(1, 128, targetRate).decodeAudioData(createFlac(sourceRate, frameCount))
                .then(buffer => results.push(buffer.length), error => results.push(error.name));
              (async () => {
                await decode(4, 8000, 8000);
                await decode(5, 8000, 8000);
                await decode(1000, 8000, 8000);
                await decode(1, 8000, 40000);
                document.title = results.join();
              })();
            </script>
            """);
        _contexts.EventLoop.RunUntilIdle();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal("262144,EncodingError,EncodingError,EncodingError", document.Title);
        Assert.True(allocated < 32_000_000, $"{allocated} bytes");
        Assert.Throws<ArgumentOutOfRangeException>(() => new BrowsingContextOptions { MaxDecodedAudioSize = 0 });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Script_DecodeAudioData_TheCodecIsDisposedOnce(bool destroysTheDocument)
    {
        var codecs = new SlowAudioCodecs();
        var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = _engine,
            TimeProvider = _clock,
            MediaCodecs = codecs,
            BackForwardCacheSize = 0,
            UnhandledScriptError = (_, error) => _errors.Add(error),
        });

        var file = Convert.ToBase64String(File.ReadAllBytes(MediaContainers.MediaDemuxerTests.FixturePath("opus.ogg")));
        var document = context.Navigate("https://example.com/", _ => $$"""
            <script>
              new OfflineAudioContext(2, 128, 48000).decodeAudioData(Uint8Array.fromBase64('{{file}}').buffer).then(() => document.title = 'decoded');
            </script>
            """);
        while (codecs.DecodedPackets == 0)
        {
            Assert.True(_contexts.EventLoop.RunTask());
        }

        Assert.Equal(1, codecs.DecodedPackets);
        Assert.Equal(0, codecs.DisposeCount);
        if (destroysTheDocument)
        {
            context.Navigate("https://example.com/other", _ => "");
        }

        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal(1, codecs.DisposeCount);
        Assert.Equal(destroysTheDocument, codecs.DecodedPackets == 1);
        Assert.Equal(destroysTheDocument ? "" : "decoded", document.Title);
        Assert.Empty(_errors.Select(error => error.Message));
    }

    /// <summary>Codecs whose decoder takes more time for the first packet than a task of the decoding.</summary>
    private sealed class SlowAudioCodecs : Media.MediaCodecBackend
    {
        public int DecodedPackets { get; private set; }

        public int DisposeCount { get; private set; }

        public override bool IsConfigSupported(WebCodecs.AudioDecoderConfig config) => true;

        public override Media.MediaAudioDecoder CreateAudioDecoder(WebCodecs.AudioDecoderConfig config) => new Decoder(this);

        private sealed class Decoder(SlowAudioCodecs codecs) : Media.MediaAudioDecoder
        {
            public override IReadOnlyList<WebCodecs.AudioData> Decode(WebCodecs.EncodedAudioChunk chunk)
            {
                if (codecs.DecodedPackets == 0)
                {
                    Thread.Sleep(100);
                }

                codecs.DecodedPackets++;
                return [new WebCodecs.AudioData(new WebCodecs.AudioDataInit
                {
                    Format = WebCodecs.AudioSampleFormat.F32,
                    SampleRate = 48000,
                    NumberOfChannels = 2,
                    NumberOfFrames = 960,
                    Timestamp = chunk.Timestamp,
                    Data = new byte[960 * 2 * sizeof(float)],
                })];
            }

            protected override void Dispose(bool disposing)
            {
                codecs.DisposeCount++;
                base.Dispose(disposing);
            }
        }
    }

    private string Evaluate(Document document, string code) => TestScriptEngines.Evaluate(_engine, document.DefaultView!, code) ?? "";

    /// <summary>Advances the clock by steps of 5 ms, running the tasks that are due.</summary>
    private void Advance(TimeSpan duration)
    {
        for (var elapsed = TimeSpan.Zero; elapsed < duration; elapsed += TimeSpan.FromMilliseconds(5))
        {
            _clock.Advance(TimeSpan.FromMilliseconds(5));
            _contexts.EventLoop.RunUntilIdle();
        }
    }

    [Fact]
    public void Script_AudioContext_RendersAtThePaceOfTheClock()
    {
        var document = Load("""
            <script>
              var context = new AudioContext({ sampleRate: 8000 });
              var log = [context.state, context.baseLatency];
              context.onstatechange = () => log.push(context.state);
              var processed = 0;
              const processor = context.createScriptProcessor(256, 1, 1);
              processor.onaudioprocess = () => processed++;
              processor.connect(context.destination);
            </script>
            """);

        Advance(TimeSpan.FromMilliseconds(500));
        Assert.Equal("suspended,0.032,running", Evaluate(document, "log.join()"));
        var time = double.Parse(Evaluate(document, "context.currentTime"), System.Globalization.CultureInfo.InvariantCulture);
        Assert.InRange(time, 0.5 - (128 / 8000.0), 0.5);
        Assert.InRange(int.Parse(Evaluate(document, "processed"), System.Globalization.CultureInfo.InvariantCulture), 10, 16);
        Assert.Equal("true", Evaluate(document, "context.getOutputTimestamp().contextTime === context.currentTime && context.getOutputTimestamp().performanceTime > 0"));

        Evaluate(document, "context.suspend().then(() => log.push('suspended ' + context.state))");
        Advance(TimeSpan.FromMilliseconds(500));
        Assert.Equal(time, double.Parse(Evaluate(document, "context.currentTime"), System.Globalization.CultureInfo.InvariantCulture), 3);
        Evaluate(document, "context.resume().then(() => context.close()).then(() => context.close()).catch(e => log.push(e.name))");
        Advance(TimeSpan.FromMilliseconds(100));

        Assert.Equal("suspended,0.032,running,suspended suspended,suspended,running,InvalidStateError,closed", Evaluate(document, "log.join()"));
        Assert.Equal("closed", Evaluate(document, "context.state"));
    }

    [Fact]
    public void Script_AudioContext_OptionsAndSinks()
    {
        var document = Load("""
            <script>
              var log = [];
              const latencies = ['interactive', 'balanced', 'playback', 1e-6, 100].map(latencyHint => new AudioContext({ latencyHint, sampleRate: 12800 }).baseLatency);
              log.push(latencies.join(' '));
              try { new AudioContext({ sampleRate: 2999 }); } catch (e) { log.push(e.name); }
              const none = new AudioContext({ sinkId: { type: 'none' } });
              log.push(typeof none.sinkId, none.sinkId.type, none.sinkId === none.sinkId);
              const invalid = new AudioContext({ sinkId: 'unknown' });
              invalid.onerror = () => log.push('error ' + JSON.stringify(invalid.sinkId));
              invalid.setSinkId('unknown').catch(e => log.push(e.name));
              none.onsinkchange = () => log.push('sinkchange');
              none.setSinkId('').then(() => log.push(JSON.stringify(none.sinkId)));
              log.push(JSON.stringify(none.playbackStats));
            </script>
            """);

        Advance(TimeSpan.FromMilliseconds(20));

        Assert.Equal(
            "0.02 0.08 0.32 0.02 0.32,NotSupportedError,object,none,true,{\"underrunDuration\":0,\"underrunEvents\":0,\"totalDuration\":0,\"averageLatency\":0,\"minimumLatency\":0,\"maximumLatency\":0},NotFoundError,error \"\",\"\",sinkchange",
            Evaluate(document, "log.join()"));
    }

    [Fact]
    public void Script_AudioContext_SetSinkIdOfAClosedContext()
    {
        var document = Load("""
            <script>
              var log = [];
              const closed = new AudioContext();
              closed.close().then(() => closed.setSinkId('unknown')).catch(e => log.push(e.name));

              // The pending change is rejected when the context is closed
              const closing = new AudioContext();
              closing.setSinkId({ type: 'none' }).then(() => log.push('changed'), e => log.push('pending ' + e.name));
              closing.close();
            </script>
            """);

        Advance(TimeSpan.FromMilliseconds(100));

        Assert.Equal(["InvalidStateError", "pending InvalidStateError"], Evaluate(document, "log.join()").Split(',').Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Script_AudioContext_SetSinkIdOfARunningContext()
    {
        var document = Load("""
            <script>
              var log = [];
              const context = new AudioContext();
              context.onstatechange = () => log.push(context.state);
              context.onsinkchange = () => log.push('sinkchange ' + context.sinkId.type);
              context.resume().then(() => context.setSinkId({ type: 'none' })).then(() => log.push('resolved'));
            </script>
            """);

        Advance(TimeSpan.FromMilliseconds(100));

        Assert.Equal("running,suspended,resolved,sinkchange none,running", Evaluate(document, "log.join()"));
    }

    [Fact]
    public void Script_AudioContext_ASuspendedContextDoesNotBufferTheStreams()
    {
        var document = Load("""
            <script>
              var last = 0;
              const producer = new AudioContext({ sampleRate: 8000 });
              const source = new ConstantSourceNode(producer, { offset: 0 });
              const destination = new MediaStreamAudioDestinationNode(producer, { channelCount: 1 });
              source.connect(destination);
              source.start();

              const consumer = new AudioContext({ sampleRate: 8000 });
              const input = consumer.createMediaStreamSource(destination.stream);
              const processor = consumer.createScriptProcessor(256, 1, 1);
              processor.onaudioprocess = e => { last = e.inputBuffer.getChannelData(0)[0]; };
              input.connect(processor).connect(consumer.destination);
            </script>
            """);
        Advance(TimeSpan.FromMilliseconds(300));
        Evaluate(document, "consumer.suspend()");
        Advance(TimeSpan.FromMilliseconds(500));
        Evaluate(document, "source.offset.value = 0.5");
        Advance(TimeSpan.FromMilliseconds(500));

        // The value set while the context was suspended is heard as soon as the context resumes
        Evaluate(document, "consumer.resume()");
        Advance(TimeSpan.FromMilliseconds(150));
        Assert.Equal("0.5", Evaluate(document, "last"));
    }

    [Fact]
    public void AudioVectors_MatchTheScalarOperations()
    {
        for (var length = 0; length <= 40; length++)
        {
            var x = new float[length];
            var y = new float[length];
            var addend = new float[length];
            for (var i = 0; i < length; i++)
            {
                x[i] = MathF.Sin((i * 1.7f) + length);
                y[i] = MathF.Cos((i * 0.9f) - length);
                addend[i] = MathF.Sin(i * 3.1f) / 3;
            }

            var destination = new float[length + 1];
            destination[length] = 42;
            AudioVectors.Multiply(x, 0.3f, destination);
            for (var i = 0; i < length; i++)
            {
                Assert.Equal(x[i] * 0.3f, destination[i]);
            }

            Assert.Equal(42f, destination[length]);

            AudioVectors.Multiply(x, y, destination);
            for (var i = 0; i < length; i++)
            {
                Assert.Equal(x[i] * y[i], destination[i]);
            }

            // In place, as the mixing of the buses does
            var sum = addend.ToArray();
            AudioVectors.Add(sum, x, sum);
            for (var i = 0; i < length; i++)
            {
                Assert.Equal(addend[i] + x[i], sum[i]);
            }

            var scaled = addend.ToArray();
            AudioVectors.MultiplyAdd(x, 0.7f, scaled, scaled);
            for (var i = 0; i < length; i++)
            {
                Assert.Equal((x[i] * 0.7f) + addend[i], scaled[i]);
            }

            var dx = x.Select(value => (double)value).ToArray();
            var dy = y.Select(value => (double)value).ToArray();
            var expected = 0.0;
            for (var i = 0; i < length; i++)
            {
                expected += dx[i] * dy[i];
            }

            Assert.True(Math.Abs(expected - AudioVectors.Dot(dx, dy)) <= 1e-12, $"length {length}");
        }
    }

    [Fact]
    public void AudioVectors_ClampMatchesTheScalarComparisons()
    {
        float[] samples = [float.NaN, -0f, 0f, -1f, 1f, 0.5f, -0.5f, 2f, -2f, float.PositiveInfinity, float.NegativeInfinity, float.Epsilon, -float.Epsilon, 1.0000001f, -1.0000001f, 0.25f, float.MaxValue, float.MinValue];
        foreach (var (min, max) in new[] { (-1f, 1f), (0f, 1f), (float.MinValue, float.MaxValue), (0f, 0f) })
        {
            for (var length = 0; length <= 40; length++)
            {
                for (var offset = 0; offset < 3; offset++)
                {
                    var values = Enumerable.Range(0, length).Select(i => samples[(i * 7 + offset) % samples.Length]).ToArray();
                    var expected = values.Select(value => float.IsNaN(value) ? 0.75f : value < min ? min : value > max ? max : value).ToArray();
                    AudioVectors.Clamp(values, min, max, 0.75f);
                    Assert.Equal(expected.Select(BitConverter.SingleToInt32Bits), values.Select(BitConverter.SingleToInt32Bits));
                }
            }
        }
    }

    [Fact]
    public async Task AudioParam_LinearRampValues()
    {
        // The value of a ramp is computed in single precision, from the value of the previous event
        foreach (var setTarget in new[] { false, true })
        {
            const float SampleRate = 8000;
            var context = new OfflineAudioContext(1, 4000, SampleRate);
            var source = new ConstantSourceNode(context);
            if (setTarget)
            {
                source.Offset.SetTargetAtTime(0.3f, 0, 0.01f);
            }
            else
            {
                source.Offset.SetValueAtTime(0.3f, 0);
            }

            source.Offset.LinearRampToValueAtTime(-0.7f, 0.4);
            source.Connect(context.Destination);
            source.Start();
            var data = (await context.StartRendering()).GetChannelData(0);

            // The ramp starts from the value at the time of the previous event: the default value before a target
            var start = setTarget ? 1f : 0.3f;
            for (var i = 0; i < data.Length; i++)
            {
                var t = i / (double)SampleRate;
                var expected = t >= 0.4 ? -0.7f : start + (float)((float)(-0.7f - start) * ((t - 0) / (0.4 - 0)));
                Assert.Equal(BitConverter.SingleToInt32Bits(expected), BitConverter.SingleToInt32Bits(data[i]));
            }
        }
    }

    [Fact]
    public async Task AudioBufferSourceNode_PlaysTheFramesOfTheBuffer()
    {
        // At the sample rate of the context, the frames of the buffer are played from the offset, until the end of the duration
        // (the times are whole frames)
        const float SampleRate = 8192;
        var buffer = new AudioBuffer(new AudioBufferOptions { NumberOfChannels = 3, Length = 1000, SampleRate = SampleRate });
        for (var c = 0; c < 3; c++)
        {
            var samples = buffer.GetChannelData(c);
            for (var i = 0; i < samples.Length; i++)
            {
                samples[i] = MathF.Sin((i * 0.37f) + c);
            }
        }

        var context = new OfflineAudioContext(3, 2000, SampleRate);
        var source = new AudioBufferSourceNode(context, new AudioBufferSourceOptions { Buffer = buffer });
        source.Connect(context.Destination);
        source.Start(when: 200 / SampleRate, offset: 30 / SampleRate, duration: 555 / SampleRate);
        var rendered = await context.StartRendering();
        for (var c = 0; c < 3; c++)
        {
            var expected = new float[2000];
            buffer.GetChannelData(c).Slice(30, 555).CopyTo(expected.AsSpan(200));
            Assert.Equal(expected, rendered.GetChannelData(c).ToArray());
        }
    }

    [Fact]
    public void Script_TheSourcesThatEndedAreNoLongerRendered()
    {
        var document = Load("""
            <script>
              const context = new OfflineAudioContext(1, 128 * 100, 8000);
              const master = context.createGain();
              master.connect(context.destination);
              let ended = 0;
              for (let i = 0; i < 500; i++) {
                const source = context.createConstantSource();
                const gain = context.createGain();
                source.connect(gain).connect(master);
                source.onended = () => ended++;
                source.start(i % 50 * 128 / 8000);
                source.stop((i % 50 + 1) * 128 / 8000);
              }
              context.startRendering().then(buffer => setTimeout(() => {
                const data = buffer.getChannelData(0);
                document.title = [ended, data[0], data[50 * 128 - 1], data[50 * 128]].join();
              }));
              window.context = context;
            </script>
            """);

        Assert.Equal("500,10,10,0", document.Title);
    }

    [Fact]
    public void Sources_AreReleasedOnceTheyEnded()
    {
        var context = new OfflineAudioContext(1, 128, 8000);
        var master = new GainNode(context);
        master.Connect(context.Destination);
        var sources = PlaySources(context, master, count: 1000);
        Assert.Equal(2002, context.RenderedNodeCount);
        for (var i = 0; i < 200; i++)
        {
            context.RenderQuantum();
        }

        Assert.Equal(1, context.RenderedNodeCount);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.True(sources.Count(source => source.IsAlive) < 100);

        // The nodes are rendered again when a source is connected to them
        var newSource = new ConstantSourceNode(context);
        newSource.Connect(master);
        newSource.Start();
        Assert.Equal(1f, context.RenderQuantum().GetChannelSpan(0)[^1]);
        Assert.Equal(3, context.RenderedNodeCount);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static List<WeakReference> PlaySources(BaseAudioContext context, AudioNode destination, int count)
    {
        var result = new List<WeakReference>();
        for (var i = 0; i < count; i++)
        {
            var source = new ConstantSourceNode(context);
            var gain = new GainNode(context);
            source.Connect(gain);
            gain.Connect(destination);
            source.Start();
            source.Stop(0.01);
            result.Add(new WeakReference(source));
        }

        return result;
    }

    [Fact]
    public void Sources_TheConnectionsCanChangeAfterTheEnd()
    {
        var context = new OfflineAudioContext(1, 128, 8000);
        var source = new ConstantSourceNode(context);
        var gain = new GainNode(context);
        source.Connect(gain);
        source.Connect(gain.Gain);
        gain.Connect(context.Destination);
        source.Start();
        source.Stop(0.01);
        for (var i = 0; i < 200; i++)
        {
            context.RenderQuantum();
        }

        Assert.True(source.IsSuspended);
        Assert.True(gain.IsSuspended);

        // The value of a parameter of a node that is not rendered is updated
        gain.Gain.SetValueAtTime(3, context.CurrentTime);
        context.RenderQuantum();
        Assert.Equal(3f, gain.Gain.Value);

        for (var i = 0; i < 200; i++)
        {
            context.RenderQuantum();
        }

        Assert.True(gain.IsSuspended);
        source.Disconnect(gain.Gain);
        source.Disconnect(gain);
        Assert.Throws<DomException>(() => source.Disconnect(gain));
        var newSource = new ConstantSourceNode(context);
        newSource.Connect(gain);
        newSource.Start();
        Assert.Equal(3f, context.RenderQuantum().GetChannelSpan(0)[^1]);
    }

    [Fact]
    public void Nodes_RenderedAgainInAnotherOrder_KeepTheOrderOfTheSum()
    {
        var context = new OfflineAudioContext(1, 128, 8000);
        var gains = new List<GainNode>();
        foreach (var value in new[] { 1e8f, -1e8f, 1f })
        {
            var gain = new GainNode(context);
            gain.Gain.Value = value;
            gain.Connect(context.Destination);
            gains.Add(gain);
        }

        for (var i = 0; i < 200; i++)
        {
            context.RenderQuantum();
        }

        Assert.All(gains, gain => Assert.True(gain.IsSuspended));

        // With another order, the last term is lost: (1 - 1e8) + 1e8 = 0
        var source = new ConstantSourceNode(context);
        source.Connect(gains[2]);
        source.Connect(gains[1]);
        source.Connect(gains[0]);
        source.Start();
        Assert.Equal(1f, context.RenderQuantum().GetChannelSpan(0)[^1]);
    }

    [Fact(DisableParallelization = true)]
    public void Nodes_ManySuspendedNodes_AreRenderedAgainInNearLinearTime()
    {
        // The render quanta of 1 frame make the nodes small
        const int Fanout = 500;
        var context = new OfflineAudioContext(new OfflineAudioContextOptions { Length = 1, SampleRate = 8000, RenderSizeHint = 1u });
        var root = new GainNode(context);
        for (var i = 0; i < Fanout; i++)
        {
            var child = new GainNode(context);
            root.Connect(child);
            for (var j = 0; j < Fanout; j++)
            {
                child.Connect(new GainNode(context));
            }
        }

        for (var i = 0; i < 200 && !root.IsSuspended; i++)
        {
            context.RenderQuantum();
        }

        Assert.True(root.IsSuspended);
        CpuTimeBudget.Run("Rendering the nodes again", TimeSpan.FromSeconds(10), () =>
        {
            root.Gain.SetValueAtTime(1, 0);
            Assert.Equal(1 + 1 + Fanout + (Fanout * Fanout), context.RenderedNodeCount);
            context.RenderQuantum();
            return true;
        });
    }

    [Fact(DisableParallelization = true)]
    public void ConnectionList_ManyConnectionsRestoredInAnyOrder_AreSortedInNearLinearTime()
    {
        const int Count = 500_000;
        var orders = CpuTimeBudget.Run("Restoring the connections", TimeSpan.FromSeconds(10), () =>
        {
            var list = new AudioConnectionList();
            for (var i = 0; i < Count; i++)
            {
                list.Add(new AudioConnection(null!, 0, Order: (Count - 1 - i) ^ 1));
            }

            return list.Active.Select(connection => (int)connection.Order).ToArray();
        });

        Assert.Equal(Enumerable.Range(0, Count).ToArray(), orders);
    }

    [Fact]
    public void AudioParam_ThePastEventsAreRemoved()
    {
        // The parameter whose events are all scheduled before the rendering keeps them all: it is the reference
        const int Quanta = 2000;
        const float SampleRate = 8000;
        var context = new OfflineAudioContext(1, 128, SampleRate);
        var actual = CreateSource(context);
        var expectedContext = new OfflineAudioContext(1, 128, SampleRate);
        var expected = CreateSource(expectedContext);
        for (var i = 0; i < Quanta; i++)
        {
            Schedule(expected.Offset, i);
        }

        var maxCount = 0;
        for (var i = 0; i < Quanta; i++)
        {
            Schedule(actual.Offset, i);
            maxCount = Math.Max(maxCount, actual.Offset.EventCount);
            Assert.Equal(expectedContext.RenderQuantum().GetChannelSpan(0).ToArray(), context.RenderQuantum().GetChannelSpan(0).ToArray());
            Assert.Equal(expected.Offset.Value, actual.Offset.Value);
        }

        Assert.True(expected.Offset.EventCount > Quanta);
        Assert.True(maxCount < 30);

        static ConstantSourceNode CreateSource(BaseAudioContext context)
        {
            var source = new ConstantSourceNode(context);
            source.Connect(context.Destination);
            source.Start();
            return source;
        }

        // The events of a render quantum are after its end, so that both parameters have the same events when it is rendered
        static void Schedule(AudioParam parameter, int index)
        {
            var start = (index + 1) * 128 / (double)SampleRate;
            var value = 1 + (index % 7);
            switch (index % 11)
            {
                case 0 or 4 or 7:
                    parameter.SetValueAtTime(value, start);
                    break;
                case 1:
                    parameter.LinearRampToValueAtTime(value, start + 0.0011);
                    break;
                case 2 or 8:
                    parameter.SetTargetAtTime(value, start + 0.0003, 0.01f);
                    break;
                case 5:
                    parameter.ExponentialRampToValueAtTime(value, start + 0.0101);
                    break;
                case 9:
                    parameter.SetValueCurveAtTime([value, 3, 1, 2], start, 0.0151);
                    break;
            }

            if (index % 3 == 0)
            {
                parameter.SetValueAtTime(value, start + 0.0159);
            }
        }
    }

    [Fact]
    public void AudioParam_SettingTheValueManyTimesKeepsTheLastOne()
    {
        var context = new OfflineAudioContext(1, 128, 8000);
        var source = new ConstantSourceNode(context);
        source.Connect(context.Destination);
        source.Start();
        for (var i = 0; i < 1000; i++)
        {
            source.Offset.Value = i;
        }

        Assert.Equal(1, source.Offset.EventCount);

        // The ramp starts from the last value
        source.Offset.LinearRampToValueAtTime(0, 64 / 8000d);
        var data = context.RenderQuantum().GetChannelSpan(0);
        Assert.Equal(999f, data[0]);
        Assert.Equal(499.5f, data[32]);
        Assert.Equal(0f, data[64]);
    }
}
