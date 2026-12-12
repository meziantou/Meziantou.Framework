namespace Meziantou.Framework.Tds.Handler;

/// <summary>Represents a column type used for TDS serialization.</summary>
[SuppressMessage("Naming", "CA1720:Identifier contains type name", Justification = "Names mirror SQL/TDS primitive types.")]
public enum TdsColumnType
{
    TinyInt,
    SmallInt,
    Int32,
    Int64,
    Boolean,
    Real,
    Double,
    Decimal,
    Money,
    SmallMoney,
    NVarChar,

    /// <summary>Binary data of variable length, sent as <c>varbinary</c>.</summary>
    Binary,
    Guid,
    Date,
    Time,
    DateTime,
    DateTime2,
    DateTimeOffset,
    Xml,
    Json,
    Variant,
    UserDefined,
    Table,

    /// <summary>A fixed-length non-Unicode string, sent as <c>char</c>. The values are encoded with the code page of the collation of the server (1252) and padded with spaces.</summary>
    Char,

    /// <summary>A variable-length non-Unicode string, sent as <c>varchar</c>. The values are encoded with the code page of the collation of the server (1252).</summary>
    VarChar,

    /// <summary>A fixed-length Unicode string, sent as <c>nchar</c>. The values are padded with spaces.</summary>
    NChar,

    /// <summary>
    /// A non-Unicode string of any length, sent as the legacy <c>text</c> type. The values are encoded with the code page of
    /// the collation of the server (1252). An output parameter is sent as <c>varchar</c>, as it cannot be a <c>text</c>.
    /// Prefer <see cref="VarChar"/>, unless the client expects a <c>text</c> column.
    /// </summary>
    Text,

    /// <summary>
    /// A Unicode string of any length, sent as the legacy <c>ntext</c> type. An output parameter is sent as <c>nvarchar</c>,
    /// as it cannot be an <c>ntext</c>. Prefer <see cref="NVarChar"/>, unless the client expects an <c>ntext</c> column.
    /// </summary>
    NText,
}
