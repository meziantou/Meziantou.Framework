using System.Runtime.InteropServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>The color transform of the DNG pipeline: the camera values of a pixel, clipped to the camera white, to the RGB values of the output (<see cref="DngColorProfile"/>).</summary>
internal sealed class DngColorTransform
{
    private readonly double[] _matrix;
    private readonly double[] _white;

    public DngColorTransform(DngMatrix matrix, double[] white)
    {
        _matrix = new double[matrix.Rows * matrix.Columns];
        matrix.CopyTo(_matrix);
        _white = white;
    }

    /// <summary>Transforms the first pixels of a row of stage 3.</summary>
    /// <param name="source">The samples of the pixels, and the ones after them.</param>
    /// <param name="destination">The pixels: <see cref="PixelFormat.RgbaFloat"/>.</param>
    public void Apply(ReadOnlySpan<float> source, Span<byte> destination)
    {
        var row = unsafe(MemoryMarshal.Cast<byte, float>(destination));
        ReadOnlySpan<double> m = _matrix;
        ReadOnlySpan<double> white = _white;
        var planes = white.Length;
        for (var i = 0; i < row.Length / 4; i++)
        {
            var pixel = source.Slice(i * planes, planes);
            for (var channel = 0; channel < 3; channel++)
            {
                var sum = 0.0;
                for (var plane = 0; plane < planes; plane++)
                {
                    sum += m[(channel * planes) + plane] * Math.Min(pixel[plane], white[plane]);
                }

                row[(i * 4) + channel] = (float)sum;
            }

            row[(i * 4) + 3] = 1;
        }
    }
}
