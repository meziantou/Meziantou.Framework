using System.Diagnostics.CodeAnalysis;

namespace Meziantou.FileReferencer;

/// <summary>
/// The comment style of a marker: <c>[prefix] ref:[reference];[name]=[value] [suffix]</c> and <c>[prefix] endref [suffix]</c>.
/// </summary>
/// <remarks>
/// The markers are simple enough to be matched by a regular expression, because Renovate finds them this way. The tool does not
/// use one: the end of the reference is only known once the options and the suffix are read, so the time of a regular expression
/// that backtracks is cubic in the length of a line that contains many spaces.
/// </remarks>
internal sealed class MarkerSyntax
{
    private const string RegionStart = "#region";
    private const string RegionEnd = "#endregion";

    public static MarkerSyntax Semicolon { get; } = new(";");
    public static MarkerSyntax HtmlComment { get; } = new("<!--", "-->");
    public static MarkerSyntax SqlComment { get; } = new("--");
    public static MarkerSyntax Sharp { get; } = new("#");
    public static MarkerSyntax DoubleSlash { get; } = new("//");
    public static MarkerSyntax SlashStar { get; } = new("/*", "*/");
    public static MarkerSyntax CSharpRegion { get; } = new(RegionStart);

    private readonly string _prefix;
    private readonly string _suffix;

    private MarkerSyntax(string prefix, string suffix = "")
    {
        _prefix = prefix;
        _suffix = suffix;
    }

    public ReferenceMatch? MatchStart(string line)
    {
        if (!TryGetContent(line, out var content))
            return null;

        if (!TryRemovePrefix(ref content, "reference:") && !TryRemovePrefix(ref content, "ref:"))
            return null;

        if (!TryParseReference(content.ToString(), out var reference, out var options))
            return null;

        var indentation = line[..(line.Length - line.AsSpan().TrimStart().Length)];
        return ReferenceMatch.Create(reference, indentation, options);
    }

    public bool IsEnd(string line)
    {
        if (this == CSharpRegion)
            return IsRegionEnd(line);

        if (!TryGetContent(line, out var content))
            return false;

        if (!TryRemovePrefix(ref content, "endreference") && !TryRemovePrefix(ref content, "endref"))
            return false;

        // The end marker can repeat the reference and the options of the start marker
        if (content is [':', _, ..])
            return true;

        content = content.TrimStart();
        return content.IsEmpty || (content[0] == ';' && GetFirstOptionIndex(content.ToString().Split(';')) == 1);
    }

    public static bool IsRegionStart(string line)
    {
        var content = line.AsSpan().TrimStart();
        return TryRemovePrefix(ref content, RegionStart) && (content.IsEmpty || char.IsWhiteSpace(content[0]));
    }

    public static bool IsRegionEnd(string line) => line.AsSpan().TrimStart().StartsWith(RegionEnd, StringComparison.OrdinalIgnoreCase);

    /// <summary>Gets the text between the prefix and the suffix of the comment.</summary>
    private bool TryGetContent(string line, out ReadOnlySpan<char> content)
    {
        content = line.AsSpan().TrimStart();
        if (!TryRemovePrefix(ref content, _prefix))
            return false;

        if (_suffix.Length > 0)
        {
            content = content.TrimEnd();
            if (!content.EndsWith(_suffix, StringComparison.Ordinal))
                return false;

            content = content[..^_suffix.Length];
        }

        if (this == SlashStar)
        {
            // "/** ref:a.txt */"
            content = content.TrimStart('*');
        }

        content = content.TrimStart();
        return true;
    }

    private static bool TryRemovePrefix(ref ReadOnlySpan<char> value, string prefix)
    {
        if (!value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return false;

        value = value[prefix.Length..];
        return true;
    }

    /// <summary>Splits <c>reference;name1=value1;name2=value2</c>. A reference can contain semicolons, when the text that follows is not a list of options.</summary>
    private static bool TryParseReference(string content, [NotNullWhen(true)] out string? reference, [NotNullWhen(true)] out List<KeyValuePair<string, string>>? options)
    {
        reference = null;
        options = null;

        var segments = content.Split(';');
        var firstOptionIndex = GetFirstOptionIndex(segments);
        if (firstOptionIndex == 1 && segments[0].Length == 0)
        {
            if (segments.Length == 1)
                return false;

            // The reference cannot be empty
            firstOptionIndex = 2;
        }

        var text = string.Join(';', segments[..firstOptionIndex]);
        reference = text.TrimEnd();
        if (reference.Length == 0)
        {
            reference = text[..1];
        }

        options = [];
        foreach (var segment in segments.AsSpan(firstOptionIndex))
        {
            var separatorIndex = segment.IndexOf('=', StringComparison.Ordinal);
            if (separatorIndex > 0)
            {
                options.Add(new(segment[..separatorIndex].Trim(), segment[(separatorIndex + 1)..].Trim()));
            }
        }

        return true;
    }

    /// <summary>Gets the index of the first segment, after the first one, that starts a list of options that ends with the last segment.</summary>
    private static int GetFirstOptionIndex(string[] segments)
    {
        var index = segments.Length;
        while (index > 1 && (segments[index - 1].IndexOf('=', StringComparison.Ordinal) > 0 || (index == segments.Length && string.IsNullOrWhiteSpace(segments[index - 1]))))
        {
            index--;
        }

        return index;
    }
}
