#!/usr/bin/env dotnet
#:sdk Meziantou.NET.Sdk
#:property PublishAot=false
// Generates the RAR test files of tests/Meziantou.Framework.Compression.Tests/TestData/Rar with the rar command-line tool of
// RARLAB, and writes expected.json, which has what unrar reports and extracts for all the archives of the folder.
//
// - The files generated-rar4-*.rar come from rar 6.24, the last version that creates RAR 4.x archives, and the files
//   generated-rar5-*.rar from rar 7.30. The packages are downloaded from www.rarlab.com, and their hashes are checked.
// - The files generated-rar2-*.rar come from rar 2.90 for Linux, a 32-bit program for x86. The script writes a package that has
//   the program, the files to compress and the commands: run it on Linux, then copy the archives to the folder and run the
//   script again to write expected.json.
// - rar is a trial version: read its license (https://www.rarlab.com/license.htm) before you accept it. It must be bought to
//   be used for more than 40 days, so the CI does not run this script: the archives are committed.
// - Only the missing archives are created, because some of them are never the same (random salts): delete an archive, or use
//   --force, to create it again.
//
// Usage (macOS on Arm64, whose packages are pinned below):
//   dotnet run eng/compression/generate-rar-fixtures.cs -- --accept-rar-license [--force]
//   dotnet run eng/compression/generate-rar-fixtures.cs -- --accept-rar-license --rar2-package rar2.tar.gz
//
// Then, on Linux x64 (or WSL), where LIB32 is the folder of the 32-bit C library (usr/lib32 of the package libc6-i386):
//   tar -xpzf rar2.tar.gz && LIB32=/usr/lib32 sh rar2/generate.sh
using System.Buffers.Binary;
using System.Diagnostics;
using System.Formats.Tar;
using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

const string Usage = "Usage: dotnet run eng/compression/generate-rar-fixtures.cs -- --accept-rar-license [--force | --rar2-package <file.tar.gz>]";

var rar2PackageIndex = Array.IndexOf(args, "--rar2-package");
var rar2Package = rar2PackageIndex >= 0 ? args.ElementAtOrDefault(rar2PackageIndex + 1) : null;
if (rar2PackageIndex >= 0 && rar2Package is null)
{
    Console.Error.WriteLine($"The path of the package is missing. {Usage}");
    return 1;
}

if (args.FirstOrDefault(arg => arg is not ("--accept-rar-license" or "--force" or "--rar2-package") && arg != rar2Package) is { } unknown)
{
    Console.Error.WriteLine($"Unknown argument '{unknown}'. {Usage}");
    return 1;
}

if (!args.Contains("--accept-rar-license", StringComparer.Ordinal))
{
    Console.Error.WriteLine($"rar is a trial version: read https://www.rarlab.com/license.htm, then use --accept-rar-license. {Usage}");
    return 1;
}

if (!OperatingSystem.IsMacOS() || RuntimeInformation.OSArchitecture is not Architecture.Arm64)
{
    Console.Error.WriteLine("Only the packages of rar for macOS on Arm64 are pinned.");
    return 1;
}

var force = args.Contains("--force", StringComparer.Ordinal);
var root = FindRoot(Environment.CurrentDirectory) ?? FindRoot(AppContext.BaseDirectory) ?? throw new InvalidOperationException("Cannot find the root of the repository (Meziantou.Framework.slnx)");
var outputDirectory = Path.Combine(root, "tests", "Meziantou.Framework.Compression.Tests", "TestData", "Rar");
var temporaryDirectory = Directory.CreateTempSubdirectory("rar-fixtures-").FullName;
try
{
    if (rar2Package is not null)
    {
        await CreateRar2PackageAsync(Path.GetFullPath(rar2Package));
        return 0;
    }

    var rar4 = await DownloadRarAsync("rarmacos-arm-624.tar.gz", "dabe335834fb5f0fc236f03ba0d12c19fad7243cc56b980db61201ff94d84795");
    var rar5 = await DownloadRarAsync("rarmacos-arm64-730.tar.gz", "c13cb0b0c28c20c2665183641cb98e603208f4ed0bce25eadaffa757ef4c2a49");
    foreach (var fixture in GetFixtures().Where(fixture => !fixture.IsRar2))
    {
        CreateArchive(fixture, fixture.Name.StartsWith("generated-rar4-", StringComparison.Ordinal) ? rar4 : rar5);
    }

    WriteExpectations(Path.Combine(rar5, "unrar"));
}
finally
{
    Directory.Delete(temporaryDirectory, recursive: true);
}

return 0;

