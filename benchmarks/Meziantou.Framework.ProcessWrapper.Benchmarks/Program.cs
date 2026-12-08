using BenchmarkDotNet.Running;
using Meziantou.Framework.ProcessWrapperBenchmarks;

BenchmarkSwitcher.FromAssembly(typeof(OutputTargetBenchmarks).Assembly).Run(args);
