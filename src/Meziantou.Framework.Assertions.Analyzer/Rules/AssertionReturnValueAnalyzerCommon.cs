using System.Collections.Immutable;
using Meziantou.Framework.Roslyn;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Meziantou.Framework.Analyzers.Assertions;

/// <summary>
/// Detects assertions whose return value is discarded while a later statement re-derives the same value, such as
/// <c>Assert.Single(collection);</c> followed by <c>collection[0]</c>, or <c>Assert.IsType&lt;T&gt;(value);</c>
/// followed by <c>(T)value</c>.
/// </summary>
/// <remarks>
/// Only values that cannot change without a visible write are considered: locals, parameters, fields, properties and
/// constant indexers. The search stops at the first statement after which the value may no longer be the same: one that
/// assigns one of them, passes one of them by reference, calls a method on the asserted value or on the object that
/// contains it, or gives a method the opportunity to change them. The calls to the assertions and to the well-known
/// methods without side effects are ignored.
/// </remarks>
internal static class AssertionReturnValueAnalyzerCommon
{
    internal static bool TryGetMatch(IInvocationOperation invocationOperation, INamedTypeSymbol assertType, [NotNullWhen(true)] out AssertionReturnValueMatch? match)
    {
        match = null;
        if (invocationOperation.TargetMethod is not { IsStatic: true, ReturnsVoid: false } targetMethod ||
            !SymbolEqualityComparer.Default.Equals(targetMethod.ContainingType, assertType))
        {
            return false;
        }

        // The return value must be discarded, and the statement must be in a block so a local can replace it
        if (invocationOperation.Parent is not IExpressionStatementOperation { Parent: IBlockOperation block } statement)
            return false;

        if (!TryGetAssertionKind(targetMethod, out var kind))
            return false;

        if (!TryGetValueOperations(invocationOperation, kind, out var valueOperation, out var keyOperation))
            return false;

        var trackedSymbols = ImmutableHashSet.CreateBuilder<ISymbol>(SymbolEqualityComparer.Default);
        if (!IsTrackableValue(valueOperation, trackedSymbols, allowConstant: false))
            return false;

        if (keyOperation is not null && !IsTrackableValue(keyOperation, trackedSymbols, allowConstant: true))
            return false;

        var context = new AnalysisContext(
            kind,
            assertType,
            targetMethod,
            valueOperation,
            keyOperation,
            trackedSymbols.ToImmutable(),
            [.. GetContainers(valueOperation), .. keyOperation is null ? [] : GetContainers(keyOperation)],
            GetDeclaringTypes(trackedSymbols));
        var rederivations = ImmutableArray.CreateBuilder<IOperation>();
        var statementIndex = block.Operations.IndexOf(statement);
        for (var i = statementIndex + 1; i < block.Operations.Length; i++)
        {
            var nextStatement = block.Operations[i];

            // Once the value may have changed, later matches are no longer re-derivations
            if (MayChangeValue(nextStatement, context))
                break;

            CollectRederivations(nextStatement, context, rederivations);
        }

        if (rederivations.Count == 0)
            return false;

        match = new AssertionReturnValueMatch(statement, kind, rederivations.ToImmutable());
        return true;
    }

    private static bool TryGetAssertionKind(IMethodSymbol targetMethod, out AssertionKind kind)
    {
        var originalReturnType = targetMethod.OriginalDefinition.ReturnType;

        // Asynchronous overloads return a task, not the value itself
        var returnsValue = originalReturnType is ITypeParameterSymbol || originalReturnType.SpecialType is SpecialType.System_Char or SpecialType.System_Object;

        kind = targetMethod.Name switch
        {
            "Single" when returnsValue && !HasParameter(targetMethod, "predicate") => AssertionKind.Single,
            "IsType" or "IsAssignableTo" when targetMethod.TypeArguments.Length == 1 => AssertionKind.Type,
            "NotNull" when targetMethod.TypeArguments.Length == 1 => AssertionKind.NotNull,
            "Contains" when returnsValue && HasParameter(targetMethod, "expected") => AssertionKind.Contains,
            _ => AssertionKind.None,
        };

        return kind is not AssertionKind.None;
    }

