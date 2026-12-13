namespace Meziantou.Framework.Pdf.Rendering.Fonts;

/// <summary>
/// The characters that show the glyphs of Symbol whose character in the Adobe Glyph List is in the private use area, or
/// is a deprecated one, which the other fonts do not have: the pieces of the tall brackets, the angle brackets, and the
/// serif and sans serif forms of the copyright, registered and trademark signs.
/// </summary>
internal static class SymbolCharacters
{
    /// <summary>Gets the character that shows the same glyph as a character of Symbol, or <see langword="null"/> when there is none.</summary>
    public static int? GetEquivalent(int character) => character switch
    {
        0x2329 => 0x27E8, // angleleft
        0x232A => 0x27E9, // angleright
        0xF6D9 or 0xF8E9 => 0x00A9, // copyrightserif, copyrightsans
        0xF6DA or 0xF8E8 => 0x00AE, // registerserif, registersans
        0xF6DB or 0xF8EA => 0x2122, // trademarkserif, trademarksans
        >= 0xF8EB and <= 0xF8ED => character - 0xF8EB + 0x239B, // parenlefttp, parenleftex, parenleftbt
        >= 0xF8EE and <= 0xF8F0 => character - 0xF8EE + 0x23A1, // bracketlefttp, bracketleftex, bracketleftbt
        >= 0xF8F1 and <= 0xF8F4 => character - 0xF8F1 + 0x23A7, // bracelefttp, braceleftmid, braceleftbt, braceex
        0xF8F5 => 0x23AE, // integralex
        >= 0xF8F6 and <= 0xF8F8 => character - 0xF8F6 + 0x239E, // parenrighttp, parenrightex, parenrightbt
        >= 0xF8F9 and <= 0xF8FB => character - 0xF8F9 + 0x23A4, // bracketrighttp, bracketrightex, bracketrightbt
        >= 0xF8FC and <= 0xF8FE => character - 0xF8FC + 0x23AB, // bracerighttp, bracerightmid, bracerightbt
        _ => null,
    };
}
