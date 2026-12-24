using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Formatting;
using Microsoft.CodeAnalysis.Operations;
using Microsoft.CodeAnalysis.Text;
using Meziantou.Framework.Roslyn;

namespace Meziantou.Framework.Analyzers.Assertions;

internal static class AssertionCodeFixHelpers
{
    internal static bool TryGetExpressionSyntax(IOperation operation, out ExpressionSyntax expression)
    {
        operation = operation.UnwrapImplicitConversions();

        // The syntax of the implicit instance is the member itself: Count instead of this in this.Count
        if (operation is IInstanceReferenceOperation { IsImplicit: true })
        {
            expression = SyntaxFactory.ThisExpression();
            return true;
        }

        if (operation.Syntax is ExpressionSyntax expressionSyntax)
        {
            expression = expressionSyntax;
            return true;
        }

        if (operation.Syntax is ArgumentSyntax argumentSyntax)
        {
            expression = argumentSyntax.Expression;
            return true;
        }

        expression = null!;
        return false;
    }

    internal static bool TryGetInvocationOperation(SemanticModel semanticModel, InvocationExpressionSyntax invocationExpression, CancellationToken cancellationToken, out IInvocationOperation invocationOperation)
    {
        if (semanticModel.GetOperation(invocationExpression, cancellationToken) is IInvocationOperation operation)
        {
            invocationOperation = operation;
            return true;
        }

        invocationOperation = null!;
        return false;
    }

    internal static ExpressionSyntax ReplaceMethodName(ExpressionSyntax expression, string methodName)
    {
        if (expression is MemberAccessExpressionSyntax memberAccessExpression)
            return memberAccessExpression.WithName(SyntaxFactory.IdentifierName(CreateIdentifier(memberAccessExpression.Name.Identifier, methodName)));

        if (expression is IdentifierNameSyntax identifierName)
            return identifierName.WithIdentifier(CreateIdentifier(identifierName.Identifier, methodName));

        return expression;
    }

    internal static ExpressionSyntax ReplaceMethodNameWithTypeArgument(ExpressionSyntax expression, string methodName, TypeSyntax typeArgument)
    {
        if (expression is MemberAccessExpressionSyntax memberAccessExpression)
            return memberAccessExpression.WithName(CreateGenericName(memberAccessExpression.Name.Identifier, methodName, typeArgument));

        if (expression is IdentifierNameSyntax identifierName)
            return CreateGenericName(identifierName.Identifier, methodName, typeArgument);

        return expression;
    }

    internal static SyntaxToken CreateIdentifier(SyntaxToken identifier, string text)
        => SyntaxFactory.Identifier(identifier.LeadingTrivia, text, identifier.TrailingTrivia);

    internal static GenericNameSyntax CreateGenericName(SyntaxToken identifier, string methodName, TypeSyntax typeArgument)
        => SyntaxFactory.GenericName(
            CreateIdentifier(identifier, methodName),
            SyntaxFactory.TypeArgumentList([typeArgument.WithoutTrivia()]));

    /// <summary>
    /// Finds the outer Assert.True/False invocation that wraps the node at <paramref name="diagnosticNode"/>.
    /// The diagnostic is reported on the inner invocation, so we skip one level.
    /// </summary>
    internal static InvocationExpressionSyntax? TryFindOuterAssertInvocation(SyntaxNode diagnosticNode)
        => diagnosticNode
            .AncestorsAndSelf()
            .OfType<InvocationExpressionSyntax>()
            .Skip(1)
            .FirstOrDefault();

    /// <summary>
    /// Builds a fixed invocation for TrueFalse condition fixes.
    /// </summary>
    internal static bool TryCreateTrueFalseConditionFix(
        SemanticModel semanticModel,
        InvocationExpressionSyntax outerInvocation,
        TrueFalseConditionMethodSelectionAnalyzerCommon.TrueFalseConditionMatch match,
        CancellationToken cancellationToken,
        out InvocationExpressionSyntax fixedInvocation)
    {
        var additionalArguments = new List<ArgumentSyntax>(2);
        if (match.HasIgnoreCase)
        {
            var ignoreCaseExpression = match.IgnoreCaseValue == true
                ? SyntaxFactory.LiteralExpression(SyntaxKind.TrueLiteralExpression)
                : (ExpressionSyntax)SyntaxFactory.LiteralExpression(SyntaxKind.FalseLiteralExpression);

            additionalArguments.Add(SyntaxFactory.Argument(ignoreCaseExpression));
        }

        if (match.StringComparisonName is not null)
        {
            if (semanticModel.Compilation.GetTypeByMetadataName("System.StringComparison") is not { } stringComparisonType)
            {
                fixedInvocation = null!;
                return false;
            }

            additionalArguments.Add(SyntaxFactory.Argument(SyntaxFactory.MemberAccessExpression(
                SyntaxKind.SimpleMemberAccessExpression,
                SyntaxFactory.ParseExpression(stringComparisonType.ToMinimalDisplayString(semanticModel, outerInvocation.SpanStart)),
                SyntaxFactory.IdentifierName(match.StringComparisonName))));
        }

        if (TryGetMessageArgument(outerInvocation, out var messageArgument))
        {
            additionalArguments.Add(CreateMessageArgument(messageArgument.Expression));
        }

        return TryCreateInvocation(
            semanticModel,
            outerInvocation,
            ReplaceMethodName(outerInvocation.Expression, match.AssertionMethodName),
            match.Arguments,
            additionalArguments,
            cancellationToken,
            out fixedInvocation,
            match.IsSupportedOverload);
    }

