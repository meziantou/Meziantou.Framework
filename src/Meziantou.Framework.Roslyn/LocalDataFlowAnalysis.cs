#if !MEZIANTOU_FRAMEWORK_ROSLYN_ENABLE_WARNINGS
#pragma warning disable
#endif
#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Meziantou.Framework.Roslyn;

#if !MEZIANTOU_FRAMEWORK_ROSLYN_DISABLE_EMBEDDEDATTRIBUTE
[Microsoft.CodeAnalysis.Embedded]
#endif
internal static partial class LocalDataFlowAnalysis
{
    // An analyzer calls the helpers for many operations of the same member or type: the writes are searched once
    private static readonly ConditionalWeakTable<SemanticModel, LocalWritesCache> LocalWritesCaches = new();
    private static readonly ConditionalWeakTable<Compilation, WrittenMembersCache> WrittenMembersCaches = new();

    public static ITypeSymbol? GetActualType(this IOperation operation, CancellationToken cancellationToken)
    {
        return operation.GetActualType(useDataFlowAnalysis: true, cancellationToken);
    }

    public static ITypeSymbol? GetActualType(this IOperation operation, bool useDataFlowAnalysis, CancellationToken cancellationToken)
    {
        if (!useDataFlowAnalysis)
            return UnwrapIdentityPreservingConversions(operation).Type;

        try
        {
            return GetActualTypeUsingDataFlowAnalysis(operation, cancellationToken);
        }
        catch (InvalidOperationException)
        {
            // Roslyn throws for some invalid code, such as the assignment of the attribute "[A($$ = 0)]"
            return UnwrapIdentityPreservingConversions(operation).Type;
        }
    }

    private static ITypeSymbol? GetActualTypeUsingDataFlowAnalysis(IOperation operation, CancellationToken cancellationToken)
    {
        operation = UnwrapIdentityPreservingConversions(operation);
        HashSet<ISymbol>? visitedSymbols = null;
        while (true)
        {
            var value = GetFlowValue(operation, ref visitedSymbols, cancellationToken);
            if (value is null || value == operation)
                return operation.Type;

            // Some values have no type, such as the null literal of "Type type = null;". The type of the
            // current operation is more accurate than no type at all.
            var unwrappedValue = UnwrapIdentityPreservingConversions(value);
            if (unwrappedValue.Type is null)
                return operation.Type;

            operation = unwrappedValue;
        }
    }

    public static bool TryGetConstantValue(this IOperation operation, out object? value, CancellationToken cancellationToken)
    {
        return operation.TryGetConstantValue(useDataFlowAnalysis: true, out value, cancellationToken);
    }

    public static bool TryGetConstantValue(this IOperation operation, bool useDataFlowAnalysis, out object? value, CancellationToken cancellationToken)
    {
        if (!useDataFlowAnalysis)
            return TryGetConstantValueCore(operation, useDataFlowAnalysis: false, out value, cancellationToken);

        try
        {
            return TryGetConstantValueCore(operation, useDataFlowAnalysis: true, out value, cancellationToken);
        }
        catch (InvalidOperationException)
        {
            // Roslyn throws for some invalid code, such as the assignment of the attribute "[A($$ = 0)]"
            return TryGetConstantValueCore(operation, useDataFlowAnalysis: false, out value, cancellationToken);
        }
    }

    private static bool TryGetConstantValueCore(IOperation operation, bool useDataFlowAnalysis, out object? value, CancellationToken cancellationToken)
    {
        HashSet<ISymbol>? visitedSymbols = null;

        // The target types of the numeric conversions to apply to the constant, from the outermost to the innermost
        List<SpecialType>? numericConversions = null;
        while (true)
        {
            // The constant of a conversion is the converted value, such as 3L for the conversion of "long value = 3;"
            if (operation.ConstantValue.HasValue)
            {
                value = operation.ConstantValue.Value;
                return numericConversions is null || TryApplyNumericConversions(numericConversions, ref value);
            }

            if (operation is IConversionOperation conversion)
            {
                if (IsImplicitNumericConversion(conversion))
                {
                    numericConversions ??= [];
                    numericConversions.Add(conversion.Type!.SpecialType);
                }
                else if (!IsIdentityPreservingConversion(conversion))
                {
                    break;
                }

                operation = conversion.Operand;
                continue;
            }

            if (!useDataFlowAnalysis)
                break;

            var flowValue = GetFlowValue(operation, ref visitedSymbols, cancellationToken);
            if (flowValue is null || flowValue == operation)
                break;

            operation = flowValue;
        }

        value = null;
        return false;
    }

