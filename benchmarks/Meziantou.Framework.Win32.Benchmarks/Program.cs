using BenchmarkDotNet.Running;
using Meziantou.Framework.Win32.Benchmarks;

BenchmarkSwitcher.FromAssembly(typeof(ChangeJournalBenchmarks).Assembly).Run(args);
