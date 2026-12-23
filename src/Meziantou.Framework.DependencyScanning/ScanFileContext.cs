using System.Runtime.InteropServices;
using Meziantou.Framework.DependencyScanning.Internals;

namespace Meziantou.Framework.DependencyScanning;

/// <summary>Provides context information and methods for scanning a file and reporting discovered dependencies.</summary>
[StructLayout(LayoutKind.Auto)]
public readonly struct ScanFileContext : IAsyncDisposable
{
    private readonly ScanFileState _state;
    private readonly DependencyFound _onDependencyFound;
    private readonly ScannerOptions _options;

    internal ScanFileContext(string rootDirectory, string fullPath, bool isDirectoryScan, DependencyFound onDependencyFound, ScannerOptions options, CancellationToken cancellationToken)
    {
        RootDirectory = rootDirectory;
        IsDirectoryScan = isDirectoryScan;
        FullPath = fullPath;
        _onDependencyFound = onDependencyFound;
        _options = options;
        FileSystem = options.FileSystem;
        CancellationToken = cancellationToken;

        _state = new ScanFileState(options.FileSystem, fullPath);
    }

    /// <summary>Gets the root directory of the scan.</summary>
    internal string RootDirectory { get; }

    /// <summary>Gets whether the file was found by the scan of a directory, which is the only one the filters of the options apply to.</summary>
    internal bool IsDirectoryScan { get; }

    internal ScannerOptions Options => _options;

    /// <summary>Gets the full path of the file being scanned.</summary>
    public string FullPath { get; }

    /// <summary>Gets a seekable stream containing the file content. The stream is lazily opened on first access.</summary>
    /// <remarks>
    /// When the file system returns a stream that cannot seek, the content is read into memory. An exception thrown
    /// while opening the file makes the scan skip the file, and is reported to <see cref="ScannerOptions.OnFileScanFailed"/>.
    /// </remarks>
    public Stream Content => _state.GetContent();

    /// <summary>Gets the cancellation token for the scanning operation.</summary>
    public CancellationToken CancellationToken { get; }

    /// <summary>Gets the file system implementation for accessing files.</summary>
    public IFileSystem FileSystem { get; }

    private void UnsafeReportDependency(Dependency dependency)
    {
        try
        {
            _onDependencyFound(dependency);
        }
        catch
        {
            // The exception comes from the caller, not from the file or the scanner, so it must stop the scan
            _state.CallbackFailed = true;
            throw;
        }
    }

    /// <summary>Reports a discovered dependency to the scanning framework.</summary>
    /// <param name="scanner">The scanner that discovered the dependency.</param>
    /// <param name="name">The name of the dependency.</param>
    /// <param name="version">The version of the dependency.</param>
    /// <param name="type">The type of the dependency.</param>
    /// <param name="nameLocation">The location of the dependency name in the source file.</param>
    /// <param name="versionLocation">The location of the dependency version in the source file.</param>
    public void ReportDependency(DependencyScanner scanner, string? name, string? version, DependencyType type, Location? nameLocation, Location? versionLocation)
    {
        ReportDependency(scanner, name, version, type, nameLocation, versionLocation, [], []);
    }

    /// <summary>Reports a discovered dependency with additional tags and metadata to the scanning framework.</summary>
    /// <param name="scanner">The scanner that discovered the dependency.</param>
    /// <param name="name">The name of the dependency.</param>
    /// <param name="version">The version of the dependency.</param>
    /// <param name="type">The type of the dependency.</param>
    /// <param name="nameLocation">The location of the dependency name in the source file.</param>
    /// <param name="versionLocation">The location of the dependency version in the source file.</param>
    /// <param name="tags">Additional tags to associate with the dependency.</param>
    /// <param name="metadata">Additional metadata to associate with the dependency.</param>
    public void ReportDependency(DependencyScanner scanner, string? name, string? version, DependencyType type, Location? nameLocation, Location? versionLocation, ReadOnlySpan<string> tags, ReadOnlySpan<KeyValuePair<string, object?>> metadata)
    {
        ReportDependency(scanner, name, rawVersion: version, resolvedVersion: version, type, nameLocation, rawVersionLocation: versionLocation, resolvedVersionLocation: versionLocation, tags, metadata);
    }

    /// <summary>Reports a discovered dependency whose version may be written with variables or properties.</summary>
    /// <param name="scanner">The scanner that discovered the dependency.</param>
    /// <param name="name">The name of the dependency.</param>
    /// <param name="rawVersion">The version as written where the dependency is declared, such as <c>$(XunitVersion)</c>.</param>
    /// <param name="resolvedVersion">The version once its variables or properties are replaced with their values, or <see langword="null"/> when it cannot be resolved.</param>
    /// <param name="type">The type of the dependency.</param>
    /// <param name="nameLocation">The location of the dependency name in the source file.</param>
    /// <param name="rawVersionLocation">The location of <paramref name="rawVersion"/> where the dependency is declared.</param>
    /// <param name="resolvedVersionLocation">
    /// The location of <paramref name="resolvedVersion"/>: the definition of the property when the version comes from one,
    /// <paramref name="rawVersionLocation"/> when the version is a literal, or <see langword="null"/> when the version cannot
    /// be resolved or is not written in one place.
    /// </param>
    /// <param name="tags">Additional tags to associate with the dependency.</param>
    /// <param name="metadata">Additional metadata to associate with the dependency.</param>
    /// <remarks>
    /// Pass the same location instance for every dependency that uses the same definition, so that the value an update
    /// writes is the value the next update expects.
    /// </remarks>
    /// <exception cref="OperationCanceledException">The scan was canceled.</exception>
    public void ReportDependency(DependencyScanner scanner, string? name, string? rawVersion, string? resolvedVersion, DependencyType type, Location? nameLocation, Location? rawVersionLocation, Location? resolvedVersionLocation, ReadOnlySpan<string> tags, ReadOnlySpan<KeyValuePair<string, object?>> metadata)
    {
        // A scanner can report a lot of dependencies after it parsed the file, and this is the only call they all make
        CancellationToken.ThrowIfCancellationRequested();

        if (!ShouldReportDependency(scanner, type))
            return;

        _state.Locations.Add(nameLocation);
        _state.Locations.Add(rawVersionLocation);
        _state.Locations.Add(resolvedVersionLocation);

        var dep = new Dependency(name, rawVersion, resolvedVersion, type, nameLocation, rawVersionLocation, resolvedVersionLocation);
        if (scanner.GetType().FullName is { } fullTypeName)
        {
            dep.Tags.Add(fullTypeName);
        }
        foreach (var tag in tags)
        {
            dep.Tags.Add(tag);
        }

        foreach (var (key, value) in metadata)
        {
            _state.Locations.Add(value as Location);
            dep.Metadata[key] = value;
        }

        UnsafeReportDependency(dep);
    }

    /// <summary>Makes a location that is not reported follow the updates of the reported ones.</summary>
    internal void TrackLocation(Location location)
    {
        _state.Locations.Add(location);
    }

    private bool ShouldReportDependency(DependencyScanner scanner, DependencyType type)
    {
        if (!scanner.IsDependencyTypeSupported(type))
            throw new InvalidOperationException($"The scanner '{scanner.GetType().FullName}' does not support dependencies of type '{type}'. Supported types are: {string.Join(", ", scanner.SupportedDependencyTypes ?? [])}");

        if (_options.IncludedDependencyTypes.Count > 0 && !_options.IncludedDependencyTypes.Contains(type))
            return false;

        if (_options.ExcludedDependencyTypes.Contains(type))
            return false;

        return true;
    }

    /// <summary>Reports that the file is not valid, without skipping the other scanners that read it.</summary>
    /// <remarks>Several scanners can read the same file, which is reported once.</remarks>
    internal void ReportInvalidFile(Exception exception)
    {
        if (_state.InvalidFileReported)
            return;

        _state.InvalidFileReported = true;
        try
        {
            _options.OnFileScanFailed?.Invoke(FullPath, exception);
        }
        catch
        {
            // The exception comes from the caller, so it must stop the scan
            _state.CallbackFailed = true;
            throw;
        }
    }

    internal void ResetStream()
    {
        _state.ResetContent();
    }

    /// <summary>Determines whether an exception thrown while scanning the file only means that the file must be skipped.</summary>
    /// <remarks>Cancellation of the scan and an exception thrown by a callback stop the whole scan instead.</remarks>
    internal bool IsFileScanFailure(Exception exception)
    {
        if (exception is OperationCanceledException && CancellationToken.IsCancellationRequested)
            return false;

        return !_state.CallbackFailed;
    }

    public ValueTask DisposeAsync()
    {
        return _state.DisposeAsync();
    }
}
