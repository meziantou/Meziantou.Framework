using System.Numerics;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Hashing.Fuzz;

/// <summary>
/// Every algorithm of Meziantou.Framework.Hashing is compared with an oracle: a reference implementation written from the
/// specification (<see cref="ReferenceImplementations"/>), the base class library when the platform supports the algorithm
/// (SHA-3, SHAKE and KMAC through OpenSSL on Linux), or an identity between two public APIs (one-shot, incremental and stream
/// hashing, array and span overloads, a shorter output that is a prefix of a longer one).
/// </summary>
/// <remarks>
/// Most targets start with option bytes, then length-prefixed fields (<see cref="ReadField"/>), then the message
/// (<see cref="ReadMessage"/>): two bytes give its length, and the rest of the input is repeated to that length, so that
/// short inputs reach the paths of long messages (the 8 KiB chunks of KangarooTwelve, the 5552-byte interval of Adler-32,
/// the vector loops of the checksums).
/// </remarks>
public static partial class HashingFuzzTargets
{
    // Verifying a bcrypt hash costs 2^cost rounds of the key schedule, and the cost comes from the hash
    private const int MaxBcryptWorkFactor = 5;

    // The lengths at which the targets split a message or an output: around the block sizes (64, 128), the rates of the
    // sponges (72 to 168 bytes) and the chunks of KangarooTwelve (8192 bytes)
    private static readonly int[] ChunkLengths = [1, 2, 3, 7, 8, 16, 31, 63, 64, 65, 71, 72, 104, 127, 128, 129, 135, 136, 143, 144, 167, 168, 169, 1000, 8191, 8192, 8193];

    private static readonly BcryptVersion[] BcryptVersions = [BcryptVersion.Revision2, BcryptVersion.Revision2A, BcryptVersion.Revision2B, BcryptVersion.Revision2X, BcryptVersion.Revision2Y];

    private static readonly string[] BcryptTokens = ["$", "$2$", "$2a$", "$2b$", "$2x$", "$2y$", "$04$", "$05$", "$31$", "$32$", "$03$", ".", "/", "O", "e", "u", "C", "\0"];

    private static readonly string[] KmacOutputTokens = ["KMAC"];

    private static readonly string[] Argon2Tokens = ["$", "$argon2id$", "$argon2i$", "$argon2d$", "v=19$", "v=16$", "m=8", ",t=1", ",p=1", "c29tZXNhbHQ", "AAAAAA", "2147483647", "16777215", "\0"];

    /// <summary>
    /// A byte selects where the message is split, then comes the message. CRC-32, CRC-32C and Adler-32 match the bit-at-a-time
    /// references, Append over the two parts gives the checksum of the whole, and an unaligned copy gives the same result.
    /// </summary>
    [FuzzTarget("hashing-checksums")]
    [FuzzSeedSource(nameof(GetChecksumSeeds))]
    internal static void Checksums(byte options, ReadOnlySpan<byte> data)
    {
        var message = ReadMessage(ref data);

        var crc = Crc32.Compute(message);
        FuzzAssert.Equal(ReferenceImplementations.Crc32(message), crc, $"CRC-32 of {message.Length} bytes");

        var crc32c = Crc32C.Compute(message);
        FuzzAssert.Equal(ReferenceImplementations.Crc32C(message), crc32c, $"CRC-32C of {message.Length} bytes");

        var adler = Adler32.Compute(message);
        FuzzAssert.Equal(ReferenceImplementations.Adler32(message), adler, $"Adler-32 of {message.Length} bytes");

        var split = (int)((long)message.Length * options / 255);
        FuzzAssert.Equal(crc, Crc32.Append(Crc32.Compute(message.AsSpan(0, split)), message.AsSpan(split)), $"CRC-32 appended at {split}");
        FuzzAssert.Equal(crc32c, Crc32C.Append(Crc32C.Compute(message.AsSpan(0, split)), message.AsSpan(split)), $"CRC-32C appended at {split}");
        FuzzAssert.Equal(adler, Adler32.Append(Adler32.Compute(message.AsSpan(0, split)), message.AsSpan(split)), $"Adler-32 appended at {split}");

        // The vector paths load 16 to 256 bytes at a time: a copy that is not aligned on them gives the same checksums
        var offset = (options & 0x0F) + 1;
        var unaligned = new byte[message.Length + offset];
        message.CopyTo(unaligned, offset);
        FuzzAssert.Equal(crc, Crc32.Compute(unaligned.AsSpan(offset)), $"CRC-32 at offset {offset}");
        FuzzAssert.Equal(crc32c, Crc32C.Compute(unaligned.AsSpan(offset)), $"CRC-32C at offset {offset}");
        FuzzAssert.Equal(adler, Adler32.Compute(unaligned.AsSpan(offset)), $"Adler-32 at offset {offset}");
    }

    /// <summary>
    /// A byte selects the size of the digest, then comes the message. The array and span overloads agree, a destination of
    /// another length is rejected, the message appended in parts or read from a stream gives the same digest, and the digest
    /// matches the base class library when the platform supports SHA-3.
    /// </summary>
    [FuzzTarget("hashing-sha3")]
    [FuzzSeedSource(nameof(GetMessageSeeds))]
    internal static void Sha3Digest(byte options, ReadOnlySpan<byte> data)
    {
        var message = ReadMessage(ref data);
        int[] sizes = [224, 256, 384, 512];
        var size = sizes[options & 0x03];

        var digest = Sha3.HashData(size, message);
        FuzzAssert.Equal(size / 8, digest.Length, "Length of the SHA-3 digest");

        var destination = new byte[size / 8];
        Sha3.HashData(size, message, destination);
        AssertEqual(digest, destination, $"SHA3-{size}: HashData into a span");

        var sha3 = new Sha3(size);
        FuzzAssert.Equal(size / 8, sha3.HashSize, "HashSize");
        for (var round = 0; round < 2; round++)
        {
            AppendInChunks(sha3.AppendData, message, options);
            AssertEqual(digest, sha3.GetHashAndReset(), $"SHA3-{size}: incremental hashing (round {round})");
        }

        using var stream = new ChunkedStream(message, options + 1);
        AssertEqual(digest, Sha3.HashData(size, stream), $"SHA3-{size}: HashData of a stream");

        var wrongLength = (options & 0x04) is 0 ? (size / 8) - 1 : (size / 8) + 1;
        try
        {
            Sha3.HashData(size, message, new byte[wrongLength]);
            FuzzAssert.Fail($"SHA3-{size} accepted a destination of {wrongLength} bytes");
        }
        catch (ArgumentException ex) when (ex is not ArgumentOutOfRangeException)
        {
        }

        byte[]? expected = size switch
        {
            256 when SHA3_256.IsSupported => SHA3_256.HashData(message),
            384 when SHA3_384.IsSupported => SHA3_384.HashData(message),
            512 when SHA3_512.IsSupported => SHA3_512.HashData(message),
            _ => null,
        };

        if (expected is not null)
        {
            AssertEqual(expected, digest, $"SHA3-{size} differs from the base class library");
        }
    }

