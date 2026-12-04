namespace Meziantou.Framework.Tds.Handler;

/// <summary>Describes a result-set column.</summary>
public sealed class TdsColumn
{
    private const byte MaximumScale = 28;
    private const int MaximumTextLength = 4000;
    private const int MaximumBinaryLength = 8000;

    /// <summary>Initializes a new instance of the <see cref="TdsColumn"/> class.</summary>
    public TdsColumn(string name, TdsColumnType columnType, bool isNullable = true)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);

        Name = name;
        ColumnType = columnType;
        IsNullable = isNullable;
    }

    /// <summary>Gets the column name.</summary>
    public string Name { get; }

    /// <summary>Gets the column type.</summary>
    public TdsColumnType ColumnType { get; }

    /// <summary>Gets a value indicating whether the column can be null.</summary>
    public bool IsNullable { get; }

    /// <summary>
    /// Gets the number of decimals of a <see cref="TdsColumnType.Decimal"/> column, from 0 to 28. When <see langword="null"/>,
    /// it is the largest scale of the values, which is not possible for <see cref="TdsResultSet.StreamedRows"/>. A value
    /// with more significant decimals is an error: it is not rounded. Columns of other types ignore it.
    /// </summary>
    public byte? Scale
    {
        get;
        init
        {
            if (value is not null)
            {
                ArgumentOutOfRangeException.ThrowIfGreaterThan(value.Value, MaximumScale, nameof(value));
            }

            field = value;
        }
    }

    /// <summary>
    /// Gets the maximum length of the values of a column sent as <c>nvarchar</c> (from 1 to 4000 UTF-16 code units), as
    /// <c>varchar</c> (from 1 to 8000 bytes) or as <c>varbinary</c> (from 1 to 8000 bytes). When <see langword="null"/>,
    /// the values can have any length. A longer value is an error: it is not truncated. For a <c>char</c> or an
    /// <c>nchar</c> column, it is the length of the column, and shorter values are padded with spaces. When
    /// <see langword="null"/>, it is the length of the longest value, which is not possible for
    /// <see cref="TdsResultSet.StreamedRows"/>. Columns of other types ignore it.
    /// </summary>
    public int? MaxLength
    {
        get;
        init
        {
            if (value is not null)
            {
                ArgumentOutOfRangeException.ThrowIfLessThan(value.Value, 1, nameof(value));
                ArgumentOutOfRangeException.ThrowIfGreaterThan(value.Value, ColumnType is TdsColumnType.Binary or TdsColumnType.VarChar or TdsColumnType.Char ? MaximumBinaryLength : MaximumTextLength, nameof(value));
            }

            field = value;
        }
    }
}
