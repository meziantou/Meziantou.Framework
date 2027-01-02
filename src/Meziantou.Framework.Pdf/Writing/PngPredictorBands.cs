using System.Runtime.InteropServices;

namespace Meziantou.Framework.Pdf.Writing;

/// <summary>Bands of rows spread over an image, from the first row to the last one, whose compression stands for the one of the image.</summary>
/// <param name="ImageRowCount">The number of rows of the image.</param>
/// <param name="Count">The number of bands: at least 2, or 0 when the image is too small to have bands.</param>
/// <param name="RowCount">The number of rows of a band. The bands do not overlap.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct PngPredictorBands(int ImageRowCount, int Count, int RowCount)
{
    public int GetFirstRow(int band) => (int)((long)(ImageRowCount - RowCount) * band / (Count - 1));
}
