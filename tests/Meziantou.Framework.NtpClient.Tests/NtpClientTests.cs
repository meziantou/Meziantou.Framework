using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using Meziantou.Xunit;

namespace Meziantou.Framework.Ntp.Tests;

public sealed class NtpClientTests(ITestOutputHelper testOutputHelper)
{
    private const int RetryCount = 3;
    private const int PacketSize = 48;
    private const int OriginateTimestampOffset = 24;
    private const int TransmitTimestampOffset = 40;

    private static readonly DateTimeOffset Era0 = new(1900, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Era1 = Era0.AddSeconds(0x1_0000_0000L);

    private static NtpClientOptions CreateTestOptions(NtpVersion version = NtpVersion.V4, TimeSpan? timeout = null)
    {
        return new NtpClientOptions { Version = version, Timeout = timeout ?? TimeSpan.FromSeconds(2) };
    }

    private async Task<NtpResponse> QueryWithRetryAsync(string server, NtpVersion version = NtpVersion.V4, int retryCount = RetryCount, TimeSpan? timeout = null, TimeSpan? delayBetweenAttempts = null)
    {
        var delay = delayBetweenAttempts ?? TimeSpan.FromMilliseconds(50);
        for (var i = retryCount; i >= 0; i--)
        {
            try
            {
                var client = new NtpClient(server, CreateTestOptions(version, timeout));
                return await client.QueryAsync(XunitCancellationToken);
            }
            catch (Exception ex) when (i > 0)
            {
                var attempt = retryCount - i + 1;
                testOutputHelper.WriteLine($"Attempt {attempt} for {server} failed: {ex.GetType().Name}: {ex.Message}");
                await Task.Delay(TimeSpan.FromMilliseconds(delay.TotalMilliseconds * attempt), XunitCancellationToken);
            }
        }

        throw new InvalidOperationException("unreachable");
    }

    private async Task<NtpResponse> QueryWithFallbackAsync(NtpVersion version = NtpVersion.V4)
    {
        string[] servers = ["time.google.com", "pool.ntp.org", "time.cloudflare.com"];
        await LogDnsResolutionAsync(servers);

        List<Exception> exceptions = [];

        foreach (var server in servers)
        {
            try
            {
                var response = await QueryWithRetryAsync(server, version);
                testOutputHelper.WriteLine($"Successfully queried {server}");
                return response;
            }
            catch (Exception ex)
            {
                testOutputHelper.WriteLine($"Server {server} failed after retries: {ex.GetType().Name}: {ex.Message}");
                exceptions.Add(ex);
            }
        }

        throw new AggregateException("All NTP servers are unreachable", exceptions);
    }

    private async Task LogDnsResolutionAsync(string[] servers)
    {
        foreach (var server in servers)
        {
            try
            {
                var addresses = await Dns.GetHostAddressesAsync(server, XunitCancellationToken);
                var formatted = string.Join(", ", addresses.Select(a => $"{a} ({a.AddressFamily})"));
                testOutputHelper.WriteLine($"DNS resolution for {server}: [{formatted}]");
            }
            catch (Exception ex)
            {
                testOutputHelper.WriteLine($"DNS resolution for {server} failed: {ex.Message}");
            }
        }
    }

    private static NtpClient CreateClient(FakeNtpServer server, Action<NtpClientOptions>? configure = null)
    {
        var options = new NtpClientOptions { Port = server.Port, Timeout = TimeSpan.FromMilliseconds(500) };
        configure?.Invoke(options);

        return new NtpClient("127.0.0.1", options);
    }

    private static void WriteTimestamp(DateTimeOffset? value, Span<byte> destination)
    {
        if (value is not { } instant)
        {
            destination[..8].Clear();
            return;
        }

        var epoch = instant < Era1 ? Era0 : Era1;
        var ticks = (instant - epoch).Ticks;

        BinaryPrimitives.WriteUInt32BigEndian(destination, (uint)(ticks / TimeSpan.TicksPerSecond));
        BinaryPrimitives.WriteUInt32BigEndian(destination[4..], (uint)(ticks % TimeSpan.TicksPerSecond * 0x1_0000_0000L / TimeSpan.TicksPerSecond));
    }

    private static void WriteShortFormat(TimeSpan value, Span<byte> destination)
    {
        BinaryPrimitives.WriteUInt32BigEndian(destination, (uint)(value.Ticks * 0x1_0000L / TimeSpan.TicksPerSecond));
    }

    /// <summary>
    /// Builds a server reply, deliberately using its own encoder rather than the library's so that a
    /// bug in the shared codec cannot hide by being applied symmetrically on both sides of the wire.
    /// </summary>
    private static byte[] BuildResponse(
        byte[] request,
        DateTimeOffset? serverTime = null,
        byte stratum = 2,
        int version = 4,
        int mode = 4,
        int leapIndicator = 0,
        bool echoOriginate = true,
        uint referenceIdentifier = 0,
        TimeSpan rootDelay = default,
        TimeSpan rootDispersion = default,
        DateTimeOffset? referenceTimestamp = null)
    {
        var now = serverTime ?? DateTimeOffset.UtcNow;
        var buffer = new byte[PacketSize];

        buffer[0] = (byte)((leapIndicator << 6) | (version << 3) | mode);
        buffer[1] = stratum;
        buffer[2] = request[2];
        buffer[3] = unchecked((byte)-20);
        WriteShortFormat(rootDelay, buffer.AsSpan(4, 4));
        WriteShortFormat(rootDispersion, buffer.AsSpan(8, 4));
        BinaryPrimitives.WriteUInt32BigEndian(buffer.AsSpan(12, 4), referenceIdentifier);
        WriteTimestamp(referenceTimestamp, buffer.AsSpan(16, 8));

        if (echoOriginate)
        {
            request.AsSpan(TransmitTimestampOffset, 8).CopyTo(buffer.AsSpan(OriginateTimestampOffset, 8));
        }
        else
        {
            // A well-formed timestamp that simply is not the one we sent, so the echo check is what
            // rejects this and not the "timestamp is missing" check.
            WriteTimestamp(now, buffer.AsSpan(OriginateTimestampOffset, 8));
        }

        WriteTimestamp(now, buffer.AsSpan(32, 8));
        WriteTimestamp(now, buffer.AsSpan(TransmitTimestampOffset, 8));

        return buffer;
    }

    [Fact]
    public async Task Query_ComputesClockOffsetFromServerTime()
    {
        var skew = TimeSpan.FromHours(1);
        using var server = FakeNtpServer.Start(request => [BuildResponse(request, DateTimeOffset.UtcNow + skew)]);

        var response = await CreateClient(server).QueryAsync(XunitCancellationToken);

        Assert.Equal(2, response.Stratum);
        Assert.Equal(NtpVersion.V4, response.Version);
        Assert.True(Math.Abs((response.ClockOffset - skew).TotalSeconds) < 1, $"Clock offset was {response.ClockOffset}, expected about {skew}");
        Assert.True(response.RoundTripDelay >= TimeSpan.Zero && response.RoundTripDelay < TimeSpan.FromSeconds(1), $"Round-trip delay was {response.RoundTripDelay}");
    }

    [Fact]
    public async Task Query_ExposesRootDelayDispersionAndReferenceIdentifier()
    {
        using var server = FakeNtpServer.Start(request => [BuildResponse(
            request,
            stratum: 1,
            referenceIdentifier: 0x47505300, // "GPS"
            rootDelay: TimeSpan.FromMilliseconds(250),
            rootDispersion: TimeSpan.FromMilliseconds(50))]);

        var response = await CreateClient(server).QueryAsync(XunitCancellationToken);

        Assert.Equal("GPS", response.ReferenceIdentifierText);
        Assert.False(response.IsKissOfDeath);
        Assert.Null(response.KissCode);
        Assert.True(Math.Abs((response.RootDelay - TimeSpan.FromMilliseconds(250)).TotalMilliseconds) < 1, $"RootDelay was {response.RootDelay}");
        Assert.True(Math.Abs((response.RootDispersion - TimeSpan.FromMilliseconds(50)).TotalMilliseconds) < 1, $"RootDispersion was {response.RootDispersion}");
    }

    [Fact]
    public async Task Query_ReferenceTimestamp_IsNullWhenTheServerLeavesItUnset()
    {
        using var server = FakeNtpServer.Start(request => [BuildResponse(request, referenceTimestamp: null)]);

        var response = await CreateClient(server).QueryAsync(XunitCancellationToken);

        Assert.Null(response.ReferenceTimestamp);
    }

    [Fact]
    public async Task Query_ReferenceTimestamp_IsReturnedWhenTheServerSetsIt()
    {
        var reference = new DateTimeOffset(2025, 6, 15, 12, 0, 0, TimeSpan.Zero);
        using var server = FakeNtpServer.Start(request => [BuildResponse(request, referenceTimestamp: reference)]);

        var response = await CreateClient(server).QueryAsync(XunitCancellationToken);

        Assert.NotNull(response.ReferenceTimestamp);
        Assert.True(Math.Abs((response.ReferenceTimestamp.Value - reference).TotalMilliseconds) < 1, $"ReferenceTimestamp was {response.ReferenceTimestamp}");
    }

    [Fact]
    public async Task Query_DecodesTimestampsAfterThe2036EraRollover()
    {
        // The 32-bit seconds field wraps on 2036-02-07; era 1 timestamps must not decode back to 1900.
        var era1Time = new DateTimeOffset(2050, 3, 1, 0, 0, 0, TimeSpan.Zero);
        using var server = FakeNtpServer.Start(request => [BuildResponse(request, referenceTimestamp: era1Time)]);

        var response = await CreateClient(server).QueryAsync(XunitCancellationToken);

        Assert.NotNull(response.ReferenceTimestamp);
        Assert.Equal(era1Time, response.ReferenceTimestamp.Value);
    }

    [Fact]
    public async Task Query_RejectsResponseFromAnotherSourceEndpoint()
    {
        // The reply is well-formed and echoes the request, but comes from a different socket. The
        // client's socket is connected, so the operating system must drop it.
        using var server = FakeNtpServer.Start(request => [BuildResponse(request)], replyFromDifferentSocket: true);

        await Assert.ThrowsAsync<TimeoutException>(() => CreateClient(server).QueryAsync(XunitCancellationToken));
    }

    [Fact]
    public async Task Query_RejectsResponseThatDoesNotEchoTheTransmitTimestamp()
    {
        using var server = FakeNtpServer.Start(request => [BuildResponse(request, echoOriginate: false)]);

        var exception = await Assert.ThrowsAsync<TimeoutException>(() => CreateClient(server).QueryAsync(XunitCancellationToken));
        Assert.Contains("originate timestamp", exception.Message);
    }

    [Fact]
    public async Task Query_RejectsResponseWithAForgedOriginateTimestamp()
    {
        // A plausible but wrong originate timestamp: close enough that a lossy comparison might accept it.
        using var server = FakeNtpServer.Start(request =>
        {
            var response = BuildResponse(request);
            response[OriginateTimestampOffset + 7] ^= 0x01;
            return [response];
        });

        await Assert.ThrowsAsync<TimeoutException>(() => CreateClient(server).QueryAsync(XunitCancellationToken));
    }

    private const uint RateKissCode = 0x52415445;
    private const uint DenyKissCode = 0x44454E59;
    private const uint RstrKissCode = 0x52535452;
    private const uint InitKissCode = 0x494E4954;

    /// <summary>Builds a Kiss-o'-Death packet that carries no time, with the leap indicator ntpd and chrony set in it.</summary>
    private static byte[] BuildKissOfDeath(byte[] request, uint code, bool echoOriginate = true)
    {
        var response = BuildResponse(request, stratum: 0, leapIndicator: 3, referenceIdentifier: code, echoOriginate: echoOriginate);
        response.AsSpan(OriginateTimestampOffset + 8, 16).Clear();
        return response;
    }

    [Theory]
    [InlineData(RateKissCode, "RATE", true)]
    [InlineData(RateKissCode, "RATE", false)]
    [InlineData(DenyKissCode, "DENY", true)]
    [InlineData(DenyKissCode, "DENY", false)]
    [InlineData(RstrKissCode, "RSTR", true)]
    [InlineData(RstrKissCode, "RSTR", false)]
    public async Task Query_Refused_ThrowsWithoutRetrying(uint code, string expectedCode, bool hasTimestamps)
    {
        var requestCount = 0;
        using var server = FakeNtpServer.Start(request =>
        {
            Interlocked.Increment(ref requestCount);
            return [hasTimestamps ? BuildResponse(request, stratum: 0, referenceIdentifier: code) : BuildKissOfDeath(request, code)];
        });

        // The refusal must end the query: waiting for the timeout would end in a TimeoutException
        var exception = await Assert.ThrowsAsync<NtpKissOfDeathException>(() => CreateClient(server, options =>
        {
            options.RetryCount = 2;
            options.Timeout = TimeSpan.FromSeconds(5);
        }).QueryAsync(XunitCancellationToken));

        Assert.Equal(expectedCode, exception.KissCode);
        Assert.Equal(new IPEndPoint(IPAddress.Loopback, server.Port), exception.EndPoint);
        Assert.Contains(expectedCode, exception.Message);
        Assert.Equal(1, Volatile.Read(ref requestCount));
    }

    [Fact]
    public async Task Documentation_KissOfDeath()
    {
        using var server = FakeNtpServer.Start(request => [BuildKissOfDeath(request, RateKissCode)]);
        var port = server.Port;

        #region NtpClient_KissOfDeath
        var client = new NtpClient("127.0.0.1", new NtpClientOptions { Port = port });

        var exception = await Assert.ThrowsAsync<NtpKissOfDeathException>(() => client.QueryAsync());

        // RATE: query the server less often. DENY, RSTR: do not query it again.
        Assert.Equal("RATE", exception.KissCode);
        #endregion
    }

    [Theory]
    [InlineData(InitKissCode, "INIT")]
    [InlineData(0x58595A57u, "XYZW")] // experimental
    [InlineData(0x52415400u, "RAT")]
    [InlineData(0u, "Kiss-o'-Death")]
    public async Task Query_IgnoresKissOfDeathPacketsThatAreNotRefusals(uint code, string expectedMessage)
    {
        var requestCount = 0;
        using var server = FakeNtpServer.Start(request =>
        {
            Interlocked.Increment(ref requestCount);
            return [BuildKissOfDeath(request, code)];
        });

        var exception = await Assert.ThrowsAsync<TimeoutException>(() => CreateClient(server, options =>
        {
            options.RetryCount = 1;
            options.Timeout = TimeSpan.FromMilliseconds(200);
        }).QueryAsync(XunitCancellationToken));

        Assert.Contains(expectedMessage, exception.Message);
        Assert.Equal(2, Volatile.Read(ref requestCount));
    }

    [Fact]
    public async Task Query_IgnoresARefusalThatDoesNotAnswerTheRequest()
    {
        // Otherwise anyone who can send a datagram to the client could make it stop querying its server
        using var server = FakeNtpServer.Start(request =>
        [
            BuildKissOfDeath(request, DenyKissCode, echoOriginate: false),
            BuildResponse(request, mode: 3, stratum: 0, referenceIdentifier: DenyKissCode),
            BuildResponse(request, version: 7, stratum: 0, referenceIdentifier: DenyKissCode),
            BuildResponse(request, stratum: 4),
        ]);

        var response = await CreateClient(server).QueryAsync(XunitCancellationToken);

        Assert.Equal(4, response.Stratum);
    }

    [Theory]
    [InlineData(16)]
    [InlineData(17)]
    [InlineData(255)]
    public async Task Query_RejectsUnsynchronizedAndReservedStrata(byte stratum)
    {
        using var server = FakeNtpServer.Start(request => [BuildResponse(request, stratum: stratum)]);

        var exception = await Assert.ThrowsAsync<TimeoutException>(() => CreateClient(server).QueryAsync(XunitCancellationToken));
        Assert.Contains($"its stratum is {stratum}", exception.Message);

        await Assert.ThrowsAsync<TimeoutException>(() => CreateClient(server, options => options.Timeout = TimeSpan.FromMilliseconds(100))
            .MeasureAsync(new NtpMeasurementOptions { SampleCount = 2, SampleInterval = TimeSpan.Zero }, XunitCancellationToken));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(15)]
    public async Task Query_AcceptsSynchronizedStrata(byte stratum)
    {
        using var server = FakeNtpServer.Start(request => [BuildResponse(request, stratum: stratum)]);

        var response = await CreateClient(server).QueryAsync(XunitCancellationToken);

        Assert.Equal(stratum, response.Stratum);
    }

    [Theory]
    [InlineData(16)]
    [InlineData(255)]
    public async Task Query_ValidationDisabled_ReturnsUnsynchronizedAndReservedStrata(byte stratum)
    {
        using var server = FakeNtpServer.Start(request => [BuildResponse(request, stratum: stratum)]);

        var response = await CreateClient(server, options => options.ValidateResponse = false).QueryAsync(XunitCancellationToken);

        Assert.Equal(stratum, response.Stratum);
    }

    [Fact]
    public async Task Query_RejectsServerReportingAnAlarmCondition()
    {
        using var server = FakeNtpServer.Start(request => [BuildResponse(request, leapIndicator: 3)]);

        var exception = await Assert.ThrowsAsync<TimeoutException>(() => CreateClient(server).QueryAsync(XunitCancellationToken));
        Assert.Contains("alarm condition", exception.Message);
    }

    [Fact]
    public async Task Query_RejectsResponseThatIsNotInServerMode()
    {
        using var server = FakeNtpServer.Start(request => [BuildResponse(request, mode: 3)]);

        await Assert.ThrowsAsync<TimeoutException>(() => CreateClient(server).QueryAsync(XunitCancellationToken));
    }

    [Fact]
    public async Task Query_RejectsResponseWithAnUndefinedVersion()
    {
        using var server = FakeNtpServer.Start(request => [BuildResponse(request, version: 7)]);

        await Assert.ThrowsAsync<TimeoutException>(() => CreateClient(server).QueryAsync(XunitCancellationToken));
    }

    [Fact]
    public async Task Query_RejectsTruncatedPacket()
    {
        using var server = FakeNtpServer.Start(request => [BuildResponse(request)[..20]]);

        await Assert.ThrowsAsync<TimeoutException>(() => CreateClient(server).QueryAsync(XunitCancellationToken));
    }

    [Fact]
    public async Task Query_RejectsResponseMissingTheTransmitTimestamp()
    {
        using var server = FakeNtpServer.Start(request =>
        {
            var response = BuildResponse(request);
            response.AsSpan(TransmitTimestampOffset, 8).Clear();
            return [response];
        });

        await Assert.ThrowsAsync<TimeoutException>(() => CreateClient(server).QueryAsync(XunitCancellationToken));
    }

    [Fact]
    public async Task Query_IgnoresInvalidPacketsAndAcceptsTheValidOne()
    {
        // A single forged or stray datagram must not deny service for the whole timeout.
        using var server = FakeNtpServer.Start(request =>
        [
            BuildResponse(request, echoOriginate: false),
            BuildResponse(request, stratum: 0),
            BuildResponse(request)[..10],
            BuildResponse(request, stratum: 4),
        ]);

        var response = await CreateClient(server).QueryAsync(XunitCancellationToken);

        Assert.Equal(4, response.Stratum);
    }

    [Fact]
    public async Task Query_ValidationDisabled_ReturnsKissOfDeathPacket()
    {
        using var server = FakeNtpServer.Start(request => [BuildResponse(request, stratum: 0, referenceIdentifier: 0x44454E59)]);

        var response = await CreateClient(server, options => options.ValidateResponse = false).QueryAsync(XunitCancellationToken);

        Assert.True(response.IsKissOfDeath);
        Assert.Equal("DENY", response.KissCode);
    }

    [Fact]
    public async Task Query_ValidationDisabled_ReturnsKissOfDeathPacketWithoutTimestamps()
    {
        using var server = FakeNtpServer.Start(request => [BuildKissOfDeath(request, RateKissCode)]);

        var response = await CreateClient(server, options => options.ValidateResponse = false).QueryAsync(XunitCancellationToken);

        Assert.True(response.IsKissOfDeath);
        Assert.Equal("RATE", response.KissCode);
        Assert.Equal(TimeSpan.Zero, response.ClockOffset);
        Assert.Equal(TimeSpan.Zero, response.RoundTripDelay);
    }

    [Theory]
    [InlineData(OriginateTimestampOffset)]
    [InlineData(32)]
    [InlineData(TransmitTimestampOffset)]
    public async Task Query_ValidationDisabled_StillRejectsAPacketWithNoTimestamps(int timestampOffset)
    {
        // Disabling validation opts out of trusting the peer, not out of arithmetic: a response with no
        // timestamps cannot produce an offset, and must never yield one measured from the year 1.
        using var server = FakeNtpServer.Start(request =>
        {
            var response = BuildResponse(request);
            response.AsSpan(timestampOffset, 8).Clear();
            return [response];
        });

        await Assert.ThrowsAsync<TimeoutException>(() => CreateClient(server, options => options.ValidateResponse = false).QueryAsync(XunitCancellationToken));
    }

    [Fact]
    public async Task Query_TimeoutThrowsTimeoutException()
    {
        using var server = FakeNtpServer.Blackhole();

        var exception = await Assert.ThrowsAsync<TimeoutException>(() => CreateClient(server).QueryAsync(XunitCancellationToken));
        Assert.Contains("did not complete within", exception.Message);
    }

    [Fact]
    public async Task Query_CallerCancellationThrowsOperationCanceledException()
    {
        using var server = FakeNtpServer.Blackhole();
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        var client = new NtpClient("127.0.0.1", new NtpClientOptions { Port = server.Port, Timeout = TimeSpan.FromSeconds(30) });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.QueryAsync(cts.Token));
    }

