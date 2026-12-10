using BenchmarkDotNet.Running;
using Meziantou.Framework.AtlassianDataFormat.Benchmarks;

BenchmarkSwitcher.FromAssembly(typeof(AdfBenchmark).Assembly).Run(args);
