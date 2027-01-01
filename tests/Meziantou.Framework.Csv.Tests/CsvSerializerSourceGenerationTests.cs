using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Meziantou.Framework.Csv.Serialization;
using Meziantou.Framework.Csv.Serialization.Metadata;
using Meziantou.Framework.Csv.SourceGeneration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Meziantou.Framework.Csv.Tests;

#pragma warning disable MA0048 // File name must match type name: the contexts are declared with the tests

public class CsvSerializerSourceGenerationTests
{
    [Fact]
    public void UseContext()
    {
        #region CsvSerializerContext_Use
        Product[] products = [new(1, "Keyboard", 49.90m), new(2, "Mouse", 19.99m)];

        // The metadata comes from the generated code: no reflection, compatible with trimming and Native AOT
        var csv = CsvSerializer.Serialize(products, AppCsvContext.Default.Product);
        Assert.Equal("Id;Name;Price\r\n1;Keyboard;49.90\r\n2;Mouse;19.99\r\n", csv);

        var result = CsvSerializer.Deserialize(csv, AppCsvContext.Default.Product);
        Assert.Equal(products, result);
        #endregion
    }

    [Fact]
    public void ContextOptions()
    {
        var context = new AppCsvContext(new CsvSerializerOptions { Separator = '|' });
        Assert.Same(context, context.Options.TypeInfoResolver);
        Assert.Equal("Id|Name|Price\r\n1|a|2\r\n", CsvSerializer.Serialize([new Product(1, "a", 2)], context.Product));
        Assert.Same(AppCsvContext.Default.Product, AppCsvContext.Default.Product);
    }

    [Fact]
    public void ContextWithReflectionOptions()
    {
        // A context does not fall back to reflection for the types it does not declare
        Assert.Throws<NotSupportedException>(() => CsvSerializer.Deserialize<Order>("Id\n1", AppCsvContext.Default.Options));
    }

    [Fact]
    public void SameResultAsReflection()
    {
        AssertSame([new Person { Name = "Alice, A", Age = 30, BirthDate = new DateOnly(1990, 1, 2) }, new Person { Name = "Bob" }], TestCsvContext.Default.Person);
        AssertSame([new Product(1, "Keyboard", 49.90m)], TestCsvContext.Default.Product);
        AssertSame([new Order { Id = 1, Customer = "Alice", Date = new DateTime(2026, 11, 21), Secret = "x" }], TestCsvContext.Default.Order);
        AssertSame([AllTypes.CreateSample(), new AllTypes { String = "" }], TestCsvContext.Default.AllTypes);
        AssertSame([new StructModel { X = 1, Y = 2 }], TestCsvContext.Default.StructModel);
        AssertSame([new DerivedModel { Base = 1, Derived = 2, Virtual = 3 }], TestCsvContext.Default.DerivedModel);
        AssertSame([new RequiredModel { Value = 1, Attributed = 2, Optional = "x" }], TestCsvContext.Default.RequiredModel);
        AssertSame([new DefaultValuesModel(1, 2, "c")], TestCsvContext.Default.DefaultValuesModel);
        AssertSame([new ParameterOnlyModel(2, 3)], TestCsvContext.Default.ParameterOnlyModel);
        AssertSame([new SelectedConstructorModel("x")], TestCsvContext.Default.SelectedConstructorModel);
        AssertSame([new BooleanModel { Value = true }], TestCsvContext.Default.BooleanModel);

        var headerless = new TestCsvContext(new CsvSerializerOptions { HasHeaderRow = false });
        AssertSame([new Measure { Date = new DateOnly(2026, 11, 21), Value = 1.5 }], headerless.Measure);

        var withConverter = new TestCsvContext(new CsvSerializerOptions { Converters = [new PointConverter()] });
        AssertSame([new Shape { Name = "line", Start = new Point(1, 2) }], withConverter.Shape);

        AssertSame([new FieldsModel { A = 1, B = "b" }], FieldsCsvContext.Default.FieldsModel);
    }

    [Fact]
    public void MembersReader()
    {
        // The generated members reader sets the members when the columns are in their declaration order, and the setters otherwise: the records, the
        // missing values and the errors are the ones of reflection, in UTF-16 and UTF-8
        Assert.NotNull(TestCsvContext.Default.Person.MembersReader);
        Assert.NotNull(TestCsvContext.Default.Person.Utf8MembersReader);
        Assert.NotNull(TestCsvContext.Default.MembersModel.MembersReader);
        Assert.NotNull(TestCsvContext.Default.StructModel.MembersReader);
        Assert.Null(TestCsvContext.Default.ParameterOnlyModel.MembersReader);

        string[] people =
        [
            "Name,Age,BirthDate\nAlice,30,1990-01-02\nBob,,",
            "BirthDate,Age,Name\n1990-01-02,30,Alice",
            "Name\nAlice",
            "Name,Extra,Age\nAlice,x,30",
            "Name,Age,BirthDate\nAlice\nBob,3",
            "Name,Age\nAlice,x",
            "Age,Name\nx,Alice",
            "Name,Age,BirthDate\nAlice,30,1990-13-45",
            "BirthDate,Age\n1990-13-45,x",
        ];
        foreach (var text in people)
        {
            AssertSameDeserialization(text, TestCsvContext.Default.Person);
        }

        AssertSameDeserialization("Value\n1\n-1", TestCsvContext.Default.ValidatingSetterModel);
        AssertSameDeserialization("Init,Required,Private,PrivateSetter,Field,ReadOnly\n1,2,3,4,5,6", TestCsvContext.Default.MembersModel);
        AssertSameDeserialization("X,Y\n1,2", TestCsvContext.Default.StructModel);
        AssertSameDeserialization("Id,Name,Price\n1,\"a,b\",2.5", TestCsvContext.Default.Product);
    }

    // The generated metadata, with its members reader, gives the records or the error of the reflection-based metadata
    private static void AssertSameDeserialization<T>(string text, CsvTypeInfo<T> typeInfo)
    {
        var reflectionOptions = new CsvSerializerOptions(typeInfo.Options) { TypeInfoResolver = null };
        Assert.Equal(Describe(() => CsvSerializer.Deserialize<T>(text, reflectionOptions)), Describe(() => CsvSerializer.Deserialize(text, typeInfo)));
        Assert.Equal(Describe(() => CsvSerializer.Deserialize<T>(Encoding.UTF8.GetBytes(text), reflectionOptions)), Describe(() => CsvSerializer.Deserialize(Encoding.UTF8.GetBytes(text), typeInfo)));

        string Describe(Func<List<T>> deserialize)
        {
            try
            {
                return CsvSerializer.Serialize(deserialize(), reflectionOptions);
            }
            catch (CsvException ex)
            {
                return ex.GetType().Name + ": " + ex.Message + " " + ex.LineNumber + " " + ex.ColumnIndex + " " + ex.InnerException?.GetType().Name;
            }
        }
    }

    [Fact]
    public void DeserializationErrorHandler()
    {
        // The generated metadata goes through the same binder as reflection
        var errors = new List<CsvDeserializationErrorContext>();
        foreach (var action in (CsvDeserializationErrorAction[])[CsvDeserializationErrorAction.Ignore, CsvDeserializationErrorAction.SkipRecord])
        {
            errors.Clear();
            var context = new TestCsvContext(new CsvSerializerOptions { DeserializationErrorHandler = c => { errors.Add(c); return action; } });
            const string Csv = "Id,Name,Price\n1,a,x\n2,b,3";
            var generated = CsvSerializer.Deserialize(Csv, context.Product);
            var reflection = CsvSerializer.Deserialize<Product>(Csv, new CsvSerializerOptions { DeserializationErrorHandler = _ => action });
            Assert.Equal(reflection, generated);
            Assert.Equal(action is CsvDeserializationErrorAction.Ignore ? [new Product(1, "a", 0), new Product(2, "b", 3)] : [new Product(2, "b", 3)], generated);
            Assert.Equal(CsvDeserializationErrorKind.ConversionFailed, Assert.Single(errors).Kind);

            errors.Clear();
            var people = CsvSerializer.Deserialize(Encoding.UTF8.GetBytes("Name,Age\nAlice,x\nBob,3"), context.Person);
            Assert.Equal(action is CsvDeserializationErrorAction.Ignore ? ["Alice", "Bob"] : ["Bob"], people.Select(p => p.Name));
            Assert.Equal("x", Assert.Single(errors).RawValue);
        }
    }

    [Fact]
    public void Members()
    {
        var model = CsvSerializer.Deserialize("Init,Required,Private,PrivateSetter,Field,ReadOnly\n1,2,3,4,5,6", TestCsvContext.Default.MembersModel)[0];
        Assert.Equal(1, model.Init);
        Assert.Equal(2, model.Required);
        Assert.Equal(3, model.GetPrivate());
        Assert.Equal(0, model.PrivateSetter);
        Assert.Equal(5, model.Field);
        Assert.Equal(CsvSerializer.Serialize([model]), CsvSerializer.Serialize([model], TestCsvContext.Default.MembersModel));
    }

