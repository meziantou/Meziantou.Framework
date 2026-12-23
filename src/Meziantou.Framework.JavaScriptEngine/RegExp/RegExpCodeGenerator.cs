using System.Runtime.CompilerServices;
using System.Text;

namespace Meziantou.Framework.JavaScriptEngine;

/// <summary>Generates the program of a pattern from its <see cref="RegExpNode"/> tree.</summary>
internal sealed class RegExpCodeGenerator
{
    private readonly List<int> _code = [];
    private readonly List<RegExpCharClass> _classes = [];
    private readonly List<string> _strings = [];
    private readonly List<RegExpLookaroundInfo> _lookarounds = [];
    private readonly List<RegExpBackreferenceInfo> _backreferences = [];

    // A pattern with a few classes compares them, and has no dictionary
    private const int MaxComparedClasses = 8;
    private readonly List<CodePointSet> _classSets = [];
    private Dictionary<CodePointSet, int>? _classIndexes;
    private Dictionary<(CodePointSet Set, bool Invert, bool IgnoreCase), CodePointSet>? _matchSets;
    private Dictionary<RegExpSequenceNode, int>? _sharedLiterals;
    private readonly bool _unicode;
    private readonly bool _optimize;
    private readonly List<int> _skippableRepeatsWithGroups = [];
    private int _registerCount;
    private int _uncheckedWork;

    private RegExpCodeGenerator(bool unicode, bool optimize)
    {
        _unicode = unicode;
        _optimize = optimize;
    }

    /// <summary>Generates the program of a pattern.</summary>
    /// <param name="parsed">The pattern.</param>
    /// <param name="flags">The flags.</param>
    /// <param name="source">The source of the pattern.</param>
    /// <param name="optimize">
    /// Whether to use the shortcuts of the matchers: the search for a prefix or a first character, the string literals,
    /// the loops of one character, the loops that do not give characters back, and the quantifiers that do not need
    /// the general RepeatMatcher. Without them, the program follows the algorithms of the specification: the fuzz
    /// tests compare the two programs.
    /// </param>
    public static RegExpProgram Generate(RegExpParseResult parsed, RegExpFlags flags, string source, bool optimize = true)
    {
        var unicode = flags.HasEitherUnicodeFlag();
        var generator = new RegExpCodeGenerator(unicode, optimize);
        generator.Emit(parsed.Root, backward: false);
        generator._code.Add(RegExpOpCode.Match);
        if (generator._backreferences.Count == 0)
        {
            foreach (var position in generator._skippableRepeatsWithGroups)
            {
                generator._code[position] = RegExpEmptyCheck.SkipMandatoryIterations;
            }
        }

        var search = optimize ? RegExpSearchInfo.Create(parsed.Root, unicode) : new RegExpSearchInfo(prefix: null, firstCharacters: null, anchoredAtStart: false);
        var leadingLoop = optimize ? generator.FindLeadingLoop() : -1;
        if (leadingLoop >= 0)
        {
            search = new RegExpSearchInfo(search.Prefix, search.FirstCharacters, search.AnchoredAtStart, search.PrefixIgnoreCase) { LeadingLoop = leadingLoop };
        }

        return new RegExpProgram(
            source,
            flags,
            [.. generator._code],
            [.. generator._classes],
            [.. generator._strings],
            [.. generator._lookarounds],
            [.. generator._backreferences],
            generator._registerCount,
            parsed.GroupCount,
            parsed.GroupNames,
            search);
    }

