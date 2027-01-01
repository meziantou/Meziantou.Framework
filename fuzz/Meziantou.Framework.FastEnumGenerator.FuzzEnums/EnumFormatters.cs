namespace Meziantou.Framework.FastEnumGenerator.FuzzEnums;

/// <summary>The calls that read a value of an enum: the intercepted System.Enum methods and the generated members.</summary>
public sealed class EnumFormatters<T>
    where T : struct, Enum
{
    public required Func<T, string> InterceptedToString { get; init; }

    public required Func<T, string> ToStringFast { get; init; }

    public required Func<T, string> ToStringFastWithMetadata { get; init; }

    public required TryParseDelegate<T> TryParseWithMetadata { get; init; }

    public required Func<T, string?> InterceptedGetName { get; init; }

    public required Func<T, string?> GetName { get; init; }

    public required Func<T, bool> InterceptedIsDefined { get; init; }

    public required Func<T, bool> IsDefinedFast { get; init; }

    public required Func<T, T, bool> HasFlagFast { get; init; }
}
