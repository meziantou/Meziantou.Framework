using System.Globalization;
using System.Net;
using Meziantou.Framework.MsQuic;
using Meziantou.Framework.WebTransport.Http3;

namespace Meziantou.Framework.WebTransport;

/// <summary>A WebTransport CONNECT request a <see cref="WebTransportListener"/> received: accept or reject it.</summary>
public sealed class WebTransportSessionRequest
{
    private const int Pending = 0;
    private const int Answered = 1;
    private const int Ended = 2;

    private readonly WebTransportSession _session;
    private readonly MsQuicStream _connectStream;
    private int _state;

    internal WebTransportSessionRequest(WebTransportSession session, MsQuicStream connectStream, IReadOnlyList<KeyValuePair<string, string>> headers, string authority, string path, IReadOnlyList<string> protocols, IPEndPoint? remoteEndPoint)
    {
        _session = session;
        _connectStream = connectStream;
        Headers = headers;
        Authority = authority;
        Path = path;
        Protocols = protocols;
        RemoteEndPoint = remoteEndPoint;
    }

    /// <summary>Gets the <c>:authority</c> of the request: the host and the port.</summary>
    public string Authority { get; }

    /// <summary>Gets the <c>:path</c> of the request: the path and the query.</summary>
    public string Path { get; }

    /// <summary>Gets the headers of the request, without the pseudo-headers.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Headers { get; }

    /// <summary>Gets the value of the <c>origin</c> header, if any.</summary>
    public string? Origin => Headers.FirstOrDefault(header => header.Key == "origin").Value;

    /// <summary>Gets the application protocols the client offers (<c>wt-available-protocols</c>).</summary>
    public IReadOnlyList<string> Protocols { get; }

    /// <summary>Gets the address of the client.</summary>
    public IPEndPoint? RemoteEndPoint { get; }

    // The client can leave while the request waits: its session is then closed
    internal bool IsEnded => _session.CloseException is not null;

    // Waits until the client abandons the request (it resets or ends the stream, or closes the connection), then releases the
    // session. An answered request is not watched anymore: the session or the response handles its stream.
    // endOfStream reads the stream ahead of the session: ReadsClosed only completes once the data before the end is read.
    internal async Task<bool> WaitForAbandonmentAsync(Task<bool> endOfStream)
    {
        var streamClosed = Task.WhenAny(_connectStream.ReadsClosed, _connectStream.WritesClosed);
        if (await Task.WhenAny(streamClosed, endOfStream).ConfigureAwait(false) == endOfStream && !await endOfStream.ConfigureAwait(false))
        {
            await streamClosed.ConfigureAwait(false);
        }

        if (Interlocked.CompareExchange(ref _state, Ended, Pending) != Pending)
            return false;

        _session.Abandon(new WebTransportException(WebTransportError.SessionReset, "The client abandoned the request."), Http3ErrorCode.RequestCancelled);
        return true;
    }

    /// <summary>Accepts the session with a 200 response.</summary>
    /// <remarks>
    /// The method does not wait for the client to receive the response: <see cref="WebTransportSession.Closed"/> faults when
    /// the client abandons the request after this method returns.
    /// </remarks>
    /// <param name="protocol">The application protocol picked from <see cref="Protocols"/>, sent in <c>wt-protocol</c>.</param>
    /// <param name="headers">Additional response headers. The names are tokens, sent in lowercase; the values have no NUL, CR or LF, and no whitespace around them.</param>
    /// <param name="cancellationToken">The token to cancel the operation. When it is already canceled, the request is abandoned: it cannot be answered anymore.</param>
    /// <exception cref="ArgumentException">A header has an invalid name or value.</exception>
    /// <exception cref="WebTransportException">The client abandoned the request.</exception>
    public ValueTask<WebTransportSession> AcceptAsync(string? protocol = null, IEnumerable<KeyValuePair<string, string>>? headers = null, CancellationToken cancellationToken = default)
    {
        // The response is built first: an invalid protocol or header throws while the request can still be answered
        var fields = new List<QPackField> { new(":status", "200") };
        if (protocol is not null)
        {
            fields.Add(new("wt-protocol", StructuredFieldStrings.SerializeString(protocol)));
        }

        HttpFieldValidation.AddHeaders(fields, headers, nameof(headers));
        WebTransportException exception;
        if (TryAnswer(cancellationToken) && !IsEnded)
        {
            try
            {
                _session.Accept(fields);
                return ValueTask.FromResult(_session);
            }
            catch (Exception ex) when (ex is MsQuicException or ObjectDisposedException)
            {
                exception = new WebTransportException(WebTransportError.SessionReset, "The client abandoned the request.", ex);
            }
        }
        else
        {
            exception = new WebTransportException(WebTransportError.SessionReset, "The client abandoned the request.");
        }

        _session.Abandon(exception, Http3ErrorCode.RequestCancelled);
        throw exception;
    }

    /// <summary>Rejects the session.</summary>
    /// <remarks>
    /// The method does not wait for the client to receive the response. The client has 10 seconds to receive it, then the
    /// request is reset. Disposing the listener waits for the responses at most one second.
    /// </remarks>
    /// <param name="statusCode">The HTTP status code, outside 200-299.</param>
    /// <param name="headers">Additional response headers. The names are tokens, sent in lowercase; the values have no NUL, CR or LF, and no whitespace around them.</param>
    /// <param name="cancellationToken">The token to cancel the operation. When it is already canceled, the request is abandoned: it cannot be answered anymore.</param>
    /// <exception cref="ArgumentException">A header has an invalid name or value.</exception>
    public ValueTask RejectAsync(int statusCode = 404, IEnumerable<KeyValuePair<string, string>>? headers = null, CancellationToken cancellationToken = default)
    {
        if (statusCode is < 200 or > 999 or (>= 200 and <= 299))
            throw new ArgumentOutOfRangeException(nameof(statusCode), statusCode, "The status code must be a final status outside 200-299.");

        // The response is built first: invalid headers throw while the request can still be answered
        var fields = new List<QPackField> { new(":status", statusCode.ToString(CultureInfo.InvariantCulture)) };
        HttpFieldValidation.AddHeaders(fields, headers, nameof(headers));
        if (!TryAnswer(cancellationToken))
            return ValueTask.CompletedTask;

        _session.Terminate(closeInfo: null, new WebTransportException(WebTransportError.SessionRejected, "The session was rejected.") { StatusCode = statusCode });
        _session.Connection.SendFinalResponse(_connectStream, fields);
        return ValueTask.CompletedTask;
    }

    // Returns false when the client abandoned the request
    private bool TryAnswer(CancellationToken cancellationToken)
    {
        var state = Interlocked.CompareExchange(ref _state, Answered, Pending);
        if (state == Answered)
            throw new InvalidOperationException("The request was already answered.");

        if (cancellationToken.IsCancellationRequested)
        {
            // The application may not use the request after the cancellation: its session and its stream are released
            if (state == Pending)
            {
                _session.Abandon(new WebTransportException(WebTransportError.SessionClosed, "The request was canceled."), Http3ErrorCode.RequestRejected);
            }

            cancellationToken.ThrowIfCancellationRequested();
        }

        return state == Pending;
    }
}
