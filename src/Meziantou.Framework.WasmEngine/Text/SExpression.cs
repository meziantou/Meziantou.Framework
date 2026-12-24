using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace Meziantou.Framework.WasmEngine.Text;

internal enum TokenKind : byte
{
    Keyword,
    Id,
    String,
    Number,
    Reserved,
}

/// <summary>A node of the text format: a token, or a parenthesized list of nodes (https://webassembly.github.io/spec/core/text/lexical.html).</summary>
internal sealed class SNode
{
    private string? _text;

    private SNode(int position)
    {
        Position = position;
    }

    public int Position { get; }

    public bool IsList => Items is not null;

    public List<SNode>? Items { get; private init; }

    public TokenKind Kind { get; private init; }

    /// <summary>The text of a token (the content of an id without the '$', the bytes of a string are in <see cref="Bytes"/>).</summary>
    public string Text => _text ??= Encoding.UTF8.GetString(Bytes);

    public byte[] Bytes { get; private init; } = [];

    public static SNode List(int position, List<SNode> items) => new(position) { Items = items, _text = "" };

    public static SNode Token(int position, TokenKind kind, string text) => new(position) { Kind = kind, _text = text };

    public static SNode String(int position, byte[] bytes) => new(position) { Kind = TokenKind.String, Bytes = bytes };

    public bool IsKeyword(string keyword) => !IsList && Kind == TokenKind.Keyword && Text == keyword;

    /// <summary>Whether the node is a list whose first item is the keyword.</summary>
    public bool IsListOf(string keyword) => IsList && Items!.Count > 0 && Items[0].IsKeyword(keyword);

    /// <summary>The keyword of a list (its first item), or null.</summary>
    public string? Head => IsList && Items!.Count > 0 && Items[0] is { IsList: false, Kind: TokenKind.Keyword } head ? head.Text : null;

    public override string ToString() => IsList ? "(" + (Head is { } head ? head + " " : "") + "...)" : Kind switch
    {
        TokenKind.Id => "$" + Text,
        TokenKind.String => "\"" + Text + "\"",
        _ => Text,
    };
}

/// <summary>A malformed text.</summary>
#pragma warning disable CA1032 // Internal: the message has the position of the error
internal sealed class WatException(string message, int position) : FormatException(message + " (at offset " + position.ToString(CultureInfo.InvariantCulture) + ")")
{
    public int Position { get; } = position;

    /// <summary>The message without the position.</summary>
    public string Reason { get; } = message;
}
#pragma warning restore CA1032

/// <summary>
/// Reads the tokens and the lists of the text format. The annotations (<c>(@id ...)</c>) are skipped, except the custom
/// annotations of a module (<c>(@custom ...)</c>), which are lists whose head is the keyword <c>@custom</c>.
/// </summary>
internal sealed class SExpressionReader
{
    /// <summary>
    /// The maximum number of nested lists, and of nested blocks. The reader and the encoder of the instructions do not
    /// use the stack of the thread for the nesting, so a text is valid or not whatever the thread. The limit is above
    /// the nesting of the programs that the tools write (a chain of operators or a large <c>switch</c> nests an
    /// expression or a block per item).
    /// </summary>
    public const int MaxNesting = 10_000;

    /// <summary>A list being read: its items are the items of the reader from <see cref="FirstItem"/>.</summary>
    [StructLayout(LayoutKind.Auto)]
    private struct OpenList
    {
        public int Position;
        public int FirstItem;

        /// <summary>Whether the list is an annotation, or is in an annotation: its tokens can be any reserved token.</summary>
        public bool InAnnotation;

        /// <summary>Whether the list is an annotation that is skipped.</summary>
        public bool Skipped;
    }

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly string _text;
    private readonly CancellationToken _cancellationToken;
    private int _position;
    private int _steps;

    // The items of the open lists: the items of a list follow the items of the list that contains it
    private readonly List<SNode> _items = [];
    private OpenList[] _lists = new OpenList[16];
    private int _listCount;

    // The recent tokens, by hash: the keywords and the names are repeated
    private readonly string?[] _tokens = new string?[1024];
    private byte[] _string = new byte[64];

