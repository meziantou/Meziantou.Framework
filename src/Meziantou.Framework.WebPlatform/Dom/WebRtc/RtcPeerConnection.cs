using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Meziantou.Framework.WebPlatform.Scripting;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>
/// A connection between the local peer and a remote peer (https://w3c.github.io/webrtc-pc/#rtcpeerconnection-interface).
/// The offer/answer negotiation follows JSEP: the session descriptions are SDP documents that the application exchanges
/// with the remote peer. The network of the library is emulated in the process: the connections whose descriptions were
/// exchanged connect to each other (ICE, DTLS and SCTP are emulated), so data channels and tracks flow between two
/// connections of the same process.
/// </summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection"/>
[IdlInterface("RTCPeerConnection", "https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection")]
public sealed partial class RtcPeerConnection : EventTarget
{
    private const int MaxUsernameLength = 509;

    /// <summary>The connections of each global object that are not closed, for the back/forward cache.</summary>
    private static readonly ConditionalWeakTable<GlobalScope, List<RtcPeerConnection>> OpenConnections = [];

    private readonly GlobalScope _global;
    private readonly Queue<(Func<Task> Start, Action<Task> Settle)> _operations = new();
    private readonly List<RtcRtpTransceiver> _transceivers = [];
    private RtcConfiguration _configuration;
    private bool _updateNegotiationNeededOnEmptyChain;
    private bool _negotiationNeeded;
    private bool _iceConnectionStateChanged;
    private int _lastStatsId;

    /// <summary>Creates a connection (https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-constructor).</summary>
    /// <param name="configuration">The configuration: the ICE servers, the policies and the certificates.</param>
    /// <exception cref="DomException">
    /// A <c>SyntaxError</c> when the URL of an ICE server is not valid, an <c>InvalidAccessError</c> when a TURN server has
    /// no credentials or a certificate expired.
    /// </exception>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-constructor"/>
    [IdlMember("constructor", "https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-constructor")]
    public RtcPeerConnection(RtcConfiguration? configuration = null)
    {
        _global = GlobalScope.Current ?? base.RelevantGlobal ?? throw DomException.InvalidState("Failed to construct 'RTCPeerConnection': There is no global object.");
        configuration ??= new RtcConfiguration();
        ValidateConfiguration(configuration);

        var now = NowMilliseconds(_global);
        foreach (var certificate in configuration.Certificates)
        {
            if (certificate.Expires <= now)
                throw new DomException("Failed to construct 'RTCPeerConnection': The certificate is expired.", "InvalidAccessError");
        }

        _configuration = CloneConfiguration(configuration);
        Certificate = configuration.Certificates.Count > 0 ? configuration.Certificates[0] : new RtcCertificate(now + RtcCertificate.DefaultExpiration);
        SessionId = (ulong)RandomNumberGenerator.GetInt32(1, int.MaxValue) << 31 | (uint)RandomNumberGenerator.GetInt32(int.MaxValue);
        Cname = CreateRandomString(16);
        lock (OpenConnections)
        {
            OpenConnections.GetOrCreateValue(_global).Add(this);
        }
    }

    /// <summary>Whether a connection of the global object is not closed: as in Chromium, its document is not kept in the back/forward cache (<c>rtc</c>).</summary>
    internal static bool HasOpenConnections(GlobalScope global)
    {
        lock (OpenConnections)
        {
            return OpenConnections.TryGetValue(global, out var connections) && connections.Count > 0;
        }
    }

    /// <summary>
    /// The document of the global object is unloaded or destroyed
    /// (https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection, the unloading document cleanup steps): its connections are closed.
    /// </summary>
    internal static void CloseConnections(GlobalScope global)
    {
        RtcPeerConnection[] openConnections;
        lock (OpenConnections)
        {
            if (!OpenConnections.TryGetValue(global, out var connections))
                return;

            openConnections = [.. connections];
        }

        foreach (var connection in openConnections)
        {
            connection.Close();
        }
    }

    internal override GlobalScope? RelevantGlobal => _global;

    internal GlobalScope? Global => _global;

    private volatile bool _isClosed;

    /// <summary>Whether the connection is closed. Read by any thread.</summary>
    internal bool IsClosed => _isClosed;

    /// <summary>The certificate of the DTLS transports.</summary>
    internal RtcCertificate Certificate { get; }

    /// <summary>The canonical name of the RTCP packets of the senders.</summary>
    internal string Cname { get; }

    /// <summary>The session identifier of the <c>o=</c> line of the descriptions.</summary>
    internal ulong SessionId { get; }

    /// <summary>Gets the local description: the pending one, else the current one.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-peerconnection-localdescription"/>
    [IdlMember("localDescription", "https://w3c.github.io/webrtc-pc/#dom-peerconnection-localdescription")]
    public RtcSessionDescription? LocalDescription => (_pendingLocal ?? _currentLocal)?.Object;

    /// <summary>Gets the local description of the last successful negotiation.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-peerconnection-currentlocaldescription"/>
    [IdlMember("currentLocalDescription", "https://w3c.github.io/webrtc-pc/#dom-peerconnection-currentlocaldescription")]
    public RtcSessionDescription? CurrentLocalDescription => _currentLocal?.Object;

    /// <summary>Gets the local description of the negotiation in progress.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-peerconnection-pendinglocaldescription"/>
    [IdlMember("pendingLocalDescription", "https://w3c.github.io/webrtc-pc/#dom-peerconnection-pendinglocaldescription")]
    public RtcSessionDescription? PendingLocalDescription => _pendingLocal?.Object;

    /// <summary>Gets the remote description: the pending one, else the current one.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-peerconnection-remotedescription"/>
    [IdlMember("remoteDescription", "https://w3c.github.io/webrtc-pc/#dom-peerconnection-remotedescription")]
    public RtcSessionDescription? RemoteDescription => (_pendingRemote ?? _currentRemote)?.Object;

    /// <summary>Gets the remote description of the last successful negotiation.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-peerconnection-currentremotedescription"/>
    [IdlMember("currentRemoteDescription", "https://w3c.github.io/webrtc-pc/#dom-peerconnection-currentremotedescription")]
    public RtcSessionDescription? CurrentRemoteDescription => _currentRemote?.Object;

    /// <summary>Gets the remote description of the negotiation in progress.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-peerconnection-pendingremotedescription"/>
    [IdlMember("pendingRemoteDescription", "https://w3c.github.io/webrtc-pc/#dom-peerconnection-pendingremotedescription")]
    public RtcSessionDescription? PendingRemoteDescription => _pendingRemote?.Object;

    /// <summary>Gets the state of the offer/answer negotiation.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-peerconnection-signaling-state"/>
    [IdlMember("signalingState", "https://w3c.github.io/webrtc-pc/#dom-peerconnection-signaling-state")]
    public RtcSignalingState SignalingState { get; private set; } = RtcSignalingState.Stable;

    /// <summary>Gets the state of the gathering of the ICE candidates.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-peerconnection-ice-gathering-state"/>
    [IdlMember("iceGatheringState", "https://w3c.github.io/webrtc-pc/#dom-peerconnection-ice-gathering-state")]
    public RtcIceGatheringState IceGatheringState { get; private set; } = RtcIceGatheringState.New;

    /// <summary>Gets the state of the ICE transports.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-peerconnection-ice-connection-state"/>
    [IdlMember("iceConnectionState", "https://w3c.github.io/webrtc-pc/#dom-peerconnection-ice-connection-state")]
    public RtcIceConnectionState IceConnectionState { get; private set; } = RtcIceConnectionState.New;

    /// <summary>Gets the state of the connection: the states of its ICE and DTLS transports.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-peerconnection-connection-state"/>
    [IdlMember("connectionState", "https://w3c.github.io/webrtc-pc/#dom-peerconnection-connection-state")]
    public RtcPeerConnectionState ConnectionState { get; private set; } = RtcPeerConnectionState.New;

