using Meziantou.Framework.WebPlatform.Infra;

namespace Meziantou.Framework.WebPlatform.Wgsl;

/// <summary>
/// The values of the overrides of a pipeline (https://gpuweb.github.io/gpuweb/wgsl/#override-decls): the pipeline constants,
/// and the initializers of the other overrides, evaluated at the creation of the pipeline.
/// </summary>
internal sealed class WgslOverrideValues
{
    private readonly Dictionary<WgslValueDeclaration, WgslConst> _values = [];

    private WgslOverrideValues()
    {
    }

    public static WgslOverrideValues Empty { get; } = new();

    public WgslConst? Get(WgslValueDeclaration declaration) => _values.GetValueOrDefault(declaration);

    /// <summary>
    /// Resolves the overrides of a module with the constants of a pipeline (https://gpuweb.github.io/gpuweb/#abstract-opdef-validating-gpuprogrammablestage):
    /// a constant is identified by the <c>@id</c> or the name of an override. Returns the message of the first error.
    /// </summary>
    public static (WgslOverrideValues? Values, string? Error) Resolve(WgslTranslationUnit unit, IReadOnlyList<KeyValuePair<string, double>> constants, HashSet<WgslDeclaration>? used)
    {
        var overrides = unit.Declarations.OfType<WgslValueDeclaration>().Where(static declaration => declaration.Kind == WgslValueKind.Override).ToList();
        var result = new WgslOverrideValues();
        var provided = new Dictionary<WgslValueDeclaration, double>();
        foreach (var (key, value) in constants)
        {
            var declaration = overrides.Find(declaration => declaration.OverrideId >= 0 ? key == declaration.OverrideId.ToString(System.Globalization.CultureInfo.InvariantCulture) : key == declaration.Name);
            if (declaration is null)
                return (null, $"The constant '{key}' does not match an override of the module.");

            provided[declaration] = value;
        }

        foreach (var declaration in overrides)
        {
            var type = (WgslScalarType)declaration.Type!;
            if (provided.TryGetValue(declaration, out var value))
            {
                var (converted, error) = Convert(value, type);
                if (error is not null)
                    return (null, $"The value of the constant '{declaration.Name}' is invalid: {error}");

                result._values[declaration] = converted!;
                continue;
            }

            if (declaration.Initializer is null)
            {
                if (used is null || used.Contains(declaration))
                    return (null, $"The override '{declaration.Name}' has no initializer and no constant.");

                continue;
            }

            try
            {
                result._values[declaration] = WgslConstEvaluator.Convert(result.Evaluate(declaration.Initializer), type);
            }
            catch (WgslConstEvalException exception)
            {
                // Only the overrides that the entry point uses are errors (a used override that depends on this one fails
                // when it is evaluated)
                if (used is not null && !used.Contains(declaration))
                    continue;

                return (null, $"The initializer of the override '{declaration.Name}' cannot be evaluated: {exception.Message}");
            }
        }

        return (result, null);
    }

    // https://gpuweb.github.io/gpuweb/#abstract-opdef-to-a-wgsl-type: the IDL value is converted with the IDL type of the WGSL type
    private static (WgslConst? Value, string? Error) Convert(double value, WgslScalarType type)
    {
        switch (type.Kind)
        {
            case WgslScalarKind.Bool:
                return (WgslScalarConst.CreateBool(value != 0 && !double.IsNaN(value)), null);

            case WgslScalarKind.I32:
            {
                if (!double.IsFinite(value))
                    return (null, "not a finite number");

                var truncated = Math.Truncate(value);
                if (truncated < int.MinValue || truncated > int.MaxValue)
                    return (null, "out of the range of i32");

                return (WgslScalarConst.CreateInt(WgslScalarType.I32, (long)truncated), null);
            }

            case WgslScalarKind.U32:
            {
                if (!double.IsFinite(value))
                    return (null, "not a finite number");

                var truncated = Math.Truncate(value);
                if (truncated < 0 || truncated > uint.MaxValue)
                    return (null, "out of the range of u32");

                return (WgslScalarConst.CreateInt(WgslScalarType.U32, (long)truncated), null);
            }

            case WgslScalarKind.F32:
            {
                var single = (float)value;
                if (!float.IsFinite(single))
                    return (null, "not a finite f32");

                return (WgslScalarConst.Create(WgslScalarType.F32, single), null);
            }

            default:
            {
                var half = (Half)(float)value;
                if (!Half.IsFinite(half))
                    return (null, "not a finite f16");

                return (WgslScalarConst.Create(WgslScalarType.F16, (double)half), null);
            }
        }
    }

