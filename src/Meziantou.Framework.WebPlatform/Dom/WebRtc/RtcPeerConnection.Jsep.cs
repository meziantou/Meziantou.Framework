using System.Globalization;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>A description applied to a connection: its SDP, parsed, and the <see cref="RtcSessionDescription"/> the attributes return.</summary>
internal sealed class AppliedDescription(RtcSdpType type, SdpDescription sdp, string text)
{
    private string? _text = text;
    private RtcSessionDescription? _object;

    public RtcSdpType Type => type;

    public SdpDescription Sdp => sdp;

    public string Text => _text ??= sdp.ToString();

    /// <summary>The object of the description attributes: the same object until the SDP changes (a candidate is added).</summary>
    public RtcSessionDescription Object => _object ??= new RtcSessionDescription(type, Text);

    /// <summary>The index of the candidates of the description, created when a candidate is added.</summary>
    public SdpCandidateIndex Candidates => field ??= new SdpCandidateIndex(sdp);

    public void Invalidate()
    {
        _text = null;
        _object = null;
    }
}

/// <summary>
/// The candidates of an applied description, and the attributes that identify its media descriptions: adding a candidate
/// (<c>addIceCandidate()</c>) does not read the lines of the description, which has a line for each previous candidate.
/// </summary>
internal sealed class SdpCandidateIndex
{
    private readonly SdpDescription _description;
    private readonly Dictionary<string, int> _mediaByMid = new(StringComparer.Ordinal);
    private readonly HashSet<string> _allUsernameFragments = new(StringComparer.Ordinal);
    private readonly string?[] _mids;
    private readonly string?[] _usernameFragments;
    private readonly HashSet<string>?[] _candidates;
    private readonly bool[] _hasEndOfCandidates;

    public SdpCandidateIndex(SdpDescription description)
    {
        _description = description;
        _mids = new string?[description.Media.Count];
        _usernameFragments = new string?[description.Media.Count];
        _candidates = new HashSet<string>?[description.Media.Count];
        _hasEndOfCandidates = new bool[description.Media.Count];
        var sessionUsernameFragment = description.GetSessionAttribute("ice-ufrag");
        for (var i = 0; i < description.Media.Count; i++)
        {
            var section = description.Media[i];
            if (RtcPeerConnection.GetMid(section) is { } mid)
            {
                _mids[i] = mid;
                _mediaByMid.TryAdd(mid, i);
            }

            _hasEndOfCandidates[i] = section.HasAttribute("end-of-candidates");
            _usernameFragments[i] = section.GetAttribute("ice-ufrag") ?? sessionUsernameFragment;
            if (_usernameFragments[i] is { } usernameFragment)
            {
                _allUsernameFragments.Add(usernameFragment);
            }
        }
    }

    /// <summary>The index of the first media description with a mid, or -1.</summary>
    public int FindMedia(string mid) => _mediaByMid.TryGetValue(mid, out var index) ? index : -1;

    /// <summary>The mid of a media description, or null.</summary>
    public string? GetMid(int media) => _mids[media];

    /// <summary>Whether a media description has an ICE username fragment.</summary>
    public bool HasUsernameFragment(string usernameFragment) => _allUsernameFragments.Contains(usernameFragment);

    /// <summary>The ICE username fragment of a media description.</summary>
    public string? GetUsernameFragment(int media) => _usernameFragments[media];

    /// <summary>Adds a candidate to a media description. Returns false when it already has the candidate.</summary>
    public bool Add(int media, string candidate)
    {
        var section = _description.Media[media];
        var candidates = _candidates[media] ??= new HashSet<string>(section.GetAttributes("candidate").Select(value => "candidate:" + value), StringComparer.Ordinal);
        if (!candidates.Add(candidate))
            return false;

        section.Lines.Add(new SdpLine('a', candidate));
        return true;
    }

    /// <summary>Marks the end of the candidates of a media description.</summary>
    public void End(int media)
    {
        if (!_hasEndOfCandidates[media])
        {
            _hasEndOfCandidates[media] = true;
            _description.Media[media].AddAttribute("end-of-candidates");
        }
    }
}

public sealed partial class RtcPeerConnection
{
    private AppliedDescription? _currentLocal;
    private AppliedDescription? _pendingLocal;
    private AppliedDescription? _currentRemote;
    private AppliedDescription? _pendingRemote;
    private string _lastCreatedOffer = "";
    private string _lastCreatedAnswer = "";
    private bool _iceRestartRequested;
    private ulong _sdpVersion = 1;
    private string? _dataMid;
    private string? _proposedDataMid;

    /// <summary>The transports of the media descriptions: the ones that are bundled share their transport.</summary>
    private readonly List<RtcDtlsTransport> _transports = [];
    private readonly Dictionary<string, RtcDtlsTransport> _transportsByMid = new(StringComparer.Ordinal);

    /// <summary>The media descriptions whose transport is visible: https://w3c.github.io/webrtc-pc/#set-the-session-description does not update the transports for a remote offer.</summary>
    private readonly HashSet<string> _midsWithVisibleTransport = new(StringComparer.Ordinal);

    /// <summary>The ICE credentials of the created descriptions, by the identifier of their transport.</summary>
    private readonly Dictionary<string, (string UsernameFragment, string Password)> _credentials = new(StringComparer.Ordinal);

    /// <summary>The transport of the negotiated BUNDLE group: the new media descriptions use it.</summary>
    private RtcDtlsTransport? _bundleTransport;
    private RollbackState? _rollback;
    private RtcNetwork? _network;
    private readonly Dictionary<string, MediaStream> _remoteStreams = new(StringComparer.Ordinal);

    internal RtcNetwork Network => _network ??= new RtcNetwork(this);

    internal AppliedDescription? RemoteDescriptionState => _pendingRemote ?? _currentRemote;

    internal AppliedDescription? LocalDescriptionState => _pendingLocal ?? _currentLocal;

    /// <summary>The first transport, or null before the first description.</summary>
    internal RtcDtlsTransport? Transport => _transports.Count > 0 ? _transports[0] : null;

    internal IReadOnlyList<RtcDtlsTransport> Transports => _transports;

    internal IReadOnlyList<RtcRtpTransceiver> Transceivers => _transceivers;

    /// <summary>The transport of a transceiver, when the scripts can see it.</summary>
    internal RtcDtlsTransport? GetTransport(RtcRtpTransceiver transceiver) => transceiver.Mid is { } mid && _midsWithVisibleTransport.Contains(mid) ? _transportsByMid.GetValueOrDefault(mid) : null;

    /// <summary>The transport that a transceiver uses.</summary>
    internal RtcDtlsTransport? GetNetworkTransport(RtcRtpTransceiver transceiver) => transceiver.Mid is { } mid ? _transportsByMid.GetValueOrDefault(mid) : null;

    /// <summary>Whether the data channels are negotiated: the descriptions of both peers have their media description.</summary>
    internal bool IsDataNegotiated
    {
        get
        {
            static bool HasData(AppliedDescription? description) => description is not null && description.Sdp.Media.Exists(section => section.Media == "application" && section.Port != 0);
            return (HasData(_currentLocal) && HasData(_currentRemote))
                || (SignalingState is RtcSignalingState.HaveLocalPranswer or RtcSignalingState.HaveRemotePranswer && HasData(_pendingLocal) && HasData(_pendingRemote));
        }
    }

    private sealed record TransceiverSnapshot(string? Mid, RtcRtpTransceiverDirection? FiredDirection, MediaStream[] RemoteStreams, RtcRtpTransceiverDirection Direction);

    private sealed record RollbackState(Dictionary<RtcRtpTransceiver, TransceiverSnapshot> Transceivers, string? DataMid, RtcSctpTransport? Sctp, RtcDtlsTransport[] Transports, Dictionary<string, RtcDtlsTransport> TransportsByMid, string[] MidsWithVisibleTransport, bool IceRestartRequested);

    internal static string? GetMid(SdpMediaSection section) => section.GetAttribute("mid");

    internal static string? GetIceAttribute(SdpDescription description, SdpMediaSection section, string name) => section.GetAttribute(name) ?? description.GetSessionAttribute(name);

    internal static RtcRtpTransceiverDirection GetDirection(SdpMediaSection section)
    {
        foreach (var line in section.Lines)
        {
            switch (line.AttributeName)
            {
                case "sendrecv":
                    return RtcRtpTransceiverDirection.SendRecv;
                case "sendonly":
                    return RtcRtpTransceiverDirection.SendOnly;
                case "recvonly":
                    return RtcRtpTransceiverDirection.RecvOnly;
                case "inactive":
                    return RtcRtpTransceiverDirection.Inactive;
            }
        }

        return RtcRtpTransceiverDirection.SendRecv;
    }

    internal static bool Sends(RtcRtpTransceiverDirection? direction) => direction is RtcRtpTransceiverDirection.SendRecv or RtcRtpTransceiverDirection.SendOnly;

    internal static bool Receives(RtcRtpTransceiverDirection? direction) => direction is RtcRtpTransceiverDirection.SendRecv or RtcRtpTransceiverDirection.RecvOnly;

    internal static RtcRtpTransceiverDirection MakeDirection(bool send, bool receive) => (send, receive) switch
    {
        (true, true) => RtcRtpTransceiverDirection.SendRecv,
        (true, false) => RtcRtpTransceiverDirection.SendOnly,
        (false, true) => RtcRtpTransceiverDirection.RecvOnly,
        _ => RtcRtpTransceiverDirection.Inactive,
    };

    internal static RtcRtpTransceiverDirection Reverse(RtcRtpTransceiverDirection direction) => MakeDirection(Receives(direction), Sends(direction));

