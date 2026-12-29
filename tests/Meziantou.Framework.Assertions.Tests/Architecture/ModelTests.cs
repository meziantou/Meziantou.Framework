using System.Reflection;
using System.Reflection.Emit;
using Microsoft.CodeAnalysis;

namespace Meziantou.Framework.Assertions.Architecture.Tests;

public sealed class ModelTests
{
    private static List<string> Describe(TypeElement type) => [.. type.Dependencies.Select(Describe)];

    private static string Describe(Dependency dependency) =>
        $"{dependency.Kind} {dependency.Target.FullName}{(dependency.SourceMember is null ? "" : " from " + dependency.SourceMember.Name)}{(dependency.TargetMember is null ? "" : " via " + dependency.TargetMember.Name)}";

    [Fact]
    public void Declarations()
    {
        var architecture = TestCompiler.Load("""
            namespace App;
            public class Base { }
            public interface IMarker { }
            public class Tag : System.Attribute { public Tag(System.Type type) { } }
            [Tag(typeof(System.Uri))]
            public class Sample<T> : Base, IMarker where T : System.IDisposable
            {
                public System.Text.StringBuilder? Field;
                public System.Version? Property { get; set; }
                public event System.EventHandler? Changed;
                public System.Guid Method(System.TimeSpan value) => default;
            }
            """);

        var type = architecture.FindType("App.Sample`1")!;
        var dependencies = Describe(type);
        Assert.Contains("BaseType App.Base", dependencies);
        Assert.Contains("Interface App.IMarker", dependencies);
        Assert.Contains("Attribute App.Tag", dependencies);
        Assert.Contains("Attribute System.Uri", dependencies);
        Assert.Contains("GenericConstraint System.IDisposable", dependencies);
        Assert.Contains("FieldType System.Text.StringBuilder from Field", dependencies);
        Assert.Contains("PropertyType System.Version from Property", dependencies);
        Assert.Contains("EventType System.EventHandler from Changed", dependencies);
        Assert.Contains("ReturnType System.Guid from Method", dependencies);
        Assert.Contains("ParameterType System.TimeSpan from Method", dependencies);
        Assert.DoesNotContain("ReturnType System.Void from Method", dependencies);
        Assert.DoesNotContain(type.Dependencies, dependency => dependency.Target.FullName == "App.Sample`1");
    }

    [Fact]
    public void MethodBodies()
    {
        var architecture = TestCompiler.Load("""
            using System;
            using System.Collections.Generic;
            namespace App;
            public class Order { public static int Count; }
            public class Sample
            {
                public object Run(object value)
                {
                    var list = new List<Order>();
                    list.Add(new Order());
                    list.Add(new Order());
                    Order.Count++;
                    try
                    {
                        return (Uri)value;
                    }
                    catch (FormatException)
                    {
                        return typeof(Version);
                    }
                }
            }
            """);

        var dependencies = Describe(architecture.FindType("App.Sample")!);
        Assert.Contains("ObjectCreation System.Collections.Generic.List`1 from Run via .ctor", dependencies);
        Assert.Contains("ObjectCreation App.Order from Run via .ctor", dependencies);
        Assert.Contains("MethodCall System.Collections.Generic.List`1 from Run via Add", dependencies);
        Assert.Contains("MethodCall App.Order from Run via Add", dependencies);
        Assert.Contains("FieldAccess App.Order from Run via Count", dependencies);
        Assert.Contains("TypeUsage System.Uri from Run", dependencies);
        Assert.Contains("TypeUsage System.Version from Run", dependencies);
        Assert.Contains("CatchClause System.FormatException from Run", dependencies);
        Assert.Contains("LocalVariable System.Collections.Generic.List`1 from Run", dependencies);

        // Two calls to the same method give one dependency
        Assert.Single(dependencies, dependency => dependency == "MethodCall System.Collections.Generic.List`1 from Run via Add");
    }

    [Fact]
    public void MembersWithTheSameNameOfGenericTypes()
    {
        var architecture = TestCompiler.Load("""
            using System;
            using System.Collections.Generic;
            namespace App;
            public class Sample
            {
                public object Run() => new List<Version>() { new Version() };
            }
            """);

        var dependencies = architecture.FindType("App.Sample")!.Dependencies.Where(dependency => dependency.Kind == DependencyKind.ObjectCreation && dependency.Target.Name == "Version");
        Assert.Equal(["System.Collections.Generic.List`1", "System.Version"], dependencies.Select(dependency => dependency.TargetMember!.DeclaringType.FullName).ToArray());
        Assert.Throws<AssertionException>(() => Assert.Architecture.DoesNotAccessMember<Version>(architecture.Types, ".ctor"));
    }

