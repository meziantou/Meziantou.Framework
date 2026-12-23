extern alias NtpServerAssembly;

using System.Buffers.Binary;
using System.Net;
using Meziantou.Framework.Fuzzing;
using NtpServer = NtpServerAssembly::Meziantou.Framework.Ntp.NtpServer;
using NtpServerOptions = NtpServerAssembly::Meziantou.Framework.Ntp.NtpServerOptions;

namespace Meziantou.Framework.Ntp.Fuzz;

/// <summary>
/// The client accepts a reply only when it answers the request (mode, version, echoed transmit timestamp, stratum of a
/// synchronized server, no alarm) and, with a key, ends with a valid MAC. It reports a refusal for exactly the
/// Kiss-o'-Death packets that answer the request and whose code is RATE, DENY or RSTR. The server answers a request with a reply that the
/// client accepts, authenticated with the key of the request, a crypto-NAK when the MAC is not valid, or nothing. A MAC
/// written after a packet is found and verifies, and any change to the packet breaks it. The selection algorithm keeps a
/// majority of the candidates, whatever their order, and combines them into an offset within their range. The root distance
/// of a measurement covers the error of its offset, unless the clock of the server was set while it answered.
/// </summary>
public static class NtpFuzzTargets
{
    private const int HeaderSize = 48;
    private const int TransmitTimestampOffset = 40;
    private const int OriginateTimestampOffset = 24;
    private const int MaxCandidates = 16;

    /// <summary>The maximum root distance of the selection: the middle of the range of the candidates.</summary>
    private const long MaximumRootDistance = 0x8000 * 100L;

    /// <summary>The random value of the requests of the client.</summary>
    private const ulong TransmitTimestamp = 0x0123_4567_89AB_CDEF;

    private const uint RateKissCode = 0x52415445;
    private const uint DenyKissCode = 0x44454E59;
    private const uint RstrKissCode = 0x52535452;
    private const uint InitKissCode = 0x494E4954;

