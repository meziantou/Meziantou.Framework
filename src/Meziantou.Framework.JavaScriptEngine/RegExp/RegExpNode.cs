namespace Meziantou.Framework.JavaScriptEngine;

/// <summary>
/// The intermediate representation of a pattern, between the syntax tree and the program: each node is one of the
/// matchers of the pattern semantics (https://tc39.es/ecma262/#sec-pattern-semantics), with the flags that apply to it
/// (the modifiers groups change them for a subpattern). The properties of a node are computed from the ones of its children
/// when it is created: they need no recursion, whatever the depth of the tree.
/// </summary>
internal abstract class RegExpNode(int minLength, bool alwaysMatchesEmpty = false, bool isZeroWidth = false)
{
    /// <summary>Gets the smallest number of code units the node consumes.</summary>
    public int MinLength { get; } = minLength;

    /// <summary>
    /// Gets whether one of the ways to match the node is the empty string, at every position of every input. It is
    /// <see langword="false"/> when it is not known.
    /// </summary>
    public bool AlwaysMatchesEmpty { get; } = alwaysMatchesEmpty;

    /// <summary>Gets whether the node never consumes a character.</summary>
    public bool IsZeroWidth { get; } = isZeroWidth;
}

/// <summary>EmptyMatcher</summary>
internal sealed class RegExpEmptyNode() : RegExpNode(minLength: 0, alwaysMatchesEmpty: true, isZeroWidth: true)
{
    public static RegExpEmptyNode Instance { get; } = new();
}

/// <summary>MatchSequence: the items in order (reversed when matching backward).</summary>
internal sealed class RegExpSequenceNode(RegExpNode[] items) : RegExpNode(GetMinLength(items), Array.TrueForAll(items, item => item.AlwaysMatchesEmpty), Array.TrueForAll(items, item => item.IsZeroWidth))
{
    public RegExpNode[] Items { get; } = items;

    /// <summary>Gets whether several nodes can contain this one (a string of a property): its program is generated once.</summary>
    public bool IsShared { get; init; }

    private static int GetMinLength(RegExpNode[] items)
    {
        var length = 0L;
        foreach (var item in items)
        {
            length += item.MinLength;
        }

        return (int)Math.Min(length, int.MaxValue);
    }
}

/// <summary>MatchTwoAlternatives, for each alternative in order.</summary>
internal sealed class RegExpAlternationNode(RegExpNode[] alternatives) : RegExpNode(GetMinLength(alternatives), Array.Exists(alternatives, alternative => alternative.AlwaysMatchesEmpty), Array.TrueForAll(alternatives, alternative => alternative.IsZeroWidth))
{
    public RegExpNode[] Alternatives { get; } = alternatives;

    private static int GetMinLength(RegExpNode[] alternatives)
    {
        var length = int.MaxValue;
        foreach (var alternative in alternatives)
        {
            length = Math.Min(length, alternative.MinLength);
        }

        return length;
    }
}

/// <summary>A CharacterSetMatcher of one character: a code unit, or a code point when the pattern has the "u" or "v" flag.</summary>
internal sealed class RegExpCharNode(int value, bool ignoreCase) : RegExpNode(value > 0xFFFF ? 2 : 1)
{
    public int Value { get; } = value;

    public bool IgnoreCase { get; } = ignoreCase;
}

/// <summary>A CharacterSetMatcher. The set is the one of the specification: the characters that ignore case are added by the code generator.</summary>
internal sealed class RegExpSetNode(CodePointSet set, bool invert, bool ignoreCase) : RegExpNode(minLength: 1)
{
    public CodePointSet Set { get; } = set;

    public bool Invert { get; } = invert;

    public bool IgnoreCase { get; } = ignoreCase;
}

/// <summary>The <c>.</c> atom: any character but the line terminators, unless dotAll.</summary>
internal sealed class RegExpDotNode(bool dotAll) : RegExpNode(minLength: 1)
{
    public bool DotAll { get; } = dotAll;
}

internal enum RegExpAssertionKind
{
    Start,
    End,
    WordBoundary,
    NotWordBoundary,
}

/// <summary><c>^</c>, <c>$</c>, <c>\b</c>, <c>\B</c></summary>
internal sealed class RegExpAssertionNode(RegExpAssertionKind kind, bool multiline, bool ignoreCase) : RegExpNode(minLength: 0, isZeroWidth: true)
{
    public RegExpAssertionKind Kind { get; } = kind;

    public bool Multiline { get; } = multiline;

    public bool IgnoreCase { get; } = ignoreCase;
}

/// <summary>A capturing group.</summary>
internal sealed class RegExpGroupNode(int index, RegExpNode body) : RegExpNode(body.MinLength, body.AlwaysMatchesEmpty, body.IsZeroWidth)
{
    public int Index { get; } = index;

    public RegExpNode Body { get; } = body;
}

/// <summary>A lookahead or a lookbehind. <see cref="FirstGroup"/> and <see cref="GroupCount"/> are the groups it contains.</summary>
internal sealed class RegExpLookaroundNode(bool behind, bool negative, RegExpNode body, int firstGroup, int groupCount) : RegExpNode(minLength: 0, isZeroWidth: true)
{
    public bool Behind { get; } = behind;

    public bool Negative { get; } = negative;

    public RegExpNode Body { get; } = body;

    public int FirstGroup { get; } = firstGroup;

    public int GroupCount { get; } = groupCount;
}

/// <summary>BackreferenceMatcher; a named backreference lists every group of that name.</summary>
internal sealed class RegExpBackreferenceNode(int[] groups, bool ignoreCase) : RegExpNode(minLength: 0)
{
    public int[] Groups { get; } = groups;

    public bool IgnoreCase { get; } = ignoreCase;
}

/// <summary>RepeatMatcher. <see cref="FirstGroup"/> and <see cref="GroupCount"/> are the groups the atom contains (parenIndex + 1, parenCount).</summary>
internal sealed class RegExpQuantifierNode(RegExpNode body, int min, int max, bool greedy, int firstGroup, int groupCount) : RegExpNode((int)Math.Min((long)body.MinLength * min, int.MaxValue), min == 0 || body.AlwaysMatchesEmpty, max == 0 || body.IsZeroWidth)
{
    /// <summary>The value of <see cref="Max"/> for an unbounded quantifier.</summary>
    public const int Infinite = int.MaxValue;

    public RegExpNode Body { get; } = body;

    public int Min { get; } = min;

    public int Max { get; } = max;

    public bool Greedy { get; } = greedy;

    public int FirstGroup { get; } = firstGroup;

    public int GroupCount { get; } = groupCount;
}
