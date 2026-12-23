namespace Meziantou.Framework.FastEnumGenerator.Benchmarks;

[Flags]
public enum EightFlagsEnum
{
    None = 0,
    Read = 1,
    Write = 2,
    Execute = 4,
    Delete = 8,
    Create = 16,
    Rename = 32,
    List = 64,
    Share = 128,
}
