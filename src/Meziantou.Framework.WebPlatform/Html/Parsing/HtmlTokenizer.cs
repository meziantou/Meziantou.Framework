using System.Buffers;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;

namespace Meziantou.Framework.WebPlatform.Html.Parsing;

internal enum TokenizerState : byte
{
    Data,
    Rcdata,
    Rawtext,
    ScriptData,
    Plaintext,
    TagOpen,
    EndTagOpen,
    TagName,
    RcdataLessThanSign,
    RcdataEndTagOpen,
    RcdataEndTagName,
    RawtextLessThanSign,
    RawtextEndTagOpen,
    RawtextEndTagName,
    ScriptDataLessThanSign,
    ScriptDataEndTagOpen,
    ScriptDataEndTagName,
    ScriptDataEscapeStart,
    ScriptDataEscapeStartDash,
    ScriptDataEscaped,
    ScriptDataEscapedDash,
    ScriptDataEscapedDashDash,
    ScriptDataEscapedLessThanSign,
    ScriptDataEscapedEndTagOpen,
    ScriptDataEscapedEndTagName,
    ScriptDataDoubleEscapeStart,
    ScriptDataDoubleEscaped,
    ScriptDataDoubleEscapedDash,
    ScriptDataDoubleEscapedDashDash,
    ScriptDataDoubleEscapedLessThanSign,
    ScriptDataDoubleEscapeEnd,
    BeforeAttributeName,
    AttributeName,
    AfterAttributeName,
    BeforeAttributeValue,
    AttributeValueDoubleQuoted,
    AttributeValueSingleQuoted,
    AttributeValueUnquoted,
    AfterAttributeValueQuoted,
    SelfClosingStartTag,
    BogusComment,
    MarkupDeclarationOpen,
    CommentStart,
    CommentStartDash,
    Comment,
    CommentLessThanSign,
    CommentLessThanSignBang,
    CommentLessThanSignBangDash,
    CommentLessThanSignBangDashDash,
    CommentEndDash,
    CommentEnd,
    CommentEndBang,
    Doctype,
    BeforeDoctypeName,
    DoctypeName,
    AfterDoctypeName,
    AfterDoctypePublicKeyword,
    BeforeDoctypePublicIdentifier,
    DoctypePublicIdentifierDoubleQuoted,
    DoctypePublicIdentifierSingleQuoted,
    AfterDoctypePublicIdentifier,
    BetweenDoctypePublicAndSystemIdentifiers,
    AfterDoctypeSystemKeyword,
    BeforeDoctypeSystemIdentifier,
    DoctypeSystemIdentifierDoubleQuoted,
    DoctypeSystemIdentifierSingleQuoted,
    AfterDoctypeSystemIdentifier,
    BogusDoctype,
    CdataSection,
    CdataSectionBracket,
    CdataSectionEnd,
    ProcessingInstructionOpen,
    ProcessingInstructionTarget,
    AfterProcessingInstructionTarget,
    ProcessingInstructionData,
    ProcessingInstructionQuestionable,
    CharacterReference,
    NamedCharacterReference,
    AmbiguousAmpersand,
    NumericCharacterReference,
    HexadecimalCharacterReferenceStart,
    HexadecimalCharacterReference,
    DecimalCharacterReference,
    NumericCharacterReferenceEnd,
}

/// <summary>
/// The HTML tokenizer (https://html.spec.whatwg.org/multipage/parsing.html#tokenization).
/// The input is preprocessed on the fly (newline normalization). Consecutive character tokens are merged into runs.
/// </summary>
internal sealed class HtmlTokenizer
{
    private const int Eof = -1;

    // Characters that can produce input stream errors; the fast paths also stop at them when errors are reported
    private static readonly string InputStreamErrorChars = CreateInputStreamErrorChars();

    private static readonly FastPathStopChars DataStopChars = new("&<\0\r");
    private static readonly FastPathStopChars RawTextStopChars = new("<\0\r");
    private static readonly FastPathStopChars PlainTextStopChars = new("\0\r");
    private static readonly FastPathStopChars DoubleQuotedStopChars = new("\"&\0\r");
    private static readonly FastPathStopChars SingleQuotedStopChars = new("'&\0\r");
    private static readonly FastPathStopChars UnquotedStopChars = new("\t\n\f\r &>\0\"'<=`");
    private static readonly FastPathStopChars TagNameStopChars = new("\t\n\f\r />\0ABCDEFGHIJKLMNOPQRSTUVWXYZ");
    private static readonly FastPathStopChars AttributeNameStopChars = new("\t\n\f\r />=\0\"'<ABCDEFGHIJKLMNOPQRSTUVWXYZ");
    private static readonly FastPathStopChars CommentStopChars = new("<-\0\r");
    private static readonly FastPathStopChars BogusCommentStopChars = new(">\0\r");
    private static readonly FastPathStopChars EscapedScriptStopChars = new("<-\0\r");
    private static readonly FastPathStopChars CdataStopChars = new("]\r");

    private static string CreateInputStreamErrorChars()
    {
        var builder = new StringBuilder();
        for (var c = 0x01; c <= 0x1F; c++)
        {
            if (c is not ('\t' or '\n' or '\f' or '\r'))
            {
                builder.Append((char)c);
            }
        }

        for (var c = 0x7F; c <= 0x9F; c++)
        {
            builder.Append((char)c);
        }

        for (var c = 0xD800; c <= 0xDFFF; c++)
        {
            builder.Append((char)c);
        }

        for (var c = 0xFDD0; c <= 0xFDEF; c++)
        {
            builder.Append((char)c);
        }

        builder.Append((char)0xFFFE).Append((char)0xFFFF);
        return builder.ToString();
    }

    // The input stream is a list of segments: _input holds the current one, which ends at _end, and _nextSegments holds the
    // characters that follow it (the characters inserted before the rest of the input, the chunks not read yet). The
    // positions are indexes of _input, which start at _inputOffset in the input stream; _firstLine is the line of the first
    // characters of _input, whose previous characters are not kept.
    private string _input;
    private int _end;
    private int _inputOffset;
    private HtmlLinePosition _firstLine = new(Position: 0, Line: 1, LineStart: 0);
    private readonly List<InputSegment> _nextSegments = [];
    private int _nextSegmentsLength;

    // The line of the last position given by GetCurrentLineAndColumn, counted incrementally (the characters before the
    // position of the tokenizer do not change)
    private HtmlLinePosition _currentLine = new(Position: 0, Line: 1, LineStart: 0);

    private readonly record struct InputSegment(string Text, int Start, int Length);

    private readonly Action<HtmlParseErrorInfo>? _errorHandler;

    private readonly NameTable _nameTable;
    private int _position;
    private int _tagStart;

    // The tokenizer stops at _limit: the end of the input, or the insertion point while it processes the characters
    // inserted by document.write() (https://html.spec.whatwg.org/multipage/dynamic-markup-insertion.html#document-write-steps).
    // When it can stop before the end of file (_canSuspend), a token that is not complete at the limit continues when more
    // characters are inserted (see NextTokenSuspendable).
    private int _limit;
    private bool _isLimitValid;

    // The position of the character that follows a carriage return consumed at the limit of the input, or -1
    private int _lineFeedSkipPosition = -1;
    private int? _stopFromEnd;
    private bool _eofInserted = true;
    private bool _canSuspend;

    // Set by a state that looks ahead when it needs characters after the limit, before the end of the file. The state has not
    // changed the token, and the position is the one of the first character that it reads: it runs again from its start.
    private bool _needsMoreInput;

    // The start of the last markup or character reference that follows the text, and the length of the pending character run at
    // this position: the end of the characters returned before a token that is not complete
    private int _markupStart;
    private int _markupCharacterCount = -1;
    private int _charactersEnd = -1;

    private TokenizerState _state;
    private TokenizerState _returnState;
    private bool _reconsume;
    private int _current;

    // Pending character run
    private InputTextBuilder _characters = new();

    // Pending non-character token, emitted after the character run
    private HtmlTokenType _pendingTokenType;

    // Current tag token
    private readonly InputTextBuilder _tagName = new();
    private bool _isEndTag;
    private bool _selfClosing;
    private readonly List<HtmlTokenAttribute> _attributes = [];
    private readonly InputTextBuilder _attributeName = new();
    private readonly InputTextBuilder _attributeValue = new();
    private bool _hasCurrentAttribute;
    private bool _currentAttributeIsDuplicate;

    // The names of the attributes of the current tag, used to find the duplicates once the tag has many attributes: comparing
    // the name with each attribute is quadratic in the number of attributes. The set holds the first _attributeNameSetCount
    // attributes of _attributes.
    private const int AttributeNameSetThreshold = 16;
    private HashSet<string>? _attributeNameSet;
    private int _attributeNameSetCount;

    /// <summary>Whether the current tag token had a duplicate-attribute parse error (https://w3c.github.io/webappsec-csp/#is-element-nonceable).</summary>
    private bool _tagHadDuplicateAttribute;
    private int _streamErrorsReportedUpTo;
    private string? _lastStartTagName;

    // Current comment, DOCTYPE, processing instruction token
    private readonly InputTextBuilder _commentData = new();
    private StringBuilder? _doctypeName;
    private StringBuilder? _doctypePublicId;
    private StringBuilder? _doctypeSystemId;
    private bool _doctypeNameMissing;
    private bool _doctypePublicIdMissing;
    private bool _doctypeSystemIdMissing;
    private bool _forceQuirks;
    private readonly InputTextBuilder _temporaryBuffer = new();
    private StringBuilder? _piData;

    // The buffers of the rare tokens are created when they are first used: most fragments have none, and the fragment
    // parser creates a tokenizer for each call
    private StringBuilder DoctypeNameBuffer => _doctypeName ??= new();

    private StringBuilder DoctypePublicIdBuffer => _doctypePublicId ??= new();

    private StringBuilder DoctypeSystemIdBuffer => _doctypeSystemId ??= new();

    private StringBuilder PiDataBuffer => _piData ??= new();

    private string _piTarget = "";
    private long _characterReferenceCode;

    /// <summary>The names and the values shared by the tokens (and the texts of the tree builder).</summary>
    public NameTable NameTable => _nameTable;

