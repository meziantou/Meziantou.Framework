using System.Runtime.InteropServices;
using Meziantou.Framework.Yaml.Nodes;
using static Meziantou.Framework.DependencyScanning.Internals.YamlParserUtilities;

namespace Meziantou.Framework.DependencyScanning.Internals;

/// <summary>
/// The properties of a mapping of an Azure Pipelines file that belong together: the ones of the mapping, or the ones that a
/// branch of an expression inserts in it. The value of a property for a branch is its own one, or the one of a parent.
/// </summary>
internal sealed class AzurePipelinesPropertyScope
{
    private readonly AzurePipelinesPropertyScope? _parent;
    private readonly Dictionary<string, YamlNode> _properties = new(StringComparer.Ordinal);

    // The first value of each property in the scope and in the branches that it contains
    private readonly Dictionary<string, YamlNode> _firstValues = new(StringComparer.Ordinal);
    private readonly Dictionary<BranchKey, AzurePipelinesPropertyScope> _branches = [];

    private AzurePipelinesPropertyScope(AzurePipelinesPropertyScope? parent)
    {
        _parent = parent;
    }

    /// <summary>Gets the scope of a mapping, followed by the ones of its branches.</summary>
    public static List<AzurePipelinesPropertyScope> Read(YamlNode? node)
    {
        var root = new AzurePipelinesPropertyScope(parent: null);
        List<AzurePipelinesPropertyScope> result = [root];
        root.AddProperties(node, result);
        return result;
    }

    /// <summary>Gets the value that the scope itself declares.</summary>
    public YamlNode? GetOwnValue(string propertyName) => _properties.GetValueOrDefault(propertyName);

    /// <summary>Gets the closest scope that declares a property: this one, or one of its parents.</summary>
    public AzurePipelinesPropertyScope? FindDeclaringScope(string propertyName)
    {
        for (var scope = this; scope is not null; scope = scope._parent)
        {
            if (scope._properties.ContainsKey(propertyName))
                return scope;
        }

        return null;
    }

    /// <summary>Gets the value of a property for this scope. When only the branches of the scope declare it, the first value is used.</summary>
    public YamlNode? GetValue(string propertyName) => FindDeclaringScope(propertyName)?.GetOwnValue(propertyName) ?? _firstValues.GetValueOrDefault(propertyName);

    private void AddProperties(YamlNode? node, List<AzurePipelinesPropertyScope> scopes)
    {
        if (node is not YamlMapping mapping)
            return;

        AzurePipelinesPropertyScope? previousBranch = null;
        foreach (var (keyNode, value) in mapping)
        {
            if (GetScalarValue(keyNode) is not { } key)
                continue;

            if (AzurePipelinesExpression.IsTemplateExpression(key))
            {
                // The properties of a branch can be split in several expressions with the same condition. An else depends on the
                // conditions before it.
                var expression = key.AsSpan().Trim()[3..^2].Trim();
                var branchKey = new BranchKey(expression.StartsWith("else", StringComparison.Ordinal) ? previousBranch : null, expression.ToString());
                if (!_branches.TryGetValue(branchKey, out var branch))
                {
                    branch = new AzurePipelinesPropertyScope(this);
                    _branches.Add(branchKey, branch);
                    scopes.Add(branch);
                }

                branch.AddProperties(value, scopes);
                previousBranch = branch;
            }
            else if (value is not null && _properties.TryAdd(key, value))
            {
                for (var scope = this; scope is not null; scope = scope._parent)
                {
                    scope._firstValues.TryAdd(key, value);
                }
            }
        }
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct BranchKey(AzurePipelinesPropertyScope? PreviousBranch, string Expression);
}
