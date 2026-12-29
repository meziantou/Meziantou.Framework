using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Http.Caching.Fuzz;

public static partial class HttpCachingFuzzTargets
{
    private const int MaxTrackerSteps = 200;
    private const int MaxTrackerInvalidations = 8;

    private static readonly string[] TrackerKeys = ["GET https://example.com/a", "HEAD https://example.com/a", "GET https://example.com/b", "GET https://example.com/a no-vary-search"];

    /// <summary>
    /// Each byte is a step: its 3 low bits select the action, the next 2 bits select a key, and the 3 high bits select one
    /// of the operations in progress. The steps start and end operations, invalidate keys, write a key at once, start a write
    /// that does not complete, and complete the oldest of these writes. A write runs exactly when its key was not invalidated
    /// since its operation started, an invalidation completes exactly when the writes of its keys that had already started
    /// are complete, and the tracker forgets the invalidations once no operation is in progress. When it has too many of them,
    /// the tracker forgets them too, and the operations in progress do not write any more.
    /// </summary>
    [FuzzTarget("http-caching-invalidation-tracker")]
    [FuzzSeedSource(nameof(GetInvalidationTrackerSeeds))]
    internal static void InvalidationTracker(ReadOnlySpan<byte> data)
    {
        var tracker = new CacheInvalidationTracker(MaxTrackerInvalidations);
        var operations = new List<TrackedOperation>();
        var pendingWrites = new List<PendingWrite>();
        var invalidations = new List<(Task Task, List<PendingWrite> Writes)>();
        var expectedInvalidations = new Queue<int>();
        var invalidationIndex = 0;
        var steps = Math.Min(data.Length, MaxTrackerSteps);
        for (var step = 0; step < steps; step++)
        {
            var key = TrackerKeys[(data[step] >> 3) & 3];
            var operation = operations.Count is 0 ? null : operations[(data[step] >> 5) % operations.Count];
            switch (data[step] & 7)
            {
                case 0:
                    operations.Add(new TrackedOperation(tracker.BeginOperation(), invalidationIndex));
                    break;

                case 1 when operation is not null && !pendingWrites.Exists(write => write.Operation == operation):
                    operation.Operation.Dispose();
                    operations.Remove(operation);
                    break;

                case 2 or 3:
                    string[] keys = (data[step] & 7) is 2 ? [key] : [key, TrackerKeys[data[step] >> 6]];
                    invalidations.Add((tracker.InvalidateAsync(keys, CancellationToken.None).AsTask(), pendingWrites.FindAll(write => keys.Contains(write.Key, StringComparer.Ordinal))));
                    foreach (var trackedOperation in operations)
                    {
                        trackedOperation.InvalidatedKeys.UnionWith(keys);
                    }

                    if (operations.Count > 0)
                    {
                        invalidationIndex++;
                        foreach (var _ in keys)
                        {
                            expectedInvalidations.Enqueue(invalidationIndex);
                        }

                        if (expectedInvalidations.Count > MaxTrackerInvalidations)
                        {
                            expectedInvalidations.Clear();
                            foreach (var trackedOperation in operations)
                            {
                                trackedOperation.InvalidatedKeys.UnionWith(TrackerKeys);
                            }
                        }
                    }

                    break;

                case 4 or 5 when operation is not null:
                    var isPending = (data[step] & 7) is 5;
                    var completion = new TaskCompletionSource();
                    var hasRun = false;
                    var write = operation.Operation.WriteAsync(key, () =>
                    {
                        hasRun = true;
                        return isPending ? new ValueTask(completion.Task) : ValueTask.CompletedTask;
                    }).AsTask();

                    var isInvalidated = operation.InvalidatedKeys.Contains(key);
                    FuzzAssert.Equal(!isInvalidated, hasRun, $"Step {step}: the key was {(isInvalidated ? "" : "not ")}invalidated since the operation started");
                    FuzzAssert.Equal(!hasRun || !isPending, write.IsCompletedSuccessfully, $"Step {step}: the completion of the write");
                    if (!write.IsCompleted)
                    {
                        pendingWrites.Add(new PendingWrite(operation, key, completion, write));
                    }

                    break;

                case 6 or 7 when pendingWrites.Count > 0:
                    CompleteWrite(pendingWrites[0]);
                    pendingWrites.RemoveAt(0);
                    break;
            }

            CheckInvalidations(step);
            while (expectedInvalidations.TryPeek(out var expectedInvalidation) && operations.TrueForAll(tracked => tracked.StartIndex >= expectedInvalidation))
            {
                expectedInvalidations.Dequeue();
            }

            FuzzAssert.Equal(expectedInvalidations.Count, tracker.InvalidationCount, $"Step {step}: the tracker remembers the invalidations more recent than the oldest operation in progress");
        }

        foreach (var pendingWrite in pendingWrites)
        {
            CompleteWrite(pendingWrite);
        }

        pendingWrites.Clear();
        CheckInvalidations(steps);
        foreach (var operation in operations)
        {
            operation.Operation.Dispose();
        }

        FuzzAssert.Equal(0, tracker.InvalidationCount, "The tracker remembers invalidations, but every operation is complete");

        void CheckInvalidations(int step)
        {
            invalidations.RemoveAll(invalidation =>
            {
                if (invalidation.Writes.Exists(pendingWrites.Contains))
                {
                    FuzzAssert.False(invalidation.Task.IsCompleted, $"Step {step}: an invalidation completed before the writes of its keys");
                    return false;
                }

                FuzzAssert.True(invalidation.Task.Wait(TimeSpan.FromSeconds(30)), $"Step {step}: an invalidation does not complete, but the writes of its keys are complete");
                return true;
            });
        }

        static void CompleteWrite(PendingWrite pendingWrite)
        {
            pendingWrite.Completion.SetResult();
            FuzzAssert.True(pendingWrite.Task.Wait(TimeSpan.FromSeconds(30)), "A write does not complete");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetInvalidationTrackerSeeds()
    {
        const byte Begin = 0, End = 1, Invalidate = 2, InvalidateTwo = 3, Write = 4, PendingWrite = 5, Complete = 6;
        const byte Key1 = 1 << 3, Key2 = 2 << 3, Operation1 = 1 << 5, Operation2 = 2 << 5;

        yield return ("write", [Begin, Write, End]);
        yield return ("write-after-invalidation", [Begin, Invalidate, Write, Write | Key1, End]);
        yield return ("operation-after-invalidation", [Begin, Invalidate, Begin, Write, Write | Operation1, End, Write, End]);
        yield return ("invalidation-without-operation", [Invalidate, Begin, Write, End]);
        yield return ("invalidation-waits-for-write", [Begin, PendingWrite, Invalidate, Invalidate | Key1, Complete, Write, End]);
        yield return ("invalidation-does-not-wait-for-later-write", [Begin, PendingWrite, Invalidate, Begin, PendingWrite | Operation1, Complete, Complete, End, End]);
        yield return ("two-invalidations-wait", [Begin, PendingWrite, Invalidate, Invalidate, Complete, End]);
        yield return ("several-keys", [Begin, PendingWrite | Key2, InvalidateTwo | Key2 | Operation2, Write, Write | Key1, Complete, End]);
        yield return ("invalidated-twice", [Begin, Invalidate, Begin, Invalidate, End, Write, Begin, Write | Operation1, End, End]);
        yield return ("too-many-invalidations", [Begin, .. Enumerable.Repeat(Invalidate, MaxTrackerInvalidations + 1), Begin, Write | Key1, Write | Key1 | Operation1, Invalidate | Key1, Write | Operation1, Write | Key1 | Operation1, End, End]);
        yield return ("long-operation", [Begin, Begin, Begin, Invalidate, End | Operation1, Invalidate | Key1, End | Operation1, Write, Write | Key1, Write | Key2, End]);
    }

    private sealed class TrackedOperation(CacheInvalidationTracker.Operation operation, int startIndex)
    {
        public CacheInvalidationTracker.Operation Operation => operation;

        /// <summary>The number of invalidations before the operation started.</summary>
        public int StartIndex => startIndex;

        public HashSet<string> InvalidatedKeys { get; } = new(StringComparer.Ordinal);
    }

    private sealed record PendingWrite(TrackedOperation Operation, string Key, TaskCompletionSource Completion, Task Task);
}
