using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Meziantou.Framework.Yaml;
using Meziantou.Framework.Yaml.Nodes;

namespace Meziantou.Framework.Mermaid.Internals;

/// <summary>The text being parsed, with its positions, its warnings and its limits.</summary>
internal sealed partial class ParseContext
{
    /// <summary>The largest number of nodes that the blocks of a text whose YAML has aliases can create together.</summary>
    private const int MaxAliasedYamlNodes = 10_000;

    private readonly List<int> _lineStarts = [0];
    private readonly Dictionary<ICollection<string>, HashSet<string>> _classes = new(ReferenceEqualityComparer.Instance);
    private int _remainingYamlNodes = MaxAliasedYamlNodes;
    private int _classAssignments;

    public ParseContext(string text, MermaidParseOptions options)
    {
        Text = text;
        Options = options;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                _lineStarts.Add(i + 1);
            }
        }
    }

    /// <summary>Gets the text, its line endings normalized, with the front matter, the directives and the comments replaced by spaces.</summary>
    public string Text { get; set; }

    public MermaidParseOptions Options { get; }

    public List<MermaidWarning> Warnings { get; } = [];

    public MermaidConfiguration Configuration { get; } = new();

    public string? Title { get; set; }

    public (int Line, int Column) GetPosition(int offset)
    {
        offset = Math.Clamp(offset, 0, Text.Length);
        var index = _lineStarts.BinarySearch(offset);
        if (index < 0)
        {
            index = ~index - 1;
        }

        return (index + 1, offset - _lineStarts[index] + 1);
    }

    /// <summary>
    /// Assigns a class to an element, unless it already has it. The number of assignments of a text is limited, since a
    /// statement assigns each of its classes to each of its elements.
    /// </summary>
    /// <param name="target">The classes of the element.</param>
    /// <param name="name">The name of the class.</param>
    /// <param name="offset">The position of the statement.</param>
    public void AssignClass(ICollection<string> target, string name, int offset)
    {
        var maximum = Math.Max(1000L, Options.MaxNodes * 20L);
        if (++_classAssignments > maximum)
            throw Error(offset, $"The diagram assigns classes more than {maximum} times.");

        if (!_classes.TryGetValue(target, out var assigned))
        {
            assigned = new HashSet<string>(target, StringComparer.Ordinal);
            _classes.Add(target, assigned);
        }

        if (assigned.Add(name))
        {
            target.Add(name);
        }
    }

    /// <summary>
    /// Reads a YAML text as dictionaries, lists and strings. The blocks of a text share one limit of the nodes that the
    /// aliases create: a text has as many blocks as it wants.
    /// </summary>
    /// <param name="yaml">The YAML text.</param>
    /// <param name="value">The value, when the method returns <see langword="true"/>.</param>
    /// <param name="error">The reason why the text is not valid, without its position, when the method returns <see langword="false"/>.</param>
    /// <returns><see langword="true"/> when the text is valid.</returns>
    public bool TryReadYaml(string yaml, out object? value, [NotNullWhen(false)] out string? error)
    {
        value = null;
        error = null;
        try
        {
            var hasAliases = yaml.Contains('*', StringComparison.Ordinal);
            var options = new YamlSerializerOptions { AllowAliases = _remainingYamlNodes > 0, MaxAliasExpansionNodeCount = Math.Max(1, _remainingYamlNodes) };
            var stream = YamlStream.Load(new StringReader(yaml), options);
            if (stream.Count is 0)
                return true;

            if (hasAliases)
            {
                _remainingYamlNodes -= CountNodes(stream[0].Contents);
            }

            value = MermaidConfiguration.FromYaml(stream[0].Contents);
            return true;
        }
        catch (Exception exception) when (exception is YamlException or InvalidOperationException or ArgumentException or FormatException or OverflowException or InvalidCastException or NotSupportedException or KeyNotFoundException)
        {
            // The position in the YAML is not a position in the text
            error = exception is YamlException ? YamlPosition().Replace(exception.Message, string.Empty) : exception.Message;
            return false;
        }
    }

    [GeneratedRegex(@"^\(Lin: [^()]*\) - \(Lin: [^()]*\): ", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex YamlPosition();

    private static int CountNodes(YamlNode? node) => node switch
    {
        YamlMapping mapping => 1 + mapping.Sum(item => CountNodes(item.Key) + CountNodes(item.Value)),
        YamlSequence sequence => 1 + sequence.Sum(CountNodes),
        _ => 1,
    };

    public MermaidParseException Error(int offset, string message)
    {
        var (line, column) = GetPosition(offset);
        return new MermaidParseException(new MermaidParseError(message, line, column));
    }

    public void Warn(int offset, string message)
    {
        var (line, column) = GetPosition(offset);
        if (Warnings.Count < 1000)
        {
            Warnings.Add(new MermaidWarning(message, line, column));
        }
    }
}
