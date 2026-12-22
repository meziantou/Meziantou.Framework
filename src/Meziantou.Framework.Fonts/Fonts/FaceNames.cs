namespace Meziantou.Framework.Fonts;

/// <summary>The names of a face that are read when it is loaded, from its <c>name</c> table.</summary>
internal sealed class FaceNames
{
    public required string FamilyName { get; init; }

    public required string SubfamilyName { get; init; }

    public required string? PostScriptName { get; init; }

    /// <summary>Reads the names; a table that is absent or too short to be read is empty, and has no name.</summary>
    public static FaceNames Read(ReadOnlySpan<byte> table)
    {
        var hasName = table.Length >= FaceStyle.MinNameLength;
        return new FaceNames
        {
            FamilyName = hasName ? NameTable.Find(table, NameTable.TypographicFamilyName) ?? NameTable.Find(table, NameTable.FamilyName) ?? "" : "",
            SubfamilyName = hasName ? NameTable.Find(table, NameTable.TypographicSubfamilyName) ?? NameTable.Find(table, NameTable.SubfamilyName) ?? "" : "",
            PostScriptName = hasName ? NameTable.Find(table, NameTable.PostScriptName) : null,
        };
    }
}