    private SExpressionReader(string text, CancellationToken cancellationToken)
    {
        _text = text;
        _cancellationToken = cancellationToken;
    }

    /// <exception cref="WatException">The text is malformed.</exception>
    public static List<SNode> Parse(string text, CancellationToken cancellationToken = default) => new SExpressionReader(text, cancellationToken).Read();

    private List<SNode> Read()
    {
        _cancellationToken.ThrowIfCancellationRequested();
        while (true)
        {
            SkipWhitespace();
            if (_position >= _text.Length)
            {
                if (_listCount == 0)
                    return _items;

                ref readonly var unclosed = ref _lists[_listCount - 1];
                throw new WatException(unclosed.InAnnotation ? "unclosed annotation" : "unclosed parenthesis", unclosed.Position);
            }

            CheckCancellation();
            switch (_text[_position])
            {
                case '(':
                    StartList();
                    break;

                case ')':
                    EndList();
                    break;

                default:
                    _items.Add(_listCount > 0 && _lists[_listCount - 1].InAnnotation ? ReadReservedToken() : ReadToken());
                    break;
            }
        }
    }

    private void CheckCancellation()
    {
        if ((++_steps & 0xFFF) == 0)
        {
            _cancellationToken.ThrowIfCancellationRequested();
        }
    }

    private void StartList()
    {
        var start = _position;
        if (_listCount >= MaxNesting)
            throw new WatException("nesting too deep", start);

        _position++;
        var inAnnotation = _listCount > 0 && _lists[_listCount - 1].InAnnotation;
        var custom = false;
        var skipped = false;

        // The lists of an annotation are not annotations: (@a (@) (@ x)) is valid
        if (!inAnnotation && _position < _text.Length && _text[_position] == '@')
        {
            inAnnotation = true;
            custom = ReadAnnotationId(start) == "custom" && KeepsCustomAnnotations();
            skipped = !custom;
        }

        if (_listCount == _lists.Length)
        {
            Array.Resize(ref _lists, _lists.Length * 2);
        }

        _lists[_listCount++] = new OpenList { Position = start, FirstItem = _items.Count, InAnnotation = inAnnotation, Skipped = skipped };
        if (custom)
        {
            _items.Add(SNode.Token(start, TokenKind.Keyword, "@custom"));
        }
    }

    /// <summary>Whether the custom annotations of the list being read are kept: at the root, in a module, and in a core module of a component, <c>(core module ...)</c>.</summary>
    private bool KeepsCustomAnnotations()
    {
        if (_listCount == 0)
            return true;

        var first = _lists[_listCount - 1].FirstItem;
        return first < _items.Count && (_items[first].IsKeyword("module") || (first + 1 < _items.Count && _items[first].IsKeyword("core") && _items[first + 1].IsKeyword("module")));
    }

    /// <summary>Reads the id of an annotation: <c>(@id ...)</c> or <c>(@"name" ...)</c>.</summary>
    private string ReadAnnotationId(int start)
    {
        _position++;
        var idStart = _position;
        if (_position < _text.Length && _text[_position] == '"')
        {
            var name = ReadString();
            if (name.Length == 0)
                throw new WatException("empty annotation id", start);

            return DecodeName(name, idStart);
        }

        while (_position < _text.Length && IsIdChar(_text[_position]))
        {
            _position++;
        }

        if (_position == idStart)
            throw new WatException("empty annotation id", start);

        return _text.Substring(idStart, _position - idStart);
    }

    private void EndList()
    {
        if (_listCount == 0)
            throw new WatException("unexpected token", _position);

        _position++;
        var list = _lists[--_listCount];
        var items = list.Skipped ? null : _items.GetRange(list.FirstItem, _items.Count - list.FirstItem);
        _items.RemoveRange(list.FirstItem, _items.Count - list.FirstItem);
        if (items is not null)
        {
            _items.Add(SNode.List(list.Position, items));
        }
    }

