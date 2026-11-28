using System.Text;

namespace Meziantou.Framework.Toml.Serialization.Internal;

// Splits the text around the keys of a validated document into whitespace, new lines and comments
internal static class TomlTriviaScanner
{
    // The whitespace and the comment after a token, up to the end of its line
    public static TomlTriviaMetadata[]? GetTrailing(ReadOnlySpan<byte> buffer, int start)
    {
        if (start < 0 || start >= buffer.Length)
        {
            return null;
        }

        List<TomlTriviaMetadata>? result = null;
        var position = start;
        while (position < buffer.Length)
        {
            var b = buffer[position];
            if (b is (byte)' ' or (byte)'\t')
            {
                var end = SkipWhitespace(buffer, position);
                (result ??= []).Add(new TomlTriviaMetadata(TomlTriviaKind.Whitespaces, Encoding.UTF8.GetString(buffer[position..end])));
                position = end;
            }
            else if (b == '#')
            {
                var end = GetCommentEnd(buffer, position);
                (result ??= []).Add(new TomlTriviaMetadata(TomlTriviaKind.Comment, Encoding.UTF8.GetString(buffer[position..end])));
                position = end;
            }
            else
            {
                break;
            }
        }

        return result?.ToArray();
    }

    // The new lines, whitespace and comments between a token and the next key or header. The end of the line of the token
    // belongs to the token.
    public static TomlTriviaMetadata[]? GetLeading(ReadOnlySpan<byte> buffer, int start, int end, bool skipEndOfPreviousLine)
    {
        if (start < 0 || end <= start)
        {
            return null;
        }

        end = Math.Min(end, buffer.Length);
        var position = start;
        if (skipEndOfPreviousLine)
        {
            position = SkipWhitespace(buffer, position);
            if (position < end && buffer[position] == '#')
            {
                position = GetCommentEnd(buffer, position);
            }

            if (position < end && buffer[position] == '\r')
            {
                position++;
            }

            if (position < end && buffer[position] == '\n')
            {
                position++;
            }
            else
            {
                return null;
            }
        }

        List<TomlTriviaMetadata>? result = null;
        while (position < end)
        {
            var b = buffer[position];
            if (b is (byte)' ' or (byte)'\t')
            {
                var whitespaceEnd = Math.Min(SkipWhitespace(buffer, position), end);
                (result ??= []).Add(new TomlTriviaMetadata(TomlTriviaKind.Whitespaces, Encoding.UTF8.GetString(buffer[position..whitespaceEnd])));
                position = whitespaceEnd;
            }
            else if (b == '#')
            {
                var commentEnd = Math.Min(GetCommentEnd(buffer, position), end);
                (result ??= []).Add(new TomlTriviaMetadata(TomlTriviaKind.Comment, Encoding.UTF8.GetString(buffer[position..commentEnd])));
                position = commentEnd;
            }
            else if (b == '\r' && position + 1 < end && buffer[position + 1] == '\n')
            {
                (result ??= []).Add(new TomlTriviaMetadata(TomlTriviaKind.NewLine, "\r\n"));
                position += 2;
            }
            else if (b == '\n')
            {
                (result ??= []).Add(new TomlTriviaMetadata(TomlTriviaKind.NewLine, "\n"));
                position++;
            }
            else
            {
                break;
            }
        }

        return result?.ToArray();
    }

    private static int SkipWhitespace(ReadOnlySpan<byte> buffer, int position)
    {
        while (position < buffer.Length && buffer[position] is (byte)' ' or (byte)'\t')
        {
            position++;
        }

        return position;
    }

    private static int GetCommentEnd(ReadOnlySpan<byte> buffer, int position)
    {
        var index = buffer[position..].IndexOfAny((byte)'\r', (byte)'\n');
        return index < 0 ? buffer.Length : position + index;
    }
}
