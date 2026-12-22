using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Meziantou.Framework.Language.Shell.Tests;

/// <summary>
/// Writes a PowerShell tree in the compact form of the reference corpus, whose expected values come from the tree that
/// <c>[System.Management.Automation.Language.Parser]::ParseInput</c> returns for the same text.
/// </summary>
/// <remarks>
/// <c>cmd['echo'][$'a']</c> is a command and its elements, <c>#1</c> a number, <c>-'x'</c> a parameter, <c>&lt;a + b&gt;</c>
/// an operator and its operands, and <c>A(a = b)</c> an assignment. A string that expands something only shows what it
/// expands: <c>"$'a'"</c>.
/// </remarks>
internal sealed partial class PowerShellTreeShape
{
    private static readonly string[] NamedBlockOrder = ["dynamicparam", "begin", "process", "end", "clean"];
    private static readonly string[] SwitchParameters = ["file", "regex", "wildcard", "exact", "casesensitive", "parallel"];

    private readonly Regex _number;

    private PowerShellTreeShape(ShellDialect dialect) => _number = dialect == ShellDialect.PowerShellCore ? PowerShell7NumberRegex : WindowsPowerShellNumberRegex;

    [GeneratedRegex(@"^(0x[0-9a-f]*|0b[01]+|([0-9]+\.?[0-9]*|\.[0-9]+)(e[+-]?[0-9]+)?)(u|n|y|s|us|uy|ul|l|d)?(kb|mb|gb|tb|pb)?$", RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: -1)]
    private static partial Regex PowerShell7NumberRegex { get; }

    [GeneratedRegex(@"^(0x[0-9a-f]+|([0-9]+\.?[0-9]*|\.[0-9]+)(e[+-]?[0-9]+)?)(l|d)?(kb|mb|gb|tb|pb)?$", RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: -1)]
    private static partial Regex WindowsPowerShellNumberRegex { get; }

    public static string Describe(ShellSyntaxTree tree, ShellDialect dialect) => new PowerShellTreeShape(dialect).Body(tree.GetRoot().Statements);

    private static string Quote(string text)
    {
        var result = new StringBuilder("'");
        foreach (var character in text)
        {
            if (character is '\'' or '\\' or < ' ' or > '~')
            {
                result.Append("\\u").Append(((int)character).ToString("x4", CultureInfo.InvariantCulture));
            }
            else
            {
                result.Append(character);
            }
        }

        return result.Append('\'').ToString();
    }

    private static string Lower(string text) => text.ToLowerInvariant();

    private static string TypeName(SyntaxToken token) => Lower(string.Concat(token.Text.Where(character => !char.IsWhiteSpace(character) && character != '`')));

    private static bool IsDash(char character) => character is '-' or '\u2013' or '\u2014' or '\u2015';

    private static string Operator(string text) => Lower(string.Concat(text.Select(character => IsDash(character) ? '-' : character)));

    // ---- statements ----

    private static List<(ShellStatementSyntax Statement, bool IsBackground)> GetStatements(ShellStatementListSyntax list)
    {
        var result = new List<(ShellStatementSyntax, bool)>();
        var separators = list.Statements.GetSeparators().ToArray();
        for (var index = 0; index < list.Statements.Count; index++)
        {
            if (list.Statements[index] is not ShellEmptyStatementSyntax)
            {
                result.Add((list.Statements[index], index < separators.Length && separators[index].Text == "&"));
            }
        }

        return result;
    }

    /// <summary>PowerShell keeps the <c>trap</c> statements of a block apart, so they come first.</summary>
    private string StatementList(IEnumerable<(ShellStatementSyntax Statement, bool IsBackground)> statements)
        => string.Join("; ", statements.OrderBy(item => item.Statement is not PowerShellTrapStatementSyntax).Select(BackgroundStatement));

    private string StatementList(ShellStatementListSyntax list) => StatementList(GetStatements(list));

