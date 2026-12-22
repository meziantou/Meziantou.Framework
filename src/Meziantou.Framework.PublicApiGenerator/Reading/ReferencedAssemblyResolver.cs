using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;

namespace Meziantou.Framework.PublicApiGenerator;

/// <summary>
/// Finds the types declared in the assemblies referenced by the assembly being read. A referenced assembly is looked up next to the assembly being read,
/// then in the load context of the assembly when it is loaded, then in the assemblies of the current runtime. The types that cannot be found are ignored.
/// </summary>
internal sealed class ReferencedAssemblyResolver : IDisposable
{
    private const int MaxForwarderDepth = 8;

    private static readonly Lazy<Dictionary<string, string>> PlatformAssemblies = new(GetPlatformAssemblies);

    private readonly string? _assemblyDirectory;
    private readonly Assembly? _loadedAssembly;
    private readonly Dictionary<string, MetadataModule?> _modules = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<PEReader> _peReaders = [];

    // The metadata of a loaded assembly is only valid while the assembly is alive
    private readonly List<Assembly> _assemblies = [];

    /// <param name="metadataReader">The metadata of the assembly being read.</param>
    /// <param name="assemblyDirectory">The directory of the assembly being read, or <see langword="null"/> when it is unknown.</param>
    /// <param name="loadedAssembly">The assembly being read when it is loaded.</param>
    public ReferencedAssemblyResolver(MetadataReader metadataReader, string? assemblyDirectory, Assembly? loadedAssembly)
    {
        MainModule = new MetadataModule(metadataReader);
        _assemblyDirectory = assemblyDirectory;
        _loadedAssembly = loadedAssembly;
    }

    /// <summary>Gets the metadata of the assembly being read.</summary>
    public MetadataModule MainModule { get; }

    public void Dispose()
    {
        foreach (var peReader in _peReaders)
        {
            peReader.Dispose();
        }

        _peReaders.Clear();
        _modules.Clear();
        _assemblies.Clear();
    }

    /// <summary>Finds the definition of the type a TypeDef or a TypeRef refers to.</summary>
    public (MetadataModule Module, TypeDefinitionHandle Handle)? ResolveTypeDefinition(MetadataModule module, EntityHandle handle)
    {
        switch (handle.Kind)
        {
            case HandleKind.TypeDefinition when !handle.IsNil:
                return (module, (TypeDefinitionHandle)handle);

            case HandleKind.TypeReference when !handle.IsNil:
                {
                    // This checks that the type is not nested in itself
                    var reader = module.Reader;
                    var fullName = MetadataTypeName.GetFullName(reader, handle);

                    // A nested type is declared in the same module as its containing type
                    var typeReference = reader.GetTypeReference((TypeReferenceHandle)handle);
                    while (typeReference.ResolutionScope.Kind == HandleKind.TypeReference)
                    {
                        typeReference = reader.GetTypeReference((TypeReferenceHandle)typeReference.ResolutionScope);
                    }

                    var declaringModule = typeReference.ResolutionScope.Kind switch
                    {
                        HandleKind.AssemblyReference => GetModule(reader.GetString(reader.GetAssemblyReference((AssemblyReferenceHandle)typeReference.ResolutionScope).Name)),
                        HandleKind.ModuleDefinition => module,
                        _ => null,
                    };

                    return FindType(declaringModule, fullName, depth: 0);
                }

            default:
                return null;
        }
    }

    /// <summary>Finds a type using its full name in a referenced assembly, or in the assemblies the type is forwarded to.</summary>
    public (MetadataModule Module, TypeDefinitionHandle Handle)? FindType(string assemblyName, string fullName) => FindType(GetModule(assemblyName), fullName, depth: 0);

