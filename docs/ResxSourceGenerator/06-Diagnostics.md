---
title: Diagnostics
description: The warnings reported when a .resx file cannot be processed, and how to fix them.
---

The package includes an analyzer that reports the `.resx` files the generator cannot process, with the position of the problem in the file. No class is generated for the resource of such a file, except for MFRG0005 and MFRG0006, which only affect the members of one resource. The errors that follow (a missing class, property or method) disappear once the warning is fixed.

| ID | Severity | Title |
| --- | --- | --- |
| [MFRG0001](#mfrg0001-couldnt-parse-resx-file) | Warning | Couldn't parse Resx file |
| [MFRG0003](#mfrg0003-couldnt-compute-resource-name) | Warning | Couldn't compute resource name |
| [MFRG0004](#mfrg0004-inconsistent-properties) | Warning | Inconsistent properties |
| [MFRG0005](#mfrg0005-invalid-format-string) | Warning | Invalid format string |
| [MFRG0006](#mfrg0006-unsupported-resource-type) | Warning | Unsupported resource type |
| [MFRG0007](#mfrg0007-invalid-class-name-or-namespace) | Warning | Invalid class name or namespace |

## MFRG0001: Couldn't parse Resx file

The file is not valid XML. The message gives the reason.

**Fix:** open the file in an XML editor and fix the syntax, for instance a missing closing tag or an unescaped `&` or `<` in a value.

## MFRG0003: Couldn't compute resource name

The generator could not determine the name of the embedded resource, which the `ResourceManager` needs.

**Fix:** set the `ResourceName` metadata on the `AdditionalFiles` item, or `GenerateResourcesType="false"` to generate only the names class. See [Configuration](05-Configuration.md#resource-name).

## MFRG0004: Inconsistent properties

The files of a resource, such as `Errors.resx` and `Errors.fr.resx`, have different values for the same metadata, such as `Namespace` or `ClassName`. The generator cannot choose one, so it generates nothing for the resource.

**Fix:** set the metadata on the neutral file only, or the same value on every file of the resource. A wildcard `Update`, such as `Update="Errors*.resx"`, sets it on all of them.

## MFRG0005: Invalid format string

The text of a resource contains a placeholder such as `{0}`, but `string.Format` cannot parse it, or the index of a placeholder is greater than 99. When the text is the one of the neutral file, no `Format` method is generated. When it is a localized one, the method throws a `FormatException` for this culture.

A text that has braces and no placeholder, such as a style sheet or a JSON document, is not reported, unless the resource has a `Format` method, as the method throws for this text.

The rules are the ones of the framework that the project targets: .NET Framework accepts escaped braces in the format of a placeholder, such as `{0:{{N}}}`, and .NET does not.

**Fix:** close the braces, or double the ones that are part of the text: `{{` and `}}`.

## MFRG0006: Unsupported resource type

The type of a resource is not the name of a type, or is a generic type. No property is generated for this resource.

**Fix:** fix the `type` attribute of the resource, or the type in the value of a file reference. Read a resource that has a generic type with `GetObject`.

## MFRG0007: Invalid class name or namespace

The `ClassName` or `Namespace` metadata of the file, or the `DefaultResourcesNamespace` property of the project, is not a valid C# name.

**Fix:** use letters, digits and underscores, with dots between the parts of a namespace. See [Configuration](05-Configuration.md#per-file-metadata).
