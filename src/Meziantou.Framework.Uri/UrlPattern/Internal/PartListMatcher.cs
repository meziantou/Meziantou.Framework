using System.Buffers;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.UrlPatternInternal;

/// <summary>
/// Matches the parts of a component that has no custom regular expression, in a time proportional to the length of the
/// input multiplied by the size of the pattern.
/// </summary>
/// <remarks>
/// <para>
/// The regular expression that the spec generates for a component can take an exponential time to reject an input
/// (<c>{a:x}+</c>), or a polynomial time of a high degree (<c>*a*a*a*a</c>), because it tries the same thing at the same
/// position again and again. This class explores the same alternatives in the same order, so it finds the same match with
/// the same groups, but it remembers the alternatives that failed: what follows an alternative only depends on the
/// position in the input, so an alternative that failed at a position always fails there.
/// </para>
/// <para>
/// The regular expressions of .NET are faster for the patterns that do not backtrack much, so this class is only used
/// for the other ones: see <see cref="IsRequired"/>.
/// </para>
/// </remarks>
internal sealed class PartListMatcher
{
    private const int StackBufferLength = 128;

    // Beyond this number of optional parts, trying each of them with and without its text costs more than remembering the failures
    private const int MaxOptionalParts = 2;

    private readonly Instruction[] _instructions;
    private readonly int _splitCount;
    private readonly int _groupCount;
    private readonly char? _delimiter;
    private readonly StringComparison _comparison;

    private PartListMatcher(Instruction[] instructions, int splitCount, int groupCount, char? delimiter, StringComparison comparison)
    {
        _instructions = instructions;
        _splitCount = splitCount;
        _groupCount = groupCount;
        _delimiter = delimiter;
        _comparison = comparison;
    }

    private enum OpCode
    {
        /// <summary>Matches <see cref="Instruction.Text"/>.</summary>
        Text,

        /// <summary>Matches a character other than a line feed, as <c>.</c> does.</summary>
        AnyExceptLineFeed,

        /// <summary>Matches a character other than the delimiter.</summary>
        AnyExceptDelimiter,

        /// <summary>Saves the position as the bound <see cref="Instruction.Index"/> of the groups.</summary>
        Save,

        /// <summary>Continues with the next instruction, then with <see cref="Instruction.Target"/> if it fails.</summary>
        SplitNextFirst,

        /// <summary>Continues with <see cref="Instruction.Target"/>, then with the next instruction if it fails.</summary>
        SplitTargetFirst,

        /// <summary>Continues with <see cref="Instruction.Target"/>.</summary>
        Jump,

        /// <summary>Succeeds at the end of the input.</summary>
        End,
    }

    /// <summary>Determines whether the regular expression of the parts could backtrack a lot, so that they need this class.</summary>
    /// <remarks>
    /// The time of the regular expression is reasonable when at most one part can end at several positions, and the other
    /// ones are fixed texts and whole segments (<c>/:id</c>), which end at the next delimiter.
    /// </remarks>
    public static bool IsRequired(List<Part> partList, PatternOptions options)
    {
        // The application is responsible for its own regular expressions
        if (partList.Exists(part => part.Type is PartType.Regexp))
            return false;

        var delimiter = GetDelimiter(options);
        var freeParts = 0;
        var optionalParts = 0;
        for (var i = 0; i < partList.Count; i++)
        {
            var part = partList[i];
            var isRepeated = part.Modifier is PartModifier.OneOrMore or PartModifier.ZeroOrMore;
            if (part.Modifier is PartModifier.Optional)
            {
                optionalParts++;
            }

            if (part.Type is PartType.FixedText)
            {
                if (isRepeated)
                {
                    freeParts++;
                }

                continue;
            }

            if (isRepeated && (part.Prefix.Length > 0 || part.Suffix.Length > 0))
            {
                // The values are separated by the suffix and the prefix. They cannot contain the separator only when it
                // starts with the delimiter; otherwise, there are several ways to split the same text into values
                var separatorStart = part.Suffix.Length > 0 ? part.Suffix[0] : part.Prefix[0];
                if (part.Type is not PartType.SegmentWildcard || separatorStart != delimiter)
                    return true;
            }

            var isWholeSegment = part.Type is PartType.SegmentWildcard && !isRepeated && delimiter is not null && StartsAfterDelimiter(partList, i, delimiter.Value) && EndsBeforeDelimiter(partList, i, delimiter.Value);

            // A final wildcard takes the end of the input at once
            var isFinalWildcard = part.Type is PartType.FullWildcard && !isRepeated && i == partList.Count - 1 && part.Suffix.Length is 0;
            if (!isWholeSegment && !isFinalWildcard)
            {
                freeParts++;
            }
        }

        return freeParts > 1 || optionalParts > MaxOptionalParts;
    }

