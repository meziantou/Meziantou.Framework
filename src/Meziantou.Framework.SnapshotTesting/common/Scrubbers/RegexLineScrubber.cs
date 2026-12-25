using System.CodeDom.Compiler;
using System.Text.RegularExpressions;

#if MEZIANTOU_INLINE_SNAPSHOT_TESTING
namespace Meziantou.Framework.InlineSnapshotTesting;
#else
namespace Meziantou.Framework.SnapshotTesting;
#endif

/// <summary>Removes the lines matching a regular expression, without creating a string per line.</summary>
internal sealed class RegexLineScrubber : LineScrubber
{
    private readonly Regex _regex;

    private RegexLineScrubber(Regex regex)
    {
        _regex = regex;
    }

    public static LineScrubber Create(Regex regex)
    {
        // A type deriving from Regex may come from Regex.CompileToAssembly, whose runner cannot match a span. The types that
        // the source generator writes ([GeneratedRegex]) can, and have the attribute of the generated code.
        var type = regex.GetType();
        if (type == typeof(Regex) || type.IsDefined(typeof(GeneratedCodeAttribute), inherit: false))
            return new RegexLineScrubber(regex);

        return new LineFilterScrubber(regex.IsMatch);
    }

    protected override bool TryScrubLine(ReadOnlySpan<char> line, out string? newLine)
    {
        newLine = null;
        return _regex.IsMatch(line);
    }
}
