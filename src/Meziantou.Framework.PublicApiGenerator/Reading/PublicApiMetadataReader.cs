using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace Meziantou.Framework.PublicApiGenerator;

/// <summary>Reads the public API of an assembly from its metadata, without loading it.</summary>
internal sealed partial class PublicApiMetadataReader
{
    internal const string MemorySafetyRulesAttributeFullName = "System.Runtime.CompilerServices.MemorySafetyRulesAttribute";
    internal const string RequiresUnsafeAttributeFullName = "System.Diagnostics.CodeAnalysis.RequiresUnsafeAttribute";
    private const string ClosedAttributeFullName = "System.Runtime.CompilerServices.ClosedAttribute";
    private const string IsClosedTypeAttributeFullName = "System.Runtime.CompilerServices.IsClosedTypeAttribute";
    private const string UnionAttributeFullName = "System.Runtime.CompilerServices.UnionAttribute";
    internal const string IUnionInterfaceFullName = "System.Runtime.CompilerServices.IUnion";
    private const GenericParameterAttributes AllowByRefLikeGenericParameterConstraint = (GenericParameterAttributes)0x20;

    private readonly PEReader? _peReader;
    private readonly MetadataReader _metadataReader;
    private readonly PublicApiReadOptions _options;
    private readonly bool _includeInternalSymbols;
    private readonly RawTypeProvider _typeProvider;
    private readonly ReferencedAssemblyResolver _assemblyResolver;
    private readonly InheritedMemberResolver _inheritedMemberResolver;
    private readonly CustomAttributeDecoder _customAttributeDecoder;
    private readonly Guid _moduleVersionId;
    private readonly string _moduleName;
    private readonly string? _assemblyName;
    private readonly string? _coreLibraryName;
    private readonly bool _usesUpdatedMemorySafetyRules;
    private readonly Dictionary<TypeDefinitionHandle, bool> _isValueTypeDefinitionCache = [];
    private readonly Dictionary<string, TypeDefinitionHandle> _typeDefinitionsByFullName = new(StringComparer.Ordinal);
    private readonly Dictionary<(string? AssemblyName, string FullName), EnumMetadata?> _enums = [];

    // The full names of the TypeDef and TypeRef rows, indexed by row number. Attributes are matched by the full name of their type,
    // so the same names are requested for every symbol.
    private readonly string?[] _typeDefinitionFullNames;
    private readonly string?[] _typeReferenceFullNames;

    // The NullableContextAttribute value that applies to the members of each TypeDef row, or -1 when it is not computed yet
    private readonly short[] _typeNullableContextFlags;

    private PublicApiMetadataReader(ReferencedAssemblyResolver assemblyResolver, PEReader? peReader, PublicApiReadOptions options)
    {
        _peReader = peReader;
        _assemblyResolver = assemblyResolver;
        _metadataReader = assemblyResolver.MainModule.Reader;
        _typeDefinitionFullNames = new string?[_metadataReader.TypeDefinitions.Count + 1];
        _typeReferenceFullNames = new string?[_metadataReader.TypeReferences.Count + 1];
        _typeNullableContextFlags = new short[_metadataReader.TypeDefinitions.Count + 1];
        _typeNullableContextFlags.AsSpan().Fill(-1);
        _options = options;
        _includeInternalSymbols = options.IncludeInternalSymbols;

        var moduleDefinition = _metadataReader.GetModuleDefinition();
        _moduleVersionId = _metadataReader.GetGuid(moduleDefinition.Mvid);
        _moduleName = _metadataReader.GetString(moduleDefinition.Name);
        _assemblyName = _metadataReader.IsAssembly ? _metadataReader.GetString(_metadataReader.GetAssemblyDefinition().Name) : null;
        _usesUpdatedMemorySafetyRules = HasAttribute(moduleDefinition.GetCustomAttributes(), MemorySafetyRulesAttributeFullName);

        foreach (var typeDefinitionHandle in _metadataReader.TypeDefinitions)
        {
            // The first definition wins, which is what the previous linear scans did
            _typeDefinitionsByFullName.TryAdd(GetTypeDefinitionFullName(typeDefinitionHandle), typeDefinitionHandle);
        }

        _coreLibraryName = GetCoreLibraryName();
        _typeProvider = new RawTypeProvider(_assemblyName ?? _moduleName, _coreLibraryName, IsValueTypeDefinition);
        _customAttributeDecoder = new CustomAttributeDecoder(_metadataReader, _typeProvider, SignatureValidator, GetUnderlyingEnumType);
        _inheritedMemberResolver = new InheritedMemberResolver(assemblyResolver, _includeInternalSymbols);
    }

