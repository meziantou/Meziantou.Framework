namespace Meziantou.Framework.DependencyScanning;

/// <summary>Represents the location of a dependency value in a source file, providing the ability to update the value in place.</summary>
/// <remarks>
/// A location remembers the value it holds: the value reported with it when the dependency was scanned, then the
/// last value it wrote. An update checks that the file still holds that value before writing, even when no expected
/// value is given, so a file modified since the scan is never overwritten blindly.
/// </remarks>
public abstract class Location
{
    private string? _currentValue;
    private Internals.LocationSiblings? _siblings;
    private Internals.LocationGroup? _group;

    protected IFileSystem FileSystem { get; }

    internal IFileSystem LocationFileSystem => FileSystem;

    protected Location(IFileSystem fileSystem, string filePath)
    {
        FileSystem = fileSystem;
        FilePath = filePath;
    }

    /// <summary>Gets the path of the file containing the dependency.</summary>
    public string FilePath { get; }

    /// <summary>Gets a value indicating whether this location can be updated.</summary>
    public abstract bool IsUpdatable { get; }

    /// <summary>Gets the value the location holds: the value it was scanned with, or the last value it wrote. <see langword="null"/> when it is unknown.</summary>
    internal string? CurrentValue => Volatile.Read(ref _currentValue);

    /// <summary>Gets whether this location is the one that tracks the written value, rather than <see cref="UpdateAsync(string?, string, CancellationToken)"/>.</summary>
    private protected virtual bool TracksWrittenValue => false;

    /// <summary>Records the value found at this location during the scan, unless one is already known.</summary>
    internal void InitializeCurrentValue(string? value)
    {
        if (value is not null)
        {
            Interlocked.CompareExchange(ref _currentValue, value, comparand: null);
        }
    }

    /// <summary>Links this location to another location of its dependency, so that it follows the shifts an update of the other one causes, and is only updated when the other one still holds its value.</summary>
    /// <remarks>A location shared by several dependencies, such as the definition of a property, has a sibling for each of them.</remarks>
    internal void LinkSibling(Location sibling)
    {
        if (ReferenceEquals(sibling, this))
            return;

        var siblings = Volatile.Read(ref _siblings);
        if (siblings is null)
        {
            var newSiblings = new Internals.LocationSiblings();
            siblings = Interlocked.CompareExchange(ref _siblings, newSiblings, comparand: null) ?? newSiblings;
        }

        siblings.Add(sibling);
    }

    internal Location[] GetSiblings() => Volatile.Read(ref _siblings)?.GetLocations() ?? [];

    /// <summary>Records the group of the locations reported by the same scan of a file. Returns <see langword="false"/> when the location already has a group, or never moves.</summary>
    internal bool TryJoinGroup(Internals.LocationGroup group)
    {
        return TracksWrittenValue && Interlocked.CompareExchange(ref _group, group, comparand: null) is null;
    }

    /// <summary>Tells the other locations of the file that this location replaced <paramref name="oldValue"/> at <paramref name="start"/> with <paramref name="newValue"/>.</summary>
    /// <remarks>Several locations often share a line or a value, such as the name and the version of <c>FROM node:18</c>, so updating the first one moves the ones after it.</remarks>
    private protected void NotifyValueReplaced(int start, string oldValue, string newValue)
    {
        var group = Volatile.Read(ref _group);
        if (group is not null)
        {
            foreach (var location in group.GetLocations())
            {
                if (!ReferenceEquals(location, this))
                {
                    location.OnValueReplaced(this, start, oldValue, newValue);
                }
            }
        }

        foreach (var sibling in GetSiblings())
        {
            if (group is null || Volatile.Read(ref sibling._group) != group)
            {
                sibling.OnValueReplaced(this, start, oldValue, newValue);
            }
        }
    }

    /// <summary>Moves this location when another location replaced a value before it, in the same line or value, or records the new value when the other location is at the same place.</summary>
    private protected virtual void OnValueReplaced(Location other, int start, string oldValue, string newValue)
    {
    }

