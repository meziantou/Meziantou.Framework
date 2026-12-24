using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;
using Meziantou.Framework.Roslyn;

namespace Meziantou.Framework.Analyzers.Assertions;

internal static class TrueFalseConditionMethodSelectionAnalyzerCommon
{
    internal static bool TryCreateSymbols(Compilation compilation, [NotNullWhen(true)] out Symbols? symbols)
    {
        var regexType = compilation.GetTypeByMetadataName("System.Text.RegularExpressions.Regex");
        var stringType = compilation.GetSpecialType(SpecialType.System_String);
        var enumerableType = compilation.GetTypeByMetadataName("System.Linq.Enumerable");
        var genericCollectionType = compilation.GetTypeByMetadataName("System.Collections.Generic.ICollection`1");
        var genericDictionaryType = compilation.GetTypeByMetadataName("System.Collections.Generic.IDictionary`2");
        var genericReadOnlyDictionaryType = compilation.GetTypeByMetadataName("System.Collections.Generic.IReadOnlyDictionary`2");
        var cultureInfoType = compilation.GetTypeByMetadataName("System.Globalization.CultureInfo");
        var stringComparisonType = compilation.GetTypeByMetadataName("System.StringComparison");

        if (regexType is null || enumerableType is null || genericCollectionType is null ||
            genericDictionaryType is null || genericReadOnlyDictionaryType is null)
        {
            symbols = null;
            return false;
        }

        var regexIsMatchMethods = regexType.GetMembers("IsMatch")
            .OfType<IMethodSymbol>()
            .Where(m => m is { IsStatic: true, Parameters.Length: 2 } &&
                        m.Parameters[0].Type.SpecialType == SpecialType.System_String &&
                        m.Parameters[1].Type.SpecialType == SpecialType.System_String)
            .ToImmutableArray();

        var stringContainsMethods = stringType.GetMembers("Contains").OfType<IMethodSymbol>()
            .Where(m => !m.IsStatic && m.Parameters.Length >= 1 && m.Parameters[0].Type.SpecialType == SpecialType.System_String)
            .ToImmutableArray();

        var stringStartsWithMethods = stringType.GetMembers("StartsWith").OfType<IMethodSymbol>()
            .Where(m => !m.IsStatic && m.Parameters.Length >= 1 && m.Parameters[0].Type.SpecialType == SpecialType.System_String)
            .ToImmutableArray();

        var stringEndsWithMethods = stringType.GetMembers("EndsWith").OfType<IMethodSymbol>()
            .Where(m => !m.IsStatic && m.Parameters.Length >= 1 && m.Parameters[0].Type.SpecialType == SpecialType.System_String)
            .ToImmutableArray();

        var genericCollectionContainsDefinition = genericCollectionType.GetMembers("Contains")
            .OfType<IMethodSymbol>()
            .FirstOrDefault(m => m.Parameters.Length == 1);

        var genericDictionaryContainsKeyDefinition = genericDictionaryType.GetMembers("ContainsKey")
            .OfType<IMethodSymbol>()
            .FirstOrDefault(m => m.Parameters.Length == 1);

        var genericReadOnlyDictionaryContainsKeyDefinition = genericReadOnlyDictionaryType.GetMembers("ContainsKey")
            .OfType<IMethodSymbol>()
            .FirstOrDefault(m => m.Parameters.Length == 1);

        // With C# 14, the extension methods of MemoryExtensions apply to the arrays, before the ones of Enumerable
        var extensionContainsMethods = enumerableType.GetMembers("Contains")
            .Concat(compilation.GetTypeByMetadataName("System.MemoryExtensions")?.GetMembers("Contains") ?? [])
            .OfType<IMethodSymbol>()
            .Where(m => m is { IsStatic: true, IsExtensionMethod: true, IsGenericMethod: true })
            .Select(m => m.OriginalDefinition)
            .ToImmutableArray();

        var enumerableAnyWithPredicateMethods = enumerableType.GetMembers("Any")
            .OfType<IMethodSymbol>()
            .Where(m => m is { IsStatic: true, IsExtensionMethod: true, Parameters.Length: 2 })
            .Select(m => m.OriginalDefinition)
            .ToImmutableArray();

        var enumerableAnyMethods = enumerableType.GetMembers("Any")
            .OfType<IMethodSymbol>()
            .Where(m => m is { IsStatic: true, IsExtensionMethod: true, Parameters.Length: 1 })
            .Select(m => m.OriginalDefinition)
            .ToImmutableArray();

        var enumerableAllMethods = enumerableType.GetMembers("All")
            .OfType<IMethodSymbol>()
            .Where(m => m is { IsStatic: true, IsExtensionMethod: true, Parameters.Length: 2 })
            .Select(m => m.OriginalDefinition)
            .ToImmutableArray();

        if (genericCollectionContainsDefinition is null ||
            genericDictionaryContainsKeyDefinition is null ||
            genericReadOnlyDictionaryContainsKeyDefinition is null ||
            stringContainsMethods.IsDefaultOrEmpty ||
            stringStartsWithMethods.IsDefaultOrEmpty ||
            stringEndsWithMethods.IsDefaultOrEmpty)
        {
            symbols = null;
            return false;
        }

        symbols = new Symbols(
            regexIsMatchMethods,
            stringContainsMethods,
            stringStartsWithMethods,
            stringEndsWithMethods,
            genericCollectionContainsDefinition,
            genericDictionaryContainsKeyDefinition,
            genericReadOnlyDictionaryContainsKeyDefinition,
            extensionContainsMethods,
            enumerableAnyWithPredicateMethods,
            enumerableAnyMethods,
            enumerableAllMethods,
            cultureInfoType,
            stringComparisonType);
        return true;
    }

