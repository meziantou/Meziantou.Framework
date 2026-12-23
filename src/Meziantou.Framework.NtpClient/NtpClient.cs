using System.Buffers.Binary;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace Meziantou.Framework.Ntp;

/// <summary>
/// An NTP client for querying NTP servers to retrieve accurate network time.
/// Supports NTPv3 and NTPv4.
/// </summary>
/// <remarks>
/// Responses are validated as described on <see cref="NtpClientOptions.ValidateResponse"/>. They are
/// authenticated only when <see cref="NtpClientOptions.AuthenticationKey"/> is set: otherwise, an
/// attacker who can inject packets on the path to the server can still control the reported time.
/// </remarks>
public sealed class NtpClient
{
    /// <summary>
    /// How much more than the elapsed time the local clock can advance during a query. The operating system adjusts the clock
    /// by much less than that during the few seconds of a query, unless it sets it.
    /// </summary>
    private static readonly TimeSpan MaximumClockAdjustment = TimeSpan.FromMilliseconds(100);

    private readonly string _server;
    private readonly NtpClientOptions _options;

    /// <summary>
    /// Initializes a new instance of the <see cref="NtpClient"/> class using default options (NTPv4, port 123).
    /// </summary>
    /// <param name="server">The NTP server hostname or IP address.</param>
    public NtpClient(string server)
        : this(server, options: null)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="NtpClient"/> class.
    /// </summary>
    /// <param name="server">The NTP server hostname or IP address.</param>
    /// <param name="options">Optional configuration options.</param>
    public NtpClient(string server, NtpClientOptions? options)
    {
        ArgumentNullException.ThrowIfNull(server);

        _server = server;
        _options = options ?? NtpClientOptions.Default;
    }

    /// <summary>Gets the host name or the IP address of the server.</summary>
    public string Server => _server;

    /// <summary>Gets the clock and the elapsed time of the queries, that the tests replace. The timeouts do not use it.</summary>
    internal TimeProvider TimeProvider { get; init; } = TimeProvider.System;

    /// <summary>Queries the NTP server and returns the time response.</summary>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The NTP response containing timestamps and computed offset/delay.</returns>
    /// <exception cref="TimeoutException">Every resolved address timed out.</exception>
    /// <exception cref="NtpKissOfDeathException">Every resolved address refused the query. Do not query the server again immediately.</exception>
    /// <exception cref="AggregateException">Every resolved address failed, for differing reasons.</exception>
    public Task<NtpResponse> QueryAsync(CancellationToken cancellationToken = default)
    {
        return QueryCoreAsync(measurement: null, cancellationToken);
    }

    /// <param name="measurement">
    /// The state of the measurement the query is part of, or <see langword="null"/>. A Kiss-o'-Death packet is never a
    /// sample, so it is an error in a measurement even when <see cref="NtpClientOptions.ValidateResponse"/> is disabled.
    /// </param>
    /// <param name="cancellationToken">A cancellation token.</param>
    private async Task<NtpResponse> QueryCoreAsync(MeasurementState? measurement, CancellationToken cancellationToken)
    {
        using var activity = NtpTelemetry.ActivitySource.StartActivity("ntp.query");
        activity?.SetTag("ntp.server", _server);
        activity?.SetTag("ntp.version", (int)_options.Version);

        try
        {
            var endpoints = measurement?.EndPoints ?? await ResolveEndpointsAsync(cancellationToken).ConfigureAwait(false);
            measurement?.EndPoints = endpoints;

            List<Exception> exceptions = [];
            foreach (var endpoint in endpoints)
            {
                if (measurement is not null && measurement.Refusals.TryGetValue(endpoint, out var previousRefusal))
                {
                    exceptions.Add(previousRefusal);
                    continue;
                }

                try
                {
                    var response = await QueryEndpointAsync(endpoint, activity, cancellationToken).ConfigureAwait(false);
                    if (measurement is not null && response.IsKissOfDeath)
                        throw new NtpKissOfDeathException(endpoint, response.KissCode);

                    activity?.SetTag("ntp.stratum", response.Stratum);
                    activity?.SetTag("ntp.address_family", endpoint.AddressFamily.ToString());
                    activity?.SetStatus(ActivityStatusCode.Ok);

                    return response;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    exceptions.Add(ex);

                    if (ex is NtpKissOfDeathException { IsRefusal: true } refusal)
                    {
                        measurement?.Refusals.Add(endpoint, refusal);
                    }
                }
            }

            throw CreateFailureException(exceptions);
        }
        catch (Exception ex)
        {
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            throw;
        }
    }

