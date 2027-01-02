using System.Buffers;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Meziantou.Framework.Globbing.Internals.Segments;

namespace Meziantou.Framework.Globbing.Internals;

internal sealed class RaggedSegment : Segment
{
    // The number of 64-bit words of the memo, and of pending branches, that live on the stack
    private const int StackMemoWordCount = 64;
    private const int StackBranchCount = 32;

    internal readonly Segment[] _segments;
    private readonly int _minimumSegmentLength;
    private readonly char[]? _firstRequiredCharacters;
    private readonly Instruction[]? _program;

    // The number of instructions that the memo records, and that can leave a branch to try later
    private readonly int _memoizedInstructionCount;
    private readonly int _branchInstructionCount;
    private readonly bool _requiresLiteralLeadingDot;

    /// <param name="segments">The subsegments to match in order.</param>
    /// <param name="requiresLiteralLeadingDot">
    ///     Whether a path segment starting with a dot only matches when that dot is written in the pattern, rather
    ///     than matched by a wildcard. It is only needed when the segment starts with an alternation, as the
    ///     alternative that the path takes decides whether the dot is written.
    /// </param>
    public RaggedSegment(Segment[] segments, bool requiresLiteralLeadingDot)
    {
        _segments = segments;
        _requiresLiteralLeadingDot = requiresLiteralLeadingDot;
        _minimumSegmentLength = GetMinimumLength(segments);

        if (Array.Exists(segments, segment => segment is AlternationSegment))
        {
            var program = new List<Instruction>();
            var alternationEnds = new HashSet<int>();
            Compile(program, alternationEnds, segments);
            program.Add(new Instruction(InstructionKind.Match, segment: null, target: 0));
            AddStarSkips(program);
            _program = [.. program];

            for (var i = 0; i < _program.Length; i++)
            {
                var isStar = _program[i].Kind is InstructionKind.Star;
                if (isStar || alternationEnds.Contains(i))
                {
                    _program[i] = _program[i].WithMemoIndex(_memoizedInstructionCount);
                    _memoizedInstructionCount++;
                }

                if (isStar || _program[i].Kind is InstructionKind.Split)
                {
                    _branchInstructionCount++;
                }
            }
        }

        if (_segments.Length > 0)
        {
            _firstRequiredCharacters = GetLeadingCharacters(_segments);
        }
    }

    /// <summary>The characters the first character of the path segment must be one of, or <see langword="null"/> when the segment does not require any.</summary>
    internal char[]? FirstRequiredCharacters => _firstRequiredCharacters;

    /// <summary>Whether the subsegments hold an alternation, which may match the following subsegments in several ways.</summary>
    internal bool HasAlternation => _program is not null;

    public override bool IsMatch(ref PathReader pathReader)
    {
        if (pathReader.CurrentSegmentLength < _minimumSegmentLength)
            return false;

        if (_firstRequiredCharacters is not null)
        {
            if (pathReader.CurrentSegmentLength == 0)
                return false;

            if (Array.IndexOf(_firstRequiredCharacters, pathReader.CurrentText[0]) < 0)
                return false;
        }

        if (_program is null)
            return MatchWithoutAlternation(ref pathReader, _segments);

        var literalDotPending = _requiresLiteralLeadingDot && pathReader.CurrentSegmentLength > 0 && pathReader.CurrentText[0] == '.';
        return MatchProgram(ref pathReader, literalDotPending);
    }