// The archives. "-m0" stores, "-m5" is the best compression, "-s" is solid, "-p" encrypts the content and "-hp" also the headers.
static Fixture[] GetFixtures()
{
    var text = TestContent.Text(20_000);
    return
    [
        // RAR 2.x (compression of RAR 2.0)
        new("generated-rar2-stored", folder =>
        {
            AddTree(folder, Encoding.ASCII.GetBytes("test text document\r\n"));
            folder.Rar(["-m0", "-ol", folder.Comment(string.Concat(Enumerable.Repeat("A comment of the archive. ", 5)) + "\n")], ["test.txt", "testlink", "testdir/test.txt", "testdir", "testemptydir"]);
        }),
        new("generated-rar2-owner", folder =>
        {
            // The owner and the group are in a header after each entry, and the recovery record in the last header
            folder.File("file.txt", "file\n"u8);
            folder.Directory("dir");
            folder.Rar(["-m3", "-ow", "-rr"], ["file.txt", "dir"]);
        }),
        new("generated-rar2-lz", folder =>
        {
            folder.File("text.txt", TestContent.Text(60_000));
            folder.File("table.bin", TestContent.Table(20_000));
            folder.File("random.bin", TestContent.Random(3_000));
            folder.File("code.exe", TestContent.X86Code(40_000));
            folder.Rar(["-m5"], ["text.txt", "table.bin", "random.bin", "code.exe"]);
        }),
        new("generated-rar2-solid", folder =>
        {
            folder.File("text1.txt", TestContent.Text(8_000));
            folder.File("table.bin", TestContent.Table(8_000));
            folder.File("text2.txt", TestContent.Text(9_000));
            folder.File("audio.wav", TestContent.Audio(8_000));
            folder.File("text3.txt", TestContent.Text(8_000));
            folder.Rar(["-m5", "-s", "-ds", "-mm"], ["text1.txt", "table.bin", "text2.txt", "audio.wav", "text3.txt"]);
        }),
        new("generated-rar2-multimedia", folder =>
        {
            folder.File("audio.wav", TestContent.Audio(30_000));
            folder.File("image.bmp", TestContent.Image(100, 100));
            folder.File("mixed.bin", TestContent.Mixed(60_000));
            folder.Rar(["-m3", "-mmf"], ["audio.wav", "image.bmp"]);
            folder.Rar(["-m5", "-mm"], ["mixed.bin"]);
        }),
        new("generated-rar2-large", folder =>
        {
            // More data than the dictionary, whose maximum size is 1 MB
            folder.File("large.txt", TestContent.Large(5_000_000));
            folder.Rar(["-m3", "-md1024"], ["large.txt"]);
        }),

        // RAR 4.x (compression of RAR 2.9)
        new("generated-rar4-stored", folder =>
        {
            AddTree(folder, Encoding.ASCII.GetBytes("test text document\r\n"));
            folder.Rar(["-m0", "-ol"], ["test.txt", "testlink", "testdir", "testemptydir"]);
        }),
        new("generated-rar4-lz", folder =>
        {
            AddTree(folder, text);
            folder.Rar(["-m3", "-ol", "-mct-"], ["test.txt", "testlink", "testdir", "testemptydir"]);
        }),
        new("generated-rar4-ppmd", folder =>
        {
            AddTree(folder, text);
            folder.Rar(["-m5", "-ol", "-mct+"], ["test.txt", "testlink", "testdir", "testemptydir"]);
        }),
        new("generated-rar4-ppmd-large", folder =>
        {
            // A model of 1 MB is full several times, and the repeated data and the filters use the escape codes of PPMd
            folder.File("large.txt", [.. TestContent.Text(150_000), .. TestContent.Repeated(400_000), .. TestContent.X86Code(60_000), .. TestContent.Text(20_000)]);
            folder.File("skewed.bin", TestContent.Skewed(60_000));
            folder.Rar(["-m5", "-mc16:1t+", "-mce+"], ["large.txt"]);
            folder.Rar(["-m5", "-mc4:1t+"], ["skewed.bin"]);
        }),
        new("generated-rar4-ppmd-to-lz", folder =>
        {
            // rar switches from PPMd to LZ, and back, in the same file
            folder.File("mixed.bin", [.. TestContent.Text(70_000), .. TestContent.Repeated(3_000_000), .. TestContent.X86Code(100_000), .. TestContent.Text(71_000)]);
            folder.Rar(["-m5", "-mct"], ["mixed.bin"]);
        }),
        new("generated-rar4-ppmd-solid", folder =>
        {
            // The compression changes from a file to the next one, in the same solid stream
            folder.File("text1.txt", TestContent.Text(8_000));
            folder.File("table.bin", TestContent.Table(8_000));
            folder.File("text2.txt", TestContent.Text(9_000));
            folder.File("code.exe", TestContent.X86Code(8_000));
            folder.File("text3.txt", TestContent.Text(10_000));
            folder.Rar(["-m5", "-s", "-ds", "-mct"], ["text1.txt", "table.bin", "text2.txt", "code.exe", "text3.txt"]);
        }),
        new("generated-rar4-filters", folder =>
        {
            folder.File("x86.exe", TestContent.X86Code(200_000));
            folder.File("delta.bin", TestContent.Table(30_000));
            folder.File("audio.wav", TestContent.Audio(30_000));
            folder.File("image.bmp", TestContent.Image(100, 100));
            folder.Rar(["-m3", "-mce+"], ["x86.exe"]);
            folder.Rar(["-m3", "-mc4d+"], ["delta.bin"]);
            folder.Rar(["-m3", "-mc4a+"], ["audio.wav"]);
            folder.Rar(["-m3", "-mcc+"], ["image.bmp"]);
        }),
        new("generated-rar4-large", folder =>
        {
            // Several blocks, each with its tables, and distances up to the size of the dictionary
            folder.File("large.txt", TestContent.Large(12_000_000));
            folder.Rar(["-m3", "-mct-"], ["large.txt"]);
        }),
        new("generated-rar4-solid", folder =>
        {
            folder.File("stest1.txt", TestContent.Repeated(2048));
            folder.File("stest2.txt", TestContent.Repeated(2048));
            folder.Rar(["-m3", "-s"], ["stest1.txt", "stest2.txt"]);
        }),
        new("generated-rar4-volumes", folder =>
        {
            AddTree(folder, text);
            folder.File("mixed.bin", TestContent.Mixed(60_000));
            folder.Rar(["-m5", "-ol", "-mct", "-v14000b"], ["mixed.bin", "test.txt", "testlink", "testdir", "testemptydir"]);
        }),
        new("generated-rar4-comment", folder =>
        {
            // The comment is compressed
            folder.File("file1.txt", []);
            folder.File("file2.txt", "content 2"u8);
            folder.Rar(["-m3", "-tsm", "-tsc", "-tsa", folder.Comment(string.Concat(Enumerable.Repeat("A comment of the archive. ", 5)) + "\n")], ["file1.txt", "file2.txt"]);
        }),
        new("generated-rar4-encrypted-comment", folder =>
        {
            folder.File("file1.txt", "content 1"u8);
            folder.File("file2.txt", "content 2"u8);
            folder.Rar(["-m3", "-ppassword", folder.Comment("RARcomment\n")], ["file1.txt", "file2.txt"]);
        }),
        new("generated-rar4-encrypted-headers-comment", folder =>
        {
            folder.File("file1.txt", []);
            folder.File("file2.txt", []);
            folder.Rar(["-m3", "-hppassword", folder.Comment("RARcomment\n")], ["file1.txt", "file2.txt"]);
        }),
        new("generated-rar4-encrypted-headers", folder => folder.Rar(["-m3", "-hppassword"], AddLetters(folder))),
        new("generated-rar4-encrypted", folder => AddMixedEncryption(folder)),
        new("generated-rar4-encrypted-solid", folder => folder.Rar(["-m3", "-s", "-ppassword"], AddLetters(folder))),
        new("generated-rar4-symlinks", folder =>
        {
            folder.File("data.txt", "data\n"u8);
            folder.SymbolicLink("data_link", "data.txt");
            folder.SymbolicLink("random_link", "../random123");
            folder.Rar(["-m0", "-ol"], ["data_link", "data.txt", "random_link"]);
        }),
        new("generated-rar4-versions", AddVersions),
        new("generated-rar4-unicode", folder => AddUnicodeNames(folder, "\u6F22\u5B57")),

        // RAR 5
        new("generated-rar5-stored", folder =>
        {
            folder.File("helloworld.txt", "Hello, this is a stored file\n"u8);
            folder.Rar(["-m0"], ["helloworld.txt"]);
        }),
        new("generated-rar5-compressed", folder =>
        {
            folder.File("test.bin", TestContent.Table(1200));
            folder.Rar(["-m5"], ["test.bin"]);
        }),
        new("generated-rar5-filters", folder =>
        {
            folder.File("x86.exe", TestContent.X86Code(200_000));
            folder.File("delta.bin", TestContent.Table(30_000));
            folder.Rar(["-m5", "-mce+"], ["x86.exe"]);
            folder.Rar(["-m5", "-mc4d+"], ["delta.bin"]);
        }),
        new("generated-rar5-large", folder =>
        {
            folder.File("large.txt", TestContent.Large(12_000_000));
            folder.Rar(["-m3"], ["large.txt"]);
        }),
        new("generated-rar5-blake2", folder =>
        {
            AddRepeated(folder);
            folder.File("text.txt", TestContent.Text(5_000));
            folder.Rar(["-m3", "-htb", folder.Comment("RAR5 archive - blake\n")], ["stest1.txt"]);
            folder.Rar(["-m0", "-htb", "-tsm", "-tsc", "-tsa"], ["stest2.txt"]);
            folder.Rar(["-m3", "-htb"], ["text.txt"]);
        }),
        new("generated-rar5-times", folder =>
        {
            AddRepeated(folder);
            folder.Rar(["-m3", "-tsm", "-tsc", "-tsa"], ["stest1.txt"]);
        }),
        new("generated-rar5-solid", folder => folder.Rar(["-m5", "-s", "-ds"], AddTables(folder, 4))),
        new("generated-rar5-solid-volumes", folder => folder.Rar(["-m5", "-s", "-ds", "-v5000b"], AddTables(folder, 9))),
        new("generated-rar5-encrypted", folder => AddMixedEncryption(folder)),
        new("generated-rar5-encrypted-blake2", folder =>
        {
            AddRepeated(folder);
            folder.Rar(["-m3", "-htb", "-ppassword", folder.Comment("RAR5 archive - nohdr-password-blake\n")], ["stest1.txt"]);
            folder.Rar(["-m0", "-htb", "-ppassword"], ["stest2.txt"]);
        }),
        new("generated-rar5-encrypted-headers", folder =>
        {
            AddRepeated(folder);
            folder.Rar(["-m3", "-hppassword", folder.Comment("RAR5 archive - hdr-password\n")], ["stest1.txt"]);
            folder.Rar(["-m0", "-hppassword"], ["stest2.txt"]);
        }),
        new("generated-rar5-encrypted-headers-solid", folder => folder.Rar(["-m3", "-s", "-hppassword"], AddLetters(folder))),
        new("generated-rar5-encrypted-volumes", folder =>
        {
            // Entries split between volumes, compressed and stored: only their last part has the CRC of the content
            folder.File("compressed.txt", TestContent.Text(60_000));
            folder.File("stored.bin", TestContent.Random(9_000));
            folder.File("small.txt", "small"u8);
            folder.Rar(["-m3", "-ppassword", "-v6000b"], ["compressed.txt", "stored.bin", "small.txt"]);
        }),
        new("generated-rar5-symlinks", folder =>
        {
            folder.File("file.txt", "1234\n"u8);
            folder.SymbolicLink("symlink.txt", "file.txt");
            folder.SymbolicLink("dirlink", "dir");
            folder.Directory("dir");
            folder.Rar(["-m0", "-ol"], ["file.txt", "symlink.txt", "dirlink", "dir"]);
        }),
        new("generated-rar5-hardlink", folder =>
        {
            folder.File("file.txt", "1234\n"u8);
            folder.HardLink("hardlink.txt", "file.txt");
            folder.Rar(["-m0", "-oh"], ["file.txt", "hardlink.txt"]);
        }),
        new("generated-rar5-copies", folder =>
        {
            folder.File("file.txt", "1234\n"u8);
            folder.File("copy.txt", "1234\n"u8);
            folder.Rar(["-m0", "-ds", "-oi1:1"], ["file.txt", "copy.txt"]);
        }),
        new("generated-rar5-subdirs", folder =>
        {
            folder.File("sub/dir1/file1.txt", "file1\n"u8);
            folder.File("sub/dir2/file2.txt", "file2\n"u8);
            folder.File("sub/with space/long fn.txt", "long fn\n"u8);
            folder.File("sub/\u00FC\u0235\u0129\u00F6\u1E0B\u00E8/file.txt", "file\n"u8);
            folder.Directory("sub/empty");
            folder.Rar(["-m0"], ["sub"]);
        }),
        new("generated-rar5-versions", AddVersions),
        new("generated-rar5-unicode", folder => AddUnicodeNames(folder, "\U0001D400\U0001D401\U0001D402")),
    ];

    static void AddTree(InputFolder folder, byte[] content)
    {
        folder.File("test.txt", content);
        folder.SymbolicLink("testlink", "test.txt");
        folder.File("testdir/test.txt", content);
        folder.Directory("testemptydir");
    }

    static string[] AddLetters(InputFolder folder)
    {
        string[] names = ["a.txt", "b.txt", "c.txt", "d.txt"];
        foreach (var name in names)
        {
            folder.File(name, Encoding.ASCII.GetBytes($"This is from {name}"));
        }

        return names;
    }

    static string[] AddTables(InputFolder folder, int count)
    {
        var names = Enumerable.Range(1, count).Select(i => string.Create(CultureInfo.InvariantCulture, $"test{i}.bin")).ToArray();
        for (var i = 0; i < names.Length; i++)
        {
            folder.File(names[i], [.. TestContent.Random(1500, seed: 1), .. TestContent.Random(1500, seed: (uint)i + 2), .. TestContent.Table(1096)]);
        }

        return names;
    }

    static void AddRepeated(InputFolder folder)
    {
        folder.File("stest1.txt", TestContent.Repeated(2048));
        folder.File("stest2.txt", TestContent.Repeated(2048));
    }

    // One file without password, and files with two passwords, stored and compressed
    static void AddMixedEncryption(InputFolder folder)
    {
        AddLetters(folder);
        folder.Rar(["-m3"], ["a.txt"]);
        folder.Rar(["-m3", "-ppassword"], ["b.txt"]);
        folder.Rar(["-m0", "-ppassword"], ["c.txt"]);
        folder.Rar(["-m3", "-ppassword2"], ["d.txt"]);
    }

    static void AddVersions(InputFolder folder)
    {
        for (var i = 1; i <= 3; i++)
        {
            folder.File("versioned.txt", Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{i}\n")), minutes: i);
            folder.Rar(["-m0", "-ver"], ["versioned.txt"]);
        }
    }

    // rar 6.24 for macOS truncates the characters that need two UTF-16 code units: only the RAR 5 archive has some
    static void AddUnicodeNames(InputFolder folder, string name)
    {
        string[] names =
        [
            "\u0443\u0438\u0438\u043E\u043E\u0442\u0438\u0432\u043B.txt",
            name + ".txt",
            "abcdefghijklmnopqrs\u30C6\u30B9\u30C8.txt",
            "\u8868\u3060\u3088/\u6F22\u5B57\u9577\u3044\u30D5\u30A1\u30A4\u30EB\u540Dlong-filename-in-\u6F22\u5B57.txt",
            "caf\u00E9.txt",

            // The size of its header needs 2 bytes
            new string('a', 150) + ".txt",
        ];
        foreach (var path in names)
        {
            folder.File(path, Encoding.UTF8.GetBytes(path));
        }

        folder.Rar(["-m3"], [names[0], names[1], names[2], "\u8868\u3060\u3088", names[4], names[5]]);
    }
}

void CreateArchive(Fixture fixture, string rarDirectory)
{
    var existing = Directory.GetFiles(outputDirectory, fixture.Name + ".rar").Concat(Directory.GetFiles(outputDirectory, fixture.Name + ".part*.rar")).ToArray();
    if (existing.Length > 0 && !force)
        return;

    var directory = Path.Combine(temporaryDirectory, "input", fixture.Name);
    var archives = Path.Combine(temporaryDirectory, "output", fixture.Name);
    Directory.CreateDirectory(directory);
    Directory.CreateDirectory(archives);
    fixture.Create(new InputFolder(directory, Path.Combine(archives, fixture.Name + ".rar"), Path.Combine(rarDirectory, "rar"), fixture.Name.StartsWith("generated-rar4-", StringComparison.Ordinal)));
    foreach (var path in existing)
    {
        File.Delete(path);
    }

    foreach (var path in Directory.GetFiles(archives).Order(StringComparer.Ordinal))
    {
        File.Copy(path, Path.Combine(outputDirectory, Path.GetFileName(path)));
        Console.WriteLine($"{Path.GetFileName(path)}: {new FileInfo(path).Length.ToString(CultureInfo.InvariantCulture)} bytes");
    }
}

// Creates a package that has rar 2.90, the files of the archives, and the script that creates the archives
async Task CreateRar2PackageAsync(string packagePath)
{
    var rar5 = await DownloadRarAsync("rarmacos-arm64-730.tar.gz", "c13cb0b0c28c20c2665183641cb98e603208f4ed0bce25eadaffa757ef4c2a49");
    var package = Path.Combine(temporaryDirectory, "rar2");
    Directory.CreateDirectory(package);
    var installer = Path.Combine(temporaryDirectory, "rarlnx29.sfx");
    await File.WriteAllBytesAsync(installer, await DownloadAsync("rarlnx29.sfx", "1ab8f5a075df1ef1b12b20cefdf5e4b08543c7f588fa547228884a15e179bdde"));
    InputFolder.Run(Path.Combine(rar5, "unrar"), temporaryDirectory, ["x", "-cfg-", "-y", installer, package + Path.DirectorySeparatorChar], maxExitCode: 0);

    var script = new StringBuilder();
    script.Append("""
        #!/bin/sh
        # Creates the archives in the folder "output". LIB32 is the folder of the 32-bit C library, when it is not installed.
        set -eu
        cd "$(dirname "$0")"
        root=$PWD
        export TZ=UTC
        mkdir -p output

        # The archives have the names of the owner and of the group: "root", not the ones of the current user
        rar() {
            if [ -n "${LIB32:-}" ]; then
                unshare -r "$LIB32/ld-linux.so.2" --library-path "$LIB32" "$root/rar/rar" "$@" < /dev/null
            else
                unshare -r "$root/rar/rar" "$@" < /dev/null
            fi
        }


        """.ReplaceLineEndings("\n"));
    foreach (var fixture in GetFixtures().Where(fixture => fixture.IsRar2))
    {
        var directory = Path.Combine(package, "input", fixture.Name);
        Directory.CreateDirectory(directory);
        script.Append(CultureInfo.InvariantCulture, $"cd \"$root/input/{fixture.Name}\"\nrm -f ../../output/{fixture.Name}.rar\n");
        fixture.Create(new InputFolder(directory, $"../../output/{fixture.Name}.rar", rar: null, isRar4: false, script));
    }

    await File.WriteAllTextAsync(Path.Combine(package, "generate.sh"), script.ToString());
    await using var output = File.Create(packagePath);
    await using var gzip = new GZipStream(output, CompressionLevel.Optimal);
    await TarFile.CreateFromDirectoryAsync(package, gzip, includeBaseDirectory: true);
    Console.WriteLine(packagePath);
}

// Lists each archive with "unrar lta" (the technical information of all the entries), and extracts it to hash its files
void WriteExpectations(string unrar)
{
    var archives = new SortedDictionary<string, ArchiveInfo>(StringComparer.Ordinal);
    foreach (var path in Directory.GetFiles(outputDirectory, "*.rar"))
    {
        // The first volume represents the archive
        var name = Path.GetFileName(path);
        var part = name.LastIndexOf(".part", StringComparison.Ordinal);
        if (part >= 0 && int.Parse(name[(part + 5)..^4], CultureInfo.InvariantCulture) > 1)
            continue;

        var (comment, entries) = ParseListing(InputFolder.Run(unrar, outputDirectory, ["lta", "-cfg-", "-v", "-ppassword", name], maxExitCode: 255));
        var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var password in new[] { "password", "password2" })
        {
            // The files of the other password are not extracted: unrar reports an error, and the first hash is kept
            var destination = Path.Combine(temporaryDirectory, "extracted", name, password);
            Directory.CreateDirectory(destination);
            InputFolder.Run(unrar, outputDirectory, ["x", "-cfg-", "-y", "-ver", "-ai", "-ol-", "-p" + password, name, destination + Path.DirectorySeparatorChar], maxExitCode: 255);
            foreach (var file in Directory.GetFiles(destination, "*", SearchOption.AllDirectories))
            {
                hashes.TryAdd(Path.GetRelativePath(destination, file), Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file))));
            }
        }

        foreach (var entry in entries)
        {
            if (entry["type"] is not ("File" or "Hard link" or "File reference"))
                continue;

            entry["sha256"] = hashes.TryGetValue((string)entry["name"]!, out var hash) ? hash : throw new InvalidOperationException($"unrar does not extract '{entry["name"]}' of {name}");
        }

        archives.Add(name, new ArchiveInfo(comment, entries));
    }

    var options = new JsonSerializerOptions { WriteIndented = true, IndentSize = 1, NewLine = "\n", PropertyNamingPolicy = JsonNamingPolicy.CamelCase, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true };
    File.WriteAllText(Path.Combine(outputDirectory, "expected.json"), JsonSerializer.Serialize(archives, options) + "\n");
}

