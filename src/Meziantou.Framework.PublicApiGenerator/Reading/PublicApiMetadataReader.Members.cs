using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;

namespace Meziantou.Framework.PublicApiGenerator;

internal sealed partial class PublicApiMetadataReader
{
    private const string IsReadOnlyAttributeFullName = "System.Runtime.CompilerServices.IsReadOnlyAttribute";
    private const string RequiredMemberAttributeFullName = "System.Runtime.CompilerServices.RequiredMemberAttribute";
    private const string ExtensionAttributeFullName = "System.Runtime.CompilerServices.ExtensionAttribute";
    internal const string PreserveBaseOverridesAttributeFullName = "System.Runtime.CompilerServices.PreserveBaseOverridesAttribute";

    private ImmutableArray<PublicApiMember> ReadMembers(TypeDefinitionHandle typeDefinitionHandle, TypeDefinition typeDefinition)
    {
        var explicitImplementations = BuildMethodImplementationMap(typeDefinition);
        var result = ImmutableArray.CreateBuilder<PublicApiMember>();
        foreach (var fieldHandle in typeDefinition.GetFields())
        {
            var field = _metadataReader.GetFieldDefinition(fieldHandle);
            if (!IsVisible(field.Attributes) || field.Attributes.HasFlag(FieldAttributes.SpecialName))
                continue;

            result.Add(ReadField(typeDefinitionHandle, fieldHandle, field));
        }

        foreach (var propertyHandle in typeDefinition.GetProperties())
        {
            var property = ReadProperty(typeDefinitionHandle, propertyHandle, explicitImplementations);
            if (property is not null)
            {
                result.Add(property);
            }
        }

        foreach (var eventHandle in typeDefinition.GetEvents())
        {
            var @event = ReadEvent(typeDefinitionHandle, eventHandle, explicitImplementations);
            if (@event is not null)
            {
                result.Add(@event);
            }
        }

        var accessors = GetAccessors(typeDefinition);
        foreach (var methodHandle in typeDefinition.GetMethods())
        {
            if (accessors.Contains(methodHandle))
                continue;

            var method = _metadataReader.GetMethodDefinition(methodHandle);
            var name = _metadataReader.GetString(method.Name);
            if (string.Equals(name, ".ctor", StringComparison.Ordinal))
            {
                if (!IsVisible(method.Attributes))
                    continue;

                result.Add(ReadMethod(typeDefinitionHandle, methodHandle, PublicApiMethodKind.Constructor, explicitImplementations));
                continue;
            }

            // The compiler generates a private method when a type inherits the implementation of an accessor of an interface from another assembly.
            // This method is not the accessor of a property or of an event, and it is not in the source code.
            var isExplicitInterfaceImplementation = IsVisibleExplicitInterfaceImplementation(methodHandle, method, explicitImplementations, isAccessor: false);
            var simpleName = isExplicitInterfaceImplementation ? GetImplementedMemberName(methodHandle, name, explicitImplementations) : name;

            // Static constructors are special-name methods
            if ((!IsVisible(method.Attributes) && !isExplicitInterfaceImplementation) ||
                (method.Attributes.HasFlag(MethodAttributes.SpecialName) && !IsOperatorName(simpleName)) ||
                simpleName.Contains('<', StringComparison.Ordinal))
            {
                continue;
            }

            result.Add(ReadMethod(typeDefinitionHandle, methodHandle, GetMethodKind(method, simpleName, isExplicitInterfaceImplementation), explicitImplementations));
        }

        // Sorted so that the model does not depend on the order of the metadata tables, which is the order of the declarations
        return [.. result.OrderBy(static member => member.SortKey, MemberSortKey.Comparer)];
    }

    private static bool IsOperatorName(string name) => name.StartsWith("op_", StringComparison.Ordinal);

    // The methods of the properties and of the events
    private HashSet<MethodDefinitionHandle> GetAccessors(TypeDefinition typeDefinition)
    {
        var result = new HashSet<MethodDefinitionHandle>();
        foreach (var propertyHandle in typeDefinition.GetProperties())
        {
            var accessors = _metadataReader.GetPropertyDefinition(propertyHandle).GetAccessors();
            result.Add(accessors.Getter);
            result.Add(accessors.Setter);
        }

        foreach (var eventHandle in typeDefinition.GetEvents())
        {
            var accessors = _metadataReader.GetEventDefinition(eventHandle).GetAccessors();
            result.Add(accessors.Adder);
            result.Add(accessors.Remover);
            result.Add(accessors.Raiser);
        }

        result.Remove(default);
        return result;
    }

    // The name of an explicit implementation is free: the C# compiler prefixes the name of the member by the name of the interface, as it is written in
    // the source code, and other compilers can use any name.
    private static string GetImplementedMemberName(MethodDefinitionHandle methodHandle, string methodName, Dictionary<MethodDefinitionHandle, List<MethodImplementation>> explicitImplementations)
    {
        if (explicitImplementations.TryGetValue(methodHandle, out var implementations))
        {
            foreach (var implementation in implementations)
            {
                if (implementation.IsVisible)
                    return implementation.Name;
            }
        }

        return methodName[(methodName.LastIndexOf('.', StringComparison.Ordinal) + 1)..];
    }

    // The explicit implementation of a member that is not visible, or of a member of an interface that is not visible (see IsVisible), is not part of the API
    private bool IsVisibleExplicitInterfaceImplementation(MethodDefinitionHandle methodHandle, MethodDefinition method, Dictionary<MethodDefinitionHandle, List<MethodImplementation>> explicitImplementations, bool isAccessor)
    {
        if (!IsExplicitInterfaceImplementation(methodHandle, method, explicitImplementations))
            return false;

        return !explicitImplementations.TryGetValue(methodHandle, out var implementations) ||
               implementations.Exists(implementation => implementation.IsVisible && (isAccessor || !implementation.IsAccessor));
    }