    private static bool HasParameter(IMethodSymbol method, string name)
    {
        foreach (var parameter in method.Parameters)
        {
            if (parameter.Name == name)
                return true;
        }

        return false;
    }

    private static bool TryGetValueOperations(IInvocationOperation invocationOperation, AssertionKind kind, [NotNullWhen(true)] out IOperation? valueOperation, out IOperation? keyOperation)
    {
        valueOperation = null;
        keyOperation = null;
        foreach (var argument in invocationOperation.Arguments)
        {
            switch (argument.Parameter?.Name)
            {
                case "actual":
                    valueOperation = argument.Value.UnwrapImplicitConversions();
                    break;

                case "expected" when kind is AssertionKind.Contains:
                    keyOperation = argument.Value.UnwrapImplicitConversions();
                    break;

                // A custom comparer may not match the comparer used by the indexer of the dictionary
                case "comparer" when kind is AssertionKind.Contains && !argument.IsImplicit:
                    return false;
            }
        }

        if (kind is AssertionKind.Contains && keyOperation is null)
            return false;

        return valueOperation is not null;
    }

    private static bool IsTrackableValue(IOperation operation, ImmutableHashSet<ISymbol>.Builder trackedSymbols, bool allowConstant)
    {
        operation = operation.UnwrapImplicitConversions();
        switch (operation)
        {
            case ILocalReferenceOperation localReference:
                trackedSymbols.Add(localReference.Local);
                return true;

            case IParameterReferenceOperation parameterReference:
                trackedSymbols.Add(parameterReference.Parameter);
                return true;

            case IInstanceReferenceOperation:
                return true;

            case IFieldReferenceOperation fieldReference:
                trackedSymbols.Add(fieldReference.Field);
                return fieldReference.Instance is null || IsTrackableValue(fieldReference.Instance, trackedSymbols, allowConstant: false);

            case IPropertyReferenceOperation propertyReference:
                trackedSymbols.Add(propertyReference.Property);
                if (propertyReference.Instance is not null && !IsTrackableValue(propertyReference.Instance, trackedSymbols, allowConstant: false))
                    return false;

                foreach (var argument in propertyReference.Arguments)
                {
                    if (!IsTrackableValue(argument.Value, trackedSymbols, allowConstant: true))
                        return false;
                }

                return true;

            case IArrayElementReferenceOperation arrayElementReference:
                if (!IsTrackableValue(arrayElementReference.ArrayReference, trackedSymbols, allowConstant: false))
                    return false;

                foreach (var index in arrayElementReference.Indices)
                {
                    if (!IsTrackableValue(index, trackedSymbols, allowConstant: true))
                        return false;
                }

                return true;

            default:
                return allowConstant && operation.ConstantValue.HasValue;
        }
    }

    private static bool AreEquivalent(IOperation? left, IOperation? right)
    {
        if (left is null || right is null)
            return left is null && right is null;

        left = left.UnwrapImplicitConversions();
        right = right.UnwrapImplicitConversions();
        return (left, right) switch
        {
            (ILocalReferenceOperation l, ILocalReferenceOperation r) => SymbolEqualityComparer.Default.Equals(l.Local, r.Local),
            (IParameterReferenceOperation l, IParameterReferenceOperation r) => SymbolEqualityComparer.Default.Equals(l.Parameter, r.Parameter),
            (IInstanceReferenceOperation l, IInstanceReferenceOperation r) => l.ReferenceKind == r.ReferenceKind,
            (IFieldReferenceOperation l, IFieldReferenceOperation r) => SymbolEqualityComparer.Default.Equals(l.Field, r.Field) && AreEquivalent(l.Instance, r.Instance),
            (IPropertyReferenceOperation l, IPropertyReferenceOperation r) =>
                SymbolEqualityComparer.Default.Equals(l.Property, r.Property) &&
                AreEquivalent(l.Instance, r.Instance) &&
                AreEquivalent(l.Arguments.Select(argument => argument.Value), r.Arguments.Select(argument => argument.Value)),
            (IArrayElementReferenceOperation l, IArrayElementReferenceOperation r) =>
                AreEquivalent(l.ArrayReference, r.ArrayReference) &&
                AreEquivalent(l.Indices, r.Indices),
            _ => left.ConstantValue.HasValue && right.ConstantValue.HasValue &&
                 object.Equals(left.ConstantValue.Value, right.ConstantValue.Value) &&
                 SymbolEqualityComparer.Default.Equals(left.Type, right.Type),
        };
    }

