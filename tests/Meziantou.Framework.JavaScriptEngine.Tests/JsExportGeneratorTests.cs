using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Globalization;
using Meziantou.Framework.JavaScriptEngine.SourceGeneration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Meziantou.Framework.JavaScriptEngine.Tests;

public sealed class JsExportGeneratorTests
{
    [Theory]
    [InlineData("MFJS001", "[JsExport] public class A { }")]
    [InlineData("MFJS001", "public class Outer { [JsExport] public partial class A { } }")]
    [InlineData("MFJS002", "[JsExport] public partial class A<T> { }")]
    [InlineData("MFJS002", "public partial class Outer<T> { [JsExport] public partial class A { } }")]
    [InlineData("MFJS002", "[JsExport] file partial class A { }")]
    [InlineData("MFJS003", "[JsExport] public partial class A { public void M(System.Guid id) { } }")]
    [InlineData("MFJS003", "[JsExport] public partial class A { public System.Guid M() => default; }")]
    [InlineData("MFJS003", "[JsExport] public partial class A { public void M(ref int value) { } }")]
    [InlineData("MFJS003", "[JsExport] public partial class A { public void M(out int value) { value = 0; } }")]
    [InlineData("MFJS003", "[JsExport] public partial class A { public void M(params int[] values) { } }")]
    [InlineData("MFJS003", "[JsExport] public partial class A { public void M<T>() { } }")]
    [InlineData("MFJS003", "[JsExport] public partial class A { public System.Guid P { get; set; } }")]
    [InlineData("MFJS003", "[JsExport] public partial class A { public int[] Items { get; set; } = []; }")]
    [InlineData("MFJS003", "[JsExport] public partial class A { public System.Collections.Generic.Dictionary<int, int> M() => new(); }")]
    [InlineData("MFJS003", "[JsExport] public partial class A { public System.Collections.Generic.IReadOnlyDictionary<string, int> M() => new System.Collections.Generic.Dictionary<string, int>(); }")]
    [InlineData("MFJS003", "[JsExport] public partial class A { public System.Threading.Tasks.Task<System.Threading.Tasks.Task> M() => null!; }")]
    [InlineData("MFJS003", "[JsExport] public partial class A { public void M(System.DayOfWeek day) { } }")]
    [InlineData("MFJS003", "[JsExport] public partial class A { public required int X { get; init; } }")]
    [InlineData("MFJS004", "[JsExport] public partial class A { public void M(int a) { } public void M(string a) { } }")]
    [InlineData("MFJS004", "[JsExport] public partial class A { [JsName(\"x\")] public int A1 => 1; public int X => 2; }")]
    [InlineData("MFJS004", "[JsExport] public partial class A { public static int Prototype => 1; }")]
    [InlineData("MFJS004", "[JsExport] public partial class A { public int Constructor => 1; }")]
    [InlineData("MFJS005", "[JsExport] public partial class A { public A() { } public A(int a) { } }")]
    [InlineData("MFJS005", "[JsExport] public partial class A { [JsConstructor] public A() { } [JsConstructor] public A(int a) { } }")]
    [InlineData("MFJS006", "[JsExport] public partial class A { [JsName(\"\")] public int X => 1; }")]
    [InlineData("MFJS006", "[JsExport(Name = \" \")] public partial class A { }")]
    [InlineData("MFJS007", "[JsExport] public partial class B { public virtual string Delete() => \"\"; } [JsExport] public partial class A : B { [JsIgnore] public override string Delete() => \"\"; }")]
    [InlineData("MFJS007", "[JsExport] public partial class B { public virtual int P { get; set; } } [JsExport] public partial class A : B { [JsIgnore] public override int P { get; set; } }")]
    [InlineData("MFJS007", "[JsExport] public partial class B { public virtual int P { get; set; } } [JsExport] public partial class A : B { public override int P { get; [JsIgnore] set; } }")]
    [InlineData("MFJS007", "[JsExport] public partial class B { [JsName(\"toString\")] public override string ToString() => \"\"; } [JsExport] public partial class A : B { [JsIgnore] public override string ToString() => \"\"; }")]
    [InlineData("MFJS007", "public class C { public virtual void M() { } } [JsExport] public partial class B : C { } [JsExport] public partial class A : B { [JsIgnore] public override void M() { } }")]
    [InlineData("MFJS007", "[JsExport] public partial class C { public virtual void M() { } } [JsExport] public partial class B : C { } [JsExport] public partial class A : B { [JsIgnore] public override void M() { } }")]
    [InlineData("MFJS007", "[JsExport] public partial class C { public virtual void M() { } } public class B : C { [JsIgnore] public override void M() { } } [JsExport] public partial class A : B { }")]
    [InlineData("MFJS005", "[JsExport] public partial class A { public A() { } [JsConstructor] internal A(int a) { } [JsConstructor] private A(string a) { } }")]
    [InlineData("MFJS007", "[JsExport] public partial class A { public A() { } [JsConstructor, System.Obsolete(\"\", true)] public A(int a) { } }")]
    [InlineData("MFJS007", "[JsExport] public partial class B { public virtual int M() => 1; } [JsExport] public partial class A : B { [JsName(\"b\")] public override int M() => 2; }")]
    [InlineData("MFJS007", "[JsExport] public partial class B { public virtual int P => 1; } [JsExport] public partial class A : B { [JsName(\"b\")] public override int P => 2; }")]
    [InlineData("MFJS007", "[JsExport] public partial class A { public int P { [JsName(\"b\")] get; set; } }")]
    [InlineData("MFJS008", "[JsExport] public partial class A { public int JsClass => 1; }")]
    [InlineData("MFJS008", "[JsExport] public partial class A { [JsIgnore] public int JsClass() => 1; }")]
    [InlineData("MFJS008", "[JsExport] public partial class A { private class JsClass { } }")]
    [InlineData("MFJS008", "[JsExport] public partial class A { private const int __JsExportClass = 1; }")]
    [InlineData("MFJS008", "[JsExport] public partial class JsClass { }")]
    [InlineData("MFJS008", "[JsExport] public partial class __JsExportClass { }")]
    public void Generator_UnsupportedDeclaration_ReportsADiagnostic(string id, string declarations)
    {
        var result = RunGenerator("#nullable enable\nusing Meziantou.Framework.JavaScriptEngine;\n" + declarations);

        var diagnostic = Assert.Single(result.GeneratorDiagnostics);
        Assert.Equal(id, diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.True(diagnostic.Location.IsInSource, diagnostic.ToString());

        // The other classes of the declarations are generated
        Assert.DoesNotContain(result.GeneratedSources, source => source.Contains("partial class @A ", StringComparison.Ordinal));
    }

    [Fact]
    public void Generator_IgnoredOverrideOfAnExportedClass_SaysWhereToPutTheAttribute()
    {
        const string Source = """
            using Meziantou.Framework.JavaScriptEngine;

            [JsExport]
            public partial class Entity
            {
                [JsName("remove")]
                public virtual void Delete() { }
            }

            [JsExport]
            public partial class Doc : Entity
            {
                [JsIgnore]
                public override void Delete() { }
            }
            """;

        var diagnostic = Assert.Single(RunGenerator(Source).GeneratorDiagnostics);

        Assert.Equal("[JsIgnore] has no effect on 'Doc.Delete()': the member is exposed as 'remove' by the exported base class, through 'Entity.Delete()'. Mark this member with [JsIgnore] instead.", diagnostic.GetMessage(CultureInfo.InvariantCulture));
        Assert.Equal("Delete", diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan));
        Assert.Equal(13, diagnostic.Location.GetLineSpan().StartLinePosition.Line);
    }

