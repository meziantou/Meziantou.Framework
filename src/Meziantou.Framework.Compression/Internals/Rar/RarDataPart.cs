using System.Runtime.InteropServices;

namespace Meziantou.Framework.Compression.Internals.Rar;

/// <summary>A part of the compressed data of an entry, in a volume.</summary>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct RarDataPart(int Volume, long Offset, long Length);
