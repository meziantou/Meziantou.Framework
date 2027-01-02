using System.Runtime.InteropServices;

namespace Meziantou.Framework.FileConversionTool.Xps;

/// <summary>A segment of a figure, from the end of the previous one: a line to the end point, or a cubic Bézier curve.</summary>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct XpsSegment(bool IsCurve, double X1, double Y1, double X2, double Y2, double X, double Y, bool IsStroked);
