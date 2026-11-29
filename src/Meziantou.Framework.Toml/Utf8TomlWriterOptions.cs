using System.Runtime.InteropServices;
using Meziantou.Framework.Toml.Helpers;

namespace Meziantou.Framework.Toml;

/// <summary>
/// Options of a <see cref="Utf8TomlWriter"/>.
/// </summary>
[StructLayout(LayoutKind.Auto)]
public struct Utf8TomlWriterOptions
{
    private int _maxDepth;
    private TomlNewLineKind _newLine;

    /// <summary>Gets or sets the new line written at the end of each line.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a defined <see cref="TomlNewLineKind"/>.</exception>
    public TomlNewLineKind NewLine
    {
        readonly get => _newLine;
        set
        {
            if (!Enum.IsDefined(value))
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, $"The value is not a defined {nameof(TomlNewLineKind)}.");
            }

            _newLine = value;
        }
    }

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

    /// <summary>
    /// Gets or sets a value indicating whether the writer skips the checks of the structure, such as a value written without a key.
    /// </summary>
    public bool SkipValidation { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether control characters are written with the <c>\e</c> and <c>\xHH</c> escapes of
    /// TOML 1.1. By default, the output only uses TOML 1.0 syntax.
    /// </summary>
    public bool AllowHexEscapes { get; set; }

    internal readonly int EffectiveMaxDepth => TomlDepthHelper.GetEffectiveMaxDepth(_maxDepth);

    internal readonly ReadOnlySpan<byte> NewLineBytes => _newLine == TomlNewLineKind.CrLf ? "\r\n"u8 : "\n"u8;
}