    [Fact]
    public void CompilerGeneratedCodeBelongsToTheMember()
    {
        var architecture = TestCompiler.Load("""
            using System;
            using System.Collections.Generic;
            using System.Linq;
            using System.Threading.Tasks;
            namespace App;
            public class Sample
            {
                public int Lambda(int[] values)
                {
                    var random = new Random();
                    return values.Select(value => value + random.Next() + new Version().Major).Sum();
                }

                public void LocalFunction()
                {
                    Local();
                    static void Local() => Console.WriteLine(new Uri("https://example.com"));
                }

                public async Task Async()
                {
                    await Task.Yield();
                    _ = new System.Text.StringBuilder();
                }

                public IEnumerable<int> Iterator()
                {
                    yield return new Uri("https://example.com").Port;
                }

                public object Anonymous() => new { Name = "a" };
            }
            """);

        var sample = architecture.FindType("App.Sample")!;
        Assert.DoesNotContain(architecture.Types, type => type.Name.StartsWith("<", StringComparison.Ordinal));
        Assert.Empty(sample.NestedTypes);
        Assert.Equal(["Lambda", "LocalFunction", "Async", "Iterator", "Anonymous"], sample.Methods.Select(method => method.Name).ToArray());

        var dependencies = Describe(sample);
        Assert.Contains("ObjectCreation System.Version from Lambda via .ctor", dependencies);
        Assert.Contains("LocalVariable System.Random from Lambda", dependencies);
        Assert.Contains("ObjectCreation System.Uri from LocalFunction via .ctor", dependencies);
        Assert.Contains("ObjectCreation System.Text.StringBuilder from Async via .ctor", dependencies);
        Assert.Contains("ObjectCreation System.Uri from Iterator via .ctor", dependencies);
        Assert.DoesNotContain(sample.Dependencies, dependency => dependency.Target.Name.StartsWith("<", StringComparison.Ordinal));

        var async = sample.Methods.Single(method => method.Name == "Async");
        Assert.True(async.IsAsync);
        Assert.Equal(new SourceLocation(TestCompiler.GetSourcePath("Sample"), 21, 5), async.Location);
    }

    [Theory]
    [InlineData(OptimizationLevel.Debug)]
    [InlineData(OptimizationLevel.Release)]
    public void CompilerGeneratedCodeBelongsToTheOverload(OptimizationLevel optimizationLevel)
    {
        var architecture = TestCompiler.Load("""
            using System;
            using System.Collections.Generic;
            using System.Threading.Tasks;
            namespace App;
            public class Forbidden { public Forbidden Go() => this; }
            public class Lambdas
            {
                public Func<int> Run(int a) => () => 1;
                public Func<int> Run(int a, int b) => () => { new Forbidden().Go(); return 2; };
            }
            public class Closures
            {
                public Func<int> Run(int a) => () => a;
                public Func<int> Run(int a, int b) => () => { new Forbidden().Go(); return a + b; };
            }
            public class NestedClosures
            {
                public Func<Func<int>> Run(int a) => () => () => a;
                public Func<Func<int>> Run(int a, int b) => () => { var c = a; return () => { new Forbidden().Go(); return b + c; }; };
            }
            public class LocalFunctions
            {
                public int Run(int a) { return Local(); static int Local() => 1; }
                public int Run(int a, int b) { return Local(); static int Local() { new Forbidden().Go(); return 2; } }
            }
            public class CapturingLocalFunctions
            {
                public int Run(int a) { return Local(); int Local() => a; }
                public int Run(int a, int b) { return Local(); int Local() { new Forbidden().Go(); return a + b; } }
            }
            public class AsyncMethods
            {
                public async Task Run(int a) => await Task.Yield();
                public async Task Run(int a, int b) { await Task.Yield(); new Forbidden().Go(); }
            }
            public class AsyncLambdas
            {
                public Func<Task> Run(int a) => async () => await Task.Yield();
                public Func<Task> Run(int a, int b) => async () => { await Task.Yield(); new Forbidden().Go(); };
            }
            public class LambdasInAsyncMethods
            {
                public async Task<Func<int>> Run(int a) { await Task.Yield(); return () => 1; }
                public async Task<Func<int>> Run(int a, int b) { await Task.Yield(); return () => { new Forbidden().Go(); return b; }; }
            }
            public class Iterators
            {
                public IEnumerable<int> Run(int a) { yield return a; }
                public IEnumerable<int> Run(int a, int b) { new Forbidden().Go(); yield return b; }
            }
            public class AsyncIterators
            {
                public async IAsyncEnumerable<int> Run(int a) { await Task.Yield(); yield return a; }
                public async IAsyncEnumerable<int> Run(int a, int b) { await Task.Yield(); new Forbidden().Go(); yield return b; }
            }
            public class Generics<T>
            {
                public Func<int> Run<U>(int a) => () => 1;
                public Func<int> Run<U>(int a, int b)
                {
                    return () => Local();
                    static int Local() { new Forbidden().Go(); return typeof(U).Name.Length; }
                }
            }
            public class Indexers
            {
                public Func<int> this[int a] => () => 1;
                public Func<int> this[int a, int b] => () => { new Forbidden().Go(); return 2; };
            }
            public class Constructors
            {
                public Func<int> F;
                public Constructors(int a) { F = () => 1; }
                public Constructors(int a, int b) { F = () => { new Forbidden().Go(); return 2; }; }
            }
            """, optimizationLevel);

        foreach (var type in architecture.Types.Where(type => type.Name is not "Forbidden"))
        {
            IReadOnlyList<MemberElement> members = type.Name switch
            {
                "Indexers" => type.Properties,
                "Constructors" => type.Constructors,
                _ => type.Methods,
            };

            Assert.HasCount(2, members, message: type.Name);
            var owners = type.Dependencies.Where(dependency => dependency.Target.Name == "Forbidden").Select(dependency => dependency.SourceMember).Distinct().ToList();
            Assert.Same(members[1], Assert.Single(owners, message: type.Name), message: type.Name);
        }

        // The accessor has the code of its lambdas too
        var indexers = architecture.FindType("App.Indexers")!.Properties;
        Assert.DoesNotContain(indexers[0].Getter!.Dependencies, dependency => dependency.Target.Name == "Forbidden");
        Assert.Contains(indexers[1].Getter!.Dependencies, dependency => dependency.Target.Name == "Forbidden");
    }

