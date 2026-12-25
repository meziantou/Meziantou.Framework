namespace Meziantou.Framework.Pdf.Parsing;

/// <summary>
/// Finds the end of file trailer (<c>startxref</c>, an offset, then <c>%%EOF</c>, ISO 32000-2, 7.5.5) in the tokens of an
/// input: the bytes in a string, a comment or the data of a stream are not an end, whatever their length. The tokens are
/// those of <see cref="PdfLexer"/>, but the input is read in chunks: a comment or a stream larger than a chunk is not kept
/// in memory.
/// </summary>
/// <param name="input">The input.</param>
/// <param name="offset">The offset the search starts from.</param>
/// <param name="limit">The offset the search stops at: the input is read as if it ended there.</param>
internal sealed class PdfEndOfFileScanner(PdfInput input, long offset, long limit = long.MaxValue)
{
    // The first chunk is small, as the end of a revision is usually a few hundred bytes after its section
    private const int MinChunkSize = 4096;
    private const int MaxChunkSize = 64 * 1024;

    /// <summary>The length of the longest offset read: a longer number is not the offset of a trailer.</summary>
    private const int MaxNumberLength = 64 * 1024;

    private readonly long _limit = Math.Min(limit, input.Length);
    private readonly List<byte> _token = [];
    private byte[] _buffer = new byte[MinChunkSize];

    // The bytes of the buffer that are not consumed yet, and the offset in the input of the bytes after the buffer
    private int _start;
    private int _end;
    private long _nextOffset = offset;

    private long Position => _nextOffset - (_end - _start);

    private ReadOnlySpan<byte> Available => _buffer.AsSpan(_start, _end - _start);

    /// <summary>Finds the offset after the first end of file trailer, or -1 when there is none.</summary>
    public long Find()
    {
        var isAfterStartXref = false;
        while (Ensure(1))
        {
            var c = _buffer[_start];
            if (PdfLexer.IsWhitespace(c))
            {
                _start++;
                continue;
            }

            switch (c)
            {
                case (byte)'%':
                    // A comment is not a token: it can be between startxref and the offset
                    SkipComment();
                    continue;
                case (byte)'(':
                    _start++;
                    SkipLiteralString();
                    break;
                case (byte)'/':
                    _start++;
                    SkipRegular(keep: false);
                    break;
                case (byte)'<' or (byte)'>' when Ensure(2) && _buffer[_start + 1] == c:
                    _start += 2;
                    break;
                case (byte)'<':
                    _start++;
                    SkipAfter((byte)'>');
                    break;
                case (byte)'>' or (byte)')' or (byte)'[' or (byte)']' or (byte)'{' or (byte)'}':
                    _start++;
                    break;
                default:
                    SkipRegular(keep: true);
                    var token = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_token);
                    if (token.SequenceEqual("stream"u8))
                    {
                        if (!SkipStreamData())
                            return -1;

                        break;
                    }

                    if (isAfterStartXref && _token.Count < MaxNumberLength && new PdfLexer(token.ToArray()).Next().Kind == PdfTokenKind.Integer)
                    {
                        SkipWhitespace();
                        if (Ensure(5) && Available.StartsWith("%%EOF"u8))
                            return Position + 5;
                    }

                    isAfterStartXref = token.SequenceEqual("startxref"u8);
                    continue;
            }

            isAfterStartXref = false;
        }

        return -1;
    }

    /// <summary>Reads the input until the buffer has a number of bytes that are not consumed yet.</summary>
    /// <returns><see langword="false"/> when the input has fewer bytes.</returns>
    private bool Ensure(int count)
    {
        while (_end - _start < count)
        {
            if (_nextOffset >= _limit)
                return false;

            var remaining = Available;
            if (_end == _buffer.Length && _buffer.Length < MaxChunkSize)
            {
                var buffer = new byte[_buffer.Length * 2];
                remaining.CopyTo(buffer);
                _buffer = buffer;
            }
            else
            {
                remaining.CopyTo(_buffer);
            }

            _end -= _start;
            _start = 0;
            var read = input.Read(_nextOffset, _buffer.AsSpan(_end, (int)Math.Min(_buffer.Length - _end, _limit - _nextOffset)));
            if (read <= 0)
                return false;

            _end += read;
            _nextOffset += read;
        }

        return true;
    }

    private void SkipWhitespace()
    {
        while (Ensure(1) && PdfLexer.IsWhitespace(_buffer[_start]))
        {
            _start++;
        }
    }

    private void SkipComment()
    {
        while (Ensure(1))
        {
            var index = Available.IndexOfAny((byte)'\r', (byte)'\n');
            if (index >= 0)
            {
                _start += index;
                return;
            }

            _start = _end;
        }
    }

    private void SkipAfter(byte value)
    {
        while (Ensure(1))
        {
            var index = Available.IndexOf(value);
            if (index >= 0)
            {
                _start += index + 1;
                return;
            }

            _start = _end;
        }
    }

    private void SkipLiteralString()
    {
        var depth = 1;
        while (Ensure(1))
        {
            var index = Available.IndexOfAny((byte)'\\', (byte)'(', (byte)')');
            if (index < 0)
            {
                _start = _end;
                continue;
            }

            _start += index;
            var c = _buffer[_start++];
            if (c == '\\')
            {
                if (Ensure(1))
                {
                    _start++;
                }
            }
            else if (c == '(')
            {
                depth++;
            }
            else if (--depth == 0)
            {
                return;
            }
        }
    }

    private void SkipRegular(bool keep)
    {
        _token.Clear();
        while (Ensure(1) && PdfLexer.IsRegular(_buffer[_start]))
        {
            if (keep && _token.Count < MaxNumberLength)
            {
                _token.Add(_buffer[_start]);
            }

            _start++;
        }
    }

    /// <summary>
    /// Skips the data of a stream, after its keyword. The data ends at the <c>endobj</c> keyword of the object when it has
    /// no <c>endstream</c> keyword before it, as the parser reads it: the keyword of a stream of a later revision is not
    /// the end of this one.
    /// </summary>
    /// <returns><see langword="false"/> when the data has no end.</returns>
    private bool SkipStreamData()
    {
        var endOfStream = "endstream"u8;
        while (true)
        {
            var isComplete = !Ensure(endOfStream.Length);
            var available = Available;
            var stream = available.IndexOf(endOfStream);
            var endOfObject = (stream >= 0 ? available[..stream] : available).IndexOf("endobj"u8);
            if (endOfObject >= 0)
            {
                _start += endOfObject;
                return true;
            }

            if (stream >= 0)
            {
                _start += stream + endOfStream.Length;
                return true;
            }

            if (isComplete)
                return false;

            // The keyword can start in the last bytes
            _start = _end - endOfStream.Length + 1;
        }
    }
}
