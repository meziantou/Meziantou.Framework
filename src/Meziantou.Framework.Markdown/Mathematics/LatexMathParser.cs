using System.Globalization;
using System.Text;

namespace Meziantou.Framework.Markdown.Mathematics;

/// <summary>Converts the LaTeX of a formula to MathML.</summary>
internal sealed partial class LatexMathParser
{
    private const int MaximumDepth = 256;

    private readonly string _math;
    private readonly bool _strict;
    private readonly TextSpan _span;
    private readonly LatexMathTokenizer _tokenizer;
    private readonly Stack<LatexMathToken> _pending = new();
    private int _depth;

    // The constructs that are open, which tell whether a token that ends one of them is expected
    private int _openBraces;

    private LatexMathParser(string math, bool strict, TextSpan span)
    {
        _math = math;
        _strict = strict;
        _span = span;
        _tokenizer = new LatexMathTokenizer(math);
    }

    /// <exception cref="MarkdownMathException">The LaTeX is not supported, and <paramref name="strict"/> is <see langword="true"/>.</exception>
    public static List<MathMLNode> Parse(string math, bool strict, TextSpan span)
    {
        var parser = new LatexMathParser(math, strict, span);
        return parser.ParseFormula();
    }

    /// <summary>Every construct that is not supported goes through this method: it is what strict mode throws for.</summary>
    private MathMLNode ReportError(string source, int position, string reason)
    {
        if (_strict)
        {
            var before = _math.AsSpan(0, position);
            var line = before.Count('\n') + 1;
            var column = position - (before.LastIndexOf('\n') + 1) + 1;
            throw new MarkdownMathException(string.Create(CultureInfo.InvariantCulture, $"{reason}: '{source}' at line {line}, column {column} of the formula"), _math, position, _span);
        }

        return MathMLNode.Element("merror", MathMLNode.Token("mtext", source));
    }

    private LatexMathToken Read() => _pending.TryPop(out var token) ? token : _tokenizer.Read();

    private LatexMathToken Peek()
    {
        if (!_pending.TryPeek(out var token))
        {
            token = _tokenizer.Read();
            _pending.Push(token);
        }

        return token;
    }

    private LatexMathToken PeekNonSpace()
    {
        SkipSpaces();
        return Peek();
    }

    private void SkipSpaces()
    {
        while (Peek().Kind == LatexMathTokenKind.Space)
        {
            _ = Read();
        }
    }

    // The nodes up to the end of the formula or to a token that ends a construct that is open
    private List<MathMLNode> ParseNodes()
    {
        var nodes = new List<MathMLNode>();
        List<MathMLNode>? numerator = null;
        LatexMathToken fraction = default;
        while (true)
        {
            var token = PeekNonSpace();
            if (IsEnd(token))
            {
                break;
            }

            if (token.Kind == LatexMathTokenKind.CloseBrace)
            {
                _ = Read();
                nodes.Add(ReportError("}", token.Position, "Unexpected closing brace"));
                continue;
            }

            if (IsInfixFraction(token))
            {
                _ = Read();
                if (numerator is not null)
                {
                    nodes.Add(ReportError(token.Text, token.Position, "Ambiguous fraction"));
                    continue;
                }

                fraction = token;
                numerator = nodes;
                nodes = [];
                continue;
            }

            if (token.Kind == LatexMathTokenKind.Command && GetAlphabetSwitch(token.Text) is var alphabet and not LatexMathAlphabet.None)
            {
                _ = Read();
                _alphabet = alphabet;
                continue;
            }

            AddNode(nodes, ParseScripts());
        }

        return numerator is null ? nodes : [CreateInfixFraction(fraction, numerator, nodes)];
    }

    private bool IsEnd(LatexMathToken token) => token.Kind switch
    {
        LatexMathTokenKind.End => true,
        LatexMathTokenKind.CloseBrace => _openBraces > 0,
        LatexMathTokenKind.Command => token.Text switch
        {
            "\\right" or "\\middle" => _openFences > 0,
            "\\end" => _openTables > 0,
            _ => IsRowSeparator(token) && (_openTables > 0 || _depth == 0),
        },
        LatexMathTokenKind.Alignment => _openTables > 0,
        LatexMathTokenKind.Character => (_openTextMath > 0 && token.Text == "$") || token.Text == _stopCharacter,
        _ => false,
    };

