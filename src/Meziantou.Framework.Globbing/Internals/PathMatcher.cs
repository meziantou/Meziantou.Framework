using System.Diagnostics;
using System.Runtime.InteropServices;
using Meziantou.Framework.Globbing.Internals.Segments;

namespace Meziantou.Framework.Globbing.Internals;

/// <summary>
///     Matches a whole path without reading its segments one by one, for the patterns made of segments of a fixed
///     length, such as "src/project?/file[0-9].cs", that may end with "*suffix", "**/*suffix", or a name after a '**', such
///     as "**/file?.cs". The name can also be made of literals and '*', such as "a*b*.c".
/// </summary>
/// <remarks>
///     The path must have been accepted by <see cref="PathPrefilter.CanMatchPath"/>, and it must not end with a separator.
/// </remarks>
internal sealed class PathMatcher
{
    /// <summary>Stands for a pattern that needs the matcher that reads the segments of the path.</summary>
    public static PathMatcher Unsupported { get; } = new(head: null, TailKind.None, name: null, wildcards: null, suffix: null, StringComparison.Ordinal, rejectLeadingDot: false, slashSeparatorOnly: false);

    // The start of the path, up to the separator before the tail, or the whole path when there is no tail
    private readonly FixedPattern? _head;
    private readonly TailKind _tailKind;
    private readonly FixedPattern? _name;
    private readonly WildcardPattern? _wildcards;

    // Null when PathPrefilter already compares the whole suffix
    private readonly string? _suffix;
    private readonly int _suffixLength;
    private readonly StringComparison _comparison;
    private readonly bool _rejectLeadingDot;
    private readonly bool _slashSeparatorOnly;

    private PathMatcher(FixedPattern? head, TailKind tailKind, FixedPattern? name, WildcardPattern? wildcards, string? suffix, StringComparison comparison, bool rejectLeadingDot, bool slashSeparatorOnly)
    {
        _head = head;
        _tailKind = tailKind;
        _name = name;
        _wildcards = wildcards;
        _suffix = suffix is not null && PathPrefilter.IsExactEnd(suffix, comparison is StringComparison.OrdinalIgnoreCase) ? null : suffix;
        _suffixLength = suffix?.Length ?? 0;
        _comparison = comparison;
        _rejectLeadingDot = rejectLeadingDot;
        _slashSeparatorOnly = slashSeparatorOnly;
    }

    public static PathMatcher Create(ReadOnlySpan<Segment> segments, ReadOnlySpan<bool> matchLeadingDot, bool slashSeparatorOnly)
    {
        var last = segments[^1];
        var lastMatchLeadingDot = matchLeadingDot[^1];
        var tailKind = TailKind.None;
        FixedPattern? name = null;
        WildcardPattern? wildcards = null;
        string? suffix = null;
        var ignoreCase = false;
        switch (last)
        {
            case EndsWithSegment endsWith:
                tailKind = TailKind.SegmentSuffix;
                suffix = endsWith.Value;
                ignoreCase = endsWith.IgnoreCase;
                break;

            case MatchAllEndsWithSegment endsWith when endsWith.RejectLeadingDot != lastMatchLeadingDot:
                tailKind = TailKind.PathSuffix;
                suffix = endsWith.Suffix;
                ignoreCase = endsWith.IgnoreCase;
                break;

            // The name follows the '**', which checks the leading dots of all the segments
            case LastSegment lastSegment when lastSegment.RejectLeadingDot != lastMatchLeadingDot:
                tailKind = TailKind.Name;
                name = FixedPattern.TryCreate([lastSegment.InnerSegment], [true], endsWithSeparator: false, alignEnd: true, slashSeparatorOnly);
                if (name is null)
                {
                    tailKind = TailKind.PathWildcards;
                    wildcards = WildcardPattern.TryCreate(lastSegment.InnerSegment);
                    if (wildcards is null)
                        return Unsupported;
                }

                break;

            default:
                wildcards = WildcardPattern.TryCreate(last);
                if (wildcards is not null)
                {
                    tailKind = TailKind.SegmentWildcards;
                }

                break;
        }

        FixedPattern? head = null;
        if (tailKind is TailKind.None)
        {
            head = FixedPattern.TryCreate(segments, matchLeadingDot, endsWithSeparator: false, alignEnd: false, slashSeparatorOnly);
            if (head is null)
                return Unsupported;
        }
        else if (segments.Length > 1)
        {
            head = FixedPattern.TryCreate(segments[..^1], matchLeadingDot[..^1], endsWithSeparator: true, alignEnd: false, slashSeparatorOnly);
            if (head is null)
                return Unsupported;
        }

        return new PathMatcher(head, tailKind, name, wildcards, suffix, ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal, rejectLeadingDot: !lastMatchLeadingDot, slashSeparatorOnly);
    }

