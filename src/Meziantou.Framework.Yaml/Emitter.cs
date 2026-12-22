using System.Buffers;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Meziantou.Framework.Yaml.Events;
using TagDirective = Meziantou.Framework.Yaml.Tokens.TagDirective;
using VersionDirective = Meziantou.Framework.Yaml.Tokens.VersionDirective;

namespace Meziantou.Framework.Yaml;

/// <summary>Emits YAML streams.</summary>
public partial class Emitter : IEmitter
{
    private readonly TextWriter _output;

    private readonly bool _isCanonical;
    private readonly int _bestIndent;
    private readonly int _bestWidth;
    private EmitterState _state;

    private readonly Stack<EmitterState> _states = new Stack<EmitterState>();
    private readonly Queue<ParsingEvent> _events = new Queue<ParsingEvent>();
    private readonly Stack<int> _indents = new Stack<int>();
    // The directives of the document, in their order, then the default ones: a list, without the dictionary of a
    // TagDirectiveCollection, which a document of a few directives does not need
    private readonly List<TagDirective> _tagDirectives = [];
    private int _indent;
    private int _flowLevel;
    private bool _isMappingContext;
    private bool _isSimpleKeyContext;
    private bool _isRootContext;

    private int _column;
    private bool _isWhitespace;
    private bool _isIndentation;
    private readonly bool _emitKeyQuoted;

    private bool _isOpenEnded;

    // Whether the last document ended without a "..." marker, so a directive that follows would be read as its content.
    private bool _isDocumentEndImplicit;

    private readonly MutableStringLookAheadBuffer _buffer = new MutableStringLookAheadBuffer();


    private class MutableStringLookAheadBuffer : ILookAheadBuffer
    {
        private string? _value;

        public string? Value
        {
            get { return _value; }
            set
            {
                _value = value;
                Position = 0;
            }
        }

        public int Length { get { return _value?.Length ?? 0; } }

        public int Position { get; private set; }

        public bool IsOutside(int index)
        {
            return _value == null || index >= _value.Length;
        }

        public bool EndOfInput { get { return IsOutside(Position); } }

        public MutableStringLookAheadBuffer() { }

        public char Peek(int offset)
        {
            Debug.Assert(_value is not null);
            int index = Position + offset;
            return _value[index];
        }

