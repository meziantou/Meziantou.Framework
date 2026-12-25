using Meziantou.Framework.WebPlatform.Infra;

namespace Meziantou.Framework.WebPlatform.Wgsl;

/// <summary>
/// The alias analysis (https://gpuweb.github.io/gpuweb/wgsl/#alias-analysis): a function call must not pass two pointers with
/// the same root identifier, or a pointer to a module-scope variable that the callee also accesses, when the callee writes
/// through one of them and accesses the other.
/// </summary>
internal sealed class WgslAliasAnalysis
{
    private readonly Dictionary<WgslFunctionDeclaration, FunctionAccesses> _functions = [];
    private readonly WgslDiagnostics _diagnostics;
    private Dictionary<WgslDeclaration, Access> _accesses = [];

    private WgslAliasAnalysis(WgslDiagnostics diagnostics)
    {
        _diagnostics = diagnostics;
    }

    [Flags]
    private enum Access : byte
    {
        None = 0,
        Read = 1,
        Write = 2,
    }

    /// <summary>
    /// The accesses of a function: through its pointer parameters, and to the module-scope variables, without the accesses of its
    /// callees (a copy per function would be quadratic in the length of a chain of calls: see <see cref="AccessesGlobal"/>).
    /// </summary>
    private sealed record FunctionAccesses(Access[] Parameters, Dictionary<WgslDeclaration, Access> Globals);

    /// <summary>Checks the calls of the functions, sorted so that the callees come first.</summary>
    public static void Analyze(IReadOnlyList<WgslFunctionDeclaration> functions, WgslDiagnostics diagnostics)
    {
        var analysis = new WgslAliasAnalysis(diagnostics);
        foreach (var function in functions)
        {
            analysis.AnalyzeFunction(function);
        }
    }

    private void AnalyzeFunction(WgslFunctionDeclaration function)
    {
        _accesses = [];
        VisitStatement(function.Body);

        var parameters = new Access[function.Parameters.Count];
        for (var i = 0; i < parameters.Length; i++)
        {
            parameters[i] = _accesses.GetValueOrDefault(function.Parameters[i]);
        }

        var globals = new Dictionary<WgslDeclaration, Access>();
        foreach (var (root, access) in _accesses)
        {
            if (root.IsModuleScope)
            {
                globals[root] = access;
            }
        }

        _functions[function] = new FunctionAccesses(parameters, globals);
    }

    private void VisitStatementOnNewStack(WgslStatement? statement)
        => StackGuard.RunOnNewStack(() =>
        {
            VisitStatement(statement);
            return true;
        });

    private void VisitStatement(WgslStatement? statement)
    {
        if (!StackGuard.HasSufficientStack)
        {
            VisitStatementOnNewStack(statement);
            return;
        }

        switch (statement)
        {
            case WgslCompoundStatement compound:
                foreach (var child in compound.Statements)
                {
                    VisitStatement(child);
                }

                break;

            case WgslReturnStatement { Value: { } value }:
                VisitValue(value);
                break;

            case WgslIfStatement statementIf:
                VisitValue(statementIf.Condition);
                VisitStatement(statementIf.Then);
                VisitStatement(statementIf.Else);
                break;

            case WgslSwitchStatement statementSwitch:
                VisitValue(statementSwitch.Selector);
                foreach (var clause in statementSwitch.Clauses)
                {
                    VisitStatement(clause.Body);
                }

                break;

            case WgslLoopStatement loop:
                VisitStatement(loop.Body);
                VisitStatement(loop.Continuing);
                if (loop.BreakIf is not null)
                {
                    VisitValue(loop.BreakIf);
                }

                break;

            case WgslForStatement statementFor:
                VisitStatement(statementFor.Initializer);
                if (statementFor.Condition is not null)
                {
                    VisitValue(statementFor.Condition);
                }

                VisitStatement(statementFor.Update);
                VisitStatement(statementFor.Body);
                break;

            case WgslWhileStatement statementWhile:
                VisitValue(statementWhile.Condition);
                VisitStatement(statementWhile.Body);
                break;

            case WgslCallStatement call:
                VisitCall(call.Call);
                break;

            case WgslDeclarationStatement { Declaration: WgslVariableDeclaration { Initializer: { } initializer } }:
                VisitValue(initializer);
                break;

            case WgslDeclarationStatement { Declaration: WgslValueDeclaration { Initializer: { } initializer } }:
                VisitValue(initializer);
                break;

            case WgslAssignmentStatement assignment:
                VisitValue(assignment.Value);
                if (assignment.Target is { } target)
                {
                    // A compound assignment reads the target before writing it
                    Mark(target, assignment.Operator is null ? Access.Write : Access.Read | Access.Write);
                    VisitView(target);
                }

                break;

            case WgslIncrementStatement increment:
                Mark(increment.Target, Access.Read | Access.Write);
                VisitView(increment.Target);
                break;
        }
    }

