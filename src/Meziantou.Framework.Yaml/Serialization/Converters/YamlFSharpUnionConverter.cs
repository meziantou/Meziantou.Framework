using System.Reflection;

namespace Meziantou.Framework.Yaml.Serialization.Converters;

/// <summary>
/// Converts a discriminated union of F#. A case without field is written as its name (<c>Red</c>), a case with one field as
/// a mapping from its name to the value (<c>Circle: 1.0</c>), and a case with several fields as a mapping from its name to a
/// mapping of the fields (<c>Rectangle: {width: 1.0, length: 2.0}</c>).
/// </summary>
/// <remarks>The cases are described by FSharp.Core (<c>FSharpType</c> and <c>FSharpValue</c>), which is called by reflection so that the library does not depend on it.</remarks>
[UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Only used by reflection-based serialization. NativeAOT/trimming scenarios should use source-generated metadata.")]
[UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "Only used by reflection-based serialization. NativeAOT/trimming scenarios should use source-generated metadata.")]
internal sealed class YamlFSharpUnionConverter<T> : YamlConverter<T?>
{
    // CompilationRepresentationFlags.UseNullAsTrueValue
    private const int UseNullAsTrueValue = 8;

    private readonly Func<object, int> _getTag;
    private readonly UnionCase[] _cases;
    private readonly UnionCase? _nullCase;

    public YamlFSharpUnionConverter()
    {
        if (!YamlFSharpTypes.IsUnion(typeof(T), out var fsharpCore, out _))
            throw new InvalidOperationException($"Type '{typeof(T)}' is not an F# union.");

        var fsharpType = fsharpCore.GetType("Microsoft.FSharp.Reflection.FSharpType", throwOnError: true)!;
        var fsharpValue = fsharpCore.GetType("Microsoft.FSharp.Reflection.FSharpValue", throwOnError: true)!;
        var caseType = fsharpCore.GetType("Microsoft.FSharp.Reflection.UnionCaseInfo", throwOnError: true)!;

        // The last parameter is an optional BindingFlags: null selects the public members
        _getTag = ToDelegate<object, int>(Invoke(fsharpValue.GetMethod("PreComputeUnionTagReader")!, typeof(T), null));
        var cases = (object[])Invoke(fsharpType.GetMethod("GetUnionCases")!, typeof(T), null);
        _cases = Array.ConvertAll(cases, unionCase => new UnionCase(
            (string)caseType.GetProperty("Name")!.GetValue(unionCase)!,
            (int)caseType.GetProperty("Tag")!.GetValue(unionCase)!,
            (PropertyInfo[])caseType.GetMethod("GetFields")!.Invoke(unionCase, parameters: null)!,
            ToDelegate<object, object?[]>(Invoke(fsharpValue.GetMethod("PreComputeUnionReader")!, unionCase, null)),
            ToDelegate<object?[], object?>(Invoke(fsharpValue.GetMethod("PreComputeUnionConstructor")!, unionCase, null))));

        var representsCaseAsNull = typeof(T).GetCustomAttributesData().Any(static attribute =>
            attribute.AttributeType.FullName is "Microsoft.FSharp.Core.CompilationRepresentationAttribute" &&
            attribute.ConstructorArguments is [{ Value: int flags }] &&
            (flags & UseNullAsTrueValue) != 0);
        if (representsCaseAsNull)
        {
            _nullCase = _cases.FirstOrDefault(static unionCase => unionCase.Fields.Length == 0);
        }

        static object Invoke(MethodInfo method, params object?[] arguments) => YamlReadOnlyCollectionFactory.Invoke(method, arguments);

        static Func<TArgument, TResult> ToDelegate<TArgument, TResult>(object function)
            => function.GetType().GetMethod("Invoke", [typeof(TArgument)])!.CreateDelegate<Func<TArgument, TResult>>(function);
    }

    public override T? Read(YamlReader reader)
    {
        if (reader.TryReadAlias(out var aliasValue))
            return YamlThrowHelper.CastAliasValue<T>(reader, aliasValue);

        if (reader.TokenType == YamlTokenType.Scalar)
        {
            if (YamlScalar.IsNull(reader))
            {
                if (typeof(T).IsValueType)
                    throw YamlThrowHelper.ThrowInvalidScalar(reader, $"A null value cannot be converted to '{typeof(T)}'.");

                reader.Read();
                return default;
            }

            var unionCase = GetCase(reader);
            if (unionCase.Fields.Length != 0)
                throw YamlThrowHelper.ThrowInvalidScalar(reader, $"The case '{unionCase.Name}' of '{typeof(T)}' has fields, so it must be a mapping with the key '{unionCase.Name}'.");

            var anchor = reader.Anchor;
            reader.Read();
            return Create(reader, unionCase, [], anchor);
        }

        if (reader.TokenType != YamlTokenType.StartMapping)
            throw YamlThrowHelper.ThrowExpectedMapping(reader);

        return ReadCaseWithFields(reader);
    }