    [Fact]
    public void Callbacks()
    {
        var model = CsvSerializer.Deserialize("Value\n1", TestCsvContext.Default.CallbackModel)[0];
        CsvSerializer.Serialize([model], TestCsvContext.Default.CallbackModel);
        Assert.Equal(["OnDeserializing", "OnDeserialized", "OnSerializing", "OnSerialized"], model.Calls);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void Callbacks_Struct(int degreeOfParallelism)
    {
        var options = new CsvSerializerOptions { MaxDegreeOfParallelism = degreeOfParallelism };
        AssertCallbacks<CallbackStruct>(options.GetTypeInfo<CallbackStruct>());
        AssertCallbacks(new CsvIssuesContext(options).CallbackStruct);
        AssertCallbacks<CallbackClass>(options.GetTypeInfo<CallbackClass>());
        AssertCallbacks(new CsvIssuesContext(options).CallbackClass);

        static void AssertCallbacks<T>(CsvTypeInfo<T> typeInfo)
            where T : ICallbackValues, new()
        {
            foreach (var items in (List<T>[])[CsvSerializer.Deserialize("Value\n1", typeInfo), CsvSerializer.Deserialize("Value\n1"u8.ToArray(), typeInfo)])
            {
                var item = Assert.Single(items);
                Assert.Equal(101, item.Value);
                Assert.Equal(7, item.Other);
            }

            Assert.Equal("Value,Other\r\n1001,0\r\n", CsvSerializer.Serialize([new T { Value = 1 }], typeInfo));
            Assert.Equal("Value,Other\r\n1001,0\r\n"u8.ToArray(), CsvSerializer.SerializeToUtf8Bytes([new T { Value = 1 }], typeInfo));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void IncludeFields_RuntimeOptions(bool includeFields)
    {
        var options = new CsvSerializerOptions { IncludeFields = includeFields };
        foreach (var typeInfo in (CsvTypeInfo<OptionalFieldsModel>[])[new CsvIssuesContext(options).OptionalFieldsModel, new CsvIssuesFieldsContext(options).OptionalFieldsModel, options.GetTypeInfo<OptionalFieldsModel>()])
        {
            var csv = CsvSerializer.Serialize([new OptionalFieldsModel { Field = 1, Included = 2, Ignored = 3, Property = 4 }], typeInfo);
            Assert.Equal(includeFields ? "Property,Field,Included\r\n4,1,2\r\n" : "Property,Included\r\n4,2\r\n", csv);

            var item = CsvSerializer.Deserialize("Property,Field,Included,Ignored\n4,1,2,3", typeInfo)[0];
            Assert.Equal((4, includeFields ? 1 : 0, 2, 0), (item.Property, item.Field, item.Included, item.Ignored));
            item = CsvSerializer.Deserialize("Property,Field,Included,Ignored\n4,1,2,3"u8.ToArray(), typeInfo)[0];
            Assert.Equal((4, includeFields ? 1 : 0, 2, 0), (item.Property, item.Field, item.Included, item.Ignored));
        }

        // The fields change the members of the constructor parameters, and hide the members of the base type
        foreach (var context in (CsvSerializerContext[])[new CsvIssuesContext(options), new CsvIssuesFieldsContext(options)])
        {
            AssertSame([new FieldParameterModel(1) { Other = 2 }], (CsvTypeInfo<FieldParameterModel>)context.GetTypeInfo(typeof(FieldParameterModel), context.Options)!);
            AssertSame([new HidingFieldModel { Value = 1 }], (CsvTypeInfo<HidingFieldModel>)context.GetTypeInfo(typeof(HidingFieldModel), context.Options)!);
        }

        Assert.Equal(includeFields, new CsvIssuesContext(options).FieldParameterModel.Properties.Any(p => p.MemberName == "Value"));
        Assert.True(CsvIssuesFieldsContext.Default.Options.IncludeFields);
        Assert.Contains(CsvIssuesFieldsContext.Default.OptionalFieldsModel.Properties, p => p.MemberName == "Field");
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void DuplicateColumnNames(bool camelCase, bool caseInsensitive)
    {
        var options = new CsvSerializerOptions { PropertyNamingPolicy = camelCase ? CsvNamingPolicy.CamelCase : null, PropertyNameCaseInsensitive = caseInsensitive };
        foreach (var typeInfo in (CsvTypeInfo<CollisionModel>[])[new CsvIssuesContext(options).CollisionModel, options.GetTypeInfo<CollisionModel>()])
        {
            var csv = CsvSerializer.Serialize([new CollisionModel { Value = 1, value = 2, First = 3, Second = 4 }], typeInfo);
            Assert.Equal((camelCase ? "value" : "Value") + ",value,A,A\r\n1,2,3,4\r\n", csv);
            AssertValues(CsvSerializer.Deserialize(csv, typeInfo), 1, 2, 3, 4);
            AssertValues(CsvSerializer.Deserialize(Encoding.UTF8.GetBytes(csv), typeInfo), 1, 2, 3, 4);

            // Fewer columns than members, and more
            AssertValues(CsvSerializer.Deserialize("A\n1", typeInfo), 0, 0, 1, 0);
            AssertValues(CsvSerializer.Deserialize("A,A,A\n1,2,3", typeInfo), 0, 0, 1, 2);

            if (!camelCase)
            {
                AssertValues(CsvSerializer.Deserialize("value,Value\n1,2", typeInfo), 2, 1, 0, 0);
                AssertValues(CsvSerializer.Deserialize("VALUE,Value\n1,2", typeInfo), 2, caseInsensitive ? 1 : 0, 0, 0);
            }
        }

        static void AssertValues(List<CollisionModel> items, int value, int lowerCaseValue, int first, int second)
        {
            var item = Assert.Single(items);
            Assert.Equal((value, lowerCaseValue, first, second), (item.Value, item.value, item.First, item.Second));
        }
    }

    [Fact]
    public void DuplicateColumnNames_WrittenOrder()
    {
        // The columns are written in the order of their index, and the members without a getter are not written
        var typeInfo = CsvSerializerOptions.Default.GetTypeInfo<OrderedCollisionModel>();
        var csv = CsvSerializer.Serialize([new OrderedCollisionModel { First = 1, Second = 2 }], typeInfo);
        Assert.Equal("A,A\r\n2,1\r\n", csv);
        var item = Assert.Single(CsvSerializer.Deserialize(csv, typeInfo));
        Assert.Equal((1, 2), (item.First, item.Second));

        // A member that is only written does not take the single column of a member that is read
        var options = new CsvSerializerOptions { PropertyNamingPolicy = CsvNamingPolicy.CamelCase };
        Assert.Equal(5, CsvSerializer.Deserialize<ReadOnlyCollisionModel>("value\n5", options)[0].GetValue());

        // Without members that collide, the first column that matches is read
        Assert.Equal(1, CsvSerializer.Deserialize<ValidatingSetterModel>("value,Value\n1,2", new CsvSerializerOptions { PropertyNameCaseInsensitive = true })[0].Value);
        Assert.Throws<CsvException>(() => CsvSerializer.Deserialize<CollisionModel>("A,A,A\n1,2,3", new CsvSerializerOptions { UnmappedColumnHandling = CsvUnmappedColumnHandling.Throw }));
        Assert.Throws<CsvException>(() => CsvSerializer.Deserialize<CollisionModel>("Value,value,A\n1,2,3", new CsvSerializerOptions { MissingColumnHandling = CsvMissingColumnHandling.Throw }));
    }

    [Fact]
    public void Utf8Converters()
    {
        var reflection = CsvSerializerOptions.Default.GetTypeInfo<TrackedModel>();
        var generated = CsvIssuesContext.Default.TrackedModel;
        Assert.Equal(reflection.Properties.Select(p => p.Converter.GetType()), generated.Properties.Select(p => p.Converter.GetType()));

        foreach (var typeInfo in (CsvTypeInfo<TrackedModel>[])[reflection, generated])
        {
            TrackedValue.Calls.Clear();
            var items = CsvSerializer.Deserialize("Value,Nullable,Empty\n1,2,"u8.ToArray(), typeInfo);
            Assert.Equal((1, 2, false), (items[0].Value.Value, items[0].Nullable!.Value.Value, items[0].Empty.HasValue));
            Assert.Equal(["ParseUtf8", "ParseUtf8"], TrackedValue.Calls);

            TrackedValue.Calls.Clear();
            Assert.Equal("Value,Nullable,Empty\r\n1,2,\r\n"u8.ToArray(), CsvSerializer.SerializeToUtf8Bytes(items, typeInfo));
            Assert.Equal(["FormatUtf8", "FormatUtf8"], TrackedValue.Calls);

            TrackedValue.Calls.Clear();
            items = CsvSerializer.Deserialize(CsvSerializer.Serialize(items, typeInfo), typeInfo);
            Assert.Equal((1, 2, false), (items[0].Value.Value, items[0].Nullable!.Value.Value, items[0].Empty.HasValue));
            Assert.Equal(["FormatUtf16", "FormatUtf16", "ParseUtf16", "ParseUtf16"], TrackedValue.Calls);
        }
    }

    [Fact]
    public void FloatingPointDefaultValues()
    {
        foreach (var typeInfo in (CsvTypeInfo<FloatingPointDefaultsModel>[])[CsvIssuesContext.Default.FloatingPointDefaultsModel, CsvSerializerOptions.Default.GetTypeInfo<FloatingPointDefaultsModel>()])
        {
            // The record has no value for the parameters after the first one
            var item = CsvSerializer.Deserialize("Id\n1", typeInfo)[0];
            Assert.Equal(["NaN", "Infinity", "-Infinity", "-0", "0.1", "NaN", "Infinity", "-Infinity", "-0", "0.1", "NaN"], item.Describe());
        }
    }

    [Fact]
    public void TypedDefaultValues()
    {
        object[] expected = [new DateTime(42), new DateTime(42), new DateTime(42), -1L, long.MinValue, 1UL, 1U, 1, (short)-1, (ushort)1, (byte)1, (sbyte)-1];
        var options = new CsvSerializerOptions { Converters = [new ObjectConverter()] };
        foreach (var typeInfo in (CsvTypeInfo<TypedDefaultsModel>[])[new CsvIssuesContext(options).TypedDefaultsModel, options.GetTypeInfo<TypedDefaultsModel>()])
        {
            // The record has no value for the parameters after the first one
            var item = CsvSerializer.Deserialize("Id\n1", typeInfo)[0];
            // Assert.Equal considers that numbers of different types are equal
            Assert.Equal(expected, item.GetValues());
            Assert.Equal(expected.Select(value => value.GetType()), item.GetValues().Select(value => value?.GetType()));
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void Parallel_FastPaths(int degreeOfParallelism)
    {
        // The batches of the parallel conversion take the same paths as the sequential reading: the members reader, the ASCII records and the simple
        // quoted values give the same records
        string[] values = ["abc", "\"a,b\"", "\"a\"\"b\"", "é", "\"é\"", "\"a\nb\"", "", "\"\"", "a\"b", "\"a\"b", " \"a\" ", new string('x', 70), "\"" + new string('é', 70) + "\""];
        foreach (var trim in (CsvTrimOptions[])[CsvTrimOptions.None, CsvTrimOptions.Outer, CsvTrimOptions.All])
        {
            foreach (var errorHandler in (bool[])[false, true])
            {
                var sequentialOptions = new CsvSerializerOptions { Trim = trim, DeserializationErrorHandler = errorHandler ? _ => CsvDeserializationErrorAction.SkipRecord : null };
                var sequential = new CsvIssuesContext(sequentialOptions).QuotedModel;
                var parallel = new CsvIssuesContext(new CsvSerializerOptions(sequentialOptions) { MaxDegreeOfParallelism = degreeOfParallelism }).QuotedModel;
                foreach (var header in (string[])["A,B,C", "C,A,B", "A,X,B"])
                {
                    var sb = new StringBuilder(header).Append('\n');
                    for (var i = 0; i < 1500; i++)
                    {
                        sb.Append(values[i % values.Length]).Append(',').Append(values[(i / 3) % values.Length]).Append(',').Append(values[(i / 5) % values.Length]).Append('\n');
                    }

                    var text = sb.ToString();
                    var expected = Describe(CsvSerializer.Deserialize(text, sequential));
                    Assert.Equal(expected, Describe(CsvSerializer.Deserialize(text, parallel)));
                    Assert.Equal(expected, Describe(CsvSerializer.Deserialize(Encoding.UTF8.GetBytes(text), parallel)));
                    Assert.Equal(expected, Describe(CsvSerializer.Deserialize(new StringReader(text), parallel)));
                    Assert.Equal(expected, Describe(CsvSerializer.Deserialize(new MemoryStream(Encoding.UTF8.GetBytes(text)), parallel)));
                }
            }
        }

        static List<string> Describe(List<QuotedModel> items) => [.. items.Select(item => item.A + "/" + item.B + "/" + item.C)];
    }

    [Fact]
    public void Utf8()
    {
        using var stream = new MemoryStream();
        CsvSerializer.Serialize(stream, [AllTypes.CreateSample()], TestCsvContext.Default.AllTypes);
        stream.Position = 0;
        Assert.Equal(AllTypes.CreateSample().Describe(), CsvSerializer.Deserialize(stream, TestCsvContext.Default.AllTypes)[0].Describe());
    }

    [Fact]
    public void Generator_NotPartial()
    {
        var result = RunGenerator("""
            using Meziantou.Framework.Csv.Serialization;
            public sealed record Item(int Id);
            [CsvSerializable(typeof(Item))]
            public class Context : CsvSerializerContext
            {
                public Context() : base(null) { }
                public override Meziantou.Framework.Csv.Serialization.Metadata.CsvTypeInfo GetTypeInfo(System.Type type, CsvSerializerOptions options) => null;
            }
            """);

        Assert.Contains(result.GeneratorDiagnostics, d => d.Id == "MFCSV001");
    }

    [Fact]
    public void Generator_NotAContext()
    {
        var result = RunGenerator("""
            using Meziantou.Framework.Csv.Serialization;
            public sealed record Item(int Id);
            [CsvSerializable(typeof(Item))]
            public partial class Context
            {
            }
            """);

        Assert.Contains(result.GeneratorDiagnostics, d => d.Id == "MFCSV002");
    }

    [Fact]
    public void Generator_GenericContext()
    {
        var result = RunGenerator("""
            using Meziantou.Framework.Csv.Serialization;
            public sealed record Item(int Id);
            [CsvSerializable(typeof(Item))]
            public partial class Context<T> : CsvSerializerContext
            {
            }
            """);

        Assert.Contains(result.GeneratorDiagnostics, d => d.Id == "MFCSV003");
    }

    [Theory]
    [InlineData("public abstract class Item { public int Id { get; set; } }")]
    [InlineData("public interface Item { }")]
    [InlineData("public sealed class Item { public Item(int a) { } public Item(string b) { } }")]
    [InlineData("public sealed class Item { [CsvConstructor] public Item(int a) { } [CsvConstructor] public Item(string b) { } }")]
    public void Generator_TypeNotSupported(string declaration)
    {
        var result = RunGenerator($$"""
            using Meziantou.Framework.Csv.Serialization;
            {{declaration}}
            [CsvSerializable(typeof(Item))]
            public partial class Context : CsvSerializerContext
            {
            }
            """);

        Assert.Contains(result.GeneratorDiagnostics, d => d.Id == "MFCSV004");
    }

    [Fact]
    public void Generator_InvalidConverter()
    {
        var result = RunGenerator("""
            using Meziantou.Framework.Csv.Serialization;
            public sealed class Item { [CsvConverter(typeof(string))] public int Id { get; set; } }
            [CsvSerializable(typeof(Item))]
            public partial class Context : CsvSerializerContext
            {
            }
            """);

        Assert.Contains(result.GeneratorDiagnostics, d => d.Id == "MFCSV005");
    }

    [Theory]
    [InlineData("typeof(string)")]
    [InlineData("typeof(CsvConverter<int>)")]
    [InlineData("null")]
    public void Generator_InvalidOptionsConverter(string converter)
    {
        var result = RunGenerator($$"""
            using Meziantou.Framework.Csv.Serialization;
            public sealed class Item { public int Id { get; set; } }
            [CsvSerializable(typeof(Item))]
            [CsvSourceGenerationOptions(Converters = new System.Type[] { {{converter}} })]
            public partial class Context : CsvSerializerContext
            {
            }
            """);

        Assert.Equal("MFCSV005", Assert.Single(result.GeneratorDiagnostics).Id);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Id != "MFCSV005");
    }

    private const string OpaqueConverters = """
        public struct Opaque;
        public sealed class OpaqueConverter : CsvConverter<Opaque>
        {
            public override Opaque Read(System.ReadOnlySpan<char> value, CsvConverterContext context) => default;
            public override bool TryFormat(Opaque value, System.Span<char> destination, out int charsWritten, CsvConverterContext context) { charsWritten = 0; return true; }
        }
        public sealed class Factory : CsvConverterFactory
        {
            public override bool CanConvert(System.Type typeToConvert) => false;
            public override CsvConverter? CreateConverter(System.Type typeToConvert, CsvSerializerOptions options) => null;
        }
        """;

    [Theory]
    [InlineData("public System.Collections.Generic.List<string>? Tags { get; set; }", "", "System.Collections.Generic.List<string>?")]
    [InlineData("public Opaque Tags { get; set; }", "", "Opaque")]
    [InlineData("public Opaque? Tags { get; set; }", "", "Opaque?")]
    [InlineData("public int[] Tags => [];", "", "int[]")]
    [InlineData("public object? Tags { get; set; }", "[CsvSourceGenerationOptions(Converters = new[] { typeof(OpaqueConverter) })]", "object?")]
    [InlineData("[CsvInclude] internal object? Tags { get; set; }", "", "object?")]
    [InlineData("[CsvIgnore] public object? Tags { get; set; }", "", null)]
    [InlineData("[CsvConverter(typeof(OpaqueConverter))] public Opaque Tags { get; set; }", "", null)]
    [InlineData("public Opaque Tags { get; set; }", "[CsvSourceGenerationOptions(Converters = new[] { typeof(OpaqueConverter) })]", null)]
    [InlineData("public Opaque? Tags { get; set; }", "[CsvSourceGenerationOptions(Converters = new[] { typeof(OpaqueConverter) })]", null)]
    [InlineData("public object? Tags { get; set; }", "[CsvSourceGenerationOptions(Converters = new[] { typeof(Factory) })]", null)]
    [InlineData("public object? Tags;", "", null)]
    [InlineData("public object? Tags;", "[CsvSourceGenerationOptions(IncludeFields = true)]", "object?")]
    public void Generator_NoConverter(string member, string options, string? type)
    {
        var result = RunGenerator($$"""
            using Meziantou.Framework.Csv.Serialization;
            public sealed class Item
            {
                public int Id { get; set; }
                {{member}}
            }
            [CsvSerializable(typeof(Item))]
            {{options}}
            public partial class Context : CsvSerializerContext
            {
            }
            {{OpaqueConverters}}
            """);

        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        if (type is null)
        {
            Assert.Empty(result.GeneratorDiagnostics);
            return;
        }

        // The warning is on the member
        var diagnostic = Assert.Single(result.GeneratorDiagnostics);
        Assert.Equal("MFCSV010", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
        Assert.Equal(4, diagnostic.Location.GetLineSpan().StartLinePosition.Line);
        Assert.Contains($"'{type}', the type of 'Item.Tags'", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public void Generator_NoConverter_AgreesWithDefaultConverters()
    {
        // The types whose default converter comes from the library, not from the generated code
        var library = typeof(CsvSerializer).Assembly;
        Type[] types =
        [
            typeof(string), typeof(bool), typeof(char), typeof(byte), typeof(sbyte), typeof(short), typeof(ushort), typeof(int), typeof(uint), typeof(long), typeof(ulong),
            typeof(Int128), typeof(UInt128), typeof(nint), typeof(nuint), typeof(Half), typeof(float), typeof(double), typeof(decimal), typeof(System.Numerics.BigInteger),
            typeof(Guid), typeof(DateTime), typeof(DateTimeOffset), typeof(DateOnly), typeof(TimeOnly), typeof(TimeSpan), typeof(Uri), typeof(Version), typeof(byte[]),
            typeof(object), typeof(int[]), typeof(char[]), typeof(string[]), typeof(List<string>), typeof(System.Text.StringBuilder), typeof(CultureInfo), typeof(ReadOnlyMemory<char>),
        ];
        types = [.. types, .. types.Where(type => type.IsValueType && type != typeof(ReadOnlyMemory<char>)).Select(type => typeof(Nullable<>).MakeGenericType(type))];

        // The list has every converter of the library
        var getDefaultConverter = library.GetType("Meziantou.Framework.Csv.Serialization.Converters.CsvDefaultConverters", throwOnError: true)!;
        var fieldCount = getDefaultConverter.GetFields(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic).Length;
        var supported = types.Where(type => getDefaultConverter.GetMethod("Get")!.MakeGenericMethod(type).Invoke(null, null) is not null).ToArray();
        Assert.Equal(fieldCount, supported.Count(type => Nullable.GetUnderlyingType(type) is null));

        var members = string.Join("\n", types.Select((type, index) => string.Create(CultureInfo.InvariantCulture, $"    public {GetName(type)} M{index} {{ get; set; }}")));
        var result = RunGenerator($$"""
            #nullable disable
            using Meziantou.Framework.Csv.Serialization;
            public sealed class Item
            {
            {{members}}
            }
            [CsvSerializable(typeof(Item))]
            public partial class Context : CsvSerializerContext
            {
            }
            """);

        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var reported = result.GeneratorDiagnostics.Select(d => types[d.Location.GetLineSpan().StartLinePosition.Line - 4]).ToHashSet();
        Assert.Equal(types.Except(supported).ToHashSet(), reported);

        static string GetName(Type type)
        {
            if (Nullable.GetUnderlyingType(type) is { } underlyingType)
                return GetName(underlyingType) + "?";

            return type.IsGenericType ? $"global::{type.Namespace}.{type.Name[..type.Name.IndexOf('`', StringComparison.Ordinal)]}<{string.Join(", ", type.GetGenericArguments().Select(GetName))}>" : "global::" + type.FullName;
        }
    }

    [Fact]
    public void Generator_DocumentationOfGenericTypes()
    {
        var result = RunGenerator("""
            using Meziantou.Framework.Csv.Serialization;
            public sealed class Item<T> { public int Id { get; set; } }
            public sealed class Item { public int Id { get; set; } }
            [CsvSerializable(typeof(Item<int>), TypeInfoPropertyName = "Int32Item")]
            [CsvSerializable(typeof(Item<Item<string>>), TypeInfoPropertyName = "NestedItem")]
            [CsvSerializable(typeof(Item))]
            public partial class Context : CsvSerializerContext
            {
            }
            """);

        Assert.Empty(result.GeneratorDiagnostics);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity >= DiagnosticSeverity.Warning);
        Assert.Contains("<c>Item&lt;Item&lt;string&gt;&gt;</c>", result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("<see cref=\"global::Item\"/>", result.GeneratedSource, StringComparison.Ordinal);
    }

    [Fact]
    public void Generator_AllOptions()
    {
        // Every option that can be an argument of an attribute is a property of the attribute
        var attributeProperties = typeof(CsvSourceGenerationOptionsAttribute).GetProperties().Where(property => property.DeclaringType == typeof(CsvSourceGenerationOptionsAttribute)).ToDictionary(property => property.Name);
        var optionProperties = typeof(CsvSerializerOptions).GetProperties().Where(property => !property.GetMethod!.IsStatic).ToArray();
        string[] notConstant = [nameof(CsvSerializerOptions.BadDataHandler), nameof(CsvSerializerOptions.DeserializationErrorHandler), nameof(CsvSerializerOptions.FormatProvider), nameof(CsvSerializerOptions.TypeInfoResolver)];
        Assert.Equal(optionProperties.Select(property => property.Name).Except(notConstant).Order(StringComparer.Ordinal), attributeProperties.Keys.Order(StringComparer.Ordinal));

        // The default values are the same
        var defaultAttribute = new CsvSourceGenerationOptionsAttribute();
        foreach (var property in optionProperties.Where(property => property.Name is not ("CommentCharacter" or "PropertyNamingPolicy" or "Converters") && !notConstant.Contains(property.Name)))
        {
            Assert.Equal(property.GetValue(CsvSerializerOptions.Default), attributeProperties[property.Name].GetValue(defaultAttribute), property.Name);
        }

        Assert.Equal('\0', defaultAttribute.CommentCharacter);

        // The attribute of the context sets each property to another value than the default one, and the generated code uses them
        var attribute = typeof(AllOptionsContext).GetCustomAttributes(typeof(CsvSourceGenerationOptionsAttribute), inherit: false).Cast<CsvSourceGenerationOptionsAttribute>().Single();
        var options = AllOptionsContext.Default.Options;
        foreach (var (name, attributeProperty) in attributeProperties)
        {
            var attributeValue = attributeProperty.GetValue(attribute);
            Assert.NotEqual(attributeProperty.GetValue(defaultAttribute), attributeValue, name);
            var value = typeof(CsvSerializerOptions).GetProperty(name)!.GetValue(options);
            switch (name)
            {
                case "PropertyNamingPolicy":
                    Assert.Same(CsvNamingPolicy.SnakeCaseLower, value);
                    break;
                case "Converters":
                    Assert.Equal((Type[])attributeValue!, options.Converters.Select(converter => converter.GetType()));
                    break;
                default:
                    Assert.Equal(attributeValue, value, name);
                    break;
            }
        }

        // U+0000 is no character
        Assert.Null(NoQuoteContext.Default.Options.Quote);
        Assert.Null(NoQuoteContext.Default.Options.CommentCharacter);
        Assert.Equal("a\"b\r\n", CsvSerializer.Serialize([new SpacedNameModel { Name = "a\"b" }], NoQuoteContext.Default.SpacedNameModel));
    }

    [Fact]
    public void Generator_InaccessibleMemberOfGenericType()
    {
        var result = RunGenerator("""
            using Meziantou.Framework.Csv.Serialization;
            public sealed class Item<T> { public int Id { get; init; } }
            [CsvSerializable(typeof(Item<int>))]
            public partial class Context : CsvSerializerContext
            {
            }
            """);

        Assert.Contains(result.GeneratorDiagnostics, d => d.Id == "MFCSV006");
    }

    [Fact]
    public void Generator_DuplicateColumnName()
    {
        var result = RunGenerator("""
            using Meziantou.Framework.Csv.Serialization;
            public sealed class Item
            {
                [CsvPropertyName("A")] public int First { get; set; }
                [CsvPropertyName("A")] public int Second { get; set; }
            }
            [CsvSerializable(typeof(Item))]
            public partial class Context : CsvSerializerContext
            {
            }
            """);

        var diagnostic = Assert.Single(result.GeneratorDiagnostics, d => d.Id == "MFCSV007");
        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Generator_DuplicateTypeInfoPropertyName()
    {
        var result = RunGenerator("""
            using Meziantou.Framework.Csv.Serialization;
            namespace A { public sealed class Item { public int Id { get; set; } } }
            namespace B { public sealed class Item { public int Id { get; set; } } }
            [CsvSerializable(typeof(A.Item))]
            [CsvSerializable(typeof(B.Item))]
            public partial class Context : CsvSerializerContext
            {
            }
            """);

        Assert.Contains(result.GeneratorDiagnostics, d => d.Id == "MFCSV008");
    }

    [Theory]
    [InlineData("a b")]
    [InlineData("")]
    [InlineData("1a")]
    [InlineData("@class")]
    [InlineData("a.b")]
    [InlineData("Default")]
    [InlineData("GetTypeInfo")]
    [InlineData("CreateDefaultOptions")]
    [InlineData("Context")]
    public void Generator_InvalidTypeInfoPropertyName(string name)
    {
        var result = RunGenerator($$"""
            using Meziantou.Framework.Csv.Serialization;
            public sealed class Item { public int Id { get; set; } }
            [CsvSerializable(typeof(Item), TypeInfoPropertyName = "{{name}}")]
            public partial class Context : CsvSerializerContext
            {
            }
            """);

        Assert.Equal("MFCSV009", Assert.Single(result.GeneratorDiagnostics).Id);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Id != "MFCSV009");
    }

    [Theory]
    [InlineData("class")]
    [InlineData("int")]
    [InlineData("record")]
    [InlineData("required")]
    [InlineData("field")]
    [InlineData("file")]
    [InlineData("Name")]
    public void Generator_KeywordIdentifiers(string name)
    {
        var result = RunGenerator($$"""
            using Meziantou.Framework.Csv.Serialization;
            namespace @namespace.@{{name}}
            {
                public sealed class @{{name}} { public int @switch { get; set; } public int @partial { get; set; } [CsvInclude] internal int @private { get; private set; } }
                public sealed class Item { public int Id { get; set; } }
                public partial class @event
                {
                    public partial struct @struct
                    {
                        [CsvSerializable(typeof(@{{name}}))]
                        [CsvSerializable(typeof(Item), TypeInfoPropertyName = "while")]
                        public partial class @internal : CsvSerializerContext
                        {
                        }
                    }
                }
                public static class Usage
                {
                    public static object Get() => new @event.@struct.@internal(new CsvSerializerOptions()).@{{name}};
                    public static object GetItem() => @event.@struct.@internal.Default.@while;
                }
                namespace Nested
                {
                    [CsvSerializable(typeof(Item))]
                    public partial class @{{name}} : CsvSerializerContext
                    {
                    }
                }
            }
            """);

        Assert.Empty(result.GeneratorDiagnostics);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity >= DiagnosticSeverity.Warning);
    }

    [Theory]
    [InlineData("double", "double.NaN")]
    [InlineData("double", "double.PositiveInfinity")]
    [InlineData("double", "double.NegativeInfinity")]
    [InlineData("double", "-0.0")]
    [InlineData("double", "double.MinValue")]
    [InlineData("double?", "double.NaN")]
    [InlineData("float", "float.NaN")]
    [InlineData("float", "float.PositiveInfinity")]
    [InlineData("float", "float.NegativeInfinity")]
    [InlineData("float", "float.Epsilon")]
    [InlineData("float?", "float.NegativeInfinity")]
    public void Generator_FloatingPointDefaultValue(string type, string value)
    {
        var result = RunGenerator($$"""
            using Meziantou.Framework.Csv.Serialization;
            public sealed class Item({{type}} value = {{value}}) { public {{type}} Value { get; } = value; }
            [CsvSerializable(typeof(Item))]
            public partial class Context : CsvSerializerContext
            {
            }
            """);

        Assert.Empty(result.GeneratorDiagnostics);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity >= DiagnosticSeverity.Warning);
    }

    [Theory]
    [InlineData("[System.Obsolete(\"x\", error: true)] public int Field;", true)]
    [InlineData("[System.Diagnostics.CodeAnalysis.Experimental(\"X1\")] public int Field;", true)]
    [InlineData("[CsvConverter(typeof(string))] public int Field;", true)]
    [InlineData("public unsafe int*[] Field;", true)]
    [InlineData("public unsafe int* Field;", false)]
    [InlineData("[System.Obsolete] public int Field;", false)]
    [InlineData("public int[][] Field;", false)]
    public void Generator_UnsupportedOptionalField(string field, bool unsupported)
    {
        // The fields are not columns by default: a field that cannot be generated does not break the build
        var result = RunGenerator($$"""
            #nullable disable
            using Meziantou.Framework.Csv.Serialization;
            public sealed class Item { public int Id { get; set; } {{field}} }
            [CsvSerializable(typeof(Item))]
            public partial class Context : CsvSerializerContext
            {
            }
            """);

        Assert.Empty(result.GeneratorDiagnostics);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Id != "CS0227");
        Assert.Equal(unsupported, result.GeneratedSource.Contains("NotSupportedException", StringComparison.Ordinal));
    }

    // On older frameworks, an assembly declares its own copy of the attributes the compiler recognizes by name. The generator
    // matches them by name too, rather than with the type the compilation resolves.
    [Fact]
    public void Generator_ExperimentalAttributeDeclaredByAnotherAssembly()
    {
        var library = CreateLibraryReference("ExperimentalPolyfillLibrary", """
            namespace System.Diagnostics.CodeAnalysis
            {
                [AttributeUsage(AttributeTargets.All, Inherited = false)]
                internal sealed class ExperimentalAttribute(string diagnosticId) : Attribute
                {
                    public string DiagnosticId { get; } = diagnosticId;
                }
            }

            namespace Library
            {
                public sealed class Item
                {
                    public int Id { get; set; }
                    [System.Diagnostics.CodeAnalysis.Experimental("LIBEXP001")]
                    public int Field;
                }
            }
            """);

        var result = RunGenerator("""
            using Meziantou.Framework.Csv.Serialization;
            [CsvSerializable(typeof(Library.Item))]
            public partial class Context : CsvSerializerContext
            {
            }
            """, library);

        Assert.Empty(result.GeneratorDiagnostics);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Contains("NotSupportedException", result.GeneratedSource, StringComparison.Ordinal);
    }

    [Fact]
    public void Generator_SetsRequiredMembersAttributeDeclaredByAnotherAssembly()
    {
        var library = CreateLibraryReference("SetsRequiredMembersPolyfillLibrary", """
            namespace System.Diagnostics.CodeAnalysis
            {
                [AttributeUsage(AttributeTargets.Constructor, AllowMultiple = false, Inherited = false)]
                internal sealed class SetsRequiredMembersAttribute : Attribute
                {
                }
            }

            namespace Library
            {
                public sealed class Item
                {
                    [System.Diagnostics.CodeAnalysis.SetsRequiredMembers]
                    public Item()
                    {
                        Name = "default";
                    }

                    public required string Name { get; set; }
                }
            }
            """);

        var result = RunGenerator("""
            using Meziantou.Framework.Csv.Serialization;
            [CsvSerializable(typeof(Library.Item))]
            public partial class Context : CsvSerializerContext
            {
            }
            """, library);

        Assert.Empty(result.GeneratorDiagnostics);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Contains("new global::Library.Item()", result.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("UnsafeAccessorKind.Constructor", result.GeneratedSource, StringComparison.Ordinal);
    }

    [Fact]
    public void Generator_GeneratedCodeCompiles()
    {
        var result = RunGenerator("""
            #nullable disable
            #pragma warning disable CS0169
            using System;
            using Meziantou.Framework.Csv.Serialization;
            namespace Sample
            {
                public enum Kind { A, B }
                public struct Point : ISpanParsable<Point>, ISpanFormattable
                {
                    public static Point Parse(string s, IFormatProvider provider) => default;
                    public static bool TryParse(string s, IFormatProvider provider, out Point result) { result = default; return true; }
                    public static Point Parse(ReadOnlySpan<char> s, IFormatProvider provider) => default;
                    public static bool TryParse(ReadOnlySpan<char> s, IFormatProvider provider, out Point result) { result = default; return true; }
                    public string ToString(string format, IFormatProvider formatProvider) => "";
                    public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format, IFormatProvider provider) { charsWritten = 0; return true; }
                }
                public sealed class Item
                {
                    private Item() { }
                    [CsvConstructor]
                    private Item(int id, string @class = "x", double ratio = 1.5, Kind kind = Kind.B) { Id = id; Class = @class; }
                    public int Id { get; }
                    public string Class { get; }
                    public required Kind? NullableKind { get; set; }
                    public Point Point { get; init; }
                    [CsvInclude] internal int Internal { get; private set; }
                    [CsvInclude] private string _field;
                    public Kind Kind { get; set; }
                }
                public struct Value { public int X { get; set; } [CsvInclude] private int _y; }
                public sealed record Rec(int Id, string Name);
                public static partial class Outer
                {
                    [CsvSerializable(typeof(Item))]
                    [CsvSerializable(typeof(Value), TypeInfoPropertyName = "ValueInfo")]
                    [CsvSerializable(typeof(Rec))]
                    [CsvSourceGenerationOptions(Separator = ';', PropertyNamingPolicy = CsvKnownNamingPolicy.CamelCase, HasHeaderRow = false, NewLine = "\n", PropertyNameCaseInsensitive = true, IncludeFields = true, MissingColumnHandling = CsvMissingColumnHandling.Throw)]
                    internal partial class Context : CsvSerializerContext
                    {
                    }
                }
            }
            """);

        Assert.Empty(result.GeneratorDiagnostics);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity >= DiagnosticSeverity.Warning);
        Assert.Contains("ValueInfo", result.GeneratedSource, StringComparison.Ordinal);
    }

    [Fact]
    public void NullableConverters()
    {
        NullableValueModel[] items = [new() { Value = new OpaqueValue(1), Color = Color.Green, Number = 3, Plain = 4 }, new()];

        // A converter of the nullable type does not require a converter of the underlying type
        Check(new CsvSerializerOptions { Converters = [new NullableOpaqueValueConverter()] }, "Value,Color,Number,Plain\r\nnullable 1,Green,3,4\r\n,,,0\r\n");

        // A converter of the underlying type also converts the nullable type, whether the type has a built-in converter or not
        Check(new CsvSerializerOptions { Converters = [new OpaqueValueConverter(), new PrefixedColorConverter(), new PrefixedInt32Converter()] }, "Value,Color,Number,Plain\r\nvalue 1,#Green,#3,#4\r\n,,,#0\r\n");
        Check(new CsvSerializerOptions { Converters = [new PrefixedConverterFactory()] }, "Value,Color,Number,Plain\r\nvalue 1,#Green,#3,#4\r\n,,,#0\r\n");

        // The converter of the nullable type takes precedence, whatever the order of the converters
        Check(new CsvSerializerOptions { Converters = [new OpaqueValueConverter(), new NullableOpaqueValueConverter()] }, "Value,Color,Number,Plain\r\nnullable 1,Green,3,4\r\n,,,0\r\n");

        // The converter of the member takes precedence
        NullableMemberModel[] members = [new() { Value = new OpaqueValue(1) }];
        foreach (var typeInfo in GetTypeInfos(new CsvSerializerOptions(), context => context.NullableMemberModel))
        {
            Assert.Equal("Value\r\nnullable 1\r\n", CsvSerializer.Serialize(members, typeInfo));
        }

        // Without a converter, the error names the member
        Assert.Contains("OpaqueValue", Assert.Throws<NotSupportedException>(() => new CsvSerializerOptions().GetTypeInfo<NullableValueModel>()).Message);
        Assert.Equal(
            Assert.Throws<NotSupportedException>(() => new CsvSerializerOptions().GetTypeInfo<NullableValueModel>()).Message,
            Assert.Throws<NotSupportedException>(() => new CsvIssuesContext(new CsvSerializerOptions()).NullableValueModel).Message);

        void Check(CsvSerializerOptions options, string expected)
        {
            foreach (var typeInfo in GetTypeInfos(options, context => context.NullableValueModel))
            {
                Assert.Equal(expected, CsvSerializer.Serialize(items, typeInfo));
                Assert.Equal(Encoding.UTF8.GetBytes(expected), CsvSerializer.SerializeToUtf8Bytes(items, typeInfo));
                foreach (var result in (List<NullableValueModel>[])[CsvSerializer.Deserialize(expected, typeInfo), CsvSerializer.Deserialize(Encoding.UTF8.GetBytes(expected), typeInfo)])
                {
                    Assert.Equal((new OpaqueValue(1), Color.Green, 3, 4), (result[0].Value!.Value, result[0].Color!.Value, result[0].Number!.Value, result[0].Plain));
                    Assert.Equal((null, null, null, 0), (result[1].Value, result[1].Color, result[1].Number, result[1].Plain));
                }
            }
        }
    }

    [Fact]
    public void NullableConverters_MetadataServices()
    {
        var context = new CsvConverterContext(new CsvSerializerOptions { Converters = [new PrefixedInt32Converter()] });
        var converter = CsvMetadataServices.GetDefaultNullableConverter<int>(defaultConverter: null);
        Span<char> destination = stackalloc char[10];
        Assert.True(converter.TryFormat(1, destination, out var written, context));
        Assert.Equal("#1", destination[..written].ToString());
        Span<byte> utf8Destination = stackalloc byte[10];
        Assert.True(converter.TryFormat(1, utf8Destination, out written, context));
        Assert.Equal("#1", Encoding.UTF8.GetString(utf8Destination[..written]));
        Assert.Equal(1, converter.Read("#1", context));
        Assert.Equal(1, converter.Read("#1"u8, context));
        Assert.Equal("#1", Format(CsvMetadataServices.GetConverter(context.Options, converter)));
        Assert.Equal("1", Format(CsvMetadataServices.GetNullableConverter(CsvMetadataServices.GetConverter<int>(new CsvSerializerOptions()))));

        string Format(CsvConverter<int?> resolved)
        {
            Span<char> buffer = stackalloc char[10];
            Assert.True(resolved.TryFormat(1, buffer, out var length, context));
            return buffer[..length].ToString();
        }
    }

    [Fact]
    public void ConstructorParameters_CaseDistinctNames()
    {
        foreach (var typeInfo in GetTypeInfos(new CsvSerializerOptions(), context => context.CaseDistinctParametersModel))
        {
            var item = Assert.Single(CsvSerializer.Deserialize("A,a\n1,2", typeInfo));
            Assert.Equal((1, 2), (item.A, item.a));
            Assert.Equal("A,a\r\n1,2\r\n", CsvSerializer.Serialize([item], typeInfo));
        }

        // The parameter whose name is not the exact name of a member does not take the member of another parameter
        foreach (var typeInfo in GetTypeInfos(new CsvSerializerOptions(), context => context.ExactNameParameterModel))
        {
            var item = Assert.Single(CsvSerializer.Deserialize("value,Value\n1,2", typeInfo));
            Assert.Equal((2, 1), (item.Value, item.GetOther()));
            Assert.Equal("Value\r\n2\r\n", CsvSerializer.Serialize([item], typeInfo));
        }

        foreach (var typeInfo in GetTypeInfos(new CsvSerializerOptions(), context => context.IgnoredCaseParameterModel))
        {
            Assert.Equal(1, Assert.Single(CsvSerializer.Deserialize("Value\n1", typeInfo)).Value);
        }
    }

    [Theory]
    [InlineData("public sealed class Item(int value) { public int Value { get; } = value; public int VALUE { get; } = value; }", "'value' matches the members 'Value' and 'VALUE'")]
    [InlineData("public sealed class Item(int value, int VALUE) { public int Value { get; } = value + VALUE; }", "'value' and 'VALUE' match the member 'Value'")]
    public void Generator_AmbiguousConstructorParameter(string type, string message)
    {
        var result = RunGenerator($$"""
            using Meziantou.Framework.Csv.Serialization;
            {{type}}
            [CsvSerializable(typeof(Item))]
            public partial class Context : CsvSerializerContext
            {
            }
            """);

        var diagnostic = Assert.Single(result.GeneratorDiagnostics);
        Assert.Equal("MFCSV004", diagnostic.Id);
        Assert.Contains(message, diagnostic.GetMessage(CultureInfo.InvariantCulture));
    }

    [Fact]
    public void AmbiguousConstructorParameter()
    {
        Assert.Contains("matches the members 'Value' and 'VALUE'", Assert.Throws<InvalidOperationException>(() => CsvSerializer.Deserialize<AmbiguousMemberModel>("Value\n1")).Message);
        Assert.Contains("match the member 'Value'", Assert.Throws<InvalidOperationException>(() => CsvSerializer.Deserialize<AmbiguousParametersModel>("Value\n1")).Message);
    }

    [Fact]
    public void OverriddenProperties_InheritedAttributes()
    {
        foreach (var typeInfo in GetTypeInfos(new CsvSerializerOptions(), context => context.OverriddenAttributesModel))
        {
            OverriddenAttributesModel[] items = [new() { Value = 7, Amount = 1234.5m, Name = "a", Changed = 1, Included = 2 }];
            const string Expected = "a-name,renamed,Amount,new-name,Included\r\nA,7,\"1,234.50\",1,2\r\n";
            Assert.Equal(Expected, CsvSerializer.Serialize(items, typeInfo));
            Assert.Equal(Encoding.UTF8.GetBytes(Expected), CsvSerializer.SerializeToUtf8Bytes(items, typeInfo));

            var item = Assert.Single(CsvSerializer.Deserialize(Expected, typeInfo));
            Assert.Equal((7, 1234.5m, "a", 1, 2), (item.Value, item.Amount, item.Name, item.Changed, item.Included));
            Assert.Throws<CsvException>(() => CsvSerializer.Deserialize("renamed\n1", typeInfo));
        }

        foreach (var typeInfo in GetTypeInfos(new CsvSerializerOptions { HasHeaderRow = false }, context => context.OverriddenIndexModel))
        {
            Assert.Equal(",,1\r\n", CsvSerializer.Serialize([new OverriddenIndexModel { Value = 1 }], typeInfo));
            Assert.Equal(3, Assert.Single(CsvSerializer.Deserialize("1,2,3", typeInfo)).Value);
        }
    }

    [Fact]
    public void OverriddenProperties_Ignored()
    {
        foreach (var typeInfo in GetTypeInfos(new CsvSerializerOptions(), context => context.IgnoredOverrideModel))
        {
            Assert.Equal("Generic,NotIgnored,Visible\r\n3,,4\r\n", CsvSerializer.Serialize([new IgnoredOverrideModel { Secret = "sensitive", BaseIgnored = "sensitive", Generic = 3, Visible = 4 }], typeInfo));
            var item = Assert.Single(CsvSerializer.Deserialize("Secret,BaseIgnored,GenericSecret,Visible\na,b,c,1", typeInfo));
            Assert.Equal(("", "", "", 1), (item.Secret, item.BaseIgnored, item.GenericSecret, item.Visible));
        }

        // An ignored override does not remove the member of the base type that the overridden property hides
        foreach (var typeInfo in GetTypeInfos(new CsvSerializerOptions(), context => context.IgnoredHidingModel))
        {
            Assert.Equal("Value,Other\r\n1,3\r\n", CsvSerializer.Serialize([IgnoredHidingModel.Create()], typeInfo));
        }
    }

    [Fact]
    public void ColumnIndexCollision()
    {
        // The indexes do not matter when the columns are found by name. They only order the columns that are written.
        foreach (var typeInfo in GetTypeInfos(new CsvSerializerOptions(), context => context.IndexCollisionModel))
        {
            var item = Assert.Single(CsvSerializer.Deserialize("C,B,A\n3,2,1", typeInfo));
            Assert.Equal((1, 2, 3), (item.A, item.B, item.C));
            Assert.Equal("C,A,B\r\n3,1,2\r\n", CsvSerializer.Serialize([item], typeInfo));
        }

        var headerless = new CsvSerializerOptions { HasHeaderRow = false };
        Assert.Contains("same column index 1", Assert.Throws<InvalidOperationException>(() => headerless.GetTypeInfo<IndexCollisionModel>()).Message);
        Assert.Contains("same column index 1", Assert.Throws<InvalidOperationException>(() => new CsvIssuesContext(headerless).IndexCollisionModel).Message);

        foreach (var options in (CsvSerializerOptions[])[new(), headerless])
        {
            Assert.Throws<InvalidOperationException>(() => options.GetTypeInfo<NegativeIndexModel>());
        }
    }

    [Theory]
    [InlineData("Default")]
    [InlineData("CreateDefaultOptions")]
    [InlineData("GetTypeInfo")]
    [InlineData("Context")]
    [InlineData("Existing")]
    [InlineData("Nested")]
    public void Generator_TypeNameIsMemberName(string name)
    {
        var result = RunGenerator(GetSource("""[CsvSerializable(typeof(Sample.""" + name + "))]"));
        Assert.Equal("MFCSV009", Assert.Single(result.GeneratorDiagnostics).Id);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Id != "MFCSV009");

        // The diagnostic asks for another name
        result = RunGenerator(GetSource("""[CsvSerializable(typeof(Sample.""" + name + """), TypeInfoPropertyName = "Other")]"""));
        Assert.Empty(result.GeneratorDiagnostics);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity >= DiagnosticSeverity.Warning);

        string GetSource(string attribute) => $$"""
            using Meziantou.Framework.Csv.Serialization;
            namespace Sample { public sealed class {{name}} { public int Value { get; set; } } }
            {{attribute}}
            public partial class Context : CsvSerializerContext
            {
                public int Existing { get; set; }
                public sealed class Nested { }
            }
            """;
    }

    [Theory]
    [InlineData("Options")]
    [InlineData("GetOrCreateTypeInfo")]
    [InlineData("ToString")]
    [InlineData("Equals")]
    [InlineData("MemberwiseClone")]
    [InlineData("InBase")]
    [InlineData("PrivateInBase")]
    [InlineData("Create_0_Create_0_Item")]
    [InlineData("Create_0_Item")]
    [InlineData("Create_1_Item_Read")]
    [InlineData("__set_Init_0")]
    public void Generator_TypeNameIsInheritedOrGeneratedName(string name)
    {
        // The property hides the member of the base type, and the generated methods have other names
        var result = RunGenerator($$"""
            using Meziantou.Framework.Csv.Serialization;
            public sealed class {{name}} { public int Value { get; init; } }
            public sealed class Item { public int Init { get; init; } public int Id { get; set; } }
            public abstract class BaseContext(CsvSerializerOptions? options) : CsvSerializerContext(options)
            {
                public int InBase { get; set; }
                private int PrivateInBase { get; set; }
            }
            [CsvSerializable(typeof(Item))]
            [CsvSerializable(typeof({{name}}))]
            public partial class Context : BaseContext
            {
            }
            public static class Usage
            {
                public static Meziantou.Framework.Csv.Serialization.Metadata.CsvTypeInfo<{{name}}> Get() => Context.Default.{{name}};
            }
            """);

        Assert.Empty(result.GeneratorDiagnostics);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity >= DiagnosticSeverity.Warning);
    }

    private static CsvTypeInfo<T>[] GetTypeInfos<T>(CsvSerializerOptions options, Func<CsvIssuesContext, CsvTypeInfo<T>> getGenerated)
        => [new CsvSerializerOptions(options).GetTypeInfo<T>(), getGenerated(new CsvIssuesContext(options))];

    private static void AssertSame<T>(T[] values, CsvTypeInfo<T> typeInfo)
    {
        // The generated metadata produces the same data as the reflection-based metadata
        var reflectionOptions = new CsvSerializerOptions(typeInfo.Options) { TypeInfoResolver = null };
        var expected = CsvSerializer.Serialize(values, reflectionOptions);
        var actual = CsvSerializer.Serialize(values, typeInfo);
        Assert.Equal(expected, actual);
        Assert.Equal(CsvSerializer.SerializeToUtf8Bytes(values, reflectionOptions), CsvSerializer.SerializeToUtf8Bytes(values, typeInfo));

        var expectedValues = CsvSerializer.Deserialize<T>(expected, reflectionOptions);
        var actualValues = CsvSerializer.Deserialize(actual, typeInfo);
        Assert.Equal(CsvSerializer.Serialize(expectedValues, reflectionOptions), CsvSerializer.Serialize(actualValues, typeInfo));
    }

    // Roslyn reuses the metadata and the assembly symbols only when the compilations share the same reference instances
    private static readonly Lazy<MetadataReference[]> GeneratorReferences = new(() =>
    {
        var platformAssemblies = ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        return platformAssemblies
            .Append(typeof(CsvSerializer).Assembly.Location)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(path => MetadataReference.CreateFromFile(path))
            .ToArray();
    });

    // A library the generator tests reference, to test the types declared in another assembly
    private static PortableExecutableReference CreateLibraryReference(string assemblyName, [StringSyntax("c#-test")] string source)
    {
        var library = CSharpCompilation.Create(
            assemblyName,
            [CSharpSyntaxTree.ParseText(source, CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview))],
            GeneratorReferences.Value,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        using var image = new MemoryStream();
        var emitResult = library.Emit(image);
        Assert.True(emitResult.Success, string.Join(Environment.NewLine, emitResult.Diagnostics));
        return MetadataReference.CreateFromImage(image.ToArray());
    }

    private static (Diagnostic[] GeneratorDiagnostics, Diagnostic[] Diagnostics, string GeneratedSource) RunGenerator([StringSyntax("c#-test")] string source, params MetadataReference[] additionalReferences)
    {
        // The references of the documentation comments of the generated code are checked
        var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview).WithDocumentationMode(DocumentationMode.Diagnose);
        var compilation = CSharpCompilation.Create(
            "GeneratorTests",
            [CSharpSyntaxTree.ParseText(source, parseOptions)],
            [.. GeneratorReferences.Value, .. additionalReferences],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable, specificDiagnosticOptions: [new("CS1591", ReportDiagnostic.Suppress)]));

        GeneratorDriver driver = CSharpGeneratorDriver.Create([new CsvSerializerContextGenerator().AsSourceGenerator()], parseOptions: parseOptions);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var outputCompilation, out var generatorDiagnostics);
        var generatedSource = string.Join(Environment.NewLine, driver.GetRunResult().Results.SelectMany(result => result.GeneratedSources).Select(generated => generated.SourceText.ToString()));
        return ([.. generatorDiagnostics], [.. outputCompilation.GetDiagnostics()], generatedSource);
    }
}