    private SignatureValidator SignatureValidator => _assemblyResolver.MainModule.SignatureValidator;

    /// <summary>Reads an assembly from its image.</summary>
    /// <param name="peReader">The image of the assembly.</param>
    /// <param name="options">The options of the reader.</param>
    /// <param name="assemblyDirectory">The directory of the assembly, used to find the assemblies it references.</param>
    /// <exception cref="BadImageFormatException">The metadata of the assembly is not valid.</exception>
    public static PublicApiAssembly Read(PEReader peReader, PublicApiReadOptions? options, string? assemblyDirectory = null)
    {
        return Read(MetadataModule.GetMetadataReader(peReader), peReader, options, assemblyDirectory, loadedAssembly: null);
    }

    /// <summary>Reads a loaded assembly from its metadata in memory.</summary>
    /// <param name="metadataReader">The metadata of the assembly.</param>
    /// <param name="options">The options of the reader.</param>
    /// <param name="assemblyDirectory">The directory of the assembly, used to find the assemblies it references.</param>
    /// <param name="loadedAssembly">The loaded assembly. The assemblies it references are also searched in its load context.</param>
    /// <exception cref="BadImageFormatException">The metadata of the assembly is not valid.</exception>
    public static PublicApiAssembly Read(MetadataReader metadataReader, PublicApiReadOptions? options, string? assemblyDirectory, Assembly loadedAssembly)
    {
        return Read(metadataReader, peReader: null, options, assemblyDirectory, loadedAssembly);
    }

    private static PublicApiAssembly Read(MetadataReader metadataReader, PEReader? peReader, PublicApiReadOptions? options, string? assemblyDirectory, Assembly? loadedAssembly)
    {
        using var assemblyResolver = new ReferencedAssemblyResolver(metadataReader, assemblyDirectory, loadedAssembly);
        return new PublicApiMetadataReader(assemblyResolver, peReader, options ?? new PublicApiReadOptions()).ReadAssembly();
    }

    private PublicApiAssembly ReadAssembly()
    {
        var types = new List<PublicApiType>();
        foreach (var typeDefinitionHandle in _metadataReader.TypeDefinitions)
        {
            var typeDefinition = _metadataReader.GetTypeDefinition(typeDefinitionHandle);
            if (!typeDefinition.GetDeclaringType().IsNil)
                continue;

            if (!IsVisibleTopLevelType(typeDefinition))
                continue;

            if (string.Equals(_metadataReader.GetString(typeDefinition.Name), "<Module>", StringComparison.Ordinal))
                continue;

            var namespaceName = typeDefinition.Namespace.IsNil ? string.Empty : _metadataReader.GetString(typeDefinition.Namespace);
            types.Add(ReadType(typeDefinitionHandle, typeDefinition, namespaceName, declaringTypeGenericParameterCount: 0));
        }

        var orderedTypes = types
            .OrderBy(static type => type.Namespace, StringComparer.Ordinal)
            .ThenBy(static type => type.FullName, StringComparer.Ordinal)
            .ToImmutableArray();

        var moduleDefinition = _metadataReader.GetModuleDefinition();
        var (pdbReferences, hasEmbeddedPdb) = ReadDebugDirectory();
        var module = new PublicApiModule(_moduleName, _moduleVersionId, ReadAttributes(moduleDefinition.GetCustomAttributes()), pdbReferences, hasEmbeddedPdb);

        string name;
        Version version;
        string? cultureName = null;
        string? publicKeyToken = null;
        ImmutableArray<PublicApiAttribute> attributes;
        if (_metadataReader.IsAssembly)
        {
            var assemblyDefinition = _metadataReader.GetAssemblyDefinition();
            name = _metadataReader.GetString(assemblyDefinition.Name);
            version = assemblyDefinition.Version;
            cultureName = assemblyDefinition.Culture.IsNil ? null : _metadataReader.GetString(assemblyDefinition.Culture);
            if (string.IsNullOrEmpty(cultureName))
            {
                cultureName = null;
            }

            publicKeyToken = GetPublicKeyToken(assemblyDefinition);
            attributes = ReadAttributes(assemblyDefinition.GetCustomAttributes());
        }
        else
        {
            name = Path.GetFileNameWithoutExtension(_moduleName);
            version = new Version(0, 0, 0, 0);
            attributes = [];
        }

        var targetFrameworkMoniker = PublicApiTargetFramework.GetFrameworkMonikerFromMetadata(_metadataReader);
        var targetFramework = _options.TargetFramework;
        if (string.IsNullOrWhiteSpace(targetFramework))
        {
            targetFramework = targetFrameworkMoniker is null ? null : PublicApiTargetFramework.TryConvertFrameworkMonikerToTargetFramework(targetFrameworkMoniker, PublicApiTargetFramework.GetTargetPlatformFromMetadata(_metadataReader)) ?? targetFrameworkMoniker;
        }

        return new PublicApiAssembly(
            name,
            version,
            cultureName,
            publicKeyToken,
            module,
            targetFramework,
            targetFrameworkMoniker,
            _options.InputIdentity,
            _usesUpdatedMemorySafetyRules,
            attributes,
            ReadAssemblyReferences(),
            orderedTypes)
        {
            IsModuleOnly = !_metadataReader.IsAssembly,
        };
    }

