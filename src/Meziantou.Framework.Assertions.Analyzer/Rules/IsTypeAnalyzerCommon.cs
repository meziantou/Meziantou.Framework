using Meziantou.Framework.Roslyn;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Meziantou.Framework.Analyzers.Assertions;

/// <summary>
/// Detects <c>Assert.IsType</c> and <c>Assert.IsNotType</c> with a type that no object can have exactly: an interface, an
/// abstract class or a static class. The first one always fails, and the second one always succeeds.
/// </summary>
internal static class IsTypeAnalyzerCommon
{
    internal static bool TryGetMatch(IInvocationOperation invocationOperation, INamedTypeSymbol assertType, out IsTypeMatch match)
    {
        if (AssertionsAnalyzerHelpers.IsAssertExactTypeInvocation(invocationOperation, assertType) && TryGetExpectedType(invocationOperation, out var expectedType))
        {
            var isStatic = IsStaticClass(expectedType);
            if (isStatic || expectedType.IsAbstract)
            {
                match = new IsTypeMatch(expectedType, isStatic, invocationOperation.TargetMethod.Name is "IsType" ? "IsAssignableTo" : "IsNotAssignableTo");
                return true;
            }
        }

        match = default;
        return false;
    }

    private static bool TryGetExpectedType(IInvocationOperation invocationOperation, [NotNullWhen(true)] out INamedTypeSymbol? expectedType)
    {
        if (invocationOperation.TargetMethod.TypeArguments is [INamedTypeSymbol typeArgument])
        {
            expectedType = typeArgument;
            return true;
        }

        foreach (var argument in invocationOperation.Arguments)
        {
            if (argument.Parameter?.Ordinal is not 0)
                continue;

            var operation = argument.Value.UnwrapImplicitConversions();
            if (operation is ITypeOfOperation { TypeOperand: INamedTypeSymbol typeOfSymbol })
            {
                expectedType = typeOfSymbol;
                return true;
            }
        }

        expectedType = null;
        return false;
    }

    private static bool IsStaticClass(INamedTypeSymbol type)
    {
        if (type.IsStatic || type is { TypeKind: TypeKind.Class, IsAbstract: true, IsSealed: true })
            return true;

        foreach (var syntaxReference in type.DeclaringSyntaxReferences)
        {
            if (syntaxReference.GetSyntax() is ClassDeclarationSyntax declaration &&
                declaration.Modifiers.Any(SyntaxKind.StaticKeyword))
            {
                return true;
            }
        }

        return false;
    }

    /// <param name="ExpectedType">The type that no object has exactly.</param>
    /// <param name="IsStatic">Whether the type is a static class.</param>
    /// <param name="AssertionMethodName">The assertion that supports interfaces and abstract classes.</param>
    internal readonly record struct IsTypeMatch(INamedTypeSymbol ExpectedType, bool IsStatic, string AssertionMethodName);
}