    private bool IsExplicitInterfaceImplementation(MethodDefinitionHandle methodHandle, MethodDefinition method, Dictionary<MethodDefinitionHandle, List<MethodImplementation>>? explicitImplementations)
    {
        var attributes = method.Attributes;
        if (IsVisible(attributes))
            return false;

        // An override with a covariant return type also has a declaration
        if (explicitImplementations is not null && explicitImplementations.ContainsKey(methodHandle))
            return !HasAttribute(method.GetCustomAttributes(), PreserveBaseOverridesAttributeFullName);

        return (attributes & MethodAttributes.MemberAccessMask) == MethodAttributes.Private &&
               attributes.HasFlag(MethodAttributes.Final) &&
               attributes.HasFlag(MethodAttributes.Virtual) &&
               _metadataReader.GetString(method.Name).Contains('.', StringComparison.Ordinal);
    }

    private PublicApiMethodKind GetMethodKind(MethodDefinition method, string name, bool isExplicitInterfaceImplementation)
    {
        if (!isExplicitInterfaceImplementation &&
            string.Equals(name, "Finalize", StringComparison.Ordinal) &&
            !method.Attributes.HasFlag(MethodAttributes.Static) &&
            GetParameterCount(_metadataReader, method.Signature) == 0)
        {
            return PublicApiMethodKind.Destructor;
        }

        if ((method.Attributes.HasFlag(MethodAttributes.SpecialName) || (isExplicitInterfaceImplementation && method.Attributes.HasFlag(MethodAttributes.Static))) && IsOperatorName(name))
        {
            return name is "op_Implicit" or "op_Explicit" or "op_CheckedExplicit"
                ? PublicApiMethodKind.Conversion
                : PublicApiMethodKind.Operator;
        }

        return PublicApiMethodKind.Ordinary;
    }

    private static int GetParameterCount(MetadataReader reader, BlobHandle signature)
    {
        var blobReader = reader.GetBlobReader(signature);
        var header = blobReader.ReadSignatureHeader();
        if (header.IsGeneric)
        {
            blobReader.ReadCompressedInteger();
        }

        return blobReader.ReadCompressedInteger();
    }

    private PublicApiField ReadField(TypeDefinitionHandle declaringTypeHandle, FieldDefinitionHandle fieldHandle, FieldDefinition field, bool isEnumMember = false)
    {
        var customAttributes = field.GetCustomAttributes();
        SignatureValidator.ValidateMember(field.Signature);
        var rawType = field.DecodeSignature(_typeProvider, BuildGenericContext(declaringTypeHandle));
        var signatureType = rawType;
        var isVolatile = rawType.HasIsVolatileModifier;
        var refKind = PublicApiRefKind.None;
        if (rawType is RawType.ByReference byReference)
        {
            var isRefReadOnly = HasAttribute(customAttributes, IsReadOnlyAttributeFullName) ||
                                byReference.HasIsReadOnlyModifier ||
                                byReference.ElementType.HasIsReadOnlyModifier;
            refKind = isRefReadOnly ? PublicApiRefKind.RefReadOnly : PublicApiRefKind.Ref;
            rawType = byReference.ElementType;
        }

        var dynamicIndex = TypeReferenceBuilder.GetDynamicIndex(signatureType, rawType);
        var type = TypeReferenceBuilder.Build(rawType, GetNullableMetadataInfo(declaringTypeHandle, customAttributes), GetTupleElementNames(customAttributes), GetDynamicFlags(customAttributes, dynamicIndex), dynamicIndex);
        var isConst = field.Attributes.HasFlag(FieldAttributes.Literal);
        var hasConstantValue = !field.GetDefaultValue().IsNil;
        var constantValue = hasConstantValue ? DecodeConstantValue(_metadataReader.GetConstant(field.GetDefaultValue())) : null;

        // A decimal constant is compiled to a static readonly field
        var isReadOnly = field.Attributes.HasFlag(FieldAttributes.InitOnly);
        if (isReadOnly && field.Attributes.HasFlag(FieldAttributes.Static) && TryGetDecimalConstant(customAttributes, out var decimalConstant))
        {
            isConst = true;
            isReadOnly = false;
            hasConstantValue = true;
            constantValue = decimalConstant;
        }

        var name = _metadataReader.GetString(field.Name);
        var modifiers = new PublicApiMemberModifiers(
            IsStatic: field.Attributes.HasFlag(FieldAttributes.Static),
            IsNew: _inheritedMemberResolver.GetInheritedMembers(declaringTypeHandle).IsHiddenBy(InheritedMemberKind.Field, name),
            RequiresUnsafe: IsRequiresUnsafeMember(customAttributes));

        return new PublicApiField(
            name,
            GetAccessibility(field.Attributes),
            ReadAttributes(customAttributes),
            CreateOrigin(fieldHandle),
            modifiers,
            type,
            refKind,
            isReadOnly,
            isConst,
            hasConstantValue,
            constantValue,
            isEnumMember ? [] : GetEnumConstantMemberNames(rawType, constantValue),
            isVolatile,
            isRequired: HasAttribute(customAttributes, RequiredMemberAttributeFullName));
    }