    private string BackgroundStatement((ShellStatementSyntax Statement, bool IsBackground) item)
        => item.IsBackground ? "bg(" + Statement(item.Statement) + ")" : Statement(item.Statement);

    private string Block(PowerShellScriptBlockSyntax block) => "{" + StatementList(block.Statements) + "}";

    /// <summary>Describes the body of a script, a function, or a script block, which may hold named blocks.</summary>
    private string Body(ShellStatementListSyntax list)
    {
        var parts = new List<string>();
        var statements = GetStatements(list);
        while (statements is [{ Statement: PowerShellUsingStatementSyntax } usingStatement, ..])
        {
            parts.Add(BackgroundStatement(usingStatement));
            statements.RemoveAt(0);
        }

        if (statements is [{ Statement: PowerShellParamBlockSyntax paramBlock }, ..])
        {
            parts.Add(string.Concat(paramBlock.Attributes.Select(Attribute)) + "param(" + string.Join(',', paramBlock.Parameters.Select(Parameter)) + ")");
            statements.RemoveAt(0);
        }

        if (statements.Count > 0 && statements.TrueForAll(item => item.Statement is PowerShellNamedBlockSyntax && item.Statement.Kind() is not (SyntaxKind.PowerShellParallelBlock or SyntaxKind.PowerShellSequenceBlock)))
        {
            parts.AddRange(statements
                .Select(item => (PowerShellNamedBlockSyntax)item.Statement)
                .OrderBy(block => Array.IndexOf(NamedBlockOrder, Lower(block.Keyword.Text)))
                .Select(Statement));
        }
        else if (statements.Count > 0)
        {
            parts.Add(StatementList(statements));
        }

        return string.Join("; ", parts);
    }

    private string Statement(ShellStatementSyntax statement) => statement switch
    {
        ShellPipelineSyntax pipeline => "P(" + string.Join(" | ", pipeline.Commands.Select(Statement)) + ")",
        ShellCommandListSyntax list => "C(" + string.Concat(list.Pipelines.Select((pipeline, index) => (index == 0 ? "" : " " + list.OperatorTokens[index - 1].Text + " ") + Statement(pipeline))) + ")",
        PowerShellExpressionStatementSyntax expression => Expression(expression.Expression) + Redirections(expression.Redirections),
        ShellCommandSyntax command => Command(command),
        PowerShellIfStatementSyntax ifStatement => If(ifStatement),
        PowerShellWhileStatementSyntax loop => "while(" + StatementList(loop.Condition) + ")" + Block(loop.Body),
        PowerShellDoStatementSyntax loop => "do" + Block(loop.Body) + Lower(loop.ConditionKeyword.Text) + "(" + StatementList(loop.Condition) + ")",
        PowerShellForStatementSyntax loop => "for(" + Value(loop.Initializer) + ";" + Value(loop.Condition) + ";" + Value(loop.Iterator) + ")" + Block(loop.Body),
        PowerShellForEachStatementSyntax loop => ForEach(loop),
        PowerShellSwitchStatementSyntax switchStatement => Switch(switchStatement),
        PowerShellTryStatementSyntax tryStatement => Try(tryStatement),
        PowerShellTrapStatementSyntax trap => "trap" + (trap.TypeFilter is null ? "" : "[" + TypeName(trap.TypeFilter.NameToken) + "]") + Block(trap.Body),
        PowerShellDataStatementSyntax data => Data(data),
        PowerShellNamedBlockSyntax block => Lower(block.Keyword.Text) + Block(block.Body),
        PowerShellFunctionDefinitionSyntax function => Function(function),
        PowerShellFlowStatementSyntax flow => Lower(flow.Keyword.Text) + "(" + Value(flow.Value) + ")",
        PowerShellUsingStatementSyntax usingStatement => "using " + Lower(usingStatement.KindToken.Text) + " " + Expression(usingStatement.Target),
        PowerShellLabeledStatementSyntax labeled => labeled.LabelToken.Text + " " + Statement(labeled.Statement),
        PowerShellTypeDefinitionSyntax type => TypeDefinition(type),
        _ => "?" + statement.Kind(),
    };

