using System.Collections.Concurrent;

namespace Meziantou.Framework.WebPlatform.WebAudio.Rendering;

/// <summary>
/// The transforms shared by the contexts, by size. The tables of the small ones are kept; the large ones (up to hundreds of
/// megabytes) are only shared while a node uses them.
/// </summary>
internal sealed class FftCache<T>
    where T : class
{
    /// <summary>The largest size whose tables are kept.</summary>
    private const int MaxKeptSize = 32768;

    private readonly ConcurrentDictionary<int, T> _instances = new();
    private readonly ConcurrentDictionary<int, WeakReference<T>> _largeInstances = new();

    public T GetOrAdd(int size, Func<int, T> create)
    {
        if (size <= MaxKeptSize)
            return _instances.GetOrAdd(size, create);

        if (_largeInstances.TryGetValue(size, out var reference) && reference.TryGetTarget(out var instance))
            return instance;

        instance = create(size);
        _largeInstances[size] = new WeakReference<T>(instance);
        return instance;
    }
}
