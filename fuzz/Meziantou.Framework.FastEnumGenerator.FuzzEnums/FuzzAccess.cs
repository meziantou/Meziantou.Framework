namespace Meziantou.Framework.FastEnumGenerator.FuzzEnums;

/// <summary>[Flags], with several names for the same value, overlapping values, and an order that is not the one of the values.</summary>
[Flags]
#pragma warning disable CA2217 // Do not mark enums with FlagsAttribute -- a flag that is not declared alone is tested
public enum FuzzAccess : short
#pragma warning restore CA2217
{
#pragma warning disable CA1069 // Enums values should not be duplicated -- the name of a value that has several names is an implementation detail of Enum.ToString
    Write = 2,
    Edit = 2,
    Read = 1,
    View = 1,
    None = 0,
    Empty = 0,
    ReadWrite = 3,
    ViewEdit = 3,
    Overlap = 6,
    High = 0x100,
    Top = 0x100,
    Negative = -32768,
    Sign = -32768,
#pragma warning restore CA1069
}
