namespace Meziantou.Framework.Tests;

public class StringSearchUtilitiesTests
{
    [Theory]
    [InlineData("", "", 0)]
    [InlineData("aa", "", 2)]
    [InlineData("", "aa", 2)]
    [InlineData("test", "Test", 1)]
    [InlineData("chien", "chienne", 2)]
    [InlineData("Cat", "Cat", 0)]
    [InlineData("Car", "Kart", 2)]
    public void Levenshtein_Tests(string word1, string word2, int expected)
    {
        Assert.Equal(expected, StringSearchUtilities.Levenshtein(word1, word2));
    }

    [Theory]
    [InlineData("", "", 0)]
    [InlineData("kitten", "sitting", 3)]
    [InlineData("abc", "abc", 0)]
    [InlineData("a", "b", 1)]
    [InlineData("élan", "elan", 1)]
    [InlineData("😀abc", "😀axc", 1)]
    public void Levenshtein_SpanOverload_Tests(string word1, string word2, int expected)
    {
        Assert.Equal(expected, StringSearchUtilities.Levenshtein(word1.AsSpan(), word2.AsSpan()));
    }

    [Theory]
    [InlineData("", "", 0, 0)]
    [InlineData("kitten", "sitting", 2, 3)]
    [InlineData("kitten", "sitting", 3, 3)]
    [InlineData("abc", "abc", 0, 0)]
    [InlineData("abcdefgh", "abc", 2, 3)]
    public void Levenshtein_Bounded_Tests(string word1, string word2, int maxDistance, int expected)
    {
        Assert.Equal(expected, StringSearchUtilities.Levenshtein(word1.AsSpan(), word2.AsSpan(), maxDistance));
    }

    [Theory]
    [InlineData(int.MaxValue)]
    [InlineData(int.MaxValue - 1)]
    [InlineData(101)]
    [InlineData(1000)]
    public void Levenshtein_Bounded_LargeMaxDistance(int maxDistance)
    {
        var word1 = new string('a', 100) + "x";
        var word2 = "y" + new string('b', 100);
        Assert.Equal(101, StringSearchUtilities.Levenshtein(word1, word2, maxDistance));
    }

    [Fact]
    public void Levenshtein_Bounded_LongWords()
    {
        var word1 = new string('a', 100) + "x";
        var word2 = "y" + new string('b', 100);
        Assert.Equal(100, StringSearchUtilities.Levenshtein(word1, word2, 99));
        Assert.Equal(101, StringSearchUtilities.Levenshtein(word1, word2, 100));
    }

    [Fact]
    public void LevenshteinBatch_Test()
    {
        var distances = StringSearchUtilities.LevenshteinBatch("kitten", ["sitting", "kitten", "mitten"]);
        Assert.Equal([3, 0, 1], distances);
    }

    [Fact]
    public void LevenshteinBatch_WithNullCandidate_Throws()
    {
        IReadOnlyList<string> candidates = ["a", null!];
        Assert.Throws<ArgumentException>(() => StringSearchUtilities.LevenshteinBatch("abc", candidates));
    }

    [Theory]
    [InlineData(0b101010u, 0b101010u, 0u)]
    [InlineData(0b010101u, 0b101010u, 6u)]
    [InlineData(0b1111u, 0b0u, 4u)]
    [InlineData(0b11111111u, 0b11110111u, 1u)]
    [InlineData(uint.MaxValue, 0u, 32u)]
    [InlineData(0x80000000u, 0u, 1u)]
    [InlineData(0x80000001u, 0x00000001u, 1u)]
    public void Hamming_Uint32Tests(uint word1, uint word2, uint expected)
    {
        Assert.Equal(expected, StringSearchUtilities.Hamming(word1, word2));
    }

    [Theory]
    [InlineData("ramer", "cases", 3)]
    public void Hamming_StringTests(string word1, string word2, int expected)
    {
        Assert.Equal(expected, StringSearchUtilities.Hamming(word1, word2));
    }

