using BenchmarkDotNet.Running;
using Meziantou.Framework.Ntp.Benchmarks;

BenchmarkSwitcher.FromAssembly(typeof(NtpServerBenchmarks).Assembly).Run(args);
