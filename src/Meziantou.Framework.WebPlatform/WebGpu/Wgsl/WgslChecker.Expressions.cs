using System.Globalization;
using System.Numerics;
using Meziantou.Framework.WebPlatform.Infra;

namespace Meziantou.Framework.WebPlatform.Wgsl;

internal sealed partial class WgslChecker
{
    /// <summary>
    /// Checks an expression used as a value (https://gpuweb.github.io/gpuweb/wgsl/#load-rule): returns its type, which is the
    /// store type of a memory view (the value is loaded). The type of the node stays the reference type.
    /// </summary>
    internal WgslType CheckValueExpression(WgslExpression expression)
    {
        var type = CheckExpression(expression);
        if (type is WgslReferenceType reference)
        {
            if (reference.AccessMode == WgslAccessMode.Write)
            {
                _diagnostics.Fail(expression.Offset, expression.Length, "the memory view cannot be read: its access mode is write");
            }

            if (reference.StoreType is WgslAtomicType)
            {
                _diagnostics.Fail(expression.Offset, expression.Length, "an atomic cannot be loaded: use atomicLoad");
            }

            // An expression cannot evaluate to a buffer (https://gpuweb.github.io/gpuweb/wgsl/#buffer-types)
            if (reference.StoreType is WgslBufferType)
            {
                _diagnostics.Fail(expression.Offset, expression.Length, "a buffer cannot be loaded: use bufferView or bufferArrayView");
            }

            return reference.StoreType;
        }

        // The swizzle view load rule (https://gpuweb.github.io/gpuweb/wgsl/#swizzle-view-load-rule)
        if (type is WgslSwizzleViewType view)
            return view.ValueType;

        return type;
    }

    /// <summary>The value type of a checked expression (the store type of a memory view, the vector of a swizzle view).</summary>
    internal static WgslType ValueType(WgslExpression expression) => expression.Type switch
    {
        WgslReferenceType reference => reference.StoreType,
        WgslSwizzleViewType view => view.ValueType,
        _ => expression.Type!,
    };

    /// <summary>
    /// Converts an expression of an abstract type to its concrete type (https://gpuweb.github.io/gpuweb/wgsl/#concretization):
    /// abstract-int to i32, abstract-float to f32. Returns the type.
    /// </summary>
    internal WgslType Concretize(WgslExpression expression)
    {
        var type = ValueType(expression);
        if (!type.IsAbstract)
            return type;

        var concrete = WgslConversions.Concretize(type);
        ConvertTo(expression, concrete);
        return concrete;
    }

    /// <summary>Converts the value of an expression to a type (https://gpuweb.github.io/gpuweb/wgsl/#feasible-automatic-conversion).</summary>
    internal void ConvertTo(WgslExpression expression, WgslType target)
    {
        var type = ValueType(expression);
        if (type.Equals(target))
            return;

        if (WgslConversions.Rank(type, target) == int.MaxValue)
        {
            _diagnostics.Fail(expression.Offset, expression.Length, $"cannot convert a value of type {type.Name} to {target.Name}");
        }

        // Only the abstract values are converted, and they are const-expressions
        expression.Constant = ConvertConstant(expression, expression.Constant!, target);
        expression.Type = target;
    }

    private WgslConst? ConvertConstant(WgslNode node, WgslConst value, WgslType target)
    {
        try
        {
            return WgslConstEvaluator.Convert(value, target, _convertedConstants);
        }
        catch (WgslConstEvalException ex)
        {
            if (_shortCircuitDepth == 0)
            {
                _diagnostics.Fail(node.Offset, node.Length, ex.Message);
                return null;
            }

            return CreateShortCircuitedPlaceholder(node, target);
        }
    }

    /// <summary>
    /// The value of a const-expression of a short-circuited operand whose evaluation failed: the operand is not evaluated
    /// (https://gpuweb.github.io/gpuweb/wgsl/#logical-expr), but it is still a const-expression, so it gets a placeholder value.
    /// Without a value, its abstract operands would not be concretized, and the code generated for it would use abstract types.
    /// </summary>
    private WgslConst? CreateShortCircuitedPlaceholder(WgslNode node, WgslType? type)
    {
        if (type is not (WgslScalarType or WgslVectorType or WgslMatrixType or WgslArrayType { Count: not null } or WgslStructType))
            return null;

        // The value is invented: the checks of the values (bounds of an index, shift amount, ...) do not apply to it
        _placeholderCount++;
        if (node is WgslExpression expression)
        {
            expression.HasPlaceholderValue = true;
        }

        return WgslConst.Zero(type);
    }

    private WgslType CheckExpressionOnNewStack(WgslExpression expression) => StackGuard.RunOnNewStack(() => CheckExpression(expression));

    /// <summary>Checks an expression; returns its type (a reference type for a memory view).</summary>
    internal WgslType CheckExpression(WgslExpression expression)
    {
        if (!StackGuard.HasSufficientStack)
            return CheckExpressionOnNewStack(expression);

        var placeholderCount = _placeholderCount;
        var type = expression switch
        {
            WgslLiteralExpression literal => CheckLiteral(literal),
            WgslIdentifierExpression identifier => CheckIdentifier(identifier),
            WgslParenthesizedExpression parenthesized => CheckParenthesized(parenthesized),
            WgslCallExpression call => CheckCall(call),
            WgslIndexExpression index => CheckIndex(index),
            WgslMemberExpression member => CheckMember(member),
            WgslUnaryExpression unary => CheckUnary(unary),
            WgslBinaryExpression binary => CheckBinary(binary),
            _ => throw new InvalidOperationException("Unknown expression"),
        };

        // A constant computed in a subtree that created a placeholder can depend on it
        if (_placeholderCount != placeholderCount)
        {
            expression.HasPlaceholderValue = true;
        }

        expression.Type = type;
        return type;
    }

    private WgslType CheckParenthesized(WgslParenthesizedExpression expression)
    {
        var type = CheckExpression(expression.Inner);
        expression.Constant = expression.Inner.Constant;
        expression.IsOverride = expression.Inner.IsOverride;
        return type;
    }

    // ---- Literals (https://gpuweb.github.io/gpuweb/wgsl/#literals)

