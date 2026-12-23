using System.Runtime.InteropServices;

namespace Meziantou.Framework.ResxSourceGenerator;

[StructLayout(LayoutKind.Auto)]
internal readonly record struct FormatStringInfo(FormatStringKind Kind, int ArgumentCount);
