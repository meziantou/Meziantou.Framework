using System.Linq.Expressions;
using System.Reflection;

[assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Meziantou.Framework.FastEnumGenerator.InterceptorTests.InterceptedAccess))]
[assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Meziantou.Framework.FastEnumGenerator.InterceptorTests.InterceptedColor))]
[assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Meziantou.Framework.FastEnumGenerator.InterceptorTests.InterceptedPermission))]

namespace Meziantou.Framework.FastEnumGenerator.InterceptorTests;

public sealed class FastEnumInterceptorTests
{
    // The BCL oracle must be reached reflectively: a direct call would itself be intercepted.
    private static object? InvokeEnum(string name, Type[] signature, object?[] arguments)
    {
        var method = typeof(Enum).GetMethod(name, BindingFlags.Public | BindingFlags.Static, binder: null, signature, modifiers: null)
            ?? throw new InvalidOperationException($"System.Enum.{name} was not found.");
        return method.Invoke(obj: null, parameters: arguments);
    }

    [Fact]
    public void Documentation_InterceptedCalls()
    {
        #region FastEnum_InterceptedCalls
        // Plain System.Enum calls: with interceptors enabled, they run the generated code
        Assert.Equal("Bravo", InterceptedColor.Bravo.ToString());
        Assert.Equal("Alpha", Enum.GetName(InterceptedColor.Alpha));
        Assert.True(Enum.IsDefined(InterceptedColor.Charlie));
        Assert.Equal(["Alpha", "Bravo", "Charlie"], Enum.GetNames<InterceptedColor>());
        Assert.Equal(InterceptedColor.Charlie, Enum.Parse<InterceptedColor>("charlie", ignoreCase: true));
        Assert.True(Enum.TryParse("Alpha", ignoreCase: false, out InterceptedColor color));
        Assert.Equal(InterceptedColor.Alpha, color);
        #endregion
    }

    [Theory]
    [InlineData(InterceptedColor.Alpha)]
    [InlineData(InterceptedColor.Charlie)]
    [InlineData((InterceptedColor)99)]
    public void ToString_MatchesEnumToString(InterceptedColor value)
    {
        var expected = (string)typeof(Enum).GetMethod(nameof(Enum.ToString), BindingFlags.Public | BindingFlags.Instance, binder: null, Type.EmptyTypes, modifiers: null)!
            .Invoke(value, parameters: null)!;
        Assert.Equal(expected, value.ToString());
    }

    [Theory]
    [InlineData(InterceptedPermission.None)]
    [InlineData(InterceptedPermission.Read | InterceptedPermission.Write)]
    [InlineData((InterceptedPermission)9)]
    public void ToString_MatchesEnumToString_ForFlags(InterceptedPermission value)
    {
        var expected = (string)typeof(Enum).GetMethod(nameof(Enum.ToString), BindingFlags.Public | BindingFlags.Instance, binder: null, Type.EmptyTypes, modifiers: null)!
            .Invoke(value, parameters: null)!;
        Assert.Equal(expected, value.ToString());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void ToStringAndGetName_MatchEnum_ForFlagsWithSeveralNames(int number)
    {
        var value = (InterceptedAccess)number;
        var expected = (string)typeof(Enum).GetMethod(nameof(Enum.ToString), BindingFlags.Public | BindingFlags.Instance, binder: null, Type.EmptyTypes, modifiers: null)!
            .Invoke(value, parameters: null)!;
        Assert.Equal(expected, value.ToString());

        var expectedName = (string?)InvokeEnum(nameof(Enum.GetName), [typeof(Type), typeof(object)], [typeof(InterceptedAccess), value]);
        Assert.Equal(expectedName, Enum.GetName(value));
    }

    [Fact]
    public void ExpressionTrees_KeepTheEnumMethods()
    {
        // A LINQ provider, such as Entity Framework Core, translates the methods of System.Enum only
        Expression<Func<InterceptedColor, bool>> lambda = value => value.ToString() == "Bravo" && Enum.GetName(value) == "Bravo" && Enum.Parse<InterceptedColor>("Bravo") == value;
        AssertOnlyCallsEnum(lambda, expectedCount: 3);

        Expression<Func<IEnumerable<InterceptedColor>, IEnumerable<string>>> nested = values => values.Where(value => value.HasFlag(InterceptedColor.Bravo)).Select(value => value.ToString());
        AssertOnlyCallsEnum(nested, expectedCount: 2);

        var query = from value in new[] { InterceptedColor.Alpha, InterceptedColor.Bravo }.AsQueryable()
                    where value.ToString() == "Bravo"
                    orderby Enum.GetName(value)
                    select value.ToString();
        AssertOnlyCallsEnum(query.Expression, expectedCount: 3);
        Assert.Equal(["Bravo"], query.ToArray());

        static void AssertOnlyCallsEnum(Expression expression, int expectedCount)
        {
            var visitor = new MethodCallVisitor();
            visitor.Visit(expression);
            var types = visitor.Methods.Select(static method => method.DeclaringType).Where(static type => type != typeof(Enumerable) && type != typeof(Queryable)).ToArray();
            Assert.HasCount(expectedCount, types);
            // The compiler writes Object.ToString for the ToString method of an enum
            Assert.All(types, static type => Assert.True(type == typeof(Enum) || type == typeof(object), type?.FullName));
        }
    }

    private sealed class MethodCallVisitor : ExpressionVisitor
    {
        public List<MethodInfo> Methods { get; } = [];

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            Methods.Add(node.Method);
            return base.VisitMethodCall(node);
        }
    }

