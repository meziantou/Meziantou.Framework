using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Meziantou.Framework.Hashing;

/// <summary>Computes the Argon2 memory-hard function (RFC 9106): Argon2d, Argon2i and Argon2id.</summary>
/// <remarks>
/// <para>
/// Use <see cref="HashPassword(string, int, int, int, Argon2Type, ReadOnlySpan{byte}, int, CancellationToken)"/> and
/// <see cref="Verify(string, string, int, int, ReadOnlySpan{byte}, int, CancellationToken)"/> to store and check passwords, and
/// <c>DeriveBytes</c> to derive a key from a password. RFC 9106 recommends Argon2id. The cost is set by the memory size, the
/// number of passes and the degree of parallelism; RFC 9106 section 4 gives recommended values, such as 2 GiB of memory with
/// 1 pass, or 64 MiB of memory with 3 passes, both with 4 lanes.
/// </para>
/// <para>
/// The lanes are computed sequentially, on the calling thread, unless a maximum number of threads is given: the degree of
/// parallelism changes the result, not the number of threads.
/// </para>
/// <para>The memory is allocated outside of the managed heap, and released at the end of each call.</para>
/// </remarks>
public static partial class Argon2
{
    /// <summary>The maximum degree of parallelism p (RFC 9106 section 3.1: 2^24 - 1).</summary>
    public const int MaxParallelism = (1 << 24) - 1;

    /// <summary>The minimum length of the tag T, in bytes (RFC 9106 section 3.1).</summary>
    public const int MinOutputLength = 4;

    /// <summary>Computes the Argon2 tag T (RFC 9106 section 3.2).</summary>
    /// <param name="type">The variant y: <see cref="Argon2Type.Argon2id"/> unless you have a reason to use another one.</param>
    /// <param name="password">The message P: the password.</param>
    /// <param name="salt">The nonce S: a salt, 16 bytes of random data are recommended.</param>
    /// <param name="parallelism">The degree of parallelism p, the number of lanes: 1 to <see cref="MaxParallelism"/>.</param>
    /// <param name="memorySizeInKiB">The memory size m, in kibibytes: at least 8 times <paramref name="parallelism"/>. RFC 9106 allows up to 2^32 - 1 KiB; this method is limited to <see cref="int.MaxValue"/> KiB (2 TiB) and to the available memory.</param>
    /// <param name="passes">The number of passes t over the memory: at least 1.</param>
    /// <param name="outputLength">The length of the tag T, in bytes: at least <see cref="MinOutputLength"/>.</param>
    /// <param name="secret">The secret value K (a pepper), usually empty.</param>
    /// <param name="associatedData">The associated data X, usually empty.</param>
    /// <param name="version">The version v.</param>
    /// <returns>The tag, of <paramref name="outputLength"/> bytes.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A parameter is out of the range allowed by RFC 9106.</exception>
    /// <exception cref="OutOfMemoryException">The memory cannot be allocated.</exception>
    public static byte[] DeriveBytes(Argon2Type type, ReadOnlySpan<byte> password, ReadOnlySpan<byte> salt, int parallelism, int memorySizeInKiB, int passes, int outputLength, ReadOnlySpan<byte> secret = default, ReadOnlySpan<byte> associatedData = default, Argon2Version version = Argon2Version.Version13)
    {
        return DeriveBytes(type, password, salt, parallelism, memorySizeInKiB, passes, outputLength, maxDegreeOfParallelism: 1, secret, associatedData, version, CancellationToken.None);
    }

