namespace Meziantou.Framework.Email.Storage;

/// <summary>How the server uses a property of an offline address book online (<c>OAB_PROP_REC</c>, [MS-OXOAB] 2.9.4).</summary>
[Flags]
public enum OabPropertyFlags
{
    /// <summary>No flag.</summary>
    None = 0,

    /// <summary>The property is part of the ambiguous name resolution (ANR) index.</summary>
    AnrIndex = 0x1,

    /// <summary>The property is a primary key: every record has a value.</summary>
    PrimaryKey = 0x2,
}