    /// <summary>
    /// The options select the security strength, the length of the output and how the input and the output are split,
    /// then come the function name N, the customization string S and the message. Appending the message in parts and
    /// reading the output in parts give the one-shot output, a shorter output is a prefix of it, Reset starts over, and
    /// SHAKE (empty N and S) matches the base class library when the platform supports it.
    /// </summary>
    [FuzzTarget("hashing-shake")]
    [FuzzSeedSource(nameof(GetShakeSeeds))]
    internal static void ShakeOutput(byte options, byte outputLengthByte, byte chunking, ReadOnlySpan<byte> data)
    {
        var outputLength = outputLengthByte | ((options & 0x30) << 4);
        var functionName = ReadField(ref data);
        var customization = ReadField(ref data);
        var message = ReadMessage(ref data);
        var securityStrength = (options & 0x01) is 0 ? 128 : 256;
        var name = $"{((functionName.IsEmpty && customization.IsEmpty) ? "SHAKE" : "cSHAKE")}{securityStrength}";

        var output = Shake.HashData(securityStrength, message, outputLength, functionName, customization);
        FuzzAssert.Equal(outputLength, output.Length, $"Length of the {name} output");

        var destination = new byte[outputLength];
        Shake.HashData(securityStrength, message, destination, functionName, customization);
        AssertEqual(output, destination, $"{name}: HashData into a span");

        var prefixLength = outputLength * (chunking & 0x0F) / 16;
        AssertEqual(output.AsSpan(0, prefixLength), Shake.HashData(securityStrength, message, prefixLength, functionName, customization), $"{name}: the output of {prefixLength} bytes is not a prefix of the output of {outputLength} bytes");

        var shake = new Shake(securityStrength, functionName, customization);
        FuzzAssert.Equal(securityStrength, shake.SecurityStrength, "SecurityStrength");
        for (var round = 0; round < 2; round++)
        {
            AppendInChunks(shake, message, chunking, (options & 0x02) is not 0);
            var streamed = ReadInChunks(shake, outputLength, chunking >> 4, (options & 0x04) is not 0);
            AssertEqual(output, streamed, $"{name}: incremental hashing (round {round})");

            // The first read ends the input, even an empty one
            shake.Read([]);
            try
            {
                shake.AppendData((byte)0);
                FuzzAssert.Fail($"{name} accepted data after the output was read");
            }
            catch (InvalidOperationException)
            {
            }

            shake.Reset();
        }

        AppendInChunks(shake.AppendData, message, chunking);
        AssertEqual(output, shake.GetHashAndReset(outputLength), $"{name}: GetHashAndReset");
        using var stream = new ChunkedStream(message, chunking + 1);
        AssertEqual(output, Shake.HashData(securityStrength, stream, outputLength, functionName, customization), $"{name}: HashData of a stream");

        if (functionName.IsEmpty && customization.IsEmpty)
        {
            var expected = new byte[outputLength];
            if (securityStrength is 128 && Shake128.IsSupported)
            {
                Shake128.HashData(message, expected);
                AssertEqual(expected, output, "SHAKE128 differs from the base class library");
            }
            else if (securityStrength is 256 && Shake256.IsSupported)
            {
                Shake256.HashData(message, expected);
                AssertEqual(expected, output, "SHAKE256 differs from the base class library");
            }
        }
    }

    /// <summary>
    /// The options select the security strength and the length of the code, then come the key, the customization string
    /// and the message. An empty code is rejected. KMAC and KMACXOF match their definition with cSHAKE, whether they are
    /// computed in one call, into a span, from a stream or in parts, an output of KMACXOF is a prefix of a longer one, and
    /// the code matches the base class library when the platform supports KMAC and OpenSSL accepts the lengths (a key of 4 to 512 bytes, a customization string of at most 512).
    /// </summary>
    [FuzzTarget("hashing-kmac")]
    [FuzzSeedSource(nameof(GetKmacSeeds))]
    [FuzzDictionary(nameof(KmacOutputTokens))]
    internal static void KmacOutput(byte options, byte outputLengthByte, ReadOnlySpan<byte> data)
    {
        var outputLength = outputLengthByte | ((options & 0x30) << 4);
        var key = ReadField(ref data);
        var customization = ReadField(ref data);
        var message = ReadMessage(ref data);
        var securityStrength = (options & 0x01) is 0 ? 128 : 256;

        if (outputLength is 0)
        {
            try
            {
                Kmac.HashData(securityStrength, key, message, outputLength, customization);
                FuzzAssert.Fail("KMAC accepted an empty code");
            }
            catch (ArgumentOutOfRangeException)
            {
            }

            try
            {
                KmacXof.HashData(securityStrength, key, message, outputLength, customization);
                FuzzAssert.Fail("KMACXOF accepted an empty code");
            }
            catch (ArgumentOutOfRangeException)
            {
            }

            return;
        }

        var output = Kmac.HashData(securityStrength, key, message, outputLength, customization);
        FuzzAssert.Equal(outputLength, output.Length, $"Length of the KMAC{securityStrength} output");

        var destination = new byte[outputLength];
        Kmac.HashData(securityStrength, key, message, destination, customization);
        AssertEqual(output, destination, $"KMAC{securityStrength}: HashData into a span");
        AssertEqual(ReferenceImplementations.Kmac(securityStrength, key, message, outputLength, customization, isXof: false), output, $"KMAC{securityStrength} differs from its definition with cSHAKE");
        using var stream = new ChunkedStream(message, options + 1);
        AssertEqual(output, Kmac.HashData(securityStrength, key, stream, outputLength, customization), $"KMAC{securityStrength}: HashData of a stream");

        using (var kmac = new Kmac(securityStrength, key, customization))
        {
            for (var round = 0; round < 2; round++)
            {
                AppendInChunks(kmac.AppendData, message, options);
                AssertEqual(output, kmac.GetHashAndReset(outputLength), $"KMAC{securityStrength}: incremental hashing (round {round})");
            }
        }

        var xofOutput = KmacXof.HashData(securityStrength, key, message, outputLength, customization);
        AssertEqual(ReferenceImplementations.Kmac(securityStrength, key, message, outputLength, customization, isXof: true), xofOutput, $"KMACXOF{securityStrength} differs from its definition with cSHAKE");
        KmacXof.HashData(securityStrength, key, message, destination, customization);
        AssertEqual(xofOutput, destination, $"KMACXOF{securityStrength}: HashData into a span");
        using var kmacXofStream = new ChunkedStream(message, options + 1);
        AssertEqual(xofOutput, KmacXof.HashData(securityStrength, key, kmacXofStream, outputLength, customization), $"KMACXOF{securityStrength}: HashData of a stream");
        using (var kmacXof = new KmacXof(securityStrength, key, customization))
        {
            AppendInChunks(kmacXof.AppendData, message, options);
            AssertEqual(xofOutput, kmacXof.GetHashAndReset(outputLength), $"KMACXOF{securityStrength}: incremental hashing");
            AppendInChunks(kmacXof.AppendData, message, options);
            AssertEqual(xofOutput, ReadInChunks(kmacXof.Read, outputLength, outputLengthByte), $"KMACXOF{securityStrength}: output read in parts");
            kmacXof.Reset();
            AppendInChunks(kmacXof.AppendData, message, options);
            var prefixLength = ((outputLength - 1) * (options >> 6) / 4) + 1;
            AssertEqual(xofOutput.AsSpan(0, prefixLength), kmacXof.GetHashAndReset(prefixLength), $"KMACXOF{securityStrength}: the output of {prefixLength} bytes is not a prefix of the output of {outputLength} bytes");
        }

        if (key.Length < 4)
            return;

        var expected = new byte[outputLength];
        if (securityStrength is 128 && Kmac128.IsSupported)
        {
            Kmac128.HashData(key, message, expected, customization);
            AssertEqual(expected, output, "KMAC128 differs from the base class library");
        }
        else if (securityStrength is 256 && Kmac256.IsSupported)
        {
            Kmac256.HashData(key, message, expected, customization);
            AssertEqual(expected, output, "KMAC256 differs from the base class library");
        }
    }

