using System.Threading.Channels;
using BenchmarkDotNet.Attributes;

namespace Meziantou.Framework.PooledMemoryStreamBenchmarks;

/// <summary>
/// Several threads use the shared pool at the same time. The results are per stream: with a pool that scales, they go down
/// as the number of threads goes up.
/// </summary>
[MemoryDiagnoser]
public class ConcurrentStreamsBenchmark
{
    private const int StreamCount = 200_000;

    private readonly byte[] _data = new byte[64 * 1024];

    [Params(1, 4, 8)]
    public int Threads { get; set; }

    /// <summary>Each stream is created and disposed on the same thread.</summary>
    [Benchmark(OperationsPerInvoke = StreamCount)]
    public void SameThread_1KB() => RunThreads(Threads, 1024);

    /// <summary>The same, with streams that need several blocks of the smallest size.</summary>
    [Benchmark(OperationsPerInvoke = StreamCount)]
    public void SameThread_32KB() => RunThreads(Threads, 32 * 1024);

    /// <summary>Each stream is created on a thread, and disposed on another one.</summary>
    [Benchmark(OperationsPerInvoke = StreamCount)]
    public void CrossThread_1KB()
    {
        var pairs = new Thread[Threads * 2];
        for (var i = 0; i < Threads; i++)
        {
            var channel = Channel.CreateBounded<PooledMemoryStream>(new BoundedChannelOptions(64) { SingleReader = true, SingleWriter = true });
            pairs[i * 2] = new Thread(() =>
            {
                for (var j = 0; j < StreamCount / Threads; j++)
                {
                    var stream = new PooledMemoryStream();
                    stream.Write(_data.AsSpan(0, 1024));
                    while (!channel.Writer.TryWrite(stream))
                        Thread.Yield();
                }
            });
            pairs[(i * 2) + 1] = new Thread(() =>
            {
                for (var j = 0; j < StreamCount / Threads; j++)
                {
                    PooledMemoryStream? stream;
                    while (!channel.Reader.TryRead(out stream))
                        Thread.Yield();

                    stream.Dispose();
                }
            });
        }

        StartAndJoin(pairs);
    }

    private void RunThreads(int count, int length)
    {
        var threads = new Thread[count];
        for (var i = 0; i < threads.Length; i++)
        {
            threads[i] = new Thread(() =>
            {
                for (var j = 0; j < StreamCount / count; j++)
                {
                    using var stream = new PooledMemoryStream();
                    stream.Write(_data.AsSpan(0, length));
                }
            });
        }

        StartAndJoin(threads);
    }

    private static void StartAndJoin(Thread[] threads)
    {
        foreach (var thread in threads)
            thread.Start();

        foreach (var thread in threads)
            thread.Join();
    }
}
