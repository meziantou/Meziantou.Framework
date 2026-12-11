namespace Meziantou.Framework.WebPlatform.Infra;

/// <summary>
/// The non-security random values a page can observe (<see cref="Dom.BrowsingContextOptions.Random"/>): the generator of the
/// options, or <see cref="Random.Shared"/>. A generator given by the host may be shared by the threads of the windows and of
/// the workers, so it is called under a lock on the instance (<see cref="Random.Shared"/> is thread-safe).
/// </summary>
#pragma warning disable CA5394 // These values are not used for security: the cryptography APIs use RandomNumberGenerator
internal static class PageRandom
{
    /// <summary>Returns a random number in [0, 1).</summary>
    public static double NextDouble(Random? random)
    {
        if (random is null || ReferenceEquals(random, Random.Shared))
            return Random.Shared.NextDouble();

        lock (random)
        {
            return random.NextDouble();
        }
    }

    /// <summary>Returns a random integer in [<paramref name="minValue"/>, <paramref name="maxValue"/>).</summary>
    public static int Next(Random? random, int minValue, int maxValue)
    {
        if (random is null || ReferenceEquals(random, Random.Shared))
            return Random.Shared.Next(minValue, maxValue);

        lock (random)
        {
            return random.Next(minValue, maxValue);
        }
    }

    /// <summary>Puts the values in a random order.</summary>
    public static void Shuffle<T>(Random? random, Span<T> values)
    {
        if (random is null || ReferenceEquals(random, Random.Shared))
        {
            Random.Shared.Shuffle(values);
            return;
        }

        lock (random)
        {
            random.Shuffle(values);
        }
    }
}
#pragma warning restore CA5394
