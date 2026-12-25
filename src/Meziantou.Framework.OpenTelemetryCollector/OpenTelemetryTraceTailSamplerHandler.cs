using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Proto.Common.V1;
using OpenTelemetry.Proto.Collector.Trace.V1;
using OpenTelemetry.Proto.Resource.V1;
using OpenTelemetry.Proto.Trace.V1;

namespace Meziantou.Framework.OpenTelemetryCollector;

internal sealed class OpenTelemetryTraceTailSamplerHandler(TimeProvider timeProvider, ILogger<OpenTelemetryTraceTailSamplerHandler> logger)
{
    // Upper bound on the number of remembered decisions. They expire after OpenTelemetryTailSampler.MaxTraceDuration, but a
    // decision is recorded for each trace, so a high traffic would otherwise grow the map without any ceiling.
    internal const int MaxRememberedDecisionCount = 100_000;

    // The trace ids up to this length, in bytes, are formatted on the stack
    private const int MaxStackTraceIdLength = 32;

    private readonly TimeProvider _timeProvider = timeProvider;
    private readonly ILogger<OpenTelemetryTraceTailSamplerHandler> _logger = logger;
    private readonly System.Threading.Lock _gate = new();

    private readonly Dictionary<string, BufferedTraceState> _traces = new(StringComparer.Ordinal);

    // The traces of _traces, the next one to evaluate first. The clock can go backwards, so the deadlines are not in the
    // order the traces are received.
    private readonly SortedSet<BufferedTraceState> _tracesByDeadline = new(Comparer<BufferedTraceState>.Create(static (x, y) =>
    {
        var result = x.Deadline.CompareTo(y.Deadline);
        return result is not 0 ? result : x.Sequence.CompareTo(y.Sequence);
    }));

    // Traces that left the buffer, either because they were evaluated, or because they were dropped by a limit. The decision
    // must be remembered, otherwise the next batch of the same trace starts buffering again and the trace is emitted as a set
    // of fragments. The list is ordered by the last time a span was seen, the least recent one first.
    private readonly Dictionary<string, LinkedListNode<TraceDecision>> _decisions = new(StringComparer.Ordinal);
    private readonly LinkedList<TraceDecision> _decisionsByLastSpan = new();

    private long _nextSequence;
    private int _bufferedSpanCount;
    private long _bufferedSize;
    private bool _isStopped;

    /// <summary>Gets the number of buffered spans, and their size in bytes. The tests compare them with the limits.</summary>
    internal (int SpanCount, long Size) BufferUsage
    {
        get
        {
            lock (_gate)
            {
                return (_bufferedSpanCount, _bufferedSize);
            }
        }
    }

