using System.Text;

namespace Meziantou.Framework.Compression.Tests;

public sealed class SevenZipFileTests
{
    private static string CreateTemporaryDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "mfc-7z-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void DeleteDirectory(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }

    private static string CreateSourceDirectory()
    {
        var source = CreateTemporaryDirectory();
        File.WriteAllBytes(Path.Combine(source, "hello.txt"), SevenZipArchiveTests.HelloContent);
        Directory.CreateDirectory(Path.Combine(source, "sub", "nested"));
        File.WriteAllBytes(Path.Combine(source, "sub", "data.txt"), SevenZipArchiveTests.DataContent);
        File.WriteAllBytes(Path.Combine(source, "sub", "app.exe"), SevenZipArchiveTests.ExecutableContent);
        File.WriteAllBytes(Path.Combine(source, SevenZipArchiveTests.UnicodeName), SevenZipArchiveTests.UnicodeContent);
        File.WriteAllBytes(Path.Combine(source, "empty.txt"), []);
        Directory.CreateDirectory(Path.Combine(source, "emptydir"));
        File.SetLastWriteTimeUtc(Path.Combine(source, "hello.txt"), new DateTime(2021, 5, 6, 7, 8, 9, DateTimeKind.Utc));
        if (!OperatingSystem.IsWindows())
        {
            File.CreateSymbolicLink(Path.Combine(source, "link"), "hello.txt");
            File.SetUnixFileMode(Path.Combine(source, "sub", "app.exe"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return source;
    }

    private static void AssertExtracted(string directory)
    {
        Assert.Equal(SevenZipArchiveTests.HelloContent, File.ReadAllBytes(Path.Combine(directory, "hello.txt")));
        Assert.Equal(SevenZipArchiveTests.DataContent, File.ReadAllBytes(Path.Combine(directory, "sub", "data.txt")));
        Assert.Equal(SevenZipArchiveTests.ExecutableContent, File.ReadAllBytes(Path.Combine(directory, "sub", "app.exe")));
        Assert.Equal(SevenZipArchiveTests.UnicodeContent, File.ReadAllBytes(Path.Combine(directory, SevenZipArchiveTests.UnicodeName)));
        Assert.Empty(File.ReadAllBytes(Path.Combine(directory, "empty.txt")));
        Assert.True(Directory.Exists(Path.Combine(directory, "emptydir")));
        Assert.True(Directory.Exists(Path.Combine(directory, "sub", "nested")));
        Assert.Equal(new DateTime(2021, 5, 6, 7, 8, 9, DateTimeKind.Utc), File.GetLastWriteTimeUtc(Path.Combine(directory, "hello.txt")));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal("hello.txt", new FileInfo(Path.Combine(directory, "link")).LinkTarget);
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(Path.Combine(directory, "sub", "app.exe")));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CreateFromDirectory_ExtractToDirectory(bool includeBaseDirectory)
    {
        var source = CreateSourceDirectory();
        var destination = CreateTemporaryDirectory();
        var archivePath = Path.Combine(destination, "archive.7z");
        try
        {
            SevenZipFile.CreateFromDirectory(source, archivePath, new SevenZipCompressionOptions { Method = SevenZipCompressionMethod.Deflate }, includeBaseDirectory);
            var output = Path.Combine(destination, "output");
            SevenZipFile.ExtractToDirectory(archivePath, output);
            AssertExtracted(includeBaseDirectory ? Path.Combine(output, Path.GetFileName(source)) : output);

            Assert.Throws<IOException>(() => SevenZipFile.ExtractToDirectory(archivePath, output));
            SevenZipFile.ExtractToDirectory(archivePath, output, overwriteFiles: true);
        }
        finally
        {
            DeleteDirectory(source);
            DeleteDirectory(destination);
        }
    }

    [Fact]
    public async Task CreateFromDirectoryAsync_ExtractToDirectoryAsync()
    {
        var source = CreateSourceDirectory();
        var destination = CreateTemporaryDirectory();
        var archivePath = Path.Combine(destination, "archive.7z");
        try
        {
            await SevenZipFile.CreateFromDirectoryAsync(source, archivePath, new SevenZipCompressionOptions { Method = SevenZipCompressionMethod.Copy, Password = "pass" }, cancellationToken: TestContext.Current.CancellationToken);
            var output = Path.Combine(destination, "output");
            await SevenZipFile.ExtractToDirectoryAsync(archivePath, output, options: new ArchiveReaderOptions { Password = "pass" }, cancellationToken: TestContext.Current.CancellationToken);
            AssertExtracted(output);
        }
        finally
        {
            DeleteDirectory(source);
            DeleteDirectory(destination);
        }
    }

    [Fact]
    public async Task OpenAsync_AllModes()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var destination = CreateTemporaryDirectory();
        var archivePath = Path.Combine(destination, "archive.7z");
        try
        {
            // Update creates the archive, then appends to it, and Create replaces it
            foreach (var (mode, name, expected) in new (SevenZipArchiveMode, string, string[])[]
            {
                (SevenZipArchiveMode.Update, "a.txt", ["a.txt"]),
                (SevenZipArchiveMode.Update, "b.txt", ["a.txt", "b.txt"]),
                (SevenZipArchiveMode.Create, "c.txt", ["c.txt"]),
            })
            {
                await using (var archive = await SevenZipFile.OpenAsync(archivePath, mode, cancellationToken: cancellationToken))
                {
                    await using var stream = archive.CreateEntry(name).Open();
                    await stream.WriteAsync(SevenZipArchiveTests.HelloContent, cancellationToken);
                }

                Assert.Equal([archivePath], Directory.GetFiles(destination));
                await using var result = await SevenZipFile.OpenReadAsync(archivePath, cancellationToken: cancellationToken);
                Assert.Equal(expected, result.Entries.Select(entry => entry.FullName).ToArray());
            }

            // Invalid options leave the file unchanged
            var data = await File.ReadAllBytesAsync(archivePath, cancellationToken);
            await Assert.ThrowsAnyAsync<ArgumentException>(() => SevenZipFile.OpenAsync(archivePath, SevenZipArchiveMode.Create, compressionOptions: new SevenZipCompressionOptions { Filters = [SevenZipFilter.Auto, SevenZipFilter.X86] }, cancellationToken: cancellationToken));
            Assert.Equal(data, await File.ReadAllBytesAsync(archivePath, cancellationToken));
            Assert.Equal([archivePath], Directory.GetFiles(destination));
        }
        finally
        {
            DeleteDirectory(destination);
        }
    }

    [Fact]
    public void Open_Update_CreatesTheArchive()
    {
        var destination = CreateTemporaryDirectory();
        var archivePath = Path.Combine(destination, "archive.7z");
        try
        {
            var options = new SevenZipCompressionOptions { Method = SevenZipCompressionMethod.Deflate };
            using (var archive = SevenZipFile.Open(archivePath, SevenZipArchiveMode.Update, compressionOptions: options))
            {
                Assert.Empty(archive.Entries);
                using var stream = archive.CreateEntry("a.txt").Open();
                stream.Write(SevenZipArchiveTests.HelloContent);
            }

            using (var archive = SevenZipFile.Open(archivePath, SevenZipArchiveMode.Update, compressionOptions: options))
            {
                using var stream = archive.CreateEntry("b.txt").Open();
                stream.Write(SevenZipArchiveTests.DataContent);
            }

            using (var archive = SevenZipFile.OpenRead(archivePath))
            {
                Assert.Equal(["a.txt", "b.txt"], archive.Entries.Select(entry => entry.FullName).ToArray());
            }
        }
        finally
        {
            DeleteDirectory(destination);
        }
    }

    [Fact]
    public void Open_InvalidOptions_KeepsTheFile()
    {
        var directory = CreateTemporaryDirectory();
        var archivePath = Path.Combine(directory, "archive.7z");
        byte[] content = [1, 2, 3];
        try
        {
            File.WriteAllBytes(archivePath, content);
            foreach (var options in new[]
            {
                new SevenZipCompressionOptions { EncryptHeaders = true },
                new SevenZipCompressionOptions { Method = SevenZipCompressionMethod.Ppmd, DictionarySize = int.MaxValue },
            })
            {
                Assert.Throws<ArgumentException>(() => SevenZipFile.Open(archivePath, SevenZipArchiveMode.Create, compressionOptions: options));
                Assert.Throws<ArgumentException>(() => SevenZipFile.Open(archivePath, SevenZipArchiveMode.Update, compressionOptions: options));
                Assert.Throws<ArgumentException>(() => SevenZipFile.CreateFromDirectory(directory, archivePath, options));
                Assert.Throws<ArgumentException>(() => SevenZipFile.Open(Path.Combine(directory, "missing.7z"), SevenZipArchiveMode.Update, compressionOptions: options));
            }

            Assert.Equal(content, File.ReadAllBytes(archivePath));
            Assert.Equal([archivePath], Directory.GetFiles(directory));
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    private static void WriteEntry(SevenZipArchive archive, string name, byte[] content)
    {
        using var stream = archive.CreateEntry(name).Open();
        stream.Write(content);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Open_ReplacesTheFileOnceItIsComplete(bool async)
    {
        var directory = CreateTemporaryDirectory();
        var archivePath = Path.Combine(directory, "archive.7z");
        try
        {
            foreach (var mode in new[] { SevenZipArchiveMode.Create, SevenZipArchiveMode.Update, SevenZipArchiveMode.Update })
            {
                var previous = File.Exists(archivePath) ? File.ReadAllBytes(archivePath) : null;
                if (previous is not null && !OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(archivePath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupWrite);
                }

                // An aborted archive leaves the previous file, and no other file
                using (var archive = SevenZipFile.Open(archivePath, mode))
                {
                    WriteEntry(archive, "aborted.txt", SevenZipArchiveTests.DataContent);
                    archive.Abort();
                }

                Assert.Equal(previous is null ? [] : [archivePath], Directory.GetFiles(directory));
                if (previous is not null)
                {
                    Assert.Equal(previous, File.ReadAllBytes(archivePath));
                }

                using (var archive = SevenZipFile.Open(archivePath, mode))
                {
                    WriteEntry(archive, "a.txt", SevenZipArchiveTests.HelloContent);
                    if (mode is SevenZipArchiveMode.Update && archive.Entries.Count > 1)
                    {
                        archive.Entries[0].Delete();
                    }

                    if (async)
                    {
                        await archive.DisposeAsync();
                    }
                }

                Assert.Equal([archivePath], Directory.GetFiles(directory));
                using (var archive = SevenZipFile.OpenRead(archivePath))
                {
                    Assert.Equal("a.txt", Assert.Single(archive.Entries).FullName);
                }

                if (previous is not null && !OperatingSystem.IsWindows())
                {
                    Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupWrite, File.GetUnixFileMode(archivePath));
                }
            }
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    [Theory]
    [InlineData(SevenZipArchiveMode.Create)]
    [InlineData(SevenZipArchiveMode.Update)]
    public void Open_SymbolicLinkAndReadOnlyDirectory(SevenZipArchiveMode mode)
    {
        // The permissions and the links need Unix
        if (OperatingSystem.IsWindows())
            return;

        var directory = CreateTemporaryDirectory();
        var target = Path.Combine(directory, "target");
        var archivePath = Path.Combine(target, "archive.7z");
        var link = Path.Combine(directory, "link.7z");
        try
        {
            Directory.CreateDirectory(target);
            File.WriteAllBytes(archivePath, []);
            File.CreateSymbolicLink(link, "target/archive.7z");
            using (var archive = SevenZipFile.Open(link, mode))
            {
                WriteEntry(archive, "a.txt", SevenZipArchiveTests.HelloContent);
            }

            Assert.NotNull(new FileInfo(link).LinkTarget);
            using (var archive = SevenZipFile.OpenRead(archivePath))
            {
                Assert.Equal("a.txt", Assert.Single(archive.Entries).FullName);
            }

            // The file can be written, but not replaced (the permissions do not apply to root)
            File.SetUnixFileMode(target, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            using (var archive = SevenZipFile.Open(archivePath, mode))
            {
                WriteEntry(archive, "b.txt", SevenZipArchiveTests.DataContent);
            }

            using (var archive = SevenZipFile.OpenRead(archivePath))
            {
                Assert.Equal("b.txt", archive.Entries[^1].FullName);
            }
        }
        finally
        {
            File.SetUnixFileMode(target, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            DeleteDirectory(directory);
        }
    }

    [Fact]
    public void Open_Device()
    {
        if (OperatingSystem.IsWindows())
            return;

        using (var archive = SevenZipFile.Open("/dev/null", SevenZipArchiveMode.Create))
        {
            WriteEntry(archive, "a.txt", SevenZipArchiveTests.HelloContent);
            archive.Abort();
        }

        Assert.Empty(File.ReadAllBytes("/dev/null"));
        Assert.Empty(Directory.GetFiles("/dev", ".mfc-*"));
    }

    [Fact]
    public void Update_LargeArchive_AppendsToTheFile()
    {
        var directory = CreateTemporaryDirectory();
        var archivePath = Path.Combine(directory, "archive.7z");
        try
        {
            var options = new SevenZipCompressionOptions { Method = SevenZipCompressionMethod.Copy };
            using (var archive = SevenZipFile.Open(archivePath, SevenZipArchiveMode.Create, compressionOptions: options))
            {
                WriteEntry(archive, "large.bin", new byte[2_000_000]);
            }

            var original = File.ReadAllBytes(archivePath);
            var creationTime = File.GetCreationTimeUtc(archivePath);
            using (var archive = SevenZipFile.Open(archivePath, SevenZipArchiveMode.Update, compressionOptions: options))
            {
                WriteEntry(archive, "a.txt", SevenZipArchiveTests.HelloContent);
            }

            // The previous headers are still in the file, which is not replaced
            Assert.Equal(original[32..2_000_000], File.ReadAllBytes(archivePath)[32..2_000_000]);
            if (!OperatingSystem.IsLinux())
            {
                // On Linux, .NET returns the time of the last change
                Assert.Equal(creationTime, File.GetCreationTimeUtc(archivePath));
            }

            Assert.True(new FileInfo(archivePath).Length > original.Length + SevenZipArchiveTests.HelloContent.Length + 100);
            using (var archive = SevenZipFile.OpenRead(archivePath))
            {
                Assert.Equal(["large.bin", "a.txt"], archive.Entries.Select(entry => entry.FullName).ToArray());
            }
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CreateFromDirectory_DestinationInTheSource(bool async)
    {
        var source = CreateSourceDirectory();
        var archivePath = Path.Combine(source, "sub", "archive.7z");
        try
        {
            for (var i = 0; i < 2; i++)
            {
                if (async)
                {
                    await SevenZipFile.CreateFromDirectoryAsync(source, archivePath, cancellationToken: TestContext.Current.CancellationToken);
                }
                else
                {
                    SevenZipFile.CreateFromDirectory(source, archivePath);
                }

                using var archive = SevenZipFile.OpenRead(archivePath);
                Assert.NotNull(archive.GetEntry("sub/data.txt"));
                Assert.Null(archive.GetEntry("sub/archive.7z"));
                Assert.DoesNotContain(archive.Entries, entry => entry.FullName.EndsWith(".tmp", StringComparison.Ordinal));
            }
        }
        finally
        {
            DeleteDirectory(source);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CreateFromDirectory_DestinationInTheSource_SimilarNames(bool archiveExists)
    {
        var root = Directory.CreateTempSubdirectory("mfc-").FullName;
        try
        {
            var source = Directory.CreateDirectory(Path.Combine(root, "source")).FullName;
            var sub = Directory.CreateDirectory(Path.Combine(source, "sub")).FullName;
            var archivePath = Path.Combine(source, "archive.7z");
            File.WriteAllText(Path.Combine(sub, "archive.7z"), "another file");
            File.WriteAllText(Path.Combine(source, "ARCHIVE.7z"), "another file, or the archive");
            var isCaseSensitive = !File.Exists(archivePath);
            if (archiveExists)
            {
                File.WriteAllText(archivePath, "previous archive");
            }

            SevenZipFile.CreateFromDirectory(source, archivePath);
            using var archive = SevenZipFile.OpenRead(archivePath);
            string[] expected = isCaseSensitive ? ["ARCHIVE.7z", "sub/", "sub/archive.7z"] : ["sub/", "sub/archive.7z"];
            Assert.Equal(expected, archive.Entries.Select(GetName).Order(StringComparer.Ordinal));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }

        static string GetName(ArchiveEntry entry) => entry.IsDirectory ? entry.FullName.TrimEnd('/') + "/" : entry.FullName;
    }

    [Fact]
    public void CreateFromDirectory_DestinationInTheSource_Links()
    {
        // Creating a link needs a privilege on Windows
        if (OperatingSystem.IsWindows())
            return;

        var root = Directory.CreateTempSubdirectory("mfc-").FullName;
        try
        {
            var source = Directory.CreateDirectory(Path.Combine(root, "source")).FullName;
            File.WriteAllText(Path.Combine(source, "a.txt"), "a");
            var archivePath = Path.Combine(source, "archive.7z");
            SevenZipFile.CreateFromDirectory(source, archivePath);

            // The path of the archive goes through a link to the directory
            var directoryLink = Path.Combine(root, "link");
            Directory.CreateSymbolicLink(directoryLink, source);
            SevenZipFile.CreateFromDirectory(source, Path.Combine(directoryLink, "archive.7z"));
            AssertEntries();

            // The path of the archive is a link to a file that has another name
            var fileLink = Path.Combine(root, "latest.7z");
            File.CreateSymbolicLink(fileLink, archivePath);
            SevenZipFile.CreateFromDirectory(source, fileLink);
            AssertEntries();

            void AssertEntries()
            {
                using var archive = SevenZipFile.OpenRead(archivePath);
                Assert.Equal("a.txt", Assert.Single(archive.Entries).FullName);
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void CreateFromDirectory_LockedFile_KeepsThePreviousArchive()
    {
        var source = CreateSourceDirectory();
        var destination = CreateTemporaryDirectory();
        var archivePath = Path.Combine(destination, "archive.7z");
        try
        {
            using (new FileStream(Path.Combine(source, "sub", "data.txt"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.Throws<IOException>(() => SevenZipFile.CreateFromDirectory(source, archivePath));
                Assert.Empty(Directory.GetFiles(destination));

                File.WriteAllBytes(archivePath, SevenZipArchiveTests.HelloContent);
                Assert.Throws<IOException>(() => SevenZipFile.CreateFromDirectory(source, archivePath));
                Assert.Equal(SevenZipArchiveTests.HelloContent, File.ReadAllBytes(archivePath));
                Assert.Equal([archivePath], Directory.GetFiles(destination));
            }
        }
        finally
        {
            DeleteDirectory(source);
            DeleteDirectory(destination);
        }
    }

    [Fact]
    public void CreateFromDirectory_GroupsTheFilesByFilterAndExtension()
    {
        var source = CreateTemporaryDirectory();
        var destination = CreateTemporaryDirectory();
        var archivePath = Path.Combine(destination, "archive.7z");
        try
        {
            Directory.CreateDirectory(Path.Combine(source, "x"));
            foreach (var name in new[] { "a.dll", "a.xml", "b.dll", "b.TXT", "b.xml", "x/a.txt", "x/c.dll" })
            {
                File.WriteAllBytes(Path.Combine(source, name), SevenZipArchiveTests.DataContent);
            }

            SevenZipFile.CreateFromDirectory(source, archivePath);
            using (var archive = SevenZipFile.OpenRead(archivePath))
            {
                Assert.Equal(["x/", "x/a.txt", "b.TXT", "a.xml", "b.xml", "a.dll", "b.dll", "x/c.dll"], archive.Entries.Select(entry => entry.FullName).ToArray());
                Assert.HasCount(2, archive.Entries.Select(entry => entry.Item.Folder).Where(folder => folder is not null).Distinct());
            }

            SevenZipFile.CreateFromDirectory(source, archivePath, new SevenZipCompressionOptions { Solid = false });
            using (var archive = SevenZipFile.OpenRead(archivePath))
            {
                Assert.Equal(["a.dll", "a.xml", "b.TXT", "b.dll", "b.xml", "x/", "x/a.txt", "x/c.dll"], archive.Entries.Select(entry => entry.FullName).ToArray());
            }
        }
        finally
        {
            DeleteDirectory(source);
            DeleteDirectory(destination);
        }
    }

    [Fact]
    public void CreateFromDirectory_Reproducible()
    {
        var source = CreateSourceDirectory();
        var destination = CreateTemporaryDirectory();
        var archivePath = Path.Combine(destination, "archive.7z");
        try
        {
            var options = new SevenZipCompressionOptions { FixedLastWriteTime = DateTimeOffset.UnixEpoch };
            SevenZipFile.CreateFromDirectory(source, archivePath, options);
            var expected = File.ReadAllBytes(archivePath);
            foreach (var file in Directory.GetFiles(source))
            {
                if (new FileInfo(file).LinkTarget is null)
                {
                    File.SetLastWriteTimeUtc(file, DateTime.UtcNow);
                }
            }

            SevenZipFile.CreateFromDirectory(source, archivePath, options);
            Assert.Equal(expected, File.ReadAllBytes(archivePath));
        }
        finally
        {
            DeleteDirectory(source);
            DeleteDirectory(destination);
        }
    }

    [Fact]
    public void Snippet_Abort()
    {
        var directory = CreateTemporaryDirectory();
        var archivePath = Path.Combine(directory, "archive.7z");
        var sourcePath = Path.Combine(directory, "missing.txt");
        try
        {
            void CreateArchive()
            {
                #region SevenZipArchive_Abort
                using var archive = SevenZipFile.Open(archivePath, SevenZipArchiveMode.Create);
                try
                {
                    archive.CreateEntryFromFile(sourcePath, "file.txt");
                }
                catch
                {
                    // Do not replace the previous archive by an incomplete one
                    archive.Abort();
                    throw;
                }
                #endregion
            }

            Assert.Throws<FileNotFoundException>(CreateArchive);
            Assert.False(File.Exists(archivePath));
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    [Fact]
    public void ExtractToDirectory_MultiVolume()
    {
        var destination = CreateTemporaryDirectory();
        try
        {
            SevenZipFile.ExtractToDirectory(SevenZipArchiveTests.GetPath("volumes.7z.001"), destination);
            Assert.Equal(2500L, new FileInfo(Path.Combine(destination, "random.bin")).Length);
        }
        finally
        {
            DeleteDirectory(destination);
        }
    }

    [Fact]
    public void OpenRead_MultiVolume_KeepsTheReaderOptions()
    {
        // The options are copied to add the resolver of the volumes: each one has a value that is not the default one
        var options = new ArchiveReaderOptions
        {
            Password = "secret",
            EntryNameEncoding = Encoding.Latin1,
            VolumeResolver = _ => null,
            MaxMemoryUsage = 1,
            MaxEntryCount = 2,
            MaxTemporaryFileSize = 3,
            MaxKeyDerivationIterations = 4,
            ZipCryptoPasswordEncoding = Encoding.ASCII,
        };
        var defaults = new ArchiveReaderOptions();
        var copy = options.Clone();
        Assert.NotSame(options, copy);
        foreach (var property in typeof(ArchiveReaderOptions).GetProperties())
        {
            Assert.NotEqual(property.GetValue(defaults), property.GetValue(options));
            Assert.Equal(property.GetValue(options), property.GetValue(copy));
        }

        // The options of the caller do not change
        using var archive = SevenZipFile.OpenRead(SevenZipArchiveTests.GetPath("volumes.7z.001"), defaults);
        Assert.NotEmpty(archive.Entries);
        Assert.Null(defaults.VolumeResolver);
    }

    [Fact]
    public void ExtractToDirectory_RejectsEntriesOutsideOfTheDirectory()
    {
        var data = SevenZipArchiveTests.CreateArchive(new SevenZipCompressionOptions { Method = SevenZipCompressionMethod.Copy }, ("../evil.txt", SevenZipArchiveTests.HelloContent));
        var destination = CreateTemporaryDirectory();
        try
        {
            using var archive = new SevenZipArchive(new MemoryStream(data));
            Assert.Throws<IOException>(() => archive.ExtractToDirectory(Path.Combine(destination, "output")));
            Assert.False(File.Exists(Path.Combine(destination, "evil.txt")));
        }
        finally
        {
            DeleteDirectory(destination);
        }
    }

    [Fact]
    public void Snippet_CreateFromDirectory()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var sourceDirectory = Path.Combine(root, "source");
            Directory.CreateDirectory(sourceDirectory);
            File.WriteAllText(Path.Combine(sourceDirectory, "file.txt"), "content");
            var archivePath = Path.Combine(root, "archive.7z");

            #region SevenZipFile_CreateFromDirectory
            var options = new SevenZipCompressionOptions
            {
                Method = SevenZipCompressionMethod.Lzma2,
                Level = 9,
            };

            SevenZipFile.CreateFromDirectory(sourceDirectory, archivePath, options);

            using var archive = SevenZipFile.OpenRead(archivePath);
            Assert.Equal("file.txt", archive.Entries[0].FullName);
            #endregion
        }
        finally
        {
            DeleteDirectory(root);
        }
    }

    [Fact]
    public void Snippet_ExtractToDirectory()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var archivePath = SevenZipArchiveTests.GetPath("lzma2.7z");
            var destinationDirectory = Path.Combine(root, "output");

            #region SevenZipFile_ExtractToDirectory
            SevenZipFile.ExtractToDirectory(archivePath, destinationDirectory, overwriteFiles: true);

            Assert.True(File.Exists(Path.Combine(destinationDirectory, "hello.txt")));
            #endregion
        }
        finally
        {
            DeleteDirectory(root);
        }
    }
}
