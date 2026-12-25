using System.Text;

namespace Meziantou.Framework.Markdown.Mathematics;

internal sealed partial class LatexMathParser
{
    private LatexMathAlphabet _alphabet;
    private int _openFences;
    private int _openTextMath;

    // The letters and the digits are the ones of the current alphabet
    private MathMLNode ApplyAlphabet(MathMLNode node)
    {
        if (_alphabet == LatexMathAlphabet.None || node.Text is null || node.Class == MathAtomClass.Operator || node.Name is not ("mi" or "mn"))
        {
            return node;
        }

        var text = LatexMathAlphabets.Map(_alphabet, node.Text, upright: node.Attributes.Length > 0);
        var attributes = node.Name == "mi" && _alphabet == LatexMathAlphabet.Roman ? " mathvariant=\"normal\"" : node.Attributes;
        return MathMLNode.Token(node.Name, text, node.Class, attributes);
    }

    private MathMLNode? ParseFunction(LatexMathToken token)
    {
        if (GetAlphabet(token.Text) is var alphabet and not LatexMathAlphabet.None)
        {
            var previous = _alphabet;
            _alphabet = alphabet;
            var content = ParseArgument(token);
            _alphabet = previous;
            return content;
        }

        if (GetAccent(token.Text) is ({ } accent, var stretchy))
        {
            return ParseAccent(token, accent, stretchy, under: false);
        }

        if (GetUnderAccent(token.Text) is { } underAccent)
        {
            return ParseAccent(token, underAccent, stretchy: true, under: true);
        }

        if (GetExtensibleArrow(token.Text) is { } arrow)
        {
            return ParseExtensibleArrow(token, arrow);
        }

        if (GetAtomClass(token.Text) is { } atomClass)
        {
            var node = MathMLNode.Element("mrow", ParseArgument(token));
            node.Class = atomClass;
            return node;
        }

        return token.Text switch
        {
            "\\left" => ParseFence(token),
            "\\begin" => ParseEnvironment(token),
            "\\end" => ParseEnd(token),
            "\\substack" => ParseSubstack(token),
            "\\right" or "\\middle" => ReportError(token.Text, token.Position, "Delimiter without \\left"),
            "\\big" or "\\bigl" or "\\bigr" or "\\bigm" => ParseBigDelimiter(token, "1.2em"),
            "\\Big" or "\\Bigl" or "\\Bigr" or "\\Bigm" => ParseBigDelimiter(token, "1.8em"),
            "\\bigg" or "\\biggl" or "\\biggr" or "\\biggm" => ParseBigDelimiter(token, "2.4em"),
            "\\Bigg" or "\\Biggl" or "\\Biggr" or "\\Biggm" => ParseBigDelimiter(token, "3em"),
            "\\not" or "\\centernot" => ParseNegation(token),
            "\\overset" => ParseStack(token, under: false, atomClass: null),
            "\\underset" => ParseStack(token, under: true, atomClass: null),
            "\\stackrel" => ParseStack(token, under: false, MathAtomClass.Relation),
            "\\stackbin" => ParseStack(token, under: false, MathAtomClass.Binary),
            "\\operatorname" or "\\operatornamewithlimits" => ParseOperatorName(token),
            "\\bmod" => MathMLNode.Token("mo", "mod", MathAtomClass.Binary, " lspace=\"0.2222em\" rspace=\"0.2222em\""),
            "\\pmod" => ParseModulo(token, "mod", parentheses: true),
            "\\pod" => ParseModulo(token, name: null, parentheses: true),
            "\\mod" => ParseModulo(token, "mod", parentheses: false),
            "\\text" or "\\textrm" or "\\textnormal" or "\\textup" or "\\textmd" or "\\mbox" or "\\hbox" => ParseText(token, LatexMathAlphabet.None),
            "\\textbf" => ParseText(token, LatexMathAlphabet.Bold),
            "\\textit" or "\\emph" => ParseText(token, LatexMathAlphabet.Italic),
            "\\textsf" => ParseText(token, LatexMathAlphabet.SansSerif),
            "\\texttt" => ParseText(token, LatexMathAlphabet.Monospace),
            _ => null,
        };
    }