static (string? Comment, List<Dictionary<string, object?>> Entries) ParseListing(string listing)
{
    string? comment = null;
    const string CommentHeader = "\nArchive comment:\n";
    var start = listing.IndexOf("\nArchive: ", StringComparison.Ordinal);
    if (start < 0)
        throw new InvalidOperationException("unrar does not list the archive: " + listing);

    if (listing.IndexOf(CommentHeader, StringComparison.Ordinal) is >= 0 and var commentStart && commentStart < start)
    {
        comment = listing[(commentStart + CommentHeader.Length)..start];
    }

    var entries = new List<Dictionary<string, object?>>();
    foreach (var block in listing[start..].Split("\n\n"))
    {
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in block.Split('\n'))
        {
            if (line.IndexOf(": ", StringComparison.Ordinal) is > 0 and var separator)
            {
                fields[line[..separator].Trim()] = line[(separator + 2)..];
            }
        }

        // The comment and the other services are not entries
        if (!fields.TryGetValue("Type", out var type) || type is "Service")
            continue;

        if (fields.GetValueOrDefault("Ratio") is "<->" or "<--")
        {
            // The next part of an entry split between volumes: the last one has the checksum of the content
            entries[^1]["crc32"] = fields.GetValueOrDefault("CRC32");
            entries[^1]["blake2"] = fields.GetValueOrDefault("BLAKE2");
            continue;
        }

        var entry = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["name"] = fields["Name"],
            ["type"] = type,
            ["size"] = long.Parse(fields.GetValueOrDefault("Size", "0"), CultureInfo.InvariantCulture),
            ["packedSize"] = long.Parse(fields.GetValueOrDefault("Packed size", "0"), CultureInfo.InvariantCulture),
            ["mtime"] = fields.GetValueOrDefault("mtime"),
            ["ctime"] = fields.GetValueOrDefault("ctime"),
            ["atime"] = fields.GetValueOrDefault("atime"),
            ["attributes"] = fields.GetValueOrDefault("Attributes"),
            ["crc32"] = fields.GetValueOrDefault("CRC32"),
            ["blake2"] = fields.GetValueOrDefault("BLAKE2"),
            ["hostOS"] = fields.GetValueOrDefault("Original OS"),
            ["compression"] = fields.GetValueOrDefault("Compression"),
            ["target"] = fields.GetValueOrDefault("Target"),
        };
        entries.Add(entry);
    }

    return (comment, entries);
}

