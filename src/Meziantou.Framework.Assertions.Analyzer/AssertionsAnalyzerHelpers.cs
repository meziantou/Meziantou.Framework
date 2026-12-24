using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Meziantou.Framework.Analyzers.Assertions;

internal static class AssertionsAnalyzerHelpers
{
    public const string AssertMetadataName = "Meziantou.Framework.Assertions.Assert";
    public const string CSharpUnionAttributeMetadataName = "System.Runtime.CompilerServices.UnionAttribute";
    public const string CSharpUnionInterfaceMetadataName = "System.Runtime.CompilerServices.IUnion";

    public static bool IsAssertReferenceEqualsInvocation(IInvocationOperation invocationOperation, INamedTypeSymbol assertType)
    {
        return invocationOperation.TargetMethod is { IsStatic: true, Name: "ReferenceEquals" } targetMethod &&
            SymbolEqualityComparer.Default.Equals(targetMethod.ContainingType, assertType);
    }

    public static bool IsAssertExactTypeInvocation(IInvocationOperation invocationOperation, INamedTypeSymbol assertType)
    {
        return invocationOperation.TargetMethod is { IsStatic: true, Name: "IsType" or "IsNotType" } targetMethod &&
            SymbolEqualityComparer.Default.Equals(targetMethod.ContainingType, assertType);
    }

    /// <summary>
    /// Whether the operation is the <c>base</c> keyword, which can only be used to access a member: it cannot be the
    /// argument of an assertion.
    /// </summary>
    public static bool IsBaseReference(IOperation operation)
    {
        return operation is IInstanceReferenceOperation { Syntax: BaseExpressionSyntax };
    }

    /// <summary>
    /// Whether <c>Assert.Equal</c> may find two values of this type equal while <see cref="object.Equals(object)"/> finds
    /// them different. <c>Assert.Equal</c> compares the collections and the memories item by item, the pairs and the tuples
    /// component by component, and the boxed numbers by value.
    /// </summary>
    /// <param name="type">The static type of the values.</param>
    /// <param name="includeOpenClasses">
    /// Whether to include the classes that are not sealed. A derived type could be a collection.
    /// </param>
    public static bool MayBeComparedByContent([NotNullWhen(false)] ITypeSymbol? type, bool includeOpenClasses)
    {
        switch (type)
        {
            case null or IArrayTypeSymbol or IDynamicTypeSymbol or ITypeParameterSymbol or IErrorTypeSymbol:
                return true;

            // Assert.Equal compares strings as strings, never as sequences of characters
            case { SpecialType: SpecialType.System_String }:
                return false;

            // Any value can be converted to these types
            case { SpecialType: SpecialType.System_Object or SpecialType.System_ValueType or SpecialType.System_Enum } or { TypeKind: TypeKind.Interface }:
                return true;
        }

        if (type.AllInterfaces.Any(interfaceType => interfaceType.SpecialType is SpecialType.System_Collections_IEnumerable))
            return true;

        if (type is INamedTypeSymbol { IsGenericType: true } namedType)
        {
            if (IsMemory(namedType))
                return true;

            if (namedType.OriginalDefinition.SpecialType is SpecialType.System_Nullable_T || IsPairOrTuple(namedType))
                return namedType.TypeArguments.Any(typeArgument => MayBeComparedByContent(typeArgument, includeOpenClasses));
        }

        return includeOpenClasses && type is { IsValueType: false, IsSealed: false };

        static bool IsMemory(INamedTypeSymbol type)
        {
            return type is { MetadataName: "Memory`1" or "ReadOnlyMemory`1", ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } };
        }

        static bool IsPairOrTuple(INamedTypeSymbol type)
        {
            return type is
                { IsTupleType: true } or
                { Name: "Tuple", ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } } or
                {
                    MetadataName: "KeyValuePair`2",
                    ContainingNamespace: { Name: "Generic", ContainingNamespace: { Name: "Collections", ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } } },
                };
        }
    }

    /// <summary>
    /// Whether the operation converts an array to a span, such as in <c>array.Contains(1)</c>, where C# 14 binds to an
    /// extension method of <c>MemoryExtensions</c>.
    /// </summary>
    public static bool IsArrayToSpanConversion(IConversionOperation conversion)
    {
        return conversion is
        {
            IsImplicit: true,
            Operand.Type: IArrayTypeSymbol,
            Type: INamedTypeSymbol { MetadataName: "Span`1" or "ReadOnlySpan`1", ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } },
        };
    }

    public static bool IsValueType(ITypeSymbol? type)
    {
        return type?.IsValueType == true;
    }

    public static bool IsNonNullableValueType(ITypeSymbol? type, INamedTypeSymbol? unionAttributeType, INamedTypeSymbol? unionInterfaceType)
    {
        return type is { IsValueType: true } &&
               !IsNullableValueType(type) &&
               !IsCSharpUnionType(type, unionAttributeType, unionInterfaceType);
    }

    private static bool IsNullableValueType(ITypeSymbol type)
    {
        return type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T;
    }

    private static bool IsCSharpUnionType(ITypeSymbol type, INamedTypeSymbol? unionAttributeType, INamedTypeSymbol? unionInterfaceType)
    {
        if (IsCSharpUnionDeclaration(type))
            return true;

        if (unionAttributeType is not null)
        {
            foreach (var attribute in type.GetAttributes())
            {
                if (SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, unionAttributeType))
                    return true;
            }
        }

        return unionInterfaceType is not null &&
               type.AllInterfaces.Contains(unionInterfaceType, SymbolEqualityComparer.Default);
    }

    private static bool IsCSharpUnionDeclaration(ITypeSymbol type)
    {
        // When updating to a newer version of Roslyn, this check may need to be updated to use a different syntax kind.
        foreach (var syntaxReference in type.DeclaringSyntaxReferences)
        {
            if (syntaxReference.GetSyntax().IsKind((SyntaxKind)9082 /* UnionDeclaration */))
                return true;
        }

        return false;
    }
}
