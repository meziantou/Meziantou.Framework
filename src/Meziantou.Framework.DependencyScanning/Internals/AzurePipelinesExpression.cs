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
        for (var i = 0; i < value.Length; i++)
        {
            if (GetExpressionEnd(value, i) >= 0)
                return true;
        }

        return false;
    }

    /// <summary>Gets whether a value has no other text than expressions.</summary>
    public static bool HasOnlyExpressions(string value)
    {
        for (var i = 0; i < value.Length; i++)
        {
            var end = GetExpressionEnd(value, i);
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
        for (var i = 0; i < value.Length; i++)
        {
            var end = GetExpressionEnd(value, i);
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

    private static bool IsTemplateExpression(string key)
    {
        var trimmedKey = key.AsSpan().Trim();
        return trimmedKey.StartsWith("${{", StringComparison.Ordinal) && trimmedKey.EndsWith("}}", StringComparison.Ordinal);
    }

    /// <summary>Gets the end of the expression that starts at an index, or -1 when there is none.</summary>
    private static int GetExpressionEnd(string value, int start)
    {
        if (value[start] is not '$' || start + 1 >= value.Length)
            return -1;

        var closing = value.AsSpan(start) switch
        {
            ['$', '{', '{', ..] => "}}",
            ['$', '(', ..] => ")",
            ['$', '[', ..] => "]",
            _ => null,
        };
        if (closing is null)
            return -1;

        // A runtime expression is the whole value, and it can contain an index, as in $[ variables['name'] ]
        var index = closing is "]"
            ? value.LastIndexOf(closing, StringComparison.Ordinal)
            : value.IndexOf(closing, start + 2, StringComparison.Ordinal);
        return index < start + 2 ? -1 : index + closing.Length;
    }
}