    /// <summary>
    ///     Matches subsegments that hold no alternation. Each subsegment other than '*' matches in at most one way, and
    ///     the text it consumes ends further when it starts further. So a '*' only has to be retried while the
    ///     subsegments that follow it, up to the next '*', do not match: once they do, matching them at their first
    ///     position leaves the most text to the rest of the pattern, and the earlier '*' never has to grow again. Only
    ///     the last '*' is remembered, which makes the cost O(n·m) instead of exponential in the number of '*'.
    /// </summary>
    private static bool MatchWithoutAlternation(ref PathReader pathReader, ReadOnlySpan<Segment> patternSegments)
    {
        var current = pathReader;
        var index = 0;

        // The subsegment to restart from when the text that follows the last '*' does not match, and the position
        // of the text that this '*' consumes up to.
        var restartIndex = -1;
        var starReader = pathReader;
        while (true)
        {
            if (index == patternSegments.Length)
            {
                if (current.IsEndOfPath || current.IsPathSeparator())
                {
                    pathReader = current;
                    return true;
                }
            }
            else
            {
                var patternSegment = patternSegments[index];
                if (patternSegment is MatchAllSubSegment)
                {
                    restartIndex = index + 1;
                    starReader = current;
                    index++;
                    continue;
                }

                // The position does not have to be saved: when the subsegment does not match, the matcher stops or
                // restarts from the last '*'
                if (patternSegment.IsMatch(ref current))
                {
                    index++;
                    continue;
                }
            }

            // Let the last '*' consume one more character, and match what follows it again. The segments that search the
            // whole text that is left do not match from a further position either.
            if (restartIndex < 0 || starReader.IsEndOfCurrentSegment || (index < patternSegments.Length && patternSegments[index] is ContainsSegment or ConsumeSegmentUntilSegment))
                return false;

            starReader.ConsumeInSegment(1);
            current = starReader;
            index = restartIndex;

            // A '*' is preceded by a prefilter that skips to the next character the following subsegment can start with
            if (restartIndex >= 2 && patternSegments[restartIndex - 2] is ConsumeSegmentUntilSegment skip)
            {
                if (!skip.IsMatch(ref current))
                    return false;

                starReader = current;
            }
        }
    }

    /// <summary>
    ///     Matches subsegments that hold an alternation, compiled into a program of <see cref="Instruction"/>. The
    ///     matcher backtracks, but it records the (instruction, position) pairs that it tried: the result of a pair
    ///     only depends on the pair itself, so no pair is evaluated twice and the cost is polynomial. The branches to
    ///     try later are in a buffer rather than on the call stack, which a long pattern would overflow.
    /// </summary>
    /// <remarks>
    ///     Every instruction other than a '*' consumes a fixed length, so an instruction can only be reached twice at the
    ///     same position from two iterations of a '*' or from two alternatives. The memo only records the '*' and the
    ///     instructions that follow an alternation, as the other ones are then tried once per position too.
    /// </remarks>
    /// <param name="literalDotPending">
    ///     Whether the path segment starts with a dot that only a literal can consume. It only applies at position 0,
    ///     which a (instruction, position) pair already identifies, so it does not have to be part of the memo.
    /// </param>
    private bool MatchProgram(ref PathReader pathReader, bool literalDotPending)
    {
        Debug.Assert(_program is not null);

        var program = _program;
        var segmentLength = pathReader.CurrentSegmentLength;
        using var memo = new MatchMemo(_memoizedInstructionCount, segmentLength + 1, stackalloc ulong[StackMemoWordCount]);

        // An instruction leaves one branch at a time: it is only reached again once its branch is taken
        Branch[]? rentedBranches = null;
        var branches = _branchInstructionCount <= StackBranchCount ? stackalloc Branch[StackBranchCount] : (rentedBranches = ArrayPool<Branch>.Shared.Rent(_branchInstructionCount));
        var branchCount = 0;
        try
        {
            scoped var current = pathReader;
            var pc = 0;
            while (true)
            {
                if (TryRun(program, in memo, branches, ref branchCount, segmentLength, literalDotPending, ref current, pc))
                {
                    // The program only matches the whole segment
                    if (segmentLength > 0)
                    {
                        pathReader.ConsumeInSegment(segmentLength);
                    }

                    return true;
                }

                if (branchCount == 0)
                    return false;

                branchCount--;
                pc = branches[branchCount].InstructionIndex;
                current = pathReader;
                if (branches[branchCount].Position > 0)
                {
                    current.ConsumeInSegment(branches[branchCount].Position);
                }
            }
        }
        finally
        {
            if (rentedBranches is not null)
            {
                ArrayPool<Branch>.Shared.Return(rentedBranches);
            }
        }

        // Runs the program until it matches or fails, and adds the branches it does not take
        static bool TryRun(Instruction[] program, scoped in MatchMemo memo, scoped Span<Branch> branches, ref int branchCount, int segmentLength, bool literalDotPending, ref PathReader pathReader, int pc)
        {
            while (true)
            {
                var instruction = program[pc];
                var position = segmentLength - pathReader.CurrentSegmentLength;
                if (instruction.MemoIndex >= 0 && !memo.TryVisit(instruction.MemoIndex, position))
                    return false;

                var dotPending = position == 0 && literalDotPending;
                switch (instruction.Kind)
                {
                    case InstructionKind.Match:
                        return pathReader.IsEndOfPath || pathReader.IsPathSeparator();

                    case InstructionKind.Jump:
                        pc = instruction.Target;
                        continue;

                    case InstructionKind.Split:
                        branches[branchCount] = new Branch(instruction.Target, position);
                        branchCount++;
                        pc++;
                        continue;

                    case InstructionKind.Star:
                    {
                        // A wildcard never consumes the leading dot, even when it consumes nothing
                        if (dotPending)
                            return false;

                        if (!pathReader.IsEndOfCurrentSegment)
                        {
                            // The literal that follows cannot match before the next character it can start with, so
                            // the positions in between would only fail
                            var skippedLength = 0;
                            if (instruction.SkipCharacters is { } skipCharacters)
                            {
                                skippedLength = pathReader.CurrentSegment[1..].IndexOfAny(skipCharacters);
                            }

                            if (skippedLength >= 0)
                            {
                                branches[branchCount] = new Branch(pc, position + 1 + skippedLength);
                                branchCount++;
                            }
                        }

                        pc++;
                        continue;
                    }

                    default:
                    {
                        var segment = instruction.Segment!;
                        if (dotPending && segment is not LiteralSegment)
                            return false;

                        if (!segment.IsMatch(ref pathReader))
                            return false;

                        pc++;
                        continue;
                    }
                }
            }
        }
    }