    private string Value(ShellSyntaxNode? node) => node is null ? "" : Expression(node);

    private string If(PowerShellIfStatementSyntax statement)
    {
        var result = "if(" + StatementList(statement.Condition) + ")" + Block(statement.Body);
        foreach (var clause in statement.ElseIfClauses)
        {
            result += " if(" + StatementList(clause.Condition) + ")" + Block(clause.Body);
        }

        return result + (statement.ElseClause is null ? "" : " else" + Block(statement.ElseClause.Body));
    }

    private string ForEach(PowerShellForEachStatementSyntax loop)
    {
        var isParallel = loop.Parameters.Any(parameter => parameter.ToString().StartsWith("-p", StringComparison.OrdinalIgnoreCase));

        return "foreach" + (isParallel ? " -parallel" : "") + "(" + Expression(loop.Variable) + " in " + Value(loop.Collection) + ")" + Block(loop.Body);
    }

    private string Switch(PowerShellSwitchStatementSyntax statement)
    {
        var parameters = statement.ParameterTokens.Concat(statement.TrailingParameterTokens)
            .Select(token => Lower(token.Text[1..].TrimEnd(':')))
            .Select(name => Array.Find(SwitchParameters, parameter => parameter.StartsWith(name, StringComparison.Ordinal)))
            .ToHashSet(StringComparer.Ordinal);
        if (parameters.Contains("regex"))
        {
            parameters.Remove("wildcard");
        }

        var condition = StatementList(statement.Condition);
        if (statement.OpenParenToken.IsPresent() && parameters.Contains("file"))
        {
            condition = "(" + condition + ")";
        }

        // The exact match is the default one.
        parameters.Remove("exact");
        var flags = parameters.Count == 0 ? "none" : string.Join(',', SwitchParameters.Where(parameters.Contains));

        return "switch<" + flags + ">(" + condition + "){"
            + string.Join("; ", statement.Clauses.Where(clause => !IsDefault(clause)).Select(clause => Expression(clause.Pattern) + Block(clause.Body)))
            + string.Concat(statement.Clauses.Where(IsDefault).Select(clause => " default" + Block(clause.Body))) + "}";

        static bool IsDefault(PowerShellSwitchClauseSyntax clause)
            => clause.Pattern.Kind() == SyntaxKind.PowerShellBareWord && clause.Pattern.ToString().Equals("default", StringComparison.OrdinalIgnoreCase);
    }

    private string Try(PowerShellTryStatementSyntax statement)
        => "try" + Block(statement.Body)
            + string.Concat(statement.CatchClauses.Select(clause => " catch" + string.Concat(clause.TypeFilters.Select(type => "[" + TypeName(type.NameToken) + "]")) + Block(clause.Body)))
            + (statement.FinallyClause is null ? "" : " finally" + Block(statement.FinallyClause.Body));

    private string Data(PowerShellDataStatementSyntax statement)
    {
        var commands = statement.SupportedCommands is null ? "" : Word(statement.SupportedCommands.Parts);
        if (statement.SupportedCommands is { IsArray: true })
        {
            commands = commands[1..^1];
        }

        return "data " + statement.NameToken.Text + "<" + commands + ">" + Block(statement.Body);
    }

    private string Function(PowerShellFunctionDefinitionSyntax function)
        => Lower(function.Keyword.Text) + " " + Quote(function.Name)
            + (function.Parameters.Count == 0 ? "" : "(" + string.Join(',', function.Parameters.Select(Parameter)) + ")")
            + "{" + Body(function.Body.Statements) + "}";

    private string Parameter(PowerShellParameterSyntax parameter)
        => string.Concat(parameter.Attributes.Select(Attribute)) + Expression(parameter.Variable) + (parameter.DefaultValue is null ? "" : "=" + Expression(parameter.DefaultValue));

