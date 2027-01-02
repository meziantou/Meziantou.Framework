using System.Diagnostics.CodeAnalysis;
using System.Text;
using Meziantou.Framework.Compression.Internals.Zpaq;

namespace Meziantou.Framework.Compression.Tests;

public sealed class ZpaqArchiveWritingTests
{
    private static readonly DateTimeOffset Date = new(2024, 1, 2, 3, 4, 5, TimeSpan.Zero);

    public static TheoryData<int> Levels => [0, 1, 2, 3, 4, 5];

    private static CancellationToken XunitCancellationToken => TestContext.Current.CancellationToken;

    private static string GetPath(string name) => Path.Combine(AppContext.BaseDirectory, "TestData", "Zpaq", name);

    private static string CreateTemporaryDirectory() => Directory.CreateTempSubdirectory("mfc-zpaq-").FullName;

    private static ZpaqCompressionOptions CreateOptions(int level = 1, string? password = null) => new() { Level = level, Password = password, VersionDate = Date };

    private static byte[] ReadContent(ArchiveEntry entry)
    {
        using var stream = entry.Open();
        using var content = new MemoryStream();
        stream.CopyTo(content);
        return content.ToArray();
    }

    private static void WriteEntry(ZpaqArchive archive, string name, ReadOnlySpan<byte> content)
    {
        using var stream = archive.CreateEntry(name).Open();
        stream.Write(content);
    }

    private static MemoryStream CreateArchive(params (string Name, string Content)[] entries)
    {
        var result = new MemoryStream();
        Update(result, ZpaqArchiveMode.Create, entries);
        return result;
    }

    private static void Update(MemoryStream stream, ZpaqArchiveMode mode, params (string Name, string Content)[] entries)
    {
        stream.Position = 0;
        using var archive = new ZpaqArchive(stream, mode, leaveOpen: true, readerOptions: null, CreateOptions());
        foreach (var (name, content) in entries)
        {
            WriteEntry(archive, name, Encoding.UTF8.GetBytes(content));
        }
    }

    /// <summary>Gets the names and the contents of the entries.</summary>
    private static string Describe(byte[] archive, int? version = null, string? password = null)
    {
        using var reader = new ZpaqArchive(new MemoryStream(archive), new ArchiveReaderOptions { Password = password }, new ZpaqReaderOptions { Version = version });
        return string.Join('|', reader.Entries.OrderBy(entry => entry.FullName, StringComparer.Ordinal).Select(entry => entry.FullName + "=" + Encoding.UTF8.GetString(ReadContent(entry))));
    }