    /// <summary>
    /// Gets the arguments of <paramref name="invocation"/> that come after its operands: none, or a message.
    /// </summary>
    /// <param name="operandCount">The number of required arguments of the assertion.</param>
    /// <returns><see langword="false"/> when the invocation has other arguments, which the fixes do not support.</returns>
    internal static bool TryGetMessageArguments(IInvocationOperation invocation, InvocationExpressionSyntax syntax, int operandCount, out ArgumentSyntax[] messageArguments)
    {
        messageArguments = invocation.Arguments.FirstOrDefault(argument => argument.Parameter?.Name is "message")?.Syntax is ArgumentSyntax messageArgument
            ? [CreateMessageArgument(messageArgument.Expression)]
            : [];

        return syntax.ArgumentList.Arguments.Count == operandCount + messageArguments.Length;
    }

    internal static ArgumentSyntax CreateMessageArgument(ExpressionSyntax message)
        => SyntaxFactory.Argument(SyntaxFactory.NameColon(SyntaxFactory.IdentifierName("message")), refKindKeyword: default, message.WithoutTrivia());

    /// <summary>
    /// Replaces the assertion <paramref name="oldInvocation"/> with <paramref name="newInvocation"/>, formatted. The
    /// comments of the arguments of <paramref name="oldInvocation"/> are kept.
    /// </summary>
    internal static Document ReplaceInvocation(Document document, SyntaxNode root, InvocationExpressionSyntax oldInvocation, InvocationExpressionSyntax newInvocation)
        => document.WithSyntaxRoot(root.ReplaceNode(oldInvocation, KeepComments(oldInvocation, newInvocation).WithAdditionalAnnotations(Formatter.Annotation)));