    /// <summary>Gets whether the remote peer accepts trickled candidates, or null before the remote description.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-peerconnection-cantrickleicecandidates"/>
    [IdlMember("canTrickleIceCandidates", "https://w3c.github.io/webrtc-pc/#dom-peerconnection-cantrickleicecandidates")]
    public bool? CanTrickleIceCandidates { get; private set; }

    /// <summary>Gets the SCTP transport of the data channels, or null when no data channel was negotiated.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-sctp"/>
    [IdlMember("sctp", "https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-sctp")]
    public RtcSctpTransport? Sctp
    {
        get => _sctp;
        private set => _sctp = value;
    }

    // The connections of the other event loops read it to establish the SCTP association
    private volatile RtcSctpTransport? _sctp;

    /// <summary>Gets or sets the handler of the <c>negotiationneeded</c> event.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-onnegotiationneeded"/>
    [IdlMember("onnegotiationneeded", "https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-onnegotiationneeded")]
    public Action<Event>? OnNegotiationNeeded
    {
        get => GetEventHandler("negotiationneeded");
        set => SetEventHandler("negotiationneeded", value);
    }

    /// <summary>Gets or sets the handler of the <c>icecandidate</c> event.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-onicecandidate"/>
    [IdlMember("onicecandidate", "https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-onicecandidate")]
    public Action<Event>? OnIceCandidate
    {
        get => GetEventHandler("icecandidate");
        set => SetEventHandler("icecandidate", value);
    }

    /// <summary>Gets or sets the handler of the <c>icecandidateerror</c> event.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-onicecandidateerror"/>
    [IdlMember("onicecandidateerror", "https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-onicecandidateerror")]
    public Action<Event>? OnIceCandidateError
    {
        get => GetEventHandler("icecandidateerror");
        set => SetEventHandler("icecandidateerror", value);
    }

    /// <summary>Gets or sets the handler of the <c>signalingstatechange</c> event.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-onsignalingstatechange"/>
    [IdlMember("onsignalingstatechange", "https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-onsignalingstatechange")]
    public Action<Event>? OnSignalingStateChange
    {
        get => GetEventHandler("signalingstatechange");
        set => SetEventHandler("signalingstatechange", value);
    }

    /// <summary>Gets or sets the handler of the <c>iceconnectionstatechange</c> event.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-oniceconnectionstatechange"/>
    [IdlMember("oniceconnectionstatechange", "https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-oniceconnectionstatechange")]
    public Action<Event>? OnIceConnectionStateChange
    {
        get => GetEventHandler("iceconnectionstatechange");
        set => SetEventHandler("iceconnectionstatechange", value);
    }

    /// <summary>Gets or sets the handler of the <c>icegatheringstatechange</c> event.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-onicegatheringstatechange"/>
    [IdlMember("onicegatheringstatechange", "https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-onicegatheringstatechange")]
    public Action<Event>? OnIceGatheringStateChange
    {
        get => GetEventHandler("icegatheringstatechange");
        set => SetEventHandler("icegatheringstatechange", value);
    }

    /// <summary>Gets or sets the handler of the <c>connectionstatechange</c> event.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-onconnectionstatechange"/>
    [IdlMember("onconnectionstatechange", "https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-onconnectionstatechange")]
    public Action<Event>? OnConnectionStateChange
    {
        get => GetEventHandler("connectionstatechange");
        set => SetEventHandler("connectionstatechange", value);
    }

    /// <summary>Gets or sets the handler of the <c>track</c> event.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-ontrack"/>
    [IdlMember("ontrack", "https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-ontrack")]
    public Action<Event>? OnTrack
    {
        get => GetEventHandler("track");
        set => SetEventHandler("track", value);
    }

    /// <summary>Gets or sets the handler of the <c>datachannel</c> event.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-ondatachannel"/>
    [IdlMember("ondatachannel", "https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-ondatachannel")]
    public Action<Event>? OnDataChannel
    {
        get => GetEventHandler("datachannel");
        set => SetEventHandler("datachannel", value);
    }

