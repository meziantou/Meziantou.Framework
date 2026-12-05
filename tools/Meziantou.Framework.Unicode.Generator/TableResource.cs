#pragma warning disable MA0047 // Declare types in namespaces
#pragma warning disable MA0048 // File name must match type name
using Meziantou.Framework;

/// <summary>Collects the tables of a generated class into the files of a directory of <c>src/Meziantou.Framework.Unicode/Data</c>.</summary>
/// <remarks>
/// Each table is a file, which the build of the library compiles into a byte literal, a member of <c>UnicodeData</c>
/// (see the project file and <c>UnicodeData.cs</c>). A property of the generated class returns that literal, so the
/// trimmer removes the tables that no code reads. The files are not compressed: the package and the files that Blazor
/// WebAssembly downloads are compressed as a whole, which compresses the tables better than a compression of each
/// file, and a table read in place takes no memory of the managed heap.
/// </remarks>
internal sealed class TableResource
{
    private const string Extension = ".bin";

    private readonly List<(string Name, byte[] Bytes)> _tables = [];

    /// <param name="name">The name of the directory of the files, in <c>src/Meziantou.Framework.Unicode/Data</c>, usually the name of the generated class.</param>
    public TableResource(string name)
    {
        Name = name;
    }

    public string Name { get; }

    /// <summary>Gets the size of each table, for the header of the generated file.</summary>
    public List<(string Name, int Bytes)> Sizes { get; } = [];

    public int Length => _tables.Sum(table => table.Bytes.Length);

    /// <summary>Adds a table and gets the declaration of a property that returns it.</summary>
    /// <param name="declaration">The modifiers, the type and the name of the property, such as <c>private static ReadOnlySpan&lt;byte&gt; Table</c>. The name of the property is the name of the table.</param>
    /// <param name="bytes">The table.</param>
    /// <param name="indentation">The indentation of the members of the class.</param>
    /// <remarks>
    /// The getter is marked for aggressive inlining, so that a large method that reads many tables, such as the line
    /// breaking or the decomposition of the normalization, does not run out of inlining budget and call some of them.
    /// </remarks>
    public string AddProperty(string declaration, ReadOnlySpan<byte> bytes, string indentation = "    ")
    {
        var tableName = declaration[(declaration.LastIndexOf(' ', StringComparison.Ordinal) + 1)..];
        if (_tables.Exists(table => table.Name == tableName))
            throw new ArgumentException("The table already exists: " + tableName, nameof(declaration));

        _tables.Add((tableName, bytes.ToArray()));
        return $$"""
            {{indentation}}{{declaration}}
            {{indentation}}{
            {{indentation}}    [MethodImpl(MethodImplOptions.AggressiveInlining)]
            {{indentation}}    get => UnicodeData.{{GetMemberName(tableName)}};
            {{indentation}}}
            """;
    }

    /// <summary>Gets the comment that says where the tables are, for the body of the generated class.</summary>
    /// <param name="indentation">The indentation of the members of the class.</param>
    public string GetDeclaration(string indentation = "    ")
    {
        return $"{indentation}// The tables are byte literals of UnicodeData, which the build generates from the files of Data/{Name}, see UnicodeData.";
    }

    /// <summary>Gets the name of the member of <c>UnicodeData</c> that the build generates for a table.</summary>
    /// <remarks>
    /// The <c>Name</c> metadata of the <c>EmbeddedConstant</c> item of a file is its path without the extension, relative to
    /// <c>Data</c>, which the task turns into an identifier by removing the separators and capitalizing what follows them,
    /// and the task adds the <c>Bytes</c> suffix.
    /// </remarks>
    public string GetMemberName(string tableName) => Name + char.ToUpperInvariant(tableName[0]) + tableName[1..] + "Bytes";

    /// <summary>Writes the files whose content changed, and deletes the files of the tables that no longer exist.</summary>
    /// <returns><see langword="true"/> when a file was written or deleted.</returns>
    public async Task<bool> WriteAsync(FullPath dataDirectory)
    {
        var directory = dataDirectory / Name;
        var updated = false;
        foreach (var (tableName, bytes) in _tables)
        {
            var path = directory / (tableName + Extension);
            var existing = await ReadAsync(path);
            if (existing is not null && existing.AsSpan().SequenceEqual(bytes))
                continue;

            path.CreateParentDirectory();
            await File.WriteAllBytesAsync(path, bytes);
            updated = true;
        }

        var expected = _tables.Select(table => table.Name + Extension).ToHashSet(StringComparer.Ordinal);
        foreach (var path in Directory.EnumerateFiles(directory, "*" + Extension))
        {
            if (!expected.Contains(Path.GetFileName(path)))
            {
                File.Delete(path);
                updated = true;
            }
        }

        return updated;
    }

    /// <summary>Reads the content of a file written by <see cref="WriteAsync"/>.</summary>
    /// <returns>The content, or <see langword="null"/> when the file does not exist.</returns>
    public static async Task<byte[]?> ReadAsync(FullPath path)
    {
        if (!File.Exists(path))
            return null;

        return await File.ReadAllBytesAsync(path);
    }
}
