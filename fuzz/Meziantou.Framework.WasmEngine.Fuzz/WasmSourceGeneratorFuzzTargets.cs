using System.Reflection;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WasmEngine.SourceGeneration;
using Microsoft.CodeAnalysis.CSharp;

namespace Meziantou.Framework.WasmEngine.Fuzz;

/// <summary>
/// The targets of the readers of the source generator (Meziantou.Framework.WasmEngine.SourceGenerator), which read the
/// exports of a module of the binary or of the text format to generate its class:
/// <list type="bullet">
/// <item>A reader only throws a <see cref="WasmDescriptionException"/>, at a position of the input.</item>
/// <item>A module that the engine compiles is read, and the reader returns the exports and the types of the engine.</item>
/// <item>A module of the text format gives the bytes of <see cref="WasmRuntime.WatToWasm(string)"/>.</item>
/// <item>The names of the members and of the parameters of the generated class are C# identifiers, and are unique.</item>
/// </list>
/// </summary>
public static class WasmSourceGeneratorFuzzTargets
{
    private const string ResourcePrefix = "TestModules.";

    private static readonly WasmRuntime Runtime = new(new WasmRuntimeOptions { MaxMemorySize = 16 * 1024 * 1024 });

    [FuzzTarget("wasm-generator-binary")]
    [FuzzSeedSource(nameof(WasmEngineFuzzTargets.GetSeeds), MemberType = typeof(WasmEngineFuzzTargets))]
    [FuzzSeedSource(nameof(GetBinarySeeds))]
    [FuzzDictionary(nameof(WasmEngineFuzzTargets.BinaryTokens), MemberType = typeof(WasmEngineFuzzTargets))]
    public static void BinaryTarget(ReadOnlySpan<byte> data)
    {
        var bytes = data.ToArray();
        WasmModuleDescription? description = null;
        try
        {
            description = WasmBinaryDescriptionReader.Read(bytes);
        }
        catch (WasmDescriptionException ex)
        {
            FuzzAssert.True(ex.Position >= 0 && ex.Position <= bytes.Length, $"The position {ex.Position} of the error is not in the module");
        }

        if (description is not null)
        {
            CheckNames(description);
        }

        WasmModule module;
        try
        {
            module = Runtime.Compile(bytes);
        }
        catch (WasmCompileException)
        {
            return;
        }

        FuzzAssert.True(description is not null, "The engine compiles the module, but the generator cannot read it");
        CheckExports(description, module);
    }

    [FuzzTarget("wasm-generator-text")]
    [FuzzSeedSource(nameof(WasmEngineFuzzTargets.GetTextSeeds), MemberType = typeof(WasmEngineFuzzTargets))]
    [FuzzSeedSource(nameof(GetTextSeeds))]
    [FuzzDictionary(nameof(WasmEngineFuzzTargets.TextTokens), MemberType = typeof(WasmEngineFuzzTargets))]
    public static void TextTarget(string text)
    {
        WasmModuleDescription? description = null;
        byte[]? bytes = null;
        try
        {
            description = WasmTextDescriptionReader.Read(text, out bytes, CancellationToken.None);
        }
        catch (WasmDescriptionException ex)
        {
            // The error of a quoted module (module quote "...") is a position in its text, whose escapes are decoded
            FuzzAssert.True(ex.Position >= 0 && (ex.Position <= text.Length || text.Contains("quote", StringComparison.Ordinal)), $"The position {ex.Position} of the error is not in the text");
        }

        if (description is not null)
        {
            CheckNames(description);
        }

        WasmModule module;
        try
        {
            var expectedBytes = WasmRuntime.WatToWasm(text);
            if (description is not null)
            {
                FuzzAssert.True(expectedBytes.AsSpan().SequenceEqual(bytes), "The generator does not embed the bytes of the engine");
            }

            module = Runtime.Compile(expectedBytes);
        }
        catch (Exception ex) when (ex is FormatException or WasmCompileException)
        {
            return;
        }

        FuzzAssert.True(description is not null, "The engine compiles the module, but the generator cannot read it");
        CheckExports(description, module);
    }

    public static IEnumerable<(string Name, byte[] Data)> GetBinarySeeds()
    {
        foreach (var (name, content) in GetTestModules())
        {
            yield return (name, name.EndsWith(".wat", StringComparison.Ordinal) ? WasmRuntime.WatToWasm(System.Text.Encoding.UTF8.GetString(content)) : content);
        }
    }

