using Meziantou.Framework.DependencyScanning.Locations;
using Meziantou.Framework.Yaml;
using Meziantou.Framework.Yaml.Nodes;

namespace Meziantou.Framework.DependencyScanning.Internals;

internal static class YamlParserUtilities
{
    // Merges can nest, but no file a scanner reads nests more than a few of them
    private const int MaxMergeDepth = 16;

    /// <summary>Parses the file, or returns <see langword="null"/> when it is not valid YAML or when <paramref name="shouldParse"/> rejects its text.</summary>
    /// <param name="context">The context of the scanned file.</param>
    /// <param name="shouldParse">Determines from the text of the file whether it is parsed.</param>
    /// <param name="reportInvalidFile">
    /// Whether a file that is not valid YAML is reported to the callback of the scan. It must be <see langword="false"/> when
    /// the scanner reads files whose name does not tell what they are, such as the <c>.yaml</c> templates of a Helm chart, which are not valid YAML.
    /// </param>
    public static YamlFile? LoadYamlFile(ScanFileContext context, Func<string, bool>? shouldParse = null, bool reportInvalidFile = true)
    {
        using var textReader = new StreamReader(context.Content, leaveOpen: true);
        var text = textReader.ReadToEnd();
        if (shouldParse is not null && !shouldParse(text))
            return null;

        try
        {
            var stream = YamlStream.Load(new StringReader(text));
            return new YamlFile(context, text, stream);
        }
        catch (YamlException ex)
        {
            if (reportInvalidFile)
            {
                context.ReportInvalidFile(ex);
            }

            return null;
        }
    }

    public static YamlNode? GetProperty(YamlNode? node, string propertyName, StringComparison stringComparison)
    {
        if (node is YamlMapping mapping)
        {
            foreach (var child in mapping)
            {
                if (child.Key is YamlValue scalar && string.Equals(scalar.Value, propertyName, stringComparison))
                    return child.Value;
            }
        }

        return null;
    }

    /// <summary>Gets the properties of a mapping, including the ones of the mappings it merges with the <c>&lt;&lt;</c> key. A key of the mapping wins over a merged one, and the first merged mapping over the next ones.</summary>
    /// <remarks>https://yaml.org/type/merge.html</remarks>
    public static List<KeyValuePair<string, YamlNode?>> GetMergedProperties(YamlNode? node)
    {
        var result = new List<KeyValuePair<string, YamlNode?>>();
        AddProperties(node, new HashSet<string>(StringComparer.Ordinal), depth: 0);
        return result;

        void AddProperties(YamlNode? node, HashSet<string> names, int depth)
        {
            if (node is not YamlMapping mapping || depth > MaxMergeDepth)
                return;

            foreach (var child in mapping)
            {
                if (child.Key is YamlValue key && !IsMergeKey(key) && names.Add(key.Value))
                {
                    result.Add(new(key.Value, child.Value));
                }
            }

            foreach (var child in mapping)
            {
                if (child.Key is not YamlValue key || !IsMergeKey(key))
                    continue;

                if (child.Value is YamlSequence sequence)
                {
                    foreach (var item in sequence)
                    {
                        AddProperties(item, names, depth + 1);
                    }
                }
                else
                {
                    AddProperties(child.Value, names, depth + 1);
                }
            }
        }

        static bool IsMergeKey(YamlValue key) => key.Value is "<<" && key.Scalar.Style is ScalarStyle.Plain;
    }

    /// <summary>Gets a property of a mapping, or of the mappings it merges with the <c>&lt;&lt;</c> key. See <see cref="GetMergedProperties"/>.</summary>
    public static YamlNode? GetMergedProperty(YamlNode? node, string propertyName)
    {
        foreach (var (name, value) in GetMergedProperties(node))
        {
            if (name == propertyName)
                return value;
        }

        return null;
    }

    public static string? GetScalarValue(YamlNode? node)
    {
        if (node is YamlValue scalar)
            return scalar.Value;

        return null;
    }

    internal sealed class YamlFile
    {
        private readonly ScanFileContext _context;
        private readonly string _text;
        private readonly HashSet<int> _reportedScalars = [];
        private readonly HashSet<(int First, int Second)> _reportedPairs = [];

        public YamlFile(ScanFileContext context, string text, YamlStream stream)
        {
            _context = context;
            _text = text;
            Stream = stream;
        }

        public ScanFileContext Context => _context;

        public YamlStream Stream { get; }

        /// <summary>
        /// Aliases (<c>*name</c>) are expanded as copies of the anchored node that keep its source marks.
        /// Returns <see langword="false"/> when a scalar at the same source position was already reported, so the anchored node is reported once.
        /// </summary>
        public bool TryMarkAsReported(YamlNode? node)
        {
            if (node is not YamlValue scalar)
                return true;

            return _reportedScalars.Add(scalar.Scalar.Start.Index);
        }