    /// <param name="alternationEnds">Receives the index of the instruction that follows each alternation.</param>
    private static void Compile(List<Instruction> program, HashSet<int> alternationEnds, ReadOnlySpan<Segment> segments)
    {
        foreach (var segment in segments)
        {
            switch (segment)
            {
                case MatchAllSubSegment:
                    program.Add(new Instruction(InstructionKind.Star, segment: null, target: 0));
                    break;

                case AlternationSegment alternation:
                {
                    // Split(next alternative) Alternative Jump(end) ... LastAlternative
                    var jumps = new List<int>(alternation.Alternatives.Length);
                    for (var i = 0; i < alternation.Alternatives.Length; i++)
                    {
                        var isLast = i == alternation.Alternatives.Length - 1;
                        var split = -1;
                        if (!isLast)
                        {
                            split = program.Count;
                            program.Add(default);
                        }

                        Compile(program, alternationEnds, alternation.Alternatives[i]);

                        if (!isLast)
                        {
                            jumps.Add(program.Count);
                            program.Add(default);
                            program[split] = new Instruction(InstructionKind.Split, segment: null, target: program.Count);
                        }
                    }

                    foreach (var jump in jumps)
                    {
                        program[jump] = new Instruction(InstructionKind.Jump, segment: null, target: program.Count);
                    }

                    alternationEnds.Add(program.Count);
                    break;
                }

                default:
                    program.Add(new Instruction(InstructionKind.Segment, segment, target: 0));
                    break;
            }
        }
    }

    // A '*' followed by a literal, such as '*.{cs,vb}', only has to retry the literal where its first character is
    private static void AddStarSkips(List<Instruction> program)
    {
        for (var i = 0; i < program.Count - 1; i++)
        {
            if (program[i].Kind is InstructionKind.Star
                && program[i + 1] is { Kind: InstructionKind.Segment, Segment: LiteralSegment { Value.Length: > 0 } literal }
                && IgnoreCaseExpansion.TryExpand([literal.Value[0]], literal.IgnoreCase, out var characters))
            {
                program[i] = new Instruction(InstructionKind.Star, segment: null, target: 0, SearchValues.Create(characters));
            }
        }
    }

    internal static int GetMinimumLength(ReadOnlySpan<Segment> segments)
    {
        var result = 0;
        foreach (var segment in segments)
        {
            result += GetMinimumLength(segment);
        }

        return result;
    }

