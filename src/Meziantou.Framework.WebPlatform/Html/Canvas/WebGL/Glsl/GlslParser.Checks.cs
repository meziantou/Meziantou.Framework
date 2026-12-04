namespace Meziantou.Framework.WebPlatform.Glsl;

internal sealed partial class GlslParser
{
    /// <summary>The checks that need the whole shader: main, the call graph (recursion, stack depth), the static use and the outputs.</summary>
    private void FinishTranslationUnit()
    {
        var end = Peek();
        if (_unit.Main is null || _unit.Main.Body is null)
            Fail(end.Line, "main", "Missing main()");

        var order = SortFunctions(end);
        var called = new HashSet<GlslFunction>(_unit.Functions.SelectMany(f => f.Calls).Concat(_unit.GlobalInitializer.Calls));
        foreach (var function in order)
        {
            if (function.Body is null)
            {
                if (called.Contains(function))
                    Fail(function.Line, function.Name, "function has no body: '" + function.Signature + "'");

                continue;
            }

            var depth = MeasureStatement(function.Body, 1);
            function.StackDepth = depth;
            if (depth > MaxStackDepth)
                Fail(function.Line, function.Name, "Call stack too deep");
        }

        foreach (var declaration in _unit.GlobalDeclarations)
        {
            foreach (var (_, initializer) in declaration.Declarations)
            {
                if (initializer is not null && MeasureExpression(initializer, 1) > MaxStackDepth)
                    Fail(declaration.Line, "=", "Call stack too deep");
            }
        }

        // The static use: the functions reachable from main and from the global initializers
        var reachable = new HashSet<GlslFunction>();
        var pending = new Stack<GlslFunction>();
        pending.Push(_unit.Main);
        pending.Push(_unit.GlobalInitializer);
        while (pending.Count > 0)
        {
            var function = pending.Pop();
            if (!reachable.Add(function))
                continue;

            _unit.UsedVariables.UnionWith(function.References);
            _unit.WrittenVariables.UnionWith(function.Writes);
            foreach (var callee in function.Calls)
                pending.Push(callee);
        }

        if (_stage == GlslShaderStage.Fragment && _version == 100)
        {
            var usesFragColor = false;
            var usesFragData = false;
            foreach (var function in _unit.Functions.Append(_unit.GlobalInitializer))
            {
                foreach (var variable in function.References)
                {
                    usesFragColor |= variable.Name == "gl_FragColor" && variable.Storage == GlslStorage.BuiltIn;
                    usesFragData |= variable.Name == "gl_FragData" && variable.Storage == GlslStorage.BuiltIn;
                }
            }

            if (usesFragColor && usesFragData)
                Fail(end.Line, "gl_FragColor", "cannot use both gl_FragData and gl_FragColor");
        }

        if (_stage == GlslShaderStage.Fragment && _version == 300)
            CheckFragmentOutputs(end);
    }

    private void CheckFragmentOutputs(GlslToken end)
    {
        var outputs = _unit.Globals.Where(v => v.Storage == GlslStorage.FragmentOutput).ToList();
        if (outputs.Count > 1 && outputs.Exists(o => o.Location < 0))
            Fail(outputs.First(o => o.Location < 0).Line, outputs.First(o => o.Location < 0).Name, "must explicitly specify all locations when using multiple fragment outputs");

        var used = new HashSet<int>();
        foreach (var output in outputs)
        {
            var location = Math.Max(output.Location, 0);
            var size = Math.Max(output.Type.ArrayLength, 1);
            if ((long)location + size > Math.Max(1, _options.MaxDrawBuffers))
                Fail(output.Line, output.Name, "output location must be < MAX_DRAW_BUFFERS");

            for (var i = 0; i < size; i++)
            {
                if (!used.Add(location + i))
                    Fail(output.Line, output.Name, "conflicting output locations with previously defined output");
            }
        }

        _ = end;
    }

    /// <summary>Sorts the functions so that the callees come before their callers, and reports the recursions.</summary>
    private List<GlslFunction> SortFunctions(GlslToken end)
    {
        var order = new List<GlslFunction>();
        var state = new Dictionary<GlslFunction, int>();
        foreach (var root in _unit.Functions)
        {
            if (state.ContainsKey(root))
                continue;

            var stack = new Stack<(GlslFunction Function, IEnumerator<GlslFunction> Callees)>();
            state[root] = 1;
            stack.Push((root, root.Calls.GetEnumerator()));
            while (stack.Count > 0)
            {
                var (function, callees) = stack.Peek();
                if (callees.MoveNext())
                {
                    var callee = callees.Current;
                    if (!state.TryGetValue(callee, out var calleeState))
                    {
                        state[callee] = 1;
                        stack.Push((callee, callee.Calls.GetEnumerator()));
                    }
                    else if (calleeState == 1)
                    {
                        Fail(function.Line, function.Name, "Recursive function call in the expression");
                    }

                    continue;
                }

                stack.Pop();
                state[function] = 2;
                order.Add(function);
            }
        }

        foreach (var callee in _unit.GlobalInitializer.Calls)
        {
            if (!state.ContainsKey(callee))
                Fail(end.Line, callee.Name, "function has no body");
        }

        return order;
    }

