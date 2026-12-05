using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Meziantou.Framework;

/// <summary>The tables of the generated files (<c>Data/*.bin</c>), as byte literals.</summary>
/// <remarks>
/// <para>
/// The build generates a member of this class for each file of <c>Data</c>, with the <c>EmbeddedConstant</c> items and
/// the task of Meziantou.Framework.EmbeddedConstantsGenerator (see the project file): the files stay binary in the
/// repository, and the generated source, a few megabytes, only lives in the intermediate directory.
/// </para>
/// <para>
/// A byte literal is data of the image of the assembly: a table is a span over memory that is already there, and
/// nothing is copied, parsed or allocated. A generated class keeps the address of its literal in a
/// <see langword="static"/> <see langword="readonly"/> field, which the optimizing JIT compiler reads as a constant, and
/// the offset and the length of every table are constants of the generated code, so a lookup compiles to a read at a
/// constant address. The trimmer and Native AOT remove the literals of the classes that an application does not use,
/// which they cannot do with embedded resources.
/// </para>
/// <para>
/// The files are not compressed. The package, and the files that a Blazor WebAssembly application downloads, are
/// compressed as a whole, which compresses the tables better than a compression of each file would, as data that is
/// already compressed does not compress again. A table read in place takes no memory of the managed heap, the pages of
/// the assembly that hold it are only loaded when it is read, and the operating system can share and discard them.
/// </para>
/// </remarks>
internal static partial class UnicodeData
{
    /// <summary>Gets the address of a literal of this class.</summary>
    /// <param name="data">The literal, a member of this class.</param>
    /// <returns>The address of the first byte of the literal, valid for the lifetime of the program.</returns>
    /// <remarks>
    /// A generated class keeps the address in a <see langword="static"/> <see langword="readonly"/> field, which the
    /// optimizing JIT compiler reads as a constant, and reads a table with <see cref="GetSpan(nint, int)"/>. A getter
    /// that slices the literal itself is made of more nested calls: the large methods that read many tables, such as the
    /// line breaking or the decomposition of the normalization, then run out of inlining budget and stop inlining some of
    /// their callees.
    /// </remarks>
    public static nint GetAddress(ReadOnlySpan<byte> data)
    {
        // The literal is data of the image of the assembly, which is never moved nor unloaded.
        return unsafe((nint)Unsafe.AsPointer(ref MemoryMarshal.GetReference(data)));
    }

    /// <summary>Gets a span over a table of a literal of this class.</summary>
    /// <param name="address">The address of the table, from <see cref="GetAddress(ReadOnlySpan{byte})"/>, plus the offset of the table.</param>
    /// <param name="length">The length of the table.</param>
    /// <returns>A span over the table.</returns>
    /// <remarks>
    /// Only the generated code calls this method, with the address that <see cref="GetAddress(ReadOnlySpan{byte})"/>
    /// returned for a literal, plus the offset of a table, and the length of the table, which the generator computed from
    /// the literal: the span is within it.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ReadOnlySpan<byte> GetSpan(nint address, int length)
    {
        // The generator computed the address and the length from the literal: the table is within it.
        return unsafe(new ReadOnlySpan<byte>((void*)address, length));
    }
}
