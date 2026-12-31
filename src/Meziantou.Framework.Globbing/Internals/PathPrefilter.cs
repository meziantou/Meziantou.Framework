using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Globbing.Internals;

/// <summary>
///     Rejects most of the paths that a pattern cannot match, by comparing the first and the last characters of the path
///     with the ones that the pattern requires, and the length of the path when the pattern has a fixed length.
/// </summary>
/// <remarks>
///     It only applies to the patterns that split the path into segments. It never rejects a path that the pattern matches,
///     but it accepts paths that the pattern does not match.
/// </remarks>
[StructLayout(LayoutKind.Auto)]
internal readonly struct PathPrefilter
{
    // The characters are compared as one 64-bit integer
    public const int CharacterCount = sizeof(ulong) / sizeof(char);

    private readonly ulong _start;
    private readonly ulong _startMask;
    private readonly ulong _end;
    private readonly ulong _endMask;
    private readonly int _minimumLength;
    private readonly int _maximumLength;

    public PathPrefilter(ReadOnlySpan<Segment> segments)
    {
        Debug.Assert(!segments.IsEmpty);

        ReadStart(segments[0], ref _start, ref _startMask);
        ReadEnd(segments[^1], ref _end, ref _endMask);
        _minimumLength = GetMinimumLength(segments);
        _maximumLength = GetMaximumLength(segments);
    }

    /// <param name="pathReader">The position at the start of the path.</param>
    public bool CanMatch(scoped in PathReader pathReader)
    {
        var text = pathReader.CurrentText;
        if (text.Length >= CharacterCount && ((Read(text) ^ _start) & _startMask) != 0)
            return false;

        text = pathReader.EndText;
        if (text.Length >= CharacterCount && ((Read(text[^CharacterCount..]) ^ _end) & _endMask) != 0)
            return false;

        // The end of the path is the whole path, or only its file name
        return text.Length <= _maximumLength;
    }

    /// <summary>Same as <see cref="CanMatch"/>, but it also compares the length of the path with the one of the shortest path that matches.</summary>
    /// <param name="path">The whole path. It must have at least <see cref="CharacterCount"/> characters and must not end with a separator.</param>
    public bool CanMatchPath(ReadOnlySpan<char> path)
    {
        Debug.Assert(path.Length >= CharacterCount);

        return path.Length >= _minimumLength
            && path.Length <= _maximumLength
            && ((Read(path) ^ _start) & _startMask) == 0
            && ((Read(path[^CharacterCount..]) ^ _end) & _endMask) == 0;
    }

    /// <summary>Whether the prefilter compares every character of a text that the path must end with.</summary>
    public static bool IsExactEnd(string text, bool ignoreCase) => text.Length <= CharacterCount && (!ignoreCase || Ascii.IsValid(text));

    // Both calls check the length of the span, and any bit pattern is a valid integer
    public static ulong Read(ReadOnlySpan<char> text) => unsafe(MemoryMarshal.Read<ulong>(MemoryMarshal.AsBytes(text)));

    private static void ReadStart(Segment segment, ref ulong characters, ref ulong mask)
    {
        switch (segment)
        {
            case LiteralSegment literal:
                SetText(0, literal.Value, literal.IgnoreCase, ref characters, ref mask);
                break;

            case StartsWithSegment startsWith:
                SetText(0, startsWith.Value, startsWith.IgnoreCase, ref characters, ref mask);
                break;

            case RaggedSegment ragged:
                var index = 0;
                foreach (var part in ragged._segments)
                {
                    if (part is LiteralSegment literal)
                    {
                        SetText(index, literal.Value, literal.IgnoreCase, ref characters, ref mask);
                        index += literal.Value.Length;
                    }
                    else if (RaggedSegment.IsSingleCharacter(part))
                    {
                        index++;
                    }
                    else
                    {
                        break;
                    }

                    if (index >= CharacterCount)
                        break;
                }

                break;
        }
    }

    private static void ReadEnd(Segment segment, ref ulong characters, ref ulong mask)
    {
        switch (segment)
        {
            case LiteralSegment literal:
                SetText(CharacterCount - literal.Value.Length, literal.Value, literal.IgnoreCase, ref characters, ref mask);
                break;

            case EndsWithSegment endsWith:
                SetText(CharacterCount - endsWith.Value.Length, endsWith.Value, endsWith.IgnoreCase, ref characters, ref mask);
                break;

            case MatchAllEndsWithSegment endsWith:
                SetText(CharacterCount - endsWith.Suffix.Length, endsWith.Suffix, endsWith.IgnoreCase, ref characters, ref mask);
                break;

            case PathSuffixSegment { Segments: [.., var name] } pathSuffix:
                SetText(CharacterCount - name.Length, name, pathSuffix.IgnoreCase, ref characters, ref mask);
                break;

            case LastSegment last:
                ReadEnd(last.InnerSegment, ref characters, ref mask);
                break;

            case RaggedSegment ragged:
                var index = CharacterCount;
                for (var i = ragged._segments.Length - 1; i >= 0 && index > 0; i--)
                {
                    var part = ragged._segments[i];
                    if (part is LiteralSegment literal)
                    {
                        index -= literal.Value.Length;
                        SetText(index, literal.Value, literal.IgnoreCase, ref characters, ref mask);
                    }
                    else if (RaggedSegment.IsSingleCharacter(part))
                    {
                        index--;
                    }
                    else
                    {
                        if (part is EndsWithSegment endsWith)
                        {
                            SetText(index - endsWith.Value.Length, endsWith.Value, endsWith.IgnoreCase, ref characters, ref mask);
                        }

                        break;
                    }
                }

                break;
        }
    }

    /// <summary>Sets the characters of a text that starts at <paramref name="index"/>, ignoring the ones that are out of the range that is compared.</summary>
    public static void SetText(int index, string text, bool ignoreCase, ref ulong characters, ref ulong mask)
    {
        for (var i = Math.Max(0, -index); i < text.Length && index + i < CharacterCount; i++)
        {
            var characterMask = GetMask(text[i], ignoreCase);
            var position = index + i;
            var shift = 16 * (BitConverter.IsLittleEndian ? position : CharacterCount - 1 - position);
            characters |= (ulong)(text[i] & characterMask) << shift;
            mask |= (ulong)characterMask << shift;
        }
    }

    private static char GetMask(char value, bool ignoreCase)
    {
        if (!ignoreCase)
            return char.MaxValue;

        // Any character is accepted
        if (!char.IsAscii(value))
            return '\0';

        // The case of an ASCII letter is a single bit, and an ordinal comparison that ignores the case never makes an
        // ASCII character equal to another one that is not
        return char.IsAsciiLetter(value) ? (char)(char.MaxValue & ~0x20) : char.MaxValue;
    }

    /// <summary>A length that is not greater than the length of any path that the segments match, without a trailing separator.</summary>
    private static int GetMinimumLength(ReadOnlySpan<Segment> segments)
    {
        var result = 0;
        var separatorCount = -1;
        foreach (var segment in segments)
        {
            switch (segment)
            {
                // These segments can match without consuming anything, even the separator that precedes them
                case RecursiveMatchAllSegment or DirectoryContentSegment or PathOrContentSegment:
                    continue;

                case PathSuffixSegment pathSuffix:
                    separatorCount += pathSuffix.Segments.Length - 1;
                    foreach (var name in pathSuffix.Segments)
                    {
                        result += name.Length;
                    }

                    break;

                default:
                    result += RaggedSegment.GetMinimumLength(segment);
                    break;
            }

            separatorCount++;
        }

        return result + Math.Max(0, separatorCount);
    }

    /// <summary>The length of the longest path that the segments match, without a trailing separator, or <see cref="int.MaxValue"/> when there is no limit.</summary>
    private static int GetMaximumLength(ReadOnlySpan<Segment> segments)
    {
        // A separator between each segment
        var result = segments.Length - 1;
        foreach (var segment in segments)
        {
            if (segment is RaggedSegment ragged)
            {
                foreach (var part in ragged._segments)
                {
                    if (!TryAdd(part, ref result))
                        return int.MaxValue;
                }
            }
            else if (!TryAdd(segment, ref result))
            {
                return int.MaxValue;
            }
        }

        return result;

        static bool TryAdd(Segment segment, ref int length)
        {
            if (segment is LiteralSegment literal)
            {
                length += literal.Value.Length;
            }
            else if (RaggedSegment.IsSingleCharacter(segment))
            {
                length++;
            }
            else
            {
                return segment is EmptySegment;
            }

            return true;
        }
    }
}
