using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Unix.ControlGroups.Fuzz;

/// <summary>
/// The parsers of the cgroup interface files accept any content without throwing, keep the trimmed content in
/// <see cref="CGroupValue{T}.RawValue"/>, and agree with reference implementations. The lists of CPUs and memory nodes that
/// the library writes are parsed back to the same numbers.
/// </summary>
public static class ControlGroupsFuzzTargets
{
    private const int MaxCpuListLength = 65536;

    private static readonly string[] NumberTokens =
    [
        "0", "1", "9", "-", "+", "max", "MAX", " ", "\n", "\r", "\t", "\0", "100000", "65535", "65536", "2147483647", "2147483648", "9223372036854771712", "9223372036854710272", "9223372036854775807", "9223372036854775808",
        "18446744073709551615", "max 100000", "max 7",
    ];

    private static readonly string[] CpuListTokens = ["0", "1", "7", "9", ",", "-", "0-3", "8-10", ",,", "--", " ", "\n", "\0", "65535", "65536", "0-65535", "2147483647", "2147483648", "0-2147483647"];

    private static readonly (string Key, Func<CpuStat, long?> GetValue, long? DefaultValue)[] CpuStatKeys =
    [
        ("usage_usec", stat => stat.UsageMicroseconds, 0),
        ("user_usec", stat => stat.UserMicroseconds, 0),
        ("system_usec", stat => stat.SystemMicroseconds, 0),
        ("nr_periods", stat => stat.NumberOfPeriods, null),
        ("nr_throttled", stat => stat.NumberOfThrottled, null),
        ("throttled_usec", stat => stat.ThrottledMicroseconds, null),
        ("nr_bursts", stat => stat.NumberOfBursts, null),
        ("burst_usec", stat => stat.BurstMicroseconds, null),
    ];

    private static readonly (string Key, Func<MemoryStat, long?> GetValue)[] MemoryStatKeys =
    [
        ("anon", stat => stat.Anon),
        ("file", stat => stat.File),
        ("kernel", stat => stat.Kernel),
        ("kernel_stack", stat => stat.KernelStack),
        ("pagetables", stat => stat.PageTables),
        ("percpu", stat => stat.PerCpu),
        ("sock", stat => stat.Sock),
        ("swapcached", stat => stat.SwapCached),
        ("file_mapped", stat => stat.FileMapped),
        ("file_dirty", stat => stat.FileDirty),
        ("file_writeback", stat => stat.FileWriteback),
        ("inactive_anon", stat => stat.InactiveAnon),
        ("active_anon", stat => stat.ActiveAnon),
        ("inactive_file", stat => stat.InactiveFile),
        ("active_file", stat => stat.ActiveFile),
        ("unevictable", stat => stat.Unevictable),
        ("slab_reclaimable", stat => stat.SlabReclaimable),
        ("slab_unreclaimable", stat => stat.SlabUnreclaimable),
        ("slab", stat => stat.Slab),
        ("pswpin", stat => stat.PageSwapIn),
        ("pswpout", stat => stat.PageSwapOut),
        ("pgfault", stat => stat.PageFault),
        ("pgmajfault", stat => stat.PageMajorFault),
    ];

    private static readonly string[] StatTokens = [" ", "\n", "0", "1", "-", "9223372036854775807", "9223372036854775808", .. CpuStatKeys.Select(item => item.Key), .. MemoryStatKeys.Select(item => item.Key)];

    /// <summary>
    /// A list is valid when it only has numbers and ascending ranges, and does not have more numbers than the library
    /// accepts. The numbers of a valid list are those of the reference implementation, and are written back to a list
    /// that has the same numbers.
    /// </summary>
    [FuzzTarget("cgroup-cpu-list", MaxLength = 256)]
    [FuzzSeedSource(nameof(GetCpuListSeeds))]
    [FuzzDictionary(nameof(CpuListTokens))]
    internal static void CpuList(string content)
    {
        var value = CGroup2.ParseCpuListValue(content);
        CheckValue(content, value, CGroup2.ParseCpuListValue(content));
        FuzzAssert.True(value.State is CGroupValueState.Configured or CGroupValueState.Invalid, $"Unexpected state {value.State}");

        var expected = ParseCpuListReference(content.Trim());
        FuzzAssert.Equal(expected is not null, value.IsConfigured, $"The parser disagrees with the reference implementation on {FuzzAssert.Format(content)}");
        if (expected is null)
            return;

        FuzzAssert.True(expected.AsSpan().SequenceEqual(value.Value), $"The numbers of {FuzzAssert.Format(content)} differ from the reference implementation");
        CheckRoundTrip(value.Value);
    }

