#pragma warning disable MA0048 // File name must match type name: the uniformity analysis and its function tags
using Meziantou.Framework.WebPlatform.Infra;

namespace Meziantou.Framework.WebPlatform.Wgsl;

/// <summary>The uniformity tags of a function (https://gpuweb.github.io/gpuweb/wgsl/#function-tags).</summary>
internal sealed class WgslFunctionUniformity
{
    public WgslFunctionUniformity(int parameterCount)
    {
        ParameterRequirements = new WgslSeverity?[parameterCount];
        ParameterContentsRequirements = new WgslSeverity?[parameterCount];
        ParameterReturnContents = new bool[parameterCount];
        PointerParameterMayBeNonUniform = new bool[parameterCount];
        PointerParameterDependencies = new bool[parameterCount][];
        PointerParameterContentDependencies = new bool[parameterCount][];
        for (var i = 0; i < parameterCount; i++)
        {
            PointerParameterDependencies[i] = new bool[parameterCount];
            PointerParameterContentDependencies[i] = new bool[parameterCount];
        }
    }

    /// <summary>CallSiteRequiredToBeUniform.S: the call must be in uniform control flow (null: no restriction).</summary>
    public WgslSeverity? CallSiteRequirement { get; set; }

    /// <summary>ReturnValueMayBeNonUniform.</summary>
    public bool ReturnValueMayBeNonUniform { get; set; }

    /// <summary>ParameterRequiredToBeUniform.S: the argument must be uniform (null: no restriction).</summary>
    public WgslSeverity?[] ParameterRequirements { get; }

    /// <summary>
    /// ParameterContentsRequiredToBeUniform.S: the value a pointer argument points to must be uniform (null: no restriction)
    /// (https://gpuweb.github.io/gpuweb/wgsl/#function-tags).
    /// </summary>
    public WgslSeverity?[] ParameterContentsRequirements { get; }

    /// <summary>ParameterReturnContentsRequiredToBeUniform: the return value is non-uniform when the argument is.</summary>
    public bool[] ParameterReturnContents { get; }

    /// <summary>PointerParameterMayBeNonUniform: the value the pointer points to may be non-uniform after the call.</summary>
    public bool[] PointerParameterMayBeNonUniform { get; }

    /// <summary>[i][j]: the value pointer parameter i points to after the call depends on the value of parameter j.</summary>
    public bool[][] PointerParameterDependencies { get; }

    /// <summary>[i][j]: the value pointer parameter i points to after the call depends on the value pointer parameter j points to before the call.</summary>
    public bool[][] PointerParameterContentDependencies { get; }
}

/// <summary>
/// The uniformity analysis (https://gpuweb.github.io/gpuweb/wgsl/#uniformity): builds, for each function, a graph whose edges
/// mean "is uniform only if", and reports the calls that require uniformity (barriers, derivatives, implicit-LOD sampling) in
/// control flow or with arguments that may be non-uniform.
/// </summary>
internal sealed class WgslUniformity
{
    /// <summary>
    /// The maximum number of nodes of the graph of a function. The analysis creates a node per variable at the start of each
    /// loop, so a function with thousands of variables and thousands of loops would need hundreds of millions of nodes.
    /// </summary>
    internal const int MaxNodes = 1 << 20;

    /// <summary>
    /// The maximum number of variable values that the analysis of a module copies or merges: the branches, the loops, the
    /// break and the continue statements copy the values of all the variables of the function.
    /// </summary>
    internal const long MaxCopiedValues = 1 << 24;

    private const int MayBeNonUniform = 0;
    private const int CfStart = 1;

    private static readonly WgslSeverity[] Severities = [WgslSeverity.Error, WgslSeverity.Warning, WgslSeverity.Info];

    private readonly WgslDiagnostics _diagnostics;
    private readonly bool _subgroupUniformity;
    private readonly Dictionary<string, WgslSeverity> _moduleFilters = new(StringComparer.Ordinal);
    private readonly List<List<int>> _edges = [];
    private readonly List<Requirement> _requirements = [];
    private readonly List<Dictionary<string, WgslSeverity>> _filters = [];
    private readonly Dictionary<WgslValueDeclaration, int> _lets = [];
    private readonly Dictionary<WgslValueDeclaration, Location> _pointerLets = [];
    private readonly List<LoopContext> _breakTargets = [];
    private readonly List<LoopContext> _continueTargets = [];
    private Dictionary<object, int> _state = [];
    private WgslFunctionDeclaration _function = null!;
    private int[] _parameterNodes = [];
    private int[] _parameterContentNodes = [];
    private int _valueReturn;
    private int[] _pointerReturnNodes = [];
    private long _copiedValues;

    // The subgroup uniformity scope (subgroup_uniformity language feature): the subgroup and quad built-in functions require the
    // uniformity of the subgroup, the barriers and the derivatives have no requirement
    private bool _subgroupScope;

    private WgslUniformity(WgslTranslationUnit unit, WgslDiagnostics diagnostics, bool subgroupUniformity)
    {
        _diagnostics = diagnostics;
        _subgroupUniformity = subgroupUniformity;
        foreach (var control in unit.Diagnostics)
        {
            _moduleFilters[control.Rule] = control.Severity;
        }
    }

    private sealed record Requirement(WgslSeverity Severity, int Node, WgslNode Location, string Message);

    /// <summary>A memory location: a local variable or a pointer parameter (Root), or a module-scope variable (Root null).</summary>
    private sealed record Location(object? Root, bool NonUniformMemory, int Index);

    private sealed class LoopContext
    {
        public List<Dictionary<object, int>> States { get; } = [];

        public List<int> ControlFlows { get; } = [];
    }