    private int MeasureStatement(GlslStatement? statement, int depth)
    {
        switch (statement)
        {
            case null:
                return depth;
            case GlslBlockStatement block:
                {
                    var max = depth;
                    foreach (var child in block.Statements)
                        max = Math.Max(max, MeasureStatement(child, depth + 1));

                    return max;
                }

            case GlslExpressionStatement expression:
                return MeasureExpression(expression.Expression, depth + 1);
            case GlslDeclarationStatement declaration:
                {
                    var max = depth;
                    foreach (var (_, initializer) in declaration.Declarations)
                    {
                        if (initializer is not null)
                            max = Math.Max(max, MeasureExpression(initializer, depth + 1));
                    }

                    return max;
                }

            case GlslIfStatement ifStatement:
                return Max(MeasureExpression(ifStatement.Condition, depth + 1), MeasureStatement(ifStatement.Then, depth + 1), MeasureStatement(ifStatement.Else, depth + 1));
            case GlslForStatement forStatement:
                return Max(
                    Max(MeasureStatement(forStatement.Initializer, depth + 1), forStatement.Condition is null ? depth : MeasureExpression(forStatement.Condition, depth + 1), forStatement.Step is null ? depth : MeasureExpression(forStatement.Step, depth + 1)),
                    MeasureStatement(forStatement.Body, depth + 1),
                    depth);
            case GlslWhileStatement whileStatement:
                return Math.Max(MeasureExpression(whileStatement.Condition, depth + 1), MeasureStatement(whileStatement.Body, depth + 1));
            case GlslSwitchStatement switchStatement:
                {
                    var max = MeasureExpression(switchStatement.Selector, depth + 1);
                    foreach (var child in switchStatement.Body)
                        max = Math.Max(max, MeasureStatement(child, depth + 1));

                    return max;
                }

            case GlslJumpStatement { Value: { } value }:
                return MeasureExpression(value, depth + 1);
            default:
                return depth;
        }
    }

    private static int Max(int a, int b, int c) => Math.Max(a, Math.Max(b, c));

    private int MeasureExpression(GlslExpression expression, int depth)
    {
        if (!expression.HasCall)
            return depth + expression.Depth;

        var max = depth;
        switch (expression)
        {
            case GlslCallExpression call:
                max = Math.Max(max, depth + 1 + call.Function.StackDepth);
                foreach (var argument in call.Arguments)
                    max = Math.Max(max, MeasureExpression(argument, depth + 1));

                break;
            case GlslBuiltinCallExpression call:
                foreach (var argument in call.Arguments)
                    max = Math.Max(max, MeasureExpression(argument, depth + 1));

                break;
            case GlslConstructorExpression constructor:
                foreach (var argument in constructor.Arguments)
                    max = Math.Max(max, MeasureExpression(argument, depth + 1));

                break;
            case GlslBinaryExpression binary:
                max = Math.Max(MeasureExpression(binary.Left, depth + 1), MeasureExpression(binary.Right, depth + 1));
                break;
            case GlslAssignmentExpression assignment:
                max = Math.Max(MeasureExpression(assignment.Target, depth + 1), MeasureExpression(assignment.Value, depth + 1));
                break;
            case GlslSequenceExpression sequence:
                max = Math.Max(MeasureExpression(sequence.Left, depth + 1), MeasureExpression(sequence.Right, depth + 1));
                break;
            case GlslUnaryExpression unary:
                max = MeasureExpression(unary.Operand, depth + 1);
                break;
            case GlslConditionalExpression conditional:
                max = Max(MeasureExpression(conditional.Condition, depth + 1), MeasureExpression(conditional.WhenTrue, depth + 1), MeasureExpression(conditional.WhenFalse, depth + 1));
                break;
            case GlslIndexExpression index:
                max = Math.Max(MeasureExpression(index.Base, depth + 1), MeasureExpression(index.Index, depth + 1));
                break;
            case GlslFieldExpression field:
                max = MeasureExpression(field.Base, depth + 1);
                break;
            case GlslSwizzleExpression swizzle:
                max = MeasureExpression(swizzle.Base, depth + 1);
                break;
        }

        return max;
    }
}