    private void VisitValueOnNewStack(WgslExpression expression)
        => StackGuard.RunOnNewStack(() =>
        {
            VisitValue(expression);
            return true;
        });

    /// <summary>Visits an expression whose value is used: a memory view is loaded (the load rule).</summary>
    private void VisitValue(WgslExpression expression)
    {
        if (!StackGuard.HasSufficientStack)
        {
            VisitValueOnNewStack(expression);
            return;
        }

        if (expression.Type is WgslReferenceType or WgslSwizzleViewType)
        {
            Mark(expression, Access.Read);
            VisitViewOperands(expression);
            return;
        }

        switch (expression)
        {
            case WgslParenthesizedExpression parenthesized:
                VisitValue(parenthesized.Inner);
                break;

            case WgslCallExpression call:
                VisitCall(call);
                break;

            case WgslIndexExpression index:
                VisitView(index.Base);
                VisitValue(index.Index);
                break;

            case WgslMemberExpression member:
                // A swizzle of several components is a value: it loads the memory view it is applied to
                if (member.Base.Type is WgslPointerType)
                {
                    Mark(member.Base, Access.Read);
                }

                VisitValue(member.Base);
                break;

            case WgslUnaryExpression { Operator: WgslUnaryOperator.AddressOf } unary:
                VisitView(unary.Operand);
                break;

            case WgslUnaryExpression unary:
                VisitValue(unary.Operand);
                break;

            case WgslBinaryExpression binary:
                VisitValue(binary.Left);
                VisitValue(binary.Right);
                break;
        }
    }

    private void VisitViewOnNewStack(WgslExpression expression)
        => StackGuard.RunOnNewStack(() =>
        {
            VisitView(expression);
            return true;
        });

    /// <summary>Visits an expression whose memory view is used without being loaded or stored (the operand of <c>&amp;</c>, the base of an access).</summary>
    private void VisitView(WgslExpression expression)
    {
        if (!StackGuard.HasSufficientStack)
        {
            VisitViewOnNewStack(expression);
            return;
        }

        if (expression.Type is WgslReferenceType or WgslSwizzleViewType)
        {
            VisitViewOperands(expression);
        }
        else
        {
            VisitValue(expression);
        }
    }

    private void VisitViewOperands(WgslExpression expression)
    {
        switch (expression)
        {
            case WgslParenthesizedExpression parenthesized:
                VisitView(parenthesized.Inner);
                break;

            case WgslIndexExpression index:
                VisitView(index.Base);
                VisitValue(index.Index);
                break;

            case WgslMemberExpression member:
                VisitView(member.Base);
                break;

            case WgslUnaryExpression unary:
                VisitValue(unary.Operand);
                break;
        }
    }

    private void VisitCall(WgslCallExpression call)
    {
        foreach (var argument in call.Arguments)
        {
            VisitValue(argument);
        }

        switch (call.Target)
        {
            case WgslFunctionCallTarget { Function: var function } when _functions.TryGetValue(function, out var callee):
                CheckCall(call, function, callee);
                break;

            case WgslBuiltinCallTarget { Function.Name: var name } when call.Arguments.Count > 0:
                // The atomic functions other than atomicLoad modify the atomic, workgroupUniformLoad reads its operand
                if (name.StartsWith("atomic", StringComparison.Ordinal))
                {
                    Mark(call.Arguments[0], name == "atomicLoad" ? Access.Read : Access.Read | Access.Write);
                }
                else if (name == "workgroupUniformLoad")
                {
                    Mark(call.Arguments[0], Access.Read);
                }

                break;
        }
    }

