namespace Meziantou.Framework.FastEnumGenerator.InterceptorTests;

/// <summary>Several members have the same value, and the declaration order differs from the underlying value order.</summary>
[Flags]
public enum InterceptedAccess
{
#pragma warning disable CA1069 // Enums values should not be duplicated -- the name of a value that has several names is tested
    Write = 2,
    Edit = 2,
    Read = 1,
    View = 1,
    None = 0,
    Empty = 0,
#pragma warning restore CA1069
}
