using System.Reflection.Metadata;

namespace Meziantou.Framework.PublicApiGenerator;

internal static class MetadataTypeName
{
    // Invalid metadata can declare a type that is nested in itself
    public const int MaxNestingDepth = 256;

    /// <summary>Gets the full name of a TypeDef or a TypeRef, using '+' for nested types. It is empty for the other handles.</summary>
    /// <exception cref="BadImageFormatException">The type is nested in itself, or in too many types.</exception>
    public static string GetFullName(MetadataReader reader, EntityHandle handle)
    {
        var result = string.Empty;
        for (var depth = 0; depth < MaxNestingDepth; depth++)
        {
            StringHandle nameHandle;
            StringHandle namespaceHandle;
            EntityHandle declaringType;
            switch (handle.Kind)
            {
                case HandleKind.TypeDefinition when !handle.IsNil:
                    {
                        var typeDefinition = reader.GetTypeDefinition((TypeDefinitionHandle)handle);
                        nameHandle = typeDefinition.Name;
                        namespaceHandle = typeDefinition.Namespace;
                        declaringType = typeDefinition.GetDeclaringType();
                        break;
                    }

                case HandleKind.TypeReference when !handle.IsNil:
                    {
                        var typeReference = reader.GetTypeReference((TypeReferenceHandle)handle);
                        nameHandle = typeReference.Name;
                        namespaceHandle = typeReference.Namespace;
                        declaringType = typeReference.ResolutionScope.Kind == HandleKind.TypeReference ? typeReference.ResolutionScope : default;
                        break;
                    }

                default:
                    return result;
            }

            var name = reader.GetString(nameHandle);
            result = depth == 0 ? name : name + "+" + result;
            if (declaringType.IsNil)
            {
                var namespaceName = namespaceHandle.IsNil ? string.Empty : reader.GetString(namespaceHandle);
                return namespaceName.Length == 0 ? result : namespaceName + "." + result;
            }

            handle = declaringType;
        }

        throw new BadImageFormatException("The metadata contains a type that is nested in itself, or in too many types.");
    }
}
