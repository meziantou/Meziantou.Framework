---
title: QUIC connections
description: Connect and listen with MsQuic, and use datagrams, streams, priorities, statistics and close codes.
---

[MsQuicConnection](cref:Meziantou.Framework.MsQuic.MsQuicConnection), [MsQuicListener](cref:Meziantou.Framework.MsQuic.MsQuicListener) and [MsQuicStream](cref:Meziantou.Framework.MsQuic.MsQuicStream) follow the shape of `QuicConnection`, `QuicListener` and `QuicStream` of `System.Net.Quic`. See [Getting started](02-GettingStarted.md) for a complete example.

## Connect and listen

- [MsQuicConnection.ConnectAsync](cref:Meziantou.Framework.MsQuic.MsQuicConnection.ConnectAsync) takes [MsQuicClientConnectionOptions](cref:Meziantou.Framework.MsQuic.MsQuicClientConnectionOptions): the address (an `IPEndPoint`, or a `DnsEndPoint` whose addresses are tried in order) and the TLS options. The application protocols (ALPN) are required.
- The certificate of the server is validated like `SslStream` does. Its name must match `TargetHost`, which is the host of the address when it is `null`. An empty `TargetHost` matches no certificate: the errors of the validation include `RemoteCertificateNameMismatch`, and the connection fails unless `RemoteCertificateValidationCallback` accepts the certificate. This callback can decide instead of the validation, for instance to accept a certificate by its hash.
- [MsQuicListener.ListenAsync](cref:Meziantou.Framework.MsQuic.MsQuicListener.ListenAsync) takes the address and the application protocols, and a callback that returns the options of each connection, from its server name. Return the same [MsQuicServerConnectionOptions](cref:Meziantou.Framework.MsQuic.MsQuicServerConnectionOptions) instance for the same options: the listener creates the TLS configuration of an instance once, and keeps it as long as the instance is alive.
- [ListenBacklog](cref:Meziantou.Framework.MsQuic.MsQuicListenerOptions.ListenBacklog) is the number of connections whose handshake completed and that wait for [AcceptConnectionAsync](cref:Meziantou.Framework.MsQuic.MsQuicListener.AcceptConnectionAsync). While it is full, the listener refuses the new connections, and closes the ones whose handshake completes. The connections still in the handshake do not count, so a client that never completes its handshake does not keep the others out.
- The time of a handshake is limited, even when the client keeps the connection active: the callback has 10 seconds to return the options, then the rest of the handshake has [HandshakeTimeout](cref:Meziantou.Framework.MsQuic.MsQuicConnectionOptions.HandshakeTimeout) (10 seconds by default). Past it, the listener closes the connection. The `CancellationToken` of the callback is canceled at the end of its 10 seconds, when the client leaves and when the listener is disposed: pass it to the asynchronous work of the callback, as the connection closes without waiting for a callback that ignores it. The callback runs on the thread pool, so one that blocks does not stop the other connections.
- Disposing the listener closes the connections that wait for [AcceptConnectionAsync](cref:Meziantou.Framework.MsQuic.MsQuicListener.AcceptConnectionAsync), all at the same time. The connections the application accepted stay open.

## Datagrams

Datagrams are unreliable and unordered. Both sides must set [EnableDatagrams](cref:Meziantou.Framework.MsQuic.MsQuicConnectionOptions.EnableDatagrams) before either can send one.

- [IsDatagramSendEnabled](cref:Meziantou.Framework.MsQuic.MsQuicConnection.IsDatagramSendEnabled) tells whether datagrams can be sent now. It is set when `ConnectAsync` and `AcceptConnectionAsync` return, on both sides.
- [MaxDatagramSendSize](cref:Meziantou.Framework.MsQuic.MsQuicConnection.MaxDatagramSendSize) can grow during the connection, as path MTU discovery finds a larger MTU: read it before each send. On a server connection, it starts at the size allowed by the minimum MTU of QUIC, 1,168 bytes.
- [SendDatagramAsync](cref:Meziantou.Framework.MsQuic.MsQuicConnection.SendDatagramAsync) completes when the datagram is sent on the network, and throws an [MsQuicException](cref:Meziantou.Framework.MsQuic.MsQuicException) for a datagram that is too large.
- [ReceiveDatagramAsync](cref:Meziantou.Framework.MsQuic.MsQuicConnection.ReceiveDatagramAsync) returns the next datagram. When the application does not read them fast enough, the oldest are dropped, beyond [ReceivedDatagramQueueCapacity](cref:Meziantou.Framework.MsQuic.MsQuicConnectionOptions.ReceivedDatagramQueueCapacity).