    [Theory]
    [InlineData(OptimizationLevel.Debug)]
    [InlineData(OptimizationLevel.Release)]
    public void LocationOfAnAsyncOverload(OptimizationLevel optimizationLevel)
    {
        var architecture = TestCompiler.Load("""
            using System.Threading.Tasks;
            namespace App;
            public class Sample
            {
                public async Task Run(int a) =>
                    await Task.Yield();

                public async Task Run(int a, int b) =>
                    await Task.Yield();
            }
            """, optimizationLevel);

        Assert.Equal([6, 9], architecture.FindType("App.Sample")!.Methods.Select(method => method.Location!.Value.Line).ToArray());
    }

    [Fact]
    public void GeneratedCodeSharedByMembersBelongsToEachOfThem()
    {
        var architecture = TestCompiler.Load("""
            using System;
            namespace App;
            public class Base { protected virtual Version Get() => new(); }
            public class Sample : Base
            {
                private Func<Uri> _factory = () => new Uri("https://example.com");
                public Sample() { }
                public Sample(int value) { }
                public Func<Version> A() => () => base.Get();
                public Func<Version> B() => () => base.Get();
            }
            """);

        // The lambda of a field initializer runs in all the constructors, and the compiler generates one method for all the calls to a base method
        var sample = architecture.FindType("App.Sample")!;
        foreach (var constructor in sample.Constructors)
        {
            Assert.Contains("ObjectCreation System.Uri from .ctor via .ctor", constructor.Dependencies.Select(Describe));
        }

        foreach (var method in sample.Methods)
        {
            Assert.Contains($"MethodCall App.Base from {method.Name} via Get", method.Dependencies.Select(Describe));
        }
    }

    [Fact]
    public void UnusedLocalFunctionOfAnOverloadBelongsToTheType()
    {
        var architecture = TestCompiler.Load("""
            #pragma warning disable CS8321
            namespace App;
            public class Sample
            {
                public void Run(int a) { }
                public void Run(int a, int b) { static object Local() => new System.Uri("https://example.com"); }
                public void Single() { static object Local() => new System.Version(); }
            }
            """);

        var dependencies = Describe(architecture.FindType("App.Sample")!);
        Assert.Contains("ObjectCreation System.Uri via .ctor", dependencies);
        Assert.Contains("ObjectCreation System.Version from Single via .ctor", dependencies);
    }

    [Fact]
    public void Locations()
    {
        var architecture = TestCompiler.Load("""
            namespace App;
            public class Sample
            {
                public void Run()
                {
                    var value = 1;
                    System.Console.WriteLine(value);
                }
            }
            """);

        var dependency = architecture.FindType("App.Sample")!.Dependencies.Single(dependency => dependency.Target.FullName == "System.Console");
        Assert.Equal(new SourceLocation(TestCompiler.GetSourcePath("Sample"), 7, 9), dependency.Location);
        Assert.Equal("App.Sample.Run calls System.Console.WriteLine (/src/Sample.cs:7:9)", dependency.ToString());
    }