async Task<string> DownloadRarAsync(string fileName, string sha256)
{
    var package = await DownloadAsync(fileName, sha256);
    var directory = Path.Combine(temporaryDirectory, fileName);
    Directory.CreateDirectory(directory);
    using var gzip = new GZipStream(new MemoryStream(package), CompressionMode.Decompress);
    await TarFile.ExtractToDirectoryAsync(gzip, directory, overwriteFiles: false);
    return Path.Combine(directory, "rar");
}

static async Task<byte[]> DownloadAsync(string fileName, string sha256)
{
    using var httpClient = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
    var content = await httpClient.GetByteArrayAsync(new Uri("https://www.rarlab.com/rar/" + fileName));
    var actual = Convert.ToHexStringLower(SHA256.HashData(content));
    if (actual != sha256)
        throw new InvalidOperationException($"The SHA-256 of {fileName} is {actual} instead of {sha256}");

    return content;
}

static string? FindRoot(string directory)
{
    for (var current = directory; current is not null; current = Path.GetDirectoryName(current))
    {
        if (File.Exists(Path.Combine(current, "Meziantou.Framework.slnx")))
            return current;
    }

    return null;
}

internal sealed record Fixture(string Name, Action<InputFolder> Create)
{
    public bool IsRar2 => Name.StartsWith("generated-rar2-", StringComparison.Ordinal);
}

