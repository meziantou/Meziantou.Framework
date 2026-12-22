namespace Meziantou.Framework.Compression.Tests;

public sealed class ZipReaderTests
{
    [Theory]
    [MemberData(nameof(ZipTestData.Fixtures), MemberType = typeof(ZipTestData))]
    public void ReadEntries(string fileName, string? password, string[] expectedFiles)
    {
        foreach (var maxRead in new[] { 1, 7, 100_000 })
        {
            var options = new ArchiveReaderOptions { Password = password };
            using var reader = ZipArchive.CreateForwardReader(ZipTestData.CreateForwardOnlyStream(ZipTestData.ReadBytes(fileName), maxRead), options, leaveOpen: false);
            Assert.Equal(ArchiveFormat.Zip, reader.Format);
            var files = new List<string>();
            while (reader.MoveToNextEntry())
            {
                var entry = Assert.IsType<ZipArchiveEntry>(reader.Entry);
                if (entry.IsDirectory)
                    continue;

                files.Add(entry.FullName);
                var content = ZipTestData.ReadAll(reader.OpenEntryStream());
                Assert.Equal(ZipTestData.GetExpectedHash(entry.FullName), ZipTestData.Hash(content));
                Assert.Equal(content.Length, entry.Length);
            }

            Assert.Null(reader.Entry);
            Assert.False(reader.MoveToNextEntry());
            Assert.Equal(expectedFiles.Order(StringComparer.Ordinal), files.Order(StringComparer.Ordinal));
        }
    }

    [Theory]
    [MemberData(nameof(ZipTestData.Fixtures), MemberType = typeof(ZipTestData))]
    public void MatchesRandomAccess(string fileName, string? password, string[] expectedFiles)
    {
        _ = expectedFiles;
        var options = new ArchiveReaderOptions { Password = password };
        using var archive = new ZipArchive(ZipTestData.OpenRead(fileName), System.IO.Compression.ZipArchiveMode.Read, leaveOpen: false, options, compressionOptions: null);
        using var reader = ZipArchive.CreateForwardReader(ZipTestData.CreateForwardOnlyStream(ZipTestData.ReadBytes(fileName), 4096), options, leaveOpen: false);
        var index = 0;
        while (reader.MoveToNextEntry())
        {
            var entry = (ZipArchiveEntry)reader.Entry!;
            var expected = archive.Entries[index++];
            Assert.Equal(expected.FullName, entry.FullName);
            Assert.Equal(expected.IsDirectory, entry.IsDirectory);
            Assert.Equal(expected.CompressionMethod, entry.CompressionMethod);
            Assert.Equal(expected.EncryptionMethod, entry.EncryptionMethod);
            Assert.Equal(expected.IsEncrypted, entry.IsEncrypted);
            Assert.Equal(ZipTestData.ReadAll(expected.Open()), ZipTestData.ReadAll(entry.Open()));

            // Once the content is read, the data descriptor gives the sizes of a streamed entry
            Assert.Equal(expected.Length, entry.Length);
            Assert.Equal(expected.CompressedLength, entry.CompressedLength);
            Assert.Equal(expected.Crc32, entry.Crc32);
        }

        Assert.HasCount(index, archive.Entries);
    }

    [Theory]
    [MemberData(nameof(ZipTestData.Fixtures), MemberType = typeof(ZipTestData))]
    public void SkipEntries(string fileName, string? password, string[] expectedFiles)
    {
        _ = password;
        using var archive = new ZipArchive(ZipTestData.OpenRead(fileName));
        using var reader = ZipArchive.CreateForwardReader(ZipTestData.CreateForwardOnlyStream(ZipTestData.ReadBytes(fileName), 100), options: null, leaveOpen: false);
        var names = new List<string>();
        while (reader.MoveToNextEntry())
        {
            names.Add(reader.Entry!.FullName);
        }

        Assert.Equal(archive.Entries.Select(entry => entry.FullName), names);
        Assert.HasCountGreaterThanOrEqual(expectedFiles.Length, names);
    }

    [Theory]
    [InlineData("deflate.zip")]
    [InlineData("descriptor-python.zip")]
    [InlineData("descriptor-stored.zip")]
    [InlineData("streamed-infozip.zip")]
    [InlineData("aes-bsdtar.zip")]
    [InlineData("zipcrypto-bsdtar.zip")]
    public void PartialRead(string fileName)
    {
        using var archive = new ZipArchive(ZipTestData.OpenRead(fileName));
        using var reader = ZipArchive.CreateForwardReader(ZipTestData.CreateForwardOnlyStream(ZipTestData.ReadBytes(fileName), 100), new ArchiveReaderOptions { Password = "password" }, leaveOpen: false);
        var count = 0;
        while (reader.MoveToNextEntry())
        {
            count++;
            if (reader.Entry!.IsDirectory)
                continue;

            var stream = reader.OpenEntryStream();
            _ = stream.ReadByte();
            Assert.Throws<InvalidOperationException>(() => reader.OpenEntryStream());
        }

        Assert.HasCount(count, archive.Entries);
    }