    private static bool IsInfixFraction(LatexMathToken token) => token is { Kind: LatexMathTokenKind.Command, Text: "\\over" or "\\atop" or "\\choose" or "\\brace" or "\\brack" };

    private static MathMLNode CreateInfixFraction(LatexMathToken token, List<MathMLNode> numerator, List<MathMLNode> denominator)
    {
        var fraction = MathMLNode.Element("mfrac", MathMLNode.Row(numerator), MathMLNode.Row(denominator));
        if (token.Text == "\\over")
        {
            return fraction;
        }

        fraction.Attributes = " linethickness=\"0\"";
        return token.Text switch
        {
            "\\choose" => Fence("(", fraction, ")"),
            "\\brace" => Fence("{", fraction, "}"),
            "\\brack" => Fence("[", fraction, "]"),
            _ => fraction,
        };
    }

    private static MathMLNode Fence(string open, MathMLNode content, string close) => MathMLNode.Element(
        "mrow",
        MathMLNode.Token("mo", open, MathAtomClass.Open, " form=\"prefix\""),
        content,
        MathMLNode.Token("mo", close, MathAtomClass.Close, " form=\"postfix\""));

    // A binary operator that follows no operand is a sign
    private static void AddNode(List<MathMLNode> nodes, MathMLNode node)
    {
        if (node is { Name: "mo", Class: MathAtomClass.Binary } && nodes is [.., { Class: MathAtomClass.Binary or MathAtomClass.Relation or MathAtomClass.Open or MathAtomClass.Punctuation or MathAtomClass.Operator }])
        {
            node.Attributes += " form=\"prefix\"";
            node.Class = MathAtomClass.Ordinary;
        }

        nodes.Add(node);
    }

    // An atom with its scripts
    private MathMLNode ParseScripts()
    {
        var first = Peek();
        var node = first.Kind is LatexMathTokenKind.Superscript or LatexMathTokenKind.Subscript || first.IsCharacter('\'') ? MathMLNode.Element("mrow") : ParseAtom();
        MathMLNode? subscript = null;
        List<MathMLNode>? superscript = null;
        var hasSuperscript = false;
        while (true)
        {
            var token = PeekNonSpace();
            if (token.IsCharacter('\'') && !hasSuperscript)
            {
                (superscript ??= []).Add(ParsePrimes());
            }
            else if (token.Kind == LatexMathTokenKind.Superscript && !hasSuperscript)
            {
                _ = Read();
                hasSuperscript = true;
                (superscript ??= []).Add(ParseArgument(token));
            }
            else if (token.Kind == LatexMathTokenKind.Subscript && subscript is null)
            {
                _ = Read();
                subscript = ParseArgument(token);
            }
            else if (token.IsCommand("\\limits") || token.IsCommand("\\nolimits"))
            {
                _ = Read();
                if (node.Class != MathAtomClass.Operator)
                {
                    node = MathMLNode.Element("mrow", node, ReportError(token.Text, token.Position, "Limits without an operator"));
                    break;
                }

                node.HasLimits = token.Text == "\\limits";
                if (node is { Name: "mo", HasLimits: true } && !node.Attributes.Contains(" movablelimits=\"false\"", StringComparison.Ordinal))
                {
                    node.Attributes = node.Attributes.Replace(" movablelimits=\"true\"", "", StringComparison.Ordinal) + " movablelimits=\"false\"";
                }
            }
            else if (token.Kind is LatexMathTokenKind.Superscript or LatexMathTokenKind.Subscript || token.IsCharacter('\''))
            {
                _ = Read();
                var error = ReportError(token.Text, token.Position, token.Kind == LatexMathTokenKind.Subscript ? "Double subscript" : "Double superscript");
                var result = MathMLNode.Element("mrow", AttachScripts(node, subscript, superscript), error);
                result.Class = node.Class;
                return result;
            }
            else
            {
                break;
            }
        }

        return AttachScripts(node, subscript, superscript);
    }