    internal static bool TryGetAssertInnerInvocation(
        IInvocationOperation assertInvocation,
        INamedTypeSymbol assertType,
        out IInvocationOperation innerInvocation,
        out bool conditionExpectedToBeFalse)
    {
        if (!TryGetAssertCondition(assertInvocation, assertType, out var conditionOperation, out conditionExpectedToBeFalse))
        {
            innerInvocation = null!;
            return false;
        }

        conditionOperation = conditionOperation.UnwrapImplicitConversions();
        if (conditionOperation is not IInvocationOperation inner)
        {
            innerInvocation = null!;
            return false;
        }

        innerInvocation = inner;
        return true;
    }

    internal static bool TryGetAssertCondition(
        IInvocationOperation invocationOperation,
        INamedTypeSymbol assertType,
        [NotNullWhen(true)] out IOperation? conditionOperation,
        out bool conditionExpectedToBeFalse)
    {
        if (invocationOperation.TargetMethod is not { IsStatic: true } targetMethod ||
            !SymbolEqualityComparer.Default.Equals(targetMethod.ContainingType, assertType))
        {
            conditionOperation = null;
            conditionExpectedToBeFalse = false;
            return false;
        }

        if (targetMethod.Name == "True")
        {
            conditionExpectedToBeFalse = false;
        }
        else if (targetMethod.Name == "False")
        {
            conditionExpectedToBeFalse = true;
        }
        else
        {
            conditionOperation = null;
            conditionExpectedToBeFalse = false;
            return false;
        }

        var conditionArgument = invocationOperation.Arguments.FirstOrDefault(a => a.Parameter?.Name == "condition");
        if (conditionArgument is null)
        {
            conditionOperation = null;
            return false;
        }

        conditionOperation = conditionArgument.Value;
        return true;
    }

    internal static bool TryGetRegexIsMatchMatch(
        IInvocationOperation innerInvocation,
        Symbols symbols,
        bool conditionExpectedToBeFalse,
        out TrueFalseConditionMatch match)
    {
        if (innerInvocation.TargetMethod.Name != "IsMatch" ||
            !symbols.RegexIsMatchMethods.Contains(innerInvocation.TargetMethod, SymbolEqualityComparer.Default))
        {
            match = default;
            return false;
        }

        var inputArg = innerInvocation.Arguments.FirstOrDefault(a => a.Parameter?.Name == "input");
        var patternArg = innerInvocation.Arguments.FirstOrDefault(a => a.Parameter?.Name == "pattern");
        if (inputArg is null || patternArg is null)
        {
            match = default;
            return false;
        }

        var assertionMethodName = conditionExpectedToBeFalse ? "DoesNotMatch" : "Matches";
        // Assert.Matches(pattern, actual) — pattern first, actual second
        match = new TrueFalseConditionMatch(
            innerInvocation,
            assertionMethodName,
            [patternArg.Value.UnwrapImplicitConversions(), inputArg.Value.UnwrapImplicitConversions()]);
        return true;
    }

