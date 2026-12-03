using System.Numerics;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.WebAudio.Rendering;

namespace Meziantou.Framework.WebPlatform.WebAudio;

/// <summary>The options of a <see cref="ConvolverNode"/> (https://webaudio.github.io/web-audio-api/#ConvolverOptions).</summary>
/// <seealso href="https://webaudio.github.io/web-audio-api/#ConvolverOptions"/>
[IdlInterface("ConvolverOptions", "https://webaudio.github.io/web-audio-api/#ConvolverOptions")]
public sealed class ConvolverOptions : AudioNodeOptions
{
    /// <summary>Gets the impulse response.</summary>
    /// <seealso href="https://webaudio.github.io/web-audio-api/#dom-convolveroptions-buffer"/>
    [IdlMember("buffer", "https://webaudio.github.io/web-audio-api/#dom-convolveroptions-buffer")]
    public AudioBuffer? Buffer { get; init; }

    /// <summary>Gets a value indicating whether the impulse response is not normalized.</summary>
    /// <seealso href="https://webaudio.github.io/web-audio-api/#dom-convolveroptions-disablenormalization"/>
    [IdlMember("disableNormalization", "https://webaudio.github.io/web-audio-api/#dom-convolveroptions-disablenormalization")]
    public bool DisableNormalization { get; init; }
}

/// <summary>A node that convolves its input with an impulse response (https://webaudio.github.io/web-audio-api/#ConvolverNode).</summary>
/// <seealso href="https://webaudio.github.io/web-audio-api/#ConvolverNode"/>
[IdlInterface("ConvolverNode", "https://webaudio.github.io/web-audio-api/#ConvolverNode")]
public sealed class ConvolverNode : AudioNode
{
    /// <summary>The length of the impulse responses convolved directly (in the time domain).</summary>
    private const int MaxDirectLength = 64;

    private AudioBuffer? _buffer;
    private Convolver[] _convolvers = [];
    private int _responseChannels;
    private long _responseLength;
    private long _stereoUntilFrame = long.MinValue;
    private float[] _discardedOutput = [];

    /// <summary>Creates a convolver.</summary>
    /// <seealso href="https://webaudio.github.io/web-audio-api/#dom-convolvernode-convolvernode"/>
    [IdlMember("constructor", "https://webaudio.github.io/web-audio-api/#dom-convolvernode-convolvernode")]
    public ConvolverNode(BaseAudioContext context, ConvolverOptions? options = null)
        : base(context, numberOfInputs: 1, numberOfOutputs: 1, channelCount: 2, ChannelCountMode.ClampedMax, ChannelInterpretation.Speakers)
    {
        Normalize = !(options?.DisableNormalization ?? false);
        if (options?.Buffer is { } buffer)
        {
            Buffer = buffer;
        }

        ApplyOptions(options);
    }

    /// <summary>Gets or sets the impulse response (its content is acquired when it is set).</summary>
    /// <exception cref="DomException">The buffer does not have 1, 2 or 4 channels, or its sample rate is not the one of the context (a <c>NotSupportedError</c>).</exception>
    /// <seealso href="https://webaudio.github.io/web-audio-api/#dom-convolvernode-buffer"/>
    [IdlMember("buffer", "https://webaudio.github.io/web-audio-api/#dom-convolvernode-buffer")]
    public AudioBuffer? Buffer
    {
        get => _buffer;
        set
        {
            if (value is null)
            {
                _buffer = null;
                _convolvers = [];
                _responseChannels = 0;
                _responseLength = 0;
                return;
            }

            if (value.NumberOfChannels is not (1 or 2 or 4))
                throw new DomException($"The impulse response must have 1, 2 or 4 channels, not {value.NumberOfChannels}", "NotSupportedError");

            if (value.SampleRate != Context.SampleRate)
                throw new DomException($"The sample rate of the impulse response ({value.SampleRate}) is not the sample rate of the context ({Context.SampleRate})", "NotSupportedError");

            var content = value.AcquireContent();
            var scale = Normalize ? CalculateNormalizationScale(content, value.SampleRate) : 1;
            var quantum = Context.RenderQuantumSizeInternal;
            var convolvers = new Convolver[content.Length];
            for (var i = 0; i < content.Length; i++)
            {
                convolvers[i] = new Convolver(content[i], scale, quantum);
            }

            _buffer = value;
            _convolvers = convolvers;
            _responseChannels = content.Length;
            _responseLength = value.Length;
        }
    }

