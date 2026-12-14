#!/usr/bin/env dotnet
#:sdk Meziantou.NET.Sdk
#:package Meziantou.Prebuilt@3.11.0
// Writes the fonts the renderer of Meziantou.Framework.Pdf bundles to replace the standard fonts that a document does not
// embed: the Liberation fonts (SIL Open Font License 1.1), whose metrics are those of Arial, Times New Roman and Courier
// New, subset to the characters of the Latin encodings of PDF, and DejaVu Sans (Bitstream Vera license), subset to the
// characters of Symbol and ZapfDingbats (hb-subset), without hinting, as WOFF2 files.
// The releases are pinned by their digests: the output only changes with this script. Run the embedded-data step of
// eng/update-all.cs afterwards.
using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using Meziantou.Prebuilt;

const string Url = "https://github.com/liberationfonts/liberation-fonts/files/7261482/liberation-fonts-ttf-2.1.5.tar.gz";
const string Sha256 = "7191c669bf38899f73a2094ed00f7b800553364f90e2637010a69c0e268f25d0";

// The characters of StandardEncoding, WinAnsiEncoding, MacRomanEncoding and PDFDocEncoding (ISO 32000-2, annex D)
const string Unicodes = "20-7E,A0-17F,192,1FA-1FF,218-21B,2C6-2C7,2C9,2D8-2DD,2013-2015,2017-201E,2020-2022,2026,2030,2032-2033,2039-203A,2044,20AC,2122,2212,2215,FB01-FB02";

const string DejaVuUrl = "https://github.com/dejavu-fonts/dejavu-fonts/releases/download/version_2_37/dejavu-fonts-ttf-2.37.zip";
const string DejaVuSha256 = "7576310b219e04159d35ff61dd4a4ec4cdba4f35c00e002a136f00e96a908b0a";

// The characters of the glyphs of Symbol and ZapfDingbats (their AFM files, through the Adobe Glyph List), and those that
// replace the characters of Symbol that DejaVu Sans does not have (SymbolCharacters.GetEquivalent)
const string SymbolUnicodes =
    "20-21,23,25-26,28-29,2B-2C,2E-3F,5B,5D,5F,7B-7D,A9,AC,AE,B0-B1,B5,D7,F7,192,391-393,395-3A1,3A3-3A8," +
    "3B1-3BB,3BD-3C9,3D1-3D2,3D5-3D6,2022,2026,2032-2033,2044,20AC,2111,2118,211C,2122,2126,2135," +
    "2190-2195,21B5,21D0-21D4,2200,2202-2203,2205-2209,220B,220F,2211-2212,2217,221A,221D-221E,2220," +
    "2227-222B,2234,223C,2245,2248,2260-2261,2264-2265,2282-2284,2286-2287,2295,2297,22A5,22C5,2320-2321," +
    "239B-23AE,2460-2469,25A0,25B2,25BC,25C6,25CA,25CF,25D7,2605,260E,261B,261E,2660,2663,2665-2666," +
    "2701-2704,2706-2709,270C-2727,2729-274B,274D,274F-2752,2756,2758-275E,2761-2794,2798-27AF,27B1-27BE," +
    "27E8-27E9";

var root = FindRoot(Environment.CurrentDirectory) ?? FindRoot(AppContext.BaseDirectory) ?? throw new InvalidOperationException("Cannot find the root of the repository (Meziantou.Framework.slnx)");
var output = Path.Combine(root, "src", "Meziantou.Framework.Pdf", "Rendering", "Fonts", "Substitution");
var work = Path.Combine(Path.GetTempPath(), "pdf-substitution-fonts-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(work);
try
{
    using var http = new HttpClient();
    var archive = await DownloadAsync(http, Url, Sha256);
    var dejaVuArchive = await DownloadAsync(http, DejaVuUrl, DejaVuSha256);

    var hbSubset = await PrebuiltTools.HbSubset.GetOrDownloadAsync(CancellationToken.None);
    var woff2Compress = await PrebuiltTools.Woff2Compress.GetOrDownloadAsync(CancellationToken.None);
    Directory.CreateDirectory(output);
    using var reader = new TarReader(new GZipStream(new MemoryStream(archive), CompressionMode.Decompress));
    while (reader.GetNextEntry() is { } entry)
    {
        var name = Path.GetFileName(entry.Name);
        if (entry.DataStream is null || !(name.EndsWith(".ttf", StringComparison.Ordinal) || name == "LICENSE"))
            continue;

        if (name == "LICENSE")
        {
            entry.ExtractToFile(Path.Combine(output, "OFL.txt"), overwrite: true);
            continue;
        }

        var source = Path.Combine(work, name);
        entry.ExtractToFile(source, overwrite: true);
        WriteSubset(source, Unicodes, Path.ChangeExtension(name, ".woff2"));
    }

    using var dejaVu = new ZipArchive(new MemoryStream(dejaVuArchive));
    var dejaVuSource = Path.Combine(work, "DejaVuSans.ttf");
    GetEntry(dejaVu, "ttf/DejaVuSans.ttf").ExtractToFile(dejaVuSource);
    WriteSubset(dejaVuSource, SymbolUnicodes, "DejaVuSans-Symbols.woff2");
    GetEntry(dejaVu, "LICENSE").ExtractToFile(Path.Combine(output, "DejaVu-LICENSE.txt"), overwrite: true);

    void WriteSubset(string source, string unicodes, string fileName)
    {
        var subset = Path.Combine(work, "subset-" + Path.ChangeExtension(fileName, ".ttf"));
        Run(hbSubset, "--unicodes=" + unicodes, "--no-hinting", "--drop-tables+=GSUB,GPOS,GDEF,kern,DSIG,gasp,FFTM", "--output-file=" + subset, source);
        Run(woff2Compress, subset);
        File.Copy(Path.ChangeExtension(subset, ".woff2"), Path.Combine(output, fileName), overwrite: true);
    }
}
finally
{
    Directory.Delete(work, recursive: true);
}

return 0;

static async Task<byte[]> DownloadAsync(HttpClient http, string url, string sha256)
{
    var data = await http.GetByteArrayAsync(url);
    if (!Convert.ToHexStringLower(SHA256.HashData(data)).Equals(sha256, StringComparison.Ordinal))
        throw new InvalidOperationException("The digest of the release does not match: " + url);

    return data;
}

static ZipArchiveEntry GetEntry(ZipArchive archive, string name)
    => archive.GetEntry("dejavu-fonts-ttf-2.37/" + name) ?? throw new InvalidOperationException("The release has no file " + name);

static void Run(string fileName, params string[] arguments)
{
    using var process = Process.Start(new ProcessStartInfo(fileName, arguments) { UseShellExecute = false }) ?? throw new InvalidOperationException("Cannot start " + fileName);
    process.WaitForExit();
    if (process.ExitCode != 0)
        throw new InvalidOperationException($"{Path.GetFileName(fileName)} failed with the exit code {process.ExitCode}");
}

static string? FindRoot(string directory)
{
    for (var current = new DirectoryInfo(directory); current is not null; current = current.Parent)
    {
        if (File.Exists(Path.Combine(current.FullName, "Meziantou.Framework.slnx")))
            return current.FullName;
    }

    return null;
}
