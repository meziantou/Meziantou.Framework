using BenchmarkDotNet.Running;
using Meziantou.Framework.Versioning.Benchmarks;

BenchmarkSwitcher.FromAssembly(typeof(SemanticVersionToStringBenchmark).Assembly).Run(args);
