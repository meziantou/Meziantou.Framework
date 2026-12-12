using Meziantou.Framework.WebPlatform.Infra;

namespace Meziantou.Framework.WebPlatform.Wgsl;

internal sealed partial class WgslChecker
{
    /// <summary>The behaviors of a statement (https://gpuweb.github.io/gpuweb/wgsl/#behaviors).</summary>
    [Flags]
    private enum Behavior : byte
    {
        None = 0,
        Next = 1,
        Break = 2,
        Continue = 4,
        Return = 8,
    }

    /// <summary>The innermost constructs that a break or a continue may target.</summary>
    private enum Construct : byte
    {
        Loop,
        Switch,
        Continuing,
    }

    /// <summary>
    /// The minimum that the implementations support for the combined byte-size of the variables of the private and of the
    /// function address spaces (https://gpuweb.github.io/gpuweb/wgsl/#limits).
    /// </summary>
    internal const int MaxAddressSpaceBytes = 8192;

    /// <summary>
    /// The maximum combined byte-size of the variables of the private address space statically accessed by a shader: twice the
    /// minimum of the specification (https://gpuweb.github.io/gpuweb/wgsl/#limits), as the GPUs run shaders with more than
    /// 8192 bytes of private variables.
    /// </summary>
    internal const int MaxPrivateVariableBytes = 2 * MaxAddressSpaceBytes;

    /// <summary>
    /// The maximum combined byte-size of the variables of the function address space declared in a function: twice the minimum of
    /// the specification (https://gpuweb.github.io/gpuweb/wgsl/#limits), so a function with an array of 8192 bytes can also
    /// declare its loop counters, as on the GPUs.
    /// </summary>
    internal const int MaxFunctionVariableBytes = 2 * MaxAddressSpaceBytes;

    private readonly List<Construct> _constructs = [];

    /// <summary>The number of continue statements that target each enclosing loop, innermost last.</summary>
    private readonly List<int> _continueCounts = [];

    /// <summary>
    /// The declarations of a loop body after a continue statement, while its continuing block is checked: the continuing block
    /// cannot use them (https://gpuweb.github.io/gpuweb/wgsl/#continue-statement).
    /// </summary>
    private HashSet<WgslDeclaration> _bypassedDeclarations = [];

    /// <summary>The combined byte-size of the variables declared in the function being checked.</summary>
    private long _functionVariableBytes;

    private void CheckFunctionBody(WgslFunctionDeclaration function)
    {
        _function = function;
        _functionVariableBytes = 0;
        PushScope();
        foreach (var parameter in function.Parameters)
        {
            Declare(parameter);
        }

        var behavior = CheckCompound(function.Body, newScope: false);
        PopScope();
        _function = null;

        if (_functionVariableBytes > MaxFunctionVariableBytes)
        {
            _diagnostics.Fail(function.NameOffset, function.Name.Length, $"the variables of the function '{function.Name}' use {_functionVariableBytes} bytes of the function address space, more than {MaxFunctionVariableBytes}");
        }

        if (function.ReturnType is not null && behavior.HasFlag(Behavior.Next))
        {
            _diagnostics.Fail(function.NameOffset, function.Name.Length, $"the function '{function.Name}' must end with a return statement");
        }
    }

    private Behavior CheckCompound(WgslCompoundStatement compound, bool newScope = true)
    {
        CheckStatementAttributes(compound);
        if (newScope)
        {
            PushScope();
        }

        var behavior = Behavior.Next;
        foreach (var statement in compound.Statements)
        {
            var statementBehavior = CheckStatement(statement);
            if (behavior.HasFlag(Behavior.Next))
            {
                behavior = (behavior & ~Behavior.Next) | statementBehavior;
            }
        }

        if (newScope)
        {
            PopScope();
        }

        return behavior;
    }

    private void CheckStatementAttributes(WgslStatement statement)
    {
        foreach (var attribute in statement.Attributes)
        {
            if (attribute.Name != "diagnostic")
            {
                _diagnostics.Fail(attribute.Offset, attribute.Length, $"the attribute '{attribute.Name}' is not valid on a statement");
            }

            CheckDiagnosticAttribute(attribute);
        }
    }

    private Behavior CheckStatementOnNewStack(WgslStatement statement) => StackGuard.RunOnNewStack(() => CheckStatement(statement));