    /// <summary>
    /// Adds the comments of the arguments of <paramref name="oldInvocation"/> that <paramref name="newInvocation"/> lost.
    /// </summary>
    /// <remarks>
    /// The arguments of the new assertion are expressions of the original one, so a comment goes next to the expression it
    /// was next to. A single-line comment, or a comment whose argument does not exist anymore, goes before the assertion.
    /// </remarks>
    private static InvocationExpressionSyntax KeepComments(InvocationExpressionSyntax oldInvocation, InvocationExpressionSyntax newInvocation)
    {
        var comments = GetComments(oldInvocation.ArgumentList).ToList();
        foreach (var comment in GetComments(newInvocation.ArgumentList))
        {
            var index = comments.FindIndex(oldComment => oldComment.ToFullString() == comment.ToFullString());
            if (index >= 0)
            {
                comments.RemoveAt(index);
            }
        }

        if (comments.Count == 0)
            return newInvocation;

        var oldArguments = oldInvocation.ArgumentList.Arguments;
        var newArguments = newInvocation.ArgumentList.Arguments;
        var sources = GetSourceSpans(oldInvocation.ArgumentList, newArguments);
        var leadingComments = new SyntaxTriviaList[newArguments.Count];
        var trailingComments = new SyntaxTriviaList[newArguments.Count];
        var commentsBeforeInvocation = SyntaxFactory.TriviaList();
        var endOfLine = GetEndOfLine(oldInvocation);
        var indentation = oldInvocation.GetLeadingTrivia() is [.., var lastTrivia] && lastTrivia.IsKind(SyntaxKind.WhitespaceTrivia) ? SyntaxFactory.TriviaList(lastTrivia) : default;
        var isStartOfStatement = oldInvocation.GetFirstToken() == oldInvocation.FirstAncestorOrSelf<StatementSyntax>()?.GetFirstToken();
        foreach (var comment in comments)
        {
            // The rest of the line of a single-line comment is part of the comment
            if (comment.IsKind(SyntaxKind.SingleLineCommentTrivia))
            {
                commentsBeforeInvocation = commentsBeforeInvocation.AddRange([comment, endOfLine, .. indentation]);
                continue;
            }

            var argument = oldArguments[GetArgumentIndex(comment)];


            // The expressions of the argument, in the order of the original code
            var candidates = Enumerable.Range(0, sources.Length)
                .Where(i => sources[i] is { } span && argument.Span.Contains(span))
                .OrderBy(i => sources[i]!.Value.Start)
                .ToArray();
            if (candidates.Where(i => sources[i]!.Value.End <= comment.SpanStart).ToArray() is [.., var precedingIndex])
            {
                trailingComments[precedingIndex] = trailingComments[precedingIndex].AddRange([SyntaxFactory.Space, comment]);
            }
            else if (candidates is [var firstIndex, ..])
            {
                leadingComments[firstIndex] = leadingComments[firstIndex].AddRange([comment, SyntaxFactory.Space]);
            }
            else
            {
                commentsBeforeInvocation = commentsBeforeInvocation.AddRange(isStartOfStatement ? [comment, endOfLine, .. indentation] : [comment, SyntaxFactory.Space]);
            }
        }

        // As in parsed code, the comments before an argument belong to the previous token. The formatter would add a line
        // break before them otherwise.
        newInvocation = newInvocation.WithArgumentList(SyntaxFactory.ArgumentList(
            SyntaxFactory.Token(leading: default, SyntaxKind.OpenParenToken, trailing: leadingComments.FirstOrDefault()),
            SyntaxFactory.SeparatedList(
                newArguments.Select((argument, i) => argument.WithTrailingTrivia(argument.GetTrailingTrivia().AddRange(trailingComments[i]))),
                leadingComments.Skip(1).Select(comments => SyntaxFactory.Token(leading: default, SyntaxKind.CommaToken, trailing: SyntaxFactory.TriviaList([SyntaxFactory.Space, .. comments])))),
            newInvocation.ArgumentList.CloseParenToken));

        return newInvocation.WithLeadingTrivia(newInvocation.GetLeadingTrivia().AddRange(commentsBeforeInvocation));

        static IEnumerable<SyntaxTrivia> GetComments(ArgumentListSyntax argumentList)
        {
            // What follows the assertion is not part of its arguments
            return argumentList.DescendantTrivia()
                .Where(trivia => trivia.IsKind(SyntaxKind.SingleLineCommentTrivia) || trivia.IsKind(SyntaxKind.MultiLineCommentTrivia))
                .Where(trivia => argumentList.Span.Contains(trivia.Span));
        }

        // A comment that ends the line of a comma is about the argument before the comma
        int GetArgumentIndex(SyntaxTrivia comment)
        {
            for (var i = 0; i < oldArguments.Count; i++)
            {
                if (i < oldArguments.Count - 1)
                {
                    var separator = oldArguments.GetSeparator(i);
                    if (comment.SpanStart < separator.Span.End)
                        return i;

                    if (comment.Token == separator && separator.TrailingTrivia.Any(SyntaxKind.EndOfLineTrivia))
                        return i;
                }
            }

            return oldArguments.Count - 1;
        }

        // Use the line endings of the document
        static SyntaxTrivia GetEndOfLine(SyntaxNode node)
        {
            var trivia = node.SyntaxTree.GetRoot().DescendantTrivia().FirstOrDefault(trivia => trivia.IsKind(SyntaxKind.EndOfLineTrivia));
            return trivia.IsKind(SyntaxKind.EndOfLineTrivia) ? trivia : SyntaxFactory.LineFeed;
        }
    }

    /// <summary>
    /// Finds the expression of the original arguments each new argument was created from, if any.
    /// </summary>
    private static TextSpan?[] GetSourceSpans(ArgumentListSyntax oldArguments, SeparatedSyntaxList<ArgumentSyntax> newArguments)
    {
        var expressions = oldArguments.DescendantNodes().OfType<ExpressionSyntax>().ToList();
        var result = new TextSpan?[newArguments.Count];
        for (var i = 0; i < result.Length; i++)
        {
            var newExpression = newArguments[i].Expression;
            while (newExpression is not null)
            {
                var index = expressions.FindIndex(expression => SyntaxFactory.AreEquivalent(expression, newExpression));
                if (index >= 0)
                {
                    result[i] = expressions[index].Span;
                    expressions.RemoveAt(index);
                    break;
                }

                // The fix can have added a cast
                newExpression = newExpression switch
                {
                    CastExpressionSyntax cast => cast.Expression,
                    ParenthesizedExpressionSyntax parenthesized => parenthesized.Expression,
                    _ => null,
                };
            }
        }

        return result;
    }

