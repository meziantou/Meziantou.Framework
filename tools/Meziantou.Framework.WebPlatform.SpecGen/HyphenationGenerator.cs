using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Meziantou.Framework;

namespace SpecGen;

/// <summary>
/// Compiles the hyphenation patterns of hyph-utf8 (https://github.com/hyphenation/tex-hyphen, the source of the dictionaries
/// of Chrome on Android, Linux and ChromeOS and of Firefox) into the dictionaries of <c>HyphenationDictionaries</c> (<c>Meziantou.Framework.Unicode.Hyphenation</c>), the automatic
/// hyphenation of <c>hyphens: auto</c> (https://drafts.csswg.org/css-text-4/#hyphenation).
/// </summary>
/// <remarks>
/// <para>
/// The patterns (<c>hyph-*.pat.txt</c>) and the exceptions (<c>hyph-*.hyp.txt</c>) of a language are compiled into a packed trie
/// (Liang's algorithm, https://tug.org/docs/liang/): the exceptions are whole-word patterns (<c>.a10s11s10o11c10i10a10t10e.</c>) whose
/// odd and even values override the values of the patterns (digits). The letters are numbered (0 is the word boundary <c>.</c>), and
/// the alphabet maps each letter and the characters whose simple lowercase mapping is a letter to its number. The letters that
/// extend the grapheme cluster before them (the combining marks, U+200C and U+200D) have the last numbers: a word is never
/// hyphenated before them.
/// </para>
/// <para>
/// Format (little-endian, not compressed, so that <c>CompiledHyphenator</c> of Meziantou.Framework.Unicode reads it in place, in the memory of the
/// assembly): a header of 16 bytes: version (u8), variant count P (u8), alphabet length A (u16), node count N (i32, at most
/// 65,535), value table length V (u16), number of the first letter that extends a grapheme cluster (u8, the letter count + 1
/// when there is none), reserved (5 bytes, 0); the code points of the alphabet (A × u16, sorted) and their
/// letters (A × u8); then, each section starting at a multiple of 4 bytes, the trie in breadth-first order, so that the
/// children of a node are consecutive and sorted by letter: the first child of each node, and N (N + 1 × u16: the children of
/// node i are the nodes firstChildren[i] to firstChildren[i + 1] - 1), the offset of the value of each node in the value
/// tables (N × u16, 0 for none), and the letter of the edge to each node (N × u8, 0 for the root); then P value tables of V
/// bytes: byte 0 is unused, then for each value, the position of its first non-zero digit, the number of digits, and the
/// digits.
/// </para>
/// <para>
/// The dictionaries whose tries are the same and whose values differ (nb and nn differ by two digits) share a resource, of
/// which they are variants: their value tables follow the trie, and a value has the same offset in each of them (its space is
/// the longest of its digits in the variants). The dictionaries whose patterns are the same share a variant.
/// </para>
/// </remarks>
internal static partial class HyphenationGenerator
{
    private const byte FormatVersion = 4;
    private const int HeaderLength = 16;

    /// <summary>
    /// The dictionaries: the name (the locale of the dictionary of Chrome, see <c>HyphenationDictionaries</c>) and the source (the language of
    /// the hyph-utf8 files). Only the patterns under a license that allows their redistribution in this library are included:
    /// the patterns available only under the GPL, the LGPL or the MPL (cs, hu, hy, lv, sr-cyrl) are not. Serbian uses the
    /// Serbo-Croatian patterns (LPPL), whose Cyrillic and Latin variants hyphenate the same words.
    /// </summary>
    private static readonly (string Name, string Source)[] Dictionaries =
    [
        ("af", "af"), ("as", "as"), ("be", "be"), ("bg", "bg"), ("bn", "bn"), ("cy", "cy"), ("da", "da"), ("de-1996", "de-1996"),
        ("de-ch-1901", "de-ch-1901"), ("el", "el-monoton"), ("en-gb", "en-gb"), ("en-us", "en-us"), ("es", "es"), ("et", "et"),
        ("eu", "eu"), ("fr", "fr"), ("ga", "ga"), ("gl", "gl"), ("gu", "gu"), ("hi", "hi"), ("hr", "hr"), ("it", "it"), ("ka", "ka"),
        ("kn", "kn"), ("la", "la"), ("lt", "lt"), ("ml", "ml"), ("mn-cyrl", "mn-cyrl"), ("mr", "mr"), ("nb", "nb"), ("nl", "nl"),
        ("nn", "nn"), ("or", "or"), ("pa", "pa"), ("pt", "pt"), ("ru", "ru"), ("sk", "sk"), ("sl", "sl"), ("sq", "sq"),
        ("sr-cyrl", "sh-cyrl"), ("sr-latn", "sh-latn"), ("sv", "sv"), ("ta", "ta"), ("te", "te"), ("tk", "tk"), ("uk", "uk"),
    ];

