using Meziantou.Framework.WebPlatform.Infra;

namespace Meziantou.Framework.WebPlatform.Wgsl;

/// <summary>
/// Parses the tokens of a WGSL module into a syntax tree (https://gpuweb.github.io/gpuweb/wgsl/#grammar-recursive-descent):
/// a recursive descent parser of the grammar of the specification, which stops at the first syntax error.
/// </summary>
internal sealed class WgslParser
{
    /// <summary>
    /// The maximum nesting of the brace-enclosed statements (https://gpuweb.github.io/gpuweb/wgsl/#limits), and of the expressions:
    /// the parser recurses.
    /// </summary>
    public const int MaxNesting = 127;

    /// <summary>
    /// The maximum depth of the tree of an expression: the chains of binary operators, indexes and members are not nested, but
    /// the checker and the compiler recurse through them. These recursions are guarded by <see cref="StackGuard"/>; the limit
    /// bounds the number of stacks they use.
    /// </summary>
    public const int MaxExpressionDepth = 1024;

    internal static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    {
        "alias", "break", "case", "const", "const_assert", "continue", "continuing", "default", "diagnostic", "discard", "else", "enable",
        "false", "fn", "for", "if", "let", "loop", "override", "requires", "return", "struct", "switch", "true", "var", "while",
    };

    internal static readonly HashSet<string> ReservedWords = new(StringComparer.Ordinal)
    {
        "NULL", "Self", "abstract", "active", "alignas", "alignof", "as", "asm", "asm_fragment", "async", "attribute", "auto", "await",
        "become", "cast", "catch", "class", "co_await", "co_return", "co_yield", "coherent", "column_major", "common", "compile",
        "compile_fragment", "concept", "const_cast", "consteval", "constexpr", "constinit", "crate", "debugger", "decltype", "delete",
        "demote", "demote_to_helper", "do", "dynamic_cast", "enum", "explicit", "export", "extends", "extern", "external", "fallthrough",
        "filter", "final", "finally", "friend", "from", "fxgroup", "get", "goto", "groupshared", "highp", "impl", "implements", "import",
        "inline", "instanceof", "interface", "layout", "lowp", "macro", "macro_rules", "match", "mediump", "meta", "mod", "module", "move",
        "mut", "mutable", "namespace", "new", "nil", "noexcept", "noinline", "nointerpolation", "non_coherent", "noncoherent",
        "noperspective", "null", "nullptr", "of", "operator", "package", "packoffset", "partition", "pass", "patch", "pixelfragment",
        "precise", "precision", "premerge", "priv", "protected", "pub", "public", "readonly", "ref", "regardless", "register",
        "reinterpret_cast", "require", "resource", "restrict", "self", "set", "shared", "sizeof", "smooth", "snorm", "static",
        "static_assert", "static_cast", "std", "subroutine", "super", "target", "template", "this", "thread_local", "throw", "trait",
        "try", "type", "typedef", "typeid", "typename", "typeof", "union", "unless", "unorm", "unsafe", "unsized", "use", "using",
        "varying", "virtual", "volatile", "wgsl", "where", "with", "writeonly", "yield",
    };

    private readonly List<WgslToken> _tokens;
    private readonly WgslDiagnostics _diagnostics;
    private int _position;
    private readonly Stack<bool> _nestingKinds = new();
    private int _statementNesting;
    private int _expressionNesting;

    private WgslParser(List<WgslToken> tokens, WgslDiagnostics diagnostics)
    {
        _tokens = tokens;
        _diagnostics = diagnostics;
    }

    /// <summary>Parses a module; throws <see cref="WgslCompileException"/> at the first error (reported in the diagnostics).</summary>
    public static WgslTranslationUnit Parse(string source, WgslDiagnostics diagnostics)
    {
        if (source.Length > WgslLexer.MaxSourceLength)
        {
            diagnostics.Fail(0, 0, "the shader source is too long");
        }

        var tokens = WgslLexer.Tokenize(source, diagnostics);
        return new WgslParser(tokens, diagnostics).ParseTranslationUnit();
    }

    private WgslToken Current => _tokens[_position];

    private WgslToken Peek(int offset = 1) => _tokens[Math.Min(_position + offset, _tokens.Count - 1)];

    private int PreviousEnd => _position == 0 ? 0 : _tokens[_position - 1].Offset + _tokens[_position - 1].Length;

    private WgslToken Advance()
    {
        var token = _tokens[_position];
        if (_position < _tokens.Count - 1)
        {
            _position++;
        }

        return token;
    }

    private bool Accept(string punctuator)
    {
        if (Current.Is(punctuator))
        {
            Advance();
            return true;
        }

        return false;
    }

    private bool AcceptKeyword(string keyword)
    {
        if (Current.IsIdentifier(keyword))
        {
            Advance();
            return true;
        }

        return false;
    }

    private WgslToken Expect(string punctuator)
    {
        if (!Current.Is(punctuator))
        {
            Fail($"expected '{punctuator}'");
        }

        return Advance();
    }

    private void ExpectKeyword(string keyword)
    {
        if (!Current.IsIdentifier(keyword))
        {
            Fail($"expected '{keyword}'");
        }

        Advance();
    }

    [System.Diagnostics.CodeAnalysis.DoesNotReturn]
    private void Fail(string message)
    {
        var token = Current;
        var found = token.Kind == WgslTokenKind.EndOfFile ? "end of file" : $"'{token.Text}'";
        _diagnostics.Fail(token, $"{message}, found {found}");
    }

