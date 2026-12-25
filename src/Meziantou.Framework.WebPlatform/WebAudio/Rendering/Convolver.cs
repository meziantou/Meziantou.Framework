using System.Numerics;

namespace Meziantou.Framework.WebPlatform.WebAudio.Rendering;

/// <summary>
/// The convolution of a channel with an impulse response, without latency.
/// </summary>
/// <remarks>
/// A short response is convolved in the time domain. A longer one is split in stages, whose partitions are larger the later
/// they are in the response. A stage convolves the input with its part of the response in the frequency domain, one block
/// (the size of its partitions) at a time. The first stage has blocks of one render quantum, and the other stages have a
/// part of the response that starts at least one block after the start of the response: the output of a stage for a block
/// only depends on the previous blocks of the input. The start of the response is convolved in the time domain instead when
/// the render quantum is too small for a transform.
/// </remarks>
internal sealed class Convolver
{
    /// <summary>The length of the responses convolved in the time domain, and the minimum size of the partitions.</summary>
    private const int MaxDirectLength = 64;

    /// <summary>The ratio between the sizes of the partitions of two consecutive stages.</summary>
    private const int PartitionGrowth = 8;

    /// <summary>The maximum size of the partitions (when it is larger than the render quantum).</summary>
    private const int MaxPartitionSize = 16384;

    private readonly int _blockSize;
    private readonly DirectStage? _directStage;
    private readonly Stage[] _stages;

    // The sum of the outputs of the stages
    private readonly double[] _sum;

    // The maximum of the input samples that contribute to the output, or to the rounding errors of the transforms
    private readonly SlidingMaximum? _inputMaximum;
    private readonly double _responseSum;

    /// <summary>Creates a convolver.</summary>
    /// <param name="response">The impulse response.</param>
    /// <param name="scale">The factor of the response.</param>
    /// <param name="blockSize">The number of samples of each call of <see cref="Process"/> (the size of a render quantum).</param>
    public Convolver(ReadOnlySpan<float> response, double scale, int blockSize)
    {
        _blockSize = blockSize;
        _sum = new double[blockSize];
        if (response.Length <= MaxDirectLength)
        {
            _directStage = new DirectStage(response, scale);
            _stages = [];
            return;
        }

        foreach (var sample in response)
        {
            _responseSum += Math.Abs(sample * scale);
        }

        var stages = new List<Stage>();
        var windowLength = (long)response.Length;
        if (response.Length <= blockSize)
        {
            stages.Add(new ShortResponseStage(response, scale, blockSize));
            windowLength += stages[0].FftSize;
        }
        else
        {
            var partitionSize = GetMinimumPartitionSize(blockSize);
            var offset = 0;
            if (partitionSize != blockSize)
            {
                offset = Math.Min(partitionSize, response.Length);
                _directStage = new DirectStage(response[..offset], scale);
            }

            while (offset < response.Length)
            {
                var end = GetStageEnd(partitionSize, response.Length);
                stages.Add(new PartitionedStage(response[offset..end], scale, partitionSize, isImmediate: offset == 0));
                windowLength = response.Length + (2L * stages[^1].FftSize);
                offset = end;
                partitionSize = end;
            }
        }

        _stages = [.. stages];
        _inputMaximum = stages.Count > 0 ? new SlidingMaximum(windowLength, blockSize) : null;
    }

    /// <summary>Creates a convolver with the response of another one (shared), and its own input history.</summary>
    private Convolver(Convolver source)
    {
        _blockSize = source._blockSize;
        _sum = new double[source._sum.Length];
        _directStage = source._directStage?.CloneResponse();
        _stages = Array.ConvertAll(source._stages, stage => stage.CloneResponse());
        _inputMaximum = source._inputMaximum?.CloneEmpty();
        _responseSum = source._responseSum;
    }

    /// <summary>Gets the approximate size in bytes of a convolver.</summary>
    public static long EstimateMemory(int responseLength, int blockSize)
    {
        if (responseLength <= MaxDirectLength)
            return blockSize * (long)sizeof(double);

        // The spectra of the response and of the input have 2 values per sample, and a transform has 6 tables and 4 buffers of its size
        var largestBlock = responseLength <= blockSize ? Math.Min(4L * responseLength, blockSize) : Math.Max(blockSize, Math.Min(responseLength, MaxPartitionSize));
        return sizeof(double) * ((4L * responseLength) + blockSize + (20 * largestBlock));
    }