    /// <summary>Gets or sets a value indicating whether the impulse response is normalized when <see cref="Buffer"/> is set.</summary>
    /// <seealso href="https://webaudio.github.io/web-audio-api/#dom-convolvernode-normalize"/>
    [IdlMember("normalize", "https://webaudio.github.io/web-audio-api/#dom-convolvernode-normalize")]
    public bool Normalize { get; set; }

    private protected override long TailFrames => _responseLength;

    private protected override void ValidateChannelCount(uint value)
    {
        if (value > 2)
            throw new DomException($"The channel count of a convolver cannot be greater than 2 ({value})", "NotSupportedError");

        base.ValidateChannelCount(value);
    }

    private protected override void ValidateChannelCountMode(ChannelCountMode value)
    {
        if (value == ChannelCountMode.Max)
            throw new DomException("The channel count mode of a convolver cannot be 'max'", "NotSupportedError");
    }

    private protected override void OnBecameInactive()
    {
        foreach (var convolver in _convolvers)
        {
            convolver.Reset();
        }
    }

    /// <summary>https://webaudio.github.io/web-audio-api/#dom-convolvernode-normalize: the scaled RMS-power normalization.</summary>
    private static double CalculateNormalizationScale(float[][] channels, float sampleRate)
    {
        const double GainCalibration = 0.00125;
        const double GainCalibrationSampleRate = 44100;
        const double MinPower = 0.000125;
        var power = 0.0;
        foreach (var channel in channels)
        {
            var channelPower = 0.0;
            foreach (var sample in channel)
            {
                channelPower += (double)sample * sample;
            }

            power += channelPower;
        }

        power = Math.Sqrt(power / (channels.Length * (double)channels[0].Length));
        if (!double.IsFinite(power) || power < MinPower)
        {
            power = MinPower;
        }

        var scale = 1 / power * GainCalibration * GainCalibrationSampleRate / sampleRate;
        if (channels.Length == 4)
        {
            scale *= 0.5;
        }

        return scale;
    }

    private protected override void Process(long startFrame, int length)
    {
        var input = GetInputBus(0);
        var output = GetOutputBus(0);
        if (_convolvers.Length == 0)
        {
            output.Zero(1);
            return;
        }

        if (_discardedOutput.Length < length)
        {
            _discardedOutput = new float[length];
        }

        var inputChannels = Math.Min(input.NumberOfChannels, 2);
        var stereoInput = inputChannels == 2;
        var left = input.IsSilent ? default : input.GetChannelSpan(0);
        var right = input.IsSilent ? default : (stereoInput ? input.GetChannelSpan(1) : left);

        // https://webaudio.github.io/web-audio-api/#Convolution-channel-configurations
        if (_responseChannels == 1)
        {
            // A mono response: each channel of the input is convolved with it. The convolution is linear when the input
            // changes from mono to stereo and back: the right channel is fed with the up-mixed mono input, and the output
            // stays stereo while the tail of a stereo input rings
            EnsureConvolvers(2);
            if (stereoInput)
            {
                _stereoUntilFrame = startFrame + length + _responseLength;
            }

            var stereoOutput = startFrame < _stereoUntilFrame;
            var rightInput = stereoInput || ChannelInterpretation == ChannelInterpretation.Speakers ? right : default;
            output.SetNumberOfChannels(stereoOutput ? 2 : 1);
            _convolvers[0].Process(left, output.GetChannelSpan(0), accumulate: false);
            if (stereoOutput)
            {
                _convolvers[1].Process(rightInput, output.GetChannelSpan(1), accumulate: false);
            }
            else
            {
                _convolvers[1].Process(rightInput, _discardedOutput.AsSpan(0, length), accumulate: false);
            }

            output.MarkNonSilent();
            return;
        }

        output.SetNumberOfChannels(2);
        var outLeft = output.GetChannelSpan(0);
        var outRight = output.GetChannelSpan(1);
        if (_responseChannels == 2)
        {
            _convolvers[0].Process(left, outLeft, accumulate: false);
            _convolvers[1].Process(right, outRight, accumulate: false);
        }
        else
        {
            // True stereo: the channels of the response are L->L, L->R, R->L and R->R
            _convolvers[0].Process(left, outLeft, accumulate: false);
            _convolvers[2].Process(right, outLeft, accumulate: true);
            _convolvers[1].Process(left, outRight, accumulate: false);
            _convolvers[3].Process(right, outRight, accumulate: true);
        }

        output.MarkNonSilent();
    }

