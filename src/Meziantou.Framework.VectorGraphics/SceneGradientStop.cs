using System.Runtime.InteropServices;

namespace Meziantou.Framework.VectorGraphics;

/// <summary>A color stop of a gradient.</summary>
/// <param name="Offset">The position of the stop along the gradient, from 0 to 1. An offset less than the one of the stop before it is the same as that one.</param>
/// <param name="Color">The color at the stop.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct SceneGradientStop(double Offset, SceneColor Color);