    /// <summary>Creates a matcher.</summary>
    /// <param name="partList">The parts of the component, without any <see cref="PartType.Regexp"/> part.</param>
    /// <param name="options">The options of the component.</param>
    public static PartListMatcher Create(List<Part> partList, PatternOptions options)
    {
        var instructions = new List<Instruction>();
        var splitCount = 0;
        var groupCount = 0;
        foreach (var part in partList)
        {
            if (part.Type is PartType.FixedText)
            {
                AppendFixedText(part);
            }
            else
            {
                AppendGroup(part);
            }
        }

        instructions.Add(new Instruction(OpCode.End));

        // The components are canonicalized to ASCII, for which the ordinal comparison is the one of the regular expressions
        var comparison = options.IgnoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return new PartListMatcher([.. instructions], splitCount, groupCount, GetDelimiter(options), comparison);

        void AppendFixedText(Part part)
        {
            // Repeating an empty text matches nothing more
            if (part.Value.Length is 0)
                return;

            var start = instructions.Count;
            if (part.Modifier is PartModifier.Optional or PartModifier.ZeroOrMore)
            {
                AppendSplit(OpCode.SplitNextFirst);
            }

            AppendText(part.Value);
            if (part.Modifier is PartModifier.ZeroOrMore)
            {
                instructions.Add(new Instruction(OpCode.Jump) { Target = start });
            }
            else if (part.Modifier is PartModifier.OneOrMore)
            {
                AppendSplit(OpCode.SplitTargetFirst, start);
            }

            if (part.Modifier is PartModifier.Optional or PartModifier.ZeroOrMore)
            {
                SetTargetToNextInstruction(start);
            }
        }

        void AppendGroup(Part part)
        {
            var group = groupCount++;
            var isRepeated = part.Modifier is PartModifier.OneOrMore or PartModifier.ZeroOrMore;
            if (isRepeated && part.Prefix.Length is 0 && part.Suffix.Length is 0)
            {
                // Without any separator, a repeated wildcard is a longer wildcard, which is greedy
                AppendSave(2 * group);
                AppendWildcard(part.Type, isOptional: part.Type is PartType.FullWildcard || part.Modifier is PartModifier.ZeroOrMore, isGreedy: true);
                AppendSave((2 * group) + 1);
                return;
            }

            var start = instructions.Count;
            var isOptional = part.Modifier is PartModifier.Optional or PartModifier.ZeroOrMore;
            if (isOptional)
            {
                AppendSplit(OpCode.SplitNextFirst);
            }

            AppendText(part.Prefix);
            AppendSave(2 * group);
            AppendValue(part.Type);
            if (isRepeated)
            {
                var loop = instructions.Count;
                AppendSplit(OpCode.SplitNextFirst);
                AppendText(part.Suffix);
                AppendText(part.Prefix);
                AppendValue(part.Type);
                instructions.Add(new Instruction(OpCode.Jump) { Target = loop });
                SetTargetToNextInstruction(loop);
            }

            AppendSave((2 * group) + 1);
            AppendText(part.Suffix);
            if (isOptional)
            {
                SetTargetToNextInstruction(start);
            }
        }

        // A full wildcard is ".*", and a segment wildcard is "[^/]+?"
        void AppendValue(PartType type) => AppendWildcard(type, isOptional: type is PartType.FullWildcard, isGreedy: type is PartType.FullWildcard);

        void AppendWildcard(PartType type, bool isOptional, bool isGreedy)
        {
            var start = instructions.Count;
            if (isOptional)
            {
                AppendSplit(OpCode.SplitNextFirst);
            }

            instructions.Add(new Instruction(type is PartType.FullWildcard ? OpCode.AnyExceptLineFeed : OpCode.AnyExceptDelimiter));
            if (isOptional)
            {
                instructions.Add(new Instruction(OpCode.Jump) { Target = start });
                SetTargetToNextInstruction(start);
            }
            else
            {
                AppendSplit(isGreedy ? OpCode.SplitTargetFirst : OpCode.SplitNextFirst, start);
            }
        }

        void AppendText(string text)
        {
            if (text.Length > 0)
            {
                instructions.Add(new Instruction(OpCode.Text) { Text = text });
            }
        }

        void AppendSave(int index) => instructions.Add(new Instruction(OpCode.Save) { Index = index });

        void AppendSplit(OpCode code, int target = -1)
        {
            instructions.Add(new Instruction(code) { Index = splitCount, Target = target });
            splitCount++;
        }

        void SetTargetToNextInstruction(int index) => instructions[index] = instructions[index] with { Target = instructions.Count };
    }