    [Fact]
    public async Task ReadEntriesAsync()
    {
        await using var reader = ZipArchive.CreateForwardReader(ZipTestData.CreateForwardOnlyStream(ZipTestData.ReadBytes("descriptor-python.zip"), 100), options: null, leaveOpen: false);
        var names = new List<string>();
        while (await reader.MoveToNextEntryAsync(TestContext.Current.CancellationToken))
        {
            names.Add(reader.Entry!.FullName);
            await using var stream = await reader.Entry.OpenAsync(TestContext.Current.CancellationToken);
            using var copy = new MemoryStream();
            await stream.CopyToAsync(copy, TestContext.Current.CancellationToken);
            Assert.Equal(ZipTestData.GetExpectedHash(reader.Entry.FullName), ZipTestData.Hash(copy.ToArray()));
        }

        Assert.Equal(["hello.txt", "lorem.txt", "random.bin", "empty.txt", "dir/nested.txt"], names);
    }

    [Theory]
    [MemberData(nameof(ZipTestData.Fixtures), MemberType = typeof(ZipTestData))]
    public async Task ReadEntriesAsync_AsynchronousStream(string fileName, string? password, string[] expectedFiles)
    {
        foreach (var maxRead in new[] { 1, 0 })
        {
            var stream = ZipTestData.OpenReadAsyncOnly(fileName, seekable: false, maxRead);
            await using var reader = ZipArchive.CreateForwardReader(stream, new ArchiveReaderOptions { Password = password }, leaveOpen: false);
            var names = new List<string>();
            while (await reader.MoveToNextEntryAsync(TestContext.Current.CancellationToken))
            {
                var entry = reader.Entry!;
                if (entry.IsDirectory)
                    continue;

                names.Add(entry.FullName);
                if (ZipTestData.IsAsynchronous(fileName))
                {
                    var content = await ZipTestData.ReadAllAsync(await entry.OpenAsync(TestContext.Current.CancellationToken), TestContext.Current.CancellationToken);
                    Assert.Equal(ZipTestData.GetExpectedHash(entry.FullName), ZipTestData.Hash(content));
                }
            }

            Assert.Equal(expectedFiles.Order(StringComparer.Ordinal), names.Order(StringComparer.Ordinal));
        }
    }

    [Theory]
    [InlineData("descriptor-python.zip")]
    [InlineData("descriptor-stored.zip")]
    [InlineData("aes256.zip")]
    [InlineData("zipcrypto-infozip.zip")]
    public async Task MoveToNextEntryAsync_CanceledRead_CanBeDoneAgain(string fileName)
    {
        // Every other read is canceled while it is pending: the reader has the same entries
        var canceled = 0;
        var reads = 0;
        var stream = ZipTestData.OpenReadAsyncOnly(fileName, seekable: false, maxRead: 50);
        stream.Reading = _ => reads++ % 2 is 0 ? Task.FromCanceled(new CancellationToken(canceled: true)) : Task.CompletedTask;

        await using var reader = ZipArchive.CreateForwardReader(stream, new ArchiveReaderOptions { Password = "password" }, leaveOpen: false);
        var names = new List<string>();
        while (true)
        {
            try
            {
                if (!await reader.MoveToNextEntryAsync(TestContext.Current.CancellationToken))
                    break;

                names.Add(reader.Entry!.FullName);
            }
            catch (OperationCanceledException)
            {
                canceled++;
            }
        }

        Assert.NotEqual(0, canceled);
        using var archive = new ZipArchive(ZipTestData.OpenRead(fileName));
        Assert.Equal(archive.Entries.Select(entry => entry.FullName), names);
    }

