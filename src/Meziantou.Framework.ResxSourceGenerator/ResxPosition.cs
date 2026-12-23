using System.Runtime.InteropServices;

namespace Meziantou.Framework.ResxSourceGenerator;

/// <param name="Line">The number of the line, from 1.</param>
/// <param name="Column">The number of the column, from 1.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct ResxPosition(int Line, int Column);