    private void CheckCall(WgslCallExpression call, WgslFunctionDeclaration function, FunctionAccesses callee)
    {
        var roots = new WgslDeclaration?[call.Arguments.Count];
        for (var i = 0; i < roots.Length && i < callee.Parameters.Length; i++)
        {
            if (function.Parameters[i].Type is not WgslPointerType)
                continue;

            var root = GetRoot(call.Arguments[i]);
            roots[i] = root;
            var access = callee.Parameters[i];
            if (root is null || access == Access.None)
                continue;

            if (root.IsModuleScope && AccessesGlobal(function, root, access))
            {
                ReportAliasing(call.Arguments[i], root);
            }

            for (var j = 0; j < i; j++)
            {
                if (roots[j] == root && Conflicts(access, callee.Parameters[j]))
                {
                    ReportAliasing(call.Arguments[i], root);
                }
            }

            MarkRoot(root, access);
        }
    }

    // The collections of the walks of the call graph, for each call
    private readonly HashSet<WgslFunctionDeclaration> _visitedFunctions = [];
    private readonly Stack<HashSet<WgslFunctionDeclaration>.Enumerator> _visitedCallees = new();

    /// <summary>Whether a function or its callees have an access to a module-scope variable that conflicts with the access of a pointer argument.</summary>
    private bool AccessesGlobal(WgslFunctionDeclaration function, WgslDeclaration global, Access access)
    {
        foreach (var reachable in function.GetReachableFunctions(_visitedFunctions, _visitedCallees))
        {
            if (Conflicts(access, _functions[reachable].Globals.GetValueOrDefault(global)))
                return true;
        }

        return false;
    }

    private void ReportAliasing(WgslExpression argument, WgslDeclaration root)
    {
        _diagnostics.Fail(argument.Offset, argument.Length, $"invalid aliased pointer argument: '{root.Name}' is written through one of the aliases and accessed through another");
    }

    private static bool Conflicts(Access a, Access b) => a != Access.None && b != Access.None && ((a | b) & Access.Write) != Access.None;

    private void Mark(WgslExpression expression, Access access)
    {
        if (GetRoot(expression) is { } root)
        {
            MarkRoot(root, access);
        }
    }

    private void MarkRoot(WgslDeclaration root, Access access) => _accesses[root] = _accesses.GetValueOrDefault(root) | access;

    /// <summary>The root identifier of a memory view or of a pointer: the variable or the pointer parameter (https://gpuweb.github.io/gpuweb/wgsl/#root-identifier).</summary>
    private static WgslDeclaration? GetRoot(WgslExpression expression)
    {
        while (true)
        {
            switch (expression)
            {
                case WgslIdentifierExpression { Resolved: WgslVariableDeclaration variable }:
                    return variable;

                case WgslIdentifierExpression { Resolved: WgslValueDeclaration { Kind: WgslValueKind.Parameter, Type: WgslPointerType } parameter }:
                    return parameter;

                case WgslIdentifierExpression { Resolved: WgslValueDeclaration { Kind: WgslValueKind.Let, Type: WgslPointerType, Initializer: { } initializer } }:
                    expression = initializer;
                    break;

                case WgslParenthesizedExpression parenthesized:
                    expression = parenthesized.Inner;
                    break;

                case WgslIndexExpression index:
                    expression = index.Base;
                    break;

                case WgslMemberExpression member:
                    expression = member.Base;
                    break;

                case WgslUnaryExpression { Operator: WgslUnaryOperator.AddressOf or WgslUnaryOperator.Dereference } unary:
                    expression = unary.Operand;
                    break;

                default:
                    return null;
            }
        }
    }
}
