using System.Collections.Immutable;
using Meziantou.Framework.Language.Regex.Internals;

namespace Meziantou.Framework.Language.Regex;

/// <summary>Represents a JavaScript <c>v</c>-mode string disjunction inside a class, <c>\q{abc|def}</c>.</summary>
/// <remarks>
/// This is what lets a class match a sequence rather than a single character, which is why <c>v</c> mode calls its
/// members sets of strings rather than sets of characters.
/// </remarks>
public sealed partial class RegexClassStringLiteralSyntax : RegexSyntaxNode
{
    /// <summary>The text between the braces as it is written, bars and escapes included.</summary>
    public string Value => TextToken.Text;

    /// <summary>The strings the disjunction lists, with their escapes decoded.</summary>
    /// <remarks>
    /// <c>\q{a\|b|\u{41}}</c> lists <c>a|b</c> and <c>A</c>. There is always at least one string: <c>\q{}</c> lists the empty one.
    /// </remarks>
    public ImmutableArray<string> Alternatives => JavaScriptClassString.Split(Value);
}