    public Convolver CloneResponse() => new(this);

    /// <summary>Forgets the input received so far.</summary>
    public void Reset()
    {
        _directStage?.Reset();
        foreach (var stage in _stages)
        {
            stage.Reset();
        }

        _inputMaximum?.Reset();
    }

    /// <summary>Computes the output of a block of the input (silence when it is empty).</summary>
    public void Process(ReadOnlySpan<float> input, Span<float> output, bool accumulate)
    {
        var sum = _sum.AsSpan();
        output = output[..sum.Length];
        sum.Clear();
        _directStage?.Process(input, sum);
        foreach (var stage in _stages)
        {
            stage.Process(input, sum);
        }

        // The rounding errors of the transforms are far below the bound of the output (the maximum of the inputs that
        // contribute to the block times the sum of the response): such values are 0
        var threshold = -1.0;
        if (_inputMaximum is not null)
        {
            var maximum = 0.0;
            foreach (var sample in input)
            {
                maximum = Math.Max(maximum, Math.Abs(sample));
            }

            _inputMaximum.Add(maximum);
            threshold = 1e-10 * _inputMaximum.Value * _responseSum;
        }

        for (var i = 0; i < sum.Length; i++)
        {
            var value = Math.Abs(sum[i]) <= threshold ? 0f : (float)sum[i];
            output[i] = accumulate ? output[i] + value : value;
        }
    }

    /// <summary>The size of the smallest partitions: a multiple of the render quantum.</summary>
    private static int GetMinimumPartitionSize(int blockSize)
    {
        while (blockSize < MaxDirectLength)
        {
            blockSize *= 2;
        }

        return blockSize;
    }

    /// <summary>The end of the part of the response of a stage: the size of the partitions of the next stage, or the end of the response.</summary>
    private static int GetStageEnd(int partitionSize, int responseLength)
    {
        var next = partitionSize * (long)PartitionGrowth;
        return next <= MaxPartitionSize && responseLength >= 2 * next ? (int)next : responseLength;
    }

    /// <summary>
    /// The convolution in the time domain: the response in reverse order, and the last input samples, each stored twice (at its
    /// position and one response length later) so that the window of the last samples is contiguous.
    /// </summary>
    private sealed class DirectStage
    {
        private readonly double[] _reversedResponse;
        private readonly double _scale;
        private readonly double[] _history;
        private int _historyPosition;

        public DirectStage(ReadOnlySpan<float> response, double scale)
        {
            _reversedResponse = new double[response.Length];
            for (var i = 0; i < response.Length; i++)
            {
                _reversedResponse[i] = response[response.Length - 1 - i];
            }

            _scale = scale;
            _history = new double[2 * response.Length];
        }

        private DirectStage(DirectStage source)
        {
            _reversedResponse = source._reversedResponse;
            _scale = source._scale;
            _history = new double[source._history.Length];
        }

        public DirectStage CloneResponse() => new(this);

        public void Reset() => Array.Clear(_history);

        public void Process(ReadOnlySpan<float> input, Span<double> output)
        {
            var history = _history;
            var reversedResponse = _reversedResponse;
            var length = reversedResponse.Length;
            for (var i = 0; i < output.Length; i++)
            {
                double sample = input.IsEmpty ? 0 : input[i];
                history[_historyPosition] = sample;
                history[_historyPosition + length] = sample;

                // The products of two floats are exact in double: only the order of the additions differs from the definition
                output[i] += AudioVectors.Dot(history.AsSpan(_historyPosition + 1, length), reversedResponse) * _scale;
                _historyPosition = (_historyPosition + 1) % length;
            }
        }
    }

    /// <summary>A convolution with a part of the response in the frequency domain (overlap-save).</summary>
    private abstract class Stage(RealFft fft)
    {
        protected RealFft Fft { get; } = fft;

        /// <summary>The last input samples, the most recent ones at the end.</summary>
        protected double[] Window { get; } = new double[fft.Size];

        protected double[] Values { get; } = new double[fft.Size];

        protected double[] Real { get; } = new double[fft.BinCount];

        protected double[] Imaginary { get; } = new double[fft.BinCount];

        public int FftSize => Fft.Size;

