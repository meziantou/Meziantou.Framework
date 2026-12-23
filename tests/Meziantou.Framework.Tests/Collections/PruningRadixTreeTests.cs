using Meziantou.Framework.Collections;

namespace Meziantou.Framework.Tests.Collections;

public sealed class PruningRadixTreeTests
{
    [Fact]
    public void PruningRadixTree_GetTopTermsByPrefix_Example()
    {
        #region PruningRadixTree_GetTopTermsByPrefix
        var tree = new PruningRadixTree();
        tree.Add("car", 10);
        tree.Add("cart", 5);
        tree.Add("cat", 7);

        var suggestions = tree.GetTopTermsByPrefix("ca", topK: 2, out _);
        Assert.Equal([KeyValuePair.Create("car", 10L), KeyValuePair.Create("cat", 7L)], suggestions);
        #endregion
    }

    [Fact]
    public void AddAggregatesFrequency()
    {
        var tree = new PruningRadixTree();

        tree.Add("car", 10);
        tree.Add("car", 4);

        Assert.True(tree.TryGetValue("car", out var frequency));
        Assert.Equal(14, frequency);
        Assert.Equal(1, tree.Count);
    }

    [Fact]
    public void AddRangeBuildsTreeAndAggregatesDuplicates()
    {
        var tree = new PruningRadixTree();
        tree.AddRange(
        [
            KeyValuePair.Create("car", 10L),
            KeyValuePair.Create("cat", 5L),
            KeyValuePair.Create("car", 2L),
            KeyValuePair.Create("", 3L),
        ]);

        Assert.Equal(3, tree.Count);
        Assert.True(tree.TryGetValue("car", out var carFrequency));
        Assert.Equal(12, carFrequency);
        Assert.True(tree.TryGetValue("", out var emptyFrequency));
        Assert.Equal(3, emptyFrequency);
    }

    [Fact]
    public void AddRangeMergesWithExistingTerms()
    {
        var tree = new PruningRadixTree();
        tree.Add("car", 2);
        tree.Add("dog", 1);

        tree.AddRange(
        [
            KeyValuePair.Create("car", 3L),
            KeyValuePair.Create("cart", 5L),
            KeyValuePair.Create("dog", 4L),
        ]);

        Assert.Equal(3, tree.Count);
        Assert.True(tree.TryGetValue("car", out var carFrequency));
        Assert.Equal(5, carFrequency);
        Assert.True(tree.TryGetValue("dog", out var dogFrequency));
        Assert.Equal(5, dogFrequency);
        Assert.True(tree.TryGetValue("cart", out var cartFrequency));
        Assert.Equal(5, cartFrequency);
    }

    [Fact]
    public void AddRangeThrowsForInvalidFrequency()
    {
        var tree = new PruningRadixTree();

        Assert.Throws<ArgumentOutOfRangeException>(() => tree.AddRange([KeyValuePair.Create("car", 0L)]));
    }

    [Fact]
    public void AddRangeThrowsForNullKey()
    {
        var tree = new PruningRadixTree();

        Assert.Throws<ArgumentException>(() => tree.AddRange([new KeyValuePair<string, long>(null!, 1)]));
    }

    [Fact]
    public void GetTopTermsByPrefixReturnsRankedResults()
    {
        var tree = new PruningRadixTree();
        tree.Add("car", 10);
        tree.Add("cart", 12);
        tree.Add("cat", 12);
        tree.Add("dog", 100);

        var results = tree.GetTopTermsByPrefix("ca", topK: 3, out var prefixFrequency).ToArray();

        Assert.Equal(0, prefixFrequency);
        Assert.Equal(["cart", "cat", "car"], results.Select(result => result.Key).ToArray());
        Assert.Equal([12, 12, 10], results.Select(result => result.Value).ToArray());
    }

    [Fact]
    public void GetTopTermsByPrefixSetsPrefixFrequency()
    {
        var tree = new PruningRadixTree();
        tree.Add("ca", 2);
        tree.Add("car", 10);
        tree.Add("cat", 7);

        var results = tree.GetTopTermsByPrefix("ca", topK: 2, out var prefixFrequency);

        Assert.Equal(2, prefixFrequency);
        Assert.Equal(["car", "cat"], results.Select(result => result.Key).ToArray());
    }