    private static MathMLNode AttachScripts(MathMLNode node, MathMLNode? subscript, List<MathMLNode>? superscript)
    {
        MathMLNode result;
        switch (subscript, superscript)
        {
            case (null, null):
                return node;
            case (not null, null):
                result = MathMLNode.Element(node.HasLimits ? "munder" : "msub", node, subscript);
                break;
            case (null, not null):
                result = MathMLNode.Element(node.HasLimits ? "mover" : "msup", node, MathMLNode.Row(superscript));
                break;
            default:
                result = MathMLNode.Element(node.HasLimits ? "munderover" : "msubsup", node, subscript, MathMLNode.Row(superscript));
                break;
        }

        result.Class = node.Class;
        return result;
    }

    private MathMLNode ParsePrimes()
    {
        var count = 0;
        while (Peek().IsCharacter('\''))
        {
            _ = Read();
            count++;
        }

        return MathMLNode.Token("mo", count switch { 2 => "\u2033", 3 => "\u2034", 4 => "\u2057", _ => new string('\u2032', count) }, attributes: " lspace=\"0\" rspace=\"0\"");
    }

    // The argument of a command or of a script: a group or an atom without scripts. A number is its first digit, as in TeX.
    private MathMLNode ParseArgument(LatexMathToken owner)
    {
        var token = PeekNonSpace();
        if (token.Kind is LatexMathTokenKind.End or LatexMathTokenKind.CloseBrace or LatexMathTokenKind.Alignment or LatexMathTokenKind.Superscript or LatexMathTokenKind.Subscript || IsInfixFraction(token) || IsEnd(token))
        {
            return ReportError(owner.Text, owner.Position, "Missing argument");
        }

        if (token.Kind == LatexMathTokenKind.Character && char.IsAsciiDigit(token.Text[0]))
        {
            _ = Read();
            return ApplyAlphabet(MathMLNode.Token("mn", token.Text));
        }

        // The braces of an argument are not a group: {=} is still a relation
        var node = ParseAtom();
        return token.Kind == LatexMathTokenKind.OpenBrace && node is { Name: "mrow", Class: MathAtomClass.Ordinary, Children: [var child] } ? child : node;
    }

    private MathMLNode ParseAtom()
    {
        if (_depth >= MaximumDepth)
        {
            return ReportRemaining();
        }

        _depth++;
        try
        {
            var token = Read();
            return token.Kind switch
            {
                LatexMathTokenKind.OpenBrace => ParseGroup(token),
                LatexMathTokenKind.Command => ParseCommand(token),
                LatexMathTokenKind.Character => ParseCharacter(token),
                _ => ReportError(token.Text, token.Position, "Unexpected character"),
            };
        }
        finally
        {
            _depth--;
        }
    }

    // Nothing is read after the error: the rest of the formula is in it
    private MathMLNode ReportRemaining()
    {
        var token = Peek();
        var source = _math[token.Position..];
        var error = ReportError(source, token.Position, "The formula is nested too deeply");
        _pending.Clear();
        _tokenizer.Position = _math.Length;
        return error;
    }

    private MathMLNode ParseGroup(LatexMathToken open)
    {
        var alphabet = _alphabet;
        var stop = _stopCharacter;
        _stopCharacter = null;
        _openBraces++;
        var nodes = ParseNodes();
        _openBraces--;
        _stopCharacter = stop;
        _alphabet = alphabet;
        if (Peek().Kind == LatexMathTokenKind.CloseBrace)
        {
            _ = Read();
        }
        else
        {
            nodes.Add(ReportError("{", open.Position, "Unclosed group"));
        }

        // A group is an ordinary atom, whatever its content
        return nodes is [{ Class: MathAtomClass.Ordinary } node] ? node : new MathMLNode("mrow") { Children = nodes };
    }