        public abstract Stage CloneResponse();

        public virtual void Reset() => Array.Clear(Window);

        /// <summary>Adds the convolution of a block of the input to the output.</summary>
        public abstract void Process(ReadOnlySpan<float> input, Span<double> output);

        protected static void Append(ReadOnlySpan<float> input, Span<double> window)
        {
            if (input.IsEmpty)
            {
                window.Clear();
                return;
            }

            for (var i = 0; i < window.Length; i++)
            {
                window[i] = input[i];
            }
        }

        protected static void Add(ReadOnlySpan<double> values, double scale, Span<double> output)
        {
            values = values[..output.Length];
            for (var i = 0; i < output.Length; i++)
            {
                output[i] += values[i] * scale;
            }
        }

        /// <summary>Computes the spectrum of a part of the response.</summary>
        protected void TransformResponse(ReadOnlySpan<float> response, double scale)
        {
            Array.Clear(Values);
            for (var i = 0; i < response.Length; i++)
            {
                Values[i] = response[i] * scale;
            }

            Fft.Forward(Values, Real, Imaginary);
        }
    }

    /// <summary>
    /// The convolution with a whole response that is not longer than the render quantum. The size of the transform only depends
    /// on the length of the response when the quantum is much longer, which is then processed in several times.
    /// </summary>
    private sealed class ShortResponseStage : Stage
    {
        private readonly int _responseLength;
        private readonly double[] _responseReal;
        private readonly double[] _responseImaginary;

        public ShortResponseStage(ReadOnlySpan<float> response, double scale, int blockSize)
            : base(RealFft.Get((int)BitOperations.RoundUpToPowerOf2((uint)Math.Min(4L * response.Length, (long)blockSize + response.Length - 1))))
        {
            _responseLength = response.Length;
            TransformResponse(response, scale);
            _responseReal = [.. Real];
            _responseImaginary = [.. Imaginary];
        }

        private ShortResponseStage(ShortResponseStage source)
            : base(source.Fft)
        {
            _responseLength = source._responseLength;
            _responseReal = source._responseReal;
            _responseImaginary = source._responseImaginary;
        }

        public override Stage CloneResponse() => new ShortResponseStage(this);

        public override void Process(ReadOnlySpan<float> input, Span<double> output)
        {
            // The last samples of the circular convolution of the window, after the length of the response, are the ones of the linear convolution
            var maxCount = FftSize - _responseLength + 1;
            while (!output.IsEmpty)
            {
                var count = Math.Min(maxCount, output.Length);
                Array.Copy(Window, count, Window, 0, FftSize - count);
                Append(input.IsEmpty ? input : input[..count], Window.AsSpan(FftSize - count));
                Fft.Forward(Window, Real, Imaginary);
                Multiply();
                Fft.Inverse(Real, Imaginary, Values);
                Add(Values.AsSpan(FftSize - count), 1.0 / FftSize, output[..count]);
                output = output[count..];
                input = input.IsEmpty ? input : input[count..];
            }
        }

        private void Multiply()
        {
            var real = Real;
            var imaginary = Imaginary;
            var (first, nyquist) = (real[0] * _responseReal[0], imaginary[0] * _responseImaginary[0]);
            MultiplyAccumulate(real, imaginary, _responseReal, _responseImaginary);
            real[0] = first;
            imaginary[0] = nyquist;
        }

        private static void MultiplyAccumulate(Span<double> real, Span<double> imaginary, ReadOnlySpan<double> responseReal, ReadOnlySpan<double> responseImaginary)
        {
            imaginary = imaginary[..real.Length];
            responseReal = responseReal[..real.Length];
            responseImaginary = responseImaginary[..real.Length];
            var i = 0;
            for (; i <= real.Length - Vector<double>.Count; i += Vector<double>.Count)
            {
                var xr = new Vector<double>(real[i..]);
                var xi = new Vector<double>(imaginary[i..]);
                var hr = new Vector<double>(responseReal[i..]);
                var hi = new Vector<double>(responseImaginary[i..]);
                ((xr * hr) - (xi * hi)).CopyTo(real[i..]);
                ((xr * hi) + (xi * hr)).CopyTo(imaginary[i..]);
            }

            for (; i < real.Length; i++)
            {
                (real[i], imaginary[i]) = ((real[i] * responseReal[i]) - (imaginary[i] * responseImaginary[i]), (real[i] * responseImaginary[i]) + (imaginary[i] * responseReal[i]));
            }
        }
    }