    /// <summary>
    /// Queries the NTP server several times and keeps the sample with the shortest round-trip delay, whose offset is
    /// the most accurate, as the clock filter of RFC 5905 does.
    /// </summary>
    /// <param name="options">The number of samples and the delay between them. Default is 4 samples, 2 seconds apart.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The samples, the best one, and the jitter and root distance of the measurement.</returns>
    /// <remarks>
    /// <para>
    /// The host name is resolved once, and all the samples come from the first address that gives one: the addresses of a
    /// name can be different machines, whose clocks cannot be compared. When this address stops answering, its queries are
    /// errors. <see cref="NtpResponse.EndPoint"/> tells which address answered.
    /// </para>
    /// <para>
    /// An address that refuses a query (<see cref="NtpKissOfDeathException"/>) is not queried again. The measurement ends
    /// when the address that gives the samples, or every address of the server, refused, with the samples it already has.
    /// </para>
    /// <para>
    /// A reply whose round-trip delay is negative, because the clock of the server was set while it answered, is an error
    /// (<see cref="InvalidDataException"/>), not a sample.
    /// </para>
    /// </remarks>
    /// <exception cref="TimeoutException">No query got a valid reply in time.</exception>
    /// <exception cref="NtpKissOfDeathException">The server refused the first query. Do not query it again immediately.</exception>
    /// <exception cref="AggregateException">No query got a valid reply, for differing reasons.</exception>
    public async Task<NtpServerMeasurement> MeasureAsync(NtpMeasurementOptions? options = null, CancellationToken cancellationToken = default)
    {
        options ??= NtpMeasurementOptions.Default;
        var sampleCount = options.SampleCount;
        var sampleInterval = options.SampleInterval;

        List<NtpResponse> samples = [];
        List<Exception> errors = [];
        var state = new MeasurementState();
        for (var i = 0; i < sampleCount; i++)
        {
            if (i > 0 && sampleInterval > TimeSpan.Zero)
            {
                await Task.Delay(sampleInterval, cancellationToken).ConfigureAwait(false);
            }

            try
            {
                var sample = await QueryCoreAsync(state, cancellationToken).ConfigureAwait(false);
                if (!NtpServerMeasurement.HasValidDelay(sample))
                    throw new InvalidDataException($"The reply of the NTP server '{sample.EndPoint}' was discarded because its round-trip delay is negative ({sample.RoundTripDelay}): the clock of the server was set while it answered.");

                samples.Add(sample);

                // The clock filter compares the samples of one clock: do not query another address from now on
                state.EndPoints = [sample.EndPoint];
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                errors.Add(ex);

                // Every address refused: RFC 5905 section 7.4 requires to stop (DENY, RSTR) or to slow down (RATE)
                if (ex is NtpKissOfDeathException { IsRefusal: true })
                    break;
            }
        }

        if (samples.Count is 0)
            throw CreateFailureException(errors, $"None of the {errors.Count} queries to NTP server '{_server}' got a valid reply");

        return new NtpServerMeasurement(this, samples, errors);
    }

