#!/usr/bin/env dotnet
#:sdk Meziantou.NET.Sdk
// Writes the characters of the CIDs of the character collections of Adobe (Meziantou.Framework.Pdf, CidCollection), from
// the cid2code.txt files of https://github.com/adobe-type-tools/cmap-resources (BSD license).
// The commit and the digests of the files are pinned: the output only changes with this script. Run the embedded-data step
// of eng/update-all.cs afterwards.
//
// Each output file is compressed with Brotli. It has the code point of each CID from 0, or 0 when the CID has no character:
// the difference with the code point of the previous CID, zigzag-encoded (0, -1, 1, -2, ...), as a LEB128 integer.
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

const string Commit = "f5cf3bca7fdfeaceb77aa82847e974f2306c20b4";

// The glyphs that cid2code.txt gives no Unicode value to: the characters whose code has another glyph, and the half-width
// and rotated copies of the Latin letters. They win over the file, which gives U+2002 to the half-width space, for
// instance. Each item is a CID, and the characters from this CID.
var ascii = string.Concat(Enumerable.Range(0x20, 0x7F - 0x20).Select(character => (char)character));
var japaneseRoman = ascii.Replace('\\', '¥').Replace('~', '\u203E');
Collection[] collections =
[
    new("Japan1", "Adobe-Japan1-7", "5c4bc3adfecc348e67c36c8572d247b1ab3b42f281c6aedddf82bcf1db847a00",
        [
            (95, "\u203E"), (115, "†‡"), (124, "…‰"), (231, japaneseRoman), (7587, "㌢"), (7589, "㌘"), (7591, "㌃"), (7594, "㍗"), (7597, "㌣"), (7600, "㌻"), (7612, "℡"), (7626, "√⊥∠"), (7631, "∩∪"),
            (8718, "¬\\"), (8720, japaneseRoman.Replace('|', '¦')), (8950, japaneseRoman), (9444, japaneseRoman.Replace('|', '¦')),
        ]),
    new("GB1", "Adobe-GB1-6", "ed89f0b27bec2d7772ba9f2b757f0d0a6b9af34966bd9f230caf271d5dcbf2f0", [(814, ascii[1..]), (908, "āáǎàēéěèīíǐìōóǒòūúǔùǖǘǚǜüêɑḿńňǹɡ"), (7705, "‖"), (7712, "ü"), (7715, "…")]),
    new("CNS1", "Adobe-CNS1-7", "fc4bb918f90dfec5a94412cc1b83e87123878ce78af1488e9127650ccdf943be", [(98, "…"), (255, "／＼"), (13648, ascii), (17408, ascii), (17506, ascii)]),
    new("Korea1", "Adobe-Korea1-2", "593325fb20bb6b928b203ff3eb2531821069301b440814effbca9d556c2e96e8", [(99, "™⋯"), (8094, ascii[..^1] + "\u203E~\\"), (18155, ascii), (18255, ascii[..^1] + '\u203E')]),
    new("KR", "Adobe-KR-9", "4f803898bfb040f2d1d2ae589e76929b3305a4f89ce3ada53847ef18a24c1e11", []),
];

var root = FindRoot(Environment.CurrentDirectory) ?? FindRoot(AppContext.BaseDirectory) ?? throw new InvalidOperationException("Cannot find the root of the repository (Meziantou.Framework.slnx)");
var output = Path.Combine(root, "src", "Meziantou.Framework.Pdf", "Text", "CharacterCollections");
Directory.CreateDirectory(output);
using var http = new HttpClient();
await File.WriteAllBytesAsync(Path.Combine(output, "LICENSE.md"), await DownloadAsync("LICENSE.md", "742665db9c8e1bc72603c6d319ca3e90b83bd6d95202f0cd4ef11068a07a9c29"));
foreach (var collection in collections)
{
    var characters = ReadCharacters(await DownloadAsync(collection.Folder + "/cid2code.txt", collection.Sha256));
    foreach (var (cid, others) in collection.Others)
    {
        for (var i = 0; i < others.Length; i++)
        {
            characters[cid + i] = others[i];
        }
    }

    var data = Compress(characters);
    await File.WriteAllBytesAsync(Path.Combine(output, collection.Name + ".bin"), data);
    Console.WriteLine($"{collection.Name}: {characters.Count(character => character != 0)} of {characters.Length} CIDs have a character, {data.Length} bytes");
}

