namespace Meziantou.AspNetCore.Testing.Fuzz.Components;

internal enum FormFieldKind
{
    Text,
    Number,
    Time,
    Range,
    Checkbox,
    TextArea,
    Select,

    /// <summary>A text field in the HTML content of an SVG image.</summary>
    ForeignObject,
}