    /// <summary>
    /// The options select the security strength, the length of the output and the domain separation byte of TurboSHAKE,
    /// then come the customization string and the message. KangarooTwelve matches the tree assembled from the public
    /// TurboSHAKE; TurboSHAKE rejects a domain separation byte outside 0x01 to 0x7F, its overloads agree, and a shorter
    /// output is a prefix of a longer one. Both give the same output when the message is appended in parts or read from a
    /// stream, and when the output is read in parts.
    /// </summary>
    [FuzzTarget("hashing-kangarootwelve")]
    [FuzzSeedSource(nameof(GetKangarooTwelveSeeds))]
    internal static void KangarooTwelveOutput(byte options, byte outputLengthByte, byte domainSeparation, ReadOnlySpan<byte> data)
    {
        var outputLength = outputLengthByte | ((options & 0x30) << 4);
        var customization = ReadField(ref data);
        var message = ReadMessage(ref data);
        var securityStrength = (options & 0x01) is 0 ? 128 : 256;

        var output = KangarooTwelve.HashData(securityStrength, message, outputLength, customization);
        FuzzAssert.Equal(outputLength, output.Length, $"Length of the KT{securityStrength} output");
        AssertEqual(ReferenceImplementations.KangarooTwelve(securityStrength, message, customization, outputLength), output, $"KT{securityStrength} of {message.Length} bytes with {customization.Length} bytes of customization");

        var destination = new byte[outputLength];
        KangarooTwelve.HashData(securityStrength, message, destination, customization);
        AssertEqual(output, destination, $"KT{securityStrength}: HashData into a span");

        // The message is appended in short parts, which fill the chunks, then in parts that contain several chunks
        using var stream = new ChunkedStream(message, (options << 8) + 1);
        AssertEqual(output, KangarooTwelve.HashData(securityStrength, stream, outputLength, customization), $"KT{securityStrength}: HashData of a stream");
        var kangarooTwelve = new KangarooTwelve(securityStrength, customization);
        AppendInChunks(kangarooTwelve.AppendData, message, domainSeparation);
        AssertEqual(output, kangarooTwelve.GetHashAndReset(outputLength), $"KT{securityStrength}: incremental hashing");
        kangarooTwelve.AppendData(message.AsSpan(0, message.Length * options / 255));
        kangarooTwelve.AppendData(message.AsSpan(message.Length * options / 255));
        AssertEqual(output, ReadInChunks(kangarooTwelve.Read, outputLength, domainSeparation), $"KT{securityStrength}: message in two parts and output read in parts");

        if (domainSeparation is 0 or > 0x7F)
        {
            try
            {
                TurboShake.HashData(securityStrength, message, outputLength, domainSeparation);
                FuzzAssert.Fail($"TurboSHAKE accepted the domain separation byte 0x{domainSeparation:X2}");
            }
            catch (ArgumentOutOfRangeException)
            {
            }

            return;
        }

        var turboShake = TurboShake.HashData(securityStrength, message, outputLength, domainSeparation);
        TurboShake.HashData(securityStrength, message, destination, domainSeparation);
        AssertEqual(turboShake, destination, $"TurboSHAKE{securityStrength}: HashData into a span");

        using var turboShakeStream = new ChunkedStream(message, options + 1);
        AssertEqual(turboShake, TurboShake.HashData(securityStrength, turboShakeStream, outputLength, domainSeparation), $"TurboSHAKE{securityStrength}: HashData of a stream");
        var turboShakeInstance = new TurboShake(securityStrength, domainSeparation);
        AppendInChunks(turboShakeInstance.AppendData, message, options);
        AssertEqual(turboShake, turboShakeInstance.GetHashAndReset(outputLength), $"TurboSHAKE{securityStrength}: incremental hashing");
        AppendInChunks(turboShakeInstance.AppendData, message, options);
        AssertEqual(turboShake, ReadInChunks(turboShakeInstance.Read, outputLength, domainSeparation), $"TurboSHAKE{securityStrength}: output read in parts");

        var prefixLength = outputLength * (options >> 6) / 4;
        AssertEqual(turboShake.AsSpan(0, prefixLength), TurboShake.HashData(securityStrength, message, prefixLength, domainSeparation), $"TurboSHAKE{securityStrength}: the output of {prefixLength} bytes is not a prefix of the output of {outputLength} bytes");
    }

    /// <summary>
    /// A byte selects the size of the digest (0 and 65 are out of range), another how the message is split, then comes
    /// the message. The digest matches the reference implementation, whether it is computed in one call, into a span, or
    /// appended in parts to an instance that is reused after GetHashAndReset.
    /// </summary>
    [FuzzTarget("hashing-blake2b")]
    [FuzzSeedSource(nameof(GetBlake2bSeeds))]
    internal static void Blake2bDigest(byte hashSizeByte, byte chunking, ReadOnlySpan<byte> data)
    {
        var hashSize = hashSizeByte % (Blake2b.MaxHashSize + 2);
        var message = ReadMessage(ref data);

        if (hashSize is < 1 or > Blake2b.MaxHashSize)
        {
            AssertThrows<ArgumentOutOfRangeException>(() => Blake2b.HashData(message, hashSize), $"BLAKE2b accepted a digest of {hashSize} bytes");
            AssertThrows<ArgumentOutOfRangeException>(() => _ = new Blake2b(hashSize), $"BLAKE2b accepted a digest of {hashSize} bytes");
            AssertThrows<ArgumentOutOfRangeException>(() => Blake2b.HashData(message, new byte[hashSize]), $"BLAKE2b accepted a destination of {hashSize} bytes");
            return;
        }

        var expected = ReferenceImplementations.Blake2b(message, hashSize);
        AssertEqual(expected, Blake2b.HashData(message, hashSize), $"BLAKE2b-{hashSize * 8} of {message.Length} bytes");

        var destination = new byte[hashSize];
        Blake2b.HashData(message, destination);
        AssertEqual(expected, destination, $"BLAKE2b-{hashSize * 8}: HashData into a span");

        using var blake2b = new Blake2b(hashSize);
        FuzzAssert.Equal(hashSize, blake2b.HashSize, "HashSize");
        for (var round = 0; round < 2; round++)
        {
            AppendInChunks(blake2b.AppendData, message, chunking);
            if (round is 0)
            {
                AssertEqual(expected, blake2b.GetHashAndReset(), $"BLAKE2b-{hashSize * 8}: incremental hashing");
            }
            else
            {
                blake2b.GetHashAndReset(destination);
                AssertEqual(expected, destination, $"BLAKE2b-{hashSize * 8}: incremental hashing after GetHashAndReset");
            }
        }

        if (hashSize < Blake2b.MaxHashSize)
        {
            AssertThrows<ArgumentException>(() => blake2b.GetHashAndReset(new byte[hashSize + 1]), "GetHashAndReset accepted a destination of another length");
        }
    }

    /// <summary>
    /// A byte selects the size of the digest, another how the message is split, then come the key, the salt, the
    /// personalization string and the message. The fields that are too long are rejected; otherwise, the digest matches the
    /// reference implementation, whether it is computed in one call, into a span, from a stream, or appended in parts to an
    /// instance that is reused after GetHashAndReset.
    /// </summary>
    [FuzzTarget("hashing-blake2b-keyed")]
    [FuzzSeedSource(nameof(GetBlake2bKeyedSeeds))]
    internal static void Blake2bKeyedDigest(byte hashSizeByte, byte chunking, ReadOnlySpan<byte> data)
    {
        var hashSize = (hashSizeByte % Blake2b.MaxHashSize) + 1;
        var key = ReadField(ref data).ToArray();
        var salt = ReadField(ref data).ToArray();
        var personalization = ReadField(ref data).ToArray();
        var message = ReadMessage(ref data);

        if (key.Length > Blake2b.MaxKeySize || salt.Length > Blake2b.MaxSaltSize || personalization.Length > Blake2b.MaxPersonalizationSize)
        {
            AssertThrows<ArgumentOutOfRangeException>(() => new Blake2b(hashSize, key, salt, personalization).Dispose(), "BLAKE2b accepted a parameter that is too long");
            AssertThrows<ArgumentOutOfRangeException>(() => Blake2b.HashData(message, hashSize, key, salt, personalization), "HashData accepted a parameter that is too long");
            return;
        }

        var description = $"BLAKE2b-{hashSize * 8} of {message.Length} bytes with key={key.Length}, salt={salt.Length}, personalization={personalization.Length}";
        var expected = ReferenceImplementations.Blake2b(message, hashSize, key, salt, personalization);
        AssertEqual(expected, Blake2b.HashData(message, hashSize, key, salt, personalization), description);

        var destination = new byte[hashSize];
        Blake2b.HashData(message, destination, key, salt, personalization);
        AssertEqual(expected, destination, $"{description}: HashData into a span");
        using var stream = new ChunkedStream(message, chunking + 1);
        AssertEqual(expected, Blake2b.HashData(stream, hashSize, key, salt, personalization), $"{description}: HashData of a stream");

        using var blake2b = new Blake2b(hashSize, key, salt, personalization);
        for (var round = 0; round < 2; round++)
        {
            AppendInChunks(blake2b.AppendData, message, chunking);
            AssertEqual(expected, blake2b.GetHashAndReset(), $"{description}: incremental hashing (round {round})");
        }

        // An empty key is no key
        if (key.Length is 0 && salt.Length is 0 && personalization.Length is 0)
        {
            AssertEqual(expected, Blake2b.HashData(message, hashSize), $"{description}: the overload without parameters");
        }
    }

