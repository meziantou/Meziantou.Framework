using Meziantou.DnsProxy.History;
using Meziantou.DnsProxy.Proxy;
using Meziantou.Framework.Fuzzing;
using ClientProtocol = Meziantou.Framework.DnsClient.Protocol;
using ClientRecords = Meziantou.Framework.DnsClient.Response.Records;
using ClientResponse = Meziantou.Framework.DnsClient.Response;
using ServerWire = Meziantou.Framework.DnsServer.Protocol.Wire;

namespace Meziantou.Framework.DnsFuzz;

/// <summary>
/// Targets of Meziantou.DnsProxy, which reads the answers of the upstream servers with Meziantou.Framework.DnsClient, whose
/// names are in presentation format, and answers its clients with Meziantou.Framework.DnsServer, whose names are the labels
/// joined with dots.
/// </summary>
public static class DnsProxyFuzzTargets
{
    /// <summary>
    /// The input is the answer of an upstream server. The proxy converts each record but the OPT record: the conversion fails
    /// only when a name has a label that holds a dot or a byte above 0x7F, which the server cannot represent. Otherwise, the
    /// server writes each name of the converted record with the bytes of the upstream name, and the conversion the proxy
    /// applies to the names of the questions gives the upstream name back. The request history lists
    /// each converted record.
    /// </summary>
    [FuzzTarget("dns-proxy-records")]
    [FuzzSeedSource(nameof(DnsSeeds.GetProxySeeds), MemberType = typeof(DnsSeeds))]
    [FuzzDictionary(nameof(DnsSeeds.ProxyTokens), MemberType = typeof(DnsSeeds))]
    public static void Records(ReadOnlySpan<byte> data)
    {
        ClientResponse.DnsResponseMessage response;
        try
        {
            response = ClientProtocol.DnsMessageEncoder.DecodeResponse(data);
        }
        catch (DnsClient.DnsProtocolException)
        {
            return;
        }

        var serverRecords = new List<DnsServer.Protocol.DnsResourceRecord>();
        foreach (var record in response.Answers.Concat(response.Authorities).Concat(response.AdditionalRecords))
        {
            if (record is ClientRecords.DnsOptRecord)
                continue;

            var clientNames = GetNames(record.Name, record);
            var isRepresentable = clientNames.TrueForAll(IsRepresentable);
            var isConverted = DnsRecordConverter.TryConvertToServerRecord(record, out var serverRecord);
            FuzzAssert.Equal(isRepresentable, isConverted, "The conversion must fail only for the names the server cannot represent");
            if (serverRecord is null)
                continue;

            serverRecords.Add(serverRecord);
            var serverNames = GetNames(serverRecord.Name, serverRecord.Data);
            FuzzAssert.Equal(string.Join('\n', clientNames.Select(FuzzText.Escape)), string.Join('\n', serverNames.Select(name => FuzzText.Escape(DnsNameConverter.ConvertToClientName(name)))), "The names of the converted record must convert back to the names of the upstream record");
            for (var i = 0; i < clientNames.Count; i++)
            {
                FuzzAssert.Equal(Convert.ToHexString(WriteClientName(clientNames[i])), Convert.ToHexString(WriteServerName(serverNames[i])), "The server must write the bytes of the upstream name");
            }
        }

        var historyAnswers = RequestHistoryEntryBuilder.FormatAnswers(serverRecords);
        FuzzAssert.Equal(serverRecords.Count, historyAnswers.Count, "The history must list the answers of the response");
        for (var i = 0; i < serverRecords.Count; i++)
        {
            FuzzAssert.True(historyAnswers[i].StartsWith($"{serverRecords[i].Name} {serverRecords[i].Type}", StringComparison.Ordinal), "The history must list the name and the type of the record");
        }
    }

    /// <summary>Returns the owner name and the names held by the data of a record, in the order the record formatter lists them.</summary>
    private static List<string> GetNames(string ownerName, object? data)
    {
        var names = new List<string> { ownerName };
        _ = DnsRecordFormatter.Format(data, name =>
        {
            names.Add(name);
            return name;
        }, sortTypeBitMaps: false);
        return names;
    }

    private static bool IsRepresentable(string name)
    {
        Span<byte> label = stackalloc byte[ClientProtocol.DnsName.MaxLabelLength];
        foreach (var text in ClientProtocol.DnsName.EnumerateLabels(name))
        {
            var length = ClientProtocol.DnsName.DecodeLabel(text, label);
            if (label[..length].Contains((byte)'.') || !Ascii.IsValid(label[..length]))
                return false;
        }

        return true;
    }

    private static byte[] WriteClientName(string name)
    {
        using var writer = new ClientProtocol.DnsWireWriter();
        writer.WriteDomainName(name);
        return writer.ToArray();
    }

    private static byte[] WriteServerName(string name)
    {
        var writer = new ServerWire.DnsWireWriter();
        try
        {
            writer.WriteDomainName(name);
            return writer.ToArray();
        }
        catch (DnsServer.Protocol.DnsProtocolException ex)
        {
            throw new FuzzAssertionException("The server must write the converted names", ex);
        }
        finally
        {
            writer.Dispose();
        }
    }
}
