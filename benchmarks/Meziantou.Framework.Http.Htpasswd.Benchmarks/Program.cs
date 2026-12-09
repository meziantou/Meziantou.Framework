using BenchmarkDotNet.Running;
using Meziantou.Framework.Http.Htpasswd.Benchmarks;

BenchmarkSwitcher.FromAssembly(typeof(VerifyCredentialsBenchmark).Assembly).Run(args);
