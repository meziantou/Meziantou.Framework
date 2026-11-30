using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Meziantou.Framework.Markdown.Mathematics;

/// <summary>The characters and the commands that are a single symbol.</summary>
internal static class LatexMathSymbols
{
    // Each entry is the names of a symbol, separated by commas, and its code points in hexadecimal, separated by +
    private const string Letters = """
        alpha=3B1 beta=3B2 gamma=3B3 delta=3B4 epsilon=3F5 varepsilon=3B5 zeta=3B6 eta=3B7 theta=3B8 vartheta,thetasym=3D1 iota=3B9 kappa=3BA
        varkappa=3F0 lambda=3BB mu=3BC nu=3BD xi=3BE omicron=3BF pi=3C0 varpi=3D6 rho=3C1 varrho=3F1 sigma=3C3 varsigma=3C2 tau=3C4 upsilon=3C5
        phi=3D5 varphi=3C6 chi=3C7 psi=3C8 omega=3C9 digamma=3DD imath,i=131 jmath,j=237 ell=2113 hbar,hslash=210F
        varGamma=1D6E4 varDelta=1D6E5 varTheta=1D6E9 varLambda=1D6EC varXi=1D6EF varPi=1D6F1 varSigma=1D6F4 varUpsilon=1D6F6 varPhi=1D6F7 varPsi=1D6F9 varOmega=1D6FA
        """;

    private const string UprightLetters = """
        Alpha=391 Beta=392 Gamma=393 Delta=394 Epsilon=395 Zeta=396 Eta=397 Theta=398 Iota=399 Kappa=39A Lambda=39B Mu=39C Nu=39D Xi=39E Omicron=39F
        Pi=3A0 Rho=3A1 Sigma=3A3 Tau=3A4 Upsilon=3A5 Phi=3A6 Chi=3A7 Psi=3A8 Omega=3A9 aleph,alef,alefsym=2135 beth=2136 gimel=2137 daleth=2138 eth=F0
        Im,image=2111 Re,real=211C wp,weierp=2118 Finv=2132 Game=2141 Bbbk=1D55C N,natnums=2115 R,Reals,reals=211D Z=2124 cnums,Complex=2102
        AA=C5 aa=E5 AE=C6 ae=E6 OE=152 oe=153 O=D8 o=F8 ss=DF nabla=2207 partial=2202 infty,infin=221E emptyset,empty,varnothing=2205
        forall=2200 exists,exist=2203 nexists=2204 complement=2201 top=22A4 bot=22A5 angle=2220 measuredangle=2221 sphericalangle=2222
        prime=2032 backprime=2035 degree=B0 mho=2127 flat=266D natural=266E sharp=266F checkmark=2713 maltese=2720 surd=221A
        clubsuit,clubs=2663 diamondsuit,diamonds=2662 heartsuit,hearts=2661 spadesuit,spades=2660 Box,square=25A1 blacksquare=25A0
        triangle=25B3 triangledown=25BD blacktriangle=25B2 blacktriangledown=25BC Diamond=25CA lozenge=25CA blacklozenge=29EB bigstar=2605
        pounds,mathsterling,textsterling=A3 yen=A5 copyright=A9 circledR,textregistered=AE circledS=24C8 P=B6 S,sect=A7 diagup=2571 diagdown=2572
        textdegree=B0 backslash,textbackslash=5C minuso=29B5 KaTeX=4B+61+54+65+58 LaTeX=4C+61+54+65+58 TeX=54+65+58 lq,textquoteleft=2018 rq,textquoteright=2019
        textquotedblleft=201C textquotedblright=201D textendash=2013 textemdash=2014 textasciitilde=7E textasciicircum=5E textunderscore=5F textdollar=24
        textless=3C textgreater=3E textbar=7C textbardbl=2016 textbraceleft=7B textbraceright=7D textellipsis=2026 textdagger=2020 textdaggerdbl=2021
        L=141 l=142 Digamma=3DC euro=20AC
        """;