internal sealed record ArchiveInfo(string? Comment, List<Dictionary<string, object?>> Entries);

/// <summary>The files to add to an archive, and the command that adds them.</summary>
/// <param name="directory">The folder of the files.</param>
/// <param name="archivePath">The path of the archive, relative to <paramref name="directory"/> when the commands are written to a script.</param>
/// <param name="rar">The path of rar, or <see langword="null"/> to write the commands to <paramref name="script"/>.</param>
/// <param name="isRar4">Whether the format of the archive is RAR 4.x.</param>
/// <param name="script">The shell script that runs the commands later.</param>
internal sealed class InputFolder(string directory, string archivePath, string? rar, bool isRar4, StringBuilder? script = null)
{
    private const UnixFileMode FileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
    private const UnixFileMode DirectoryMode = FileMode | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;

    private static readonly DateTime Time = new(2024, 5, 6, 7, 8, 10, DateTimeKind.Utc);

    private bool _isCreated;

    public void File(string name, ReadOnlySpan<byte> content, int minutes = 0)
    {
        var path = Path.Combine(directory, name);
        if (Path.GetDirectoryName(name) is { Length: > 0 } parent)
        {
            Directory(parent);
        }

        System.IO.File.WriteAllBytes(path, content);
        SetMode(path, FileMode);
        System.IO.File.SetLastWriteTimeUtc(path, Time.AddMinutes(minutes));
    }

