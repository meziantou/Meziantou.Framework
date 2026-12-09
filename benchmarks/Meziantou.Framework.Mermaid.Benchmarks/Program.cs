using BenchmarkDotNet.Running;
using Meziantou.Framework.Mermaid.Benchmarks;

BenchmarkSwitcher.FromAssembly(typeof(MermaidParseBenchmarks).Assembly).Run(args);