    public HtmlTokenizer(string input, Action<HtmlParseErrorInfo>? errorHandler, NameTable nameTable)
    {
        _input = input;
        _errorHandler = errorHandler;
        _nameTable = nameTable;
        _end = input.Length;
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Dynamic markup insertion (https://html.spec.whatwg.org/multipage/parsing.html#the-input-byte-stream)
    // ----------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Gets or sets whether the end of the input is the end of the file. It is false for a script-created parser
    /// (<c>document.open()</c>) until <c>document.close()</c> inserts the explicit "EOF" character: the tokenizer waits
    /// for more characters at the end of the input.
    /// </summary>
    public bool EofInserted
    {
        get => _eofInserted;
        set
        {
            _eofInserted = value;
            _isLimitValid = false;
        }
    }

    /// <summary>
    /// Gets or sets the position (from the end of the input) where the tokenizer stops, or null to tokenize until the end
    /// of the input: the insertion point while the parser processes the characters inserted by <c>document.write()</c>.
    /// </summary>
    public int? StopFromEnd
    {
        get => _stopFromEnd;
        set
        {
            _stopFromEnd = value;
            _isLimitValid = false;
        }
    }

    /// <summary>Gets the position of the next input character, from the end of the input (the insertion point after a script end tag).</summary>
    public int PositionFromEnd => _end - _position + _nextSegmentsLength;

    /// <summary>Gets the characters of the input stream that are not consumed yet (the input of a speculative parser).</summary>
    public string RemainingInput => Join(_position, _nextSegments.Count);

    /// <summary>
    /// Gets the index in the input of the '&lt;' of the last markup (a tag, a comment, a DOCTYPE...) that does not start in an
    /// escaped script (used by the encoding prescan): the tokenizer may have consumed a tag when it returns the characters
    /// before it.
    /// </summary>
    public int TagStartPosition => _inputOffset + _tagStart;

    /// <summary>Gets whether a token was consumed after the characters returned by the last call of <see cref="NextToken"/> (it is returned by the next call).</summary>
    public bool HasPendingToken => _pendingTokenType != HtmlTokenType.None;

    /// <summary>Gets whether the tokenizer stopped inside a markup (a tag, a comment, a DOCTYPE...), which starts at <see cref="TagStartPosition"/>.</summary>
    public bool IsInMarkup => !IsTextState(_state) && (_state < TokenizerState.CharacterReference || IsConsumedAsPartOfAnAttribute);

    /// <summary>Gets the number of characters of the input stream (the consumed ones and the ones inserted by <c>document.write()</c> included).</summary>
    public int InputLength => _inputOffset + _end + _nextSegmentsLength;

    /// <summary>Gets whether characters were inserted in the input stream, or replaced, since the tokenizer was created.</summary>
    public bool IsInputChanged { get; private set; }

    /// <summary>
    /// Creates a parse error of the tree builder: its position is the last character of the current token, or the end of the
    /// input for the end-of-file token.
    /// </summary>
    public HtmlParseErrorInfo CreateTokenError(string code) => CreateError(code, TokenType switch
    {
        HtmlTokenType.EndOfFile => _position,

        // The tokenizer consumed the markup after the characters: they end before its '<'
        HtmlTokenType.Characters when _charactersEnd >= 0 => Math.Max(0, _charactersEnd - 1),
        HtmlTokenType.Characters when _pendingTokenType is not (HtmlTokenType.None or HtmlTokenType.EndOfFile) => Math.Max(0, _tagStart - 1),
        _ => Math.Max(0, _position - 1),
    });

    private void ReportError(HtmlParseErrorInfo error) => _errorHandler?.Invoke(error);

    private HtmlParseErrorInfo CreateError(string code, int index) => new(code, _input, index, _inputOffset, _firstLine);

    /// <summary>
    /// Gets the line (1-based) and the column (0-based, in UTF-16 code units) of the next input character, e.g. the start of
    /// the source text of a script whose start tag was just tokenized.
    /// </summary>
    public (int Line, int Column) GetCurrentLineAndColumn()
    {
        var position = Math.Min(_position, _end);
        if (position < _currentLine.Position)
        {
            _currentLine = _firstLine;
        }

        _currentLine = GetLinePosition(_currentLine, position);
        return (_currentLine.Line, position - _currentLine.LineStart);
    }

    /// <summary>Returns the line of a position of the current input, counted from a previous position.</summary>
    private HtmlLinePosition GetLinePosition(HtmlLinePosition start, int position)
    {
        var (_, line, lineStart) = start;

        // Fast path: without CR, the lines end at the LF characters
        var slice = _input.AsSpan(start.Position, position - start.Position);
        if (!slice.Contains('\r'))
        {
            var lineFeedCount = slice.Count('\n');
            if (lineFeedCount > 0)
            {
                line += lineFeedCount;
                lineStart = start.Position + slice.LastIndexOf('\n') + 1;
            }

            return new HtmlLinePosition(position, line, lineStart);
        }

        for (var i = start.Position; i < position; i++)
        {
            var c = _input[i];
            if (c == '\n' || (c == '\r' && (i + 1 >= _end || _input[i + 1] != '\n')))
            {
                line++;
                lineStart = i + 1;
            }
        }

        return new HtmlLinePosition(position, line, lineStart);
    }

    /// <summary>Gets whether the last call of <see cref="NextToken"/> stopped at the limit without a token (it returned <see cref="HtmlTokenType.None"/>).</summary>
    public bool IsWaitingForInput { get; private set; }

    /// <summary>
    /// Inserts characters in the input stream, at a position given from the end of the input (https://html.spec.whatwg.org/multipage/dynamic-markup-insertion.html#document-write-steps).
    /// The input is not copied: it is split at this position, and the tokenizer reads the inserted characters when it reaches them.
    /// </summary>
    public void Insert(int positionFromEnd, string text)
    {
        _isLimitValid = false;
        if (text.Length == 0)
            return;

        IsInputChanged = true;
        var index = _nextSegments.Count;
        var followingLength = 0;
        while (index > 0 && followingLength < positionFromEnd)
        {
            index--;
            followingLength += _nextSegments[index].Length;
        }

        if (followingLength > positionFromEnd)
        {
            // The position is in the segment at the index
            var segment = _nextSegments[index];
            var length = followingLength - positionFromEnd;
            _nextSegments[index] = segment with { Length = length };
            index++;
            _nextSegments.Insert(index, new InputSegment(segment.Text, segment.Start + length, segment.Length - length));
        }
        else if (followingLength < positionFromEnd)
        {
            // The position is in the current segment, whose next characters become a segment
            var length = Math.Min(positionFromEnd - followingLength, _end - _position);
            if (length > 0)
            {
                _end -= length;
                _nextSegments.Insert(0, new InputSegment(_input, _end, length));
                _nextSegmentsLength += length;
            }

            index = 0;
        }

        _nextSegments.Insert(index, new InputSegment(text, 0, text.Length));
        _nextSegmentsLength += text.Length;
    }

    /// <summary>Replaces the characters of the input that are not consumed yet (the parser changes the encoding of the rest of the input).</summary>
    public void ReplaceRemainingInput(string text)
    {
        _end = _position;
        _nextSegments.Clear();
        _nextSegmentsLength = 0;
        IsInputChanged = true;
        Insert(positionFromEnd: 0, text);
    }

    /// <summary>
    /// Updates the limit after a change of the input or of the insertion point. The next segments that precede the limit
    /// become the current one, without the characters already consumed: a document that arrives in many chunks, or that is
    /// written by many calls of <c>document.write()</c>, is copied a constant number of times.
    /// </summary>
    private void UpdateLimit()
    {
        _isLimitValid = true;
        _canSuspend = _stopFromEnd is not null || !_eofInserted;
        var remainingLength = _nextSegmentsLength - (_stopFromEnd ?? 0);
        if (remainingLength > 0)
        {
            var count = 0;
            for (var length = 0; length < remainingLength; count++)
            {
                var segment = _nextSegments[count];
                length += segment.Length;
                if (length > remainingLength)
                {
                    // The limit is in the segment
                    var following = length - remainingLength;
                    _nextSegments[count] = segment with { Length = segment.Length - following };
                    _nextSegments.Insert(count + 1, new InputSegment(segment.Text, segment.Start + segment.Length - following, following));
                    length = remainingLength;
                }
            }

            MoveToNextSegments(count);
            _nextSegmentsLength -= remainingLength;
            _limit = _end;
        }
        else
        {
            _limit = _end + remainingLength;
        }

        // https://html.spec.whatwg.org/multipage/parsing.html#preprocessing-the-input-stream: a line feed that follows a
        // carriage return is ignored, also when they are inserted separately
        if (_lineFeedSkipPosition >= 0 && _lineFeedSkipPosition == _position && _position < _limit)
        {
            if (_input[_position] == '\n')
            {
                _position++;
            }

            _lineFeedSkipPosition = -1;
        }
    }

    private void MoveToNextSegments(int count)
    {
        // The states look at the previous characters when they reconsume a character or report an error, and the carriage
        // return before a line feed is not the end of a line
        string input;
        int start;
        int end;
        var keptLength = _errorHandler is not null || _reconsume || (_position > 0 && _input[_position - 1] == '\r') ? Math.Min(_position - _firstLine.Position, 2) : 0;
        if (count == 1 && keptLength == 0 && _position == _end)
        {
            (input, start, var length) = _nextSegments[0];
            end = start + length;
        }
        else
        {
            input = Join(_position - keptLength, count);
            start = keptLength;
            end = input.Length;
        }

        _nextSegments.RemoveRange(0, count);

        // The positions are the ones of the new input
        var offset = _position - start;
        var firstPosition = _position - keptLength;
        _firstLine = GetLinePosition(_currentLine.Position <= firstPosition ? _currentLine : _firstLine, firstPosition).Move(offset);
        _currentLine = _firstLine;
        _input = input;
        _end = end;
        _inputOffset += offset;
        _position -= offset;
        _tagStart -= offset;
        _streamErrorsReportedUpTo -= offset;
        _markupStart -= offset;
        if (_lineFeedSkipPosition >= 0)
        {
            _lineFeedSkipPosition -= offset;
        }
    }

    /// <summary>Returns the characters of the current segment from a position, and the ones of the next segments.</summary>
    private string Join(int start, int segmentCount)
    {
        if (segmentCount == 0)
            return _input[start.._end];

        var length = _end - start;
        for (var i = 0; i < segmentCount; i++)
        {
            length += _nextSegments[i].Length;
        }

        return string.Create(length, (Tokenizer: this, Start: start, SegmentCount: segmentCount), static (span, state) =>
        {
            var tokenizer = state.Tokenizer;
            var current = tokenizer._input.AsSpan(state.Start, tokenizer._end - state.Start);
            current.CopyTo(span);
            span = span[current.Length..];
            for (var i = 0; i < state.SegmentCount; i++)
            {
                var (text, segmentStart, segmentLength) = tokenizer._nextSegments[i];
                text.AsSpan(segmentStart, segmentLength).CopyTo(span);
                span = span[segmentLength..];
            }
        });
    }

    /// <summary>
    /// Whether the next state needs a character after the limit, before the end of the file: it cannot run until more characters
    /// are inserted (see <see cref="NextTokenSuspendable"/>).
    /// </summary>
    private bool MustWaitForInput => _canSuspend && !_reconsume && _position >= _limit;

    private static bool IsTextState(TokenizerState state) => state is TokenizerState.Data or TokenizerState.Rcdata or TokenizerState.Rawtext or TokenizerState.ScriptData or TokenizerState.Plaintext;

    /// <summary>Used by the tree builder to check whether the adjusted current node is in the HTML namespace (for CDATA sections).</summary>
    public Func<bool>? IsAdjustedCurrentNodeInForeignContent { get; set; }

    public TokenizerState State
    {
        get => _state;
        set => _state = value;
    }

    /// <summary>Sets the name of the last start tag emitted (used by the tests and by the fragment case).</summary>
    public string? LastStartTagName
    {
        get => _lastStartTagName;
        set => _lastStartTagName = value;
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Current token (valid after NextToken returns)
    // ----------------------------------------------------------------------------------------------------------------

    public HtmlTokenType TokenType { get; private set; }

    public ReadOnlySpan<char> Characters => _emittedCharacters.Span;

    private InputTextBuilder _emittedCharacters = new();

    public HtmlTagToken? Tag { get; private set; }

    public string CommentData { get; private set; } = "";

    public string? DoctypeName { get; private set; }

    public string? DoctypePublicId { get; private set; }

    public string? DoctypeSystemId { get; private set; }

    public bool DoctypeForceQuirks { get; private set; }

    public string ProcessingInstructionTarget { get; private set; } = "";

    public string ProcessingInstructionData { get; private set; } = "";

    // Token emitted by the state machine, waiting for the character run to be returned first
    private HtmlTagToken? _pendingTag;

    /// <summary>
    /// The tag tokens released by the tree builder, reused for the next tags. There are two: the token of a formatting element
    /// (e.g. &lt;a&gt;) is released while its end tag is processed, and the end tag token is released next.
    /// </summary>
    private HtmlTagToken? _freeTag;
    private HtmlTagToken? _freeTag2;
    private string _pendingComment = "";
    private string? _pendingDoctypeName;
    private string? _pendingDoctypePublicId;
    private string? _pendingDoctypeSystemId;
    private bool _pendingDoctypeForceQuirks;
    private string _pendingPiTarget = "";
    private string _pendingPiData = "";

    /// <summary>
    /// Runs the state machine until a token is available. Returns <see cref="HtmlTokenType.None"/> when the tokenizer stops
    /// at its limit before the end of the file (see <see cref="StopFromEnd"/> and <see cref="EofInserted"/>).
    /// </summary>
    public HtmlTokenType NextToken()
    {
        IsWaitingForInput = false;
        _charactersEnd = -1;
        if (_pendingTokenType != HtmlTokenType.None)
        {
            ReturnPendingToken();
            return TokenType;
        }

        if (!_isLimitValid)
        {
            UpdateLimit();
        }

        if (_canSuspend)
            return NextTokenSuspendable();

        while (_pendingTokenType == HtmlTokenType.None)
        {
            Step();
        }

        return ReturnToken();
    }

    /// <summary>
    /// <see cref="NextToken"/> when the tokenizer can stop before the end of the file. When the tokenizer needs a character after
    /// its limit, it keeps its state (the names, the values and the text read so far), even inside a token, and it continues
    /// when more characters are inserted: a token that arrives in many chunks is read once. The limit is checked before a state
    /// consumes a character, as each call of <c>document.write()</c> stops here: an exception would be most of its cost.
    /// </summary>
    private HtmlTokenType NextTokenSuspendable()
    {
        while (_pendingTokenType == HtmlTokenType.None)
        {
            // (the state at the end of a numeric character reference is the only one that does not read a character)
            if (_needsMoreInput || (MustWaitForInput && _state != TokenizerState.NumericCharacterReferenceEnd))
            {
                _needsMoreInput = false;
                if (_characters.Length > 0)
                {
                    _charactersEnd = _characters.Length == _markupCharacterCount ? _markupStart : _position;
                    ReturnCharacters();
                    return TokenType;
                }

                IsWaitingForInput = true;
                TokenType = HtmlTokenType.None;
                return HtmlTokenType.None;
            }

            Step();
        }

        return ReturnToken();
    }

    private HtmlTokenType ReturnToken()
    {
        if (_characters.Length > 0)
        {
            // Return the character run first; the other token is returned by the next call
            ReturnCharacters();
            return TokenType;
        }

        ReturnPendingToken();
        return TokenType;
    }

    private void ReturnCharacters()
    {
        (_emittedCharacters, _characters) = (_characters, _emittedCharacters);
        _characters.Clear();
        _markupCharacterCount = -1;
        TokenType = HtmlTokenType.Characters;
    }

    private void ReturnPendingToken()
    {
        TokenType = _pendingTokenType;
        _pendingTokenType = HtmlTokenType.None;
        switch (TokenType)
        {
            case HtmlTokenType.StartTag:
            case HtmlTokenType.EndTag:
                Tag = _pendingTag;
                _pendingTag = null;
                break;
            case HtmlTokenType.Comment:
                CommentData = _pendingComment;
                break;
            case HtmlTokenType.Doctype:
                DoctypeName = _pendingDoctypeName;
                DoctypePublicId = _pendingDoctypePublicId;
                DoctypeSystemId = _pendingDoctypeSystemId;
                DoctypeForceQuirks = _pendingDoctypeForceQuirks;
                break;
            case HtmlTokenType.ProcessingInstruction:
                ProcessingInstructionTarget = _pendingPiTarget;
                ProcessingInstructionData = _pendingPiData;
                break;
        }
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Input stream
    // ----------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Consumes the next input character (with newline normalization). Returns <see cref="Eof"/> at the end. The caller checks
    /// <see cref="MustWaitForInput"/> before: <see cref="NextTokenSuspendable"/> for the first character read by a state, and
    /// the states that continue with the next one without returning to it.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int Consume()
    {
        if (_reconsume)
        {
            _reconsume = false;
            return _current;
        }

        if (_position >= _limit)
        {
            Debug.Assert(!_canSuspend, "The end of the file is not known");
            _current = Eof;
            return Eof;
        }

        int c = _input[_position++];
        if (c == '\r')
        {
            if (_position < _limit)
            {
                if (_input[_position] == '\n')
                {
                    _position++;
                }
            }
            else
            {
                // The next character is not inserted yet (e.g. document.write("\r") then document.write("\n")): a line
                // feed inserted there is ignored
                _lineFeedSkipPosition = _position;
            }

            c = '\n';
        }
        else if (_errorHandler is not null && (c >= 0x7F || (c < 0x20 && c is not ('\t' or '\n' or '\f' or '\0'))))
        {
            ReportInputStreamError(c);
        }

        _current = c;
        return c;
    }

    /// <summary>Reports the errors of the preprocessing of the input stream (https://html.spec.whatwg.org/multipage/parsing.html#preprocessing-the-input-stream).</summary>
    private void ReportInputStreamError(int c)
    {
        var offset = _position - 1;
        if (offset < _streamErrorsReportedUpTo)
            return;

        if (char.IsHighSurrogate((char)c))
        {
            if (_position < _end && char.IsLowSurrogate(_input[_position]))
            {
                var codePoint = char.ConvertToUtf32((char)c, _input[_position]);
                if ((codePoint & 0xFFFE) == 0xFFFE)
                {
                    ReportError(CreateError("noncharacter-in-input-stream", offset));
                }

                return;
            }

            ReportError(CreateError("surrogate-in-input-stream", offset));
            return;
        }

        if (char.IsLowSurrogate((char)c))
        {
            if (offset > 0 && char.IsHighSurrogate(_input[offset - 1]))
                return;

            ReportError(CreateError("surrogate-in-input-stream", offset));
            return;
        }

        if (c is (>= 0xFDD0 and <= 0xFDEF) or 0xFFFE or 0xFFFF)
        {
            ReportError(CreateError("noncharacter-in-input-stream", offset));
            return;
        }

        if (c is ((>= 0x01 and <= 0x1F) and not ('\t' or '\n' or '\f' or '\r')) or (>= 0x7F and <= 0x9F))
        {
            ReportError(CreateError("control-character-in-input-stream", offset));
        }
    }

    /// <summary>Reconsumes the current input character in the given state.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void Reconsume(TokenizerState state)
    {
        _reconsume = true;
        _state = state;
    }

    /// <summary>Returns true when the next characters (not yet consumed) match <paramref name="value"/>.</summary>
    private bool NextCharactersAre(string value, bool ignoreCase)
    {
        if (_reconsume || _limit - _position < value.Length)
            return false;

        var span = _input.AsSpan(_position, value.Length);
        return ignoreCase ? Ascii.EqualsIgnoreCase(span, value) : span.SequenceEqual(value);
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Emitting
    // ----------------------------------------------------------------------------------------------------------------

    private void EmitCharacter(char c) => _characters.Append(c);

    private void EmitCharacter(int codePoint)
    {
        if (codePoint < 0x10000)
        {
            EmitCharacter((char)codePoint);
            return;
        }

        Span<char> buffer = stackalloc char[2];
        new Rune(codePoint).EncodeToUtf16(buffer);
        EmitCharacter(buffer[0]);
        EmitCharacter(buffer[1]);
    }

    private void EmitCharacters(ReadOnlySpan<char> value) => _characters.Append(value);

    private void EmitEndOfFile()
    {
        _pendingTokenType = HtmlTokenType.EndOfFile;
    }

    private void EmitComment()
    {
        _pendingComment = _commentData.ToString();
        _pendingTokenType = HtmlTokenType.Comment;
    }

    private void EmitDoctype()
    {
        _pendingDoctypeName = _doctypeNameMissing ? null : DoctypeNameBuffer.ToString();
        _pendingDoctypePublicId = _doctypePublicIdMissing ? null : DoctypePublicIdBuffer.ToString();
        _pendingDoctypeSystemId = _doctypeSystemIdMissing ? null : DoctypeSystemIdBuffer.ToString();
        _pendingDoctypeForceQuirks = _forceQuirks;
        _pendingTokenType = HtmlTokenType.Doctype;
    }

    private void EmitProcessingInstruction()
    {
        _pendingPiTarget = _piTarget;
        _pendingPiData = PiDataBuffer.ToString();
        _pendingTokenType = HtmlTokenType.ProcessingInstruction;
    }

    private void EmitTag()
    {
        FinishAttribute();
        var name = _nameTable.GetTagName(_tagName.Span, out var tagId);
        var attributes = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_attributes);
        if (_isEndTag)
        {
            if (attributes.Length > 0)
            {
                ReportError("end-tag-with-attributes");
            }

            if (_selfClosing)
            {
                ReportError("end-tag-with-trailing-solidus");
            }

            _pendingTokenType = HtmlTokenType.EndTag;
        }
        else
        {
            _lastStartTagName = name;
            _pendingTokenType = HtmlTokenType.StartTag;
        }

        if ((_freeTag ?? _freeTag2) is { } tag)
        {
            if (_freeTag is not null)
            {
                _freeTag = null;
            }
            else
            {
                _freeTag2 = null;
            }

            tag.Name = name;
            tag.TagId = tagId;
            tag.SetAttributes(attributes);
            tag.SelfClosing = _selfClosing;
            tag.SelfClosingAcknowledged = false;
            _pendingTag = tag;
        }
        else
        {
            _pendingTag = new HtmlTagToken(name, tagId, attributes.IsEmpty ? [] : attributes.ToArray(), _selfClosing);
        }

        _pendingTag.HadDuplicateAttribute = _tagHadDuplicateAttribute;
    }

    /// <summary>
    /// Called by the tree builder when it processed a tag token it does not keep: the token is reused for the next tag. A
    /// token is not released while it is processed, so a nested parse (e.g. document.write() from a script) uses other tokens.
    /// </summary>
    public void ReleaseTag(HtmlTagToken tag)
    {
        // A token is only reused once: a token released twice would be the token of two tags
        if (ReferenceEquals(tag, _freeTag) || ReferenceEquals(tag, _freeTag2))
            return;

        if (_freeTag is null)
        {
            _freeTag = tag;
        }
        else
        {
            _freeTag2 = tag;
        }
    }

    private void CreateTagToken(bool isEndTag)
    {
        _isEndTag = isEndTag;
        _tagName.Clear();
        _selfClosing = false;
        _attributes.Clear();
        if (_attributeNameSetCount > 0)
        {
            _attributeNameSet!.Clear();
            _attributeNameSetCount = 0;
        }

        _hasCurrentAttribute = false;
        _tagHadDuplicateAttribute = false;
    }

    /// <summary>When leaving the attribute name state, the attribute is removed if another attribute has the same name.</summary>
    private void LeaveAttributeName()
    {
        _currentAttributeIsDuplicate = false;
        if (_attributes.Count < AttributeNameSetThreshold)
        {
            foreach (var attribute in _attributes)
            {
                if (_attributeName.Equals(attribute.Name))
                {
                    ReportDuplicateAttribute();
                    return;
                }
            }

            return;
        }

        _attributeNameSet ??= new HashSet<string>(StringComparer.Ordinal);
        while (_attributeNameSetCount < _attributes.Count)
        {
            _attributeNameSet.Add(_attributes[_attributeNameSetCount++].Name);
        }

        if (_attributeNameSet.GetAlternateLookup<ReadOnlySpan<char>>().Contains(_attributeName.Span))
        {
            ReportDuplicateAttribute();
        }

        void ReportDuplicateAttribute()
        {
            ReportError("duplicate-attribute");
            _currentAttributeIsDuplicate = true;
        }
    }

    private void StartAttribute()
    {
        FinishAttribute();
        _currentAttributeIsDuplicate = false;
        _attributeName.Clear();
        _attributeValue.Clear();
        _hasCurrentAttribute = true;
    }

    /// <summary>Adds the current attribute to the token, unless an attribute with the same name exists (duplicate-attribute).</summary>
    private void FinishAttribute()
    {
        if (!_hasCurrentAttribute)
            return;

        _hasCurrentAttribute = false;
        if (_currentAttributeIsDuplicate)
        {
            _tagHadDuplicateAttribute = true;
            return;
        }

        var name = _nameTable.GetAttributeName(_attributeName.Span);

        // The classes repeat a lot in a document (unlike e.g. the URLs): their values are shared
        _attributes.Add(new HtmlTokenAttribute(name, ReferenceEquals(name, "class") ? _nameTable.GetAttributeValue(_attributeValue.Span) : _attributeValue.ToString()));
    }

    private bool IsAppropriateEndTag() => _lastStartTagName is not null && _tagName.Equals(_lastStartTagName);

    /// <summary>Reports an error at the current input character (or at the end of the input for EOF).</summary>
    private void ReportError(string code)
    {
        if (_errorHandler is null)
            return;

        var offset = _current == Eof && !_reconsume ? _position : Math.Max(0, _position - 1);
        ReportError(CreateError(code, offset));
    }

    /// <summary>Reports an error at the next input character (used by the states that look ahead and by character references).</summary>
    private void ReportErrorAtNextCharacter(string code)
    {
        ReportError(CreateError(code, _reconsume && _current != Eof ? Math.Max(0, _position - 1) : _position));
    }

    private void CreateDoctypeToken()
    {
        DoctypeNameBuffer.Clear();
        DoctypePublicIdBuffer.Clear();
        DoctypeSystemIdBuffer.Clear();
        _doctypeNameMissing = true;
        _doctypePublicIdMissing = true;
        _doctypeSystemIdMissing = true;
        _forceQuirks = false;
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Character references
    // ----------------------------------------------------------------------------------------------------------------

    private bool IsConsumedAsPartOfAnAttribute => _returnState is TokenizerState.AttributeValueDoubleQuoted or TokenizerState.AttributeValueSingleQuoted or TokenizerState.AttributeValueUnquoted;

    /// <summary>https://html.spec.whatwg.org/multipage/parsing.html#flush-code-points-consumed-as-a-character-reference</summary>
    private void FlushCodePointsConsumedAsCharacterReference() => AppendCharacterReference(_temporaryBuffer.Span);

    private void AppendCharacterReference(ReadOnlySpan<char> value) => (IsConsumedAsPartOfAnAttribute ? _attributeValue : _characters).Append(value);

    // ----------------------------------------------------------------------------------------------------------------
    // State machine
    // ----------------------------------------------------------------------------------------------------------------

    private void StartMarkup()
    {
        _tagStart = _position - 1;
        SaveMarkupStart();
    }

    private void SaveMarkupStart()
    {
        _markupStart = _position - 1;
        _markupCharacterCount = _characters.Length;
    }

    private void Step()
    {
        switch (_state)
        {
            case TokenizerState.Data:
            {
                if (AppendRun<AmpersandRule>(_characters, DataStopChars))
                    return;

                var c = Consume();
                switch (c)
                {
                    case '&':
                        SaveMarkupStart();
                        _returnState = TokenizerState.Data;
                        _state = TokenizerState.CharacterReference;
                        break;
                    case '<':
                        StartMarkup();
                        _state = TokenizerState.TagOpen;
                        break;
                    case '\0':
                        ReportError("unexpected-null-character");
                        EmitCharacter('\0');
                        break;
                    case Eof:
                        EmitEndOfFile();
                        break;
                    default:
                        EmitCharacter((char)c);
                        break;
                }

                break;
            }

            case TokenizerState.Rcdata:
            {
                if (AppendRun<AmpersandRule>(_characters, DataStopChars))
                    return;

                var c = Consume();
                switch (c)
                {
                    case '&':
                        SaveMarkupStart();
                        _returnState = TokenizerState.Rcdata;
                        _state = TokenizerState.CharacterReference;
                        break;
                    case '<':
                        StartMarkup();
                        _state = TokenizerState.RcdataLessThanSign;
                        break;
                    case '\0':
                        ReportError("unexpected-null-character");
                        EmitCharacter('\U0000FFFD');
                        break;
                    case Eof:
                        EmitEndOfFile();
                        break;
                    default:
                        EmitCharacter((char)c);
                        break;
                }

                break;
            }

            case TokenizerState.Rawtext:
            case TokenizerState.ScriptData:
            {
                if (AppendRun<NoRule>(_characters, RawTextStopChars))
                    return;

                var c = Consume();
                switch (c)
                {
                    case '<':
                        StartMarkup();
                        _state = _state == TokenizerState.Rawtext ? TokenizerState.RawtextLessThanSign : TokenizerState.ScriptDataLessThanSign;
                        break;
                    case '\0':
                        ReportError("unexpected-null-character");
                        EmitCharacter('\U0000FFFD');
                        break;
                    case Eof:
                        EmitEndOfFile();
                        break;
                    default:
                        EmitCharacter((char)c);
                        break;
                }

                break;
            }

            case TokenizerState.Plaintext:
            {
                if (AppendRun<NoRule>(_characters, PlainTextStopChars))
                    return;

                var c = Consume();
                switch (c)
                {
                    case '\0':
                        ReportError("unexpected-null-character");
                        EmitCharacter('\U0000FFFD');
                        break;
                    case Eof:
                        EmitEndOfFile();
                        break;
                    default:
                        EmitCharacter((char)c);
                        break;
                }

                break;
            }

            case TokenizerState.TagOpen:
            {
                var c = Consume();
                switch (c)
                {
                    case '!':
                        _state = TokenizerState.MarkupDeclarationOpen;
                        break;
                    case '/':
                        _state = TokenizerState.EndTagOpen;
                        break;
                    case '?':
                        _temporaryBuffer.Clear();
                        _state = TokenizerState.ProcessingInstructionOpen;
                        break;
                    case Eof:
                        ReportError("eof-before-tag-name");
                        EmitCharacter('<');
                        EmitEndOfFile();
                        break;
                    default:
                        if (char.IsAsciiLetter((char)c))
                        {
                            // The tag name state appends the letter (lowercased): the rest of the name is read by its fast path
                            CreateTagToken(isEndTag: false);
                            _tagName.Append(ToAsciiLower((char)c));
                            _state = TokenizerState.TagName;
                            goto tagName;
                        }
                        else
                        {
                            ReportError("invalid-first-character-of-tag-name");
                            EmitCharacter('<');
                            Reconsume(TokenizerState.Data);
                        }

                        break;
                }

                break;
            }

            case TokenizerState.EndTagOpen:
            {
                var c = Consume();
                if (c != Eof && char.IsAsciiLetter((char)c))
                {
                    CreateTagToken(isEndTag: true);
                    _tagName.Append(ToAsciiLower((char)c));
                    _state = TokenizerState.TagName;
                    goto tagName;
                }
                else if (c == '>')
                {
                    ReportError("missing-end-tag-name");
                    _state = TokenizerState.Data;
                }
                else if (c == Eof)
                {
                    ReportError("eof-before-tag-name");
                    EmitCharacter('<');
                    EmitCharacter('/');
                    EmitEndOfFile();
                }
                else
                {
                    ReportError("invalid-first-character-of-tag-name");
                    _commentData.Clear();
                    Reconsume(TokenizerState.BogusComment);
                }

                break;
            }

            // The tag states go to the label of the next tag state instead of returning to the loop of NextToken: they check
            // whether it can run
            case TokenizerState.TagName:
            tagName:
            {
                if (MustWaitForInput)
                    return;

                if (AppendRun<NoRule>(_tagName, TagNameStopChars))
                    return;

                var c = Consume();
                switch (c)
                {
                    case '\t' or '\n' or '\f' or ' ':
                        _state = TokenizerState.BeforeAttributeName;
                        goto beforeAttributeName;
                    case '/':
                        _state = TokenizerState.SelfClosingStartTag;
                        goto selfClosingStartTag;
                    case '>':
                        _state = TokenizerState.Data;
                        EmitTag();
                        break;
                    case '\0':
                        ReportError("unexpected-null-character");
                        _tagName.Append('\U0000FFFD');
                        break;
                    case Eof:
                        ReportError("eof-in-tag");
                        EmitEndOfFile();
                        break;
                    default:
                        _tagName.AppendConsumed(ToAsciiLower((char)c), _input, _position - 1);
                        break;
                }

                break;
            }

            case TokenizerState.RcdataLessThanSign:
                LessThanSign(TokenizerState.RcdataEndTagOpen, TokenizerState.Rcdata);
                break;

            case TokenizerState.RcdataEndTagOpen:
                EndTagOpen(TokenizerState.RcdataEndTagName, TokenizerState.Rcdata);
                break;

            case TokenizerState.RcdataEndTagName:
                EndTagName(TokenizerState.Rcdata);
                break;

            case TokenizerState.RawtextLessThanSign:
                LessThanSign(TokenizerState.RawtextEndTagOpen, TokenizerState.Rawtext);
                break;

            case TokenizerState.RawtextEndTagOpen:
                EndTagOpen(TokenizerState.RawtextEndTagName, TokenizerState.Rawtext);
                break;

            case TokenizerState.RawtextEndTagName:
                EndTagName(TokenizerState.Rawtext);
                break;

            case TokenizerState.ScriptDataLessThanSign:
            {
                var c = Consume();
                if (c == '/')
                {
                    _temporaryBuffer.Clear();
                    _state = TokenizerState.ScriptDataEndTagOpen;
                }
                else if (c == '!')
                {
                    _state = TokenizerState.ScriptDataEscapeStart;
                    EmitCharacter('<');
                    EmitCharacter('!');
                }
                else
                {
                    EmitCharacter('<');
                    Reconsume(TokenizerState.ScriptData);
                }

                break;
            }

            case TokenizerState.ScriptDataEndTagOpen:
                EndTagOpen(TokenizerState.ScriptDataEndTagName, TokenizerState.ScriptData);
                break;

            case TokenizerState.ScriptDataEndTagName:
                EndTagName(TokenizerState.ScriptData);
                break;

            case TokenizerState.ScriptDataEscapeStart:
            {
                var c = Consume();
                if (c == '-')
                {
                    _state = TokenizerState.ScriptDataEscapeStartDash;
                    EmitCharacter('-');
                }
                else
                {
                    Reconsume(TokenizerState.ScriptData);
                }

                break;
            }

            case TokenizerState.ScriptDataEscapeStartDash:
            {
                var c = Consume();
                if (c == '-')
                {
                    _state = TokenizerState.ScriptDataEscapedDashDash;
                    EmitCharacter('-');
                }
                else
                {
                    Reconsume(TokenizerState.ScriptData);
                }

                break;
            }

            case TokenizerState.ScriptDataEscaped:
            {
                if (AppendRun<EscapedScriptRule>(_characters, EscapedScriptStopChars))
                    return;

                var c = Consume();
                switch (c)
                {
                    case '-':
                        _state = TokenizerState.ScriptDataEscapedDash;
                        EmitCharacter('-');
                        break;
                    case '<':
                        _state = TokenizerState.ScriptDataEscapedLessThanSign;
                        break;
                    case '\0':
                        ReportError("unexpected-null-character");
                        EmitCharacter('\U0000FFFD');
                        break;
                    case Eof:
                        ReportError("eof-in-script-html-comment-like-text");
                        EmitEndOfFile();
                        break;
                    default:
                        EmitCharacter((char)c);
                        break;
                }

                break;
            }

            case TokenizerState.ScriptDataEscapedDash:
            {
                var c = Consume();
                switch (c)
                {
                    case '-':
                        _state = TokenizerState.ScriptDataEscapedDashDash;
                        EmitCharacter('-');
                        break;
                    case '<':
                        _state = TokenizerState.ScriptDataEscapedLessThanSign;
                        break;
                    case '\0':
                        ReportError("unexpected-null-character");
                        _state = TokenizerState.ScriptDataEscaped;
                        EmitCharacter('\U0000FFFD');
                        break;
                    case Eof:
                        ReportError("eof-in-script-html-comment-like-text");
                        EmitEndOfFile();
                        break;
                    default:
                        _state = TokenizerState.ScriptDataEscaped;
                        EmitCharacter((char)c);
                        break;
                }

                break;
            }

            case TokenizerState.ScriptDataEscapedDashDash:
            {
                var c = Consume();
                switch (c)
                {
                    case '-':
                        EmitCharacter('-');
                        break;
                    case '<':
                        _state = TokenizerState.ScriptDataEscapedLessThanSign;
                        break;
                    case '>':
                        _state = TokenizerState.ScriptData;
                        EmitCharacter('>');
                        break;
                    case '\0':
                        ReportError("unexpected-null-character");
                        _state = TokenizerState.ScriptDataEscaped;
                        EmitCharacter('\U0000FFFD');
                        break;
                    case Eof:
                        ReportError("eof-in-script-html-comment-like-text");
                        EmitEndOfFile();
                        break;
                    default:
                        _state = TokenizerState.ScriptDataEscaped;
                        EmitCharacter((char)c);
                        break;
                }

                break;
            }

            case TokenizerState.ScriptDataEscapedLessThanSign:
            {
                var c = Consume();
                if (c == '/')
                {
                    _temporaryBuffer.Clear();
                    _state = TokenizerState.ScriptDataEscapedEndTagOpen;
                }
                else if (c != Eof && char.IsAsciiLetter((char)c))
                {
                    _temporaryBuffer.Clear();
                    EmitCharacter('<');
                    Reconsume(TokenizerState.ScriptDataDoubleEscapeStart);
                }
                else
                {
                    EmitCharacter('<');
                    Reconsume(TokenizerState.ScriptDataEscaped);
                }

                break;
            }

            case TokenizerState.ScriptDataEscapedEndTagOpen:
                EndTagOpen(TokenizerState.ScriptDataEscapedEndTagName, TokenizerState.ScriptDataEscaped);
                break;

            case TokenizerState.ScriptDataEscapedEndTagName:
                EndTagName(TokenizerState.ScriptDataEscaped);
                break;

            case TokenizerState.ScriptDataDoubleEscapeStart:
            {
                var c = Consume();
                if (c is '\t' or '\n' or '\f' or ' ' or '/' or '>')
                {
                    _state = _temporaryBuffer.Equals("script") ? TokenizerState.ScriptDataDoubleEscaped : TokenizerState.ScriptDataEscaped;
                    EmitCharacter((char)c);
                }
                else if (c != Eof && char.IsAsciiLetter((char)c))
                {
                    _temporaryBuffer.Append(ToAsciiLower((char)c));
                    EmitCharacter((char)c);
                }
                else
                {
                    Reconsume(TokenizerState.ScriptDataEscaped);
                }

                break;
            }

            case TokenizerState.ScriptDataDoubleEscaped:
            {
                if (AppendRun<EscapedScriptRule>(_characters, EscapedScriptStopChars))
                    return;

                var c = Consume();
                switch (c)
                {
                    case '-':
                        _state = TokenizerState.ScriptDataDoubleEscapedDash;
                        EmitCharacter('-');
                        break;
                    case '<':
                        _state = TokenizerState.ScriptDataDoubleEscapedLessThanSign;
                        EmitCharacter('<');
                        break;
                    case '\0':
                        ReportError("unexpected-null-character");
                        EmitCharacter('\U0000FFFD');
                        break;
                    case Eof:
                        ReportError("eof-in-script-html-comment-like-text");
                        EmitEndOfFile();
                        break;
                    default:
                        EmitCharacter((char)c);
                        break;
                }

                break;
            }

            case TokenizerState.ScriptDataDoubleEscapedDash:
            {
                var c = Consume();
                switch (c)
                {
                    case '-':
                        _state = TokenizerState.ScriptDataDoubleEscapedDashDash;
                        EmitCharacter('-');
                        break;
                    case '<':
                        _state = TokenizerState.ScriptDataDoubleEscapedLessThanSign;
                        EmitCharacter('<');
                        break;
                    case '\0':
                        ReportError("unexpected-null-character");
                        _state = TokenizerState.ScriptDataDoubleEscaped;
                        EmitCharacter('\U0000FFFD');
                        break;
                    case Eof:
                        ReportError("eof-in-script-html-comment-like-text");
                        EmitEndOfFile();
                        break;
                    default:
                        _state = TokenizerState.ScriptDataDoubleEscaped;
                        EmitCharacter((char)c);
                        break;
                }

                break;
            }

            case TokenizerState.ScriptDataDoubleEscapedDashDash:
            {
                var c = Consume();
                switch (c)
                {
                    case '-':
                        EmitCharacter('-');
                        break;
                    case '<':
                        _state = TokenizerState.ScriptDataDoubleEscapedLessThanSign;
                        EmitCharacter('<');
                        break;
                    case '>':
                        _state = TokenizerState.ScriptData;
                        EmitCharacter('>');
                        break;
                    case '\0':
                        ReportError("unexpected-null-character");
                        _state = TokenizerState.ScriptDataDoubleEscaped;
                        EmitCharacter('\U0000FFFD');
                        break;
                    case Eof:
                        ReportError("eof-in-script-html-comment-like-text");
                        EmitEndOfFile();
                        break;
                    default:
                        _state = TokenizerState.ScriptDataDoubleEscaped;
                        EmitCharacter((char)c);
                        break;
                }

                break;
            }

            case TokenizerState.ScriptDataDoubleEscapedLessThanSign:
            {
                var c = Consume();
                if (c == '/')
                {
                    _temporaryBuffer.Clear();
                    _state = TokenizerState.ScriptDataDoubleEscapeEnd;
                    EmitCharacter('/');
                }
                else
                {
                    Reconsume(TokenizerState.ScriptDataDoubleEscaped);
                }

                break;
            }

            case TokenizerState.ScriptDataDoubleEscapeEnd:
            {
                var c = Consume();
                if (c is '\t' or '\n' or '\f' or ' ' or '/' or '>')
                {
                    _state = _temporaryBuffer.Equals("script") ? TokenizerState.ScriptDataEscaped : TokenizerState.ScriptDataDoubleEscaped;
                    EmitCharacter((char)c);
                }
                else if (c != Eof && char.IsAsciiLetter((char)c))
                {
                    _temporaryBuffer.Append(ToAsciiLower((char)c));
                    EmitCharacter((char)c);
                }
                else
                {
                    Reconsume(TokenizerState.ScriptDataDoubleEscaped);
                }

                break;
            }

            case TokenizerState.BeforeAttributeName:
            beforeAttributeName:
            {
                if (MustWaitForInput)
                    return;

                var c = Consume();
                switch (c)
                {
                    case '\t' or '\n' or '\f' or ' ':
                        goto beforeAttributeName;
                    case '/' or '>' or Eof:
                        Reconsume(TokenizerState.AfterAttributeName);
                        goto afterAttributeName;
                    case '=':
                        ReportError("unexpected-equals-sign-before-attribute-name");
                        StartAttribute();
                        _attributeName.Append('=');
                        _state = TokenizerState.AttributeName;
                        break;
                    case '\0' or '"' or '\'' or '<':
                        StartAttribute();
                        Reconsume(TokenizerState.AttributeName);
                        break;
                    default:
                        // The attribute name state appends the character as is (lowercased): the rest of the name is read
                        // by its fast path
                        StartAttribute();
                        _attributeName.Append(ToAsciiLower((char)c));
                        _state = TokenizerState.AttributeName;
                        goto attributeName;
                }

                break;
            }

            case TokenizerState.AttributeName:
            attributeName:
            {
                if (MustWaitForInput)
                    return;

                if (AppendRun<NoRule>(_attributeName, AttributeNameStopChars))
                    return;

                var c = Consume();
                switch (c)
                {
                    case '\t' or '\n' or '\f' or ' ' or '/' or '>' or Eof:
                        Reconsume(TokenizerState.AfterAttributeName);
                        LeaveAttributeName();
                        goto afterAttributeName;
                    case '=':
                        _state = TokenizerState.BeforeAttributeValue;
                        LeaveAttributeName();
                        goto beforeAttributeValue;
                    case '\0':
                        ReportError("unexpected-null-character");
                        _attributeName.Append('\U0000FFFD');
                        break;
                    case '"' or '\'' or '<':
                        ReportError("unexpected-character-in-attribute-name");
                        _attributeName.Append((char)c);
                        break;
                    default:
                        _attributeName.AppendConsumed(ToAsciiLower((char)c), _input, _position - 1);
                        break;
                }

                break;
            }

            case TokenizerState.AfterAttributeName:
            afterAttributeName:
            {
                if (MustWaitForInput)
                    return;

                var c = Consume();
                switch (c)
                {
                    case '\t' or '\n' or '\f' or ' ':
                        goto afterAttributeName;
                    case '/':
                        _state = TokenizerState.SelfClosingStartTag;
                        goto selfClosingStartTag;
                    case '=':
                        _state = TokenizerState.BeforeAttributeValue;
                        goto beforeAttributeValue;
                    case '>':
                        _state = TokenizerState.Data;
                        EmitTag();
                        break;
                    case Eof:
                        ReportError("eof-in-tag");
                        EmitEndOfFile();
                        break;
                    default:
                        StartAttribute();
                        Reconsume(TokenizerState.AttributeName);
                        break;
                }

                break;
            }

            case TokenizerState.BeforeAttributeValue:
            beforeAttributeValue:
            {
                if (MustWaitForInput)
                    return;

                var c = Consume();
                switch (c)
                {
                    case '\t' or '\n' or '\f' or ' ':
                        goto beforeAttributeValue;
                    case '"':
                        _state = TokenizerState.AttributeValueDoubleQuoted;
                        goto attributeValueQuoted;
                    case '\'':
                        _state = TokenizerState.AttributeValueSingleQuoted;
                        goto attributeValueQuoted;
                    case '>':
                        ReportError("missing-attribute-value");
                        _state = TokenizerState.Data;
                        EmitTag();
                        break;
                    default:
                        Reconsume(TokenizerState.AttributeValueUnquoted);
                        goto attributeValueUnquoted;
                }

                break;
            }

            case TokenizerState.AttributeValueDoubleQuoted:
            case TokenizerState.AttributeValueSingleQuoted:
            attributeValueQuoted:
            {
                if (MustWaitForInput)
                    return;

                var quote = _state == TokenizerState.AttributeValueDoubleQuoted ? '"' : '\'';
                if (AppendRun<AmpersandRule>(_attributeValue, quote == '"' ? DoubleQuotedStopChars : SingleQuotedStopChars))
                    return;

                var c = Consume();
                if (c == quote)
                {
                    _state = TokenizerState.AfterAttributeValueQuoted;
                    goto afterAttributeValueQuoted;
                }
                else if (c == '&')
                {
                    _returnState = _state;
                    _state = TokenizerState.CharacterReference;
                }
                else if (c == '\0')
                {
                    ReportError("unexpected-null-character");
                    _attributeValue.Append('\U0000FFFD');
                }
                else if (c == Eof)
                {
                    ReportError("eof-in-tag");
                    EmitEndOfFile();
                }
                else
                {
                    _attributeValue.AppendConsumed((char)c, _input, _position - 1);
                }

                break;
            }

            case TokenizerState.AttributeValueUnquoted:
            attributeValueUnquoted:
            {
                if (MustWaitForInput)
                    return;

                if (AppendRun<AmpersandRule>(_attributeValue, UnquotedStopChars))
                    return;

                var c = Consume();
                switch (c)
                {
                    case '\t' or '\n' or '\f' or ' ':
                        _state = TokenizerState.BeforeAttributeName;
                        goto beforeAttributeName;
                    case '&':
                        _returnState = TokenizerState.AttributeValueUnquoted;
                        _state = TokenizerState.CharacterReference;
                        break;
                    case '>':
                        _state = TokenizerState.Data;
                        EmitTag();
                        break;
                    case '\0':
                        ReportError("unexpected-null-character");
                        _attributeValue.Append('\U0000FFFD');
                        break;
                    case '"' or '\'' or '<' or '=' or '`':
                        ReportError("unexpected-character-in-unquoted-attribute-value");
                        _attributeValue.AppendConsumed((char)c, _input, _position - 1);
                        break;
                    case Eof:
                        ReportError("eof-in-tag");
                        EmitEndOfFile();
                        break;
                    default:
                        _attributeValue.AppendConsumed((char)c, _input, _position - 1);
                        break;
                }

                break;
            }

            case TokenizerState.AfterAttributeValueQuoted:
            afterAttributeValueQuoted:
            {
                if (MustWaitForInput)
                    return;

                var c = Consume();
                switch (c)
                {
                    case '\t' or '\n' or '\f' or ' ':
                        _state = TokenizerState.BeforeAttributeName;
                        goto beforeAttributeName;
                    case '/':
                        _state = TokenizerState.SelfClosingStartTag;
                        goto selfClosingStartTag;
                    case '>':
                        _state = TokenizerState.Data;
                        EmitTag();
                        break;
                    case Eof:
                        ReportError("eof-in-tag");
                        EmitEndOfFile();
                        break;
                    default:
                        ReportError("missing-whitespace-between-attributes");
                        Reconsume(TokenizerState.BeforeAttributeName);
                        break;
                }

                break;
            }

            case TokenizerState.SelfClosingStartTag:
            selfClosingStartTag:
            {
                if (MustWaitForInput)
                    return;

                var c = Consume();
                switch (c)
                {
                    case '>':
                        _selfClosing = true;
                        _state = TokenizerState.Data;
                        EmitTag();
                        break;
                    case Eof:
                        ReportError("eof-in-tag");
                        EmitEndOfFile();
                        break;
                    default:
                        ReportError("unexpected-solidus-in-tag");
                        Reconsume(TokenizerState.BeforeAttributeName);
                        break;
                }

                break;
            }

            case TokenizerState.BogusComment:
            {
                if (AppendRun<NoRule>(_commentData, BogusCommentStopChars))
                    return;

                var c = Consume();
                switch (c)
                {
                    case '>':
                        _state = TokenizerState.Data;
                        EmitComment();
                        break;
                    case Eof:
                        EmitComment();
                        EmitEndOfFileAfterPendingToken();
                        break;
                    case '\0':
                        ReportError("unexpected-null-character");
                        _commentData.Append('\U0000FFFD');
                        break;
                    default:
                        _commentData.AppendConsumed((char)c, _input, _position - 1);
                        break;
                }

                break;
            }

            case TokenizerState.MarkupDeclarationOpen:
            {
                // The next characters can be the start of "DOCTYPE" or "[CDATA["
                if (_canSuspend && _limit - _position < "DOCTYPE".Length && !NextCharactersAre("--", ignoreCase: false))
                {
                    _needsMoreInput = true;
                    return;
                }

                if (NextCharactersAre("--", ignoreCase: false))
                {
                    _position += 2;
                    _commentData.Clear();
                    _state = TokenizerState.CommentStart;
                }
                else if (NextCharactersAre("DOCTYPE", ignoreCase: true))
                {
                    _position += 7;
                    _state = TokenizerState.Doctype;
                }
                else if (NextCharactersAre("[CDATA[", ignoreCase: false))
                {
                    _position += 7;
                    if (IsAdjustedCurrentNodeInForeignContent?.Invoke() == true)
                    {
                        _state = TokenizerState.CdataSection;
                    }
                    else
                    {
                        ReportError("cdata-in-html-content");
                        _commentData.Clear();
                        _commentData.Append("[CDATA[");
                        _state = TokenizerState.BogusComment;
                    }
                }
                else
                {
                    // Input stream errors of the next character are reported before this error, as the input stream is preprocessed first
                    if (_errorHandler is not null && _position < _limit)
                    {
                        var next = _input[_position];
                        _position++;
                        ReportInputStreamError(next);
                        _position--;
                        _streamErrorsReportedUpTo = _position + 1;
                    }

                    ReportErrorAtNextCharacter("incorrectly-opened-comment");
                    _commentData.Clear();
                    _state = TokenizerState.BogusComment;
                }

                break;
            }

            case TokenizerState.CommentStart:
            {
                var c = Consume();
                if (c == '-')
                {
                    _state = TokenizerState.CommentStartDash;
                }
                else if (c == '>')
                {
                    ReportError("abrupt-closing-of-empty-comment");
                    _state = TokenizerState.Data;
                    EmitComment();
                }
                else
                {
                    Reconsume(TokenizerState.Comment);
                }

                break;
            }

            case TokenizerState.CommentStartDash:
            {
                var c = Consume();
                switch (c)
                {
                    case '-':
                        _state = TokenizerState.CommentEnd;
                        break;
                    case '>':
                        ReportError("abrupt-closing-of-empty-comment");
                        _state = TokenizerState.Data;
                        EmitComment();
                        break;
                    case Eof:
                        ReportError("eof-in-comment");
                        EmitComment();
                        EmitEndOfFileAfterPendingToken();
                        break;
                    default:
                        _commentData.AppendConsumed('-', _input, _position - 2);
                        Reconsume(TokenizerState.Comment);
                        break;
                }

                break;
            }

            case TokenizerState.Comment:
            {
                if (AppendRun<CommentRule>(_commentData, CommentStopChars))
                    return;

                var c = Consume();
                switch (c)
                {
                    case '<':
                        _commentData.Append('<');
                        _state = TokenizerState.CommentLessThanSign;
                        break;
                    case '-':
                        _state = TokenizerState.CommentEndDash;
                        break;
                    case '\0':
                        ReportError("unexpected-null-character");
                        _commentData.Append('\U0000FFFD');
                        break;
                    case Eof:
                        ReportError("eof-in-comment");
                        EmitComment();
                        EmitEndOfFileAfterPendingToken();
                        break;
                    default:
                        _commentData.AppendConsumed((char)c, _input, _position - 1);
                        break;
                }

                break;
            }

            case TokenizerState.CommentLessThanSign:
            {
                var c = Consume();
                if (c == '!')
                {
                    _commentData.Append('!');
                    _state = TokenizerState.CommentLessThanSignBang;
                }
                else if (c == '<')
                {
                    _commentData.Append('<');
                }
                else
                {
                    Reconsume(TokenizerState.Comment);
                }

                break;
            }

            case TokenizerState.CommentLessThanSignBang:
            {
                var c = Consume();
                if (c == '-')
                {
                    _state = TokenizerState.CommentLessThanSignBangDash;
                }
                else
                {
                    Reconsume(TokenizerState.Comment);
                }

                break;
            }

            case TokenizerState.CommentLessThanSignBangDash:
            {
                var c = Consume();
                if (c == '-')
                {
                    _state = TokenizerState.CommentLessThanSignBangDashDash;
                }
                else
                {
                    Reconsume(TokenizerState.CommentEndDash);
                }

                break;
            }

            case TokenizerState.CommentLessThanSignBangDashDash:
            {
                var c = Consume();
                if (c is '>' or Eof)
                {
                    Reconsume(TokenizerState.CommentEnd);
                }
                else
                {
                    ReportError("nested-comment");
                    Reconsume(TokenizerState.CommentEnd);
                }

                break;
            }

            case TokenizerState.CommentEndDash:
            {
                var c = Consume();
                switch (c)
                {
                    case '-':
                        _state = TokenizerState.CommentEnd;
                        break;
                    case Eof:
                        ReportError("eof-in-comment");
                        EmitComment();
                        EmitEndOfFileAfterPendingToken();
                        break;
                    default:
                        _commentData.Append('-');
                        Reconsume(TokenizerState.Comment);
                        break;
                }

                break;
            }

            case TokenizerState.CommentEnd:
            {
                var c = Consume();
                switch (c)
                {
                    case '>':
                        _state = TokenizerState.Data;
                        EmitComment();
                        break;
                    case '!':
                        _state = TokenizerState.CommentEndBang;
                        break;
                    case '-':
                        _commentData.Append('-');
                        break;
                    case Eof:
                        ReportError("eof-in-comment");
                        EmitComment();
                        EmitEndOfFileAfterPendingToken();
                        break;
                    default:
                        _commentData.Append("--");
                        Reconsume(TokenizerState.Comment);
                        break;
                }

                break;
            }

            case TokenizerState.CommentEndBang:
            {
                var c = Consume();
                switch (c)
                {
                    case '-':
                        _commentData.Append("--!");
                        _state = TokenizerState.CommentEndDash;
                        break;
                    case '>':
                        ReportError("incorrectly-closed-comment");
                        _state = TokenizerState.Data;
                        EmitComment();
                        break;
                    case Eof:
                        ReportError("eof-in-comment");
                        EmitComment();
                        EmitEndOfFileAfterPendingToken();
                        break;
                    default:
                        _commentData.Append("--!");
                        Reconsume(TokenizerState.Comment);
                        break;
                }

                break;
            }

            case TokenizerState.Doctype:
            {
                var c = Consume();
                switch (c)
                {
                    case '\t' or '\n' or '\f' or ' ':
                        _state = TokenizerState.BeforeDoctypeName;
                        break;
                    case '>':
                        Reconsume(TokenizerState.BeforeDoctypeName);
                        break;
                    case Eof:
                        ReportError("eof-in-doctype");
                        CreateDoctypeToken();
                        _forceQuirks = true;
                        EmitDoctype();
                        EmitEndOfFileAfterPendingToken();
                        break;
                    default:
                        ReportError("missing-whitespace-before-doctype-name");
                        Reconsume(TokenizerState.BeforeDoctypeName);
                        break;
                }

                break;
            }

            case TokenizerState.BeforeDoctypeName:
            {
                var c = Consume();
                switch (c)
                {
                    case '\t' or '\n' or '\f' or ' ':
                        break;
                    case '\0':
                        ReportError("unexpected-null-character");
                        CreateDoctypeToken();
                        _doctypeNameMissing = false;
                        DoctypeNameBuffer.Append('\U0000FFFD');
                        _state = TokenizerState.DoctypeName;
                        break;
                    case '>':
                        ReportError("missing-doctype-name");
                        CreateDoctypeToken();
                        _forceQuirks = true;
                        _state = TokenizerState.Data;
                        EmitDoctype();
                        break;
                    case Eof:
                        ReportError("eof-in-doctype");
                        CreateDoctypeToken();
                        _forceQuirks = true;
                        EmitDoctype();
                        EmitEndOfFileAfterPendingToken();
                        break;
                    default:
                        CreateDoctypeToken();
                        _doctypeNameMissing = false;
                        DoctypeNameBuffer.Append(ToAsciiLower((char)c));
                        _state = TokenizerState.DoctypeName;
                        break;
                }

                break;
            }

            case TokenizerState.DoctypeName:
            {
                var c = Consume();
                switch (c)
                {
                    case '\t' or '\n' or '\f' or ' ':
                        _state = TokenizerState.AfterDoctypeName;
                        break;
                    case '>':
                        _state = TokenizerState.Data;
                        EmitDoctype();
                        break;
                    case '\0':
                        ReportError("unexpected-null-character");
                        DoctypeNameBuffer.Append('\U0000FFFD');
                        break;
                    case Eof:
                        ReportError("eof-in-doctype");
                        _forceQuirks = true;
                        EmitDoctype();
                        EmitEndOfFileAfterPendingToken();
                        break;
                    default:
                        DoctypeNameBuffer.Append(ToAsciiLower((char)c));
                        break;
                }

                break;
            }

            case TokenizerState.AfterDoctypeName:
            {
                var c = Consume();
                switch (c)
                {
                    case '\t' or '\n' or '\f' or ' ':
                        break;
                    case '>':
                        _state = TokenizerState.Data;
                        EmitDoctype();
                        break;
                    case Eof:
                        ReportError("eof-in-doctype");
                        _forceQuirks = true;
                        EmitDoctype();
                        EmitEndOfFileAfterPendingToken();
                        break;
                    case 'P' or 'p' or 'S' or 's' when _canSuspend && _limit - _position < "PUBLIC".Length - 1:
                        // The character can be the start of "PUBLIC" or "SYSTEM": the state consumes it again
                        _position--;
                        _needsMoreInput = true;
                        break;
                    default:
                        // The current input character is the first of the six characters
                        if (MatchesKeywordFromCurrentCharacter("PUBLIC"))
                        {
                            _position += 5;
                            _state = TokenizerState.AfterDoctypePublicKeyword;
                        }
                        else if (MatchesKeywordFromCurrentCharacter("SYSTEM"))
                        {
                            _position += 5;
                            _state = TokenizerState.AfterDoctypeSystemKeyword;
                        }
                        else
                        {
                            ReportError("invalid-character-sequence-after-doctype-name");
                            _forceQuirks = true;
                            Reconsume(TokenizerState.BogusDoctype);
                        }

                        break;
                }

                break;
            }

            case TokenizerState.AfterDoctypePublicKeyword:
                AfterDoctypeKeyword(isPublic: true);
                break;

            case TokenizerState.BeforeDoctypePublicIdentifier:
                BeforeDoctypeIdentifier(isPublic: true);
                break;

            case TokenizerState.DoctypePublicIdentifierDoubleQuoted:
                DoctypeIdentifierQuoted(isPublic: true, '"');
                break;

            case TokenizerState.DoctypePublicIdentifierSingleQuoted:
                DoctypeIdentifierQuoted(isPublic: true, '\'');
                break;

            case TokenizerState.AfterDoctypePublicIdentifier:
            {
                var c = Consume();
                switch (c)
                {
                    case '\t' or '\n' or '\f' or ' ':
                        _state = TokenizerState.BetweenDoctypePublicAndSystemIdentifiers;
                        break;
                    case '>':
                        _state = TokenizerState.Data;
                        EmitDoctype();
                        break;
                    case '"':
                        ReportError("missing-whitespace-between-doctype-public-and-system-identifiers");
                        _doctypeSystemIdMissing = false;
                        _state = TokenizerState.DoctypeSystemIdentifierDoubleQuoted;
                        break;
                    case '\'':
                        ReportError("missing-whitespace-between-doctype-public-and-system-identifiers");
                        _doctypeSystemIdMissing = false;
                        _state = TokenizerState.DoctypeSystemIdentifierSingleQuoted;
                        break;
                    case Eof:
                        ReportError("eof-in-doctype");
                        _forceQuirks = true;
                        EmitDoctype();
                        EmitEndOfFileAfterPendingToken();
                        break;
                    default:
                        ReportError("missing-quote-before-doctype-system-identifier");
                        _forceQuirks = true;
                        Reconsume(TokenizerState.BogusDoctype);
                        break;
                }

                break;
            }

            case TokenizerState.BetweenDoctypePublicAndSystemIdentifiers:
            {
                var c = Consume();
                switch (c)
                {
                    case '\t' or '\n' or '\f' or ' ':
                        break;
                    case '>':
                        _state = TokenizerState.Data;
                        EmitDoctype();
                        break;
                    case '"':
                        _doctypeSystemIdMissing = false;
                        _state = TokenizerState.DoctypeSystemIdentifierDoubleQuoted;
                        break;
                    case '\'':
                        _doctypeSystemIdMissing = false;
                        _state = TokenizerState.DoctypeSystemIdentifierSingleQuoted;
                        break;
                    case Eof:
                        ReportError("eof-in-doctype");
                        _forceQuirks = true;
                        EmitDoctype();
                        EmitEndOfFileAfterPendingToken();
                        break;
                    default:
                        ReportError("missing-quote-before-doctype-system-identifier");
                        _forceQuirks = true;
                        Reconsume(TokenizerState.BogusDoctype);
                        break;
                }

                break;
            }

            case TokenizerState.AfterDoctypeSystemKeyword:
                AfterDoctypeKeyword(isPublic: false);
                break;

            case TokenizerState.BeforeDoctypeSystemIdentifier:
                BeforeDoctypeIdentifier(isPublic: false);
                break;

            case TokenizerState.DoctypeSystemIdentifierDoubleQuoted:
                DoctypeIdentifierQuoted(isPublic: false, '"');
                break;

            case TokenizerState.DoctypeSystemIdentifierSingleQuoted:
                DoctypeIdentifierQuoted(isPublic: false, '\'');
                break;

            case TokenizerState.AfterDoctypeSystemIdentifier:
            {
                var c = Consume();
                switch (c)
                {
                    case '\t' or '\n' or '\f' or ' ':
                        break;
                    case '>':
                        _state = TokenizerState.Data;
                        EmitDoctype();
                        break;
                    case Eof:
                        ReportError("eof-in-doctype");
                        _forceQuirks = true;
                        EmitDoctype();
                        EmitEndOfFileAfterPendingToken();
                        break;
                    default:
                        ReportError("unexpected-character-after-doctype-system-identifier");
                        Reconsume(TokenizerState.BogusDoctype);
                        break;
                }

                break;
            }

            case TokenizerState.BogusDoctype:
            {
                var c = Consume();
                switch (c)
                {
                    case '>':
                        _state = TokenizerState.Data;
                        EmitDoctype();
                        break;
                    case '\0':
                        ReportError("unexpected-null-character");
                        break;
                    case Eof:
                        EmitDoctype();
                        EmitEndOfFileAfterPendingToken();
                        break;
                    default:
                        break;
                }

                break;
            }

            case TokenizerState.CdataSection:
            {
                if (AppendRun<CdataRule>(_characters, CdataStopChars))
                    return;

                var c = Consume();
                switch (c)
                {
                    case ']':
                        _state = TokenizerState.CdataSectionBracket;
                        break;
                    case Eof:
                        ReportError("eof-in-cdata");
                        EmitEndOfFile();
                        break;
                    default:
                        EmitCharacter((char)c);
                        break;
                }

                break;
            }

            case TokenizerState.CdataSectionBracket:
            {
                var c = Consume();
                if (c == ']')
                {
                    _state = TokenizerState.CdataSectionEnd;
                }
                else
                {
                    EmitCharacter(']');
                    Reconsume(TokenizerState.CdataSection);
                }

                break;
            }

            case TokenizerState.CdataSectionEnd:
            {
                var c = Consume();
                if (c == ']')
                {
                    EmitCharacter(']');
                }
                else if (c == '>')
                {
                    _state = TokenizerState.Data;
                }
                else
                {
                    EmitCharacter(']');
                    EmitCharacter(']');
                    Reconsume(TokenizerState.CdataSection);
                }

                break;
            }

            case TokenizerState.ProcessingInstructionOpen:
            {
                var c = Consume();
                if (c == Eof)
                {
                    ReportError("eof-in-processing-instruction");
                    EmitEndOfFile();
                }
                else if (char.IsAsciiLetter((char)c) || c == '_')
                {
                    Reconsume(TokenizerState.ProcessingInstructionTarget);
                }
                else
                {
                    ReportError("invalid-first-character-of-processing-instruction-target");
                    ConvertTemporaryBufferToComment();
                    Reconsume(TokenizerState.BogusComment);
                }

                break;
            }

            case TokenizerState.ProcessingInstructionTarget:
            {
                var c = Consume();
                if (c is '\t' or '\n' or '\f' or ' ' or '?' or '>')
                {
                    var target = _temporaryBuffer.ToString();
                    if (Ascii.EqualsIgnoreCase(target, "xml") || Ascii.EqualsIgnoreCase(target, "xml-stylesheet"))
                    {
                        ReportError("disallowed-processing-instruction-target");
                        ConvertTemporaryBufferToComment();
                        Reconsume(TokenizerState.BogusComment);
                    }
                    else
                    {
                        _piTarget = target;
                        PiDataBuffer.Clear();
                        Reconsume(TokenizerState.AfterProcessingInstructionTarget);
                    }
                }
                else if (c != Eof && (char.IsAsciiLetterOrDigit((char)c) || c is '-' or '_'))
                {
                    _temporaryBuffer.Append((char)c);
                }
                else if (c == Eof)
                {
                    ReportError("eof-in-processing-instruction");
                    EmitEndOfFile();
                }
                else
                {
                    ReportError("invalid-processing-instruction-target");
                    ConvertTemporaryBufferToComment();
                    Reconsume(TokenizerState.BogusComment);
                }

                break;
            }

            case TokenizerState.AfterProcessingInstructionTarget:
            {
                var c = Consume();
                if (c is not ('\t' or '\n' or '\f' or ' '))
                {
                    Reconsume(TokenizerState.ProcessingInstructionData);
                }

                break;
            }

            case TokenizerState.ProcessingInstructionData:
            {
                var c = Consume();
                switch (c)
                {
                    case '?':
                        _state = TokenizerState.ProcessingInstructionQuestionable;
                        break;
                    case '>':
                        _state = TokenizerState.Data;
                        EmitProcessingInstruction();
                        break;
                    case Eof:
                        ReportError("eof-in-processing-instruction");
                        EmitEndOfFile();
                        break;
                    case '\0':
                        // As in the comment states, U+0000 NULL is replaced with U+FFFD
                        ReportError("unexpected-null-character");
                        PiDataBuffer.Append('�');
                        break;
                    default:
                        PiDataBuffer.Append((char)c);
                        break;
                }

                break;
            }

            case TokenizerState.ProcessingInstructionQuestionable:
            {
                var c = Consume();
                switch (c)
                {
                    case '>':
                        _state = TokenizerState.Data;
                        EmitProcessingInstruction();
                        break;
                    case Eof:
                        ReportError("eof-in-processing-instruction");
                        EmitEndOfFile();
                        break;
                    default:
                        PiDataBuffer.Append('?');
                        Reconsume(TokenizerState.ProcessingInstructionData);
                        break;
                }

                break;
            }

            case TokenizerState.CharacterReference:
            {
                _temporaryBuffer.Clear();
                _temporaryBuffer.Append('&');
                var c = Consume();
                if (c != Eof && char.IsAsciiLetterOrDigit((char)c))
                {
                    Reconsume(TokenizerState.NamedCharacterReference);
                    NamedCharacterReference();
                }
                else if (c == '#')
                {
                    _temporaryBuffer.Append('#');
                    _state = TokenizerState.NumericCharacterReference;
                }
                else
                {
                    FlushCodePointsConsumedAsCharacterReference();
                    Reconsume(_returnState);
                }

                break;
            }

            case TokenizerState.NamedCharacterReference:
                NamedCharacterReference();
                break;

            case TokenizerState.AmbiguousAmpersand:
            {
                var c = Consume();
                if (c != Eof && char.IsAsciiLetterOrDigit((char)c))
                {
                    if (IsConsumedAsPartOfAnAttribute)
                    {
                        _attributeValue.AppendConsumed((char)c, _input, _position - 1);
                    }
                    else
                    {
                        EmitCharacter((char)c);
                    }
                }
                else if (c == ';')
                {
                    ReportError("unknown-named-character-reference");
                    Reconsume(_returnState);
                }
                else
                {
                    Reconsume(_returnState);
                }

                break;
            }

            case TokenizerState.NumericCharacterReference:
            {
                _characterReferenceCode = 0;
                var c = Consume();
                if (c is 'x' or 'X')
                {
                    _temporaryBuffer.Append((char)c);
                    _state = TokenizerState.HexadecimalCharacterReferenceStart;
                }
                else if (c is >= '0' and <= '9')
                {
                    Reconsume(TokenizerState.DecimalCharacterReference);
                }
                else
                {
                    ReportError("absence-of-digits-in-numeric-character-reference");
                    FlushCodePointsConsumedAsCharacterReference();
                    Reconsume(_returnState);
                }

                break;
            }

            case TokenizerState.HexadecimalCharacterReferenceStart:
            {
                var c = Consume();
                if (c != Eof && char.IsAsciiHexDigit((char)c))
                {
                    Reconsume(TokenizerState.HexadecimalCharacterReference);
                }
                else
                {
                    ReportError("absence-of-digits-in-numeric-character-reference");
                    FlushCodePointsConsumedAsCharacterReference();
                    Reconsume(_returnState);
                }

                break;
            }

            case TokenizerState.HexadecimalCharacterReference:
            {
                var c = Consume();
                if (c is >= '0' and <= '9')
                {
                    AddToCharacterReferenceCode(16, c - '0');
                }
                else if (c is >= 'A' and <= 'F')
                {
                    AddToCharacterReferenceCode(16, c - 'A' + 10);
                }
                else if (c is >= 'a' and <= 'f')
                {
                    AddToCharacterReferenceCode(16, c - 'a' + 10);
                }
                else if (c == ';')
                {
                    _state = TokenizerState.NumericCharacterReferenceEnd;
                }
                else
                {
                    ReportError("missing-semicolon-after-character-reference");
                    Reconsume(TokenizerState.NumericCharacterReferenceEnd);
                }

                break;
            }

            case TokenizerState.DecimalCharacterReference:
            {
                var c = Consume();
                if (c is >= '0' and <= '9')
                {
                    AddToCharacterReferenceCode(10, c - '0');
                }
                else if (c == ';')
                {
                    _state = TokenizerState.NumericCharacterReferenceEnd;
                }
                else
                {
                    ReportError("missing-semicolon-after-character-reference");
                    Reconsume(TokenizerState.NumericCharacterReferenceEnd);
                }

                break;
            }

            case TokenizerState.NumericCharacterReferenceEnd:
                NumericCharacterReferenceEnd();
                break;

            default:
                throw new InvalidOperationException($"Unknown tokenizer state {_state}");
        }
    }

    /// <summary>Emits EOF after the token that was just emitted (e.g. a comment emitted at the end of the input).</summary>
    private void EmitEndOfFileAfterPendingToken()
    {
        // The pending token is returned first; the end-of-file token is produced by the next call as the state
        // machine consumes EOF again in the data state.
        _state = TokenizerState.Data;
        _reconsume = false;
        _position = _limit;
    }

    private bool MatchesKeywordFromCurrentCharacter(string keyword)
    {
        // The current input character has been consumed; compare it and the following characters
        if (_reconsume || _current == Eof || _limit - _position < keyword.Length - 1 || !Ascii.EqualsIgnoreCase(stackalloc char[] { (char)_current }, keyword.AsSpan(0, 1)))
            return false;

        return Ascii.EqualsIgnoreCase(_input.AsSpan(_position, keyword.Length - 1), keyword.AsSpan(1));
    }

    private void AfterDoctypeKeyword(bool isPublic)
    {
        var c = Consume();
        switch (c)
        {
            case '\t' or '\n' or '\f' or ' ':
                _state = isPublic ? TokenizerState.BeforeDoctypePublicIdentifier : TokenizerState.BeforeDoctypeSystemIdentifier;
                break;
            case '"':
                ReportError(isPublic ? "missing-whitespace-after-doctype-public-keyword" : "missing-whitespace-after-doctype-system-keyword");
                SetDoctypeIdentifierNotMissing(isPublic);
                _state = isPublic ? TokenizerState.DoctypePublicIdentifierDoubleQuoted : TokenizerState.DoctypeSystemIdentifierDoubleQuoted;
                break;
            case '\'':
                ReportError(isPublic ? "missing-whitespace-after-doctype-public-keyword" : "missing-whitespace-after-doctype-system-keyword");
                SetDoctypeIdentifierNotMissing(isPublic);
                _state = isPublic ? TokenizerState.DoctypePublicIdentifierSingleQuoted : TokenizerState.DoctypeSystemIdentifierSingleQuoted;
                break;
            case '>':
                ReportError(isPublic ? "missing-doctype-public-identifier" : "missing-doctype-system-identifier");
                _forceQuirks = true;
                _state = TokenizerState.Data;
                EmitDoctype();
                break;
            case Eof:
                ReportError("eof-in-doctype");
                _forceQuirks = true;
                EmitDoctype();
                EmitEndOfFileAfterPendingToken();
                break;
            default:
                ReportError(isPublic ? "missing-quote-before-doctype-public-identifier" : "missing-quote-before-doctype-system-identifier");
                _forceQuirks = true;
                Reconsume(TokenizerState.BogusDoctype);
                break;
        }
    }

    private void BeforeDoctypeIdentifier(bool isPublic)
    {
        var c = Consume();
        switch (c)
        {
            case '\t' or '\n' or '\f' or ' ':
                break;
            case '"':
                SetDoctypeIdentifierNotMissing(isPublic);
                _state = isPublic ? TokenizerState.DoctypePublicIdentifierDoubleQuoted : TokenizerState.DoctypeSystemIdentifierDoubleQuoted;
                break;
            case '\'':
                SetDoctypeIdentifierNotMissing(isPublic);
                _state = isPublic ? TokenizerState.DoctypePublicIdentifierSingleQuoted : TokenizerState.DoctypeSystemIdentifierSingleQuoted;
                break;
            case '>':
                ReportError(isPublic ? "missing-doctype-public-identifier" : "missing-doctype-system-identifier");
                _forceQuirks = true;
                _state = TokenizerState.Data;
                EmitDoctype();
                break;
            case Eof:
                ReportError("eof-in-doctype");
                _forceQuirks = true;
                EmitDoctype();
                EmitEndOfFileAfterPendingToken();
                break;
            default:
                ReportError(isPublic ? "missing-quote-before-doctype-public-identifier" : "missing-quote-before-doctype-system-identifier");
                _forceQuirks = true;
                Reconsume(TokenizerState.BogusDoctype);
                break;
        }
    }

    private void SetDoctypeIdentifierNotMissing(bool isPublic)
    {
        if (isPublic)
        {
            _doctypePublicIdMissing = false;
            DoctypePublicIdBuffer.Clear();
        }
        else
        {
            _doctypeSystemIdMissing = false;
            DoctypeSystemIdBuffer.Clear();
        }
    }

    private void DoctypeIdentifierQuoted(bool isPublic, char quote)
    {
        var c = Consume();
        var identifier = isPublic ? DoctypePublicIdBuffer : DoctypeSystemIdBuffer;
        if (c == quote)
        {
            _state = isPublic ? TokenizerState.AfterDoctypePublicIdentifier : TokenizerState.AfterDoctypeSystemIdentifier;
        }
        else if (c == '\0')
        {
            ReportError("unexpected-null-character");
            identifier.Append('\U0000FFFD');
        }
        else if (c == '>')
        {
            ReportError(isPublic ? "abrupt-doctype-public-identifier" : "abrupt-doctype-system-identifier");
            _forceQuirks = true;
            _state = TokenizerState.Data;
            EmitDoctype();
        }
        else if (c == Eof)
        {
            ReportError("eof-in-doctype");
            _forceQuirks = true;
            EmitDoctype();
            EmitEndOfFileAfterPendingToken();
        }
        else
        {
            identifier.Append((char)c);
        }
    }

    private void LessThanSign(TokenizerState endTagOpenState, TokenizerState textState)
    {
        var c = Consume();
        if (c == '/')
        {
            _temporaryBuffer.Clear();
            _state = endTagOpenState;
        }
        else
        {
            EmitCharacter('<');
            Reconsume(textState);
        }
    }

    private void EndTagOpen(TokenizerState endTagNameState, TokenizerState textState)
    {
        var c = Consume();
        if (c != Eof && char.IsAsciiLetter((char)c))
        {
            CreateTagToken(isEndTag: true);
            Reconsume(endTagNameState);
        }
        else
        {
            EmitCharacter('<');
            EmitCharacter('/');
            Reconsume(textState);
        }
    }

    private void EndTagName(TokenizerState textState)
    {
        var c = Consume();
        switch (c)
        {
            case '\t' or '\n' or '\f' or ' ' when IsAppropriateEndTag():
                _state = TokenizerState.BeforeAttributeName;
                return;
            case '/' when IsAppropriateEndTag():
                _state = TokenizerState.SelfClosingStartTag;
                return;
            case '>' when IsAppropriateEndTag():
                _state = TokenizerState.Data;
                EmitTag();
                return;
        }

        if (c != Eof && char.IsAsciiLetter((char)c))
        {
            _tagName.AppendConsumed(ToAsciiLower((char)c), _input, _position - 1);
            _temporaryBuffer.Append((char)c);
            return;
        }

        EmitCharacter('<');
        EmitCharacter('/');
        EmitCharacters(_temporaryBuffer.Span);
        Reconsume(textState);
    }

    private void ConvertTemporaryBufferToComment()
    {
        _commentData.Clear();
        _commentData.Append('?');
        _commentData.Append(_temporaryBuffer.Span);
    }

    private void AddToCharacterReferenceCode(int radix, int digit)
    {
        // Saturate to avoid overflows; any value above 0x10FFFF is handled the same way
        if (_characterReferenceCode <= 0x10FFFF)
        {
            _characterReferenceCode = (_characterReferenceCode * radix) + digit;
        }
    }

    /// <summary>https://html.spec.whatwg.org/multipage/parsing.html#named-character-reference-state</summary>
    private void NamedCharacterReference()
    {
        // The current input character (an ASCII alphanumeric) is reconsumed: start matching from it
        Consume();
        var start = _position - 1;
        var node = 0;
        var matchedLength = 0;
        var matchedNode = -1;
        var firstChildren = NamedCharacterReferences.NodeFirstChild;
        var childCounts = NamedCharacterReferences.NodeChildCount;
        var characters = NamedCharacterReferences.NodeCharacter;
        for (var i = start; i - start < NamedCharacterReferences.LongestName; i++)
        {
            if (i >= _limit)
            {
                // A longer name may follow the limit
                if (_canSuspend)
                {
                    _reconsume = true;
                    _needsMoreInput = true;
                    return;
                }

                break;
            }

            var c = _input[i];
            var firstChild = firstChildren[node];
            var childIndex = c <= 0x7F ? characters.Slice(firstChild, childCounts[node]).IndexOf((byte)c) : -1;
            if (childIndex < 0)
                break;

            node = firstChild + childIndex;
            if (NamedCharacterReferences.NodeValueLength[node] > 0)
            {
                matchedNode = node;
                matchedLength = i - start + 1;
            }
        }

        if (matchedNode < 0)
        {
            // No match: nothing is consumed except the ampersand
            _position = start;
            FlushCodePointsConsumedAsCharacterReference();
            _state = TokenizerState.AmbiguousAmpersand;
            return;
        }

        var name = _input.AsSpan(start, matchedLength);
        _position = start + matchedLength;
        var lastMatchedIsSemicolon = name[^1] == ';';
        if (IsConsumedAsPartOfAnAttribute && !lastMatchedIsSemicolon && _canSuspend && _position >= _limit)
        {
            _position = start + 1;
            _reconsume = true;
            _needsMoreInput = true;
            return;
        }

        if (IsConsumedAsPartOfAnAttribute && !lastMatchedIsSemicolon && _position < _limit && (_input[_position] == '=' || char.IsAsciiLetterOrDigit(_input[_position])))
        {
            _temporaryBuffer.Append(name);
            FlushCodePointsConsumedAsCharacterReference();
            _state = _returnState;
            return;
        }

        if (!lastMatchedIsSemicolon)
        {
            ReportErrorAtNextCharacter("missing-semicolon-after-character-reference");
        }

        AppendCharacterReference(NamedCharacterReferences.Values.AsSpan(NamedCharacterReferences.NodeValueOffset[matchedNode], NamedCharacterReferences.NodeValueLength[matchedNode]));
        _state = _returnState;
    }

    /// <summary>https://html.spec.whatwg.org/multipage/parsing.html#numeric-character-reference-end-state</summary>
    private void NumericCharacterReferenceEnd()
    {
        var code = _characterReferenceCode;
        if (code == 0)
        {
            ReportErrorAtNextCharacter("null-character-reference");
            code = 0xFFFD;
        }
        else if (code > 0x10FFFF)
        {
            ReportErrorAtNextCharacter("character-reference-outside-unicode-range");
            code = 0xFFFD;
        }
        else if (code is >= 0xD800 and <= 0xDFFF)
        {
            ReportErrorAtNextCharacter("surrogate-character-reference");
            code = 0xFFFD;
        }
        else if (IsNoncharacter(code))
        {
            ReportErrorAtNextCharacter("noncharacter-character-reference");
        }
        else if (code == 0x0D || (IsControl(code) && !IsAsciiWhitespace(code)))
        {
            ReportErrorAtNextCharacter("control-character-reference");
            code = code switch
            {
                0x80 => 0x20AC,
                0x82 => 0x201A,
                0x83 => 0x0192,
                0x84 => 0x201E,
                0x85 => 0x2026,
                0x86 => 0x2020,
                0x87 => 0x2021,
                0x88 => 0x02C6,
                0x89 => 0x2030,
                0x8A => 0x0160,
                0x8B => 0x2039,
                0x8C => 0x0152,
                0x8E => 0x017D,
                0x91 => 0x2018,
                0x92 => 0x2019,
                0x93 => 0x201C,
                0x94 => 0x201D,
                0x95 => 0x2022,
                0x96 => 0x2013,
                0x97 => 0x2014,
                0x98 => 0x02DC,
                0x99 => 0x2122,
                0x9A => 0x0161,
                0x9B => 0x203A,
                0x9C => 0x0153,
                0x9E => 0x017E,
                0x9F => 0x0178,
                _ => code,
            };
        }

        _temporaryBuffer.Clear();
        _temporaryBuffer.Append(char.ConvertFromUtf32((int)code));
        FlushCodePointsConsumedAsCharacterReference();
        _state = _returnState;

        static bool IsNoncharacter(long c) => c is (>= 0xFDD0 and <= 0xFDEF) || ((c & 0xFFFE) == 0xFFFE && c <= 0x10FFFF);
        static bool IsControl(long c) => c is (>= 0 and <= 0x1F) or (>= 0x7F and <= 0x9F);
        static bool IsAsciiWhitespace(long c) => c is 0x09 or 0x0A or 0x0C or 0x0D or 0x20;
    }

    /// <summary>
    /// Fast path of the states that read a text: appends the next characters that do not need special handling. Returns
    /// <see langword="true"/> when they end at the limit: the state has no character to consume. Otherwise, the state consumes
    /// the character that follows them, instead of the next step, which would search for it again.
    /// </summary>
    /// <typeparam name="TRule">Tells the stop characters that are text in their context, so that a text that has many of them is a single run.</typeparam>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool AppendRun<TRule>(InputTextBuilder builder, FastPathStopChars stopChars)
        where TRule : struct, IStopCharacterRule
    {
        if (_reconsume)
        {
            // The character to reconsume is the first one of the run (without errors: they are reported once per character),
            // unless it is the end of the file or a normalized newline
            if (_errorHandler is not null || _position == 0 || _input[_position - 1] != _current)
                return false;

            _reconsume = false;
            _position--;
        }

        var remaining = _input.AsSpan(_position, _limit - _position);
        var index = FindStop(remaining, stopChars);
        if (index >= 0 && TRule.IsText(remaining, index, _errorHandler is not null))
        {
            index = FindStopAfterText<TRule>(remaining, index, stopChars);
        }

        if (index < 0)
        {
            index = remaining.Length;
        }

        if (index == 0)
            return false;

        builder.Append(_input, _position, index);
        _position += index;
        return index == remaining.Length;
    }

    /// <summary>Returns the index of the first stop character that is not text, after the one at <paramref name="index"/>, or -1.</summary>
    private int FindStopAfterText<TRule>(ReadOnlySpan<char> remaining, int index, FastPathStopChars stopChars)
        where TRule : struct, IStopCharacterRule
    {
        // The next stop character is often close, and starting a search costs more than reading a few characters. The search also
        // looks for the characters that produce input stream errors, so it is always used when errors are reported.
        const int MaxCharactersReadBeforeSearch = 8;
        var isStopChar = _errorHandler is null ? stopChars.IsStopChar : [];
        do
        {
            index++;
            var end = isStopChar.IsEmpty ? index : Math.Min(remaining.Length, index + MaxCharactersReadBeforeSearch);
            for (; index < end; index++)
            {
                var c = remaining[index];
                if (c < isStopChar.Length && isStopChar[c])
                    goto found;
            }

            var length = FindStop(remaining[index..], stopChars);
            if (length < 0)
                return -1;

            index += length;

        found:;
        }
        while (TRule.IsText(remaining, index, _errorHandler is not null));

        return index;
    }

    /// <summary>
    /// Returns the index of the first character that the fast path of a state cannot copy, or -1. When errors are
    /// reported, the fast paths also stop at the characters that produce input stream errors. A single search for both
    /// sets keeps the work linear: searching for the stop characters first would scan up to the next stop character,
    /// which can be the end of the input, again for each error character.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int FindStop(ReadOnlySpan<char> remaining, FastPathStopChars stopChars)
    {
        return remaining.IndexOfAny(_errorHandler is null ? stopChars.StopChars : stopChars.StopOrInputStreamErrorChars);
    }

    private sealed class FastPathStopChars
    {
        private readonly bool[] _isStopChar = new bool[128];

        public FastPathStopChars(string stopChars)
        {
            StopChars = SearchValues.Create(stopChars);
            StopOrInputStreamErrorChars = SearchValues.Create(stopChars + InputStreamErrorChars);
            foreach (var c in stopChars)
            {
                _isStopChar[c] = true;
            }
        }

        public SearchValues<char> StopChars { get; }

        public SearchValues<char> StopOrInputStreamErrorChars { get; }

        /// <summary>Whether each ASCII character is in <see cref="StopChars"/>, which has only ASCII characters.</summary>
        public ReadOnlySpan<bool> IsStopChar => _isStopChar;
    }

    private interface IStopCharacterRule
    {
        /// <summary>
        /// Whether the states that handle the stop character at <paramref name="index"/> would append it to the text without a
        /// parse error, and come back to the state of the text. It is <see langword="false"/> when the answer depends on characters
        /// after the limit: the state machine waits for them.
        /// </summary>
        static abstract bool IsText(ReadOnlySpan<char> text, int index, bool reportsErrors);
    }

    /// <summary>All the stop characters need special handling.</summary>
    private readonly struct NoRule : IStopCharacterRule
    {
        public static bool IsText(ReadOnlySpan<char> text, int index, bool reportsErrors) => false;
    }

    /// <summary>An ampersand is text when the next two characters do not start a character reference.</summary>
    private readonly struct AmpersandRule : IStopCharacterRule
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsText(ReadOnlySpan<char> text, int index, bool reportsErrors)
        {
            if (text[index] != '&' || text.Length - index <= 2)
                return false;

            var next = text[index + 1];
            if (!char.IsAsciiLetterOrDigit(next))
                return next != '#';

            // "&a;" is an unknown-named-character-reference error
            return !reportsErrors && !NamedCharacterReferences.IsNameStart(next, text[index + 2]);
        }
    }

    /// <summary>In a comment, "-" does not start the end of the comment, and "&lt;" does not start a nested comment.</summary>
    private readonly struct CommentRule : IStopCharacterRule
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsText(ReadOnlySpan<char> text, int index, bool reportsErrors)
        {
            if (text.Length - index <= 1)
                return false;

            var next = text[index + 1];
            return text[index] switch
            {
                '-' => next != '-',
                '<' => next != '!',
                _ => false,
            };
        }
    }

    /// <summary>In an escaped script, "-" does not start the end of the comment.</summary>
    private readonly struct EscapedScriptRule : IStopCharacterRule
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsText(ReadOnlySpan<char> text, int index, bool reportsErrors) => text[index] == '-' && text.Length - index > 1 && text[index + 1] != '-';
    }

    /// <summary>In a CDATA section, "]" does not start the end of the section.</summary>
    private readonly struct CdataRule : IStopCharacterRule
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsText(ReadOnlySpan<char> text, int index, bool reportsErrors) => text[index] == ']' && text.Length - index > 1 && text[index + 1] != ']';
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static char ToAsciiLower(char c) => char.IsAsciiLetterUpper(c) ? (char)(c | 0x20) : c;
}
