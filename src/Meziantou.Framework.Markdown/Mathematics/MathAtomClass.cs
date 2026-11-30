namespace Meziantou.Framework.Markdown.Mathematics;

/// <summary>The class of an atom of TeX, which tells how an operator after it is read.</summary>
internal enum MathAtomClass
{
    Ordinary,
    Operator,
    Binary,
    Relation,
    Open,
    Close,
    Punctuation,
    Space,
}