    /// <summary>A mono response with a stereo input needs one convolver (one input history) per input channel.</summary>
    private void EnsureConvolvers(int count)
    {
        if (_convolvers.Length < count)
        {
            var convolvers = new Convolver[count];
            for (var i = 0; i < count; i++)
            {
                convolvers[i] = i < _convolvers.Length ? _convolvers[i] : _convolvers[0].CloneResponse();
            }

            _convolvers = convolvers;
        }
    }

    /// <summary>
    /// The convolution of a channel with a response: in the time domain for a short response, else with a uniformly
    /// partitioned overlap-save convolution (the partitions have the size of a render quantum).
    /// </summary>
    private sealed class Convolver
    {
        private readonly float[] _response;
        private readonly double _scale;
        private readonly int _blockSize;

        // Direct convolution: the response in reverse order, and the last input samples, each stored twice (at its
        // position and one response length later) so that the window of the last samples is contiguous
        private readonly double[]? _reversedResponse;
        private readonly double[]? _history;
        private int _historyPosition;

        // Partitioned convolution: the spectra of the partitions of the response (shared by the clones), and the spectra of
        // the last input windows. The bins are stored by chunks of _chunkSize bins: for each chunk, the real parts then the
        // imaginary parts of the bins of the chunk, for each partition (or input window) in turn. So, the multiply-accumulate
        // of a chunk reads contiguous memory, and keeps its sums in registers.
        private readonly int _fftSize;
        private readonly int _partitions;
        private readonly int _chunkSize;
        private readonly double[]? _responseSpectra;
        private readonly double[]? _inputSpectra;
        private readonly double[]? _window;
        private readonly double[]? _real;
        private readonly double[]? _imaginary;
        private readonly double[]? _blockMaxima;
        private readonly double _responseSum;
        private int _inputPosition;
        private long _blockCount;

        public Convolver(float[] response, double scale, int blockSize)
        {
            _response = response;
            _scale = scale;
            _blockSize = blockSize;
            if (response.Length <= MaxDirectLength)
            {
                _reversedResponse = new double[response.Length];
                for (var i = 0; i < response.Length; i++)
                {
                    _reversedResponse[i] = response[response.Length - 1 - i];
                }

                _history = new double[2 * response.Length];
                return;
            }

            _fftSize = (int)BitOperations.RoundUpToPowerOf2((uint)(2 * blockSize));
            _partitions = (response.Length + blockSize - 1) / blockSize;
            _chunkSize = Math.Min(2 * Vector<double>.Count, _fftSize);
            _window = new double[_fftSize];
            _real = new double[_fftSize];
            _imaginary = new double[_fftSize];
            _blockMaxima = new double[_partitions + 1];
            _inputSpectra = new double[2 * _partitions * _fftSize];

            _responseSpectra = new double[2 * _partitions * _fftSize];
            var fft = Fft.Get(_fftSize);
            for (var p = 0; p < _partitions; p++)
            {
                Array.Clear(_real);
                Array.Clear(_imaginary);
                var count = Math.Min(blockSize, response.Length - (p * blockSize));
                for (var i = 0; i < count; i++)
                {
                    _real[i] = response[(p * blockSize) + i] * scale;
                }

                fft.Transform(_real, _imaginary, inverse: false);
                StoreSpectrum(_responseSpectra, p);
            }

            foreach (var sample in response)
            {
                _responseSum += Math.Abs(sample * scale);
            }
        }

        /// <summary>Creates a convolver with the response of another one (shared), and its own input history.</summary>
        private Convolver(Convolver source)
        {
            _response = source._response;
            _scale = source._scale;
            _blockSize = source._blockSize;
            if (source._history is not null)
            {
                _reversedResponse = source._reversedResponse;
                _history = new double[source._history.Length];
                return;
            }

            _fftSize = source._fftSize;
            _partitions = source._partitions;
            _chunkSize = source._chunkSize;
            _responseSpectra = source._responseSpectra;
            _responseSum = source._responseSum;
            _window = new double[_fftSize];
            _real = new double[_fftSize];
            _imaginary = new double[_fftSize];
            _blockMaxima = new double[_partitions + 1];
            _inputSpectra = new double[2 * _partitions * _fftSize];
        }

