using System.Runtime.CompilerServices;

namespace Meziantou.Framework.WebPlatform.Infra;

/// <summary>
/// A <see cref="Random"/> that calls a generator under a lock on it. A generator given by the host
/// (<see cref="Dom.BrowsingContextOptions.Random"/>) is shared by the threads of the windows and of the workers, and
/// <see cref="Random"/> is not thread-safe. Use <see cref="Get"/> to read the generator of the options: every value a page
/// draws from it goes through this type.
/// </summary>
#pragma warning disable CA5394 // These values are not used for security: the cryptography APIs use RandomNumberGenerator
internal sealed class SynchronizedRandom : Random
{
    private static readonly ConditionalWeakTable<Random, SynchronizedRandom> Instances = [];

    private readonly Random _random;

    private SynchronizedRandom(Random random)
    {
        _random = random;
    }

    /// <summary>
    /// Returns the generator to use for <paramref name="random"/>: <see cref="Random.Shared"/> (thread-safe) when it is null or
    /// <see cref="Random.Shared"/>, else one instance per generator that locks on it. The lock is the generator itself, so
    /// the code that locks on it (e.g. <c>Math.random()</c> of the JavaScript engine) is synchronized with this type.
    /// </summary>
    public static Random Get(Random? random)
    {
        if (random is null || ReferenceEquals(random, Shared))
            return Shared;

        if (random is SynchronizedRandom)
            return random;

        return Instances.GetValue(random, static random => new SynchronizedRandom(random));
    }

    public override int Next()
    {
        lock (_random)
        {
            return _random.Next();
        }
    }

    public override int Next(int maxValue)
    {
        lock (_random)
        {
            return _random.Next(maxValue);
        }
    }

    public override int Next(int minValue, int maxValue)
    {
        lock (_random)
        {
            return _random.Next(minValue, maxValue);
        }
    }

    public override long NextInt64()
    {
        lock (_random)
        {
            return _random.NextInt64();
        }
    }

    public override long NextInt64(long maxValue)
    {
        lock (_random)
        {
            return _random.NextInt64(maxValue);
        }
    }

    public override long NextInt64(long minValue, long maxValue)
    {
        lock (_random)
        {
            return _random.NextInt64(minValue, maxValue);
        }
    }

    public override float NextSingle()
    {
        lock (_random)
        {
            return _random.NextSingle();
        }
    }

    public override double NextDouble()
    {
        lock (_random)
        {
            return _random.NextDouble();
        }
    }

    public override void NextBytes(byte[] buffer)
    {
        lock (_random)
        {
            _random.NextBytes(buffer);
        }
    }

    public override void NextBytes(Span<byte> buffer)
    {
        lock (_random)
        {
            _random.NextBytes(buffer);
        }
    }

    protected override double Sample()
    {
        lock (_random)
        {
            return _random.NextDouble();
        }
    }
}
#pragma warning restore CA5394
