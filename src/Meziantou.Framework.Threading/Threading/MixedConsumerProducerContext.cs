using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace Meziantou.Framework.Threading;

/// <summary>Provides a context for <see cref="MixedConsumerProducer"/> that allows enqueuing additional items to be processed.</summary>
/// <typeparam name="T">The type of items to process.</typeparam>
/// <remarks>
/// The context can be used only while the action that received it, or an <see cref="EnqueueAsync"/> call it awaits, is
/// running: the processing completes once no item is pending, and the items enqueued afterwards, for instance by a task
/// the action started without awaiting it, are rejected.
/// </remarks>
public sealed class MixedConsumerProducerContext<T>
{
    private readonly Channel<T> _channel;
    private readonly bool _isBounded;
    private readonly CancellationToken _processingToken;
    private readonly Func<MixedConsumerProducerContext<T>, T, ValueTask> _processItem;

    // Number of items that have been written to the channel but not fully processed yet. Reaching 0
    // means no item is pending and no running action can produce a new one, so the channel can be
    // completed to let the consumers stop. The count never leaves 0 once it has reached it, which is
    // what tells that the processing is completed.
    private int _pendingItems;

    // Number of consumer flows waiting for room in a full channel. A flow is a consumer, or an item
    // processed inline by EnqueueAsync: its EnqueueAsync calls are serialized by its gate, so it
    // contributes at most one waiter, and reaching ConsumerCount means that every flow is blocked.
    private int _waitingEnqueuers;

    // The gate of the current flow. It flows to the actions through the execution context.
    private readonly AsyncLocal<SemaphoreSlim?> _flowGate = new();

    internal MixedConsumerProducerContext(Channel<T> channel, bool isBounded, Func<MixedConsumerProducerContext<T>, T, ValueTask> processItem, CancellationToken processingToken)
    {
        _channel = channel;
        _isBounded = isBounded;
        _processingToken = processingToken;
        _processItem = processItem;
    }

    // Number of consumers draining the channel. Only the consumers can make room in a full channel.
    internal int ConsumerCount { get; set; }

    // Number of items waiting in the channel.
    internal int QueuedItemCount => _channel.Reader.Count;

    private bool IsCompleted => Volatile.Read(ref _pendingItems) == 0;

    /// <summary>Enqueues an item to be processed.</summary>
    /// <param name="item">The item to enqueue.</param>
    /// <exception cref="InvalidOperationException">The item cannot be enqueued, for instance because <see cref="MixedConsumerProducerOptions.MaxPendingItems"/> items are already pending, or because the processing is completed. Use <see cref="EnqueueAsync"/> to wait instead.</exception>
    public void Enqueue(T item)
    {
        if (!TryEnqueue(item))
        {
            if (_isBounded && !IsCompleted)
                throw new InvalidOperationException($"Item cannot be enqueued because the maximum number of pending items is reached. Use {nameof(EnqueueAsync)} to wait until an item is dequeued.");

            throw new InvalidOperationException("Item cannot be enqueued because the processing is completed.");
        }
    }

    /// <summary>Tries to enqueue an item to be processed without waiting.</summary>
    /// <param name="item">The item to enqueue.</param>
    /// <returns><see langword="true"/> if the item is enqueued; <see langword="false"/> if it cannot be enqueued, for instance because <see cref="MixedConsumerProducerOptions.MaxPendingItems"/> items are already pending, or because the processing is completed.</returns>
    public bool TryEnqueue(T item)
    {
        // Count the item before writing it, so the count cannot transiently reach 0 while the item
        // is in flight.
        if (!TryAddPendingItem())
            return false;

        if (!_channel.Writer.TryWrite(item))
        {
            RemovePendingItem();
            return false;
        }

        return true;
    }

    /// <summary>Enqueues an item to be processed, waiting while <see cref="MixedConsumerProducerOptions.MaxPendingItems"/> items are pending.</summary>
    /// <param name="item">The item to enqueue.</param>
    /// <param name="cancellationToken">A token to cancel the wait.</param>
    /// <returns>A task that completes once the item is enqueued, or once it is processed when every consumer would wait for room.</returns>
    /// <remarks>
    /// When every consumer would wait for room, nothing could dequeue an item anymore. In that case the item is processed by the caller before this method returns, and an exception thrown while processing it is reported by <see cref="MixedConsumerProducer.Process"/> like the exceptions of the other items.
    /// <para>The calls made concurrently by the same action wait for room one after another, so the items they process inline never exceed <see cref="ParallelOptions.MaxDegreeOfParallelism"/>.</para>
    /// </remarks>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> or the token of the processing was canceled.</exception>
    /// <exception cref="InvalidOperationException">The processing is completed.</exception>
    public ValueTask EnqueueAsync(T item, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
            return ValueTask.FromCanceled(cancellationToken);

        if (TryEnqueue(item))
            return ValueTask.CompletedTask;

        if (!_isBounded || IsCompleted)
            return ValueTask.FromException(new InvalidOperationException("Item cannot be enqueued because the processing is completed."));

        return EnqueueSlowAsync(item, cancellationToken);
    }

