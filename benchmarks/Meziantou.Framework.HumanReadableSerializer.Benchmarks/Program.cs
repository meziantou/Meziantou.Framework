using BenchmarkDotNet.Running;
using Meziantou.Framework.HumanReadableSerializer.Benchmarks;

BenchmarkSwitcher.FromAssembly(typeof(SerializeBenchmark).Assembly).Run(args);
