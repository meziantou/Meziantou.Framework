using BenchmarkDotNet.Running;
using Meziantou.Framework.TypeConverter.Benchmarks;

BenchmarkSwitcher.FromAssembly(typeof(NullableConversionBenchmarks).Assembly).Run(args);