    private PublicApiProperty? ReadProperty(TypeDefinitionHandle declaringTypeHandle, PropertyDefinitionHandle propertyHandle, Dictionary<MethodDefinitionHandle, List<MethodImplementation>> explicitImplementations)
    {
        var property = _metadataReader.GetPropertyDefinition(propertyHandle);
        var name = _metadataReader.GetString(property.Name);
        var accessors = property.GetAccessors();
        var getAccessorHandle = accessors.Getter;
        var setAccessorHandle = accessors.Setter;
        var getAccessor = getAccessorHandle.IsNil ? default(MethodDefinition?) : _metadataReader.GetMethodDefinition(getAccessorHandle);
        var setAccessor = setAccessorHandle.IsNil ? default(MethodDefinition?) : _metadataReader.GetMethodDefinition(setAccessorHandle);

        var includeGetter = getAccessor is not null && IsVisible(getAccessor.Value.Attributes);
        var includeSetter = setAccessor is not null && IsVisible(setAccessor.Value.Attributes);
        var isExplicitInterfaceImplementation = false;
        if (!includeGetter && !includeSetter)
        {
            // Explicit interface implementations have private accessors
            includeGetter = getAccessor is not null && IsVisibleExplicitInterfaceImplementation(getAccessorHandle, getAccessor.Value, explicitImplementations, isAccessor: true);
            includeSetter = setAccessor is not null && IsVisibleExplicitInterfaceImplementation(setAccessorHandle, setAccessor.Value, explicitImplementations, isAccessor: true);
            isExplicitInterfaceImplementation = includeGetter || includeSetter;
            if (!isExplicitInterfaceImplementation)
                return null;
        }

        var representativeAccessor = includeGetter && includeSetter
            ? GetAccessibilityRank(getAccessor!.Value.Attributes) >= GetAccessibilityRank(setAccessor!.Value.Attributes) ? getAccessor.Value : setAccessor.Value
            : includeGetter ? getAccessor!.Value : setAccessor!.Value;
        var representativeAttributes = representativeAccessor.Attributes;

        var propertyAttributes = property.GetCustomAttributes();
        NullableMetadataInfo nullableInfo;
        CustomAttributeHandleCollection? typeAttributes;
        if (includeGetter)
        {
            typeAttributes = GetParameterCustomAttributes(getAccessor!.Value, sequenceNumber: 0);
            nullableInfo = GetNullableMetadataInfo(declaringTypeHandle, typeAttributes, getAccessorHandle, propertyAttributes);
        }
        else
        {
            typeAttributes = GetParameterCustomAttributes(setAccessor!.Value, sequenceNumber: 1);
            nullableInfo = GetNullableMetadataInfo(declaringTypeHandle, typeAttributes, setAccessorHandle, propertyAttributes);
        }

        SignatureValidator.ValidateMember(property.Signature);
        var signature = property.DecodeSignature(_typeProvider, BuildGenericContext(declaringTypeHandle));
        var rawType = signature.ReturnType;
        var signatureType = rawType;
        var refKind = PublicApiRefKind.None;
        if (rawType is RawType.ByReference byReference)
        {
            var isRefReadOnly = HasAttribute(propertyAttributes, IsReadOnlyAttributeFullName) ||
                                (includeGetter && HasAttribute(GetParameterCustomAttributes(getAccessor!.Value, sequenceNumber: 0), IsReadOnlyAttributeFullName)) ||
                                byReference.HasInModifier || byReference.ElementType.HasInModifier;
            refKind = isRefReadOnly ? PublicApiRefKind.RefReadOnly : PublicApiRefKind.Ref;
            rawType = byReference.ElementType;
        }

        var tupleElementNames = GetTupleElementNames(propertyAttributes);
        if (tupleElementNames.IsDefault)
        {
            tupleElementNames = GetTupleElementNames(typeAttributes);
        }

        var dynamicIndex = TypeReferenceBuilder.GetDynamicIndex(signatureType, rawType);
        var dynamicFlags = GetDynamicFlags(propertyAttributes, dynamicIndex);
        if (dynamicFlags.IsDefault)
        {
            dynamicFlags = GetDynamicFlags(typeAttributes, dynamicIndex);
        }

        var type = TypeReferenceBuilder.Build(rawType, nullableInfo, tupleElementNames, dynamicFlags, dynamicIndex);

        // Indexer parameters are named by the accessors
        var parameters = ImmutableArray<PublicApiParameter>.Empty;
        if (signature.ParameterTypes.Length > 0)
        {
            var accessorHandle = getAccessor is not null ? getAccessorHandle : setAccessorHandle;
            parameters = ReadParameters(declaringTypeHandle, accessorHandle, _metadataReader.GetMethodDefinition(accessorHandle), signature.ParameterTypes, isExtensionMethod: false);
        }

        var getMethod = includeGetter ? ReadMethod(declaringTypeHandle, getAccessorHandle, PublicApiMethodKind.PropertyGet, explicitImplementations) : null;
        var setMethod = includeSetter ? ReadMethod(declaringTypeHandle, setAccessorHandle, PublicApiMethodKind.PropertySet, explicitImplementations) : null;
        var modifiers = GetMethodModifiers(representativeAccessor, isExplicitInterfaceImplementation, IsRequiresUnsafeMember(propertyAttributes));
        if (!_isReadingExtensionBlock && CanHideInheritedMember(modifiers))
        {
            var inheritedMembers = _inheritedMemberResolver.GetInheritedMembers(declaringTypeHandle);
            modifiers = modifiers with { IsNew = inheritedMembers.ContainsName(name) && inheritedMembers.IsHiddenBy(InheritedMemberKind.Property, name, arity: 0, InheritedMemberResolver.GetParameterList(_assemblyResolver.MainModule, property)) };
        }

        var accessibility = isExplicitInterfaceImplementation ? PublicApiAccessibility.Private : GetAccessibility(representativeAttributes);
        if (modifiers.IsOverride && (getAccessor is null || setAccessor is null))
        {
            // An override can declare only one of the accessors. The accessibility of the property is the one of the overridden property, even when the accessor is less accessible.
            var overriddenAttributes = _inheritedMemberResolver.GetOverriddenPropertyAccessibility(declaringTypeHandle, name, InheritedMemberResolver.GetParameterList(_assemblyResolver.MainModule, property));
            if (GetAccessibilityRank(overriddenAttributes) > GetAccessibilityRank(representativeAttributes))
            {
                accessibility = GetAccessibility(overriddenAttributes);
            }
        }

        var isReadOnly = (getMethod is null || getMethod.IsReadOnly) && (setMethod is null || setMethod.IsReadOnly);

        var explicitReferences = ImmutableArray.CreateBuilder<PublicApiMemberReference>();
        foreach (var accessor in (ReadOnlySpan<(MethodDefinitionHandle Handle, bool IsGetter)>)[(getAccessorHandle, true), (setAccessorHandle, false)])
        {
            if (accessor.Handle.IsNil || !explicitImplementations.TryGetValue(accessor.Handle, out var declarations))
                continue;

            foreach (var declaration in declarations)
            {
                if (!declaration.IsVisible)
                    continue;

                var reference = CreateExplicitPropertyOrEventReference(declaringTypeHandle, declaration.Declaration, PublicApiSymbolKind.Property, removeLastParameter: !accessor.IsGetter);
                if (reference is not null && !explicitReferences.Any(existing => IsSameReference(existing, reference)))
                {
                    explicitReferences.Add(reference);
                }
            }
        }

        var result = new PublicApiProperty(
            name,
            accessibility,
            ReadAttributes(propertyAttributes, declaringTypeHandle),
            CreateOrigin(propertyHandle),
            modifiers,
            explicitReferences.ToImmutable(),
            type,
            refKind,
            parameters,
            getMethod,
            setMethod,
            isRequired: HasAttribute(propertyAttributes, RequiredMemberAttributeFullName),
            isReadOnly);
        if (getMethod is not null)
        {
            getMethod.AssociatedSymbol = result;
        }

        if (setMethod is not null)
        {
            setMethod.AssociatedSymbol = result;
        }

        return result;
    }

