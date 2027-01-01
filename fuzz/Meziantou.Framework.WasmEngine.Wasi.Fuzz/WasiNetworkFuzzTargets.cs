using System.Buffers.Binary;
using System.IO.Pipelines;
using System.Net;
using System.Net.Sockets;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WasmEngine.Components;
using Meziantou.Framework.WasmEngine.Wasi.Components;
using Meziantou.Framework.WasmEngine.Wasi.Internal;

namespace Meziantou.Framework.WasmEngine.Wasi.Fuzz;

/// <summary>
/// The targets of <c>wasi:sockets</c> and <c>wasi:http</c> of WASI 0.3:
/// <list type="bullet">
/// <item>The syntax of the HTTP fields, paths, authorities, schemes and content lengths never throws, and agrees with its definitions.</item>
/// <item>The addresses of the sockets (<c>ip-socket-address</c>) round-trip through <see cref="IPEndPoint"/>, and a scope id does not hide an address from the checks.</item>
/// <item>The hosts of <see cref="WasiHostHttpClientOptions.AllowHosts"/> allow their own URI, and no other host. A URI without a valid host is never allowed.</item>
/// <item>The size of the HTTP fields in the limit is the size of the fields that are not released.</item>
/// <item>The standard input gives the bytes of the host in order, whatever the reads, the polls and the bytes that are given
/// back. <c>fd_read</c> returns as soon as it has a byte, never waits with the flag <c>NONBLOCK</c>, and returns 0 bytes only at the end.</item>
/// <item>The sockets of a <see cref="WasiInMemoryNetwork"/> only fail with a <see cref="SocketException"/>, never bind two
/// sockets to the same port of the same address, and deliver the datagrams and the bytes they send.</item>
/// </list>
/// </summary>
public static class WasiNetworkFuzzTargets
{
    private const int MaxOperations = 64;
    private const int MaxInputVectors = 4;
    private const uint InputResultAddress = MaxInputVectors * 8;
    private const int InputBufferAddress = (MaxInputVectors * 8) + 4;

    /// <summary>The waits of a read of the standard input whose bytes are in the stream of the host: 20 seconds, for a busy machine, and less than the timeout of the fuzzer.</summary>
    private const int MaxInputWaits = 400;

    private static readonly string[] HttpTokens = ["\n", "/", "?", "#", "%20", ":", "@", "[", "]", "::1", "127.0.0.1", "example.com", ":8080", ":99999", "*", "http", "https", "coap+tcp", "content-type", "content-length", "transfer-encoding", "0", "9", "18446744073709551616", "-", "+", "\r\n", "\t", " ", "\u0080", "é", "<", "{", "\""];

    private static readonly IPAddress[] Addresses = [IPAddress.Loopback, IPAddress.Any, IPAddress.IPv6Loopback, IPAddress.IPv6Any, IPAddress.Parse("127.0.0.2"), IPAddress.Parse("192.0.2.1")];

    private static readonly int[] Ports = [0, 1000, 1001, 49152];

    private static IEnumerable<(string Name, byte[] Data)> GetHttpSeeds()
    {
        // The inputs of the unit tests of the syntax
        yield return FuzzSeed.FromText("names", "content-type\nX-Custom_1!\n\nbad name\nbad:name");
        yield return FuzzSeed.FromText("paths", "/a/b?c=d&e\n?foo\n/café\na/b\n/a b\n/<\n/a#b");
        yield return FuzzSeed.FromText("authorities", "example.com:8080\nuser@[::1]:443\nexample.com/path\nexample.com:99999\n[not-ipv6]");
        yield return FuzzSeed.FromText("schemes", "coap+tcp\n1http\nHTTPS");
        yield return FuzzSeed.FromText("content-lengths", "0\n48\n 48\t\n999999999999999999\n1000000000000000000\n-1\n+1\n4 8\n48, 48\n0x10");
    }