    [Fact]
    public async Task Query_EachResolvedAddressGetsItsOwnTimeout()
    {
        // "localhost" resolves to both ::1 and 127.0.0.1 on most machines. Both are black holes here, so
        // the query must spend the timeout on each rather than letting the first address consume it all.
        using var blackholes = DualStackBlackhole.Start();

        var addresses = await Dns.GetHostAddressesAsync("localhost", XunitCancellationToken);
        if (addresses.Length < 2)
        {
            global::Xunit.Assert.Skip($"'localhost' resolved to {addresses.Length} address(es), need 2 to test per-address timeouts");
        }

        var timeout = TimeSpan.FromMilliseconds(400);
        var client = new NtpClient("localhost", new NtpClientOptions { Port = blackholes.Port, Timeout = timeout });

        var stopwatch = Stopwatch.StartNew();
        await Assert.ThrowsAsync<TimeoutException>(() => client.QueryAsync(XunitCancellationToken));
        stopwatch.Stop();

        testOutputHelper.WriteLine($"{addresses.Length} addresses, {timeout.TotalMilliseconds}ms each, elapsed {stopwatch.Elapsed.TotalMilliseconds:N0}ms");
        Assert.True(stopwatch.Elapsed >= timeout * 1.5, $"Elapsed {stopwatch.Elapsed} suggests the addresses shared a single timeout budget");
    }

