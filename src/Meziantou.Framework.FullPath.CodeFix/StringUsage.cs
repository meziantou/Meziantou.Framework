using System.Diagnostics.CodeAnalysis;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Meziantou.Framework.Analyzers.FullPath;

/// <summary>Determines whether the code around a string expression keeps its meaning when the expression becomes a <c>FullPath</c>.</summary>
internal static class StringUsage
{
    /// <summary>Reports whether a string expression can be replaced with a <c>FullPath</c> one.</summary>
    /// <param name="operation">The string expression.</param>
    /// <param name="analyzerContext">The types of the compilation.</param>
    /// <param name="lastSegment">The value that ends the string, when a <c>FullPath</c> can remove its end: a directory separator, a dot or a space.</param>
    /// <remarks>
    /// <c>FullPath</c> converts implicitly to <see cref="string"/>, so the replacement is valid where a string is required.
    /// It is not valid where the type of the expression matters, such as the receiver of a member, the operand of <c>??</c>
    /// or of <c>is</c>, or an inferred type. Only the usages known to be valid are accepted.
    /// </remarks>
    public static bool AcceptsFullPath(IOperation operation, FullPathContext analyzerContext, IOperation? lastSegment = null)
    {
        var pathEnd = lastSegment is null ? PathEnd.Name : GetPathEnd(lastSegment);
        return pathEnd is not PathEnd.Removed && AcceptsFullPathCore(operation, analyzerContext, pathEnd);
    }

    /// <summary>Reports whether the expression has the same meaning as an argument of a string parameter and as the right operand of <c>/</c>.</summary>
    public static bool CanBeOperandOfDivision(IOperation operation)
    {
        // These expressions take their type from the parameter
        return operation.Syntax is ExpressionSyntax expression &&
            !expression.IsKind(SyntaxKind.DefaultLiteralExpression) &&
            !expression.IsKind(SyntaxKind.ImplicitObjectCreationExpression);
    }

    private static bool AcceptsFullPathCore(IOperation operation, FullPathContext analyzerContext, PathEnd pathEnd)
    {
        var parent = operation.Parent;
        switch (parent)
        {
            case IParenthesizedOperation:
                return AcceptsFullPathCore(parent, analyzerContext, pathEnd);

            case IConversionOperation conversionOperation:
                // An object would hold a FullPath instead of a string
                return conversionOperation.Type?.SpecialType is SpecialType.System_String &&
                    (!conversionOperation.IsImplicit || AcceptsFullPathCore(conversionOperation, analyzerContext, pathEnd));

            case IArgumentOperation argumentOperation:
                return AcceptsFullPath(argumentOperation);

            case IVariableInitializerOperation:
                return !IsImplicitlyTypedVariable(parent);

            case IFieldInitializerOperation or IPropertyInitializerOperation:
                return true;

            case ISimpleAssignmentOperation assignmentOperation:
                // The type of a property of an anonymous type is the type of its value
                return assignmentOperation.Value == operation && assignmentOperation.Target is not IPropertyReferenceOperation { Property.ContainingType.IsAnonymousType: true };

            case ICompoundAssignmentOperation assignmentOperation:
                return assignmentOperation.Value == operation;

            case ICoalesceAssignmentOperation assignmentOperation:
                return assignmentOperation.Value == operation;

            case ICoalesceOperation coalesceOperation:
                return coalesceOperation.WhenNull == operation;

            case IConditionalOperation conditionalOperation:
                // 'null' has no type in common with FullPath
                return !IsNull(conditionalOperation.WhenTrue) && !IsNull(conditionalOperation.WhenFalse) && AcceptsFullPathCore(conditionalOperation, analyzerContext, pathEnd);

            case ISwitchExpressionArmOperation { Parent: ISwitchExpressionOperation switchOperation }:
                return !switchOperation.Arms.Any(arm => IsNull(arm.Value)) && AcceptsFullPathCore(switchOperation, analyzerContext, pathEnd);

            case IInterpolationOperation { Parent: IInterpolatedStringOperation interpolatedString }:
                if (pathEnd is PathEnd.NavigationSegment && interpolatedString.Parts[^1] != parent)
                    return false;

                // A FormattableString holds the values
                return interpolatedString.Parent is not IConversionOperation conversion || conversion.Type?.SpecialType is SpecialType.System_String;

            case IBinaryOperation binaryOperation:
                return AcceptsFullPath(binaryOperation, operation, analyzerContext, pathEnd);

            case IArrayInitializerOperation { Parent: IArrayCreationOperation arrayOperation }:
                return arrayOperation.Syntax is not ImplicitArrayCreationExpressionSyntax && !IsInferredArgument(arrayOperation);

            case ICollectionExpressionOperation:
                return !IsInferredArgument(parent);

            case IReturnOperation:
                return AcceptsFullPathAsReturnValue(parent);

            default:
                return false;
        }
    }

