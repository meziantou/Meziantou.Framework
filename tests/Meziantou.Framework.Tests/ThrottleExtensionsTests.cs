using System.Runtime.CompilerServices;
using Microsoft.Extensions.Time.Testing;

namespace Meziantou.Framework.Tests;

public class ThrottleExtensionsTests
{
    [Fact]
    public void Throttle_CallActionsWithArgumentsOfTheLastCall()
    {
        var timeProvider = new FakeTimeProvider();
        using var resetEvent = new ManualResetEventSlim(initialState: false);
        int lastArg = default;
        var count = 0;
        var throttle = ThrottleExtensions.Throttle<int>(i =>
        {
            lastArg = i;
            count++;
            resetEvent.Set();
        }, TimeSpan.FromMilliseconds(200), timeProvider);

        throttle(1);
        timeProvider.Advance(TimeSpan.FromMilliseconds(100));
        throttle(2);
        timeProvider.Advance(TimeSpan.FromMilliseconds(100));

        resetEvent.Wait();
        Assert.Equal(1, count);
        Assert.Equal(2, lastArg);
    }

    [Fact]
    public void Throttle_UsesAConsistentSetOfArguments()
    {
        var timeProvider = new FakeTimeProvider();
        using var invoked = new ManualResetEventSlim(initialState: false);
        var observed = new List<(int First, int Second)>();
        var throttled = ((Action<int, int>)((first, second) =>
        {
            observed.Add((first, second));
            invoked.Set();
        })).Throttle(TimeSpan.FromSeconds(1), timeProvider);

        // Every call passes a matching pair, so the invocation must observe a matching pair
        for (var i = 0; i < 100; i++)
        {
            throttled(i, i);
        }

        timeProvider.Advance(TimeSpan.FromSeconds(2));

        // Advancing the time only queues the invocation to the thread pool. Every test of the process runs
        // in parallel, and the sibling process running the other target framework competes for the same CPU,
        // so the work item can sit in the queue for a long time: waiting for it with a short spin turned a
        // slow agent into a failure. The budget below is not an assertion about the scheduling latency, it
        // only exists so an invocation that never happens fails the test instead of hanging the run.
        Assert.True(invoked.Wait(TimeSpan.FromSeconds(60)), "The throttled action was not invoked");

        // Setting the event happens after the list is updated, so waiting for it publishes the writes
        Assert.Single(observed);
        Assert.Equal(observed[0].First, observed[0].Second);
    }

    [Fact]
    public void Throttle_KeepsWorkingAfterTheActionThrows()
    {
        var timeProvider = new FakeTimeProvider();
        var callCount = 0;
        var errors = new List<Exception>();
        var throttled = ((Action)(() =>
        {
            callCount++;
            throw new InvalidOperationException("boom");
        })).Throttle(TimeSpan.FromSeconds(1), timeProvider, errors.Add);

        // FakeTimeProvider invokes the timer callback synchronously from Advance
        throttled();
        timeProvider.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(1, callCount);

        throttled();
        timeProvider.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(2, callCount);

        Assert.HasCount(2, errors);
        Assert.All(errors, error => Assert.Equal("boom", error.Message));
    }

    [Fact]
    public void Throttle_WithoutErrorHandler_ExceptionIsUnhandled()
    {
        var timeProvider = new FakeTimeProvider();
        var throttled = ((Action)(() => throw new InvalidOperationException("boom"))).Throttle(TimeSpan.FromSeconds(1), timeProvider);

        throttled();

        // The exception propagates to the timer callback: with FakeTimeProvider, to Advance
        Assert.Equal("boom", Assert.Throws<InvalidOperationException>(() => timeProvider.Advance(TimeSpan.FromSeconds(1))).Message);
    }

    [Fact]
    public void Throttle_ReusesASingleTimer()
    {
        var fakeTimeProvider = new FakeTimeProvider();
        var timeProvider = new CountingTimeProvider(fakeTimeProvider);
        var callCount = 0;
        var throttled = ((Action)(() => callCount++)).Throttle(TimeSpan.FromSeconds(1), timeProvider);

        for (var i = 0; i < 100; i++)
        {
            throttled();
            throttled();
            fakeTimeProvider.Advance(TimeSpan.FromSeconds(1));
        }

        Assert.Equal(100, callCount);
        Assert.Equal(1, timeProvider.TimersCreated);
    }

    [Fact]
    public void Throttle_DoesNotKeepTheArgumentsAliveAfterTheInvocation()
    {
        var timeProvider = new FakeTimeProvider();
        var callCount = 0;
        WeakReference? argumentOfACallDuringTheInvocation = null;
        Action<object>? throttled = null;
        throttled = ((Action<object>)(_ =>
        {
            callCount++;
            argumentOfACallDuringTheInvocation ??= CallWithNewObject(throttled!);
        })).Throttle(TimeSpan.FromSeconds(1), timeProvider);

        var argument = CallWithNewObject(throttled);
        timeProvider.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(1, callCount);
        Assert.NotNull(argumentOfACallDuringTheInvocation);

        // The action runs again for the call made during the first invocation
        timeProvider.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(2, callCount);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.False(argument.IsAlive);
        Assert.False(argumentOfACallDuringTheInvocation.IsAlive);
        GC.KeepAlive(throttled);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CallWithNewObject(Action<object> action)
    {
        var value = new object();
        action(value);
        return new WeakReference(value);
    }

    private sealed class CountingTimeProvider(TimeProvider inner) : TimeProvider
    {
        private int _timersCreated;

        public int TimersCreated => Volatile.Read(ref _timersCreated);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Interlocked.Increment(ref _timersCreated);
            return inner.CreateTimer(callback, state, dueTime, period);
        }

        public override DateTimeOffset GetUtcNow() => inner.GetUtcNow();
        public override long GetTimestamp() => inner.GetTimestamp();
        public override TimeZoneInfo LocalTimeZone => inner.LocalTimeZone;
        public override long TimestampFrequency => inner.TimestampFrequency;
    }