    public bool IsMatch(ReadOnlySpan<char> path)
    {
        Debug.Assert(path.Length >= PathPrefilter.CharacterCount);

        if (_head is not null)
        {
            // Without a tail, the pattern has a single length, which the prefilter compares
            Debug.Assert(_tailKind is not TailKind.None || path.Length == _head.Length);
            if (path.Length < _head.Length || !_head.IsMatch(path))
                return false;

            if (_tailKind is TailKind.None)
                return true;

            path = path[_head.Length..];
        }

        if (_tailKind is TailKind.Name)
        {
            Debug.Assert(_name is not null);
            if (path.Length < _name.Length)
                return false;

            if (path.Length > _name.Length && !PathReader.IsSeparator(path[^(_name.Length + 1)], _slashSeparatorOnly))
                return false;

            return _name.IsMatchEnd(path) && !(_rejectLeadingDot && PathReader.HasSegmentStartingWithDot(path, _slashSeparatorOnly));
        }

        if (_wildcards is not null)
        {
            if (_tailKind is TailKind.SegmentWildcards)
                return !path.IsEmpty && !(_rejectLeadingDot && path[0] == '.') && PathReader.IndexOfSeparator(path, _slashSeparatorOnly) < 0 && _wildcards.IsMatch(path);

            // The path does not end with a separator, so the name is not empty when the path is not
            return !path.IsEmpty
                && _wildcards.IsMatch(path[(PathReader.LastIndexOfSeparator(path, _slashSeparatorOnly) + 1)..])
                && !(_rejectLeadingDot && PathReader.HasSegmentStartingWithDot(path, _slashSeparatorOnly));
        }

        if (path.Length < _suffixLength || (_suffix is not null && !path.EndsWith(_suffix, _comparison)))
            return false;

        if (_tailKind is TailKind.PathSuffix)
            return !path.IsEmpty && !(_rejectLeadingDot && PathReader.HasSegmentStartingWithDot(path, _slashSeparatorOnly));

        return !path.IsEmpty && !(_rejectLeadingDot && path[0] == '.') && PathReader.IndexOfSeparator(path, _slashSeparatorOnly) < 0;
    }

    private enum TailKind
    {
        None,

        /// <summary>"*suffix": a single segment that ends with the suffix.</summary>
        SegmentSuffix,

        /// <summary>"**/*suffix": any number of segments, the last of which ends with the suffix.</summary>
        PathSuffix,

        /// <summary>"**/name": any number of segments, the last of which is the name.</summary>
        Name,

        /// <summary>"a*b*c": a single segment made of literals and '*'.</summary>
        SegmentWildcards,

        /// <summary>"**/a*b*c": any number of segments, the last of which is made of literals and '*'.</summary>
        PathWildcards,
    }

    /// <summary>
    ///     Matches a name with literals separated by '*'. The first position of a literal that follows a '*' leaves the most
    ///     text to the rest of the pattern, so no other position has to be tried.
    /// </summary>
    private sealed class WildcardPattern
    {
        // The literal before the first '*' and the one after the last '*' may be empty
        private readonly string _start;
        private readonly string[] _middle;
        private readonly string _end;

        private WildcardPattern(string start, string[] middle, string end)
        {
            _start = start;
            _middle = middle;
            _end = end;
        }

        /// <returns><see langword="null"/> when the segment is not made of literals and at least one '*', or ignores the case.</returns>
        public static WildcardPattern? TryCreate(Segment segment)
        {
            ReadOnlySpan<Segment> parts = segment is RaggedSegment ragged ? ragged._segments : [segment];
            var start = "";
            var middle = new List<string>();
            var end = "";
            var hasWildcard = false;
            var isAfterWildcard = false;
            for (var i = 0; i < parts.Length; i++)
            {
                var isLast = i == parts.Length - 1;
                switch (parts[i])
                {
                    // It only skips the text that the next '*' matches
                    case ConsumeSegmentUntilSegment:
                        break;

                    case MatchAllSubSegment:
                        hasWildcard = true;
                        isAfterWildcard = true;
                        break;

                    case LiteralSegment { IgnoreCase: false } literal when i == 0:
                        start = literal.Value;
                        break;

                    case LiteralSegment { IgnoreCase: false } literal when isAfterWildcard && !isLast:
                        middle.Add(literal.Value);
                        isAfterWildcard = false;
                        break;

                    case StartsWithSegment { IgnoreCase: false } startsWith when parts.Length == 1:
                        start = startsWith.Value;
                        hasWildcard = true;
                        break;

                    case ContainsSegment { IgnoreCase: false } contains when isLast:
                        middle.Add(contains.Value);
                        hasWildcard = true;
                        break;

                    case EndsWithSegment { IgnoreCase: false } endsWith when isLast:
                        end = endsWith.Value;
                        hasWildcard = true;
                        break;

                    case MatchAllEndOfSegment when isLast:
                        hasWildcard = true;
                        break;

                    default:
                        return null;
                }
            }

            return hasWildcard ? new WildcardPattern(start, [.. middle], end) : null;
        }