    /// <summary>Gets whether the whole input matches the parts.</summary>
    public bool IsMatch(string input) => Run(input, captures: null);

    /// <summary>Matches the whole input, and gets the groups.</summary>
    public bool TryMatch(string input, out UrlPatternComponentMatch match)
    {
        var captures = new int[2 * _groupCount];
        captures.AsSpan().Fill(-1);
        if (!Run(input, captures))
        {
            match = default;
            return false;
        }

        match = new UrlPatternComponentMatch(input, captures);
        return true;
    }

    private bool Run(string input, int[]? captures)
    {
        // One bit for each split and each position: whether the split was already reached at this position
        var visitedLength = checked((int)((((long)_splitCount * (input.Length + 1)) + 31) / 32));
        int[]? rentedVisited = null;
        Span<int> visited = visitedLength <= StackBufferLength
            ? stackalloc int[StackBufferLength]
            : (rentedVisited = ArrayPool<int>.Shared.Rent(visitedLength));
        visited = visited[..visitedLength];
        visited.Clear();

        // The alternatives to try when the current one fails, as pairs of an instruction and a position. When the first
        // value is negative, the pair restores a bound of a group instead: the complement of its index, and its value
        var stack = new AlternativeStack(stackalloc int[StackBufferLength]);
        try
        {
            var instructionIndex = 0;
            var position = 0;
            while (true)
            {
                ref readonly var instruction = ref _instructions[instructionIndex];
                bool success;
                switch (instruction.Code)
                {
                    case OpCode.Text:
                        success = input.AsSpan(position).StartsWith(instruction.Text, _comparison);
                        position += instruction.Text!.Length;
                        instructionIndex++;
                        break;

                    case OpCode.AnyExceptLineFeed:
                        success = position < input.Length && input[position] is not '\n';
                        position++;
                        instructionIndex++;
                        break;

                    case OpCode.AnyExceptDelimiter:
                        success = position < input.Length && input[position] != _delimiter;
                        position++;
                        instructionIndex++;
                        break;

                    case OpCode.Save:
                        success = true;
                        if (captures is not null)
                        {
                            stack.Push(~instruction.Index, captures[instruction.Index]);
                            captures[instruction.Index] = position;
                        }

                        instructionIndex++;
                        break;

                    case OpCode.SplitNextFirst or OpCode.SplitTargetFirst:
                        var bit = ((long)instruction.Index * (input.Length + 1)) + position;
                        ref var bits = ref visited[(int)(bit / 32)];
                        var mask = 1 << (int)(bit % 32);
                        success = (bits & mask) is 0;
                        if (success)
                        {
                            bits |= mask;
                            var isNextFirst = instruction.Code is OpCode.SplitNextFirst;
                            stack.Push(isNextFirst ? instruction.Target : instructionIndex + 1, position);
                            instructionIndex = isNextFirst ? instructionIndex + 1 : instruction.Target;
                        }

                        break;

                    case OpCode.Jump:
                        success = true;
                        instructionIndex = instruction.Target;
                        break;

                    default:
                        if (position == input.Length)
                            return true;

                        success = false;
                        break;
                }

                if (success)
                    continue;

                while (true)
                {
                    if (!stack.TryPop(out instructionIndex, out position))
                        return false;

                    if (instructionIndex >= 0)
                        break;

                    captures![~instructionIndex] = position;
                }
            }
        }
        finally
        {
            stack.Dispose();
            if (rentedVisited is not null)
            {
                ArrayPool<int>.Shared.Return(rentedVisited);
            }
        }
    }

