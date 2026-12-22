using System.Globalization;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Compression.Internals.Tar;

/// <summary>A part of a sparse file that the archive stores. The rest of the file is zeros.</summary>
/// <param name="Offset">The position of the segment in the file.</param>
/// <param name="Length">The length of the segment.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct TarSparseSegment(long Offset, long Length)
{
    private const int Size = 2 * sizeof(long);

    public long End => Offset + Length;

    /// <summary>Adds a segment to the map of a sparse file.</summary>
    /// <exception cref="InvalidDataException">The map needs more memory than the limit.</exception>
    public static void Add(List<TarSparseSegment> segments, TarSparseSegment segment, long maxMemoryUsage)
    {
        if (segments.Count >= maxMemoryUsage / Size)
            throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"The map of a sparse file of the tar archive needs more than the memory limit ({maxMemoryUsage} bytes)."));

        segments.Add(segment);
    }
}