    /// <summary>
    /// Records the value another location wrote at the place of this one. Several dependencies can be read from the same text, such as
    /// the ones of the <c>Version</c> and <c>VersionOverride</c> of a package, which have the same name.
    /// </summary>
    /// <returns><see langword="false"/> when this location does not hold the replaced value.</returns>
    private protected bool TryFollowValue(int start, int replacedStart, string oldValue, string newValue)
    {
        if (start != replacedStart || !string.Equals(CurrentValue, oldValue, StringComparison.Ordinal))
            return false;

        SetCurrentValue(newValue);
        return true;
    }

    /// <summary>Checks that the other locations of the dependency still hold their values, before this location is updated.</summary>
    /// <remarks>
    /// A location is a line and a column, or a path made of indexes. When the file changed since the scan, it can be the
    /// location of another dependency that has the same version, and only the name tells them apart.
    /// </remarks>
    /// <param name="holdsValue">Determines whether a location of the updated file holds a value. It returns <see langword="true"/> when it cannot tell.</param>
    private protected void EnsureSiblingsHoldTheirValues(Func<Location, string, bool> holdsValue)
    {
        foreach (var sibling in GetSiblings())
        {
            if (sibling.CurrentValue is { } value && string.Equals(sibling.FilePath, FilePath, StringComparison.Ordinal) && !holdsValue(sibling, value))
                throw new DependencyScannerException($"The value '{value}' of the dependency was not found at the recorded location '{sibling}'. The file was probably modified since last scan.");
        }
    }

    /// <summary>Records the value written at this location, so that the next update expects it.</summary>
    private protected void SetCurrentValue(string value)
    {
        Volatile.Write(ref _currentValue, value);
    }

    /// <summary>Updates the value at this location in the source file.</summary>
    /// <param name="oldValue">
    /// The expected current value, used for validation. When <see langword="null"/>, the value the location holds is
    /// expected: the value reported by the scan, or the last value written through this location.
    /// </param>
    /// <param name="newValue">The new value to write.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <exception cref="InvalidOperationException">Thrown when the location is not updatable.</exception>
    /// <exception cref="ArgumentException">The file cannot hold <paramref name="newValue"/>, such as a line break in a line of text, or a control character in an XML file.</exception>
    /// <exception cref="DependencyScannerException">The file does not hold the expected value at this location anymore.</exception>
    public async Task UpdateAsync(string? oldValue, string newValue, CancellationToken cancellationToken = default)
    {
        EnsureUpdatable();
        await UpdateCoreAsync(oldValue ?? CurrentValue, newValue, cancellationToken).ConfigureAwait(false);
        if (!TracksWrittenValue)
        {
            SetCurrentValue(newValue);
        }
    }

    /// <summary>Updates the value at this location in the source file, after checking that it still holds the value the location holds.</summary>
    /// <param name="newValue">The new value to write.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <exception cref="InvalidOperationException">Thrown when the location is not updatable.</exception>
    /// <exception cref="ArgumentException">The file cannot hold <paramref name="newValue"/>, such as a line break in a line of text, or a control character in an XML file.</exception>
    /// <exception cref="DependencyScannerException">The file does not hold the expected value at this location anymore.</exception>
    public Task UpdateAsync(string newValue, CancellationToken cancellationToken = default)
    {
        return UpdateAsync(oldValue: null, newValue, cancellationToken);
    }

    /// <summary>When overridden in a derived class, performs the actual update operation.</summary>
    /// <param name="oldValue">
    /// The expected current value, used for validation. It is <see langword="null"/> only when the caller gave no
    /// expected value and the location does not know the value it holds.
    /// </param>
    /// <param name="newValue">The new value to write.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    protected internal abstract Task UpdateCoreAsync(string? oldValue, string newValue, CancellationToken cancellationToken);

    /// <summary>Gets whether the file system can write the file, which it cannot when the file was scanned from in-memory content.</summary>
    private protected bool CanWriteFile => FileSystem is not Internals.SingleFileInMemoryFileSystem;

    private void EnsureUpdatable()
    {
        if (!IsUpdatable)
            throw new InvalidOperationException("Location is not updatable");
    }
}