    private PublicApiEvent? ReadEvent(TypeDefinitionHandle declaringTypeHandle, EventDefinitionHandle eventHandle, Dictionary<MethodDefinitionHandle, List<MethodImplementation>> explicitImplementations)
    {
        var eventDefinition = _metadataReader.GetEventDefinition(eventHandle);
        var accessors = eventDefinition.GetAccessors();
        if (accessors.Adder.IsNil)
            return null;

        var addMethodDefinition = _metadataReader.GetMethodDefinition(accessors.Adder);
        var isExplicitInterfaceImplementation = false;
        if (!IsVisible(addMethodDefinition.Attributes))
        {
            isExplicitInterfaceImplementation = IsVisibleExplicitInterfaceImplementation(accessors.Adder, addMethodDefinition, explicitImplementations, isAccessor: true);
            if (!isExplicitInterfaceImplementation)
                return null;
        }

        var eventAttributes = eventDefinition.GetCustomAttributes();
        var addValueAttributes = GetParameterCustomAttributes(addMethodDefinition, sequenceNumber: 1);
        var nullableInfo = GetNullableMetadataInfo(declaringTypeHandle, addValueAttributes, accessors.Adder, eventAttributes);
        var addSignature = DecodeMethodSignature(declaringTypeHandle, accessors.Adder, addMethodDefinition);
        var tupleElementNames = GetTupleElementNames(eventAttributes);
        if (tupleElementNames.IsDefault)
        {
            tupleElementNames = GetTupleElementNames(addValueAttributes);
        }

        var dynamicFlags = GetDynamicFlags(eventAttributes);
        if (dynamicFlags.IsDefault)
        {
            dynamicFlags = GetDynamicFlags(addValueAttributes);
        }

        var rawType = addSignature.Signature.ParameterTypes.Length > 0 ? addSignature.Signature.ParameterTypes[0] : _typeProvider.GetPrimitiveType(PrimitiveTypeCode.Object);
        var type = TypeReferenceBuilder.Build(rawType, nullableInfo, tupleElementNames, dynamicFlags);

        var addMethod = ReadMethod(declaringTypeHandle, accessors.Adder, PublicApiMethodKind.EventAdd, explicitImplementations);
        var removeMethod = ReadEventAccessor(declaringTypeHandle, accessors.Remover, PublicApiMethodKind.EventRemove, explicitImplementations);
        var raiseMethod = ReadEventAccessor(declaringTypeHandle, accessors.Raiser, PublicApiMethodKind.EventRaise, explicitImplementations);

        var explicitReferences = ImmutableArray.CreateBuilder<PublicApiMemberReference>();
        if (explicitImplementations.TryGetValue(accessors.Adder, out var declarations))
        {
            foreach (var declaration in declarations)
            {
                if (!declaration.IsVisible)
                    continue;

                var reference = CreateExplicitPropertyOrEventReference(declaringTypeHandle, declaration.Declaration, PublicApiSymbolKind.Event, removeLastParameter: false);
                if (reference is not null)
                {
                    explicitReferences.Add(reference);
                }
            }
        }

        var name = _metadataReader.GetString(eventDefinition.Name);
        var modifiers = GetMethodModifiers(addMethodDefinition, isExplicitInterfaceImplementation, IsRequiresUnsafeMember(eventAttributes));
        if (!_isReadingExtensionBlock && CanHideInheritedMember(modifiers))
        {
            modifiers = modifiers with { IsNew = _inheritedMemberResolver.GetInheritedMembers(declaringTypeHandle).IsHiddenBy(InheritedMemberKind.Event, name) };
        }

        var result = new PublicApiEvent(
            name,
            isExplicitInterfaceImplementation ? PublicApiAccessibility.Private : GetAccessibility(addMethodDefinition.Attributes),
            ReadAttributes(eventAttributes),
            CreateOrigin(eventHandle),
            modifiers,
            explicitReferences.ToImmutable(),
            type,
            addMethod,
            removeMethod,
            raiseMethod);
        addMethod.AssociatedSymbol = result;
        removeMethod?.AssociatedSymbol = result;
        raiseMethod?.AssociatedSymbol = result;
        return result;
    }

