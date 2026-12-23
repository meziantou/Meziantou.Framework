using System.Globalization;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.WebPlatform.Glsl;

internal sealed partial class GlslParser
{
    private void EnterRecursion(GlslToken token)
    {
        _recursionDepth++;
        if (_recursionDepth > MaxExpressionDepth)
            Fail(token, "Expression too complex");
    }

    private void ExitRecursion() => _recursionDepth--;

    private int ComputeDepth(GlslToken token, params ReadOnlySpan<GlslExpression> children)
    {
        var depth = 0;
        foreach (var child in children)
            depth = Math.Max(depth, child.Depth);

        depth++;
        if (depth > MaxExpressionDepth)
            Fail(token, "Expression too complex");

        return depth;
    }

    private static bool AnyCall(params ReadOnlySpan<GlslExpression> children)
    {
        foreach (var child in children)
        {
            if (child.HasCall)
                return true;
        }

        return false;
    }

    private GlslExpression ParseExpression()
    {
        var left = ParseAssignment();
        while (IsPunctuator(","))
        {
            var comma = Next();
            var right = ParseAssignment();
            if (_version == 100 && (left.Type.IsArray || right.Type.IsArray))
                Fail(comma, "sequence operator is not allowed for arrays in GLSL ES 1.00");

            left = new GlslSequenceExpression { Left = left, Right = right, Type = right.Type, Line = comma.Line, Depth = ComputeDepth(comma, left, right), HasCall = AnyCall(left, right) };
        }

        return left;
    }

    private static GlslOperator? GetAssignmentOperator(GlslToken token)
    {
        if (token.Kind != GlslTokenKind.Punctuator)
            return null;

        return token.Text switch
        {
            "=" => GlslOperator.Assign,
            "+=" => GlslOperator.Add,
            "-=" => GlslOperator.Subtract,
            "*=" => GlslOperator.Multiply,
            "/=" => GlslOperator.Divide,
            "%=" => GlslOperator.Modulo,
            "<<=" => GlslOperator.ShiftLeft,
            ">>=" => GlslOperator.ShiftRight,
            "&=" => GlslOperator.BitwiseAnd,
            "|=" => GlslOperator.BitwiseOr,
            "^=" => GlslOperator.BitwiseXor,
            _ => null,
        };
    }

    private GlslExpression ParseAssignment()
    {
        var start = Peek();
        EnterRecursion(start);
        var target = ParseConditional();
        var op = GetAssignmentOperator(Peek());
        if (op is null)
        {
            ExitRecursion();
            return target;
        }

        var opToken = Next();
        var value = ParseAssignment();
        ExitRecursion();
        return MakeAssignment(op.Value, target, value, opToken);
    }

    private GlslExpression ParseConditional()
    {
        var condition = ParseBinary(0);
        if (!IsPunctuator("?"))
            return condition;

        var question = Next();
        EnterRecursion(question);
        var whenTrue = ParseExpression();
        Expect(":");
        var whenFalse = ParseAssignment();
        ExitRecursion();
        if (!condition.Type.Equals(GlslType.Bool))
            Fail(question, "boolean expression expected");

        if (!whenTrue.Type.Equals(whenFalse.Type))
            Fail(question, "mismatching ternary operator operand types '" + whenTrue.Type + "' and '" + whenFalse.Type + "'");

        if (_version == 100 && whenTrue.Type.IsArray)
            Fail(question, "ternary operator is not allowed for arrays in GLSL ES 1.00");

        if (whenTrue.Type.ContainsSampler || whenTrue.Type.BaseType == GlslBaseType.Void)
            Fail(question, "ternary operator is not allowed for this type");

        var result = new GlslConditionalExpression
        {
            Condition = condition,
            WhenTrue = whenTrue,
            WhenFalse = whenFalse,
            Type = whenTrue.Type,
            Line = question.Line,
            Depth = ComputeDepth(question, condition, whenTrue, whenFalse),
            HasCall = AnyCall(condition, whenTrue, whenFalse),
        };

        if (condition.Constant is not null && whenTrue.Constant is not null && whenFalse.Constant is not null)
            result.Constant = BitConverter.SingleToInt32Bits(condition.Constant[0]) != 0 ? whenTrue.Constant : whenFalse.Constant;

        return result;
    }