    [Fact]
    public async Task ReadAsync_CancelsThePendingRead()
    {
        using var cancellation = new CancellationTokenSource();
        var stream = ZipTestData.OpenReadAsyncOnly("descriptor-stored.zip", seekable: false, maxRead: 60);
        await using var reader = ZipArchive.CreateForwardReader(stream, options: null, leaveOpen: false);
        Assert.True(await reader.MoveToNextEntryAsync(TestContext.Current.CancellationToken));
        await using var content = await reader.Entry!.OpenAsync(TestContext.Current.CancellationToken);
        stream.Reading = async token =>
        {
            await cancellation.CancelAsync();
            await Task.Delay(Timeout.Infinite, token);
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await ZipTestData.ReadAllAsync(content, cancellation.Token));
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(true, 1000)]
    [InlineData(true, 0)]
    [InlineData(false, 1000)]
    public void StoredDescriptor_ContentWithSignatures(bool zeroSizes, int maxRead)
    {
        // The content is made of the letters and the bytes of the signatures, and its length puts the descriptor around the
        // end of the buffers
        var random = Ppmd7Tests.CreateRandomData(1000, seed: 3);
        byte[] alphabet = zeroSizes ? [(byte)'P', (byte)'K', 1, 2, 3, 4, 5, 6, 7, 8, 0, 0, 0] : [(byte)'P', (byte)'K'];
        foreach (var length in new[] { 0, 1, 11, 12, 28, 1000, 65_490, 65_507, 65_508, 65_536, 65_600, 200_000 })
        {
            var content = new byte[length];
            for (var i = 0; i < content.Length; i++)
            {
                content[i] = alphabet[(random[i % random.Length] + random[i / 1000]) % alphabet.Length];
            }

            var files = new Dictionary<string, byte[]>(StringComparer.Ordinal) { ["a"] = content, ["b"] = [1] };
            var data = ZipArchiveWriteTests.Write(files, new ZipCompressionOptions { CompressionMethod = ZipCompressionMethod.Stored }, seekable: false);
            using var reader = ZipArchive.CreateForwardReader(ZipTestData.CreateForwardOnlyStream(data, maxRead), options: null, leaveOpen: false);
            foreach (var (name, expected) in files)
            {
                Assert.True(reader.MoveToNextEntry());
                Assert.Equal(name, reader.Entry!.FullName);
                Assert.Equal(expected, ZipTestData.ReadAll(reader.OpenEntryStream()));
                Assert.Equal(expected.LongLength, reader.Entry.Length);
            }

            Assert.False(reader.MoveToNextEntry());
        }
    }

    [Theory]
    [InlineData(ZipCompressionMethod.Stored)]
    [InlineData(ZipCompressionMethod.Deflate)]
    public void StreamedEntries_ShareTheirBuffers(ZipCompressionMethod method)
    {
        const int Count = 1000;
        var files = Enumerable.Range(0, Count).ToDictionary(i => "file" + i, i => new byte[100], StringComparer.Ordinal);
        var data = ZipArchiveWriteTests.Write(files, new ZipCompressionOptions { CompressionMethod = method }, seekable: false);
        using var reader = ZipArchive.CreateForwardReader(ZipTestData.CreateForwardOnlyStream(data, 0), options: null, leaveOpen: false);
        var buffer = new byte[1000];
        var count = 0;
        var before = GC.GetAllocatedBytesForCurrentThread();
        while (reader.MoveToNextEntry())
        {
            using var stream = reader.OpenEntryStream();
            Assert.Equal(100, stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false));
            count++;
        }

