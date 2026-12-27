---
title: WebTransport sessions
description: Open WebTransport sessions as a client, accept them as a server, and use their streams and datagrams.
---

A WebTransport session is an extended CONNECT request on an HTTP/3 connection. See [Getting started](02-GettingStarted.md) for a complete example.

## Client

[WebTransportSession.ConnectAsync](cref:Meziantou.Framework.WebTransport.WebTransportSession.ConnectAsync) opens a QUIC connection to the host of the `https` URL, checks that the server supports WebTransport, and sends the CONNECT request. [WebTransportClientOptions](cref:Meziantou.Framework.WebTransport.WebTransportClientOptions) sets:

- [Headers](cref:Meziantou.Framework.WebTransport.WebTransportClientOptions.Headers): headers added to the request, such as `origin`. The names are tokens, sent in lowercase, and the values have no NUL, CR or LF and no whitespace around them. Pseudo-headers and the connection-specific headers of HTTP/1.1 (`connection`, `transfer-encoding`, `upgrade`, ...) are not allowed. [ConnectAsync](cref:Meziantou.Framework.WebTransport.WebTransportSession.ConnectAsync) throws an `ArgumentException` before connecting when a header is invalid.
- `Protocols`: the application protocols the client offers. The server picks one, in [Protocol](cref:Meziantou.Framework.WebTransport.WebTransportSession.Protocol).
- `ServerCertificateHashes`: the SHA-256 hashes of the certificates to accept instead of validating the certificate against the trusted roots. As in the browsers, the certificate must also be valid now, for at most 14 days.
- [ConnectTimeout](cref:Meziantou.Framework.WebTransport.WebTransportClientOptions.ConnectTimeout) (default 30 seconds): the time [ConnectAsync](cref:Meziantou.Framework.WebTransport.WebTransportSession.ConnectAsync) can take, up to the response of the server. Past it, [ConnectAsync](cref:Meziantou.Framework.WebTransport.WebTransportSession.ConnectAsync) throws a [WebTransportException](cref:Meziantou.Framework.WebTransport.WebTransportException) with the [WebTransportError.ConnectionFailed](cref:Meziantou.Framework.WebTransport.WebTransportError.ConnectionFailed) error. `Timeout.InfiniteTimeSpan` disables it.
- [MaxIncomingStreams](cref:Meziantou.Framework.WebTransport.WebTransportClientOptions.MaxIncomingStreams) (default 100): the number of streams of each type the server can open at the same time, from 0 to 65535.

A rejected request throws a [WebTransportException](cref:Meziantou.Framework.WebTransport.WebTransportException) whose `StatusCode` is the status of the response. A response whose fields are malformed (a name that is not a lowercase token, or a value with NUL, CR or LF) throws a [WebTransportException](cref:Meziantou.Framework.WebTransport.WebTransportException) with the [WebTransportError.ProtocolError](cref:Meziantou.Framework.WebTransport.WebTransportError.ProtocolError) error, as any other violation of HTTP/3 by the server does. A server that is shutting down (it sent a GOAWAY frame before it processed the request) gives the [WebTransportError.ConnectionFailed](cref:Meziantou.Framework.WebTransport.WebTransportError.ConnectionFailed) error.

## Server

[WebTransportListener.AcceptAsync](cref:Meziantou.Framework.WebTransport.WebTransportListener.AcceptAsync) returns the next [WebTransportSessionRequest](cref:Meziantou.Framework.WebTransport.WebTransportSessionRequest): its path, its headers and the protocols the client offers. Accept it with [AcceptAsync](cref:Meziantou.Framework.WebTransport.WebTransportSessionRequest.AcceptAsync), with the protocol you pick and response headers, or reject it with [RejectAsync](cref:Meziantou.Framework.WebTransport.WebTransportSessionRequest.RejectAsync) and a status code. A connection can carry several sessions: the listener advertises [MaxIncomingStreams](cref:Meziantou.Framework.WebTransport.WebTransportListenerOptions.MaxIncomingStreams) as its maximum number of sessions (`SETTINGS_WEBTRANSPORT_MAX_SESSIONS`), since each session is a request stream.