[CsvSerializable(typeof(Product))]
[CsvSourceGenerationOptions(
    Separator = ';',
    Quote = '\'',
    HasHeaderRow = false,
    NewLine = "\n",
    Trim = CsvTrimOptions.Outer,
    CommentCharacter = '#',
    ValidateColumnCount = true,
    QuoteMode = CsvQuoteMode.Always,
    EscapeFormulas = true,
    Strict = true,
    PropertyNamingPolicy = CsvKnownNamingPolicy.SnakeCaseLower,
    PropertyNameCaseInsensitive = true,
    IncludeFields = true,
    Converters = [typeof(PointConverter), typeof(UpperCaseConverter)],
    MissingColumnHandling = CsvMissingColumnHandling.Throw,
    UnmappedColumnHandling = CsvUnmappedColumnHandling.Throw,
    BufferSize = 100,
    MaxRowLength = 200,
    MaxColumnCount = 300,
    PoolStrings = true,
    MaxPooledStringLength = 40,
    MaxDegreeOfParallelism = -1)]
internal sealed partial class AllOptionsContext : CsvSerializerContext
{
}

[CsvSerializable(typeof(SpacedNameModel))]
[CsvSourceGenerationOptions(Quote = '\0', CommentCharacter = '\0', HasHeaderRow = false)]
internal sealed partial class NoQuoteContext : CsvSerializerContext
{
}

