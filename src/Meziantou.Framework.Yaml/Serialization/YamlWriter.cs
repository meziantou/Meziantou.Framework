using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Meziantou.Framework.Yaml.Events;
using Meziantou.Framework.Yaml.Nodes;
using Meziantou.Framework.Yaml.Serialization.References;
using Meziantou.Framework.Yaml.Tokens;

namespace Meziantou.Framework.Yaml.Serialization;

/// <summary>
/// Writes YAML tokens for use by <see cref="YamlConverter"/> implementations.
/// </summary>
public sealed class YamlWriter : YamlReaderWriterBase
{
    private readonly TextWriter? _writer;
    private readonly StringBuilder? _stringBuilder;

    // Whether the lines are ended with TextWriter.WriteLine, because the writer does not write "\n" for them
    private readonly bool _usesWriterNewLine;
    private readonly YamlReferenceWriter? _referenceWriter;
    private StringBuilder? _indentBuilder;
    private ContainerFrame[] _frames = [];
    private int _depth;
    private string? _pendingAnchor;
    private string? _pendingTag;
    private KeyStyle[]? _keyStyles;

    // The key styles of the last writer of the serializer that was done on the thread, with the options they were resolved
    // with: a style only depends on the options, so the next writer with the same options starts with them
    [ThreadStatic]
    private static KeyStyle[]? s_cachedKeyStyles;

    [ThreadStatic]
    private static YamlSerializerOptions? s_cachedKeyStylesOptions;

    // The frames of the last writer of the serializer that was done on the thread, cleared, for the next one
    [ThreadStatic]
    private static ContainerFrame[]? s_cachedFrames;

    // The last character written to the destination; the characters of the buffer come after it
    private bool _hasWrittenChar;
    private char _lastWrittenChar;

    // The text that UseBufferedOutput buffers before writing it to the destination
    private const int OutputBufferSize = 4096;
    private char[]? _chars;
    private int _charCount;
    private YamlSequenceItemStyle _blockSequenceMappingStyle;
    private YamlSequenceItemStyle _blockSequenceSequenceStyle;
    private ScalarStyle _stringStyle;
    private bool _suppressNextNewLine;
    private readonly bool _forceBlockStyle;

    // The directives of the tags of a buffered node that have no verbatim form: see GetTagDirectivesText
    private List<TagDirective>? _tagDirectives;

    // The options that the writer reads for every node, read once
    private bool _writeIndented;
    private bool _preferPlainStyle;
    private bool _isJsonSchema;

    /// <summary>
    /// Initializes a new instance of the <see cref="YamlWriter"/> class.
    /// </summary>
    /// <param name="writer">The destination writer. The lines are ended with its <see cref="TextWriter.NewLine"/>.</param>
    /// <param name="options">The serializer options used for formatting.</param>
    /// <exception cref="ArgumentNullException"><paramref name="writer"/> is <see langword="null"/>.</exception>
    public YamlWriter(TextWriter writer, YamlSerializerOptions? options = null)
        : base(options ?? YamlSerializerOptions.Default)
    {
        ArgumentNullException.ThrowIfNull(writer);
        _writer = writer;
        _usesWriterNewLine = UsesWriterNewLine(writer);
        _referenceWriter = Options.ReferenceHandling != YamlReferenceHandling.None ? new YamlReferenceWriter() : null;
        InitializeFormattingState();
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="YamlWriter"/> class that writes directly to a <see cref="StringBuilder"/>.
    /// </summary>
    /// <param name="stringBuilder">The destination string builder.</param>
    /// <param name="options">The serializer options used for formatting.</param>
    /// <exception cref="ArgumentNullException"><paramref name="stringBuilder"/> is <see langword="null"/>.</exception>
    public YamlWriter(StringBuilder stringBuilder, YamlSerializerOptions? options = null)
        : base(options ?? YamlSerializerOptions.Default)
    {
        ArgumentNullException.ThrowIfNull(stringBuilder);
        _stringBuilder = stringBuilder;
        _referenceWriter = Options.ReferenceHandling != YamlReferenceHandling.None ? new YamlReferenceWriter() : null;
        InitializeFormattingState();
    }

    internal YamlWriter(TextWriter writer, YamlSerializerOptions options, YamlReferenceWriter referenceWriter)
        : base(options)
    {
        _writer = writer;
        _usesWriterNewLine = UsesWriterNewLine(writer);
        _referenceWriter = referenceWriter;
        InitializeFormattingState();
    }

    /// <summary>Initializes a new instance of the <see cref="YamlWriter"/> class that writes block collections regardless of <see cref="YamlSerializerOptions.WriteIndented"/>.</summary>
    /// <remarks>
    /// The block style lets more scalars be written plain than the flow style does, which is what keeps a copy of a
    /// node resolving the same way as the source it was read from.
    /// </remarks>
    internal YamlWriter(StringBuilder stringBuilder, YamlSerializerOptions options, bool forceBlockStyle)
        : this(stringBuilder, options)
    {
        _forceBlockStyle = forceBlockStyle;
    }

    internal YamlReferenceWriter? ReferenceWriter => _referenceWriter;

    /// <summary>
    /// Gets a value indicating whether this writer only collects the object references of the value being serialized,
    /// and discards what it writes.
    /// </summary>
    /// <remarks>
    /// <para>
    /// With <see cref="YamlReferenceHandling.PreserveMinimal"/>, a value is written twice: a first pass finds the
    /// references that are shared or cyclic, and only those get an anchor when the value is actually written by the
    /// second pass. Converters are called in both passes, so a converter with side effects can check this property to
    /// run them once.
    /// </para>
    /// <para>
    /// The <see cref="IYamlOnSerialized.OnSerialized"/> callback is not invoked by the first pass. See
    /// <see cref="ShouldInvokeOnSerializing(object)"/> for the <see cref="IYamlOnSerializing.OnSerializing"/> callback.
    /// </para>
    /// </remarks>
    public bool IsCollectingReferences => _referenceWriter?.IsCollecting is true;

    /// <summary>
    /// Determines whether the <see cref="IYamlOnSerializing.OnSerializing"/> callback of <paramref name="value"/> is
    /// invoked by this writer, so it runs once when the value is written by the two passes of
    /// <see cref="YamlReferenceHandling.PreserveMinimal"/>.
    /// </summary>
    /// <param name="value">The value about to be written.</param>
    /// <returns><see langword="true"/> when the callback must be invoked before writing <paramref name="value"/>; otherwise <see langword="false"/>.</returns>
    /// <remarks>
    /// <para>
    /// The callback of an object runs in the first pass, before its references are collected, so the second pass
    /// writes the same references. The callback of a value type runs in the second pass: each pass writes its own copy
    /// of the value, so a change made to the copy of the first pass would be lost.
    /// </para>
    /// <para>
    /// This method always returns <see langword="true"/> for other reference handling modes. It is intended for
    /// generated serializers and custom converters that invoke the serialization callbacks themselves. See
    /// <see cref="IsCollectingReferences"/>.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is <see langword="null"/>.</exception>
    public bool ShouldInvokeOnSerializing(object value)
    {
        ArgumentNullException.ThrowIfNull(value);

        if (_referenceWriter is null)
        {
            return true;
        }

        var isValueType = value.GetType().IsValueType;
        if (_referenceWriter.IsCollecting)
        {
            return !isValueType;
        }

        // An object written by the first pass already had its callback invoked there.
        return !_referenceWriter.IsCollectionComplete || isValueType || !_referenceWriter.WasCollected(value);
    }

    internal bool EndsWithNewLine => HasWrittenChar && LastWrittenChar == '\n';

    private bool HasWrittenChar => _charCount > 0 || _hasWrittenChar;

    private char LastWrittenChar => _charCount > 0 ? _chars![_charCount - 1] : _lastWrittenChar;

    /// <summary>Gets a value indicating whether the next character is written at the first column of a line.</summary>
    /// <remarks>A document marker (<c>---</c> or <c>...</c>) only ends the current document there.</remarks>
    private bool IsAtLineStart => !HasWrittenChar || LastWrittenChar == '\n';

    /// <summary>
    /// Gets a value indicating whether collections are written using the flow style, which keeps the document on a single line.
    /// </summary>
    private bool IsFlow => !_forceBlockStyle && !_writeIndented;

    /// <summary>Temporarily overrides how nested block collections are emitted when they appear as items in block sequences.</summary>
    /// <param name="mappingStyle">The mapping style override, or <see cref="YamlSequenceItemStyle.Default"/> to keep the current mapping style.</param>
    /// <param name="sequenceStyle">The sequence style override, or <see cref="YamlSequenceItemStyle.Default"/> to keep the current sequence style.</param>
    /// <returns>A scope that restores the previous styles when disposed.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="mappingStyle"/> or <paramref name="sequenceStyle"/> is not a defined <see cref="YamlSequenceItemStyle"/>.</exception>
    public BlockSequenceItemStyleScope PushBlockSequenceItemStyle(YamlSequenceItemStyle mappingStyle, YamlSequenceItemStyle sequenceStyle)
    {
        YamlSerializerOptions.ValidateSequenceItemStyle(mappingStyle, nameof(mappingStyle));
        YamlSerializerOptions.ValidateSequenceItemStyle(sequenceStyle, nameof(sequenceStyle));

        var scope = new BlockSequenceItemStyleScope(this, _blockSequenceMappingStyle, _blockSequenceSequenceStyle);
        if (mappingStyle != YamlSequenceItemStyle.Default)
        {
            _blockSequenceMappingStyle = mappingStyle;
        }

        if (sequenceStyle != YamlSequenceItemStyle.Default)
        {
            _blockSequenceSequenceStyle = sequenceStyle;
        }

        return scope;
    }

    /// <summary>Temporarily overrides the style used to write string values.</summary>
    /// <param name="style">The style override, or <see cref="ScalarStyle.Any"/> to keep the current style.</param>
    /// <returns>A scope that restores the previous style when disposed.</returns>
    /// <remarks>
    /// The style applies to string values only. It is ignored for a value that cannot be represented in it, and for
    /// mapping keys.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="style"/> is not a defined <see cref="ScalarStyle"/>.</exception>
    public StringStyleScope PushStringStyle(ScalarStyle style)
    {
        YamlSerializerOptions.ValidateScalarStyle(style, nameof(style));

        var scope = new StringStyleScope(this, _stringStyle);
        if (style != ScalarStyle.Any)
        {
            _stringStyle = style;
        }

        return scope;
    }

    /// <summary>
    /// Attempts to preserve object references by writing an alias when <paramref name="value"/> was previously
    /// anchored, or by writing an anchor for the next value when it is seen for the first time.
    /// </summary>
    /// <param name="value">The value to track.</param>
    /// <returns><see langword="true"/> when an alias was written and no further output for this value is required.</returns>
    /// <remarks>
    /// This method is intended for use by generated serializers and custom converters. It is a no-op unless
    /// <see cref="YamlSerializerOptions.ReferenceHandling"/> is <see cref="YamlReferenceHandling.Preserve"/> or
    /// <see cref="YamlReferenceHandling.PreserveMinimal"/>.
    /// </remarks>
    public bool TryWriteReference(object? value)
    {
        if (_referenceWriter is null || value is null)
        {
            return false;
        }

        // Match the reflection pipeline behavior: do not anchor scalar strings and do not track value types.
        if (value is string || value.GetType().IsValueType)
        {
            return false;
        }

        if (_referenceWriter.TryGetAnchor(value, out var existing))
        {
            WriteAlias(existing);
            return true;
        }

        var anchor = _referenceWriter.GetOrAddAnchor(value);
        if (anchor is not null)
        {
            WriteAnchor(anchor);
        }
        return false;
    }

    /// <summary>Writes a YAML tag for the next node, which is a mapping key when <see cref="WritePropertyName(string)"/> is called next.</summary>
    /// <param name="tag">The YAML tag, as it is written in the document: <c>!</c>, <c>!dog</c>, <c>!!str</c> or <c>!&lt;tag:example.com,2000:dog&gt;</c>.</param>
    /// <exception cref="ArgumentException"><paramref name="tag"/> is not a valid YAML tag. A character that a tag cannot contain is written as a URI escape, such as <c>%20</c>.</exception>
    public void WriteTag(string tag)
    {
        ArgumentNullException.ThrowIfNull(tag);
        if (tag.Length == 0)
        {
            throw new ArgumentException("Tag cannot be empty.", nameof(tag));
        }

        // The tag is written as it is: another text could add content to the document
        if (!IsValidTagText(tag))
        {
            throw new ArgumentException("The tag must be '!', a shorthand such as '!dog' or '!!str', or a verbatim tag such as '!<tag:example.com,2000:dog>', without a space or another character that a tag cannot contain.", nameof(tag));
        }

        _pendingTag = tag;
    }

    // ns-uri-char, and ns-tag-char, which has no flow indicator and no '!'. A '%' starts an escape of two hexadecimal digits.
    private static readonly SearchValues<char> VerbatimTagCharacters = SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-_#;/?:@&=+$.~*'()%,![]");
    private static readonly SearchValues<char> TagCharacters = SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-_#;/?:@&=+$.~*'()%");

    /// <summary>Determines whether the text is a tag as a document contains it (<c>c-ns-tag-property</c>).</summary>
    private static bool IsValidTagText(ReadOnlySpan<char> tag)
    {
        if (tag is not ['!', ..])
            return false;

        if (tag is ['!', '<', ..])
        {
            // A local tag, whose '!' is not escaped, or a URI, like the reader requires
            if (tag is not ['!', '<', .. var uri, '>'] || uri is [] or ['!'] || uri.ContainsAnyExcept(VerbatimTagCharacters) || !HasValidEscapes(uri))
                return false;

            return uri[0] == '!' || (Uri.UnescapeDataString(uri.ToString()) is [not '!', ..] decoded && Emitter.HasVerbatimForm(decoded));
        }

        // The handle: '!', '!!' or '!word!'
        var suffix = tag[1..];
        var handleEnd = suffix.IndexOf('!');
        if (handleEnd >= 0)
        {
            foreach (var c in suffix[..handleEnd])
            {
                if (!char.IsAsciiLetterOrDigit(c) && c is not '-')
                    return false;
            }

            suffix = suffix[(handleEnd + 1)..];
            if (suffix.IsEmpty)
                return false;
        }

        return !suffix.ContainsAnyExcept(TagCharacters) && HasValidEscapes(suffix);

        // The escaped bytes are UTF-8
        static bool HasValidEscapes(ReadOnlySpan<char> value)
        {
            if (!value.Contains('%'))
                return true;

            var bytes = new List<byte>(value.Length);
            for (var i = 0; i < value.Length; i++)
            {
                if (value[i] != '%')
                {
                    bytes.Add((byte)value[i]);
                    continue;
                }

                if (i + 2 >= value.Length || !char.IsAsciiHexDigit(value[i + 1]) || !char.IsAsciiHexDigit(value[i + 2]))
                    return false;

                bytes.Add(byte.Parse(value.Slice(i + 1, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture));
                i += 2;
            }

            return System.Text.Unicode.Utf8.IsValid(CollectionsMarshal.AsSpan(bytes));
        }
    }

    /// <summary>Writes a tag, as the parser resolves it, for the next value.</summary>
    /// <param name="tag">The resolved tag, such as <c>tag:yaml.org,2002:str</c> or <c>!dog</c>.</param>
    /// <remarks>
    /// The parser expands a tag handle into its prefix, so <c>!!str</c> is read as <c>tag:yaml.org,2002:str</c>,
    /// which is not valid YAML syntax on its own. The tag is written back in a form that reads as the same resolved
    /// tag: the <c>!!</c> shorthand for a core tag, the <c>!</c> shorthand for a local tag, and the verbatim
    /// <c>!&lt;...&gt;</c> form for any other tag. Characters a tag cannot contain are written as URI escapes.
    /// A tag that is neither a local tag nor a URI has no verbatim form and needs a directive before the document. The copy
    /// of a buffered node declares it with <see cref="GetTagDirectivesText"/>. Any other writer throws: the start of the
    /// document is already written.
    /// </remarks>
    /// <exception cref="YamlException">The tag is neither a local tag nor a URI, and this writer does not copy a buffered node.</exception>
    internal void WriteResolvedTag(string tag)
    {
        if (Emitter.HasVerbatimForm(tag))
        {
            _pendingTag = FormatResolvedTag(tag);
            return;
        }

        if (!_forceBlockStyle)
            throw new YamlException($"The tag '{tag}' cannot be written: it is neither a local tag nor a URI, so it needs a %TAG directive, which the serializer does not write. YamlNode.WriteTo writes the directive.");

        _pendingTag = FormatTagWithDirective(tag);
    }

    private string FormatTagWithDirective(string tag)
    {
        var directive = YamlModelText.FindTagDirective(_tagDirectives, tag);
        if (directive is null)
        {
            directive = YamlModelText.CreateTagDirective(tag, declared: null, _tagDirectives)
                ?? throw new YamlException($"The tag '{tag}' cannot be written: it is neither a local tag nor a URI, and it is too short for a %TAG directive.");
            (_tagDirectives ??= []).Add(directive);
        }

        var builder = new StringBuilder(directive.Handle, tag.Length + 8);
        AppendTagUri(builder, tag.AsSpan(directive.Prefix.Length), allowFlowIndicators: false);
        return builder.ToString();
    }

    /// <summary>
    /// Gets the %TAG directives and the document start marker to write before the copy of a buffered node, or
    /// <see langword="null"/> when none of its tags needs a directive.
    /// </summary>
    internal string? GetTagDirectivesText()
    {
        if (_tagDirectives is null)
            return null;

        var builder = new StringBuilder();
        foreach (var directive in _tagDirectives)
        {
            builder.Append("%TAG ").Append(directive.Handle).Append(' ');

            // The first character of a prefix cannot be a flow indicator
            AppendTagUri(builder, directive.Prefix, allowFlowIndicators: directive.Prefix is not [',' or '[' or ']', ..]);
            builder.Append('\n');
        }

        builder.Append("---\n");
        return builder.ToString();
    }

    private static string FormatResolvedTag(string tag)
    {
        const string CoreTagPrefix = "tag:yaml.org,2002:";

        // The non-specific tag has no suffix to escape.
        if (tag == "!")
        {
            return tag;
        }

        var builder = new StringBuilder(tag.Length + 4);
        if (tag.Length > CoreTagPrefix.Length && tag.StartsWith(CoreTagPrefix, StringComparison.Ordinal))
        {
            builder.Append("!!");
            AppendTagUri(builder, tag.AsSpan(CoreTagPrefix.Length), allowFlowIndicators: false);
        }
        else if (tag.Length > 1 && tag[0] == '!')
        {
            // An escaped '!' cannot end a tag handle, so a local tag such as "!a!b" is not read as the handle "!a!".
            builder.Append('!');
            AppendTagUri(builder, tag.AsSpan(1), allowFlowIndicators: false);
        }
        else
        {
            builder.Append("!<");
            AppendTagUri(builder, tag, allowFlowIndicators: true);
            builder.Append('>');
        }

        return builder.ToString();
    }

    /// <summary>Appends <paramref name="value"/> to <paramref name="builder"/>, escaping each character a tag cannot contain as its UTF-8 octets.</summary>
    /// <param name="builder">The destination builder.</param>
    /// <param name="value">The tag text.</param>
    /// <param name="allowFlowIndicators">
    /// Whether <c>,</c>, <c>!</c>, <c>[</c>, and <c>]</c> are written as is, which a verbatim tag allows and a tag
    /// shorthand does not.
    /// </param>
    private static void AppendTagUri(StringBuilder builder, ReadOnlySpan<char> value, bool allowFlowIndicators)
    {
        Span<byte> utf8 = stackalloc byte[4];
        var index = 0;
        while (index < value.Length)
        {
            var c = value[index];
            if (IsTagUriChar(c, allowFlowIndicators))
            {
                builder.Append(c);
                index++;
                continue;
            }

            if (Rune.DecodeFromUtf16(value[index..], out var rune, out var consumed) != OperationStatus.Done)
            {
                throw new YamlException("A tag contains an unpaired UTF-16 surrogate.");
            }

            var written = rune.EncodeToUtf8(utf8);
            foreach (var octet in utf8[..written])
            {
                builder.Append(CultureInfo.InvariantCulture, $"%{octet:X2}");
            }

            index += consumed;
        }
    }

    private static bool IsTagUriChar(char c, bool allowFlowIndicators)
        => char.IsAsciiLetterOrDigit(c) ||
           c is '_' or '-' or ';' or '/' or '?' or ':' or '@' or '&' or '=' or '+' or '$' or '.' or '~' or '*' or '\'' or '(' or ')' ||
           (allowFlowIndicators && c is ',' or '!' or '[' or ']');

    /// <summary>Writes a YAML anchor for the next node, which is a mapping key when <see cref="WritePropertyName(string)"/> is called next.</summary>
    /// <param name="anchor">The name of the anchor, without the <c>&amp;</c>.</param>
    /// <exception cref="ArgumentException"><paramref name="anchor"/> is not a valid anchor name: it is empty, or contains a space, a line break, a flow indicator or a control character.</exception>
    public void WriteAnchor(string anchor)
    {
        ArgumentNullException.ThrowIfNull(anchor);
        if (anchor.Length == 0)
        {
            throw new ArgumentException("Anchor cannot be empty.", nameof(anchor));
        }

        if (!NodeEvent.IsValidAnchorName(anchor))
        {
            throw new ArgumentException("The anchor contains a character that is not allowed: a space, a line break, a flow indicator or a control character.", nameof(anchor));
        }

        _pendingAnchor = anchor;
    }

    /// <summary>Writes a YAML alias value (a reference to an anchor).</summary>
    /// <param name="alias">The name of the anchor, without the <c>*</c>.</param>
    /// <exception cref="ArgumentException"><paramref name="alias"/> is not a valid anchor name: it is empty, or contains a space, a line break, a flow indicator or a control character.</exception>
    public void WriteAlias(string alias)
    {
        ArgumentNullException.ThrowIfNull(alias);
        if (alias.Length == 0)
        {
            throw new ArgumentException("Alias cannot be empty.", nameof(alias));
        }

        if (!NodeEvent.IsValidAnchorName(alias))
        {
            throw new ArgumentException("The alias contains a character that is not allowed: a space, a line break, a flow indicator or a control character.", nameof(alias));
        }

        // An alias node has no tag and no anchor of its own
        _pendingTag = null;
        _pendingAnchor = null;

        WriteValuePrefixForAlias();
        Write('*');
        Write(alias);
        CompleteValueAfterScalar();
    }

    /// <summary>Writes the start of a mapping.</summary>
    /// <remarks>
    /// When the writer expects a mapping key, the mapping is that key: it is written as an explicit key (<c>? key</c>), and
    /// the node written after <see cref="WriteEndMapping"/> is its value.
    /// </remarks>
    /// <exception cref="YamlException">The configured maximum nesting depth was exceeded.</exception>
    public void WriteStartMapping()
    {
        PushContainer(ContainerKind.Mapping);
    }

    /// <summary>Writes the end of a mapping.</summary>
    public void WriteEndMapping()
    {
        var frame = PopFrame(ContainerKind.Mapping);
        if (IsFlow)
        {
            Write('}');
        }
        else if (!frame.HasContent)
        {
            WriteEmptyContainerInline(ContainerKind.Mapping, frame.PendingStart);
        }

        CompleteValueAfterContainer(frame.IsKey);
    }

    /// <summary>Writes the start of a sequence.</summary>
    /// <remarks>
    /// When the writer expects a mapping key, the sequence is that key: it is written as an explicit key (<c>? key</c>), and
    /// the node written after <see cref="WriteEndSequence"/> is its value.
    /// </remarks>
    /// <exception cref="YamlException">The configured maximum nesting depth was exceeded.</exception>
    public void WriteStartSequence()
    {
        PushContainer(ContainerKind.Sequence);
    }

    /// <summary>Writes the end of a sequence.</summary>
    public void WriteEndSequence()
    {
        var frame = PopFrame(ContainerKind.Sequence);
        if (IsFlow)
        {
            Write(']');
        }
        else if (!frame.HasContent)
        {
            WriteEmptyContainerInline(ContainerKind.Sequence, frame.PendingStart);
        }

        CompleteValueAfterContainer(frame.IsKey);
    }

    /// <summary>Writes a mapping key that was analyzed once, such as the name of a member.</summary>
    /// <param name="name">The key.</param>
    /// <remarks>The text is the one of <see cref="WritePropertyName(string)"/> for <see cref="YamlEncodedName.Name"/>.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The writer is not positioned within a mapping key.</exception>
    public void WritePropertyName(YamlEncodedName name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (!TryWriteEncodedBlockEntry(name, value: null))
        {
            WritePropertyNameCore(name.Name, ScalarStyle.Any);
        }
    }

    /// <summary>Writes a mapping entry: a key that was analyzed once, such as the name of a member, and its string value.</summary>
    /// <param name="name">The key.</param>
    /// <param name="value">The value.</param>
    /// <remarks>
    /// The text is the one of <see cref="WritePropertyName(YamlEncodedName)"/> followed by <see cref="WriteString(string?)"/>,
    /// written in one copy for the most common entries: a plain key and a plain value in a block mapping.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The writer is not positioned within a mapping key.</exception>
    public void WriteString(YamlEncodedName name, string? value)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (value is null || (!TryWriteEncodedBlockEntry(name, value) && !TryWriteEncodedBlockEntryWithAnalysis(name, value)))
        {
            WritePropertyName(name);
            WriteString(value);
        }
    }

    /// <summary>Writes a mapping entry: a key that was analyzed once, such as the name of a member, and its integer value.</summary>
    /// <param name="name">The key.</param>
    /// <param name="value">The value.</param>
    /// <remarks>The text is the one of <see cref="WritePropertyName(YamlEncodedName)"/> followed by <see cref="WriteScalar(int)"/>.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The writer is not positioned within a mapping key.</exception>
    public void WriteScalar(YamlEncodedName name, int value)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (!TryWriteEncodedBlockEntry(name, value))
        {
            WritePropertyName(name);
            WriteScalar(value);
        }
    }

