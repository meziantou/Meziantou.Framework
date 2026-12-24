#pragma warning disable CA1869

using System.Collections.Immutable;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Text.Json.Serialization;
using Meziantou.Framework.Diagnostics.ContextSnapshot.Internals;
using Meziantou.Xunit;
using Windows.Win32.System.SystemInformation;

namespace Meziantou.Framework.Diagnostics.ContextSnapshot.Tests;

public sealed class SnapshotTests(ITestOutputHelper testOutputHelper)
{
    [Fact]
    public void ReadmeExample_Serialize()
    {
        #region ContextSnapshot_Serialize
        var snapshot = new ContextSnapshotBuilder().AddDefault().BuildSnapshot();

        // You can serialize the context
        var json = JsonSerializer.Serialize(snapshot, new JsonSerializerOptions
        {
            RespectNullableAnnotations = true,
            RespectRequiredConstructorParameters = true,
            WriteIndented = true,
            Converters =
            {
                new JsonStringEnumConverter(),
            },
        });
        #endregion

        Assert.StartsWith("{", json);
    }

    [Fact]
    public void IsJsonSerializable()
    {
        var builder = new ContextSnapshotBuilder();
        builder.AddDefault();
        var snapshot = builder.BuildSnapshot();

        testOutputHelper.WriteLine(JsonSerializer.Serialize(snapshot, new JsonSerializerOptions
        {
            RespectNullableAnnotations = true,
            RespectRequiredConstructorParameters = true,
            WriteIndented = true,
            Converters =
            {
                new JsonStringEnumConverter(),
            },
        }));
    }

    [Fact]
    public void DocumentationExample()
    {
        #region ContextSnapshotBuilder_AddDefault
        var builder = new ContextSnapshotBuilder();
        builder.AddDefault();
        var snapshot = builder.BuildSnapshot();

        // Serialize for logging
        var json = JsonSerializer.Serialize(snapshot, new JsonSerializerOptions(JsonSerializerDefaults.Strict) { WriteIndented = true });
        Assert.StartsWith("{", json);
        #endregion
    }

    [Fact]
    public void DocumentationExample_SelectParts()
    {
        #region ContextSnapshot_SelectParts
        var snapshot = new ContextSnapshotBuilder()
            .AddOperatingSystem()
            .AddDotnetRuntime()
            .AddProcessorCount()
            .AddValue("Application.Version", "1.2.3")
            .BuildSnapshot();

        // The keys are sorted in ordinal order
        Assert.Equal(["Application.Version", "Dotnet", "OperatingSystem", "ProcessorCount"], snapshot.Keys);
        Assert.Equal("1.2.3", snapshot["Application.Version"]);

        // Each value is an object you can read, or serialize with the rest of the snapshot
        var operatingSystem = Assert.IsType<OperatingSystemSnapshot>(snapshot["OperatingSystem"]);
        Assert.Equal(OperatingSystem.IsWindows(), operatingSystem.IsWindows);
        #endregion
    }

    [Fact]
    public void DocumentationExample_RedactEnvironmentVariables()
    {
        #region ContextSnapshot_RedactEnvironmentVariables
        // By default, the value of a variable whose name contains TOKEN, SECRET, PASSWORD, API_KEY... is replaced by "***"
        Assert.True(ContextSnapshotBuilder.IsSecretEnvironmentVariableName("GITHUB_TOKEN"));
        Assert.True(ContextSnapshotBuilder.IsSecretEnvironmentVariableName("ConnectionStrings__Password"));
        Assert.False(ContextSnapshotBuilder.IsSecretEnvironmentVariableName("ConnectionStrings__Default"));

        // Extend the default rule to redact the connection strings too
        var snapshot = new ContextSnapshotBuilder()
            .AddEnvironmentVariables(EnvironmentVariableTarget.Process, name =>
                ContextSnapshotBuilder.IsSecretEnvironmentVariableName(name) ||
                name.StartsWith("ConnectionStrings__", StringComparison.OrdinalIgnoreCase))
            .BuildSnapshot();

        var variables = Assert.IsType<ImmutableSortedDictionary<string, object>>(snapshot["EnvironmentVariables.Process"]);
        foreach (var (name, value) in variables)
        {
            if (name.StartsWith("ConnectionStrings__", StringComparison.OrdinalIgnoreCase))
            {
                Assert.Equal(ContextSnapshotBuilder.RedactedValue, value);
            }
        }
        #endregion
    }