    private static bool AreEquivalent(IEnumerable<IOperation> left, IEnumerable<IOperation> right)
    {
        using var leftEnumerator = left.GetEnumerator();
        using var rightEnumerator = right.GetEnumerator();
        while (true)
        {
            var hasLeft = leftEnumerator.MoveNext();
            var hasRight = rightEnumerator.MoveNext();
            if (!hasLeft || !hasRight)
                return hasLeft == hasRight;

            if (!AreEquivalent(leftEnumerator.Current, rightEnumerator.Current))
                return false;
        }
    }

    private static bool MayChangeValue(IOperation statement, AnalysisContext context)
    {
        // Writes inside lambdas and local functions are included, as they may run before the re-derivation
        foreach (var operation in DescendantsAndSelf(statement, includeFunctions: true))
        {
            var isWrite = operation switch
            {
                IAssignmentOperation assignment => IsWriteToTrackedValue(assignment.Target, context),
                IIncrementOrDecrementOperation incrementOrDecrement => IsWriteToTrackedValue(incrementOrDecrement.Target, context),
                IArgumentOperation argument => MayChangeArgument(argument, context),
                IInvocationOperation invocation => MayChangeValue(invocation, context),

                // Any code may run before the end of the awaited operation, and change the fields and the properties
                IAwaitOperation awaitOperation => context.DeclaringTypes.Length > 0 && !IsAssertion(awaitOperation.Operation, context),
                _ => false,
            };

            if (isWrite)
                return true;
        }

        return false;
    }

    private static bool IsWriteToTrackedValue(IOperation target, AnalysisContext context)
    {
        target = target.UnwrapImplicitConversions();
        switch (target)
        {
            case ILocalReferenceOperation localReference:
                return context.TrackedSymbols.Contains(localReference.Local);

            case IParameterReferenceOperation parameterReference:
                return context.TrackedSymbols.Contains(parameterReference.Parameter);

            case IFieldReferenceOperation fieldReference:
                return context.TrackedSymbols.Contains(fieldReference.Field);

            // Assigning an item of the asserted value, such as collection[0] = item, changes the re-derived value
            case IPropertyReferenceOperation propertyReference:
                return context.TrackedSymbols.Contains(propertyReference.Property) ||
                       (propertyReference.Property.IsIndexer && AreEquivalent(propertyReference.Instance, context.ValueOperation));

            case IArrayElementReferenceOperation arrayElementReference:
                return AreEquivalent(arrayElementReference.ArrayReference, context.ValueOperation);

            case ITupleOperation tuple:
                return tuple.Elements.Any(element => IsWriteToTrackedValue(element, context));

            case IDeclarationExpressionOperation declaration:
                return IsWriteToTrackedValue(declaration.Expression, context);

            default:
                return false;
        }
    }

    private static bool MayChangeValue(IInvocationOperation invocation, AnalysisContext context)
    {
        // The captured variables are not visible at the call site
        if (invocation.TargetMethod is { MethodKind: MethodKind.DelegateInvoke } or { MethodKind: MethodKind.LocalFunction, IsStatic: false })
            return true;

        // Nullable<T>.GetValueOrDefault() is one of the re-derivations of Assert.NotNull
        if (IsAssertion(invocation, context) || IsWithoutSideEffect(invocation.TargetMethod) || IsRederivation(invocation, context))
            return false;

        if (invocation.Instance is not null && (AreEquivalent(invocation.Instance, context.ValueOperation) || IsContainer(invocation.Instance, context)))
            return true;

        // The methods of a type can change its fields and its properties
        return context.DeclaringTypes.Any(type => IsSameOrDerivedType(type, invocation.TargetMethod.ContainingType) || IsSameOrDerivedType(invocation.TargetMethod.ContainingType, type));
    }