    // The attribute has an effect, or there is nothing to hide
    [Theory]
    [InlineData("[JsExport] public partial class B { [JsIgnore] public virtual void M() { } } [JsExport] public partial class A : B { [JsIgnore] public override void M() { } }")]
    [InlineData("[JsExport] public partial class B { public virtual int P { get; } } [JsExport] public partial class A : B { [JsIgnore] public new int P { get; set; } }")]
    [InlineData("[JsExport] public partial class B { public virtual int P { get; [JsIgnore] set; } } [JsExport] public partial class A : B { public override int P { get; [JsIgnore] set; } }")]
    [InlineData("[JsExport] public partial class B { } [JsExport] public partial class A : B { [JsIgnore] public override string ToString() => \"\"; }")]
    [InlineData("public class C { public virtual void M() { } } [JsExport] public partial class B : C { [JsIgnore] public override void M() { } } [JsExport] public partial class A : B { [JsIgnore] public override void M() { } }")]
    public void Generator_IgnoredMember_NoDiagnostic(string declarations)
    {
        var result = RunGenerator("#nullable enable\nusing Meziantou.Framework.JavaScriptEngine;\n" + declarations);

        Assert.Empty(result.GeneratorDiagnostics);
        Assert.HasCount(2, result.GeneratedSources);
    }

