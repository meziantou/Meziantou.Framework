namespace Meziantou.Framework.Globalization;

/// <summary>Whether the relative times are always written with a number.</summary>
public enum RelativeTimeNumeric
{
    /// <summary>Always a number: "in 1 day", "1 day ago".</summary>
    Always,

    /// <summary>The words of the locale when it has some: "tomorrow", "yesterday", "now", "last year"; else a number.</summary>
    Auto,
}