    [Fact]
    public void HasAppContextData()
    {
        var builder = new ContextSnapshotBuilder();
        builder.AddAppContextData();
        var snapshot = builder.BuildSnapshot();
        Assert.NotEmpty(snapshot);
    }

    [Fact]
    public void PathEnvironmentVariableIsSplitOnThePlatformSeparator()
    {
        var builder = new ContextSnapshotBuilder();
        builder.AddEnvironmentVariables(EnvironmentVariableTarget.Process);
        var snapshot = builder.BuildSnapshot();

        var variables = Assert.IsType<ImmutableSortedDictionary<string, object>>(snapshot["EnvironmentVariables.Process"]);
        var expected = Environment.GetEnvironmentVariable("PATH")!.Split(Path.PathSeparator);

        // Windows names the variable "Path" and the snapshot dictionary compares keys ordinally.
        var pathKey = variables.Keys.Single(key => string.Equals(key, "PATH", StringComparison.OrdinalIgnoreCase));

        Assert.Equal(expected, Assert.IsType<ImmutableArray<string>>(variables[pathKey]));
    }

    // Sets CONTEXTSNAPSHOT_TEST_* and snapshots the process environment, so it must not run beside any other test
    [Fact(DisableParallelization = true)]
    public void SecretShapedEnvironmentVariablesAreRedactedByDefault()
    {
        Environment.SetEnvironmentVariable("CONTEXTSNAPSHOT_TEST_API_TOKEN", "super-secret");
        Environment.SetEnvironmentVariable("CONTEXTSNAPSHOT_TEST_PLAIN", "visible");
        try
        {
            var builder = new ContextSnapshotBuilder();
            builder.AddEnvironmentVariables(EnvironmentVariableTarget.Process);
            var variables = Assert.IsType<ImmutableSortedDictionary<string, object>>(builder.BuildSnapshot()["EnvironmentVariables.Process"]);

            Assert.Equal(ContextSnapshotBuilder.RedactedValue, variables["CONTEXTSNAPSHOT_TEST_API_TOKEN"]);
            Assert.Equal("visible", variables["CONTEXTSNAPSHOT_TEST_PLAIN"]);
        }
        finally
        {
            Environment.SetEnvironmentVariable("CONTEXTSNAPSHOT_TEST_API_TOKEN", value: null);
            Environment.SetEnvironmentVariable("CONTEXTSNAPSHOT_TEST_PLAIN", value: null);
        }
    }

    // Sets CONTEXTSNAPSHOT_TEST_API_TOKEN and snapshots the process environment, so it must not run beside any other test
    [Fact(DisableParallelization = true)]
    public void EnvironmentVariableRedactionCanBeOverridden()
    {
        Environment.SetEnvironmentVariable("CONTEXTSNAPSHOT_TEST_API_TOKEN", "super-secret");
        try
        {
            var builder = new ContextSnapshotBuilder();
            builder.AddEnvironmentVariables(EnvironmentVariableTarget.Process, _ => false);
            var variables = Assert.IsType<ImmutableSortedDictionary<string, object>>(builder.BuildSnapshot()["EnvironmentVariables.Process"]);

            Assert.Equal("super-secret", variables["CONTEXTSNAPSHOT_TEST_API_TOKEN"]);
        }
        finally
        {
            Environment.SetEnvironmentVariable("CONTEXTSNAPSHOT_TEST_API_TOKEN", value: null);
        }
    }