    /// <summary>Reads an identifier that is not a keyword or a reserved word (https://gpuweb.github.io/gpuweb/wgsl/#identifiers).</summary>
    private WgslToken ExpectIdentifier()
    {
        var token = Current;
        if (token.Kind != WgslTokenKind.Identifier)
        {
            Fail("expected an identifier");
        }

        if (Keywords.Contains(token.Text) || ReservedWords.Contains(token.Text))
        {
            _diagnostics.Fail(token, $"'{token.Text}' is a reserved word and cannot be used as an identifier");
        }

        if (token.Text.StartsWith("__", StringComparison.Ordinal))
        {
            _diagnostics.Fail(token, $"identifiers must not start with two underscores: '{token.Text}'");
        }

        return Advance();
    }

    /// <summary>Reads a context-dependent name (attribute names, built-in values, ...): any identifier.</summary>
    private WgslToken ExpectName()
    {
        if (Current.Kind != WgslTokenKind.Identifier)
        {
            Fail("expected a name");
        }

        return Advance();
    }

    // The statements and the expressions have their own limits: the statements nested in 127 braces contain expressions
    private void Enter(bool statement = false)
    {
        _nestingKinds.Push(statement);
        if (statement ? ++_statementNesting > MaxNesting : ++_expressionNesting > MaxNesting)
        {
            _diagnostics.Fail(Current, statement ? "the nesting of the statements is too deep" : "the nesting of the expressions is too deep");
        }
    }

    private void Leave()
    {
        if (_nestingKinds.Pop())
        {
            _statementNesting--;
        }
        else
        {
            _expressionNesting--;
        }
    }

    // ---- Module

    private WgslTranslationUnit ParseTranslationUnit()
    {
        var unit = new WgslTranslationUnit();

        // The directives come first
        while (true)
        {
            if (Current.IsIdentifier("enable"))
            {
                Advance();
                ParseNameList(unit.Enables);
                continue;
            }

            if (Current.IsIdentifier("requires"))
            {
                Advance();
                ParseNameList(unit.Requires);
                continue;
            }

            if (Current.IsIdentifier("diagnostic"))
            {
                var start = Current.Offset;
                Advance();
                var control = ParseDiagnosticControl(start);
                Expect(";");
                unit.Diagnostics.Add(control);
                continue;
            }

            break;
        }

        while (Current.Kind != WgslTokenKind.EndOfFile)
        {
            if (Accept(";"))
                continue;

            if (Current.IsIdentifier("enable") || Current.IsIdentifier("requires") || (Current.IsIdentifier("diagnostic") && !Peek().Is("(") && Peek().Kind != WgslTokenKind.Identifier))
            {
                _diagnostics.Fail(Current, "directives must come before the declarations");
            }

            if (Current.IsIdentifier("diagnostic") && Peek().Is("("))
            {
                _diagnostics.Fail(Current, "directives must come before the declarations");
            }

            if (Current.IsIdentifier("const_assert"))
            {
                unit.ConstAsserts.Add(ParseConstAssert());
                Expect(";");
                continue;
            }

            var declaration = ParseGlobalDeclaration();
            declaration.IsModuleScope = true;
            unit.Declarations.Add(declaration);
        }

        return unit;
    }

    private void ParseNameList(List<WgslToken> names)
    {
        names.Add(ExpectName());
        while (Accept(","))
        {
            if (Current.Is(";"))
                break;

            names.Add(ExpectName());
        }

        Expect(";");
    }

    private WgslDiagnosticControl ParseDiagnosticControl(int start)
    {
        Expect("(");
        var severityToken = ExpectName();
        var severity = severityToken.Text switch
        {
            "error" => WgslSeverity.Error,
            "warning" => WgslSeverity.Warning,
            "info" => WgslSeverity.Info,
            "off" => WgslSeverity.Off,
            _ => throw FailAt(severityToken, $"invalid diagnostic severity '{severityToken.Text}'"),
        };

        Expect(",");
        var rule = ExpectName().Text;
        if (Accept("."))
        {
            rule += "." + ExpectName().Text;
        }

        Accept(",");
        Expect(")");
        return new WgslDiagnosticControl(severity, rule, start, PreviousEnd - start);
    }

    private WgslCompileException FailAt(WgslToken token, string message)
    {
        _diagnostics.Fail(token, message);
        return new WgslCompileException(message);
    }

    private WgslDeclaration ParseGlobalDeclaration()
    {
        var start = Current.Offset;
        var attributes = ParseAttributes();
        var token = Current;
        switch (token.Text)
        {
            case "var" when token.Kind == WgslTokenKind.Identifier:
            {
                var declaration = ParseVariableDeclaration(attributes, start);
                Expect(";");
                return declaration;
            }

            case "override" when token.Kind == WgslTokenKind.Identifier:
            {
                Advance();
                var declaration = ParseValueDeclarationRest(WgslValueKind.Override, attributes, start, initializerRequired: false);
                Expect(";");
                return declaration;
            }

            case "const" when token.Kind == WgslTokenKind.Identifier:
            {
                NoAttributes(attributes);
                Advance();
                var declaration = ParseValueDeclarationRest(WgslValueKind.Const, attributes, start, initializerRequired: true);
                Expect(";");
                return declaration;
            }

            case "alias" when token.Kind == WgslTokenKind.Identifier:
            {
                NoAttributes(attributes);
                Advance();
                var name = ExpectIdentifier();
                Expect("=");
                var type = ParseTypeSpecifier();
                Expect(";");
                var alias = new WgslAliasDeclaration { Name = name.Text, NameOffset = name.Offset, TypeExpression = type };
                alias.SetSpan(start, PreviousEnd);
                return alias;
            }

            case "struct" when token.Kind == WgslTokenKind.Identifier:
                NoAttributes(attributes);
                return ParseStruct(start);

            case "fn" when token.Kind == WgslTokenKind.Identifier:
                return ParseFunction(attributes, start);

            default:
                Fail("expected a declaration");
                return null;
        }
    }

