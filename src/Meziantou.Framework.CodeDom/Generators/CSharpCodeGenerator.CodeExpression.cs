namespace Meziantou.Framework.CodeDom;

public partial class CSharpCodeGenerator
{
    protected virtual void WriteExpression(IndentedTextWriter writer, Expression? expression)
    {
        if (expression is null)
            return;

        WriteBeforeComments(writer, expression);
        switch (expression)
        {
            case BinaryExpression o:
                WriteBinaryExpression(writer, o);
                break;

            case UnaryExpression o:
                WriteUnaryExpression(writer, o);
                break;

            case LiteralExpression o:
                WriteLiteralExpression(writer, o);
                break;

            case ArgumentReferenceExpression o:
                WriteArgumentReferenceExpression(writer, o);
                break;

            case MemberReferenceExpression o:
                WriteMemberReferenceExpression(writer, o);
                break;

            case MethodInvokeExpression o:
                WriteMethodInvokeExpression(writer, o);
                break;

            case ThisExpression o:
                WriteThisExpression(writer, o);
                break;

            case MethodInvokeArgumentExpression o:
                WriteMethodInvokeArgumentExpression(writer, o);
                break;

            case ArrayIndexerExpression o:
                WriteArrayIndexerExpression(writer, o);
                break;

            case BaseExpression o:
                WriteBaseExpression(writer, o);
                break;

            case DefaultValueExpression o:
                WriteDefaultValueExpression(writer, o);
                break;

            case NameofExpression o:
                WriteNameofExpression(writer, o);
                break;

            case NewObjectExpression o:
                WriteNewObjectExpression(writer, o);
                break;

            case SnippetExpression o:
                WriteSnippetExpression(writer, o);
                break;

            case ValueArgumentExpression o:
                WriteValueArgumentExpression(writer, o);
                break;

            case CastExpression o:
                WriteCastExpression(writer, o);
                break;

            case ConvertExpression o:
                WriteConvertExpression(writer, o);
                break;

            case TypeOfExpression o:
                WriteTypeOfExpression(writer, o);
                break;

            case VariableReferenceExpression o:
                WriteVariableReferenceExpression(writer, o);
                break;

            case TypeReferenceExpression o:
                WriteTypeReferenceExpression(writer, o);
                break;

            case AwaitExpression o:
                WriteAwaitExpression(writer, o);
                break;

            case NewArrayExpression o:
                WriteNewArrayExpression(writer, o);
                break;

            case IsInstanceOfTypeExpression o:
                WriteIsInstanceOfTypeExpression(writer, o);
                break;

            default:
                throw new NotSupportedException();
        }

        WriteAfterComments(writer, expression);
    }

    /// <summary>
    /// Writes an expression whose usual form is not valid at this place: an increment used as a statement has no parentheses, the
    /// operand of an <c>await</c> at the start of a <c>for</c> has some, and <c>nameof</c> needs the full name of a predefined type.
    /// The virtual methods write the expression, as at any other place.
    /// </summary>
    private void WriteExpressionInAlternateForm(IndentedTextWriter writer, Expression expression)
    {
        WriteExpressionInAlternateForm(writer, expression, expression);
    }

    /// <summary>Writes an expression that contains, or is, an expression whose usual form is not valid at this place.</summary>
    private void WriteExpressionInAlternateForm(IndentedTextWriter writer, Expression expression, Expression alternateFormExpression)
    {
        var previous = writer.AlternateFormExpression;
        writer.AlternateFormExpression = alternateFormExpression;
        try
        {
            WriteExpression(writer, expression);
        }
        finally
        {
            writer.AlternateFormExpression = previous;
        }
    }

    /// <summary>
    /// Writes the target of a member access, an index or a call, or the operand of a unary operator or a cast. The expressions
    /// that contain an operator write their own parentheses, except the ones that are only ambiguous at these places:
    /// <c>await t.Length</c> awaits <c>t.Length</c>, <c>-1.CompareTo(1)</c> is <c>-(1.CompareTo(1))</c>,
    /// <c>(byte)1.ToString()</c> casts the result of <c>ToString</c> and <c>new int[3][0]</c> creates an array of arrays.
    /// </summary>
    private void WriteOperand(IndentedTextWriter writer, Expression? expression)
    {
        if (expression is AwaitExpression or NewArrayExpression || (expression is LiteralExpression literal && (IsNegativeNumber(literal.Value) || IsSmallInteger(literal.Value))))
        {
            writer.Write("(");
            WriteExpression(writer, expression);
            writer.Write(")");
        }
        else
        {
            WriteExpression(writer, expression);
        }
    }

