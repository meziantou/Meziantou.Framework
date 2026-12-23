using System.Runtime.InteropServices;
using Meziantou.Framework.Yaml.Nodes;
using static Meziantou.Framework.DependencyScanning.Internals.YamlParserUtilities;

namespace Meziantou.Framework.DependencyScanning.Internals;

/// <summary>Reads the expressions of Azure Pipelines, <c>${{ }}</c>, <c>$( )</c> and <c>$[ ]</c>, and the YAML nodes they insert.</summary>
/// <remarks>
/// A mapping key that is a template expression, such as <c>${{ if }}</c> or <c>${{ each }}</c>, inserts its value in the
/// parent: a list in the parent list, or properties in the parent mapping. The branches are not evaluated, so all of them are read.
/// https://learn.microsoft.com/en-us/azure/devops/pipelines/process/template-expressions?view=azure-devops&amp;WT.mc_id=DT-MVP-5003978
/// </remarks>
internal static class AzurePipelinesExpression
{
    /// <summary>Gets whether a value contains an expression.</summary>
    public static bool Contains(string value)
    {
        var finder = new ExpressionFinder(value);
        for (var i = 0; i < value.Length; i++)
        {
            if (finder.GetExpressionEnd(i) >= 0)
                return true;
        }

        return false;
    }

    /// <summary>Gets whether a value has no other text than expressions.</summary>
    public static bool HasOnlyExpressions(string value)
    {
        var finder = new ExpressionFinder(value);
        for (var i = 0; i < value.Length; i++)
        {
            var end = finder.GetExpressionEnd(i);
            if (end >= 0)
            {
                i = end - 1;
            }
            else if (!char.IsWhiteSpace(value[i]))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Finds a character that is not in an expression.</summary>
    public static int IndexOf(string value, char c)
    {
        var finder = new ExpressionFinder(value);
        for (var i = 0; i < value.Length; i++)
        {
            var end = finder.GetExpressionEnd(i);
            if (end >= 0)
            {
                i = end - 1;
            }
            else if (value[i] == c)
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>Gets the values of a property of a mapping, including the ones inserted by expressions. There can be one for each branch.</summary>
    public static List<YamlNode> GetPropertyValues(YamlNode? node, string propertyName)
    {
        var result = new List<YamlNode>();
        foreach (var (key, value) in GetProperties(node))
        {
            if (value is not null && string.Equals(key, propertyName, StringComparison.Ordinal))
            {
                result.Add(value);
            }
        }

        return result;
    }

    /// <summary>Gets the properties of a mapping, including the ones inserted by expressions.</summary>
    public static List<KeyValuePair<string, YamlNode?>> GetProperties(YamlNode? node)
    {
        var result = new List<KeyValuePair<string, YamlNode?>>();
        AddProperties(node);
        return result;

        void AddProperties(YamlNode? node)
        {
            if (node is not YamlMapping mapping)
                return;

            foreach (var (keyNode, value) in mapping)
            {
                if (GetScalarValue(keyNode) is not { } key)
                    continue;

                if (IsTemplateExpression(key))
                {
                    AddProperties(value);
                }
                else
                {
                    result.Add(new(key, value));
                }
            }
        }
    }

    /// <summary>Gets the elements of a list, including the ones inserted by expressions.</summary>
    public static List<YamlNode> GetElements(YamlNode? list)
    {
        var result = new List<YamlNode>();
        AddList(list);
        return result;

        void AddList(YamlNode? node)
        {
            if (node is YamlSequence sequence)
            {
                foreach (var element in sequence)
                {
                    if (element is null)
                        continue;

                    result.Add(element);
                    AddInsertedLists(element);
                }
            }
            else
            {
                AddInsertedLists(node);
            }
        }

        // An expression can insert a mapping in the element, whose properties are read with GetProperties, or a list next to the element
        void AddInsertedLists(YamlNode? node)
        {
            if (node is not YamlMapping mapping)
                return;

            foreach (var (keyNode, value) in mapping)
            {
                if (GetScalarValue(keyNode) is { } key && IsTemplateExpression(key))
                {
                    AddList(value);
                }
            }
        }
    }

    /// <summary>Gets whether a mapping key is an expression that inserts its value in the parent.</summary>
    public static bool IsTemplateExpression(string key)
    {
        var trimmedKey = key.AsSpan().Trim();
        return trimmedKey.StartsWith("${{", StringComparison.Ordinal) && trimmedKey.EndsWith("}}", StringComparison.Ordinal);
    }

    /// <summary>Finds the end of the expressions of a value that is read forward.</summary>
    /// <remarks>It remembers that a closing token is missing, so that a value with many unclosed expressions is read in linear time.</remarks>
    [StructLayout(LayoutKind.Auto)]
    private struct ExpressionFinder(string value)
    {
        private bool _hasNoMoreTemplateEnd;
        private bool _hasNoMoreMacroEnd;
        private int? _runtimeEnd;

        /// <summary>Gets the end of the expression that starts at an index, or -1 when there is none. The index must not be lower than the one of the previous call.</summary>
        public int GetExpressionEnd(int start)
        {
            switch (value.AsSpan(start))
            {
                case ['$', '{', '{', ..]:
                    return FindEnd(start, "}}", ref _hasNoMoreTemplateEnd);

                case ['$', '(', ..]:
                    return FindEnd(start, ")", ref _hasNoMoreMacroEnd);

                // A runtime expression is the whole value, and it can contain an index, as in $[ variables['name'] ]
                case ['$', '[', ..]:
                    _runtimeEnd ??= value.LastIndexOf("]", StringComparison.Ordinal) + 1;
                    return _runtimeEnd.Value > start + 2 ? _runtimeEnd.Value : -1;

                default:
                    return -1;
            }
        }

        private readonly int FindEnd(int start, string closing, ref bool hasNoMoreEnd)
        {
            if (hasNoMoreEnd)
                return -1;

            var index = value.IndexOf(closing, start + 2, StringComparison.Ordinal);
            hasNoMoreEnd = index < 0;
            return hasNoMoreEnd ? -1 : index + closing.Length;
        }
    }
}