    private static bool MayChangeArgument(IArgumentOperation argument, AnalysisContext context)
    {
        if (argument.Parameter?.RefKind is RefKind.Ref or RefKind.Out && IsWriteToTrackedValue(argument.Value, context))
            return true;

        // The type of a receiver or of a parameter such as IEnumerable<T> does not allow a method to change the object
        var value = argument.Value.UnwrapImplicitConversions();
        if (!IsMutable(value.Type) || !IsMutable(argument.Parameter?.Type))
            return false;

        // The object of a variable is the same after the call. Its content is only used to get an item.
        var usesContent = context.Kind is AssertionKind.Single or AssertionKind.Contains;
        if (!(usesContent && AreEquivalent(value, context.ValueOperation)) && !IsContainer(value, context))
            return false;

        return argument.Parent switch
        {
            IInvocationOperation invocation => !IsAssertion(invocation, context) && !IsWithoutSideEffect(invocation.TargetMethod),

            // The constructors of the collections copy their argument, or wrap it
            IObjectCreationOperation objectCreation => !IsInSystemNamespace(objectCreation.Type),
            _ => false,
        };
    }

    private static bool IsAssertion(IOperation operation, AnalysisContext context)
        => operation is IInvocationOperation invocation && SymbolEqualityComparer.Default.Equals(invocation.TargetMethod.ContainingType, context.AssertType);

    private static bool IsContainer(IOperation operation, AnalysisContext context)
        => context.Containers.Any(container => AreEquivalent(container, operation));

    private static bool IsSameOrDerivedType(ITypeSymbol? type, ITypeSymbol? baseType)
    {
        for (var current = type; current is not null and not { SpecialType: SpecialType.System_Object }; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, baseType?.OriginalDefinition))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Whether the method is known to only read the objects it uses.
    /// </summary>
    private static bool IsWithoutSideEffect(IMethodSymbol method)
    {
        if (method.IsReadOnly || method.Name is nameof(object.ToString) or nameof(object.GetHashCode) or nameof(object.Equals) or nameof(object.ReferenceEquals) or nameof(object.GetType) or "CompareTo")
            return true;

        if (!IsInSystemNamespace(method.ContainingType))
            return false;

        // The types whose instances never change, and the static classes that only read their arguments
        if (!IsMutable(method.ContainingType) || method.ContainingType.Name is "Enumerable" or "Math" or "Convert" or "Console" or "Debug")
            return true;

        return method.Name is "Contains" or "ContainsKey" or "ContainsValue" or "IndexOf" or "LastIndexOf" or "BinarySearch" or
            "TryGetValue" or "GetValueOrDefault" or "Exists" or "Find" or "FindAll" or "FindIndex" or "FindLast" or "FindLastIndex" or "TrueForAll" or
            "GetEnumerator" or "GetRange" or "GetLength" or "GetValue" or "ToArray" or "ToList" or "AsReadOnly" or "CopyTo" or "Peek" or "TryPeek" or
            "SequenceEqual" or "SetEquals" or "Overlaps" or "IsSubsetOf" or "IsSupersetOf" or "IsProperSubsetOf" or "IsProperSupersetOf";
    }

    /// <summary>
    /// Whether a method that receives a value of this type can change the object.
    /// </summary>
    private static bool IsMutable(ITypeSymbol? type)
    {
        return type switch
        {
            null or ITypeParameterSymbol => true,
            { SpecialType: SpecialType.System_String or SpecialType.System_Collections_IEnumerable or SpecialType.System_Delegate or SpecialType.System_MulticastDelegate } => false,
            { TypeKind: TypeKind.Delegate or TypeKind.Enum } => false,

            // A method receives a copy of a value type, except Span<T> and Memory<T>, which give access to the items
            { IsValueType: true } => type.Name is "Span" or "Memory" or "ArraySegment" && IsInSystemNamespace(type),
            { TypeKind: TypeKind.Interface, Name: "IEnumerable" or "IReadOnlyCollection" or "IReadOnlyList" or "IReadOnlyDictionary" or "IReadOnlySet" } => !IsInSystemNamespace(type),
            _ => type.ContainingNamespace is not { Name: "Immutable" or "Frozen", ContainingNamespace.Name: "Collections" },
        };
    }