    private static RtcRtpTransceiverDirection Intersect(RtcRtpTransceiverDirection a, RtcRtpTransceiverDirection b) => MakeDirection(Sends(a) && Sends(b), Receives(a) && Receives(b));

    private static string FormatDirection(RtcRtpTransceiverDirection direction) => direction switch
    {
        RtcRtpTransceiverDirection.SendRecv => "sendrecv",
        RtcRtpTransceiverDirection.SendOnly => "sendonly",
        RtcRtpTransceiverDirection.RecvOnly => "recvonly",
        _ => "inactive",
    };

    private static string FormatSdpType(RtcSdpType type) => type switch
    {
        RtcSdpType.Offer => "offer",
        RtcSdpType.Answer => "answer",
        RtcSdpType.Pranswer => "pranswer",
        _ => "rollback",
    };

    /// <summary>The legacy options <c>offerToReceiveAudio</c> and <c>offerToReceiveVideo</c> (https://w3c.github.io/webrtc-pc/#legacy-configuration-extensions).</summary>
    private void ApplyLegacyOfferOptions(RtcOfferOptions options)
    {
        foreach (var (kind, value) in new[] { ("audio", options.OfferToReceiveAudio), ("video", options.OfferToReceiveVideo) })
        {
            if (value is false)
            {
                foreach (var transceiver in _transceivers)
                {
                    if (transceiver.Kind == kind && !transceiver.Stopping && !transceiver.IsStopped)
                    {
                        transceiver.SetDirectionCore(transceiver.DirectionCore switch
                        {
                            RtcRtpTransceiverDirection.SendRecv => RtcRtpTransceiverDirection.SendOnly,
                            RtcRtpTransceiverDirection.RecvOnly => RtcRtpTransceiverDirection.Inactive,
                            var direction => direction,
                        });
                    }
                }
            }
            else if (value is true && !_transceivers.Exists(transceiver => transceiver.Kind == kind && !transceiver.Stopping && !transceiver.IsStopped && Receives(transceiver.DirectionCore)))
            {
                _transceivers.Add(new RtcRtpTransceiver(this, kind, track: null, RtcRtpTransceiverDirection.RecvOnly, [], []));
            }
        }
    }

    private static string NextMid(HashSet<string> used)
    {
        for (var i = 0; ; i++)
        {
            var mid = i.ToString(CultureInfo.InvariantCulture);
            if (used.Add(mid))
                return mid;
        }
    }

    private SdpDescription CreateSessionDescription()
    {
        var description = new SdpDescription();
        description.SessionLines.Add(new SdpLine('v', "0"));
        description.SessionLines.Add(new SdpLine('o', string.Create(CultureInfo.InvariantCulture, $"- {SessionId} {++_sdpVersion} IN IP4 127.0.0.1")));
        description.SessionLines.Add(new SdpLine('s', "-"));
        description.SessionLines.Add(new SdpLine('t', "0 0"));
        return description;
    }

    private static void AddSessionAttributes(SdpDescription description, IEnumerable<string> bundle)
    {
        var mids = bundle.ToList();
        if (mids.Count > 0)
        {
            description.SessionLines.Add(SdpLine.Attribute("group", "BUNDLE " + string.Join(' ', mids)));
        }

        description.SessionLines.Add(SdpLine.Attribute("extmap-allow-mixed"));
        description.SessionLines.Add(SdpLine.Attribute("msid-semantic", " WMS"));
    }

    private void AddTransportAttributes(SdpMediaSection section, string mid, string setup, string usernameFragment, string password)
    {
        if (_transportsByMid.TryGetValue(mid, out var transport))
        {
            foreach (var candidate in transport.IceTransport.LocalCandidates)
            {
                if (candidate.UsernameFragment == usernameFragment)
                {
                    section.Lines.Add(new SdpLine('a', candidate.Candidate));
                }
            }
        }

        section.AddAttribute("ice-ufrag", usernameFragment);
        section.AddAttribute("ice-pwd", password);
        section.AddAttribute("ice-options", "trickle");
        section.AddAttribute("fingerprint", "sha-256 " + Certificate.Fingerprint.ToUpperInvariant());
        section.AddAttribute("setup", setup);
        section.AddAttribute("mid", mid);
    }

    private SdpMediaSection CreateDataSection(string mid, string setup, (string UsernameFragment, string Password) credentials)
    {
        var section = new SdpMediaSection("application", 9, "UDP/DTLS/SCTP", ["webrtc-datachannel"]);
        section.Lines.Add(new SdpLine('c', "IN IP4 0.0.0.0"));
        AddTransportAttributes(section, mid, setup, credentials.UsernameFragment, credentials.Password);
        section.AddAttribute("sctp-port", "5000");
        section.AddAttribute("max-message-size", RtcSctpTransport.LocalMaxMessageSize.ToString(CultureInfo.InvariantCulture));
        return section;
    }

    private static SdpMediaSection CreateRejectedSection(string media, string protocol, List<string> formats, string? mid)
    {
        var section = new SdpMediaSection(media, 0, protocol, formats.Count > 0 ? formats : ["0"]);
        section.Lines.Add(new SdpLine('c', "IN IP4 0.0.0.0"));
        if (mid is not null)
        {
            section.AddAttribute("mid", mid);
        }

        section.AddAttribute("inactive");
        return section;
    }

    private SdpMediaSection CreateMediaSection(RtcRtpTransceiver transceiver, string mid, IReadOnlyList<RtcCodecDescription> codecs, IReadOnlyList<(int Id, string Uri)> extensions, RtcRtpTransceiverDirection direction, string setup, (string UsernameFragment, string Password) credentials, bool isOffer)
    {
        var section = new SdpMediaSection(transceiver.Kind, 9, "UDP/TLS/RTP/SAVPF", codecs.Select(codec => codec.PayloadType.ToString(CultureInfo.InvariantCulture)));
        section.Lines.Add(new SdpLine('c', "IN IP4 0.0.0.0"));
        section.AddAttribute("rtcp", "9 IN IP4 0.0.0.0");
        AddTransportAttributes(section, mid, setup, credentials.UsernameFragment, credentials.Password);
        foreach (var (id, uri) in extensions)
        {
            section.AddAttribute("extmap", id.ToString(CultureInfo.InvariantCulture) + " " + uri);
        }

        section.AddAttribute(FormatDirection(direction));
        var sender = transceiver.Sender;
        if (Sends(direction))
        {
            if (sender.AssociatedStreamIds.Count == 0)
            {
                section.AddAttribute("msid", "- " + sender.MsidTrackId);
            }

            foreach (var streamId in sender.AssociatedStreamIds)
            {
                section.AddAttribute("msid", streamId + " " + sender.MsidTrackId);
            }
        }

        section.AddAttribute("rtcp-mux");
        section.AddAttribute("rtcp-rsize");
        foreach (var codec in codecs)
        {
            var payloadType = codec.PayloadType.ToString(CultureInfo.InvariantCulture);
            var rtpmap = payloadType + " " + codec.EncodingName + "/" + codec.ClockRate.ToString(CultureInfo.InvariantCulture);
            if (codec.Channels is { } channels && transceiver.Kind == "audio" && channels > 1)
            {
                rtpmap += "/" + channels.ToString(CultureInfo.InvariantCulture);
            }

            section.AddAttribute("rtpmap", rtpmap);
            foreach (var feedback in codec.Feedback)
            {
                section.AddAttribute("rtcp-fb", payloadType + " " + feedback);
            }

            if (!string.IsNullOrEmpty(codec.Fmtp))
            {
                section.AddAttribute("fmtp", payloadType + " " + codec.Fmtp);
            }
        }

        if (Sends(direction))
        {
            var ssrc = sender.Ssrc.ToString(CultureInfo.InvariantCulture);
            var hasRtx = codecs.Any(codec => codec.IsRtx);
            var rtxSsrc = sender.RtxSsrc.ToString(CultureInfo.InvariantCulture);
            if (hasRtx)
            {
                section.AddAttribute("ssrc-group", "FID " + ssrc + " " + rtxSsrc);
            }

            var msid = (sender.AssociatedStreamIds.Count > 0 ? sender.AssociatedStreamIds[0] : "-") + " " + sender.MsidTrackId;
            section.AddAttribute("ssrc", ssrc + " cname:" + Cname);
            section.AddAttribute("ssrc", ssrc + " msid:" + msid);
            if (hasRtx)
            {
                section.AddAttribute("ssrc", rtxSsrc + " cname:" + Cname);
                section.AddAttribute("ssrc", rtxSsrc + " msid:" + msid);
            }

            // https://www.rfc-editor.org/rfc/rfc9429#section-5.2.1: the layers of a simulcast
            if (isOffer && sender.Encodings.Count > 1)
            {
                foreach (var encoding in sender.Encodings)
                {
                    section.AddAttribute("rid", encoding.Rid + " send");
                }

                section.AddAttribute("simulcast", "send " + string.Join(';', sender.Encodings.Select(encoding => encoding.Rid)));
            }
        }

        return section;
    }

    private static List<(int Id, string Uri)> GetOfferedHeaderExtensions(string kind) => [.. RtcCodecs.HeaderExtensionsFor(kind).Select(uri => (RtcCodecs.GetHeaderExtensionId(uri), uri))];

