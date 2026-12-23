using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace Meziantou.Framework.Geo.Internals;

/// <summary>
/// Runs the queries of a streaming read, and stops the one that is running when the token is canceled. SQLite is synchronous:
/// a query runs until it finds a row, and a view of the file can take any time to give one.
/// </summary>
internal sealed class GeoPackageQueryRunner
{
    /// <summary>The number of instructions of SQLite between two checks of the token: a few microseconds.</summary>
    private const int InstructionsPerCheck = 1000;

    private readonly SqliteConnection _connection;
    private readonly CancellationToken _cancellationToken;
    private readonly bool _ownsConnection;

    /// <param name="connection">The open connection.</param>
    /// <param name="ownsConnection">
    /// <see langword="true"/> when only this read uses the connection. Otherwise, the token is only checked during the queries
    /// of the read: a connection has a single progress handler, and the caller can run other queries between two rows.
    /// </param>
    /// <param name="cancellationToken">The token to cancel the reading.</param>
    public GeoPackageQueryRunner(SqliteConnection connection, bool ownsConnection, CancellationToken cancellationToken)
    {
        _connection = connection;
        _ownsConnection = ownsConnection;
        _cancellationToken = cancellationToken;
        if (ownsConnection)
        {
            SetProgressHandler();
        }
    }

    public T Run<T>(Func<T> query)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        if (!_ownsConnection)
        {
            SetProgressHandler();
        }

        try
        {
            return query();
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == raw.SQLITE_INTERRUPT && _cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(ex.Message, ex, _cancellationToken);
        }
        catch (SqliteException ex)
        {
            throw new FormatException("The GeoPackage cannot be read: " + ex.Message, ex);
        }
        finally
        {
            if (!_ownsConnection && _cancellationToken.CanBeCanceled && _connection.Handle is { } handle)
            {
                raw.sqlite3_progress_handler(handle, 0, func: null, v: null);
            }
        }
    }

    private void SetProgressHandler()
    {
        // A closed connection has no handle: the query then throws the exception that says so
        if (_cancellationToken.CanBeCanceled && _connection.Handle is { } handle)
        {
            // A result other than 0 interrupts the query
            raw.sqlite3_progress_handler(handle, InstructionsPerCheck, _ => _cancellationToken.IsCancellationRequested ? 1 : 0, v: null);
        }
    }
}