    [FuzzTarget("wasi-http-syntax")]
    [FuzzSeedSource(nameof(GetHttpSeeds))]
    [FuzzDictionary(nameof(HttpTokens))]
    internal static void HttpSyntaxTarget(string input)
    {
        foreach (var text in input.Split('\n'))
        {
            var isToken = text.Length > 0 && text.All(WasiHttpSyntax.IsTokenCharacter);
            FuzzAssert.Equal(isToken, WasiHttpSyntax.IsValidFieldName(text), "IsValidFieldName(" + FuzzAssert.Format(text) + ")");

            if (WasiHttpSyntax.IsValidPathWithQuery(text))
            {
                var path = WasiHttpSyntax.RemoveFragment(text);
                FuzzAssert.True(WasiHttpSyntax.IsValidPathWithQuery(path), "The path without fragment of a valid path is valid: " + FuzzAssert.Format(text));
                FuzzAssert.False(path.Any(c => c is <= ' ' or '\x7F' or '#'), "A valid path has no spaces, control characters or fragment: " + FuzzAssert.Format(text));
            }

            if (WasiHttpSyntax.IsValidAuthority(text))
            {
                FuzzAssert.False(text.Any(c => c is '/' or '?' or '#' or <= ' '), "A valid authority has no path, query, fragment or space: " + FuzzAssert.Format(text));
            }

            FuzzAssert.Equal(text.Length > 0 && Uri.CheckSchemeName(text), WasiHttpSyntax.IsValidScheme(text), "IsValidScheme(" + FuzzAssert.Format(text) + ")");
            _ = WasiHttpSyntax.IsValidFieldValue(System.Text.Encoding.Latin1.GetBytes(text));
            CheckContentLength(System.Text.Encoding.Latin1.GetBytes(text));
        }

        // The lines are the values of the fields of a message: all of them are the same length, or the message is not valid
        var fields = input.Split('\n').Select(text => ("content-length", Value: System.Text.Encoding.Latin1.GetBytes(text))).ToArray();
        var lengths = fields.Select(field => WasiHttpSyntax.TryParseContentLength(field.Value, out var length) ? length : (long?)null).Distinct().ToArray();
        FuzzAssert.Equal(lengths is [not null], WasiHttp.TryGetContentLength(fields, out var contentLength), "The lengths of a message");
        if (lengths is [{ } expected])
        {
            FuzzAssert.Equal(expected, contentLength!.Value, "The length of a message");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetHostSeeds()
    {
        yield return FuzzSeed.FromText("names", "api.example.com\napi.example.com:8443\nhttps://api.example.com\nHTTPS://api.example.com:8443/");
        yield return FuzzSeed.FromText("addresses", "::1\n[::1]\n[0:0:0:0:0:0:0:1]:8080\nhttp://[::1]:8080\n127.0.0.1:80\n[fe80::1%3]:80");
        yield return FuzzSeed.FromText("invalid", "api.example.com:\napi.example.com:0\napi.example.com:65536\nftp://api.example.com\nhttps://api.example.com/path\nhttps://user@api.example.com");
    }

    [FuzzTarget("wasi-http-allowed-hosts")]
    [FuzzSeedSource(nameof(GetHostSeeds))]
    [FuzzDictionary(nameof(HttpTokens))]
    internal static void AllowedHostsTarget(string input)
    {
        foreach (var text in input.Split('\n'))
        {
            WasiHttpRequestCheck check;
            try
            {
                check = WasiHostHttpClientOptions.AllowHosts(text);
            }
            catch (ArgumentException)
            {
                continue;
            }

            // An item allows one host: a URI can write its name with other characters (escapes, format characters)
            using var first = new HttpRequestMessage(HttpMethod.Get, "https://example.com/");
            using var second = new HttpRequestMessage(HttpMethod.Get, "https://127.0.0.1/");
            FuzzAssert.False(check(first) && check(second), "Two hosts are allowed by " + FuzzAssert.Format(text));

            // The host as a URI writes it
            if (!Uri.TryCreate("http://" + text + "/", UriKind.Absolute, out var uri))
                continue;

            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            var authority = GetAuthority(uri);
            if (string.IsNullOrEmpty(authority))
            {
                FuzzAssert.False(check(request), "A URI without a valid host is allowed by " + FuzzAssert.Format(text));
            }
            else if (authority == text)
            {
                FuzzAssert.True(check(request), "The host is allowed: " + FuzzAssert.Format(text));

                using var otherPort = new HttpRequestMessage(HttpMethod.Get, new UriBuilder(uri) { Port = uri.Port == 1 ? 2 : 1 }.Uri);
                FuzzAssert.Equal(uri.IsDefaultPort, check(otherPort), "Another port, with " + FuzzAssert.Format(text));
            }
        }
    }

    /// <summary>Returns the authority of a URI, or null when its host is not valid.</summary>
    private static string? GetAuthority(Uri uri)
    {
#if NET11_0_OR_GREATER
        return uri.Authority;
#else
        // System.Uri of .NET 10 creates a URI for some IPv6 addresses that are not valid, such as "[1:2:3:4:5:6:7:8:/64]",
        // and throws an IndexOutOfRangeException when it reads the host. The URI is made by the target
        try
        {
            return uri.Authority;
        }
        catch (IndexOutOfRangeException)
        {
            return null;
        }
#endif
    }

    private static IEnumerable<(string Name, byte[] Data)> GetFieldsSeeds()
    {
        // Add, clone, set and delete a field, then release the fields
        yield return ("clone", [0, 0, 5, 0, 1, 3, 3, 0, 0, 1, 1, 4, 2, 0, 0, 5, 1, 0, 5, 0, 0]);
        yield return ("share", [0, 0, 5, 4, 0, 0, 5, 0, 0, 5, 1, 0]);
        yield return ("limit", [0, 0, 255, 0, 0, 255, 0, 0, 255, 0, 0, 255, 0, 0, 255, 3, 0, 0]);
    }

    /// <summary>The input is a sequence of operations: a byte of the operation, a byte of the fields and of the name, and a byte of the length of the value.</summary>
    [FuzzTarget("wasi-http-fields")]
    [FuzzSeedSource(nameof(GetFieldsSeeds))]
    internal static void FieldsTarget(ReadOnlySpan<byte> data)
    {
        const long Maximum = 1000;
        string[] names = ["a", "Content-Type", "content-type", "X-Name"];
        var limit = new WasiSizeLimit(Maximum);

        // The fields, and the entries that they share with the fields of the same message
        var fields = new List<(WasiHttpFields Fields, List<(string Name, byte[] Value)> Model)>();
        for (var count = 0; count < MaxOperations && !data.IsEmpty; count++)
        {
            var operation = FuzzReader.ReadByte(ref data) % 6;
            var selector = FuzzReader.ReadByte(ref data);
            var value = new byte[FuzzReader.ReadByte(ref data)];
            var name = FuzzReader.Pick(names, (byte)(selector / 16));
            if (fields.Count == 0)
            {
                fields.Add((new WasiHttpFields(limit), []));
            }

            var index = selector % 16 % fields.Count;
            var (target, model) = fields[index];
            var size = limit.Size;
            switch (operation)
            {
                case 0:
                    if (target.TryAdd(name, value))
                    {
                        model.Add((name.ToLowerInvariant(), value));
                    }
                    else
                    {
                        FuzzAssert.True(size + WasiHttpFields.GetSize(name, value) > Maximum, "A field that fits is added");
                    }

                    break;

                case 1:
                    if (target.TrySet(name, value, value))
                    {
                        model.RemoveAll(entry => string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase));
                        model.AddRange([(name.ToLowerInvariant(), value), (name.ToLowerInvariant(), value)]);
                    }

                    break;

                case 2:
                    target.Remove(name);
                    model.RemoveAll(entry => string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase));
                    break;

                case 3:
                    if (target.TryClone(limit) is { } clone)
                    {
                        fields.Add((clone, [.. model]));
                    }

                    break;

                case 4:
                    fields.Add((target.Share(), model));
                    break;

                default:
                    target.Release();
                    fields.RemoveAt(index);
                    break;
            }

            foreach (var (actual, expected) in fields)
            {
                FuzzAssert.True(actual.Entries.SequenceEqual(expected), "The entries of the fields");
            }

            var expectedSize = fields.Select(entry => entry.Model).Distinct(ReferenceEqualityComparer.Instance).Cast<List<(string Name, byte[] Value)>>().Sum(entries => entries.Sum(entry => WasiHttpFields.GetSize(entry.Name, entry.Value)));
            FuzzAssert.Equal(expectedSize, limit.Size, "The size of the fields");
            FuzzAssert.True(expectedSize <= Maximum, "The size of the fields is limited");
        }

        fields.ForEach(entry => entry.Fields.Release());
        FuzzAssert.Equal(0L, limit.Size, "The size of the fields that are released");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetInputSeeds()
    {
        yield return ("read", [0, 10, 1, 4, 1, 100, 1, 1]);
        yield return ("unread", [0, 10, 1, 8, 2, 3, 3, 0, 0, 5, 1, 20]);
        yield return ("unread-during-a-read", [0, 4, 1, 100, 3, 0, 2, 2, 0, 5, 1, 100]);

        // fd_read: the vectors 1+1 and 1+100 with one byte, and 0+2+100 with five bytes
        yield return ("vectors-filled-by-the-available-bytes", [0, 1, 5, 2, 1, 1, 0, 1, 5, 2, 1, 100, 0, 5, 5, 3, 0, 2, 100]);

        // With NONBLOCK: no byte yet, then the bytes, then vectors without bytes
        yield return ("non-blocking", [4, 1, 100, 0, 5, 3, 0, 4, 3, 0, 2, 100, 4, 2, 0, 0, 4, 1, 1]);
        yield return ("non-blocking-then-blocking", [4, 2, 1, 1, 0, 5, 5, 2, 1, 1, 4, 2, 1, 1, 5, 1, 100]);
    }

    /// <summary>
    /// The input is a sequence of operations: a byte of the operation, and a byte of the number of bytes. For <c>fd_read</c>,
    /// with the flag <c>NONBLOCK</c> (4) or without it (5), it is the number of vectors, followed by a byte for the size of each one.
    /// </summary>
    [FuzzTarget("wasi-standard-input")]
    [FuzzSeedSource(nameof(GetInputSeeds))]
    internal static void StandardInputTarget(ReadOnlySpan<byte> data)
    {
        var pipe = new Pipe(new PipeOptions(pauseWriterThreshold: 0));
        using var stream = pipe.Reader.AsStream();
        using var input = (WasiStandardInput)WasiStandardInput.Create(stream)!;

        // fd_read checks the interruption of the store each time that it waits, at most 50 ms
        var remainingWaits = 0;
        using var store = WasiFuzzTargets.Runtime.CreateStore(new WasmStoreOptions { CheckInterrupt = () => FuzzAssert.True(remainingWaits-- > 0, "fd_read waits for bytes") });
        using var wasi = new WasiImplementation(new WasiOptions { StandardInput = input });
        wasi.CurrentStore = store;
        var memory = new byte[InputBufferAddress + (MaxInputVectors * byte.MaxValue)];

        var written = new List<byte>();
        var read = new List<byte>();
        var buffer = new byte[256];
        for (var count = 0; count < MaxOperations && !data.IsEmpty; count++)
        {
            var operation = FuzzReader.ReadByte(ref data) % 6;
            var length = FuzzReader.ReadByte(ref data);
            switch (operation)
            {
                case 0:
                    var bytes = new byte[length];
                    for (var i = 0; i < bytes.Length; i++)
                    {
                        bytes[i] = (byte)(written.Count + i);
                    }

                    written.AddRange(bytes);
                    pipe.Writer.WriteAsync(bytes).AsTask().GetAwaiter().GetResult();
                    break;

                case 1:
                    if (input.TryRead(buffer.AsSpan(0, length), out var received))
                    {
                        FuzzAssert.True(received > 0 || length == 0, "The input is not at its end");
                        read.AddRange(buffer.AsSpan(0, received));
                    }

                    break;

                case 2:
                    var unread = Math.Min(length, read.Count);
                    WasiStandardInput.Unread(input, read.TakeLast(unread).ToArray());
                    read.RemoveRange(read.Count - unread, unread);
                    break;

                case 3:
                    FuzzAssert.False(input.IsReady() && written.Count == read.Count, "The input is ready without bytes");
                    break;

                default:
                    var sizes = new byte[length % (MaxInputVectors + 1)];
                    for (var i = 0; i < sizes.Length; i++)
                    {
                        sizes[i] = FuzzReader.ReadByte(ref data);
                    }

                    // A read without the flag waits for the first byte: the host must have one
                    var nonBlocking = operation == 4 || written.Count == read.Count;
                    if (ReadVectors(nonBlocking, sizes) is { } total)
                    {
                        FuzzAssert.True(total > 0 || sizes.All(size => size == 0), "The input is not at its end");
                    }

                    break;
            }
        }

        // The end of the input is a read of 0 bytes, with the flag or without it
        pipe.Writer.Complete();
        for (var nonBlocking = true; ReadVectors(nonBlocking, [1, 0, 200]) is not 0; nonBlocking = !nonBlocking)
        {
        }

        FuzzAssert.Equal(0, ReadVectors(nonBlocking: true, [1]) ?? -1, "A read after the end of the input");
        FuzzAssert.True(written.SequenceEqual(read), "The bytes are read in order");

        // Calls fd_read: returns the number of bytes, or null when a non-blocking read has no byte yet
        int? ReadVectors(bool nonBlocking, byte[] sizes)
        {
            var address = InputBufferAddress;
            for (var i = 0; i < sizes.Length; i++)
            {
                BinaryPrimitives.WriteInt32LittleEndian(memory.AsSpan(i * 8), address);
                BinaryPrimitives.WriteInt32LittleEndian(memory.AsSpan((i * 8) + 4), sizes[i]);
                address += sizes[i];
            }

            var requested = address - InputBufferAddress;
            var available = input.AvailableBytes;
            FuzzAssert.Equal(WasiErrno.Success, wasi.FdFdstatSetFlags(0, nonBlocking ? WasiRights.FdFlagNonblock : (ushort)0), "fd_fdstat_set_flags");
            remainingWaits = nonBlocking ? 0 : MaxInputWaits;
            var errno = wasi.FdRead(memory, 0, 0, (uint)sizes.Length, InputResultAddress);
            if (errno == WasiErrno.Again)
            {
                FuzzAssert.True(nonBlocking && requested > 0 && available == 0, "fd_read has no byte yet");
                return null;
            }

            FuzzAssert.Equal(WasiErrno.Success, errno, "fd_read");
            var received = BinaryPrimitives.ReadInt32LittleEndian(memory.AsSpan((int)InputResultAddress));
            FuzzAssert.True(received >= Math.Min(available, requested) && received <= requested, "fd_read returns the bytes that are available");
            read.AddRange(memory.AsSpan(InputBufferAddress, received));
            return received;
        }
    }

    /// <summary>Checks the parsing of a <c>content-length</c> field against <see cref="long.Parse(string, IFormatProvider)"/>, and its check against the body.</summary>
    private static void CheckContentLength(byte[] value)
    {
        var text = System.Text.Encoding.Latin1.GetString(value).Trim(' ', '\t');
        var isValid = text.Length is > 0 and <= 18 && text.All(char.IsAsciiDigit);
        FuzzAssert.Equal(isValid, WasiHttpSyntax.TryParseContentLength(value, out var length), "TryParseContentLength(" + FuzzAssert.Format(text) + ")");
        FuzzAssert.True(WasiHttp.HasValidContentLength([], 1, HttpMethod.Get, 200), "A response without content-length can have any body");
        if (!isValid)
        {
            FuzzAssert.False(WasiHttp.HasValidContentLength([("content-length", value)], 0, HttpMethod.Get, 200), "A content-length that is not a number is not valid: " + FuzzAssert.Format(text));
            return;
        }

        FuzzAssert.Equal(long.Parse(text, System.Globalization.CultureInfo.InvariantCulture), length, "The content length of " + FuzzAssert.Format(text));
        FuzzAssert.True(WasiHttp.HasValidContentLength([("Content-Length", value), ("content-length", "0"u8.ToArray()), ("content-length", value)], length, HttpMethod.Get, 200) == (length == 0), "Two different content-length are not valid: " + FuzzAssert.Format(text));
        FuzzAssert.True(WasiHttp.HasValidContentLength([("content-length", value)], length, HttpMethod.Get, 200), "The body has the declared length: " + FuzzAssert.Format(text));
        FuzzAssert.False(WasiHttp.HasValidContentLength([("content-length", value)], length + 1, HttpMethod.Get, 200), "The body is longer than the declared length: " + FuzzAssert.Format(text));
        FuzzAssert.True(WasiHttp.HasValidContentLength([("content-length", value)], 0, HttpMethod.Head, 200), "The response to HEAD has no body: " + FuzzAssert.Format(text));
        FuzzAssert.False(WasiHttp.HasValidContentLength([("content-length", value)], 1, HttpMethod.Get, 304), "The response 304 has no body: " + FuzzAssert.Format(text));
    }

    private static IEnumerable<(string Name, byte[] Data)> GetAddressSeeds()
    {
        yield return ("ipv4", [0, 0x1F, 0x90, 127, 0, 0, 1]);
        yield return ("ipv6-mapped", [1, 0x01, 0xBB, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0xFF, 0xFF, 127, 0, 0, 1, 4, 0, 0, 0]);
        yield return ("ipv6-link-local", [1, 0x01, 0xBB, 0xFE, 0x80, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 4, 0, 0, 0]);
        yield return ("ipv6", [1, 0x01, 0xBB, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 3]);
    }

    /// <summary>The input is the family (even: IPv4), the port (2 bytes), the address (4 or 16 bytes), and the scope of an IPv6 address (4 bytes).</summary>
    [FuzzTarget("wasi-socket-address")]
    [FuzzSeedSource(nameof(GetAddressSeeds))]
    internal static void SocketAddressTarget(ReadOnlySpan<byte> data)
    {
        var isV6 = (FuzzReader.ReadByte(ref data) & 1) == 1;
        var port = (ushort)((FuzzReader.ReadByte(ref data) << 8) | FuzzReader.ReadByte(ref data));
        var parts = new ComponentValue[isV6 ? 8 : 4];
        for (var i = 0; i < parts.Length; i++)
        {
            parts[i] = isV6 ? ComponentValue.FromU16((ushort)((FuzzReader.ReadByte(ref data) << 8) | FuzzReader.ReadByte(ref data))) : ComponentValue.FromU8(FuzzReader.ReadByte(ref data));
        }

        var scope = (uint)(FuzzReader.ReadByte(ref data) | (FuzzReader.ReadByte(ref data) << 8) | (FuzzReader.ReadByte(ref data) << 16) | (FuzzReader.ReadByte(ref data) << 24));
        var value = isV6
            ? ComponentValue.FromCase("ipv6", ComponentValue.FromRecord(ComponentValue.FromU16(port), ComponentValue.FromU32(0), ComponentValue.FromTuple(parts), ComponentValue.FromU32(scope)))
            : ComponentValue.FromCase("ipv4", ComponentValue.FromRecord(ComponentValue.FromU16(port), ComponentValue.FromTuple(parts)));

        var endPoint = WasiSockets.ToEndPoint(value);
        FuzzAssert.Equal(port, endPoint.Port, "The port");
        FuzzAssert.Equal(isV6 ? AddressFamily.InterNetworkV6 : AddressFamily.InterNetwork, endPoint.AddressFamily, "The family");
        var addressBytes = endPoint.Address.GetAddressBytes();
        for (var i = 0; i < parts.Length; i++)
        {
            FuzzAssert.Equal(isV6 ? parts[i].AsU16() : parts[i].AsU8(), isV6 ? (addressBytes[i * 2] << 8) | addressBytes[(i * 2) + 1] : addressBytes[i], "A part of the address");
        }

        // The scope id stays on the addresses that use it only: the other ones are the same address for the checks
        var usesScope = endPoint.Address.IsIPv6LinkLocal || endPoint.Address.IsIPv6SiteLocal || endPoint.Address.IsIPv6Multicast;
        if (isV6)
        {
            FuzzAssert.Equal(usesScope ? scope : 0, (uint)endPoint.Address.ScopeId, "The scope of " + endPoint);
        }

        var withoutScope = new IPAddress(addressBytes);
        var normalized = WasiAddresses.Normalize(endPoint.Address);
        FuzzAssert.Equal(withoutScope.Equals(IPAddress.IPv6Loopback) || (withoutScope.IsIPv4MappedToIPv6 ? withoutScope.MapToIPv4() : withoutScope) is { AddressFamily: AddressFamily.InterNetwork } ipv4 && ipv4.GetAddressBytes()[0] == 127, IPAddress.IsLoopback(normalized), "The loopback address " + endPoint);
        var isPublic = WasiHostNetworkOptions.AllowPublicAddresses(new IPEndPoint(IPAddress.Parse(endPoint.Address.ToString()), port), WasiSocketAddressUse.TcpConnect);
        FuzzAssert.False(isPublic && (IPAddress.IsLoopback(normalized) || WasiAddresses.IsUnspecified(normalized) || usesScope || normalized.IsIPv6UniqueLocal), "The address is not public: " + endPoint);
        FuzzAssert.Equal(isPublic, WasiAddresses.IsPublic(normalized), "The address is public: " + endPoint);
        var roundTrip = WasiSockets.ToEndPoint(WasiSockets.FromEndPoint(endPoint));
        FuzzAssert.True(roundTrip.Equals(endPoint) && (!isV6 || roundTrip.Address.ScopeId == endPoint.Address.ScopeId), "The address round-trips: " + endPoint + " gave " + roundTrip);
    }

    private enum NetworkOperation
    {
        CreateTcp,
        CreateUdp,
        Bind,
        Listen,
        Connect,
        SendDatagram,
        Dispose,
        Count,
    }

    private static IEnumerable<(string Name, byte[] Data)> GetNetworkSeeds()
    {
        // A listener and a connection; two UDP sockets that exchange a datagram; two sockets on the same port
        yield return ("tcp", [0, 0, 0, 2, 0, 0, 0, 3, 0, 0, 0, 0, 0, 0, 4, 1, 0, 0]);
        yield return ("udp", [1, 0, 0, 1, 0, 0, 2, 0, 0, 0, 2, 1, 0, 0, 5, 1, 0, 0]);
        yield return ("conflict", [0, 0, 0, 0, 0, 0, 2, 0, 0, 1, 2, 1, 1, 1]);
    }

    /// <summary>The input is a sequence of operations: a byte of the operation, a byte of the socket, and two bytes of the address and the port.</summary>
    [FuzzTarget("wasi-memory-network")]
    [FuzzSeedSource(nameof(GetNetworkSeeds))]
    internal static void MemoryNetworkTarget(ReadOnlySpan<byte> data)
    {
        var network = new WasiInMemoryNetwork();
        var tcp = new List<WasiTcpSocket>();
        var udp = new List<WasiUdpSocket>();
        var listeners = new HashSet<WasiTcpSocket>();
        var accepted = new HashSet<WasiTcpSocket>();
        try
        {
            for (var count = 0; count < MaxOperations && !data.IsEmpty; count++)
            {
                var operation = (NetworkOperation)(FuzzReader.ReadByte(ref data) % (int)NetworkOperation.Count);
                var index = FuzzReader.ReadByte(ref data);
                var address = FuzzReader.Pick(Addresses, FuzzReader.ReadByte(ref data));
                var endPoint = new IPEndPoint(address, FuzzReader.Pick(Ports, FuzzReader.ReadByte(ref data)));
                try
                {
                    Run(operation, index, endPoint);
                }
                catch (SocketException)
                {
                    // An error of the operation (an address in use, a connection refused, ...)
                }

                // The accepted sockets share the port of their listener
                CheckBindings(tcp.Where(socket => !accepted.Contains(socket)).Select(socket => socket.LocalEndPoint));
                CheckBindings(udp.Select(socket => socket.LocalEndPoint));
            }
        }
        finally
        {
            tcp.ForEach(socket => socket.Dispose());
            udp.ForEach(socket => socket.Dispose());
        }

        void Run(NetworkOperation operation, byte index, IPEndPoint endPoint)
        {
            switch (operation)
            {
                case NetworkOperation.CreateTcp:
                    tcp.Add(network.CreateTcpSocket(endPoint.AddressFamily));
                    break;

                case NetworkOperation.CreateUdp:
                    udp.Add(network.CreateUdpSocket(endPoint.AddressFamily));
                    break;

                case NetworkOperation.Bind when index % 2 == 0 && tcp.Count > 0:
                    var tcpSocket = FuzzReader.Pick(tcp, index);
                    if (tcpSocket.LocalEndPoint is null && tcpSocket.RemoteEndPoint is null)
                    {
                        tcpSocket.Bind(endPoint);
                    }

                    break;

                case NetworkOperation.Bind when udp.Count > 0:
                    var udpSocket = FuzzReader.Pick(udp, index);
                    if (udpSocket.LocalEndPoint is null)
                    {
                        udpSocket.Bind(endPoint);
                    }

                    break;

                case NetworkOperation.Listen when tcp.Count > 0:
                    var listener = FuzzReader.Pick(tcp, index);
                    if (listener.LocalEndPoint is not null && listener.RemoteEndPoint is null && !accepted.Contains(listener))
                    {
                        listener.Listen(16);
                        listeners.Add(listener);
                    }

                    break;

                case NetworkOperation.Connect when tcp.Count > 0:
                    // A connection to a listener of the network: the bytes go from the client to the accepted socket
                    var client = network.CreateTcpSocket(endPoint.AddressFamily);
                    tcp.Add(client);
                    client.ConnectAsync(endPoint, CancellationToken.None).AsTask().GetAwaiter().GetResult();
                    var server = listeners.FirstOrDefault(socket => socket.LocalEndPoint is { } local && local.Port == endPoint.Port && local.AddressFamily == endPoint.AddressFamily && (local.Address.Equals(endPoint.Address) || local.Address.Equals(IPAddress.Any) || local.Address.Equals(IPAddress.IPv6Any)));
                    FuzzAssert.True(server is not null, "A connection succeeded without a listener on " + endPoint);
                    var connection = server.AcceptAsync(CancellationToken.None).AsTask().GetAwaiter().GetResult();
                    tcp.Add(connection);
                    accepted.Add(connection);
                    client.SendAsync(new byte[] { index }, CancellationToken.None).AsTask().GetAwaiter().GetResult();
                    var received = new byte[1];
                    FuzzAssert.Equal(1, connection.ReceiveAsync(received, CancellationToken.None).AsTask().GetAwaiter().GetResult(), "The accepted socket receives the byte");
                    FuzzAssert.Equal(index, received[0], "The byte");
                    FuzzAssert.Equal(client.LocalEndPoint, connection.RemoteEndPoint, "The remote address of the accepted socket is the client");
                    break;

                case NetworkOperation.SendDatagram when udp.Count > 0:
                    var sender = FuzzReader.Pick(udp, index);
                    var receiver = udp.Find(socket => socket != sender && socket.LocalEndPoint is { } local && local.Port == endPoint.Port && local.AddressFamily == endPoint.AddressFamily && (local.Address.Equals(endPoint.Address) || local.Address.Equals(IPAddress.Any) || local.Address.Equals(IPAddress.IPv6Any)));
                    if (sender.LocalEndPoint is { } senderEndPoint && senderEndPoint.AddressFamily != endPoint.AddressFamily)
                        break;

                    sender.SendToAsync(new byte[] { index }, endPoint, CancellationToken.None).AsTask().GetAwaiter().GetResult();
                    if (receiver is not null && (IPAddress.IsLoopback(endPoint.Address) || endPoint.Address.Equals(IPAddress.Any) || endPoint.Address.Equals(IPAddress.IPv6Any)))
                    {
                        // The datagram is delivered when the receiver does not limit the datagrams to another peer: it is read when it is there
                        var buffer = new byte[16];
                        var task = receiver.ReceiveFromAsync(buffer, CancellationToken.None).AsTask();
                        if (task.IsCompleted)
                        {
                            var (length, _) = task.GetAwaiter().GetResult();
                            FuzzAssert.True(length == 1, "A datagram of one byte");
                        }
                    }

                    break;

                case NetworkOperation.Dispose when tcp.Count + udp.Count > 0:
                    if (index % 2 == 0 && tcp.Count > 0)
                    {
                        var disposed = FuzzReader.Pick(tcp, index);
                        disposed.Dispose();
                        tcp.Remove(disposed);
                        listeners.Remove(disposed);
                    }
                    else if (udp.Count > 0)
                    {
                        var disposed = FuzzReader.Pick(udp, index);
                        disposed.Dispose();
                        udp.Remove(disposed);
                    }

                    break;
            }
        }
    }

    /// <summary>Checks that no two sockets are bound to the same port of the same address (or of all the addresses).</summary>
    private static void CheckBindings(IEnumerable<IPEndPoint?> endPoints)
    {
        var bound = endPoints.OfType<IPEndPoint>().ToList();
        for (var i = 0; i < bound.Count; i++)
        {
            for (var j = i + 1; j < bound.Count; j++)
            {
                var (a, b) = (bound[i], bound[j]);
                var any = a.Address.Equals(IPAddress.Any) || a.Address.Equals(IPAddress.IPv6Any) || b.Address.Equals(IPAddress.Any) || b.Address.Equals(IPAddress.IPv6Any);
                FuzzAssert.False(a.AddressFamily == b.AddressFamily && a.Port == b.Port && (any || a.Address.Equals(b.Address)), "Two sockets are bound to " + a + " and " + b);
            }
        }
    }
}