    private (MetadataModule Module, TypeDefinitionHandle Handle)? FindType(MetadataModule? module, string fullName, int depth)
    {
        if (module is null || depth > MaxForwarderDepth)
            return null;

        try
        {
            if (module.Types.TryGetValue(fullName, out var handle))
                return (module, handle);

            // The type forwarders of a nested type refer to the type forwarder of its containing type
            var separatorIndex = fullName.IndexOf('+', StringComparison.Ordinal);
            var topLevelTypeName = separatorIndex < 0 ? fullName : fullName[..separatorIndex];
            if (module.TypeForwarders.TryGetValue(topLevelTypeName, out var assemblyName))
                return FindType(GetModule(assemblyName), fullName, depth + 1);
        }
        catch (BadImageFormatException) when (!ReferenceEquals(module, MainModule))
        {
        }

        return null;
    }

    /// <summary>
    /// Gets a value indicating whether an assembly name can be used as a file name. The name comes from metadata, and must not be used to read a file from
    /// another directory. The separators of all the operating systems are rejected, so that the result does not depend on the current one.
    /// </summary>
    internal static bool IsValidFileName(string assemblyName)
    {
        return assemblyName.Length > 0 &&
               assemblyName is not ("." or "..") &&
               !assemblyName.AsSpan().ContainsAny('/', '\\', ':') &&
               !assemblyName.AsSpan().ContainsAnyInRange('\0', '\u001F');
    }

    private MetadataModule? GetModule(string assemblyName)
    {
        if (_modules.TryGetValue(assemblyName, out var module))
            return module;

        if (IsValidFileName(assemblyName))
        {
            if (_assemblyDirectory is not null)
            {
                module = OpenModule(Path.Combine(_assemblyDirectory, assemblyName + ".dll")) ?? OpenModule(Path.Combine(_assemblyDirectory, assemblyName + ".exe"));
            }

            module ??= GetLoadedModule(assemblyName);
            if (module is null && PlatformAssemblies.Value.TryGetValue(assemblyName, out var path))
            {
                module = OpenModule(path);
            }
        }

        _modules.Add(assemblyName, module);
        return module;
    }

    private MetadataModule? GetLoadedModule(string assemblyName)
    {
        if (_loadedAssembly is null || AssemblyLoadContext.GetLoadContext(_loadedAssembly) is not { } loadContext)
            return null;

        Assembly? assembly;
        try
        {
            assembly = loadContext.LoadFromAssemblyName(new AssemblyName { Name = assemblyName });
        }
        catch (Exception ex) when (ex is IOException or BadImageFormatException or ArgumentException)
        {
            return null;
        }

        return TryGetMetadataReader(assembly, out var metadataReader) ? AddModule(metadataReader) : null;

        MetadataModule AddModule(MetadataReader metadataReader)
        {
            _assemblies.Add(assembly);
            return new MetadataModule(metadataReader);
        }
    }

    /// <summary>Gets the metadata of a loaded assembly. The reader can only be used while the assembly is alive.</summary>
    internal static bool TryGetMetadataReader(Assembly assembly, [NotNullWhen(true)] out MetadataReader? metadataReader)
    {
        try
        {
            unsafe
            {
                if (assembly.TryGetRawMetadata(out var blob, out var length))
                {
                    metadataReader = new MetadataReader(blob, length);
                    return true;
                }
            }
        }
        catch (Exception ex) when (ex is NotSupportedException or PlatformNotSupportedException or NotImplementedException)
        {
            // The runtime does not expose the metadata
        }

        metadataReader = null;
        return false;
    }

    private MetadataModule? OpenModule(string path)
    {
        if (!File.Exists(path))
            return null;

        PEReader? peReader = null;
        try
        {
            var stream = File.OpenRead(path);
            try
            {
                peReader = new PEReader(stream);
            }
            catch
            {
                stream.Dispose();
                throw;
            }

            if (peReader.HasMetadata)
            {
                var module = new MetadataModule(MetadataModule.GetMetadataReader(peReader));
                _peReaders.Add(peReader);
                peReader = null;
                return module;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException)
        {
        }
        finally
        {
            peReader?.Dispose();
        }

        return null;
    }

    // The assemblies of the runtime that runs the generator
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