    [Fact]
    public async Task Query_UnresolvableHostThrows()
    {
        var client = new NtpClient("nonexistent.invalid", new NtpClientOptions { Timeout = TimeSpan.FromSeconds(5) });

        await Assert.ThrowsAnyAsync<Exception>(() => client.QueryAsync(XunitCancellationToken));
    }

    [Fact]
    public void Constructor_NullServerThrows()
    {
        Assert.Throws<ArgumentNullException>(() => new NtpClient(server: null!));
    }

    // https://github.com/actions/runner-images/issues/11939
    [Fact, SkipIf(TestOperatingSystems.MacOS, ContinuousIntegration = ContinuousIntegrationEnvironments.GitHubActions)]
    public async Task Query_V4_ReturnsValidResponse()
    {
        var response = await QueryWithFallbackAsync(NtpVersion.V4);

        Assert.Equal(NtpVersion.V4, response.Version);
        Assert.True(response.Stratum > 0);
        Assert.True(response.TransmitTimestamp > DateTimeOffset.UnixEpoch);
        Assert.True(response.ReceiveTimestamp > DateTimeOffset.UnixEpoch);
    }

    // https://github.com/actions/runner-images/issues/11939
    [Fact, SkipIf(TestOperatingSystems.MacOS, ContinuousIntegration = ContinuousIntegrationEnvironments.GitHubActions)]
    public async Task Query_V3_ReturnsValidResponse()
    {
        var response = await QueryWithFallbackAsync(NtpVersion.V3);

        Assert.Equal(NtpVersion.V3, response.Version);
        Assert.True(response.Stratum > 0);
        Assert.True(response.TransmitTimestamp > DateTimeOffset.UnixEpoch);
    }