    internal static bool TryGetStringOperationMatch(
        IInvocationOperation innerInvocation,
        Symbols symbols,
        bool conditionExpectedToBeFalse,
        out TrueFalseConditionMatch match)
    {
        if (innerInvocation.Instance is null ||
            innerInvocation.Instance.Type?.SpecialType != SpecialType.System_String)
        {
            match = default;
            return false;
        }

        ImmutableArray<IMethodSymbol> candidates;
        string trueMethodName;
        string falseMethodName;

        switch (innerInvocation.TargetMethod.Name)
        {
            case "Contains":
                candidates = symbols.StringContainsMethods;
                trueMethodName = "Contains";
                falseMethodName = "DoesNotContain";
                break;
            case "StartsWith":
                candidates = symbols.StringStartsWithMethods;
                trueMethodName = "StartsWith";
                falseMethodName = "DoesNotStartWith";
                break;
            case "EndsWith":
                candidates = symbols.StringEndsWith;
                trueMethodName = "EndsWith";
                falseMethodName = "DoesNotEndWith";
                break;
            default:
                match = default;
                return false;
        }

        if (!candidates.Contains(innerInvocation.TargetMethod, SymbolEqualityComparer.Default))
        {
            match = default;
            return false;
        }

        var actualOperation = innerInvocation.Instance.UnwrapImplicitConversions();
        var valueArg = innerInvocation.Arguments.FirstOrDefault();
        if (valueArg is null)
        {
            match = default;
            return false;
        }

        var valueOperation = valueArg.Value.UnwrapImplicitConversions();
        var assertionMethodName = conditionExpectedToBeFalse ? falseMethodName : trueMethodName;

        // Check for StringComparison or bool ignoreCase argument
        if (innerInvocation.Arguments.Length >= 2)
        {
            var secondArg = innerInvocation.Arguments[1];
            var secondArgOp = secondArg.Value.UnwrapImplicitConversions();

            // Handle StringComparison
            if (symbols.StringComparisonType is not null && SymbolEqualityComparer.Default.Equals(secondArg.Parameter?.Type, symbols.StringComparisonType))
            {
                if (TryGetIgnoreCaseFromStringComparison(secondArgOp, out var ignoreCase))
                {
                    if (ignoreCase)
                    {
                        // Add ignoreCase: true argument
                        match = new TrueFalseConditionMatch(
                            innerInvocation,
                            assertionMethodName,
                            [valueOperation, actualOperation],
                            IgnoreCaseValue: true);
                    }
                    else
                    {
                        // Ordinal is the default — drop the comparison argument
                        match = new TrueFalseConditionMatch(
                            innerInvocation,
                            assertionMethodName,
                            [valueOperation, actualOperation]);
                    }

                    return true;
                }

                // Unsupported StringComparison value — skip
                match = default;
                return false;
            }

            // Handle bool ignoreCase (for StartsWith and EndsWith overloads), which use the current culture
            if (secondArg.Parameter?.Name == "ignoreCase" && secondArg.Parameter.Type.SpecialType == SpecialType.System_Boolean)
            {
                // Third arg: CultureInfo culture — must be null
                if (innerInvocation.Arguments.Length >= 3)
                {
                    var cultureArg = innerInvocation.Arguments[2];
                    var cultureOp = cultureArg.Value.UnwrapImplicitConversions();
                    if (!IsNullLiteral(cultureOp) && !IsNullCultureInfo(cultureOp, symbols))
                    {
                        // Non-null culture — skip
                        match = default;
                        return false;
                    }
                }

                if (secondArgOp.ConstantValue is { HasValue: true, Value: bool ignoreCaseBool })
                {
                    match = new TrueFalseConditionMatch(
                        innerInvocation,
                        assertionMethodName,
                        [valueOperation, actualOperation],
                        StringComparisonName: ignoreCaseBool ? "CurrentCultureIgnoreCase" : "CurrentCulture");
                    return true;
                }

                // Non-constant bool — skip
                match = default;
                return false;
            }

            // Unrecognized second arg
            match = default;
            return false;
        }

        // No comparison argument. string.Contains is ordinal, like the assertions, while string.StartsWith and
        // string.EndsWith use the current culture.
        match = new TrueFalseConditionMatch(
            innerInvocation,
            assertionMethodName,
            [valueOperation, actualOperation],
            StringComparisonName: innerInvocation.TargetMethod.Name is "Contains" ? null : "CurrentCulture");
        return true;
    }