    [Fact]
    public void BuildSnapshot_KeysAreInOrdinalOrder()
    {
        var builder = new ContextSnapshotBuilder();
        foreach (var key in new[] { "a", "B", "_x", "A", "b", "a-b", "ab" })
        {
            builder.AddValue(key, 1);
        }

        Assert.Equal(["A", "B", "_x", "a", "a-b", "ab", "b"], builder.BuildSnapshot().Keys);
    }

    [Fact]
    public void BuildSnapshot_KeysThatTheCultureConsidersEqual()
    {
        var snapshot = new ContextSnapshotBuilder().AddValue("key", 1).AddValue("k\u00ADey", 2).BuildSnapshot();

        Assert.Equal(1, snapshot["key"]);
        Assert.Equal(2, snapshot["k\u00ADey"]);
    }

    // Sets CONTEXTSNAPSHOT_TEST_* and snapshots the process environment, so it must not run beside any other test
    [Fact(DisableParallelization = true)]
    public void EnvironmentVariablesAreInOrdinalOrder()
    {
        string[] names = ["CONTEXTSNAPSHOT_TEST_B", "CONTEXTSNAPSHOT_TEST__x", "CONTEXTSNAPSHOT_TEST_a", "CONTEXTSNAPSHOT_TEST_a-b", "CONTEXTSNAPSHOT_TEST_ab"];
        foreach (var name in names)
        {
            Environment.SetEnvironmentVariable(name, "value");
        }

        try
        {
            var snapshot = new ContextSnapshotBuilder().AddEnvironmentVariables(EnvironmentVariableTarget.Process).BuildSnapshot();
            var variables = Assert.IsType<ImmutableSortedDictionary<string, object>>(snapshot["EnvironmentVariables.Process"]);

            Assert.Equal(names, variables.Keys.Where(name => name.StartsWith("CONTEXTSNAPSHOT_TEST_", StringComparison.Ordinal)));
            Assert.Equal(variables.Keys.Order(StringComparer.Ordinal), variables.Keys);
        }
        finally
        {
            foreach (var name in names)
            {
                Environment.SetEnvironmentVariable(name, value: null);
            }
        }
    }

    // The current directory is shared by the whole process, so it must not run beside any other test.
    // Windows does not allow to delete the current directory of a process.
    [Fact(DisableParallelization = true), RunIf(TestOperatingSystems.Linux | TestOperatingSystems.MacOS)]
    public void AddDefault_CurrentDirectoryIsDeleted()
    {
        var currentDirectory = Environment.CurrentDirectory;
        var deletedDirectory = Directory.CreateTempSubdirectory().FullName;
        try
        {
            Environment.CurrentDirectory = deletedDirectory;
            Directory.Delete(deletedDirectory);

            var snapshot = new ContextSnapshotBuilder().AddDefault().BuildSnapshot();

            Assert.Null(snapshot["CurrentDirectory"]);
            Assert.Equal(Environment.ProcessId, Assert.IsType<CurrentProcessSnapshot>(snapshot["Process"]).Id);
        }
        finally
        {
            Environment.CurrentDirectory = currentDirectory;
        }
    }

    // Changes the configuration of the process, so it must not run beside any other test
    [Theory(DisableParallelization = true)]
    [InlineData("false", "1", false)]
    [InlineData("false", "true", false)]
    [InlineData("false", null, false)]
    [InlineData("true", "0", true)]
    [InlineData("true", null, true)]
    [InlineData(null, "1", true)]
    [InlineData(null, "TRUE", true)]
    [InlineData(null, "0", false)]
    [InlineData(null, null, false)]
    public void GlobalizationInvariant_SwitchHasPrecedenceOverEnvironmentVariable(string? switchValue, string? environmentVariable, bool expected)
    {
        const string SwitchName = "System.Globalization.Invariant";
        const string EnvironmentVariableName = "DOTNET_SYSTEM_GLOBALIZATION_INVARIANT";

        var originalSwitchValue = AppContext.GetData(SwitchName);
        var originalEnvironmentVariable = Environment.GetEnvironmentVariable(EnvironmentVariableName);
        try
        {
            AppContext.SetData(SwitchName, switchValue);
            Environment.SetEnvironmentVariable(EnvironmentVariableName, environmentVariable);

            var snapshot = new ContextSnapshotBuilder().AddCulture().BuildSnapshot();

            Assert.Equal(expected, Assert.IsType<CultureSnapshot>(snapshot["Culture"]).GlobalizationInvariant);
        }
        finally
        {
            AppContext.SetData(SwitchName, originalSwitchValue);
            Environment.SetEnvironmentVariable(EnvironmentVariableName, originalEnvironmentVariable);
        }
    }