    /// <summary>
    /// Indicates whether the operation is an implicit conversion between two numeric types whose size does not depend on the platform. Such a conversion never
    /// overflows, but it can lose precision, such as the one from <see langword="int"/> to <see langword="float"/>.
    /// </summary>
    private static bool IsImplicitNumericConversion(IConversionOperation operation)
    {
        if (!operation.IsImplicit || operation.Language is not LanguageNames.CSharp)
            return false;

        // The type of the operand matters too: Roslyn represents the constants of type nint with an int
        return operation.GetConversion() is { IsImplicit: true, IsNumeric: true } &&
            IsFixedSizeNumericType(operation.Operand.Type) &&
            IsFixedSizeNumericType(operation.Type);

        static bool IsFixedSizeNumericType(ITypeSymbol? type)
        {
            return type?.SpecialType is
                SpecialType.System_Char or
                SpecialType.System_SByte or
                SpecialType.System_Byte or
                SpecialType.System_Int16 or
                SpecialType.System_UInt16 or
                SpecialType.System_Int32 or
                SpecialType.System_UInt32 or
                SpecialType.System_Int64 or
                SpecialType.System_UInt64 or
                SpecialType.System_Single or
                SpecialType.System_Double or
                SpecialType.System_Decimal;
        }
    }

    /// <summary>Applies the conversions from the last one of the list to the first one. Each one can lose precision, so none can be skipped.</summary>
    private static bool TryApplyNumericConversions(List<SpecialType> targetTypes, ref object? value)
    {
        for (var i = targetTypes.Count - 1; i >= 0; i--)
        {
            value = ConvertNumericValue(value, targetTypes[i]);
            if (value is null)
                return false;
        }

        return true;
    }

    /// <summary>Applies an implicit numeric conversion, or returns <see langword="null"/> when there is no such conversion.</summary>
    private static object? ConvertNumericValue(object? value, SpecialType targetType)
    {
        // The first conversion of each value does not lose anything
        return value switch
        {
            sbyte number => ConvertSignedInteger(number, targetType),
            short number => ConvertSignedInteger(number, targetType),
            int number => ConvertSignedInteger(number, targetType),
            long number => ConvertSignedInteger(number, targetType),
            char number => ConvertUnsignedInteger(number, targetType),
            byte number => ConvertUnsignedInteger(number, targetType),
            ushort number => ConvertUnsignedInteger(number, targetType),
            uint number => ConvertUnsignedInteger(number, targetType),
            ulong number => ConvertUnsignedInteger(number, targetType),
            float number when targetType is SpecialType.System_Double => (double)number,
            _ => null,
        };

        // The casts to object prevent the switch expressions from converting all the values to a common type
        static object? ConvertSignedInteger(long value, SpecialType targetType) => targetType switch
        {
            SpecialType.System_Int16 => (object)(short)value,
            SpecialType.System_Int32 => (object)(int)value,
            SpecialType.System_Int64 => (object)value,
            SpecialType.System_Single => (object)(float)value,
            SpecialType.System_Double => (object)(double)value,
            SpecialType.System_Decimal => (object)(decimal)value,
            _ => null,
        };

        static object? ConvertUnsignedInteger(ulong value, SpecialType targetType) => targetType switch
        {
            SpecialType.System_Int16 => (object)(short)value,
            SpecialType.System_UInt16 => (object)(ushort)value,
            SpecialType.System_Int32 => (object)(int)value,
            SpecialType.System_UInt32 => (object)(uint)value,
            SpecialType.System_Int64 => (object)(long)value,
            SpecialType.System_UInt64 => (object)value,
            SpecialType.System_Single => (object)(float)value,
            SpecialType.System_Double => (object)(double)value,
            SpecialType.System_Decimal => (object)(decimal)value,
            _ => null,
        };
    }

    private static IOperation UnwrapIdentityPreservingConversions(IOperation operation)
    {
        while (operation is IConversionOperation conversion && IsIdentityPreservingConversion(conversion))
        {
            operation = conversion.Operand;
        }

        return operation;
    }

    /// <summary>
    /// Indicates whether the result of an implicit conversion is the value of its operand. The numeric, enum, user-defined, interpolated string, etc.
    /// conversions create another value.
    /// </summary>
    private static bool IsIdentityPreservingConversion(IConversionOperation operation)
    {
        if (!operation.IsImplicit)
            return false;

        if (operation.Language is not LanguageNames.CSharp)
            return operation.Conversion is { IsIdentity: true } or { IsReference: true };

        var conversion = operation.GetConversion();
        if (conversion.IsUserDefined)
            return false;

        if (conversion.IsIdentity || conversion.IsReference || conversion.IsBoxing || conversion.IsNullLiteral)
            return true;

        // The operand already has the target type: "Sample value = new();", "List<int> value = [1];", "long? value = condition ? 1 : null;"
        if (conversion.IsObjectCreation || conversion.IsConditionalExpression || conversion.IsSwitchExpression || conversion.IsDefaultLiteral)
            return true;

#if ROSLYN_4_8_OR_GREATER
        if (conversion.IsCollectionExpression)
            return true;
#endif

        // "int? value = 3;" holds an int, but "long? value = 3;" converts it to a long
        return conversion.IsNullable && SymbolEquals(operation.Operand.Type, operation.Type.GetUnderlyingNullableTypeOrSelf());
    }

