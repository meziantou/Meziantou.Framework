#!/usr/bin/env dotnet
#:sdk Meziantou.NET.Sdk
#:project ../src/Meziantou.Framework.FullPath/Meziantou.Framework.FullPath.csproj
#:project ../src/Meziantou.Framework.LLMContext/Meziantou.Framework.LLMContext.csproj
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Enumeration;
using System.Security;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Meziantou.Framework;
using Meziantou.Framework.LLMContext;

var isLlm = LLMContextDetector.IsLLMContext();

const string StepReadme = "readme";
const string StepTrimmable = "trimmable";
const string StepSlnx = "slnx";
const string StepTemplates = "templates";
const string StepBom = "bom";
const string StepSnippets = "snippets";
const string StepPublicSuffix = "public-suffix";
const string StepValidateTestProjects = "validate-testprojects";
const string StepDocs = "docs";
const string StepRef = "ref";
const string StepEmbeddedData = "embedded-data";
const string AnalyzerRulesSectionMarker = "<!-- analyzer-rules -->";
string[] defaultSteps = [StepReadme, StepTrimmable, StepSlnx, StepTemplates, StepSnippets, StepDocs, StepPublicSuffix, StepRef, StepEmbeddedData, StepBom];
string[] knownSteps = [StepReadme, StepTrimmable, StepSlnx, StepTemplates, StepSnippets, StepDocs, StepPublicSuffix, StepRef, StepEmbeddedData, StepBom, StepValidateTestProjects];
var updatedFiles = new ConcurrentQueue<string>();
var outputPath = "slnx";
var selectedSteps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--help" or "-h":
            Console.WriteLine("Usage: dotnet run ./eng/update-all.cs [-- --step <name>] [--output-path <path>]");
            Console.WriteLine("Runs source generation/update steps.");
            Console.WriteLine("Available step names:");
            Console.WriteLine("  readme, trimmable, slnx, templates, snippets, docs, public-suffix, bom, validate-testprojects, all");
            Console.WriteLine("Default order: readme -> trimmable -> slnx -> templates -> snippets -> docs -> public-suffix -> bom");
            Console.WriteLine();
            Console.WriteLine("A tool is built only when the content of a file it depends on changed since its last build. Delete");
            Console.WriteLine("artifacts/update-all/tools.json to build all of them. The --help output of the command-line tools is cached");
            Console.WriteLine($"in {MachineWideLimits.SharedDirectory / "tool-help"}, shared by the worktrees: a cached tool is not built.");
            Console.WriteLine();
            Console.WriteLine("The runs of the user on the machine (all worktrees and clones) share these limits:");
            Console.WriteLine($"  {MachineWideLimits.MaxBuildsVariable}: number of builds of the tools at the same time (default: 1)");
            Console.WriteLine($"  {MachineWideLimits.MaxProcessesVariable}: number of other processes at the same time (default: the number of processors)");
            return 0;

        case "--output-path" when i + 1 < args.Length:
            outputPath = args[++i];
            break;

        case "--step" when i + 1 < args.Length:
            selectedSteps.Add(args[++i]);
            break;

        default:
            throw new InvalidOperationException($"Unknown argument '{args[i]}'. Use --help for usage.");
    }
}

if (selectedSteps.Contains("all"))
{
    selectedSteps.Clear();
}

var rootPath = GetRepositoryRoot();

// Two runs in the same folder build the same projects and fail on the files that the other run locks (MSB3026)
using var runLock = new FileLockSemaphore(rootPath / "artifacts" / "update-all", "run", 1, "[update-all] Waiting for the other run of update-all in this folder to finish")
    .Acquire();

bool ShouldRunStep(string stepName) => selectedSteps.Count is 0 ? defaultSteps.Contains(stepName, StringComparer.OrdinalIgnoreCase) : selectedSteps.Contains(stepName);

var latestTargetFramework = GetLatestTargetFramework(rootPath);
var documentationUrls = new Lazy<SortedDictionary<string, string>?>(() => GetDocumentationUrls(rootPath), LazyThreadSafetyMode.ExecutionAndPublication);
var templatingToolProject = rootPath / "src" / "Meziantou.Framework.Templating.Tool" / "Meziantou.Framework.Templating.Tool.csproj";
var fileReferencerProject = rootPath / "src" / "Meziantou.FileReferencer" / "Meziantou.FileReferencer.csproj";
var publicSuffixGeneratorProject = rootPath / "tools" / "Meziantou.Framework.Uri.PublicSuffix.Generator" / "Meziantou.Framework.Uri.PublicSuffix.Generator.csproj";

// This script processes the --help output of the tools, so the cache of this output depends on the code that runs
var scriptPath = AppContext.GetData("EntryPointFilePath") is string entryPointFilePath ? FullPath.FromPath(entryPointFilePath) : rootPath / "eng" / "update-all.cs";
var toolHelpCache = new ToolHelpCache(MachineWideLimits.SharedDirectory / "tool-help", Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(scriptPath))));

// The tools run by the steps are built by a single 'dotnet build', so MSBuild builds their shared dependencies once.
// Concurrent builds of projects that share dependencies fail with file locks (MSB3026).
var toolsTask = Task.FromResult(new ToolSet([], new Dictionary<FullPath, ToolCommand>(), new Dictionary<FullPath, string>(), new Dictionary<FullPath, List<(string[] CommandPath, string HelpText)>>()));
if (ShouldRunStep(StepReadme) || ShouldRunStep(StepTemplates) || ShouldRunStep(StepSnippets) || ShouldRunStep(StepPublicSuffix))
{
    List<FullPath> requiredTools = [];
    if (ShouldRunStep(StepTemplates))
    {
        requiredTools.Add(templatingToolProject);
    }

    if (ShouldRunStep(StepSnippets))
    {
        requiredTools.Add(fileReferencerProject);
    }

    if (ShouldRunStep(StepPublicSuffix))
    {
        requiredTools.Add(publicSuffixGeneratorProject);
    }

    toolsTask = Task.Run(() => PrepareTools(rootPath, latestTargetFramework, requiredTools, includeCommandLineTools: ShouldRunStep(StepReadme)));
}

var tasks = new List<Task>();
if (ShouldRunStep(StepReadme))
{
    Console.WriteLine("[update-all] Running readme");
    tasks.Add(Task.Run(() => RunUpdateReadmeStep(rootPath)));
}

if (ShouldRunStep(StepTrimmable))
{
    Console.WriteLine("[update-all] Running trimmable");
    tasks.Add(Task.Run(() => RunUpdateTrimmableStep(rootPath)));
}

if (ShouldRunStep(StepSlnx))
{
    Console.WriteLine("[update-all] Running slnx");
    tasks.Add(Task.Run(() => RunUpdateProjectSlnxStep(rootPath, outputPath)));
}

if (ShouldRunStep(StepValidateTestProjects))
{
    Console.WriteLine("[update-all] Running validate-testprojects");
    tasks.Add(Task.Run(() => RunValidateTestProjectsConfigurationStep(rootPath)));
}

if (ShouldRunStep(StepTemplates))
{
    Console.WriteLine("[update-all] Running templates");
    tasks.Add(Task.Run(() => RunTemplateStep(rootPath)));
}

if (ShouldRunStep(StepSnippets))
{
    Console.WriteLine("[update-all] Running snippets");
    tasks.Add(Task.Run(() => RunUpdateSnippetsStep(rootPath)));
}

if (ShouldRunStep(StepDocs))
{
    Console.WriteLine("[update-all] Running docs");
    tasks.Add(Task.Run(() => RunValidateDocumentationPackageIdsStep(rootPath)));
}

if (ShouldRunStep(StepPublicSuffix))
{
    Console.WriteLine("[update-all] Running public-suffix");
    tasks.Add(Task.Run(() => RunValidatePublicSuffixListStep(rootPath)));
}

if (ShouldRunStep(StepRef))
{
    Console.WriteLine("[update-all] Running ref");
    tasks.Add(Task.Run(() => RunDeleteStaleRefFilesStep(rootPath)));
}

if (ShouldRunStep(StepEmbeddedData))
{
    Console.WriteLine("[update-all] Running embedded-data");
    tasks.Add(Task.Run(() => RunUpdateEmbeddedDataStep(rootPath)));
}

await Task.WhenAll(tasks);

// Normalizes the files that the other steps write
if (ShouldRunStep(StepBom))
{
    Console.WriteLine("[update-all] Running bom");
    RunUpdateBomStep(rootPath);
}

if (selectedSteps.Count > 0)
{
    foreach (var step in selectedSteps)
    {
        if (!knownSteps.Contains(step, StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Unknown step '{step}'. Use --help to list valid steps.");
        }
    }
}

if (!updatedFiles.IsEmpty)
{
    Console.WriteLine("One or more steps reported errors, you can fix them and re-run the tool to check that all steps are successful.");
    Console.WriteLine("dotnet run ./eng/update-all.cs");

    // Each step reports a failure by adding the file it failed on or updated, so the list says what failed
    Console.WriteLine("Updated files or files with errors:");
    foreach (var file in updatedFiles.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
    {
        Console.WriteLine($"- {file}");
    }

    if (!isLlm)
    {
        Console.WriteLine("git diff:");
        var psi = new ProcessStartInfo("git", ["--no-pager", "diff", "--ws-error-highlight=all"])
        {
            UseShellExecute = false,
        };

        using var process = Process.Start(psi)!;
        process.WaitForExit();
    }

    return 1;
}

return 0;

async Task RunTemplateStep(FullPath rootPath)
{
    var templatesRootPath = rootPath / "src";
    var templateFiles = Directory.EnumerateFiles(templatesRootPath, "*.tt", SearchOption.AllDirectories)
        .Select(FullPath.FromPath)
        .OrderBy(path => path.Value, StringComparer.Ordinal)
        .ToArray();

    if (templateFiles.Length is 0)
        return;

    var templatingTool = (await toolsTask).Commands[templatingToolProject];

    // Each process of the tool loads Roslyn to compile the code of its templates, so a single process transforms all of them
    Console.WriteLine($"[update-all] Transforming {templateFiles.Length} templates");
    if (TransformTemplates(templateFiles, retryDelays: []) is 0)
        return;

    // Transform the templates one by one to find the ones that fail
    foreach (var templateFile in templateFiles)
    {
        var relativeTemplatePath = templateFile.MakePathRelativeTo(rootPath);
        Console.WriteLine($"[update-all] Transforming {relativeTemplatePath}");
        if (TransformTemplates([templateFile], retryDelays: [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15)]) is not 0)
        {
            updatedFiles.Enqueue(relativeTemplatePath);
        }
    }

    int TransformTemplates(FullPath[] files, TimeSpan[] retryDelays)
    {
        return RunProcessAndReturnExitCodeWithRetry(
            rootPath,
            templatingTool.FileName,
            [
                .. templatingTool.Arguments,
                .. files.SelectMany(file => (string[])["--input", file.Value]),
                "--start-code-block-delimiter",
                "<#",
                "--end-code-block-delimiter",
                "#>",
                "--output-encoding",
                "utf8",
                "--line-ending",
                "LF",
            ],
            retryDelays);
    }
}

// Fills the code examples of the XML documentation and of the readme files from regions of tests and samples, and
// the other file references of the repository, using Meziantou.FileReferencer, built from the sources of the repository
async Task RunUpdateSnippetsStep(FullPath rootPath)
{
    var fileReferencer = (await toolsTask).Commands[fileReferencerProject];
    var psi = new ProcessStartInfo(fileReferencer.FileName)
    {
        UseShellExecute = false,
        WorkingDirectory = rootPath,
        RedirectStandardOutput = true,
        Environment = { ["TERM"] = "dumb" },
    };

    foreach (var argument in (string[])[.. fileReferencer.Arguments, ".", "--git-tracked-only"])
    {
        psi.ArgumentList.Add(argument);
    }

    foreach (var line in File.ReadLines(rootPath / "eng" / "file-references-exclusions.txt"))
    {
        if (line is "" or ['#', ..])
            continue;

        psi.ArgumentList.Add("--exclude");
        psi.ArgumentList.Add(line);
    }

    // The tool reports each file it rewrites on the standard output. Errors go to the standard error, which is not redirected.
    const string UpdatedFilePrefix = "Updating file ";
    using var slot = MachineWideLimits.Processes.Acquire();
    using var process = Process.Start(psi)!;
    while (process.StandardOutput.ReadLine() is { } line)
    {
        if (line.StartsWith(UpdatedFilePrefix, StringComparison.Ordinal))
        {
            var relativePath = (rootPath / line[UpdatedFilePrefix.Length..]).MakePathRelativeTo(rootPath);
            Console.WriteLine($"[update-snippets] Updated {relativePath}");
            updatedFiles.Enqueue(relativePath);
        }
    }

    process.WaitForExit();
    if (process.ExitCode is not 0)
    {
        Console.WriteLine("ERROR: Some file references are invalid, see the errors above");
        updatedFiles.Enqueue("(invalid file references)");
    }
}

// The build writes the public API of each library to ref/<AssemblyName>.cs, but never deletes a file, because all the
// projects share the folder. Deletes the files whose assembly is not built by a project of src/ anymore (renamed or removed project).
void RunDeleteStaleRefFilesStep(FullPath rootPath)
{
    var refPath = rootPath / "ref";
    if (!Directory.Exists(refPath))
        return;

    var assemblyNames = new HashSet<string>(StringComparer.Ordinal);
    foreach (var csproj in Directory.EnumerateFiles(rootPath / "src", "*.csproj", SearchOption.AllDirectories))
    {
        var assemblyName = XDocument.Load(csproj).Root?.Descendants("AssemblyName").LastOrDefault()?.Value.Trim();
        if (assemblyName is not null && assemblyName.Contains("$(", StringComparison.Ordinal))
        {
            // The name depends on MSBuild properties: the files of the projects cannot be known without evaluating them
            Console.WriteLine($"[update-ref] Skipped: the assembly name of '{FullPath.FromPath(csproj).MakePathRelativeTo(rootPath)}' uses MSBuild properties");
            return;
        }

        assemblyNames.Add(string.IsNullOrEmpty(assemblyName) ? Path.GetFileNameWithoutExtension(csproj) : assemblyName);
    }

    foreach (var file in Directory.EnumerateFiles(refPath, "*.cs", SearchOption.TopDirectoryOnly))
    {
        if (!assemblyNames.Contains(Path.GetFileNameWithoutExtension(file)))
        {
            var relativePath = FullPath.FromPath(file).MakePathRelativeTo(rootPath);
            File.Delete(file);
            Console.WriteLine($"[update-ref] Deleted {relativePath}: no project of src/ builds this assembly");
            updatedFiles.Enqueue(relativePath);
        }
    }
}

// Checks that the rules embedded in Meziantou.Framework.Uri and Meziantou.Framework.WebPlatform are generated from the public
// suffix list they share. Regenerating them needs the network and bumps the package version, so this step only checks.
async Task RunValidatePublicSuffixListStep(FullPath rootPath)
{
    var generator = (await toolsTask).Commands[publicSuffixGeneratorProject];
    var exitCode = RunProcessAndReturnExitCode(rootPath, generator.FileName, [.. generator.Arguments, "--check"]);
    if (exitCode is not 0)
    {
        Console.WriteLine("ERROR: The public suffix list of Meziantou.Framework.Uri or Meziantou.Framework.WebPlatform is out of date. Run 'dotnet run --project tools/Meziantou.Framework.Uri.PublicSuffix.Generator'");
        updatedFiles.Enqueue("common/PublicSuffixRules.g.cs");
    }
}

void RunUpdateBomStep(FullPath rootPath)
{
    var srcRootPath = rootPath / "src";

    string[] extensions = ["*.cs", "*.csproj", "*.fsproj", "*.proj", "*.props", "*.targets", "*.save", "*.slnx", "*.ps1", "*.yml", "*.yaml", "*.md", "*.json"];
    var files = extensions.SelectMany(ext => Directory.EnumerateFiles(srcRootPath, ext, SearchOption.AllDirectories));

    Parallel.ForEach(files, file =>
    {
        try
        {
            var content = File.ReadAllBytes(file);
            using var stream = new MemoryStream(content);
            using var reader = new StreamReader(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true), detectEncodingFromByteOrderMarks: true, bufferSize: 4096, leaveOpen: true);
            var text = reader.ReadToEnd();

            var normalizedContent = Encoding.UTF8.GetBytes(text.ReplaceLineEndings("\n"));
            if (content.AsSpan().SequenceEqual(normalizedContent))
            {
                return;
            }

            Console.WriteLine($"WARNING: File {file} contains a BOM or invalid line endings. Normalizing it.");
            File.WriteAllBytes(file, normalizedContent);
            updatedFiles.Enqueue(FullPath.FromPath(file).MakePathRelativeTo(rootPath));
        }
        catch (Exception ex)
        {
            Console.WriteLine($"ERROR: Failed to process {file}: {ex.Message}");
            throw;
        }
    });
}