    /// <summary>
    /// The convolution with a part of the response split in partitions of the same size: the spectrum of the output is the sum
    /// of the products of the spectra of the partitions with the ones of the last blocks of the input.
    /// </summary>
    private sealed class PartitionedStage : Stage
    {
        private readonly int _partitionSize;
        private readonly int _partitions;

        // Whether the part of the response starts at 0: the output of a block depends on the block itself. Otherwise, it
        // starts at the size of a partition, and the output of a block is computed once the previous block is complete
        private readonly bool _isImmediate;

        // The spectra of the partitions of the response (shared by the clones), and the spectra of the last input windows. The
        // bins are stored by chunks of _chunkSize bins: for each chunk, the real parts then the imaginary parts of the bins
        // of the chunk, for each partition (or input window) in turn. So, the multiply-accumulate of a chunk reads contiguous
        // memory, and keeps its sums in registers.
        private readonly int _chunkSize;
        private readonly double[] _responseSpectra;
        private readonly double[] _inputSpectra;
        private readonly double[]? _output;
        private int _position;
        private int _inputSlot;

        public PartitionedStage(ReadOnlySpan<float> response, double scale, int partitionSize, bool isImmediate)
            : base(RealFft.Get((int)BitOperations.RoundUpToPowerOf2(2 * (uint)partitionSize)))
        {
            _partitionSize = partitionSize;
            _partitions = (int)((response.Length + (long)partitionSize - 1) / partitionSize);
            _isImmediate = isImmediate;
            _chunkSize = 2 * Vector<double>.Count;
            _output = isImmediate ? null : new double[partitionSize];
            _inputSpectra = new double[2L * _partitions * Fft.BinCount];
            _responseSpectra = new double[2L * _partitions * Fft.BinCount];
            for (var p = 0; p < _partitions; p++)
            {
                var partition = response[(p * partitionSize)..];
                TransformResponse(partition[..Math.Min(partition.Length, partitionSize)], scale);
                StoreSpectrum(_responseSpectra, p);
            }
        }

        private PartitionedStage(PartitionedStage source)
            : base(source.Fft)
        {
            _partitionSize = source._partitionSize;
            _partitions = source._partitions;
            _isImmediate = source._isImmediate;
            _chunkSize = source._chunkSize;
            _output = source._output is null ? null : new double[_partitionSize];
            _responseSpectra = source._responseSpectra;
            _inputSpectra = new double[source._inputSpectra.Length];
        }

        public override Stage CloneResponse() => new PartitionedStage(this);

        public override void Reset()
        {
            base.Reset();
            Array.Clear(_inputSpectra);
            if (_output is not null)
            {
                Array.Clear(_output);
            }
        }

        public override void Process(ReadOnlySpan<float> input, Span<double> output)
        {
            // The partition size is a multiple of the block size
            var block = Window.AsSpan(FftSize - _partitionSize + _position, output.Length);
            Append(input, block);
            if (_output is null)
            {
                Convolve();
                Add(Values.AsSpan(FftSize - _partitionSize), 1.0 / FftSize, output);
                ShiftWindow();
                return;
            }

            Add(_output.AsSpan(_position), 1, output);
            _position += output.Length;
            if (_position == _partitionSize)
            {
                Convolve();
                var next = _output.AsSpan();
                next.Clear();
                Add(Values.AsSpan(FftSize - _partitionSize), 1.0 / FftSize, next);
                ShiftWindow();
                _position = 0;
            }
        }

        private void ShiftWindow() => Array.Copy(Window, _partitionSize, Window, 0, FftSize - _partitionSize);

        /// <summary>Computes the circular convolution of the window: its last block is the linear convolution.</summary>
        private void Convolve()
        {
            _inputSlot = (_inputSlot + 1) % _partitions;
            Fft.Forward(Window, Real, Imaginary);
            StoreSpectrum(_inputSpectra, _inputSlot);

            // Y = sum X[n - p] H[p], chunk by chunk
            var chunkLength = 2 * _chunkSize * (nint)_partitions;
            for (var chunk = 0; chunk < Fft.BinCount / _chunkSize; chunk++)
            {
                MultiplyAccumulate(chunk * chunkLength, Real.AsSpan(chunk * _chunkSize, _chunkSize), Imaginary.AsSpan(chunk * _chunkSize, _chunkSize));
            }

            (Real[0], Imaginary[0]) = MultiplyAccumulateFirstBin();
            Fft.Inverse(Real, Imaginary, Values);
        }

