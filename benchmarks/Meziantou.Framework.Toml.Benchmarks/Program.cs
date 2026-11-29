using BenchmarkDotNet.Running;
using Meziantou.Framework.Toml.Benchmarks;

BenchmarkSwitcher.FromAssembly(typeof(ReaderBenchmarks).Assembly).Run(args);