// Writes the files that the libraries compile as ReadOnlySpan<byte> properties instead of embedding them as resources.
// A constant byte array returned as a ReadOnlySpan<byte> is data of the assembly image (an RVA field): reading it
// allocates and copies nothing, and the trimmer removes it with the code that reads it, while it keeps every embedded
// resource. The generated files are committed, so SourceLink does not embed them in the PDB, which is embedded in the
// assembly. The HSTS preload list (HstsPreloadData.g.cs) is written the same way by tools/Meziantou.Framework.Http.Hsts.Generator.
void RunUpdateEmbeddedDataStep(FullPath rootPath)
{
    var pdfFontsPath = rootPath / "src" / "Meziantou.Framework.Pdf" / "Rendering" / "Fonts";
    var pdfTextPath = rootPath / "src" / "Meziantou.Framework.Pdf" / "Text";
    (FullPath Output, string Namespace, string ClassName, FullPath[] Sources)[] outputs =
    [
        (pdfTextPath / "CidCollectionData.g.cs", "Meziantou.Framework.Pdf.Text", "CidCollectionData",
            [.. Directory.GetFiles(pdfTextPath / "CharacterCollections", "*.bin").Order(StringComparer.Ordinal).Select(FullPath.FromPath)]),
        (pdfFontsPath / "SubstitutionFontData.g.cs", "Meziantou.Framework.Pdf.Rendering.Fonts", "SubstitutionFontData",
            [.. Directory.GetFiles(pdfFontsPath / "Substitution", "*.woff2").Order(StringComparer.Ordinal).Select(FullPath.FromPath)]),
    ];

    foreach (var (output, ns, className, sources) in outputs)
    {
        var sb = new StringBuilder();
        sb.Append("// <auto-generated />\n");
        sb.Append("// Generated by eng/update-all.cs (step embedded-data). Do not edit.\n");
        sb.Append("#nullable enable\n\n");
        sb.Append("namespace ").Append(ns).Append(";\n\n");
        sb.Append("internal static partial class ").Append(className).Append("\n{\n");
        for (var i = 0; i < sources.Length; i++)
        {
            if (i > 0)
            {
                sb.Append('\n');
            }

            // The name of the file in PascalCase: LiberationSans-Bold.woff2 is LiberationSansBoldBytes
            var source = sources[i];
            var name = string.Concat(Path.GetFileNameWithoutExtension(source.Name).Split(['-', '.', '_'], StringSplitOptions.RemoveEmptyEntries).Select(part => char.ToUpperInvariant(part[0]) + part[1..]));
            var bytes = File.ReadAllBytes(source);
            sb.Append("    // ").Append(source.MakePathRelativeTo(rootPath).Replace('\\', '/')).Append(", ").Append(bytes.Length.ToString(CultureInfo.InvariantCulture)).Append(" bytes\n");
            sb.Append("    internal static global::System.ReadOnlySpan<byte> ").Append(name).Append("Bytes => new byte[]\n    {\n");

            // Decimal values without spaces keep the file about half the size of hexadecimal ones
            for (var offset = 0; offset < bytes.Length; offset += 64)
            {
                sb.Append("        ");
                foreach (var value in bytes.AsSpan(offset, Math.Min(64, bytes.Length - offset)))
                {
                    sb.Append(value.ToString(CultureInfo.InvariantCulture)).Append(',');
                }

                sb.Append('\n');
            }

            sb.Append("    };\n");
        }

        sb.Append("}\n");

        var content = sb.ToString();
        if (File.Exists(output) && File.ReadAllText(output) == content)
            continue;

        Console.WriteLine($"Updating {output.MakePathRelativeTo(rootPath)}");
        File.WriteAllText(output, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        updatedFiles.Enqueue(output.MakePathRelativeTo(rootPath));
    }
}

void RunUpdateTrimmableStep(FullPath rootPath)
{
    var srcPath = rootPath / "src";
    var trimmableCsprojPath = rootPath / "eng" / "Trimmable" / "Trimmable.csproj";
    var trimmableWpfCsprojPath = rootPath / "eng" / "Trimmable.Wpf" / "Trimmable.Wpf.csproj";
    var trimmableDir = trimmableCsprojPath.Parent;

    var trimmableProjects = new List<string>();
    foreach (var csproj in Directory.EnumerateFiles(srcPath, "*.csproj", SearchOption.AllDirectories))
    {
        var doc = XDocument.Load(csproj);
        // src/Directory.Build.props sets IsTrimmable to true unless the project sets it to false
        var isTrimmable = !(doc.Root?.Descendants("IsTrimmable").Any(e => string.Equals(e.Value, "false", StringComparison.OrdinalIgnoreCase)) ?? false);
        if (isTrimmable)
        {
            var skipValidation = doc.Root?.Descendants("SkipTrimmableValidation").Any(e => string.Equals(e.Value, "true", StringComparison.OrdinalIgnoreCase)) ?? false;
            if (!skipValidation)
            {
                trimmableProjects.Add(csproj);
            }
        }
    }

    var wpfReferencedProjectNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    if (File.Exists(trimmableWpfCsprojPath))
    {
        var wpfDoc = XDocument.Load(trimmableWpfCsprojPath);
        var wpfDir = trimmableWpfCsprojPath.Parent;
        foreach (var projRef in wpfDoc.Descendants("ProjectReference"))
        {
            var include = projRef.Attribute("Include")?.Value;
            if (include is not null)
            {
                string refFullPath = wpfDir / include;
                wpfReferencedProjectNames.Add(Path.GetFileNameWithoutExtension(refFullPath));
            }
        }
    }

    var projectsForTrimmable = trimmableProjects
        .Where(p => !wpfReferencedProjectNames.Contains(Path.GetFileNameWithoutExtension(p)))
        .OrderBy(p => Path.GetFileNameWithoutExtension(p), StringComparer.Ordinal)
        .ToList();

    var lf = "\n";
    var sb = new StringBuilder();
    sb.Append($"<Project Sdk=\"Meziantou.NET.Sdk\">{lf}");
    sb.Append(lf);
    sb.Append($"  <PropertyGroup>{lf}");
    sb.Append($"    <OutputType>Exe</OutputType>{lf}");
    sb.Append($"    <TargetFramework>$(LatestTargetFramework)</TargetFramework>{lf}");
    sb.Append($"    <IncludeDefaultTestReferences>false</IncludeDefaultTestReferences>{lf}");
    sb.Append(lf);
    sb.Append($"    <TrimmerSingleWarn>false</TrimmerSingleWarn>{lf}");
    sb.Append($"    <PublishTrimmed>true</PublishTrimmed>{lf}");
    sb.Append($"    <TrimMode>full</TrimMode>{lf}");
    sb.Append($"    <ExcludeFromGeneratedSlnx>true</ExcludeFromGeneratedSlnx>{lf}");
    sb.Append($"  </PropertyGroup>{lf}");
    sb.Append(lf);
    sb.Append($"  <ItemGroup>{lf}");

    foreach (var proj in projectsForTrimmable)
    {
        var relativePath = FullPath.FromPath(proj).MakePathRelativeTo(trimmableDir).Replace('/', '\\');
        sb.Append($"    <ProjectReference Include=\"{relativePath}\" />{lf}");
    }

    sb.Append($"  </ItemGroup>{lf}");
    sb.Append(lf);
    sb.Append($"  <ItemGroup>{lf}");

    foreach (var proj in projectsForTrimmable)
    {
        var assemblyName = Path.GetFileNameWithoutExtension(proj);
        sb.Append($"    <TrimmerRootAssembly Include=\"{assemblyName}\" />{lf}");
    }

    sb.Append($"  </ItemGroup>{lf}");
    sb.Append(lf);
    sb.Append($"  <Import Project=\"..\\Trimmable.targets\" />{lf}");
    sb.Append($"</Project>{lf}");

    var newContent = sb.ToString();

    var existingContent = "";
    if (File.Exists(trimmableCsprojPath))
    {
        var existingBytes = File.ReadAllBytes(trimmableCsprojPath);
        var offset = 0;
        if (existingBytes is [0xEF, 0xBB, 0xBF, ..])
        {
            offset = 3;
        }

        existingContent = Encoding.UTF8.GetString(existingBytes, offset, existingBytes.Length - offset);
    }

    var normalizedExisting = existingContent.Replace("\r\n", "\n", StringComparison.Ordinal);

    if (normalizedExisting != newContent)
    {
        File.WriteAllText(trimmableCsprojPath, newContent, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        updatedFiles.Enqueue("eng/Trimmable/Trimmable.csproj");
        Console.WriteLine("WARNING: eng/Trimmable/Trimmable.csproj was not up-to-date");
    }
}

void RunUpdateProjectSlnxStep(FullPath rootPath, string outputPath)
{
    var srcRootPath = rootPath / "src";
    var testsRootPath = rootPath / "tests";
    var toolsRootPath = rootPath / "tools";
    var outputRootPath = rootPath / outputPath;
    var mainSolutionPath = rootPath / "Meziantou.Framework.slnx";

    var srcProjects = GetProjectFiles(srcRootPath);
    var testsProjects = GetProjectFiles(testsRootPath);
    testsProjects.AddRange(GetProjectFiles(rootPath / "fuzz"));
    var toolsProjects = GetProjectFiles(toolsRootPath);

    var solutionFolderByProjectPath = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    if (File.Exists(mainSolutionPath))
    {
        var mainDoc = XDocument.Load(mainSolutionPath);
        var solutionElement = mainDoc.Root;
        if (solutionElement is not null)
        {
            foreach (var folderElement in solutionElement.Elements("Folder"))
            {
                var folderName = folderElement.Attribute("Name")?.Value;
                if (string.IsNullOrWhiteSpace(folderName))
                    continue;

                foreach (var projectElement in folderElement.Elements("Project"))
                {
                    var projectPath = projectElement.Attribute("Path")?.Value;
                    if (projectPath is null)
                        continue;

                    string fullPath = rootPath / projectPath;
                    if (File.Exists(fullPath))
                    {
                        solutionFolderByProjectPath[fullPath] = folderName;
                    }
                }
            }
        }
    }

    var srcProjectSet = new HashSet<string>(srcProjects, StringComparer.OrdinalIgnoreCase);
    var testsProjectSet = new HashSet<string>(testsProjects, StringComparer.OrdinalIgnoreCase);
    var projectReferencesCache = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

    (string SrcName, string ToolName)[] toolProjectsBySrcName =
    [
        ("Meziantou.Framework.Fonts", "Meziantou.Framework.Fonts.StandardFonts.Generator"),
        ("Meziantou.Framework.Globalization.Dates", "Meziantou.Framework.Globalization.Data.Generator"),
        ("Meziantou.Framework.Globalization.DisplayNames", "Meziantou.Framework.Globalization.Data.Generator"),
        ("Meziantou.Framework.Globalization.Lists", "Meziantou.Framework.Globalization.Data.Generator"),
        ("Meziantou.Framework.Globalization.Locales", "Meziantou.Framework.Globalization.Data.Generator"),
        ("Meziantou.Framework.Globalization.PluralRules", "Meziantou.Framework.Globalization.Data.Generator"),
        ("Meziantou.Framework.Globalization.RelativeTime", "Meziantou.Framework.Globalization.Data.Generator"),
        ("Meziantou.Framework.Globalization.Units", "Meziantou.Framework.Globalization.Data.Generator"),
        ("Meziantou.Framework.HtmlToMarkdown", "Meziantou.Framework.HtmlToMarkdown.Emoji.Generator"),
        ("Meziantou.Framework.Http.Hsts", "Meziantou.Framework.Http.Hsts.Generator"),
        ("Meziantou.Framework.JavaScriptEngine", "Meziantou.Framework.Globalization.Data.Generator"),
        ("Meziantou.Framework.Unicode", "Meziantou.Framework.Unicode.Generator"),
        ("Meziantou.Framework.Uri", "Meziantou.Framework.Uri.PublicSuffix.Generator"),
        ("Meziantou.Framework.WebPlatform", "Meziantou.Framework.Uri.PublicSuffix.Generator"),
        ("Meziantou.Framework.WebPlatform", "Meziantou.Framework.WebPlatform.Analyzers"),
        ("Meziantou.Framework.WebPlatform", "Meziantou.Framework.WebPlatform.ChromiumDiff"),
        ("Meziantou.Framework.WebPlatform", "Meziantou.Framework.WebPlatform.SpecGen"),
        ("Meziantou.Framework.WebPlatform", "Meziantou.Framework.WebPlatform.SpecUpdate"),
    ];

    var srcProjectByName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    foreach (var project in srcProjects)
    {
        srcProjectByName[Path.GetFileNameWithoutExtension(project)] = project;
    }

    var toolsBySrcProject = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
    foreach (var project in srcProjects)
    {
        toolsBySrcProject[project] = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    }

    foreach (var toolProject in toolsProjects)
    {
        var toolProjectName = Path.GetFileNameWithoutExtension(toolProject);
        foreach (var (srcName, toolName) in toolProjectsBySrcName)
        {
            if (!string.Equals(toolName, toolProjectName, StringComparison.OrdinalIgnoreCase))
                continue;

            if (srcProjectByName.TryGetValue(srcName, out var srcProject))
            {
                toolsBySrcProject[srcProject].Add(toolProject);
            }
        }
    }

    var testsBySrcProject = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
    foreach (var project in srcProjects)
    {
        testsBySrcProject[project] = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    }

    foreach (var testProject in testsProjects.Where(project => !IsExcludedProject(project)))
    {
        foreach (var reference in GetProjectReferencesInSet(testProject, srcProjectSet))
        {
            testsBySrcProject[reference].Add(testProject);
        }
    }

    if (!Directory.Exists(outputRootPath))
    {
        Directory.CreateDirectory(outputRootPath);
    }

    var generatedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    var allProjectSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    allProjectSet.UnionWith(srcProjectSet);
    allProjectSet.UnionWith(testsProjectSet);
    allProjectSet.UnionWith(toolsProjects);

    foreach (var project in srcProjects.OrderBy(p => p, StringComparer.Ordinal))
    {
        var fileName = $"{Path.GetFileNameWithoutExtension(project)}.slnx";
        var outputFile = outputRootPath / fileName;
        generatedFiles.Add(outputFile);

        var allProjectsToInclude = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { project };
        foreach (var dependency in GetTransitiveReferences(project, srcProjectSet))
        {
            allProjectsToInclude.Add(dependency);
        }

        foreach (var testProject in testsBySrcProject[project])
        {
            allProjectsToInclude.Add(testProject);
            foreach (var dependency in GetTransitiveReferences(testProject, testsProjectSet))
            {
                allProjectsToInclude.Add(dependency);
            }
        }

        foreach (var toolProject in toolsBySrcProject[project])
        {
            allProjectsToInclude.Add(toolProject);
        }

        var expanded = new HashSet<string>(allProjectsToInclude, StringComparer.OrdinalIgnoreCase);
        foreach (var included in allProjectsToInclude)
        {
            foreach (var dep in GetTransitiveReferences(included, allProjectSet))
            {
                expanded.Add(dep);
            }
        }

        var projectsByFolder = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        AddProjectsToFolders(projectsByFolder, expanded);

        var content = GenerateSlnx(outputFile, projectsByFolder);
        WriteIfChanged(outputFile, content);
    }

    if (Directory.Exists(outputRootPath))
    {
        foreach (var file in Directory.EnumerateFiles(outputRootPath, "*.slnx"))
        {
            if (!generatedFiles.Contains(file))
            {
                File.Delete(file);
            }
        }
    }

    UpdateMainSolution();

    List<string> GetProjectFiles(string rootDir)
    {
        if (!Directory.Exists(rootDir))
            return [];

        var result = new List<string>();
        result.AddRange(Directory.EnumerateFiles(rootDir, "*.csproj", SearchOption.AllDirectories));
        result.AddRange(Directory.EnumerateFiles(rootDir, "*.fsproj", SearchOption.AllDirectories));
        return result;
    }

    List<string> GetProjectReferences(string projectPath)
    {
        if (projectReferencesCache.TryGetValue(projectPath, out var cached))
            return cached;

        List<string> references;
        try
        {
            var doc = XDocument.Load(projectPath);
            references = [];
            foreach (var projRef in doc.Descendants("ProjectReference"))
            {
                var include = projRef.Attribute("Include")?.Value;
                if (string.IsNullOrEmpty(include))
                    continue;

                var normalizedInclude = include.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
                var candidatePath = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(projectPath)!, normalizedInclude));
                if (!File.Exists(candidatePath))
                    continue;

                references.Add(candidatePath);
            }
        }
        catch
        {
            references = [];
        }

        projectReferencesCache[projectPath] = references;
        return references;
    }

    List<string> GetProjectReferencesInSet(string projectPath, HashSet<string> projectSet)
    {
        return GetProjectReferences(projectPath).Where(r => projectSet.Contains(r)).ToList();
    }

    HashSet<string> GetTransitiveReferences(string projectPath, HashSet<string> projectSet)
    {
        var queue = new Queue<string>();
        foreach (var reference in GetProjectReferencesInSet(projectPath, projectSet))
        {
            queue.Enqueue(reference);
        }

        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (!result.Add(current))
                continue;

            foreach (var reference in GetProjectReferencesInSet(current, projectSet))
            {
                queue.Enqueue(reference);
            }
        }

        return result;
    }

    string GetFolderForProject(string projectFullPath)
    {
        if (solutionFolderByProjectPath.TryGetValue(projectFullPath, out var folderName))
            return folderName;

        var relativePathFromRoot = FullPath.FromPath(projectFullPath).MakePathRelativeTo(rootPath).Replace('\\', '/');
        return relativePathFromRoot switch
        {
            _ when relativePathFromRoot.StartsWith("src/", StringComparison.Ordinal) => "/src/",
            _ when relativePathFromRoot.StartsWith("tests/SourceGenerators/", StringComparison.Ordinal) => "/tests/SourceGenerators/",
            _ when relativePathFromRoot.StartsWith("tests/", StringComparison.Ordinal) => "/tests/",
            _ when relativePathFromRoot.StartsWith("fuzz/", StringComparison.Ordinal) => "/fuzz/",
            _ when relativePathFromRoot.StartsWith("tools/", StringComparison.Ordinal) => "/tools/",
            _ when relativePathFromRoot.StartsWith("samples/", StringComparison.Ordinal) => "/samples/",
            _ when relativePathFromRoot.StartsWith("benchmarks/", StringComparison.Ordinal) => "/benchmarks/",
            _ => "/other/",
        };
    }

    void AddProjectsToFolders(Dictionary<string, List<string>> projectsByFolder, HashSet<string> projects)
    {
        foreach (var project in projects)
        {
            var folder = GetFolderForProject(project);
            if (!projectsByFolder.TryGetValue(folder, out var list))
            {
                list = [];
                projectsByFolder[folder] = list;
            }

            list.Add(project);
        }
    }

    string GenerateSlnx(string outputFile, Dictionary<string, List<string>> projectsByFolder)
    {
        var outputDir = FullPath.FromPath(outputFile).Parent;
        var sb = new StringBuilder();
        sb.Append("<Solution>\n");

        foreach (var folder in projectsByFolder.Keys.OrderBy(f => f, StringComparer.Ordinal))
        {
            var projects = projectsByFolder[folder];
            sb.Append("  <Folder Name=\"").Append(folder).Append("\">\n");

            var relativePaths = new List<string>(projects.Count);
            foreach (var project in projects)
            {
                relativePaths.Add(FullPath.FromPath(project).MakePathRelativeTo(outputDir).Replace('\\', '/'));
            }

            relativePaths.Sort(StringComparer.Ordinal);
            foreach (var relativePath in relativePaths)
            {
                sb.Append("    <Project Path=\"").Append(relativePath).Append("\" />\n");
            }

            sb.Append("  </Folder>\n");
        }

        sb.Append("</Solution>\n");
        return sb.ToString();
    }

    void WriteIfChanged(string path, string content)
    {
        if (File.Exists(path))
        {
            var existing = File.ReadAllText(path);
            if (string.Equals(existing, content, StringComparison.Ordinal))
                return;
        }

        File.WriteAllText(path, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        updatedFiles.Enqueue(FullPath.FromPath(path).MakePathRelativeTo(rootPath));
    }

    void UpdateMainSolution()
    {
        var allDiskProjects = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dir in new[] { "src", "tests", "fuzz", "tools", "samples", "benchmarks" })
        {
            allDiskProjects.UnionWith(GetProjectFiles(rootPath / dir));
        }

        if (!File.Exists(mainSolutionPath))
            return;

        var doc = XDocument.Load(mainSolutionPath);
        var solutionElement = doc.Root;
        if (solutionElement is null)
            return;

        var projectsInSlnx = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var folderElement in solutionElement.Elements("Folder"))
        {
            foreach (var projectElement in folderElement.Elements("Project").ToList())
            {
                var projectPath = projectElement.Attribute("Path")?.Value;
                if (projectPath is null)
                    continue;

                string fullPath = rootPath / projectPath;
                if (File.Exists(fullPath))
                {
                    projectsInSlnx.Add(fullPath);
                }
                else
                {
                    projectElement.Remove();
                }
            }
        }

        foreach (var projectOnDisk in allDiskProjects)
        {
            if (projectsInSlnx.Contains(projectOnDisk))
                continue;

            var relativePath = FullPath.FromPath(projectOnDisk).MakePathRelativeTo(rootPath).Replace('\\', '/');
            var folderName = GetMainSlnxFolder(relativePath);

            var folderElement = solutionElement.Elements("Folder")
                .FirstOrDefault(f => string.Equals(f.Attribute("Name")?.Value, folderName, StringComparison.Ordinal));

            if (folderElement is null)
            {
                folderElement = new XElement("Folder", new XAttribute("Name", folderName));
                solutionElement.Add(folderElement);
            }

            folderElement.Add(new XElement("Project", new XAttribute("Path", relativePath)));
        }

        foreach (var folderElement in solutionElement.Elements("Folder"))
        {
            var fileElements = folderElement.Elements("File").ToList();
            var projectElements = folderElement.Elements("Project").ToList();

            foreach (var elem in fileElements)
                elem.Remove();
            foreach (var elem in projectElements)
                elem.Remove();

            foreach (var fileElem in fileElements.OrderBy(f => f.Attribute("Path")?.Value, StringComparer.OrdinalIgnoreCase))
            {
                folderElement.Add(fileElem);
            }

            foreach (var projElem in projectElements.OrderBy(p => p.Attribute("Path")?.Value, StringComparer.OrdinalIgnoreCase))
            {
                folderElement.Add(projElem);
            }
        }

        var settings = new XmlWriterSettings
        {
            Indent = true,
            IndentChars = "  ",
            OmitXmlDeclaration = true,
            NewLineChars = "\n",
            NewLineHandling = NewLineHandling.Replace,
        };

        using var sw = new StringWriter();
        using (var writer = XmlWriter.Create(sw, settings))
        {
            doc.Save(writer);
        }

        WriteIfChanged(mainSolutionPath, sw.ToString() + "\n");
    }

    bool IsExcludedProject(string projectPath)
    {
        var value = GetProjectProperty(projectPath, "ExcludeFromGeneratedSlnx");
        return string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
    }

    string? GetProjectProperty(string projectPath, string propertyName)
    {
        try
        {
            var doc = XDocument.Load(projectPath);
            return doc.Root?.Descendants(propertyName).FirstOrDefault()?.Value;
        }
        catch
        {
            return null;
        }
    }

    static string GetMainSlnxFolder(string relativePath)
    {
        if (relativePath.StartsWith("src/", StringComparison.Ordinal))
            return "/src/";

        if (relativePath.StartsWith("tests/", StringComparison.Ordinal))
        {
            var subPath = relativePath["tests/".Length..];
            var slashIndex = subPath.IndexOf('/', StringComparison.Ordinal);
            if (slashIndex > 0)
            {
                var folderName = subPath[..slashIndex];
                if (folderName.Contains("GeneratorTests", StringComparison.OrdinalIgnoreCase))
                    return "/tests/SourceGenerators/";
            }

            return "/tests/";
        }

        if (relativePath.StartsWith("fuzz/", StringComparison.Ordinal))
            return "/fuzz/";

        if (relativePath.StartsWith("tools/", StringComparison.Ordinal))
            return "/tools/";

        if (relativePath.StartsWith("samples/", StringComparison.Ordinal))
            return "/samples/";

        if (relativePath.StartsWith("benchmarks/", StringComparison.Ordinal))
            return "/benchmarks/";

        return "/other/";
    }
}

