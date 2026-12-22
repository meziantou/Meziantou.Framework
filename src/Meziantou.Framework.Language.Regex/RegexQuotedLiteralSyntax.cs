namespace Meziantou.Framework.Language.Regex;

/// <summary>Represents a <c>\Q…\E</c> run, in which every character is literal.</summary>
/// <remarks>
/// A quantifier after the run repeats its last character only, and so does a dash inside a class: the run is then two literals.
/// <c>\Qab\E+</c> is <c>\Qa</c>, which has no <see cref="EndToken"/>, followed by <c>b\E</c>, which has no <see cref="StartToken"/> and
/// is the term the quantifier applies to.
/// </remarks>
public sealed partial class RegexQuotedLiteralSyntax : RegexAtomSyntax
{
    /// <summary>The literal text, without the delimiters.</summary>
    public string Value => TextToken.Text;
}
