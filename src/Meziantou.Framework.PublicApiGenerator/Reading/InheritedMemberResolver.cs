using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;

namespace Meziantou.Framework.PublicApiGenerator;

/// <summary>
/// Finds the members a type inherits from its base types. The base types that are declared in another assembly are read from the
/// metadata of that assembly (see <see cref="ReferencedAssemblyResolver"/>). The base types that cannot be found are ignored.
/// </summary>
internal sealed class InheritedMemberResolver
{
    private const int MaxDepth = 256;

    // An invalid generic type can inherit from a type constructed with itself, whose name grows at each level
    private const int MaxTypeNameLength = 64 * 1024;

    private readonly ReferencedAssemblyResolver _assemblyResolver;
    private readonly bool _includeInternalSymbols;
    private readonly Dictionary<TypeDefinitionHandle, InheritedMemberSet> _inheritedMembers = [];

    // The members of the non-generic types, as collected by CollectMembers
    private readonly Dictionary<(MetadataModule Module, TypeDefinitionHandle Handle), InheritedMember[]> _membersByType = [];

    /// <param name="assemblyResolver">The assembly being read, and the assemblies it references.</param>
    /// <param name="includeInternalSymbols">Whether the internal members of the types declared in the assembly being read are considered, as they are part of its API.</param>
    public InheritedMemberResolver(ReferencedAssemblyResolver assemblyResolver, bool includeInternalSymbols)
    {
        _assemblyResolver = assemblyResolver;
        _includeInternalSymbols = includeInternalSymbols;
    }

    private MetadataModule MainModule => _assemblyResolver.MainModule;

    /// <summary>Gets the parameters of a method, as compared by <see cref="InheritedMemberSet"/>.</summary>
    /// <param name="typeArguments">The type arguments of the declaring type. When it is not set, its generic parameters are left as is.</param>
    public static string GetParameterList(MetadataModule module, MethodDefinition method, ImmutableArray<string> typeArguments = default)
    {
        module.SignatureValidator.ValidateMember(method.Signature);
        var signature = method.DecodeSignature(SignatureTypeProvider.Instance, typeArguments);
        return GetParameterList(module.Reader, method, signature.ParameterTypes);
    }

    /// <summary>Gets the parameters of an indexer, as compared by <see cref="InheritedMemberSet"/>.</summary>
    /// <param name="typeArguments">The type arguments of the declaring type. When it is not set, its generic parameters are left as is.</param>
    public static string GetParameterList(MetadataModule module, PropertyDefinition property, ImmutableArray<string> typeArguments = default)
    {
        module.SignatureValidator.ValidateMember(property.Signature);
        var parameterTypes = property.DecodeSignature(SignatureTypeProvider.Instance, typeArguments).ParameterTypes;
        if (parameterTypes.IsEmpty)
            return string.Empty;

        // The ref kind of the parameters is described by the accessors. The last parameter of a setter is the value.
        var accessors = property.GetAccessors();
        var accessorHandle = accessors.Getter.IsNil ? accessors.Setter : accessors.Getter;
        if (accessorHandle.IsNil)
            return InheritedMemberSet.GetParameterList(parameterTypes.Select(type => type.Name));

        return GetParameterList(module.Reader, module.Reader.GetMethodDefinition(accessorHandle), parameterTypes);
    }

    // parameterTypes can be shorter than the parameters of the method, as the value of a set accessor is not a parameter of the indexer
    private static string GetParameterList(MetadataReader reader, MethodDefinition method, ImmutableArray<SignatureType> parameterTypes)
    {
        var names = new string[parameterTypes.Length];
        Dictionary<int, Parameter>? parameters = null;
        for (var i = 0; i < names.Length; i++)
        {
            var type = parameterTypes[i];
            if (!type.IsByReference)
            {
                names[i] = type.Name;
                continue;
            }

            if (parameters is null)
            {
                parameters = [];
                foreach (var parameterHandle in method.GetParameters())
                {
                    var parameter = reader.GetParameter(parameterHandle);
                    parameters.TryAdd(parameter.SequenceNumber, parameter);
                }
            }

            var isOut = false;
            var isReadOnly = false;
            if (parameters.TryGetValue(i + 1, out var parameterDefinition))
            {
                isOut = parameterDefinition.Attributes.HasFlag(ParameterAttributes.Out);
                isReadOnly = HasReadOnlyReferenceAttribute(reader, parameterDefinition);
            }

            names[i] = InheritedMemberSet.GetParameterName(type.Name, isByReference: true, isOut, isReadOnly);
        }

        return InheritedMemberSet.GetParameterList(names);
    }