void RunValidateTestProjectsConfigurationStep(FullPath rootPath)
{
    var testsRootPath = rootPath / "tests";
    var tfmCache = new ConcurrentDictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);

    var testProjects = Directory.GetFiles(testsRootPath, "*.csproj", SearchOption.AllDirectories);

    var parallelOptions = new ParallelOptions { MaxDegreeOfParallelism = 5 };
    Parallel.ForEach(testProjects, parallelOptions, proj =>
    {
        var testProjectTfms = GetProjectTargetFrameworksWithRetry(proj)
            .Select(SimplifyTfm)
            .ToList();

        var doc = XDocument.Load(proj);
        var projDir = FullPath.FromPath(proj).Parent;
        var references = doc.Descendants("ProjectReference")
            .Where(e => !string.Equals((string?)e.Attribute("OutputItemType"), "Analyzer", StringComparison.OrdinalIgnoreCase))
            .Where(e => !string.Equals((string?)e.Attribute("ReferenceOutputAssembly"), "false", StringComparison.OrdinalIgnoreCase))
            .Select(e => e.Attribute("Include")?.Value)
            .Where(v => v is not null)
            .Select(v => (string)(projDir / v!))
            .ToList();

        foreach (var refProj in references)
        {
            if (!Path.GetFileNameWithoutExtension(proj).StartsWith(Path.GetFileNameWithoutExtension(refProj), StringComparison.Ordinal))
                continue;

            var refTfms = GetProjectTargetFrameworksWithRetry(refProj);
            foreach (var refTfmRaw in refTfms)
            {
                var refTfm = SimplifyTfm(refTfmRaw);

                if (refTfm == "netstandard2.0")
                    continue;

                if (!testProjectTfms.Contains(refTfm, StringComparer.Ordinal))
                {
                    var errorMsg = $"Project {proj} does not target {refTfm}, but it references {refProj} which does. ({string.Join(", ", testProjectTfms)}) != ({string.Join(", ", refTfms)})";
                    Console.Error.WriteLine($"ERROR: {errorMsg}");
                    updatedFiles.Enqueue(FullPath.FromPath(proj).MakePathRelativeTo(rootPath));
                }
            }
        }
    });

    string[] GetProjectTargetFrameworksWithRetry(string projectPath)
    {
        projectPath = Path.GetFullPath(projectPath);
        return tfmCache.GetOrAdd(projectPath, key => DotNetBuildGetTfmsWithRetry(key));
    }

    static string SimplifyTfm(string tfm)
    {
        var dashIndex = tfm.IndexOf('-', StringComparison.Ordinal);
        return dashIndex >= 0 ? tfm[..dashIndex] : tfm;
    }

    static string[] DotNetBuildGetTfmsWithRetry(string projectPath)
    {
        var delays = new[] { TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10) };
        Exception? lastEx = null;
        for (var i = 0; i <= delays.Length; i++)
        {
            try
            {
                return DotNetBuildGetTfms(projectPath);
            }
            catch (Exception ex)
            {
                lastEx = ex;
                if (i == delays.Length)
                    break;

                Console.Error.WriteLine($"WARNING: Failed to evaluate target frameworks for '{projectPath}' (attempt {i + 1}/{delays.Length + 1}). Retrying in {delays[i].TotalSeconds:F0}s...");
                Console.Error.WriteLine(ex.Message);
                Thread.Sleep(delays[i]);
            }
        }

        throw new InvalidOperationException($"Unable to evaluate target frameworks for '{projectPath}' after retries.", lastEx);
    }

    static string[] DotNetBuildGetTfms(string projectPath)
    {
        using var slot = MachineWideLimits.Processes.Acquire();
        using var process = Process.Start(new ProcessStartInfo("dotnet", $"msbuild \"{projectPath}\" -nologo -v:q -getProperty:TargetFramework -getProperty:TargetFrameworks")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            Environment = { ["TERM"] = "dumb" },
        })!;

        process.WaitForExit();
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"dotnet msbuild failed for '{projectPath}' with code {process.ExitCode}:{Environment.NewLine}{error}");
        }

        var targetFramework = Regex.Match(output, "\"TargetFramework\"\\s*:\\s*\"([^\"]*)\"", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, Timeout.InfiniteTimeSpan).Groups[1].Value;
        var targetFrameworks = Regex.Match(output, "\"TargetFrameworks\"\\s*:\\s*\"([^\"]*)\"", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, Timeout.InfiniteTimeSpan).Groups[1].Value;

        if (!string.IsNullOrEmpty(targetFramework))
        {
            return [targetFramework];
        }

        if (!string.IsNullOrEmpty(targetFrameworks))
        {
            return targetFrameworks.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        }

        return [];
    }
}

void RunValidateDocumentationPackageIdsStep(FullPath rootPath)
{
    // The error is already reported: keep the generated file as is
    if (documentationUrls.Value is not { } urls)
        return;

    var propsPath = rootPath / "eng" / "PackageProjectUrls.props";

    // The projects that are not listed, such as the map packages of src/Meziantou.Framework.Geo.Maps.Data, use the URL
    // of the listed package whose id is their longest prefix.
    var familyUrls = new SortedDictionary<string, string>(StringComparer.Ordinal);
    var familyProjects = Directory.EnumerateFiles(rootPath / "src", "*.csproj", SearchOption.AllDirectories)
        .Where(path => IsPackableProject(path) && !IsIncludedInRepositoryReadme(path))
        .Select(path => Path.GetFileNameWithoutExtension(path));
    foreach (var project in familyProjects)
    {
        var prefix = urls.Keys.Where(id => project.StartsWith(id + ".", StringComparison.Ordinal)).MaxBy(id => id.Length);
        if (prefix is not null)
        {
            familyUrls[prefix + "."] = urls[prefix];
        }
    }

    var sb = new StringBuilder();
    sb.AppendLine("<Project>");
    sb.AppendLine("  <!-- Generated by eng/update-all.cs from the packageIds of the _folder.yml files of docs/ and the site URL of");
    sb.AppendLine("       docgen.json. Do not edit: run the docs step of eng/update-all.cs. -->");
    sb.AppendLine("  <PropertyGroup>");
    foreach (var (prefix, url) in familyUrls)
    {
        sb.AppendLine($"    <PackageProjectUrl Condition=\"$(MSBuildProjectName.StartsWith('{SecurityElement.Escape(prefix)}'))\">{SecurityElement.Escape(url)}</PackageProjectUrl>");
    }

    foreach (var (id, url) in urls)
    {
        sb.AppendLine($"    <PackageProjectUrl Condition=\"'$(MSBuildProjectName)' == '{SecurityElement.Escape(id)}'\">{SecurityElement.Escape(url)}</PackageProjectUrl>");
    }

    sb.AppendLine("  </PropertyGroup>");
    sb.AppendLine("</Project>");
    WriteFileIfChanged(propsPath, sb.ToString());
}