    /// <summary>
    /// The options select the type, the version, the degree of parallelism, the memory size, the number of passes and the
    /// length of the tag, some of them out of range, then come the password, the salt, the secret and the associated
    /// data. A parameter out of the range of RFC 9106 throws ArgumentOutOfRangeException from both overloads; otherwise
    /// both overloads give the tag of the reference implementation, whatever the number of threads.
    /// </summary>
    [FuzzTarget("hashing-argon2")]
    [FuzzSeedSource(nameof(GetArgon2Seeds))]
    internal static void Argon2Tag(byte typeAndVersion, byte parallelismByte, byte memorySizeInKiB, byte passesByte, byte outputLength, ReadOnlySpan<byte> data)
    {
        var parallelism = parallelismByte % 5;
        var passes = passesByte % 4;
        var password = ReadField(ref data);
        var salt = ReadField(ref data);
        var secret = ReadField(ref data);
        var associatedData = data;

        var type = (Argon2Type)(typeAndVersion & 0x03);
        var version = ((typeAndVersion >> 2) & 0x03) switch
        {
            0 => Argon2Version.Version10,
            1 => Argon2Version.Version13,
            _ => (Argon2Version)(typeAndVersion >> 4),
        };

        var isValid = Enum.IsDefined(type)
            && Enum.IsDefined(version)
            && parallelism >= 1
            && passes >= 1
            && outputLength >= Argon2.MinOutputLength
            && memorySizeInKiB >= 8 * parallelism;
        var description = $"Argon2 type={(int)type} version=0x{(int)version:X2} p={parallelism} m={memorySizeInKiB} t={passes} T={outputLength}";

        byte[]? tag = null;
        try
        {
            tag = Argon2.DeriveBytes(type, password, salt, parallelism, memorySizeInKiB, passes, outputLength, secret, associatedData, version);
        }
        catch (ArgumentOutOfRangeException) when (!isValid)
        {
        }

        FuzzAssert.Equal(isValid, tag is not null, $"{description}: accepted by DeriveBytes");

        var destination = new byte[outputLength];
        try
        {
            Argon2.DeriveBytes(type, password, salt, parallelism, memorySizeInKiB, passes, destination, secret, associatedData, version);
        }
        catch (ArgumentOutOfRangeException) when (!isValid)
        {
            return;
        }

        FuzzAssert.True(isValid && tag is not null, $"{description} is accepted by DeriveBytes into a span");
        FuzzAssert.Equal(outputLength, tag.Length, $"{description}: length of the tag");
        AssertEqual(tag, destination, $"{description}: DeriveBytes into a span");
        AssertEqual(ReferenceImplementations.Argon2(type, version, password, salt, parallelism, memorySizeInKiB, passes, outputLength, secret, associatedData), tag, $"{description}: the tag differs from the reference implementation");

        var maxDegreeOfParallelism = (parallelismByte / 5 % 6) + 1;
        AssertEqual(tag, Argon2.DeriveBytes(type, password, salt, parallelism, memorySizeInKiB, passes, outputLength, maxDegreeOfParallelism, secret, associatedData, version), $"{description}: another tag with {maxDegreeOfParallelism} threads");
    }

    /// <summary>
    /// The first three bytes select the parameters given to NeedsRehash and the maximums given to Verify, then come a password
    /// up to a NUL byte and a hash. Every overload of TryParseHash and ParseHash agrees with a reference parser of the format;
    /// NeedsRehash compares the costs; Verify never throws, rejects a hash above the maximums without computing it, and
    /// otherwise agrees with the tag of the reference implementation; and a hash created by HashPassword is read back.
    /// </summary>
    [FuzzTarget("hashing-argon2-parse")]
    [FuzzSeedSource(nameof(GetArgon2ParseSeeds))]
    [FuzzDictionary(nameof(Argon2Tokens))]
    internal static void Argon2Parse(byte memorySizeByte, byte passesByte, byte options, ReadOnlySpan<byte> data)
    {
        var password = FuzzText.Decode(FuzzReader.ReadUntil(ref data, 0));
        var hash = FuzzText.Decode(data);
        var parallelism = (options & 0x03) + 1;
        var memorySizeInKiB = (8 * parallelism) + memorySizeByte;
        var passes = (passesByte & 0x03) + 1;
        var type = (Argon2Type)((options >> 2) % 3);
        var secret = (options & 0x80) is 0 ? [] : new byte[] { options };

        var isValid = ReferenceImplementations.TryParseArgon2Hash(hash, out var expectedInfo, out var salt, out var tag);
        FuzzAssert.Equal(isValid, Argon2.TryParseHash(hash, out var info), $"TryParseHash({FuzzAssert.Format(hash)})");
        FuzzAssert.Equal(isValid, Argon2.TryParseHash(hash.AsSpan(), out var spanInfo), $"TryParseHash(ReadOnlySpan<char>) on {FuzzAssert.Format(hash)}");
        FuzzAssert.Equal(info, spanInfo, "TryParseHash(string) and TryParseHash(ReadOnlySpan<char>) give different results");
        if (!isValid)
        {
            FuzzAssert.Equal(default, info, "The result of TryParseHash for an invalid hash");
            AssertThrows<FormatException>(() => Argon2.ParseHash(hash), $"ParseHash accepted {FuzzAssert.Format(hash)}");
            AssertThrows<FormatException>(() => Argon2.NeedsRehash(hash, memorySizeInKiB, passes, parallelism, type), $"NeedsRehash accepted {FuzzAssert.Format(hash)}");
            FuzzAssert.False(Argon2.Verify(password, hash, int.MaxValue, int.MaxValue, secret), $"Verify accepted the invalid hash {FuzzAssert.Format(hash)}");
        }
        else
        {
            FuzzAssert.Equal(expectedInfo, info, $"Parsed information of {FuzzAssert.Format(hash)}");
            FuzzAssert.Equal(info, Argon2.ParseHash(hash), "ParseHash and TryParseHash disagree");

            var cost = new BigInteger(info.MemorySizeInKiB) * info.Passes;
            var desiredCost = new BigInteger(memorySizeInKiB) * passes;
            var needsRehash = cost < desiredCost
                || (cost == desiredCost && (info.MemorySizeInKiB < memorySizeInKiB || info.Type != type || info.Version is Argon2Version.Version10));
            FuzzAssert.Equal(needsRehash, Argon2.NeedsRehash(hash, memorySizeInKiB, passes, parallelism, type), $"NeedsRehash({FuzzAssert.Format(hash)}, m={memorySizeInKiB}, t={passes}, p={parallelism}, {type})");

            // At most 291 KiB and 4 passes are computed: a hash above the maximums would time out
            var isComputed = info.MemorySizeInKiB <= memorySizeInKiB && info.Passes <= passes;
            var expected = isComputed
                && IsValidUtf16(password)
                && ReferenceImplementations.Argon2(info.Type, info.Version, Encoding.UTF8.GetBytes(password), salt, info.Parallelism, info.MemorySizeInKiB, info.Passes, tag.Length, secret, []).AsSpan().SequenceEqual(tag);
            FuzzAssert.Equal(expected, Argon2.Verify(password, hash, memorySizeInKiB, passes, secret), $"Verify({FuzzAssert.Format(password)}, {FuzzAssert.Format(hash)}, m={memorySizeInKiB}, t={passes})");
            FuzzAssert.Equal(expected, Argon2.Verify(password.AsSpan(), hash.AsSpan(), memorySizeInKiB, passes, secret, maxDegreeOfParallelism: 2), "Verify(ReadOnlySpan<char>) with two threads");
        }

        if (!IsValidUtf16(password))
        {
            AssertThrows<ArgumentException>(() => Argon2.HashPassword(password, memorySizeInKiB, passes, parallelism, type, secret), $"HashPassword accepted the password {FuzzAssert.Format(password)}, which UTF-8 cannot encode");
            return;
        }

        var created = Argon2.HashPassword(password, memorySizeInKiB, passes, parallelism, type, secret);
        FuzzAssert.True(ReferenceImplementations.TryParseArgon2Hash(created, out var createdInfo, out var createdSalt, out var createdTag), $"HashPassword gives the invalid hash {FuzzAssert.Format(created)}");
        FuzzAssert.Equal(new Argon2HashInfo(type, Argon2Version.Version13, memorySizeInKiB, passes, parallelism), createdInfo, $"Parameters of {FuzzAssert.Format(created)}");
        FuzzAssert.Equal(16, createdSalt.Length, "Length of the salt");
        FuzzAssert.Equal(32, createdTag.Length, "Length of the tag");
        FuzzAssert.False(Argon2.NeedsRehash(created, memorySizeInKiB, passes, parallelism, type), $"NeedsRehash({FuzzAssert.Format(created)}) with its own parameters");
        FuzzAssert.True(Argon2.Verify(password, created, memorySizeInKiB, passes, secret), $"Verify rejects the hash {FuzzAssert.Format(created)} of {FuzzAssert.Format(password)}");
        FuzzAssert.False(Argon2.Verify(password + "x", created, memorySizeInKiB, passes, secret), $"Verify accepts another password for {FuzzAssert.Format(created)}");
    }