    /// <summary>Generates a certificate for the DTLS transports (https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-generatecertificate).</summary>
    /// <param name="keygenAlgorithm">
    /// The algorithm: <c>{ name: "ECDSA", namedCurve: "P-256" }</c> or <c>{ name: "RSASSA-PKCS1-v1_5", modulusLength,
    /// publicExponent, hash: "SHA-256" }</c>, with an optional <c>expires</c> (the validity in milliseconds).
    /// </param>
    /// <returns>The certificate.</returns>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-generatecertificate"/>
    [IdlMember("generateCertificate", "https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-generatecertificate")]
    public static Task<RtcCertificate> GenerateCertificate(object? keygenAlgorithm)
    {
        var global = GlobalScope.Current;
        var operations = global?.ScriptEngine?.GetScriptValueOperations(global) ?? DotNetScriptValueOperations.Instance;
        try
        {
            var expires = ParseKeygenAlgorithm(operations, keygenAlgorithm);
            var now = global is null ? (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() : NowMilliseconds(global);
            return Task.FromResult(new RtcCertificate(now + expires));
        }
        catch (Exception ex) when (ex is DomException or TypeErrorException)
        {
            return Task.FromException<RtcCertificate>(ex);
        }
    }

    private static ulong ParseKeygenAlgorithm(IScriptValueOperations operations, object? algorithm)
    {
        if (operations.IsString(algorithm) || algorithm is string)
            throw DomException.NotSupported($"Failed to execute 'generateCertificate' on 'RTCPeerConnection': The algorithm '{operations.ToDomString(algorithm)}' is not supported.");

        if (!operations.IsObject(algorithm))
            throw new TypeErrorException("Failed to execute 'generateCertificate' on 'RTCPeerConnection': The algorithm must be an object or a string.");

        var record = operations.ToRecord(algorithm);
        object? Get(string name) => record.Find(pair => pair.Key == name).Value;

        // The expiration is converted first (a TypeError when it is not a valid [EnforceRange] DOMTimeStamp)
        var expires = RtcCertificate.DefaultExpiration;
        if (Get("expires") is { } expiresValue && !operations.IsNullOrUndefined(expiresValue))
        {
            var value = operations.ToNumber(expiresValue);
            if (double.IsNaN(value) || double.IsInfinity(value))
                throw new TypeErrorException("Failed to execute 'generateCertificate' on 'RTCPeerConnection': The expiration is not a finite number.");

            value = Math.Truncate(value);
            if (value < 0 || value > 9007199254740991)
                throw new TypeErrorException("Failed to execute 'generateCertificate' on 'RTCPeerConnection': The expiration is out of range.");

            expires = (ulong)value;
        }

        var name = Get("name") is { } nameValue && !operations.IsNullOrUndefined(nameValue) ? operations.ToDomString(nameValue) : null;
        if (string.Equals(name, "ECDSA", StringComparison.OrdinalIgnoreCase))
        {
            var curve = Get("namedCurve") is { } curveValue && !operations.IsNullOrUndefined(curveValue) ? operations.ToDomString(curveValue) : null;
            if (curve != "P-256")
                throw DomException.NotSupported("Failed to execute 'generateCertificate' on 'RTCPeerConnection': Only the P-256 curve is supported.");

            return expires;
        }

        if (string.Equals(name, "RSASSA-PKCS1-v1_5", StringComparison.OrdinalIgnoreCase))
        {
            var hash = Get("hash") switch
            {
                null => null,
                var value when operations.IsNullOrUndefined(value) => null,
                var value when operations.IsObject(value) => operations.ToRecord(value).Find(pair => pair.Key == "name").Value is { } hashName ? operations.ToDomString(hashName) : null,
                var value => operations.ToDomString(value),
            };
            if (!string.Equals(hash, "SHA-256", StringComparison.OrdinalIgnoreCase))
                throw DomException.NotSupported("Failed to execute 'generateCertificate' on 'RTCPeerConnection': Only the SHA-256 hash is supported.");

            var modulusLength = Get("modulusLength") is { } modulusValue && !operations.IsNullOrUndefined(modulusValue) ? operations.ToNumber(modulusValue) : 0;
            if (modulusLength is not (1024 or 2048 or 3072 or 4096))
                throw DomException.NotSupported("Failed to execute 'generateCertificate' on 'RTCPeerConnection': The modulus length is not supported.");

            return expires;
        }

        throw DomException.NotSupported($"Failed to execute 'generateCertificate' on 'RTCPeerConnection': The algorithm '{name}' is not supported.");
    }

    /// <summary>Returns the configuration of the connection (https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-getconfiguration).</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-getconfiguration"/>
    [IdlMember("getConfiguration", "https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-getconfiguration")]
    public RtcConfiguration GetConfiguration() => CloneConfiguration(_configuration);

    /// <summary>Updates the configuration of the connection (https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-setconfiguration).</summary>
    /// <param name="configuration">The new configuration. The certificates and the policies cannot change.</param>
    /// <exception cref="DomException">
    /// An <c>InvalidStateError</c> when the connection is closed, an <c>InvalidModificationError</c> when a value that cannot
    /// change changed, a <c>SyntaxError</c> or an <c>InvalidAccessError</c> when an ICE server is not valid.
    /// </exception>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-setconfiguration"/>
    [IdlMember("setConfiguration", "https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-setconfiguration")]
    public void SetConfiguration(RtcConfiguration? configuration = null)
    {
        configuration ??= new RtcConfiguration();
        if (IsClosed)
            throw DomException.InvalidState("Failed to execute 'setConfiguration' on 'RTCPeerConnection': The peer connection is closed.");

        if (configuration.Certificates.Count > 0 && (configuration.Certificates.Count != 1 || !ReferenceEquals(configuration.Certificates[0], Certificate)))
            throw new DomException("Failed to execute 'setConfiguration' on 'RTCPeerConnection': The certificates cannot change.", "InvalidModificationError");

        if (configuration.BundlePolicy != _configuration.BundlePolicy)
            throw new DomException("Failed to execute 'setConfiguration' on 'RTCPeerConnection': The bundle policy cannot change.", "InvalidModificationError");

        if (configuration.RtcpMuxPolicy != _configuration.RtcpMuxPolicy)
            throw new DomException("Failed to execute 'setConfiguration' on 'RTCPeerConnection': The RTCP mux policy cannot change.", "InvalidModificationError");

        if (configuration.IceCandidatePoolSize != _configuration.IceCandidatePoolSize && (_pendingLocal ?? _currentLocal) is not null)
            throw new DomException("Failed to execute 'setConfiguration' on 'RTCPeerConnection': The candidate pool size cannot change after the local description is set.", "InvalidModificationError");

        if (configuration.AlwaysNegotiateDataChannels != _configuration.AlwaysNegotiateDataChannels)
            throw new DomException("Failed to execute 'setConfiguration' on 'RTCPeerConnection': alwaysNegotiateDataChannels cannot change.", "InvalidModificationError");

        ValidateConfiguration(configuration);
        _configuration = CloneConfiguration(configuration, _configuration.Certificates);
    }

    private static void ValidateConfiguration(RtcConfiguration configuration)
    {
        foreach (var server in configuration.IceServers)
        {
            var urls = server.Urls.One is { } one ? [one] : server.Urls.Many ?? [];
            if (urls.Count == 0)
                throw new DomException("Failed to construct 'RTCPeerConnection': The ICE server has no URL.", "SyntaxError");

            foreach (var url in urls)
            {
                var scheme = ParseIceServerUrl(url);
                if (scheme is "turn" or "turns")
                {
                    if (server.Username is null || server.Credential is null)
                        throw new DomException("Failed to construct 'RTCPeerConnection': A TURN server requires a username and a credential.", "InvalidAccessError");

                    if (server.Credential.Length == 0)
                        throw new DomException("Failed to construct 'RTCPeerConnection': The credential of the TURN server is empty.", "InvalidAccessError");

                    if (server.Username.Length > MaxUsernameLength)
                        throw new DomException("Failed to construct 'RTCPeerConnection': The username of the TURN server is too long.", "InvalidAccessError");
                }
            }
        }
    }

    /// <summary>Validates the URL of an ICE server (RFC 7064, RFC 7065) and returns its scheme.</summary>
    internal static string ParseIceServerUrl(string url)
    {
        static DomException Invalid(string url) => new($"Failed to construct 'RTCPeerConnection': The ICE server URL '{url}' is not valid.", "SyntaxError");

        var colon = url.IndexOf(':', StringComparison.Ordinal);
        if (colon <= 0)
            throw Invalid(url);

        var scheme = url[..colon];
        if (scheme is not ("stun" or "stuns" or "turn" or "turns"))
            throw Invalid(url);

        var rest = url[(colon + 1)..];
        var query = rest.IndexOf('?', StringComparison.Ordinal);
        if (query >= 0)
        {
            var parameters = rest[(query + 1)..];
            rest = rest[..query];
            if (scheme is "stun" or "stuns" || parameters is not ("transport=udp" or "transport=tcp"))
                throw Invalid(url);
        }

        // host [ ":" port ]: an IPv6 address is enclosed in brackets
        string host;
        string? port = null;
        if (rest.Length > 0 && rest[0] == '[')
        {
            var end = rest.IndexOf(']', StringComparison.Ordinal);
            if (end < 0)
                throw Invalid(url);

            host = rest[..(end + 1)];
            var after = rest[(end + 1)..];
            if (after.Length > 0)
            {
                if (after[0] != ':')
                    throw Invalid(url);

                port = after[1..];
            }

            // IP-literal of RFC 3986, without a zone ID: IPAddress also parses a scope ID ("%" and any characters)
            var literal = host[1..^1];
            if (!literal.All(c => char.IsAsciiHexDigit(c) || c is ':' or '.') || !System.Net.IPAddress.TryParse(literal, out var address) || address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetworkV6)
                throw Invalid(url);
        }
        else
        {
            var portSeparator = rest.IndexOf(':', StringComparison.Ordinal);
            if (portSeparator >= 0)
            {
                if (rest.IndexOf(':', portSeparator + 1, StringComparison.Ordinal) >= 0)
                    throw Invalid(url);

                host = rest[..portSeparator];
                port = rest[(portSeparator + 1)..];
            }
            else
            {
                host = rest;
            }

            if (host.Length == 0)
                throw Invalid(url);

            foreach (var c in host)
            {
                if (!(char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_' or '~' or '%' or '!' or '$' or '&' or '\'' or '(' or ')' or '*' or '+' or ',' or ';' or '='))
                    throw Invalid(url);
            }
        }

        if (port is not null && (port.Length is 0 or > 5 || !port.All(char.IsAsciiDigit) || int.Parse(port, CultureInfo.InvariantCulture) > 65535))
            throw Invalid(url);

        return scheme;
    }

    private static RtcConfiguration CloneConfiguration(RtcConfiguration configuration, IReadOnlyList<RtcCertificate>? certificates = null) => new()
    {
        IceServers = [.. configuration.IceServers.Select(server => new RtcIceServer
        {
            Urls = server.Urls.One is { } one ? new[] { one } : server.Urls.Many?.ToArray() ?? [],
            Username = server.Username,
            Credential = server.Credential,
        })],
        IceTransportPolicy = configuration.IceTransportPolicy,
        BundlePolicy = configuration.BundlePolicy,
        RtcpMuxPolicy = configuration.RtcpMuxPolicy,
        Certificates = [.. certificates ?? configuration.Certificates],
        IceCandidatePoolSize = configuration.IceCandidatePoolSize,
        AlwaysNegotiateDataChannels = configuration.AlwaysNegotiateDataChannels,
    };

    internal static ulong NowMilliseconds(GlobalScope global)
    {
        var now = global.TimeOrigin + global.ToRelativeHighResolutionTime(global.EventLoop.GetTimestamp());
        return (ulong)Math.Max(0, Math.Floor(now));
    }

    internal static string CreateRandomString(int length)
    {
        const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
        return string.Create(length, 0, (span, _) =>
        {
            for (var i = 0; i < span.Length; i++)
            {
                span[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
            }
        });
    }

    private static (string UsernameFragment, string Password) CreateIceCredentials()
    {
        const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";
        static string Create(int length) => string.Create(length, 0, (span, _) =>
        {
            for (var i = 0; i < span.Length; i++)
            {
                span[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
            }
        });

        return (Create(4), Create(24));
    }

    internal void QueueTask(Action action) => _global.QueueGlobalTask(action);

    /// <summary>The current time, in the timeline of the global object.</summary>
    internal double Now => _global.ToRelativeHighResolutionTime(_global.EventLoop.GetTimestamp());

    /// <summary>The number of data channels that entered the open state.</summary>
    internal int OpenedDataChannelCount { get; set; }

    /// <summary>The number of data channels that left the open state.</summary>
    internal int ClosedDataChannelCount { get; set; }

    internal string CreateStatsId() => (++_lastStatsId).ToString(CultureInfo.InvariantCulture);

    /// <summary>Returns the statistics of the connection, or the ones of a track (https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-getstats).</summary>
    /// <param name="selector">The track of a sender or of a receiver of the connection, or null for all the statistics.</param>
    /// <returns>
    /// The report. The task fails with an <c>InvalidAccessError</c> when no sender or receiver, or several of them, have the track.
    /// </returns>
    /// <remarks>
    /// The media of the emulated network is not encoded: the counters of the RTP streams are the ones of usual streams during
    /// the time the media flows.
    /// </remarks>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-getstats"/>
    [IdlMember("getStats", "https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-getstats")]
    public Task<RtcStatsReport> GetStats(MediaStreamTrack? selector = null)
    {
        if (selector is null)
            return CollectStats(sender: null, receiver: null);

        var senders = _transceivers.Where(transceiver => ReferenceEquals(transceiver.Sender.Track, selector)).Select(transceiver => transceiver.Sender).ToList();
        var receivers = _transceivers.Where(transceiver => ReferenceEquals(transceiver.Receiver.Track, selector)).Select(transceiver => transceiver.Receiver).ToList();
        if (senders.Count + receivers.Count != 1)
            return Task.FromException<RtcStatsReport>(new DomException("Failed to execute 'getStats' on 'RTCPeerConnection': The track must be the one of a single sender or receiver.", "InvalidAccessError"));

        return CollectStats(senders.FirstOrDefault(), receivers.FirstOrDefault());
    }

    internal Task<RtcStatsReport> CollectStats(RtcRtpSender? sender, RtcRtpReceiver? receiver)
    {
        var completion = new TaskCompletionSource<RtcStatsReport>();
        QueueTask(() => completion.TrySetResult(RtcStatsCollector.Collect(this, sender, receiver)));
        return completion.Task;
    }

    /// <summary>The candidates of the connection are only relay candidates: the emulated network has no TURN server, so no candidate is gathered.</summary>
    internal bool GathersRelayOnly => _configuration.IceTransportPolicy == RtcIceTransportPolicy.Relay;

    /// <summary>
    /// Appends an operation to the operations chain (https://w3c.github.io/webrtc-pc/#dfn-chain-an-operation): the
    /// operations run one after the other, and the promise of an operation settles when the operation settles.
    /// </summary>
    internal Task ChainOperation(Func<Task> operation) => ChainOperation(() => operation().ContinueWith(completed =>
    {
        completed.GetAwaiter().GetResult();
        return true;
    }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default));

    internal Task<T> ChainOperation<T>(Func<Task<T>> operation)
    {
        if (IsClosed)
            return Task.FromException<T>(DomException.InvalidState("The peer connection is closed."));

        var result = new TaskCompletionSource<T>();
        _operations.Enqueue((Start, Settle));
        if (_operations.Count == 1)
        {
            RunOperations();
        }

        return result.Task;

        Task Start()
        {
            try
            {
                return operation();
            }
            catch (Exception ex)
            {
                return Task.FromException<T>(ex);
            }
        }

        void Settle(Task completed)
        {
            if (completed.IsFaulted)
            {
                result.TrySetException(completed.Exception.InnerException ?? completed.Exception);
            }
            else if (completed.IsCanceled)
            {
                result.TrySetCanceled();
            }
            else
            {
                result.TrySetResult(((Task<T>)completed).Result);
            }
        }
    }

    /// <summary>
    /// Runs the operations of the chain until one of them is pending: its completion, on the event loop, continues the chain.
    /// The operations that end at once are run by a loop, so that the depth of the stack does not depend on their number.
    /// </summary>
    private void RunOperations()
    {
        while (_operations.TryPeek(out var operation))
        {
            var task = operation.Start();
            if (!task.IsCompleted)
            {
                _ = task.ContinueWith(completed =>
                {
                    if (EndOperation(completed, operation.Settle))
                    {
                        RunOperations();
                    }
                }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                return;
            }

            if (!EndOperation(task, operation.Settle))
                return;
        }
    }

    /// <summary>Settles the promise of the first operation of the chain and removes the operation. Returns false when the connection is closed: the promise never settles, and the chain ends.</summary>
    private bool EndOperation(Task completed, Action<Task> settle)
    {
        if (IsClosed)
            return false;

        settle(completed);
        _operations.Dequeue();
        if (_operations.Count == 0 && _updateNegotiationNeededOnEmptyChain)
        {
            _updateNegotiationNeededOnEmptyChain = false;
            UpdateNegotiationNeededFlag();
        }

        return true;
    }

    /// <summary>Runs an action in a task of the event loop, and completes the returned task with its result.</summary>
    private Task<T> InTask<T>(Func<T> action)
    {
        var completion = new TaskCompletionSource<T>();
        QueueTask(() =>
        {
            try
            {
                completion.TrySetResult(action());
            }
            catch (Exception ex)
            {
                completion.TrySetException(ex);
            }
        });
        return completion.Task;
    }

    /// <summary>https://w3c.github.io/webrtc-pc/#dfn-update-the-negotiation-needed-flag</summary>
    internal void UpdateNegotiationNeededFlag()
    {
        if (IsClosed)
            return;

        if (_operations.Count > 0)
        {
            _updateNegotiationNeededOnEmptyChain = true;
            return;
        }

        QueueTask(() =>
        {
            if (IsClosed)
                return;

            if (_operations.Count > 0)
            {
                _updateNegotiationNeededOnEmptyChain = true;
                return;
            }

            if (SignalingState != RtcSignalingState.Stable)
                return;

            if (!IsNegotiationNeeded())
            {
                _negotiationNeeded = false;
                return;
            }

            if (_negotiationNeeded)
                return;

            _negotiationNeeded = true;
            FireEvent(new Event("negotiationneeded"));
        });
    }

    /// <summary>Creates an offer (https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-createoffer).</summary>
    /// <param name="options">The options: <c>iceRestart</c> generates new ICE credentials.</param>
    /// <returns>The offer, to give to <see cref="SetLocalDescription(RtcLocalSessionDescriptionInit?)"/> and to the remote peer.</returns>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-createoffer"/>
    [IdlMember("createOffer", "https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-createoffer")]
    public Task<RtcSessionDescriptionInit> CreateOffer(RtcOfferOptions? options = null)
    {
        options ??= new RtcOfferOptions();
        return ChainOperation(() => InTask(() =>
        {
            if (IsClosed)
                throw DomException.InvalidState("Failed to execute 'createOffer' on 'RTCPeerConnection': The peer connection is closed.");

            if (SignalingState is not (RtcSignalingState.Stable or RtcSignalingState.HaveLocalOffer))
                throw DomException.InvalidState($"Failed to execute 'createOffer' on 'RTCPeerConnection': The signaling state is '{FormatSignalingState(SignalingState)}'.");

            ApplyLegacyOfferOptions(options);
            var sdp = CreateOfferSdp(options.IceRestart || _iceRestartRequested);
            _lastCreatedOffer = sdp;
            return new RtcSessionDescriptionInit { Type = RtcSdpType.Offer, Sdp = sdp };
        }));
    }

    /// <summary>Creates an offer, with the legacy callbacks (https://w3c.github.io/webrtc-pc/#legacy-interface-extensions).</summary>
    /// <param name="successCallback">The callback that receives the offer.</param>
    /// <param name="failureCallback">The callback that receives the error.</param>
    /// <param name="options">The options.</param>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-createoffer-legacy"/>
    [IdlMember("createOffer", "https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-createoffer-legacy")]
    public Task CreateOffer(RtcSessionDescriptionCallback successCallback, RtcPeerConnectionErrorCallback failureCallback, RtcOfferOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(successCallback);
        ArgumentNullException.ThrowIfNull(failureCallback);
        return InvokeLegacy(CreateOffer(options), successCallback, failureCallback);
    }

    /// <summary>Creates an answer to the remote offer (https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-createanswer).</summary>
    /// <param name="options">The options.</param>
    /// <returns>The answer.</returns>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-createanswer"/>
    [IdlMember("createAnswer", "https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-createanswer")]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Style", "IDE0060:Remove unused parameter", Justification = "RTCAnswerOptions has no member (https://w3c.github.io/webrtc-pc/#dictionary-rtcansweroptions-members)")]
    public Task<RtcSessionDescriptionInit> CreateAnswer(RtcAnswerOptions? options = null)
    {
        return ChainOperation(() => InTask(() =>
        {
            if (IsClosed)
                throw DomException.InvalidState("Failed to execute 'createAnswer' on 'RTCPeerConnection': The peer connection is closed.");

            if (SignalingState is not (RtcSignalingState.HaveRemoteOffer or RtcSignalingState.HaveLocalPranswer))
                throw DomException.InvalidState($"Failed to execute 'createAnswer' on 'RTCPeerConnection': The signaling state is '{FormatSignalingState(SignalingState)}'.");

            var sdp = CreateAnswerSdp();
            _lastCreatedAnswer = sdp;
            return new RtcSessionDescriptionInit { Type = RtcSdpType.Answer, Sdp = sdp };
        }));
    }

    /// <summary>Creates an answer, with the legacy callbacks (https://w3c.github.io/webrtc-pc/#legacy-interface-extensions).</summary>
    /// <param name="successCallback">The callback that receives the answer.</param>
    /// <param name="failureCallback">The callback that receives the error.</param>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-createanswer-legacy"/>
    [IdlMember("createAnswer", "https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-createanswer-legacy")]
    public Task CreateAnswer(RtcSessionDescriptionCallback successCallback, RtcPeerConnectionErrorCallback failureCallback)
    {
        ArgumentNullException.ThrowIfNull(successCallback);
        ArgumentNullException.ThrowIfNull(failureCallback);
        return InvokeLegacy(CreateAnswer(), successCallback, failureCallback);
    }

    private static Task InvokeLegacy(Task<RtcSessionDescriptionInit> task, RtcSessionDescriptionCallback successCallback, RtcPeerConnectionErrorCallback failureCallback)
    {
        _ = task.ContinueWith(completed =>
        {
            if (completed.IsCompletedSuccessfully)
            {
                successCallback(completed.Result);
            }
            else if (completed.Exception?.InnerException is DomException error)
            {
                failureCallback(error);
            }
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return Task.CompletedTask;
    }

    private static Task InvokeLegacy(Task task, Action successCallback, RtcPeerConnectionErrorCallback failureCallback)
    {
        _ = task.ContinueWith(completed =>
        {
            if (completed.IsCompletedSuccessfully)
            {
                successCallback();
            }
            else if (completed.Exception?.InnerException is DomException error)
            {
                failureCallback(error);
            }
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Applies a local description (https://w3c.github.io/webrtc-pc/#dom-peerconnection-setlocaldescription): without a
    /// description, an offer or an answer is created for the signaling state.
    /// </summary>
    /// <param name="description">The description returned by <see cref="CreateOffer(RtcOfferOptions?)"/> or <see cref="CreateAnswer(RtcAnswerOptions?)"/>, or a rollback.</param>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-peerconnection-setlocaldescription"/>
    [IdlMember("setLocalDescription", "https://w3c.github.io/webrtc-pc/#dom-peerconnection-setlocaldescription")]
    public Task SetLocalDescription(RtcLocalSessionDescriptionInit? description = null)
    {
        description ??= new RtcLocalSessionDescriptionInit();
        return ChainOperation(() => SetLocalDescriptionCore(description));
    }

    /// <summary>
    /// Whether a local description is the last created one. As in Chromium and WebKit, the scripts can add header extensions to
    /// it (<c>a=extmap</c> lines), as the ones that are not offered by default have no other way to be negotiated.
    /// </summary>
    private static bool IsCreatedDescription(string sdp, string created)
    {
        if (sdp == created)
            return true;

        var createdLines = created.Split("\r\n");
        return sdp.Split("\r\n")
            .Where(line => !line.StartsWith("a=extmap:", StringComparison.Ordinal) || createdLines.Contains(line, StringComparer.Ordinal))
            .SequenceEqual(createdLines, StringComparer.Ordinal);
    }

    /// <summary>The steps of <see cref="SetLocalDescription(RtcLocalSessionDescriptionInit?)"/> in the operations chain: the signaling state is the one of the previous operations.</summary>
    private Task SetLocalDescriptionCore(RtcLocalSessionDescriptionInit description)
    {
        var type = description.Type ?? (SignalingState is RtcSignalingState.Stable or RtcSignalingState.HaveLocalOffer or RtcSignalingState.HaveRemotePranswer ? RtcSdpType.Offer : RtcSdpType.Answer);
        var sdp = description.Sdp;
        if (type == RtcSdpType.Offer && sdp.Length > 0 && !IsCreatedDescription(sdp, _lastCreatedOffer))
            return Task.FromException(new DomException("Failed to execute 'setLocalDescription' on 'RTCPeerConnection': The SDP does not match the previously generated SDP for this type.", "InvalidModificationError"));

        // An answer in a wrong signaling state is an InvalidStateError, whatever its SDP
        if (type is RtcSdpType.Answer or RtcSdpType.Pranswer && sdp.Length > 0 && !IsCreatedDescription(sdp, _lastCreatedAnswer) && SignalingState is RtcSignalingState.HaveRemoteOffer or RtcSignalingState.HaveLocalPranswer)
            return Task.FromException(new DomException("Failed to execute 'setLocalDescription' on 'RTCPeerConnection': The SDP does not match the previously generated SDP for this type.", "InvalidModificationError"));

        return InTask(() =>
        {
            SetDescription(type, sdp, remote: false);
            return true;
        });
    }

    /// <summary>Applies a local description, with the legacy callbacks.</summary>
    /// <param name="description">The description.</param>
    /// <param name="successCallback">The callback called when the description is applied.</param>
    /// <param name="failureCallback">The callback that receives the error.</param>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-peerconnection-setlocaldescription-legacy"/>
    [IdlMember("setLocalDescription", "https://w3c.github.io/webrtc-pc/#dom-peerconnection-setlocaldescription-legacy")]
    public Task SetLocalDescription(RtcLocalSessionDescriptionInit description, Action successCallback, RtcPeerConnectionErrorCallback failureCallback)
    {
        ArgumentNullException.ThrowIfNull(successCallback);
        ArgumentNullException.ThrowIfNull(failureCallback);
        return InvokeLegacy(SetLocalDescription(description), successCallback, failureCallback);
    }

    /// <summary>Applies the description of the remote peer (https://w3c.github.io/webrtc-pc/#dom-peerconnection-setremotedescription).</summary>
    /// <param name="description">The offer or the answer of the remote peer, or a rollback.</param>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-peerconnection-setremotedescription"/>
    [IdlMember("setRemoteDescription", "https://w3c.github.io/webrtc-pc/#dom-peerconnection-setremotedescription")]
    public Task SetRemoteDescription(RtcSessionDescriptionInit description)
    {
        ArgumentNullException.ThrowIfNull(description);
        var type = description.Type;
        var sdp = description.Sdp;
        return ChainOperation(() => InTask(() =>
        {
            SetDescription(type, sdp, remote: true);
            return true;
        }));
    }

    /// <summary>Applies the description of the remote peer, with the legacy callbacks.</summary>
    /// <param name="description">The description.</param>
    /// <param name="successCallback">The callback called when the description is applied.</param>
    /// <param name="failureCallback">The callback that receives the error.</param>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-peerconnection-setremotedescription-legacy"/>
    [IdlMember("setRemoteDescription", "https://w3c.github.io/webrtc-pc/#dom-peerconnection-setremotedescription-legacy")]
    public Task SetRemoteDescription(RtcSessionDescriptionInit description, Action successCallback, RtcPeerConnectionErrorCallback failureCallback)
    {
        ArgumentNullException.ThrowIfNull(successCallback);
        ArgumentNullException.ThrowIfNull(failureCallback);
        return InvokeLegacy(SetRemoteDescription(description), successCallback, failureCallback);
    }

    /// <summary>Adds a candidate of the remote peer (https://w3c.github.io/webrtc-pc/#dom-peerconnection-addicecandidate).</summary>
    /// <param name="candidate">The candidate, or an empty candidate for the end of the candidates.</param>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-peerconnection-addicecandidate"/>
    [IdlMember("addIceCandidate", "https://w3c.github.io/webrtc-pc/#dom-peerconnection-addicecandidate")]
    public Task AddIceCandidate(RtcIceCandidateInit? candidate = null)
    {
        candidate ??= new RtcIceCandidateInit();
        if (candidate.Candidate.Length > 0 && candidate.SdpMid is null && candidate.SdpMLineIndex is null)
            return Task.FromException(new TypeErrorException("Failed to execute 'addIceCandidate' on 'RTCPeerConnection': The candidate has no sdpMid and no sdpMLineIndex."));

        return ChainOperation(() =>
        {
            if (RemoteDescriptionState is not { } remote)
                return Task.FromException(DomException.InvalidState("Failed to execute 'addIceCandidate' on 'RTCPeerConnection': The remote description is not set."));

            var candidates = remote.Candidates;
            int index;
            if (candidate.SdpMid is { } mid)
            {
                index = candidates.FindMedia(mid);
                if (index < 0)
                    return Task.FromException(new DomException("Failed to execute 'addIceCandidate' on 'RTCPeerConnection': The sdpMid does not match a media description.", "OperationError"));
            }
            else if (candidate.SdpMLineIndex is { } lineIndex)
            {
                if (lineIndex >= remote.Sdp.Media.Count)
                    return Task.FromException(new DomException("Failed to execute 'addIceCandidate' on 'RTCPeerConnection': The sdpMLineIndex is out of range.", "OperationError"));

                index = lineIndex;
            }
            else
            {
                index = -1;
            }

            if (candidate.UsernameFragment is { } ufrag && !candidates.HasUsernameFragment(ufrag))
                return Task.FromException(new DomException("Failed to execute 'addIceCandidate' on 'RTCPeerConnection': The usernameFragment does not match a remote ICE username fragment.", "OperationError"));

            IceCandidateAttribute? attribute = null;
            if (candidate.Candidate.Length > 0)
            {
                attribute = IceCandidateAttribute.Parse(candidate.Candidate);
                if (attribute is null)
                    return Task.FromException(new DomException("Failed to execute 'addIceCandidate' on 'RTCPeerConnection': The candidate is not valid.", "OperationError"));
            }

            return InTask(() =>
            {
                if (IsClosed)
                    return false;

                AddRemoteCandidate(remote, index, candidate, attribute);
                return true;
            });
        });
    }

    /// <summary>Adds a candidate of the remote peer, with the legacy callbacks.</summary>
    /// <param name="candidate">The candidate.</param>
    /// <param name="successCallback">The callback called when the candidate is added.</param>
    /// <param name="failureCallback">The callback that receives the error.</param>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-peerconnection-addicecandidate-legacy"/>
    [IdlMember("addIceCandidate", "https://w3c.github.io/webrtc-pc/#dom-peerconnection-addicecandidate-legacy")]
    public Task AddIceCandidate(RtcIceCandidateInit candidate, Action successCallback, RtcPeerConnectionErrorCallback failureCallback)
    {
        ArgumentNullException.ThrowIfNull(successCallback);
        ArgumentNullException.ThrowIfNull(failureCallback);
        return InvokeLegacy(AddIceCandidate(candidate), successCallback, failureCallback);
    }

    /// <summary>Requests an ICE restart (https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-restartice): the next offer has new ICE credentials.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-restartice"/>
    [IdlMember("restartIce", "https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-restartice")]
    public void RestartIce()
    {
        if (IsClosed)
            return;

        _iceRestartRequested = true;
        UpdateNegotiationNeededFlag();
    }

    /// <summary>Returns the senders of the transceivers that are not stopped.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-getsenders"/>
    [IdlMember("getSenders", "https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-getsenders")]
    public IReadOnlyList<RtcRtpSender> GetSenders() => [.. _transceivers.Where(transceiver => !transceiver.IsStopped).Select(transceiver => transceiver.Sender)];

    /// <summary>Returns the receivers of the transceivers that are not stopped.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-getreceivers"/>
    [IdlMember("getReceivers", "https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-getreceivers")]
    public IReadOnlyList<RtcRtpReceiver> GetReceivers() => [.. _transceivers.Where(transceiver => !transceiver.IsStopped).Select(transceiver => transceiver.Receiver)];

    /// <summary>Returns the transceivers.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-gettransceivers"/>
    [IdlMember("getTransceivers", "https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-gettransceivers")]
    public IReadOnlyList<RtcRtpTransceiver> GetTransceivers() => [.. _transceivers];

    /// <summary>
    /// Adds a track to send (https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-addtrack): an unused transceiver of the
    /// same kind is reused, else a transceiver is created.
    /// </summary>
    /// <param name="track">The track.</param>
    /// <param name="streams">The streams of the track, announced to the remote peer.</param>
    /// <returns>The sender of the track.</returns>
    /// <exception cref="DomException">An <c>InvalidStateError</c> when the connection is closed, an <c>InvalidAccessError</c> when the track is already sent.</exception>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-addtrack"/>
    [IdlMember("addTrack", "https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-addtrack")]
    public RtcRtpSender AddTrack(MediaStreamTrack track, params ReadOnlySpan<MediaStream> streams)
    {
        ArgumentNullException.ThrowIfNull(track);
        if (IsClosed)
            throw DomException.InvalidState("Failed to execute 'addTrack' on 'RTCPeerConnection': The peer connection is closed.");

        foreach (var transceiver in _transceivers)
        {
            if (!transceiver.IsStopped && ReferenceEquals(transceiver.Sender.Track, track))
                throw new DomException("Failed to execute 'addTrack' on 'RTCPeerConnection': A sender already exists for the track.", "InvalidAccessError");
        }

        var kind = track.Kind;
        var streamList = streams.ToArray();

        // A transceiver that was never used to send, of the same kind, is reused
        var reusable = _transceivers.Find(transceiver => !transceiver.Stopping && !transceiver.IsStopped && transceiver.Kind == kind && transceiver.Sender.Track is null && !transceiver.Sender.HasSent);
        if (reusable is not null)
        {
            reusable.Sender.Track = track;
            reusable.Sender.SetStreamIds(streamList.Select(stream => stream.Id));
            reusable.SetDirectionCore(reusable.DirectionCore switch
            {
                RtcRtpTransceiverDirection.RecvOnly => RtcRtpTransceiverDirection.SendRecv,
                RtcRtpTransceiverDirection.Inactive => RtcRtpTransceiverDirection.SendOnly,
                var direction => direction,
            });
            OnMediaFlowChanged();
            UpdateNegotiationNeededFlag();
            return reusable.Sender;
        }

        var created = new RtcRtpTransceiver(this, kind, track, RtcRtpTransceiverDirection.SendRecv, streamList, []) { CreatedByAddTrack = true };
        _transceivers.Add(created);
        UpdateNegotiationNeededFlag();
        return created.Sender;
    }

    /// <summary>Stops sending the track of a sender (https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-removetrack).</summary>
    /// <param name="sender">The sender returned by <see cref="AddTrack"/>.</param>
    /// <exception cref="DomException">An <c>InvalidStateError</c> when the connection is closed, an <c>InvalidAccessError</c> when the sender is not a sender of the connection.</exception>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-removetrack"/>
    [IdlMember("removeTrack", "https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-removetrack")]
    public void RemoveTrack(RtcRtpSender sender)
    {
        ArgumentNullException.ThrowIfNull(sender);
        if (IsClosed)
            throw DomException.InvalidState("Failed to execute 'removeTrack' on 'RTCPeerConnection': The peer connection is closed.");

        var transceiver = sender.Transceiver;
        if (!ReferenceEquals(transceiver.Connection, this))
            throw new DomException("Failed to execute 'removeTrack' on 'RTCPeerConnection': The sender was not created by this peer connection.", "InvalidAccessError");

        if (transceiver.Stopping || sender.Track is null)
            return;

        sender.Track = null;
        transceiver.SetDirectionCore(transceiver.DirectionCore switch
        {
            RtcRtpTransceiverDirection.SendRecv => RtcRtpTransceiverDirection.RecvOnly,
            RtcRtpTransceiverDirection.SendOnly => RtcRtpTransceiverDirection.Inactive,
            var direction => direction,
        });
        OnMediaFlowChanged();
        UpdateNegotiationNeededFlag();
    }

    /// <summary>Creates a transceiver (https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-addtransceiver).</summary>
    /// <param name="trackOrKind">The track to send, or the kind of the media (<c>audio</c> or <c>video</c>).</param>
    /// <param name="init">The direction, the streams and the encodings.</param>
    /// <returns>The transceiver.</returns>
    /// <exception cref="TypeErrorException">The kind is not <c>audio</c> or <c>video</c>, or an encoding is not valid.</exception>
    /// <exception cref="DomException">An <c>InvalidStateError</c> when the connection is closed.</exception>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-addtransceiver"/>
    [IdlMember("addTransceiver", "https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-addtransceiver")]
    public RtcRtpTransceiver AddTransceiver(MediaStreamTrackOrString trackOrKind, RtcRtpTransceiverInit? init = null)
    {
        init ??= new RtcRtpTransceiverInit();
        var track = trackOrKind.Track;
        var kind = track?.Kind ?? trackOrKind.Kind ?? "";
        if (kind is not ("audio" or "video"))
            throw new TypeErrorException($"Failed to execute 'addTransceiver' on 'RTCPeerConnection': The kind '{kind}' is not valid.");

        var encodings = ValidateSendEncodings(kind, init.SendEncodings);
        if (IsClosed)
            throw DomException.InvalidState("Failed to execute 'addTransceiver' on 'RTCPeerConnection': The peer connection is closed.");

        if (init.Direction == RtcRtpTransceiverDirection.Stopped)
            throw new TypeErrorException("Failed to execute 'addTransceiver' on 'RTCPeerConnection': The direction cannot be 'stopped'.");

        var transceiver = new RtcRtpTransceiver(this, kind, track, init.Direction, init.Streams, encodings);
        _transceivers.Add(transceiver);
        UpdateNegotiationNeededFlag();
        return transceiver;
    }

    private static List<RtcRtpEncodingParameters> ValidateSendEncodings(string kind, IReadOnlyList<RtcRtpEncodingParameters> encodings)
    {
        var rids = new HashSet<string>(StringComparer.Ordinal);
        if (kind == "audio")
        {
            // The members of the video encodings are removed before they are validated
            encodings = [.. encodings.Select(RtcRtpSender.ToAudioEncoding)];
        }

        foreach (var encoding in encodings)
        {
            if (encoding.Rid is { } rid)
            {
                if (rid.Length is 0 or > 16 || !rid.All(char.IsAsciiLetterOrDigit))
                    throw new TypeErrorException("Failed to execute 'addTransceiver' on 'RTCPeerConnection': The rid is not valid.");

                if (!rids.Add(rid))
                    throw new TypeErrorException("Failed to execute 'addTransceiver' on 'RTCPeerConnection': The rid is duplicated.");
            }
            else if (encodings.Count > 1)
            {
                throw new TypeErrorException("Failed to execute 'addTransceiver' on 'RTCPeerConnection': Each encoding of a simulcast must have a rid.");
            }

            if (encoding.ScaleResolutionDownBy is { } scale && scale < 1.0)
                throw new RangeErrorException("Failed to execute 'addTransceiver' on 'RTCPeerConnection': scaleResolutionDownBy must be at least 1.");

            if (encoding.MaxFramerate is < 0.0)
                throw new RangeErrorException("Failed to execute 'addTransceiver' on 'RTCPeerConnection': maxFramerate must not be negative.");

            if (encoding.Codec is { } codec && !(RtcCodecs.GetCapabilities(kind)?.Codecs.Any(c => RtcCodecs.Matches(c, codec)) ?? false))
                throw new DomException("Failed to execute 'addTransceiver' on 'RTCPeerConnection': The codec is not supported.", "OperationError");
        }

        var result = encodings.ToList();
        if (kind == "audio" && result.Count > 1)
        {
            result.RemoveRange(1, result.Count - 1);
        }

        for (var index = 0; index < result.Count; index++)
        {
            var encoding = result[index];
            if (kind == "video" && encoding.ScaleResolutionDownBy is null)
            {
                // The default scale of the simulcast layers: 1 for the last one, ×2 for each one before
                result[index] = new RtcRtpEncodingParameters
                {
                    Rid = encoding.Rid,
                    Active = encoding.Active,
                    Codec = encoding.Codec,
                    MaxBitrate = encoding.MaxBitrate,
                    MaxFramerate = encoding.MaxFramerate,
                    ScaleResolutionDownBy = Math.Pow(2, result.Count - 1 - index),
                    Priority = encoding.Priority,
                    NetworkPriority = encoding.NetworkPriority,
                };
            }
        }

        return result;
    }

    /// <summary>Creates a data channel (https://w3c.github.io/webrtc-pc/#dom-peerconnection-createdatachannel).</summary>
    /// <param name="label">The label of the channel.</param>
    /// <param name="dataChannelDict">The options: reliability, subprotocol, negotiated identifier.</param>
    /// <returns>The channel, in the <c>connecting</c> state.</returns>
    /// <exception cref="DomException">An <c>InvalidStateError</c> when the connection is closed, an <c>OperationError</c> when the identifier is used.</exception>
    /// <exception cref="TypeErrorException">The label or the protocol is too long, or the options are not valid.</exception>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-peerconnection-createdatachannel"/>
    [IdlMember("createDataChannel", "https://w3c.github.io/webrtc-pc/#dom-peerconnection-createdatachannel")]
    public RtcDataChannel CreateDataChannel(string label, RtcDataChannelInit? dataChannelDict = null)
    {
        ArgumentNullException.ThrowIfNull(label);
        dataChannelDict ??= new RtcDataChannelInit();
        if (IsClosed)
            throw DomException.InvalidState("Failed to execute 'createDataChannel' on 'RTCPeerConnection': The peer connection is closed.");

        if (Encoding.UTF8.GetByteCount(label) > 65535)
            throw new TypeErrorException("Failed to execute 'createDataChannel' on 'RTCPeerConnection': The label is too long.");

        if (Encoding.UTF8.GetByteCount(dataChannelDict.Protocol) > 65535)
            throw new TypeErrorException("Failed to execute 'createDataChannel' on 'RTCPeerConnection': The protocol is too long.");

        if (dataChannelDict.Negotiated && dataChannelDict.Id is null)
            throw new TypeErrorException("Failed to execute 'createDataChannel' on 'RTCPeerConnection': A negotiated channel requires an id.");

        if (dataChannelDict.MaxPacketLifeTime is not null && dataChannelDict.MaxRetransmits is not null)
            throw new TypeErrorException("Failed to execute 'createDataChannel' on 'RTCPeerConnection': maxPacketLifeTime and maxRetransmits cannot be both set.");

        var init = dataChannelDict;
        if (!init.Negotiated && init.Id is not null)
        {
            // The id of a channel that is not negotiated is chosen by the user agent
            init = new RtcDataChannelInit
            {
                Ordered = init.Ordered,
                MaxPacketLifeTime = init.MaxPacketLifeTime,
                MaxRetransmits = init.MaxRetransmits,
                Protocol = init.Protocol,
                Negotiated = false,
                Priority = init.Priority,
            };
        }

        if (init.Id is { } id)
        {
            if (id == 65535)
                throw new TypeErrorException("Failed to execute 'createDataChannel' on 'RTCPeerConnection': The id is out of range.");

            if (DataChannels.IsIdUsed(id))
                throw new DomException("Failed to execute 'createDataChannel' on 'RTCPeerConnection': The id is already used.", "OperationError");
        }

        var channel = new RtcDataChannel(this, label, init, RtcDataChannelState.Connecting);
        if (channel.Id is null && (Sctp?.Transport ?? Transport)?.IsClient is { } isClient)
        {
            channel.Id = DataChannels.FindFreeId(isClient) ?? throw new DomException("Failed to execute 'createDataChannel' on 'RTCPeerConnection': No identifier is available.", "OperationError");
        }

        var first = DataChannels.Count == 0 && _dataMid is null;
        DataChannels.Add(channel);
        if (Sctp is { State: RtcSctpTransportState.Connected })
        {
            Network.OpenDataChannel(channel);
        }

        if (first)
        {
            UpdateNegotiationNeededFlag();
        }

        return channel;
    }

    /// <summary>The data channels that are not closed.</summary>
    internal RtcDataChannelCollection DataChannels { get; } = new();

    internal void AddRemoteDataChannel(RtcDataChannel channel)
    {
        DataChannels.Add(channel);
        OpenedDataChannelCount++;
    }

    /// <summary>Closes the connection (https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-close): no event is fired.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-close"/>
    [IdlMember("close", "https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-close")]
    public void Close()
    {
        if (IsClosed)
            return;

        _isClosed = true;
        lock (OpenConnections)
        {
            if (OpenConnections.TryGetValue(_global, out var connections))
            {
                connections.Remove(this);
            }
        }

        SignalingState = RtcSignalingState.Closed;
        foreach (var transceiver in _transceivers)
        {
            transceiver.StopTransceiver(disappear: true);
        }

        foreach (var feed in MediaFeeds.ToArray())
        {
            feed.StopSending();
        }

        foreach (var channel in DataChannels.ToArray())
        {
            channel.OnConnectionClosed();
        }

        DataChannels.Clear();
        Sctp?.SetState(RtcSctpTransportState.Closed, fireEvent: false);
        foreach (var transport in _transports)
        {
            transport.SetState(RtcDtlsTransportState.Closed, fireEvent: false);
            transport.IceTransport.SetState(RtcIceTransportState.Closed, fireEvent: false);
        }

        IceConnectionState = RtcIceConnectionState.Closed;
        ConnectionState = RtcPeerConnectionState.Closed;
        Network.OnClosed();
    }

    internal static string FormatSignalingState(RtcSignalingState state) => state switch
    {
        RtcSignalingState.Stable => "stable",
        RtcSignalingState.HaveLocalOffer => "have-local-offer",
        RtcSignalingState.HaveRemoteOffer => "have-remote-offer",
        RtcSignalingState.HaveLocalPranswer => "have-local-pranswer",
        RtcSignalingState.HaveRemotePranswer => "have-remote-pranswer",
        _ => "closed",
    };

    private void SetSignalingState(RtcSignalingState state)
    {
        if (SignalingState == state)
            return;

        SignalingState = state;
        FireEvent(new Event("signalingstatechange"));
    }

    /// <summary>https://w3c.github.io/webrtc-pc/#dfn-update-the-ice-gathering-state</summary>
    internal void UpdateIceGatheringState()
    {
        if (IsClosed)
            return;

        var state = RtcIceGatheringState.New;
        if (_transports.Exists(transport => transport.IceTransport.GatheringState == RtcIceGathererState.Gathering))
        {
            state = RtcIceGatheringState.Gathering;
        }
        else if (_transports.Count > 0 && _transports.TrueForAll(transport => transport.IceTransport.GatheringState == RtcIceGathererState.Complete))
        {
            state = RtcIceGatheringState.Complete;
        }

        if (state == IceGatheringState)
            return;

        IceGatheringState = state;
        FireEvent(new Event("icegatheringstatechange"));
        if (state == RtcIceGatheringState.Complete)
        {
            FireEvent(new RtcPeerConnectionIceEvent("icecandidate", new RtcPeerConnectionIceEventInit { Candidate = null }));
        }
    }

    /// <summary>https://w3c.github.io/webrtc-pc/#dfn-update-the-ice-connection-state and https://w3c.github.io/webrtc-pc/#dfn-update-the-connection-state</summary>
    internal void UpdateConnectionStates()
    {
        if (IsClosed)
            return;

        UpdateIceConnectionState();
        if (_iceConnectionStateChanged)
        {
            _iceConnectionStateChanged = false;
            FireEvent(new Event("iceconnectionstatechange"));

            // A listener can close the connection
            if (IsClosed)
                return;
        }

        var state = RtcPeerConnectionState.Connecting;
        if (_transports.Exists(transport => transport.State == RtcDtlsTransportState.Failed || transport.IceTransport.State == RtcIceTransportState.Failed))
        {
            state = RtcPeerConnectionState.Failed;
        }
        else if (_transports.Exists(transport => transport.IceTransport.State == RtcIceTransportState.Disconnected))
        {
            state = RtcPeerConnectionState.Disconnected;
        }
        else if (_transports.TrueForAll(transport => transport.State is RtcDtlsTransportState.New or RtcDtlsTransportState.Closed && transport.IceTransport.State is RtcIceTransportState.New or RtcIceTransportState.Closed))
        {
            state = RtcPeerConnectionState.New;
        }
        else if (_transports.TrueForAll(transport => transport.State is RtcDtlsTransportState.Connected or RtcDtlsTransportState.Closed && transport.IceTransport.State is RtcIceTransportState.Connected or RtcIceTransportState.Completed))
        {
            state = RtcPeerConnectionState.Connected;
        }

        if (state != ConnectionState)
        {
            ConnectionState = state;
            FireEvent(new Event("connectionstatechange"));
        }
    }

    /// <summary>
    /// Computes the ICE connection state from the state of the transport, which is already the new one when the
    /// <c>statechange</c> event of the transport is fired. <see cref="UpdateConnectionStates"/> fires the event of the connection.
    /// </summary>
    internal void UpdateIceConnectionState()
    {
        if (IsClosed)
            return;

        bool AnyTransport(RtcIceTransportState state) => _transports.Exists(transport => transport.IceTransport.State == state);
        bool AllTransports(params RtcIceTransportState[] states) => _transports.TrueForAll(transport => states.Contains(transport.IceTransport.State));

        var iceState = RtcIceConnectionState.Checking;
        if (AnyTransport(RtcIceTransportState.Failed))
        {
            iceState = RtcIceConnectionState.Failed;
        }
        else if (AnyTransport(RtcIceTransportState.Disconnected))
        {
            iceState = RtcIceConnectionState.Disconnected;
        }
        else if (AllTransports(RtcIceTransportState.New, RtcIceTransportState.Closed))
        {
            iceState = RtcIceConnectionState.New;
        }
        else if (AllTransports(RtcIceTransportState.Completed, RtcIceTransportState.Closed))
        {
            iceState = RtcIceConnectionState.Completed;
        }
        else if (AllTransports(RtcIceTransportState.Connected, RtcIceTransportState.Completed, RtcIceTransportState.Closed))
        {
            iceState = RtcIceConnectionState.Connected;
        }

        if (iceState != IceConnectionState)
        {
            IceConnectionState = iceState;
            _iceConnectionStateChanged = true;
        }
    }
}
