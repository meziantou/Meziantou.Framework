using Meziantou.Framework.Collections;

namespace Meziantou.Framework.ResxSourceGenerator;

/// <param name="Position">The position of the <c>data</c> element, or the default value when the positions are not read.</param>
internal sealed record ResxEntry(string Name, string? Value, string? Comment, string? Type, string? MimeType, ImmutableEquatableArray<ResxParameter> Parameters, ResxPosition Position)
{
    public bool IsFileRef => Type is not null && Type.StartsWith("System.Resources.ResXFileRef,", StringComparison.Ordinal);

    /// <summary>
    /// Gets a value indicating whether the resource is a string, written in the file or read from another file.
    /// </summary>
    public bool IsText
    {
        get
        {
            // The objects that the Windows Forms designer serializes have a mimetype, and no type
            if (Type is null)
                return string.IsNullOrEmpty(MimeType);

            return IsFileRef && GetFileRefType() is string type && type.StartsWith("System.String,", StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// Gets the type of the resource as written in the file: "type name, assembly name".
    /// </summary>
    public string DeclaredTypeName
    {
        get
        {
            // The type of a serialized object is only known at run time, and a null value has none
            if (Type is null || Type.StartsWith("System.Resources.ResXNullRef,", StringComparison.Ordinal))
                return "System.Object";

            if (IsFileRef)
                return GetFileRefType() ?? "";

            // An inline value carries its type in the type attribute:
            // <data name="Color" type="System.Drawing.Color, System.Drawing"><value>Red</value></data>
            return Type;
        }
    }

    /// <summary>
    /// A file reference stores the type of the referenced content in its value: "path;type name;encoding". The path is
    /// quoted when it contains a semicolon.
    /// </summary>
    private string? GetFileRefType()
    {
        var value = Value?.Trim();
        if (string.IsNullOrEmpty(value))
            return null;

        var pathEnd = value[0] is '"' ? value.IndexOf('"', 1, StringComparison.Ordinal) : 0;
        if (pathEnd < 0)
            return null;

        var parts = value[pathEnd..].Split(';');
        return parts.Length > 1 ? parts[1].Trim() : null;
    }
}