    private WgslScalarType CheckLiteral(WgslLiteralExpression literal)
    {
        var token = literal.Token;
        switch (token.Kind)
        {
            case WgslTokenKind.Identifier:
                literal.Constant = WgslScalarConst.CreateBool(token.Text == "true");
                return WgslScalarType.Bool;

            case WgslTokenKind.IntLiteral:
            {
                var text = token.Text;
                var suffix = text[^1] is 'i' or 'u' ? text[^1] : '\0';
                var digits = suffix == '\0' ? text : text[..^1];
                var value = digits.Length > 2 && digits[1] is 'x' or 'X'
                    ? BigInteger.Parse("0" + digits[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture)
                    : BigInteger.Parse(digits, NumberStyles.None, CultureInfo.InvariantCulture);
                var (type, max) = suffix switch
                {
                    'i' => (WgslScalarType.I32, (BigInteger)int.MaxValue),
                    'u' => (WgslScalarType.U32, (BigInteger)uint.MaxValue),
                    _ => (WgslScalarType.AbstractInt, (BigInteger)long.MaxValue),
                };

                if (value > max)
                {
                    _diagnostics.Fail(literal.Offset, literal.Length, $"the value {text} cannot be represented as {type.Name}");
                }

                literal.Constant = WgslScalarConst.CreateInt(type, (long)value);
                return type;
            }

            default:
            {
                var text = token.Text;
                var suffix = text[^1] is 'f' or 'h' && !(text.Length > 2 && text[1] is 'x' or 'X' && !text.Contains('p', StringComparison.OrdinalIgnoreCase)) ? text[^1] : '\0';
                var number = suffix == '\0' ? text : text[..^1];
                var type = suffix switch
                {
                    'f' => WgslScalarType.F32,
                    'h' => WgslScalarType.F16,
                    _ => WgslScalarType.AbstractFloat,
                };

                if (type == WgslScalarType.F16)
                {
                    RequireExtension(literal, "f16");
                }

                double value;
                if (number.Length > 2 && number[1] is 'x' or 'X')
                {
                    value = WgslLiterals.ParseHexFloat(number[2..]);
                }
                else
                {
                    value = type.Kind switch
                    {
                        WgslScalarKind.F32 => float.Parse(number, NumberStyles.Float, CultureInfo.InvariantCulture),
                        WgslScalarKind.F16 => (double)Half.Parse(number, NumberStyles.Float, CultureInfo.InvariantCulture),
                        _ => double.Parse(number, NumberStyles.Float, CultureInfo.InvariantCulture),
                    };
                }

                var rounded = type.Kind switch
                {
                    WgslScalarKind.F32 => (float)value,
                    WgslScalarKind.F16 => (double)(Half)value,
                    _ => value,
                };

                if (!double.IsFinite(rounded))
                {
                    _diagnostics.Fail(literal.Offset, literal.Length, $"the value {text} cannot be represented as {type.Name}");
                }

                literal.Constant = WgslScalarConst.Create(type, rounded);
                return type;
            }
        }
    }

    // ---- Identifiers

    private WgslType CheckIdentifier(WgslIdentifierExpression identifier)
    {
        if (identifier.TemplateArguments is not null)
        {
            _diagnostics.Fail(identifier.Offset, identifier.Length, $"'{identifier.Name}' cannot be used as a value");
        }

        var declaration = Lookup(identifier.Name);
        identifier.Resolved = declaration;
        if (declaration is not null && _bypassedDeclarations.Contains(declaration))
        {
            _diagnostics.Fail(identifier.Offset, identifier.Length, $"'{identifier.Name}' is used in a continuing block, but a 'continue' statement skips its declaration");
        }

        switch (declaration)
        {
            case WgslValueDeclaration value:
                if (value.Type is null)
                {
                    _diagnostics.Fail(identifier.Offset, identifier.Length, $"'{identifier.Name}' is used before it is declared");
                }

                switch (value.Kind)
                {
                    case WgslValueKind.Const:
                        identifier.Constant = value.Constant;
                        break;
                    case WgslValueKind.Override:
                        identifier.IsOverride = true;
                        _function?.TransitiveGlobals.Add(value);
                        break;
                }

                return value.Type;

            case WgslVariableDeclaration variable:
                if (variable.StoreType is null)
                {
                    _diagnostics.Fail(identifier.Offset, identifier.Length, $"'{identifier.Name}' is used before it is declared");
                }

                if (variable.IsModuleScope)
                {
                    if (_function is null)
                    {
                        _diagnostics.Fail(identifier.Offset, identifier.Length, $"the variable '{identifier.Name}' cannot be used at module scope");
                    }

                    _function.TransitiveGlobals.Add(variable);
                }

                return new WgslReferenceType(variable.AddressSpace, variable.StoreType, variable.AccessMode);

            case null when WgslBuiltins.IsBuiltinFunction(identifier.Name):
                _diagnostics.Fail(identifier.Offset, identifier.Length, $"the built-in function '{identifier.Name}' cannot be used as a value");
                return null;

            case null when IsTypeGenerator(identifier.Name) || TryResolveType(identifier) is not null:
                _diagnostics.Fail(identifier.Offset, identifier.Length, $"the type '{identifier.Name}' cannot be used as a value");
                return null;

            case null:
                _diagnostics.Fail(identifier.Offset, identifier.Length, $"unresolved identifier '{identifier.Name}'");
                return null;

            default:
                _diagnostics.Fail(identifier.Offset, identifier.Length, $"'{identifier.Name}' cannot be used as a value");
                return null;
        }
    }

    // ---- Index and member accesses

    private WgslType CheckIndex(WgslIndexExpression expression)
    {
        var baseType = CheckExpression(expression.Base);
        var indexType = CheckValueExpression(expression.Index);
        if (indexType is not WgslScalarType { IsInteger: true })
        {
            _diagnostics.Fail(expression.Index.Offset, expression.Index.Length, $"the index must be an integer, found {indexType.Name}");
        }

        if (indexType.IsAbstract)
        {
            ConvertTo(expression.Index, WgslScalarType.I32);
        }

        // Through a pointer (https://gpuweb.github.io/gpuweb/wgsl/#language_extension-pointer_composite_access)
        if (baseType is WgslPointerType pointer)
        {
            baseType = new WgslReferenceType(pointer.AddressSpace, pointer.StoreType, pointer.AccessMode);
        }

        // A component of a swizzle view (https://gpuweb.github.io/gpuweb/wgsl/#swizzle-view-expr)
        if (baseType is WgslSwizzleViewType view)
        {
            if (expression.Index is { Constant: WgslScalarConst viewIndex, HasPlaceholderValue: false } && (viewIndex.Int < 0 || viewIndex.Int >= view.ValueType.Size))
            {
                _diagnostics.Fail(expression.Index.Offset, expression.Index.Length, $"the index {viewIndex.Int} is out of bounds [0, {view.ValueType.Size - 1}]");
            }

            return new WgslReferenceType(view.AddressSpace, view.Vector.Element, WgslAccessMode.ReadWrite);
        }

        var isReference = baseType is WgslReferenceType;
        var reference = baseType as WgslReferenceType;
        var composite = reference?.StoreType ?? baseType;
        WgslType element;
        int? count;
        switch (composite)
        {
            case WgslArrayType array:
                element = array.Element;
                count = array.Count;
                break;
            case WgslVectorType vector:
                element = vector.Element;
                count = vector.Size;
                break;
            case WgslMatrixType matrix:
                element = matrix.ColumnType;
                count = matrix.Columns;
                break;
            default:
                _diagnostics.Fail(expression.Offset, expression.Length, $"a value of type {composite.Name} cannot be indexed");
                return null;
        }

        if (expression.Index.Constant is WgslScalarConst index)
        {
            var isOutOfBounds = index.Int < 0 || (count is { } n && index.Int >= n);
            if (isOutOfBounds && !expression.Index.HasPlaceholderValue)
            {
                _diagnostics.Fail(expression.Index.Offset, expression.Index.Length, $"the index {index.Int} is out of bounds{(count is { } c ? $" [0, {c - 1}]" : "")}");
            }

            if (!isReference && expression.Base.Constant is { } baseConstant)
            {
                // An index computed from a placeholder value can be out of bounds: the element is a placeholder too
                expression.Constant = isOutOfBounds && expression.Index.HasPlaceholderValue ? CreateShortCircuitedPlaceholder(expression, element) : baseConstant.GetElement((int)index.Int);
                if (expression.Constant is not null)
                    return expression.Constant.Type;
            }
        }

        if (!isReference && composite.IsAbstract)
        {
            // A runtime index into an abstract value: the value is concretized first
            Concretize(expression.Base);
            return CheckIndexType(expression);
        }

        if (!isReference && expression.Base.Constant is not null && expression.Index.IsOverride)
        {
            expression.IsOverride = true;
        }
        else if (!isReference && expression.Base.IsOverride && (expression.Index.Constant is not null || expression.Index.IsOverride))
        {
            expression.IsOverride = true;
        }

        if (reference is not null)
            return new WgslReferenceType(reference.AddressSpace, element, reference.AccessMode);

        return element;
    }

    private WgslType CheckIndexType(WgslIndexExpression expression)
    {
        var composite = ValueType(expression.Base);
        return composite switch
        {
            WgslArrayType array => array.Element,
            WgslVectorType vector => vector.Element,
            WgslMatrixType matrix => matrix.ColumnType,
            _ => composite,
        };
    }

    private WgslType CheckMember(WgslMemberExpression expression)
    {
        var baseType = CheckExpression(expression.Base);
        if (baseType is WgslPointerType pointer)
        {
            expression.ThroughPointer = true;
            baseType = new WgslReferenceType(pointer.AddressSpace, pointer.StoreType, pointer.AccessMode);
        }

        if (baseType is WgslSwizzleViewType view)
            return CheckSwizzleOfSwizzleView(expression, view);

        var reference = baseType as WgslReferenceType;
        var composite = reference?.StoreType ?? baseType;
        switch (composite)
        {
            case WgslStructType structure:
            {
                var member = structure.GetMember(expression.Member);
                if (member is null)
                {
                    _diagnostics.Fail(expression.Offset, expression.Length, $"the structure {structure.Name} has no member '{expression.Member}'");
                    return null;
                }

                expression.MemberIndex = member.Index;
                if (reference is not null)
                    return new WgslReferenceType(reference.AddressSpace, member.Type, reference.AccessMode);

                if (expression.Base.Constant is { } constant)
                {
                    expression.Constant = constant.GetElement(member.Index);
                }

                expression.IsOverride = expression.Base.IsOverride;
                return member.Type;
            }

            case WgslVectorType vector:
            {
                var swizzle = ParseSwizzle(expression.Member, vector.Size);
                if (swizzle is null)
                {
                    _diagnostics.Fail(expression.Offset, expression.Length, $"invalid vector swizzle '{expression.Member}'");
                    return null;
                }

                expression.Swizzle = swizzle;
                if (swizzle.Length == 1)
                {
                    if (reference is not null)
                        return new WgslReferenceType(reference.AddressSpace, vector.Element, reference.AccessMode);

                    if (expression.Base.Constant is { } constant)
                    {
                        expression.Constant = constant.GetElement(swizzle[0]);
                    }

                    expression.IsOverride = expression.Base.IsOverride;
                    return vector.Element;
                }

                // A multi-component swizzle of a read_write memory view is a swizzle view (https://gpuweb.github.io/gpuweb/wgsl/#swizzle-view-expr)
                if (reference is { AccessMode: WgslAccessMode.ReadWrite } && HasLanguageFeature("swizzle_assignment"))
                {
                    expression.ViewComponents = swizzle;
                    return new WgslSwizzleViewType(reference.AddressSpace, vector, swizzle.Length);
                }

                // A multi-component swizzle of a memory view is a value (the memory view is loaded)
                if (reference is not null && reference.AccessMode == WgslAccessMode.Write)
                {
                    _diagnostics.Fail(expression.Offset, expression.Length, "the memory view cannot be read: its access mode is write");
                }

                var resultType = new WgslVectorType(swizzle.Length, vector.Element);
                if (reference is null && expression.Base.Constant is { } baseConstant)
                {
                    var elements = new WgslConst[swizzle.Length];
                    for (var i = 0; i < swizzle.Length; i++)
                    {
                        elements[i] = baseConstant.GetElement(swizzle[i]);
                    }

                    expression.Constant = new WgslCompositeConst(resultType, elements);
                }

                expression.IsOverride = reference is null && expression.Base.IsOverride;
                return resultType;
            }

            default:
                _diagnostics.Fail(expression.Offset, expression.Length, $"a value of type {composite.Name} has no member '{expression.Member}'");
                return null;
        }
    }

    /// <summary>A swizzle of a swizzle view: a reference to a component, or a swizzle view (https://gpuweb.github.io/gpuweb/wgsl/#swizzle-view-expr).</summary>
    private WgslType CheckSwizzleOfSwizzleView(WgslMemberExpression expression, WgslSwizzleViewType view)
    {
        var swizzle = ParseSwizzle(expression.Member, view.ValueType.Size);
        if (swizzle is null)
        {
            _diagnostics.Fail(expression.Offset, expression.Length, $"invalid vector swizzle '{expression.Member}'");
            return null;
        }

        var components = GetSwizzleViewComponents(expression.Base);
        expression.Swizzle = swizzle;
        expression.ViewComponents = Array.ConvertAll(swizzle, index => components[index]);
        if (swizzle.Length == 1)
            return new WgslReferenceType(view.AddressSpace, view.Vector.Element, WgslAccessMode.ReadWrite);

        return new WgslSwizzleViewType(view.AddressSpace, view.Vector, swizzle.Length);
    }

    /// <summary>The components of the vector in memory that an expression of a swizzle view type selects.</summary>
    internal static int[] GetSwizzleViewComponents(WgslExpression expression) => expression switch
    {
        WgslParenthesizedExpression parenthesized => GetSwizzleViewComponents(parenthesized.Inner),
        WgslMemberExpression { ViewComponents: { } components } => components,
        _ => throw new InvalidOperationException("The expression is not a swizzle view"),
    };

    /// <summary>The expression of the memory view or the pointer of the vector of a swizzle view.</summary>
    internal static WgslExpression GetSwizzleViewVector(WgslExpression expression)
    {
        while (true)
        {
            switch (expression)
            {
                case WgslParenthesizedExpression parenthesized:
                    expression = parenthesized.Inner;
                    break;
                case WgslMemberExpression member when member.Base.Type is WgslSwizzleViewType:
                    expression = member.Base;
                    break;
                case WgslMemberExpression member:
                    return member.Base;
                default:
                    throw new InvalidOperationException("The expression is not a swizzle view");
            }
        }
    }

    /// <summary>Parses a swizzle (https://gpuweb.github.io/gpuweb/wgsl/#vector-access-expr): the components, or null.</summary>
    internal static int[]? ParseSwizzle(string text, int size)
    {
        if (text.Length is < 1 or > 4)
            return null;

        var xyzw = "xyzw".Contains(text[0], StringComparison.Ordinal);
        var components = new int[text.Length];
        for (var i = 0; i < text.Length; i++)
        {
            var index = (xyzw ? "xyzw" : "rgba").IndexOf(text[i], StringComparison.Ordinal);
            if (index < 0 || index >= size)
                return null;

            components[i] = index;
        }

        return components;
    }

    // ---- Unary operators

    private WgslType CheckUnary(WgslUnaryExpression expression)
    {
        switch (expression.Operator)
        {
            case WgslUnaryOperator.AddressOf:
            {
                var type = CheckExpression(expression.Operand);
                if (type is not WgslReferenceType reference)
                {
                    _diagnostics.Fail(expression.Offset, expression.Length, "the operand of '&' must be a memory view");
                    return null;
                }

                if (reference.AddressSpace == WgslAddressSpace.Handle)
                {
                    _diagnostics.Fail(expression.Offset, expression.Length, "cannot take the address of a texture or a sampler");
                }

                if (IsVectorComponentReference(expression.Operand))
                {
                    _diagnostics.Fail(expression.Offset, expression.Length, "cannot take the address of a vector component");
                }

                return new WgslPointerType(reference.AddressSpace, reference.StoreType, reference.AccessMode);
            }

            case WgslUnaryOperator.Dereference:
            {
                var type = CheckExpression(expression.Operand);
                if (type is not WgslPointerType pointer)
                {
                    _diagnostics.Fail(expression.Offset, expression.Length, $"the operand of '*' must be a pointer, found {type.Name}");
                    return null;
                }

                return new WgslReferenceType(pointer.AddressSpace, pointer.StoreType, pointer.AccessMode);
            }
        }

        var operandType = CheckValueExpression(expression.Operand);
        var element = operandType.ScalarType;
        var valid = expression.Operator switch
        {
            WgslUnaryOperator.Negate => operandType is WgslScalarType or WgslVectorType && element is { IsSigned: true },
            WgslUnaryOperator.LogicalNot => operandType is WgslScalarType or WgslVectorType && element is { Kind: WgslScalarKind.Bool },
            _ => operandType is WgslScalarType or WgslVectorType && element is { IsInteger: true },
        };

        if (!valid)
        {
            _diagnostics.Fail(expression.Offset, expression.Length, $"invalid operand type {operandType.Name} for the unary operator");
        }

        if (expression.Operand.Constant is { } constant)
        {
            expression.Constant = Evaluate(expression, operandType, () => WgslConstEvaluator.Unary(expression.Operator, constant));
        }

        expression.IsOverride = expression.Operand.IsOverride;
        return operandType;
    }

    private static bool IsVectorComponentReference(WgslExpression expression) => expression switch
    {
        WgslParenthesizedExpression parenthesized => IsVectorComponentReference(parenthesized.Inner),
        WgslIndexExpression index => ValueType(index.Base) is WgslVectorType,
        WgslMemberExpression member => member.Swizzle is not null,
        _ => false,
    };

    private WgslConst? Evaluate(WgslNode node, WgslType? type, Func<WgslConst> evaluate)
    {
        try
        {
            return evaluate();
        }
        catch (WgslConstEvalException ex)
        {
            if (_shortCircuitDepth == 0)
            {
                _diagnostics.Fail(node.Offset, node.Length, ex.Message);
                return null;
            }

            return CreateShortCircuitedPlaceholder(node, type);
        }
    }

    // ---- Binary operators (https://gpuweb.github.io/gpuweb/wgsl/#arithmetic-expr)

    private WgslType CheckBinary(WgslBinaryExpression expression)
    {
        var leftType = CheckValueExpression(expression.Left);
        var op = expression.Operator;

        // The right operand of a short-circuiting operator whose left operand is a const-expression that decides the result is
        // not evaluated: its const-evaluation errors are not errors (https://gpuweb.github.io/gpuweb/wgsl/#logical-expr)
        var isShortCircuited = op is WgslBinaryOperator.LogicalAnd or WgslBinaryOperator.LogicalOr && expression.Left.Constant is WgslScalarConst { Bool: var leftValue } && leftValue == (op == WgslBinaryOperator.LogicalOr);
        if (isShortCircuited)
        {
            _shortCircuitDepth++;
        }

        WgslType rightType;
        try
        {
            rightType = CheckValueExpression(expression.Right);
        }
        finally
        {
            if (isShortCircuited)
            {
                _shortCircuitDepth--;
            }
        }

        var resultType = op switch
        {
            WgslBinaryOperator.ShiftLeft or WgslBinaryOperator.ShiftRight => CheckShift(expression, leftType, rightType),
            WgslBinaryOperator.LogicalAnd or WgslBinaryOperator.LogicalOr => CheckLogical(expression, leftType, rightType),
            WgslBinaryOperator.Multiply when leftType is WgslMatrixType || rightType is WgslMatrixType => CheckMatrixMultiply(expression, leftType, rightType),
            WgslBinaryOperator.Add or WgslBinaryOperator.Subtract when leftType is WgslMatrixType || rightType is WgslMatrixType => CheckMatrixAdd(expression, leftType, rightType),
            _ => CheckComponentWise(expression, leftType, rightType),
        };

        var left = expression.Left;
        var right = expression.Right;

        // Only the const-expressions have an abstract type (https://gpuweb.github.io/gpuweb/wgsl/#abstract-types): when an operand
        // is not a const-expression (e.g. the shift amount of '1 << override_value'), the abstract operands are concretized
        if (resultType.IsAbstract && (left.Constant is null || right.Constant is null))
        {
            Concretize(left);
            Concretize(right);
            resultType = WgslConversions.Concretize(resultType);
        }

        if (left.Constant is { } leftConstant && right.Constant is { } rightConstant)
        {
            expression.Constant = Evaluate(expression, resultType, () => WgslConstEvaluator.Binary(op, leftConstant, rightConstant, resultType));
        }
        else if (op is WgslBinaryOperator.LogicalAnd or WgslBinaryOperator.LogicalOr && left.Constant is WgslScalarConst shortCircuit
            && shortCircuit.Bool == (op == WgslBinaryOperator.LogicalOr) && (right.IsOverride || right.Constant is not null))
        {
            expression.Constant = shortCircuit;
        }

        expression.IsOverride = (left.IsOverride || left.Constant is not null) && (right.IsOverride || right.Constant is not null) && expression.Constant is null;
        CheckPartialEvaluation(expression);
        return resultType;
    }

    /// <summary>Reports the errors of an operation whose operands are partly const-expressions (e.g. <c>runtime / 0</c>).</summary>
    private void CheckPartialEvaluation(WgslExpression expression)
    {
        if (expression.Constant is null && _shortCircuitDepth == 0 && WgslPartialEvaluation.Check(expression, static operand => operand.Constant) is { } error)
        {
            _diagnostics.Fail(expression.Offset, expression.Length, error);
        }
    }

    /// <summary>Converts two operands to their common type (https://gpuweb.github.io/gpuweb/wgsl/#overload-resolution-section).</summary>
    private (WgslScalarType Element, bool Ok) UnifyElements(WgslExpression left, WgslExpression right)
    {
        var leftElement = ValueType(left).ScalarType;
        var rightElement = ValueType(right).ScalarType;
        if (leftElement is null || rightElement is null)
            return (WgslScalarType.Bool, false);

        if (WgslConversions.CommonType(leftElement, rightElement) is not WgslScalarType common)
            return (leftElement, false);

        ConvertElement(left, common);
        ConvertElement(right, common);
        return (common, true);
    }

    private void ConvertElement(WgslExpression expression, WgslScalarType element)
    {
        var type = ValueType(expression);
        var target = WgslConversions.WithElement(type, element);
        if (!type.Equals(target))
        {
            ConvertTo(expression, target);
        }
    }

    private WgslType CheckComponentWise(WgslBinaryExpression expression, WgslType leftType, WgslType rightType)
    {
        var op = expression.Operator;
        if (leftType is not (WgslScalarType or WgslVectorType) || rightType is not (WgslScalarType or WgslVectorType))
            return InvalidBinary(expression, leftType, rightType);

        var (element, ok) = UnifyElements(expression.Left, expression.Right);
        if (!ok)
            return InvalidBinary(expression, leftType, rightType);

        var leftSize = (leftType as WgslVectorType)?.Size ?? 0;
        var rightSize = (rightType as WgslVectorType)?.Size ?? 0;
        var isArithmetic = op is WgslBinaryOperator.Add or WgslBinaryOperator.Subtract or WgslBinaryOperator.Multiply or WgslBinaryOperator.Divide or WgslBinaryOperator.Remainder;
        if (leftSize != rightSize && !(isArithmetic && (leftSize == 0 || rightSize == 0)))
            return InvalidBinary(expression, leftType, rightType);

        var size = Math.Max(leftSize, rightSize);
        var valid = op switch
        {
            _ when isArithmetic => element.Kind != WgslScalarKind.Bool,
            WgslBinaryOperator.Equal or WgslBinaryOperator.NotEqual => true,
            WgslBinaryOperator.Less or WgslBinaryOperator.LessEqual or WgslBinaryOperator.Greater or WgslBinaryOperator.GreaterEqual => element.Kind != WgslScalarKind.Bool,
            WgslBinaryOperator.And or WgslBinaryOperator.Or => element.IsInteger || element.Kind == WgslScalarKind.Bool,
            WgslBinaryOperator.Xor => element.IsInteger,
            _ => false,
        };

        if (!valid)
            return InvalidBinary(expression, leftType, rightType);

        var isComparison = op is WgslBinaryOperator.Equal or WgslBinaryOperator.NotEqual or WgslBinaryOperator.Less or WgslBinaryOperator.LessEqual or WgslBinaryOperator.Greater or WgslBinaryOperator.GreaterEqual;
        var resultElement = isComparison ? WgslScalarType.Bool : element;
        return size == 0 ? resultElement : new WgslVectorType(size, resultElement);
    }

    private WgslType CheckShift(WgslBinaryExpression expression, WgslType leftType, WgslType rightType)
    {
        if (leftType is not (WgslScalarType or WgslVectorType) || leftType.ScalarType is not { IsInteger: true })
            return InvalidBinary(expression, leftType, rightType);

        var size = (leftType as WgslVectorType)?.Size ?? 0;
        var expectedRight = size == 0 ? (WgslType)WgslScalarType.U32 : new WgslVectorType(size, WgslScalarType.U32);
        if (rightType.ScalarType is { Kind: WgslScalarKind.AbstractInt } && ((rightType as WgslVectorType)?.Size ?? 0) == size && !leftType.IsAbstract)
        {
            ConvertTo(expression.Right, expectedRight);
        }
        else if (rightType.IsAbstract && leftType.IsAbstract)
        {
            // Both abstract: the shift amount stays abstract and is checked by the evaluation
            if (((rightType as WgslVectorType)?.Size ?? 0) != size || rightType.ScalarType is not { Kind: WgslScalarKind.AbstractInt })
                return InvalidBinary(expression, leftType, rightType);

            ConvertTo(expression.Right, expectedRight);
        }
        else if (!rightType.Equals(expectedRight))
        {
            return InvalidBinary(expression, leftType, rightType);
        }

        // A const shift amount must be less than the bit width of a concrete type
        if (!leftType.IsAbstract && expression.Right is { Constant: { } amount, HasPlaceholderValue: false })
        {
            var values = amount is WgslCompositeConst composite ? composite.Elements : [amount];
            foreach (var value in values)
            {
                if (((WgslScalarConst)value).Int >= 32)
                {
                    _diagnostics.Fail(expression.Right.Offset, expression.Right.Length, $"the shift amount {((WgslScalarConst)value).Int} must be less than 32");
                }
            }
        }

        return leftType;
    }

    private WgslType CheckLogical(WgslBinaryExpression expression, WgslType leftType, WgslType rightType)
    {
        if (leftType is not WgslScalarType { Kind: WgslScalarKind.Bool } || rightType is not WgslScalarType { Kind: WgslScalarKind.Bool })
            return InvalidBinary(expression, leftType, rightType);

        return WgslScalarType.Bool;
    }

    private WgslType CheckMatrixAdd(WgslBinaryExpression expression, WgslType leftType, WgslType rightType)
    {
        if (leftType is not WgslMatrixType left || rightType is not WgslMatrixType right || left.Columns != right.Columns || left.Rows != right.Rows)
            return InvalidBinary(expression, leftType, rightType);

        var (element, ok) = UnifyElements(expression.Left, expression.Right);
        if (!ok || !element.IsFloat)
            return InvalidBinary(expression, leftType, rightType);

        return new WgslMatrixType(left.Columns, left.Rows, element);
    }

    private WgslType CheckMatrixMultiply(WgslBinaryExpression expression, WgslType leftType, WgslType rightType)
    {
        var (element, ok) = UnifyElements(expression.Left, expression.Right);
        if (!ok || !element.IsFloat)
            return InvalidBinary(expression, leftType, rightType);

        switch (leftType, rightType)
        {
            case (WgslMatrixType matrix, WgslScalarType):
                return new WgslMatrixType(matrix.Columns, matrix.Rows, element);
            case (WgslScalarType, WgslMatrixType matrix):
                return new WgslMatrixType(matrix.Columns, matrix.Rows, element);
            case (WgslMatrixType matrix, WgslVectorType vector) when vector.Size == matrix.Columns:
                return new WgslVectorType(matrix.Rows, element);
            case (WgslVectorType vector, WgslMatrixType matrix) when vector.Size == matrix.Rows:
                return new WgslVectorType(matrix.Columns, element);
            case (WgslMatrixType left, WgslMatrixType right) when left.Columns == right.Rows:
                return new WgslMatrixType(right.Columns, left.Rows, element);
            default:
                return InvalidBinary(expression, leftType, rightType);
        }
    }

    private WgslType InvalidBinary(WgslBinaryExpression expression, WgslType leftType, WgslType rightType)
    {
        _diagnostics.Fail(expression.Offset, expression.Length, $"no matching overload for operator {FormatOperator(expression.Operator)} ({leftType.Name}, {rightType.Name})");
        return null;
    }

    internal static string FormatOperator(WgslBinaryOperator op) => op switch
    {
        WgslBinaryOperator.Add => "+",
        WgslBinaryOperator.Subtract => "-",
        WgslBinaryOperator.Multiply => "*",
        WgslBinaryOperator.Divide => "/",
        WgslBinaryOperator.Remainder => "%",
        WgslBinaryOperator.And => "&",
        WgslBinaryOperator.Or => "|",
        WgslBinaryOperator.Xor => "^",
        WgslBinaryOperator.ShiftLeft => "<<",
        WgslBinaryOperator.ShiftRight => ">>",
        WgslBinaryOperator.LogicalAnd => "&&",
        WgslBinaryOperator.LogicalOr => "||",
        WgslBinaryOperator.Equal => "==",
        WgslBinaryOperator.NotEqual => "!=",
        WgslBinaryOperator.Less => "<",
        WgslBinaryOperator.LessEqual => "<=",
        WgslBinaryOperator.Greater => ">",
        _ => ">=",
    };

    // ---- Calls

    private WgslType CheckCall(WgslCallExpression call)
    {
        var callee = call.Callee;
        var declaration = Lookup(callee.Name);
        if (declaration is WgslFunctionDeclaration function)
            return CheckFunctionCall(call, function);

        if (declaration is WgslAliasDeclaration or WgslStructDeclaration || (declaration is null && (IsTypeGenerator(callee.Name) || TryResolveType(callee) is not null)))
            return CheckConstructor(call);

        if (declaration is not null)
        {
            _diagnostics.Fail(callee.Offset, callee.Length, $"'{callee.Name}' is not a function");
            return null;
        }

        if (WgslBuiltins.IsBuiltinFunction(callee.Name))
            return CheckBuiltinCall(call);

        _diagnostics.Fail(callee.Offset, callee.Length, $"unresolved function '{callee.Name}'");
        return null;
    }

    private WgslType CheckFunctionCall(WgslCallExpression call, WgslFunctionDeclaration function)
    {
        if (call.Callee.TemplateArguments is not null)
        {
            _diagnostics.Fail(call.Callee.Offset, call.Callee.Length, "a function call cannot have template arguments");
        }

        if (_function is null)
        {
            _diagnostics.Fail(call.Offset, call.Length, "a function cannot be called at module scope");
        }

        if (function.Stage is not null)
        {
            _diagnostics.Fail(call.Offset, call.Length, $"the entry point '{function.Name}' cannot be called");
        }

        if (call.Arguments.Count != function.Parameters.Count)
        {
            _diagnostics.Fail(call.Offset, call.Length, $"'{function.Name}' expects {function.Parameters.Count} argument(s), found {call.Arguments.Count}");
        }

        var parameterTypes = new WgslType[function.Parameters.Count];
        var hasBufferArgument = false;
        for (var i = 0; i < call.Arguments.Count; i++)
        {
            var argument = call.Arguments[i];
            var parameterType = function.Parameters[i].Type!;
            parameterTypes[i] = parameterType;
            var argumentType = CheckValueExpression(argument);
            if (parameterType is WgslPointerType)
            {
                if (parameterType is WgslPointerType { StoreType: WgslBufferType })
                {
                    hasBufferArgument = true;
                }

                if (!argumentType.Equals(parameterType) && !IsBufferPointerConversion(argumentType, parameterType))
                {
                    _diagnostics.Fail(argument.Offset, argument.Length, $"cannot convert a value of type {argumentType.Name} to {parameterType.Name}");
                }

                CheckPointerArgument(argument);
            }
            else
            {
                ConvertTo(argument, parameterType);
            }
        }

        _function.Callees.Add(function);
        if (hasBufferArgument)
        {
            _function.BufferCalls.Add(call);
        }

        call.Target = new WgslFunctionCallTarget { Function = function, ParameterTypes = parameterTypes, ReturnType = function.ReturnType };
        return function.ReturnType ?? WgslVoidType.Instance;
    }

    /// <summary>
    /// The conversion of a pointer to a fixed-size buffer to a pointer to a smaller or a runtime-sized buffer
    /// (https://gpuweb.github.io/gpuweb/wgsl/#conversion-rank).
    /// </summary>
    private static bool IsBufferPointerConversion(WgslType argument, WgslType parameter)
        => argument is WgslPointerType { StoreType: WgslBufferType from } fromPointer
            && parameter is WgslPointerType { StoreType: WgslBufferType to } toPointer
            && fromPointer.AddressSpace == toPointer.AddressSpace && fromPointer.AccessMode == toPointer.AccessMode
            && !from.IsRuntimeSized && (to.IsRuntimeSized || (to.Size is { } toSize && from.Size is { } fromSize && toSize < fromSize));

    /// <summary>
    /// The pointer arguments of a call are the address of a whole variable, or a pointer parameter
    /// (https://gpuweb.github.io/gpuweb/wgsl/#function-restriction), unless unrestricted_pointer_parameters allows the
    /// composite components.
    /// </summary>
    private void CheckPointerArgument(WgslExpression argument)
    {
        if (_options.LanguageFeatures.Contains("unrestricted_pointer_parameters"))
            return;

        var root = argument;
        while (root is WgslParenthesizedExpression parenthesized)
        {
            root = parenthesized.Inner;
        }

        var valid = root switch
        {
            WgslUnaryExpression { Operator: WgslUnaryOperator.AddressOf, Operand: WgslIdentifierExpression } => true,
            WgslIdentifierExpression { Resolved: WgslValueDeclaration { Kind: WgslValueKind.Parameter } } => true,
            _ => false,
        };

        if (!valid)
        {
            _diagnostics.Fail(argument.Offset, argument.Length, "a pointer argument must be the address of a whole variable or a pointer parameter");
        }
    }

    private WgslType CheckBuiltinCall(WgslCallExpression call)
    {
        var argumentTypes = new WgslType[call.Arguments.Count];
        for (var i = 0; i < call.Arguments.Count; i++)
        {
            argumentTypes[i] = CheckValueExpression(call.Arguments[i]);
        }

        WgslType? templateType = null;
        if (call.Callee.TemplateArguments is { } template)
        {
            if (call.Callee.Name is not ("bitcast" or "bufferView" or "bufferArrayView") || template.Count != 1)
            {
                _diagnostics.Fail(call.Callee.Offset, call.Callee.Length, $"'{call.Callee.Name}' does not take template arguments");
            }

            templateType = ResolveType(template[0]);
        }

        var resolution = WgslBuiltins.Resolve(call.Callee.Name, templateType, call.Arguments, argumentTypes);
        if (resolution.Error is { } error)
        {
            _diagnostics.Fail(call.Offset, call.Length, error);
        }

        var target = resolution.Target!;

        // A call with an argument that is not a const-expression is not one: its abstract types are concretized
        // (https://gpuweb.github.io/gpuweb/wgsl/#overload-resolution-section)
        if (call.Arguments.Exists(static argument => argument.Constant is null) && (target.ReturnType?.IsAbstract == true || Array.Exists(target.ParameterTypes, static type => type.IsAbstract)))
        {
            target = new WgslBuiltinCallTarget
            {
                Function = target.Function,
                ParameterTypes = Array.ConvertAll(target.ParameterTypes, WgslConversions.Concretize),
                ReturnType = target.ReturnType is { } returnType ? WgslConversions.Concretize(returnType) : null,
                TemplateType = target.TemplateType,
                OffsetIndex = target.OffsetIndex,
            };
        }

        // The stage restrictions are checked on the entry points that call the function (directly or not)
        _function?.TransitiveBuiltins.Add(call.Callee.Name);
        AddTextureSamplerPair(call, argumentTypes);

        if (target.Function.Extension is { } extension)
        {
            RequireExtension(call, extension);
        }

        for (var i = 0; i < call.Arguments.Count; i++)
        {
            var parameterType = target.ParameterTypes[i];
            if (parameterType is not (WgslPointerType or WgslTextureType or WgslSamplerType))
            {
                ConvertTo(call.Arguments[i], parameterType);
            }
        }

        call.Target = target;
        if (target.Function.Evaluate is { } evaluate && call.Arguments.TrueForAll(argument => argument.Constant is not null))
        {
            var arguments = call.Arguments.ConvertAll(argument => argument.Constant!).ToArray();
            call.Constant = Evaluate(call, target.ReturnType, () => evaluate(arguments, target));
        }
        else if (target.Function.Evaluate is not null && call.Arguments.TrueForAll(argument => argument.Constant is not null || argument.IsOverride))
        {
            call.IsOverride = true;
        }

        if (call.Callee.Name is "bufferView" or "bufferArrayView" && target.TemplateType is { } viewType)
        {
            var pointer = (WgslPointerType)target.ParameterTypes[0];
            if (pointer.AddressSpace == WgslAddressSpace.Uniform)
            {
                WgslLayout.CheckUniformLayout(viewType, call, _diagnostics, HasLanguageFeature("uniform_buffer_standard_layout"));
            }
            else
            {
                WgslLayout.CheckStorageLayout(viewType, call, _diagnostics);
            }

            _function?.BufferCalls.Add(call);
        }

        WgslBuiltins.CheckConstArguments(call, target, _diagnostics);
        CheckPartialEvaluation(call);
        return target.ReturnType ?? WgslVoidType.Instance;
    }

    /// <summary>Records the texture and the sampler of a texture built-in function, when they are module-scope variables.</summary>
    private void AddTextureSamplerPair(WgslCallExpression call, WgslType[] argumentTypes)
    {
        var textureIndex = Array.FindIndex(argumentTypes, static type => type is WgslTextureType);
        var samplerIndex = Array.FindIndex(argumentTypes, static type => type is WgslSamplerType);
        if (_function is null || textureIndex < 0 || samplerIndex < 0)
            return;

        if (Unparenthesize(call.Arguments[textureIndex]) is not WgslIdentifierExpression { Resolved: WgslVariableDeclaration texture })
        {
            _function.SamplesTextureParameter = true;
            return;
        }

        _function.SampledTextures.Add(texture);
        if (Unparenthesize(call.Arguments[samplerIndex]) is WgslIdentifierExpression { Resolved: WgslVariableDeclaration sampler })
        {
            _function.TextureSamplerPairs.Add((texture, sampler));
        }

        static WgslExpression Unparenthesize(WgslExpression expression)
        {
            while (expression is WgslParenthesizedExpression parenthesized)
            {
                expression = parenthesized.Inner;
            }

            return expression;
        }
    }

    // ---- Value constructors (https://gpuweb.github.io/gpuweb/wgsl/#value-constructor-builtin-function)

    /// <summary>
    /// The maximum number of components of a value that a constructor builds when the shader is checked. The checker builds the
    /// elements of the value, so the zero value of a large array (<c>array&lt;f32, 1000000000&gt;()</c>) would use gigabytes of
    /// memory. Chromium allows at most 65535 elements in an array outside the storage address space, and 32 KiB in a value.
    /// </summary>
    internal const int MaxConstructedConstComponents = 65536;

    private WgslType CheckConstructor(WgslCallExpression call)
    {
        var callee = call.Callee;
        var argumentTypes = new WgslType[call.Arguments.Count];
        for (var i = 0; i < call.Arguments.Count; i++)
        {
            argumentTypes[i] = CheckValueExpression(call.Arguments[i]);
        }

        // The type, or the type generator whose template arguments are inferred
        var type = callee.TemplateArguments is null && IsTypeGenerator(callee.Name) && Lookup(callee.Name) is null
            ? InferConstructedType(call, argumentTypes)
            : ResolveType(callee);

        if (!type.IsConstructible)
        {
            _diagnostics.Fail(call.Offset, call.Length, $"the type {type.Name} cannot be constructed");
        }

        var kind = CheckConstructorArguments(call, type, argumentTypes, out var parameterTypes);
        for (var i = 0; i < call.Arguments.Count; i++)
        {
            ConvertTo(call.Arguments[i], parameterTypes[i]);
        }

        var target = new WgslConstructorCallTarget { Type = type, Kind = kind, ParameterTypes = parameterTypes, ReturnType = type };
        call.Target = target;
        if (call.Arguments.TrueForAll(argument => argument.Constant is not null))
        {
            if (type.ComponentCount > MaxConstructedConstComponents)
            {
                _diagnostics.Fail(call.Offset, call.Length, $"the value of type {type.Name} has {type.ComponentCount} components, more than the {MaxConstructedConstComponents} of a const-expression");
            }

            var arguments = call.Arguments.ConvertAll(argument => argument.Constant!).ToArray();
            call.Constant = Evaluate(call, type, () => WgslConstEvaluator.Construct(target, arguments));
        }
        else if (call.Arguments.TrueForAll(argument => argument.Constant is not null || argument.IsOverride))
        {
            call.IsOverride = true;
        }

        return type;
    }

    private WgslType InferConstructedType(WgslCallExpression call, WgslType[] argumentTypes)
    {
        var name = call.Callee.Name;

        // The zero value of a vector whose component type is not specified is a vector of abstract integers
        // (https://gpuweb.github.io/gpuweb/wgsl/#zero-value-builtin-function)
        if (argumentTypes.Length == 0 && name is "vec2" or "vec3" or "vec4")
            return new WgslVectorType(name[3] - '0', WgslScalarType.AbstractInt);

        if (argumentTypes.Length == 0)
        {
            _diagnostics.Fail(call.Offset, call.Length, $"cannot infer the template arguments of '{name}' without arguments");
        }

        if (name == "array")
        {
            var element = CommonTypeOf(call, argumentTypes);
            CheckTypeNesting(call, element);
            return new WgslArrayType(element, argumentTypes.Length);
        }

        var scalars = new List<WgslScalarType>();
        foreach (var argumentType in argumentTypes)
        {
            if (argumentType.ScalarType is not { } scalar || argumentType is not (WgslScalarType or WgslVectorType or WgslMatrixType))
            {
                _diagnostics.Fail(call.Offset, call.Length, $"cannot infer the template arguments of '{name}' from {argumentType.Name}");
                return null;
            }

            scalars.Add(scalar);
        }

        var common = scalars[0];
        foreach (var scalar in scalars)
        {
            if (WgslConversions.CommonType(common, scalar) is not WgslScalarType next)
            {
                _diagnostics.Fail(call.Offset, call.Length, $"the arguments of '{name}' have no common type");
                return null;
            }

            common = next;
        }

        if (name is "vec2" or "vec3" or "vec4")
            return new WgslVectorType(name[3] - '0', common);

        if (name.StartsWith("mat", StringComparison.Ordinal) && name.Length == 6)
        {
            if (common.IsInteger)
            {
                common = common.Kind == WgslScalarKind.AbstractInt ? WgslScalarType.AbstractFloat : common;
            }

            if (!common.IsFloat)
            {
                _diagnostics.Fail(call.Offset, call.Length, "the elements of a matrix must be floating point numbers");
            }

            return new WgslMatrixType(name[3] - '0', name[5] - '0', common);
        }

        _diagnostics.Fail(call.Offset, call.Length, $"cannot infer the template arguments of '{name}'");
        return null;
    }

    private WgslType CommonTypeOf(WgslNode node, IReadOnlyList<WgslType> types)
    {
        var common = types[0];
        for (var i = 1; i < types.Count; i++)
        {
            if (WgslConversions.CommonType(common, types[i]) is not { } next)
            {
                _diagnostics.Fail(node.Offset, node.Length, $"the values have no common type: {common.Name} and {types[i].Name}");
                return null;
            }

            common = next;
        }

        return common;
    }

    private WgslConstructorKind CheckConstructorArguments(WgslCallExpression call, WgslType type, WgslType[] argumentTypes, out WgslType[] parameterTypes)
    {
        if (argumentTypes.Length == 0)
        {
            parameterTypes = [];
            return WgslConstructorKind.Zero;
        }

        switch (type)
        {
            case WgslScalarType scalar:
                if (argumentTypes.Length != 1 || argumentTypes[0] is not WgslScalarType argument)
                    break;

                // A conversion between scalar types; an abstract argument is converted to the type when it can be
                parameterTypes = [argument.IsAbstract && WgslConversions.Rank(argument, scalar) != int.MaxValue ? scalar : argument];
                return WgslConstructorKind.Conversion;

            case WgslVectorType vector:
            {
                if (argumentTypes.Length == 1 && argumentTypes[0] is WgslVectorType source && source.Size == vector.Size)
                {
                    parameterTypes = [source.IsAbstract && WgslConversions.Rank(source, vector) != int.MaxValue ? vector : source];
                    return WgslConstructorKind.Conversion;
                }

                if (argumentTypes.Length == 1 && argumentTypes[0] is WgslScalarType && WgslConversions.Rank(argumentTypes[0], vector.Element) != int.MaxValue)
                {
                    parameterTypes = [vector.Element];
                    return WgslConstructorKind.Splat;
                }

                var count = 0;
                parameterTypes = new WgslType[argumentTypes.Length];
                for (var i = 0; i < argumentTypes.Length; i++)
                {
                    var argumentType = argumentTypes[i];
                    var size = argumentType switch
                    {
                        WgslScalarType => 1,
                        WgslVectorType argumentVector => argumentVector.Size,
                        _ => -1,
                    };

                    var target = size == 1 ? (WgslType)vector.Element : new WgslVectorType(Math.Max(size, 2), vector.Element);
                    if (size < 0 || WgslConversions.Rank(argumentType, target) == int.MaxValue)
                    {
                        count = -1;
                        break;
                    }

                    parameterTypes[i] = target;
                    count += size;
                }

                if (count == vector.Size)
                    return WgslConstructorKind.Components;

                break;
            }

            case WgslMatrixType matrix:
            {
                if (argumentTypes.Length == 1 && argumentTypes[0] is WgslMatrixType source && source.Columns == matrix.Columns && source.Rows == matrix.Rows)
                {
                    parameterTypes = [source.IsAbstract && WgslConversions.Rank(source, matrix) != int.MaxValue ? matrix : source.IsAbstract ? WgslConversions.Concretize(source) : source];
                    return WgslConstructorKind.Conversion;
                }

                if (argumentTypes.Length == matrix.Columns && Array.TrueForAll(argumentTypes, argument => WgslConversions.Rank(argument, matrix.ColumnType) != int.MaxValue))
                {
                    parameterTypes = new WgslType[argumentTypes.Length];
                    Array.Fill(parameterTypes, matrix.ColumnType);
                    return WgslConstructorKind.Components;
                }

                if (argumentTypes.Length == matrix.Columns * matrix.Rows && Array.TrueForAll(argumentTypes, argument => WgslConversions.Rank(argument, matrix.Element) != int.MaxValue))
                {
                    parameterTypes = new WgslType[argumentTypes.Length];
                    Array.Fill(parameterTypes, matrix.Element);
                    return WgslConstructorKind.Components;
                }

                break;
            }

            case WgslArrayType array when array.Count is { } arrayCount:
                if (argumentTypes.Length == arrayCount && Array.TrueForAll(argumentTypes, argument => WgslConversions.Rank(argument, array.Element) != int.MaxValue))
                {
                    parameterTypes = new WgslType[argumentTypes.Length];
                    Array.Fill(parameterTypes, array.Element);
                    return WgslConstructorKind.Components;
                }

                break;

            case WgslStructType structure:
                if (argumentTypes.Length == structure.Members.Count)
                {
                    parameterTypes = new WgslType[argumentTypes.Length];
                    var valid = true;
                    for (var i = 0; i < argumentTypes.Length; i++)
                    {
                        parameterTypes[i] = structure.Members[i].Type;
                        valid &= WgslConversions.Rank(argumentTypes[i], parameterTypes[i]) != int.MaxValue;
                    }

                    if (valid)
                        return WgslConstructorKind.Components;
                }

                break;
        }

        _diagnostics.Fail(call.Offset, call.Length, $"no matching constructor for {type.Name}({WgslNames.FormatTypes(argumentTypes)})");
        parameterTypes = [];
        return default;
    }
}

/// <summary>The type of a call to a function without return type.</summary>
internal sealed class WgslVoidType : WgslType
{
    public static readonly WgslVoidType Instance = new();

