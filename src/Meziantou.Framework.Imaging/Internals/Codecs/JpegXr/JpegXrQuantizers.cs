namespace Meziantou.Framework.Imaging.Internals;

/// <summary>The quantizers of the bands of an image plane, for one tile (ITU-T T.832 clauses 8.7.10 and 9.8).</summary>
internal sealed class JpegXrQuantizers
{
    public const int MaxCount = 16;

    /// <summary>The approximate size of the quantizers of a component, in bytes, for the accounting of the allocations.</summary>
    public const long ApproximateComponentSize = MaxCount * 10;

    private readonly int _componentCount;
    private readonly bool _isScaled;
    private readonly byte[] _dcIndexes;
    private readonly byte[] _lowPassIndexes;
    private readonly int[] _dc;
    private readonly int[] _lowPass;
    private readonly int[] _highPass;

    public JpegXrQuantizers(int componentCount, bool isScaled)
    {
        _componentCount = componentCount;
        _isScaled = isScaled;
        _dcIndexes = new byte[componentCount];
        _lowPassIndexes = new byte[componentCount * MaxCount];
        _dc = new int[componentCount];
        _lowPass = new int[componentCount * MaxCount];
        _highPass = new int[componentCount * MaxCount];
        _dc.AsSpan().Fill(1);
        _lowPass.AsSpan().Fill(1);
        _highPass.AsSpan().Fill(1);
    }

    /// <summary>Gets a value indicating whether every factor is 1.</summary>
    public bool IsLossless => !_dc.AsSpan().ContainsAnyExcept(1) && !_lowPass.AsSpan().ContainsAnyExcept(1) && !_highPass.AsSpan().ContainsAnyExcept(1);

    /// <summary>Gets the number of low-pass quantizers a macroblock can use.</summary>
    public int LowPassCount { get; private set; } = 1;

    public int HighPassCount { get; private set; } = 1;

    /// <summary>Gets the number of bits of the index of the low-pass quantizer of a macroblock, or 0 when it is not stored.</summary>
    public int LowPassIndexBits { get; private set; }

    public int HighPassIndexBits { get; private set; }

    public void CopyFrom(JpegXrQuantizers source)
    {
        source._dcIndexes.CopyTo(_dcIndexes, 0);
        source._lowPassIndexes.CopyTo(_lowPassIndexes, 0);
        source._dc.CopyTo(_dc, 0);
        source._lowPass.CopyTo(_lowPass, 0);
        source._highPass.CopyTo(_highPass, 0);
        LowPassCount = source.LowPassCount;
        HighPassCount = source.HighPassCount;
        LowPassIndexBits = source.LowPassIndexBits;
        HighPassIndexBits = source.HighPassIndexBits;
    }

    public int GetDc(int component) => _dc[component];

    public int GetLowPass(int component, int index) => _lowPass[(component * MaxCount) + index];

    public int GetHighPass(int component, int index) => _highPass[(component * MaxCount) + index];

    public void ReadDc(JpegXrBitReader reader)
    {
        ReadIndexes(reader, _dcIndexes, 1, 0);
        for (var i = 0; i < _componentCount; i++)
        {
            _dc[i] = GetQuantizer(_dcIndexes[i], isChroma: i > 0);
        }
    }

    /// <summary>Sets the quantization parameters of each component, which every macroblock uses.</summary>
    /// <param name="lowFrequency">The parameter of the DC and low-pass coefficients of each component.</param>
    /// <param name="highPass">The parameter of the high-pass coefficients of each component.</param>
    public void Set(ReadOnlySpan<byte> lowFrequency, ReadOnlySpan<byte> highPass)
    {
        for (var i = 0; i < _componentCount; i++)
        {
            _dcIndexes[i] = lowFrequency[i];
            _dc[i] = GetQuantizer(lowFrequency[i], isChroma: i > 0);
            _lowPassIndexes[i * MaxCount] = lowFrequency[i];
            _lowPass[i * MaxCount] = _dc[i];
            _highPass[i * MaxCount] = GetQuantizer(highPass[i], isChroma: false);
        }
    }

