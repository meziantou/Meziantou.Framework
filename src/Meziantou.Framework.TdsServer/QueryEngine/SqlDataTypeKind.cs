namespace Meziantou.Framework.Tds.QueryEngine;

/// <summary>What the length, or the precision and scale, of a <see cref="SqlDataType"/> apply to.</summary>
internal enum SqlDataTypeKind
{
    Other,
    Char,
    NChar,
    VarChar,
    NVarChar,
    Binary,
    VarBinary,
    Decimal,
    Time,
}