// Each section of the documentation lists the NuGet packages it documents in the 'packageIds' of its _folder.yml file.
// A group can narrow the list of its parent. Every package of src/ must be documented by exactly one section.
// Returns the URL of the documentation of each package, used as its project URL (PackageProjectUrl) and in README.md.
// The docs and readme steps share the result, so the errors are reported once. Returns null when the URLs cannot be
// computed, so the steps keep the links they generated before instead of removing them.
SortedDictionary<string, string>? GetDocumentationUrls(FullPath rootPath)
{
    const string FolderFileName = "_folder.yml";
    const string PackageIdsKey = "packageIds:";

    var docsRootPath = rootPath / "docs";
    var packageIds = Directory.EnumerateFiles(rootPath / "src", "*.csproj", SearchOption.AllDirectories)
        .Where(path => IsPackableProject(path) && IsIncludedInRepositoryReadme(path))
        .ToDictionary(path => Path.GetFileNameWithoutExtension(path), path => FullPath.FromPath(path), StringComparer.Ordinal);

    var declaredPackageIds = new Dictionary<FullPath, string[]>();
    var sectionsByPackageId = new Dictionary<string, List<string>>(StringComparer.Ordinal);

    // Parents first, so a group can be checked against the list of its parent
    var folders = Directory.EnumerateDirectories(docsRootPath, "*", SearchOption.AllDirectories)
        .Select(FullPath.FromPath)
        .Where(path => !path.MakePathRelativeTo(docsRootPath).Replace('\\', '/').Split('/').Contains("images", StringComparer.Ordinal))
        .OrderBy(path => path.MakePathRelativeTo(docsRootPath).Count(c => c is '/' or '\\'))
        .ThenBy(path => path.Value, StringComparer.Ordinal);

    foreach (var folder in folders)
    {
        var isSection = folder.Parent == docsRootPath;
        var folderFile = folder / FolderFileName;
        var relativePath = folderFile.MakePathRelativeTo(rootPath).Replace('\\', '/');
        var lines = File.Exists(folderFile) ? File.ReadAllLines(folderFile) : null;
        if (lines is not null)
        {
            // The documentation generator ignores the whole file, including the title and the slug, when a value is not
            // valid YAML, such as a plain description that contains ': '. The URLs would then differ from the site.
            _ = ReadYamlScalar(relativePath, lines, "description");
        }

        var ids = lines is not null ? ParsePackageIds(relativePath, lines) : null;
        if (ids is null)
        {
            if (isSection)
            {
                ReportError(relativePath, $"a section must list the NuGet packages it documents in '{PackageIdsKey}'");
            }

            continue;
        }

        declaredPackageIds[folder] = ids;
        foreach (var duplicate in ids.GroupBy(id => id, StringComparer.Ordinal).Where(group => group.Count() > 1))
        {
            ReportError(relativePath, $"'{duplicate.Key}' is listed more than once");
        }

        foreach (var id in ids.Distinct(StringComparer.Ordinal))
        {
            if (!packageIds.ContainsKey(id))
            {
                ReportError(relativePath, $"'{id}' is not a packable project of src/");
            }

            if (isSection)
            {
                if (!sectionsByPackageId.TryGetValue(id, out var sections))
                {
                    sections = [];
                    sectionsByPackageId[id] = sections;
                }

                sections.Add(relativePath);
            }
        }

        if (!isSection)
        {
            var parent = folder.Parent;
            while (parent != docsRootPath && !declaredPackageIds.ContainsKey(parent))
            {
                parent = parent.Parent;
            }

            if (declaredPackageIds.TryGetValue(parent, out var parentIds))
            {
                foreach (var id in ids.Except(parentIds, StringComparer.Ordinal))
                {
                    ReportError(relativePath, $"'{id}' is not listed by the parent folder; a group can only narrow the packages of its parent");
                }
            }
        }
    }

    foreach (var (id, csprojPath) in packageIds.OrderBy(item => item.Key, StringComparer.Ordinal))
    {
        if (!sectionsByPackageId.TryGetValue(id, out var sections))
        {
            ReportError(csprojPath.MakePathRelativeTo(rootPath).Replace('\\', '/'), $"the package '{id}' is not documented: add it to the '{PackageIdsKey}' of the _folder.yml file of its section in docs/");
        }
        else if (sections.Count > 1)
        {
            foreach (var section in sections)
            {
                ReportError(section, $"'{id}' is listed by several sections ({string.Join(", ", sections)}); keep it in one section");
            }
        }
    }

    return ComputeUrls();

    // The URL of the documentation of a package is the folder of docs/ that lists it, the deepest one when groups narrow
    // the list of their section. The documentation generator redirects a folder URL to the first page of the folder.
    SortedDictionary<string, string>? ComputeUrls()
    {
        const string DocgenFileName = "docgen.json";

        var site = JsonNode.Parse(File.ReadAllText(rootPath / DocgenFileName))?["site"];
        var siteUrl = site?["url"]?.GetValue<string>();
        if (string.IsNullOrEmpty(siteUrl))
        {
            ReportError(DocgenFileName, "set 'site.url': the documentation URLs of the packages are computed from it");
            return null;
        }

        var basePath = site?["basePath"]?.GetValue<string>()?.Trim('/');
        var siteRootUrl = siteUrl.TrimEnd('/') + "/" + (string.IsNullOrEmpty(basePath) ? "" : basePath + "/");

        var urls = new SortedDictionary<string, string>(StringComparer.Ordinal);

        foreach (var id in packageIds.Keys)
        {
            var listingFolders = declaredPackageIds.Where(item => item.Value.Contains(id, StringComparer.Ordinal)).Select(item => item.Key).ToArray();
            if (listingFolders.Length is 0)
                continue;

            // A package listed by several groups of its section is documented by their closest common folder
            var leaves = listingFolders.Where(folder => !listingFolders.Any(other => other != folder && other.IsChildOf(folder))).ToArray();
            var folder = leaves[0];
            while (!leaves.All(leaf => leaf == folder || leaf.IsChildOf(folder)))
            {
                folder = folder.Parent;
            }

            urls[id] = siteRootUrl + GetFolderRoute(folder);
        }

        return urls;
    }

    // The route of a folder, as computed by the documentation generator: each folder contributes the 'slug' of its
    // _folder.yml, otherwise its slugified title, otherwise its slugified name without its number prefix
    string GetFolderRoute(FullPath folder)
    {
        var segments = new List<string>();
        for (var current = folder; current != docsRootPath; current = current.Parent)
        {
            var folderFile = current / FolderFileName;
            var relativePath = folderFile.MakePathRelativeTo(rootPath).Replace('\\', '/');
            var lines = File.Exists(folderFile) ? File.ReadAllLines(folderFile) : [];
            segments.Add(ReadYamlScalar(relativePath, lines, "slug") ?? SlugifyDocumentationTitle(ReadYamlScalar(relativePath, lines, "title") ?? Regex.Replace(current.Name, "^[0-9]+[-_.\\s]+", "", RegexOptions.CultureInvariant, Timeout.InfiniteTimeSpan)));
        }

        segments.Reverse();
        return string.Concat(segments.Select(segment => segment + "/"));
    }

    // Reads a one-line value of a _folder.yml file without a YAML parser. The values it cannot read exactly, such as an
    // inline comment, an escape sequence or a block scalar, are reported: the URL computed from them would differ from
    // the URL of the site.
    string? ReadYamlScalar(string relativePath, string[] lines, string key)
    {
        var prefix = key + ":";
        var line = lines.FirstOrDefault(line => line.StartsWith(prefix, StringComparison.Ordinal));
        if (line is null)
            return null;

        var value = line[prefix.Length..].Trim();
        var isSupported = value switch
        {
            "" => false,
            ['"', .. var content, '"'] => !content.Contains('"', StringComparison.Ordinal) && !content.Contains('\\', StringComparison.Ordinal),
            ['\'', .. var content, '\''] => !content.Contains('\'', StringComparison.Ordinal),
            _ => !"\"'[]{}&*!|>%@`#,?:-".Contains(value[0], StringComparison.Ordinal) && !value.Contains(" #", StringComparison.Ordinal) && !value.Contains(": ", StringComparison.Ordinal),
        };

        if (!isSupported)
        {
            ReportError(relativePath, $"write '{key}' as a plain or quoted value on one line, without a comment or an escape sequence, and quote it when it contains ': ': the documentation generator ignores a file that is not valid YAML, and the project URLs of the packages are computed from it");
            return null;
        }

        return value[0] is '"' or '\'' ? value[1..^1] : value;
    }

    // Same rules as Meziantou.DocumentationGenerator: accents are removed, ASCII letters and digits are lowercased, and
    // runs of other characters become a single '-', except at the start and the end
    static string SlugifyDocumentationTitle(string value)
    {
        var sb = new StringBuilder(value.Length);
        var pendingSeparator = false;
        foreach (var c in value.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark)
                continue;

            if (char.IsAsciiLetterOrDigit(c))
            {
                if (pendingSeparator && sb.Length > 0)
                {
                    sb.Append('-');
                }

                sb.Append(char.ToLowerInvariant(c));
                pendingSeparator = false;
            }
            else
            {
                pendingSeparator = true;
            }
        }

        return sb.ToString();
    }

    string[]? ParsePackageIds(string relativePath, string[] lines)
    {
        var index = Array.FindIndex(lines, line => line.StartsWith(PackageIdsKey, StringComparison.Ordinal));
        if (index < 0)
            return null;

        if (!string.IsNullOrWhiteSpace(lines[index][PackageIdsKey.Length..]))
        {
            ReportError(relativePath, $"write '{PackageIdsKey}' as a block list, one '- <id>' line per package");
            return [];
        }

        var ids = lines.Skip(index + 1)
            .TakeWhile(line => line.StartsWith("- ", StringComparison.Ordinal))
            .Select(line => line[2..].Trim())
            .ToArray();
        if (ids.Length is 0)
        {
            ReportError(relativePath, $"'{PackageIdsKey}' is empty; remove it or list at least one package");
        }

        return ids;
    }

    void ReportError(string relativePath, string message)
    {
        Console.Error.WriteLine($"ERROR: {relativePath}: {message}");
        updatedFiles.Enqueue(relativePath);
    }
}

async Task RunUpdateReadmeStep(FullPath rootPath)
{
    var srcRootPath = rootPath / "src";

    var nugetReadmeTask = Task.Run(UpdateNuGetReadme);
    var toolReadmeTask = Task.Run(UpdateToolReadmes);
    var analyzerDocumentationTask = Task.Run(() => UpdateAnalyzerDocumentation(srcRootPath));

    await Task.WhenAll(nugetReadmeTask, toolReadmeTask, analyzerDocumentationTask);

    void UpdateNuGetReadme()
    {
        // The error is already reported: keep the documentation links of README.md as is
        if (documentationUrls.Value is not { } packageDocumentationUrls)
            return;

        var readmePath = rootPath / "README.md";
        Console.WriteLine("[update-nuget-readme] Starting NuGet README update");
        var nugetUpdateStopwatch = Stopwatch.StartNew();

        var csprojFiles = new List<string>(Directory.EnumerateFiles(srcRootPath, "*.csproj", SearchOption.AllDirectories));
        csprojFiles.Sort((a, b) => string.Compare(Path.GetFileNameWithoutExtension(a), Path.GetFileNameWithoutExtension(b), StringComparison.OrdinalIgnoreCase));
        WriteIfNotLlm($"[update-nuget-readme] NuGet discovery: found {csprojFiles.Count} project files");

        var sb = new StringBuilder();
        sb.Append("| Name | Version | Documentation | Readme |\n");
        sb.Append("| :--- | :---: | :---: | :---: |\n");
        var packableProjectCount = 0;
        var projectWithReadmeCount = 0;

        foreach (var csproj in csprojFiles)
        {
            if (!IsPackableProject(csproj) || !IsIncludedInRepositoryReadme(csproj))
            {
                continue;
            }

            packableProjectCount++;
            var fileName = Path.GetFileNameWithoutExtension(csproj);
            sb.Append($"| {fileName} | [![NuGet](https://img.shields.io/nuget/v/{fileName}.svg)](https://www.nuget.org/packages/{fileName}/) |");
            sb.Append(packageDocumentationUrls.TryGetValue(fileName, out var documentationUrl) ? $" [documentation]({documentationUrl}) |" : " |");

            var packageReadmePath = FullPath.FromPath(csproj).Parent / "readme.md";
            if (File.Exists(packageReadmePath))
            {
                projectWithReadmeCount++;
                var relativePath = packageReadmePath.MakePathRelativeTo(rootPath).Replace('\\', '/');
                sb.Append($" [readme]({relativePath}) |\n");
            }
            else
            {
                sb.Append(" |\n");
            }
        }

        nugetUpdateStopwatch.Stop();
        WriteIfNotLlm($"[update-nuget-readme] NuGet metrics: packable={packableProjectCount}, with-readme={projectWithReadmeCount}, elapsed={nugetUpdateStopwatch.Elapsed.TotalSeconds:F2}s");

        var originalLines = File.ReadAllLines(readmePath);
        var originalContent = string.Join("\n", originalLines);

        var newContentBuilder = new StringBuilder();
        var isInPackages = false;

        foreach (var line in originalLines)
        {
            if (line == "# NuGet packages")
            {
                newContentBuilder.Append(line).Append('\n').Append('\n').Append(sb).Append('\n');
                isInPackages = true;
            }
            else if (line.StartsWith('#', StringComparison.Ordinal))
            {
                isInPackages = false;
            }

            if (!isInPackages)
            {
                newContentBuilder.Append(line).Append('\n');
            }
        }

        var newContent = newContentBuilder.ToString().TrimEnd('\n', '\r');
        if (originalContent != newContent)
        {
            File.WriteAllText(readmePath, newContent);
            updatedFiles.Enqueue(FullPath.FromPath(readmePath).MakePathRelativeTo(rootPath));
            Console.WriteLine("WARNING: README.md was not up-to-date");
        }
    }

    async Task UpdateToolReadmes()
    {
        var tools = await toolsTask;
        var orderedToolProjects = tools.CommandLineTools.ToArray();

        var missingReadmeErrors = orderedToolProjects
            .Where(project => !File.Exists(project.ToolReadme))
            .Select(project => $"ERROR: Tool {project.Csproj} does not have a readme.md file")
            .ToArray();
        if (missingReadmeErrors.Length > 0)
        {
            foreach (var error in missingReadmeErrors)
            {
                Console.Error.WriteLine(error);
            }

            throw new InvalidOperationException($"One or more tool projects are missing a readme.md file. See errors above.");
        }

        WriteIfNotLlm("[update-tool-readme] Starting parallel --help generation");

        var generationStopwatch = Stopwatch.StartNew();
        var helpSectionPattern = new Regex("(?<=<!-- help -->)(.*?)(?=<!-- help -->)", RegexOptions.Singleline | RegexOptions.ExplicitCapture, Timeout.InfiniteTimeSpan);
        var readmeUpdates = new ToolReadmeUpdate?[orderedToolProjects.Length];
        var commandReferences = new Dictionary<string, string>?[orderedToolProjects.Length];
        Parallel.For(0, orderedToolProjects.Length, new ParallelOptions { MaxDegreeOfParallelism = MachineWideLimits.Processes.Count }, index =>
        {
            var project = orderedToolProjects[index];
            WriteIfNotLlm($"[update-tool-readme] [{index + 1}/{orderedToolProjects.Length}] Generating help output for tool project: {project.Csproj}");

            var csproj = FullPath.FromPath(project.Csproj);
            if (!tools.CachedHelp.TryGetValue(csproj, out var helpSections))
            {
                helpSections = GetToolHelpSections(project.Csproj, tools.Commands[csproj], project.ToolName);
                toolHelpCache.Set(tools.HelpCacheKeys[csproj], csproj.MakePathRelativeTo(rootPath).Replace('\\', '/'), helpSections);
            }

            var helpMarkdown = BuildToolHelpMarkdown(helpSections);
            commandReferences[index] = BuildToolCommandReference(project.Csproj, helpSections);

            var toolReadmeContent = File.ReadAllText(project.ToolReadme);
            var newToolReadmeContent = helpSectionPattern.Replace(toolReadmeContent, $"\n{helpMarkdown}\n");
            newToolReadmeContent = newToolReadmeContent.TrimEnd(' ', '\t', '\r', '\n');
            readmeUpdates[index] = new ToolReadmeUpdate(project.ToolReadme, toolReadmeContent, newToolReadmeContent);
        });
        generationStopwatch.Stop();

        WriteIfNotLlm($"[update-tool-readme] --help generation metrics: tool-projects={orderedToolProjects.Length}, elapsed={generationStopwatch.Elapsed.TotalSeconds:F2}s");

        for (var i = 0; i < orderedToolProjects.Length; i++)
        {
            var update = readmeUpdates[i] ?? throw new InvalidOperationException($"Internal error: missing README update result for index {i}.");
            if (update.HasChanges)
            {
                File.WriteAllText(update.ToolReadme, update.NewContent);
                updatedFiles.Enqueue(FullPath.FromPath(update.ToolReadme).MakePathRelativeTo(rootPath));
                Console.WriteLine($"WARNING: {update.ToolReadme} was not up-to-date");
            }

            var commandReference = commandReferences[i] ?? throw new InvalidOperationException($"Internal error: missing command reference for index {i}.");
            UpdateToolCommandReference(orderedToolProjects[i].Csproj, commandReference);
        }
    }

    // The command reference of a tool goes to the slot an author created in the docs folder of the tool (the deepest
    // folder whose _folder.yml lists the package): a "<nn>-CommandReference" folder with a _folder.yml when the tool has
    // subcommands, a "<nn>-CommandReference.md" page otherwise. The pages of the slot are generated.
    void UpdateToolCommandReference(string csproj, Dictionary<string, string> files)
    {
        var packageId = Path.GetFileNameWithoutExtension(csproj);
        var docsRootPath = rootPath / "docs";
        var isFolder = !files.ContainsKey("");
        var expectedSlot = isFolder ? "a '<nn>-CommandReference' folder with a _folder.yml file" : "a '<nn>-CommandReference.md' page";

        var docsFolders = Directory.EnumerateFiles(docsRootPath, "_folder.yml", SearchOption.AllDirectories)
            .Where(path => ReadDocumentationPackageIds(File.ReadAllLines(path)).Contains(packageId, StringComparer.Ordinal))
            .Select(path => FullPath.FromPath(path).Parent)
            .ToArray();
        var csprojRelativePath = FullPath.FromPath(csproj).MakePathRelativeTo(rootPath).Replace('\\', '/');
        if (docsFolders.Length is 0)
        {
            ReportCommandReferenceError(csprojRelativePath, $"no _folder.yml of docs/ lists the package '{packageId}'");
            return;
        }

        var depth = docsFolders.Max(GetDepth);
        var deepestFolders = docsFolders.Where(folder => GetDepth(folder) == depth).ToArray();
        if (deepestFolders.Length > 1)
        {
            ReportCommandReferenceError(csprojRelativePath, $"several docs folders list the package '{packageId}' at the same level ({string.Join(", ", deepestFolders.Select(GetRelativePath))}); the command reference needs a single folder");
            return;
        }

        var docsFolder = deepestFolders[0];
        var slots = Directory.EnumerateFileSystemEntries(docsFolder)
            .Where(path => Regex.IsMatch(Path.GetFileName(path), @"^[0-9]{2}-CommandReference(\.md)?$", RegexOptions.ExplicitCapture | RegexOptions.CultureInvariant, Timeout.InfiniteTimeSpan))
            .Select(FullPath.FromPath)
            .ToArray();
        if (slots.Length is not 1)
        {
            ReportCommandReferenceError(GetRelativePath(docsFolder), slots.Length is 0
                ? $"the command reference of '{packageId}' needs {expectedSlot} in this folder, numbered after its last page"
                : $"the command reference of '{packageId}' needs a single slot, found {string.Join(", ", slots.Select(GetRelativePath))}");
            return;
        }

        var slot = slots[0];
        if (Directory.Exists(slot) != isFolder)
        {
            ReportCommandReferenceError(GetRelativePath(slot), $"the tool {(isFolder ? "has" : "has no")} subcommands, so its command reference needs {expectedSlot} instead");
            return;
        }

        if (!isFolder)
        {
            WriteFileIfChanged(slot, files[""]);
            return;
        }

        if (!File.Exists(slot / "_folder.yml"))
        {
            ReportCommandReferenceError(GetRelativePath(slot), "add a _folder.yml file with the title of the command reference");
            return;
        }

        foreach (var (path, content) in files)
        {
            WriteFileIfChanged(slot / path, content);
        }

        // Pages of commands that no longer exist. The _folder.yml of the slot is the one file that is not generated.
        foreach (var path in Directory.EnumerateFiles(slot, "*", SearchOption.AllDirectories).Select(FullPath.FromPath))
        {
            var relativePath = path.MakePathRelativeTo(slot).Replace('\\', '/');
            if (relativePath is "_folder.yml" || files.ContainsKey(relativePath))
                continue;

            File.Delete(path);
            updatedFiles.Enqueue(path.MakePathRelativeTo(rootPath));
            Console.WriteLine($"WARNING: {GetRelativePath(path)} was removed: the command no longer exists");
        }

        foreach (var directory in Directory.EnumerateDirectories(slot, "*", SearchOption.AllDirectories).OrderByDescending(path => path.Length))
        {
            if (!Directory.EnumerateFileSystemEntries(directory).Any())
            {
                Directory.Delete(directory);
            }
        }

        int GetDepth(FullPath folder) => folder.MakePathRelativeTo(docsRootPath).Count(c => c is '/' or '\\');
        string GetRelativePath(FullPath path) => path.MakePathRelativeTo(rootPath).Replace('\\', '/');
    }

    void ReportCommandReferenceError(string relativePath, string message)
    {
        Console.Error.WriteLine($"ERROR: {relativePath}: {message}");
        updatedFiles.Enqueue(relativePath);
    }
}