    [Fact]
    public void Hamming_Enumerable_SameLength()
    {
        Assert.Equal(1, StringSearchUtilities.Hamming(new[] { 1, 2, 3 }, new[] { 1, 2, 4 }));
        Assert.Equal(0, StringSearchUtilities.Hamming(new[] { 1, 2, 3 }, new[] { 1, 2, 3 }));
        Assert.Equal(3, StringSearchUtilities.Hamming(new[] { 1, 2, 3 }, new[] { 4, 5, 6 }));
        Assert.Equal(1, StringSearchUtilities.Hamming(Enumerable.Range(0, 3), new[] { 0, 1, 3 }));
    }

    [Fact]
    public void Hamming_Enumerable_Empty()
    {
        Assert.Equal(0, StringSearchUtilities.Hamming(Array.Empty<int>(), Array.Empty<int>()));
    }

    [Fact]
    public void Hamming_Enumerable_DifferentLength()
    {
        Assert.Throws<ArgumentException>("word2", () => StringSearchUtilities.Hamming(new[] { 1, 2 }, new[] { 1, 2, 3 }));
        Assert.Throws<ArgumentException>("word2", () => StringSearchUtilities.Hamming(new[] { 1, 2, 3 }, new[] { 1, 2 }));
        Assert.Throws<ArgumentException>("word2", () => StringSearchUtilities.Hamming(Array.Empty<int>(), new[] { 1 }));
    }

    [Fact]
    public void Soundex_Test()
    {
        var soundex = StringSearchUtilities.Soundex("", new Dictionary<char, byte>());
        Assert.Equal("0000", soundex);
    }

    [Fact]
    public void Soundex_NullArguments()
    {
        Assert.Throws<ArgumentNullException>("s", () => StringSearchUtilities.Soundex(null!, new Dictionary<char, byte>()));
        Assert.Throws<ArgumentNullException>("dic", () => StringSearchUtilities.Soundex("abc", null!));
    }

    [Theory]
    [InlineData("A200", "ABCB")]
    [InlineData("A5200", "ACB")]
    [InlineData("A5200", "ACCB")]
    [InlineData("X1255", "XDEF")]
    [InlineData("X1100", "XDG")]
    [InlineData("X15255", "XDCF")]
    [InlineData("E000", "EEEE")]
    [InlineData("A000", "A")]
    [InlineData("D255", "DF")]
    public void Soundex_ValuesWithSeveralDigits(string expected, string value)
    {
        var dic = new Dictionary<char, byte>
        {
            ['A'] = 10,
            ['B'] = 200,
            ['C'] = 5,
            ['D'] = 1,
            ['E'] = 0,
            ['F'] = 255,
            ['G'] = 100,
        };

        Assert.Equal(expected, StringSearchUtilities.Soundex(value, dic));
    }

    [Fact]
    public void Soundex_Replace()
    {
        var dic = new Dictionary<char, byte> { ['F'] = 1, ['L'] = 4, ['K'] = 2 };
        var replace = new Dictionary<string, char> { ["PH"] = 'F', ["C"] = 'K' };

        Assert.Equal("F400", StringSearchUtilities.Soundex("Philippe", dic, replace));
        Assert.Equal("K240", StringSearchUtilities.Soundex("Cacol", dic, replace));
    }

    [Theory]
    [InlineData("0000", "")]
    [InlineData("0000", "   ")]
    [InlineData("0000", "123")]
    [InlineData("0000", "!?-")]
    [InlineData("0000", " 12 Robert")]
    [InlineData("A000", "A")]
    [InlineData("R163", "1R2o3b4e5r6t")]
    [InlineData("A261", "Ashcraft")]
    [InlineData("T522", "Tymczak")]
    [InlineData("P236", "Pfister")]
    [InlineData("H555", "Honeyman")]
    [InlineData("E000", "Éa")]
    [InlineData("C000", "Çé")]
    public void SoundexEnglish_EdgeCases(string expected, string value)
    {
        Assert.Equal(expected, StringSearchUtilities.SoundexEnglish(value));
    }