    private async ValueTask EnqueueSlowAsync(T item, CancellationToken cancellationToken)
    {
        if (!TryAddPendingItem())
            throw new InvalidOperationException("Item cannot be enqueued because the processing is completed.");

        var gate = _flowGate.Value;
        var gateTaken = false;
        var processInline = false;
        try
        {
            // The consumers stop when the processing is canceled, so stop waiting as well.
            using var linkedSource = cancellationToken.CanBeCanceled ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _processingToken) : null;
            var waitToken = linkedSource?.Token ?? _processingToken;

            // Only one call of the flow waits for room at a time. Counting every call would let the
            // concurrent calls of a single action reach ConsumerCount while other consumers still run,
            // and process their items inline beyond the degree of parallelism.
            if (gate is not null)
            {
                await gate.WaitAsync(waitToken).ConfigureAwait(false);
                gateTaken = true;
            }

            // The previous call of the flow may have made room, or taken the last free slot.
            if (!_channel.Writer.TryWrite(item))
            {
                try
                {
                    // A flow waiting here cannot dequeue anything. If every flow waited, the channel would
                    // stay full forever, so the last one processes its item itself instead.
                    if (Interlocked.Increment(ref _waitingEnqueuers) >= ConsumerCount)
                    {
                        processInline = true;
                        cancellationToken.ThrowIfCancellationRequested();
                        _processingToken.ThrowIfCancellationRequested();
                    }
                    else
                    {
                        await _channel.Writer.WriteAsync(item, waitToken).ConfigureAwait(false);
                    }
                }
                finally
                {
                    Interlocked.Decrement(ref _waitingEnqueuers);
                }
            }
        }
        catch
        {
            if (gateTaken)
            {
                gate!.Release();
            }

            RemovePendingItem();
            throw;
        }

        try
        {
            if (processInline)
            {
                // Processing an item inline nests the call, so avoid overflowing the stack on deep chains.
                if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
                {
                    await Task.Yield();
                }

                // The inline item is a flow of its own: its enqueues must not wait for the gate this call
                // holds until the item is processed. The value is restored when this method returns.
                EnterFlow();
                await _processItem(this, item).ConfigureAwait(false);
            }
        }
        finally
        {
            // Held during the inline processing: the other calls of the flow then wait, as the flow is busy.
            if (gateTaken)
            {
                gate!.Release();
            }
        }
    }

    // Enqueues an item from a producer that is not a consumer, such as the enumeration of the initial
    // items. It can wait safely: the consumers keep dequeuing the items meanwhile.
    internal ValueTask EnqueueFromProducerAsync(T item)
    {
        if (TryEnqueue(item))
            return ValueTask.CompletedTask;

        if (!_isBounded || IsCompleted)
            return ValueTask.FromException(new InvalidOperationException("Item cannot be enqueued because the processing is completed."));

        return WriteAsync(item);

        async ValueTask WriteAsync(T item)
        {
            if (!TryAddPendingItem())
                throw new InvalidOperationException("Item cannot be enqueued because the processing is completed.");

            try
            {
                await _channel.Writer.WriteAsync(item, _processingToken).ConfigureAwait(false);
            }
            catch
            {
                RemovePendingItem();
                throw;
            }
        }
    }

    // Starts a flow, whose EnqueueAsync calls wait for room one at a time. Called by each consumer, and
    // for each item processed inline. Must be called from an async method, so that the previous gate is
    // restored when the method returns.
    internal void EnterFlow()
    {
        if (_isBounded)
        {
            _flowGate.Value = new SemaphoreSlim(1, 1);
        }
    }

    // Accounts for a producer that can enqueue items while not processing an item of its own. The
    // enumeration of the initial items is such a producer: without the reservation, the count could
    // reach 0 between two initial items and complete the channel while more items are still coming.
    internal void ReserveProducer() => Interlocked.Increment(ref _pendingItems);

    internal void ReleaseProducer() => RemovePendingItem();

    internal void OnItemProcessed() => RemovePendingItem();

    // Adds a pending item unless the processing is completed. Once the count has reached 0, the channel
    // is completed or about to be, so moving it back to 1 would let an item be written after it was
    // completed and complete the channel a second time.
    private bool TryAddPendingItem()
    {
        var count = Volatile.Read(ref _pendingItems);
        while (count > 0)
        {
            var previous = Interlocked.CompareExchange(ref _pendingItems, count + 1, count);
            if (previous == count)
                return true;

            count = previous;
        }

        return false;
    }

    private void RemovePendingItem()
    {
        if (Interlocked.Decrement(ref _pendingItems) == 0)
        {
            _channel.Writer.TryComplete();
        }
    }
}