        // A buffer of 32 KiB per entry would allocate 32 MB
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(Count, count);
        Assert.InRange(allocated, 0, 5_000_000);
    }

    [Fact]
    public void MaxEntryCount()
    {
        using (var reader = ZipArchive.CreateForwardReader(ZipTestData.OpenRead("deflate.zip"), new ArchiveReaderOptions { MaxEntryCount = 6 }, leaveOpen: false))
        {
            while (reader.MoveToNextEntry())
            {
            }
        }

        using (var reader = ZipArchive.CreateForwardReader(ZipTestData.OpenRead("deflate.zip"), new ArchiveReaderOptions { MaxEntryCount = 2 }, leaveOpen: false))
        {
            Assert.True(reader.MoveToNextEntry());
            Assert.True(reader.MoveToNextEntry());
            Assert.Throws<InvalidDataException>(() => reader.MoveToNextEntry());
        }
    }

    [Fact]
    public void StreamedEntry_SizesKnownAfterReading()
    {
        using var reader = ZipArchive.CreateForwardReader(ZipTestData.OpenRead("descriptor-python.zip"), options: null, leaveOpen: false);
        Assert.True(reader.MoveToNextEntry());
        var entry = (ZipArchiveEntry)reader.Entry!;
        Assert.Equal(-1L, entry.Length);
        Assert.Equal(-1L, entry.CompressedLength);
        Assert.Null(entry.Crc32);
        ZipTestData.ReadAll(entry.Open());
        Assert.Equal(14L, entry.Length);
        Assert.Equal(16L, entry.CompressedLength);
        Assert.Equal(0x7B55A718u, entry.Crc32);
    }

    [Fact]
    public void ReadAfterMove()
    {
        using var reader = ZipArchive.CreateForwardReader(ZipTestData.OpenRead("deflate.zip"), options: null, leaveOpen: false);
        Assert.True(reader.MoveToNextEntry());
        Assert.True(reader.MoveToNextEntry());
        var entry = reader.Entry!;
        using var stream = reader.OpenEntryStream();
        Assert.True(reader.MoveToNextEntry());
        Assert.Throws<InvalidOperationException>(() => stream.ReadByte());
        Assert.Throws<InvalidOperationException>(() => entry.Open());
    }

    [Fact]
    public void NoCurrentEntry()
    {
        using var reader = ZipArchive.CreateForwardReader(ZipTestData.OpenRead("deflate.zip"), options: null, leaveOpen: false);
        Assert.Throws<InvalidOperationException>(() => reader.OpenEntryStream());
    }

    [Theory]
    [InlineData("split-infozip.z01", "split-infozip.zip", null)]
    [InlineData("split7z.zip.001", "split7z.zip.002", "split7z.zip.003")]
    public void SplitArchive(string first, string second, string? third)
    {
        var volumes = new[] { first, second, third };
        var options = new ArchiveReaderOptions { VolumeResolver = index => index < volumes.Length && volumes[index] is { } name ? ZipTestData.CreateForwardOnlyStream(ZipTestData.ReadBytes(name), 1000) : null };
        using var reader = ZipArchive.CreateForwardReader(ZipTestData.CreateForwardOnlyStream(ZipTestData.ReadBytes(first), 1000), options, leaveOpen: false);
        var count = 0;
        while (reader.MoveToNextEntry())
        {
            count++;
            Assert.Equal(ZipTestData.GetExpectedHash(reader.Entry!.FullName), ZipTestData.Hash(ZipTestData.ReadAll(reader.OpenEntryStream())));
        }

        Assert.NotEqual(0, count);
    }

    [Theory]
    [InlineData("deflate.zip")]
    [InlineData("descriptor-python.zip")]
    [InlineData("descriptor-stored.zip")]
    [InlineData("aes-bsdtar.zip")]
    public void Truncated(string fileName)
    {
        var data = ZipTestData.ReadBytes(fileName);
        foreach (var length in new[] { 0, 3, 20, 40, 200, data.Length / 2 })
        {
            Assert.Throws<InvalidDataException>(() =>
            {
                using var reader = ZipArchive.CreateForwardReader(new MemoryStream(data, 0, length), new ArchiveReaderOptions { Password = "password" }, leaveOpen: false);
                while (reader.MoveToNextEntry())
                {
                    ZipTestData.ReadAll(reader.OpenEntryStream());
                }
            });
        }
    }

    [Fact]
    public void StreamedDeflate_TruncatedData()
    {
        // The deflate decoder of a streamed entry does not find the end of its data
        var data = ZipTestData.ReadBytes("descriptor-python.zip");
        var start = 30 + "hello.txt".Length;
        var truncated = data.AsSpan(0, start + 5).ToArray();
        using var reader = ZipArchive.CreateForwardReader(new MemoryStream(truncated), options: null, leaveOpen: false);
        Assert.True(reader.MoveToNextEntry());
        Assert.Throws<InvalidDataException>(() => ZipTestData.ReadAll(reader.OpenEntryStream()));
    }

    [Fact]
    public void WrongPassword()
    {
        using var reader = ZipArchive.CreateForwardReader(ZipTestData.OpenRead("aes-bsdtar.zip"), new ArchiveReaderOptions { Password = "wrong" }, leaveOpen: false);
        Assert.True(reader.MoveToNextEntry());
        Assert.Throws<ArchivePasswordException>(() => reader.OpenEntryStream());

        // The entry is skipped
        Assert.True(reader.MoveToNextEntry());
        Assert.Equal("lorem.txt", reader.Entry!.FullName);
    }

    [Fact]
    public void Empty()
    {
        using var reader = ZipArchive.CreateForwardReader(ZipTestData.OpenRead("empty.zip"), options: null, leaveOpen: false);
        Assert.False(reader.MoveToNextEntry());
    }

    [Fact]
    public void NotAZipArchive()
    {
        using var reader = ZipArchive.CreateForwardReader(new MemoryStream(new byte[100]), options: null, leaveOpen: false);
        Assert.Throws<InvalidDataException>(() => reader.MoveToNextEntry());
    }

    [Fact]
    public void ExtractToDirectory()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            using var reader = ZipArchive.CreateForwardReader(ZipTestData.CreateForwardOnlyStream(ZipTestData.ReadBytes("streamed-infozip.zip"), 4096), options: null, leaveOpen: false);
            reader.ExtractToDirectory(directory.FullName);
            Assert.Equal(ZipTestData.GetExpectedHash("dir/nested.txt"), ZipTestData.Hash(File.ReadAllBytes(Path.Combine(directory.FullName, "dir", "nested.txt"))));
            Assert.Equal(ZipTestData.GetExpectedHash("random.bin"), ZipTestData.Hash(File.ReadAllBytes(Path.Combine(directory.FullName, "random.bin"))));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
