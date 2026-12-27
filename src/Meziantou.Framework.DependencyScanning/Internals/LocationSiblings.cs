namespace Meziantou.Framework.DependencyScanning.Internals;

/// <summary>The other locations of the dependencies that use a location, in the order they were added.</summary>
/// <remarks>Most locations have one or two siblings, but the definition of a property has one for each reference in the file.</remarks>
internal sealed class LocationSiblings
{
    private const int MaxSearchedSiblings = 8;

    private readonly Lock _lock = new();
    private readonly List<Location> _locations = [];

    // Only created when there are too many locations to search the list
    private HashSet<Location>? _set;

    public void Add(Location location)
    {
        lock (_lock)
        {
            if (_set is null && _locations.Count >= MaxSearchedSiblings)
            {
                _set = new HashSet<Location>(_locations, ReferenceEqualityComparer.Instance);
            }

            if (_set is null ? !_locations.Contains(location, ReferenceEqualityComparer.Instance) : _set.Add(location))
            {
                _locations.Add(location);
            }
        }
    }

    public Location[] GetLocations()
    {
        lock (_lock)
        {
            return [.. _locations];
        }
    }
}