#region CsvSerializerContext_Declare
[CsvSerializable(typeof(Product))]
[CsvSerializable(typeof(Person))]
[CsvSourceGenerationOptions(Separator = ';')]
public partial class AppCsvContext : CsvSerializerContext
{
}
#endregion

[CsvSerializable(typeof(Person))]
[CsvSerializable(typeof(Product))]
[CsvSerializable(typeof(Order))]
[CsvSerializable(typeof(Measure))]
[CsvSerializable(typeof(Shape))]
[CsvSerializable(typeof(RequiredModel))]
[CsvSerializable(typeof(BooleanModel))]
[CsvSerializable(typeof(AllTypes))]
[CsvSerializable(typeof(MembersModel))]
[CsvSerializable(typeof(StructModel))]
[CsvSerializable(typeof(DerivedModel))]
[CsvSerializable(typeof(CallbackModel))]
[CsvSerializable(typeof(DefaultValuesModel))]
[CsvSerializable(typeof(ParameterOnlyModel))]
[CsvSerializable(typeof(SelectedConstructorModel))]
[CsvSerializable(typeof(ValidatingSetterModel))]
internal sealed partial class TestCsvContext : CsvSerializerContext
{
}

[CsvSerializable(typeof(FieldsModel))]
[CsvSourceGenerationOptions(IncludeFields = true)]
internal sealed partial class FieldsCsvContext : CsvSerializerContext
{
}

