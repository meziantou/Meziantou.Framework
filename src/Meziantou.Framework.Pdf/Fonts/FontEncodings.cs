namespace Meziantou.Framework.Pdf.Fonts;

/// <summary>
/// The glyph names of the codes of the standard encodings of simple fonts (ISO 32000-2, Annex D):
/// <c>StandardEncoding</c> (the codes of the AFM files of the Latin standard fonts), <c>WinAnsiEncoding</c> and
/// <c>MacRomanEncoding</c>, <c>MacExpertEncoding</c>, and the built-in encodings of Symbol and ZapfDingbats (the codes of
/// their AFM files).
/// </summary>
internal static class FontEncodings
{
    private static readonly Lazy<string?[]> StandardEncodingNames = new(() => FromAfm("Times-Roman"));
    private static readonly Lazy<string?[]> SymbolEncodingNames = new(() => FromAfm("Symbol"));
    private static readonly Lazy<string?[]> ZapfDingbatsEncodingNames = new(() => FromAfm("ZapfDingbats"));
    private static readonly Lazy<string?[]> WinAnsiEncodingNames = new(CreateWinAnsi);
    private static readonly Lazy<string?[]> WinAnsiWithBulletsEncodingNames = new(CreateWinAnsiWithBullets);
    private static readonly Lazy<string?[]> MacRomanEncodingNames = new(CreateMacRoman);
    private static readonly Lazy<string?[]> MacOsRomanEncodingNames = new(CreateMacOsRoman);
    private static readonly Lazy<string?[]> MacExpertEncodingNames = new(CreateMacExpert);

    public static string?[] Standard => StandardEncodingNames.Value;

    /// <summary>Gets the codes assigned to the characters of <c>WinAnsiEncoding</c>, to write a text: the unused codes have no glyph.</summary>
    public static string?[] WinAnsi => WinAnsiEncodingNames.Value;

    public static string?[] MacRoman => MacRomanEncodingNames.Value;

    /// <summary>Gets the glyph names of <c>MacRomanEncoding</c> for a TrueType font: those of the Roman encoding of Mac OS, which has 15 more characters (9.6.5.4).</summary>
    public static string?[] MacOsRoman => MacOsRomanEncodingNames.Value;

    public static string?[] Symbol => SymbolEncodingNames.Value;

    public static string?[] ZapfDingbats => ZapfDingbatsEncodingNames.Value;

    /// <summary>The names of the codes 32 to 126 shared by WinAnsiEncoding and MacRomanEncoding (Annex D, table D.2).</summary>
    private static readonly string[] Ascii =
    [
        "space", "exclam", "quotedbl", "numbersign", "dollar", "percent", "ampersand", "quotesingle", "parenleft", "parenright", "asterisk", "plus", "comma", "hyphen", "period", "slash",
        "zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "colon", "semicolon", "less", "equal", "greater", "question",
        "at", "A", "B", "C", "D", "E", "F", "G", "H", "I", "J", "K", "L", "M", "N", "O",
        "P", "Q", "R", "S", "T", "U", "V", "W", "X", "Y", "Z", "bracketleft", "backslash", "bracketright", "asciicircum", "underscore",
        "grave", "a", "b", "c", "d", "e", "f", "g", "h", "i", "j", "k", "l", "m", "n", "o",
        "p", "q", "r", "s", "t", "u", "v", "w", "x", "y", "z", "braceleft", "bar", "braceright", "asciitilde",
    ];

    /// <summary>The names of the codes 128 to 255 of WinAnsiEncoding; <see langword="null"/> for the codes without glyph.</summary>
    private static readonly string?[] WinAnsiHigh =
    [
        "Euro", null, "quotesinglbase", "florin", "quotedblbase", "ellipsis", "dagger", "daggerdbl", "circumflex", "perthousand", "Scaron", "guilsinglleft", "OE", null, "Zcaron", null,
        null, "quoteleft", "quoteright", "quotedblleft", "quotedblright", "bullet", "endash", "emdash", "tilde", "trademark", "scaron", "guilsinglright", "oe", null, "zcaron", "Ydieresis",
        "space", "exclamdown", "cent", "sterling", "currency", "yen", "brokenbar", "section", "dieresis", "copyright", "ordfeminine", "guillemotleft", "logicalnot", "hyphen", "registered", "macron",
        "degree", "plusminus", "twosuperior", "threesuperior", "acute", "mu", "paragraph", "periodcentered", "cedilla", "onesuperior", "ordmasculine", "guillemotright", "onequarter", "onehalf", "threequarters", "questiondown",
        "Agrave", "Aacute", "Acircumflex", "Atilde", "Adieresis", "Aring", "AE", "Ccedilla", "Egrave", "Eacute", "Ecircumflex", "Edieresis", "Igrave", "Iacute", "Icircumflex", "Idieresis",
        "Eth", "Ntilde", "Ograve", "Oacute", "Ocircumflex", "Otilde", "Odieresis", "multiply", "Oslash", "Ugrave", "Uacute", "Ucircumflex", "Udieresis", "Yacute", "Thorn", "germandbls",
        "agrave", "aacute", "acircumflex", "atilde", "adieresis", "aring", "ae", "ccedilla", "egrave", "eacute", "ecircumflex", "edieresis", "igrave", "iacute", "icircumflex", "idieresis",
        "eth", "ntilde", "ograve", "oacute", "ocircumflex", "otilde", "odieresis", "divide", "oslash", "ugrave", "uacute", "ucircumflex", "udieresis", "yacute", "thorn", "ydieresis",
    ];