    /// <summary>
    /// Creates the invocation of <paramref name="expression"/> that replaces <paramref name="originalInvocation"/>. Its
    /// arguments are <paramref name="operands"/>, then <paramref name="additionalArguments"/>.
    /// </summary>
    /// <remarks>
    /// The operands come from another position of the original code, where an implicit conversion may have given them
    /// another type than their own: <c>1</c> is a <c>byte</c> in <c>bytes.Contains(1)</c>. Copied as is, an operand
    /// keeps its own type, which can change the inferred type arguments or the overload of the assertion, and so what
    /// it compares: <c>Assert.Contains(1, bytes)</c> compares an <c>int</c> with each <c>byte</c> using
    /// <see cref="object.Equals(object, object)"/>. Such an operand is cast to the type it had, unless the assertion
    /// receives the same value without the cast. When casts cannot restore the meaning of the original code, there is
    /// no invocation.
    /// </remarks>
    /// <param name="isSupportedOverload">Whether an overload of the assertion does the comparison of the original code. All of them do by default.</param>
    internal static bool TryCreateInvocation(
        SemanticModel semanticModel,
        InvocationExpressionSyntax originalInvocation,
        ExpressionSyntax expression,
        IReadOnlyList<IOperation> operands,
        IReadOnlyList<ArgumentSyntax> additionalArguments,
        CancellationToken cancellationToken,
        out InvocationExpressionSyntax invocation,
        Func<IMethodSymbol, bool>? isSupportedOverload = null)
    {
        var position = originalInvocation.SpanStart;
        var operandInfos = new OperandInfo[operands.Count];
        for (var i = 0; i < operands.Count; i++)
        {
            if (!TryGetOperandInfo(semanticModel, operands[i], position, cancellationToken, out operandInfos[i]))
            {
                invocation = null!;
                return false;
            }
        }

        // Each pass casts one more operand at least, so the loop ends once every operand that can be cast is
        var casts = new bool[operands.Count];
        var mismatches = new bool[operands.Count];
        while (!ReceivesSameValues(semanticModel, originalInvocation, expression, operandInfos, casts, additionalArguments, mismatches, isSupportedOverload))
        {
            var castAdded = false;
            for (var i = 0; i < operandInfos.Length; i++)
            {
                if (mismatches[i] && !casts[i] && operandInfos[i].CanCast)
                {
                    casts[i] = true;
                    castAdded = true;
                }
            }

            if (!castAdded)
            {
                invocation = null!;
                return false;
            }
        }

        // When the invocation does not compile without casts, every operand that can be cast is, so some casts may
        // not be needed: Assert.InRange(value, (long)low, 10) is enough for 'value >= low && value <= 10' with a uint
        // value and an int low
        for (var i = 0; i < operandInfos.Length; i++)
        {
            if (!casts[i])
                continue;

            casts[i] = false;
            if (!ReceivesSameValues(semanticModel, originalInvocation, expression, operandInfos, casts, additionalArguments, mismatches, isSupportedOverload))
            {
                casts[i] = true;
            }
        }

        invocation = CreateInvocation(semanticModel, originalInvocation, expression, operandInfos, casts, additionalArguments);
        return true;
    }

    /// <summary>
    /// Whether the invocation with the given casts binds, and its parameters receive the values the original code used.
    /// <paramref name="mismatches"/> tells which operands do not.
    /// </summary>
    private static bool ReceivesSameValues(
        SemanticModel semanticModel,
        InvocationExpressionSyntax originalInvocation,
        ExpressionSyntax expression,
        OperandInfo[] operandInfos,
        bool[] casts,
        IReadOnlyList<ArgumentSyntax> additionalArguments,
        bool[] mismatches,
        Func<IMethodSymbol, bool>? isSupportedOverload)
    {
        var invocation = CreateInvocation(semanticModel, originalInvocation, expression, operandInfos, casts, additionalArguments);
        var symbol = semanticModel.GetSpeculativeSymbolInfo(originalInvocation.SpanStart, invocation, SpeculativeBindingOption.BindAsExpression).Symbol;
        if (symbol is not IMethodSymbol method || method.Parameters.Length < operandInfos.Length || isSupportedOverload?.Invoke(method) is false)
        {
            for (var i = 0; i < mismatches.Length; i++)
            {
                mismatches[i] = true;
            }

            return false;
        }

        // The operands are the first arguments, and they are positional
        var parameterTypes = method.Parameters.Take(operandInfos.Length).Select(parameter => parameter.Type).ToArray();

        // Assert.NotEqual<TExpected, TActual>(1, 1u) compares an int with a uint, which are never equal
        var numbersHaveOneType = parameterTypes.Where(IsIntegralOrDecimal).Distinct<ITypeSymbol>(SymbolEqualityComparer.Default).Take(2).Count() <= 1;

        var result = true;
        for (var i = 0; i < operandInfos.Length; i++)
        {
            mismatches[i] = !ReceivesSameValue(semanticModel, operandInfos[i], casts[i], parameterTypes[i], numbersHaveOneType);
            result &= !mismatches[i];
        }

        return result;
    }

