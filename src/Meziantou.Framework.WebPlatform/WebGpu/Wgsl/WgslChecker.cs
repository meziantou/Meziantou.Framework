using System.Globalization;
using Meziantou.Framework.WebPlatform.Infra;

namespace Meziantou.Framework.WebPlatform.Wgsl;

/// <summary>
/// Checks a parsed WGSL module (https://gpuweb.github.io/gpuweb/wgsl/#shader-creation-error): resolves the names, computes the
/// types and the values of the const-expressions, and validates the declarations, the statements, the entry points and the
/// uniformity. The first error stops the check.
/// </summary>
internal sealed partial class WgslChecker
{
    private enum ResolveState : byte
    {
        Resolving,
        Resolved,
    }

    private readonly WgslTranslationUnit _unit;
    private readonly WgslDiagnostics _diagnostics;
    private readonly WgslCompileOptions _options;
    private readonly Dictionary<string, WgslDeclaration> _globals = new(StringComparer.Ordinal);
    private readonly Dictionary<WgslDeclaration, ResolveState> _states = [];
    private readonly List<Dictionary<string, WgslDeclaration>> _scopes = [];
    private readonly HashSet<string> _enabled = new(StringComparer.Ordinal);
    private readonly HashSet<string> _languageFeatures = new(StringComparer.Ordinal);
    private readonly Dictionary<int, WgslValueDeclaration> _overrideIds = [];

    /// <summary>
    /// The maximum nesting of the arrays and the structures of a type: the limit of Chromium, more than the minimum of 15 of the
    /// specification (https://gpuweb.github.io/gpuweb/wgsl/#limits).
    /// </summary>
    internal const int MaxTypeNesting = 255;

    /// <summary>The function whose body is checked, or null at module scope.</summary>
    private WgslFunctionDeclaration? _function;

    /// <summary>The depth of the right operands of the short-circuited operators being checked: their const-evaluation errors are ignored.</summary>
    private int _shortCircuitDepth;

    /// <summary>The number of placeholder values created for the short-circuited operands whose evaluation failed.</summary>
    private int _placeholderCount;

    /// <summary>The composite constants converted to another type: all the uses of a constant share the converted value.</summary>
    private readonly Dictionary<(WgslCompositeConst Value, WgslType Type), WgslConst> _convertedConstants = [];

    private WgslChecker(WgslTranslationUnit unit, WgslDiagnostics diagnostics, WgslCompileOptions options)
    {
        _unit = unit;
        _diagnostics = diagnostics;
        _options = options;
    }

    /// <summary>Checks a module; throws <see cref="WgslCompileException"/> at the first error (reported in the diagnostics).</summary>
    public static void Check(WgslTranslationUnit unit, WgslDiagnostics diagnostics, WgslCompileOptions options) => new WgslChecker(unit, diagnostics, options).CheckModule();

    public bool IsEnabled(string extension) => _enabled.Contains(extension);

    private void CheckModule()
    {
        CheckDirectives();

        foreach (var declaration in _unit.Declarations)
        {
            if (!_globals.TryAdd(declaration.Name, declaration))
            {
                _diagnostics.Fail(declaration.NameOffset, declaration.Name.Length, $"redeclaration of '{declaration.Name}'");
            }
        }

        ResolveDeclarations();

        foreach (var assertion in _unit.ConstAsserts)
        {
            CheckConstAssert(assertion);
        }

        foreach (var declaration in _unit.Declarations)
        {
            if (declaration is WgslFunctionDeclaration function)
            {
                CheckFunctionBody(function);
            }
        }

        var functions = SortFunctions();
        foreach (var function in functions)
        {
            ComputeTransitiveUses(function);
            CheckBufferCalls(function);
        }

        foreach (var function in functions)
        {
            if (function.Stage is not null)
            {
                CheckEntryPoint(function);
            }
        }

        // The aliased pointers are valid with the unrestricted_aliasing language feature
        if (!HasLanguageFeature("unrestricted_aliasing"))
        {
            WgslAliasAnalysis.Analyze(functions, _diagnostics);
        }

        WgslUniformity.Analyze(_unit, functions, _diagnostics, HasLanguageFeature("subgroup_uniformity"));
    }

    /// <summary>
    /// Checks the sizes of the buffer views through the function calls (https://gpuweb.github.io/gpuweb/wgsl/#buffer-view-builtin-functions):
    /// a view of a runtime-sized buffer parameter is checked with the fixed-size buffers that the callers pass, and gives the
    /// minimum binding size of the runtime-sized buffer variables. The callees are checked first.
    /// </summary>
    private void CheckBufferCalls(WgslFunctionDeclaration function)
    {
        foreach (var callee in function.Callees)
        {
            foreach (var (variable, size) in callee.BufferViewSizes)
            {
                AddBufferViewSize(function, variable, size);
            }
        }

        foreach (var call in function.BufferCalls)
        {
            switch (call.Target)
            {
                case WgslBuiltinCallTarget { TemplateType: { } viewType } when call.Arguments[0].Type is WgslPointerType { StoreType: WgslBufferType { IsRuntimeSized: true } }:
                    AddBufferRequirement(function, call.Arguments[0], call, viewType);
                    break;

                case WgslFunctionCallTarget { Function: var callee }:
                    foreach (var (parameter, viewCall) in callee.BufferViewRequirements)
                    {
                        var argument = call.Arguments[parameter];
                        if (argument.Type is WgslPointerType { StoreType: WgslBufferType buffer } && buffer.IsRuntimeSized)
                        {
                            AddBufferRequirement(function, argument, viewCall, ((WgslBuiltinCallTarget)viewCall.Target!).TemplateType!);
                        }
                    }

                    if (WgslPartialEvaluation.Check(call, static operand => operand.Constant) is { } error)
                    {
                        _diagnostics.Fail(call.Offset, call.Length, error);
                    }

                    break;
            }
        }
    }

    private static void AddBufferRequirement(WgslFunctionDeclaration function, WgslExpression pointer, WgslCallExpression viewCall, WgslType viewType)
    {
        switch (GetBufferRoot(pointer))
        {
            case WgslValueDeclaration { Kind: WgslValueKind.Parameter } parameter when function.Parameters.IndexOf(parameter) is var index and >= 0:
                function.BufferViewRequirements.Add((index, viewCall));
                break;

            case WgslVariableDeclaration variable:
                AddBufferViewSize(function, variable, WgslLayout.MinTypeSizeOf(viewType));
                break;
        }
    }

    private static void AddBufferViewSize(WgslFunctionDeclaration function, WgslVariableDeclaration variable, long size)
    {
        function.BufferViewSizes[variable] = Math.Max(function.BufferViewSizes.GetValueOrDefault(variable), size);
    }

    /// <summary>The variable or the pointer parameter a buffer pointer comes from.</summary>
    private static WgslDeclaration? GetBufferRoot(WgslExpression expression)
    {
        while (true)
        {
            switch (expression)
            {
                case WgslParenthesizedExpression parenthesized:
                    expression = parenthesized.Inner;
                    break;
                case WgslUnaryExpression { Operator: WgslUnaryOperator.AddressOf } addressOf:
                    var operand = addressOf.Operand;
                    while (operand is WgslParenthesizedExpression inner)
                    {
                        operand = inner.Inner;
                    }

                    if (operand is WgslIdentifierExpression { Resolved: WgslVariableDeclaration variable })
                        return variable;

                    if (operand is not WgslUnaryExpression { Operator: WgslUnaryOperator.Dereference } dereference)
                        return null;

                    expression = dereference.Operand;
                    break;
                case WgslIdentifierExpression { Resolved: WgslValueDeclaration { Kind: WgslValueKind.Parameter } parameter }:
                    return parameter;
                case WgslIdentifierExpression { Resolved: WgslValueDeclaration { Kind: WgslValueKind.Let, Initializer: { } initializer } }:
                    expression = initializer;
                    break;
                default:
                    return null;
            }
        }
    }

    // ---- Directives

    private static readonly HashSet<string> KnownExtensions = new(StringComparer.Ordinal) { "f16", "clip_distances", "dual_source_blending", "primitive_index", "subgroups", "subgroup_size_control", "atomic_vec2u_min_max" };