    private PublicApiMethod? ReadEventAccessor(TypeDefinitionHandle declaringTypeHandle, MethodDefinitionHandle accessorHandle, PublicApiMethodKind kind, Dictionary<MethodDefinitionHandle, List<MethodImplementation>> explicitImplementations)
    {
        if (accessorHandle.IsNil)
            return null;

        var accessor = _metadataReader.GetMethodDefinition(accessorHandle);
        if (!IsVisible(accessor.Attributes) && !IsVisibleExplicitInterfaceImplementation(accessorHandle, accessor, explicitImplementations, isAccessor: true))
            return null;

        return ReadMethod(declaringTypeHandle, accessorHandle, kind, explicitImplementations);
    }

    private PublicApiMethod ReadMethod(TypeDefinitionHandle declaringTypeHandle, MethodDefinitionHandle methodHandle, PublicApiMethodKind kind, Dictionary<MethodDefinitionHandle, List<MethodImplementation>>? explicitImplementations)
    {
        var method = _metadataReader.GetMethodDefinition(methodHandle);
        var name = _metadataReader.GetString(method.Name);
        var customAttributes = method.GetCustomAttributes();
        var signature = DecodeMethodSignature(declaringTypeHandle, methodHandle, method);

        var returnAttributes = GetParameterCustomAttributes(method, sequenceNumber: 0);
        var returnNullableInfo = GetNullableMetadataInfo(declaringTypeHandle, returnAttributes, methodHandle);
        var rawReturnType = signature.Signature.ReturnType;
        var returnSignatureType = rawReturnType;
        var returnRefKind = PublicApiRefKind.None;
        if (rawReturnType is RawType.ByReference byReference)
        {
            var isRefReadOnly = HasAttribute(returnAttributes, IsReadOnlyAttributeFullName) ||
                                byReference.HasInModifier || byReference.ElementType.HasInModifier;
            returnRefKind = isRefReadOnly ? PublicApiRefKind.RefReadOnly : PublicApiRefKind.Ref;
            rawReturnType = byReference.ElementType;
        }

        var returnDynamicIndex = TypeReferenceBuilder.GetDynamicIndex(returnSignatureType, rawReturnType);
        var returnType = TypeReferenceBuilder.Build(rawReturnType, returnNullableInfo, GetTupleElementNames(returnAttributes), GetDynamicFlags(returnAttributes, returnDynamicIndex), returnDynamicIndex);
        var isExtensionMethod = method.Attributes.HasFlag(MethodAttributes.Static) && HasAttribute(customAttributes, ExtensionAttributeFullName);
        var parameters = ReadParameters(declaringTypeHandle, methodHandle, method, signature.Signature.ParameterTypes, isExtensionMethod);
        var genericParameters = ReadGenericParameters(method.GetGenericParameters(), BuildGenericContext(declaringTypeHandle, methodHandle), declaringTypeHandle, methodHandle);
        var isExplicitInterfaceImplementation = IsExplicitInterfaceImplementation(methodHandle, method, explicitImplementations);

        var explicitReferences = ImmutableArray<PublicApiMemberReference>.Empty;
        if (explicitImplementations is not null && explicitImplementations.TryGetValue(methodHandle, out var declarations))
        {
            var builder = ImmutableArray.CreateBuilder<PublicApiMemberReference>(declarations.Count);
            foreach (var declaration in declarations)
            {
                if (!declaration.IsVisible)
                    continue;

                var reference = CreateExplicitMethodReference(declaringTypeHandle, declaration.Declaration);
                if (reference is not null)
                {
                    builder.Add(reference);
                }
            }

            explicitReferences = builder.ToImmutable();
        }

        // Accessors, constructors, destructors and operators do not hide inherited members
        var modifiers = GetMethodModifiers(method, isExplicitInterfaceImplementation, IsRequiresUnsafeMember(customAttributes));
        if (kind == PublicApiMethodKind.Ordinary && !_isReadingExtensionBlock && CanHideInheritedMember(modifiers))
        {
            var inheritedMembers = _inheritedMemberResolver.GetInheritedMembers(declaringTypeHandle);
            modifiers = modifiers with { IsNew = inheritedMembers.ContainsName(name) && inheritedMembers.IsHiddenBy(InheritedMemberKind.Method, name, genericParameters.Length, InheritedMemberResolver.GetParameterList(_assemblyResolver.MainModule, method)) };
        }

        return new PublicApiMethod(
            name,
            isExplicitInterfaceImplementation ? PublicApiAccessibility.Private : GetAccessibility(method.Attributes),
            ReadAttributes(customAttributes, declaringTypeHandle),
            CreateOrigin(methodHandle),
            modifiers,
            explicitReferences,
            kind,
            returnType,
            returnRefKind,
            returnAttributes is null ? [] : ReadAttributes(returnAttributes.Value),
            parameters,
            genericParameters,
            isReadOnly: IsReadOnlyMember(_metadataReader.GetTypeDefinition(declaringTypeHandle), customAttributes),
            isExtensionMethod,
            isInitOnly: kind == PublicApiMethodKind.PropertySet && signature.ContainsIsExternalInitModifier);
    }

