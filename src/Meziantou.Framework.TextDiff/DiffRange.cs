using System.Runtime.InteropServices;

namespace Meziantou.Framework;

/// <summary>A region of each side left to diff: the chunks from the start index to the end index (excluded).</summary>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct DiffRange(int LeftStart, int LeftEnd, int RightStart, int RightEnd)
{
    /// <summary>Gets a value indicating whether both sides hold a chunk: a region with an empty side has nothing to match.</summary>
    public bool HasChunksOnBothSides => LeftStart < LeftEnd && RightStart < RightEnd;
}
