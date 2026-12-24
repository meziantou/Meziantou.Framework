using System.Diagnostics.CodeAnalysis;

namespace Meziantou.Framework.Geo.Maps.Internals;

/// <summary>A map stored as a folder named after its region: a file per layer, and a <c>metadata.json</c> file.</summary>
internal sealed class FolderMapFormat : MapFormat
{
    public const string MetadataFileName = "metadata.json";

    private const string FlatGeobufExtension = ".fgb";
    private const string GeoJsonExtension = ".geojson";

    private readonly Encoding _encoding;

    public FolderMapFormat(Encoding encoding) => _encoding = encoding;

    public enum Encoding
    {
        FlatGeobuf,
        GeoJson,
    }

    public override string Name => _encoding is Encoding.FlatGeobuf ? "FlatGeobuf" : "GeoJSON";

    private string Extension => _encoding is Encoding.FlatGeobuf ? FlatGeobufExtension : GeoJsonExtension;

    public override string GetPath(string directory, string region)
    {
        ArgumentException.ThrowIfNullOrEmpty(directory);
        ArgumentException.ThrowIfNullOrEmpty(region);
        return Path.Combine(directory, region);
    }

    // A folder is a map of this format when it has a layer in this format: a folder of another format, or an unrelated
    // folder, is not
    public override bool TryGetRegion(string path, [NotNullWhen(true)] out string? region)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (Directory.Exists(path) && Enum.GetValues<MapLayer>().Any(layer => File.Exists(GetLayerPath(path, layer))))
        {
            region = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
            return region.Length > 0;
        }

        region = null;
        return false;
    }

    public override Map Open(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        var region = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        var metadataPath = Path.Combine(path, MetadataFileName);
        MapMetadata metadata;
        try
        {
            metadata = File.Exists(metadataPath) ? ParseMetadata(region, File.ReadAllText(metadataPath)) : new MapMetadata(region);
        }
        catch (FormatException exception)
        {
            throw new FormatException($"The file '{metadataPath}' is not valid.", exception);
        }

        return new FolderMap(this, path, metadata);
    }

    public override void Write(string path, MapMetadata metadata, IReadOnlyDictionary<MapLayer, GeoFeatureCollection> layers)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(metadata);
        ArgumentNullException.ThrowIfNull(layers);

        // The map is written to a temporary folder, then its files replace the ones of the map that was there: a map that
        // cannot be written leaves the previous one unchanged. The temporary folder is in the folder of the map, so that it is
        // on the same volume and that a catalog does not list it
        var exists = Directory.Exists(path);
        var temporaryPath = Path.Combine(path, ".tmp-" + Guid.NewGuid().ToString("N"));
        var newPath = Path.Combine(temporaryPath, "new");
        var previousPath = Path.Combine(temporaryPath, "previous");
        var completed = false;
        try
        {
            Directory.CreateDirectory(newPath);
            Directory.CreateDirectory(previousPath);
            WriteFiles(newPath, metadata, layers);
            ReplaceFiles(path, newPath, previousPath);
            completed = true;
        }
        finally
        {
            // After a failure, the previous folder only has files when they could not be moved back: they are kept
            if (completed || !Directory.Exists(previousPath) || !Directory.EnumerateFileSystemEntries(previousPath).Any())
            {
                TryDeleteDirectory(temporaryPath, recursive: true);
                if (!completed && !exists)
                {
                    TryDeleteDirectory(path, recursive: false);
                }
            }
        }
    }

    private void WriteFiles(string path, MapMetadata metadata, IReadOnlyDictionary<MapLayer, GeoFeatureCollection> layers)
    {
        foreach (var layer in Enum.GetValues<MapLayer>())
        {
            if (!layers.TryGetValue(layer, out var features))
                continue;

            var layerPath = GetLayerPath(path, layer);
            if (_encoding is Encoding.FlatGeobuf)
            {
                Geo.FlatGeobuf.Write(features, layerPath, new FlatGeobufWriterOptions
                {
                    Name = layer.ToString(),
                    Title = (metadata.Name ?? metadata.Region) + " - " + layer,
                    Description = metadata.Attribution,
                });
            }
            else
            {
                using var stream = File.Create(layerPath);
                Geo.GeoJson.Write(features, stream);
            }
        }

        File.WriteAllText(Path.Combine(path, MetadataFileName), FormatMetadata(metadata, layers));
    }

    /// <summary>
    /// Replaces the files of the map of a folder with new ones, or leaves the folder as it was when a file cannot be moved,
    /// such as a layer that another process reads. The other files of the folder are kept.
    /// </summary>
    private static void ReplaceFiles(string path, string newPath, string previousPath)
    {
        var moves = new Stack<(string Source, string Destination)>();
        try
        {
            // The folder formats share the folder and its metadata.json: the layers of the other folder format are removed
            // too, so that the folder holds one map
            string[] names = [MetadataFileName, .. Enum.GetValues<MapLayer>().Select(GetLayerName).SelectMany(name => new[] { name + FlatGeobufExtension, name + GeoJsonExtension })];
            foreach (var name in names)
            {
                var file = Path.Combine(path, name);
                if (File.Exists(file))
                {
                    Move(file, Path.Combine(previousPath, name));
                }
            }

            foreach (var file in Directory.GetFiles(newPath))
            {
                Move(file, Path.Combine(path, Path.GetFileName(file)));
            }
        }
        catch (Exception exception)
        {
            var restored = true;
            while (moves.TryPop(out var move))
            {
                try
                {
                    File.Move(move.Destination, move.Source);
                }
                catch (Exception moveException) when (moveException is IOException or UnauthorizedAccessException)
                {
                    // The other files are still moved back
                    restored = false;
                }
            }

            if (!restored)
                throw new IOException($"The map '{path}' cannot be replaced, and its folder cannot be put back as it was: the previous files that it misses are in '{previousPath}'.", exception);

            throw;
        }

        void Move(string source, string destination)
        {
            File.Move(source, destination);
            moves.Push((source, destination));
        }
    }

    // The map is written, or the error is already known: a temporary file that cannot be deleted changes neither
    private static void TryDeleteDirectory(string path, bool recursive)
    {
        try
        {
            // Windows does not delete a read-only file, such as a layer of the previous map
            if (recursive && Directory.Exists(path))
            {
                foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
                {
                    File.SetAttributes(file, FileAttributes.Normal);
                }
            }

            Directory.Delete(path, recursive);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    public string GetLayerPath(string directory, MapLayer layer) => Path.Combine(directory, GetLayerName(layer) + Extension);

    public IEnumerable<GeoFeature> Read(string path, GeoBounds? bounds)
    {
        if (_encoding is Encoding.FlatGeobuf)
            return Geo.FlatGeobuf.Read(path, new FlatGeobufReaderOptions { Bounds = bounds });

        // GeoJSON has no index: the whole layer is read, and the map keeps the features of the box
        using var stream = File.OpenRead(path);
        return Geo.GeoJson.Read(stream);
    }
}
