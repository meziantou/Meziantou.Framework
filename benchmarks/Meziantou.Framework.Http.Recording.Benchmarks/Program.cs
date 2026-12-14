using BenchmarkDotNet.Running;
using Meziantou.Framework.Http.Recording.Benchmarks;

BenchmarkSwitcher.FromAssembly(typeof(ComputeFingerprintBenchmark).Assembly).Run(args);
