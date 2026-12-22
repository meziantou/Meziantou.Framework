namespace Meziantou.Framework.Email.Internals;

/// <summary>Counts the changes of the objects a cached result was computed from: the result is valid while the version is the same.</summary>
internal sealed class ChangeTracker
{
    private int _version;

    public int Version => Volatile.Read(ref _version);

    public void Invalidate() => Interlocked.Increment(ref _version);

    /// <summary>Sets the tracker of an object, or returns <see langword="false"/> when the object already has another one: a result computed from it cannot be cached.</summary>
    public bool TryAttach(ref ChangeTracker? tracker) => (Interlocked.CompareExchange(ref tracker, this, comparand: null) ?? this) == this;
}