    [Fact]
    public void Documentation_Throttle_OnError()
    {
        #region ThrottleExtensions_OnError
        var timeProvider = new FakeTimeProvider();
        var errors = new List<Exception>();
        var refresh = ThrottleExtensions.Throttle(
            () => throw new InvalidOperationException("The server is unavailable"),
            TimeSpan.FromSeconds(1),
            timeProvider,
            onError: errors.Add); // For instance, log the exception

        refresh();
        timeProvider.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal("The server is unavailable", Assert.Single(errors).Message);
        #endregion
    }

    [Fact]
    public async Task Documentation_Throttle()
    {
        #region ThrottleExtensions_Throttle
        var timeProvider = new FakeTimeProvider();
        var saved = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var save = ThrottleExtensions.Throttle<int>(version => saved.TrySetResult(version), TimeSpan.FromSeconds(1), timeProvider);

        // The first call schedules the action; the next calls only update the arguments
        save(1);
        save(2);
        save(3);

        // The action runs once the interval has elapsed, with the last arguments
        timeProvider.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(3, await saved.Task);
        #endregion
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Throttle_CallMadeByTheAction_RunsTheActionAgain(bool throws)
    {
        var timeProvider = new FakeTimeProvider();
        var observed = new List<int>();
        var errors = new List<Exception>();
        Action<int>? throttled = null;
        throttled = ((Action<int>)(value =>
        {
            observed.Add(value);
            if (value is 1)
            {
                throttled!(2);
                throttled(3);
                if (throws)
                    throw new InvalidOperationException("boom");
            }
        })).Throttle(TimeSpan.FromSeconds(1), timeProvider, errors.Add);

        throttled(1);
        timeProvider.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal([1], observed);

        timeProvider.Advance(TimeSpan.FromMilliseconds(999));
        Assert.Equal([1], observed);

        timeProvider.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal([1, 3], observed);

        timeProvider.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal([1, 3], observed);
        Assert.HasCount(throws ? 1 : 0, errors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Throttle_CallMadeByAnotherThreadDuringTheAction_RunsTheActionAgain(bool throws)
    {
        var timeProvider = new FakeTimeProvider();
        var observed = new List<int>();
        Action<int>? throttled = null;
        throttled = ((Action<int>)(value =>
        {
            observed.Add(value);
            if (value is 1)
            {
                var thread = new Thread(() => throttled!(2));
                thread.Start();
                thread.Join();
                if (throws)
                    throw new InvalidOperationException("boom");
            }
        })).Throttle(TimeSpan.FromSeconds(1), timeProvider, _ => { });

        throttled(1);
        timeProvider.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal([1], observed);

        timeProvider.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal([1, 2], observed);
    }

    [Fact]
    public void Throttle_InvalidInterval_Throws()
    {
        Action action = () => { };
        foreach (var interval in new[] { TimeSpan.FromMilliseconds(-2), TimeSpan.FromSeconds(-5), TimeSpan.FromDays(60), TimeSpan.MinValue, TimeSpan.MaxValue })
        {
            Assert.Throws<ArgumentOutOfRangeException>("interval", () => action.Throttle(interval));
            Assert.Throws<ArgumentOutOfRangeException>("interval", () => ((Action<int, int>)((_, _) => { })).Throttle(interval, new FakeTimeProvider()));
        }

        // The limits of the timers
        action.Throttle(Timeout.InfiniteTimeSpan)();
        action.Throttle(TimeSpan.FromMilliseconds(uint.MaxValue - 1))();
    }

    [Fact]
    public void Throttle_RunsInTheExecutionContextOfTheLastCall()
    {
        var timeProvider = new FakeTimeProvider();
        var context = new AsyncLocal<string?>();
        var observed = new List<string?>();
        var throttled = ((Action)(() => observed.Add(context.Value))).Throttle(TimeSpan.FromSeconds(1), timeProvider);

        foreach (var value in new[] { "first", "second" })
        {
            context.Value = value + " (ignored)";
            throttled();
            context.Value = value;
            throttled();
            context.Value = null;
            timeProvider.Advance(TimeSpan.FromSeconds(1));
        }

        Assert.Equal(["first", "second"], observed);
        Assert.Null(context.Value);
    }

    [Fact]
    public void Throttle_DoesNotKeepTheExecutionContextAliveAfterTheInvocation()
    {
        var timeProvider = new FakeTimeProvider();
        var callCount = 0;
        var throttled = ((Action)(() => callCount++)).Throttle(TimeSpan.FromSeconds(1), timeProvider);

        var value = CallWithAsyncLocal(throttled);
        timeProvider.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(1, callCount);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.False(value.IsAlive);
        GC.KeepAlive(throttled);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CallWithAsyncLocal(Action action)
    {
        var result = new WeakReference(target: null);

        // A thread, so the value is not in the execution context of the test
        var thread = new Thread(() =>
        {
            var value = new object();
            new AsyncLocal<object>().Value = value;
            result.Target = value;
            action();
        });
        thread.Start();
        thread.Join();
        return result;
    }
}