        public bool IsMatch(ReadOnlySpan<char> name)
        {
            if (!name.StartsWith(_start, StringComparison.Ordinal))
                return false;

            name = name[_start.Length..];
            if (!name.EndsWith(_end, StringComparison.Ordinal))
                return false;

            name = name[..^_end.Length];
            foreach (var literal in _middle)
            {
                var index = name.IndexOf(literal, StringComparison.Ordinal);
                if (index < 0)
                    return false;

                name = name[(index + literal.Length)..];
            }

            return true;
        }
    }

    /// <summary>
    ///     Compares a text with characters, 4 at a time. The characters that are not known, such as the one that a '?'
    ///     matches, are ignored by this comparison, and checked one by one after it.
    /// </summary>
    private sealed class FixedPattern
    {
        private const int BlockLength = PathPrefilter.CharacterCount;

        // The pattern is at least as long as a block: the characters added to a shorter one are ignored
        private readonly int _paddedLength;
        private readonly Block[] _blocks;
        private readonly CharacterCheck[] _checks;
        private readonly bool _slashSeparatorOnly;

        private FixedPattern(int length, int paddedLength, Block[] blocks, CharacterCheck[] checks, bool slashSeparatorOnly)
        {
            Length = length;
            _paddedLength = paddedLength;
            _blocks = blocks;
            _checks = checks;
            _slashSeparatorOnly = slashSeparatorOnly;
        }

        public int Length { get; }

        /// <param name="alignEnd">Whether the pattern is compared with the end of a text, instead of its start.</param>
        /// <returns><see langword="null"/> when one of the segments does not have a fixed length, or cannot be compared this way.</returns>
        public static FixedPattern? TryCreate(ReadOnlySpan<Segment> segments, ReadOnlySpan<bool> matchLeadingDot, bool endsWithSeparator, bool alignEnd, bool slashSeparatorOnly)
        {
            var separatorCount = segments.Length - (endsWithSeparator ? 0 : 1);
            var length = separatorCount;
            var checkCount = PathReader.IsSlashTheOnlySeparator(slashSeparatorOnly) ? 0 : separatorCount;
            foreach (var segment in segments)
            {
                ReadOnlySpan<Segment> parts = segment is RaggedSegment ragged ? ragged._segments : [segment];
                foreach (var part in parts)
                {
                    if (part is LiteralSegment { Value.Length: > 0 } literal)
                    {
                        if (!CanCompare(literal, slashSeparatorOnly))
                            return null;

                        length += literal.Value.Length;
                    }
                    else if (part is MatchAnyCharacterSegment or CharacterRangeSegment or CharacterSetSegment)
                    {
                        length++;
                        checkCount++;
                    }
                    else
                    {
                        return null;
                    }
                }
            }

            var paddedLength = Math.Max(length, BlockLength);
            var blocks = new Block[(paddedLength + BlockLength - 1) / BlockLength];
            var checks = checkCount == 0 ? [] : new CharacterCheck[checkCount];
            var checkIndex = 0;
            var position = alignEnd ? paddedLength - length : 0;
            for (var i = 0; i < segments.Length; i++)
            {
                var segment = segments[i];
                ReadOnlySpan<Segment> parts = segment is RaggedSegment ragged ? ragged._segments : [segment];
                var isSegmentStart = true;
                foreach (var part in parts)
                {
                    var rejectDot = isSegmentStart && !matchLeadingDot[i];
                    isSegmentStart = false;
                    if (part is LiteralSegment literal)
                    {
                        if (rejectDot && literal.Value[0] == '.')
                            return null;

                        SetText(blocks, paddedLength, position, literal.Value, literal.IgnoreCase);
                        position += literal.Value.Length;
                    }
                    else
                    {
                        checks[checkIndex] = new CharacterCheck(position, part, rejectDot);
                        checkIndex++;
                        position++;
                    }
                }

                if (i < segments.Length - 1 || endsWithSeparator)
                {
                    if (PathReader.IsSlashTheOnlySeparator(slashSeparatorOnly))
                    {
                        SetText(blocks, paddedLength, position, "/", ignoreCase: false);
                    }
                    else
                    {
                        checks[checkIndex] = new CharacterCheck(position, segment: null, rejectDot: false);
                        checkIndex++;
                    }

                    position++;
                }
            }

            return new FixedPattern(length, paddedLength, blocks, checks, slashSeparatorOnly);
        }

