using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace Meziantou.Framework.ResxSourceGenerator;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ResxGeneratorAnalyzer : DiagnosticAnalyzer
{
    internal static readonly DiagnosticDescriptor InvalidResx = new(
        id: "MFRG0001",
        title: "Couldn't parse Resx file",
        messageFormat: "Couldn't parse Resx file '{0}': {1}",
        category: "ResxGenerator",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        customTags: [WellKnownDiagnosticTags.CompilationEnd]);

    internal static readonly DiagnosticDescriptor InvalidPropertiesForResourceName = new(
        id: "MFRG0003",
        title: "Couldn't compute resource name",
        messageFormat: "Couldn't compute resource name for file '{0}'",
        category: "ResxGenerator",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        customTags: [WellKnownDiagnosticTags.CompilationEnd]);

    internal static readonly DiagnosticDescriptor InconsistentProperties = new(
        id: "MFRG0004",
        title: "Inconsistent properties",
        messageFormat: "Property '{0}' values for '{1}' are inconsistent",
        category: "ResxGenerator",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        customTags: [WellKnownDiagnosticTags.CompilationEnd]);

    internal static readonly DiagnosticDescriptor InvalidFormat = new(
        id: "MFRG0005",
        title: "Invalid format string",
        messageFormat: "The resource '{0}' of '{1}' is not a valid format string: {2}",
        category: "ResxGenerator",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        customTags: [WellKnownDiagnosticTags.CompilationEnd]);

    internal static readonly DiagnosticDescriptor InvalidType = new(
        id: "MFRG0006",
        title: "Unsupported resource type",
        messageFormat: "The type '{0}' of the resource '{1}' of '{2}' is not supported",
        category: "ResxGenerator",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        customTags: [WellKnownDiagnosticTags.CompilationEnd]);

    internal static readonly DiagnosticDescriptor InvalidName = new(
        id: "MFRG0007",
        title: "Invalid class name or namespace",
        messageFormat: "The value '{0}' of the property '{1}' for '{2}' is not a valid C# name",
        category: "ResxGenerator",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        customTags: [WellKnownDiagnosticTags.CompilationEnd]);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(
        InvalidResx,
        InvalidPropertiesForResourceName,
        InconsistentProperties,
        InvalidFormat,
        InvalidType,
        InvalidName);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationAction(AnalyzeCompilation);
    }

    private static void AnalyzeCompilation(CompilationAnalysisContext context)
    {
        var files = context.Options.AdditionalFiles.Where(ResxGeneratorCommon.IsResxFile).ToArray();
        if (files.Length == 0)
            return;

        var isNetFramework = ResxGeneratorCommon.IsNetFramework(context.Compilation);
        var options = context.Options.AnalyzerConfigOptionsProvider;
        var inputs = files.Select(file => new ResxInput(
            ResxFile.Load(file, includePositions: true, context.CancellationToken),
            ResxGeneratorCommon.GetFileOptions(options.GetOptions(file))));

        foreach (var group in ResxGeneratorCommon.GetResxGroups(inputs, ResxGeneratorCommon.GetGlobalOptions(options.GlobalOptions)))
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            var settings = ResxGeneratorCommon.GetSettings(group, context.Compilation.AssemblyName, ReportDiagnostic);
            if (settings is { GenerateResourcesType: true })
            {
                _ = ResxGeneratorCommon.GetResources(group, isNetFramework, ReportDiagnostic);
            }
        }

        void ReportDiagnostic(DiagnosticDescriptor descriptor, string path, ResxPosition position, params object[] messageArgs)
        {
            context.ReportDiagnostic(Diagnostic.Create(descriptor, CreateLocation(path, position), messageArgs));
        }

        Location CreateLocation(string path, ResxPosition position)
        {
            // The diagnostics that are about the whole file have no position
            var linePosition = new LinePosition(Math.Max(0, position.Line - 1), Math.Max(0, position.Column - 1));
            var text = position.Line > 0 ? files.First(file => file.Path == path).GetText(context.CancellationToken)?.ToString() : null;
            return Location.Create(path, new TextSpan(text is null ? 0 : GetOffset(text, linePosition), length: 0), new LinePositionSpan(linePosition, linePosition));
        }
    }

    /// <summary>
    /// Gets the offset of a position that comes from the XML reader. The lines of a <see cref="SourceText"/> are not the
    /// same: XML does not end a line at U+0085, U+2028 and U+2029.
    /// </summary>
    private static int GetOffset(string text, LinePosition position)
    {
        var offset = 0;
        for (var line = 0; line < position.Line; line++)
        {
            offset = text.AsSpan(offset).IndexOfAny('\r', '\n') is var index and >= 0 ? offset + index : text.Length;
            if (offset == text.Length)
                return offset;

            offset += text[offset] is '\r' && offset + 1 < text.Length && text[offset + 1] is '\n' ? 2 : 1;
        }

        return Math.Min(offset + position.Character, text.Length);
    }
}
