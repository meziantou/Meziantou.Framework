using Meziantou.Framework.DnsServer.Protocol;
using Meziantou.Framework.DnsServer.Protocol.Records;

namespace Meziantou.DnsProxy.History;

internal sealed class RequestHistoryEntryBuilder
{
    public DateTimeOffset TimestampUtc { get; set; }

    public string Client { get; set; } = "";

    public string Protocol { get; set; } = "";

    public string QuestionName { get; set; } = "";

    public string QuestionType { get; set; } = "";

    public string Result { get; set; } = "";

    public string Upstream { get; set; } = "";

    public long? LatencyMs { get; set; }

    public string ResponseCode { get; set; } = "";

    public RequestHistoryEntry Build(IReadOnlyList<string> answers)
    {
        return new RequestHistoryEntry(
            TimestampUtc,
            Client,
            Protocol,
            QuestionName,
            QuestionType,
            Result,
            Upstream,
            LatencyMs,
            ResponseCode,
            answers);
    }

    /// <summary>
    /// Formats the answers of a response. The history keeps the strings rather than the records: it holds thousands of
    /// entries, and the garbage collector would have to process the many small objects of their records.
    /// </summary>
    public static IReadOnlyList<string> FormatAnswers(IList<DnsResourceRecord> records)
    {
        if (records.Count is 0)
            return [];

        var result = new string[records.Count];
        for (var i = 0; i < result.Length; i++)
        {
            result[i] = ToDisplayString(records[i]);
        }

        return result;
    }

    private static string ToDisplayString(DnsResourceRecord record)
    {
        return record.Data switch
        {
            DnsARecordData aData => $"{record.Name} A {aData.Address}",
            DnsAaaaRecordData aaaaData => $"{record.Name} AAAA {aaaaData.Address}",
            DnsCnameRecordData cnameData => $"{record.Name} CNAME {cnameData.CanonicalName}",
            DnsPtrRecordData ptrData => $"{record.Name} PTR {ptrData.DomainName}",
            DnsNsRecordData nsData => $"{record.Name} NS {nsData.NameServer}",
            DnsTxtRecordData txtData => $"{record.Name} TXT {string.Join(" ", txtData.Text)}",
            DnsMxRecordData mxData => $"{record.Name} MX {mxData.Preference} {mxData.Exchange}",
            DnsSrvRecordData srvData => $"{record.Name} SRV {srvData.Priority} {srvData.Weight} {srvData.Port} {srvData.Target}",
            DnsCaaRecordData caaData => $"{record.Name} CAA {caaData.Flags} {caaData.Tag} {caaData.Value}",
            null => $"{record.Name} {record.Type} <empty>",
            _ => $"{record.Name} {record.Type}",
        };
    }
}
