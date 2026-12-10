using System.Buffers;

namespace Meziantou.Framework.SyntaxHighlighting.Engine;

internal sealed class HtmlEmitter : IDisposable
{
    private static readonly SearchValues<char> EscapeChars = SearchValues.Create("&<>\"'");

    private char[] _chars;
    private int _length;
    private readonly string _classPrefix;

    // Keyed by the scope after alias resolution: grammars embedded as sub-languages share this
    // emitter but each resolves its own aliases.
    private readonly Dictionary<string, string> _tagCache = new(StringComparer.Ordinal);

    // The index in the buffer of a high surrogate that ended the last text, or -1. Grammar boundaries are UTF-16 indexes,
    // so a pattern such as `\\.` can end between the two halves of a character; markup between them would make the
    // output invalid UTF-16. When the next text starts with the low surrogate, it is moved before the markup, so the
    // character belongs to the token its first half started.
    private int _trailingHighSurrogateIndex = -1;

    public HtmlEmitter(HighlightOptions options, int capacity)
    {
        _classPrefix = options.ClassPrefix;
        _chars = ArrayPool<char>.Shared.Rent(Math.Max(capacity, 256));
    }

    public void OpenScope(string scope, IReadOnlyDictionary<string, string>? aliases)
    {
        var resolved = aliases is not null && aliases.TryGetValue(scope, out var aliased) ? aliased : scope;
        Append(GetOpenTag(resolved));
    }

    public void CloseScope() => Append("</span>");

    public void AddText(ReadOnlySpan<char> text)
    {
        if (text.IsEmpty)
            return;

        if (_trailingHighSurrogateIndex >= 0 && _trailingHighSurrogateIndex != _length - 1 && char.IsLowSurrogate(text[0]))
        {
            Insert(_trailingHighSurrogateIndex + 1, text[0]);
            text = text[1..];
            _trailingHighSurrogateIndex = -1;
            if (text.IsEmpty)
                return;
        }

        AppendEscaped(text);

        // Surrogates are never escaped, so the last character of the text is the last character of the buffer.
        _trailingHighSurrogateIndex = char.IsHighSurrogate(text[^1]) ? _length - 1 : -1;
    }

    public void OpenSubLanguage(string name)
    {
        Append("<span class=\"language-");
        Append(name);
        Append("\">");
    }

    public ReadOnlySpan<char> Html => _chars.AsSpan(0, _length);

    public string ToHtml() => new(Html);

    public void Dispose()
    {
        var chars = _chars;
        _chars = [];
        _length = 0;
        if (chars.Length > 0)
            ArrayPool<char>.Shared.Return(chars);
    }

    private void Append(scoped ReadOnlySpan<char> value)
    {
        if (value.Length > _chars.Length - _length)
            Grow(value.Length);

        value.CopyTo(_chars.AsSpan(_length));
        _length += value.Length;
    }

    private void Insert(int index, char value)
    {
        if (_length == _chars.Length)
            Grow(1);

        _chars.AsSpan(index, _length - index).CopyTo(_chars.AsSpan(index + 1));
        _chars[index] = value;
        _length++;
    }

    private void Grow(int additional)
    {
        var newChars = ArrayPool<char>.Shared.Rent(Math.Max(_length + additional, _chars.Length * 2));
        _chars.AsSpan(0, _length).CopyTo(newChars);
        var old = _chars;
        _chars = newChars;
        if (old.Length > 0)
            ArrayPool<char>.Shared.Return(old);
    }

    private string GetOpenTag(string scope)
    {
        if (_tagCache.TryGetValue(scope, out var cached))
            return cached;

        var tag = string.Concat("<span class=\"", ScopeToCssClass(scope, _classPrefix), "\">");
        _tagCache[scope] = tag;
        return tag;
    }

    private void AppendEscaped(ReadOnlySpan<char> text)
    {
        while (true)
        {
            var idx = text.IndexOfAny(EscapeChars);
            if (idx < 0)
            {
                if (text.Length > 0)
                    Append(text);
                return;
            }

            if (idx > 0)
                Append(text[..idx]);
            Append(text[idx] switch
            {
                '&' => "&amp;",
                '<' => "&lt;",
                '>' => "&gt;",
                '"' => "&quot;",
                _ => "&#x27;",
            });
            text = text[(idx + 1)..];
        }
    }

    private static string ScopeToCssClass(string name, string classPrefix)
    {
        if (name.StartsWith("language:", StringComparison.Ordinal))
            return string.Concat("language-", name.AsSpan("language:".Length));

        if (!name.Contains('.', StringComparison.Ordinal))
            return classPrefix + name;

        // Tiered scope: comment.line -> "hljs-comment line_"
        var pieces = name.Split('.');
        var sb = new StringBuilder();
        sb.Append(classPrefix).Append(pieces[0]);
        for (var i = 1; i < pieces.Length; i++)
            sb.Append(' ').Append(pieces[i]).Append('_', i);
        return sb.ToString();
    }
}