    internal static bool HasReadOnlyReferenceAttribute(MetadataReader reader, Parameter parameter)
    {
        foreach (var attributeHandle in parameter.GetCustomAttributes())
        {
            var constructor = reader.GetCustomAttribute(attributeHandle).Constructor;
            var attributeType = constructor.Kind switch
            {
                HandleKind.MethodDefinition => reader.GetMethodDefinition((MethodDefinitionHandle)constructor).GetDeclaringType(),
                HandleKind.MemberReference => reader.GetMemberReference((MemberReferenceHandle)constructor).Parent,
                _ => default(EntityHandle),
            };

            if (InheritedMemberSet.IsReadOnlyReferenceAttribute(MetadataTypeName.GetFullName(reader, attributeType)))
                return true;
        }

        return false;
    }

    /// <summary>Gets a value indicating whether a type used by the assembly being read is an interface. It is <see langword="null"/> when the type cannot be found.</summary>
    public bool? IsInterface(EntityHandle handle)
    {
        if (_assemblyResolver.ResolveTypeDefinition(MainModule, handle) is not { } definition)
            return null;

        return (definition.Module.Reader.GetTypeDefinition(definition.Handle).Attributes & TypeAttributes.ClassSemanticsMask) == TypeAttributes.Interface;
    }

    /// <summary>Gets the members inherited by a type of the assembly being read.</summary>
    public InheritedMemberSet GetInheritedMembers(TypeDefinitionHandle typeDefinitionHandle)
    {
        if (_inheritedMembers.TryGetValue(typeDefinitionHandle, out var result))
            return result;

        result = new InheritedMemberSet();
        var typeDefinition = MainModule.Reader.GetTypeDefinition(typeDefinitionHandle);
        if ((typeDefinition.Attributes & TypeAttributes.ClassSemanticsMask) == TypeAttributes.Interface)
        {
            AddBaseInterfaceMembers(result, new ResolvedType(MainModule, typeDefinitionHandle, TypeArguments: default), new HashSet<string>(StringComparer.Ordinal), depth: 0);
        }
        else
        {
            var current = new ResolvedType(MainModule, typeDefinitionHandle, TypeArguments: default);
            for (var depth = 0; depth < MaxDepth; depth++)
            {
                var baseTypeHandle = current.Module.Reader.GetTypeDefinition(current.Handle).BaseType;
                if (baseTypeHandle.IsNil || ResolveType(current.Module, baseTypeHandle, current.TypeArguments) is not { } baseType || baseType.Name.Length > MaxTypeNameLength)
                    break;

                AddMembers(result, baseType.Type);
                current = baseType.Type;
            }
        }

        _inheritedMembers.Add(typeDefinitionHandle, result);
        return result;
    }