    private static bool TryGetIgnoreCaseFromStringComparison(IOperation operation, out bool ignoreCase)
    {
        if (operation.ConstantValue is { HasValue: true, Value: int intValue })
        {
            if (intValue == (int)StringComparison.Ordinal)
            {
                ignoreCase = false;
                return true;
            }

            if (intValue == (int)StringComparison.OrdinalIgnoreCase)
            {
                ignoreCase = true;
                return true;
            }
        }

        ignoreCase = false;
        return false;
    }

    private static bool IsNullLiteral(IOperation operation)
    {
        return operation.ConstantValue is { HasValue: true, Value: null };
    }

    private static bool IsNullCultureInfo(IOperation operation, Symbols symbols)
    {
        _ = symbols;
        return IsNullLiteral(operation);
    }

    internal static bool TryGetCollectionContainsMatch(
        IInvocationOperation innerInvocation,
        Symbols symbols,
        bool conditionExpectedToBeFalse,
        out TrueFalseConditionMatch match)
    {
        if (innerInvocation.TargetMethod.Name != "Contains")
        {
            match = default;
            return false;
        }

        // Check: is it ICollection<T>.Contains (instance method) or Enumerable.Contains (extension)?
        var targetMethod = innerInvocation.TargetMethod;

        // Skip string.Contains — handled by TryGetStringOperationMatch
        if (innerInvocation.Instance?.Type?.SpecialType == SpecialType.System_String ||
            (innerInvocation.Arguments.Length > 0 && innerInvocation.Arguments[0].Value.Type?.SpecialType == SpecialType.System_String &&
             innerInvocation.Instance is null && !targetMethod.IsExtensionMethod))
        {
            match = default;
            return false;
        }

        IOperation? collectionOperation = null;
        IOperation? itemOperation = null;
        IOperation? comparerOperation = null;

        // ICollection<T>.Contains instance method
        if (!targetMethod.IsStatic && innerInvocation.Instance is not null && innerInvocation.Arguments.Length == 1)
        {
            if (IsCollectionContainsMethod(targetMethod, symbols))
            {
                collectionOperation = innerInvocation.Instance.UnwrapImplicitConversions();
                itemOperation = innerInvocation.Arguments[0].Value.UnwrapImplicitConversions();
            }
        }

        // Enumerable.Contains and MemoryExtensions.Contains extension methods
        if (collectionOperation is null && targetMethod.IsExtensionMethod && innerInvocation.Arguments.Length >= 1)
        {
            var originalDef = (targetMethod.ReducedFrom ?? targetMethod).OriginalDefinition;
            if (symbols.ExtensionContainsMethods.Contains(originalDef, SymbolEqualityComparer.Default))
            {
                collectionOperation = (innerInvocation.Instance ?? innerInvocation.Arguments.FirstOrDefault(a => a.Parameter?.Name is "source" or "span")?.Value)?.UnwrapImplicitConversions();
                itemOperation = innerInvocation.Arguments.FirstOrDefault(a => a.Parameter?.Name == "value")?.Value.UnwrapImplicitConversions();
                comparerOperation = innerInvocation.Arguments.FirstOrDefault(a => a is { Parameter.Name: "comparer", ArgumentKind: not ArgumentKind.DefaultValue })?.Value.UnwrapImplicitConversions();

                // MemoryExtensions is only supported for the arrays that C# 14 converts to a span
                if (originalDef.ContainingType.Name is "MemoryExtensions" && collectionOperation?.Type is not IArrayTypeSymbol)
                {
                    match = default;
                    return false;
                }

                // Without a comparer, a set uses its own one, while Enumerable.Contains(source, value, null) does not
                if (comparerOperation is not null && IsNullLiteral(comparerOperation))
                {
                    match = default;
                    return false;
                }
            }
        }

        if (collectionOperation is null || itemOperation is null)
        {
            match = default;
            return false;
        }

        // Confirm the receiver is not a string (it might have already been handled), and can be an argument
        if (collectionOperation.Type?.SpecialType == SpecialType.System_String || AssertionsAnalyzerHelpers.IsBaseReference(collectionOperation))
        {
            match = default;
            return false;
        }

        var assertionMethodName = conditionExpectedToBeFalse ? "DoesNotContain" : "Contains";
        // Assert.Contains(item, collection, comparer) — item first, collection second
        match = new TrueFalseConditionMatch(
            innerInvocation,
            assertionMethodName,
            comparerOperation is null ? [itemOperation, collectionOperation] : [itemOperation, collectionOperation, comparerOperation],
            IsSupportedOverload: IsItemOverload);
        return true;

        // The value can also bind to the overload that looks for a subsequence, such as an array in a list of objects,
        // or to the one that looks for a key
        static bool IsItemOverload(IMethodSymbol method)
            => method.OriginalDefinition is { TypeParameters: [var typeParameter], Parameters: [var expectedParameter, ..] } && SymbolEqualityComparer.Default.Equals(expectedParameter.Type, typeParameter);
    }

