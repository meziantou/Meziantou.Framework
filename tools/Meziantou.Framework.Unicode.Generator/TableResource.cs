#pragma warning disable MA0047 // Declare types in namespaces
#pragma warning disable MA0048 // File name must match type name
using Meziantou.Framework;

/// <summary>Collects the tables of a generated class into a file of <c>src/Meziantou.Framework.Unicode/Data</c>.</summary>
/// <remarks>
/// The build of the library compiles each file into a byte literal, a member of <c>UnicodeData</c> (see the project file
/// and <c>UnicodeData.cs</c>), and a table is a span at a constant offset of its address. The files are not
/// compressed: the package and the files that Blazor WebAssembly downloads are compressed as a whole, which compresses
/// the tables better than a compression of each file, and a table read in place takes no memory of the managed heap.
/// </remarks>
internal sealed class TableResource
{
    private const string Extension = ".bin";

    private readonly List<byte> _data = [];

    /// <param name="fileName">The name of the file, in <c>src/Meziantou.Framework.Unicode/Data</c>, with the <c>.bin</c> extension.</param>
    /// <param name="fieldName">The name of the field of the generated class that holds the address of the content.</param>
    public TableResource(string fileName, string fieldName = "Data")
    {
        if (!fileName.EndsWith(Extension, StringComparison.Ordinal))
            throw new ArgumentException("The file must be a .bin file: " + fileName, nameof(fileName));

        FileName = fileName;
        FieldName = fieldName;
        MemberName = GetMemberName(fileName);
    }

    public string FileName { get; }

    public string FieldName { get; }

    /// <summary>Gets the name of the member of <c>UnicodeData</c> that the build generates for the file.</summary>
    public string MemberName { get; }

    /// <summary>Gets the size of each table, for the header of the generated file.</summary>
    public List<(string Name, int Bytes)> Sizes { get; } = [];

    public int Length => _data.Count;

    /// <summary>Adds a table and gets the C# expression of a span over it.</summary>
    /// <remarks>The class that reads a table should use <see cref="AddProperty"/>.</remarks>
    public string Add(ReadOnlySpan<byte> bytes)
    {
        var offset = _data.Count;
        _data.AddRange(bytes);
        var address = offset == 0 ? FieldName : string.Create(CultureInfo.InvariantCulture, $"{FieldName} + {offset}");
        return string.Create(CultureInfo.InvariantCulture, $"UnicodeData.GetSpan({address}, {bytes.Length})");
    }

    /// <summary>Adds a table and gets the declaration of a property that returns a span over it.</summary>
    /// <param name="declaration">The modifiers, the type and the name of the property, such as <c>private static ReadOnlySpan&lt;byte&gt; Table</c>.</param>
    /// <param name="bytes">The table.</param>
    /// <param name="indentation">The indentation of the members of the class.</param>
    /// <remarks>
    /// The getter is marked for aggressive inlining. Without it, it can be too large for the JIT compiler to always inline
    /// it, and a large method that reads many tables, such as the decomposition of the normalization, can run out of
    /// inlining budget and call some of them: that made NFKD 8% slower.
    /// </remarks>
    public string AddProperty(string declaration, ReadOnlySpan<byte> bytes, string indentation = "    ")
    {
        var expression = Add(bytes);
        return $$"""
            {{indentation}}{{declaration}}
            {{indentation}}{
            {{indentation}}    [MethodImpl(MethodImplOptions.AggressiveInlining)]
            {{indentation}}    get => {{expression}};
            {{indentation}}}
            """;
    }

    /// <summary>Gets the declaration of the field that holds the address of the content, for the body of the generated class.</summary>
    /// <param name="indentation">The indentation of the members of the class.</param>
    public string GetDeclaration(string indentation = "    ")
    {
        return string.Create(CultureInfo.InvariantCulture, $$"""
            {{indentation}}// The tables are read in place from UnicodeData.{{MemberName}}, which the build generates from Data/{{FileName}}, see UnicodeData.
            {{indentation}}private static readonly nint {{FieldName}} = UnicodeData.GetAddress(UnicodeData.{{MemberName}});
            """);
    }

    public byte[] ToArray() => [.. _data];

    /// <summary>Writes the file when its content changed.</summary>
    /// <returns><see langword="true"/> when the file was written.</returns>
    public async Task<bool> WriteAsync(FullPath directory)
    {
        var path = directory / FileName;
        var content = ToArray();
        var existing = await ReadAsync(path);
        if (existing is not null && existing.AsSpan().SequenceEqual(content))
            return false;

        path.CreateParentDirectory();
        await File.WriteAllBytesAsync(path, content);
        return true;
    }

    /// <summary>Reads the content of a file written by <see cref="WriteAsync"/>.</summary>
    /// <returns>The content, or <see langword="null"/> when the file does not exist.</returns>
    public static async Task<byte[]?> ReadAsync(FullPath path)
    {
        if (!File.Exists(path))
            return null;

        return await File.ReadAllBytesAsync(path);
    }

    /// <summary>Gets the name of the member that the build generates for a file: the <c>Name</c> metadata of its
    /// <c>EmbeddedConstant</c> item is the name of the file without its extension, which the task turns into an identifier
    /// by removing the dots and capitalizing what follows them, and the task adds the <c>Bytes</c> suffix.</summary>
    private static string GetMemberName(string fileName)
    {
        var parts = fileName[..^Extension.Length].Split('.');
        return string.Concat(parts.Select(part => char.ToUpperInvariant(part[0]) + part[1..])) + "Bytes";
    }
}
