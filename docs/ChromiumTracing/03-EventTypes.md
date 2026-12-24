---
title: Event types
description: Durations, complete events, instants, counters, asynchronous operations, flows, objects and metadata, and the phase of each one.
---

Each event type is a class that derives from [ChromiumTracingEvent](cref:Meziantou.Framework.ChromiumTracing.ChromiumTracingEvent). Its [Type](cref:Meziantou.Framework.ChromiumTracing.ChromiumTracingEvent.Type) property returns the phase of the event in the format, the `ph` field of the JSON, which tells the viewer how to show it.

| Class | Phase | Shows |
| --- | --- | --- |
| [ChromiumTracingDurationBeginEvent](cref:Meziantou.Framework.ChromiumTracing.ChromiumTracingDurationBeginEvent), [ChromiumTracingDurationEndEvent](cref:Meziantou.Framework.ChromiumTracing.ChromiumTracingDurationEndEvent) | `B`, `E` | The start and the end of an operation, as a box |
| [ChromiumTracingCompleteEvent](cref:Meziantou.Framework.ChromiumTracing.ChromiumTracingCompleteEvent) | `X` | An operation with a start and a duration, as a box |
| [ChromiumTracingInstantEvent](cref:Meziantou.Framework.ChromiumTracing.ChromiumTracingInstantEvent) | `i` | A point in time |
| [ChromiumTracingCounterEvent](cref:Meziantou.Framework.ChromiumTracing.ChromiumTracingCounterEvent) | `C` | Values over time, as a chart |
| [ChromiumTracingAsyncBeginEvent](cref:Meziantou.Framework.ChromiumTracing.ChromiumTracingAsyncBeginEvent), [ChromiumTracingAsyncInstantEvent](cref:Meziantou.Framework.ChromiumTracing.ChromiumTracingAsyncInstantEvent), [ChromiumTracingAsyncEndEvent](cref:Meziantou.Framework.ChromiumTracing.ChromiumTracingAsyncEndEvent) | `b`, `n`, `e` | An asynchronous operation, which can overlap others |
| [ChromiumTracingFlowBeginEvent](cref:Meziantou.Framework.ChromiumTracing.ChromiumTracingFlowBeginEvent), [ChromiumTracingFlowStepEvent](cref:Meziantou.Framework.ChromiumTracing.ChromiumTracingFlowStepEvent), [ChromiumTracingFlowEndEvent](cref:Meziantou.Framework.ChromiumTracing.ChromiumTracingFlowEndEvent) | `s`, `t`, `f` | An arrow between events |
| [ChromiumTracingObjectCreatedEvent](cref:Meziantou.Framework.ChromiumTracing.ChromiumTracingObjectCreatedEvent), [ChromiumTracingObjectSnapshotEvent](cref:Meziantou.Framework.ChromiumTracing.ChromiumTracingObjectSnapshotEvent), [ChromiumTracingObjectDestroyedEvent](cref:Meziantou.Framework.ChromiumTracing.ChromiumTracingObjectDestroyedEvent) | `N`, `O`, `D` | The lifetime and the state of an object |
| [ChromiumTracingMetadataEvent](cref:Meziantou.Framework.ChromiumTracing.ChromiumTracingMetadataEvent) | `M` | The names and the order of the processes and threads |
| [ChromiumTracingMemoryDumpGlobalEvent](cref:Meziantou.Framework.ChromiumTracing.ChromiumTracingMemoryDumpGlobalEvent), [ChromiumTracingMemoryDumpProcessEvent](cref:Meziantou.Framework.ChromiumTracing.ChromiumTracingMemoryDumpProcessEvent) | `V`, `v` | A memory dump, of the system or of a process; the `Id` identifies the dump |
| [ChromiumTracingMarkEvent](cref:Meziantou.Framework.ChromiumTracing.ChromiumTracingMarkEvent) | `R` | A mark |
| [ChromiumTracingClockSyncEvent](cref:Meziantou.Framework.ChromiumTracing.ChromiumTracingClockSyncEvent) | `c` | A clock synchronization point; its name is always `clock_sync` |
| [ChromiumTracingContextBeginEvent](cref:Meziantou.Framework.ChromiumTracing.ChromiumTracingContextBeginEvent), [ChromiumTracingContextEndEvent](cref:Meziantou.Framework.ChromiumTracing.ChromiumTracingContextEndEvent) | `(`, `)` | The start and the end of a context; the `Id` identifies the context |
| [ChromiumTracingLinkIdEvent](cref:Meziantou.Framework.ChromiumTracing.ChromiumTracingLinkIdEvent) | `=` | A link between two ids |

