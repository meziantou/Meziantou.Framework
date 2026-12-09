using BenchmarkDotNet.Running;
using Meziantou.Framework.HtmlToMarkdownBenchmarks;

BenchmarkSwitcher.FromAssembly(typeof(HtmlToMarkdownBenchmark).Assembly).Run(args);