    [Fact]
    public void IgnoredOverride_IsNotExposed()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("ignored", realm.FromDotNet(new IgnoredOverrides()));
            realm.GlobalObject.SetProperty("inherited", realm.FromDotNet(new IgnoredOverridesOfExportedIntermediate()));
        }

        Assert.Equal("constructor,count,delete2,notRestored,readOnly,restored", realm.Execute("Object.getOwnPropertyNames(Object.getPrototypeOf(ignored)).sort().join()").AsString());
        Assert.Equal("TypeError", realm.Execute("try { ignored.delete(); } catch (e) { e.name }").AsString());
        Assert.Equal("base 1|restored|0", realm.Execute("[ignored.delete2(1), ignored.restored(), ignored.count].join('|')").AsString());

        // An ignored accessor
        Assert.Equal("undefined|undefined", realm.Execute("['readOnly', 'notRestored'].map(name => typeof Object.getOwnPropertyDescriptor(Object.getPrototypeOf(ignored), name).set).join('|')").AsString());

        // The intermediate class that ignores the override is exported: the member is on none of the prototypes
        Assert.Equal("undefined|visible", realm.Execute("[typeof inherited.delete, inherited.visible()].join('|')").AsString());
    }

    [Fact]
    public void Generator_SupportedDeclarations_CompileWithoutWarnings()
    {
        var source = """
            #nullable enable
            using System;
            using System.Collections.Generic;
            using System.Text.Json.Nodes;
            using System.Threading.Tasks;
            using Meziantou.Framework.JavaScriptEngine;

            [JsExport]
            public partial class InGlobalNamespace
            {
                public int @class() => 1;

                public string @event { get; set; } = "";

                [Obsolete("obsolete")]
                public void Old() { }

                // Not exposed: object members without [JsName], unsupported members marked [JsIgnore], non-public members
                public override string ToString() => "";

                [JsIgnore]
                public void Ignored(Guid id) { }

                internal void Internal(Guid id) { }

                public event EventHandler? Changed;

                public int this[int index] => index;

                public static InGlobalNamespace operator +(InGlobalNamespace a, InGlobalNamespace b) => a;

                public int WriteOnly { set { } }

                public int PrivateSetter { get; private set; }

                protected void Protected(Guid id) => Changed?.Invoke(this, EventArgs.Empty);
            }

            namespace Sample.@event
            {
                public partial class @struct
                {
                    [JsExport]
                    public partial class @class
                    {
                        public int @int() => 1;
                    }
                }

                [JsExport]
                public static partial class @static
                {
                    public static int Value => 1;
                }
            }

            namespace Sample.HintNames
            {
                // Their files have distinct names
                [JsExport]
                public partial class @checked { }

                [JsExport]
                public partial class _checked { }

                [JsExport]
                public partial class Casing { }

                [JsExport]
                public partial class casing { }
            }

            namespace Sample.Bindings
            {
                public partial struct Container
                {
                    [JsExport(Name = "Item")]
                    internal sealed partial class ContainerItem
                    {
                        public ContainerItem(JsRealm realm, string name, int count = 2) { }
                    }
                }

                public partial record class RecordContainer
                {
                    [JsExport]
                    public partial record class Person(string Name, int Age);
                }

                [JsExport]
                public abstract partial class Base
                {
                    public abstract int Value { get; }

                    public virtual string Name() => "";

                    public static string Shared(JsRealm realm) => "";
                }

                [JsExport]
                public sealed partial class Derived : Base
                {
                    [JsConstructor]
                    public Derived() { }

                    public Derived(int a) { }

                    [JsIgnore]
                    public Derived(Guid id) { }

                    public override int Value => 1;

                    public override string Name() => "derived";
                }

                [JsExport]
                public static partial class Tools
                {
                    public const double Pi = 3.14;

                    public static readonly string Text = "";

                    public static int Counter;

                    public static Task DelayAsync() => Task.CompletedTask;

                    public static ValueTask DelayValueAsync() => ValueTask.CompletedTask;

                    public static Task<Derived> CreateAsync() => Task.FromResult(new Derived());

                    public static ValueTask<IEnumerable<int?>> ValuesAsync() => default;

                    public static Task<JsValue> RawAsync() => Task.FromResult(JsValue.Undefined);

                    public static JsArray? Array(JsObject? value, JsValue raw, object? any) => null;

                    public static JsonNode? Json() => null;

                    public static IDictionary<string, object?> Dictionary() => new Dictionary<string, object?>();

                    public static SortedDictionary<string, List<Base>> Nested() => new();

                    public static Half Half() => default;

                    public static string Defaults(
                        int a = -1, long b = long.MinValue, ulong c = ulong.MaxValue, uint d = uint.MaxValue, short e = short.MinValue,
                        ushort f = 1, byte g = 255, sbyte h = -128, double i = double.PositiveInfinity, double j = double.NegativeInfinity,
                        double k = 1e300, float l = float.NaN, float m = float.NegativeInfinity, decimal n = -79228162514264337593543950335m,
                        bool o = false, string p = "a\"b\n", string? q = null, int? r = null, int? s = 3, DateTime t = default,
                        DateTimeOffset? u = null, Derived? v = null, object? w = null, JsValue x = default, double y = 0.1, float z = float.PositiveInfinity)
                        => "";
                }
            }
            """;

        var result = RunGenerator(source);

        Assert.Empty(result.GeneratorDiagnostics);
        Assert.Empty(result.OutputDiagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
        Assert.HasCount(12, result.GeneratedSources);
        var tools = Assert.Single(result.GeneratedSources, source => source.Contains("class @Tools", StringComparison.Ordinal));
        Assert.Contains("static partial class @Tools", tools, StringComparison.Ordinal);
        Assert.DoesNotContain("IJsExportable", tools, StringComparison.Ordinal);
        var derived = Assert.Single(result.GeneratedSources, source => source.Contains("partial class @Derived", StringComparison.Ordinal));
        Assert.Contains("public static new global::Meziantou.Framework.JavaScriptEngine.JsClass JsClass", derived, StringComparison.Ordinal);
        Assert.DoesNotContain("\"value\"", derived, StringComparison.Ordinal);
        Assert.DoesNotContain("\"name\"", derived, StringComparison.Ordinal);
        var global = Assert.Single(result.GeneratedSources, source => source.Contains("partial class @InGlobalNamespace", StringComparison.Ordinal));
        Assert.DoesNotContain("namespace", global, StringComparison.Ordinal);
        var keywords = Assert.Single(result.GeneratedSources, source => source.Contains("partial class @class", StringComparison.Ordinal));
        Assert.Contains("namespace Sample.@event", keywords, StringComparison.Ordinal);
        Assert.Contains("partial class @struct", keywords, StringComparison.Ordinal);
        Assert.Contains("\"class\"", global, StringComparison.Ordinal);
        Assert.Contains("\"old\"", global, StringComparison.Ordinal);
        Assert.Contains("\"privateSetter\", (thisValue, arguments) => realm.FromDotNet(GetThis<global::InGlobalNamespace>(thisValue).@PrivateSetter), null)", global, StringComparison.Ordinal);
        foreach (var name in (string[])["\"toString\"", "\"ignored\"", "\"internal\"", "\"changed\"", "\"writeOnly\"", "\"protected\""])
        {
            Assert.DoesNotContain(name, global, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Generator_ObsoleteAndExperimentalMembers_CompileWithoutWarnings()
    {
        const string Source = """
            #nullable enable
            #pragma warning disable CS0612, CS0618, CS0672, CS0809, EXP001, EXP002, EXP003, EXP004, EXP005, EXP006, EXP007, EXP008, OBS001, OBS002
            using System;
            using System.Collections.Generic;
            using System.Diagnostics.CodeAnalysis;
            using Meziantou.Framework.JavaScriptEngine;

            [JsExport]
            public partial class Members : MembersBase
            {
                public Members() { }

                [Obsolete("Use the other constructor", error: true)]
                public Members(int value) { }

                [Obsolete]
                public int WarningWithoutMessage => 1;

                [Obsolete("Use another member")]
                public int Warning => 1;

                [Obsolete("Use another member", DiagnosticId = "OBS001")]
                public int WarningWithId() => 1;

                [Obsolete("Use another member", error: true)]
                public int ErrorProperty => 1;

                [Obsolete("Use another member", error: true)]
                public int ErrorField;

                [Obsolete("Use another member", error: true)]
                public void ErrorMethod() { }

                // Not an overload for the scripts
                [Obsolete("Use another member", error: true)]
                public void Overloaded(string value) { }

                public void Overloaded(int value) { }

                // Hides the member of the base class
                [Obsolete("Not supported", error: true)]
                public new void Hidden() { }

                // C# reads the attribute of the declaration, not the one of the override
                public override void ErrorOnDeclaration() { }

                [Obsolete("Use another member", error: true)]
                public override void ErrorOnOverride() { }

                [JsName("renamed")]
                public override int Renamed { get; set; }

                public int ErrorSetter { get; [Obsolete("Use another member", error: true)] set; }

                public int ErrorGetter { [Obsolete("Use another member", error: true)] get; set; }

                public int WarningAccessors { [Obsolete] get; [Obsolete("", DiagnosticId = "OBS002")] set; }

                [Experimental("EXP001")]
                public int ExperimentalMember => 1;

                public int ExperimentalAccessor { get; [Experimental("EXP002")] set; }

                public ExperimentalResult ExperimentalType() => new();

                public List<ExperimentalItem[]> ExperimentalTypeArgument => [];

                public void ExperimentalParameter(ExperimentalArgument value) { }

                public ExperimentalContainer.Nested? ExperimentalContainingType { get; set; }

                [Obsolete]
                public ErrorType? ErrorTypeResult() => null;

                [Obsolete]
                public void ErrorTypeParameter(ErrorType value) { }

                [Obsolete]
                public ErrorType? ErrorTypeProperty { get; set; }

                [Obsolete]
                public ErrorType? ErrorTypeField;
            }

            public class MembersBase
            {
                public void Hidden() { }

                [Obsolete("Use another member", error: true)]
                public virtual void ErrorOnDeclaration() { }

                public virtual void ErrorOnOverride() { }

                public virtual int Renamed { get; [Obsolete("Use another member", error: true)] set; }
            }

            [JsExport]
            [Experimental("EXP003")]
            public sealed partial class ExperimentalResult { }

            [JsExport]
            [Experimental("EXP004")]
            public sealed partial class ExperimentalItem { }

            [JsExport]
            [Experimental("EXP005")]
            public partial class ExperimentalArgument { }

            [Experimental("EXP006")]
            public partial class ExperimentalContainer
            {
                [JsExport]
                public sealed partial class Nested { }
            }

            [JsExport]
            public sealed partial class DerivedFromExperimental : ExperimentalArgument
            {
                [Experimental("EXP007")]
                public DerivedFromExperimental() { }
            }

            [JsExport]
            public static partial class ExperimentalStatic
            {
                [Experimental("EXP008")]
                public static int Field;
            }

            [JsExport]
            [Obsolete("Use another class", error: true)]
            public partial class ErrorType
            {
                public ErrorType(ErrorType? other) { }

                public ErrorType? Self(ErrorType other) => other;
            }
            """;

        var result = RunGenerator(Source);

        Assert.Empty(result.GeneratorDiagnostics);
        Assert.Empty(result.OutputDiagnostics.Where(diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning));
        var members = Assert.Single(result.GeneratedSources, source => source.Contains("partial class @Members ", StringComparison.Ordinal));
        Assert.Contains("#pragma warning disable EXP001, EXP002, EXP003, EXP004, EXP005, EXP006, OBS001, OBS002 ", members, StringComparison.Ordinal);
        Assert.Contains("return new global::Members();", members, StringComparison.Ordinal);
        Assert.Contains("DefineMethod(realm, prototype!, \"overloaded\", 1, (thisValue, arguments) =>\n", members, StringComparison.Ordinal);
        Assert.Contains("GetArgument<int>(realm, arguments, 0)", members, StringComparison.Ordinal);
        foreach (var name in (string[])["warningWithoutMessage", "warning", "warningWithId", "errorOnOverride", "warningAccessors", "experimentalMember", "experimentalAccessor", "experimentalType", "experimentalTypeArgument", "experimentalParameter", "experimentalContainingType", "errorTypeResult"])
        {
            Assert.Contains("\"" + name + "\"", members, StringComparison.Ordinal);
        }

        foreach (var name in (string[])["errorProperty", "errorField", "errorMethod", "hidden", "errorOnDeclaration", "errorGetter", "errorTypeParameter"])
        {
            Assert.DoesNotContain("\"" + name + "\"", members, StringComparison.Ordinal);
        }

        // Without a setter
        foreach (var (name, property) in ((string, string)[])[("errorSetter", "ErrorSetter"), ("renamed", "Renamed"), ("errorTypeProperty", "ErrorTypeProperty"), ("errorTypeField", "ErrorTypeField")])
        {
            Assert.Contains("\"" + name + "\", (thisValue, arguments) => realm.FromDotNet(GetThis<global::Members>(thisValue).@" + property + "), null);", members, StringComparison.Ordinal);
        }

        // An obsolete class can use the obsolete types
        var errorType = Assert.Single(result.GeneratedSources, source => source.Contains("partial class @ErrorType ", StringComparison.Ordinal));
        Assert.Contains("\"self\"", errorType, StringComparison.Ordinal);
        Assert.Contains("return new global::ErrorType(", errorType, StringComparison.Ordinal);
    }

    [Fact]
    public void BaseClassOfDotNet_MembersAreNotExposedByDefault()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("error", realm.FromDotNet(new OrderException("the reason", 3)));
            realm.GlobalObject.SetProperty("items", realm.FromDotNet(new OrderItems { 1, 2 }));
            realm.GlobalObject.SetProperty("fullError", realm.FromDotNet(new FullException()));
            realm.GlobalObject.SetProperty("own", realm.FromDotNet(new OwnMembers()));
        }

        realm.Execute("const names = value => Object.getOwnPropertyNames(Object.getPrototypeOf(value)).sort().join()");
        Assert.Equal("constructor,line,message", realm.Execute("names(error)").AsString());
        Assert.Equal("the reason|3|undefined", realm.Execute("[error.message, error.line, typeof error.stackTrace].join('|')").AsString());

        // The supported members of .NET: neither CopyTo and GetEnumerator, nor the events
        var itemNames = realm.Execute("names(items)").AsString().Split(',');
        Assert.True(itemNames.Order(StringComparer.Ordinal).SequenceEqual(itemNames.Union(["add", "clear", "constructor", "contains", "count", "indexOf", "insert", "move", "remove", "removeAt", "sum"], StringComparer.Ordinal).Order(StringComparer.Ordinal), StringComparer.Ordinal), string.Join(',', itemNames));
        Assert.DoesNotContain("copyTo", itemNames);
        Assert.DoesNotContain("getEnumerator", itemNames);
        Assert.Equal("6|3|false", realm.Execute("items.add(4); items.remove(1); [items.sum(), items.add(-3) ?? items.count, items.contains(1)].join('|')").AsString());

        var fullErrorNames = realm.Execute("names(fullError)").AsString().Split(',');
        Assert.Contains("stackTrace", fullErrorNames);
        Assert.Contains("message", fullErrorNames);
        Assert.DoesNotContain("innerException", fullErrorNames);
        Assert.DoesNotContain("targetSite", fullErrorNames);
        Assert.DoesNotContain("getType", fullErrorNames);

        // None: the members of the class, and the overrides with [JsName]
        Assert.Equal("constructor,own,renamed", realm.Execute("names(own)").AsString());
        Assert.Equal("own|derived", realm.Execute("[own.own(), own.renamed()].join('|')").AsString());
    }

    [Fact]
    public void Generator_BaseClassOfAnotherAssembly_UnsupportedMembersAreLeftOut()
    {
        const string Library = """
            using Meziantou.Framework.JavaScriptEngine;

            namespace Library;

            public class Base
            {
                public int Supported => 1;

                public System.Guid Unsupported => default;

                public void Generic<T>() { }

                public void Overload(int value) { }

                public void Overload(string value) { }

                public void Overload(double value) { }

                // Only one of the overloads can be exposed
                public void Write(System.ReadOnlySpan<char> value) { }

                public void Write(string value) { }

                // The name of a built-in property
                public int Constructor => 1;

                [JsIgnore]
                public int Ignored => 1;

                public int Taken => 1;
            }
            """;
        const string Source = """
            using Meziantou.Framework.JavaScriptEngine;

            [JsExport]
            public partial class A : Library.Base { ADDITIONAL_MEMBERS }
            """;

        var result = RunGenerator(Source.Replace("ADDITIONAL_MEMBERS", "", StringComparison.Ordinal), Library);

        Assert.Empty(result.GeneratorDiagnostics);
        Assert.Empty(result.OutputDiagnostics.Where(diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning));
        var generated = Assert.Single(result.GeneratedSources);
        foreach (var name in (string[])["supported", "write", "taken"])
        {
            Assert.Contains("\"" + name + "\"", generated, StringComparison.Ordinal);
        }

        foreach (var name in (string[])["unsupported", "generic", "overload", "constructor", "ignored"])
        {
            Assert.DoesNotContain("\"" + name + "\"", generated, StringComparison.Ordinal);
        }

        // The diagnostic is on the exported class, not in the other assembly
        result = RunGenerator(Source.Replace("ADDITIONAL_MEMBERS", "[JsName(\"taken\")] public int Other => 1;", StringComparison.Ordinal), Library);

        var diagnostic = Assert.Single(result.GeneratorDiagnostics);
        Assert.Equal("MFJS004", diagnostic.Id);
        Assert.Contains("'Library.Base.Taken'", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.True(diagnostic.Location.IsInSource);
        Assert.Equal("A", diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan));
    }

    [Theory]
    [InlineData("", "own,project,library")]
    [InlineData("(BaseClassMembers = JsBaseClassMembers.Default)", "own,project,library")]
    [InlineData("(BaseClassMembers = JsBaseClassMembers.None)", "own")]
    [InlineData("(BaseClassMembers = JsBaseClassMembers.All)", "own,project,library,hResult")]
    public void Generator_BaseClassMembers(string arguments, string expectedNames)
    {
        const string Library = "namespace Library; public class LibraryException : System.Exception { public int Library => 1; }";
        var source = $$"""
            using Meziantou.Framework.JavaScriptEngine;

            public class ProjectException : Library.LibraryException { public int Project => 1; }

            [JsExport{{arguments}}]
            public partial class A : ProjectException { public int Own => 1; }
            """;

        var result = RunGenerator(source, Library);

        Assert.Empty(result.GeneratorDiagnostics);
        var generated = Assert.Single(result.GeneratedSources);
        var names = expectedNames.Split(',');
        foreach (var name in (string[])["own", "project", "library", "hResult"])
        {
            Assert.Equal(names.Contains(name, StringComparer.Ordinal), generated.Contains("\"" + name + "\"", StringComparison.Ordinal), name);
        }
    }

    [Fact]
    public void Generator_AttributeOnTwoPartialDeclarations_KeepsOneOutputPerClass()
    {
        const string Source = """
            using Meziantou.Framework.JavaScriptEngine;

            [JsExport]
            public partial class A { public int First => 1; }

            [JsExport]
            public partial class A { public int Second => 1; }

            [JsExport]
            public partial class Other { }
            """;

        var result = RunGenerator(Source);

        // The only error is the one of the compiler, on the second attribute
        Assert.Empty(result.GeneratorDiagnostics);
        var error = Assert.Single(result.OutputDiagnostics, diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning);
        Assert.Equal("CS0579", error.Id);
        Assert.HasCount(2, result.GeneratedSources);
        var generated = Assert.Single(result.GeneratedSources, source => source.Contains("partial class @A ", StringComparison.Ordinal));
        Assert.Contains("\"first\"", generated, StringComparison.Ordinal);
        Assert.Contains("\"second\"", generated, StringComparison.Ordinal);
    }

    [Fact]
    public void Generator_JsClassMemberOfABaseClass_IsHiddenWithoutWarnings()
    {
        var result = RunGenerator("using Meziantou.Framework.JavaScriptEngine; public class B { public int JsClass => 1; } [JsExport] public partial class A : B { }");

        Assert.Empty(result.GeneratorDiagnostics);
        Assert.Empty(result.OutputDiagnostics.Where(diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning));
        Assert.Contains("((global::B)GetThis<global::A>(thisValue)).@JsClass", Assert.Single(result.GeneratedSources), StringComparison.Ordinal);
    }

    [Fact]
    public void JsConstructor_NotPublic_IsTheConstructorOfTheClass()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("Internal", realm.GetClass(InternalConstructor.JsClass));
            realm.GlobalObject.SetProperty("Private", realm.GetClass(PrivateConstructor.JsClass));
        }

        Assert.Equal("1|5", realm.Execute("[Internal.length, new Internal(5).value].join('|')").AsString());
        Assert.Equal("1|x", realm.Execute("[Private.length, new Private('x').value].join('|')").AsString());
    }

    [Fact]
    public void JsName_OnAnOverrideOfAnExportedClass()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("value", realm.FromDotNet(new RenamedOverrides()));
        }

        // The same name as the base class is valid, and a member that the base class hides is exposed
        Assert.Equal("constructor,shown|derived|derived|undefined", realm.Execute("[Object.getOwnPropertyNames(Object.getPrototypeOf(value)).sort().join(), value.same(), value.shown(), typeof value.hidden].join('|')").AsString());
    }

    [Fact]
    public async Task NullTask_IsNull()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("tasks", realm.FromDotNet(new NullableTasks()));
        }

        Assert.Equal("true,true,true,true", realm.Execute("[tasks.none(), tasks.noneOfT(), tasks.property, tasks.notAnnotated()].map(value => value === null).join()").AsString());
        var result = await engine.RunUntilSettledAsync(realm.Execute("Promise.all([tasks.some(), tasks.someOfT()]).then(values => values.join('|'))"));
        Assert.Equal("|1", result.AsString());
    }