    /// <summary>
    /// Analyzes the functions, callees first. With the subgroup_uniformity language feature, the analysis runs once per uniformity
    /// scope: the workgroup (or the draw) for the barriers and the derivatives, the subgroup for the subgroup and quad functions.
    /// </summary>
    public static void Analyze(WgslTranslationUnit unit, List<WgslFunctionDeclaration> functions, WgslDiagnostics diagnostics, bool subgroupUniformity)
    {
        var analysis = new WgslUniformity(unit, diagnostics, subgroupUniformity);
        foreach (var function in functions)
        {
            analysis.AnalyzeFunction(function);
        }

        if (subgroupUniformity && unit.Enables.Exists(static token => token.Text == "subgroups"))
        {
            analysis._subgroupScope = true;
            foreach (var function in functions)
            {
                analysis.AnalyzeFunction(function);
            }
        }
    }

    private WgslFunctionUniformity? GetTags(WgslFunctionDeclaration function) => _subgroupScope ? function.SubgroupUniformity : function.Uniformity;

    private Dictionary<object, int> CopyState(Dictionary<object, int> state)
    {
        _copiedValues += state.Count;
        return new Dictionary<object, int>(state);
    }

    private int NewNode()
    {
        _edges.Add([]);
        return _edges.Count - 1;
    }

    private void Edge(int from, int to)
    {
        if (from != to)
        {
            _edges[from].Add(to);
        }
    }

    private int Join(int a, int b)
    {
        if (a == b)
            return a;

        var node = NewNode();
        Edge(node, a);
        Edge(node, b);
        return node;
    }

    private int Join(int a, int b, int c) => Join(Join(a, b), c);

    // ---- Functions

    private void AnalyzeFunction(WgslFunctionDeclaration function)
    {
        _function = function;
        _edges.Clear();
        _requirements.Clear();
        _lets.Clear();
        _pointerLets.Clear();
        _state = [];
        _filters.Clear();
        _filters.Add(new Dictionary<string, WgslSeverity>(_moduleFilters, StringComparer.Ordinal));
        PushFilters(function.Attributes);

        NewNode(); // MayBeNonUniform
        NewNode(); // CF_start
        _valueReturn = NewNode();
        var count = function.Parameters.Count;
        _parameterNodes = new int[count];
        _parameterContentNodes = new int[count];
        _pointerReturnNodes = new int[count];
        for (var i = 0; i < count; i++)
        {
            var parameter = function.Parameters[i];
            _parameterNodes[i] = NewNode();
            _parameterContentNodes[i] = NewNode();
            _pointerReturnNodes[i] = NewNode();
            if (function.Stage is not null && !IsUniformEntryPointInput(function, i, _subgroupScope))
            {
                Edge(_parameterNodes[i], MayBeNonUniform);
            }

            if (parameter.Type is WgslPointerType)
            {
                _state[parameter] = _parameterContentNodes[i];
            }
        }

        Compound(function.Body, CfStart);
        RecordPointerReturns();

        var tags = new WgslFunctionUniformity(count);
        foreach (var severity in Severities)
        {
            var roots = _requirements.FindAll(requirement => requirement.Severity == severity);
            if (roots.Count == 0)
                continue;

            var reached = Reach(roots.ConvertAll(requirement => requirement.Node));
            if (reached[MayBeNonUniform])
            {
                // Find the first requirement that is not satisfied: the nodes that reach MayBeNonUniform are found once, by a
                // search of the reversed edges, instead of a search from each requirement
                var reaching = ReachBackward(MayBeNonUniform);
                foreach (var requirement in roots)
                {
                    if (reaching[requirement.Node])
                    {
                        var message = requirement.Message + " (https://gpuweb.github.io/gpuweb/wgsl/#uniformity)";
                        if (severity == WgslSeverity.Error)
                        {
                            _diagnostics.Fail(requirement.Location.Offset, requirement.Location.Length, message);
                        }

                        _diagnostics.Add(severity, requirement.Location.Offset, requirement.Location.Length, message);
                        break;
                    }
                }
            }

            if (reached[CfStart])
            {
                tags.CallSiteRequirement ??= severity;
            }

            for (var i = 0; i < count; i++)
            {
                if (reached[_parameterNodes[i]])
                {
                    tags.ParameterRequirements[i] ??= severity;
                }

                if (function.Parameters[i].Type is WgslPointerType && reached[_parameterContentNodes[i]])
                {
                    tags.ParameterContentsRequirements[i] ??= severity;
                }
            }
        }

        var fromReturn = Reach([_valueReturn]);
        tags.ReturnValueMayBeNonUniform = fromReturn[MayBeNonUniform];
        for (var i = 0; i < count; i++)
        {
            tags.ParameterReturnContents[i] = fromReturn[_parameterNodes[i]];
            if (function.Parameters[i].Type is WgslPointerType)
            {
                var fromPointer = Reach([_pointerReturnNodes[i]]);
                tags.PointerParameterMayBeNonUniform[i] = fromPointer[MayBeNonUniform];
                for (var j = 0; j < count; j++)
                {
                    tags.PointerParameterDependencies[i][j] = fromPointer[_parameterNodes[j]];
                    tags.PointerParameterContentDependencies[i][j] = fromPointer[_parameterContentNodes[j]];
                }
            }
        }

        if (_subgroupScope)
        {
            function.SubgroupUniformity = tags;
        }
        else
        {
            function.Uniformity = tags;
        }
    }