    private static bool IsInSystemNamespace(ITypeSymbol? type)
    {
        for (var current = type?.ContainingNamespace; current is not null; current = current.ContainingNamespace)
        {
            if (current is { Name: "System", ContainingNamespace.IsGlobalNamespace: true })
                return true;
        }

        return false;
    }

    /// <summary>
    /// Gets the objects that give access to the value: <c>holder</c> and <c>holder.Items</c> for <c>holder.Items.First</c>.
    /// </summary>
    private static IEnumerable<IOperation> GetContainers(IOperation operation)
    {
        var current = operation.UnwrapImplicitConversions();
        while (true)
        {
            var container = current switch
            {
                IMemberReferenceOperation memberReference => memberReference.Instance,
                IArrayElementReferenceOperation arrayElementReference => arrayElementReference.ArrayReference,
                _ => null,
            };
            if (container is null)
                yield break;

            current = container.UnwrapImplicitConversions();
            yield return current;
        }
    }

    // The items of a collection are read using an indexer. The collection is one of the containers.
    private static ImmutableArray<INamedTypeSymbol> GetDeclaringTypes(IEnumerable<ISymbol> trackedSymbols)
        => [.. trackedSymbols.Where(symbol => symbol is IFieldSymbol or IPropertySymbol { IsIndexer: false }).Select(symbol => symbol.ContainingType)];

    private static void CollectRederivations(IOperation statement, AnalysisContext context, ImmutableArray<IOperation>.Builder rederivations)
    {
        // Lambdas and local functions run at some other time, so they are not re-derivations
        foreach (var operation in DescendantsAndSelf(statement, includeFunctions: false))
        {
            if (IsRederivation(operation, context) && IsReadOfValue(operation))
            {
                // A re-derivation that contains another one, such as ((T)value).Value, is replaced as a whole
                if (!rederivations.Any(existing => existing.Syntax.Span.Contains(operation.Syntax.Span)))
                {
                    rederivations.Add(operation);
                }
            }
        }
    }

    private static bool IsRederivation(IOperation operation, AnalysisContext context)
    {
        if (operation.IsInNameofOperation())
            return false;

        var isRederivation = context.Kind switch
        {
            AssertionKind.Single => IsSingleItemRederivation(operation, context.ValueOperation),
            AssertionKind.Type => IsTypeRederivation(operation, context.ValueOperation),
            AssertionKind.NotNull => IsNotNullRederivation(operation, context.ValueOperation),
            AssertionKind.Contains => IsContainsRederivation(operation, context.ValueOperation, context.KeyOperation!),
            _ => false,
        };

        // The re-derived value must have the type returned by the assertion, so the local can replace it
        return isRederivation && SymbolEqualityComparer.Default.Equals(operation.Type, context.TargetMethod.ReturnType);
    }

    private static bool IsSingleItemRederivation(IOperation operation, IOperation valueOperation)
    {
        switch (operation)
        {
            case IInvocationOperation invocation when IsLinqMethod(invocation.TargetMethod):
                var method = invocation.TargetMethod.ReducedFrom ?? invocation.TargetMethod;
                var source = invocation.Instance ?? (invocation.Arguments.Length > 0 ? invocation.Arguments[0].Value : null);
                var otherArguments = invocation.Instance is null ? invocation.Arguments.Skip(1) : invocation.Arguments;
                if (!AreEquivalent(source, valueOperation))
                    return false;

                return method.Name switch
                {
                    "First" or "FirstOrDefault" or "Single" or "SingleOrDefault" or "Last" or "LastOrDefault" => method.Parameters.Length == 1,
                    "ElementAt" or "ElementAtOrDefault" => method.Parameters.Length == 2 && otherArguments.All(argument => IsZero(argument.Value)),
                    _ => false,
                };

            case IPropertyReferenceOperation { Property.IsIndexer: true, Arguments: [var argument] } propertyReference:
                return IsZero(argument.Value) && AreEquivalent(propertyReference.Instance, valueOperation);

            case IArrayElementReferenceOperation { Indices: [var index] } arrayElementReference:
                return IsZero(index) && AreEquivalent(arrayElementReference.ArrayReference, valueOperation);

            default:
                return false;
        }

        static bool IsLinqMethod(IMethodSymbol method)
        {
            method = method.ReducedFrom ?? method;
            return method.IsExtensionMethod && method.ContainingNamespace is { Name: "Linq", ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } };
        }