#if NET11_0_OR_GREATER
    [Fact]
    public void Generator_Ieee754Types_AreConverted()
    {
        const string Source = """
            using Meziantou.Framework.JavaScriptEngine;

            [JsExport]
            public sealed partial class Numbers
            {
                public System.Numerics.Decimal64 Value { get; set; }

                public static System.Numerics.Decimal32 Convert(System.Numerics.Decimal128 a, System.Numerics.BFloat16? b, System.Half c) => default;
            }
            """;

        var result = RunGenerator(Source);

        Assert.Empty(result.GeneratorDiagnostics);
        Assert.Empty(result.OutputDiagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
        var numbers = Assert.Single(result.GeneratedSources);
        Assert.Contains("\"convert\"", numbers, StringComparison.Ordinal);
        Assert.Contains("\"value\"", numbers, StringComparison.Ordinal);
    }
#endif

    [Fact]
    public void Generator_UnrelatedEdit_IsCached()
    {
        var parseOptions = new CSharpParseOptions(LanguageVersion.Latest);
        var compilation = CreateCompilation("using Meziantou.Framework.JavaScriptEngine; [JsExport] public sealed partial class A { public int Value { get; set; } }", parseOptions);
        GeneratorDriver driver = CSharpGeneratorDriver.Create([new JsExportGenerator().AsSourceGenerator()], parseOptions: parseOptions, driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true));
        driver = driver.RunGenerators(compilation);

        driver = driver.RunGenerators(compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText("public sealed class Other { }", parseOptions)));

        var result = Assert.Single(driver.GetRunResult().Results);
        Assert.Single(result.GeneratedSources);
        var outputs = result.TrackedSteps["JsExportOutputs"].SelectMany(step => step.Outputs);
        Assert.All(outputs, output => Assert.True(output.Reason is IncrementalStepRunReason.Cached or IncrementalStepRunReason.Unchanged, output.Reason.ToString()));
    }

    private static GeneratorTestResult RunGenerator(string source, string? librarySource = null)
    {
        var parseOptions = new CSharpParseOptions(LanguageVersion.Latest);
        var compilation = CreateCompilation(source, parseOptions);
        if (librarySource is not null)
        {
            using var stream = new MemoryStream();
            var emitResult = CreateCompilation(librarySource, parseOptions).WithAssemblyName("Library").Emit(stream);
            Assert.True(emitResult.Success, string.Join(Environment.NewLine, emitResult.Diagnostics));
            compilation = compilation.AddReferences(MetadataReference.CreateFromImage(stream.ToArray()));
        }

        GeneratorDriver driver = CSharpGeneratorDriver.Create([new JsExportGenerator().AsSourceGenerator()], parseOptions: parseOptions);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var outputCompilation, out var generatorDiagnostics);

        var inputTrees = compilation.SyntaxTrees.ToHashSet();
        var generatedSources = driver.GetRunResult().Results.SelectMany(result => result.GeneratedSources).Select(generated => generated.SourceText.ToString()).ToImmutableArray();
        var outputDiagnostics = outputCompilation.GetDiagnostics();
        var generatedCodeDiagnostics = outputDiagnostics
            .Where(diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning && diagnostic.Location.SourceTree is { } tree && !inputTrees.Contains(tree))
            .ToImmutableArray();
        if (!generatedCodeDiagnostics.IsEmpty)
        {
            Assert.Fail("Generated code produced diagnostics:" + Environment.NewLine + string.Join(Environment.NewLine, generatedCodeDiagnostics) + Environment.NewLine + string.Join(Environment.NewLine, generatedSources));
        }

        return new GeneratorTestResult(generatorDiagnostics, outputDiagnostics, generatedSources);
    }

    // Roslyn reuses the metadata and the assembly symbols only when the compilations share the same reference instances
    private static readonly Lazy<MetadataReference[]> References = new(() =>
    {
        var references = new List<MetadataReference>();
        var paths = new HashSet<string>(StringComparer.Ordinal);
        if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string assemblies)
        {
            paths.UnionWith(assemblies.Split(Path.PathSeparator));
        }

        paths.Add(typeof(JsEngine).Assembly.Location);
        foreach (var path in paths)
        {
            if (path.Length > 0 && File.Exists(path))
            {
                references.Add(MetadataReference.CreateFromFile(path));
            }
        }

        return references.ToArray();
    });

    private static CSharpCompilation CreateCompilation(string source, CSharpParseOptions parseOptions)
    {
        return CSharpCompilation.Create(
            assemblyName: "Meziantou.Framework.JavaScriptEngine.SourceGeneration.Tests.Input",
            syntaxTrees: [CSharpSyntaxTree.ParseText(source, parseOptions)],
            references: References.Value,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
    }

    private readonly record struct GeneratorTestResult(ImmutableArray<Diagnostic> GeneratorDiagnostics, ImmutableArray<Diagnostic> OutputDiagnostics, ImmutableArray<string> GeneratedSources);
}