    /// <summary>Returns the nodes from which a node is reachable.</summary>
    private bool[] ReachBackward(int target)
    {
        var reversed = new List<int>[_edges.Count];
        for (var node = 0; node < _edges.Count; node++)
        {
            foreach (var next in _edges[node])
            {
                (reversed[next] ??= []).Add(node);
            }
        }

        var visited = new bool[_edges.Count];
        visited[target] = true;
        var stack = new Stack<int>();
        stack.Push(target);
        while (stack.Count > 0)
        {
            if (reversed[stack.Pop()] is not { } previous)
                continue;

            foreach (var node in previous)
            {
                if (!visited[node])
                {
                    visited[node] = true;
                    stack.Push(node);
                }
            }
        }

        return visited;
    }

    private bool[] Reach(List<int> roots)
    {
        var visited = new bool[_edges.Count];
        var stack = new Stack<int>();
        foreach (var root in roots)
        {
            if (!visited[root])
            {
                visited[root] = true;
                stack.Push(root);
            }
        }

        while (stack.Count > 0)
        {
            foreach (var next in _edges[stack.Pop()])
            {
                if (!visited[next])
                {
                    visited[next] = true;
                    stack.Push(next);
                }
            }
        }

        return visited;
    }

    /// <summary>
    /// The built-in values that are uniform: workgroup_id, num_workgroups, num_subgroups, subgroup_size in a compute shader, and
    /// subgroup_id at the subgroup scope (https://gpuweb.github.io/gpuweb/wgsl/#uniformity-function-calls).
    /// </summary>
    private static bool IsUniformEntryPointInput(WgslFunctionDeclaration function, int index, bool subgroupScope)
    {
        bool IsUniformBuiltin(string? name) => name switch
        {
            "workgroup_id" or "num_workgroups" or "num_subgroups" => true,
            "subgroup_size" => function.Stage == WgslShaderStage.Compute,
            "subgroup_id" => subgroupScope,
            _ => false,
        };

        if (function.Parameters[index].Type is WgslStructType structure)
            return structure.Members.TrueForAll(member => IsUniformBuiltin(member.Builtin));

        foreach (var attribute in function.ParameterAttributes[index])
        {
            if (attribute.Name == "builtin" && attribute.Arguments is [WgslIdentifierExpression identifier, ..])
                return IsUniformBuiltin(identifier.Name);
        }

        return false;
    }

    private void RecordPointerReturns()
    {
        for (var i = 0; i < _function.Parameters.Count; i++)
        {
            var parameter = _function.Parameters[i];
            if (parameter.Type is WgslPointerType && _state.TryGetValue(parameter, out var value))
            {
                Edge(_pointerReturnNodes[i], value);
            }
        }
    }

    // ---- Diagnostic filters

    private void PushFilters(List<WgslAttribute> attributes)
    {
        var filters = new Dictionary<string, WgslSeverity>(_filters[^1], StringComparer.Ordinal);
        foreach (var attribute in attributes)
        {
            if (attribute.Name == "diagnostic" && ParseDiagnostic(attribute) is var (severity, rule))
            {
                filters[rule] = severity;
            }
        }

        _filters.Add(filters);
    }

    private void PopFilters() => _filters.RemoveAt(_filters.Count - 1);

    private static (WgslSeverity Severity, string Rule)? ParseDiagnostic(WgslAttribute attribute)
    {
        if (attribute.Arguments.Count < 2 || attribute.Arguments[0] is not WgslIdentifierExpression severityName)
            return null;

        WgslSeverity? severity = severityName.Name switch
        {
            "error" => WgslSeverity.Error,
            "warning" => WgslSeverity.Warning,
            "info" => WgslSeverity.Info,
            "off" => WgslSeverity.Off,
            _ => null,
        };

        var rule = attribute.Arguments[1] switch
        {
            WgslIdentifierExpression identifier => identifier.Name,
            WgslMemberExpression { Base: WgslIdentifierExpression prefix } member => prefix.Name + "." + member.Member,
            _ => null,
        };

        return severity is null || rule is null ? null : (severity.Value, rule);
    }

    private WgslSeverity GetSeverity(string rule) => _filters[^1].TryGetValue(rule, out var severity) ? severity : WgslSeverity.Error;

    private void Require(WgslSeverity severity, int node, WgslNode location, string message)
    {
        if (severity != WgslSeverity.Off)
        {
            _requirements.Add(new Requirement(severity, node, location, message));
        }
    }

    // ---- Statements

    private int Compound(WgslCompoundStatement compound, int cf)
    {
        PushFilters(compound.Attributes);
        foreach (var statement in compound.Statements)
        {
            cf = Statement(statement, cf);
            if (!Behaviors(statement).HasFlag(StatementBehavior.Next))
                break;
        }

        PopFilters();
        return cf;
    }

    private int StatementOnNewStack(WgslStatement statement, int cf) => StackGuard.RunOnNewStack(() => Statement(statement, cf));

    private int Statement(WgslStatement statement, int cf)
    {
        if (!StackGuard.HasSufficientStack)
            return StatementOnNewStack(statement, cf);

        if (statement is WgslCompoundStatement compound)
            return Compound(compound, cf);

        PushFilters(statement.Attributes);
        try
        {
            cf = StatementCore(statement, cf);
        }
        finally
        {
            PopFilters();
        }

        if (_edges.Count > MaxNodes || _copiedValues > MaxCopiedValues)
        {
            _diagnostics.Fail(statement.Offset, statement.Length, $"the function '{_function.Name}' has too many variables, loops and branches for the uniformity analysis");
        }

        return cf;
    }

