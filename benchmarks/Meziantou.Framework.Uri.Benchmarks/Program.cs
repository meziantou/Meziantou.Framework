using BenchmarkDotNet.Running;
using Meziantou.Framework.Uri.Benchmarks;

BenchmarkSwitcher.FromAssembly(typeof(UrlPatternBenchmark).Assembly).Run(args);
