using BenchmarkDotNet.Running;
using Meziantou.Framework.SlugBenchmarks;

BenchmarkSwitcher.FromAssembly(typeof(SlugBenchmark).Assembly).Run(args);