    private int StatementCore(WgslStatement statement, int cf)
    {
        switch (statement)
        {
            case WgslReturnStatement @return:
            {
                if (@return.Value is { } value)
                {
                    (cf, var v) = Value(value, cf);
                    Edge(_valueReturn, v);
                }

                RecordPointerReturns();
                return cf;
            }

            case WgslIfStatement @if:
                return If(@if, cf);

            case WgslSwitchStatement @switch:
                return Switch(@switch, cf);

            case WgslLoopStatement loop:
                return Loop(cf, condition: null, loop.Body, loop.Continuing, loop.BreakIf, update: null);

            case WgslForStatement @for:
            {
                if (@for.Initializer is { } initializer)
                {
                    cf = Statement(initializer, cf);
                }

                return Loop(cf, @for.Condition, @for.Body, continuing: null, breakIf: null, @for.Update);
            }

            case WgslWhileStatement @while:
                return Loop(cf, @while.Condition, @while.Body, continuing: null, breakIf: null, update: null);

            case WgslBreakStatement:
                if (_breakTargets.Count > 0)
                {
                    _breakTargets[^1].States.Add(CopyState(_state));
                    _breakTargets[^1].ControlFlows.Add(cf);
                }

                return cf;

            case WgslContinueStatement:
                if (_continueTargets.Count > 0)
                {
                    _continueTargets[^1].States.Add(CopyState(_state));
                    _continueTargets[^1].ControlFlows.Add(cf);
                }

                return cf;

            case WgslCallStatement call:
                return Call(call.Call, cf).Cf;

            case WgslDeclarationStatement { Declaration: WgslVariableDeclaration variable }:
            {
                var value = cf;
                if (variable.Initializer is { } initializer)
                {
                    (cf, value) = Value(initializer, cf);
                }

                _state[variable] = value;
                return cf;
            }

            case WgslDeclarationStatement { Declaration: WgslValueDeclaration { Kind: WgslValueKind.Let } let }:
            {
                if (let.Type is WgslPointerType)
                {
                    (cf, var reference) = PointerReference(let.Initializer!, cf);
                    _pointerLets[let] = reference;
                    return cf;
                }

                (cf, var value) = Value(let.Initializer!, cf);
                _lets[let] = value;
                return cf;
            }

            case WgslAssignmentStatement { Target: null } phony:
                return Value(phony.Value, cf).Cf;

            case WgslAssignmentStatement assignment:
            {
                (cf, var reference) = Reference(assignment.Target!, cf);
                (cf, var value) = Value(assignment.Value, cf);
                if (assignment.Operator is not null)
                {
                    value = Join(value, Load(reference, cf));
                }

                Store(reference, assignment.Target!, value, cf);
                return cf;
            }

            case WgslIncrementStatement increment:
            {
                (cf, var reference) = Reference(increment.Target, cf);
                Store(reference, increment.Target, Load(reference, cf), cf);
                return cf;
            }

            default:
                // const declarations, const_assert, discard (demotes the invocation to a helper: no effect on uniformity)
                return cf;
        }
    }

    private int If(WgslIfStatement @if, int cf)
    {
        (cf, var condition) = Value(@if.Condition, cf);
        var before = _state;

        _state = CopyState(before);
        var cfThen = Compound(@if.Then, condition);
        var thenState = _state;
        var thenBehavior = Behaviors(@if.Then);

        _state = CopyState(before);
        var cfElse = @if.Else is { } @else ? Statement(@else, condition) : condition;
        var elseState = _state;
        var elseBehavior = @if.Else is { } elseStatement ? Behaviors(elseStatement) : StatementBehavior.Next;

        var states = new List<Dictionary<object, int>>();
        if (thenBehavior.HasFlag(StatementBehavior.Next))
        {
            states.Add(thenState);
        }

        if (elseBehavior.HasFlag(StatementBehavior.Next))
        {
            states.Add(elseState);
        }

        _state = Merge(before, states);
        if ((thenBehavior | elseBehavior) == StatementBehavior.Next)
            return cf;

        return Join(cfThen, cfElse);
    }

    private int Switch(WgslSwitchStatement @switch, int cf)
    {
        (cf, var selector) = Value(@switch.Selector, cf);
        var before = _state;
        var context = new LoopContext();
        _breakTargets.Add(context);
        PushFilters(@switch.BodyAttributes);
        var exits = new List<int>();
        var behavior = StatementBehavior.None;
        foreach (var clause in @switch.Clauses)
        {
            _state = CopyState(before);
            var cfClause = Compound(clause.Body, selector);
            var clauseBehavior = Behaviors(clause.Body);
            behavior |= clauseBehavior;
            exits.Add(cfClause);
            if (clauseBehavior.HasFlag(StatementBehavior.Next))
            {
                context.States.Add(_state);
            }
        }

        PopFilters();
        _breakTargets.RemoveAt(_breakTargets.Count - 1);
        _state = Merge(before, context.States);

        if (behavior.HasFlag(StatementBehavior.Break))
        {
            behavior = (behavior & ~StatementBehavior.Break) | StatementBehavior.Next;
        }

        if (behavior == StatementBehavior.Next)
            return cf;

        var end = NewNode();
        foreach (var exit in exits)
        {
            Edge(end, exit);
        }

        foreach (var exit in context.ControlFlows)
        {
            Edge(end, exit);
        }

        return end;
    }