    [Theory]
    [InlineData(InterceptedColor.Bravo)]
    [InlineData((InterceptedColor)99)]
    public void GetName_MatchesEnumGetName(InterceptedColor value)
    {
        var expected = (string?)InvokeEnum(nameof(Enum.GetName), [typeof(Type), typeof(object)], [typeof(InterceptedColor), value]);
        Assert.Equal(expected, Enum.GetName(value));
    }

    [Theory]
    [InlineData(InterceptedColor.Bravo)]
    [InlineData((InterceptedColor)99)]
    public void IsDefined_MatchesEnumIsDefined(InterceptedColor value)
    {
        var expected = (bool)InvokeEnum(nameof(Enum.IsDefined), [typeof(Type), typeof(object)], [typeof(InterceptedColor), value])!;
        Assert.Equal(expected, Enum.IsDefined(value));
    }

    [Fact]
    public void GetNames_MatchesEnumGetNames()
    {
        var expected = (string[])InvokeEnum(nameof(Enum.GetNames), [typeof(Type)], [typeof(InterceptedColor)])!;
        Assert.Equal(expected, Enum.GetNames<InterceptedColor>());
    }

    [Fact]
    public void GetValues_MatchesEnumGetValues()
    {
        var expected = ((Array)InvokeEnum(nameof(Enum.GetValues), [typeof(Type)], [typeof(InterceptedColor)])!).Cast<InterceptedColor>().ToArray();
        Assert.Equal(expected, Enum.GetValues<InterceptedColor>());
    }

    [Fact]
    public void GetNames_ReturnsACallerOwnedArray()
    {
        // Enum.GetNames hands back a fresh array; mutating it must not affect later calls.
        var names = Enum.GetNames<InterceptedColor>();
        names[0] = "mutated";
        Assert.Equal("Alpha", Enum.GetNames<InterceptedColor>()[0]);
    }

    [Fact]
    public void GetValues_ReturnsACallerOwnedArray()
    {
        var values = Enum.GetValues<InterceptedColor>();
        values[0] = (InterceptedColor)42;
        Assert.Equal(InterceptedColor.Alpha, Enum.GetValues<InterceptedColor>()[0]);
    }

    [Theory]
    [InlineData(InterceptedPermission.Read | InterceptedPermission.Write, InterceptedPermission.Write, true)]
    [InlineData(InterceptedPermission.Read, InterceptedPermission.Write, false)]
    [InlineData(InterceptedPermission.Read, InterceptedPermission.None, true)]
    public void HasFlag_MatchesEnumHasFlag(InterceptedPermission value, InterceptedPermission flag, bool expected)
    {
        Assert.Equal(expected, value.HasFlag(flag));
    }

    [Fact]
    public void HasFlag_ThrowsForAFlagOfAnotherEnumType()
    {
        // Enum.HasFlag rejects a flag whose type differs from the receiver's.
#pragma warning disable CA2248 // Provide correct enum argument to Enum.HasFlag -- deliberately wrong here
        Assert.Throws<ArgumentException>(() => InterceptedPermission.Read.HasFlag(InterceptedColor.Alpha));
#pragma warning restore CA2248
    }

