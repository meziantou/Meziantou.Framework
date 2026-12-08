using BenchmarkDotNet.Running;
using Meziantou.Framework.Benchmarks;

BenchmarkSwitcher.FromAssembly(typeof(SoundexBenchmarks).Assembly).Run(args);