    /// <summary>
    /// A loop (https://gpuweb.github.io/gpuweb/wgsl/#uniformity-statements): s1 is the condition and the body, s2 the continuing
    /// statements, the update and the break-if. When s1 can reach the end of an iteration, the start of an iteration (CF') depends
    /// on the end of the previous one. The control flow after the loop is the one before it, unless s1 can return: it is then the
    /// end of s1 when it cannot reach the end of an iteration or when the loop has no continuing statement, CF' otherwise.
    /// </summary>
    private int Loop(int cf, WgslExpression? condition, WgslCompoundStatement body, WgslCompoundStatement? continuing, WgslExpression? breakIf, WgslStatement? update)
    {
        var bodyBehavior = Behaviors(body) | (condition is null ? StatementBehavior.None : StatementBehavior.Break);
        var reachesEnd = (bodyBehavior & (StatementBehavior.Next | StatementBehavior.Continue)) != StatementBehavior.None;
        var hasContinuing = continuing is not null || breakIf is not null || update is not null;
        var returns = bodyBehavior.HasFlag(StatementBehavior.Return);

        // The head of the loop: its control flow and the values of the variables depend on the end of the previous iteration
        var head = NewNode();
        Edge(head, cf);
        var heads = new Dictionary<object, int>();
        var entry = CopyState(_state);
        foreach (var (variable, value) in entry)
        {
            var node = NewNode();
            Edge(node, value);
            heads[variable] = node;
            _state[variable] = node;
        }

        var breaks = new LoopContext();
        var continues = new LoopContext();
        _breakTargets.Add(breaks);
        _continueTargets.Add(continues);

        var bodyCf = head;
        if (condition is not null)
        {
            var (_, conditionValue) = Value(condition, head);
            breaks.States.Add(CopyState(_state));
            breaks.ControlFlows.Add(conditionValue);
            bodyCf = conditionValue;
        }

        var bodyEndCf = Compound(body, bodyCf);
        _breakTargets.RemoveAt(_breakTargets.Count - 1);
        _continueTargets.RemoveAt(_continueTargets.Count - 1);
        if (!reachesEnd)
        {
            // A single iteration: the continuing statements never run
            _state = Merge(entry, breaks.States, heads);
            return returns ? bodyEndCf : cf;
        }

        // The continuing statements run after the end of the body and after the continue statements
        var states = new List<Dictionary<object, int>>(continues.States);
        if (Behaviors(body).HasFlag(StatementBehavior.Next))
        {
            states.Add(_state);
        }

        _state = Merge(entry, states, heads);
        var endCf = bodyEndCf;
        foreach (var continueCf in continues.ControlFlows)
        {
            endCf = Join(endCf, continueCf);
        }

        // A break in the continuing block is invalid: it only contains the break-if
        _breakTargets.Add(breaks);
        if (continuing is not null)
        {
            endCf = Compound(continuing, endCf);
        }

        if (update is not null)
        {
            endCf = Statement(update, endCf);
        }

        if (breakIf is not null)
        {
            var (_, breakValue) = Value(breakIf, endCf);
            breaks.States.Add(CopyState(_state));
            breaks.ControlFlows.Add(breakValue);
            endCf = breakValue;
        }

        _breakTargets.RemoveAt(_breakTargets.Count - 1);

        // The next iteration
        Edge(head, endCf);
        foreach (var (variable, node) in heads)
        {
            if (_state.TryGetValue(variable, out var value))
            {
                Edge(node, value);
            }
        }

        _state = Merge(entry, breaks.States, heads);
        if (!returns)
            return cf;

        return hasContinuing ? head : bodyEndCf;
    }

    /// <summary>The state after the merge of control flows: a variable whose value differs depends on all the values.</summary>
    private Dictionary<object, int> Merge(Dictionary<object, int> fallback, List<Dictionary<object, int>> states, Dictionary<object, int>? loopHeads = null)
    {
        if (states.Count == 0)
            return CopyState(loopHeads ?? fallback);

        if (states.Count == 1)
            return CopyState(states[0]);

        _copiedValues += (long)states[0].Count * states.Count;
        var result = new Dictionary<object, int>();
        foreach (var variable in states[0].Keys)
        {
            var first = states[0][variable];
            var same = states.TrueForAll(state => state.TryGetValue(variable, out var value) && value == first);
            if (same)
            {
                result[variable] = first;
                continue;
            }

            var node = NewNode();
            foreach (var state in states)
            {
                if (state.TryGetValue(variable, out var value))
                {
                    Edge(node, value);
                }
            }

            result[variable] = node;
        }

        return result;
    }

    // ---- Behaviors (https://gpuweb.github.io/gpuweb/wgsl/#behaviors)

    [Flags]
    private enum StatementBehavior : byte
    {
        None = 0,
        Next = 1,
        Break = 2,
        Continue = 4,
        Return = 8,
    }

    private static StatementBehavior Behaviors(WgslStatement statement)
    {
        switch (statement)
        {
            case WgslCompoundStatement compound:
            {
                var behavior = StatementBehavior.Next;
                foreach (var child in compound.Statements)
                {
                    behavior = (behavior & ~StatementBehavior.Next) | Behaviors(child);
                    if (!behavior.HasFlag(StatementBehavior.Next))
                        break;
                }

                return behavior;
            }

            case WgslReturnStatement:
                return StatementBehavior.Return;
            case WgslBreakStatement:
                return StatementBehavior.Break;
            case WgslContinueStatement:
                return StatementBehavior.Continue;
            case WgslIfStatement @if:
                return Behaviors(@if.Then) | (@if.Else is { } @else ? Behaviors(@else) : StatementBehavior.Next);
            case WgslSwitchStatement @switch:
            {
                var behavior = StatementBehavior.None;
                foreach (var clause in @switch.Clauses)
                {
                    behavior |= Behaviors(clause.Body);
                }

                if (behavior.HasFlag(StatementBehavior.Break))
                {
                    behavior = (behavior & ~StatementBehavior.Break) | StatementBehavior.Next;
                }

                return behavior;
            }

            case WgslLoopStatement loop:
            {
                var behavior = Behaviors(loop.Body) | (loop.Continuing is { } continuing ? Behaviors(continuing) : StatementBehavior.None);
                if (loop.BreakIf is not null)
                {
                    behavior |= StatementBehavior.Break;
                }

                return LoopBehavior(behavior);
            }

            case WgslForStatement @for:
                return LoopBehavior(Behaviors(@for.Body) | (@for.Condition is null ? StatementBehavior.None : StatementBehavior.Break));
            case WgslWhileStatement @while:
                return LoopBehavior(Behaviors(@while.Body) | StatementBehavior.Break);
            default:
                return StatementBehavior.Next;
        }
    }

