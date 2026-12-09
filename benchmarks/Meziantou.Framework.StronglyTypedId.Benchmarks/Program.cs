using BenchmarkDotNet.Running;
using Meziantou.Framework.StronglyTypedId.Benchmarks;

BenchmarkSwitcher.FromAssembly(typeof(StronglyTypedIdSourceGeneratorBenchmark).Assembly).Run(args);