    /// <summary>Computes the Argon2 tag T (RFC 9106 section 3.2) into a buffer.</summary>
    /// <param name="type">The variant y: <see cref="Argon2Type.Argon2id"/> unless you have a reason to use another one.</param>
    /// <param name="password">The message P: the password.</param>
    /// <param name="salt">The nonce S: a salt, 16 bytes of random data are recommended.</param>
    /// <param name="parallelism">The degree of parallelism p, the number of lanes: 1 to <see cref="MaxParallelism"/>.</param>
    /// <param name="memorySizeInKiB">The memory size m, in kibibytes: at least 8 times <paramref name="parallelism"/>. RFC 9106 allows up to 2^32 - 1 KiB; this method is limited to <see cref="int.MaxValue"/> KiB (2 TiB) and to the available memory.</param>
    /// <param name="passes">The number of passes t over the memory: at least 1.</param>
    /// <param name="destination">The buffer that receives the tag: its length, at least <see cref="MinOutputLength"/> bytes, is the length of the tag.</param>
    /// <param name="secret">The secret value K (a pepper), usually empty.</param>
    /// <param name="associatedData">The associated data X, usually empty.</param>
    /// <param name="version">The version v.</param>
    /// <exception cref="ArgumentOutOfRangeException">A parameter is out of the range allowed by RFC 9106.</exception>
    /// <exception cref="OutOfMemoryException">The memory cannot be allocated.</exception>
    public static void DeriveBytes(Argon2Type type, ReadOnlySpan<byte> password, ReadOnlySpan<byte> salt, int parallelism, int memorySizeInKiB, int passes, Span<byte> destination, ReadOnlySpan<byte> secret = default, ReadOnlySpan<byte> associatedData = default, Argon2Version version = Argon2Version.Version13)
    {
        DeriveBytes(type, password, salt, parallelism, memorySizeInKiB, passes, destination, maxDegreeOfParallelism: 1, secret, associatedData, version, CancellationToken.None);
    }

    /// <summary>Computes the Argon2 tag T (RFC 9106 section 3.2) with several threads, or with the possibility to cancel the computation.</summary>
    /// <param name="type">The variant y: <see cref="Argon2Type.Argon2id"/> unless you have a reason to use another one.</param>
    /// <param name="password">The message P: the password.</param>
    /// <param name="salt">The nonce S: a salt, 16 bytes of random data are recommended.</param>
    /// <param name="parallelism">The degree of parallelism p, the number of lanes: 1 to <see cref="MaxParallelism"/>.</param>
    /// <param name="memorySizeInKiB">The memory size m, in kibibytes: at least 8 times <paramref name="parallelism"/>. RFC 9106 allows up to 2^32 - 1 KiB; this method is limited to <see cref="int.MaxValue"/> KiB (2 TiB) and to the available memory.</param>
    /// <param name="passes">The number of passes t over the memory: at least 1.</param>
    /// <param name="outputLength">The length of the tag T, in bytes: at least <see cref="MinOutputLength"/>.</param>
    /// <param name="maxDegreeOfParallelism">The maximum number of threads that compute the lanes: at least 1. It does not change the tag, and more threads than lanes are useless. The browser always uses one thread.</param>
    /// <param name="secret">The secret value K (a pepper), usually empty.</param>
    /// <param name="associatedData">The associated data X, usually empty.</param>
    /// <param name="version">The version v.</param>
    /// <param name="cancellationToken">A token to stop the computation.</param>
    /// <returns>The tag, of <paramref name="outputLength"/> bytes.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A parameter is out of the range allowed by RFC 9106, or <paramref name="maxDegreeOfParallelism"/> is less than 1.</exception>
    /// <exception cref="OutOfMemoryException">The memory cannot be allocated.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> is canceled.</exception>
    public static byte[] DeriveBytes(Argon2Type type, ReadOnlySpan<byte> password, ReadOnlySpan<byte> salt, int parallelism, int memorySizeInKiB, int passes, int outputLength, int maxDegreeOfParallelism, ReadOnlySpan<byte> secret = default, ReadOnlySpan<byte> associatedData = default, Argon2Version version = Argon2Version.Version13, CancellationToken cancellationToken = default)
    {
        // Every argument is validated before the array is allocated: its length can be the only thing that is too large
        ArgumentOutOfRangeException.ThrowIfLessThan(outputLength, MinOutputLength);
        ValidateParameters(type, version, parallelism, memorySizeInKiB, passes, maxDegreeOfParallelism);

        var destination = new byte[outputLength];
        ComputeTag(type, password, salt, parallelism, memorySizeInKiB, passes, destination, maxDegreeOfParallelism, secret, associatedData, version, cancellationToken);
        return destination;
    }

