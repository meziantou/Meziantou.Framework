using System.Security.Cryptography;
using static Meziantou.Framework.Compression.Tests.RarArchiveTests;

namespace Meziantou.Framework.Compression.Tests;

public sealed class RarFileTests
{
    [Theory]
    [InlineData("a.part1.rar", 1, "a.part2.rar")]
    [InlineData("a.part1.rar", 9, "a.part10.rar")]
    [InlineData("a.part01.rar", 1, "a.part02.rar")]
    [InlineData("a.part0001.rar", 3, "a.part0004.rar")]
    [InlineData("a.part9.rar", 1, "a.part10.rar")]
    [InlineData("a.part1.exe", 1, "a.part2.rar")]
    [InlineData("a.part01.exe", 2, "a.part03.rar")]
    [InlineData("A.PART1.EXE", 1, "A.PART2.RAR")]
    [InlineData("a.part1.sfx", 1, "a.part2.rar")]
    [InlineData("vol01.rar", 1, "vol02.rar")]
    [InlineData("vol99.rar", 1, "vol100.rar")]
    [InlineData("2024-vol1.rar", 1, "2024-vol2.rar")]
    [InlineData("a.part1of3.rar", 1, "a.part2of3.rar")]
    [InlineData("a.2024.part1.rar", 1, "a.2024.part2.rar")]
    [InlineData("a.rar", 1, null)]
    public void GetVolumePath_NewNaming(string fileName, int index, string? expected)
    {
        var directory = Path.GetTempPath();
        Assert.Equal(expected is null ? null : Path.Join(directory, expected), RarFile.GetVolumePath(Path.Join(directory, fileName), index, newVolumeNaming: true));
    }

    [Theory]
    [InlineData("a.rar", 1, "a.r00")]
    [InlineData("a.rar", 2, "a.r01")]
    [InlineData("a.rar", 101, "a.s00")]
    [InlineData("A.RAR", 1, "A.R00")]
    [InlineData("a.b.rar", 1, "a.b.r00")]
    [InlineData("a.exe", 1, "a.r00")]
    [InlineData("backup2024.rar", 1, "backup2024.r00")]
    public void GetVolumePath_OldNaming(string fileName, int index, string expected)
    {
        var directory = Path.GetTempPath();
        Assert.Equal(Path.Join(directory, expected), RarFile.GetVolumePath(Path.Join(directory, fileName), index, newVolumeNaming: false));
    }

    [Fact]
    public void OpenRead_NewVolumeNaming()
    {
        var expected = GetExpected("libarchive-rar5-multiarchive-solid.part01.rar");
        using var archive = RarFile.OpenRead(GetPath("libarchive-rar5-multiarchive-solid.part01.rar"));
        Assert.True(archive.IsMultiVolume);
        Assert.True(archive.IsSolid);
        Assert.Equal(4, archive.VolumeCount);
        AssertContent(expected, archive);
    }

    [Fact]
    public void OpenRead_OldVolumeNaming()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            string[] names = ["archive.rar", "archive.r00", "archive.r01", "archive.r02"];
            for (var i = 0; i < names.Length; i++)
            {
                File.Copy(GetPath($"libarchive-rar-multivolume.part000{i + 1}.rar"), Path.Combine(directory.FullName, names[i]));
            }

            var expected = GetExpected("libarchive-rar-multivolume.part0001.rar");
            using var archive = RarFile.OpenRead(Path.Combine(directory.FullName, "archive.rar"));
            Assert.Equal(4, archive.VolumeCount);
            Assert.Equal(expected.Entries.Select(entry => entry.Name), archive.Entries.Select(entry => entry.FullName));
            AssertContent(expected, archive);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void OpenRead_MissingVolume()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(directory.FullName, "archive.part01.rar");
            File.Copy(GetPath("libarchive-rar5-multiarchive-solid.part01.rar"), path);
            using var archive = RarFile.OpenRead(path);
            Assert.Equal(1, archive.VolumeCount);

