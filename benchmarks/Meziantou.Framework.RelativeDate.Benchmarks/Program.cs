using BenchmarkDotNet.Running;
using Meziantou.Framework.RelativeDateBenchmarks;

BenchmarkSwitcher.FromAssembly(typeof(RelativeDateBenchmark).Assembly).Run(args);