    /// <summary>
    /// Gets the index of the instruction of the unbounded loop of one character the program starts with, or -1. The loop
    /// gives characters back (or takes them one at a time when it is lazy), but the positions where it stops from a later
    /// start in the run are a subset of the positions tried from the first start. What follows the loop sees the same
    /// state at these positions, except the captures: the groups opened before the loop start at another position. Only a
    /// backreference reads the captures (an assertion does not, and a lookbehind reads the input, not the start of the
    /// match), so without backreferences it fails there too: <c>/\s+$/</c> and <c>/(\s+)$/</c> are linear instead of
    /// quadratic.
    /// </summary>
    private int FindLeadingLoop()
    {
        if (_backreferences.Count > 0)
            return -1;

        var pc = 0;
        while (_code[pc] == RegExpOpCode.Save)
        {
            pc += 2;
        }

        // The single-character matcher of the loop is after its 4 values; the odd ones match backward
        if (_code[pc] is RegExpOpCode.StarPossessive or RegExpOpCode.StarGreedy or RegExpOpCode.StarLazy && _code[pc + 2] == RegExpQuantifierNode.Infinite && (_code[pc + 4] & 1) == 0)
            return pc;

        return -1;
    }

    private int Position => _code.Count;

    /// <summary>Counts the work, and checks the limits of the running script periodically.</summary>
    private void CountWork(int units) => RegExpParser.CountWork(ref _uncheckedWork, units);

    private void Emit(RegExpNode node, bool backward)
    {
        // The parser limits the nesting, but this pass can need more stack for a level than the parser
        if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
            throw new RegExpSyntaxException(RegExpParser.TooLargeMessage);

        CountWork(1);
        switch (node)
        {
            case RegExpEmptyNode:
                break;

            case RegExpSequenceNode sequence:
                EmitSequence(sequence, backward);
                break;

            case RegExpAlternationNode alternation:
                EmitAlternation(alternation, backward);
                break;

            case RegExpCharNode or RegExpSetNode or RegExpDotNode:
                EmitSingleCharacter(node, backward);
                break;

            case RegExpAssertionNode assertion:
                _code.Add(assertion.Kind switch
                {
                    RegExpAssertionKind.Start => assertion.Multiline ? RegExpOpCode.AssertStartLine : RegExpOpCode.AssertStart,
                    RegExpAssertionKind.End => assertion.Multiline ? RegExpOpCode.AssertEndLine : RegExpOpCode.AssertEnd,
                    RegExpAssertionKind.WordBoundary => _unicode && assertion.IgnoreCase ? RegExpOpCode.WordBoundaryIgnoreCase : RegExpOpCode.WordBoundary,
                    _ => _unicode && assertion.IgnoreCase ? RegExpOpCode.NotWordBoundaryIgnoreCase : RegExpOpCode.NotWordBoundary,
                });
                break;

            case RegExpGroupNode group:
                _code.Add(RegExpOpCode.Save);
                _code.Add(backward ? (group.Index * 2) + 1 : group.Index * 2);
                Emit(group.Body, backward);
                _code.Add(RegExpOpCode.Save);
                _code.Add(backward ? group.Index * 2 : (group.Index * 2) + 1);
                break;

            case RegExpLookaroundNode lookaround:
                {
                    var index = _lookarounds.Count;
                    var register = _registerCount++;
                    _lookarounds.Add(default);
                    _code.Add(RegExpOpCode.LookStart);
                    _code.Add(index);
                    Emit(lookaround.Body, lookaround.Behind);
                    _code.Add(RegExpOpCode.LookEnd);
                    _code.Add(index);
                    _lookarounds[index] = new RegExpLookaroundInfo(lookaround.Negative, register, lookaround.FirstGroup * 2, lookaround.GroupCount * 2, Position);
                    break;
                }

            case RegExpBackreferenceNode backreference:
                _code.Add(RegExpOpCode.Backreference);
                _code.Add(_backreferences.Count);
                _backreferences.Add(new RegExpBackreferenceInfo(backreference.Groups, backreference.IgnoreCase, backward));
                break;

            case RegExpQuantifierNode quantifier:
                EmitQuantifier(quantifier, backward);
                break;

            default:
                throw new InvalidOperationException("Unexpected node " + node.GetType().Name);
        }
    }

