using System.Collections.Concurrent;
using System.Reflection.Metadata;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Assertions.Architecture.Reading;

// Finds the definition of the types the assemblies of the architecture refer to, in the architecture or in the referenced assemblies.
// The referenced assemblies are searched in the folders of the assemblies of the architecture, in the additional folders,
// then in the assemblies of the running framework, and their type forwarders are followed.
internal sealed class AssemblyResolver
{
    private const int MaxForwarderDepth = 8;

    private static readonly Lazy<Dictionary<string, string>> PlatformAssemblies = new(GetPlatformAssemblies);

    private readonly Dictionary<string, List<AssemblyImage>> _architectureImages = new(StringComparer.OrdinalIgnoreCase);
    private readonly IReadOnlyList<AssemblyImage> _architectureImageList;
    private readonly IReadOnlyList<string> _searchDirectories;
    private readonly ConcurrentDictionary<string, Lazy<AssemblyImage?>> _referencedImages = new(StringComparer.OrdinalIgnoreCase);

    public AssemblyResolver(IReadOnlyList<AssemblyImage> architectureImages, IEnumerable<string> searchDirectories)
    {
        _architectureImageList = architectureImages;
        foreach (var image in architectureImages)
        {
            ref var images = ref CollectionsMarshal.GetValueRefOrAddDefault(_architectureImages, image.Name, out _);
            (images ??= []).Add(image);
        }

        var directories = new List<string>();
        foreach (var image in architectureImages)
        {
            if (Path.GetDirectoryName(image.FilePath) is { Length: > 0 } directory && !directories.Contains(directory, StringComparer.Ordinal))
            {
                directories.Add(directory);
            }
        }

        foreach (var directory in searchDirectories)
        {
            if (!directories.Contains(directory, StringComparer.Ordinal))
            {
                directories.Add(directory);
            }
        }

        _searchDirectories = directories;
    }

    // The assemblies of the architecture a reference can refer to, from the most likely to the least likely. At run time, the assembly next to the one
    // that references it is loaded; otherwise, the assembly that has the referenced version is the best candidate.
    public IReadOnlyList<AssemblyImage> GetArchitectureAssemblies(string name, TypeReferenceOrigin origin)
    {
        if (!_architectureImages.TryGetValue(name, out var images))
            return [];

        return images.Count == 1 ? images : [.. images.OrderBy(image => GetReferenceRank(image, origin))];
    }

    // The assemblies of the architecture a reference refers to: several ones when nothing tells them apart
    public IReadOnlyList<AssemblyImage> GetBestArchitectureAssemblies(string name, TypeReferenceOrigin origin)
    {
        var images = GetArchitectureAssemblies(name, origin);
        return images.Count < 2 ? images : [.. images.TakeWhile(image => GetReferenceRank(image, origin) == GetReferenceRank(images[0], origin))];
    }

    public ResolvedTypeDefinition? Resolve(AssemblyImage image, EntityHandle handle)
    {
        var reader = image.Reader;
        handle = MetadataNames.GetNamedTypeHandle(reader, handle);
        switch (handle.Kind)
        {
            case HandleKind.TypeDefinition:
                return new ResolvedTypeDefinition(image, (TypeDefinitionHandle)handle);

            case HandleKind.TypeReference:
                {
                    var fullName = MetadataNames.GetFullName(reader, handle);

                    // A nested type is declared in the same module as its containing type
                    var typeReference = reader.GetTypeReference((TypeReferenceHandle)handle);
                    while (typeReference.ResolutionScope.Kind == HandleKind.TypeReference)
                    {
                        typeReference = reader.GetTypeReference((TypeReferenceHandle)typeReference.ResolutionScope);
                    }

                    switch (typeReference.ResolutionScope.Kind)
                    {
                        case HandleKind.AssemblyReference:
                            var assembly = reader.GetAssemblyReference((AssemblyReferenceHandle)typeReference.ResolutionScope);
                            return FindType(reader.GetString(assembly.Name), fullName, new TypeReferenceOrigin(image, assembly.Version));

                        case HandleKind.ModuleDefinition or HandleKind.ModuleReference:
                            return FindType(image, fullName, depth: 0);

                        default:
                            return FindType(assemblyName: null, fullName, origin: default);
                    }
                }

            default:
                return null;
        }
    }

