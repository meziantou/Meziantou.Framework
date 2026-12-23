namespace Meziantou.Framework.DependencyScanning.Internals;

/// <summary>The locations reported by the scan of a file, so that each one follows the shifts the updates of the other ones cause.</summary>
/// <remarks>Several dependencies can share a line or a value, such as the frameworks of <c>TargetFrameworks</c>, so updating one of them moves the ones after it.</remarks>
internal sealed class LocationGroup
{
    private readonly Lock _lock = new();
    private readonly List<Location> _locations = [];

    public void Add(Location? location)
    {
        if (location is not null && location.TryJoinGroup(this))
        {
            lock (_lock)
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
