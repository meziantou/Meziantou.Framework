namespace Meziantou.Framework.Toml;

/// <summary>
/// The kind of a <see cref="TomlElement"/>.
/// </summary>
#pragma warning disable CA1720 // The members are named after the TOML value types
public enum TomlValueKind : byte
{
    /// <summary>The element is the default value of <see cref="TomlElement"/>.</summary>
    Undefined = 0,

    /// <summary>A table: the root table, a table defined by a header or by dotted keys, or an inline table.</summary>
    Table,

    /// <summary>An array: a static array or an array of tables.</summary>
    Array,

    /// <summary>A string.</summary>
    String,

    /// <summary>An integer.</summary>
    Integer,

    /// <summary>A floating-point number.</summary>
    Float,

    /// <summary>A boolean.</summary>
    Boolean,

    /// <summary>An offset date-time.</summary>
    OffsetDateTime,

    /// <summary>A local date-time.</summary>
    LocalDateTime,

    /// <summary>A local date.</summary>
    LocalDate,

    /// <summary>A local time.</summary>
    LocalTime,
}
#pragma warning restore CA1720
