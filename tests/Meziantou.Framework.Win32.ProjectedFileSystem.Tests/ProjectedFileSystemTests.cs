using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Win32.ProjectedFileSystem;

public sealed class ProjectedFileSystemTests
{
    [ProjectedFileSystemFact]
    public void ReadmeExample_Start()
    {
        #region ProjectedFileSystem_Start
        // Start the virtual file system
        var rootPath = Path.Combine(Path.GetTempPath(), "MyVirtualFS", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(rootPath);

        using var vfs = new MyVirtualFileSystem(rootPath);
        vfs.Start(options: null);

        // The files are now accessible through Windows Explorer or any application
        var content = File.ReadAllText(Path.Combine(rootPath, "file1.txt"));
        Assert.Equal("Hello, World!", content);
        Assert.Equal("Nested file", File.ReadAllText(Path.Combine(rootPath, "folder", "nested.txt")));
        #endregion

        #region ProjectedFileSystem_GetOnDiskFileState
        var state = ProjectedFileSystemBase.GetOnDiskFileState(Path.Combine(rootPath, "file1.txt"));
        Assert.True(state.HasFlag(PRJ_FILE_STATE.PRJ_FILE_STATE_HYDRATED_PLACEHOLDER)); // The content was read
        #endregion

        vfs.Dispose();
        try { Directory.Delete(rootPath, recursive: true); } catch { }
    }

    [ProjectedFileSystemFact]
    public void ReadmeExample_StartOptions()
    {
        var rootPath = Path.Combine(Path.GetTempPath(), "MyVirtualFS", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(rootPath);
        using var vfs = new MyVirtualFileSystem(rootPath);

        #region ProjectedFileSystem_StartOptions
        var options = new ProjectedFileSystemStartOptions
        {
            // Enable caching of non-existent file paths for better performance
            UseNegativePathCache = true,

            // Subscribe to file system notifications
            Notifications =
            {
                new Notification(
                    PRJ_NOTIFY_TYPES.FILE_OPENED |
                    PRJ_NOTIFY_TYPES.NEW_FILE_CREATED |
                    PRJ_NOTIFY_TYPES.FILE_RENAMED |
                    PRJ_NOTIFY_TYPES.PRE_DELETE),
            },
        };

        vfs.Start(options);
        #endregion

        Assert.Equal("Another file content", File.ReadAllText(Path.Combine(rootPath, "file2.txt")));
        vfs.Dispose();
        try { Directory.Delete(rootPath, recursive: true); } catch { }
    }

    [Fact]
    public void ReadmeExample_Entries()
    {
        #region ProjectedFileSystem_Entries
        // Create a file entry
        var file = ProjectedFileSystemEntry.File("example.txt", length: 1024);
        Assert.False(file.IsDirectory);
        Assert.Equal(1024, file.Length);

        // Create a folder entry
        var folder = ProjectedFileSystemEntry.Directory("MyFolder");
        Assert.True(folder.IsDirectory);
        Assert.Equal("MyFolder", folder.Name);
        #endregion
    }

    [ProjectedFileSystemFact]
    public void BasicEnumerationAndFileRead()
    {
        var guid = Guid.NewGuid();
        var fullPath = Path.Combine(Path.GetTempPath(), "projFS", guid.ToString("N"));
        try
        {
            Directory.CreateDirectory(fullPath);

            using var vfs = new SampleVirtualFileSystem(fullPath);
            var options = new ProjectedFileSystemStartOptions
            {
                UseNegativePathCache = false,
                Notifications =
                {
                    new Notification(
                        PRJ_NOTIFY_TYPES.FILE_HANDLE_CLOSED_FILE_DELETED |
                        PRJ_NOTIFY_TYPES.FILE_HANDLE_CLOSED_FILE_MODIFIED |
                        PRJ_NOTIFY_TYPES.FILE_HANDLE_CLOSED_NO_MODIFICATION |
                        PRJ_NOTIFY_TYPES.FILE_OPENED |
                        PRJ_NOTIFY_TYPES.FILE_OVERWRITTEN |
                        PRJ_NOTIFY_TYPES.FILE_PRE_CONVERT_TO_FULL |
                        PRJ_NOTIFY_TYPES.FILE_RENAMED |
                        PRJ_NOTIFY_TYPES.HARDLINK_CREATED |
                        PRJ_NOTIFY_TYPES.NEW_FILE_CREATED |
                        PRJ_NOTIFY_TYPES.PRE_DELETE |
                        PRJ_NOTIFY_TYPES.PRE_RENAME |
                        PRJ_NOTIFY_TYPES.PRE_SET_HARDLINK),
                },
            };

            vfs.Start(options);

            // Get content
            var files = Directory.GetFiles(fullPath);
            foreach (var result in files)
            {
                var fi = new FileInfo(result);
                var length = fi.Length;
            }

            var directories = Directory.GetDirectories(fullPath);
            Assert.Single(directories);
            Assert.Equal("folder", Path.GetFileName(directories[0]));

            // Get unknown file
            var fi2 = new FileInfo(Path.Combine(fullPath, "unknownfile.txt"));
            Assert.False(fi2.Exists);
            Assert.Throws<FileNotFoundException>(() => fi2.Length);
            Assert.Equal([1], File.ReadAllBytes(Path.Combine(fullPath, "a")));
            using var stream = File.OpenRead(Path.Combine(fullPath, "b"));
            Assert.Equal(1, stream.ReadByte());
            Assert.Equal(2, stream.ReadByte());
        }
        finally
        {
            try
            {
                Directory.Delete(fullPath, recursive: true);
            }
            catch
            {
            }
        }
    }

    /// <summary>
    /// Verifies that files in deeply nested subdirectories can be accessed.
    ///
    /// PrjWritePlaceholderInfo requires the full relative path from the virtualization root
    /// (e.g., "Foo\Bar") when creating placeholders, not just the entry name ("Bar").
    ///
    /// This test navigates through a nested directory structure (Foo/Bar/Baz.txt) and
    /// verifies that all levels are accessible and file content can be read.
    /// </summary>
    [ProjectedFileSystemFact]
    public void NestedSubdirectoryAccess()
    {
        var guid = Guid.NewGuid();
        var fullPath = Path.Combine(Path.GetTempPath(), "projFS", guid.ToString("N"));
        try
        {
            Directory.CreateDirectory(fullPath);
            using var vfs = new NestedVirtualFileSystem(fullPath);
            vfs.Start(options: null);

            // Navigate into nested subdirectories (Foo -> Bar -> Baz.txt)
            var fooDir = Path.Combine(fullPath, "Foo");
            Assert.True(Directory.Exists(fooDir), "Foo directory should be accessible");

            var barDir = Path.Combine(fooDir, "Bar");
            Assert.True(Directory.Exists(barDir), "Foo\\Bar directory should be accessible");

            var bazFile = Path.Combine(barDir, "Baz.txt");
            Assert.True(File.Exists(bazFile), "Foo\\Bar\\Baz.txt should be accessible");

            // Read the file content
            var content = File.ReadAllText(bazFile);
            Assert.Equal("Hello from Foo Bar", content);
        }
        finally
        {
            try { Directory.Delete(fullPath, recursive: true); } catch { }
        }
    }

    /// <summary>
    /// Verifies that large file content is read correctly at all offsets.
    ///
    /// ProjFS may request file data starting at arbitrary offsets, especially for files
    /// larger than the internal buffer size. When reading in chunks, each request specifies
    /// a byteOffset where reading should begin.
    ///
    /// This test uses a file with predictable byte patterns (byte[i] = i % 256) to verify
    /// that data at any position matches the expected value.
    /// </summary>
    [ProjectedFileSystemFact]
    public void LargeFileReadAtOffset()
    {
        var guid = Guid.NewGuid();
        var fullPath = Path.Combine(Path.GetTempPath(), "projFS", guid.ToString("N"));
        try
        {
            Directory.CreateDirectory(fullPath);
            using var vfs = new LargeFileVirtualFileSystem(fullPath);
            vfs.Start(options: null);

            var filePath = Path.Combine(fullPath, "largefile.bin");

            // Read the entire file and verify content integrity
            // The file contains predictable data: byte[i] = i % 256
            var allData = File.ReadAllBytes(filePath);
            Assert.HasCount(10000, allData);

            // Verify data at various positions - with the bug, data would be from offset 0
            // Check beginning
            Assert.Equal(0, allData[0]);
            Assert.Equal(1, allData[1]);

            // Check middle (offset 5000) - this is the critical test
            // At position 5000, expected value is 5000 % 256 = 136
            Assert.Equal((byte)(5000 % 256), allData[5000]);

            // Check near end (offset 9999)
            // At position 9999, expected value is 9999 % 256 = 15
            Assert.Equal((byte)(9999 % 256), allData[9999]);

            // Verify a range of bytes to ensure no corruption
            for (var i = 4000; i < 6000; i++)
            {
                Assert.Equal((byte)(i % 256), allData[i]);
            }
        }
        finally
        {
            try { Directory.Delete(fullPath, recursive: true); } catch { }
        }
    }

    /// <summary>
    /// Verifies that large file content is read correctly from a non-seekable stream.
    ///
    /// When the stream returned by OpenRead does not support seeking (e.g., a network
    /// or pipe stream), ProjFS may still request data starting at an arbitrary byte offset.
    /// The implementation must manually read and discard bytes up to the requested offset
    /// before returning the actual data.
    ///
    /// This test uses predictable byte patterns (byte[i] = i % 256) to verify that data
    /// at any position matches the expected value, even with a non-seekable stream.
    /// </summary>
    [ProjectedFileSystemFact]
    public void NonSeekableStreamFileRead()
    {
        var guid = Guid.NewGuid();
        var fullPath = Path.Combine(Path.GetTempPath(), "projFS", guid.ToString("N"));
        try
        {
            Directory.CreateDirectory(fullPath);
            using var vfs = new NonSeekableStreamVirtualFileSystem(fullPath);
            vfs.Start(options: null);

            var filePath = Path.Combine(fullPath, "nonseekabledatafile.bin");

            // Read the entire file and verify content integrity
            var allData = File.ReadAllBytes(filePath);
            Assert.HasCount(10000, allData);

            // Verify data at various positions
            Assert.Equal(0, allData[0]);
            Assert.Equal(1, allData[1]);

            // Check middle (offset 5000) - critical test for non-seekable offset handling
            Assert.Equal((byte)(5000 % 256), allData[5000]);

            // Check near end
            Assert.Equal((byte)(9999 % 256), allData[9999]);

            // Verify a range of bytes to ensure no corruption
            for (var i = 4000; i < 6000; i++)
            {
                Assert.Equal((byte)(i % 256), allData[i]);
            }
        }
        finally
        {
            try { Directory.Delete(fullPath, recursive: true); } catch { }
        }
    }

    /// <summary>
    /// Verifies that directory enumeration returns consistent results without duplicates.
    ///
    /// ProjFS merges on-disk placeholders with provider-returned entries during enumeration.
    /// This merge algorithm requires entries to be sorted using PrjFileNameCompare order.
    /// When placeholders exist on disk and the provider returns entries, ProjFS expects
    /// both lists to be sorted so it can merge them correctly.
    ///
    /// This test creates placeholders by accessing entries, then re-enumerates to verify
    /// the merge produces no duplicates.
    /// </summary>
    [ProjectedFileSystemFact]
    public void DirectoryEnumerationNoDuplicates()
    {
        var guid = Guid.NewGuid();
        var fullPath = Path.Combine(Path.GetTempPath(), "projFS", guid.ToString("N"));
        try
        {
            Directory.CreateDirectory(fullPath);
            using var vfs = new UnsortedEntriesVirtualFileSystem(fullPath);
            vfs.Start(options: null);

            // Step 1: First enumeration - ProjFS queries provider for entries
            var firstEnum = Directory.GetFileSystemEntries(fullPath).OrderBy(Path.GetFileName, StringComparer.Ordinal).ToList();
            Assert.HasCount(5, firstEnum);

            // Step 2: Access each entry to create on-disk placeholders
            // This is critical - ProjFS creates placeholder metadata on disk when entries are accessed
            foreach (var entry in firstEnum)
            {
                // Accessing attributes forces ProjFS to create a placeholder
                _ = File.GetAttributes(entry);
            }

            // Step 3: Re-enumerate after placeholders exist on disk
            var secondEnum = Directory.GetFileSystemEntries(fullPath).OrderBy(Path.GetFileName, StringComparer.Ordinal).ToList();
            var thirdEnum = Directory.GetFileSystemEntries(fullPath).OrderBy(Path.GetFileName, StringComparer.Ordinal).ToList();

            // All enumerations should return exactly 5 unique entries
            Assert.HasCount(5, secondEnum);
            Assert.HasCount(5, thirdEnum);

            // Verify the expected entries exist (in sorted order by filename)
            var expectedNames = new[] { "apple.txt", "banana", "mango.txt", "yellow.txt", "zebra.txt" };
            var actualNames = firstEnum.Select(Path.GetFileName).ToArray();
            Assert.Equal(expectedNames, actualNames);

            // Ensure all enumerations are identical (no duplicates creeping in)
            Assert.True(firstEnum.SequenceEqual(secondEnum, StringComparer.Ordinal), "Second enumeration should match first");
            Assert.True(secondEnum.SequenceEqual(thirdEnum, StringComparer.Ordinal), "Third enumeration should match second");
        }
        finally
        {
            try { Directory.Delete(fullPath, recursive: true); } catch { }
        }
    }

    [ProjectedFileSystemFact]
    public void AsyncCallbacksAllMethods()
    {
        var guid = Guid.NewGuid();
        var fullPath = Path.Combine(Path.GetTempPath(), "projFS", guid.ToString("N"));
        try
        {
            Directory.CreateDirectory(fullPath);
            using var vfs = new AsyncSampleVirtualFileSystem(fullPath);
            vfs.Start(options: null);

            var entries = Directory.GetFileSystemEntries(fullPath).Select(path => Path.GetFileName(path)!).OrderBy(name => name, StringComparer.Ordinal).ToArray();
            Assert.Equal(["async-dir", "async-file.bin"], entries);

            var content = File.ReadAllBytes(Path.Combine(fullPath, "async-file.bin"));
            Assert.Equal([10, 20, 30, 40], content);

            var nestedContent = File.ReadAllBytes(Path.Combine(fullPath, "async-dir", "nested-async.txt"));
            Assert.Equal([50, 60, 70], nestedContent);

            var missingFile = new FileInfo(Path.Combine(fullPath, "missing.txt"));
            Assert.False(missingFile.Exists);
            Assert.Throws<FileNotFoundException>(() => missingFile.Length);

            Assert.True(vfs.GetEntriesAsyncCalls > 0);
            Assert.Equal(vfs.GetEntriesAsyncCalls, vfs.GetEntriesAsyncContinuations);
            Assert.True(vfs.GetEntryAsyncCalls > 0);
            Assert.Equal(vfs.GetEntryAsyncCalls, vfs.GetEntryAsyncContinuations);
            Assert.True(vfs.OpenReadAsyncCalls > 0);
            Assert.Equal(vfs.OpenReadAsyncCalls, vfs.OpenReadAsyncContinuations);
        }
        finally
        {
            try { Directory.Delete(fullPath, recursive: true); } catch { }
        }
    }

    /// <summary>
    /// Verifies that re-enumerating a directory on an already-open handle keeps returning the provider entries.
    ///
    /// ProjFS sets PRJ_CB_DATA_FLAG_ENUM_RESTART_SCAN whenever an application restarts an enumeration on a
    /// handle it already holds (Explorer refreshing a folder, a FindFirstFile loop rescanning, an indexer).
    /// The session must start a new enumerator in that case; reusing a disposed one silently yields no entries.
    ///
    /// The .NET Directory APIs open a fresh handle per call, so this has to go through NtQueryDirectoryFile
    /// to reach the restart-scan path at all.
    /// </summary>
    [ProjectedFileSystemFact]
    public void RestartScanKeepsReturningEntries()
    {
        var fullPath = Path.Combine(Path.GetTempPath(), "projFS", Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(fullPath);
            using var vfs = new SampleVirtualFileSystem(fullPath);
            vfs.Start(options: null);

            using var directory = NativeDirectoryEnumerator.Open(fullPath);

            // Every scan restarts the enumeration on the same handle
            for (var scan = 1; scan <= 3; scan++)
            {
                var entries = directory.FullScan();
                Assert.Equal(["a", "b", "folder"], entries.Where(name => name is not "." and not "..").Order(StringComparer.Ordinal));
            }
        }
        finally
        {
            try { Directory.Delete(fullPath, recursive: true); } catch { }
        }
    }

    /// <summary>
    /// Verifies that the provider filters its entries with the search expression ProjFS passes down.
    ///
    /// ProjFS applies the expression to the entries it owns (".", "..", on-disk placeholders) but leaves the
    /// provider responsible for its own, which is what PrjFileNameMatch exists for. Without that filtering a
    /// caller asking for "*.txt" is handed every entry in the directory.
    ///
    /// Directory.GetFiles re-filters client-side, so it hides the bug; the raw enumeration does not.
    /// </summary>
    [ProjectedFileSystemFact]
    public void SearchExpressionFiltersProviderEntries()
    {
        var fullPath = Path.Combine(Path.GetTempPath(), "projFS", Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(fullPath);
            using var vfs = new UnsortedEntriesVirtualFileSystem(fullPath);
            vfs.Start(options: null);

            using var directory = NativeDirectoryEnumerator.Open(fullPath);

            // "banana" is a directory with no extension, so it must not come back
            var matches = directory.FullScan("*.txt").Order(StringComparer.Ordinal);
            Assert.Equal(["apple.txt", "mango.txt", "yellow.txt", "zebra.txt"], matches);
        }
        finally
        {
            try { Directory.Delete(fullPath, recursive: true); } catch { }
        }
    }

    [Theory]
    [InlineData("b/c.txt")]
    [InlineData("b\\c.txt")]
    [InlineData("b:c")]
    [InlineData("b*")]
    [InlineData("b?")]
    [InlineData("b<c")]
    [InlineData("b>c")]
    [InlineData("b\"c")]
    [InlineData("b|c")]
    [InlineData("b\0c")]
    [InlineData("\u001F")]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("..")]
    public void EntryRejectsAnInvalidName(string name)
    {
        Assert.Throws<ArgumentException>(() => ProjectedFileSystemEntry.File(name, length: 1));
        Assert.Throws<ArgumentException>(() => ProjectedFileSystemEntry.Directory(name));
    }

    [Fact]
    public void EntryRejectsANameThatIsTooLong()
    {
        Assert.HasCount(255, ProjectedFileSystemEntry.File(new string('a', 255), length: 1).Name);
        Assert.Throws<ArgumentException>(() => ProjectedFileSystemEntry.File(new string('a', 256), length: 1));
        Assert.Throws<ArgumentException>(() => ProjectedFileSystemEntry.Directory(new string('a', 256)));
    }

    [Fact]
    public void EntryRejectsANullName()
    {
        Assert.Throws<ArgumentNullException>(() => ProjectedFileSystemEntry.File(null!, length: 1));
        Assert.Throws<ArgumentNullException>(() => ProjectedFileSystemEntry.Directory(null!));
    }

    [Fact]
    public void EntryRejectsANegativeLength()
    {
        Assert.Equal(0, ProjectedFileSystemEntry.File("file.txt", length: 0).Length);
        Assert.Equal(long.MaxValue, ProjectedFileSystemEntry.File("file.txt", long.MaxValue).Length);
        Assert.Throws<ArgumentOutOfRangeException>(() => ProjectedFileSystemEntry.File("file.txt", length: -1));
    }

    /// <summary>
    /// Windows ends the listing at the first entry it rejects. The provider must see an exception and the application an error:
    /// a listing that succeeds with missing entries looks complete. The names are at the start and in the middle of the listing.
    /// </summary>
    [ProjectedFileSystemTheory]
    [InlineData("b/c.txt")]
    [InlineData("b*")]
    [InlineData("b:c")]
    [InlineData("b\0c")]
    [InlineData("")]
    [InlineData("!*")]
    public void AnInvalidNameFailsTheListingInsteadOfTruncatingIt(string name)
    {
        // The entries can be computed when the provider is called, or when the listing reads them
        foreach (var lazy in new[] { false, true })
        {
            RunWithFileSystem(root => new EntriesVirtualFileSystem(root, () => GetEntries(name, lazy)), root =>
            {
                Assert.ThrowsAny<IOException>(() => Directory.GetFiles(root));

                // An application that ignores the first error must not get the end of the listing afterwards
                using var directory = NativeDirectoryEnumerator.Open(root);
                var names = new List<string>();
                Assert.NotEqual(0, directory.Query(restartScan: true, searchExpression: null, names, bufferSize: 65536).Value);
                Assert.NotEqual(0, directory.Query(restartScan: false, searchExpression: null, names, bufferSize: 65536).Value);
                Assert.Empty(names);
            });
        }

        static IEnumerable<ProjectedFileSystemEntry> GetEntries(string name, bool lazy)
        {
            var entries = new[] { "a.txt", name, "d.txt", "e.txt" }.Select(name => ProjectedFileSystemEntry.File(name, length: 1));
            return lazy ? entries : entries.ToArray();
        }
    }

    // Windows gives the callback a buffer that holds at least one entry, whatever the buffer of the application, so a listing
    // cannot reach all these cases
    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.17763")]
    public void OnlyAFullBufferInterruptsTheEnumerationWithoutAnError()
    {
        Assert.Equal(HResult.S_OK, ProjectedFileSystemBase.GetInterruptedEnumerationResult(HResult.ERROR_INSUFFICIENT_BUFFER, hasEntry: true));
        Assert.Equal(HResult.ERROR_INSUFFICIENT_BUFFER, ProjectedFileSystemBase.GetInterruptedEnumerationResult(HResult.ERROR_INSUFFICIENT_BUFFER, hasEntry: false));
        Assert.Equal(HResult.E_INVALIDARG, ProjectedFileSystemBase.GetInterruptedEnumerationResult(HResult.E_INVALIDARG, hasEntry: true));
        Assert.Equal(HResult.E_INVALIDARG, ProjectedFileSystemBase.GetInterruptedEnumerationResult(HResult.E_INVALIDARG, hasEntry: false));
    }

    [ProjectedFileSystemFact]
    public void AListingThatNeedsSeveralBuffersReturnsEveryEntryOnce()
    {
        var expected = Enumerable.Range(0, 200).Select(i => $"file{i:D4}.txt").ToArray();
        RunWithFileSystem(root => new EntriesVirtualFileSystem(root, () => expected.Select(name => ProjectedFileSystemEntry.File(name, 1))), root =>
        {
            using var directory = NativeDirectoryEnumerator.Open(root);
            var names = new List<string>();
            var restartScan = true;
            while (directory.Query(restartScan, searchExpression: null, names, bufferSize: 512).Value is 0)
            {
                restartScan = false;
            }

            Assert.Equal(expected, names.Where(name => name is not "." and not ".."));
        });
    }

    [ProjectedFileSystemFact]
    public void TheNameOnTheDiskIsTheNameOfTheEntry()
    {
        RunWithFileSystem(root => new CasingVirtualFileSystem(root), root =>
        {
            Assert.Equal("content", File.ReadAllText(Path.Combine(root, "README.TXT")));
            Assert.Equal("content", File.ReadAllText(Path.Combine(root, "subdir", "NESTED", "INNER.TXT")));

            Assert.Equal(["ReadMe.txt", "SubDir"], GetNames(root));
            Assert.Equal(["Nested"], GetNames(Path.Combine(root, "SubDir")));
            Assert.Equal(["Inner.txt"], GetNames(Path.Combine(root, "SubDir", "Nested")));

            // The placeholder is the entry of the provider: Windows does not list both
            static string[] GetNames(string path) => [.. Directory.GetFileSystemEntries(path).Select(path => Path.GetFileName(path)!).Order(StringComparer.Ordinal)];
        });
    }

    [ProjectedFileSystemFact]
    public void AnEntryWithAnotherNameKeepsThePathOfTheApplication()
    {
        RunWithFileSystem(root => new AliasVirtualFileSystem(root), root =>
        {
            Assert.Equal("content", File.ReadAllText(Path.Combine(root, "alias.txt")));

            // The provider only lists "file.txt", so Windows lists "alias.txt" because it is on the disk
            Assert.Equal(["alias.txt", "file.txt"], Directory.GetFiles(root).Select(path => Path.GetFileName(path)!).Order(StringComparer.Ordinal));
        });
    }

    [ProjectedFileSystemTheory]
    [InlineData(1)]
    [InlineData(100)]
    [InlineData(1000)]
    [InlineData(4096)]
    [InlineData(65536)]
    public void UnbufferedReadSucceedsWithAnyBufferSize(int bufferSize)
    {
        const FileOptions NoBuffering = (FileOptions)0x20000000;

        RunWithFileSystem(root => new LargeFileVirtualFileSystem(root, bufferSize), root =>
        {
            // The offset, the length and the address of an unbuffered read must be aligned
            const int Alignment = 4096;
            var buffer = GC.AllocateArray<byte>((4 * Alignment) + Alignment, pinned: true);
            var start = (int)((Alignment - (unsafe(Marshal.UnsafeAddrOfPinnedArrayElement(buffer, 0)) % Alignment)) % Alignment);

            using var handle = File.OpenHandle(Path.Combine(root, "largefile.bin"), FileMode.Open, FileAccess.Read, FileShare.Read, NoBuffering);
            var length = RandomAccess.Read(handle, buffer.AsSpan(start, 4 * Alignment), fileOffset: 0);

            Assert.Equal(10000, length);
            for (var i = 0; i < length; i++)
            {
                Assert.Equal((byte)(i % 256), buffer[start + i]);
            }
        });
    }

    // Reading the content makes Windows write the whole file to the disk, so this test only checks the length
    [ProjectedFileSystemFact]
    public void AFileCanBeLargerThan4Gigabytes()
    {
        const long FileSize = (5L * 1024 * 1024 * 1024) + 12345;

        RunWithFileSystem(root => new EntriesVirtualFileSystem(root, () => [ProjectedFileSystemEntry.File("huge.bin", FileSize)]), root =>
        {
            var file = Assert.Single(new DirectoryInfo(root).GetFiles());
            Assert.Equal(FileSize, file.Length);

            using var handle = File.OpenHandle(file.FullName);
            Assert.Equal(FileSize, RandomAccess.GetLength(handle));
        });
    }

    private static void RunWithFileSystem(Func<string, ProjectedFileSystemBase> create, Action<string> test)
    {
        var fullPath = Path.Combine(Path.GetTempPath(), "projFS", Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(fullPath);
            using var vfs = create(fullPath);
            vfs.Start(options: null);
            test(fullPath);
        }
        finally
        {
            try { Directory.Delete(fullPath, recursive: true); } catch { }
        }
    }

    [Fact]
    public void BufferSizeRejectsZeroAndNegativeValues()
    {
        // The constructor only resolves the path, so this needs no ProjFS instance
        using var vfs = new BufferSizeVirtualFileSystem(Path.GetTempPath());

        Assert.Equal(65536, vfs.GetBufferSize());
        Assert.Throws<ArgumentOutOfRangeException>(() => vfs.SetBufferSize(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => vfs.SetBufferSize(-1));

        vfs.SetBufferSize(8192);
        Assert.Equal(8192, vfs.GetBufferSize());
    }

    // The calls must fail before reaching ProjFS, so this runs on every platform
    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.17763")]
    public void NativeCallsWithADisposedInstanceHandleDoNotReachTheDriver()
    {
        // Stop can dispose the instance handle while another thread calls ProjFS with it: the driver must never get the
        // context of an instance that PrjStopVirtualizing already tore down
        var handle = new ProjFSSafeHandle(1, ownHandle: false);
        handle.Dispose();

        Assert.Throws<ObjectDisposedException>(() => NativeMethods.PrjClearNegativePathCache(handle, out _));
        Assert.Throws<ObjectDisposedException>(() => NativeMethods.PrjDeleteFile(handle, "file.txt", PRJ_UPDATE_TYPES.PRJ_UPDATE_NONE, out _));
        Assert.Throws<ObjectDisposedException>(() => NativeMethods.PrjGetVirtualizationInstanceInfo(handle, out _));
    }

    [ProjectedFileSystemFact]
    public void InstanceHelpersCanBeCalledUntilTheInstanceIsStopped()
    {
        var rootPath = Path.Combine(Path.GetTempPath(), "MyVirtualFS", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(rootPath);
        using var vfs = new InstanceHelpersVirtualFileSystem(rootPath);
        Assert.Throws<InvalidOperationException>(vfs.ClearCache);

        vfs.Start(options: null);
        vfs.ClearCache();
        vfs.ClearCache();

        // Stop waits for the calls that use the instance handle: it returns because every call ended
        vfs.Stop();
        Assert.Throws<InvalidOperationException>(vfs.ClearCache);
        Assert.Throws<InvalidOperationException>(() => vfs.Delete("file1.txt"));

        vfs.Dispose();
        try { Directory.Delete(rootPath, recursive: true); } catch { }
    }

    /// <summary>
    /// Verifies that a stream ending before the declared length fails the read instead of yielding filler.
    ///
    /// ProjFS zero-fills whatever range the provider does not write, so returning S_OK after a short read
    /// hands the caller a file that is half real content and half zeros, with no error anywhere. For a
    /// provider backed by a network or a pipe, a stream ending early is an ordinary transient failure,
    /// so it has to surface as one.
    /// </summary>
    [ProjectedFileSystemFact]
    public void TruncatedStreamFailsTheReadInsteadOfZeroFilling()
    {
        var fullPath = Path.Combine(Path.GetTempPath(), "projFS", Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(fullPath);
            using var vfs = new TruncatedStreamVirtualFileSystem(fullPath);
            vfs.Start(options: null);

            // The provider declares 10000 bytes but only supplies 5000
            Assert.ThrowsAny<IOException>(() => File.ReadAllBytes(Path.Combine(fullPath, "truncated.bin")));
        }
        finally
        {
            try { Directory.Delete(fullPath, recursive: true); } catch { }
        }
    }

    /// <summary>
    /// Verifies that Stop does not tear the instance down while a callback that returned
    /// ERROR_IO_PENDING is still outstanding.
    ///
    /// PrjStopVirtualizing only waits for callbacks that returned synchronously. A callback that
    /// handed back ERROR_IO_PENDING still has a PrjCompleteCommand to make, and making it against
    /// a context the driver has already destroyed is undefined behaviour.
    ///
    /// The assertion is on how long Stop blocked rather than on it still running at some instant:
    /// the provider is released on a timer, so a Stop that drains correctly cannot return before
    /// that timer fires, while a Stop that ignores pending commands returns almost immediately.
    /// </summary>
    [ProjectedFileSystemFact]
    public async Task StopWaitsForCommandsThatReturnedIoPending()
    {
        var fullPath = Path.Combine(Path.GetTempPath(), "projFS", Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(fullPath);
            using var vfs = new GatedVirtualFileSystem(fullPath);
            vfs.Start(options: null);

            var read = Task.Run(() => File.ReadAllBytes(Path.Combine(fullPath, "gated.bin")));
            // ExecuteCallback registers the command before it enters the provider, so the command is
            // already part of what Stop drains once the provider is entered
            await vfs.Entered.WaitAsync(TimeSpan.FromSeconds(30));

            var holdFor = TimeSpan.FromSeconds(2);
            _ = Task.Run(async () =>
            {
                await Task.Delay(holdFor);
                vfs.Release();
            });

            var start = Stopwatch.GetTimestamp();
            var stop = Task.Run(vfs.Stop);
            await stop.WaitAsync(TimeSpan.FromSeconds(60));
            var elapsed = Stopwatch.GetElapsedTime(start);

            Assert.True(elapsed >= holdFor / 2, $"Stop returned after {elapsed} without waiting for the pending command");

            // The read itself may fail once the instance is stopped; only Stop ordering matters here
            try { await read.WaitAsync(TimeSpan.FromSeconds(30)); } catch (IOException) { }
        }
        finally
        {
            try { Directory.Delete(fullPath, recursive: true); } catch { }
        }
    }

    private sealed class BufferSizeVirtualFileSystem : ProjectedFileSystemBase
    {
        public BufferSizeVirtualFileSystem(string rootFolder) : base(rootFolder) { }

        public void SetBufferSize(int value) => BufferSize = value;
        public int GetBufferSize() => BufferSize;

        protected override ValueTask<IEnumerable<ProjectedFileSystemEntry>> GetEntriesAsync(string path)
            => ValueTask.FromResult<IEnumerable<ProjectedFileSystemEntry>>([]);

        protected override ValueTask<Stream?> OpenReadAsync(string path) => ValueTask.FromResult<Stream?>(null);
    }

    private sealed class InstanceHelpersVirtualFileSystem : ProjectedFileSystemBase
    {
        public InstanceHelpersVirtualFileSystem(string rootFolder) : base(rootFolder) { }

        public void ClearCache() => ClearNegativePathCache();

        public bool Delete(string relativePath) => DeleteFile(relativePath, PRJ_UPDATE_TYPES.PRJ_UPDATE_NONE, out _);

        protected override ValueTask<IEnumerable<ProjectedFileSystemEntry>> GetEntriesAsync(string path)
            => ValueTask.FromResult<IEnumerable<ProjectedFileSystemEntry>>([]);

        protected override ValueTask<Stream?> OpenReadAsync(string path) => ValueTask.FromResult<Stream?>(null);
    }
}