    private static bool IsCollectionContainsMethod(IMethodSymbol method, Symbols symbols)
    {
        // The type of the variable can be the interface itself, or an interface that inherits from it
        if (SymbolEqualityComparer.Default.Equals(method.OriginalDefinition, symbols.GenericCollectionContainsDefinition))
            return true;

        foreach (var interfaceType in method.ContainingType.AllInterfaces)
        {
            if (!SymbolEqualityComparer.Default.Equals(interfaceType.OriginalDefinition, symbols.GenericCollectionContainsDefinition.ContainingType))
                continue;

            var interfaceContains = interfaceType.GetMembers("Contains").OfType<IMethodSymbol>()
                .FirstOrDefault(m => m.Parameters.Length == 1);
            if (interfaceContains is null)
                continue;

            if (SymbolEqualityComparer.Default.Equals(
                method.ContainingType.FindImplementationForInterfaceMember(interfaceContains),
                method))
            {
                return true;
            }
        }

        return false;
    }

    internal static bool TryGetDictionaryContainsKeyMatch(
        IInvocationOperation innerInvocation,
        Symbols symbols,
        bool conditionExpectedToBeFalse,
        out TrueFalseConditionMatch match)
    {
        if (innerInvocation.TargetMethod.Name != "ContainsKey" ||
            innerInvocation.Instance is null ||
            innerInvocation.Arguments.Length != 1)
        {
            match = default;
            return false;
        }

        var targetMethod = innerInvocation.TargetMethod;
        if (!IsDictionaryContainsKeyMethod(targetMethod, symbols))
        {
            match = default;
            return false;
        }

        var dictOperation = innerInvocation.Instance.UnwrapImplicitConversions();
        if (AssertionsAnalyzerHelpers.IsBaseReference(dictOperation))
        {
            match = default;
            return false;
        }

        var keyOperation = innerInvocation.Arguments[0].Value.UnwrapImplicitConversions();

        var assertionMethodName = conditionExpectedToBeFalse ? "DoesNotContain" : "Contains";
        // Assert.Contains(key, dictionary) — key first, dictionary second
        match = new TrueFalseConditionMatch(innerInvocation, assertionMethodName, [keyOperation, dictOperation]);
        return true;
    }

