---
title: Limitations
description: The dependencies the compiled code does not show, and the other limits of the library.
---

The library reads the compiled code, so it does not see the uses that leave no trace in it:

- **Constants**: the compiler copies the value of a `const` field and of an enum value into the code that uses it, so using `Limits.Max` gives no dependency on `Limits`. A default parameter value is a constant too.
- **`nameof`**: `nameof(Order)` is a string in the compiled code.
- **Reflection and configuration**: a type created with `Activator.CreateInstance`, found by name, or registered from a configuration file is not a dependency of the code that does it.
- **Types named in strings**: an attribute argument that names a type in a string is not a dependency. A `typeof` argument is.

Other limits:

- The types marked with `CompilerGeneratedAttribute` are not part of the architecture, including the types a source generator marks with it.
- The source locations require a portable PDB. Windows PDBs, produced by old projects with `DebugType` set to `full` or `pdbonly` on .NET Framework, give no location.
- The base types and interfaces defined outside the architecture are read from the referenced assemblies, searched in the folders of the loaded assemblies, the folders of [ReferenceSearchDirectories](cref:Meziantou.Framework.Assertions.Architecture.ArchitectureLoadOptions.ReferenceSearchDirectories), and the assemblies of the running .NET. When an assembly is not found, the hierarchy stops at the type it defines.
- The arguments of an attribute depend on the size of the enums they use, which is only written in the assembly that defines the enum. When this assembly is not found, the enum is read as an `int`, then with the other sizes until the arguments are consistent. When an attribute uses several enums that are not `int` and more than one combination is possible, its arguments are not decoded: [ConstructorArguments](cref:Meziantou.Framework.Assertions.Architecture.AttributeElement.ConstructorArguments) and [NamedArguments](cref:Meziantou.Framework.Assertions.Architecture.AttributeElement.NamedArguments) are empty, and only the type of the attribute is a dependency, not its `typeof` arguments. Add the folder of the missing assembly to [ReferenceSearchDirectories](cref:Meziantou.Framework.Assertions.Architecture.ArchitectureLoadOptions.ReferenceSearchDirectories) to read them.
- A local function that is never called, in a method that has overloads, belongs to the type and not to one of its methods: the compiled code does not tell which overload declares it. The [type rules](03-TypeRules.md) check it, the [member rules](04-MemberRules.md) do not.
