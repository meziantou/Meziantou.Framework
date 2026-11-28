using System.Runtime.InteropServices;
using Meziantou.Framework.Toml.Helpers;

namespace Meziantou.Framework.Toml;

/// <summary>
/// Options of a <see cref="Utf8TomlReader"/>.
/// </summary>
[StructLayout(LayoutKind.Auto)]
public struct Utf8TomlReaderOptions
{
    private int _maxDepth;

    /// <summary>
    /// Gets or sets the maximum nesting depth of arrays and inline tables, the root table being one level. 0 means the default of 64.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public int MaxDepth
    {
        readonly get => _maxDepth;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _maxDepth = value;
        }
    }

    /// <summary>Gets or sets how the comments are handled.</summary>
    public TomlCommentHandling CommentHandling { get; set; }

    internal readonly int EffectiveMaxDepth => TomlDepthHelper.GetEffectiveMaxDepth(_maxDepth);
}