    private static readonly IPEndPoint ServerEndPoint = new(IPAddress.Loopback, 123);
    private static readonly DateTimeOffset RequestTime = new(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
    private static readonly DateTimeOffset DestinationTime = RequestTime.AddMilliseconds(20);

    // Whole seconds, so that the NTP timestamp of the server decodes back to the same value
    private static readonly DateTimeOffset ServerTime = new(2026, 1, 2, 3, 4, 6, TimeSpan.Zero);

    private static readonly NtpAuthenticationKey[] Keys =
    [
        new(1, NtpAuthenticationAlgorithm.AesCmac, [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15]),
        new(2, NtpAuthenticationAlgorithm.Sha1, "sha1-key"u8),
        new(3, NtpAuthenticationAlgorithm.Md5, "md5-key"u8),
    ];

    private static readonly NtpAuthenticationKey?[] ClientKeys = [null, .. Keys];

    private static readonly NtpServer OpenServer = CreateServer(requireAuthentication: false);
    private static readonly NtpServer AuthenticatedServer = CreateServer(requireAuthentication: true);

    private static readonly byte[][] Tokens =
    FuzzDictionary.Binary([
        Token(0x23), Token(0x24), Token(0x1B), Token(0x1C), Token(0xE4), Token(0x00, 0x00, 0x00, 0x00),
        Token(0x00, 0x00, 0x00, 0x01), Token(0x00, 0x00, 0x00, 0x02), Token(0x00, 0x00, 0x00, 0x03),
        Token(0x01, 0x04, 0x00, 0x1C), Token(0x02, 0x04, 0x00, 0x10), Token(0x00, 0x18), Token(0x00, 0x1C), Token(0xFF, 0xFC),
        "RATE", "DENY", "RSTR", "LOCL", "GPS",
    ]);

    /// <summary>
    /// <c>options, reply</c>: bit 0 of <c>options</c> disables the validation, the other bits pick the key of the client.
    /// The reply answers a fixed request. An accepted reply is in server mode and, unless validation is off, has
    /// version 3 or 4, has a stratum from 1 to 15, reports no alarm and echoes the transmit timestamp of the request.
    /// With a key, it ends with a valid MAC. A refusal is reported for exactly the validated Kiss-o'-Death packets whose
    /// code is RATE, DENY or RSTR.
    /// </summary>
    [FuzzTarget("ntp-client-response")]
    [FuzzSeedSource(nameof(GetClientSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void ClientResponse(byte options, ReadOnlySpan<byte> data)
    {
        var clientOptions = CreateClientOptions(options);
        var request = NtpClient.CreateRequest(clientOptions, TransmitTimestamp);

        var isAccepted = NtpClient.TryReadResponse(clientOptions, ServerEndPoint, data, request, RequestTime, DestinationTime, out var response, out var rejection, out var refusalCode);
        FuzzAssert.Equal(GetExpectedRefusalCode(clientOptions, data, request), refusalCode, "The refusal does not match the packet");

        if (!isAccepted)
        {
            FuzzAssert.False(string.IsNullOrEmpty(rejection), "A rejected reply must have a reason");
            return;
        }

        FuzzAssert.True(response is not null, "An accepted reply has no response");
        FuzzAssert.Equal(RequestTime, response.OriginateTimestamp, "The time of the request comes from the reply");
        FuzzAssert.Equal(DestinationTime, response.DestinationTimestamp, "The time of the reply comes from the reply");
        FuzzAssert.True(refusalCode is null, "A refusal was accepted");
        FuzzAssert.True(data.Length >= HeaderSize, "A reply shorter than the header was accepted");
        FuzzAssert.Equal(4, data[0] & 0x07, "A reply that is not in server mode was accepted");

        if (response.IsKissOfDeath)
        {
            FuzzAssert.Equal(TimeSpan.Zero, response.ClockOffset, "An offset was computed from the undefined timestamps of a Kiss-o'-Death packet");
            FuzzAssert.Equal(TimeSpan.Zero, response.RoundTripDelay, "A delay was computed from the undefined timestamps of a Kiss-o'-Death packet");
        }
        else
        {
            FuzzAssert.True(data.Slice(32, 8).IndexOfAnyExcept((byte)0) >= 0, "A reply without a receive timestamp was accepted");
            FuzzAssert.True(data.Slice(TransmitTimestampOffset, 8).IndexOfAnyExcept((byte)0) >= 0, "A reply without a transmit timestamp was accepted");
        }

        if (clientOptions.ValidateResponse)
        {
            FuzzAssert.True(data.Slice(OriginateTimestampOffset, 8).SequenceEqual(request.AsSpan(TransmitTimestampOffset, 8)), "A reply that does not echo the request was accepted");
            FuzzAssert.True(response.Version is NtpVersion.V3 or NtpVersion.V4, "A reply with an unsupported version was accepted");
            FuzzAssert.True(response.Stratum is >= 1 and <= 15, "A reply with the stratum of a Kiss-o'-Death packet or of an unsynchronized server, or a reserved one, was accepted");
            FuzzAssert.True(response.LeapIndicator is not NtpLeapIndicator.AlarmCondition, "A reply reporting an alarm was accepted");
        }

        if (clientOptions.AuthenticationKey is { } key)
        {
            FuzzAssert.True(NtpMac.TryGetMacOffset(data, out var macOffset) && NtpMac.Verify(key, data, macOffset), "A reply without a valid MAC was accepted");
        }

        // The computed values never throw, whatever the timestamps
        _ = response.ClockOffset;
        _ = response.RoundTripDelay;
        _ = response.ReferenceIdentifierText;
    }

    /// <summary>The code of a reply that tells the client to stop or to slow down, computed independently of the library.</summary>
    private static string? GetExpectedRefusalCode(NtpClientOptions options, ReadOnlySpan<byte> reply, ReadOnlySpan<byte> request)
    {
        if (!options.ValidateResponse || reply.Length < HeaderSize || reply[0] is not (0x1C or 0x24 or 0x5C or 0x64 or 0x9C or 0xA4 or 0xDC or 0xE4) || reply[1] is not 0)
            return null;

        if (!reply.Slice(OriginateTimestampOffset, 8).SequenceEqual(request.Slice(TransmitTimestampOffset, 8)))
            return null;

        if (options.AuthenticationKey is { } key && (!NtpMac.TryGetMacOffset(reply, out var macOffset) || !NtpMac.Verify(key, reply, macOffset)))
            return null;

        return BinaryPrimitives.ReadUInt32BigEndian(reply.Slice(12, 4)) switch
        {
            RateKissCode => "RATE",
            DenyKissCode => "DENY",
            RstrKissCode => "RSTR",
            _ => null,
        };
    }

    /// <summary>
    /// <c>options, request</c>: bit 0 of <c>options</c> requires authentication. A reply echoes the transmit timestamp of
    /// the request. It is a crypto-NAK only for a request whose MAC is not valid for any key, is authenticated with the
    /// key of the request otherwise, and is accepted by a client that sent the request with that key.
    /// </summary>
    [FuzzTarget("ntp-server-request")]
    [FuzzSeedSource(nameof(GetServerSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void ServerRequest(byte options, ReadOnlySpan<byte> data)
    {
        var requireAuthentication = (options & 1) is not 0;
        var server = requireAuthentication ? AuthenticatedServer : OpenServer;

        var reply = server.CreateResponse(data, IPAddress.Loopback, activity: null);

        // The server reuses its buffer: the reply must not depend on what the previous one left there
        Span<byte> buffer = stackalloc byte[NtpServer.MaxResponseSize];
        buffer.Fill(0xFF);
        var length = server.WriteResponse(data, addressHash: 0, activity: null, buffer);
        FuzzAssert.True(buffer[..length].SequenceEqual(reply), "The reply depends on the previous content of the buffer");
        FuzzAssert.True(buffer[length..].IndexOfAnyExcept((byte)0xFF) < 0, "The server wrote after the end of the reply");
        if (reply is null)
            return;

        FuzzAssert.True(data.Length >= HeaderSize, "A request shorter than the header was answered");
        FuzzAssert.Equal(3, data[0] & 0x07, "A request that is not in client mode was answered");
        FuzzAssert.True(((data[0] >> 3) & 0x07) is 3 or 4, "A request with an unsupported version was answered");
        FuzzAssert.Equal(4, reply[0] & 0x07, "The reply is not in server mode");
        FuzzAssert.Equal(data[0] & 0x38, reply[0] & 0x38, "The reply does not mirror the version of the request");
        FuzzAssert.True(reply.AsSpan(OriginateTimestampOffset, 8).SequenceEqual(data.Slice(TransmitTimestampOffset, 8)), "The reply does not echo the transmit timestamp of the request");
        FuzzAssert.True(NtpMac.TryGetMacOffset(data, out var macOffset), "A request with malformed extension fields was answered");

        var requestMacSize = data.Length - macOffset;
        NtpAuthenticationKey? key = null;
        if (requestMacSize is 0)
        {
            FuzzAssert.False(requireAuthentication, "An unauthenticated request was answered while authentication is required");
            FuzzAssert.Equal(HeaderSize, reply.Length, "The reply to an unauthenticated request has a MAC");
        }
        else
        {
            FuzzAssert.True(requestMacSize is not 4, "A request ending with a crypto-NAK was answered");
            var keyId = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(macOffset, 4));
            key = Array.Find(Keys, k => k.KeyId == keyId);
            if (key is null || !NtpMac.Verify(key, data, macOffset))
            {
                FuzzAssert.Equal(HeaderSize + 4, reply.Length, "A request with an invalid MAC did not get a crypto-NAK");
                FuzzAssert.Equal(0u, BinaryPrimitives.ReadUInt32BigEndian(reply.AsSpan(HeaderSize)), "A crypto-NAK has a key identifier");
                FuzzAssert.True(reply.AsSpan(32, 16).IndexOfAnyExcept((byte)0) < 0, "A crypto-NAK carries the time");
                return;
            }

            FuzzAssert.Equal(HeaderSize + NtpMac.GetMacSize(key), reply.Length, "The reply to an authenticated request has no MAC");
            FuzzAssert.True(NtpMac.Verify(key, reply, HeaderSize), "The MAC of the reply is not valid");
        }

        FuzzAssert.True(reply[1] is >= 1 and <= 15, "The stratum of a reply that carries the time is not the one of a synchronized server");

        // A request without a transmit timestamp gets a reply without an originate timestamp, which the client rejects
        if (data.Slice(TransmitTimestampOffset, 8).IndexOfAnyExcept((byte)0) < 0)
            return;

        var clientOptions = new NtpClientOptions { AuthenticationKey = key };
        FuzzAssert.True(NtpClient.TryReadResponse(clientOptions, ServerEndPoint, reply, data, RequestTime, DestinationTime, out var response, out var rejection, out _), "The client rejects the reply of the server: " + rejection);
        FuzzAssert.Equal(ServerTime, response.TransmitTimestamp, "The reply does not carry the time of the server");
    }

    /// <summary>
    /// <c>options, packet</c>: <c>options</c> picks a key. The MAC of a packet is found after its extension fields; a MAC
    /// written after a packet without one is found there and verifies, and flipping any bit breaks it.
    /// </summary>
    [FuzzTarget("ntp-mac")]
    [FuzzSeedSource(nameof(GetMacSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Mac(byte options, byte flip, ReadOnlySpan<byte> data)
    {
        var key = FuzzReader.Pick(Keys, options);

        if (!NtpMac.TryGetMacOffset(data, out var macOffset))
            return;

        FuzzAssert.True(macOffset >= HeaderSize && macOffset <= data.Length, "The MAC offset is out of the packet");
        FuzzAssert.True((data.Length - macOffset) is 0 or 4 or 20 or 24, "What follows the extension fields is not a MAC");
        if (data.Length != macOffset)
            return;

        var packet = new byte[data.Length + NtpMac.GetMacSize(key)];
        data.CopyTo(packet);
        NtpMac.Write(key, packet, data.Length);

        FuzzAssert.True(NtpMac.TryGetMacOffset(packet, out var writtenOffset), "A packet with a MAC is malformed");
        FuzzAssert.Equal(data.Length, writtenOffset, "The MAC is not found where it was written");
        FuzzAssert.True(NtpMac.Verify(key, packet, writtenOffset), "The MAC does not verify");

        var index = (int)((uint)(flip * 2654435761) % (uint)packet.Length);
        packet[index] ^= (byte)(1 << (flip & 7));
        FuzzAssert.False(NtpMac.Verify(key, packet, writtenOffset), $"The MAC still verifies after flipping a bit of byte {index}");
    }

    /// <summary>
    /// Up to 16 candidates of 4 bytes: a signed offset and a root distance. A selection keeps more than half of the
    /// candidates whose root distance is not above the maximum, all of which intersect its bounds, does not depend on the
    /// order of the candidates, and combines them into an offset within the range of their offsets. A single candidate is
    /// always selected. Without the candidates above the maximum, the result is the same.
    /// </summary>
    [FuzzTarget("ntp-clock-selection")]
    [FuzzSeedSource(nameof(GetSelectionSeeds))]
    internal static void ClockSelection(ReadOnlySpan<byte> data)
    {
        var count = Math.Min(data.Length / 4, MaxCandidates);
        var offsets = new long[count];
        var rootDistances = new long[count];
        for (var i = 0; i < count; i++)
        {
            offsets[i] = BinaryPrimitives.ReadInt16BigEndian(data.Slice(i * 4, 2)) * 1000L;
            rootDistances[i] = BinaryPrimitives.ReadUInt16BigEndian(data.Slice((i * 4) + 2, 2)) * 100L;
        }

        var selected = new bool[count];
        var isSelected = NtpClockSelection.TrySelect(offsets, rootDistances, MaximumRootDistance, selected, out var low, out var high);

        var voters = Enumerable.Range(0, count).Where(i => rootDistances[i] <= MaximumRootDistance).ToArray();
        var voterSelected = new bool[voters.Length];
        var isVoterSelected = NtpClockSelection.TrySelect(voters.Select(i => offsets[i]).ToArray(), voters.Select(i => rootDistances[i]).ToArray(), long.MaxValue, voterSelected, out var voterLow, out var voterHigh);
        FuzzAssert.Equal(isVoterSelected, isSelected, "A candidate above the maximum root distance changes the selection");
        FuzzAssert.Equal(voterLow, low, "A candidate above the maximum root distance changes the lower bound");
        FuzzAssert.Equal(voterHigh, high, "A candidate above the maximum root distance changes the upper bound");
        FuzzAssert.True(voters.Where((_, i) => voterSelected[i]).SequenceEqual(Enumerable.Range(0, count).Where(i => selected[i])), "A candidate above the maximum root distance changes the selected candidates");

        if (voters.Length is 0)
        {
            FuzzAssert.False(isSelected, "An empty list has a selection");
            return;
        }

        if (voters.Length is 1)
        {
            FuzzAssert.True(isSelected && selected[voters[0]], "A single candidate is not selected");
        }

        var reversedSelected = new bool[count];
        var isReversedSelected = NtpClockSelection.TrySelect(Enumerable.Reverse(offsets).ToArray(), Enumerable.Reverse(rootDistances).ToArray(), MaximumRootDistance, reversedSelected, out var reversedLow, out var reversedHigh);
        FuzzAssert.Equal(isSelected, isReversedSelected, "The selection depends on the order of the candidates");
        if (!isSelected)
            return;

        FuzzAssert.Equal(low, reversedLow, "The lower bound depends on the order of the candidates");
        FuzzAssert.Equal(high, reversedHigh, "The upper bound depends on the order of the candidates");
        FuzzAssert.True(Enumerable.Reverse(reversedSelected).SequenceEqual(selected), "The selected candidates depend on their order");
        FuzzAssert.True(low <= high, "The bounds are reversed");

        var selectedCount = 0;
        var minOffset = long.MaxValue;
        var maxOffset = long.MinValue;
        for (var i = 0; i < count; i++)
        {
            if (!selected[i])
                continue;

            selectedCount++;
            minOffset = Math.Min(minOffset, offsets[i]);
            maxOffset = Math.Max(maxOffset, offsets[i]);
            FuzzAssert.True(offsets[i] - rootDistances[i] <= high && offsets[i] + rootDistances[i] >= low, "A selected candidate does not intersect the bounds");
        }

        FuzzAssert.True(selectedCount * 2 > voters.Length, "The selection is not a majority");

        var (offset, jitter) = NtpClockSelection.Combine(offsets, rootDistances, selected);
        FuzzAssert.True(offset >= minOffset && offset <= maxOffset, "The combined offset is out of the range of the selected offsets");
        FuzzAssert.True(jitter >= 0 && jitter <= maxOffset - minOffset, "The jitter is out of range");
    }

    /// <summary>
    /// The precision of the server, the offset of its clock in milliseconds, then up to 8 samples of 10 bytes: the time the
    /// request and the reply spend on the network, the time the server takes, all in microseconds, and how much its clock is
    /// set forward or backward while it answers, in milliseconds. A sample is discarded only when the clock moved, and always
    /// when it moved forward by more than the round trip. When the clock did not move, the error of the offset of the
    /// measurement is within its root distance, and the best sample has the shortest delay.
    /// </summary>
    [FuzzTarget("ntp-server-measurement")]
    [FuzzSeedSource(nameof(GetMeasurementSeeds))]
    internal static void ServerMeasurement(sbyte precision, short offset, ReadOnlySpan<byte> data)
    {
        const int SampleSize = 10;
        const int MaxSamples = 8;

        var options = new NtpClientOptions();
        var request = NtpClient.CreateRequest(options, TransmitTimestamp);
        var clockOffset = TimeSpan.FromMilliseconds(offset);

        List<NtpResponse> samples = [];
        var isClockStable = true;
        for (var i = 0; i < Math.Min(data.Length / SampleSize, MaxSamples); i++)
        {
            var sample = data.Slice(i * SampleSize, SampleSize);
            var outbound = TimeSpan.FromMicroseconds(BinaryPrimitives.ReadUInt16BigEndian(sample));
            var processing = TimeSpan.FromMicroseconds(BinaryPrimitives.ReadUInt16BigEndian(sample[2..]));
            var inbound = TimeSpan.FromMicroseconds(BinaryPrimitives.ReadUInt16BigEndian(sample[4..]));
            var step = TimeSpan.FromMilliseconds(BinaryPrimitives.ReadInt32BigEndian(sample[6..]));

            var reply = BuildReply(request);
            reply[3] = unchecked((byte)precision);
            NtpTimestamp.Encode(RequestTime + clockOffset + outbound, reply.AsSpan(32));
            NtpTimestamp.Encode(RequestTime + clockOffset + outbound + processing + step, reply.AsSpan(TransmitTimestampOffset));

            FuzzAssert.True(NtpClient.TryReadResponse(options, ServerEndPoint, reply, request, RequestTime, RequestTime + outbound + processing + inbound, out var response, out var rejection, out _), "The reply is rejected: " + rejection);

            var isValid = NtpServerMeasurement.HasValidDelay(response);
            FuzzAssert.True(isValid || step > TimeSpan.Zero, "A sample is discarded while the clock of the server did not move forward");

            // The precision of the server is a power of 2 in seconds: ignore the values that tolerate any step
            var tolerance = TimeSpan.FromSeconds(Math.ScaleB(1, Math.Min((int)precision, 16))) + TimeSpan.FromMicroseconds(2);
            FuzzAssert.True(!isValid || step <= outbound + inbound + tolerance, "A sample with a negative delay is kept");
            if (!isValid)
                continue;

            samples.Add(response);
            isClockStable &= step == TimeSpan.Zero;
        }

        if (samples.Count is 0)
            return;

        var measurement = new NtpServerMeasurement(new NtpClient("127.0.0.1"), samples, []);
        FuzzAssert.True(samples.Contains(measurement.BestSample), "The best sample is not one of the samples");
        FuzzAssert.True(measurement.RootDistance >= TimeSpan.Zero, "The root distance is negative");
        FuzzAssert.True(measurement.Jitter >= TimeSpan.Zero, "The jitter is negative");
        foreach (var sample in samples)
        {
            FuzzAssert.True(sample.RoundTripDelay <= TimeSpan.Zero || measurement.RoundTripDelay <= sample.RoundTripDelay, "The best sample does not have the shortest delay");
        }

        if (isClockStable)
        {
            // The conversions of the timestamps truncate them to 100 nanoseconds
            var error = (measurement.ClockOffset - clockOffset).Duration();
            FuzzAssert.True(error <= measurement.RootDistance + TimeSpan.FromTicks(4), $"The error of the offset, {error}, exceeds the root distance, {measurement.RootDistance}");
        }
    }

    /// <summary>
    /// A duration written in the short format of NTP is read back with a precision of 2^-16 second, or is the bound of the
    /// format when it is out of its range, from 0 to about 18 hours and 12 minutes.
    /// </summary>
    [FuzzTarget("ntp-short-format")]
    [FuzzSeedSource(nameof(GetShortFormatSeeds))]
    internal static void ShortFormat(long ticks)
    {
        Span<byte> buffer = stackalloc byte[4];
        NtpTimestamp.EncodeShortFormat(TimeSpan.FromTicks(ticks), buffer);
        var decoded = NtpTimestamp.DecodeShortFormat(buffer).Ticks;

        const long MaxTicks = 65_536 * TimeSpan.TicksPerSecond;
        const long Resolution = (TimeSpan.TicksPerSecond / 65_536) + 2;
        var expected = Math.Clamp(ticks, 0, MaxTicks);
        FuzzAssert.True(decoded <= expected && expected - decoded <= Resolution, $"{ticks} ticks are read back as {decoded}");
    }

    private static NtpClientOptions CreateClientOptions(byte options) => new()
    {
        ValidateResponse = (options & 1) is 0,
        AuthenticationKey = FuzzReader.Pick(ClientKeys, (byte)(options >> 1)),
    };

    private static NtpServer CreateServer(bool requireAuthentication)
    {
        var options = new NtpServerOptions
        {
            TimeProvider = new FixedTimeProvider(ServerTime),
            MaxRequestsPerSecond = 0,
            RequireAuthentication = requireAuthentication,
        };

        foreach (var key in Keys)
        {
            options.AuthenticationKeys.Add(key);
        }

        return new NtpServer(options);
    }

    /// <summary>A token made of bytes, as <see cref="FuzzText.Encode"/> writes them back.</summary>
    private static string Token(params byte[] bytes) => FuzzDictionary.Bytes(bytes);

    private static IEnumerable<(string Name, byte[] Data)> GetClientSeeds()
    {
        for (var options = 0; options < ClientKeys.Length * 2; options++)
        {
            var clientOptions = CreateClientOptions((byte)options);
            var request = NtpClient.CreateRequest(clientOptions, TransmitTimestamp);
            var key = clientOptions.AuthenticationKey;

            yield return Seed($"valid-{options}", options, Sign(BuildReply(request), key));
            yield return Seed($"kiss-of-death-{options}", options, Sign(BuildReply(request, stratum: 0, referenceIdentifier: RateKissCode), key));
            yield return Seed($"kiss-of-death-no-timestamps-{options}", options, Sign(BuildKissOfDeath(request, RateKissCode), key));
            yield return Seed($"kiss-of-death-deny-{options}", options, Sign(BuildKissOfDeath(request, DenyKissCode), key));
            yield return Seed($"kiss-of-death-rstr-{options}", options, Sign(BuildKissOfDeath(request, RstrKissCode), key));
            yield return Seed($"kiss-of-death-init-{options}", options, Sign(BuildKissOfDeath(request, InitKissCode), key));
            yield return Seed($"kiss-of-death-no-code-{options}", options, Sign(BuildKissOfDeath(request, 0), key));
            yield return Seed($"kiss-of-death-no-echo-{options}", options, Sign(BuildKissOfDeath(request, RateKissCode, echo: false), key));
            yield return Seed($"stratum-1-{options}", options, Sign(BuildReply(request, stratum: 1), key));
            yield return Seed($"stratum-15-{options}", options, Sign(BuildReply(request, stratum: 15), key));
            yield return Seed($"stratum-16-{options}", options, Sign(BuildReply(request, stratum: 16), key));
            yield return Seed($"stratum-255-{options}", options, Sign(BuildReply(request, stratum: 255), key));
            yield return Seed($"alarm-{options}", options, Sign(BuildReply(request, leapIndicator: 3), key));
            yield return Seed($"client-mode-{options}", options, Sign(BuildReply(request, mode: 3), key));
            yield return Seed($"version-7-{options}", options, Sign(BuildReply(request, version: 7), key));
            yield return Seed($"no-echo-{options}", options, Sign(BuildReply(request, echo: false), key));
            yield return Seed($"version-3-{options}", options, Sign(BuildReply(request, version: 3), key));
            yield return Seed($"truncated-{options}", options, BuildReply(request)[..20]);
            yield return Seed($"crypto-nak-{options}", options, [.. BuildReply(request), 0, 0, 0, 0]);
            yield return Seed($"extension-field-{options}", options, Sign([.. BuildReply(request), .. ExtensionField(28)], key));
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetServerSeeds()
    {
        foreach (var options in new[] { 0, 1 })
        {
            yield return Seed($"v4-{options}", options, BuildRequest(4));
            yield return Seed($"v3-{options}", options, BuildRequest(3));
            yield return Seed($"server-mode-{options}", options, BuildRequest(4, mode: 4));
            yield return Seed($"version-5-{options}", options, BuildRequest(5));
            yield return Seed($"no-transmit-timestamp-{options}", options, BuildRequest(4, transmit: false));
            yield return Seed($"truncated-{options}", options, BuildRequest(4)[..30]);
            yield return Seed($"extension-field-{options}", options, [.. BuildRequest(4), .. ExtensionField(28)]);
            yield return Seed($"crypto-nak-{options}", options, [.. BuildRequest(4), 0, 0, 0, 0]);
            foreach (var key in Keys)
            {
                yield return Seed($"key-{key.KeyId}-{options}", options, Sign(BuildRequest(4), key));
                yield return Seed($"key-{key.KeyId}-extension-field-{options}", options, Sign([.. BuildRequest(4), .. ExtensionField(28)], key));

                var tampered = Sign(BuildRequest(4), key);
                tampered[^1] ^= 1;
                yield return Seed($"key-{key.KeyId}-tampered-{options}", options, tampered);

                var unknownKey = Sign(BuildRequest(4), key);
                unknownKey[HeaderSize + 3] = 9;
                yield return Seed($"key-{key.KeyId}-unknown-{options}", options, unknownKey);
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetMacSeeds()
    {
        for (var options = 0; options < Keys.Length; options++)
        {
            yield return Seed($"header-{options}", [(byte)options, 0x5A], BuildRequest(4));
            yield return Seed($"extension-field-{options}", [(byte)options, 0x13], [.. BuildRequest(4), .. ExtensionField(28)]);
            yield return Seed($"extension-fields-{options}", [(byte)options, 0xC1], [.. BuildRequest(4), .. ExtensionField(16), .. ExtensionField(32)]);
            yield return Seed($"signed-{options}", [(byte)options, 0x07], Sign(BuildRequest(4), Keys[options]));
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSelectionSeeds()
    {
        yield return ("single", Candidates((0, 10)));
        yield return ("agreeing", Candidates((100, 50), (110, 50), (95, 50)));
        yield return ("one-falseticker", Candidates((100, 50), (110, 50), (95, 50), (20000, 50)));
        yield return ("no-majority", Candidates((0, 10), (1000, 10)));
        yield return ("touching", Candidates((0, 10), (20, 10), (40, 10)));
        yield return ("nested", Candidates((0, 1000), (0, 1), (900, 100)));
        yield return ("zero-distances", Candidates((5, 0), (5, 0), (6, 0)));
        yield return ("above-maximum-completes-a-majority", Candidates((0, 10), (1000, 10), (400, 65000)));
        yield return ("above-maximum-and-majority", Candidates((0, 10), (0, 10), (30000, 65000), (30000, 65000)));
        yield return ("all-above-maximum", Candidates((0, 65000), (0, 65000)));
    }

    private static IEnumerable<(string Name, byte[] Data)> GetMeasurementSeeds()
    {
        yield return ("one-sample", Measurement(-20, 0, (100, 10, 100, 0)));
        yield return ("symmetric", Measurement(-20, 250, (100, 10, 100, 0), (300, 10, 300, 0), (50, 10, 50, 0)));
        yield return ("asymmetric", Measurement(-20, -250, (100, 10, 60000, 0), (60000, 10, 100, 0)));
        yield return ("no-delay", Measurement(-20, 0, (0, 0, 0, 0), (0, 0, 0, 0)));
        yield return ("clock-set-forward", Measurement(-20, 0, (100, 10, 100, 0), (100, 10, 100, 0), (100, 10, 100, 3_600_000)));
        yield return ("clock-set-backward", Measurement(-20, 0, (100, 10, 100, 0), (100, 10, 100, -3_600_000)));
        yield return ("only-negative-delay", Measurement(-20, 0, (100, 10, 100, 3_600_000)));
        yield return ("coarse-clock", Measurement(-6, 0, (100, 10, 100, 1), (100, 10, 100, 100)));
        yield return ("bogus-precision", Measurement(127, 0, (100, 10, 100, 3_600_000)));
    }

    private static IEnumerable<(string Name, byte[] Data)> GetShortFormatSeeds()
    {
        foreach (var ticks in new[] { long.MinValue, -1, 0, 1, TimeSpan.TicksPerSecond, (65_536 * TimeSpan.TicksPerSecond) - 1, 65_536 * TimeSpan.TicksPerSecond, 163 * TimeSpan.TicksPerDay, 200 * TimeSpan.TicksPerDay, long.MaxValue })
        {
            yield return (ticks.ToString(System.Globalization.CultureInfo.InvariantCulture), BitConverter.GetBytes(ticks));
        }
    }

    private static byte[] Measurement(sbyte precision, short offset, params (ushort Outbound, ushort Processing, ushort Inbound, int Step)[] samples)
    {
        var buffer = new byte[3 + (samples.Length * 10)];
        buffer[0] = unchecked((byte)precision);
        BitConverter.TryWriteBytes(buffer.AsSpan(1), offset);
        for (var i = 0; i < samples.Length; i++)
        {
            var sample = buffer.AsSpan(3 + (i * 10));
            BinaryPrimitives.WriteUInt16BigEndian(sample, samples[i].Outbound);
            BinaryPrimitives.WriteUInt16BigEndian(sample[2..], samples[i].Processing);
            BinaryPrimitives.WriteUInt16BigEndian(sample[4..], samples[i].Inbound);
            BinaryPrimitives.WriteInt32BigEndian(sample[6..], samples[i].Step);
        }

        return buffer;
    }

    private static (string Name, byte[] Data) Seed(string name, int options, byte[] data) => (name, (byte[])[(byte)options, .. data]);

    private static (string Name, byte[] Data) Seed(string name, byte[] prefix, byte[] data) => (name, (byte[])[.. prefix, .. data]);

    private static byte[] Candidates(params (short Offset, ushort RootDistance)[] candidates)
    {
        var buffer = new byte[candidates.Length * 4];
        for (var i = 0; i < candidates.Length; i++)
        {
            BinaryPrimitives.WriteInt16BigEndian(buffer.AsSpan(i * 4), candidates[i].Offset);
            BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan((i * 4) + 2), candidates[i].RootDistance);
        }

        return buffer;
    }

    private static byte[] BuildRequest(int version, int mode = 3, bool transmit = true)
    {
        var buffer = new byte[HeaderSize];
        buffer[0] = (byte)((version << 3) | mode);
        if (transmit)
        {
            NtpTimestamp.Encode(RequestTime, buffer.AsSpan(TransmitTimestampOffset));
        }

        return buffer;
    }

    private static byte[] BuildReply(byte[] request, byte stratum = 2, int version = 4, int mode = 4, int leapIndicator = 0, bool echo = true, uint referenceIdentifier = 0)
    {
        var buffer = new byte[HeaderSize];
        buffer[0] = (byte)((leapIndicator << 6) | (version << 3) | mode);
        buffer[1] = stratum;
        buffer[3] = unchecked((byte)-20);
        BinaryPrimitives.WriteUInt32BigEndian(buffer.AsSpan(12), referenceIdentifier);
        if (echo)
        {
            request.AsSpan(TransmitTimestampOffset, 8).CopyTo(buffer.AsSpan(OriginateTimestampOffset));
        }
        else
        {
            NtpTimestamp.Encode(ServerTime, buffer.AsSpan(OriginateTimestampOffset));
        }

        NtpTimestamp.Encode(ServerTime, buffer.AsSpan(16));
        NtpTimestamp.Encode(ServerTime, buffer.AsSpan(32));
        NtpTimestamp.Encode(ServerTime, buffer.AsSpan(TransmitTimestampOffset));
        return buffer;
    }

    /// <summary>A Kiss-o'-Death packet without receive and transmit timestamps, reporting an alarm as ntpd does.</summary>
    private static byte[] BuildKissOfDeath(byte[] request, uint code, bool echo = true)
    {
        var buffer = BuildReply(request, stratum: 0, leapIndicator: 3, echo: echo, referenceIdentifier: code);
        buffer.AsSpan(16, 8).Clear();
        buffer.AsSpan(32, 16).Clear();
        return buffer;
    }

    private static byte[] ExtensionField(int length)
    {
        var buffer = new byte[length];
        BinaryPrimitives.WriteUInt16BigEndian(buffer, 0x0104);
        BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(2), (ushort)length);
        return buffer;
    }

    private static byte[] Sign(byte[] packet, NtpAuthenticationKey? key)
    {
        if (key is null)
            return packet;

        var buffer = new byte[packet.Length + NtpMac.GetMacSize(key)];
        packet.CopyTo(buffer, 0);
        NtpMac.Write(key, buffer, packet.Length);
        return buffer;
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