public class IgnoredOverridesRoot<T>
{
    // Overridden two levels below
    public virtual string Delete(T value) => "base";

    // Overloads: only the one of the ignored override is hidden
    public virtual string Delete() => "base";

    [JsName("delete2")]
    public virtual string Delete(int value) => "base " + value.ToString(CultureInfo.InvariantCulture);

    public virtual T? Property { get; set; }

    // Ignored by the intermediate class
    public virtual string Intermediate() => "base";

    public virtual int IntermediateProperty { get; set; }

    // Ignored by the intermediate class, and exposed again by the derived class
    public virtual string Restored() => "base";

    public virtual int ReadOnly { get; set; }

    public virtual int NotRestored { get; [JsIgnore] set; }

    // Hidden by a member of the derived class that is not public
    public string Internal() => "base";
}

public abstract class IgnoredOverridesIntermediate : IgnoredOverridesRoot<string>
{
    [JsIgnore]
    public override string Intermediate() => "ignored";

    [JsIgnore]
    public override int IntermediateProperty { get; set; }

    [JsIgnore]
    public override string Restored() => "ignored";

    public override int ReadOnly { get; [JsIgnore] set; }

    // Not ignored: the scripts would see it if the generator looked for the attribute on the nearest override only
    public override string Delete() => "intermediate";