    private void CheckDirectives()
    {
        foreach (var token in _unit.Enables)
        {
            if (!KnownExtensions.Contains(token.Text))
            {
                _diagnostics.Fail(token, $"unknown extension '{token.Text}'");
            }

            if (!_options.AllowedExtensions.Contains(token.Text))
            {
                _diagnostics.Fail(token, $"the extension '{token.Text}' is not enabled on the device");
            }

            _enabled.Add(token.Text);

            // subgroup_size_control enables subgroups
            if (token.Text == "subgroup_size_control")
            {
                _enabled.Add("subgroups");
            }
        }

        foreach (var token in _unit.Requires)
        {
            if (!_options.LanguageFeatures.Contains(token.Text))
            {
                _diagnostics.Fail(token, $"the language feature '{token.Text}' is not supported");
            }

            _languageFeatures.Add(token.Text);
        }

        var rules = new Dictionary<string, WgslSeverity>(StringComparer.Ordinal);
        foreach (var control in _unit.Diagnostics)
        {
            CheckDiagnosticRule(control.Rule, control.Offset, control.Length);
            if (rules.TryGetValue(control.Rule, out var severity) && severity != control.Severity)
            {
                _diagnostics.Fail(control.Offset, control.Length, $"conflicting diagnostic directives for the rule '{control.Rule}'");
            }

            rules[control.Rule] = control.Severity;
        }
    }

    // An unknown rule of one token is a warning; a rule of two tokens can be from another implementation
    private void CheckDiagnosticRule(string rule, int offset, int length)
    {
        if (rule is not ("derivative_uniformity" or "subgroup_uniformity") && !rule.Contains('.', StringComparison.Ordinal))
        {
            _diagnostics.Add(WgslSeverity.Warning, offset, length, $"unrecognized diagnostic rule '{rule}'");
        }
    }

    // The parser represents a @diagnostic attribute with its severity and its rule as identifier arguments
    private void CheckDiagnosticAttribute(WgslAttribute attribute)
    {
        if (attribute.Arguments is [_, WgslIdentifierExpression rule])
        {
            CheckDiagnosticRule(rule.Name, rule.Offset, rule.Length);
        }
    }

    // ---- Scopes

    private void PushScope() => _scopes.Add(new Dictionary<string, WgslDeclaration>(StringComparer.Ordinal));

    private void PopScope() => _scopes.RemoveAt(_scopes.Count - 1);

    private void Declare(WgslDeclaration declaration)
    {
        var scope = _scopes[^1];
        if (!scope.TryAdd(declaration.Name, declaration))
        {
            _diagnostics.Fail(declaration.NameOffset, declaration.Name.Length, $"redeclaration of '{declaration.Name}'");
        }
    }

    /// <summary>Finds the declaration of a name: the innermost scope, then the module scope (resolving the declaration).</summary>
    private WgslDeclaration? Lookup(string name)
    {
        for (var i = _scopes.Count - 1; i >= 0; i--)
        {
            if (_scopes[i].TryGetValue(name, out var local))
                return local;
        }

        if (_globals.TryGetValue(name, out var global))
        {
            Resolve(global);
            return global;
        }

        return null;
    }

    // ---- Module-scope declarations (resolved on demand: they may be used before they are declared)

    /// <summary>
    /// Resolves the module-scope declarations after the declarations they refer to, found by a depth-first walk with an explicit
    /// stack: a chain of declarations that refer to the next one (e.g. <c>const c0 = c1; const c1 = c2;</c>) does not nest a
    /// resolution per declaration, so the stack of the thread does not limit its length. Reports the first cyclic dependency
    /// (https://gpuweb.github.io/gpuweb/wgsl/#module-scope) as the resolution on demand does.
    /// </summary>
    private void ResolveDeclarations()
    {
        // false while the declaration is on the stack, true once it is resolved
        var visited = new Dictionary<WgslDeclaration, bool>();
        var stack = new Stack<(WgslDeclaration Declaration, List<WgslDeclaration> Dependencies, int Next)>();
        var expressions = new Stack<WgslExpression>();
        foreach (var root in _unit.Declarations)
        {
            if (!visited.TryAdd(root, false))
                continue;

            stack.Push((root, GetDependencies(root, expressions), 0));
            while (stack.TryPop(out var entry))
            {
                if (entry.Next == entry.Dependencies.Count)
                {
                    Resolve(entry.Declaration);
                    visited[entry.Declaration] = true;
                    continue;
                }

                stack.Push(entry with { Next = entry.Next + 1 });
                var dependency = entry.Dependencies[entry.Next];
                if (visited.TryGetValue(dependency, out var resolved))
                {
                    if (!resolved)
                    {
                        _diagnostics.Fail(dependency.NameOffset, dependency.Name.Length, $"cyclic dependency found: '{dependency.Name}'");
                    }

                    continue;
                }

                visited.Add(dependency, false);
                stack.Push((dependency, GetDependencies(dependency, expressions), 0));
            }
        }
    }

    /// <summary>
    /// The module-scope declarations that the resolution of a declaration looks up, in the order of the lookups: the names of its
    /// types, of its initializer and of the arguments of its attributes that are expressions (the names of <c>@builtin</c>,
    /// <c>@interpolate</c> and <c>@diagnostic</c> are not looked up). The body of a function is checked once all are resolved.
    /// </summary>
    private List<WgslDeclaration> GetDependencies(WgslDeclaration declaration, Stack<WgslExpression> expressions)
    {
        var dependencies = new List<WgslDeclaration>();
        switch (declaration)
        {
            case WgslAliasDeclaration alias:
                AddDependencies(alias.TypeExpression);
                break;

            case WgslStructDeclaration structure:
                foreach (var member in structure.Members)
                {
                    AddDependencies(member.TypeExpression);
                    AddAttributeDependencies(member.Attributes, ["location", "blend_src"]);
                }

                // The layout reads @align and @size once the members are resolved
                foreach (var member in structure.Members)
                {
                    AddAttributeDependencies(member.Attributes, ["align", "size"]);
                }

                break;

            case WgslValueDeclaration value:
                if (value.Kind == WgslValueKind.Override)
                {
                    AddAttributeDependencies(value.Attributes, ["id"]);
                }

                AddDependencies(value.TypeExpression);
                AddDependencies(value.Initializer);
                break;

            case WgslVariableDeclaration variable:
                AddAllDependencies(variable.Template);
                AddDependencies(variable.TypeExpression);
                AddAttributeDependencies(variable.Attributes, ["group", "binding"]);
                AddDependencies(variable.Initializer);
                break;

            case WgslFunctionDeclaration function:
                foreach (var parameter in function.Parameters)
                {
                    AddDependencies(parameter.TypeExpression);
                }

                AddDependencies(function.ReturnTypeExpression);
                AddAttributeDependencies(function.Attributes, ["workgroup_size", "subgroup_size"]);
                break;
        }

        return dependencies;

        void AddAttributeDependencies(List<WgslAttribute> attributes, ReadOnlySpan<string> names)
        {
            foreach (var attribute in attributes)
            {
                if (names.Contains(attribute.Name))
                {
                    AddAllDependencies(attribute.Arguments);
                }
            }
        }

        void AddAllDependencies(List<WgslExpression>? roots)
        {
            PushAll(roots);
            AddPushedDependencies();
        }

        void AddDependencies(WgslExpression? root)
        {
            if (root is not null)
            {
                expressions.Push(root);
                AddPushedDependencies();
            }
        }

        // Adds the names of the expressions on the stack, from left to right
        void AddPushedDependencies()
        {
            while (expressions.TryPop(out var expression))
            {
                switch (expression)
                {
                    case WgslIdentifierExpression identifier:
                        AddName(identifier.Name);
                        PushAll(identifier.TemplateArguments);
                        break;

                    case WgslCallExpression call:
                        // The callee is looked up first, then the arguments are checked, then the template arguments of a constructor
                        AddName(call.Callee.Name);
                        PushAll(call.Callee.TemplateArguments);
                        PushAll(call.Arguments);
                        break;

                    case WgslIndexExpression index:
                        expressions.Push(index.Index);
                        expressions.Push(index.Base);
                        break;

                    case WgslMemberExpression member:
                        expressions.Push(member.Base);
                        break;

                    case WgslUnaryExpression unary:
                        expressions.Push(unary.Operand);
                        break;

                    case WgslBinaryExpression binary:
                        expressions.Push(binary.Right);
                        expressions.Push(binary.Left);
                        break;

                    case WgslParenthesizedExpression parenthesized:
                        expressions.Push(parenthesized.Inner);
                        break;
                }
            }
        }

        // Pushes expressions so that they are popped in order
        void PushAll(List<WgslExpression>? children)
        {
            if (children is null)
                return;

            for (var i = children.Count - 1; i >= 0; i--)
            {
                expressions.Push(children[i]);
            }
        }

        void AddName(string name)
        {
            if (_globals.TryGetValue(name, out var dependency))
            {
                dependencies.Add(dependency);
            }
        }
    }

