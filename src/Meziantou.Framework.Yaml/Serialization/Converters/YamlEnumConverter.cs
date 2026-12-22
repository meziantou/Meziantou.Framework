using System.Reflection;

namespace Meziantou.Framework.Yaml.Serialization.Converters;

internal sealed class YamlEnumConverter<TEnum> : YamlConverter<TEnum>, IYamlEnumNameFormatter where TEnum : struct, Enum
{
    private readonly Dictionary<TEnum, string>? _valueToName;
    private readonly Dictionary<string, TEnum>? _nameToValue;

    // The custom names of an enum whose values can be combined
    private readonly KeyValuePair<TEnum, string>[]? _customFlagNames;

    private readonly string? _invalidNamesError;

    public YamlEnumConverter()
    {
        BuildCustomNameMaps(out _valueToName, out _nameToValue, out _invalidNamesError);
        if (_nameToValue is not null && typeof(TEnum).IsDefined(typeof(FlagsAttribute), inherit: false))
        {
            // The name that a value is written with comes last, as in the declaration order of the members
            _customFlagNames = [.. _nameToValue.Select(static pair => new KeyValuePair<TEnum, string>(pair.Value, pair.Key)), .. _valueToName!];
        }
    }

    private void ThrowIfInvalidNames()
    {
        if (_invalidNamesError is not null)
        {
            throw new InvalidOperationException(_invalidNamesError);
        }
    }

    public override TEnum Read(YamlReader reader)
    {
        ThrowIfInvalidNames();
        if (reader.TokenType != YamlTokenType.Scalar)
        {
            throw YamlThrowHelper.ThrowExpectedScalar(reader);
        }

        var text = reader.ScalarValue ?? string.Empty;

        if (_nameToValue is not null && _nameToValue.TryGetValue(text, out var mapped))
        {
            reader.Read();
            return mapped;
        }

        if (_customFlagNames is null ? YamlScalar.TryParseEnum<TEnum>(reader, out var parsed) : YamlScalar.TryParseEnumFlags(reader, _customFlagNames, out parsed))
        {
            reader.Read();
            return parsed;
        }

        throw YamlThrowHelper.ThrowInvalidEnumScalar(reader, text);
    }

    public string FormatName(object value)
    {
        ThrowIfInvalidNames();
        var enumValue = (TEnum)value;
        if (_valueToName is not null && _valueToName.TryGetValue(enumValue, out var name))
        {
            return name;
        }

        return FormatDefaultName(enumValue);
    }

    public override void Write(YamlWriter writer, TEnum value)
    {
        ThrowIfInvalidNames();
        if (_valueToName is not null && _valueToName.TryGetValue(value, out var name))
        {
            writer.WriteString(name);
            return;
        }

        writer.WriteScalar(FormatDefaultName(value));
    }

    // The members of a combination of flags are written with their custom names
    private string FormatDefaultName(TEnum value) => _customFlagNames is null ? YamlScalar.FormatEnumName(value) : YamlScalar.FormatEnumFlags(value, _customFlagNames);

    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage(
        "Trimming",
        "IL2090",
        Justification = "Enum fields and their custom attributes are preserved for enum types used in serialization.")]
    private static void BuildCustomNameMaps(out Dictionary<TEnum, string>? valueToName, out Dictionary<string, TEnum>? nameToValue, out string? error)
    {
        valueToName = null;
        nameToValue = null;
        error = null;

        var fields = typeof(TEnum).GetFields(BindingFlags.Public | BindingFlags.Static);
        for (var i = 0; i < fields.Length; i++)
        {
            var field = fields[i];
            var customName = GetCustomName(field);
            if (customName is null)
            {
                continue;
            }

            var value = (TEnum)field.GetValue(null)!;
            valueToName ??= new Dictionary<TEnum, string>();
            nameToValue ??= new Dictionary<string, TEnum>(StringComparer.OrdinalIgnoreCase);

            valueToName[value] = customName;
            if (nameToValue.TryGetValue(customName, out var other) && !EqualityComparer<TEnum>.Default.Equals(other, value))
            {
                error ??= CreateError(customName);
            }

            nameToValue[customName] = value;
        }

        if (nameToValue is null)
            return;

        // A value without custom name is written with its default name, which must not be read as another value
        foreach (var field in fields)
        {
            var value = (TEnum)field.GetValue(null)!;
            if (!valueToName!.ContainsKey(value) && nameToValue.TryGetValue(field.Name, out var other) && !EqualityComparer<TEnum>.Default.Equals(other, value))
            {
                error ??= CreateError(field.Name);
            }
        }

        static string CreateError(string name) => $"Several members of the enum '{typeof(TEnum)}' have the YAML name '{name}'. The names are matched ignoring the case. Change the names set by {nameof(YamlEnumMemberNameAttribute)}.";
    }

    private static string? GetCustomName(FieldInfo field)
    {
        return field.GetCustomAttribute<YamlEnumMemberNameAttribute>(inherit: false)?.Name;
    }
}