    private void NoAttributes(List<WgslAttribute> attributes)
    {
        if (attributes.Count > 0)
        {
            _diagnostics.Fail(attributes[0].Offset, attributes[0].Length, $"the attribute '{attributes[0].Name}' is not valid here");
        }
    }

    private List<WgslAttribute> ParseAttributes()
    {
        var attributes = new List<WgslAttribute>();
        HashSet<string>? diagnosticRules = null;
        while (Current.Is("@"))
        {
            var start = Current.Offset;
            Advance();

            // The name of an attribute is a context-dependent name, or a keyword (e.g. @const, @diagnostic)
            var name = ExpectName();
            var attribute = new WgslAttribute { Name = name.Text };
            if (name.Text == "diagnostic")
            {
                var control = ParseDiagnosticControl(start);

                // The diagnostic attributes of a syntactic form must have different rules
                diagnosticRules ??= new HashSet<string>(StringComparer.Ordinal);
                if (!diagnosticRules.Add(control.Rule))
                {
                    _diagnostics.Fail(control.Offset, control.Length, $"duplicate diagnostic attributes for the rule '{control.Rule}'");
                }

                // The diagnostic control is represented by two identifier arguments
                attribute.Arguments.Add(new WgslIdentifierExpression { Name = control.Severity.ToString().ToLowerInvariant(), Offset = control.Offset, Length = control.Length });
                attribute.Arguments.Add(new WgslIdentifierExpression { Name = control.Rule, Offset = control.Offset, Length = control.Length });
            }
            else if (Accept("("))
            {
                // The attributes without arguments do not take parentheses (https://gpuweb.github.io/gpuweb/wgsl/#attributes)
                if (name.Text is "compute" or "vertex" or "fragment" or "const" or "invariant" or "must_use")
                {
                    _diagnostics.Fail(start, PreviousEnd - start, $"the attribute '@{name.Text}' does not take arguments");
                }

                while (!Current.Is(")"))
                {
                    attribute.Arguments.Add(ParseExpression());
                    if (!Accept(","))
                        break;
                }

                Expect(")");
            }

            attribute.SetSpan(start, PreviousEnd);
            attributes.Add(attribute);
        }

        return attributes;
    }

    private WgslVariableDeclaration ParseVariableDeclaration(List<WgslAttribute> attributes, int start)
    {
        ExpectKeyword("var");
        List<WgslExpression>? template = null;
        if (Current.Kind == WgslTokenKind.TemplateArgsStart)
        {
            template = ParseTemplateList();
        }

        var name = ExpectIdentifier();
        WgslExpression? type = null;
        if (Accept(":"))
        {
            type = ParseTypeSpecifier();
        }

        WgslExpression? initializer = null;
        if (Accept("="))
        {
            initializer = ParseExpression();
        }

        var declaration = new WgslVariableDeclaration
        {
            Name = name.Text,
            NameOffset = name.Offset,
            Attributes = attributes,
            Template = template,
            TypeExpression = type,
            Initializer = initializer,
        };
        declaration.SetSpan(start, PreviousEnd);
        return declaration;
    }

    private WgslValueDeclaration ParseValueDeclarationRest(WgslValueKind kind, List<WgslAttribute> attributes, int start, bool initializerRequired)
    {
        var name = ExpectIdentifier();
        WgslExpression? type = null;
        if (Accept(":"))
        {
            type = ParseTypeSpecifier();
        }

        WgslExpression? initializer = null;
        if (initializerRequired)
        {
            Expect("=");
            initializer = ParseExpression();
        }
        else if (Accept("="))
        {
            initializer = ParseExpression();
        }

        var declaration = new WgslValueDeclaration
        {
            Name = name.Text,
            NameOffset = name.Offset,
            Attributes = attributes,
            Kind = kind,
            TypeExpression = type,
            Initializer = initializer,
        };
        declaration.SetSpan(start, PreviousEnd);
        return declaration;
    }

    private WgslStructDeclaration ParseStruct(int start)
    {
        ExpectKeyword("struct");
        var name = ExpectIdentifier();
        var declaration = new WgslStructDeclaration { Name = name.Text, NameOffset = name.Offset };
        Expect("{");
        while (!Current.Is("}"))
        {
            var memberStart = Current.Offset;
            var attributes = ParseAttributes();
            var memberName = ExpectName();
            if (Keywords.Contains(memberName.Text) || ReservedWords.Contains(memberName.Text) || memberName.Text.StartsWith("__", StringComparison.Ordinal))
            {
                _diagnostics.Fail(memberName, $"'{memberName.Text}' cannot be used as a member name");
            }

            Expect(":");
            var type = ParseTypeSpecifier();
            var member = new WgslStructMemberDeclaration { Name = memberName.Text, Attributes = attributes, TypeExpression = type };
            member.SetSpan(memberStart, PreviousEnd);
            declaration.Members.Add(member);
            if (!Accept(","))
                break;
        }

        Expect("}");
        if (declaration.Members.Count == 0)
        {
            _diagnostics.Fail(name, "a structure must have at least one member");
        }

        declaration.SetSpan(start, PreviousEnd);
        return declaration;
    }

