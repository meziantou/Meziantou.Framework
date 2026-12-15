using System.Runtime.InteropServices;

namespace Meziantou.Framework.Globalization;

/// <summary>A part of a formatted list: an item or a separator.</summary>
/// <param name="Kind">The kind of the part.</param>
/// <param name="Value">The text of the part.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct ListPart(ListPartKind Kind, string Value);
