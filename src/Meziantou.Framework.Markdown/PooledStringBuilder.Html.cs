using System.Runtime.CompilerServices;
using Meziantou.Framework.Markdown;

namespace Meziantou.Framework;

/// <summary>The HTML escaping of the Markdown renderers, which writes directly to the buffer.</summary>
internal sealed partial class PooledStringBuilder
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void AppendHtmlEscaped(ReadOnlySpan<char> text)
    {
        var index = text.IndexOfAny(MarkdownHtmlRenderer.EscapedCharacters);
        if (index < 0)
        {
            Append(text);
            return;
        }

        AppendHtmlEscapedSlow(text, index);
    }

    public void AppendHtmlEscapedSlow(ReadOnlySpan<char> text, int index)
    {
        // Short/medium spans with escapes (e.g. HTML code lines) are written straight into _buffer in a single pass with
        // one capacity check instead of repeated SearchValues setups and tiny Memmove calls.
        while (true)
        {
            if (index > 0)
            {
                Append(text[..index]);
            }

            text = text[index..];
            if (text.Length <= 128)
            {
                EnsureCapacity(text.Length * 6);
                var buffer = _buffer;
                var pos = _length;
                for (var i = 0; i < text.Length; i++)
                {
                    var c = text[i];
                    switch (c)
                    {
                        case '&':
                            buffer[pos] = '&';
                            buffer[pos + 1] = 'a';
                            buffer[pos + 2] = 'm';
                            buffer[pos + 3] = 'p';
                            buffer[pos + 4] = ';';
                            pos += 5;
                            break;
                        case '<':
                            buffer[pos] = '&';
                            buffer[pos + 1] = 'l';
                            buffer[pos + 2] = 't';
                            buffer[pos + 3] = ';';
                            pos += 4;
                            break;
                        case '>':
                            buffer[pos] = '&';
                            buffer[pos + 1] = 'g';
                            buffer[pos + 2] = 't';
                            buffer[pos + 3] = ';';
                            pos += 4;
                            break;
                        case '"':
                            buffer[pos] = '&';
                            buffer[pos + 1] = 'q';
                            buffer[pos + 2] = 'u';
                            buffer[pos + 3] = 'o';
                            buffer[pos + 4] = 't';
                            buffer[pos + 5] = ';';
                            pos += 6;
                            break;
                        case '\0':
                            buffer[pos++] = '\uFFFD';
                            break;
                        default:
                            buffer[pos++] = c;
                            break;
                    }
                }

                _length = pos;
                return;
            }

            Append(text[0] switch
            {
                '&' => "&amp;",
                '<' => "&lt;",
                '>' => "&gt;",
                '"' => "&quot;",
                _ => "\uFFFD",
            });
            text = text[1..];
            if (text.IsEmpty)
            {
                return;
            }

            index = text.IndexOfAny(MarkdownHtmlRenderer.EscapedCharacters);
            if (index < 0)
            {
                Append(text);
                return;
            }
        }
    }
}
