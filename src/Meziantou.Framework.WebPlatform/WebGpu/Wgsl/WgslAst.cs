#pragma warning disable MA0048 // File name must match type name: the nodes of the syntax tree
using Meziantou.Framework.WebPlatform.Infra;
using Meziantou.Framework.WebPlatform.Scripting;

namespace Meziantou.Framework.WebPlatform.Wgsl;

/// <summary>A node of the syntax tree: its span in the source (UTF-16 code units).</summary>
internal abstract class WgslNode
{
    public int Offset { get; set; }

    public int Length { get; set; }

    public void SetSpan(int start, int end)
    {
        Offset = start;
        Length = Math.Max(0, end - start);
    }
}

/// <summary>An attribute (https://gpuweb.github.io/gpuweb/wgsl/#attributes): <c>@name(arguments)</c>.</summary>
internal sealed class WgslAttribute : WgslNode
{
    public required string Name { get; init; }

    public List<WgslExpression> Arguments { get; } = [];
}

/// <summary>A diagnostic control (https://gpuweb.github.io/gpuweb/wgsl/#diagnostic-filtering): a severity and a rule.</summary>
internal sealed record WgslDiagnosticControl(WgslSeverity Severity, string Rule, int Offset, int Length);

/// <summary>A WGSL module (https://gpuweb.github.io/gpuweb/wgsl/#wgsl-module).</summary>
internal sealed class WgslTranslationUnit
{
    public List<WgslToken> Enables { get; } = [];

    public List<WgslToken> Requires { get; } = [];

    public List<WgslDiagnosticControl> Diagnostics { get; } = [];

    public List<WgslDeclaration> Declarations { get; } = [];

    public List<WgslConstAssertStatement> ConstAsserts { get; } = [];

    /// <summary>The overrides, each after the ones that its initializer uses (set by the checker).</summary>
    public List<WgslValueDeclaration> Overrides { get; } = [];
}

// ---- Declarations

internal abstract class WgslDeclaration : WgslNode
{
    public required string Name { get; init; }

    /// <summary>The span of the name.</summary>
    public int NameOffset { get; init; }

    public List<WgslAttribute> Attributes { get; init; } = [];

    /// <summary>The declaration is at module scope.</summary>
    public bool IsModuleScope { get; set; }
}

/// <summary>The kind of a value declaration.</summary>
internal enum WgslValueKind : byte
{
    Const,
    Override,
    Let,

    /// <summary>A formal parameter of a function.</summary>
    Parameter,
}

/// <summary>A <c>var</c> declaration (https://gpuweb.github.io/gpuweb/wgsl/#var-decls).</summary>
internal sealed class WgslVariableDeclaration : WgslDeclaration
{
    public List<WgslExpression>? Template { get; init; }

    public WgslExpression? TypeExpression { get; init; }

    public WgslExpression? Initializer { get; init; }

    // Semantic information
    public WgslAddressSpace AddressSpace { get; set; }

    public WgslAccessMode AccessMode { get; set; }

    public WgslType? StoreType { get; set; }

    public int Group { get; set; } = -1;

    public int Binding { get; set; } = -1;

    /// <summary>The index of the variable in the function or module that declares it (assigned by the code generators).</summary>
    public int Index { get; set; } = -1;
}

/// <summary>A <c>const</c>, <c>override</c>, <c>let</c> declaration or a formal parameter.</summary>
internal sealed class WgslValueDeclaration : WgslDeclaration
{
    public WgslValueKind Kind { get; init; }

    public WgslExpression? TypeExpression { get; init; }

    public WgslExpression? Initializer { get; init; }

    // Semantic information
    public WgslType? Type { get; set; }

    /// <summary>The value of a <c>const</c> declaration.</summary>
    public WgslConst? Constant { get; set; }

    /// <summary>The pipeline constant ID of an override (<c>@id</c>), or -1.</summary>
    public int OverrideId { get; set; } = -1;

    /// <summary>The index of the declaration in its function or module (assigned by the code generators).</summary>
    public int Index { get; set; } = -1;
}

/// <summary>A type alias (https://gpuweb.github.io/gpuweb/wgsl/#type-aliases).</summary>
internal sealed class WgslAliasDeclaration : WgslDeclaration
{
    public required WgslExpression TypeExpression { get; init; }

    public WgslType? Type { get; set; }
}

internal sealed class WgslStructMemberDeclaration : WgslNode
{
    public required string Name { get; init; }

    public List<WgslAttribute> Attributes { get; init; } = [];

    public required WgslExpression TypeExpression { get; init; }
}