    private const string BinaryOperators = """
        pm,plusmn=B1 mp=2213 times=D7 div=F7 cdot,sdot,centerdot=22C5 ast=2217 star=22C6 circ=2218 bullet,bull=2219 cap=2229 cup=222A Cap,doublecap=22D2 Cup,doublecup=22D3
        uplus=228E sqcap=2293 sqcup=2294 vee,lor=2228 wedge,land=2227 setminus=2216 smallsetminus=2216 wr=2240 amalg=2A3F And=26 diamond=22C4 bigcirc=25EF
        bigtriangleup=25B3 bigtriangledown=25BD triangleleft=25C3 triangleright=25B9 oplus=2295 ominus=2296 otimes=2297 oslash=2298 odot=2299
        dag,dagger=2020 ddag,ddagger,Dagger=2021 lhd=22B2 rhd=22B3 unlhd=22B4 unrhd=22B5 barwedge=22BC doublebarwedge=2A5E veebar=22BB boxdot=22A1
        boxminus=229F boxplus=229E boxtimes=22A0 circledast=229B circledcirc=229A circleddash=229D curlyvee=22CE curlywedge=22CF divideontimes=22C7
        dotplus=2214 gtrdot=22D7 lessdot=22D6 intercal=22BA leftthreetimes=22CB rightthreetimes=22CC ltimes=22C9 rtimes=22CA
        """;

    private const string Relations = """
        lt=3C gt=3E le,leq=2264 ge,geq=2265 ne,neq=2260 equiv=2261 approx=2248 cong=2245 sim,thicksim=223C simeq=2243 asymp=224D doteq=2250 propto,varpropto=221D
        ll=226A gg=226B lll,llless=22D8 ggg,gggtr=22D9 leqq=2266 geqq=2267 leqslant=2A7D geqslant=2A7E lesssim=2272 gtrsim=2273 lessapprox=2A85 gtrapprox=2A86
        lessgtr=2276 gtrless=2277 lesseqgtr=22DA gtreqless=22DB lesseqqgtr=2A8B gtreqqless=2A8C eqslantless=2A95 eqslantgtr=2A96
        prec=227A succ=227B preceq=2AAF succeq=2AB0 preccurlyeq=227C succcurlyeq=227D curlyeqprec=22DE curlyeqsucc=22DF precsim=227E succsim=227F
        precapprox=2AB7 succapprox=2AB8 subset,sub=2282 supset=2283 subseteq,sube=2286 supseteq,supe=2287 subseteqq=2AC5 supseteqq=2AC6 Subset=22D0 Supset=22D1
        sqsubset=228F sqsupset=2290 sqsubseteq=2291 sqsupseteq=2292 in,isin=2208 ni,owns=220B notin=2209 notni=220C mid=2223 parallel=2225 shortmid=2223
        shortparallel=2225 perp=22A5 vdash=22A2 dashv=22A3 models=22A8 vDash=22A8 Vdash=22A9 Vvdash=22AA smile,smallsmile=2323 frown,smallfrown=2322
        bowtie,Join=22C8 multimap=22B8 origof=22B6 imageof=22B7 pitchfork=22D4 between=226C backepsilon=3F6 backsim=223D backsimeq=22CD approxeq=224A
        thickapprox=2248 eqsim=2242 eqcirc=2256 circeq=2257 triangleq=225C bumpeq=224F Bumpeq=224E doteqdot,Doteq=2251 fallingdotseq=2252 risingdotseq=2253
        vartriangle=25B3 vartriangleleft=22B2 vartriangleright=22B3 trianglelefteq=22B4 trianglerighteq=22B5 blacktriangleleft=25C0 blacktriangleright=25B6
        therefore=2234 because=2235 colonequals,coloneqq=2254 equalscolon,eqqcolon=2255 Coloneqq,coloncolonequals=2A74 Eqqcolon,equalscoloncolon=3D+2237
        dblcolon,coloncolon=2237 ratio,vcentcolon=2236 coloneq,colonminus=2236+2212 Coloneq,coloncolonminus=2237+2212 eqcolon,minuscolon=2239 Eqcolon,minuscoloncolon=2212+2237
        colonapprox=2236+2248 Colonapprox,coloncolonapprox=2237+2248 colonsim=2236+223C Colonsim,coloncolonsim=2237+223C approxcolon=2248+2236
        approxcoloncolon=2248+2237 simcolon=223C+2236 simcoloncolon=223C+2237
        ngtr=226F nless=226E ngeq=2271 nleq=2270 ngeqq=2267+338 nleqq=2266+338 ngeqslant=2A7E+338 nleqslant=2A7D+338 gneq=2A88 lneq=2A87 gneqq=2269 lneqq=2268
        gnsim=22E7 lnsim=22E6 gnapprox=2A8A lnapprox=2A89 gvertneqq=2269+FE00 lvertneqq=2268+FE00 nsim=2241 ncong=2246 nmid,nshortmid=2224 nparallel,nshortparallel=2226
        nprec=2280 nsucc=2281 npreceq=2AAF+338 nsucceq=2AB0+338 precneqq=2AB5 succneqq=2AB6 precnsim=22E8 succnsim=22E9 precnapprox=2AB9 succnapprox=2ABA
        nsubseteq=2288 nsupseteq=2289 nsubseteqq=2AC5+338 nsupseteqq=2AC6+338 subsetneq=228A supsetneq=228B varsubsetneq=228A+FE00 varsupsetneq=228B+FE00
        subsetneqq=2ACB supsetneqq=2ACC varsubsetneqq=2ACB+FE00 varsupsetneqq=2ACC+FE00 ntriangleleft=22EA ntriangleright=22EB ntrianglelefteq=22EC
        ntrianglerighteq=22ED nvdash=22AC nvDash=22AD nVdash=22AE nVDash=22AF
        """;