The specification of the format describes each phase in detail. The examples below show the most common ones.

## Durations

A complete event describes an operation in one event, once it is done: see [Getting started](02-GettingStarted.md#measure-an-operation). Begin and end events describe it in two events, so the start can be written before the operation ends:

<!-- ref:../../tests/Meziantou.Framework.ChromiumTracing.Tests/WriterTests.cs;region=ChromiumTracing_NestedDurationEvents;format=md-fenced-code-block;dedent=true -->
```csharp
using var stream = new MemoryStream();
await using (var writer = new ChromiumTracingWriter(stream))
{
    var start = DateTimeOffset.UtcNow;

    // The events of a thread must be ordered: an End event closes the last Begin event of the thread
    await writer.WriteEventAsync(new ChromiumTracingDurationBeginEvent { Name = "Build", Timestamp = start, ProcessId = 1, ThreadId = 1 });
    await writer.WriteEventAsync(new ChromiumTracingDurationBeginEvent { Name = "Restore", Timestamp = start.AddMilliseconds(10), ProcessId = 1, ThreadId = 1 });
    await writer.WriteEventAsync(new ChromiumTracingDurationEndEvent { Timestamp = start.AddMilliseconds(40), ProcessId = 1, ThreadId = 1 });
    await writer.WriteEventAsync(new ChromiumTracingDurationEndEvent { Timestamp = start.AddMilliseconds(100), ProcessId = 1, ThreadId = 1 });
}

using var trace = JsonDocument.Parse(stream.ToArray());
Assert.Equal(["B", "B", "E", "E"], trace.RootElement.EnumerateArray().Select(item => item.GetProperty("ph").GetString()).ToArray());
```
<!-- endref -->

The durations of a thread nest: the viewer draws `Restore` under `Build`. An end event closes the last open begin event of its process and thread, so the example does not give it a name. Complete events nest the same way when one lies within another.

A complete event has a [Duration](cref:Meziantou.Framework.ChromiumTracing.ChromiumTracingCompleteEvent.Duration), and optionally a [ThreadDuration](cref:Meziantou.Framework.ChromiumTracing.ChromiumTracingCompleteEvent.ThreadDuration) (the time the thread actually ran) and an [EndStackTrace](cref:Meziantou.Framework.ChromiumTracing.ChromiumTracingCompleteEvent.EndStackTrace).

## Instants and counters

<!-- ref:../../tests/Meziantou.Framework.ChromiumTracing.Tests/WriterTests.cs;region=ChromiumTracing_InstantAndCounterEvents;format=md-fenced-code-block;dedent=true -->
```csharp
using var stream = new MemoryStream();
await using (var writer = new ChromiumTracingWriter(stream))
{
    var start = DateTimeOffset.UtcNow;

    await writer.WriteEventAsync(new ChromiumTracingInstantEvent
    {
        Name = "Cache cleared",
        Timestamp = start,
        Scope = ChromiumTracingInstantEventScope.Global, // a line across the whole timeline
        ProcessId = 1,
        ThreadId = 1,
    });

    // Each argument of a counter event is a series of the same chart
    await writer.WriteEventAsync(new ChromiumTracingCounterEvent
    {
        Name = "Cache",
        Timestamp = start,
        ProcessId = 1,
        Arguments = new Dictionary<string, object?>(StringComparer.Ordinal) { ["hits"] = 0, ["misses"] = 0 },
    });
    await writer.WriteEventAsync(new ChromiumTracingCounterEvent
    {
        Name = "Cache",
        Timestamp = start.AddSeconds(1),
        ProcessId = 1,
        Arguments = new Dictionary<string, object?>(StringComparer.Ordinal) { ["hits"] = 120, ["misses"] = 8 },
    });
}

using var trace = JsonDocument.Parse(stream.ToArray());
Assert.Equal(["i", "C", "C"], trace.RootElement.EnumerateArray().Select(item => item.GetProperty("ph").GetString()).ToArray());
```
<!-- endref -->

- The [Scope](cref:Meziantou.Framework.ChromiumTracing.ChromiumTracingInstantEvent.Scope) of an instant event is [Thread](cref:Meziantou.Framework.ChromiumTracing.ChromiumTracingInstantEventScope.Thread), [Process](cref:Meziantou.Framework.ChromiumTracing.ChromiumTracingInstantEventScope.Process) or [Global](cref:Meziantou.Framework.ChromiumTracing.ChromiumTracingInstantEventScope.Global): the mark is drawn on the row of the thread, of the process, or across the whole timeline.
- A counter event gives the values of a counter at its timestamp. Each argument is a series of the chart; the values are numbers. The `Id` property of a counter event, when set, makes the counter distinct from the counters with the same name.

## Asynchronous operations

Operations that overlap on the same thread, such as concurrent downloads, cannot be nested durations. Asynchronous events describe them with an `Id`: the events with the same category and id belong to the same operation.

<!-- ref:../../tests/Meziantou.Framework.ChromiumTracing.Tests/WriterTests.cs;region=ChromiumTracing_OverlappingAsyncEvents;format=md-fenced-code-block;dedent=true -->
```csharp
using var stream = new MemoryStream();
await using (var writer = new ChromiumTracingWriter(stream))
{
    var start = DateTimeOffset.UtcNow;

    // Two downloads run at the same time: the Id tells them apart
    await writer.WriteEventAsync(new ChromiumTracingAsyncBeginEvent { Name = "Download", Category = "http", Id = 1, Timestamp = start, ProcessId = 1 });
    await writer.WriteEventAsync(new ChromiumTracingAsyncBeginEvent { Name = "Download", Category = "http", Id = 2, Timestamp = start.AddMilliseconds(5), ProcessId = 1 });
    await writer.WriteEventAsync(new ChromiumTracingAsyncInstantEvent { Name = "Headers received", Category = "http", Id = 1, Timestamp = start.AddMilliseconds(20), ProcessId = 1 });
    await writer.WriteEventAsync(new ChromiumTracingAsyncEndEvent { Name = "Download", Category = "http", Id = 2, Timestamp = start.AddMilliseconds(50), ProcessId = 1 });
    await writer.WriteEventAsync(new ChromiumTracingAsyncEndEvent { Name = "Download", Category = "http", Id = 1, Timestamp = start.AddMilliseconds(80), ProcessId = 1 });
}

using var trace = JsonDocument.Parse(stream.ToArray());
Assert.Equal(["b", "b", "n", "e", "e"], trace.RootElement.EnumerateArray().Select(item => item.GetProperty("ph").GetString()).ToArray());
```
<!-- endref -->

[ChromiumTracingAsyncInstantEvent](cref:Meziantou.Framework.ChromiumTracing.ChromiumTracingAsyncInstantEvent) marks a point in time within the operation.

## Flows

Flow events draw arrows from one event to another, for instance from the code that queues a work item to the thread that runs it. [ChromiumTracingFlowBeginEvent](cref:Meziantou.Framework.ChromiumTracing.ChromiumTracingFlowBeginEvent) starts the flow, [ChromiumTracingFlowStepEvent](cref:Meziantou.Framework.ChromiumTracing.ChromiumTracingFlowStepEvent) adds a step, and [ChromiumTracingFlowEndEvent](cref:Meziantou.Framework.ChromiumTracing.ChromiumTracingFlowEndEvent) ends it. The begin and step events are attached to the duration that encloses them on their thread. The [BindingPoint](cref:Meziantou.Framework.ChromiumTracing.BindingPoint) of the end event chooses the duration the arrow points to: [NextSlice](cref:Meziantou.Framework.ChromiumTracing.BindingPoint.NextSlice), the default, is the next duration that starts on its thread, and [EnclosingSlice](cref:Meziantou.Framework.ChromiumTracing.BindingPoint.EnclosingSlice) the one that encloses it.

<!-- ref:../../tests/Meziantou.Framework.ChromiumTracing.Tests/WriterTests.cs;region=ChromiumTracing_FlowBetweenThreads;format=md-fenced-code-block;dedent=true -->
```csharp
using var stream = new MemoryStream();
await using (var writer = new ChromiumTracingWriter(stream))
{
    var start = DateTimeOffset.UtcNow;

    // Thread 1 queues a work item that thread 2 runs
    await writer.WriteEventAsync(new ChromiumTracingCompleteEvent { Name = "Queue", Timestamp = start, Duration = TimeSpan.FromMilliseconds(10), ProcessId = 1, ThreadId = 1 });
    await writer.WriteEventAsync(new ChromiumTracingCompleteEvent { Name = "Run", Timestamp = start.AddMilliseconds(20), Duration = TimeSpan.FromMilliseconds(30), ProcessId = 1, ThreadId = 2 });

    // An arrow from "Queue" to "Run": both events are within the duration they are attached to
    await writer.WriteEventAsync(new ChromiumTracingFlowBeginEvent { Id = 1, Name = "Work item", Category = "queue", Timestamp = start.AddMilliseconds(5), ProcessId = 1, ThreadId = 1 });
    await writer.WriteEventAsync(new ChromiumTracingFlowEndEvent { Id = 1, Name = "Work item", Category = "queue", Timestamp = start.AddMilliseconds(20), BindingPoint = BindingPoint.EnclosingSlice, ProcessId = 1, ThreadId = 2 });
}

using var trace = JsonDocument.Parse(stream.ToArray());
Assert.Equal(["X", "X", "s", "f"], trace.RootElement.EnumerateArray().Select(item => item.GetProperty("ph").GetString()).ToArray());
```
<!-- endref -->

The [Id](cref:Meziantou.Framework.ChromiumTracing.ChromiumTracingFlowEvent.Id) tells apart the flows that overlap: it is required, and the events of a flow have the same id, name and category. Set the category, as the trace viewer of Chromium expects one on the end event. A viewer draws no arrow when the begin event or the step is not within a duration of its thread.

## Objects

Object events show the lifetime of an object, identified by its [Id](cref:Meziantou.Framework.ChromiumTracing.ChromiumTracingObjectEvent.Id), and snapshots of its state:

<!-- ref:../../tests/Meziantou.Framework.ChromiumTracing.Tests/WriterTests.cs;region=ChromiumTracing_ObjectLifecycle;format=md-fenced-code-block;dedent=true -->
```csharp
using var stream = new MemoryStream();
await using (var writer = new ChromiumTracingWriter(stream))
{
    var start = DateTimeOffset.UtcNow;

    await writer.WriteEventAsync(new ChromiumTracingObjectCreatedEvent { Name = "Connection", Id = "connection-1", Timestamp = start, ProcessId = 1 });
    await writer.WriteEventAsync(new ChromiumTracingObjectSnapshotEvent
    {
        Name = "Connection",
        Id = "connection-1",
        Timestamp = start.AddMilliseconds(10),
        ProcessId = 1,
        Snapshot = new Dictionary<string, object?>(StringComparer.Ordinal) { ["state"] = "open" },
    });
    await writer.WriteEventAsync(new ChromiumTracingObjectDestroyedEvent { Name = "Connection", Id = "connection-1", Timestamp = start.AddMilliseconds(30), ProcessId = 1 });
}

using var trace = JsonDocument.Parse(stream.ToArray());
Assert.Equal(["N", "O", "D"], trace.RootElement.EnumerateArray().Select(item => item.GetProperty("ph").GetString()).ToArray());
```
<!-- endref -->

The [Snapshot](cref:Meziantou.Framework.ChromiumTracing.ChromiumTracingObjectSnapshotEvent.Snapshot) is the state of the object: a dictionary, or a [type of your own](04-EventProperties.md#arguments-of-your-own-types). It is written as the argument `snapshot`. The trace viewer of Chromium only reads this argument, so it ignores a snapshot event that has other arguments only.

## Names of the processes and threads

By default, the viewer shows the numbers of the processes and threads. Metadata events give them names and choose their order:

<!-- ref:../../tests/Meziantou.Framework.ChromiumTracing.Tests/WriterTests.cs;region=ChromiumTracing_NameProcessesAndThreads;format=md-fenced-code-block;dedent=true -->
```csharp
using var stream = new MemoryStream();
await using (var writer = new ChromiumTracingWriter(stream))
{
    await writer.WriteEventAsync(ChromiumTracingMetadataEvent.ProcessName(pid: 1, "Build server"));
    await writer.WriteEventAsync(ChromiumTracingMetadataEvent.ProcessSortIndex(pid: 1, index: 0));
    await writer.WriteEventAsync(ChromiumTracingMetadataEvent.ThreadName(pid: 1, tid: 1, "Main thread"));
    await writer.WriteEventAsync(ChromiumTracingMetadataEvent.ThreadName(pid: 1, tid: 2, "Worker"));
}

using var trace = JsonDocument.Parse(stream.ToArray());
Assert.Equal(
    ["process_name", "process_sort_index", "thread_name", "thread_name"],
    trace.RootElement.EnumerateArray().Select(item => item.GetProperty("name").GetString()).ToArray());
```
<!-- endref -->

| Method | Sets |
| --- | --- |
| `ProcessName(pid, name)` | The name of a process |
| `ProcessLabels(pid, labels)` | The labels of a process |
| `ProcessSortIndex(pid, index)` | The position of a process; lower indexes come first |
| `ThreadName(pid, tid, name)` | The name of a thread |
| `ThreadSortIndex(pid, tid, index)` | The position of a thread within its process |