    /// <summary>Creates data that LZ77 compresses, from a fixed seed.</summary>
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "The data must be reproducible")]
    private static byte[] CreateData(int length, int seed = 1)
    {
        var random = new Random(seed);
        var result = new byte[length];
        random.NextBytes(result.AsSpan(0, Math.Min(length, 1000)));
        for (var i = 1000; i < length;)
        {
            var count = Math.Min(length - i, random.Next(1, 60));
            if (random.Next(4) is 0)
            {
                random.NextBytes(result.AsSpan(i, count));
            }
            else
            {
                var source = random.Next(Math.Max(0, i - 200_000), i - 60);
                result.AsSpan(source, count).CopyTo(result.AsSpan(i));
            }

            i += count;
        }

        return result;
    }

    [Fact]
    public void Create_Usage()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var archivePath = Path.Combine(directory, "backup.zpaq");

            #region ZpaqArchive_Update
            // The first version
            using (var archive = ZpaqFile.Open(archivePath, ZpaqArchiveMode.Create))
            {
                using var writer = new StreamWriter(archive.CreateEntry("notes.txt").Open());
                writer.Write("first");
            }

            // The second version: the first one stays readable
            using (var archive = ZpaqFile.Open(archivePath, ZpaqArchiveMode.Update))
            {
                using var writer = new StreamWriter(archive.CreateEntry("notes.txt").Open());
                writer.Write("second");
            }

            using (var archive = ZpaqFile.OpenRead(archivePath))
            {
                Assert.HasCount(2, archive.Versions);
                using var reader = new StreamReader(archive.GetEntry("notes.txt")!.Open());
                Assert.Equal("second", reader.ReadToEnd());
            }
            #endregion

            Assert.Equal("notes.txt=first", Describe(File.ReadAllBytes(archivePath), version: 1));
            Assert.Equal([archivePath], Directory.GetFileSystemEntries(directory));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [MemberData(nameof(Levels))]
    public async Task Create_Levels(int level)
    {
        var names = Directory.GetFiles(GetPath("Files")).Select(path => Path.GetFileName(path)).ToArray();
        foreach (var password in new[] { null, "secret" })
        {
            var stream = new MemoryStream();
            using (var archive = new ZpaqArchive(stream, ZpaqArchiveMode.Create, leaveOpen: true, readerOptions: null, CreateOptions(level, password)))
            {
                Assert.Equal(password is not null, archive.IsEncrypted);
                foreach (var name in names)
                {
                    archive.CreateEntryFromFile(GetPath("Files/" + name), name);
                }
            }

            var asyncStream = new MemoryStream();
            var asyncArchive = await ZpaqArchive.CreateAsync(asyncStream, ZpaqArchiveMode.Create, leaveOpen: true, readerOptions: null, CreateOptions(level, password), XunitCancellationToken);
            await using (asyncArchive)
            {
                foreach (var name in names)
                {
                    await asyncArchive.CreateEntryFromFileAsync(GetPath("Files/" + name), name, XunitCancellationToken);
                }
            }

            if (password is null)
            {
                Assert.Equal(stream.ToArray(), asyncStream.ToArray());
            }

            foreach (var bytes in new[] { stream.ToArray(), asyncStream.ToArray() })
            {
                using var archive = new ZpaqArchive(new MemoryStream(bytes), new ArchiveReaderOptions { Password = password });
                Assert.Equal(Date, Assert.Single(archive.Versions).Date);
                Assert.HasCount(names.Length, archive.Entries);
                foreach (var entry in archive.Entries)
                {
                    Assert.Equal(File.ReadAllBytes(GetPath("Files/" + entry.FullName)), ReadContent(entry));
                }
            }
        }
    }

    [Theory]
    [MemberData(nameof(Levels))]
    public async Task BlockEncoder_RoundTrip(int level)
    {
        var text = File.ReadAllBytes(GetPath("Files/text.txt"));
        byte[][] contents =
        [
            [], [0], [255, 255], "abc"u8.ToArray(), new byte[70_000], text, CreateData(70_001),
            [.. Enumerable.Range(0, 20_000).Select(i => (byte)(i % 37 is 0 ? 0xE8 : i % 5 is 0 ? 0 : i * 7))],
            [.. Enumerable.Repeat("abcdefg"u8.ToArray(), 3000).SelectMany(value => value)],
        ];
        foreach (var content in contents)
        {
            foreach (var redundancy in new[] { 0, 4, 9, 11, 18, 30, 60, 200, 255 })
            {
                foreach (var (isText, isX86) in new[] { (false, false), (true, true) })
                {
                    if (level is 5 && redundancy > 0)
                        continue;

                    // The blocks also end before the limit of zpaq
                    var block = ZpaqBlockEncoder.Encode("name", content.ToArray(), content.Length, level, new ZpaqContentKind(redundancy, isText, isX86), writeHash: true);
                    using var reader = new ZpaqBlockReader(new MemoryStream(block));
                    Assert.True(await reader.ReadBlockAsync(async: true, XunitCancellationToken));
                    var decoder = new ZpaqBlockDecoder(reader.Header, long.MaxValue, useKnownTransforms: redundancy is not 200);
                    Assert.NotNull(await reader.ReadSegmentHeaderAsync(async: true, XunitCancellationToken));
                    decoder.StartSegment();
                    var output = new byte[content.Length + 1];
                    var length = 0;
                    int read;
                    while ((read = await reader.ReadSegmentAsync(decoder, output.AsMemory(length), async: true, XunitCancellationToken)) > 0)
                    {
                        length += read;
                    }

                    Assert.Equal(content, output[..length]);
                    var hash = new byte[ZpaqHash.Length];
                    ZpaqHash.Compute(content, hash);
                    Assert.Equal(hash, await reader.ReadSegmentEndAsync(async: true, XunitCancellationToken));
                    Assert.Null(await reader.ReadSegmentHeaderAsync(async: true, XunitCancellationToken));
                    Assert.Equal(block.Length, reader.Position);
                }
            }
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Create_SeveralBlocks_DoesNotDependOnTheThreads(int level)
    {
        // A block has 16 MiB
        var data = CreateData(36 * 1024 * 1024);
        var archives = new List<byte[]>();
        foreach (var maxDegreeOfParallelism in new[] { 1, 3, -1 })
        {
            var stream = new MemoryStream();
            var options = CreateOptions(level);
            options.MaxDegreeOfParallelism = maxDegreeOfParallelism;
            using (var archive = new ZpaqArchive(stream, ZpaqArchiveMode.Create, leaveOpen: true, readerOptions: null, options))
            {
                WriteEntry(archive, "data.bin", data);
                WriteEntry(archive, "small.txt", "small"u8);
            }

            archives.Add(stream.ToArray());
        }

        Assert.True(archives[0].AsSpan().SequenceEqual(archives[1]));
        Assert.True(archives[0].AsSpan().SequenceEqual(archives[2]));
        using var reader = new ZpaqArchive(new MemoryStream(archives[0]));
        Assert.True(ReadContent(reader.GetEntry("data.bin")!).AsSpan().SequenceEqual(data));
        Assert.Equal("small"u8.ToArray(), ReadContent(reader.GetEntry("small.txt")!));
    }

    [Fact]
    public void Create_Deduplicates()
    {
        var data = CreateData(1_000_000);
        var stream = new MemoryStream();
        using (var archive = new ZpaqArchive(stream, ZpaqArchiveMode.Create, leaveOpen: true, readerOptions: null, CreateOptions(level: 0)))
        {
            WriteEntry(archive, "a.bin", data);
            WriteEntry(archive, "b.bin", data);
        }

        Assert.InRange(stream.Length, data.Length, data.Length + 10_000);

        // The limits of the fragments depend on the content: most fragments are found after an insertion
        stream.Position = 0;
        using (var archive = new ZpaqArchive(stream, ZpaqArchiveMode.Update, leaveOpen: true, readerOptions: null, CreateOptions(level: 0)))
        {
            WriteEntry(archive, "c.bin", [1, 2, 3, .. data]);
        }

        Assert.InRange(stream.Length, data.Length, data.Length + (data.Length / 2));
        using var reader = new ZpaqArchive(new MemoryStream(stream.ToArray()));
        Assert.Equal([1, 2, 3, .. data], ReadContent(reader.GetEntry("c.bin")!));
    }

    [Fact]
    public void Create_EntriesAndMetadata()
    {
        var stream = new MemoryStream();
        using (var archive = new ZpaqArchive(stream, ZpaqArchiveMode.Create, leaveOpen: true, readerOptions: null, CreateOptions()))
        {
            Assert.Equal(ZpaqArchiveMode.Create, archive.Mode);
            var directory = archive.CreateEntry("directory/");
            Assert.True(directory.IsDirectory);
            Assert.Throws<InvalidOperationException>(() => directory.Open());
            directory.SetUnixFileMode(UnixFileMode.UserRead | UnixFileMode.UserExecute);
            var file = archive.CreateEntry("é.txt");
            file.SetLastWriteTime(new DateTimeOffset(2001, 2, 3, 4, 5, 6, 789, TimeSpan.FromHours(1)));
            file.SetAttributes(FileAttributes.ReadOnly | FileAttributes.Archive);
            archive.CreateEntry("empty.txt");
            Assert.Throws<ArgumentException>(() => archive.CreateEntry("a\0b"));
            Assert.Throws<ArgumentException>(() => archive.CreateEntry(""));
            Assert.Throws<ArgumentException>(() => archive.CreateEntryFromFile(GetPath("Files/text.txt"), "text/"));
            Assert.Throws<FileNotFoundException>(() => archive.CreateEntryFromFile(GetPath("missing"), "missing"));
            Assert.HasCount(3, archive.Entries);
            Assert.Throws<InvalidOperationException>(() => archive.ExtractToDirectory("directory"));
        }

        using var reader = new ZpaqArchive(new MemoryStream(stream.ToArray()));
        Assert.HasCount(3, reader.Entries);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserExecute, reader.GetEntry("directory/")!.UnixFileMode);
        var entry = reader.GetEntry("é.txt")!;
        Assert.Equal(new DateTimeOffset(2001, 2, 3, 3, 5, 6, TimeSpan.Zero), entry.LastWriteTime);
        Assert.Equal(FileAttributes.ReadOnly | FileAttributes.Archive, entry.Attributes);
        Assert.Null(entry.UnixFileMode);
        Assert.Equal(0, entry.Length);
        Assert.Equal(Date, reader.GetEntry("empty.txt")!.LastWriteTime);
        Assert.Empty(ReadContent(reader.GetEntry("empty.txt")!));
        Assert.Throws<NotSupportedException>(() => reader.CreateEntry("a"));
        Assert.Throws<NotSupportedException>(() => reader.Abort());
        Assert.Throws<NotSupportedException>(() => entry.Delete());
        Assert.Throws<NotSupportedException>(() => entry.SetAttributes(null));
    }

    [Fact]
    public void Create_OneEntryIsWrittenAtATime()
    {
        var stream = new MemoryStream();
        using (var archive = new ZpaqArchive(stream, ZpaqArchiveMode.Create, leaveOpen: true, readerOptions: null, CreateOptions()))
        {
            var entry = archive.CreateEntry("a");
            var content = entry.Open();
            Assert.Throws<InvalidOperationException>(() => archive.CreateEntry("b").Open());
            Assert.Throws<InvalidOperationException>(() => archive.CreateEntry("a"));
            content.Write("first"u8);
            content.Dispose();
            Assert.Throws<IOException>(() => entry.Open());
            Assert.Throws<ObjectDisposedException>(() => content.WriteByte(1));
            WriteEntry(archive, "a", "second"u8);

            // The archive completes the last entry
            archive.CreateEntry("c").Open().Write("third"u8);
        }

        Assert.Equal("a=second|b=|c=third", Describe(stream.ToArray()));
    }

    [Theory]
    [InlineData(ZpaqArchiveMode.Create)]
    [InlineData(ZpaqArchiveMode.Update)]
    public void Create_EmptyArchive(ZpaqArchiveMode mode)
    {
        var stream = new MemoryStream();
        new ZpaqArchive(stream, mode, leaveOpen: true).Dispose();
        using var archive = new ZpaqArchive(new MemoryStream(stream.ToArray()));
        Assert.Empty(archive.Entries);
        Assert.Single(archive.Versions);
    }

    [Fact]
    public void Create_InStreamWithOtherData()
    {
        var stream = new MemoryStream();
        stream.Write(new byte[5000]);
        stream.Position = 100;
        using (var archive = new ZpaqArchive(stream, ZpaqArchiveMode.Create, leaveOpen: true, readerOptions: null, CreateOptions()))
        {
            WriteEntry(archive, "a", "1"u8);
        }

        Assert.Equal(stream.Length, stream.Position);
        stream.Position = 100;
        using (var archive = new ZpaqArchive(stream, ZpaqArchiveMode.Update, leaveOpen: true, readerOptions: null, CreateOptions()))
        {
            WriteEntry(archive, "b", "2"u8);
        }

        Assert.Equal("a=1|b=2", Describe(stream.ToArray()[100..]));
    }

    [Fact]
    public void Update_EntriesOfEachVersion()
    {
        var stream = CreateArchive(("a", "1"), ("b", "2"), ("c", "3"));
        stream.Position = 0;
        using (var archive = new ZpaqArchive(stream, ZpaqArchiveMode.Update, leaveOpen: true, readerOptions: null, CreateOptions()))
        {
            archive.GetEntry("a")!.Delete();
            Assert.Null(archive.GetEntry("a"));
            WriteEntry(archive, "b", "changed"u8);

            // The previous version can be read while the new one is written
            Assert.Equal("3"u8.ToArray(), ReadContent(archive.GetEntry("c")!));
            archive.GetEntry("c")!.SetLastWriteTime(Date.AddDays(1));
            WriteEntry(archive, "d", "4"u8);
            var temporary = archive.CreateEntry("e");
            temporary.Delete();
            Assert.Throws<InvalidOperationException>(() => temporary.Open());
        }

        var bytes = stream.ToArray();
        Assert.Equal("a=1|b=2|c=3", Describe(bytes, version: 1));
        Assert.Equal("b=changed|c=3|d=4", Describe(bytes, version: 2));

        // The date of a version is after the one of the previous version
        using var reader = new ZpaqArchive(new MemoryStream(bytes));
        Assert.Equal([Date, Date.AddSeconds(1)], reader.Versions.Select(version => version.Date));
        Assert.Equal(Date.AddDays(1), reader.GetEntry("c")!.LastWriteTime);
        Assert.Equal(bytes.Length, reader.Versions.Sum(version => version.CompressedSize));
    }

    [Fact]
    public void Update_WithoutChanges()
    {
        var stream = CreateArchive(("a", "1"));
        var bytes = stream.ToArray();
        Update(stream, ZpaqArchiveMode.Update);
        Assert.Equal(bytes, stream.ToArray());
    }

    [Theory]
    [InlineData("level1", null)]
    [InlineData("level5", null)]
    [InlineData("versions", null)]
    [InlineData("encrypted", "password")]
    public void Update_ArchiveOfZpaq(string name, string? password)
    {
        var stream = new MemoryStream();
        stream.Write(File.ReadAllBytes(GetPath(name + ".zpaq")));
        var previous = Describe(stream.ToArray(), password: password);
        var previousLength = stream.Length;
        stream.Position = 0;
        int versionCount;
        using (var archive = new ZpaqArchive(stream, ZpaqArchiveMode.Update, leaveOpen: true, new ArchiveReaderOptions { Password = password }, new ZpaqCompressionOptions()))
        {
            versionCount = archive.Versions.Count;
            WriteEntry(archive, "new.txt", "new"u8);

            // The fragments are the ones of zpaq
            archive.CreateEntryFromFile(GetPath("Files/text.txt"), "copy.txt");
        }

        var bytes = stream.ToArray();
        Assert.Equal(previous, Describe(bytes, versionCount, password));
        Assert.Contains("new.txt=new", Describe(bytes, password: password));
        if (name is not "versions")
        {
            Assert.InRange(bytes.Length, previousLength, previousLength + 1500);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("secret")]
    public void Update_InterruptedVersionIsReplaced(string? password)
    {
        var stream = new MemoryStream();
        using (var archive = new ZpaqArchive(stream, ZpaqArchiveMode.Create, leaveOpen: true, readerOptions: null, CreateOptions(1, password)))
        {
            WriteEntry(archive, "a", "1"u8);
        }

        var first = stream.ToArray();
        var recorder = new RecordingStream();
        recorder.Write(first);
        recorder.Writes.Clear();
        recorder.Position = 0;
        using (var archive = new ZpaqArchive(recorder, ZpaqArchiveMode.Update, leaveOpen: true, readerOptions: null, CreateOptions(1, password)))
        {
            WriteEntry(archive, "a", "changed"u8);
            WriteEntry(archive, "b", CreateData(100_000));
        }

        // Only the last write completes the version
        var current = new MemoryStream();
        current.Write(first);
        for (var i = 0; i < recorder.Writes.Count; i++)
        {
            var (position, data) = recorder.Writes[i];
            foreach (var length in new[] { 0, 1, data.Length / 2, data.Length - 1 })
            {
                // An interrupted rewrite of the start of the version changes a part of it
                var interrupted = new MemoryStream();
                interrupted.Write(current.ToArray());
                interrupted.Position = position;
                interrupted.Write(data, 0, length);
                if (i < recorder.Writes.Count - 1)
                {
                    Assert.Equal("a=1", Describe(interrupted.ToArray(), password: password));
                }

                if (i is 1 or 2 && length > 1)
                {
                    interrupted.Position = 0;
                    using (var archive = new ZpaqArchive(interrupted, ZpaqArchiveMode.Update, leaveOpen: true, readerOptions: null, CreateOptions(1, password)))
                    {
                        WriteEntry(archive, "c", "3"u8);
                    }

                    Assert.Equal("a=1|c=3", Describe(interrupted.ToArray(), password: password));
                }
            }

            current.Position = position;
            current.Write(data);
        }

        Assert.Equal(recorder.ToArray(), current.ToArray());
        Assert.StartsWith("a=changed|b=", Describe(current.ToArray(), password: password));
    }

    [Fact]
    public void Update_Abort()
    {
        var stream = CreateArchive(("a", "1"));
        var bytes = stream.ToArray();
        stream.Position = 0;
        using (var archive = new ZpaqArchive(stream, ZpaqArchiveMode.Update, leaveOpen: true, readerOptions: null, CreateOptions(level: 0)))
        {
            WriteEntry(archive, "b", CreateData(20_000_000));
            Assert.NotEqual(bytes.Length, stream.Length);
            archive.Abort();
            Assert.Throws<InvalidOperationException>(() => archive.CreateEntry("c"));
        }

        Assert.Equal(bytes, stream.ToArray());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void Update_FailedWrite(int maxDegreeOfParallelism)
    {
        var bytes = CreateArchive(("a", "1")).ToArray();
        using var stream = new RecordingStream();
        stream.Write(bytes);
        stream.Position = 0;
        stream.MaxLength = 1_000_000;
        var options = CreateOptions(level: 0);
        options.MaxDegreeOfParallelism = maxDegreeOfParallelism;
        Assert.Throws<IOException>(() =>
        {
            // The blocks are written by the entry, or when the archive is disposed
            using var archive = new ZpaqArchive(stream, ZpaqArchiveMode.Update, leaveOpen: true, readerOptions: null, options);
            WriteEntry(archive, "b", CreateData(40_000_000));
        });
        Assert.Equal(bytes, stream.ToArray());
    }

    [Fact]
    public void Update_NotSupported()
    {
        AssertNotSupported(File.ReadAllBytes(GetPath("streaming.zpaq")), readerOptions: null, options: null);
        AssertNotSupported(File.ReadAllBytes(GetPath("index.zpaq")), readerOptions: null, options: null);
        AssertNotSupported(CreateArchive(("a", "1")).ToArray(), readerOptions: null, CreateOptions(1, "password"));
        AssertNotSupported(CreateArchive(("a", "1")).ToArray(), new ArchiveReaderOptions { VolumeResolver = _ => null }, options: null);
        AssertNotSupported(File.ReadAllBytes(GetPath("encrypted.zpaq")), new ArchiveReaderOptions { Password = "password" }, CreateOptions(1, "other"));
        Assert.Throws<NotSupportedException>(() => ZpaqFile.Open("backup???.zpaq", ZpaqArchiveMode.Update));
        Assert.Throws<ArgumentException>(() => new ZpaqArchive(new MemoryStream([], writable: false), ZpaqArchiveMode.Create));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ZpaqArchive(new MemoryStream(), (ZpaqArchiveMode)42));

        static void AssertNotSupported(byte[] archive, ArchiveReaderOptions? readerOptions, ZpaqCompressionOptions? options)
        {
            var stream = new MemoryStream();
            stream.Write(archive);
            stream.Position = 0;
            Assert.Throws<NotSupportedException>(() => new ZpaqArchive(stream, ZpaqArchiveMode.Update, leaveOpen: true, readerOptions, options));
            Assert.Equal(archive, stream.ToArray());
        }
    }

    [Fact]
    public void Options_Validation()
    {
        var options = new ZpaqCompressionOptions();
        Assert.Equal(1, options.Level);
        Assert.Throws<ArgumentOutOfRangeException>(() => options.Level = 6);
        Assert.Throws<ArgumentOutOfRangeException>(() => options.Level = -1);
        Assert.Throws<ArgumentOutOfRangeException>(() => options.MaxDegreeOfParallelism = 0);
        options.MaxDegreeOfParallelism = -1;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Directory_CreateAndUpdate(bool async)
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            // The archive is in the directory: it is not added to itself
            var source = Path.Combine(directory, "source");
            var archivePath = Path.Combine(source, "backup.zpaq");
            var subdirectory = Directory.CreateDirectory(Path.Combine(source, "sub", "empty")).Parent!.FullName;
            File.WriteAllText(Path.Combine(source, "a.txt"), "a");
            File.WriteAllText(Path.Combine(subdirectory, "b.txt"), "b");
            if (async)
            {
                await ZpaqFile.CreateFromDirectoryAsync(source, archivePath, cancellationToken: XunitCancellationToken);
            }
            else
            {
                ZpaqFile.CreateFromDirectory(source, archivePath);
            }

            Assert.Equal("a.txt=a|sub/=|sub/b.txt=b|sub/empty/=", Describe(File.ReadAllBytes(archivePath)));

            // The date of the directory changed, as the archive was created in it
            File.Delete(Path.Combine(subdirectory, "b.txt"));
            File.WriteAllText(Path.Combine(source, "a.txt"), "changed");
            if (async)
            {
                await ZpaqFile.UpdateFromDirectoryAsync(source, archivePath, cancellationToken: XunitCancellationToken);
            }
            else
            {
                ZpaqFile.UpdateFromDirectory(source, archivePath);
            }

            var bytes = File.ReadAllBytes(archivePath);
            Assert.Equal("a.txt=changed|sub/=|sub/empty/=", Describe(bytes));
            Assert.Equal("a.txt=a|sub/=|sub/b.txt=b|sub/empty/=", Describe(bytes, version: 1));

            ZpaqFile.UpdateFromDirectory(source, archivePath);
            Assert.Equal(bytes, File.ReadAllBytes(archivePath));

            var destination = Path.Combine(directory, "destination");
            ZpaqFile.ExtractToDirectory(archivePath, destination);
            Assert.Equal("changed", File.ReadAllText(Path.Combine(destination, "a.txt")));
            Assert.Equal(File.GetLastWriteTimeUtc(Path.Combine(source, "a.txt")), File.GetLastWriteTimeUtc(Path.Combine(destination, "a.txt")), TimeSpan.FromSeconds(1));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Directory_IncludeBaseDirectory_KeepsTheOtherEntries()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var archivePath = Path.Combine(directory, "backup.zpaq");
            foreach (var name in new[] { "one", "two" })
            {
                Directory.CreateDirectory(Path.Combine(directory, name));
                File.WriteAllText(Path.Combine(directory, name, "file.txt"), name);
                ZpaqFile.UpdateFromDirectory(Path.Combine(directory, name), archivePath, CreateOptions(), includeBaseDirectory: true);
            }

            Assert.Equal("one/=|one/file.txt=one|two/=|two/file.txt=two", Describe(File.ReadAllBytes(archivePath)));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Directory_Links()
    {
        // Creating a symbolic link needs a privilege on Windows
        if (OperatingSystem.IsWindows())
            return;

        var directory = CreateTemporaryDirectory();
        try
        {
            var source = Directory.CreateDirectory(Path.Combine(directory, "source")).FullName;
            File.WriteAllText(Path.Combine(directory, "target.txt"), "target");
            Directory.CreateDirectory(Path.Combine(directory, "targetDirectory"));
            File.CreateSymbolicLink(Path.Combine(source, "link.txt"), Path.Combine(directory, "target.txt"));
            Directory.CreateSymbolicLink(Path.Combine(source, "linkDirectory"), Path.Combine(directory, "targetDirectory"));
            var archivePath = Path.Combine(directory, "backup.zpaq");
            ZpaqFile.CreateFromDirectory(source, archivePath);
            var bytes = File.ReadAllBytes(archivePath);
            Assert.Equal("link.txt=target", Describe(bytes));
            ZpaqFile.UpdateFromDirectory(source, archivePath);
            Assert.Equal(bytes, File.ReadAllBytes(archivePath));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void File_AbortedArchiveIsDeleted()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            foreach (var mode in new[] { ZpaqArchiveMode.Create, ZpaqArchiveMode.Update })
            {
                using var archive = ZpaqFile.Open(Path.Combine(directory, "backup.zpaq"), mode);
                WriteEntry(archive, "a", "1"u8);
                archive.Abort();
            }

            Assert.Empty(Directory.GetFileSystemEntries(directory));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void CreateEntryFromFile_Failure_KeepsTheReplacedEntry()
    {
        var stream = CreateArchive(("a", "1"));
        stream.Position = 0;
        using (var archive = new ZpaqArchive(stream, ZpaqArchiveMode.Update, leaveOpen: true, readerOptions: null, CreateOptions()))
        {
            using var source = new CancellationTokenSource();
            source.Cancel();
            Assert.Throws<OperationCanceledException>(() => archive.CreateEntryFromFileAsync(GetPath("Files/text.txt"), "a", source.Token).GetAwaiter().GetResult());
            Assert.Throws<FileNotFoundException>(() => archive.CreateEntryFromFile(GetPath("missing"), "a"));
            Assert.Equal("1"u8.ToArray(), ReadContent(archive.GetEntry("a")!));
            WriteEntry(archive, "b", "2"u8);
        }

        Assert.Equal("a=1|b=2", Describe(stream.ToArray()));
    }

    private sealed class RecordingStream : MemoryStream
    {
        public List<(long Position, byte[] Data)> Writes { get; } = [];

        public long MaxLength { get; set; } = long.MaxValue;

        public override void Write(ReadOnlySpan<byte> buffer) => Write(buffer.ToArray(), 0, buffer.Length);

        public override void Write(byte[] buffer, int offset, int count)
        {
            if (Position + count > MaxLength)
                throw new IOException("The disk is full.");

            Writes.Add((Position, buffer.AsSpan(offset, count).ToArray()));
            base.Write(buffer, offset, count);
        }
    }
}
