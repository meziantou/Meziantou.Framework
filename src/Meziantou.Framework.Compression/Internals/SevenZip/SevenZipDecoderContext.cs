using Meziantou.Framework.Compression.Internals.IO;

namespace Meziantou.Framework.Compression.Internals.SevenZip;

/// <summary>
/// The password and the limits of the decoders, and the AES keys already derived (deriving one is slow). Several threads can
/// use it at the same time.
/// </summary>
internal sealed class SevenZipDecoderContext
{
    private readonly Lock _lock = new();
    private readonly Dictionary<(int CyclesPower, string Salt), byte[]> _keys = [];
    private long _remainingIterations;

    public SevenZipDecoderContext(ArchiveReaderOptions options)
    {
        Password = options.Password;
        MaxMemoryUsage = options.MaxMemoryUsage;
        MaxEntryCount = options.MaxEntryCount;
        _remainingIterations = options.MaxKeyDerivationIterations;
    }

    public string? Password { get; }

    public long MaxMemoryUsage { get; }

    public int MaxEntryCount { get; }

    /// <summary>Gets the key of an AES coder. Each salt of the archive uses a part of <see cref="ArchiveReaderOptions.MaxKeyDerivationIterations"/>.</summary>
    public byte[] GetKey(int cyclesPower, byte[] salt)
    {
        if (Password is null)
            throw new ArchivePasswordException("The 7z archive is encrypted and no password is provided.");

        var cacheKey = (cyclesPower, Convert.ToHexString(salt));
        lock (_lock)
        {
            if (!_keys.TryGetValue(cacheKey, out var key))
            {
                var iterations = SevenZipAes.GetIterationCount(cyclesPower);
                if (iterations > _remainingIterations)
                    throw new InvalidDataException($"The keys of the 7z archive are derived with more iterations than MaxKeyDerivationIterations allows: a key needs {iterations} iterations, and {_remainingIterations} remain.");

                _remainingIterations -= iterations;
                key = SevenZipAes.DeriveKey(Password, cyclesPower, salt);
                _keys[cacheKey] = key;
            }

            return key;
        }
    }
}