        /// <summary>
        /// Identifies a dependency by the source positions of two nodes, when a single one can be shared by several dependencies,
        /// such as the version of <c>react: &amp;v 1.0.0</c> and <c>react-dom: *v</c>.
        /// Returns <see langword="false"/> when a dependency at the same positions was already reported, such as with an alias of the node that contains both.
        /// </summary>
        public bool TryMarkAsReported(YamlNode first, YamlNode? second)
        {
            return _reportedPairs.Add((GetStart(first), GetStart(second)));

            static int GetStart(YamlNode? node) => node switch
            {
                YamlValue scalar => scalar.Scalar.Start.Index,
                YamlMapping mapping => mapping.MappingStart.Start.Index,
                _ => -1,
            };
        }

        public void ReportDependencyWithSeparator(DependencyScanner scanner, YamlNode? node, DependencyType dependencyType, char versionSeparator)
        {
            // An empty value, such as "uses:" without a value, references nothing
            var value = GetScalarValue(node);
            if (string.IsNullOrEmpty(value) || !TryMarkAsReported(node))
                return;

            var index = value.IndexOf(versionSeparator, StringComparison.Ordinal);
            if (index < 0)
            {
                _context.ReportDependency(scanner, name: value, version: null, dependencyType, nameLocation: GetLocation(node), versionLocation: null);
            }
            else
            {
                _context.ReportDependency(
                    scanner,
                    name: value[..index],
                    version: value[(index + 1)..],
                    dependencyType,
                    nameLocation: GetLocation(node, start: 0, length: index),
                    versionLocation: GetLocation(node, start: index + 1, length: value.Length - index - 1));
            }
        }

        /// <summary>Reports a Docker image. When <paramref name="requireQualifiedReference"/> is <see langword="true"/>, a value that could be another kind of name (an alias or an expression) is skipped.</summary>
        public void ReportDockerImage(DependencyScanner scanner, YamlNode? node, int prefixLength = 0, bool requireQualifiedReference = false)
        {
            var value = GetScalarValue(node);
            if (value is null || value.Length <= prefixLength)
                return;

            if (requireQualifiedReference && (!DockerImageReference.TryParse(value[prefixLength..], out var reference) || !reference.IsQualified))
                return;

            if (!TryMarkAsReported(node))
                return;

            DockerImageReference.Report(scanner, _context, value[prefixLength..], (start, length) => GetLocation(node, prefixLength + start, length));
        }

        /// <summary>
        /// Gets the location of a range of a scalar value. The location is only updatable when the source text of the scalar is exactly its value,
        /// that is non-empty plain scalars and quoted scalars without escape sequences that fit on one line. Block scalars, escaped or multi-line scalars
        /// get a <see cref="NonUpdatableLocation"/>, as offsets in the value do not map to offsets in the file.
        /// </summary>
        public Location? GetLocation(YamlNode? node, int start = 0, int? length = null)
        {
            if (node is not YamlValue scalar)
                return null;

            var value = scalar.Value;
            length ??= Math.Max(0, value.Length - start);

            var scalarEvent = scalar.Scalar;
            var end = scalarEvent.End;
            var endOfValue = end.Index;
            switch (scalarEvent.Style)
            {
                // An empty plain scalar has no source text: its mark is the position of the next token, which can be on the next line,
                // or on the line after the last one at the end of a file without a final line break
                case ScalarStyle.Plain when value.Length is 0:
                    return new NonUpdatableLocation(_context);

                case ScalarStyle.Plain:
                    break;

                case ScalarStyle.SingleQuoted or ScalarStyle.DoubleQuoted:
                    var quote = scalarEvent.Style is ScalarStyle.SingleQuoted ? '\'' : '"';
                    endOfValue--;
                    if (endOfValue < 0 || endOfValue >= _text.Length || _text[endOfValue] != quote)
                        return new NonUpdatableLocation(_context);

                    break;

                default:
                    return new NonUpdatableLocation(_context);
            }

            // The start mark may include node properties (anchor, tag), so the value is located from the end mark
            var startOfValue = endOfValue - value.Length;
            if (startOfValue < scalarEvent.Start.Index || startOfValue < 0 || endOfValue > _text.Length || !_text.AsSpan(startOfValue, value.Length).SequenceEqual(value))
                return new NonUpdatableLocation(_context);

            // The column is computed from the end mark, which is only valid when the value is on the line of the end mark
            if (value.AsSpan().ContainsAny('\r', '\n'))
                return new NonUpdatableLocation(_context);

            var column = end.Column - (end.Index - startOfValue) + 1 + start;
            if (column < 1)
                return new NonUpdatableLocation(_context);

            return new TextLocation(_context.FileSystem, _context.FullPath, end.Line + 1, column, length.Value);
        }
    }
}