    public async ValueTask HandleAsync(
        OpenTelemetryHandlerContext context,
        ExportTraceServiceRequest request,
        OpenTelemetryTailSampler tailSampling,
        Func<OpenTelemetryHandlerContext, ExportTraceServiceRequest, CancellationToken, ValueTask> acceptedTraceHandler,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(tailSampling);
        ArgumentNullException.ThrowIfNull(acceptedTraceHandler);

        cancellationToken.ThrowIfCancellationRequested();

        var incomingByTrace = SplitByTraceId(request, tailSampling, out var spanCountWithoutTraceId);
        if (spanCountWithoutTraceId > 0)
        {
            context.PartialSuccess.Reject(spanCountWithoutTraceId, "Spans without a trace id were dropped");
        }

        if (incomingByTrace.Count is 0)
        {
            return;
        }

        var now = _timeProvider.GetUtcNow();
        var evaluations = new List<BufferedTraceEvaluation>();
        List<(string TraceId, List<BufferedSpanEntry> Entries)>? lateSpans = null;
        var rejectedSpanCount = 0;
        int evictedSpanCount;
        lock (_gate)
        {
            PurgeDecisions(tailSampling, now);

            foreach (var (traceId, incoming) in incomingByTrace)
            {
                if (TryGetDecision(tailSampling, traceId, now, out var decision))
                {
                    switch (decision.State)
                    {
                        case TraceDecisionState.Pending:
                            rejectedSpanCount += AddPendingEntries(tailSampling, decision, incoming.Entries);
                            break;
                        case TraceDecisionState.Kept:
                            lateSpans ??= [];
                            lateSpans.Add((traceId, incoming.Entries));
                            break;
                        case TraceDecisionState.Refused:
                            break;
                        case TraceDecisionState.DroppedByLimit:
                            rejectedSpanCount += incoming.Entries.Count;
                            break;
                    }

                    continue;
                }

                if (!_traces.TryGetValue(traceId, out var state))
                {
                    state = new BufferedTraceState(traceId, _nextSequence++, now, Add(now, tailSampling.MaxTraceDuration));
                }
                else if (state.Deadline <= now && state.Entries.Count + incoming.Entries.Count > tailSampling.MaxBufferedSpansPerTrace)
                {
                    // The trace should have been evaluated already, so the spans received in the meantime must not make it
                    // exceed its limit: they are the ones that are late
                    RemoveTrace(state);
                    var evaluation = CreateEvaluation(state, now);
                    evaluations.Add(evaluation);
                    rejectedSpanCount += AddPendingEntries(tailSampling, evaluation.Decision, incoming.Entries);
                    continue;
                }
                else
                {
                    // The deadline can change
                    _tracesByDeadline.Remove(state);
                }

                state.LastContext = context;
                AppendEntries(tailSampling, state, incoming, now);

                rejectedSpanCount += ApplyPerTraceCapacity(tailSampling, state);
                if (state.Entries.Count is 0)
                {
                    RemoveTrace(state);
                    RememberDecision(new TraceDecision(traceId, TraceDecisionState.DroppedByLimit), now);
                }
                else if (state.Deadline <= now)
                {
                    RemoveTrace(state);
                    evaluations.Add(CreateEvaluation(state, now));
                }
                else
                {
                    AddOrUpdateTrace(state);
                }
            }

            // The incoming spans are added first, so that a trace is evaluated with all the spans that were received
            CollectTraces(evaluations, now, all: _isStopped);
            (evictedSpanCount, var evictedIncomingSpanCount) = EnforceGlobalCapacity(tailSampling, incomingByTrace, now);
            rejectedSpanCount += evictedIncomingSpanCount;
        }

        if (rejectedSpanCount > 0)
        {
            context.PartialSuccess.Reject(rejectedSpanCount, "Spans were dropped because the tail sampling buffer is full");
        }

        if (evictedSpanCount > 0)
        {
            // Most of the evicted spans were sent by other requests. The partial_success field must only describe the
            // records of this request, so the other ones are only logged.
            _logger.LogWarning(
                "Evicted {SpanCount} buffered spans to stay below the maximum number of buffered spans ({MaxBufferedSpans}) and their maximum size in bytes ({MaxBufferedBytes})",
                evictedSpanCount,
                tailSampling.MaxBufferedSpans,
                tailSampling.MaxBufferedBytes);
        }

        await EvaluateAsync(evaluations, tailSampling, acceptedTraceHandler, CancellationToken.None);

        if (lateSpans is not null)
        {
            foreach (var (traceId, entries) in lateSpans)
            {
                await DispatchAsync(traceId, context, entries, acceptedTraceHandler);
            }
        }
    }

    /// <summary>Evaluates the traces that reached <see cref="OpenTelemetryTailSampler.MaxTraceDuration"/> without having received their root span, or <see cref="OpenTelemetryTailSampler.DecisionDelay"/> after they received it.</summary>
    /// <remarks>
    /// This is called by a background sweep. Without it, a buffered trace whose root span never arrives would only be
    /// released when another trace happens to be received, and would be kept in memory forever if traffic stops.
    /// </remarks>
    public async ValueTask FlushTimedOutTracesAsync(
        OpenTelemetryTailSampler tailSampling,
        Func<OpenTelemetryHandlerContext, ExportTraceServiceRequest, CancellationToken, ValueTask> acceptedTraceHandler,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tailSampling);
        ArgumentNullException.ThrowIfNull(acceptedTraceHandler);

        cancellationToken.ThrowIfCancellationRequested();

        var now = _timeProvider.GetUtcNow();
        var evaluations = new List<BufferedTraceEvaluation>();
        lock (_gate)
        {
            PurgeDecisions(tailSampling, now);
            CollectTraces(evaluations, now, all: false);
        }