/// <summary>A structure declaration (https://gpuweb.github.io/gpuweb/wgsl/#struct-types).</summary>
internal sealed class WgslStructDeclaration : WgslDeclaration
{
    public List<WgslStructMemberDeclaration> Members { get; } = [];

    public WgslStructType? Type { get; set; }
}

/// <summary>A function declaration (https://gpuweb.github.io/gpuweb/wgsl/#function-declaration-sec).</summary>
internal sealed class WgslFunctionDeclaration : WgslDeclaration
{
    public List<WgslValueDeclaration> Parameters { get; } = [];

    /// <summary>The attributes of the parameters (indexed as <see cref="Parameters"/>).</summary>
    public List<List<WgslAttribute>> ParameterAttributes { get; } = [];

    public WgslExpression? ReturnTypeExpression { get; init; }

    public List<WgslAttribute> ReturnAttributes { get; init; } = [];

    public required WgslCompoundStatement Body { get; init; }

    // Semantic information
    public WgslType? ReturnType { get; set; }

    public WgslShaderStage? Stage { get; set; }

    /// <summary>The <c>@workgroup_size</c> expressions of a compute entry point.</summary>
    public WgslExpression?[]? WorkgroupSize { get; set; }

    /// <summary>The <c>@subgroup_size</c> expression of a compute entry point (https://gpuweb.github.io/gpuweb/wgsl/#subgroup-size-attr).</summary>
    public WgslExpression? SubgroupSize { get; set; }

    /// <summary>What the function uses itself, without the functions it calls.</summary>
    public WgslFunctionUses Uses { get; } = new();

    /// <summary>
    /// What the function and the functions it calls use. It is computed from the call graph by its first use: only the entry
    /// points of the pipelines need it, and the functions of a long chain of calls do not keep a copy each.
    /// </summary>
    public WgslFunctionUses TransitiveUses => _transitiveUses ??= ComputeTransitiveUses();

    /// <summary>The functions called by the function (directly).</summary>
    public HashSet<WgslFunctionDeclaration> Callees { get; } = [];

    /// <summary>The calls of bufferView and bufferArrayView, and the calls of functions with buffer pointer parameters.</summary>
    public List<WgslCallExpression> BufferCalls { get; } = [];

    /// <summary>
    /// The runtime-sized buffer pointer parameters passed to bufferView and bufferArrayView (the callee parameter is -1), or to a
    /// parameter of another function: see <see cref="GetBufferViews"/>.
    /// </summary>
    public List<(int Parameter, WgslCallExpression Call, int CalleeParameter)> BufferParameterUses { get; } = [];

    /// <summary>The largest minimum size of the types that the function and its callees view in each runtime-sized buffer pointer parameter.</summary>
    public Dictionary<int, long> BufferParameterViewSizes { get; } = [];

    /// <summary>The uniformity tags of the function (https://gpuweb.github.io/gpuweb/wgsl/#function-tags).</summary>
    public WgslFunctionUniformity? Uniformity { get; set; }

    /// <summary>The uniformity tags of the function at the subgroup uniformity scope (https://gpuweb.github.io/gpuweb/wgsl/#subgroup-uniformity-scope).</summary>
    public WgslFunctionUniformity? SubgroupUniformity { get; set; }

    /// <summary>The inputs of an entry point (the parameters, and the members of the structure parameters).</summary>
    public List<WgslIoVariable> Inputs { get; } = [];

    /// <summary>The outputs of an entry point (the return value, or the members of the returned structure).</summary>
    public List<WgslIoVariable> Outputs { get; } = [];

    private WgslFunctionUses? _transitiveUses;

    /// <summary>Whether neither the function nor the functions it calls use anything (false when it is not known).</summary>
    private bool _hasNoTransitiveUses;

    private WgslFunctionUses ComputeTransitiveUses() => ComputeTransitiveUses([], []);

    /// <summary>
    /// Computes <see cref="TransitiveUses"/>, without keeping it. The collections are reused by the calls for the entry points of a
    /// module, which can each reach all the functions.
    /// </summary>
    public WgslFunctionUses ComputeTransitiveUses(HashSet<WgslFunctionDeclaration> visited, Stack<HashSet<WgslFunctionDeclaration>.Enumerator> stack)
    {
        var result = new WgslFunctionUses();
        if (_hasNoTransitiveUses)
            return result;

        foreach (var function in GetReachableFunctions(visited, stack))
        {
            result.Add(function.Uses);
        }

        if (result.IsEmpty)
        {
            foreach (var function in visited)
            {
                function._hasNoTransitiveUses = true;
            }
        }

        return result;
    }

