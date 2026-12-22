using System.Runtime.InteropServices;

namespace Meziantou.Framework.Json.Internals;

/// <summary>Translates an I-Regexp (RFC 9485) into an equivalent .NET regular expression.</summary>
/// <remarks>
/// <para>
/// RFC 9485 §4 gives I-Regexp the semantics of an XSD regular expression, so everything .NET layers on top of
/// that subset - <c>^</c> and <c>$</c> as anchors, <c>\d</c>, <c>(?:</c>, inline options, backreferences - is not
/// part of the language. Handing a pattern straight to <see cref="System.Text.RegularExpressions.Regex"/> would
/// therefore both accept patterns that are not I-Regexps and change the meaning of ones that are, so the pattern
/// is parsed against the RFC 9485 grammar and re-emitted rather than patched up.
/// </para>
/// <para>
/// An I-Regexp matches a sequence of Unicode scalar values whereas .NET matches a sequence of UTF-16 code units, so a
/// supplementary character must count as one unit instead of two. Listing the surrogate pairs that each <c>.</c>,
/// character class or <c>\p{...}</c> covers would make the automaton several times larger, and .NET limits its size. The
/// supplementary characters are instead replaced in the input by one code unit each, taken from the surrogates, which
/// stand for no character: see <see cref="IRegexpAlphabet"/>. The pattern matches these code units, so every construct that
/// matches one character stays a single character class.
/// </para>
/// </remarks>
internal static class IRegexpTranslator
{
    /// <summary>The maximum length of a pattern. Translating and compiling one takes a time proportional to its length.</summary>
    internal const int MaxPatternLength = 64 * 1024;

    internal const int MaxScalarValue = 0x10FFFF;
    internal const int FirstSurrogate = 0xD800;
    internal const int LastSurrogate = 0xDFFF;
    internal const int FirstSupplementary = 0x10000;
    private const int LastBmp = 0xFFFF;

    /// <summary>
    /// Maximum group nesting. .NET recurses into the groups of a pattern, so an unbounded depth could overflow the stack,
    /// which cannot be caught and terminates the process. The value matches the nesting depth the JSONPath parser itself
    /// allows.
    /// </summary>
    private const int MaxGroupNestingDepth = 64;

    /// <summary>
    /// A character class that matches nothing, for a set that turned out to be empty. <c>(?!)</c> would read
    /// better but <see cref="System.Text.RegularExpressions.RegexOptions.NonBacktracking"/> rejects lookarounds.
    /// </summary>
    private const string EmptySetPattern = @"[^\u0000-\uFFFF]";

    /// <summary>The categories a character can have: all of them but <see cref="UnicodeCategory.Surrogate"/>.</summary>
    private const int AllCategories = ((1 << ((int)UnicodeCategory.OtherNotAssigned + 1)) - 1) & ~(1 << (int)UnicodeCategory.Surrogate);

    /// <summary>The name of each category in a .NET pattern, by <see cref="UnicodeCategory"/> value.</summary>
    private static readonly string[] CategoryNames =
    [
        "Lu", "Ll", "Lt", "Lm", "Lo", "Mn", "Mc", "Me", "Nd", "Nl", "No", "Zs", "Zl", "Zp", "Cc",
        "Cf", "Cs", "Co", "Pc", "Pd", "Ps", "Pe", "Pi", "Pf", "Po", "Sm", "Sc", "Sk", "So", "Cn",
    ];

    /// <summary>What <c>.</c> matches: any scalar value but LF and CR (RFC 9485 §5.3).</summary>
    private static readonly IRegexpCharSet DotSet = new([new('\n', '\n'), new('\r', '\r')], categories: 0, isNegated: true);