        static bool IsZero(IOperation operation)
        {
            return operation.UnwrapImplicitConversions().ConstantValue is { HasValue: true, Value: 0 };
        }
    }

    private static bool IsTypeRederivation(IOperation operation, IOperation valueOperation)
    {
        return operation is IConversionOperation { IsImplicit: false, Conversion: { IsUserDefined: false, IsNumeric: false } } conversion &&
               AreEquivalent(conversion.Operand, valueOperation);
    }

    private static bool IsNotNullRederivation(IOperation operation, IOperation valueOperation)
    {
        return operation switch
        {
            IPropertyReferenceOperation { Property: { Name: "Value", ContainingType.OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } } propertyReference =>
                AreEquivalent(propertyReference.Instance, valueOperation),
            IInvocationOperation { TargetMethod: { Name: "GetValueOrDefault", Parameters.Length: 0, ContainingType.OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } } invocation =>
                AreEquivalent(invocation.Instance, valueOperation),
            _ => IsTypeRederivation(operation, valueOperation),
        };
    }

    private static bool IsContainsRederivation(IOperation operation, IOperation valueOperation, IOperation keyOperation)
    {
        return operation is IPropertyReferenceOperation { Property.IsIndexer: true, Arguments: [var argument] } propertyReference &&
               AreEquivalent(propertyReference.Instance, valueOperation) &&
               AreEquivalent(argument.Value, keyOperation);
    }

    /// <summary>
    /// Returns whether replacing the operation with a local copy of its value preserves the behavior. An array element
    /// of a value type is a variable: assigning one of its members or passing it by reference modifies the element.
    /// </summary>
    private static bool IsReadOfValue(IOperation operation)
    {
        if (operation.Syntax.Parent is RefExpressionSyntax)
            return false;

        if (operation.Type is not { IsValueType: true })
            return true;

        var current = operation;
        while (true)
        {
            var parent = current.Parent;
            switch (parent)
            {
                case IConversionOperation { IsImplicit: true }:
                case IParenthesizedOperation:
                    current = parent;
                    continue;

                case IMemberReferenceOperation memberReference when memberReference.Instance == current:
                    if (memberReference.Type is not { IsValueType: true })
                        return !IsWriteTarget(memberReference);

                    current = parent;
                    continue;

                case IInvocationOperation invocation when invocation.Instance == current:
                    return invocation.TargetMethod.IsReadOnly || current.Type is { IsReadOnly: true };

                case IArgumentOperation { Parameter.RefKind: not RefKind.None }:
                    return false;

                default:
                    return !IsWriteTarget(current);
            }
        }

        static bool IsWriteTarget(IOperation operation)
        {
            return operation.Parent switch
            {
                IAssignmentOperation assignment => assignment.Target == operation,
                IIncrementOrDecrementOperation incrementOrDecrement => incrementOrDecrement.Target == operation,
                _ => false,
            };
        }
    }

    private static IEnumerable<IOperation> DescendantsAndSelf(IOperation operation, bool includeFunctions)
    {
        var stack = new Stack<IOperation>();
        stack.Push(operation);
        while (stack.Count > 0)
        {
            var current = stack.Pop();
            yield return current;

            if (!includeFunctions && current is IAnonymousFunctionOperation or ILocalFunctionOperation)
                continue;

            foreach (var child in current.ChildOperations.Reverse())
            {
                stack.Push(child);
            }
        }
    }

    internal enum AssertionKind
    {
        None,
        Single,
        Type,
        NotNull,
        Contains,
    }

    private sealed record AnalysisContext(
        AssertionKind Kind,
        INamedTypeSymbol AssertType,
        IMethodSymbol TargetMethod,
        IOperation ValueOperation,
        IOperation? KeyOperation,
        ImmutableHashSet<ISymbol> TrackedSymbols,
        ImmutableArray<IOperation> Containers,
        ImmutableArray<INamedTypeSymbol> DeclaringTypes);

    internal sealed record AssertionReturnValueMatch(
        IExpressionStatementOperation AssertionStatement,
        AssertionKind Kind,
        ImmutableArray<IOperation> Rederivations);
}
