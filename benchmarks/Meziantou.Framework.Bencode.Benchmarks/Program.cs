using BenchmarkDotNet.Running;
using Meziantou.Framework.Bencode.Benchmarks;

BenchmarkSwitcher.FromAssembly(typeof(DecodeBenchmarks).Assembly).Run(args);