    private static IOperation? GetFlowValue(IOperation operation, ref HashSet<ISymbol>? visitedSymbols, CancellationToken cancellationToken)
    {
        return operation switch
        {
            ILocalReferenceOperation localReference => GetLocalValue(localReference, cancellationToken),
            IFieldReferenceOperation fieldReference => TryVisit(ref visitedSymbols, fieldReference.Field) ? GetFieldValue(fieldReference, cancellationToken) : null,
            IPropertyReferenceOperation propertyReference => TryVisit(ref visitedSymbols, propertyReference.Property) ? GetPropertyValue(propertyReference, cancellationToken) : null,
            _ => null,
        };
    }

    /// <summary>
    /// Records a member already resolved by the current data flow walk. Members can reference each other
    /// (<c>private static readonly int a = b;</c> and <c>private static readonly int b = a;</c>), so walking
    /// a member twice means the chain is cyclic and must be abandoned.
    /// </summary>
    private static bool TryVisit(ref HashSet<ISymbol>? visitedSymbols, ISymbol symbol)
    {
        visitedSymbols ??= new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        return visitedSymbols.Add(symbol);
    }

    /// <summary>
    /// Returns the value assigned by the last write of the local that always runs before the read. That write is in a previous statement of the block that
    /// contains the statement of the read, so nothing can skip it or run between them, except the writes that the statement of the read contains.
    /// </summary>
    private static IOperation? GetLocalValue(ILocalReferenceOperation operation, CancellationToken cancellationToken)
    {
        if (operation.SemanticModel is not { } semanticModel)
            return null;

        // The value of a ref local can be changed through the variable it references
        var local = operation.Local;
        if (local.RefKind is not RefKind.None || local.IsFixed)
            return null;

        var read = operation.Syntax;
        var readStatement = read.FirstAncestorOrSelf<StatementSyntax>();
        if (readStatement is null)
            return null;

        var cache = LocalWritesCaches.GetValue(semanticModel, static _ => new LocalWritesCache());
        var writes = cache.GetWrites(semanticModel, local, read, cancellationToken);
        if (writes is null)
            return null;

        // The statements are compared in source order, so a write that is textually after the read but reachable before it
        // through a jump would be missed. Give up as soon as the enclosing scope contains a label.
        if (cache.ContainsJumpStatement(read))
            return null;

        SyntaxNode? source = null;
        var firstWriteIndex = GetFirstIndex(writes, readStatement.SpanStart);
        for (var i = firstWriteIndex; i < writes.Length && writes[i].SpanStart < readStatement.Span.End; i++)
        {
            var write = writes[i];

            // "int a = 1, b = a;" or "for (int i = 0; i < length; ) { }"
            if (write is VariableDeclaratorSyntax { Initializer: not null } && write.Span.End <= read.SpanStart && GetStatement(write) == readStatement)
            {
                source = write;
                continue;
            }

            if (CanRunBefore(write, read, readStatement))
                return null;
        }

        source ??= firstWriteIndex > 0 ? GetSource(semanticModel, writes, firstWriteIndex - 1, readStatement, cancellationToken) : null;

        return source switch
        {
            VariableDeclaratorSyntax { Initializer.Value: { } value } => GetConvertedValue(semanticModel, value, cancellationToken),
            AssignmentExpressionSyntax assignment => GetConvertedValue(semanticModel, assignment.Right, cancellationToken),
            _ => null,
        };
    }

    /// <summary>Indicates whether a write in the statement of the read can run before the read.</summary>
    private static bool CanRunBefore(SyntaxNode write, SyntaxNode read, StatementSyntax readStatement)
    {
        if (IsEvaluatedInLoop(read, readStatement))
            return true;

        // The target of "x = x + 1" is written after its value is read, and so is the one of "x++" or "M(out x)"
        if (write.Span.Contains(read.Span))
            return write is VariableDeclaratorSyntax;

        // The header of a statement, such as the condition of an if, runs before the statements it contains
        return GetStatement(write) == readStatement || write.SpanStart < read.SpanStart;
    }

    /// <summary>Indicates whether the statement evaluates the expression several times, such as the condition of a loop.</summary>
    private static bool IsEvaluatedInLoop(SyntaxNode expression, StatementSyntax statement)
    {
        return statement switch
        {
            WhileStatementSyntax or DoStatementSyntax => true,
            ForStatementSyntax forStatement => expression.SpanStart >= forStatement.FirstSemicolonToken.SpanStart,
            CommonForEachStatementSyntax forEachStatement => !forEachStatement.Expression.Span.Contains(expression.Span),
            _ => false,
        };
    }

