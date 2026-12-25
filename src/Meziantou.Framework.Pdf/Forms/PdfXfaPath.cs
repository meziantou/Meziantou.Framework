using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Xml;

namespace Meziantou.Framework.Pdf;

/// <summary>
/// A path to a node of the data of an XFA form: names separated by periods, each with an optional index among the
/// siblings of the same name (<c>form1.Items.Item[2].Price</c>), as the SOM expressions of the XFA specification write
/// them. The path starts at the <c>xfa:data</c> element, or at the record with <c>$record</c>.
/// </summary>
internal sealed class PdfXfaPath
{
    /// <summary>The maximum number of parts of a path.</summary>
    internal const int MaxSegments = 256;

    private const int MaxIndex = 1_000_000;

    private PdfXfaPath(bool fromRecord, IReadOnlyList<(string Name, int Index)> segments)
    {
        FromRecord = fromRecord;
        Segments = segments;
    }

    /// <summary>Gets a value indicating whether the path starts at the record: the first element of the data.</summary>
    public bool FromRecord { get; }

    public IReadOnlyList<(string Name, int Index)> Segments { get; }

    public static PdfXfaPath Parse(string path, string parameterName)
    {
        if (!TryParse(path, out var result, out var error))
            throw new ArgumentException(error, parameterName);

        return result;
    }

    public static bool TryParse(string path, [NotNullWhen(true)] out PdfXfaPath? result, [NotNullWhen(false)] out string? error)
    {
        result = null;
        var fromRecord = false;
        var text = path.AsSpan();
        if (!StripPrefix(ref text, "xfa.datasets.data") && !StripPrefix(ref text, "$data"))
        {
            fromRecord = StripPrefix(ref text, "xfa.record") || StripPrefix(ref text, "$record");
        }

        var segments = new List<(string Name, int Index)>();
        if (text.IsEmpty)
        {
            if (!fromRecord)
            {
                error = $"The XFA path '{path}' is empty";
                return false;
            }

            result = new PdfXfaPath(fromRecord, segments);
            error = null;
            return true;
        }

        foreach (var range in text.Split('.'))
        {
            var segment = text[range];
            var index = 0;
            var bracket = segment.IndexOf('[');
            if (bracket >= 0)
            {
                if (segment[^1] != ']' || !int.TryParse(segment[(bracket + 1)..^1], NumberStyles.None, CultureInfo.InvariantCulture, out index) || index > MaxIndex)
                {
                    error = $"The XFA path '{path}' has an index that is not a number: only names and indexes are supported";
                    return false;
                }

                segment = segment[..bracket];
            }

            var name = segment.ToString();
            if (!IsName(name))
            {
                error = $"The XFA path '{path}' has a part that is not a name: only names and indexes are supported";
                return false;
            }

            if (segments.Count >= MaxSegments)
            {
                error = $"The XFA path '{path}' has more than {MaxSegments} parts";
                return false;
            }

            segments.Add((name, index));
        }

        result = new PdfXfaPath(fromRecord, segments);
        error = null;
        return true;
    }

    public static PdfXfaPath Create(bool fromRecord, IEnumerable<(string Name, int Index)> segments) => new(fromRecord, [.. segments]);

    public override string ToString()
    {
        var parts = Segments.Select(segment => string.Create(CultureInfo.InvariantCulture, $"{segment.Name}[{segment.Index}]"));
        return FromRecord ? string.Join('.', parts.Prepend("$record")) : string.Join('.', parts);
    }

    private static bool StripPrefix(ref ReadOnlySpan<char> text, string prefix)
    {
        if (!text.StartsWith(prefix, StringComparison.Ordinal))
            return false;

        if (text.Length == prefix.Length)
        {
            text = default;
            return true;
        }

        if (text[prefix.Length] != '.')
            return false;

        text = text[(prefix.Length + 1)..];
        return true;
    }

    /// <summary>Gets a value indicating whether a text is a name without prefix (an NCName) of the characters of the Basic Multilingual Plane.</summary>
    internal static bool IsName(string name)
    {
        if (name.Length == 0 || !XmlConvert.IsStartNCNameChar(name[0]))
            return false;

        foreach (var c in name.AsSpan(1))
        {
            if (!XmlConvert.IsNCNameChar(c))
                return false;
        }

        return true;
    }
}