    public void Directory(string name)
    {
        for (var current = name; current is { Length: > 0 }; current = Path.GetDirectoryName(current))
        {
            System.IO.Directory.CreateDirectory(Path.Combine(directory, current));
            SetMode(Path.Combine(directory, current), DirectoryMode);
        }
    }

    public void SymbolicLink(string name, string target)
    {
        var path = Path.Combine(directory, name);
        System.IO.File.CreateSymbolicLink(path, target);
        System.IO.File.SetLastWriteTimeUtc(path, Time);
    }

    public void HardLink(string name, string target) => System.IO.File.CreateHardLink(Path.Combine(directory, name), Path.Combine(directory, target));

    private static void SetMode(string path, UnixFileMode mode)
    {
        if (!OperatingSystem.IsWindows())
        {
            System.IO.File.SetUnixFileMode(path, mode);
        }
    }

    /// <summary>Writes the comment of the archive to a file, and returns the switch that adds it.</summary>
    public string Comment(string comment)
    {
        var path = rar is null ? "../" + Path.GetFileName(archivePath) + ".comment" : archivePath + ".comment";
        System.IO.File.WriteAllText(Path.Combine(directory, path), comment);
        return "-z" + path;
    }

    /// <summary>Adds files to the archive.</summary>
    public void Rar(string[] switches, string[] names)
    {
        // Adding or removing files changed the times of the directories
        foreach (var path in System.IO.Directory.GetDirectories(directory, "*", SearchOption.AllDirectories))
        {
            if (new DirectoryInfo(path).LinkTarget is null)
            {
                System.IO.Directory.SetLastWriteTimeUtc(path, Time);
            }
        }

        if (rar is null)
        {
            script!.Append(CultureInfo.InvariantCulture, $"rar a -cfg- -y {string.Join(' ', switches)} {archivePath} -- {string.Join(' ', names)}\n");
            return;
        }

        // The format is chosen when the archive is created
        string[] format = isRar4 && !_isCreated ? ["-ma4"] : [];
        Run(rar, directory, ["a", "-cfg-", "-y", .. format, .. switches, archivePath, "--", .. names], maxExitCode: 0);
        _isCreated = true;
        System.IO.File.Delete(archivePath + ".comment");
    }