    private Behavior CheckStatement(WgslStatement statement)
    {
        if (!StackGuard.HasSufficientStack)
            return CheckStatementOnNewStack(statement);

        switch (statement)
        {
            case WgslCompoundStatement compound:
                return CheckCompound(compound);

            case WgslReturnStatement @return:
                CheckReturn(@return);
                return Behavior.Return;

            case WgslIfStatement @if:
            {
                CheckStatementAttributes(@if);
                CheckCondition(@if.Condition);
                var behavior = CheckCompound(@if.Then);
                behavior |= @if.Else is { } @else ? CheckStatement(@else) : Behavior.Next;
                return behavior;
            }

            case WgslSwitchStatement @switch:
                return CheckSwitch(@switch);

            case WgslLoopStatement loop:
                return CheckLoop(loop);

            case WgslForStatement @for:
                return CheckFor(@for);

            case WgslWhileStatement @while:
            {
                CheckStatementAttributes(@while);
                CheckCondition(@while.Condition);
                _constructs.Add(Construct.Loop);
                _continueCounts.Add(0);
                var behavior = CheckCompound(@while.Body);
                _continueCounts.RemoveAt(_continueCounts.Count - 1);
                _constructs.RemoveAt(_constructs.Count - 1);
                return LoopBehavior(@while, behavior | Behavior.Break);
            }

            case WgslBreakStatement @break:
                if (_constructs.Count == 0 || _constructs[^1] == Construct.Continuing)
                {
                    _diagnostics.Fail(@break.Offset, @break.Length, "'break' must be inside a loop or a switch statement");
                }

                return Behavior.Break;

            case WgslContinueStatement @continue:
            {
                // The innermost loop, ignoring the switch statements, must not be a continuing block
                var target = _constructs.FindLast(construct => construct != Construct.Switch);
                if (!_constructs.Exists(construct => construct != Construct.Switch) || target == Construct.Continuing)
                {
                    _diagnostics.Fail(@continue.Offset, @continue.Length, "'continue' must be inside a loop body");
                }
                else
                {
                    _continueCounts[^1]++;
                }

                return Behavior.Continue;
            }

            case WgslDiscardStatement discard:
                _function!.TransitiveBuiltins.Add("discard");
                _ = discard;
                return Behavior.Next;

            case WgslCallStatement callStatement:
            {
                var type = CheckExpression(callStatement.Call);
                if (IsMustUse(callStatement.Call))
                {
                    _diagnostics.Fail(callStatement.Offset, callStatement.Length, $"the result of '{callStatement.Call.Callee.Name}' must be used");
                }

                _ = type;
                return Behavior.Next;
            }

            case WgslDeclarationStatement declaration:
                CheckLocalDeclaration(declaration.Declaration);
                return Behavior.Next;

            case WgslAssignmentStatement assignment:
                CheckAssignment(assignment);
                return Behavior.Next;

            case WgslIncrementStatement increment:
                CheckIncrement(increment);
                return Behavior.Next;

            case WgslConstAssertStatement assertion:
                CheckConstAssert(assertion);
                return Behavior.Next;

            default:
                throw new InvalidOperationException("Unknown statement");
        }
    }

    private bool IsMustUse(WgslCallExpression call) => call.Target switch
    {
        WgslFunctionCallTarget function => function.Function.Attributes.Exists(attribute => attribute.Name == "must_use"),
        WgslConstructorCallTarget => true,
        WgslBuiltinCallTarget builtin => builtin.ReturnType is not null && !builtin.Function.IsCallStatementAllowed,
        _ => false,
    };

    private void CheckCondition(WgslExpression condition)
    {
        var type = CheckValueExpression(condition);
        if (type is not WgslScalarType { Kind: WgslScalarKind.Bool })
        {
            _diagnostics.Fail(condition.Offset, condition.Length, $"the condition must be a bool, found {type.Name}");
        }
    }

    private void CheckReturn(WgslReturnStatement statement)
    {
        if (_constructs.Contains(Construct.Continuing))
        {
            _diagnostics.Fail(statement.Offset, statement.Length, "'return' is not allowed in a continuing block");
        }

        var returnType = _function!.ReturnType;
        if (statement.Value is { } value)
        {
            var type = CheckValueExpression(value);
            if (returnType is null)
            {
                _diagnostics.Fail(value.Offset, value.Length, $"the function '{_function.Name}' does not return a value");
            }

            _ = type;
            ConvertTo(value, returnType);
        }
        else if (returnType is not null)
        {
            _diagnostics.Fail(statement.Offset, statement.Length, $"the function '{_function.Name}' must return a value of type {returnType.Name}");
        }
    }

