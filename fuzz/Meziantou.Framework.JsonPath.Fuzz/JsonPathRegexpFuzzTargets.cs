using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Json;
using JsonPathQuery = Meziantou.Framework.Json.JsonPath;

namespace Meziantou.Framework.JsonPath.Fuzz;

/// <summary>The regular expressions (I-Regexp, RFC 9485) of the <c>match()</c> and <c>search()</c> functions.</summary>
public static class JsonPathRegexpFuzzTargets
{
    // Separates the pattern from the value it is matched against
    private const byte Separator = 0;

    private const int MaxNodeCount = 24;
    private const int MaxNesting = 4;
    private const int MaxValueLength = 32;

    // The size up to which a pattern can always be evaluated, once its repetitions are expanded
    private const int SupportedSize = 1000;

    // The byte that stands for a character read from the next bytes, instead of one of the characters below
    private const byte AnyCharacter = 255;

    private static readonly JsonPathQuery MatchPath = JsonPathQuery.Parse("$[?match(@.value, @.pattern)]");
    private static readonly JsonPathQuery SearchPath = JsonPathQuery.Parse("$[?search(@.value, @.pattern)]");

    private static readonly JsonPathParseOptions ValidationOptions = new() { ValidatePatterns = true };

    private static readonly string[] Tokens =
    [
        "(", ")", "[", "]", "[^", "|", "*", "+", "?", ".", "-", "^", "$", "{2}", "{0,3}", "{1,}", "{1,50}", "{1000}", "{99999999999}", "\\\\", "\\n", "\\r", "\\t", "\\.", "\\-", "\\d",
        "\\p{L}", "\\p{Lu}", "\\P{Nd}", "\\p{So}", "\\p{Cn}", "\\p{Co}", "\\p{Cs}", "\\P{C}", "a", "é", "\uE000", "\uFFFF", "\U00010000", "\U00010400", "😀", "[😀-🙏]", "\U0010FFFF",
    ];

    // In increasing order, for the ranges
    private static readonly Rune[] Characters =
    [
        .. "\t\n\r $',-./05AZ[\\]^abz{|}é名\uD7FF\uE000\uFFFF\U00010000\U00010400\U00010428\U0001F600\U0001F64F\U000E0001\U000F0000\U0010FFFF".EnumerateRunes(),
    ];

    private static readonly string[] Categories =
    [
        "L", "Lu", "Ll", "Lt", "Lm", "Lo", "M", "Mn", "Mc", "Me", "N", "Nd", "Nl", "No", "P", "Pc", "Pd", "Ps", "Pe", "Pi", "Pf", "Po",
        "Z", "Zs", "Zl", "Zp", "S", "Sm", "Sc", "Sk", "So", "C", "Cc", "Cf", "Cn", "Co",
    ];

    // The abbreviation of each UnicodeCategory
    private static readonly string[] CategoryNames =
    [
        "Lu", "Ll", "Lt", "Lm", "Lo", "Mn", "Mc", "Me", "Nd", "Nl", "No", "Zs", "Zl", "Zp", "Cc",
        "Cf", "Cs", "Co", "Pc", "Pd", "Ps", "Pe", "Pi", "Pf", "Po", "Sm", "Sc", "Sk", "So", "Cn",
    ];

    /// <summary>
    /// The input describes a pattern and a string. The library must match them as a matcher that applies the definitions of
    /// RFC 9485 to the characters does.
    /// </summary>
    [FuzzTarget("jsonpath-regexp", MaxLength = 512)]
    [FuzzSeedSource(nameof(GetRegexpSeeds))]
    internal static void Match(ReadOnlySpan<byte> data)
    {
        var nodeCount = 0;
        var node = ReadAlternation(ref data, depth: 0, ref nodeCount);
        var builder = new StringBuilder();
        node.Write(builder);
        var pattern = builder.ToString();

        var value = new List<Rune>();
        while (!data.IsEmpty && value.Count < MaxValueLength)
        {
            value.Add(ReadCharacter(ref data));
        }

        var characters = value.ToArray();
        var fromStart = new bool[characters.Length + 1];
        fromStart[0] = true;
        var expectedMatch = node.Match(characters, fromStart)[^1];

        var fromAnywhere = new bool[characters.Length + 1];
        fromAnywhere.AsSpan().Fill(true);
        var expectedSearch = node.Match(characters, fromAnywhere).Contains(value: true);

        var text = string.Concat(characters);
        var document = new JsonArray(new JsonObject { ["value"] = text, ["pattern"] = pattern });
        try
        {
            FuzzAssert.Equal(expectedMatch ? 1 : 0, MatchPath.Evaluate(document).Count, $"match({FuzzAssert.Format(text)}, {FuzzAssert.Format(pattern)})");
            FuzzAssert.Equal(expectedSearch ? 1 : 0, SearchPath.Evaluate(document).Count, $"search({FuzzAssert.Format(text)}, {FuzzAssert.Format(pattern)})");
        }
        catch (JsonPathEvaluationException) when (node.Size > SupportedSize)
        {
            return; // Nested repetitions multiply the size
        }

        // The generated patterns are valid
        var literalPath = JsonPathQuery.Parse("$[?match(@.value, " + JsonSerializer.Serialize(pattern) + ")]", ValidationOptions);
        FuzzAssert.Equal(expectedMatch ? 1 : 0, literalPath.Evaluate(document).Count, $"match({FuzzAssert.Format(text)}, {FuzzAssert.Format(pattern)}) with a literal pattern");
    }