    private PublicApiMemberModifiers GetMethodModifiers(MethodDefinition method, bool isExplicitInterfaceImplementation, bool requiresUnsafe)
    {
        var attributes = method.Attributes;
        var isAbstract = attributes.HasFlag(MethodAttributes.Abstract);
        var isVirtual = attributes.HasFlag(MethodAttributes.Virtual);
        var isFinal = attributes.HasFlag(MethodAttributes.Final);

        // An override with a covariant return type has its own slot. The compiler marks it with PreserveBaseOverridesAttribute.
        // A static virtual member of an interface never overrides another member, and the compiler doesn't mark it as a new slot.
        var isStatic = attributes.HasFlag(MethodAttributes.Static);
        var isNewSlot = isStatic || (attributes.HasFlag(MethodAttributes.NewSlot) && !HasAttribute(method.GetCustomAttributes(), PreserveBaseOverridesAttributeFullName));
        return new PublicApiMemberModifiers(
            IsStatic: isStatic,
            IsAbstract: isAbstract,
            IsVirtual: isVirtual && !isFinal && isNewSlot && !isAbstract,
            IsOverride: isVirtual && !isNewSlot,
            IsSealed: isVirtual && isFinal && !isNewSlot && !isAbstract,
            RequiresUnsafe: requiresUnsafe,
            IsExplicitInterfaceImplementation: isExplicitInterfaceImplementation);
    }

    // An override or an explicit interface implementation cannot have the new modifier
    private static bool CanHideInheritedMember(PublicApiMemberModifiers modifiers) => !modifiers.IsOverride && !modifiers.IsExplicitInterfaceImplementation;

    private ImmutableArray<PublicApiParameter> ReadParameters(TypeDefinitionHandle declaringTypeHandle, MethodDefinitionHandle methodHandle, MethodDefinition method, ImmutableArray<RawType> parameterTypes, bool isExtensionMethod)
    {
        if (parameterTypes.IsEmpty)
            return [];

        // The parameter rows indexed by sequence number (0 is the return value). The first row of a sequence number wins.
        var parametersBySequence = parameterTypes.Length < 16 ? stackalloc ParameterHandle[16] : new ParameterHandle[parameterTypes.Length + 1];
        parametersBySequence.Clear();
        foreach (var parameterHandle in method.GetParameters())
        {
            var sequenceNumber = _metadataReader.GetParameter(parameterHandle).SequenceNumber;
            if (sequenceNumber > 0 && sequenceNumber <= parameterTypes.Length && parametersBySequence[sequenceNumber].IsNil)
            {
                parametersBySequence[sequenceNumber] = parameterHandle;
            }
        }

        var result = ImmutableArray.CreateBuilder<PublicApiParameter>(parameterTypes.Length);
        for (var i = 0; i < parameterTypes.Length; i++)
        {
            string? name = null;
            CustomAttributeHandleCollection? customAttributes = null;
            var parameterAttributes = default(ParameterAttributes);
            var hasDefaultValue = false;
            object? defaultValue = null;
            var parameterHandle = parametersBySequence[i + 1];
            if (!parameterHandle.IsNil)
            {
                var parameter = _metadataReader.GetParameter(parameterHandle);
                name = parameter.Name.IsNil ? null : _metadataReader.GetString(parameter.Name);
                parameterAttributes = parameter.Attributes;
                customAttributes = parameter.GetCustomAttributes();
                if (parameter.Attributes.HasFlag(ParameterAttributes.HasDefault) && !parameter.GetDefaultValue().IsNil)
                {
                    hasDefaultValue = true;
                    defaultValue = DecodeConstantValue(_metadataReader.GetConstant(parameter.GetDefaultValue()));
                }
                else if (TryGetDecimalConstant(customAttributes, out var decimalConstant))
                {
                    hasDefaultValue = true;
                    defaultValue = decimalConstant;
                }
            }

            var rawType = parameterTypes[i];
            var signatureType = rawType;
            var refKind = PublicApiRefKind.None;
            if (rawType is RawType.ByReference byReference)
            {
                var elementType = byReference.ElementType;

                // [In, Out] can be set on a ref parameter in interop signatures
                if (parameterAttributes.HasFlag(ParameterAttributes.Out) && !parameterAttributes.HasFlag(ParameterAttributes.In))
                {
                    refKind = PublicApiRefKind.Out;
                }
                else if (HasAttribute(customAttributes, "System.Runtime.CompilerServices.RequiresLocationAttribute") || byReference.HasRequiresLocationModifier || elementType.HasRequiresLocationModifier)
                {
                    refKind = PublicApiRefKind.RefReadOnly;
                }
                else if (HasAttribute(customAttributes, "System.Runtime.InteropServices.InAttribute") ||
                         HasAttribute(customAttributes, IsReadOnlyAttributeFullName) ||
                         byReference.HasInModifier || elementType.HasInModifier ||
                         byReference.HasIsReadOnlyModifier || elementType.HasIsReadOnlyModifier)
                {
                    refKind = PublicApiRefKind.In;
                }
                else
                {
                    refKind = PublicApiRefKind.Ref;
                }

                rawType = elementType;
            }

            var nullableInfo = GetNullableMetadataInfo(declaringTypeHandle, customAttributes, methodHandle);
            var dynamicIndex = TypeReferenceBuilder.GetDynamicIndex(signatureType, rawType);
            var type = TypeReferenceBuilder.Build(rawType, nullableInfo, GetTupleElementNames(customAttributes), GetDynamicFlags(customAttributes, dynamicIndex), dynamicIndex);
            result.Add(new PublicApiParameter(
                name,
                i,
                type,
                refKind,
                customAttributes is null ? [] : ReadAttributes(customAttributes.Value),
                isParams: HasAttribute(customAttributes, "System.ParamArrayAttribute"),
                isParamsCollection: HasAttribute(customAttributes, "System.Runtime.CompilerServices.ParamCollectionAttribute"),
                isScoped: HasAttribute(customAttributes, "System.Runtime.CompilerServices.ScopedRefAttribute"),
                isThis: isExtensionMethod && i == 0,
                isOptional: parameterAttributes.HasFlag(ParameterAttributes.Optional),
                hasDefaultValue,
                defaultValue,
                GetEnumConstantMemberNames(rawType, defaultValue),
                hasOutAttribute: parameterAttributes.HasFlag(ParameterAttributes.Out)));
        }

        return result.MoveToImmutable();
    }

