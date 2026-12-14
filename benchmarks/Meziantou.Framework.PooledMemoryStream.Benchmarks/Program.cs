using BenchmarkDotNet.Running;
using Meziantou.Framework.PooledMemoryStreamBenchmarks;

BenchmarkSwitcher.FromAssembly(typeof(SmallOperationsBenchmark).Assembly).Run(args);