    private Behavior CheckSwitch(WgslSwitchStatement statement)
    {
        CheckStatementAttributes(statement);
        var selectorType = CheckValueExpression(statement.Selector);
        if (selectorType is not WgslScalarType { IsInteger: true })
        {
            _diagnostics.Fail(statement.Selector.Offset, statement.Selector.Length, $"the selector of a switch statement must be an integer, found {selectorType.Name}");
        }

        // The selector and the case selectors are converted to their common type
        var types = new List<WgslType> { selectorType };
        foreach (var clause in statement.Clauses)
        {
            foreach (var selector in clause.Selectors)
            {
                if (selector is null)
                    continue;

                var type = CheckValueExpression(selector);
                if (selector.Constant is null)
                {
                    _diagnostics.Fail(selector.Offset, selector.Length, "a case selector must be a const-expression");
                }

                types.Add(type);
            }
        }

        var common = CommonTypeOf(statement.Selector, types);
        if (common is not WgslScalarType { IsInteger: true })
        {
            _diagnostics.Fail(statement.Selector.Offset, statement.Selector.Length, "the case selectors must have the type of the selector");
        }

        if (common.IsAbstract)
        {
            common = WgslScalarType.I32;
        }

        ConvertTo(statement.Selector, common);
        var values = new HashSet<long>();
        var defaults = 0;
        var behavior = Behavior.None;
        foreach (var clause in statement.Clauses)
        {
            foreach (var selector in clause.Selectors)
            {
                if (selector is null)
                {
                    defaults++;
                    clause.SelectorValues.Add(null);
                    continue;
                }

                ConvertTo(selector, common);
                var value = ((WgslScalarConst)selector.Constant!).Int;
                if (!values.Add(value))
                {
                    _diagnostics.Fail(selector.Offset, selector.Length, $"duplicate case selector {value}");
                }

                clause.SelectorValues.Add(value);
            }

            _constructs.Add(Construct.Switch);
            behavior |= CheckCompound(clause.Body);
            _constructs.RemoveAt(_constructs.Count - 1);
        }

        if (defaults != 1)
        {
            _diagnostics.Fail(statement.Offset, statement.Length, defaults == 0 ? "a switch statement must have a default clause" : "a switch statement must have only one default clause");
        }

        // A break exits the switch statement
        if (behavior.HasFlag(Behavior.Break))
        {
            behavior = (behavior & ~Behavior.Break) | Behavior.Next;
        }

        return behavior;
    }

    private Behavior CheckLoop(WgslLoopStatement loop)
    {
        CheckStatementAttributes(loop);
        PushScope();
        _constructs.Add(Construct.Loop);
        _continueCounts.Add(0);
        var behavior = Behavior.Next;
        var bypassedDeclarations = new HashSet<WgslDeclaration>();
        CheckStatementAttributes(loop.Body);
        foreach (var statement in loop.Body.Statements)
        {
            if (_continueCounts[^1] > 0 && statement is WgslDeclarationStatement declarationStatement)
            {
                bypassedDeclarations.Add(declarationStatement.Declaration);
            }

            var statementBehavior = CheckStatement(statement);
            if (behavior.HasFlag(Behavior.Next))
            {
                behavior = (behavior & ~Behavior.Next) | statementBehavior;
            }
        }

        _continueCounts.RemoveAt(_continueCounts.Count - 1);
        _constructs.RemoveAt(_constructs.Count - 1);

        // The continuing block sees the declarations of the body
        if (loop.Continuing is { } continuing)
        {
            var outerBypassedDeclarations = _bypassedDeclarations;
            _bypassedDeclarations = [.. outerBypassedDeclarations, .. bypassedDeclarations];
            _constructs.Add(Construct.Continuing);
            var continuingBehavior = CheckCompound(continuing);
            if (loop.BreakIf is { } breakIf)
            {
                PushScope();
                foreach (var statement in continuing.Statements)
                {
                    if (statement is WgslDeclarationStatement declaration)
                    {
                        _scopes[^1][declaration.Declaration.Name] = declaration.Declaration;
                    }
                }

                CheckCondition(breakIf);
                PopScope();
                continuingBehavior |= Behavior.Break;
            }

            _constructs.RemoveAt(_constructs.Count - 1);
            _bypassedDeclarations = outerBypassedDeclarations;
            behavior |= continuingBehavior;
        }

        PopScope();
        return LoopBehavior(loop, behavior);
    }