    private bool IsReadOnlyMember(TypeDefinition declaringType, CustomAttributeHandleCollection customAttributes)
    {
        // Members of a readonly struct are implicitly readonly and carry no attribute, so this only matches per-member readonly
        if ((declaringType.Attributes & TypeAttributes.ClassSemanticsMask) == TypeAttributes.Interface)
            return false;

        if (!string.Equals(GetTypeFullName(declaringType.BaseType), "System.ValueType", StringComparison.Ordinal))
            return false;

        return HasAttribute(customAttributes, IsReadOnlyAttributeFullName);
    }

    internal static int GetAccessibilityRank(MethodAttributes attributes)
    {
        return (attributes & MethodAttributes.MemberAccessMask) switch
        {
            MethodAttributes.Public => 6,
            MethodAttributes.FamORAssem => 5,
            MethodAttributes.Family => 4,
            MethodAttributes.Assembly => 3,
            MethodAttributes.FamANDAssem => 2,
            MethodAttributes.Private => 1,
            _ => 0,
        };
    }

    private CustomAttributeHandleCollection? GetParameterCustomAttributes(MethodDefinition method, int sequenceNumber)
    {
        foreach (var parameterHandle in method.GetParameters())
        {
            var parameter = _metadataReader.GetParameter(parameterHandle);
            if (parameter.SequenceNumber == sequenceNumber)
                return parameter.GetCustomAttributes();
        }

        return null;
    }

    private (MethodSignature<RawType> Signature, bool ContainsIsExternalInitModifier) DecodeMethodSignature(TypeDefinitionHandle declaringTypeHandle, MethodDefinitionHandle methodHandle, MethodDefinition method)
    {
        _typeProvider.ContainsIsExternalInitModifier = false;
        SignatureValidator.ValidateMember(method.Signature);
        var signature = method.DecodeSignature(_typeProvider, BuildGenericContext(declaringTypeHandle, methodHandle));
        return (signature, _typeProvider.ContainsIsExternalInitModifier);
    }

    private static bool IsSameReference(PublicApiMemberReference x, PublicApiMemberReference y)
    {
        return string.Equals(x.DocumentationId, y.DocumentationId, StringComparison.Ordinal) &&
               PublicApiTypeReferenceComparer.IgnoreNullability.Equals(x.ContainingType, y.ContainingType);
    }

    // The member of an interface, or the method of a base type, that a method implements explicitly
    private readonly record struct MethodImplementation(EntityHandle Declaration, string Name, bool IsVisible, bool IsAccessor);

    private Dictionary<MethodDefinitionHandle, List<MethodImplementation>> BuildMethodImplementationMap(TypeDefinition typeDefinition)
    {
        var result = new Dictionary<MethodDefinitionHandle, List<MethodImplementation>>();
        foreach (var methodImplementationHandle in typeDefinition.GetMethodImplementations())
        {
            var methodImplementation = _metadataReader.GetMethodImplementation(methodImplementationHandle);
            if (methodImplementation.MethodBody.Kind != HandleKind.MethodDefinition)
                continue;

            var body = (MethodDefinitionHandle)methodImplementation.MethodBody;
            if (!result.TryGetValue(body, out var declarations))
            {
                declarations = [];
                result.Add(body, declarations);
            }

            declarations.Add(ReadMethodImplementation(methodImplementation.MethodDeclaration));
        }

        return result;
    }

    private MethodImplementation ReadMethodImplementation(EntityHandle declaration)
    {
        string name;
        EntityHandle containingType;
        switch (declaration.Kind)
        {
            case HandleKind.MemberReference:
                var memberReference = _metadataReader.GetMemberReference((MemberReferenceHandle)declaration);
                name = _metadataReader.GetString(memberReference.Name);
                containingType = memberReference.Parent;
                break;

            case HandleKind.MethodDefinition:
                var methodDefinition = _metadataReader.GetMethodDefinition((MethodDefinitionHandle)declaration);
                name = _metadataReader.GetString(methodDefinition.Name);
                containingType = methodDefinition.GetDeclaringType();
                break;

            default:
                return new MethodImplementation(declaration, string.Empty, IsVisible: false, IsAccessor: false);
        }

        if (!IsInterfaceVisible(containingType))
            return new MethodImplementation(declaration, name, IsVisible: false, IsAccessor: false);

        if (FindMethodDefinition(declaration) is { } definition)
        {
            var isVisible = ReferenceEquals(definition.Module, _assemblyResolver.MainModule)
                ? IsVisible(definition.Attributes)
                : (definition.Attributes & MethodAttributes.MemberAccessMask) is MethodAttributes.Public or MethodAttributes.Family or MethodAttributes.FamORAssem;
            return new MethodImplementation(declaration, name, isVisible, IsAccessor: definition.Attributes.HasFlag(MethodAttributes.SpecialName) && !IsOperatorName(name));
        }

        // The assembly that declares the interface cannot be found
        var isAccessor = name.StartsWith("get_", StringComparison.Ordinal) ||
                         name.StartsWith("set_", StringComparison.Ordinal) ||
                         name.StartsWith("add_", StringComparison.Ordinal) ||
                         name.StartsWith("remove_", StringComparison.Ordinal);
        return new MethodImplementation(declaration, name, IsVisible: true, isAccessor);
    }

