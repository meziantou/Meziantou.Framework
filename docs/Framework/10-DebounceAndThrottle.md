---
title: Debounce and throttle
description: Run an action once after a burst of calls, or at most once per interval, with the arguments of the last call.
---

Events such as key presses, file system notifications or window resizes can arrive in bursts. Debounce and throttle wrap an `Action` so that a burst runs it once.

## Debounce

A debounced action runs once the calls stop: when the interval has elapsed since the last call.

<!-- ref:../../tests/Meziantou.Framework.Tests/DebounceExtensionsTests.cs;region=DebounceExtensions_Debounce;format=md-fenced-code-block;dedent=true -->
```csharp
var timeProvider = new FakeTimeProvider();
var searches = new List<string>();
var search = DebounceExtensions.Debounce<string>(text => searches.Add(text), TimeSpan.FromMilliseconds(300), timeProvider);

// The user types quickly: each call restarts the countdown
search("m");
timeProvider.Advance(TimeSpan.FromMilliseconds(100));
search("me");
timeProvider.Advance(TimeSpan.FromMilliseconds(100));
search("mez");
Assert.Empty(searches);

// 300 ms after the last call, the action runs once, with the last arguments
timeProvider.Advance(TimeSpan.FromMilliseconds(300));
Assert.Equal(["mez"], searches);
```
<!-- endref -->

Each call restarts the countdown, so the action does not run while the calls continue. Use it for a search box, to save a document after the user stops typing, or to react once to a burst of file changes.

## Throttle

A throttled action runs at most once per interval, even when the calls never stop:

<!-- ref:../../tests/Meziantou.Framework.Tests/ThrottleExtensionsTests.cs;region=ThrottleExtensions_Throttle;format=md-fenced-code-block;dedent=true -->
```csharp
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
```
<!-- endref -->

The first call schedules the action after the interval. The calls made before it runs only update the arguments. Once it has run, the next call schedules it again. A call made while the action is running schedules it too, one interval after it ends, so the action always sees the last value and never overlaps with itself. Use it to refresh a progress display or to report changes regularly.

## Common behavior

- [Debounce](cref:Meziantou.Framework.DebounceExtensions.Debounce) and [Throttle](cref:Meziantou.Framework.ThrottleExtensions.Throttle) are extension methods on `Action` and `Action<T0, ...>` with up to 9 parameters for [Debounce](cref:Meziantou.Framework.DebounceExtensions.Debounce) and 10 for [Throttle](cref:Meziantou.Framework.ThrottleExtensions.Throttle). The action receives the arguments of the last call.
- Once the action has run, the delegate no longer references the arguments, so they can be garbage collected while the delegate is still in use.
- The action runs in the execution context of the last call: it sees the `AsyncLocal<T>` values of this call, such as the current culture or `Activity.Current`. The delegate no longer references this context once the action has run.
- The interval must be one that a timer accepts: from zero to 4,294,967,294 milliseconds (about 49 days), or `Timeout.InfiniteTimeSpan` to never run the action. Otherwise, [Debounce](cref:Meziantou.Framework.DebounceExtensions.Debounce) and [Throttle](cref:Meziantou.Framework.ThrottleExtensions.Throttle) throw an `ArgumentOutOfRangeException`.
- With `TimeProvider.System`, the action runs on a thread-pool thread, not on the thread that called the delegate. In a UI application, dispatch to the UI thread inside the action.
- The overloads that take a `TimeProvider` let tests control time, with `FakeTimeProvider` from the `Microsoft.Extensions.TimeProvider.Testing` package, as in the examples. The others use `TimeProvider.System`.
- An exception thrown by the action is unhandled, as in any timer callback: it terminates the process. To handle it, use the overload that takes an `onError` callback, which receives the exception. A throttled action keeps running after it throws.

<!-- ref:../../tests/Meziantou.Framework.Tests/ThrottleExtensionsTests.cs;region=ThrottleExtensions_OnError;format=md-fenced-code-block;dedent=true -->
```csharp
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
```
<!-- endref -->

- Keep a reference to the returned delegate and call it each time: calling [Debounce](cref:Meziantou.Framework.DebounceExtensions.Debounce) or [Throttle](cref:Meziantou.Framework.ThrottleExtensions.Throttle) again creates an independent delegate.
