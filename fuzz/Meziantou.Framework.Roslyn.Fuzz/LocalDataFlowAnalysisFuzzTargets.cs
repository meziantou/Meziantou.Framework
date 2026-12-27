using System.Globalization;
using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Meziantou.Framework.Roslyn.Fuzz;

/// <summary>
/// Generates a method, runs it, and compares the values of its variables with the constants of
/// <see cref="LocalDataFlowAnalysis.TryGetConstantValue(IOperation, out object?, CancellationToken)"/> and with the types of
/// <see cref="LocalDataFlowAnalysis.GetActualType(IOperation, CancellationToken)"/>.
/// </summary>
public static class LocalDataFlowAnalysisFuzzTargets
{
    private const string ReadMethodName = "Read";

    private static readonly CSharpCompilation EmptyCompilation = CSharpCompilation.Create(
        "Generated",
        syntaxTrees: null,
        [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
        new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

    /// <summary>Each byte of the input is a choice of the generator.</summary>
    [FuzzTarget("roslyn-local-data-flow", MaxLength = 256)]
    [FuzzSeedSource(nameof(GetSeeds))]
    internal static void LocalValues(ReadOnlySpan<byte> data)
    {
        var source = new Generator(data.ToArray()).Generate();
        var syntaxTree = CSharpSyntaxTree.ParseText(source);
        var compilation = EmptyCompilation.AddSyntaxTrees(syntaxTree);

        using var stream = new MemoryStream();
        var emitResult = compilation.Emit(stream);
        FuzzAssert.True(emitResult.Success, $"The generated code is valid: {string.Join(", ", emitResult.Diagnostics.Where(diagnostic => diagnostic.Severity is DiagnosticSeverity.Error))}\n{source}");
        var valuesByRead = Execute(stream);

        var semanticModel = compilation.GetSemanticModel(syntaxTree);
        foreach (var invocation in syntaxTree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (invocation.Expression is not IdentifierNameSyntax { Identifier.ValueText: ReadMethodName })
                continue;

            var id = (int)((LiteralExpressionSyntax)invocation.ArgumentList.Arguments[0].Expression).Token.Value!;
            var variable = invocation.ArgumentList.Arguments[1].Expression;
            var operation = semanticModel.GetOperation(variable)!;
            var hasConstantValue = operation.TryGetConstantValue(out var constantValue, CancellationToken.None);
            var actualType = operation.GetActualType(CancellationToken.None);
            foreach (var value in valuesByRead[id])
            {
                if (hasConstantValue)
                {
                    FuzzAssert.True(Equals(constantValue, value), $"The value of {variable} in {ReadMethodName}({id}) is {value} ({value.GetType()}), but the constant is {constantValue} ({constantValue?.GetType()})\n{source}");
                }

                FuzzAssert.True(IsInstanceOf(value, actualType), $"The value of {variable} in {ReadMethodName}({id}) is {value} ({value.GetType()}), but the type is {actualType}\n{source}");
            }
        }
    }

    private static bool IsInstanceOf(object value, ITypeSymbol? type) => type?.SpecialType switch
    {
        SpecialType.System_Object => true,
        SpecialType.System_Int32 => value is int,
        SpecialType.System_Int64 => value is long,
        SpecialType.System_Single => value is float,
        SpecialType.System_Double => value is double,
        SpecialType.System_Decimal => value is decimal,
        SpecialType.System_String => value is string,
        _ => false,
    };

    private static ILookup<int, object> Execute(MemoryStream assembly)
    {
        var context = new AssemblyLoadContext(name: null, isCollectible: true);
        try
        {
            assembly.Position = 0;
            var type = context.LoadFromStream(assembly).GetType("Generated")!;
            try
            {
                type.GetMethod("Run")!.Invoke(obj: null, parameters: null);
            }
            catch (TargetInvocationException ex) when (ex.InnerException is OperationCanceledException)
            {
                // The loops stop after some iterations. The values seen until then are valid.
            }

            var ids = (List<int>)type.GetField("Ids")!.GetValue(obj: null)!;
            var values = (List<object>)type.GetField("Values")!.GetValue(obj: null)!;
            return ids.Zip(values).ToLookup(item => item.First, item => item.Second);
        }
        finally
        {
            context.Unload();
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds()
    {
        for (var i = 0; i < 100; i++)
        {
            // Arbitrary bytes that do not change between the runs
            var data = Enumerable.Range(0, 1 + (i / 25)).SelectMany(block => SHA256.HashData([(byte)i, (byte)block])).ToArray();
            yield return (string.Create(CultureInfo.InvariantCulture, $"hash-{i}"), data);
        }
    }

    /// <summary>Generates valid code. The input ends with an infinite number of 0, for which every choice ends the generation.</summary>
    private sealed class Generator(byte[] data)
    {
        private const int MaxDepth = 4;

        private readonly StringBuilder _source = new();
        private readonly List<string> _integers = ["a", "b"];
        private readonly List<string> _objects = ["o", "s"];

        // Each one can be converted implicitly to some of the next ones
        private readonly List<string> _numbers = ["l", "m", "f", "d"];
        private int _position;
        private int _readCount;
        private int _localCount;
        private bool _isInFunction;

        public string Generate()
        {
            _source.Append("""
                using System;
                using System.Collections.Generic;

                public static class Generated
                {
                    public static readonly List<int> Ids = new List<int>();
                    public static readonly List<object> Values = new List<object>();
                    private static int iterations;

                    private static T Read<T>(int id, T value)
                    {
                        Ids.Add(id);
                        Values.Add(value);
                        return value;
                    }

                    // The compiler and the analysis do not know the result
                    private static bool Is(bool value) => value;

                    private static bool Next()
                    {
                        if (iterations++ > 30)
                            throw new OperationCanceledException();

                        return true;
                    }

                    private static int Out(out int value) => value = 70;
                    private static int Ref(ref int value) => value += 80;
                    private static ref int RefReturn(ref int value) => ref value;
                    private static int Sum(int left, int right) => left + right;

                    public static void Run()
                    {
                        int a = 1, b = 2;
                        long l = 3;
                        decimal m = 4;
                        float f = 5;
                        double d = 6;
                        object o = 4;
                        object s = "text";

                """);

            while (_position < data.Length)
            {
                AppendStatement(depth: 0);
            }

            foreach (var variable in _integers.Concat(_objects).Concat(_numbers))
            {
                _source.Append(GetRead(variable)).Append(";\n");
            }

            return _source.Append("    }\n}\n").ToString();
        }

        private int Next(int count)
        {
            var value = _position < data.Length ? data[_position] : 0;
            _position++;
            return value % count;
        }

        private string Pick(List<string> items) => items[Next(items.Count)];

        private string GetRead(string variable) => string.Create(CultureInfo.InvariantCulture, $"{ReadMethodName}({_readCount++}, {variable})");

        private void AppendBlock(int depth)
        {
            // The locals of the block are not visible after it
            var integers = _integers.ToArray();
            _source.Append("{\n");
            for (var count = 1 + Next(3); count > 0; count--)
            {
                AppendStatement(depth + 1);
            }

            _source.Append("}\n");
            RestoreIntegers(integers);
        }

        private void AppendStatement(int depth)
        {
            switch (Next(depth < MaxDepth ? 24 : 9))
            {
                case 0:
                    _source.Append(GetRead(Pick(_integers))).Append(";\n");
                    break;
                case 1:
                    _source.Append(GetRead(Next(2) is 0 ? Pick(_objects) : Pick(_numbers))).Append(";\n");
                    break;
                case 2:
                    _source.Append($"{Pick(_integers)} = {GetInteger(depth: 0)};\n");
                    break;
                case 3:
                    _source.Append($"{Pick(_integers)} = {Pick(_integers)} = {GetInteger(depth: 0)};\n");
                    break;
                case 4:
                    _source.Append($"{Pick(_objects)} = {GetObject()};\n");
                    break;
                case 5:
                    _source.Append($"{GetNumberAssignment()};\n");
                    break;
                case 6:
                    _source.Append($"{Pick(_integers)} {(Next(2) is 0 ? "+=" : "-=")} {GetInteger(depth: 0)};\n");
                    break;
                case 7:
                    _source.Append($"({Pick(_integers)}, {Pick(_integers)}) = ({GetInteger(depth: 0)}, {GetInteger(depth: 0)});\n");
                    break;
                case 8:
                    _source.Append($"Sum({GetInteger(depth: 0)}, {GetInteger(depth: 0)});\n");
                    break;
                case 9 or 10:
                    var name = NewLocal();
                    _source.Append($"int {name} = {GetInteger(depth: 0)}");
                    _integers.Add(name);
                    if (Next(2) is 1)
                    {
                        name = NewLocal();
                        _source.Append($", {name} = {GetInteger(depth: 0)}");
                        _integers.Add(name);
                    }

                    _source.Append(";\n");
                    break;
                case 11 or 12:
                    _source.Append($"if ({GetBoolean(depth: 0)}) ");
                    AppendBlock(depth);
                    if (Next(2) is 1)
                    {
                        _source.Append("else ");
                        AppendBlock(depth);
                    }

                    break;
                case 13 or 14:
                    _source.Append($"while (Next() && {GetBoolean(depth: 0)}) ");
                    AppendBlock(depth);
                    break;
                case 15:
                    _source.Append("do ");
                    AppendBlock(depth);
                    _source.Append($"while (Next() && {GetBoolean(depth: 0)});\n");
                    break;
                case 16:
                    AppendFor(depth);
                    break;
                case 17:
                    _source.Append($"foreach (var {NewLocal()} in new int[] {{ {GetInteger(depth: 0)}, {GetInteger(depth: 0)} }}) ");
                    AppendBlock(depth);
                    break;
                case 18:
                    _source.Append($"switch ({GetInteger(depth: 0)}) {{ case 1 when {GetBoolean(depth: 0)}: ");
                    AppendBlock(depth);
                    _source.Append("break; default: ");
                    AppendBlock(depth);
                    _source.Append("break; }\n");
                    break;
                case 19:
                    _source.Append("try ");
                    AppendBlock(depth);
                    _source.Append("finally ");
                    AppendBlock(depth);
                    break;
                case 20:
                    AppendBlock(depth);
                    break;
                case 21 when !_isInFunction:
                    AppendFunction(depth);
                    break;
                case 22:
                    AppendReference();
                    break;
                default:
                    _source.Append($"{Pick(_integers)}++;\n");
                    break;
            }
        }

        private void AppendFor(int depth)
        {
            var variable = NewLocal();
            _source.Append($"for (int {variable} = {GetInteger(depth: 0)}; Next() && ");
            _integers.Add(variable);
            _source.Append($"{GetBoolean(depth: 0)}; ");
            _source.Append(Next(3) switch
            {
                0 => "",
                1 => variable + "++",
                _ => $"{Pick(_integers)} = {GetInteger(depth: 0)}",
            });
            _source.Append(") ");
            AppendBlock(depth);
            _integers.Remove(variable);
        }

        private void AppendFunction(int depth)
        {
            // A ref local cannot be used in a function
            var integers = _integers.ToArray();
            _integers.RemoveAll(name => name[0] is 'r');
            _isInFunction = true;
            var function = NewLocal();
            _source.Append($"Action {function} = () => ");
            AppendBlock(depth);
            _source.Append($";\n{function}();\n");
            _isInFunction = false;
            RestoreIntegers(integers);
        }

        private void RestoreIntegers(string[] integers)
        {
            _integers.Clear();
            _integers.AddRange(integers);
        }

        private void AppendReference()
        {
            var name = string.Create(CultureInfo.InvariantCulture, $"r{_localCount++}");
            var variable = Pick(_integers);
            _source.Append(Next(2) is 0 ? $"ref int {name} = ref {variable};\n" : $"ref int {name} = ref RefReturn(ref {variable});\n");
            _integers.Add(name);
        }

        private string NewLocal() => string.Create(CultureInfo.InvariantCulture, $"v{_localCount++}");

        private string GetObject() => Next(5) switch
        {
            0 => "\"value\"",
            1 => GetInteger(depth: 0),
            2 => Pick(_numbers),
            3 => "(long)" + GetInteger(depth: 1),
            _ => Pick(_objects),
        };

        private string GetNumberAssignment() => Next(8) switch
        {
            0 => $"l = {GetInteger(depth: 0)}",
            1 => "l = 9007199254740993",
            2 => $"m = {GetInteger(depth: 0)}",
            3 => "m = l",
            4 => $"f = {GetInteger(depth: 0)}",
            5 => "f = l",
            6 => $"d = {GetInteger(depth: 0)}",
            _ => Next(2) is 0 ? "d = l" : "d = f",
        };

        private string GetInteger(int depth)
        {
            return Next(depth < 3 ? 14 : 2) switch
            {
                // A float cannot represent the last value
                0 => Next(11) switch
                {
                    10 => "16777217",
                    var value => (10 + value).ToString(CultureInfo.InvariantCulture),
                },
                1 => Pick(_integers),
                2 or 3 => GetRead(Pick(_integers)),
                4 or 5 => $"({Pick(_integers)} = {GetInteger(depth + 1)})",
                6 => Pick(_integers) + "++",
                7 => "--" + Pick(_integers),
                8 => $"Out(out {Pick(_integers)})",
                9 => $"Ref(ref {Pick(_integers)})",
                10 => $"(Is({GetBoolean(depth + 1)}) ? {GetInteger(depth + 1)} : {GetInteger(depth + 1)})",
                11 => $"(Is({GetBoolean(depth + 1)}) switch {{ true => {GetInteger(depth + 1)}, _ => {GetInteger(depth + 1)} }})",
                12 => $"Sum({GetInteger(depth + 1)}, {GetInteger(depth + 1)})",
                _ => $"({GetInteger(depth + 1)} + {GetInteger(depth + 1)})",
            };
        }

        private string GetBoolean(int depth)
        {
            return Next(depth < 3 ? 6 : 2) switch
            {
                0 => "Is(false)",
                1 => "Is(true)",
                2 => $"({GetInteger(depth + 1)} < 25)",
                3 => $"({GetBoolean(depth + 1)} && {GetBoolean(depth + 1)})",
                4 => $"({GetBoolean(depth + 1)} || {GetBoolean(depth + 1)})",
                _ => $"({GetRead(Pick(_objects))} is string)",
            };
        }
    }
}
