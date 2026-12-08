using BenchmarkDotNet.Running;
using Meziantou.Framework.Http.Caching.Benchmarks;

BenchmarkSwitcher.FromAssembly(typeof(FreshHitBenchmark).Assembly).Run(args);
