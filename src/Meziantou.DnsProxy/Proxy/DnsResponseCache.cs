using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using Meziantou.Framework.DnsServer.Protocol;
using Microsoft.Extensions.Options;

namespace Meziantou.DnsProxy.Proxy;

internal sealed class DnsResponseCache
{
    /// <summary>Fraction of the cache removed once it is full, so trimming is amortized instead of running on every store.</summary>
    private const int TrimDivisor = 10;

    private readonly ConcurrentDictionary<CacheKey, CacheEntry> _entries = new();
    private readonly Lock _evictionLock = new();
    private int _approximateCount;
    private readonly IOptions<DnsProxyOptions> _options;
    private readonly TimeProvider _timeProvider;

    public DnsResponseCache(IOptions<DnsProxyOptions> options, TimeProvider timeProvider)
    {
        _options = options;
        _timeProvider = timeProvider;
    }

    /// <param name="historyAnswers">The value given to <see cref="Store"/> with the response.</param>
    public bool TryGet(DnsQuestion question, DnsEdnsOptions? ednsOptions, DnsMessage response, [NotNullWhen(true)] out IReadOnlyList<string>? historyAnswers)
    {
        historyAnswers = null;
        var key = CacheKey.Create(question, ednsOptions);
        if (!_entries.TryGetValue(key, out var entry))
        {
            return false;
        }

        var now = _timeProvider.GetUtcNow();
        if (entry.ExpiresAtUtc <= now)
        {
            Remove(key);
            return false;
        }

        var remainingTtl = GetRemainingTtl(entry.ExpiresAtUtc, now);
        response.IsAuthoritative = entry.IsAuthoritative;
        response.IsTruncated = entry.IsTruncated;
        response.RecursionAvailable = entry.RecursionAvailable;
        response.AuthenticatedData = entry.AuthenticatedData;
        response.CheckingDisabled = entry.CheckingDisabled;
        response.ResponseCode = entry.ResponseCode;

        AddRecords(response.Answers, entry.Answers, remainingTtl);
        AddRecords(response.Authorities, entry.Authorities, remainingTtl);
        AddRecords(response.AdditionalRecords, entry.AdditionalRecords, remainingTtl);
        historyAnswers = entry.HistoryAnswers;
        return true;
    }

    /// <param name="historyAnswers">
    /// The answers as the request history displays them. They do not depend on the time to live of the records, so every
    /// request answered from the cache shares them instead of formatting the records again.
    /// </param>
    public void Store(DnsQuestion question, DnsEdnsOptions? ednsOptions, DnsMessage response, IReadOnlyList<string> historyAnswers)
    {
        var options = _options.Value;
        if (options.MaxCacheEntries <= 0)
        {
            return;
        }

        if (!TryGetCacheDuration(response, out var cacheDuration))
        {
            return;
        }

        var key = CacheKey.Create(question, ednsOptions);
        var now = _timeProvider.GetUtcNow();
        var expiresAtUtc = now.Add(cacheDuration);
        var entry = new CacheEntry(
            expiresAtUtc,
            now,
            response.IsAuthoritative,
            response.IsTruncated,
            response.RecursionAvailable,
            response.AuthenticatedData,
            response.CheckingDisabled,
            response.ResponseCode,
            CloneRecords(response.Answers),
            CloneRecords(response.Authorities),
            CloneRecords(response.AdditionalRecords),
            historyAnswers);

        if (_entries.TryAdd(key, entry))
        {
            Interlocked.Increment(ref _approximateCount);
        }
        else
        {
            _entries[key] = entry;
        }

        // ConcurrentDictionary.Count locks every bucket, so the hot path uses an approximate counter instead.
        if (Volatile.Read(ref _approximateCount) > options.MaxCacheEntries)
        {
            TrimCache(now, options.MaxCacheEntries);
        }
    }

    private bool TryGetCacheDuration(DnsMessage response, out TimeSpan cacheDuration)
    {
        var options = _options.Value;
        if (response.ResponseCode is DnsResponseCode.NoError && response.Answers.Count > 0)
        {
            if (TryGetLowestCacheableRecordTtl(response, out var serverTtl))
            {
                cacheDuration = Min(TimeSpan.FromSeconds(serverTtl), options.PositiveCacheDuration, options.MaximumCacheDuration);
                return cacheDuration > TimeSpan.Zero;
            }

            cacheDuration = TimeSpan.Zero;
            return false;
        }

        if (response.ResponseCode is DnsResponseCode.NameError || response.ResponseCode is DnsResponseCode.NoError && response.Answers.Count == 0)
        {
            var soaDuration = TryGetLowestRecordTtl(response.Authorities, DnsQueryType.SOA, out var soaTtl)
                ? TimeSpan.FromSeconds(soaTtl)
                : options.NegativeCacheDuration;

            cacheDuration = Min(soaDuration, options.NegativeCacheDuration, options.MaximumCacheDuration);
            return cacheDuration > TimeSpan.Zero;
        }

        cacheDuration = TimeSpan.Zero;
        return false;
    }

    private void Remove(CacheKey key)
    {
        if (_entries.TryRemove(key, out _))
        {
            Interlocked.Decrement(ref _approximateCount);
        }
    }