    /// <summary>
    /// The input is a pattern and a string. A pattern that <see cref="JsonPathParseOptions.ValidatePatterns"/> accepts is
    /// evaluated, and one that it rejects either matches nothing or is reported as too large.
    /// </summary>
    [FuzzTarget("jsonpath-regexp-text", MaxLength = 1024)]
    [FuzzSeedSource(nameof(GetRegexpTextSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void MatchText(ReadOnlySpan<byte> data)
    {
        var pattern = FuzzText.Decode(FuzzReader.ReadUntil(ref data, Separator));
        var value = FuzzText.Decode(data);
        if (ContainsUnpairedSurrogate(pattern))
            return; // A literal of a query cannot hold it

        var document = new JsonArray(new JsonObject { ["value"] = value, ["pattern"] = pattern });
        var matches = Evaluate("match", MatchPath);
        var searches = Evaluate("search", SearchPath);

        // A pattern can be too large for one of the functions only
        FuzzAssert.True(matches is not true || searches is not false, $"{FuzzAssert.Format(pattern)} matches the whole string but no part of it");

        // Returns null when the pattern cannot be evaluated
        bool? Evaluate(string function, JsonPathQuery path)
        {
            if (JsonPathQuery.TryParse($"$[?{function}(@.value, {JsonSerializer.Serialize(pattern)})]", ValidationOptions, out var literalPath))
            {
                var count = path.Evaluate(document).Count;
                FuzzAssert.Equal(count, literalPath.Evaluate(document).Count, $"{function} gives different results for {FuzzAssert.Format(pattern)} in the query and in the document");
                return count is 1;
            }

            try
            {
                FuzzAssert.Equal(0, path.Evaluate(document).Count, $"{function} accepts the invalid pattern {FuzzAssert.Format(pattern)}");
            }
            catch (JsonPathEvaluationException)
            {
                // The pattern is too large
            }

            return null;
        }
    }

    private static bool ContainsUnpairedSurrogate(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (!char.IsSurrogate(text[i]))
                continue;

            if (i + 1 >= text.Length || !char.IsSurrogatePair(text[i], text[i + 1]))
                return true;

            i++;
        }

        return false;
    }

    private static Rune ReadCharacter(ref ReadOnlySpan<byte> data)
    {
        var value = FuzzReader.ReadByte(ref data);
        if (value is not AnyCharacter)
            return FuzzReader.Pick(Characters, value);

        var codePoint = ((FuzzReader.ReadByte(ref data) << 16) | (FuzzReader.ReadByte(ref data) << 8) | FuzzReader.ReadByte(ref data)) % 0x110000;
        return Rune.IsValid(codePoint) ? new Rune(codePoint) : Rune.ReplacementChar;
    }

    private static AlternationNode ReadAlternation(ref ReadOnlySpan<byte> data, int depth, ref int nodeCount)
    {
        var branches = new List<List<RepeatNode>>();
        var branchCount = 1 + (FuzzReader.ReadByte(ref data) % 3);
        for (var i = 0; i < branchCount; i++)
        {
            var branch = new List<RepeatNode>();
            var pieceCount = FuzzReader.ReadByte(ref data) % 4;
            for (var j = 0; j < pieceCount && nodeCount < MaxNodeCount; j++)
            {
                nodeCount++;
                var atom = ReadAtom(ref data, depth, ref nodeCount);
                branch.Add(ReadQuantifier(ref data, atom));
            }

            branches.Add(branch);
        }

        return new AlternationNode(branches, isGroup: depth > 0);
    }

    private static RepeatNode ReadQuantifier(ref ReadOnlySpan<byte> data, Node atom)
    {
        int minimum;
        switch (FuzzReader.ReadByte(ref data) % 8)
        {
            case 1:
                return new RepeatNode(atom, 0, int.MaxValue, "*");
            case 2:
                return new RepeatNode(atom, 1, int.MaxValue, "+");
            case 3:
                return new RepeatNode(atom, 0, 1, "?");
            case 4:
                minimum = FuzzReader.ReadByte(ref data) % 4;
                return new RepeatNode(atom, minimum, minimum, "{" + minimum.ToString(CultureInfo.InvariantCulture) + "}");
            case 5:
                minimum = FuzzReader.ReadByte(ref data) % 4;
                return new RepeatNode(atom, minimum, int.MaxValue, "{" + minimum.ToString(CultureInfo.InvariantCulture) + ",}");
            case 6:
                minimum = FuzzReader.ReadByte(ref data) % 4;
                var maximum = minimum + (FuzzReader.ReadByte(ref data) % 4);
                return new RepeatNode(atom, minimum, maximum, "{" + minimum.ToString(CultureInfo.InvariantCulture) + "," + maximum.ToString(CultureInfo.InvariantCulture) + "}");
            default:
                return new RepeatNode(atom, 1, 1, "");
        }
    }

    private static Node ReadAtom(ref ReadOnlySpan<byte> data, int depth, ref int nodeCount)
    {
        switch (FuzzReader.ReadByte(ref data) % 6)
        {
            case 0 when depth < MaxNesting:
                return ReadAlternation(ref data, depth + 1, ref nodeCount);

            case 1:
                return new SetNode(".", character => character.Value is not ('\n' or '\r'));

            case 2:
                var (text, predicate) = ReadCategory(ref data);
                return new SetNode(text, predicate);

            case 3:
            case 4:
                return ReadClass(ref data);

            default:
                var literal = ReadCharacter(ref data);
                return new SetNode(Escape(literal, isInClass: false), character => character == literal);
        }
    }

    private static (string Text, Func<Rune, bool> Predicate) ReadCategory(ref ReadOnlySpan<byte> data)
    {
        var isComplement = FuzzReader.ReadByte(ref data) % 2 is 1;
        var category = FuzzReader.Pick(Categories, FuzzReader.ReadByte(ref data));
        return ((isComplement ? "\\P{" : "\\p{") + category + "}", character => CategoryNames[(int)Rune.GetUnicodeCategory(character)].StartsWith(category, StringComparison.Ordinal) != isComplement);
    }

    private static SetNode ReadClass(ref ReadOnlySpan<byte> data)
    {
        var options = FuzzReader.ReadByte(ref data);
        var isNegated = (options & 1) is not 0;
        var builder = new StringBuilder(isNegated ? "[^" : "[");
        var predicates = new List<Func<Rune, bool>>();

        // An unescaped "-" is only valid at the start and at the end of a class
        if ((options & 2) is not 0)
        {
            builder.Append('-');
            predicates.Add(character => character.Value is '-');
        }

        var itemCount = 1 + ((options >> 3) % 4);
        for (var i = 0; i < itemCount; i++)
        {
            switch (FuzzReader.ReadByte(ref data) % 3)
            {
                case 0:
                    var literal = ReadCharacter(ref data);
                    builder.Append(Escape(literal, isInClass: true));
                    predicates.Add(character => character == literal);
                    break;

                case 1:
                    var low = ReadCharacter(ref data);
                    var high = ReadCharacter(ref data);
                    if (high < low)
                    {
                        (low, high) = (high, low);
                    }

                    builder.Append(Escape(low, isInClass: true)).Append('-').Append(Escape(high, isInClass: true));
                    predicates.Add(character => character >= low && character <= high);
                    break;

                default:
                    var (text, predicate) = ReadCategory(ref data);
                    builder.Append(text);
                    predicates.Add(predicate);
                    break;
            }
        }

        if ((options & 4) is not 0)
        {
            builder.Append('-');
            predicates.Add(character => character.Value is '-');
        }

        return new SetNode(builder.Append(']').ToString(), character => predicates.Exists(predicate => predicate(character)) != isNegated);
    }

    private static string Escape(Rune character, bool isInClass)
    {
        return character.Value switch
        {
            '\n' => "\\n",
            '\r' => "\\r",
            '\t' => "\\t",

            // "^" is a character like any other outside a class
            '^' when !isInClass => "^",
            '(' or ')' or '*' or '+' or '-' or '.' or '?' or '[' or '\\' or ']' or '^' or '{' or '|' or '}' => "\\" + character,
            _ => character.ToString(),
        };
    }

    private static IEnumerable<(string Name, byte[] Data)> GetRegexpSeeds()
    {
        const byte Literal = 5;
        const byte Group = 0;
        byte a = (byte)Array.IndexOf(Characters, new Rune('a'));
        byte b = (byte)Array.IndexOf(Characters, new Rune('b'));
        byte emoji = (byte)Array.IndexOf(Characters, new Rune(0x1F600));
        byte deseret = (byte)Array.IndexOf(Characters, new Rune(0x10400));
        yield return ("empty", []);
        yield return ("literal", [0, 2, Literal, a, 0, Literal, b, 0, a, b]);
        yield return ("dot", [0, 1, 1, 6, 1, 3, a, emoji, b]);
        yield return ("category", [0, 1, 2, 0, 1, 2, deseret, deseret]);
        yield return ("complement", [0, 1, 2, 1, 0, 1, emoji, a, emoji]);
        yield return ("class", [0, 1, 3, 8, 1, a, b, 0, emoji, 2, a, emoji, b]);
        yield return ("negated class", [0, 1, 3, 9, 1, a, emoji, 2, 0, 0, 1, emoji, AnyCharacter, 0x01, 0xF6, 0x51]);
        yield return ("groups", [1, 1, Group, 1, 1, Literal, a, 1, 1, Literal, b, 0, 5, 2, 1, Literal, emoji, 0, a, b, a, b]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetRegexpTextSeeds()
    {
        (string Pattern, string Value)[] seeds =
        [
            ("a|b", "b"), ("(ab)+", "abab"), ("a{2,3}", "aa"), ("[^a]", "😀"), (@"\p{L}{1,50}", "a\U00010400"), ("[😀-🙏]+", "😀🙏"), (@"\d+", "12"), ("a{1000000}", "a"),
            ("a{99999999999}", "a"), ("(((a)))", "a"), ("[-a-]", "-"), (@"[\p{Lu}\P{L}]", "é"), (@"\p{Cs}", "a"), ("^a$", "^a$"), (".", "\uE000"), ("", ""), ("(", "("), ("[a-", "a"),
            (@"a|b|\P{Nd}|\p{Nd}|[^\P{L}a]", "1"),
        ];

        foreach (var (pattern, value) in seeds)
        {
            yield return (pattern, [.. FuzzText.Encode(pattern), Separator, .. FuzzText.Encode(value)]);
        }
    }

    /// <summary>A part of a pattern. A matcher maps the positions where the part may start to the ones where it may end.</summary>
    private abstract class Node
    {
        /// <summary>Gets the number of parts once the repetitions are expanded.</summary>
        public abstract long Size { get; }

        public abstract void Write(StringBuilder builder);

        public abstract bool[] Match(Rune[] value, bool[] starts);
    }

    private sealed class SetNode(string text, Func<Rune, bool> predicate) : Node
    {
        public override long Size => 1;

        public override void Write(StringBuilder builder) => builder.Append(text);

        public override bool[] Match(Rune[] value, bool[] starts)
        {
            var ends = new bool[starts.Length];
            for (var i = 0; i < value.Length; i++)
            {
                ends[i + 1] = starts[i] && predicate(value[i]);
            }

            return ends;
        }
    }

    private sealed class RepeatNode(Node node, int minimum, int maximum, string quantifier) : Node
    {
        public override long Size => node.Size * Math.Max(1, maximum is int.MaxValue ? minimum + 1 : maximum);

        public override void Write(StringBuilder builder)
        {
            node.Write(builder);
            builder.Append(quantifier);
        }

        public override bool[] Match(Rune[] value, bool[] starts)
        {
            var current = starts;
            for (var i = 0; i < minimum; i++)
            {
                current = node.Match(value, current);
            }

            var ends = (bool[])current.Clone();
            for (var i = minimum; i < maximum; i++)
            {
                current = node.Match(value, current);
                var hasNewEnd = false;
                for (var j = 0; j < ends.Length; j++)
                {
                    // The positions that were already reached give nothing new
                    current[j] &= !ends[j];
                    ends[j] |= current[j];
                    hasNewEnd |= current[j];
                }

                if (!hasNewEnd)
                    break;
            }

            return ends;
        }
    }

    private sealed class AlternationNode(List<List<RepeatNode>> branches, bool isGroup) : Node
    {
        public override long Size => 1 + branches.Sum(branch => 1 + branch.Sum(piece => piece.Size));

        public override void Write(StringBuilder builder)
        {
            if (isGroup)
            {
                builder.Append('(');
            }

            for (var i = 0; i < branches.Count; i++)
            {
                if (i > 0)
                {
                    builder.Append('|');
                }

                foreach (var piece in branches[i])
                {
                    piece.Write(builder);
                }
            }

            if (isGroup)
            {
                builder.Append(')');
            }
        }

        public override bool[] Match(Rune[] value, bool[] starts)
        {
            var ends = new bool[starts.Length];
            foreach (var branch in branches)
            {
                var current = starts;
                foreach (var piece in branch)
                {
                    current = piece.Match(value, current);
                }

                for (var i = 0; i < ends.Length; i++)
                {
                    ends[i] |= current[i];
                }
            }

            return ends;
        }
    }
}