    /// <summary>
    /// The first byte selects the work factor and the revision given to NeedsRehash, then come a password up to a NUL byte
    /// and a hash. Every overload of TryParseHash and ParseHash agrees with a reference parser of the format; NeedsRehash
    /// compares the parsed revision and work factor; Verify never throws, except NotSupportedException for "$2x$", and
    /// rejects a hash above the maximum work factor given to it without computing it; and hashing the password with the
    /// hash as the salt keeps its revision, work factor and salt.
    /// </summary>
    [FuzzTarget("hashing-bcrypt-parse")]
    [FuzzSeedSource(nameof(GetBcryptParseSeeds))]
    [FuzzDictionary(nameof(BcryptTokens))]
    internal static void BcryptParse(byte options, ReadOnlySpan<byte> data)
    {
        var password = FuzzText.Decode(FuzzReader.ReadUntil(ref data, 0));
        var hash = FuzzText.Decode(data);

        var isValid = ReferenceImplementations.TryParseBcryptHash(hash, out var expectedVersion, out var expectedWorkFactor);
        var parsed = Bcrypt.TryParseHash(hash, out var info);
        FuzzAssert.Equal(isValid, parsed, $"TryParseHash({FuzzAssert.Format(hash)})");
        FuzzAssert.Equal(parsed, Bcrypt.TryParseHash(hash.AsSpan(), out var spanInfo), $"TryParseHash(string) and TryParseHash(ReadOnlySpan<char>) disagree on {FuzzAssert.Format(hash)}");
        FuzzAssert.Equal(info, spanInfo, "TryParseHash(string) and TryParseHash(ReadOnlySpan<char>) give different results");

        var rehashWorkFactor = Bcrypt.MinWorkFactor + (options & 0x1F);
        var rehashVersion = BcryptVersions[(options >> 5) % BcryptVersions.Length];
        if (!parsed)
        {
            AssertThrows<FormatException>(() => Bcrypt.ParseHash(hash), $"ParseHash accepted {FuzzAssert.Format(hash)}");
            AssertThrows<FormatException>(() => Bcrypt.ParseHash(hash.AsSpan()), $"ParseHash(ReadOnlySpan<char>) accepted {FuzzAssert.Format(hash)}");
            if (rehashWorkFactor <= Bcrypt.MaxWorkFactor && rehashVersion is not (BcryptVersion.Revision2 or BcryptVersion.Revision2X))
            {
                AssertThrows<FormatException>(() => Bcrypt.NeedsRehash(hash, rehashWorkFactor, rehashVersion), $"NeedsRehash accepted {FuzzAssert.Format(hash)}");
            }

            FuzzAssert.False(Bcrypt.Verify(password, hash), $"Verify accepted the invalid hash {FuzzAssert.Format(hash)}");
            FuzzAssert.False(Bcrypt.Verify(password.AsSpan(), hash.AsSpan()), $"Verify(ReadOnlySpan<char>) accepted the invalid hash {FuzzAssert.Format(hash)}");
            if (rehashWorkFactor <= Bcrypt.MaxWorkFactor)
            {
                FuzzAssert.False(Bcrypt.Verify(password, hash, rehashWorkFactor), $"Verify(maxWorkFactor: {rehashWorkFactor}) accepted the invalid hash {FuzzAssert.Format(hash)}");
            }
            else
            {
                AssertThrows<ArgumentOutOfRangeException>(() => Bcrypt.Verify(password, hash, rehashWorkFactor), $"Verify accepted the maximum work factor {rehashWorkFactor}");
            }

            return;
        }

        FuzzAssert.Equal(expectedVersion, info.Version, $"Revision of {FuzzAssert.Format(hash)}");
        FuzzAssert.Equal(expectedWorkFactor, info.WorkFactor, $"Work factor of {FuzzAssert.Format(hash)}");
        FuzzAssert.Equal(info, Bcrypt.ParseHash(hash), "ParseHash and TryParseHash disagree");
        FuzzAssert.Equal(info, Bcrypt.ParseHash(hash.AsSpan()), "ParseHash(ReadOnlySpan<char>) and TryParseHash disagree");

        if (rehashWorkFactor > Bcrypt.MaxWorkFactor)
        {
            AssertThrows<ArgumentOutOfRangeException>(() => Bcrypt.NeedsRehash(hash, rehashWorkFactor, rehashVersion), $"NeedsRehash accepted the work factor {rehashWorkFactor}");
        }
        else if (rehashVersion is BcryptVersion.Revision2 or BcryptVersion.Revision2X)
        {
            AssertThrows<NotSupportedException>(() => Bcrypt.NeedsRehash(hash, rehashWorkFactor, rehashVersion), $"NeedsRehash accepted {rehashVersion}, which cannot be generated");
        }
        else
        {
            // The revisions 2b and 2y are the same algorithm; a hash with a higher work factor is only replaced when it
            // cannot be verified
            var isSameRevision = info.Version == rehashVersion || (info.Version is BcryptVersion.Revision2B or BcryptVersion.Revision2Y && rehashVersion is BcryptVersion.Revision2B or BcryptVersion.Revision2Y);
            var expected = info.Version is BcryptVersion.Revision2X
                || info.WorkFactor < rehashWorkFactor
                || (info.WorkFactor == rehashWorkFactor && !isSameRevision);
            FuzzAssert.Equal(expected, Bcrypt.NeedsRehash(hash, rehashWorkFactor, rehashVersion), $"NeedsRehash({FuzzAssert.Format(hash)}, {rehashWorkFactor}, {rehashVersion})");
            FuzzAssert.Equal(expected, Bcrypt.NeedsRehash(hash.AsSpan(), rehashWorkFactor, rehashVersion), $"NeedsRehash(ReadOnlySpan<char>) on {FuzzAssert.Format(hash)}");
        }

        // A hash above the limit is rejected before it is computed, even "$2x$": a work factor of 31 would time out
        if (rehashWorkFactor <= Bcrypt.MaxWorkFactor && info.WorkFactor > rehashWorkFactor)
        {
            FuzzAssert.False(Bcrypt.Verify(password, hash, rehashWorkFactor), $"Verify(maxWorkFactor: {rehashWorkFactor}) accepted {FuzzAssert.Format(hash)}");
            FuzzAssert.False(Bcrypt.Verify(password.AsSpan(), hash.AsSpan(), rehashWorkFactor), $"Verify(ReadOnlySpan<char>, maxWorkFactor: {rehashWorkFactor}) accepted {FuzzAssert.Format(hash)}");
        }

        if (info.WorkFactor > MaxBcryptWorkFactor)
            return;

        if (info.Version is BcryptVersion.Revision2X)
        {
            AssertThrows<NotSupportedException>(() => Bcrypt.Verify(password, hash), "Verify accepted a $2x$ hash");
            AssertThrows<NotSupportedException>(() => Bcrypt.Verify(password, hash, info.WorkFactor), "Verify(maxWorkFactor) accepted a $2x$ hash");
            AssertThrows<NotSupportedException>(() => Bcrypt.HashPassword(password, hash), "HashPassword accepted a $2x$ salt");
            return;
        }

        var verified = Bcrypt.Verify(password, hash);
        FuzzAssert.Equal(verified, Bcrypt.Verify(password.AsSpan(), hash.AsSpan()), "Verify(string) and Verify(ReadOnlySpan<char>) disagree");
        FuzzAssert.Equal(verified, Bcrypt.Verify(password, hash, info.WorkFactor), "Verify and Verify(maxWorkFactor) disagree when the hash is at the limit");
        if (!IsValidUtf16(password))
        {
            FuzzAssert.False(verified, "Verify accepted a password that UTF-8 cannot encode");
            return;
        }

        if (password.Contains('\0', StringComparison.Ordinal))
        {
            AssertThrows<ArgumentException>(() => Bcrypt.HashPassword(password, hash), $"HashPassword accepted the password {FuzzAssert.Format(password)}, which contains a NUL character");
            return;
        }

        // The prefix "$2y$05$" and the 22 characters of salt
        var rehashed = Bcrypt.HashPassword(password, hash);
        var saltLength = hash.Length - 31;
        FuzzAssert.Equal(hash[..saltLength], rehashed[..saltLength], $"Hashing {FuzzAssert.Format(password)} with the salt of {FuzzAssert.Format(hash)} changes the salt");
        FuzzAssert.Equal(verified, string.Equals(hash, rehashed, StringComparison.Ordinal), $"Verify({FuzzAssert.Format(password)}, {FuzzAssert.Format(hash)}) disagrees with HashPassword, which gives {FuzzAssert.Format(rehashed)}");
        FuzzAssert.True(Bcrypt.Verify(password, rehashed), $"Verify rejects the hash {FuzzAssert.Format(rehashed)} of {FuzzAssert.Format(password)}");
    }

