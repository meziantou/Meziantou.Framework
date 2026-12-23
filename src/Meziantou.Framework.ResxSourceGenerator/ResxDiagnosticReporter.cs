using Microsoft.CodeAnalysis;

namespace Meziantou.Framework.ResxSourceGenerator;

/// <summary>
/// Reports a problem of a resx file. The generator ignores them, and <see cref="ResxGeneratorAnalyzer"/> reports them.
/// </summary>
internal delegate void ResxDiagnosticReporter(DiagnosticDescriptor descriptor, string path, ResxPosition position, params object[] messageArgs);