    private static InvocationExpressionSyntax CreateInvocation(
        SemanticModel semanticModel,
        InvocationExpressionSyntax originalInvocation,
        ExpressionSyntax expression,
        OperandInfo[] operandInfos,
        bool[] casts,
        IReadOnlyList<ArgumentSyntax> additionalArguments)
    {
        var arguments = new List<ArgumentSyntax>(operandInfos.Length + additionalArguments.Count);
        for (var i = 0; i < operandInfos.Length; i++)
        {
            var operand = operandInfos[i];
            var argumentExpression = operand.Expression.WithoutTrivia();
            if (casts[i])
            {
                argumentExpression = CreateCastExpression(semanticModel, originalInvocation.SpanStart, operand.ConvertedType, argumentExpression);
            }

            arguments.Add(SyntaxFactory.Argument(argumentExpression));
        }

        arguments.AddRange(additionalArguments);
        return originalInvocation
            .WithExpression(expression)
            .WithArgumentList(SyntaxFactory.ArgumentList(SyntaxFactory.SeparatedList(arguments)));
    }

    private static bool TryGetOperandInfo(SemanticModel semanticModel, IOperation operation, int position, CancellationToken cancellationToken, out OperandInfo operandInfo)
    {
        if (!TryGetExpressionSyntax(operation, out var expression))
        {
            operandInfo = default;
            return false;
        }

        // The type the operand had in the original code is the type of its outermost implicit conversion
        var operand = operation.UnwrapImplicitConversions();
        var convertedOperation = operand;
        while (convertedOperation.Parent is IConversionOperation { IsImplicit: true } conversionOperation && conversionOperation.Operand == convertedOperation)
        {
            // The assertions accept arrays, whose items they compare like the ones of a span
            if (AssertionsAnalyzerHelpers.IsArrayToSpanConversion(conversionOperation))
                break;

            convertedOperation = conversionOperation;
        }

        if (convertedOperation.Type is not { } convertedType)
        {
            operandInfo = default;
            return false;
        }

        // The implicit instance has no expression in the original code
        if (operand is IInstanceReferenceOperation { IsImplicit: true, Type: { } instanceType })
        {
            var instanceConversion = semanticModel.Compilation.ClassifyConversion(instanceType, convertedType);
            operandInfo = new OperandInfo(expression, instanceType, convertedType, instanceConversion, IsTargetTyped: false, CanCast: !instanceConversion.IsIdentity && CanBeNamed(semanticModel, convertedType, position, cancellationToken));
            return true;
        }

        // A target-typed operand, such as the tuple literal (1, 2) where a (byte, byte) is expected, already has the type
        // it is converted to. Elsewhere, it gets another type, so another value: (1, 2) is an (int, int) on its own.
        var isTargetTyped = operand.Type is not null && !SymbolEqualityComparer.Default.Equals(semanticModel.GetTypeInfo(expression, cancellationToken).Type, operand.Type);
        var conversion = semanticModel.ClassifyConversion(expression, convertedType);
        var canCast = (isTargetTyped || !conversion.IsIdentity) && CanBeNamed(semanticModel, convertedType, position, cancellationToken);
        operandInfo = new OperandInfo(expression, operand.Type, convertedType, conversion, isTargetTyped, canCast);
        return true;
    }

    /// <summary>
    /// Whether the assertion parameter receives the value the original code used.
    /// </summary>
    /// <param name="numbersHaveOneType">
    /// Whether the integral parameters of the assertion have the same type. Converting a number to another integral type
    /// keeps its value, but comparing numbers of different types does not compare their values.
    /// </param>
    private static bool ReceivesSameValue(SemanticModel semanticModel, OperandInfo operand, bool isCast, ITypeSymbol parameterType, bool numbersHaveOneType)
    {
        if (SymbolEqualityComparer.Default.Equals(parameterType, operand.ConvertedType))
            return true;

        if (isCast)
        {
            var conversionFromCast = semanticModel.Compilation.ClassifyConversion(operand.ConvertedType, parameterType);
            return KeepsValue(conversionFromCast, operand.ConvertedType, parameterType) ||
                   (numbersHaveOneType && KeepsNumericValue(conversionFromCast, operand.ConvertedType, parameterType));
        }

        // The original code classified the conversions of a target-typed operand from the type it was given there
        if (operand.IsTargetTyped)
            return false;

        // Without the cast, the operand is converted from its own type to the parameter type. Both conversions must
        // keep the value, or both must keep the numeric value: the assertion then compares the same values the
        // original code did, even when the types differ (comparing two bytes as bytes or as ints gives the same result)
        var conversionToParameter = operand is { Expression: ThisExpressionSyntax, Type: not null }
            ? semanticModel.Compilation.ClassifyConversion(operand.Type, parameterType)
            : semanticModel.ClassifyConversion(operand.Expression, parameterType);
        return (KeepsValue(operand.Conversion, operand.Type, operand.ConvertedType) && KeepsValue(conversionToParameter, operand.Type, parameterType)) ||
               (numbersHaveOneType &&
                KeepsNumericValue(operand.Conversion, operand.Type, operand.ConvertedType) &&
                KeepsNumericValue(conversionToParameter, operand.Type, parameterType));
    }