    private static (int Precedence, GlslOperator Operator) GetBinaryOperator(GlslToken token)
    {
        if (token.Kind != GlslTokenKind.Punctuator)
            return (0, default);

        return token.Text switch
        {
            "||" => (1, GlslOperator.LogicalOr),
            "^^" => (2, GlslOperator.LogicalXor),
            "&&" => (3, GlslOperator.LogicalAnd),
            "|" => (4, GlslOperator.BitwiseOr),
            "^" => (5, GlslOperator.BitwiseXor),
            "&" => (6, GlslOperator.BitwiseAnd),
            "==" => (7, GlslOperator.Equal),
            "!=" => (7, GlslOperator.NotEqual),
            "<" => (8, GlslOperator.Less),
            ">" => (8, GlslOperator.Greater),
            "<=" => (8, GlslOperator.LessEqual),
            ">=" => (8, GlslOperator.GreaterEqual),
            "<<" => (9, GlslOperator.ShiftLeft),
            ">>" => (9, GlslOperator.ShiftRight),
            "+" => (10, GlslOperator.Add),
            "-" => (10, GlslOperator.Subtract),
            "*" => (11, GlslOperator.Multiply),
            "/" => (11, GlslOperator.Divide),
            "%" => (11, GlslOperator.Modulo),
            _ => (0, default),
        };
    }

    private GlslExpression ParseBinary(int minPrecedence)
    {
        var left = ParseUnary();
        while (true)
        {
            var token = Peek();
            var (precedence, op) = GetBinaryOperator(token);
            if (precedence == 0 || precedence <= minPrecedence)
                return left;

            _position++;
            EnterRecursion(token);
            var right = ParseBinary(precedence);
            ExitRecursion();
            left = MakeBinary(op, left, right, token);
        }
    }

    private GlslExpression ParseUnary()
    {
        var token = Peek();
        if (token.Kind == GlslTokenKind.Punctuator)
        {
            GlslOperator? op = token.Text switch
            {
                "+" => GlslOperator.Plus,
                "-" => GlslOperator.Negate,
                "!" => GlslOperator.LogicalNot,
                "~" => GlslOperator.BitwiseNot,
                "++" => GlslOperator.PreIncrement,
                "--" => GlslOperator.PreDecrement,
                _ => null,
            };

            if (op is not null)
            {
                _position++;
                EnterRecursion(token);
                var operand = ParseUnary();
                ExitRecursion();
                return MakeUnary(op.Value, operand, token);
            }
        }

        return ParsePostfix();
    }

    private GlslExpression ParsePostfix()
    {
        var expression = ParsePrimary();
        while (true)
        {
            var token = Peek();
            if (token.Is("["))
            {
                _position++;
                EnterRecursion(token);
                var index = ParseExpression();
                ExitRecursion();
                Expect("]");
                expression = MakeIndex(expression, index, token);
            }
            else if (token.Is("."))
            {
                _position++;
                var name = Next();
                if (name.Kind != GlslTokenKind.Identifier)
                    Fail(name, "syntax error: expected a field name");

                CheckIdentifier(name);
                if (IsPunctuator("("))
                {
                    if (name.Text != "length" || !IsPunctuator(")", 1))
                        Fail(name, "methods are not supported");

                    _position += 2;
                    if (!expression.Type.IsArray || _version != 300)
                        Fail(name, "length can only be called on arrays");

                    expression = MakeLiteral(GlslType.Int, [BitConverter.Int32BitsToSingle(expression.Type.ArrayLength)], name.Line);
                    continue;
                }

                expression = MakeField(expression, name);
            }
            else if (token.Is("++") || token.Is("--"))
            {
                _position++;
                expression = MakeUnary(token.Text == "++" ? GlslOperator.PostIncrement : GlslOperator.PostDecrement, expression, token);
            }
            else
            {
                return expression;
            }
        }
    }

    private GlslExpression ParsePrimary()
    {
        var token = Next();
        switch (token.Kind)
        {
            case GlslTokenKind.Number:
                return ParseNumberLiteral(token);
            case GlslTokenKind.Punctuator when token.Text == "(":
                {
                    EnterRecursion(token);
                    var expression = ParseExpression();
                    ExitRecursion();
                    Expect(")");
                    return expression;
                }

            case GlslTokenKind.Identifier:
                break;
            default:
                Fail(token, "syntax error");
                break;
        }

        CheckIdentifier(token);
        if (IsKeywordText(token.Text))
        {
            if (token.Text is "true" or "false")
                return MakeLiteral(GlslType.Bool, [BitConverter.Int32BitsToSingle(token.Text == "true" ? 1 : 0)], token.Line);

            var builtinType = GetBuiltinType(token.Text);
            if (builtinType is null || builtinType.BaseType == GlslBaseType.Void || builtinType.BaseType == GlslBaseType.Sampler)
                Fail(token, "syntax error");

            return ParseConstructor(builtinType, token);
        }

        var symbol = Lookup(token.Text);
        if (symbol is GlslStructDefinition structure)
            return ParseConstructor(GlslType.GetStruct(structure), token);

        if (IsPunctuator("("))
        {
            if (symbol is GlslVariable)
                Fail(token, "function call expected, found a variable");

            return ParseFunctionCall(token);
        }

        if (symbol is GlslVariable variable)
            return MakeVariable(variable, token);

        if (_functions.ContainsKey(token.Text) || GlslBuiltins.IsBuiltinName(token.Text, _version))
            Fail(token, "function name expected to be followed by '('");

        if (token.Text.StartsWith("gl_", StringComparison.Ordinal) || token.Text.Contains("__", StringComparison.Ordinal))
            Fail(token, "undeclared identifier");

        Fail(token, "undeclared identifier");
        return null;
    }