[CsvSerializable(typeof(CallbackStruct))]
[CsvSerializable(typeof(CallbackClass))]
[CsvSerializable(typeof(OptionalFieldsModel))]
[CsvSerializable(typeof(FieldParameterModel))]
[CsvSerializable(typeof(HidingFieldModel))]
#pragma warning disable MFCSV007 // The duplicate names are the subject of the tests
[CsvSerializable(typeof(CollisionModel))]
#pragma warning restore MFCSV007
[CsvSerializable(typeof(TrackedModel))]
[CsvSerializable(typeof(FloatingPointDefaultsModel))]
#pragma warning disable MFCSV010 // The test adds the converter of the 'object' parameters to the options
[CsvSerializable(typeof(TypedDefaultsModel))]
#pragma warning restore MFCSV010
[CsvSerializable(typeof(QuotedModel))]
[CsvSerializable(typeof(NullableValueModel))]
[CsvSerializable(typeof(NullableMemberModel))]
[CsvSerializable(typeof(CaseDistinctParametersModel))]
[CsvSerializable(typeof(ExactNameParameterModel))]
[CsvSerializable(typeof(IgnoredCaseParameterModel))]
[CsvSerializable(typeof(OverriddenAttributesModel))]
[CsvSerializable(typeof(OverriddenIndexModel))]
[CsvSerializable(typeof(IgnoredOverrideModel))]
[CsvSerializable(typeof(IgnoredHidingModel))]
[CsvSerializable(typeof(IndexCollisionModel))]
internal sealed partial class CsvIssuesContext : CsvSerializerContext
{
}