    [Theory]
    [InlineData("0000", "")]
    [InlineData("0000", "   ")]
    [InlineData("0000", "123")]
    [InlineData("0000", "!?-")]
    [InlineData("A000", "A")]
    [InlineData("G663", "Gérard")]
    [InlineData("F652", "François")]
    [InlineData("M240", "Michel")]
    [InlineData("D283", "Dacosta-Fernandes")]
    [InlineData("B935", "Bvdm")]
    public void SoundexFrench_EdgeCases(string expected, string value)
    {
        Assert.Equal(expected, StringSearchUtilities.SoundexFrench(value));
    }

    [Theory]
    [InlineData("R163", "Robert")]
    [InlineData("R163", "Rupert")]
    [InlineData("R150", "Rubin")]
    [InlineData("H400", "Hello")]
    [InlineData("E460", "Euler")]
    [InlineData("E460", "Ellery")]
    [InlineData("G200", "Gauss")]
    [InlineData("G200", "Ghosh")]
    [InlineData("H416", "Hilbert")]
    [InlineData("H416", "Heilbronn")]
    [InlineData("K530", "Knuth")]
    [InlineData("K530", "Kant")]
    [InlineData("L300", "Ladd")]
    [InlineData("L300", "Lloyd")]
    [InlineData("L222", "Lukasiewicz")]
    [InlineData("L222", "Lissajous")]
    [InlineData("L222", "Lishsajwjous")]
    [InlineData("A462", "Allricht")]
    [InlineData("E166", "Eberhard")]
    [InlineData("E521", "Engebrethson")]
    [InlineData("H512", "Heimbach")]
    [InlineData("H524", "Hanselmann")]
    [InlineData("H524", "Henzelmann")]
    [InlineData("H431", "Hildebrand")]
    [InlineData("K152", "Kavanagh")]
    [InlineData("L530", " Lind, Van")]
    [InlineData("L222", "Lukaschowsky")]
    [InlineData("M235", "McDonnell")]
    [InlineData("M200", "McGee")]
    [InlineData("O165", "O'Brien")]
    [InlineData("O155", "Opnian")]
    [InlineData("O155", "Oppenheimer")]
    [InlineData("S460", "Swhgler")]
    [InlineData("R355", "Riedemanas")]
    [InlineData("Z300", "Zita")]
    [InlineData("Z325", "Zitzmeinn")]
    public void SoundexEnglish_Test(string expected, string value)
    {
        Assert.Equal(expected, StringSearchUtilities.SoundexEnglish(value));
    }

    [Theory]
    [InlineData("    ", "")]
    [InlineData("MRTN", "MARTIN")]
    [InlineData("BRNR", "BERNARD")]
    [InlineData("FR  ", "FAURE")]
    [InlineData("PRZ ", "PEREZ")]
    [InlineData("GR  ", "GROS")]
    [InlineData("CHP ", "CHAPUIS ")]
    [InlineData("BYR ", "BOYER")]
    [InlineData("KTR ", "GAUTHIER")]
    [InlineData("RY  ", "REY")]
    [InlineData("BRTL", "BARTHELEMY")]
    [InlineData("ANR ", "HENRY")]
    [InlineData("MLN ", "MOULIN")]
    [InlineData("RS  ", "ROUSSEAU")]
    [InlineData("RS  ", "YROUSSYEAU")]
    [InlineData("FLP ", "PHILIPPE")]
    [InlineData("SMT ", "SCHMITT")]
    [InlineData("NG  ", "KNIGHT")]
    [InlineData("FR  ", "PFEIFFER")]
    [InlineData("AZ  ", "ASAS")]
    public void Soundex2_Test(string expected, string value)
    {
        Assert.Equal(expected, StringSearchUtilities.Soundex2(value));
    }

    [Theory]
    [InlineData("T830", "test")]
    [InlineData("H560", "Henry")]
    [InlineData("R000", "ray")]
    [InlineData("R000", "rey")]
    [InlineData("R000", "REY")]
    [InlineData("R000", "RAY")]
    public void SoundexFrench_Test(string expected, string value)
    {
        Assert.Equal(expected, StringSearchUtilities.SoundexFrench(value));
    }

