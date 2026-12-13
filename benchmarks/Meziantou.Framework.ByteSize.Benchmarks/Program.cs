using BenchmarkDotNet.Running;
using Meziantou.Framework.ByteSizeBenchmarks;

BenchmarkSwitcher.FromAssembly(typeof(FormatBenchmark).Assembly).Run(args);
