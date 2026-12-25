using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace Meziantou.Framework.Pdf.Rendering.Functions;

/// <summary>
/// A program of a PostScript calculator function (ISO 32000-2, 7.10.5): numbers, the arithmetic, relational, boolean,
/// bitwise and stack operators, and <c>if</c> and <c>ifelse</c> with procedures. It has no loop: its work is bounded by
/// its length.
/// </summary>
internal sealed class PostScriptProgram
{
    private const int MaxStack = 100;
    private const int MaxNesting = 64;
    private const int MaxInstructions = 1 << 16;

    private readonly Instruction[] _instructions;

    private PostScriptProgram(Instruction[] instructions) => _instructions = instructions;

    public static PostScriptProgram Parse(ReadOnlySpan<byte> data)
    {
        var tokens = Tokenize(Encoding.Latin1.GetString(data));
        var position = 0;
        while (position < tokens.Count && tokens[position] != "{")
        {
            position++;
        }

        if (position == tokens.Count)
            throw new InvalidPdfContentException("A PostScript calculator function has no procedure");

        position++;
        var instructions = new List<Instruction>();
        ParseProcedure(tokens, ref position, instructions, depth: 0);
        return new PostScriptProgram([.. instructions]);
    }

    /// <summary>Runs the program.</summary>
    /// <param name="inputs">The values on the stack when the program starts.</param>
    /// <param name="outputs">The values left on top of the stack.</param>
    /// <returns>The number of instructions the program ran.</returns>
    public int Execute(ReadOnlySpan<double> inputs, Span<double> outputs)
    {
        Span<double> stack = stackalloc double[MaxStack];
        var count = 0;
        foreach (var input in inputs)
        {
            Push(stack, ref count, input);
        }

        var executed = Run(0, _instructions.Length, stack, ref count);

        // The outputs are the values left on the stack, the last one on top
        var outputCount = outputs.Length;
        for (var i = 0; i < outputCount; i++)
        {
            var index = count - outputCount + i;
            outputs[i] = index >= 0 ? stack[index] : 0;
        }

        return executed;
    }

    private int Run(int start, int end, Span<double> stack, ref int count)
    {
        var i = start;
        var executed = 0;
        while (i < end)
        {
            executed++;
            ref readonly var instruction = ref _instructions[i];
            switch (instruction.Kind)
            {
                case Kind.Number:
                    Push(stack, ref count, instruction.Value);
                    i++;
                    break;
                case Kind.If:
                    {
                        var condition = Pop(stack, ref count) != 0;
                        if (condition)
                        {
                            executed += Run(i + 1, i + 1 + instruction.Length, stack, ref count);
                        }

                        i += 1 + instruction.Length;
                        break;
                    }

                case Kind.IfElse:
                    {
                        var condition = Pop(stack, ref count) != 0;
                        var elseLength = (int)instruction.Value;
                        if (condition)
                        {
                            executed += Run(i + 1, i + 1 + instruction.Length, stack, ref count);
                        }
                        else
                        {
                            executed += Run(i + 1 + instruction.Length, i + 1 + instruction.Length + elseLength, stack, ref count);
                        }

                        i += 1 + instruction.Length + elseLength;
                        break;
                    }

                default:
                    Apply(instruction, stack, ref count);
                    i++;
                    break;
            }
        }

        return executed;
    }