    public virtual int Count => 0;
}

[JsExport]
public sealed partial class IgnoredOverrides : IgnoredOverridesIntermediate
{
    [JsIgnore]
    public override string Delete(string value) => "ignored";

    [JsIgnore]
    public override string Delete() => "ignored";

    [JsIgnore]
    public override string? Property { get; set; }

    public override string Intermediate() => "derived";

    [JsName("restored")]
    public override string Restored() => "restored";

    public override int ReadOnly { get; set; }

    [JsName("notRestored")]
    public override int NotRestored { get; set; }

    [JsIgnore]
    internal new string Internal() => "ignored";
}

public class IgnoredOverridesExportedRoot
{
    public virtual string Delete() => "base";

    public string Visible() => "visible";
}

[JsExport]
public partial class IgnoredOverridesExportedIntermediate : IgnoredOverridesExportedRoot
{
    [JsIgnore]
    public override string Delete() => "ignored";
}

[JsExport]
public sealed partial class IgnoredOverridesOfExportedIntermediate : IgnoredOverridesExportedIntermediate
{
    public override string Delete() => "derived";
}

#pragma warning disable CA1032 // Implement standard exception constructors: the scripts use a single constructor
#region JavaScriptEngine_ExportBaseClassMembersDeclaration
// The scripts see "line" and "message": the other members of Exception are not exposed
[JsExport]
public sealed partial class OrderException(string message, int line) : Exception(message)
{
    public int Line => line;