    /// <summary>Writes the name of a reference. The name of an expression in alternate form is a contextual keyword at this place, so it is escaped.</summary>
    private void WriteReferenceName(IndentedTextWriter writer, Expression expression, string? name)
    {
        if (writer.AlternateFormExpression == expression)
        {
            writer.Write("@");
        }

        WriteIdentifier(writer, name);
    }

    /// <summary>
    /// Gets the method of a call that C# does not read as a call when it is the left operand of a multiplication. In
    /// <c>from(a, b) * c</c> and <c>partial(a, b) * c</c>, <c>(a, b)*</c> is read as a type and <c>c</c> as a name, so the code is a
    /// query expression or the declaration of a partial member. The latter is also true for <c>x.partial(a, b) * c</c>.
    /// </summary>
    private static Expression? GetMethodReadAsKeywordBeforeMultiplication(Expression? expression)
    {
        while (expression is AwaitExpression awaitExpression)
        {
            expression = awaitExpression.Expression;
        }

        if (expression is MethodInvokeExpression { Parameters.Count: 0, Arguments.Count: >= 2, Method: { } method } &&
            (GetSimpleName(method) is "from" or "partial" || method is MemberReferenceExpression { Name: "partial" }))
        {
            return method;
        }

        return null;
    }

    /// <summary>Gets the name of a reference that has no target.</summary>
    private static string? GetSimpleName(Expression? expression)
    {
        return expression switch
        {
            VariableReferenceExpression o => o.Name,
            ArgumentReferenceExpression o => o.Name,
            MemberReferenceExpression { TargetObject: null } o => o.Name,
            _ => null,
        };
    }

    /// <summary>Gets whether the literal of <paramref name="value"/> starts with a minus sign.</summary>
    private static bool IsNegativeNumber(object? value)
    {
        return value switch
        {
            sbyte number => number < 0,
            short number => number < 0,
            int number => number < 0,
            long number => number < 0,
            float number => float.IsNegative(number) && float.IsFinite(number),
            double number => double.IsNegative(number) && double.IsFinite(number),
            decimal number => decimal.IsNegative(number),
            _ => false,
        };
    }

    /// <summary>Gets whether <paramref name="value"/> is an integer whose type has no literal in C#, so a cast gives its type.</summary>
    private static bool IsSmallInteger(object? value) => value is sbyte or byte or short or ushort;

    protected virtual void WriteIsInstanceOfTypeExpression(IndentedTextWriter writer, IsInstanceOfTypeExpression expression)
    {
        writer.Write("(");
        WriteExpression(writer, expression.Expression);
        writer.Write(" is ");

        // The type is at a place where C# also accepts a pattern
        var previous = writer.AlternateFormExpression;
        writer.AlternateFormExpression = expression;
        try
        {
            WriteTypeReference(writer, expression.Type);
        }
        finally
        {
            writer.AlternateFormExpression = previous;
        }

        writer.Write(")");
    }

    protected virtual void WriteTypeReferenceExpression(IndentedTextWriter writer, TypeReferenceExpression expression)
    {
        if (expression.Type is not null && (writer.AlternateFormExpression == expression || IsNullableValueType(expression.Type, out _)))
        {
            // "int?" is not valid in an expression, and "int" is not valid in "nameof"
            WriteTypeFullName(writer, expression.Type);
        }
        else
        {
            WriteTypeReference(writer, expression.Type);
        }
    }

    protected virtual void WriteThisExpression(IndentedTextWriter writer, ThisExpression expression)
    {
        writer.Write("this");
    }

    protected virtual void WriteBaseExpression(IndentedTextWriter writer, BaseExpression expression)
    {
        writer.Write("base");
    }

    protected virtual void WriteMethodInvokeExpression(IndentedTextWriter writer, MethodInvokeExpression expression)
    {
        WriteOperand(writer, expression.Method);
        WriteGenericParameters(writer, expression.Parameters);
        writer.Write("(");
        Write(writer, expression.Arguments, ", ");
        writer.Write(")");
    }

