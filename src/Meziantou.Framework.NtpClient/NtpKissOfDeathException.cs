using System.Net;

namespace Meziantou.Framework.Ntp;

/// <summary>
/// The exception thrown when an NTP server refuses to answer with a Kiss-o'-Death packet (RFC 5905 section 7.4).
/// </summary>
/// <remarks>
/// The client does not retry a refused query. Do not query the server again after <c>DENY</c> or <c>RSTR</c>, and query it
/// less often after <c>RATE</c>.
/// </remarks>
public sealed class NtpKissOfDeathException : Exception
{
    /// <summary>Initializes a new instance of the <see cref="NtpKissOfDeathException"/> class.</summary>
    public NtpKissOfDeathException()
        : this("The NTP server refused the query with a Kiss-o'-Death packet.")
    {
    }

    /// <summary>Initializes a new instance of the <see cref="NtpKissOfDeathException"/> class with a message.</summary>
    /// <param name="message">The message that describes the error.</param>
    public NtpKissOfDeathException(string message)
        : base(message)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="NtpKissOfDeathException"/> class with a message and an inner exception.</summary>
    /// <param name="message">The message that describes the error.</param>
    /// <param name="innerException">The exception that caused this one.</param>
    public NtpKissOfDeathException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    internal NtpKissOfDeathException(IPEndPoint endpoint, string? kissCode)
        : base(CreateMessage(endpoint, kissCode))
    {
        EndPoint = endpoint;
        KissCode = kissCode;
    }

    /// <summary>Gets the address and the port of the server that refused the query.</summary>
    public IPEndPoint? EndPoint { get; }

    /// <summary>
    /// Gets the Kiss-o'-Death code: <c>RATE</c> when the client queries the server too often, <c>DENY</c> or <c>RSTR</c>
    /// when it is not allowed to query it. Another code, or <see langword="null"/> when the packet has none, is only
    /// possible in a measurement when <see cref="NtpClientOptions.ValidateResponse"/> is disabled.
    /// </summary>
    public string? KissCode { get; }

    /// <summary>Gets a value indicating whether the code requires the client to stop querying the server, or to slow down.</summary>
    internal bool IsRefusal => NtpPacket.IsRefusalKissCode(KissCode);

    private static string CreateMessage(IPEndPoint endpoint, string? kissCode)
    {
        return kissCode switch
        {
            NtpPacket.RateKissCode => $"The NTP server '{endpoint}' refused the query because the client exceeds its rate limit (Kiss-o'-Death code {kissCode}). Query it less often.",
            NtpPacket.DenyKissCode or NtpPacket.RestrictKissCode => $"The NTP server '{endpoint}' denied access to the client (Kiss-o'-Death code {kissCode}). Do not query it again.",
            null => $"The NTP server '{endpoint}' returned a Kiss-o'-Death packet without a code.",
            _ => $"The NTP server '{endpoint}' returned a Kiss-o'-Death packet (code {kissCode}).",
        };
    }
}
