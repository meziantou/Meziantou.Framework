using System.Runtime.InteropServices;

namespace Meziantou.Framework.Email.Internals;

/// <summary>An index of the components of a calendar by a value of their properties, such as the time zones by <c>TZID</c>. It is computed again when the components or the properties it reads change, except for the components added at the end, which it adds.</summary>
/// <typeparam name="T">The type of the components.</typeparam>
/// <param name="components">The components of the calendar.</param>
/// <param name="propertyNames">The properties <paramref name="getKey"/> reads.</param>
/// <param name="getKey">Returns the value of a component, or <see langword="null"/> when the component is not in the index.</param>
internal sealed class ComponentIndex<T>(TrackedList<CalendarComponent> components, string[] propertyNames, Func<T, string?> getKey)
    where T : CalendarComponent
{
    private readonly Lock _lock = new();
    private readonly ChangeTracker _tracker = new();
    private readonly Dictionary<string, List<T>> _items = new(StringComparer.Ordinal);
    private bool _isTracked = true;
    private int _count;
    private int _version;
    private int _componentsVersion;
    private int _propertiesVersion;

    /// <summary>Returns the components of a value, in their order in the calendar.</summary>
    public IReadOnlyList<T> Find(string key)
    {
        lock (_lock)
        {
            Update();
            return _items.TryGetValue(key, out var result) ? [.. result] : [];
        }
    }

    /// <summary>Returns the first component of a value, or <see langword="null"/>.</summary>
    public T? FindFirst(string key)
    {
        lock (_lock)
        {
            Update();
            return _items.TryGetValue(key, out var result) ? result[0] : null;
        }
    }

    /// <summary>Gets a number that changes when the index changes, or <see langword="null"/> when the changes of the components are not known.</summary>
    public int? GetVersion()
    {
        lock (_lock)
        {
            Update();
            return _isTracked ? _version : null;
        }
    }

    private void Update()
    {
        if (!_isTracked || _componentsVersion != components.Version || _propertiesVersion != _tracker.Version)
        {
            _items.Clear();
            _version++;
            _isTracked = true;
            _count = 0;
            _componentsVersion = components.Version;
            _propertiesVersion = _tracker.Version;
        }

        for (; _count < components.Count; _count++)
        {
            if (components[_count] is T component)
            {
                _version++;
                Add(component);
            }
        }
    }

    private void Add(T component)
    {
        _isTracked &= component.PropertyList.TryAttach(_tracker);
        foreach (var property in component.Properties)
        {
            if (propertyNames.Contains(property.Name, StringComparer.Ordinal))
            {
                _isTracked &= property.TryAttach(_tracker);
            }
        }

        if (getKey(component) is { } key)
        {
            ref var list = ref CollectionsMarshal.GetValueRefOrAddDefault(_items, key, out _);
            (list ??= []).Add(component);
        }
    }
}
