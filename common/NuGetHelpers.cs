using System.Collections.Concurrent;
using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using Meziantou.Framework;
using Microsoft.CodeAnalysis;

namespace TestUtilities;

public static class NuGetHelpers
{
    private static readonly ConcurrentDictionary<string, Lazy<Task<string[]>>> NuGetPackagesCache = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, Lazy<Task<MetadataReference[]>>> MetadataReferencesCache = new(StringComparer.Ordinal);

    /// <summary>
    /// Returns the same <see cref="MetadataReference"/> instances for the same package, so Roslyn reuses the metadata and
    /// the assembly symbols across the compilations that use them.
    /// </summary>
    [SuppressMessage("Performance", "MA0106:Avoid closure by using an overload with the 'factoryArgument' parameter", Justification = "Not important in tests")]
    public static async Task<MetadataReference[]> GetNuGetMetadataReferences(string packageName, string version, params string[] paths)
    {
        var key = GetCacheKey(packageName, version, paths);
        var task = MetadataReferencesCache.GetOrAdd(key, _ => new Lazy<Task<MetadataReference[]>>(CreateReferences));
        return await task.Value.ConfigureAwait(false);

        async Task<MetadataReference[]> CreateReferences()
        {
            var dlls = await GetNuGetReferences(packageName, version, paths).ConfigureAwait(false);
            return [.. dlls.Select(path => MetadataReference.CreateFromFile(path))];
        }
    }

    [SuppressMessage("Performance", "MA0106:Avoid closure by using an overload with the 'factoryArgument' parameter", Justification = "Not important in tests")]
    public static async Task<string[]> GetNuGetReferences(string packageName, string version, params string[] paths)
    {
        var key = GetCacheKey(packageName, version, paths);
        var task = NuGetPackagesCache.GetOrAdd(key, _ => new Lazy<Task<string[]>>(Download));
        return await task.Value.ConfigureAwait(false);

        async Task<string[]> Download()
        {
            var cacheFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Meziantou.FrameworkTests", "ref", key);
            bool IsCacheValid() => Directory.Exists(cacheFolder) && Directory.EnumerateFileSystemEntries(cacheFolder).Any();

            if (!IsCacheValid())
            {
                var cacheDirectory = Path.GetDirectoryName(cacheFolder) ?? throw new InvalidOperationException("Cannot determine cache directory path");
                Directory.CreateDirectory(cacheDirectory);
                var tempFolder = Path.Combine(cacheDirectory, Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(tempFolder);

                async Task<Stream> GetStream()
                {
                    try
                    {
                        TestContext.Current.TestOutputHelper?.WriteLine("Downloading NuGet package {0}@{1} to {2}", packageName, version, tempFolder);
                        return await Retry(() => SharedHttpClient.InstanceWithAutoRedirect.GetStreamAsync(new Uri($"https://www.nuget.org/api/v2/package/{packageName}/{version}"), XunitCancellationToken)).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        throw new InvalidOperationException($"Cannot download NuGet package {packageName}@{version}", ex);
                    }
                }

                await using var stream = await GetStream().ConfigureAwait(false);
                using var zip = new ZipArchive(stream, ZipArchiveMode.Read);

                foreach (var entry in zip.Entries.Where(file => paths.Any(path => file.FullName.StartsWith(path, StringComparison.Ordinal))))
                {
                    await entry.ExtractToFileAsync(Path.Combine(tempFolder, entry.Name), overwrite: true);
                }

                try
                {
                    Directory.Move(tempFolder, cacheFolder);
                }
                catch (Exception ex)
                {
                    if (!IsCacheValid())
                    {
                        throw new InvalidOperationException("Cannot download NuGet package " + packageName + "@" + version, ex);
                    }
                }
            }

            var dlls = Directory.GetFiles(cacheFolder, "*.dll");

            // Filter invalid .NET assembly
            var result = new List<string>();
            foreach (var dll in dlls)
            {
                if (Path.GetFileName(dll) is "System.EnterpriseServices.Wrapper.dll")
                    continue;

                try
                {
                    await using var stream = File.OpenRead(dll);
                    using var peFile = new PEReader(stream);
                    var metadataReader = peFile.GetMetadataReader();
                    result.Add(dll);
                }
                catch
                {
                }
            }

            if (result is [])
                throw new InvalidOperationException("No valid assembly found in the NuGet package");

            return [.. result];
        }
    }

    private static string GetCacheKey(string packageName, string version, string[] paths)
    {
        var bytes = Encoding.UTF8.GetBytes(packageName + '@' + version + ':' + string.Join(',', paths));
        var hash = SHA256.HashData(bytes);
        return Convert.ToBase64String(hash).Replace('/', '_');
    }
}