    /// <summary>
    /// Returns the declarator or the assignment that gives its value to the local at the end of the statement that contains the write, or <see langword="null"/>
    /// when the statement does not always run before <paramref name="readStatement"/> or when the value is unknown.
    /// </summary>
    private static SyntaxNode? GetSource(SemanticModel semanticModel, SyntaxNode[] writes, int lastWriteIndex, StatementSyntax readStatement, CancellationToken cancellationToken)
    {
        if (GetPreviousStatement(writes[lastWriteIndex], readStatement) is not { } statement)
            return null;

        // The writes of the statement
        var firstWriteIndex = GetFirstIndex(writes, statement.SpanStart);
        for (var i = firstWriteIndex; i <= lastWriteIndex; i++)
        {
            // The write of a declarator, or of the assignment of the statement, is the last one of its expression: "x = (x = 2) + 1;"
            // Another declarator can write the local after that: "int x = 1, y = x++;"
            if (writes[i] is VariableDeclaratorSyntax { Initializer: not null } declarator && statement is LocalDeclarationStatementSyntax)
                return writes[lastWriteIndex].SpanStart < declarator.Span.End ? declarator : null;

            if (writes[i].Parent == statement && statement is ExpressionStatementSyntax && IsAssignmentOfLocal(writes[i]))
                return writes[i];
        }

        // "y = x = 2;"
        if (firstWriteIndex == lastWriteIndex &&
            statement is ExpressionStatementSyntax or LocalDeclarationStatementSyntax &&
            IsAssignmentOfLocal(writes[lastWriteIndex]) &&
            IsAlwaysEvaluated(semanticModel, writes[lastWriteIndex], statement, cancellationToken))
        {
            return writes[lastWriteIndex];
        }

        return null;

        // The local can also be an element of a tuple
        static bool IsAssignmentOfLocal(SyntaxNode write)
        {
            return write is AssignmentExpressionSyntax assignment && assignment.IsKind(SyntaxKind.SimpleAssignmentExpression) && RemoveParentheses(assignment.Left) is IdentifierNameSyntax;
        }
    }

    /// <summary>Returns the statement that contains the write when it is before <paramref name="statement"/> in the same block.</summary>
    private static StatementSyntax? GetPreviousStatement(SyntaxNode write, StatementSyntax statement)
    {
        var container = statement.Parent switch
        {
            BlockSyntax block => block,
            // Top-level statements are spread over multiple members of the compilation unit
            GlobalStatementSyntax { Parent: { } compilationUnit } => compilationUnit,
            _ => null,
        };
        if (container is null)
            return null;

        for (var current = write; current is not null; current = current.Parent)
        {
            if (current.Parent == container)
                return current is GlobalStatementSyntax globalStatement ? globalStatement.Statement : current as StatementSyntax;
        }

        return null;
    }

    /// <summary>Indicates whether an expression runs each time the statement that contains it runs.</summary>
    private static bool IsAlwaysEvaluated(SemanticModel semanticModel, SyntaxNode expression, StatementSyntax statement, CancellationToken cancellationToken)
    {
        for (var current = expression; current != statement; current = current.Parent)
        {
            switch (current.Parent)
            {
                case null:
                    return false;

                case BinaryExpressionSyntax binary when binary.Right == current && binary.Kind() is SyntaxKind.LogicalAndExpression or SyntaxKind.LogicalOrExpression or SyntaxKind.CoalesceExpression:
                case AssignmentExpressionSyntax assignment when assignment.Right == current && assignment.IsKind(SyntaxKind.CoalesceAssignmentExpression):
                case ConditionalExpressionSyntax conditional when conditional.Condition != current:
                case ConditionalAccessExpressionSyntax conditionalAccess when conditionalAccess.WhenNotNull == current:
                case SwitchExpressionSyntax switchExpression when switchExpression.GoverningExpression != current:
                // An interpolated string handler can skip the interpolations
                case InterpolationSyntax:
                    return false;

                // The compiler removes the calls to the methods marked with [Conditional], and to the partial methods without implementation, with their arguments
                case InvocationExpressionSyntax invocation when invocation.ArgumentList == current:
                    if (semanticModel.GetSymbolInfo(invocation, cancellationToken).Symbol is not IMethodSymbol method)
                        return false;

                    method = method.ReducedFrom ?? method.OriginalDefinition;
                    if (method.IsConditional || method is { IsPartialDefinition: true, PartialImplementationPart: null })
                        return false;

                    break;
            }
        }

        return true;
    }

    /// <summary>Gets the value of an expression after its implicit conversions, such as the conversion to <see langword="long"/> of <c>long value = 3;</c>.</summary>
    private static IOperation? GetConvertedValue(SemanticModel semanticModel, ExpressionSyntax expression, CancellationToken cancellationToken)
    {
        // GetOperation never returns an implicit operation: it is the parent of the one of the expression
        var operation = semanticModel.GetOperation(RemoveParentheses(expression), cancellationToken);
        while (operation?.Parent is IConversionOperation { IsImplicit: true } conversion)
        {
            operation = conversion;
        }

        return operation;
    }