    private static char? GetDelimiter(PatternOptions options) => options.DelimiterCodePoint.Length is 0 ? null : options.DelimiterCodePoint[0];

    /// <summary>Determines whether a group can only start at the start of the input, or after a delimiter.</summary>
    private static bool StartsAfterDelimiter(List<Part> partList, int index, char delimiter)
    {
        var part = partList[index];
        if (part.Prefix.Length > 0)
            return part.Prefix[^1] == delimiter;

        if (index is 0)
            return true;

        return partList[index - 1] is { Type: PartType.FixedText, Modifier: PartModifier.None, Value: [.., var last] } && last == delimiter;
    }

    /// <summary>Determines whether a group can only end at the end of the input, or before a delimiter.</summary>
    private static bool EndsBeforeDelimiter(List<Part> partList, int index, char delimiter)
    {
        if (partList[index].Suffix.Length > 0)
            return partList[index].Suffix[0] == delimiter;

        for (var i = index + 1; i < partList.Count; i++)
        {
            var part = partList[i];
            var text = part.Type is PartType.FixedText ? part.Value : part.Prefix;
            if (text.Length is 0 || text[0] != delimiter)
                return false;

            // What follows an optional part can also follow the group
            if (part.Modifier is PartModifier.None or PartModifier.OneOrMore)
                return true;
        }

        return true;
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Instruction(OpCode Code)
    {
        public string? Text { get; init; }

        /// <summary>The index of the split, or of the bound of a group.</summary>
        public int Index { get; init; }

        /// <summary>The index of the instruction to continue with.</summary>
        public int Target { get; init; }
    }

    [StructLayout(LayoutKind.Auto)]
    private ref struct AlternativeStack
    {
        private Span<int> _values;
        private int[]? _rented;
        private int _length;

        public AlternativeStack(Span<int> initialBuffer)
        {
            _values = initialBuffer;
        }

        public void Push(int first, int second)
        {
            if (_length + 2 > _values.Length)
            {
                var values = ArrayPool<int>.Shared.Rent(checked(_values.Length * 2));
                _values[.._length].CopyTo(values);
                Dispose();
                _values = _rented = values;
            }

            _values[_length] = first;
            _values[_length + 1] = second;
            _length += 2;
        }

        public bool TryPop(out int first, out int second)
        {
            if (_length is 0)
            {
                first = second = 0;
                return false;
            }

            _length -= 2;
            first = _values[_length];
            second = _values[_length + 1];
            return true;
        }

        public void Dispose()
        {
            if (_rented is not null)
            {
                ArrayPool<int>.Shared.Return(_rented);
                _rented = null;
            }
        }
    }
}