    /// <summary>Writes a mapping entry: a key that was analyzed once, such as the name of a member, and its integer value.</summary>
    /// <param name="name">The key.</param>
    /// <param name="value">The value.</param>
    /// <remarks>The text is the one of <see cref="WritePropertyName(YamlEncodedName)"/> followed by <see cref="WriteScalar(long)"/>.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The writer is not positioned within a mapping key.</exception>
    public void WriteScalar(YamlEncodedName name, long value)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (!TryWriteEncodedBlockEntry(name, value))
        {
            WritePropertyName(name);
            WriteScalar(value);
        }
    }

    /// <summary>Writes a mapping entry: a key that was analyzed once, such as the name of a member, and its boolean value.</summary>
    /// <param name="name">The key.</param>
    /// <param name="value">The value.</param>
    /// <remarks>The text is the one of <see cref="WritePropertyName(YamlEncodedName)"/> followed by <see cref="WriteScalar(bool)"/>.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The writer is not positioned within a mapping key.</exception>
    public void WriteScalar(YamlEncodedName name, bool value)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (!TryWriteEncodedBlockEntry(name, value))
        {
            WritePropertyName(name);
            WriteScalar(value);
        }
    }

    /// <summary>Writes a mapping key.</summary>
    /// <param name="name">The key name.</param>
    /// <exception cref="InvalidOperationException">The writer is not positioned within a mapping key.</exception>
    public void WritePropertyName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        WritePropertyNameCore(name, ScalarStyle.Any);
    }

    /// <summary>
    /// Writes the string key of a dictionary entry, converted with <see cref="YamlSerializerOptions.DictionaryKeyPolicy"/>:
    /// <c>WritePropertyName(ConvertDictionaryKey(key))</c>, faster for the keys of a dictionary.
    /// </summary>
    /// <param name="key">The key, before its conversion.</param>
    /// <remarks>
    /// The keys of a dictionary are other strings each time: the writer recognizes most of them as plain keys without the
    /// cache of the names of the members, which <see cref="WritePropertyName(string)"/> uses.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The writer is not positioned within a mapping key.</exception>
    /// <exception cref="YamlException">Another key of the mapping is converted to the same YAML key.</exception>
    public void WriteDictionaryPropertyName(string key)
    {
        var name = ConvertDictionaryKey(key);
        if (Options.DictionaryKeyPolicy is not null)
        {
            AddDictionaryKey(name, name, key);
        }

        if (!TryWriteUnambiguousPlainBlockKey(name))
        {
            WritePropertyNameCore(name, ScalarStyle.Any);
        }
    }

    /// <summary>
    /// Records a dictionary key that is about to be written to the current mapping. Distinct keys can be written alike, such
    /// as <c>1</c> and <c>1L</c>, or two strings that <see cref="YamlSerializerOptions.DictionaryKeyPolicy"/> converts to the
    /// same one: reading the mapping back would fail, or lose an entry.
    /// </summary>
    /// <param name="key">The value the key is read back as.</param>
    /// <param name="text">The text of the key, for the error.</param>
    /// <param name="source">The string key before its conversion: writing the same key twice is not a collision of distinct keys.</param>
    /// <exception cref="YamlException">The mapping already has the key.</exception>
    internal void AddDictionaryKey(object key, string text, string? source = null)
    {
        if (_depth == 0)
            return;

        ref var frame = ref _frames[_depth - 1];
        frame.DictionaryKeys ??= [];
        if (!frame.DictionaryKeys.TryAdd(key, source) && (source is null || !string.Equals(frame.DictionaryKeys[key], source, StringComparison.Ordinal)))
        {
            throw new YamlException(Mark.Empty, Mark.Empty, $"Several keys of the dictionary are written as the same YAML key '{text}'.");
        }
    }

    /// <summary>Writes a dictionary key the way the built-in dictionary converters write it.</summary>
    /// <param name="key">The key.</param>
    /// <remarks>
    /// <para>
    /// A string key is converted using <see cref="YamlSerializerOptions.DictionaryKeyPolicy"/> and is quoted when it
    /// would resolve to a null, a boolean, or a number, so it is read back as a string by an untyped reader. An enum
    /// key is written with the names of the enum converter, and the other keys use their invariant representation
    /// (<c>true</c>, <c>1.5</c>, <c>.inf</c>, the round-trip format of dates, ...).
    /// </para>
    /// <para>
    /// This is how the keys of a dictionary whose key type is <see cref="object"/> are written.
    /// </para>
    /// </remarks>
    /// <exception cref="YamlException">
    /// <paramref name="key"/> is <see langword="null"/>, or another key of the mapping is written as the same YAML key.
    /// </exception>
    /// <exception cref="InvalidOperationException">The writer is not positioned within a mapping key.</exception>
    public void WriteDictionaryKey(object key)
    {
        Converters.YamlDictionaryConverterHelper.WriteKey(this, key);
    }

    /// <summary>Writes the key of a dictionary whose key type is <typeparamref name="TKey"/>, the way the built-in dictionary converters write it.</summary>
    /// <typeparam name="TKey">The key type of the dictionary.</typeparam>
    /// <param name="key">The key.</param>
    /// <remarks>
    /// The key is written as with <see cref="WriteDictionaryKey(object)"/>, without boxing it. As the other keys of the
    /// dictionary have the same type, a <see cref="string"/> key is only quoted when it cannot be written plain.
    /// </remarks>
    /// <exception cref="YamlException">
    /// <paramref name="key"/> is <see langword="null"/>, or another key of the mapping is written as the same YAML key.
    /// </exception>
    /// <exception cref="InvalidOperationException">The writer is not positioned within a mapping key.</exception>
    public void WriteTypedDictionaryKey<TKey>(TKey key)
    {
        Converters.YamlDictionaryConverterHelper.WriteKey(this, key);
    }

    /// <summary>Writes a mapping key that keeps the style it was read with.</summary>
    /// <param name="name">The key name.</param>
    /// <param name="style">The style of the key in the source document.</param>
    /// <remarks>
    /// A plain key is written plain, including the <c>&lt;&lt;</c> merge key, whenever it can be, so that it resolves
    /// the same way when it is read back. Any other key is written quoted: single-quoted when the source used that
    /// style and the key can be represented in it, double-quoted otherwise.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The writer is not positioned within a mapping key.</exception>
    internal void WritePropertyName(string name, ScalarStyle style)
    {
        WritePropertyNameCore(name, style);
    }

    private void WritePropertyNameCore(string name, ScalarStyle style)
    {
        if (_depth == 0 || _frames[_depth - 1].Kind != ContainerKind.Mapping)
        {
            throw new InvalidOperationException("Property names can only be written inside a mapping.");
        }

        ref var frame = ref _frames[_depth - 1];
        if (!frame.ExpectingKey)
        {
            throw new InvalidOperationException("A property name cannot be written when a value is expected.");
        }

        if (IsFlow)
        {
            if (frame.HasContent)
            {
                Write(", ");
            }

            // The style is selected while the tag of the key, if any, is still pending
            style = GetPropertyNameStyle(name, style);
            if (RequiresExplicitKey(name, style))
            {
                Write("? ");
            }

            WriteNodeProperties(writeLeadingSpace: false, writeTrailingSpace: true);
            WriteKeyScalar(name, style);
            Write(':');

            frame.HasContent = true;
            frame.ExpectingKey = false;
            return;
        }

        if (TryWriteCachedPlainBlockKey(name, style, ref frame))
            return;

        var startedCompact = EnsureContainerStarted(ref frame);

        if (frame.HasContent)
        {
            WriteNewLine();
        }

        if (!startedCompact)
        {
            WriteIndent(frame.Indent);
        }

        // The style is selected once the line break and the indentation are written, so a key at the first column,
        // where "---" and "..." are document markers, is quoted. The tag of the key, if any, is still pending.
        style = GetPropertyNameStyle(name, style);
        var explicitKey = RequiresExplicitKey(name, style);
        if (explicitKey)
        {
            Write("? ");
        }

        // An anchor or a tag written before the name belongs to the key, which is the next node.
        WriteNodeProperties(writeLeadingSpace: false, writeTrailingSpace: true);
        WriteKeyScalar(name, style);
        if (explicitKey)
        {
            WriteNewLine();
            WriteIndent(frame.Indent);
        }

        Write(':');

        frame.HasContent = true;
        frame.ExpectingKey = false;
    }

    /// <summary>Writes a scalar value.</summary>
    /// <remarks>
    /// A non-null value is never written as a null scalar: text such as <c>null</c> or <c>~</c>, which a plain scalar
    /// would resolve to null, is quoted. Use <see cref="WriteNullValue"/> to write a null.
    /// </remarks>
    public void WriteScalar(string? value)
    {
        WriteValuePrefixForScalar();
        WriteNodeProperties(writeLeadingSpace: false, writeTrailingSpace: true);

        if (value is null)
        {
            Write("null");
            CompleteValueAfterScalar();
            return;
        }

        WriteNonNullScalarCore(value);
        CompleteValueAfterScalar();
    }

    /// <summary>Writes a scalar value that keeps the style it was read with.</summary>
    /// <param name="value">The scalar text.</param>
    /// <param name="style">The style of the scalar in the source document.</param>
    /// <remarks>
    /// The value resolves the same way when it is read back: a plain scalar stays plain, so it can still resolve to
    /// a null, a boolean, or a number, and any other scalar stays non-plain, so it is still read as a string. The
    /// requested style is used when it can represent the value in the current context, and the double-quoted style
    /// otherwise.
    /// </remarks>
    internal void WriteScalar(string value, ScalarStyle style)
    {
        WriteValuePrefixForScalar();

        if (value.Length == 0 && style is ScalarStyle.Any or ScalarStyle.Plain)
        {
            WriteEmptyPlainScalar();
            CompleteValueAfterScalar();
            return;
        }

        WriteNodeProperties(writeLeadingSpace: false, writeTrailingSpace: true);
        switch (style)
        {
            case ScalarStyle.Any or ScalarStyle.Plain when IsPlainSafe(value, isKey: false):
                Write(value);
                break;

            case ScalarStyle.SingleQuoted when TryWriteSingleQuotedScalar(value):
                break;

            case ScalarStyle.Literal or ScalarStyle.Folded when TryWriteBlockScalar(value, style):
                break;

            default:
                Write('"');
                WriteEscaped(value);
                Write('"');
                break;
        }

        CompleteValueAfterScalar();
    }

    /// <summary>Writes an empty plain scalar, which is how an omitted value such as <c>key:</c> is read.</summary>
    /// <remarks>
    /// Quoting it would turn a null into an empty string. The node properties alone denote the empty scalar; a
    /// document without them is marked by its start marker, because an empty stream has no document at all.
    /// </remarks>
    private void WriteEmptyPlainScalar()
    {
        if (_pendingAnchor is not null || _pendingTag is not null)
        {
            WriteNodeProperties(writeLeadingSpace: false, writeTrailingSpace: false);
        }
        else if (_depth == 0)
        {
            Write("---");
        }
    }

    /// <summary>Writes a CLR string value, quoting ambiguous YAML scalars when configured.</summary>
    /// <param name="value">The string value to write.</param>
    public void WriteString(string? value)
    {
        WriteValuePrefixForScalar();
        WriteNodeProperties(writeLeadingSpace: false, writeTrailingSpace: true);

        if (value is null)
        {
            Write("null");
            CompleteValueAfterScalar();
            return;
        }

        WriteStringCore(value.AsSpan(), isKey: false);
        CompleteValueAfterScalar();
    }

    /// <summary>Writes a scalar value from a character span.</summary>
    /// <param name="value">The scalar text.</param>
    /// <remarks>Text that a plain scalar would resolve to null, such as <c>null</c> or <c>~</c>, is quoted.</remarks>
    public void WriteScalar(ReadOnlySpan<char> value)
    {
        WriteValuePrefixForScalar();
        WriteNodeProperties(writeLeadingSpace: false, writeTrailingSpace: true);
        WriteNonNullScalarCore(value);
        CompleteValueAfterScalar();
    }

    /// <summary>Writes a boolean scalar value.</summary>
    /// <param name="value">The value to write.</param>
    public void WriteScalar(bool value)
    {
        WritePlainScalar(value ? "true" : "false");
    }

    /// <summary>Writes an 8-bit unsigned integer scalar value.</summary>
    /// <param name="value">The value to write.</param>
    public void WriteScalar(byte value)
    {
        WriteNumberScalar(value);
    }

    /// <summary>Writes an 8-bit signed integer scalar value.</summary>
    /// <param name="value">The value to write.</param>
    public void WriteScalar(sbyte value)
    {
        WriteNumberScalar(value);
    }

    /// <summary>Writes a 16-bit signed integer scalar value.</summary>
    /// <param name="value">The value to write.</param>
    public void WriteScalar(short value)
    {
        WriteNumberScalar(value);
    }

    /// <summary>Writes a 16-bit unsigned integer scalar value.</summary>
    /// <param name="value">The value to write.</param>
    public void WriteScalar(ushort value)
    {
        WriteNumberScalar(value);
    }

    /// <summary>Writes a 32-bit signed integer scalar value.</summary>
    /// <param name="value">The value to write.</param>
    public void WriteScalar(int value)
    {
        WriteNumberScalar(value);
    }

    /// <summary>Writes a 32-bit unsigned integer scalar value.</summary>
    /// <param name="value">The value to write.</param>
    public void WriteScalar(uint value)
    {
        WriteNumberScalar(value);
    }

    /// <summary>Writes a 64-bit signed integer scalar value.</summary>
    /// <param name="value">The value to write.</param>
    public void WriteScalar(long value)
    {
        WriteNumberScalar(value);
    }

    /// <summary>Writes a 64-bit unsigned integer scalar value.</summary>
    /// <param name="value">The value to write.</param>
    public void WriteScalar(ulong value)
    {
        WriteNumberScalar(value);
    }

    /// <summary>Writes a decimal scalar value.</summary>
    /// <param name="value">The value to write.</param>
    public void WriteScalar(decimal value)
    {
        WriteNumberScalar(value);
    }

    /// <summary>Writes a platform-sized signed integer scalar value.</summary>
    /// <param name="value">The value to write.</param>
    public void WriteScalar(nint value)
    {
        WritePlainScalar(((long)value).ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>Writes a platform-sized unsigned integer scalar value.</summary>
    /// <param name="value">The value to write.</param>
    public void WriteScalar(nuint value)
    {
        WritePlainScalar(((ulong)value).ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>Writes a character scalar value.</summary>
    /// <param name="value">The value to write.</param>
    public void WriteScalar(char value)
    {
        // A plain '~' is read back as null, which a character cannot be, so WriteScalar quotes it.
        Span<char> span = stackalloc char[1];
        span[0] = value;
        WriteScalar(span);
    }

    /// <summary>Writes a double-precision floating-point scalar value.</summary>
    /// <param name="value">The value to write.</param>
    public void WriteScalar(double value)
    {
        if (double.IsPositiveInfinity(value))
        {
            WriteNonFiniteScalar(".inf");
            return;
        }

        if (double.IsNegativeInfinity(value))
        {
            WriteNonFiniteScalar("-.inf");
            return;
        }

        if (double.IsNaN(value))
        {
            WriteNonFiniteScalar(".nan");
            return;
        }

        if (value == 0 && double.IsNegative(value))
        {
            WritePlainScalar(NegativeZero);
            return;
        }

        if (_chars is not null && _pendingTag is null && _pendingAnchor is null && !_isJsonSchema)
        {
            WriteValuePrefixForScalar();
            if (_chars.Length - _charCount < FormattedScalarLength)
            {
                FlushBufferedOutput();
            }

            var destination = _chars.AsSpan(_charCount, FormattedScalarLength);
            value.TryFormat(destination, out var length, "R", CultureInfo.InvariantCulture);
            if (destination[..length].IndexOfAny('.', 'E', 'e') < 0)
            {
                destination[length++] = '.';
                destination[length++] = '0';
            }

            _charCount += length;
            CompleteValueAfterScalar();
            return;
        }

        Span<char> buffer = stackalloc char[32];
        value.TryFormat(buffer, out var written, "R", CultureInfo.InvariantCulture);
        WriteFloatingPointScalar(buffer, written);
    }

    /// <summary>Writes a single-precision floating-point scalar value.</summary>
    /// <param name="value">The value to write.</param>
    public void WriteScalar(float value)
    {
        if (float.IsPositiveInfinity(value))
        {
            WriteNonFiniteScalar(".inf");
            return;
        }

        if (float.IsNegativeInfinity(value))
        {
            WriteNonFiniteScalar("-.inf");
            return;
        }

        if (float.IsNaN(value))
        {
            WriteNonFiniteScalar(".nan");
            return;
        }

        if (value == 0 && float.IsNegative(value))
        {
            WritePlainScalar(NegativeZero);
            return;
        }

        Span<char> buffer = stackalloc char[32];
        value.TryFormat(buffer, out var written, "R", CultureInfo.InvariantCulture);
        WriteFloatingPointScalar(buffer, written);
    }

    /// <remarks>
    /// The round-trip format writes negative zero as "-0", which the core schema resolves to the integer 0, so the
    /// sign would be lost.
    /// </remarks>
    private const string NegativeZero = "-0.0";

    /// <summary>Writes a formatted binary floating-point value so that it resolves to a float.</summary>
    /// <param name="buffer">A buffer holding the formatted value, with room for two more characters.</param>
    /// <param name="length">The length of the formatted value.</param>
    /// <remarks>
    /// The round-trip format writes a whole number without a fraction, such as "1", which the core schema resolves to
    /// an integer, so ".0" is appended to keep the value a float.
    /// </remarks>
    private void WriteFloatingPointScalar(Span<char> buffer, int length)
    {
        if (buffer[..length].IndexOfAny('.', 'E', 'e') < 0)
        {
            buffer[length++] = '.';
            buffer[length++] = '0';
        }

        WritePlainScalar(buffer[..length]);
    }

    private void WriteNonFiniteScalar(string value)
    {
        if (Options.Schema is YamlSchemaKind.Json && _pendingTag is null)
        {
            WriteTag("!!float");
        }

        WritePlainScalar(value);
    }

    /// <summary>Writes a date and time scalar value using the round-trip format.</summary>
    /// <param name="value">The value to write.</param>
    public void WriteScalar(DateTime value)
    {
        WriteFormattedPlainScalar(value, "O");
    }

    /// <summary>Writes a date and time with offset scalar value using the round-trip format.</summary>
    /// <param name="value">The value to write.</param>
    public void WriteScalar(DateTimeOffset value)
    {
        if (value.Offset == TimeSpan.Zero)
        {
            // "O" on a UTC DateTime writes the same text as "yyyy-MM-ddTHH:mm:ss.fffffff'Z'", by a faster dedicated path
            WriteFormattedPlainScalar(value.UtcDateTime, "O");
            return;
        }

        WriteFormattedPlainScalar(value, "O");
    }

    /// <summary>Writes a GUID scalar value.</summary>
    /// <param name="value">The value to write.</param>
    public void WriteScalar(Guid value)
    {
        WriteFormattedPlainScalar(value, "D");
    }

    /// <summary>Writes a time interval scalar value using the constant format.</summary>
    /// <param name="value">The value to write.</param>
    public void WriteScalar(TimeSpan value)
    {
        WriteFormattedPlainScalar(value, "c");
    }

    /// <summary>Writes a date-only scalar value using the round-trip format.</summary>
    /// <param name="value">The value to write.</param>
    public void WriteScalar(DateOnly value)
    {
        WriteFormattedPlainScalar(value, "O");
    }

    /// <summary>Writes a time-only scalar value using the round-trip format.</summary>
    /// <param name="value">The value to write.</param>
    public void WriteScalar(TimeOnly value)
    {
        WriteFormattedPlainScalar(value, "O");
    }

    /// <summary>Writes a half-precision floating-point scalar value.</summary>
    /// <param name="value">The value to write.</param>
    public void WriteScalar(Half value)
    {
        if (!Half.IsFinite(value) || (value == Half.Zero && Half.IsNegative(value)))
        {
            WriteScalar((double)value);
            return;
        }

        Span<char> buffer = stackalloc char[32];
        value.TryFormat(buffer, out var written, format: default, CultureInfo.InvariantCulture);
        WriteFloatingPointScalar(buffer, written);
    }

    /// <summary>Writes a 128-bit signed integer scalar value.</summary>
    /// <param name="value">The value to write.</param>
    public void WriteScalar(Int128 value)
    {
        WritePlainScalar(value.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>Writes a 128-bit unsigned integer scalar value.</summary>
    /// <param name="value">The value to write.</param>
    public void WriteScalar(UInt128 value)
    {
        WritePlainScalar(value.ToString(CultureInfo.InvariantCulture));
    }

#if NET11_0_OR_GREATER
    /// <summary>Writes a bfloat16 floating-point scalar value.</summary>
    /// <param name="value">The value to write.</param>
    public void WriteScalar(BFloat16 value)
    {
        WriteIeee754Scalar(value);
    }

    /// <summary>Writes a 32-bit IEEE 754 decimal floating-point scalar value.</summary>
    /// <param name="value">The value to write.</param>
    public void WriteScalar(Decimal32 value)
    {
        WriteIeee754Scalar(value);
    }

    /// <summary>Writes a 64-bit IEEE 754 decimal floating-point scalar value.</summary>
    /// <param name="value">The value to write.</param>
    public void WriteScalar(Decimal64 value)
    {
        WriteIeee754Scalar(value);
    }

    /// <summary>Writes a 128-bit IEEE 754 decimal floating-point scalar value.</summary>
    /// <param name="value">The value to write.</param>
    public void WriteScalar(Decimal128 value)
    {
        WriteIeee754Scalar(value);
    }

    // The decimal types can format to thousands of characters, so the fixed-size buffer used by
    // WriteFormattableScalar is not usable here.
    private void WriteIeee754Scalar<T>(T value)
        where T : struct, IFloatingPointIeee754<T>
    {
        if (T.IsPositiveInfinity(value))
        {
            WriteNonFiniteScalar(".inf");
            return;
        }

        if (T.IsNegativeInfinity(value))
        {
            WriteNonFiniteScalar("-.inf");
            return;
        }

        if (T.IsNaN(value))
        {
            WriteNonFiniteScalar(".nan");
            return;
        }

        if (T.IsZero(value) && T.IsNegative(value))
        {
            WritePlainScalar(NegativeZero);
            return;
        }

        var text = value.ToString(format: null, CultureInfo.InvariantCulture);

        // A whole binary floating-point number would resolve to an integer. The decimal types keep the exact text
        // of their value, whose scale is significant.
        if (typeof(T) == typeof(BFloat16) && text.AsSpan().IndexOfAny('.', 'E', 'e') < 0)
        {
            text += ".0";
        }

        WritePlainScalar(text);
    }
#endif

    /// <summary>Writes a scalar value for a span-formattable type using invariant culture formatting.</summary>
    /// <typeparam name="T">The value type to write.</typeparam>
    /// <param name="value">The value to write.</param>
    public void WriteScalar<T>(T value)
        where T : IFormattable
    {
        WriteFormattableScalar(value, format: default, plainSafe: false);
    }

    /// <summary>Writes a null scalar.</summary>
    public void WriteNullValue() => WriteScalar(null);

    private void WriteValuePrefixForScalar()
    {
        if (_depth == 0)
        {
            return;
        }

        ref var frame = ref _frames[_depth - 1];
        if (IsFlow)
        {
            WriteFlowValuePrefix(ref frame, "A scalar value cannot be written when a key is expected.");
            return;
        }

        var startedCompact = EnsureContainerStarted(ref frame);

        if (frame.Kind == ContainerKind.Mapping)
        {
            if (frame.ExpectingKey)
            {
                throw new InvalidOperationException("A scalar value cannot be written when a key is expected.");
            }

            Write(' ');
            return;
        }

        if (frame.HasContent)
        {
            WriteNewLine();
        }

        if (!startedCompact)
        {
            WriteIndent(frame.Indent);
        }
        Write("- ");
        frame.HasContent = true;
    }

    private void WriteValuePrefixForAlias()
    {
        if (_depth == 0)
        {
            return;
        }

        ref var frame = ref _frames[_depth - 1];
        if (IsFlow)
        {
            WriteFlowValuePrefix(ref frame, "An alias value cannot be written when a key is expected.");
            return;
        }

        var startedCompact = EnsureContainerStarted(ref frame);

        if (frame.Kind == ContainerKind.Mapping)
        {
            if (frame.ExpectingKey)
            {
                throw new InvalidOperationException("An alias value cannot be written when a key is expected.");
            }

            Write(' ');
            return;
        }

        if (frame.HasContent)
        {
            WriteNewLine();
        }

        if (!startedCompact)
        {
            WriteIndent(frame.Indent);
        }
        Write("- ");
        frame.HasContent = true;
    }

    /// <summary>Writes the separator that precedes a value in a flow collection.</summary>
    /// <param name="frame">The collection the value belongs to.</param>
    /// <param name="keyExpectedError">The error message used when the collection is a mapping that expects a key.</param>
    /// <exception cref="InvalidOperationException">The collection is a mapping and a key is expected.</exception>
    private void WriteFlowValuePrefix(ref ContainerFrame frame, string keyExpectedError)
    {
        if (frame.Kind == ContainerKind.Mapping)
        {
            if (frame.ExpectingKey)
            {
                throw new InvalidOperationException(keyExpectedError);
            }

            Write(' ');
            return;
        }

        if (frame.HasContent)
        {
            Write(", ");
        }

        frame.HasContent = true;
    }

    private void WriteNodeProperties(bool writeLeadingSpace, bool writeTrailingSpace)
    {
        if (_pendingAnchor is null && _pendingTag is null)
        {
            return;
        }

        if (writeLeadingSpace)
        {
            Write(' ');
        }

        var wroteAny = false;
        if (_pendingAnchor is not null)
        {
            Write('&');
            Write(_pendingAnchor);
            wroteAny = true;
        }

        if (_pendingTag is not null)
        {
            if (wroteAny)
            {
                Write(' ');
            }

            Write(_pendingTag);
            wroteAny = true;
        }

        _pendingAnchor = null;
        _pendingTag = null;

        if (writeTrailingSpace && wroteAny)
        {
            Write(' ');
        }
    }

    private bool EnsureContainerStarted(ref ContainerFrame frame)
    {
        if (frame.PendingStart == PendingStartKind.None)
        {
            return false;
        }

        var pendingStart = frame.PendingStart;
        frame.PendingStart = PendingStartKind.None;
        if (pendingStart == PendingStartKind.SequenceItemCompact)
        {
            Write(' ');
            return true;
        }

        WriteNewLine();
        return false;
    }

    private void CompleteValueAfterScalar()
    {
        if (_depth == 0)
        {
            return;
        }

        ref var frame = ref _frames[_depth - 1];
        if (frame.Kind == ContainerKind.Mapping)
        {
            frame.ExpectingKey = true;
        }
    }

    private void CompleteValueAfterContainer(bool isKey)
    {
        if (_depth == 0)
        {
            return;
        }

        ref var frame = ref _frames[_depth - 1];
        if (isKey)
        {
            // The collection is the explicit key of the mapping: the value indicator follows it, on its own line in a
            // block mapping, and the next node is the value
            if (!IsFlow)
            {
                WriteNewLine();
                WriteIndent(frame.Indent);
            }

            Write(':');
            frame.ExpectingKey = false;
            return;
        }

        if (frame.Kind == ContainerKind.Mapping)
        {
            frame.ExpectingKey = true;
        }
    }

    private void PushContainer(ContainerKind kind)
    {
        if (_depth >= Options.EffectiveMaxDepth)
        {
            throw YamlDepthHelper.CreateMaxDepthExceededException(Options.EffectiveMaxDepth);
        }

        if (IsFlow)
        {
            PushFlowContainer(kind);
            return;
        }

        PendingStartKind pendingStart;
        int indent;
        var isKey = false;

        if (_depth == 0)
        {
            indent = 0;
            if (_pendingAnchor is not null || _pendingTag is not null)
            {
                // Root node properties must be followed by a newline before content.
                WriteNodeProperties(writeLeadingSpace: false, writeTrailingSpace: false);
                pendingStart = PendingStartKind.Root;
            }
            else
            {
                pendingStart = PendingStartKind.None;
            }
        }
        else
        {
            ref var parent = ref _frames[_depth - 1];
            var parentStartedCompact = EnsureContainerStarted(ref parent);

            if (parent.Kind == ContainerKind.Mapping)
            {
                if (parent.ExpectingKey)
                {
                    // A collection key is an explicit key ("? key"). Its content follows the indicator, like the one of a
                    // sequence item, unless node properties are written after the indicator.
                    if (parent.HasContent)
                    {
                        WriteNewLine();
                    }

                    if (!parentStartedCompact)
                    {
                        WriteIndent(parent.Indent);
                    }

                    Write('?');
                    var hasKeyProperties = _pendingAnchor is not null || _pendingTag is not null;
                    if (hasKeyProperties)
                    {
                        WriteNodeProperties(writeLeadingSpace: true, writeTrailingSpace: false);
                    }

                    parent.HasContent = true;
                    pendingStart = hasKeyProperties ? PendingStartKind.SequenceItem : PendingStartKind.SequenceItemCompact;
                    indent = parent.Indent + 2;
                    isKey = true;
                }
                else
                {
                    pendingStart = PendingStartKind.MappingValue;
                    indent = parent.Indent + GetMappingValueIndentStep(kind);
                    if (_pendingAnchor is not null || _pendingTag is not null)
                    {
                        WriteNodeProperties(writeLeadingSpace: true, writeTrailingSpace: false);
                    }
                }
            }
            else
            {
                if (parent.HasContent)
                {
                    WriteNewLine();
                }

                if (!parentStartedCompact)
                {
                    WriteIndent(parent.Indent);
                }
                Write('-');
                var hasNodeProperties = _pendingAnchor is not null || _pendingTag is not null;
                if (hasNodeProperties)
                {
                    WriteNodeProperties(writeLeadingSpace: true, writeTrailingSpace: false);
                }
                parent.HasContent = true;

                // A node property between the "-" indicator and the collection rules out the compact form.
                if (!hasNodeProperties && ShouldCompactSequenceItem(kind))
                {
                    pendingStart = PendingStartKind.SequenceItemCompact;

                    // The content starts right after the "- " indicator, so the following lines must align with it.
                    indent = parent.Indent + 2;
                }
                else
                {
                    pendingStart = PendingStartKind.SequenceItem;

                    // The content starts on the next line and must be indented past the "-" indicator.
                    indent = parent.Indent + Math.Max(1, GetIndentStep(kind));
                }
            }
        }

        if (_depth == _frames.Length)
        {
            Array.Resize(ref _frames, Math.Max(InitialFrameCount, _frames.Length * 2));
        }

        _frames[_depth++] = new ContainerFrame(kind, pendingStart, indent) { IsKey = isKey };
    }

    /// <summary>Opens a collection written using the flow style.</summary>
    /// <param name="kind">The kind of collection to open.</param>
    private void PushFlowContainer(ContainerKind kind)
    {
        var isKey = false;
        if (_depth > 0)
        {
            ref var parent = ref _frames[_depth - 1];
            if (parent.Kind == ContainerKind.Mapping && parent.ExpectingKey)
            {
                // A collection key is an explicit key ("? key")
                if (parent.HasContent)
                {
                    Write(", ");
                }

                Write("? ");
                parent.HasContent = true;
                isKey = true;
            }
            else
            {
                WriteFlowValuePrefix(ref parent, "A container value cannot be written when a key is expected.");
            }
        }

        WriteNodeProperties(writeLeadingSpace: false, writeTrailingSpace: true);
        Write(kind == ContainerKind.Mapping ? '{' : '[');

        if (_depth == _frames.Length)
        {
            Array.Resize(ref _frames, Math.Max(InitialFrameCount, _frames.Length * 2));
        }

        _frames[_depth++] = new ContainerFrame(kind, PendingStartKind.None, indent: 0) { IsKey = isKey };
    }

    private ContainerFrame PopFrame(ContainerKind expectedKind)
    {
        if (_depth == 0)
        {
            throw new InvalidOperationException("No container is open.");
        }

        var frame = _frames[--_depth];
        if (frame.Kind != expectedKind)
        {
            throw new InvalidOperationException($"Mismatched container end. Expected '{expectedKind}' but was '{frame.Kind}'.");
        }

        return frame;
    }

    private void WriteEmptyContainerInline(ContainerKind kind, PendingStartKind pendingStart)
    {
        // A root collection without node properties starts the document. With properties (PendingStartKind.Root),
        // the "{}" or "[]" must be separated from them, or "&a{}" is read as a malformed anchor.
        if (pendingStart == PendingStartKind.None && _depth == 0)
        {
            Write(kind == ContainerKind.Mapping ? "{}" : "[]");
            return;
        }

        Write(' ');
        Write(kind == ContainerKind.Mapping ? "{}" : "[]");
    }

    private void WriteIndent(int spaces)
    {
        if (spaces == 0)
        {
            return;
        }

        if (_chars is { } chars && spaces <= chars.Length - _charCount)
        {
            chars.AsSpan(_charCount, spaces).Fill(' ');
            _charCount += spaces;
            return;
        }

        // The writers of the serializer write the spaces to their buffer: only the other ones need the builder
        var indentBuilder = _indentBuilder ??= new();
        if (indentBuilder.Length != spaces)
        {
            indentBuilder.Clear();
            indentBuilder.Append(' ', spaces);
        }

        Write(indentBuilder);
    }

    /// <summary>
    /// Gets the number of columns a nested block collection is indented by, relative to the collection that contains it.
    /// </summary>
    /// <remarks>
    /// Block YAML expresses nesting through indentation, so a nested block mapping always needs at least one column.
    /// A block sequence that is the value of a mapping key can be written at the indentation of its parent mapping,
    /// which is the compact form used when <see cref="YamlSerializerOptions.WriteIndented"/> is disabled.
    /// </remarks>
    private int GetIndentStep(ContainerKind kind)
    {
        if (Options.WriteIndented)
        {
            return Options.IndentSize;
        }

        return kind == ContainerKind.Sequence ? 0 : 1;
    }

    /// <summary>
    /// Gets the number of columns a block collection written as a mapping value is indented by, relative to the mapping
    /// that contains it.
    /// </summary>
    /// <remarks>
    /// A block sequence that is the value of a mapping key does not need its own indentation level, so
    /// <see cref="YamlSerializerOptions.IndentBlockSequences"/> can keep its dashes aligned with the parent mapping.
    /// </remarks>
    private int GetMappingValueIndentStep(ContainerKind kind)
    {
        if (kind == ContainerKind.Sequence && !Options.IndentBlockSequences)
        {
            return 0;
        }

        return GetIndentStep(kind);
    }

    private void WriteNewLine()
    {
        // A "keep" block scalar already wrote the line break that separates it from the next node.
        if (_suppressNextNewLine)
        {
            _suppressNextNewLine = false;
            return;
        }

        Write('\n');
    }

    private void InitializeFormattingState()
    {
        _blockSequenceMappingStyle = ResolveOptionStyle(Options.BlockSequenceMappingStyle, YamlSequenceItemStyle.Compact);
        _blockSequenceSequenceStyle = ResolveOptionStyle(Options.BlockSequenceSequenceStyle, YamlSequenceItemStyle.Expanded);
        _stringStyle = Options.ScalarStylePreferences.StringStyle;
        _writeIndented = Options.WriteIndented;
        _preferPlainStyle = Options.ScalarStylePreferences.PreferPlainStyle;
        _isJsonSchema = Options.Schema is YamlSchemaKind.Json;
    }

    private bool ShouldCompactSequenceItem(ContainerKind kind)
    {
        return kind switch
        {
            ContainerKind.Mapping => _blockSequenceMappingStyle == YamlSequenceItemStyle.Compact,
            ContainerKind.Sequence => _blockSequenceSequenceStyle == YamlSequenceItemStyle.Compact,
            _ => false,
        };
    }

    private void RestoreBlockSequenceItemStyle(YamlSequenceItemStyle mappingStyle, YamlSequenceItemStyle sequenceStyle)
    {
        _blockSequenceMappingStyle = mappingStyle;
        _blockSequenceSequenceStyle = sequenceStyle;
    }

    private void RestoreStringStyle(ScalarStyle style)
    {
        _stringStyle = style;
    }

    private static YamlSequenceItemStyle ResolveOptionStyle(YamlSequenceItemStyle style, YamlSequenceItemStyle fallback)
        => style == YamlSequenceItemStyle.Default ? fallback : style;

    // A value formatted in a stack buffer with the invariant culture, instead of a string
    private void WriteFormattedPlainScalar<T>(T value, ReadOnlySpan<char> format)
        where T : ISpanFormattable
    {
        if (TryWriteFormattedScalarInBuffer(value, format))
            return;

        Span<char> buffer = stackalloc char[64];
        if (value.TryFormat(buffer, out var written, format, CultureInfo.InvariantCulture))
        {
            WritePlainScalar(buffer[..written]);
            return;
        }

        WritePlainScalar(value.ToString(format.ToString(), CultureInfo.InvariantCulture));
    }

    // A number of a primitive type: formatted in a stack buffer by a constrained call, which does not box it
    // The longest text of a number or a date that is formatted in the buffer: a longer one is formatted to a string
    private const int FormattedScalarLength = 64;

    /// <summary>
    /// Formats a scalar that is written plain where it is written in the buffer, instead of in a temporary buffer that
    /// is copied. This is what the other path writes when the scalar has no node property and the schema reads every
    /// number and date plain, which is not the case of the JSON schema.
    /// </summary>
    private bool TryWriteFormattedScalarInBuffer<T>(T value, ReadOnlySpan<char> format)
        where T : ISpanFormattable
    {
        if (_chars is null || _pendingTag is not null || _pendingAnchor is not null || _isJsonSchema)
            return false;

        WriteValuePrefixForScalar();
        if (_chars.Length - _charCount < FormattedScalarLength)
        {
            FlushBufferedOutput();
        }

        if (value.TryFormat(_chars.AsSpan(_charCount, FormattedScalarLength), out var written, format, CultureInfo.InvariantCulture))
        {
            _charCount += written;
        }
        else
        {
            Write(value.ToString(format.ToString(), CultureInfo.InvariantCulture));
        }

        CompleteValueAfterScalar();
        return true;
    }

    private void WriteNumberScalar<T>(T value)
        where T : ISpanFormattable
    {
        if (TryWriteFormattedScalarInBuffer(value, format: default))
            return;

        Span<char> buffer = stackalloc char[64];
        if (value.TryFormat(buffer, out var written, format: default, CultureInfo.InvariantCulture))
        {
            WritePlainScalar(buffer[..written]);
            return;
        }

        WritePlainScalar(value.ToString(format: null, CultureInfo.InvariantCulture));
    }

    private void WriteFormattableScalar<T>(T value, ReadOnlySpan<char> format, bool plainSafe)
        where T : IFormattable
    {
        if (value is ISpanFormattable spanFormattable)
        {
            // A value that does not fit in the buffer, such as a large BigInteger, is formatted as a string below.
            Span<char> buffer = stackalloc char[64];
            if (spanFormattable.TryFormat(buffer, out var written, format, CultureInfo.InvariantCulture))
            {
                if (plainSafe)
                {
                    WritePlainScalar(buffer[..written]);
                    return;
                }

                WriteScalar(buffer[..written]);
                return;
            }
        }

        var formatString = format.Length == 0
            ? null
            : new string(format);
        var text = value.ToString(formatString, CultureInfo.InvariantCulture);
        if (text is null)
        {
            throw new InvalidOperationException($"Unable to format scalar value of type '{typeof(T)}'.");
        }

        if (plainSafe)
        {
            WritePlainScalar(text);
            return;
        }

        WriteScalar(text);
    }

    private void WriteScalarCore(string value, bool isKey)
    {
        WriteScalarCore(value.AsSpan(), isKey);
    }

    /// <summary>Writes the text of a non-null scalar so that it is not read back as null.</summary>
    /// <remarks>
    /// The empty scalar is already quoted by <see cref="WriteScalarCore(ReadOnlySpan{char}, bool)"/>. The other
    /// spellings of null (<c>null</c>, <c>Null</c>, <c>NULL</c>, <c>~</c>) are quoted here, whatever the schema, so
    /// the text of an enum name, a URI, or a custom converter never turns into a null.
    /// </remarks>
    private void WriteNonNullScalarCore(ReadOnlySpan<char> value)
    {
        if (value.Length != 0 && YamlScalar.IsNull(value))
        {
            Write('"');
            WriteEscaped(value);
            Write('"');
            return;
        }

        WriteScalarCore(value, isKey: false);
    }

    private void WriteScalarCore(ReadOnlySpan<char> value, bool isKey)
    {
        if (value.Length == 0)
        {
            Write("''");
            return;
        }

        if (IsPlainSafe(value, isKey) && IsPlainAllowedBySchema(value))
        {
            Write(value);
            return;
        }

        Write('"');
        WriteEscaped(value);
        Write('"');
    }

    /// <summary>
    /// Writes the line break, the indentation, the name and the ':' of a block mapping key in one copy to the buffer,
    /// which is what the general path writes for a name that is already known to be written plain, such as the name of a
    /// member written before: the key style cache holds no name that starts with a document marker, and no other check
    /// of the general path depends on the position of the key.
    /// </summary>
    private bool TryWriteCachedPlainBlockKey(string name, ScalarStyle style, ref ContainerFrame frame)
    {
        if (style is not ScalarStyle.Any || _pendingTag is not null || _pendingAnchor is not null || _suppressNextNewLine || _chars is not { } chars || _keyStyles is not { } keyStyles)
            return false;

        // A plain key is explicit only when it is longer than 1024 characters
        if (name.Length > 1024)
            return false;

        var index = RuntimeHelpers.GetHashCode(name) & (KeyStyleCacheSize - 1);
        ref var entry = ref keyStyles[index];
        if (!ReferenceEquals(entry.Name, name) || entry.IsFlow)
        {
            entry = ref keyStyles[index ^ 1];
            if (!ReferenceEquals(entry.Name, name) || entry.IsFlow)
                return false;
        }

        if (entry.Style is not ScalarStyle.Plain)
            return false;

        // What EnsureContainerStarted, WriteNewLine and WriteIndent write before the key
        int prefixLength;
        int indent;
        switch (frame.PendingStart)
        {
            case PendingStartKind.SequenceItemCompact:
                prefixLength = 1;
                indent = 0;
                break;

            case PendingStartKind.None when !frame.HasContent:
                return false;

            case PendingStartKind.Root:
                return false;

            default:
                prefixLength = 1;
                indent = frame.Indent;
                break;
        }

        var length = prefixLength + indent + name.Length + 1;
        if (length > chars.Length - _charCount)
            return false;

        var destination = chars.AsSpan(_charCount, length);
        destination[0] = frame.PendingStart is PendingStartKind.SequenceItemCompact ? ' ' : '\n';
        destination.Slice(prefixLength, indent).Fill(' ');
        name.CopyTo(destination[(prefixLength + indent)..]);
        destination[^1] = ':';
        _charCount += length;

        frame.PendingStart = PendingStartKind.None;
        frame.HasContent = true;
        frame.ExpectingKey = false;
        return true;
    }

    /// <summary>
    /// Gets or sets a value indicating whether every key of a <see cref="YamlEncodedName"/> is written by the general path
    /// of <see cref="WritePropertyName(string)"/>, even the ones of <see cref="TryWriteEncodedBlockEntry(YamlEncodedName, string?)"/>. The tests set it,
    /// to check that both ways write the same text.
    /// </summary>
    internal bool WritesEveryEncodedNameInFull { get; set; }

    /// <summary>
    /// Writes a block mapping key of a <see cref="YamlEncodedName"/> that is written plain, as <see cref="TryWriteCachedPlainBlockKey"/>
    /// does, and its value when it is a string that <see cref="IsUnambiguousPlainString"/> writes plain, after its space, as
    /// <see cref="WriteString(string?)"/> does: the entry in one copy to the buffer.
    /// </summary>
    /// <param name="name">The key.</param>
    /// <param name="value">The value, or <see langword="null"/> to write the key only.</param>
    /// <returns><see langword="false"/> when the key or the value is not such a key or value, or not at a key position: nothing is written.</returns>
    private bool TryWriteEncodedBlockEntry(YamlEncodedName name, string? value)
    {
        if (WritesEveryEncodedNameInFull || !name.IsPlainBlockKey || !_preferPlainStyle || _isJsonSchema || _depth == 0 || IsFlow || _pendingTag is not null || _pendingAnchor is not null || _suppressNextNewLine || _chars is not { } chars)
            return false;

        ref var frame = ref _frames[_depth - 1];
        if (frame.Kind is not ContainerKind.Mapping || !frame.ExpectingKey)
            return false;

        // What EnsureContainerStarted, WriteNewLine and WriteIndent write before the key
        int prefixLength;
        int indent;
        switch (frame.PendingStart)
        {
            case PendingStartKind.SequenceItemCompact:
                prefixLength = 1;
                indent = 0;
                break;

            case PendingStartKind.None when !frame.HasContent:
                return false;

            case PendingStartKind.Root:
                return false;

            default:
                prefixLength = 1;
                indent = frame.Indent;
                break;
        }

        var keyText = name.Name;
        var keyLength = prefixLength + indent + keyText.Length + 1;
        var length = value is null ? keyLength : keyLength + 1 + value.Length;
        if (length > chars.Length - _charCount || (value is not null && !IsUnambiguousPlainString(value)))
            return false;

        var destination = chars.AsSpan(_charCount, length);
        destination[0] = frame.PendingStart is PendingStartKind.SequenceItemCompact ? ' ' : '\n';
        destination.Slice(prefixLength, indent).Fill(' ');
        keyText.CopyTo(destination[(prefixLength + indent)..]);
        destination[keyLength - 1] = ':';
        if (value is not null)
        {
            destination[keyLength] = ' ';
            value.CopyTo(destination[(keyLength + 1)..]);
        }

        _charCount += length;

        frame.PendingStart = PendingStartKind.None;
        frame.HasContent = true;

        // After the value, the mapping expects its next key, as CompleteValueAfterScalar sets
        frame.ExpectingKey = value is not null;
        return true;
    }

    /// <summary>
    /// Writes a block mapping entry of a <see cref="YamlEncodedName"/> as <see cref="TryWriteEncodedBlockEntry(YamlEncodedName, string?)"/>
    /// does, with a number that <see cref="WriteScalar(long)"/> writes plain as it is
    /// formatted: the number is formatted to the buffer after the key, and nothing is written when it does not fit.
    /// </summary>
    private bool TryWriteEncodedBlockEntry<T>(YamlEncodedName name, T value)
        where T : ISpanFormattable
    {
        if (!TryGetEncodedBlockKeyLayout(name, out var prefixLength, out var indent, out var chars))
            return false;

        var keyLength = prefixLength + indent + name.Name.Length + 1;
        if (keyLength + 1 + FormattedScalarLength > chars.Length - _charCount)
            return false;

        var destination = chars.AsSpan(_charCount);
        if (!value.TryFormat(destination.Slice(keyLength + 1, FormattedScalarLength), out var written, format: default, CultureInfo.InvariantCulture))
            return false;

        WriteEncodedBlockKey(destination, name, prefixLength, indent);
        destination[keyLength] = ' ';
        CompleteEncodedBlockEntry(keyLength + 1 + written, hasValue: true);
        return true;
    }

    private bool TryWriteEncodedBlockEntry(YamlEncodedName name, bool value)
    {
        if (!TryGetEncodedBlockKeyLayout(name, out var prefixLength, out var indent, out var chars))
            return false;

        var text = value ? "true" : "false";
        var keyLength = prefixLength + indent + name.Name.Length + 1;
        var length = keyLength + 1 + text.Length;
        if (length > chars.Length - _charCount)
            return false;

        var destination = chars.AsSpan(_charCount, length);
        WriteEncodedBlockKey(destination, name, prefixLength, indent);
        destination[keyLength] = ' ';
        text.CopyTo(destination[(keyLength + 1)..]);
        CompleteEncodedBlockEntry(length, hasValue: true);
        return true;
    }

    /// <summary>
    /// Writes a block mapping entry of a <see cref="YamlEncodedName"/> and a string that <see cref="IsUnambiguousPlainString"/>
    /// does not recognize, with the analysis of <see cref="WriteStringCore"/>: a plain string after the key in one copy, and
    /// a string to quote with the escapes of <see cref="WriteEscaped"/> right after the key.
    /// </summary>
    /// <returns><see langword="false"/> when the key or the value is not such a key or value, or not at a key position: nothing is written.</returns>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool TryWriteEncodedBlockEntryWithAnalysis(YamlEncodedName name, string value)
    {
        // An empty string and a style other than Any have their own paths, and the quoting of a document marker depends on
        // the column of the value, which the analysis below does not know
        if (value.Length == 0 || _stringStyle is not ScalarStyle.Any || StartsWithDocumentMarker(value) || !TryGetEncodedBlockKeyLayout(name, out var prefixLength, out var indent, out var chars))
            return false;

        var keyLength = prefixLength + indent + name.Name.Length + 1;
        if (keyLength + 1 > chars.Length - _charCount)
            return false;

        // The analysis of WriteStringCore after IsUnambiguousPlainString, for a value that follows its key
        var isPlain = _preferPlainStyle && IsPlainSafe(value, isKey: false, isFlow: false, writer: null) && !ShouldQuoteAmbiguousScalar(value) && IsPlainAllowedBySchema(value);
        if (isPlain && keyLength + 1 + value.Length > chars.Length - _charCount)
            return false;

        var destination = chars.AsSpan(_charCount);
        WriteEncodedBlockKey(destination, name, prefixLength, indent);
        destination[keyLength] = ' ';
        if (isPlain)
        {
            value.CopyTo(destination[(keyLength + 1)..]);
            CompleteEncodedBlockEntry(keyLength + 1 + value.Length, hasValue: true);
            return true;
        }

        CompleteEncodedBlockEntry(keyLength + 1, hasValue: true);
        Write('"');
        WriteEscaped(value);
        Write('"');
        return true;
    }

    // Whether the next key can be the key of a YamlEncodedName written in one copy, and what EnsureContainerStarted,
    // WriteNewLine and WriteIndent write before it: a line break or a space, and the indentation
    private bool TryGetEncodedBlockKeyLayout(YamlEncodedName name, out int prefixLength, out int indent, [NotNullWhen(true)] out char[]? chars)
    {
        prefixLength = 0;
        indent = 0;
        chars = _chars;
        if (WritesEveryEncodedNameInFull || !name.IsPlainBlockKey || !_preferPlainStyle || _isJsonSchema || _depth == 0 || IsFlow || _pendingTag is not null || _pendingAnchor is not null || _suppressNextNewLine || chars is null)
            return false;

        ref var frame = ref _frames[_depth - 1];
        if (frame.Kind is not ContainerKind.Mapping || !frame.ExpectingKey)
            return false;

        switch (frame.PendingStart)
        {
            case PendingStartKind.SequenceItemCompact:
                prefixLength = 1;
                return true;

            case PendingStartKind.None when !frame.HasContent:
                return false;

            case PendingStartKind.Root:
                return false;

            default:
                prefixLength = 1;
                indent = frame.Indent;
                return true;
        }
    }

    private void WriteEncodedBlockKey(Span<char> destination, YamlEncodedName name, int prefixLength, int indent)
    {
        destination[0] = _frames[_depth - 1].PendingStart is PendingStartKind.SequenceItemCompact ? ' ' : '\n';
        destination.Slice(prefixLength, indent).Fill(' ');
        name.Name.CopyTo(destination[(prefixLength + indent)..]);
        destination[prefixLength + indent + name.Name.Length] = ':';
    }

    private void CompleteEncodedBlockEntry(int length, bool hasValue)
    {
        _charCount += length;
        ref var frame = ref _frames[_depth - 1];
        frame.PendingStart = PendingStartKind.None;
        frame.HasContent = true;

        // After the value, the mapping expects its next key, as CompleteValueAfterScalar sets
        frame.ExpectingKey = hasValue;
    }

    /// <summary>
    /// Gets or sets a value indicating whether every dictionary key is written by the general path of
    /// <see cref="WritePropertyName(string)"/>, even the ones of <see cref="TryWriteUnambiguousPlainBlockKey"/>. The tests set it,
    /// to check that both ways write the same text.
    /// </summary>
    internal bool WritesEveryDictionaryKeyInFull { get; set; }

    /// <summary>
    /// Writes a block mapping key as <see cref="TryWriteCachedPlainBlockKey"/> does, for a key that is not in the key style
    /// cache but that <see cref="IsUnambiguousPlainKey"/> recognizes as plain.
    /// </summary>
    /// <returns><see langword="false"/> when the key is not such a key, or not at a key position: nothing is written.</returns>
    private bool TryWriteUnambiguousPlainBlockKey(string name)
    {
        if (WritesEveryDictionaryKeyInFull || _depth == 0 || IsFlow || _pendingTag is not null || _pendingAnchor is not null || _suppressNextNewLine || _chars is not { } chars)
            return false;

        ref var frame = ref _frames[_depth - 1];
        if (frame.Kind is not ContainerKind.Mapping || !frame.ExpectingKey)
            return false;

        // What EnsureContainerStarted, WriteNewLine and WriteIndent write before the key
        int prefixLength;
        int indent;
        switch (frame.PendingStart)
        {
            case PendingStartKind.SequenceItemCompact:
                prefixLength = 1;
                indent = 0;
                break;

            case PendingStartKind.None when !frame.HasContent:
                return false;

            case PendingStartKind.Root:
                return false;

            default:
                prefixLength = 1;
                indent = frame.Indent;
                break;
        }

        var length = prefixLength + indent + name.Length + 1;
        if (length > chars.Length - _charCount || !IsUnambiguousPlainKey(name))
            return false;

        var destination = chars.AsSpan(_charCount, length);
        destination[0] = frame.PendingStart is PendingStartKind.SequenceItemCompact ? ' ' : '\n';
        destination.Slice(prefixLength, indent).Fill(' ');
        name.CopyTo(destination[(prefixLength + indent)..]);
        destination[^1] = ':';
        _charCount += length;

        frame.PendingStart = PendingStartKind.None;
        frame.HasContent = true;
        frame.ExpectingKey = false;
        return true;
    }

    // The style of a key that is written again and again, such as the name of a member: it only depends on the text and
    // on whether the key is in a flow collection, except for a text that starts with "---" or "...", which is a document
    // marker at the first column
    private ScalarStyle GetPropertyNameStyle(string name, ScalarStyle style)
    {
        if (style is not ScalarStyle.Any || _pendingTag is not null)
            return GetKeyStyle(name, style);

        // A name has two entries it can be kept in, so the names of a type that share an entry do not replace each other
        _keyStyles ??= new KeyStyle[KeyStyleCacheSize];
        var index = RuntimeHelpers.GetHashCode(name) & (KeyStyleCacheSize - 1);
        ref var entry = ref _keyStyles[index];
        var isFlow = IsFlow;
        if (ReferenceEquals(entry.Name, name) && entry.IsFlow == isFlow)
            return entry.Style;

        ref var otherEntry = ref _keyStyles[index ^ 1];
        if (ReferenceEquals(otherEntry.Name, name) && otherEntry.IsFlow == isFlow)
            return otherEntry.Style;

        var resolved = GetKeyStyle(name, style);
        if (!StartsWithDocumentMarker(name))
        {
            if (entry.Name is not null && otherEntry.Name is null)
            {
                otherEntry = new KeyStyle(name, isFlow, resolved);
            }
            else
            {
                entry = new KeyStyle(name, isFlow, resolved);
            }
        }

        return resolved;
    }

    /// <summary>Selects the style a mapping key is written with.</summary>
    /// <param name="value">The key name.</param>
    /// <param name="style">The requested style, or <see cref="ScalarStyle.Any"/> to let the writer choose.</param>
    /// <returns><see cref="ScalarStyle.Plain"/>, <see cref="ScalarStyle.SingleQuoted"/>, or <see cref="ScalarStyle.DoubleQuoted"/>.</returns>
    /// <remarks>An explicit tag decides how the key resolves, so only an untagged key is checked against the schema.</remarks>
    internal ScalarStyle GetKeyStyle(ReadOnlySpan<char> value, ScalarStyle style)
    {
        // An empty key has no plain form that reads back as a key, so it is always written as ''.
        if (value.Length == 0)
        {
            return ScalarStyle.SingleQuoted;
        }

        return style switch
        {
            // A plain "<<" key was read as the merge key, so it is only quoted when the writer picks the style.
            ScalarStyle.Plain when IsPlainSafe(value, isKey: false) && (_pendingTag is not null || IsPlainAllowedBySchema(value)) => ScalarStyle.Plain,
            ScalarStyle.SingleQuoted when CanWriteSingleQuotedScalar(value) => ScalarStyle.SingleQuoted,
            // A plain "null" or "~" key is read back as a null key, which no dictionary accepts.
            ScalarStyle.Any when Options.ScalarStylePreferences.PreferPlainStyle && IsPlainSafe(value, isKey: true) && !YamlScalar.IsNull(value) && (_pendingTag is not null || IsPlainAllowedBySchema(value)) => ScalarStyle.Plain,
            _ => ScalarStyle.DoubleQuoted,
        };
    }

    private void WriteKeyScalar(ReadOnlySpan<char> value, ScalarStyle style)
    {
        switch (style)
        {
            case ScalarStyle.Plain:
                Write(value);
                break;

            case ScalarStyle.SingleQuoted:
                WriteSingleQuotedScalar(value);
                break;

            default:
                Write('"');
                WriteEscaped(value);
                Write('"');
                break;
        }
    }

    private void WriteStringCore(ReadOnlySpan<char> value, bool isKey)
    {
        if (!isKey && IsUnambiguousPlainString(value))
        {
            Write(value);
            return;
        }

        if (value.Length == 0)
        {
            Write("''");
            return;
        }

        if (!isKey && TryWriteStyledString(value))
        {
            return;
        }

        // A string that cannot be plain, such as one with a line break, is quoted whether it reads as another value or not:
        // the parsers of the other values are only run for a string that can be plain
        if (!_preferPlainStyle || !IsPlainSafe(value, isKey) || ShouldQuoteAmbiguousScalar(value) || !IsPlainAllowedBySchema(value))
        {
            Write('"');
            WriteEscaped(value);
            Write('"');
            return;
        }

        Write(value);
    }

    /// <summary>Writes <paramref name="value"/> using the requested string style.</summary>
    /// <param name="value">The string value to write.</param>
    /// <returns>
    /// <see langword="true"/> when the value was written; <see langword="false"/> when the requested style cannot
    /// represent it and the automatic style must be used instead.
    /// </returns>
    private bool TryWriteStyledString(ReadOnlySpan<char> value)
    {
        switch (_stringStyle)
        {
            case ScalarStyle.Literal or ScalarStyle.Folded:
                return TryWriteBlockScalar(value, _stringStyle);

            case ScalarStyle.SingleQuoted:
                return TryWriteSingleQuotedScalar(value);

            case ScalarStyle.DoubleQuoted:
                Write('"');
                WriteEscaped(value);
                Write('"');
                return true;

            // A plain string that reads as a null, a boolean, or a number would not be read back as that string.
            case ScalarStyle.Plain when IsPlainSafe(value, isKey: false) && !ShouldQuoteAmbiguousScalar(value) && IsPlainAllowedBySchema(value):
                Write(value);
                return true;

            default:
                return false;
        }
    }

    private bool TryWriteSingleQuotedScalar(ReadOnlySpan<char> value)
    {
        if (!CanWriteSingleQuotedScalar(value))
        {
            return false;
        }

        WriteSingleQuotedScalar(value);
        return true;
    }

    private static bool CanWriteSingleQuotedScalar(ReadOnlySpan<char> value)
    {
        foreach (var c in value)
        {
            // A line break inside a single-quoted scalar is folded when it is read back, and a control character
            // can only be represented by a double-quoted escape.
            if (IsLineBreak(c) || c == '\uFEFF' || (c != '\t' && !Emitter.IsPrintable(c)))
            {
                return false;
            }
        }

        return true;
    }

    private void WriteSingleQuotedScalar(ReadOnlySpan<char> value)
    {
        Write('\'');
        foreach (var c in value)
        {
            if (c == '\'')
            {
                Write("''");
            }
            else
            {
                Write(c);
            }
        }

        Write('\'');
    }

    /// <summary>Writes <paramref name="value"/> using the literal (<c>|</c>) or folded (<c>&gt;</c>) block style.</summary>
    /// <returns><see langword="true"/> when the value was written as a block scalar.</returns>
    private bool TryWriteBlockScalar(ReadOnlySpan<char> value, ScalarStyle style)
    {
        // A block scalar spans several lines, so it has no meaning inside a flow collection.
        if (IsFlow || !TryAnalyzeBlockScalar(value, style, out var body, out var trailingBreaks, out var needsIndentIndicator))
        {
            return false;
        }

        Write(style == ScalarStyle.Literal ? '|' : '>');

        if (needsIndentIndicator)
        {
            Write((char)('0' + Options.IndentSize));
        }

        if (trailingBreaks == 0)
        {
            Write('-');
        }
        else if (trailingBreaks > 1)
        {
            Write('+');
        }

        var parentIndent = _depth == 0 ? 0 : _frames[_depth - 1].Indent;
        WriteBlockScalarBody(body, style, parentIndent + Options.IndentSize);

        if (trailingBreaks > 1)
        {
            // A "keep" block scalar owns every trailing line break, including the one that separates it from the
            // node that follows, so that separator is written here instead.
            for (var i = 0; i < trailingBreaks; i++)
            {
                Write('\n');
            }

            _suppressNextNewLine = true;
        }

        return true;
    }

    /// <summary>Determines whether <paramref name="value"/> round-trips through a block scalar.</summary>
    /// <param name="value">The string value to write.</param>
    /// <param name="style">The block style to use.</param>
    /// <param name="body">The value without its trailing line breaks.</param>
    /// <param name="trailingBreaks">The number of line breaks at the end of the value, which selects the chomping indicator.</param>
    /// <param name="needsIndentIndicator">Whether the content indentation must be stated explicitly.</param>
    private bool TryAnalyzeBlockScalar(ReadOnlySpan<char> value, ScalarStyle style, out ReadOnlySpan<char> body, out int trailingBreaks, out bool needsIndentIndicator)
    {
        needsIndentIndicator = false;
        trailingBreaks = 0;
        body = value;

        while (body.Length > 0 && body[^1] == '\n')
        {
            body = body[..^1];
            trailingBreaks++;
        }

        // A block scalar needs at least one content line, and a blank at the very end would be read back as
        // trailing whitespace that a reader is free to drop.
        if (body.Length == 0 || body[^1] is ' ' or '\t')
        {
            return false;
        }

        var isLineStart = true;
        for (var i = 0; i < body.Length; i++)
        {
            var c = body[i];
            if (c == '\n')
            {
                if (i > 0 && body[i - 1] is ' ' or '\t')
                {
                    return false;
                }

                isLineStart = true;
                continue;
            }

            // Any other line break is normalized to a line feed when the block scalar is read back, and a
            // control character can only be represented by a double-quoted escape.
            if (char.IsHighSurrogate(c) && i + 1 < body.Length && char.IsLowSurrogate(body[i + 1]))
            {
                // A character outside of the Basic Multilingual Plane is printable
                i++;
            }
            else if (IsLineBreak(c) || c == '\uFEFF' || (c != '\t' && !Emitter.IsPrintable(c)))
            {
                return false;
            }

            if (isLineStart)
            {
                // Indentation is written with spaces, and a reader stops at a tab where it expects one.
                if (c == '\t')
                {
                    return false;
                }

                // A folded scalar reads a more-indented line literally and stops folding around it, so a line
                // that starts with a blank would not round-trip.
                if (c == ' ' && style == ScalarStyle.Folded)
                {
                    return false;
                }
            }

            isLineStart = false;
        }

        // The content indentation is detected from the first non-empty line, so a value that starts with a blank
        // or with an empty line has to state it explicitly. YAML writes that indicator as a single digit.
        if (body[0] is ' ' or '\n')
        {
            if (style == ScalarStyle.Folded || Options.IndentSize > 9)
            {
                return false;
            }

            needsIndentIndicator = true;
        }

        return true;
    }

    private void WriteBlockScalarBody(ReadOnlySpan<char> body, ScalarStyle style, int contentIndent)
    {
        var isFirstLine = true;
        var previousLineWasEmpty = false;

        for (var start = 0; ;)
        {
            var index = body[start..].IndexOf('\n');
            var end = index < 0 ? body.Length : start + index;
            var line = body[start..end];

            // Folding turns a single line break into a space, so a line break in the value is written as a blank
            // line unless the previous line was already blank.
            var breaks = !isFirstLine && style == ScalarStyle.Folded && !previousLineWasEmpty ? 2 : 1;
            for (var i = 0; i < breaks; i++)
            {
                Write('\n');
            }

            // An empty line is left empty so the document carries no trailing whitespace.
            if (!line.IsEmpty)
            {
                WriteIndent(contentIndent);
                Write(line);
            }

            if (index < 0)
            {
                return;
            }

            isFirstLine = false;
            previousLineWasEmpty = line.IsEmpty;
            start = end + 1;
        }
    }

    internal bool ShouldQuoteAmbiguousScalar(ReadOnlySpan<char> value)
    {
        if (!Options.ScalarStylePreferences.PreferQuotedForAmbiguousScalars)
        {
            return false;
        }

        if (value.Equals("<<", StringComparison.Ordinal))
        {
            return true;
        }

        return YamlScalar.IsNull(value) || ReadsAsBooleanOrNumber(value);
    }

    /// <summary>Determines whether a plain scalar with this text is read back as a boolean, a number, or another value that is neither a string nor null, such as a timestamp of the extended schema.</summary>
    internal bool ReadsAsBooleanOrNumber(ReadOnlySpan<char> value)
    {
        // A boolean, a number, a schema value such as a timestamp, and a .NET spelling such as "NaN" or "Infinity" start
        // with a digit, a sign, '.', or one of these letters, after optional whitespace: the parsers are not run for the
        // other texts, such as most names and sentences.
        if (value.Length > 0 && value[0] < 0x80 && !char.IsWhiteSpace(value[0]) && !NonStringScalarStarts.Contains(value[0]))
        {
            return false;
        }

        if (YamlScalar.IsNull(value))
        {
            return false;
        }

        // The parsers ignore the white space around the text, and no other: a text without it keeps its length and its
        // inner spaces
        var hasNoSurroundingWhiteSpace = !char.IsWhiteSpace(value[0]) && !char.IsWhiteSpace(value[^1]);

        // An integer or a floating-point number starts with a digit, a sign or '.': the number parsers are not run for a
        // text that starts with a letter, whose other readings are checked below
        if (char.IsAsciiLetter(value[0]))
        {
            // The longest of these readings is "Infinity": a longer word, such as most names, is a string
            if (hasNoSurroundingWhiteSpace && value.Length > MaxNonStringWordLength)
                return false;

            return YamlScalar.TryParseBool(value, out _) ||
                   YamlScalar.ResolvesToNonString(value, Options.Schema) ||
                   IsNamedFloatingPointLiteral(value);
        }

        // A boolean or a number has no inner space, such as the one of an address: only the values of the schema, such as
        // a timestamp of the extended schema, can have one. .NET ignores the NUL characters at the end, after the white space.
        if (hasNoSurroundingWhiteSpace && value.Contains(' ') && value[^1] is not '\0')
            return YamlScalar.ResolvesToNonString(value, Options.Schema);

        // Without white space before it, a text that does not start with a letter is not a boolean, and is a number or a value
        // of the core or JSON schema only when it is made of the characters of the numbers that the parsers and .NET read:
        // the parsers are not run for a text such as "250m" or "--port=8080". The extended schema has other values, such as
        // timestamps.
        if (!char.IsWhiteSpace(value[0]) && Options.Schema is not YamlSchemaKind.Extended && value.ContainsAnyExcept(NumberCharacters))
            return false;

        // Without the schema, an integer beyond the range of long, such as "0x10000000000000000" or a long "0b" number, is
        // read as a ulong or a BigInteger, whatever the schema: the double parser does not read the base prefixes
        return YamlScalar.TryParseBool(value, out _) ||
               YamlScalar.TryParseInt64(value, out _) ||
               YamlScalar.TryParseDouble(value, out _) ||
               YamlScalar.TryParseBigInteger(value, out _) ||
               YamlScalar.ResolvesToNonString(value, Options.Schema) ||
               IsNamedFloatingPointLiteral(value);
    }

    /// <remarks>
    /// "NaN" and "Infinity" are strings in YAML, but they are quoted anyway, as a reader that parses numbers with .NET
    /// would read them as floating-point values.
    /// </remarks>
    private static bool IsNamedFloatingPointLiteral(ReadOnlySpan<char> value)
    {
        if (value.Length == 0 || !char.IsAsciiLetter(value[^1]))
            return false;

        // .NET reads "NaN" and "Infinity" in any casing, with white space around them and a sign: the words
        // are compared instead of running the parser, which costs more than the rest of the analysis for a word such as "TCP"
        var word = value.Trim();
        if (word.Length > 0 && word[0] is '+' or '-')
        {
            word = word[1..];
        }

        return word.Equals("NaN", StringComparison.OrdinalIgnoreCase) || word.Equals("Infinity", StringComparison.OrdinalIgnoreCase);
    }

    // The characters of the numbers that YamlScalar and .NET read: digits, signs, '.', underscores, the exponent, the prefixes
    // and digits of the bases, the letters of "Infinity" and "NaN", the white space that the parsers ignore, and the NUL
    // characters that .NET ignores at the end of a number
    private static readonly SearchValues<char> NumberCharacters = SearchValues.Create("0123456789+-._~<xXoObBabcdefABCDEFinftyINFTYa \t\n\v\f\r\0");

    private static bool RequiresExplicitKey(ReadOnlySpan<char> value, ScalarStyle style)
    {
        // An implicit key may span at most 1024 characters of YAML, including quotes and escapes.
        switch (style)
        {
            case ScalarStyle.Plain:
                return value.Length > 1024;

            case ScalarStyle.SingleQuoted:
                return value.Length + value.Count('\'') + 2 > 1024;
        }

        var length = 2;
        foreach (var c in value)
        {
            length += c switch
            {
                '\\' or '"' or '\n' or '\r' or '\t' => 2,
                _ when (!Emitter.IsPrintable(c) && !char.IsSurrogate(c)) || IsLineBreak(c) || c == '\uFEFF' => 6,
                _ => 1,
            };

            if (length > 1024)
            {
                return true;
            }
        }

        return false;
    }

    private static readonly SearchValues<char> NonStringScalarStarts = SearchValues.Create("0123456789+-.~<tTfFyYnNoOiI");

    // The length of "Infinity", the longest word that reads as a value other than a string: the keywords of the schemas,
    // such as "false", are shorter
    private const int MaxNonStringWordLength = 8;

    // The printable ASCII characters that a double-quoted scalar contains as is: all but the quote and the backslash
    private static readonly SearchValues<char> EscapeFreeCharacters = SearchValues.Create(" !#$%&'()*+,-./0123456789:;<=>?@ABCDEFGHIJKLMNOPQRSTUVWXYZ[]^_`abcdefghijklmnopqrstuvwxyz{|}~");

    // Letters, digits, space, and punctuation that is neither an indicator nor a line break: no rule of IsPlainSafe
    // applies to them, wherever they appear in the scalar and whatever the context.
    private static readonly SearchValues<char> PlainSafeCharacters = SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789 -_./+=~;$()<^\\");

    /// <summary>
    /// Determines whether a string value is written plain with the checks of <see cref="WriteStringCore"/>, for the most
    /// common strings: a string that starts with a letter that no null, boolean, number, timestamp or indicator starts
    /// with, that does not end with a space, and whose characters have no meaning in a plain scalar.
    /// </summary>
    private bool IsUnambiguousPlainString(ReadOnlySpan<char> value)
    {
        return (_stringStyle is ScalarStyle.Plain || (_stringStyle is ScalarStyle.Any && _preferPlainStyle)) &&
            !_isJsonSchema &&
            value.Length > 0 &&
            char.IsAsciiLetter(value[0]) &&
            !NonStringScalarStarts.Contains(value[0]) &&
            value[^1] != ' ' &&
            !value[1..].ContainsAnyExcept(IsFlow ? PlainSafeCharacters : BlockPlainSafeCharacters);
    }

    /// <summary>
    /// Determines whether an untagged key that the writer picks the style of is written plain, with the checks of
    /// <see cref="GetKeyStyle"/>, for the most common keys: the checks of <see cref="IsUnambiguousPlainString"/>, which
    /// exclude the null, the merge key and the document markers, and a length that keeps the key implicit.
    /// </summary>
    /// <summary>
    /// The checks of <see cref="IsUnambiguousPlainKey"/> that do not depend on the options, for a key of a block mapping:
    /// the options that the writer checks for a <see cref="YamlEncodedName"/> are the plain style and the schema.
    /// </summary>
    internal static bool IsUnambiguousPlainBlockKeyText(string name)
    {
        // GetKeyStyle for the style Any, without a tag, when the options prefer the plain style and the schema allows it: a
        // plain key that is not a null and stays implicit, checked as if it was at the first column for the document markers
        return name.Length <= 1024 && IsPlainSafe(name, isKey: true, isFlow: false, writer: null) && !YamlScalar.IsNull(name);
    }

    internal bool IsUnambiguousPlainKey(string name)
    {
        return _preferPlainStyle &&
            !_isJsonSchema &&
            name.Length is > 0 and <= 1024 &&
            char.IsAsciiLetter(name[0]) &&
            !NonStringScalarStarts.Contains(name[0]) &&
            name[^1] != ' ' &&
            !name.AsSpan(1).ContainsAnyExcept(IsFlow ? PlainSafeCharacters : BlockPlainSafeCharacters);
    }

    // The characters that have no meaning after the first character of a plain scalar in a block collection: the
    // indicators that only start a node, and the flow indicators. '#' and ':' depend on the characters around them.
    private static readonly SearchValues<char> BlockPlainSafeCharacters = SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789 -_./+=~;$()<^\\&*!|>'\"%@`?{}[],");

    private bool IsPlainSafe(ReadOnlySpan<char> value, bool isKey) => IsPlainSafe(value, isKey, IsFlow, this);

    // The writer gives the position of the scalar, which only matters for a document marker; without it, the scalar is
    // checked as if it was at the first column of a line
    private static bool IsPlainSafe(ReadOnlySpan<char> value, bool isKey, bool isFlow, YamlWriter? writer)
    {
        // Keep it conservative: if in doubt, quote.
        if (value.Length == 0)
        {
            return false;
        }

        // A plain "<<" key is the merge key of the YAML merge extension, so an ordinary key with that name is quoted.
        if (isKey && value.Equals("<<", StringComparison.Ordinal))
        {
            return false;
        }

        if (char.IsWhiteSpace(value[0]) || char.IsWhiteSpace(value[^1]))
        {
            return false;
        }

        // The characters of PlainSafeCharacters pass every check of the loop wherever they appear, so the loop starts
        // at the first other character.
        var firstCharacterToCheck = value.IndexOfAnyExcept(PlainSafeCharacters);
        if (firstCharacterToCheck < 0)
        {
            firstCharacterToCheck = value.Length;
        }

        // Disallow YAML special characters and common ambiguities.
        for (var i = firstCharacterToCheck; i < value.Length; i++)
        {
            var c = value[i];
            if (c == '\t' || IsLineBreak(c))
            {
                return false;
            }

            // Non-printable characters and content byte order marks must be quoted and escaped.
            if (!Emitter.IsPrintable(c) || c == '\uFEFF')
            {
                return false;
            }

            // A flow indicator closes the enclosing collection, but it is an ordinary character in a block context.
            if (isFlow && c is '{' or '}' or '[' or ']' or ',')
            {
                return false;
            }

            // '#' only starts a comment when a space comes before it, so "C# 14" needs no quotes.
            if (c is '#' && (i == 0 || char.IsWhiteSpace(value[i - 1])))
            {
                return false;
            }

            // ':' only separates a key from its value when a space (or the end of the scalar) comes after it,
            // so "12:30" needs no quotes. Inside a flow collection the character closing the collection also
            // ends the scalar, which puts the ':' at its end again.
            if (c is ':' && (i == value.Length - 1 || char.IsWhiteSpace(value[i + 1]) || (isFlow && value[i + 1] is '{' or '}' or '[' or ']' or ',')))
            {
                return false;
            }

            // The remaining indicators only carry a meaning as the first character of a scalar.
            if (i == 0 && c is '{' or '}' or '[' or ']' or ',' or '&' or '*' or '!' or '|' or '>' or '\'' or '"' or '%' or '@' or '`')
            {
                return false;
            }

            // Inside a flow collection a '?' ends the plain scalar, wherever it appears: a leading one is the
            // key indicator, and a later one is a scalar terminator.
            if (isFlow && c == '?')
            {
                return false;
            }

            // The other non-ASCII characters that need no escape only had to pass the checks above, so the ones that follow
            // this one pass them too
            if (c >= 0x80)
            {
                i += CountUnescapedNonAscii(value[(i + 1)..]);
            }

            // The characters of PlainSafeCharacters that follow pass the checks: the loop goes to the next other one
            var next = value[(i + 1)..].IndexOfAnyExcept(PlainSafeCharacters);
            if (next < 0)
            {
                break;
            }

            i += next;
        }

        // A leading '-' or '?' followed by separation/end is a collection/key indicator, not a plain scalar.
        if ((value[0] is '-' or '?') && (value.Length == 1 || char.IsWhiteSpace(value[1])))
        {
            return false;
        }

        // At the first column of a line, "---" and "..." end the current document, so a value starting with one
        // of them has to be quoted. Elsewhere they are ordinary characters.
        if ((writer is null || writer.IsAtLineStart) && StartsWithDocumentMarker(value))
        {
            return false;
        }

        return true;
    }

    /// <summary>Gets a value indicating whether <paramref name="value"/> starts with a YAML document marker.</summary>
    /// <remarks>
    /// A marker ends at the end of the line or at a separation character, so text such as <c>---hello</c> is an
    /// ordinary plain scalar.
    /// </remarks>
    private static bool StartsWithDocumentMarker(ReadOnlySpan<char> value)
    {
        if (value.Length < 3)
        {
            return false;
        }

        if (!value.StartsWith("---", StringComparison.Ordinal) && !value.StartsWith("...", StringComparison.Ordinal))
        {
            return false;
        }

        return value.Length == 3 || value[3] is ' ' or '\t';
    }

    /// <summary>Gets a value indicating whether <paramref name="c"/> is written as an escape rather than verbatim.</summary>
    /// <remarks>
    /// U+0085, U+2028, and U+2029 are ordinary content in YAML 1.2, but they were line breaks in YAML 1.1 and are
    /// not control characters, so <see cref="Emitter.IsPrintable"/> accepts them. They are escaped rather than
    /// written verbatim so a reader cannot fold them, which also keeps the output free of invisible line breaks.
    /// </remarks>
    private static bool IsLineBreak(char c) => c is '\n' or '\r' or '\u0085' or '\u2028' or '\u2029';

    private void WriteEscaped(ReadOnlySpan<char> value)
    {
        for (var i = 0; i < value.Length; i++)
        {
            // The characters that need no escape are written by runs
            var run = value[i..].IndexOfAnyExcept(EscapeFreeCharacters);
            if (run != 0)
            {
                if (run < 0)
                {
                    Write(value[i..]);
                    return;
                }

                Write(value.Slice(i, run));
                i += run;
            }

            var c = value[i];
            if (char.IsSurrogate(c))
            {
                run = CountUnescaped(value[i..]);
                if (run == 0)
                {
                    throw new YamlException("A scalar contains an unpaired UTF-16 surrogate.");
                }

                Write(value.Slice(i, run));
                i += run - 1;
                continue;
            }

            switch (c)
            {
                case '\\':
                    Write("\\\\");
                    break;
                case '"':
                    Write("\\\"");
                    break;
                case '\n':
                    Write("\\n");
                    break;
                case '\r':
                    Write("\\r");
                    break;
                case '\t':
                    Write("\\t");
                    break;
                default:
                    if (!Emitter.IsPrintable(c) || IsLineBreak(c) || c == '\uFEFF')
                    {
                        Write("\\u");
                        Write(((int)c).ToString("X4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        // The characters of a text that is not ASCII are written by runs too
                        run = CountUnescaped(value[i..]);
                        Write(value.Slice(i, run));
                        i += run - 1;
                    }
                    break;
            }
        }
    }

    /// <summary>Counts the characters at the start of a text that a double-quoted scalar contains as is, ASCII or not.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int CountUnescaped(ReadOnlySpan<char> value)
    {
        // The ASCII characters between the other ones, such as spaces, are cheaper to read one by one than to search
        var asciiCount = 0;
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (c >= 0x80)
            {
                asciiCount = 0;
                if (IsUnescapedNonAscii(c))
                    continue;

                if (!char.IsHighSurrogate(c) || i + 1 >= value.Length || !char.IsLowSurrogate(value[i + 1]))
                    return i;

                i++;
            }
            else if (c is < ' ' or '"' or '\\' or '\x7F')
            {
                return i;
            }
            else if (++asciiCount == 8)
            {
                // Back to a text that is ASCII
                asciiCount = 0;
                var run = value[(i + 1)..].IndexOfAnyExcept(EscapeFreeCharacters);
                if (run < 0)
                    return value.Length;

                i += run;
            }
        }

        return value.Length;
    }

    /// <summary>Counts the characters at the start of a text that are not ASCII, need no escape and are not surrogates.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int CountUnescapedNonAscii(ReadOnlySpan<char> value)
    {
        var count = 0;
        while (count < value.Length && IsUnescapedNonAscii(value[count]))
        {
            count++;
        }

        return count;
    }

    // The characters from U+0080 that Emitter.IsPrintable accepts, but the line breaks of YAML 1.1 and the byte order mark
    private static bool IsUnescapedNonAscii(char c)
        => c is (>= '\u00A0' and < '\u2028') or (> '\u2029' and < '\uD800') or (>= '\uE000' and <= '\uFFFD' and not '\uFEFF');

    private void WritePlainScalar(string value)
    {
        WritePlainScalar(value.AsSpan());
    }

    private void WritePlainScalar(ReadOnlySpan<char> value)
    {
        // An explicit tag decides how the scalar resolves, so only an untagged scalar is checked against the schema.
        var quote = _pendingTag is null && !IsPlainAllowedBySchema(value);
        WriteValuePrefixForScalar();
        WriteNodeProperties(writeLeadingSpace: false, writeTrailingSpace: true);
        if (quote)
        {
            Write('"');
            WriteEscaped(value);
            Write('"');
        }
        else
        {
            Write(value);
        }

        CompleteValueAfterScalar();
    }

    /// <summary>Determines whether the schema in use accepts a plain scalar with this text.</summary>
    /// <remarks>
    /// The JSON schema only resolves null, booleans, and numbers from plain scalars, and any other plain scalar is an
    /// error (YAML 1.2 §10.2.2), so dates, identifiers, and strings are quoted.
    /// </remarks>
    private bool IsPlainAllowedBySchema(ReadOnlySpan<char> value)
        => Options.Schema is not YamlSchemaKind.Json || YamlScalar.ResolvesToNonString(value, YamlSchemaKind.Json);

    /// <summary>
    /// Buffers the text in a pooled array, which is written to the destination when it is full and by
    /// <see cref="CompleteBufferedOutput"/>: a fragment is then copied to the array instead of being written by a call
    /// to the destination. The serializer, which owns the writer, calls it; the text of a writer created with a public
    /// constructor is written as it comes.
    /// </summary>
    internal void UseBufferedOutput()
    {
        _chars ??= ArrayPool<char>.Shared.Rent(OutputBufferSize);
        if (_keyStyles is null && s_cachedKeyStyles is { } keyStyles)
        {
            s_cachedKeyStyles = null;
            if (!ReferenceEquals(s_cachedKeyStylesOptions, Options))
            {
                Array.Clear(keyStyles);
            }

            _keyStyles = keyStyles;
        }

        if (_depth == 0 && _frames.Length == 0 && s_cachedFrames is { } frames)
        {
            s_cachedFrames = null;
            _frames = frames;
        }
    }

    /// <summary>Writes the buffered text to the destination and gives back the buffer. The writer then writes the text as it comes.</summary>
    internal void CompleteBufferedOutput()
    {
        FlushBufferedOutput();
        ReleaseBufferedOutput();
    }

    /// <summary>Ends the document with a line break, which the serializer adds after a value that does not end with one.</summary>
    internal void WriteTrailingNewLine() => Write('\n');

    /// <summary>Gives back the buffer without writing the text it holds, after an error.</summary>
    internal void ReleaseBufferedOutput()
    {
        if (_chars is { } chars)
        {
            _chars = null;
            _charCount = 0;
            ArrayPool<char>.Shared.Return(chars);
        }

        if (_keyStyles is { } keyStyles)
        {
            _keyStyles = null;
            s_cachedKeyStyles = keyStyles;
            s_cachedKeyStylesOptions = Options;
        }

        // The frames are given back once every collection is closed: the writer gets new ones if it writes again. They are
        // cleared, so that the cache does not keep the keys of the dictionaries alive.
        if (_depth == 0 && _frames is { Length: > 0 and <= MaxCachedFrameCount } frames)
        {
            _frames = [];
            Array.Clear(frames);
            s_cachedFrames = frames;
        }
    }

    private void FlushBufferedOutput()
    {
        if (_chars is { } chars && _charCount > 0)
        {
            var text = chars.AsSpan(0, _charCount);
            _charCount = 0;
            WriteToDestination(text);
        }
    }

    private void WriteToDestination(ReadOnlySpan<char> value)
    {
        if (_stringBuilder is not null)
        {
            _stringBuilder.Append(value);
        }
        else if (_usesWriterNewLine)
        {
            WriteLinesToWriter(value);
        }
        else
        {
            _writer!.Write(value);
        }

        TrackLastChar(value);
    }

    /// <summary>
    /// Determines whether the line breaks are written with <see cref="TextWriter.WriteLine()"/>. A writer of another type can
    /// do more than writing its <see cref="TextWriter.NewLine"/> there, such as indenting the next line.
    /// </summary>
    private static bool UsesWriterNewLine(TextWriter writer)
    {
        if (writer is Utf8TextWriter or BufferWriterTextWriter)
            return false;

        return writer.NewLine != "\n" || (writer.GetType() != typeof(StringWriter) && writer.GetType() != typeof(StreamWriter));
    }

    private void WriteLinesToWriter(ReadOnlySpan<char> value)
    {
        while (true)
        {
            var index = value.IndexOf('\n');
            var line = index < 0 ? value : value[..index];
            if (!line.IsEmpty)
            {
                _writer!.Write(line);
            }

            if (index < 0)
                return;

            _writer!.WriteLine();
            value = value[(index + 1)..];
        }
    }

    private void Write(string value) => Write(value.AsSpan());

    private void Write(char value)
    {
        if (_chars is { } chars)
        {
            if (_charCount == chars.Length)
            {
                FlushBufferedOutput();
            }

            chars[_charCount++] = value;
            return;
        }

        if (_stringBuilder is not null)
        {
            _stringBuilder.Append(value);
        }
        else if (_usesWriterNewLine && value == '\n')
        {
            _writer!.WriteLine();
        }
        else
        {
            _writer!.Write(value);
        }

        TrackLastChar(value);
    }

    private void Write(ReadOnlySpan<char> value)
    {
        if (_chars is { } chars)
        {
            if (value.Length <= chars.Length - _charCount)
            {
                value.CopyTo(chars.AsSpan(_charCount));
                _charCount += value.Length;
                return;
            }

            FlushBufferedOutput();
            if (value.Length <= chars.Length)
            {
                value.CopyTo(chars);
                _charCount = value.Length;
                return;
            }
        }

        WriteToDestination(value);
    }

    private void Write(StringBuilder value)
    {
        foreach (var chunk in value.GetChunks())
        {
            Write(chunk.Span);
        }
    }

    private void TrackLastChar(char value)
    {
        _hasWrittenChar = true;
        _lastWrittenChar = value;
    }

    private void TrackLastChar(ReadOnlySpan<char> value)
    {
        if (value.Length == 0)
        {
            return;
        }

        _hasWrittenChar = true;
        _lastWrittenChar = value[value.Length - 1];
    }

    private enum ContainerKind
    {
        Mapping,
        Sequence,
    }

    private enum PendingStartKind
    {
        None,
        MappingValue,
        SequenceItem,
        SequenceItemCompact,
        Root,
    }

    /// <summary>
    /// Restores the block sequence item styles that were active before a <see cref="PushBlockSequenceItemStyle"/> call.
    /// </summary>
    public readonly struct BlockSequenceItemStyleScope : IDisposable
    {
        private readonly YamlWriter? _writer;
        private readonly YamlSequenceItemStyle _mappingStyle;
        private readonly YamlSequenceItemStyle _sequenceStyle;

        internal BlockSequenceItemStyleScope(YamlWriter writer, YamlSequenceItemStyle mappingStyle, YamlSequenceItemStyle sequenceStyle)
        {
            _writer = writer;
            _mappingStyle = mappingStyle;
            _sequenceStyle = sequenceStyle;
        }

        /// <summary>Restores the previously active block sequence item styles.</summary>
        public void Dispose()
        {
            _writer?.RestoreBlockSequenceItemStyle(_mappingStyle, _sequenceStyle);
        }
    }

    /// <summary>Restores the string style that was active before a <see cref="PushStringStyle"/> call.</summary>
    public readonly struct StringStyleScope : IDisposable
    {
        private readonly YamlWriter? _writer;
        private readonly ScalarStyle _style;

        internal StringStyleScope(YamlWriter writer, ScalarStyle style)
        {
            _writer = writer;
            _style = style;
        }

        /// <summary>Restores the previously active string style.</summary>
        public void Dispose()
        {
            _writer?.RestoreStringStyle(_style);
        }
    }

    private struct ContainerFrame
    {
        public ContainerFrame(ContainerKind kind, PendingStartKind pendingStart, int indent)
        {
            Kind = kind;
            HasContent = false;
            ExpectingKey = kind == ContainerKind.Mapping;
            PendingStart = pendingStart;
            Indent = indent;
        }

        public ContainerKind Kind;
        public bool HasContent;
        public bool ExpectingKey;

        /// <summary>The collection is the explicit key of the mapping that contains it.</summary>
        public bool IsKey;

        /// <summary>The dictionary keys written to the mapping, when distinct keys can be written alike.</summary>
        public Dictionary<object, string?>? DictionaryKeys;
        public PendingStartKind PendingStart;

        /// <summary>The number of columns each line of this collection's content is indented by.</summary>
        public int Indent;
    }

    private const int KeyStyleCacheSize = 64;

    // The frames a writer starts with, and the most frames a writer gives back for the next one
    private const int InitialFrameCount = 8;
    private const int MaxCachedFrameCount = 64;

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct KeyStyle(string? Name, bool IsFlow, ScalarStyle Style);
}