    private WgslFunctionDeclaration ParseFunction(List<WgslAttribute> attributes, int start)
    {
        ExpectKeyword("fn");
        var name = ExpectIdentifier();
        Expect("(");
        var parameters = new List<WgslValueDeclaration>();
        var parameterAttributes = new List<List<WgslAttribute>>();
        while (!Current.Is(")"))
        {
            var parameterStart = Current.Offset;
            var attributesOfParameter = ParseAttributes();
            var parameterName = ExpectIdentifier();
            Expect(":");
            var type = ParseTypeSpecifier();
            var parameter = new WgslValueDeclaration { Name = parameterName.Text, NameOffset = parameterName.Offset, Kind = WgslValueKind.Parameter, TypeExpression = type, Attributes = attributesOfParameter };
            parameter.SetSpan(parameterStart, PreviousEnd);
            parameters.Add(parameter);
            parameterAttributes.Add(attributesOfParameter);
            if (!Accept(","))
                break;
        }

        Expect(")");
        WgslExpression? returnType = null;
        var returnAttributes = new List<WgslAttribute>();
        if (Accept("->"))
        {
            returnAttributes = ParseAttributes();
            returnType = ParseTypeSpecifier();
        }

        var body = ParseCompoundStatement(ParseAttributes());
        var function = new WgslFunctionDeclaration
        {
            Name = name.Text,
            NameOffset = name.Offset,
            Attributes = attributes,
            ReturnTypeExpression = returnType,
            ReturnAttributes = returnAttributes,
            Body = body,
        };
        function.Parameters.AddRange(parameters);
        function.ParameterAttributes.AddRange(parameterAttributes);
        function.SetSpan(start, PreviousEnd);
        return function;
    }

    /// <summary>A type specifier: an identifier with an optional template list.</summary>
    private WgslIdentifierExpression ParseTypeSpecifier()
    {
        var start = Current.Offset;
        var name = ExpectIdentifier();
        List<WgslExpression>? template = null;
        if (Current.Kind == WgslTokenKind.TemplateArgsStart)
        {
            template = ParseTemplateList();
        }

        var identifier = new WgslIdentifierExpression { Name = name.Text, TemplateArguments = template };
        identifier.SetSpan(start, PreviousEnd);
        if (template is not null)
        {
            SetDepth(identifier, GetMaxDepth(template, 0));
        }

        return identifier;
    }

    /// <summary>Sets the depth of an expression from the depth of its deepest operand, and fails when the expression is too deep.</summary>
    private void SetDepth(WgslExpression expression, int operandDepth)
    {
        expression.Depth = operandDepth + 1;
        if (expression.Depth > MaxExpressionDepth)
        {
            _diagnostics.Fail(expression.Offset, expression.Length, "the expression is too deep");
        }
    }

    private static int GetMaxDepth(List<WgslExpression> expressions, int depth)
    {
        foreach (var expression in expressions)
        {
            depth = Math.Max(depth, expression.Depth);
        }

        return depth;
    }

    private List<WgslExpression> ParseTemplateList()
    {
        Advance(); // _template_args_start
        var arguments = new List<WgslExpression>();
        Enter();
        do
        {
            if (Current.Kind == WgslTokenKind.TemplateArgsEnd)
                break;

            arguments.Add(ParseExpression());
        }
        while (Accept(","));
        Leave();

        if (Current.Kind != WgslTokenKind.TemplateArgsEnd)
        {
            Fail("expected '>' to end the template list");
        }

        Advance();
        if (arguments.Count == 0)
        {
            _diagnostics.Fail(_tokens[_position - 1], "a template list must not be empty");
        }

        return arguments;
    }

    // ---- Statements

    private WgslCompoundStatement ParseCompoundStatement(List<WgslAttribute> attributes)
    {
        var start = attributes.Count > 0 ? attributes[0].Offset : Current.Offset;
        Expect("{");
        var compound = new WgslCompoundStatement { Attributes = attributes };
        Enter(statement: true);
        while (!Current.Is("}"))
        {
            if (Current.Kind == WgslTokenKind.EndOfFile)
            {
                Fail("expected '}'");
            }

            if (ParseStatement() is { } statement)
            {
                compound.Statements.Add(statement);
            }
        }

        Leave();
        Expect("}");
        compound.SetSpan(start, PreviousEnd);
        return compound;
    }

    private WgslStatement? ParseStatementOnNewStack() => StackGuard.RunOnNewStack(() => ParseStatement());

    private WgslStatement? ParseStatement()
    {
        if (!StackGuard.HasSufficientStack)
            return ParseStatementOnNewStack();

        var start = Current.Offset;
        if (Accept(";"))
            return null;

        var attributes = ParseAttributes();
        var token = Current;
        if (token.Kind == WgslTokenKind.Identifier)
        {
            switch (token.Text)
            {
                case "if":
                    return ParseIf(attributes, start);
                case "switch":
                    return ParseSwitch(attributes, start);
                case "loop":
                    return ParseLoop(attributes, start);
                case "for":
                    return ParseFor(attributes, start);
                case "while":
                {
                    Advance();
                    var condition = ParseExpression();
                    var body = ParseCompoundStatement(ParseAttributes());
                    var statement = new WgslWhileStatement { Attributes = attributes, Condition = condition, Body = body };
                    statement.SetSpan(start, PreviousEnd);
                    return statement;
                }
            }
        }

        if (token.Is("{"))
            return ParseCompoundStatement(attributes);

        NoAttributes(attributes);
        var simple = ParseSimpleStatement(start);
        Expect(";");
        return simple;
    }

