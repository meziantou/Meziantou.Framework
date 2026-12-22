using BenchmarkDotNet.Running;
using Meziantou.Framework.Globbing.Benchmarks;

BenchmarkSwitcher.FromAssembly(typeof(GlobIsMatchBenchmark).Assembly).Run(args);