// The 'packageIds:' block list of a _folder.yml file of docs/. RunValidateDocumentationPackageIdsStep checks its format.
static string[] ReadDocumentationPackageIds(string[] lines)
{
    var index = Array.FindIndex(lines, line => line.TrimEnd() is "packageIds:");
    if (index < 0)
        return [];

    return [.. lines.Skip(index + 1).TakeWhile(line => line.StartsWith("- ", StringComparison.Ordinal)).Select(line => line[2..].Trim())];
}

void UpdateAnalyzerDocumentation(FullPath srcRootPath)
{

    Console.WriteLine("[update-analyzer-docs] Starting analyzer documentation update");
    var analyzerDocumentationStopwatch = Stopwatch.StartNew();

    var candidateProjects = Directory.EnumerateFiles(srcRootPath, "*.csproj", SearchOption.AllDirectories)
        .Select(FullPath.FromPath)
        .Where(IsAnalyzerPackageProject)
        .OrderBy(path => path.Value, StringComparer.OrdinalIgnoreCase)
        .ToArray();

    Console.WriteLine($"[update-analyzer-docs] Discovery metrics: candidates={candidateProjects.Length}");

    var projectsWithRules = 0;
    foreach (var csproj in candidateProjects)
    {
        var projectName = csproj.NameWithoutExtension;
        var analyzerSourceDirectories = GetAnalyzerSourceDirectories(csproj);
        var rules = GetAnalyzerRulesFromProjectSource(analyzerSourceDirectories);
        if (rules.Count is 0)
        {
            Console.WriteLine($"[update-analyzer-docs] Project '{projectName}' does not expose DiagnosticAnalyzer rules, skipping");
            continue;
        }

        projectsWithRules++;
        var projectDirectory = csproj.Parent;
        var readmePath = projectDirectory / "readme.md";
        if (!File.Exists(readmePath))
        {
            throw new InvalidOperationException($"Project '{csproj}' exposes analyzer rules but has no readme.md file.");
        }

        var existingReadmeContent = File.ReadAllText(readmePath);
        var updatedReadmeContent = UpdateAnalyzerRulesSectionInReadme(existingReadmeContent, rules);
        if (WriteFileIfChanged(readmePath, updatedReadmeContent))
        {
            Console.WriteLine($"WARNING: {readmePath} was not up-to-date");
        }
    }

    analyzerDocumentationStopwatch.Stop();
    Console.WriteLine($"[update-analyzer-docs] Generation metrics: projects-with-rules={projectsWithRules}, elapsed={analyzerDocumentationStopwatch.Elapsed.TotalSeconds:F2}s");
}

static bool IsAnalyzerPackageProject(FullPath csprojPath)
{
    var doc = XDocument.Load(csprojPath);
    return doc.Descendants()
        .Any(node => node.Attribute("PackagePath")?.Value?.Contains("analyzers/dotnet/cs", StringComparison.OrdinalIgnoreCase) is true);
}

static IReadOnlyList<FullPath> GetAnalyzerSourceDirectories(FullPath packageProjectPath)
{
    var packageProjectDirectory = packageProjectPath.Parent;
    var sourceDirectories = new HashSet<FullPath> { packageProjectDirectory };

    var doc = XDocument.Load(packageProjectPath);
    var packagedAnalyzerAssemblyNames = doc.Descendants()
        .Where(node => node.Attribute("PackagePath")?.Value?.Contains("analyzers/dotnet/cs", StringComparison.OrdinalIgnoreCase) is true)
        .Select(node => node.Attribute("Include")?.Value)
        .Where(include => !string.IsNullOrWhiteSpace(include))
        .Select(include => Path.GetFileNameWithoutExtension(include))
        .Where(assemblyName => !string.IsNullOrWhiteSpace(assemblyName))
        .ToHashSet(StringComparer.OrdinalIgnoreCase);

    foreach (var projectReference in doc.Descendants("ProjectReference"))
    {
        var include = projectReference.Attribute("Include")?.Value;
        if (string.IsNullOrWhiteSpace(include))
            continue;

        var normalizedInclude = include.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
        var referencedProjectPath = FullPath.Combine(packageProjectDirectory, normalizedInclude);
        if (!File.Exists(referencedProjectPath))
            continue;

        if (packagedAnalyzerAssemblyNames.Contains(referencedProjectPath.NameWithoutExtension))
        {
            sourceDirectories.Add(referencedProjectPath.Parent);
        }
    }

    return sourceDirectories
        .OrderBy(path => path.Value, StringComparer.OrdinalIgnoreCase)
        .ToArray();
}

static IReadOnlyList<AnalyzerRule> GetAnalyzerRulesFromProjectSource(IReadOnlyList<FullPath> projectDirectories)
{
    var rules = new Dictionary<string, AnalyzerRule>(StringComparer.Ordinal);
    foreach (var projectDirectory in projectDirectories)
    {
        foreach (var rule in GetAnalyzerRulesFromProjectDirectory(projectDirectory))
        {
            rules.TryAdd(rule.Id, rule);
        }
    }

    return rules.Values
        .OrderBy(rule => rule.Id, StringComparer.Ordinal)
        .ToArray();
}

static IReadOnlyList<AnalyzerRule> GetAnalyzerRulesFromProjectDirectory(FullPath projectDirectory)
{
    var analyzerFiles = Directory.EnumerateFiles(projectDirectory, "*.cs", SearchOption.AllDirectories)
        .Where(file =>
        {
            var content = File.ReadAllText(file);
            return content.Contains("[DiagnosticAnalyzer", StringComparison.Ordinal) && content.Contains("DiagnosticDescriptor", StringComparison.Ordinal);
        })
        .ToArray();

    if (analyzerFiles.Length is 0)
    {
        return [];
    }

    var stringConstantsByName = GetStringConstantsByName(projectDirectory);
    var descriptorPattern = new Regex(
        """
        DiagnosticDescriptor\s+\w+\s*=\s*new\(
            \s*id:\s*(?<id>"[^"]+"|[\w\.]+)\s*,
            \s*title:\s*"(?<title>[^"]+)"\s*,
            \s*messageFormat:\s*"(?<message>[^"]+)"\s*,
            \s*category:\s*"(?<category>[^"]+)"\s*,
            \s*(?:defaultSeverity:\s*)?DiagnosticSeverity\.(?<severity>\w+)\s*,
            \s*isEnabledByDefault:\s*(?<enabled>true|false)\s*
            (?:,\s*[^)]*)?
        \)
        """,
        RegexOptions.IgnorePatternWhitespace | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture,
        Timeout.InfiniteTimeSpan);

    var rules = new Dictionary<string, AnalyzerRule>(StringComparer.Ordinal);
    foreach (var analyzerFile in analyzerFiles)
    {
        var content = File.ReadAllText(analyzerFile);
        foreach (Match match in descriptorPattern.Matches(content))
        {
            var idExpression = match.Groups["id"].Value;
            if (!TryResolveDiagnosticId(idExpression, stringConstantsByName, out var id))
            {
                throw new InvalidOperationException($"Cannot resolve analyzer diagnostic id '{idExpression}' from '{analyzerFile}'.");
            }

            var title = match.Groups["title"].Value;
            var category = match.Groups["category"].Value;
            var severity = match.Groups["severity"].Value;
            var isEnabledByDefault = bool.Parse(match.Groups["enabled"].Value);
            rules.TryAdd(id, new AnalyzerRule(id, category, title, severity, isEnabledByDefault));
        }
    }

    return rules.Values
        .OrderBy(rule => rule.Id, StringComparer.Ordinal)
        .ToArray();
}

static Dictionary<string, string> GetStringConstantsByName(FullPath projectDirectory)
{
    var constants = new Dictionary<string, string>(StringComparer.Ordinal);
    var constantPattern = new Regex(
        """
        \bconst\s+string\s+(?<name>\w+)\s*=\s*"(?<value>[^"]+)"\s*;
        """,
        RegexOptions.IgnorePatternWhitespace | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture,
        Timeout.InfiniteTimeSpan);

    foreach (var sourceFile in Directory.EnumerateFiles(projectDirectory, "*.cs", SearchOption.AllDirectories))
    {
        var content = File.ReadAllText(sourceFile);
        foreach (Match match in constantPattern.Matches(content))
        {
            var constantName = match.Groups["name"].Value;
            var constantValue = match.Groups["value"].Value;
            constants.TryAdd(constantName, constantValue);
        }
    }

    return constants;
}

static bool TryResolveDiagnosticId(string idExpression, IReadOnlyDictionary<string, string> stringConstantsByName, [NotNullWhen(true)] out string? diagnosticId)
{
    if (idExpression.StartsWith('"', StringComparison.Ordinal) && idExpression.EndsWith('"', StringComparison.Ordinal))
    {
        diagnosticId = idExpression.Trim('"');
        return true;
    }

    if (stringConstantsByName.TryGetValue(idExpression, out diagnosticId))
    {
        return true;
    }

    var separatorIndex = idExpression.LastIndexOf('.', StringComparison.Ordinal);
    if (separatorIndex >= 0 && separatorIndex < idExpression.Length - 1)
    {
        var constantName = idExpression[(separatorIndex + 1)..];
        if (stringConstantsByName.TryGetValue(constantName, out diagnosticId))
        {
            return true;
        }
    }

    diagnosticId = string.Empty;
    return false;
}

static string UpdateAnalyzerRulesSectionInReadme(string readmeContent, IReadOnlyList<AnalyzerRule> rules)
{
    var rulesTable = GenerateAnalyzerRulesTable(rules);
    var markerContentPattern = new Regex(
        $"(?<={Regex.Escape(AnalyzerRulesSectionMarker)})(.*?)(?={Regex.Escape(AnalyzerRulesSectionMarker)})",
        RegexOptions.Singleline | RegexOptions.ExplicitCapture,
        Timeout.InfiniteTimeSpan);

    if (markerContentPattern.IsMatch(readmeContent))
    {
        return markerContentPattern.Replace(readmeContent, $"\n{rulesTable}\n");
    }

    if (readmeContent.Contains("## Analyzer rules", StringComparison.OrdinalIgnoreCase) ||
        readmeContent.Contains("## Analyzer diagnostics", StringComparison.OrdinalIgnoreCase))
    {
        throw new InvalidOperationException("The README contains an analyzer section but does not use the analyzer-rules markers.");
    }

    var sb = new StringBuilder();
    sb.AppendLine(readmeContent.TrimEnd('\r', '\n'));
    sb.AppendLine();
    sb.AppendLine("## Analyzer rules");
    sb.AppendLine();
    sb.AppendLine(AnalyzerRulesSectionMarker);
    sb.AppendLine(rulesTable);
    sb.AppendLine(AnalyzerRulesSectionMarker);
    return sb.ToString().TrimEnd('\r', '\n');
}

static string GenerateAnalyzerRulesTable(IReadOnlyList<AnalyzerRule> rules)
{
    var sb = new StringBuilder();
    sb.AppendLine("| Id | Category | Description | Severity | Enabled |");
    sb.AppendLine("| -- | -- | -- | :--: | :--: |");
    foreach (var rule in rules)
    {
        sb.Append("| `")
            .Append(rule.Id)
            .Append("` | ")
            .Append(EscapeMarkdownTableCell(rule.Category))
            .Append(" | ")
            .Append(EscapeMarkdownTableCell(rule.Title))
            .Append(" | ")
            .Append(rule.DefaultSeverity)
            .Append(" | ")
            .Append(rule.IsEnabledByDefault ? "✔️" : "❌")
            .AppendLine(" |");
    }

    return sb.ToString().TrimEnd('\r', '\n');
}

bool WriteFileIfChanged(FullPath filePath, string content)
{
    var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    var normalizedContent = content.ReplaceLineEndings("\n").TrimEnd('\r', '\n') + "\n";

    if (File.Exists(filePath))
    {
        var existingContent = File.ReadAllText(filePath).ReplaceLineEndings("\n");
        if (string.Equals(existingContent, normalizedContent, StringComparison.Ordinal))
        {
            return false;
        }
    }
    else
    {
        filePath.CreateParentDirectory();
    }

    File.WriteAllText(filePath, normalizedContent, encoding);
    updatedFiles.Enqueue(filePath.MakePathRelativeTo(rootPath));
    return true;
}

static string EscapeMarkdownTableCell(string value)
{
    return value
        .Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("|", "\\|", StringComparison.Ordinal)
        .Replace("\r\n", "<br />", StringComparison.Ordinal)
        .Replace("\n", "<br />", StringComparison.Ordinal)
        .Replace("\r", "<br />", StringComparison.Ordinal);
}

static List<(string[] CommandPath, string HelpText)> GetToolHelpSections(string csproj, ToolCommand tool, string? toolName)
{
    var sections = new List<(string[] CommandPath, string HelpText)>();
    var visitedCommandPaths = new HashSet<string>(StringComparer.Ordinal);
    AppendToolHelpSection(sections, visitedCommandPaths, csproj, tool, toolName, []);

    var hasRootSection = false;
    for (var i = 0; i < sections.Count; i++)
    {
        var section = sections[i];
        if (string.IsNullOrWhiteSpace(section.HelpText))
        {
            var commandPathDisplay = FormatCommandPath(section.CommandPath);
            throw new InvalidOperationException($"Tool '{csproj}' produced an empty help section for command '{commandPathDisplay}'.");
        }

        if (section.CommandPath.Length is 0)
        {
            hasRootSection = true;
        }
    }

    if (!hasRootSection)
    {
        throw new InvalidOperationException($"Tool '{csproj}' did not produce a root help section.");
    }

    return sections;
}

// The readme files use LF, so the lines do not end with Environment.NewLine (CRLF on Windows)
static string BuildToolHelpMarkdown(List<(string[] CommandPath, string HelpText)> sections)
{
    var sb = new StringBuilder();
    sb.Append("## Help\n");
    sb.Append('\n');

    for (var i = 0; i < sections.Count; i++)
    {
        var section = sections[i];
        if (section.CommandPath.Length is not 0)
        {
            sb.Append("### ");
            sb.Append(string.Join(' ', section.CommandPath)).Append('\n');
            sb.Append('\n');
        }

        sb.Append("```\n");
        sb.Append(section.HelpText).Append('\n');
        sb.Append("```\n");

        if (i < sections.Count - 1)
        {
            sb.Append('\n');
        }
    }

    return sb.ToString().TrimEnd('\n');
}

// Renders the command reference of a tool for docs/, laid out like the reference of the .NET CLI: a page per command,
// with its synopsis and the tables of its arguments, options and subcommands. The keys are the paths of the files
// relative to the slot of the tool: a folder when the tool has subcommands ("01-Overview.md", "02-Build.md"), or the
// slot page itself ("") when it has none.
static Dictionary<string, string> BuildToolCommandReference(string csproj, List<(string[] CommandPath, string HelpText)> sections)
{
    var helps = sections.ToDictionary(section => string.Join(' ', section.CommandPath), section => ParseCommandHelp(csproj, section.CommandPath, section.HelpText), StringComparer.Ordinal);
    var files = new Dictionary<string, string>(StringComparer.Ordinal);
    if (sections.Count is 1)
    {
        files[""] = BuildCommandReferencePage("Command reference", helps[""], []);
        return files;
    }

    AppendFolder([], "");
    return files;

    void AppendFolder(string[] commandPath, string folder)
    {
        var commands = new List<(string Name, string Description, string Link)>();
        var children = GetChildren(commandPath);
        for (var i = 0; i < children.Count; i++)
        {
            var child = children[i];
            var childHelp = helps[string.Join(' ', child)];
            var name = $"{i + 2:00}-{ToPascalCase(csproj, child[^1])}";
            string link;
            if (GetChildren(child).Count > 0)
            {
                link = name + "/01-Overview.md";
                files[folder + name + "/_folder.yml"] = BuildFolderYaml(child[^1], childHelp.Description);
                AppendFolder(child, folder + name + "/");
            }
            else
            {
                link = name + ".md";
                files[folder + link] = BuildCommandReferencePage(child[^1], childHelp, []);
            }

            commands.Add((child[^1], childHelp.Description, link));
        }

        var help = helps[string.Join(' ', commandPath)];
        var title = commandPath.Length is 0 ? help.CommandName : commandPath[^1];
        files[folder + "01-Overview.md"] = BuildCommandReferencePage(title, help, commands);
    }

    // The subcommands, in the order of the Commands section of their parent
    List<string[]> GetChildren(string[] commandPath)
    {
        var children = sections
            .Select(section => section.CommandPath)
            .Where(path => path.Length == commandPath.Length + 1 && path.AsSpan(0, commandPath.Length).SequenceEqual(commandPath))
            .ToList();
        var order = helps[string.Join(' ', commandPath)].Commands.Select(command => command.Name.Split(' ')[0]).ToList();
        return [.. children.OrderBy(path => order.IndexOf(path[^1]) is var index and >= 0 ? index : int.MaxValue)];
    }
}