    private T? ReadCaseWithFields(YamlReader reader)
    {
        var anchor = reader.Anchor;
        reader.Read();
        if (reader.TokenType != YamlTokenType.Scalar)
            throw YamlThrowHelper.ThrowExpectedScalarKey(reader);

        var unionCase = GetCase(reader);
        if (unionCase.Fields.Length == 0)
            throw YamlThrowHelper.ThrowNotSupported(reader, $"The case '{unionCase.Name}' of '{typeof(T)}' has no field, so it must be the scalar '{unionCase.Name}'.");

        reader.Read();
        var values = unionCase.Fields.Length == 1
            ? [ReadField(reader, unionCase.Fields[0])]
            : ReadFields(reader, unionCase);

        if (reader.TokenType != YamlTokenType.EndMapping)
            throw YamlThrowHelper.ThrowNotSupported(reader, $"A value of '{typeof(T)}' must be a mapping with a single key, the name of the case.");

        reader.Read();
        return Create(reader, unionCase, values, anchor);
    }

    private static object?[] ReadFields(YamlReader reader, UnionCase unionCase)
    {
        if (reader.TokenType != YamlTokenType.StartMapping)
            throw YamlThrowHelper.ThrowExpectedMapping(reader);

        var start = reader.Start;
        reader.Read();
        var values = new object?[unionCase.Fields.Length];
        var isRead = new bool[values.Length];
        while (reader.TokenType != YamlTokenType.EndMapping)
        {
            if (reader.TokenType != YamlTokenType.Scalar)
                throw YamlThrowHelper.ThrowExpectedScalarKey(reader);

            var name = reader.ScalarValue ?? "";
            var index = FindName(reader, name, unionCase.Fields, field => reader.ConvertName(field.Name));
            if (index < 0)
            {
                if (reader.Options.UnmappedMemberHandling is YamlUnmappedMemberHandling.Disallow)
                    throw YamlThrowHelper.ThrowUnmappedMember(reader, typeof(T), name);

                reader.Read();
                reader.Skip();
                continue;
            }

            if (isRead[index])
            {
                if (reader.Options.DuplicateKeyHandling is YamlDuplicateKeyHandling.Error)
                    throw YamlThrowHelper.ThrowDuplicateMappingKey(reader, name);

                if (reader.Options.DuplicateKeyHandling is YamlDuplicateKeyHandling.FirstWins)
                {
                    reader.Read();
                    reader.Skip();
                    continue;
                }
            }

            reader.Read();
            values[index] = ReadField(reader, unionCase.Fields[index]);
            isRead[index] = true;
        }

        var missingIndex = Array.IndexOf(isRead, false);
        if (missingIndex >= 0)
            throw YamlThrowHelper.ThrowMissingRequiredConstructorParameter(reader, start, typeof(T), unionCase.Fields[missingIndex].Name);

        reader.Read();
        return values;
    }

    private static object? ReadField(YamlReader reader, PropertyInfo field) => reader.GetConverter(field.PropertyType).Read(reader, field.PropertyType);

    private static T? Create(YamlReader reader, UnionCase unionCase, object?[] values, string? anchor)
    {
        var result = (T?)unionCase.Create(values);
        if (anchor is not null && result is not null)
        {
            reader.RegisterAnchor(anchor, result);
        }

        return result;
    }

    private UnionCase GetCase(YamlReader reader)
    {
        var name = reader.ScalarValue ?? "";
        var index = FindName(reader, name, _cases, static unionCase => unionCase.Name);
        return index >= 0
            ? _cases[index]
            : throw YamlThrowHelper.ThrowInvalidScalar(reader, $"'{name}' is not a case of '{typeof(T)}'.");
    }

    /// <summary>Finds an item by its exact name first, as names can differ only by case.</summary>
    private static int FindName<TItem>(YamlReader reader, string name, TItem[] items, Func<TItem, string> getName)
    {
        var index = Array.FindIndex(items, item => string.Equals(getName(item), name, StringComparison.Ordinal));
        return index >= 0 ? index : Array.FindIndex(items, item => reader.PropertyNameComparer.Equals(getName(item), name));
    }

    public override void Write(YamlWriter writer, T? value)
    {
        if (value is null)
        {
            if (_nullCase is not null)
            {
                writer.WriteString(_nullCase.Name);
            }
            else
            {
                writer.WriteNullValue();
            }

            return;
        }

        var tag = _getTag(value);
        var unionCase = Array.Find(_cases, unionCase => unionCase.Tag == tag)!;
        if (unionCase.Fields.Length == 0)
        {
            writer.WriteString(unionCase.Name);
            return;
        }

        if (!typeof(T).IsValueType && writer.TryWriteReference(value))
            return;

        var values = unionCase.GetValues(value);
        writer.WriteStartMapping();
        writer.WritePropertyName(unionCase.Name);
        if (values.Length == 1)
        {
            WriteField(writer, unionCase.Fields[0], values[0]);
        }
        else
        {
            writer.WriteStartMapping();
            for (var i = 0; i < values.Length; i++)
            {
                writer.WritePropertyName(writer.ConvertName(unionCase.Fields[i].Name));
                WriteField(writer, unionCase.Fields[i], values[i]);
            }

            writer.WriteEndMapping();
        }

        writer.WriteEndMapping();
    }

    private static void WriteField(YamlWriter writer, PropertyInfo field, object? value) => writer.GetConverter(field.PropertyType).Write(writer, value);

    private sealed record UnionCase(string Name, int Tag, PropertyInfo[] Fields, Func<object, object?[]> GetValues, Func<object?[], object?> Create);
}