    private void EmitSequence(RegExpSequenceNode sequence, bool backward)
    {
        var items = sequence.Items;
        var count = items.Length;
        if (sequence.IsShared && _sharedLiterals is not null && _sharedLiterals.TryGetValue(sequence, out var literal))
        {
            // \p{RGI_Emoji} has thousands of sequences each time it is used
            _code.Add(backward ? RegExpOpCode.StringBack : RegExpOpCode.String);
            _code.Add(literal);
            return;
        }

        for (var i = 0; i < count; i++)
        {
            var index = backward ? count - 1 - i : i;

            // Merge the consecutive case-sensitive characters into a string
            var runLength = 0;
            while (_optimize && runLength + i < count && GetLiteralCharacter(items[backward ? count - 1 - (i + runLength) : i + runLength]) >= 0)
            {
                runLength++;
            }

            if (runLength >= 2)
            {
                var builder = new StringBuilder();
                var first = backward ? count - i - runLength : i;
                for (var j = first; j < first + runLength; j++)
                {
                    var value = GetLiteralCharacter(items[j]);
                    if (value > 0xFFFF)
                    {
                        builder.Append(char.ConvertFromUtf32(value));
                    }
                    else
                    {
                        builder.Append((char)value);
                    }
                }

                _code.Add(backward ? RegExpOpCode.StringBack : RegExpOpCode.String);
                if (sequence.IsShared && runLength == count)
                {
                    _sharedLiterals ??= [];
                    _sharedLiterals.Add(sequence, _strings.Count);
                }

                _code.Add(_strings.Count);
                _strings.Add(builder.ToString());
                CountWork(runLength);
                i += runLength - 1;
                continue;
            }

            if (_optimize && !backward && i + 1 < count && items[i] is RegExpQuantifierNode { Greedy: true } quantifier && IsSingleCharacterNode(quantifier.Body) && CannotStartWith(items[i + 1], quantifier.Body))
            {
                EmitStar(quantifier, RegExpOpCode.StarPossessive, backward);
                continue;
            }

            Emit(items[index], backward);
        }
    }

    /// <summary>
    /// Gets whether a match of <paramref name="node"/> cannot start with a character of <paramref name="character"/>:
    /// a greedy loop of that character before the node never has to give a character back.
    /// </summary>
    private bool CannotStartWith(RegExpNode node, RegExpNode character)
    {
        var budget = RegExpSearchInfo.FirstCharactersBudget;
        var (follow, canBeEmpty) = RegExpSearchInfo.GetFirstCharacters(node, _unicode, depth: 0, ref budget);
        CountWork(RegExpSearchInfo.FirstCharactersBudget - budget);
        if (follow is null || canBeEmpty)
            return false;

        CodePointSet? loop = character switch
        {
            RegExpCharNode c => c.IgnoreCase ? RegExpCaseFolding.AddCaseEquivalents(CodePointSet.Single(c.Value), _unicode) : CodePointSet.Single(c.Value),
            RegExpSetNode set => GetMatchSet(set),
            RegExpDotNode { DotAll: false } => CreateLineTerminators().Complement(_unicode ? CodePointSet.MaxCodePoint : 0xFFFF),
            _ => null,
        };

        return loop is not null && CodePointSet.Intersect(RegExpSearchInfo.ToCodeUnits(loop), follow).IsEmpty;

        static CodePointSet CreateLineTerminators()
        {
            var set = new CodePointSet();
            set.Add('\n');
            set.Add('\r');
            set.AddRange(0x2028, 0x2029);
            return set;
        }
    }

    private CodePointSet GetMatchSet(RegExpSetNode set)
    {
        if (!set.Invert && !set.IgnoreCase)
            return set.Set;

        var key = (set.Set, set.Invert, set.IgnoreCase);
        _matchSets ??= [];
        if (_matchSets.TryGetValue(key, out var result))
            return result;

        CountWork(set.Set.RangeCount);
        result = CreateMatchSet(set);
        _matchSets.Add(key, result);
        return result;
    }

    private CodePointSet CreateMatchSet(RegExpSetNode set)
    {
        var matchSet = set.IgnoreCase ? RegExpCaseFolding.AddCaseEquivalents(set.Set, _unicode) : set.Set;
        if (set.Invert)
        {
            matchSet = matchSet.Complement(_unicode ? CodePointSet.MaxCodePoint : 0xFFFF);
        }

        return matchSet;
    }