    [Fact]
    public void OperatingSystemSnapshot_IsMacOS()
    {
        var snapshot = new ContextSnapshotBuilder().AddOperatingSystem().BuildSnapshot();
        Assert.Equal(OperatingSystem.IsMacOS(), Assert.IsType<OperatingSystemSnapshot>(snapshot["OperatingSystem"]).IsMacOS);
    }

    [Fact]
    public void SpecialFolderShouldContainsAllValues()
    {
        var snapshot = new SpecialFolderSnapshot();

        foreach (var folder in Enum.GetNames<Environment.SpecialFolder>())
        {
            var expectedValue = Environment.GetFolderPath(Enum.Parse<Environment.SpecialFolder>(folder, ignoreCase: false));
            var property = typeof(SpecialFolderSnapshot).GetProperty(folder);
            Assert.NotNull(property);
            var actualValue = property.GetValue(snapshot);

            Assert.Equal(expectedValue, actualValue);
        }
    }

    [Fact]
    public void CpuSnapshotTest()
    {
        var snapshot = CpuSnapshot.Get();
        if (OperatingSystem.IsWindows() || OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            Assert.NotNull(snapshot.LogicalCoreCount);
        }

        Assert.NotEqual(0, snapshot.LogicalCoreCount);
        Assert.NotEqual(0, snapshot.PhysicalCoreCount);
        Assert.NotEqual(0, snapshot.MaxFrequency);
    }

    [Fact]
    public void CpuSnapshotDocumentationExample()
    {
        #region CpuSnapshot_AddCpu
        var snapshot = new ContextSnapshotBuilder().AddCpu().BuildSnapshot();
        var cpuInfo = Assert.IsType<CpuSnapshot>(snapshot["CPU"]);

        // A value is null when it is not available on the current platform
        Assert.NotEqual("", cpuInfo.ProcessorName);
        Assert.True(cpuInfo.PhysicalCoreCount is null or > 0);
        Assert.True(cpuInfo.LogicalCoreCount is null or > 0);
        Assert.True(cpuInfo.MaxFrequency is null or > 0); // in hertz
        #endregion
    }

    [Fact]
    public void ProcCpuInfoParserReadsAppendedFrequencies()
    {
        // /proc/cpuinfo blocks are separated by a blank line and the file ends with one. The frequencies
        // are appended as an extra section, which must not be mistaken for another logical core.
        var content = "processor\t: 0\nphysical id\t: 0\ncpu cores\t: 2\nmodel name\t: Intel(R) Core(TM) i7 CPU @ 3.20GHz\n\n"
                    + "processor\t: 1\nphysical id\t: 0\ncpu cores\t: 2\nmodel name\t: Intel(R) Core(TM) i7 CPU @ 3.20GHz\n\n"
                    + "\nmin freq\t:800\nmax freq\t:3200";

        var cpuInfo = ProcCpuInfoParser.ParseOutput(content);

        Assert.Equal("Intel(R) Core(TM) i7 CPU @ 3.20GHz", cpuInfo.ProcessorName);
        Assert.Equal(1, cpuInfo.PhysicalProcessorCount);
        Assert.Equal(2, cpuInfo.PhysicalCoreCount);
        Assert.Equal(2, cpuInfo.LogicalCoreCount);
        Assert.Equal(Frequency.FromMHz(800), cpuInfo.MinFrequency);
        Assert.Equal(Frequency.FromMHz(3200), cpuInfo.MaxFrequency);
    }