    private static LatexMathAlphabet GetAlphabet(string command) => command switch
    {
        "\\mathrm" or "\\mathup" or "\\symrm" or "\\symup" => LatexMathAlphabet.Roman,
        "\\mathbf" or "\\bold" or "\\mathbfup" or "\\symbf" => LatexMathAlphabet.Bold,
        "\\mathit" or "\\mathnormal" or "\\symit" => LatexMathAlphabet.Italic,
        "\\mathbfit" => LatexMathAlphabet.BoldItalic,
        "\\boldsymbol" or "\\bm" or "\\pmb" => LatexMathAlphabet.BoldSymbol,
        "\\mathcal" or "\\mathscr" or "\\symcal" or "\\symscr" => LatexMathAlphabet.Script,
        "\\mathbfcal" or "\\mathbfscr" => LatexMathAlphabet.BoldScript,
        "\\mathbffrak" => LatexMathAlphabet.BoldFraktur,
        "\\mathbfsf" => LatexMathAlphabet.SansSerifBold,
        "\\mathfrak" or "\\frak" or "\\symfrak" => LatexMathAlphabet.Fraktur,
        "\\mathbb" or "\\Bbb" or "\\mathds" => LatexMathAlphabet.DoubleStruck,
        "\\mathsf" or "\\symsf" => LatexMathAlphabet.SansSerif,
        "\\mathsfit" => LatexMathAlphabet.SansSerifItalic,
        "\\mathtt" or "\\symtt" => LatexMathAlphabet.Monospace,
        _ => LatexMathAlphabet.None,
    };

    // The switches apply to the rest of the group
    private static LatexMathAlphabet GetAlphabetSwitch(string command) => command switch
    {
        "\\rm" => LatexMathAlphabet.Roman,
        "\\bf" => LatexMathAlphabet.Bold,
        "\\it" or "\\mit" => LatexMathAlphabet.Italic,
        "\\sf" => LatexMathAlphabet.SansSerif,
        "\\tt" => LatexMathAlphabet.Monospace,
        "\\cal" => LatexMathAlphabet.Script,
        _ => LatexMathAlphabet.None,
    };

    private static (string? Text, bool Stretchy) GetAccent(string command) => command switch
    {
        "\\acute" => ("\u00B4", false),
        "\\bar" => ("\u00AF", false),
        "\\breve" => ("\u02D8", false),
        "\\check" => ("\u02C7", false),
        "\\dot" => ("\u02D9", false),
        "\\ddot" => ("\u00A8", false),
        "\\dddot" => ("\u20DB", false),
        "\\ddddot" => ("\u20DC", false),
        "\\grave" => ("`", false),
        "\\hat" => ("^", false),
        "\\tilde" => ("~", false),
        "\\vec" => ("\u2192", false),
        "\\mathring" => ("\u02DA", false),
        "\\widehat" => ("^", true),
        "\\widetilde" => ("~", true),
        "\\widecheck" => ("\u02C7", true),
        "\\overline" => ("\u203E", true),
        "\\overbrace" => ("\u23DE", true),
        "\\overbracket" => ("\u23B4", true),
        "\\overgroup" or "\\overparen" or "\\wideparen" => ("\u23DC", true),
        "\\overlinesegment" => ("\u27DD", true),
        "\\overleftarrow" => ("\u2190", true),
        "\\overrightarrow" => ("\u2192", true),
        "\\overleftrightarrow" => ("\u2194", true),
        "\\Overrightarrow" => ("\u21D2", true),
        "\\overleftharpoon" => ("\u21BC", true),
        "\\overrightharpoon" => ("\u21C0", true),
        _ => (null, false),
    };

    private static string? GetUnderAccent(string command) => command switch
    {
        "\\underline" or "\\underbar" => "_",
        "\\underbrace" => "\u23DF",
        "\\underbracket" => "\u23B5",
        "\\undergroup" or "\\underparen" => "\u23DD",
        "\\underlinesegment" => "\u27DD",
        "\\underleftarrow" => "\u2190",
        "\\underrightarrow" => "\u2192",
        "\\underleftrightarrow" => "\u2194",
        "\\utilde" => "~",
        _ => null,
    };

