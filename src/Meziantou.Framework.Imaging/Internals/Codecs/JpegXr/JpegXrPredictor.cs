using System.Numerics;
using System.Runtime.CompilerServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The choice of the predictions of the coefficients and of the coded block patterns of a macroblock, from its neighbors
/// (ITU-T T.832 clauses 9.5 to 9.7 and 8.11), which the decoder and the encoder make the same way. Only the current and the previous
/// row of macroblocks are kept.
/// </summary>
/// <remarks>Ported from <c>image/sys/strPredQuant.c</c>, <c>image/decode/strPredQuantDec.c</c> and <c>image/encode/strPredQuantEnc.c</c> of jxrlib (BSD 2-Clause, see THIRD-PARTY-NOTICES.md).</remarks>
internal sealed class JpegXrPredictor
{
    private readonly JpegXrInternalColorFormat _colorFormat;
    private readonly int _componentCount;
    private readonly int _columns;
    private readonly bool _isSubsampled;
    private JpegXrPrediction[] _current;
    private JpegXrPrediction[] _previous;

    // The position of the macroblock
    private int _column;
    private bool _isLeftmost;
    private bool _isTopmost;

    /// <summary>Creates a predictor; the caller charges <see cref="GetStateLength"/> bytes before.</summary>
    public JpegXrPredictor(JpegXrInternalColorFormat colorFormat, int componentCount, int macroblockColumns)
    {
        _colorFormat = colorFormat;
        _componentCount = componentCount;
        _columns = macroblockColumns;
        _isSubsampled = colorFormat is JpegXrInternalColorFormat.Yuv420 or JpegXrInternalColorFormat.Yuv422;
        _current = new JpegXrPrediction[macroblockColumns * componentCount];
        _previous = new JpegXrPrediction[macroblockColumns * componentCount];
    }

    public static long GetStateLength(int componentCount, int macroblockColumns) => 2L * macroblockColumns * componentCount * Unsafe.SizeOf<JpegXrPrediction>();

    public void MoveTo(int column, bool isLeftmost, bool isTopmost)
    {
        _column = column;
        _isLeftmost = isLeftmost;
        _isTopmost = isTopmost;
    }

    /// <summary>Ends a row of macroblocks.</summary>
    public void EndRow() => (_current, _previous) = (_previous, _current);

    /// <summary>Gets what the macroblock on the left gives; it is not used for the first macroblock of a row of a tile.</summary>
    public ref readonly JpegXrPrediction GetLeft(int component) => ref _isLeftmost ? ref _current[0] : ref _current[(component * _columns) + _column - 1];

    /// <summary>Gets what the macroblock above gives; it is not used for the first row of a tile.</summary>
    public ref readonly JpegXrPrediction GetTop(int component) => ref _previous[(component * _columns) + _column];

    /// <summary>Gets the prediction of the DC coefficients: 0 from the left, 1 from the top, 2 from both, 3 for none.</summary>
    public int GetDcMode()
    {
        if (_isLeftmost)
            return _isTopmost ? 3 : 1;

        if (_isTopmost)
            return 0;

        var (horizontal, vertical) = GetDifferences(0);
        if (_colorFormat is not (JpegXrInternalColorFormat.Gray or JpegXrInternalColorFormat.Components))
        {
            var scale = _colorFormat switch
            {
                JpegXrInternalColorFormat.Yuv420 => 8,
                JpegXrInternalColorFormat.Yuv422 => 4,
                _ => 2,
            };
            var (horizontal1, vertical1) = GetDifferences(1);
            var (horizontal2, vertical2) = GetDifferences(2);
            horizontal = (horizontal * scale) + horizontal1 + horizontal2;
            vertical = (vertical * scale) + vertical1 + vertical2;
        }

        return GetMode(horizontal, vertical);
    }

    /// <summary>Gets the prediction of the low-pass coefficients: 0 from the left, 1 from the top, 2 for none.</summary>
    public int GetLowPassMode(int dcMode, int lowPassIndex) => dcMode switch
    {
        1 when lowPassIndex == GetTop(0).LowPassIndex => 1,
        0 when lowPassIndex == GetLeft(0).LowPassIndex => 0,
        _ => 2,
    };

    /// <summary>Gets the prediction of the high-pass coefficients: 0 from the left, 1 from the top, 2 for none (T.832 clause 9.6).</summary>
    /// <param name="levels">The 16 DC and low-pass levels of each component, without prediction.</param>
    public int GetHighPassMode(ReadOnlySpan<int> levels)
    {
        var luma = levels[..16];
        var horizontal = JpegXrTransform.Magnitude(luma[1]) + JpegXrTransform.Magnitude(luma[2]) + JpegXrTransform.Magnitude(luma[3]);
        var vertical = JpegXrTransform.Magnitude(luma[4]) + JpegXrTransform.Magnitude(luma[8]) + JpegXrTransform.Magnitude(luma[12]);
        if (_colorFormat is not (JpegXrInternalColorFormat.Gray or JpegXrInternalColorFormat.Components))
        {
            for (var i = 1; i < 3; i++)
            {
                var chroma = levels.Slice(i * 16, 16);
                horizontal += JpegXrTransform.Magnitude(chroma[1]);
                switch (_colorFormat)
                {
                    case JpegXrInternalColorFormat.Yuv420:
                        vertical += JpegXrTransform.Magnitude(chroma[2]);
                        break;
                    case JpegXrInternalColorFormat.Yuv422:
                        vertical += JpegXrTransform.Magnitude(chroma[2]) + JpegXrTransform.Magnitude(chroma[6]);
                        horizontal += JpegXrTransform.Magnitude(chroma[5]);
                        break;
                    default:
                        vertical += JpegXrTransform.Magnitude(chroma[4]);
                        break;
                }
            }
        }

        return GetMode(horizontal, vertical);
    }