    [Theory]
    [InlineData("Alpha", false)]
    [InlineData("alpha", false)]
    [InlineData("alpha", true)]
    [InlineData("  Bravo  ", false)]
    [InlineData("Alpha, Bravo", false)]
    [InlineData("Alpha,", false)]
    [InlineData("2", false)]
    [InlineData("99", false)]
    [InlineData("-1", false)]
    [InlineData("99999999999", false)]
    [InlineData("2\u00A0", false)]
    [InlineData("!", false)]
    [InlineData(" Alpha!", true)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("Missing", true)]
    public void Parse_MatchesEnumParse(string value, bool ignoreCase)
    {
        var expected = Execute(() => (InterceptedColor)InvokeEnum(nameof(Enum.Parse), [typeof(Type), typeof(string), typeof(bool)], [typeof(InterceptedColor), value, ignoreCase])!);
        AssertSameOutcome(expected, Execute(() => Enum.Parse<InterceptedColor>(value, ignoreCase)));
        AssertSameOutcome(expected, Execute(() => Enum.Parse<InterceptedColor>(value.AsSpan(), ignoreCase)));
        if (!ignoreCase)
        {
            AssertSameOutcome(expected, Execute(() => Enum.Parse<InterceptedColor>(value)));
            AssertSameOutcome(expected, Execute(() => Enum.Parse<InterceptedColor>(value.AsSpan())));
        }
    }

    [Theory]
    [InlineData("Read", false)]
    [InlineData("read, write", true)]
    [InlineData("Read, Write, Execute", false)]
    [InlineData("Read, , Write", false)]
    [InlineData("5", false)]
    [InlineData("Read, Missing", false)]
    public void Parse_MatchesEnumParse_ForFlags(string value, bool ignoreCase)
    {
        var expected = Execute(() => (InterceptedPermission)InvokeEnum(nameof(Enum.Parse), [typeof(Type), typeof(string), typeof(bool)], [typeof(InterceptedPermission), value, ignoreCase])!);
        AssertSameOutcome(expected, Execute(() => Enum.Parse<InterceptedPermission>(value, ignoreCase)));
        AssertSameOutcome(expected, Execute(() => Enum.Parse<InterceptedPermission>(value.AsSpan(), ignoreCase)));
    }

    [Fact]
    public void Parse_ThrowsForNull()
    {
        Assert.Throws<ArgumentNullException>(() => Enum.Parse<InterceptedColor>(null!));
        Assert.Throws<ArgumentNullException>(() => Enum.Parse<InterceptedColor>(null!, ignoreCase: true));
    }

    [Theory]
    [InlineData("Alpha", false)]
    [InlineData("alpha", false)]
    [InlineData("alpha", true)]
    [InlineData(" Charlie ", false)]
    [InlineData("Alpha, Bravo", false)]
    [InlineData("Alpha,", false)]
    [InlineData("3", false)]
    [InlineData("99", false)]
    [InlineData("99999999999", false)]
    [InlineData("2\u00A0", false)]
    [InlineData("!", false)]
    [InlineData(" Alpha!", true)]
    [InlineData("", false)]
    [InlineData("Missing", true)]
    [InlineData(null, false)]
    public void TryParse_MatchesEnumTryParse(string? value, bool ignoreCase)
    {
        object?[] arguments = [typeof(InterceptedColor), value, ignoreCase, null];
        var expectedSucceeded = (bool)InvokeEnum(nameof(Enum.TryParse), [typeof(Type), typeof(string), typeof(bool), typeof(object).MakeByRefType()], arguments)!;
        var expectedResult = expectedSucceeded ? (InterceptedColor)arguments[3]! : default;

        Assert.Equal(expectedSucceeded, Enum.TryParse(value, ignoreCase, out InterceptedColor result));
        Assert.Equal(expectedResult, result);
        Assert.Equal(expectedSucceeded, Enum.TryParse(value.AsSpan(), ignoreCase, out result));
        Assert.Equal(expectedResult, result);
        if (!ignoreCase)
        {
#pragma warning disable RS0030 // Banned API -- the overloads without ignoreCase are intercepted too
            Assert.Equal(expectedSucceeded, Enum.TryParse(value, out result));
            Assert.Equal(expectedResult, result);
            Assert.Equal(expectedSucceeded, Enum.TryParse(value.AsSpan(), out result));
            Assert.Equal(expectedResult, result);
#pragma warning restore RS0030
        }
    }

