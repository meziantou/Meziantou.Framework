using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Rendering.Functions;

/// <summary>A function of a document (ISO 32000-2, 7.10), evaluated: sampled, exponential, stitching or PostScript calculator.</summary>
internal abstract class RenderFunction
{
    // The nesting of stitching functions
    private const int MaxDepth = 16;

    // The samples of a sampled function
    private const long MaxSamples = 1 << 24;

    /// <summary>The largest number of inputs or outputs of a function, and of colorants of a color space: their values are on the stack.</summary>
    public const int MaxComponents = 32;

    private readonly double[] _domain;
    private readonly double[]? _range;

    private protected RenderFunction(double[] domain, double[]? range)
    {
        _domain = domain;
        _range = range;
    }

    public int InputCount => _domain.Length / 2;

    public abstract int OutputCount { get; }

    /// <summary>Gets the number of levels of functions under the function.</summary>
    private protected virtual int Height => 0;

    /// <summary>
    /// Reads a function, or an array of functions of one output each that act as one function. Each object is read once,
    /// and the functions that use it share it: the work and the memory are those of the objects, whatever the number of
    /// paths that lead to them.
    /// </summary>
    /// <param name="value">The object of the function.</param>
    /// <param name="cache">The cache that has the functions already read, and counts the work.</param>
    public static RenderFunction Read(PdfObject? value, RenderCache cache) => Read(value, cache, depth: 0);

    private static RenderFunction Read(PdfObject? value, RenderCache cache, int depth)
    {
        value = value is null ? null : PdfReference.ResolveIfReference(value);
        if (value is not null && cache.TryGetFunction(value, out var function))
        {
            CheckNested(value, depth);
            if (depth + function.Height > MaxDepth)
                throw new InvalidPdfContentException("The functions are nested too deeply");

            return function;
        }

        if (depth > MaxDepth)
            throw new InvalidPdfContentException("The functions are nested too deeply");

        cache.Charge(1);
        CheckNested(value, depth);
        function = ReadCore(value, cache, depth);
        cache.AddFunction(value!, function);
        return function;

        // Evaluating an array evaluates all its functions: an array of arrays would evaluate its functions exponentially
        static void CheckNested(PdfObject? value, int depth)
        {
            if (depth > 0 && value is PdfArray)
                throw new InvalidPdfContentException("An array of functions is not a function of another one");
        }
    }

    private static RenderFunction ReadCore(PdfObject? value, RenderCache cache, int depth)
    {
        if (value is PdfArray array)
        {
            if (array.Count is 0 or > MaxComponents)
                throw new InvalidPdfContentException("An array of functions has no function or too many functions");

            var functions = new RenderFunction[array.Count];
            for (var i = 0; i < array.Count; i++)
            {
                functions[i] = Read(array.GetResolved(i), cache, depth + 1);
            }

            if (functions.Any(function => function.InputCount != functions[0].InputCount))
                throw new InvalidPdfContentException("The functions of an array do not have the same number of inputs");

            return new ArrayFunction(functions);
        }

        var dictionary = value switch
        {
            PdfStream stream => stream.Dictionary,
            PdfDictionary d => d,
            _ => throw new InvalidPdfContentException("A function is not a dictionary or a stream"),
        };
        var domain = ReadNumbers(dictionary.Get<PdfArray>(PdfName.Create("Domain"))) ?? throw new InvalidPdfContentException("A function has no /Domain");
        if (domain.Length < 2 || domain.Length % 2 != 0 || domain.Length / 2 > MaxComponents)
            throw new InvalidPdfContentException("The /Domain of a function is invalid");

        var range = ReadNumbers(dictionary.Get<PdfArray>(PdfName.Create("Range")));
        if (range is { Length: 0 } || range?.Length % 2 != 0)
        {
            range = null;
        }

        if (range?.Length / 2 > MaxComponents)
            throw new InvalidPdfContentException("A function has too many outputs");

        return dictionary.GetInteger(PdfName.Create("FunctionType"), -1) switch
        {
            0 when value is PdfStream stream => ReadSampled(stream, domain, range, cache),
            2 => ReadExponential(dictionary, domain, range, cache),
            3 => ReadStitching(dictionary, domain, range, cache, depth),
            4 when value is PdfStream stream && range is not null => ReadPostScript(stream, domain, range, cache),
            _ => throw new InvalidPdfContentException("Unknown function type"),
        };
    }

