using System.Reflection;
using System.Runtime.CompilerServices;

namespace Meziantou.Framework.Tests;

public class ReflectionUtilitiesTests
{
    [Fact]
    public void Documentation_TypeChecks()
    {
        #region ReflectionUtilities_TypeChecks
        Assert.True(typeof(int?).IsNullableOfT());
        Assert.False(typeof(int).IsNullableOfT());

        Assert.True(typeof(FileAttributes).IsFlagsEnum());
        Assert.False(ReflectionUtilities.IsFlagsEnum<DayOfWeek>());

        // string declares an implicit conversion to ReadOnlySpan<char>
        var conversion = ReflectionUtilities.GetImplicitConversion("text", typeof(ReadOnlySpan<char>));
        Assert.NotNull(conversion);
        Assert.Equal("op_Implicit", conversion.Name);

        // The conversions built into the language, such as int to long, are not operators
        Assert.Null(ReflectionUtilities.GetImplicitConversion(42, typeof(long)));
        #endregion
    }

    [Fact]
    public void Documentation_MethodLocation()
    {
        #region ReflectionUtilities_GetMethodLocation
        Func<int> getAnswer = () => 42;

        // Reads the portable PDB, embedded or next to the assembly
        var location = getAnswer.Method.GetMethodLocation();
        Assert.NotNull(location);
        Assert.EndsWith("ReflectionUtilitiesTests.cs", location.Value.FilePath);
        Assert.True(location.Value.SequencePoint.StartLine > 0);
        #endregion
    }

    [Fact]
    public void Documentation_EnumParse()
    {
        #region EnumExtensions_Parse
        // Parse and TryParse are available on every enum type
        var day = DayOfWeek.Parse("friday", ignoreCase: true);
        Assert.Equal(DayOfWeek.Friday, day);

        Assert.True(DayOfWeek.TryParse("Sunday", ignoreCase: false, out var sunday));
        Assert.Equal(DayOfWeek.Sunday, sunday);
        #endregion
    }

    [Fact]
    public void IsFlagsEnum_ShouldDetectNonEnumeration()
    {
        Assert.False(ReflectionUtilities.IsFlagsEnum(typeof(ReflectionUtilitiesTests)));
    }

    [Fact]
    public void IsFlagsEnum_ShouldDetectNonFlagsEnumeration()
    {
        Assert.False(ReflectionUtilities.IsFlagsEnum(typeof(NonFlagsEnum)));
    }

    [Fact]
    public void IsFlagsEnum_ShouldDetectFlagsEnumeration()
    {
        Assert.True(ReflectionUtilities.IsFlagsEnum(typeof(FlagsEnum)));
    }

    [Theory]
    [InlineData(typeof(int), false)]
    [InlineData(typeof(int?), true)]
    [InlineData(typeof(MyNullable<int>), false)]
    public void IsNullableOf_ShouldDetectType(Type type, bool expectedResult)
    {
        Assert.Equal(expectedResult, ReflectionUtilities.IsNullableOfT(type));
    }

    private enum NonFlagsEnum
    {
        A,
        B,
    }

    [Flags]
    private enum FlagsEnum
    {
        A,
        B,
    }

    private static class MyNullable<T>
    {
    }

    [Fact]
    public void GetImplicitConversion_OperatorDeclaredByTargetType()
    {
        var conversion = ReflectionUtilities.GetImplicitConversion(42, typeof(Wrapper));
        Assert.NotNull(conversion);
        Assert.Equal(typeof(Wrapper), conversion.DeclaringType);

        var wrapper = (Wrapper)conversion.Invoke(obj: null, [42])!;
        Assert.Equal(42, wrapper.Value);
    }

    [Fact]
    public void GetImplicitConversion_OperatorDeclaredBySourceType()
    {
        var conversion = ReflectionUtilities.GetImplicitConversion(new Wrapper(1), typeof(int));
        Assert.NotNull(conversion);
        Assert.Equal(typeof(Wrapper), conversion.DeclaringType);
    }

    [Fact]
    public void GetImplicitConversion_NoOperator()
    {
        Assert.Null(ReflectionUtilities.GetImplicitConversion("text", typeof(Wrapper)));
    }

    private sealed class Wrapper(int value)
    {
        public int Value { get; } = value;

        public static implicit operator Wrapper(int value) => new(value);

        public static implicit operator int(Wrapper wrapper) => wrapper.Value;
    }

    [Fact]
    public async Task GetMethodLocation_MethodWithAClosure_IgnoresTheHiddenSequencePoints()
    {
        foreach (var name in new[] { nameof(MethodWithAClosure), nameof(AsyncMethod), nameof(IteratorMethod) })
        {
            var method = typeof(ReflectionUtilitiesTests).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic);
            Assert.NotNull(method);

            var location = method.GetMethodLocation();
            Assert.NotNull(location, name);
            Assert.EndsWith("ReflectionUtilitiesTests.cs", location.Value.FilePath);
            Assert.False(location.Value.SequencePoint.IsHidden);

            // The first sequence point is the opening brace or the first statement
            var (declarationLine, lineCount) = name switch
            {
                nameof(MethodWithAClosure) => (MethodWithAClosure(1), 6),
                nameof(AsyncMethod) => (await AsyncMethod(), 5),
                _ => (IteratorMethod().First(), 4),
            };
            Assert.InRange(location.Value.SequencePoint.StartLine, declarationLine, declarationLine + lineCount);

            Assert.Equal(location, await method.GetMethodLocationAsync());
        }
    }

    private static int MethodWithAClosure(int value)
    {
        Func<int> closure = () => value;
        closure();
        return GetLine() - 5;
    }

    private static async Task<int> AsyncMethod()
    {
        await Task.Yield();
        return GetLine() - 4;
    }

    private static IEnumerable<int> IteratorMethod()
    {
        yield return GetLine() - 3;
    }

    private static int GetLine([CallerLineNumber] int line = 0) => line;

    [Fact]
    public void GetImplicitConversion_OperatorOfABaseClass()
    {
        Assert.Equal(typeof(BaseWithOperators), ReflectionUtilities.GetImplicitConversion(new InheritsOperators(), typeof(int))?.DeclaringType);
        Assert.Equal(typeof(RedefinesOperators), ReflectionUtilities.GetImplicitConversion(new RedefinesOperators(), typeof(int))?.DeclaringType);
        Assert.Equal(typeof(BaseWithOperators), ReflectionUtilities.GetImplicitConversion(new RedefinesOperators(), typeof(long))?.DeclaringType);
        Assert.Null(ReflectionUtilities.GetImplicitConversion(new RedefinesOperators(), typeof(Guid)));
    }

    private class BaseWithOperators
    {
        public static implicit operator int(BaseWithOperators value) => value is null ? 0 : 1;
        public static implicit operator long(BaseWithOperators value) => value is null ? 0 : 2;
    }

    private sealed class InheritsOperators : BaseWithOperators;

    private sealed class RedefinesOperators : BaseWithOperators
    {
        public static implicit operator int(RedefinesOperators value) => value is null ? 0 : 3;
    }
}
