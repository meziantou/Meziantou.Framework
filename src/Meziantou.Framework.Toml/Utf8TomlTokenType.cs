namespace Meziantou.Framework.Toml;

/// <summary>
/// The kind of a token read by a <see cref="Utf8TomlReader"/>.
/// </summary>
#pragma warning disable CA1720 // The members are named after the TOML value types
public enum Utf8TomlTokenType : byte
{
    /// <summary>No token has been read yet.</summary>
    None = 0,

    /// <summary>The <c>[</c> of a table header. The segments of its key follow as <see cref="PropertyName"/> tokens.</summary>
    TableHeader,

    /// <summary>The <c>[[</c> of an array-of-tables header. The segments of its key follow as <see cref="PropertyName"/> tokens.</summary>
    ArrayOfTablesHeader,

    /// <summary>A segment of a key. A dotted key is read as one token per segment; the last one has <see cref="Utf8TomlTokenFlags.LastKeySegment"/>.</summary>
    PropertyName,

    /// <summary>A string value.</summary>
    String,

    /// <summary>An integer value.</summary>
    Integer,

    /// <summary>A floating-point value, including <c>inf</c> and <c>nan</c>.</summary>
    Float,

    /// <summary>A boolean value.</summary>
    Boolean,

    /// <summary>An offset date-time, such as <c>1979-05-27T07:32:00Z</c>.</summary>
    OffsetDateTime,

    /// <summary>A local date-time, such as <c>1979-05-27T07:32:00</c>.</summary>
    LocalDateTime,

    /// <summary>A local date, such as <c>1979-05-27</c>.</summary>
    LocalDate,

    /// <summary>A local time, such as <c>07:32:00</c>.</summary>
    LocalTime,

    /// <summary>The <c>[</c> of an array value.</summary>
    StartArray,

    /// <summary>The <c>]</c> of an array value.</summary>
    EndArray,

    /// <summary>The <c>{</c> of an inline table.</summary>
    StartInlineTable,

    /// <summary>The <c>}</c> of an inline table.</summary>
    EndInlineTable,

    /// <summary>A comment, only read when <see cref="Utf8TomlReaderOptions.CommentHandling"/> is <see cref="TomlCommentHandling.Allow"/>.</summary>
    Comment,
}
#pragma warning restore CA1720
