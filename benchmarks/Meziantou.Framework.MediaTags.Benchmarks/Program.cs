using BenchmarkDotNet.Running;
using Meziantou.Framework.MediaTags.Benchmarks;

BenchmarkSwitcher.FromAssembly(typeof(OggCrc32Benchmarks).Assembly).Run(args);