    private static IOperation? GetFieldValue(IFieldReferenceOperation operation, CancellationToken cancellationToken)
    {
        var field = operation.Field;
        if (!field.IsReadOnly || field.DeclaredAccessibility is not Accessibility.Private)
            return null;

        return GetInitializerValue(operation.SemanticModel, field, cancellationToken);
    }

    private static IOperation? GetPropertyValue(IPropertyReferenceOperation operation, CancellationToken cancellationToken)
    {
        var property = operation.Property;
        if (property.SetMethod is not null || property.DeclaredAccessibility is not Accessibility.Private)
            return null;

        return GetInitializerValue(operation.SemanticModel, property, cancellationToken);
    }

    private static IOperation? GetInitializerValue(SemanticModel? semanticModel, ISymbol member, CancellationToken cancellationToken)
    {
        if (semanticModel is null)
            return null;

        // The initializers do not run for default(T), nor for the elements of an array
        member = member.OriginalDefinition;
        if (!member.IsStatic && member.ContainingType.IsValueType)
            return null;

        foreach (var syntaxReference in member.DeclaringSyntaxReferences)
        {
            var value = syntaxReference.GetSyntax(cancellationToken) switch
            {
                VariableDeclaratorSyntax variableDeclarator => variableDeclarator.Initializer?.Value,
                PropertyDeclarationSyntax propertyDeclaration when IsAutoProperty(propertyDeclaration) => propertyDeclaration.Initializer?.Value,
                _ => null,
            };
            if (value is null)
                continue;

            var cache = WrittenMembersCaches.GetValue(semanticModel.Compilation, static _ => new WrittenMembersCache());
            if (cache.IsWritten(semanticModel, member, cancellationToken))
                return null;

            if (!TryGetSemanticModel(semanticModel, value, out var initializerSemanticModel))
                return null;

            return GetConvertedValue(initializerSemanticModel, value, cancellationToken);
        }

        return null;
    }

    /// <summary>Indicates whether the value of the property is the one of its field. The accessors of a partial property are in another declaration.</summary>
    private static bool IsAutoProperty(PropertyDeclarationSyntax property)
    {
        return property.AccessorList is { } accessorList &&
            accessorList.Accessors.All(accessor => accessor.Body is null && accessor.ExpressionBody is null) &&
            !property.Modifiers.Any(SyntaxKind.PartialKeyword);
    }

    /// <summary>Gets the expressions whose variable is written, or can be written through a reference, by the node itself. The nested nodes are not considered.</summary>
    private static IEnumerable<ExpressionSyntax> GetWriteTargets(SyntaxNode node)
    {
        switch (node)
        {
            case AssignmentExpressionSyntax assignmentExpression:
                return GetAssignmentTargets(assignmentExpression.Left);

            case PrefixUnaryExpressionSyntax prefixUnaryExpression when prefixUnaryExpression.Kind() is SyntaxKind.PreIncrementExpression or SyntaxKind.PreDecrementExpression or SyntaxKind.AddressOfExpression:
                return [RemoveParentheses(prefixUnaryExpression.Operand)];

            case PostfixUnaryExpressionSyntax postfixUnaryExpression when postfixUnaryExpression.Kind() is SyntaxKind.PostIncrementExpression or SyntaxKind.PostDecrementExpression:
                return [RemoveParentheses(postfixUnaryExpression.Operand)];

            case ArgumentSyntax argument when argument.RefKindKeyword.Kind() is SyntaxKind.RefKeyword or SyntaxKind.OutKeyword:
                return [RemoveParentheses(argument.Expression)];

            case RefExpressionSyntax refExpression:
                return [RemoveParentheses(refExpression.Expression)];

            case MakeRefExpressionSyntax makeRefExpression:
                return [RemoveParentheses(makeRefExpression.Expression)];

            // The receiver of an extension member can be a ref parameter
            case MemberAccessExpressionSyntax memberAccessExpression:
                return [RemoveParentheses(memberAccessExpression.Expression)];

            case ElementAccessExpressionSyntax elementAccessExpression:
                return [RemoveParentheses(elementAccessExpression.Expression)];

            default:
                return [];
        }
    }

    private static IEnumerable<ExpressionSyntax> GetAssignmentTargets(ExpressionSyntax expression)
    {
        expression = RemoveParentheses(expression);
        if (expression is TupleExpressionSyntax tuple)
            return tuple.Arguments.SelectMany(argument => GetAssignmentTargets(argument.Expression));

        return [expression];
    }