    /// <summary>The statements that end with a semicolon.</summary>
    private WgslStatement ParseSimpleStatement(int start)
    {
        var token = Current;
        WgslStatement statement;
        if (token.Kind == WgslTokenKind.Identifier)
        {
            switch (token.Text)
            {
                case "return":
                    Advance();
                    statement = new WgslReturnStatement { Value = Current.Is(";") ? null : ParseExpression() };
                    statement.SetSpan(start, PreviousEnd);
                    return statement;

                case "break":
                    Advance();
                    if (Current.IsIdentifier("if"))
                    {
                        _diagnostics.Fail(Current, "'break if' is only allowed at the end of a continuing block");
                    }

                    statement = new WgslBreakStatement();
                    statement.SetSpan(start, PreviousEnd);
                    return statement;

                case "continue":
                    Advance();
                    statement = new WgslContinueStatement();
                    statement.SetSpan(start, PreviousEnd);
                    return statement;

                case "discard":
                    Advance();
                    statement = new WgslDiscardStatement();
                    statement.SetSpan(start, PreviousEnd);
                    return statement;

                case "const_assert":
                    return ParseConstAssert();
            }
        }

        return ParseForInitOrUpdate(start, allowDeclaration: true);
    }

    private WgslConstAssertStatement ParseConstAssert()
    {
        var start = Current.Offset;
        ExpectKeyword("const_assert");
        var condition = ParseExpression();
        var statement = new WgslConstAssertStatement { Condition = condition };
        statement.SetSpan(start, PreviousEnd);
        return statement;
    }

    /// <summary>A declaration, an assignment, an increment or a function call (the statements allowed in a <c>for</c> header).</summary>
    private WgslStatement ParseForInitOrUpdate(int start, bool allowDeclaration)
    {
        var token = Current;
        WgslStatement statement;
        if (token.Kind == WgslTokenKind.Identifier && allowDeclaration)
        {
            switch (token.Text)
            {
                case "var":
                    statement = new WgslDeclarationStatement { Declaration = ParseVariableDeclaration([], start) };
                    statement.SetSpan(start, PreviousEnd);
                    return statement;

                case "let":
                    Advance();
                    statement = new WgslDeclarationStatement { Declaration = ParseValueDeclarationRest(WgslValueKind.Let, [], start, initializerRequired: true) };
                    statement.SetSpan(start, PreviousEnd);
                    return statement;

                case "const":
                    Advance();
                    statement = new WgslDeclarationStatement { Declaration = ParseValueDeclarationRest(WgslValueKind.Const, [], start, initializerRequired: true) };
                    statement.SetSpan(start, PreviousEnd);
                    return statement;
            }
        }

        // A phony assignment
        if (token.Is("_"))
        {
            Advance();
            Expect("=");
            var value = ParseExpression();
            statement = new WgslAssignmentStatement { Target = null, Value = value };
            statement.SetSpan(start, PreviousEnd);
            return statement;
        }

        // A function call: an identifier with an optional template list followed by '('
        WgslExpression target;
        if (token.Kind == WgslTokenKind.Identifier && IsCallAhead())
        {
            if (ParsePrimaryExpression() is not WgslCallExpression call)
            {
                Fail("expected a function call");
                return null;
            }

            if (Current.Is(";") || Current.Is(")") || Current.Kind == WgslTokenKind.EndOfFile)
            {
                statement = new WgslCallStatement { Call = call };
                statement.SetSpan(start, PreviousEnd);
                return statement;
            }

            // A call that returns a pointer (bufferView) is the core of the left-hand side of an assignment
            target = ParsePostfix(call, start);
        }
        else
        {
            target = ParseLhsExpression();
        }

        if (Accept("++"))
        {
            statement = new WgslIncrementStatement { Target = target, Increment = true };
        }
        else if (Accept("--"))
        {
            statement = new WgslIncrementStatement { Target = target, Increment = false };
        }
        else if (Accept("="))
        {
            statement = new WgslAssignmentStatement { Target = target, Value = ParseExpression() };
        }
        else if (GetCompoundAssignmentOperator(Current) is { } op)
        {
            Advance();
            statement = new WgslAssignmentStatement { Target = target, Operator = op, Value = ParseExpression() };
        }
        else
        {
            Fail("expected an assignment");
            return null;
        }

        statement.SetSpan(start, PreviousEnd);
        return statement;
    }

    private static string? GetCompoundAssignmentOperator(WgslToken token) => token.Kind != WgslTokenKind.Punctuator ? null : token.Text switch
    {
        "+=" => "+",
        "-=" => "-",
        "*=" => "*",
        "/=" => "/",
        "%=" => "%",
        "&=" => "&",
        "|=" => "|",
        "^=" => "^",
        "<<=" => "<<",
        ">>=" => ">>",
        _ => null,
    };

    /// <summary>Whether the identifier at the current position starts a call: <c>ident template_list? (</c>.</summary>
    private bool IsCallAhead()
    {
        // 'true' and 'false' are literals (keywords), not the name of a function or of a type
        if (Current.Text is "true" or "false")
            return false;

        var offset = 1;
        if (Peek().Kind == WgslTokenKind.TemplateArgsStart)
        {
            var depth = 0;
            for (; _position + offset < _tokens.Count; offset++)
            {
                var kind = Peek(offset).Kind;
                if (kind == WgslTokenKind.TemplateArgsStart)
                {
                    depth++;
                }
                else if (kind == WgslTokenKind.TemplateArgsEnd)
                {
                    depth--;
                    if (depth == 0)
                    {
                        offset++;
                        break;
                    }
                }
                else if (kind == WgslTokenKind.EndOfFile)
                {
                    return false;
                }
            }
        }

        return Peek(offset).Is("(");
    }