    [Fact]
    public void CallSites_AreActuallyIntercepted()
    {
        // Parity assertions alone cannot tell an intercepted call from the original, so read the IL and
        // check the call targets. Without this the whole suite would pass with interception disabled.
        var called = GetCalledMethods(typeof(FastEnumInterceptorTests).GetMethod(nameof(InterceptedCallSites), BindingFlags.NonPublic | BindingFlags.Static)!).ToArray();

        Assert.All(called, name => Assert.DoesNotContain("System.Enum", name));
        Assert.Contains(called, name => name.Contains("FastEnumInterceptors_", StringComparison.Ordinal) && name.EndsWith(".ToStringFast", StringComparison.Ordinal));
        Assert.Contains(called, name => name.Contains("FastEnumInterceptors_", StringComparison.Ordinal) && name.EndsWith(".IsDefinedFast", StringComparison.Ordinal));
        Assert.Contains(called, name => name.Contains("FastEnumInterceptors_", StringComparison.Ordinal) && name.EndsWith(".GetNameFast", StringComparison.Ordinal));
        Assert.Contains(called, name => name.Contains("FastEnumInterceptors_", StringComparison.Ordinal) && name.EndsWith(".GetNamesFast", StringComparison.Ordinal));
        Assert.Contains(called, name => name.Contains("FastEnumInterceptors_", StringComparison.Ordinal) && name.EndsWith(".GetValuesFast", StringComparison.Ordinal));
        Assert.Equal(4, called.Count(name => name.Contains("FastEnumInterceptors_", StringComparison.Ordinal) && name.EndsWith(".ParseFast", StringComparison.Ordinal)));
        Assert.Equal(4, called.Count(name => name.Contains("FastEnumInterceptors_", StringComparison.Ordinal) && name.EndsWith(".TryParseFast", StringComparison.Ordinal)));
    }

    private static void InterceptedCallSites()
    {
        _ = InterceptedColor.Bravo.ToString();
        _ = Enum.IsDefined(InterceptedColor.Bravo);
        _ = Enum.GetName(InterceptedColor.Bravo);
        _ = Enum.GetNames<InterceptedColor>();
        _ = Enum.GetValues<InterceptedColor>();
        _ = Enum.Parse<InterceptedColor>("Alpha");
        _ = Enum.Parse<InterceptedColor>("Alpha", ignoreCase: true);
        _ = Enum.Parse<InterceptedColor>("Alpha".AsSpan());
        _ = Enum.Parse<InterceptedColor>("Alpha".AsSpan(), ignoreCase: true);
#pragma warning disable RS0030 // Banned API -- the overloads without ignoreCase are intercepted too
        _ = Enum.TryParse<InterceptedColor>("Alpha", out _);
        _ = Enum.TryParse<InterceptedColor>("Alpha".AsSpan(), out _);
#pragma warning restore RS0030
        _ = Enum.TryParse<InterceptedColor>("Alpha", ignoreCase: true, out _);
        _ = Enum.TryParse<InterceptedColor>("Alpha".AsSpan(), ignoreCase: true, out _);
    }

    private static (Exception? Exception, TEnum Value) Execute<TEnum>(Func<TEnum> parse)
        where TEnum : struct, Enum
    {
        try
        {
            return (null, parse());
        }
        catch (TargetInvocationException exception) when (exception.InnerException is not null)
        {
            return (exception.InnerException, default);
        }
        catch (Exception exception)
        {
            return (exception, default);
        }
    }

    private static void AssertSameOutcome<TEnum>((Exception? Exception, TEnum Value) expected, (Exception? Exception, TEnum Value) actual)
        where TEnum : struct, Enum
    {
        Assert.Equal(expected.Exception?.GetType(), actual.Exception?.GetType());
        Assert.Equal(expected.Exception?.Message, actual.Exception?.Message);
        Assert.Equal(expected.Value, actual.Value);
    }

    private static IEnumerable<string> GetCalledMethods(MethodBase method)
    {
        var il = method.GetMethodBody()?.GetILAsByteArray() ?? [];
        var module = method.Module;
        for (var i = 0; i < il.Length; i++)
        {
            var opCode = il[i];
            if (opCode is 0x28 or 0x6F) // call / callvirt
            {
                MethodBase? target = null;
                try
                {
                    target = module.ResolveMethod(BitConverter.ToInt32(il, i + 1));
                }
                catch (ArgumentException)
                {
                }

                if (target is not null)
                {
                    yield return target.DeclaringType?.FullName + "." + target.Name;
                }

                i += 4;
            }
            else if (opCode is 0x72 or 0x73 or 0x74 or 0x7B or 0x7D or 0x8C or 0x8D or 0xA5)
            {
                i += 4;
            }
        }
    }
}