    private string Attribute(PowerShellAttributeSyntax attribute)
    {
        if (attribute.IsTypeConstraint)
            return "[" + TypeName(attribute.NameToken) + "]";

        var named = attribute.Arguments.ToLookup(argument => argument is PowerShellAssignmentExpressionSyntax || argument.Kind() == SyntaxKind.PowerShellBareWord);
        var arguments = named[false].Select(Expression).Concat(named[true].Select(argument => argument is PowerShellAssignmentExpressionSyntax assignment
            ? ((PowerShellLiteralExpressionSyntax)assignment.Target).Value + "=" + Expression(assignment.Value)
            : ((PowerShellLiteralExpressionSyntax)argument).Value));

        return "[@" + TypeName(attribute.NameToken) + "(" + string.Join(',', arguments) + ")]";
    }

    // ---- classes ----

    private string TypeDefinition(PowerShellTypeDefinitionSyntax type)
        => string.Concat(type.Attributes.Select(Attribute)) + (type.Kind() == SyntaxKind.PowerShellEnumDefinition ? "enum " : "class ") + Quote(type.Name)
            + ":" + string.Join(',', type.BaseTypes.Select(baseType => TypeName(baseType.NameToken)))
            + "{" + string.Join("; ", GetStatements(type.Members).Select(member => Member(member.Statement, type.Name))) + "}";

    private string Member(ShellStatementSyntax member, string typeName)
    {
        switch (member)
        {
            case PowerShellEnumMemberSyntax value:
                return value.Name + (value.Value is null ? "" : "=" + Expression(value.Value));

            case PowerShellPropertyDefinitionSyntax property:
                return Modifiers(property.Modifiers, property.IsStatic, property.IsHidden) + "$" + property.Name[(property.Name.LastIndexOf(':', StringComparison.Ordinal) + 1)..] + (property.DefaultValue is null ? "" : "=" + Expression(property.DefaultValue));

            case PowerShellMethodDefinitionSyntax method:
                var body = Body(method.Body.Statements);
                if (!method.IsStatic && method.Name.Equals(typeName, StringComparison.OrdinalIgnoreCase))
                {
                    // A constructor always calls the one of its base class.
                    body = "base" + Arguments(method.BaseCall is null ? [] : method.BaseCall.Arguments) + (body.Length == 0 ? "" : "; " + body);
                }

                return Modifiers(method.Modifiers, method.IsStatic, method.IsHidden) + method.Name + "(" + string.Join(',', method.Parameters.Select(Parameter)) + "){" + body + "}";
        }

        return "?" + member.Kind();
    }

    private string Modifiers(SyntaxList<ShellSyntaxNode> modifiers, bool isStatic, bool isHidden)
        => (isStatic ? "static " : "") + (isHidden ? "hidden " : "") + string.Concat(modifiers.OfType<PowerShellAttributeSyntax>().Select(Attribute))
            + string.Concat(modifiers.OfType<PowerShellTypeLiteralSyntax>().Select(type => "[" + TypeName(type.NameToken) + "]"));

    // ---- commands ----

    private string Command(ShellCommandSyntax command)
    {
        var words = command.Elements.OfType<ShellWordSyntax>().ToList();
        var result = "cmd";
        var isInvoked = command.InvocationOperator.IsPresent();
        if (isInvoked)
        {
            result = command.InvocationOperator.Text + result;
            words.RemoveAt(0);
        }

        // After `--` and `--%`, nothing is a parameter.
        var allowsParameters = true;
        for (var index = 0; index < words.Count; index++)
        {
            var word = words[index];
            var endsParameters = word.ToString() is [var first, var second] && IsDash(first) && IsDash(second);
            result += (index > 0 || isInvoked, allowsParameters, endsParameters) switch
            {
                (true, true, true) => "[-'-']",
                (true, true, false) when index > 0 => "[" + Argument(word) + "]",
                _ => "[" + Word(word.Parts) + "]",
            };

            allowsParameters &= !endsParameters && word.Value != "--%";
        }

        return result + Redirections(command.Redirections);
    }

