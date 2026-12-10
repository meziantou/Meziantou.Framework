using BenchmarkDotNet.Running;
using Meziantou.Extensions.Logging.FileLogger.Benchmarks;

BenchmarkSwitcher.FromAssembly(typeof(FormatterBenchmark).Assembly).Run(args);