static string BuildFolderYaml(string title, string description)
{
    var sb = new StringBuilder();
    sb.Append("title: ").AppendLine(FormatYamlScalar(title));
    if (description is not "")
    {
        sb.Append("description: ").AppendLine(FormatYamlScalar(description.ReplaceLineEndings(" ")));
    }

    return sb.ToString();
}

static string BuildCommandReferencePage(string title, CommandHelp help, IReadOnlyList<(string Name, string Description, string Link)> commands)
{
    var sb = new StringBuilder();
    sb.AppendLine("---");
    sb.Append("title: ").AppendLine(FormatYamlScalar(title));
    sb.Append("description: ").AppendLine(FormatYamlScalar(help.Description is "" ? $"The usage and the options of {help.CommandName}." : help.Description.ReplaceLineEndings(" ")));
    sb.AppendLine("---");
    sb.AppendLine();
    sb.AppendLine("<!-- Generated by eng/update-all.cs from the --help output of the tool. Do not edit. -->");
    sb.AppendLine();
    sb.AppendLine("## Synopsis");
    sb.AppendLine();
    sb.AppendLine("```text");
    foreach (var usage in help.Usage)
    {
        sb.AppendLine(usage);
    }

    sb.AppendLine("```");

    if (help.Description is not "")
    {
        sb.AppendLine();
        sb.AppendLine("## Description");
        sb.AppendLine();
        sb.AppendLine(EscapeMarkdownText(help.Description));
    }

    AppendItems("Arguments", "Argument", help.Arguments);
    AppendItems("Options", "Option", help.Options);

    if (commands.Count > 0)
    {
        sb.AppendLine();
        sb.AppendLine("## Commands");
        sb.AppendLine();
        sb.AppendLine("| Command | Description |");
        sb.AppendLine("| --- | --- |");
        foreach (var command in commands)
        {
            sb.Append("| [").Append(EscapeMarkdownText(command.Name)).Append("](").Append(command.Link).Append(") | ")
                .Append(EscapeMarkdownTableText(command.Description))
                .AppendLine(" |");
        }
    }

    return sb.ToString();

    void AppendItems(string heading, string column, IReadOnlyList<CommandHelpItem> items)
    {
        if (items.Count is 0)
            return;

        var parsedItems = items.Select(ParseItemDescription).ToArray();
        var hasDefault = parsedItems.Any(item => item.Default is not null);
        sb.AppendLine();
        sb.Append("## ").AppendLine(heading);
        sb.AppendLine();
        sb.Append("| ").Append(column).AppendLine(hasDefault ? " | Description | Default |" : " | Description |");
        sb.AppendLine(hasDefault ? "| --- | --- | --- |" : "| --- | --- |");
        for (var i = 0; i < items.Count; i++)
        {
            var (description, defaultValue, isRequired) = parsedItems[i];
            sb.Append("| ")
                .Append(string.Join(", ", items[i].Name.Split(", ").Select(alias => FormatMarkdownCodeSpan(alias).Replace("|", "\\|", StringComparison.Ordinal))))
                .Append(" | ");
            if (isRequired)
            {
                sb.Append("Required. ");
            }

            sb.Append(EscapeMarkdownTableText(description));
            if (hasDefault)
            {
                sb.Append(" | ").Append(defaultValue is null ? "" : FormatMarkdownCodeSpan(defaultValue).Replace("|", "\\|", StringComparison.Ordinal));
            }

            sb.AppendLine(" |");
        }
    }

    // System.CommandLine appends "[default: <value>]" and "[required]" to the description of an argument or an option
    static (string Description, string? Default, bool IsRequired) ParseItemDescription(CommandHelpItem item)
    {
        var description = item.Description;
        var isRequired = false;
        string? defaultValue = null;
        if (description.EndsWith("[required]", StringComparison.Ordinal))
        {
            isRequired = true;
            description = description[..^"[required]".Length].TrimEnd();
        }

        var match = Regex.Match(description, @"^(?<text>.*?)\s*\[default: (?<value>.*)\]$", RegexOptions.Singleline | RegexOptions.ExplicitCapture | RegexOptions.CultureInvariant, Timeout.InfiniteTimeSpan);
        if (match.Success)
        {
            description = match.Groups["text"].Value;
            defaultValue = match.Groups["value"].Value;
        }

        return (description, defaultValue, isRequired);
    }
}

// Parses the --help output of System.CommandLine: sections start with an unindented "<Name>:" line, and the items of
// the Arguments, Options and Commands sections are "  <name>  <description>" lines, aligned on a column. The output is
// not wrapped when it is redirected, so a description takes a single line.
static CommandHelp ParseCommandHelp(string csproj, string[] commandPath, string helpText)
{
    string? section = null;
    var description = new List<string>();
    var usage = new List<string>();
    var items = new Dictionary<string, List<CommandHelpItem>>(StringComparer.Ordinal)
    {
        ["Arguments"] = [],
        ["Options"] = [],
        ["Commands"] = [],
    };

    foreach (var line in helpText.ReplaceLineEndings("\n").Split('\n'))
    {
        if (string.IsNullOrWhiteSpace(line))
            continue;

        if (!line.StartsWith(' ', StringComparison.Ordinal))
        {
            section = line.EndsWith(':', StringComparison.Ordinal) ? line[..^1] : null;
            if (section is not ("Description" or "Usage" or "Arguments" or "Options" or "Commands"))
                throw new InvalidOperationException($"Tool '{csproj}' command '{FormatCommandPath(commandPath)}': unexpected line '{line}' in the --help output. Update the parser of eng/update-all.cs.");

            continue;
        }

        switch (section)
        {
            case null:
                throw new InvalidOperationException($"Tool '{csproj}' command '{FormatCommandPath(commandPath)}': the --help output does not start with a section.");

            case "Description":
                description.Add(line.Trim());
                break;

            case "Usage":
                usage.Add(line.Trim());
                break;

            default:
                var sectionItems = items[section];
                var match = Regex.Match(line, @"^  (?<name>\S(?:.*?\S)?)(?:\s{2,}(?<description>\S.*))?$", RegexOptions.ExplicitCapture | RegexOptions.CultureInvariant, Timeout.InfiniteTimeSpan);
                if (line.StartsWith("   ", StringComparison.Ordinal) && sectionItems.Count > 0)
                {
                    // A description that contains a line break continues on the next lines, indented to its column
                    var last = sectionItems[^1];
                    sectionItems[^1] = last with { Description = (last.Description + " " + line.Trim()).Trim() };
                }
                else if (match.Success)
                {
                    sectionItems.Add(new CommandHelpItem(match.Groups["name"].Value, match.Groups["description"].Value));
                }
                else
                {
                    throw new InvalidOperationException($"Tool '{csproj}' command '{FormatCommandPath(commandPath)}': cannot parse the line '{line}' of the {section} section.");
                }

                break;
        }
    }

    if (usage.Count is 0)
        throw new InvalidOperationException($"Tool '{csproj}' command '{FormatCommandPath(commandPath)}': the --help output has no Usage section.");

    var commandName = usage[0].Split(' ')[0];
    return new CommandHelp(commandName, string.Join('\n', description), [.. usage], items["Arguments"], items["Options"], items["Commands"]);
}

static string ToPascalCase(string csproj, string commandName)
{
    var result = string.Concat(commandName.Split(['-', '_', '.'], StringSplitOptions.RemoveEmptyEntries).Select(part => char.ToUpperInvariant(part[0]) + part[1..]));
    if (!Regex.IsMatch(result, "^[A-Z][A-Za-z0-9]*$", RegexOptions.CultureInvariant, Timeout.InfiniteTimeSpan))
        throw new InvalidOperationException($"Tool '{csproj}': the command '{commandName}' cannot be turned into a page name.");

    return result;
}

static string FormatYamlScalar(string value)
{
    var needsQuotes = value is "" ||
        value.Contains(": ", StringComparison.Ordinal) ||
        value.Contains(" #", StringComparison.Ordinal) ||
        value.EndsWith(':', StringComparison.Ordinal) ||
        value != value.Trim() ||
        "-?:,[]{}#&*!|>'\"%@`".Contains(value[0], StringComparison.Ordinal);
    return needsQuotes ? "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"" : value;
}

static string EscapeMarkdownText(string value)
{
    var sb = new StringBuilder(value.Length);
    foreach (var c in value)
    {
        if (c is '\\' or '`' or '*' or '_' or '[' or ']' or '<' or '>')
        {
            sb.Append('\\');
        }

        sb.Append(c);
    }

    return sb.ToString();
}

static string EscapeMarkdownTableText(string value)
{
    return EscapeMarkdownText(value.ReplaceLineEndings(" ")).Replace("|", "\\|", StringComparison.Ordinal);
}

// A code span whose delimiter is longer than the longest run of backticks of the value
static string FormatMarkdownCodeSpan(string value)
{
    var longestRun = 0;
    var run = 0;
    foreach (var c in value)
    {
        run = c is '`' ? run + 1 : 0;
        longestRun = Math.Max(longestRun, run);
    }

    var delimiter = new string('`', longestRun + 1);
    var padding = longestRun > 0 || value.StartsWith(' ', StringComparison.Ordinal) || value.EndsWith(' ', StringComparison.Ordinal) ? " " : "";
    return delimiter + padding + value + padding + delimiter;
}

static void AppendToolHelpSection(
    List<(string[] CommandPath, string HelpText)> sections,
    HashSet<string> visitedCommandPaths,
    string csproj,
    ToolCommand tool,
    string? toolName,
    string[] commandPath)
{
    var commandPathKey = string.Join('\u001F', commandPath);
    if (!visitedCommandPaths.Add(commandPathKey))
    {
        return;
    }

    var helpText = GetToolHelpText(csproj, tool, toolName, commandPath);
    sections.Add((commandPath, helpText));

    foreach (var subcommandName in GetSubcommandNames(csproj, tool, commandPath))
    {
        var subcommandPath = new string[commandPath.Length + 1];
        commandPath.CopyTo(subcommandPath, 0);
        subcommandPath[^1] = subcommandName;
        AppendToolHelpSection(sections, visitedCommandPaths, csproj, tool, toolName, subcommandPath);
    }
}

static string GetToolHelpText(string csproj, ToolCommand tool, string? toolName, string[] commandPath)
{
    string[] runArgs = [.. tool.Arguments, .. commandPath, "--help"];
    Console.WriteLine($"[update-tool-readme] Getting --help for '{csproj}' command '{FormatCommandPath(commandPath)}' using: {tool.FileName} {string.Join(' ', runArgs)}");

    var (standardOutput, standardError) = RunProcessAndCaptureOutputs(tool.FileName, runArgs, timeout: TimeSpan.FromMinutes(2));
    // The tool writes CRLF on Windows, and the readme files use LF
    var helpText = string.IsNullOrWhiteSpace(standardOutput) ? standardError : standardOutput;
    helpText = TrimEndOfLines(helpText.ReplaceLineEndings("\n")).TrimEnd('\n');
    if (string.IsNullOrWhiteSpace(helpText))
    {
        throw new InvalidOperationException($"Process '{tool.FileName} {string.Join(' ', runArgs)}' produced empty help output.");
    }

    var projectName = Path.GetFileNameWithoutExtension(csproj);
    return RewriteUsageCommandName(helpText, projectName, string.IsNullOrEmpty(toolName) ? projectName : toolName);
}

// System.CommandLine names the root command after the running executable. 'dotnet run' starts the apphost,
// whose file name has no extension on Unix, so the last segment of the project name (".Tool") gets trimmed off.
// Only the usage line is rewritten: a description may legitimately mention the library the tool is built on.
static string RewriteUsageCommandName(string helpText, string projectName, string commandName)
{
    string[] candidates = [projectName, Path.GetFileNameWithoutExtension(projectName)];
    foreach (var candidate in candidates)
    {
        var pattern = $@"(?<=^Usage:\r?\n  ){Regex.Escape(candidate)}(?=[ \r\n]|$)";
        var rewritten = Regex.Replace(helpText, pattern, _ => commandName, RegexOptions.Multiline | RegexOptions.CultureInvariant, Timeout.InfiniteTimeSpan);
        if (rewritten != helpText)
            return rewritten;
    }

    return helpText;
}

static IReadOnlyList<string> GetSubcommandNames(string csproj, ToolCommand tool, string[] commandPath)
{
    var commandLine = commandPath.Length is 0 ? string.Empty : string.Join(' ', commandPath) + " ";
    var suggestDirective = $"[suggest:{commandLine.Length}]";
    string[] runArgs = [.. tool.Arguments, suggestDirective, commandLine];
    Console.WriteLine($"[update-tool-readme] Getting subcommands for '{csproj}' command '{FormatCommandPath(commandPath)}' using: {tool.FileName} {string.Join(' ', runArgs)}");
    var (standardOutput, standardError) = RunProcessAndCaptureOutputs(tool.FileName, runArgs, timeout: TimeSpan.FromMinutes(2));
    var suggestionsOutput = string.IsNullOrWhiteSpace(standardOutput) ? standardError : standardOutput;
    suggestionsOutput = TrimEndOfLines(suggestionsOutput).TrimEnd('\r', '\n');

    var result = new List<string>();
    var existingSuggestions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    foreach (var rawLine in suggestionsOutput.Split('\n'))
    {
        var suggestion = rawLine.TrimEnd('\r').Trim();
        if (string.IsNullOrEmpty(suggestion))
        {
            continue;
        }

        if (suggestion.StartsWith("-", StringComparison.Ordinal) || suggestion.StartsWith("/", StringComparison.Ordinal))
        {
            continue;
        }

        if (suggestion.Contains(' ', StringComparison.Ordinal) || suggestion.Contains('\t', StringComparison.Ordinal))
        {
            continue;
        }

        if (existingSuggestions.Add(suggestion))
        {
            result.Add(suggestion);
        }
    }

    return result;
}

