---
title: Diagnostics
description: The errors and warnings that the analyzer of the generator reports, and how to fix them.
---

The package includes an analyzer that reports the declarations that the generator cannot handle. When it reports an error on a type, no code is generated for that type (except for MFSTID0002 and MFSTID0005), so the errors that follow (a missing `FromInt32` or `Value`) disappear once the first one is fixed.

| ID | Severity | Title |
| --- | --- | --- |
| [MFSTID0001](#mfstid0001-not-supported-type) | Error | Not supported type |
| [MFSTID0002](#mfstid0002-guid-generation-strategy-is-not-supported-by-the-target-framework) | Error | Guid generation strategy is not supported by the target framework |
| [MFSTID0003](#mfstid0003-guid-generation-strategy-is-only-applicable-to-guid) | Warning | Guid generation strategy is only applicable to Guid |
| [MFSTID0004](#mfstid0004-generic-types-are-not-supported) | Error | Generic types are not supported |
| [MFSTID0005](#mfstid0005-the-type-has-several-stronglytypedid-attributes) | Error | The type has several StronglyTypedId attributes |
| [MFSTID0006](#mfstid0006-not-supported-type-declaration) | Error | Not supported type declaration |
| [MFSTID0007](#mfstid0007-c-8-or-later-is-required) | Error | C# 8 or later is required |

## MFSTID0001: Not supported type

The underlying type of the attribute is not one of the [supported types](04-UnderlyingTypes.md#supported-types), for instance `[StronglyTypedId<TimeSpan>]`. The types that are only supported on some frameworks (`Int128`, `UInt128`, `Half`) and `ObjectId` (which needs a reference to MongoDB.Bson) are reported when they are not available.

**Fix:** use a supported type. To wrap a value of another type, write the type by hand, or store a supported representation of the value (a `long` number of ticks instead of a `TimeSpan`).

## MFSTID0002: Guid generation strategy is not supported by the target framework

`GuidGenerationStrategy = GuidGenerationStrategy.Version7` is set, on a type or in [`StronglyTypedIdDefaults`](08-AssemblyDefaults.md), but the target framework has no `Guid.CreateVersion7()`, which appeared in .NET 9.

**Fix:** target .NET 9 or later, or use `Version4` or `None`. In a project with several target frameworks, the error is reported for the older ones.

## MFSTID0003: Guid generation strategy is only applicable to Guid

`GuidGenerationStrategy` is set on an ID that does not wrap a `Guid`. The option has no effect: only `Guid` IDs have a `New()` method.

**Fix:** remove the option, or change the underlying type to `Guid`. A `GuidGenerationStrategy` set in `StronglyTypedIdDefaults` is not reported: it applies to the `Guid` IDs of the assembly only.

## MFSTID0004: Generic types are not supported

The ID is generic (`ProjectId<T>`), or nested in a generic type. The converters are registered by attributes on the ID, and an attribute argument cannot use a type parameter (CS0416), so the generator cannot register them.

**Fix:** declare the ID as a non-generic type, outside of generic types.

## MFSTID0005: The type has several StronglyTypedId attributes

The type has the generic and the non-generic attribute, or an attribute on several of its `partial` declarations. The code is generated from the first attribute, and the error is reported on the others.

**Fix:** keep one attribute.

## MFSTID0006: Not supported type declaration

The generator cannot add the members of an ID to the type, because it is one of the following:

- a `static` or an `abstract` class, which cannot be created;
- a `ref struct`, which cannot be used by the converters;
- a `file`-local type or a type nested in one: the generated code is in another file, where the type does not exist;
- a type that has the name of a generated member, such as `Value`, `Parse` or `FromInt32`: a member cannot have the name of its type (CS0542).

**Fix:** remove the modifier, or rename the type.

## MFSTID0007: C# 8 or later is required

The project uses a version of C# older than C# 8, which is the default for .NET Framework and .NET Standard 2.0. The generated code uses nullable reference types.

**Fix:** set `<LangVersion>8</LangVersion>` or a later version in the project file.
