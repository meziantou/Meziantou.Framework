namespace Meziantou.Framework.Globalization;

/// <summary>
/// The plural categories of the Unicode CLDR. A category names a form of a language, not a quantity: in Russian, <see cref="One"/> is the form of 1, 21 and 31,
/// and in French, the form of 0 and 1.
/// </summary>
public enum PluralCategory
{
    /// <summary>The form of the numbers that no other category covers. Every language has it, and it is the only one of the languages without plural forms, such as Japanese.</summary>
    Other,

    /// <summary>The form of 0 and of related numbers, such as in Arabic and Latvian.</summary>
    Zero,

    /// <summary>The form of 1 and of related numbers (the singular).</summary>
    One,

    /// <summary>The form of 2 and of related numbers (the dual), such as in Arabic and Slovenian.</summary>
    Two,

    /// <summary>The form of small quantities (the paucal), such as in Czech, Polish and Russian.</summary>
    Few,

    /// <summary>The form of larger quantities, such as in Arabic, Polish and Russian, or of fractions in some languages.</summary>
    Many,
}
