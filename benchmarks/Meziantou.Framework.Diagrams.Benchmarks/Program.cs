using BenchmarkDotNet.Running;
using Meziantou.Framework.Benchmarks;

BenchmarkSwitcher.FromAssembly(typeof(DiagramsBenchmarks).Assembly).Run(args);