        public void Skip(int length)
        {
            if (length < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(length), "The length must be positive.");
            }
            Position += length;
        }
    }

    private struct AnchorData
    {
        public string? Anchor;
        public bool IsAlias;
    }

    private AnchorData _anchorData;

    private struct TagData
    {
        public string? Handle;
        public string? Suffix;
    }

    private TagData _tagData;

    private struct ScalarData
    {
        public string Value;
        public bool IsMultiline;
        public bool IsFlowPlainAllowed;
        public bool IsBlockPlainAllowed;
        public bool IsSingleQuotedAllowed;
        public bool IsBlockAllowed;
        public ScalarStyle Style;
    }

    private readonly bool _isUnicode;

    private ScalarData _scalarData;

    internal const int MinBestIndent = 2;
    internal const int MaxBestIndent = 9;

    /// <summary>
    /// Initializes a new instance of the <see cref="IEmitter" /> class.
    /// </summary>
    /// <param name="output">The <see cref="TextWriter" /> where the emitter will write.</param>
    /// <param name="bestIndent">The preferred indentation.</param>
    /// <param name="bestWidth">The preferred text width.</param>
    /// <param name="isCanonical">If true, write the output in canonical form.</param>
    /// <param name="forceIndentLess">if set to <c>true</c> [always indent].</param>
    /// <param name="emitKeyQuoted">if set to <c>true</c> always emit keys double quoted.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// bestIndent
    /// or
    /// bestWidth;The bestWidth parameter must be greater than bestIndent * 2.
    /// </exception>
    public Emitter(TextWriter output, int bestIndent = MinBestIndent, int bestWidth = int.MaxValue, bool isCanonical = false, bool forceIndentLess = false, bool emitKeyQuoted = false)
    {
        if (bestIndent < MinBestIndent || bestIndent > MaxBestIndent)
        {
            throw new ArgumentOutOfRangeException(nameof(bestIndent), FormattableString.Invariant($"The bestIndent parameter must be between {MinBestIndent} and {MaxBestIndent}."));
        }

        this._bestIndent = bestIndent;

        if (bestWidth <= bestIndent * 2)
        {
            throw new ArgumentOutOfRangeException(nameof(bestWidth), "The bestWidth parameter must be greater than bestIndent * 2.");
        }

        this._bestWidth = bestWidth;

        this._isCanonical = isCanonical;
        ForceIndentLess = forceIndentLess;
        this._emitKeyQuoted = emitKeyQuoted;

        this._output = output;
        _isUnicode = output.Encoding.WebName.StartsWith("utf", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Gets or sets a value indicating whether [always indent].</summary>
    /// <value><c>true</c> if [always indent]; otherwise, <c>false</c>.</value>
    public bool ForceIndentLess { get; set; }


    private void Write(char value)
    {
        _output.Write(value);
        ++_column;
    }

    private void Write(string value)
    {
        _output.Write(value);
        _column += value.Length;
    }

    private void Write(ReadOnlySpan<char> value)
    {
        _output.Write(value);
        _column += value.Length;
    }

    private void WriteBreak()
    {
        _output.WriteLine();
        _column = 0;
    }

    /// <summary>Emit an evt.</summary>
    public void Emit(ParsingEvent @event)
    {
        _events.Enqueue(@event);

        while (!NeedMoreEvents())
        {
            var current = _events.Peek();
            AnalyzeEvent(current);
            StateMachine(current);

            // Only dequeue after calling state_machine because it checks how many events are in the queue.
            _events.Dequeue();
        }
    }

    /// <summary>
    /// Check if we need to accumulate more events before emitting.
    ///
    /// We accumulate extra
    ///  - 1 event for DOCUMENT-START
    ///  - 2 events for SEQUENCE-START
    ///  - 3 events for MAPPING-START
    /// </summary>
    private bool NeedMoreEvents()
    {
        if (_events.Count == 0)
        {
            return true;
        }

        int accumulate;
        switch (_events.Peek().Type)
        {
            case EventType.YAML_DOCUMENT_START_EVENT:
                accumulate = 1;
                break;

            case EventType.YAML_SEQUENCE_START_EVENT:
                accumulate = 2;
                break;

            case EventType.YAML_MAPPING_START_EVENT:
                accumulate = 3;
                break;

            default:
                return false;
        }

        if (_events.Count > accumulate)
        {
            return false;
        }

        int level = 0;
        foreach (var evt in _events)
        {
            switch (evt.Type)
            {
                case EventType.YAML_DOCUMENT_START_EVENT:
                case EventType.YAML_SEQUENCE_START_EVENT:
                case EventType.YAML_MAPPING_START_EVENT:
                    ++level;
                    break;

                case EventType.YAML_DOCUMENT_END_EVENT:
                case EventType.YAML_SEQUENCE_END_EVENT:
                case EventType.YAML_MAPPING_END_EVENT:
                    --level;
                    break;
            }
            if (level == 0)
            {
                return false;
            }
        }

        return true;
    }

    private void AnalyzeAnchor(string? anchor, bool isAlias)
    {
        // A name has no escape: a character that the encoding does not support would give the same name to several anchors
        if (anchor is not null && !_isUnicode && !IsEncodable(anchor))
        {
            throw new YamlException($"The anchor '{anchor}' cannot be written: the encoding of the output does not support all its characters.");
        }

        _anchorData.Anchor = anchor;
        _anchorData.IsAlias = isAlias;
    }

    /// <summary>Check if the evt data is valid.</summary>
    private void AnalyzeEvent(ParsingEvent evt)
    {
        _anchorData.Anchor = null;
        _tagData.Handle = null;
        _tagData.Suffix = null;

        if (evt is AnchorAlias alias)
        {
            AnalyzeAnchor(alias.Value, true);
            return;
        }

        if (evt is NodeEvent nodeEvent)
        {
            if (evt is Scalar scalar)
            {
                AnalyzeScalar(scalar.Value);
            }

            AnalyzeAnchor(nodeEvent.Anchor, false);

            // The non-specific tag "!" is implicit for the parser, but it still makes a plain scalar a string, so
            // dropping it would change how the scalar resolves.
            if (!string.IsNullOrEmpty(nodeEvent.Tag) && (_isCanonical || nodeEvent.IsCanonical || nodeEvent.Tag == "!"))
            {
                AnalyzeTag(nodeEvent.Tag, nodeEvent.IsTagResolved);
            }
            return;
        }
    }

    /// <summary>Check if a scalar is valid.</summary>
    // Letters, digits, the space, and the punctuation that the analysis of the characters reads as an indicator only at
    // the start of the scalar: '-' followed by a space or the end, and the "---" and "..." of a document marker
    private static readonly SearchValues<char> SimpleScalarCharacters = SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789 -_./+=~;$()<^");

    // Set by the tests, which check that the analysis of a simple scalar is the one of its characters
    private bool _analyzesEveryCharacter;

    /// <summary>
    /// Gets or sets a value indicating whether the plain scalars are written a character at a time, even
    /// when they could be written as they are. The tests set it, to check that both ways write the same text.
    /// </summary>
    internal bool WritesEveryCharacter { get; set; }

    /// <summary>
    /// Analyzes a scalar of <see cref="SimpleScalarCharacters"/>, such as most names and numbers, as the loop of
    /// <see cref="AnalyzeScalar"/> does: these printable ASCII characters have no line break, no special character, and
    /// no indicator but the ones at the start, so only the spaces at the ends and the start of the scalar matter.
    /// </summary>
    private void AnalyzeSimpleScalar(string value)
    {
        var indicators = value.StartsWith("---", StringComparison.Ordinal) || value.StartsWith("...", StringComparison.Ordinal) || (value[0] == '-' && (value.Length == 1 || value[1] == ' '));
        var leadingSpace = value[0] == ' ';
        var trailingSpace = value[^1] == ' ';
        var plainAllowed = !indicators && !leadingSpace && !trailingSpace;
        _scalarData.IsMultiline = false;
        _scalarData.IsFlowPlainAllowed = plainAllowed;
        _scalarData.IsBlockPlainAllowed = plainAllowed;
        _scalarData.IsSingleQuotedAllowed = true;
        _scalarData.IsBlockAllowed = !trailingSpace;
    }

    /// <summary>Gets the styles that can represent a scalar, from the fast path of the simple scalars or from the analysis of every character.</summary>
    internal (bool IsMultiline, bool IsFlowPlainAllowed, bool IsBlockPlainAllowed, bool IsSingleQuotedAllowed, bool IsBlockAllowed) AnalyzeScalarForTests(string value, bool analyzesEveryCharacter)
    {
        _analyzesEveryCharacter = analyzesEveryCharacter;
        try
        {
            AnalyzeScalar(value);
            return (_scalarData.IsMultiline, _scalarData.IsFlowPlainAllowed, _scalarData.IsBlockPlainAllowed, _scalarData.IsSingleQuotedAllowed, _scalarData.IsBlockAllowed);
        }
        finally
        {
            _analyzesEveryCharacter = false;
        }
    }

    private void AnalyzeScalar(string value)
    {
        bool block_indicators = false;
        bool flow_indicators = false;
        bool line_breaks = false;
        bool special_characters = false;

        bool leading_space = false;
        bool leading_break = false;
        bool trailing_space = false;
        bool trailing_break = false;
        bool break_space = false;
        bool space_break = false;

        bool previous_space = false;
        bool previous_break = false;

        _scalarData.Value = value;

        if (value.Length == 0)
        {
            // SelectScalarStyle decides where an empty plain scalar can be written: it depends on the position of the node
            _scalarData.IsMultiline = false;
            _scalarData.IsFlowPlainAllowed = true;
            _scalarData.IsBlockPlainAllowed = true;
            _scalarData.IsSingleQuotedAllowed = true;
            _scalarData.IsBlockAllowed = false;
            return;
        }

        if (!_analyzesEveryCharacter && _isUnicode && !value.AsSpan().ContainsAnyExcept(SimpleScalarCharacters))
        {
            AnalyzeSimpleScalar(value);
            return;
        }

        if (value.StartsWith("---", StringComparison.Ordinal) || value.StartsWith("...", StringComparison.Ordinal))
        {
            block_indicators = true;
            flow_indicators = true;
        }

        bool preceeded_by_whitespace = true;

        _buffer.Value = value;
        bool followed_by_whitespace = _buffer.IsOutside(_buffer.Position + 1) || _buffer.IsBlankOrBreakOrZero(1);

        // If the output is not detected as unicode, check if the value to encode contains
        // special characters that would require special encoding
        if (!_isUnicode)
        {
            special_characters = !IsEncodable(value);
        }

        if (!_analyzesEveryCharacter)
        {
            // The checks of the loop below, on the characters of the span instead of the look-ahead buffer
            var characters = value.AsSpan();
            var followedByWhitespace = characters.Length <= 1 || IsBlankOrBreakOrZero(characters[1]);
            var preceededByWhitespace = true;
            for (var i = 0; i < characters.Length; i++)
            {
                var character = characters[i];
                if (i == 0)
                {
                    if (character is '#' or ',' or '[' or ']' or '{' or '}' or '&' or '*' or '!' or '|' or '>' or '\\' or '\'' or '"' or '%' or '@' or '`')
                    {
                        flow_indicators = true;
                        block_indicators = true;
                    }

                    if (character is '?' or ':')
                    {
                        flow_indicators = true;
                        if (followedByWhitespace)
                        {
                            block_indicators = true;
                        }
                    }

                    if (character == '-' && followedByWhitespace)
                    {
                        flow_indicators = true;
                        block_indicators = true;
                    }
                }
                else
                {
                    if (character is ',' or '?' or '[' or ']' or '{' or '}')
                    {
                        flow_indicators = true;
                    }

                    if (character == ':')
                    {
                        flow_indicators = true;
                        if (followedByWhitespace)
                        {
                            block_indicators = true;
                        }
                    }

                    if (character == '#' && preceededByWhitespace)
                    {
                        flow_indicators = true;
                        block_indicators = true;
                    }
                }

                if (!special_characters && ((!IsPrintable(character) && character != '\n') || character == '\uFEFF'))
                {
                    special_characters = true;
                }

                var isBreak = IsBreak(character);
                if (isBreak)
                {
                    line_breaks = true;
                }

                if (character == ' ')
                {
                    if (i == 0)
                    {
                        leading_space = true;
                    }

                    if (i >= characters.Length - 1)
                    {
                        trailing_space = true;
                    }

                    if (previous_break)
                    {
                        break_space = true;
                    }

                    previous_space = true;
                    previous_break = false;
                }
                else if (isBreak)
                {
                    if (i == 0)
                    {
                        leading_break = true;
                    }

                    if (i >= characters.Length - 1)
                    {
                        trailing_break = true;
                    }

                    if (previous_space)
                    {
                        space_break = true;
                    }

                    previous_space = false;
                    previous_break = true;
                }
                else
                {
                    previous_space = false;
                    previous_break = false;
                }

                preceededByWhitespace = IsBlankOrBreakOrZero(character);
                followedByWhitespace = i + 2 >= characters.Length || IsBlankOrBreakOrZero(characters[i + 2]);
            }
        }
        else
        {
            bool isFirst = true;
            while (!_buffer.EndOfInput)
            {
                if (isFirst)
                {
                    if (_buffer.Check(@"#,[]{}&*!|>\'""%@`"))
                    {
                        flow_indicators = true;
                        block_indicators = true;
                    }

                    if (_buffer.Check("?:"))
                    {
                        flow_indicators = true;
                        if (followed_by_whitespace)
                        {
                            block_indicators = true;
                        }
                    }

                    if (_buffer.Check('-') && followed_by_whitespace)
                    {
                        flow_indicators = true;
                        block_indicators = true;
                    }
                }
                else
                {
                    if (_buffer.Check(",?[]{}"))
                    {
                        flow_indicators = true;
                    }

                    if (_buffer.Check(':'))
                    {
                        flow_indicators = true;
                        if (followed_by_whitespace)
                        {
                            block_indicators = true;
                        }
                    }

                    if (_buffer.Check('#') && preceeded_by_whitespace)
                    {
                        flow_indicators = true;
                        block_indicators = true;
                    }
                }

                // Line feeds are represented by block scalar line breaks. Other non-printable characters,
                // carriage returns (which would be normalized), and content BOMs require a quoted escape.
                if (!special_characters && ((!_buffer.IsPrintable() && !_buffer.Check('\n')) || _buffer.Check('\uFEFF')))
                {
                    special_characters = true;
                }

                if (_buffer.IsBreak())
                {
                    line_breaks = true;
                }

                if (_buffer.IsSpace())
                {
                    if (isFirst)
                    {
                        leading_space = true;
                    }
                    if (_buffer.Position >= _buffer.Length - 1)
                    {
                        trailing_space = true;
                    }
                    if (previous_break)
                    {
                        break_space = true;
                    }

                    previous_space = true;
                    previous_break = false;
                }

                else if (_buffer.IsBreak())
                {
                    if (isFirst)
                    {
                        leading_break = true;
                    }
                    if (_buffer.Position >= _buffer.Length - 1)
                    {
                        trailing_break = true;
                    }

                    if (previous_space)
                    {
                        space_break = true;
                    }
                    previous_space = false;
                    previous_break = true;
                }
                else
                {
                    previous_space = false;
                    previous_break = false;
                }

                preceeded_by_whitespace = _buffer.IsBlankOrBreakOrZero();
                _buffer.Skip(1);
                if (!_buffer.EndOfInput)
                {
                    followed_by_whitespace = _buffer.IsOutside(_buffer.Position + 1) || _buffer.IsBlankOrBreakOrZero(1);
                }
                isFirst = false;
            }
        }

        _scalarData.IsMultiline = line_breaks;

        _scalarData.IsFlowPlainAllowed = true;
        _scalarData.IsBlockPlainAllowed = true;
        _scalarData.IsSingleQuotedAllowed = true;
        _scalarData.IsBlockAllowed = true;

        if (leading_space || leading_break || trailing_space || trailing_break)
        {
            _scalarData.IsFlowPlainAllowed = false;
            _scalarData.IsBlockPlainAllowed = false;
        }

        if (trailing_space)
        {
            _scalarData.IsBlockAllowed = false;
        }

        if (break_space)
        {
            _scalarData.IsFlowPlainAllowed = false;
            _scalarData.IsBlockPlainAllowed = false;
            _scalarData.IsSingleQuotedAllowed = false;
        }

        if (space_break)
        {
            _scalarData.IsFlowPlainAllowed = false;
            _scalarData.IsBlockPlainAllowed = false;
            _scalarData.IsSingleQuotedAllowed = false;
            _scalarData.IsBlockAllowed = false;
        }

        if (special_characters)
        {
            _scalarData.IsFlowPlainAllowed = false;
            _scalarData.IsBlockPlainAllowed = false;
            _scalarData.IsSingleQuotedAllowed = false;
            _scalarData.IsBlockAllowed = false;
        }

        if (line_breaks)
        {
            _scalarData.IsFlowPlainAllowed = false;
            _scalarData.IsBlockPlainAllowed = false;
        }

        if (flow_indicators)
        {
            _scalarData.IsFlowPlainAllowed = false;
        }

        if (block_indicators)
        {
            _scalarData.IsBlockPlainAllowed = false;
        }
    }

    // Whether the encoding of the output, which is not a Unicode encoding, keeps every character of the text
    private bool IsEncodable(string text)
    {
        if (Ascii.IsValid(text))
            return true;

        try
        {
            return _output.Encoding.GetString(_output.Encoding.GetBytes(text)) == text;
        }
        catch (EncoderFallbackException)
        {
            return false;
        }
    }

    /// <summary>Check if a tag is valid.</summary>
    private void AnalyzeTag(string tag, bool isResolved)
    {
        // The non-specific tag is always written as "!", even when a %TAG directive redefines the primary handle. Its
        // verbatim form "!<!>" is invalid.
        if (tag == "!")
        {
            _tagData.Handle = tag;
            _tagData.Suffix = null;
            return;
        }

        // A tag can be given as a shorthand whose handle has a global prefix, such as "!!str" for
        // "tag:yaml.org,2002:str". It is expanded, then shortened like a resolved tag. A handle whose prefix is a local
        // tag is not expanded: the parser resolves "!m!b" with "%TAG !m! !m!!a-" to "!m!!a-b", which still starts with
        // the handle, and expanding it again would not load back. Nor is a tag that a local prefix resolves to: with
        // "%TAG ! !!a-", the parser resolves "!b" to "!!a-b", which is not the shorthand "!!a-b". A shorthand needs a
        // non-empty suffix: "!!" alone is invalid. A tag that a parser resolved is not a shorthand: the verbatim tag
        // "!<!!a>" is the local tag "!!a", which expanding would turn into "tag:yaml.org,2002:a".
        if (!isResolved && tag is ['!', ..] && !IsResolvedFromLocalPrefix(tag))
        {
            foreach (var directive in _tagDirectives)
            {
                if (directive.Handle.Length > 1 && directive.Prefix is [not '!', ..] && tag.Length > directive.Handle.Length && tag.StartsWith(directive.Handle, StringComparison.Ordinal))
                {
                    tag = string.Concat(directive.Prefix, tag.AsSpan(directive.Handle.Length));
                    break;
                }
            }
        }

        // A tag that no directive can shorten is written in the verbatim form "!<...>". Writing it as is would
        // produce text such as "tag:example.com,2000:app/foo", which reads as a plain scalar.
        _tagData.Handle = null;
        _tagData.Suffix = tag;

        // A shorthand needs a non-empty suffix: "!" alone is the non-specific tag.
        foreach (var tagDirective in _tagDirectives)
        {
            if (tag.Length > tagDirective.Prefix.Length && tag.StartsWith(tagDirective.Prefix, StringComparison.Ordinal))
            {
                _tagData.Handle = tagDirective.Handle;
                _tagData.Suffix = tag.Substring(tagDirective.Prefix.Length);
                return;
            }
        }

        // The verbatim form of a tag that is neither a local tag nor a URI cannot be read back
        if (!HasVerbatimForm(tag))
            throw new YamlException($"The tag '{tag}' cannot be written: it is neither a local tag nor a URI, and no %TAG directive of the document has a prefix that starts it.");
    }

    /// <summary>
    /// Gets a value indicating whether a tag can be written in the verbatim form <c>!&lt;...&gt;</c>: a local tag, or a
    /// URI, which starts with a scheme: a letter, then letters, digits, '+', '-' or '.', then ':'.
    /// </summary>
    internal static bool HasVerbatimForm(string tag)
    {
        if (tag is ['!', ..])
            return true;

        if (!char.IsAsciiLetter(tag[0]))
            return false;

        for (var i = 1; i < tag.Length; i++)
        {
            var c = tag[i];
            if (c == ':')
                return true;

            if (!char.IsAsciiLetterOrDigit(c) && c is not ('+' or '-' or '.'))
                return false;
        }

        return false;
    }

    /// <summary>Gets a value indicating whether a %TAG directive whose prefix is a local tag, other than the default "!", produces the tag.</summary>
    private bool IsResolvedFromLocalPrefix(string tag)
    {
        foreach (var directive in _tagDirectives)
        {
            if (directive.Prefix is ['!', _, ..] && tag.Length > directive.Prefix.Length && tag.StartsWith(directive.Prefix, StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    /// <summary>State dispatcher.</summary>
    private void StateMachine(ParsingEvent evt)
    {
        switch (_state)
        {
            case EmitterState.YAML_EMIT_STREAM_START_STATE:
                EmitStreamStart(evt);
                break;

            case EmitterState.YAML_EMIT_FIRST_DOCUMENT_START_STATE:
                EmitDocumentStart(evt, true);
                break;

            case EmitterState.YAML_EMIT_DOCUMENT_START_STATE:
                EmitDocumentStart(evt, false);
                break;

            case EmitterState.YAML_EMIT_DOCUMENT_CONTENT_STATE:
                EmitDocumentContent(evt);
                break;

            case EmitterState.YAML_EMIT_DOCUMENT_END_STATE:
                EmitDocumentEnd(evt);
                break;

            case EmitterState.YAML_EMIT_FLOW_SEQUENCE_FIRST_ITEM_STATE:
                EmitFlowSequenceItem(evt, true);
                break;

            case EmitterState.YAML_EMIT_FLOW_SEQUENCE_ITEM_STATE:
                EmitFlowSequenceItem(evt, false);
                break;

            case EmitterState.YAML_EMIT_FLOW_MAPPING_FIRST_KEY_STATE:
                EmitFlowMappingKey(evt, true);
                break;

            case EmitterState.YAML_EMIT_FLOW_MAPPING_KEY_STATE:
                EmitFlowMappingKey(evt, false);
                break;

            case EmitterState.YAML_EMIT_FLOW_MAPPING_SIMPLE_VALUE_STATE:
                EmitFlowMappingValue(evt, true);
                break;

            case EmitterState.YAML_EMIT_FLOW_MAPPING_VALUE_STATE:
                EmitFlowMappingValue(evt, false);
                break;

            case EmitterState.YAML_EMIT_BLOCK_SEQUENCE_FIRST_ITEM_STATE:
                EmitBlockSequenceItem(evt, true);
                break;

            case EmitterState.YAML_EMIT_BLOCK_SEQUENCE_ITEM_STATE:
                EmitBlockSequenceItem(evt, false);
                break;

            case EmitterState.YAML_EMIT_BLOCK_MAPPING_FIRST_KEY_STATE:
                EmitBlockMappingKey(evt, true);
                break;

            case EmitterState.YAML_EMIT_BLOCK_MAPPING_KEY_STATE:
                EmitBlockMappingKey(evt, false);
                break;

            case EmitterState.YAML_EMIT_BLOCK_MAPPING_SIMPLE_VALUE_STATE:
                EmitBlockMappingValue(evt, true);
                break;

            case EmitterState.YAML_EMIT_BLOCK_MAPPING_VALUE_STATE:
                EmitBlockMappingValue(evt, false);
                break;

            case EmitterState.YAML_EMIT_END_STATE:
                throw new YamlException("Expected nothing after STREAM-END");

            default:
                Debug.Assert(false, "Invalid state.");
                throw new InvalidOperationException("Invalid state");
        }
    }

    /// <summary>Expect STREAM-START.</summary>
    private void EmitStreamStart(ParsingEvent evt)
    {
        if (evt is not StreamStart)
        {
            throw new ArgumentException("Expected STREAM-START.", nameof(evt));
        }

        _indent = -1;
        _column = 0;
        _isWhitespace = true;
        _isIndentation = true;

        _state = EmitterState.YAML_EMIT_FIRST_DOCUMENT_START_STATE;
    }

    /// <summary>Expect DOCUMENT-START or STREAM-END.</summary>
    private void EmitDocumentStart(ParsingEvent evt, bool isFirst)
    {
        if (evt is DocumentStart documentStart)
        {
            bool isImplicit = documentStart.IsImplicit && isFirst && !_isCanonical;


            // The default directives are always in effect, so only the other ones need to be written.
            List<TagDirective>? explicitTags = null;
            if (documentStart.WritesTagDirectives && documentStart.Tags is { Count: > 0 } tags)
            {
                // An index loop: the enumerator of a Collection<T> is an interface, which is allocated
                for (var i = 0; i < tags.Count; i++)
                {
                    var tag = tags[i];
                    if (!IsDefaultTagDirective(tag))
                    {
                        (explicitTags ??= []).Add(tag);
                    }
                }
            }
            var hasDirectives = documentStart.Version != null || explicitTags is { Count: > 0 };

            // A directive is only recognized after a document is explicitly ended.
            if (hasDirectives && (_isOpenEnded || (!isFirst && _isDocumentEndImplicit)))
            {
                WriteIndicator("...", true, false, false);
                WriteIndent();
            }

            if (documentStart.Version != null)
            {
                AnalyzeVersionDirective(documentStart.Version);

                isImplicit = false;
                WriteIndicator("%YAML", true, false, false);
                WriteIndicator(FormattableString.Invariant($"{documentStart.Version.Version.Major}.{documentStart.Version.Version.Minor}"), true, false, false);
                WriteIndent();
            }

            if (documentStart.Tags is { } documentTags)
            {
                for (var i = 0; i < documentTags.Count; i++)
                {
                    AppendTagDirective(documentTags[i], false);
                }
            }

            foreach (var tagDirective in Constants.DefaultTagDirectives)
            {
                AppendTagDirective(tagDirective, true);
            }

            if (explicitTags is { Count: > 0 })
            {
                isImplicit = false;
                foreach (var tagDirective in explicitTags)
                {
                    WriteIndicator("%TAG", true, false, false);
                    WriteTagHandle(tagDirective.Handle);
                    WriteTagContent(tagDirective.Prefix, true, allowFlowIndicators: true);
                    WriteIndent();
                }
            }

            if (CheckEmptyDocument())
            {
                isImplicit = false;
            }

            if (!isImplicit)
            {
                WriteIndent();
                WriteIndicator("---", true, false, false);
                if (_isCanonical)
                {
                    WriteIndent();
                }
            }

            _state = EmitterState.YAML_EMIT_DOCUMENT_CONTENT_STATE;
        }

        else if (evt is StreamEnd)
        {
            if (_isOpenEnded)
            {
                WriteIndicator("...", true, false, false);
                WriteIndent();
            }

            _state = EmitterState.YAML_EMIT_END_STATE;
        }
        else
        {
            throw new YamlException("Expected DOCUMENT-START or STREAM-END");
        }
    }

    /// <summary>Check if the document content is an empty scalar.</summary>
    private bool CheckEmptyDocument()
    {
        if (_isDocumentEmpty is { } isDocumentEmpty)
        {
            return isDocumentEmpty;
        }

        int index = 0;
        foreach (var parsingEvent in _events)
        {
            if (++index == 2)
            {
                if (parsingEvent is Scalar scalar)
                {
                    return string.IsNullOrEmpty(scalar.Value);
                }
                break;
            }
        }

        return false;
    }

    private void WriteTagHandle(string value)
    {
        if (!_isWhitespace)
        {
            Write(' ');
        }

        Write(value);

        _isWhitespace = false;
        _isIndentation = false;
    }

    [GeneratedRegex(@"[^0-9A-Za-z_\-;?@=$~)/:&+.*(']+", RegexOptions.Singleline, matchTimeoutMilliseconds: -1)]
    private static partial Regex UriReplacer { get; }

    private static string UrlEncode(string text)
    {
        return UriReplacer.Replace(text, match => Uri.EscapeDataString(match.Value));
    }

    private void WriteTagContent(string value, bool needsWhitespace, bool allowFlowIndicators = false)
    {
        if (needsWhitespace && !_isWhitespace)
        {
            Write(' ');
        }

        var encoded = UrlEncode(value);
        if (allowFlowIndicators)
        {
            encoded = encoded.Replace("%2C", ",", StringComparison.Ordinal)
                .Replace("%21", "!", StringComparison.Ordinal)
                .Replace("%5B", "[", StringComparison.Ordinal)
                .Replace("%5D", "]", StringComparison.Ordinal);
        }

        Write(encoded);

        _isWhitespace = false;
        _isIndentation = false;
    }

    /// <summary>Append a directive to the directives stack.</summary>
    private void AppendTagDirective(TagDirective value, bool allowDuplicates)
    {
        if (HasTagDirective(value.Handle))
        {
            if (allowDuplicates)
            {
                return;
            }
            else
            {
                throw new YamlException("Duplicate %TAG directive.");
            }
        }
        else
        {
            _tagDirectives.Add(value);
        }
    }

    // One of Constants.DefaultTagDirectives, with the equality of TagDirective
    private static bool IsDefaultTagDirective(TagDirective directive)
    {
        foreach (var defaultDirective in Constants.DefaultTagDirectives)
        {
            if (string.Equals(directive.Handle, defaultDirective.Handle, StringComparison.Ordinal) && string.Equals(directive.Prefix, defaultDirective.Prefix, StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    private bool HasTagDirective(string handle)
    {
        foreach (var directive in _tagDirectives)
        {
            if (string.Equals(directive.Handle, handle, StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    /// <summary>Check if a %YAML directive is valid.</summary>
    private static void AnalyzeVersionDirective(VersionDirective versionDirective)
    {
        if (!Constants.IsSupportedYamlVersion(versionDirective.Version))
        {
            throw new YamlException("Incompatible %YAML directive");
        }
    }

    private void WriteIndicator(string indicator, bool needWhitespace, bool whitespace, bool indentation)
    {
        if (needWhitespace && !_isWhitespace)
        {
            Write(' ');
        }

        Write(indicator);

        _isWhitespace = whitespace;
        _isIndentation &= indentation;
        _isOpenEnded = false;
    }

    private const string Spaces = "                                                                ";

    private void WriteIndent()
    {
        int currentIndent = Math.Max(_indent, 0);

        if (!_isIndentation || _column > currentIndent || (_column == currentIndent && !_isWhitespace))
        {
            WriteBreak();
        }

        while (_column < currentIndent)
        {
            var count = Math.Min(currentIndent - _column, Spaces.Length);
            _output.Write(Spaces.AsSpan(0, count));
            _column += count;
        }

        _isWhitespace = true;
        _isIndentation = true;
    }

    /// <summary>Expect the root node.</summary>
    private void EmitDocumentContent(ParsingEvent evt)
    {
        _states.Push(EmitterState.YAML_EMIT_DOCUMENT_END_STATE);
        EmitNode(evt, true, false, false);
    }

    /// <summary>Expect a node.</summary>
    private void EmitNode(ParsingEvent evt, bool isRoot, bool isMapping, bool isSimpleKey)
    {
        _isRootContext = isRoot;
        _isMappingContext = isMapping;
        _isSimpleKeyContext = isSimpleKey;

        var eventType = evt.Type;
        switch (eventType)
        {
            case EventType.YAML_ALIAS_EVENT:
                EmitAlias();
                break;

            case EventType.YAML_SCALAR_EVENT:
                EmitScalar(evt);
                break;

            case EventType.YAML_SEQUENCE_START_EVENT:
                EmitSequenceStart(evt);
                break;

            case EventType.YAML_MAPPING_START_EVENT:
                EmitMappingStart(evt);
                break;

            default:
                throw new YamlException($"Expected SCALAR, SEQUENCE-START, MAPPING-START, or ALIAS, got {eventType}");
        }
    }

    /// <summary>Expect SEQUENCE-START.</summary>
    private void EmitSequenceStart(ParsingEvent evt)
    {
        ProcessAnchor();
        ProcessTag();

        var sequenceStart = (SequenceStart)evt;

        if (_flowLevel != 0 || _isCanonical || sequenceStart.Style == YamlStyle.Flow || CheckEmptySequence())
        {
            _state = EmitterState.YAML_EMIT_FLOW_SEQUENCE_FIRST_ITEM_STATE;
        }
        else
        {
            _state = EmitterState.YAML_EMIT_BLOCK_SEQUENCE_FIRST_ITEM_STATE;
        }
    }

    /// <summary>Check if the next events represent an empty sequence.</summary>
    private bool CheckEmptySequence()
    {
        if (_events.Count < 2)
        {
            return false;
        }

        var eventList = new FakeList<ParsingEvent>(_events);
        return eventList[0] is SequenceStart && eventList[1] is SequenceEnd;
    }

    /// <summary>Check if the next events represent an empty mapping.</summary>
    private bool CheckEmptyMapping()
    {
        if (_events.Count < 2)
        {
            return false;
        }

        var eventList = new FakeList<ParsingEvent>(_events);
        return eventList[0] is MappingStart && eventList[1] is MappingEnd;
    }

    /// <summary>Write a tag.</summary>
    private void ProcessTag()
    {
        if (_tagData.Handle == null && _tagData.Suffix == null)
        {
            return;
        }

        if (_tagData.Handle != null)
        {
            WriteTagHandle(_tagData.Handle);
            if (_tagData.Suffix != null)
            {
                WriteTagContent(_tagData.Suffix, false);
            }
        }
        else
        {
            Debug.Assert(_tagData.Suffix is not null);
            WriteIndicator("!<", true, false, false);
            WriteTagContent(_tagData.Suffix, false, allowFlowIndicators: true);
            WriteIndicator(">", false, false, false);
        }
    }

    /// <summary>Expect MAPPING-START.</summary>
    private void EmitMappingStart(ParsingEvent evt)
    {
        ProcessAnchor();
        ProcessTag();

        var mappingStart = (MappingStart)evt;

        if (_flowLevel != 0 || _isCanonical || mappingStart.Style == YamlStyle.Flow || CheckEmptyMapping())
        {
            _state = EmitterState.YAML_EMIT_FLOW_MAPPING_FIRST_KEY_STATE;
        }
        else
        {
            _state = EmitterState.YAML_EMIT_BLOCK_MAPPING_FIRST_KEY_STATE;
        }
    }

    /// <summary>Expect SCALAR.</summary>
    private void EmitScalar(ParsingEvent evt)
    {
        SelectScalarStyle(evt);
        ProcessAnchor();
        ProcessTag();
        IncreaseIndent(true, false);
        ProcessScalar();

        _indent = _indents.Pop();
        _state = _states.Pop();
    }

    /// <summary>Write a scalar.</summary>
    private void ProcessScalar()
    {
        switch (_scalarData.Style)
        {
            case ScalarStyle.Plain:
                WritePlainScalar(_scalarData.Value, !_isSimpleKeyContext);
                break;

            case ScalarStyle.SingleQuoted:
                WriteSingleQuotedScalar(_scalarData.Value, !_isSimpleKeyContext);
                break;

            case ScalarStyle.DoubleQuoted:
                WriteDoubleQuotedScalar(_scalarData.Value, !_isSimpleKeyContext);
                break;

            case ScalarStyle.Literal:
                WriteLiteralScalar(_scalarData.Value);
                break;

            case ScalarStyle.Folded:
                WriteFoldedScalar(_scalarData.Value);
                break;

            default:
                // Impossible.
                throw new InvalidOperationException();
        }
    }

    /// <remarks>
    /// NEL (U+0085), LS (U+2028), and PS (U+2029) were line breaks in YAML 1.1 only. Writing one of them as a line
    /// break would lose it, because a YAML 1.2 reader treats it as ordinary content.
    /// </remarks>
    private static bool IsBreak(char character)
    {
        return character == '\r' || character == '\n';
    }

    private static bool IsBlankOrBreakOrZero(char character) => character is ' ' or '\t' or '\r' or '\n' or '\0';

    private static bool IsBlank(char character)
    {
        return character == ' ' || character == '\t';
    }

    /// <summary>Check if the specified character is a space.</summary>
    private static bool IsSpace(char character)
    {
        return character == ' ';
    }

    internal static bool IsPrintable(char character)
    {
        return
            (character >= '\x20' && character <= '\x7E') ||
            character == '\x85' ||
            (character >= '\xA0' && character <= '\xD7FF') ||
            (character >= '\xE000' && character <= '\xFFFD');
    }

    private void WriteFoldedScalar(string value)
    {
        bool previous_break = true;
        bool leading_spaces = true;

        WriteIndicator(">", true, false, false);
        WriteBlockScalarHints(value);
        WriteBreak();

        _isIndentation = true;
        _isWhitespace = true;

        for (int i = 0; i < value.Length; ++i)
        {
            char character = value[i];
            if (IsBreak(character))
            {
                if (!previous_break && !leading_spaces && character == '\n')
                {
                    int k = 0;
                    while (i + k < value.Length && IsBreak(value[i + k]))
                    {
                        ++k;
                    }
                    if (i + k < value.Length && !(IsBlank(value[i + k]) || IsBreak(value[i + k])))
                    {
                        WriteBreak();
                    }
                }
                WriteBreak();
                _isIndentation = true;
                previous_break = true;
            }
            else
            {
                if (previous_break)
                {
                    WriteIndent();
                    leading_spaces = IsBlank(character);
                }
                // Line breaks are not folded around a more-indented line, so a line starting with a blank cannot be wrapped.
                if (!previous_break && !leading_spaces && character == ' ' && i + 1 < value.Length && value[i + 1] != ' ' && _column > _bestWidth)
                {
                    WriteIndent();
                }
                else
                {
                    Write(character);
                }
                _isIndentation = false;
                previous_break = false;
            }
        }
    }

    private void WriteLiteralScalar(string value)
    {
        bool previous_break = true;

        WriteIndicator("|", true, false, false);
        WriteBlockScalarHints(value);
        WriteBreak();

        _isIndentation = true;
        _isWhitespace = true;

        if (!WritesEveryCharacter)
        {
            // The loop below, a line at a time: the characters between two line breaks follow the indentation
            var remaining = value.AsSpan();
            while (!remaining.IsEmpty)
            {
                var lineLength = remaining.IndexOfAny('\r', '\n');
                if (lineLength != 0)
                {
                    var line = lineLength < 0 ? remaining : remaining[..lineLength];
                    if (previous_break)
                    {
                        WriteIndent();
                    }

                    // A line is followed by a line break or by the end of the value
                    Write(line);
                    _isIndentation = false;
                    if (lineLength < 0)
                        break;

                    remaining = remaining[lineLength..];
                }

                WriteBreak();
                _isIndentation = true;
                previous_break = true;
                remaining = remaining[1..];
            }

            return;
        }

        foreach (var character in value)
        {
            if (IsBreak(character))
            {
                WriteBreak();
                _isIndentation = true;
                previous_break = true;
            }
            else
            {
                if (previous_break)
                {
                    WriteIndent();
                }
                Write(character);
                _isIndentation = false;
                previous_break = false;
            }
        }
    }

    // The printable ASCII characters that a double-quoted scalar contains as they are: all but the quote and the backslash
    private static readonly SearchValues<char> DoubleQuotedSafeCharacters = SearchValues.Create(" !#$%&'()*+,-./0123456789:;<=>?@ABCDEFGHIJKLMNOPQRSTUVWXYZ[]^_`abcdefghijklmnopqrstuvwxyz{|}~");

    private void WriteDoubleQuotedScalar(string value, bool allowBreaks)
    {
        WriteIndicator("\"", true, false, false);

        // Without a character to escape, and without a space that the loop folds, which it only does after the column of
        // the best width, the characters are written as they are
        if (!WritesEveryCharacter && !value.AsSpan().ContainsAnyExcept(DoubleQuotedSafeCharacters) && ((long)_column + value.Length <= _bestWidth || !value.Contains(' ', StringComparison.Ordinal)))
        {
            Write(value);
            WriteIndicator("\"", false, false, false);
            _isWhitespace = false;
            _isIndentation = false;
            return;
        }

        bool previous_space = false;
        for (int index = 0; index < value.Length; ++index)
        {
            char character = value[index];

            // An encoding that is not a Unicode encoding may not support a character that is not ASCII, which is then escaped
            if (!IsPrintable(character) || IsBreak(character) || character is '"' or '\\' or '\uFEFF' || (!_isUnicode && !char.IsAscii(character)))
            {
                Write('\\');

                switch (character)
                {
                    case '\0':
                        Write('0');
                        break;

                    case '\x7':
                        Write('a');
                        break;

                    case '\x8':
                        Write('b');
                        break;

                    case '\x9':
                        Write('t');
                        break;

                    case '\xA':
                        Write('n');
                        break;

                    case '\xB':
                        Write('v');
                        break;

                    case '\xC':
                        Write('f');
                        break;

                    case '\xD':
                        Write('r');
                        break;

                    case '\x1B':
                        Write('e');
                        break;

                    case '\x22':
                        Write('"');
                        break;

                    case '\x5C':
                        Write('\\');
                        break;

                    case '\x85':
                        Write('N');
                        break;

                    case '\xA0':
                        Write('_');
                        break;

                    case '\x2028':
                        Write('L');
                        break;

                    case '\x2029':
                        Write('P');
                        break;

                    default:
                        int code = character;
                        if (code <= 0xFF)
                        {
                            Write('x');
                            Write(code.ToString("X02", CultureInfo.InvariantCulture));
                        }
                        else if (CharHelper.IsHighSurrogate(character))
                        {
                            char nextChar;
                            if (index + 1 < value.Length && CharHelper.IsLowSurrogate(nextChar = value[index + 1]))
                            {
                                Write('U');
                                Write(CharHelper.ConvertToUtf32(character, nextChar).ToString("X08", CultureInfo.InvariantCulture));
                                index++;
                            }
                            else
                            {
                                throw new YamlException($"Unable to encode character low surrogate after high surrogate [{character}] at position {index + 1} of text `{value}`");
                            }
                        }
                        else
                        {
                            if (CharHelper.IsLowSurrogate(character))
                            {
                                throw new YamlException("A scalar contains an unpaired UTF-16 surrogate.");
                            }

                            Write('u');
                            Write(code.ToString("X04", CultureInfo.InvariantCulture));
                        }
                        break;
                }
                previous_space = false;
            }
            else if (character == ' ')
            {
                if (allowBreaks && !previous_space && _column > _bestWidth && index > 0 && index + 1 < value.Length)
                {
                    WriteIndent();
                    if (value[index + 1] == ' ')
                    {
                        Write('\\');
                    }
                }
                else
                {
                    Write(character);
                }
                previous_space = true;
            }
            else
            {
                Write(character);
                previous_space = false;
            }
        }

        WriteIndicator("\"", false, false, false);

        _isWhitespace = false;
        _isIndentation = false;
    }

    private void WriteSingleQuotedScalar(string value, bool allowBreaks)
    {
        WriteIndicator("'", true, false, false);

        // Without a line break, and without a space that the loop folds after the column of the best width, the characters
        // are written as they are, with their quotes doubled
        if (!WritesEveryCharacter && !value.AsSpan().ContainsAny('\r', '\n'))
        {
            var quoteCount = value.AsSpan().Count('\'');
            if ((long)_column + value.Length + quoteCount <= _bestWidth || !value.Contains(' ', StringComparison.Ordinal))
            {
                var remaining = value.AsSpan();
                while (remaining.IndexOf('\'') is var quote and >= 0)
                {
                    Write(remaining[..(quote + 1)]);
                    Write('\'');
                    remaining = remaining[(quote + 1)..];
                }

                Write(remaining);
                WriteIndicator("'", false, false, false);
                _isWhitespace = false;
                _isIndentation = false;
                return;
            }
        }

        bool previous_space = false;
        bool previous_break = false;

        for (int index = 0; index < value.Length; ++index)
        {
            char character = value[index];

            if (character == ' ')
            {
                if (allowBreaks && !previous_space && _column > _bestWidth && index != 0 && index + 1 < value.Length && value[index + 1] != ' ')
                {
                    WriteIndent();
                }
                else
                {
                    Write(character);
                }
                previous_space = true;
            }
            else if (IsBreak(character))
            {
                if (!previous_break && character == '\n')
                {
                    WriteBreak();
                }
                WriteBreak();
                _isIndentation = true;
                previous_break = true;
            }
            else
            {
                if (previous_break)
                {
                    WriteIndent();
                }
                if (character == '\'')
                {
                    Write(character);
                }
                Write(character);
                _isIndentation = false;
                previous_space = false;
                previous_break = false;
            }
        }

        // A line break at the end of the value leaves the closing quote at the start of a line, where it must still
        // be indented like any other continuation line.
        if (previous_break)
        {
            WriteIndent();
        }

        WriteIndicator("'", false, false, false);

        _isWhitespace = false;
        _isIndentation = false;
    }

    // Without a line break, which the loop of WritePlainScalar indents, and without a space that it can fold, the characters
    // are written as they are. The loop folds a space only after the column of the best width, which a scalar that fits
    // before it, after the space that separates it, never reaches: with the default width, it fits on every line.
    private bool IsWrittenAsIs(string value)
    {
        if (WritesEveryCharacter || value.Length == 0 || value.AsSpan().ContainsAny('\r', '\n'))
            return false;

        var column = (long)_column + (_isWhitespace ? 0 : 1);
        return column + value.Length <= _bestWidth || !value.Contains(' ', StringComparison.Ordinal);
    }

    private void WritePlainScalarAsIs(string value)
    {
        if (!_isWhitespace)
        {
            Write(' ');
        }

        Write(value);
        _isWhitespace = false;
        _isIndentation = false;
        if (_isRootContext)
        {
            _isOpenEnded = true;
        }
    }

    private void WritePlainScalar(string value, bool allowBreaks)
    {
        if (IsWrittenAsIs(value))
        {
            WritePlainScalarAsIs(value);
            return;
        }

        if (!_isWhitespace)
        {
            Write(' ');
        }

        bool previous_space = false;
        bool previous_break = false;
        for (int index = 0; index < value.Length; ++index)
        {
            char character = value[index];

            if (IsSpace(character))
            {
                if (allowBreaks && !previous_space && _column > _bestWidth && index + 1 < value.Length && value[index + 1] != ' ')
                {
                    WriteIndent();
                }
                else
                {
                    Write(character);
                }
                previous_space = true;
            }
            else if (IsBreak(character))
            {
                if (!previous_break && character == '\n')
                {
                    WriteBreak();
                }
                WriteBreak();
                _isIndentation = true;
                previous_break = true;
            }
            else
            {
                if (previous_break)
                {
                    WriteIndent();
                }
                Write(character);
                _isIndentation = false;
                previous_space = false;
                previous_break = false;
            }
        }

        // An empty scalar only wrote the separating space: the next indicator must not add another one ("? : value")
        _isWhitespace = value.Length == 0;
        _isIndentation = false;

        if (_isRootContext)
        {
            _isOpenEnded = true;
        }
    }

    /// <summary>Increase the indentation level.</summary>
    private void IncreaseIndent(bool isFlow, bool isIndentless)
    {
        _indents.Push(_indent);

        if (_indent < 0)
        {
            _indent = isFlow ? _bestIndent : 0;
        }
        else if (!isIndentless || !ForceIndentLess)
        {
            _indent += _bestIndent;
        }
    }

    /// <summary>Gets the style of the last scalar that was written, which can be another one than the style of its event.</summary>
    internal ScalarStyle LastScalarStyle => _scalarData.Style;

    /// <summary>Determine an acceptable scalar style.</summary>
    private void SelectScalarStyle(ParsingEvent evt)
    {
        var scalar = (Scalar)evt;

        var style = scalar.Style;
        bool noTag = _tagData.Handle == null && _tagData.Suffix == null;

        if (noTag && !scalar.IsPlainImplicit && !scalar.IsQuotedImplicit)
        {
            throw new YamlException("Neither tag nor isImplicit flags are specified.");
        }

        if (style == ScalarStyle.Any)
        {
            style = _scalarData.IsMultiline ? ScalarStyle.Folded : ScalarStyle.Plain;
        }

        if (_isCanonical)
        {
            style = ScalarStyle.DoubleQuoted;
        }

        if (_isSimpleKeyContext && (_scalarData.IsMultiline || _emitKeyQuoted))
        {
            style = ScalarStyle.DoubleQuoted;
        }

        if (style == ScalarStyle.Plain)
        {
            if ((_flowLevel != 0 && !_scalarData.IsFlowPlainAllowed) || (_flowLevel == 0 && !_scalarData.IsBlockPlainAllowed))
            {
                style = ScalarStyle.SingleQuoted;
            }
            if (string.IsNullOrEmpty(_scalarData.Value) && !IsEmptyPlainScalarAllowed())
            {
                // A null without text, such as the item of "- a\n-", keeps its value when its sequence changes to the flow
                // style. A scalar whose style is not set, such as one created from an empty string, is a string.
                if (scalar.Style is ScalarStyle.Plain && scalar.IsPlainImplicit && _flowLevel != 0 && !_isSimpleKeyContext)
                {
                    _scalarData.Value = "null";
                }
                else
                {
                    style = ScalarStyle.SingleQuoted;
                }
            }
            if (noTag && !scalar.IsPlainImplicit)
            {
                style = ScalarStyle.SingleQuoted;
            }
        }

        if (style == ScalarStyle.SingleQuoted)
        {
            if (!_scalarData.IsSingleQuotedAllowed)
            {
                style = ScalarStyle.DoubleQuoted;
            }
        }

        if (style == ScalarStyle.Literal || style == ScalarStyle.Folded)
        {
            // Only override block styles if they're truly not possible to emit
            // Don't override if the user explicitly requested Folded/Literal style
            // unless we're in a context where block scalars are impossible (flow context, simple key)
            if (_flowLevel != 0 || _isSimpleKeyContext)
            {
                style = ScalarStyle.DoubleQuoted;
            }
            // For both literal and folded scalars, fall back to double quotes if block scalars aren't allowed
            else if (!_scalarData.IsBlockAllowed)
            {
                style = ScalarStyle.DoubleQuoted;
            }
        }

        // Final fallback: if no style is allowed, always use double quoted
        if (!_scalarData.IsFlowPlainAllowed && !_scalarData.IsBlockPlainAllowed &&
            !_scalarData.IsSingleQuotedAllowed && !_scalarData.IsBlockAllowed)
        {
            style = ScalarStyle.DoubleQuoted;
        }

        _scalarData.Style = style;
    }

    /// <summary>
    /// Determines whether an empty scalar can be written as an empty plain scalar at the current position. An empty plain
    /// scalar is a null, while a quoted one is an empty string, so it stays plain wherever YAML allows an empty node: in
    /// block context, as the key or the value of a flow mapping, and as a flow sequence entry that has an anchor or a tag.
    /// An empty implicit key is written as an explicit key instead (see <see cref="CheckSimpleKey"/>).
    /// </summary>
    private bool IsEmptyPlainScalarAllowed()
    {
        if (_isSimpleKeyContext)
            return false;

        return _flowLevel == 0 || _isMappingContext || _anchorData.Anchor is not null || _tagData.Handle is not null || _tagData.Suffix is not null;
    }

    /// <summary>Determines whether the scalar is empty and is written as a plain scalar (a null).</summary>
    private bool IsEmptyPlainScalar(Scalar scalar)
    {
        if (scalar.Value.Length != 0 || _isCanonical || _emitKeyQuoted)
            return false;

        if (scalar.Style is not (ScalarStyle.Any or ScalarStyle.Plain))
            return false;

        return scalar.IsPlainImplicit || _tagData.Handle is not null || _tagData.Suffix is not null;
    }

    /// <summary>Expect ALIAS.</summary>
    private void EmitAlias()
    {
        ProcessAnchor();

        // ':' is a valid anchor character, so "*a:" would read as the alias "a:". An alias used as an implicit key
        // needs a space before the value indicator.
        if (_isSimpleKeyContext)
        {
            Write(' ');
        }

        _state = _states.Pop();
    }

    /// <summary>Write an anchor.</summary>
    private void ProcessAnchor()
    {
        if (_anchorData.Anchor != null)
        {
            WriteIndicator(_anchorData.IsAlias ? "*" : "&", true, false, false);
            WriteAnchor(_anchorData.Anchor);
        }
    }

    private void WriteAnchor(string value)
    {
        Write(value);

        _isWhitespace = false;
        _isIndentation = false;
    }

    /// <summary>Expect DOCUMENT-END.</summary>
    private void EmitDocumentEnd(ParsingEvent evt)
    {
        if (evt is DocumentEnd documentEnd)
        {
            WriteIndent();
            if (!documentEnd.IsImplicit)
            {
                WriteIndicator("...", true, false, false);
                WriteIndent();
            }

            _isDocumentEndImplicit = documentEnd.IsImplicit;

            _state = EmitterState.YAML_EMIT_DOCUMENT_START_STATE;

            _tagDirectives.Clear();
        }
        else
        {
            throw new YamlException("Expected DOCUMENT-END.");
        }
    }

    /// <summary>Expect a flow item node.</summary>
    private void EmitFlowSequenceItem(ParsingEvent evt, bool isFirst)
    {
        if (isFirst)
        {
            WriteIndicator("[", true, true, false);
            IncreaseIndent(true, false);
            ++_flowLevel;
        }

        if (evt is SequenceEnd)
        {
            --_flowLevel;
            _indent = _indents.Pop();
            if (_isCanonical && !isFirst)
            {
                WriteIndicator(",", false, false, false);
                WriteIndent();
            }
            WriteIndicator("]", false, false, false);
            _state = _states.Pop();
            return;
        }

        if (!isFirst)
        {
            WriteIndicator(",", false, false, false);
        }

        if (_isCanonical || _column > _bestWidth)
        {
            WriteIndent();
        }

        _states.Push(EmitterState.YAML_EMIT_FLOW_SEQUENCE_ITEM_STATE);

        EmitNode(evt, false, false, false);
    }

    /// <summary>Expect a flow key node.</summary>
    private void EmitFlowMappingKey(ParsingEvent evt, bool isFirst)
    {
        if (isFirst)
        {
            WriteIndicator("{", true, true, false);
            IncreaseIndent(true, false);
            ++_flowLevel;
        }

        if (evt is MappingEnd)
        {
            --_flowLevel;
            _indent = _indents.Pop();
            if (_isCanonical && !isFirst)
            {
                WriteIndicator(",", false, false, false);
                WriteIndent();
            }
            WriteIndicator("}", false, false, false);
            _state = _states.Pop();
            return;
        }

        if (!isFirst)
        {
            WriteIndicator(",", false, false, false);
        }
        if (_isCanonical || _column > _bestWidth)
        {
            WriteIndent();
        }

        if (!_isCanonical && CheckSimpleKey())
        {
            _states.Push(EmitterState.YAML_EMIT_FLOW_MAPPING_SIMPLE_VALUE_STATE);
            EmitNode(evt, false, true, true);
        }
        else
        {
            WriteIndicator("?", true, false, false);
            _states.Push(EmitterState.YAML_EMIT_FLOW_MAPPING_VALUE_STATE);
            EmitNode(evt, false, true, false);
        }
    }

    private const int MaxAliasLength = 128;

    private static int SafeStringLength(string? value)
    {
        return value != null ? value.Length : 0;
    }

    /// <summary>Check if the next node can be expressed as a simple key.</summary>
    private bool CheckSimpleKey()
    {
        if (_events.Count < 1)
        {
            return false;
        }

        int length;
        switch (_events.Peek().Type)
        {
            case EventType.YAML_ALIAS_EVENT:
                length = SafeStringLength(_anchorData.Anchor);
                break;

            case EventType.YAML_SCALAR_EVENT:
                if (_scalarData.IsMultiline)
                {
                    return false;
                }

                // An empty implicit key would have to be quoted to be visible, which turns the null into an empty
                // string: write it as an explicit key ("? ") instead.
                if (IsEmptyPlainScalar((Scalar)_events.Peek()))
                {
                    return false;
                }

                length =
                    SafeStringLength(_anchorData.Anchor) +
                    SafeStringLength(_tagData.Handle) +
                    SafeStringLength(_tagData.Suffix) +
                    SafeStringLength(_scalarData.Value);
                break;

            case EventType.YAML_SEQUENCE_START_EVENT:
                if (!CheckEmptySequence())
                {
                    return false;
                }
                length =
                    SafeStringLength(_anchorData.Anchor) +
                    SafeStringLength(_tagData.Handle) +
                    SafeStringLength(_tagData.Suffix);
                break;

            case EventType.YAML_MAPPING_START_EVENT:
                if (!CheckEmptySequence())
                {
                    return false;
                }
                length =
                    SafeStringLength(_anchorData.Anchor) +
                    SafeStringLength(_tagData.Handle) +
                    SafeStringLength(_tagData.Suffix);
                break;

            default:
                return false;
        }

        return length <= MaxAliasLength;
    }

    /// <summary>Expect a flow value node.</summary>
    private void EmitFlowMappingValue(ParsingEvent evt, bool isSimple)
    {
        if (isSimple)
        {
            WriteIndicator(":", false, false, false);
        }
        else
        {
            if (_isCanonical || _column > _bestWidth)
            {
                WriteIndent();
            }
            WriteIndicator(":", true, false, false);
        }
        _states.Push(EmitterState.YAML_EMIT_FLOW_MAPPING_KEY_STATE);
        EmitNode(evt, false, true, false);
    }

    /// <summary>Expect a block item node.</summary>
    private void EmitBlockSequenceItem(ParsingEvent evt, bool isFirst)
    {
        if (isFirst)
        {
            IncreaseIndent(false, (_isMappingContext && !_isIndentation));
        }

        if (evt is SequenceEnd)
        {
            _indent = _indents.Pop();
            _state = _states.Pop();
            return;
        }

        WriteIndent();
        WriteIndicator("-", true, false, true);
        _states.Push(EmitterState.YAML_EMIT_BLOCK_SEQUENCE_ITEM_STATE);

        EmitNode(evt, false, false, false);
    }

    /// <summary>Expect a block key node.</summary>
    private void EmitBlockMappingKey(ParsingEvent evt, bool isFirst)
    {
        if (isFirst)
        {
            IncreaseIndent(false, false);
        }

        if (evt is MappingEnd)
        {
            _indent = _indents.Pop();
            _state = _states.Pop();
            return;
        }

        WriteIndent();

        if (CheckSimpleKey())
        {
            _states.Push(EmitterState.YAML_EMIT_BLOCK_MAPPING_SIMPLE_VALUE_STATE);
            EmitNode(evt, false, true, true);
        }
        else
        {
            WriteIndicator("?", true, false, true);
            _states.Push(EmitterState.YAML_EMIT_BLOCK_MAPPING_VALUE_STATE);
            EmitNode(evt, false, true, false);
        }
    }

    /// <summary>Expect a block value node.</summary>
    private void EmitBlockMappingValue(ParsingEvent evt, bool isSimple)
    {
        if (isSimple)
        {
            WriteIndicator(":", false, false, false);
        }
        else
        {
            WriteIndent();
            WriteIndicator(":", true, false, true);
        }
        _states.Push(EmitterState.YAML_EMIT_BLOCK_MAPPING_KEY_STATE);
        EmitNode(evt, false, true, false);
    }

    private void WriteBlockScalarHints(string value)
    {
        var analyzer = new StringLookAheadBuffer(value);

        if (analyzer.IsSpace() || analyzer.IsBreak())
        {
            var indent_hint = FormattableString.Invariant($"{_bestIndent}");
            WriteIndicator(indent_hint, false, false, false);
        }

        _isOpenEnded = false;

        string? chomp_hint = null;
        if (value.Length == 0 || !analyzer.IsBreak(value.Length - 1))
        {
            chomp_hint = "-";
        }
        else if (value.Length == 1 || analyzer.IsBreak(value.Length - 2))
        {
            chomp_hint = "+";
            _isOpenEnded = true;
        }

        if (chomp_hint != null)
        {
            WriteIndicator(chomp_hint, false, false, false);
        }
    }
}