    /// <summary>
    /// Counts the steps of a walk of the call graph, to check whether the running script must stop: a shader can have many entry
    /// points (or calls) that each walk a large part of the graph. The first step does the check too, for the short walks.
    /// </summary>
    private static WorkBudget CreateCallGraphWork() => new(long.MaxValue, RunningScript.InterruptCheck);

    /// <summary>The function and the functions it calls (directly or not), each before its callees.</summary>
    public IEnumerable<WgslFunctionDeclaration> GetReachableFunctions() => GetReachableFunctions([], []);

    /// <inheritdoc cref="GetReachableFunctions()"/>
    /// <param name="visited">The collection of the visited functions, reused by the walks that follow each other.</param>
    /// <param name="stack">The callees to visit, reused in the same way.</param>
    public IEnumerable<WgslFunctionDeclaration> GetReachableFunctions(HashSet<WgslFunctionDeclaration> visited, Stack<HashSet<WgslFunctionDeclaration>.Enumerator> stack)
    {
        var work = CreateCallGraphWork();
        visited.Clear();
        stack.Clear();
        visited.Add(this);
        yield return this;
        stack.Push(Callees.GetEnumerator());
        while (stack.TryPop(out var callees))
        {
            work.Charge(1);
            if (!callees.MoveNext())
                continue;

            var callee = callees.Current;
            stack.Push(callees);
            if (visited.Add(callee))
            {
                yield return callee;
                stack.Push(callee.Callees.GetEnumerator());
            }
        }
    }

    /// <summary>
    /// The calls of bufferView and bufferArrayView (in the function or its callees) on a runtime-sized buffer pointer parameter:
    /// their sizes are checked with the buffers the callers pass (https://gpuweb.github.io/gpuweb/wgsl/#buffer-view-builtin-functions).
    /// </summary>
    public IEnumerable<WgslCallExpression> GetBufferViews(int parameter)
    {
        if (!BufferParameterViewSizes.ContainsKey(parameter))
            yield break;

        var work = CreateCallGraphWork();
        var visited = new HashSet<(WgslFunctionDeclaration, int)> { (this, parameter) };
        var stack = new Stack<(WgslFunctionDeclaration Function, int Parameter, int Index)>();
        stack.Push((this, parameter, 0));
        while (stack.TryPop(out var entry))
        {
            work.Charge(1);
            var uses = entry.Function.BufferParameterUses;
            if (entry.Index == uses.Count)
                continue;

            stack.Push(entry with { Index = entry.Index + 1 });
            var use = uses[entry.Index];
            if (use.Parameter != entry.Parameter)
                continue;

            if (use.CalleeParameter < 0)
            {
                yield return use.Call;
            }
            else if (((WgslFunctionCallTarget)use.Call.Target!).Function is var callee && visited.Add((callee, use.CalleeParameter)))
            {
                stack.Push((callee, use.CalleeParameter, 0));
            }
        }
    }
}

/// <summary>The module-scope declarations and the built-in functions that a function uses.</summary>
internal sealed class WgslFunctionUses
{
    /// <summary>The module-scope variables and overrides.</summary>
    public HashSet<WgslDeclaration> Globals { get; } = [];

    /// <summary>The module-scope textures and samplers used together by the texture built-in functions.</summary>
    public HashSet<(WgslVariableDeclaration Texture, WgslVariableDeclaration Sampler)> TextureSamplerPairs { get; } = [];

    /// <summary>The module-scope textures used with a sampler by the texture built-in functions.</summary>
    public HashSet<WgslVariableDeclaration> SampledTextures { get; } = [];

    /// <summary>Whether a texture that is not a module-scope variable (a parameter) is used with a sampler.</summary>
    public bool SamplesTextureParameter { get; set; }

