namespace Meziantou.Framework.StronglyTypedId;

public partial class StronglyTypedIdSourceGenerator
{
    private static void GenerateSystemTextJsonConverter(CSharpGeneratedFileWriter writer, AttributeInfo context)
    {
        if (!context.CanGenerateSystemTextJsonConverter())
            return;

        var idType = context.IdType;

        // Utf8JsonReader has no method to read these types
        var isReadAsText = idType is IdType.System_Int128 or IdType.System_UInt128 or IdType.System_Numerics_BigInteger or IdType.System_Half or IdType.MongoDB_Bson_ObjectId;

        WriteNewMember(writer, context, addNewLine: true, [XmlSummary("Converts ", XmlSeeCref(context.TypeName), " to and from JSON with System.Text.Json.")]);
        using (writer.BeginBlock($"{context.GetConverterModifiers(StronglyTypedIdConverters.System_Text_Json)}partial class {context.SystemTextJsonConverterTypeName} : global::System.Text.Json.Serialization.JsonConverter<{context.TypeName}>"))
        {
            // public override void WriteAsPropertyName(Utf8JsonWriter writer, [DisallowNull] Sample value, JsonSerializerOptions options)
            WriteNewMember(writer, context, addNewLine: false, InheritDocComment);
            using (writer.BeginBlock($"public override void WriteAsPropertyName(global::System.Text.Json.Utf8JsonWriter writer, {(context.SupportDisallowNullAttribute ? "[global::System.Diagnostics.CodeAnalysis.DisallowNullAttribute]" : "")}{context.TypeName} value, global::System.Text.Json.JsonSerializerOptions options)"))
            {
                writer.WriteLine("writer.WritePropertyName(value.ValueAsString);");
            }

            // public override T ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            WriteNewMember(writer, context, addNewLine: true, InheritDocComment);
            using (writer.BeginBlock($"public override {context.TypeName} ReadAsPropertyName(ref global::System.Text.Json.Utf8JsonReader reader, global::System.Type typeToConvert, global::System.Text.Json.JsonSerializerOptions options)"))
            {
                writer.WriteLine("return ParseText(reader.GetString()!);");
            }

            // public abstract void Write (System.Text.Json.Utf8JsonWriter writer, T value, System.Text.Json.JsonSerializerOptions options);
            WriteNewMember(writer, context, addNewLine: true, InheritDocComment);
            using (writer.BeginBlock($"public override void Write(global::System.Text.Json.Utf8JsonWriter writer, {context.TypeName} value, global::System.Text.Json.JsonSerializerOptions options)"))
            {
                if (context.IsReferenceType)
                {
                    using (writer.BeginBlock("if (value == null)"))
                    {
                        writer.WriteLine("writer.WriteNullValue();");
                        writer.WriteLine("return;");
                    }
                }

                if (idType == IdType.System_Boolean)
                {
                    writer.WriteLine("writer.WriteBooleanValue(value.Value);");
                }
                else if (idType is IdType.System_Int128 or IdType.System_UInt128 or IdType.System_Numerics_BigInteger or IdType.System_Half)
                {
                    writer.WriteLine("writer.WriteRawValue(value.ValueAsString);");
                }
                else if (idType is IdType.MongoDB_Bson_ObjectId)
                {
                    writer.WriteLine("writer.WriteStringValue(value.Value.ToString());");
                }
                else if (CanUseWriteNumberValue())
                {
                    writer.WriteLine("writer.WriteNumberValue(value.Value);");
                }
                else if (CanUseWriteNumberValueWithCastToInt())
                {
                    writer.WriteLine("writer.WriteNumberValue((int)value.Value);");
                }
                else if (CanUseWriteNumberValueWithCastToUInt())
                {
                    writer.WriteLine("writer.WriteNumberValue((uint)value.Value);");
                }
                else if (CanUseWriteStringValue())
                {
                    writer.WriteLine("writer.WriteStringValue(value.Value);");
                }
                else
                {
                    writer.WriteLine("global::System.Text.Json.JsonSerializer.Serialize(writer, value.Value, options);");
                }

                bool CanUseWriteNumberValue()
                {
                    return idType == IdType.System_Decimal
                        || idType == IdType.System_Double
                        || idType == IdType.System_Int32
                        || idType == IdType.System_Int64
                        || idType == IdType.System_Single
                        || idType == IdType.System_UInt32
                        || idType == IdType.System_UInt64;
                }

                bool CanUseWriteNumberValueWithCastToInt()
                {
                    return idType is IdType.System_Int16 or IdType.System_SByte;
                }

                bool CanUseWriteNumberValueWithCastToUInt()
                {
                    return idType is IdType.System_Byte or IdType.System_UInt16;
                }

                bool CanUseWriteStringValue()
                {
                    return idType == IdType.System_DateTime
                        || idType == IdType.System_DateTimeOffset
                        || idType == IdType.System_Guid
                        || idType == IdType.System_String;
                }
            }

            // public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            WriteNewMember(writer, context, addNewLine: true, InheritDocComment);
            using (writer.BeginBlock($"public override {context.TypeName} Read(ref global::System.Text.Json.Utf8JsonReader reader, global::System.Type typeToConvert, global::System.Text.Json.JsonSerializerOptions options)"))
            {
                using (writer.BeginBlock("if (reader.TokenType == global::System.Text.Json.JsonTokenType.StartObject)"))
                {
                    if (context.IsReferenceType)
                    {
                        writer.WriteLine($"{context.TypeName}? value = default;");
                    }
                    else
                    {
                        writer.WriteLine($"{context.TypeName} value = default;");
                    }

                    writer.WriteLine("bool valueRead = false;");
                    writer.WriteLine("reader.Read();");
                    using (writer.BeginBlock("while (reader.TokenType != global::System.Text.Json.JsonTokenType.EndObject)"))
                    {
                        using (writer.BeginBlock("if (!valueRead && reader.TokenType == global::System.Text.Json.JsonTokenType.PropertyName && reader.ValueTextEquals(\"Value\"))"))
                        {
                            writer.WriteLine("reader.Read();");
                            ReadValue("value = ");
                            writer.WriteLine("valueRead = true;");
                            writer.WriteLine("reader.Read();");
                        }

                        using (writer.BeginBlock("else"))
                        {
                            // Skip() throws when the reader does not have the end of the JSON text, which is the case for a stream.
                            // The serializer buffers the whole value before calling the converter. The reader of another caller can end before the object:
                            // both methods then return false without moving, so the loop would never end.
                            using (writer.BeginBlock("if (!reader.TrySkip() || !reader.Read())"))
                            {
                                writer.WriteLine("throw new global::System.Text.Json.JsonException();");
                            }
                        }
                    }

                    if (context.IsReferenceType)
                    {
                        writer.WriteLine($"#nullable disable");
                        writer.WriteLine($"return value ?? new {context.TypeName}(default({context.ValueTypeCSharpTypeName}));");
                        writer.WriteLine($"#nullable enable");
                    }
                    else
                    {
                        writer.WriteLine("return value;");
                    }
                }

                ReadValue("return ");
            }

            if (isReadAsText)
            {
                WriteNewMember(writer, context, addNewLine: true);
                using (writer.BeginBlock($"private static {context.TypeName} ReadText(ref global::System.Text.Json.Utf8JsonReader reader)"))
                {
                    using (writer.BeginBlock("if (reader.TokenType == global::System.Text.Json.JsonTokenType.String)"))
                    {
                        // GetString unescapes the text
                        writer.WriteLine("return ParseText(reader.GetString()!);");
                    }

                    if (idType is not IdType.MongoDB_Bson_ObjectId)
                    {
                        using (writer.BeginBlock("if (reader.TokenType == global::System.Text.Json.JsonTokenType.Number)"))
                        {
                            using (writer.BeginBlock("if (reader.HasValueSequence)"))
                            {
                                writer.WriteLine("return ParseText(global::System.Text.EncodingExtensions.GetString(global::System.Text.Encoding.UTF8, reader.ValueSequence));");
                            }

                            writer.WriteLine("return ParseText(global::System.Text.Encoding.UTF8.GetString(reader.ValueSpan));");
                        }
                    }

                    writer.WriteLine("throw new global::System.Text.Json.JsonException();");
                }
            }

            WriteNewMember(writer, context, addNewLine: true);
            using (writer.BeginBlock($"private static {context.TypeName} ParseText(string value)"))
            {
                using (writer.BeginBlock("try"))
                {
                    writer.WriteLine($"return {context.TypeName}.Parse(value);");
                }

                // System.Text.Json only adds the path to a JsonException, and ASP.NET Core only answers 400 for this exception.
                // Without a message, System.Text.Json writes its usual message.
                using (writer.BeginBlock("catch (global::System.Exception ex) when (ex is global::System.FormatException || ex is global::System.ArgumentException || ex is global::System.OverflowException)"))
                {
                    writer.WriteLine("throw new global::System.Text.Json.JsonException(null, ex);");
                }
            }
        }

        void ReadValue(string? left = null)
        {
            if (isReadAsText)
            {
                writer.WriteLine($"{left}ReadText(ref reader);");
            }
            else
            {
                if (idType is IdType.System_String)
                {
                    writer.WriteLine($"#nullable disable");
                }

                writer.WriteLine($"{left}new {context.TypeName}(reader.Get{context.ValueTypeShortName}());");

                if (idType is IdType.System_String)
                {
                    writer.WriteLine($"#nullable enable");
                }
            }
        }
    }
}
