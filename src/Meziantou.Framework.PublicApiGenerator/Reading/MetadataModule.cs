using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace Meziantou.Framework.PublicApiGenerator;

/// <summary>The metadata of the assembly being read, or of an assembly it references.</summary>
internal sealed class MetadataModule(MetadataReader reader)
{
    private Dictionary<TypeDefinitionHandle, List<TypeDefinitionHandle>>? _nestedTypes;

    public MetadataReader Reader { get; } = reader;

    public SignatureValidator SignatureValidator { get; } = new(reader);

    /// <summary>Gets the types by full name, using '+' for nested types.</summary>
    public Dictionary<string, TypeDefinitionHandle> Types
    {
        get
        {
            if (field is null)
            {
                var types = new Dictionary<string, TypeDefinitionHandle>(StringComparer.Ordinal);
                foreach (var typeDefinitionHandle in Reader.TypeDefinitions)
                {
                    types.TryAdd(MetadataTypeName.GetFullName(Reader, typeDefinitionHandle), typeDefinitionHandle);
                }

                field = types;
            }

            return field;
        }
    }

    /// <summary>Gets the metadata of an image.</summary>
    /// <exception cref="BadImageFormatException">The metadata is not valid.</exception>
    public static MetadataReader GetMetadataReader(PEReader peReader)
    {
        try
        {
            return peReader.GetMetadataReader();
        }
        catch (OverflowException ex)
        {
            // The headers have a size or an offset that is out of range
            throw new BadImageFormatException("The headers of the metadata are not valid.", ex);
        }
    }

    /// <summary>
    /// Gets the types that are nested in a type. <see cref="TypeDefinition.GetNestedTypes"/> fails when the table of the nested types is not valid,
    /// and can return a type that is nested in another type.
    /// </summary>
    public IReadOnlyList<TypeDefinitionHandle> GetNestedTypes(TypeDefinitionHandle typeDefinitionHandle)
    {
        if (_nestedTypes is null)
        {
            _nestedTypes = [];
            foreach (var handle in Reader.TypeDefinitions)
            {
                var declaringTypeHandle = Reader.GetTypeDefinition(handle).GetDeclaringType();
                if (declaringTypeHandle.IsNil)
                    continue;

                if (!_nestedTypes.TryGetValue(declaringTypeHandle, out var types))
                {
                    types = [];
                    _nestedTypes.Add(declaringTypeHandle, types);
                }

                types.Add(handle);
            }
        }

        return _nestedTypes.TryGetValue(typeDefinitionHandle, out var nestedTypes) ? nestedTypes : [];
    }

    /// <summary>Gets the names of the assemblies the top-level types are forwarded to, by full name.</summary>
    public Dictionary<string, string> TypeForwarders
    {
        get
        {
            if (field is null)
            {
                var forwarders = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var exportedTypeHandle in Reader.ExportedTypes)
                {
                    var exportedType = Reader.GetExportedType(exportedTypeHandle);
                    if (!exportedType.IsForwarder || exportedType.Implementation.Kind != HandleKind.AssemblyReference)
                        continue;

                    var name = Reader.GetString(exportedType.Name);
                    var namespaceName = exportedType.Namespace.IsNil ? string.Empty : Reader.GetString(exportedType.Namespace);
                    var assemblyName = Reader.GetString(Reader.GetAssemblyReference((AssemblyReferenceHandle)exportedType.Implementation).Name);
                    forwarders.TryAdd(namespaceName.Length == 0 ? name : namespaceName + "." + name, assemblyName);
                }

                field = forwarders;
            }

            return field;
        }
    }
}
