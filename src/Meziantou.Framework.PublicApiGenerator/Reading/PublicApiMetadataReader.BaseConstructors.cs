using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;

namespace Meziantou.Framework.PublicApiGenerator;

internal sealed partial class PublicApiMetadataReader
{
    /// <summary>
    /// Gets the parameters of the constructor of the base type that the constructors of a class must call in the generated files. It is <see langword="null"/>
    /// when the base type has a constructor without parameters, which is called implicitly, or when it cannot be found.
    /// </summary>
    private ImmutableArray<PublicApiConstructorParameter>? ReadBaseConstructorParameters(TypeDefinition typeDefinition, RawGenericContext genericContext)
    {
        var baseTypeHandle = typeDefinition.BaseType;
        if (baseTypeHandle.IsNil || GetTypeFullName(baseTypeHandle) is "System.Object")
            return null;

        var typeHandle = baseTypeHandle.Kind == HandleKind.TypeSpecification ? GetGenericTypeHandle((TypeSpecificationHandle)baseTypeHandle) : baseTypeHandle;
        if (_assemblyResolver.ResolveTypeDefinition(_assemblyResolver.MainModule, typeHandle) is not { } baseType)
            return null;

        var reader = baseType.Module.Reader;
        var isMainModule = ReferenceEquals(baseType.Module, _assemblyResolver.MainModule);
        var typeProvider = isMainModule ? _typeProvider : new RawTypeProvider(reader.IsAssembly ? reader.GetString(reader.GetAssemblyDefinition().Name) : null, _coreLibraryName, static _ => false);
        ImmutableArray<RawType> typeArguments = [];

        // The selected constructor must not depend on the order of the declarations
        (ImmutableArray<PublicApiConstructorParameter> Parameters, (bool RequiresVariable, int ParameterCount, string Signature) SortKey)? selectedConstructor = null;
        foreach (var methodHandle in reader.GetTypeDefinition(baseType.Handle).GetMethods())
        {
            var method = reader.GetMethodDefinition(methodHandle);
            if (method.Attributes.HasFlag(MethodAttributes.Static) || !reader.StringComparer.Equals(method.Name, ".ctor"))
                continue;

            var isVisible = isMainModule
                ? IsVisible(method.Attributes)
                : (method.Attributes & MethodAttributes.MemberAccessMask) is MethodAttributes.Public or MethodAttributes.Family or MethodAttributes.FamORAssem;
            if (!isVisible)
                continue;

            baseType.Module.SignatureValidator.ValidateMember(method.Signature);
            var parameterTypes = method.DecodeSignature(typeProvider, default).ParameterTypes;
            if (parameterTypes.IsEmpty)
                return null;

            if (typeArguments.IsEmpty && DecodeTypeFromEntityHandle(baseTypeHandle, genericContext) is RawType.GenericInstance genericInstance)
            {
                typeArguments = genericInstance.TypeArguments;
            }

            var parameters = ReadConstructorParameters(reader, method, parameterTypes, typeArguments);
            var sortKey = (parameters.Any(static parameter => parameter.RequiresVariable), parameters.Length, PublicApiOrdering.GetSignatureSortText(parameters));
            if (selectedConstructor is null || PublicApiOrdering.CompareBaseConstructors(sortKey, selectedConstructor.Value.SortKey) < 0)
            {
                selectedConstructor = (parameters, sortKey);
            }
        }

        return selectedConstructor?.Parameters;
    }

    private static ImmutableArray<PublicApiConstructorParameter> ReadConstructorParameters(MetadataReader reader, MethodDefinition method, ImmutableArray<RawType> parameterTypes, ImmutableArray<RawType> typeArguments)
    {
        var result = ImmutableArray.CreateBuilder<PublicApiConstructorParameter>(parameterTypes.Length);
        foreach (var parameterType in parameterTypes)
        {
            var refKind = PublicApiRefKind.None;
            var rawType = parameterType;
            if (rawType is RawType.ByReference byReference)
            {
                refKind = PublicApiRefKind.Ref;
                rawType = byReference.ElementType;
                foreach (var parameterHandle in method.GetParameters())
                {
                    var parameter = reader.GetParameter(parameterHandle);
                    if (parameter.SequenceNumber != result.Count + 1)
                        continue;

                    if (parameter.Attributes.HasFlag(ParameterAttributes.Out) && !parameter.Attributes.HasFlag(ParameterAttributes.In))
                    {
                        refKind = PublicApiRefKind.Out;
                    }
                    else if (InheritedMemberResolver.HasReadOnlyReferenceAttribute(reader, parameter))
                    {
                        refKind = PublicApiRefKind.In;
                    }

                    break;
                }
            }

            result.Add(new PublicApiConstructorParameter(refKind, TypeReferenceBuilder.Build(SubstituteTypeArguments(rawType, typeArguments))));
        }

        return result.MoveToImmutable();
    }

    // Replaces the generic parameters of a type definition by the type arguments of a constructed type
    private static RawType SubstituteTypeArguments(RawType type, ImmutableArray<RawType> typeArguments)
    {
        if (typeArguments.IsEmpty)
            return type;

        return type switch
        {
            RawType.TypeParameter { IsMethodTypeParameter: false } typeParameter when typeParameter.Index < typeArguments.Length => typeArguments[typeParameter.Index],
            RawType.GenericInstance genericInstance => genericInstance with { TypeArguments = SubstituteAll(genericInstance.TypeArguments) },
            RawType.Array array => array with { ElementType = SubstituteTypeArguments(array.ElementType, typeArguments) },
            RawType.Pointer pointer => pointer with { ElementType = SubstituteTypeArguments(pointer.ElementType, typeArguments) },
            RawType.ByReference byReference => byReference with { ElementType = SubstituteTypeArguments(byReference.ElementType, typeArguments) },
            RawType.FunctionPointer functionPointer => functionPointer with
            {
                Signature = new MethodSignature<RawType>(
                    functionPointer.Signature.Header,
                    SubstituteTypeArguments(functionPointer.Signature.ReturnType, typeArguments),
                    functionPointer.Signature.RequiredParameterCount,
                    functionPointer.Signature.GenericParameterCount,
                    SubstituteAll(functionPointer.Signature.ParameterTypes)),
            },
            _ => type,
        };

        ImmutableArray<RawType> SubstituteAll(ImmutableArray<RawType> types) => [.. types.Select(item => SubstituteTypeArguments(item, typeArguments))];
    }
}