    private MathMLNode ParseCharacter(LatexMathToken token)
    {
        if (char.IsAsciiDigit(token.Text[0]))
        {
            return ParseNumber(token);
        }

        if (LatexMathSymbols.TryCreateCharacter(token.Text, out var node))
        {
            return ApplyAlphabet(node);
        }

        var rune = Rune.GetRuneAt(token.Text, 0);
        return ApplyAlphabet(MathMLNode.Token(Rune.IsLetter(rune) ? "mi" : Rune.IsDigit(rune) ? "mn" : "mtext", token.Text));
    }

    // A decimal separator is part of the number only before a digit
    private MathMLNode ParseNumber(LatexMathToken token)
    {
        var builder = new StringBuilder(token.Text);
        while (true)
        {
            var next = Peek();
            if (next.Kind != LatexMathTokenKind.Character)
            {
                break;
            }

            if (char.IsAsciiDigit(next.Text[0]))
            {
                builder.Append(Read().Text);
                continue;
            }

            if (next.IsCharacter('.'))
            {
                var dot = Read();
                var isDecimal = Peek() is { Kind: LatexMathTokenKind.Character } digit && char.IsAsciiDigit(digit.Text[0]);
                if (isDecimal)
                {
                    builder.Append('.');
                    continue;
                }

                _pending.Push(dot);
            }

            break;
        }

        return ApplyAlphabet(MathMLNode.Token("mn", builder.ToString()));
    }

    private MathMLNode ParseCommand(LatexMathToken token)
    {
        if (LatexMathSymbols.TryCreateCommand(token.Text, out var symbol))
        {
            return ApplyAlphabet(symbol);
        }

        return token.Text switch
        {
            "\\frac" => ParseFraction(token),
            "\\dfrac" => Style(ParseFraction(token), displayStyle: true),
            "\\tfrac" => Style(ParseFraction(token), displayStyle: false),
            "\\binom" => ParseBinomial(token),
            "\\dbinom" => Style(ParseBinomial(token), displayStyle: true),
            "\\tbinom" => Style(ParseBinomial(token), displayStyle: false),
            "\\sqrt" => ParseRoot(token),
            _ => ParseFunction(token) ?? ReportError(token.Text, token.Position, "Unsupported command"),
        };
    }

    private MathMLNode ParseFraction(LatexMathToken token)
    {
        var numerator = ParseArgument(token);
        return MathMLNode.Element("mfrac", numerator, ParseArgument(token));
    }

    private MathMLNode ParseBinomial(LatexMathToken token)
    {
        var fraction = ParseFraction(token);
        fraction.Attributes = " linethickness=\"0\"";
        return Fence("(", fraction, ")");
    }

    private static MathMLNode Style(MathMLNode node, bool displayStyle)
    {
        var style = MathMLNode.Element("mstyle", node);
        style.Attributes = displayStyle ? " displaystyle=\"true\" scriptlevel=\"0\"" : " displaystyle=\"false\" scriptlevel=\"0\"";
        return style;
    }

    private MathMLNode ParseRoot(LatexMathToken token)
    {
        if (!PeekNonSpace().IsCharacter('['))
        {
            return MathMLNode.Element("msqrt", ParseArgument(token));
        }

        var index = ParseOptionalArgument(token);
        return MathMLNode.Element("mroot", ParseArgument(token), index);
    }

    // [...], whose ] ends the argument only outside of the braces
    private MathMLNode ParseOptionalArgument(LatexMathToken owner)
    {
        _ = Read();
        var braces = _openBraces;
        var nodes = new List<MathMLNode>();
        while (true)
        {
            var token = PeekNonSpace();
            if (token.IsCharacter(']'))
            {
                _ = Read();
                break;
            }

            if (token.Kind == LatexMathTokenKind.CloseBrace && braces == 0)
            {
                _ = Read();
                nodes.Add(ReportError("}", token.Position, "Unexpected closing brace"));
                continue;
            }

            if (IsEnd(token))
            {
                nodes.Add(ReportError(owner.Text, owner.Position, "Unclosed optional argument"));
                break;
            }

            AddNode(nodes, ParseScripts());
        }

        return MathMLNode.Row(nodes);
    }
}