    // A loop that neither breaks nor returns has no behavior: it is an error (https://gpuweb.github.io/gpuweb/wgsl/#behaviors-rules)
    private Behavior LoopBehavior(WgslStatement loop, Behavior behavior)
    {
        if (behavior.HasFlag(Behavior.Break))
            return (behavior | Behavior.Next) & ~(Behavior.Break | Behavior.Continue);

        var result = behavior & ~(Behavior.Continue | Behavior.Next);
        if (result == Behavior.None)
        {
            _diagnostics.Fail(loop.Offset, loop.Length, "the loop never ends: it has no 'break' and no 'return'");
        }

        return result;
    }

    private Behavior CheckFor(WgslForStatement statement)
    {
        CheckStatementAttributes(statement);
        PushScope();
        if (statement.Initializer is { } initializer)
        {
            CheckStatement(initializer);
        }

        if (statement.Condition is { } condition)
        {
            CheckCondition(condition);
        }

        _constructs.Add(Construct.Loop);
        _continueCounts.Add(0);
        var behavior = CheckCompound(statement.Body);
        _continueCounts.RemoveAt(_continueCounts.Count - 1);
        _constructs.RemoveAt(_constructs.Count - 1);
        if (statement.Update is { } update)
        {
            _constructs.Add(Construct.Continuing);
            CheckStatement(update);
            _constructs.RemoveAt(_constructs.Count - 1);
        }

        PopScope();
        if (statement.Condition is not null)
        {
            behavior |= Behavior.Break;
        }

        return LoopBehavior(statement, behavior);
    }

    private void CheckLocalDeclaration(WgslDeclaration declaration)
    {
        switch (declaration)
        {
            case WgslVariableDeclaration variable:
            {
                var (addressSpace, accessMode) = GetAddressSpace(variable);
                if (addressSpace != WgslAddressSpace.Function)
                {
                    _diagnostics.Fail(variable.Offset, variable.Length, "a variable declared in a function must be in the function address space");
                }

                var type = variable.TypeExpression is { } typeExpression ? ResolveType(typeExpression) : null;
                if (variable.Initializer is { } initializer)
                {
                    CheckValueExpression(initializer);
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
                    _diagnostics.Fail(variable.Offset, variable.Length, "a variable must have a type or an initializer");
                }

                CheckVariableType(variable, addressSpace, type, ref accessMode);
                variable.AddressSpace = addressSpace;
                variable.AccessMode = accessMode;
                variable.StoreType = type;
                _functionVariableBytes += WgslLayout.SizeOf(type!);
                Declare(variable);
                break;
            }

            case WgslValueDeclaration { Kind: WgslValueKind.Const } constant:
                CheckConstDeclaration(constant);
                Declare(constant);
                break;

            case WgslValueDeclaration { Kind: WgslValueKind.Let } let:
            {
                var initializer = let.Initializer!;
                CheckValueExpression(initializer);
                WgslType type;
                if (let.TypeExpression is { } typeExpression)
                {
                    type = ResolveType(typeExpression);
                    if (type is WgslPointerType)
                    {
                        if (!ValueType(initializer).Equals(type))
                        {
                            _diagnostics.Fail(initializer.Offset, initializer.Length, $"cannot convert a value of type {ValueType(initializer).Name} to {type.Name}");
                        }
                    }
                    else
                    {
                        ConvertTo(initializer, type);
                    }
                }
                else
                {
                    type = Concretize(initializer);
                }

                if (!type.IsConstructible && type is not WgslPointerType && !(type is WgslTextureType or WgslSamplerType && HasLanguageFeature("texture_and_sampler_let")))
                {
                    _diagnostics.Fail(let.Offset, let.Length, $"the type {type.Name} cannot be used for a let declaration");
                }

                // A let declaration is never a const-expression, even when its initializer is
                let.Type = type;
                Declare(let);
                break;
            }

            default:
                _diagnostics.Fail(declaration.Offset, declaration.Length, "invalid declaration in a function");
                break;
        }
    }