    /// <summary>
    /// The first byte selects the revision and the work factor, then come 16 bytes of salt and the password. The hash
    /// keeps the salt, parses back, verifies, does not need a rehash, has the same digest in the revisions 2a, 2b and 2y,
    /// and only depends on the first 72 bytes of the password. "$2x$" is rejected, and so is a password that contains a NUL
    /// character or that UTF-8 cannot encode.
    /// </summary>
    [FuzzTarget("hashing-bcrypt-hash")]
    [FuzzSeedSource(nameof(GetBcryptHashSeeds))]
    internal static void BcryptHash(byte options, ReadOnlySpan<byte> data)
    {
        Span<byte> saltBytes = stackalloc byte[16];
        var salt = data[..Math.Min(16, data.Length)];
        salt.CopyTo(saltBytes);
        data = data[salt.Length..];
        var password = FuzzText.Decode(data);

        var version = BcryptVersions[options % BcryptVersions.Length];
        var workFactor = Bcrypt.MinWorkFactor + ((options >> 3) & 0x01);
        var revision = version switch
        {
            BcryptVersion.Revision2 => "2",
            BcryptVersion.Revision2A => "2a",
            BcryptVersion.Revision2B => "2b",
            BcryptVersion.Revision2X => "2x",
            _ => "2y",
        };
        var saltPrefix = $"${revision}${workFactor:D2}$";
        var saltText = saltPrefix + ReferenceImplementations.EncodeBcryptSalt(saltBytes);

        if (version is BcryptVersion.Revision2X)
        {
            AssertThrows<NotSupportedException>(() => Bcrypt.HashPassword(password, saltText), "HashPassword accepted a $2x$ salt");
            AssertThrows<NotSupportedException>(() => Bcrypt.HashPassword(password, workFactor, version), "HashPassword accepted the $2x$ revision");
            return;
        }

        if (!IsValidUtf16(password) || password.Contains('\0', StringComparison.Ordinal))
        {
            AssertThrows<ArgumentException>(() => Bcrypt.HashPassword(password, saltText), $"HashPassword accepted the password {FuzzAssert.Format(password)}, which contains a NUL character or that UTF-8 cannot encode");
            return;
        }

        var hash = Bcrypt.HashPassword(password, saltText);
        FuzzAssert.True(hash.StartsWith(saltText, StringComparison.Ordinal), $"The hash {FuzzAssert.Format(hash)} does not start with its salt {FuzzAssert.Format(saltText)}");
        FuzzAssert.Equal(hash, Bcrypt.HashPassword(password.AsSpan(), saltText.AsSpan()), "HashPassword(string) and HashPassword(ReadOnlySpan<char>) disagree");
        FuzzAssert.True(Bcrypt.TryParseHash(hash, out var info), $"TryParseHash rejects the hash {FuzzAssert.Format(hash)}");
        FuzzAssert.Equal(new BcryptHashInfo(version, workFactor), info, $"Parsed information of {FuzzAssert.Format(hash)}");
        if (version is not BcryptVersion.Revision2)
        {
            FuzzAssert.False(Bcrypt.NeedsRehash(hash, workFactor, version), $"NeedsRehash({FuzzAssert.Format(hash)}) with its own settings");
        }

        FuzzAssert.True(Bcrypt.Verify(password, hash), $"Verify rejects the hash {FuzzAssert.Format(hash)} of {FuzzAssert.Format(password)}");
        FuzzAssert.True(Bcrypt.Verify(password.AsSpan(), hash.AsSpan()), $"Verify(ReadOnlySpan<char>) rejects the hash {FuzzAssert.Format(hash)}");

        // The revisions 2a, 2b and 2y append a NUL byte to the password, then use its first 72 bytes: they only differ by
        // their name. The revision 2 uses the password as it is, repeated to fill the key.
        var passwordLength = Encoding.UTF8.GetByteCount(password);
        FuzzAssert.Equal(passwordLength > Bcrypt.MaxPasswordLengthInBytes, Bcrypt.IsPasswordTruncated(password), $"IsPasswordTruncated({FuzzAssert.Format(password)})");
        if (version is not BcryptVersion.Revision2)
        {
            var digest = hash[saltText.Length..];
            foreach (var other in (string[])["2a", "2b", "2y"])
            {
                var otherHash = Bcrypt.HashPassword(password, $"${other}{saltText[(revision.Length + 1)..]}");
                FuzzAssert.Equal(digest, otherHash[saltText.Length..], $"The digests of {FuzzAssert.Format(password)} in the revisions {revision} and {other} differ");
            }

            FuzzAssert.Equal(passwordLength >= Bcrypt.MaxPasswordLengthInBytes, Bcrypt.Verify(password + "x", hash), $"Verifying {FuzzAssert.Format(password + "x")} against the hash of {FuzzAssert.Format(password)}");
        }
        else if (passwordLength >= Bcrypt.MaxPasswordLengthInBytes)
        {
            FuzzAssert.True(Bcrypt.Verify(password + "x", hash), "The revision 2 uses more than 72 bytes of the password");
        }
    }

    private delegate void AppendAction(ReadOnlySpan<byte> data);

    private delegate void ReadAction(Span<byte> destination);

    private static void AppendInChunks(AppendAction append, byte[] message, byte chunking)
    {
        var offset = 0;
        for (var i = 0; offset < message.Length; i++)
        {
            var length = Math.Min(GetChunkLength(chunking, i), message.Length - offset);
            append(message.AsSpan(offset, length));
            offset += length;
        }
    }

    private static byte[] ReadInChunks(ReadAction read, int outputLength, byte chunking)
    {
        var output = new byte[outputLength];
        var offset = 0;
        for (var i = 0; offset < outputLength; i++)
        {
            var length = Math.Min(GetChunkLength(chunking, i), outputLength - offset);
            read(output.AsSpan(offset, length));
            offset += length;
        }

        return output;
    }

