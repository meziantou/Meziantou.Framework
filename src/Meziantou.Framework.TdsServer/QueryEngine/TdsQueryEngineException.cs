namespace Meziantou.Framework.Tds.QueryEngine;

[SuppressMessage("Design", "CA1032:Implement standard exception constructors", Justification = "Internal exception used only to carry query-engine error messages to TDS error responses.")]
[SuppressMessage("Design", "CA1064:Exceptions should be public", Justification = "Internal exception used only within the query engine.")]
internal sealed class TdsQueryEngineException : Exception
{
    private const uint DefaultErrorNumber = 50004;

    /// <param name="message">The message for the client.</param>
    /// <param name="errorNumber">The number of the error.</param>
    /// <param name="innerException">The cause, which the server logs: it can contain values that the client may not be allowed to read.</param>
    public TdsQueryEngineException(string message, uint errorNumber = DefaultErrorNumber, Exception? innerException = null)
        : base(message, innerException)
    {
        ErrorNumber = errorNumber;
    }

    /// <summary>The number of the error reported to the client: the SQL Server one when the engine models it, 50004 otherwise.</summary>
    public uint ErrorNumber { get; }
}