    private void EmitStar(RegExpQuantifierNode quantifier, int opCode, bool backward)
    {
        _code.Add(opCode);
        _code.Add(quantifier.Min);
        _code.Add(quantifier.Max);
        var patch = Position;
        _code.Add(0);
        EmitSingleCharacter(quantifier.Body, backward);
        _code[patch] = Position;
    }

    /// <summary>Gets the value of a case-sensitive character that can be part of a string literal, or -1.</summary>
    private int GetLiteralCharacter(RegExpNode node)
    {
        if (node is not RegExpCharNode { IgnoreCase: false } character)
            return -1;

        var value = character.Value;
        if (value is >= 0xD800 and <= 0xDFFF && _unicode)
            return -1; // a lone surrogate must not match half of a pair

        return value;
    }

    private void EmitAlternation(RegExpAlternationNode alternation, bool backward)
    {
        var alternatives = alternation.Alternatives;
        var jumps = new List<int>();
        for (var i = 0; i < alternatives.Length - 1; i++)
        {
            _code.Add(RegExpOpCode.PushAlternative);
            var patch = Position;
            _code.Add(0);
            Emit(alternatives[i], backward);
            _code.Add(RegExpOpCode.Jump);
            jumps.Add(Position);
            _code.Add(0);
            _code[patch] = Position;
        }

        Emit(alternatives[^1], backward);
        foreach (var jump in jumps)
        {
            _code[jump] = Position;
        }
    }

    private static bool IsSingleCharacterNode(RegExpNode node) => node is RegExpCharNode or RegExpSetNode or RegExpDotNode;

    private void EmitSingleCharacter(RegExpNode node, bool backward)
    {
        switch (node)
        {
            case RegExpCharNode character:
                EmitCharacter(character.Value, character.IgnoreCase, backward);
                break;

            case RegExpSetNode set:
                {
                    var matchSet = GetMatchSet(set);

                    // A set without surrogates and supplementary characters matches the same code units in both modes
                    var codePoints = _unicode && matchSet.RangeCount > 0 && matchSet.GetRangeEnd(matchSet.RangeCount - 1) >= 0xD800 && !IsOnlyBmpWithoutSurrogates(matchSet);
                    var opCode = codePoints
                        ? (backward ? RegExpOpCode.ClassCodePointBack : RegExpOpCode.ClassCodePoint)
                        : (backward ? RegExpOpCode.ClassBack : RegExpOpCode.Class);
                    _code.Add(opCode);
                    _code.Add(GetClassIndex(matchSet));
                    break;
                }

            case RegExpDotNode dot:
                if (_unicode)
                {
                    _code.Add(dot.DotAll ? (backward ? RegExpOpCode.AnyCodePointBack : RegExpOpCode.AnyCodePoint) : (backward ? RegExpOpCode.DotCodePointBack : RegExpOpCode.DotCodePoint));
                }
                else
                {
                    _code.Add(dot.DotAll ? (backward ? RegExpOpCode.AnyBack : RegExpOpCode.Any) : (backward ? RegExpOpCode.DotBack : RegExpOpCode.Dot));
                }

                break;
        }
    }

    private static bool IsOnlyBmpWithoutSurrogates(CodePointSet set)
    {
        var count = set.RangeCount;
        for (var i = 0; i < count; i++)
        {
            var start = set.GetRangeStart(i);
            var end = set.GetRangeEnd(i);
            if (end > 0xFFFF || (start <= 0xDFFF && end >= 0xD800))
                return false;
        }

        return true;
    }