    public static string Run(string fileName, string workingDirectory, string[] arguments, int maxExitCode)
    {
        var startInfo = new ProcessStartInfo(fileName, arguments)
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
        };

        // The RAR 4.x archives have local times, and the names are converted with the locale
        startInfo.Environment["TZ"] = "UTC";
        startInfo.Environment["LC_ALL"] = "en_US.UTF-8";
        using var process = Process.Start(startInfo)!;
        process.StandardInput.Close();
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode > maxExitCode)
            throw new InvalidOperationException($"{Path.GetFileName(fileName)} {string.Join(' ', arguments)} failed (exit code {process.ExitCode.ToString(CultureInfo.InvariantCulture)}): {error.Result}{output}");

        return output;
    }
}

/// <summary>The content of the files. It is the same at each run.</summary>
internal static class TestContent
{
    /// <summary>Text made of words, the first ones more frequent than the last ones.</summary>
    public static byte[] Text(int length)
    {
        var random = new Generator((uint)length);
        var words = Enumerable.Range(0, 600).Select(_ => new string([.. Enumerable.Range(0, 2 + (int)random.Next(8)).Select(_ => "etaoinshrdlucmfwypvbgkjqxz"[(int)Math.Min(random.Next(26), random.Next(26))])])).ToArray();
        var result = new StringBuilder(length + 16);
        while (result.Length < length)
        {
            result.Append(words[(int)Math.Min(random.Next(600), random.Next(600))]).Append(random.Next(12) is 0 ? ".\n" : " ");
        }

        return Encoding.ASCII.GetBytes(result.ToString(0, length));
    }

