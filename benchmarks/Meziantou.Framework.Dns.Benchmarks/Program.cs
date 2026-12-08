using BenchmarkDotNet.Running;
using Meziantou.Framework.Dns.Benchmarks;

BenchmarkSwitcher.FromAssembly(typeof(ServerBenchmarks).Assembly).Run(args);