    private void EmitCharacter(int value, bool ignoreCase, bool backward)
    {
        if (ignoreCase)
        {
            var equivalents = RegExpCaseFolding.AddCaseEquivalents(CodePointSet.Single(value), _unicode);
            if (!equivalents.TryGetSingle(out _))
            {
                if (_unicode)
                {
                    _code.Add(backward ? RegExpOpCode.CharCodePointIgnoreCaseBack : RegExpOpCode.CharCodePointIgnoreCase);
                    _code.Add(RegExpCaseFolding.CanonicalizeUnicode(value));
                }
                else
                {
                    _code.Add(backward ? RegExpOpCode.CharIgnoreCaseBack : RegExpOpCode.CharIgnoreCase);
                    _code.Add(RegExpCaseFolding.CanonicalizeNonUnicode((char)value));
                }

                return;
            }
        }

        if (_unicode && (value > 0xFFFF || value is >= 0xD800 and <= 0xDFFF))
        {
            _code.Add(backward ? RegExpOpCode.CharCodePointBack : RegExpOpCode.CharCodePoint);
        }
        else
        {
            _code.Add(backward ? RegExpOpCode.CharBack : RegExpOpCode.Char);
        }

        _code.Add(value);
    }

    private int GetClassIndex(CodePointSet set)
    {
        var index = FindClass(set);
        if (index < 0)
        {
            index = _classes.Count;
            _classes.Add(new RegExpCharClass(set));
            _classSets.Add(set);
            _classIndexes?.Add(set, index);
        }

        return index;
    }

    /// <summary>Gets the index of a class of the program that has the same characters, or -1.</summary>
    private int FindClass(CodePointSet set)
    {
        if (_classIndexes is not null)
            return _classIndexes.TryGetValue(set, out var index) ? index : -1;

        for (var i = 0; i < _classSets.Count; i++)
        {
            if (CodePointSet.ValueComparer.Equals(_classSets[i], set))
                return i;
        }

        if (_classSets.Count >= MaxComparedClasses)
        {
            _classIndexes = new Dictionary<CodePointSet, int>(CodePointSet.ValueComparer);
            for (var i = 0; i < _classSets.Count; i++)
            {
                _classIndexes.Add(_classSets[i], i);
            }
        }

        return -1;
    }

    private void EmitQuantifier(RegExpQuantifierNode quantifier, bool backward)
    {
        var body = quantifier.Body;
        var min = quantifier.Min;
        var max = quantifier.Max;
        if (max == 0)
            return; // RepeatMatcher: "If max = 0, return c(x)"

        if (!_optimize)
        {
            EmitRepeatMatcher(quantifier, backward);
            return;
        }

        if (min == 1 && max == 1)
        {
            // A single mandatory iteration: no capture to clear, no empty check
            Emit(body, backward);
            return;
        }

        if (IsSingleCharacterNode(body))
        {
            EmitStar(quantifier, quantifier.Greedy ? RegExpOpCode.StarGreedy : RegExpOpCode.StarLazy, backward);
            return;
        }

        var bodyCanBeEmpty = body.MinLength == 0;
        if (min == 0 && max == 1 && !bodyCanBeEmpty)
        {
            // An optional atom: the groups it contains are still undefined, as it runs at most once
            _code.Add(quantifier.Greedy ? RegExpOpCode.PushAlternative : RegExpOpCode.PushNextAndJump);
            var patch = Position;
            _code.Add(0);
            Emit(body, backward);
            _code[patch] = Position;
            return;
        }

        if (max == RegExpQuantifierNode.Infinite && min <= 1 && !bodyCanBeEmpty && quantifier.GroupCount == 0)
        {
            // a* or a+ of an atom that consumes characters and has no group: no counter, no empty check
            // Greedy: run the body, and exit when backtracking; lazy: exit, and run the body when backtracking
            if (min == 1)
            {
                // a+ enters the loop at the body instead of copying it before the loop: each copy would double the
                // program of the loops it is nested in, so nested loops would make it exponential in the nesting depth
                var loopStart = Position;
                Emit(body, backward);
                _code.Add(quantifier.Greedy ? RegExpOpCode.PushAlternative : RegExpOpCode.PushNextAndJump);
                var loopExit = Position;
                _code.Add(0);
                _code.Add(RegExpOpCode.Jump);
                _code.Add(loopStart);
                _code[loopExit] = Position;
                return;
            }

            var loop = Position;
            _code.Add(quantifier.Greedy ? RegExpOpCode.PushAlternative : RegExpOpCode.PushNextAndJump);
            var exit = Position;
            _code.Add(0);
            Emit(body, backward);
            _code.Add(RegExpOpCode.Jump);
            _code.Add(loop);
            _code[exit] = Position;
            return;
        }

        EmitRepeatMatcher(quantifier, backward);
    }

