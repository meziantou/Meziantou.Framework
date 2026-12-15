namespace Meziantou.Framework.Globalization;

/// <summary>The kind of a list.</summary>
public enum ListType
{
    /// <summary>All the items: "a, b, and c".</summary>
    Conjunction,

    /// <summary>One of the items: "a, b, or c".</summary>
    Disjunction,

    /// <summary>The parts of a measure: "5 lb, 12 oz".</summary>
    Unit,
}
