using System.Buffers;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Unicode;
using Meziantou.Framework.Toml.Helpers;
using Meziantou.Framework.Toml.Text;

namespace Meziantou.Framework.Toml;

/// <summary>
/// A high-performance, forward-only reader of TOML documents encoded in UTF-8.
/// </summary>
/// <remarks>
/// <para>
/// The reader validates the syntax of the document (TOML 1.1, which accepts every TOML 1.0 document) and reads it one token
/// at a time, without allocating. It does not check the rules that need the whole document, such as duplicate keys or
/// tables defined twice: TomlDocument checks them.
/// </para>
/// <para>
/// A dotted key is read as one <see cref="Utf8TomlTokenType.PropertyName"/> token per segment. A table header is read as a
/// <see cref="Utf8TomlTokenType.TableHeader"/> or <see cref="Utf8TomlTokenType.ArrayOfTablesHeader"/> token followed by the
/// segments of its key. The last segment of a key has <see cref="Utf8TomlTokenFlags.LastKeySegment"/>.
/// </para>
/// </remarks>
[StructLayout(LayoutKind.Auto)]
public ref partial struct Utf8TomlReader
{
    private static readonly SearchValues<byte> BasicStringStops = CreateStops("\"\\", allowNewLine: false);
    private static readonly SearchValues<byte> MultilineBasicStringStops = CreateStops("\"\\\r", allowNewLine: true);
    private static readonly SearchValues<byte> LiteralStringStops = CreateStops("'", allowNewLine: false);
    private static readonly SearchValues<byte> MultilineLiteralStringStops = CreateStops("'\r", allowNewLine: true);
    private static readonly SearchValues<byte> CommentStops = CreateStops("\r", allowNewLine: false);
    private static readonly SearchValues<byte> BareKeyBytes = SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789_-"u8);
    private static readonly SearchValues<byte> BareValueBytes = SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789_-+.:"u8);

    private static ReadOnlySpan<byte> ByteOrderMark => [0xEF, 0xBB, 0xBF];

    private readonly ReadOnlySpan<byte> _buffer;
    private readonly bool _isFinalBlock;
    private readonly Utf8TomlReaderOptions _options;
    private readonly int _maxDepth;
    private StateData _state;
    private TokenData _token;
    private int _consumed;
    private bool _needMoreData;

    /// <summary>
    /// Initializes a new reader over a complete UTF-8 TOML document.
    /// </summary>
    /// <param name="utf8Toml">The UTF-8 bytes of the document. A UTF-8 byte order mark at the start is skipped.</param>
    /// <param name="options">The options of the reader.</param>
    public Utf8TomlReader(ReadOnlySpan<byte> utf8Toml, Utf8TomlReaderOptions options = default)
        : this(utf8Toml, isFinalBlock: true, new Utf8TomlReaderState(options))
    {
    }

    /// <summary>
    /// Initializes a new reader over a part of a UTF-8 TOML document.
    /// </summary>
    /// <param name="utf8Toml">The UTF-8 bytes to read.</param>
    /// <param name="isFinalBlock"><see langword="true"/> when <paramref name="utf8Toml"/> holds the end of the document.</param>
    /// <param name="state">The state returned by <see cref="CurrentState"/> of the previous reader, or a new state for the first block.</param>
    public Utf8TomlReader(ReadOnlySpan<byte> utf8Toml, bool isFinalBlock, Utf8TomlReaderState state)
    {
        _buffer = utf8Toml;
        _isFinalBlock = isFinalBlock;
        _options = state.Options;
        _maxDepth = state.Options.EffectiveMaxDepth;
        _state = state._data;
        _token = default;
        _consumed = 0;
        _needMoreData = false;
    }

    /// <summary>Gets the name used in the location of errors, such as a file path.</summary>
    internal string? SourceName { get; init; }

    /// <summary>Gets a value indicating whether the whole input is known to be valid UTF-8, so its strings, keys and comments are not validated again.</summary>
    internal bool IsValidUtf8 { get; init; }

    /// <summary>Gets the options of the reader.</summary>
    public readonly Utf8TomlReaderOptions Options => _options;

    /// <summary>Gets a value indicating whether the input holds the end of the document.</summary>
    public readonly bool IsFinalBlock => _isFinalBlock;

    /// <summary>Gets the type of the last token read.</summary>
    public readonly Utf8TomlTokenType TokenType => _token.Type;

    /// <summary>Gets how the last token is written.</summary>
    public readonly Utf8TomlTokenFlags TokenFlags => _token.Flags;

    /// <summary>Gets a value indicating whether the current key segment is the last one of its key.</summary>
    public readonly bool IsLastKeySegment => (_token.Flags & Utf8TomlTokenFlags.LastKeySegment) != Utf8TomlTokenFlags.None;

    /// <summary>Gets a value indicating whether <see cref="ValueSpan"/> contains escape sequences that <see cref="GetString"/> decodes.</summary>
    public readonly bool ValueIsEscaped => (_token.Flags & Utf8TomlTokenFlags.RawValue) == Utf8TomlTokenFlags.None && _token.Type is Utf8TomlTokenType.String or Utf8TomlTokenType.PropertyName;

    /// <summary>
    /// Gets the bytes of the value of the last token: the content of a string or quoted key without its delimiters, the
    /// text of a number, a date or a boolean, or the text of a comment after its <c>#</c>.
    /// </summary>
    public readonly ReadOnlySpan<byte> ValueSpan => _buffer.Slice(_token.ValueStart, _token.ValueLength);

    /// <summary>Gets the bytes of the last token, including the delimiters of a string or a quoted key.</summary>
    public readonly ReadOnlySpan<byte> TokenSpan => _buffer.Slice(_token.Start, _token.Length);

    /// <summary>Gets the index in the input of the first byte of the last token.</summary>
    public readonly int TokenStartIndex => _token.Start;

    /// <summary>Gets the number of bytes consumed: the input up to the end of the last token.</summary>
    public readonly long BytesConsumed => _consumed;

    /// <summary>Gets the offset in the whole document of the first byte of the input, when reading in several blocks.</summary>
    public readonly long BufferOffset => _state.BufferOffset;

    /// <summary>Gets the number of arrays and inline tables that contain the current token.</summary>
    public readonly int CurrentDepth => _state.Depth;

    /// <summary>Gets the 0-based line of the position reached by the reader.</summary>
    public readonly int LineNumber => _state.LineNumber;

    /// <summary>Gets the state to continue reading the document in a new reader.</summary>
    public readonly Utf8TomlReaderState CurrentState
    {
        get
        {
            var state = new Utf8TomlReaderState(_options);
            state._data = _state;

            // The positions of the errors count UTF-16 code units, so the count of the consumed text is kept
            var consumed = _buffer[..(int)_consumed];
            var textStart = _state.BufferOffset == 0 ? Math.Min(_state.ByteOrderMarkLength, consumed.Length) : 0;
            state._data.Utf16BufferOffset += Encoding.UTF8.GetCharCount(consumed[textStart..]);
            state._data.Utf16ColumnAtBufferStart = _state.LineStart >= 0
                ? Encoding.UTF8.GetCharCount(consumed[Math.Min(_state.LineStart, consumed.Length)..])
                : _state.Utf16ColumnAtBufferStart + Encoding.UTF8.GetCharCount(consumed);
            state._data.LineStart -= _consumed;
            state._data.BufferOffset += _consumed;
            return state;
        }
    }

    // The reference is to the last token read, so its content changes with the next Read
    [UnscopedRef]
    internal readonly ref readonly TokenData Token => ref _token;

    internal readonly ReadOnlySpan<byte> Buffer => _buffer;

    /// <summary>
    /// Reads the next token.
    /// </summary>
    /// <returns><see langword="true"/> when a token was read; <see langword="false"/> at the end of the document, or when the input of a non-final block has no complete token left.</returns>
    /// <exception cref="TomlException">The document is not valid TOML.</exception>
    public bool Read()
    {
        if (_state.Phase == Phase.End)
        {
            return false;
        }

        if (_isFinalBlock)
        {
            return ReadCore();
        }

        var savedState = _state;
        var savedToken = _token;
        var savedConsumed = _consumed;
        if (ReadCore())
        {
            return true;
        }

        if (_needMoreData)
        {
            _needMoreData = false;
            _state = savedState;
            _token = savedToken;
            _consumed = savedConsumed;
        }

        return false;
    }

    /// <summary>
    /// Skips the children of the current token: the value of a key, or the content of an array or an inline table.
    /// </summary>
    /// <exception cref="InvalidOperationException">The input is not the final block. Use <see cref="TrySkip"/>.</exception>
    public void Skip()
    {
        if (!_isFinalBlock)
        {
            throw new InvalidOperationException("Skip cannot be used on a non-final block. Use TrySkip instead.");
        }

        SkipCore();
    }

    /// <summary>
    /// Skips the children of the current token, when the input contains all of them.
    /// </summary>
    /// <returns><see langword="true"/> when the children were skipped; otherwise <see langword="false"/>, and the reader is unchanged.</returns>
    public bool TrySkip()
    {
        if (_isFinalBlock)
        {
            SkipCore();
            return true;
        }

        var savedState = _state;
        var savedToken = _token;
        var savedConsumed = _consumed;
        if (SkipCore())
        {
            return true;
        }

        _state = savedState;
        _token = savedToken;
        _consumed = savedConsumed;
        return false;
    }

    private bool SkipCore()
    {
        if (_token.Type == Utf8TomlTokenType.PropertyName)
        {
            var isHeader = (_token.Flags & Utf8TomlTokenFlags.HeaderKey) != Utf8TomlTokenFlags.None;
            while (!IsLastKeySegment)
            {
                if (!Read())
                {
                    return false;
                }
            }

            if (isHeader)
            {
                return true;
            }

            if (!Read())
            {
                return false;
            }
        }

        if (_token.Type is Utf8TomlTokenType.StartArray or Utf8TomlTokenType.StartInlineTable)
        {
            var depth = _state.Depth;
            while (true)
            {
                if (!Read())
                {
                    return false;
                }

                if (_state.Depth < depth)
                {
                    return true;
                }
            }
        }

        return true;
    }

    private bool ReadCore()
    {
        var pos = _consumed;
        var buffer = _buffer;
        while (true)
        {
            switch (_state.Phase)
            {
                case Phase.Start:
                    if (_state.BufferOffset == 0)
                    {
                        if (buffer.Length < 3 && !_isFinalBlock && ByteOrderMark.StartsWith(buffer))
                        {
                            return NeedMoreData();
                        }

                        if (buffer.StartsWith(ByteOrderMark))
                        {
                            pos = 3;
                            _state.ByteOrderMarkLength = 3;
                            _state.LineStart = 3;
                        }
                    }

                    _consumed = pos;
                    _state.Phase = Phase.LineStart;
                    continue;

                case Phase.LineStart:
                LineStart:
                {
                    pos = SkipWhitespace(buffer, pos);
                    if (pos >= buffer.Length)
                    {
                        return EndOfInput(pos);
                    }

                    var b = buffer[pos];
                    switch (b)
                    {
                        case (byte)'\n':
                            pos++;
                            NewLine(pos);
                            continue;
                        case (byte)'\r':
                            if (!TryConsumeCarriageReturn(ref pos))
                            {
                                return NeedMoreData();
                            }

                            continue;
                        case (byte)'#':
                            if (!TryReadComment(ref pos, trailing: false, out var emitted))
                            {
                                return NeedMoreData();
                            }

                            if (emitted)
                            {
                                return true;
                            }

                            continue;
                        case (byte)'[':
                            if (pos + 1 >= buffer.Length && !_isFinalBlock)
                            {
                                return NeedMoreData();
                            }

                            if (pos + 1 < buffer.Length && buffer[pos + 1] == '[')
                            {
                                _state.KeyContext = KeyContext.ArrayOfTablesHeader;
                                SetToken(Utf8TomlTokenType.ArrayOfTablesHeader, pos, 2, pos, 2, Utf8TomlTokenFlags.None, data: 0);
                                pos += 2;
                            }
                            else
                            {
                                _state.KeyContext = KeyContext.TableHeader;
                                SetToken(Utf8TomlTokenType.TableHeader, pos, 1, pos, 1, Utf8TomlTokenFlags.None, data: 0);
                                pos++;
                            }

                            _state.Phase = Phase.KeySegment;
                            _consumed = pos;
                            return true;
                        default:
                            if (IsKeyStart(b))
                            {
                                _state.KeyContext = KeyContext.KeyValue;
                                _state.Phase = Phase.KeySegment;
                                return TryReadKeySegment(pos) || NeedMoreData();
                            }

                            throw CreateUnexpectedCharacterError(pos, "Expecting a key, a table header or a comment");
                    }
                }

                case Phase.LineEnd:
                {
                    pos = SkipWhitespace(buffer, pos);
                    if (pos >= buffer.Length)
                    {
                        return EndOfInput(pos);
                    }

                    var b = buffer[pos];
                    switch (b)
                    {
                        case (byte)'\n':
                            pos++;
                            NewLine(pos);
                            _state.Phase = Phase.LineStart;
                            goto LineStart;
                        case (byte)'\r':
                            if (!TryConsumeCarriageReturn(ref pos))
                            {
                                return NeedMoreData();
                            }

                            _state.Phase = Phase.LineStart;
                            goto LineStart;
                        case (byte)'#':
                            if (!TryReadComment(ref pos, trailing: true, out var emitted))
                            {
                                return NeedMoreData();
                            }

                            if (emitted)
                            {
                                return true;
                            }

                            continue;
                        default:
                            throw CreateUnexpectedCharacterError(pos, "Expecting a new line after the end of a key/value pair or a table header");
                    }
                }

                case Phase.KeySegment:
                    pos = SkipWhitespace(buffer, pos);
                    if (pos >= buffer.Length)
                    {
                        if (!_isFinalBlock)
                        {
                            return NeedMoreData();
                        }

                        throw CreateError(pos, "Expecting a key, but the end of the document was reached");
                    }

                    return TryReadKeySegment(pos) || NeedMoreData();

                case Phase.KeyAfterSegment:
                {
                    pos = SkipWhitespace(buffer, pos);
                    if (pos >= buffer.Length)
                    {
                        if (!_isFinalBlock)
                        {
                            return NeedMoreData();
                        }

                        throw CreateError(pos, _state.KeyContext == KeyContext.KeyValue ? "Expecting `=` after a key, but the end of the document was reached" : "Expecting `]` after the key of a table header, but the end of the document was reached");
                    }

                    var b = buffer[pos];
                    if (b == '.')
                    {
                        pos++;
                        _state.Phase = Phase.KeySegment;
                        goto case Phase.KeySegment;
                    }

                    if (_state.KeyContext == KeyContext.KeyValue)
                    {
                        if (b != '=')
                        {
                            throw CreateUnexpectedCharacterError(pos, "Expecting `=` after a key");
                        }

                        pos++;
                        _state.Phase = Phase.Value;
                        goto case Phase.Value;
                    }

                    if (b != ']')
                    {
                        throw CreateUnexpectedCharacterError(pos, "Expecting `]` after the key of a table header");
                    }

                    if (_state.KeyContext == KeyContext.ArrayOfTablesHeader)
                    {
                        if (pos + 1 >= buffer.Length && !_isFinalBlock)
                        {
                            return NeedMoreData();
                        }

                        if (pos + 1 >= buffer.Length || buffer[pos + 1] != ']')
                        {
                            throw CreateError(pos, "Expecting `]]` after the key of an array-of-tables header");
                        }

                        pos += 2;
                    }
                    else
                    {
                        pos++;
                    }

                    _state.Phase = Phase.LineEnd;
                    goto case Phase.LineEnd;
                }

                case Phase.Value:
                {
                    pos = SkipWhitespace(buffer, pos);
                    if (pos >= buffer.Length)
                    {
                        if (!_isFinalBlock)
                        {
                            return NeedMoreData();
                        }

                        throw CreateError(pos, "Expecting a value after `=`, but the end of the document was reached");
                    }

                    var b = buffer[pos];
                    if (b is (byte)'\n' or (byte)'\r' or (byte)'#')
                    {
                        throw CreateError(pos, "Expecting a value after `=` on the same line");
                    }

                    return TryReadValue(pos, ref _token) || NeedMoreData();
                }

                case Phase.ArrayValue:
                ArrayValue:
                {
                    if (!IsOnToken(buffer, ref pos) && !TrySkipToToken(ref pos, out var hasComment))
                    {
                        return hasComment;
                    }

                    var b = buffer[pos];
                    if (b == ']')
                    {
                        EndContainer(Utf8TomlTokenType.EndArray, pos);
                        return true;
                    }

                    if (b == ',')
                    {
                        throw CreateError(pos, "Expecting a value or `]` in the array");
                    }

                    return TryReadValue(pos, ref _token) || NeedMoreData();
                }

                case Phase.ArrayAfterValue:
                {
                    if (!IsOnToken(buffer, ref pos) && !TrySkipToToken(ref pos, out var hasComment))
                    {
                        return hasComment;
                    }

                    var b = buffer[pos];
                    if (b == ',')
                    {
                        pos++;
                        _state.Phase = Phase.ArrayValue;
                        goto ArrayValue;
                    }

                    if (b == ']')
                    {
                        EndContainer(Utf8TomlTokenType.EndArray, pos);
                        return true;
                    }

                    throw CreateUnexpectedCharacterError(pos, "Expecting `,` or `]` after a value of an array");
                }

                case Phase.InlineTableKey:
                InlineTableKey:
                {
                    if (!IsOnToken(buffer, ref pos) && !TrySkipToToken(ref pos, out var hasComment))
                    {
                        return hasComment;
                    }

                    var b = buffer[pos];
                    if (b == '}')
                    {
                        EndContainer(Utf8TomlTokenType.EndInlineTable, pos);
                        return true;
                    }

                    if (IsKeyStart(b))
                    {
                        _state.KeyContext = KeyContext.KeyValue;
                        _state.Phase = Phase.KeySegment;
                        return TryReadKeySegment(pos) || NeedMoreData();
                    }

                    throw CreateUnexpectedCharacterError(pos, "Expecting a key or `}` in the inline table");
                }

                case Phase.InlineTableAfterValue:
                {
                    if (!IsOnToken(buffer, ref pos) && !TrySkipToToken(ref pos, out var hasComment))
                    {
                        return hasComment;
                    }

                    var b = buffer[pos];
                    if (b == ',')
                    {
                        pos++;
                        _state.Phase = Phase.InlineTableKey;
                        goto InlineTableKey;
                    }

                    if (b == '}')
                    {
                        EndContainer(Utf8TomlTokenType.EndInlineTable, pos);
                        return true;
                    }

                    throw CreateUnexpectedCharacterError(pos, "Expecting `,` or `}` after a value of an inline table");
                }

                default:
                    return false;
            }
        }
    }

    private bool NeedMoreData()
    {
        Debug.Assert(!_isFinalBlock);
        _needMoreData = true;
        return false;
    }

    private bool EndOfInput(int pos)
    {
        if (!_isFinalBlock)
        {
            return NeedMoreData();
        }

        _consumed = pos;
        _state.Phase = Phase.End;
        _token = default;
        _token.Start = pos;
        _token.ValueStart = pos;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int SkipWhitespace(ReadOnlySpan<byte> buffer, int pos)
    {
        while ((uint)pos < (uint)buffer.Length && buffer[pos] is (byte)' ' or (byte)'\t')
        {
            pos++;
        }

        return pos;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void NewLine(int lineStart)
    {
        _state.LineNumber++;
        _state.LineStart = lineStart;
    }

    // pos is on a \r: a new line is \r\n, and a lone \r is not allowed
    private bool TryConsumeCarriageReturn(ref int pos)
    {
        if (pos + 1 >= _buffer.Length)
        {
            if (!_isFinalBlock)
            {
                return false;
            }

            throw CreateError(pos, "Invalid \\r not followed by \\n");
        }

        if (_buffer[pos + 1] != '\n')
        {
            throw CreateError(pos, "Invalid \\r not followed by \\n");
        }

        pos += 2;
        NewLine(pos);
        return true;
    }

    // In an array or an inline table, most values, keys, commas and closing brackets follow the previous token, or a single space: there
    // is no other whitespace, new line or comment to skip. It can skip the space and return false.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsOnToken(ReadOnlySpan<byte> buffer, ref int pos)
    {
        if ((uint)pos < (uint)buffer.Length && buffer[pos] == ' ')
        {
            pos++;
        }

        return (uint)pos < (uint)buffer.Length && buffer[pos] is > (byte)'#' or (byte)'"';
    }

    // Moves to the next token of an array or an inline table. When there is none, returns false, and Read returns hasComment: a comment
    // was read, or more data is needed.
    private bool TrySkipToToken(ref int pos, out bool hasComment)
    {
        if (!TrySkipWhitespaceCommentsAndNewLines(ref pos, out hasComment))
        {
            NeedMoreData();
            hasComment = false;
            return false;
        }

        if (hasComment)
        {
            return false;
        }

        if (pos < _buffer.Length)
        {
            return true;
        }

        if (!_isFinalBlock)
        {
            NeedMoreData();
            return false;
        }

        throw CreateError(pos, _state.Phase is Phase.ArrayValue or Phase.ArrayAfterValue ? "Expecting `]` to close the array, but the end of the document was reached" : "Expecting `}` to close the inline table, but the end of the document was reached");
    }

    private bool TrySkipWhitespaceCommentsAndNewLines(ref int pos, out bool emitted)
    {
        emitted = false;
        var buffer = _buffer;
        while (true)
        {
            pos = SkipWhitespace(buffer, pos);
            if (pos >= buffer.Length)
            {
                return true;
            }

            switch (buffer[pos])
            {
                case (byte)'\n':
                    pos++;
                    NewLine(pos);
                    continue;
                case (byte)'\r':
                    if (!TryConsumeCarriageReturn(ref pos))
                    {
                        return false;
                    }

                    continue;
                case (byte)'#':
                    if (!TryReadComment(ref pos, trailing: false, out emitted))
                    {
                        return false;
                    }

                    if (emitted)
                    {
                        return true;
                    }

                    continue;
                default:
                    return true;
            }
        }
    }

    private bool TryReadComment(ref int pos, bool trailing, out bool emitted)
    {
        emitted = false;
        var buffer = _buffer;
        var contentStart = pos + 1;
        var index = buffer[contentStart..].IndexOfAny(CommentStops);
        int end;
        if (index < 0)
        {
            if (!_isFinalBlock)
            {
                return false;
            }

            end = buffer.Length;
        }
        else
        {
            end = contentStart + index;
            var stop = buffer[end];
            if (stop == '\r')
            {
                if (end + 1 >= buffer.Length && !_isFinalBlock)
                {
                    return false;
                }

                if (end + 1 >= buffer.Length || buffer[end + 1] != '\n')
                {
                    throw CreateError(end, "Invalid \\r not followed by \\n");
                }
            }
            else if (stop != '\n')
            {
                throw CreateError(end, $"Invalid control character U+{stop:X4} in a comment");
            }
        }

        var content = buffer[contentStart..end];
        ValidateUtf8(content, contentStart, "comment");
        if (_options.CommentHandling == TomlCommentHandling.Allow)
        {
            SetToken(Utf8TomlTokenType.Comment, pos, end - pos, contentStart, end - contentStart, Utf8TomlTokenFlags.RawValue | (trailing ? Utf8TomlTokenFlags.TrailingComment : Utf8TomlTokenFlags.None), data: 0);
            _consumed = end;
            emitted = true;
        }

        pos = end;
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsKeyStart(byte b) => b is (byte)'"' or (byte)'\'' || IsBareKeyByte(b);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsBareKeyByte(byte b) => (uint)((b | 0x20) - 'a') <= 'z' - 'a' || (uint)(b - '0') <= 9 || b is (byte)'_' or (byte)'-';

    private bool TryReadKeySegment(int pos)
    {
        var buffer = _buffer;
        var b = buffer[pos];
        int end;
        int valueStart;
        int valueEnd;
        Utf8TomlTokenFlags flags;
        if (b == '"')
        {
            if (!TryScanBasicString(pos, out end, out var hasEscape))
            {
                return false;
            }

            valueStart = pos + 1;
            valueEnd = end - 1;
            flags = Utf8TomlTokenFlags.Basic | (hasEscape ? Utf8TomlTokenFlags.None : Utf8TomlTokenFlags.RawValue);
        }
        else if (b == '\'')
        {
            if (!TryScanLiteralString(pos, out end))
            {
                return false;
            }

            valueStart = pos + 1;
            valueEnd = end - 1;
            flags = Utf8TomlTokenFlags.Literal | Utf8TomlTokenFlags.RawValue;
        }
        else if (IsBareKeyByte(b))
        {
            var index = IndexOfAnyExceptBare(buffer[pos..], BareKeyBytes, isValue: false);
            if (index < 0)
            {
                if (!_isFinalBlock)
                {
                    return false;
                }

                end = buffer.Length;
            }
            else
            {
                end = pos + index;
            }

            valueStart = pos;
            valueEnd = end;
            flags = Utf8TomlTokenFlags.RawValue;
        }
        else
        {
            throw CreateUnexpectedCharacterError(pos, "Expecting a key");
        }

        // The flag of the last segment needs the next character
        var next = SkipWhitespace(buffer, end);
        if (next >= buffer.Length && !_isFinalBlock)
        {
            return false;
        }

        if (next >= buffer.Length || buffer[next] != '.')
        {
            flags |= Utf8TomlTokenFlags.LastKeySegment;
        }

        if (_state.KeyContext != KeyContext.KeyValue)
        {
            flags |= Utf8TomlTokenFlags.HeaderKey;
        }

        SetToken(Utf8TomlTokenType.PropertyName, pos, end - pos, valueStart, valueEnd - valueStart, flags, data: 0);
        _state.Phase = Phase.KeyAfterSegment;
        _consumed = end;
        return true;
    }

    private bool TryReadValue(int pos, ref TokenData token)
    {
        var buffer = _buffer;
        var b = buffer[pos];
        switch (b)
        {
            case (byte)'"':
            case (byte)'\'':
            {
                if (pos + 2 >= buffer.Length && !_isFinalBlock)
                {
                    return false;
                }

                var isMultiline = pos + 2 < buffer.Length && buffer[pos + 1] == b && buffer[pos + 2] == b;
                int end;
                int valueStart;
                int valueEnd;
                Utf8TomlTokenFlags flags;
                if (b == '"')
                {
                    if (isMultiline)
                    {
                        if (!TryScanMultilineString(pos, isBasic: true, out end, out valueStart, out valueEnd, out var hasEscape))
                        {
                            return false;
                        }

                        flags = Utf8TomlTokenFlags.Basic | Utf8TomlTokenFlags.Multiline | (hasEscape ? Utf8TomlTokenFlags.None : Utf8TomlTokenFlags.RawValue);
                    }
                    else
                    {
                        if (!TryScanBasicString(pos, out end, out var hasEscape))
                        {
                            return false;
                        }

                        valueStart = pos + 1;
                        valueEnd = end - 1;
                        flags = Utf8TomlTokenFlags.Basic | (hasEscape ? Utf8TomlTokenFlags.None : Utf8TomlTokenFlags.RawValue);
                    }
                }
                else if (isMultiline)
                {
                    if (!TryScanMultilineString(pos, isBasic: false, out end, out valueStart, out valueEnd, out _))
                    {
                        return false;
                    }

                    flags = Utf8TomlTokenFlags.Literal | Utf8TomlTokenFlags.Multiline | Utf8TomlTokenFlags.RawValue;
                }
                else
                {
                    if (!TryScanLiteralString(pos, out end))
                    {
                        return false;
                    }

                    valueStart = pos + 1;
                    valueEnd = end - 1;
                    flags = Utf8TomlTokenFlags.Literal | Utf8TomlTokenFlags.RawValue;
                }

                if ((flags & Utf8TomlTokenFlags.Multiline) != Utf8TomlTokenFlags.None)
                {
                    CountLines(pos, end);
                }

                token.Set(Utf8TomlTokenType.String, pos, end - pos, valueStart, valueEnd - valueStart, flags, data: 0);
                _consumed = end;
                _state.Phase = GetPhaseAfterValue();
                return true;
            }

            case (byte)'[':
                StartContainer(Utf8TomlTokenType.StartArray, ContainerKind.Array, pos);
                return true;

            case (byte)'{':
                StartContainer(Utf8TomlTokenType.StartInlineTable, ContainerKind.InlineTable, pos);
                return true;

            default:
                return TryReadBareValue(pos, ref token);
        }
    }

    /// <summary>
    /// Reads the scalar that follows the last segment of a key of a key/value pair, as <see cref="Read"/> does, but sets
    /// <paramref name="token"/> instead of the current token: TomlDocument reads most of its values with it.
    /// </summary>
    /// <returns><see langword="false"/>, without reading anything, for an array, an inline table or a missing value: <see cref="Read"/> reads them.</returns>
    internal bool TryReadScalarOfKey(ref TokenData token)
    {
        Debug.Assert(_isFinalBlock && _state.Phase == Phase.KeyAfterSegment && _state.KeyContext == KeyContext.KeyValue);
        var buffer = _buffer;
        var pos = SkipWhitespace(buffer, _consumed);
        if ((uint)pos >= (uint)buffer.Length || buffer[pos] != '=')
        {
            return false;
        }

        pos = SkipWhitespace(buffer, pos + 1);
        if ((uint)pos >= (uint)buffer.Length)
        {
            return false;
        }

        var b = buffer[pos];
        if (b == '"')
        {
            // A string on a single line without escape sequences. The quotes of a multi-line string are two empty strings here.
            var start = pos + 1;
            var length = buffer[start..].IndexOfAny(BasicStringStops);
            if (length >= 0 && buffer[start + length] == '"' && IsValidUtf8 && (length > 0 || start + 1 >= buffer.Length || buffer[start + 1] != '"'))
            {
                token.Set(Utf8TomlTokenType.String, pos, length + 2, start, length, Utf8TomlTokenFlags.Basic | Utf8TomlTokenFlags.RawValue, data: 0);
                _consumed = start + length + 1;
                _state.Phase = GetPhaseAfterValue();
                return true;
            }
        }
        else if (b is (byte)'[' or (byte)'{' or (byte)'\n' or (byte)'\r' or (byte)'#')
        {
            return false;
        }

        TryReadValue(pos, ref token);
        return true;
    }

    /// <summary>
    /// Reads the next token of the innermost container, which is an array, as <see cref="Read"/> does, but does not set the current
    /// token, and does not read the scalars. The reader has the end of the document, and skips the comments.
    /// </summary>
    /// <param name="start">The index of the first byte of the token.</param>
    /// <returns><see cref="Utf8TomlTokenType.None"/> for a scalar, or an invalid value, that <see cref="ReadScalarOfArray"/> must read.</returns>
    internal Utf8TomlTokenType ReadArrayToken(out int start)
    {
        Debug.Assert(_isFinalBlock && _options.CommentHandling == TomlCommentHandling.Skip && _state.Phase is Phase.ArrayValue or Phase.ArrayAfterValue);
        var buffer = _buffer;
        var pos = _consumed;
        if (!IsOnToken(buffer, ref pos))
        {
            TrySkipToToken(ref pos, out _);
        }

        var b = buffer[pos];
        if (_state.Phase == Phase.ArrayAfterValue && b != ']')
        {
            if (b != ',')
            {
                throw CreateUnexpectedCharacterError(pos, "Expecting `,` or `]` after a value of an array");
            }

            pos++;
            _state.Phase = Phase.ArrayValue;
            if (!IsOnToken(buffer, ref pos))
            {
                TrySkipToToken(ref pos, out _);
            }

            b = buffer[pos];
        }

        start = pos;
        switch (b)
        {
            case (byte)']':
                PopContainer(pos);
                return Utf8TomlTokenType.EndArray;
            case (byte)'[':
                PushContainer(ContainerKind.Array, pos);
                return Utf8TomlTokenType.StartArray;
            case (byte)'{':
                PushContainer(ContainerKind.InlineTable, pos);
                return Utf8TomlTokenType.StartInlineTable;
            case (byte)',':
                throw CreateError(pos, "Expecting a value or `]` in the array");
            default:
                return Utf8TomlTokenType.None;
        }
    }

    /// <summary>Reads the scalar that <see cref="ReadArrayToken"/> found. It sets <paramref name="token"/> instead of the current token.</summary>
    internal void ReadScalarOfArray(int start, ref TokenData token) => TryReadValue(start, ref token);

    private void CountLines(int start, int end)
    {
        var span = _buffer[start..end];
        var count = span.Count((byte)'\n');
        if (count > 0)
        {
            _state.LineNumber += count;
            _state.LineStart = start + span.LastIndexOf((byte)'\n') + 1;
        }
    }

    private void StartContainer(Utf8TomlTokenType tokenType, ContainerKind kind, int pos)
    {
        PushContainer(kind, pos);
        SetToken(tokenType, pos, 1, pos, 1, Utf8TomlTokenFlags.None, data: 0);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void PushContainer(ContainerKind kind, int pos)
    {
        // The root table is one level
        if (_state.Depth + 2 > _maxDepth)
        {
            throw CreateError(pos, TomlDepthHelper.GetMaxDepthExceededMessage(_maxDepth));
        }

        _state.Push(kind);
        _consumed = pos + 1;
        _state.Phase = kind == ContainerKind.Array ? Phase.ArrayValue : Phase.InlineTableKey;
    }

    private void EndContainer(Utf8TomlTokenType tokenType, int pos)
    {
        PopContainer(pos);
        SetToken(tokenType, pos, 1, pos, 1, Utf8TomlTokenFlags.None, data: 0);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void PopContainer(int pos)
    {
        _state.Pop();
        _consumed = pos + 1;
        _state.Phase = GetPhaseAfterValue();
    }

    private readonly Phase GetPhaseAfterValue()
    {
        if (_state.Depth == 0)
        {
            return Phase.LineEnd;
        }

        return _state.Peek() == ContainerKind.Array ? Phase.ArrayAfterValue : Phase.InlineTableAfterValue;
    }

    private bool TryReadBareValue(int pos, ref TokenData token)
    {
        var buffer = _buffer;
        var first = buffer[pos];
        if (!BareValueBytes.Contains(first))
        {
            throw CreateUnexpectedCharacterError(pos, "Expecting a value");
        }

        var isDateTime = TomlDateTimeParser.LooksLikeDateTime(buffer[pos..]);
        return (isDateTime ? TryReadUsualDateTime(pos, ref token) : TryReadShortValue(pos, first, ref token)) || TryReadOtherBareValue(pos, first, isDateTime, ref token);
    }

    // Reads the values that are not usual, and reports the errors
    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool TryReadOtherBareValue(int pos, byte first, bool isDateTime, ref TokenData token)
    {
        var buffer = _buffer;
        if (!TryGetBareRunEnd(pos, out var end))
        {
            return false;
        }

        // A date and a time separated by a space: 1979-05-27 07:32:00
        if (end - pos == 10 && end < buffer.Length && buffer[end] == ' ' && TomlDateTimeParser.IsFullDate(buffer.Slice(pos, 10)))
        {
            if (end + 1 >= buffer.Length && !_isFinalBlock)
            {
                return false;
            }

            if (end + 1 < buffer.Length && char.IsAsciiDigit((char)buffer[end + 1]))
            {
                if (!TryGetBareRunEnd(end + 1, out end))
                {
                    return false;
                }
            }
        }

        if (end < buffer.Length)
        {
            var next = buffer[end];
            if (!IsValueDelimiter(next))
            {
                throw CreateUnexpectedCharacterError(end, "Expecting the end of the value");
            }
        }

        var text = buffer[pos..end];
        Utf8TomlTokenType type;
        Utf8TomlTokenFlags flags;
        long data;
        if (isDateTime)
        {
            if (!TomlDateTimeParser.TryParse(text, out var dateTime, out var error))
            {
                throw CreateError(pos, error);
            }

            type = dateTime.Kind switch
            {
                TomlDateTimeKind.OffsetDateTimeByZ or TomlDateTimeKind.OffsetDateTimeByNumber => Utf8TomlTokenType.OffsetDateTime,
                TomlDateTimeKind.LocalDateTime => Utf8TomlTokenType.LocalDateTime,
                TomlDateTimeKind.LocalDate => Utf8TomlTokenType.LocalDate,
                _ => Utf8TomlTokenType.LocalTime,
            };
            flags = dateTime.Kind == TomlDateTimeKind.OffsetDateTimeByZ ? Utf8TomlTokenFlags.UtcOffset : Utf8TomlTokenFlags.None;

            // The date and the time as they are written. TryGetTomlDateTime finds the offset and the precision in the text.
            data = dateTime.DateTime.Ticks;
        }
        else if (first is >= (byte)'0' and <= (byte)'9')
        {
            if (!TomlNumberParser.TryParse(text, out type, out flags, out data, out var error))
            {
                throw CreateError(pos, error);
            }
        }
        else if (text.SequenceEqual("true"u8))
        {
            (type, flags, data) = (Utf8TomlTokenType.Boolean, Utf8TomlTokenFlags.None, 1);
        }
        else if (text.SequenceEqual("false"u8))
        {
            (type, flags, data) = (Utf8TomlTokenType.Boolean, Utf8TomlTokenFlags.None, 0);
        }
        else if (TryGetSpecialFloat(text, out var special))
        {
            (type, flags, data) = (Utf8TomlTokenType.Float, Utf8TomlTokenFlags.SpecialFloat, BitConverter.DoubleToInt64Bits(special));
        }
        else if (first is (byte)'+' or (byte)'-' && text.Length > 1 && TomlDateTimeParser.LooksLikeDateTime(text[1..]))
        {
            throw CreateError(pos, $"Invalid prefix `{(char)first}` for the following offset/local date/time `{TomlErrorText.ToPrintable(text[1..])}`");
        }
        else
        {
            if (!TomlNumberParser.TryParse(text, out type, out flags, out data, out var error))
            {
                throw CreateError(pos, error);
            }
        }

        token.Set(type, pos, end - pos, pos, end - pos, flags, data);
        _consumed = end;
        _state.Phase = GetPhaseAfterValue();
        return true;
    }

    // Reads the usual dates and times in one pass. Returns false, without reading anything, for the other ones and the invalid ones,
    // and when the byte after the value is not in the buffer.
    private bool TryReadUsualDateTime(int pos, ref TokenData token)
    {
        var buffer = _buffer;
        if (!TomlDateTimeParser.TryParseUsual(buffer[pos..], out var length, out var ticks, out var type, out var flags))
        {
            return false;
        }

        var end = pos + length;
        if (end >= buffer.Length || !IsValueDelimiter(buffer[end]))
        {
            return false;
        }

        token.Set(type, pos, length, pos, length, flags, ticks);
        _consumed = end;
        _state.Phase = GetPhaseAfterValue();
        return true;
    }

    // Reads the usual values in one pass: a boolean, or a decimal number of up to 15 digits without an underscore or an exponent.
    // Returns false, without reading anything, for the other values and the invalid ones, and when the byte after the value is not in
    // the buffer.
    private bool TryReadShortValue(int pos, byte first, ref TokenData token)
    {
        var buffer = _buffer;
        Utf8TomlTokenType type;
        long data;
        int end;
        if (first is (byte)'t' or (byte)'f')
        {
            var isTrue = first == 't';
            if (!buffer[pos..].StartsWith(isTrue ? "true"u8 : "false"u8))
            {
                return false;
            }

            end = pos + (isTrue ? 4 : 5);
            type = Utf8TomlTokenType.Boolean;
            data = isTrue ? 1 : 0;
        }
        else
        {
            var start = first is (byte)'+' or (byte)'-' ? pos + 1 : pos;
            long digits = 0;
            end = ReadDigits(buffer, start, ref digits);
            var digitCount = end - start;
            if (digitCount is 0 or > TomlNumberParser.MaxExactDigits || (digitCount > 1 && buffer[start] == '0'))
            {
                return false;
            }

            if (end < buffer.Length && buffer[end] == '.')
            {
                var fractionStart = end + 1;
                end = ReadDigits(buffer, fractionStart, ref digits);
                var fractionDigits = end - fractionStart;
                if (fractionDigits == 0 || digitCount + fractionDigits > TomlNumberParser.MaxExactDigits)
                {
                    return false;
                }

                type = Utf8TomlTokenType.Float;
                data = BitConverter.DoubleToInt64Bits(TomlNumberParser.CreateExactDouble(digits, fractionDigits, first == '-'));
            }
            else
            {
                type = Utf8TomlTokenType.Integer;
                data = first == '-' ? -digits : digits;
            }
        }

        if (end >= buffer.Length || !IsValueDelimiter(buffer[end]))
        {
            return false;
        }

        token.Set(type, pos, end - pos, pos, end - pos, Utf8TomlTokenFlags.None, data);
        _consumed = end;
        _state.Phase = GetPhaseAfterValue();
        return true;
    }

    // Stops after one digit more than the exact ones: the caller rejects the number, without reading the rest of a very long one
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int ReadDigits(ReadOnlySpan<byte> buffer, int pos, ref long value)
    {
        buffer = buffer[..Math.Min(buffer.Length, pos + TomlNumberParser.MaxExactDigits + 1)];
        while ((uint)pos < (uint)buffer.Length)
        {
            var digit = (uint)(buffer[pos] - '0');
            if (digit > 9)
            {
                break;
            }

            value = unchecked((value * 10) + digit);
            pos++;
        }

        return pos;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsValueDelimiter(byte b) => b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)',' or (byte)']' or (byte)'}' or (byte)'#';

    private readonly bool TryGetBareRunEnd(int pos, out int end)
    {
        var index = IndexOfAnyExceptBare(_buffer[pos..], BareValueBytes, isValue: true);
        if (index < 0)
        {
            end = _buffer.Length;
            return _isFinalBlock;
        }

        end = pos + index;
        return true;
    }

    // For each byte: 1 when it can be in a bare key, plus 2 when it can be in a value without quotes
    private static ReadOnlySpan<byte> BareClasses =>
    [
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2, 0, 3, 2, 0,
        3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 2, 0, 0, 0, 0, 0,
        0, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3,
        3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 0, 0, 0, 0, 3,
        0, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3,
        3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
    ];

    // Keys and values are usually short: a loop finds the end of a short one faster than a vectorized search, which takes over
    // after 16 bytes. Returns -1 when every byte matches, like IndexOfAnyExcept.
    private static int IndexOfAnyExceptBare(ReadOnlySpan<byte> span, SearchValues<byte> values, bool isValue)
    {
        var length = Math.Min(span.Length, 16);
        for (var i = 0; i < length; i++)
        {
            var b = span[i];
            if ((BareClasses[b] & (isValue ? 2 : 1)) == 0)
            {
                return i;
            }
        }

        if (length == span.Length)
        {
            return -1;
        }

        var index = span[length..].IndexOfAnyExcept(values);
        return index < 0 ? -1 : length + index;
    }

    private static bool TryGetSpecialFloat(ReadOnlySpan<byte> text, out double value)
    {
        var sign = 1.0;
        if (text.Length == 4)
        {
            if (text[0] == '-')
            {
                sign = -1.0;
            }
            else if (text[0] != '+')
            {
                value = 0;
                return false;
            }

            text = text[1..];
        }

        if (text.SequenceEqual("inf"u8))
        {
            value = sign * double.PositiveInfinity;
            return true;
        }

        if (text.SequenceEqual("nan"u8))
        {
            // The sign of a NaN is kept, as some writers print it
            value = sign < 0 ? -double.NaN : double.NaN;
            return true;
        }

        value = 0;
        return false;
    }

    // pos is on the opening quote. end is after the closing quote.
    private bool TryScanBasicString(int pos, out int end, out bool hasEscape)
    {
        var buffer = _buffer;
        hasEscape = false;
        var i = pos + 1;
        while (true)
        {
            var index = buffer[i..].IndexOfAny(BasicStringStops);
            if (index < 0)
            {
                if (!_isFinalBlock)
                {
                    end = 0;
                    return false;
                }

                throw CreateError(pos, "Unterminated string: expecting `\"` to close it, but the end of the document was reached");
            }

            i += index;
            var b = buffer[i];
            if (b == '"')
            {
                ValidateUtf8(buffer[(pos + 1)..i], pos + 1, "string");
                end = i + 1;
                return true;
            }

            if (b == '\\')
            {
                hasEscape = true;
                if (!TryValidateEscape(ref i, allowLineEndingBackslash: false))
                {
                    end = 0;
                    return false;
                }

                continue;
            }

            if (b is (byte)'\n' or (byte)'\r')
            {
                throw CreateError(pos, "Unterminated string: a single-line string cannot contain a new line");
            }

            throw CreateError(i, $"Invalid control character U+{b:X4} in a string");
        }
    }

    private bool TryScanLiteralString(int pos, out int end)
    {
        var buffer = _buffer;
        var i = pos + 1;
        var index = buffer[i..].IndexOfAny(LiteralStringStops);
        if (index < 0)
        {
            if (!_isFinalBlock)
            {
                end = 0;
                return false;
            }

            throw CreateError(pos, "Unterminated literal string: expecting `'` to close it, but the end of the document was reached");
        }

        i += index;
        var b = buffer[i];
        if (b == '\'')
        {
            ValidateUtf8(buffer[(pos + 1)..i], pos + 1, "string");
            end = i + 1;
            return true;
        }

        if (b is (byte)'\n' or (byte)'\r')
        {
            throw CreateError(pos, "Unterminated literal string: a single-line string cannot contain a new line");
        }

        throw CreateError(i, $"Invalid control character U+{b:X4} in a string");
    }

    private bool TryScanMultilineString(int pos, bool isBasic, out int end, out int valueStart, out int valueEnd, out bool hasEscape)
    {
        var buffer = _buffer;
        var quote = isBasic ? (byte)'"' : (byte)'\'';
        var stops = isBasic ? MultilineBasicStringStops : MultilineLiteralStringStops;
        hasEscape = false;
        end = 0;
        valueEnd = 0;

        // A new line right after the opening delimiter is not part of the value
        valueStart = pos + 3;
        if (valueStart >= buffer.Length && !_isFinalBlock)
        {
            return false;
        }

        if (valueStart < buffer.Length)
        {
            if (buffer[valueStart] == '\n')
            {
                valueStart++;
            }
            else if (buffer[valueStart] == '\r')
            {
                if (valueStart + 1 >= buffer.Length && !_isFinalBlock)
                {
                    return false;
                }

                if (valueStart + 1 >= buffer.Length || buffer[valueStart + 1] != '\n')
                {
                    throw CreateError(valueStart, "Invalid \\r not followed by \\n");
                }

                valueStart += 2;
            }
        }

        var i = valueStart;
        while (true)
        {
            var index = buffer[i..].IndexOfAny(stops);
            if (index < 0)
            {
                if (!_isFinalBlock)
                {
                    return false;
                }

                throw CreateError(pos, isBasic ? "Unterminated multi-line string: expecting `\"\"\"` to close it, but the end of the document was reached" : "Unterminated multi-line literal string: expecting `'''` to close it, but the end of the document was reached");
            }

            i += index;
            var b = buffer[i];
            if (b == quote)
            {
                var runLength = buffer[i..].IndexOfAnyExcept(quote);
                if (runLength < 0)
                {
                    if (!_isFinalBlock)
                    {
                        return false;
                    }

                    runLength = buffer.Length - i;
                }

                if (runLength < 3)
                {
                    i += runLength;
                    continue;
                }

                if (runLength > 5)
                {
                    throw CreateError(i, "Invalid multi-line string: it cannot contain three quotes in a row");
                }

                // Up to two quotes before the closing delimiter are part of the value
                valueEnd = i + runLength - 3;
                end = i + runLength;
                ValidateUtf8(buffer[valueStart..valueEnd], valueStart, "string");
                return true;
            }

            if (b == '\\')
            {
                hasEscape = true;
                if (!TryValidateEscape(ref i, allowLineEndingBackslash: true))
                {
                    return false;
                }

                continue;
            }

            if (b == '\r')
            {
                if (i + 1 >= buffer.Length && !_isFinalBlock)
                {
                    return false;
                }

                if (i + 1 >= buffer.Length || buffer[i + 1] != '\n')
                {
                    throw CreateError(i, "Invalid \\r not followed by \\n");
                }

                i += 2;
                continue;
            }

            throw CreateError(i, $"Invalid control character U+{b:X4} in a string");
        }
    }

    // i is on the backslash, and is moved after the escape sequence
    private bool TryValidateEscape(ref int i, bool allowLineEndingBackslash)
    {
        var buffer = _buffer;
        var start = i;
        if (i + 1 >= buffer.Length)
        {
            if (!_isFinalBlock)
            {
                return false;
            }

            throw CreateError(start, "Invalid escape sequence at the end of the document");
        }

        var escape = buffer[i + 1];
        switch (escape)
        {
            case (byte)'b':
            case (byte)'t':
            case (byte)'n':
            case (byte)'f':
            case (byte)'r':
            case (byte)'e':
            case (byte)'"':
            case (byte)'\\':
                i += 2;
                return true;
            case (byte)'x':
                return TryValidateHexEscape(ref i, 2);
            case (byte)'u':
                return TryValidateHexEscape(ref i, 4);
            case (byte)'U':
                return TryValidateHexEscape(ref i, 8);
            case (byte)' ':
            case (byte)'\t':
            case (byte)'\r':
            case (byte)'\n':
                if (allowLineEndingBackslash)
                {
                    // A line ending backslash skips the whitespace and the new lines that follow it
                    var p = SkipWhitespace(buffer, i + 1);
                    if (p >= buffer.Length)
                    {
                        if (!_isFinalBlock)
                        {
                            return false;
                        }

                        throw CreateError(start, "Invalid escape `\\`. It must skip at least one line.");
                    }

                    if (buffer[p] is not ((byte)'\n' or (byte)'\r'))
                    {
                        throw CreateError(start, "Invalid escape `\\`. It must skip at least one line.");
                    }

                    while (p < buffer.Length)
                    {
                        var c = buffer[p];
                        if (c is (byte)' ' or (byte)'\t' or (byte)'\n')
                        {
                            p++;
                        }
                        else if (c == '\r')
                        {
                            if (p + 1 >= buffer.Length && !_isFinalBlock)
                            {
                                return false;
                            }

                            if (p + 1 >= buffer.Length || buffer[p + 1] != '\n')
                            {
                                throw CreateError(p, "Invalid \\r not followed by \\n");
                            }

                            p += 2;
                        }
                        else
                        {
                            break;
                        }
                    }

                    if (p >= buffer.Length && !_isFinalBlock)
                    {
                        return false;
                    }

                    i = p;
                    return true;
                }

                break;
        }

        throw CreateError(start, $"Unexpected escape character `{TomlErrorText.ToPrintable(buffer.Slice(i + 1, GetUtf8SequenceLength(buffer, i + 1)))}` in string. Only b t n f r e \\ \" x u U are allowed");
    }

    private static int GetUtf8SequenceLength(ReadOnlySpan<byte> buffer, int index)
    {
        var length = buffer[index] switch
        {
            < 0xC0 => 1,
            < 0xE0 => 2,
            < 0xF0 => 3,
            _ => 4,
        };

        return Math.Min(length, buffer.Length - index);
    }

    private bool TryValidateHexEscape(ref int i, int digits)
    {
        var buffer = _buffer;
        var start = i;
        if (i + 2 + digits > buffer.Length)
        {
            if (!_isFinalBlock)
            {
                return false;
            }

            throw CreateError(start, "Invalid hexadecimal escape sequence: the end of the document was reached");
        }

        var value = 0u;
        for (var j = 0; j < digits; j++)
        {
            var digit = HexDigitValue(buffer[i + 2 + j]);
            if (digit < 0)
            {
                throw CreateError(start, $"Invalid hexadecimal escape sequence: expecting {digits} hexadecimal digits");
            }

            value = (value << 4) | (uint)digit;
        }

        if (digits > 2 && !Rune.IsValid(value))
        {
            throw CreateError(start, $"Invalid Unicode scalar value [{value:X}]");
        }

        i += 2 + digits;
        return true;
    }

    internal static int HexDigitValue(byte b)
    {
        if ((uint)(b - '0') <= 9)
        {
            return b - '0';
        }

        var lower = (uint)((b | 0x20) - 'a');
        return lower <= 'f' - 'a' ? (int)lower + 10 : -1;
    }

    private readonly void ValidateUtf8(ReadOnlySpan<byte> content, int contentStart, string kind)
    {
        if (!IsValidUtf8 && !Utf8.IsValid(content))
        {
            var invalidIndex = TomlErrorText.GetFirstInvalidUtf8Index(content);
            throw CreateError(contentStart + invalidIndex, $"The {kind} contains bytes that are not valid UTF-8");
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void SetToken(Utf8TomlTokenType type, int start, int length, int valueStart, int valueLength, Utf8TomlTokenFlags flags, long data)
        => _token.Set(type, start, length, valueStart, valueLength, flags, data);

    private readonly TomlException CreateUnexpectedCharacterError(int pos, string message)
    {
        var buffer = _buffer;
        if (pos >= buffer.Length)
        {
            return CreateError(pos, message + ", but the end of the document was reached");
        }

        var b = buffer[pos];
        string found;
        if (b is (byte)'\n' or (byte)'\r')
        {
            found = "a new line";
        }
        else
        {
            found = "`" + TomlErrorText.ToPrintable(buffer.Slice(pos, GetUtf8SequenceLength(buffer, pos))) + "`";
        }

        return CreateError(pos, $"{message}, but found {found}");
    }

    internal readonly TomlException CreateError(int pos, string message)
    {
        return new TomlException(GetSourceSpan(pos, pos), message);
    }

    internal readonly TomlSourceSpan GetSourceSpan(int start, int end)
    {
        return new TomlSourceSpan(SourceName ?? string.Empty, GetPosition(start), GetPosition(Math.Max(start, end)));
    }

    // The offsets and columns count UTF-16 code units, as the positions of a document read from a string
    private readonly TomlTextPosition GetPosition(int pos)
    {
        var buffer = _buffer;
        pos = Math.Clamp(pos, 0, buffer.Length);
        var line = _state.LineNumber;
        var lineStart = _state.LineStart;
        if (pos < lineStart)
        {
            // The position is before the current line, such as the start of a multi-line string: count from the start of the buffer
            var before = buffer[..Math.Max(0, Math.Min(lineStart, buffer.Length))];
            var startIndex = Math.Max(0, pos);
            var newLines = before[startIndex..].Count((byte)'\n');
            line -= newLines;
            var lastNewLine = buffer[..startIndex].LastIndexOf((byte)'\n');
            lineStart = lastNewLine < 0 ? (_state.BufferOffset == 0 ? _state.ByteOrderMarkLength : 0) : lastNewLine + 1;
            if (lastNewLine < 0 && _state.BufferOffset != 0)
            {
                lineStart = int.MinValue;
            }
        }
        else if (lineStart < buffer.Length)
        {
            var segment = buffer[Math.Max(0, lineStart)..pos];
            var newLines = segment.Count((byte)'\n');
            if (newLines > 0)
            {
                line += newLines;
                lineStart = Math.Max(0, lineStart) + segment.LastIndexOf((byte)'\n') + 1;
            }
        }

        // A line that starts in a previous block starts at the column of the start of the buffer
        var column = lineStart < 0
            ? _state.Utf16ColumnAtBufferStart + Encoding.UTF8.GetCharCount(buffer[..pos])
            : Encoding.UTF8.GetCharCount(buffer[lineStart..pos]);

        var offsetStart = _state.BufferOffset == 0 ? Math.Min(_state.ByteOrderMarkLength, pos) : 0;
        var offset = (int)Math.Min(int.MaxValue, _state.Utf16BufferOffset + Encoding.UTF8.GetCharCount(buffer[offsetStart..pos]));
        return new TomlTextPosition(offset, line, column);
    }

    private static SearchValues<byte> CreateStops(string delimiters, bool allowNewLine)
    {
        var bytes = new List<byte>();
        foreach (var c in delimiters)
        {
            bytes.Add((byte)c);
        }

        for (var b = 0; b < 0x20; b++)
        {
            if (b == '\t' || (allowNewLine && b == '\n'))
            {
                continue;
            }

            if (!bytes.Contains((byte)b))
            {
                bytes.Add((byte)b);
            }
        }

        bytes.Add(0x7F);
        return SearchValues.Create(bytes.ToArray());
    }

    internal enum Phase : byte
    {
        Start,
        LineStart,
        LineEnd,
        KeySegment,
        KeyAfterSegment,
        Value,
        ArrayValue,
        ArrayAfterValue,
        InlineTableKey,
        InlineTableAfterValue,
        End,
    }

    internal enum KeyContext : byte
    {
        KeyValue,
        TableHeader,
        ArrayOfTablesHeader,
    }

    internal enum ContainerKind : byte
    {
        Array,
        InlineTable,
    }

    [StructLayout(LayoutKind.Auto)]
    internal struct TokenData
    {
        public long Data;
        public int Start;
        public int Length;
        public int ValueStart;
        public int ValueLength;
        public Utf8TomlTokenType Type;
        public Utf8TomlTokenFlags Flags;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Set(Utf8TomlTokenType type, int start, int length, int valueStart, int valueLength, Utf8TomlTokenFlags flags, long data)
        {
            Type = type;
            Flags = flags;
            Start = start;
            Length = length;
            ValueStart = valueStart;
            ValueLength = valueLength;
            Data = data;
        }

        // Copies each field: the fields were just written one by one, and a copy of the whole structure would read several of them at
        // once, which waits until they are in the cache
        public readonly void CopyTo(ref TokenData destination)
        {
            destination.Data = Data;
            destination.Start = Start;
            destination.Length = Length;
            destination.ValueStart = ValueStart;
            destination.ValueLength = ValueLength;
            destination.Type = Type;
            destination.Flags = Flags;
        }

        public readonly ReadOnlySpan<byte> GetValue(ReadOnlySpan<byte> buffer) => buffer.Slice(ValueStart, ValueLength);
    }

    [StructLayout(LayoutKind.Auto)]
    internal struct StateData
    {
        public long BufferOffset;
        public long Utf16BufferOffset;
        public int Utf16ColumnAtBufferStart;

        // The kinds of the open containers, one bit each (1 for an inline table): the first 64 in Containers and the next ones in
        // DeepContainers. The copies of the state share this array, so it is copied before it is changed.
        public ulong Containers;
        public ulong[]? DeepContainers;
        public int Depth;
        public int LineNumber;
        public int LineStart;
        public int ByteOrderMarkLength;
        public Phase Phase;
        public KeyContext KeyContext;

        public void Push(ContainerKind kind)
        {
            if (Depth < 64)
            {
                Containers = SetKind(Containers, Depth, kind);
            }
            else
            {
                PushDeep(kind);
            }

            Depth++;
        }

        public void Pop() => Depth--;

        public readonly ContainerKind Peek()
        {
            var index = Depth - 1;
            var kinds = index < 64 ? Containers : DeepContainers![(index / 64) - 1];
            return (ContainerKind)((kinds >> (index % 64)) & 1);
        }

        private void PushDeep(ContainerKind kind)
        {
            var index = (Depth / 64) - 1;
            if (DeepContainers is null || DeepContainers.Length <= index)
            {
                // Resize copies the array
                Array.Resize(ref DeepContainers, Math.Max(4, index * 2));
                DeepContainers[index] = SetKind(0, Depth, kind);
                return;
            }

            // The containers at the same depth usually have the same kind: the array is not copied to write the same value
            var kinds = SetKind(DeepContainers[index], Depth, kind);
            if (kinds != DeepContainers[index])
            {
                DeepContainers = [.. DeepContainers];
                DeepContainers[index] = kinds;
            }
        }

        private static ulong SetKind(ulong kinds, int depth, ContainerKind kind)
        {
            var mask = 1UL << (depth % 64);
            return kind == ContainerKind.InlineTable ? kinds | mask : kinds & ~mask;
        }
    }
}