    /// <summary>Emits the general RepeatMatcher: a counter, the captures cleared at each iteration, and the empty check.</summary>
    private void EmitRepeatMatcher(RegExpQuantifierNode quantifier, bool backward)
    {
        var body = quantifier.Body;
        var min = quantifier.Min;
        var max = quantifier.Max;
        var register = _registerCount;
        _registerCount += 2;
        _code.Add(RegExpOpCode.RepeatInit);
        _code.Add(register);
        var branch = Position;
        _code.Add(RegExpOpCode.RepeatBranch);
        _code.Add(register);
        _code.Add(min);
        _code.Add(max);
        _code.Add(quantifier.Greedy ? 1 : 0);
        var exitPatch = Position;
        _code.Add(0);
        _code.Add(RegExpOpCode.RepeatIteration);
        _code.Add(register);
        _code.Add(quantifier.FirstGroup * 2);
        _code.Add(quantifier.GroupCount * 2);
        Emit(body, backward);
        _code.Add(RegExpOpCode.RepeatEnd);
        _code.Add(register);
        _code.Add(min);
        if (_optimize && min >= 2 && (body.AlwaysMatchesEmpty || body.IsZeroWidth))
        {
            if (quantifier.GroupCount == 0)
            {
                _code.Add(RegExpEmptyCheck.SkipMandatoryIterations);
            }
            else
            {
                // The backreferences of the whole pattern are known at the end
                _skippableRepeatsWithGroups.Add(Position);
                _code.Add(RegExpEmptyCheck.RejectOptionalIteration);
            }
        }
        else
        {
            _code.Add(body.MinLength == 0 ? RegExpEmptyCheck.RejectOptionalIteration : RegExpEmptyCheck.None);
        }

        _code.Add(branch);
        _code[exitPatch] = Position;
    }
}

/// <summary>What the end of an iteration of a RepeatMatcher does when the iteration matched the empty string.</summary>
internal static class RegExpEmptyCheck
{
    /// <summary>The iterations always consume a character.</summary>
    public const int None = 0;

    /// <summary>An iteration after the minimum fails: "If min = 0 and y's endIndex = x's endIndex, return failure".</summary>
    public const int RejectOptionalIteration = 1;

    /// <summary>
    /// The same, and an iteration below the minimum can be the last mandatory one: the next iterations start in the same
    /// state (each one clears the captures of the loop), and match the empty string again, so <c>(?:a?){1000000000}</c>
    /// does not run them. This is right only when:
    /// <list type="bullet">
    /// <item>The iteration has no choice point left: another way to match it would also be tried for the next ones.</item>
    /// <item>
    /// The ways to match the iteration that were tried before this one, and failed after the loop, would also fail when the
    /// next iterations try them. <c>(empty, x)</c> consumes the same characters as <c>(x, empty)</c>, which was tried
    /// before when the body can match the empty string everywhere, and all the orders are the same when the body
    /// is zero-width. The captures can differ, so no backreference may read the ones of the loop.
    /// </item>
    /// </list>
    /// </summary>
    public const int SkipMandatoryIterations = 2;
}

/// <summary>A lookaround of a program: its polarity, the register that holds its marker, the capture slots it contains, and the instruction after it.</summary>
internal readonly record struct RegExpLookaroundInfo(bool Negative, int Register, int FirstSlot, int SlotCount, int Continuation);

/// <summary>A backreference of a program: the groups it refers to (several for a duplicate name).</summary>
internal sealed record RegExpBackreferenceInfo(int[] Groups, bool IgnoreCase, bool Backward);
