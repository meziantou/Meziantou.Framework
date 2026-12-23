using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Meziantou.Framework.Roslyn.Fuzz;

/// <summary>
/// Generates declarations, valid or not, and compares the results of the symbol helpers with the ones of simpler and slower computations.
/// </summary>
public static class SymbolFuzzTargets
{
    private static readonly CSharpCompilation EmptyCompilation = CSharpCompilation.Create(
        "Generated",
        syntaxTrees: null,
        [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
        new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));

    /// <summary>The structs can contain each other, and themselves. Each byte of the input is a choice of the generator.</summary>
    [FuzzTarget("roslyn-blittable-types", MaxLength = 64)]
    [FuzzSeedSource(nameof(GetSeeds))]
    internal static void BlittableTypes(ReadOnlySpan<byte> data)
    {
        const int StructCount = 6;

        var reader = new ChoiceReader(data.ToArray());
        var source = new StringBuilder("public struct Generic<T> { public T Value; }\npublic enum Enumeration { }\n");
        var isBlittable = new bool[StructCount];
        var containedStructs = new List<int>[StructCount];
        for (var i = 0; i < StructCount; i++)
        {
            isBlittable[i] = true;
            containedStructs[i] = [];
            source.Append(CultureInfo.InvariantCulture, $"public unsafe struct S{i} {{\n");
            for (var field = reader.Next(5); field > 0; field--)
            {
                var other = reader.Next(StructCount);
                switch (reader.Next(12))
                {
                    case 0:
                        source.Append(CultureInfo.InvariantCulture, $"public int F{field};\n");
                        break;
                    case 1 or 2 or 3:
                        source.Append(CultureInfo.InvariantCulture, $"public S{other} F{field};\n");
                        containedStructs[i].Add(other);
                        break;
                    case 4 or 5:
                        source.Append(CultureInfo.InvariantCulture, $"public Generic<S{other}> F{field};\n");
                        containedStructs[i].Add(other);
                        break;
                    case 6:
                        source.Append(CultureInfo.InvariantCulture, $"public S{other}* F{field};\n");
                        break;
                    case 7:
                        source.Append(CultureInfo.InvariantCulture, $"public fixed int F{field}[4];\n");
                        break;
                    case 8:
                        source.Append(CultureInfo.InvariantCulture, $"public delegate*<S{other}, void> F{field};\n");
                        break;
                    case 9:
                        source.Append(CultureInfo.InvariantCulture, $"public static string F{field}; public Enumeration G{field};\n");
                        break;
                    case 10:
                        source.Append(CultureInfo.InvariantCulture, $"public fixed bool F{field}[4];\n");
                        isBlittable[i] = false;
                        break;
                    default:
                        source.Append(CultureInfo.InvariantCulture, $"public {(reader.Next(2) is 0 ? "string" : "bool")} F{field};\n");
                        isBlittable[i] = false;
                        break;
                }
            }

            source.Append("}\n");
        }

        var compilation = EmptyCompilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(source.ToString()));
        for (var i = 0; i < StructCount; i++)
        {
            var type = compilation.GetTypeByMetadataName(string.Create(CultureInfo.InvariantCulture, $"S{i}"));
            FuzzAssert.True(type.IsBlittableType() == IsExpectedBlittable(i, isBlittable, containedStructs, []), $"IsBlittableType(S{i}) is {type.IsBlittableType()}\n{source}");
        }
    }

    /// <summary>A struct that contains itself is not blittable, as it is not valid.</summary>
    private static bool IsExpectedBlittable(int index, bool[] isBlittable, List<int>[] containedStructs, HashSet<int> parents)
    {
        if (!isBlittable[index] || !parents.Add(index))
            return false;

        var result = containedStructs[index].TrueForAll(contained => IsExpectedBlittable(contained, isBlittable, containedStructs, parents));
        parents.Remove(index);
        return result;
    }

    /// <summary>
    /// The types implement some interfaces, sometimes partially or with members of another signature. Each byte of the input is a choice of the generator.
    /// </summary>
    [FuzzTarget("roslyn-interface-implementations", MaxLength = 128)]
    [FuzzSeedSource(nameof(GetSeeds))]
    internal static void InterfaceImplementations(ReadOnlySpan<byte> data)
    {
        const int InterfaceCount = 3;
        const int ClassCount = 3;

        var reader = new ChoiceReader(data.ToArray());
        var source = new StringBuilder();
        for (var i = 0; i < InterfaceCount; i++)
        {
            source.Append(CultureInfo.InvariantCulture, $"public interface I{i}<T>{(i > 0 && reader.Next(2) is 1 ? " : I0<T>" : "")} {{\n");
            for (var count = reader.Next(5); count > 0; count--)
            {
                source.Append(GetMember(ref reader, "", body: false)).Append('\n');
            }

            source.Append("}\n");
        }

        for (var i = 0; i < ClassCount; i++)
        {
            string[] bases = [.. i > 0 && reader.Next(2) is 1 ? [string.Create(CultureInfo.InvariantCulture, $"C{i - 1}")] : Array.Empty<string>(), GetInterface(ref reader, InterfaceCount), GetInterface(ref reader, InterfaceCount)];
            source.Append(CultureInfo.InvariantCulture, $"public class C{i} : {string.Join(", ", bases.Distinct())} {{\n");
            for (var count = reader.Next(6); count > 0; count--)
            {
                var accessibility = reader.Next(4) is 3 ? "internal " : "public ";
                source.Append(GetMember(ref reader, accessibility, body: true)).Append('\n');
            }

            source.Append("}\n");
        }

        var compilation = EmptyCompilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(source.ToString()));
        for (var i = 0; i < ClassCount; i++)
        {
            var type = compilation.GetTypeByMetadataName(string.Create(CultureInfo.InvariantCulture, $"C{i}"))!;
            foreach (var member in type.GetMembers())
            {
                var implementedMember = member switch
                {
                    IMethodSymbol method => method.GetImplementedInterfaceMember(),
                    IPropertySymbol property => property.GetImplementedInterfaceMember(),
                    IEventSymbol @event => @event.GetImplementedInterfaceMember(),
                    _ => (ISymbol?)null,
                };

                var expectedMembers = type.AllInterfaces
                    .SelectMany(interfaceType => interfaceType.GetMembers())
                    .Where(interfaceMember => SymbolEqualityComparer.Default.Equals(member, type.FindImplementationForInterfaceMember(interfaceMember)))
                    .ToArray();
                FuzzAssert.True(implementedMember is null ? expectedMembers.Length is 0 : expectedMembers.Contains(implementedMember, SymbolEqualityComparer.Default), $"{member} implements {implementedMember?.ToString() ?? "nothing"}, but the expected members are: {string.Join(", ", expectedMembers.Select(expected => expected.ToString()))}\n{source}");
            }
        }
    }

    private static string GetInterface(ref ChoiceReader reader, int interfaceCount)
        => string.Create(CultureInfo.InvariantCulture, $"I{reader.Next(interfaceCount)}<{(reader.Next(2) is 0 ? "int" : "string")}>");

    private static string GetMember(ref ChoiceReader reader, string modifiers, bool body)
    {
        var name = reader.Next(2) is 0 ? "A" : "B";
        var type = reader.Next(3) switch
        {
            0 => "int",
            1 => "string",
            _ => body ? "int" : "T",
        };

        return modifiers + reader.Next(8) switch
        {
            0 => $"{type} {name}(){(body ? " => throw null;" : ";")}",
            1 => $"void {name}({type} value){(body ? " { }" : ";")}",
            2 => $"void {name}<TArgument>(TArgument value){(body ? " { }" : ";")}",
            3 => $"{type} {name} {{ get{(body ? " => throw null" : "")}; }}",
            4 => $"{type} {name} {{ set{(body ? " { }" : ";")} }}",
            5 => $"{type} {name} {{ get; set; }}",
            6 => $"event System.Action<{type}> {name}{(body ? " { add { } remove { } }" : ";")}",
            _ => $"[System.Runtime.CompilerServices.IndexerName(\"{name}\")] {type} this[int index] {{ get{(body ? " => throw null" : "")}; }}",
        };
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds()
    {
        for (var i = 0; i < 50; i++)
        {
            // Arbitrary bytes that do not change between the runs
            yield return (string.Create(CultureInfo.InvariantCulture, $"hash-{i}"), [.. SHA256.HashData([(byte)i, 0]), .. SHA256.HashData([(byte)i, 1])]);
        }
    }

    /// <summary>The input ends with an infinite number of 0.</summary>
    private struct ChoiceReader(byte[] data)
    {
        private int _position;

        public int Next(int count)
        {
            var value = _position < data.Length ? data[_position] : 0;
            _position++;
            return value % count;
        }
    }
}