    /// <summary>The names of the codes 128 to 255 of MacRomanEncoding; <see langword="null"/> for the codes without glyph.</summary>
    private static readonly string?[] MacRomanHigh =
    [
        "Adieresis", "Aring", "Ccedilla", "Eacute", "Ntilde", "Odieresis", "Udieresis", "aacute", "agrave", "acircumflex", "adieresis", "atilde", "aring", "ccedilla", "eacute", "egrave",
        "ecircumflex", "edieresis", "iacute", "igrave", "icircumflex", "idieresis", "ntilde", "oacute", "ograve", "ocircumflex", "odieresis", "otilde", "uacute", "ugrave", "ucircumflex", "udieresis",
        "dagger", "degree", "cent", "sterling", "section", "bullet", "paragraph", "germandbls", "registered", "copyright", "trademark", "acute", "dieresis", null, "AE", "Oslash",
        null, "plusminus", null, null, "yen", "mu", null, null, null, null, null, "ordfeminine", "ordmasculine", null, "ae", "oslash",
        "questiondown", "exclamdown", "logicalnot", null, "florin", null, null, "guillemotleft", "guillemotright", "ellipsis", "space", "Agrave", "Atilde", "Otilde", "OE", "oe",
        "endash", "emdash", "quotedblleft", "quotedblright", "quoteleft", "quoteright", "divide", null, "ydieresis", "Ydieresis", "fraction", "currency", "guilsinglleft", "guilsinglright", "fi", "fl",
        "daggerdbl", "periodcentered", "quotesinglbase", "quotedblbase", "perthousand", "Acircumflex", "Ecircumflex", "Aacute", "Edieresis", "Egrave", "Iacute", "Icircumflex", "Idieresis", "Igrave", "Oacute", "Ocircumflex",
        null, "Ograve", "Uacute", "Ucircumflex", "Ugrave", "dotlessi", "circumflex", "tilde", "macron", "breve", "dotaccent", "ring", "cedilla", "hungarumlaut", "ogonek", "caron",
    ];

    /// <summary>The names of the codes of MacExpertEncoding (Annex D, table D.4): the small capitals, the old style figures, the fractions and the superiors of the expert fonts.</summary>
    private static readonly (int Code, string[] Names)[] MacExpert =
    [
        (0x20, ["space", "exclamsmall", "Hungarumlautsmall", "centoldstyle", "dollaroldstyle", "dollarsuperior", "ampersandsmall", "Acutesmall", "parenleftsuperior", "parenrightsuperior", "twodotenleader", "onedotenleader", "comma", "hyphen", "period", "fraction"]),
        (0x30, ["zerooldstyle", "oneoldstyle", "twooldstyle", "threeoldstyle", "fouroldstyle", "fiveoldstyle", "sixoldstyle", "sevenoldstyle", "eightoldstyle", "nineoldstyle", "colon", "semicolon"]),
        (0x3D, ["threequartersemdash"]),
        (0x3F, ["questionsmall"]),
        (0x44, ["Ethsmall"]),
        (0x47, ["onequarter", "onehalf", "threequarters", "oneeighth", "threeeighths", "fiveeighths", "seveneighths", "onethird", "twothirds"]),
        (0x56, ["ff", "fi", "fl", "ffi", "ffl", "parenleftinferior"]),
        (0x5D, ["parenrightinferior", "Circumflexsmall", "hypheninferior", "Gravesmall", "Asmall", "Bsmall", "Csmall", "Dsmall", "Esmall", "Fsmall", "Gsmall", "Hsmall", "Ismall", "Jsmall", "Ksmall", "Lsmall", "Msmall", "Nsmall", "Osmall", "Psmall", "Qsmall", "Rsmall", "Ssmall", "Tsmall", "Usmall", "Vsmall", "Wsmall", "Xsmall", "Ysmall", "Zsmall", "colonmonetary", "onefitted", "rupiah", "Tildesmall"]),
        (0x81, ["asuperior", "centsuperior"]),
        (0x87, ["Aacutesmall", "Agravesmall", "Acircumflexsmall", "Adieresissmall", "Atildesmall", "Aringsmall", "Ccedillasmall", "Eacutesmall", "Egravesmall", "Ecircumflexsmall", "Edieresissmall", "Iacutesmall", "Igravesmall", "Icircumflexsmall", "Idieresissmall", "Ntildesmall", "Oacutesmall", "Ogravesmall", "Ocircumflexsmall", "Odieresissmall", "Otildesmall", "Uacutesmall", "Ugravesmall", "Ucircumflexsmall", "Udieresissmall"]),
        (0xA1, ["eightsuperior", "fourinferior", "threeinferior", "sixinferior", "eightinferior", "seveninferior", "Scaronsmall"]),
        (0xA9, ["centinferior", "twoinferior"]),
        (0xAC, ["Dieresissmall"]),
        (0xAE, ["Caronsmall", "osuperior", "fiveinferior"]),
        (0xB2, ["commainferior", "periodinferior", "Yacutesmall"]),
        (0xB6, ["dollarinferior"]),
        (0xB9, ["Thornsmall"]),
        (0xBB, ["nineinferior", "zeroinferior", "Zcaronsmall", "AEsmall", "Oslashsmall", "questiondownsmall", "oneinferior", "Lslashsmall"]),
        (0xC9, ["Cedillasmall"]),
        (0xCF, ["OEsmall", "figuredash", "hyphensuperior"]),
        (0xD6, ["exclamdownsmall"]),
        (0xD8, ["Ydieresissmall"]),
        (0xDA, ["onesuperior", "twosuperior", "threesuperior", "foursuperior", "fivesuperior", "sixsuperior", "sevensuperior", "ninesuperior", "zerosuperior"]),
        (0xE4, ["esuperior", "rsuperior", "tsuperior"]),
        (0xE9, ["isuperior", "ssuperior", "dsuperior"]),
        (0xF1, ["lsuperior", "Ogoneksmall", "Brevesmall", "Macronsmall", "bsuperior", "nsuperior", "msuperior", "commasuperior", "periodsuperior", "Dotaccentsmall", "Ringsmall"]),
    ];

