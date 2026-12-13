using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Reports;
using BenchmarkDotNet.Running;
using Meziantou.Framework.Scheduling.Benchmarks;

// The default width truncates the rules
var config = DefaultConfig.Instance.WithSummaryStyle(SummaryStyle.Default.WithMaxParameterColumnWidth(40));
BenchmarkSwitcher.FromAssembly(typeof(NextOccurrenceBenchmarks).Assembly).Run(args, config);
