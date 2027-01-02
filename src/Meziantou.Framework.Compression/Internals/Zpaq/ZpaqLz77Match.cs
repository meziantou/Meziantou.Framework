using System.Runtime.InteropServices;

namespace Meziantou.Framework.Compression.Internals.Zpaq;

/// <summary>A match.</summary>
/// <param name="Length">The number of bytes, without the literals, or 0 when there is no match.</param>
/// <param name="Offset">The distance of the previous occurrence.</param>
/// <param name="LiteralCount">The number of literals to write before the match.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct ZpaqLz77Match(int Length, int Offset, int LiteralCount);