    /// <summary>
    /// Evaluates the override-expressions of the functions that an entry point calls (directly or not) and of the initializers
    /// of the module-scope variables it uses, and checks the operations whose operands are partly override-expressions (e.g. <c>runtime / override</c>). Returns the message of the first error.
    /// </summary>
    public string? ValidateFunctions(WgslFunctionDeclaration entryPoint)
    {
        // The initializers of the module-scope variables (var<private>) that the entry point uses
        foreach (var global in entryPoint.TransitiveGlobals)
        {
            if (global is WgslVariableDeclaration { Initializer: { } initializer })
            {
                try
                {
                    ValidateExpression(initializer);
                }
                catch (WgslConstEvalException exception)
                {
                    return $"The initializer of the variable '{global.Name}' cannot be evaluated: {exception.Message}";
                }
            }
        }

        var functions = new HashSet<WgslFunctionDeclaration>();
        var pending = new Stack<WgslFunctionDeclaration>();
        pending.Push(entryPoint);
        while (pending.TryPop(out var function))
        {
            if (!functions.Add(function))
                continue;

            try
            {
                ValidateStatement(function.Body);
            }
            catch (WgslConstEvalException exception)
            {
                return $"An override-expression of the function '{function.Name}' cannot be evaluated: {exception.Message}";
            }

            foreach (var callee in function.Callees)
            {
                pending.Push(callee);
            }
        }

        return null;
    }

    private void ValidateStatementOnNewStack(WgslStatement? statement)
        => StackGuard.RunOnNewStack(() =>
        {
            ValidateStatement(statement);
            return true;
        });

    private void ValidateStatement(WgslStatement? statement)
    {
        if (!StackGuard.HasSufficientStack)
        {
            ValidateStatementOnNewStack(statement);
            return;
        }

        switch (statement)
        {
            case WgslCompoundStatement compound:
                foreach (var child in compound.Statements)
                {
                    ValidateStatement(child);
                }

                break;

            case WgslReturnStatement { Value: { } value }:
                ValidateExpression(value);
                break;

            case WgslIfStatement statementIf:
                ValidateExpression(statementIf.Condition);
                ValidateStatement(statementIf.Then);
                ValidateStatement(statementIf.Else);
                break;

            case WgslSwitchStatement statementSwitch:
                ValidateExpression(statementSwitch.Selector);
                foreach (var clause in statementSwitch.Clauses)
                {
                    ValidateStatement(clause.Body);
                }

                break;

            case WgslLoopStatement loop:
                ValidateStatement(loop.Body);
                ValidateStatement(loop.Continuing);
                if (loop.BreakIf is not null)
                {
                    ValidateExpression(loop.BreakIf);
                }

                break;

            case WgslForStatement statementFor:
                ValidateStatement(statementFor.Initializer);
                if (statementFor.Condition is not null)
                {
                    ValidateExpression(statementFor.Condition);
                }

                ValidateStatement(statementFor.Update);
                ValidateStatement(statementFor.Body);
                break;

            case WgslWhileStatement statementWhile:
                ValidateExpression(statementWhile.Condition);
                ValidateStatement(statementWhile.Body);
                break;

            case WgslCallStatement call:
                ValidateExpression(call.Call);
                break;

            case WgslDeclarationStatement { Declaration: WgslVariableDeclaration { Initializer: { } initializer } }:
                ValidateExpression(initializer);
                break;

            case WgslDeclarationStatement { Declaration: WgslValueDeclaration { Kind: WgslValueKind.Let, Initializer: { } initializer } }:
                ValidateExpression(initializer);
                break;

            case WgslAssignmentStatement assignment:
                ValidateExpression(assignment.Value);
                if (assignment.Target is { } target)
                {
                    ValidateExpression(target);
                    if (assignment.Operator is { } op && WgslPartialEvaluation.CheckBinary(WgslPartialEvaluation.GetCompoundOperator(op), target.Type, ValueOf(assignment.Value)) is { } error)
                        throw new WgslConstEvalException(error);
                }

                break;

            case WgslIncrementStatement increment:
                ValidateExpression(increment.Target);
                break;
        }
    }

    private void ValidateExpressionOnNewStack(WgslExpression expression)
        => StackGuard.RunOnNewStack(() =>
        {
            ValidateExpression(expression);
            return true;
        });