        // An escaped '\' is an ordinary character of the pattern but a separator of the paths on Windows: the literal never
        // matches. The case of the characters that are not ASCII is not a single bit.
        private static bool CanCompare(LiteralSegment literal, bool slashSeparatorOnly)
        {
            return PathReader.IndexOfSeparator(literal.Value, slashSeparatorOnly) < 0 && (!literal.IgnoreCase || Ascii.IsValid(literal.Value));
        }

        private static int GetBlockStart(int index, int paddedLength) => Math.Min(index * BlockLength, paddedLength - BlockLength);

        // The last block overlaps the previous one when the length is not a multiple of the length of a block
        private static void SetText(Block[] blocks, int paddedLength, int position, string text, bool ignoreCase)
        {
            for (var i = position / BlockLength; i < blocks.Length; i++)
            {
                var index = position - GetBlockStart(i, paddedLength);
                if (index + text.Length <= 0)
                    break;

                PathPrefilter.SetText(index, text, ignoreCase, ref blocks[i].Characters, ref blocks[i].Mask);
            }
        }

        /// <summary>Whether the start of a path, which is at least as long as a block, matches.</summary>
        public bool IsMatch(ReadOnlySpan<char> path) => IsMatchCore(path[.._paddedLength]);

        /// <summary>Whether the end of a text matches.</summary>
        public bool IsMatchEnd(ReadOnlySpan<char> text) => text.Length >= _paddedLength ? IsMatchCore(text[^_paddedLength..]) : IsMatchShortEnd(text);

        // The text is the rest of the path, which can be shorter than a block
        private bool IsMatchShortEnd(ReadOnlySpan<char> text)
        {
            Debug.Assert(_paddedLength == BlockLength);
            Span<char> buffer = ['\0', '\0', '\0', '\0'];
            text.CopyTo(buffer[^text.Length..]);
            return IsMatchCore(buffer);
        }

        private bool IsMatchCore(ReadOnlySpan<char> text)
        {
            var blocks = _blocks;
            for (var i = 0; i < blocks.Length; i++)
            {
                if (((PathPrefilter.Read(text[GetBlockStart(i, text.Length)..]) ^ blocks[i].Characters) & blocks[i].Mask) != 0)
                    return false;
            }

            foreach (ref readonly var check in _checks.AsSpan())
            {
                if (!check.IsMatch(text[check.Position], _slashSeparatorOnly))
                    return false;
            }

            return true;
        }

        [StructLayout(LayoutKind.Auto)]
        private struct Block
        {
            public ulong Characters;
            public ulong Mask;
        }
    }

    /// <summary>A character of a <see cref="FixedPattern"/> that is a separator, or that matches one of several characters.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly struct CharacterCheck
    {
        private readonly bool _isSeparator;
        private readonly bool _rejectDot;
        private readonly CharacterRange _range;
        private readonly CharacterSetSegment? _set;

        /// <param name="segment">The segment that matches the character, or <see langword="null"/> for a separator.</param>
        public CharacterCheck(int position, Segment? segment, bool rejectDot)
        {
            Position = position;
            _isSeparator = segment is null;
            _rejectDot = rejectDot;
            _range = segment is CharacterRangeSegment range ? range.Range : new CharacterRange(char.MinValue, char.MaxValue);
            _set = segment as CharacterSetSegment;
        }

        public int Position { get; }

        public bool IsMatch(char value, bool slashSeparatorOnly)
        {
            // No segment holds a separator, even when the range or the set does
            if (PathReader.IsSeparator(value, slashSeparatorOnly))
                return _isSeparator;

            return !_isSeparator && _range.IsInRange(value) && !(_rejectDot && value == '.') && (_set is null || _set.IsInSet(value));
        }
    }
}
