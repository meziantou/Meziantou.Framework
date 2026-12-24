using System.ComponentModel;

namespace Meziantou.Framework;

/// <summary>Converts a <see cref="FullPath"/> to and from a <see cref="string"/>, for instance to bind a configuration to an options class.</summary>
public sealed class FullPathTypeConverter : TypeConverter
{
    public override bool CanConvertFrom(ITypeDescriptorContext? context, Type sourceType)
    {
        return sourceType == typeof(string) || base.CanConvertFrom(context, sourceType);
    }

    public override object? ConvertFrom(ITypeDescriptorContext? context, CultureInfo? culture, object value)
    {
        // TypeConverter already converts to a string by calling ToString
        return value is string path ? FullPath.FromPath(path) : base.ConvertFrom(context, culture, value);
    }
}