    /// <summary>Evaluates the function: the inputs are clipped to the domain, the outputs to the range.</summary>
    public void Evaluate(ReadOnlySpan<double> inputs, Span<double> outputs)
    {
        Span<double> clipped = stackalloc double[Math.Max(InputCount, 1)];
        for (var i = 0; i < InputCount; i++)
        {
            var value = i < inputs.Length ? inputs[i] : 0;
            clipped[i] = Math.Clamp(double.IsNaN(value) ? _domain[2 * i] : value, Math.Min(_domain[2 * i], _domain[(2 * i) + 1]), Math.Max(_domain[2 * i], _domain[(2 * i) + 1]));
        }

        outputs.Clear();
        EvaluateCore(clipped[..InputCount], outputs);
        var rangeCount = _range is null ? 0 : Math.Min(outputs.Length, _range.Length / 2);
        for (var i = 0; i < rangeCount; i++)
        {
            outputs[i] = Math.Clamp(double.IsNaN(outputs[i]) ? _range![2 * i] : outputs[i], Math.Min(_range![2 * i], _range[(2 * i) + 1]), Math.Max(_range[2 * i], _range[(2 * i) + 1]));
        }

        // An output that is not a number (an input outside the domain of the function, 7.10.1) is 0, and an infinite
        // output is the largest number: the colors computed from them stay numbers
        for (var i = rangeCount; i < outputs.Length; i++)
        {
            if (!double.IsFinite(outputs[i]))
            {
                outputs[i] = double.IsNaN(outputs[i]) ? 0 : Math.Clamp(outputs[i], -double.MaxValue, double.MaxValue);
            }
        }
    }

    private protected abstract void EvaluateCore(ReadOnlySpan<double> inputs, Span<double> outputs);

    /// <summary>Gets the domain of an input of the function.</summary>
    public (double Start, double End) GetDomain(int input) => (DomainStart(input), DomainEnd(input));

    private protected double DomainStart(int input) => _domain[2 * input];

    private protected double DomainEnd(int input) => _domain[(2 * input) + 1];

    internal static double[]? ReadNumbers(PdfArray? array)
    {
        if (array is null)
            return null;

        var result = new double[array.Count];
        for (var i = 0; i < array.Count; i++)
        {
            result[i] = array.GetNumber(i);
        }

        return result;
    }

    private static double Interpolate(double x, double xMin, double xMax, double yMin, double yMax) => xMax == xMin ? yMin : yMin + ((x - xMin) * (yMax - yMin) / (xMax - xMin));

    private static PostScriptFunction ReadPostScript(PdfStream stream, double[] domain, double[] range, RenderCache cache)
    {
        var data = stream.GetDecodedData();
        cache.Charge(data.Length / 16);
        return new PostScriptFunction(PostScriptProgram.Parse(data), domain, range, range.Length / 2, cache);
    }