    private static string? GetExtensibleArrow(string command) => command switch
    {
        "\\xleftarrow" => "\u2190",
        "\\xrightarrow" => "\u2192",
        "\\xLeftarrow" => "\u21D0",
        "\\xRightarrow" => "\u21D2",
        "\\xleftrightarrow" => "\u2194",
        "\\xLeftrightarrow" => "\u21D4",
        "\\xhookleftarrow" => "\u21A9",
        "\\xhookrightarrow" => "\u21AA",
        "\\xtwoheadleftarrow" => "\u219E",
        "\\xtwoheadrightarrow" => "\u21A0",
        "\\xleftharpoonup" => "\u21BC",
        "\\xleftharpoondown" => "\u21BD",
        "\\xrightharpoonup" => "\u21C0",
        "\\xrightharpoondown" => "\u21C1",
        "\\xleftrightharpoons" => "\u21CB",
        "\\xrightleftharpoons" => "\u21CC",
        "\\xtofrom" => "\u21C4",
        "\\xmapsto" => "\u21A6",
        "\\xlongequal" => "=",
        "\\xlongleftarrow" => "\u27F5",
        "\\xlongrightarrow" => "\u27F6",
        "\\xLongleftarrow" => "\u27F8",
        "\\xLongrightarrow" => "\u27F9",
        _ => null,
    };

    private static MathAtomClass? GetAtomClass(string command) => command switch
    {
        "\\mathord" or "\\mathinner" => MathAtomClass.Ordinary,
        "\\mathop" => MathAtomClass.Operator,
        "\\mathbin" => MathAtomClass.Binary,
        "\\mathrel" => MathAtomClass.Relation,
        "\\mathopen" => MathAtomClass.Open,
        "\\mathclose" => MathAtomClass.Close,
        "\\mathpunct" => MathAtomClass.Punctuation,
        _ => null,
    };

    private MathMLNode ParseAccent(LatexMathToken token, string accent, bool stretchy, bool under)
    {
        var node = MathMLNode.Element(under ? "munder" : "mover", ParseArgument(token), MathMLNode.Token("mo", accent, attributes: stretchy ? " stretchy=\"true\"" : " stretchy=\"false\""));
        node.Attributes = under ? " accentunder=\"true\"" : " accent=\"true\"";

        // The scripts of a brace are its label, under or over it
        if (token.Text is "\\overbrace" or "\\underbrace" or "\\overbracket" or "\\underbracket")
        {
            node.Class = MathAtomClass.Operator;
            node.HasLimits = true;
        }

        return node;
    }

    private MathMLNode ParseExtensibleArrow(LatexMathToken token, string arrow)
    {
        var under = PeekNonSpace().IsCharacter('[') ? ParseOptionalArgument(token) : null;
        var over = ParseArgument(token);
        var symbol = MathMLNode.Token("mo", arrow, MathAtomClass.Relation, " stretchy=\"true\" minsize=\"1.5em\"");
        var node = under is null ? MathMLNode.Element("mover", symbol, AddSpaces(over)) : MathMLNode.Element("munderover", symbol, AddSpaces(under), AddSpaces(over));
        node.Class = MathAtomClass.Relation;
        return node;

        static MathMLNode AddSpaces(MathMLNode content) => MathMLNode.Element("mrow", Space("0.3em"), content, Space("0.3em"));
    }

    // The delimiter after \left, \right, \middle or a size
    private MathMLNode ParseDelimiter(LatexMathToken owner, MathAtomClass atomClass, string attributes)
    {
        var token = PeekNonSpace();
        if (!LatexMathSymbols.TryGetDelimiter(token, out var text))
        {
            return ReportError(owner.Text, owner.Position, "Missing delimiter");
        }

        _ = Read();
        return MathMLNode.Token("mo", text, atomClass, attributes);
    }

