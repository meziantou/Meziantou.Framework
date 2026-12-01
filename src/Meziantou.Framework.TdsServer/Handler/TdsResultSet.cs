using System.Collections.ObjectModel;

namespace Meziantou.Framework.Tds.Handler;

/// <summary>Represents a query result set.</summary>
public sealed class TdsResultSet
{
    /// <summary>Gets the column definitions.</summary>
    public Collection<TdsColumn> Columns { get; } = [];

    /// <summary>Gets the rows.</summary>
    public Collection<IReadOnlyList<object?>> Rows { get; } = [];

    /// <summary>
    /// Gets or sets the rows to send to the client while they are produced, instead of <see cref="Rows"/>, which must
    /// then be empty.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The server enumerates the rows once the query handler returned, at the pace the client reads them, so its memory
    /// usage does not depend on the number of rows. The enumeration is canceled when the client cancels the request or
    /// disconnects. It does not start when the response is an error, or when the request is already canceled: open the
    /// resources that produce the rows in the enumeration, so it also releases them.
    /// </para>
    /// <para>
    /// The columns are sent before the rows, so they cannot be sized from the values: a <see cref="TdsColumnType.Decimal"/>
    /// column needs a <see cref="TdsColumn.Scale"/>, and a text or binary column is sent as <c>(max)</c> unless it has
    /// a <see cref="TdsColumn.MaxLength"/>.
    /// </para>
    /// <para>
    /// An exception ends the response with the error 50002, after the rows already sent. To send another error, set
    /// <see cref="TdsQueryResult.Error"/> before the enumeration ends.
    /// </para>
    /// </remarks>
    public IAsyncEnumerable<IReadOnlyList<object?>>? StreamedRows { get; set; }
}
