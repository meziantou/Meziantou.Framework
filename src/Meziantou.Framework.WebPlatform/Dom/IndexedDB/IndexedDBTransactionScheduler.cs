namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>
/// The live transactions of a database, and the ones that can start (https://w3c.github.io/IndexedDB/#transaction-scheduling):
/// a read-only transaction starts when no read/write transaction created before it with an overlapping scope is live; a
/// read/write transaction when no transaction created before it with an overlapping scope is live, and no other read/write
/// transaction created before it is live (the guarantee given to the backends). The cost of a change is proportional to the scope
/// of the transaction and to the number of transactions that can start, not to the number of live transactions. Not thread-safe.
/// </summary>
internal sealed class IndexedDBTransactionScheduler
{
    private readonly Dictionary<IdbTransaction, Entry> _entries = [];

    // The live transactions by object store, in creation order
    private readonly Dictionary<long, StoreQueue> _stores = [];

    // The live transactions that are not read-only, in creation order
    private readonly LinkedList<Entry> _writers = [];
    private long _nextSequence;

    /// <summary>The number of live transactions.</summary>
    public int Count => _entries.Count;

    /// <summary>The live transactions that are not read-only, in creation order.</summary>
    public IEnumerable<IdbTransaction> Writers => _writers.Select(entry => entry.Transaction);

    /// <summary>
    /// Adds a transaction, created after the other ones, and returns whether it can start. The scope is read once: the scope of
    /// an upgrade transaction changes, but there is no other live transaction.
    /// </summary>
    public bool Add(IdbTransaction transaction)
    {
        var entry = new Entry(transaction, _nextSequence++);
        _entries.Add(transaction, entry);
        if (entry.IsWriter)
        {
            entry.WriterNode = _writers.AddLast(entry);
        }

        var scope = new HashSet<long>();
        foreach (var store in transaction.Scope)
        {
            if (!scope.Add(store.Id))
                continue;

            if (!_stores.TryGetValue(store.Id, out var queue))
            {
                queue = new StoreQueue(store.Id);
                _stores.Add(store.Id, queue);
            }

            entry.Stores.Add((queue, queue.Entries.AddLast(entry), entry.IsWriter ? queue.Writers.AddLast(entry) : null));
        }

        return TryStart(entry);
    }

    /// <summary>Removes a finished transaction, and returns the transactions that can now start, in creation order.</summary>
    public IReadOnlyList<IdbTransaction> Remove(IdbTransaction transaction)
    {
        if (!_entries.Remove(transaction, out var entry))
            return [];

        List<Entry>? started = null;
        if (entry.WriterNode is not null)
        {
            _writers.Remove(entry.WriterNode);
        }

        foreach (var (queue, node, writerNode) in entry.Stores)
        {
            var next = node.Next;
            var wasFirstWriter = writerNode is not null && writerNode.Previous is null;
            queue.Entries.Remove(node);
            if (writerNode is not null)
            {
                queue.Writers.Remove(writerNode);
            }

            if (queue.Entries.Count == 0)
            {
                _stores.Remove(queue.StoreId);
            }
            else if (wasFirstWriter)
            {
                // The read-only transactions until the next writer waited for this one
                for (; next is not null && !next.Value.IsWriter; next = next.Next)
                {
                    Start(next.Value);
                }
            }
            else if (!entry.IsWriter && queue.Entries.First!.Value is { IsWriter: true } writer)
            {
                Start(writer);
            }
        }

        if (entry.IsWriter && _writers.First is { } firstWriter)
        {
            Start(firstWriter.Value);
        }

        if (started is null)
            return [];

        started.Sort((x, y) => x.Sequence.CompareTo(y.Sequence));
        return started.ConvertAll(entry => entry.Transaction);

        void Start(Entry candidate)
        {
            if (!candidate.Transaction.IsStarted && TryStart(candidate))
            {
                (started ??= []).Add(candidate);
            }
        }
    }

    private bool TryStart(Entry entry)
    {
        if (entry.IsWriter && _writers.First!.Value != entry)
            return false;

        foreach (var (queue, node, _) in entry.Stores)
        {
            if (entry.IsWriter ? node.Previous is not null : queue.Writers.First is { } writer && writer.Value.Sequence < entry.Sequence)
                return false;
        }

        entry.Transaction.IsStarted = true;
        return true;
    }

    private sealed class Entry(IdbTransaction transaction, long sequence)
    {
        public IdbTransaction Transaction { get; } = transaction;

        public long Sequence { get; } = sequence;

        public bool IsWriter { get; } = transaction.Mode != IdbTransactionMode.ReadOnly;

        public LinkedListNode<Entry>? WriterNode { get; set; }

        public List<(StoreQueue Queue, LinkedListNode<Entry> Node, LinkedListNode<Entry>? WriterNode)> Stores { get; } = [];
    }

    private sealed class StoreQueue(long storeId)
    {
        public long StoreId { get; } = storeId;

        public LinkedList<Entry> Entries { get; } = [];

        public LinkedList<Entry> Writers { get; } = [];
    }
}