    /// <summary>The list that the library writes for a set of numbers is parsed back to these numbers, sorted.</summary>
    [FuzzTarget("cgroup-cpu-list-format", MaxLength = 1024)]
    [FuzzSeedSource(nameof(GetCpuListFormatSeeds))]
    internal static void CpuListFormat(bool large, ReadOnlySpan<byte> data)
    {
        // The small numbers are often consecutive or duplicated
        var numbers = new List<int>();
        if (large)
        {
            for (; data.Length >= sizeof(int); data = data[sizeof(int)..])
            {
                numbers.Add(BinaryPrimitives.ReadInt32LittleEndian(data) & int.MaxValue);
            }
        }
        else
        {
            foreach (var item in data)
            {
                numbers.Add(item);
            }
        }

        CheckRoundTrip([.. numbers]);
    }

    /// <summary>The files that hold a single number or a limit.</summary>
    [FuzzTarget("cgroup-value", MaxLength = 256)]
    [FuzzSeedSource(nameof(GetValueSeeds))]
    [FuzzDictionary(nameof(NumberTokens))]
    internal static void Value(string content)
    {
        var trimmed = content.Trim();
        var isMax = string.Equals(trimmed, "max", StringComparison.OrdinalIgnoreCase);
        var number = ParseInt64Reference(trimmed);

        var count = CGroup2.ParseInt64(content);
        CheckValue(content, count, CGroup2.ParseInt64(content));
        CheckNumber(content, count, number is null ? CGroupValueState.Invalid : CGroupValueState.Configured, number);

        var weight = CGroup2.ParseInt32(content);
        CheckValue(content, weight, CGroup2.ParseInt32(content));
        FuzzAssert.Equal(number is >= int.MinValue and <= int.MaxValue, weight.IsConfigured, $"ParseInt32 disagrees with ParseInt64 on {FuzzAssert.Format(content)}");
        if (weight.IsConfigured)
        {
            FuzzAssert.Equal(number, weight.Value, "ParseInt32 and ParseInt64 return different numbers");
        }

        var limit = CGroup2.ParseLimit(content);
        CheckValue(content, limit, CGroup2.ParseLimit(content));
        CheckNumber(content, limit, isMax ? CGroupValueState.NotConfigured : count.State, number);

        var protection = CGroup2.ParseMemoryProtection(content);
        CheckValue(content, protection, CGroup2.ParseMemoryProtection(content));
        CheckNumber(content, protection, isMax ? CGroupValueState.Configured : count.State, isMax ? long.MaxValue : number);

        // The unlimited value is long.MaxValue rounded down to a page, of 64 KiB at most
        var isUnlimited = isMax || number >= long.MaxValue / 65536 * 65536;
        var hugeTlb = CGroup2.ParseHugeTlbMax(content);
        CheckValue(content, hugeTlb, CGroup2.ParseHugeTlbMax(content));
        CheckNumber(content, hugeTlb, isUnlimited ? CGroupValueState.NotConfigured : count.State, number);
    }