    /// <summary>Gets the glyph names of the codes of a named encoding, or <see langword="null"/> when the name is unknown.</summary>
    /// <param name="name">The name of the encoding.</param>
    /// <param name="isTrueType">Whether the encoding is the one of a TrueType font, which adds characters to <c>MacRomanEncoding</c>.</param>
    public static string?[]? GetByName(string name, bool isTrueType)
    {
        return name switch
        {
            "StandardEncoding" => Standard,
            "WinAnsiEncoding" => WinAnsiWithBulletsEncodingNames.Value,
            "MacRomanEncoding" => isTrueType ? MacOsRoman : MacRoman,
            "MacExpertEncoding" => MacExpertEncodingNames.Value,
            _ => null,
        };
    }

    private static string?[] CreateWinAnsi()
    {
        var names = new string?[256];
        Ascii.CopyTo(names, 32);
        WinAnsiHigh.CopyTo(names, 128);
        return names;
    }

    /// <summary>The unused codes of WinAnsiEncoding above 0x20 show the bullet (Annex D, the notes of table D.2).</summary>
    private static string?[] CreateWinAnsiWithBullets()
    {
        var names = CreateWinAnsi();
        for (var code = 0x21; code < names.Length; code++)
        {
            names[code] ??= "bullet";
        }

        return names;
    }

    private static string?[] CreateMacRoman()
    {
        var names = new string?[256];
        Ascii.CopyTo(names, 32);
        MacRomanHigh.CopyTo(names, 128);
        return names;
    }

    private static string?[] CreateMacOsRoman()
    {
        // The Roman encoding of Mac OS, except its code 0xDB: MacRomanEncoding keeps the currency sign, not the euro sign
        var names = CreateMacRoman();
        foreach (var (code, name) in (ReadOnlySpan<(int, string)>)
        [
            (0xAD, "notequal"), (0xB0, "infinity"), (0xB2, "lessequal"), (0xB3, "greaterequal"), (0xB6, "partialdiff"), (0xB7, "summation"), (0xB8, "product"), (0xB9, "pi"),
            (0xBA, "integral"), (0xBD, "Omega"), (0xC3, "radical"), (0xC5, "approxequal"), (0xC6, "Delta"), (0xD7, "lozenge"), (0xF0, "apple"),
        ])
        {
            names[code] = name;
        }

        return names;
    }

    private static string?[] CreateMacExpert()
    {
        var names = new string?[256];
        foreach (var (code, run) in MacExpert)
        {
            run.CopyTo(names, code);
        }

        return names;
    }

    private static string?[] FromAfm(string fontName)
    {
        var names = new string?[256];
        foreach (var character in StandardFontMetrics.Get(fontName).CharacterMetrics)
        {
            if (character is { Code: >= 0 and < 256, Name: { } name })
            {
                names[character.Code] = name;
            }
        }

        return names;
    }
}