    /// <summary>PowerShell sorts the redirections by stream.</summary>
    private string Redirections(IEnumerable<ShellRedirectionSyntax> redirections)
        => string.Concat(redirections
            .Select(redirection => (redirection.IoNumberToken.IsPresent() ? redirection.IoNumberToken.Text : "1") + redirection.OperatorToken.Text + (redirection.OperatorToken.Text.Contains('&', StringComparison.Ordinal) ? "" : Word(redirection.Target!.Parts)))
            .OrderBy(redirection => redirection[0] == '*' ? '0' : redirection[0])
            .Select(redirection => " <" + redirection + ">"));

    private string Argument(ShellWordSyntax word)
    {
        if (word.Parts[0] is ShellLiteralWordPartSyntax { TextToken.Text: [var dash, var start, ..] text } && IsDash(dash) && (char.IsLetter(start) || start is '_' or '?') && (word.Parts.Count == 1 || text[^1] == ':'))
            return "-" + Quote(text[1..].TrimEnd(':')) + (word.Parts.Count == 1 ? "" : ":" + Word(word.Parts.Skip(1)));

        return Word(word.Parts);
    }

    private string Word(IEnumerable<ShellWordPartSyntax> parts)
    {
        var elements = new List<List<ShellWordPartSyntax>> { new() };
        foreach (var part in parts)
        {
            if (part is ShellLiteralWordPartSyntax literal && literal.TextToken.Kind() == SyntaxKind.CommaToken)
            {
                elements.Add([]);
            }
            else
            {
                elements[^1].Add(part);
            }
        }

        return elements.Count == 1 ? WordElement(elements[0]) : "[" + string.Join(',', elements.Select(WordElement)) + "]";
    }

    private string WordElement(List<ShellWordPartSyntax> parts)
    {
        if (parts is [ShellEmbeddedExpressionSyntax single])
            return Expression(single.Expression);

        if (parts is [ShellLiteralWordPartSyntax number] && _number.IsMatch(number.TextToken.Text))
            return "#" + Lower(number.TextToken.Text);

        return Text(parts);
    }

    /// <summary>Describes the value of a text, or what it expands when it expands something.</summary>
    private string Text(IEnumerable<ShellSyntaxNode> parts)
    {
        var expressions = new List<string>();
        var text = new StringBuilder();
        Collect(parts);

        return expressions.Count == 0 ? Quote(text.ToString()) : "\"" + string.Join(',', expressions) + "\"";

        void Collect(IEnumerable<ShellSyntaxNode> parts)
        {
            foreach (var part in parts)
            {
                switch (part)
                {
                    case ShellLiteralWordPartSyntax literal:
                        text.Append(literal.Value);
                        break;
                    case ShellEscapeSequenceSyntax escape:
                        text.Append(escape.Value);
                        break;
                    case ShellQuotedStringSyntax quoted:
                        Collect(quoted.Parts);
                        break;
                    case ShellEmbeddedExpressionSyntax { Expression: PowerShellExpandableStringSyntax expandable }:
                        Collect(expandable.Parts);
                        break;
                    case ShellEmbeddedExpressionSyntax embedded:
                        expressions.Add(Expression(embedded.Expression));
                        break;
                    default:
                        expressions.Add(Expression(part));
                        break;
                }
            }
        }
    }

    // ---- expressions ----

    private string Arguments(IEnumerable<ShellExpressionSyntax> arguments) => "(" + string.Join(',', arguments.Select(Expression)) + ")";

    private string MemberAccess(PowerShellMemberAccessExpressionSyntax access)
    {
        var name = access.MemberExpression is not null
            ? Expression(access.MemberExpression)
            : access.MemberNameToken.Text is ['$', .. var variable] ? "$" + Quote(variable)
            : _number.IsMatch(access.MemberNameToken.Text) ? "#" + access.MemberNameToken.Text
            : Quote(access.MemberNameToken.ValueText);

        return Expression(access.Target) + access.OperatorToken.Text + name;
    }