    private MathMLNode ParseFence(LatexMathToken left)
    {
        List<MathMLNode> nodes = [ParseDelimiter(left, MathAtomClass.Open, " form=\"prefix\" stretchy=\"true\"")];
        var alphabet = _alphabet;
        var changes = _macroChanges.Count;
        _openFences++;
        while (true)
        {
            nodes.Add(MathMLNode.Row(ParseNodes()));
            var end = Peek();
            if (end.IsCommand("\\middle"))
            {
                _ = Read();
                nodes.Add(ParseDelimiter(end, MathAtomClass.Relation, " form=\"infix\" stretchy=\"true\" lspace=\"0.05em\" rspace=\"0.05em\""));
                continue;
            }

            if (end.IsCommand("\\right"))
            {
                _ = Read();
                nodes.Add(ParseDelimiter(end, MathAtomClass.Close, " form=\"postfix\" stretchy=\"true\""));
            }
            else
            {
                nodes.Add(ReportError(left.Text, left.Position, "\\left without \\right"));
            }

            break;
        }

        _openFences--;
        _alphabet = alphabet;
        RestoreMacros(changes);
        return new MathMLNode("mrow") { Children = nodes };
    }

    private MathMLNode ParseBigDelimiter(LatexMathToken token, string size)
    {
        var atomClass = token.Text[^1] switch
        {
            'l' => MathAtomClass.Open,
            'r' => MathAtomClass.Close,
            'm' => MathAtomClass.Relation,
            _ => MathAtomClass.Ordinary,
        };
        var form = atomClass switch
        {
            MathAtomClass.Close => " form=\"postfix\"",
            MathAtomClass.Relation => " form=\"infix\"",
            _ => " form=\"prefix\"",
        };
        return ParseDelimiter(token, atomClass, form + " stretchy=\"true\" symmetric=\"true\" minsize=\"" + size + "\" maxsize=\"" + size + "\"");
    }

    private MathMLNode ParseNegation(LatexMathToken token)
    {
        var node = ParseArgument(token);
        return node.Text is null or "" || node.Name is "mtext" ? ReportIfNotError(node, token) : MathMLNode.Token(node.Name, Negate(node.Text), node.Class, node.Attributes);
    }

    private MathMLNode ReportIfNotError(MathMLNode node, LatexMathToken token) => node.Name == "merror" ? node : MathMLNode.Element("mrow", ReportError(token.Text, token.Position, "Only a symbol can be negated"), node);

    private static string Negate(string text) => text switch
    {
        "=" => "\u2260",
        "<" => "\u226E",
        ">" => "\u226F",
        "\u2208" => "\u2209",
        "\u220B" => "\u220C",
        "\u2203" => "\u2204",
        "\u2223" or "|" => "\u2224",
        "\u2225" => "\u2226",
        "\u223C" => "\u2241",
        "\u2243" => "\u2244",
        "\u2245" => "\u2247",
        "\u2248" => "\u2249",
        "\u2261" => "\u2262",
        "\u2264" => "\u2270",
        "\u2265" => "\u2271",
        "\u227A" => "\u2280",
        "\u227B" => "\u2281",
        "\u2282" => "\u2284",
        "\u2283" => "\u2285",
        "\u2286" => "\u2288",
        "\u2287" => "\u2289",
        "\u22A2" => "\u22AC",
        "\u22A8" => "\u22AD",
        "\u2190" => "\u219A",
        "\u2192" => "\u219B",
        "\u2194" => "\u21AE",
        "\u21D0" => "\u21CD",
        "\u21D2" => "\u21CF",
        "\u21D4" => "\u21CE",
        _ => text + "\u0338",
    };

    private MathMLNode ParseStack(LatexMathToken token, bool under, MathAtomClass? atomClass)
    {
        var script = ParseArgument(token);
        var content = ParseArgument(token);
        var node = MathMLNode.Element(under ? "munder" : "mover", content, script);
        node.Class = atomClass ?? content.Class;
        return node;
    }

