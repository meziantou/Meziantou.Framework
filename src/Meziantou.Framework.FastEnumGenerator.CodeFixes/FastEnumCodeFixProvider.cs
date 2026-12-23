using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Formatting;
using Microsoft.CodeAnalysis.Operations;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace Meziantou.Framework.FastEnumGenerator;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(FastEnumCodeFixProvider))]
public sealed class FastEnumCodeFixProvider : CodeFixProvider
{
    private const string UseFastEnumParseDiagnosticId = "MFEG0002";
    private const string UseFastEnumTryParseDiagnosticId = "MFEG0003";
    private const string UseFastEnumGetNamesDiagnosticId = "MFEG0004";
    private const string UseFastEnumGetValuesDiagnosticId = "MFEG0005";
    private const string UseFastEnumGetNameDiagnosticId = "MFEG0006";
    private const string UseFastEnumIsDefinedDiagnosticId = "MFEG0007";
    private const string UseFastEnumToStringFastDiagnosticId = "MFEG0008";

    private static readonly ImmutableArray<string> SupportedDiagnosticIds = [UseFastEnumParseDiagnosticId, UseFastEnumTryParseDiagnosticId, UseFastEnumGetNamesDiagnosticId, UseFastEnumGetValuesDiagnosticId, UseFastEnumGetNameDiagnosticId, UseFastEnumIsDefinedDiagnosticId, UseFastEnumToStringFastDiagnosticId];

    private static readonly SymbolDisplayFormat NamespaceNameFormat = new(typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces);

    public override ImmutableArray<string> FixableDiagnosticIds => SupportedDiagnosticIds;

    public override FixAllProvider GetFixAllProvider()
    {
        return WellKnownFixAllProviders.BatchFixer;
    }

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        if (root is null)
            return;

        var semanticModel = await context.Document.GetSemanticModelAsync(context.CancellationToken).ConfigureAwait(false);
        if (semanticModel is null)
            return;