    public static IEnumerable<(string Name, byte[] Data)> GetTextSeeds()
    {
        // A type added by a type use that follows, the names of the parameters, the segments, the custom sections and the numbers
        yield return FuzzSeed.FromText("implicit-types", """(module (func (export "f") (type 1) (local $x i32) (local.get $x)) (func (i32.const 1) (block (param i32) (result i32)) drop) (func (export "g") (type 0)))""");
        yield return FuzzSeed.FromText("parameter-names", """(module (type $t (func (param $a i32) (param $b i32))) (func (export "f") (param $class2 i32) (param $class i32) (param $Class i32)) (func (export "g") (type $t)) (func (export "h") (type $t) (param i32 i32)))""");
        yield return FuzzSeed.FromText("segments", """(module (func $f) (table $t 1 funcref) (memory (data "a")) (table funcref (elem $f (item (ref.func $f)))) (elem (table $t) (offset (i32.const 0)) func $f) (elem declare func $f) (elem 0 (i32.const 0) $f) (data (memory 0) (i32.const 0) "\u{1F600}") (data "p"))""");
        yield return FuzzSeed.FromText("custom-sections", """(module (@custom "a" (before first) "1") (@custom "b" (after code) "2") (@custom "c" "3") (@other (x)) (func))""");
        yield return FuzzSeed.FromText("numbers", """(module (func (drop (f32.const 0x1.8p-149)) (drop (f64.const 1_0.5e-3)) (drop (f32.const nan:0x1)) (drop (f64.const -inf)) (drop (i64.const -0x8000_0000_0000_0000)) (drop (v128.const f32x4 1 inf -0 nan))))""");
        foreach (var (name, content) in GetTestModules())
        {
            if (name.EndsWith(".wat", StringComparison.Ordinal))
            {
                yield return FuzzSeed.FromText(name, System.Text.Encoding.UTF8.GetString(content));
            }
        }
    }

    // The modules of the tests of the generated classes (tests/Meziantou.Framework.WasmEngine.Tests/TestModules)
    private static IEnumerable<(string Name, byte[] Content)> GetTestModules()
    {
        var assembly = typeof(WasmSourceGeneratorFuzzTargets).Assembly;
        foreach (var resourceName in assembly.GetManifestResourceNames().Where(name => name.StartsWith(ResourcePrefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var stream = assembly.GetManifestResourceStream(resourceName)!;
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            yield return ("generator-" + resourceName[ResourcePrefix.Length..], memory.ToArray());
        }
    }

    private static void CheckExports(WasmModuleDescription description, WasmModule module)
    {
        FuzzAssert.Equal(module.Exports.Count, description.Exports.Count, "The number of exports");
        var exports = description.Exports.ToDictionary(export => export.Name, StringComparer.Ordinal);
        foreach (var expected in module.Exports)
        {
            FuzzAssert.True(exports.TryGetValue(expected.Name, out var actual), $"The generator does not read the export {FuzzAssert.Format(expected.Name)}");
            FuzzAssert.Equal(expected.Type.Kind, (WasmExternKind)actual.Kind, $"The kind of the export {FuzzAssert.Format(expected.Name)}");
            if (expected.Type is WasmFunctionType functionType)
            {
                var signature = actual.Function;
                FuzzAssert.True(signature is not null, $"The export {FuzzAssert.Format(expected.Name)} has no type");
                FuzzAssert.Equal(signature.Parameters.Count, signature.ParameterNames.Count, "The number of parameter names");
                CheckTypes(functionType.Parameters, signature.Parameters, expected.Name);
                CheckTypes(functionType.Results, signature.Results, expected.Name);
            }
        }
    }

    private static void CheckTypes(WasmValueType[] expected, IReadOnlyList<WasmTypeInfo> actual, string name)
    {
        FuzzAssert.Equal(expected.Length, actual.Count, $"The number of types of the export {FuzzAssert.Format(name)}");
        for (var i = 0; i < expected.Length; i++)
        {
            var type = new WasmValueType((WasmValueKind)actual[i].Kind, (WasmHeapKind)actual[i].Heap, actual[i].Nullable);
            FuzzAssert.Equal(expected[i], type, $"The type {i} of the export {FuzzAssert.Format(name)}");
        }
    }

    private static void CheckNames(WasmModuleDescription description)
    {
        var names = new UniqueNames();
        var uniqueNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var export in description.Exports)
        {
            var name = names.Add(CSharpNaming.ToPascalCase(export.Name, "Export"));
            FuzzAssert.True(CSharpNaming.IsValidIdentifier(name), $"The member name {FuzzAssert.Format(name)} of the export {FuzzAssert.Format(export.Name)} is not an identifier");
            FuzzAssert.True(uniqueNames.Add(name), $"The member name {FuzzAssert.Format(name)} is used twice");
            if (export.Function is { } function)
            {
                var parameterNames = new UniqueNames();
                var uniqueParameterNames = new HashSet<string>(StringComparer.Ordinal);
                foreach (var parameterName in function.ParameterNames)
                {
                    var identifier = parameterNames.Add(CSharpNaming.ToCamelCase(parameterName ?? "", "arg0"));
                    var parameter = CSharpNaming.Escape(identifier);
                    FuzzAssert.True(SyntaxFacts.IsValidIdentifier(identifier) && (parameter[0] == '@' || SyntaxFacts.GetKeywordKind(parameter) == SyntaxKind.None), $"The parameter name {FuzzAssert.Format(parameter)} of {FuzzAssert.Format(parameterName ?? "")} is not an identifier");

                    // @class and class are the same identifier
                    FuzzAssert.True(uniqueParameterNames.Add(parameter.TrimStart('@')), $"The parameter name {FuzzAssert.Format(parameter)} is used twice");
                }
            }
        }
    }
}