    private const string Arrows = """
        leftarrow,gets,larr=2190 rightarrow,to,rarr=2192 leftrightarrow,harr,lrarr=2194 Leftarrow,Larr,lArr=21D0 Rightarrow,Rarr,rArr=21D2 Leftrightarrow,Harr,hArr,Lrarr,lrArr=21D4
        longleftarrow=27F5 longrightarrow=27F6 longleftrightarrow=27F7 Longleftarrow,impliedby=27F8 Longrightarrow,implies=27F9 Longleftrightarrow,iff=27FA
        mapsto=21A6 mapsfrom=21A4 longmapsto=27FC hookleftarrow=21A9 hookrightarrow=21AA leftharpoonup=21BC leftharpoondown=21BD rightharpoonup=21C0 rightharpoondown=21C1
        rightleftharpoons=21CC leftrightharpoons=21CB nearrow=2197 searrow=2198 swarrow=2199 nwarrow=2196 leadsto,rightsquigarrow=21DD leftrightsquigarrow=21AD
        leftleftarrows=21C7 rightrightarrows=21C9 upuparrows=21C8 downdownarrows=21CA leftrightarrows=21C6 rightleftarrows=21C4 Lleftarrow=21DA Rrightarrow=21DB
        twoheadleftarrow=219E twoheadrightarrow=21A0 leftarrowtail=21A2 rightarrowtail=21A3 looparrowleft=21AB looparrowright=21AC curvearrowleft=21B6 curvearrowright=21B7
        circlearrowleft=21BA circlearrowright=21BB Lsh=21B0 Rsh=21B1 upharpoonleft=21BF upharpoonright,restriction=21BE downharpoonleft=21C3 downharpoonright=21C2
        dashleftarrow=21E0 dashrightarrow=21E2 nleftarrow=219A nrightarrow=219B nLeftarrow=21CD nRightarrow=21CF nleftrightarrow=21AE nLeftrightarrow=21CE
        """;