    private GlslVariableExpression MakeVariable(GlslVariable variable, GlslToken token)
    {
        CurrentScopeFunction.References.Add(variable);
        if (variable.Block is not null && variable.Block.Instance is { } instance && instance != variable)
            CurrentScopeFunction.References.Add(instance);

        return new GlslVariableExpression { Variable = variable, Type = variable.Type, Line = token.Line, Depth = 1, Constant = variable.ConstantValue };
    }

    /// <summary>
    /// Counts the constants that the compilation creates: a value can have <see cref="MaxVariableSlots"/> slots, and a few
    /// characters of the source are enough to create it.
    /// </summary>
    private void CountConstant(GlslToken token, GlslType type, params ReadOnlySpan<GlslExpression> operands)
    {
        _constantSlots += type.SlotCount;
        foreach (var operand in operands)
            _constantSlots += operand.Type.SlotCount;

        if (_constantSlots > MaxMemorySlots)
            Fail(token, "Total size of the constant expressions exceeds implementation-defined limit");
    }

    private static GlslLiteralExpression MakeLiteral(GlslType type, float[] value, int line) => new() { Type = type, Line = line, Depth = 1, Constant = value };

    private GlslLiteralExpression ParseNumberLiteral(GlslToken token)
    {
        var text = token.Text;
        var isHex = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        var isFloat = !isHex && (text.Contains('.', StringComparison.Ordinal) || text.Contains('e', StringComparison.OrdinalIgnoreCase));
        if (isFloat)
        {
            if (text.EndsWith("f", StringComparison.OrdinalIgnoreCase))
            {
                if (_version == 100)
                    Fail(token, "Floating-point suffix unsupported prior to GLSL ES 3.00");

                text = text[..^1];
            }

            if (!IsValidFloat(text) || !double.TryParse(text, NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out var value))
                throw Error(token, "invalid floating-point constant");

            var single = (float)value;
            if (float.IsInfinity(single))
                Warn(token, "Float overflow");

            return MakeLiteral(GlslType.Float, [single], token.Line);
        }

        var unsigned = false;
        if (text.EndsWith("u", StringComparison.OrdinalIgnoreCase))
        {
            if (_version == 100)
                Fail(token, "invalid integer constant: unsigned integers require GLSL ES 3.00");

            unsigned = true;
            text = text[..^1];
        }

        if (!TryParseIntegerLiteral(text, out var integer, out var overflow))
            Fail(token, "invalid integer constant");

        if (overflow)
            Fail(token, "Integer overflow");

        var bits = unchecked((int)(uint)integer);
        return MakeLiteral(unsigned ? GlslType.UInt : GlslType.Int, [BitConverter.Int32BitsToSingle(bits)], token.Line);
    }

    private static bool IsValidFloat(string text)
    {
        var i = 0;
        var digits = 0;
        while (i < text.Length && char.IsAsciiDigit(text[i]))
        {
            i++;
            digits++;
        }

        if (i < text.Length && text[i] == '.')
        {
            i++;
            while (i < text.Length && char.IsAsciiDigit(text[i]))
            {
                i++;
                digits++;
            }
        }

        if (digits == 0)
            return false;

        if (i < text.Length && text[i] is 'e' or 'E')
        {
            i++;
            if (i < text.Length && text[i] is '+' or '-')
                i++;

            var exponentDigits = 0;
            while (i < text.Length && char.IsAsciiDigit(text[i]))
            {
                i++;
                exponentDigits++;
            }

            if (exponentDigits == 0)
                return false;
        }

        return i == text.Length;
    }

