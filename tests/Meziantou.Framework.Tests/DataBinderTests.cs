using System.Runtime.CompilerServices;

namespace Meziantou.Framework.Tests;

public sealed class DataBinderTests
{
    [Fact]
    public void Documentation_Eval()
    {
        #region DataBinder_Eval
        var order = new
        {
            Number = 42,
            Customer = new { Name = "Ada" },
            Lines = new[] { "Keyboard", "Mouse" },
            Settings = new Dictionary<string, string>(StringComparer.Ordinal) { ["theme"] = "dark" },
        };

        // Properties are separated by dots, and names are case-insensitive
        Assert.Equal("Ada", DataBinder.Eval(order, "Customer.Name"));
        Assert.Equal("Ada", DataBinder.Eval(order, "customer.name"));

        // Indexes use [] or (): a number for arrays and lists, a quoted string for other indexers
        Assert.Equal("Mouse", DataBinder.Eval(order, "Lines[1]"));
        Assert.Equal("dark", DataBinder.Eval(order, "Settings['theme']"));

        // The overload with a format applies a composite format string to the value
        Assert.Equal("Order #42", DataBinder.Eval(order, "Number", "Order #{0}"));
        #endregion
    }

    [Fact]
    public void BasicExpression()
    {
        var obj = new { A = "test" };
        var actual = DataBinder.Eval(obj, "A");
        Assert.Equal("test", actual);
    }

    [Fact]
    public void NestedExpression()
    {
        var obj = new { A = new { B = new[] { "a", "b", "c" } } };
        var actual = DataBinder.Eval(obj, "A.B[1]");
        Assert.Equal("b", actual);
    }

    [Fact]
    public void MissingProperty()
    {
        var obj = new { A = "test" };
        Assert.Throws<ArgumentException>(() => DataBinder.Eval(obj, "B"));
    }

    [Fact]
    public void NonIndexableObjectg()
    {
        var obj = new { A = 0 };
        Assert.Throws<ArgumentException>(() => DataBinder.Eval(obj, "A[0]"));
    }

    [Fact]
    public void QuotedIndexContainingDotsAndBrackets()
    {
        var obj = new
        {
            Items = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["a.b"] = "dot",
                ["a]b"] = "bracket",
                ["x"] = "quote",
            },
        };

        Assert.Equal("dot", DataBinder.Eval(obj, "Items[\"a.b\"]"));
        Assert.Equal("dot", DataBinder.Eval(obj, "Items['a.b']"));
        Assert.Equal("bracket", DataBinder.Eval(obj, "Items[\"a]b\"]"));
        Assert.Equal(3, DataBinder.Eval(obj, "Items[\"a.b\"].Length"));
        Assert.Equal("quote", DataBinder.Eval(obj, "Items[ 'x' ]"));
    }

    [Theory]
    [InlineData("Items[\"]")]
    [InlineData("Items[']")]
    [InlineData("Items[\"a]")]
    public void UnterminatedQuotedIndex(string expression)
    {
        var obj = new { Items = new Dictionary<string, string>(StringComparer.Ordinal) };
        Assert.Throws<ArgumentException>(() => DataBinder.Eval(obj, expression));
    }

    [Fact]
    public void IndexContainingDot()
    {
        var obj = new { Items = new Dictionary<string, int>(StringComparer.Ordinal) { ["1.5"] = 2 } };
        Assert.Equal(2, DataBinder.Eval(obj, "Items[1.5]"));
    }

    [Fact]
    public void SeveralIndexes()
    {
        var obj = new
        {
            Matrix = new int[][] { [1, 2], [3, 4] },
            Items = new Dictionary<string, Dictionary<string, int[]>>(StringComparer.Ordinal)
            {
                ["a[0]"] = new(StringComparer.Ordinal) { ["b.c"] = [5, 6] },
            },
        };

        Assert.Equal(2, DataBinder.Eval(obj, "Matrix[0][1]"));
        Assert.Equal(3, DataBinder.Eval(obj, "Matrix(1)[0]"));
        Assert.Equal(2, DataBinder.Eval(obj, "Matrix[0].Length"));
        Assert.Equal(6, DataBinder.Eval(obj, "Items['a[0]'][\"b.c\"][1]"));
        Assert.Equal(4, DataBinder.Eval(obj.Matrix, "[1][1]"));
    }

    [Theory]
    [InlineData("Matrix[0]abc")]
    [InlineData("Matrix[0]abc.Length")]
    [InlineData("Matrix[0][1]x")]
    [InlineData("Matrix[0][")]
    [InlineData("Matrix[0][]")]
    [InlineData("Matrix[0]]")]
    public void TextAfterAnIndex(string expression)
    {
        var obj = new { Matrix = new int[][] { [1, 2], [3, 4] } };
        Assert.Throws<ArgumentException>(() => DataBinder.Eval(obj, expression));
    }

    [Fact]
    public void DoesNotPreventAssemblyUnloading()
    {
        var weakReference = EvalTypeOfCollectibleAssembly();
        for (var i = 0; i < 10 && weakReference.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.False(weakReference.IsAlive);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference EvalTypeOfCollectibleAssembly()
    {
        var assemblyBuilder = System.Reflection.Emit.AssemblyBuilder.DefineDynamicAssembly(new System.Reflection.AssemblyName("DataBinderCollectible"), System.Reflection.Emit.AssemblyBuilderAccess.RunAndCollect);
        var moduleBuilder = assemblyBuilder.DefineDynamicModule("DataBinderCollectible");
        var typeBuilder = moduleBuilder.DefineType("CollectibleType", System.Reflection.TypeAttributes.Public);
        var getter = typeBuilder.DefineMethod("get_Value", System.Reflection.MethodAttributes.Public | System.Reflection.MethodAttributes.SpecialName, typeof(int), []);
        var il = getter.GetILGenerator();
        il.Emit(System.Reflection.Emit.OpCodes.Ldc_I4, 42);
        il.Emit(System.Reflection.Emit.OpCodes.Ret);
        typeBuilder.DefineProperty("Value", System.Reflection.PropertyAttributes.None, typeof(int), []).SetGetMethod(getter);
        var type = typeBuilder.CreateType();

        Assert.Equal(42, DataBinder.Eval(Activator.CreateInstance(type), "Value"));

        return new WeakReference(type);
    }
}
