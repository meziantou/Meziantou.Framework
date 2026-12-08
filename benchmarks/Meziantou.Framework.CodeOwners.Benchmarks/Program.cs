using BenchmarkDotNet.Running;
using Meziantou.Framework.CodeOwners.Benchmarks;

BenchmarkSwitcher.FromAssembly(typeof(FindEntriesBenchmarks).Assembly).Run(args);