        public Convolver CloneResponse() => new(this);

        public void Reset()
        {
            if (_history is not null)
            {
                Array.Clear(_history);
                return;
            }

            Array.Clear(_window!);
            Array.Clear(_blockMaxima!);
            Array.Clear(_inputSpectra!);
        }

        public void Process(ReadOnlySpan<float> input, Span<float> output, bool accumulate)
        {
            if (_history is not null)
            {
                ProcessDirect(input, output, accumulate);
            }
            else
            {
                ProcessPartitioned(input, output, accumulate);
            }
        }

        private void ProcessDirect(ReadOnlySpan<float> input, Span<float> output, bool accumulate)
        {
            var history = _history!;
            var reversedResponse = _reversedResponse!;
            var length = reversedResponse.Length;
            for (var i = 0; i < output.Length; i++)
            {
                double sample = input.IsEmpty ? 0 : input[i];
                history[_historyPosition] = sample;
                history[_historyPosition + length] = sample;

                // The products of two floats are exact in double: only the order of the additions differs from the definition
                var sum = AudioVectors.Dot(history.AsSpan(_historyPosition + 1, length), reversedResponse);
                _historyPosition = (_historyPosition + 1) % length;
                var value = (float)(sum * _scale);
                output[i] = accumulate ? output[i] + value : value;
            }
        }

        private void ProcessPartitioned(ReadOnlySpan<float> input, Span<float> output, bool accumulate)
        {
            var window = _window!;
            var blockSize = _blockSize;
            var fftSize = _fftSize;

            // The window holds the last fftSize input samples, the current block at its end
            Array.Copy(window, blockSize, window, 0, fftSize - blockSize);
            var blockMaximum = 0.0;
            for (var i = 0; i < blockSize; i++)
            {
                var sample = input.IsEmpty ? 0 : input[i];
                window[fftSize - blockSize + i] = sample;
                blockMaximum = Math.Max(blockMaximum, Math.Abs(sample));
            }

            var partitions = _partitions;
            _inputPosition = (_inputPosition + 1) % partitions;
            // The maxima of the input blocks that contribute to the output (the partitions and the block before them)
            var maxima = _blockMaxima!;
            maxima[_blockCount % maxima.Length] = blockMaximum;
            _blockCount++;
            var real = _real!;
            var imaginary = _imaginary!;
            window.CopyTo(real, 0);
            Array.Clear(imaginary);
            var fft = Fft.Get(fftSize);
            fft.Transform(real, imaginary, inverse: false);
            StoreSpectrum(_inputSpectra!, _inputPosition);

            // Y = sum X[n - p] H[p], chunk by chunk
            var chunkSize = _chunkSize;
            var chunkLength = 2 * chunkSize * partitions;
            for (var chunk = 0; chunk < fftSize / chunkSize; chunk++)
            {
                var chunkReal = real.AsSpan(chunk * chunkSize, chunkSize);
                var chunkImaginary = imaginary.AsSpan(chunk * chunkSize, chunkSize);
                if (chunkSize == 2 * Vector<double>.Count)
                {
                    MultiplyAccumulate(_inputSpectra!, _responseSpectra!, chunk * chunkLength, partitions, _inputPosition, chunkReal, chunkImaginary);
                }
                else
                {
                    MultiplyAccumulateScalar(_inputSpectra.AsSpan(chunk * chunkLength, chunkLength), _responseSpectra.AsSpan(chunk * chunkLength, chunkLength), _inputPosition, chunkReal, chunkImaginary);
                }
            }

            fft.Transform(real, imaginary, inverse: true);

            // The rounding errors of the transforms are far below the bound of the output (the maximum of the inputs that
            // contribute to the block times the sum of the response): such values are 0
            var inputMaximum = 0.0;
            foreach (var maximum in maxima)
            {
                inputMaximum = Math.Max(inputMaximum, maximum);
            }

            var threshold = 1e-10 * inputMaximum * _responseSum;

            // Overlap-save: the last block of the circular convolution is the linear convolution of the current block
            for (var i = 0; i < blockSize; i++)
            {
                var sum = real[fftSize - blockSize + i] / fftSize;
                var value = Math.Abs(sum) <= threshold ? 0f : (float)sum;
                output[i] = accumulate ? output[i] + value : value;
            }
        }

