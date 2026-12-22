using System.Buffers;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Json.Internals;

/// <summary>Finds out whether a token that was incomplete can be read now that more data is available.</summary>
/// <remarks>
/// A <see cref="System.Text.Json.Utf8JsonReader"/> reads an incomplete token again from its first byte, so reading a long
/// string would take a quadratic time when the data comes in small pieces. The scanner remembers where it stopped, so each
/// byte is only read once more. It does not validate the data: the reader does, once the token is complete.
/// </remarks>
[StructLayout(LayoutKind.Auto)]
internal struct IncompleteTokenScanner
{
    // The reader reports a control character in a string right away, so the scanner stops on it too
    private static readonly SearchValues<byte> StringStops = SearchValues.Create([(byte)'"', (byte)'\\', .. Enumerable.Range(0, 0x20).Select(value => (byte)value)]);
    private static readonly SearchValues<byte> Separators = SearchValues.Create(" \t\r\n,:"u8);
    private static readonly SearchValues<byte> NumberBytes = SearchValues.Create("0123456789+-.eE"u8);

    private Position _position;
    private int _offset;

    /// <summary>Starts over with another token.</summary>
    public void Reset() => this = default;

    /// <summary>Gets whether the reader needs more data to read the token.</summary>
    /// <param name="data">The data from the end of the last token that was read, which includes the data of the previous calls.</param>
    public bool NeedsMoreData(ReadOnlySpan<byte> data)
    {
        if (_position is Position.BeforeToken)
        {
            if (!SkipAll(data, Separators))
                return true;

            _position = data[_offset] switch
            {
                (byte)'"' => Position.InString,
                (byte)'-' or (>= (byte)'0' and <= (byte)'9') => Position.InNumber,
                _ => Position.Unknown,
            };

            if (_position is Position.InString)
            {
                _offset++;
            }
        }

        switch (_position)
        {
            case Position.InString:
                while (_offset < data.Length)
                {
                    var index = data[_offset..].IndexOfAny(StringStops);
                    if (index < 0)
                    {
                        _offset = data.Length;
                        return true;
                    }

                    _offset += index + 1;
                    switch (data[_offset - 1])
                    {
                        case (byte)'"':
                            _position = Position.AfterString;
                            return false;
                        case (byte)'\\':
                            // Skip the escaped character, which may not be available yet
                            _offset++;
                            break;
                        default:
                            _position = Position.Unknown;
                            return false;
                    }
                }

                return true;

            case Position.AfterString:
                // The reader did not accept the complete string: it is a name, which is read with the colon that follows it
                return !SkipAll(data, Separators, stopAtColon: true);

            case Position.InNumber:
                // The reader needs the byte after the number, to know that it is complete
                return !SkipAll(data, NumberBytes);

            default:
                return false;
        }
    }

    // Returns false when there is no other byte
    private bool SkipAll(ReadOnlySpan<byte> data, SearchValues<byte> values, bool stopAtColon = false)
    {
        var remaining = data[_offset..];
        var index = stopAtColon ? remaining.IndexOfAnyExcept(" \t\r\n"u8) : remaining.IndexOfAnyExcept(values);
        if (index < 0)
        {
            _offset = data.Length;
            return false;
        }

        _offset += index;
        return true;
    }

    private enum Position
    {
        BeforeToken,
        InString,
        AfterString,
        InNumber,

        // The token is short, or is not valid
        Unknown,
    }
}