    protected virtual void WriteMethodInvokeArgumentExpression(IndentedTextWriter writer, MethodInvokeArgumentExpression expression)
    {
        if (!string.IsNullOrEmpty(expression.Name))
        {
            WriteIdentifier(writer, expression.Name);
            writer.Write(": ");
        }

        WriteDirection(writer, expression.Direction);
        WriteExpression(writer, expression.Value);
    }

    protected virtual void WriteArgumentReferenceExpression(IndentedTextWriter writer, ArgumentReferenceExpression expression)
    {
        WriteReferenceName(writer, expression, expression.Name);
    }

    protected virtual void WriteMemberReferenceExpression(IndentedTextWriter writer, MemberReferenceExpression expression)
    {
        if (expression.TargetObject is not null)
        {
            WriteOperand(writer, expression.TargetObject);
            writer.Write(".");
        }

        WriteReferenceName(writer, expression, expression.Name);
    }

    protected virtual void WriteLiteralExpression(IndentedTextWriter writer, LiteralExpression expression)
    {
        switch (expression.Value)
        {
            case null:
                WriteNullLiteral(writer);
                return;

            case bool value:
                WriteBooleanLiteral(writer, value);
                break;

            case sbyte value:
                WriteSByteLiteral(writer, value);
                return;

            case byte value:
                WriteByteLiteral(writer, value);
                return;

            case short value:
                WriteInt16Literal(writer, value);
                return;

            case ushort value:
                WriteUInt16Literal(writer, value);
                return;

            case int value:
                WriteInt32Literal(writer, value);
                return;

            case uint value:
                WriteUint32Literal(writer, value);
                return;

            case long value:
                Int64Literal(writer, value);
                return;

            case ulong value:
                WriteUInt64Literal(writer, value);
                return;

            case float value:
                WriteSingleLiteral(writer, value);
                return;

            case double value:
                WriteDoubleLiteral(writer, value);
                return;

            case decimal value:
                WriteDecimalLiteral(writer, value);
                return;

            case char value:
                WriteCharLiteral(writer, value);
                break;

            case string value:
                WriteStringLiteral(writer, value);
                return;

            default:
                throw new NotSupportedException();
        }
    }

    protected virtual void WriteNullLiteral(IndentedTextWriter writer)
    {
        writer.Write("null");
    }

    protected virtual void WriteBooleanLiteral(IndentedTextWriter writer, bool value)
    {
        if (value)
        {
            writer.Write("true");
        }
        else
        {
            writer.Write("false");
        }
    }

    protected virtual void WriteSByteLiteral(IndentedTextWriter writer, sbyte value)
    {
        writer.Write("(sbyte)");
        writer.Write(value.ToString(CultureInfo.InvariantCulture));
    }

    protected virtual void WriteByteLiteral(IndentedTextWriter writer, byte value)
    {
        writer.Write("(byte)");
        writer.Write(value.ToString(CultureInfo.InvariantCulture));
    }

    protected virtual void WriteInt16Literal(IndentedTextWriter writer, short value)
    {
        writer.Write("(short)");
        writer.Write(value.ToString(CultureInfo.InvariantCulture));
    }

    protected virtual void WriteUInt16Literal(IndentedTextWriter writer, ushort value)
    {
        writer.Write("(ushort)");
        writer.Write(value.ToString(CultureInfo.InvariantCulture));
    }

    protected virtual void WriteInt32Literal(IndentedTextWriter writer, int value)
    {
        writer.Write(value.ToString(CultureInfo.InvariantCulture));
    }

    protected virtual void WriteUint32Literal(IndentedTextWriter writer, uint value)
    {
        writer.Write(value.ToString(CultureInfo.InvariantCulture));
        writer.Write("u");
    }

    protected virtual void Int64Literal(IndentedTextWriter writer, long value)
    {
        writer.Write(value.ToString(CultureInfo.InvariantCulture));
        writer.Write("L");
    }

    protected virtual void WriteUInt64Literal(IndentedTextWriter writer, ulong value)
    {
        writer.Write(value.ToString(CultureInfo.InvariantCulture));
        writer.Write("uL");
    }

    protected virtual void WriteStringLiteral(IndentedTextWriter writer, string value)
    {
        writer.Write('"');
        for (var i = 0; i < value.Length; i++)
        {
            if (i + 1 < value.Length && char.IsSurrogatePair(value[i], value[i + 1]))
            {
                writer.Write(value[i]);
                writer.Write(value[i + 1]);
                i++;
            }
            else
            {
                WriteEscapedChar(writer, value[i], quote: '"');
            }
        }

        writer.Write('"');
    }