    /// <summary>
    /// Gets the accessibility of the property overridden by a property of the assembly being read: the one of its most accessible accessor.
    /// It is <see cref="MethodAttributes.PrivateScope"/> when the overridden property cannot be found.
    /// </summary>
    public MethodAttributes GetOverriddenPropertyAccessibility(TypeDefinitionHandle typeDefinitionHandle, string name, string parameterList)
    {
        var result = MethodAttributes.PrivateScope;
        var current = new ResolvedType(MainModule, typeDefinitionHandle, TypeArguments: default);
        for (var depth = 0; depth < MaxDepth; depth++)
        {
            var baseTypeHandle = current.Module.Reader.GetTypeDefinition(current.Handle).BaseType;
            if (baseTypeHandle.IsNil || ResolveType(current.Module, baseTypeHandle, current.TypeArguments) is not { } baseType || baseType.Name.Length > MaxTypeNameLength)
                break;

            current = baseType.Type;
            var reader = current.Module.Reader;
            foreach (var propertyHandle in reader.GetTypeDefinition(current.Handle).GetProperties())
            {
                var property = reader.GetPropertyDefinition(propertyHandle);
                if (!reader.StringComparer.Equals(property.Name, name) || !string.Equals(GetParameterList(current.Module, property, current.TypeArguments), parameterList, StringComparison.Ordinal))
                    continue;

                var accessors = property.GetAccessors();
                AddAccessor(accessors.Getter);
                AddAccessor(accessors.Setter);

                // The property that is overridden can itself override only one of the accessors
                if (!accessors.Getter.IsNil && !accessors.Setter.IsNil)
                    return result;

                break;

                void AddAccessor(MethodDefinitionHandle accessorHandle)
                {
                    if (accessorHandle.IsNil)
                        return;

                    var accessibility = reader.GetMethodDefinition(accessorHandle).Attributes & MethodAttributes.MemberAccessMask;

                    // A protected internal member of another assembly is overridden by a protected member
                    if (accessibility == MethodAttributes.FamORAssem && !ReferenceEquals(current.Module, MainModule))
                    {
                        accessibility = MethodAttributes.Family;
                    }

                    if (PublicApiMetadataReader.GetAccessibilityRank(accessibility) > PublicApiMetadataReader.GetAccessibilityRank(result))
                    {
                        result = accessibility;
                    }
                }
            }
        }

        return result;
    }

    private void AddBaseInterfaceMembers(InheritedMemberSet result, ResolvedType type, HashSet<string> visitedInterfaces, int depth)
    {
        if (depth >= MaxDepth)
            return;

        var reader = type.Module.Reader;
        foreach (var interfaceImplementationHandle in reader.GetTypeDefinition(type.Handle).GetInterfaceImplementations())
        {
            var interfaceHandle = reader.GetInterfaceImplementation(interfaceImplementationHandle).Interface;
            if (ResolveType(type.Module, interfaceHandle, type.TypeArguments) is not { } baseInterface || baseInterface.Name.Length > MaxTypeNameLength)
                continue;

            if (!visitedInterfaces.Add(baseInterface.Name))
                continue;

            AddMembers(result, baseInterface.Type);
            AddBaseInterfaceMembers(result, baseInterface.Type, visitedInterfaces, depth + 1);
        }
    }

    private void AddMembers(InheritedMemberSet result, ResolvedType type)
    {
        // The members of a non-generic type are the same for all its derived types (System.Object, System.Exception...),
        // so they are collected once
        InheritedMember[] members;
        if (type.TypeArguments.IsDefault)
        {
            if (!_membersByType.TryGetValue((type.Module, type.Handle), out members!))
            {
                var list = new List<InheritedMember>();
                CollectMembers(list, type);
                members = [.. list];
                _membersByType.Add((type.Module, type.Handle), members);
            }
        }
        else
        {
            var list = new List<InheritedMember>();
            CollectMembers(list, type);
            members = [.. list];
        }

        foreach (var member in members)
        {
            result.Add(member.Kind, member.Name, member.Arity, member.Parameters);
        }
    }

