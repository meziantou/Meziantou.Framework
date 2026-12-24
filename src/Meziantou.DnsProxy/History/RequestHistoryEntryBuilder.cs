using Meziantou.Framework.DnsServer.Protocol;
using Meziantou.Framework.DnsServer.Protocol.Records;

namespace Meziantou.DnsProxy.History;

internal sealed class RequestHistoryEntryBuilder
{
    /// <summary>The number of answers an entry lists. An upstream can answer with 64 KB of records.</summary>
    internal const int MaxAnswerCount = 50;

    /// <summary>The number of characters of all the answers of an entry.</summary>
    internal const int MaxAnswersLength = 2048;

    /// <summary>The number of characters of the reason of an entry, since a filter rule has no size limit.</summary>
    internal const int MaxReasonLength = 512;

    private const string CutMark = "...";

    public DateTimeOffset TimestampUtc { get; set; }

    public string Client { get; set; } = "";

    public string Protocol { get; set; } = "";

    public string QuestionName { get; set; } = "";

    public string QuestionType { get; set; } = "";

    public string Result { get; set; } = "";

    public string Upstream { get; set; } = "";

    public long? LatencyMs { get; set; }

    public string ResponseCode { get; set; } = "";

    /// <summary>The filter rule that caused the result, and the alias it matched when it is not the name of the question.</summary>
    public string? Reason { get; set; }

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
            answers,
            Reason is null ? null : Shorten(Reason, MaxReasonLength));
    }

    /// <summary>
    /// Formats the answers of a response. The history keeps the strings rather than the records: it holds thousands of
    /// entries, and the garbage collector would have to process the many small objects of their records. The size of the
    /// strings is limited, and a mark tells when an answer is cut or when some are missing.
    /// </summary>
    public static IReadOnlyList<string> FormatAnswers(IList<DnsResourceRecord> records)
    {
        if (records.Count is 0)
            return [];

        var result = new List<string>(Math.Min(records.Count, MaxAnswerCount + 1));
        var remainingLength = MaxAnswersLength;
        for (var i = 0; i < records.Count; i++)
        {
            if (i == MaxAnswerCount || remainingLength <= 0)
            {
                result.Add(string.Create(CultureInfo.InvariantCulture, $"{CutMark} ({records.Count - i} more)"));
                break;
            }

            var answer = Shorten(ToDisplayString(records[i], remainingLength), remainingLength);
            remainingLength -= answer.Length;
            result.Add(answer);
        }

        return result;
    }

    /// <summary>Cuts a text that has more than <paramref name="maxLength"/> characters, and adds a mark at its end.</summary>
    private static string Shorten(string value, int maxLength)
    {
        if (value.Length <= maxLength)
            return value;

        var length = maxLength > 0 && char.IsHighSurrogate(value[maxLength - 1]) ? maxLength - 1 : maxLength;
        return string.Concat(value.AsSpan(0, length), CutMark);
    }

    /// <summary>Joins the strings of a TXT record, without the ones after the first <paramref name="maxLength"/> characters.</summary>
    private static string JoinText(IReadOnlyList<string> values, int maxLength)
    {
        if (values.Count is 1)
            return values[0];

        var builder = new StringBuilder();
        foreach (var value in values)
        {
            if (builder.Length > maxLength)
                break;

            if (builder.Length > 0)
            {
                builder.Append(' ');
            }

            builder.Append(value);
        }

        return builder.ToString();
    }

    private static string ToDisplayString(DnsResourceRecord record, int maxLength)
    {
        return record.Data switch
        {
            DnsARecordData aData => $"{record.Name} A {aData.Address}",
            DnsAaaaRecordData aaaaData => $"{record.Name} AAAA {aaaaData.Address}",
            DnsCnameRecordData cnameData => $"{record.Name} CNAME {cnameData.CanonicalName}",
            DnsPtrRecordData ptrData => $"{record.Name} PTR {ptrData.DomainName}",
            DnsNsRecordData nsData => $"{record.Name} NS {nsData.NameServer}",
            DnsTxtRecordData txtData => $"{record.Name} TXT {JoinText(txtData.Text, maxLength)}",
            DnsMxRecordData mxData => $"{record.Name} MX {mxData.Preference} {mxData.Exchange}",
            DnsSrvRecordData srvData => $"{record.Name} SRV {srvData.Priority} {srvData.Weight} {srvData.Port} {srvData.Target}",
            DnsCaaRecordData caaData => $"{record.Name} CAA {caaData.Flags} {caaData.Tag} {caaData.Value}",
            null => $"{record.Name} {record.Type} <empty>",
            _ => $"{record.Name} {record.Type}",
        };
    }
}
