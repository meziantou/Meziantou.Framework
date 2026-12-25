using Meziantou.Xunit;

namespace Meziantou.Framework.Unix.ControlGroups.Tests;

/// <summary>These use ordinary folders in place of the cgroup file system, so they run on every Unix without privileges.</summary>
[RunIf(TestOperatingSystems.Linux | TestOperatingSystems.MacOS)]
public sealed class CGroup2FileSystemTests : IDisposable
{
    private readonly TemporaryDirectory _directory = TemporaryDirectory.Create();

    public void Dispose() => _directory.Dispose();

    private static IEnumerable<string> GetEntries(string path) => Directory.EnumerateFileSystemEntries(path, "*", SearchOption.AllDirectories);

    // A folder that looks like a cgroup to the library
    private CGroup2 CreateFakeCGroup()
    {
        File.WriteAllText(_directory / "cgroup.controllers", "cpu memory\n");
        return new CGroup2(_directory.FullPath, parent: null);
    }

    [Fact]
    public void CreateOrGetChild_ShouldThrowWhenTheParentIsNotACGroupV2()
    {
        // What the root folder of cgroups v1 is: a tmpfs, without the files of cgroups v2
        var group = new CGroup2(_directory.FullPath, parent: null);

        var exception = Assert.Throws<PlatformNotSupportedException>(() => group.CreateOrGetChild("job"));
        Assert.Contains("cgroups v2", exception.Message, StringComparison.Ordinal);
        Assert.Empty(GetEntries(_directory.FullPath));
    }

    [Fact]
    public void CreateOrGetChild_ShouldThrowWhenTheParentDoesNotExist()
    {
        var group = new CGroup2(_directory / "deleted", parent: null);

        Assert.Throws<DirectoryNotFoundException>(() => group.CreateOrGetChild("job"));
        Assert.Empty(GetEntries(_directory.FullPath));
    }

    [Fact]
    public void CreateDirectory_ShouldNotCreateTheParentFolders()
    {
        // The parent can be deleted after CreateOrGetChild checked it
        Assert.Throws<DirectoryNotFoundException>(() => CGroup2.CreateDirectory(_directory / "deleted" / "job"));
        Assert.Empty(GetEntries(_directory.FullPath));
    }

    [Theory]
    [InlineData("job")]
    [InlineData("é 日本")]
    public void CreateOrGetChild_ShouldCreateTheFolderOnce(string name)
    {
        var group = CreateFakeCGroup();

        var created = group.CreateOrGetChild(name);
        Assert.True(Directory.Exists(_directory / name));

        var existing = group.CreateOrGetChild(name);
        Assert.Equal(created.Path, existing.Path);
    }

    [Fact]
    public void CreateOrGetChild_ShouldThrowWhenTheNameIsTheNameOfAFile()
    {
        var group = CreateFakeCGroup();

        Assert.Throws<IOException>(() => group.CreateOrGetChild("cgroup.controllers"));
    }

    public static TheoryData<string, Action<CGroup2>> WriteOperations => new()
    {
        { "cgroup.procs", group => group.AssociateProcess(1) },
        { "cgroup.threads", group => group.AssociateThread(1) },
        { "cgroup.subtree_control", group => group.SetControllers("cpu") },
        { "cgroup.freeze", group => group.Freeze() },
        { "cgroup.freeze", group => group.Unfreeze() },
        { "cgroup.kill", group => group.Kill() },
        { "cpu.weight", group => group.SetCpuWeight(100) },
        { "cpu.max", group => group.SetCpuMax(1000) },
        { "cpu.max", group => group.RemoveCpuMax() },
        { "memory.max", group => group.SetMemoryMax(1024) },
        { "memory.high", group => group.SetMemoryHigh(1024) },
        { "memory.low", group => group.SetMemoryLow(1024) },
        { "memory.min", group => group.SetMemoryMin(1024) },
        { "memory.swap.max", group => group.SetSwapMax(1024) },
        { "io.weight", group => group.SetDefaultIoWeight(100) },
        { "io.weight", group => group.SetIoWeight(8, 0, 100) },
        { "io.max", group => group.SetIoMax(8, 0, readBytesPerSecond: 1024) },
        { "io.max", group => group.RemoveIoMax(8, 0) },
        { "pids.max", group => group.SetPidsMax(10) },
        { "cpuset.cpus", group => group.SetCpusetCpus(0) },
        { "cpuset.mems", group => group.SetCpusetMems(0) },
        { "cpuset.cpus.partition", group => group.SetCpusetPartition("member") },
        { "hugetlb.2MB.max", group => group.SetHugeTlbMax("2MB", 0) },
    };

    [Theory]
    [MemberData(nameof(WriteOperations))]
    public void Write_ShouldThrowWhenTheInterfaceFileDoesNotExist(string fileName, Action<CGroup2> write)
    {
        var group = new CGroup2(_directory.FullPath, parent: null);

        var exception = Assert.Throws<FileNotFoundException>(() => write(group));
        Assert.Equal(_directory / fileName, exception.FileName);
        Assert.Empty(GetEntries(_directory.FullPath));

        var deletedGroup = new CGroup2(_directory / "deleted", parent: null);
        Assert.Throws<DirectoryNotFoundException>(() => write(deletedGroup));
        Assert.Empty(GetEntries(_directory.FullPath));
    }

    [Fact]
    public void Write_ShouldEndTheContentWithANewLine()
    {
        var group = CreateFakeCGroup();
        File.WriteAllText(_directory / "memory.max", "");
        File.WriteAllText(_directory / "cpuset.cpus", "");

        group.SetMemoryMax(1024);
        group.SetCpusetCpus();

        Assert.Equal("1024\n", File.ReadAllText(_directory / "memory.max"));
        Assert.Equal("\n", File.ReadAllText(_directory / "cpuset.cpus"));
    }

    [Fact]
    public void GetProcessesAndGetThreads_ShouldThrowWhenTheyAreCalled()
    {
        var group = new CGroup2(_directory / "deleted", parent: null);

        Assert.Throws<DirectoryNotFoundException>(() => { _ = group.GetProcesses(); });
        Assert.Throws<DirectoryNotFoundException>(() => { _ = group.GetThreads(); });
    }

    [Fact]
    public void GetProcesses_ShouldReadTheFileOnce()
    {
        var group = CreateFakeCGroup();
        File.WriteAllText(_directory / "cgroup.procs", "12\n7\n");

        var processes = group.GetProcesses();
        File.Delete(_directory / "cgroup.procs");

        Assert.Equal([12, 7], processes);
        Assert.Equal([12, 7], processes);
    }
}