[CsvSerializable(typeof(OptionalFieldsModel))]
[CsvSerializable(typeof(FieldParameterModel))]
[CsvSerializable(typeof(HidingFieldModel))]
[CsvSourceGenerationOptions(IncludeFields = true)]
internal sealed partial class CsvIssuesFieldsContext : CsvSerializerContext
{
}

internal interface ICallbackValues
{
    int Value { get; set; }

    int Other { get; set; }
}

[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
internal struct CallbackStruct : ICallbackValues, ICsvOnDeserializing, ICsvOnDeserialized, ICsvOnSerializing
{
    public int Value { get; set; }

    public int Other { get; set; }

    public void OnDeserializing() => Other = 7;

    public void OnDeserialized() => Value += 100;

    public void OnSerializing() => Value += 1000;
}

internal sealed class CallbackClass : ICallbackValues, ICsvOnDeserializing, ICsvOnDeserialized, ICsvOnSerializing
{
    public int Value { get; set; }

    public int Other { get; set; }

    public void OnDeserializing() => Other = 7;

    public void OnDeserialized() => Value += 100;

    public void OnSerializing() => Value += 1000;
}

internal sealed class OptionalFieldsModel
{
    public int Field;

    [CsvInclude]
    public int Included;

    [CsvIgnore]
    public int Ignored;

    public int Property { get; set; }
}

internal sealed class FieldParameterModel(int value)
{
    public readonly int Value = value;

    public int Other { get; set; }
}

internal class HiddenPropertyModel
{
    public int Value { get; set; }
}

internal sealed class HidingFieldModel : HiddenPropertyModel
{
    public new int Value;
}

internal sealed class CollisionModel
{
    public int Value { get; set; }

    [SuppressMessage("Style", "IDE1006:Naming Styles", Justification = "The name collides with the other property")]
    public int value { get; set; }

    [CsvPropertyName("A")]
    public int First { get; set; }

    [CsvPropertyName("A")]
    public int Second { get; set; }
}

internal sealed class OrderedCollisionModel
{
    [CsvPropertyName("A")]
    [CsvColumnIndex(0)]
    [SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "A column is an instance member")]
    public int WriteOnly { set => _ = value; }

    [CsvPropertyName("A")]
    [CsvColumnIndex(2)]
    public int First { get; set; }

    [CsvPropertyName("A")]
    [CsvColumnIndex(1)]
    public int Second { get; set; }
}