    private string? GetPublicKeyToken(AssemblyDefinition assemblyDefinition)
    {
        if (assemblyDefinition.PublicKey.IsNil)
            return null;

        try
        {
            var assemblyName = new AssemblyName();
            assemblyName.SetPublicKey(_metadataReader.GetBlobBytes(assemblyDefinition.PublicKey));
            return assemblyName.GetPublicKeyToken() is { Length: > 0 } token ? Convert.ToHexStringLower(token) : null;
        }
        catch (System.Security.SecurityException ex)
        {
            throw new BadImageFormatException("The public key of the assembly is not valid.", ex);
        }
    }

    private ImmutableArray<string> ReadAssemblyReferences()
    {
        var names = new SortedSet<string>(AssemblyReferenceNameComparer.Instance);
        foreach (var handle in _metadataReader.AssemblyReferences)
        {
            var name = _metadataReader.GetString(_metadataReader.GetAssemblyReference(handle).Name);
            if (name.Length > 0)
            {
                names.Add(name);
            }
        }

        return [.. names];
    }

    private (ImmutableArray<PublicApiPdbReference> PdbReferences, bool HasEmbeddedPdb) ReadDebugDirectory()
    {
        if (_peReader is null)
            return ([], false);

        try
        {
            var pdbReferences = ImmutableArray.CreateBuilder<PublicApiPdbReference>();
            var hasEmbeddedPdb = false;
            foreach (var entry in _peReader.ReadDebugDirectory())
            {
                if (entry.Type == DebugDirectoryEntryType.CodeView)
                {
                    var data = _peReader.ReadCodeViewDebugDirectoryData(entry);
                    pdbReferences.Add(new PublicApiPdbReference(data.Guid, data.Age, entry.Stamp, data.Path, entry.IsPortableCodeView));
                }
                else if (entry.Type == DebugDirectoryEntryType.EmbeddedPortablePdb)
                {
                    hasEmbeddedPdb = true;
                }
            }

            return (pdbReferences.ToImmutable(), hasEmbeddedPdb);
        }
        catch (BadImageFormatException)
        {
            return ([], false);
        }
    }

    private PublicApiMetadataOrigin CreateOrigin(EntityHandle handle) => new(_moduleVersionId, _moduleName, MetadataTokens.GetToken(handle));

    // The core library is the assembly that declares System.Object. Primitive types are encoded without a type reference,
    // so their assembly is inferred from the references to the other types of the core library.
    private string? GetCoreLibraryName()
    {
        string? fallback = null;
        foreach (var typeReferenceHandle in _metadataReader.TypeReferences)
        {
            var typeReference = _metadataReader.GetTypeReference(typeReferenceHandle);
            if (typeReference.ResolutionScope.Kind != HandleKind.AssemblyReference || typeReference.Namespace.IsNil)
                continue;

            if (!string.Equals(_metadataReader.GetString(typeReference.Namespace), "System", StringComparison.Ordinal))
                continue;

            var name = _metadataReader.GetString(typeReference.Name);
            if (name is "Object" or "ValueType" or "Enum" or "String" or "Int32" or "Attribute" or "MulticastDelegate")
            {
                var assemblyName = _metadataReader.GetString(_metadataReader.GetAssemblyReference((AssemblyReferenceHandle)typeReference.ResolutionScope).Name);
                if (name is "Object")
                    return assemblyName;

                fallback ??= assemblyName;
            }
        }

        if (fallback is not null)
            return fallback;

        // The assembly may be the core library
        return _typeDefinitionsByFullName.ContainsKey("System.Object") ? _assemblyName : null;
    }

