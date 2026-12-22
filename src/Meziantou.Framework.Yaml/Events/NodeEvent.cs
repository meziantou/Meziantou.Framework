using System.Buffers;

namespace Meziantou.Framework.Yaml.Events;

/// <summary>Contains the behavior that is common between node events.</summary>
public abstract class NodeEvent : ParsingEvent
{
    // The characters of most names
    private static readonly SearchValues<char> SimpleAnchorCharacters = SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_.");

    /// <summary>
    /// Determines whether the text is an <c>ns-anchor-name</c>: one or more printable characters other than whitespace, line
    /// breaks and flow indicators. These are the names that <see cref="Utf8YamlWriter"/> accepts.
    /// </summary>
    internal static bool IsValidAnchorName(ReadOnlySpan<char> name)
    {
        if (name.IsEmpty)
            return false;

        for (var i = name.IndexOfAnyExcept(SimpleAnchorCharacters); i >= 0 && i < name.Length;)
        {
            if (Rune.DecodeFromUtf16(name[i..], out var rune, out var length) is not OperationStatus.Done)
                return false;

            // NEL, LS and PS are characters of YAML 1.2
            if (rune.Value is <= 0x20 or (>= 0x7F and < 0x85) or (> 0x85 and < 0xA0) or ',' or '[' or ']' or '{' or '}' or 0xFEFF or 0xFFFE or 0xFFFF)
                return false;

            i += length;
        }

        return true;
    }

    /// <summary>Gets the anchor.</summary>
    /// <value></value>
    public string? Anchor { get; }

    /// <summary>Gets the tag.</summary>
    /// <value></value>
    public string? Tag { get; }

    /// <summary>
    /// Gets a value indicating whether <see cref="Tag"/> is a tag that a parser resolved, such as the local tag
    /// <c>!!a</c> of <c>!&lt;!!a&gt;</c>, rather than a shorthand given by code, such as <c>!!str</c> for
    /// <c>tag:yaml.org,2002:str</c>. The emitter expands a shorthand, but writes a resolved tag as it is.
    /// </summary>
    internal bool IsTagResolved { get; init; }

    /// <summary>Gets a value indicating whether this instance is canonical.</summary>
    /// <value></value>
    public abstract bool IsCanonical { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="NodeEvent"/> class.
    /// </summary>
    /// <param name="anchor">The anchor.</param>
    /// <param name="tag">The tag.</param>
    /// <param name="start">The start position of the event.</param>
    /// <param name="end">The end position of the event.</param>
    protected NodeEvent(string? anchor, string? tag, Mark start, Mark end)
        : base(start, end)
    {
        if (anchor != null)
        {
            if (anchor.Length == 0)
            {
                throw new ArgumentException("Anchor value must not be empty.", nameof(anchor));
            }

            if (!IsValidAnchorName(anchor))
            {
                throw new ArgumentException("Anchor value must not contain whitespace or a flow indicator.", nameof(anchor));
            }
        }

        if (tag != null && tag.Length == 0)
        {
            throw new ArgumentException("Tag value must not be empty.", nameof(tag));
        }

        Anchor = anchor;
        Tag = tag;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="NodeEvent"/> class.
    /// </summary>
    protected NodeEvent(string? anchor, string? tag)
        : this(anchor, tag, Mark.Empty, Mark.Empty)
    {
    }
}