    public static void Generate(GeneratorContext context)
    {
        var patternsDirectory = context.SpecData("hyphenation", "hyph-utf8", "tex", "generic", "hyph-utf8", "patterns");
        var lowercaseMappings = LoadLowercaseMappings(context.SpecData("unicode", "UnicodeData.txt"));
        var projectDirectory = Path.Combine(context.Root, "src", "Meziantou.Framework.Unicode.Hyphenation");
        var outputDirectory = Path.Combine(projectDirectory, "Data");

        // The dictionaries whose trie is identical (e.g. nb and nn) share their resource, and the ones whose values are
        // identical too (e.g. bn and as) share a variant
        var resources = new List<(string Name, CompiledTrie Trie, List<byte[][]> Values)>();
        var resourceNames = new List<string>();
        var resourceVariants = new List<int>();
        var notices = new StringBuilder();
        notices.Append("The hyphenation dictionaries of this folder (*.hyph) are compiled by tools/Meziantou.Framework.WebPlatform.SpecGen (HyphenationGenerator) from the\n");
        notices.Append("hyphenation patterns of hyph-utf8 (https://github.com/hyphenation/tex-hyphen). The data has been modified: the\n");
        notices.Append("patterns and the exceptions are converted into a binary trie. The headers of the source files, with their copyright\n");
        notices.Append("and license notices, follow.\n");
        foreach (var (name, source) in Dictionaries)
        {
            var patterns = File.ReadAllText(Path.Combine(patternsDirectory, "txt", $"hyph-{source}.pat.txt"));
            var exceptionsPath = Path.Combine(patternsDirectory, "txt", $"hyph-{source}.hyp.txt");
            var exceptions = File.Exists(exceptionsPath) ? File.ReadAllText(exceptionsPath) : "";
            var (trie, values) = Compile(source, patterns, exceptions, lowercaseMappings);
            var existing = resources.FindIndex(resource => resource.Trie.Key.AsSpan().SequenceEqual(trie.Key));
            if (existing < 0)
            {
                existing = resources.Count;
                resources.Add((name, trie, []));
            }

            var variants = resources[existing].Values;
            var variant = variants.FindIndex(v => v.Length == values.Length && v.Zip(values).All(pair => pair.First.AsSpan().SequenceEqual(pair.Second)));
            if (variant < 0)
            {
                variant = variants.Count;
                variants.Add(values);
            }

            resourceNames.Add(resources[existing].Name);
            resourceVariants.Add(variant);

            notices.Append('\n').Append('=', 100).Append('\n');
            notices.Append(CultureInfo.InvariantCulture, $"{name}: hyph-{source}.tex\n");
            notices.Append('=', 100).Append('\n');
            AppendNotice(notices, Path.Combine(patternsDirectory, "tex"), $"hyph-{source}.tex", []);
        }

        foreach (var (name, trie, values) in resources)
        {
            context.WriteBinaryFile(Path.Combine(outputDirectory, name + ".hyph"), Write(trie, values));
        }

        foreach (var path in Directory.Exists(outputDirectory) ? Directory.GetFiles(outputDirectory, "*.hyph") : [])
        {
            if (!resources.Exists(resource => resource.Name == Path.GetFileNameWithoutExtension(path)))
            {
                context.DeleteFile(path);
            }
        }

        context.WriteFile(Path.Combine(outputDirectory, "LICENSES.txt"), notices.ToString());

        var writer = new CodeWriter("tests/Meziantou.Framework.WebPlatform.SpecData/hyphenation (hyph-utf8)");
        writer.Line("namespace Meziantou.Framework;").Line();
        using (writer.Block("public static partial class HyphenationDictionaries"))
        {
            writer.Summary("The names of the dictionaries: the locales of the dictionaries of Chrome (lowercase).");
            writer.Line("private static readonly string[] DictionaryNames = [" + string.Join(", ", Dictionaries.Select(d => CodeWriter.Literal(d.Name))) + "];");
            writer.Line();
            writer.Summary("The embedded resource of each dictionary of <see cref=\"DictionaryNames\"/> (<c>Data/&lt;name&gt;.hyph</c>): the dictionaries with the same trie share it.");
            writer.Line("private static readonly string[] DictionaryResources = [" + string.Join(", ", resourceNames.Select(CodeWriter.Literal)) + "];");
            writer.Line();
            writer.Summary("The value table of each dictionary of <see cref=\"DictionaryNames\"/> in its resource: the dictionaries with the same patterns share it.");
            writer.Line("private static readonly byte[] DictionaryVariants = [" + string.Join(", ", resourceVariants) + "];");
        }

        context.WriteFile(Path.Combine(projectDirectory, "HyphenationDictionaries.Dictionaries.g.cs"), writer.ToString());
    }

