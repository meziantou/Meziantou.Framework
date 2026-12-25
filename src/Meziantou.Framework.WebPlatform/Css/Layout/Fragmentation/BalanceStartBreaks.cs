namespace Meziantou.Framework.WebPlatform.Css.Layout;

/// <summary>
/// The state of the forced breaks at the start of a row of columns that continues a strip, when the parallel flows before them may
/// continue in the row.
/// </summary>
internal enum BalanceStartBreaks
{
    /// <summary>There is no forced break at the start of the row, or the break before the row took it.</summary>
    Taken,

    /// <summary>
    /// The break before the row took it, but the end of the parallel flows before it is in the row: it is taken again after them, when
    /// they shift the content at the start of the row (see <c>FlowCursor.IsStartShifted</c>).
    /// </summary>
    TakenAgain,

    /// <summary>The parallel flows before it continue in the row: it is taken in the row.</summary>
    NotTaken,
}
