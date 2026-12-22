using System.Runtime.InteropServices;

namespace Meziantou.Framework.Compression.Internals.Tar;

/// <summary>A part of a sparse file that the archive stores. The rest of the file is zeros.</summary>
/// <param name="Offset">The position of the segment in the file.</param>
/// <param name="Length">The length of the segment.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct TarSparseSegment(long Offset, long Length)
{
    public long End => Offset + Length;
}