    /// <summary>The left-hand side of an assignment (https://gpuweb.github.io/gpuweb/wgsl/#syntax-lhs_expression).</summary>
    private WgslExpression ParseLhsExpression()
    {
        var start = Current.Offset;
        Enter();
        try
        {
            if (Accept("*"))
            {
                var operand = ParseLhsExpression();
                var dereference = new WgslUnaryExpression { Operator = WgslUnaryOperator.Dereference, Operand = operand };
                dereference.SetSpan(start, PreviousEnd);
                SetDepth(dereference, operand.Depth);
                return dereference;
            }

            if (Accept("&"))
            {
                var operand = ParseLhsExpression();
                var addressOf = new WgslUnaryExpression { Operator = WgslUnaryOperator.AddressOf, Operand = operand };
                addressOf.SetSpan(start, PreviousEnd);
                SetDepth(addressOf, operand.Depth);
                return addressOf;
            }

            WgslExpression core;
            if (Accept("("))
            {
                var inner = ParseLhsExpression();
                Expect(")");
                core = new WgslParenthesizedExpression { Inner = inner };
                core.SetSpan(start, PreviousEnd);
                SetDepth(core, inner.Depth);
            }
            else if (Current.Kind == WgslTokenKind.Identifier && IsCallAhead())
            {
                core = ParsePrimaryExpression();
            }
            else
            {
                var name = ExpectIdentifier();
                core = new WgslIdentifierExpression { Name = name.Text };
                core.SetSpan(start, PreviousEnd);
            }

            return ParsePostfix(core, start);
        }
        finally
        {
            Leave();
        }
    }

    private WgslIfStatement ParseIf(List<WgslAttribute> attributes, int start)
    {
        ExpectKeyword("if");
        var condition = ParseExpression();
        var then = ParseCompoundStatement(ParseAttributes());
        WgslStatement? @else = null;
        if (AcceptKeyword("else"))
        {
            var elseStart = Current.Offset;
            if (Current.IsIdentifier("if"))
            {
                Enter(statement: true);
                @else = ParseIf([], elseStart);
                Leave();
            }
            else
            {
                @else = ParseCompoundStatement(ParseAttributes());
            }
        }

        var statement = new WgslIfStatement { Attributes = attributes, Condition = condition, Then = then, Else = @else };
        statement.SetSpan(start, PreviousEnd);
        return statement;
    }

    private WgslSwitchStatement ParseSwitch(List<WgslAttribute> attributes, int start)
    {
        ExpectKeyword("switch");
        var selector = ParseExpression();
        var bodyAttributes = ParseAttributes();
        var statement = new WgslSwitchStatement { Attributes = attributes, Selector = selector, BodyAttributes = bodyAttributes };
        Expect("{");
        while (!Current.Is("}"))
        {
            var clauseStart = Current.Offset;
            var selectors = new List<WgslExpression?>();
            if (AcceptKeyword("case"))
            {
                do
                {
                    if (Current.Is(":") || Current.Is("{") || Current.Is("@"))
                        break;

                    if (AcceptKeyword("default"))
                    {
                        selectors.Add(null);
                    }
                    else
                    {
                        selectors.Add(ParseExpression());
                    }
                }
                while (Accept(","));

                if (selectors.Count == 0)
                {
                    Fail("expected a case selector");
                }
            }
            else if (AcceptKeyword("default"))
            {
                selectors.Add(null);
            }
            else
            {
                Fail("expected 'case' or 'default'");
            }

            Accept(":");
            var body = ParseCompoundStatement(ParseAttributes());
            var clause = new WgslSwitchClause { Body = body };
            clause.Selectors.AddRange(selectors);
            clause.SetSpan(clauseStart, PreviousEnd);
            statement.Clauses.Add(clause);
        }

        Expect("}");
        if (statement.Clauses.Count == 0)
        {
            _diagnostics.Fail(start, PreviousEnd - start, "a switch statement must have at least one clause");
        }

        statement.SetSpan(start, PreviousEnd);
        return statement;
    }

    private WgslLoopStatement ParseLoop(List<WgslAttribute> attributes, int start)
    {
        ExpectKeyword("loop");
        var bodyAttributes = ParseAttributes();
        var bodyStart = Current.Offset;
        Expect("{");
        var body = new WgslCompoundStatement { Attributes = bodyAttributes };
        WgslCompoundStatement? continuing = null;
        WgslExpression? breakIf = null;
        Enter(statement: true);
        while (!Current.Is("}"))
        {
            if (Current.Kind == WgslTokenKind.EndOfFile)
            {
                Fail("expected '}'");
            }

            if (Current.IsIdentifier("continuing"))
            {
                Advance();
                (continuing, breakIf) = ParseContinuing();
                break;
            }

            if (ParseStatement() is { } statement)
            {
                body.Statements.Add(statement);
            }
        }

        Leave();
        Expect("}");
        body.SetSpan(bodyStart, PreviousEnd);
        var loop = new WgslLoopStatement { Attributes = attributes, Body = body, Continuing = continuing, BreakIf = breakIf };
        loop.SetSpan(start, PreviousEnd);
        return loop;
    }