    protected virtual void WriteCharLiteral(IndentedTextWriter writer, char value)
    {
        writer.Write('\'');
        WriteEscapedChar(writer, value, quote: '\'');
        writer.Write('\'');
    }

    /// <summary>Writes a character of a regular string or character literal delimited by <paramref name="quote"/>.</summary>
    private static void WriteEscapedChar(IndentedTextWriter writer, char c, char quote)
    {
        switch (c)
        {
            case '\t':
                writer.Write(@"\t");
                break;

            case '\r':
                writer.Write(@"\r");
                break;

            case '\n':
                writer.Write(@"\n");
                break;

            case '\a':
                writer.Write(@"\a");
                break;

            case '\b':
                writer.Write(@"\b");
                break;

            case '\f':
                writer.Write(@"\f");
                break;

            case '\v':
                writer.Write(@"\v");
                break;

            case '\0':
                writer.Write(@"\0");
                break;

            case '\\':
                writer.Write(@"\\");
                break;

            // The other line terminators of C#: a literal cannot contain them
            case NextLine or LineSeparator or ParagraphSeparator:
                WriteUnicodeEscapeSequence(writer, c);
                break;

            // A surrogate that is not in a pair: the encodings replace it with U+FFFD
            case >= '\uD800' and <= '\uDFFF':
                WriteUnicodeEscapeSequence(writer, c);
                break;

            default:
                if (c == quote)
                {
                    writer.Write('\\');
                }

                writer.Write(c);
                break;
        }

        static void WriteUnicodeEscapeSequence(IndentedTextWriter writer, char c)
        {
            writer.Write(@"\u");
            writer.Write(((int)c).ToString("X4", CultureInfo.InvariantCulture));
        }
    }

    protected virtual void WriteDecimalLiteral(IndentedTextWriter writer, decimal value)
    {
        if (value == 0 && decimal.IsNegative(value))
        {
            // decimal.ToString does not write the sign of a negative zero
            writer.Write("-");
        }

        writer.Write(value.ToString(CultureInfo.InvariantCulture));
        writer.Write("m");
    }

    protected virtual void WriteSingleLiteral(IndentedTextWriter writer, float value)
    {
        if (float.IsNaN(value))
        {
            writer.Write("float.NaN");
        }
        else if (float.IsNegativeInfinity(value))
        {
            writer.Write("float.NegativeInfinity");
        }
        else if (float.IsPositiveInfinity(value))
        {
            writer.Write("float.PositiveInfinity");
        }
        else
        {
            writer.Write(value.ToString(CultureInfo.InvariantCulture));
            writer.Write("F");
        }
    }

    protected virtual void WriteDoubleLiteral(IndentedTextWriter writer, double value)
    {
        if (double.IsNaN(value))
        {
            writer.Write("double.NaN");
        }
        else if (double.IsNegativeInfinity(value))
        {
            writer.Write("double.NegativeInfinity");
        }
        else if (double.IsPositiveInfinity(value))
        {
            writer.Write("double.PositiveInfinity");
        }
        else
        {
            writer.Write(value.ToString("R", CultureInfo.InvariantCulture));
            writer.Write("D");
        }
    }

    protected virtual void WriteBinaryExpression(IndentedTextWriter writer, BinaryExpression expression)
    {
        writer.Write("(");
        if (expression is { Operator: BinaryOperator.Multiply, LeftExpression: NewArrayExpression })
        {
            // "new T[a] * b" is read as a pointer type
            WriteOperand(writer, expression.LeftExpression);
        }
        else if (expression is { Operator: BinaryOperator.Multiply, LeftExpression: { } left } && GetMethodReadAsKeywordBeforeMultiplication(left) is { } method)
        {
            WriteExpressionInAlternateForm(writer, left, method);
        }
        else
        {
            WriteExpression(writer, expression.LeftExpression);
        }

        writer.Write(" ");
        writer.Write(WriteBinaryOperator(expression.Operator));
        writer.Write(" ");
        WriteExpression(writer, expression.RightExpression);
        writer.Write(")");
    }