    [Fact]
    public void GetTopTermsByPrefixInsideEdgeReturnsChildren()
    {
        var tree = new PruningRadixTree();
        tree.Add("cart", 5);
        tree.Add("carpet", 7);

        var results = tree.GetTopTermsByPrefix("ca", topK: 10, out _)
            .OrderByDescending(result => result.Value)
            .ThenBy(result => result.Key, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(["carpet", "cart"], results.Select(result => result.Key).ToArray());
    }

    [Fact]
    public void PruningAndNonPruningReturnSameTopResults()
    {
        var tree = new PruningRadixTree();
        tree.Add("apple", 30);
        tree.Add("app", 40);
        tree.Add("application", 10);
        tree.Add("appetite", 25);
        tree.Add("apply", 35);
        tree.Add("apricot", 22);

        var withPruning = tree.GetTopTermsByPrefix("app", topK: 3, out var prefixFrequencyPruning, pruning: true).ToArray();
        var withoutPruning = tree.GetTopTermsByPrefix("app", topK: 3, out var prefixFrequencyNoPruning, pruning: false).ToArray();

        Assert.Equal(prefixFrequencyNoPruning, prefixFrequencyPruning);
        Assert.Equal(withoutPruning, withPruning);
    }

    [Fact]
    public void RemoveCompactsTreeAndPreservesOtherTerms()
    {
        var tree = new PruningRadixTree();
        tree.Add("test", 10);
        tree.Add("team", 8);
        tree.Add("te", 5);

        Assert.True(tree.Remove("team"));
        Assert.False(tree.TryGetValue("team", out _));
        Assert.True(tree.TryGetValue("test", out var testFrequency));
        Assert.Equal(10, testFrequency);
        Assert.True(tree.TryGetValue("te", out var teFrequency));
        Assert.Equal(5, teFrequency);
        Assert.Equal(2, tree.Count);
    }

    [Fact]
    public void CaseSensitiveStoresDistinctTerms()
    {
        var tree = new PruningRadixTree();
        tree.Add("Hello", 1);
        tree.Add("hello", 3);
        tree.Add("Heaven", 2);

        Assert.True(tree.TryGetValue("Hello", out var helloFrequency));
        Assert.Equal(1, helloFrequency);
        Assert.True(tree.TryGetValue("hello", out var lowerHelloFrequency));
        Assert.Equal(3, lowerHelloFrequency);
        Assert.False(tree.TryGetValue("HELLO", out _));

        var results = tree.GetTopTermsByPrefix("he", topK: 2, out _).ToArray();
        Assert.Equal(["hello"], results.Select(result => result.Key).ToArray());
        Assert.Equal([3], results.Select(result => result.Value).ToArray());
    }

    [Fact]
    public void SpanOverloadsWork()
    {
        var tree = new PruningRadixTree();
        tree.Add("car", 4);
        tree.Add("cart", 9);

        Assert.True(tree.TryGetValue("car".AsSpan(), out var carFrequency));
        Assert.Equal(4, carFrequency);
        Assert.True(tree.ContainsKey("cart".AsSpan()));
        Assert.True(tree.Remove("car".AsSpan()));
        Assert.False(tree.ContainsKey("car".AsSpan()));

        var results = tree.GetTopTermsByPrefix("ca".AsSpan(), topK: 5, out var prefixFrequency).ToArray();
        Assert.Equal(0, prefixFrequency);
        Assert.Equal(["cart"], results.Select(result => result.Key).ToArray());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic test data")]
    public void RandomOperations_MatchesReference(int seed)
    {
        var random = new Random(seed);
        var tree = new PruningRadixTree();
        var expected = new Dictionary<string, long>(StringComparer.Ordinal);
        for (var i = 0; i < 3000; i++)
        {
            var term = CreateRandomTerm(random);
            switch (random.Next(4))
            {
                case 0:
                    Assert.Equal(expected.Remove(term), tree.Remove(term));
                    break;

                case 1:
                    // Small batch: the terms are added one by one
                    var batch = Enumerable.Range(0, random.Next(1, 4)).Select(_ => KeyValuePair.Create(CreateRandomTerm(random), (long)random.Next(1, 100))).ToArray();
                    tree.AddRange(batch);
                    foreach (var item in batch)
                    {
                        expected[item.Key] = expected.GetValueOrDefault(item.Key) + item.Value;
                    }

                    break;

                default:
                    var frequency = random.Next(1, 100);
                    tree.Add(term, frequency);
                    expected[term] = expected.GetValueOrDefault(term) + frequency;
                    break;
            }

            Assert.Equal(expected.Count, tree.Count);
            if (i % 50 is 0)
            {
                AssertTreeMatches(expected, tree);
            }
        }

        AssertTreeMatches(expected, tree);

        // A large batch rebuilds the tree
        var largeBatch = Enumerable.Range(0, tree.Count + 10).Select(_ => KeyValuePair.Create(CreateRandomTerm(random), (long)random.Next(1, 100))).ToArray();
        tree.AddRange(largeBatch);
        foreach (var item in largeBatch)
        {
            expected[item.Key] = expected.GetValueOrDefault(item.Key) + item.Value;
        }

        AssertTreeMatches(expected, tree);

        static string CreateRandomTerm(Random random)
        {
            var length = random.Next(0, 6);
            var chars = new char[length];
            for (var i = 0; i < length; i++)
            {
                chars[i] = (char)('a' + random.Next(3));
            }

            return new string(chars);
        }

        static void AssertTreeMatches(Dictionary<string, long> expected, PruningRadixTree tree)
        {
            Assert.Equal(expected.OrderBy(item => item.Key, StringComparer.Ordinal), tree.OrderBy(item => item.Key, StringComparer.Ordinal));
            foreach (var prefix in new[] { "", "a", "b", "ab", "abc", "ca", "cc" })
            {
                foreach (var topK in new[] { 1, 3, 10 })
                {
                    var expectedTop = expected
                        .Where(item => item.Key.StartsWith(prefix, StringComparison.Ordinal))
                        .OrderByDescending(item => item.Value)
                        .ThenBy(item => item.Key, StringComparer.Ordinal)
                        .Take(topK)
                        .ToArray();

                    Assert.Equal(expectedTop, tree.GetTopTermsByPrefix(prefix, topK, out var prefixFrequency));
                    Assert.Equal(expectedTop, tree.GetTopTermsByPrefix(prefix, topK, out _, pruning: false));
                    Assert.Equal(expected.GetValueOrDefault(prefix), prefixFrequency);
                }
            }
        }
    }

    [Fact]
    public void Add_FrequencyOverflow_IsLimitedToTheMaximumValue()
    {
        var tree = new PruningRadixTree();
        tree.Add("abc", long.MaxValue - 1);
        tree.Add("abc", 10);
        AssertOverflow(tree);

        tree.Add("abc", 1);
        AssertOverflow(tree);
    }

    [Fact]
    public void AddRange_FrequencyOverflow_IsLimitedToTheMaximumValue()
    {
        // The overflow is in the sequence
        var tree = new PruningRadixTree();
        tree.AddRange([new("abc", long.MaxValue - 1), new("abc", 10)]);
        AssertOverflow(tree);

        // The overflow is with an existing term
        tree = new PruningRadixTree();
        tree.Add("abc", long.MaxValue - 1);
        tree.AddRange([new("abc", 10), new("b", 1), new("c", 1)]);
        AssertOverflow(tree);

        // The terms are added one by one
        tree = new PruningRadixTree();
        tree.AddRange([new("abc", long.MaxValue - 1), new("b", 1), new("c", 1), new("d", 1)]);
        tree.AddRange([new("abc", 10)]);
        AssertOverflow(tree);
    }

    private static void AssertOverflow(PruningRadixTree tree)
    {
        Assert.True(tree.TryGetValue("abc", out var frequency));
        Assert.Equal(long.MaxValue, frequency);
        Assert.Equal(new("abc", long.MaxValue), Assert.Single(tree.GetTopTermsByPrefix("a", 10, out _)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GetTopTermsByPrefix_AgreesWithASort(bool pruning)
    {
        var tree = new PruningRadixTree();
        var terms = new Dictionary<string, long>(StringComparer.Ordinal);
        var state = 42u;
        for (var i = 0; i < 2_000; i++)
        {
            state = (state * 1_664_525u) + 1_013_904_223u;

            // Few frequencies, so many terms have the same one
            terms.TryAdd(((state >> 8) % 100_000).ToString("x", CultureInfo.InvariantCulture), 1 + ((state >> 4) % 20));
        }

        tree.AddRange(terms);
        foreach (var prefix in new[] { "", "1", "a", "1f", "zz" })
        {
            var expected = terms
                .Where(term => term.Key.StartsWith(prefix, StringComparison.Ordinal))
                .OrderByDescending(term => term.Value)
                .ThenBy(term => term.Key, StringComparer.Ordinal)
                .ToArray();
            foreach (var topK in new[] { 1, 2, 3, 5, 10, 100, 1_999, 5_000 })
            {
                Assert.Equal(expected.Take(topK), tree.GetTopTermsByPrefix(prefix, topK, out _, pruning));
            }
        }
    }
}