    /// <summary>Writes the parameter of a band for each component, all different.</summary>
    public static void WriteIndexes(JpegXrBitstreamWriter writer, ReadOnlySpan<byte> indexes)
    {
        if (indexes.Length > 1)
        {
            writer.Write(2, 2);
        }

        foreach (var index in indexes)
        {
            writer.Write(index, 8);
        }
    }

    public void UseDcForLowPass()
    {
        for (var i = 0; i < _componentCount; i++)
        {
            _lowPassIndexes[i * MaxCount] = _dcIndexes[i];
        }

        SetLowPass(1, isStored: false);
    }

    public void ReadLowPass(JpegXrBitReader reader, int count)
    {
        for (var i = 0; i < count; i++)
        {
            ReadIndexes(reader, _lowPassIndexes, MaxCount, i);
        }

        SetLowPass(count, isStored: true);
    }

    public void UseLowPassForHighPass()
    {
        // jxrlib copies the low-pass factors, whose scale differs for the chroma of a scaled image: T.832 clause 9.8.3 does not
        SetHighPass(_lowPassIndexes, LowPassCount, isStored: false);
    }

    public void ReadHighPass(JpegXrBitReader reader, int count)
    {
        Span<byte> indexes = stackalloc byte[MaxCount * MaxCount];
        for (var i = 0; i < count; i++)
        {
            ReadIndexes(reader, indexes, MaxCount, i);
        }

        SetHighPass(indexes, count, isStored: true);
    }

    private void SetLowPass(int count, bool isStored)
    {
        LowPassCount = count;
        LowPassIndexBits = isStored ? GetIndexBits(count) : 0;
        for (var i = 0; i < _componentCount; i++)
        {
            for (var j = 0; j < count; j++)
            {
                _lowPass[(i * MaxCount) + j] = GetQuantizer(_lowPassIndexes[(i * MaxCount) + j], isChroma: i > 0);
            }
        }
    }

    private void SetHighPass(ReadOnlySpan<byte> indexes, int count, bool isStored)
    {
        HighPassCount = count;
        HighPassIndexBits = isStored ? GetIndexBits(count) : 0;
        for (var i = 0; i < _componentCount; i++)
        {
            for (var j = 0; j < count; j++)
            {
                _highPass[(i * MaxCount) + j] = GetQuantizer(indexes[(i * MaxCount) + j], isChroma: false);
            }
        }
    }

    private static int GetIndexBits(int count) => count switch
    {
        < 2 => 0,
        < 4 => 1,
        < 6 => 2,
        < 10 => 3,
        _ => 4,
    };

    private void ReadIndexes(JpegXrBitReader reader, Span<byte> indexes, int stride, int position)
    {
        var mode = _componentCount == 1 ? 0 : reader.Read(2);
        if (mode == 3)
            throw JpegXrFormat.Invalid("The quantizers of the JPEG XR image have a reserved mode.");

        var first = (byte)reader.Read(8);
        var second = mode == 1 ? (byte)reader.Read(8) : first;
        indexes[position] = first;
        for (var i = 1; i < _componentCount; i++)
        {
            indexes[(i * stride) + position] = mode == 2 ? (byte)reader.Read(8) : second;
        }
    }

    /// <summary>Gets the factor of a quantization parameter (T.832 clause 9.8.4).</summary>
    /// <param name="index">The quantization parameter.</param>
    /// <param name="isChroma">Whether the coefficient is a DC or low-pass one of a component other than the first, which the transform of a scaled image doubles.</param>
    private int GetQuantizer(int index, bool isChroma)
    {
        if (index == 0)
            return 1;

        if (_isScaled)
        {
            var shift = isChroma ? 0 : 1;
            return index < 16 ? index << shift : (16 + (index & 15)) << ((index >> 4) - 1 + shift);
        }

        return index switch
        {
            < 32 => (index + 3) >> 2,
            < 48 => (16 + (index & 15) + 1) >> 1 << ((index >> 4) - 2),
            _ => (16 + (index & 15)) << ((index >> 4) - 3),
        };
    }
}
