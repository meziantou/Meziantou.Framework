using Meziantou.Framework.Toml.Serialization;

namespace Meziantou.Framework.Toml.Fuzz;

#pragma warning disable MA0048 // File name must match type name: the contexts of the payload, one for each set of options

/// <summary>The source-generated metadata of the payload of <see cref="TomlTypedFuzzTarget"/>, with the default options.</summary>
[TomlSerializable(typeof(TomlTypedFuzzTarget.TypedPayload))]
internal sealed partial class TypedFuzzContext : TomlSerializerContext;

/// <summary>The source-generated metadata of the payload of <see cref="TomlTypedFuzzTarget"/>, with case-insensitive names and duplicate keys.</summary>
[TomlSourceGenerationOptions(PropertyNameCaseInsensitive = true, DuplicateKeyHandling = TomlDuplicateKeyHandling.LastWins, MappingOrder = TomlMappingOrderPolicy.Alphabetical)]
[TomlSerializable(typeof(TomlTypedFuzzTarget.TypedPayload))]
internal sealed partial class TypedFuzzCaseInsensitiveContext : TomlSerializerContext;

/// <summary>The source-generated metadata of the payload of <see cref="TomlTypedFuzzTarget"/>, with snake_case names and no unmapped member.</summary>
[TomlSourceGenerationOptions(PropertyNamingPolicy = TomlKnownNamingPolicy.SnakeCaseLower, UnmappedMemberHandling = TomlUnmappedMemberHandling.Disallow, WriteIndented = true, InlineTablePolicy = TomlInlineTablePolicy.WhenSmall)]
[TomlSerializable(typeof(TomlTypedFuzzTarget.TypedPayload))]
internal sealed partial class TypedFuzzSnakeCaseContext : TomlSerializerContext;

/// <summary>The source-generated metadata of the payload of <see cref="TomlTypedFuzzTarget"/>, which adds the values to the existing objects and collections.</summary>
[TomlSourceGenerationOptions(PreferredObjectCreationHandling = TomlObjectCreationHandling.Populate, DuplicateKeyHandling = TomlDuplicateKeyHandling.LastWins)]
[TomlSerializable(typeof(TomlTypedFuzzTarget.TypedPayload))]
internal sealed partial class TypedFuzzPopulateContext : TomlSerializerContext;
