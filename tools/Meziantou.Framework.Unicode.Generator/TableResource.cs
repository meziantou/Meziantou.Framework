#pragma warning disable MA0047 // Declare types in namespaces
#pragma warning disable MA0048 // File name must match type name
using System.Text.RegularExpressions;
using Meziantou.Framework;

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
    /// <param name="detectText"><see langword="true"/> to write a table of texts as a UTF-8 string literal. Most tables are numbers, and some of them look like a text.</param>
    /// <remarks>
    /// The getter is marked for aggressive inlining, so that a large method that reads many tables, such as the line
    /// breaking or the decomposition of the normalization, does not run out of inlining budget and call some of them.
    /// </remarks>
    public string AddProperty(string declaration, byte[] bytes, string indentation = "    ", bool detectText = false)
    {
        var tableName = declaration[(declaration.LastIndexOf(' ', StringComparison.Ordinal) + 1)..];
        if (!_tableNames.Add(tableName))
            throw new ArgumentException("The table already exists: " + tableName, nameof(declaration));

        Length += bytes.Length;
        var sb = new StringBuilder();
        sb.Append(indentation).Append(declaration).Append('\n');
        sb.Append(indentation).Append("{\n");
        sb.Append(indentation).Append("    [MethodImpl(MethodImplOptions.AggressiveInlining)]\n");
        sb.Append(indentation).Append("    get =>");
        CSharpByteLiteral.AppendExpression(sb, bytes, indentation + "    ", BytesPerLine, detectText);
        sb.Append(";\n");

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
            var text = match.Groups["text"];
            if (text.Success)
            {
                tables[match.Groups["name"].Value] = ReadUtf8Literals(text.Value);
                continue;
            }

            var bytes = new List<byte>();
            foreach (Match value in ByteRegex().Matches(match.Groups["data"].Value))
            {
                bytes.Add(byte.Parse(value.Groups["value"].ValueSpan, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture));
            }

            tables[match.Groups["name"].Value] = [.. bytes];
        }

        return tables;
    }

    // Reads the escape sequences that CSharpByteLiteral writes
    private static byte[] ReadUtf8Literals(string literals)
    {
        var sb = new StringBuilder();
        foreach (Match literal in Utf8LiteralRegex().Matches(literals))
        {
            var value = literal.Groups["value"].Value;
            for (var i = 0; i < value.Length; i++)
            {
                if (value[i] is not '\\')
                {
                    sb.Append(value[i]);
                    continue;
                }

                i++;
                switch (value[i])
                {
                    case 'u':
                        sb.Append((char)ushort.Parse(value.AsSpan(i + 1, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture));
                        i += 4;
                        break;

                    default:
                        sb.Append(value[i] switch
                        {
                            '0' => '\0',
                            'a' => '\a',
                            'b' => '\b',
                            'f' => '\f',
                            'n' => '\n',
                            'r' => '\r',
                            't' => '\t',
                            'v' => '\v',
                            '"' or '\\' => value[i],
                            _ => throw new InvalidOperationException("Unknown escape sequence: \\" + value[i]),
                        });
                        break;
                }
            }
        }

        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    [GeneratedRegex(@"ReadOnlySpan<byte> (?<name>\w+)\s*\{\s*\[MethodImpl\(MethodImplOptions\.AggressiveInlining\)\]\s*get =>\s*(\[(?<data>[^\]]*)\]|(?<text>""(?>([^""\\\n]|\\.)*)""u8(\s*\+\s*""(?>([^""\\\n]|\\.)*)""u8)*));", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex TableRegex();

    [GeneratedRegex(@"""(?<value>(?>([^""\\\n]|\\.)*))""u8", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex Utf8LiteralRegex();

    [GeneratedRegex(@"0x(?<value>[0-9A-F]{2}),", RegexOptions.None, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex ByteRegex();
}