    // https://github.com/actions/runner-images/issues/11939
    [Fact, SkipIf(TestOperatingSystems.MacOS, ContinuousIntegration = ContinuousIntegrationEnvironments.GitHubActions)]
    public async Task Query_ClockOffset_IsReasonable()
    {
        var response = await QueryWithFallbackAsync();

        // Clock offset should be within 1 minute for a properly synchronized machine
        Assert.True(Math.Abs(response.ClockOffset.TotalMinutes) < 1, $"Clock offset was {response.ClockOffset}");
    }

    // https://github.com/actions/runner-images/issues/11939
    [Fact, SkipIf(TestOperatingSystems.MacOS, ContinuousIntegration = ContinuousIntegrationEnvironments.GitHubActions)]
    public async Task Query_RoundTripDelay_IsPositive()
    {
        var response = await QueryWithFallbackAsync();

        Assert.True(response.RoundTripDelay >= TimeSpan.Zero, $"Round-trip delay was {response.RoundTripDelay}");
        // Round-trip delay should be less than 5 seconds for a normal network
        Assert.True(response.RoundTripDelay < TimeSpan.FromSeconds(5), $"Round-trip delay was {response.RoundTripDelay}");
    }

    // https://github.com/actions/runner-images/issues/11939
    [Fact, SkipIf(TestOperatingSystems.MacOS, ContinuousIntegration = ContinuousIntegrationEnvironments.GitHubActions)]
    public async Task Query_LeapIndicator_IsValid()
    {
        var response = await QueryWithFallbackAsync();

        Assert.True(Enum.IsDefined(response.LeapIndicator));
    }

    // https://github.com/actions/runner-images/issues/11939
    [Fact, SkipIf(TestOperatingSystems.MacOS, ContinuousIntegration = ContinuousIntegrationEnvironments.GitHubActions)]
    public async Task Query_ReferenceTimestamp_IsRecent()
    {
        var response = await QueryWithFallbackAsync();

        // Reference timestamp should be within the last 24 hours for an active server
        Assert.NotNull(response.ReferenceTimestamp);
        var age = DateTimeOffset.UtcNow - response.ReferenceTimestamp.Value;
        Assert.True(age < TimeSpan.FromDays(1), $"Reference timestamp age was {age}");
    }

    // https://github.com/actions/runner-images/issues/11939
    [Fact, SkipIf(TestOperatingSystems.MacOS, ContinuousIntegration = ContinuousIntegrationEnvironments.GitHubActions)]
    public async Task Query_TimeGoogle_ReturnsValidResponse()
    {
        await LogDnsResolutionAsync(["time.google.com"]);
        var response = await QueryWithRetryAsync("time.google.com");

        Assert.True(response.Stratum > 0);
        Assert.True(response.TransmitTimestamp > DateTimeOffset.UnixEpoch);
    }

    // https://github.com/actions/runner-images/issues/11939
    [Fact, SkipIf(TestOperatingSystems.MacOS, ContinuousIntegration = ContinuousIntegrationEnvironments.GitHubActions)]
    public async Task Query_PoolNtpOrg_ReturnsValidResponse()
    {
        await LogDnsResolutionAsync(["pool.ntp.org"]);
        var response = await QueryWithRetryAsync("pool.ntp.org", retryCount: 8, timeout: TimeSpan.FromSeconds(5), delayBetweenAttempts: TimeSpan.FromMilliseconds(200));

        Assert.True(response.Stratum > 0);
        Assert.True(response.TransmitTimestamp > DateTimeOffset.UnixEpoch);
    }

    [Fact]
    public async Task Query_RetryCount_SendsANewRequestAfterATimeout()
    {
        var requestCount = 0;
        using var server = FakeNtpServer.Start(request => Interlocked.Increment(ref requestCount) is 1 ? [] : [BuildResponse(request)]);

        var response = await CreateClient(server, options => options.RetryCount = 2).QueryAsync(XunitCancellationToken);

        Assert.Equal(2, response.Stratum);
        Assert.Equal(2, Volatile.Read(ref requestCount));
    }

