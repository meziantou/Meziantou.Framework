using System.Reflection;

namespace Meziantou.Framework.Yaml.Serialization.Converters;

/// <summary>Converts the <c>option</c> and <c>voption</c> of F#: <c>None</c> is null, and <c>Some value</c> is the value.</summary>
[UnconditionalSuppressMessage("Trimming", "IL2090", Justification = "Only used by reflection-based serialization. NativeAOT/trimming scenarios should use source-generated metadata.")]
internal sealed class YamlFSharpOptionConverter<TOption, TValue> : YamlConverter<TOption>
{
    private readonly PropertyInfo _valueProperty = typeof(TOption).GetProperty("Value")!;
    private readonly MethodInfo _someMethod = typeof(TOption).GetMethod("Some", [typeof(TValue)])!;
    private readonly PropertyInfo? _isNoneProperty = typeof(TOption).IsValueType ? typeof(TOption).GetProperty("IsValueNone") : null;
    private YamlConverter? _valueConverter;

    public YamlFSharpOptionConverter()
    {
        // 'Some None' and 'None' would both be written as null
        if (YamlFSharpTypes.IsOption(typeof(TValue)) || Nullable.GetUnderlyingType(typeof(TValue)) is not null)
            throw new NotSupportedException($"Type '{typeof(TOption)}' is not supported: an option whose value can be null cannot be told apart from 'None'. Use a custom converter.");
    }

    public override TOption? Read(YamlReader reader)
    {
        if (reader.TokenType == YamlTokenType.Scalar && YamlScalar.IsNull(reader))
        {
            reader.Read();
            return default;
        }

        _valueConverter ??= reader.GetConverter(typeof(TValue));
        var value = SequenceReadHelpers.ReadElement<TValue>(reader, _valueConverter);
        return value is null ? default : (TOption)YamlReadOnlyCollectionFactory.Invoke(_someMethod, [value]);
    }

    public override void Write(YamlWriter writer, TOption value)
    {
        // 'None' is null for an option, and a value for a voption
        if (value is null || _isNoneProperty?.GetValue(value) is true)
        {
            writer.WriteNullValue();
            return;
        }

        var innerValue = (TValue?)_valueProperty.GetValue(value, BindingFlags.DoNotWrapExceptions, binder: null, index: null, culture: null);
        if (innerValue is null)
            throw new NotSupportedException($"'Some null' of type '{typeof(TOption)}' cannot be serialized: it would be read back as 'None'.");

        _valueConverter ??= writer.GetConverter(typeof(TValue));
        SequenceReadHelpers.WriteElement(writer, _valueConverter as YamlConverter<TValue>, _valueConverter, innerValue);
    }
}