    /// <summary>
    /// Indicates whether a member access or an element access can write the variable it is applied to: its member is an extension member with a
    /// <see langword="ref"/> receiver. The members of the type itself do not matter, as they change neither the constants nor the types.
    /// </summary>
    private static bool CanWriteReceiver(SemanticModel semanticModel, ExpressionSyntax access, ITypeSymbol? receiverType, CancellationToken cancellationToken)
    {
        if (receiverType is null or { IsReferenceType: true })
            return false;

        var symbol = semanticModel.GetSymbolInfo(access, cancellationToken).Symbol;
        if (symbol is IMethodSymbol { ReducedFrom: { } extensionMethod })
            return extensionMethod.Parameters[0].RefKind is RefKind.Ref;

        if (symbol?.ContainingType is not { } containingType)
            return true;

#if ROSLYN_5_0_OR_GREATER
        return containingType.IsExtension && containingType.ExtensionParameter?.RefKind is not RefKind.None and not RefKind.In and not RefKind.RefReadOnlyParameter;
#else
        // TypeKind.Extension: this version of Roslyn cannot tell whether the receiver is a ref parameter
        return containingType.TypeKind is (TypeKind)14;
#endif
    }

    /// <summary>Indicates whether a <see langword="ref"/> argument can be stored or returned by the method, so the variable can be written later.</summary>
    private static bool CanKeepReference(SemanticModel semanticModel, ArgumentSyntax argument, CancellationToken cancellationToken)
    {
        if (argument.Parent?.Parent is not { } call || semanticModel.GetSymbolInfo(call, cancellationToken).Symbol is not IMethodSymbol method)
            return true;

        // Only a ref struct can store a reference
        return method.ReturnsByRef ||
            method.ReturnsByRefReadonly ||
            method.ReturnType.IsRefLikeType ||
            method.ReturnType.TypeKind is TypeKind.Pointer ||
            method.ContainingType is { IsRefLikeType: true } ||
            method.Parameters.Any(parameter => parameter.Type.IsRefLikeType);
    }

    private static ExpressionSyntax RemoveParentheses(ExpressionSyntax expression)
    {
        while (true)
        {
            switch (expression)
            {
                case ParenthesizedExpressionSyntax parenthesizedExpression:
                    expression = parenthesizedExpression.Expression;
                    break;

                case PostfixUnaryExpressionSyntax postfixUnaryExpression when postfixUnaryExpression.IsKind(SyntaxKind.SuppressNullableWarningExpression):
                    expression = postfixUnaryExpression.Operand;
                    break;

                default:
                    return expression;
            }
        }
    }

    private static StatementSyntax? GetStatement(SyntaxNode node)
    {
        return node.FirstAncestorOrSelf<StatementSyntax>();
    }

    /// <summary>Gets the index of the first node that starts at or after a position. The nodes are sorted by position.</summary>
    private static int GetFirstIndex(SyntaxNode[] nodes, int position)
    {
        var start = 0;
        var end = nodes.Length;
        while (start < end)
        {
            var middle = start + ((end - start) / 2);
            if (nodes[middle].SpanStart < position)
            {
                start = middle + 1;
            }
            else
            {
                end = middle;
            }
        }

        return start;
    }

    private static bool TryGetSemanticModel(SemanticModel semanticModel, SyntaxNode syntax, [NotNullWhen(true)] out SemanticModel? result)
    {
        if (semanticModel.SyntaxTree == syntax.SyntaxTree)
        {
            result = semanticModel;
            return true;
        }

        if (!semanticModel.Compilation.ContainsSyntaxTree(syntax.SyntaxTree))
        {
            result = null;
            return false;
        }

        result = semanticModel.Compilation.GetSemanticModel(syntax.SyntaxTree);
        return true;
    }

    /// <summary>
    /// Returns the member that can contain the assignments of a local. Unlike <see cref="GetEnclosingScope"/>, it walks
    /// past lambdas and local functions: a local declared in a method can be assigned anywhere in that method.
    /// </summary>
    private static SyntaxNode GetDeclaringMember(SyntaxNode syntax)
    {
        var current = syntax;
        while (true)
        {
            // Top-level statements are spread over multiple members of the compilation unit
            if (current is GlobalStatementSyntax { Parent: { } compilationUnit })
                return compilationUnit;

            if (current is MemberDeclarationSyntax)
                return current;

            if (current.Parent is null)
                return current;

            current = current.Parent;
        }
    }

    private static SyntaxNode? GetEnclosingScope(SyntaxNode syntax)
    {
        for (var current = syntax; current is not null; current = current.Parent)
        {
            if (current is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax or CompilationUnitSyntax)
                return current;

            if (current is MemberDeclarationSyntax and not GlobalStatementSyntax)
                return current;
        }

        return null;
    }

