using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Fuzz;

public static partial class WebPlatformFuzzTargets
{
    /// <summary>The operations of the seeds: a chunk (0), a branch (1), a read (2), a discard (3), the close (4), the failure (5).</summary>
    private static IEnumerable<byte[]> GetSharedResponseBodySeeds() =>
    [
        [],
        [1, 1, 2, 10, 0, 8, 16, 4],
        [0, 1, 2, 0, 1, 10, 3, 0, 4],
        [1, 1, 2, 3, 11, 4, 0],
        [1, 1, 1, 0, 2, 0, 10, 5, 18, 4],
        [1, 3, 1, 10, 4, 0, 5],
    ];

    /// <summary>
    /// Applies the operations of the input to a body shared by several readers, while its chunks arrive: each branch gives all
    /// the chunks and the failure of the source, a discarded branch gives the first ones, and the source is disposed once no
    /// branch needs it.
    /// </summary>
    [FuzzTarget("webplatform-shared-response-body")]
    [FuzzSeedSource(nameof(GetSharedResponseBodySeeds))]
    public static void SharedResponseBodies(ReadOnlySpan<byte> data)
    {
        const int MaxBranches = 8;
        var chunks = Channel.CreateUnbounded<int>();
        var expected = new List<byte>();
        var isEnumerated = false;
        var isDisposed = false;
        var body = new SharedResponseBody(ReadChunksAsync());
        var branches = new List<(IDiscardableBody Body, List<byte> Content, bool IsDiscarded, Task<Exception?>? Read)>();
        var isClosed = false;
        var fails = false;
        foreach (var value in data[..Math.Min(data.Length, 256)])
        {
            var argument = value >> 3;
            var index = branches.Count == 0 ? -1 : argument % branches.Count;
            switch (value & 7)
            {
                case 0 when !fails:
                    for (var i = 0; i < argument; i++)
                    {
                        expected.Add((byte)expected.Count);
                    }

                    chunks.Writer.TryWrite(argument);
                    break;
                case 1 when !isClosed && branches.Count < MaxBranches:
                    branches.Add((body.CreateBranch(), [], IsDiscarded: false, Read: null));
                    break;
                case 2 when index >= 0 && branches[index] is { Read: null, IsDiscarded: false } branch:
                    branches[index] = branch with { Read = ReadAsync(branch.Body, branch.Content) };
                    break;
                case 3 when index >= 0:
                    branches[index].Body.Discard();
                    branches[index] = branches[index] with { IsDiscarded = true };
                    break;
                case 4:
                    body.Close();
                    isClosed = true;
                    break;
                case 5 when !fails:
                    chunks.Writer.TryComplete(new IOException());
                    fails = true;
                    break;
            }
        }

        chunks.Writer.TryComplete();
        body.Close();
        foreach (var branch in branches)
        {
            var read = branch.Read ?? (branch.IsDiscarded ? null : ReadAsync(branch.Body, branch.Content));
            if (read is null)
                continue;

            // The fuzzer reports a branch that does not end as a hang: a limit here would depend on the load of the thread pool
            var exception = read.GetAwaiter().GetResult();
            if (branch.IsDiscarded)
            {
                FuzzAssert.True(exception is null or IOException or OperationCanceledException, $"A discarded branch fails with {exception}");
                FuzzAssert.True(branch.Content.Count <= expected.Count && branch.Content.SequenceEqual(expected.Take(branch.Content.Count)), "A discarded branch does not give the first chunks");
            }
            else
            {
                FuzzAssert.True(fails ? exception is IOException : exception is null, $"A branch ends with {exception}, and the failure of the source is {fails}");
                FuzzAssert.True(branch.Content.SequenceEqual(expected), $"A branch gives {branch.Content.Count} bytes that are not the {expected.Count} bytes of the source");
            }
        }

        // As above, a source that is not disposed is a hang
        SpinWait.SpinUntil(() => !Volatile.Read(ref isEnumerated) || Volatile.Read(ref isDisposed));

        async IAsyncEnumerable<ReadOnlyMemory<byte>> ReadChunksAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Volatile.Write(ref isEnumerated, true);
            try
            {
                // The memory of a chunk is reused for the next one
                var buffer = new byte[32];
                var position = 0;
                await foreach (var length in chunks.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
                {
                    for (var i = 0; i < length; i++)
                    {
                        buffer[i] = (byte)position++;
                    }

                    yield return buffer.AsMemory(0, length);
                }
            }
            finally
            {
                Volatile.Write(ref isDisposed, true);
            }
        }

        static async Task<Exception?> ReadAsync(IDiscardableBody branch, List<byte> content)
        {
            try
            {
                await foreach (var chunk in branch.ConfigureAwait(false))
                {
                    content.AddRange(chunk.Span);
                }

                return null;
            }
#pragma warning disable CA1031 // The caller checks the exception
            catch (Exception ex)
#pragma warning restore CA1031
            {
                return ex;
            }
        }
    }
}
