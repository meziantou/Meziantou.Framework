using System.Runtime.CompilerServices;

namespace Meziantou.Framework.Fuzzing;

/// <summary>
/// Builds the interpolated message of <see cref="FuzzAssert.False(bool, ref FuzzAssertFalseMessageHandler)"/> only when the
/// condition is <see langword="true"/>, as <see cref="FuzzAssertTrueMessageHandler"/> does for <see cref="FuzzAssert.True(bool, ref FuzzAssertTrueMessageHandler)"/>.
/// </summary>
[InterpolatedStringHandler]
public ref struct FuzzAssertFalseMessageHandler
{
    private DefaultInterpolatedStringHandler _handler;

    public FuzzAssertFalseMessageHandler(int literalLength, int formattedCount, bool condition, out bool shouldAppend)
    {
        shouldAppend = condition;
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
