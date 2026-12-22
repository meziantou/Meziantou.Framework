using System.Runtime.InteropServices;

namespace Meziantou.Framework.Hashing;

/// <summary>Contains the parameters read from an Argon2 hash string.</summary>
[StructLayout(LayoutKind.Auto)]
public readonly struct Argon2HashInfo : IEquatable<Argon2HashInfo>
{
    /// <summary>Initializes a new instance of the <see cref="Argon2HashInfo"/> struct.</summary>
    /// <param name="type">The variant of Argon2.</param>
    /// <param name="version">The version of Argon2.</param>
    /// <param name="memorySizeInKiB">The memory size, in kibibytes.</param>
    /// <param name="passes">The number of passes over the memory.</param>
    /// <param name="parallelism">The degree of parallelism.</param>
    public Argon2HashInfo(Argon2Type type, Argon2Version version, int memorySizeInKiB, int passes, int parallelism)
    {
        Type = type;
        Version = version;
        MemorySizeInKiB = memorySizeInKiB;
        Passes = passes;
        Parallelism = parallelism;
    }

    /// <summary>Gets the variant of Argon2.</summary>
    public Argon2Type Type { get; }

    /// <summary>Gets the version of Argon2.</summary>
    public Argon2Version Version { get; }

    /// <summary>Gets the memory size, in kibibytes.</summary>
    public int MemorySizeInKiB { get; }

    /// <summary>Gets the number of passes over the memory.</summary>
    public int Passes { get; }

    /// <summary>Gets the degree of parallelism.</summary>
    public int Parallelism { get; }

    /// <inheritdoc/>
    public override bool Equals([NotNullWhen(true)] object? obj) => obj is Argon2HashInfo other && Equals(other);

    /// <inheritdoc/>
    public bool Equals(Argon2HashInfo other)
        => Type == other.Type && Version == other.Version && MemorySizeInKiB == other.MemorySizeInKiB && Passes == other.Passes && Parallelism == other.Parallelism;

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(Type, Version, MemorySizeInKiB, Passes, Parallelism);

    /// <summary>Determines whether two hash information values are equal.</summary>
    /// <param name="left">The first value.</param>
    /// <param name="right">The second value.</param>
    /// <returns><see langword="true"/> if the values are equal; otherwise, <see langword="false"/>.</returns>
    public static bool operator ==(Argon2HashInfo left, Argon2HashInfo right) => left.Equals(right);

    /// <summary>Determines whether two hash information values are different.</summary>
    /// <param name="left">The first value.</param>
    /// <param name="right">The second value.</param>
    /// <returns><see langword="true"/> if the values are different; otherwise, <see langword="false"/>.</returns>
    public static bool operator !=(Argon2HashInfo left, Argon2HashInfo right) => !(left == right);
}
