using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Meziantou.Framework;

/// <summary>Reads the tables of the generated files out of the embedded resources of the assembly (<c>Data/*</c>).</summary>
/// <remarks>
/// <para>
/// A resource is read in place: the runtime maps the resources with the image of the assembly, so a table is a span over
/// memory that is already there, and nothing is copied, parsed or allocated. A generated class keeps the address in a
/// <see langword="static"/> <see langword="readonly"/> field, which the optimizing JIT compiler reads as a constant, and
/// the length of every table is a constant of the generated code, so a lookup compiles to the same code as a lookup in a
/// table of the source code.
/// </para>
/// <para>
/// The resources are not compressed. The package, and the files that a Blazor WebAssembly application downloads, are
/// compressed as a whole, which compresses the tables better than a compression of each resource would, as data that
/// is already compressed does not compress again. A table read in place takes no memory of the managed heap, the pages
/// of the assembly that hold it are only loaded when it is read, and the operating system can share and discard them.
/// </para>
/// </remarks>
internal static class UnicodeResources
{
    private const string ResourcePrefix = "Meziantou.Framework.Unicode.";

    /// <summary>Gets the address of a resource that is read in place.</summary>
    /// <param name="name">The name of the file of the resource, such as <c>UnicodeTables.bin</c>.</param>
    /// <param name="length">The length the generated code expects.</param>
    /// <returns>The address of the first byte of the resource, valid for the lifetime of the program.</returns>
    public static nint Map(string name, int length)
    {
        using var stream = OpenResource(name, length);
        unsafe
        {
            if (stream is UnmanagedMemoryStream unmanagedStream)
                return (nint)unmanagedStream.PositionPointer;

            // The runtime returns the resources of a loaded assembly as memory it owns. In case another one does not, the
            // content is copied into memory that is never freed, as the image of an assembly is never unloaded.
            var buffer = (byte*)NativeMemory.Alloc((nuint)Math.Max(length, 1));
            stream.ReadExactly(new Span<byte>(buffer, length));
            return (nint)buffer;
        }
    }

    /// <summary>Gets a span over a table of a resource that is read in place.</summary>
    /// <param name="address">The address of the table, from <see cref="Map(string, int)"/>.</param>
    /// <param name="length">The length of the table.</param>
    /// <returns>A span over the table.</returns>
    /// <remarks>
    /// Only the generated code calls this method, with the address that <see cref="Map(string, int)"/> returned for a
    /// resource, plus the offset of a table, and the length of the table: the span is within the resource, whose length
    /// <see cref="Map(string, int)"/> checked.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ReadOnlySpan<byte> GetSpan(nint address, int length)
    {
        unsafe
        {
            return new ReadOnlySpan<byte>((void*)address, length);
        }
    }

    private static Stream OpenResource(string name, int expectedLength)
    {
        var stream = typeof(UnicodeResources).Assembly.GetManifestResourceStream(ResourcePrefix + name) ?? throw new InvalidOperationException($"The resource '{name}' is missing");
        var length = stream.Length;
        if (length != expectedLength)
        {
            stream.Dispose();
            throw new InvalidDataException($"The resource '{name}' has {length} bytes instead of {expectedLength}");
        }

        return stream;
    }
}
