using BenchmarkDotNet.Running;
using Meziantou.Framework.OpenTelemetryCollector.Benchmarks;

BenchmarkSwitcher.FromAssembly(typeof(TailSamplerBenchmarks).Assembly).Run(args);
