---
title: Schemas
description: Choose how untagged scalars such as yes, 0x10 or ~ are resolved, and write YAML that JSON-schema readers accept.
---

A plain scalar has no type in the YAML text: a schema decides whether `true`, `0x10`, `~` or `yes` is a boolean, a number, null or a string. YAML 1.2 defines three schemas, and the library adds one:

| [YamlSchemaKind](cref:Meziantou.Framework.Yaml.YamlSchemaKind) | Resolves |
| --- | --- |
| [Failsafe](cref:Meziantou.Framework.Yaml.YamlSchemaKind.Failsafe) | Every plain scalar is a string. |
| [Json](cref:Meziantou.Framework.Yaml.YamlSchemaKind.Json) | `null`, `true`, `false` and JSON numbers; any other plain scalar is invalid. |
| [Core](cref:Meziantou.Framework.Yaml.YamlSchemaKind.Core) (default) | The JSON values, plus `~`, `Null`, `NULL`, `True`, `TRUE`, hexadecimal and octal integers, `.inf` and `.nan`. |
| [Extended](cref:Meziantou.Framework.Yaml.YamlSchemaKind.Extended) | The core values, plus `y`, `yes` and `on` booleans, `!!timestamp`, `!!merge`, binary integers and `_` digit separators. An integer that starts with a zero is octal: see [Integers that start with a zero](#integers-that-start-with-a-zero). |

## Apply a schema when reading

By default, the built-in converters use a fast and permissive reader, whatever the schema: it accepts the core spellings of null, booleans, `.inf` and `.nan`, and also binary integers and [digit separators](#digit-separators). Set `UseSchema = true` to apply the rules of the selected schema instead:

<!-- ref:../../../tests/Meziantou.Framework.Yaml.Tests/SchemaTests.cs;region=YamlSchemaKind_Extended;format=md-fenced-code-block;dedent=true -->
```csharp
var options = new YamlSerializerOptions { UseSchema = true, Schema = YamlSchemaKind.Extended };

var values = YamlSerializer.Deserialize<Dictionary<string, object>>("enabled: yes", options);
Assert.True(values!["enabled"] is true); // true, not "yes"
```
<!-- endref -->

With `Schema = YamlSchemaKind.Json` and `UseSchema = true`, a plain scalar that is not `null`, `true`, `false` or a JSON number throws a [YamlException](cref:Meziantou.Framework.Yaml.YamlException): `name: text` is rejected, while `"name": "text"` is accepted.

An explicit `!!null`, `!!bool`, `!!int` or `!!float` tag is honored when reading into `object`, and a scalar that does not match its tag throws a [YamlException](cref:Meziantou.Framework.Yaml.YamlException). With `UseSchema = true`, the numeric types and the numeric values of the enums honor it too: `!!str 2` is a string, which is not read as a number unless the member [allows it](06-ReadingBehavior.md#numbers-in-strings).

## Digit separators

The permissive reader and the extended schema ignore the underscores of a number where [YAML 1.1](https://yaml.org/type/int.html) does: after its first digit (`1_000`, `1__0`, `1_`), or after its base prefix (`0x_0A_74_AE`). An underscore elsewhere makes the text a string, which a numeric type rejects:

| Text | Read as |
| --- | --- |
| `1_000`, `0x_FF`, `1_000.5` | a number |
| `_1`, `-_1` (before the first digit) | a string |
| `0_x10` (in the base prefix) | a string |
| `1e_2` (in the exponent) | a string |
| `0x_` (no digit) | a string |

The core and JSON schemas, which follow YAML 1.2, have no digit separators.

## Integers that start with a zero

The extended schema follows [YAML 1.1](https://yaml.org/type/int.html) for the integers: `010` is an octal number, whose value is 8. The core schema and the permissive reader follow YAML 1.2, where octal integers have the `0o` prefix and `010` is the decimal number 10. Write `0o10` to get the same value with all of them.

## Timestamps

With `UseSchema = true`, the extended schema reads a plain timestamp as a `DateTime` when the target is `object`. Its `Kind` depends on the offset of the text, and not on the time zone of the computer:

| Text | `DateTime` |
| --- | --- |
| `2001-12-14T21:59:43Z` | The time of the text, in UTC (`DateTimeKind.Utc`) |
| `2001-12-14T21:59:43+05:00` | The same instant, converted to the local time of the computer (`DateTimeKind.Local`) |
| `2001-12-14T21:59:43`, `2001-12-14` | The time of the text (`DateTimeKind.Unspecified`) |

An impossible date, such as `2001-02-30`, is read as a string.

## Write JSON-compatible YAML

With `Schema = YamlSchemaKind.Json`, the writer double-quotes every scalar that is not null, a boolean or a number: strings, keys, enum values, dates. The special floating-point values are written with an explicit `!!float` tag.

Whatever the schema, a `double`, `float` or `Half` value is written so that it reads back as a floating-point number, and a string that the reader would take for another type is quoted: see [Strings that look like other values](05-OutputFormat.md#strings-that-look-like-other-values).

## Schema classes

The schema classes [FailsafeSchema](cref:Meziantou.Framework.Yaml.Schemas.FailsafeSchema), [JsonSchema](cref:Meziantou.Framework.Yaml.Schemas.JsonSchema), [CoreSchema](cref:Meziantou.Framework.Yaml.Schemas.CoreSchema) and [ExtendedSchema](cref:Meziantou.Framework.Yaml.Schemas.ExtendedSchema), in the [Meziantou.Framework.Yaml.Schemas](cref:Meziantou.Framework.Yaml.Schemas) namespace, derive from [SchemaBase](cref:Meziantou.Framework.Yaml.Schemas.SchemaBase) and implement [IYamlSchema](cref:Meziantou.Framework.Yaml.Schemas.IYamlSchema). They expand and shorten tags, hold the rules that resolve scalars, and register tags. A [YamlValue](cref:Meziantou.Framework.Yaml.Nodes.YamlValue) of the [document object model](../05-DocumentObjectModel.md) takes one to choose the tag of its value. Their `TryParse` method that takes a type gives a value of this type, and returns `false` when the type cannot represent the scalar, such as `-5` for a `ulong` or `2001-02-30` for a `DateTime`. To build another schema, derive from one of them and override [PrepareScalarRules](cref:Meziantou.Framework.Yaml.Schemas.SchemaBase.PrepareScalarRules). The serializer itself selects its schema with [YamlSchemaKind](cref:Meziantou.Framework.Yaml.YamlSchemaKind).