    /// <summary>Translates an I-Regexp into a .NET pattern.</summary>
    /// <param name="pattern">The I-Regexp, as written in the JSONPath query.</param>
    /// <param name="anchored">Whether the result must match the whole string (<c>match()</c>) or any substring (<c>search()</c>).</param>
    /// <returns>The .NET pattern, and the alphabet its input must be written in.</returns>
    /// <exception cref="FormatException"><paramref name="pattern"/> is not a valid I-Regexp.</exception>
    /// <exception cref="NotSupportedException"><paramref name="pattern"/> exceeds a limit of the translation.</exception>
    public static (string Pattern, IRegexpAlphabet Alphabet) Translate(string pattern, bool anchored)
    {
        var parser = Parse(pattern);
        var alphabet = IRegexpAlphabet.Create(parser.Sets);
        var classes = new string[parser.Sets.Count];
        for (var i = 0; i < classes.Length; i++)
        {
            classes[i] = BuildClass(parser.Sets[i], alphabet.GetCodeUnits(i));
        }

        var builder = new StringBuilder(parser.Text.Length * 2);

        // RFC 9485 §5.4. \A and \z rather than ^ and $, which would also let a final line feed go unmatched.
        if (anchored)
        {
            builder.Append(@"\A(?:");
        }

        var position = 0;
        foreach (var (textPosition, set) in parser.SetPositions)
        {
            builder.Append(parser.Text, position, textPosition - position).Append(classes[set]);
            position = textPosition;
        }

        builder.Append(parser.Text, position, parser.Text.Length - position);
        if (anchored)
        {
            builder.Append(@")\z");
        }

        return (builder.ToString(), alphabet);
    }

    private static Parser Parse(string pattern)
    {
        if (pattern.Length > MaxPatternLength)
            throw new NotSupportedException($"The I-Regexp is longer than {MaxPatternLength} characters.");

        var parser = new Parser(pattern);
        parser.ParsePattern();
        return parser;
    }

    /// <summary>Builds the character class for a set of scalar values.</summary>
    /// <param name="set">The set.</param>
    /// <param name="codeUnits">The code units that stand for the supplementary characters of the set, in increasing order.</param>
    private static string BuildClass(IRegexpCharSet set, List<int> codeUnits)
    {
        var builder = new StringBuilder(set.IsNegated ? "[^" : "[");
        var emptyLength = builder.Length;
        foreach (var range in set.Ranges)
        {
            if (range.Low > LastBmp)
                break;

            AppendClassRange(builder, range.Low, Math.Min(range.High, LastBmp));
        }

        for (var i = 0; i < CategoryNames.Length; i++)
        {
            if ((set.Categories & (1 << i)) is not 0)
            {
                builder.Append(@"\p{").Append(CategoryNames[i]).Append('}');
            }
        }

        // A negated class lists what it does not match: the surrogates that stand for no character of the set
        var next = FirstSurrogate;
        for (var i = 0; i < codeUnits.Count;)
        {
            var low = codeUnits[i];
            var high = low;
            i++;
            while (i < codeUnits.Count && codeUnits[i] == high + 1)
            {
                high++;
                i++;
            }

            if (!set.IsNegated)
            {
                AppendClassRange(builder, low, high);
            }
            else if (low > next)
            {
                AppendClassRange(builder, next, low - 1);
            }

            next = high + 1;
        }

        if (set.IsNegated)
        {
            AppendClassRange(builder, next, LastSurrogate);
        }

        return builder.Length == emptyLength ? EmptySetPattern : builder.Append(']').ToString();
    }

    private static void AppendClassRange(StringBuilder builder, int low, int high)
    {
        AppendEscapedChar(builder, low);
        if (high == low)
        {
            return;
        }

        // A two-value range reads better spelled out than as a range.
        if (high > low + 1)
        {
            builder.Append('-');
        }

        AppendEscapedChar(builder, high);
    }

    private static void AppendEscapedChar(StringBuilder builder, int value)
    {
        if (value is (>= '0' and <= '9') or (>= 'A' and <= 'Z') or (>= 'a' and <= 'z'))
        {
            builder.Append((char)value);
            return;
        }

        builder.Append(CultureInfo.InvariantCulture, $@"\u{value:X4}");
    }

    /// <summary>Drops the surrogate code points, which are not scalar values, then sorts and merges.</summary>
    private static List<ScalarRange> NormalizeScalarRanges(List<ScalarRange> ranges)
    {
        var scalars = new List<ScalarRange>(ranges.Count);
        foreach (var range in ranges)
        {
            AddScalarRange(scalars, range.Low, range.High);
        }

        scalars.Sort(static (x, y) => x.Low.CompareTo(y.Low));

        var merged = new List<ScalarRange>(scalars.Count);
        foreach (var range in scalars)
        {
            if (merged.Count > 0 && range.Low <= merged[^1].High + 1)
            {
                if (range.High > merged[^1].High)
                {
                    merged[^1] = new ScalarRange(merged[^1].Low, range.High);
                }

                continue;
            }

            merged.Add(range);
        }

        return merged;
    }