    private void CollectMembers(List<InheritedMember> result, ResolvedType type)
    {
        var reader = type.Module.Reader;
        var includeInternals = _includeInternalSymbols && ReferenceEquals(type.Module, MainModule);
        var typeDefinition = reader.GetTypeDefinition(type.Handle);
        foreach (var fieldHandle in typeDefinition.GetFields())
        {
            var field = reader.GetFieldDefinition(fieldHandle);
            if (IsVisible(field.Attributes, includeInternals) && !field.Attributes.HasFlag(FieldAttributes.SpecialName))
            {
                result.Add(new(InheritedMemberKind.Field, reader.GetString(field.Name)));
            }
        }

        foreach (var propertyHandle in typeDefinition.GetProperties())
        {
            var property = reader.GetPropertyDefinition(propertyHandle);
            var accessors = property.GetAccessors();
            if (IsVisible(reader, accessors.Getter, includeInternals) || IsVisible(reader, accessors.Setter, includeInternals))
            {
                result.Add(new(InheritedMemberKind.Property, reader.GetString(property.Name), Arity: 0, GetParameterList(type.Module, property, type.TypeArguments)));
            }
        }

        foreach (var eventHandle in typeDefinition.GetEvents())
        {
            var eventDefinition = reader.GetEventDefinition(eventHandle);
            var accessors = eventDefinition.GetAccessors();
            if (IsVisible(reader, accessors.Adder, includeInternals) || IsVisible(reader, accessors.Remover, includeInternals))
            {
                result.Add(new(InheritedMemberKind.Event, reader.GetString(eventDefinition.Name)));
            }
        }

        foreach (var methodHandle in typeDefinition.GetMethods())
        {
            // Accessors, constructors and operators are special-name methods, and they are not hidden by name
            var method = reader.GetMethodDefinition(methodHandle);
            if (!IsVisible(method.Attributes, includeInternals) || method.Attributes.HasFlag(MethodAttributes.SpecialName))
                continue;

            var name = reader.GetString(method.Name);
            type.Module.SignatureValidator.ValidateMember(method.Signature);
            var signature = method.DecodeSignature(SignatureTypeProvider.Instance, type.TypeArguments);
            if (InheritedMemberSet.IsDestructor(name, method.Attributes.HasFlag(MethodAttributes.Static), signature.ParameterTypes.Length))
                continue;

            result.Add(new(InheritedMemberKind.Method, name, signature.GenericParameterCount, GetParameterList(reader, method, signature.ParameterTypes)));
        }

        var genericParameterCount = typeDefinition.GetGenericParameters().Count;
        foreach (var nestedTypeHandle in type.Module.GetNestedTypes(type.Handle))
        {
            var nestedType = reader.GetTypeDefinition(nestedTypeHandle);
            var nestedTypeVisibility = nestedType.Attributes & TypeAttributes.VisibilityMask;
            if (nestedTypeVisibility is TypeAttributes.NestedPublic or TypeAttributes.NestedFamily or TypeAttributes.NestedFamORAssem ||
                (includeInternals && nestedTypeVisibility is TypeAttributes.NestedAssembly))
            {
                var name = MetadataNameHelper.RemoveGenericArity(reader.GetString(nestedType.Name));
                result.Add(new(InheritedMemberKind.Type, name, nestedType.GetGenericParameters().Count - genericParameterCount));
            }
        }
    }

    private static bool IsVisible(MetadataReader reader, MethodDefinitionHandle methodHandle, bool includeInternals)
    {
        return !methodHandle.IsNil && IsVisible(reader.GetMethodDefinition(methodHandle).Attributes, includeInternals);
    }

    private static bool IsVisible(MethodAttributes attributes, bool includeInternals)
    {
        return (attributes & MethodAttributes.MemberAccessMask) switch
        {
            MethodAttributes.Public or MethodAttributes.Family or MethodAttributes.FamORAssem => true,
            MethodAttributes.Assembly => includeInternals,
            _ => false,
        };
    }

    private static bool IsVisible(FieldAttributes attributes, bool includeInternals)
    {
        return (attributes & FieldAttributes.FieldAccessMask) switch
        {
            FieldAttributes.Public or FieldAttributes.Family or FieldAttributes.FamORAssem => true,
            FieldAttributes.Assembly => includeInternals,
            _ => false,
        };
    }

    // typeArguments are the type arguments of the type that refers to the handle, expressed with the generic parameters of the type being read
    private (ResolvedType Type, string Name)? ResolveType(MetadataModule module, EntityHandle handle, ImmutableArray<string> typeArguments)
    {
        SignatureType type;
        switch (handle.Kind)
        {
            case HandleKind.TypeDefinition:
                type = SignatureTypeProvider.Instance.GetTypeFromDefinition(module.Reader, (TypeDefinitionHandle)handle, rawTypeKind: 0);
                break;

            case HandleKind.TypeReference:
                type = SignatureTypeProvider.Instance.GetTypeFromReference(module.Reader, (TypeReferenceHandle)handle, rawTypeKind: 0);
                break;

            case HandleKind.TypeSpecification:
                module.SignatureValidator.ValidateTypeSpecification((TypeSpecificationHandle)handle);
                type = module.Reader.GetTypeSpecification((TypeSpecificationHandle)handle).DecodeSignature(SignatureTypeProvider.Instance, typeArguments);
                break;

            default:
                return null;
        }

        if (_assemblyResolver.ResolveTypeDefinition(module, type.Handle) is not { } definition)
            return null;

        return (new ResolvedType(definition.Module, definition.Handle, type.TypeArguments), type.Name);
    }

