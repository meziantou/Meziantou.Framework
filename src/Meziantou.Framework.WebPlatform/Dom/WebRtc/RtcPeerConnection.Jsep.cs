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

    public void Invalidate()
    {
        _text = null;
        _object = null;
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
    private RtcDtlsTransport? _transport;
    private RollbackState? _rollback;
    private RtcNetwork? _network;
    private readonly Dictionary<string, MediaStream> _remoteStreams = new(StringComparer.Ordinal);

    internal RtcNetwork Network => _network ??= new RtcNetwork(this);

    internal AppliedDescription? RemoteDescriptionState => _pendingRemote ?? _currentRemote;

    internal AppliedDescription? LocalDescriptionState => _pendingLocal ?? _currentLocal;

    internal RtcDtlsTransport? Transport => _transport;

    internal IReadOnlyList<RtcRtpTransceiver> Transceivers => _transceivers;

    internal RtcDtlsTransport? GetTransport(RtcRtpTransceiver transceiver) => transceiver.Mid is not null ? _transport : null;

    private sealed record TransceiverSnapshot(string? Mid, RtcRtpTransceiverDirection? FiredDirection, MediaStream[] RemoteStreams, RtcRtpTransceiverDirection Direction);

    private sealed record RollbackState(Dictionary<RtcRtpTransceiver, TransceiverSnapshot> Transceivers, string? DataMid, RtcSctpTransport? Sctp, RtcDtlsTransport? Transport, bool IceRestartRequested);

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
                    if (transceiver.Kind == kind && !transceiver.Stopping && !transceiver.Stopped)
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
            else if (value is true && !_transceivers.Exists(transceiver => transceiver.Kind == kind && !transceiver.Stopping && !transceiver.Stopped && Receives(transceiver.DirectionCore)))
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
        if (_transport is { } transport && transport.IceTransport.LocalUsernameFragment == usernameFragment)
        {
            foreach (var candidate in transport.IceTransport.LocalCandidates)
            {
                section.Lines.Add(new SdpLine('a', candidate.Candidate));
            }
        }

        section.AddAttribute("ice-ufrag", usernameFragment);
        section.AddAttribute("ice-pwd", password);
        section.AddAttribute("ice-options", "trickle");
        section.AddAttribute("fingerprint", "sha-256 " + Certificate.Fingerprint.ToUpperInvariant());
        section.AddAttribute("setup", setup);
        section.AddAttribute("mid", mid);
    }

    private SdpMediaSection CreateDataSection(string mid, string setup, string usernameFragment, string password)
    {
        var section = new SdpMediaSection("application", 9, "UDP/DTLS/SCTP", ["webrtc-datachannel"]);
        section.Lines.Add(new SdpLine('c', "IN IP4 0.0.0.0"));
        AddTransportAttributes(section, mid, setup, usernameFragment, password);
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

    private SdpMediaSection CreateMediaSection(RtcRtpTransceiver transceiver, string mid, IReadOnlyList<RtcCodecDescription> codecs, IReadOnlyList<(int Id, string Uri)> extensions, RtcRtpTransceiverDirection direction, string setup, string usernameFragment, string password)
    {
        var section = new SdpMediaSection(transceiver.Kind, 9, "UDP/TLS/RTP/SAVPF", codecs.Select(codec => codec.PayloadType.ToString(CultureInfo.InvariantCulture)));
        section.Lines.Add(new SdpLine('c', "IN IP4 0.0.0.0"));
        section.AddAttribute("rtcp", "9 IN IP4 0.0.0.0");
        AddTransportAttributes(section, mid, setup, usernameFragment, password);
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
        var result = new List<RtcCodecDescription>();
        foreach (var format in section.Formats)
        {
            // A payload type is a decimal number from 0 to 127 (RFC 3551). A format with a leading zero ("00") or with other
            // characters than ASCII digits ("9\0") is not the payload type it parses to: its codec would not be a format of
            // the media description.
            if ((format.Length > 1 && format[0] == '0') || !SdpDescription.IsDecimal(format) || !byte.TryParse(format, NumberStyles.None, CultureInfo.InvariantCulture, out var payloadType) || payloadType > 127)
                continue;

            var prefix = format + " ";
            var rtpmap = section.GetAttributes("rtpmap").FirstOrDefault(value => value.StartsWith(prefix, StringComparison.Ordinal));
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

            var fmtp = section.GetAttributes("fmtp").FirstOrDefault(value => value.StartsWith(prefix, StringComparison.Ordinal))?[prefix.Length..].Trim();
            var feedback = section.GetAttributes("rtcp-fb").Where(value => value.StartsWith(prefix, StringComparison.Ordinal)).Select(value => value[prefix.Length..].Trim()).ToArray();
            if (section.Media == "audio" && channels is null)
            {
                channels = 1;
            }

            result.Add(new RtcCodecDescription(payloadType, section.Media + "/" + name, clockRate, channels, string.IsNullOrEmpty(fmtp) ? null : fmtp, feedback));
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

    private (string UsernameFragment, string Password) GetCredentialsForDescription(bool iceRestart)
    {
        var current = LocalDescriptionState is { } local ? GetFirstIceCredentials(local.Sdp) : default;
        if (iceRestart && current.UsernameFragment == LocalUsernameFragment)
        {
            (LocalUsernameFragment, LocalPassword) = CreateIceCredentials();
        }

        return (LocalUsernameFragment, LocalPassword);
    }

    private static (string? UsernameFragment, string? Password) GetFirstIceCredentials(SdpDescription description)
    {
        foreach (var section in description.Media)
        {
            if (section.Port != 0)
                return (GetIceAttribute(description, section, "ice-ufrag"), GetIceAttribute(description, section, "ice-pwd"));
        }

        return (description.GetSessionAttribute("ice-ufrag"), description.GetSessionAttribute("ice-pwd"));
    }

    /// <summary>https://www.rfc-editor.org/rfc/rfc9429#section-5.2</summary>
    private string CreateOfferSdp(bool iceRestart)
    {
        var (ufrag, password) = GetCredentialsForDescription(iceRestart);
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
        if (basis is not null)
        {
            foreach (var section in basis.Media)
            {
                var mid = GetMid(section);
                if (section.Media == "application")
                {
                    if (section.Port != 0 && mid is not null)
                    {
                        sections.Add(CreateDataSection(mid, "actpass", ufrag, password));
                        hasData = true;
                    }
                    else
                    {
                        sections.Add(CreateRejectedSection(section.Media, section.Protocol, section.Formats, mid));
                    }

                    continue;
                }

                var transceiver = mid is null ? null : _transceivers.Find(t => t.Mid == mid);
                if (transceiver is null || transceiver.Stopped || transceiver.Stopping || mid is null)
                {
                    sections.Add(CreateRejectedSection(section.Media, section.Protocol, section.Formats, mid));
                    continue;
                }

                sections.Add(CreateMediaSection(transceiver, mid, transceiver.GetOfferedCodecs(), GetOfferedHeaderExtensions(transceiver.Kind), transceiver.DirectionCore, "actpass", ufrag, password));
            }
        }

        foreach (var transceiver in _transceivers)
        {
            if (transceiver.Mid is not null || transceiver.Stopped || transceiver.Stopping)
                continue;

            var mid = transceiver.ProposedMid ??= NextMid(used);
            sections.Add(CreateMediaSection(transceiver, mid, transceiver.GetOfferedCodecs(), GetOfferedHeaderExtensions(transceiver.Kind), transceiver.DirectionCore, "actpass", ufrag, password));
        }

        if (!hasData && _dataChannels.Count > 0)
        {
            var mid = _dataMid ?? (_proposedDataMid ??= NextMid(used));
            sections.Add(CreateDataSection(mid, "actpass", ufrag, password));
        }

        AddSessionAttributes(description, sections.Where(section => section.Port != 0).Select(section => GetMid(section)!));
        description.Media.AddRange(sections);
        return description.ToString();
    }

    /// <summary>https://www.rfc-editor.org/rfc/rfc9429#section-5.3</summary>
    private string CreateAnswerSdp()
    {
        var offer = _pendingRemote!.Sdp;

        // The answer to an offer that restarts ICE (new remote credentials) restarts ICE too
        var iceRestart = _currentRemote is { } previous && GetFirstIceCredentials(previous.Sdp).UsernameFragment is { } previousUsernameFragment && GetFirstIceCredentials(offer).UsernameFragment != previousUsernameFragment;
        var (ufrag, password) = GetCredentialsForDescription(iceRestart);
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
                _ => _transport?.IsClient == false ? "passive" : "active",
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
                    description.Media.Add(CreateDataSection(mid, setup, ufrag, password));
                    accepted.Add(mid);
                }
                else
                {
                    description.Media.Add(CreateRejectedSection(section.Media, section.Protocol, section.Formats, mid));
                }

                continue;
            }

            var transceiver = section.Media is "audio" or "video" ? _transceivers.Find(t => t.Mid == mid) : null;
            var codecs = transceiver is null || transceiver.Stopped ? [] : NegotiateCodecs(transceiver, section);
            if (transceiver is null || codecs.Count == 0)
            {
                description.Media.Add(CreateRejectedSection(section.Media, section.Protocol, section.Formats, mid));
                continue;
            }

            var supportedExtensions = RtcCodecs.HeaderExtensionsFor(transceiver.Kind);
            var extensions = ParseHeaderExtensions(section).Where(extension => supportedExtensions.Contains(extension.Uri, StringComparer.Ordinal)).ToList();
            // A transceiver stopped after the offer is inactive in the answer: it is stopped by the next offer
            var direction = transceiver.Stopping ? RtcRtpTransceiverDirection.Inactive : Intersect(transceiver.DirectionCore, Reverse(GetDirection(section)));
            description.Media.Add(CreateMediaSection(transceiver, mid, codecs, extensions, direction, setup, ufrag, password));
            accepted.Add(mid);
        }

        // The BUNDLE group of the answer: the accepted media descriptions of the group of the offer
        var offeredGroup = offer.GetSessionAttributes("group").FirstOrDefault(value => value.StartsWith("BUNDLE", StringComparison.Ordinal));
        var bundle = offeredGroup is null ? [] : offeredGroup.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1).Where(accepted.Contains).ToList();
        AddSessionAttributes(description, bundle);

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
            if (type == RtcSdpType.Offer)
            {
                sdp = _lastCreatedOffer = CreateOfferSdp(_iceRestartRequested);
            }
            else
            {
                sdp = _lastCreatedAnswer = CreateAnswerSdp();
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
            Rollback(fireSignalingEvent: false);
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
            transceiver.Receiver.Source.SetRemoteSender(null);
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

    private void ValidateRemoteDescription(RtcSdpType type, SdpDescription description)
    {
        static DomException Error(string message) => new($"Failed to execute 'setRemoteDescription' on 'RTCPeerConnection': {message}", "OperationError");

        var mids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var section in description.Media)
        {
            if (GetMid(section) is { } mid && !mids.Add(mid))
                throw Error($"The mid '{mid}' is duplicated.");

            if (section.Port == 0)
                continue;

            if (GetIceAttribute(description, section, "ice-ufrag") is null || GetIceAttribute(description, section, "ice-pwd") is null)
                throw Error("A media description has no ICE credentials.");

            if (GetIceAttribute(description, section, "fingerprint") is null)
                throw Error("A media description has no DTLS fingerprint.");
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
            }
        }
    }

    private RollbackState CreateRollbackState()
    {
        var transceivers = new Dictionary<RtcRtpTransceiver, TransceiverSnapshot>();
        foreach (var transceiver in _transceivers)
        {
            transceivers[transceiver] = new TransceiverSnapshot(transceiver.Mid, transceiver.FiredDirection, [.. transceiver.Receiver.AssociatedRemoteStreams], transceiver.DirectionCore);
        }

        return new RollbackState(transceivers, _dataMid, Sctp, _transport, _iceRestartRequested);
    }

    /// <summary>https://w3c.github.io/webrtc-pc/#dfn-rollback</summary>
    private void Rollback(bool fireSignalingEvent)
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
            if (state.Transport is null && _transport is not null)
            {
                Network.OnTransportDiscarded();
                _transport = null;
            }
        }

        _rollback = null;
        _pendingLocal = null;
        _pendingRemote = null;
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
            transceiver.Receiver.Source.SetRemoteSender(null);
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

        if (fireSignalingEvent)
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
        foreach (var value in values)
        {
            var id = value.Split(' ', 2)[0];
            if (id.Length > 0 && id != "-" && !ids.Contains(id, StringComparer.Ordinal))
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
                if (transceiver is not null && !transceiver.Stopped)
                {
                    ProcessRemoteTrack(transceiver, section, receives: false, trackEvents, muted, addList, removeList);
                    transceiver.StopTransceiver();
                }

                continue;
            }

            transceiver ??= _transceivers.Find(t => t.Mid is null && t.Kind == section.Media && t.CreatedByAddTrack && !t.Stopping && !t.Stopped);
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

            if (transceiver.Stopped)
            {
                transceiver.Mid = null;
                _transceivers.Remove(transceiver);
            }
        }

        // The DTLS role: the side whose setup is active is the client
        if (_transport is not null)
        {
            var setup = answer.Media.Where(section => section.Port != 0).Select(section => GetIceAttribute(answer, section, "setup")).FirstOrDefault(value => value is not null);
            if (setup is not null)
            {
                _transport.IsClient = remote ? setup == "passive" : setup == "active";
                foreach (var channel in _dataChannels)
                {
                    channel.Id ??= AllocateDataChannelId(_transport.IsClient.Value);
                }
            }
        }
    }

    private void ApplyTransports(AppliedDescription applied, bool remote)
    {
        var description = applied.Sdp;
        if (!description.Media.Exists(section => section.Port != 0))
            return;

        if (_transport is null)
        {
            _transport = new RtcDtlsTransport(this, description.Media.Where(section => section.Port != 0).Select(GetMid).FirstOrDefault() ?? "0");
        }

        var ice = _transport.IceTransport;
        if (ice.Role == RtcIceRole.Unknown)
        {
            ice.Role = (remote, applied.Type) switch
            {
                (false, RtcSdpType.Offer) or (true, RtcSdpType.Answer or RtcSdpType.Pranswer) => RtcIceRole.Controlling,
                _ => RtcIceRole.Controlled,
            };
        }

        var (ufrag, password) = GetFirstIceCredentials(description);
        if (remote)
        {
            ice.RemoteUsernameFragment = ufrag;
            ice.RemotePassword = password;
            CanTrickleIceCandidates = description.Media.Concat([null]).Any(section => (section is null ? description.GetSessionAttribute("ice-options") : section.GetAttribute("ice-options"))?.Split(' ').Contains("trickle", StringComparer.Ordinal) ?? false);
            for (var i = 0; i < description.Media.Count; i++)
            {
                var section = description.Media[i];
                foreach (var value in section.GetAttributes("candidate"))
                {
                    var text = "candidate:" + value;
                    if (ice.RemoteCandidates.Exists(candidate => candidate.Candidate == text))
                        continue;

                    if (IceCandidateAttribute.Parse(text) is not null)
                    {
                        ice.RemoteCandidates.Add(new RtcIceCandidate(new RtcLocalIceCandidateInit { Candidate = text, SdpMid = GetMid(section), SdpMLineIndex = (ushort)i, UsernameFragment = ufrag }));
                    }
                }
            }
        }
        else
        {
            ice.LocalUsernameFragment = ufrag;
            ice.LocalPassword = password;
            if (_iceRestartRequested && applied.Type == RtcSdpType.Offer)
            {
                _iceRestartRequested = false;
            }
        }

        // The SCTP transport of the data channels
        var application = description.Media.Find(section => section.Media == "application" && section.Port != 0);
        if (application is not null)
        {
            Sctp ??= new RtcSctpTransport(this, _transport);
            if (remote)
            {
                var maxMessageSize = application.GetAttribute("max-message-size") is { } value && SdpDescription.IsDecimal(value) && double.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var size) ? size : (double?)null;
                Sctp.UpdateMaxMessageSize(maxMessageSize);
            }
        }
    }

    /// <summary>Adds a candidate of the remote peer to the remote description and to the ICE transport.</summary>
    private void AddRemoteCandidate(AppliedDescription remote, int index, RtcIceCandidateInit candidate, IceCandidateAttribute? attribute)
    {
        var media = remote.Sdp.Media;
        if (attribute is null)
        {
            // The end of the candidates
            foreach (var section in index >= 0 ? [media[index]] : media)
            {
                if (!section.HasAttribute("end-of-candidates"))
                {
                    section.AddAttribute("end-of-candidates");
                }
            }

            remote.Invalidate();
            return;
        }

        var text = candidate.Candidate.StartsWith("candidate:", StringComparison.OrdinalIgnoreCase) ? candidate.Candidate : "candidate:" + candidate.Candidate;
        var target = media[index];
        if (!target.GetAttributes("candidate").Any(value => "candidate:" + value == text))
        {
            target.Lines.Add(new SdpLine('a', text));
            remote.Invalidate();
        }

        if (_transport is { } transport && !transport.IceTransport.RemoteCandidates.Exists(c => c.Candidate == text))
        {
            transport.IceTransport.RemoteCandidates.Add(new RtcIceCandidate(new RtcLocalIceCandidateInit
            {
                Candidate = text,
                SdpMid = GetMid(target),
                SdpMLineIndex = (ushort)index,
                UsernameFragment = candidate.UsernameFragment ?? GetIceAttribute(remote.Sdp, target, "ice-ufrag"),
            }));
        }

        Network.TryConnect();
    }

    /// <summary>Adds a local candidate to the media descriptions of the local description.</summary>
    internal void AddLocalCandidateToDescription(string candidate)
    {
        if (LocalDescriptionState is not { } local)
            return;

        foreach (var section in local.Sdp.Media)
        {
            if (section.Port != 0)
            {
                var index = section.Lines.FindIndex(line => line.AttributeName is "ice-ufrag");
                section.Lines.Insert(index < 0 ? section.Lines.Count : index, new SdpLine('a', candidate));
            }
        }

        local.Invalidate();
    }

    /// <summary>The media description of the candidates: the first one that is not rejected.</summary>
    internal (string? Mid, ushort? Index) GetCandidateMediaDescription()
    {
        if (LocalDescriptionState is { } local)
        {
            for (var i = 0; i < local.Sdp.Media.Count; i++)
            {
                if (local.Sdp.Media[i].Port != 0)
                    return (GetMid(local.Sdp.Media[i]), (ushort)i);
            }
        }

        // Every media description is rejected: the candidates refer to the first one
        return (null, 0);
    }

    /// <summary>The fingerprint of the certificate of the remote peer, in its description.</summary>
    internal string? GetRemoteFingerprint()
    {
        if (RemoteDescriptionState is not { } remote)
            return null;

        foreach (var section in remote.Sdp.Media)
        {
            if (section.Port != 0 && GetIceAttribute(remote.Sdp, section, "fingerprint") is { } fingerprint)
            {
                var parts = fingerprint.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
                return parts.Length == 2 ? parts[1].Trim() : null;
            }
        }

        return null;
    }

    /// <summary>https://w3c.github.io/webrtc-pc/#dfn-check-if-negotiation-is-needed</summary>
    private bool IsNegotiationNeeded()
    {
        if (_iceRestartRequested)
            return true;

        var local = _currentLocal?.Sdp;
        var remote = _currentRemote?.Sdp;
        if (_dataChannels.Count > 0 && (local is null || !local.Media.Exists(section => section.Media == "application" && section.Port != 0)))
            return true;

        foreach (var transceiver in _transceivers)
        {
            if (transceiver.Stopping && !transceiver.Stopped && transceiver.Mid is not null)
                return true;

            if (transceiver.Stopped || transceiver.Stopping)
            {
                if (transceiver.Stopped && transceiver.Mid is { } stoppedMid && (local?.Media.Exists(section => GetMid(section) == stoppedMid && section.Port != 0) ?? false))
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
        if (Network.Peer is { } peer && !ReferenceEquals(peer, this))
        {
            peer.QueueTask(peer.UpdateMediaFlow);
        }
    }

    private void UpdateMediaFlow()
    {
        foreach (var transceiver in _transceivers)
        {
            RtcRtpSender? source = null;
            RtcRemoteMediaSource? remoteSource = null;
            if (!IsClosed && transceiver.Mid is { } remoteMid && !transceiver.Stopped && !transceiver.Stopping && Receives(transceiver.NegotiatedDirection)
                && _transport is { State: RtcDtlsTransportState.Connected } && Network.RemotePeer is { } remotePeer)
            {
                // A peer outside of the process: the media of the application
                remoteSource = remotePeer.GetMediaSource(remoteMid);
            }
            else if (!IsClosed && transceiver.Mid is { } mid && !transceiver.Stopped && !transceiver.Stopping && Receives(transceiver.NegotiatedDirection)
                && _transport is { State: RtcDtlsTransportState.Connected } && Network.Peer is { IsClosed: false } peer)
            {
                // A simulcast layer that the remote description sends as a media description of its own (its mid is the rid of the layer)
                var remote = peer._transceivers.Find(t => t.Mid == mid)
                    ?? peer._transceivers.Find(t => t.Kind == transceiver.Kind && t.Sender.Encodings.Any(encoding => encoding.Rid == mid));
                if (remote is not null && !remote.Stopped && !remote.Stopping && Sends(remote.NegotiatedDirection) && remote.Sender.IsSending)
                {
                    source = remote.Sender;
                }
            }

            var receiver = transceiver.Receiver;
            if (!ReferenceEquals(receiver.Source.RemoteSender, source) || !ReferenceEquals(receiver.Source.RemoteMediaSource, remoteSource))
            {
                if (source is not null || remoteSource is not null)
                {
                    receiver.ReceivingSince = _global.ToRelativeHighResolutionTime(_global.EventLoop.GetTimestamp());
                }

                receiver.Source.SetRemoteSender(source, remoteSource, _global.EventLoop.TimeProvider);
            }
        }
    }
}