async Task<byte[]> DownloadAsync(string path, string sha256)
{
    var data = await http.GetByteArrayAsync(new Uri($"https://raw.githubusercontent.com/adobe-type-tools/cmap-resources/{Commit}/{path}"));
    var actual = Convert.ToHexStringLower(SHA256.HashData(data));
    return actual == sha256 ? data : throw new InvalidOperationException($"{path} has the digest {actual} instead of {sha256}");
}

// The columns of a line are the CID, then its codes in each CMap: hexadecimal values separated by commas, followed by "v"
// in the CMap of the vertical writing mode, or "*"
static int[] ReadCharacters(byte[] file)
{
    var lines = Encoding.UTF8.GetString(file).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(line => line[0] is not '#').ToArray();
    var header = lines[0].Split('\t');
    int[] utf32Columns = [.. header.Index().Where(column => column.Item.EndsWith("-UTF32", StringComparison.Ordinal)).Select(column => column.Index)];

    // The older CMaps, for the glyphs that the other ones do not use
    int[] ucs2Columns = [.. header.Index().Where(column => column.Item.Contains("-UCS2", StringComparison.Ordinal)).Select(column => column.Index)];
    var result = new int[lines.Length - 1];
    foreach (var line in lines.Skip(1))
    {
        var values = line.Split('\t');
        var best = (Rank: int.MaxValue, Character: 0);
        var columns = Array.Exists(utf32Columns, column => values[column] is not "*") ? utf32Columns : ucs2Columns;
        foreach (var code in columns.SelectMany(column => values[column].Split(',')))
        {
            if (code is "*")
                continue;

            var character = int.Parse(code.TrimEnd('v'), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            var candidate = (GetRank(character, isVertical: code[^1] is 'v'), character);
            if (candidate.CompareTo(best) < 0)
            {
                best = candidate;
            }
        }

        result[int.Parse(values[0], CultureInfo.InvariantCulture)] = best.Character;
    }

    return result;
}

// Several characters can have the same glyph: the one that a text has, which a search looks for, comes first, then the
// lowest one. A glyph of the vertical writing mode has the character that it is the vertical form of.
static int GetRank(int character, bool isVertical)
{
    var rank = character switch
    {
        >= 0x20 and <= 0x7E => 0,
        0xA0 or 0xAD => 6, // NO-BREAK SPACE, SOFT HYPHEN
        >= 0x02B0 and <= 0x036F => 4, // Modifier letters and combining marks
        (>= 0x2000 and <= 0x200F) or 0x2011 or 0x205A or 0x205D => 4, // Spaces, NON-BREAKING HYPHEN, vertical dots
        >= 0x20D0 and <= 0x20FF => 4, // Combining marks for symbols
        0x223C or 0x22EE => 4, // TILDE OPERATOR and VERTICAL ELLIPSIS, for WAVE DASH and the vertical form of the ellipsis
        0x2329 or 0x232A => 4, // Canonically equivalent to U+3008 and U+3009
        >= 0x2E80 and <= 0x2FDF => 4, // Radicals
        (>= 0x3021 and <= 0x3029) or (>= 0x3038 and <= 0x303A) => 4, // Hangzhou numerals
        0x3164 => 4, // HANGUL FILLER
        >= 0xE000 and <= 0xF8FF or >= 0xF0000 => int.MaxValue / 2, // Private use
        >= 0xF900 and <= 0xFAFF or >= 0x2F800 and <= 0x2FA1F => 4, // Compatibility ideographs
        >= 0xFE10 and <= 0xFE6F => 6, // Vertical and small forms
        >= 0xFF00 and <= 0xFFEF => 4, // Full-width and half-width forms
        _ => 2,
    };
    return isVertical ? rank + 1 : rank;
}

static byte[] Compress(int[] characters)
{
    using var result = new MemoryStream();
    using (var brotli = new BrotliStream(result, CompressionLevel.SmallestSize))
    {
        var previous = 0;
        foreach (var character in characters)
        {
            var difference = character - previous;
            previous = character;
            var value = (uint)((difference << 1) ^ (difference >> 31));
            for (; value >= 0x80; value >>= 7)
            {
                brotli.WriteByte((byte)(value | 0x80));
            }

            brotli.WriteByte((byte)value);
        }
    }

    return result.ToArray();
}

static string? FindRoot(string? directory)
{
    while (directory is not null && !File.Exists(Path.Combine(directory, "Meziantou.Framework.slnx")))
    {
        directory = Path.GetDirectoryName(directory);
    }

    return directory;
}

internal sealed record Collection(string Name, string Folder, string Sha256, (int Cid, string Characters)[] Others);