    [JsName("message")]
    public override string Message => base.Message;
}

// The scripts see the members of ObservableCollection<int> too: "items.add(1)", "items.count"
[JsExport(BaseClassMembers = JsBaseClassMembers.All)]
public sealed partial class OrderItems : ObservableCollection<int>
{
    public int Sum() => Enumerable.Sum(this);
}
#endregion

[JsExport(BaseClassMembers = JsBaseClassMembers.All)]
public sealed partial class FullException : Exception
{
}
#pragma warning restore CA1032

public class OwnMembersBase
{
    public string Inherited() => "base";

    public virtual string Overridden() => "base";

    public virtual string Renamed() => "base";
}

[JsExport(BaseClassMembers = JsBaseClassMembers.None)]
public sealed partial class OwnMembers : OwnMembersBase
{
    public string Own() => "own";

    public override string Overridden() => "derived";

    [JsName("renamed")]
    public override string Renamed() => "derived";
}

[JsExport]
public sealed partial class InternalConstructor
{
    public InternalConstructor()
    {
    }

    [JsConstructor]
    internal InternalConstructor(int value) => Value = value;

    public int Value { get; }
}

[JsExport]
public sealed partial class PrivateConstructor
{
    [JsConstructor]
    private PrivateConstructor(string value) => Value = value;

    public string Value { get; }
}

[JsExport]
public partial class RenamedOverridesBase
{
    [JsName("same")]
    public virtual string Same() => "base";

    [JsIgnore]
    public virtual string Hidden() => "base";
}

[JsExport]
public sealed partial class RenamedOverrides : RenamedOverridesBase
{
    [JsName("same")]
    public override string Same() => "derived";

    [JsName("shown")]
    public override string Hidden() => "derived";
}

#pragma warning disable MA0022 // Return Task.FromResult instead of returning null
[JsExport]
public sealed partial class NullableTasks
{
    public Task? None() => null;

    public Task<int>? NoneOfT() => null;

    public Task<string?>? Property => null;

    public Task NotAnnotated() => null!;

    public Task? Some() => Task.CompletedTask;

    public Task<int>? SomeOfT() => Task.FromResult(1);
}
#pragma warning restore MA0022
