using BenchmarkDotNet.Running;
using Meziantou.Framework.Tds.Benchmarks;

BenchmarkSwitcher.FromAssembly(typeof(TdsResponseSerializerBenchmarks).Assembly).Run(args);