internal sealed class ReadOnlyCollisionModel
{
    private int _value;

    public string Value => "x" + _value.ToString(CultureInfo.InvariantCulture);

    [CsvPropertyName("value")]
    public int Setter { set => _value = value; }

    public int GetValue() => _value;
}

internal sealed class TrackedModel
{
    public TrackedValue Value { get; set; }

    public TrackedValue? Nullable { get; set; }

    public TrackedValue? Empty { get; set; }
}

internal readonly record struct TrackedValue(int Value) : ISpanParsable<TrackedValue>, ISpanFormattable, IUtf8SpanParsable<TrackedValue>, IUtf8SpanFormattable
{
    public static List<string> Calls { get; } = [];

    public static TrackedValue Parse(string s, IFormatProvider? provider) => throw new NotSupportedException();

    public static bool TryParse(string? s, IFormatProvider? provider, out TrackedValue result) => throw new NotSupportedException();

    public static TrackedValue Parse(ReadOnlySpan<char> s, IFormatProvider? provider)
    {
        Calls.Add("ParseUtf16");
        return new(int.Parse(s, provider));
    }

    public static bool TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, out TrackedValue result) => throw new NotSupportedException();

    public static TrackedValue Parse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider)
    {
        Calls.Add("ParseUtf8");
        return new(int.Parse(utf8Text, provider));
    }

    public static bool TryParse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider, out TrackedValue result) => throw new NotSupportedException();

    public string ToString(string? format, IFormatProvider? formatProvider) => throw new NotSupportedException();

    public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format, IFormatProvider? provider)
    {
        Calls.Add("FormatUtf16");
        return Value.TryFormat(destination, out charsWritten, format, provider);
    }

    public bool TryFormat(Span<byte> utf8Destination, out int bytesWritten, ReadOnlySpan<char> format, IFormatProvider? provider)
    {
        Calls.Add("FormatUtf8");
        return Value.TryFormat(utf8Destination, out bytesWritten, format, provider);
    }
}