    private const string Dots = "dots,ldots,dotsc,dotso,mathellipsis=2026 cdots,dotsb,dotsm,dotsi=22EF vdots=22EE ddots=22F1 iddots=22F0";

    private const string LimitOperators = """
        sum=2211 prod=220F coprod=2210 bigcap=22C2 bigcup=22C3 bigvee=22C1 bigwedge=22C0 bigodot=2A00 bigoplus=2A01 bigotimes=2A02 biguplus=2A04 bigsqcup=2A06 bigsqcap=2A05
        """;

    private const string Integrals = "int,smallint=222B iint=222C iiint=222D iiiint=2A0C oint=222E oiint=222F oiiint=2230";

    private const string Functions = "arcsin arccos arctan arctg arcctg arg ch cos cosec cosh cot cotg coth csc ctg cth deg dim exp hom ker lg ln log sec sin sinh sh tan tanh tg th";

    private const string LimitFunctions = "lim max min sup inf det gcd Pr liminf=lim@inf limsup=lim@sup injlim=inj@lim projlim=proj@lim argmax=arg@max argmin=arg@min plim";

    private const string OpenDelimiters = "lbrace,{=7B lbrack=5B lparen=28 langle,lang=27E8 lfloor=230A lceil=2308 lvert=7C lVert=2016 lgroup=27EE lmoustache=23B0 llbracket=27E6 lBrace=2983 ulcorner=250C llcorner=2514";

    private const string CloseDelimiters = "rbrace,}=7D rbrack=5D rparen=29 rangle,rang=27E9 rfloor=230B rceil=2309 rvert=7C rVert=2016 rgroup=27EF rmoustache=23B1 rrbracket=27E7 rBrace=2984 urcorner=2510 lrcorner=2518";

    private const string OtherDelimiters = "arrowvert,bracevert=23D0 Arrowvert=2016 vert=7C Vert,|=2016 uparrow,uarr=2191 downarrow,darr=2193 updownarrow=2195 Uparrow,Uarr,uArr=21D1 Downarrow,Darr,dArr=21D3 Updownarrow=21D5";

    private const string PrefixOperators = "neg,lnot=AC";

    private static readonly FrozenDictionary<string, Symbol> Commands = CreateCommands();

    // The characters of the commands, for the ones that are written directly
    private static readonly FrozenDictionary<string, Symbol> Characters = CreateCharacters();