        foreach (var diagnostic in context.Diagnostics)
        {
            var invocationSyntax = root.FindNode(diagnostic.Location.SourceSpan, getInnermostNodeForTie: true).FirstAncestorOrSelf<InvocationExpressionSyntax>();
            if (invocationSyntax is null || semanticModel.GetOperation(invocationSyntax, context.CancellationToken) is not IInvocationOperation invocationOperation)
                continue;

            if (!TryCreateReplacementInvocation(invocationOperation, invocationSyntax, out _, out _))
                continue;

            var title = diagnostic.Id switch
            {
                UseFastEnumParseDiagnosticId => "Use FastEnum Parse",
                UseFastEnumTryParseDiagnosticId => "Use FastEnum TryParse",
                UseFastEnumGetNamesDiagnosticId => "Use FastEnum GetNames",
                UseFastEnumGetValuesDiagnosticId => "Use FastEnum GetValues",
                UseFastEnumGetNameDiagnosticId => "Use FastEnum GetName",
                UseFastEnumIsDefinedDiagnosticId => "Use FastEnum IsDefinedFast",
                UseFastEnumToStringFastDiagnosticId => "Use FastEnum ToStringFast",
                _ => "Use FastEnum API",
            };

            context.RegisterCodeFix(
                CodeAction.Create(
                    title,
                    cancellationToken => ApplyFixAsync(context.Document, invocationSyntax, cancellationToken),
                    equivalenceKey: diagnostic.Id),
                diagnostic);
        }
    }

    private static async Task<Document> ApplyFixAsync(Document document, InvocationExpressionSyntax invocationSyntax, CancellationToken cancellationToken)
    {
        var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null)
            return document;

        var semanticModel = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (semanticModel is null || semanticModel.GetOperation(invocationSyntax, cancellationToken) is not IInvocationOperation invocationOperation)
            return document;

        if (!TryCreateReplacementInvocation(invocationOperation, invocationSyntax, out var replacement, out var generatedNamespaces))
            return document;

        replacement = AddMissingComments(replacement.WithTriviaFrom(invocationSyntax), invocationSyntax, GetEndOfLine(root)).WithAdditionalAnnotations(Formatter.Annotation);
        var newRoot = root.ReplaceNode(invocationSyntax, replacement);

        // The generated members live in the enum's namespace, or in ExtensionMethodNamespace when set.
        // Without the import the rewritten call does not resolve.
        if (IsAnyNamespaceInScope(semanticModel, invocationSyntax.SpanStart, generatedNamespaces, cancellationToken))
            return document.WithSyntaxRoot(newRoot);

        return document.WithSyntaxRoot(AddUsingDirective(newRoot, generatedNamespaces));
    }

    /// <summary>Gets the comments inside the node, without the ones before and after it, which belong to the code around it.</summary>
    private static List<SyntaxTrivia> GetInnerComments(SyntaxNode node)
    {
        return [.. GetInnerTrivia(node).Where(IsComment)];
    }

    private static IEnumerable<SyntaxTrivia> GetInnerTrivia(SyntaxNode node)
    {
        var firstToken = node.GetFirstToken();
        var lastToken = node.GetLastToken();
        foreach (var token in node.DescendantTokens())
        {
            if (token != firstToken)
            {
                foreach (var trivia in token.LeadingTrivia)
                {
                    yield return trivia;
                }
            }

            if (token != lastToken)
            {
                foreach (var trivia in token.TrailingTrivia)
                {
                    yield return trivia;
                }
            }
        }
    }

    private static bool IsComment(SyntaxTrivia trivia)
    {
        return trivia.IsKind(SyntaxKind.SingleLineCommentTrivia) || trivia.IsKind(SyntaxKind.MultiLineCommentTrivia);
    }

    /// <summary>The replacement does not have all the tokens of the original call. Keep their comments, before the new call.</summary>
    private static InvocationExpressionSyntax AddMissingComments(InvocationExpressionSyntax replacement, InvocationExpressionSyntax original, SyntaxTrivia endOfLine)
    {
        var keptComments = GetInnerComments(replacement).ConvertAll(static comment => comment.ToString());
        var leadingTrivia = replacement.GetLeadingTrivia();
        foreach (var comment in GetInnerComments(original))
        {
            if (keptComments.Remove(comment.ToString()))
                continue;

            leadingTrivia = leadingTrivia.Add(comment).Add(comment.IsKind(SyntaxKind.SingleLineCommentTrivia) ? endOfLine : Space);
        }

        return replacement.WithLeadingTrivia(leadingTrivia);
    }

    private static SyntaxTrivia GetEndOfLine(SyntaxNode root)
    {
        var endOfLine = root.DescendantTrivia().FirstOrDefault(static trivia => trivia.IsKind(SyntaxKind.EndOfLineTrivia));
        return endOfLine.IsKind(SyntaxKind.EndOfLineTrivia) ? EndOfLine(endOfLine.ToString()) : ElasticCarriageReturnLineFeed;
    }

    private static SyntaxNode AddUsingDirective(SyntaxNode root, List<string?> namespaceNames)
    {
        if (root is not CompilationUnitSyntax compilationUnit || namespaceNames is not [{ } namespaceName, ..])
            return root;

        if (compilationUnit.Usings.Count > 0 || compilationUnit.Externs.Count > 0)
            return compilationUnit.AddUsings(UsingDirective(ParseName(namespaceName)).WithAdditionalAnnotations(Formatter.Annotation));

        // The directive becomes the first token of the file. The header of the file is attached to the current one.
        var endOfLine = GetEndOfLine(root);
        var firstToken = compilationUnit.GetFirstToken(includeZeroWidth: true);
        var leadingTrivia = firstToken.LeadingTrivia;
        var headerLength = GetHeaderLength(leadingTrivia);
        List<SyntaxTrivia> header = [.. leadingTrivia.Take(headerLength)];
        List<SyntaxTrivia> remaining = [.. leadingTrivia.Skip(headerLength)];
        if (header.Count > 0 && !header[^1].IsKind(SyntaxKind.EndOfLineTrivia) && !header[^1].HasStructure)
        {
            header.Add(endOfLine);
        }

        if (header.Count == 1 || (header.Count > 1 && !(header[^1].IsKind(SyntaxKind.EndOfLineTrivia) && header[^2].IsKind(SyntaxKind.EndOfLineTrivia))))
        {
            header.Add(endOfLine);
        }

        if (remaining.Count == 0 || !remaining[0].IsKind(SyntaxKind.EndOfLineTrivia))
        {
            remaining.Insert(0, endOfLine);
        }

        var usingDirective = UsingDirective(ParseName(namespaceName)).NormalizeWhitespace().WithLeadingTrivia(header).WithTrailingTrivia(endOfLine);
        return compilationUnit
            .ReplaceToken(firstToken, firstToken.WithLeadingTrivia(remaining))
            .WithUsings([usingDirective]);
    }

    /// <summary>
    /// Gets the number of trivia that must stay before the first using directive: the comments at the top of the file, up
    /// to a blank line, and the directives that are only valid before the first token.
    /// </summary>
    private static int GetHeaderLength(SyntaxTriviaList trivia)
    {
        var length = 0;
        var hasComment = false;
        var endOfLineCount = 0;
        for (var i = 0; i < trivia.Count && endOfLineCount < 2; i++)
        {
            if (IsComment(trivia[i]))
            {
                hasComment = true;
                endOfLineCount = 0;
                length = i + 1;
            }
            else if (trivia[i].IsKind(SyntaxKind.EndOfLineTrivia))
            {
                if (hasComment)
                {
                    endOfLineCount++;
                    length = i + 1;
                }
            }
            else if (!trivia[i].IsKind(SyntaxKind.WhitespaceTrivia) && !IsFirstTokenDirective(trivia[i]))
            {
                break;
            }
        }

        for (var i = length; i < trivia.Count; i++)
        {
            if (IsFirstTokenDirective(trivia[i]))
            {
                length = i + 1;
            }
        }

        // Do not add the using directive in the middle of an #if
        var depth = 0;
        for (var i = 0; i < trivia.Count && (i < length || depth > 0); i++)
        {
            if (trivia[i].IsKind(SyntaxKind.IfDirectiveTrivia))
            {
                depth++;
            }
            else if (trivia[i].IsKind(SyntaxKind.EndIfDirectiveTrivia))
            {
                depth--;
                length = Math.Max(length, i + 1);
            }
        }

        return length;
    }

    private static bool IsFirstTokenDirective(SyntaxTrivia trivia)
    {
        return trivia.Kind() is SyntaxKind.DefineDirectiveTrivia or SyntaxKind.UndefDirectiveTrivia or SyntaxKind.ShebangDirectiveTrivia or SyntaxKind.IgnoredDirectiveTrivia;
    }

    /// <summary>
    /// Determines whether the code at the position already sees one of the namespaces. The enum can be registered in
    /// several namespaces: one is enough, and importing another one would make the calls ambiguous.
    /// </summary>
    private static bool IsAnyNamespaceInScope(SemanticModel semanticModel, int position, List<string?> namespaceNames, CancellationToken cancellationToken)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var namespaceName in namespaceNames)
        {
            // The global namespace
            if (namespaceName is null)
                return true;

            // The keywords are escaped
            names.Add(string.Concat(namespaceName.Where(static c => c is not '@')));
        }

        for (var current = semanticModel.GetEnclosingSymbol(position, cancellationToken)?.ContainingNamespace; current is { IsGlobalNamespace: false }; current = current.ContainingNamespace)
        {
            if (names.Contains(current.ToDisplayString(NamespaceNameFormat)))
                return true;
        }

        // The scopes include the global using directives of the other files
        return semanticModel.GetImportScopes(position, cancellationToken)
            .SelectMany(static scope => scope.Imports)
            .Any(import => import.NamespaceOrType is INamespaceSymbol importedNamespace && names.Contains(importedNamespace.ToDisplayString(NamespaceNameFormat)));
    }

    private static bool TryCreateReplacementInvocation(IInvocationOperation invocationOperation, InvocationExpressionSyntax invocationSyntax, out InvocationExpressionSyntax replacement, out List<string?> generatedNamespaces)
    {
        generatedNamespaces = [];
        if (invocationOperation.SemanticModel is null)
            return TryReturnNoReplacement(out replacement);

        // The replacement may not have the token the directive is attached to
        if (GetInnerTrivia(invocationSyntax).Any(static trivia => trivia.IsDirective))
            return TryReturnNoReplacement(out replacement);

        var compilation = invocationOperation.SemanticModel.Compilation;
        var fastEnumAttribute = compilation.GetTypeByMetadataName(FastEnumAnalyzerCommon.FastEnumAttributeMetadataName);
        if (fastEnumAttribute is null)
            return TryReturnNoReplacement(out replacement);

        var enumType = compilation.GetSpecialType(SpecialType.System_Enum);
        var fastEnumTypes = FastEnumAnalyzerCommon.GetFastEnumTypes(compilation, fastEnumAttribute);
        var features = FastEnumAnalyzerCommon.GetFeatures(compilation);
        if (!FastEnumAnalyzerCommon.TryGetFastEnumInvocationMatch(invocationOperation, enumType, fastEnumTypes, features, out var match))
            return TryReturnNoReplacement(out replacement);

        var created = match.MethodKind switch
        {
            FastEnumMethodKind.Parse => TryCreateParseReplacement(invocationOperation, invocationSyntax, match.EnumType, out replacement),
            FastEnumMethodKind.TryParse => TryCreateTryParseReplacement(invocationOperation, invocationSyntax, match.EnumType, out replacement),
            FastEnumMethodKind.GetNames => TryCreateGetNamesReplacement(invocationOperation, invocationSyntax, match.EnumType, compilation, out replacement),
            FastEnumMethodKind.GetValues => TryCreateGetValuesReplacement(invocationOperation, invocationSyntax, match.EnumType, compilation, out replacement),
            FastEnumMethodKind.GetName => TryCreateGetNameReplacement(invocationOperation, invocationSyntax, match.EnumType, out replacement),
            FastEnumMethodKind.IsDefined => TryCreateIsDefinedReplacement(invocationOperation, invocationSyntax, match.EnumType, out replacement),
            FastEnumMethodKind.ToString => TryCreateToStringReplacement(invocationSyntax, out replacement),
            _ => TryReturnNoReplacement(out replacement),
        };

        if (created)
        {
            generatedNamespaces = FastEnumAnalyzerCommon.GetGeneratedNamespaces(compilation, fastEnumAttribute, match.EnumType);
        }

        return created;
    }

    private static bool TryCreateParseReplacement(IInvocationOperation invocationOperation, InvocationExpressionSyntax invocationSyntax, INamedTypeSymbol enumType, out InvocationExpressionSyntax replacement)
    {
        if (!TryGetArgumentsWithoutTypeOf(invocationOperation, invocationSyntax, out var arguments, out _))
            return TryReturnNoReplacement(out replacement);

        if (arguments.Count == 1)
        {
            arguments = arguments.Add(CreateNamedBooleanArgument("ignoreCase", value: false));
        }
        else if (arguments.Count != 2)
        {
            return TryReturnNoReplacement(out replacement);
        }

        replacement = CreateStaticInvocation(enumType, nameof(Enum.Parse), arguments);
        return true;
    }

    private static bool TryCreateTryParseReplacement(IInvocationOperation invocationOperation, InvocationExpressionSyntax invocationSyntax, INamedTypeSymbol enumType, out InvocationExpressionSyntax replacement)
    {
        if (!TryGetArgumentsWithoutTypeOf(invocationOperation, invocationSyntax, out var arguments, out var operationArguments))
            return TryReturnNoReplacement(out replacement);

        if (operationArguments.Length is < 2 or > 3)
            return TryReturnNoReplacement(out replacement);

        if (operationArguments[^1].Parameter?.RefKind != RefKind.Out)
            return TryReturnNoReplacement(out replacement);

        if (!CanUseOutArgument(operationArguments[^1].Value, enumType))
            return TryReturnNoReplacement(out replacement);

        if (arguments.Count == 2)
        {
            arguments = arguments.Insert(1, CreateNamedBooleanArgument("ignoreCase", value: false));
        }
        else if (arguments.Count != 3)
        {
            return TryReturnNoReplacement(out replacement);
        }

        // C# looks for the inherited members before the extension members, so TEnum.TryParse(value, ignoreCase, out result)
        // is Enum.TryParse<TEnum> when the compiler can infer TEnum from the type of the out argument.
        var outArgument = arguments[^1];
        if (outArgument.Expression is DeclarationExpressionSyntax declaration)
        {
            var type = IdentifierName(Identifier(TriviaList(), SyntaxKind.VarKeyword, "var", "var", TriviaList())).WithTriviaFrom(declaration.Type);
            arguments = arguments.Replace(outArgument, outArgument.WithExpression(declaration.WithType(type)));
        }
        else if (operationArguments[^1].Value is not IDiscardOperation)
        {
            // The existing variable has a type. System.Enum has no overload with this parameter.
            arguments = arguments.Insert(arguments.Count - 1, CreateNamedBooleanArgument("useMetadata", value: false));
        }

        replacement = CreateStaticInvocation(enumType, nameof(Enum.TryParse), arguments);
        return true;
    }

    private static bool TryCreateGetNamesReplacement(IInvocationOperation invocationOperation, InvocationExpressionSyntax invocationSyntax, INamedTypeSymbol enumType, Compilation compilation, out InvocationExpressionSyntax replacement)
    {
        if (!TryGetArgumentsWithoutTypeOf(invocationOperation, invocationSyntax, out var arguments, out var operationArguments) || arguments.Count != 0 || operationArguments.Length != 0)
            return TryReturnNoReplacement(out replacement);

        // The generated member returns ReadOnlySpan<string> rather than string[].
        if (!CanUseSpanResult(invocationOperation, invocationSyntax, compilation.GetSpecialType(SpecialType.System_String), compilation))
            return TryReturnNoReplacement(out replacement);

        arguments = arguments.Add(CreateNamedBooleanArgument("useMetadata", value: false));
        replacement = CreateStaticInvocation(enumType, nameof(Enum.GetNames), arguments);
        return true;
    }

    private static bool TryCreateGetValuesReplacement(IInvocationOperation invocationOperation, InvocationExpressionSyntax invocationSyntax, INamedTypeSymbol enumType, Compilation compilation, out InvocationExpressionSyntax replacement)
    {
        if (!TryGetArgumentsWithoutTypeOf(invocationOperation, invocationSyntax, out var arguments, out var operationArguments) || arguments.Count != 0 || operationArguments.Length != 0)
            return TryReturnNoReplacement(out replacement);

        // The generated member returns ReadOnlySpan<TEnum> rather than TEnum[] or Array.
        if (!CanUseSpanResult(invocationOperation, invocationSyntax, enumType, compilation))
            return TryReturnNoReplacement(out replacement);

        replacement = CreateStaticInvocation(enumType, nameof(Enum.GetValues), arguments);
        return true;
    }

    /// <summary>
    /// Determines whether replacing the invocation with one returning <c>ReadOnlySpan&lt;T&gt;</c> still
    /// compiles. A span cannot be assigned to an array, enumerated with LINQ, captured in a lambda, or
    /// preserved across an <c>await</c> or a <c>yield</c>, so anything not provably compatible is left alone.
    /// </summary>
    /// <remarks>
    /// The compiler reports some of these errors when it emits the assembly, so a speculative semantic model
    /// would not find them.
    /// </remarks>
    private static bool CanUseSpanResult(IInvocationOperation invocationOperation, InvocationExpressionSyntax invocationSyntax, ITypeSymbol elementType, Compilation compilation)
    {
        var spanTypeDefinition = compilation.GetTypeByMetadataName("System.ReadOnlySpan`1");
        if (spanTypeDefinition is null)
            return false;

        var spanType = spanTypeDefinition.Construct(elementType);
        switch (invocationOperation.Parent)
        {
            // `_ = ...` accepts any type.
            case null or IExpressionStatementOperation or ISimpleAssignmentOperation { Target: IDiscardOperation }:
            case IPropertyReferenceOperation propertyReference when IsArrayLength(propertyReference):
                return true;
        }

        var function = GetEnclosingFunction(invocationSyntax);
        if (ContainsAwaitOrYield(function))
            return false;

        if (IsReadOnlyArrayUse(invocationOperation))
            return true;

        var parent = invocationOperation.Parent;

        // The compiler inserts a conversion around the original array-returning call.
        if (parent is IConversionOperation { IsImplicit: true } conversion)
        {
            if (conversion.Type is null || !IsImplicitlyConvertible(spanType, conversion.Type, compilation))
                return false;

            parent = conversion.Parent;
        }

        return parent switch
        {
            ISimpleAssignmentOperation { Target.Type: { } targetType } => IsImplicitlyConvertible(spanType, targetType, compilation),

            IVariableInitializerOperation { Parent: IVariableDeclaratorOperation declarator } =>
                IsVarDeclaration(declarator) ? CanUseSpanLocal(declarator, function) : IsImplicitlyConvertible(spanType, declarator.Symbol.Type, compilation),

            IArgumentOperation { Parameter.Type: { } parameterType } => IsImplicitlyConvertible(spanType, parameterType, compilation),

            _ => false,
        };
    }

    /// <summary>The variable becomes a span, so all its uses must be valid for a span.</summary>
    private static bool CanUseSpanLocal(IVariableDeclaratorOperation declarator, SyntaxNode function)
    {
        var semanticModel = declarator.SemanticModel;
        if (semanticModel is null)
            return false;

        var local = declarator.Symbol;
        var containingFunction = GetContainingFunction(declarator);
        foreach (var identifier in function.DescendantNodes().OfType<IdentifierNameSyntax>())
        {
            if (!string.Equals(identifier.Identifier.ValueText, local.Name, StringComparison.Ordinal) || !SymbolEqualityComparer.Default.Equals(semanticModel.GetSymbolInfo(identifier).Symbol, local))
                continue;

            if (semanticModel.GetOperation(identifier) is not ILocalReferenceOperation reference || !IsReadOnlyArrayUse(reference))
                return false;

            // A lambda, a local function or the clause of a query expression cannot capture a span
            if (GetContainingFunction(reference)?.Syntax != containingFunction?.Syntax)
                return false;
        }

        return true;
    }

    private static IOperation? GetContainingFunction(IOperation operation)
    {
        for (var current = operation.Parent; current is not null; current = current.Parent)
        {
            if (current is IAnonymousFunctionOperation or ILocalFunctionOperation)
                return current;
        }

        return null;
    }

    /// <summary>The value is only used by <c>Length</c>, by an indexer that is read or by a <c>foreach</c>, which are the same for an array and a <c>ReadOnlySpan&lt;T&gt;</c>.</summary>
    private static bool IsReadOnlyArrayUse(IOperation operation)
    {
        return operation.Parent switch
        {
            IPropertyReferenceOperation propertyReference => IsArrayLength(propertyReference),
            IArrayElementReferenceOperation elementReference => IsArrayElementRead(elementReference),

            // foreach binds against the span's own pattern-based enumerator, so the conversion the compiler
            // inserted for the original array is irrelevant here.
            IForEachLoopOperation or IConversionOperation { Parent: IForEachLoopOperation } => true,
            _ => false,
        };
    }

    private static bool IsArrayLength(IPropertyReferenceOperation propertyReference)
    {
        return propertyReference.Property is { Name: nameof(Array.Length), ContainingType.SpecialType: SpecialType.System_Array };
    }

    private static bool IsArrayElementRead(IArrayElementReferenceOperation elementReference)
    {
        // An array also accepts the other integral types, and a range creates another array
        if (elementReference.Indices is not [{ Type: { } indexType }] || !(indexType.SpecialType is SpecialType.System_Int32 || indexType is { Name: "Index", ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } }))
            return false;

        // Look for the target of an assignment through the tuples: (values[0], other) = ...
        var node = elementReference.Syntax;
        while (node.Parent is ParenthesizedExpressionSyntax or TupleExpressionSyntax or ArgumentSyntax { Parent: TupleExpressionSyntax } or PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.SuppressNullableWarningExpression })
        {
            node = node.Parent;
        }

        return node.Parent switch
        {
            AssignmentExpressionSyntax assignment => assignment.Left != node,
            PrefixUnaryExpressionSyntax unary => unary.Kind() is not (SyntaxKind.PreIncrementExpression or SyntaxKind.PreDecrementExpression or SyntaxKind.AddressOfExpression),
            PostfixUnaryExpressionSyntax unary => unary.Kind() is not (SyntaxKind.PostIncrementExpression or SyntaxKind.PostDecrementExpression),
            ArgumentSyntax argument => argument.RefKindKeyword.IsKind(SyntaxKind.None),
            RefExpressionSyntax => false,
            ForEachVariableStatementSyntax forEach => forEach.Variable != node,
            MemberAccessExpressionSyntax memberAccess => !HasWritableReceiver(elementReference.SemanticModel?.GetSymbolInfo(memberAccess).Symbol),
            _ => true,
        };
    }

    /// <summary>Determines whether the symbol is an extension member that takes its receiver by writable reference: <c>this ref T</c> or <c>extension(ref T)</c>.</summary>
    private static bool HasWritableReceiver(ISymbol? symbol)
    {
        var receiver = symbol is IMethodSymbol { ReducedFrom: { } extensionMethod } ? extensionMethod.Parameters[0] : symbol?.ContainingType?.ExtensionParameter;
        return receiver is { RefKind: RefKind.Ref };
    }

    private static SyntaxNode GetEnclosingFunction(SyntaxNode node)
    {
        // The top-level statements are the members of the compilation unit
        return node.Ancestors().First(static ancestor => ancestor is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax or AccessorDeclarationSyntax or CompilationUnitSyntax or (MemberDeclarationSyntax and not GlobalStatementSyntax));
    }

    private static bool ContainsAwaitOrYield(SyntaxNode function)
    {
        return function
            .DescendantTokens(node => node == function || node is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax or BaseTypeDeclarationSyntax or BaseNamespaceDeclarationSyntax))
            .Any(static token => token.IsKind(SyntaxKind.AwaitKeyword) || token.IsKind(SyntaxKind.YieldKeyword));
    }

    private static bool IsVarDeclaration(IVariableDeclaratorOperation declarator)
    {
        return declarator.Syntax.Parent is VariableDeclarationSyntax { Type.IsVar: true };
    }

    private static bool IsImplicitlyConvertible(ITypeSymbol source, ITypeSymbol destination, Compilation compilation)
    {
        if (destination.TypeKind == TypeKind.Error)
            return false;

        var conversion = compilation.ClassifyCommonConversion(source, destination);
        return conversion is { Exists: true, IsImplicit: true };
    }

    private static bool TryCreateGetNameReplacement(IInvocationOperation invocationOperation, InvocationExpressionSyntax invocationSyntax, INamedTypeSymbol enumType, out InvocationExpressionSyntax replacement)
    {
        if (!TryGetArgumentsWithoutTypeOf(invocationOperation, invocationSyntax, out var arguments, out var operationArguments) || arguments.Count != 1 || operationArguments.Length != 1)
            return TryReturnNoReplacement(out replacement);

        if (!TryGetValueExpression(arguments[0].Expression, operationArguments[0].Value, enumType, out var valueExpression))
            return TryReturnNoReplacement(out replacement);

        replacement = InvocationExpression(
            MemberAccessExpression(
                SyntaxKind.SimpleMemberAccessExpression,
                ParenthesizeIfNeeded(valueExpression),
                IdentifierName("GetName")));
        return true;
    }

    private static bool TryCreateIsDefinedReplacement(IInvocationOperation invocationOperation, InvocationExpressionSyntax invocationSyntax, INamedTypeSymbol enumType, out InvocationExpressionSyntax replacement)
    {
        if (!TryGetArgumentsWithoutTypeOf(invocationOperation, invocationSyntax, out var arguments, out var operationArguments) || arguments.Count != 1 || operationArguments.Length != 1)
            return TryReturnNoReplacement(out replacement);

        // Enum.IsDefined(Type, object) also accepts a member name or a boxed underlying value; neither can
        // be cast to the enum type, so only rewrite when the argument already is the enum.
        if (!TryGetValueExpression(arguments[0].Expression, operationArguments[0].Value, enumType, out var valueExpression))
            return TryReturnNoReplacement(out replacement);

        replacement = CreateStaticInvocation(enumType, "IsDefinedFast", [Argument(valueExpression)]);
        return true;
    }

    private static bool TryCreateToStringReplacement(InvocationExpressionSyntax invocationSyntax, out InvocationExpressionSyntax replacement)
    {
        if (invocationSyntax is not { ArgumentList.Arguments.Count: 0, Expression: MemberAccessExpressionSyntax memberAccessExpression })
            return TryReturnNoReplacement(out replacement);

        replacement = invocationSyntax.WithExpression(memberAccessExpression.WithName(IdentifierName("ToStringFast").WithTriviaFrom(memberAccessExpression.Name)));
        return true;
    }

    private static bool TryGetArgumentsWithoutTypeOf(IInvocationOperation invocationOperation, InvocationExpressionSyntax invocationSyntax, out SeparatedSyntaxList<ArgumentSyntax> syntaxArguments, out ImmutableArray<IArgumentOperation> operationArguments)
    {
        syntaxArguments = invocationSyntax.ArgumentList.Arguments;
        operationArguments = invocationOperation.Arguments;
        if (FastEnumAnalyzerCommon.HasTypeOfFirstArgument(invocationOperation))
        {
            if (syntaxArguments.Count == 0 || operationArguments.Length == 0)
                return false;

            syntaxArguments = syntaxArguments.RemoveAt(0);
            operationArguments = [.. operationArguments.Skip(1)];
        }

        return true;
    }

    private static bool CanUseOutArgument(IOperation argumentValue, INamedTypeSymbol enumType)
    {
        if (argumentValue is IDiscardOperation)
            return true;

        if (argumentValue is IDeclarationExpressionOperation declarationExpressionOperation)
        {
            if (declarationExpressionOperation.Type is null)
                return true;

            return SymbolEqualityComparer.Default.Equals(declarationExpressionOperation.Type, enumType);
        }

        return SymbolEqualityComparer.Default.Equals(argumentValue.Type, enumType);
    }

    private static InvocationExpressionSyntax CreateStaticInvocation(INamedTypeSymbol enumType, string methodName, SeparatedSyntaxList<ArgumentSyntax> arguments)
    {
        var enumTypeSyntax = ParseName(enumType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat));
        return InvocationExpression(
            MemberAccessExpression(
                SyntaxKind.SimpleMemberAccessExpression,
                enumTypeSyntax,
                IdentifierName(methodName)),
            ArgumentList(arguments));
    }

    private static ArgumentSyntax CreateNamedBooleanArgument(string name, bool value)
    {
        return Argument(LiteralExpression(value ? SyntaxKind.TrueLiteralExpression : SyntaxKind.FalseLiteralExpression))
            .WithNameColon(NameColon(IdentifierName(name)));
    }

    private static bool TryGetValueExpression(ExpressionSyntax expression, IOperation valueOperation, INamedTypeSymbol enumType, out ExpressionSyntax valueExpression)
    {
        // Look through the boxing conversion the compiler inserts for the `object` parameter.
        var operation = valueOperation;
        while (operation is IConversionOperation { IsImplicit: true } conversion)
        {
            operation = conversion.Operand;
        }

        if (!SymbolEqualityComparer.Default.Equals(operation.Type, enumType))
        {
            valueExpression = null!;
            return false;
        }

        valueExpression = expression;
        return true;
    }

    /// <summary>
    /// <c>Enum.GetName(a | b)</c> must not become <c>a | b.GetName()</c>, which binds as <c>a | (b.GetName())</c>.
    /// </summary>
    private static ExpressionSyntax ParenthesizeIfNeeded(ExpressionSyntax expression)
    {
        return expression switch
        {
            IdentifierNameSyntax or QualifiedNameSyntax or MemberAccessExpressionSyntax or InvocationExpressionSyntax
                or ParenthesizedExpressionSyntax or ElementAccessExpressionSyntax or LiteralExpressionSyntax
                or ThisExpressionSyntax or BaseExpressionSyntax => expression,
            _ => ParenthesizedExpression(expression),
        };
    }

    private static bool TryReturnNoReplacement(out InvocationExpressionSyntax replacement)
    {
        replacement = null!;
        return false;
    }
}