    private static StatementBehavior LoopBehavior(StatementBehavior behavior)
    {
        var result = behavior & ~(StatementBehavior.Next | StatementBehavior.Continue | StatementBehavior.Break);
        if (behavior.HasFlag(StatementBehavior.Break))
        {
            result |= StatementBehavior.Next;
        }

        return result;
    }

    // ---- Expressions

    private (int Cf, int Value) ValueOnNewStack(WgslExpression expression, int cf) => StackGuard.RunOnNewStack(() => Value(expression, cf));

    private (int Cf, int Value) Value(WgslExpression expression, int cf)
    {
        if (!StackGuard.HasSufficientStack)
            return ValueOnNewStack(expression, cf);

        if (expression.Constant is not null || expression.IsOverride)
            return (cf, cf);

        if (expression.Type is WgslReferenceType or WgslSwizzleViewType)
        {
            (cf, var reference) = Reference(expression, cf);
            return (cf, Load(reference, cf));
        }

        switch (expression)
        {
            case WgslParenthesizedExpression parenthesized:
                return Value(parenthesized.Inner, cf);

            case WgslIdentifierExpression identifier:
                return identifier.Resolved switch
                {
                    WgslValueDeclaration { Kind: WgslValueKind.Parameter } parameter => (cf, _parameterNodes[_function.Parameters.IndexOf(parameter)]),
                    WgslValueDeclaration { Kind: WgslValueKind.Let } let when _lets.TryGetValue(let, out var value) => (cf, value),
                    WgslValueDeclaration { Kind: WgslValueKind.Let } let when _pointerLets.TryGetValue(let, out var pointer) => (cf, pointer.Index),
                    _ => (cf, cf),
                };

            case WgslUnaryExpression { Operator: WgslUnaryOperator.AddressOf } addressOf:
            {
                (cf, var reference) = Reference(addressOf.Operand, cf);
                return (cf, reference.Index);
            }

            case WgslUnaryExpression unary:
                return Value(unary.Operand, cf);

            case WgslBinaryExpression { Operator: WgslBinaryOperator.LogicalAnd or WgslBinaryOperator.LogicalOr } shortCircuit:
            {
                var (_, left) = Value(shortCircuit.Left, cf);
                var (_, right) = Value(shortCircuit.Right, left);
                return (cf, Join(left, right));
            }

            case WgslBinaryExpression binary:
            {
                (cf, var left) = Value(binary.Left, cf);
                (cf, var right) = Value(binary.Right, cf);
                return (cf, Join(left, right));
            }

            case WgslIndexExpression index:
            {
                (cf, var value) = Value(index.Base, cf);
                (cf, var indexValue) = Value(index.Index, cf);
                return (cf, Join(value, indexValue));
            }

            case WgslMemberExpression member when member.Base.Type is WgslPointerType:
            {
                // A swizzle of a pointer to a vector loads the components it reads
                (cf, var reference) = PointerReference(member.Base, cf);
                return (cf, Load(reference, cf));
            }

            case WgslMemberExpression member:
                return Value(member.Base, cf);

            case WgslCallExpression call:
                return Call(call, cf);

            default:
                return (cf, cf);
        }
    }

    private (int Cf, Location Reference) ReferenceOnNewStack(WgslExpression expression, int cf) => StackGuard.RunOnNewStack(() => Reference(expression, cf));

    /// <summary>The memory location of a reference expression (a variable, a member or an element of a variable, a dereference).</summary>
    private (int Cf, Location Reference) Reference(WgslExpression expression, int cf)
    {
        if (!StackGuard.HasSufficientStack)
            return ReferenceOnNewStack(expression, cf);

        switch (expression)
        {
            case WgslParenthesizedExpression parenthesized:
                return Reference(parenthesized.Inner, cf);

            case WgslIdentifierExpression { Resolved: WgslVariableDeclaration variable }:
                if (!variable.IsModuleScope)
                    return (cf, new Location(variable, NonUniformMemory: false, cf));

                return (cf, new Location(Root: null, IsNonUniformMemory(variable.AddressSpace, variable.AccessMode), cf));

            case WgslUnaryExpression { Operator: WgslUnaryOperator.Dereference } dereference:
                return PointerReference(dereference.Operand, cf);

            case WgslIndexExpression index:
            {
                var (baseCf, reference) = index.Base.Type is WgslPointerType ? PointerReference(index.Base, cf) : Reference(index.Base, cf);
                (cf, var indexValue) = Value(index.Index, baseCf);
                return (cf, reference with { Index = Join(reference.Index, indexValue) });
            }

            case WgslMemberExpression member:
                return member.Base.Type is WgslPointerType ? PointerReference(member.Base, cf) : Reference(member.Base, cf);

            default:
                return (cf, new Location(Root: null, NonUniformMemory: true, cf));
        }
    }

