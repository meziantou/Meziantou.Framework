using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;
using Meziantou.Framework.Diagnostics.ContextSnapshot.Internals;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Diagnostics.ContextSnapshot.Fuzz;

/// <summary>
/// The parsers read files and buffers of the operating system, and never throw:
/// <list type="bullet">
/// <item><description><c>contextsnapshot-sections</c>: the sections are the ones that a straightforward reference parser reads;</description></item>
/// <item><description><c>contextsnapshot-proc-cpuinfo</c> and <c>contextsnapshot-sysctl</c>: the counts and the frequencies are positive and finite, or <see langword="null"/>;</description></item>
/// <item><description><c>contextsnapshot-os-release</c>: there is a name when the file has one, and the lines that are not assignments do not change it;</description></item>
/// <item><description><c>contextsnapshot-count-processors</c>: the counts are the ones of a walk of a span, which cannot read outside the buffer.</description></item>
/// </list>
/// </summary>
public static class ContextSnapshotFuzzTargets
{
    private static readonly string[] CpuInfoTokens =
    [
        "processor", "physical id", "cpu cores", "model name", "CPU implementer", "CPU part", "min freq", "max freq",
        "processor\t: 0\n", "physical id\t: 0\n", "cpu cores\t: 2\n", "model name\t: CPU @ 3.20GHz\n", "CPU implementer\t: 0x41\n", "CPU part\t: 0xd0c\n",
        ":", "\t: ", "\n", "\r\n", "\n\n", "\r\n\r\n", "\r\r\n", "GHz", "0x41", "0xd0c", "0xc0", "0xac3", "0x", "2147483647", "2147483648", "-1", "(1)", "1e308", "NaN", "Infinity",
    ];

    private static readonly string[] SysctlTokens =
    [
        "machdep.cpu.brand_string: ", "hw.packages: ", "hw.physicalcpu: ", "hw.logicalcpu: ", "hw.cpufrequency: ", "hw.cpufrequency_min: ", "hw.cpufrequency_max: ",
        ":", ": ", "\n", "\r\n", "0", "1", "-1", "2147483648", "9223372036854775807", "9223372036854775808", "1e3", "(1)",
    ];

    private static readonly string[] OsReleaseTokens =
    [
        "ID=", "NAME=", "VERSION=", "PRETTY_NAME=", "VERSION_ID=", "ubuntu", "linuxmint", "solus", "kali", "debian", "=", "\"", "'", "\"\"", "#", " ", "\n", "\r\n",
    ];

    private static readonly byte[][] ProcessorTokens =
    [
        [0, 0, 0, 0, 48, 0, 0, 0], // RelationProcessorCore with one group
        [0, 0, 0, 0, 64, 0, 0, 0], // RelationProcessorCore with two groups
        [3, 0, 0, 0, 48, 0, 0, 0], // RelationProcessorPackage
        [2, 0, 0, 0, 16, 0, 0, 0], // RelationCache
        [1, 0], [2, 0], [0xFF, 0xFF], [8, 0, 0, 0], [0xFF, 0xFF, 0xFF, 0xFF],
    ];

    private const string X64CpuInfo = "processor\t: 0\nphysical id\t: 0\ncpu cores\t: 2\nmodel name\t: Intel(R) Core(TM) i7 CPU @ 3.20GHz\n\nprocessor\t: 1\nphysical id\t: 0\ncpu cores\t: 2\nmodel name\t: Intel(R) Core(TM) i7 CPU @ 3.20GHz\n\n\nmin freq\t:800\nmax freq\t:3200";
    private const string Arm64CpuInfo = "processor\t: 0\nBogoMIPS\t: 243.75\nFeatures\t: fp asimd evtstrm\nCPU implementer\t: 0x41\nCPU architecture: 8\nCPU variant\t: 0x3\nCPU part\t: 0xd0c\nCPU revision\t: 1\n\nprocessor\t: 1\nCPU implementer\t: 0x61\nCPU part\t: 0x000\n\n";
    private const string Sysctl = "hw.packages: 1\nhw.physicalcpu: 8\nhw.logicalcpu: 8\nhw.cpufrequency: 2400000000\nhw.cpufrequency_min: 800000000\nhw.cpufrequency_max: 3200000000\nmachdep.cpu.brand_string: Apple M1\nkern.boottime: { sec = 1, usec = 2 } Thu Jan  1 00:00:01 1970\n";