    [Fact]
    public void ProcCpuInfoParserReadsFrequenciesConvertedFromKiloHertz()
    {
        // cpuinfo_min_freq / cpuinfo_max_freq are in kHz; the provider converts them to the MHz form the parser expects.
        var minFrequency = new Frequency(800000, FrequencyUnit.KHz);
        var maxFrequency = new Frequency(3200000, FrequencyUnit.KHz);
        var content = $"model name\t: CPU\n\n\nmin freq\t:{minFrequency.ToMHz()}\nmax freq\t:{maxFrequency.ToMHz()}";

        var cpuInfo = ProcCpuInfoParser.ParseOutput(content);

        Assert.Equal(Frequency.FromMHz(800), cpuInfo.MinFrequency);
        Assert.Equal(Frequency.FromMHz(3200), cpuInfo.MaxFrequency);
    }

    [Fact]
    public void ProcCpuInfoParser_Arm64()
    {
        const string Core = "BogoMIPS\t: 243.75\nFeatures\t: fp asimd evtstrm aes pmull sha1 sha2 crc32 atomics\nCPU implementer\t: 0x41\nCPU architecture: 8\nCPU variant\t: 0x3\nCPU part\t: 0xd0c\nCPU revision\t: 1\n\n";

        var cpuInfo = ProcCpuInfoParser.ParseOutput("processor\t: 0\n" + Core + "processor\t: 1\n" + Core);

        Assert.Equal("Neoverse-N1", cpuInfo.ProcessorName);
        Assert.Equal(2, cpuInfo.LogicalCoreCount);
        Assert.Null(cpuInfo.PhysicalProcessorCount);
        Assert.Null(cpuInfo.PhysicalCoreCount);
    }

    [Fact]
    public void ProcCpuInfoParser_Arm64_SeveralKindsOfCores()
    {
        const string Content = "processor\t: 0\nCPU implementer\t: 0x41\nCPU part\t: 0xd05\n\n"
                             + "processor\t: 1\nCPU implementer\t: 0x41\nCPU part\t: 0xd0b\n\n"
                             + "processor\t: 2\nCPU implementer\t: 0x61\nCPU part\t: 0x000\n\n";

        var cpuInfo = ProcCpuInfoParser.ParseOutput(Content);

        Assert.Equal("Cortex-A55, Cortex-A76, CPU implementer 0x61, part 0x000", cpuInfo.ProcessorName);
        Assert.Equal(3, cpuInfo.LogicalCoreCount);
    }

    [Fact]
    public void ProcCpuInfoParser_ValuesOutOfRange()
    {
        const string Content = "processor\t: 0\nphysical id\t: 0\ncpu cores\t: 2147483647\n\n"
                             + "processor\t: 1\nphysical id\t: 1\ncpu cores\t: 2147483647\n\n"
                             + "max freq\t:1e308";

        var cpuInfo = ProcCpuInfoParser.ParseOutput(Content);

        Assert.Equal(2, cpuInfo.PhysicalProcessorCount);
        Assert.Null(cpuInfo.PhysicalCoreCount);
        Assert.Null(cpuInfo.MaxFrequency);
    }

    [Theory]
    [InlineData("package_cpus_list", "core_cpus_list")]
    [InlineData("core_siblings_list", "thread_siblings_list")]
    public void CpuTopology_Read(string packageFileName, string coreFileName)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            // 2 processors, 3 cores, the first one with 2 logical cores
            AddCore("cpu0", "0-1", "0-1");
            AddCore("cpu1", "0-1", "0-1");
            AddCore("cpu2", "2,10", "2");
            AddCore("cpu10", "2,10", "10");

            // cpu3 is offline, and the others are not cores
            root.CreateSubdirectory("cpu3");
            root.CreateSubdirectory("cpufreq/topology");
            root.CreateSubdirectory("cpuidle");

            var topology = CpuTopology.Read(root.FullName);