    private static bool AcceptsFullPath(IArgumentOperation argumentOperation)
    {
        if (argumentOperation.Parameter is not { } parameter)
            return false;

        // The receiver of an extension method is not converted
        if (argumentOperation is { Syntax: not ArgumentSyntax, Parent: IInvocationOperation { TargetMethod.IsExtensionMethod: true } } && parameter.Ordinal is 0)
            return false;

        return !ContainsMethodTypeParameter(parameter.OriginalDefinition.Type);
    }

    private static bool AcceptsFullPath(IBinaryOperation binaryOperation, IOperation operation, FullPathContext analyzerContext, PathEnd pathEnd)
    {
        var otherOperand = analyzerContext.UnwrapToFullPath(binaryOperation.LeftOperand == operation ? binaryOperation.RightOperand : binaryOperation.LeftOperand);
        switch (binaryOperation.OperatorKind)
        {
            case BinaryOperatorKind.Equals or BinaryOperatorKind.NotEquals:
                // A FullPath is never null, and the comparison of two FullPath can ignore the case
                return !IsNull(otherOperand) && !analyzerContext.IsFullPathType(otherOperand.Type);

            case BinaryOperatorKind.Add when binaryOperation.RightOperand == operation:
                return true;

            case BinaryOperatorKind.Add:
                // FullPath.operator + takes a string. It normalizes the path, so 'Path.Combine(root, "dir") + "/"' would lose
                // its separator, and a check such as 'path.StartsWith(Path.Combine(root, "dir") + "/")' would accept "dir-secret".
                if (otherOperand.Type?.SpecialType is not SpecialType.System_String && !analyzerContext.IsFullPathType(otherOperand.Type) && !IsNull(otherOperand))
                    return pathEnd is PathEnd.Name;

                return pathEnd is PathEnd.Name &&
                    otherOperand.ConstantValue.Value is string { Length: > 0 } suffix &&
                    suffix.IndexOfAny(['/', '\\']) < 0 &&
                    suffix[^1] is not ('.' or ' ') &&
                    AcceptsFullPathCore(binaryOperation, analyzerContext, PathEnd.Name);

            default:
                return false;
        }
    }

    private static bool AcceptsFullPathAsReturnValue(IOperation returnOperation)
    {
        var function = returnOperation.Parent;
        while (function is not (null or ILocalFunctionOperation or IAnonymousFunctionOperation))
        {
            function = function.Parent;
        }

        if (function is not IAnonymousFunctionOperation || function.Syntax is ParenthesizedLambdaExpressionSyntax { ReturnType: not null })
            return true;

        // The return type of a lambda can be inferred from its value
        var usage = function.Parent;
        while (usage is IDelegateCreationOperation or IConversionOperation or IParenthesizedOperation)
        {
            usage = usage.Parent;
        }

        return usage switch
        {
            IArgumentOperation { Parameter: { } parameter } => GetDelegateReturnType(parameter.OriginalDefinition.Type) is { } returnType && !ContainsMethodTypeParameter(returnType),
            IVariableInitializerOperation => !IsImplicitlyTypedVariable(usage),
            IFieldInitializerOperation or IPropertyInitializerOperation or IAssignmentOperation or IReturnOperation => true,
            _ => false,
        };
    }

