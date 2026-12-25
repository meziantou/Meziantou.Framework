using Meziantou.Framework.Hashing;

namespace Meziantou.Framework.Http;

/// <summary>Defines how an <see cref="HtpasswdFile"/> verifies its entries.</summary>
public sealed class HtpasswdFileOptions
{
    /// <summary>The default value of <see cref="MaxBcryptWorkFactor"/>, which is the highest work factor the <c>htpasswd</c> tool of Apache accepts.</summary>
    public const int DefaultMaxBcryptWorkFactor = 17;

    private int _maxBcryptWorkFactor = DefaultMaxBcryptWorkFactor;

    /// <summary>Gets or sets a value indicating whether an entry whose format is not recognized is compared with the password as plaintext. The default value is <see langword="false"/>: the entry is rejected.</summary>
    /// <remarks>Enabling this also accepts hashes the library does not implement, such as traditional DES crypt, as plaintext passwords.</remarks>
    public bool AllowPlaintextPasswords { get; set; }

    /// <summary>Gets or sets the highest work factor of the bcrypt hashes to verify, between 4 and 31. An entry with a higher work factor never matches a password. The default value is <see cref="DefaultMaxBcryptWorkFactor"/>.</summary>
    /// <remarks>Each increment of the work factor doubles the time a verification takes, and the work factor comes from the file: a hash with a work factor of 31 takes hours to verify.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is lower than 4 or greater than 31.</exception>
    public int MaxBcryptWorkFactor
    {
        get => _maxBcryptWorkFactor;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, Bcrypt.MinWorkFactor);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, Bcrypt.MaxWorkFactor);
            _maxBcryptWorkFactor = value;
        }
    }
}