    private void ValidateExpression(WgslExpression expression)
    {
        if (!StackGuard.HasSufficientStack)
        {
            ValidateExpressionOnNewStack(expression);
            return;
        }

        if (expression.Constant is not null)
            return;

        if (expression.IsOverride)
        {
            _ = Evaluate(expression);
            return;
        }

        if (WgslPartialEvaluation.Check(expression, ValueOf) is { } error)
            throw new WgslConstEvalException(error);

        switch (expression)
        {
            case WgslParenthesizedExpression parenthesized:
                ValidateExpression(parenthesized.Inner);
                break;

            case WgslUnaryExpression unary:
                ValidateExpression(unary.Operand);
                break;

            case WgslBinaryExpression binary:
                ValidateExpression(binary.Left);
                ValidateExpression(binary.Right);
                break;

            case WgslCallExpression call:
                foreach (var argument in call.Arguments)
                {
                    ValidateExpression(argument);
                }

                break;

            case WgslIndexExpression index:
                ValidateExpression(index.Base);
                ValidateExpression(index.Index);
                break;

            case WgslMemberExpression member:
                ValidateExpression(member.Base);
                break;
        }
    }

    // The value of an operand that is known at the creation of the pipeline
    private WgslConst? ValueOf(WgslExpression expression) => expression.Constant ?? (expression.IsOverride ? Evaluate(expression) : null);

    private WgslConst EvaluateOnNewStack(WgslExpression expression) => StackGuard.RunOnNewStack(() => Evaluate(expression));

    /// <summary>Evaluates an override-expression (or a const-expression). Throws a <see cref="WgslConstEvalException"/> when it cannot be evaluated.</summary>
    public WgslConst Evaluate(WgslExpression expression)
    {
        if (!StackGuard.HasSufficientStack)
            return EvaluateOnNewStack(expression);

        if (expression.Constant is { } constant)
            return constant;

        switch (expression)
        {
            case WgslParenthesizedExpression parenthesized:
                return Evaluate(parenthesized.Inner);

            case WgslIdentifierExpression { Resolved: WgslValueDeclaration declaration }:
                if (declaration.Kind == WgslValueKind.Override)
                    return Get(declaration) ?? throw new WgslConstEvalException($"the override '{declaration.Name}' has no value");

                if (declaration.Constant is { } declarationValue)
                    return declarationValue;

                break;

            case WgslUnaryExpression unary:
                return WgslConstEvaluator.Unary(unary.Operator, Evaluate(unary.Operand));

            case WgslBinaryExpression binary:
            {
                var left = Evaluate(binary.Left);
                if (binary.Operator is WgslBinaryOperator.LogicalAnd or WgslBinaryOperator.LogicalOr && left is WgslScalarConst scalar && scalar.Bool == (binary.Operator == WgslBinaryOperator.LogicalOr))
                    return left;

                return WgslConstEvaluator.Binary(binary.Operator, left, Evaluate(binary.Right), binary.Type!);
            }

            case WgslCallExpression call:
            {
                var arguments = call.Arguments.ConvertAll(Evaluate).ToArray();
                switch (call.Target)
                {
                    case WgslConstructorCallTarget constructor:
                        return WgslConstEvaluator.Construct(constructor, arguments);

                    case WgslBuiltinCallTarget { Function.Evaluate: { } evaluate } builtin:
                        return evaluate(arguments, builtin);
                }

                break;
            }

            case WgslIndexExpression index:
            {
                var value = Evaluate(index.Base);
                var position = (WgslScalarConst)Evaluate(index.Index);
                var count = value.Type switch
                {
                    WgslVectorType vector => vector.Size,
                    WgslMatrixType matrix => matrix.Columns,
                    WgslArrayType array => array.Count ?? int.MaxValue,
                    _ => 0,
                };

                if (position.Int < 0 || position.Int >= count)
                    throw new WgslConstEvalException($"the index {position.Int} is out of bounds");

                return value.GetElement((int)position.Int);
            }

            case WgslMemberExpression member:
            {
                var value = Evaluate(member.Base);
                if (member.Swizzle is { Length: 1 } single)
                    return value.GetElement(single[0]);

                if (member.Swizzle is { } swizzle)
                    return new WgslCompositeConst(member.Type!, [.. swizzle.Select(value.GetElement)]);

                return value.GetElement(member.MemberIndex);
            }
        }

        throw new WgslConstEvalException("the expression is not an override-expression");
    }
}