    private static ITypeSymbol? GetDelegateReturnType(ITypeSymbol type)
    {
        // Expression<Func<...>>
        if (type is INamedTypeSymbol { TypeKind: not TypeKind.Delegate, TypeArguments: [INamedTypeSymbol { TypeKind: TypeKind.Delegate } delegateType] })
            return delegateType.DelegateInvokeMethod?.ReturnType;

        return (type as INamedTypeSymbol)?.DelegateInvokeMethod?.ReturnType;
    }

    /// <summary>Reports whether the collection is an argument whose type is inferred from its elements.</summary>
    private static bool IsInferredArgument(IOperation collection)
    {
        var parent = collection.Parent;
        while (parent is IConversionOperation)
        {
            parent = parent.Parent;
        }

        return parent is IArgumentOperation argumentOperation && (argumentOperation.Parameter is not { } parameter || ContainsMethodTypeParameter(parameter.OriginalDefinition.Type));
    }

    private static bool ContainsMethodTypeParameter(ITypeSymbol type)
    {
        return type switch
        {
            ITypeParameterSymbol { TypeParameterKind: TypeParameterKind.Method } => true,
            IArrayTypeSymbol arrayType => ContainsMethodTypeParameter(arrayType.ElementType),
            INamedTypeSymbol namedType => namedType.TypeArguments.Any(ContainsMethodTypeParameter),
            _ => false,
        };
    }

    private static bool IsImplicitlyTypedVariable(IOperation initializer)
    {
        return initializer.Syntax.Parent is VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax { Type.IsVar: true } };
    }

    private static bool IsNull([NotNullWhen(true)] IOperation? operation) => operation?.ConstantValue is { HasValue: true, Value: null };

    private static PathEnd GetPathEnd(IOperation lastSegment)
    {
        if (lastSegment.ConstantValue.Value is string value && value[(value.LastIndexOfAny(['/', '\\']) + 1)..] is "." or "..")
            return PathEnd.NavigationSegment;

        return GetLastCharacter(lastSegment) switch
        {
            null => PathEnd.Unknown,
            '/' or '\\' or '.' or ' ' => PathEnd.Removed,
            _ => PathEnd.Name,
        };
    }

    /// <summary>Returns the last character of a string, or <see langword="null"/> when it is not known.</summary>
    private static char? GetLastCharacter(IOperation operation)
    {
        if (operation.ConstantValue is { HasValue: true, Value: var value })
        {
            return value switch
            {
                char c => c,
                string { Length: > 0 } text => text[^1],

                // The previous segment ends the path
                _ => null,
            };
        }

        return operation switch
        {
            IConversionOperation conversionOperation => GetLastCharacter(conversionOperation.Operand),
            IParenthesizedOperation parenthesizedOperation => GetLastCharacter(parenthesizedOperation.Operand),
            IBinaryOperation { OperatorKind: BinaryOperatorKind.Add } binaryOperation => GetLastCharacter(binaryOperation.RightOperand),
            IInterpolatedStringOperation { Parts: [.., IInterpolatedStringTextOperation text] } => GetLastCharacter(text.Text),
            IInterpolatedStringOperation { Parts: [.., IInterpolationOperation { FormatString: null } interpolation] } => GetLastCharacter(interpolation.Expression),
            IFieldReferenceOperation { Field: { Name: "DirectorySeparatorChar" or "AltDirectorySeparatorChar", ContainingType.Name: "Path" } } => '/',
            _ => null,
        };
    }

    /// <summary>Describes the end of the string, which a <c>FullPath</c> normalizes before a text is added after it.</summary>
    private enum PathEnd
    {
        /// <summary>The path ends with a name that is not changed.</summary>
        Name,

        /// <summary>The path may end with a separator.</summary>
        Unknown,

        /// <summary>The path ends with <c>.</c> or <c>..</c>. It names the same folder, unless a text follows it.</summary>
        NavigationSegment,

        /// <summary>The path ends with a separator, or with a dot or a space that Windows removes.</summary>
        Removed,
    }
}