    private static FrozenDictionary<string, Symbol> CreateCommands()
    {
        var symbols = new Dictionary<string, Symbol>(StringComparer.Ordinal);
        Add(Letters, "mi", MathAtomClass.Ordinary, "");
        Add(UprightLetters, "mi", MathAtomClass.Ordinary, " mathvariant=\"normal\"");
        Add(BinaryOperators, "mo", MathAtomClass.Binary, "");
        Add(Relations, "mo", MathAtomClass.Relation, "");
        Add(Arrows, "mo", MathAtomClass.Relation, " stretchy=\"false\"");
        Add(Dots, "mo", MathAtomClass.Ordinary, " lspace=\"0\" rspace=\"0\"");
        Add(LimitOperators, "mo", MathAtomClass.Operator, " movablelimits=\"true\"", hasLimits: true);
        Add(Integrals, "mo", MathAtomClass.Operator, "");
        Add(OpenDelimiters, "mo", MathAtomClass.Open, " form=\"prefix\" stretchy=\"false\"");
        Add(CloseDelimiters, "mo", MathAtomClass.Close, " form=\"postfix\" stretchy=\"false\"");
        Add(OtherDelimiters, "mo", MathAtomClass.Ordinary, " stretchy=\"false\"");
        Add(PrefixOperators, "mo", MathAtomClass.Ordinary, " form=\"prefix\" stretchy=\"false\" lspace=\"0\" rspace=\"0\"");
        symbols["\\intop"] = new("mo", "\u222B", MathAtomClass.Operator, " movablelimits=\"true\"", HasLimits: true);
        symbols["\\colon"] = new("mo", ":", MathAtomClass.Punctuation, " lspace=\"0\" rspace=\"0.2222em\"");
        symbols["\\cdotp"] = new("mo", "\u22C5", MathAtomClass.Punctuation, " lspace=\"0\" rspace=\"0.1667em\"");
        symbols["\\ldotp"] = new("mo", ".", MathAtomClass.Punctuation, " lspace=\"0\" rspace=\"0.1667em\"");
        symbols["\\idotsint"] = new("mo", "\u222B\u22EF\u222B", MathAtomClass.Operator, "");
        symbols["\\varinjlim"] = LimitFunction("lim\u2192");
        symbols["\\varprojlim"] = LimitFunction("lim\u2190");
        symbols["\\varliminf"] = LimitFunction("lim\u0332");
        symbols["\\varlimsup"] = LimitFunction("lim\u0305");
        foreach (var name in Functions.Split(' '))
        {
            symbols["\\" + name] = new("mi", name, MathAtomClass.Operator, "", IsFunction: true);
        }

        foreach (var entry in LimitFunctions.Split(' '))
        {
            var separator = entry.IndexOf('=', StringComparison.Ordinal);
            symbols["\\" + (separator < 0 ? entry : entry[..separator])] = LimitFunction(entry[(separator + 1)..].Replace('@', '\u2009'));
        }

        foreach (var c in "%#&_$")
        {
            symbols["\\" + c] = new("mi", c.ToString(), MathAtomClass.Ordinary, " mathvariant=\"normal\"");
        }

        symbols["\\ "] = symbols["\\space"] = symbols["\\nobreakspace"] = new("mtext", "\u00A0", MathAtomClass.Space, "");
        return symbols.ToFrozenDictionary(StringComparer.Ordinal);

        void Add(string entries, string element, MathAtomClass atomClass, string attributes, bool hasLimits = false)
        {
            foreach (var entry in entries.Split([' ', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries))
            {
                var separator = entry.IndexOf('=', StringComparison.Ordinal);
                var text = string.Concat(entry[(separator + 1)..].Split('+').Select(codePoint => char.ConvertFromUtf32(int.Parse(codePoint, NumberStyles.HexNumber, CultureInfo.InvariantCulture))));
                foreach (var name in entry[..separator].Split(','))
                {
                    symbols.Add("\\" + name, new(element, text, atomClass, attributes, hasLimits));
                }
            }
        }
    }

    private static Symbol LimitFunction(string text) => new("mo", text, MathAtomClass.Operator, " movablelimits=\"true\" lspace=\"0\" rspace=\"0\"", HasLimits: true, IsFunction: true);

    private static FrozenDictionary<string, Symbol> CreateCharacters()
    {
        var symbols = new Dictionary<string, Symbol>(StringComparer.Ordinal)
        {
            ["-"] = new("mo", "\u2212", MathAtomClass.Binary, ""),
            ["*"] = new("mo", "\u2217", MathAtomClass.Binary, ""),
            ["+"] = new("mo", "+", MathAtomClass.Binary, ""),
            ["\u2212"] = new("mo", "\u2212", MathAtomClass.Binary, ""),
            ["="] = new("mo", "=", MathAtomClass.Relation, ""),
            ["<"] = new("mo", "<", MathAtomClass.Relation, ""),
            [">"] = new("mo", ">", MathAtomClass.Relation, ""),
            [":"] = new("mo", ":", MathAtomClass.Relation, ""),
            [","] = new("mo", ",", MathAtomClass.Punctuation, ""),
            [";"] = new("mo", ";", MathAtomClass.Punctuation, ""),
            ["("] = new("mo", "(", MathAtomClass.Open, " stretchy=\"false\""),
            ["["] = new("mo", "[", MathAtomClass.Open, " stretchy=\"false\""),
            [")"] = new("mo", ")", MathAtomClass.Close, " stretchy=\"false\""),
            ["]"] = new("mo", "]", MathAtomClass.Close, " stretchy=\"false\""),
            ["|"] = new("mo", "|", MathAtomClass.Ordinary, " stretchy=\"false\" lspace=\"0\" rspace=\"0\""),
            ["/"] = new("mo", "/", MathAtomClass.Ordinary, " lspace=\"0\" rspace=\"0\""),
            ["!"] = new("mo", "!", MathAtomClass.Close, ""),
            ["?"] = new("mo", "?", MathAtomClass.Close, ""),
            ["."] = new("mi", ".", MathAtomClass.Ordinary, " mathvariant=\"normal\""),
            ["~"] = new("mtext", "\u00A0", MathAtomClass.Space, ""),
        };
        foreach (var (name, symbol) in Commands.OrderBy(command => command.Key, StringComparer.Ordinal))
        {
            // An ASCII character that is not above, such as the @ of no command, is text
            if (name.StartsWith("\\text", StringComparison.Ordinal) || symbol.Text.Any(char.IsAscii) || symbol.Text is "\u00A0" or "\u2009" || new StringInfo(symbol.Text).LengthInTextElements != 1)
            {
                continue;
            }

            _ = symbols.TryAdd(symbol.Text, symbol);
        }

        // Three commands share their character with a command of another class: the character is the one of plain TeX
        symbols["\u22A5"] = Commands["\\perp"];
        symbols["\u2216"] = Commands["\\setminus"];
        symbols["\u25B3"] = Commands["\\triangle"];
        return symbols.ToFrozenDictionary(StringComparer.Ordinal);
    }

    public static bool TryCreateCharacter(string character, [NotNullWhen(true)] out MathMLNode? node) => TryCreate(Characters, character, out node);

    public static bool TryCreateCommand(string command, [NotNullWhen(true)] out MathMLNode? node) => TryCreate(Commands, command, out node);

    /// <summary>Gets the text of a delimiter of <c>\left</c>: it is empty for a period.</summary>
    public static bool TryGetDelimiter(LatexMathToken token, out string text)
    {
        text = "";
        if (token.Kind == LatexMathTokenKind.Character && token.Text is "(" or ")" or "[" or "]" or "|" or "/" or "<" or ">" or ".")
        {
            text = token.Text switch { "." => "", "<" => "\u27E8", ">" => "\u27E9", _ => token.Text };
            return true;
        }

        var symbols = token.Kind == LatexMathTokenKind.Command ? Commands : Characters;
        if (token.Kind is LatexMathTokenKind.Command or LatexMathTokenKind.Character && symbols.TryGetValue(token.Text, out var symbol))
        {
            // The arrows and the vertical bars are delimiters that are ordinary atoms
            var isDelimiter = symbol.Class is MathAtomClass.Open or MathAtomClass.Close || symbol is { Element: "mo", Class: MathAtomClass.Ordinary, Attributes: " stretchy=\"false\"" } || token.Text == "\\backslash";
            text = isDelimiter ? symbol.Text : "";
            return isDelimiter && token.Text is not ("!" or "?");
        }

        return false;
    }

    private static bool TryCreate(FrozenDictionary<string, Symbol> symbols, string name, [NotNullWhen(true)] out MathMLNode? node)
    {
        node = symbols.TryGetValue(name, out var symbol) ? MathMLNode.Token(symbol.Element, symbol.Text, symbol.Class, symbol.Attributes) : null;
        if (node is not null)
        {
            node.HasLimits = symbol!.HasLimits;
            node.IsFunction = symbol.IsFunction;
        }

        return node is not null;
    }

    private sealed record Symbol(string Element, string Text, MathAtomClass Class, string Attributes, bool HasLimits = false, bool IsFunction = false);
}
