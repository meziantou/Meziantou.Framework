using System.Globalization;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>
/// An ICE candidate (https://w3c.github.io/webrtc-pc/#rtcicecandidate-interface): the <c>candidate-attribute</c> of the
/// candidate (https://www.rfc-editor.org/rfc/rfc8839#section-5.1) and the media description it belongs to. The fields of the
/// candidate are null when the attribute cannot be parsed: the constructor does not validate it.
/// </summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicecandidate"/>
[IdlInterface("RTCIceCandidate", "https://w3c.github.io/webrtc-pc/#dom-rtcicecandidate")]
public sealed class RtcIceCandidate
{
    /// <summary>Creates a candidate.</summary>
    /// <param name="candidateInitDict">The candidate, and its media description (<c>sdpMid</c> or <c>sdpMLineIndex</c>).</param>
    /// <exception cref="TypeErrorException">Both <c>sdpMid</c> and <c>sdpMLineIndex</c> are null.</exception>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicecandidate-constructor"/>
    [IdlMember("constructor", "https://w3c.github.io/webrtc-pc/#dom-rtcicecandidate-constructor")]
    public RtcIceCandidate(RtcLocalIceCandidateInit? candidateInitDict = null)
    {
        candidateInitDict ??= new RtcLocalIceCandidateInit();
        if (candidateInitDict.SdpMid is null && candidateInitDict.SdpMLineIndex is null)
            throw new TypeErrorException("Failed to construct 'RTCIceCandidate': sdpMid and sdpMLineIndex are both null.");

        Candidate = candidateInitDict.Candidate;
        SdpMid = candidateInitDict.SdpMid;
        SdpMLineIndex = candidateInitDict.SdpMLineIndex;
        UsernameFragment = candidateInitDict.UsernameFragment;
        RelayProtocol = candidateInitDict.RelayProtocol;
        Url = candidateInitDict.Url;
        if (IceCandidateAttribute.Parse(Candidate) is { } parsed)
        {
            Foundation = parsed.Foundation;
            Component = parsed.Component;
            Priority = parsed.Priority;
            Address = parsed.Address;
            Protocol = parsed.Protocol;
            Port = parsed.Port;
            Type = parsed.Type;
            TcpType = parsed.TcpType;
            RelatedAddress = parsed.RelatedAddress;
            RelatedPort = parsed.RelatedPort;
        }
    }

    /// <summary>Gets the <c>candidate-attribute</c> of the candidate, or an empty string for an end-of-candidates indication.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicecandidate-candidate"/>
    [IdlMember("candidate", "https://w3c.github.io/webrtc-pc/#dom-rtcicecandidate-candidate")]
    public string Candidate { get; }

    /// <summary>Gets the media stream identification tag of the media description of the candidate.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicecandidate-sdpmid"/>
    [IdlMember("sdpMid", "https://w3c.github.io/webrtc-pc/#dom-rtcicecandidate-sdpmid")]
    public string? SdpMid { get; }

    /// <summary>Gets the index of the media description of the candidate.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicecandidate-sdpmlineindex"/>
    [IdlMember("sdpMLineIndex", "https://w3c.github.io/webrtc-pc/#dom-rtcicecandidate-sdpmlineindex")]
    public ushort? SdpMLineIndex { get; }

    /// <summary>Gets the foundation of the candidate.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicecandidate-foundation"/>
    [IdlMember("foundation", "https://w3c.github.io/webrtc-pc/#dom-rtcicecandidate-foundation")]
    public string? Foundation { get; }

    /// <summary>Gets the component of the candidate.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicecandidate-component"/>
    [IdlMember("component", "https://w3c.github.io/webrtc-pc/#dom-rtcicecandidate-component")]
    public RtcIceComponent? Component { get; }

    /// <summary>Gets the priority of the candidate.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicecandidate-priority"/>
    [IdlMember("priority", "https://w3c.github.io/webrtc-pc/#dom-rtcicecandidate-priority")]
    public uint? Priority { get; }

    /// <summary>Gets the address of the candidate.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicecandidate-address"/>
    [IdlMember("address", "https://w3c.github.io/webrtc-pc/#dom-rtcicecandidate-address")]
    public string? Address { get; }