    private void ResolveOnNewStack(WgslDeclaration declaration)
        => StackGuard.RunOnNewStack(() =>
        {
            Resolve(declaration);
            return true;
        });

    private void Resolve(WgslDeclaration declaration)
    {
        if (!StackGuard.HasSufficientStack)
        {
            ResolveOnNewStack(declaration);
            return;
        }

        if (_states.TryGetValue(declaration, out var state))
        {
            if (state == ResolveState.Resolving)
            {
                _diagnostics.Fail(declaration.NameOffset, declaration.Name.Length, $"cyclic dependency found: '{declaration.Name}'");
            }

            return;
        }

        _states[declaration] = ResolveState.Resolving;

        // A module-scope declaration is resolved outside of the function that refers to it
        var savedScopes = _scopes.ToArray();
        var savedFunction = _function;
        _scopes.Clear();
        _function = null;
        try
        {
            switch (declaration)
            {
                case WgslAliasDeclaration alias:
                    alias.Type = ResolveType(alias.TypeExpression);
                    break;
                case WgslStructDeclaration structure:
                    ResolveStruct(structure);
                    break;
                case WgslValueDeclaration { Kind: WgslValueKind.Const } constant:
                    CheckConstDeclaration(constant);
                    break;
                case WgslValueDeclaration { Kind: WgslValueKind.Override } @override:
                    CheckOverrideDeclaration(@override);
                    break;
                case WgslVariableDeclaration variable:
                    CheckModuleVariable(variable);
                    break;
                case WgslFunctionDeclaration function:
                    ResolveFunctionHeader(function);
                    break;
            }
        }
        finally
        {
            _scopes.AddRange(savedScopes);
            _function = savedFunction;
        }

        _states[declaration] = ResolveState.Resolved;
        if (declaration is WgslValueDeclaration { Kind: WgslValueKind.Override } resolvedOverride)
        {
            // The overrides that the initializer uses are resolved first
            _unit.Overrides.Add(resolvedOverride);
        }
    }

    private void ResolveStruct(WgslStructDeclaration declaration)
    {
        var type = new WgslStructType(declaration.Name) { Declaration = declaration };
        var names = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < declaration.Members.Count; i++)
        {
            var memberDeclaration = declaration.Members[i];
            if (!names.Add(memberDeclaration.Name))
            {
                _diagnostics.Fail(memberDeclaration.Offset, memberDeclaration.Length, $"redeclaration of the member '{memberDeclaration.Name}'");
            }

            var memberType = ResolveType(memberDeclaration.TypeExpression);
            CheckTypeNesting(memberDeclaration.TypeExpression, memberType);
            if ((!memberType.IsStorable && memberType is not WgslArrayType) || memberType is WgslBufferType)
            {
                _diagnostics.Fail(memberDeclaration.TypeExpression.Offset, memberDeclaration.TypeExpression.Length, $"the type {memberType.Name} cannot be used as a structure member");
            }

            if (memberType is WgslArrayType { IsRuntimeSized: true } && i != declaration.Members.Count - 1)
            {
                _diagnostics.Fail(memberDeclaration.Offset, memberDeclaration.Length, "a runtime-sized array must be the last member of a structure");
            }

            if (memberType is WgslArrayType { OverrideCount: not null })
            {
                _diagnostics.Fail(memberDeclaration.Offset, memberDeclaration.Length, "an override-sized array cannot be a structure member");
            }

            if (memberType is WgslStructType { HasCreationFixedFootprint: false })
            {
                _diagnostics.Fail(memberDeclaration.Offset, memberDeclaration.Length, "a structure with a runtime-sized array cannot be a member of another structure");
            }

            var member = new WgslStructMember { Name = memberDeclaration.Name, Type = memberType, Index = i, Declaration = memberDeclaration };
            ApplyMemberAttributes(member, memberDeclaration);
            type.AddMember(member);
        }

