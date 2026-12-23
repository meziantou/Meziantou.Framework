using System.Runtime.InteropServices;

namespace Meziantou.Framework.Assertions.Architecture.Reading;

// Where a reference to a type is written. The name of an assembly does not identify it when the architecture has several assemblies with the same name.
// Version is the version of the referenced assembly. IsSameAssembly is true when the type is defined in Image, which is the assembly that contains the reference.
[StructLayout(LayoutKind.Auto)]
internal readonly record struct TypeReferenceOrigin(AssemblyImage? Image, Version? Version = null, bool IsSameAssembly = false);