    private void SkipWhitespace()
    {
        while (_position < _text.Length)
        {
            var c = _text[_position];
            if (c is ' ' or '\t' or '\n' or '\r')
            {
                _position++;
            }
            else if (c == ';' && _position + 1 < _text.Length && _text[_position + 1] == ';')
            {
                // A line comment ends at a newline: \n, \r or \r\n
                CheckCancellation();
                var length = _text.AsSpan(_position).IndexOfAny('\n', '\r');
                _position = length < 0 ? _text.Length : _position + length;
            }
            else if (c == '(' && _position + 1 < _text.Length && _text[_position + 1] == ';')
            {
                SkipBlockComment();
            }
            else
            {
                return;
            }
        }
    }

    private void SkipBlockComment()
    {
        var start = _position;
        var depth = 0;
        while (_position + 1 < _text.Length)
        {
            var c = _text[_position];
            var next = _text[_position + 1];
            if (c == '(' && next == ';')
            {
                CheckCancellation();
                depth++;
                _position += 2;
            }
            else if (c == ';' && next == ')')
            {
                depth--;
                _position += 2;
                if (depth == 0)
                    return;
            }
            else
            {
                _position++;
            }
        }

        throw new WatException("unclosed comment", start);
    }

    private SNode ReadToken()
    {
        var start = _position;
        var c = _text[start];
        if (c == '"')
        {
            var bytes = ReadString();
            CheckSeparated(start);
            return SNode.String(start, bytes);
        }

        var hash = 0u;
        while (_position < _text.Length && IsIdChar(_text[_position]))
        {
            hash = (hash * 31) + _text[_position++];
        }

        // An id can be a string: $"name"
        if (_position < _text.Length && _text[_position] == '"' && _position == start + 1 && c == '$')
        {
            var bytes = ReadString();
            if (bytes.Length == 0)
                throw new WatException("empty identifier", start);

            CheckSeparated(start);
            return SNode.Token(start, TokenKind.Id, DecodeName(bytes, start));
        }

        if (_position == start)
            throw new WatException(c is < ' ' or > '~' ? "illegal character" : "unknown operator", start);

        CheckSeparated(start);
        if (c == '$')
        {
            if (_position == start + 1)
                throw new WatException("empty identifier", start);

            return SNode.Token(start, TokenKind.Id, GetTokenText(start + 1, hash));
        }

        var kind = c switch
        {
            >= 'a' and <= 'z' => TokenKind.Keyword,
            (>= '0' and <= '9') or '+' or '-' => TokenKind.Number,
            _ => TokenKind.Reserved,
        };
        return SNode.Token(start, kind, GetTokenText(start, hash));
    }

    /// <summary>The text from <paramref name="start"/> to the current position: the same string for the equal tokens that follow each other closely.</summary>
    private string GetTokenText(int start, uint hash)
    {
        var token = _text.AsSpan(start, _position - start);
        ref var recent = ref _tokens[(hash ^ (hash >> 10)) & 1023];
        if (recent is not null && token.SequenceEqual(recent.AsSpan()))
            return recent;

        var text = token.ToString();
        recent = text;
        return text;
    }

    private static string DecodeName(byte[] bytes, int position)
    {
        try
        {
            return StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            throw new WatException("malformed UTF-8 encoding", position);
        }
    }

    /// <summary>The tokens must be separated by whitespace, a comment or a parenthesis.</summary>
    private void CheckSeparated(int start)
    {
        if (_position < _text.Length && _text[_position] is not (' ' or '\t' or '\n' or '\r' or '(' or ')' or ';'))
            throw new WatException("unknown operator", start);
    }

    /// <summary>A token of an annotation: a sequence of id characters, strings and the characters , ; [ ] { } (https://webassembly.github.io/spec/core/text/lexical.html#tokens).</summary>
    private SNode ReadReservedToken()
    {
        var start = _position;
        byte[]? singleString = null;
        var parts = 0;
        while (_position < _text.Length)
        {
            var c = _text[_position];
            if (IsIdChar(c) || c is ',' or '[' or ']' or '{' or '}' || (c == ';' && (_position + 1 >= _text.Length || _text[_position + 1] != ';')))
            {
                _position++;
                parts++;
            }
            else if (c == '"')
            {
                singleString = ReadString();
                parts++;
            }
            else
            {
                break;
            }
        }

        if (_position == start)
            throw new WatException(_text[start] is < ' ' or > '~' ? "illegal character" : "unknown operator", start);

        // A string alone is a string token (the data of a custom annotation)
        if (parts == 1 && singleString is not null)
            return SNode.String(start, singleString);

        return SNode.Token(start, TokenKind.Reserved, _text.Substring(start, _position - start));
    }