        /// <summary>Copies the spectrum in <see cref="Stage.Real"/> and <see cref="Stage.Imaginary"/> to a slot of the chunked spectra.</summary>
        private void StoreSpectrum(double[] spectra, int slot)
        {
            var chunkSize = _chunkSize;
            for (var chunk = 0; chunk < Fft.BinCount / chunkSize; chunk++)
            {
                var offset = 2 * chunkSize * ((chunk * _partitions) + slot);
                Real.AsSpan(chunk * chunkSize, chunkSize).CopyTo(spectra.AsSpan(offset));
                Imaginary.AsSpan(chunk * chunkSize, chunkSize).CopyTo(spectra.AsSpan(offset + chunkSize));
            }
        }

        /// <summary>The first bin holds two real values (<see cref="RealFft"/>), whose products are independent.</summary>
        private (double Real, double Imaginary) MultiplyAccumulateFirstBin()
        {
            var real = 0.0;
            var imaginary = 0.0;
            var slot = _inputSlot;
            for (var p = 0; p < _partitions; p++)
            {
                real += _inputSpectra[slot * 2 * _chunkSize] * _responseSpectra[p * 2 * _chunkSize];
                imaginary += _inputSpectra[(slot * 2 * _chunkSize) + _chunkSize] * _responseSpectra[(p * 2 * _chunkSize) + _chunkSize];
                slot = slot == 0 ? _partitions - 1 : slot - 1;
            }

            return (real, imaginary);
        }

        /// <summary>
        /// Computes the bins of a chunk (two vectors) of <c>sum X[slot - p] H[p]</c>, adding the partitions in ascending order
        /// to 0. The operations are not fused: the result is the same on every processor.
        /// </summary>
        private void MultiplyAccumulate(nint offset, Span<double> real, Span<double> imaginary)
        {
            var count = Vector<double>.Count;
            var chunkSize = 2 * count;
            var partitions = _partitions;
            ref var x = ref _inputSpectra[offset];
            ref var h = ref _responseSpectra[offset];
            var real0 = Vector<double>.Zero;
            var real1 = Vector<double>.Zero;
            var imaginary0 = Vector<double>.Zero;
            var imaginary1 = Vector<double>.Zero;
            var slot = _inputSlot;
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
    }

    /// <summary>The maximum of the last values: the values larger than all the ones after them, in descending order.</summary>
    private sealed class SlidingMaximum
    {
        private readonly int _blocksPerEntry;
        private readonly (long Index, double Maximum)[] _entries;
        private long _blockCount;
        private int _first;
        private int _count;

        /// <summary>Creates the maximum of the last blocks: the ones that hold a number of samples, or a little more.</summary>
        public SlidingMaximum(long sampleCount, int blockSize)
        {
            // An entry holds the maximum of several blocks when they are small
            _blocksPerEntry = (MaxDirectLength + blockSize - 1) / blockSize;
            _entries = new (long, double)[(int)(sampleCount / ((long)_blocksPerEntry * blockSize)) + 2];
        }

        private SlidingMaximum(SlidingMaximum source)
        {
            _blocksPerEntry = source._blocksPerEntry;
            _entries = new (long, double)[source._entries.Length];
        }

        public double Value => _count == 0 ? 0 : _entries[_first].Maximum;

        public SlidingMaximum CloneEmpty() => new(this);

        public void Reset() => _count = 0;

        public void Add(double maximum)
        {
            var entries = _entries;
            var index = _blockCount / _blocksPerEntry;
            _blockCount++;
            if (_count > 0 && entries[_first].Index <= index - entries.Length)
            {
                _first = (_first + 1) % entries.Length;
                _count--;
            }

            while (_count > 0)
            {
                var last = (_first + _count - 1) % entries.Length;
                if (entries[last].Maximum > maximum)
                {
                    if (entries[last].Index == index)
                        return;

                    break;
                }

                _count--;
            }

            entries[(_first + _count) % entries.Length] = (index, maximum);
            _count++;
        }
    }
}