internal sealed class FloatingPointDefaultsModel(int id, double a = double.NaN, double b = double.PositiveInfinity, double c = double.NegativeInfinity, double d = -0.0, double e = 0.1, float f = float.NaN, float g = float.PositiveInfinity, float h = float.NegativeInfinity, float i = -0f, float j = 0.1f, double? k = double.NaN)
{
    public int Id { get; } = id;

    public string[] Describe() => [Text(a), Text(b), Text(c), Text(d), Text(e), Text(f), Text(g), Text(h), Text(i), Text(j), Text(k)];

    private static string Text(IFormattable? value) => value?.ToString(format: null, CultureInfo.InvariantCulture) ?? "null";
}

internal sealed class TypedDefaultsModel(
    int id,
    [Optional, DateTimeConstant(42)] DateTime date,
    [Optional, DateTimeConstant(42)] DateTime? nullableDate,
    [Optional, DateTimeConstant(42)] object objectDate,
    [Optional, DefaultParameterValue(-1L)] object int64,
    [Optional, DefaultParameterValue(long.MinValue)] object minInt64,
    [Optional, DefaultParameterValue(1UL)] object uint64,
    [Optional, DefaultParameterValue(1U)] object uint32,
    [Optional, DefaultParameterValue(1)] object int32,
    [Optional, DefaultParameterValue((short)-1)] object int16,
    [Optional, DefaultParameterValue((ushort)1)] object uint16,
    [Optional, DefaultParameterValue((byte)1)] object uint8,
    [Optional, DefaultParameterValue((sbyte)-1)] object int8)
{
    public int Id { get; } = id;

    public object?[] GetValues() => [date, nullableDate, objectDate, int64, minInt64, uint64, uint32, int32, int16, uint16, uint8, int8];
}

internal sealed class ObjectConverter : CsvConverter<object>
{
    public override object Read(ReadOnlySpan<char> value, CsvConverterContext context) => value.ToString();

    public override bool TryFormat(object value, Span<char> destination, out int charsWritten, CsvConverterContext context) => throw new NotSupportedException();
}

internal sealed class QuotedModel
{
    public string? A { get; set; }

    public string? B { get; set; }

    public string? C { get; set; }
}

internal readonly record struct OpaqueValue(int Value);

internal sealed class NullableValueModel
{
#pragma warning disable MFCSV010 // The tests add the converter to the options
    public OpaqueValue? Value { get; set; }
#pragma warning restore MFCSV010

    public Color? Color { get; set; }

    public int? Number { get; set; }

    public int Plain { get; set; }
}

internal sealed class NullableMemberModel
{
    [CsvConverter(typeof(NullableOpaqueValueConverter))]
    public OpaqueValue? Value { get; set; }
}

internal sealed class OpaqueValueConverter : CsvConverter<OpaqueValue>
{
    public override OpaqueValue Read(ReadOnlySpan<char> value, CsvConverterContext context) => new(int.Parse(value["value ".Length..], CultureInfo.InvariantCulture));

    public override bool TryFormat(OpaqueValue value, Span<char> destination, out int charsWritten, CsvConverterContext context) => destination.TryWrite(CultureInfo.InvariantCulture, $"value {value.Value}", out charsWritten);
}

internal sealed class NullableOpaqueValueConverter : CsvConverter<OpaqueValue?>
{
    public override OpaqueValue? Read(ReadOnlySpan<char> value, CsvConverterContext context) => new OpaqueValue(int.Parse(value["nullable ".Length..], CultureInfo.InvariantCulture));

    public override bool TryFormat(OpaqueValue? value, Span<char> destination, out int charsWritten, CsvConverterContext context) => destination.TryWrite(CultureInfo.InvariantCulture, $"nullable {value!.Value.Value}", out charsWritten);
}

internal sealed class PrefixedColorConverter : CsvConverter<Color>
{
    public override Color Read(ReadOnlySpan<char> value, CsvConverterContext context) => Enum.Parse<Color>(value[1..]);

    public override bool TryFormat(Color value, Span<char> destination, out int charsWritten, CsvConverterContext context) => destination.TryWrite(CultureInfo.InvariantCulture, $"#{value}", out charsWritten);
}

internal sealed class PrefixedInt32Converter : CsvConverter<int>
{
    public override int Read(ReadOnlySpan<char> value, CsvConverterContext context) => int.Parse(value[1..], CultureInfo.InvariantCulture);

    public override bool TryFormat(int value, Span<char> destination, out int charsWritten, CsvConverterContext context) => destination.TryWrite(CultureInfo.InvariantCulture, $"#{value}", out charsWritten);
}

internal sealed class PrefixedConverterFactory : CsvConverterFactory
{
    public override bool CanConvert(Type typeToConvert) => typeToConvert == typeof(OpaqueValue) || typeToConvert == typeof(Color) || typeToConvert == typeof(int);

    public override CsvConverter? CreateConverter(Type typeToConvert, CsvSerializerOptions options)
        => typeToConvert == typeof(OpaqueValue) ? new OpaqueValueConverter() : typeToConvert == typeof(Color) ? new PrefixedColorConverter() : new PrefixedInt32Converter();
}

[SuppressMessage("Style", "IDE1006:Naming Styles", Justification = "The names only differ by case")]
internal sealed class CaseDistinctParametersModel(int A, int a)
{
    public int A { get; } = A;

    public int a { get; } = a;
}

[SuppressMessage("Style", "IDE1006:Naming Styles", Justification = "The names only differ by case")]
internal sealed class ExactNameParameterModel(int value, int Value)
{
    public int Value { get; } = Value;

    public int GetOther() => value;
}

internal sealed class IgnoredCaseParameterModel(int value)
{
    public int Value { get; } = value;
}

internal sealed class AmbiguousMemberModel(int value)
{
    public int Value { get; } = value;

    public int VALUE { get; } = value;
}

[SuppressMessage("Style", "IDE1006:Naming Styles", Justification = "The names only differ by case")]
internal sealed class AmbiguousParametersModel(int value, int VALUE)
{
    public int Value { get; } = value + VALUE;
}

internal class OverriddenAttributesBase
{
    [CsvPropertyName("renamed")]
    public virtual int Value { get; set; }

    [CsvFormat("N2")]
    public virtual decimal Amount { get; set; }

    [CsvPropertyName("a-name")]
    [CsvConverter(typeof(UpperCaseConverter))]
    [CsvPropertyOrder(-1)]
    [CsvRequired]
    public virtual string? Name { get; set; }

    [CsvPropertyName("old-name")]
    public virtual int Changed { get; set; }

    [CsvInclude]
    protected internal virtual int Included { get; set; }
}

internal class OverriddenAttributesIntermediate : OverriddenAttributesBase
{
    public override int Value { get; set; }

    public override decimal Amount { get; set; }

    [CsvPropertyName("new-name")]
    public override int Changed { get; set; }
}

internal sealed class OverriddenAttributesModel : OverriddenAttributesIntermediate
{
    public override int Value { get; set; }

    public override decimal Amount { get; set; }

    public override string? Name { get; set; }

    public override int Changed { get; set; }

    protected internal override int Included { get; set; }
}

internal class OverriddenIndexBase
{
    [CsvColumnIndex(2)]
    public virtual int Value { get; set; }
}

internal sealed class OverriddenIndexModel : OverriddenIndexBase
{
    public override int Value { get; set; }
}

internal class IgnoredOverrideGenericBase<T>
{
    public virtual T? Generic { get; set; }

    public virtual string GenericSecret { get; set; } = "";
}

internal class IgnoredOverrideBase : IgnoredOverrideGenericBase<int>
{
    public virtual string Secret { get; set; } = "";

    [CsvIgnore]
    public virtual string BaseIgnored { get; set; } = "";

    public virtual string NotIgnored { get; set; } = "";

    [CsvIgnore]
    public override string GenericSecret { get; set; } = "";
}

internal sealed class IgnoredOverrideModel : IgnoredOverrideBase
{
    [CsvIgnore]
    public override string Secret { get; set; } = "";

    public override string BaseIgnored { get; set; } = "";

    public override string NotIgnored { get; set; } = "";

    public override string GenericSecret { get; set; } = "";

    public int Visible { get; set; }
}

internal class HiddenMemberBase
{
    public virtual int Value { get; set; }

    public virtual int Other { get; set; }
}

internal class HidingMemberModel : HiddenMemberBase
{
    [CsvIgnore]
    public new virtual int Value { get; set; }
}

internal sealed class IgnoredHidingModel : HidingMemberModel
{
    public override int Value { get; set; }

    public static IgnoredHidingModel Create()
    {
        var result = new IgnoredHidingModel { Value = 2, Other = 3 };
        ((HiddenMemberBase)result).Value = 1;
        return result;
    }
}

internal sealed class IndexCollisionModel
{
    [CsvColumnIndex(1)]
    public int A { get; set; }

    public int B { get; set; }

    [CsvColumnIndex(0)]
    public int C { get; set; }
}

internal sealed class NegativeIndexModel
{
    [CsvColumnIndex(-1)]
    public int A { get; set; }
}