    /// <summary>Gets the protocol of the candidate.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicecandidate-protocol"/>
    [IdlMember("protocol", "https://w3c.github.io/webrtc-pc/#dom-rtcicecandidate-protocol")]
    public RtcIceProtocol? Protocol { get; }

    /// <summary>Gets the port of the candidate.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicecandidate-port"/>
    [IdlMember("port", "https://w3c.github.io/webrtc-pc/#dom-rtcicecandidate-port")]
    public ushort? Port { get; }

    /// <summary>Gets the type of the candidate.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicecandidate-type"/>
    [IdlMember("type", "https://w3c.github.io/webrtc-pc/#dom-rtcicecandidate-type")]
    public RtcIceCandidateType? Type { get; }

    /// <summary>Gets the type of a TCP candidate.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicecandidate-tcptype"/>
    [IdlMember("tcpType", "https://w3c.github.io/webrtc-pc/#dom-rtcicecandidate-tcptype")]
    public RtcIceTcpCandidateType? TcpType { get; }

    /// <summary>Gets the related address of a reflexive or relay candidate.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicecandidate-relatedaddress"/>
    [IdlMember("relatedAddress", "https://w3c.github.io/webrtc-pc/#dom-rtcicecandidate-relatedaddress")]
    public string? RelatedAddress { get; }

    /// <summary>Gets the related port of a reflexive or relay candidate.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicecandidate-relatedport"/>
    [IdlMember("relatedPort", "https://w3c.github.io/webrtc-pc/#dom-rtcicecandidate-relatedport")]
    public ushort? RelatedPort { get; }

    /// <summary>Gets the ICE username fragment of the candidate.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicecandidate-usernamefragment"/>
    [IdlMember("usernameFragment", "https://w3c.github.io/webrtc-pc/#dom-rtcicecandidate-usernamefragment")]
    public string? UsernameFragment { get; }

    /// <summary>Gets the protocol between the client and the TURN server of a local relay candidate.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicecandidate-relayprotocol"/>
    [IdlMember("relayProtocol", "https://w3c.github.io/webrtc-pc/#dom-rtcicecandidate-relayprotocol")]
    public RtcIceServerTransportProtocol? RelayProtocol { get; }

    /// <summary>Gets the URL of the server a local candidate was obtained from.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicecandidate-url"/>
    [IdlMember("url", "https://w3c.github.io/webrtc-pc/#dom-rtcicecandidate-url")]
    public string? Url { get; }

    /// <summary>Returns the fields of the candidate that are signaled to the remote peer.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicecandidate-tojson"/>
    [IdlMember("toJSON", "https://w3c.github.io/webrtc-pc/#dom-rtcicecandidate-tojson")]
    public RtcIceCandidateInit ToJson() => new()
    {
        Candidate = Candidate,
        SdpMid = SdpMid,
        SdpMLineIndex = SdpMLineIndex,
        UsernameFragment = UsernameFragment,
    };
}