    private WgslVoidType()
    {
    }

    public override string Name => "void";

    public override int ComponentCount => 0;

    public override bool Equals(WgslType? other) => ReferenceEquals(this, other);

    public override int GetHashCode() => 0;
}

internal static class WgslLiterals
{
    /// <summary>Parses the digits of a hexadecimal float (after "0x"): <c>[hex]*.[hex]*(p[+-]?[0-9]+)?</c>.</summary>
    public static double ParseHexFloat(string text)
    {
        var exponentIndex = text.IndexOfAny(['p', 'P']);
        var mantissaText = exponentIndex >= 0 ? text[..exponentIndex] : text;
        long exponent = 0;
        if (exponentIndex >= 0)
        {
            var exponentText = text[(exponentIndex + 1)..];
            if (!long.TryParse(exponentText, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out exponent))
            {
                exponent = exponentText.StartsWith('-', StringComparison.Ordinal) ? -100_000 : 100_000;
            }
        }

        var dot = mantissaText.IndexOf('.', StringComparison.Ordinal);
        var integerPart = dot >= 0 ? mantissaText[..dot] : mantissaText;
        var fractionPart = dot >= 0 ? mantissaText[(dot + 1)..] : "";
        var digits = (integerPart + fractionPart).TrimStart('0');
        if (digits.Length == 0)
            return 0;

        var mantissa = BigInteger.Parse("0" + digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
        var binaryExponent = exponent - (4L * fractionPart.Length);

        // Keep 64 significant bits (more than the 53 of a double), with a sticky bit for the rounding
        var bitLength = (long)mantissa.GetBitLength();
        if (bitLength > 64)
        {
            var shift = (int)(bitLength - 64);
            var sticky = (mantissa & ((BigInteger.One << shift) - 1)) != 0;
            mantissa >>= shift;
            if (sticky)
            {
                mantissa |= 1;
            }

            binaryExponent += shift;
        }

        var value = (double)(ulong)mantissa;
        if (binaryExponent > 4096)
            return double.PositiveInfinity;

        if (binaryExponent < -4096)
            return 0;

        return Math.ScaleB(value, (int)binaryExponent);
    }
}