    /// <summary>The files that hold several values: <c>cpu.max</c>, <c>hugetlb.&lt;size&gt;.events</c>, <c>cgroup.procs</c> and <c>cgroup.threads</c>.</summary>
    [FuzzTarget("cgroup-composite-value", MaxLength = 512)]
    [FuzzSeedSource(nameof(GetCompositeValueSeeds))]
    [FuzzDictionary(nameof(NumberTokens))]
    internal static void CompositeValue(string content)
    {
        var cpuMax = CGroup2.ParseCpuMax(content);
        CheckValue(content, cpuMax, CGroup2.ParseCpuMax(content));
        FuzzAssert.True(cpuMax.State is CGroupValueState.Configured or CGroupValueState.Invalid, $"Unexpected state {cpuMax.State}");
        if (cpuMax.TryGetValue(out var bandwidth))
        {
            // What SetCpuMax writes for this value
            var formatted = string.Create(CultureInfo.InvariantCulture, $"{bandwidth.MaxMicroseconds?.ToString(CultureInfo.InvariantCulture) ?? "max"} {bandwidth.PeriodMicroseconds}\n");
            FuzzAssert.Equal(bandwidth, CGroup2.ParseCpuMax(formatted).Value, "The formatted value of cpu.max is parsed to another value");
        }

        var events = CGroup2.ParseHugeTlbEventsMax(content);
        CheckValue(content, events, CGroup2.ParseHugeTlbEventsMax(content));
        FuzzAssert.True(events.State is CGroupValueState.Configured or CGroupValueState.Invalid, $"Unexpected state {events.State}");

        var ids = CGroup2.ParseIds(content);
        FuzzAssert.True(ids.Count <= content.AsSpan().Count('\n') + 1, "There are more identifiers than lines");
        FuzzAssert.True(ids.SequenceEqual(CGroup2.ParseIds(string.Join('\n', ids.Select(id => id.ToString(CultureInfo.InvariantCulture))))), $"The identifiers of {FuzzAssert.Format(content)} are not parsed back to the same identifiers");
    }

    /// <summary>A statistic has the value of the last line that has its key and a number.</summary>
    [FuzzTarget("cgroup-stat")]
    [FuzzSeedSource(nameof(GetStatSeeds))]
    [FuzzDictionary(nameof(StatTokens))]
    internal static void Stat(string content)
    {
        var expected = ParseStatReference(content);

        var cpuStat = CpuStat.Parse(content);
        foreach (var (key, getValue, defaultValue) in CpuStatKeys)
        {
            FuzzAssert.Equal(expected.TryGetValue(key, out var value) ? value : defaultValue, getValue(cpuStat), $"Unexpected value of '{key}'");
        }

        var memoryStat = MemoryStat.Parse(content);
        foreach (var (key, getValue) in MemoryStatKeys)
        {
            FuzzAssert.Equal(expected.TryGetValue(key, out var value) ? value : null, getValue(memoryStat), $"Unexpected value of '{key}'");
        }
    }

    private static void CheckValue<T>(string content, CGroupValue<T> value, CGroupValue<T> other)
    {
        FuzzAssert.Equal(content.Trim(), value.RawValue, "RawValue is not the trimmed content");
        FuzzAssert.True(value == other, $"Two readings of {FuzzAssert.Format(content)} are not equal");
        FuzzAssert.Equal(value.GetHashCode(), other.GetHashCode(), "Two equal values have different hash codes");
        FuzzAssert.Equal(value.IsConfigured, value.TryGetValue(out _), "TryGetValue disagrees with IsConfigured");
        _ = value.ToString();
    }

    private static void CheckNumber(string content, CGroupValue<long> value, CGroupValueState expectedState, long? expectedValue)
    {
        FuzzAssert.True(expectedState == value.State, $"The state of {FuzzAssert.Format(content)} is {value.State} instead of {expectedState}");
        if (value.IsConfigured)
        {
            FuzzAssert.Equal(expectedValue, value.Value, "The value is not the number of the content");
        }
    }

    private static void CheckRoundTrip(int[] numbers)
    {
        var list = CGroup2.ConvertToRanges(numbers);
        FuzzAssert.True(CGroup2.TryParseCpuList(list, out var parsed), $"The list {FuzzAssert.Format(list)} is not valid");

        Array.Sort(numbers);
        FuzzAssert.True(numbers.AsSpan().SequenceEqual(parsed), $"The list {FuzzAssert.Format(list)} does not have the numbers it is created from");
    }