    [FuzzTarget("contextsnapshot-sections", MaxLength = 8 * 1024)]
    [FuzzSeedSource(nameof(GetCpuInfoSeeds))]
    [FuzzDictionary(nameof(CpuInfoTokens))]
    internal static void Sections(string content)
    {
        var expected = ReadSections(content);
        var actual = SectionsHelper.ParseSections(content, ':');

        FuzzAssert.Equal(expected.Count, actual.Length, "The number of sections is different");
        for (var i = 0; i < expected.Count; i++)
        {
            CheckValues(expected[i], actual[i]);
        }

        // One section that ignores the blank lines has the last value of each key
        var merged = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in expected.SelectMany(section => section))
        {
            merged[key] = value;
        }

        CheckValues(merged, SectionsHelper.ParseSection(content, ':'));

        static void CheckValues(Dictionary<string, string> expected, Dictionary<string, string> actual)
        {
            FuzzAssert.Equal(expected.Count, actual.Count, "The number of values is different");
            foreach (var (key, value) in expected)
            {
                FuzzAssert.Equal(value, actual.GetValueOrDefault(key), "A value is different");
            }
        }
    }

    [FuzzTarget("contextsnapshot-proc-cpuinfo", MaxLength = 8 * 1024)]
    [FuzzSeedSource(nameof(GetCpuInfoSeeds))]
    [FuzzDictionary(nameof(CpuInfoTokens))]
    internal static void ProcCpuInfo(string content)
    {
        var cpuInfo = ProcCpuInfoParser.ParseOutput(content);
        CheckCpuInfo(cpuInfo);

        var logicalCoreCount = ReadSections(content).Count(section => section.ContainsKey("processor"));
        FuzzAssert.Equal(logicalCoreCount, cpuInfo.LogicalCoreCount ?? 0, "The number of logical cores is not the number of sections with a processor");

        // The line endings do not matter
        CheckSameCpuInfo(cpuInfo, ProcCpuInfoParser.ParseOutput(content.Replace("\n", "\r\n", StringComparison.Ordinal)));
    }

    [FuzzTarget("contextsnapshot-sysctl", MaxLength = 8 * 1024)]
    [FuzzSeedSource(nameof(GetSysctlSeeds))]
    [FuzzDictionary(nameof(SysctlTokens))]
    internal static void SysctlOutput(string content)
    {
        var cpuInfo = SysctlCpuInfoParser.ParseOutput(content);
        CheckCpuInfo(cpuInfo);

        // The other names do not matter, and the last value of a name is the one that is read
        CheckSameCpuInfo(cpuInfo, SysctlCpuInfoParser.ParseOutput(content + "\nhw.other: 1\nno separator\n"));

        var other = SysctlCpuInfoParser.ParseOutput(content + "\n" + Sysctl);
        CheckSameCpuInfo(SysctlCpuInfoParser.ParseOutput(Sysctl), other);
        FuzzAssert.Equal("Apple M1", other.ProcessorName, "The name is different");
        FuzzAssert.Equal(8, other.LogicalCoreCount, "The number of logical cores is different");
    }

    [FuzzTarget("contextsnapshot-os-release")]
    [FuzzSeedSource(nameof(GetOsReleaseSeeds))]
    [FuzzDictionary(nameof(OsReleaseTokens))]
    internal static void OsRelease(string content)
    {
        var lines = content.Split('\n');
        var name = OperatingSystemSnapshot.GetNameByOsRelease(lines);

        var hasName = lines.Any(line => line.IndexOf('=', StringComparison.Ordinal) is >= 0 and var index && line[..index].Trim() is "ID" or "NAME" or "PRETTY_NAME");
        FuzzAssert.Equal(hasName, name is not null, "The file has a name if and only if it has an identifier, a name or a pretty name");

        FuzzAssert.Equal(name, OperatingSystemSnapshot.GetNameByOsRelease(["# comment", .. lines, "", "OTHER=\"value\""]), "The other lines change the name");
        FuzzAssert.Equal("Fuzz = OS", OperatingSystemSnapshot.GetNameByOsRelease([.. lines, "ID=debian", "PRETTY_NAME=\"Fuzz = OS\""]), "The pretty name is not used");
        FuzzAssert.Equal("Ubuntu 26.04", OperatingSystemSnapshot.GetNameByOsRelease([.. lines, "ID=ubuntu", "NAME='Ubuntu'", "VERSION=26.04"]), "The name and the version are not used");
    }

    [FuzzTarget("contextsnapshot-count-processors", MaxLength = 1024)]
    [FuzzSeedSource(nameof(GetCountProcessorsSeeds))]
    [FuzzDictionary(nameof(ProcessorTokens))]
    internal static void CountProcessors(ReadOnlySpan<byte> data)
    {
        // The bytes after the buffer have every bit set: a walk that reads them counts more processors than the reference
        const int PaddingLength = 1024;

        int physicalProcessorCount;
        int physicalCoreCount;
        int logicalCoreCount;
        unsafe
        {
            var buffer = (byte*)NativeMemory.AlignedAlloc((nuint)(data.Length + PaddingLength), 16);
            try
            {
                data.CopyTo(new Span<byte>(buffer, data.Length));
                new Span<byte>(buffer + data.Length, PaddingLength).Fill(0xFF);
                WindowsCpuInfoProvider.CountProcessors(buffer, (uint)data.Length, out physicalProcessorCount, out physicalCoreCount, out logicalCoreCount);
            }
            finally
            {
                NativeMemory.AlignedFree(buffer);
            }
        }

        var expected = CountProcessorsOfSpan(data);
        FuzzAssert.Equal(expected.PhysicalProcessorCount, physicalProcessorCount, "The number of processors is different");
        FuzzAssert.Equal(expected.PhysicalCoreCount, physicalCoreCount, "The number of cores is different");
        FuzzAssert.Equal(expected.LogicalCoreCount, logicalCoreCount, "The number of logical cores is different");
    }

    private static (int PhysicalProcessorCount, int PhysicalCoreCount, int LogicalCoreCount) CountProcessorsOfSpan(ReadOnlySpan<byte> data)
    {
        const int HeaderSize = 8; // Relationship and Size
        const int GroupCountOffset = 30;
        const int GroupMaskOffset = 32;
        var groupAffinitySize = IntPtr.Size + 8;

        var physicalProcessorCount = 0;
        var physicalCoreCount = 0;
        var logicalCoreCount = 0;
        while (data.Length >= HeaderSize)
        {
            var relationship = BinaryPrimitives.ReadInt32LittleEndian(data);
            var size = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
            if (size < HeaderSize || size > data.Length)
                break;

            var entry = data[..(int)size];
            data = data[(int)size..];
            if (relationship is 3)
            {
                physicalProcessorCount++;
            }
            else if (relationship is 0)
            {
                if (entry.Length < GroupMaskOffset)
                    break;

                var groupCount = BinaryPrimitives.ReadUInt16LittleEndian(entry[GroupCountOffset..]);
                if (GroupMaskOffset + ((long)groupCount * groupAffinitySize) > entry.Length)
                    break;

                physicalCoreCount++;
                for (var i = 0; i < groupCount; i++)
                {
                    foreach (var value in entry.Slice(GroupMaskOffset + (i * groupAffinitySize), IntPtr.Size))
                    {
                        logicalCoreCount += BitOperations.PopCount(value);
                    }
                }
            }
        }

        return (physicalProcessorCount, physicalCoreCount, logicalCoreCount);
    }

    // The sections are separated by blank lines. A line is "key: value", and the value ends at the next separator.
    private static List<Dictionary<string, string>> ReadSections(string content)
    {
        var result = new List<Dictionary<string, string>>();
        var section = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in content.Split('\n'))
        {
            if (line.All(c => c is '\r'))
            {
                AddSection();
                continue;
            }

            foreach (var item in line.Split('\r'))
            {
                var parts = item.Split(':');
                if (parts.Length > 1)
                {
                    section[parts[0].Trim()] = parts[1].Trim();
                }
            }
        }

        AddSection();
        return result;

        void AddSection()
        {
            if (section.Count > 0)
            {
                result.Add(section);
                section = new Dictionary<string, string>(StringComparer.Ordinal);
            }
        }
    }

    private static void CheckCpuInfo(CpuInfo cpuInfo)
    {
        FuzzAssert.True(cpuInfo.ProcessorName is not "", "The name is empty");
        FuzzAssert.True(cpuInfo.PhysicalProcessorCount is null or > 0, $"The number of processors is {cpuInfo.PhysicalProcessorCount}");
        FuzzAssert.True(cpuInfo.PhysicalCoreCount is null or > 0, $"The number of cores is {cpuInfo.PhysicalCoreCount}");
        FuzzAssert.True(cpuInfo.LogicalCoreCount is null or > 0, $"The number of logical cores is {cpuInfo.LogicalCoreCount}");
        CheckFrequency(cpuInfo.NominalFrequency);
        CheckFrequency(cpuInfo.MinFrequency);
        CheckFrequency(cpuInfo.MaxFrequency);

        static void CheckFrequency(Frequency? frequency)
        {
            if (frequency is { Hertz: var hertz })
            {
                FuzzAssert.True(hertz > 0 && double.IsFinite(hertz), $"The frequency is {hertz}");
            }
        }
    }

    private static void CheckSameCpuInfo(CpuInfo expected, CpuInfo actual)
    {
        FuzzAssert.Equal(expected.ProcessorName, actual.ProcessorName, "The name is different");
        FuzzAssert.Equal(expected.PhysicalProcessorCount, actual.PhysicalProcessorCount, "The number of processors is different");
        FuzzAssert.Equal(expected.PhysicalCoreCount, actual.PhysicalCoreCount, "The number of cores is different");
        FuzzAssert.Equal(expected.LogicalCoreCount, actual.LogicalCoreCount, "The number of logical cores is different");
        FuzzAssert.Equal(expected.NominalFrequency?.Hertz, actual.NominalFrequency?.Hertz, "The nominal frequency is different");
        FuzzAssert.Equal(expected.MinFrequency?.Hertz, actual.MinFrequency?.Hertz, "The minimum frequency is different");
        FuzzAssert.Equal(expected.MaxFrequency?.Hertz, actual.MaxFrequency?.Hertz, "The maximum frequency is different");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetCpuInfoSeeds()
    {
        yield return FuzzSeed.FromText("empty", "");
        yield return FuzzSeed.FromText("x64", X64CpuInfo);
        yield return FuzzSeed.FromText("x64-crlf", X64CpuInfo.Replace("\n", "\r\n", StringComparison.Ordinal));
        yield return FuzzSeed.FromText("arm64", Arm64CpuInfo);
        yield return FuzzSeed.FromText("arm64-several-kinds-of-cores", "processor\t: 0\nCPU implementer\t: 0x41\nCPU part\t: 0xd05\n\nprocessor\t: 1\nCPU implementer\t: 0x41\nCPU part\t: 0xd0b\n\nprocessor\t: 2\nCPU implementer\t: 0x61\nCPU part\t: 0x000\n\n");
        yield return FuzzSeed.FromText("model-name-only", "model name\t: CPU\n\n\nmin freq\t:800\nmax freq\t:3200");
        yield return FuzzSeed.FromText("empty-model-name", "processor\t: 0\nmodel name\t: \n");
        yield return FuzzSeed.FromText("out-of-range", "processor\t: 0\nphysical id\t: 0\ncpu cores\t: 2147483647\n\nprocessor\t: 1\nphysical id\t: 1\ncpu cores\t: 2147483647\n\nmax freq\t:1e308");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSysctlSeeds()
    {
        yield return FuzzSeed.FromText("empty", "");
        yield return FuzzSeed.FromText("arm64", Sysctl);
        yield return FuzzSeed.FromText("zero", "hw.packages: 0\nhw.physicalcpu: -1\nhw.logicalcpu: 2147483648\nhw.cpufrequency: 0\nmachdep.cpu.brand_string: \n");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetOsReleaseSeeds()
    {
        yield return FuzzSeed.FromText("empty", "");
        yield return FuzzSeed.FromText("ubuntu", "PRETTY_NAME=\"Ubuntu 24.04.1 LTS\"\nNAME=\"Ubuntu\"\nVERSION_ID=\"24.04\"\nVERSION=\"24.04.1 LTS (Noble Numbat)\"\nID=ubuntu\nID_LIKE=debian\n");
        yield return FuzzSeed.FromText("debian", "PRETTY_NAME=\"Debian GNU/Linux 13 (trixie)\"\nNAME=\"Debian GNU/Linux\"\nID=debian\n");
        yield return FuzzSeed.FromText("name-and-version", "NAME='Name'\nVERSION=1\n");
        yield return FuzzSeed.FromText("name-only", "NAME=Name\n");
        yield return FuzzSeed.FromText("id-only", "# comment\nID=alpine\n");
        yield return FuzzSeed.FromText("one-quote", "NAME=\"\nID='\n");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetCountProcessorsSeeds()
    {
        const int Core = 0;
        const int Cache = 2;
        const int Package = 3;

        yield return ("empty", []);
        yield return ("variable-sized-entries", [.. Entry(Package, 0b1111), .. Header(Cache, 16), .. new byte[8], .. Entry(Core, 0b0011), .. Entry(Core, 0b1100)]);
        yield return ("two-groups", Entry(Core, 0b0011, ulong.MaxValue));
        yield return ("entry-too-small-for-its-group-masks", [.. Entry(Core, 0b0011), .. EntryWithGroupCount(Core, 1000, 0b1100), .. Entry(Core, 0b0001)]);
        yield return ("entry-too-small-for-a-core", [.. Entry(Core, 0b0011), .. Header(Core, 8), .. Entry(Core, 0b0001)]);
        yield return ("entry-larger-than-the-buffer", [.. Entry(Core, 0b0011), .. Header(Package, 1000)]);
        yield return ("empty-entry", [.. Entry(Core, 0b0011), .. Header(Package, 0)]);
        yield return ("truncated-header", [.. Entry(Core, 0b0011), 3, 0, 0, 0]);

        static byte[] Header(int relationship, uint size)
        {
            var data = new byte[8];
            BinaryPrimitives.WriteInt32LittleEndian(data, relationship);
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), size);
            return data;
        }

        static byte[] Entry(int relationship, params ulong[] masks) => EntryWithGroupCount(relationship, (ushort)masks.Length, masks);

        static byte[] EntryWithGroupCount(int relationship, ushort groupCount, params ulong[] masks)
        {
            // Each GROUP_AFFINITY is the mask, the number of the group, and 6 reserved bytes
            var data = new byte[32 + (masks.Length * 16)];
            Header(relationship, (uint)data.Length).CopyTo(data, 0);
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(30), groupCount);
            for (var i = 0; i < masks.Length; i++)
            {
                BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(32 + (i * 16)), masks[i]);
            }

            return data;
        }
    }
}