    /// <summary>The memory location a pointer expression points to.</summary>
    private (int Cf, Location Reference) PointerReference(WgslExpression expression, int cf)
    {
        switch (expression)
        {
            case WgslParenthesizedExpression parenthesized:
                return PointerReference(parenthesized.Inner, cf);

            case WgslUnaryExpression { Operator: WgslUnaryOperator.AddressOf } addressOf:
                return Reference(addressOf.Operand, cf);

            case WgslIdentifierExpression { Resolved: WgslValueDeclaration { Kind: WgslValueKind.Parameter } parameter }:
            {
                var node = _parameterNodes[_function.Parameters.IndexOf(parameter)];
                if (parameter.Type is WgslPointerType { AddressSpace: WgslAddressSpace.Function or WgslAddressSpace.Private })
                    return (cf, new Location(parameter, NonUniformMemory: false, node));

                var pointer = (WgslPointerType)parameter.Type!;
                return (cf, new Location(Root: null, IsNonUniformMemory(pointer.AddressSpace, pointer.AccessMode), node));
            }

            case WgslIdentifierExpression { Resolved: WgslValueDeclaration let } when _pointerLets.TryGetValue(let, out var reference):
                return (cf, reference);

            // A view of a buffer is a memory location of the buffer, at the offset of the arguments
            case WgslCallExpression { Target: WgslBuiltinCallTarget { Function.Name: "bufferView" or "bufferArrayView" } } view:
            {
                (cf, var buffer) = PointerReference(view.Arguments[0], cf);
                var index = buffer.Index;
                for (var i = 1; i < view.Arguments.Count; i++)
                {
                    (cf, var argument) = Value(view.Arguments[i], cf);
                    index = Join(index, argument);
                }

                return (cf, buffer with { Index = index });
            }

            default:
                return (cf, new Location(Root: null, NonUniformMemory: true, cf));
        }
    }

    /// <summary>The memory that other invocations may write: private, workgroup, read-write storage.</summary>
    private static bool IsNonUniformMemory(WgslAddressSpace addressSpace, WgslAccessMode accessMode) => addressSpace switch
    {
        WgslAddressSpace.Uniform or WgslAddressSpace.Handle or WgslAddressSpace.Immediate => false,
        WgslAddressSpace.Storage => accessMode != WgslAccessMode.Read,
        _ => true,
    };

    private int Load(Location reference, int cf)
    {
        if (reference.Root is null)
            return reference.NonUniformMemory ? MayBeNonUniform : Join(cf, reference.Index);

        var value = _state.TryGetValue(reference.Root, out var current) ? current : cf;
        return Join(cf, value, reference.Index);
    }

    private void Store(Location reference, WgslExpression target, int value, int cf)
    {
        if (reference.Root is null)
            return;

        var node = Join(cf, value, reference.Index);

        // A partial write (a member, an element, through a pointer) keeps the other parts of the previous value. The contents
        // of a pointer parameter are a whole for the function: the caller keeps the other parts of a partial pointer
        if (!IsFullReference(target, reference) && _state.TryGetValue(reference.Root, out var previous))
        {
            node = Join(node, previous);
        }

        _state[reference.Root] = node;
    }

    /// <summary>
    /// Whether an assignment writes the whole variable: a full reference, or a full swizzle view, which writes every
    /// component of a whole vector (https://gpuweb.github.io/gpuweb/wgsl/#full-swizzle-view).
    /// </summary>
    private static bool IsFullReference(WgslExpression target, Location reference)
    {
        if (target.Type is WgslSwizzleViewType view)
        {
            var components = WgslChecker.GetSwizzleViewComponents(target);
            if (components.Length != view.Vector.Size || components.Distinct().Count() != components.Length)
                return false;

            target = WgslChecker.GetSwizzleViewVector(target);
            if (target.Type is WgslPointerType)
                return target is WgslIdentifierExpression { Resolved: var pointer } && pointer == reference.Root && reference.Root is WgslValueDeclaration { Kind: WgslValueKind.Parameter };
        }

        return target is WgslIdentifierExpression or WgslParenthesizedExpression { Inner: WgslIdentifierExpression }
            || (target is WgslUnaryExpression { Operator: WgslUnaryOperator.Dereference, Operand: WgslIdentifierExpression { Resolved: var resolved } } && resolved == reference.Root && reference.Root is WgslValueDeclaration { Kind: WgslValueKind.Parameter });
    }

    // ---- Calls