    /// <summary>Keeps the DC and low-pass levels of the macroblock, without prediction.</summary>
    public void Save(ReadOnlySpan<int> levels, int lowPassIndex)
    {
        for (var i = 0; i < _componentCount; i++)
        {
            var component = levels.Slice(i * 16, 16);
            ref var prediction = ref _current[(i * _columns) + _column];
            prediction.Dc = component[0];
            prediction.LowPassIndex = lowPassIndex;
            prediction.Row0 = component[1];
            if (i == 0 || !_isSubsampled)
            {
                prediction.Row1 = component[2];
                prediction.Row2 = component[3];
                prediction.Column0 = component[4];
                prediction.Column1 = component[8];
                prediction.Column2 = component[12];
            }
            else if (_colorFormat == JpegXrInternalColorFormat.Yuv420)
            {
                prediction.Column0 = component[2];
            }
            else
            {
                prediction.Row1 = component[5];
                prediction.Column1 = component[6];
                prediction.Column2 = component[4];
            }
        }
    }

    /// <summary>Keeps the coded block patterns of the macroblock.</summary>
    public void SavePatterns(ReadOnlySpan<int> patterns)
    {
        for (var i = 0; i < _componentCount; i++)
        {
            _current[(i * _columns) + _column].Pattern = patterns[i];
        }
    }

    /// <summary>Gets the coded block patterns from their differences with the predicted ones, and updates the models.</summary>
    public void PredictPatterns(JpegXrTileContext context, ReadOnlySpan<int> differences, Span<int> patterns)
    {
        for (var i = 0; i < _componentCount; i++)
        {
            var model = i == 0 ? context.LumaPatternModel : context.ChromaPatternModel;
            var bitCount = GetPatternLength(i);
            var pattern = differences[i];
            if (model.State == 2)
            {
                pattern ^= (1 << bitCount) - 1;
            }
            else if (model.State == 0)
            {
                // The first block is predicted from its neighbor in the next macroblock, and the other ones from it
                pattern ^= GetFirstPatternBit(i, bitCount);
                pattern ^= (pattern << 1) & 0x02;
                if (bitCount == 16)
                {
                    pattern ^= (pattern << 3) & 0x10;
                    pattern ^= (pattern << 1) & 0x20;
                    pattern ^= (pattern & 0x33) << 2;
                    pattern ^= (pattern & 0xCC) << 6;
                    pattern ^= (pattern & 0x3300) << 2;
                }
                else
                {
                    pattern ^= (pattern & 0x03) << 2;
                    if (bitCount == 8)
                    {
                        pattern ^= (pattern & 0x0C) << 2;
                        pattern ^= (pattern & 0x30) << 2;
                    }
                }
            }

            patterns[i] = pattern;
            UpdateModel(model, pattern, bitCount);
        }
    }

    /// <summary>Gets the differences between coded block patterns and the predicted ones, and updates the models: the inverse of <see cref="PredictPatterns"/>.</summary>
    public void GetPatternDifferences(JpegXrTileContext context, ReadOnlySpan<int> patterns, Span<int> differences)
    {
        for (var i = 0; i < _componentCount; i++)
        {
            var model = i == 0 ? context.LumaPatternModel : context.ChromaPatternModel;
            var bitCount = GetPatternLength(i);
            var pattern = patterns[i];
            var predicted = 0;
            if (model.State == 2)
            {
                predicted = (1 << bitCount) - 1;
            }
            else if (model.State == 0)
            {
                predicted = GetFirstPatternBit(i, bitCount) | ((pattern << 1) & 0x02);
                if (bitCount == 16)
                {
                    predicted |= ((pattern << 3) & 0x10) | ((pattern << 1) & 0x20) | ((pattern & 0x33) << 2) | ((pattern & 0xCC) << 6) | ((pattern & 0x3300) << 2);
                }
                else
                {
                    predicted |= (pattern & 0x03) << 2;
                    if (bitCount == 8)
                    {
                        predicted |= ((pattern & 0x0C) << 2) | ((pattern & 0x30) << 2);
                    }
                }
            }

            differences[i] = pattern ^ predicted;
            UpdateModel(model, pattern, bitCount);
        }
    }

    private static void UpdateModel(JpegXrPatternModel model, int pattern, int bitCount) => model.Update(BitOperations.PopCount((uint)pattern & 0xFFFF) * (16 / bitCount));

    private int GetPatternLength(int component) => component == 0 || !_isSubsampled ? 16 : _colorFormat == JpegXrInternalColorFormat.Yuv420 ? 4 : 8;

    private int GetFirstPatternBit(int component, int bitCount)
    {
        var offset = (component * _columns) + _column;
        if (!_isLeftmost)
            return (_current[offset - 1].Pattern >> (bitCount == 16 ? 5 : 1)) & 1;

        return _isTopmost ? 1 : (_previous[offset].Pattern >> (bitCount == 16 ? 10 : bitCount - 2)) & 1;
    }

    private (int Horizontal, int Vertical) GetDifferences(int component)
    {
        var offset = (component * _columns) + _column;
        var topLeft = _previous[offset - 1].Dc;
        return (JpegXrTransform.Magnitude(topLeft - _current[offset - 1].Dc), JpegXrTransform.Magnitude(topLeft - _previous[offset].Dc));
    }

    private static int GetMode(int horizontal, int vertical) => horizontal * 4 < vertical ? 1 : vertical * 4 < horizontal ? 0 : 2;
}
