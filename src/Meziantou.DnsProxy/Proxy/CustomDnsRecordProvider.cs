using System.Net;
using System.Net.Sockets;
using Meziantou.Framework.DnsServer.Protocol;
using Meziantou.Framework.DnsServer.Protocol.Records;
using Meziantou.Framework.DnsServer.Protocol.Wire;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using DnsResponseCode = Meziantou.Framework.DnsServer.Protocol.DnsResponseCode;

namespace Meziantou.DnsProxy.Proxy;

internal sealed class CustomDnsRecordProvider
{
    private const uint CustomRecordTimeToLive = 60;
    private const int MaxTextStringLength = 255;

    private readonly List<CustomDnsRecord> _records;

    public CustomDnsRecordProvider(IOptions<DnsProxyOptions> options, ILogger<CustomDnsRecordProvider> logger)
    {
        _records = CreateRecords(options.Value.CustomRecords, logger);
    }

    public bool TryApply(DnsQuestion question, DnsMessage response)
    {
        if (_records.Count == 0)
        {
            return false;
        }

        // Custom records are IN-class records, so they must not answer CH or HS queries.
        if (question.QueryClass is not DnsQueryClass.IN)
        {
            return false;
        }

        var normalizedQuestionName = NormalizeDomain(question.Name);
        var hasMatchingRecords = false;
        foreach (var record in _records)
        {
            if (!record.Domain.Equals(normalizedQuestionName, StringComparison.OrdinalIgnoreCase) || question.Type != DnsQueryType.ANY && record.Type != question.Type)
            {
                continue;
            }

            hasMatchingRecords = true;
            response.Answers.Add(new DnsResourceRecord
            {
                Name = question.Name,
                Type = record.Type,
                Class = DnsQueryClass.IN,
                TimeToLive = CustomRecordTimeToLive,
                Data = record.Data,
            });
        }

        if (!hasMatchingRecords)
        {
            return false;
        }

        response.ResponseCode = DnsResponseCode.NoError;
        return true;
    }

    private static List<CustomDnsRecord> CreateRecords(IEnumerable<CustomDnsRecordOption> options, ILogger logger)
    {
        var records = new List<CustomDnsRecord>();
        foreach (var option in options)
        {
            if (string.IsNullOrWhiteSpace(NormalizeDomain(option.Domain)))
            {
                logger.LogWarning("Skipping custom DNS record with an empty domain");
                continue;
            }

            if (!DnsNameMapping.TryConvertToAscii(option.Domain, out var domain) || !CanEncode(domain, DnsQueryType.A, new DnsARecordData { Address = IPAddress.Loopback }))
            {
                logger.LogWarning("Skipping custom DNS record because {Domain} is not a valid domain name", option.Domain);
                continue;
            }

            if (!Enum.TryParse<DnsQueryType>(option.Type, ignoreCase: true, out var type))
            {
                logger.LogWarning("Skipping custom DNS record for domain {Domain} because type {Type} is not supported", option.Domain, option.Type);
                continue;
            }

            foreach (var value in EnumerateValues(option))
            {
                if (!TryCreateRecordData(type, value, out var data))
                {
                    logger.LogWarning("Skipping invalid custom DNS record {Domain} {Type} {Value}", option.Domain, option.Type, value);
                    continue;
                }

                records.Add(new CustomDnsRecord(domain, type, data));
            }
        }

        return records;
    }

    private static IEnumerable<string> EnumerateValues(CustomDnsRecordOption option)
    {
        if (!string.IsNullOrWhiteSpace(option.Value))
        {
            yield return option.Value;
        }

        foreach (var value in option.Values)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                yield return value;
            }
        }
    }

    /// <summary>
    /// Creates the data of a record from its text. The names are converted to punycode, and a long TXT value is split into
    /// several strings.
    /// </summary>
    /// <returns><see langword="false"/> when the value is invalid, or when it cannot be written in a DNS message.</returns>
    internal static bool TryCreateRecordData(DnsQueryType type, string value, [NotNullWhen(true)] out DnsResourceRecordData? data)
    {
        data = type switch
        {
            DnsQueryType.A when IPAddress.TryParse(value, out var address) && address.AddressFamily == AddressFamily.InterNetwork
                => new DnsARecordData { Address = address },
            DnsQueryType.AAAA when IPAddress.TryParse(value, out var address) && address.AddressFamily == AddressFamily.InterNetworkV6
                => new DnsAaaaRecordData { Address = address },
            DnsQueryType.CNAME when DnsNameMapping.TryConvertToAscii(value, out var name)
                => new DnsCnameRecordData { CanonicalName = name },
            DnsQueryType.PTR when DnsNameMapping.TryConvertToAscii(value, out var name)
                => new DnsPtrRecordData { DomainName = name },
            DnsQueryType.NS when DnsNameMapping.TryConvertToAscii(value, out var name)
                => new DnsNsRecordData { NameServer = name },
            DnsQueryType.TXT
                => new DnsTxtRecordData { Text = SplitText(value) },
            _ => TryCreateStructuredRecordData(type, value),
        };

        // The response is encoded after the handler returns, where a failure leaves the client without an answer
        if (data is not null && !CanEncode("", type, data))
        {
            data = null;
        }

        return data is not null;
    }

    /// <summary>Splits a text into strings of 255 bytes at most, the limit of RFC 1035, without cutting a character.</summary>
    private static List<string> SplitText(string value)
    {
        var result = new List<string>();
        var start = 0;
        var index = 0;
        var length = 0;
        foreach (var rune in value.EnumerateRunes())
        {
            if (length + rune.Utf8SequenceLength > MaxTextStringLength)
            {
                result.Add(value[start..index]);
                start = index;
                length = 0;
            }

            index += rune.Utf16SequenceLength;
            length += rune.Utf8SequenceLength;
        }

        result.Add(value[start..]);
        return result;
    }

    private static bool CanEncode(string name, DnsQueryType type, DnsResourceRecordData data)
    {
        var message = new DnsMessage();
        message.Answers.Add(new DnsResourceRecord { Name = name, Type = type, Class = DnsQueryClass.IN, Data = data });
        try
        {
            return DnsMessageEncoder.EncodeResponse(message).Length <= DnsMessageEncoder.MaxMessageSize;
        }
        catch (DnsProtocolException)
        {
            return false;
        }
    }

    private static DnsResourceRecordData? TryCreateStructuredRecordData(DnsQueryType type, string value)
    {
        return type switch
        {
            DnsQueryType.MX when TrySplit(value, 2, out var parts) && ushort.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var preference)
                && DnsNameMapping.TryConvertToAscii(parts[1], out var exchange)
                => new DnsMxRecordData { Preference = preference, Exchange = exchange },
            DnsQueryType.SRV when TrySplit(value, 4, out var parts)
                && ushort.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var priority)
                && ushort.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var weight)
                && ushort.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var port)
                && DnsNameMapping.TryConvertToAscii(parts[3], out var target)
                => new DnsSrvRecordData { Priority = priority, Weight = weight, Port = port, Target = target },
            DnsQueryType.CAA when TrySplit(value, 3, out var parts) && byte.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var flags)
                => new DnsCaaRecordData { Flags = flags, Tag = parts[1], Value = parts[2] },
            _ => null,
        };
    }

    private static bool TrySplit(string value, int count, [NotNullWhen(true)] out string[]? parts)
    {
        parts = value.Split((char[]?)null, count, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts.Length == count;
    }

    private static string NormalizeDomain(string domain)
    {
        return domain.Trim().TrimEnd('.');
    }

    private sealed record CustomDnsRecord(string Domain, DnsQueryType Type, DnsResourceRecordData Data);
}