    private static void Apply(in Instruction instruction, Span<double> stack, ref int count)
    {
        double a;
        double b;
        switch (instruction.Operator)
        {
            case Operator.Absolute:
                Push(stack, ref count, Math.Abs(Pop(stack, ref count)));
                break;
            case Operator.Add:
                b = Pop(stack, ref count);
                Push(stack, ref count, Pop(stack, ref count) + b);
                break;
            case Operator.Subtract:
                b = Pop(stack, ref count);
                Push(stack, ref count, Pop(stack, ref count) - b);
                break;
            case Operator.Multiply:
                b = Pop(stack, ref count);
                Push(stack, ref count, Pop(stack, ref count) * b);
                break;
            case Operator.Divide:
                b = Pop(stack, ref count);
                a = Pop(stack, ref count);
                Push(stack, ref count, b == 0 ? 0 : a / b);
                break;
            case Operator.IntegerDivide:
                b = Math.Truncate(Pop(stack, ref count));
                a = Math.Truncate(Pop(stack, ref count));
                Push(stack, ref count, b == 0 ? 0 : Math.Truncate(a / b));
                break;
            case Operator.Modulo:
                b = Math.Truncate(Pop(stack, ref count));
                a = Math.Truncate(Pop(stack, ref count));
                Push(stack, ref count, b == 0 ? 0 : a % b);
                break;
            case Operator.Negate:
                Push(stack, ref count, -Pop(stack, ref count));
                break;
            case Operator.ArcTangent:
                {
                    b = Pop(stack, ref count);
                    a = Pop(stack, ref count);

                    // The angle of the vector (b, a) in degrees, from 0 to 360
                    var angle = Math.Atan2(a, b) * 180 / Math.PI;
                    Push(stack, ref count, angle < 0 ? angle + 360 : angle);
                    break;
                }

            case Operator.Ceiling:
                Push(stack, ref count, Math.Ceiling(Pop(stack, ref count)));
                break;
            case Operator.Floor:
                Push(stack, ref count, Math.Floor(Pop(stack, ref count)));
                break;
            case Operator.Round:
                Push(stack, ref count, Math.Floor(Pop(stack, ref count) + 0.5));
                break;
            case Operator.Truncate:
                Push(stack, ref count, Math.Truncate(Pop(stack, ref count)));
                break;
            case Operator.ConvertToReal:
                break;
            case Operator.Cosine:
                Push(stack, ref count, Math.Cos(Pop(stack, ref count) * Math.PI / 180));
                break;
            case Operator.Sine:
                Push(stack, ref count, Math.Sin(Pop(stack, ref count) * Math.PI / 180));
                break;
            case Operator.SquareRoot:
                Push(stack, ref count, Math.Sqrt(Math.Max(0, Pop(stack, ref count))));
                break;
            case Operator.Power:
                b = Pop(stack, ref count);
                Push(stack, ref count, Math.Pow(Pop(stack, ref count), b));
                break;
            case Operator.NaturalLogarithm:
                Push(stack, ref count, Math.Log(Pop(stack, ref count)));
                break;
            case Operator.Logarithm:
                Push(stack, ref count, Math.Log10(Pop(stack, ref count)));
                break;
            case Operator.Equal:
                Push(stack, ref count, Pop(stack, ref count) == Pop(stack, ref count) ? 1 : 0);
                break;
            case Operator.NotEqual:
                Push(stack, ref count, Pop(stack, ref count) != Pop(stack, ref count) ? 1 : 0);
                break;
            case Operator.GreaterThan:
                b = Pop(stack, ref count);
                Push(stack, ref count, Pop(stack, ref count) > b ? 1 : 0);
                break;
            case Operator.GreaterThanOrEqual:
                b = Pop(stack, ref count);
                Push(stack, ref count, Pop(stack, ref count) >= b ? 1 : 0);
                break;
            case Operator.LessThan:
                b = Pop(stack, ref count);
                Push(stack, ref count, Pop(stack, ref count) < b ? 1 : 0);
                break;
            case Operator.LessThanOrEqual:
                b = Pop(stack, ref count);
                Push(stack, ref count, Pop(stack, ref count) <= b ? 1 : 0);
                break;
            case Operator.True:
                Push(stack, ref count, 1);
                break;
            case Operator.False:
                Push(stack, ref count, 0);
                break;
            case Operator.And:
                b = Pop(stack, ref count);
                Push(stack, ref count, (long)Pop(stack, ref count) & (long)b);
                break;
            case Operator.Or:
                b = Pop(stack, ref count);
                Push(stack, ref count, (long)Pop(stack, ref count) | (long)b);
                break;
            case Operator.Xor:
                b = Pop(stack, ref count);
                Push(stack, ref count, (long)Pop(stack, ref count) ^ (long)b);
                break;
            case Operator.Not:
                {
                    // A boolean is 0 or 1; another integer is complemented bitwise
                    var value = (long)Pop(stack, ref count);
                    Push(stack, ref count, value is 0 or 1 ? 1 - value : ~value);
                    break;
                }

            case Operator.BitShift:
                {
                    var shift = (int)Math.Clamp(Pop(stack, ref count), -63, 63);
                    var value = (long)Pop(stack, ref count);
                    Push(stack, ref count, shift >= 0 ? value << shift : value >> -shift);
                    break;
                }

            case Operator.Pop:
                Pop(stack, ref count);
                break;
            case Operator.Duplicate:
                a = Pop(stack, ref count);
                Push(stack, ref count, a);
                Push(stack, ref count, a);
                break;
            case Operator.Exchange:
                b = Pop(stack, ref count);
                a = Pop(stack, ref count);
                Push(stack, ref count, b);
                Push(stack, ref count, a);
                break;
            case Operator.Copy:
                {
                    var n = (int)Pop(stack, ref count);
                    if (n < 0 || n > count || count + n > MaxStack)
                        throw new InvalidPdfContentException("A PostScript calculator function copies too many values");

                    stack.Slice(count - n, n).CopyTo(stack[count..]);
                    count += n;
                    break;
                }

            case Operator.Index:
                {
                    var n = (int)Pop(stack, ref count);
                    if (n < 0 || n >= count)
                        throw new InvalidPdfContentException("A PostScript calculator function indexes outside its stack");

                    Push(stack, ref count, stack[count - 1 - n]);
                    break;
                }

            case Operator.Roll:
                {
                    var j = (int)Pop(stack, ref count);
                    var n = (int)Pop(stack, ref count);
                    if (n < 0 || n > count)
                        throw new InvalidPdfContentException("A PostScript calculator function rolls outside its stack");

                    if (n > 0)
                    {
                        Roll(stack.Slice(count - n, n), j);
                    }

                    break;
                }

            default:
                throw new InvalidPdfContentException($"Unknown operator '{instruction.Name}' in a PostScript calculator function");
        }
    }