    private static SampledFunction ReadSampled(PdfStream stream, double[] domain, double[]? range, RenderCache cache)
    {
        var dictionary = stream.Dictionary;
        if (range is null)
            throw new InvalidPdfContentException("A sampled function has no /Range");

        var size = ReadNumbers(dictionary.Get<PdfArray>(PdfName.Create("Size"))) ?? throw new InvalidPdfContentException("A sampled function has no /Size");
        var inputs = domain.Length / 2;
        var outputs = range.Length / 2;
        if (size.Length != inputs)
            throw new InvalidPdfContentException("The /Size of a sampled function does not match its /Domain");

        var sizes = new int[inputs];
        long count = outputs;
        for (var i = 0; i < inputs; i++)
        {
            if (size[i] < 1 || size[i] > MaxSamples)
                throw new InvalidPdfContentException("The /Size of a sampled function is invalid");

            sizes[i] = (int)size[i];
            count *= sizes[i];
            if (count > MaxSamples)
                throw new PdfResourceLimitException("A sampled function has too many samples");
        }

        var bitsPerSample = (int)dictionary.GetInteger(PdfName.Create("BitsPerSample"), 8);
        if (bitsPerSample is not (1 or 2 or 4 or 8 or 12 or 16 or 24 or 32))
            throw new InvalidPdfContentException("The /BitsPerSample of a sampled function is invalid");

        var encode = ReadNumbers(dictionary.Get<PdfArray>(PdfName.Create("Encode")));
        if (encode is null || encode.Length != inputs * 2)
        {
            encode = new double[inputs * 2];
            for (var i = 0; i < inputs; i++)
            {
                encode[(2 * i) + 1] = sizes[i] - 1;
            }
        }

        var decode = ReadNumbers(dictionary.Get<PdfArray>(PdfNames.Decode));
        if (decode is null || decode.Length != outputs * 2)
        {
            decode = range;
        }

        // The samples, as doubles from 0 to 1
        cache.Charge(count / 256);
        cache.ChargeFunctionMemory(count * sizeof(double));
        var data = stream.GetDecodedData();
        var samples = new double[count];
        var maxValue = bitsPerSample == 32 ? uint.MaxValue : (1UL << bitsPerSample) - 1;
        long bitPosition = 0;
        for (var i = 0; i < count; i++)
        {
            ulong value = 0;
            for (var b = 0; b < bitsPerSample; b++, bitPosition++)
            {
                var index = bitPosition >> 3;
                var bit = index < data.Length ? (data[index] >> (7 - (int)(bitPosition & 7))) & 1 : 0;
                value = (value << 1) | (uint)bit;
            }

            samples[i] = value / (double)maxValue;
        }

        return new SampledFunction(domain, range, sizes, encode, decode, samples, cache);
    }

    private static ExponentialFunction ReadExponential(PdfDictionary dictionary, double[] domain, double[]? range, RenderCache cache)
    {
        var c0 = ReadNumbers(dictionary.Get<PdfArray>(PdfName.Create("C0"))) ?? [0];
        var c1 = ReadNumbers(dictionary.Get<PdfArray>(PdfName.Create("C1"))) ?? [1];
        if (c0.Length != c1.Length || c0.Length > MaxComponents)
            throw new InvalidPdfContentException("The /C0 and /C1 of an exponential function do not have the same length, or are too long");

        return new ExponentialFunction(domain, range, c0, c1, dictionary.GetNumber(PdfNames.N, 1), cache);
    }

    private static StitchingFunction ReadStitching(PdfDictionary dictionary, double[] domain, double[]? range, RenderCache cache, int depth)
    {
        var array = dictionary.Get<PdfArray>(PdfName.Create("Functions")) ?? throw new InvalidPdfContentException("A stitching function has no /Functions");
        cache.Charge(array.Count / 16);
        var functions = new RenderFunction[array.Count];
        for (var i = 0; i < array.Count; i++)
        {
            functions[i] = Read(array.GetResolved(i), cache, depth + 1);
        }

        if (functions.Length == 0)
            throw new InvalidPdfContentException("A stitching function has no function");

        var bounds = ReadNumbers(dictionary.Get<PdfArray>(PdfName.Create("Bounds"))) ?? [];
        var encode = ReadNumbers(dictionary.Get<PdfArray>(PdfName.Create("Encode"))) ?? [];
        if (bounds.Length != functions.Length - 1)
            throw new InvalidPdfContentException("The /Bounds of a stitching function do not match its /Functions");

        if (encode.Length < functions.Length * 2)
        {
            encode = [.. Enumerable.Range(0, functions.Length).SelectMany(_ => new double[] { 0, 1 })];
        }

        return new StitchingFunction(domain, range, functions, bounds, encode, cache);
    }