        WgslLayout.ComputeStructLayout(type, this, _diagnostics);
        declaration.Type = type;
        CheckBlendSourceMembers(declaration, type);
    }

    /// <summary>
    /// A structure with <c>@blend_src</c> has exactly two members with a location: <c>@location(0) @blend_src(0)</c> and
    /// <c>@location(0) @blend_src(1)</c>, of the same type (https://gpuweb.github.io/gpuweb/wgsl/#blend-src-attr).
    /// </summary>
    private void CheckBlendSourceMembers(WgslStructDeclaration declaration, WgslStructType type)
    {
        var withBlendSource = type.Members.FindAll(member => member.BlendSource is not null);
        if (withBlendSource.Count == 0)
            return;

        var withLocation = type.Members.FindAll(member => member.Location is not null);
        if (withBlendSource.Count != 2
            || withLocation.Count != 2
            || !withBlendSource.TrueForAll(member => member.Location == 0)
            || withBlendSource[0].BlendSource == withBlendSource[1].BlendSource
            || withBlendSource[0].BlendSource is not (0 or 1)
            || withBlendSource[1].BlendSource is not (0 or 1)
            || withBlendSource[0].Type != withBlendSource[1].Type)
        {
            _diagnostics.Fail(declaration.NameOffset, declaration.Name.Length, "a structure with @blend_src must have exactly two members with a location: @location(0) @blend_src(0) and @location(0) @blend_src(1), of the same type");
        }
    }

    private void ApplyMemberAttributes(WgslStructMember member, WgslStructMemberDeclaration declaration)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var attribute in declaration.Attributes)
        {
            if (!seen.Add(attribute.Name))
            {
                _diagnostics.Fail(attribute.Offset, attribute.Length, $"duplicate attribute '{attribute.Name}'");
            }

            switch (attribute.Name)
            {
                case "align" or "size":
                    // Applied by the layout
                    ExpectArgumentCount(attribute, 1);
                    break;
                case "location":
                    member.Location = GetNonNegativeIntegerArgument(attribute);
                    break;
                case "builtin":
                    member.Builtin = GetBuiltinArgument(attribute);
                    if (member.Builtin is { } builtinName && !BuiltinValues.ContainsKey(builtinName))
                    {
                        _diagnostics.Fail(attribute.Offset, attribute.Length, $"unknown built-in value '{builtinName}'");
                    }

                    break;
                case "interpolate":
                    member.Interpolation = GetInterpolation(attribute);
                    break;
                case "invariant":
                    ExpectArgumentCount(attribute, 0);
                    member.Invariant = true;
                    break;
                case "blend_src":
                    RequireExtension(attribute, "dual_source_blending");
                    member.BlendSource = GetNonNegativeIntegerArgument(attribute);
                    break;
                default:
                    _diagnostics.Fail(attribute.Offset, attribute.Length, $"the attribute '{attribute.Name}' is not valid on a structure member");
                    break;
            }
        }

        if (member.Invariant && member.Builtin != "position")
        {
            _diagnostics.Fail(declaration.Offset, declaration.Length, "'@invariant' can only be applied to the position built-in value");
        }
    }

    private void RequireExtension(WgslNode node, string extension)
    {
        if (!_enabled.Contains(extension))
        {
            _diagnostics.Fail(node.Offset, node.Length, $"the extension '{extension}' must be enabled");
        }
    }

    private void CheckConstDeclaration(WgslValueDeclaration declaration)
    {
        var initializer = declaration.Initializer!;
        var declaredType = declaration.TypeExpression is { } typeExpression ? ResolveType(typeExpression) : null;
        var type = CheckValueExpression(initializer);
        if (initializer.Constant is null)
        {
            _diagnostics.Fail(initializer.Offset, initializer.Length, "the initializer of a const declaration must be a const-expression");
        }

        if (declaredType is not null)
        {
            ConvertTo(initializer, declaredType);
            type = declaredType;
        }

        if (!type.IsConstructible)
        {
            _diagnostics.Fail(declaration.Offset, declaration.Length, $"the type {type.Name} cannot be used for a const declaration");
        }

        declaration.Type = type;
        declaration.Constant = initializer.Constant;
    }

    private void CheckOverrideDeclaration(WgslValueDeclaration declaration)
    {
        foreach (var attribute in declaration.Attributes)
        {
            if (attribute.Name != "id")
            {
                _diagnostics.Fail(attribute.Offset, attribute.Length, $"the attribute '{attribute.Name}' is not valid on an override declaration");
            }

            var id = GetNonNegativeIntegerArgument(attribute);
            if (id > 65535)
            {
                _diagnostics.Fail(attribute.Offset, attribute.Length, "the override ID must be at most 65535");
            }

            if (!_overrideIds.TryAdd(id, declaration))
            {
                _diagnostics.Fail(attribute.Offset, attribute.Length, $"the override ID {id} is already used by '{_overrideIds[id].Name}'");
            }

            declaration.OverrideId = id;
        }

        var declaredType = declaration.TypeExpression is { } typeExpression ? ResolveType(typeExpression) : null;
        WgslType? type = declaredType;
        if (declaration.Initializer is { } initializer)
        {
            var initializerType = CheckValueExpression(initializer);
            if (initializer.Constant is null && !initializer.IsOverride)
            {
                _diagnostics.Fail(initializer.Offset, initializer.Length, "the initializer of an override declaration must be an override-expression");
            }

            if (declaredType is not null)
            {
                ConvertTo(initializer, declaredType);
            }
            else
            {
                type = Concretize(initializer);
            }

            _ = initializerType;
        }

        if (type is null)
        {
            _diagnostics.Fail(declaration.Offset, declaration.Length, "an override declaration must have a type or an initializer");
        }

        if (type is not WgslScalarType { IsAbstract: false })
        {
            _diagnostics.Fail(declaration.Offset, declaration.Length, $"the type of an override must be a concrete scalar, found {type.Name}");
        }

        declaration.Type = type;
    }

    private void CheckModuleVariable(WgslVariableDeclaration declaration)
    {
        var (addressSpace, accessMode) = GetAddressSpace(declaration);
        var type = declaration.TypeExpression is { } typeExpression ? ResolveType(typeExpression) : null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var attribute in declaration.Attributes)
        {
            if (!seen.Add(attribute.Name))
            {
                _diagnostics.Fail(attribute.Offset, attribute.Length, $"duplicate attribute '{attribute.Name}'");
            }

            switch (attribute.Name)
            {
                case "group":
                    declaration.Group = GetNonNegativeIntegerArgument(attribute);
                    break;
                case "binding":
                    declaration.Binding = GetNonNegativeIntegerArgument(attribute);
                    break;
                default:
                    _diagnostics.Fail(attribute.Offset, attribute.Length, $"the attribute '{attribute.Name}' is not valid on a variable");
                    break;
            }
        }

        if (type is WgslSamplerType or WgslTextureType)
        {
            if (declaration.Template is not null)
            {
                _diagnostics.Fail(declaration.Offset, declaration.Length, "a texture or sampler variable must not have an address space");
            }

            addressSpace = WgslAddressSpace.Handle;
            accessMode = WgslAccessMode.Read;
        }
        else if (declaration.Template is null)
        {
            _diagnostics.Fail(declaration.Offset, declaration.Length, "a module-scope variable must have an address space");
        }
        else if (addressSpace == WgslAddressSpace.Function)
        {
            _diagnostics.Fail(declaration.Offset, declaration.Length, "a module-scope variable cannot be in the function address space");
        }

        if (declaration.Initializer is { } initializer)
        {
            if (addressSpace != WgslAddressSpace.Private)
            {
                _diagnostics.Fail(initializer.Offset, initializer.Length, $"a variable in the {WgslNames.Format(addressSpace)} address space cannot have an initializer");
            }

            CheckValueExpression(initializer);
            if (initializer.Constant is null && !initializer.IsOverride)
            {
                _diagnostics.Fail(initializer.Offset, initializer.Length, "the initializer of a module-scope variable must be an override-expression");
            }

            if (type is not null)
            {
                ConvertTo(initializer, type);
            }
            else
            {
                type = Concretize(initializer);
            }
        }

        if (type is null)
        {
            _diagnostics.Fail(declaration.Offset, declaration.Length, "a variable must have a type or an initializer");
        }

        CheckVariableType(declaration, addressSpace, type, ref accessMode);
        var isResource = addressSpace is WgslAddressSpace.Uniform or WgslAddressSpace.Storage or WgslAddressSpace.Handle;
        if (isResource && (declaration.Group < 0 || declaration.Binding < 0))
        {
            _diagnostics.Fail(declaration.Offset, declaration.Length, "a resource variable must have the @group and @binding attributes");
        }

        if (!isResource && (declaration.Group >= 0 || declaration.Binding >= 0))
        {
            _diagnostics.Fail(declaration.Offset, declaration.Length, "only the resource variables can have the @group and @binding attributes");
        }

        declaration.AddressSpace = addressSpace;
        declaration.AccessMode = accessMode;
        declaration.StoreType = type;
    }

    private (WgslAddressSpace AddressSpace, WgslAccessMode AccessMode) GetAddressSpace(WgslVariableDeclaration declaration)
    {
        if (declaration.Template is not { } template)
            return (declaration.IsModuleScope ? WgslAddressSpace.Handle : WgslAddressSpace.Function, WgslAccessMode.ReadWrite);

        if (template.Count > 2)
        {
            _diagnostics.Fail(declaration.Offset, declaration.Length, "too many template arguments for 'var'");
        }

        var addressSpaceName = GetEnumerantName(template[0]);
        if (WgslNames.ParseAddressSpace(addressSpaceName) is not { } addressSpace || (addressSpace == WgslAddressSpace.Immediate && !IsImmediateAddressSpaceEnabled))
        {
            _diagnostics.Fail(template[0].Offset, template[0].Length, $"unknown address space '{addressSpaceName}'");
            return default;
        }

        if (template.Count == 2)
        {
            if (addressSpace != WgslAddressSpace.Storage)
            {
                _diagnostics.Fail(template[1].Offset, template[1].Length, "only the storage address space has an access mode");
            }

            var accessName = GetEnumerantName(template[1]);
            if (WgslNames.ParseAccessMode(accessName) is not { } access)
            {
                _diagnostics.Fail(template[1].Offset, template[1].Length, $"unknown access mode '{accessName}'");
                return default;
            }

            if (access == WgslAccessMode.Write)
            {
                _diagnostics.Fail(template[1].Offset, template[1].Length, "the storage address space does not support the write access mode");
            }

            return (addressSpace, access);
        }

        return (addressSpace, DefaultAccessMode(addressSpace));
    }

    /// <summary>The access mode of an address space when none is spelled: read for the buffers and the immediate data.</summary>
    private static WgslAccessMode DefaultAccessMode(WgslAddressSpace addressSpace) => addressSpace is WgslAddressSpace.Uniform or WgslAddressSpace.Storage or WgslAddressSpace.Immediate ? WgslAccessMode.Read : WgslAccessMode.ReadWrite;

    /// <summary>Whether the module can use the immediate address space (https://gpuweb.github.io/gpuweb/wgsl/#language_extension-immediate_address_space).</summary>
    private bool IsImmediateAddressSpaceEnabled => HasLanguageFeature("immediate_address_space");

    /// <summary>
    /// Whether a type can be the store type of the immediate data: a concrete host-shareable constructible type without arrays
    /// (numeric scalars, vectors and matrices, and structures of them).
    /// </summary>
    internal static bool IsImmediateStoreType(WgslType type) => type switch
    {
        WgslScalarType { Kind: WgslScalarKind.I32 or WgslScalarKind.U32 or WgslScalarKind.F32 or WgslScalarKind.F16 } => true,
        WgslVectorType vector => IsImmediateStoreType(vector.Element),
        WgslMatrixType => true,
        WgslStructType structure => structure.IsImmediateStoreType,
        _ => false,
    };

    private void CheckVariableType(WgslVariableDeclaration declaration, WgslAddressSpace addressSpace, WgslType type, ref WgslAccessMode accessMode)
    {
        var span = declaration.TypeExpression ?? (WgslNode)declaration;
        switch (addressSpace)
        {
            case WgslAddressSpace.Function or WgslAddressSpace.Private:
                if (!type.IsConstructible)
                {
                    _diagnostics.Fail(span.Offset, span.Length, $"the type {type.Name} cannot be stored in the {WgslNames.Format(addressSpace)} address space");
                }

                break;
            case WgslAddressSpace.Workgroup:
                if (!type.IsStorable || !type.HasFixedFootprint)
                {
                    _diagnostics.Fail(span.Offset, span.Length, $"the type {type.Name} cannot be stored in the workgroup address space");
                }

                break;
            case WgslAddressSpace.Uniform:
                // A fixed-size buffer, whose size is a const-expression, can be a uniform buffer (https://gpuweb.github.io/gpuweb/wgsl/#buffer-types)
                if ((!type.IsHostShareable || !type.IsConstructible) && type is not WgslBufferType { Size: not null })
                {
                    _diagnostics.Fail(span.Offset, span.Length, $"the type {type.Name} cannot be used in the uniform address space");
                }

                WgslLayout.CheckUniformLayout(type, span, _diagnostics, HasLanguageFeature("uniform_buffer_standard_layout"));
                break;
            case WgslAddressSpace.Storage:
                // An array sized by an override has a fixed footprint: only the workgroup variables can have one
                if (!type.IsHostShareable || ContainsOverrideSizedArray(type))
                {
                    _diagnostics.Fail(span.Offset, span.Length, $"the type {type.Name} cannot be used in the storage address space");
                }

                if (accessMode == WgslAccessMode.Read && ContainsAtomic(type))
                {
                    _diagnostics.Fail(span.Offset, span.Length, "atomic types require the read_write access mode");
                }

                WgslLayout.CheckStorageLayout(type, span, _diagnostics);
                break;
            case WgslAddressSpace.Immediate:
                if (!IsImmediateStoreType(type))
                {
                    _diagnostics.Fail(span.Offset, span.Length, $"the type {type.Name} cannot be used in the immediate address space");
                }

                WgslLayout.CheckStorageLayout(type, span, _diagnostics);
                break;
            case WgslAddressSpace.Handle:
                if (type is not (WgslSamplerType or WgslTextureType))
                {
                    _diagnostics.Fail(span.Offset, span.Length, $"the type {type.Name} cannot be used in the handle address space");
                }

                break;
        }

        if (addressSpace is WgslAddressSpace.Function or WgslAddressSpace.Private or WgslAddressSpace.Uniform && ContainsAtomic(type))
        {
            _diagnostics.Fail(span.Offset, span.Length, $"atomic types cannot be used in the {WgslNames.Format(addressSpace)} address space");
        }
    }

    internal static bool ContainsOverrideSizedArray(WgslType type) => type switch
    {
        WgslBufferType buffer => buffer.OverrideSize is not null,
        WgslArrayType array => array.OverrideCount is not null || ContainsOverrideSizedArray(array.Element),
        WgslStructType structure => structure.ContainsOverrideSizedArray,
        _ => false,
    };

    private static bool ContainsRuntimeSizedArray(WgslType type) => type switch
    {
        WgslArrayType array => array.IsRuntimeSized,
        WgslStructType structure => structure.Members.Count > 0 && ContainsRuntimeSizedArray(structure.Members[^1].Type),
        _ => false,
    };

    internal static bool ContainsAtomic(WgslType type) => type switch
    {
        WgslAtomicType => true,
        WgslArrayType array => ContainsAtomic(array.Element),
        WgslStructType structure => structure.ContainsAtomic,
        _ => false,
    };

    private void ResolveFunctionHeader(WgslFunctionDeclaration function)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var parameter in function.Parameters)
        {
            if (!names.Add(parameter.Name))
            {
                _diagnostics.Fail(parameter.NameOffset, parameter.Name.Length, $"redeclaration of the parameter '{parameter.Name}'");
            }

            var type = ResolveType(parameter.TypeExpression!);
            CheckParameterType(parameter, type);
            parameter.Type = type;
        }

        if (function.ReturnTypeExpression is { } returnTypeExpression)
        {
            var returnType = ResolveType(returnTypeExpression);
            if (!returnType.IsConstructible)
            {
                _diagnostics.Fail(returnTypeExpression.Offset, returnTypeExpression.Length, $"the type {returnType.Name} cannot be returned by a function");
            }

            function.ReturnType = returnType;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var attribute in function.Attributes)
        {
            if (!seen.Add(attribute.Name) && attribute.Name != "diagnostic")
            {
                _diagnostics.Fail(attribute.Offset, attribute.Length, $"duplicate attribute '{attribute.Name}'");
            }

            switch (attribute.Name)
            {
                case "vertex" or "fragment" or "compute":
                    ExpectArgumentCount(attribute, 0);
                    if (function.Stage is not null)
                    {
                        _diagnostics.Fail(attribute.Offset, attribute.Length, "a function can only have one shader stage attribute");
                    }

                    function.Stage = attribute.Name switch
                    {
                        "vertex" => WgslShaderStage.Vertex,
                        "fragment" => WgslShaderStage.Fragment,
                        _ => WgslShaderStage.Compute,
                    };
                    break;
                case "workgroup_size":
                    CheckWorkgroupSize(function, attribute);
                    break;
                case "subgroup_size":
                    CheckSubgroupSize(function, attribute);
                    break;
                case "must_use":
                    ExpectArgumentCount(attribute, 0);
                    if (function.ReturnType is null)
                    {
                        _diagnostics.Fail(attribute.Offset, attribute.Length, "@must_use is only allowed on a function with a return type");
                    }

                    break;
                case "diagnostic":
                    CheckDiagnosticAttribute(attribute);
                    break;
                default:
                    _diagnostics.Fail(attribute.Offset, attribute.Length, $"the attribute '{attribute.Name}' is not valid on a function");
                    break;
            }
        }

        if (function.Stage == WgslShaderStage.Compute && function.WorkgroupSize is null)
        {
            _diagnostics.Fail(function.NameOffset, function.Name.Length, "a compute entry point must have the @workgroup_size attribute");
        }

        if (function.Stage != WgslShaderStage.Compute && function.WorkgroupSize is not null)
        {
            _diagnostics.Fail(function.NameOffset, function.Name.Length, "only a compute entry point can have the @workgroup_size attribute");
        }

        if (function.Stage != WgslShaderStage.Compute && function.SubgroupSize is not null)
        {
            _diagnostics.Fail(function.NameOffset, function.Name.Length, "only a compute entry point can have the @subgroup_size attribute");
        }

        if (function.Stage is null)
        {
            foreach (var parameterAttributes in function.ParameterAttributes)
            {
                if (parameterAttributes.Count > 0)
                {
                    _diagnostics.Fail(parameterAttributes[0].Offset, parameterAttributes[0].Length, "the parameters of a function that is not an entry point cannot have attributes");
                }
            }

            if (function.ReturnAttributes.Count > 0)
            {
                _diagnostics.Fail(function.ReturnAttributes[0].Offset, function.ReturnAttributes[0].Length, "the return type of a function that is not an entry point cannot have attributes");
            }
        }
    }

    private void CheckParameterType(WgslValueDeclaration parameter, WgslType type)
    {
        var span = (WgslNode?)parameter.TypeExpression ?? parameter;
        switch (type)
        {
            case WgslPointerType pointer:
                var unrestricted = HasLanguageFeature("unrestricted_pointer_parameters");
                if (!unrestricted && pointer.AddressSpace is not (WgslAddressSpace.Function or WgslAddressSpace.Private))
                {
                    _diagnostics.Fail(span.Offset, span.Length, $"a pointer parameter cannot point to the {WgslNames.Format(pointer.AddressSpace)} address space");
                }

                break;
            case WgslTextureType or WgslSamplerType:
                break;
            default:
                if (!type.IsConstructible)
                {
                    _diagnostics.Fail(span.Offset, span.Length, $"the type {type.Name} cannot be used as a parameter");
                }

                break;
        }
    }

    private void CheckWorkgroupSize(WgslFunctionDeclaration function, WgslAttribute attribute)
    {
        if (attribute.Arguments.Count is < 1 or > 3)
        {
            _diagnostics.Fail(attribute.Offset, attribute.Length, "@workgroup_size requires 1 to 3 arguments");
        }

        var sizes = new WgslExpression?[3];
        WgslScalarType? common = null;
        for (var i = 0; i < attribute.Arguments.Count; i++)
        {
            var argument = attribute.Arguments[i];
            var type = CheckValueExpression(argument);
            if (argument.Constant is null && !argument.IsOverride)
            {
                _diagnostics.Fail(argument.Offset, argument.Length, "the arguments of @workgroup_size must be const-expressions or override-expressions");
            }

            if (type is not WgslScalarType { IsInteger: true } scalar)
            {
                _diagnostics.Fail(argument.Offset, argument.Length, "the arguments of @workgroup_size must be integers");
                return;
            }

            if (common is null || common.IsAbstract)
            {
                common = scalar.IsAbstract && common is { IsAbstract: false } ? common : scalar;
            }
            else if (!scalar.IsAbstract && scalar != common)
            {
                _diagnostics.Fail(argument.Offset, argument.Length, "the arguments of @workgroup_size must have the same type");
            }

            sizes[i] = argument;
        }

        var concrete = common is null || common.IsAbstract ? WgslScalarType.I32 : common;
        foreach (var argument in attribute.Arguments)
        {
            ConvertTo(argument, concrete);
            if (argument.Constant is WgslScalarConst { Int: < 1 })
            {
                _diagnostics.Fail(argument.Offset, argument.Length, "the workgroup size must be at least 1");
            }
        }

        function.WorkgroupSize = sizes;
    }

    /// <summary>The <c>@subgroup_size</c> attribute (https://gpuweb.github.io/gpuweb/wgsl/#subgroup-size-attr): an i32 or u32 const-expression or override-expression, a power of two.</summary>
    private void CheckSubgroupSize(WgslFunctionDeclaration function, WgslAttribute attribute)
    {
        RequireExtension(attribute, "subgroup_size_control");
        ExpectArgumentCount(attribute, 1);
        if (attribute.Arguments.Count != 1)
            return;

        var argument = attribute.Arguments[0];
        var type = CheckValueExpression(argument);
        if (argument.Constant is null && !argument.IsOverride)
        {
            _diagnostics.Fail(argument.Offset, argument.Length, "the argument of @subgroup_size must be a const-expression or an override-expression");
        }

        if (type is not WgslScalarType { IsInteger: true } scalar)
        {
            _diagnostics.Fail(argument.Offset, argument.Length, "the argument of @subgroup_size must be an integer");
            return;
        }

        ConvertTo(argument, scalar.IsAbstract ? WgslScalarType.I32 : scalar);
        if (argument.Constant is WgslScalarConst constant && (constant.Int <= 0 || !long.IsPow2(constant.Int)))
        {
            _diagnostics.Fail(argument.Offset, argument.Length, "the subgroup size must be a power of two");
        }

        function.SubgroupSize = argument;
    }

    // ---- Attributes

    private void ExpectArgumentCount(WgslAttribute attribute, int count)
    {
        if (attribute.Arguments.Count != count)
        {
            _diagnostics.Fail(attribute.Offset, attribute.Length, $"the attribute '{attribute.Name}' requires {count} argument(s)");
        }
    }

    /// <summary>The value of an attribute argument that is a const-expression of an integer type.</summary>
    private int GetNonNegativeIntegerArgument(WgslAttribute attribute)
    {
        ExpectArgumentCount(attribute, 1);
        var argument = attribute.Arguments[0];
        var type = CheckValueExpression(argument);
        if (argument.Constant is not WgslScalarConst constant || type is not WgslScalarType { IsInteger: true })
        {
            _diagnostics.Fail(argument.Offset, argument.Length, $"the argument of '@{attribute.Name}' must be a const-expression of an integer type");
            return 0;
        }

        if (constant.Int < 0)
        {
            _diagnostics.Fail(argument.Offset, argument.Length, $"the argument of '@{attribute.Name}' must not be negative");
        }

        return (int)Math.Min(constant.Int, int.MaxValue);
    }

    /// <summary>The value of an attribute argument that is a positive const-expression (e.g. @align, @size).</summary>
    internal int GetPositiveIntegerArgument(WgslAttribute attribute)
    {
        var value = GetNonNegativeIntegerArgument(attribute);
        if (value < 1)
        {
            _diagnostics.Fail(attribute.Offset, attribute.Length, $"the argument of '@{attribute.Name}' must be positive");
        }

        return value;
    }

    private string GetNameArgument(WgslAttribute attribute, int index)
    {
        if (attribute.Arguments.Count <= index || attribute.Arguments[index] is not WgslIdentifierExpression { TemplateArguments: null } identifier)
        {
            _diagnostics.Fail(attribute.Offset, attribute.Length, $"the attribute '{attribute.Name}' requires a name");
            return "";
        }

        return identifier.Name;
    }

    /// <summary>The name of the built-in value of a @builtin attribute, and its depth mode (https://gpuweb.github.io/gpuweb/wgsl/#language_extension-fragment_depth).</summary>
    private string GetBuiltinArgument(WgslAttribute attribute)
    {
        var name = GetNameArgument(attribute, 0);
        if (attribute.Arguments.Count == 2 && name == "frag_depth" && HasLanguageFeature("fragment_depth"))
        {
            if (GetNameArgument(attribute, 1) is not ("less" or "greater"))
            {
                _diagnostics.Fail(attribute.Offset, attribute.Length, "the depth mode of the frag_depth built-in value must be 'less' or 'greater'");
            }
        }
        else
        {
            ExpectArgumentCount(attribute, 1);
        }

        return name;
    }

    /// <summary>Whether the module can use a language feature: the implementation supports it, or the module requires it.</summary>
    private bool HasLanguageFeature(string feature) => _languageFeatures.Contains(feature) || _options.LanguageFeatures.Contains(feature);

    private WgslInterpolation GetInterpolation(WgslAttribute attribute)
    {
        if (attribute.Arguments.Count is < 1 or > 2)
        {
            _diagnostics.Fail(attribute.Offset, attribute.Length, "@interpolate requires 1 or 2 arguments");
        }

        var type = GetNameArgument(attribute, 0);
        if (type is not ("perspective" or "linear" or "flat"))
        {
            _diagnostics.Fail(attribute.Offset, attribute.Length, $"invalid interpolation type '{type}'");
        }

        string? sampling = null;
        if (attribute.Arguments.Count == 2)
        {
            sampling = GetNameArgument(attribute, 1);
            var valid = type == "flat" ? sampling is "first" or "either" : sampling is "center" or "centroid" or "sample";
            if (!valid)
            {
                _diagnostics.Fail(attribute.Offset, attribute.Length, $"invalid interpolation sampling '{sampling}' for '{type}'");
            }
        }

        return new WgslInterpolation(type, sampling);
    }

    // ---- Types

    private string GetEnumerantName(WgslExpression expression)
    {
        if (expression is not WgslIdentifierExpression { TemplateArguments: null } identifier)
        {
            _diagnostics.Fail(expression.Offset, expression.Length, "expected a name");
            return "";
        }

        if (Lookup(identifier.Name) is not null)
        {
            _diagnostics.Fail(expression.Offset, expression.Length, $"'{identifier.Name}' does not name an enumerant");
        }

        return identifier.Name;
    }

    private static readonly Dictionary<string, WgslType> PredeclaredTypes = CreatePredeclaredTypes();

    private static Dictionary<string, WgslType> CreatePredeclaredTypes()
    {
        var types = new Dictionary<string, WgslType>(StringComparer.Ordinal)
        {
            ["bool"] = WgslScalarType.Bool,
            ["i32"] = WgslScalarType.I32,
            ["u32"] = WgslScalarType.U32,
            ["f32"] = WgslScalarType.F32,
            ["f16"] = WgslScalarType.F16,
            ["sampler"] = WgslSamplerType.Sampler,
            ["sampler_comparison"] = WgslSamplerType.Comparison,
            ["texture_depth_2d"] = new WgslTextureType(WgslTextureKind.Depth, WgslTextureDimension.D2),
            ["texture_depth_2d_array"] = new WgslTextureType(WgslTextureKind.Depth, WgslTextureDimension.D2Array),
            ["texture_depth_cube"] = new WgslTextureType(WgslTextureKind.Depth, WgslTextureDimension.Cube),
            ["texture_depth_cube_array"] = new WgslTextureType(WgslTextureKind.Depth, WgslTextureDimension.CubeArray),
            ["texture_depth_multisampled_2d"] = new WgslTextureType(WgslTextureKind.DepthMultisampled, WgslTextureDimension.D2),
            ["texture_external"] = new WgslTextureType(WgslTextureKind.External, WgslTextureDimension.D2),
        };

        foreach (var (suffix, scalar) in new[] { ("i", WgslScalarType.I32), ("u", WgslScalarType.U32), ("f", WgslScalarType.F32), ("h", WgslScalarType.F16) })
        {
            for (var n = 2; n <= 4; n++)
            {
                types[string.Create(CultureInfo.InvariantCulture, $"vec{n}{suffix}")] = new WgslVectorType(n, scalar);
            }

            if (scalar.IsFloat)
            {
                for (var c = 2; c <= 4; c++)
                {
                    for (var r = 2; r <= 4; r++)
                    {
                        types[string.Create(CultureInfo.InvariantCulture, $"mat{c}x{r}{suffix}")] = new WgslMatrixType(c, r, scalar);
                    }
                }
            }
        }

        return types;
    }

    /// <summary>Whether a name is a predeclared type generator (https://gpuweb.github.io/gpuweb/wgsl/#type-generator).</summary>
    internal static bool IsTypeGenerator(string name) => name is "vec2" or "vec3" or "vec4" or "array" or "atomic" or "ptr"
        || (name.Length == 6 && name.StartsWith("mat", StringComparison.Ordinal) && name[3] is >= '2' and <= '4' && name[4] == 'x' && name[5] is >= '2' and <= '4')
        || name.StartsWith("texture_", StringComparison.Ordinal);

    /// <summary>Resolves a type specifier (https://gpuweb.github.io/gpuweb/wgsl/#type-specifier).</summary>
    internal WgslType ResolveType(WgslExpression expression)
    {
        if (expression is not WgslIdentifierExpression identifier)
        {
            _diagnostics.Fail(expression.Offset, expression.Length, "expected a type");
            return null;
        }

        if (TryResolveType(identifier) is { } type)
            return type;

        _diagnostics.Fail(identifier.Offset, identifier.Length, $"unknown type '{identifier.Name}'");
        return null;
    }

    private WgslType? TryResolveTypeOnNewStack(WgslIdentifierExpression identifier) => StackGuard.RunOnNewStack(() => TryResolveType(identifier));

    /// <summary>Resolves an identifier that names a type, or returns null when it does not name a type.</summary>
    private WgslType? TryResolveType(WgslIdentifierExpression identifier)
    {
        if (!StackGuard.HasSufficientStack)
            return TryResolveTypeOnNewStack(identifier);

        var name = identifier.Name;
        var template = identifier.TemplateArguments;
        if (Lookup(name) is { } declaration)
        {
            WgslType? declaredType = declaration switch
            {
                WgslAliasDeclaration alias => alias.Type,
                WgslStructDeclaration structure => structure.Type,
                _ => null,
            };

            if (declaredType is null)
                return null;

            if (template is not null)
            {
                _diagnostics.Fail(identifier.Offset, identifier.Length, $"the type '{name}' does not take template arguments");
            }

            identifier.Resolved = declaredType;
            return declaredType;
        }

        WgslType? result;
        if (name == "buffer" && HasLanguageFeature("buffer_view"))
        {
            result = ResolveBufferType(identifier, template);
        }
        else if (PredeclaredTypes.TryGetValue(name, out var predeclared))
        {
            if (template is not null)
            {
                _diagnostics.Fail(identifier.Offset, identifier.Length, $"the type '{name}' does not take template arguments");
            }

            result = predeclared;
        }
        else if (!IsTypeGenerator(name))
        {
            return null;
        }
        else if (template is null)
        {
            _diagnostics.Fail(identifier.Offset, identifier.Length, $"the type '{name}' requires template arguments");
            return null;
        }
        else
        {
            result = ResolveTypeGenerator(identifier, name, template);
        }

        if (result is WgslScalarType { Kind: WgslScalarKind.F16 } || result?.ScalarType is { Kind: WgslScalarKind.F16 })
        {
            RequireExtension(identifier, "f16");
        }

        identifier.Resolved = result;
        return result;
    }

    /// <summary>Checks that a type can be nested in another array or structure: the operations on the types recurse through them.</summary>
    private void CheckTypeNesting(WgslNode node, WgslType elementType)
    {
        if (elementType.NestingDepth >= MaxTypeNesting)
        {
            _diagnostics.Fail(node.Offset, node.Length, "the nesting of the type is too deep");
        }
    }

    private WgslType ResolveTypeGenerator(WgslIdentifierExpression identifier, string name, List<WgslExpression> template)
    {
        switch (name)
        {
            case "vec2" or "vec3" or "vec4":
            {
                ExpectTemplateCount(identifier, template, 1);
                var element = ResolveType(template[0]);
                if (element is not WgslScalarType { IsAbstract: false } scalar)
                {
                    _diagnostics.Fail(template[0].Offset, template[0].Length, $"the element type of a vector must be a scalar, found {element.Name}");
                    return null;
                }

                return new WgslVectorType(name[3] - '0', scalar);
            }

            case "array":
            {
                if (template.Count is < 1 or > 2)
                {
                    _diagnostics.Fail(identifier.Offset, identifier.Length, "'array' requires 1 or 2 template arguments");
                }

                var element = ResolveType(template[0]);
                CheckTypeNesting(template[0], element);
                if (!element.IsStorable || !element.HasCreationFixedFootprint || element is WgslBufferType)
                {
                    _diagnostics.Fail(template[0].Offset, template[0].Length, $"the type {element.Name} cannot be an array element");
                }

                if (template.Count == 1)
                    return new WgslArrayType(element, count: null);

                var countExpression = template[1];
                var countType = CheckValueExpression(countExpression);
                if (countType is not WgslScalarType { IsInteger: true })
                {
                    _diagnostics.Fail(countExpression.Offset, countExpression.Length, "the element count of an array must be an integer");
                }

                if (countExpression.Constant is WgslScalarConst count)
                {
                    if (count.Int <= 0)
                    {
                        _diagnostics.Fail(countExpression.Offset, countExpression.Length, "the element count of an array must be greater than 0");
                    }

                    if (count.Int > int.MaxValue / Math.Max(1, element.ComponentCount))
                    {
                        _diagnostics.Fail(countExpression.Offset, countExpression.Length, "the array is too large");
                    }

                    return new WgslArrayType(element, (int)count.Int);
                }

                if (!countExpression.IsOverride)
                {
                    _diagnostics.Fail(countExpression.Offset, countExpression.Length, "the element count of an array must be a const-expression or an override-expression");
                }

                Concretize(countExpression);
                return new WgslArrayType(element, count: null, countExpression);
            }

            case "atomic":
            {
                ExpectTemplateCount(identifier, template, 1);
                var element = ResolveType(template[0]);
                if (element is WgslVectorType { Size: 2, Element.Kind: WgslScalarKind.U32 } vector)
                {
                    RequireExtension(template[0], "atomic_vec2u_min_max");
                    return new WgslAtomicType(vector.Element, isVector: true);
                }

                if (element is not WgslScalarType { Kind: WgslScalarKind.I32 or WgslScalarKind.U32 } scalar)
                {
                    _diagnostics.Fail(template[0].Offset, template[0].Length, $"the type of an atomic must be i32 or u32, found {element.Name}");
                    return null;
                }

                return new WgslAtomicType(scalar);
            }

            case "ptr":
            {
                if (template.Count is < 2 or > 3)
                {
                    _diagnostics.Fail(identifier.Offset, identifier.Length, "'ptr' requires 2 or 3 template arguments");
                }

                var addressSpaceName = GetEnumerantName(template[0]);
                if (WgslNames.ParseAddressSpace(addressSpaceName) is not { } addressSpace || (addressSpace == WgslAddressSpace.Immediate && !IsImmediateAddressSpaceEnabled))
                {
                    _diagnostics.Fail(template[0].Offset, template[0].Length, $"unknown address space '{addressSpaceName}'");
                    return null;
                }

                var storeType = ResolveType(template[1]);
                WgslAccessMode access;
                if (template.Count == 3)
                {
                    if (addressSpace != WgslAddressSpace.Storage)
                    {
                        _diagnostics.Fail(template[2].Offset, template[2].Length, "only the storage address space has an access mode");
                    }

                    var accessName = GetEnumerantName(template[2]);
                    if (WgslNames.ParseAccessMode(accessName) is not { } parsedAccess || parsedAccess == WgslAccessMode.Write)
                    {
                        _diagnostics.Fail(template[2].Offset, template[2].Length, $"invalid access mode '{accessName}'");
                        return null;
                    }

                    access = parsedAccess;
                }
                else
                {
                    access = DefaultAccessMode(addressSpace);
                }

                if (!storeType.IsStorable && storeType is not WgslArrayType)
                {
                    _diagnostics.Fail(template[1].Offset, template[1].Length, $"the type {storeType.Name} cannot be the store type of a pointer");
                }

                if (addressSpace == WgslAddressSpace.Immediate && !IsImmediateStoreType(storeType))
                {
                    _diagnostics.Fail(template[1].Offset, template[1].Length, $"the type {storeType.Name} cannot be used in the immediate address space");
                }

                // The store type must be one of the address space (https://gpuweb.github.io/gpuweb/wgsl/#address-space)
                if (addressSpace is WgslAddressSpace.Function or WgslAddressSpace.Private or WgslAddressSpace.Uniform && ContainsAtomic(storeType))
                {
                    _diagnostics.Fail(template[1].Offset, template[1].Length, $"atomic types cannot be used in the {WgslNames.Format(addressSpace)} address space");
                }

                // The views of the buffer_view built-in functions can be runtime-sized in the uniform and workgroup address spaces
                if (addressSpace != WgslAddressSpace.Storage && !(addressSpace is WgslAddressSpace.Uniform or WgslAddressSpace.Workgroup && HasLanguageFeature("buffer_view")) && ContainsRuntimeSizedArray(storeType))
                {
                    _diagnostics.Fail(template[1].Offset, template[1].Length, $"the runtime-sized arrays cannot be used in the {WgslNames.Format(addressSpace)} address space");
                }

                // An array sized by an override is only a memory view of the workgroup address space
                if (addressSpace != WgslAddressSpace.Workgroup && ContainsOverrideSizedArray(storeType))
                {
                    _diagnostics.Fail(template[1].Offset, template[1].Length, $"the arrays sized by an override cannot be used in the {WgslNames.Format(addressSpace)} address space");
                }

                return new WgslPointerType(addressSpace, storeType, access);
            }
        }

        if (name.StartsWith("mat", StringComparison.Ordinal))
        {
            ExpectTemplateCount(identifier, template, 1);
            var element = ResolveType(template[0]);
            if (element is not WgslScalarType { Kind: WgslScalarKind.F32 or WgslScalarKind.F16 } scalar)
            {
                _diagnostics.Fail(template[0].Offset, template[0].Length, $"the element type of a matrix must be f32 or f16, found {element.Name}");
                return null;
            }

            return new WgslMatrixType(name[3] - '0', name[5] - '0', scalar);
        }

        // Textures
        var dimension = name switch
        {
            "texture_1d" or "texture_storage_1d" => WgslTextureDimension.D1,
            "texture_2d" or "texture_storage_2d" or "texture_multisampled_2d" => WgslTextureDimension.D2,
            "texture_2d_array" or "texture_storage_2d_array" => WgslTextureDimension.D2Array,
            "texture_3d" or "texture_storage_3d" => WgslTextureDimension.D3,
            "texture_cube" => WgslTextureDimension.Cube,
            "texture_cube_array" => WgslTextureDimension.CubeArray,
            _ => (WgslTextureDimension?)null,
        };

        if (dimension is null)
        {
            _diagnostics.Fail(identifier.Offset, identifier.Length, $"unknown type '{name}'");
            return null;
        }

        if (name.StartsWith("texture_storage_", StringComparison.Ordinal))
        {
            ExpectTemplateCount(identifier, template, 2);
            var format = GetEnumerantName(template[0]);
            if (Array.IndexOf(WgslNames.TexelFormats, format) < 0)
            {
                _diagnostics.Fail(template[0].Offset, template[0].Length, $"unknown texel format '{format}'");
            }

            var accessName = GetEnumerantName(template[1]);
            if (WgslNames.ParseAccessMode(accessName) is not { } access)
            {
                _diagnostics.Fail(template[1].Offset, template[1].Length, $"unknown access mode '{accessName}'");
                return null;
            }

            return new WgslTextureType(WgslTextureKind.Storage, dimension.Value, texelFormat: format, access: access);
        }

        ExpectTemplateCount(identifier, template, 1);
        var sampledType = ResolveType(template[0]);
        if (sampledType is not WgslScalarType { Kind: WgslScalarKind.F32 or WgslScalarKind.I32 or WgslScalarKind.U32 } sampled)
        {
            _diagnostics.Fail(template[0].Offset, template[0].Length, $"the sampled type of a texture must be f32, i32 or u32, found {sampledType.Name}");
            return null;
        }

        return new WgslTextureType(name == "texture_multisampled_2d" ? WgslTextureKind.Multisampled : WgslTextureKind.Sampled, dimension.Value, sampled);
    }

    /// <summary>Resolves a buffer type (https://gpuweb.github.io/gpuweb/wgsl/#buffer-types): <c>buffer</c> or <c>buffer&lt;N&gt;</c>.</summary>
    private WgslBufferType ResolveBufferType(WgslIdentifierExpression identifier, List<WgslExpression>? template)
    {
        if (template is null)
            return WgslBufferType.RuntimeSized;

        ExpectTemplateCount(identifier, template, 1);
        var sizeExpression = template[0];
        var sizeType = CheckValueExpression(sizeExpression);
        if (sizeType is not WgslScalarType { IsInteger: true })
        {
            _diagnostics.Fail(sizeExpression.Offset, sizeExpression.Length, "the size of a buffer must be an integer");
        }

        if (sizeExpression.Constant is WgslScalarConst size)
        {
            if (CheckBufferSize(size.Int, IsEnabled("f16")) is { } error)
            {
                _diagnostics.Fail(sizeExpression.Offset, sizeExpression.Length, error);
            }

            return new WgslBufferType((int)Math.Min(size.Int, int.MaxValue));
        }

        if (!sizeExpression.IsOverride)
        {
            _diagnostics.Fail(sizeExpression.Offset, sizeExpression.Length, "the size of a buffer must be a const-expression or an override-expression");
        }

        Concretize(sizeExpression);
        return new WgslBufferType(size: null, sizeExpression);
    }

    /// <summary>Checks the size of a buffer: positive, and a multiple of 4 (2 when f16 is enabled).</summary>
    internal static string? CheckBufferSize(long size, bool f16)
    {
        if (size <= 0)
            return "the size of a buffer must be greater than 0";

        if (size % (f16 ? 2 : 4) != 0)
            return $"the size of a buffer must be a multiple of {(f16 ? 2 : 4)}";

        return null;
    }

    private void ExpectTemplateCount(WgslIdentifierExpression identifier, List<WgslExpression> template, int count)
    {
        if (template.Count != count)
        {
            _diagnostics.Fail(identifier.Offset, identifier.Length, $"'{identifier.Name}' requires {count} template argument(s)");
        }
    }

    // ---- const_assert

    private void CheckConstAssert(WgslConstAssertStatement assertion)
    {
        var type = CheckValueExpression(assertion.Condition);
        if (type is not WgslScalarType { Kind: WgslScalarKind.Bool })
        {
            _diagnostics.Fail(assertion.Condition.Offset, assertion.Condition.Length, "the condition of a const_assert must be a bool");
        }

        if (assertion.Condition.Constant is not WgslScalarConst value)
        {
            _diagnostics.Fail(assertion.Condition.Offset, assertion.Condition.Length, "the condition of a const_assert must be a const-expression");
            return;
        }

        if (!value.Bool)
        {
            _diagnostics.Fail(assertion.Offset, assertion.Length, "const assertion failed");
        }
    }

    // ---- Call graph

    /// <summary>Sorts the functions so that the callees come before their callers; reports the recursions.</summary>
    private List<WgslFunctionDeclaration> SortFunctions()
    {
        var sorted = new List<WgslFunctionDeclaration>();

        // A depth-first walk with an explicit stack, so the stack of the thread does not limit the length of a chain of calls.
        // false while the function is on the stack, true once it is sorted.
        var states = new Dictionary<WgslFunctionDeclaration, bool>();
        var stack = new Stack<(WgslFunctionDeclaration Function, HashSet<WgslFunctionDeclaration>.Enumerator Callees)>();
        foreach (var declaration in _unit.Declarations)
        {
            if (declaration is not WgslFunctionDeclaration root || !states.TryAdd(root, false))
                continue;

            stack.Push((root, root.Callees.GetEnumerator()));
            while (stack.TryPop(out var entry))
            {
                var (function, callees) = entry;
                if (!callees.MoveNext())
                {
                    states[function] = true;
                    sorted.Add(function);
                    continue;
                }

                var callee = callees.Current;
                stack.Push((function, callees));
                if (states.TryGetValue(callee, out var done))
                {
                    if (!done)
                    {
                        _diagnostics.Fail(callee.NameOffset, callee.Name.Length, $"recursion is not allowed: '{callee.Name}'");
                    }

                    continue;
                }

                states.Add(callee, false);
                stack.Push((callee, callee.Callees.GetEnumerator()));
            }
        }

        return sorted;
    }

    private static void ComputeTransitiveUses(WgslFunctionDeclaration function)
    {
        foreach (var callee in function.Callees)
        {
            function.TransitiveGlobals.UnionWith(callee.TransitiveGlobals);
            function.TransitiveBuiltins.UnionWith(callee.TransitiveBuiltins);
            function.TextureSamplerPairs.UnionWith(callee.TextureSamplerPairs);
            function.SampledTextures.UnionWith(callee.SampledTextures);
            function.SamplesTextureParameter |= callee.SamplesTextureParameter;
        }
    }
}
