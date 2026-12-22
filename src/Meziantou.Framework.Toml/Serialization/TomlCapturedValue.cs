using System.Runtime.InteropServices;
using Meziantou.Framework.Toml.Serialization.Internal;

namespace Meziantou.Framework.Toml.Serialization;

// A value of a document that a reader moved past, to read it later with TomlReader.Create, once or several times
[StructLayout(LayoutKind.Auto)]
internal readonly record struct TomlCapturedValue(TomlDocument Document, int Row, TomlSerializerOptions Options, TomlSerializationOperationState OperationState);