    private readonly record struct ResolvedType(MetadataModule Module, TypeDefinitionHandle Handle, ImmutableArray<string> TypeArguments);

    // The arguments of InheritedMemberSet.Add for a member of a base type
    private readonly record struct InheritedMember(InheritedMemberKind Kind, string Name, int Arity = 0, string Parameters = "");

    // A type of a signature: its canonical name, and the handle and the type arguments of a named type
    private readonly record struct SignatureType(string Name, EntityHandle Handle = default, ImmutableArray<string> TypeArguments = default, bool IsByReference = false);

    // The generic context contains the type arguments of the declaring type. When it is not set, the generic parameters are left as is.
    private sealed class SignatureTypeProvider : ISignatureTypeProvider<SignatureType, ImmutableArray<string>>
    {
        public static SignatureTypeProvider Instance { get; } = new();

        public SignatureType GetPrimitiveType(PrimitiveTypeCode typeCode) => new(InheritedMemberSet.GetPrimitiveTypeName(typeCode));

        public SignatureType GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) => new(MetadataTypeName.GetFullName(reader, handle), handle);

        public SignatureType GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind) => new(MetadataTypeName.GetFullName(reader, handle), handle);

        public SignatureType GetTypeFromSpecification(MetadataReader reader, ImmutableArray<string> genericContext, TypeSpecificationHandle handle, byte rawTypeKind)
        {
            return reader.GetTypeSpecification(handle).DecodeSignature(this, genericContext);
        }

        public SignatureType GetGenericInstantiation(SignatureType genericType, ImmutableArray<SignatureType> typeArguments)
        {
            var typeArgumentNames = typeArguments.Select(type => type.Name).ToImmutableArray();
            return new(InheritedMemberSet.GetGenericInstantiationName(genericType.Name, typeArgumentNames), genericType.Handle, typeArgumentNames);
        }

        public SignatureType GetGenericTypeParameter(ImmutableArray<string> genericContext, int index)
        {
            return new(!genericContext.IsDefault && index < genericContext.Length ? genericContext[index] : InheritedMemberSet.GetGenericTypeParameterName(index));
        }

        public SignatureType GetGenericMethodParameter(ImmutableArray<string> genericContext, int index) => new(InheritedMemberSet.GetGenericMethodParameterName(index));

        public SignatureType GetSZArrayType(SignatureType elementType) => new(InheritedMemberSet.GetArrayName(elementType.Name, rank: 1, isSZArray: true));

        public SignatureType GetArrayType(SignatureType elementType, ArrayShape shape) => new(InheritedMemberSet.GetArrayName(elementType.Name, shape.Rank, isSZArray: false));

        public SignatureType GetByReferenceType(SignatureType elementType) => new(InheritedMemberSet.GetByReferenceName(elementType.Name), IsByReference: true);

        public SignatureType GetPointerType(SignatureType elementType) => new(InheritedMemberSet.GetPointerName(elementType.Name));

        public SignatureType GetFunctionPointerType(MethodSignature<SignatureType> signature)
        {
            var isUnmanaged = signature.Header.CallingConvention != SignatureCallingConvention.Default;
            return new(InheritedMemberSet.GetFunctionPointerName(signature.ReturnType.Name, signature.ParameterTypes.Select(type => type.Name), isUnmanaged));
        }

        // Custom modifiers are not part of the signature the compiler uses to find hidden members
        public SignatureType GetModifiedType(SignatureType modifier, SignatureType unmodifiedType, bool isRequired) => unmodifiedType;

        public SignatureType GetPinnedType(SignatureType elementType) => elementType;
    }
}
