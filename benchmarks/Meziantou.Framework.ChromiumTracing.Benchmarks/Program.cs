using BenchmarkDotNet.Running;
using Meziantou.Framework.ChromiumTracing.Benchmarks;

BenchmarkSwitcher.FromAssembly(typeof(WriterBenchmarks).Assembly).Run(args);
