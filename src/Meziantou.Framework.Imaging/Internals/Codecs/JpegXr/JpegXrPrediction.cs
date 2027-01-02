using System.Runtime.InteropServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>What the next macroblocks need of a component of a macroblock.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct JpegXrPrediction
{
    public int Dc;
    public int LowPassIndex;
    public int Pattern;
    public int Row0;
    public int Row1;
    public int Row2;
    public int Column0;
    public int Column1;
    public int Column2;
}
