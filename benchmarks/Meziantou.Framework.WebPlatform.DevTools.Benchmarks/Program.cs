using BenchmarkDotNet.Running;
using Meziantou.Framework.WebPlatform.DevTools.Benchmarks;

BenchmarkSwitcher.FromAssembly(typeof(CdpConnectionSendBenchmarks).Assembly).Run(args);