    /// <summary>
    /// Queries several NTP servers, discards the ones whose time disagrees with the majority, and combines the others, as
    /// the selection and combine algorithms of RFC 5905 do.
    /// </summary>
    /// <param name="clients">
    /// One client per server, each with its own options. Query at least 3 servers, so that a majority can outvote one
    /// that is wrong, and do not query the same server twice: each client is one vote.
    /// </param>
    /// <param name="options">The number of samples per server and the delay between them. Default is 4 samples, 2 seconds apart.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The combined clock offset, its bounds, and the measurement of each server.</returns>
    /// <remarks>
    /// The servers are queried concurrently. A server that does not answer is listed in <see cref="NtpClockMeasurement.FailedServers"/>.
    /// A server whose root distance exceeds <see cref="NtpMeasurementOptions.MaximumRootDistance"/> is not a vote, and is
    /// listed in <see cref="NtpClockMeasurement.RejectedServers"/>.
    /// </remarks>
    /// <exception cref="ArgumentException"><paramref name="clients"/> is empty or contains <see langword="null"/>.</exception>
    /// <exception cref="TimeoutException">No server gave a valid reply in time.</exception>
    /// <exception cref="AggregateException">No server gave a valid reply, for differing reasons.</exception>
    /// <exception cref="NtpClockSelectionException">Servers answered, but no majority of them agrees on the time, or none is accurate enough to vote.</exception>
    public static async Task<NtpClockMeasurement> MeasureAsync(IEnumerable<NtpClient> clients, NtpMeasurementOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(clients);

        var maximumRootDistance = (options ?? NtpMeasurementOptions.Default).MaximumRootDistance;

        List<NtpClient> clientList = [];
        foreach (var client in clients)
        {
            if (client is null)
                throw new ArgumentException("The list of clients cannot contain null.", nameof(clients));

            // The same instance twice would give its server two votes
            if (!clientList.Contains(client))
            {
                clientList.Add(client);
            }
        }

        if (clientList.Count is 0)
            throw new ArgumentException("The list of clients cannot be empty.", nameof(clients));

        var tasks = clientList.ConvertAll(client => client.MeasureAsync(options, cancellationToken));
        try
        {
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Each failure is read from its task below
        }

        // A server that failed before the caller canceled makes Task.WhenAll throw its fault instead of the cancellation
        cancellationToken.ThrowIfCancellationRequested();

        List<NtpServerMeasurement> measurements = [];
        var failedServers = new Dictionary<NtpClient, Exception>();
        for (var i = 0; i < tasks.Count; i++)
        {
            var task = tasks[i];
            if (task.IsCompletedSuccessfully)
            {
                measurements.Add(task.Result);
            }
            else
            {
                failedServers.Add(clientList[i], task.Exception?.InnerExceptions is [var single] ? single : (Exception?)task.Exception ?? new OperationCanceledException());
            }
        }

        if (measurements.Count is 0)
            throw CreateFailureException([.. failedServers.Values], "None of the NTP servers gave a valid reply");

        var offsets = new long[measurements.Count];
        var rootDistances = new long[measurements.Count];
        for (var i = 0; i < measurements.Count; i++)
        {
            offsets[i] = measurements[i].ClockOffset.Ticks;
            rootDistances[i] = measurements[i].RootDistance.Ticks;
        }

        var selected = new bool[measurements.Count];
        if (!NtpClockSelection.TrySelect(offsets, rootDistances, maximumRootDistance.Ticks, selected, out var low, out var high))
        {
            var voterCount = rootDistances.Count(rootDistance => rootDistance <= maximumRootDistance.Ticks);
            var message = voterCount == measurements.Count
                ? $"No majority of the {measurements.Count} NTP servers that answered agrees on the time."
                : $"No majority of the NTP servers agrees on the time: {measurements.Count} answered, and the root distance of {measurements.Count - voterCount} of them exceeds the maximum of {maximumRootDistance}.";
            throw new NtpClockSelectionException(message, measurements, failedServers);
        }

        var (offset, jitter) = NtpClockSelection.Combine(offsets, rootDistances, selected);

        List<NtpServerMeasurement> selectedServers = [];
        List<NtpServerMeasurement> rejectedServers = [];
        for (var i = 0; i < measurements.Count; i++)
        {
            (selected[i] ? selectedServers : rejectedServers).Add(measurements[i]);
        }

        return new NtpClockMeasurement(
            TimeSpan.FromTicks(offset),
            TimeSpan.FromTicks(jitter),
            TimeSpan.FromTicks(low),
            TimeSpan.FromTicks(high),
            selectedServers,
            rejectedServers,
            failedServers);
    }