    [Fact]
    public void Kinds()
    {
        var architecture = TestCompiler.Load("""
            namespace App;
            public sealed record class RecordClass(int Value);
            public record struct RecordStruct(int Value);
            public struct Struct;
            public enum Enum { A }
            public delegate void Delegate();
            public interface IInterface;
            public abstract class AbstractClass;
            public static class StaticClass;
            internal sealed class InternalClass
            {
                public required string Required { get; init; }
                private protected int Field;
            }
            """);

        static TypeElement Get(ArchitectureModel architecture, string name) => architecture.FindType("App." + name)!;
        Assert.Equal(TypeElementKind.Class, Get(architecture, "RecordClass").Kind);
        Assert.True(Get(architecture, "RecordClass").IsRecord);
        Assert.True(Get(architecture, "RecordClass").IsSealed);
        Assert.Equal(TypeElementKind.Struct, Get(architecture, "RecordStruct").Kind);
        Assert.True(Get(architecture, "RecordStruct").IsRecord);
        Assert.False(Get(architecture, "Struct").IsRecord);
        Assert.Equal(TypeElementKind.Enum, Get(architecture, "Enum").Kind);
        Assert.Equal(TypeElementKind.Delegate, Get(architecture, "Delegate").Kind);
        Assert.Equal(TypeElementKind.Interface, Get(architecture, "IInterface").Kind);
        Assert.False(Get(architecture, "IInterface").IsAbstract);
        Assert.True(Get(architecture, "AbstractClass").IsAbstract);
        Assert.True(Get(architecture, "StaticClass").IsStatic);
        Assert.False(Get(architecture, "StaticClass").IsAbstract);
        Assert.False(Get(architecture, "StaticClass").IsSealed);

        var internalClass = Get(architecture, "InternalClass");
        Assert.Equal(ElementAccessibility.Internal, internalClass.Accessibility);
        var property = Assert.Single(internalClass.Properties);
        Assert.True(property.IsRequired);
        Assert.True(property.IsInitOnly);
        Assert.Equal("System.String", property.Type.FullName);
        var field = Assert.Single(internalClass.Fields);
        Assert.Equal(ElementAccessibility.PrivateProtected, field.Accessibility);
    }

    [Fact]
    public void Names()
    {
        var architecture = TestCompiler.Load("""
            namespace App.Data;
            public class Repository<TEntity>
            {
                public class Page { }
            }
            """);

        var repository = architecture.FindType("App.Data.Repository`1")!;
        Assert.Equal("Repository", repository.Name);
        Assert.Equal("Repository`1", repository.MetadataName);
        Assert.Equal("App.Data", repository.Namespace);
        Assert.Equal("App.Data.Repository<TEntity>", repository.ToString());

        var page = Assert.Single(repository.NestedTypes);
        Assert.Equal("App.Data.Repository`1+Page", page.FullName);
        Assert.Equal("App.Data", page.Namespace);
        Assert.Same(repository, page.DeclaringType);
        Assert.True(page.IsNested);
        Assert.Same(page, architecture.FindType("App.Data.Repository`1+Page"));
    }

    [Fact]
    public void HierarchyAcrossAssemblies()
    {
        var library = TestCompiler.Compile("Library", """
            namespace Library;
            public interface IEntity { }
            public abstract class Entity : IEntity { }
            """);
        var application = TestCompiler.Compile("Application", """
            namespace Application;
            public class Order : Library.Entity { }
            public class Orders : System.Collections.ObjectModel.Collection<Order> { }
            """, library);

        var architecture = ArchitectureModel.FromBytes(library, application);
        var order = architecture.FindType("Application.Order")!;
        Assert.True(order.InheritsFrom("Library.Entity"));
        Assert.True(order.Implements("Library.IEntity"));
        Assert.True(order.IsAssignableTo("Library.IEntity"));
        Assert.Same(architecture.FindType("Library.Entity"), order.BaseType!.Definition);

        // The base types of the framework are read from the assemblies of the running framework, following the type forwarders
        var orders = architecture.FindType("Application.Orders")!;
        Assert.True(orders.InheritsFrom(typeof(System.Collections.ObjectModel.Collection<>)));
        Assert.True(orders.Implements(typeof(IList<>)));
        Assert.True(orders.Implements(typeof(System.Collections.IEnumerable)));
        Assert.False(orders.Implements(typeof(IDisposable)));
        Assert.Equal("System.Collections.ObjectModel.Collection<Application.Order>", orders.BaseType!.ToString());
    }