    private void TrimCache(DateTimeOffset now, int maxCacheEntries)
    {
        lock (_evictionLock)
        {
            var count = _entries.Count;
            Volatile.Write(ref _approximateCount, count);
            if (count <= maxCacheEntries)
            {
                return;
            }

            foreach (var entry in _entries)
            {
                if (entry.Value.ExpiresAtUtc <= now)
                {
                    Remove(entry.Key);
                }
            }

            count = _entries.Count;
            Volatile.Write(ref _approximateCount, count);

            // Trim below the limit in a single ordered pass so the cost is amortized over the next
            // maxCacheEntries/TrimDivisor stores, instead of rescanning the whole cache on every store.
            var target = Math.Max(1, maxCacheEntries - Math.Max(1, maxCacheEntries / TrimDivisor));
            if (count <= target)
            {
                return;
            }

            var snapshot = _entries.ToArray();
            Array.Sort(snapshot, static (x, y) => x.Value.StoredAtUtc.CompareTo(y.Value.StoredAtUtc));

            var removalCount = Math.Min(count - target, snapshot.Length);
            for (var i = 0; i < removalCount; i++)
            {
                Remove(snapshot[i].Key);
            }
        }
    }

    private static bool TryGetLowestCacheableRecordTtl(DnsMessage response, out uint ttl)
    {
        ttl = uint.MaxValue;
        var hasRecord = false;
        AddLowestRecordTtl(response.Answers, DnsQueryType.OPT, excludedType: true, ref ttl, ref hasRecord);
        AddLowestRecordTtl(response.Authorities, DnsQueryType.OPT, excludedType: true, ref ttl, ref hasRecord);
        AddLowestRecordTtl(response.AdditionalRecords, DnsQueryType.OPT, excludedType: true, ref ttl, ref hasRecord);
        return hasRecord;
    }

    private static bool TryGetLowestRecordTtl(IEnumerable<DnsResourceRecord> records, DnsQueryType type, out uint ttl)
    {
        ttl = uint.MaxValue;
        var hasRecord = false;
        AddLowestRecordTtl(records, type, excludedType: false, ref ttl, ref hasRecord);
        return hasRecord;
    }

    private static void AddLowestRecordTtl(IEnumerable<DnsResourceRecord> records, DnsQueryType type, bool excludedType, ref uint ttl, ref bool hasRecord)
    {
        foreach (var record in records)
        {
            if (excludedType == (record.Type == type))
            {
                continue;
            }

            ttl = Math.Min(ttl, record.TimeToLive);
            hasRecord = true;
        }
    }

    private static TimeSpan Min(TimeSpan value1, TimeSpan value2, TimeSpan value3)
    {
        var minimum = value1 <= value2 ? value1 : value2;
        return minimum <= value3 ? minimum : value3;
    }

    private static uint GetRemainingTtl(DateTimeOffset expiresAtUtc, DateTimeOffset now)
    {
        var remainingSeconds = Math.Ceiling((expiresAtUtc - now).TotalSeconds);
        if (remainingSeconds >= uint.MaxValue)
        {
            return uint.MaxValue;
        }

        return (uint)remainingSeconds;
    }

    private static DnsResourceRecord[] CloneRecords(IList<DnsResourceRecord> records)
    {
        if (records.Count is 0)
            return [];

        var result = new DnsResourceRecord[records.Count];
        for (var i = 0; i < result.Length; i++)
        {
            var record = records[i];
            result[i] = CloneRecord(record, record.TimeToLive);
        }

        return result;
    }

    private static void AddRecords(IList<DnsResourceRecord> target, DnsResourceRecord[] records, uint remainingTtl)
    {
        if (records.Length is 0)
            return;

        if (target is List<DnsResourceRecord> list)
        {
            list.EnsureCapacity(list.Count + records.Length);
        }

        foreach (var record in records)
        {
            var ttl = record.Type is DnsQueryType.OPT ? record.TimeToLive : remainingTtl;
            target.Add(CloneRecord(record, ttl));
        }
    }

    private static DnsResourceRecord CloneRecord(DnsResourceRecord record, uint ttl)
    {
        return new DnsResourceRecord
        {
            Name = record.Name,
            Type = record.Type,
            Class = record.Class,
            TimeToLive = ttl,
            Data = record.Data,
        };
    }

    private readonly record struct CacheKey(string Name, DnsQueryType Type, DnsQueryClass Class, bool HasEdns, bool DnssecOk)
    {
        public static CacheKey Create(DnsQuestion question, DnsEdnsOptions? ednsOptions)
        {
            return new CacheKey(NormalizeName(question.Name), question.Type, question.QueryClass, ednsOptions is not null, ednsOptions?.DnssecOk == true);
        }

        private static string NormalizeName(string name)
        {
            if (name is ".")
            {
                return ".";
            }

            return name.TrimEnd('.').ToLowerInvariant();
        }
    }

    private sealed record CacheEntry(
        DateTimeOffset ExpiresAtUtc,
        DateTimeOffset StoredAtUtc,
        bool IsAuthoritative,
        bool IsTruncated,
        bool RecursionAvailable,
        bool AuthenticatedData,
        bool CheckingDisabled,
        DnsResponseCode ResponseCode,
        DnsResourceRecord[] Answers,
        DnsResourceRecord[] Authorities,
        DnsResourceRecord[] AdditionalRecords,
        IReadOnlyList<string> HistoryAnswers);
}