    /// <summary>Computes the Argon2 tag T (RFC 9106 section 3.2) into a buffer with several threads, or with the possibility to cancel the computation.</summary>
    /// <param name="type">The variant y: <see cref="Argon2Type.Argon2id"/> unless you have a reason to use another one.</param>
    /// <param name="password">The message P: the password.</param>
    /// <param name="salt">The nonce S: a salt, 16 bytes of random data are recommended.</param>
    /// <param name="parallelism">The degree of parallelism p, the number of lanes: 1 to <see cref="MaxParallelism"/>.</param>
    /// <param name="memorySizeInKiB">The memory size m, in kibibytes: at least 8 times <paramref name="parallelism"/>. RFC 9106 allows up to 2^32 - 1 KiB; this method is limited to <see cref="int.MaxValue"/> KiB (2 TiB) and to the available memory.</param>
    /// <param name="passes">The number of passes t over the memory: at least 1.</param>
    /// <param name="destination">The buffer that receives the tag: its length, at least <see cref="MinOutputLength"/> bytes, is the length of the tag.</param>
    /// <param name="maxDegreeOfParallelism">The maximum number of threads that compute the lanes: at least 1. It does not change the tag, and more threads than lanes are useless. The browser always uses one thread.</param>
    /// <param name="secret">The secret value K (a pepper), usually empty.</param>
    /// <param name="associatedData">The associated data X, usually empty.</param>
    /// <param name="version">The version v.</param>
    /// <param name="cancellationToken">A token to stop the computation.</param>
    /// <exception cref="ArgumentOutOfRangeException">A parameter is out of the range allowed by RFC 9106, or <paramref name="maxDegreeOfParallelism"/> is less than 1.</exception>
    /// <exception cref="OutOfMemoryException">The memory cannot be allocated.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> is canceled.</exception>
    public static void DeriveBytes(Argon2Type type, ReadOnlySpan<byte> password, ReadOnlySpan<byte> salt, int parallelism, int memorySizeInKiB, int passes, Span<byte> destination, int maxDegreeOfParallelism, ReadOnlySpan<byte> secret = default, ReadOnlySpan<byte> associatedData = default, Argon2Version version = Argon2Version.Version13, CancellationToken cancellationToken = default)
    {
        if (destination.Length < MinOutputLength)
        {
            throw new ArgumentOutOfRangeException(nameof(destination), destination.Length, $"The length of the destination must be at least {MinOutputLength}.");
        }

        ValidateParameters(type, version, parallelism, memorySizeInKiB, passes, maxDegreeOfParallelism);
        ComputeTag(type, password, salt, parallelism, memorySizeInKiB, passes, destination, maxDegreeOfParallelism, secret, associatedData, version, cancellationToken);
    }