    [Fact]
    public void Attributes()
    {
        var architecture = TestCompiler.Load("""
            using System;
            namespace App;
            public class InfoAttribute(Type type, AttributeTargets targets, params int[] values) : Attribute
            {
                public string? Name { get; set; }
            }
            [Info(typeof(Uri), AttributeTargets.Class, 1, 2, Name = "n")]
            public class Sample { }
            """);

        var attribute = Assert.Single(architecture.FindType("App.Sample")!.Attributes);
        Assert.Equal("App.InfoAttribute", attribute.Type.FullName);
        Assert.Equal("System.Uri", Assert.IsType<TypeReference>(attribute.ConstructorArguments[0]).FullName);
        Assert.Equal((int)AttributeTargets.Class, attribute.ConstructorArguments[1]);
        var values = (IReadOnlyList<object?>)attribute.ConstructorArguments[2]!;
        Assert.Equal([1, 2], values.Cast<int>().ToArray());
        Assert.Equal("n", attribute.NamedArguments["Name"]);
    }

    [Fact]
    public void AttributesOfGenericParametersAndBackingFields()
    {
        var architecture = TestCompiler.Load("""
            using System;
            namespace App;
            [AttributeUsage(AttributeTargets.All)]
            public class ForbiddenAttribute(Type? type = null) : Attribute { public Type? Type => type; }
            public class Repository<[Forbidden(typeof(Uri))] T>;
            public class Sample
            {
                public void Run<[Forbidden] T>() { }
                [field: Forbidden(typeof(Version))]
                public int Value { get; set; }
            }
            """);

        var repository = Describe(architecture.FindType("App.Repository`1")!);
        Assert.Contains("Attribute App.ForbiddenAttribute", repository);
        Assert.Contains("Attribute System.Uri", repository);

        var dependencies = Describe(architecture.FindType("App.Sample")!);
        Assert.Contains("Attribute App.ForbiddenAttribute from Run", dependencies);
        Assert.Contains("Attribute App.ForbiddenAttribute from Value", dependencies);
        Assert.Contains("Attribute System.Version from Value", dependencies);
        Assert.DoesNotContain(dependencies, dependency => dependency.Contains("CompilerGenerated", StringComparison.Ordinal) || dependency.Contains("DebuggerBrowsable", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("sbyte", TypeCode.Byte)]
    [InlineData("byte", TypeCode.Byte)]
    [InlineData("short", TypeCode.Int16)]
    [InlineData("ushort", TypeCode.Int16)]
    [InlineData("int", TypeCode.Int32)]
    [InlineData("uint", TypeCode.Int32)]
    [InlineData("long", TypeCode.Int64)]
    [InlineData("ulong", TypeCode.Int64)]
    public void AttributesWithAnEnumOfAMissingAssembly(string underlyingType, TypeCode expectedTypeCode)
    {
        var missing = TestCompiler.Compile("Missing", $$"""
            namespace Missing;
            public enum Mode : {{underlyingType}} { A = 1, B = 2 }
            """);
        var sample = TestCompiler.Compile("Sample", """
            using System;
            using Missing;
            namespace App;
            public class HandlerAttribute : Attribute
            {
                public HandlerAttribute(Mode mode, Type type) { }
                public HandlerAttribute(Type type, params Mode[] modes) { }
                public HandlerAttribute(object value, Type type) { }
                public Mode Mode { get; set; }
                public Type? Other { get; set; }
            }
            [Handler(Mode.A, typeof(Uri))]
            public class Argument;
            [Handler(typeof(Uri), Mode.A, Mode.B)]
            public class Array;
            [Handler((object)Mode.B, typeof(Uri))]
            public class Boxed;
            [Handler(Mode.A, typeof(Version), Mode = Mode.B, Other = typeof(Uri))]
            public class Named;
            """, missing);

        var architecture = ArchitectureModel.FromBytes(sample);
        foreach (var name in new[] { "Argument", "Array", "Boxed", "Named" })
        {
            Assert.Contains("Attribute System.Uri", Describe(architecture.FindType("App." + name)!), message: name);
        }

        var attribute = Assert.Single(architecture.FindType("App.Named")!.Attributes);
        Assert.Equal(expectedTypeCode, Type.GetTypeCode(attribute.ConstructorArguments[0]!.GetType()));
        Assert.Equal(1, Convert.ToInt32(attribute.ConstructorArguments[0], System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(2, Convert.ToInt32(attribute.NamedArguments["Mode"], System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void AttributesWithSeveralEnumsOfAMissingAssembly()
    {
        var missing = TestCompiler.Compile("Missing", """
            namespace Missing;
            public enum Small : byte { A = 1 }
            public enum Regular { A = 1 }
            """);
        var sample = TestCompiler.Compile("Sample", """
            using System;
            using Missing;
            namespace App;
            public class HandlerAttribute : Attribute
            {
                public HandlerAttribute(Regular regular, Small small, Type type) { }
                public HandlerAttribute(Regular regular, Type type, Small small) { }
            }
            [Handler(Regular.A, Small.A, typeof(Uri))]
            public class Ambiguous;
            [Handler(Regular.A, typeof(Uri), Small.A)]
            public class Unambiguous;
            """, missing);

        // The two enums use 5 bytes, and nothing says which one uses 1 byte
        var architecture = ArchitectureModel.FromBytes(sample);
        var attribute = Assert.Single(architecture.FindType("App.Ambiguous")!.Attributes);
        Assert.Equal("App.HandlerAttribute", attribute.Type.FullName);
        Assert.Empty(attribute.ConstructorArguments);

        attribute = Assert.Single(architecture.FindType("App.Unambiguous")!.Attributes);
        Assert.Equal([1, "System.Uri", (byte)1], attribute.ConstructorArguments.Select(value => value is TypeReference type ? type.FullName : value).ToArray());
    }

    [Fact]
    public void AttributeTypeNameWithALargeArity()
    {
        // The arity is written as commas in the display name. No type has more than 65,535 generic parameters: the number is a part of the name
        var sample = ReplaceText(CompileAttribute("[Info(typeof(LongTypeName0123456))]"), "\u0017App.LongTypeName0123456", "\u0017App.LongType`1424949531");
        var attribute = Assert.Single(ArchitectureModel.FromBytes(sample).FindType("App.Sample")!.Attributes);
        Assert.Equal("App.LongType", Assert.Single(attribute.ConstructorArguments)?.ToString());
    }

    [Fact]
    public void AttributeNamedArgumentKindIsACompressedInteger()
    {
        // 0x53 (a field), a string (0x0E), and the name of the field. The kind can be written on two bytes: 0x80 0x53
        var sample = ReplaceText(CompileAttribute("[Info(null, Names = \"v\")]"), "\u0053\u000E\u0005Names", "\u0080\u0053\u000E\u0004Name");
        var attribute = Assert.Single(ArchitectureModel.FromBytes(sample).FindType("App.Sample")!.Attributes);
        Assert.Equal("v", attribute.NamedArguments["Name"]);
    }

    private static byte[] CompileAttribute(string attribute) => TestCompiler.Compile("Sample", $$"""
        using System;
        namespace App;
        public class LongTypeName0123456;
        public class InfoAttribute(Type? type) : Attribute
        {
            public string? Names;
        }
        {{attribute}}
        public class Sample { }
        """);

    // Replaces bytes of the assembly with as many others, one byte per character
    private static byte[] ReplaceText(byte[] assembly, string oldText, string newText)
    {
        var (oldBytes, newBytes) = (Encoding.Latin1.GetBytes(oldText), Encoding.Latin1.GetBytes(newText));
        Assert.HasCount(oldBytes.Length, newBytes);
        var index = assembly.AsSpan().IndexOf(oldBytes);
        Assert.True(index >= 0);
        newBytes.CopyTo(assembly, index);
        return assembly;
    }

    [Fact]
    public void AttributeValues()
    {
        var architecture = TestCompiler.Load("""
            using System;
            using System.Collections.Generic;
            namespace App;
            public enum Mode : byte { A = 1, B = 2 }
            public class ValuesAttribute(bool a, char b, sbyte c, byte d, short e, ushort f, int g, uint h, long i, ulong j, float k, double l, string? m, object? n, params object?[]? o) : Attribute
            {
                public Mode[]? Modes;
                public Type?[]? Types { get; set; }
                public object? Value { get; set; }
            }
            [AttributeUsage(AttributeTargets.All, AllowMultiple = true)]
            public class GenericAttribute<T>(T value) : Attribute { public T[]? Values { get; set; } }
            [Values(true, 'b', -1, 2, -3, 4, -5, 6, -7, 8, 9.5f, 10.5, null, Mode.B, "text", null, typeof(List<int>), 1, new object[] { "x", new[] { 1L } }, Modes = new[] { Mode.A, Mode.B }, Types = new[] { typeof(Uri), null }, Value = new[] { "a" })]
            [Generic<Mode>(Mode.B, Values = new[] { Mode.A })]
            [Generic<string>("text")]
            public class Sample { }
            [Values(true, 'b', -1, 2, -3, 4, -5, 6, -7, 8, 9.5f, 10.5, "", null, null)]
            public class NullArray { }
            """);

        var attributes = architecture.FindType("App.Sample")!.Attributes;
        Assert.Equal([true, 'b', (sbyte)-1, (byte)2, (short)-3, (ushort)4, -5, 6u, -7L, 8UL, 9.5f, 10.5, null, (byte)2], attributes[0].ConstructorArguments.Take(14).ToArray());
        var array = (IReadOnlyList<object?>)attributes[0].ConstructorArguments[14]!;
        Assert.Equal(["text", null, "System.Collections.Generic.List<System.Int32>", 1], array.Take(4).Select(value => value is TypeReference type ? type.ToString() : value).ToArray());
        var nestedArray = (IReadOnlyList<object?>)array[4]!;
        Assert.Equal("x", nestedArray[0]);
        Assert.Equal([1L], ((IReadOnlyList<object?>)nestedArray[1]!).ToArray());
        Assert.Equal([(byte)1, (byte)2], ((IReadOnlyList<object?>)attributes[0].NamedArguments["Modes"]!).ToArray());
        Assert.Equal(["System.Uri", null], ((IReadOnlyList<object?>)attributes[0].NamedArguments["Types"]!).Select(value => value?.ToString()).ToArray());
        Assert.Equal(["a"], ((IReadOnlyList<object?>)attributes[0].NamedArguments["Value"]!).ToArray());

        Assert.Equal([(byte)2], attributes[1].ConstructorArguments.ToArray());
        Assert.Equal([(byte)1], ((IReadOnlyList<object?>)attributes[1].NamedArguments["Values"]!).ToArray());
        Assert.Equal(["text"], attributes[2].ConstructorArguments.ToArray());

        var nullArray = Assert.Single(architecture.FindType("App.NullArray")!.Attributes);
        Assert.Equal(["", null, null], nullArray.ConstructorArguments.Skip(12).ToArray());
    }

    [Fact]
    public void ExtensionBlocksAndFileLocalTypes()
    {
        var architecture = TestCompiler.Load("""
            namespace App;
            public static class Extensions
            {
                extension(string value)
                {
                    public System.Uri ToUri() => new(value);
                }
            }
            file sealed class Helper
            {
                public static System.Version Create() => new();
            }
            """);

        Assert.Equal(["App.Extensions", architecture.Types.Single(type => type.Name.Contains("Helper", StringComparison.Ordinal)).FullName], architecture.Types.Select(type => type.FullName).ToArray());
        var extensions = architecture.FindType("App.Extensions")!;
        Assert.Contains("ObjectCreation System.Uri from ToUri via .ctor", Describe(extensions));
    }

    [Fact]
    public void Signatures()
    {
        var architecture = TestCompiler.Load("""
            namespace App;
            public unsafe class Sample
            {
                public System.Uri[,]? Array;
                public System.Guid* Pointer;
                public delegate*<System.Version, void> FunctionPointer;
                public ref System.TimeSpan Reference(ref System.TimeSpan value) => ref value;
            }
            """);

        var sample = architecture.FindType("App.Sample")!;
        var array = sample.Fields.Single(field => field.Name == "Array").Type;
        Assert.Equal(TypeReferenceKind.Array, array.Kind);
        Assert.Equal(2, array.ArrayRank);
        Assert.Equal("System.Uri[,]", array.ToString());
        Assert.Equal(TypeReferenceKind.UnmanagedPointer, sample.Fields.Single(field => field.Name == "Pointer").Type.Kind);
        Assert.Equal(TypeReferenceKind.FunctionPointer, sample.Fields.Single(field => field.Name == "FunctionPointer").Type.Kind);
        Assert.Equal(TypeReferenceKind.ByReference, sample.Methods.Single().ReturnType.Kind);

        var dependencies = Describe(sample);
        Assert.Contains("FieldType System.Uri from Array", dependencies);
        Assert.Contains("FieldType System.Guid from Pointer", dependencies);
        Assert.Contains("FieldType System.Version from FunctionPointer", dependencies);
        Assert.Contains("ReturnType System.TimeSpan from Reference", dependencies);
    }

    [Fact]
    public void LoadFromFile()
    {
        var architecture = ArchitectureModel.FromAssemblyContaining<ModelTests>();
        var assembly = Assert.Single(architecture.Assemblies);
        Assert.Equal(typeof(ModelTests).Assembly.Location, assembly.FilePath);
        Assert.Same(architecture.GetTypeElement(typeof(ModelTests)), architecture.FindType(typeof(ModelTests).FullName!));

        // The PDB next to the assembly gives the locations
        var method = architecture.GetTypeElement(typeof(ModelTests)).Methods.Single(method => method.Name == nameof(LoadFromFile));
        Assert.EndsWith("ModelTests.cs", method.Location?.FilePath);
    }

    [Fact]
    public void LoadAssemblyWithoutFile()
    {
        var assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("Dynamic"), AssemblyBuilderAccess.Run);
        Assert.Throws<ArgumentException>("assemblies", () => ArchitectureModel.FromAssemblies(assembly));
    }

    [Fact]
    public void LoadAssemblyTwice()
    {
        var architecture = ArchitectureModel.FromAssemblies(typeof(ModelTests).Assembly, typeof(ModelTests).Assembly);
        Assert.Single(architecture.Assemblies);
    }

    [Fact]
    public void LoadAssembliesWithTheSameName()
    {
        static byte[] CompileSame(string typeName) => TestCompiler.Compile("Same", $$"""
            namespace App;
            public class ListAttribute(System.Type type) : System.Attribute { public System.Type Type => type; }
            public class Common;
            [List(typeof(Common))]
            public class {{typeName}} { public Common? Value; }
            """);

        var first = CompileSame("First");
        var second = CompileSame("Second");
        var architecture = ArchitectureModel.FromBytes(first, second, first);
        Assert.HasCount(2, architecture.Assemblies);

        // The module identifies the assembly of a Type
        Assert.Same(architecture.Assemblies[0], architecture.GetTypeElement(Assembly.Load(first).GetType("App.Common")!).Assembly);
        Assert.Same(architecture.Assemblies[1], architecture.GetTypeElement(Assembly.Load(second).GetType("App.Common")!).Assembly);

        // Each assembly uses its own types
        foreach (var (assembly, typeName) in architecture.Assemblies.Zip(["App.First", "App.Second"]))
        {
            var type = architecture.FindType(typeName)!;
            Assert.Same(assembly, type.Assembly);
            var common = assembly.Types.Single(type => type.Name == "Common");
            Assert.Same(common, Assert.Single(type.Fields).Type.Definition);
            Assert.Same(common, Assert.IsType<TypeReference>(Assert.Single(type.Attributes).ConstructorArguments[0]).Definition);
        }
    }

    [Fact]
    public void ReferencesToAssembliesWithTheSameName()
    {
        static byte[] CompileLibrary(string version, string interfaceName) => TestCompiler.Compile("Library", $$"""
            [assembly: System.Reflection.AssemblyVersion("{{version}}")]
            namespace Library;
            public interface {{interfaceName}};
            public class Entity : {{interfaceName}};
            """);

        static void AssertBaseType(ArchitectureModel architecture, string typeName, string interfaceName, int assemblyIndex)
        {
            var type = architecture.FindType(typeName)!;
            Assert.True(type.Implements(interfaceName));
            Assert.Same(architecture.Assemblies[assemblyIndex], type.BaseType!.Definition!.Assembly);
        }

        var library1 = CompileLibrary("1.0.0.0", "IFirst");
        var library2 = CompileLibrary("2.0.0.0", "ISecond");
        var otherLibrary1 = CompileLibrary("1.0.0.0", "IThird");
        var application1 = TestCompiler.Compile("Application1", "public class A : Library.Entity;", library1);
        var application2 = TestCompiler.Compile("Application2", "public class B : Library.Entity;", library2);

        // The version of the reference selects the assembly
        var architecture = ArchitectureModel.FromBytes(library1, library2, application1, application2);
        AssertBaseType(architecture, "A", "Library.IFirst", assemblyIndex: 0);
        AssertBaseType(architecture, "B", "Library.ISecond", assemblyIndex: 1);

        var directory = Directory.CreateTempSubdirectory("architecture");
        try
        {
            string[] paths = [Write("a/Library.dll", library1), Write("a/Application1.dll", application1), Write("b/Library.dll", otherLibrary1), Write("b/Application2.dll", application2)];

            // The assembly next to the one that references it comes first, as at run time
            architecture = ArchitectureModel.FromFiles(paths);
            AssertBaseType(architecture, "A", "Library.IFirst", assemblyIndex: 0);
            AssertBaseType(architecture, "B", "Library.IThird", assemblyIndex: 2);

            // Neither the version nor the folder selects the assembly
            var application = Write("Application1.dll", application1);
            var exception = Assert.Throws<ArgumentException>(() => ArchitectureModel.FromFiles(paths[0], paths[2], application));
            Assert.Contains(paths[0], exception.Message);
            Assert.Contains(paths[2], exception.Message);
            Assert.Contains("Library.Entity", exception.Message);

            // Both are loaded when no assembly uses them
            Assert.HasCount(2, ArchitectureModel.FromFiles(paths[0], paths[2]).Assemblies);
        }
        finally
        {
            directory.Delete(recursive: true);
        }

        string Write(string relativePath, byte[] content)
        {
            var path = Path.GetFullPath(Path.Combine(directory.FullName, relativePath));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, content);
            return path;
        }
    }

    [Fact]
    public void GetTypeElementThrowsForUnknownType()
    {
        var architecture = TestCompiler.Load("namespace App; public class Sample;");
        Assert.Null(architecture.FindType(typeof(Uri)));
        Assert.Throws<ArgumentException>("type", () => architecture.GetTypeElement(typeof(Uri)));
    }
}