    /// <summary>
    /// Conversions that give the same value, and the same runtime type for a boxed value. Wrapping a value in a
    /// <see cref="Nullable{T}"/> of its own type keeps it too: boxing the nullable value gives the same box.
    /// </summary>
    private static bool KeepsValue(Conversion conversion, ITypeSymbol? source, ITypeSymbol destination)
        => conversion is { Exists: true, IsImplicit: true, IsUserDefined: false } &&
           (conversion.IsIdentity || conversion.IsReference || conversion.IsBoxing || conversion.IsNullLiteral ||
            (conversion.IsNullable &&
             source is not null &&
             destination is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T, TypeArguments: [var underlyingType] } &&
             SymbolEqualityComparer.Default.Equals(source, underlyingType)));

    /// <summary>
    /// Conversions between integral types (or <see cref="decimal"/>) that give the same number.
    /// </summary>
    private static bool KeepsNumericValue(Conversion conversion, ITypeSymbol? source, ITypeSymbol destination)
        => conversion is { Exists: true, IsImplicit: true, IsUserDefined: false } &&
           (conversion.IsIdentity || conversion.IsNumeric || conversion.IsConstantExpression || conversion.IsNullable) &&
           IsIntegralOrDecimal(source) &&
           IsIntegralOrDecimal(destination);

    private static bool IsIntegralOrDecimal(ITypeSymbol? type)
    {
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T, TypeArguments: [var underlyingType] })
        {
            type = underlyingType;
        }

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
            SpecialType.System_IntPtr or
            SpecialType.System_UIntPtr or
            SpecialType.System_Decimal;
    }

    /// <summary>
    /// Whether <paramref name="type"/> can be written in a cast at <paramref name="position"/>.
    /// </summary>
    private static bool CanBeNamed(SemanticModel semanticModel, ITypeSymbol type, int position, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return type switch
        {
            IArrayTypeSymbol arrayType => CanBeNamed(semanticModel, arrayType.ElementType, position, cancellationToken),
            ITypeParameterSymbol => true,
            IDynamicTypeSymbol => true,
            INamedTypeSymbol namedType =>
                namedType is { IsAnonymousType: false, TypeKind: not TypeKind.Error } &&
                semanticModel.IsAccessible(position, namedType) &&
                (namedType.ContainingType is null || CanBeNamed(semanticModel, namedType.ContainingType, position, cancellationToken)) &&
                namedType.TypeArguments.All(typeArgument => CanBeNamed(semanticModel, typeArgument, position, cancellationToken)),
            _ => false,
        };
    }

    private static CastExpressionSyntax CreateCastExpression(SemanticModel semanticModel, int position, ITypeSymbol type, ExpressionSyntax expression)
    {
        // The nullable annotations of the type are only valid where they are enabled
        var format = semanticModel.GetNullableContext(position).AnnotationsEnabled()
            ? SymbolDisplayFormat.MinimallyQualifiedFormat.AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier)
            : SymbolDisplayFormat.MinimallyQualifiedFormat.RemoveMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

        var typeSyntax = SyntaxFactory.ParseTypeName(type.ToMinimalDisplayString(semanticModel, position, format));

        // Without parentheses, (T)-1 is a subtraction and (T)a + b casts a only
        var operand = expression is IdentifierNameSyntax or LiteralExpressionSyntax or MemberAccessExpressionSyntax or InvocationExpressionSyntax or
            ElementAccessExpressionSyntax or ParenthesizedExpressionSyntax or ThisExpressionSyntax or BaseExpressionSyntax or ObjectCreationExpressionSyntax or
            TypeOfExpressionSyntax or DefaultExpressionSyntax or CheckedExpressionSyntax or PostfixUnaryExpressionSyntax or CastExpressionSyntax or TupleExpressionSyntax
            ? expression
            : SyntaxFactory.ParenthesizedExpression(expression);

        return SyntaxFactory.CastExpression(typeSyntax, operand);
    }

    /// <param name="Expression">The operand, as written in the original code.</param>
    /// <param name="Type">The type of the operand itself, if it has one.</param>
    /// <param name="ConvertedType">The type of the operand where it was in the original code, after its implicit conversions.</param>
    /// <param name="Conversion">The conversion from <paramref name="Expression"/> to <paramref name="ConvertedType"/>.</param>
    /// <param name="IsTargetTyped">Whether the operand got <paramref name="ConvertedType"/> from where it was, and has another type elsewhere.</param>
    /// <param name="CanCast">Whether a cast to <paramref name="ConvertedType"/> changes the operand and can be written.</param>
    private readonly record struct OperandInfo(ExpressionSyntax Expression, ITypeSymbol? Type, ITypeSymbol ConvertedType, Conversion Conversion, bool IsTargetTyped, bool CanCast);

    /// <summary>
    /// Finds the <c>Assert.True</c>/<c>Assert.False</c> invocation that encloses <paramref name="diagnosticNode"/>.
    /// The condition is not necessarily an invocation, so ancestors are matched semantically rather than by depth.
    /// </summary>
    internal static bool TryFindEnclosingAssertTrueFalseInvocation(
        SemanticModel semanticModel,
        SyntaxNode diagnosticNode,
        INamedTypeSymbol assertType,
        CancellationToken cancellationToken,
        out InvocationExpressionSyntax assertInvocation)
    {
        foreach (var candidate in diagnosticNode.AncestorsAndSelf().OfType<InvocationExpressionSyntax>())
        {
            if (TryGetInvocationOperation(semanticModel, candidate, cancellationToken, out var operation) &&
                operation.TargetMethod is { IsStatic: true, Name: "True" or "False" } targetMethod &&
                SymbolEqualityComparer.Default.Equals(targetMethod.ContainingType, assertType))
            {
                assertInvocation = candidate;
                return true;
            }
        }

        assertInvocation = null!;
        return false;
    }

    /// <summary>
    /// Builds the replacement for an <c>Assert.True</c>/<c>Assert.False</c> call rewritten into a dedicated assertion.
    /// </summary>
    internal static bool TryCreateConditionRewriteFix(
        SemanticModel semanticModel,
        InvocationExpressionSyntax assertInvocation,
        ConditionRewriteAnalyzerCommon.ConditionRewriteMatch match,
        CancellationToken cancellationToken,
        out InvocationExpressionSyntax fixedInvocation)
    {
        var additionalArguments = new List<ArgumentSyntax>(2);
        if (match.IgnoreCaseValue == true)
        {
            additionalArguments.Add(SyntaxFactory.Argument(
                SyntaxFactory.NameColon(SyntaxFactory.IdentifierName("ignoreCase")),
                refKindKeyword: default,
                SyntaxFactory.LiteralExpression(SyntaxKind.TrueLiteralExpression)));
        }

        if (TryGetMessageArgument(assertInvocation, out var messageArgument))
        {
            additionalArguments.Add(CreateMessageArgument(messageArgument.Expression));
        }

        var expression = match.TypeArgument is null
            ? ReplaceMethodName(assertInvocation.Expression, match.AssertionMethodName)
            : ReplaceMethodNameWithTypeArgument(
                assertInvocation.Expression,
                match.AssertionMethodName,
                SyntaxFactory.ParseTypeName(match.TypeArgument.ToMinimalDisplayString(semanticModel, assertInvocation.SpanStart)));

        return TryCreateInvocation(semanticModel, assertInvocation, expression, match.Arguments, additionalArguments, cancellationToken, out fixedInvocation);
    }

    /// <summary>
    /// Whether awaiting <paramref name="expression"/> is possible without changing a signature the caller relies on.
    /// </summary>
    internal static bool CanCreateAwaitFix(SemanticModel semanticModel, ExpressionSyntax expression, CancellationToken cancellationToken)
    {
        // Await belongs to the closest enclosing function, which is not necessarily the method
        var function = GetEnclosingFunction(expression);
        if (function is null || expression.Ancestors().TakeWhile(node => node != function).Any(node => node is LockStatementSyntax))
            return false;

        // Turning a lambda or a local function into an async one would change the delegate or the signature it is bound
        // to, so only an already-async one can be fixed
        return function switch
        {
            AnonymousFunctionExpressionSyntax anonymousFunction => anonymousFunction.AsyncKeyword.IsKind(SyntaxKind.AsyncKeyword),
            LocalFunctionStatementSyntax localFunction => localFunction.Modifiers.Any(SyntaxKind.AsyncKeyword),
            MethodDeclarationSyntax method => method.Modifiers.Any(SyntaxKind.AsyncKeyword) || CanBeAsyncTask(semanticModel, method, cancellationToken),
            _ => false,
        };
    }

    /// <summary>
    /// Whether <paramref name="expression"/> is in a <c>void</c> method that cannot be turned into an <c>async Task</c> method.
    /// </summary>
    internal static bool IsInVoidMethodWithFixedSignature(SemanticModel semanticModel, ExpressionSyntax expression, CancellationToken cancellationToken)
        => GetEnclosingFunction(expression) is MethodDeclarationSyntax { ReturnType: PredefinedTypeSyntax { Keyword.RawKind: (int)SyntaxKind.VoidKeyword } } method &&
           !method.Modifiers.Any(SyntaxKind.AsyncKeyword) &&
           !CanBeAsyncTask(semanticModel, method, cancellationToken);

    private static bool CanBeAsyncTask(SemanticModel semanticModel, MethodDeclarationSyntax method, CancellationToken cancellationToken)
    {
        // Only a void-returning method can be turned into an async method without changing the value it returns
        if (method.ReturnType is not PredefinedTypeSyntax { Keyword.RawKind: (int)SyntaxKind.VoidKeyword } ||
            semanticModel.Compilation.GetTypeByMetadataName("System.Threading.Tasks.Task") is null ||
            semanticModel.GetDeclaredSymbol(method, cancellationToken) is not { } symbol)
        {
            return false;
        }

        // Another declaration gives the signature of the method, or repeats it
        if (symbol.IsOverride || symbol.IsVirtual || method.Modifiers.Any(SyntaxKind.PartialKeyword) || ImplementsInterfaceMember(symbol))
            return false;

        // An async method cannot have such parameters
        return !symbol.Parameters.Any(parameter => parameter.RefKind is not RefKind.None || parameter.Type is { IsRefLikeType: true } or IPointerTypeSymbol or IFunctionPointerTypeSymbol);

        static bool ImplementsInterfaceMember(IMethodSymbol method)
        {
            if (!method.ExplicitInterfaceImplementations.IsEmpty)
                return true;

            foreach (var interfaceType in method.ContainingType.AllInterfaces)
            {
                foreach (var member in interfaceType.GetMembers(method.Name))
                {
                    if (SymbolEqualityComparer.Default.Equals(method.ContainingType.FindImplementationForInterfaceMember(member), method))
                        return true;
                }
            }

            return false;
        }
    }

    private static SyntaxNode? GetEnclosingFunction(ExpressionSyntax expression)
        => expression.Ancestors().FirstOrDefault(node => node is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax or MemberDeclarationSyntax);

    /// <summary>
    /// Awaits the expressions, turning the enclosing methods into <c>async Task</c> when needed.
    /// <see cref="CanCreateAwaitFix"/> must accept each expression.
    /// </summary>
    /// <param name="semanticModel">The semantic model of the document, before any change.</param>
    internal static SyntaxNode CreateAwaitFix(SyntaxNode root, SemanticModel semanticModel, IReadOnlyCollection<ExpressionSyntax> expressions)
    {
        var methods = expressions
            .Select(GetEnclosingFunction)
            .OfType<MethodDeclarationSyntax>()
            .Where(method => !method.Modifiers.Any(SyntaxKind.AsyncKeyword))
            .Distinct()
            .ToArray();

        // An expression can be in another one, so the changes are applied to the rewritten nodes
        return root.ReplaceNodes(expressions.Cast<SyntaxNode>().Concat(methods), (original, rewritten) => rewritten switch
        {
            MethodDeclarationSyntax method => CreateAsyncTaskMethod(method, original.SpanStart),
            ExpressionSyntax expression => SyntaxFactory.AwaitExpression(expression.WithoutLeadingTrivia()).WithLeadingTrivia(expression.GetLeadingTrivia()).WithAdditionalAnnotations(Formatter.Annotation),
            _ => rewritten,
        });

        MethodDeclarationSyntax CreateAsyncTaskMethod(MethodDeclarationSyntax method, int position)
        {
            var taskType = semanticModel.Compilation.GetTypeByMetadataName("System.Threading.Tasks.Task")!;
            var taskTypeSyntax = SyntaxFactory.ParseTypeName(taskType.ToMinimalDisplayString(semanticModel, position)).WithTriviaFrom(method.ReturnType);

            // Without modifiers, the return type is the first token of the method
            var asyncKeyword = SyntaxFactory.Token(SyntaxKind.AsyncKeyword).WithTrailingTrivia(SyntaxFactory.Space);
            if (method.Modifiers.Count == 0)
            {
                asyncKeyword = asyncKeyword.WithLeadingTrivia(method.ReturnType.GetLeadingTrivia());
                taskTypeSyntax = taskTypeSyntax.WithoutLeadingTrivia();
            }

            return method.WithReturnType(taskTypeSyntax).AddModifiers(asyncKeyword).WithAdditionalAnnotations(Formatter.Annotation);
        }
    }

    private static bool TryGetMessageArgument(InvocationExpressionSyntax invocation, out ArgumentSyntax messageArgument)
    {
        var positionalArgumentIndex = 0;
        foreach (var argument in invocation.ArgumentList.Arguments)
        {
            if (argument.NameColon is { Name.Identifier.ValueText: "message" })
            {
                messageArgument = argument;
                return true;
            }

            if (argument.NameColon is not null)
                continue;

            if (positionalArgumentIndex == 1)
            {
                messageArgument = argument;
                return true;
            }

            positionalArgumentIndex++;
        }

        messageArgument = null!;
        return false;
    }
}