    [Theory]
    [InlineData("TSTN", "testing")]
    [InlineData("0", "The")]
    [InlineData("KK", "quick")]
    [InlineData("BRN", "brown")]
    [InlineData("FKS", "fox")]
    [InlineData("JMPT", "jumped")]
    [InlineData("OFR", "over")]
    [InlineData("LS", "lazy")]
    [InlineData("TKS", "dogs")]
    [InlineData("TMP", "dump")]
    [InlineData("XFKS", "cheveux")]
    [InlineData("SKFK", "scheveux")]
    [InlineData("SFKS", "sciveux")]
    [InlineData("SKKF", "sccuveux")]
    [InlineData("KHLN", "khalens")]
    [InlineData("SFKS", "scyveux")]
    [InlineData("BSN", "buisson")]
    [InlineData("BB", "bebe")]
    [InlineData("LXS", "lacias")]
    [InlineData("TJKS", "dijkstra")]
    [InlineData("TJKS", "djikstra")]
    [InlineData("JKST", "dgikstra")]
    [InlineData("JKST", "dgekstra")]
    [InlineData("TKKS", "dgakstra")]
    [InlineData("KST", "ghost")]
    [InlineData("0R", "through")]
    [InlineData("NM", "gnome")]
    [InlineData("KSK", "chzkou")]
    [InlineData("BLKK", "blaggyguest")]
    [InlineData("AXXX", "atiatiotch")]
    [InlineData("JKSN", "Jackson")]
    [InlineData("TKNS", "Dickens")]
    [InlineData("KK", "kck")]
    public void Metaphone_Test(string expected, string value)
    {
        Assert.Equal(expected, StringSearchUtilities.Metaphone(value));
    }

    [Theory]
    [InlineData("Case", "case")]
    [InlineData("CASE", "Case")]
    [InlineData("caSe", "cAsE")]
    [InlineData("cookie", "quick")]
    [InlineData("T", "T")]
    [InlineData("Lorenza", "Lawrence")]
    [InlineData("Aero", "Eure")]
    [MemberData(nameof(MetaphoneList))]
    public void Metaphone_Test2(string value, string otherValue)
    {
        var v1 = StringSearchUtilities.Metaphone(value);
        var v2 = StringSearchUtilities.Metaphone(otherValue);
        Assert.Equal(v1, v2);
    }

