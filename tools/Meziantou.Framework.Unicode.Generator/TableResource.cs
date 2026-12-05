#pragma warning disable MA0047 // Declare types in namespaces
#pragma warning disable MA0048 // File name must match type name
using System.Text.RegularExpressions;

/// <summary>Writes the tables of a generated class as byte literals.</summary>
/// <remarks>
/// Each table is a property that returns a byte literal, which the compiler stores in the image of the assembly: the
/// table is read in place, takes no memory of the managed heap, and the trimmer removes it when no code reads it. The
/// literals are part of the generated files, which are committed, so Source Link maps them like any other source and
/// the PDB does not embed them. The tables are not compressed: the package and the files that Blazor WebAssembly
/// downloads are compressed as a whole, which compresses the tables better than a compression of each table.
/// </remarks>
internal sealed partial class TableResource
{
    private const int BytesPerLine = 32;

    private readonly HashSet<string> _tableNames = new(StringComparer.Ordinal);

    /// <summary>Gets the size of each table, for the header of the generated file.</summary>
    public List<(string Name, int Bytes)> Sizes { get; } = [];

    public int Length { get; private set; }

    /// <summary>Adds a table and gets the declaration of a property that returns it.</summary>
    /// <param name="declaration">The modifiers, the type and the name of the property, such as <c>private static ReadOnlySpan&lt;byte&gt; Table</c>.</param>
    /// <param name="bytes">The table.</param>
    /// <param name="indentation">The indentation of the members of the class.</param>
    /// <remarks>
    /// The getter is marked for aggressive inlining, so that a large method that reads many tables, such as the line
    /// breaking or the decomposition of the normalization, does not run out of inlining budget and call some of them.
    /// </remarks>
    public string AddProperty(string declaration, ReadOnlySpan<byte> bytes, string indentation = "    ")
    {
        var tableName = declaration[(declaration.LastIndexOf(' ', StringComparison.Ordinal) + 1)..];
        if (!_tableNames.Add(tableName))
            throw new ArgumentException("The table already exists: " + tableName, nameof(declaration));

        Length += bytes.Length;
        var sb = new StringBuilder();
        sb.Append(indentation).Append(declaration).Append('\n');
        sb.Append(indentation).Append("{\n");
        sb.Append(indentation).Append("    [MethodImpl(MethodImplOptions.AggressiveInlining)]\n");
        if (bytes.IsEmpty)
        {
            sb.Append(indentation).Append("    get => [];\n");
        }
        else
        {
            sb.Append(indentation).Append("    get =>\n");
            sb.Append(indentation).Append("    [\n");
            for (var offset = 0; offset < bytes.Length; offset += BytesPerLine)
            {
                sb.Append(indentation).Append("        ");
                var line = bytes.Slice(offset, Math.Min(BytesPerLine, bytes.Length - offset));
                for (var i = 0; i < line.Length; i++)
                {
                    if (i > 0)
                    {
                        sb.Append(' ');
                    }

                    sb.Append("0x").Append(line[i].ToString("X2", CultureInfo.InvariantCulture)).Append(',');
                }

                sb.Append('\n');
            }

            sb.Append(indentation).Append("    ];\n");
        }

        sb.Append(indentation).Append('}');
        return sb.ToString();
    }

    /// <summary>Gets the comment that describes the tables, for the body of the generated class.</summary>
    /// <param name="indentation">The indentation of the members of the class.</param>
    public static string GetDeclaration(string indentation = "    ")
    {
        return $"{indentation}// The tables are byte literals, read in place from the image of the assembly. The trimmer removes the tables that no code reads.";
    }

    /// <summary>Reads the tables of a generated file written with <see cref="AddProperty"/>.</summary>
    /// <param name="source">The content of the generated file.</param>
    /// <returns>The tables, by name.</returns>
    public static Dictionary<string, byte[]> ReadTables(string source)
    {
        var tables = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (Match match in TableRegex().Matches(source))
        {
            var bytes = new List<byte>();
            foreach (Match value in ByteRegex().Matches(match.Groups["data"].Value))
            {
                bytes.Add(byte.Parse(value.Groups["value"].ValueSpan, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture));
            }

            tables[match.Groups["name"].Value] = [.. bytes];
        }

        return tables;
    }

    [GeneratedRegex(@"ReadOnlySpan<byte> (?<name>\w+)\s*\{\s*\[MethodImpl\(MethodImplOptions\.AggressiveInlining\)\]\s*get =>\s*\[(?<data>[^\]]*)\];", RegexOptions.None, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex TableRegex();

    [GeneratedRegex(@"0x(?<value>[0-9A-F]{2}),", RegexOptions.None, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex ByteRegex();
}