        /// <summary>Copies the spectrum in <see cref="_real"/> and <see cref="_imaginary"/> to a slot of the chunked spectra.</summary>
        private void StoreSpectrum(double[] spectra, int slot)
        {
            var chunkSize = _chunkSize;
            for (var chunk = 0; chunk < _fftSize / chunkSize; chunk++)
            {
                var offset = 2 * chunkSize * ((chunk * _partitions) + slot);
                _real.AsSpan(chunk * chunkSize, chunkSize).CopyTo(spectra.AsSpan(offset));
                _imaginary.AsSpan(chunk * chunkSize, chunkSize).CopyTo(spectra.AsSpan(offset + chunkSize));
            }
        }

        /// <summary>
        /// Computes the bins of a chunk (two vectors) of <c>sum X[position - p] H[p]</c>, adding the partitions in ascending
        /// order to 0. The operations are not fused: the result is the one of <see cref="MultiplyAccumulateScalar"/>.
        /// </summary>
        private static void MultiplyAccumulate(double[] inputSpectra, double[] responseSpectra, int offset, int partitions, int position, Span<double> real, Span<double> imaginary)
        {
            var count = Vector<double>.Count;
            var chunkSize = 2 * count;
            ref var x = ref inputSpectra[offset];
            ref var h = ref responseSpectra[offset];
            var real0 = Vector<double>.Zero;
            var real1 = Vector<double>.Zero;
            var imaginary0 = Vector<double>.Zero;
            var imaginary1 = Vector<double>.Zero;
            var slot = position;
            for (var p = 0; p < partitions; p++)
            {
                // The arrays hold the 2 * chunkSize values of the chunk of each partition from offset: the loads stay within the arrays
                var hOffset = (nuint)(p * 2 * chunkSize);
                var xOffset = (nuint)(slot * 2 * chunkSize);
                var hr0 = unsafe(Vector.LoadUnsafe(ref h, hOffset));
                var hr1 = unsafe(Vector.LoadUnsafe(ref h, hOffset + (nuint)count));
                var hi0 = unsafe(Vector.LoadUnsafe(ref h, hOffset + (nuint)chunkSize));
                var hi1 = unsafe(Vector.LoadUnsafe(ref h, hOffset + (nuint)(chunkSize + count)));
                var xr0 = unsafe(Vector.LoadUnsafe(ref x, xOffset));
                var xr1 = unsafe(Vector.LoadUnsafe(ref x, xOffset + (nuint)count));
                var xi0 = unsafe(Vector.LoadUnsafe(ref x, xOffset + (nuint)chunkSize));
                var xi1 = unsafe(Vector.LoadUnsafe(ref x, xOffset + (nuint)(chunkSize + count)));
                real0 += (xr0 * hr0) - (xi0 * hi0);
                real1 += (xr1 * hr1) - (xi1 * hi1);
                imaginary0 += (xr0 * hi0) + (xi0 * hr0);
                imaginary1 += (xr1 * hi1) + (xi1 * hr1);
                slot = slot == 0 ? partitions - 1 : slot - 1;
            }

            real0.CopyTo(real);
            real1.CopyTo(real[count..]);
            imaginary0.CopyTo(imaginary);
            imaginary1.CopyTo(imaginary[count..]);
        }

        private static void MultiplyAccumulateScalar(ReadOnlySpan<double> inputSpectra, ReadOnlySpan<double> responseSpectra, int position, Span<double> real, Span<double> imaginary)
        {
            var chunkSize = real.Length;
            var partitions = responseSpectra.Length / (2 * chunkSize);
            real.Clear();
            imaginary.Clear();
            var slot = position;
            for (var p = 0; p < partitions; p++)
            {
                var h = responseSpectra.Slice(p * 2 * chunkSize, 2 * chunkSize);
                var x = inputSpectra.Slice(slot * 2 * chunkSize, 2 * chunkSize);
                for (var k = 0; k < chunkSize; k++)
                {
                    real[k] += (x[k] * h[k]) - (x[chunkSize + k] * h[chunkSize + k]);
                    imaginary[k] += (x[k] * h[chunkSize + k]) + (x[chunkSize + k] * h[k]);
                }

                slot = slot == 0 ? partitions - 1 : slot - 1;
            }
        }
    }
}
