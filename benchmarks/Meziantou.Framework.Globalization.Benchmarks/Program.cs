using BenchmarkDotNet.Running;
using Meziantou.Framework.GlobalizationBenchmarks;

BenchmarkSwitcher.FromAssembly(typeof(GetFormatterBenchmark).Assembly).Run(args);