    private void CheckAssignment(WgslAssignmentStatement assignment)
    {
        if (assignment.Target is null)
        {
            // A phony assignment evaluates the expression
            var type = CheckValueExpression(assignment.Value);
            if (!type.IsConstructible && type is not (WgslPointerType or WgslTextureType or WgslSamplerType))
            {
                _diagnostics.Fail(assignment.Value.Offset, assignment.Value.Length, $"a value of type {type.Name} cannot be assigned to '_'");
            }

            return;
        }

        var reference = CheckWritableReference(assignment.Target);
        var valueType = CheckValueExpression(assignment.Value);

        // A swizzle assignment writes each component once (https://gpuweb.github.io/gpuweb/wgsl/#swizzle-assignment-section)
        if (assignment.Target.Type is WgslSwizzleViewType)
        {
            var components = GetSwizzleViewComponents(assignment.Target);
            if (components.Distinct().Count() != components.Length)
            {
                _diagnostics.Fail(assignment.Target.Offset, assignment.Target.Length, "a swizzle assignment cannot write a component more than once");
            }
        }

        if (assignment.Operator is null)
        {
            if (!reference.StoreType.IsConstructible)
            {
                _diagnostics.Fail(assignment.Target.Offset, assignment.Target.Length, $"a value of type {reference.StoreType.Name} cannot be assigned");
            }

            ConvertTo(assignment.Value, reference.StoreType);
            return;
        }

        // A compound assignment: the result of the operator must have the store type
        var op = WgslPartialEvaluation.GetCompoundOperator(assignment.Operator);

        var binary = new WgslBinaryExpression { Operator = op, Left = assignment.Target, Right = assignment.Value, Offset = assignment.Offset, Length = assignment.Length };
        var resultType = op switch
        {
            WgslBinaryOperator.ShiftLeft or WgslBinaryOperator.ShiftRight => CheckShift(binary, reference.StoreType, valueType),
            WgslBinaryOperator.Multiply when reference.StoreType is WgslMatrixType || valueType is WgslMatrixType => CheckMatrixMultiply(binary, reference.StoreType, valueType),
            WgslBinaryOperator.Add or WgslBinaryOperator.Subtract when reference.StoreType is WgslMatrixType => CheckMatrixAdd(binary, reference.StoreType, valueType),
            _ => CheckComponentWise(binary, reference.StoreType, valueType),
        };

        if (!resultType.Equals(reference.StoreType))
        {
            _diagnostics.Fail(assignment.Offset, assignment.Length, $"the result of the compound assignment has the type {resultType.Name}, expected {reference.StoreType.Name}");
        }

        if (WgslPartialEvaluation.CheckBinary(op, reference, assignment.Value.Constant) is { } error)
        {
            _diagnostics.Fail(assignment.Offset, assignment.Length, error);
        }
    }

    private WgslReferenceType CheckWritableReference(WgslExpression target)
    {
        var type = CheckExpression(target);
        if (type is WgslSwizzleViewType view)
            return new WgslReferenceType(view.AddressSpace, view.ValueType, WgslAccessMode.ReadWrite);

        if (type is not WgslReferenceType reference)
        {
            _diagnostics.Fail(target.Offset, target.Length, "the left-hand side of the assignment must be a memory view");
            return null;
        }

        if (reference.AccessMode == WgslAccessMode.Read)
        {
            _diagnostics.Fail(target.Offset, target.Length, "the memory view cannot be written: its access mode is read");
        }

        if (reference.StoreType is WgslAtomicType)
        {
            _diagnostics.Fail(target.Offset, target.Length, "an atomic cannot be assigned: use atomicStore");
        }

        return reference;
    }

    private void CheckIncrement(WgslIncrementStatement increment)
    {
        var reference = CheckWritableReference(increment.Target);
        if (reference.StoreType is not WgslScalarType { Kind: WgslScalarKind.I32 or WgslScalarKind.U32 })
        {
            _diagnostics.Fail(increment.Offset, increment.Length, $"the operand of {(increment.Increment ? "++" : "--")} must be an i32 or u32 memory view");
        }
    }
}