    /// <summary>
    /// Returns the closest node whose code is compiled to another method than the one of the member: a lambda, a local function, or a clause of a query.
    /// A local is captured when it is used in another function than the one that declares it.
    /// </summary>
    private static SyntaxNode? GetEnclosingFunction(SyntaxNode syntax)
    {
        for (var current = syntax; current.Parent is { } parent; current = parent)
        {
            switch (parent)
            {
                // The source of a query and the ones of its joins are evaluated in the method
                case FromClauseSyntax fromClause when fromClause.Expression == current && fromClause.Parent is QueryExpressionSyntax:
                case JoinClauseSyntax joinClause when joinClause.InExpression == current:
                    break;

                case AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax or QueryClauseSyntax or SelectOrGroupClauseSyntax:
                    return parent;

                case MemberDeclarationSyntax and not GlobalStatementSyntax:
                    return null;
            }
        }

        return null;
    }

    private static bool SymbolEquals(ISymbol? symbol, ISymbol? expectedSymbol)
    {
        return symbol is not null && expectedSymbol is not null && SymbolEqualityComparer.Default.Equals(symbol, expectedSymbol);
    }

    /// <summary>The writes of the locals of a syntax tree.</summary>
    private sealed class LocalWritesCache
    {
        private readonly ConcurrentDictionary<SyntaxNode, MemberWrites> _members = new();
        private readonly ConcurrentDictionary<SyntaxNode, bool> _containsJumpStatement = new();

        /// <summary>
        /// Gets the nodes that write a local (declarators, assignments, increments and arguments), sorted by position. Returns <see langword="null"/> when the
        /// local can also be written in a way that the order of the statements does not show: it is captured, or a reference to it exists.
        /// </summary>
        public SyntaxNode[]? GetWrites(SemanticModel semanticModel, ILocalSymbol local, SyntaxNode read, CancellationToken cancellationToken)
        {
            foreach (var syntaxReference in local.DeclaringSyntaxReferences)
            {
                if (syntaxReference.SyntaxTree != read.SyntaxTree)
                    continue;

                var scope = GetDeclaringMember(syntaxReference.GetSyntax(cancellationToken));
                if (!_members.TryGetValue(scope, out var memberWrites))
                {
                    memberWrites = _members.GetOrAdd(scope, new MemberWrites(scope, cancellationToken));
                }

                return memberWrites.GetWrites(semanticModel, local, cancellationToken);
            }

            return null;
        }

        public bool ContainsJumpStatement(SyntaxNode syntax)
        {
            if (GetEnclosingScope(syntax) is not { } scope)
                return false;

            return _containsJumpStatement.GetOrAdd(scope, static scope => scope.DescendantNodes().Any(node => node is LabeledStatementSyntax or GotoStatementSyntax));
        }
    }

    /// <summary>The writes of the locals of a member. The nodes are found by name, and bound only when a local with this name is read.</summary>
    private sealed class MemberWrites
    {
        private readonly Dictionary<string, List<IdentifierNameSyntax>> _references = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<(SyntaxNode Write, IdentifierNameSyntax? Target)>> _writes = new(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, Dictionary<ISymbol, SyntaxNode[]?>> _locals = new(StringComparer.Ordinal);

        public MemberWrites(SyntaxNode scope, CancellationToken cancellationToken)
        {
            foreach (var node in scope.DescendantNodes())
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (node is IdentifierNameSyntax identifierName)
                {
                    Add(_references, identifierName.Identifier.ValueText, identifierName);
                }
                else if (node is VariableDeclaratorSyntax variableDeclarator)
                {
                    Add(_writes, variableDeclarator.Identifier.ValueText, (variableDeclarator, null));
                }
                else
                {
                    foreach (var target in GetWriteTargets(node))
                    {
                        if (target is IdentifierNameSyntax targetName)
                        {
                            Add(_writes, targetName.Identifier.ValueText, (node, targetName));
                        }
                    }
                }
            }

            static void Add<T>(Dictionary<string, List<T>> dictionary, string name, T value)
            {
                if (!dictionary.TryGetValue(name, out var values))
                {
                    values = [];
                    dictionary.Add(name, values);
                }

                values.Add(value);
            }
        }

        public SyntaxNode[]? GetWrites(SemanticModel semanticModel, ILocalSymbol local, CancellationToken cancellationToken)
        {
            if (!_locals.TryGetValue(local.Name, out var locals))
            {
                locals = _locals.GetOrAdd(local.Name, FindWrites(semanticModel, local.Name, cancellationToken));
            }

            return locals.TryGetValue(local, out var writes) ? writes : [];
        }