    private string GetTypeDefinitionFullName(TypeDefinitionHandle handle)
    {
        var rowNumber = MetadataTokens.GetRowNumber(handle);
        if ((uint)rowNumber < (uint)_typeDefinitionFullNames.Length)
            return _typeDefinitionFullNames[rowNumber] ??= MetadataTypeName.GetFullName(_metadataReader, handle);

        return MetadataTypeName.GetFullName(_metadataReader, handle);
    }

    private bool IsValueTypeDefinition(TypeDefinitionHandle handle)
    {
        if (_isValueTypeDefinitionCache.TryGetValue(handle, out var result))
            return result;

        var typeDefinition = _metadataReader.GetTypeDefinition(handle);
        if ((typeDefinition.Attributes & TypeAttributes.ClassSemanticsMask) == TypeAttributes.Interface)
        {
            result = false;
        }
        else
        {
            var baseTypeName = GetTypeFullName(typeDefinition.BaseType);
            result = baseTypeName is "System.ValueType" or "System.Enum" &&
                     !string.Equals(GetTypeDefinitionFullName(handle), "System.Enum", StringComparison.Ordinal);
        }

        _isValueTypeDefinitionCache[handle] = result;
        return result;
    }

    private bool TryGetTypeDefinition(RawType.Named type, out TypeDefinitionHandle handle)
    {
        return _typeDefinitionsByFullName.TryGetValue(type.FullName, out handle);
    }

    // Returns the full name of a TypeDef or a TypeRef, using '+' for nested types
    private string GetTypeFullName(EntityHandle handle)
    {
        if (handle.IsNil)
            return string.Empty;

        switch (handle.Kind)
        {
            case HandleKind.TypeDefinition:
                return GetTypeDefinitionFullName((TypeDefinitionHandle)handle);

            case HandleKind.TypeReference:
                return GetTypeReferenceFullName((TypeReferenceHandle)handle);

            default:
                return string.Empty;
        }
    }

    private string GetTypeReferenceFullName(TypeReferenceHandle handle)
    {
        var rowNumber = MetadataTokens.GetRowNumber(handle);
        if ((uint)rowNumber < (uint)_typeReferenceFullNames.Length)
            return _typeReferenceFullNames[rowNumber] ??= MetadataTypeName.GetFullName(_metadataReader, handle);

        return MetadataTypeName.GetFullName(_metadataReader, handle);
    }

    private string GetAttributeTypeFullName(CustomAttribute attribute)
    {
        return attribute.Constructor.Kind switch
        {
            HandleKind.MethodDefinition => GetTypeFullName(_metadataReader.GetMethodDefinition((MethodDefinitionHandle)attribute.Constructor).GetDeclaringType()),
            HandleKind.MemberReference => GetTypeFullName(_metadataReader.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent),
            _ => string.Empty,
        };
    }