    /// <summary>
    /// An array of functions of one output each, evaluated as one function. Its domain is the one that contains the
    /// domains of its functions, each of which clips the inputs to its own.
    /// </summary>
    private sealed class ArrayFunction(RenderFunction[] functions) : RenderFunction(GetDomain(functions), range: null)
    {
        private readonly int _height = 1 + functions.Max(function => function.Height);
        private readonly int _maxOutputCount = Math.Max(1, functions.Max(function => function.OutputCount));

        public override int OutputCount => functions.Length;

        private protected override int Height => _height;

        private protected override void EvaluateCore(ReadOnlySpan<double> inputs, Span<double> outputs)
        {
            Span<double> one = stackalloc double[_maxOutputCount];
            for (var i = 0; i < functions.Length && i < outputs.Length; i++)
            {
                functions[i].Evaluate(inputs, one);
                outputs[i] = one[0];
            }
        }

        private static double[] GetDomain(RenderFunction[] functions)
        {
            var domain = new double[functions[0].InputCount * 2];
            for (var i = 0; i < functions[0].InputCount; i++)
            {
                domain[2 * i] = functions.Min(function => Math.Min(function.DomainStart(i), function.DomainEnd(i)));
                domain[(2 * i) + 1] = functions.Max(function => Math.Max(function.DomainStart(i), function.DomainEnd(i)));
            }

            return domain;
        }
    }

    private sealed class SampledFunction(double[] domain, double[]? range, int[] sizes, double[] encode, double[] decode, double[] samples, RenderCache cache) : RenderFunction(domain, range)
    {
        // The samples of a multilinear interpolation double with each input that is between two samples
        private const int MaxMultilinearInputs = 8;

        public override int OutputCount => decode.Length / 2;

        private protected override void EvaluateCore(ReadOnlySpan<double> inputs, Span<double> outputs)
        {
            // The position of the inputs in the table of samples (7.10.2). Only the inputs that are between two samples
            // are interpolated: the strides and the fractions are theirs
            var inputCount = sizes.Length;
            Span<long> strides = stackalloc long[inputCount];
            Span<double> fractions = stackalloc double[inputCount];
            var fractionCount = 0;
            long lower = 0;
            long stride = 1;
            for (var i = 0; i < inputCount; i++)
            {
                var e = Interpolate(inputs[i], DomainStart(i), DomainEnd(i), encode[2 * i], encode[(2 * i) + 1]);
                e = Math.Clamp(double.IsNaN(e) ? 0 : e, 0, sizes[i] - 1);
                var floor = Math.Floor(e);
                lower += (long)floor * stride;
                if (e > floor)
                {
                    strides[fractionCount] = stride;
                    fractions[fractionCount] = e - floor;
                    fractionCount++;
                }

                stride *= sizes[i];
            }

            Span<double> sum = stackalloc double[OutputCount];
            strides = strides[..fractionCount];
            fractions = fractions[..fractionCount];
            if (fractionCount <= MaxMultilinearInputs)
            {
                InterpolateMultilinear(lower, strides, fractions, sum);
                cache.ChargeFunctionSteps((long)(1 << fractionCount) * (fractionCount + sum.Length));
            }
            else
            {
                InterpolateSimplex(lower, strides, fractions, sum);
                cache.ChargeFunctionSteps((long)(fractionCount + 1) * (fractionCount + sum.Length));
            }

            for (var o = 0; o < sum.Length && o < outputs.Length; o++)
            {
                outputs[o] = decode[2 * o] + (sum[o] * (decode[(2 * o) + 1] - decode[2 * o]));
            }
        }