    /// <summary>The header extensions of an <c>a=extmap</c> line: <c>id[/direction] uri</c>.</summary>
    internal static List<(int Id, string Uri)> ParseHeaderExtensions(SdpMediaSection section)
    {
        var result = new List<(int Id, string Uri)>();
        foreach (var value in section.GetAttributes("extmap"))
        {
            var parts = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2)
                continue;

            var idText = parts[0];
            var slash = idText.IndexOf('/', StringComparison.Ordinal);
            if (slash >= 0)
            {
                idText = idText[..slash];
            }

            if (SdpDescription.IsDecimal(idText) && int.TryParse(idText, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
            {
                result.Add((id, parts[1]));
            }
        }

        return result;
    }

    /// <summary>The codecs of a media description: its formats, with their <c>a=rtpmap</c>, <c>a=fmtp</c> and <c>a=rtcp-fb</c> lines.</summary>
    internal static List<RtcCodecDescription> ParseCodecs(SdpMediaSection section)
    {
        // The a=rtpmap, a=fmtp and a=rtcp-fb lines, by the format that starts them: the lines are read once, and a format
        // repeated in the m= line is only described once
        var rtpmaps = IndexAttributesByFormat(section, "rtpmap");
        var fmtps = IndexAttributesByFormat(section, "fmtp");
        var feedbacks = IndexAttributesByFormat(section, "rtcp-fb");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<RtcCodecDescription>();
        foreach (var format in section.Formats)
        {
            // A payload type is a decimal number from 0 to 127 (RFC 3551). A format with a leading zero ("00") or with other
            // characters than ASCII digits ("9\0") is not the payload type it parses to: its codec would not be a format of
            // the media description.
            if ((format.Length > 1 && format[0] == '0') || !SdpDescription.IsDecimal(format) || !byte.TryParse(format, NumberStyles.None, CultureInfo.InvariantCulture, out var payloadType) || payloadType > 127 || !seen.Add(format))
                continue;

            var prefix = format + " ";
            var rtpmap = rtpmaps.TryGetValue(format, out var rtpmapValues) ? rtpmapValues[0] : null;
            string name;
            uint clockRate;
            ushort? channels = null;
            if (rtpmap is null)
            {
                // The static payload types (RFC 3551)
                (name, clockRate) = payloadType switch
                {
                    0 => ("PCMU", 8000u),
                    8 => ("PCMA", 8000u),
                    9 => ("G722", 8000u),
                    13 => ("CN", 8000u),
                    _ => ("", 0u),
                };
                if (name.Length == 0)
                    continue;
            }
            else
            {
                var encoding = rtpmap[prefix.Length..].Trim().Split('/');
                if (encoding.Length < 2 || !SdpDescription.IsDecimal(encoding[1]) || !uint.TryParse(encoding[1], NumberStyles.None, CultureInfo.InvariantCulture, out clockRate))
                    continue;

                name = encoding[0];
                if (encoding.Length > 2 && SdpDescription.IsDecimal(encoding[2]) && ushort.TryParse(encoding[2], NumberStyles.None, CultureInfo.InvariantCulture, out var channelCount))
                {
                    channels = channelCount;
                }
            }

            var fmtp = fmtps.TryGetValue(format, out var fmtpValues) ? fmtpValues[0][prefix.Length..].Trim() : null;
            var feedback = feedbacks.TryGetValue(format, out var feedbackValues) ? feedbackValues.Select(value => value[prefix.Length..].Trim()).ToArray() : [];
            if (section.Media == "audio" && channels is null)
            {
                channels = 1;
            }

            result.Add(new RtcCodecDescription(payloadType, section.Media + "/" + name, clockRate, channels, string.IsNullOrEmpty(fmtp) ? null : fmtp, feedback));
        }

        return result;
    }

    /// <summary>The values of the attributes of a media description that start with a format and a space, by format, in their order.</summary>
    private static Dictionary<string, List<string>> IndexAttributesByFormat(SdpMediaSection section, string name)
    {
        var result = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var value in section.GetAttributes(name))
        {
            var space = value.IndexOf(' ', StringComparison.Ordinal);
            if (space < 0)
                continue;

            var format = value[..space];
            if (!result.TryGetValue(format, out var values))
            {
                values = [];
                result.Add(format, values);
            }

            values.Add(value);
        }

        return result;
    }

    /// <summary>The codecs of the answer: the supported codecs of the offer, with the payload types of the offer.</summary>
    private static List<RtcCodecDescription> NegotiateCodecs(RtcRtpTransceiver transceiver, SdpMediaSection offer)
    {
        var offered = ParseCodecs(offer);
        var preferences = transceiver.CodecPreferences;
        var result = new List<RtcCodecDescription>();
        foreach (var codec in offered)
        {
            if (codec.IsRtx)
                continue;

            if (RtcCodecs.FindSupported(transceiver.Kind, codec.ToCodec()) is not { } supported)
                continue;

            if (preferences.Count > 0 && !preferences.Any(preference => RtcCodecs.Matches(preference, codec.ToCodec(), ignoreLevels: true) || RtcCodecs.Matches(preference, supported.ToCodec())))
                continue;

            result.Add(codec with { Feedback = [.. codec.Feedback.Where(feedback => supported.Feedback.Contains(feedback, StringComparer.Ordinal))] });
        }

        if (preferences.Count > 0)
        {
            result = [.. result.OrderBy(codec =>
            {
                var index = preferences.ToList().FindIndex(preference => RtcCodecs.Matches(preference, codec.ToCodec(), ignoreLevels: true));
                return index < 0 ? int.MaxValue : index;
            })];
        }

        var includeRtx = preferences.Count == 0 || preferences.Any(preference => preference.MimeType.EndsWith("/rtx", StringComparison.OrdinalIgnoreCase));
        if (includeRtx)
        {
            foreach (var codec in offered)
            {
                if (codec.IsRtx && codec.AssociatedPayloadType is { } apt && result.Exists(c => c.PayloadType == apt))
                {
                    result.Add(codec);
                }
            }
        }

        return result;
    }

    /// <summary>The credentials of a transport in the created descriptions: they are new when ICE restarts and the applied description has the last ones.</summary>
    private (string UsernameFragment, string Password) GetCredentials(string transportId, RtcDtlsTransport? transport, bool iceRestart)
    {
        if (!_credentials.TryGetValue(transportId, out var credentials) || (iceRestart && transport?.IceTransport.LocalUsernameFragment == credentials.UsernameFragment))
        {
            credentials = CreateIceCredentials();
            _credentials[transportId] = credentials;
        }

        return credentials;
    }