    private static void AddScalarRange(List<ScalarRange> ranges, int low, int high)
    {
        if (low > LastSurrogate || high < FirstSurrogate)
        {
            ranges.Add(new ScalarRange(low, high));
            return;
        }

        if (low < FirstSurrogate)
        {
            ranges.Add(new ScalarRange(low, FirstSurrogate - 1));
        }

        if (high > LastSurrogate)
        {
            ranges.Add(new ScalarRange(LastSurrogate + 1, high));
        }
    }

    /// <summary>Maps an <c>IsCategory</c> to the <see cref="UnicodeCategory"/> values it stands for.</summary>
    /// <param name="charProp">The text between <c>\p{</c> and <c>}</c>.</param>
    /// <returns>
    /// A bit mask of <see cref="UnicodeCategory"/> values, without <see cref="UnicodeCategory.Surrogate"/>, or 0 when
    /// <paramref name="charProp"/> is not an <c>IsCategory</c>.
    /// </returns>
    private static int GetCategoryMask(string charProp)
    {
        return charProp switch
        {
            "L" => Mask(UnicodeCategory.UppercaseLetter, UnicodeCategory.LowercaseLetter, UnicodeCategory.TitlecaseLetter, UnicodeCategory.ModifierLetter, UnicodeCategory.OtherLetter),
            "Lu" => Mask(UnicodeCategory.UppercaseLetter),
            "Ll" => Mask(UnicodeCategory.LowercaseLetter),
            "Lt" => Mask(UnicodeCategory.TitlecaseLetter),
            "Lm" => Mask(UnicodeCategory.ModifierLetter),
            "Lo" => Mask(UnicodeCategory.OtherLetter),
            "M" => Mask(UnicodeCategory.NonSpacingMark, UnicodeCategory.SpacingCombiningMark, UnicodeCategory.EnclosingMark),
            "Mn" => Mask(UnicodeCategory.NonSpacingMark),
            "Mc" => Mask(UnicodeCategory.SpacingCombiningMark),
            "Me" => Mask(UnicodeCategory.EnclosingMark),
            "N" => Mask(UnicodeCategory.DecimalDigitNumber, UnicodeCategory.LetterNumber, UnicodeCategory.OtherNumber),
            "Nd" => Mask(UnicodeCategory.DecimalDigitNumber),
            "Nl" => Mask(UnicodeCategory.LetterNumber),
            "No" => Mask(UnicodeCategory.OtherNumber),
            "P" => Mask(UnicodeCategory.ConnectorPunctuation, UnicodeCategory.DashPunctuation, UnicodeCategory.OpenPunctuation, UnicodeCategory.ClosePunctuation, UnicodeCategory.InitialQuotePunctuation, UnicodeCategory.FinalQuotePunctuation, UnicodeCategory.OtherPunctuation),
            "Pc" => Mask(UnicodeCategory.ConnectorPunctuation),
            "Pd" => Mask(UnicodeCategory.DashPunctuation),
            "Pe" => Mask(UnicodeCategory.ClosePunctuation),
            "Pf" => Mask(UnicodeCategory.FinalQuotePunctuation),
            "Pi" => Mask(UnicodeCategory.InitialQuotePunctuation),
            "Po" => Mask(UnicodeCategory.OtherPunctuation),
            "Ps" => Mask(UnicodeCategory.OpenPunctuation),
            "Z" => Mask(UnicodeCategory.SpaceSeparator, UnicodeCategory.LineSeparator, UnicodeCategory.ParagraphSeparator),
            "Zl" => Mask(UnicodeCategory.LineSeparator),
            "Zp" => Mask(UnicodeCategory.ParagraphSeparator),
            "Zs" => Mask(UnicodeCategory.SpaceSeparator),
            "S" => Mask(UnicodeCategory.MathSymbol, UnicodeCategory.CurrencySymbol, UnicodeCategory.ModifierSymbol, UnicodeCategory.OtherSymbol),
            "Sc" => Mask(UnicodeCategory.CurrencySymbol),
            "Sk" => Mask(UnicodeCategory.ModifierSymbol),
            "Sm" => Mask(UnicodeCategory.MathSymbol),
            "So" => Mask(UnicodeCategory.OtherSymbol),
            "C" => Mask(UnicodeCategory.Control, UnicodeCategory.Format, UnicodeCategory.PrivateUse, UnicodeCategory.OtherNotAssigned),
            "Cc" => Mask(UnicodeCategory.Control),
            "Cf" => Mask(UnicodeCategory.Format),
            "Cn" => Mask(UnicodeCategory.OtherNotAssigned),
            "Co" => Mask(UnicodeCategory.PrivateUse),
            _ => 0,
        };

        static int Mask(params ReadOnlySpan<UnicodeCategory> categories)
        {
            var mask = 0;
            foreach (var category in categories)
            {
                mask |= 1 << (int)category;
            }

            return mask;
        }
    }

