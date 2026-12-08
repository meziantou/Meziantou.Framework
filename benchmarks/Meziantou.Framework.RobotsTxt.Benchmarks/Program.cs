using BenchmarkDotNet.Running;
using Meziantou.Framework.RobotsTxt.Benchmarks;

BenchmarkSwitcher.FromAssembly(typeof(IsAllowedBenchmark).Assembly).Run(args);