    private (WgslCompoundStatement Continuing, WgslExpression? BreakIf) ParseContinuing()
    {
        var attributes = ParseAttributes();
        var start = Current.Offset;
        Expect("{");
        var continuing = new WgslCompoundStatement { Attributes = attributes };
        WgslExpression? breakIf = null;
        Enter(statement: true);
        while (!Current.Is("}"))
        {
            if (Current.Kind == WgslTokenKind.EndOfFile)
            {
                Fail("expected '}'");
            }

            if (Current.IsIdentifier("break") && Peek().IsIdentifier("if"))
            {
                Advance();
                Advance();
                breakIf = ParseExpression();
                Expect(";");
                if (!Current.Is("}"))
                {
                    Fail("'break if' must be the last statement of the continuing block");
                }

                break;
            }

            if (ParseStatement() is { } statement)
            {
                continuing.Statements.Add(statement);
            }
        }

        Leave();
        Expect("}");
        continuing.SetSpan(start, PreviousEnd);
        return (continuing, breakIf);
    }

    private WgslForStatement ParseFor(List<WgslAttribute> attributes, int start)
    {
        ExpectKeyword("for");
        Expect("(");
        WgslStatement? initializer = null;
        if (!Current.Is(";"))
        {
            initializer = ParseForInitOrUpdate(Current.Offset, allowDeclaration: true);
        }

        Expect(";");
        WgslExpression? condition = null;
        if (!Current.Is(";"))
        {
            condition = ParseExpression();
        }

        Expect(";");
        WgslStatement? update = null;
        if (!Current.Is(")"))
        {
            update = ParseForInitOrUpdate(Current.Offset, allowDeclaration: false);
        }

        Expect(")");
        var body = ParseCompoundStatement(ParseAttributes());
        var statement = new WgslForStatement { Attributes = attributes, Initializer = initializer, Condition = condition, Update = update, Body = body };
        statement.SetSpan(start, PreviousEnd);
        return statement;
    }

    // ---- Expressions (https://gpuweb.github.io/gpuweb/wgsl/#operator-precedence-associativity)

    private WgslExpression ParseExpressionOnNewStack() => StackGuard.RunOnNewStack(() => ParseExpression());

    private WgslExpression ParseExpression()
    {
        if (!StackGuard.HasSufficientStack)
            return ParseExpressionOnNewStack();

        Enter();
        try
        {
            var start = Current.Offset;
            var unary = ParseUnaryExpression();

            // A bitwise expression: a sequence of the same operator, on unary expressions
            if (Current.Kind == WgslTokenKind.Punctuator && Current.Text is "&" or "|" or "^")
            {
                var op = Current.Text;
                var result = unary;
                while (Current.Is(op))
                {
                    Advance();
                    var right = ParseUnaryExpression();
                    result = MakeBinary(GetBinaryOperator(op), result, right, start);
                }

                return result;
            }

            var relational = ParseRelationalExpression(unary, start);
            if (Current.Is("||") || Current.Is("&&"))
            {
                var op = Current.Text;
                var result = relational;
                while (Current.Is(op))
                {
                    Advance();
                    var rightStart = Current.Offset;
                    var right = ParseRelationalExpression(ParseUnaryExpression(), rightStart);
                    result = MakeBinary(op == "||" ? WgslBinaryOperator.LogicalOr : WgslBinaryOperator.LogicalAnd, result, right, start);
                }

                return result;
            }

            return relational;
        }
        finally
        {
            Leave();
        }
    }

    private WgslExpression ParseRelationalExpression(WgslExpression unary, int start)
    {
        var left = ParseShiftExpression(unary, start);
        if (Current.Kind == WgslTokenKind.Punctuator && Current.Text is "<" or ">" or "<=" or ">=" or "==" or "!=")
        {
            var op = Advance().Text;
            var rightStart = Current.Offset;
            var right = ParseShiftExpression(ParseUnaryExpression(), rightStart);
            return MakeBinary(GetBinaryOperator(op), left, right, start);
        }

        return left;
    }

    private WgslExpression ParseShiftExpression(WgslExpression unary, int start)
    {
        if (Current.Kind == WgslTokenKind.Punctuator && Current.Text is "<<" or ">>")
        {
            var op = Advance().Text;
            var right = ParseUnaryExpression();
            return MakeBinary(GetBinaryOperator(op), unary, right, start);
        }

        var left = ParseMultiplicativeExpression(unary, start);
        while (Current.Kind == WgslTokenKind.Punctuator && Current.Text is "+" or "-" or "--")
        {
            // "--" is not a token of an expression (the tokenization is context-aware): "a--b" is "a - -b"
            string op;
            if (Current.Text == "--")
            {
                var token = Current;
                _tokens[_position] = new WgslToken(WgslTokenKind.Punctuator, "-", token.Offset + 1, 1);
                op = "-";
            }
            else
            {
                op = Advance().Text;
            }

            var rightStart = Current.Offset;
            var right = ParseMultiplicativeExpression(ParseUnaryExpression(), rightStart);
            left = MakeBinary(GetBinaryOperator(op), left, right, start);
        }

        return left;
    }

    private WgslExpression ParseMultiplicativeExpression(WgslExpression unary, int start)
    {
        var left = unary;
        while (Current.Kind == WgslTokenKind.Punctuator && Current.Text is "*" or "/" or "%")
        {
            var op = Advance().Text;
            var right = ParseUnaryExpression();
            left = MakeBinary(GetBinaryOperator(op), left, right, start);
        }

        return left;
    }