The response headers follow the rules of the client headers: [AcceptAsync](cref:Meziantou.Framework.WebTransport.WebTransportSessionRequest.AcceptAsync) and [RejectAsync](cref:Meziantou.Framework.WebTransport.WebTransportSessionRequest.RejectAsync) throw an `ArgumentException` for an invalid header, and the request can still be answered.

Neither method waits for the client: they return once the response is given to MsQuic, so a client that does not read its responses does not delay the next requests.

- When the client abandons an accepted request before it receives the response, [Closed](cref:Meziantou.Framework.WebTransport.WebTransportSession.Closed) faults.
- The client has 10 seconds to receive the response of a rejected request, then the request is reset. Disposing the listener waits for these responses, at most one second.
- When their `CancellationToken` is already canceled, the request is abandoned: it is reset, and it cannot be answered anymore.

A request that its client abandons (it resets or ends the request, or closes the connection) before [AcceptAsync](cref:Meziantou.Framework.WebTransport.WebTransportListener.AcceptAsync) returns it leaves the queue. Accepting a request that its client abandoned since throws a [WebTransportException](cref:Meziantou.Framework.WebTransport.WebTransportException) with the [WebTransportError.SessionReset](cref:Meziantou.Framework.WebTransport.WebTransportError.SessionReset) error.

Disposing the listener ends its sessions at once, and closes all the connections at the same time. It takes at most a few seconds, even when the clients do not answer anymore.

### Limits

[WebTransportListenerOptions](cref:Meziantou.Framework.WebTransport.WebTransportListenerOptions) bounds what the clients can make the listener hold:

- [MaxIncomingStreams](cref:Meziantou.Framework.WebTransport.WebTransportListenerOptions.MaxIncomingStreams) (default 100): the number of streams of each type a client can open at the same time on a connection, from 0 to 65535.
- [MaxPendingSessionRequests](cref:Meziantou.Framework.WebTransport.WebTransportListenerOptions.MaxPendingSessionRequests) (default 128): the requests that wait for [AcceptAsync](cref:Meziantou.Framework.WebTransport.WebTransportListener.AcceptAsync). When the queue is full, the listener answers the next requests with a 503 response.
- [MaxConnections](cref:Meziantou.Framework.WebTransport.WebTransportListenerOptions.MaxConnections) (default: no limit): the connections open at the same time. Only the connections whose handshake completed count; the listener closes the next ones with `H3_EXCESSIVE_LOAD`.
- [RequestHeadersTimeout](cref:Meziantou.Framework.WebTransport.WebTransportListenerOptions.RequestHeadersTimeout) (default 10 seconds): the time a client has, once it opens a stream, to send the header of the stream and, for a request, its HEADERS frame. The listener then resets the stream with `H3_REQUEST_REJECTED`. `Timeout.InfiniteTimeSpan` disables it.
- [UnusedConnectionTimeout](cref:Meziantou.Framework.WebTransport.WebTransportListenerOptions.UnusedConnectionTimeout) (default 30 seconds): the time a connection stays open without a session and without a request that waits for an answer, even when the client keeps the connection active. It starts when the connection is accepted, and again when the last session or request ends. The listener then closes the connection with `H3_NO_ERROR`. A request whose HEADERS frame is not complete does not count. Increase it when clients open sessions on the same connection with longer pauses; `Timeout.InfiniteTimeSpan` disables it.
- [ReceivedDatagramQueueCapacity](cref:Meziantou.Framework.WebTransport.WebTransportListenerOptions.ReceivedDatagramQueueCapacity) (default 1024): the received datagrams kept for each session until [ReceiveDatagramAsync](cref:Meziantou.Framework.WebTransport.WebTransportSession.ReceiveDatagramAsync) reads them. The queue also holds at most 1500 bytes, the size of a QUIC packet, per datagram of its capacity: 1.5 MB by default. A client can send larger datagrams, up to 64 KiB, in the capsules of the CONNECT stream; the queue then keeps fewer of them. The oldest datagrams are dropped, and the last one is always kept. The client has the same option.

