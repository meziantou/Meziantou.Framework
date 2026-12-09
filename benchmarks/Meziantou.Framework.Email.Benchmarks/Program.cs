using BenchmarkDotNet.Running;
using Meziantou.Framework.Email.Benchmarks;

BenchmarkSwitcher.FromAssembly(typeof(Base64Benchmarks).Assembly).Run(args);