    private static void AppendInChunks(Shake shake, byte[] message, byte chunking, bool appendBytes)
    {
        var offset = 0;
        for (var i = 0; offset < message.Length; i++)
        {
            var length = Math.Min(GetChunkLength(chunking, i), message.Length - offset);
            if (appendBytes && length is 1)
            {
                shake.AppendData(message[offset]);
            }
            else
            {
                shake.AppendData(message.AsSpan(offset, length));
            }

            offset += length;
        }
    }

    private static byte[] ReadInChunks(Shake shake, int outputLength, int chunking, bool readBytes)
    {
        var output = new byte[outputLength];
        var offset = 0;
        for (var i = 0; offset < outputLength; i++)
        {
            var length = Math.Min(GetChunkLength((byte)chunking, i), outputLength - offset);
            if (readBytes && length is 1)
            {
                output[offset] = shake.ReadByte();
            }
            else
            {
                shake.Read(output.AsSpan(offset, length));
            }

            offset += length;
        }

        return output;
    }

    /// <summary>Gets the length of the part <paramref name="index"/> of a split: the parts cycle through <see cref="ChunkLengths"/> from a position the input selects.</summary>
    private static int GetChunkLength(byte chunking, int index) => ChunkLengths[(chunking + (index * ((chunking >> 4) | 1))) % ChunkLengths.Length];

    /// <summary>Reads a length (1 byte) and that many bytes, or what remains.</summary>
    private static ReadOnlySpan<byte> ReadField(ref ReadOnlySpan<byte> data)
    {
        var length = Math.Min(FuzzReader.ReadByte(ref data), data.Length);
        var field = data[..length];
        data = data[length..];
        return field;
    }

    /// <summary>
    /// Reads the length of the message (2 bytes, big-endian), then the message: the rest of the input repeated to that
    /// length (zeros when the rest is empty), or the rest as it is when the length is 0.
    /// </summary>
    private static byte[] ReadMessage(ref ReadOnlySpan<byte> data)
    {
        var length = (FuzzReader.ReadByte(ref data) << 8) | FuzzReader.ReadByte(ref data);
        var pattern = data;
        data = default;
        if (length is 0)
            return pattern.ToArray();

        var message = new byte[length];
        if (!pattern.IsEmpty)
        {
            for (var offset = 0; offset < length; offset += pattern.Length)
            {
                pattern[..Math.Min(pattern.Length, length - offset)].CopyTo(message.AsSpan(offset));
            }
        }

        return message;
    }

    private static void AssertEqual(ReadOnlySpan<byte> expected, ReadOnlySpan<byte> actual, string message)
    {
        if (!expected.SequenceEqual(actual))
        {
            FuzzAssert.Fail($"{message}{Environment.NewLine}Expected: {Convert.ToHexString(expected)}{Environment.NewLine}Actual:   {Convert.ToHexString(actual)}");
        }
    }