    private static int[]? ParseCpuListReference(string text)
    {
        if (text is "")
            return [];

        var ranges = new List<(int Start, int End)>();
        foreach (var part in text.Split(','))
        {
            var bounds = part.Split('-');
            if (bounds.Length > 2 || ParseDigits(bounds[0]) is not { } start || ParseDigits(bounds[^1]) is not { } end || start > end)
                return null;

            ranges.Add((start, end));
        }

        if (ranges.Sum(range => (long)range.End - range.Start + 1) > MaxCpuListLength)
            return null;

        return [.. ranges.SelectMany(range => Enumerable.Range(range.Start, range.End - range.Start + 1))];

        static int? ParseDigits(string text)
        {
            // .NET ignores the null characters that follow a number
            text = text.TrimEnd('\0');
            if (text.Length is 0 || !text.All(char.IsAsciiDigit))
                return null;

            var value = BigInteger.Parse(text, NumberStyles.None, CultureInfo.InvariantCulture);
            return value <= int.MaxValue ? (int)value : null;
        }
    }

    private static long? ParseInt64Reference(string text) => long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;

    private static Dictionary<string, long?> ParseStatReference(string content)
    {
        var result = new Dictionary<string, long?>(StringComparer.Ordinal);
        foreach (var line in content.Split('\n'))
        {
            var text = line.TrimStart(' ');
            var separatorIndex = text.IndexOf(' ', StringComparison.Ordinal);
            if (separatorIndex > 0 && ParseInt64Reference(text[separatorIndex..]) is { } value)
            {
                result[text[..separatorIndex]] = value;
            }
        }

        return result;
    }

    private static IEnumerable<(string Name, byte[] Data)> GetCpuListSeeds() => FromTexts(
        "0-3,6,8-10\n", "5", "0-2", "3,1,2", "", "   ", "\n", "5-3", "bogus", "-1", "1-", "1--2", "1-2-3", "+1", ",", "0,,1", "0,1,", "0-2,bogus", "1,1-2", "0-65535", "0-65536", "0-65535,65536", "2147483647", "2147483646-2147483647",
        "2147483648", "0-99999999", "0-2147483647", "0-65535,0-2147483647");

    private static IEnumerable<(string Name, byte[] Data)> GetCpuListFormatSeeds()
    {
        yield return ("empty", [0]);
        yield return ("single", [0, 5]);
        yield return ("consecutive", [0, 0, 1, 2]);
        yield return ("even", [0, 0, 2, 4]);
        yield return ("unsorted", [0, 8, 9, 10, 0, 1]);
        yield return ("duplicates", [0, 1, 1, 2]);
        yield return ("large", [1, 0xFF, 0xFF, 0xFF, 0x7F, 0xFE, 0xFF, 0xFF, 0x7F, 0, 0, 0, 0]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetValueSeeds() => FromTexts(
        "max\n", "MAX", "1073741824\n", "something-new\n", " something-new \n", "42\n", " 0 ", "200\n", "99999999999\n", "-1", "+1", "9223372036854771712\n", "9223372036854759424", "9223372036854710272", "9223372036854710271",
        "9223372036854775807", "9223372036854775808", "");

    private static IEnumerable<(string Name, byte[] Data)> GetCompositeValueSeeds() => FromTexts(
        "50000 100000\n", "max 50000\n", "100000\n", "abc 100000\n", "50000 abc\n", "50000 100000 200000\n", "max 7\n", "other 7\n", "low 1\nmax 7\n", "12\n7\n0\n", "");

    private static IEnumerable<(string Name, byte[] Data)> GetStatSeeds() => FromTexts(
        string.Concat(CpuStatKeys.Select((item, index) => string.Create(CultureInfo.InvariantCulture, $"{item.Key} {index + 1}\n"))),
        string.Concat(MemoryStatKeys.Select((item, index) => string.Create(CultureInfo.InvariantCulture, $"{item.Key} {index + 1}\n"))),
        "some_future_key 42\nusage_usec 7\nnot_a_pair\nuser_usec not_a_number\n",
        "anon 0\nkernel 0\n",
        "anon 18446744073709551615\n",
        "anon 1\nanon 2\nanon bogus\n",
        "  anon   3  \n",
        "");

    private static IEnumerable<(string Name, byte[] Data)> FromTexts(params string[] texts) => texts.Select((text, index) => FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"{index}: {FuzzText.Escape(text)}"), text));
}
