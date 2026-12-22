using System.Runtime.InteropServices;

namespace Meziantou.Framework.Yaml;

/// <summary>Options of <see cref="Utf8YamlReader"/>.</summary>
[StructLayout(LayoutKind.Auto)]
public struct Utf8YamlReaderOptions
{
    internal const int DefaultMaxTagLength = 1024;

    private int _maxDepth;
    private long _maxInputLength;
    private int _maxNodeCount;
    private int _maxTagLength;

    /// <summary>Gets or sets the maximum nesting depth of the collections. 0 uses the default, 64.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public int MaxDepth
    {
        readonly get => _maxDepth;
        set
        {
            YamlDepthHelper.ValidateMaxDepth(value, nameof(value));
            _maxDepth = value;
        }
    }

    /// <summary>Gets or sets the maximum length of the input, in UTF-8 bytes. 0, the default, means no limit.</summary>
    /// <remarks>When the input is read in several buffers, the limit applies to their total length.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public long MaxInputLength
    {
        readonly get => _maxInputLength;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _maxInputLength = value;
        }
    }

    /// <summary>Gets or sets the maximum number of nodes of the input: its scalars, aliases, mappings and sequences. 0, the default, means no limit.</summary>
    /// <remarks>The keys of a mapping are nodes too. The limit applies to all the documents of the input together.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public int MaxNodeCount
    {
        readonly get => _maxNodeCount;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _maxNodeCount = value;
        }
    }

    /// <summary>
    /// Gets or sets the maximum length of a tag, with the prefix of its <c>%TAG</c> directive, and of such a prefix, in
    /// UTF-8 bytes before the URI escapes are decoded. 0 uses the default, 1024.
    /// </summary>
    /// <remarks>
    /// A few characters of the input can repeat the prefix of a directive for each node: the limit bounds the memory that
    /// the tags take.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public int MaxTagLength
    {
        readonly get => _maxTagLength;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _maxTagLength = value;
        }
    }

    internal readonly int EffectiveMaxDepth => YamlDepthHelper.GetEffectiveMaxDepth(_maxDepth);

    internal readonly long EffectiveMaxInputLength => _maxInputLength == 0 ? long.MaxValue : _maxInputLength;

    internal readonly int EffectiveMaxNodeCount => _maxNodeCount == 0 ? int.MaxValue : _maxNodeCount;

    internal readonly int EffectiveMaxTagLength => _maxTagLength == 0 ? DefaultMaxTagLength : _maxTagLength;

    /// <summary>Checks the number of UTF-8 bytes of the input that are read so far.</summary>
    /// <exception cref="YamlException">The length is greater than <see cref="MaxInputLength"/>.</exception>
    internal readonly void CheckInputLength(long length, string? sourceName)
    {
        if (length > EffectiveMaxInputLength)
            throw new YamlException(sourceName, Mark.Empty, Mark.Empty, $"The input is longer than the maximum of {_maxInputLength} bytes.");
    }
}