        /// <summary>Interpolates between all the samples around the position.</summary>
        private void InterpolateMultilinear(long lower, ReadOnlySpan<long> strides, ReadOnlySpan<double> fractions, Span<double> sum)
        {
            for (var corner = 0; corner < 1 << fractions.Length; corner++)
            {
                var weight = 1.0;
                var index = lower;
                for (var i = 0; i < fractions.Length; i++)
                {
                    if (((corner >> i) & 1) == 1)
                    {
                        weight *= fractions[i];
                        index += strides[i];
                    }
                    else
                    {
                        weight *= 1 - fractions[i];
                    }
                }

                AddSample(index, weight, sum);
            }
        }

        /// <summary>
        /// Interpolates between the corners of the simplex that contains the position, one more than the inputs: from
        /// the lower corner of the cell to the upper one, along the inputs in the decreasing order of their fractions.
        /// </summary>
        private void InterpolateSimplex(long index, Span<long> strides, Span<double> fractions, Span<double> sum)
        {
            fractions.Sort(strides, static (a, b) => b.CompareTo(a));
            var previous = 1.0;
            for (var i = 0; i < fractions.Length; i++)
            {
                AddSample(index, previous - fractions[i], sum);
                previous = fractions[i];
                index += strides[i];
            }

            AddSample(index, previous, sum);
        }

        private void AddSample(long index, double weight, Span<double> sum)
        {
            var values = samples.AsSpan((int)(index * sum.Length), sum.Length);
            for (var o = 0; o < values.Length; o++)
            {
                sum[o] += weight * values[o];
            }
        }
    }

    private sealed class ExponentialFunction(double[] domain, double[]? range, double[] c0, double[] c1, double exponent, RenderCache cache) : RenderFunction(domain, range)
    {
        public override int OutputCount => c0.Length;

        private protected override void EvaluateCore(ReadOnlySpan<double> inputs, Span<double> outputs)
        {
            // x must not be negative when the exponent is not an integer (7.10.3): such an x is outside the domain of the
            // function, and is taken as its nearest value inside it, 0
            var x = inputs.Length > 0 ? inputs[0] : 0;
            if (x < 0 && !double.IsInteger(exponent))
            {
                x = 0;
            }

            cache.ChargeFunctionSteps(c0.Length + 4);
            var power = exponent == 1 ? x : Math.Pow(x, exponent);
            for (var i = 0; i < c0.Length && i < outputs.Length; i++)
            {
                outputs[i] = c0[i] + (power * (c1[i] - c0[i]));
            }
        }
    }

    private sealed class StitchingFunction(double[] domain, double[]? range, RenderFunction[] functions, double[] bounds, double[] encode, RenderCache cache) : RenderFunction(domain, range)
    {
        private readonly int _height = 1 + functions.Max(function => function.Height);

        public override int OutputCount => functions[0].OutputCount;

        private protected override int Height => _height;

        private protected override void EvaluateCore(ReadOnlySpan<double> inputs, Span<double> outputs)
        {
            var x = inputs.Length > 0 ? inputs[0] : 0;
            var index = 0;
            while (index < bounds.Length && x >= bounds[index])
            {
                index++;
            }

            cache.ChargeFunctionSteps(index + 1);
            var low = index == 0 ? DomainStart(0) : bounds[index - 1];
            var high = index == bounds.Length ? DomainEnd(0) : bounds[index];
            Span<double> input = [Interpolate(x, low, high, encode[2 * index], encode[(2 * index) + 1])];
            functions[index].Evaluate(input, outputs);
        }
    }

    private sealed class PostScriptFunction(PostScriptProgram program, double[] domain, double[] range, int outputCount, RenderCache cache) : RenderFunction(domain, range)
    {
        public override int OutputCount => outputCount;

        private protected override void EvaluateCore(ReadOnlySpan<double> inputs, Span<double> outputs) => cache.ChargeFunctionSteps(program.Execute(inputs, outputs));
    }
}
