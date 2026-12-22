using System.Collections.Immutable;

namespace Meziantou.Framework.Language.Toml;

/// <summary>The key that comes before the ones of the key/value pairs under a header, or in an inline table.</summary>
/// <remarks>
/// The pairs share it, and only build their full key when they are asked for it: a long header would otherwise be copied
/// for each pair under it.
/// </remarks>
internal sealed class TomlKeyPrefix(TomlKeyPrefix? parent, TomlKeySyntax key)
{
    /// <summary>Gets the parts of <paramref name="key"/> after the ones of <paramref name="prefix"/>.</summary>
    public static ImmutableArray<SyntaxToken> GetParts(TomlKeyPrefix? prefix, TomlKeySyntax key)
    {
        var ownParts = key.Parts;
        if (prefix is null)
            return ownParts;

        var keys = new List<ImmutableArray<SyntaxToken>> { ownParts };
        for (var current = prefix; current is not null; current = current.Parent)
        {
            keys.Add(current.Key.Parts);
        }

        var result = ImmutableArray.CreateBuilder<SyntaxToken>(keys.Sum(parts => parts.Length));
        for (var i = keys.Count - 1; i >= 0; i--)
        {
            result.AddRange(keys[i]);
        }

        return result.MoveToImmutable();
    }

    private TomlKeyPrefix? Parent { get; } = parent;
    private TomlKeySyntax Key { get; } = key;
}