## Streams

- [OpenOutboundStreamAsync](cref:Meziantou.Framework.MsQuic.MsQuicConnection.OpenOutboundStreamAsync) waits until the peer allows one more stream, or fails with `StreamLimitReached` when `waitUntilAvailable` is `false`. Canceling its `CancellationToken` stops the wait, and the connection stays open. When the connection closes, it throws an [MsQuicException](cref:Meziantou.Framework.MsQuic.MsQuicException) with the reason.
- [AcceptInboundStreamAsync](cref:Meziantou.Framework.MsQuic.MsQuicConnection.AcceptInboundStreamAsync) returns the streams the peer opens. A stream counts against [MaxInboundBidirectionalStreams](cref:Meziantou.Framework.MsQuic.MsQuicConnectionOptions.MaxInboundBidirectionalStreams) or [MaxInboundUnidirectionalStreams](cref:Meziantou.Framework.MsQuic.MsQuicConnectionOptions.MaxInboundUnidirectionalStreams) until it is disposed, even once the peer completed it: the peer cannot open more streams than the application accepts and disposes.
- A stream keeps at most [MaxStreamReceiveBufferSize](cref:Meziantou.Framework.MsQuic.MsQuicConnectionOptions.MaxStreamReceiveBufferSize) bytes (256 KiB by default) of the data the application did not read yet. Beyond it, the peer waits for flow control credit.
- This limit is for each stream, and the connection has none of its own. A peer that fills all the streams it can open, while the application reads none of them, makes the connection keep about 50 MiB with the default options (200 streams of 256 KiB), and MsQuic keeps a little more data of each stream in its own buffers. Read the streams or dispose them soon after [AcceptInboundStreamAsync](cref:Meziantou.Framework.MsQuic.MsQuicConnection.AcceptInboundStreamAsync) returns them, and lower the numbers of streams or `MaxStreamReceiveBufferSize` when the peers are not trusted. A smaller buffer also lowers the throughput of a stream on a network with a high latency.
- Disposing a stream completes its writes and waits for the peer to acknowledge the data, at most [StreamDisposeTimeout](cref:Meziantou.Framework.MsQuic.MsQuicConnectionOptions.StreamDisposeTimeout) (10 seconds by default). Past it, the stream is aborted with [DefaultStreamErrorCode](cref:Meziantou.Framework.MsQuic.MsQuicConnectionOptions.DefaultStreamErrorCode), so a peer that does not read the stream cannot block the disposal. A read that waits for data ends with an `ObjectDisposedException`.
- `WriteAsync` with `completeWrites: true` sends the data and the end of the stream in the same packet. [Abort](cref:Meziantou.Framework.MsQuic.MsQuicStream.Abort) sends RESET_STREAM or STOP_SENDING with an application error code, which the peer reads in [MsQuicException.ApplicationErrorCode](cref:Meziantou.Framework.MsQuic.MsQuicException.ApplicationErrorCode).
- [Priority](cref:Meziantou.Framework.MsQuic.MsQuicStream.Priority) goes from 0 to 65535: the data of the streams with a higher priority is sent first.
- Canceling a read or a write aborts that side of the stream, even when the `CancellationToken` is already canceled before the call. A write that the peer or [Abort](cref:Meziantou.Framework.MsQuic.MsQuicStream.Abort) interrupts throws, so a `WriteAsync` that returns was not interrupted.

## Statistics and congestion control

[GetStatistics](cref:Meziantou.Framework.MsQuic.MsQuicConnection.GetStatistics) returns the round-trip time, the bytes and packets sent and received, the lost packets and the congestion window. [CongestionControlAlgorithm](cref:Meziantou.Framework.MsQuic.MsQuicConnectionOptions.CongestionControlAlgorithm) picks CUBIC or BBR.

## Close

[CloseAsync](cref:Meziantou.Framework.MsQuic.MsQuicConnection.CloseAsync) closes the connection with an application error code. [Closed](cref:Meziantou.Framework.MsQuic.MsQuicConnection.Closed) completes with the reason the connection closed: the error code of the peer, the idle timeout... Dispose the connections, the streams and the listeners: MsQuic keeps a connection alive until it is closed.
