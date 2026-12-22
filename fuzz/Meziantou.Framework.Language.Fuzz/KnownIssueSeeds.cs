using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Language.Fuzz;

/// <summary>
/// The seeds that fail on library bugs the fuzzer found and that are not fixed yet. Every other seed must pass
/// (fuzz/Shared/FuzzReplayTests.cs); remove the entries of a bug once it is fixed.
/// </summary>
internal static class KnownIssueSeeds
{
    private static readonly HashSet<(string Target, string Seed)> Excluded = [];

    public static IEnumerable<(string Name, byte[] Data)> Exclude(string target, IEnumerable<(string Name, byte[] Data)> seeds) => seeds.Where(seed => !Excluded.Contains((target, seed.Name)));
}