    private (int Cf, int Value) Call(WgslCallExpression call, int cf)
    {
        var count = call.Arguments.Count;
        var values = new int[count];
        var references = new Location?[count];
        for (var i = 0; i < count; i++)
        {
            var argument = call.Arguments[i];
            if (argument.Type is WgslPointerType)
            {
                (cf, var reference) = PointerReference(argument, cf);
                references[i] = reference;
                values[i] = reference.Index;
            }
            else
            {
                (cf, values[i]) = Value(argument, cf);
            }
        }

        var after = NewNode();
        Edge(after, cf);
        var result = NewNode();
        Edge(result, after);

        switch (call.Target)
        {
            case WgslFunctionCallTarget { Function: var function } when GetTags(function) is { } tags:
            {
                if (tags.CallSiteRequirement is { } callSite)
                {
                    Require(callSite, cf, call, $"the call to '{function.Name}' must be in uniform control flow");
                }

                if (tags.ReturnValueMayBeNonUniform)
                {
                    Edge(result, MayBeNonUniform);
                }

                for (var i = 0; i < count; i++)
                {
                    if (tags.ParameterRequirements[i] is { } severity)
                    {
                        Require(severity, values[i], call.Arguments[i], $"the argument {i + 1} of '{function.Name}' must be uniform");
                    }

                    if (tags.ParameterContentsRequirements[i] is { } contentsSeverity && references[i] is { } contents)
                    {
                        Require(contentsSeverity, Load(contents, cf), call.Arguments[i], $"the value the argument {i + 1} of '{function.Name}' points to must be uniform");
                    }

                    if (tags.ParameterReturnContents[i])
                    {
                        Edge(result, values[i]);
                    }
                }

                // The values the pointer arguments point to after the call
                var before = new Dictionary<object, int>();
                foreach (var reference in references)
                {
                    if (reference is { Root: { } referenceRoot } && _state.TryGetValue(referenceRoot, out var value))
                    {
                        before[referenceRoot] = value;
                    }
                }

                for (var i = 0; i < count; i++)
                {
                    if (references[i] is not { Root: { } root })
                        continue;

                    // The tags give the dependency on the value before the call; a pointer to a part of the variable
                    // (&a[i]) leaves the other parts unchanged
                    var node = NewNode();
                    Edge(node, after);
                    if (!IsWholeVariable(call.Arguments[i]) && before.TryGetValue(root, out var previous))
                    {
                        Edge(node, previous);
                    }

                    if (tags.PointerParameterMayBeNonUniform[i])
                    {
                        Edge(node, MayBeNonUniform);
                    }

                    for (var j = 0; j < count; j++)
                    {
                        if (tags.PointerParameterDependencies[i][j])
                        {
                            Edge(node, values[j]);
                        }

                        if (tags.PointerParameterContentDependencies[i][j] && references[j] is { } other)
                        {
                            Edge(node, other.Root is { } otherRoot && before.TryGetValue(otherRoot, out var otherValue) ? otherValue : other.NonUniformMemory ? MayBeNonUniform : after);
                        }
                    }

                    _state[root] = node;
                }

                break;
            }

            case WgslBuiltinCallTarget builtin:
                BuiltinCall(call, builtin, cf, values, references, result);
                break;

            default:
                // Value constructors and conversions
                for (var i = 0; i < count; i++)
                {
                    Edge(result, values[i]);
                }

                break;
        }

        return (after, result);
    }

    private static bool IsWholeVariable(WgslExpression argument)
    {
        while (argument is WgslParenthesizedExpression parenthesized)
        {
            argument = parenthesized.Inner;
        }

        return argument is WgslUnaryExpression { Operator: WgslUnaryOperator.AddressOf, Operand: WgslIdentifierExpression };
    }

    private void BuiltinCall(WgslCallExpression call, WgslBuiltinCallTarget target, int cf, int[] values, Location?[] references, int result)
    {
        var name = call.Callee.Name;
        if (name.StartsWith("subgroup", StringComparison.Ordinal) || name.StartsWith("quad", StringComparison.Ordinal))
        {
            SubgroupCall(call, name, cf, values, result);
            return;
        }

        switch (name)
        {
            case "workgroupBarrier" or "storageBarrier" or "textureBarrier":
                if (!_subgroupScope)
                {
                    Require(WgslSeverity.Error, cf, call, $"'{name}' must only be called from uniform control flow");
                }

                return;

            case "workgroupUniformLoad":
                if (!_subgroupScope)
                {
                    Require(WgslSeverity.Error, cf, call, $"'{name}' must only be called from uniform control flow");
                    Require(WgslSeverity.Error, values[0], call.Arguments[0], $"the pointer argument of '{name}' must be uniform");
                }

                return;

            case "dpdx" or "dpdxCoarse" or "dpdxFine" or "dpdy" or "dpdyCoarse" or "dpdyFine" or "fwidth" or "fwidthCoarse" or "fwidthFine"
                or "textureSample" or "textureSampleBias" or "textureSampleCompare":
                // The derivatives and the implicit level of detail depend on the other invocations of the quad: the result is non-uniform
                if (!_subgroupScope)
                {
                    Require(GetSeverity("derivative_uniformity"), cf, call, $"'{name}' must only be called from uniform control flow");
                }

                Edge(result, MayBeNonUniform);
                return;

            case "atomicStore":
                return;

            case "textureLoad" when target.ParameterTypes[0] is WgslTextureType { Kind: WgslTextureKind.Storage, Access: WgslAccessMode.ReadWrite }:
                Edge(result, MayBeNonUniform);
                return;
        }

        if (name.StartsWith("atomic", StringComparison.Ordinal))
        {
            Edge(result, MayBeNonUniform);
            return;
        }

        for (var i = 0; i < values.Length; i++)
        {
            Edge(result, values[i]);
            if (references[i] is { } reference)
            {
                Edge(result, Load(reference, cf));
            }
        }
    }

    /// <summary>
    /// The subgroup and quad built-in functions (https://gpuweb.github.io/gpuweb/wgsl/#uniformity-function-calls): they require the
    /// uniformity of the subgroup scope (of the workgroup scope without the subgroup_uniformity language feature), the delta and
    /// the mask of the shuffles must be uniform, and the result is uniform only for the reductions at the subgroup scope.
    /// </summary>
    private void SubgroupCall(WgslCallExpression call, string name, int cf, int[] values, int result)
    {
        if (_subgroupScope || !_subgroupUniformity)
        {
            var severity = GetSeverity("subgroup_uniformity");
            Require(severity, cf, call, $"'{name}' must only be called from uniform control flow");
            if (name is "subgroupShuffleUp" or "subgroupShuffleDown" or "subgroupShuffleXor")
            {
                Require(severity, values[1], call.Arguments[1], $"the argument 2 of '{name}' must be uniform");
            }
        }

        var uniformResult = _subgroupScope && name is "subgroupAdd" or "subgroupAll" or "subgroupAnd" or "subgroupAny" or "subgroupBallot" or "subgroupBroadcast"
            or "subgroupBroadcastFirst" or "subgroupMax" or "subgroupMin" or "subgroupMul" or "subgroupOr" or "subgroupXor";
        if (!uniformResult)
        {
            Edge(result, MayBeNonUniform);
        }

        foreach (var value in values)
        {
            Edge(result, value);
        }
    }
}