    private async Task<NtpResponse> QueryEndpointAsync(IPEndPoint endpoint, Activity? activity, CancellationToken cancellationToken)
    {
        var attemptCount = _options.RetryCount + 1;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await QueryEndpointOnceAsync(endpoint, activity, cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException) when (attempt < attemptCount)
            {
                // A lost request or reply: send a new request, from another port. A late reply to the previous one goes to a
                // closed port, so it cannot be taken for a reply to the new one, even when the replies are not validated.
                activity?.AddEvent(new ActivityEvent("ntp.retry", tags: new ActivityTagsCollection
                {
                    { "ntp.peer.address", endpoint.ToString() },
                    { "ntp.attempt", attempt + 1 },
                }));
            }
            catch (TimeoutException ex) when (attemptCount > 1)
            {
                throw new TimeoutException($"The NTP query to '{endpoint}' got no valid reply to {attemptCount} attempts, allowing {_options.Timeout} each. {ex.Message}", ex);
            }
        }
    }

    private async Task<NtpResponse> QueryEndpointOnceAsync(IPEndPoint endpoint, Activity? activity, CancellationToken cancellationToken)
    {
        using var client = new UdpClient(endpoint.AddressFamily);

        // Connecting the socket makes the OS drop datagrams from every other source, so an
        // off-path attacker cannot race the real server by guessing only the source port.
        client.Connect(endpoint);

        // Every address gets its own timeout. Sharing one budget across the whole list lets a single
        // unresponsive address -- a AAAA record on a host with no IPv6 route, typically -- consume it
        // all, leaving no time for the address that would have answered.
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_options.Timeout);
        var timeoutToken = timeoutCts.Token;

        string? lastRejection = null;
        try
        {
            var (requestBuffer, departureTime, departure) = await SendRequestAsync(client, timeoutToken).ConfigureAwait(false);

            while (true)
            {
                var result = await client.ReceiveAsync(timeoutToken).ConfigureAwait(false);

                // Read the elapsed time last, as it is read first at the departure: when the thread is paused between the two
                // reads, the delay is longer, so it covers the error of the offset
                var destinationTimestamp = TimeProvider.GetUtcNow();
                var elapsed = TimeProvider.GetElapsedTime(departure);

                // Count back from the arrival: when the local clock is set back during the query, the offset is the one of the
                // clock after the change, and the delay does not depend on it
                var isRequestInvalid = false;
                if (TryReadResponse(_options, endpoint, result.Buffer, requestBuffer, destinationTimestamp - elapsed, destinationTimestamp, out var response, out var rejection, out var refusalCode))
                {
                    // The clock advanced more than the elapsed time: it was set forward, or the machine was suspended, which
                    // the elapsed time does not always count. In the second case, the reply is older than it looks and its
                    // offset is wrong by the time the machine slept. Nothing tells which one it is, so ask again.
                    if (response.IsKissOfDeath || destinationTimestamp - departureTime - elapsed <= MaximumClockAdjustment)
                        return response;

                    isRequestInvalid = true;
                    rejection = "the local clock was set, or the machine was suspended, during the query";
                }

                lastRejection = rejection;
                activity?.AddEvent(new ActivityEvent("ntp.response_rejected", tags: new ActivityTagsCollection
                {
                    { "ntp.rejection_reason", rejection },
                    { "ntp.peer.address", endpoint.ToString() },
                }));

                // The reply answers this request: it is the server that refuses, so neither wait nor retry
                if (refusalCode is not null)
                    throw new NtpKissOfDeathException(endpoint, refusalCode);

                if (isRequestInvalid)
                {
                    (requestBuffer, departureTime, departure) = await SendRequestAsync(client, timeoutToken).ConfigureAwait(false);
                }

                // Keep waiting for a valid reply instead of failing, so a single stray or forged
                // datagram cannot deny service for the whole timeout.
            }
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            var detail = lastRejection is null ? "" : $" The last response was rejected because {lastRejection}.";
            throw new TimeoutException($"The NTP query to '{endpoint}' did not complete within {_options.Timeout}.{detail}", ex);
        }
    }

    /// <summary>Sends a new request, and returns it with the time of the local clock and the timestamp of its departure.</summary>
    private async Task<(byte[] Request, DateTimeOffset DepartureTime, long Departure)> SendRequestAsync(UdpClient client, CancellationToken cancellationToken)
    {
        var request = CreateRequest(_options, CreateTransmitTimestamp());
        var departure = TimeProvider.GetTimestamp();
        var departureTime = TimeProvider.GetUtcNow();
        await client.SendAsync(request, cancellationToken).ConfigureAwait(false);

        return (request, departureTime, departure);
    }

    /// <summary>
    /// Creates the random value sent as the transmit timestamp of a request. The server does not interpret it: it copies it to
    /// its reply, and nothing else ties the reply to the request. The time would be easy to guess, and would disclose the
    /// clock of the client.
    /// </summary>
    private static ulong CreateTransmitTimestamp()
    {
        Span<byte> buffer = stackalloc byte[sizeof(ulong)];
        ulong value;
        do
        {
            RandomNumberGenerator.Fill(buffer);
            value = BinaryPrimitives.ReadUInt64BigEndian(buffer);
        }
        while (value is 0); // Zero means that there is no timestamp

        return value;
    }

    /// <summary>Creates a client request, followed by its MAC when <see cref="NtpClientOptions.AuthenticationKey"/> is set.</summary>
    internal static byte[] CreateRequest(NtpClientOptions options, ulong transmitTimestamp)
    {
        var request = NtpPacket.CreateClientRequest(options.Version);

        var key = options.AuthenticationKey;
        var buffer = new byte[NtpPacket.PacketSize + (key is null ? 0 : NtpMac.GetMacSize(key))];
        request.Encode(buffer);
        BinaryPrimitives.WriteUInt64BigEndian(buffer.AsSpan(NtpPacket.TransmitTimestampOffset), transmitTimestamp);
        if (key is not null)
        {
            NtpMac.Write(key, buffer, NtpPacket.PacketSize);
        }

        return buffer;
    }

    /// <summary>Checks that <paramref name="buffer"/> is a valid reply to <paramref name="request"/>, and decodes it.</summary>
    /// <remarks>
    /// <paramref name="refusalCode"/> is set when the reply is rejected because it is a Kiss-o'-Death packet that answers
    /// <paramref name="request"/>, and whose code tells the client to stop or to slow down.
    /// </remarks>
    internal static bool TryReadResponse(
        NtpClientOptions options,
        IPEndPoint endpoint,
        ReadOnlySpan<byte> buffer,
        ReadOnlySpan<byte> request,
        DateTimeOffset originateTimestamp,
        DateTimeOffset destinationTimestamp,
        [NotNullWhen(true)] out NtpResponse? response,
        [NotNullWhen(false)] out string? rejection,
        out string? refusalCode)
    {
        response = null;
        refusalCode = null;

        if (buffer.Length < NtpPacket.PacketSize)
        {
            rejection = $"it is {buffer.Length} bytes, expected at least {NtpPacket.PacketSize}";
            return false;
        }

        var key = options.AuthenticationKey;
        if (key is not null)
        {
            // Authenticate first: nothing else in an unauthenticated reply can be trusted, not even why it is invalid
            if (!NtpMac.TryGetMacOffset(buffer, out var macOffset))
            {
                rejection = "its extension fields or its MAC are malformed";
                return false;
            }

            var macLength = buffer.Length - macOffset;
            if (macLength is 0)
            {
                rejection = "it is not authenticated";
                return false;
            }

            if (macLength is NtpMac.CryptoNakSize)
            {
                rejection = "the server could not authenticate the request (crypto-NAK); check the key identifier, the algorithm and the key";
                return false;
            }

            if (!NtpMac.Verify(key, buffer, macOffset))
            {
                rejection = "its MAC is not valid for the authentication key";
                return false;
            }
        }

        var packet = NtpPacket.Decode(buffer);

        // These hold whatever NtpClientOptions.ValidateResponse says: without them the reply is not a
        // usable time reading, and the offset computed from it would be meaningless rather than merely
        // untrusted.
        if (packet.Mode is not NtpMode.Server)
        {
            rejection = $"its mode is {(int)packet.Mode}, expected {(int)NtpMode.Server} (server)";
            return false;
        }

        if (packet.OriginateTimestamp is null)
        {
            rejection = "it is missing the originate timestamp";
            return false;
        }

        // RFC 5905 section 7.4: the receive and transmit timestamps of a Kiss-o'-Death packet are undefined
        if (packet.Stratum is not NtpPacket.KissOfDeathStratum && (packet.ReceiveTimestamp is null || packet.TransmitTimestamp is null))
        {
            rejection = "it is missing the receive or transmit timestamp";
            return false;
        }

        if (options.ValidateResponse)
        {
            // RFC 5905 TEST2. The originate timestamp is the only thing binding a reply to this
            // request: it is a random value, not a time, so compare the raw bytes.
            var echoed = buffer.Slice(NtpPacket.OriginateTimestampOffset, NtpTimestamp.Size);
            var sent = request.Slice(NtpPacket.TransmitTimestampOffset, NtpTimestamp.Size);
            if (!echoed.SequenceEqual(sent))
            {
                rejection = "its originate timestamp does not echo the transmit timestamp of the request";
                return false;
            }

            if (packet.Version is not (NtpVersion.V3 or NtpVersion.V4))
            {
                rejection = $"its version is {(int)packet.Version}, expected 3 or 4";
                return false;
            }

            if (packet.Stratum is NtpPacket.KissOfDeathStratum)
            {
                var kissCode = NtpPacket.FormatReferenceIdentifier(packet.ReferenceIdentifier);
                rejection = kissCode is null
                    ? "the server returned a Kiss-o'-Death packet"
                    : $"the server returned a Kiss-o'-Death packet ({kissCode})";
                refusalCode = NtpPacket.IsRefusalKissCode(kissCode) ? kissCode : null;
                return false;
            }

            if (packet.Stratum > NtpPacket.MaxSynchronizedStratum)
            {
                rejection = $"its stratum is {packet.Stratum}, expected 1 to {NtpPacket.MaxSynchronizedStratum}: the server is not synchronized";
                return false;
            }

            // RFC 5905 TEST3: the server is telling us its own clock is not synchronized.
            if (packet.LeapIndicator is NtpLeapIndicator.AlarmCondition)
            {
                rejection = "the server reports an alarm condition, meaning its clock is not synchronized";
                return false;
            }
        }

        response = new NtpResponse(endpoint, packet, originateTimestamp, destinationTimestamp);
        rejection = null;

        return true;
    }

    private Exception CreateFailureException(List<Exception> exceptions)
    {
        // Surface a plain timeout as a TimeoutException rather than burying it in an AggregateException,
        // so that `catch (TimeoutException)` works for the case callers actually expect.
        if (exceptions.Count > 1 && exceptions.TrueForAll(ex => ex is TimeoutException))
        {
            return new TimeoutException(
                $"The NTP query to '{_server}' timed out on all {exceptions.Count} resolved address(es), allowing {_options.Timeout} each.",
                exceptions[0]);
        }

        // A refusal of every address tells the caller to stop or to slow down, so do not bury it either
        if (exceptions.TrueForAll(ex => ex is NtpKissOfDeathException { IsRefusal: true }))
            return exceptions[0];

        return CreateFailureException(exceptions, $"Failed to query NTP server '{_server}' on all resolved addresses");
    }

    private static Exception CreateFailureException(List<Exception> exceptions, string message)
    {
        // A single failure is the common case; report its own exception so the reason a response was
        // rejected survives instead of being flattened into a generic message.
        if (exceptions.Count is 1)
            return exceptions[0];

        if (exceptions.TrueForAll(ex => ex is TimeoutException))
            return new TimeoutException(message + ": every query timed out.", exceptions[0]);

        return new AggregateException(message, exceptions);
    }

    private async ValueTask<IPEndPoint[]> ResolveEndpointsAsync(CancellationToken cancellationToken)
    {
        if (IPAddress.TryParse(_server, out var address))
            return [new IPEndPoint(address, _options.Port)];

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_options.Timeout);

        IPAddress[] addresses;
        try
        {
            addresses = await Dns.GetHostAddressesAsync(_server, timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"Resolving host '{_server}' did not complete within {_options.Timeout}.", ex);
        }

        if (addresses.Length is 0)
            throw new InvalidOperationException($"Could not resolve host: {_server}");

        return Array.ConvertAll(addresses, a => new IPEndPoint(a, _options.Port));
    }

    /// <summary>What the queries of a measurement share.</summary>
    private sealed class MeasurementState
    {
        /// <summary>Gets or sets the addresses to query: the ones of the host name once it is resolved, then the one that gave the first sample.</summary>
        public IPEndPoint[]? EndPoints { get; set; }

        /// <summary>Gets the addresses that refused a query, which are not queried again.</summary>
        public Dictionary<IPEndPoint, NtpKissOfDeathException> Refusals { get; } = [];
    }
}
