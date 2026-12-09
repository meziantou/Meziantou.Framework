using System.Globalization;
using System.Text;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;

namespace Meziantou.Framework.Benchmarks;

[MemoryDiagnoser]
[CategoriesColumn]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory, BenchmarkLogicalGroupRule.ByParams)]
public class SoundexBenchmarks
{
    [Params("Robert", "Lukasiewicz", "François", "Dacosta-Fernandes")]
    public string Word { get; set; } = "";

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("English")]
    public string English_Original() => OriginalSoundex.SoundexEnglish(Word);

    [Benchmark]
    [BenchmarkCategory("English")]
    public string English() => StringSearchUtilities.SoundexEnglish(Word);

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("French")]
    public string French_Original() => OriginalSoundex.SoundexFrench(Word);

    [Benchmark]
    [BenchmarkCategory("French")]
    public string French() => StringSearchUtilities.SoundexFrench(Word);

    /// <summary>The implementation before the dictionaries were cached and the code was built in a stack buffer.</summary>
    private static class OriginalSoundex
    {
        public static string SoundexEnglish(string s)
        {
            var dic = new Dictionary<char, byte>
            {
                {'B', 1}, {'F', 1}, {'P', 1}, {'V', 1},
                {'C', 2}, {'G', 2}, {'J', 2}, {'K', 2}, {'Q', 2}, {'S', 2}, {'X', 2}, {'Z', 2},
                {'D', 3}, {'T', 3},
                {'L', 4},
                {'M', 5}, {'N', 5},
                {'R', 6},
            };

            return Soundex(s, dic);
        }

        public static string SoundexFrench(string s)
        {
            var dic = new Dictionary<char, byte>
            {
                {'B', 1}, {'P', 1},
                {'C', 2}, {'K', 2}, {'Q', 2},
                {'D', 3}, {'T', 3},
                {'L', 4},
                {'M', 5}, {'N', 5},
                {'R', 6},
                {'G', 7}, {'J', 7},
                {'S', 8}, {'X', 8}, {'Z', 8},
                {'F', 9}, {'V', 9},
            };

            return Soundex(s, dic);
        }

#pragma warning disable CA1859 // Same parameter type as the library, so the lookups are interface calls in both implementations
        private static string Soundex(string s, IReadOnlyDictionary<char, byte> dic)
#pragma warning restore CA1859
        {
            s = SoundexStringPrep(s);
            if (s.Length is 0)
            {
                return "0000";
            }

            var sb = s[0].ToString(CultureInfo.InvariantCulture);

            var oldPos = true;
            if (!dic.TryGetValue(s[0], out var oldCode))
            {
                oldCode = 0;
            }

            var i = 1;
            while (sb.Length < 4 && i < s.Length)
            {
                if (dic.TryGetValue(s[i], out var value))
                {
                    if (value > 0)
                    {
                        if (value != oldCode)
                        {
                            sb += value;
                            oldPos = true;
                        }
                        else
                        {
                            if (!oldPos)
                            {
                                sb += value;
                                oldPos = true;
                            }
                        }
                    }
                }
                else
                {
                    oldPos = oldPos && (s[i] == 'H' || s[i] == 'W');
                }

                if (value > 0)
                {
                    oldCode = value;
                }

                i++;
            }

            while (sb.Length < 4)
            {
                sb += '0';
            }

            return sb;
        }

        private static string SoundexStringPrep(string s)
        {
            var sb = new StringBuilder();
            foreach (var t in s.TrimStart().ToUpperInvariant().RemoveDiacritics())
            {
                if (char.IsWhiteSpace(t))
                    break;

                if (char.IsLetter(t))
                {
                    sb.Append(t);
                }
            }

            if (sb.Length is 0)
                return "";

            return sb.ToString();
        }
    }
}