    private static bool IsDictionaryContainsKeyMethod(IMethodSymbol method, Symbols symbols)
    {
        // The type of the variable can be the interface itself, or an interface that inherits from it
        if (SymbolEqualityComparer.Default.Equals(method.OriginalDefinition, symbols.GenericDictionaryContainsKeyDefinition) ||
            SymbolEqualityComparer.Default.Equals(method.OriginalDefinition, symbols.GenericReadOnlyDictionaryContainsKeyDefinition))
        {
            return true;
        }

        foreach (var interfaceType in method.ContainingType.AllInterfaces)
        {
            if (!SymbolEqualityComparer.Default.Equals(interfaceType.OriginalDefinition, symbols.GenericDictionaryContainsKeyDefinition.ContainingType) &&
                !SymbolEqualityComparer.Default.Equals(interfaceType.OriginalDefinition, symbols.GenericReadOnlyDictionaryContainsKeyDefinition.ContainingType))
            {
                continue;
            }

            var interfaceContainsKey = interfaceType.GetMembers("ContainsKey").OfType<IMethodSymbol>()
                .FirstOrDefault(m => m.Parameters.Length == 1);
            if (interfaceContainsKey is null)
                continue;

            if (SymbolEqualityComparer.Default.Equals(
                method.ContainingType.FindImplementationForInterfaceMember(interfaceContainsKey),
                method))
            {
                return true;
            }
        }

        return false;
    }

    internal static bool TryGetCollectionAnyMatch(
        IInvocationOperation innerInvocation,
        Symbols symbols,
        bool conditionExpectedToBeFalse,
        out TrueFalseConditionMatch match)
    {
        if (innerInvocation.TargetMethod.Name != "Any" ||
            symbols.EnumerableAnyWithPredicateMethods.IsDefaultOrEmpty)
        {
            match = default;
            return false;
        }

        var originalDef = (innerInvocation.TargetMethod.ReducedFrom ?? innerInvocation.TargetMethod).OriginalDefinition;
        if (!symbols.EnumerableAnyWithPredicateMethods.Contains(originalDef, SymbolEqualityComparer.Default))
        {
            match = default;
            return false;
        }

        IOperation collectionOperation;
        IOperation predicateOperation;

        if (innerInvocation.Instance is not null)
        {
            collectionOperation = innerInvocation.Instance.UnwrapImplicitConversions();
            predicateOperation = innerInvocation.Arguments[0].Value.UnwrapImplicitConversions();
        }
        else
        {
            var sourceArg = innerInvocation.Arguments.FirstOrDefault(a => a.Parameter?.Name == "source");
            var predicateArg = innerInvocation.Arguments.FirstOrDefault(a => a.Parameter?.Name == "predicate");
            if (sourceArg is null || predicateArg is null)
            {
                match = default;
                return false;
            }

            collectionOperation = sourceArg.Value.UnwrapImplicitConversions();
            predicateOperation = predicateArg.Value.UnwrapImplicitConversions();
        }

        var assertionMethodName = conditionExpectedToBeFalse ? "DoesNotContain" : "Contains";
        // Assert.Contains(collection, predicate) — collection first, predicate second (matches existing overload)
        match = new TrueFalseConditionMatch(innerInvocation, assertionMethodName, [collectionOperation, predicateOperation]);
        return true;
    }

    internal static bool TryGetCollectionAnyWithoutPredicateMatch(
        IInvocationOperation innerInvocation,
        Symbols symbols,
        bool conditionExpectedToBeFalse,
        out TrueFalseConditionMatch match)
    {
        if (innerInvocation.TargetMethod.Name != "Any" ||
            symbols.EnumerableAnyMethods.IsDefaultOrEmpty)
        {
            match = default;
            return false;
        }

        var originalDef = (innerInvocation.TargetMethod.ReducedFrom ?? innerInvocation.TargetMethod).OriginalDefinition;
        if (!symbols.EnumerableAnyMethods.Contains(originalDef, SymbolEqualityComparer.Default))
        {
            match = default;
            return false;
        }

        IOperation collectionOperation;
        if (innerInvocation.Instance is not null)
        {
            collectionOperation = innerInvocation.Instance.UnwrapImplicitConversions();
        }
        else if (innerInvocation.Arguments.FirstOrDefault(a => a.Parameter?.Name == "source") is { } sourceArgument)
        {
            collectionOperation = sourceArgument.Value.UnwrapImplicitConversions();
        }
        else
        {
            match = default;
            return false;
        }

        var assertionMethodName = conditionExpectedToBeFalse ? "Empty" : "NotEmpty";
        match = new TrueFalseConditionMatch(innerInvocation, assertionMethodName, [collectionOperation]);
        return true;
    }

