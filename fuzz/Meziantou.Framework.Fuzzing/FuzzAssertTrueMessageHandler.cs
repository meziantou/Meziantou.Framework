using System.Runtime.CompilerServices;

namespace Meziantou.Framework.Fuzzing;

/// <summary>
/// Builds the interpolated message of <see cref="FuzzAssert.True(bool, ref FuzzAssertTrueMessageHandler)"/> only when the
/// condition is <see langword="false"/>. A message that holds the input or the output of the code under test costs as much
/// as the input to build, so building it when the property holds would make a target that checks a property per element
/// quadratic.
/// </summary>
[InterpolatedStringHandler]
public ref struct FuzzAssertTrueMessageHandler
{
    private DefaultInterpolatedStringHandler _handler;

    public FuzzAssertTrueMessageHandler(int literalLength, int formattedCount, bool condition, out bool shouldAppend)
    {
        shouldAppend = !condition;
        _handler = shouldAppend ? new DefaultInterpolatedStringHandler(literalLength, formattedCount) : default;
    }

    public void AppendLiteral(string value) => _handler.AppendLiteral(value);

    public void AppendFormatted<T>(T value) => _handler.AppendFormatted(value);

    public void AppendFormatted<T>(T value, string? format) => _handler.AppendFormatted(value, format);

    public void AppendFormatted<T>(T value, int alignment) => _handler.AppendFormatted(value, alignment);

    public void AppendFormatted<T>(T value, int alignment, string? format) => _handler.AppendFormatted(value, alignment, format);

    public void AppendFormatted(scoped ReadOnlySpan<char> value) => _handler.AppendFormatted(value);

    public void AppendFormatted(scoped ReadOnlySpan<char> value, int alignment = 0, string? format = null) => _handler.AppendFormatted(value, alignment, format);

    public void AppendFormatted(string? value) => _handler.AppendFormatted(value);

    internal string ToStringAndClear() => _handler.ToStringAndClear();
}