    private (MetadataModule Module, MethodAttributes Attributes)? FindMethodDefinition(EntityHandle handle)
    {
        var mainModule = _assemblyResolver.MainModule;
        if (handle.Kind == HandleKind.MethodDefinition)
            return (mainModule, _metadataReader.GetMethodDefinition((MethodDefinitionHandle)handle).Attributes);

        var memberReference = _metadataReader.GetMemberReference((MemberReferenceHandle)handle);
        if (memberReference.GetKind() != MemberReferenceKind.Method)
            return null;

        var containingType = memberReference.Parent.Kind == HandleKind.TypeSpecification ? GetGenericTypeHandle((TypeSpecificationHandle)memberReference.Parent) : memberReference.Parent;
        if (_assemblyResolver.ResolveTypeDefinition(mainModule, containingType) is not { } type)
            return null;

        var name = _metadataReader.GetString(memberReference.Name);
        var parameterCount = GetParameterCount(_metadataReader, memberReference.Signature);
        var isMainModule = ReferenceEquals(type.Module, mainModule);
        var reader = type.Module.Reader;
        MethodAttributes? result = null;
        foreach (var methodHandle in reader.GetTypeDefinition(type.Handle).GetMethods())
        {
            var method = reader.GetMethodDefinition(methodHandle);
            if (!reader.StringComparer.Equals(method.Name, name) || GetParameterCount(reader, method.Signature) != parameterCount)
                continue;

            // The signatures of two assemblies cannot be compared directly, so the most accessible overload is used
            if (isMainModule && _metadataReader.GetBlobContent(method.Signature).AsSpan().SequenceEqual(_metadataReader.GetBlobContent(memberReference.Signature).AsSpan()))
                return (type.Module, method.Attributes);

            if (result is null || GetAccessibilityRank(method.Attributes) > GetAccessibilityRank(result.Value))
            {
                result = method.Attributes;
            }
        }

        return result is null ? null : (type.Module, result.Value);
    }

    private PublicApiMemberReference? CreateExplicitMethodReference(TypeDefinitionHandle implementingTypeHandle, EntityHandle declaration)
    {
        if (!TryDecodeMethodDeclaration(implementingTypeHandle, declaration, out var containingType, out var name, out var signature))
            return null;

        var documentationId = DocumentationIdBuilder.GetMethodDocumentationId(
            DocumentationIdBuilder.GetTypeDefinitionName(containingType),
            name,
            signature.GenericParameterCount,
            [.. signature.ParameterTypes.Select(ToDocumentationParameter)],
            name is "op_Implicit" or "op_Explicit" or "op_CheckedExplicit" ? ToDocumentationType(signature.ReturnType) : null);
        return new PublicApiMemberReference(PublicApiSymbolKind.Method, containingType, name, documentationId);
    }

    private PublicApiMemberReference? CreateExplicitPropertyOrEventReference(TypeDefinitionHandle implementingTypeHandle, EntityHandle accessorDeclaration, PublicApiSymbolKind kind, bool removeLastParameter)
    {
        if (!TryDecodeMethodDeclaration(implementingTypeHandle, accessorDeclaration, out var containingType, out var accessorName, out var signature))
            return null;

        var separatorIndex = accessorName.IndexOf('_', StringComparison.Ordinal);
        if (separatorIndex < 0)
            return null;

        var name = accessorName[(separatorIndex + 1)..];
        var parameterTypes = signature.ParameterTypes;
        if (kind == PublicApiSymbolKind.Event)
        {
            parameterTypes = [];
        }
        else if (removeLastParameter && !parameterTypes.IsEmpty)
        {
            parameterTypes = parameterTypes.RemoveAt(parameterTypes.Length - 1);
        }

        var prefix = kind == PublicApiSymbolKind.Event ? "E:" : "P:";
        var documentationId = prefix + DocumentationIdBuilder.GetTypeDefinitionName(containingType) + "." + DocumentationIdBuilder.EscapeMemberName(name) + DocumentationIdBuilder.GetParameterList([.. parameterTypes.Select(ToDocumentationParameter)]);
        return new PublicApiMemberReference(kind, containingType, name, documentationId);
    }

    private bool TryDecodeMethodDeclaration(TypeDefinitionHandle implementingTypeHandle, EntityHandle declaration, out PublicApiNamedTypeReference containingType, out string name, out MethodSignature<RawType> signature)
    {
        switch (declaration.Kind)
        {
            case HandleKind.MemberReference:
                {
                    var memberReference = _metadataReader.GetMemberReference((MemberReferenceHandle)declaration);
                    if (memberReference.GetKind() != MemberReferenceKind.Method ||
                        TypeReferenceBuilder.Build(DecodeTypeFromEntityHandle(memberReference.Parent, BuildGenericContext(implementingTypeHandle))) is not PublicApiNamedTypeReference parent)
                    {
                        break;
                    }

                    containingType = parent;
                    name = _metadataReader.GetString(memberReference.Name);

                    // The signature refers to the generic parameters of the declaring type definition, whose names are unknown
                    SignatureValidator.ValidateMember(memberReference.Signature);
                    signature = memberReference.DecodeMethodSignature(_typeProvider, default);
                    return true;
                }

            case HandleKind.MethodDefinition:
                {
                    var methodHandle = (MethodDefinitionHandle)declaration;
                    var method = _metadataReader.GetMethodDefinition(methodHandle);
                    var declaringTypeHandle = method.GetDeclaringType();
                    containingType = TypeReferenceBuilder.BuildNamed(_typeProvider.GetTypeFromDefinition(_metadataReader, declaringTypeHandle, IsValueTypeDefinition(declaringTypeHandle)));
                    name = _metadataReader.GetString(method.Name);
                    SignatureValidator.ValidateMember(method.Signature);
                    signature = method.DecodeSignature(_typeProvider, BuildGenericContext(declaringTypeHandle, methodHandle));
                    return true;
                }
        }

        containingType = null!;
        name = string.Empty;
        signature = default;
        return false;
    }

    private static string ToDocumentationParameter(RawType type)
    {
        return type is RawType.ByReference byReference
            ? ToDocumentationType(byReference.ElementType) + "@"
            : ToDocumentationType(type);
    }

    private static string ToDocumentationType(RawType type) => DocumentationIdBuilder.GetTypeName(TypeReferenceBuilder.Build(type));
}