    internal static bool TryGetCollectionAllMatch(
        IInvocationOperation innerInvocation,
        Symbols symbols,
        bool conditionExpectedToBeFalse,
        out TrueFalseConditionMatch match)
    {
        if (innerInvocation.TargetMethod.Name != "All" ||
            symbols.EnumerableAllMethods.IsDefaultOrEmpty)
        {
            match = default;
            return false;
        }

        var originalDef = (innerInvocation.TargetMethod.ReducedFrom ?? innerInvocation.TargetMethod).OriginalDefinition;
        if (!symbols.EnumerableAllMethods.Contains(originalDef, SymbolEqualityComparer.Default))
        {
            match = default;
            return false;
        }

        IOperation collectionOperation;
        IOperation predicateOperation;

        if (innerInvocation.Instance is not null)
        {
            collectionOperation = innerInvocation.Instance.UnwrapImplicitConversions();
            predicateOperation = innerInvocation.Arguments[0].Value.UnwrapImplicitConversions();
        }
        else
        {
            var sourceArg = innerInvocation.Arguments.FirstOrDefault(a => a.Parameter?.Name == "source");
            var predicateArg = innerInvocation.Arguments.FirstOrDefault(a => a.Parameter?.Name == "predicate");
            if (sourceArg is null || predicateArg is null)
            {
                match = default;
                return false;
            }

            collectionOperation = sourceArg.Value.UnwrapImplicitConversions();
            predicateOperation = predicateArg.Value.UnwrapImplicitConversions();
        }

        var assertionMethodName = conditionExpectedToBeFalse ? "DoesNotAll" : "All";
        // Assert.All(collection, predicate) — collection first, predicate second
        match = new TrueFalseConditionMatch(innerInvocation, assertionMethodName, [collectionOperation, predicateOperation]);
        return true;
    }

    internal readonly record struct Symbols(
        ImmutableArray<IMethodSymbol> RegexIsMatchMethods,
        ImmutableArray<IMethodSymbol> StringContainsMethods,
        ImmutableArray<IMethodSymbol> StringStartsWithMethods,
        ImmutableArray<IMethodSymbol> StringEndsWith,
        IMethodSymbol GenericCollectionContainsDefinition,
        IMethodSymbol GenericDictionaryContainsKeyDefinition,
        IMethodSymbol GenericReadOnlyDictionaryContainsKeyDefinition,
        ImmutableArray<IMethodSymbol> ExtensionContainsMethods,
        ImmutableArray<IMethodSymbol> EnumerableAnyWithPredicateMethods,
        ImmutableArray<IMethodSymbol> EnumerableAnyMethods,
        ImmutableArray<IMethodSymbol> EnumerableAllMethods,
        INamedTypeSymbol? CultureInfoType,
        INamedTypeSymbol? StringComparisonType);

    /// <param name="InnerInvocation">The condition of the assertion.</param>
    /// <param name="AssertionMethodName">The name of the assertion to use instead.</param>
    /// <param name="Arguments">The first arguments of the assertion to use instead.</param>
    /// <param name="IgnoreCaseValue">The value of the <c>ignoreCase</c> argument to add, if any.</param>
    /// <param name="StringComparisonName">The member of <see cref="StringComparison"/> to add as an argument, if any.</param>
    /// <param name="IsSupportedOverload">Whether an overload of the assertion does the same comparison as the condition.</param>
    internal readonly record struct TrueFalseConditionMatch(
        IInvocationOperation InnerInvocation,
        string AssertionMethodName,
        IOperation[] Arguments,
        bool? IgnoreCaseValue = null,
        string? StringComparisonName = null,
        Func<IMethodSymbol, bool>? IsSupportedOverload = null)
    {
        public bool HasIgnoreCase => IgnoreCaseValue.HasValue;
    }
}
