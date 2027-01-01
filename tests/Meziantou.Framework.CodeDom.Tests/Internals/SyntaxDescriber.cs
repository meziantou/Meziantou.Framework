using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Meziantou.Framework.CodeDom.Tests;

/// <summary>
/// Describes a CodeDom tree and a Roslyn tree in the same form, without the parentheses, so the descriptions are equal when the
/// generated code is read as the tree it was generated from. The fuzz project compiles this file too.
/// </summary>
internal static class SyntaxDescriber
{
    private static readonly CSharpParseOptions ParseOptions = new(LanguageVersion.Preview);

    /// <summary>Parses statements in the body of an async method, and gets the block and the syntax errors.</summary>
    public static BlockSyntax ParseBody(string code, out IReadOnlyList<Diagnostic> errors)
    {
        var tree = CSharpSyntaxTree.ParseText("class C { async void M() {\n" + code + "\n} }", ParseOptions);
        errors = [.. tree.GetDiagnostics().Where(diagnostic => diagnostic.Severity is DiagnosticSeverity.Error)];
        return tree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>().First().Body!;
    }

    public static ExpressionSyntax ParseExpression(string code, out IReadOnlyList<Diagnostic> errors)
    {
        var body = ParseBody("_ = " + code + "\n;", out errors);
        return body.Statements is [ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax assignment }] ? assignment.Right : SyntaxFactory.ParseExpression("notASingleExpression");
    }

    public static string Describe(Expression? expression)
    {
        switch (expression)
        {
            case null:
                return "";

            case BinaryExpression o:
                return $"({GetOperator(o.Operator)} {Describe(o.LeftExpression)} {Describe(o.RightExpression)})";

            case UnaryExpression { Operator: UnaryOperator.PostIncrement or UnaryOperator.PostDecrement } o:
                return $"(post{GetOperator(o.Operator)} {Describe(o.Expression)})";

            case UnaryExpression o:
                return $"(pre{GetOperator(o.Operator)} {Describe(o.Expression)})";

            // C# has no literal of these types
            case LiteralExpression { Value: sbyte value }:
                return $"(cast sbyte {DescribeInteger(value)})";

            case LiteralExpression { Value: byte value }:
                return $"(cast byte {DescribeInteger(value)})";

            case LiteralExpression { Value: short value }:
                return $"(cast short {DescribeInteger(value)})";

            case LiteralExpression { Value: ushort value }:
                return $"(cast ushort {DescribeInteger(value)})";

            case LiteralExpression o:
                var literal = o.ToCsharpString();
                return literal.StartsWith('-', StringComparison.Ordinal) ? $"(pre- {literal[1..]})" : DescribeText(literal);

            case MemberReferenceExpression or VariableReferenceExpression or ArgumentReferenceExpression:
                return DescribeReference(expression, typeArguments: "");

            case MethodInvokeExpression o:
                var typeArguments = o.Parameters.Count > 0 ? $"<{string.Join(',', o.Parameters.Select(Describe))}>" : "";
                var method = typeArguments.Length > 0 ? DescribeReference(o.Method, typeArguments) : Describe(o.Method);
                return $"(call {method}{DescribeArguments(o.Arguments)})";

            case MethodInvokeArgumentExpression o:
                var name = string.IsNullOrEmpty(o.Name) ? "" : o.Name + ":";
                var direction = o.Direction switch
                {
                    Direction.Out => "out ",
                    Direction.InOut => "ref ",
                    Direction.ReadOnlyRef => "in ",
                    _ => "",
                };
                return name + direction + Describe(o.Value);

            case ThisExpression:
                return "this";

            case BaseExpression:
                return "base";

            case ValueArgumentExpression:
                return "id:value";

            case ArrayIndexerExpression o:
                return $"(index {Describe(o.ArrayExpression)}{DescribeArguments(o.Indices)})";

            case DefaultValueExpression o:
                return o.Type is null ? "default" : $"(default {Describe(o.Type)})";

            case NameofExpression { Expression: TypeReferenceExpression { Type: not null } o }:
                return $"(call id:nameof {DescribeText(new TypeReferenceExpression(o.Type).ToCsharpString() is var text && SyntaxFactory.ParseTypeName(text) is PredefinedTypeSyntax ? "global::" + o.Type.TypeName : text)})";

            case NameofExpression o:
                return $"(call id:nameof {Describe(o.Expression)})";

            case NewObjectExpression o:
                return $"(new {Describe(o.Type)}{DescribeArguments(o.Arguments)})";

            case NewArrayExpression o:
                var elementType = SyntaxFactory.ParseTypeName(GetText(o.Type!));
                return elementType is ArrayTypeSyntax arrayType
                    ? $"(newarray {Describe(arrayType.ElementType)}{DescribeArguments(o.Arguments)} {string.Concat(arrayType.RankSpecifiers)})"
                    : $"(newarray {Describe(elementType)}{DescribeArguments(o.Arguments)} )";

            case CastExpression o:
                return $"(cast {Describe(o.Type)} {Describe(o.Expression)})";

            case ConvertExpression o:
                return $"(as {Describe(o.Expression)} {Describe(o.Type)})";

            case IsInstanceOfTypeExpression o:
                return $"(is {Describe(o.Expression)} {Describe(o.Type)})";

            case TypeOfExpression o:
                return $"(typeof {Describe(o.Type)})";

            case TypeReferenceExpression o:
                return DescribeText(o.ToCsharpString());

            case AwaitExpression o:
                return $"(await {Describe(o.Expression)})";

            default:
                throw new NotSupportedException(expression.GetType().FullName);
        }

        static string DescribeInteger(int value)
        {
            var digits = Math.Abs(value).ToString(CultureInfo.InvariantCulture);
            return value < 0 ? $"(pre- {digits})" : digits;
        }

        static string DescribeText(string code) => Describe(SyntaxFactory.ParseExpression(code));

        static string DescribeArguments(IEnumerable<Expression> arguments) => string.Concat(arguments.Select(argument => " " + Describe(argument)));

        static string DescribeReference(Expression? expression, string typeArguments)
        {
            return expression switch
            {
                MemberReferenceExpression { TargetObject: null } o => $"id:{o.Name}{typeArguments}",
                MemberReferenceExpression o => $"(. {Describe(o.TargetObject)} {o.Name}{typeArguments})",
                VariableReferenceExpression o => $"id:{o.Name}{typeArguments}",
                ArgumentReferenceExpression o => $"id:{o.Name}{typeArguments}",
                _ => throw new NotSupportedException("Only a name can have type arguments"),
            };
        }
    }

    public static string Describe(ExpressionSyntax? expression)
    {
        return expression switch
        {
            null => "",
            ParenthesizedExpressionSyntax o => Describe(o.Expression),
            BinaryExpressionSyntax { RawKind: (int)SyntaxKind.IsExpression or (int)SyntaxKind.AsExpression } o => $"({o.OperatorToken.Text} {Describe(o.Left)} {o.Right.ToString()})",
            BinaryExpressionSyntax o => $"({o.OperatorToken.Text} {Describe(o.Left)} {Describe(o.Right)})",
            AssignmentExpressionSyntax o => $"({o.OperatorToken.Text} {Describe(o.Left)} {Describe(o.Right)})",
            PrefixUnaryExpressionSyntax o => $"(pre{o.OperatorToken.Text} {Describe(o.Operand)})",
            PostfixUnaryExpressionSyntax o => $"(post{o.OperatorToken.Text} {Describe(o.Operand)})",
            LiteralExpressionSyntax o => o.Token.Text,
            TypeSyntax o => DescribeName(o),
            MemberAccessExpressionSyntax o => $"(. {Describe(o.Expression)} {DescribeName(o.Name)["id:".Length..]})",
            InvocationExpressionSyntax o => $"(call {Describe(o.Expression)}{DescribeArguments(o.ArgumentList)})",
            ElementAccessExpressionSyntax o => $"(index {Describe(o.Expression)}{DescribeArguments(o.ArgumentList)})",
            ThisExpressionSyntax => "this",
            BaseExpressionSyntax => "base",
            ObjectCreationExpressionSyntax o => $"(new {o.Type.ToString()}{(o.ArgumentList is null ? "" : DescribeArguments(o.ArgumentList))})",
            ArrayCreationExpressionSyntax o => $"(newarray {o.Type.ElementType.ToString()}{string.Concat(o.Type.RankSpecifiers[0].Sizes.Select(size => " " + Describe(size)))} {string.Concat(o.Type.RankSpecifiers.Skip(1))})",
            CastExpressionSyntax o => $"(cast {o.Type.ToString()} {Describe(o.Expression)})",
            TypeOfExpressionSyntax o => $"(typeof {o.Type.ToString()})",
            DefaultExpressionSyntax o => $"(default {o.Type.ToString()})",
            AwaitExpressionSyntax o => $"(await {Describe(o.Expression)})",
            _ => $"[{expression.Kind()} {expression.ToString()}]",
        };

        static string DescribeName(TypeSyntax name)
        {
            return name switch
            {
                IdentifierNameSyntax o => "id:" + o.Identifier.ValueText,
                GenericNameSyntax o => $"id:{o.Identifier.ValueText}<{string.Join(',', o.TypeArgumentList.Arguments.Select(argument => argument.ToString()))}>",
                AliasQualifiedNameSyntax o => $"{o.Alias.Identifier.Text}::{DescribeName(o.Name)}",
                QualifiedNameSyntax o => $"(. {DescribeName(o.Left)} {DescribeName(o.Right)["id:".Length..]})",
                _ => "type:" + name.ToString(),
            };
        }

        static string DescribeArguments(BaseArgumentListSyntax arguments)
        {
            return string.Concat(arguments.Arguments.Select(argument =>
                " " +
                (argument.NameColon is null ? "" : argument.NameColon.Name.Identifier.ValueText + ":") +
                (argument.RefKindKeyword.Text is "" ? "" : argument.RefKindKeyword.Text + " ") +
                Describe(argument.Expression)));
        }
    }

    /// <summary>Describes statements, with the nullable context of each one. The comments are not statements.</summary>
    public static string Describe(StatementCollection? statements, NullableContext nullableContext = NullableContext.Default)
    {
        return "{" + string.Concat((statements ?? []).SelectMany(statement => DescribeStatement(statement, nullableContext)).Select(statement => statement + ";")) + "}";
    }

    private static IEnumerable<string> DescribeStatement(Statement statement, NullableContext nullableContext)
    {
        nullableContext = statement.NullableContext is NullableContext.Default ? nullableContext : statement.NullableContext;
        var prefix = GetPrefix(nullableContext);
        if (statement is CommentStatement)
            return [];

        // Not in a "for", each expression is a statement
        if (statement is ExpressionCollectionStatement expressions)
            return expressions.Select(expression => prefix + Describe(expression));

        return [prefix + DescribeCore(statement)];

        string DescribeCore(Statement? statement)
        {
            return statement switch
            {
                null => "",
                VariableDeclarationStatement o => $"var {(o.Type is null ? "var" : Describe(o.Type))} {o.Name}={Describe(o.InitExpression)}",
                AssignStatement o => $"(= {Describe(o.LeftExpression)} {Describe(o.RightExpression)})",
                AddEventHandlerStatement o => $"(+= {Describe(o.LeftExpression)} {Describe(o.RightExpression)})",
                RemoveEventHandlerStatement o => $"(-= {Describe(o.LeftExpression)} {Describe(o.RightExpression)})",
                ExpressionStatement o => Describe(o.Expression),
                ExpressionCollectionStatement o => string.Join(',', o.Select(Describe)),
                ReturnStatement o => $"return {Describe(o.Expression)}",
                MethodExitStatement => "return ",
                ThrowStatement o => $"throw {Describe(o.Expression)}",
                YieldReturnStatement o => $"yield return {Describe(o.Expression)}",
                YieldBreakStatement => "yield break",
                ExitLoopStatement => "break",
                GotoNextLoopIterationStatement => "continue",
                ConditionStatement o => $"if {Describe(o.Condition)} {Body(o.TrueStatements)}{(o.FalseStatements is null ? "" : " else " + Body(o.FalseStatements))}",
                WhileStatement o => $"while {Describe(o.Condition)} {Body(o.Body)}",
                IterationStatement o => $"for {DescribeCore(o.Initialization)};{Describe(o.Condition)};{DescribeCore(o.IncrementStatement)} {Body(o.Body)}",
                UsingStatement o => $"using {DescribeCore(o.Statement)} {Body(o.Body)}",
                TryCatchFinallyStatement o => $"try {Body(o.Try)}{string.Concat((o.Catch ?? []).Select(clause => $" catch {Describe(clause.ExceptionType)} {clause.ExceptionVariableName} {Body(clause.Body)}"))}{(o.Finally is null ? "" : " finally " + Body(o.Finally))}",
                _ => throw new NotSupportedException(statement.GetType().FullName),
            };
        }

        string Body(StatementCollection? statements) => Describe(statements, nullableContext);
    }

    public static string Describe(BlockSyntax block)
    {
        var directives = block.SyntaxTree.GetRoot().DescendantNodes(descendIntoTrivia: true).OfType<NullableDirectiveTriviaSyntax>().ToList();
        return DescribeBlock(block);

        string DescribeBlock(BlockSyntax block) => "{" + string.Concat(block.Statements.Select(statement => DescribeStatement(statement) + ";")) + "}";

        string DescribeStatement(StatementSyntax statement)
        {
            var directive = directives.LastOrDefault(directive => directive.SpanStart < statement.SpanStart);
            var prefix = directive?.SettingToken.Kind() switch
            {
                SyntaxKind.EnableKeyword => GetPrefix(NullableContext.Enable),
                SyntaxKind.DisableKeyword => GetPrefix(NullableContext.Disable),
                _ => "",
            };

            return prefix + statement switch
            {
                LocalDeclarationStatementSyntax o => DescribeDeclaration(o.Declaration),
                ExpressionStatementSyntax o => Describe(o.Expression),
                ReturnStatementSyntax o => $"return {Describe(o.Expression)}",
                ThrowStatementSyntax o => $"throw {Describe(o.Expression)}",
                YieldStatementSyntax { ReturnOrBreakKeyword.RawKind: (int)SyntaxKind.ReturnKeyword } o => $"yield return {Describe(o.Expression)}",
                YieldStatementSyntax => "yield break",
                BreakStatementSyntax => "break",
                ContinueStatementSyntax => "continue",
                IfStatementSyntax o => $"if {Describe(o.Condition)} {DescribeBody(o.Statement)}{(o.Else is null ? "" : " else " + DescribeBody(o.Else.Statement))}",
                WhileStatementSyntax o => $"while {Describe(o.Condition)} {DescribeBody(o.Statement)}",
                ForStatementSyntax o => $"for {(o.Declaration is null ? string.Join(',', o.Initializers.Select(Describe)) : DescribeDeclaration(o.Declaration))};{Describe(o.Condition)};{string.Join(',', o.Incrementors.Select(Describe))} {DescribeBody(o.Statement)}",
                UsingStatementSyntax o => $"using {(o.Declaration is null ? Describe(o.Expression) : DescribeDeclaration(o.Declaration))} {DescribeBody(o.Statement)}",
                TryStatementSyntax o => $"try {DescribeBlock(o.Block)}{string.Concat(o.Catches.Select(clause => $" catch {clause.Declaration?.Type.ToString()} {clause.Declaration?.Identifier.ValueText} {DescribeBlock(clause.Block)}"))}{(o.Finally is null ? "" : " finally " + DescribeBlock(o.Finally.Block))}",
                _ => $"[{statement.Kind()} {statement.ToString()}]",
            };
        }

        string DescribeBody(StatementSyntax statement) => statement is BlockSyntax block ? DescribeBlock(block) : $"[{statement.Kind()}]";

        static string DescribeDeclaration(VariableDeclarationSyntax declaration)
        {
            var variable = declaration.Variables.Single();
            return $"var {declaration.Type.ToString()} {variable.Identifier.ValueText}={Describe(variable.Initializer?.Value)}";
        }
    }

    // The type references have their own tests: only check that the type is at the right place
    private static string Describe(TypeReference? type) => type is null ? "" : GetText(type);

    private static string Describe(TypeSyntax type) => type.ToString();

    private static string GetText(TypeReference type)
    {
        var code = new TypeOfExpression(type).ToCsharpString();
        return code["typeof(".Length..^1];
    }

    private static string GetPrefix(NullableContext nullableContext)
    {
        return nullableContext switch
        {
            NullableContext.Enable => "[enable]",
            NullableContext.Disable => "[disable]",
            _ => "",
        };
    }

    private static string GetOperator(BinaryOperator op)
    {
        return op switch
        {
            BinaryOperator.Equals => "==",
            BinaryOperator.NotEquals => "!=",
            BinaryOperator.LessThan => "<",
            BinaryOperator.LessThanOrEqual => "<=",
            BinaryOperator.GreaterThan => ">",
            BinaryOperator.GreaterThanOrEqual => ">=",
            BinaryOperator.Or => "||",
            BinaryOperator.BitwiseOr => "|",
            BinaryOperator.And => "&&",
            BinaryOperator.BitwiseAnd => "&",
            BinaryOperator.Add => "+",
            BinaryOperator.Substract => "-",
            BinaryOperator.Multiply => "*",
            BinaryOperator.Divide => "/",
            BinaryOperator.Modulo => "%",
            BinaryOperator.ShiftLeft => "<<",
            BinaryOperator.ShiftRight => ">>",
            BinaryOperator.Xor => "^",
            _ => throw new ArgumentOutOfRangeException(nameof(op)),
        };
    }

    private static string GetOperator(UnaryOperator op)
    {
        return op switch
        {
            UnaryOperator.Not => "!",
            UnaryOperator.Complement => "~",
            UnaryOperator.Plus => "+",
            UnaryOperator.Minus => "-",
            UnaryOperator.PreIncrement or UnaryOperator.PostIncrement => "++",
            UnaryOperator.PreDecrement or UnaryOperator.PostDecrement => "--",
            _ => throw new ArgumentOutOfRangeException(nameof(op)),
        };
    }
}