    /// <summary>Records of 16 bytes whose integers change slowly.</summary>
    public static byte[] Table(int length)
    {
        var random = new Generator(16);
        var result = new byte[length];
        for (var i = 0; i + 4 <= length; i += 4)
        {
            BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(i), (i * ((i / 4 % 4) + 3)) + (int)random.Next(7));
        }

        return result;
    }

    /// <summary>Two channels of 16-bit samples.</summary>
    public static byte[] Audio(int length)
    {
        var random = new Generator(44100);
        var result = new byte[length];
        for (var i = 0; i + 4 <= length; i += 4)
        {
            // Triangle waves: the result of the functions of Math can depend on the platform
            BinaryPrimitives.WriteInt16LittleEndian(result.AsSpan(i), (short)((Math.Abs((i % 1600) - 800) * 20) - 8000 + random.Next(40)));
            BinaryPrimitives.WriteInt16LittleEndian(result.AsSpan(i + 2), (short)((Math.Abs((i % 2300) - 1150) * 12) - 6000 + random.Next(40)));
        }

        return result;
    }

    /// <summary>A bitmap of 24 bits per pixel, with gradients.</summary>
    public static byte[] Image(int width, int height)
    {
        var random = new Generator(24);
        var stride = ((width * 3) + 3) / 4 * 4;
        var result = new byte[54 + (stride * height)];
        "BM"u8.CopyTo(result);
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(2), result.Length);
        result[10] = 54;
        result[14] = 40;
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(18), width);
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(22), height);
        result[26] = 1;
        result[28] = 24;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var offset = 54 + (y * stride) + (x * 3);
                result[offset] = (byte)(x + y + random.Next(3));
                result[offset + 1] = (byte)((x * 2) + random.Next(3));
                result[offset + 2] = (byte)((y * 2) + random.Next(3));
            }
        }

        return result;
    }

    /// <summary>Calls and jumps of x86 to a few functions, between a few sequences of other instructions.</summary>
    public static byte[] X86Code(int length)
    {
        var random = new Generator(86);
        var sequences = Enumerable.Range(0, 12).Select(i => Enumerable.Range(0, 4 + i).Select(_ => (byte)(0x50 + random.Next(8))).ToArray()).ToArray();
        var result = new byte[length];
        "MZ"u8.CopyTo(result);
        var position = 64;
        while (position + 24 < length)
        {
            var sequence = sequences[random.Next((uint)sequences.Length)];
            sequence.CopyTo(result, position);
            position += sequence.Length;

            // The displacement is relative to the next instruction
            result[position] = random.Next(4) is 0 ? (byte)0xE9 : (byte)0xE8;
            BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(position + 1), ((int)random.Next(20) * 1000) - (position + 5));
            position += 5;
        }

        return result;
    }

    /// <summary>Lines that repeat, near and far.</summary>
    public static byte[] Large(int length)
    {
        var random = new Generator((uint)length);
        var text = Text(20_000);
        var result = new byte[length];
        var position = 0;
        while (position < length)
        {
            var start = random.Next(40) is 0 ? (int)random.Next((uint)text.Length - 500) : position * 7 % 300;
            var count = Math.Min(length - position, 100 + (random.Next(200) is 0 ? 400 : 200));
            text.AsSpan(start, count).CopyTo(result.AsSpan(position));
            position += count;
        }

        return result;
    }

    /// <summary>Text, tables, code and random data, one after the other.</summary>
    public static byte[] Mixed(int length)
    {
        var part = length / 6;
        return [.. Text(part), .. Table(part), .. Random(part / 2, seed: 7), .. Text(part + 1), .. X86Code(part), .. Random(part / 2, seed: 8), .. Text(part + 2)];
    }

    public static byte[] Repeated(int length)
    {
        var result = new byte[length];
        for (var i = 0; i < length; i++)
        {
            result[i] = "0123456789abcde\n"u8[i % 16];
        }

        return result;
    }

    /// <summary>One very frequent byte, a few less frequent ones, and many rare ones, which PPMd removes from its model.</summary>
    public static byte[] Skewed(int length)
    {
        var random = new Generator(90);
        var result = new byte[length];
        for (var i = 0; i < length; i++)
        {
            result[i] = random.Next(60) switch
            {
                0 => (byte)random.Next(200),
                < 5 => (byte)('b' + random.Next(3)),
                _ => (byte)'a',
            };
        }

        return result;
    }

    public static byte[] Random(int length, uint seed = 1)
    {
        var random = new Generator(seed);
        var result = new byte[length];
        for (var i = 0; i < length; i++)
        {
            result[i] = (byte)random.Next(256);
        }

        return result;
    }

    /// <summary>The generator xorshift32.</summary>
    private sealed class Generator(uint seed)
    {
        private uint _state = (seed * 2654435761) | 1;

        public uint Next(uint max)
        {
            _state ^= _state << 13;
            _state ^= _state >> 17;
            _state ^= _state << 5;
            return (uint)(((ulong)_state * max) >> 32);
        }
    }
}