    [StructLayout(LayoutKind.Auto)]
    internal readonly struct ScalarRange
    {
        public ScalarRange(int low, int high)
        {
            Low = low;
            High = high;
        }

        public int Low { get; }

        public int High { get; }
    }

    /// <summary>A parser over the RFC 9485 §3 grammar that emits the .NET pattern as it goes, but for the sets of characters.</summary>
    private sealed class Parser
    {
        private readonly string _pattern;
        private readonly Dictionary<string, int> _setIndexes = new(StringComparer.Ordinal);
        private int _position;
        private string? _limitError;

        public Parser(string pattern)
        {
            _pattern = pattern;
        }

        /// <summary>Gets the .NET pattern without its sets of characters.</summary>
        public StringBuilder Text { get; } = new();

        /// <summary>Gets the distinct sets of characters.</summary>
        public List<IRegexpCharSet> Sets { get; } = [];

        /// <summary>Gets where each set goes in <see cref="Text"/>, in order, and its index in <see cref="Sets"/>.</summary>
        public List<(int TextPosition, int Set)> SetPositions { get; } = [];

        /// <exception cref="FormatException">The pattern is not a valid I-Regexp.</exception>
        /// <exception cref="NotSupportedException">The pattern is valid, but exceeds a limit.</exception>
        public void ParsePattern()
        {
            ParseAlternation();

            // Reported last, as an invalid pattern is not too large: it matches nothing
            if (_limitError is not null)
                throw new NotSupportedException(_limitError);
        }

        // i-regexp = branch *( "|" branch )
        // branch = *piece
        // piece = atom [ quantifier ]
        // The groups are counted instead of being parsed recursively, so that their nesting does not use the stack
        private void ParseAlternation()
        {
            var depth = 0;
            while (Peek() is { } ch)
            {
                switch (ch)
                {
                    case '|':
                        _position++;
                        Text.Append('|');
                        break;

                    case '(':
                        _position++;
                        depth++;
                        if (depth > MaxGroupNestingDepth)
                        {
                            _limitError ??= $"The groups of the I-Regexp are nested more than {MaxGroupNestingDepth} levels deep.";
                        }

                        // Not a non-capturing group: .NET simplifies the quantifiers of nested groups wrongly when they hold an
                        // empty branch, such as in "(?:a+|){2}", which does not match an empty string. A capturing group
                        // prevents the simplification, and costs nothing as the captures are not read.
                        Text.Append('(');
                        break;

                    case ')' when depth > 0:
                        _position++;
                        depth--;
                        Text.Append(')');
                        ParseQuantifier();
                        break;

                    default:
                        ParseAtom();
                        ParseQuantifier();
                        break;
                }
            }

            if (depth > 0)
            {
                throw Invalid("')' is missing");
            }
        }

        // atom = NormalChar / charClass / ( "(" i-regexp ")" ), without the groups
        private void ParseAtom()
        {
            var ch = _pattern[_position];
            switch (ch)
            {
                case '.':
                    _position++;
                    EmitSet(".", DotSet);
                    break;

                case '\\':
                    ParseEscapedAtom();
                    break;

                case '[':
                    ParseCharClassExpression();
                    break;

                // The characters NormalChar leaves out, but the ones handled above and in ParseAlternation. They can only
                // appear escaped, or - for a quantifier - after an atom.
                case ')' or '*' or '+' or '?' or ']' or '{' or '}':
                    throw Invalid($"'{ch}' is not allowed here");

                default:
                    EmitLiteral(ReadScalarValue());
                    break;
            }
        }