        await EvaluateAsync(evaluations, tailSampling, acceptedTraceHandler, CancellationToken.None);
    }

    /// <summary>Evaluates all the buffered traces because the application stops. The spans received later are not buffered anymore.</summary>
    /// <param name="tailSampling">The sampler that decides on the traces.</param>
    /// <param name="acceptedTraceHandler">The function that receives the traces to keep.</param>
    /// <param name="cancellationToken">A token that is canceled when the application cannot wait anymore. The remaining traces are lost.</param>
    public async ValueTask StopAsync(
        OpenTelemetryTailSampler tailSampling,
        Func<OpenTelemetryHandlerContext, ExportTraceServiceRequest, CancellationToken, ValueTask> acceptedTraceHandler,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tailSampling);
        ArgumentNullException.ThrowIfNull(acceptedTraceHandler);

        var evaluations = new List<BufferedTraceEvaluation>();
        lock (_gate)
        {
            _isStopped = true;
            CollectTraces(evaluations, _timeProvider.GetUtcNow(), all: true);
        }

        await EvaluateAsync(evaluations, tailSampling, acceptedTraceHandler, cancellationToken);
    }

    /// <param name="evaluations">The traces to evaluate. They are not in the buffer anymore.</param>
    /// <param name="tailSampling">The sampler that decides on the traces.</param>
    /// <param name="acceptedTraceHandler">The function that receives the traces to keep.</param>
    /// <param name="cancellationToken">A token that discards the remaining traces. It is only used when the application stops.</param>
    private async ValueTask EvaluateAsync(
        List<BufferedTraceEvaluation> evaluations,
        OpenTelemetryTailSampler tailSampling,
        Func<OpenTelemetryHandlerContext, ExportTraceServiceRequest, CancellationToken, ValueTask> acceptedTraceHandler,
        CancellationToken cancellationToken)
    {
        // The spans of these traces were already removed from the buffer, so they are dispatched without a cancellation
        // token: aborting here would silently discard buffered data that belongs to other requests. For the same reason
        // a failure is logged instead of being thrown: buffered traces are dispatched outside of the request that
        // produced them, so a failing trace must neither stop the remaining ones nor fail whichever request happened to
        // trigger the flush.
        var lostTraceCount = 0;
        foreach (var evaluation in evaluations)
        {
            var isKept = false;
            if (cancellationToken.IsCancellationRequested)
            {
                lostTraceCount++;
            }
            else
            {
                try
                {
                    isKept = tailSampling.ShouldSample is null || await tailSampling.ShouldSample(evaluation.Context, CancellationToken.None);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Cannot evaluate the buffered trace {TraceId}", evaluation.Context.TraceId);
                }
            }

            lock (_gate)
            {
                var decision = evaluation.Decision;
                decision.State = isKept ? TraceDecisionState.Kept : TraceDecisionState.Refused;
                if (isKept && decision.PendingEntries is not null)
                {
                    evaluation.Entries.AddRange(decision.PendingEntries);
                }

                decision.PendingEntries = null;
            }

            if (isKept)
            {
                await DispatchAsync(evaluation.Context.TraceId, evaluation.Context.HandlerContext, evaluation.Entries, acceptedTraceHandler);
            }
        }

        if (lostTraceCount > 0)
        {
            _logger.LogWarning("{TraceCount} buffered traces are lost because the application stopped before they were evaluated", lostTraceCount);
        }
    }

    private async ValueTask DispatchAsync(
        string traceId,
        OpenTelemetryHandlerContext context,
        List<BufferedSpanEntry> entries,
        Func<OpenTelemetryHandlerContext, ExportTraceServiceRequest, CancellationToken, ValueTask> acceptedTraceHandler)
    {
        try
        {
            await acceptedTraceHandler(context, CreateTraceRequest(entries), CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Cannot dispatch the buffered trace {TraceId}", traceId);
        }
    }

    /// <summary>Forgets the decisions of the traces whose last span is older than <see cref="OpenTelemetryTailSampler.MaxTraceDuration"/>.</summary>
    /// <remarks>
    /// The search stops at the first decision to keep. When the clock goes backwards, expired decisions can remain after it:
    /// <see cref="TryGetDecision"/> ignores them.
    /// </remarks>
    private void PurgeDecisions(OpenTelemetryTailSampler tailSampling, DateTimeOffset now)
    {
        while (_decisionsByLastSpan.First is { } node && IsExpired(tailSampling, node.Value, now))
        {
            RemoveDecision(node);
        }
    }

    private bool TryGetDecision(OpenTelemetryTailSampler tailSampling, string traceId, DateTimeOffset now, [NotNullWhen(true)] out TraceDecision? decision)
    {
        decision = null;
        if (!_decisions.TryGetValue(traceId, out var node))
        {
            return false;
        }

        if (IsExpired(tailSampling, node.Value, now))
        {
            RemoveDecision(node);
            return false;
        }

        decision = node.Value;
        decision.LastSpanReceivedAt = now;
        _decisionsByLastSpan.Remove(node);
        _decisionsByLastSpan.AddLast(node);
        return true;
    }

    private void RememberDecision(TraceDecision decision, DateTimeOffset now)
    {
        decision.LastSpanReceivedAt = now;
        _decisions.Add(decision.TraceId, _decisionsByLastSpan.AddLast(decision));
        if (_decisions.Count > MaxRememberedDecisionCount)
        {
            RemoveDecision(_decisionsByLastSpan.First!);
        }
    }

    private void RemoveDecision(LinkedListNode<TraceDecision> node)
    {
        _decisions.Remove(node.Value.TraceId);
        _decisionsByLastSpan.Remove(node);
    }

    private static bool IsExpired(OpenTelemetryTailSampler tailSampling, TraceDecision decision, DateTimeOffset now)
    {
        return now - decision.LastSpanReceivedAt >= tailSampling.MaxTraceDuration;
    }

    /// <summary>Adds the spans received during the evaluation of their trace to its decision. The evaluation dispatches them, so their request does not wait for it.</summary>
    /// <returns>The number of spans that are dropped to stay within <see cref="OpenTelemetryTailSampler.MaxBufferedSpansPerTrace"/>.</returns>
    private static int AddPendingEntries(OpenTelemetryTailSampler tailSampling, TraceDecision decision, List<BufferedSpanEntry> entries)
    {
        decision.PendingEntries ??= [];
        var count = Math.Clamp(tailSampling.MaxBufferedSpansPerTrace - decision.PendingEntries.Count, 0, entries.Count);
        decision.PendingEntries.AddRange(entries.Take(count));
        return entries.Count - count;
    }

    /// <summary>Adds a trace to the buffer, or updates it after its deadline or its spans changed. It must not be in <see cref="_tracesByDeadline"/>.</summary>
    private void AddOrUpdateTrace(BufferedTraceState state)
    {
        _traces[state.TraceId] = state;
        _tracesByDeadline.Add(state);

        // The new spans are the last ones
        for (var i = state.Entries.Count - 1; i >= 0 && !state.Entries[i].IsCounted; i--)
        {
            CountEntry(state.Entries[i]);
        }
    }

    /// <summary>Removes a trace from the buffer. This does nothing when the trace is not in the buffer.</summary>
    private void RemoveTrace(BufferedTraceState state)
    {
        if (!_traces.Remove(state.TraceId))
        {
            return;
        }

        _tracesByDeadline.Remove(state);
        foreach (var entry in state.Entries)
        {
            UncountEntry(entry);
        }
    }

    /// <summary>Adds a span to the usage of the buffer, with its scope and its resource when no other buffered span uses them.</summary>
    private void CountEntry(BufferedSpanEntry entry)
    {
        entry.IsCounted = true;
        _bufferedSpanCount++;
        _bufferedSize += entry.Size;

        var scope = entry.Scope;
        if (scope.BufferedSpanCount++ is 0)
        {
            _bufferedSize += scope.Size.GetValueOrDefault();
            if (scope.Resource.BufferedScopeCount++ is 0)
            {
                _bufferedSize += scope.Resource.Size.GetValueOrDefault();
            }
        }
    }

    private void UncountEntry(BufferedSpanEntry entry)
    {
        if (!entry.IsCounted)
        {
            return;
        }

        entry.IsCounted = false;
        _bufferedSpanCount--;
        _bufferedSize -= entry.Size;

        var scope = entry.Scope;
        if (--scope.BufferedSpanCount is 0)
        {
            _bufferedSize -= scope.Size.GetValueOrDefault();
            if (--scope.Resource.BufferedScopeCount is 0)
            {
                _bufferedSize -= scope.Resource.Size.GetValueOrDefault();
            }
        }
    }

    /// <summary>Removes from the buffer the traces whose deadline is reached, or all of them, and adds them to <paramref name="evaluations"/>.</summary>
    private void CollectTraces(List<BufferedTraceEvaluation> evaluations, DateTimeOffset now, bool all)
    {
        while (_tracesByDeadline.Min is { } state && (all || state.Deadline <= now))
        {
            RemoveTrace(state);
            evaluations.Add(CreateEvaluation(state, now));
        }
    }

    private static void AppendEntries(OpenTelemetryTailSampler tailSampling, BufferedTraceState state, IncomingTrace incoming, DateTimeOffset now)
    {
        state.Entries.AddRange(incoming.Entries);
        if (incoming.HasRootSpan && !state.HasRootSpan)
        {
            state.HasRootSpan = true;
            var decisionTime = Add(now, tailSampling.DecisionDelay);
            if (decisionTime < state.Deadline)
            {
                state.Deadline = decisionTime;
            }
        }
    }

    // The durations can be TimeSpan.MaxValue
    private static DateTimeOffset Add(DateTimeOffset value, TimeSpan duration)
    {
        return duration < DateTimeOffset.MaxValue - value ? value + duration : DateTimeOffset.MaxValue;
    }

    /// <summary>Applies <see cref="OpenTelemetryTailSampler.OverflowPolicy"/> to a trace that grew beyond <see cref="OpenTelemetryTailSampler.MaxBufferedSpansPerTrace"/>.</summary>
    /// <remarks>
    /// Only the per-trace limit is enforced here. Running out of global capacity is caused by other traces, so it must
    /// never truncate a trace that is within its own limit: it is handled by <see cref="EnforceGlobalCapacity"/>, which
    /// evicts whole traces instead.
    /// </remarks>
    private int ApplyPerTraceCapacity(OpenTelemetryTailSampler tailSampling, BufferedTraceState state)
    {
        var countToRemove = state.Entries.Count - tailSampling.MaxBufferedSpansPerTrace;
        if (countToRemove <= 0)
        {
            return 0;
        }

        switch (tailSampling.OverflowPolicy)
        {
            case OpenTelemetryTailBufferOverflowPolicy.DropWholeTrace:
                countToRemove = state.Entries.Count;
                RemoveEntries(state, 0, countToRemove);
                break;
            case OpenTelemetryTailBufferOverflowPolicy.DropOldestSpans:
                RemoveEntriesExceptRoot(state, 0, countToRemove);
                break;
            case OpenTelemetryTailBufferOverflowPolicy.DropNewestSpans:
                RemoveEntriesExceptRoot(state, state.Entries.Count - countToRemove, countToRemove);
                break;
            default:
                throw new InvalidOperationException($"Unknown overflow policy: {tailSampling.OverflowPolicy}");
        }

        return countToRemove;
    }

    /// <summary>Removes the spans of a range that starts or ends the trace. When the range has the root span, the span next to the range is removed in its place.</summary>
    /// <remarks>The decision is based on the root span: without it, a trace that is complete would wait for <see cref="OpenTelemetryTailSampler.MaxTraceDuration"/>.</remarks>
    private void RemoveEntriesExceptRoot(BufferedTraceState state, int index, int count)
    {
        var rootIndex = state.HasRootSpan ? state.Entries.FindIndex(static entry => IsRootSpan(entry.Span)) : -1;
        if (rootIndex < index || rootIndex >= index + count)
        {
            RemoveEntries(state, index, count);
            return;
        }

        // The limit is at least one span, so there is a span to remove next to the range
        var end = index + count;
        if (index is 0)
        {
            end++;
        }
        else
        {
            index--;
        }

        RemoveEntries(state, rootIndex + 1, end - rootIndex - 1);
        RemoveEntries(state, index, rootIndex - index);
    }

    private void RemoveEntries(BufferedTraceState state, int index, int count)
    {
        for (var i = index; i < index + count; i++)
        {
            UncountEntry(state.Entries[i]);
        }

        state.Entries.RemoveRange(index, count);
    }

    /// <summary>Evicts whole traces, largest first, until the buffer is within <see cref="OpenTelemetryTailSampler.MaxBufferedSpans"/> and <see cref="OpenTelemetryTailSampler.MaxBufferedBytes"/>.</summary>
    /// <remarks>
    /// Evicting a deliberate victim keeps the buffer bounded without truncating whichever trace happens to be written
    /// next, and guarantees that new traces are still admitted once the buffer is full. The largest trace is evicted
    /// first because it frees the most capacity for the fewest evictions, and because it is the one causing the
    /// pressure: evicting the oldest instead would repeatedly sacrifice the trace closest to receiving its root span.
    /// Evicted traces are remembered so their later spans are dropped instead of being re-buffered and emitted as
    /// fragments.
    /// <para>
    /// The buffer is reduced to 90% of the limit that is exceeded, so that the sort, whose cost is proportional to the
    /// number of buffered traces, is not needed again by the next request.
    /// </para>
    /// </remarks>
    /// <returns>The number of evicted spans, and how many of them are in <paramref name="incomingByTrace"/>.</returns>
    private (int EvictedSpanCount, int EvictedIncomingSpanCount) EnforceGlobalCapacity(OpenTelemetryTailSampler tailSampling, Dictionary<string, IncomingTrace> incomingByTrace, DateTimeOffset now)
    {
        var evictedSpanCount = 0;
        var evictedIncomingSpanCount = 0;
        if (_bufferedSpanCount > tailSampling.MaxBufferedSpans)
        {
            var target = tailSampling.MaxBufferedSpans - (tailSampling.MaxBufferedSpans / 10);
            Evict(static state => state.Entries.Count, () => _bufferedSpanCount > target);
        }

        if (_bufferedSize > tailSampling.MaxBufferedBytes)
        {
            var target = tailSampling.MaxBufferedBytes - (tailSampling.MaxBufferedBytes / 10);
            Evict(GetSize, () => _bufferedSize > target);
        }

        return (evictedSpanCount, evictedIncomingSpanCount);

        void Evict(Func<BufferedTraceState, long> getWeight, Func<bool> isFull)
        {
            var victims = new List<(BufferedTraceState State, long Weight)>(_traces.Count);
            foreach (var state in _traces.Values)
            {
                victims.Add((state, getWeight(state)));
            }

            victims.Sort(static (x, y) =>
            {
                var result = y.Weight.CompareTo(x.Weight);
                return result is not 0 ? result : x.State.Sequence.CompareTo(y.State.Sequence);
            });

            foreach (var (victim, _) in victims)
            {
                if (!isFull())
                {
                    break;
                }

                evictedSpanCount += victim.Entries.Count;
                if (incomingByTrace.TryGetValue(victim.TraceId, out var incoming))
                {
                    // The limit of the trace can have dropped some of the incoming spans already
                    evictedIncomingSpanCount += victim.Entries.Intersect(incoming.Entries).Count();
                }

                RemoveTrace(victim);
                RememberDecision(new TraceDecision(victim.TraceId, TraceDecisionState.DroppedByLimit), now);
            }
        }

        // The size of a trace includes its resources and its scopes, even when other traces share them
        static long GetSize(BufferedTraceState state)
        {
            var size = 0L;
            BufferedScope? previousScope = null;
            foreach (var entry in state.Entries)
            {
                size += entry.Size;
                if (!ReferenceEquals(entry.Scope, previousScope))
                {
                    size += entry.Scope.Size.GetValueOrDefault();
                    if (!ReferenceEquals(entry.Scope.Resource, previousScope?.Resource))
                    {
                        size += entry.Scope.Resource.Size.GetValueOrDefault();
                    }

                    previousScope = entry.Scope;
                }
            }

            return size;
        }
    }

    private BufferedTraceEvaluation CreateEvaluation(BufferedTraceState state, DateTimeOffset evaluationTime)
    {
        // The spans were cloned when they were buffered, so they are not shared with the request that produced them and
        // do not need to be cloned again: the sampler sees the very instances that are dispatched to the handlers.
        var spans = state.Entries.Select(static entry => entry.Span).ToArray();
        var rootSpan = spans.FirstOrDefault(IsRootSpan);
        var context = new OpenTelemetryTailTraceContext(
            state.LastContext,
            state.TraceId,
            spans,
            rootSpan,
            timedOut: rootSpan is null,
            state.FirstSpanReceivedAt,
            evaluationTime);

        // The decision is remembered before it is known, so that the spans received during the evaluation are not buffered again
        var decision = new TraceDecision(state.TraceId, TraceDecisionState.Pending);
        RememberDecision(decision, evaluationTime);
        return new BufferedTraceEvaluation(context, state.Entries, decision);
    }

    /// <summary>Rebuilds an export request from buffered spans, grouping them back by resource and instrumentation scope.</summary>
    /// <remarks>
    /// Emitting one <see cref="ResourceSpans"/> per span would multiply the payload by the number of spans and discard
    /// the grouping the client sent, which handlers legitimately rely on.
    /// </remarks>
    private static ExportTraceServiceRequest CreateTraceRequest(List<BufferedSpanEntry> entries)
    {
        var request = new ExportTraceServiceRequest();

        // Most traces have a single group, or their consecutive spans share the same resource and scope. Comparing with
        // the previous entry avoids hashing the resource and the scope, with all their attributes, for every span. The
        // dictionaries are only needed from the second group: they find the groups of equal resources and scopes.
        Dictionary<(Resource Resource, string SchemaUrl), ResourceSpans>? resourceSpansByKey = null;
        Dictionary<(Resource Resource, string ResourceSchemaUrl, InstrumentationScope Scope, string ScopeSchemaUrl), ScopeSpans>? scopeSpansByKey = null;
        BufferedSpanEntry? previousEntry = null;
        ScopeSpans? previousScopeSpans = null;

        foreach (var entry in entries)
        {
            if (previousEntry is null)
            {
                previousScopeSpans = CreateScopeSpans(entry);
                var firstResourceSpans = CreateResourceSpans(entry);
                firstResourceSpans.ScopeSpans.Add(previousScopeSpans);
                request.ResourceSpans.Add(firstResourceSpans);
            }
            else if (!ReferenceEquals(previousEntry.Scope, entry.Scope))
            {
                if (resourceSpansByKey is null || scopeSpansByKey is null)
                {
                    // The previous entries are all in the first group
                    var (previousResource, previousScope) = (previousEntry.Scope.Resource, previousEntry.Scope);
                    resourceSpansByKey = new() { [(previousResource.Resource, previousResource.SchemaUrl)] = request.ResourceSpans[0] };
                    scopeSpansByKey = new() { [(previousResource.Resource, previousResource.SchemaUrl, previousScope.Scope, previousScope.SchemaUrl)] = previousScopeSpans! };
                }

                previousScopeSpans = GetOrAddScopeSpans(request, resourceSpansByKey, scopeSpansByKey, entry);
            }

            previousScopeSpans!.Spans.Add(entry.Span);
            previousEntry = entry;
        }

        return request;

        static ResourceSpans CreateResourceSpans(BufferedSpanEntry entry) => new()
        {
            Resource = entry.Scope.Resource.Resource.Clone(),
            SchemaUrl = entry.Scope.Resource.SchemaUrl,
        };

        static ScopeSpans CreateScopeSpans(BufferedSpanEntry entry) => new()
        {
            Scope = entry.Scope.Scope.Clone(),
            SchemaUrl = entry.Scope.SchemaUrl,
        };

        static ScopeSpans GetOrAddScopeSpans(
            ExportTraceServiceRequest request,
            Dictionary<(Resource Resource, string SchemaUrl), ResourceSpans> resourceSpansByKey,
            Dictionary<(Resource Resource, string ResourceSchemaUrl, InstrumentationScope Scope, string ScopeSchemaUrl), ScopeSpans> scopeSpansByKey,
            BufferedSpanEntry entry)
        {
            var scope = entry.Scope;
            var resourceKey = (scope.Resource.Resource, scope.Resource.SchemaUrl);
            if (!resourceSpansByKey.TryGetValue(resourceKey, out var resourceSpans))
            {
                resourceSpans = CreateResourceSpans(entry);
                request.ResourceSpans.Add(resourceSpans);
                resourceSpansByKey.Add(resourceKey, resourceSpans);
            }

            var scopeKey = (scope.Resource.Resource, scope.Resource.SchemaUrl, scope.Scope, scope.SchemaUrl);
            if (!scopeSpansByKey.TryGetValue(scopeKey, out var scopeSpans))
            {
                scopeSpans = CreateScopeSpans(entry);
                resourceSpans.ScopeSpans.Add(scopeSpans);
                scopeSpansByKey.Add(scopeKey, scopeSpans);
            }

            return scopeSpans;
        }
    }

    private static Dictionary<string, IncomingTrace> SplitByTraceId(ExportTraceServiceRequest request, OpenTelemetryTailSampler tailSampling, out int spanCountWithoutTraceId)
    {
        spanCountWithoutTraceId = 0;
        var traces = new Dictionary<string, IncomingTrace>(StringComparer.Ordinal);
        var tracesBySpan = traces.GetAlternateLookup<ReadOnlySpan<char>>();
        Span<char> traceIdBuffer = stackalloc char[MaxStackTraceIdLength * 2];
        foreach (var resourceSpans in request.ResourceSpans)
        {
            var resource = new BufferedResource(resourceSpans.Resource?.Clone() ?? new Resource(), resourceSpans.SchemaUrl);

            foreach (var scopeSpans in resourceSpans.ScopeSpans)
            {
                var scope = new BufferedScope(resource, scopeSpans.Scope?.Clone() ?? new InstrumentationScope(), scopeSpans.SchemaUrl);

                foreach (var span in scopeSpans.Spans)
                {
                    if (span.TraceId.IsEmpty)
                    {
                        spanCountWithoutTraceId++;
                        continue;
                    }

                    // The spans of a trace share one string: it is only allocated for the first one. The trace ids have
                    // 16 bytes, but the clients can send any length.
                    ReadOnlySpan<char> traceIdChars = Convert.TryToHexString(span.TraceId.Span, traceIdBuffer, out var charsWritten)
                        ? traceIdBuffer[..charsWritten]
                        : Convert.ToHexString(span.TraceId.Span);
                    if (!tracesBySpan.TryGetValue(traceIdChars, out var trace))
                    {
                        trace = new IncomingTrace();
                        traces.Add(traceIdChars.ToString(), trace);
                    }

                    trace.Entries.Add(new BufferedSpanEntry(scope, span.Clone()));
                    trace.HasRootSpan |= IsRootSpan(span);
                }
            }
        }

        foreach (var trace in traces.Values)
        {
            // A trace that has its root span is not buffered, unless its evaluation is delayed: its size is not needed
            if (!trace.HasRootSpan || tailSampling.DecisionDelay > TimeSpan.Zero)
            {
                ComputeSizes(trace.Entries);
            }
        }

        return traces;
    }

    /// <summary>Sets the size of the spans, their scopes and their resources. The traces of a request share the scopes and the resources: their size is computed once.</summary>
    private static void ComputeSizes(List<BufferedSpanEntry> entries)
    {
        foreach (var entry in entries)
        {
            entry.Size = entry.Span.CalculateSize();

            var scope = entry.Scope;
            scope.Size ??= scope.Scope.CalculateSize() + (long)scope.SchemaUrl.Length;
            scope.Resource.Size ??= scope.Resource.Resource.CalculateSize() + (long)scope.Resource.SchemaUrl.Length;
        }
    }

    private static bool IsRootSpan(global::OpenTelemetry.Proto.Trace.V1.Span span) => span.ParentSpanId.IsEmpty;

    private sealed class IncomingTrace
    {
        public List<BufferedSpanEntry> Entries { get; } = [];

        public bool HasRootSpan { get; set; }
    }

    private sealed class BufferedTraceState(string traceId, long sequence, DateTimeOffset firstSpanReceivedAt, DateTimeOffset deadline)
    {
        public string TraceId { get; } = traceId;

        /// <summary>Gets the position of the trace among all the traces, in the order their first span was received.</summary>
        public long Sequence { get; } = sequence;

        public DateTimeOffset FirstSpanReceivedAt { get; } = firstSpanReceivedAt;

        /// <summary>Gets or sets when the trace must be evaluated. It must not change while the trace is in the buffer, which is ordered by this value.</summary>
        public DateTimeOffset Deadline { get; set; } = deadline;

        public OpenTelemetryHandlerContext LastContext { get; set; }

        public List<BufferedSpanEntry> Entries { get; } = [];

        public bool HasRootSpan { get; set; }
    }

    private enum TraceDecisionState
    {
        /// <summary>The trace is being evaluated.</summary>
        Pending,

        Kept,
        Refused,

        /// <summary>The trace exceeded a limit of the buffer: its next spans are rejected.</summary>
        DroppedByLimit,
    }

    /// <summary>What happens to the spans of a trace that is not buffered anymore.</summary>
    private sealed class TraceDecision(string traceId, TraceDecisionState state)
    {
        public string TraceId { get; } = traceId;

        public TraceDecisionState State { get; set; } = state;

        public DateTimeOffset LastSpanReceivedAt { get; set; }

        /// <summary>Gets or sets the spans received while the decision is <see cref="TraceDecisionState.Pending"/>. They are dispatched with the trace when it is kept.</summary>
        public List<BufferedSpanEntry>? PendingEntries { get; set; }
    }

    /// <summary>The resource of a request. All the spans of the request that have this resource share it.</summary>
    private sealed class BufferedResource(Resource resource, string schemaUrl)
    {
        public Resource Resource { get; } = resource;

        public string SchemaUrl { get; } = schemaUrl;

        /// <summary>Gets or sets the size in bytes, or <see langword="null"/> when no trace of the request needs it.</summary>
        public long? Size { get; set; }

        /// <summary>Gets or sets the number of scopes of this resource that have a span in the buffer.</summary>
        public int BufferedScopeCount { get; set; }
    }

    /// <summary>The scope of a request. All the spans of the request that have this scope share it.</summary>
    private sealed class BufferedScope(BufferedResource resource, InstrumentationScope scope, string schemaUrl)
    {
        public BufferedResource Resource { get; } = resource;

        public InstrumentationScope Scope { get; } = scope;

        public string SchemaUrl { get; } = schemaUrl;

        /// <summary>Gets or sets the size in bytes, or <see langword="null"/> when no trace of the request needs it.</summary>
        public long? Size { get; set; }

        /// <summary>Gets or sets the number of spans of this scope that are in the buffer.</summary>
        public int BufferedSpanCount { get; set; }
    }

    private sealed class BufferedSpanEntry(BufferedScope scope, global::OpenTelemetry.Proto.Trace.V1.Span span)
    {
        public BufferedScope Scope { get; } = scope;

        public global::OpenTelemetry.Proto.Trace.V1.Span Span { get; } = span;

        /// <summary>Gets or sets the size of the span in bytes, without its scope and its resource.</summary>
        public long Size { get; set; }

        /// <summary>Gets or sets a value indicating whether the usage of the buffer includes the span.</summary>
        public bool IsCounted { get; set; }
    }

    private sealed record BufferedTraceEvaluation(OpenTelemetryTailTraceContext Context, List<BufferedSpanEntry> Entries, TraceDecision Decision);
}