    private MathMLNode ParseOperatorName(LatexMathToken token)
    {
        var hasLimits = token.Text == "\\operatornamewithlimits";
        if (Peek().IsCharacter('*'))
        {
            _ = Read();
            hasLimits = true;
        }

        var open = PeekNonSpace();
        if (open.Kind != LatexMathTokenKind.OpenBrace)
        {
            return ReportError(token.Text, token.Position, "Missing argument");
        }

        _ = Read();
        var builder = new StringBuilder();
        MathMLNode? error = null;
        while (true)
        {
            var next = Read();
            if (next.Kind == LatexMathTokenKind.CloseBrace)
            {
                break;
            }

            if (next.Kind == LatexMathTokenKind.End)
            {
                error = ReportError("{", open.Position, "Unclosed group");
                break;
            }

            switch (next)
            {
                case { Kind: LatexMathTokenKind.Character }:
                    builder.Append(next.Text);
                    break;
                case { Kind: LatexMathTokenKind.Space }:
                    break;
                case { Kind: LatexMathTokenKind.Command, Text: "\\," or "\\ " or "\\;" or "\\:" }:
                    builder.Append('\u2009');
                    break;
                default:
                    error ??= ReportError(next.Text, next.Position, "Unsupported operator name");
                    break;
            }
        }

        var attributes = hasLimits ? " movablelimits=\"true\" lspace=\"0\" rspace=\"0\"" : " lspace=\"0\" rspace=\"0\"";
        var name = MathMLNode.Token("mo", builder.ToString(), MathAtomClass.Operator, attributes);
        name.HasLimits = hasLimits;
        name.IsFunction = true;
        return error is null ? name : MathMLNode.Element("mrow", name, error);
    }

    private MathMLNode ParseModulo(LatexMathToken token, string? name, bool parentheses)
    {
        var node = MathMLNode.Element("mrow", MathMLNode.Token("mtext", "\u2003"));
        if (parentheses)
        {
            node.Children.Add(MathMLNode.Token("mo", "(", attributes: " stretchy=\"false\""));
        }

        if (name is not null)
        {
            node.Children.Add(MathMLNode.Token("mi", name));
            node.Children.Add(MathMLNode.Token("mtext", "\u2004"));
        }

        node.Children.Add(ParseArgument(token));
        if (parentheses)
        {
            node.Children.Add(MathMLNode.Token("mo", ")", attributes: " stretchy=\"false\""));
        }

        return node;
    }