    private WgslBinaryExpression MakeBinary(WgslBinaryOperator op, WgslExpression left, WgslExpression right, int start)
    {
        var expression = new WgslBinaryExpression { Operator = op, Left = left, Right = right };
        expression.SetSpan(start, PreviousEnd);
        SetDepth(expression, Math.Max(left.Depth, right.Depth));
        return expression;
    }

    private static WgslBinaryOperator GetBinaryOperator(string op) => op switch
    {
        "+" => WgslBinaryOperator.Add,
        "-" => WgslBinaryOperator.Subtract,
        "*" => WgslBinaryOperator.Multiply,
        "/" => WgslBinaryOperator.Divide,
        "%" => WgslBinaryOperator.Remainder,
        "&" => WgslBinaryOperator.And,
        "|" => WgslBinaryOperator.Or,
        "^" => WgslBinaryOperator.Xor,
        "<<" => WgslBinaryOperator.ShiftLeft,
        ">>" => WgslBinaryOperator.ShiftRight,
        "&&" => WgslBinaryOperator.LogicalAnd,
        "||" => WgslBinaryOperator.LogicalOr,
        "==" => WgslBinaryOperator.Equal,
        "!=" => WgslBinaryOperator.NotEqual,
        "<" => WgslBinaryOperator.Less,
        "<=" => WgslBinaryOperator.LessEqual,
        ">" => WgslBinaryOperator.Greater,
        ">=" => WgslBinaryOperator.GreaterEqual,
        _ => throw new ArgumentOutOfRangeException(nameof(op)),
    };

    private WgslExpression ParseUnaryExpression()
    {
        var start = Current.Offset;
        WgslUnaryOperator? op = Current.Kind != WgslTokenKind.Punctuator ? null : Current.Text switch
        {
            "-" => WgslUnaryOperator.Negate,
            "!" => WgslUnaryOperator.LogicalNot,
            "~" => WgslUnaryOperator.BitwiseNot,
            "*" => WgslUnaryOperator.Dereference,
            "&" => WgslUnaryOperator.AddressOf,
            _ => null,
        };

        // "&&" and "--" are read as two unary operators when they start a unary expression
        if (op is null && Current.Kind == WgslTokenKind.Punctuator && Current.Text is "&&" or "--")
        {
            var token = Current;
            var first = token.Text == "&&" ? WgslUnaryOperator.AddressOf : WgslUnaryOperator.Negate;
            _tokens[_position] = new WgslToken(WgslTokenKind.Punctuator, token.Text[..1], token.Offset + 1, 1);
            Enter();
            var inner = ParseUnaryExpression();
            Leave();
            var expression = new WgslUnaryExpression { Operator = first, Operand = inner };
            expression.SetSpan(start, PreviousEnd);
            SetDepth(expression, inner.Depth);
            return expression;
        }

        if (op is { } unaryOperator)
        {
            Advance();
            Enter();
            var operand = ParseUnaryExpression();
            Leave();
            var expression = new WgslUnaryExpression { Operator = unaryOperator, Operand = operand };
            expression.SetSpan(start, PreviousEnd);
            SetDepth(expression, operand.Depth);
            return expression;
        }

        var primary = ParsePrimaryExpression();
        return ParsePostfix(primary, start);
    }

    private WgslExpression ParsePostfix(WgslExpression expression, int start)
    {
        while (true)
        {
            if (Accept("["))
            {
                var index = ParseExpression();
                Expect("]");
                var indexed = new WgslIndexExpression { Base = expression, Index = index };
                indexed.SetSpan(start, PreviousEnd);
                SetDepth(indexed, Math.Max(expression.Depth, index.Depth));
                expression = indexed;
            }
            else if (Accept("."))
            {
                var member = ExpectName();
                var accessed = new WgslMemberExpression { Base = expression, Member = member.Text };
                accessed.SetSpan(start, PreviousEnd);
                SetDepth(accessed, expression.Depth);
                expression = accessed;
            }
            else
            {
                return expression;
            }
        }
    }

    private WgslExpression ParsePrimaryExpression()
    {
        var start = Current.Offset;
        var token = Current;
        switch (token.Kind)
        {
            case WgslTokenKind.IntLiteral or WgslTokenKind.FloatLiteral:
            {
                Advance();
                var literal = new WgslLiteralExpression { Token = token };
                literal.SetSpan(start, PreviousEnd);
                return literal;
            }

            case WgslTokenKind.Identifier when token.Text is "true" or "false":
            {
                Advance();
                var literal = new WgslLiteralExpression { Token = token };
                literal.SetSpan(start, PreviousEnd);
                return literal;
            }

            case WgslTokenKind.Identifier:
            {
                var identifier = ParseTypeSpecifier();
                if (Current.Is("("))
                {
                    var call = new WgslCallExpression { Callee = identifier };
                    Advance();
                    Enter();
                    while (!Current.Is(")"))
                    {
                        call.Arguments.Add(ParseExpression());
                        if (!Accept(","))
                            break;
                    }

                    Leave();
                    Expect(")");
                    call.SetSpan(start, PreviousEnd);
                    SetDepth(call, GetMaxDepth(call.Arguments, identifier.Depth));
                    return call;
                }

                return identifier;
            }

            case WgslTokenKind.Punctuator when token.Text == "(":
            {
                Advance();
                var inner = ParseExpression();
                Expect(")");
                var parenthesized = new WgslParenthesizedExpression { Inner = inner };
                parenthesized.SetSpan(start, PreviousEnd);
                SetDepth(parenthesized, inner.Depth);
                return parenthesized;
            }

            default:
                Fail("expected an expression");
                return null;
        }
    }
}