    /// <summary>Parses a decimal, octal or hexadecimal integer literal (without suffix).</summary>
    internal static bool TryParseIntegerLiteral(string text, out long value, out bool overflow)
    {
        value = 0;
        overflow = false;
        if (text.EndsWith("u", StringComparison.OrdinalIgnoreCase))
            text = text[..^1];

        if (text.Length == 0)
            return false;

        int radix;
        var start = 0;
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            radix = 16;
            start = 2;
            if (text.Length == 2)
                return false;
        }
        else if (text.Length > 1 && text[0] == '0')
        {
            radix = 8;
            start = 1;
        }
        else
        {
            radix = 10;
        }

        for (var i = start; i < text.Length; i++)
        {
            var c = text[i];
            var digit = c switch
            {
                >= '0' and <= '9' => c - '0',
                >= 'a' and <= 'f' => c - 'a' + 10,
                >= 'A' and <= 'F' => c - 'A' + 10,
                _ => 99,
            };

            if (digit >= radix)
                return false;

            if (!overflow)
            {
                value = (value * radix) + digit;
                if (value > uint.MaxValue)
                    overflow = true;
            }
        }

        return true;
    }

    private GlslConstructorExpression ParseConstructor(GlslType type, GlslToken token)
    {
        if (IsPunctuator("["))
        {
            if (_version != 300)
                Fail(token, "array constructors require GLSL ES 3.00");

            type = ParseArraySuffix(type, allowUnsized: true);
        }

        if (!IsPunctuator("("))
            Fail(token, "syntax error: a type name must be followed by '(' in an expression");

        var arguments = ParseArguments(token);
        return MakeConstructor(type, arguments, token);
    }

    private List<GlslExpression> ParseArguments(GlslToken token)
    {
        Expect("(");
        var arguments = new List<GlslExpression>();
        if (TryAccept(")"))
            return arguments;

        if (IsKeyword("void") && IsPunctuator(")", 1))
        {
            _position += 2;
            return arguments;
        }

        EnterRecursion(token);
        while (true)
        {
            arguments.Add(ParseAssignment());
            if (TryAccept(","))
                continue;

            Expect(")");
            break;
        }

        ExitRecursion();
        return arguments;
    }

    /// <summary>Finds the overload of a built-in function that the shader has for the types of the arguments.</summary>
    private GlslBuiltinOverload? FindBuiltin(string name, List<GlslType> types, out bool isNameAvailable)
    {
        isNameAvailable = false;
        foreach (var overload in GlslBuiltins.GetOverloads(name) ?? [])
        {
            if (!overload.IsAvailable(_version, _stage, _unit.EnabledExtensions))
                continue;

            isNameAvailable = true;
            if (overload.Parameters.AsSpan().SequenceEqual(CollectionsMarshal.AsSpan(types)))
                return overload;
        }

        return null;
    }

    private GlslExpression ParseFunctionCall(GlslToken name)
    {
        var arguments = ParseArguments(name);
        foreach (var argument in arguments)
        {
            if (argument.Type.BaseType == GlslBaseType.Void)
                Fail(name, "cannot pass a void value as an argument");
        }

        // The functions of a GLSL ES 1.00 shader can overload the built-in functions
        var function = _functions.TryGetValue(name.Text, out var overloads) ? overloads.Find(f => f.Parameters.Count == arguments.Count && f.Parameters.Select(p => p.Type).SequenceEqual(arguments.Select(a => a.Type))) : null;
        if (function is not null)
        {
            for (var i = 0; i < arguments.Count; i++)
            {
                if (function.Parameters[i].Storage is GlslStorage.ParameterOut or GlslStorage.ParameterInOut)
                    CheckLValue(arguments[i], name, isOutArgument: true);
            }

            CurrentScopeFunction.Calls.Add(function);
            var args = arguments.ToArray();
            return new GlslCallExpression { Function = function, Arguments = args, Type = function.ReturnType, Line = name.Line, Depth = ComputeDepth(name, args), HasCall = true };
        }

        var match = FindBuiltin(name.Text, arguments.ConvertAll(a => a.Type), out var isNameAvailable);
        if (match is null)
        {
            Fail(name, overloads is null && !isNameAvailable && GlslBuiltins.GetOverloads(name.Text) is not null
                ? "no matching overloaded function found (the function is not available in this shader)"
                : "no matching overloaded function found");
        }

        for (var i = 0; i < arguments.Count; i++)
        {
            if ((match.OutParameters & (1 << i)) != 0)
                CheckLValue(arguments[i], name, isOutArgument: true);
        }

        if (match.Texture.HasFlag(GlslTextureFlags.Offset))
        {
            var offsetIndex = match.Texture.HasFlag(GlslTextureFlags.Bias) ? arguments.Count - 2 : arguments.Count - 1;
            var offset = arguments[offsetIndex];
            if (offset.Constant is null)
                Fail(name, "Texture offset must be a constant expression");

            foreach (var component in offset.Constant)
            {
                var value = BitConverter.SingleToInt32Bits(component);
                if (value < _options.MinProgramTexelOffset || value > _options.MaxProgramTexelOffset)
                    Fail(name, "Texture offset value out of valid range");
            }
        }

        var array = arguments.ToArray();
        var result = new GlslBuiltinCallExpression { Builtin = match, Arguments = array, Type = match.ReturnType, Line = name.Line, Depth = ComputeDepth(name, array), HasCall = AnyCall(array) };
        if (match.IsFoldable && match.OutParameters == 0 && Array.TrueForAll(array, a => a.Constant is not null))
        {
            CountConstant(name, result.Type, array);
            result.Constant = GlslConstantFolder.Evaluate(result);
        }

        return result;
    }

    private GlslConstructorExpression MakeConstructor(GlslType type, List<GlslExpression> arguments, GlslToken token)
    {
        if (arguments.Count == 0)
            Fail(token, "constructor does not have any arguments");

        foreach (var argument in arguments)
        {
            if (argument.Type.BaseType == GlslBaseType.Void)
                Fail(token, "cannot construct from a void value");
        }

        if (type.IsArray)
        {
            if (type.ArrayLength < 0)
                type = type.ElementType!.MakeArray(arguments.Count);

            if (arguments.Count != type.ArrayLength)
                Fail(token, "array constructor needs one argument per array element");

            // The size of an unsized array is the number of arguments: the limit of the declared variables applies to it
            if ((long)type.ArrayLength * Math.Max(type.ElementType!.SlotCount, 1) > MaxVariableSlots)
                Fail(token, "Size of constructed array exceeds implementation-defined limit");

            foreach (var argument in arguments)
            {
                if (!argument.Type.Equals(type.ElementType))
                    Fail(token, "cannot convert parameter from '" + argument.Type + "' to '" + type.ElementType + "'");
            }
        }
        else if (type.Struct is not null)
        {
            if (type.ContainsSampler)
                Fail(token, "cannot construct a structure that contains a sampler");

            if (arguments.Count != type.Struct.Fields.Count)
                Fail(token, "Number of constructor parameters does not match the number of structure fields");

            for (var i = 0; i < arguments.Count; i++)
            {
                if (!arguments[i].Type.Equals(type.Struct.Fields[i].Type))
                    Fail(token, "Structure constructor arguments do not match structure fields");
            }
        }
        else
        {
            var needed = type.ComponentCount;
            var total = 0;
            for (var i = 0; i < arguments.Count; i++)
            {
                var argumentType = arguments[i].Type;
                if (!argumentType.IsBasic)
                    Fail(token, "cannot convert a '" + argumentType + "' in a constructor");

                if (type.IsMatrix && argumentType.IsMatrix && arguments.Count > 1)
                    Fail(token, "constructing matrix from matrix can only take one argument");

                if (total >= needed)
                    Fail(token, "too many arguments");

                total += argumentType.ComponentCount;
            }

            var single = arguments.Count == 1 && (arguments[0].Type.IsScalar || (type.IsMatrix && arguments[0].Type.IsMatrix));
            if (!single && total < needed)
                Fail(token, "not enough data provided for construction");
        }

        var array = arguments.ToArray();
        var result = new GlslConstructorExpression { Arguments = array, Type = type, Line = token.Line, Depth = ComputeDepth(token, array), HasCall = AnyCall(array) };
        if (Array.TrueForAll(array, a => a.Constant is not null))
        {
            CountConstant(token, type, array);
            result.Constant = GlslConstantFolder.Evaluate(result);
        }

        return result;
    }

    private GlslExpression MakeField(GlslExpression expression, GlslToken name)
    {
        var type = expression.Type;
        if (type.Struct is not null && !type.IsArray)
        {
            var index = type.Struct.IndexOf(name.Text);
            if (index < 0)
                Fail(name, "no such field in structure");

            var field = type.Struct.Fields[index];
            var result = new GlslFieldExpression { Base = expression, FieldIndex = index, Type = field.Type, Line = name.Line, Depth = ComputeDepth(name, expression), HasCall = expression.HasCall };
            if (expression.Constant is not null)
            {
                CountConstant(name, field.Type);
                result.Constant = expression.Constant.AsSpan(field.SlotOffset, field.Type.SlotCount).ToArray();
            }

            return result;
        }

        if (type.IsVector)
        {
            var components = ParseSwizzle(name, type.Rows);
            var result = new GlslSwizzleExpression { Base = expression, Components = components, Type = GlslType.GetVector(type.BaseType, components.Length), Line = name.Line, Depth = ComputeDepth(name, expression), HasCall = expression.HasCall };
            if (expression.Constant is not null)
                result.Constant = components.Select(c => expression.Constant[c]).ToArray();

            return result;
        }

        Fail(name, "field selection requires structure or vector on left hand side");
        return null;
    }

    private int[] ParseSwizzle(GlslToken name, int size)
    {
        var text = name.Text;
        if (text.Length is 0 or > 4)
            Fail(name, "illegal vector field selection");

        var components = new int[text.Length];
        var set = -1;
        for (var i = 0; i < text.Length; i++)
        {
            var (component, componentSet) = text[i] switch
            {
                'x' => (0, 0),
                'y' => (1, 0),
                'z' => (2, 0),
                'w' => (3, 0),
                'r' => (0, 1),
                'g' => (1, 1),
                'b' => (2, 1),
                'a' => (3, 1),
                's' => (0, 2),
                't' => (1, 2),
                'p' => (2, 2),
                'q' => (3, 2),
                _ => (-1, -1),
            };

            if (component < 0)
                Fail(name, "illegal vector field selection");

            if (set >= 0 && set != componentSet)
                Fail(name, "illegal vector field selection: mixed component sets");

            if (component >= size)
                Fail(name, "vector field selection out of range");

            set = componentSet;
            components[i] = component;
        }

        return components;
    }

    private GlslIndexExpression MakeIndex(GlslExpression expression, GlslExpression index, GlslToken token)
    {
        var type = expression.Type;
        if (!type.IsArray && !type.IsMatrix && !type.IsVector)
            Fail(token, "left of '[' is not of type array, matrix, or vector");

        if (!index.Type.IsScalar || !(index.Type.BaseType == GlslBaseType.Int || (_version == 300 && index.Type.BaseType == GlslBaseType.UInt)))
            Fail(token, "integer expression required");

        var length = type.IsArray ? type.ArrayLength : type.IsMatrix ? type.Columns : type.Rows;
        if (index.Constant is not null)
        {
            var value = BitConverter.SingleToInt32Bits(index.Constant[0]);
            if (index.Type.BaseType == GlslBaseType.UInt ? (uint)value >= (uint)length : value < 0 || value >= length)
                Fail(token, "index out of range '" + (index.Type.BaseType == GlslBaseType.UInt ? ((uint)value).ToString(CultureInfo.InvariantCulture) : value.ToString(CultureInfo.InvariantCulture)) + "'");
        }
        else
        {
            if (type.IsArray && type.ContainsSampler)
                Fail(token, "array index for samplers must be constant integral expressions");

            if (GetRootVariable(expression) is { } root)
            {
                if (root.Block is not null && root.Block.ArrayLength > 0 && root == root.Block.Instance && expression is GlslVariableExpression)
                    Fail(token, "array indexes for uniform block arrays must be constant integral expressions");

                if (root.Name == "gl_FragData")
                    Fail(token, "array index for gl_FragData must be constant zero");
            }

            if (IsWebGL1Strict && !IsConstantIndexExpression(index))
            {
                var skip = _stage == GlslShaderStage.Vertex && GetRootVariable(expression)?.Storage == GlslStorage.Uniform;
                if (!skip)
                    Fail(token, "Index expression must be constant");
            }
        }

        var elementType = type.IndexedType;
        var result = new GlslIndexExpression { Base = expression, Index = index, Type = elementType, Line = token.Line, Depth = ComputeDepth(token, expression, index), HasCall = AnyCall(expression, index) };
        if (expression.Constant is not null && index.Constant is not null)
        {
            var element = BitConverter.SingleToInt32Bits(index.Constant[0]);
            CountConstant(token, elementType);
            result.Constant = expression.Constant.AsSpan(element * elementType.SlotCount, elementType.SlotCount).ToArray();
        }

        return result;
    }

    /// <summary>A constant-index-expression of the Appendix A: constants, loop indices and the expressions of them.</summary>
    private static bool IsConstantIndexExpression(GlslExpression expression) => expression switch
    {
        { Constant: not null } => true,
        GlslVariableExpression variable => variable.Variable.IsLoopIndex,
        GlslBinaryExpression binary => IsConstantIndexExpression(binary.Left) && IsConstantIndexExpression(binary.Right),
        GlslUnaryExpression unary => unary.Operator is not (GlslOperator.PreIncrement or GlslOperator.PreDecrement or GlslOperator.PostIncrement or GlslOperator.PostDecrement) && IsConstantIndexExpression(unary.Operand),
        GlslConditionalExpression conditional => IsConstantIndexExpression(conditional.Condition) && IsConstantIndexExpression(conditional.WhenTrue) && IsConstantIndexExpression(conditional.WhenFalse),
        GlslConstructorExpression constructor => Array.TrueForAll(constructor.Arguments, IsConstantIndexExpression),
        GlslBuiltinCallExpression call => call.Builtin.IsFoldable && Array.TrueForAll(call.Arguments, IsConstantIndexExpression),
        GlslSwizzleExpression swizzle => IsConstantIndexExpression(swizzle.Base),
        GlslFieldExpression field => IsConstantIndexExpression(field.Base),
        GlslIndexExpression index => IsConstantIndexExpression(index.Base) && IsConstantIndexExpression(index.Index),
        _ => false,
    };

    private static GlslVariable? GetRootVariable(GlslExpression expression) => expression switch
    {
        GlslVariableExpression variable => variable.Variable,
        GlslIndexExpression index => GetRootVariable(index.Base),
        GlslFieldExpression field => GetRootVariable(field.Base),
        GlslSwizzleExpression swizzle => GetRootVariable(swizzle.Base),
        _ => null,
    };

    /// <summary>Checks that an expression is an l-value and records the write of its variable.</summary>
    private void CheckLValue(GlslExpression expression, GlslToken token, bool isOutArgument)
    {
        switch (expression)
        {
            case GlslVariableExpression:
                break;
            case GlslIndexExpression index:
                CheckLValue(index.Base, token, isOutArgument);
                return;
            case GlslFieldExpression field:
                CheckLValue(field.Base, token, isOutArgument);
                return;
            case GlslSwizzleExpression swizzle:
                if (swizzle.Components.Distinct().Count() != swizzle.Components.Length)
                    Fail(token, "l-value of swizzle cannot have duplicate components");

                CheckLValue(swizzle.Base, token, isOutArgument);
                return;
            default:
                Fail(token, "l-value required");
                return;
        }

        var variable = ((GlslVariableExpression)expression).Variable;
        if (variable.IsReadOnly || variable.Storage is GlslStorage.Const or GlslStorage.Uniform or GlslStorage.VertexInput or GlslStorage.FragmentInput)
            Fail(token, "l-value required (can't modify " + (variable.Storage == GlslStorage.Const ? "a const" : variable.Storage == GlslStorage.Uniform ? "a uniform" : "an input") + " '" + variable.Name + "')");

        if (variable.Type.ContainsSampler)
            Fail(token, "l-value required (can't modify a sampler)");

        if (_protectedLoopIndices.Contains(variable))
        {
            Fail(token, isOutArgument
                ? "Loop index cannot be used as argument to a function out or inout parameter"
                : "Loop index cannot be statically assigned to within the body of the loop");
        }

        CurrentScopeFunction.Writes.Add(variable);
    }

    private GlslAssignmentExpression MakeAssignment(GlslOperator op, GlslExpression target, GlslExpression value, GlslToken token)
    {
        CheckLValue(target, token, isOutArgument: false);
        if (op == GlslOperator.Assign)
        {
            if (!target.Type.Equals(value.Type))
                Fail(token, "cannot convert from '" + value.Type + "' to '" + target.Type + "'");

            if (_version == 100 && target.Type.ContainsArray)
                Fail(token, "arrays cannot be assigned in GLSL ES 1.00");
        }
        else
        {
            var resultType = GetBinaryResultType(op, target.Type, value.Type);
            if (resultType is null || !resultType.Equals(target.Type))
                Fail(token, "wrong operand types - no operation '" + token.Text + "' exists that takes a left-hand operand of type '" + target.Type + "' and a right operand of type '" + value.Type + "' (or there is no acceptable conversion)");
        }

        return new GlslAssignmentExpression { Operator = op, Target = target, Value = value, Type = target.Type, Line = token.Line, Depth = ComputeDepth(token, target, value), HasCall = AnyCall(target, value) };
    }

    private GlslUnaryExpression MakeUnary(GlslOperator op, GlslExpression operand, GlslToken token)
    {
        var type = operand.Type;
        var valid = op switch
        {
            GlslOperator.Negate or GlslOperator.Plus => type.IsNumeric,
            GlslOperator.LogicalNot => type.Equals(GlslType.Bool),
            GlslOperator.BitwiseNot => _version == 300 && type.IsInteger && !type.IsArray,
            _ => type.IsNumeric,
        };

        if (!valid)
            Fail(token, "wrong operand type - no operation '" + token.Text + "' exists that takes an operand of type '" + type + "' (or there is no acceptable conversion)");

        if (op is GlslOperator.PreIncrement or GlslOperator.PreDecrement or GlslOperator.PostIncrement or GlslOperator.PostDecrement)
            CheckLValue(operand, token, isOutArgument: false);

        var result = new GlslUnaryExpression { Operator = op, Operand = operand, Type = type, Line = token.Line, Depth = ComputeDepth(token, operand), HasCall = operand.HasCall };
        if (operand.Constant is not null && op is GlslOperator.Negate or GlslOperator.Plus or GlslOperator.LogicalNot or GlslOperator.BitwiseNot)
        {
            CountConstant(token, type, operand);
            result.Constant = GlslConstantFolder.Evaluate(result);
        }

        return result;
    }

    /// <summary>Gets the type of the result of a binary operator, or null when the operands are invalid.</summary>
    private GlslType? GetBinaryResultType(GlslOperator op, GlslType left, GlslType right)
    {
        switch (op)
        {
            case GlslOperator.Add or GlslOperator.Subtract or GlslOperator.Multiply or GlslOperator.Divide:
                if (!left.IsNumeric || !right.IsNumeric || left.BaseType != right.BaseType)
                    return null;

                if (op == GlslOperator.Multiply && (left.IsMatrix || right.IsMatrix) && !left.IsScalar && !right.IsScalar)
                {
                    if (left.IsMatrix && right.IsMatrix)
                        return left.Columns == right.Rows ? GlslType.GetMatrix(right.Columns, left.Rows) : null;

                    if (left.IsMatrix)
                        return right.IsVector && left.Columns == right.Rows ? GlslType.GetVector(GlslBaseType.Float, left.Rows) : null;

                    return left.IsVector && left.Rows == right.Rows ? GlslType.GetVector(GlslBaseType.Float, right.Columns) : null;
                }

                if (left.IsScalar)
                    return right;

                if (right.IsScalar)
                    return left;

                return left.Equals(right) ? left : null;

            case GlslOperator.Modulo or GlslOperator.BitwiseAnd or GlslOperator.BitwiseOr or GlslOperator.BitwiseXor:
                if (_version != 300 || !left.IsInteger || !right.IsInteger || left.IsArray || right.IsArray || left.BaseType != right.BaseType)
                    return null;

                if (left.IsScalar)
                    return right;

                if (right.IsScalar)
                    return left;

                return left.Equals(right) ? left : null;

            case GlslOperator.ShiftLeft or GlslOperator.ShiftRight:
                if (_version != 300 || !left.IsInteger || !right.IsInteger || left.IsArray || right.IsArray)
                    return null;

                if (right.IsScalar)
                    return left;

                return left.Rows == right.Rows ? left : null;

            case GlslOperator.Less or GlslOperator.Greater or GlslOperator.LessEqual or GlslOperator.GreaterEqual:
                return left.IsScalar && left.IsNumeric && left.Equals(right) ? GlslType.Bool : null;

            case GlslOperator.Equal or GlslOperator.NotEqual:
                if (!left.Equals(right) || left.ContainsSampler || left.BaseType == GlslBaseType.Void || (_version == 100 && left.ContainsArray))
                    return null;

                return GlslType.Bool;

            case GlslOperator.LogicalAnd or GlslOperator.LogicalOr or GlslOperator.LogicalXor:
                return left.Equals(GlslType.Bool) && right.Equals(GlslType.Bool) ? GlslType.Bool : null;
        }

        return null;
    }

    private GlslBinaryExpression MakeBinary(GlslOperator op, GlslExpression left, GlslExpression right, GlslToken token)
    {
        var type = GetBinaryResultType(op, left.Type, right.Type);
        if (type is null)
            Fail(token, "wrong operand types - no operation '" + token.Text + "' exists that takes a left-hand operand of type '" + left.Type + "' and a right operand of type '" + right.Type + "' (or there is no acceptable conversion)");

        var result = new GlslBinaryExpression { Operator = op, Left = left, Right = right, Type = type, Line = token.Line, Depth = ComputeDepth(token, left, right), HasCall = AnyCall(left, right) };
        if (left.Constant is not null && right.Constant is not null)
        {
            CountConstant(token, type, left, right);
            result.Constant = GlslConstantFolder.Evaluate(result);
        }

        return result;
    }
}