/// <summary>
/// A parsed <c>candidate-attribute</c> (https://www.rfc-editor.org/rfc/rfc8839#section-5.1):
/// <c>candidate:&lt;foundation&gt; &lt;component-id&gt; &lt;transport&gt; &lt;priority&gt; &lt;address&gt; &lt;port&gt; typ &lt;type&gt; [raddr &lt;address&gt; rport &lt;port&gt;] *(&lt;name&gt; &lt;value&gt;)</c>.
/// </summary>
internal sealed record IceCandidateAttribute(
    string Foundation,
    RtcIceComponent? Component,
    int ComponentId,
    uint Priority,
    string Address,
    RtcIceProtocol? Protocol,
    string Transport,
    ushort Port,
    RtcIceCandidateType? Type,
    RtcIceTcpCandidateType? TcpType,
    string? RelatedAddress,
    ushort? RelatedPort,
    string? UsernameFragment)
{
    /// <summary>Parses a candidate attribute, with its <c>candidate:</c> prefix. Returns null when it is not valid.</summary>
    public static IceCandidateAttribute? Parse(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        const string Prefix = "candidate:";
        if (!value.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
            return null;

        var parts = value[Prefix.Length..].Split(' ');
        if (parts.Length < 8 || parts.Any(part => part.Length == 0))
            return null;

        // foundation = 1*32ice-char, ice-char = ALPHA / DIGIT / "+" / "/"
        var foundation = parts[0];
        if (foundation.Length > 32 || !foundation.All(c => char.IsAsciiLetterOrDigit(c) || c is '+' or '/'))
            return null;

        // component-id = 1*3DIGIT (1 to 256)
        if (!TryParseDigits(parts[1], 3, out var componentId) || componentId is < 1 or > 256)
            return null;

        // transport = "UDP" / transport-extension
        var transport = parts[2];
        if (!transport.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '!' or '%' or '*' or '_' or '+' or '`' or '\'' or '~'))
            return null;

        RtcIceProtocol? protocol = transport.ToLowerInvariant() switch
        {
            "udp" => RtcIceProtocol.Udp,
            "tcp" => RtcIceProtocol.Tcp,
            _ => null,
        };

        // priority = 1*10DIGIT (1 to 2^31 - 1)
        if (!TryParseDigits(parts[3], 10, out var priority) || priority is < 1 or > int.MaxValue)
            return null;

        var address = parts[4];
        if (!TryParsePort(parts[5], out var port))
            return null;

        if (!string.Equals(parts[6], "typ", StringComparison.Ordinal))
            return null;

        var typeName = parts[7];
        RtcIceCandidateType? type = typeName.ToLowerInvariant() switch
        {
            "host" => RtcIceCandidateType.Host,
            "srflx" => RtcIceCandidateType.Srflx,
            "prflx" => RtcIceCandidateType.Prflx,
            "relay" => RtcIceCandidateType.Relay,
            _ => null,
        };

        if (type is null && !typeName.All(char.IsAsciiLetterOrDigit))
            return null;

        string? relatedAddress = null;
        ushort? relatedPort = null;
        RtcIceTcpCandidateType? tcpType = null;
        string? usernameFragment = null;
        var index = 8;
        if (index + 1 < parts.Length && parts[index] == "raddr")
        {
            relatedAddress = parts[index + 1];
            index += 2;
            if (index + 1 >= parts.Length || parts[index] != "rport" || !TryParsePort(parts[index + 1], out var rport))
                return null;

            relatedPort = rport;
            index += 2;
        }

        // The reflexive and relay candidates have a related address and port (https://www.rfc-editor.org/rfc/rfc8839#section-5.1)
        if (type is RtcIceCandidateType.Srflx or RtcIceCandidateType.Prflx or RtcIceCandidateType.Relay && relatedAddress is null)
            return null;

        // The extensions are pairs of tokens: tcptype (https://www.rfc-editor.org/rfc/rfc6544#section-4.5) and the others,
        // which are ignored
        if ((parts.Length - index) % 2 != 0)
            return null;

        for (; index < parts.Length; index += 2)
        {
            var name = parts[index];
            var extensionValue = parts[index + 1];
            if (name.Equals("tcptype", StringComparison.OrdinalIgnoreCase))
            {
                tcpType = extensionValue.ToLowerInvariant() switch
                {
                    "active" => RtcIceTcpCandidateType.Active,
                    "passive" => RtcIceTcpCandidateType.Passive,
                    "so" => RtcIceTcpCandidateType.So,
                    _ => null,
                };
            }
            else if (name == "ufrag")
            {
                usernameFragment = extensionValue;
            }
        }

        var component = componentId switch
        {
            1 => RtcIceComponent.Rtp,
            2 => RtcIceComponent.Rtcp,
            _ => (RtcIceComponent?)null,
        };

        return new IceCandidateAttribute(foundation, component, (int)componentId, (uint)priority, address, protocol, transport, port, type, tcpType, relatedAddress, relatedPort, usernameFragment);
    }

    private static bool TryParseDigits(string value, int maxLength, out long result)
    {
        result = 0;
        if (value.Length == 0 || value.Length > maxLength || !value.All(char.IsAsciiDigit))
            return false;

        result = long.Parse(value, NumberStyles.None, CultureInfo.InvariantCulture);
        return true;
    }

    private static bool TryParsePort(string value, out ushort port)
    {
        port = 0;
        if (!TryParseDigits(value, 5, out var result) || result > ushort.MaxValue)
            return false;

        port = (ushort)result;
        return true;
    }
}