// Builds the tools run by the steps, and returns the command that starts each of them. When includeCommandLineTools is
// set, it also finds the System.CommandLine tools of src/, whose readme contains their --help output.
ToolSet PrepareTools(FullPath rootPath, string targetFramework, IReadOnlyList<FullPath> requiredProjects, bool includeCommandLineTools)
{
    var stopwatch = Stopwatch.StartNew();
    var commandLineToolCandidates = new List<ToolProject>();
    if (includeCommandLineTools)
    {
        // Reading the project file is enough to exclude most projects; only the remaining ones need an MSBuild evaluation
        foreach (var csproj in Directory.EnumerateFiles(rootPath / "src", "*.csproj", SearchOption.AllDirectories))
        {
            var doc = XDocument.Load(csproj);
            var referencesSystemCommandLine = doc.Root?
                .Descendants("PackageReference")
                .Any(node => string.Equals(
                    node.Attribute("Include")?.Value ?? node.Attribute("Update")?.Value,
                    "System.CommandLine",
                    StringComparison.OrdinalIgnoreCase)) is true;
            if (referencesSystemCommandLine)
            {
                var toolName = doc.Root?.Descendants("ToolCommandName").FirstOrDefault()?.Value;
                commandLineToolCandidates.Add(new ToolProject(csproj, toolName, FullPath.FromPath(csproj).Parent / "readme.md"));
            }
        }
    }

    var projectsToEvaluate = requiredProjects.Concat(commandLineToolCandidates.Select(project => FullPath.FromPath(project.Csproj))).Distinct().ToArray();

    // Even when nothing changed, building the tools evaluates the ~60 projects they reference, which takes most of the
    // run. A project whose input files have the same content as at its last build is neither evaluated nor built again.
    var statePath = rootPath / "artifacts" / "update-all" / "tools.json";
    var previousStates = ReadToolBuildStates(statePath);
    var buildInputs = new BuildInputs(rootPath);
    var fingerprints = projectsToEvaluate.ToDictionary(project => project, project => buildInputs.GetFingerprint(project, targetFramework));
    var fingerprintElapsed = stopwatch.Elapsed;

    // The readme step only needs the --help output of a command-line tool, so a tool whose output is in the cache is
    // neither evaluated nor built, unless a step runs it (the templates step runs Templating.Tool)
    var helpCacheKeys = commandLineToolCandidates
        .Select(project => FullPath.FromPath(project.Csproj))
        .ToDictionary(project => project, project => toolHelpCache.GetKey(fingerprints[project]));
    var cachedHelp = new Dictionary<FullPath, List<(string[] CommandPath, string HelpText)>>();
    foreach (var (project, key) in helpCacheKeys)
    {
        if (toolHelpCache.TryGet(key) is { } sections)
        {
            cachedHelp[project] = sections;
        }
    }

    var evaluations = new Dictionary<FullPath, (bool IsExecutable, ToolCommand Command)>();
    var outdatedProjects = new List<FullPath>();
    foreach (var project in projectsToEvaluate.Where(project => requiredProjects.Contains(project) || !cachedHelp.ContainsKey(project)))
    {
        if (previousStates.TryGetValue(project, out var state) && state.Fingerprint == fingerprints[project] && (!(state.IsExecutable || requiredProjects.Contains(project)) || IsBuilt(state)))
        {
            evaluations[project] = (state.IsExecutable, state.Command);
        }
        else
        {
            outdatedProjects.Add(project);
        }
    }

    foreach (var (project, evaluation) in EvaluateToolProjects(rootPath, outdatedProjects, targetFramework))
    {
        evaluations[project] = evaluation;
    }

    // Only executables have their --help output in the cache
    var commandLineTools = commandLineToolCandidates
        .Where(project => cachedHelp.ContainsKey(FullPath.FromPath(project.Csproj)) || evaluations[FullPath.FromPath(project.Csproj)].IsExecutable)
        .OrderBy(project => project.Csproj, StringComparer.OrdinalIgnoreCase)
        .ToArray();

    var projectsToBuild = requiredProjects
        .Concat(commandLineTools.Select(project => FullPath.FromPath(project.Csproj)).Where(project => !cachedHelp.ContainsKey(project)))
        .Distinct()
        .ToArray();
    var outdatedProjectsToBuild = projectsToBuild.Where(outdatedProjects.Contains).ToArray();
    WriteIfNotLlm($"[update-all] Tool projects: {cachedHelp.Count} with their --help output in the cache, {projectsToBuild.Length - outdatedProjectsToBuild.Length} up to date, {outdatedProjectsToBuild.Length} to build (fingerprints of the inputs in {fingerprintElapsed.TotalSeconds:F2}s, evaluation of {outdatedProjects.Count} projects in {(stopwatch.Elapsed - fingerprintElapsed).TotalSeconds:F2}s)");
    BuildProjects(rootPath, outdatedProjectsToBuild, targetFramework);
    WriteIfNotLlm($"[update-all] Tools ready in {stopwatch.Elapsed.TotalSeconds:F2}s");

    // The fingerprints were computed before the build: a file that changes during the build makes the next run build again.
    // The state of a tool that was not evaluated, because its --help output is in the cache, does not change. The outputs of
    // all the projects to build are read after the build, which can rewrite the outputs of a project that another one references.
    foreach (var (project, evaluation) in evaluations)
    {
        var outputs = projectsToBuild.Contains(project) ? GetOutputs(evaluation.Command) : null;
        previousStates[project] = new ToolBuildState(fingerprints[project], evaluation.IsExecutable, evaluation.Command, outputs);
    }

    WriteToolBuildStates(statePath, previousStates);
    return new ToolSet(commandLineTools, projectsToBuild.ToDictionary(project => project, project => evaluations[project].Command), helpCacheKeys, cachedHelp);

    // The sources having the same content as at the last build is not enough: another build of the project, from other sources,
    // can have replaced its outputs since then (sources changed, built in the IDE, then restored)
    static bool IsBuilt(ToolBuildState state) => state.Outputs is not null && state.Outputs == GetOutputs(state.Command);

    // The files of the output folder of the tool, by size and date: a build that writes a file changes its date. The 'dotnet run'
    // command of a project whose properties prevent starting its apphost cannot be checked: it is always built.
    static string? GetOutputs(ToolCommand command)
    {
        if (command.Arguments.Length is not 0 || !File.Exists(command.FileName))
            return null;

        try
        {
            var directory = FullPath.FromPath(command.FileName).Parent;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).Select(FullPath.FromPath).OrderBy(path => path.Value, StringComparer.Ordinal))
            {
                var info = new FileInfo(file);
                hash.AppendData(Encoding.UTF8.GetBytes($"{file.MakePathRelativeTo(directory).Replace('\\', '/')} {info.Length} {info.LastWriteTimeUtc.Ticks}\n"));
            }

            return Convert.ToHexString(hash.GetHashAndReset());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A file was deleted or replaced while this method read the folder
            return null;
        }
    }
}

static Dictionary<FullPath, ToolBuildState> ReadToolBuildStates(FullPath path)
{
    var states = new Dictionary<FullPath, ToolBuildState>();
    try
    {
        if (JsonNode.Parse(File.ReadAllText(path)) is JsonObject root)
        {
            foreach (var (project, node) in root)
            {
                if (node is JsonObject state && state["fingerprint"] is JsonValue fingerprint && state["isExecutable"] is JsonValue isExecutable && state["fileName"] is JsonValue fileName && state["arguments"] is JsonArray arguments)
                {
                    var outputs = state["outputs"] is JsonValue outputsValue ? outputsValue.GetValue<string>() : null;
                    states[FullPath.FromPath(project)] = new ToolBuildState(fingerprint.GetValue<string>(), isExecutable.GetValue<bool>(), new ToolCommand(fileName.GetValue<string>(), [.. arguments.Select(argument => argument?.GetValue<string>() ?? "")]), outputs);
                }
            }
        }
    }
    catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException or FormatException)
    {
        // First run, or a file this script cannot read anymore: build all the tools
    }

    return states;
}

static void WriteToolBuildStates(FullPath path, Dictionary<FullPath, ToolBuildState> states)
{
    var root = new JsonObject();
    foreach (var (project, state) in states.OrderBy(item => item.Key.Value, StringComparer.Ordinal))
    {
        root[project.Value] = new JsonObject
        {
            ["fingerprint"] = state.Fingerprint,
            ["isExecutable"] = state.IsExecutable,
            ["fileName"] = state.Command.FileName,
            ["arguments"] = new JsonArray([.. state.Command.Arguments.Select(argument => (JsonNode?)argument)]),
            ["outputs"] = state.Outputs,
        };
    }

    // Replace the file at once, so a run stopped while it writes does not leave a truncated file
    var temporaryPath = path + ".tmp";
    path.CreateParentDirectory();
    using (var stream = File.Create(temporaryPath))
    using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
    {
        root.WriteTo(writer);
    }

    File.Move(temporaryPath, path, overwrite: true);
}

// Evaluates the projects in a single MSBuild process, which reads the files of the SDK once for all the projects, instead
// of a 'dotnet msbuild -getProperty' process per project. A target that CustomAfterMicrosoftCommonTargets imports into each
// project returns its properties. The property is only set for this evaluation, so it does not change the build of the projects.
static Dictionary<FullPath, (bool IsExecutable, ToolCommand Command)> EvaluateToolProjects(FullPath rootPath, IReadOnlyCollection<FullPath> projects, string targetFramework)
{
    var evaluations = new Dictionary<FullPath, (bool IsExecutable, ToolCommand Command)>();
    if (projects.Count is 0)
        return evaluations;

    var directory = rootPath / "artifacts" / "update-all";
    var targetsPath = directory / "run-info.targets";
    var projectPath = directory / "evaluate-tools.proj";
    Directory.CreateDirectory(directory);
    File.WriteAllText(targetsPath, """
        <Project>
          <Target Name="UpdateAllGetRunInfo" Returns="@(UpdateAllRunInfo)">
            <ItemGroup>
              <UpdateAllRunInfo Include="RunInfo" ProjectPath="$(MSBuildProjectFullPath)" OutputKind="$(OutputKind)" OutputType="$(OutputType)" RunCommand="$(RunCommand)" RunArguments="$(RunArguments)" RunWorkingDirectory="$(RunWorkingDirectory)" />
            </ItemGroup>
          </Target>
        </Project>

        """);

    var evaluationProject = new XElement("Project",
        new XElement("ItemGroup", projects.Select(project => new XElement("ToolProject", new XAttribute("Include", EscapeMSBuild(project))))),
        new XElement("Target",
            new XAttribute("Name", "GetRunInfo"),
            new XAttribute("Returns", "@(RunInfo)"),
            new XElement("MSBuild",
                new XAttribute("Projects", "@(ToolProject)"),
                new XAttribute("Targets", "UpdateAllGetRunInfo"),
                new XAttribute("Properties", $"TargetFramework={EscapeMSBuild(targetFramework)};CustomAfterMicrosoftCommonTargets={EscapeMSBuild(targetsPath)};ArtifactsPath={EscapeMSBuild(GetToolsArtifactsPath(rootPath))}"),
                new XElement("Output", new XAttribute("TaskParameter", "TargetOutputs"), new XAttribute("ItemName", "RunInfo")))));
    File.WriteAllText(projectPath, evaluationProject.ToString() + "\n");

    using var output = JsonDocument.Parse(RunProcessAndCaptureOutput("dotnet", ["msbuild", projectPath, "-nologo", "-v:q", "-t:GetRunInfo", "-getTargetResult:GetRunInfo"]));
    foreach (var item in output.RootElement.GetProperty("TargetResults").GetProperty("GetRunInfo").GetProperty("Items").EnumerateArray())
    {
        string GetMetadata(string name) => item.TryGetProperty(name, out var value) ? value.GetString() ?? "" : "";

        var csproj = FullPath.FromPath(GetMetadata("ProjectPath"));
        var outputKind = GetMetadata("OutputKind");
        var isExecutable = outputKind is not ""
            ? string.Equals(outputKind, "Exe", StringComparison.OrdinalIgnoreCase) || string.Equals(outputKind, "ConsoleApplication", StringComparison.OrdinalIgnoreCase)
            : string.Equals(GetMetadata("OutputType"), "Exe", StringComparison.OrdinalIgnoreCase);

        // Starting the apphost, as 'dotnet run' does, is much faster than 'dotnet run --no-build', which evaluates the project at each call.
        // 'dotnet run' sets DOTNET_ROOT for this script, so the apphost finds the same runtime.
        var runCommand = GetMetadata("RunCommand");
        var command = runCommand is not "" && GetMetadata("RunArguments") is "" && GetMetadata("RunWorkingDirectory") is ""
            ? new ToolCommand(runCommand, [])
            : new ToolCommand("dotnet", ["run", "--no-build", "--project", csproj, "--framework", targetFramework, $"-p:ArtifactsPath={GetToolsArtifactsPath(rootPath)}", "--"]);
        evaluations[csproj] = (isExecutable, command);
    }

    foreach (var project in projects)
    {
        if (!evaluations.ContainsKey(project))
            throw new InvalidOperationException($"The evaluation of the tool projects did not return the properties of '{project}'.");
    }

    return evaluations;

    // The characters that MSBuild expands in item specifications and in the list of properties of the MSBuild task
    static string EscapeMSBuild(string value)
    {
        return value
            .Replace("%", "%25", StringComparison.Ordinal)
            .Replace("$", "%24", StringComparison.Ordinal)
            .Replace("@", "%40", StringComparison.Ordinal)
            .Replace("'", "%27", StringComparison.Ordinal)
            .Replace(";", "%3B", StringComparison.Ordinal)
            .Replace("?", "%3F", StringComparison.Ordinal)
            .Replace("*", "%2A", StringComparison.Ordinal);
    }
}

// The bin and obj folders of the tools run by the steps, apart from the ones of the regular builds
static FullPath GetToolsArtifactsPath(FullPath rootPath) => rootPath / "artifacts" / "update-all";

// 'dotnet build' takes a single project, so the projects are listed in a temporary solution. Building them together lets
// MSBuild build their shared dependencies once, instead of several builds racing on the same files.
static void BuildProjects(FullPath rootPath, IReadOnlyCollection<FullPath> projects, string targetFramework)
{
    if (projects.Count is 0)
        return;

    var solutionPath = rootPath / "artifacts" / "update-all" / "tools.slnx";
    Directory.CreateDirectory(solutionPath.Parent);
    var solution = new XElement("Solution", projects
        .Select(project => project.MakePathRelativeTo(solutionPath.Parent).Replace('\\', '/'))
        .Order(StringComparer.Ordinal)
        .Select(path => new XElement("Project", new XAttribute("Path", path))));
    File.WriteAllText(solutionPath, solution.ToString() + "\n");

    // The steps only run the tools, and the analyzers take most of the compilation time, so the build does not run them (the
    // source generators still run). The outputs go to their own folder: a build without the analyzers makes the next regular
    // build of all its projects, even the ones that were up to date, compile again to run them (*.BuildWithSkipAnalyzers). This
    // includes Meziantou.Framework.FullPath, that this script references, which recompiles this script at its next start.
    // -mt (MSBuild multithreaded mode) builds the projects on threads of one process; it does not change the outputs.
    string[] buildArgs = ["build", solutionPath, "--framework", targetFramework, "-mt", "-p:RunAnalyzers=false", $"-p:ArtifactsPath={GetToolsArtifactsPath(rootPath)}"];
    TimeSpan[] retryDelays = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15)];
    // A build uses all the processors, in MSBuild and in the compiler server, so it takes a slot of the builds instead of the processes
    _ = RunProcessAndCaptureOutput("dotnet", buildArgs, timeout: TimeSpan.FromMinutes(15), retryDelays: retryDelays, semaphore: MachineWideLimits.Builds);
}

static string RunProcessAndCaptureOutput(string fileName, string[] arguments, TimeSpan? timeout = null, IReadOnlyList<TimeSpan>? retryDelays = null, FileLockSemaphore? semaphore = null)
{
    return RunProcessAndCaptureOutputs(fileName, arguments, timeout, retryDelays, semaphore).StandardOutput;
}

static (string StandardOutput, string StandardError) RunProcessAndCaptureOutputs(string fileName, string[] arguments, TimeSpan? timeout = null, IReadOnlyList<TimeSpan>? retryDelays = null, FileLockSemaphore? semaphore = null)
{
    retryDelays ??= [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3)];
    for (var attempt = 0; ; attempt++)
    {
        try
        {
            return RunProcessAndCaptureOutputsCore(fileName, arguments, timeout, semaphore ?? MachineWideLimits.Processes);
        }
        catch (Exception ex) when ((ex is TimeoutException or InvalidOperationException) && attempt < retryDelays.Count)
        {
            var retryDelay = retryDelays[attempt];
            Console.Error.WriteLine($"WARNING: Process '{fileName} {string.Join(' ', arguments)}' failed on attempt {attempt + 1}/{retryDelays.Count + 1}. Retrying in {retryDelay.TotalSeconds:F0}s...");
            Console.Error.WriteLine(ex.Message);
            Thread.Sleep(retryDelay);
        }
    }
}

static (string StandardOutput, string StandardError) RunProcessAndCaptureOutputsCore(string fileName, string[] arguments, TimeSpan? timeout, FileLockSemaphore semaphore)
{
    // The timeout starts once the process starts, not while it waits for a slot
    using var slot = semaphore.Acquire();
    var effectiveTimeout = timeout ?? TimeSpan.FromMinutes(2);
    var psi = new ProcessStartInfo(fileName)
    {
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        UseShellExecute = false,
        Environment = { ["TERM"] = "dumb" },
    };
    foreach (var arg in arguments)
    {
        psi.ArgumentList.Add(arg);
    }

    using var process = Process.Start(psi)!;
    var standardOutputTask = process.StandardOutput.ReadToEndAsync();
    var standardErrorTask = process.StandardError.ReadToEndAsync();
    if (!process.WaitForExit((int)effectiveTimeout.TotalMilliseconds))
    {
        // On .NET 11 RC macOS, killing the process tree never returns when another child process exits meanwhile (dotnet/runtime#131944)
        process.Kill(entireProcessTree: !OperatingSystem.IsMacOS());
        throw new TimeoutException($"Process '{fileName} {string.Join(' ', arguments)}' did not complete within {effectiveTimeout}.");
    }

    var output = standardOutputTask.GetAwaiter().GetResult();
    var error = standardErrorTask.GetAwaiter().GetResult();
    if (process.ExitCode is not 0)
    {
        throw new InvalidOperationException(BuildProcessFailureMessage(fileName, arguments, process.ExitCode, output, error));
    }

    return (output, error);
}

static string BuildProcessFailureMessage(string fileName, string[] arguments, int exitCode, string standardOutput, string standardError)
{
    var sb = new StringBuilder();
    sb.Append("Process '");
    sb.Append(fileName);
    sb.Append(' ');
    sb.Append(string.Join(' ', arguments));
    sb.Append("' exited with code ");
    sb.Append(exitCode);
    sb.Append('.');

    if (!string.IsNullOrWhiteSpace(standardOutput))
    {
        sb.AppendLine();
        sb.AppendLine();
        sb.AppendLine("Standard output:");
        sb.AppendLine(standardOutput.TrimEnd());
    }

    if (!string.IsNullOrWhiteSpace(standardError))
    {
        sb.AppendLine();
        sb.AppendLine();
        sb.AppendLine("Standard error:");
        sb.AppendLine(standardError.TrimEnd());
    }

    return sb.ToString();
}

static string TrimEndOfLines(string text)
{
    return Regex.Replace(text, "[ \\t]+(?=\\r?\\n|$)", string.Empty, RegexOptions.CultureInvariant, Timeout.InfiniteTimeSpan);
}

static string FormatCommandPath(string[] commandPath)
{
    return commandPath.Length is 0 ? "(root)" : string.Join(' ', commandPath);
}

static string GetLatestTargetFramework(FullPath rootPath)
{
    var directoryBuildProps = XDocument.Load(rootPath / "Directory.Build.props");
    return directoryBuildProps.Root?.Descendants("LatestTargetFramework").FirstOrDefault()?.Value ?? throw new InvalidOperationException("Cannot find LatestTargetFramework");
}