    private bool HasAttribute(CustomAttributeHandleCollection attributes, string attributeTypeFullName)
    {
        foreach (var attributeHandle in attributes)
        {
            var attribute = _metadataReader.GetCustomAttribute(attributeHandle);
            if (string.Equals(GetAttributeTypeFullName(attribute), attributeTypeFullName, StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    private bool HasAttribute(CustomAttributeHandleCollection? attributes, string attributeTypeFullName)
    {
        return attributes is not null && HasAttribute(attributes.Value, attributeTypeFullName);
    }

    private bool IsRequiresUnsafeMember(CustomAttributeHandleCollection attributes)
    {
        return _usesUpdatedMemorySafetyRules && HasAttribute(attributes, RequiresUnsafeAttributeFullName);
    }

    // A symbol is visible when it is visible outside the assembly (public, protected or protected internal),
    // or when it is internal and the options include the internal symbols. private and private protected symbols are never visible.
    private bool IsVisibleTopLevelType(TypeDefinition typeDefinition)
    {
        return (typeDefinition.Attributes & TypeAttributes.VisibilityMask) switch
        {
            TypeAttributes.Public => true,
            TypeAttributes.NotPublic => _includeInternalSymbols && !IsCompilerGeneratedType(typeDefinition),
            _ => false,
        };
    }

    private bool IsVisibleNestedType(TypeDefinition typeDefinition)
    {
        return (typeDefinition.Attributes & TypeAttributes.VisibilityMask) switch
        {
            TypeAttributes.NestedPublic or TypeAttributes.NestedFamily or TypeAttributes.NestedFamORAssem => true,
            TypeAttributes.NestedAssembly => _includeInternalSymbols && !IsCompilerGeneratedType(typeDefinition),
            _ => false,
        };
    }

    // The compiler generates internal types, such as the embedded NullableAttribute, <PrivateImplementationDetails> or the types declared with the file modifier
    private bool IsCompilerGeneratedType(TypeDefinition typeDefinition)
    {
        return _metadataReader.GetString(typeDefinition.Name).Contains('<', StringComparison.Ordinal) ||
               HasAttribute(typeDefinition.GetCustomAttributes(), "System.Runtime.CompilerServices.CompilerGeneratedAttribute");
    }

    private bool IsVisible(MethodAttributes attributes)
    {
        return (attributes & MethodAttributes.MemberAccessMask) switch
        {
            MethodAttributes.Public or MethodAttributes.Family or MethodAttributes.FamORAssem => true,
            MethodAttributes.Assembly => _includeInternalSymbols,
            _ => false,
        };
    }

    private bool IsVisible(FieldAttributes attributes)
    {
        return (attributes & FieldAttributes.FieldAccessMask) switch
        {
            FieldAttributes.Public or FieldAttributes.Family or FieldAttributes.FamORAssem => true,
            FieldAttributes.Assembly => _includeInternalSymbols,
            _ => false,
        };
    }

    // A nested type is visible when it and all its declaring types are visible
    private bool IsVisible(TypeDefinition typeDefinition)
    {
        var declaringTypeHandle = typeDefinition.GetDeclaringType();
        if (declaringTypeHandle.IsNil)
            return IsVisibleTopLevelType(typeDefinition);

        return IsVisibleNestedType(typeDefinition) && IsVisible(_metadataReader.GetTypeDefinition(declaringTypeHandle));
    }

    private static PublicApiAccessibility GetAccessibility(TypeAttributes attributes)
    {
        return (attributes & TypeAttributes.VisibilityMask) switch
        {
            TypeAttributes.Public or TypeAttributes.NestedPublic => PublicApiAccessibility.Public,
            TypeAttributes.NestedFamily => PublicApiAccessibility.Protected,
            TypeAttributes.NestedFamORAssem => PublicApiAccessibility.ProtectedInternal,
            TypeAttributes.NestedFamANDAssem => PublicApiAccessibility.PrivateProtected,
            TypeAttributes.NestedPrivate => PublicApiAccessibility.Private,
            _ => PublicApiAccessibility.Internal,
        };
    }

    private static PublicApiAccessibility GetAccessibility(MethodAttributes attributes)
    {
        return (attributes & MethodAttributes.MemberAccessMask) switch
        {
            MethodAttributes.Public => PublicApiAccessibility.Public,
            MethodAttributes.Family => PublicApiAccessibility.Protected,
            MethodAttributes.FamORAssem => PublicApiAccessibility.ProtectedInternal,
            MethodAttributes.Assembly => PublicApiAccessibility.Internal,
            MethodAttributes.FamANDAssem => PublicApiAccessibility.PrivateProtected,
            _ => PublicApiAccessibility.Private,
        };
    }

    private static PublicApiAccessibility GetAccessibility(FieldAttributes attributes)
    {
        return (attributes & FieldAttributes.FieldAccessMask) switch
        {
            FieldAttributes.Public => PublicApiAccessibility.Public,
            FieldAttributes.Family => PublicApiAccessibility.Protected,
            FieldAttributes.FamORAssem => PublicApiAccessibility.ProtectedInternal,
            FieldAttributes.Assembly => PublicApiAccessibility.Internal,
            FieldAttributes.FamANDAssem => PublicApiAccessibility.PrivateProtected,
            _ => PublicApiAccessibility.Private,
        };
    }
}