    private static void ValidateParameters(Argon2Type type, Argon2Version version, int parallelism, int memorySizeInKiB, int passes, int maxDegreeOfParallelism)
    {
        if (type is not (Argon2Type.Argon2d or Argon2Type.Argon2i or Argon2Type.Argon2id))
        {
            throw new ArgumentOutOfRangeException(nameof(type), type, "The type of Argon2 is not supported.");
        }

        if (version is not (Argon2Version.Version10 or Argon2Version.Version13))
        {
            throw new ArgumentOutOfRangeException(nameof(version), version, "The version of Argon2 is not supported.");
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(parallelism, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(parallelism, MaxParallelism);
        ArgumentOutOfRangeException.ThrowIfLessThan(passes, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxDegreeOfParallelism, 1);
        if (memorySizeInKiB < 8L * parallelism)
        {
            throw new ArgumentOutOfRangeException(nameof(memorySizeInKiB), memorySizeInKiB, "The memory size must be at least 8 times the degree of parallelism.");
        }
    }

    private static void ComputeTag(Argon2Type type, ReadOnlySpan<byte> password, ReadOnlySpan<byte> salt, int parallelism, int memorySizeInKiB, int passes, Span<byte> destination, int maxDegreeOfParallelism, ReadOnlySpan<byte> secret, ReadOnlySpan<byte> associatedData, Argon2Version version, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var hasher = new Blake2bHasher(Blake2b.MaxHashSize);
        Span<byte> h0 = stackalloc byte[Blake2b.MaxHashSize + 8];
        Span<byte> blockBytes = stackalloc byte[Argon2Memory.BlockSize];
        using var instance = new Argon2Instance(type, version, parallelism, passes, memorySizeInKiB, maxDegreeOfParallelism);
        try
        {
            // https://www.rfc-editor.org/rfc/rfc9106#section-3.2 step 1: H_0
            hasher.AppendUInt32LittleEndian((uint)parallelism);
            hasher.AppendUInt32LittleEndian((uint)destination.Length);
            hasher.AppendUInt32LittleEndian((uint)memorySizeInKiB);
            hasher.AppendUInt32LittleEndian((uint)passes);
            hasher.AppendUInt32LittleEndian((uint)version);
            hasher.AppendUInt32LittleEndian((uint)type);
            AppendWithLength(ref hasher, password);
            AppendWithLength(ref hasher, salt);
            AppendWithLength(ref hasher, secret);
            AppendWithLength(ref hasher, associatedData);
            hasher.GetHashAndReset(h0[..Blake2b.MaxHashSize]);

            // Steps 3 and 4: B[i][0] = H'^(1024)(H_0 || LE32(0) || LE32(i)) and B[i][1] = H'^(1024)(H_0 || LE32(1) || LE32(i))
            for (var lane = 0; lane < parallelism; lane++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                for (var column = 0; column < 2; column++)
                {
                    BinaryPrimitives.WriteUInt32LittleEndian(h0[Blake2b.MaxHashSize..], (uint)column);
                    BinaryPrimitives.WriteUInt32LittleEndian(h0[(Blake2b.MaxHashSize + 4)..], (uint)lane);
                    VariableLengthHash(ref hasher, h0, blockBytes);
                    LoadBlock(blockBytes, instance.GetBlock(lane, column));
                }
            }

            // Steps 5 and 6: the passes
            instance.FillMemory(cancellationToken);

            // Step 7: C = B[0][q-1] XOR B[1][q-1] XOR ... XOR B[p-1][q-1]
            var final = instance.GetBlock(lane: 0, instance.LaneLength - 1);
            for (var lane = 1; lane < parallelism; lane++)
            {
                Argon2Compression.Xor(final, instance.GetBlock(lane, instance.LaneLength - 1), final);
            }

            StoreBlock(final, blockBytes);

            // Step 8: Tag = H'^T(C)
            VariableLengthHash(ref hasher, blockBytes, destination);
        }
        finally
        {
            // Each of them is enough to compute the tag, or to test passwords without the cost of Argon2
            CryptographicOperations.ZeroMemory(h0);
            CryptographicOperations.ZeroMemory(blockBytes);
            hasher.Clear();
        }
    }

    private static void AppendWithLength(ref Blake2bHasher hasher, ReadOnlySpan<byte> value)
    {
        hasher.AppendUInt32LittleEndian((uint)value.Length);
        hasher.AppendData(value);
    }

    /// <summary>The variable-length hash function H' (RFC 9106 section 3.3); the length T is the length of <paramref name="output"/>.</summary>
    private static void VariableLengthHash(ref Blake2bHasher hasher, ReadOnlySpan<byte> input, Span<byte> output)
    {
        var length = output.Length;
        if (length <= Blake2b.MaxHashSize)
        {
            hasher.Reset(length);
            hasher.AppendUInt32LittleEndian((uint)length);
            hasher.AppendData(input);
            hasher.GetHashAndReset(output);
            return;
        }

        // r = ceil(T / 32) - 2; V_1 = H^(64)(LE32(T) || A), V_i = H^(64)(V_(i-1)), V_(r+1) = H^(T-32*r)(V_r);
        // the output is the first 32 bytes of V_1 to V_r, followed by V_(r+1)
        var r = ((length + 31) / 32) - 2;
        Span<byte> v = stackalloc byte[Blake2b.MaxHashSize];
        hasher.Reset(Blake2b.MaxHashSize);
        hasher.AppendUInt32LittleEndian((uint)length);
        hasher.AppendData(input);
        hasher.GetHashAndReset(v);
        v[..32].CopyTo(output);
        for (var i = 2; i <= r; i++)
        {
            hasher.Reset(Blake2b.MaxHashSize);
            hasher.AppendData(v);
            hasher.GetHashAndReset(v);
            v[..32].CopyTo(output[((i - 1) * 32)..]);
        }

        hasher.Reset(length - (32 * r));
        hasher.AppendData(v);
        hasher.GetHashAndReset(output[(32 * r)..]);
        CryptographicOperations.ZeroMemory(v);
    }

    private static void LoadBlock(ReadOnlySpan<byte> source, Span<ulong> destination)
    {
        for (var i = 0; i < Argon2Memory.WordsPerBlock; i++)
        {
            destination[i] = BinaryPrimitives.ReadUInt64LittleEndian(source[(i * 8)..]);
        }
    }

    private static void StoreBlock(ReadOnlySpan<ulong> source, Span<byte> destination)
    {
        for (var i = 0; i < Argon2Memory.WordsPerBlock; i++)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(destination[(i * 8)..], source[i]);
        }
    }
}
