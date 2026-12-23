using System.Collections.Immutable;
using Meziantou.Framework.Roslyn;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Operations;

namespace Meziantou.Framework.FastEnumGenerator;

internal static class FastEnumAnalyzerCommon
{
    internal const string FastEnumAttributeMetadataName = "Meziantou.Framework.Annotations.FastEnumAttribute";

    internal static ImmutableHashSet<INamedTypeSymbol> GetFastEnumTypes(Compilation compilation, INamedTypeSymbol fastEnumAttribute)
    {
        var result = ImmutableHashSet.CreateBuilder<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var attribute in compilation.Assembly.GetAttributes())
        {
            if (!SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, fastEnumAttribute))
                continue;

            if (attribute.ConstructorArguments.Length != 1 || attribute.ConstructorArguments[0].Value is not INamedTypeSymbol enumType)
                continue;

            if (!IsSupportedEnumType(enumType) || !TryGetExtensionMethodNamespace(attribute, out _))
                continue;

            _ = result.Add(enumType);
        }

        return result.ToImmutable();
    }

    /// <summary>
    /// Resolves the namespaces the generated classes of an enum are emitted into, so a code fix can add the matching
    /// using directive. There is one per <c>ExtensionMethodNamespace</c>; it is the enum's namespace when it is not set.
    /// The global namespace is <see langword="null"/>.
    /// </summary>
    internal static List<string?> GetGeneratedNamespaces(Compilation compilation, INamedTypeSymbol fastEnumAttribute, INamedTypeSymbol enumType)
    {
        var result = new List<string?>();
        foreach (var attribute in compilation.Assembly.GetAttributes())
        {
            if (!SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, fastEnumAttribute))
                continue;

            if (attribute.ConstructorArguments.Length != 1 || !SymbolEqualityComparer.Default.Equals(attribute.ConstructorArguments[0].Value as INamedTypeSymbol, enumType))
                continue;

            if (TryGetExtensionMethodNamespace(attribute, out var extensionMethodNamespace))
            {
                result.Add(extensionMethodNamespace ?? GetNamespace(enumType));
            }
        }

        return result;
    }

    /// <summary>
    /// Gets the namespace set by <c>ExtensionMethodNamespace</c>, with its keywords escaped, or <see langword="null"/>
    /// when it is not set.
    /// </summary>
    /// <returns><see langword="false"/> when the value is not the name of a namespace.</returns>
    internal static bool TryGetExtensionMethodNamespace(AttributeData attribute, out string? extensionMethodNamespace)
    {
        extensionMethodNamespace = null;
        var value = GetExtensionMethodNamespaceValue(attribute);
        if (value is null or "")
            return true;

        var segments = value.Split('.');
        for (var i = 0; i < segments.Length; i++)
        {
            var segment = segments[i].Trim();
            if (segment.StartsWith("@", StringComparison.Ordinal))
            {
                segment = segment.Substring(1);
            }

            if (!SyntaxFacts.IsValidIdentifier(segment))
                return false;

            segments[i] = EscapeIdentifier(segment);
        }

        extensionMethodNamespace = string.Join(".", segments);
        return true;
    }

    internal static string? GetExtensionMethodNamespaceValue(AttributeData attribute)
    {
        foreach (var argument in attribute.NamedArguments)
        {
            if (argument is { Key: "ExtensionMethodNamespace", Value.Value: string value })
                return value;
        }

        return null;
    }

    internal static string? GetNamespace(ITypeSymbol symbol)
    {
        string? result = null;
        for (var ns = symbol.ContainingNamespace; ns is { IsGlobalNamespace: false }; ns = ns.ContainingNamespace)
        {
            var name = EscapeIdentifier(ns.Name);
            result = result is null ? name : name + "." + result;
        }

        return result;
    }

    /// <summary>Identifiers may be named after C# keywords (<c>@class</c>), which must stay escaped when referenced.</summary>
    internal static string EscapeIdentifier(string name)
    {
        return SyntaxFacts.GetKeywordKind(name) is SyntaxKind.None ? name : "@" + name;
    }

    /// <summary>
    /// The generator skips enums it cannot emit code for. The analyzer must apply the same rule,
    /// otherwise it suggests members that were never generated.
    /// </summary>
    internal static bool IsSupportedEnumType(INamedTypeSymbol type)
    {
        return type.TypeKind is TypeKind.Enum && CanBeReferencedFromGeneratedCode(type) && HasEnumMembers(type);
    }

    /// <summary>
    /// A file-local enum is only visible in its file, and an enum nested in an open generic type
    /// (<c>typeof(Sample&lt;&gt;.Color)</c>) has no name.
    /// </summary>
    internal static bool CanBeReferencedFromGeneratedCode(INamedTypeSymbol type)
    {
        for (var current = type; current is not null; current = current.ContainingType)
        {
            if (current.IsFileLocal || current.IsUnboundGenericType)
                return false;
        }

        return true;
    }

    internal static bool HasEnumMembers(INamedTypeSymbol enumType)
    {
        foreach (var member in enumType.GetMembers())
        {
            if (member is IFieldSymbol { ConstantValue: not null })
                return true;
        }

        return false;
    }

    internal static FastEnumFeatures GetFeatures(Compilation compilation)
    {
        return new FastEnumFeatures(compilation.GetCSharpLanguageVersion().IsCSharp14OrGreater(), SupportsSpanResults(compilation), SupportsSpanParse(compilation));
    }

    /// <summary>The type is public, so that it can be the return type of a public member.</summary>
    internal static bool SupportsSpanResults(Compilation compilation)
    {
        return compilation.GetTypeByMetadataName("System.ReadOnlySpan`1") is { DeclaredAccessibility: Accessibility.Public };
    }

    /// <summary>
    /// The generic overloads that take a span exist since .NET 6. .NET Core 2.1 and .NET Standard 2.1 have a
    /// <c>ReadOnlySpan&lt;char&gt;</c>, but not these overloads.
    /// </summary>
    internal static bool SupportsSpanParse(Compilation compilation)
    {
        foreach (var member in compilation.GetSpecialType(SpecialType.System_Enum).GetMembers(nameof(Enum.TryParse)))
        {
            if (member is IMethodSymbol { IsGenericMethod: true, Parameters: [{ Type: var type }, ..] } && IsReadOnlySpanOfChar(type))
                return true;
        }

        return false;
    }

    internal static bool IsReadOnlySpanOfChar(ITypeSymbol type)
    {
        return type is INamedTypeSymbol { Name: "ReadOnlySpan", TypeArguments: [{ SpecialType: SpecialType.System_Char }], ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } };
    }

    /// <summary>
    /// Determines whether the operation is part of an expression tree. The tree must keep the <see cref="Enum"/> methods:
    /// a LINQ provider, such as Entity Framework Core, translates them but does not know the generated ones.
    /// </summary>
    internal static bool IsInExpressionTree(IOperation operation)
    {
        for (var current = operation.Parent; current is not null; current = current.Parent)
        {
            // Do not stop at the first function: a lambda nested in an expression tree is part of the tree. The clauses of
            // a query expression are anonymous functions too.
            if (current is IAnonymousFunctionOperation { Parent: { Type: INamedTypeSymbol type } } && IsExpressionType(type))
                return true;
        }

        return false;
    }

    /// <summary>The target of the conversion is <c>Expression&lt;TDelegate&gt;</c>, or one of its base classes.</summary>
    private static bool IsExpressionType(INamedTypeSymbol type)
    {
        return type is
        {
            Name: "Expression" or "LambdaExpression",
            ContainingType: null,
            ContainingNamespace: { Name: "Expressions", ContainingNamespace: { Name: "Linq", ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } } },
        };
    }

    internal static bool TryGetFastEnumInvocationMatch(IInvocationOperation invocationOperation, INamedTypeSymbol enumType, ImmutableHashSet<INamedTypeSymbol> fastEnumTypes, FastEnumFeatures features, out FastEnumInvocationMatch match)
    {
        if (!TryGetFastEnumInvocationMatchCore(invocationOperation, enumType, fastEnumTypes, out match))
            return false;

        if (!features.IsGenerated(match.MethodKind) || IsInExpressionTree(invocationOperation))
        {
            match = default;
            return false;
        }

        return true;
    }

    private static bool TryGetFastEnumInvocationMatchCore(IInvocationOperation invocationOperation, INamedTypeSymbol enumType, ImmutableHashSet<INamedTypeSymbol> fastEnumTypes, out FastEnumInvocationMatch match)
    {
        if (TryGetEnumToStringInvocationMatch(invocationOperation, fastEnumTypes, out match))
            return true;

        if (!TryGetSystemEnumMethodKind(invocationOperation.TargetMethod, enumType, out var methodKind))
        {
            match = default;
            return false;
        }

        if (!TryGetTargetEnumType(invocationOperation, out var targetEnumType))
        {
            match = default;
            return false;
        }

        if (!fastEnumTypes.Contains(targetEnumType))
        {
            match = default;
            return false;
        }

        match = new FastEnumInvocationMatch(methodKind, targetEnumType);
        return true;
    }

    private static bool TryGetEnumToStringInvocationMatch(IInvocationOperation invocationOperation, ImmutableHashSet<INamedTypeSymbol> fastEnumTypes, out FastEnumInvocationMatch match)
    {
        if (invocationOperation is
            {
                TargetMethod.Name: nameof(object.ToString),
                TargetMethod.IsStatic: false,
                Arguments.Length: 0,
                Instance.Type: INamedTypeSymbol { TypeKind: TypeKind.Enum } enumType,
            } &&
            fastEnumTypes.Contains(enumType))
        {
            match = new FastEnumInvocationMatch(FastEnumMethodKind.ToString, enumType);
            return true;
        }

        match = default;
        return false;
    }

    private static bool TryGetSystemEnumMethodKind(IMethodSymbol method, INamedTypeSymbol enumType, out FastEnumMethodKind methodKind)
    {
        if (!method.IsStatic || !SymbolEqualityComparer.Default.Equals(method.ContainingType, enumType))
        {
            methodKind = FastEnumMethodKind.None;
            return false;
        }

        // Unrecognized System.Enum members (Format, ToObject, GetUnderlyingType, TryFormat, ...) must map
        // to None. Mapping them to `default` previously made every one of them look like Enum.Parse.
        methodKind = method.Name switch
        {
            nameof(Enum.Parse) => FastEnumMethodKind.Parse,
            nameof(Enum.TryParse) => FastEnumMethodKind.TryParse,
            nameof(Enum.GetNames) => FastEnumMethodKind.GetNames,
            nameof(Enum.GetValues) => FastEnumMethodKind.GetValues,
            nameof(Enum.GetName) => FastEnumMethodKind.GetName,
            nameof(Enum.IsDefined) => FastEnumMethodKind.IsDefined,
            _ => FastEnumMethodKind.None,
        };

        return methodKind is not FastEnumMethodKind.None;
    }

    private static bool TryGetTargetEnumType(IInvocationOperation invocationOperation, out INamedTypeSymbol targetEnumType)
    {
        if (invocationOperation.TargetMethod.IsGenericMethod &&
            invocationOperation.TargetMethod.TypeArguments.Length >= 1 &&
            invocationOperation.TargetMethod.TypeArguments[0] is INamedTypeSymbol { TypeKind: TypeKind.Enum } typeArgument)
        {
            targetEnumType = typeArgument;
            return true;
        }

        if (invocationOperation.Arguments.Length > 0 &&
            UnwrapConversion(invocationOperation.Arguments[0].Value) is ITypeOfOperation { TypeOperand: INamedTypeSymbol { TypeKind: TypeKind.Enum } typeOfOperation })
        {
            targetEnumType = typeOfOperation;
            return true;
        }

        targetEnumType = null!;
        return false;
    }

    internal static bool HasTypeOfFirstArgument(IInvocationOperation invocationOperation)
    {
        return invocationOperation.Arguments.Length > 0 && UnwrapConversion(invocationOperation.Arguments[0].Value) is ITypeOfOperation;
    }

    private static IOperation UnwrapConversion(IOperation operation)
    {
        while (operation is IConversionOperation conversionOperation)
        {
            operation = conversionOperation.Operand;
        }

        return operation;
    }
}
