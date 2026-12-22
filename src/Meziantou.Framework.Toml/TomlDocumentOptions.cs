using System.Runtime.InteropServices;
using Meziantou.Framework.Toml.Helpers;

namespace Meziantou.Framework.Toml;

/// <summary>
/// Options of <see cref="TomlDocument.Parse(ReadOnlyMemory{byte}, TomlDocumentOptions)"/>.
/// </summary>
[StructLayout(LayoutKind.Auto)]
public struct TomlDocumentOptions
{
    private int _maxDepth;
    private int _maxInputLength;
    private TomlDuplicateKeyHandling _duplicateKeyHandling;

    /// <summary>
    /// Gets or sets the maximum nesting depth of the document, the root table being one level, and an array of tables and its
    /// elements one level each. 0 means the default of 64.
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

    /// <summary>Gets or sets the maximum length of the TOML input. 0, the default, means no limit.</summary>
    /// <remarks>
    /// The length is a number of characters for a <see cref="string"/>, and a number of bytes for UTF-8 bytes or a
    /// <see cref="Stream"/>, which is read no further than the limit. Longer input throws a <see cref="TomlException"/>
    /// before it is parsed.
    /// <para>
    /// A document takes pooled memory for each key and value: about 10 times the length of a usual input, and up to 200 times when
    /// the keys and values are very short.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public int MaxInputLength
    {
        readonly get => _maxInputLength;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _maxInputLength = value;
        }
    }

    /// <summary>
    /// Gets or sets how a key defined twice in a table is handled. TOML does not allow it, so the default is <see cref="TomlDuplicateKeyHandling.Error"/>.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a defined <see cref="TomlDuplicateKeyHandling"/>.</exception>
    public TomlDuplicateKeyHandling DuplicateKeyHandling
    {
        readonly get => _duplicateKeyHandling;
        set
        {
            if (!Enum.IsDefined(value))
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, $"The value is not a defined {nameof(TomlDuplicateKeyHandling)}.");
            }

            _duplicateKeyHandling = value;
        }
    }

    /// <summary>Gets or sets the name used in the location of errors, such as a file path.</summary>
    public string? SourceName { get; set; }

    internal readonly void ThrowIfInputTooLong(long length, string unit)
    {
        if (_maxInputLength > 0 && length > _maxInputLength)
        {
            throw new TomlException($"The TOML input is longer than {_maxInputLength} {unit}. Change {nameof(TomlDocumentOptions)}.{nameof(MaxInputLength)} to allow longer input.");
        }
    }

    internal readonly int EffectiveMaxDepth => TomlDepthHelper.GetEffectiveMaxDepth(_maxDepth);
}