    internal static int GetMinimumLength(Segment segment)
    {
        return segment switch
        {
            LiteralSegment literal => literal.Value.Length,
            AlternationSegment alternation => GetMinimumAlternationLength(alternation.Alternatives),
            StartsWithSegment startsWith => startsWith.Value.Length,
            EndsWithSegment endsWith => endsWith.Value.Length,
            ContainsSegment contains => contains.Value.Length,
            MatchAllEndsWithSegment endsWith => endsWith.Suffix.Length,
            LastSegment last => GetMinimumLength(last.InnerSegment),
            RaggedSegment ragged => ragged._minimumSegmentLength,

            _ => IsSingleCharacter(segment) ? 1 : 0,
        };

        static int GetMinimumAlternationLength(Segment[][] alternatives)
        {
            var minLength = int.MaxValue;
            foreach (var alternative in alternatives)
            {
                minLength = Math.Min(minLength, GetMinimumLength(alternative));
            }

            return minLength == int.MaxValue ? 0 : minLength;
        }
    }

    /// <summary>Whether the segment always matches exactly one character.</summary>
    internal static bool IsSingleCharacter(Segment segment)
    {
        return segment is MatchAnyCharacterSegment or MatchAnyTextCharacterSegment
            or CharacterSetSegment or CharacterSetInverseSegment
            or CharacterRangeSegment or CharacterRangeInverseSegment
            or CharacterRangeIgnoreCaseSegment or CharacterRangeIgnoreCaseInverseSegment
            or CharacterClassSegment or OrSegment;
    }

    /// <summary>
    ///     Returns the characters that the text matched by <paramref name="segments"/> must start with, expanded for
    ///     the case when it is ignored, or <see langword="null"/> when they cannot be enumerated exactly.
    /// </summary>
    internal static char[]? GetLeadingCharacters(ReadOnlySpan<Segment> segments)
    {
        if (segments.IsEmpty)
            return null;

        switch (segments[0])
        {
            case LiteralSegment literal when literal.Value.Length > 0:
                return CreateCharacterSet([literal.Value[0]], literal.IgnoreCase);

            case CharacterSetSegment set:
                return CreateCharacterSet(set.Set.AsSpan(), set.IgnoreCase);

            case CharacterRangeSegment range when range.Range.Length <= 8:
                return range.Range.EnumerateCharacters();

            case AlternationSegment alternation:
            {
                var result = new HashSet<char>();
                foreach (var alternative in alternation.Alternatives)
                {
                    // An empty alternative consumes nothing, so the segment does not require any first character.
                    var characters = GetLeadingCharacters(alternative);
                    if (characters is null)
                        return null;

                    result.UnionWith(characters);
                }

                return result.Count == 0 ? null : [.. result];
            }
        }

        return null;

        static char[]? CreateCharacterSet(ReadOnlySpan<char> characters, bool ignoreCase)
        {
            return IgnoreCaseExpansion.TryExpand(characters, ignoreCase, out var result) ? result : null;
        }
    }

    public override void AppendPattern(ref ValueStringBuilder sb, GlobDialect dialect)
    {
        foreach (var item in _segments)
        {
            item.AppendPattern(ref sb, dialect);
        }
    }

    public override string ToString() => ToString(GlobDialect.Standard);

    private enum InstructionKind
    {
        Segment,
        Star,
        Split,
        Jump,
        Match,
    }

    /// <summary>
    ///     An instruction of the alternation matcher. <see cref="InstructionKind.Split"/> tries the next instruction,
    ///     then <see cref="Target"/>. <see cref="InstructionKind.Star"/> tries the next instruction, then consumes
    ///     one character and tries again.
    /// </summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly struct Instruction
    {
        public Instruction(InstructionKind kind, Segment? segment, int target, SearchValues<char>? skipCharacters = null, int memoIndex = -1)
        {
            Kind = kind;
            Segment = segment;
            Target = target;
            SkipCharacters = skipCharacters;
            MemoIndex = memoIndex;
        }

        public InstructionKind Kind { get; }
        public Segment? Segment { get; }
        public int Target { get; }

        /// <summary>For a <see cref="InstructionKind.Star"/>, the characters the next instruction can start with, or <see langword="null"/> when any can.</summary>
        public SearchValues<char>? SkipCharacters { get; }

        /// <summary>The index of the instruction in the memo, or -1 when it is never reached twice at the same position.</summary>
        public int MemoIndex { get; }

        public Instruction WithMemoIndex(int memoIndex) => new(Kind, Segment, Target, SkipCharacters, memoIndex);
    }

    /// <summary>An instruction to run from a position of the path segment when the current attempt fails.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Branch(int InstructionIndex, int Position);
}
