using System.Collections.Concurrent;
using System.ComponentModel;
using System.Text.Json;
using Meziantou.Framework;

namespace Meziantou.FileReferencer;

/// <summary>Updates the references of the files. A file is updated after the files it references, so it gets their new content.</summary>
internal sealed class ReferenceUpdater(EndOfLineOption defaultEol, bool check, FullPath? root)
{
    private const string FileReferencesFileName = "FileReferences.json";

    private readonly FileDownloader _downloader = new();
    private readonly ConcurrentDictionary<(FullPath Folder, FullPath InputFolder), RootFolder> _rootsByFolder = [];
    private readonly ConcurrentDictionary<(FullPath Path, bool LimitsReads), RootFolder> _roots = [];

    // With the check option, the files that reference an outdated file are compared to its future content
    private readonly ConcurrentDictionary<FullPath, LocalFile> _updatedFiles = [];
    private int _hasErrors;
    private int _hasOutdatedFiles;

    public bool HasErrors => _hasErrors is not 0;
    public bool HasOutdatedFiles => _hasOutdatedFiles is not 0;

    public async Task UpdateAsync(IReadOnlyCollection<InputFile> files, CancellationToken cancellationToken)
    {
        InputFile[] distinctFiles = [.. files.DistinctBy(file => FullPath.FromPath(file.Path))];
        var nodesByFile = new List<UpdateNode>[distinctFiles.Length];
        await Parallel.ForAsync(0, distinctFiles.Length, CreateParallelOptions(cancellationToken), async (index, cancellationToken) =>
        {
            var file = distinctFiles[index];
            try
            {
                nodesByFile[index] = Path.GetFileName(file.Path) == FileReferencesFileName
                    ? await ReadFileReferencesAsync(file, cancellationToken)
                    : await ReadDocumentAsync(file, cancellationToken);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
            {
                nodesByFile[index] = [];
                ReportError($"Error in file {file.Path}: cannot read the file: {ex.Message}");
            }
        });

        var nodes = GetDistinctNodes([.. nodesByFile.SelectMany(items => items)]);
        await AddDependenciesAsync(nodes, cancellationToken);
        await ProcessAsync(nodes, cancellationToken);

        foreach (var node in nodes.Values)
        {
            if (!check && node is CopyNode && node.ActualPath.Name == FileReferencesFileName && _updatedFiles.ContainsKey(node.ActualPath))
            {
                ReportError($"Error in file {node.SourcePath}: the file {node.Path} was updated. Run the tool again to process its references");
            }
        }
    }

    private static ParallelOptions CreateParallelOptions(CancellationToken cancellationToken) => new()
    {
        MaxDegreeOfParallelism = Environment.ProcessorCount,
        CancellationToken = cancellationToken,
    };

    private async Task<List<UpdateNode>> ReadDocumentAsync(InputFile file, CancellationToken cancellationToken)
    {
        const long CandidateScanThreshold = 64 * 1024;
        if (new FileInfo(file.Path).Length >= CandidateScanThreshold &&
            !await FileUtilities.ContainsReferenceCandidateAsync(file.Path, XmlDocReferenceUpdater.IsSupported(file.Path), cancellationToken))
        {
            return [];
        }

        var content = await File.ReadAllBytesAsync(file.Path, cancellationToken);
        var text = FileUtilities.Decode(content, out var encoding);
        var document = ReferenceDocument.TryParse(file.Path, text);
        if (document is null)
            return [];

        return [new DocumentNode(file.Path, RootFolder.Resolve(FullPath.FromPath(file.Path)), GetRoot(file), content, text, encoding, document)];
    }

    private async Task<List<UpdateNode>> ReadFileReferencesAsync(InputFile file, CancellationToken cancellationToken)
    {
        FileReferences? fileReferences;
        try
        {
            await using var stream = File.OpenRead(file.Path);
            fileReferences = await JsonSerializer.DeserializeAsync(stream, SourceGenerationContext.Default.FileReferences, cancellationToken);
        }
        catch (JsonException ex)
        {
            ReportError($"Error in file {file.Path}: cannot read the references: {ex.Message}");
            return [];
        }

        var fileRoot = GetRoot(file);
        var folder = FullPath.FromPath(file.Path).Parent;
        var result = new List<UpdateNode>();
        foreach (var (fileName, fileReference) in fileReferences?.References ?? [])
        {
            if (fileReference?.Ref is not { } reference)
                continue;

            try
            {
                var path = fileRoot.GetWritablePath(folder / fileName);
                result.Add(new CopyNode(file.Path, fileName, reference, path, fileRoot));
            }
            catch (Exception ex) when (ex is ReferenceException or ArgumentException)
            {
                ReportError($"Error in file {file.Path}: cannot update file {fileName} with reference {reference}: {ex.Message}");
            }
        }

        return result;
    }

    private RootFolder GetRoot(InputFile file)
    {
        var folder = FullPath.FromPath(file.Path).Parent;
        return _rootsByFolder.GetOrAdd((folder, file.InputFolder), key =>
        {
            var result = RootFolder.Create(key.Folder, key.InputFolder, root);
            return _roots.GetOrAdd((result.Path, result.LimitsReads), result);
        });
    }

    /// <summary>Keeps one node for each file: two paths can be the same file, when one of them is a link.</summary>
    private static Dictionary<FullPath, UpdateNode> GetDistinctNodes(List<UpdateNode> nodes)
    {
        var result = new Dictionary<FullPath, UpdateNode>();
        foreach (var node in nodes.OfType<CopyNode>())
        {
            if (!result.TryAdd(node.ActualPath, node))
            {
                ((CopyNode)result[node.ActualPath]).Duplicates.Add(node);
            }
        }

        // A file that is a copy of another one stays identical to it, so its own references are not updated.
        // The path that is not a link comes first, because the references are relative to it.
        foreach (var node in nodes.OfType<DocumentNode>().OrderBy(node => FullPath.FromPath(node.Path).IsSymbolicLink()))
        {
            result.TryAdd(node.ActualPath, node);
        }

        return result;
    }

    private static async Task AddDependenciesAsync(Dictionary<FullPath, UpdateNode> nodes, CancellationToken cancellationToken)
    {
        await Parallel.ForEachAsync(nodes.Values, CreateParallelOptions(cancellationToken), async (node, _) =>
        {
            var references = await node.GetReferencesAsync();
            node.ReferenceCount = references.Count;
            foreach (var (sourcePath, reference, root) in references)
            {
                if (FileDownloader.TryGetRemoteUri(reference, out var _))
                    continue;

                try
                {
                    if (nodes.TryGetValue(ContentLoader.GetLocalPath(sourcePath, reference, root), out var dependency) && !node.Dependencies.Contains(dependency))
                    {
                        node.Dependencies.Add(dependency);
                    }
                }
                catch (ReferenceException)
                {
                    // The error is reported when the reference is updated
                }
            }
        });
    }

    private async Task ProcessAsync(Dictionary<FullPath, UpdateNode> nodes, CancellationToken cancellationToken)
    {
        using var semaphore = new SemaphoreSlim(Environment.ProcessorCount);
        var tasks = new Dictionary<UpdateNode, Task>();
        foreach (var group in DependencySorter.Sort(nodes.Values))
        {
            Task[] dependencies = [.. group.SelectMany(node => node.Dependencies).Where(tasks.ContainsKey).Select(node => tasks[node]).Distinct()];
            var task = Task.Run(async () =>
            {
                await Task.WhenAll(dependencies);
                await semaphore.WaitAsync(cancellationToken);
                try
                {
                    await ProcessGroupAsync(group, cancellationToken);
                }
                finally
                {
                    semaphore.Release();
                }
            }, cancellationToken);

            foreach (var node in group)
            {
                tasks.Add(node, task);
            }
        }

        await Task.WhenAll(tasks.Values);
    }

    /// <param name="group">A single file, or files that reference each other</param>
    private async Task ProcessGroupAsync(IReadOnlyList<UpdateNode> group, CancellationToken cancellationToken)
    {
        var results = await RenderAsync(path => _updatedFiles.GetValueOrDefault(path));
        if (group.Count > 1 || group[0].Dependencies.Contains(group[0]))
        {
            // The files can reference each other when the referenced lines are not themselves the content of a reference.
            // Each update gives its final content to at least one more reference. Otherwise, the references are circular.
            // The content of circular references can double at each update, so its size is limited too.
            const long MaxLength = 64 * 1024 * 1024;
            var maxUpdateCount = group.Sum(node => node.ReferenceCount);
            var isStable = false;
            for (var i = 0; i < maxUpdateCount && !isStable && results.Sum(result => result.Content?.LongLength ?? 0) <= MaxLength; i++)
            {
                var previousResults = results;
                results = await RenderAsync(path => GetGroupFile(path, previousResults));
                isStable = results.Zip(previousResults, (result, previousResult) => result.HasSameContent(previousResult)).All(isSame => isSame);
            }

            if (!isStable)
            {
                results = await RenderAsync(path => group.Any(node => node.ActualPath == path)
                    ? throw new ReferenceException($"The reference is circular. These files reference each other: {string.Join(", ", group.Select(node => node.Path))}.")
                    : _updatedFiles.GetValueOrDefault(path));
            }
        }

        for (var i = 0; i < group.Count; i++)
        {
            await WriteAsync(group[i], results[i]);
        }

        async Task<UpdateResult[]> RenderAsync(Func<FullPath, LocalFile?> getUpdatedFile)
        {
            var loader = new ContentLoader(_downloader, getUpdatedFile);
            var result = new UpdateResult[group.Count];
            for (var i = 0; i < group.Count; i++)
            {
                result[i] = await group[i].RenderAsync(loader, defaultEol, cancellationToken);
            }

            return result;
        }

        LocalFile? GetGroupFile(FullPath path, UpdateResult[] results)
        {
            for (var i = 0; i < group.Count; i++)
            {
                if (group[i].ActualPath == path && results[i].Content is { } content)
                    return new LocalFile(content);
            }

            return _updatedFiles.GetValueOrDefault(path);
        }
    }

    private async Task WriteAsync(UpdateNode node, UpdateResult result)
    {
        Console.Out.Write(result.Output);
        Console.Error.Write(result.Error);
        if (result.HasErrors)
        {
            Interlocked.Exchange(ref _hasErrors, 1);
        }

        if (result.Content is null)
        {
            if (!result.HasErrors)
            {
                Console.WriteLine(node.GetUpToDateMessage());
            }

            return;
        }

        try
        {
            var path = node.Root.GetWritablePath(node.ActualPath);
            if (check)
            {
                Console.Error.WriteLine(node.GetOutdatedMessage());
                Interlocked.Exchange(ref _hasOutdatedFiles, 1);
            }
            else
            {
                Console.WriteLine(node.GetUpdatingMessage());
                await File.WriteAllBytesAsync(path, result.Content, CancellationToken.None);
            }

            _updatedFiles[node.ActualPath] = new LocalFile(result.Content);
        }
        catch (Exception ex) when (ex is ReferenceException or IOException or UnauthorizedAccessException)
        {
            ReportError(node.GetErrorMessage(ex.Message));
        }
    }

    private void ReportError(string message)
    {
        Console.Error.WriteLine(message);
        Interlocked.Exchange(ref _hasErrors, 1);
    }
}