    // The argument of \text: characters, where $...$ is math. The spaces are kept, so they are no-break spaces.
    private MathMLNode ParseText(LatexMathToken owner, LatexMathAlphabet alphabet)
    {
        var open = PeekNonSpace();
        if (open.Kind != LatexMathTokenKind.OpenBrace)
        {
            return ReportError(owner.Text, owner.Position, "Missing argument");
        }

        if (IsNestedTooDeeply)
        {
            return ReportRemaining();
        }

        _ = Read();
        _depth++;
        var nodes = new List<MathMLNode>();
        var builder = new StringBuilder();
        var braces = 1;
        while (braces > 0)
        {
            var token = Read();
            switch (token.Kind)
            {
                case LatexMathTokenKind.End:
                    Flush();
                    nodes.Add(ReportError("{", open.Position, "Unclosed group"));
                    braces = 0;
                    break;

                case LatexMathTokenKind.OpenBrace:
                    braces++;
                    break;

                case LatexMathTokenKind.CloseBrace:
                    braces--;
                    break;

                case LatexMathTokenKind.Space:
                    builder.Append('\u00A0');
                    break;

                case LatexMathTokenKind.Character when token.Text == "$":
                    Flush();
                    nodes.Add(ParseTextMath(token));
                    break;

                case LatexMathTokenKind.Character:
                    builder.Append(token.Text == "~" ? "\u00A0" : LatexMathAlphabets.Map(alphabet, token.Text, upright: true));
                    break;

                case LatexMathTokenKind.Command when GetTextAccent(token.Text) is { } accent:
                    AppendAccent(token, accent);
                    break;

                case LatexMathTokenKind.Command when GetSpace(token.Text) is { } width:
                    Flush();
                    nodes.Add(Space(width));

                    // As in TeX, the spaces after a command whose name is letters end the name
                    if (char.IsAsciiLetter(token.Text[1]))
                    {
                        SkipSpaces();
                    }

                    break;

                case LatexMathTokenKind.Command when IsSpaceCommand(token.Text):
                    Flush();
                    nodes.Add(ParseSpace(token));
                    break;

                case LatexMathTokenKind.Command when GetTextAlphabet(token.Text) is { } nested:
                    Flush();
                    nodes.Add(ParseText(token, nested));
                    break;

                case LatexMathTokenKind.Command when LatexMathSymbols.TryCreateCommand(token.Text, out var symbol) && symbol.Name is "mi" or "mtext" || LatexMathSymbols.TryCreateCommand(token.Text, out symbol) && token.Text is "\\{" or "\\}" or "\\dag" or "\\ddag" or "\\ldots" or "\\dots":
                    builder.Append(symbol.Text);
                    break;

                default:
                    Flush();
                    nodes.Add(ReportError(token.Text, token.Position, "Unsupported text"));
                    break;
            }
        }

        _depth--;
        Flush();
        return nodes.Count == 0 ? MathMLNode.Token("mtext", "") : MathMLNode.Row(nodes);

        void Flush()
        {
            if (builder.Length > 0)
            {
                nodes.Add(MathMLNode.Token("mtext", builder.ToString()));
                builder.Clear();
            }
        }

        // The mark is after the letter, which can be in braces
        void AppendAccent(LatexMathToken token, string accent)
        {
            var next = PeekNonSpace();
            var hasBrace = next.Kind == LatexMathTokenKind.OpenBrace;
            if (hasBrace)
            {
                _ = Read();
                next = Peek();
            }

            var letter = next.Kind == LatexMathTokenKind.Character && next.Text != "$" ? next.Text : next.Text switch { "\\i" => "\u0131", "\\j" => "\u0237", _ => null };
            if (letter is null)
            {
                Flush();
                nodes.Add(ReportError(token.Text, token.Position, "Missing letter"));
                braces += hasBrace ? 1 : 0;
                return;
            }

            _ = Read();
            builder.Append(LatexMathAlphabets.Map(alphabet, letter, upright: true)).Append(accent);
            if (hasBrace)
            {
                if (Peek().Kind == LatexMathTokenKind.CloseBrace)
                {
                    _ = Read();
                }
                else
                {
                    braces++;
                }
            }
        }
    }

    private MathMLNode ParseTextMath(LatexMathToken dollar)
    {
        var alphabet = _alphabet;
        _alphabet = LatexMathAlphabet.None;
        _openTextMath++;
        var nodes = ParseNodes();
        _openTextMath--;
        _alphabet = alphabet;
        if (Peek().IsCharacter('$'))
        {
            _ = Read();
        }
        else
        {
            nodes.Add(ReportError("$", dollar.Position, "Unclosed math"));
        }

        return new MathMLNode("mrow") { Children = nodes };
    }

    private static LatexMathAlphabet? GetTextAlphabet(string command) => command switch
    {
        "\\text" or "\\textrm" or "\\textnormal" or "\\textup" or "\\textmd" or "\\mbox" or "\\hbox" => LatexMathAlphabet.None,
        "\\textbf" => LatexMathAlphabet.Bold,
        "\\textit" or "\\emph" => LatexMathAlphabet.Italic,
        "\\textsf" => LatexMathAlphabet.SansSerif,
        "\\texttt" => LatexMathAlphabet.Monospace,
        _ => null,
    };

    private static string? GetTextAccent(string command) => command switch
    {
        "\\'" => "\u0301",
        "\\`" => "\u0300",
        "\\^" => "\u0302",
        "\\~" => "\u0303",
        "\\=" => "\u0304",
        "\\u" => "\u0306",
        "\\." => "\u0307",
        "\\\"" => "\u0308",
        "\\r" => "\u030A",
        "\\textcircled" => "\u20DD",
        "\\H" => "\u030B",
        "\\v" => "\u030C",
        _ => null,
    };
}