        // charClass = SingleCharEsc / charClassEsc, for the escapes that start an atom
        private void ParseEscapedAtom()
        {
            if (PeekAt(1) is not { } escaped)
            {
                throw Invalid("a trailing '\\' is not an escape");
            }

            if (escaped is 'p' or 'P')
            {
                var start = _position;
                var categories = ReadCategoryEscape();
                EmitSet(_pattern[start.._position], new IRegexpCharSet([], categories, isNegated: false));
                return;
            }

            _position += 2;
            EmitLiteral(TranslateSingleCharEscape(escaped));
        }

        // catEsc = "\p{" charProp "}" / complEsc = "\P{" charProp "}"
        private int ReadCategoryEscape()
        {
            var complement = _pattern[_position + 1] is 'P';
            _position += 2;
            Expect('{');

            var start = _position;
            while (Peek() is not (null or '}'))
            {
                _position++;
            }

            if (Peek() is null)
            {
                throw Invalid("the category escape is not closed by '}'");
            }

            var charProp = _pattern[start.._position];
            var categories = GetCategoryMask(charProp);
            if (categories is 0)
            {
                _position = start;
                throw Invalid($"'{charProp}' is not a Unicode category an I-Regexp can name");
            }

            _position++;
            return complement ? AllCategories & ~categories : categories;
        }

        // charClassExpr = "[" [ "^" ] ( "-" / CCE1 ) *CCE1 [ "-" ] "]"
        private void ParseCharClassExpression()
        {
            var start = _position;
            _position++;
            var negated = Peek() is '^';
            if (negated)
            {
                _position++;
            }

            var ranges = new List<ScalarRange>();
            var categories = 0;
            var items = 0;
            while (true)
            {
                if (Peek() is not { } ch)
                {
                    throw Invalid("the character class is not closed by ']'");
                }

                if (ch is ']')
                {
                    if (items is 0)
                    {
                        throw Invalid("an empty character class matches nothing");
                    }

                    _position++;
                    break;
                }

                if (ch is '-')
                {
                    // A "-" stands for itself only as the first or as the last item of the class.
                    if (items is not 0 && PeekAt(1) is not ']')
                    {
                        throw Invalid("'-' is not allowed here");
                    }

                    _position++;
                    ranges.Add(new ScalarRange('-', '-'));
                    items++;
                    continue;
                }

                if (ch is '\\' && PeekAt(1) is 'p' or 'P')
                {
                    categories |= ReadCategoryEscape();
                    items++;
                    continue;
                }

                var low = ReadCharClassChar();
                var high = low;
                if (Peek() is '-' && PeekAt(1) is not (null or ']'))
                {
                    _position++;
                    high = ReadCharClassChar();
                    if (high < low)
                    {
                        throw Invalid("the range ends below where it starts");
                    }
                }

                ranges.Add(new ScalarRange(low, high));
                items++;
            }

            EmitSet(_pattern[start.._position], new IRegexpCharSet(NormalizeScalarRanges(ranges), categories, negated));
        }

        // CCchar = ( %x00-2C / %x2E-5A / %x5E-D7FF / %xE000-10FFFF ) / SingleCharEsc
        private int ReadCharClassChar()
        {
            var ch = _pattern[_position];
            if (ch is '\\')
            {
                if (PeekAt(1) is not { } escaped)
                {
                    throw Invalid("a trailing '\\' is not an escape");
                }

                _position += 2;
                return TranslateSingleCharEscape(escaped);
            }

            if (ch is '[')
            {
                throw Invalid("'[' has to be escaped inside a character class");
            }

            // CCchar leaves "-" out: unescaped, it only stands for itself as the first or the last item of a
            // class, never as the end of a range.
            if (ch is '-')
            {
                throw Invalid("'-' has to be escaped to end a range");
            }

            return ReadScalarValue();
        }

