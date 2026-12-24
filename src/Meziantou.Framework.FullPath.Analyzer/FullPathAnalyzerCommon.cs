using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;
using Meziantou.Framework.Roslyn;

namespace Meziantou.Framework.Analyzers.FullPath;

internal static class FullPathAnalyzerCommon
{
    internal const string PathGetFullPathDiagnosticId = "MFFP0001";
    internal const string DivisionWithFullPathRightDiagnosticId = "MFFP0002";
    internal const string PathGetFullPathWithFullPathBaseDiagnosticId = "MFFP0003";
    internal const string PathCombineWithFullPathDiagnosticId = "MFFP0004";
    internal const string PathGetFileNameWithFullPathDiagnosticId = "MFFP0005";
    internal const string PathGetFileNameWithoutExtensionWithFullPathDiagnosticId = "MFFP0006";
    internal const string PathGetExtensionWithFullPathDiagnosticId = "MFFP0007";
    internal const string PathGetDirectoryNameWithFullPathDiagnosticId = "MFFP0008";
    internal const string PathChangeExtensionWithFullPathDiagnosticId = "MFFP0009";
    internal const string PathGetRelativePathWithFullPathDiagnosticId = "MFFP0010";
    internal const string MethodShouldReturnFullPathDiagnosticId = "MFFP0011";
    internal const string PropertyShouldReturnFullPathDiagnosticId = "MFFP0012";
    internal const string VariableShouldBeFullPathDiagnosticId = "MFFP0013";
    internal const string ParameterShouldBeFullPathDiagnosticId = "MFFP0014";
    internal const string CompareFullPathAsStringDiagnosticId = "MFFP0015";
    internal const string FullPathEqualsStringDiagnosticId = "MFFP0016";
    internal const string RedundantPathPredicateDiagnosticId = "MFFP0018";
    internal const string RedundantFromPathDiagnosticId = "MFFP0019";
    internal const string FromPathWithFileSystemInfoDiagnosticId = "MFFP0020";
    internal const string UseIsEmptyDiagnosticId = "MFFP0021";
    internal const string UseCreateParentDirectoryDiagnosticId = "MFFP0022";
    internal const string DirectoryGetParentWithFullPathDiagnosticId = "MFFP0023";
    internal const string UseFullPathFactoryDiagnosticId = "MFFP0024";

    /// <summary>
    /// Returns the underlying <c>FullPath</c> operation of an expression that produces its string representation,
    /// or the operation itself when it is not such an expression.
    /// </summary>
    /// <remarks>
    /// Handles the implicit conversion to <see cref="string"/>, the explicit cast, the <c>Value</c> and <c>RawValue</c>
    /// properties, and <c>ToString()</c>, so that <c>fullPath</c>, <c>(string)fullPath</c>, <c>fullPath.Value</c>,
    /// <c>fullPath.RawValue</c>, and <c>fullPath.ToString()</c> are all recognized.
    /// </remarks>
    internal static IOperation UnwrapToFullPath(IOperation operation, ITypeSymbol? fullPathType)
    {
        while (true)
        {
            switch (operation)
            {
                case IConversionOperation conversionOperation when conversionOperation.IsImplicit || IsFullPathType(conversionOperation.Operand.Type, fullPathType):
                    operation = conversionOperation.Operand;
                    break;

                case IPropertyReferenceOperation { Instance: not null } propertyReferenceOperation
                    when propertyReferenceOperation.Property.Name is "Value" or "RawValue" && IsFullPathType(propertyReferenceOperation.Instance.Type, fullPathType):
                    operation = propertyReferenceOperation.Instance;
                    break;

                case IInvocationOperation { Instance: not null } invocationOperation
                    when invocationOperation.TargetMethod is { Name: "ToString", Parameters.IsEmpty: true } && IsFullPathType(invocationOperation.Instance.Type, fullPathType):
                    operation = invocationOperation.Instance;
                    break;

                default:
                    return operation;
            }
        }
    }

    /// <summary>
    /// Returns the values passed to an invocation in the order of the parameters, expanding the implicit array or collection that the
    /// compiler creates for the expanded form of a <see langword="params"/> parameter.
    /// </summary>
    /// <remarks>
    /// <c>Path.Combine(a, "b", "c", "d", "e")</c> binds to <c>Path.Combine(params ReadOnlySpan&lt;string&gt;)</c> and has a
    /// single argument; this method returns its five elements instead.
    /// </remarks>
    internal static IEnumerable<IOperation> GetArgumentValues(IInvocationOperation invocationOperation)
    {
        // The arguments are in the order of the source, which is not the one of the parameters when they are named
        foreach (var argument in invocationOperation.Arguments.OrderBy(argument => argument.Parameter?.Ordinal))
        {
            switch (argument)
            {
                case { ArgumentKind: ArgumentKind.ParamArray, Value: IArrayCreationOperation { Initializer: { } initializer } }:
                    foreach (var elementValue in initializer.ElementValues)
                    {
                        yield return elementValue;
                    }

                    break;

                case { ArgumentKind: ArgumentKind.ParamCollection, Value: ICollectionExpressionOperation collectionExpressionOperation }:
                    foreach (var element in collectionExpressionOperation.Elements)
                    {
                        yield return element;
                    }

                    break;

                default:
                    yield return argument.Value;
                    break;
            }
        }
    }

    /// <summary>Returns the value passed to a parameter, or <see langword="null"/> when the method has no such parameter.</summary>
    internal static IOperation? GetArgumentValue(IInvocationOperation invocationOperation, int parameterOrdinal)
    {
        foreach (var argument in invocationOperation.Arguments)
        {
            if (argument.Parameter?.Ordinal == parameterOrdinal)
                return argument.Value;
        }

        return null;
    }

    internal static bool AreArgumentsInParameterOrder(IInvocationOperation invocationOperation)
    {
        var previousOrdinal = -1;
        foreach (var argument in invocationOperation.Arguments)
        {
            if (argument.Parameter is not { } parameter || parameter.Ordinal <= previousOrdinal)
                return false;

            previousOrdinal = parameter.Ordinal;
        }

        return true;
    }

    private static bool IsFullPathType(ITypeSymbol? typeSymbol, ITypeSymbol? fullPathType)
    {
        return SymbolEqualityComparer.Default.Equals(typeSymbol, fullPathType);
    }

    internal static bool CanChangeDeclaredType(this ISymbol symbol)
    {
        if (symbol.IsOverride || symbol.IsVirtual || symbol.IsAbstract)
            return false;

        return !symbol.IsOverrideOrInterfaceImplementation();
    }
}