    public static IEnumerable<object[]> MetaphoneList()
    {
        foreach (var item in new[] { "Wade", "Wait", "Waite", "Wat", "Whit", "Wiatt", "Wit", "Wittie", "Witty", "Wood", "Woodie", "Woody" })
            yield return new object[] { "White", item };

        foreach (var item in new[] { "Ailbert", "Alberik", "Albert", "Alberto", "Albrecht" })
            yield return new object[] { "Albert", item };

        foreach (var item in new[] {
                "Cahra",
                "Cara",
                "Carey",
                "Cari",
                "Caria",
                "Carie",
                "Caro",
                "Carree",
                "Carri",
                "Carrie",
                "Carry",
                "Cary",
                "Cora",
                "Corey",
                "Cori",
                "Corie",
                "Correy",
                "Corri",
                "Corrie",
                "Corry",
                "Cory",
                "Gray",
                "Kara",
                "Kare",
                "Karee",
                "Kari",
                "Karia",
                "Karie",
                "Karrah",
                "Karrie",
                "Karry",
                "Kary",
                "Keri",
                "Kerri",
                "Kerrie",
                "Kerry",
                "Kira",
                "Kiri",
                "Kora",
                "Kore",
                "Kori",
                "Korie",
                "Korrie",
                "Korry", })
        {
            yield return new object[] { "Gary", item };
        }

        foreach (var item in new[] {
                 "Gena",
                 "Gene",
                 "Genia",
                 "Genna",
                 "Genni",
                 "Gennie",
                 "Genny",
                 "Giana",
                 "Gianna",
                 "Gina",
                 "Ginni",
                 "Ginnie",
                 "Ginny",
                 "Jaine",
                 "Jan",
                 "Jana",
                 "Jane",
                 "Janey",
                 "Jania",
                 "Janie",
                 "Janna",
                 "Jany",
                 "Jayne",
                 "Jean",
                 "Jeana",
                 "Jeane",
                 "Jeanie",
                 "Jeanna",
                 "Jeanne",
                 "Jeannie",
                 "Jen",
                 "Jena",
                 "Jeni",
                 "Jenn",
                 "Jenna",
                 "Jennee",
                 "Jenni",
                 "Jennie",
                 "Jenny",
                 "Jinny",
                 "Jo Ann",
                 "Jo-Ann",
                 "Jo-Anne",
                 "Joan",
                 "Joana",
                 "Joane",
                 "Joanie",
                 "Joann",
                 "Joanna",
                 "Joanne",
                 "Joeann",
                 "Johna",
                 "Johnna",
                 "Joni",
                 "Jonie",
                 "Juana",
                 "June",
                 "Junia",
                 "Junie", })
        {
            yield return new object[] { "John", item };
        }

        foreach (var item in new[] {
                "Mair",
                "Maire",
                "Mara",
                "Mareah",
                "Mari",
                "Maria",
                "Marie",
                "Mary",
                "Maura",
                "Maure",
                "Meara",
                "Merrie",
                "Merry",
                "Mira",
                "Moira",
                "Mora",
                "Moria",
                "Moyra",
                "Muire",
                "Myra",
                "Myrah", })
        {
            yield return new object[] { "Mary", item };
        }

        foreach (var item in new[] { "Pearcy", "Perris", "Piercy", "Pierz", "Pryse" })
            yield return new object[] { "Paris", item };

        foreach (var item in new[] { "Peadar", "Peder", "Pedro", "Peter", "Petr", "Peyter", "Pieter", "Pietro", "Piotr" })
            yield return new object[] { "Peter", item };

        foreach (var item in new[] { "Ray", "Rey", "Roi", "Roy", "Ruy" })
            yield return new object[] { "Ray", item };

        foreach (var item in new[] { "Siusan", "Sosanna", "Susan", "Susana", "Susann", "Susanna", "Susannah", "Susanne", "Suzann", "Suzanna", "Suzanne", "Zuzana" })
            yield return new object[] { "Susan", item };

        foreach (var item in new[] { "Rota", "Rudd", "Ryde" })
            yield return new object[] { "Wright", item };

        foreach (var item in new[] { "Celene", "Celina", "Celine", "Selena", "Selene", "Selina", "Seline", "Suellen", "Xylina" })
            yield return new object[] { "Xalan", item };
    }

    [Fact]
    public void Documentation_Levenshtein()
    {
        #region StringSearchUtilities_Levenshtein
        // The number of insertions, deletions and substitutions that turn one word into the other
        Assert.Equal(3, StringSearchUtilities.Levenshtein("kitten", "sitting"));

        // With a maximum distance, the computation stops early and returns maxDistance + 1
        Assert.Equal(2, StringSearchUtilities.Levenshtein("kitten", "sitting", maxDistance: 1));

        // Compare one word with many candidates
        var commands = new[] { "build", "test", "publish" };
        Assert.Equal([1, 4, 5], StringSearchUtilities.LevenshteinBatch("buid", commands));
        #endregion
    }

    [Fact]
    public void Documentation_Hamming()
    {
        #region StringSearchUtilities_Hamming
        // The number of positions at which two strings of the same length differ
        Assert.Equal(3, StringSearchUtilities.Hamming("karolin", "kathrin"));

        // The number of different bits of two integers
        Assert.Equal(2u, StringSearchUtilities.Hamming(0b1010u, 0b0110u));
        #endregion
    }