            // The last entry of the volume continues in the missing volume
            Assert.Throws<InvalidDataException>(() => archive.Entries[^1].Open());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("archive.part1.exe", "archive.part2.rar", "archive.part3.rar")]
    [InlineData("vol01.rar", "vol02.rar", "vol03.rar")]
    [InlineData("archive.rar", "archive.r00", "archive.r01")]
    [InlineData("archive2024.rar", "archive2024.r00", "archive2024.r01")]
    public async Task OpenRead_VolumeNames(params string[] names)
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var volumes = CreateRar5Volumes();
            for (var i = 0; i < names.Length; i++)
            {
                await File.WriteAllBytesAsync(Path.Combine(directory.FullName, names[i]), volumes[i], XunitCancellationToken);
            }

            var path = Path.Combine(directory.FullName, names[0]);
            using (var archive = RarFile.OpenRead(path))
            {
                Assert.Equal(["a", "b", "c"], archive.Entries.Select(entry => entry.FullName));
                Assert.Equal(Convert.ToHexStringLower(SHA256.HashData([2, 3, 4])), ComputeSha256(archive.Entries[1]));
            }

            // The extraction fails before writing a file when a volume is missing
            File.Delete(Path.Combine(directory.FullName, names[1]));
            var destination = Path.Combine(directory.FullName, "output");
            Assert.Throws<InvalidDataException>(() => RarFile.ExtractToDirectory(path, destination));
            await Assert.ThrowsAsync<InvalidDataException>(() => ArchiveFile.ExtractToDirectoryAsync(path, destination, cancellationToken: XunitCancellationToken));
            Assert.Throws<InvalidDataException>(() => RarFile.ExtractToDirectory(Path.Combine(directory.FullName, names[2]), destination));
            Assert.False(Directory.Exists(destination));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void OpenRead_OldVersionVolumeNames()
    {
        // RAR 2.x numbers the volumes in the extension: the file with the next number is another archive
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            string[] names = ["backup2024.rar", "backup2024.r00", "backup2024.r01"];
            var volumes = CreateRar2Volumes();
            for (var i = 0; i < names.Length; i++)
            {
                File.WriteAllBytes(Path.Combine(directory.FullName, names[i]), volumes[i]);
            }

            File.WriteAllBytes(Path.Combine(directory.FullName, "backup2025.rar"), volumes[0]);
            using var archive = RarFile.OpenRead(Path.Combine(directory.FullName, names[0]));
            Assert.Equal(["a", "b", "c"], archive.Entries.Select(entry => entry.FullName));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void VolumeResolver()
    {
        var volumes = RarReaderTests.GetVolumePaths("libarchive-rar-multivolume.part0001.rar");
        Assert.HasCount(4, volumes);
        var resolved = new List<int>();
        var options = new ArchiveReaderOptions
        {
            VolumeResolver = index =>
            {
                resolved.Add(index);
                return index < volumes.Count ? new MemoryStream(File.ReadAllBytes(volumes[index])) : null;
            },
        };

        using var archive = new RarArchive(new MemoryStream(File.ReadAllBytes(volumes[0])), options);
        Assert.Equal([1, 2, 3], resolved);
        AssertContent(GetExpected("libarchive-rar-multivolume.part0001.rar"), archive);
    }

    [Fact]
    public void ExtractToDirectory_Example()
    {
        var archivePath = GetPath("rarfile-rar5-subdirs.rar");
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var destination = directory.FullName;

            #region RarFile_ExtractToDirectory
            RarFile.ExtractToDirectory(archivePath, destination, overwriteFiles: true);
            Assert.True(File.Exists(Path.Combine(destination, "sub/dir1/file1.txt")));
            #endregion
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("libarchive-rar5-multiarchive-solid.part01.rar")]
    [InlineData("rarfile-rar5-hpsw.rar")]
    public async Task OpenReadAsync(string fileName)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var archive = await RarFile.OpenReadAsync(GetPath(fileName), new ArchiveReaderOptions { Password = Password }, cancellationToken);
        Assert.Equal(GetExpected(fileName).Entries.Select(entry => entry.Name), archive.Entries.Select(entry => entry.FullName));
        foreach (var (entry, expected) in archive.Entries.Zip(GetExpected(fileName).Entries))
        {
            await using var content = await entry.OpenAsync(cancellationToken);
            Assert.Equal(expected.Sha256, Convert.ToHexStringLower(await SHA256.HashDataAsync(content, cancellationToken)));
        }
    }

    [Fact]
    public async Task ExtractToDirectoryAsync_MultiVolume()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            await RarFile.ExtractToDirectoryAsync(GetPath("libarchive-rar5-multiarchive-solid.part01.rar"), directory.FullName);
            foreach (var entry in GetExpected("libarchive-rar5-multiarchive-solid.part01.rar").Entries)
            {
                Assert.Equal(entry.Sha256, Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(Path.Combine(directory.FullName, entry.Name)))));
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void ExtractToDirectory_Exists_Throws()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            RarFile.ExtractToDirectory(GetPath("libarchive-rar5-stored.rar"), directory.FullName);
            Assert.Throws<IOException>(() => RarFile.ExtractToDirectory(GetPath("libarchive-rar5-stored.rar"), directory.FullName));
            RarFile.ExtractToDirectory(GetPath("libarchive-rar5-stored.rar"), directory.FullName, overwriteFiles: true);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void ExtractToDirectory_Encrypted()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            RarFile.ExtractToDirectory(GetPath("libarchive-rar5-solid-encrypted-filenames.rar"), directory.FullName, options: new ArchiveReaderOptions { Password = Password });
            foreach (var entry in GetExpected("libarchive-rar5-solid-encrypted-filenames.rar").Entries)
            {
                Assert.Equal(entry.Sha256, Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(directory.FullName, entry.Name)))));
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static void AssertContent(ExpectedArchive expected, RarArchive archive)
    {
        foreach (var expectedEntry in expected.Entries)
        {
            if (expectedEntry.Sha256 is null)
                continue;

            Assert.Equal(expectedEntry.Sha256, ComputeSha256(archive.GetEntry(expectedEntry.Name)!), expectedEntry.Name);
        }
    }
}
