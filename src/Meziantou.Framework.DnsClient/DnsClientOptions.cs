using System.Net;

namespace Meziantou.Framework.DnsClient;

/// <summary>
/// Configuration options for <see cref="DnsClient"/>.
/// </summary>
public sealed class DnsClientOptions
{
    /// <summary>Gets or sets the query timeout. Default is 5 seconds.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Gets or sets a value indicating whether to include EDNS(0) OPT records in queries. Default is <see langword="true"/>.</summary>
    public bool EnableEdns { get; set; } = true;

    /// <summary>
    /// Gets or sets the EDNS UDP payload size. Default is 1232, the value recommended by RFC 9715 and DNS Flag Day
    /// 2020 to avoid IP fragmentation; larger UDP answers are routinely dropped by middleboxes.
    /// </summary>
    public ushort EdnsUdpPayloadSize { get; set; } = 1232;

    /// <summary>Gets or sets a value indicating whether to set the DNSSEC OK (DO) flag. Default is <see langword="false"/>.</summary>
    public bool DnssecOk { get; set; }

    /// <summary>Gets or sets how DNSSEC responses are validated. Default is <see cref="DnssecValidationMode.None"/>.</summary>
    public DnssecValidationMode DnssecValidationMode { get; set; }

    /// <summary>Gets or sets the DNSSEC trust anchors used for local validation.</summary>
    public IReadOnlyList<DnssecTrustAnchor> DnssecTrustAnchors { get; set; } = global::Meziantou.Framework.DnsClient.DnssecTrustAnchors.Root;

    /// <summary>Gets or sets the time provider used for DNSSEC signature lifetime checks.</summary>
    public TimeProvider TimeProvider { get; set; } = TimeProvider.System;

    /// <summary>
    /// Gets or sets a value indicating whether a truncated (TC) UDP response is automatically re-issued over TCP,
    /// as RFC 1035 section 4.2.1 requires. Default is <see langword="true"/>. Only applies to <see cref="DnsClientProtocol.Udp"/>.
    /// </summary>
    public bool RetryTruncatedOverTcp { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether the queries share an open connection, as RFC 7766, RFC 7858 and RFC 9250 ask.
    /// Default is <see langword="true"/>. When it is <see langword="false"/>, each query opens a connection and closes it.
    /// The client opens another shared connection when 12 queries of the current ones wait for their response, up to 8 connections.
    /// Applies to TCP (including the queries a <see cref="DnsClientProtocol.Udp"/> client sends again over TCP), DNS over
    /// TLS and DNS over QUIC. The connections of DNS over HTTPS are managed by <see cref="HttpHandler"/>.
    /// </summary>
    public bool ReuseConnections { get; set; } = true;

    /// <summary>
    /// Gets or sets how long a shared connection stays open without a query in progress. Default is 10 seconds. Use
    /// <see cref="System.Threading.Timeout.InfiniteTimeSpan"/> to keep it until the server closes it or the client is disposed. It has no
    /// effect when <see cref="ReuseConnections"/> is <see langword="false"/>.
    /// </summary>
    public TimeSpan ConnectionIdleTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Gets or sets a value indicating whether the queries sent over DNS over TLS, DNS over HTTPS and DNS over QUIC are padded
    /// to a multiple of 128 bytes (RFC 8467), so that their size does not reveal the name. Default is <see langword="true"/>.
    /// The padding is an EDNS option: the queries without an OPT record are not padded. The queries over UDP and TCP are never
    /// padded.
    /// </summary>
    public bool EnablePadding { get; set; } = true;

    /// <summary>
    /// Gets or sets the HTTP version used for DNS over HTTPS requests. Default is HTTP/2, which every DoH resolver
    /// supports; requesting HTTP/3 costs a failed QUIC attempt per connection on hosts or servers without it.
    /// </summary>
    public Version HttpVersion { get; set; } = System.Net.HttpVersion.Version20;

    /// <summary>Gets or sets the HTTP version policy used for DNS over HTTPS requests. Default is <see cref="HttpVersionPolicy.RequestVersionOrLower"/>.</summary>
    public HttpVersionPolicy HttpVersionPolicy { get; set; } = HttpVersionPolicy.RequestVersionOrLower;

    /// <summary>Gets or sets the HTTP message handler for DNS over HTTPS. When <see langword="null"/>, a default handler is used.</summary>
    /// <remarks>
    /// The default handler does not follow the redirects of the server and ignores its cookies, and it opens several HTTP/2 or
    /// HTTP/3 connections when many queries run at the same time. A handler set here is used with its own settings.
    /// Whatever the handler, at most 800 queries of the client are in progress at the same time, and the next ones wait: a handler
    /// that opens several connections has no limit of its own.
    /// </remarks>
    public HttpMessageHandler? HttpHandler { get; set; }

    /// <summary>
    /// Gets or sets the key that signs the queries and authenticates the responses with TSIG (RFC 8945). Default is
    /// <see langword="null"/>: messages are not signed. When it is set, a response that is not signed with the key is
    /// rejected with a <see cref="DnsProtocolException"/>.
    /// </summary>
    public DnsTsigKey? TsigKey { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the queries carry DNS cookies (RFC 7873), which protect against off-path
    /// spoofing and let the server recognize the client. Default is <see langword="false"/>. It requires
    /// <see cref="EnableEdns"/>. Once the server has sent a cookie, a UDP response without one is not accepted: the query is
    /// sent again over TCP.
    /// </summary>
    public bool EnableCookies { get; set; }

    /// <summary>Gets or sets the resolver used to resolve DNS server hostnames to IP addresses.</summary>
    public Func<string, IReadOnlyList<IPAddress>>? ServerAddressResolver { get; set; }
}