    [Fact]
    public void Documentation_Soundex()
    {
        #region StringSearchUtilities_Soundex
        // Names that sound alike get the same code
        Assert.Equal("R163", StringSearchUtilities.SoundexEnglish("Robert"));
        Assert.Equal("R163", StringSearchUtilities.SoundexEnglish("Rupert"));
        Assert.Equal(StringSearchUtilities.Metaphone("Smith"), StringSearchUtilities.Metaphone("Smyth"));
        #endregion
    }

    [Theory]
    [InlineData("é\uD83D")]
    [InlineData("Robert\uDE00")]
    [InlineData("\uD83DRobert")]
    public void Soundex_TextCutInAnEmoji(string value)
    {
        var expected = StringSearchUtilities.SoundexEnglish(value.Replace("\uD83D", "", StringComparison.Ordinal).Replace("\uDE00", "", StringComparison.Ordinal));
        Assert.Equal(expected, StringSearchUtilities.SoundexEnglish(value));
        Assert.NotNull(StringSearchUtilities.Soundex2(value));
    }

    [Fact]
    public void Levenshtein_AgreesWithTheReferenceAlgorithm()
    {
        var state = 42u;
        foreach (var alphabet in new[] { "ab", "abcdefghijklmnopqrstuvwxyz", "aé\u0100\u0161\u4e00\uD83D\uDE00" })
        {
            foreach (var length1 in new[] { 0, 1, 2, 63, 64, 65, 66, 127, 128, 129, 191, 192, 193, 300 })
            {
                foreach (var length2 in new[] { 0, 1, 40, 63, 64, 65, 127, 128, 129, 200, 321 })
                {
                    var word1 = CreateWord(alphabet, length1);
                    AssertLevenshtein(word1, CreateWord(alphabet, length2));

                    // A word that is close to the other one
                    var similar = new StringBuilder(word1);
                    for (var i = 0; i < length2 % 13; i++)
                    {
                        var index = (int)(Next() % (uint)(similar.Length + 1));
                        if (index < similar.Length && Next() % 2 is 0)
                        {
                            similar.Remove(index, 1);
                        }
                        else
                        {
                            similar.Insert(index, alphabet[(int)(Next() % (uint)alphabet.Length)]);
                        }
                    }

                    AssertLevenshtein(word1, similar.ToString());
                }
            }
        }

        string CreateWord(string alphabet, int length)
        {
            var result = new char[length];
            foreach (ref var c in result.AsSpan())
            {
                c = alphabet[(int)(Next() % (uint)alphabet.Length)];
            }

            return new string(result);
        }

        uint Next()
        {
            state = (state * 1_664_525u) + 1_013_904_223u;
            return state >> 8;
        }

        static void AssertLevenshtein(string word1, string word2)
        {
            var expected = GetReferenceLevenshtein(word1, word2);
            Assert.Equal(expected, StringSearchUtilities.Levenshtein(word1, word2));
            Assert.Equal(expected, StringSearchUtilities.Levenshtein(word2, word1));
            foreach (var maxDistance in new[] { 0, 1, 2, 5, 30, 63, 64, 65, 100, expected - 2, expected - 1, expected, expected + 1, int.MaxValue })
            {
                if (maxDistance < 0)
                    continue;

                var expectedWithLimit = expected > maxDistance ? maxDistance + 1 : expected;
                Assert.Equal(expectedWithLimit, StringSearchUtilities.Levenshtein(word1, word2, maxDistance));
                Assert.Equal(expectedWithLimit, StringSearchUtilities.Levenshtein(word2, word1, maxDistance));
            }
        }
    }

    private static int GetReferenceLevenshtein(string word1, string word2)
    {
        var row = Enumerable.Range(0, word2.Length + 1).ToArray();
        for (var i = 1; i <= word1.Length; i++)
        {
            var diagonal = row[0];
            row[0] = i;
            for (var j = 1; j <= word2.Length; j++)
            {
                var value = Math.Min(Math.Min(row[j], row[j - 1]) + 1, diagonal + (word1[i - 1] == word2[j - 1] ? 0 : 1));
                diagonal = row[j];
                row[j] = value;
            }
        }

        return row[^1];
    }
}
