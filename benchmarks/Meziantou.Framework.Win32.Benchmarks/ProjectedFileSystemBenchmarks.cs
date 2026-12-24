using System.Runtime.Versioning;
using BenchmarkDotNet.Attributes;
using Meziantou.Framework.Win32.ProjectedFileSystem;

namespace Meziantou.Framework.Win32.Benchmarks;

/// <summary>
/// Reads projected files for the first time, which is when Windows asks the provider for their content. It needs the optional
/// Windows feature "Projected File System".
/// </summary>
[MemoryDiagnoser]
[SupportedOSPlatform("windows10.0.17763")]
#pragma warning disable CA1001 // StopFileSystem disposes the file system
public class ProjectedFileSystemBenchmarks
#pragma warning restore CA1001
{
    private byte[] _content = null!;
    private string _rootPath = null!;
    private MemoryFileSystem _fileSystem = null!;

    /// <summary>The previous default value, and the current one.</summary>
    [Params(4096, 65536)]
    public int BufferSize { get; set; }

    [Params("1x64MB", "200x4KB")]
    public string Files { get; set; } = "";

    private int FileCount => Files is "1x64MB" ? 1 : 200;

    [GlobalSetup]
    public void Setup()
    {
        _content = new byte[Files is "1x64MB" ? 64 * 1024 * 1024 : 4096];
        _content.AsSpan().Fill(0x5A);
    }

    [IterationSetup]
    public void StartFileSystem()
    {
        _rootPath = Path.Combine(Path.GetTempPath(), "projFS", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_rootPath);
        _fileSystem = new MemoryFileSystem(_rootPath, FileCount, _content, BufferSize);
        _fileSystem.Start(options: null);
    }

    [IterationCleanup]
    public void StopFileSystem()
    {
        _fileSystem.Dispose();
        Directory.Delete(_rootPath, recursive: true);
    }

    [Benchmark]
    public long FirstRead()
    {
        var buffer = new byte[1024 * 1024];
        var total = 0L;
        for (var i = 0; i < FileCount; i++)
        {
            using var stream = new FileStream(Path.Combine(_rootPath, MemoryFileSystem.GetName(i)), FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 0);
            while (stream.Read(buffer) is var read and > 0)
            {
                total += read;
            }
        }

        return total;
    }

    private sealed class MemoryFileSystem : ProjectedFileSystemBase
    {
        private readonly ProjectedFileSystemEntry[] _entries;
        private readonly byte[] _content;

        public MemoryFileSystem(string rootFolder, int fileCount, byte[] content, int bufferSize)
            : base(rootFolder)
        {
            BufferSize = bufferSize;
            _content = content;
            _entries = [.. Enumerable.Range(0, fileCount).Select(i => ProjectedFileSystemEntry.File(GetName(i), content.Length))];
        }

        public static string GetName(int index) => string.Create(CultureInfo.InvariantCulture, $"file{index:D4}.bin");

        protected override ValueTask<IEnumerable<ProjectedFileSystemEntry>> GetEntriesAsync(string path)
            => ValueTask.FromResult<IEnumerable<ProjectedFileSystemEntry>>(string.IsNullOrEmpty(path) ? _entries : []);

        protected override ValueTask<Stream?> OpenReadAsync(string path)
            => ValueTask.FromResult<Stream?>(new MemoryStream(_content, writable: false));
    }
}
