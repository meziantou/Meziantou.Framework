using BenchmarkDotNet.Running;
using Meziantou.Framework.Language.Benchmarks;

BenchmarkSwitcher.FromAssembly(typeof(ParseBenchmarks).Assembly).Run(args);