    /// <summary>The mids of the first BUNDLE group of a description.</summary>
    private static List<string> GetBundleGroup(SdpDescription description)
    {
        var group = description.GetSessionAttributes("group").FirstOrDefault(value => value.StartsWith("BUNDLE", StringComparison.Ordinal));
        return group is null ? [] : [.. group.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1)];
    }

    private static string GetMidOrIndex(SdpDescription description, int index) => GetMid(description.Media[index]) ?? index.ToString(CultureInfo.InvariantCulture);

    /// <summary>The first media description of a transport that is not rejected.</summary>
    private SdpMediaSection? GetTransportSection(SdpDescription description, RtcDtlsTransport transport)
    {
        for (var i = 0; i < description.Media.Count; i++)
        {
            if (description.Media[i].Port != 0 && ReferenceEquals(_transportsByMid.GetValueOrDefault(GetMidOrIndex(description, i)), transport))
                return description.Media[i];
        }

        return null;
    }

    /// <summary>https://www.rfc-editor.org/rfc/rfc9429#section-5.2</summary>
    private string CreateOfferSdp(bool iceRestart)
    {
        string? firstMid = null;

        // The media descriptions of one transport have the same credentials. With the max-bundle policy, they are on one transport before the answer.
        (string UsernameFragment, string Password) Credentials(string mid)
        {
            var transport = _transportsByMid.GetValueOrDefault(mid) ?? _bundleTransport;
            firstMid ??= mid;
            return GetCredentials(transport?.Mid ?? (_configuration.BundlePolicy == RtcBundlePolicy.MaxBundle ? Transport?.Mid ?? firstMid : mid), transport, iceRestart);
        }

        var basis = LocalDescriptionState?.Sdp;
        var description = CreateSessionDescription();
        var sections = new List<SdpMediaSection>();
        var used = new HashSet<string>(StringComparer.Ordinal);
        if (basis is not null)
        {
            foreach (var section in basis.Media)
            {
                if (GetMid(section) is { } mid)
                {
                    used.Add(mid);
                }
            }
        }

        foreach (var transceiver in _transceivers)
        {
            if (transceiver.Mid is { } mid)
            {
                used.Add(mid);
            }

            if (transceiver.ProposedMid is { } proposed)
            {
                used.Add(proposed);
            }
        }

        if (_dataMid is not null)
        {
            used.Add(_dataMid);
        }

        if (_proposedDataMid is not null)
        {
            used.Add(_proposedDataMid);
        }

        var hasData = false;

        // The media descriptions that were rejected by the last negotiation are recycled for the new transceivers (https://www.rfc-editor.org/rfc/rfc9429#section-5.2.2)
        var recycled = new Queue<RtcRtpTransceiver>(_transceivers.Where(t => t.Mid is null && !t.IsStopped && !t.Stopping));
        if (basis is not null)
        {
            foreach (var section in basis.Media)
            {
                var mid = GetMid(section);
                if (section.Media == "application")
                {
                    if (section.Port != 0 && mid is not null)
                    {
                        sections.Add(CreateDataSection(mid, "actpass", Credentials(mid)));
                        hasData = true;
                    }
                    else
                    {
                        sections.Add(CreateRejectedSection(section.Media, section.Protocol, section.Formats, mid));
                    }

                    continue;
                }

                var transceiver = mid is null ? null : _transceivers.Find(t => t.Mid == mid);
                if (transceiver is null && section.Port == 0 && recycled.TryDequeue(out var recycling))
                {
                    var newMid = recycling.ProposedMid ??= NextMid(used);
                    sections.Add(CreateMediaSection(recycling, newMid, recycling.GetOfferedCodecs(), GetOfferedHeaderExtensions(recycling.Kind), recycling.DirectionCore, "actpass", Credentials(newMid), isOffer: true));
                    continue;
                }

                if (transceiver is null || transceiver.IsStopped || transceiver.Stopping || mid is null)
                {
                    sections.Add(CreateRejectedSection(section.Media, section.Protocol, section.Formats, mid));
                    continue;
                }

                sections.Add(CreateMediaSection(transceiver, mid, transceiver.GetOfferedCodecs(), GetOfferedHeaderExtensions(transceiver.Kind), transceiver.DirectionCore, "actpass", Credentials(mid), isOffer: true));
            }
        }

        if (!hasData && _configuration.AlwaysNegotiateDataChannels)
        {
            var dataMid = _dataMid ?? (_proposedDataMid ??= NextMid(used));
            sections.Add(CreateDataSection(dataMid, "actpass", Credentials(dataMid)));
            hasData = true;
        }

        foreach (var transceiver in recycled)
        {
            var mid = transceiver.ProposedMid ??= NextMid(used);
            sections.Add(CreateMediaSection(transceiver, mid, transceiver.GetOfferedCodecs(), GetOfferedHeaderExtensions(transceiver.Kind), transceiver.DirectionCore, "actpass", Credentials(mid), isOffer: true));
        }

        if (!hasData && DataChannels.Count > 0)
        {
            var mid = _dataMid ?? (_proposedDataMid ??= NextMid(used));
            sections.Add(CreateDataSection(mid, "actpass", Credentials(mid)));
        }

        AddSessionAttributes(description, sections.Where(section => section.Port != 0).Select(section => GetMid(section)!));
        description.Media.AddRange(sections);
        return description.ToString();
    }

    /// <summary>https://www.rfc-editor.org/rfc/rfc9429#section-5.3</summary>
    private string CreateAnswerSdp()
    {
        var offer = _pendingRemote!.Sdp;
        var offeredGroup = GetBundleGroup(offer);
        RtcDtlsTransport? bundled = null;

        // The answer to an offer that restarts ICE (new remote credentials) restarts ICE too
        (string UsernameFragment, string Password) Credentials(string mid)
        {
            var transport = _transportsByMid[mid];
            if (offeredGroup.Contains(mid, StringComparer.Ordinal))
            {
                // The accepted media descriptions of the group are on the transport of the first one
                transport = bundled ??= transport;
            }

            var iceRestart = _currentRemote is { } previous
                && GetTransportSection(previous.Sdp, transport) is { } previousSection && GetIceAttribute(previous.Sdp, previousSection, "ice-ufrag") is { } previousUsernameFragment
                && GetTransportSection(offer, transport) is { } offeredSection && GetIceAttribute(offer, offeredSection, "ice-ufrag") != previousUsernameFragment;
            return GetCredentials(transport.Mid, transport, iceRestart);
        }

        var description = CreateSessionDescription();
        var accepted = new List<string>();
        for (var i = 0; i < offer.Media.Count; i++)
        {
            var section = offer.Media[i];
            var mid = GetMid(section) ?? i.ToString(CultureInfo.InvariantCulture);
            var remoteSetup = GetIceAttribute(offer, section, "setup");
            var setup = remoteSetup switch
            {
                "active" => "passive",
                "passive" => "active",
                _ => _transportsByMid.GetValueOrDefault(mid)?.IsClient == false ? "passive" : "active",
            };

            if (section.Port == 0)
            {
                description.Media.Add(CreateRejectedSection(section.Media, section.Protocol, section.Formats, GetMid(section)));
                continue;
            }

            if (section.Media == "application")
            {
                if (section.Protocol.Contains("SCTP", StringComparison.OrdinalIgnoreCase))
                {
                    description.Media.Add(CreateDataSection(mid, setup, Credentials(mid)));
                    accepted.Add(mid);
                }
                else
                {
                    description.Media.Add(CreateRejectedSection(section.Media, section.Protocol, section.Formats, mid));
                }

                continue;
            }

            var transceiver = section.Media is "audio" or "video" ? _transceivers.Find(t => t.Mid == mid) : null;
            var codecs = transceiver is null || transceiver.IsStopped ? [] : NegotiateCodecs(transceiver, section);
            if (transceiver is null || codecs.Count == 0)
            {
                description.Media.Add(CreateRejectedSection(section.Media, section.Protocol, section.Formats, mid));
                continue;
            }

            var supportedExtensions = RtcCodecs.HeaderExtensionsFor(transceiver.Kind);
            var extensions = ParseHeaderExtensions(section).Where(extension => supportedExtensions.Contains(extension.Uri, StringComparer.Ordinal) || RtcCodecs.AcceptedHeaderExtensions.Contains(extension.Uri, StringComparer.Ordinal)).ToList();
            // A transceiver stopped after the offer is inactive in the answer: it is stopped by the next offer
            var direction = transceiver.Stopping ? RtcRtpTransceiverDirection.Inactive : Intersect(transceiver.DirectionCore, Reverse(GetDirection(section)));
            description.Media.Add(CreateMediaSection(transceiver, mid, codecs, extensions, direction, setup, Credentials(mid), isOffer: false));
            accepted.Add(mid);
        }

        // The BUNDLE group of the answer: the accepted media descriptions of the group of the offer
        AddSessionAttributes(description, offeredGroup.Where(accepted.Contains));

        // The session attributes are before the media descriptions
        return description.ToString();
    }

    private static RtcError SyntaxError(int line, string message) => new(new RtcErrorInit { ErrorDetail = RtcErrorDetailType.SdpSyntaxError, SdpLineNumber = line }, message);

    /// <summary>https://w3c.github.io/webrtc-pc/#set-description</summary>
    private void SetDescription(RtcSdpType type, string sdp, bool remote)
    {
        var method = remote ? "setRemoteDescription" : "setLocalDescription";
        if (IsClosed)
            throw DomException.InvalidState($"Failed to execute '{method}' on 'RTCPeerConnection': The peer connection is closed.");

        if (type == RtcSdpType.Rollback)
        {
            var valid = remote ? SignalingState == RtcSignalingState.HaveRemoteOffer : SignalingState == RtcSignalingState.HaveLocalOffer;
            if (!valid)
                throw DomException.InvalidState($"Failed to execute '{method}' on 'RTCPeerConnection': Cannot rollback in the signaling state '{FormatSignalingState(SignalingState)}'.");

            Rollback(fireSignalingEvent: true);
            return;
        }

        var validState = (remote, type) switch
        {
            (false, RtcSdpType.Offer) => SignalingState is RtcSignalingState.Stable or RtcSignalingState.HaveLocalOffer,
            (false, _) => SignalingState is RtcSignalingState.HaveRemoteOffer or RtcSignalingState.HaveLocalPranswer,
            (true, RtcSdpType.Offer) => SignalingState is RtcSignalingState.Stable or RtcSignalingState.HaveRemoteOffer or RtcSignalingState.HaveLocalOffer,
            (true, _) => SignalingState is RtcSignalingState.HaveLocalOffer or RtcSignalingState.HaveRemotePranswer,
        };

        if (!remote && sdp.Length == 0 && validState)
        {
            // setLocalDescription() without a description: the offer or the answer is created now
            // The last created description is used while it is the one that would be created again
            if (type == RtcSdpType.Offer)
            {
                var offer = CreateOfferSdp(_iceRestartRequested);
                sdp = _lastCreatedOffer = IsSameDescription(offer, _lastCreatedOffer) ? _lastCreatedOffer : offer;
            }
            else
            {
                var answer = CreateAnswerSdp();
                sdp = _lastCreatedAnswer = IsSameDescription(answer, _lastCreatedAnswer) ? _lastCreatedAnswer : answer;
            }
        }

        var parsed = SdpDescription.Parse(sdp, out var errorLine);
        if (parsed is null)
            throw SyntaxError(errorLine, $"Failed to execute '{method}' on 'RTCPeerConnection': Failed to parse the SDP (line {errorLine.ToString(CultureInfo.InvariantCulture)}).");

        if (!validState)
            throw DomException.InvalidState($"Failed to execute '{method}' on 'RTCPeerConnection': Failed to set {(remote ? "remote" : "local")} {FormatSdpType(type)} sdp: Called in wrong state: {FormatSignalingState(SignalingState)}.");

        if (remote)
        {
            ValidateRemoteDescription(type, parsed);
        }

        // A remote offer in the have-local-offer state rolls back the local offer first (implicit rollback)
        if (remote && type == RtcSdpType.Offer && SignalingState == RtcSignalingState.HaveLocalOffer)
        {
            Rollback(fireSignalingEvent: true, isImplicit: true);

            // A listener can close the connection
            if (IsClosed)
                return;
        }

        if (type == RtcSdpType.Offer && SignalingState == RtcSignalingState.Stable)
        {
            _rollback = CreateRollbackState();
        }

        var applied = new AppliedDescription(type, parsed, sdp);
        var trackEvents = new List<RtcRtpTransceiver>();
        var muted = new List<RtcRtpTransceiver>();
        var addList = new List<(MediaStream Stream, MediaStreamTrack Track)>();
        var removeList = new List<(MediaStream Stream, MediaStreamTrack Track)>();
        RtcSignalingState newState;
        if (!remote)
        {
            switch (type)
            {
                case RtcSdpType.Offer:
                    _pendingLocal = applied;
                    newState = RtcSignalingState.HaveLocalOffer;
                    AssociateLocalOffer(parsed);
                    break;

                case RtcSdpType.Answer:
                    _currentLocal = applied;
                    _currentRemote = _pendingRemote;
                    _pendingLocal = null;
                    _pendingRemote = null;
                    newState = RtcSignalingState.Stable;
                    break;

                default:
                    _pendingLocal = applied;
                    newState = RtcSignalingState.HaveLocalPranswer;
                    break;
            }
        }
        else
        {
            switch (type)
            {
                case RtcSdpType.Offer:
                    _pendingRemote = applied;
                    newState = RtcSignalingState.HaveRemoteOffer;
                    ApplyRemoteOffer(parsed, trackEvents, muted, addList, removeList);
                    break;

                case RtcSdpType.Answer:
                    _currentRemote = applied;
                    _currentLocal = _pendingLocal;
                    _pendingLocal = null;
                    _pendingRemote = null;
                    newState = RtcSignalingState.Stable;
                    break;

                default:
                    _pendingRemote = applied;
                    newState = RtcSignalingState.HaveRemotePranswer;
                    break;
            }
        }

        ApplyTransports(applied, remote);
        if (type is RtcSdpType.Answer or RtcSdpType.Pranswer)
        {
            ApplyAnswer(applied, remote, final: type == RtcSdpType.Answer, trackEvents, muted, addList, removeList);
        }

        if (newState == RtcSignalingState.Stable)
        {
            _rollback = null;
        }

        SetSignalingState(newState);
        foreach (var transceiver in muted)
        {
            transceiver.Receiver.Source.ClearRemoteMedia();
        }

        foreach (var (stream, track) in removeList)
        {
            stream.RemoveTracksByUserAgent([track]);
        }

        foreach (var (stream, track) in addList)
        {
            stream.AddTracksByUserAgent([track]);
        }

        foreach (var transceiver in trackEvents)
        {
            FireEvent(new RtcTrackEvent("track", new RtcTrackEventInit
            {
                Receiver = transceiver.Receiver,
                Track = transceiver.Receiver.Track,
                Streams = [.. transceiver.Receiver.AssociatedRemoteStreams],
                Transceiver = transceiver,
            }));
        }

        if (newState == RtcSignalingState.Stable)
        {
            _negotiationNeeded = false;
            UpdateNegotiationNeededFlag();
        }

        Network.OnDescriptionApplied(remote);
        OnMediaFlowChanged();
    }

    /// <summary>Whether a description has the content of the last created one, whatever the version of its session, and this one is not applied yet.</summary>
    private bool IsSameDescription(string sdp, string lastCreated)
    {
        static string RemoveOrigin(string value)
        {
            var start = value.IndexOf("o=", StringComparison.Ordinal);
            var end = start < 0 ? -1 : value.IndexOf("\n", start, StringComparison.Ordinal);
            return end < 0 ? value : value.Remove(start, end - start);
        }

        return lastCreated.Length > 0 && lastCreated != _currentLocal?.Text && lastCreated != _pendingLocal?.Text && RemoveOrigin(sdp) == RemoveOrigin(lastCreated);
    }

    /// <summary>ice-char of https://www.rfc-editor.org/rfc/rfc8839#section-5.4</summary>
    private static bool IsIceString(string value) => value.All(c => char.IsAsciiLetterOrDigit(c) || c is '+' or '/');

    private void ValidateRemoteDescription(RtcSdpType type, SdpDescription description)
    {
        static DomException Error(string message) => new($"Failed to execute 'setRemoteDescription' on 'RTCPeerConnection': {message}", "OperationError");

        // The semantic errors are InvalidAccessError (https://w3c.github.io/webrtc-pc/#set-description)
        static DomException Invalid(string message) => new($"Failed to execute 'setRemoteDescription' on 'RTCPeerConnection': {message}", "InvalidAccessError");

        var mids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var section in description.Media)
        {
            if (GetMid(section) is { } mid && !mids.Add(mid))
                throw Error($"The mid '{mid}' is duplicated.");

            if (section.Port == 0)
                continue;

            if (GetIceAttribute(description, section, "ice-ufrag") is not { } usernameFragment || GetIceAttribute(description, section, "ice-pwd") is not { } password)
                throw Error("A media description has no ICE credentials.");

            if (!IsIceString(usernameFragment) || !IsIceString(password))
                throw Invalid("The ICE credentials have an invalid character.");

            if (GetIceAttribute(description, section, "fingerprint") is null)
                throw Invalid("A media description has no DTLS fingerprint.");

            if (section.Media is not ("audio" or "video"))
                continue;

            if (_configuration.RtcpMuxPolicy == RtcRtcpMuxPolicy.Require && !section.HasAttribute("rtcp-mux"))
                throw Invalid("A media description does not multiplex the RTP and RTCP packets.");

            // The payload types that conflict with the RTCP packet types (https://www.rfc-editor.org/rfc/rfc5761#section-4)
            if (section.HasAttribute("rtcp-mux") && ParseCodecs(section).Exists(codec => codec.PayloadType is >= 64 and <= 95))
                throw Invalid("A payload type between 64 and 95 cannot be used when the RTP and RTCP packets are multiplexed.");
        }

        if (type is RtcSdpType.Answer or RtcSdpType.Pranswer && LocalDescriptionState is { } local)
        {
            if (description.Media.Count != local.Sdp.Media.Count)
                throw Error("The number of media descriptions of the answer does not match the offer.");

            for (var i = 0; i < description.Media.Count; i++)
            {
                var answer = description.Media[i];
                var offer = local.Sdp.Media[i];
                if (answer.Media != offer.Media || (GetMid(answer) is { } answerMid && GetMid(offer) is { } offerMid && answerMid != offerMid))
                    throw Error("The media descriptions of the answer do not match the offer.");

                if (answer.Port == 0 || offer.Port == 0 || answer.Media is not ("audio" or "video"))
                    continue;

                var answerDirection = GetDirection(answer);
                var offerDirection = GetDirection(offer);
                if ((Sends(answerDirection) && !Receives(offerDirection)) || (Receives(answerDirection) && !Sends(offerDirection)))
                    throw Invalid("The direction of a media description of the answer does not match the offer.");

                var offeredExtensions = ParseHeaderExtensions(offer);
                if (ParseHeaderExtensions(answer).Exists(extension => offeredExtensions.Exists(offered => offered.Id == extension.Id && offered.Uri != extension.Uri)))
                    throw Invalid("The answer changes the identifier of a header extension.");
            }

            // The media descriptions without identifier have the one of the offer
            for (var i = 0; i < description.Media.Count; i++)
            {
                if (GetMid(description.Media[i]) is null && GetMid(local.Sdp.Media[i]) is { } offeredMid)
                {
                    description.Media[i].AddAttribute("mid", offeredMid);
                }
            }
        }

        // A media description without identifier (which browsers reject) is identified by its index: the index must not be the
        // identifier of another media description
        mids.Clear();
        for (var i = 0; i < description.Media.Count; i++)
        {
            var mid = GetMidOrIndex(description, i);
            if (!mids.Add(mid))
                throw Error($"The mid '{mid}' is duplicated.");
        }
    }

    private RollbackState CreateRollbackState()
    {
        var transceivers = new Dictionary<RtcRtpTransceiver, TransceiverSnapshot>();
        foreach (var transceiver in _transceivers)
        {
            transceivers[transceiver] = new TransceiverSnapshot(transceiver.Mid, transceiver.FiredDirection, [.. transceiver.Receiver.AssociatedRemoteStreams], transceiver.DirectionCore);
        }

        return new RollbackState(transceivers, _dataMid, Sctp, [.. _transports], new Dictionary<string, RtcDtlsTransport>(_transportsByMid, StringComparer.Ordinal), [.. _midsWithVisibleTransport], _iceRestartRequested);
    }

    /// <summary>https://w3c.github.io/webrtc-pc/#dfn-rollback</summary>
    private void Rollback(bool fireSignalingEvent, bool isImplicit = false)
    {
        var removeList = new List<(MediaStream Stream, MediaStreamTrack Track)>();
        var addList = new List<(MediaStream Stream, MediaStreamTrack Track)>();
        var muted = new List<RtcRtpTransceiver>();
        var revived = new List<RtcRtpTransceiver>();
        if (_rollback is { } state)
        {
            foreach (var transceiver in _transceivers.ToArray())
            {
                if (state.Transceivers.TryGetValue(transceiver, out var snapshot))
                {
                    transceiver.Mid = snapshot.Mid;
                    var wasReceiving = Receives(transceiver.FiredDirection);
                    transceiver.FiredDirection = snapshot.FiredDirection;
                    if (wasReceiving && !Receives(snapshot.FiredDirection))
                    {
                        muted.Add(transceiver);
                    }
                    else if (!wasReceiving && Receives(snapshot.FiredDirection))
                    {
                        // The rollback restores the remote track: it is processed as added again
                        revived.Add(transceiver);
                    }

                    SetAssociatedRemoteStreams(transceiver.Receiver, [.. snapshot.RemoteStreams], addList, removeList);
                    if (transceiver.CreatedByRemoteDescription && transceiver.Mid is null)
                    {
                        transceiver.SetDirectionCore(snapshot.Direction);
                    }
                }
                else if (transceiver.CreatedByRemoteDescription && transceiver.Sender.Track is null)
                {
                    // A transceiver created by the remote offer is removed
                    SetAssociatedRemoteStreams(transceiver.Receiver, [], addList, removeList);
                    transceiver.StopTransceiver();
                    transceiver.Mid = null;
                    _transceivers.Remove(transceiver);
                }
                else
                {
                    transceiver.Mid = null;
                    transceiver.CreatedByRemoteDescription = false;
                    if (Receives(transceiver.FiredDirection))
                    {
                        muted.Add(transceiver);
                    }

                    transceiver.FiredDirection = null;
                    SetAssociatedRemoteStreams(transceiver.Receiver, [], addList, removeList);
                }
            }

            _dataMid = state.DataMid;
            Sctp = state.Sctp;
            _iceRestartRequested |= state.IceRestartRequested;
            _transportsByMid.Clear();
            foreach (var (mid, transport) in state.TransportsByMid)
            {
                _transportsByMid[mid] = transport;
            }

            _midsWithVisibleTransport.Clear();
            _midsWithVisibleTransport.UnionWith(state.MidsWithVisibleTransport);
            DiscardTransports(transport => !state.Transports.Contains(transport));
        }

        _rollback = null;
        _pendingLocal = null;
        _pendingRemote = null;
        Network.OnRolledBack();
        if (fireSignalingEvent)
        {
            SetSignalingState(RtcSignalingState.Stable);
        }
        else
        {
            SignalingState = RtcSignalingState.Stable;
        }

        foreach (var transceiver in muted)
        {
            transceiver.Receiver.Source.ClearRemoteMedia();
        }

        foreach (var (stream, track) in removeList)
        {
            stream.RemoveTracksByUserAgent([track]);
        }

        foreach (var (stream, track) in addList)
        {
            stream.AddTracksByUserAgent([track]);
        }

        // The discarded transport no longer gathers (https://w3c.github.io/webrtc-pc/#dfn-update-the-ice-gathering-state)
        UpdateIceGatheringState();
        foreach (var transceiver in revived)
        {
            FireEvent(new RtcTrackEvent("track", new RtcTrackEventInit
            {
                Receiver = transceiver.Receiver,
                Track = transceiver.Receiver.Track,
                Streams = [.. transceiver.Receiver.AssociatedRemoteStreams],
                Transceiver = transceiver,
            }));
        }

        if (fireSignalingEvent && !isImplicit)
        {
            UpdateNegotiationNeededFlag();
        }
    }

    private void AssociateLocalOffer(SdpDescription description)
    {
        foreach (var section in description.Media)
        {
            if (GetMid(section) is not { } mid)
                continue;

            if (section.Media == "application")
            {
                if (section.Port != 0)
                {
                    _dataMid = mid;
                    _proposedDataMid = null;
                }

                continue;
            }

            if (_transceivers.Find(transceiver => transceiver.Mid == mid || (transceiver.Mid is null && transceiver.ProposedMid == mid)) is { } match)
            {
                match.Mid = mid;
                match.ProposedMid = null;
            }
        }
    }

    private static List<string> GetRemoteStreamIds(SdpMediaSection section)
    {
        // The media-level msid wins over the source-level one (RFC 8830). Without any, the track is in a default stream (RFC 8829 section 5.10).
        var values = section.GetAttributes("msid").ToList();
        if (values.Count == 0)
        {
            foreach (var ssrc in section.GetAttributes("ssrc"))
            {
                var index = ssrc.IndexOf(" msid:", StringComparison.Ordinal);
                if (index >= 0)
                {
                    values.Add(ssrc[(index + " msid:".Length)..]);
                }
            }

            if (values.Count == 0)
                return ["default"];
        }

        var ids = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var value in values)
        {
            var id = value.Split(' ', 2)[0];
            if (id.Length > 0 && id != "-" && seen.Add(id))
            {
                ids.Add(id);
            }
        }

        return ids;
    }

    /// <summary>https://w3c.github.io/webrtc-pc/#set-associated-remote-streams</summary>
    private void SetAssociatedRemoteStreams(RtcRtpReceiver receiver, IReadOnlyList<MediaStream> streams, List<(MediaStream Stream, MediaStreamTrack Track)> addList, List<(MediaStream Stream, MediaStreamTrack Track)> removeList)
    {
        foreach (var stream in receiver.AssociatedRemoteStreams)
        {
            if (!streams.Contains(stream))
            {
                removeList.Add((stream, receiver.Track));
            }
        }

        foreach (var stream in streams)
        {
            if (!receiver.AssociatedRemoteStreams.Contains(stream))
            {
                addList.Add((stream, receiver.Track));
            }
        }

        receiver.AssociatedRemoteStreams.Clear();
        receiver.AssociatedRemoteStreams.AddRange(streams);
    }

    private MediaStream GetRemoteStream(string id)
    {
        if (!_remoteStreams.TryGetValue(id, out var stream))
        {
            stream = new MediaStream(_global, id);
            _remoteStreams[id] = stream;
        }

        return stream;
    }

    /// <summary>
    /// Processes the remote track of a media description (https://w3c.github.io/webrtc-pc/#process-remote-track-addition and
    /// https://w3c.github.io/webrtc-pc/#process-remote-track-removal).
    /// </summary>
    private void ProcessRemoteTrack(RtcRtpTransceiver transceiver, SdpMediaSection remoteSection, bool receives, List<RtcRtpTransceiver> trackEvents, List<RtcRtpTransceiver> muted, List<(MediaStream Stream, MediaStreamTrack Track)> addList, List<(MediaStream Stream, MediaStreamTrack Track)> removeList)
    {
        var wasReceiving = Receives(transceiver.FiredDirection);
        if (receives)
        {
            var streams = GetRemoteStreamIds(remoteSection).Select(GetRemoteStream).ToList();
            var streamsChanged = streams.Count != transceiver.Receiver.AssociatedRemoteStreams.Count || !streams.All(transceiver.Receiver.AssociatedRemoteStreams.Contains);
            SetAssociatedRemoteStreams(transceiver.Receiver, streams, addList, removeList);
            if (!wasReceiving || streamsChanged)
            {
                trackEvents.Add(transceiver);
            }
        }
        else if (wasReceiving)
        {
            SetAssociatedRemoteStreams(transceiver.Receiver, [], addList, removeList);
            muted.Add(transceiver);
        }

        transceiver.FiredDirection = MakeDirection(Sends(transceiver.FiredDirection), receives);
    }

    private void ApplyRemoteOffer(SdpDescription description, List<RtcRtpTransceiver> trackEvents, List<RtcRtpTransceiver> muted, List<(MediaStream Stream, MediaStreamTrack Track)> addList, List<(MediaStream Stream, MediaStreamTrack Track)> removeList)
    {
        for (var i = 0; i < description.Media.Count; i++)
        {
            var section = description.Media[i];
            var mid = GetMid(section) ?? i.ToString(CultureInfo.InvariantCulture);
            if (section.Media == "application")
            {
                if (section.Port != 0)
                {
                    _dataMid = mid;
                }

                continue;
            }

            if (section.Media is not ("audio" or "video"))
                continue;

            var transceiver = _transceivers.Find(t => t.Mid == mid);
            if (section.Port == 0)
            {
                if (transceiver is null && i >= (_currentRemote?.Sdp.Media.Count ?? 0))
                {
                    // The transceiver of a new media description that is rejected: the answer removes it
                    _transceivers.Add(new RtcRtpTransceiver(this, section.Media, track: null, RtcRtpTransceiverDirection.Inactive, [], []) { CreatedByRemoteDescription = true, Mid = mid });
                }
                else if (transceiver is not null && !transceiver.IsStopped)
                {
                    ProcessRemoteTrack(transceiver, section, receives: false, trackEvents, muted, addList, removeList);
                    transceiver.StopTransceiver();
                }

                continue;
            }

            transceiver ??= _transceivers.Find(t => t.Mid is null && t.Kind == section.Media && t.CreatedByAddTrack && !t.Stopping && !t.IsStopped && Receives(GetDirection(section)));
            if (transceiver is null)
            {
                transceiver = new RtcRtpTransceiver(this, section.Media, track: null, RtcRtpTransceiverDirection.RecvOnly, [], []) { CreatedByRemoteDescription = true };
                _transceivers.Add(transceiver);
            }

            transceiver.Mid = mid;
            transceiver.ProposedMid = null;
            ProcessRemoteTrack(transceiver, section, Sends(GetDirection(section)) && !transceiver.Stopping, trackEvents, muted, addList, removeList);
        }
    }

    private void ApplyAnswer(AppliedDescription applied, bool remote, bool final, List<RtcRtpTransceiver> trackEvents, List<RtcRtpTransceiver> muted, List<(MediaStream Stream, MediaStreamTrack Track)> addList, List<(MediaStream Stream, MediaStreamTrack Track)> removeList)
    {
        var answer = applied.Sdp;
        var remoteDescription = remote ? answer : RemoteDescriptionState?.Sdp ?? _currentRemote?.Sdp;
        for (var i = 0; i < answer.Media.Count; i++)
        {
            var section = answer.Media[i];
            var mid = GetMid(section) ?? i.ToString(CultureInfo.InvariantCulture);
            if (section.Media is not ("audio" or "video"))
            {
                if (section.Media == "application" && section.Port == 0 && _dataMid == mid && final)
                {
                    _dataMid = null;
                    Sctp = null;
                }

                continue;
            }

            var transceiver = _transceivers.Find(t => t.Mid == mid);
            if (transceiver is null)
                continue;

            if (section.Port == 0)
            {
                if (Receives(transceiver.FiredDirection))
                {
                    ProcessRemoteTrack(transceiver, section, receives: false, trackEvents, muted, addList, removeList);
                }

                if (final)
                {
                    transceiver.StopTransceiver();
                }

                continue;
            }

            // The direction of the answer, from the local point of view
            var direction = remote ? Reverse(GetDirection(section)) : GetDirection(section);
            var remoteSection = remoteDescription is null || i >= remoteDescription.Media.Count ? section : remoteDescription.Media[i];
            ProcessRemoteTrack(transceiver, remoteSection, Receives(direction) && !transceiver.Stopping, trackEvents, muted, addList, removeList);
            if (!final)
                continue;

            if (remote && transceiver.Sender.Encodings.Count > 1 && !section.HasAttribute("simulcast"))
            {
                transceiver.Sender.RemoveSimulcastEncodings();
            }

            transceiver.NegotiatedDirection = direction;
            if (Sends(direction))
            {
                transceiver.Sender.HasSent = true;
            }

            var codecs = ParseCodecs(section);
            transceiver.NegotiatedCodecs = codecs;
            transceiver.NegotiatedHeaderExtensions = [.. ParseHeaderExtensions(section).Select(extension => new RtcRtpHeaderExtensionParameters { Uri = extension.Uri, Id = (ushort)extension.Id })];
        }

        if (!final)
            return;

        // The stopped transceivers are removed, and the stopping transceivers that were never negotiated are stopped
        foreach (var transceiver in _transceivers.ToArray())
        {
            if (transceiver.Stopping && transceiver.Mid is null)
            {
                transceiver.StopTransceiver();
            }

            if (transceiver.IsStopped)
            {
                transceiver.Mid = null;
                _transceivers.Remove(transceiver);
            }
        }

        // The DTLS role: the side whose setup is active is the client
        foreach (var transport in _transports)
        {
            if (GetTransportSection(answer, transport) is { } section && GetIceAttribute(answer, section, "setup") is { } setup)
            {
                transport.IsClient = remote ? setup == "passive" : setup == "active";
            }
        }

        UpdateDtlsRole();

        if (Sctp?.Transport.IsClient is { } isClient)
        {
            foreach (var channel in DataChannels)
            {
                DataChannels.AssignId(channel, isClient);
            }
        }
    }

    private void DiscardTransports(Predicate<RtcDtlsTransport> match)
    {
        foreach (var transport in _transports.FindAll(match))
        {
            _transports.Remove(transport);
            _credentials.Remove(transport.Mid);
            transport.Link.Discard();
            transport.SetState(RtcDtlsTransportState.Closed, fireEvent: false);
            transport.IceTransport.SetState(RtcIceTransportState.Closed, fireEvent: false);
        }
    }

    private RtcDtlsTransport CreateTransport(string mid)
    {
        var transport = new RtcDtlsTransport(this, mid);
        _transports.Add(transport);
        return transport;
    }

    /// <summary>
    /// Associates the media descriptions with their transport: the ones of the BUNDLE group of an answer share the transport of
    /// the first one (https://www.rfc-editor.org/rfc/rfc9143). Before the answer, the media descriptions of a local offer have
    /// their own transport unless the group is already negotiated, or the policy is max-bundle.
    /// </summary>
    private void AssignTransports(AppliedDescription applied, bool remote)
    {
        var description = applied.Sdp;
        var group = GetBundleGroup(description);
        var isOffer = applied.Type == RtcSdpType.Offer;
        RtcDtlsTransport? bundled = null;
        for (var i = 0; i < description.Media.Count; i++)
        {
            var mid = GetMidOrIndex(description, i);
            if (description.Media[i].Port == 0)
            {
                if (applied.Type == RtcSdpType.Answer)
                {
                    _transportsByMid.Remove(mid);
                    _midsWithVisibleTransport.Remove(mid);
                }

                continue;
            }

            var isBundled = group.Contains(mid, StringComparer.Ordinal);
            var transport = _transportsByMid.GetValueOrDefault(mid);
            if (isOffer)
            {
                transport ??= isBundled ? _bundleTransport ?? (remote ? bundled : null) : null;
                transport ??= !remote && _configuration.BundlePolicy == RtcBundlePolicy.MaxBundle ? Transport : null;
            }
            else if (isBundled)
            {
                transport = bundled ?? transport;
            }

            transport ??= CreateTransport(mid);
            _transportsByMid[mid] = transport;
            if (isBundled)
            {
                bundled ??= transport;
            }

            if (!isOffer || !remote)
            {
                _midsWithVisibleTransport.Add(mid);
            }
        }

        if (applied.Type == RtcSdpType.Answer)
        {
            _bundleTransport = bundled;
        }

        if (!isOffer)
        {
            DiscardTransports(transport => !_transportsByMid.ContainsValue(transport));
        }
    }

    private void ApplyTransports(AppliedDescription applied, bool remote)
    {
        var description = applied.Sdp;
        if (!description.Media.Exists(section => section.Port != 0))
            return;

        AssignTransports(applied, remote);
        foreach (var transport in _transports)
        {
            ApplyTransport(transport, applied, remote);
        }

        if (remote)
        {
            CanTrickleIceCandidates = description.Media.Concat([null]).Any(section => (section is null ? description.GetSessionAttribute("ice-options") : section.GetAttribute("ice-options"))?.Split(' ').Contains("trickle", StringComparer.Ordinal) ?? false);
        }
        else if (_iceRestartRequested && applied.Type == RtcSdpType.Offer)
        {
            _iceRestartRequested = false;
        }

        // The SCTP transport of the data channels
        var application = description.Media.Find(section => section.Media == "application" && section.Port != 0);
        if (application is not null)
        {
            var transport = _transportsByMid[GetMidOrIndex(description, description.Media.IndexOf(application))];
            Sctp ??= new RtcSctpTransport(this, transport);
            Sctp.Transport = transport;
            if (remote)
            {
                var maxMessageSize = application.GetAttribute("max-message-size") is { } value && SdpDescription.IsDecimal(value) && double.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var size) ? size : (double?)null;
                Sctp.UpdateMaxMessageSize(maxMessageSize);
            }
        }
    }

    private void ApplyTransport(RtcDtlsTransport transport, AppliedDescription applied, bool remote)
    {
        var description = applied.Sdp;
        if (GetTransportSection(description, transport) is not { } first)
            return;

        var ice = transport.IceTransport;
        if (ice.Role == RtcIceRole.Unknown)
        {
            ice.Role = (remote, applied.Type) switch
            {
                (false, RtcSdpType.Offer) or (true, RtcSdpType.Answer or RtcSdpType.Pranswer) => RtcIceRole.Controlling,
                _ => RtcIceRole.Controlled,
            };
        }

        var usernameFragment = GetIceAttribute(description, first, "ice-ufrag");
        var password = GetIceAttribute(description, first, "ice-pwd");
        if (!remote)
        {
            ice.LocalUsernameFragment = usernameFragment;
            ice.LocalPassword = password;
            return;
        }

        ice.RemoteUsernameFragment = usernameFragment;
        ice.RemotePassword = password;
        for (var i = 0; i < description.Media.Count; i++)
        {
            var section = description.Media[i];
            if (!ReferenceEquals(_transportsByMid.GetValueOrDefault(GetMidOrIndex(description, i)), transport) || GetIceAttribute(description, section, "ice-ufrag") != usernameFragment)
                continue;

            var mid = GetMid(section);
            foreach (var value in section.GetAttributes("candidate"))
            {
                var text = "candidate:" + value;
                if (IceCandidateAttribute.Parse(text) is not null)
                {
                    ice.AddRemoteCandidate(new RtcLocalIceCandidateInit { Candidate = text, SdpMid = mid, SdpMLineIndex = (ushort)i, UsernameFragment = usernameFragment });
                }
            }
        }
    }

    /// <summary>Adds a candidate of the remote peer to the remote description and to the ICE transport.</summary>
    private void AddRemoteCandidate(AppliedDescription remote, int index, RtcIceCandidateInit candidate, IceCandidateAttribute? attribute)
    {
        var candidates = remote.Candidates;
        if (attribute is null)
        {
            // The end of the candidates
            for (var i = Math.Max(index, 0); i < (index >= 0 ? index + 1 : remote.Sdp.Media.Count); i++)
            {
                candidates.End(i);
            }

            remote.Invalidate();
            return;
        }

        var text = candidate.Candidate.StartsWith("candidate:", StringComparison.OrdinalIgnoreCase) ? candidate.Candidate : "candidate:" + candidate.Candidate;
        if (candidates.Add(index, text))
        {
            remote.Invalidate();
        }

        // The candidates of a media description that is bundled on another transport are not used
        var usernameFragment = candidate.UsernameFragment ?? candidates.GetUsernameFragment(index);
        if (_transportsByMid.TryGetValue(candidates.GetMid(index) ?? index.ToString(CultureInfo.InvariantCulture), out var transport)
            && (transport.IceTransport.RemoteUsernameFragment is null || transport.IceTransport.RemoteUsernameFragment == usernameFragment))
        {
            transport.IceTransport.AddRemoteCandidate(new RtcLocalIceCandidateInit
            {
                Candidate = text,
                SdpMid = candidates.GetMid(index),
                SdpMLineIndex = (ushort)index,
                UsernameFragment = usernameFragment,
            });
        }

        Network.TryConnect();
    }

    /// <summary>Adds a local candidate to the media descriptions of its transport, in the local description.</summary>
    internal void AddLocalCandidateToDescription(RtcDtlsTransport transport, string candidate)
    {
        if (LocalDescriptionState is not { } local)
            return;

        for (var i = 0; i < local.Sdp.Media.Count; i++)
        {
            var section = local.Sdp.Media[i];
            if (section.Port != 0 && ReferenceEquals(_transportsByMid.GetValueOrDefault(GetMidOrIndex(local.Sdp, i)), transport))
            {
                var index = section.Lines.FindIndex(line => line.AttributeName is "ice-ufrag");
                section.Lines.Insert(index < 0 ? section.Lines.Count : index, new SdpLine('a', candidate));
            }
        }

        local.Invalidate();
    }

    /// <summary>The media description of the candidates of a transport: the first one that is not rejected.</summary>
    internal (string? Mid, ushort? Index) GetCandidateMediaDescription(RtcDtlsTransport transport)
    {
        if (LocalDescriptionState is { } local)
        {
            for (var i = 0; i < local.Sdp.Media.Count; i++)
            {
                if (local.Sdp.Media[i].Port != 0 && ReferenceEquals(_transportsByMid.GetValueOrDefault(GetMidOrIndex(local.Sdp, i)), transport))
                    return (GetMid(local.Sdp.Media[i]), (ushort)i);
            }
        }

        // Every media description is rejected: the candidates refer to the first one
        return (null, 0);
    }

    /// <summary>The fingerprint of the certificate of the remote peer of a transport, in its description.</summary>
    internal string? GetRemoteFingerprint(RtcDtlsTransport transport)
    {
        if (RemoteDescriptionState is not { } remote || GetTransportSection(remote.Sdp, transport) is not { } section || GetIceAttribute(remote.Sdp, section, "fingerprint") is not { } fingerprint)
            return null;

        var parts = fingerprint.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 2 ? parts[1].Trim() : null;
    }

    /// <summary>https://w3c.github.io/webrtc-pc/#dfn-check-if-negotiation-is-needed</summary>
    private bool IsNegotiationNeeded()
    {
        if (_iceRestartRequested)
            return true;

        var local = _currentLocal?.Sdp;
        var remote = _currentRemote?.Sdp;
        if (DataChannels.Count > 0 && (local is null || !local.Media.Exists(section => section.Media == "application" && section.Port != 0)))
            return true;

        foreach (var transceiver in _transceivers)
        {
            if (transceiver.Stopping && !transceiver.IsStopped && transceiver.Mid is not null)
                return true;

            if (transceiver.IsStopped || transceiver.Stopping)
            {
                if (transceiver.IsStopped && transceiver.Mid is { } stoppedMid && (local?.Media.Exists(section => GetMid(section) == stoppedMid && section.Port != 0) ?? false))
                    return true;

                continue;
            }

            if (transceiver.Mid is not { } mid || local is null)
                return true;

            var section = local.Media.Find(section => GetMid(section) == mid);
            if (section is null)
                return true;

            if (Sends(transceiver.DirectionCore))
            {
                var ids = GetRemoteStreamIds(section);
                if (ids.Count != transceiver.Sender.AssociatedStreamIds.Count || !ids.All(transceiver.Sender.AssociatedStreamIds.Contains))
                    return true;
            }

            var remoteSection = remote?.Media.Find(section => GetMid(section) == mid);
            if (_currentLocal!.Type == RtcSdpType.Offer)
            {
                if (GetDirection(section) != transceiver.DirectionCore && (remoteSection is null || Reverse(GetDirection(remoteSection)) != transceiver.DirectionCore))
                    return true;
            }
            else if (remoteSection is not null && GetDirection(section) != Intersect(transceiver.DirectionCore, Reverse(GetDirection(remoteSection))))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The media flow of the transceivers changed (a track, a direction or a transport): the remote tracks are muted or unmuted.</summary>
    internal void OnMediaFlowChanged()
    {
        QueueTask(UpdateMediaFlow);
        List<RtcPeerConnection>? remotePeers = null;
        foreach (var peer in _transports.Select(transport => transport.Link.Peer?.Connection).Distinct())
        {
            if (peer is null)
                continue;

            if (SharesEventLoopWith(peer))
            {
                peer.QueueTask(peer.UpdateMediaFlow);
            }
            else
            {
                (remotePeers ??= []).Add(peer);
            }
        }

        if (remotePeers is not null)
        {
            QueueTask(() =>
            {
                _publishedMedia = [.. _transceivers.Select(RtcSentMedia.Create)];
                foreach (var peer in remotePeers)
                {
                    peer.QueueTask(peer.UpdateMediaFlow);
                }
            });
        }
    }

    /// <summary>The media of a peer outside of the process changed. Called from any thread.</summary>
    internal void OnRemoteMediaSourceChanged() => QueueTask(UpdateMediaFlow);

    // 0 when the role is unknown, 1 for the client, 2 for the server
    private volatile int _dtlsRole;

    /// <summary>Whether the connection is the DTLS client of the transport of the data channels, or null when it is not known. Read by any thread.</summary>
    internal bool? IsDtlsClient => _dtlsRole switch
    {
        1 => true,
        2 => false,
        _ => null,
    };

    /// <summary>The transport of the data channels or its role changed.</summary>
    internal void UpdateDtlsRole() => _dtlsRole = (Sctp?.Transport ?? Transport)?.IsClient switch
    {
        true => 1,
        false => 2,
        null => 0,
    };

    /// <summary>The media that the transceivers send, for the connections of the other event loops: the list is replaced when it changes.</summary>
    private volatile RtcSentMedia[] _publishedMedia = [];

    /// <summary>The feeds that read the tracks of the senders for the connections of the other event loops.</summary>
    internal HashSet<RtcRemoteMediaFeed> MediaFeeds { get; } = [];

    /// <summary>Whether the tasks of two connections are run by the same event loop: only then can a connection use the objects of the other one.</summary>
    private bool SharesEventLoopWith(RtcPeerConnection other) => ReferenceEquals(_global.EventLoop, other._global.EventLoop);

    /// <summary>Runs an action that changes the state of the connection for a peer: at once when the peer has the same event loop, else in a task.</summary>
    internal void RunOnEventLoop(RtcPeerConnection caller, Action action)
    {
        if (SharesEventLoopWith(caller))
        {
            action();
        }
        else
        {
            QueueTask(action);
        }
    }

    /// <summary>The media that a peer sends: its current state when it has the same event loop, else what it last published.</summary>
    private RtcSentMedia[] GetSentMedia(RtcPeerConnection peer) => SharesEventLoopWith(peer) ? [.. peer._transceivers.Select(RtcSentMedia.Create)] : peer._publishedMedia;

    /// <summary>Whether a transceiver of a local offer receives before the answer: the remote peer can send on the transport that is already connected.</summary>
    private bool IsReceivingEarlyMedia(RtcRtpTransceiver transceiver)
        => transceiver.NegotiatedDirection is null && SignalingState == RtcSignalingState.HaveLocalOffer
            && _pendingLocal?.Sdp.Media.Find(section => GetMid(section) == transceiver.Mid) is { } section && Receives(GetDirection(section));

    private void UpdateMediaFlow()
    {
        var now = Now;
        Dictionary<RtcPeerConnection, RtcSentMedia[]>? sentMediaByPeer = null;
        foreach (var transceiver in _transceivers)
        {
            var transport = !IsClosed && GetNetworkTransport(transceiver) is { State: RtcDtlsTransportState.Connected } connected ? connected : null;
            var peer = transport?.Link.ConnectedPeer?.Connection;
            var remotePeer = transport?.Link is { Peer: null } ? Network.RemotePeer : null;
            var isConnected = remotePeer is not null || peer is { IsClosed: false };
            var isReceiving = isConnected && !transceiver.IsStopped && !transceiver.Stopping && (Receives(transceiver.NegotiatedDirection) || IsReceivingEarlyMedia(transceiver));
            transceiver.Sender.UpdateFlow(isConnected && !transceiver.IsStopped && !transceiver.Stopping && Sends(transceiver.NegotiatedDirection) && transceiver.Sender.IsSending, now);

            RtcSentMedia? source = null;
            RtcRemoteMediaSource? remoteSource = null;
            var flows = true;
            if (isReceiving && transceiver.Mid is { } remoteMid && remotePeer is not null)
            {
                // A peer outside of the process: the media of the application
                remoteSource = remotePeer.GetMediaSource(remoteMid);
            }
            else if (isReceiving && transceiver.Mid is { } mid && peer is not null)
            {
                sentMediaByPeer ??= [];
                if (!sentMediaByPeer.TryGetValue(peer, out var sentMedia))
                {
                    sentMedia = GetSentMedia(peer);
                    sentMediaByPeer.Add(peer, sentMedia);
                }

                source = RtcSentMedia.Find(sentMedia, mid, transceiver.Kind);

                // The layer of a simulcast can be inactive while the other ones are sent
                flows = source is null || source.Encodings.Count < 2 || (source.Encodings.FirstOrDefault(encoding => encoding.Rid == mid)?.Active ?? true);
            }

            var receiver = transceiver.Receiver;
            var clock = _global.EventLoop.TimeProvider;
            if ((source is not null || remoteSource is not null) && !(source is not null ? receiver.Source.IsPlaying(source.Sender) : ReferenceEquals(receiver.Source.RemoteMediaSource, remoteSource)))
            {
                receiver.Source.StartReceiving(_global);
            }

            if (source is not null && !SharesEventLoopWith(source.Sender.Connection))
            {
                receiver.Source.SetRemoteFeed(this, receiver, source, clock);
            }
            else if (!ReferenceEquals(receiver.Source.RemoteSender, source?.Sender) || receiver.Source.RemoteFeed is not null || !ReferenceEquals(receiver.Source.RemoteMediaSource, remoteSource))
            {
                receiver.Source.SetRemoteMedia(source?.Sender, feed: null, remoteSource, clock);
            }

            // The clock of the encoded frames advances when they are decoded
            receiver.Source.UpdateEncodedLink(receiver, _global);
            receiver.Source.FlowClock.SetRunning(flows && receiver.Source.EncodedLink is null && (source is not null || remoteSource is not null), now);
        }
    }
}