    /// <summary>
    /// Writes the header of a source file (its first comment, with its copyright and license notices), then the headers of the
    /// files it includes: hyph-nb.tex and hyph-nn.tex have no pattern, they include the ones of hyph-no.tex.
    /// </summary>
    private static void AppendNotice(StringBuilder notices, string directory, string fileName, HashSet<string> readFiles)
    {
        if (!readFiles.Add(fileName))
            return;

        var path = Path.Combine(directory, fileName);
        if (!File.Exists(path))
            throw new InvalidOperationException($"The notice of {fileName} cannot be read: add the file to the hyphenation source of sources.json and versions.json");

        var lines = File.ReadAllLines(path);
        var header = lines.TakeWhile(line => line.StartsWith('%', StringComparison.Ordinal)).ToArray();
        if (!header.Any(line => line.Contains("copyright", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"{fileName} does not start with a copyright notice");

        foreach (var line in header)
        {
            notices.Append(line.TrimEnd()).Append('\n');
        }

        foreach (var line in lines)
        {
            // What follows an unescaped % is a comment
            foreach (Match match in InputRegex().Matches(CommentRegex().Replace(line, "")))
            {
                var includedFile = match.Groups["file"].Value;
                if (!Path.HasExtension(includedFile))
                {
                    includedFile += ".tex";
                }

                notices.Append(CultureInfo.InvariantCulture, $"\n{new string('-', 100)}\n{includedFile}, included by {fileName}\n{new string('-', 100)}\n");
                AppendNotice(notices, directory, includedFile, readFiles);
            }
        }
    }

    [GeneratedRegex(@"\\input\s*(\{\s*(?<file>[^\s{}]+)\s*\}|(?<file>[^\s{}]+))", RegexOptions.ExplicitCapture | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex InputRegex();

    [GeneratedRegex(@"(?<!\\)%.*$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex CommentRegex();

    /// <summary>Writes a resource: the trie, and the value table of each variant.</summary>
    private static byte[] Write(CompiledTrie trie, List<byte[][]> variants)
    {
        // A value has the same offset in each table, so that the offsets of the nodes are shared
        var valueCount = variants[0].Length;
        var valueOffsets = new int[valueCount + 1];
        var poolLength = 1;
        for (var id = 1; id <= valueCount; id++)
        {
            valueOffsets[id] = poolLength;
            poolLength += variants.Max(values => values[id - 1].Length);
        }

        var nodeCount = trie.ChildCounts.Length;
        if (poolLength > ushort.MaxValue || nodeCount > ushort.MaxValue)
            throw new InvalidOperationException("The hyphenation dictionary does not fit the format");

        var output = new MemoryStream();
        using var writer = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true);
        writer.Write(FormatVersion);
        writer.Write(checked((byte)variants.Count));
        writer.Write(checked((ushort)trie.Alphabet.Length));
        writer.Write(nodeCount);
        writer.Write((ushort)poolLength);
        writer.Write(trie.FirstExtendingLetter);
        writer.Write(new byte[HeaderLength - 11]);
        foreach (var c in trie.Alphabet)
        {
            writer.Write((ushort)c);
        }

        writer.Write(trie.Letters);
        Align();
        var next = 1;
        for (var i = 0; i < nodeCount; i++)
        {
            writer.Write((ushort)next);
            next += trie.ChildCounts[i];
        }

        writer.Write((ushort)next);
        Align();
        foreach (var id in trie.ValueIds)
        {
            writer.Write((ushort)valueOffsets[id]);
        }

        Align();
        writer.Write(trie.EdgeLetters);
        Align();
        foreach (var values in variants)
        {
            var pool = new byte[poolLength];
            for (var id = 1; id <= valueCount; id++)
            {
                values[id - 1].CopyTo(pool, valueOffsets[id]);
            }

            writer.Write(pool);
        }

        writer.Flush();
        return output.ToArray();

        void Align()
        {
            writer.Flush();
            while (output.Length % 4 != 0)
            {
                output.WriteByte(0);
            }
        }
    }

    /// <summary>
    /// The trie of a language: the code points of the alphabet and their letters, the first letter that extends a grapheme
    /// cluster (all the letters after it do too), and in breadth-first order, the child count,
    /// the letter of the edge and the value (1 to D, 0 for none) of each node.
    /// </summary>
    private sealed record CompiledTrie(char[] Alphabet, byte[] Letters, byte FirstExtendingLetter, byte[] ChildCounts, byte[] EdgeLetters, ushort[] ValueIds)
    {
        /// <summary>The trie as bytes, to find the languages whose tries are the same.</summary>
        public byte[] Key { get; } = [.. Alphabet.SelectMany(c => (byte[])[(byte)c, (byte)(c >> 8)]), .. Letters, FirstExtendingLetter, .. ChildCounts, .. EdgeLetters, .. ValueIds.SelectMany(id => (byte[])[(byte)id, (byte)(id >> 8)])];
    }

    /// <summary>The simple lowercase mappings of the BMP (field 13 of UnicodeData.txt), used to match the uppercase letters.</summary>
    private static Dictionary<char, char> LoadLowercaseMappings(string path)
    {
        var mappings = new Dictionary<char, char>();
        foreach (var line in File.ReadLines(path))
        {
            var fields = line.Split(';');
            if (fields.Length < 14 || fields[13].Length == 0)
                continue;

            var codePoint = int.Parse(fields[0], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            var lowercase = int.Parse(fields[13], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            if (codePoint <= 0xFFFF && lowercase <= 0xFFFF)
            {
                mappings[(char)codePoint] = (char)lowercase;
            }
        }

        return mappings;
    }

    /// <summary>
    /// Determines whether a letter extends the grapheme cluster before it (the rules GB9 and GB9a of UAX #29), or is a combining
    /// mark: there is no hyphenation opportunity before it.
    /// </summary>
    private static bool ExtendsGraphemeCluster(char c)
        => UnicodeProperties.GetGraphemeClusterBreak(c) is UnicodeGraphemeClusterBreak.Extend or UnicodeGraphemeClusterBreak.ZWJ or UnicodeGraphemeClusterBreak.SpacingMark
            || UnicodeProperties.GetGeneralCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark;

    private sealed class TrieNode
    {
        public SortedDictionary<byte, TrieNode> Children { get; } = [];

        public byte[]? Values { get; set; }
    }

    /// <summary>
    /// Compiles the patterns of a language: the trie, and the values (for each value, the position of its first non-zero digit,
    /// the number of digits, and the digits).
    /// </summary>
    private static (CompiledTrie Trie, byte[][] Values) Compile(string source, string patternsText, string exceptionsText, Dictionary<char, char> lowercaseMappings)
    {
        // The letters of each pattern (with the word boundaries ".") and its values: values[i] is the digit before letter i
        var entries = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var pattern in patternsText.Split((char[])[' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var letters = new StringBuilder();
            var values = new List<byte> { 0 };
            foreach (var c in pattern)
            {
                if (char.IsAsciiDigit(c))
                {
                    values[^1] = (byte)(c - '0');
                }
                else
                {
                    letters.Append(c);
                    values.Add(0);
                }
            }

            Add(letters.ToString(), [.. values]);
        }

        // https://tug.org/TUGboat/tb09-1/tb20liang.pdf: the exceptions override the patterns. A whole-word pattern whose values are
        // 11 (a hyphen) and 10 (no hyphen) between its letters wins over the patterns, whose values are digits.
        var exceptions = exceptionsText.Split((char[])[' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);

        foreach (var exception in exceptions)
        {
            var word = exception.Replace("-", "", StringComparison.Ordinal);
            var values = new byte[word.Length + 3];
            var index = 0;
            for (var i = 0; i < exception.Length; i++)
            {
                if (exception[i] == '-')
                    continue;

                if (index > 0)
                {
                    values[index + 1] = exception[i - 1] == '-' ? (byte)11 : (byte)10;
                }

                index++;
            }

            Add("." + word + ".", values);
        }

        // The alphabet: the letters of the patterns (the boundary "." is 0), and the characters whose lowercase is a letter
        var letterSet = new SortedSet<char>();
        foreach (var letters in entries.Keys)
        {
            foreach (var c in letters)
            {
                if (char.IsSurrogate(c))
                    throw new InvalidOperationException($"hyph-{source}: the patterns have characters outside of the BMP");

                if (c != '.')
                {
                    letterSet.Add(c);
                }
            }
        }

        if (letterSet.Count > 254)
            throw new InvalidOperationException($"hyph-{source}: too many letters ({letterSet.Count})");

        // The letters that extend a grapheme cluster are numbered last, so that a comparison tells whether a letter is one
        var codes = new Dictionary<char, byte> { ['.'] = 0 };
        foreach (var c in letterSet.OrderBy(ExtendsGraphemeCluster).ThenBy(c => c))
        {
            codes[c] = (byte)codes.Count;
        }

        var firstExtendingLetter = checked((byte)(1 + letterSet.Count(c => !ExtendsGraphemeCluster(c))));

        var alphabet = new SortedDictionary<char, byte>();
        foreach (var c in letterSet)
        {
            alphabet[c] = codes[c];
        }

        foreach (var (c, lowercase) in lowercaseMappings)
        {
            if (!letterSet.Contains(c) && codes.TryGetValue(lowercase, out var code) && lowercase != '.')
            {
                if (ExtendsGraphemeCluster(c) != ExtendsGraphemeCluster(lowercase))
                    throw new InvalidOperationException($"hyph-{source}: only one of U+{(int)c:X4} and its lowercase mapping extends a grapheme cluster");

                alphabet[c] = code;
            }
        }

        // The trie, numbered in breadth-first order
        var root = new TrieNode();
        foreach (var (letters, values) in entries)
        {
            var node = root;
            foreach (var c in letters)
            {
                var code = codes[c];
                if (!node.Children.TryGetValue(code, out var child))
                {
                    child = new TrieNode();
                    node.Children.Add(code, child);
                }

                node = child;
            }

            node.Values = values;
        }

        var nodes = new List<(TrieNode Node, byte Code)> { (root, 0) };
        for (var i = 0; i < nodes.Count; i++)
        {
            foreach (var (code, child) in nodes[i].Node.Children)
            {
                nodes.Add((child, code));
            }
        }

        // The values, without the zeros before and after the digits, shared by the nodes and numbered in the order of their
        // first use
        var pool = new List<byte[]>();
        var ids = new Dictionary<string, int>(StringComparer.Ordinal);
        var valueIds = new ushort[nodes.Count];
        for (var i = 0; i < nodes.Count; i++)
        {
            if (nodes[i].Node.Values is not { } values)
                continue;

            var first = Array.FindIndex(values, v => v != 0);
            if (first < 0)
                continue;

            var last = Array.FindLastIndex(values, v => v != 0);
            var digits = values.AsSpan(first, last - first + 1).ToArray();
            var key = first + ":" + Convert.ToHexString(digits);
            if (!ids.TryGetValue(key, out var id))
            {
                id = ids.Count + 1;
                ids.Add(key, id);
                pool.Add([(byte)first, (byte)digits.Length, .. digits]);
            }

            valueIds[i] = checked((ushort)id);
        }

        var trie = new CompiledTrie([.. alphabet.Keys], [.. alphabet.Values], firstExtendingLetter, [.. nodes.Select(node => checked((byte)node.Node.Children.Count))], [.. nodes.Select(node => node.Code)], valueIds);
        return (trie, [.. pool]);

        void Add(string letters, byte[] values)
        {
            if (entries.TryGetValue(letters, out var existing))
            {
                for (var i = 0; i < values.Length; i++)
                {
                    existing[i] = Math.Max(existing[i], values[i]);
                }
            }
            else
            {
                entries.Add(letters, values);
            }
        }
    }
}