        // quantifier = ( "*" / "+" / "?" ) / range-quantifier
        private void ParseQuantifier()
        {
            switch (Peek())
            {
                case '*' or '+' or '?':
                    Text.Append(_pattern[_position]);
                    _position++;
                    break;

                case '{':
                    ParseRangeQuantifier();
                    break;
            }
        }

        // range-quantifier = "{" QuantExact [ "," [ QuantExact ] ] "}"
        private void ParseRangeQuantifier()
        {
            _position++;
            var min = ReadQuantExact();
            var max = min;
            var hasMax = true;
            if (Peek() is ',')
            {
                _position++;
                hasMax = Peek() is not '}';
                if (hasMax)
                {
                    max = ReadQuantExact();
                }
            }

            Expect('}');

            // The numbers can be too large for an integer
            if (hasMax && (max.Length < min.Length || (max.Length == min.Length && max.SequenceCompareTo(min) < 0)))
            {
                throw Invalid($"the quantifier {{{min},{max}}} has a maximum below its minimum");
            }

            Text.Append('{').Append(min);
            if (!hasMax)
            {
                Text.Append(',');
            }
            else if (!max.SequenceEqual(min))
            {
                Text.Append(',').Append(max);
            }

            Text.Append('}');
        }

        // QuantExact = 1*%x30-39
        /// <summary>Reads the digits of a number, without its leading zeros.</summary>
        private ReadOnlySpan<char> ReadQuantExact()
        {
            var start = _position;
            while (Peek() is >= '0' and <= '9')
            {
                _position++;
            }

            if (_position == start)
            {
                throw Invalid("the quantifier needs a number");
            }

            var digits = _pattern.AsSpan(start, _position - start).TrimStart('0');
            if (digits.IsEmpty)
                return "0";

            if (!int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out _))
            {
                _limitError ??= "A quantifier of the I-Regexp is out of range.";
            }

            return digits;
        }

        /// <summary>Reads one scalar value, which the pattern holds as either one char or one surrogate pair.</summary>
        private int ReadScalarValue()
        {
            var ch = _pattern[_position];
            if (char.IsHighSurrogate(ch) && PeekAt(1) is { } next && char.IsLowSurrogate(next))
            {
                _position += 2;
                return char.ConvertToUtf32(ch, next);
            }

            if (char.IsSurrogate(ch))
            {
                // The grammar skips the surrogate code points: an unpaired one is not a scalar value.
                throw Invalid("an unpaired surrogate is not a Unicode scalar value");
            }

            _position++;
            return ch;
        }

        // SingleCharEsc = "\" ( %x28-2B / "-" / "." / "?" / %x5B-5E / "n" / "r" / "t" / %x7B-7D )
        private char TranslateSingleCharEscape(char escaped)
        {
            return escaped switch
            {
                '(' or ')' or '*' or '+' or '-' or '.' or '?' or '[' or '\\' or ']' or '^' or '{' or '|' or '}' => escaped,
                'n' => '\n',
                'r' => '\r',
                't' => '\t',
                _ => throw Invalid($"'\\{escaped}' is not an I-Regexp escape"),
            };
        }

        private void EmitLiteral(int scalar)
        {
            if (scalar <= LastBmp)
            {
                AppendEscapedChar(Text, scalar);
                return;
            }

            // One code unit stands for the pair, as for the other sets
            EmitSet(char.ConvertFromUtf32(scalar), new IRegexpCharSet([new ScalarRange(scalar, scalar)], categories: 0, isNegated: false));
        }

        // A pattern usually repeats a few sets, which are told apart by how the pattern writes them
        private void EmitSet(string source, IRegexpCharSet set)
        {
            if (!_setIndexes.TryGetValue(source, out var index))
            {
                index = Sets.Count;
                Sets.Add(set);
                _setIndexes.Add(source, index);
            }

            SetPositions.Add((Text.Length, index));
        }

        private void Expect(char expected)
        {
            if (Peek() != expected)
            {
                throw Invalid($"'{expected}' is missing");
            }

            _position++;
        }

        private char? Peek() => PeekAt(0);

        private char? PeekAt(int offset) => _position + offset < _pattern.Length ? _pattern[_position + offset] : null;

        private FormatException Invalid(string reason) => new($"The I-Regexp is not valid at position {_position}: {reason}.");
    }
}
