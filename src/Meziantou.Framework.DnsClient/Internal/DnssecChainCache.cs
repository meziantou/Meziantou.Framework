using System.Runtime.InteropServices;
using Meziantou.Framework.DnsClient.Response;

namespace Meziantou.Framework.DnsClient.Internal;

/// <summary>
/// Keeps the validated part of the chain of trust between the validations of a client: the keys of the signed zones, the
/// unsigned delegations, and the names that are not a zone cut. The validations that need the same name at the same time
/// share the queries of the first one.
/// </summary>
/// <remarks>
/// Only the results that the signatures prove are kept, until the first of their records or signatures expires. A failure
/// is given to the validations that wait for it, but the next one starts again.
/// </remarks>
internal sealed class DnssecChainCache
{
    /// <summary>The names of the queries are chosen by others when they do not exist or are not signed, so the size is limited.</summary>
    internal const int MaxEntries = 1024;

    /// <summary>A DNSKEY RRset can take a whole message. The larger ones are not kept, so that the memory is limited too.</summary>
    internal const int MaxKeySetLength = 8192;

    internal static readonly TimeSpan MaxEntryLifetime = TimeSpan.FromDays(1);

    private readonly Lock _lock = new();
    private readonly Dictionary<string, LinkedListNode<Entry>> _entries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TaskCompletionSource<DnssecZoneResult?>> _pending = new(StringComparer.Ordinal);

    /// <summary>The entries, the most recently used first.</summary>
    private readonly LinkedList<Entry> _usage = new();

    public DnssecChainCache(IReadOnlyList<DnssecTrustAnchor> trustAnchors)
    {
        // A copy, because the caller can change its list
        TrustAnchors = [.. trustAnchors];
    }

    /// <summary>Gets the trust anchors the results of the cache rest on.</summary>
    public IReadOnlyList<DnssecTrustAnchor> TrustAnchors { get; }

    internal int Count
    {
        get
        {
            lock (_lock)
            {
                return _entries.Count;
            }
        }
    }

    /// <summary>
    /// Returns the result kept for a normalized name. When there is none, <paramref name="pending"/> is the validation of
    /// the name already in progress; when there is none either, the caller must validate the name and call
    /// <see cref="Complete"/>, whatever happens.
    /// </summary>
    public DnssecZoneResult? GetOrStart(string name, DateTimeOffset now, out Task<DnssecZoneResult?>? pending)
    {
        pending = null;
        lock (_lock)
        {
            if (_entries.TryGetValue(name, out var node))
            {
                if (now < node.Value.ExpiresAt)
                {
                    _usage.Remove(node);
                    _usage.AddFirst(node);
                    return node.Value.Result;
                }

                Remove(node);
            }

            ref var source = ref CollectionsMarshal.GetValueRefOrAddDefault(_pending, name, out var exists);
            if (exists)
            {
                pending = source!.Task;
            }
            else
            {
                source = new(TaskCreationOptions.RunContinuationsAsynchronously);
            }

            return null;
        }
    }

    /// <summary>Ends the validation of a name that <see cref="GetOrStart"/> made the caller start.</summary>
    /// <param name="result">The result, or <see langword="null"/> when the caller stopped before the end: one of the validations that wait starts again.</param>
    public void Complete(string name, DnssecZoneResult? result, DateTimeOffset now)
    {
        TaskCompletionSource<DnssecZoneResult?>? source;
        lock (_lock)
        {
            _pending.Remove(name, out source);
            if (result is { Status: DnssecValidationStatus.Secure or DnssecValidationStatus.Insecure } && result.ExpiresAt > now && result.Keys.Sum(key => key.PublicKey.Length) <= MaxKeySetLength)
            {
                if (_entries.TryGetValue(name, out var existing))
                {
                    Remove(existing);
                }

                if (_entries.Count >= MaxEntries)
                {
                    Remove(_usage.Last!);
                }

                var maxExpiresAt = now + MaxEntryLifetime;
                _entries.Add(name, _usage.AddFirst(new Entry(name, result, result.ExpiresAt < maxExpiresAt ? result.ExpiresAt : maxExpiresAt)));
            }
        }

        source?.SetResult(result);
    }

    private void Remove(LinkedListNode<Entry> node)
    {
        _entries.Remove(node.Value.Name);
        _usage.Remove(node);
    }

    private sealed record Entry(string Name, DnssecZoneResult Result, DateTimeOffset ExpiresAt);
}