    /// <summary>The built-in functions called (e.g. the derivatives), and the discard statement.</summary>
    public HashSet<string> Builtins { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// The largest minimum size of the types that bufferView and bufferArrayView view in the runtime-sized buffer variables
    /// (https://gpuweb.github.io/gpuweb/#minimum-buffer-binding-size).
    /// </summary>
    public Dictionary<WgslVariableDeclaration, long> BufferViewSizes { get; } = [];

    public bool IsEmpty => Globals.Count == 0 && TextureSamplerPairs.Count == 0 && SampledTextures.Count == 0 && !SamplesTextureParameter && Builtins.Count == 0 && BufferViewSizes.Count == 0;

    public void AddBufferViewSize(WgslVariableDeclaration variable, long size) => BufferViewSizes[variable] = Math.Max(BufferViewSizes.GetValueOrDefault(variable), size);

    public void Add(WgslFunctionUses other)
    {
        Globals.UnionWith(other.Globals);
        TextureSamplerPairs.UnionWith(other.TextureSamplerPairs);
        SampledTextures.UnionWith(other.SampledTextures);
        SamplesTextureParameter |= other.SamplesTextureParameter;
        Builtins.UnionWith(other.Builtins);
        foreach (var (variable, size) in other.BufferViewSizes)
        {
            AddBufferViewSize(variable, size);
        }
    }
}

/// <summary>
/// An input or an output of an entry point (https://gpuweb.github.io/gpuweb/wgsl/#stage-inputs-outputs): a parameter, the return
/// value, or a member of a structure parameter or of the returned structure (<see cref="MemberIndex"/>).
/// </summary>
internal sealed record WgslIoVariable(string Name, WgslType Type, int ParameterIndex, int MemberIndex)
{
    public int? Location { get; init; }

    public string? Builtin { get; init; }

    public WgslInterpolation? Interpolation { get; init; }

    public bool Invariant { get; init; }

    public int? BlendSource { get; init; }
}

internal enum WgslShaderStage : byte
{
    Vertex,
    Fragment,
    Compute,
}

// ---- Statements

internal abstract class WgslStatement : WgslNode
{
    public List<WgslAttribute> Attributes { get; init; } = [];
}

internal sealed class WgslCompoundStatement : WgslStatement
{
    public List<WgslStatement> Statements { get; } = [];
}

internal sealed class WgslReturnStatement : WgslStatement
{
    public WgslExpression? Value { get; init; }
}

internal sealed class WgslIfStatement : WgslStatement
{
    public required WgslExpression Condition { get; init; }

    public required WgslCompoundStatement Then { get; init; }

    /// <summary>The <c>else</c> clause: a compound statement or an <see cref="WgslIfStatement"/>.</summary>
    public WgslStatement? Else { get; init; }
}

internal sealed class WgslSwitchClause : WgslNode
{
    /// <summary>The selectors; null is <c>default</c>.</summary>
    public List<WgslExpression?> Selectors { get; } = [];

    public required WgslCompoundStatement Body { get; init; }

    public bool IsDefault => Selectors.Contains(null);

    /// <summary>The values of the selectors (null for <c>default</c>).</summary>
    public List<long?> SelectorValues { get; } = [];
}

internal sealed class WgslSwitchStatement : WgslStatement
{
    public required WgslExpression Selector { get; init; }

    public List<WgslSwitchClause> Clauses { get; } = [];

    public List<WgslAttribute> BodyAttributes { get; init; } = [];
}

/// <summary>A <c>loop</c> (https://gpuweb.github.io/gpuweb/wgsl/#loop-statement).</summary>
internal sealed class WgslLoopStatement : WgslStatement
{
    public required WgslCompoundStatement Body { get; init; }

    public WgslCompoundStatement? Continuing { get; init; }

    /// <summary>The condition of the <c>break if</c> at the end of the continuing block.</summary>
    public WgslExpression? BreakIf { get; init; }
}

internal sealed class WgslForStatement : WgslStatement
{
    public WgslStatement? Initializer { get; init; }

    public WgslExpression? Condition { get; init; }

    public WgslStatement? Update { get; init; }

    public required WgslCompoundStatement Body { get; init; }
}

internal sealed class WgslWhileStatement : WgslStatement
{
    public required WgslExpression Condition { get; init; }

    public required WgslCompoundStatement Body { get; init; }
}

internal sealed class WgslBreakStatement : WgslStatement;

internal sealed class WgslContinueStatement : WgslStatement;

internal sealed class WgslDiscardStatement : WgslStatement;

internal sealed class WgslCallStatement : WgslStatement
{
    public required WgslCallExpression Call { get; init; }
}

/// <summary>A <c>var</c>, <c>let</c> or <c>const</c> declaration in a function.</summary>
internal sealed class WgslDeclarationStatement : WgslStatement
{
    public required WgslDeclaration Declaration { get; init; }
}

/// <summary>An assignment (https://gpuweb.github.io/gpuweb/wgsl/#assignment): simple, phony (<c>_ =</c>) or compound.</summary>
internal sealed class WgslAssignmentStatement : WgslStatement
{
    /// <summary>The left-hand side; null for a phony assignment.</summary>
    public WgslExpression? Target { get; init; }

    /// <summary>The operator of a compound assignment (e.g. "+"), or null.</summary>
    public string? Operator { get; init; }

    public required WgslExpression Value { get; init; }
}

internal sealed class WgslIncrementStatement : WgslStatement
{
    public required WgslExpression Target { get; init; }

