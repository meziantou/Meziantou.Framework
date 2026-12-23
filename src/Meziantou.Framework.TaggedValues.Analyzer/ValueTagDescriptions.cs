using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Meziantou.Framework.TaggedValues.Analyzer;

/// <summary>
/// Describes symbols and expressions in diagnostic messages, so the build output alone is enough to act on.
/// </summary>
internal static class ValueTagDescriptions
{
    private const int MaxExpressionLength = 50;

    public static string Describe(IOperation operation)
    {
        while (operation is IConversionOperation { IsImplicit: true } or IAwaitOperation)
        {
            operation = operation is IConversionOperation conversion ? conversion.Operand : ((IAwaitOperation)operation).Operation;
        }

        switch (operation)
        {
            case IFieldReferenceOperation fieldReference:
                return DescribeSymbol(fieldReference.Field);

            case IPropertyReferenceOperation rangeVariable when TagResolver.IsRangeVariable(rangeVariable):
                return "range variable '" + rangeVariable.Property.Name + "'";

            // The operand of the pattern, whose syntax is the name of the property that reads it, e.g. IsNew in value is { IsNew: true }
            case IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.PatternInput }:
                return "the matched value";

            // The tags of list[0] come from list, so 'indexer List.this[]' would not say which list
            case IPropertyReferenceOperation propertyReference when !TagResolver.ContainsTypeParameter(propertyReference.Property.OriginalDefinition.Type):
                return DescribeSymbol(propertyReference.Property);

            case IParameterReferenceOperation parameterReference:
                return DescribeSymbol(parameterReference.Parameter);

            case ILocalReferenceOperation localReference:
                return DescribeSymbol(localReference.Local);

            // The tags of ids.First() come from ids, so 'the return value of Enumerable.First' would not say which collection
            case IInvocationOperation invocation when !TagResolver.ContainsTypeParameter(invocation.TargetMethod.OriginalDefinition.ReturnType):
                return DescribeSymbol(invocation.TargetMethod);

            // Like the indexer or the Slice method that list[^1] and span[1..] call
            case IImplicitIndexerReferenceOperation { IndexerSymbol: IPropertySymbol indexer } when !TagResolver.ContainsTypeParameter(indexer.OriginalDefinition.Type):
                return DescribeSymbol(indexer);

            case IImplicitIndexerReferenceOperation { IndexerSymbol: IMethodSymbol sliceMethod } when !TagResolver.ContainsTypeParameter(sliceMethod.OriginalDefinition.ReturnType):
                return DescribeSymbol(sliceMethod);

            case IPropertyReferenceOperation or IInvocationOperation:
                return DescribeExpression(operation, operation switch
                {
                    IPropertyReferenceOperation propertyReference => DescribeSymbol(propertyReference.Property),
                    _ => DescribeSymbol(((IInvocationOperation)operation).TargetMethod),
                });
        }

        return DescribeExpression(operation, "the value");
    }

    private static string DescribeExpression(IOperation operation, string fallback)
    {
        var text = operation.Syntax.ToString();
        if (text.Length <= MaxExpressionLength && text.IndexOf("\n", StringComparison.Ordinal) < 0)
            return "'" + text + "'";

        return fallback;
    }

    public static string DescribeSymbol(ISymbol symbol, bool qualified = false)
    {
        return TagResolver.GetTaggedSymbol(symbol) switch
        {
            IFieldSymbol field => "field '" + GetContainingTypeName(field, qualified) + field.Name + "'",
            IPropertySymbol { IsIndexer: true } indexer => "indexer '" + GetContainingTypeName(indexer, qualified) + "this[]'",
            IPropertySymbol property => "property '" + GetContainingTypeName(property, qualified) + property.Name + "'",
            IParameterSymbol { ContainingSymbol: IMethodSymbol { MethodKind: MethodKind.AnonymousFunction } } parameter => "parameter '" + parameter.Name + "' of the lambda",
            IParameterSymbol { ContainingSymbol: IMethodSymbol method } parameter => "parameter '" + parameter.Name + "' of '" + GetMethodName(method) + "'",
            IParameterSymbol { ContainingSymbol: INamedTypeSymbol { ExtensionParameter: not null } extensionBlock } parameter => "parameter '" + parameter.Name + "' of the extension block of '" + GetTypeName(extensionBlock) + "'",
            IParameterSymbol parameter => "parameter '" + parameter.Name + "'",
            ILocalSymbol local => "local '" + local.Name + "'",
            IMethodSymbol { MethodKind: MethodKind.AnonymousFunction } => "the return value of the lambda",
            IMethodSymbol method => "the return value of '" + GetMethodName(method) + "'",
            _ => "'" + symbol.Name + "'",
        };
    }

    /// <summary>
    /// Returns where the declaration of <paramref name="symbol"/> is, relative to the file the diagnostic is reported in.
    /// Another file is named without its directory, so the message does not depend on the machine that builds the code.
    /// </summary>
    public static string GetSite(ISymbol symbol, SyntaxTree? reportTree)
    {
        foreach (var location in symbol.Locations)
        {
            if (!location.IsInSource || location.SourceTree is null)
                continue;

            var line = location.GetLineSpan().StartLinePosition.Line + 1;
            if (location.SourceTree == reportTree)
                return " (line " + line.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")";

            return " (" + GetFileName(location.SourceTree.FilePath) + ":" + line.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")";
        }

        return "";
    }

    private static string GetFileName(string path)
    {
        // Path.GetFileName only splits on the separators of the current platform
        var index = path.LastIndexOfAny(['/', '\\']);
        return index < 0 ? path : path.Substring(index + 1);
    }

    private static string GetContainingTypeName(ISymbol symbol, bool qualified)
    {
        if (symbol.ContainingType is null || symbol.ContainingType.IsAnonymousType)
            return "";

        return (qualified ? GetNamedType(symbol.ContainingType).ToDisplayString() : GetTypeName(symbol.ContainingType)) + ".";
    }

    /// <summary>
    /// Returns the name of a type, or of the static class that contains it for an extension block, which has no name.
    /// </summary>
    private static string GetTypeName(INamedTypeSymbol type)
    {
        return GetNamedType(type).Name;
    }

    private static INamedTypeSymbol GetNamedType(INamedTypeSymbol type)
    {
        return type is { ExtensionParameter: not null, ContainingType: { } containingType } ? containingType : type;
    }

    public static string GetMethodName(IMethodSymbol method)
    {
        if (method.MethodKind is MethodKind.LocalFunction)
            return method.Name;

        var containingTypeName = method.ContainingType is { } containingType ? GetTypeName(containingType) : "";
        return method.MethodKind switch
        {
            MethodKind.Constructor or MethodKind.StaticConstructor => containingTypeName + "." + containingTypeName,
            MethodKind.PropertyGet or MethodKind.PropertySet when method.AssociatedSymbol is not null => containingTypeName + "." + method.AssociatedSymbol.Name,
            _ => containingTypeName + "." + method.Name,
        };
    }
}