    public ResolvedTypeDefinition? FindType(TypeReference type) => FindType(type.AssemblyName, type.FullName, type.Origin);

    // Finds a type by its metadata name. When the assembly is unknown or cannot be found, the assemblies of the architecture are searched.
    private ResolvedTypeDefinition? FindType(string? assemblyName, string fullName, TypeReferenceOrigin origin)
    {
        if (origin is { IsSameAssembly: true, Image: { } sameImage } && FindType(sameImage, fullName, depth: 0) is { } sameAssemblyResult)
            return sameAssemblyResult;

        if (assemblyName is not null && FindTypeInAssembly(assemblyName, fullName, origin, depth: 0) is { } result)
            return result;

        foreach (var architectureImage in _architectureImageList)
        {
            if (architectureImage.TryGetType(fullName, out var handle))
                return new ResolvedTypeDefinition(architectureImage, handle);
        }

        return null;
    }

    private ResolvedTypeDefinition? FindTypeInAssembly(string assemblyName, string fullName, TypeReferenceOrigin origin, int depth)
    {
        var images = GetArchitectureAssemblies(assemblyName, origin);
        if (images.Count == 0)
            return FindType(_referencedImages.GetOrAdd(assemblyName, name => new Lazy<AssemblyImage?>(() => OpenReferencedAssembly(name))).Value, fullName, depth);

        foreach (var image in images)
        {
            if (FindType(image, fullName, depth) is { } result)
                return result;
        }

        return null;
    }

    private ResolvedTypeDefinition? FindType(AssemblyImage? image, string fullName, int depth)
    {
        if (image is null || depth > MaxForwarderDepth)
            return null;

        if (image.TryGetType(fullName, out var handle))
            return new ResolvedTypeDefinition(image, handle);

        // The type forwarders of a nested type are the ones of its containing type
        var separatorIndex = fullName.IndexOf('+', StringComparison.Ordinal);
        var topLevelTypeName = separatorIndex < 0 ? fullName : fullName[..separatorIndex];
        if (image.GetForwardedAssembly(topLevelTypeName) is { IsNil: false } assemblyHandle)
        {
            var assembly = image.Reader.GetAssemblyReference(assemblyHandle);
            return FindTypeInAssembly(image.Reader.GetString(assembly.Name), fullName, new TypeReferenceOrigin(image, assembly.Version), depth + 1);
        }

        return null;
    }

    private static int GetReferenceRank(AssemblyImage image, TypeReferenceOrigin origin)
    {
        var isInSameDirectory = image.FilePath is not null && origin.Image?.FilePath is not null
            && string.Equals(Path.GetDirectoryName(image.FilePath), Path.GetDirectoryName(origin.Image.FilePath), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        return (isInSameDirectory ? 0 : 2) + (image.Version == origin.Version ? 0 : 1);
    }

    private AssemblyImage? OpenReferencedAssembly(string name)
    {
        foreach (var directory in _searchDirectories)
        {
            var image = AssemblyImage.TryOpenMetadataOnly(Path.Combine(directory, name + ".dll")) ?? AssemblyImage.TryOpenMetadataOnly(Path.Combine(directory, name + ".exe"));
            if (image is not null)
                return image;
        }

        if (PlatformAssemblies.Value.TryGetValue(name, out var path))
            return AssemblyImage.TryOpenMetadataOnly(path);

        return null;
    }

    // The assemblies of the running framework
    private static Dictionary<string, string> GetPlatformAssemblies()
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string platformAssemblies)
        {
            foreach (var path in platformAssemblies.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                result.TryAdd(Path.GetFileNameWithoutExtension(path), path);
            }
        }

        return result;
    }
}