    // The characters ! # $ % & ' * + - . / 0-9 : < = > ? @ A-Z \ ^ _ ` a-z | ~, as a bit per character
    private const ulong IdChars0 = 0xF7FF_ECFA_0000_0000;
    private const ulong IdChars64 = 0x57FF_FFFF_D7FF_FFFF;

    public static bool IsIdChar(char c) => c < 128 && (((c < 64 ? IdChars0 : IdChars64) >> (c & 63)) & 1) != 0;

    private byte[] ReadString()
    {
        var start = _position++;
        var length = 0;
        while (true)
        {
            if (_position >= _text.Length)
                throw new WatException("unclosed string", start);

            if (length + 4 > _string.Length)
            {
                CheckCancellation();
                Array.Resize(ref _string, _string.Length * 2);
            }

            var c = _text[_position++];
            if (c == '"')
                return _string.AsSpan(0, length).ToArray();

            if (c < 0x20 || c == 0x7F)
                throw new WatException("malformed string: control character", _position - 1);

            if (c == '\\')
            {
                length = ReadEscape(start, length);
            }
            else if (c < 0x80)
            {
                _string[length++] = (byte)c;
            }
            else if (!char.IsSurrogate(c))
            {
                length = AppendCodePoint(c, length);
            }
            else if (char.IsHighSurrogate(c) && _position < _text.Length && char.IsLowSurrogate(_text[_position]))
            {
                length = AppendCodePoint(char.ConvertToUtf32(c, _text[_position++]), length);
            }
            else
            {
                throw new WatException("malformed string: unpaired surrogate", _position - 1);
            }
        }
    }

    /// <summary>Reads an escape after its backslash, and returns the new length of the string.</summary>
    private int ReadEscape(int start, int length)
    {
        if (_position >= _text.Length)
            throw new WatException("unclosed string", start);

        var escape = _text[_position++];
        switch (escape)
        {
            case 't':
                _string[length] = (byte)'\t';
                return length + 1;

            case 'n':
                _string[length] = (byte)'\n';
                return length + 1;

            case 'r':
                _string[length] = (byte)'\r';
                return length + 1;

            case '"' or '\'' or '\\':
                _string[length] = (byte)escape;
                return length + 1;

            case 'u':
            {
                if (_position >= _text.Length || _text[_position] != '{')
                    throw new WatException("malformed escape", _position);

                var digits = _text.AsSpan(_position + 1);
                var end = digits.IndexOf('}');
                if (end < 0)
                    throw new WatException("malformed escape", _position);

                if (!WatNumbers.TryParseHexDigits(digits[..end], 0x10FFFF, out var codePoint) || codePoint is >= 0xD800 and <= 0xDFFF)
                    throw new WatException("malformed escape: invalid code point", _position);

                _position += end + 2;
                return AppendCodePoint((int)codePoint, length);
            }

            default:
                if (_position >= _text.Length || !Uri.IsHexDigit(escape) || !Uri.IsHexDigit(_text[_position]))
                    throw new WatException("malformed escape", _position - 1);

                _string[length] = (byte)((Uri.FromHex(escape) << 4) | Uri.FromHex(_text[_position++]));
                return length + 1;
        }
    }

    private int AppendCodePoint(int codePoint, int length)
    {
        if (codePoint < 0x80)
        {
            _string[length++] = (byte)codePoint;
            return length;
        }

        if (codePoint < 0x800)
        {
            _string[length++] = (byte)(0xC0 | (codePoint >> 6));
        }
        else
        {
            if (codePoint < 0x10000)
            {
                _string[length++] = (byte)(0xE0 | (codePoint >> 12));
            }
            else
            {
                _string[length++] = (byte)(0xF0 | (codePoint >> 18));
                _string[length++] = (byte)(0x80 | ((codePoint >> 12) & 0x3F));
            }

            _string[length++] = (byte)(0x80 | ((codePoint >> 6) & 0x3F));
        }

        _string[length++] = (byte)(0x80 | (codePoint & 0x3F));
        return length;
    }
}