static int RunProcessAndReturnExitCodeWithRetry(FullPath workingDirectory, string fileName, string[] arguments, IReadOnlyList<TimeSpan> retryDelays)
{
    for (var attempt = 0; ; attempt++)
    {
        var exitCode = RunProcessAndReturnExitCode(workingDirectory, fileName, arguments);
        if (exitCode is 0 || attempt >= retryDelays.Count)
            return exitCode;

        var retryDelay = retryDelays[attempt];
        Console.Error.WriteLine($"WARNING: Process '{fileName} {string.Join(' ', arguments)}' failed on attempt {attempt + 1}/{retryDelays.Count + 1} with exit code {exitCode}. Retrying in {retryDelay.TotalSeconds:F0}s...");
        Thread.Sleep(retryDelay);
    }
}

static int RunProcessAndReturnExitCode(FullPath workingDirectory, string fileName, string[] arguments)
{
    var psi = new ProcessStartInfo(fileName)
    {
        UseShellExecute = false,
        WorkingDirectory = workingDirectory,
        Environment = { ["TERM"] = "dumb" },
    };

    foreach (var argument in arguments)
    {
        psi.ArgumentList.Add(argument);
    }

    using var slot = MachineWideLimits.Processes.Acquire();
    using var process = Process.Start(psi)!;
    process.WaitForExit();
    return process.ExitCode;
}

static bool IsPackableProject(string csprojPath)
{
    var doc = XDocument.Load(csprojPath);
    var isPackable = doc.Root?.Descendants("IsPackable").FirstOrDefault()?.Value;
    return !string.Equals(isPackable, "False", StringComparison.OrdinalIgnoreCase);
}

// A project whose file sets IncludeInRepositoryReadme to false, such as the 257 generated map packages of
// src/Meziantou.Framework.Geo.Maps.Data, is neither listed in README.md nor in the packageIds of the documentation:
// docs/GeoMaps documents them as a family
static bool IsIncludedInRepositoryReadme(string csprojPath)
{
    var doc = XDocument.Load(csprojPath);
    var value = doc.Root?.Descendants("IncludeInRepositoryReadme").FirstOrDefault()?.Value;
    return !string.Equals(value, "False", StringComparison.OrdinalIgnoreCase);
}

static FullPath GetRepositoryRoot()
{
    return FullPath.CurrentDirectory().FindRequiredGitRepositoryRoot();
}

void WriteIfNotLlm(string message)
{
    if (!isLlm)
    {
        Console.WriteLine(message);
    }
}

internal readonly record struct AnalyzerRule(
    string Id,
    string Category,
    string Title,
    string DefaultSeverity,
    bool IsEnabledByDefault);

internal readonly record struct ToolProject(string Csproj, string? ToolName, string ToolReadme);

internal sealed record ToolCommand(string FileName, string[] Arguments);

// The command-line tools whose --help output is in the cache are not built, so they have no command
internal sealed record ToolSet(
    IReadOnlyList<ToolProject> CommandLineTools,
    IReadOnlyDictionary<FullPath, ToolCommand> Commands,
    IReadOnlyDictionary<FullPath, string> HelpCacheKeys,
    IReadOnlyDictionary<FullPath, List<(string[] CommandPath, string HelpText)>> CachedHelp);

// Outputs identifies the files of the output folder after the last build, or is null when they cannot be checked
internal sealed record ToolBuildState(string Fingerprint, bool IsExecutable, ToolCommand Command, string? Outputs);

// The --help output of the command-line tools, shared by the runs of the user on the machine. A new worktree, whose
// artifacts folder is empty, reuses the output of the tools whose input files have the same content as in another
// worktree, instead of building them and their dependencies. This script processes the output, so the key also contains
// its content. CI starts with an empty cache, so it runs all the tools.
internal sealed class ToolHelpCache(FullPath directory, string scriptHash)
{
    private static readonly TimeSpan Retention = TimeSpan.FromDays(30);

    public string GetKey(string fingerprint) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprint + " " + scriptHash)));

    public List<(string[] CommandPath, string HelpText)>? TryGet(string key)
    {
        var path = directory / (key + ".json");
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(path));
            var sections = new List<(string[] CommandPath, string HelpText)>();
            foreach (var section in document.RootElement.GetProperty("sections").EnumerateArray())
            {
                sections.Add(([.. section.GetProperty("commandPath").EnumerateArray().Select(segment => segment.GetString() ?? "")], section.GetProperty("helpText").GetString() ?? ""));
            }

            // GetToolHelpSections returns a root section and no empty section: another entry was not written by it
            if (!sections.Any(section => section.CommandPath.Length is 0) || sections.Any(section => string.IsNullOrWhiteSpace(section.HelpText)))
                return null;

            // Set deletes the entries that no run used for a while
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
            return sections;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }

    public void Set(string key, string project, List<(string[] CommandPath, string HelpText)> sections)
    {
        try
        {
            Directory.CreateDirectory(directory);

            // Several runs can write the same entry at the same time
            var temporaryPath = directory / $"{key}.{Guid.NewGuid():N}.tmp";
            using (var stream = File.Create(temporaryPath))
            using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
            {
                writer.WriteStartObject();
                writer.WriteString("project", project);
                writer.WriteStartArray("sections");
                foreach (var (commandPath, helpText) in sections)
                {
                    writer.WriteStartObject();
                    writer.WriteStartArray("commandPath");
                    foreach (var segment in commandPath)
                    {
                        writer.WriteStringValue(segment);
                    }

                    writer.WriteEndArray();
                    writer.WriteString("helpText", helpText);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
                writer.WriteEndObject();
            }

            File.Move(temporaryPath, directory / (key + ".json"), overwrite: true);

            var expiration = DateTime.UtcNow - Retention;
            foreach (var file in Directory.EnumerateFiles(directory))
            {
                if (File.GetLastWriteTimeUtc(file) < expiration)
                {
                    File.Delete(file);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The next run computes the output again
        }
    }
}

internal readonly record struct CommandHelpItem(string Name, string Description);

internal sealed record CommandHelp(
    string CommandName,
    string Description,
    string[] Usage,
    IReadOnlyList<CommandHelpItem> Arguments,
    IReadOnlyList<CommandHelpItem> Options,
    IReadOnlyList<CommandHelpItem> Commands);

internal readonly record struct ToolReadmeUpdate(string ToolReadme, string OriginalContent, string NewContent)
{
    public bool HasChanges => !string.Equals(OriginalContent, NewContent, StringComparison.Ordinal);
}

// Finds the files that the build of a project reads, without MSBuild: the folders of the projects it references,
// transitively, and the files that their project files and the shared build files (Directory.Build.*, global.json, ...)
// name in Include, Update and Project attributes, such as the files of common/. The conditions are ignored, so the list
// is a superset, but a path that uses an MSBuild property other than MSBuildThisFileDirectory is not followed. A missed
// input only makes a local run reuse a tool built from older files: CI starts from an empty folder and builds all the tools.
internal sealed class BuildInputs(FullPath rootPath)
{
    private static readonly string[] SharedBuildFileNames = ["Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props"];
    private static readonly string[] PathAttributeNames = ["Include", "Update", "Project"];

    // Items whose Include is a name, not a path
    private static readonly HashSet<string> NonPathItemNames = new(StringComparer.Ordinal) { "PackageReference", "PackageVersion", "GlobalPackageReference", "FrameworkReference", "Using", "InternalsVisibleTo" };

    private readonly Dictionary<FullPath, string> _fileHashes = [];
    private readonly Dictionary<(FullPath Directory, string FileNamePattern, bool IncludeMarkdown), string> _directoryHashes = [];
    private readonly Dictionary<FullPath, BuildFileReference[]> _references = [];

    // Changes when the content of a file that the build of the project reads changes. Compares contents, not dates: the
    // templates step rewrites the generated files at each run, even when their content does not change.
    public string GetFingerprint(FullPath project, string targetFramework)
    {
        var projects = new HashSet<FullPath>();
        var buildFiles = new HashSet<(FullPath File, FullPath ProjectDirectory)>();
        var files = new HashSet<FullPath> { rootPath / "global.json", rootPath / "NuGet.Config" };
        var directories = new HashSet<(FullPath Directory, string FileNamePattern)>();
        var projectDirectories = new HashSet<FullPath>();
        var pendingProjects = new Queue<FullPath>();
        pendingProjects.Enqueue(project);
        while (pendingProjects.TryDequeue(out var current))
        {
            if (!projects.Add(current))
                continue;

            var projectDirectory = current.Parent;
            projectDirectories.Add(projectDirectory);
            AddBuildFile(current, projectDirectory);
            for (var directory = projectDirectory; directory == rootPath || directory.IsChildOf(rootPath); directory = directory.Parent)
            {
                foreach (var name in SharedBuildFileNames)
                {
                    AddBuildFile(directory / name, projectDirectory);
                }
            }
        }

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        AppendLine(hash, "update-all-tools-v2 " + targetFramework);

        // The build of a project does not read the Markdown files of its folder (readme, documentation), which the readme and
        // snippets steps rewrite after the fingerprints are computed. A project that embeds one names it in an item, which
        // adds the file, or the files of the folder that the pattern can match, to the fingerprint.
        foreach (var directory in projectDirectories.OrderBy(path => path.Value, StringComparer.Ordinal))
        {
            AppendLine(hash, "project " + GetRelativePath(directory) + "/ " + GetDirectoryHash(directory, "*", includeMarkdown: false));
        }

        foreach (var (directory, fileNamePattern) in directories.OrderBy(item => item.Directory.Value, StringComparer.Ordinal).ThenBy(item => item.FileNamePattern, StringComparer.Ordinal))
        {
            AppendLine(hash, "items " + GetRelativePath(directory) + "/" + fileNamePattern + " " + GetDirectoryHash(directory, fileNamePattern, includeMarkdown: true));
        }

        foreach (var file in files.OrderBy(path => path.Value, StringComparer.Ordinal))
        {
            AppendLine(hash, GetRelativePath(file) + " " + GetFileHash(file));
        }

        return Convert.ToHexString(hash.GetHashAndReset());

        // A file imported by several projects can name different files for each of them
        void AddBuildFile(FullPath path, FullPath projectDirectory)
        {
            files.Add(path);
            if (!buildFiles.Add((path, projectDirectory)) || !File.Exists(path))
                return;

            foreach (var reference in GetReferences(path))
            {
                var value = reference.Path.Replace("$(MSBuildProjectDirectory)", projectDirectory.Value, StringComparison.Ordinal);
                if (value.Contains("$(", StringComparison.Ordinal))
                    continue;

                // MSBuild reads the path of an import from the folder of the file that contains it, and the path of an
                // item from the folder of the project, even when a shared build file contains the item
                var isImport = reference.ElementName is "Import";
                var baseDirectory = isImport ? path.Parent : projectDirectory;
                var wildcardIndex = value.AsSpan().IndexOfAny('*', '?');
                if (wildcardIndex >= 0)
                {
                    // The files of the folder of the part of the pattern that has no wildcard, in any subfolder, whose name
                    // matches the last segment of the pattern ('**/*.tt' matches the .tt files of the folder of the project)
                    var fileNamePattern = value[(value.AsSpan().LastIndexOf('/') + 1)..];
                    directories.Add((FullPath.Combine(baseDirectory, value[..(value.AsSpan(0, wildcardIndex).LastIndexOf('/') + 1)]), fileNamePattern is "**" ? "*" : fileNamePattern));
                    continue;
                }

                var target = FullPath.Combine(baseDirectory, value);
                if (isImport)
                {
                    AddBuildFile(target, projectDirectory);
                }
                else if (reference.ElementName is "ProjectReference")
                {
                    pendingProjects.Enqueue(target);
                }
                else if (Directory.Exists(target))
                {
                    directories.Add((target, "*"));
                }
                else
                {
                    files.Add(target);
                }
            }
        }
    }

    private string GetRelativePath(FullPath path) => path.MakePathRelativeTo(rootPath).Replace('\\', '/');

    private static void AppendLine(IncrementalHash hash, string value) => hash.AppendData(Encoding.UTF8.GetBytes(value + "\n"));

    private string GetDirectoryHash(FullPath directory, string fileNamePattern, bool includeMarkdown)
    {
        if (_directoryHashes.TryGetValue((directory, fileNamePattern, includeMarkdown), out var result))
            return result;

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        if (Directory.Exists(directory))
        {
            foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).Select(FullPath.FromPath).OrderBy(path => path.Value, StringComparer.Ordinal))
            {
                if (!FileSystemName.MatchesSimpleExpression(fileNamePattern, file.Name, ignoreCase: true) || (!includeMarkdown && string.Equals(file.Extension, ".md", StringComparison.OrdinalIgnoreCase)))
                    continue;

                AppendLine(hash, file.MakePathRelativeTo(directory).Replace('\\', '/') + " " + GetFileHash(file));
            }
        }
        else
        {
            AppendLine(hash, "missing");
        }

        result = Convert.ToHexString(hash.GetHashAndReset());
        _directoryHashes[(directory, fileNamePattern, includeMarkdown)] = result;
        return result;
    }

    private string GetFileHash(FullPath path)
    {
        if (_fileHashes.TryGetValue(path, out var result))
            return result;

        try
        {
            // Another step can write a file of the folder at the same time
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            result = Convert.ToHexString(SHA256.HashData(stream));
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            result = "missing";
        }
        catch (IOException)
        {
            // A process writes the file without sharing it: consider it changed
            result = "locked " + Guid.NewGuid().ToString("N");
        }

        _fileHashes[path] = result;
        return result;
    }

    // The paths of the Include, Update and Project attributes of a project or build file, with '/' separators, relative
    // or absolute when they start with $(MSBuildThisFileDirectory)
    private BuildFileReference[] GetReferences(FullPath path)
    {
        if (_references.TryGetValue(path, out var references))
            return references;

        var result = new List<BuildFileReference>();
        try
        {
            var directory = path.Parent.Value + "/";
            foreach (var element in XDocument.Load(path).Descendants())
            {
                var elementName = element.Name.LocalName;
                if (NonPathItemNames.Contains(elementName))
                    continue;

                foreach (var attributeName in PathAttributeNames)
                {
                    var value = element.Attribute(attributeName)?.Value;
                    if (value is null)
                        continue;

                    foreach (var item in value.Replace("$(MSBuildThisFileDirectory)", directory, StringComparison.Ordinal).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        if (!item.Contains("@(", StringComparison.Ordinal) && !item.Contains("%(", StringComparison.Ordinal))
                        {
                            result.Add(new BuildFileReference(elementName, item.Replace('\\', '/')));
                        }
                    }
                }
            }
        }
        catch (XmlException)
        {
            // The build fails on this file. Its content is part of the fingerprint, so the next run sees when it is fixed.
        }

        references = [.. result];
        _references[path] = references;
        return references;
    }

    private sealed record BuildFileReference(string ElementName, string Path);
}

// The agents that work in several worktrees run update-all at the same time, and each run builds the tools and starts dozens
// of processes. These limits are shared by all the runs of the user on the machine, so the runs wait for each other instead
// of slowing down the machine.
internal static class MachineWideLimits
{
    public const string MaxBuildsVariable = "UPDATE_ALL_MAX_BUILDS";
    public const string MaxProcessesVariable = "UPDATE_ALL_MAX_PROCESSES";

    // The folder that the runs of the user on the machine share: the locks of the limits, and the cache of the --help output of the tools
    public static readonly FullPath SharedDirectory = FullPath.FromPath(Path.GetTempPath()) / ("Meziantou.Framework.update-all." + Environment.UserName);

    public static FileLockSemaphore Builds { get; } = Create("build", MaxBuildsVariable, defaultCount: 1, "builds of the tools");

    public static FileLockSemaphore Processes { get; } = Create("process", MaxProcessesVariable, Environment.ProcessorCount, "processes");

    private static FileLockSemaphore Create(string name, string variable, int defaultCount, string description)
    {
        var count = defaultCount;
        var value = Environment.GetEnvironmentVariable(variable);
        if (!string.IsNullOrWhiteSpace(value) && (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out count) || count <= 0))
            throw new InvalidOperationException($"The environment variable {variable} must be a positive integer. Current value: '{value}'.");

        return new FileLockSemaphore(SharedDirectory, name, count,$"[update-all] Waiting for other runs of update-all on this machine: {variable} limits the {description} at the same time to {count}");
    }
}

// A semaphore shared by the processes of the machine. Each slot is a file, locked by opening it without sharing (flock on
// Unix). The operating system releases the lock when the process exits, even when it crashes or is killed, and the
// child processes do not inherit it.
internal sealed class FileLockSemaphore(FullPath directory, string name, int count, string waitMessage)
{
    private int _nextSlot = Environment.ProcessId;
    private int _isWaitReported;

    public int Count => count;

    public IDisposable Acquire()
    {
        // The processes and the threads start at different slots, so they do not all try the same files first
        var firstSlot = Interlocked.Increment(ref _nextSlot) % count;
        while (true)
        {
            // At the first use, or after a clean-up of the temporary folder
            Directory.CreateDirectory(directory);
            for (var i = 0; i < count; i++)
            {
                var slot = TryLock(directory / $"{name}-{(firstSlot + i) % count}.lock");
                if (slot is not null)
                    return slot;
            }

            if (Interlocked.Exchange(ref _isWaitReported, 1) is 0)
            {
                Console.WriteLine(waitMessage);
            }

            Thread.Sleep(200);
        }
    }

    private static FileStream? TryLock(FullPath path)
    {
        try
        {
            return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, bufferSize: 1);
        }
        catch (IOException)
        {
            // Another process, or another thread of this process, holds the slot
            return null;
        }
    }
}