    private static void AssertThrows<TException>(Action action, string message)
        where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException)
        {
            return;
        }

        FuzzAssert.Fail(message);
    }

    private static bool IsValidUtf16(string value)
    {
        return System.Text.Unicode.Utf8.FromUtf16(value, new byte[Encoding.UTF8.GetMaxByteCount(value.Length)], out _, out _, replaceInvalidSequences: false) is System.Buffers.OperationStatus.Done;
    }

    /// <summary>Builds a seed of the targets that read option bytes, length-prefixed fields, then a message.</summary>
    private static (string Name, byte[] Data) Seed(string name, ReadOnlySpan<byte> options, ReadOnlySpan<byte[]> fields, ReadOnlySpan<byte> message, ushort repeatTo = 0)
    {
        var bytes = new List<byte>(options.Length + message.Length + 2);
        bytes.AddRange(options);
        foreach (var field in fields)
        {
            bytes.Add((byte)field.Length);
            bytes.AddRange(field);
        }

        bytes.Add((byte)(repeatTo >> 8));
        bytes.Add((byte)repeatTo);
        bytes.AddRange(message);
        return (name, bytes.ToArray());
    }

    private static IEnumerable<(string Name, byte[] Data)> GetChecksumSeeds()
    {
        yield return Seed("empty", [0], [], []);
        yield return Seed("text", [0x80], [], "The quick brown fox jumps over the lazy dog"u8);
        yield return Seed("vector-blocks", [0x47], [], "0123456789abcdef"u8, 200);
        yield return Seed("folded-blocks-and-tail", [0x5A], [], "0123456789abcdef"u8, 271);
        yield return Seed("wide-vector-blocks", [0x9B], [], "The quick brown fox jumps over the lazy dog"u8, 1000);
        yield return Seed("ones-adler-interval", [0x13], [], [0xFF], 5553);
        yield return Seed("ones-long", [0xFE], [], [0xFF], 65535);
        yield return Seed("zeros", [0x31], [], [], 4096);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetMessageSeeds()
    {
        for (byte size = 0; size < 4; size++)
        {
            yield return Seed(string.Create(CultureInfo.InvariantCulture, $"empty-{size}"), [size], [], []);
            yield return Seed(string.Create(CultureInfo.InvariantCulture, $"abc-{size}"), [(byte)(size | 0x04)], [], "abc"u8);
            yield return Seed(string.Create(CultureInfo.InvariantCulture, $"long-{size}"), [size], [], [0xA3], 200);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetShakeSeeds()
    {
        yield return Seed("shake128-empty", [0x00, 32, 0x00], [[], []], []);
        yield return Seed("shake256-abc", [0x07, 64, 0x35], [[], []], "abc"u8);
        yield return Seed("shake128-long-output", [0x30, 0xFF, 0xA7], [[], []], [0xA3], 200);
        yield return Seed("cshake128-email", [0x02, 32, 0x12], [[], "Email Signature"u8.ToArray()], [0x00, 0x01, 0x02, 0x03]);
        yield return Seed("cshake256-function", [0x15, 64, 0x6E], ["KMAC"u8.ToArray(), "My Tagged Application"u8.ToArray()], [0xA3], 1600);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetKmacSeeds()
    {
        var key = Enumerable.Range(0x40, 32).Select(value => (byte)value).ToArray();
        yield return Seed("kmac128", [0x00, 32], [key, []], [0x00, 0x01, 0x02, 0x03]);
        yield return Seed("kmac128-customization", [0x00, 32], [key, "My Tagged Application"u8.ToArray()], [0x00, 0x01, 0x02, 0x03]);
        yield return Seed("kmac256-long", [0x01, 64], [key, "My Tagged Application"u8.ToArray()], [0xA3], 200);
        yield return Seed("kmac256-empty-key", [0x11, 7], [[], []], "abc"u8);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetKangarooTwelveSeeds()
    {
        yield return Seed("kt128-empty", [0x00, 32, 0x1F], [[]], []);
        yield return Seed("kt256-customization", [0x01, 64, 0x01], ["customization"u8.ToArray()], "abc"u8);
        yield return Seed("kt128-one-chunk", [0x40, 32, 0x7F], [[]], [0xFB], 8191);
        yield return Seed("kt128-two-chunks", [0x80, 32, 0x0B], [[0x01]], Enumerable.Range(0, 251).Select(value => (byte)value).ToArray(), 8192);
        yield return Seed("kt256-chunks", [0xF1, 0xFF, 0x80], ["C"u8.ToArray()], Enumerable.Range(0, 251).Select(value => (byte)value).ToArray(), 8192 * 3 + 7);
        yield return Seed("turboshake-zero-domain", [0x00, 16, 0x00], [[]], "abc"u8);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetBlake2bSeeds()
    {
        yield return Seed("empty", [64, 0], [], []);
        yield return Seed("abc", [64, 0x11], [], "abc"u8);
        yield return Seed("blake2b-256", [32, 0x22], [], "The quick brown fox jumps over the lazy dog"u8);
        yield return Seed("one-block", [20, 0x03], [], [0x61], 128);
        yield return Seed("blocks", [1, 0x5C], [], [0x61], 1025);
        yield return Seed("invalid-size", [0, 0], [], "abc"u8);
        yield return Seed("too-large-size", [65, 0], [], "abc"u8);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetBlake2bKeyedSeeds()
    {
        var key = Enumerable.Range(0, 64).Select(value => (byte)value).ToArray();
        yield return Seed("empty", [63, 0], [[], [], []], []);
        yield return Seed("key-only", [63, 0], [key, [], []], []);
        yield return Seed("key-and-message", [31, 0x11], [key[..16], [], []], "abc"u8);
        yield return Seed("all-parameters", [63, 0x22], [key[..1], "0123456789abcdef"u8.ToArray(), "My Application!!"u8.ToArray()], [0x61], 128);
        yield return Seed("short-parameters", [19, 0x5C], [[], "salt"u8.ToArray(), "app"u8.ToArray()], [0x61], 1025);
        yield return Seed("too-long-key", [63, 0], [[.. key, 0], [], []], []);
        yield return Seed("too-long-salt", [63, 0], [[], key[..17], []], []);
        yield return Seed("too-long-personalization", [63, 0], [[], [], key[..17]], []);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetArgon2ParseSeeds()
    {
        const string Valid = "$argon2id$v=19$m=64,t=2,p=2$c29tZXNhbHQ$";
        var tag = Convert.ToBase64String(ReferenceImplementations.Argon2(Argon2Type.Argon2id, Argon2Version.Version13, "password"u8, "somesalt"u8, 2, 64, 2, 32, [], [])).TrimEnd('=');
        yield return FuzzSeed.FromText("valid", [64, 2, 1], "password\0" + Valid + tag);
        yield return FuzzSeed.FromText("wrong-password", [64, 2, 9], "drowssap\0" + Valid + tag);
        yield return FuzzSeed.FromText("above-the-maximums", [0, 0, 0], "password\0" + Valid + tag);
        yield return FuzzSeed.FromText("other-secret", [64, 2, 0x81], "password\0" + Valid + tag);
        yield return FuzzSeed.FromText("without-version", [64, 2, 5], "password\0$argon2i$m=65536,t=2,p=1$c29tZXNhbHQ$9sTbSlTio3Biev89thdrlKKiCaYsjjYVJxGAL3swxpQ");
        yield return FuzzSeed.FromText("version10", [64, 2, 0], "password\0$argon2d$v=16$m=8,t=1,p=1$c29tZXNhbHQ$AAAAAA");
        yield return FuzzSeed.FromText("not-canonical-base64", [64, 2, 0], "password\0$argon2id$v=19$m=8,t=1,p=1$c29tZXNhbHR$AAAAAA");
        yield return FuzzSeed.FromText("padded-base64", [64, 2, 0], "password\0$argon2id$v=19$m=8,t=1,p=1$c29tZXNhbHQ=$AAAAAA==");
        yield return FuzzSeed.FromText("large-parameters", [0xFF, 3, 3], "password\0$argon2id$v=19$m=2147483647,t=2147483647,p=16777215$c29tZXNhbHQ$AAAAAA");
        yield return FuzzSeed.FromText("too-large-memory", [0xFF, 3, 3], "password\0$argon2id$v=19$m=2147483648,t=1,p=1$c29tZXNhbHQ$AAAAAA");
        yield return FuzzSeed.FromText("empty", [0, 0, 0], "");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetArgon2Seeds()
    {
        // type | version << 2, p, m, t, T, then password, salt, secret and associated data
        var password = Enumerable.Repeat((byte)0x01, 32).ToArray();
        var salt = Enumerable.Repeat((byte)0x02, 16).ToArray();
        var secret = Enumerable.Repeat((byte)0x03, 8).ToArray();
        byte[] associatedData = [0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04];
        foreach (var type in (byte[])[0, 1, 2])
        {
            yield return (string.Create(CultureInfo.InvariantCulture, $"rfc9106-{type}"), [(byte)(type | 0x04), 4, 32, 3, 32, 32, .. password, 16, .. salt, 8, .. secret, .. associatedData]);
        }

        yield return ("version10", [0x02, 1, 8, 1, 4, 8, .. "password"u8, 8, .. "somesalt"u8, 0]);
        yield return ("threads", [0x06, 13, 128, 2, 32, 8, .. "password"u8, 8, .. "somesalt"u8, 0]);
        yield return ("long-tag", [0x06, 2, 64, 2, 200, 8, .. "password"u8, 8, .. "somesalt"u8, 0]);
        yield return ("invalid-memory", [0x06, 4, 31, 1, 32, 0, 0, 0]);
        yield return ("invalid-type", [0x07, 1, 8, 1, 32, 0, 0, 0]);
        yield return ("invalid-version", [0xF8, 1, 8, 1, 32, 0, 0, 0]);
        yield return ("invalid-parallelism", [0x06, 0, 8, 1, 32, 0, 0, 0]);
        yield return ("invalid-passes", [0x06, 1, 8, 0, 32, 0, 0, 0]);
        yield return ("invalid-tag", [0x06, 1, 8, 1, 3, 0, 0, 0]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetBcryptParseSeeds()
    {
        var index = 0;
        foreach (var hash in GetTestHashes())
        {
            yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"test-{index}"), [0x07], "password\0" + hash);
            index++;
        }

        var valid = Bcrypt.HashPassword("password", "$2b$04$abcdefghijklmnopqrstuu");
        yield return FuzzSeed.FromText("valid", [0x00], "password\0" + valid);
        yield return FuzzSeed.FromText("wrong-password", [0x40], "drowssap\0" + valid);
        yield return FuzzSeed.FromText("revision-2", [0x00], "password\0" + Bcrypt.HashPassword("password", "$2$05$abcdefghijklmnopqrstuu"));
        yield return FuzzSeed.FromText("revision-2x", [0x60], "password\0$2x" + valid[3..]);
        yield return FuzzSeed.FromText("high-work-factor", [0x1F], "password\0$2b$31" + valid[6..]);
        yield return FuzzSeed.FromText("high-work-factor-above-limit", [0x0A], "password\0$2b$31" + valid[6..]);
        yield return FuzzSeed.FromText("revision-2x-above-limit", [0x0A], "password\0$2x$31" + valid[6..]);
        yield return FuzzSeed.FromText("work-factor-out-of-range", [0x00], "password\0$2b$32" + valid[6..]);
        yield return FuzzSeed.FromText("truncated", [0x00], "password\0" + valid[..^1]);
        yield return FuzzSeed.FromText("unpaired-surrogate", [0x00], "pass\uD800word\0" + valid);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetBcryptHashSeeds()
    {
        var salt = Enumerable.Range(0, 16).Select(value => (byte)(value * 17)).ToArray();
        for (byte version = 0; version < 5; version++)
        {
            yield return (string.Create(CultureInfo.InvariantCulture, $"version-{version}"), [version, .. salt, .. FuzzText.Encode("password")]);
        }

        yield return ("empty-password", [0x02, .. salt]);
        yield return ("work-factor-5", [0x0A, .. salt, .. FuzzText.Encode("p@ss w0rd")]);
        yield return ("unicode", [0x04, .. salt, .. FuzzText.Encode("mot de passe 🔒 é")]);
        yield return ("72-bytes", [0x01, .. salt, .. FuzzText.Encode(new string('a', 72))]);
        yield return ("71-bytes", [0x02, .. salt, .. FuzzText.Encode(new string('a', 71))]);
        yield return ("long-revision-2", [0x00, .. salt, .. FuzzText.Encode(new string('b', 100))]);
        yield return ("unpaired-surrogate", [0x02, .. salt, .. FuzzText.Encode("pass\uD800word")]);
    }

    /// <summary>Gets the bcrypt hashes of the unit tests: the string literals that start with "$2".</summary>
    private static IEnumerable<string> GetTestHashes()
    {
        var source = FuzzResources.ReadText(typeof(HashingFuzzTargets).Assembly, "BcryptTests.cs");
        return BcryptHashLiteralRegex().Matches(source).Select(match => match.Groups["value"].Value).Distinct(StringComparer.Ordinal);
    }

    [GeneratedRegex("""(?<!@)"(?<value>\$2[^"\\\r\n]*)"(?!")""", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex BcryptHashLiteralRegex();
}