            Assert.NotNull(topology);
            Assert.Equal(2, topology.PhysicalProcessorCount);
            Assert.Equal(3, topology.PhysicalCoreCount);
            Assert.Equal(4, topology.LogicalCoreCount);

            // The counts of /proc/cpuinfo have the precedence
            var cpuInfo = ProcCpuInfoParser.ParseOutput("processor\t: 0\nCPU implementer\t: 0x41\nCPU part\t: 0xd0c\n").WithMissingCounts(topology);
            Assert.Equal("Neoverse-N1", cpuInfo.ProcessorName);
            Assert.Equal(2, cpuInfo.PhysicalProcessorCount);
            Assert.Equal(3, cpuInfo.PhysicalCoreCount);
            Assert.Equal(1, cpuInfo.LogicalCoreCount);
        }
        finally
        {
            root.Delete(recursive: true);
        }

        void AddCore(string name, string package, string core)
        {
            var directory = root.CreateSubdirectory(name + "/topology").FullName;
            File.WriteAllText(Path.Combine(directory, packageFileName), package + "\n");
            File.WriteAllText(Path.Combine(directory, coreFileName), core + "\n");
        }
    }

    [Fact]
    public void CpuTopology_Read_DirectoryDoesNotExist()
    {
        Assert.Null(CpuTopology.Read(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))));
    }

    [Theory, RunIf(TestOperatingSystems.Linux | TestOperatingSystems.MacOS)]
    [InlineData("exec sleep 30")]
    [InlineData("echo output; sleep 30")]
    [InlineData("exec >&-; sleep 30")] // Closes its output, but does not end
    [InlineData("sleep 30 & exit 0")] // Ends, but its child has the output
    public void ProcessHelper_ProcessThatDoesNotEndIsStopped(string script)
    {
        var stopwatch = Stopwatch.StartNew();

        Assert.Null(ProcessHelper.RunAndReadOutput("/bin/sh", $"-c \"{script}\"", TimeSpan.FromSeconds(1)));
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(20), $"The process was stopped after {stopwatch.Elapsed}");
    }

    [Fact, RunIf(TestOperatingSystems.Linux | TestOperatingSystems.MacOS)]
    public void ProcessHelper_ReadsTheOutput()
    {
        Assert.Equal("a\nb\n", ProcessHelper.RunAndReadOutput("/bin/sh", "-c \"echo a; echo b\"", TimeSpan.FromMinutes(1)));
    }

    // Blocks the thread pool of the whole process, so it must not run beside any other test
    [Fact(DisableParallelization = true), RunIf(TestOperatingSystems.Linux | TestOperatingSystems.MacOS)]
    public void ProcessHelper_ThreadPoolIsStarved()
    {
        using var release = new ManualResetEventSlim();
        using var blockedItems = new CountdownEvent(500);
        for (var i = 0; i < blockedItems.InitialCount; i++)
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                release.Wait();
                blockedItems.Signal();
            });
        }

        string? output;
        try
        {
            output = ProcessHelper.RunAndReadOutput("/bin/sh", "-c \"echo a; sleep 0.2; echo b\"", TimeSpan.FromSeconds(10));
        }
        finally
        {
            release.Set();
            blockedItems.Wait();
        }

        Assert.Equal("a\nb\n", output);
    }

    // The current directory is shared by the whole process, so it must not run beside any other test
    [Fact(DisableParallelization = true), RunIf(TestOperatingSystems.MacOS)]
    [UnsupportedOSPlatform("windows")]
    public void SysctlCpuInfoProvider_DoesNotRunAFileOfTheCurrentDirectory()
    {
        var currentDirectory = Environment.CurrentDirectory;
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(directory.FullName, "sysctl");
            File.WriteAllText(path, "#!/bin/sh\necho 'machdep.cpu.brand_string: FAKE CPU'\n");
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Environment.CurrentDirectory = directory.FullName;

            var cpuInfo = SysctlCpuInfoProvider.Load();

            Assert.NotNull(cpuInfo);
            Assert.NotNull(cpuInfo.LogicalCoreCount);
            Assert.NotEqual("FAKE CPU", cpuInfo.ProcessorName);
        }
        finally
        {
            Environment.CurrentDirectory = currentDirectory;
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void CountProcessorsStopsAtAnEntryTooSmallForItsGroupMasks()
    {
        var buffer = new List<byte>();
        AddProcessorEntry(buffer, LOGICAL_PROCESSOR_RELATIONSHIP.RelationProcessorCore, groupMask: 0b0011);

        // GroupCount says the masks continue past the entry, into the next one and past the end of the buffer
        AddProcessorEntry(buffer, LOGICAL_PROCESSOR_RELATIONSHIP.RelationProcessorCore, groupMask: 0b1100, groupCount: 1000);
        AddProcessorEntry(buffer, LOGICAL_PROCESSOR_RELATIONSHIP.RelationProcessorCore, groupMask: 0b0001);

        var bytes = buffer.ToArray();
        unsafe
        {
            fixed (byte* ptr = bytes)
            {
                WindowsCpuInfoProvider.CountProcessors(ptr, (uint)bytes.Length, out var physicalProcessorCount, out var physicalCoreCount, out var logicalCoreCount);
                Assert.Equal(0, physicalProcessorCount);
                Assert.Equal(1, physicalCoreCount);
                Assert.Equal(2, logicalCoreCount);
            }
        }
    }

    [Fact]
    public void CountProcessorsWalksVariableSizedEntries()
    {
        var buffer = new List<byte>();
        AddProcessorEntry(buffer, LOGICAL_PROCESSOR_RELATIONSHIP.RelationProcessorPackage, groupMask: 0b1111);

        // An entry of another kind, smaller than SYSTEM_LOGICAL_PROCESSOR_INFORMATION_EX, must be skipped using its Size
        AddOpaqueEntry(buffer, LOGICAL_PROCESSOR_RELATIONSHIP.RelationCache, size: 16);

        AddProcessorEntry(buffer, LOGICAL_PROCESSOR_RELATIONSHIP.RelationProcessorCore, groupMask: 0b0011);
        AddProcessorEntry(buffer, LOGICAL_PROCESSOR_RELATIONSHIP.RelationProcessorCore, groupMask: 0b1100);

        var bytes = buffer.ToArray();
        unsafe
        {
            fixed (byte* ptr = bytes)
            {
                WindowsCpuInfoProvider.CountProcessors(ptr, (uint)bytes.Length, out var physicalProcessorCount, out var physicalCoreCount, out var logicalCoreCount);
                Assert.Equal(1, physicalProcessorCount);
                Assert.Equal(2, physicalCoreCount);
                Assert.Equal(4, logicalCoreCount);
            }
        }

        static void AddOpaqueEntry(List<byte> buffer, LOGICAL_PROCESSOR_RELATIONSHIP relationship, uint size)
        {
            var entry = new byte[size];
            BitConverter.TryWriteBytes(entry, (int)relationship);
            BitConverter.TryWriteBytes(entry.AsSpan(sizeof(int)), size);
            buffer.AddRange(entry);
        }
    }

    private static void AddProcessorEntry(List<byte> buffer, LOGICAL_PROCESSOR_RELATIONSHIP relationship, nuint groupMask, ushort groupCount = 1)
    {
        var entry = default(SYSTEM_LOGICAL_PROCESSOR_INFORMATION_EX);
        entry.Relationship = relationship;
        entry.Size = (uint)sizeof(SYSTEM_LOGICAL_PROCESSOR_INFORMATION_EX);
        entry.Anonymous.Processor.GroupCount = groupCount;
        unsafe
        {
            entry.Anonymous.Processor.GroupMask[0].Mask = groupMask;
        }

        buffer.AddRange(unsafe(MemoryMarshal.AsBytes(new ReadOnlySpan<SYSTEM_LOGICAL_PROCESSOR_INFORMATION_EX>(in entry))));
    }
}
