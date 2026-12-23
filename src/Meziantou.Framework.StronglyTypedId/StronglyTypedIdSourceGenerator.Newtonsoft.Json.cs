namespace Meziantou.Framework.StronglyTypedId;

public partial class StronglyTypedIdSourceGenerator
{
    private static void GenerateNewtonsoftJsonConverter(CSharpGeneratedFileWriter writer, AttributeInfo context)
    {
        if (!context.CanGenerateNewtonsoftJsonConverter())
            return;

        var idType = context.IdType;

        WriteNewMember(writer, context, addNewLine: true, [XmlSummary("Converts ", XmlSeeCref(context.TypeName), " to and from JSON with Newtonsoft.Json.")]);
        using (writer.BeginBlock($"{context.GetConverterModifiers(StronglyTypedIdConverters.Newtonsoft_Json)}partial class {context.NewtonsoftJsonConverterTypeName} : global::Newtonsoft.Json.JsonConverter"))
        {
            WriteNewMember(writer, context, addNewLine: false, InheritDocComment);
            writer.WriteLine("public override bool CanRead => true;");

            WriteNewMember(writer, context, addNewLine: true, InheritDocComment);
            writer.WriteLine("public override bool CanWrite => true;");

            WriteNewMember(writer, context, addNewLine: true, InheritDocComment);
            writer.WriteLine($"public override bool CanConvert(global::System.Type type) => type == typeof({context.TypeName});");

            // public override void WriteJson(JsonWriter writer, object value, JsonSerializer serializer)
            WriteNewMember(writer, context, addNewLine: true, InheritDocComment);
            using (writer.BeginBlock("public override void WriteJson(global::Newtonsoft.Json.JsonWriter writer, object? value, global::Newtonsoft.Json.JsonSerializer serializer)"))
            {
                using (writer.BeginBlock("if (value == null)"))
                {
                    writer.WriteLine("writer.WriteNull();");
                }

                using (writer.BeginBlock("else"))
                {
                    if (idType is IdType.System_Half)
                    {
                        writer.WriteLine($"writer.WriteValue((float)(({context.TypeName})value).Value);");
                    }
                    else if (idType is IdType.System_Int128 or IdType.System_UInt128)
                    {
                        writer.WriteLine($"writer.WriteRawValue((({context.TypeName})value).ValueAsString);");
                    }
                    else
                    {
                        writer.WriteLine($"writer.WriteValue((({context.TypeName})value).Value);");
                    }
                }
            }

            // public override object ReadJson(JsonReader reader, Type objectType, object existingValue, JsonSerializer serializer)
            WriteNewMember(writer, context, addNewLine: true, InheritDocComment);
            using (writer.BeginBlock("public override object? ReadJson(global::Newtonsoft.Json.JsonReader reader, global::System.Type objectType, object? existingValue, global::Newtonsoft.Json.JsonSerializer serializer)"))
            {
                // The converter is called with the comment when there is one before the value
                using (writer.BeginBlock("if (reader.TokenType == global::Newtonsoft.Json.JsonToken.Comment)"))
                {
                    writer.WriteLine("ReadToken(reader);");
                }

                using (writer.BeginBlock("if (reader.TokenType == global::Newtonsoft.Json.JsonToken.StartObject)"))
                {
                    writer.WriteLine("object? value = null;");
                    writer.WriteLine("bool valueRead = false;");
                    writer.WriteLine("ReadToken(reader);");
                    using (writer.BeginBlock("while (reader.TokenType != global::Newtonsoft.Json.JsonToken.EndObject)"))
                    {
                        using (writer.BeginBlock("if (!valueRead && reader.TokenType == global::Newtonsoft.Json.JsonToken.PropertyName && ((string?)reader.Value) == \"Value\")"))
                        {
                            // Read() converts the strings that look like dates, and the numbers to double, which loses their text.
                            // The value cannot be read again once it is converted, so the reader must know the type before it reads the value.
                            writer.WriteLine(idType switch
                            {
                                IdType.System_String => "reader.ReadAsString();",
                                IdType.System_Decimal or IdType.System_DateTimeOffset => "ReadValueToken(reader, serializer);",
                                _ => "ReadToken(reader);",
                            });
                            ReadValue("value = ");
                            writer.WriteLine("valueRead = true;");
                            writer.WriteLine("ReadToken(reader);");
                        }

                        using (writer.BeginBlock("else"))
                        {
                            writer.WriteLine("reader.Skip();");
                            writer.WriteLine("ReadToken(reader);");
                        }
                    }

                    // The object may not contain the 'Value' property, in which case the default value is returned.
                    // Returning null would throw a NullReferenceException when the id is a value type.
                    using (writer.BeginBlock("if (!valueRead)"))
                    {
                        writer.WriteLine($"return default({context.TypeName});");
                    }

                    writer.WriteLine("return value;");
                }

                ReadValue("return ");
            }

            // Read() returns false at the end of a truncated text, so the loop that searches the end of the object would never end
            WriteNewMember(writer, context, addNewLine: true);
            using (writer.BeginBlock("private static void ReadToken(global::Newtonsoft.Json.JsonReader reader)"))
            {
                using (writer.BeginBlock("do"))
                {
                    using (writer.BeginBlock("if (!reader.Read())"))
                    {
                        writer.WriteLine($"throw new global::Newtonsoft.Json.JsonSerializationException(\"Unexpected end when reading {context.Name}. Path '\" + reader.Path + \"'.\");");
                    }
                }

                writer.WriteLine("while (reader.TokenType == global::Newtonsoft.Json.JsonToken.Comment);");
            }

            if (idType is IdType.System_Decimal)
            {
                WriteReadValueToken("FloatParseHandling", "reader.FloatParseHandling = global::Newtonsoft.Json.FloatParseHandling.Decimal;", condition: "");
            }
            else if (idType is IdType.System_DateTimeOffset)
            {
                // With DateTimeZoneHandling.Utc, a date without an offset is a UTC date, but only when the reader converts it to a DateTime
                WriteReadValueToken("DateParseHandling", "reader.DateParseHandling = global::Newtonsoft.Json.DateParseHandling.DateTimeOffset;", condition: "reader.DateParseHandling == global::Newtonsoft.Json.DateParseHandling.DateTime && reader.DateTimeZoneHandling != global::Newtonsoft.Json.DateTimeZoneHandling.Utc && ");
            }

            if (idType is IdType.System_String or IdType.System_Decimal or IdType.System_DateTimeOffset)
            {
                // Same rules as JsonSerializer.Deserialize to find the converter
                WriteNewMember(writer, context, addNewLine: true);
                using (writer.BeginBlock("private static bool HasCustomConverter(global::Newtonsoft.Json.JsonSerializer serializer)"))
                {
                    writer.WriteLine($"var contractConverter = serializer.ContractResolver.ResolveContract(typeof({context.ValueTypeCSharpTypeName})).Converter;");
                    using (writer.BeginBlock("if (contractConverter != null)"))
                    {
                        writer.WriteLine("return contractConverter.CanRead;");
                    }

                    using (writer.BeginBlock("foreach (var converter in serializer.Converters)"))
                    {
                        using (writer.BeginBlock($"if (converter.CanConvert(typeof({context.ValueTypeCSharpTypeName})))"))
                        {
                            writer.WriteLine("return converter.CanRead;");
                        }
                    }

                    writer.WriteLine("return false;");
                }
            }

            // Reads the value of the object form without losing its text. A custom converter gets the same token as when the value is not in an object.
            void WriteReadValueToken(string settingName, string changeSetting, string condition)
            {
                WriteNewMember(writer, context, addNewLine: true);
                using (writer.BeginBlock("private static void ReadValueToken(global::Newtonsoft.Json.JsonReader reader, global::Newtonsoft.Json.JsonSerializer serializer)"))
                {
                    writer.WriteLine($"var initialValue = reader.{settingName};");
                    using (writer.BeginBlock("try"))
                    {
                        using (writer.BeginBlock($"if ({condition}!HasCustomConverter(serializer))"))
                        {
                            writer.WriteLine(changeSetting);
                        }

                        writer.WriteLine("ReadToken(reader);");
                    }

                    if (idType is IdType.System_Decimal)
                    {
                        // The reader does not handle some of the numbers that are out of the range of a decimal, such as 1e2147483647400
                        using (writer.BeginBlock("catch (global::System.Exception ex) when (ex is global::System.OverflowException || ex is global::System.ArgumentOutOfRangeException)"))
                        {
                            WriteThrow("the number is out of range", innerException: "ex");
                        }
                    }

                    using (writer.BeginBlock("finally"))
                    {
                        writer.WriteLine($"reader.{settingName} = initialValue;");
                    }
                }
            }

            void ReadValue(string? left = null)
            {
                using (writer.BeginBlock($"if (reader.TokenType == global::Newtonsoft.Json.JsonToken.Null{(context.IsReferenceType ? "" : (" && objectType == typeof(global::System.Nullable<" + context.TypeName + ">)"))})"))
                {
                    writer.WriteLine($"{left}null;");
                }

                if (idType is IdType.System_String)
                {
                    // The reader has already converted the value, so its text is lost. An error is better than an ID that has another text.
                    using (writer.BeginBlock("else if (reader.TokenType == global::Newtonsoft.Json.JsonToken.Date)"))
                    {
                        WriteThrow("the JSON reader converted the string to a date, so its text is lost. Set JsonSerializerSettings.DateParseHandling to DateParseHandling.None");
                    }

                    using (writer.BeginBlock("else if (reader.TokenType == global::Newtonsoft.Json.JsonToken.Float && reader.Value is double)"))
                    {
                        WriteThrow("the JSON reader converted the number to a double, so its text is lost. Write the value as a JSON string, or set JsonSerializerSettings.FloatParseHandling to FloatParseHandling.Decimal");
                    }

                    // Same text as the one of a string property
                    using (writer.BeginBlock("else if (reader.Value is bool booleanValue && !HasCustomConverter(serializer))"))
                    {
                        writer.WriteLine($"{left}new {context.TypeName}(booleanValue ? \"true\" : \"false\");");
                    }
                }
                else if (idType is IdType.System_Decimal)
                {
                    // The shortest text of a double has the digits of the JSON, up to 15 digits.
                    // Converting the double to a decimal can add digits: 1.10 is 1.1000000000000000888178419700 on .NET 11.
                    using (writer.BeginBlock("else if (reader.Value is double doubleValue && !HasCustomConverter(serializer) && decimal.TryParse(doubleValue.ToString(\"R\", global::System.Globalization.CultureInfo.InvariantCulture), global::System.Globalization.NumberStyles.Float, global::System.Globalization.CultureInfo.InvariantCulture, out var decimalValue))"))
                    {
                        writer.WriteLine($"{left}new {context.TypeName}(decimalValue);");
                    }
                }

                using (writer.BeginBlock("else"))
                {
                    if (idType is IdType.System_Half)
                    {
                        writer.WriteLine($"{left}new {context.TypeName}(({context.ValueTypeCSharpTypeName})serializer.Deserialize<float>(reader));");
                    }
                    else if (idType is IdType.System_Int128 or IdType.System_UInt128)
                    {
                        writer.WriteLine("var integerValue = serializer.Deserialize<global::System.Numerics.BigInteger>(reader);");
                        using (writer.BeginBlock($"if (integerValue < {context.ValueTypeCSharpTypeName}.MinValue || integerValue > {context.ValueTypeCSharpTypeName}.MaxValue)"))
                        {
                            WriteThrow("the number is out of range");
                        }

                        writer.WriteLine($"{left}new {context.TypeName}(({context.ValueTypeCSharpTypeName})integerValue);");
                    }
                    else if (idType is IdType.MongoDB_Bson_ObjectId)
                    {
                        using (writer.BeginBlock("try"))
                        {
                            writer.WriteLine($"{left}{context.TypeName}.Parse(serializer.Deserialize<string>(reader)!);");
                        }

                        using (writer.BeginBlock("catch (global::System.FormatException ex)"))
                        {
                            WriteThrow("the value is not valid", innerException: "ex");
                        }
                    }
                    else
                    {
                        if (idType is IdType.System_String)
                        {
                            writer.WriteLine($"#nullable disable");
                        }

                        writer.WriteLine($"{left}new {context.TypeName}(serializer.Deserialize<{context.ValueTypeCSharpTypeName}>(reader));");

                        if (idType is IdType.System_String)
                        {
                            writer.WriteLine($"#nullable enable");
                        }
                    }
                }
            }

            void WriteThrow(string reason, string? innerException = null)
            {
                writer.WriteLine($"throw new global::Newtonsoft.Json.JsonSerializationException(\"Cannot read {context.Name}: {reason}. Path '\" + reader.Path + \"'.\"{(innerException is null ? "" : ", " + innerException)});");
            }
        }
    }
}