    [Fact]
    public async Task Query_RetryCount_IgnoresALateReplyToThePreviousAttempt()
    {
        var requestCount = 0;
        byte[]? firstRequest = null;
        using var server = FakeNtpServer.Start(request =>
        {
            if (Interlocked.Increment(ref requestCount) is 1)
            {
                firstRequest = request;
                return [];
            }

            // The reply to the first request arrives during the second attempt, with a server time that would be wrong
            return [BuildResponse(firstRequest!, DateTimeOffset.UtcNow.AddHours(1)), BuildResponse(request)];
        });

        var response = await CreateClient(server, options => options.RetryCount = 1).QueryAsync(XunitCancellationToken);

        Assert.True(Math.Abs(response.ClockOffset.TotalMinutes) < 1, $"Clock offset was {response.ClockOffset}");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Query_RetryCount_ALateReplyIsNotTakenForAReplyToTheNextAttempt(bool validateResponse)
    {
        using var server = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var client = new NtpClient("127.0.0.1", new NtpClientOptions
        {
            Port = ((IPEndPoint)server.Client.LocalEndPoint!).Port,
            Timeout = TimeSpan.FromMilliseconds(500),
            RetryCount = 1,
            ValidateResponse = validateResponse,
        });

        var query = client.QueryAsync(XunitCancellationToken);
        var firstRequest = await server.ReceiveAsync(XunitCancellationToken);
        var firstReply = BuildResponse(firstRequest.Buffer, stratum: 5);
        var secondRequest = await server.ReceiveAsync(XunitCancellationToken);

        // Without the validation, only the port of the client tells which request a reply answers
        await server.SendAsync(firstReply, firstRequest.RemoteEndPoint, XunitCancellationToken);
        await server.SendAsync(BuildResponse(secondRequest.Buffer, stratum: 6), secondRequest.RemoteEndPoint, XunitCancellationToken);

        var response = await query;
        Assert.Equal(6, response.Stratum);
    }

    [Theory]
    [InlineData(-3600, 0, 1)] // the clock is set back: the elapsed time gives the time of the request by the new clock
    [InlineData(3600, 0, 2)]  // the clock is set forward
    [InlineData(600, 600, 2)] // the machine is suspended, which the elapsed time does not count: the reply is 10 minutes old
    public async Task Query_TheLocalClockChangesDuringTheQuery(int clockChangeInSeconds, int serverTimeChangeInSeconds, int expectedRequestCount)
    {
        var start = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var timeProvider = new ManualTimeProvider(start);
        var serverTime = start;
        var requestCount = 0;
        using var server = FakeNtpServer.Start(request =>
        {
            // The request and the reply spend 5 ms each on the network
            serverTime = serverTime.AddMilliseconds(5);
            var response = BuildResponse(request, serverTime);
            serverTime = serverTime.AddMilliseconds(5);
            timeProvider.Advance(TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(10));

            if (Interlocked.Increment(ref requestCount) is 1)
            {
                timeProvider.Advance(TimeSpan.FromSeconds(clockChangeInSeconds), elapsed: TimeSpan.Zero);
                serverTime = serverTime.AddSeconds(serverTimeChangeInSeconds);
            }

            return [response];
        });

        var client = new NtpClient("127.0.0.1", new NtpClientOptions { Port = server.Port }) { TimeProvider = timeProvider };
        var response = await client.QueryAsync(XunitCancellationToken);

        Assert.Equal(expectedRequestCount, Volatile.Read(ref requestCount));
        Assert.Equal(TimeSpan.FromMilliseconds(10), response.RoundTripDelay);
        Assert.InRange(response.ClockOffset - TimeSpan.FromSeconds(serverTimeChangeInSeconds - clockChangeInSeconds), TimeSpan.FromTicks(-1), TimeSpan.FromTicks(1));
    }

    [Fact]
    public async Task Query_TheDelayCoversAPauseOfTheClient()
    {
        // The thread is paused for 20 ms after each time it reads the clock or the elapsed time, once the reply has arrived.
        // The clocks agree, so the offset is the error.
        var start = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var timeProvider = new ManualTimeProvider(start);
        using var server = FakeNtpServer.Start(request =>
        {
            timeProvider.PauseAfterRead = TimeSpan.FromMilliseconds(20);
            return [BuildResponse(request, start)];
        });

        var client = new NtpClient("127.0.0.1", new NtpClientOptions { Port = server.Port }) { TimeProvider = timeProvider };
        var response = await client.QueryAsync(XunitCancellationToken);

        Assert.True(response.ClockOffset.Duration() <= response.RoundTripDelay / 2, $"The offset is {response.ClockOffset} and the delay {response.RoundTripDelay}");
    }

    [Fact]
    public async Task Query_RetryCount_ThrowsTimeoutExceptionAfterTheLastAttempt()
    {
        var requestCount = 0;
        using var server = FakeNtpServer.Start(request =>
        {
            Interlocked.Increment(ref requestCount);
            return [];
        });

        var exception = await Assert.ThrowsAsync<TimeoutException>(() => CreateClient(server, options =>
        {
            options.RetryCount = 2;
            options.Timeout = TimeSpan.FromMilliseconds(200);
        }).QueryAsync(XunitCancellationToken));

        Assert.Contains("3 attempts", exception.Message);
        Assert.Equal(3, Volatile.Read(ref requestCount));
    }

    [Fact]
    public void Options_RetryCount_RejectsANegativeValue()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new NtpClientOptions { RetryCount = -1 });
    }

    [Fact]
    public void MeasurementOptions_RejectInvalidValues()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new NtpMeasurementOptions { SampleCount = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new NtpMeasurementOptions { SampleInterval = TimeSpan.FromSeconds(-1) });
        Assert.Throws<ArgumentOutOfRangeException>(() => new NtpMeasurementOptions { MaximumRootDistance = TimeSpan.Zero });
    }

    [Fact]
    public async Task Measure_KeepsEverySampleAndTheErrors()
    {
        var requestCount = 0;
        using var server = FakeNtpServer.Start(request => Interlocked.Increment(ref requestCount) is 2 ? [] : [BuildResponse(request)]);

        var measurement = await CreateClient(server).MeasureAsync(new NtpMeasurementOptions { SampleCount = 4, SampleInterval = TimeSpan.Zero }, XunitCancellationToken);

        Assert.Equal("127.0.0.1", measurement.Server);
        Assert.Equal(3, measurement.Samples.Count);
        Assert.IsType<TimeoutException>(Assert.Single(measurement.Errors));
        Assert.Contains(measurement.BestSample, measurement.Samples);
        Assert.All(measurement.Samples, sample => Assert.True(sample.RoundTripDelay >= measurement.RoundTripDelay));
        Assert.True(measurement.RootDistance > measurement.RoundTripDelay / 2);
    }

    [Fact]
    public async Task Measure_ThrowsWhenNoSampleSucceeds()
    {
        using var server = FakeNtpServer.Blackhole();

        var exception = await Assert.ThrowsAsync<TimeoutException>(() => CreateClient(server, options => options.Timeout = TimeSpan.FromMilliseconds(100))
            .MeasureAsync(new NtpMeasurementOptions { SampleCount = 2, SampleInterval = TimeSpan.Zero }, XunitCancellationToken));

        Assert.Contains("None of the 2 queries", exception.Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Measure_StopsWhenTheServerRefuses(bool validateResponse)
    {
        var requestCount = 0;
        using var server = FakeNtpServer.Start(request =>
        {
            Interlocked.Increment(ref requestCount);
            return [BuildKissOfDeath(request, RateKissCode)];
        });

        var exception = await Assert.ThrowsAsync<NtpKissOfDeathException>(() => CreateClient(server, options =>
        {
            options.ValidateResponse = validateResponse;
            options.RetryCount = 2;
        }).MeasureAsync(new NtpMeasurementOptions { SampleCount = 4, SampleInterval = TimeSpan.Zero }, XunitCancellationToken));

        Assert.Equal("RATE", exception.KissCode);
        Assert.Equal(1, Volatile.Read(ref requestCount));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Measure_KeepsTheSamplesReceivedBeforeTheRefusal(bool validateResponse)
    {
        var requestCount = 0;
        using var server = FakeNtpServer.Start(request => [Interlocked.Increment(ref requestCount) <= 2 ? BuildResponse(request) : BuildResponse(request, stratum: 0, referenceIdentifier: RateKissCode)]);

        var measurement = await CreateClient(server, options => options.ValidateResponse = validateResponse)
            .MeasureAsync(new NtpMeasurementOptions { SampleCount = 8, SampleInterval = TimeSpan.Zero }, XunitCancellationToken);

        Assert.Equal(2, measurement.Samples.Count);
        Assert.All(measurement.Samples, sample => Assert.False(sample.IsKissOfDeath));
        Assert.Equal("RATE", Assert.IsType<NtpKissOfDeathException>(Assert.Single(measurement.Errors)).KissCode);
        Assert.Equal(3, Volatile.Read(ref requestCount));
    }

    [Fact]
    public async Task Measure_ValidationDisabled_AKissOfDeathPacketThatIsNotARefusalIsNotASample()
    {
        var requestCount = 0;
        using var server = FakeNtpServer.Start(request => [Interlocked.Increment(ref requestCount) is 1 ? BuildKissOfDeath(request, InitKissCode) : BuildResponse(request)]);

        var measurement = await CreateClient(server, options => options.ValidateResponse = false)
            .MeasureAsync(new NtpMeasurementOptions { SampleCount = 3, SampleInterval = TimeSpan.Zero }, XunitCancellationToken);

        Assert.Equal(2, measurement.Samples.Count);
        Assert.Equal("INIT", Assert.IsType<NtpKissOfDeathException>(Assert.Single(measurement.Errors)).KissCode);
    }

    [Fact]
    public async Task Measure_DoesNotQueryAnAddressThatRefusedAgain()
    {
        var addresses = await Dns.GetHostAddressesAsync("localhost", XunitCancellationToken);
        if (!addresses.Contains(IPAddress.Loopback) || !addresses.Contains(IPAddress.IPv6Loopback))
        {
            global::Xunit.Assert.Skip("'localhost' must resolve to both loopback addresses to test a refusal of only one of them");
        }

        var refusedRequestCount = 0;
        var answeredRequestCount = 0;
        var otherAddress = addresses[0].Equals(IPAddress.Loopback) ? IPAddress.IPv6Loopback : IPAddress.Loopback;
        var (first, second) = FakeNtpServer.StartPair(
            addresses[0],
            request =>
            {
                Interlocked.Increment(ref refusedRequestCount);
                return [BuildKissOfDeath(request, DenyKissCode)];
            },
            otherAddress,
            request =>
            {
                Interlocked.Increment(ref answeredRequestCount);
                return [BuildResponse(request)];
            });
        using var refusingServer = first;
        using var answeringServer = second;

        var client = new NtpClient("localhost", new NtpClientOptions { Port = refusingServer.Port, Timeout = TimeSpan.FromSeconds(5) });
        var measurement = await client.MeasureAsync(new NtpMeasurementOptions { SampleCount = 3, SampleInterval = TimeSpan.Zero }, XunitCancellationToken);

        Assert.Equal(3, measurement.Samples.Count);
        Assert.Empty(measurement.Errors);
        Assert.Equal(1, Volatile.Read(ref refusedRequestCount));
        Assert.Equal(3, Volatile.Read(ref answeredRequestCount));
    }

    [Fact]
    public async Task Measure_KeepsTheSamplesOfASingleAddress()
    {
        var addresses = await Dns.GetHostAddressesAsync("localhost", XunitCancellationToken);
        if (!addresses.Contains(IPAddress.Loopback) || !addresses.Contains(IPAddress.IPv6Loopback))
        {
            global::Xunit.Assert.Skip("'localhost' must resolve to both loopback addresses to test a measurement of a name with two addresses");
        }

        // The first address answers one query out of two, and the clock of the second one is one hour ahead
        var firstRequestCount = 0;
        var secondRequestCount = 0;
        var otherAddress = addresses[0].Equals(IPAddress.Loopback) ? IPAddress.IPv6Loopback : IPAddress.Loopback;
        var (first, second) = FakeNtpServer.StartPair(
            addresses[0],
            request => Interlocked.Increment(ref firstRequestCount) % 2 is 1 ? [BuildResponse(request)] : [],
            otherAddress,
            request =>
            {
                Interlocked.Increment(ref secondRequestCount);
                return [BuildResponse(request, DateTimeOffset.UtcNow.AddHours(1))];
            });
        using var firstServer = first;
        using var secondServer = second;

        var client = new NtpClient("localhost", new NtpClientOptions { Port = firstServer.Port, Timeout = TimeSpan.FromMilliseconds(500) });
        var measurement = await client.MeasureAsync(new NtpMeasurementOptions { SampleCount = 4, SampleInterval = TimeSpan.Zero }, XunitCancellationToken);

        Assert.All(measurement.Samples, sample => Assert.True(sample.ClockOffset < TimeSpan.FromMinutes(1), $"Clock offset was {sample.ClockOffset}"));
        Assert.All(measurement.Samples, sample => Assert.Equal(new IPEndPoint(addresses[0], firstServer.Port), sample.EndPoint));
        Assert.HasCount(2, measurement.Samples);
        Assert.HasCount(2, measurement.Errors);
        Assert.All(measurement.Errors, error => Assert.IsType<TimeoutException>(error));
        Assert.Equal(4, Volatile.Read(ref firstRequestCount));
        Assert.Equal(0, Volatile.Read(ref secondRequestCount));
    }

    [Fact]
    public async Task Measure_ASampleWithANegativeDelayIsAnError()
    {
        // The clock of the server moves by one hour while it answers the third query
        var requestCount = 0;
        using var server = FakeNtpServer.Start(request =>
        {
            var response = BuildResponse(request);
            if (Interlocked.Increment(ref requestCount) is 3)
            {
                WriteTimestamp(DateTimeOffset.UtcNow.AddHours(1), response.AsSpan(TransmitTimestampOffset, 8));
            }

            return [response];
        });

        var measurement = await CreateClient(server).MeasureAsync(new NtpMeasurementOptions { SampleCount = 3, SampleInterval = TimeSpan.Zero }, XunitCancellationToken);

        Assert.True(measurement.ClockOffset.Duration() < TimeSpan.FromMinutes(1), $"Clock offset was {measurement.ClockOffset}");
        Assert.HasCount(2, measurement.Samples);
        Assert.Contains("negative", Assert.IsType<InvalidDataException>(Assert.Single(measurement.Errors)).Message);
    }

    [Theory]
    [InlineData(-20, 0, true)]
    [InlineData(-20, 10, true)]           // one microsecond for each clock
    [InlineData(-20, 30, false)]
    [InlineData(-6, 10_000, true)]        // the clock of the server advances by steps of 15.6 ms
    [InlineData(-6, 200_000, false)]
    [InlineData(-20, TimeSpan.TicksPerHour, false)]
    public void Measure_ANegativeDelayWithinThePrecisionOfTheClocksIsValid(sbyte precision, long excessTicks, bool expected)
    {
        // The server takes excessTicks more to answer than the whole exchange, by the clock of the client
        var sentAt = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var receivedAt = sentAt.AddMilliseconds(1);
        var options = new NtpClientOptions();
        var request = NtpClient.CreateRequest(options, transmitTimestamp: 42);
        var reply = BuildResponse(request, sentAt);
        reply[3] = unchecked((byte)precision);
        WriteTimestamp(receivedAt.AddTicks(excessTicks), reply.AsSpan(TransmitTimestampOffset, 8));

        Assert.True(NtpClient.TryReadResponse(options, new IPEndPoint(IPAddress.Loopback, 123), reply, request, sentAt, receivedAt, out var response, out _, out _));

        Assert.Equal(expected, NtpServerMeasurement.HasValidDelay(response));
    }

    [Fact]
    public async Task Query_TheTransmitTimestampOfTheRequestDoesNotDiscloseTheClock()
    {
        List<byte[]> requests = [];
        using var server = FakeNtpServer.Start(request =>
        {
            requests.Add(request);
            return [BuildResponse(request)];
        });

        const int QueryCount = 8;
        var client = CreateClient(server);
        for (var i = 0; i < QueryCount; i++)
        {
            await client.QueryAsync(XunitCancellationToken);
        }

        // The offset and the delay do not come from the packets either
        var before = DateTimeOffset.UtcNow;
        var response = await client.QueryAsync(XunitCancellationToken);
        Assert.Equal(before, response.OriginateTimestamp, TimeSpan.FromSeconds(10));
        Assert.Equal(before, response.DestinationTimestamp, TimeSpan.FromSeconds(10));
        Assert.True(response.OriginateTimestamp < response.DestinationTimestamp);
        Assert.InRange(response.ClockOffset, TimeSpan.FromSeconds(-10), TimeSpan.FromSeconds(10));
        Assert.InRange(response.RoundTripDelay, TimeSpan.FromMilliseconds(-1), TimeSpan.FromSeconds(10));

        requests.RemoveAt(QueryCount);
        Assert.HasCount(QueryCount, requests);
        Assert.HasCount(QueryCount, requests.Select(request => BinaryPrimitives.ReadUInt64BigEndian(request.AsSpan(TransmitTimestampOffset))).ToHashSet());

        // Random seconds are within an hour of the clock once in about 600,000 requests: all of them would be if they came from it
        var now = (long)(DateTimeOffset.UtcNow - Era0).TotalSeconds;
        Assert.Contains(requests, request => Math.Abs(BinaryPrimitives.ReadUInt32BigEndian(request.AsSpan(TransmitTimestampOffset)) - now) > 3600);
    }

    [Fact]
    public async Task MeasureServers_AServerThatRefusesIsAFailedServer()
    {
        using var refusingServer = FakeNtpServer.Start(request => [BuildKissOfDeath(request, RateKissCode)]);
        using var server = FakeNtpServer.Start(request => [BuildResponse(request)]);
        NtpClient[] clients = [CreateClient(refusingServer), CreateClient(server)];

        var measurement = await NtpClient.MeasureAsync(clients, new NtpMeasurementOptions { SampleCount = 2, SampleInterval = TimeSpan.Zero }, XunitCancellationToken);

        Assert.Same(clients[1], Assert.Single(measurement.SelectedServers).Client);
        Assert.Equal("RATE", Assert.IsType<NtpKissOfDeathException>(measurement.FailedServers[clients[0]]).KissCode);
    }

    [Fact]
    public async Task MeasureServers_RejectsInvalidLists()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => NtpClient.MeasureAsync(Array.Empty<NtpClient>(), cancellationToken: XunitCancellationToken));
        await Assert.ThrowsAsync<ArgumentException>(() => NtpClient.MeasureAsync([(NtpClient)null!], cancellationToken: XunitCancellationToken));
    }

    [Fact]
    public async Task MeasureServers_HonorsCancellationAfterAnotherServerFailed()
    {
        using var failingServer = FakeNtpServer.Blackhole();
        using var slowServer = FakeNtpServer.Blackhole();
        var failingClient = new NtpClient("127.0.0.1", new NtpClientOptions { Port = failingServer.Port, Timeout = TimeSpan.FromMilliseconds(50) });
        var slowClient = new NtpClient("127.0.0.1", new NtpClientOptions { Port = slowServer.Port, Timeout = TimeSpan.FromSeconds(30) });
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(XunitCancellationToken);
        cts.CancelAfter(TimeSpan.FromMilliseconds(500));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => NtpClient.MeasureAsync([failingClient, slowClient], new NtpMeasurementOptions { SampleCount = 1 }, cts.Token));
    }

    [Fact]
    public void ClockSelection_DiscardsTheFalseticker()
    {
        long[] offsets = [100, 110, 95, 1_000_000];
        long[] rootDistances = [50, 50, 50, 50];
        var selected = new bool[4];

        Assert.True(NtpClockSelection.TrySelect(offsets, rootDistances, maximumRootDistance: 100, selected, out var low, out var high));

        Assert.Equal([true, true, true, false], selected);
        Assert.Equal(60, low);
        Assert.Equal(145, high);

        var (offset, jitter) = NtpClockSelection.Combine(offsets, rootDistances, selected);
        Assert.Equal(102, offset);
        Assert.InRange(jitter, 5, 7);
    }

    [Fact]
    public void ClockSelection_ACandidateAboveTheMaximumRootDistanceIsNotAVote()
    {
        // The interval of the last candidate intersects the ones of the two others, which disagree
        var selected = new bool[3];
        Assert.True(NtpClockSelection.TrySelect([0, 1000, 400], [10, 10, 5000], maximumRootDistance: 5000, selected, out _, out _));
        Assert.Equal([true, true, true], selected);

        Assert.False(NtpClockSelection.TrySelect([0, 1000, 400], [10, 10, 5000], maximumRootDistance: 4999, selected, out _, out _));
        Assert.Equal([false, false, false], selected);

        // Nor does it count to find the majority
        Assert.True(NtpClockSelection.TrySelect([5000, 0, 0], [5000, 10, 10], maximumRootDistance: 4999, selected, out var low, out var high));
        Assert.Equal([false, true, true], selected);
        Assert.Equal(-10, low);
        Assert.Equal(10, high);
    }

    [Fact]
    public void ClockSelection_WeightsByTheInverseOfTheRootDistance()
    {
        long[] offsets = [0, 300];
        long[] rootDistances = [100, 300];
        bool[] selected = [true, true];

        Assert.Equal(75, NtpClockSelection.Combine(offsets, rootDistances, selected).Offset);
    }

    [Fact]
    public void ClockSelection_FailsWithoutAMajority()
    {
        long[] offsets = [0, 1000];
        long[] rootDistances = [10, 10];

        Assert.False(NtpClockSelection.TrySelect(offsets, rootDistances, maximumRootDistance: 100, new bool[2], out _, out _));
    }

    [Fact]
    public void ClockSelection_ASingleCandidateIsSelected()
    {
        var selected = new bool[1];

        Assert.True(NtpClockSelection.TrySelect([42], [0], maximumRootDistance: 100, selected, out var low, out var high));

        Assert.True(selected[0]);
        Assert.Equal(42, low);
        Assert.Equal(42, high);
    }

    // RFC 4493 section 4
    [Theory]
    [InlineData("", "bb1d6929e95937287fa37d129b756746")]
    [InlineData("6bc1bee22e409f96e93d7e117393172a", "070a16b46b4d4144f79bdd9dd04a287c")]
    [InlineData("6bc1bee22e409f96e93d7e117393172aae2d8a571e03ac9c9eb76fac45af8e5130c81c46a35ce411", "dfa66747de9ae63030ca32611497c827")]
    [InlineData("6bc1bee22e409f96e93d7e117393172aae2d8a571e03ac9c9eb76fac45af8e5130c81c46a35ce411e5fbc1191a0a52eff69f2445df4f9b17ad2b417be66c3710", "51f0bebf7e3b9d92fc49741779363cfe")]
    public void AesCmac_MatchesTheTestVectorsOfRfc4493(string message, string expected)
    {
        var key = Convert.FromHexString("2b7e151628aed2a6abf7158809cf4f3c");
        var digest = new byte[16];

        NtpAesCmac.Compute(key, Convert.FromHexString(message), digest);

        Assert.Equal(expected, Convert.ToHexStringLower(digest));
    }

    [Fact]
    public void AuthenticationKey_RejectsInvalidArguments()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new NtpAuthenticationKey(0, NtpAuthenticationAlgorithm.Sha1, [1]));
        Assert.Throws<ArgumentOutOfRangeException>(() => new NtpAuthenticationKey(1, (NtpAuthenticationAlgorithm)42, [1]));
        Assert.Throws<ArgumentException>(() => new NtpAuthenticationKey(1, NtpAuthenticationAlgorithm.Md5, []));
        Assert.Throws<ArgumentException>(() => new NtpAuthenticationKey(1, NtpAuthenticationAlgorithm.AesCmac, new byte[15]));
    }

    [Fact]
    public void AuthenticationKey_CopiesTheKey()
    {
        var bytes = new byte[] { 1, 2, 3 };
        var key = new NtpAuthenticationKey(7, NtpAuthenticationAlgorithm.Sha1, bytes);
        bytes[0] = 42;

        Assert.Equal(7u, key.KeyId);
        Assert.Equal(NtpAuthenticationAlgorithm.Sha1, key.Algorithm);
        Assert.Equal([1, 2, 3], key.Key.ToArray());
    }

    [Theory]
    [InlineData(48, true, 48)]
    [InlineData(52, true, 48)]                // crypto-NAK
    [InlineData(68, true, 48)]                // key identifier and a 16-byte digest
    [InlineData(72, true, 48)]                // key identifier and a 20-byte digest
    [InlineData(47, false, 0)]
    [InlineData(56, false, 0)]
    [InlineData(48 + 28, true, 48 + 28)]      // an extension field, no MAC
    [InlineData(48 + 28 + 20, true, 48 + 28)] // an extension field and a MAC
    public void Mac_FindsTheMacAfterTheExtensionFields(int length, bool isValid, int expectedOffset)
    {
        var packet = new byte[length];
        if (length >= 48 + 28)
        {
            BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(48 + 2), 28);
        }

        Assert.Equal(isValid, NtpMac.TryGetMacOffset(packet, out var macOffset));
        Assert.Equal(expectedOffset, macOffset);
    }

    [Theory]
    [InlineData(15)] // shorter than the minimum
    [InlineData(30)] // not a multiple of 4
    [InlineData(64)] // longer than the packet
    public void Mac_RejectsMalformedExtensionFields(int extensionLength)
    {
        var packet = new byte[48 + 32];
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(48 + 2), (ushort)extensionLength);

        Assert.False(NtpMac.TryGetMacOffset(packet, out _));
    }

    [Fact]
    public async Task Query_Authenticated_SendsAMacAndAcceptsAnAuthenticatedReply()
    {
        var keyBytes = "secret"u8.ToArray();
        byte[]? receivedRequest = null;
        using var server = FakeNtpServer.Start(request =>
        {
            receivedRequest = request;
            return [AppendMd5Mac(BuildResponse(request), keyId: 5, keyBytes)];
        });

        var response = await CreateClient(server, options => options.AuthenticationKey = new NtpAuthenticationKey(5, NtpAuthenticationAlgorithm.Md5, keyBytes)).QueryAsync(XunitCancellationToken);

        Assert.Equal(2, response.Stratum);
        Assert.NotNull(receivedRequest);
        Assert.HasCount(PacketSize + 20, receivedRequest);
        Assert.Equal(receivedRequest, AppendMd5Mac(receivedRequest[..PacketSize], keyId: 5, keyBytes));
    }

    [Theory]
    [InlineData("unauthenticated", "it is not authenticated")]
    [InlineData("wrong-key", "its MAC is not valid")]
    [InlineData("wrong-key-id", "its MAC is not valid")]
    [InlineData("crypto-nak", "crypto-NAK")]
    [InlineData("tampered", "its MAC is not valid")]
    public async Task Query_Authenticated_RejectsRepliesThatAreNotAuthenticated(string kind, string expectedReason)
    {
        var keyBytes = "secret"u8.ToArray();
        using var server = FakeNtpServer.Start(request =>
        {
            var response = BuildResponse(request);
            return kind switch
            {
                "unauthenticated" => [response],
                "wrong-key" => [AppendMd5Mac(response, keyId: 5, "other"u8.ToArray())],
                "wrong-key-id" => [AppendMd5Mac(response, keyId: 6, keyBytes)],
                "crypto-nak" => [[.. response, 0, 0, 0, 0]],
                _ => [Tamper(AppendMd5Mac(response, keyId: 5, keyBytes))],
            };
        });

        var exception = await Assert.ThrowsAsync<TimeoutException>(() => CreateClient(server, options => options.AuthenticationKey = new NtpAuthenticationKey(5, NtpAuthenticationAlgorithm.Md5, keyBytes)).QueryAsync(XunitCancellationToken));

        Assert.Contains(expectedReason, exception.Message);

        static byte[] Tamper(byte[] packet)
        {
            packet[TransmitTimestampOffset] ^= 0x01;
            return packet;
        }
    }

    [Fact]
    public async Task Query_Authenticated_IgnoresARefusalThatIsNotAuthenticated()
    {
        var keyBytes = "secret"u8.ToArray();
        using var server = FakeNtpServer.Start(request =>
        [
            BuildKissOfDeath(request, DenyKissCode),
            AppendMd5Mac(BuildKissOfDeath(request, DenyKissCode), keyId: 5, "other"u8.ToArray()),
            AppendMd5Mac(BuildResponse(request, stratum: 4), keyId: 5, keyBytes),
        ]);

        var response = await CreateClient(server, options => options.AuthenticationKey = new NtpAuthenticationKey(5, NtpAuthenticationAlgorithm.Md5, keyBytes)).QueryAsync(XunitCancellationToken);

        Assert.Equal(4, response.Stratum);
    }

    [Fact]
    public async Task Query_Authenticated_AnAuthenticatedRefusalThrows()
    {
        var keyBytes = "secret"u8.ToArray();
        using var server = FakeNtpServer.Start(request => [AppendMd5Mac(BuildKissOfDeath(request, DenyKissCode), keyId: 5, keyBytes)]);

        var exception = await Assert.ThrowsAsync<NtpKissOfDeathException>(() => CreateClient(server, options => options.AuthenticationKey = new NtpAuthenticationKey(5, NtpAuthenticationAlgorithm.Md5, keyBytes)).QueryAsync(XunitCancellationToken));

        Assert.Equal("DENY", exception.KissCode);
    }

    [Fact]
    public async Task Query_Authenticated_IsEnforcedWhenValidationIsDisabled()
    {
        using var server = FakeNtpServer.Start(request => [BuildResponse(request)]);

        await Assert.ThrowsAsync<TimeoutException>(() => CreateClient(server, options =>
        {
            options.ValidateResponse = false;
            options.AuthenticationKey = new NtpAuthenticationKey(5, NtpAuthenticationAlgorithm.Md5, "secret"u8);
        }).QueryAsync(XunitCancellationToken));
    }

    [Fact]
    public async Task Query_Unauthenticated_IgnoresAMacInTheReply()
    {
        using var server = FakeNtpServer.Start(request => [AppendMd5Mac(BuildResponse(request), keyId: 5, "secret"u8.ToArray())]);

        var response = await CreateClient(server).QueryAsync(XunitCancellationToken);

        Assert.Equal(2, response.Stratum);
    }

    /// <summary>Appends an RFC 5905 MD5 MAC, computed independently of the library: MD5(key || packet).</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5351:Do Not Use Broken Cryptographic Algorithms", Justification = "The MAC of RFC 5905")]
    private static byte[] AppendMd5Mac(byte[] packet, uint keyId, byte[] key)
    {
        var keyIdBytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(keyIdBytes, keyId);
        return [.. packet, .. keyIdBytes, .. MD5.HashData([.. key, .. packet])];
    }

    /// <summary>A UDP server that answers with whatever bytes the test tells it to.</summary>
    /// <summary>A clock and an elapsed time that change independently, as when the clock is set or the machine is suspended.</summary>
    private sealed class ManualTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        private readonly Lock _lock = new();
        private DateTimeOffset _utcNow = utcNow;
        private long _timestamp;

        /// <summary>Gets or sets how much time passes after each read.</summary>
        public TimeSpan PauseAfterRead
        {
            get
            {
                lock (_lock)
                {
                    return field;
                }
            }

            set
            {
                lock (_lock)
                {
                    field = value;
                }
            }
        }

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override DateTimeOffset GetUtcNow()
        {
            lock (_lock)
            {
                var result = _utcNow;
                Advance(PauseAfterRead, PauseAfterRead);
                return result;
            }
        }

        public override long GetTimestamp()
        {
            lock (_lock)
            {
                var result = _timestamp;
                Advance(PauseAfterRead, PauseAfterRead);
                return result;
            }
        }

        public void Advance(TimeSpan clock, TimeSpan elapsed)
        {
            lock (_lock)
            {
                _utcNow += clock;
                _timestamp += elapsed.Ticks;
            }
        }
    }

    private sealed class FakeNtpServer : IDisposable
    {
        private readonly UdpClient _udpClient;
        private readonly Func<byte[], byte[][]> _responder;
        private readonly bool _replyFromDifferentSocket;
        private readonly CancellationTokenSource _cts = new();

        private FakeNtpServer(IPEndPoint endpoint, Func<byte[], byte[][]> responder, bool replyFromDifferentSocket)
        {
            _responder = responder;
            _replyFromDifferentSocket = replyFromDifferentSocket;
            _udpClient = new UdpClient(endpoint);
            Port = ((IPEndPoint)_udpClient.Client.LocalEndPoint!).Port;

            _ = RunAsync();
        }

        public int Port { get; }

        public static FakeNtpServer Start(Func<byte[], byte[][]> responder, bool replyFromDifferentSocket = false)
            => new(new IPEndPoint(IPAddress.Loopback, 0), responder, replyFromDifferentSocket);

        /// <summary>Starts two servers on the same port of two addresses.</summary>
        public static (FakeNtpServer First, FakeNtpServer Second) StartPair(IPAddress firstAddress, Func<byte[], byte[][]> firstResponder, IPAddress secondAddress, Func<byte[], byte[][]> secondResponder)
        {
            for (var attempt = 0; attempt < 20; attempt++)
            {
                var first = new FakeNtpServer(new IPEndPoint(firstAddress, 0), firstResponder, replyFromDifferentSocket: false);
                try
                {
                    var second = new FakeNtpServer(new IPEndPoint(secondAddress, first.Port), secondResponder, replyFromDifferentSocket: false);
                    return (first, second);
                }
                catch (SocketException)
                {
                    first.Dispose();
                }
            }

            throw new InvalidOperationException("Could not bind the same port on both addresses");
        }

        public static FakeNtpServer Blackhole() => Start(_ => []);

        private async Task RunAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                UdpReceiveResult result;
                try
                {
                    result = await _udpClient.ReceiveAsync(_cts.Token).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    break;
                }

                foreach (var response in _responder(result.Buffer))
                {
                    try
                    {
                        if (_replyFromDifferentSocket)
                        {
                            using var other = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
                            await other.SendAsync(response, response.Length, result.RemoteEndPoint).ConfigureAwait(false);
                        }
                        else
                        {
                            await _udpClient.SendAsync(response, response.Length, result.RemoteEndPoint).ConfigureAwait(false);
                        }
                    }
                    catch (Exception)
                    {
                        break;
                    }
                }
            }
        }

        public void Dispose()
        {
            _cts.Cancel();
            _udpClient.Dispose();
            _cts.Dispose();
        }
    }

    /// <summary>Binds the same port on both loopback addresses, and never answers on either.</summary>
    private sealed class DualStackBlackhole : IDisposable
    {
        private readonly UdpClient _v4;
        private readonly UdpClient _v6;

        private DualStackBlackhole(UdpClient v4, UdpClient v6, int port)
        {
            _v4 = v4;
            _v6 = v6;
            Port = port;
        }

        public int Port { get; }

        public static DualStackBlackhole Start()
        {
            for (var attempt = 0; attempt < 20; attempt++)
            {
                var v4 = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
                var port = ((IPEndPoint)v4.Client.LocalEndPoint!).Port;
                try
                {
                    var v6 = new UdpClient(new IPEndPoint(IPAddress.IPv6Loopback, port));
                    return new DualStackBlackhole(v4, v6, port);
                }
                catch (SocketException)
                {
                    v4.Dispose();
                }
            }

            throw new InvalidOperationException("Could not bind the same port on both loopback addresses");
        }

        public void Dispose()
        {
            _v4.Dispose();
            _v6.Dispose();
        }
    }
}
