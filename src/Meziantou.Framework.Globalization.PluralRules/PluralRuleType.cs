namespace Meziantou.Framework.Globalization;

/// <summary>The kinds of plural rules.</summary>
public enum PluralRuleType
{
    /// <summary>The rules of the quantities, such as "1 day" and "3 days".</summary>
    Cardinal,

    /// <summary>The rules of the positions in a sequence, such as "1st", "2nd" and "3rd".</summary>
    Ordinal,
}
