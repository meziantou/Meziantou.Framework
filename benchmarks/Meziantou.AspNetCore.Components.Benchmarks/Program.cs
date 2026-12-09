using BenchmarkDotNet.Running;
using Meziantou.AspNetCore.Components.Benchmarks;

BenchmarkSwitcher.FromAssembly(typeof(GenericFormBenchmarks).Assembly).Run(args);