The listener also skips at most 64 KiB of frames of unknown types before the HEADERS frame of a request, and resets the stream with `H3_EXCESSIVE_LOAD` after that. A request whose fields are malformed (RFC 9114, section 4.1.2) is reset with `H3_MESSAGE_ERROR` and never reaches [AcceptAsync](cref:Meziantou.Framework.WebTransport.WebTransportListener.AcceptAsync).

## Streams and datagrams

- [OpenBidirectionalStreamAsync](cref:Meziantou.Framework.WebTransport.WebTransportSession.OpenBidirectionalStreamAsync), [OpenUnidirectionalStreamAsync](cref:Meziantou.Framework.WebTransport.WebTransportSession.OpenUnidirectionalStreamAsync) and [AcceptStreamAsync](cref:Meziantou.Framework.WebTransport.WebTransportSession.AcceptStreamAsync) work in both directions.
- Opening a stream waits until the peer allows one more stream. The wait ends with a [WebTransportException](cref:Meziantou.Framework.WebTransport.WebTransportException) when the session ends. Set `waitUntilAvailable` to `false` to fail instead of waiting.
- The streams that wait for [AcceptStreamAsync](cref:Meziantou.Framework.WebTransport.WebTransportSession.AcceptStreamAsync) are released when the session ends: it then throws a [WebTransportException](cref:Meziantou.Framework.WebTransport.WebTransportException).
- [WebTransportStream.Abort](cref:Meziantou.Framework.WebTransport.WebTransportStream.Abort) takes a 32-bit application error code, which the peer reads in [StreamErrorCode](cref:Meziantou.Framework.WebTransport.WebTransportException.StreamErrorCode). A stream that is disposed before its end, or whose read or write is canceled, is aborted with the code 0. The session stays open.
- [SendDatagramAsync](cref:Meziantou.Framework.WebTransport.WebTransportSession.SendDatagramAsync) sends at most [MaxDatagramSize](cref:Meziantou.Framework.WebTransport.WebTransportSession.MaxDatagramSize) bytes; the size can grow during the session.

## Close and drain

- [CloseAsync](cref:Meziantou.Framework.WebTransport.WebTransportSession.CloseAsync) closes the session with an error code and a reason of at most 1024 bytes. The streams of the session are aborted. The peer has 5 seconds to receive the code and the reason: past this time, the session is reset. Canceling the `CancellationToken` stops the wait, and the session still closes. Disposing an open session closes it with the code 0, and has the same limit.
- [Closed](cref:Meziantou.Framework.WebTransport.WebTransportSession.Closed) completes with the code and the reason of the peer, or `0` and an empty reason when the peer ends the session without one. It completes as soon as the code arrives, even when the peer keeps its side of the session open. It faults when the session ends abruptly: the connection is lost, or the CONNECT stream is reset. When the peer violates the protocol, the error is [WebTransportError.ProtocolError](cref:Meziantou.Framework.WebTransport.WebTransportError.ProtocolError).
- [DrainAsync](cref:Meziantou.Framework.WebTransport.WebTransportSession.DrainAsync) asks the peer to end the session, and [Draining](cref:Meziantou.Framework.WebTransport.WebTransportSession.Draining) completes when the peer asks, or when the server shuts down the connection (GOAWAY). [DrainAsync](cref:Meziantou.Framework.WebTransport.WebTransportSession.DrainAsync) throws a [WebTransportException](cref:Meziantou.Framework.WebTransport.WebTransportException) when the session is closed, when the peer stopped reading the CONNECT stream ([WebTransportError.StreamAborted](cref:Meziantou.Framework.WebTransport.WebTransportError.StreamAborted)), and when the request cannot be sent within 5 seconds because the peer does not read its data ([WebTransportError.OperationAborted](cref:Meziantou.Framework.WebTransport.WebTransportError.OperationAborted)). The session stays open in the last two cases.