    private string Unary(PowerShellUnaryExpressionSyntax unary)
    {
        if (unary.PostfixOperatorToken.IsPresent())
            return "<" + Expression(unary.Operand) + (unary.PostfixOperatorToken.Text[0] == '+' ? " PostfixPlusPlus>" : " PostfixMinusMinus>");

        var operatorText = Operator(unary.PrefixOperatorToken.Text);
        if (operatorText == ",")
            return "[" + Expression(unary.Operand) + "]";

        var name = operatorText switch
        {
            "!" => "Exclaim",
            "-" => "Minus",
            "+" => "Plus",
            "-not" => "Not",
            "-bnot" => "Bnot",
            "-split" or "-isplit" => "Isplit",
            "-csplit" => "Csplit",
            "-join" => "Join",
            "++" => "PlusPlus",
            "--" => "MinusMinus",
            _ => operatorText,
        };

        return "<" + name + " " + Expression(unary.Operand) + ">";
    }

    private string Expression(SyntaxNode expression) => expression switch
    {
        ShellStatementSyntax statement => Statement(statement),
        ShellStatementListSyntax list => StatementList(list),
        ShellWordSyntax word => Word(word.Parts),
        PowerShellVariableExpressionSyntax variable => (variable.IsSplatted && !variable.Name.StartsWith("using:", StringComparison.OrdinalIgnoreCase) ? "@" : "$") + Quote(variable.Name),
        PowerShellLiteralExpressionSyntax literal => literal.Kind() == SyntaxKind.PowerShellNumberLiteral ? "#" + Operator(literal.Token.Text) : Quote(literal.Value),
        PowerShellExpandableStringSyntax text => Text(text.Parts),
        PowerShellArrayLiteralSyntax array => "[" + string.Join(',', array.Elements.Select(Expression)) + "]",
        PowerShellSubExpressionSyntax subExpression => (subExpression.IsArray ? "@({" : "$({") + StatementList(subExpression.Statements) + "})",
        PowerShellParenthesizedExpressionSyntax parenthesized => "(" + StatementList(parenthesized.Statements) + ")",
        PowerShellBinaryExpressionSyntax binary => "<" + Expression(binary.Left) + " " + Operator(binary.OperatorToken.Text) + " " + Expression(binary.Right) + ">",
        PowerShellTernaryExpressionSyntax ternary => "<" + Expression(ternary.Condition) + " ? " + Expression(ternary.WhenTrue) + " : " + Expression(ternary.WhenFalse) + ">",
        PowerShellAssignmentExpressionSyntax assignment => "A(" + Expression(assignment.Target) + " " + Operator(assignment.OperatorToken.Text) + " " + Expression(assignment.Value) + ")",
        PowerShellUnaryExpressionSyntax unary => Unary(unary),
        PowerShellCastExpressionSyntax cast => "<[" + TypeName(cast.Type.NameToken) + "]" + Expression(cast.Operand) + ">",
        PowerShellAttributedExpressionSyntax attributed => "<" + Attribute(attributed.Attribute) + Expression(attributed.Operand) + ">",
        PowerShellTypeLiteralSyntax type => "[" + TypeName(type.NameToken) + "]t",
        PowerShellMemberAccessExpressionSyntax access => MemberAccess(access),

        // PowerShell does not keep the type arguments of a generic method in the expression.
        PowerShellInvocationExpressionSyntax invocation => Expression(invocation.Target is PowerShellIndexExpressionSyntax generic ? generic.Target : invocation.Target) + Arguments(invocation.Arguments),
        PowerShellIndexExpressionSyntax index => Expression(index.Target) + index.OpenBracketToken.Text + Expression(index.Index) + "]",
        PowerShellScriptBlockSyntax block => "{" + Body(block.Statements) + "}",
        PowerShellHashLiteralSyntax hash => "@{" + string.Join("; ", hash.Entries.Select(entry => Expression(entry.Key) + "=" + Expression(entry.Value))) + "}",
        _ => "?" + expression.Kind(),
    };
}