    protected virtual void WriteUnaryExpression(IndentedTextWriter writer, UnaryExpression expression)
    {
        var hasParentheses = writer.AlternateFormExpression != expression;
        if (hasParentheses)
        {
            writer.Write("(");
        }

        if (IsPrefixOperator(expression.Operator))
        {
            writer.Write(WriteUnaryOperator(expression.Operator));
            WriteOperand(writer, expression.Expression);
        }
        else
        {
            WriteOperand(writer, expression.Expression);
            writer.Write(WriteUnaryOperator(expression.Operator));
        }

        if (hasParentheses)
        {
            writer.Write(")");
        }
    }

    protected virtual void WriteArrayIndexerExpression(IndentedTextWriter writer, ArrayIndexerExpression expression)
    {
        WriteOperand(writer, expression.ArrayExpression);
        writer.Write("[");
        Write(writer, expression.Indices, ", ");
        writer.Write("]");
    }

    protected virtual void WriteDefaultValueExpression(IndentedTextWriter writer, DefaultValueExpression expression)
    {
        writer.Write("default");
        if (expression.Type is not null)
        {
            writer.Write("(");
            WriteTypeReference(writer, expression.Type);
            writer.Write(")");
        }
    }

    protected virtual void WriteNameofExpression(IndentedTextWriter writer, NameofExpression expression)
    {
        writer.Write("nameof(");
        if (expression.Expression is TypeReferenceExpression { Type: { IsArray: false, IsPointer: false } type } && PredefinedTypes.ContainsKey(type.ClrFullTypeNameWithoutArray))
        {
            // "nameof(string)" is not valid
            WriteExpressionInAlternateForm(writer, expression.Expression);
        }
        else
        {
            WriteExpression(writer, expression.Expression);
        }

        writer.Write(")");
    }

    protected virtual void WriteNewObjectExpression(IndentedTextWriter writer, NewObjectExpression expression)
    {
        writer.Write("new ");
        WriteTypeReference(writer, expression.Type);
        writer.Write("(");
        Write(writer, expression.Arguments, ", ");
        writer.Write(")");
    }

    protected virtual void WriteNewArrayExpression(IndentedTextWriter writer, NewArrayExpression expression)
    {
        // The type is the type of the elements. When it is an array, its ranks go after the size: new int[3][]
        var ranks = new List<int>();
        writer.Write("new ");
        WriteTypeReference(writer, expression.Type?.RemoveArrays(ranks));
        writer.Write("[");
        Write(writer, expression.Arguments, ", ");
        writer.Write("]");
        WriteArrayRanks(writer, ranks);
    }

    protected virtual void WriteSnippetExpression(IndentedTextWriter writer, SnippetExpression expression)
    {
        writer.Write(expression.Expression);
    }

    protected virtual void WriteValueArgumentExpression(IndentedTextWriter writer, ValueArgumentExpression expression)
    {
        writer.Write("value");
    }

    protected virtual void WriteCastExpression(IndentedTextWriter writer, CastExpression expression)
    {
        writer.Write("(");
        writer.Write("(");
        WriteTypeReference(writer, expression.Type);
        writer.Write(")");
        WriteOperand(writer, expression.Expression);
        writer.Write(")");
    }

    protected virtual void WriteConvertExpression(IndentedTextWriter writer, ConvertExpression expression)
    {
        writer.Write("(");
        WriteExpression(writer, expression.Expression);
        writer.Write(" as ");
        WriteTypeReference(writer, expression.Type);
        writer.Write(")");
    }

    protected virtual void WriteTypeOfExpression(IndentedTextWriter writer, TypeOfExpression expression)
    {
        writer.Write("typeof(");
        WriteTypeReference(writer, expression.Type);
        writer.Write(")");
    }

    protected virtual void WriteVariableReferenceExpression(IndentedTextWriter writer, VariableReferenceExpression expression)
    {
        WriteReferenceName(writer, expression, expression.Name);
    }

    protected virtual void WriteAwaitExpression(IndentedTextWriter writer, AwaitExpression expression)
    {
        writer.Write("await ");
        if (writer.AlternateFormExpression == expression)
        {
            // "for (await a;" is read as the declaration of a variable
            writer.Write("(");
            WriteExpression(writer, expression.Expression);
            writer.Write(")");
        }
        else if (expression.Expression is NewArrayExpression)
        {
            // "await new T[a] * b" is read as a pointer type
            WriteOperand(writer, expression.Expression);
        }
        else
        {
            WriteExpression(writer, expression.Expression);
        }
    }
}