    /// <summary>Rolls values by j positions: they move toward the top of the stack. It has its own method as the memory it takes on the stack would slow down the other operators.</summary>
    private static void Roll(Span<double> values, int j)
    {
        var n = values.Length;
        j = ((j % n) + n) % n;
        Span<double> copy = stackalloc double[n];
        values.CopyTo(copy);
        for (var i = 0; i < n; i++)
        {
            values[(i + j) % n] = copy[i];
        }
    }

    private static void Push(Span<double> stack, ref int count, double value)
    {
        if (count >= MaxStack)
            throw new InvalidPdfContentException("The stack of a PostScript calculator function overflows");

        stack[count++] = value;
    }

    private static double Pop(Span<double> stack, ref int count)
    {
        if (count == 0)
            throw new InvalidPdfContentException("The stack of a PostScript calculator function underflows");

        return stack[--count];
    }

    /// <summary>Parses the instructions of a procedure up to its closing brace; the procedures of <c>if</c> and <c>ifelse</c> follow their instruction.</summary>
    private static void ParseProcedure(List<string> tokens, ref int position, List<Instruction> instructions, int depth)
    {
        if (depth > MaxNesting)
            throw new InvalidPdfContentException("The procedures of a PostScript calculator function are nested too deeply");

        // The procedures read but not used yet, which if and ifelse take
        var pending = new List<List<Instruction>>();
        while (position < tokens.Count)
        {
            var token = tokens[position++];
            if (instructions.Count > MaxInstructions)
                throw new PdfResourceLimitException("A PostScript calculator function is too long");

            switch (token)
            {
                case "}":
                    return;
                case "{":
                    {
                        var procedure = new List<Instruction>();
                        ParseProcedure(tokens, ref position, procedure, depth + 1);
                        pending.Add(procedure);
                        continue;
                    }

                case "if" when pending.Count >= 1:
                    {
                        var procedure = pending[^1];
                        pending.Clear();
                        instructions.Add(new Instruction(Kind.If, 0, Operator.Unknown, null, procedure.Count));
                        instructions.AddRange(procedure);
                        continue;
                    }

                case "ifelse" when pending.Count >= 2:
                    {
                        var then = pending[^2];
                        var otherwise = pending[^1];
                        pending.Clear();
                        instructions.Add(new Instruction(Kind.IfElse, otherwise.Count, Operator.Unknown, null, then.Count));
                        instructions.AddRange(then);
                        instructions.AddRange(otherwise);
                        continue;
                    }
            }

            if (double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
            {
                instructions.Add(new Instruction(Kind.Number, number, Operator.Unknown, null, 0));
            }
            else
            {
                // An operator that does not exist is an error only when the function runs it
                instructions.Add(new Instruction(Kind.Operator, 0, ReadOperator(token), token, 0));
            }
        }
    }

    private static Operator ReadOperator(string name) => name switch
    {
        "abs" => Operator.Absolute,
        "add" => Operator.Add,
        "sub" => Operator.Subtract,
        "mul" => Operator.Multiply,
        "div" => Operator.Divide,
        "idiv" => Operator.IntegerDivide,
        "mod" => Operator.Modulo,
        "neg" => Operator.Negate,
        "atan" => Operator.ArcTangent,
        "ceiling" => Operator.Ceiling,
        "floor" => Operator.Floor,
        "round" => Operator.Round,
        "truncate" => Operator.Truncate,
        "cvi" => Operator.Truncate,
        "cvr" => Operator.ConvertToReal,
        "cos" => Operator.Cosine,
        "sin" => Operator.Sine,
        "sqrt" => Operator.SquareRoot,
        "exp" => Operator.Power,
        "ln" => Operator.NaturalLogarithm,
        "log" => Operator.Logarithm,
        "eq" => Operator.Equal,
        "ne" => Operator.NotEqual,
        "gt" => Operator.GreaterThan,
        "ge" => Operator.GreaterThanOrEqual,
        "lt" => Operator.LessThan,
        "le" => Operator.LessThanOrEqual,
        "true" => Operator.True,
        "false" => Operator.False,
        "and" => Operator.And,
        "or" => Operator.Or,
        "xor" => Operator.Xor,
        "not" => Operator.Not,
        "bitshift" => Operator.BitShift,
        "pop" => Operator.Pop,
        "dup" => Operator.Duplicate,
        "exch" => Operator.Exchange,
        "copy" => Operator.Copy,
        "index" => Operator.Index,
        "roll" => Operator.Roll,
        _ => Operator.Unknown,
    };

    private static List<string> Tokenize(string text)
    {
        var tokens = new List<string>();
        var builder = new StringBuilder();
        var isComment = false;
        foreach (var c in text)
        {
            if (isComment)
            {
                isComment = c is not ('\r' or '\n');
            }
            else if (c == '%')
            {
                // A comment goes to the end of its line, and separates the tokens as a white space does (7.2.4)
                Flush();
                isComment = true;
            }
            else if (c is '{' or '}')
            {
                Flush();
                tokens.Add(c.ToString());
            }
            else if (char.IsWhiteSpace(c) || c == '\0')
            {
                Flush();
            }
            else
            {
                builder.Append(c);
            }
        }

        Flush();
        return tokens;

        void Flush()
        {
            if (builder.Length > 0)
            {
                tokens.Add(builder.ToString());
                builder.Clear();
            }
        }
    }

    private enum Kind
    {
        Number,
        Operator,
        If,
        IfElse,
    }

    private enum Operator
    {
        Unknown,
        Absolute,
        Add,
        Subtract,
        Multiply,
        Divide,
        IntegerDivide,
        Modulo,
        Negate,
        ArcTangent,
        Ceiling,
        Floor,
        Round,
        Truncate,
        ConvertToReal,
        Cosine,
        Sine,
        SquareRoot,
        Power,
        NaturalLogarithm,
        Logarithm,
        Equal,
        NotEqual,
        GreaterThan,
        GreaterThanOrEqual,
        LessThan,
        LessThanOrEqual,
        True,
        False,
        And,
        Or,
        Xor,
        Not,
        BitShift,
        Pop,
        Duplicate,
        Exchange,
        Copy,
        Index,
        Roll,
    }

    /// <summary>An instruction: a number, an operator (<see cref="Name"/> is its name in the file, for the errors), or a conditional followed by its procedures (<see cref="Length"/> instructions, then for <c>ifelse</c> <see cref="Value"/> more).</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Instruction(Kind Kind, double Value, Operator Operator, string? Name, int Length);
}