        private Dictionary<ISymbol, SyntaxNode[]?> FindWrites(SemanticModel semanticModel, string name, CancellationToken cancellationToken)
        {
            var unknownLocals = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
            if (_references.TryGetValue(name, out var references))
            {
                foreach (var reference in references)
                {
                    if (GetEnclosingFunction(reference) is not { } function)
                        continue;

                    if (semanticModel.GetSymbolInfo(reference, cancellationToken).Symbol is ILocalSymbol local && IsDeclaredOutside(local, function, cancellationToken))
                    {
                        unknownLocals.Add(local);
                    }
                }
            }

            var writesByLocal = new Dictionary<ISymbol, List<SyntaxNode>>(SymbolEqualityComparer.Default);
            if (_writes.TryGetValue(name, out var writes))
            {
                foreach (var (write, target) in writes)
                {
                    var symbol = target is null ? semanticModel.GetDeclaredSymbol(write, cancellationToken) : semanticModel.GetSymbolInfo(target, cancellationToken).Symbol;
                    if (symbol is not ILocalSymbol local)
                        continue;

                    switch (write)
                    {
                        case MemberAccessExpressionSyntax or ElementAccessExpressionSyntax:
                            if (CanWriteReceiver(semanticModel, (ExpressionSyntax)write, local.Type, cancellationToken))
                            {
                                unknownLocals.Add(local);
                            }

                            continue;

                        case RefExpressionSyntax or MakeRefExpressionSyntax:
                        case PrefixUnaryExpressionSyntax when write.IsKind(SyntaxKind.AddressOfExpression):
                        case ArgumentSyntax argument when argument.RefKindKeyword.IsKind(SyntaxKind.RefKeyword) && CanKeepReference(semanticModel, argument, cancellationToken):
                            unknownLocals.Add(local);
                            continue;
                    }

                    if (!writesByLocal.TryGetValue(local, out var localWrites))
                    {
                        localWrites = [];
                        writesByLocal.Add(local, localWrites);
                    }

                    localWrites.Add(write);
                }
            }

            var result = new Dictionary<ISymbol, SyntaxNode[]?>(SymbolEqualityComparer.Default);
            foreach (var localWrites in writesByLocal)
            {
                result.Add(localWrites.Key, localWrites.Value.ToArray());
            }

            foreach (var local in unknownLocals)
            {
                result[local] = null;
            }

            return result;
        }

        private static bool IsDeclaredOutside(ILocalSymbol local, SyntaxNode function, CancellationToken cancellationToken)
        {
            foreach (var syntaxReference in local.DeclaringSyntaxReferences)
            {
                if (GetEnclosingFunction(syntaxReference.GetSyntax(cancellationToken)) == function)
                    return false;
            }

            return true;
        }
    }

    /// <summary>The members of the types of a compilation that are written outside of their initializer.</summary>
    private sealed class WrittenMembersCache
    {
        private readonly ConcurrentDictionary<ISymbol, HashSet<ISymbol>?> _types = new(SymbolEqualityComparer.Default);

        /// <summary>Indicates whether a private readonly field or a private get-only property can be written outside of its initializer.</summary>
        public bool IsWritten(SemanticModel semanticModel, ISymbol member, CancellationToken cancellationToken)
        {
            var type = member.ContainingType;
            if (!_types.TryGetValue(type, out var writtenMembers))
            {
                writtenMembers = _types.GetOrAdd(type, FindWrittenMembers(semanticModel, type, cancellationToken));
            }

            return writtenMembers is null || writtenMembers.Contains(member);
        }

        private static HashSet<ISymbol>? FindWrittenMembers(SemanticModel semanticModel, INamedTypeSymbol type, CancellationToken cancellationToken)
        {
            var result = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
            var members = new Dictionary<string, ITypeSymbol>(StringComparer.Ordinal);
            foreach (var member in type.GetMembers())
            {
                if (member is IFieldSymbol { IsReadOnly: true, DeclaredAccessibility: Accessibility.Private } field)
                {
                    members[field.Name] = field.Type;
                }
                else if (member is IPropertySymbol { SetMethod: null, DeclaredAccessibility: Accessibility.Private } property)
                {
                    members[property.Name] = property.Type;
                }
            }

            foreach (var syntaxReference in type.DeclaringSyntaxReferences)
            {
                var declaration = syntaxReference.GetSyntax(cancellationToken);
                if (!TryGetSemanticModel(semanticModel, declaration, out var declarationSemanticModel))
                    return null;

                foreach (var node in declaration.DescendantNodes())
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    foreach (var target in GetWriteTargets(node))
                    {
                        var name = target switch
                        {
                            IdentifierNameSyntax identifierName => identifierName.Identifier.ValueText,
                            MemberAccessExpressionSyntax memberAccess => memberAccess.Name.Identifier.ValueText,
                            MemberBindingExpressionSyntax memberBinding => memberBinding.Name.Identifier.ValueText,
                            _ => null,
                        };

                        if (name is null || !members.TryGetValue(name, out var memberType))
                            continue;

                        if (node is MemberAccessExpressionSyntax or ElementAccessExpressionSyntax && !CanWriteReceiver(declarationSemanticModel, (ExpressionSyntax)node, memberType, cancellationToken))
                            continue;

                        if (declarationSemanticModel.GetSymbolInfo(target, cancellationToken).Symbol is { } symbol)
                        {
                            result.Add(symbol.OriginalDefinition);
                        }
                    }
                }
            }

            return result;
        }
    }
}