    public bool Increment { get; init; }
}

internal sealed class WgslConstAssertStatement : WgslStatement
{
    public required WgslExpression Condition { get; init; }
}

// ---- Expressions

/// <summary>An expression; the checker sets its type and, for constant expressions, its value.</summary>
internal abstract class WgslExpression : WgslNode
{
    /// <summary>The type of the expression (a <see cref="WgslReferenceType"/> for a memory view).</summary>
    public WgslType? Type { get; set; }

    /// <summary>The value of a const-expression.</summary>
    public WgslConst? Constant { get; set; }

    /// <summary>The expression is an override-expression (its value is known at pipeline creation).</summary>
    public bool IsOverride { get; set; }

    /// <summary>
    /// The constant of the expression is, or is computed from, the placeholder value of a short-circuited operand whose evaluation
    /// failed (see <c>WgslChecker.CreateShortCircuitedPlaceholder</c>): the checks of its value do not apply.
    /// </summary>
    public bool HasPlaceholderValue { get; set; }

    /// <summary>The depth of the tree of the expression (1 for a leaf): the passes over the expressions recurse that deep.</summary>
    public int Depth { get; set; } = 1;
}

internal sealed class WgslLiteralExpression : WgslExpression
{
    public required WgslToken Token { get; init; }
}

/// <summary>
/// An identifier, with its template arguments (https://gpuweb.github.io/gpuweb/wgsl/#syntax-template_elaborated_ident): it
/// names a declaration, a predeclared type, a built-in function or an enumerant.
/// </summary>
internal sealed class WgslIdentifierExpression : WgslExpression
{
    public required string Name { get; init; }

    public List<WgslExpression>? TemplateArguments { get; init; }

    /// <summary>
    /// What the identifier resolves to: a <see cref="WgslDeclaration"/>, a <see cref="WgslType"/> (a type expression), or
    /// null for a built-in function or an enumerant.
    /// </summary>
    public object? Resolved { get; set; }
}

internal sealed class WgslCallExpression : WgslExpression
{
    public required WgslIdentifierExpression Callee { get; init; }

    public List<WgslExpression> Arguments { get; } = [];

    /// <summary>What is called (set by the checker).</summary>
    public WgslCallTarget? Target { get; set; }
}

internal sealed class WgslIndexExpression : WgslExpression
{
    public required WgslExpression Base { get; init; }

    public required WgslExpression Index { get; init; }
}

/// <summary>A member access or a swizzle (https://gpuweb.github.io/gpuweb/wgsl/#component-reference-from-vector-memory-view).</summary>
internal sealed class WgslMemberExpression : WgslExpression
{
    public required WgslExpression Base { get; init; }

    public required string Member { get; init; }

    /// <summary>The index of the struct member, or -1 for a swizzle.</summary>
    public int MemberIndex { get; set; } = -1;

    /// <summary>The components selected by a swizzle.</summary>
    public int[]? Swizzle { get; set; }

    /// <summary>
    /// The components of the vector in memory that a swizzle of a swizzle view, or of a read_write memory view, selects
    /// (https://gpuweb.github.io/gpuweb/wgsl/#swizzle-view-expr).
    /// </summary>
    public int[]? ViewComponents { get; set; }

    /// <summary>The base is a pointer (https://gpuweb.github.io/gpuweb/wgsl/#language_extension-pointer_composite_access).</summary>
    public bool ThroughPointer { get; set; }
}

internal enum WgslUnaryOperator : byte
{
    Negate,
    LogicalNot,
    BitwiseNot,
    Dereference,
    AddressOf,
}

internal sealed class WgslUnaryExpression : WgslExpression
{
    public WgslUnaryOperator Operator { get; init; }

    public required WgslExpression Operand { get; init; }
}

internal enum WgslBinaryOperator : byte
{
    Add,
    Subtract,
    Multiply,
    Divide,
    Remainder,
    And,
    Or,
    Xor,
    ShiftLeft,
    ShiftRight,
    LogicalAnd,
    LogicalOr,
    Equal,
    NotEqual,
    Less,
    LessEqual,
    Greater,
    GreaterEqual,
}

internal sealed class WgslBinaryExpression : WgslExpression
{
    public WgslBinaryOperator Operator { get; init; }

    public required WgslExpression Left { get; init; }

    public required WgslExpression Right { get; init; }
}

/// <summary>An index expression on a pointer, or the expression of <c>(expr)</c> kept for its span.</summary>
internal sealed class WgslParenthesizedExpression : WgslExpression
{
    public required WgslExpression Inner { get; init; }
}
