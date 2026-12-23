using System.Runtime.Versioning;
using BenchmarkDotNet.Attributes;

namespace Meziantou.Framework.Win32.Benchmarks;

/// <summary>Enumerates the whole change journal of the system drive, which must be active. It does not need administrator rights.</summary>
[MemoryDiagnoser]
[SupportedOSPlatform("windows10.0.17763")]
public class ChangeJournalBenchmarks
{
    private ChangeJournal _changeJournal = null!;

    [GlobalSetup]
    public void Setup() => _changeJournal = ChangeJournal.Open(new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!), unprivileged: true);

    [GlobalCleanup]
    public void Cleanup() => _changeJournal.Dispose();

    [Benchmark]
    public int EnumerateAllEntries()
    {
        var count = 0;
        foreach (var entry in _changeJournal.Entries)
        {
            count++;
        }

        return count;
    }
}
