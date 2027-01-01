namespace Meziantou.Framework.FastEnumGenerator.FuzzEnums;

/// <summary>Each lambda is a call site the generator intercepts, so the calls must be written for each enum.</summary>
public static class FuzzEnumFormatters
{
    public static EnumFormatters<FuzzColor> Color { get; } = new()
    {
        InterceptedToString = value => value.ToString(),
        ToStringFast = value => value.ToStringFast(),
        ToStringFastWithMetadata = value => value.ToStringFast(useMetadata: true),
        TryParseWithMetadata = (string value, bool ic, out FuzzColor result) => FuzzColor.TryParse(value, ic, useMetadata: true, out result),
        InterceptedGetName = value => Enum.GetName(value),
        GetName = value => value.GetName(),
        InterceptedIsDefined = value => Enum.IsDefined(value),
        IsDefinedFast = value => FuzzColor.IsDefinedFast(value),
        HasFlagFast = (value, flag) => value.HasFlagFast(flag),
    };

    public static EnumFormatters<FuzzPermission> Permission { get; } = new()
    {
        InterceptedToString = value => value.ToString(),
        ToStringFast = value => value.ToStringFast(),
        ToStringFastWithMetadata = value => value.ToStringFast(useMetadata: true),
        TryParseWithMetadata = (string value, bool ic, out FuzzPermission result) => FuzzPermission.TryParse(value, ic, useMetadata: true, out result),
        InterceptedGetName = value => Enum.GetName(value),
        GetName = value => value.GetName(),
        InterceptedIsDefined = value => Enum.IsDefined(value),
        IsDefinedFast = value => FuzzPermission.IsDefinedFast(value),
        HasFlagFast = (value, flag) => value.HasFlagFast(flag),
    };

    public static EnumFormatters<FuzzLarge> Large { get; } = new()
    {
        InterceptedToString = value => value.ToString(),
        ToStringFast = value => value.ToStringFast(),
        ToStringFastWithMetadata = value => value.ToStringFast(useMetadata: true),
        TryParseWithMetadata = (string value, bool ic, out FuzzLarge result) => FuzzLarge.TryParse(value, ic, useMetadata: true, out result),
        InterceptedGetName = value => Enum.GetName(value),
        GetName = value => value.GetName(),
        InterceptedIsDefined = value => Enum.IsDefined(value),
        IsDefinedFast = value => FuzzLarge.IsDefinedFast(value),
        HasFlagFast = (value, flag) => value.HasFlagFast(flag),
    };

    public static EnumFormatters<FuzzAccess> Access { get; } = new()
    {
        InterceptedToString = value => value.ToString(),
        ToStringFast = value => value.ToStringFast(),
        ToStringFastWithMetadata = value => value.ToStringFast(useMetadata: true),
        TryParseWithMetadata = (string value, bool ic, out FuzzAccess result) => FuzzAccess.TryParse(value, ic, useMetadata: true, out result),
        InterceptedGetName = value => Enum.GetName(value),
        GetName = value => value.GetName(),
        InterceptedIsDefined = value => Enum.IsDefined(value),
        IsDefinedFast = value => FuzzAccess.IsDefinedFast(value),
        HasFlagFast = (value, flag) => value.HasFlagFast(flag),
    };
}
